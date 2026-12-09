using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 LevelColor colour block -- source-stage reconstruction.
//
// Assembly anchors (user-requested, from supplied Assembly-CSharp):
//   RoomCamera.cs:479-503  -> copies RoomSettings effects into effect_darkness/brightness/
//                            contrast/desaturation/hue every update.
//   RoomCamera.cs:896-900  -> publishes _darkness=1-effect.amount, _brightness=amount,
//                            _contrast=1+amount*2, _saturation=1-amount, _hue=360*amount.
// Shader anchors (from supplied shaders/LevelColor.shader):
//   LevelColor.shader:459-464 -> mutates setColor.rgb with those five uniforms.
//   LevelColor.shader:471     -> returns setColor; Futile then applies the shader's
//                                SrcAlpha/OneMinusSrcAlpha blend to the Shadows framebuffer.
//
// The bundled serialized LevelColor.PS.dxbc predates only those five current colour uniforms.
// Therefore the faithful split is:
//   1) serialized DXBC with blending DISABLED -> RAW LevelColor RGBA;
//   2) this shader applies ONLY source lines 459-464 to RAW.rgb;
//   3) this pipeline uses SingleAlphaBlend so hardware performs the same final sprite blend.
//
// Do NOT post-process the already-composited room and do NOT manually sample/compose PreLevel here.
internal sealed class RainWorldColorEffectsRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { public Vector2 Position,UV; public Vertex(float x,float y,float u,float v){Position=new(x,y);UV=new(u,v);} }

    [ComImport,Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob { [PreserveSig] IntPtr GetBufferPointer(); [PreserveSig] UIntPtr GetBufferSize(); }
    [DllImport("d3dcompiler_47.dll",CallingConvention=CallingConvention.StdCall)]
    private static extern int D3DCompile(IntPtr pSrcData,UIntPtr SrcDataSize,[MarshalAs(UnmanagedType.LPStr)]string pSourceName,IntPtr pDefines,IntPtr pInclude,[MarshalAs(UnmanagedType.LPStr)]string pEntrypoint,[MarshalAs(UnmanagedType.LPStr)]string pTarget,uint Flags1,uint Flags2,out IntPtr ppCode,out IntPtr ppErrorMsgs);

    private const string Hlsl=@"
cbuffer Params:register(b0){float _darkness;float _contrast;float _saturation;float _hue;float _brightness;float3 _pad;};
Texture2D RawLevelColor:register(t0);
SamplerState PointSamp:register(s0);
struct I{float2 p:POSITION;float2 uv:TEXCOORD0;};
struct O{float4 p:SV_POSITION;float2 uv:TEXCOORD0;};
O VSMain(I v){O o;o.p=float4(v.p,0,1);o.uv=v.uv;return o;}
float3 applyHue(float3 aColor,float aHue)
{
    float angle=radians(aHue);
    float3 k=float3(.57735,.57735,.57735);
    float cosAngle=cos(angle);
    return aColor*cosAngle+cross(k,aColor)*sin(angle)+k*dot(k,aColor)*(1-cosAngle);
}
float4 PSMain(O i):SV_Target
{
    // RAW is an off-screen render target. Keep the same RT flip convention used by the
    // other RVE framebuffer-sampling passes; alpha is NEVER modified in this stage.
    float2 rt=float2(i.uv.x,1.0-i.uv.y);
    float4 setColor=RawLevelColor.Sample(PointSamp,rt);

    // shaders/LevelColor.shader:459-464, literal order/constants.
    setColor.rgb*=_darkness;
    setColor.rgb=((setColor.rgb-0.5)*_contrast)+0.5;
    float greyscale=dot(setColor.rgb,float3(.222,.707,.071));
    setColor.rgb=lerp(float3(greyscale,greyscale,greyscale),setColor.rgb,_saturation);
    setColor.rgb=applyHue(setColor.rgb,_hue);
    setColor.rgb+=_brightness;
    return setColor;
}";

    private readonly GraphicsDevice gd;
    private readonly ResourceFactory f;
    private readonly Shader vs,ps;
    private readonly ResourceLayout layout;
    private readonly Pipeline pipe;
    private readonly DeviceBuffer vb,ib,cb;
    private sealed class Binding : IDisposable
    {
        public Texture Texture; public TextureView View; public ResourceSet Set;
        public void Dispose(){try{Set?.Dispose();}catch{}try{View?.Dispose();}catch{}}
    }
    private readonly System.Collections.Generic.List<Binding> bindings=new();
    private ResourceSet BindingFor(Texture texture)
    {
        for(int i=0;i<bindings.Count;i++)if(ReferenceEquals(bindings[i].Texture,texture))return bindings[i].Set;
        var b=new Binding{Texture=texture};b.View=f.CreateTextureView(texture);b.Set=f.CreateResourceSet(new ResourceSetDescription(layout,cb,b.View,gd.PointSampler));bindings.Add(b);return b.Set;
    }
    private readonly float[] parms=new float[8];

    public RainWorldColorEffectsRenderer(GraphicsDevice device,OutputDescription output)
    {
        gd=device;f=gd.ResourceFactory;
        vs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(Hlsl,"VSMain","vs_5_0"),"VSMain"));
        ps=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(Hlsl,"PSMain","ps_5_0"),"PSMain"));
        layout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Params",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("RawLevelColor",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("PointSamp",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription{
            // LevelColor.shader declares Blend SrcAlpha OneMinusSrcAlpha. This is the important
            // difference from the failed 0.3.282/0.3.283 post-process paths.
            BlendState=BlendStateDescription.SingleAlphaBlend,
            DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,
            ResourceLayouts=new[]{layout},
            ShaderSet=new ShaderSetDescription(new[]{vl},new[]{vs,ps}),
            Outputs=output};
        pipe=f.CreateGraphicsPipeline(ref pd);
        vb=f.CreateBuffer(new BufferDescription((uint)(4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer));
        ib=f.CreateBuffer(new BufferDescription(12,BufferUsage.IndexBuffer));
        cb=f.CreateBuffer(new BufferDescription(32,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        gd.UpdateBuffer(vb,0,new[]{new Vertex(-1,-1,0,0),new Vertex(-1,1,0,1),new Vertex(1,1,1,1),new Vertex(1,-1,1,0)});
        gd.UpdateBuffer(ib,0,new ushort[]{0,1,2,0,2,3});
    }

    public bool HasActiveAdjustments(MainForm.PreviewRuntimeSettingsBridge s)
    {
        float darkness=Math.Clamp(s?.Darkness??0f,0f,1f);
        float contrast=Math.Clamp(s?.Contrast??0f,0f,1f);
        float desaturation=Math.Clamp(s?.Desaturation??0f,0f,1f);
        float hue=Math.Clamp(s?.Hue??0f,0f,1f);
        float brightness=Math.Clamp(s?.Brightness??0f,0f,1f);
        // Darkness is handled by the private LevelPaletteTex in the authoritative serialized
        // LevelColor path. Only the remaining four/five source controls need this reconstruction.
        bool active=contrast>.00001f||desaturation>.00001f||hue>.00001f||brightness>.00001f;
        if(darkness>.00001f)
            LightingDebugLog.ThrottleInterpolated("darkness-hasactive",.75,"DARKNESS-SELECT",$"snapshotAmount={darkness:0.###} activeRawStage={active} path=private-LevelPaletteTex/direct-LevelColor");
        return active;
    }

    // `rawLevelColor` MUST be the serialized LevelColor fragment output rendered with blending off.
    // Output framebuffer MUST already contain PreLevel/Shadows. Hardware alpha blend completes the
    // exact source ordering represented by LevelColor.shader:459-471.
    public bool RenderAdjustedSource(CommandList cl,Texture rawLevelColor,MainForm.PreviewRuntimeSettingsBridge s)
    {
        if(cl==null||rawLevelColor==null)return false;

        // Assembly-CSharp/RoomCamera.cs:896-900 exactly.
        float effectDarkness=Math.Clamp(s?.Darkness??0f,0f,1f);
        // Darkness has already been applied by LevelPaletteTex before the serialized LevelColor
        // fragment executes. Keep this source-stage reconstruction neutral to prevent double-darkening.
        float darkness=1f;
        float contrast=1f+Math.Clamp(s?.Contrast??0f,0f,1f)*2f;
        float saturation=1f-Math.Clamp(s?.Desaturation??0f,0f,1f);
        float hue=360f*Math.Clamp(s?.Hue??0f,0f,1f);
        float brightness=Math.Clamp(s?.Brightness??0f,0f,1f);
        parms[0]=darkness;parms[1]=contrast;parms[2]=saturation;parms[3]=hue;parms[4]=brightness;
        cl.UpdateBuffer(cb,0,parms);

        LightingDebugLog.ThrottleInterpolated("darkness-params",.75,"DARKNESS-PARAMS",$"snapshotAmount={effectDarkness:0.###} _darkness={darkness:0.###} _contrast={contrast:0.###} _saturation={saturation:0.###} _hue={hue:0.###} _brightness={brightness:0.###} raw={rawLevelColor.Width}x{rawLevelColor.Height} source=RoomCamera.cs:897-900/LevelColor.shader:460-471 darkness=private-LevelPaletteTex");

        var set=BindingFor(rawLevelColor);
        cl.SetPipeline(pipe);
        cl.SetVertexBuffer(0,vb);
        cl.SetIndexBuffer(ib,IndexFormat.UInt16);
        cl.SetGraphicsResourceSet(0,set);
        cl.DrawIndexed(6,1,0,0,0);

        LightingDebugLog.ThrottleInterpolated("darkness-draw",.75,"DARKNESS-DRAW",$"DrawIndexed=6 pipeline=SingleAlphaBlend source=RAW-LevelColor destination=PreLevel/Shadows rawView=True");
        RuntimeObjectLog.WriteOnceInterpolated("EFFECT-RUNTIME","LevelColorAdjust","RoomEffect","Assembly-CSharp/RoomCamera.cs:479-503,896-900 + shaders/LevelColor.shader:459-471",$"0.3.289 source-stage path (Darkness preserved via private LevelPaletteTex); darkness={darkness:0.###}; contrast={contrast:0.###}; saturation={saturation:0.###}; hue={hue:0.###}; brightness={brightness:0.###}");
        return true;
    }
    internal static void PrewarmShaderBytecode()
    {
        _=Compile(Hlsl,"VSMain","vs_5_0");
        _=Compile(Hlsl,"PSMain","ps_5_0");
    }


    private static byte[] Compile(string source,string entry,string profile)


        => RexD3DShaderCache.GetOrCompile("RainWorldColorEffectsRenderer",source,entry,profile,()=>CompileUncached(source,entry,profile));


    private static byte[] CompileUncached(string source,string entry,string profile)
    {
        byte[] src=Encoding.ASCII.GetBytes(source);var pin=GCHandle.Alloc(src,GCHandleType.Pinned);IntPtr code=IntPtr.Zero,err=IntPtr.Zero;
        try
        {
            int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)src.Length,"RVE_LevelColor_SourceBlock.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,1u<<11,0,out code,out err);
            if(hr<0||code==IntPtr.Zero)
            {
                string msg="";
                if(err!=IntPtr.Zero)try{object eo=Marshal.GetObjectForIUnknown(err);var eb=(ID3DBlob)eo;int len=checked((int)eb.GetBufferSize().ToUInt64());if(len>0)msg=Marshal.PtrToStringAnsi(eb.GetBufferPointer(),len)??"";Marshal.ReleaseComObject(eo);}catch{}
                throw new InvalidOperationException("D3DCompile LevelColor source block failed 0x"+hr.ToString("X8")+" "+msg);
            }
            object obj=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)obj;
            try{int len=checked((int)blob.GetBufferSize().ToUInt64());byte[] r=new byte[len];Marshal.Copy(blob.GetBufferPointer(),r,0,len);return r;}
            finally{Marshal.ReleaseComObject(obj);}
        }
        finally{if(err!=IntPtr.Zero)Marshal.Release(err);if(code!=IntPtr.Zero)Marshal.Release(code);if(pin.IsAllocated)pin.Free();}
    }

    public void Dispose()
    {
        foreach(var b in bindings)try{b.Dispose();}catch{}bindings.Clear();
        try{cb?.Dispose();}catch{}try{vb?.Dispose();}catch{}try{ib?.Dispose();}catch{}try{pipe?.Dispose();}catch{}try{layout?.Dispose();}catch{}try{vs?.Dispose();}catch{}try{ps?.Dispose();}catch{}
    }
}
