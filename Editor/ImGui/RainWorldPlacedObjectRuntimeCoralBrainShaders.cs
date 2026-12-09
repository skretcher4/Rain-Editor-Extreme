using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CBFxVertex
    {
        public Vector2 Position,UV,LevelUV,GrabUV;
        public Vector4 Color;
        public CBFxVertex(Vector2 p,Vector2 uv,Vector2 luv,Vector2 guv,Vector4 c){Position=p;UV=uv;LevelUV=luv;GrabUV=guv;Color=c;}
    }

    private const int CBFxVertexCapacity=65536,CBFxIndexCapacity=131072,CBFxDrawSlots=512;
    private Shader cbFxVs,cbCircuitPs,cbDeadCircuitPs,cbDeepPs,cbGravityPs,cbZapPs,cbBlackGooPs,cbJaggedPs;
    private Pipeline cbCircuitPipe,cbDeadCircuitPipe,cbDeepPipe,cbGravityPipe,cbZapPipe,cbBlackGooPipe,cbJaggedPipe;
    private ResourceLayout cbFxLayout;
    private DeviceBuffer cbFxVb,cbFxIb;
    private readonly DeviceBuffer[] cbFxGlobals=new DeviceBuffer[CBFxDrawSlots];
    private readonly float[][] cbFxCpuGlobals=new float[CBFxDrawSlots][];
    private sealed class CBFxSetSlot
    {
        public ResourceSet Set; public TextureView Main,Level,Grab,Noise,Pal,Aux,Aux2,Aux3;
        public bool Matches(TextureView main,TextureView level,TextureView grab,TextureView noise,TextureView pal,TextureView aux,TextureView aux2,TextureView aux3)
            =>ReferenceEquals(Main,main)&&ReferenceEquals(Level,level)&&ReferenceEquals(Grab,grab)&&ReferenceEquals(Noise,noise)&&ReferenceEquals(Pal,pal)&&ReferenceEquals(Aux,aux)&&ReferenceEquals(Aux2,aux2)&&ReferenceEquals(Aux3,aux3);
        public void SetKey(TextureView main,TextureView level,TextureView grab,TextureView noise,TextureView pal,TextureView aux,TextureView aux2,TextureView aux3)
        {Main=main;Level=level;Grab=grab;Noise=noise;Pal=pal;Aux=aux;Aux2=aux2;Aux3=aux3;}
    }
    private readonly List<CBFxSetSlot>[] cbFxCustomSetVariants=new List<CBFxSetSlot>[CBFxDrawSlots];
    private readonly CBFxVertex[] cbFxQuadScratch=new CBFxVertex[4];
    private readonly ushort[] cbFxQuadIndices={0,1,2,0,2,3};
    private readonly Dictionary<int,CBFxVertex[]> cbFxVertexScratch=new();
    private readonly Dictionary<int,ushort[]> cbFxIndexScratch=new();
    private uint cbFxVCursor,cbFxICursor; private int cbFxDrawCursor;
    private enum CBFxGrabMode { LevelColorPre, LiveGrabPass, Neutral }

    private const string CBFxPrefix=@"
cbuffer CBFxGlobals:register(b0){float4 _Meta0;float4 _Meta1;float4 _Air0;float4 _Air1;float4 _Air2;float4 _Air3;float4 _Air4;float4 _Air5;float4 _Air6;float4 _Air7;}; // rain,width,height,unused | optional + Water._airPockets[8]
Texture2D _MainTex:register(t0);Texture2D _LevelTex:register(t1);Texture2D _GrabTexture:register(t2);Texture2D _NoiseTex:register(t3);Texture2D _PalTex:register(t4);Texture2D _AuxTex:register(t5);Texture2D _AuxTex2:register(t6);Texture2D _AuxTex3:register(t7);
SamplerState _Point:register(s0);SamplerState _Linear:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 luv:TEXCOORD1;float2 guv:TEXCOORD2;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 luv:TEXCOORD1;float2 guv:TEXCOORD2;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.luv=v.luv;o.guv=v.guv;o.c=v.c;return o;}
float2 TexelUV(float2 uv){float2 sz=max(_Meta0.yz,float2(1,1));return clamp((floor(uv*sz)+.5)/sz,.5/sz,1-.5/sz);}
float2 FloorUV(float2 uv){float2 sz=max(_Meta0.yz,float2(1,1));return clamp(floor(uv*sz)/sz,0,1);}
float DepthAtRaw(float2 uv){float4 t=_LevelTex.Sample(_Point,uv);if(all(abs(t.rgb-float3(1,1,1))<.00001))return 1;return fmod(round(t.r*255)-1,30)/30.0;}
float DepthAt(float2 uv){return DepthAtRaw(TexelUV(uv));}
";

    private const string CBCircuitFrag=@"
float4 PSMain(VO i):SV_Target{
 if(distance(i.uv,float2(.5,.5))>.65)discard;
 float2 smpl=lerp(i.c.xy,i.c.xy+i.c.zw,i.uv);
 // RainWorld.LoadResources loads Resources/Atlases/maze directly with LoadAtlasFromTexture.
 // RVE mirrors that and supplies the exact standalone maze texture here.
 smpl=frac(smpl);float mazeR=_MainTex.Sample(_Point,smpl).r;
 if(mazeR>.5)discard;
 float2 tc=FloorUV(i.luv);float2 sc=tc*_Meta0.yz/2.0;sc=floor(sc)/_Meta0.yz;
 float nz=_NoiseTex.Sample(_Linear,float2(lerp(sc.y,lerp(.265,.9455,sc.x),.5),_Meta0.x)).r;
 float rnd=frac(sin(dot(sc.x,12.98232)*sc.y*.23532+_Meta0.x-nz)*43758.5453);
 return float4(.5+.5*rnd,0,0,1);
}";
    private const string CBDeadCircuitFrag=@"
float4 PSMain(VO i):SV_Target{if(distance(i.uv,float2(.5,.5))>.65)discard;float2 smpl=frac(lerp(i.c.xy,i.c.xy+i.c.zw,i.uv));float mazeR=_MainTex.Sample(_Point,smpl).r;if(mazeR>.5)discard;return float4(.5,0,0,1);}";
    private const string CBDeepFrag=@"
float4 PSMain(VO i):SV_Target{
 float2 tc=FloorUV(i.luv);float4 lev=_LevelTex.Sample(_Point,tc);float dp=fmod(round(lev.r*255)-1,30)/30.0;if(all(abs(lev.rgb-1)<.00001))dp=1;
 if(dp<i.c.x||dp>i.c.y)discard;if(dp>6.0/30.0){float4 g=_GrabTexture.Sample(_Point,i.guv);if(g.r>1.0/255.0||g.g!=0||g.b!=0)discard;}
 float dist=1-saturate(distance(i.uv,float2(.5,.5))*2);float2 ds=(float2(i.luv.x,1-i.luv.y)-float2(.5,.5))*.06*dp;float grid=lerp(10,6,dp);
 float2 sc=tc*_Meta0.yz/grid;sc=floor(sc)/_Meta0.yz*grid;sc+=ds;
 float nz=_NoiseTex.Sample(_Linear,float2(lerp(sc.y,lerp(.265,.9455,sc.x),.5),_Meta0.x)).r;float rnd=frac(sin(dot(sc.x,12.98232)*sc.y*.23532+_Meta0.x-nz)*43758.5453);
 float h2=sin((dp*1.2+.75*_Meta0.x*lerp(.5,1.5,i.c.w)+_NoiseTex.Sample(_Linear,float2(sc.x*1.2,sc.y*.6)).r)*6.2831853)*.5+.5;
 float h=sin((dp*lerp(.12,2.2,h2)+1.8*_Meta0.x*lerp(.5,1.5,i.c.w)+_NoiseTex.Sample(_Linear,float2(sc.x*8.2,sc.y*4.2)).r*lerp(1,4,h2*h2*h2))*6.2831853)*.5+.5;
 if(lerp(h,0,1-i.c.z)<rnd*(1-i.c.z))discard;h*=1-distance(tc+ds,sc+float2(grid*.5/_Meta0.y,grid*.5/_Meta0.z))*(_Meta0.y+_Meta0.z)/(grid*2);
 dist=pow(saturate(dist),lerp(1.2,lerp(.199,.001,i.c.w),h2));h+=lerp(-1,1,i.c.w)*.2;float hd=h*dist;if(hd<.33)discard;if(h*lerp(dist,1,.5)<.66)return float4(0,0,.5,.2);return float4(0,0,1,.4);
}";
    private const string CBGravityFrag=@"
float4 PSMain(VO i):SV_Target{
 float dist=saturate(distance(i.uv,float2(.5,.5))*2);float effect=pow(pow(sin(saturate((dist-.5)*2)*3.14159265),5),.65);if(dist<.75)effect=max(effect,pow(saturate((dist-.2)*1.8),2));
 float2 dir=normalize(i.uv-float2(.5,.5));dir=float2(-dir.y,dir.x);float2 gp=i.guv+dir*.05*effect*sin(dist*20-_Meta0.x*3.1)*i.c.w;gp=TexelUV(gp);return _GrabTexture.Sample(_Point,gp);
}";
    private const string CBZapFrag=@"
float4 PSMain(VO i):SV_Target{
 float2 tc=FloorUV(i.luv);float4 lev=_LevelTex.Sample(_Point,tc);float dep=fmod(round(lev.r*255)-1,30)/30.0;if(all(abs(lev.rgb-1)<.00001))dep=1;
 // FlareBomb.shader: dist=min(levelDist,TerrainAtLevelPos(...).r-5/30) before the GrabPass clamp.
 float terrain=(2-_AuxTex3.Sample(_Linear,i.guv).r*3)-5.0/30.0;dep=min(dep,terrain);
 if(dep>6.0/30.0){float4 g=_GrabTexture.Sample(_Point,i.guv);if(g.r>1.0/255.0||g.g!=0||g.b!=0)dep=6.0/30.0;}if(dep>=1)discard;
 float2 dir=normalize(i.uv-float2(.5,.5));float cd=min(distance(i.uv,float2(.5,.5)),.5);float2 shadowPos=tc-dir*pow(cd,1.25)*pow(dep,2)*.3;
 // FlareBomb.shader performs the same terrain-depth check on the displaced shadow samples, but
 // collapses deep terrain to 6/30 whenever the PRE-Level GrabPass already contains visible color.
 // Grab UV is vertically opposite LevelTex in the RVE camera surfaces, so mirror the displacement.
 float2 grabDir=float2(dir.x,-dir.y);float2 oldShadowPos=i.guv-grabDir*pow(cd,1.25)*pow(dep,1.5)*.3;float shadow=0;
 [unroll]for(int j=0;j<4;j++){float2 lp=shadowPos-dir*.02*j*cd;float sd=DepthAtRaw(lp);sd=min(sd,terrain);if(sd>6.0/30.0){float4 gg=_GrabTexture.Sample(_Point,oldShadowPos-grabDir*.02*j*cd);if(gg.r>1.0/255.0||gg.g!=0||gg.b!=0)sd=6.0/30.0;}if(dep>sd)shadow=saturate(shadow+.25);}
 float a=dep;if(a<.2)a=1-a*5;else a=saturate((a-.2)*1.3);a=lerp(1-a,1,sqrt(saturate(dep)));a*=pow(pow(max(0,1-pow(cd*2,2)),1.5),lerp(.5,2.5,dep));a*=1-shadow;a*=i.c.w;a=pow(saturate(a),lerp(1,.2,pow(max(a,.0001),.4)));a=lerp(a,1,pow(saturate(1-cd*2),3)*i.c.w);a=saturate(a);
 if(a<.5)return float4(i.c.rgb,a*2);return float4(lerp(i.c.rgb,1,(a-.5)*2),1);
}";
    private const string CBBlackGooFrag=@"
float4 Pal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 PSMain(VO i):SV_Target{
 float2 tc=TexelUV(i.luv);float4 lev=_LevelTex.Sample(_Point,tc);float dep=fmod(round(lev.r*255),30)/30.0;if(all(abs(lev.rgb-1)<.00001))dep=1;
 if(dep>6.0/30.0){float4 g=_GrabTexture.Sample(_Point,TexelUV(i.guv));if(g.r>1.0/255.0||g.g!=0||g.b!=0)discard;}
 dep=max(dep-.18,0)/.82;float2 d=normalize(i.uv-float2(.5,.5));float4 tex=_MainTex.Sample(_Linear,saturate(i.uv+d*dep*.12));float4 set=Pal(2,7);set=lerp(set,float4(.5,.5,.7,1)*Pal(30,7).r,pow(dep,.45)*.25);
 float a=(1-tex.r)*(.4+.6*_NoiseTex.Sample(_Linear,float2(tc.x*8,tc.y*4)).r);if(a>.5)a=pow(a,.7);a=max(0,a-dep*.2);if(a<.3)discard;return float4(set.rgb,a>.6?1:.5);
}";
    private const string CBJaggedFrag=@"
float4 PSMain(VO i):SV_Target{
 float f=1-min(distance(i.uv,float2(.5,.5))*2,1);float n=_NoiseTex.Sample(_Linear,i.uv).r;
 f-=pow(max(n,.0001),f*lerp(10,200,saturate(i.c.w)));if(f<=0)discard;return float4(i.c.rgb,1);
}";

    private void InitCoralBrainShaders(OutputDescription output)
    {
        cbFxVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(CBFxPrefix+"float4 PSMain(VO i):SV_Target{return 0;}","VSMain","vs_5_0"),"VSMain"));
        cbCircuitPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+CBCircuitFrag,"PSMain","ps_5_0"),"PSMain"));
        cbDeadCircuitPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+CBDeadCircuitFrag,"PSMain","ps_5_0"),"PSMain"));
        cbDeepPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+CBDeepFrag,"PSMain","ps_5_0"),"PSMain"));
        cbGravityPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+CBGravityFrag,"PSMain","ps_5_0"),"PSMain"));
        cbZapPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+CBZapFrag,"PSMain","ps_5_0"),"PSMain"));
        cbBlackGooPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+CBBlackGooFrag,"PSMain","ps_5_0"),"PSMain"));
        cbJaggedPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+CBJaggedFrag,"PSMain","ps_5_0"),"PSMain"));
        cbFxLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("CBFxGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_AuxTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_AuxTex2",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_AuxTex3",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        Pipeline Make(Shader ps){var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{cbFxLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{cbFxVs,ps}),Outputs=output};return f.CreateGraphicsPipeline(ref pd);}
        cbCircuitPipe=Make(cbCircuitPs);cbDeadCircuitPipe=Make(cbDeadCircuitPs);cbDeepPipe=Make(cbDeepPs);cbGravityPipe=Make(cbGravityPs);cbZapPipe=Make(cbZapPs);cbBlackGooPipe=Make(cbBlackGooPs);cbJaggedPipe=Make(cbJaggedPs);
        cbFxVb=f.CreateBuffer(new BufferDescription((uint)(CBFxVertexCapacity*Marshal.SizeOf<CBFxVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        cbFxIb=f.CreateBuffer(new BufferDescription((uint)(CBFxIndexCapacity*sizeof(ushort)),BufferUsage.IndexBuffer|BufferUsage.Dynamic));
        // 512 per-draw constant buffers/scratch arrays are now allocated on demand.
    }
    private void BeginCoralBrainFrame(){cbFxVCursor=cbFxICursor=0;cbFxDrawCursor=0;foreach(var rs in terrainFrameResourceSets)try{rs?.Dispose();}catch{}terrainFrameResourceSets.Clear();}
    private void DisposeCoralBrainShaders(){foreach(var rs in terrainFrameResourceSets)try{rs?.Dispose();}catch{}terrainFrameResourceSets.Clear();foreach(var variants in cbFxCustomSetVariants)if(variants!=null)foreach(var slot in variants)try{slot?.Set?.Dispose();}catch{}foreach(var b in cbFxGlobals)try{b?.Dispose();}catch{}try{cbFxIb?.Dispose();}catch{}try{cbFxVb?.Dispose();}catch{}try{cbCircuitPipe?.Dispose();}catch{}try{cbDeadCircuitPipe?.Dispose();}catch{}try{cbDeepPipe?.Dispose();}catch{}try{cbGravityPipe?.Dispose();}catch{}try{cbZapPipe?.Dispose();}catch{}try{cbBlackGooPipe?.Dispose();}catch{}try{cbJaggedPipe?.Dispose();}catch{}try{cbFxLayout?.Dispose();}catch{}try{cbCircuitPs?.Dispose();}catch{}try{cbDeadCircuitPs?.Dispose();}catch{}try{cbDeepPs?.Dispose();}catch{}try{cbGravityPs?.Dispose();}catch{}try{cbZapPs?.Dispose();}catch{}try{cbBlackGooPs?.Dispose();}catch{}try{cbJaggedPs?.Dispose();}catch{}try{cbFxVs?.Dispose();}catch{}}

    private bool DrawCBFx(CommandList cl,Pipeline pipe,TextureView main,CBFxVertex[] vv,ushort[] ii,float rain,int W,int H,CBFxGrabMode grabMode=CBFxGrabMode.LevelColorPre,float metaW=0f,Vector4? meta1=null,Vector4[] airPockets=null,TextureView noiseOverride=null,TextureView auxOverride=null,TextureView aux2Override=null,TextureView aux3Override=null)
    {
        if(pipe==null||activeCameraBindings==null||activeCameraBindings.LevelView==null||vv==null||ii==null||vv.Length==0||ii.Length==0||cbFxDrawCursor>=CBFxDrawSlots||cbFxVCursor+(uint)vv.Length>(uint)CBFxVertexCapacity||cbFxICursor+(uint)ii.Length>(uint)CBFxIndexCapacity)return false;
        main??=activeCameraBindings.LevelView;
        TextureView noise=noiseOverride??activeCameraBindings.NoiseView??activeCameraBindings.LevelView,pal=activeCameraBindings.PalView??activeCameraBindings.LevelView,aux=auxOverride??activeCameraBindings.LevelView,aux2=aux2Override??activeCameraBindings.LevelView,aux3=aux3Override??activeCameraBindings.LevelView;
        // FlareBomb/DeepProcessing/BlackGoo do NOT declare GrabPass. They read the global
        // _GrabTexture left by LevelColor's GrabPass, represented by PreLevelTex.
        // GravityDisruptor DOES declare its own GrabPass and therefore samples the live screen.
        TextureView grab=grabMode==CBFxGrabMode.LiveGrabPass?(activeCameraBindings.GrabView??neutralGrabView):(grabMode==CBFxGrabMode.Neutral?neutralGrabView:(activeCameraBindings.LevelGrabView??neutralGrabView));
        int slot=cbFxDrawCursor++;if(cbFxGlobals[slot]==null)cbFxGlobals[slot]=f.CreateBuffer(new BufferDescription(160,BufferUsage.UniformBuffer|BufferUsage.Dynamic));var gv=cbFxCpuGlobals[slot]??=new float[40];Vector4 m1=meta1??Vector4.Zero;Array.Clear(gv,0,gv.Length);gv[0]=rain;gv[1]=W;gv[2]=H;gv[3]=metaW;gv[4]=m1.X;gv[5]=m1.Y;gv[6]=m1.Z;gv[7]=m1.W;if(airPockets!=null)for(int ai=0;ai<Math.Min(8,airPockets.Length);ai++){int q=8+ai*4;gv[q]=airPockets[ai].X;gv[q+1]=airPockets[ai].Y;gv[q+2]=airPockets[ai].Z;gv[q+3]=airPockets[ai].W;}cl.UpdateBuffer(cbFxGlobals[slot],0,gv);
        ResourceSet rs=null;bool defaultMain=ReferenceEquals(main,activeCameraBindings.LevelView)&&noiseOverride==null&&auxOverride==null&&aux2Override==null&&aux3Override==null;
        if(defaultMain)
        {
            ResourceSet[] cache=grabMode==CBFxGrabMode.Neutral?activeCameraBindings.CBFxNeutralSets:(grabMode==CBFxGrabMode.LiveGrabPass?activeCameraBindings.CBFxLiveSets:activeCameraBindings.CBFxPreSets);
            rs=cache[slot];if(rs==null){rs=f.CreateResourceSet(new ResourceSetDescription(cbFxLayout,cbFxGlobals[slot],main,activeCameraBindings.LevelView,grab,noise,pal,aux,aux2,aux3,gd.PointSampler,gd.LinearSampler));cache[slot]=rs;}
        }
        else
        {
            var variants=cbFxCustomSetVariants[slot]??=new List<CBFxSetSlot>(2);
            CBFxSetSlot cache=null;
            for(int vi=0;vi<variants.Count;vi++)if(variants[vi].Matches(main,activeCameraBindings.LevelView,grab,noise,pal,aux,aux2,aux3)){cache=variants[vi];break;}
            if(cache==null)
            {
                cache=new CBFxSetSlot();
                cache.Set=f.CreateResourceSet(new ResourceSetDescription(cbFxLayout,cbFxGlobals[slot],main,activeCameraBindings.LevelView,grab,noise,pal,aux,aux2,aux3,gd.PointSampler,gd.LinearSampler));
                cache.SetKey(main,activeCameraBindings.LevelView,grab,noise,pal,aux,aux2,aux3);variants.Add(cache);
            }
            rs=cache.Set;
        }
        uint vs=cbFxVCursor,is0=cbFxICursor;cl.UpdateBuffer(cbFxVb,vs*(uint)Marshal.SizeOf<CBFxVertex>(),vv);cl.UpdateBuffer(cbFxIb,is0*(uint)sizeof(ushort),ii);cl.SetPipeline(pipe);cl.SetVertexBuffer(0,cbFxVb);cl.SetIndexBuffer(cbFxIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,rs);cl.DrawIndexed((uint)ii.Length,1,is0,(int)vs,0);cbFxVCursor+=(uint)vv.Length;cbFxICursor+=(uint)ii.Length;return true;
    }

    private bool RefreshLiveGrab(CommandList cl)
    {
        if(cl==null||activeCameraBindings?.GrabTex==null||activeOutputTexture==null||activeOutputFramebuffer==null)return false;
        // A Unity GrabPass snapshots the framebuffer at the exact sprite/container position.
        // Unbind OutputTex as RT using the already-existing pre-Level framebuffer, copy the
        // current screen to RainTex, then restore OutputTex before the distortion draw.
        if(activeSafeCopyFramebuffer!=null)cl.SetFramebuffer(activeSafeCopyFramebuffer);
        cl.CopyTexture(activeOutputTexture,activeCameraBindings.GrabTex);
        cl.SetFramebuffer(activeOutputFramebuffer);
        return true;
    }
    private CBFxVertex CBFV(Vector2 w,Vector2 uv,Vector4 c,float cx,float cy,int W,int H)
    {
        Vector2 luv=new((w.X-cx)/Math.Max(1,W),(w.Y-cy)/Math.Max(1,H));
        Vector2 guv=new(luv.X,1f-luv.Y);
        return new CBFxVertex(ToClip(w,cx,cy,W,H),uv,luv,guv,c);
    }
    private bool DrawCBFxQuad(CommandList cl,Pipeline pipe,TextureView main,Vector2 center,float width,float height,float rotDeg,Vector4 color,float rain,float cx,float cy,int W,int H,CBFxGrabMode grabMode=CBFxGrabMode.LevelColorPre)
    {
        float a=-rotDeg*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a),hw=width*.5f,hh=height*.5f;Vector2 R(float x,float y)=>new Vector2(x*cs-y*sn,x*sn+y*cs)+center;
        cbFxQuadScratch[0]=CBFV(R(-hw,hh),new Vector2(0,1),color,cx,cy,W,H);cbFxQuadScratch[1]=CBFV(R(hw,hh),new Vector2(1,1),color,cx,cy,W,H);cbFxQuadScratch[2]=CBFV(R(hw,-hh),new Vector2(1,0),color,cx,cy,W,H);cbFxQuadScratch[3]=CBFV(R(-hw,-hh),new Vector2(0,0),color,cx,cy,W,H);return DrawCBFx(cl,pipe,main,cbFxQuadScratch,cbFxQuadIndices,rain,W,H,grabMode);
    }
    private bool DrawBlackGooFx(CommandList cl,Vector2 center,float scale,float rotDeg,float rain,float cx,float cy,int W,int H)
    {
        if(!atlasCache.TryGetLoaded("corruption",out var e)||e?.View==null)return false;
        // Futile scales the untrimmed source frame; the atlas cache keeps only the trimmed crop.
        // Re-apply spriteSourceSize so the BlackGoo mask lands exactly where FSprite("corruption") would.
        float lx=-.5f*e.SourceW+e.RectX,ly=-.5f*e.SourceH+(e.SourceH-e.RectY-e.RectH);
        Vector2 off=new((lx+e.RectW*.5f)*scale,(ly+e.RectH*.5f)*scale);float a=-rotDeg*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a);
        off=new Vector2(off.X*cs-off.Y*sn,off.X*sn+off.Y*cs);
        return DrawCBFxQuad(cl,cbBlackGooPipe,e.View,center+off,e.RectW*scale,e.RectH*scale,rotDeg,Vector4.One,rain,cx,cy,W,H);
    }
    private bool DrawJaggedCircleFx(CommandList cl,Vector2 center,float radius,float rotDeg,Vector4 color,float jaggedAlpha,float rain,float cx,float cy,int W,int H)
        =>DrawCBFxQuad(cl,cbJaggedPipe,null,center,radius*2f,radius*2f,rotDeg,new Vector4(color.X,color.Y,color.Z,jaggedAlpha),rain,cx,cy,W,H);

    private void DrawCoralCircuitBitFx(CommandList cl,CBCircuitBit b,float rain,float cx,float cy,int W,int H)
    {
        if(!atlasCache.TryGetLoaded("maze",out var e)||e?.View==null)return;
        // CircuitBit.InitiateSprites stores WORLD modulo-128 coordinates directly in sprite.color.
        // CoralCircuit.shader samples that direct 128px maze texture using coordinates encoded in sprite.color.
        // Keep exactly those authored modulo-128 coordinates.
        float Mod128(float q){q%=128f;if(q<0)q+=128f;return q;}
        float leftPx=Mod128((int)(b.Stuck.X-b.Size.X*.5f)),bottomPx=Mod128((int)(b.Stuck.Y-b.Size.Y*.5f));
        Vector4 sub=new(leftPx/128f,bottomPx/128f,b.Size.X/128f,b.Size.Y/128f);float width=b.Size.X*MathF.Max(.001f,b.DRot.Y),height=b.Size.Y,rot=RwVecToDeg(b.Rot);
        DrawCBFxQuad(cl,b.InPlace?cbCircuitPipe:cbDeadCircuitPipe,e.ShaderView??e.View,b.Pos,width,height,rot,sub,rain,cx,cy,W,H);
    }

    private void DrawZapCoilFx(CommandList cl,Vector2[] m,Vector4 color,float rain,float cx,float cy,int W,int H)
    {
        if(m==null||m.Length<8)return;if(!cbFxVertexScratch.TryGetValue(8,out var v)){v=new CBFxVertex[8];cbFxVertexScratch[8]=v;}
        v[0]=CBFV(m[0],new Vector2(0,0),color,cx,cy,W,H);v[1]=CBFV(m[1],new Vector2(1,0),color,cx,cy,W,H);v[2]=CBFV(m[2],new Vector2(0,.4f),color,cx,cy,W,H);v[3]=CBFV(m[3],new Vector2(1,.4f),color,cx,cy,W,H);v[4]=CBFV(m[4],new Vector2(0,.6f),color,cx,cy,W,H);v[5]=CBFV(m[5],new Vector2(1,.6f),color,cx,cy,W,H);v[6]=CBFV(m[6],new Vector2(0,1),color,cx,cy,W,H);v[7]=CBFV(m[7],new Vector2(1,1),color,cx,cy,W,H);
        if(!cbFxIndexScratch.TryGetValue(18,out var ii)){ii=new ushort[18];for(ushort i=0;i<6;i++){ii[i*3]=i;ii[i*3+1]=(ushort)(i+1);ii[i*3+2]=(ushort)(i+2);}cbFxIndexScratch[18]=ii;}DrawCBFx(cl,cbZapPipe,null,v,ii,rain,W,H,aux3Override:TerrainSlopedMaskView(activeCameraIndex)??neutralGrabView);
    }
    private void DrawGravityDisruptorFx(CommandList cl,Vector2 center,float power,float rain,float cx,float cy,int W,int H)
    {
        // GravityDisruptor.shader has an actual GrabPass and is moved to HUD. Capture AFTER its
        // Foreground CustomDepth spokes/specks have drawn, then distort that current framebuffer.
        RefreshLiveGrab(cl);
        DrawCBFxQuad(cl,cbGravityPipe,null,center,600,600,0,new Vector4(0,0,0,power),rain,cx,cy,W,H,CBFxGrabMode.LiveGrabPass);
    }
    private void DrawDeepProcessingFx(CommandList cl,Vector2[] pts,int div,Vector4 pars,float rain,float cx,float cy,int W,int H)
    {
        int side=div+1;if(pts==null||pts.Length!=side*side)return;if(!cbFxVertexScratch.TryGetValue(pts.Length,out var v)){v=new CBFxVertex[pts.Length];cbFxVertexScratch[pts.Length]=v;}
        // TriangleMesh.MakeGridMesh: vertex index = y*(div+1)+x and UV=(x/div,y/div).
        for(int y=0;y<=div;y++)for(int x=0;x<=div;x++){int k=y*side+x;v[k]=CBFV(pts[k],new Vector2(x/(float)div,y/(float)div),pars,cx,cy,W,H);}
        int ic=div*div*6;if(!cbFxIndexScratch.TryGetValue(ic,out var ii)){ii=new ushort[ic];int z=0;for(int y=0;y<div;y++)for(int x=0;x<div;x++){ushort a=(ushort)(y*side+x),b=(ushort)(y*side+x+1),c=(ushort)((y+1)*side+x),d=(ushort)((y+1)*side+x+1);ii[z++]=a;ii[z++]=b;ii[z++]=c;ii[z++]=b;ii[z++]=c;ii[z++]=d;}cbFxIndexScratch[ic]=ii;}DrawCBFx(cl,cbDeepPipe,null,v,ii,rain,W,H);
    }

}
