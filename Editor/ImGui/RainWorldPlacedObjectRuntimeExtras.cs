using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.87 - exact/source-driven Decoration runtime additions. Kept as a partial so the
// already-validated LightSource/SnowSource/CustomDecal paths stay isolated.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private const int ExtraSlots=256;

    // One source-port shader hosts the simple one-sprite MoreSlugcats effects. The inputs match
    // the FSprite state produced by LocalBlizzard / CellDistortion / EnergySwirl / LightningBolt.
    // Branches are selected by _Fx0.x: 1 LocalBlizzard, 2 CellDist, 3 EnergySwirl, 4 LightningBolt,
    // 5 Redlight.LightMask0. Textures keep the same semantic roles as the original shaders.
    private const string ExtraFxHlsl=@"
cbuffer ExtraGlobals:register(b0)
{
    float4 _Fx0;       // kind, p0, p1, p2
    float4 _Fx1;       // p3, time, waterLevel, randomOffset
    float4 _FxColor;   // rgb runtime color, a spare
    float4 _FxScreen;  // width,height,1/w,1/h
};
Texture2D _LevelTex:register(t0);
Texture2D _GrabTexture:register(t1);
Texture2D _PalTex:register(t2);
Texture2D _NoiseTex:register(t3);
Texture2D _NoiseTex2:register(t4);
Texture2D _UniNoise:register(t5);
Texture2D _EnergySwirl:register(t6);
Texture2D _MaskTex:register(t7);
SamplerState _Point:register(s0);
SamplerState _Linear:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;return o;}
float4 Grab(float2 uv){return _GrabTexture.Sample(_Linear,float2(uv.x,1-uv.y));}
float Depth30(float a){if(a>=.99999)return 255;float q=round(a*255);float shadows=(q>90)?90:0;return fmod(q-shadows-1,30);}
float Inv(float x){return 1-x;}
float Pulse(float pos,float width,float x){return smoothstep(1-width,1,1-abs(x-pos));}
float3 RGB2HSV(float3 c){float4 K=float4(0,-1.0/3,2.0/3,-1);float4 p=lerp(float4(c.bg,K.wz),float4(c.gb,K.xy),step(c.b,c.g));float4 q=lerp(float4(p.xyw,c.r),float4(c.r,p.yzx),step(p.x,c.r));float d=q.x-min(q.w,q.y),e=1e-10;return float3(abs(q.z+(q.w-q.y)/(6*d+e)),d/(q.x+e),q.x);}
float3 HSV2RGB(float3 c){float4 K=float4(1,2.0/3,1.0/3,3);float3 p=abs(frac(c.xxx+K.xyz)*6-K.www);return c.z*lerp(K.xxx,saturate(p-K.xxx),c.y);}
float RandN(float2 seed){return _NoiseTex.Sample(_Linear,seed-float2(0,_Fx1.y*.1)).x*3;}
float3 Cell(float2 st,float t,float res,float2 off){st*=res;float2 fr=frac(st)-off,fl=floor(st)+off;float2 r=_UniNoise.Sample(_Linear,fl*.0333).xz;r=float2(sin((r.x*2-1)*t),cos((r.y*2-1)*t))/3.24159;return float3(distance(r,fr),r);}
float3 CellNoise(float2 uv,float t,float4 input){t=t*10*input.w+77.5;uv=uv*2-1;float dist=saturate(1-distance(uv,0))*input.x;float cells=1;float2 randoms=0;[unroll]for(int j=-1;j<2;j++)[unroll]for(int k=-1;k<2;k++){float3 z=Cell(uv-normalize(uv+1e-5),t,26*max(input.y,.001),float2(j,k));if(cells>z.x){cells=z.x;randoms=z.yz;}}return float3((1-cells)*7*Pulse(.4+randoms.y*.5,.4+randoms.x*.5,dist)*dist,normalize(randoms+cells*.05+1e-5)*dist*.1);}
float ShGain(float x,float k){float a=.5*pow(2*((x<.5)?x:1-x),k);return (x<.5)?a:1-a;}
float GetEnergyDepth(float level){level=round(level*255);float sky=(level>254)?31:0;float shadows=(level>90)?90:0;float flat=level-shadows;return fmod(flat-1,30)+sky;}
float4 PSMain(VO i):SV_Target
{
    int kind=(int)round(_Fx0.x);
    if(kind==1) // MoreSlugcats/LocalBlizzard + Futile/LocalBlizzard.shader
    {
        float dist=saturate(1-length(i.uv*2-1));
        float4 lc=_LevelTex.Sample(_Point,i.suv);float depth=saturate(Depth30(lc.x)/30.0);
        float4 gr=Grab(i.suv);if((gr.x>1.0/255.0||gr.y!=0||gr.z!=0)&&depth>1.0/6.0)depth=1.0/6.0;
        float waterLevel=_Fx1.z;
        if(waterLevel>=0) waterLevel+=.18; // LocalBlizzard.shader: windmap is hardcoded to 1, so +.18 exactly
        float watermask=saturate(1-smoothstep(waterLevel-.14,waterLevel,1-i.suv.y));
        if(_Fx1.z<0)watermask=1;
        float snInt=saturate(_Fx0.y)*watermask*dist;
        float2 uv=i.uv*max(_Fx0.z,.001)+float2(_Fx1.y,0);
        float medium=_NoiseTex.Sample(_Linear,uv*float2(2,6.3)+float2(_Fx1.y*6,0)).x;
        float smallN=_NoiseTex.Sample(_Linear,uv*float2(2,4.1)+float2(-_Fx1.y*2-medium*.1,_Fx1.y+medium*.1)).x;
        float bigN=_NoiseTex.Sample(_Linear,uv*float2(1,3)+float2(_Fx1.y*2+smallN*.1,_Fx1.y*.2-smallN*.1)).x;
        float small=_UniNoise.Sample(_Linear,uv*4*float2(.5,1)+float2(_Fx1.y,medium)).x;
        small-=_UniNoise.Sample(_Linear,uv*8*float2(.5,1)+float2(_Fx1.y*3,smallN*.1)).y;
        small-=_UniNoise.Sample(_Linear,uv*10*float2(.5,1)+float2(_Fx1.y*4,0)).z;
        float snow=1-smoothstep(0,4.5,bigN*3.5+smallN*.5);snow=saturate(snow+saturate(small)*.3);
        float4 fog=_PalTex.Sample(_Point,float2(1.5/32.0,7.5/8.0));fog=saturate(fog*snow+snow);
        float whiteout=1+saturate(_Fx0.y);
        float val=saturate(lerp(0,snow*snInt*.5,ShGain(depth,1-snInt*.9)*ShGain(depth,1-snInt*.8)+depth*snInt*4))*.9;
        return val*fog*whiteout*float4(1,1,1,snow);
    }
    if(kind==2) // MoreSlugcats/CellDistortion + Futile/CellDist.shader
    {
        float2 uv=i.uv*2-1;float dist=Pulse(.6,.4,length(uv));
        float4 input=float4(saturate(_Fx0.y),max(_Fx0.z,.001),saturate(_Fx0.w),saturate(_Fx1.x));
        float3 cl=CellNoise(i.uv,_Fx1.y*3,input)*dist;float2 d2=cl.yz*12*dist*input.z;
        float3 c=Grab(i.suv+cl.yz).rgb;c=HSV2RGB(RGB2HSV(c)+float3(d2.x,d2.y,0));
        return float4(c+c*cl.y*4,1);
    }
    if(kind==3) // MoreSlugcats/EnergySwirl + Futile/EnergySwirl.shader
    {
        // _Fx1.x = Unity _Time equivalent, _Fx1.y = RainWorld _RAIN, _Fx1.zw = EnergySwirl texel size.
        int sDepth=(int)trunc(saturate(_Fx0.y)*30);float h=0,sn=0;
        [unroll]for(int j=0;j<4;j++)
        {
            float2 dir=normalize(float2(.5,.5)-i.uv+1e-5);
            h+=_NoiseTex.Sample(_Linear,float2(i.suv.x*.25,i.suv.y*.125+_Fx1.y*.5)+dir*.2*j).x;
            sn+=_NoiseTex2.Sample(_Linear,float2(i.suv.x*.25,i.suv.y*.125+_Fx1.y*.5)+normalize(float2(.5,.5)-i.uv+RandN(i.suv)+1e-5)*.1*j).x;
        }
        h=h/4*2-1;sn=sn/4*2-1;
        float frames=25;
        int tt=(int)trunc((_Fx1.x*20+RandN(i.suv))*1000);
        float frameTime=trunc(((tt%1000)/1000.0)*frames)/frames;
        float2 su=float2(i.uv.x+h*.05,i.uv.y/frames+frameTime+h*.002);
        float2 suUndist=float2(i.uv.x,i.uv.y/frames+frameTime);
        float tex=_EnergySwirl.Sample(_Linear,su).r;
        float depth=GetEnergyDepth(_LevelTex.Sample(_Point,i.suv).r);
        const int bS=8;float bDepth=0,bSprite=0;int2 pxOffset=int2(-1,1);
        [unroll]for(int bb=0;bb<bS;bb++)[unroll]for(int j2=0;j2<2;j2++)[unroll]for(int k2=0;k2<2;k2++)
            bDepth+=GetEnergyDepth(_LevelTex.Sample(_Point,float2(i.suv.x+_FxScreen.z*bb*pxOffset[j2],i.suv.y+_FxScreen.w*bb*pxOffset[k2])).r);
        [unroll]for(int bb2=0;bb2<4;bb2++)[unroll]for(int j3=0;j3<2;j3++)[unroll]for(int k3=0;k3<2;k3++)
            bSprite+=_EnergySwirl.Sample(_Linear,float2(suUndist.x+_Fx1.z*bb2*pxOffset[j3],suUndist.y+_Fx1.w*bb2*pxOffset[k3])).r;
        bDepth/=32.0;bSprite/=16.0;
        float blendStep=.33,blendOffset=1.1;
        float blurGate=(1-step(bDepth,sDepth+blendOffset-blendStep)+1-step(bDepth,sDepth+blendOffset-blendStep*2)+1-step(bDepth,sDepth+blendOffset-blendStep*3)+1-step(bDepth,sDepth+blendOffset-blendStep*4))*.25;
        float col=tex*(1-step(depth,sDepth))+bSprite*blurGate;
        float3 c=HSV2RGB(RGB2HSV(_FxColor.rgb)+sn*.1);
        float4 gr=Grab(i.suv);if(gr.x>1.0/255.0||gr.y!=0||gr.z!=0)return 0;
        return float4(c,1)*col*.8;
    }
    if(kind==4) // MoreSlugcats/LightningBolt + Futile/LightningBolt.shader
    {
        float depth=1-step(Depth30(_LevelTex.Sample(_Point,i.suv).x),4);
        float input=saturate(_Fx0.y), morph=saturate(_Fx0.z), hue=saturate(_Fx0.w);
        float2 uv=i.uv*2-1;float2 sp=float2(i.suv.x*1.75+_Fx1.y*2,i.suv.y+frac(_Fx1.y*.4))+_Fx1.w;
        float noise=_NoiseTex.Sample(_Linear,sp).x,big=noise;noise=noise*2-1;noise-=(_NoiseTex.Sample(_Linear,sp+float2(sin(noise+_Fx1.y),cos(noise+_Fx1.y*2))).x*2-1)*.3;
        float fall=smoothstep(1,0,abs(uv.y));float fade=1-smoothstep(0,.1,fall),fade2=smoothstep(0,.6,fall);
        float shaft=1-abs(uv.x+noise*big*fall+noise*fall*.3)-saturate(fade);float shaft2=1-abs(uv.x+noise*big*fall*fall*.3)-saturate(fade);
        float middle=smoothstep(1-input*2,1,fall),outw=smoothstep(1-input*2,1,input*4-fall),start=smoothstep(1-input*2,1,input-fall+2.4*input-saturate(uv.y)*5),end=smoothstep(1-input*2,1,input-fall+2.4*input+saturate(-uv.y)*5);
        float one=lerp(start,end,saturate(smoothstep(0,.33,morph))),two=lerp(outw,middle,saturate(smoothstep(.66,1,morph)));fall=lerp(one,two,saturate(smoothstep(.33,.66,morph)));
        float bloom=smoothstep(.9-fall*.1,1,shaft)*.1*fall+smoothstep(.5-fall*.3,1,shaft2)*.1*fall*.6;float3 c=HSV2RGB(float3(hue,1,1));
        return (step(1-shaft,.01)*fall+(bloom+input*bloom)*float4(c,1))*(fade2+step(1-shaft,.01))*depth;
    }
    if(kind==5) // Redlight.RedlightLight uses LightSource shader but LightMask0 element
    {
        // LightSource.shader never hard-cuts the sprite at a circular boundary. The previous RVE
        // branch discarded outside r=.5 and also discarded mask <= .001, which visibly clipped the
        // authored LightMask0 feathering and made the red edge look harsh. Preserve the complete
        // bilinear LightMask0 gradient and apply the same smooth radial falloff family as LightSource.
        float2 d=i.uv-.5;
        float mask=saturate(_MaskTex.Sample(_Linear,i.uv).x);
        float4 lc=_LevelTex.Sample(_Point,i.suv);
        float depth=saturate(Depth30(lc.x)/30.0);
        float center=saturate(length(d)*2.0);
        float radial=pow(max(0.0,1.0-center*center),3.5);
        float depthSoft=pow(saturate(1.0-depth),lerp(.5,1.35,depth));
        float lit=saturate(lerp(radial,radial*depthSoft,.72));
        return float4(_FxColor.rgb,saturate(lit*_Fx0.y*mask));
    }
    return 0;
}";

    private Shader extraVs,extraPs;
    private ResourceLayout extraLayout;
    private Pipeline extraAlphaPipe,extraAddPipe;
    private DeviceBuffer extraVb,extraIb;
    private DeviceBuffer[] extraGlobals;
    private int extraCursor;
    private Texture extraWhiteTex,uniNoiseTex,energyRingTex,lightMaskTex;
    private TextureView extraWhiteView,uniNoiseView,energyRingView,lightMaskView;
    private int lightMaskW=16,lightMaskH=16,energyRingW=1,energyRingH=1;
    private string extraAssetRoot="";
    private readonly Dictionary<CameraBindings,ExtraCameraSets> extraSets=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,LightningMachineState> lightningStates=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,InsectSwarmState> insectStates=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,BlinkFlowerState> flowerStates=new();

    private sealed class ExtraCameraSets:IDisposable
    {
        public readonly ResourceSet[] Neutral=new ResourceSet[ExtraSlots];
        public readonly ResourceSet[] Grab=new ResourceSet[ExtraSlots];
        public void Dispose(){foreach(var x in Neutral)try{x?.Dispose();}catch{}foreach(var x in Grab)try{x?.Dispose();}catch{}}
    }
    private sealed class LightningBoltState { public Vector2 A,B; public float Life=1f,RandomOffset; }
    private sealed class LightningImpactState { public Vector2 Pos; public float Size,Life=1f,LifeTime; public Vector4 Color; public bool Circle; }
    private sealed class LightningMachineState { public double LastTime=-1,Carry; public float Counter; public uint Rng=1; public readonly List<LightningBoltState> Bolts=new(); public readonly List<LightningImpactState> Impacts=new(); public LightningBoltState Permanent; }
    private sealed class InsectParticle { public Vector2 Base,Pos; public float Phase,Speed,Scale; public uint Seed; }
    private sealed class InsectSwarmState { public string Type="";public float Rad,Density;public Vector2 Center;public uint Rng=1;public readonly List<InsectParticle> Members=new(); }
    private sealed class BlinkFlowerState { public bool Init;public float Size,LeafOffset,LeafLength,LeafWidth,PetalOffset,PetalLength,PetalWidth;public int Petals,Leaves;public double StartTime; }
    private sealed class RedlightRuntimeState
    {
        public bool Init,Powered=true,LastGravityDependent;public double LastTime=-1,Carry;public uint Rng=1;public float Sin;public int FlickerWait,Flicker;
        public float LastMaskRad=48f,MaskRad=48f,LastMaskAlpha=.95f,MaskAlpha=.95f;
        public float LastFlatRad=30f,FlatRad=30f,LastFlatAlpha=.25f,FlatAlpha=.25f;
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,RedlightRuntimeState> redlightStates=new();

    private void InitExtraRuntime(OutputDescription output)
    {
        extraVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(ExtraFxHlsl,"VSMain","vs_5_0"),"VSMain"));
        extraPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(ExtraFxHlsl,"PSMain","ps_5_0"),"PSMain"));
        extraLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("ExtraGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex2",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_UniNoise",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_EnergySwirl",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MaskTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var alpha=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{extraLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{extraVs,extraPs}),Outputs=output};
        extraAlphaPipe=f.CreateGraphicsPipeline(ref alpha);
        var additiveAttachment=new BlendAttachmentDescription(true,BlendFactor.One,BlendFactor.One,BlendFunction.Add,BlendFactor.One,BlendFactor.One,BlendFunction.Add);
        var additiveState=new BlendStateDescription(RgbaFloat.Black,additiveAttachment);
        var add=alpha;add.BlendState=additiveState;extraAddPipe=f.CreateGraphicsPipeline(ref add);
        extraVb=f.CreateBuffer(new BufferDescription((uint)(ExtraSlots*4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        extraIb=f.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));gd.UpdateBuffer(extraIb,0,new ushort[]{0,1,2,0,2,3});
        extraGlobals=new DeviceBuffer[ExtraSlots]; // slots allocate their constant buffer on first use
        extraWhiteTex=f.CreateTexture(TextureDescription.Texture2D(1,1,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));gd.UpdateTexture(extraWhiteTex,new byte[]{255,255,255,255},0,0,0,1,1,1,0,0);extraWhiteView=f.CreateTextureView(extraWhiteTex);
    }

    private void BeginExtraRuntimeFrame()=>extraCursor=0;

    private static string FirstExisting(params string[] p){foreach(var x in p)if(!string.IsNullOrWhiteSpace(x)&&File.Exists(x))return x;return "";}
    private Texture LoadTextureFile(string path,out TextureView view)
    {
        view=null;if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return null;
        using var bmp=new System.Drawing.Bitmap(path);
        Texture t=f.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
        var data=bmp.LockBits(new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height),System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try{gd.UpdateTexture(t,data.Scan0,(uint)(Math.Abs(data.Stride)*bmp.Height),0,0,0,(uint)bmp.Width,(uint)bmp.Height,1,0,0);}finally{bmp.UnlockBits(data);}view=f.CreateTextureView(t);return t;
    }
    private Texture LoadTextureBitmap(System.Drawing.Bitmap source,out TextureView view)
    {
        view=null;if(source==null)return null;
        using var bmp=source.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?new System.Drawing.Bitmap(source):new System.Drawing.Bitmap(source.Width,source.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        if(source.PixelFormat!=System.Drawing.Imaging.PixelFormat.Format32bppArgb)using(var g=System.Drawing.Graphics.FromImage(bmp))g.DrawImageUnscaled(source,0,0);
        Texture t=f.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
        var data=bmp.LockBits(new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height),System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try{gd.UpdateTexture(t,data.Scan0,(uint)(Math.Abs(data.Stride)*bmp.Height),0,0,0,(uint)bmp.Width,(uint)bmp.Height,1,0,0);}finally{bmp.UnlockBits(data);}view=f.CreateTextureView(t);return t;
    }
    private void ResetExtraSets(){foreach(var x in extraSets.Values)try{x.Dispose();}catch{}extraSets.Clear();}
    private void PrepareExtraRuntimeAssets(IntegratedDevToolsState state,string root)
    {
        root??="";
        bool wantsFx=(state?.Objects?.Any(o=>o!=null&&(o.Type.Equals("LocalBlizzard",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CellDistortion",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("EnergySwirl",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("LightningMachine",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("LightFixture",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("InsectGroup",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("BlinkingFlower",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("DandelionPatch",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("FairyParticleSettings",StringComparison.OrdinalIgnoreCase)))==true)||(state?.Effects?.Any(e=>e!=null&&(IntegratedDevToolsRuntime.NormalizeEffectName(e.Type).Equals("FairyParticles",StringComparison.OrdinalIgnoreCase)||IntegratedDevToolsRuntime.NormalizeEffectName(e.Type).Equals("SkyDandelions",StringComparison.OrdinalIgnoreCase)))==true)||IntegratedDevToolsRuntime.GetEffect("FairyParticles")!=null||IntegratedDevToolsRuntime.GetEffect("SkyDandelions")!=null;
        if(!wantsFx)return;
        if(!string.Equals(extraAssetRoot,root,StringComparison.OrdinalIgnoreCase))
        {
            ResetExtraSets();ResetLightResourceSetsBeforeFrame();try{uniNoiseView?.Dispose();}catch{}try{uniNoiseTex?.Dispose();}catch{}try{energyRingView?.Dispose();}catch{}try{energyRingTex?.Dispose();}catch{}try{lightMaskView?.Dispose();}catch{}try{lightMaskTex?.Dispose();}catch{}uniNoiseView=energyRingView=lightMaskView=null;uniNoiseTex=energyRingTex=lightMaskTex=null;extraAssetRoot=root;
        }
        if(uniNoiseTex==null)
        {
            string p=FirstExisting(Path.Combine(root,"RainWorld_Data","StreamingAssets","Illustrations","UniNoise.png"),Path.Combine(root,"Illustrations","UniNoise.png"),Path.Combine(AppContext.BaseDirectory,"Assets","runtime","UniNoise.png"));
            if(!string.IsNullOrEmpty(p)){try{uniNoiseTex=LoadTextureFile(p,out uniNoiseView);RuntimeObjectLog.WriteOnce("RUNTIME-ASSET","UniNoise","Illustrations/UniNoise.png","LocalBlizzard+CellDist","loaded "+p);}catch(Exception ex){RuntimeObjectLog.WriteOnce("RUNTIME-ASSET-ERROR","UniNoise","Illustrations/UniNoise.png","LocalBlizzard+CellDist",ex.Message);}}
            else RuntimeObjectLog.WriteOnce("ASSET-NEEDED","UniNoise","Illustrations/UniNoise.png","LocalBlizzard+CellDist","RainWorld.cs resolves Illustrations/UniNoise.png; runtime falls back to NoiseTex until found");
        }
        if(energyRingTex==null)
        {
            string p=FirstExisting(Path.Combine(root,"RainWorld_Data","StreamingAssets","Illustrations","energyRing.png"),Path.Combine(root,"Illustrations","energyRing.png"),Path.Combine(AppContext.BaseDirectory,"Assets","runtime","energyRing.png"));
            if(!string.IsNullOrEmpty(p)){try{using(var b=new System.Drawing.Bitmap(p)){energyRingW=Math.Max(1,b.Width);energyRingH=Math.Max(1,b.Height);}energyRingTex=LoadTextureFile(p,out energyRingView);RuntimeObjectLog.WriteOnce("RUNTIME-ASSET","energyRing","Illustrations/energyRing.png","EnergySwirl","loaded "+p+" size="+energyRingW+"x"+energyRingH);}catch(Exception ex){RuntimeObjectLog.WriteOnce("RUNTIME-ASSET-ERROR","energyRing","Illustrations/energyRing.png","EnergySwirl",ex.Message);}}
            else RuntimeObjectLog.WriteOnce("ASSET-NEEDED","energyRing","Illustrations/energyRing.png","EnergySwirl","RainWorld.cs resolves Illustrations/energyRing.png; EnergySwirl is skipped until found");
        }
        if(lightMaskTex==null)
        {
            string p=FirstExisting(Path.Combine(AppContext.BaseDirectory,"Assets","runtime","LightMask0.png"),Path.Combine(AppContext.BaseDirectory,"Assets","atlases","LightMask0.png"),Path.Combine(root,"RainWorld_Data","StreamingAssets","Atlases","LightMask0.png"),Path.Combine(root,"Atlases","LightMask0.png"));
            if(!string.IsNullOrEmpty(p))
            {
                try{using(var b=new System.Drawing.Bitmap(p)){lightMaskW=b.Width;lightMaskH=b.Height;}lightMaskTex=LoadTextureFile(p,out lightMaskView);ResetExtraSets();ResetLightResourceSetsBeforeFrame();RuntimeObjectLog.WriteOnce("RUNTIME-ASSET","LightMask0","Resources/Atlases/LightMask0","Redlight.RedlightLight","loaded exposed copy "+p+" size="+lightMaskW+"x"+lightMaskH);}catch(Exception ex){RuntimeObjectLog.WriteOnce("RUNTIME-ASSET-ERROR","LightMask0","Resources/Atlases/LightMask0","Redlight.RedlightLight",ex.Message);}
            }
            else if(!string.IsNullOrWhiteSpace(root))
            {
                // LightMask0 is normally a Unity Resources texture, not a loose StreamingAssets PNG.
                // The atlas cache already knows how to decode direct Unity Texture2D resources; use
                // the same source here so RedLight gets its original feathered mask automatically.
                try
                {
                    if(RainWorldUnityResourceAtlasSource.TryLoadTexture2DByName(root,"LightMask0",out System.Drawing.Bitmap raw,out string detail)&&raw!=null)
                    {
                        using(raw){lightMaskW=Math.Max(1,raw.Width);lightMaskH=Math.Max(1,raw.Height);lightMaskTex=LoadTextureBitmap(raw,out lightMaskView);}
                        ResetExtraSets();ResetLightResourceSetsBeforeFrame();RuntimeObjectLog.WriteOnce("RUNTIME-ASSET","LightMask0","Resources/Atlases/LightMask0","Redlight.RedlightLight",detail+"; loaded direct Unity resource size="+lightMaskW+"x"+lightMaskH);
                    }
                }
                catch(Exception ex){RuntimeObjectLog.WriteOnce("RUNTIME-ASSET-ERROR","LightMask0","Resources/Atlases/LightMask0","Redlight.RedlightLight",ex.GetType().Name+": "+ex.Message);}
            }
        }
        // Futile sprites used by exact insect/flower renderers.
        var wanted=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(state?.Objects!=null)foreach(var o in state.Objects)if(o!=null)
        {
            if(o.Type.Equals("BlinkingFlower",StringComparison.OrdinalIgnoreCase)){wanted.Add("Circle20");wanted.Add("SnailShellA");wanted.Add("SnailShellB");wanted.Add("Cicada0body");}
            if(o.Type.Equals("InsectGroup",StringComparison.OrdinalIgnoreCase)){wanted.Add("Circle20");wanted.Add("tinyStar");}
            if(o.Type.Equals("DandelionPatch",StringComparison.OrdinalIgnoreCase)&&IntegratedDevToolsRuntime.GetEffect("SkyDandelions")!=null)wanted.Add("SkyDandelion");
        }
        // SkyDandelions itself draws SkyDandelion even when the room has no DandelionPatch.
        // Prepare it before the CommandList begins; DrawFutileSprite intentionally never lazy-loads GPU assets mid-frame.
        if(IntegratedDevToolsRuntime.GetEffect("SkyDandelions")!=null)wanted.Add("SkyDandelion");
        if(IntegratedDevToolsRuntime.GetEffect("FairyParticles")!=null)
        {
            string[] fairyAssets={"Circle20","SkyDandelion","mouseEyeA5","mouseSparkB","LizardBubble3","LizardBubble6","LizardBubble7","DangleFruit2A","JellyFish2A","LizardArm_20","LizardArm_10","Pebble12","deerEyeA"};
            foreach(string a in fairyAssets)wanted.Add(a);for(int i=0;i<7;i++)wanted.Add("haloGlyph"+i.ToString(CultureInfo.InvariantCulture));for(int i=0;i<13;i++)wanted.Add("BigGlyph"+i.ToString(CultureInfo.InvariantCulture));
        }
        atlasCache.PrepareMany(wanted);
        foreach(string n in wanted)
        {
            bool loaded=atlasCache.TryGetLoaded(n,out var e)&&e?.View!=null;
            if(loaded&&!spriteResourceSets.ContainsKey(e.View))spriteResourceSets[e.View]=f.CreateResourceSet(new ResourceSetDescription(texLayout,e.View,gd.PointSampler));
            if(IntegratedDevToolsRuntime.GetEffect("FairyParticles")!=null && (n.StartsWith("haloGlyph",StringComparison.OrdinalIgnoreCase)||n.StartsWith("BigGlyph",StringComparison.OrdinalIgnoreCase)||new[]{"Circle20","SkyDandelion","mouseEyeA5","mouseSparkB","LizardBubble3","LizardBubble6","LizardBubble7","DangleFruit2A","JellyFish2A","LizardArm_20","LizardArm_10","Pebble12","deerEyeA"}.Contains(n,StringComparer.OrdinalIgnoreCase)))
                RuntimeObjectLog.WriteOnce("FAIRY-ASSET",n,"RainWorld Futile atlas","FairyParticleData.Apply","0.3.89 preload exact SpriteType dependency; loaded="+loaded);
        }
    }

    private ExtraCameraSets GetExtraSets()
    {
        if(activeCameraBindings==null)return null;if(!extraSets.TryGetValue(activeCameraBindings,out var s)){s=new ExtraCameraSets();extraSets[activeCameraBindings]=s;}return s;
    }
    private ResourceSet ExtraSet(int slot,bool useGrab)
    {
        var s=GetExtraSets();if(s==null||slot<0)return null;var arr=useGrab?s.Grab:s.Neutral;if(arr[slot]!=null)return arr[slot];
        TextureView nv=activeCameraBindings.NoiseView??extraWhiteView,n2=activeCameraBindings.Noise2View??nv,un=uniNoiseView??nv,en=energyRingView??extraWhiteView,lm=lightMaskView??extraWhiteView;
        arr[slot]=f.CreateResourceSet(new ResourceSetDescription(extraLayout,extraGlobals[slot],activeCameraBindings.LevelView,useGrab?activeCameraBindings.GrabView:neutralGrabView,activeCameraBindings.PalView,nv,n2,un,en,lm,gd.PointSampler,gd.LinearSampler));return arr[slot];
    }
    private int ReserveExtra(){if(extraCursor>=ExtraSlots){RuntimeObjectLog.WriteOnceInterpolated("GPU-DRAW-LIMIT","ExtraRuntime","Decoration","D3D11",$">{ExtraSlots} extra draws in one frame");return -1;}int slot=extraCursor++;if(extraGlobals[slot]==null)extraGlobals[slot]=f.CreateBuffer(new BufferDescription(64,BufferUsage.UniformBuffer|BufferUsage.Dynamic));return slot;}
    private void DrawExtraQuad(CommandList cl,Vector2 center,float halfW,float halfH,float rotationDeg,int kind,Vector4 p,Vector4 color,float camX,float camY,int w,int h,float time,bool additive,bool useGrab,float waterLevel=-1f,float randomOffset=0f)
    {
        int slot=ReserveExtra();if(slot<0)return;float ang=-rotationDeg*MathF.PI/180f,c=MathF.Cos(ang),s=MathF.Sin(ang);Vector2 R(Vector2 q)=>new Vector2(c*q.X-s*q.Y,s*q.X+c*q.Y)+center;
        Vector2 a=R(new(-halfW,halfH)),b=R(new(halfW,halfH)),cc=R(new(halfW,-halfH)),d=R(new(-halfW,-halfH));
        Vector2 ToNdc(Vector2 q)=>new((q.X-camX)/Math.Max(1,w)*2-1,(q.Y-camY)/Math.Max(1,h)*2-1);Vector2 Suv(Vector2 q)=>new((q.X-camX)/Math.Max(1,w),(q.Y-camY)/Math.Max(1,h));
        uint start=(uint)(slot*4);Vertex[] v={new(ToNdc(a).X,ToNdc(a).Y,0,1,Suv(a).X,Suv(a).Y),new(ToNdc(b).X,ToNdc(b).Y,1,1,Suv(b).X,Suv(b).Y),new(ToNdc(cc).X,ToNdc(cc).Y,1,0,Suv(cc).X,Suv(cc).Y),new(ToNdc(d).X,ToNdc(d).Y,0,0,Suv(d).X,Suv(d).Y)};cl.UpdateBuffer(extraVb,start*(uint)Marshal.SizeOf<Vertex>(),v);
        float[] g=new float[16];g[0]=kind;g[1]=p.X;g[2]=p.Y;g[3]=p.Z;g[4]=p.W;g[5]=time;g[6]=waterLevel;g[7]=randomOffset;g[8]=color.X;g[9]=color.Y;g[10]=color.Z;g[11]=color.W;g[12]=w;g[13]=h;g[14]=1f/Math.Max(1,w);g[15]=1f/Math.Max(1,h);cl.UpdateBuffer(extraGlobals[slot],0,g);
        var rs=ExtraSet(slot,useGrab);if(rs==null)return;cl.SetPipeline(additive?extraAddPipe:extraAlphaPipe);cl.SetVertexBuffer(0,extraVb);cl.SetIndexBuffer(extraIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,rs);cl.DrawIndexed(6,1,0,(int)start,0);
    }

    private void RenderLocalBlizzardExact(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int w,int h,MainForm.PreviewRuntimeSettingsBridge settings,RuntimeAtmosphereLayer atmosphere)
    {
        float rad=Math.Max(1,o.Handle.Length());float intensity=Math.Clamp(FieldFloat(o,"intensity",1),0,1),scale=Math.Clamp(FieldFloat(o,"scale",.5f),0,1),angle=Math.Clamp(FieldFloat(o,"angle",0),0,1)*360f;float water=-1f;if(settings!=null&&settings.WaterDepth>=0)water=Math.Clamp(settings.WaterDepth,0,1);
        DrawExtraQuad(cl,o.Pos+new Vector2(.5f,.5f),rad,rad,angle,1,new Vector4(intensity,scale,0,0),Vector4.One,camX,camY,w,h,(float)(atmosphere?.ShaderRainTime??0),false,false,water);
        RuntimeObjectLog.WriteOnce("RENDER","LocalBlizzard",o.DataClass,o.Representation,"0.3.83 LocalBlizzard.cs FSprite(rad/8, color=intensity/scale, angle) + LocalBlizzard.shader source-port; UniNoise/Noise/LevelTex/PalTex");
    }
    private void RenderCellDistortionExact(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int w,int h,RuntimeAtmosphereLayer atmosphere)
    {
        float rad=Math.Max(1,o.Handle.Length());Vector4 p=new(Math.Clamp(FieldFloat(o,"intensity",1),0,1),Math.Clamp(FieldFloat(o,"scale",.5f),0,1),Math.Clamp(FieldFloat(o,"chromaticIntensity",0),0,1),Math.Clamp(FieldFloat(o,"timeMult",0),0,1));
        DrawExtraQuad(cl,o.Pos+new Vector2(.5f,.5f),rad,rad,0,2,p,Vector4.One,camX,camY,w,h,(float)(atmosphere?.ShaderRainTime??0),false,true);
        RuntimeObjectLog.WriteOnce("RENDER","CellDistortion",o.DataClass,o.Representation,"0.3.83 CellDistortion.cs + Futile/CellDist.shader source-port; GrabPass + UniNoise");
    }
    private void RenderEnergySwirlExact(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int w,int h,RuntimeAtmosphereLayer atmosphere,Vector4 effect1,Vector4 effect2,byte[] levelPixels,byte[] paletteBytes)
    {
        if(energyRingView==null){RuntimeObjectLog.WriteOnce("SKIP","EnergySwirl",o.DataClass,o.Representation,"Illustrations/energyRing.png not available");return;}
        float rad=Math.Max(1,o.Handle.Length()),depth=Math.Clamp(FieldFloat(o,"depth",0),0,1);string ct=FieldString(o,"colorType","EffectColor1");Vector4 c=ct.Equals("White",StringComparison.OrdinalIgnoreCase)?Vector4.One:ct.Equals("EffectColor2",StringComparison.OrdinalIgnoreCase)?effect2:ct.Equals("Environment",StringComparison.OrdinalIgnoreCase)?PixelColorAtCoordinate(levelPixels,w,h,o.Pos.X-camX,o.Pos.Y-camY,paletteBytes):effect1;c.W=1;
        Vector2 p=new(MathF.Floor(o.Pos.X)+.5f,MathF.Floor(o.Pos.Y)+.5f);float runtimeTime=(float)ObjectRuntimeTime(o,atmosphere),rainTime=ObjectShaderTime(o,atmosphere);DrawExtraQuad(cl,p,rad,rad,0,3,new Vector4(depth,0,0,runtimeTime/20f),c,camX,camY,w,h,rainTime,true,false,1f/Math.Max(1,energyRingW),1f/Math.Max(1,energyRingH));
        RuntimeObjectLog.WriteOnce("RENDER","EnergySwirl",o.DataClass,o.Representation,"0.3.84 EnergySwirl.cs + Futile/EnergySwirl.shader exact getDepth sky branch + Unity _Time.x semantics (RuntimeTime/20 before shader *20); depth/colorType/LevelTex/Noise");
    }

    private static float NextRange(ref uint rng,float a,float b)=>a+(b-a)*Next01(ref rng);
    private static float VecDeg(Vector2 v)=>MathF.Atan2(v.X,v.Y)*180f/MathF.PI;
    private static Vector2 DegVec(float deg){float a=deg*MathF.PI/180f;return new Vector2(MathF.Sin(a),MathF.Cos(a));}
    private static bool WorldSolid(LevelDocument doc,Vector2 p)
    {
        int x=(int)MathF.Floor(p.X/20f),wy=(int)MathF.Floor(p.Y/20f);return RainWorldRoomSpace.RuntimeTerrainAt(doc,x,wy)==1;
    }
    private static Vector2 TraceTerrain(LevelDocument doc,Vector2 a,Vector2 b,out bool hit)
    {
        hit=false;float d=Vector2.Distance(a,b);int n=Math.Max(1,(int)MathF.Ceiling(d/5f));Vector2 dir=SafeNormalize(b-a,new Vector2(0,1));for(int i=1;i<=n;i++){Vector2 p=Vector2.Lerp(a,b,i/(float)n);if(WorldSolid(doc,p)){hit=true;return p-dir*7f;}}return b;
    }
    private void RenderLightningMachineExact(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int w,int h,RuntimeAtmosphereLayer atmosphere)
    {
        if(!lightningStates.TryGetValue(o,out var st)){st=new LightningMachineState{Rng=(uint)(Math.Abs(o.Pos.GetHashCode())|1)};lightningStates[o]=st;}double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now;double dt=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;st.Carry+=dt*40.0;int steps=Math.Min(10,(int)st.Carry);st.Carry-=steps;
        bool permanent=FieldBool(o,"permanent",false),radial=!permanent&&FieldBool(o,"radial",false),random=FieldBool(o,"random",false),light=FieldBool(o,"light",false);float chance=Math.Clamp(FieldFloat(o,"chance",.1f),0,1),width=Math.Clamp(FieldFloat(o,"width",.3f),0,1),intensity=Math.Clamp(FieldFloat(o,"intensity",.8f),0,1),lifeTime=Math.Max(.001f,Math.Clamp(FieldFloat(o,"lifeTime",.3f),0,1)),morph=Math.Clamp(FieldFloat(o,"lightningParam",1),0,1),hue=Math.Clamp(FieldFloat(o,"lightningType",1),0,1);Vector2 sp=new(FieldFloat(o,"startPoint.x",ObjectHandle(o,0).X),FieldFloat(o,"startPoint.y",ObjectHandle(o,0).Y)),ep=new(FieldFloat(o,"endPoint.x",ObjectHandle(o,1).X),FieldFloat(o,"endPoint.y",ObjectHandle(o,1).Y));
        int impactType=Math.Clamp((int)MathF.Round(FieldFloat(o,"impact",0)),0,3);
        void AddImpact(Vector2 pos,float size,bool circle)
        {
            if(size<=0)return;float lifeTime=Lerp(2f,16f,size*Next01(ref st.Rng));st.Impacts.Add(new LightningImpactState{Pos=pos,Size=size,Life=1f,LifeTime=Math.Max(1f,lifeTime),Color=Hsl(hue-.0001f,1,.6f),Circle=circle});
        }
        void Spawn(Vector2 aa,Vector2 bb,bool perma)
        {
            bool terrain;bb=TraceTerrain(doc,aa,bb,out terrain);var bolt=new LightningBoltState{A=aa,B=bb,Life=1f,RandomOffset=Next01(ref st.Rng)};if(perma)st.Permanent=bolt;else st.Bolts.Add(bolt);
            // LightningMachine.Strike(): impacts are only created for momentary bolts.
            if(!perma){if(impactType==1&&terrain)AddImpact(bb,intensity*width*.5f,terrain);if(impactType>1){AddImpact(bb,intensity*width,terrain);if(impactType==3)AddImpact(aa,intensity*width,terrain);}}
        }
        for(int k=0;k<steps;k++)
        {
            float prob=chance*chance;
            if(permanent){Vector2 aa=o.Pos+sp,bb=o.Pos+ep;if(st.Permanent==null)Spawn(aa,bb,true);else{bool terrain;st.Permanent.A=aa;st.Permanent.B=TraceTerrain(doc,aa,bb,out terrain);st.Permanent.Life=1;}}
            else
            {
                bool fire=false;if(random)fire=Next01(ref st.Rng)<=prob;else{st.Counter+=prob;if(st.Counter>1){st.Counter=0;fire=true;}}
                if(radial){Vector2 v=sp,ve=ep;float deg=VecDeg(v);float max=((VecDeg(RwRotate(ve,-deg))%360)+360)%360;float rr=NextRange(ref st.Rng,v.Length(),ve.Length());Vector2 target=o.Pos+RwRotate(new Vector2(0,rr),deg+NextRange(ref st.Rng,0,max));if(fire)Spawn(o.Pos,target,false);}else if(fire)Spawn(o.Pos+sp,o.Pos+ep,false);
            }
            for(int i=st.Bolts.Count-1;i>=0;i--){st.Bolts[i].Life-=1f/(lifeTime*30f);if(st.Bolts[i].Life<=0)st.Bolts.RemoveAt(i);}
            for(int i=st.Impacts.Count-1;i>=0;i--){st.Impacts[i].Life=Math.Max(0,st.Impacts[i].Life-1f/st.Impacts[i].LifeTime);if(st.Impacts[i].Life<=0)st.Impacts.RemoveAt(i);}
        }
        void DrawBolt(LightningBoltState b,bool perma)
        {
            Vector2 d=b.B-b.A;float dist=d.Length();if(dist<1)return;float Length=dist*.075f;float boltWidth=width*30f;float easeOut=1-MathF.Pow(1-Math.Clamp(Length/50f,0,1),2);float easeWidth=1-MathF.Pow(1-Math.Clamp(boltWidth,0,1),2);float num=Lerp(boltWidth,boltWidth*easeOut,easeWidth);float fullW=Math.Max(2,num*16f),fullH=Math.Max(2,Length*1.03f*16f);Vector2 center=(b.A+b.B)*.5f;float rot=VecDeg(d);float life=perma?1:Math.Clamp(b.Life,0,1);float rainTime=ObjectShaderTime(o,atmosphere);DrawExtraQuad(cl,center,fullW*.5f,fullH*.5f,rot,4,new Vector4(life*intensity,morph,hue,0),Vector4.One,camX,camY,w,h,rainTime,true,false,-1,b.RandomOffset);if(light&&width>0){Vector4 lc=Hsl(hue-.0001f,1,.6f);RenderExplicitLight(cl,center,(num+Length*.3f)*(1+intensity)*8f,lc,life*intensity,camX,camY,w,h,false);}
        }
        if(st.Permanent!=null)DrawBolt(st.Permanent,true);foreach(var b in st.Bolts)DrawBolt(b,false);
        foreach(var im in st.Impacts)
        {
            float pulse=MathF.Sqrt(Math.Max(0,MathF.Sin(im.Life*MathF.PI)));float size=Lerp(20f,120f,MathF.Pow(Math.Max(0,im.Size),1.5f));
            RenderExplicitLight(cl,im.Pos,pulse*size*4f,im.Color,pulse*.8f,camX,camY,w,h,false);
            RenderExplicitLight(cl,im.Pos,pulse*size*4f,im.Color,pulse*.16f,camX,camY,w,h,true);
        }
        RuntimeObjectLog.WriteOnce("RENDER","LightningMachine",o.DataClass,o.Representation,"0.3.83 LightningMachine.Update/Strike chance^2/permanent/radial + terrain trace + impact type + LightningBolt.cs geometry + Futile/LightningBolt.shader; visual impact LightSource/FlatLight core; audio/spark particles omitted from standalone preview");
    }

    private static float InsectDensity(string type)=>type.Equals("FireFly",StringComparison.OrdinalIgnoreCase) ? .8f : type.Equals("Ant",StringComparison.OrdinalIgnoreCase) ? 6f : type.Equals("WaterGlowworm",StringComparison.OrdinalIgnoreCase) ? .33f : type.Equals("Wasp",StringComparison.OrdinalIgnoreCase) ? .15f : 1f;
    private void RenderInsectGroupExact(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int w,int h,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        string type=FieldString(o,"insectType","RockFlea");float density=Math.Clamp(FieldFloat(o,"density",.5f),0,1),rad=Math.Max(1,o.Handle.Length());if(!insectStates.TryGetValue(o,out var st)||!st.Type.Equals(type,StringComparison.OrdinalIgnoreCase)||MathF.Abs(st.Rad-rad)>.1f||MathF.Abs(st.Density-density)>.001f||Vector2.DistanceSquared(st.Center,o.Pos)>1)
        {
            st=new InsectSwarmState{Type=type,Rad=rad,Density=density,Center=o.Pos,Rng=(uint)(Math.Abs(HashCode.Combine(o.Pos.X,o.Pos.Y,type))|1)};int count=2+(int)(MathF.PI*Lerp(rad,150f,.5f)*2f*(InsectDensity(type)*density)/50f);for(int i=0;i<count;i++){Vector2 p=o.Pos+RandomUnit(ref st.Rng)*(rad*Next01(ref st.Rng)+rad*.1f*MathF.Pow(Next01(ref st.Rng),3));if(WorldSolid(doc,p))continue;st.Members.Add(new InsectParticle{Base=p,Pos=p,Phase=Next01(ref st.Rng)*MathF.PI*2,Speed=NextRange(ref st.Rng,.7f,1.6f),Scale=NextRange(ref st.Rng,.65f,1.2f),Seed=st.Rng});}insectStates[o]=st;
        }
        float time=(float)ObjectRuntimeTime(o,atmosphere);Vector4 black=PalettePixel(paletteBytes,2,7);black.W=1;Vector4 effect=PalettePixel(paletteBytes,30,5);effect.W=1;
        foreach(var m in st.Members)
        {
            // Spawn extent is source-exact: Rad*Random + 0.1*Rad*Random^3, intentionally reaching ~1.1*Rad.
            // Swarm.Initiate deliberately seeds members as far as ~1.1*Rad. Do NOT clip them to
            // the gizmo: CosmeticInsect.OutOfBounds is only a boolean consulted by each species AI.
            Vector2 drift=new(MathF.Sin(time*m.Speed+m.Phase),MathF.Cos(time*m.Speed*.73f+m.Phase*.61f));Vector2 p=m.Base+drift*(3f+rad*.025f);m.Pos=p;
            float rot=(time*m.Speed*90+m.Phase*57.29578f)%360f;
            if(type.Equals("FireFly",StringComparison.OrdinalIgnoreCase))
            {
                float glow=.5f+.5f*MathF.Sin(time*m.Speed*3.1415927f+m.Phase);Vector4 fc=new(1,Lerp(.6f,.8f,.5f+.5f*MathF.Sin(m.Phase)),0,1);
                DrawFutileSprite(cl,"pixel",p,2f*m.Scale,Math.Max(2f,3.1f*m.Scale),rot,fc,.5f,0f,camX,camY,w,h);
                RenderExplicitLight(cl,p,(60f+20f*glow)*m.Scale,fc,.15f-.1f*glow,camX,camY,w,h,false);
            }
            else if(type.Equals("TinyDragonFly",StringComparison.OrdinalIgnoreCase))
            {
                Vector4 tc=Lerp(new Vector4(.2f,.9f,.45f,1),black,.2f);DrawFutileSprite(cl,"pixel",p,2f*m.Scale,7f*m.Scale,rot,tc,.5f,.2f,camX,camY,w,h);
                DrawFutileSprite(cl,"pixel",p,1f*m.Scale,5f*m.Scale,rot-90f,new Vector4(1,1,1,.45f),.5f,-.5f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,5f*m.Scale,rot+90f,new Vector4(1,1,1,.45f),.5f,-.5f,camX,camY,w,h);
            }
            else if(type.Equals("RockFlea",StringComparison.OrdinalIgnoreCase))
            {
                DrawFutileSprite(cl,"Circle20",p,.225f*m.Scale,.3f*m.Scale,rot,black,.5f,.2f,camX,camY,w,h);
                DrawFutileSprite(cl,"pixel",p,1f*m.Scale,5f*m.Scale,rot-45f,black,.5f,0f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,5f*m.Scale,rot+45f,black,.5f,0f,camX,camY,w,h);
            }
            else if(type.Equals("GrassHopper",StringComparison.OrdinalIgnoreCase))
            {
                DrawFutileSprite(cl,"pixel",p,1.2f*m.Scale,6f*m.Scale,rot,Lerp(black,effect,.65f),.5f,.2f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,3f*m.Scale,rot-45f,black,.5f,0f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,3f*m.Scale,rot+45f,black,.5f,0f,camX,camY,w,h);
            }
            else if(type.Equals("RedSwarmer",StringComparison.OrdinalIgnoreCase))
            {
                Vector4 rc=new(1,.08f,.03f,1);DrawFutileSprite(cl,"Circle20",p,.15f*m.Scale,.3f*m.Scale,rot,rc,.5f,.3f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,11f*m.Scale,rot,rc,.5f,0f,camX,camY,w,h);DrawFutileSprite(cl,"tinyStar",p,.25f*m.Scale,.25f*m.Scale,-rot,new Vector4(1,.3f,.1f,.8f),.5f,.5f,camX,camY,w,h);
            }
            else if(type.Equals("Ant",StringComparison.OrdinalIgnoreCase))DrawFutileSprite(cl,"pixel",p,2f*m.Scale,4f*m.Scale,rot,Lerp(black,effect,.35f),.5f,.5f,camX,camY,w,h);
            else if(type.Equals("Beetle",StringComparison.OrdinalIgnoreCase))
            {
                DrawFutileSprite(cl,"Circle20",p,.175f*m.Scale,.3f*m.Scale,rot,black,.5f,.2f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,5f*m.Scale,rot-70f,new Vector4(1,1,1,.35f),.5f,-1f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,5f*m.Scale,rot+70f,new Vector4(1,1,1,.35f),.5f,-1f,camX,camY,w,h);
            }
            else if(type.Equals("Wasp",StringComparison.OrdinalIgnoreCase))
            {
                DrawFutileSprite(cl,"Circle20",p,.15f*m.Scale,.25f*m.Scale,rot,black,.5f,-.2f,camX,camY,w,h);DrawFutileSprite(cl,"Circle20",p,.125f*m.Scale,.2f*m.Scale,rot,black,.5f,.7f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,5f*m.Scale,rot,black,.5f,0f,camX,camY,w,h);
            }
            else if(type.Equals("Moth",StringComparison.OrdinalIgnoreCase))
            {
                DrawFutileSprite(cl,"Circle20",p,.125f*m.Scale,.25f*m.Scale,rot,black,.5f,.2f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,6f*m.Scale,rot-55f,new Vector4(1,1,1,.35f),.5f,-.1f,camX,camY,w,h);DrawFutileSprite(cl,"pixel",p,1f*m.Scale,6f*m.Scale,rot+55f,new Vector4(1,1,1,.35f),.5f,-.1f,camX,camY,w,h);
            }
            else if(type.Equals("WaterGlowworm",StringComparison.OrdinalIgnoreCase))
            {
                Vector4 wc=new(.4f,1f,.9f,.9f);for(int seg=0;seg<4;seg++){Vector2 sp=p-DegVec(rot)*(seg*3f*m.Scale);DrawFutileSprite(cl,"Circle20",sp,.12f*m.Scale,.18f*m.Scale,rot,wc,.5f,.3f,camX,camY,w,h);}
            }
            else DrawFutileSprite(cl,"pixel",p,2f*m.Scale,Math.Max(2f,3.1f*m.Scale),rot,black,.5f,0f,camX,camY,w,h);
        }
        if(st.Members.Count==0)RuntimeObjectLog.WriteOnceInterpolated("INSECTGROUP-ZERO","InsectGroup",o.DataClass,o.Representation,$"Swarm.Initiate produced zero legal non-solid spawn positions for type={type}, Rad={rad:0.##}, density={density:0.###}; move/expand the gizmo into open room space");
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","InsectGroup",o.DataClass,o.Representation,$"0.3.85 FORCED-LIVE Room.Loaded InsectCoordinator.AddGroup + NowViewed/Swarm.Initiate bypass; exact count+density+spawn extent (up to 1.1*Rad); type={type}; members={st.Members.Count}; built-in Futile pixel primitive no longer depends on atlas metadata");
    }

    private void RenderBlinkingFlowerExact(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int w,int h,RuntimeAtmosphereLayer atmosphere,byte[] levelPixels,byte[] paletteBytes)
    {
        if(!flowerStates.TryGetValue(o,out var st))
        {
            st=new BlinkFlowerState();flowerStates[o]=st;
        }
        float now=(float)ObjectRuntimeTime(o,atmosphere);
        if(!st.Init)
        {
            // BlinkingFlower ctor seeds these values from AbstractPhysicalObject.ID.RandomSeed.
            // The editor has no AbstractPhysicalObject, so use a stable per-placement seed while
            // preserving every vanilla distribution/range.
            uint r=(uint)(Math.Abs(HashCode.Combine(o.Pos.X,o.Pos.Y))|1);
            st.Size=NextRange(ref r,.85f,1.25f);st.LeafOffset=NextRange(ref r,-90,90);st.LeafLength=NextRange(ref r,.9f,1.1f);st.LeafWidth=NextRange(ref r,.9f,1.1f);st.PetalOffset=NextRange(ref r,-90,90);
            float q=Next01(ref r);st.Petals=q<.15f?(Next01(ref r)<.5f?5:7):6;
            q=Next01(ref r);st.Leaves=q<.3f?(Next01(ref r)<.5f?2:4):3;
            st.PetalLength=NextRange(ref r,.9f,1.1f);st.PetalWidth=NextRange(ref r,.9f,1.1f);st.StartTime=now;st.Init=true;
        }

        // In vanilla, a newly loaded flower with no nearby creature eventually closes completely.
        // DevTools cannot create its AbstractPhysicalObject live. To make the placed object inspectable
        // without inventing a new pose, emulate the *existing vanilla nearby-creature branch*: flag=true,
        // closeCounter>0 => petals approach 160, leaves approach 0, flowerVisible=1.
        float pet=160f,leaf=0f,vis=1f;
        Vector2 pos=new Vector2(MathF.Floor(o.Pos.X/20f)*20f+10f,MathF.Floor(o.Pos.Y/20f)*20f+10f);
        Vector2 lookDir=Vector2.UnitY;
        Vector4 env=PixelColorAtCoordinate(levelPixels,w,h,pos.X-camX,pos.Y-camY,paletteBytes);
        Vector4 black=PalettePixel(paletteBytes,2,7);black.W=1;
        Vector4 pal2=PalettePixel(paletteBytes,30,2);pal2.W=1;
        Vector4 inv2=new Vector4(1-pal2.X,1-pal2.Y,1-pal2.Z,1);
        Vector4 drop1=Lerp(Lerp(inv2,black,.3f),env,.1f),drop2=Lerp(Lerp(pal2,black,.3f),env,.1f),leafCol=Lerp(env,black,.25f+.35f*vis);
        Vector4 eyeColor=new(.5f,.5f,.5f,1);

        bool ok=true;
        ok&=DrawFutileSprite(cl,"Circle20",pos,.5f*st.Size*vis,.5f*st.Size*vis,0,env,.5f,.5f,camX,camY,w,h);
        ok&=DrawFutileSprite(cl,"Circle20",pos+lookDir*st.Size*vis,.3f*st.Size*vis,.3f*st.Size*vis,0,eyeColor,.5f,.5f,camX,camY,w,h);
        for(int i=0;i<st.Petals;i++)
        {
            float baseDeg=360f*(i+1)/st.Petals+st.PetalOffset;Vector2 pp=pos+DegVec(baseDeg)*(6f*st.Size*vis);
            ok&=DrawFutileSprite(cl,"SnailShellA",pp,st.Size*.35f*st.PetalWidth*vis,.4f*st.Size*st.PetalLength*vis,baseDeg+pet,drop1,.5f,.25f,camX,camY,w,h);
            ok&=DrawFutileSprite(cl,"SnailShellB",pp,st.Size*.35f*st.PetalWidth*vis,.4f*st.Size*st.PetalLength*vis,baseDeg+pet,drop2,.5f,.25f,camX,camY,w,h);
        }
        for(int i=0;i<st.Leaves;i++)
        {
            float deg=360f*(i+1)/st.Leaves+st.LeafOffset;Vector2 lp=pos+DegVec(deg)*(3f*st.Size);
            ok&=DrawFutileSprite(cl,"Cicada0body",lp,st.Size*.7f*st.LeafWidth,.55f*st.Size*st.LeafLength,deg+leaf,leafCol,.5f,.5f,camX,camY,w,h);
        }
        if(!ok)RuntimeObjectLog.WriteOnce("BLINKINGFLOWER-ASSET-MISSING","BlinkingFlower",o.DataClass,o.Representation,"runtime was forced live, but one or more exact Futile elements (Circle20/SnailShellA/SnailShellB/Cicada0body) are not exposed by the installed Rain World atlas metadata");
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","BlinkingFlower",o.DataClass,o.Representation,$"0.3.85 FORCED-LIVE AbstractPhysicalObject/PlaceInRoom bypass; vanilla visible nearby-creature branch; exact sprite topology; petals={st.Petals}, leaves={st.Leaves}");
    }

    private void SampleRedlightRuntime(IntegratedDevToolsState.ObjectInstance o,int authoredSeed,RuntimeAtmosphereLayer atmosphere,bool gravityDependent,float noElectricity,out float maskRad,out float maskAlpha,out float flatRad,out float flatAlpha)
    {
        noElectricity=Math.Clamp(noElectricity,0f,1f);
        if(!redlightStates.TryGetValue(o,out var st))
        {
            float ox=o==null?0f:o.Pos.X,oy=o==null?0f:o.Pos.Y;
            uint rng=unchecked((uint)HashCode.Combine(ox,oy,authoredSeed,"Redlight"))|1u;
            st=new RedlightRuntimeState{Rng=rng,Sin=Next01(ref rng),FlickerWait=(int)(Next01(ref rng)*700f),LastGravityDependent=gravityDependent};st.Rng=rng;
            st.Powered=noElectricity>.5f||!gravityDependent; // Redlight ctor
            float wave=.5f+.5f*MathF.Sin(st.Sin*MathF.PI*2f);
            st.MaskRad=st.LastMaskRad=Lerp(290f,310f,wave)*.16f;
            float powerMul=gravityDependent?noElectricity:1f;
            st.MaskAlpha=st.LastMaskAlpha=Lerp(.9f,1f,.5f+.5f*MathF.Sin(st.Sin*MathF.PI*2f)*Next01(ref st.Rng))*powerMul;
            st.FlatRad=st.LastFlatRad=Lerp(28f,32f,Next01(ref st.Rng));st.FlatAlpha=st.LastFlatAlpha=.25f*powerMul;st.Init=true;
            redlightStates[o]=st;
        }
        else if(st.LastGravityDependent!=gravityDependent)
        {
            // In the game gravityDependent is fixed in the constructor. DevTools can toggle the effect
            // live, so treat that as a room reload and re-establish the constructor's powered state.
            st.LastGravityDependent=gravityDependent;st.Powered=noElectricity>.5f||!gravityDependent;
        }
        double now=atmosphere?.RuntimeTime??0.0;
        if(st.LastTime<0)st.LastTime=now-1.0/40.0;
        double ticks=Math.Max(0.0,now-st.LastTime)*40.0+st.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,24);st.Carry=ticks-Math.Floor(ticks);st.LastTime=now;
        float switchOn=authoredSeed/100f;
        for(int step=0;step<steps;step++)
        {
            st.LastMaskRad=st.MaskRad;st.LastMaskAlpha=st.MaskAlpha;st.LastFlatRad=st.FlatRad;st.LastFlatAlpha=st.FlatAlpha;
            if(gravityDependent)
            {
                if(!st.Powered)
                {
                    st.MaskAlpha=0f;st.FlatAlpha=0f;
                    // Literal Redlight.Update gate: enough NoElectricity + a seed-controlled random chance.
                    float threshold=Lerp(.65f,.95f,switchOn);
                    float chance=1f/Lerp(20f,80f,switchOn);
                    if(noElectricity<=threshold||Next01(ref st.Rng)>=chance)continue;
                    st.Powered=true;st.Flicker=1+(int)(Next01(ref st.Rng)*14f);
                }
                else if(noElectricity<.6f&&Next01(ref st.Rng)<.05f)st.Powered=false;
            }
            float num1=gravityDependent?noElectricity:1f;
            st.FlickerWait--;
            st.Sin+=1f/Lerp(60f,80f,Next01(ref st.Rng));
            float wave=.5f+.5f*MathF.Sin(st.Sin*MathF.PI*2f);
            st.MaskRad=Lerp(290f,310f,wave)*.16f;
            if(st.FlickerWait<1){st.FlickerWait=(int)(Next01(ref st.Rng)*700f);st.Flicker=1+(int)(Next01(ref st.Rng)*14f);}
            if(st.Flicker>0)
            {
                st.Flicker--;
                if(Next01(ref st.Rng)<1f/3f)
                {
                    float num=MathF.Sqrt(Next01(ref st.Rng));st.MaskAlpha=num*num1;st.FlatAlpha=num*.25f*num1;st.FlatRad=num*30f;
                }
            }
            else
            {
                st.MaskAlpha=Lerp(.9f,1f,.5f+.5f*MathF.Sin(st.Sin*MathF.PI*2f)*Next01(ref st.Rng))*num1;
                st.FlatAlpha=.25f*num1;st.FlatRad=Lerp(28f,32f,Next01(ref st.Rng));
            }
        }
        float ts=Math.Clamp((float)st.Carry,0f,1f);
        maskRad=Lerp(st.LastMaskRad,st.MaskRad,ts);maskAlpha=Lerp(st.LastMaskAlpha,st.MaskAlpha,ts);
        flatRad=Lerp(st.LastFlatRad,st.FlatRad,ts);flatAlpha=Lerp(st.LastFlatAlpha,st.FlatAlpha,ts);
    }

    private bool RenderRedlightMaskExact(CommandList cl,Vector2 pos,float rad,float alpha,float camX,float camY,int w,int h)
    {
        if(lightMaskView==null)return false;
        // Assembly: Redlight.RedlightLight is a normal LightSource whose ONLY override is
        // ElementName => "LightMask0". Therefore it must run through the literal LightSource.shader,
        // not a hand-authored red-light approximation. CircularSprite keeps the element's native
        // dimensions and LightSource.DrawSprites applies scale = rad / 8.
        float halfW=Math.Max(1,lightMaskW*(rad/8f)*.5f),halfH=Math.Max(1,lightMaskH*(rad/8f)*.5f);
        RenderExplicitLight(cl,pos,rad,new Vector4(1,0,0,1),alpha,camX,camY,w,h,false,true,halfW,halfH);
        return true;
    }

    private void DisposeExtraRuntime()
    {
        foreach(var s in extraSets.Values)try{s.Dispose();}catch{}extraSets.Clear();foreach(var b in extraGlobals??Array.Empty<DeviceBuffer>())try{b?.Dispose();}catch{}try{extraIb?.Dispose();}catch{}try{extraVb?.Dispose();}catch{}try{extraAlphaPipe?.Dispose();}catch{}try{extraAddPipe?.Dispose();}catch{}try{extraLayout?.Dispose();}catch{}try{extraVs?.Dispose();}catch{}try{extraPs?.Dispose();}catch{}try{uniNoiseView?.Dispose();}catch{}try{uniNoiseTex?.Dispose();}catch{}try{energyRingView?.Dispose();}catch{}try{energyRingTex?.Dispose();}catch{}try{lightMaskView?.Dispose();}catch{}try{lightMaskTex?.Dispose();}catch{}try{extraWhiteView?.Dispose();}catch{}try{extraWhiteTex?.Dispose();}catch{}
    }
}
