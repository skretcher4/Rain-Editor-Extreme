using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Runtime port of the SnowSource -> RoomCamera.UpdateSnowLight -> LevelSnow/DisplaySnow path.
// The original game packs up to 20 SnowSource objects into a 7x7 _SnowSources texture. Here we
// keep the same values in a cbuffer and execute the LevelSnow + DisplaySnow math in one pass.
// This avoids a lossy fake overlay while still matching the source data and shader equations.
internal sealed class RainWorldSnowSourceRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { public Vector2 Pos,UV; public Vertex(float x,float y,float u,float v){Pos=new(x,y);UV=new(u,v);} }

    [ComImport, Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob { [PreserveSig] IntPtr GetBufferPointer(); [PreserveSig] UIntPtr GetBufferSize(); }
    [DllImport("d3dcompiler_47.dll", CallingConvention=CallingConvention.StdCall)]
    private static extern int D3DCompile(IntPtr pSrcData, UIntPtr SrcDataSize,[MarshalAs(UnmanagedType.LPStr)]string pSourceName,IntPtr pDefines,IntPtr pInclude,[MarshalAs(UnmanagedType.LPStr)]string pEntrypoint,[MarshalAs(UnmanagedType.LPStr)]string pTarget,uint Flags1,uint Flags2,out IntPtr ppCode,out IntPtr ppErrorMsgs);

    // Fused version of Rain World's LevelSnowShader + DisplaySnowShader for the SnowSource path.
    private const string Hlsl=@"
cbuffer SnowGlobals:register(b0)
{
    float4 _SnowInfo;       // count, RAIN, cloudsSpeed, fogAmount
    float4 _ScreenInfo;     // width, height, 1/width, 1/height
    float4 _SnowData[40];   // 2 float4 per source: xy normalized screen pos, z radius, w intensity; x noisiness, y shape
    float4 _SnowMode;       // x=1: emit the actual LevelSnowShader _SnowTex payload instead of DisplaySnow
};
Texture2D _LevelTex:register(t0);
Texture2D _GrabTexture:register(t1);
Texture2D _PalTex:register(t2);
Texture2D _NoiseTex:register(t3);
Texture2D _NoiseTex2:register(t4);
SamplerState _Point:register(s0);
SamplerState _Linear:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;}; struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;return o;}
float GetDepth(float a){a=saturate(a);if(a>=.99999)return 255;a=round(a*255);float shadows=(step(a,90)*-1+1)*90;return fmod(a-shadows-1,30);}
float GetShadows(float a){a*=255;return (step(round(a),90)*-1+1);}
float easeOutCubic(float t){t=t-1;return t*t*t+1;}
float4 PSMain(VO i):SV_Target
{
    float2 uv=i.uv;
    float2 grabUV=float2(uv.x,1-uv.y);
    float4 baseCol=_GrabTexture.Sample(_Linear,grabUV);
    int sourceCount=(int)_SnowInfo.x;
    if(sourceCount<=0)return _SnowMode.x>.5?float4(0,0,0,1):baseCol;

    float ratio=_ScreenInfo.x/_ScreenInfo.y; // LevelSnowShader: texelSize.y / texelSize.x == width / height
    float snowIntensity=1,snowNoise=1,circle=1;
    float noiseX=_NoiseTex2.Sample(_Linear,uv).x;
    float noise0=_NoiseTex.Sample(_Linear,uv*2).x+noiseX*.3;
    [loop] for(int o=0;o<20;o++)
    {
        if(o>=sourceCount)break;
        float4 d0=_SnowData[o*2]; float4 d1=_SnowData[o*2+1];
        float rad=max(d0.z/400.0,0.0001); // vanilla Decode(rad/1600)*4
        float2 snowcoord=uv/rad; float2 coord=d0.xy/rad;
        circle=smoothstep(.5,.4,abs(snowcoord.x*ratio-coord.x*ratio));
        circle=1-clamp(circle*smoothstep(.5,.4,abs(snowcoord.y-coord.y)),0,1);
        int shape=(int)round(d1.y);

        // EXACT Rain World 1.11.8 LevelSnowShader radial source math.
        // No editor-only hard cutoff and no invented edge fade. PackSnowData stores Rad/1600;
        // the shader decodes that and multiplies by 4, so rad == Rad/400 in UV-space. With
        // ratio = width/height, the length below is exactly worldDistance / (2 * Rad).
        // This is copied from LevelSnowShader.shader lines 190-200.
        if(shape>=1&&shape<4)
            circle=saturate(easeOutCubic(length(float2(snowcoord.x*ratio-coord.x*ratio,snowcoord.y-coord.y))));
        if(shape==2)circle=clamp(circle+smoothstep(_ScreenInfo.w*3,_ScreenInfo.w*30,abs(uv.y-coord.y*rad)),0,1);
        if(shape==3)circle=clamp(circle+smoothstep(_ScreenInfo.z*3,_ScreenInfo.z*30,abs(uv.x-coord.x*rad)),0,1);
        if(shape==4){snowIntensity=clamp(snowIntensity-lerp(1-d0.w,1,circle)+1,0,1);snowNoise=clamp(snowNoise-lerp(1-d1.x,1,circle)+1,0,1);}
        else {snowIntensity*=clamp(lerp(1-d0.w,1,circle),0,1);snowNoise*=clamp(lerp(1-d1.x,1,circle),0,1);}
    }
    float input=1-snowIntensity,input2=1-snowNoise;
    if(input<=0.00001)return _SnowMode.x>.5?float4(0,0,0,1):baseCol;

    float2 texel=_ScreenInfo.zw;
    float level=_LevelTex.Sample(_Point,uv).x;
    float col=GetDepth(level);
    float thicOffset=2+trunc(8*clamp(input*1.5*noise0*.7,0,1));
    [loop]for(int b=0;b<10;b++)if(b<thicOffset)col=max(col,GetDepth(_LevelTex.Sample(_Point,float2(uv.x,uv.y+texel.y*b)).x));
    float col2=0,col3=col,col4=col,col5=col;
    float noise=_NoiseTex.Sample(_Linear,float2(uv.x,uv.y+col*.03)*4).x;
    float noise1=_NoiseTex.Sample(_Linear,uv*5).x;
    float noisemix=noise1-lerp(.25,.3,noise);
    float shadows=GetShadows(level);
    float height=clamp(lerp(input,input-noisemix-.15*(1-input),(.5-input*.5)+input2)*20,0,20);
    if(height<=0.001)return _SnowMode.x>.5?float4(0,0,0,1):baseCol;
    float tsg=0,sg=0;
    [loop]for(int c=0;c<20;c++)if(c<height)
    {
        float tex=_LevelTex.Sample(_Point,float2(uv.x,uv.y-texel.y*c)).x;
        col2=GetDepth(tex);
        float tex2=_LevelTex.Sample(_Point,float2(uv.x-texel.x*trunc(c*.35),uv.y-texel.y*c)).x;
        float tex3=_LevelTex.Sample(_Point,float2(uv.x+texel.x*trunc(c*.35),uv.y-texel.y*c)).x;
        col4=min(col4,GetDepth(tex2));col5=min(col5,GetDepth(tex3));col2=max(col5,max(col4,col2));
        shadows=max(shadows,GetShadows(tex));col3=min(col3,col2);sg=max(sg,(-step(tsg-col3,.001)+1)*c);tsg=col3;
    }
    col3=trunc(col3);col=trunc(col);
    if(col==col3)return _SnowMode.x>.5?float4(0,0,0,1):baseCol;
    float shadowGradient=clamp(trunc((sg/max(height,.001))*3)/3*.3529,0,1);
    // LevelSnowShader.shader:312. DustPuff/SporesSnow samples channel Y from this exact
    // intermediate texture in its VERTEX shader, so preserve the packed depth/shadow X too.
    if(_SnowMode.x>.5)return float4(clamp((col3+1)/255.0+shadows*90.0/255.0+shadowGradient,0,1),1,0,1);
    float depth=clamp(col3,0,29);
    float shadow=_NoiseTex.Sample(_Linear,float2(uv.x*.5+_SnowInfo.y*.1*_SnowInfo.z-.003*depth,1-uv.y*.5+_SnowInfo.y*.2*_SnowInfo.z-.003*depth)).x;
    shadow=.5+sin(frac(shadow+_SnowInfo.y*.1*_SnowInfo.z-uv.y)*6.2831853)*.5;
    shadow=clamp((shadow-.5)*6+.5,0,1);
    float4 snow=_PalTex.Sample(_Linear,float2(depth*.03333*.9375,.125+shadowGradient*.0625));
    float4 snowLight=_PalTex.Sample(_Linear,float2(depth*.03333*.9375,.57+shadowGradient*.0625));
    snow=lerp(snow,snowLight,(1-shadow)*shadows);
    snow+=.2+shadowGradient*.1;
    // DisplaySnowShader does not alpha-fade snow according to source strength. Source strength has
    // already changed `height` above; once LevelSnow produced snow at this pixel, DisplaySnow draws
    // that snow normally (SnowTex.y is effectively a binary snow mask / alpha-test).  Returning the
    // final snow colour directly preserves the volumetric/thickness falloff instead of a ghost fade.
    return float4(snow.rgb,1);
}";

    private readonly GraphicsDevice gd; private readonly ResourceFactory f; private readonly Shader vs,ps; private readonly Pipeline pipe; private readonly ResourceLayout layout; private readonly DeviceBuffer vb,ib,globals;
    private sealed class SnowSetVariant : IDisposable
    {
        public Texture Level,Grab,Palette; public TextureView Noise,Noise2; public ResourceSet Set; public TextureView LevelView,GrabView,PaletteView;
        public bool Matches(Texture level,Texture grab,Texture palette,TextureView noise,TextureView noise2)=>ReferenceEquals(Level,level)&&ReferenceEquals(Grab,grab)&&ReferenceEquals(Palette,palette)&&ReferenceEquals(Noise,noise)&&ReferenceEquals(Noise2,noise2);
        public void Dispose(){try{Set?.Dispose();}catch{}try{LevelView?.Dispose();}catch{}try{GrabView?.Dispose();}catch{}try{PaletteView?.Dispose();}catch{}}
    }
    private readonly Dictionary<int,List<SnowSetVariant>> setVariants=new();
    private readonly List<IntegratedDevToolsState.ObjectInstance> visibleSources=new(20);
    private readonly float[] globalsScratch=new float[172];
    private sealed class SnowMaskTarget : IDisposable
    {
        public Texture Tex; public TextureView View; public Framebuffer Fb; public uint W,H;
        public void Dispose(){try{Fb?.Dispose();}catch{}try{View?.Dispose();}catch{}try{Tex?.Dispose();}catch{}}
    }
    private readonly Dictionary<int,SnowMaskTarget> maskTargets=new();
    private static TextureView activeMaskView; private static int activeMaskCamera=-1;
    internal static TextureView MaskViewForCamera(int camera)=>activeMaskCamera==camera?activeMaskView:null;
    public RainWorldSnowSourceRenderer(GraphicsDevice device,OutputDescription output)
    {
        gd=device;f=gd.ResourceFactory;vs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(Hlsl,"VSMain","vs_5_0"),"VSMain"));ps=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(Hlsl,"PSMain","ps_5_0"),"PSMain"));
        layout=f.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("SnowGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_NoiseTex2",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleOverrideBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{layout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{vs,ps}),Outputs=output};pipe=f.CreateGraphicsPipeline(ref pd);
        vb=f.CreateBuffer(new BufferDescription((uint)(4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer));ib=f.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));globals=f.CreateBuffer(new BufferDescription(688,BufferUsage.UniformBuffer));
        gd.UpdateBuffer(vb,0,new[]{new Vertex(-1,1,0,1),new Vertex(1,1,1,1),new Vertex(1,-1,1,0),new Vertex(-1,-1,0,0)});gd.UpdateBuffer(ib,0,new ushort[]{0,1,2,0,2,3});
    }
    public bool Render(CommandList cl,LevelDocument doc,int cam,int w,int h,IntegratedDevToolsState state,Texture levelTex,Texture grab,Texture palette,TextureView noise,TextureView noise2,Framebuffer output)
    {
        activeMaskView=null;activeMaskCamera=-1;
        if(state==null||doc==null)return false;
        float camX=0,camY=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);camX=runtimeCam.X;camY=runtimeCam.Y;}
        // SnowSource.Update -> CheckVisibility and RoomCamera.UpdateSnowLight only pack visibility==1.
        // Apply the exact camera rectangle test before the 20-source cap; off-camera Strip/Column sources
        // must not leak into the LevelSnow heatmap.
        visibleSources.Clear();
        var snowObjects=ReferenceEquals(IntegratedDevToolsRuntime.State,state)?IntegratedDevToolsRuntime.GetObjects("SnowSource"):state.Objects;
        if(snowObjects!=null)for(int si=0;si<snowObjects.Count;si++){var o=snowObjects[si];if(o!=null&&RainWorldPlacedObjectRuntimeRenderer.PreviewObjectVisible(o)&&string.Equals(o.Type,"SnowSource",StringComparison.OrdinalIgnoreCase)&&VanillaSpatialGizmoMask.For(o)==VanillaSpatialGizmoMask.Kind.Radius){float rad=Math.Max(0,o.Radius);if(o.Pos.X>camX-rad&&o.Pos.X<camX+rad+1400f&&o.Pos.Y>camY-rad&&o.Pos.Y<camY+rad+800f){visibleSources.Add(o);if(visibleSources.Count>=20)break;}}}if(visibleSources.Count==0)return false;
        var g=globalsScratch;Array.Clear(g,0,g.Length);g[0]=visibleSources.Count;g[1]=0;g[2]=1;g[3]=0;g[4]=w;g[5]=h;g[6]=1f/Math.Max(1,w);g[7]=1f/Math.Max(1,h);
        for(int i=0;i<visibleSources.Count;i++){var o=visibleSources[i];int b=8+i*8;g[b]=(o.Pos.X-camX)/1400f;g[b+1]=(o.Pos.Y-camY)/800f;g[b+2]=o.Radius;g[b+3]=o.ParamA;g[b+4]=o.ParamB;g[b+5]=o.EnumValue switch{"Radial"=>1,"Strip"=>2,"Column"=>3,"UnSnow"=>4,_=>0};}
        TextureView n2=noise2??noise;
        if(!setVariants.TryGetValue(cam,out var variants)){variants=new List<SnowSetVariant>(2);setVariants[cam]=variants;}
        SnowSetVariant binding=null;for(int vi=0;vi<variants.Count;vi++)if(variants[vi].Matches(levelTex,grab,palette,noise,n2)){binding=variants[vi];break;}
        if(binding==null){binding=new SnowSetVariant{Level=levelTex,Grab=grab,Palette=palette,Noise=noise,Noise2=n2,LevelView=f.CreateTextureView(levelTex),GrabView=f.CreateTextureView(grab),PaletteView=f.CreateTextureView(palette)};binding.Set=f.CreateResourceSet(new ResourceSetDescription(layout,globals,binding.LevelView,binding.GrabView,binding.PaletteView,noise,n2,gd.PointSampler,gd.LinearSampler));variants.Add(binding);}
        var set=binding.Set;
        if(!maskTargets.TryGetValue(cam,out var mask)||mask.W!=(uint)w||mask.H!=(uint)h){if(mask!=null)mask.Dispose();mask=new SnowMaskTarget{W=(uint)w,H=(uint)h};mask.Tex=f.CreateTexture(TextureDescription.Texture2D((uint)w,(uint)h,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));mask.View=f.CreateTextureView(mask.Tex);mask.Fb=f.CreateFramebuffer(new FramebufferDescription(null,mask.Tex));maskTargets[cam]=mask;}
        // First emit LevelSnowShader's real intermediate SnowTexture. SporesSnow later samples
        // channel Y at the puff's world/camera position exactly like its source vertex shader.
        g[168]=1;cl.UpdateBuffer(globals,0,g);cl.SetFramebuffer(mask.Fb);cl.ClearColorTarget(0,new RgbaFloat(0,0,0,1));cl.SetPipeline(pipe);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,set);cl.DrawIndexed(6,1,0,0,0);
        activeMaskView=mask.View;activeMaskCamera=cam;
        // Then draw the existing fused DisplaySnow pass to the caller's Rain target.
        g[168]=0;cl.UpdateBuffer(globals,0,g);cl.SetFramebuffer(output);cl.SetPipeline(pipe);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,set);cl.DrawIndexed(6,1,0,0,0);return true;
    }
    internal static void PrewarmShaderBytecode()
    {
        _=Compile(Hlsl,"VSMain","vs_5_0");
        _=Compile(Hlsl,"PSMain","ps_5_0");
    }

    private static byte[] Compile(string source,string entry,string profile)

        => RexD3DShaderCache.GetOrCompile("RainWorldSnowSourceRenderer",source,entry,profile,()=>CompileUncached(source,entry,profile));

    private static byte[] CompileUncached(string source,string entry,string profile){byte[] src=Encoding.ASCII.GetBytes(source);var pin=GCHandle.Alloc(src,GCHandleType.Pinned);IntPtr code=IntPtr.Zero,err=IntPtr.Zero;try{int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)src.Length,"RVE_SnowSource.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,1u<<11,0,out code,out err);if(hr<0||code==IntPtr.Zero)throw new InvalidOperationException("SnowSource D3DCompile failed 0x"+hr.ToString("X8"));object obj=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)obj;try{int len=checked((int)blob.GetBufferSize().ToUInt64());IntPtr ptr=blob.GetBufferPointer();byte[] b=new byte[len];Marshal.Copy(ptr,b,0,len);return b;}finally{Marshal.ReleaseComObject(obj);}}finally{if(err!=IntPtr.Zero)Marshal.Release(err);if(code!=IntPtr.Zero)Marshal.Release(code);if(pin.IsAllocated)pin.Free();}}
    public void Dispose(){activeMaskView=null;activeMaskCamera=-1;foreach(var list in setVariants.Values)foreach(var x in list)try{x.Dispose();}catch{}setVariants.Clear();foreach(var m in maskTargets.Values)try{m.Dispose();}catch{}maskTargets.Clear();try{globals.Dispose();ib.Dispose();vb.Dispose();pipe.Dispose();layout.Dispose();vs.Dispose();ps.Dispose();}catch{}}
}
