using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Direct runtime port of Rain World 1.11.8 Futile/LevelMelt.shader.
// RoomCamera selects this shader on LevelGraphic whenever VoidMelt > 0 (unless BrokenPalette owns
// the level graphic first). LevelMelt2 is the separate Bloom-container pass and lives in
// RainWorldLightingEffectsRenderer mode 6.
internal sealed class RainWorldVoidMeltRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { public Vector2 Position,UV; public Vertex(float x,float y,float u,float v){Position=new(x,y);UV=new(u,v);} }

    [ComImport,Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob { [PreserveSig] IntPtr GetBufferPointer(); [PreserveSig] UIntPtr GetBufferSize(); }
    [DllImport("d3dcompiler_47.dll",CallingConvention=CallingConvention.StdCall)]
    private static extern int D3DCompile(IntPtr pSrcData,UIntPtr SrcDataSize,[MarshalAs(UnmanagedType.LPStr)]string pSourceName,IntPtr pDefines,IntPtr pInclude,[MarshalAs(UnmanagedType.LPStr)]string pEntrypoint,[MarshalAs(UnmanagedType.LPStr)]string pTarget,uint Flags1,uint Flags2,out IntPtr ppCode,out IntPtr ppErrorMsgs);

    // shaders/LevelMelt.shader, with only explicit D3D11 bindings and RVE's render-target Y flip.
    private const string Hlsl=@"
cbuffer Params:register(b0)
{
    float _RAIN; float _fogAmount; float _amount; float _unused0;
    float4 _spriteRect;
};
Texture2D _MainTex:register(t0);
Texture2D _PalTex:register(t1);
Texture2D _NoiseTex:register(t2);
Texture2D _GrabTexture:register(t3);
SamplerState _Point:register(s0);
SamplerState _Linear:register(s1);
struct I{float2 p:POSITION;float2 uv:TEXCOORD0;};
struct O{float4 p:SV_POSITION;float2 uv:TEXCOORD0;};
O VSMain(I v){O o;o.p=float4(v.p,0,1);o.uv=v.uv;return o;}
float4 MainP(float2 uv){return _MainTex.Sample(_Point,uv);}
float4 Pal(float2 uv){return _PalTex.Sample(_Point,uv);}
float Noise(float2 uv){return _NoiseTex.Sample(_Linear,frac(uv)).r;}
float4 GrabLogical(float2 uv){return _GrabTexture.Sample(_Linear,float2(uv.x,1.0-uv.y));}
float4 PSMain(O i):SV_Target
{
    float4 setColor=float4(0,0,0,1);
    float2 screenPos=float2(lerp(_spriteRect.x,_spriteRect.z,i.uv.x),lerp(_spriteRect.y,_spriteRect.w,i.uv.y));
    float4 texcol=MainP(i.uv);
    // IMPORTANT: LevelMelt.shader redeclares `int red` after the displaced _MainTex sample.
    // That inner red is scoped only to the palette/fog block; the OUTER red continues to drive
    // the post-block GrabPass test and gold blend. Preserve that Cg shadowing literally.
    float red=round(texcol.x*255.0);
    float effectCol=0.0;

    if(texcol.x==1.0 && texcol.y==1.0 && texcol.z==1.0)
    {
        setColor=float4(-1,-1,-1,-1);
        red=31.0;
    }
    else
    {
        float green=round(texcol.y*255.0);
        float notFloorDark=1.0;
        if(green>=16.0){notFloorDark=0.0;green-=16.0;}
        red=fmod(red-1.0,30.0);
        if(red>=5.0)
        {
            float4 g=GrabLogical(screenPos);
            if(g.x>1.0/255.0 || g.y!=0.0 || g.z!=0.0)red=5.0;
        }

        effectCol=Noise(float2(i.uv.x,i.uv.y*.5+_RAIN*.123));
        effectCol=.5+.5*sin(effectCol*3.14*8+i.uv.y*36.231+_RAIN*2.63+(red/30.0)*8.12);
        effectCol*=.5+.5*sin(Noise(float2((1.0-i.uv.x)*2.0,i.uv.y*.5+_RAIN*.1862))*3.14*8+i.uv.y*50.231+_RAIN*4.75442+(red/30.0)*8.12);
        effectCol=1.0-effectCol;
        effectCol=pow(effectCol,30.0);

        float displacedY=i.uv.y+lerp(-.01,.02,effectCol)*_amount;
        texcol=MainP(float2(i.uv.x,displacedY));
        screenPos=float2(lerp(_spriteRect.x,_spriteRect.z,i.uv.x),lerp(_spriteRect.y,_spriteRect.w,displacedY));
        screenPos.x=(floor(screenPos.x*1366.0)+.5)/1366.0;
        screenPos.y=(floor(screenPos.y*768.0)+.5)/768.0;
        float displacedRed=round(texcol.x*255.0);
        displacedRed=fmod(displacedRed-1.0,30.0);

        effectCol=1.0-abs(effectCol-.5)*2.0;
        effectCol=pow(max(0.0,effectCol-(1.0-_amount)),lerp(10.0,1.0,_amount));
        float paletteColor=clamp(floor(displacedRed/30.0),0.0,2.0);
        setColor=Pal(float2((displacedRed*notFloorDark)/32.0,(paletteColor+.5)/8.0));
        if(green>0.0 && green<3.0)effectCol=max(effectCol,texcol.z);
        setColor=lerp(setColor,Pal(float2(1.5/32.0,7.5/8.0)),saturate(displacedRed*(displacedRed<10.0?lerp(notFloorDark,1.0,.5):1.0)*_fogAmount/30.0));
    }

    if(red>=5.0)
    {
        float4 g=GrabLogical(screenPos);
        if(g.x>1.0/255.0 || g.y!=0.0 || g.z!=0.0){setColor=g;red=5.0;effectCol=0.0;}
    }
    if(setColor.x==-1.0)
    {
        setColor=Pal(float2(.5/32.0,7.5/8.0));
        effectCol=pow(1.0-i.uv.y,3.0)*.5*_amount;
    }
    effectCol=lerp(effectCol,1.0,(red/30.0)*.1*_amount);
    float4 goldA=Pal(float2(31.5/32.0,5.5/8.0));
    float4 goldB=Pal(float2(30.5/32.0,4.5/8.0));
    if(effectCol<.75)setColor=lerp(setColor,lerp(goldA,goldB,red/30.0),effectCol/.75);
    else setColor=lerp(lerp(goldA,goldB,red/30.0),float4(1,1,1,1),effectCol-.75);
    return setColor;
}";

    private readonly GraphicsDevice gd; private readonly ResourceFactory f;
    private readonly Shader vs,ps; private readonly ResourceLayout layout; private readonly Pipeline pipe;
    private readonly DeviceBuffer vb,ib,cb; private readonly float[] p=new float[8];
    private sealed class Binding : IDisposable
    {
        public Texture Main,Palette,Noise,Grab; public TextureView MainView,PalView,NoiseView,GrabView; public ResourceSet Set;
        public void Dispose(){try{Set?.Dispose();}catch{}try{MainView?.Dispose();}catch{}try{PalView?.Dispose();}catch{}try{NoiseView?.Dispose();}catch{}try{GrabView?.Dispose();}catch{}}
    }
    private readonly System.Collections.Generic.List<Binding> bindings=new();
    private ResourceSet BindingFor(Texture main,Texture palette,Texture noise,Texture grab)
    {
        for(int i=0;i<bindings.Count;i++){var b=bindings[i];if(ReferenceEquals(b.Main,main)&&ReferenceEquals(b.Palette,palette)&&ReferenceEquals(b.Noise,noise)&&ReferenceEquals(b.Grab,grab))return b.Set;}
        var n=new Binding{Main=main,Palette=palette,Noise=noise,Grab=grab};n.MainView=f.CreateTextureView(main);n.PalView=f.CreateTextureView(palette);n.NoiseView=f.CreateTextureView(noise);n.GrabView=f.CreateTextureView(grab);n.Set=f.CreateResourceSet(new ResourceSetDescription(layout,cb,n.MainView,n.PalView,n.NoiseView,n.GrabView,gd.PointSampler,gd.LinearSampler));bindings.Add(n);return n.Set;
    }

    public RainWorldVoidMeltRenderer(GraphicsDevice device,OutputDescription output)
    {
        gd=device;f=gd.ResourceFactory;
        vs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(Hlsl,"VSMain","vs_5_0"),"VSMain"));
        ps=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(Hlsl,"PSMain","ps_5_0"),"PSMain"));
        layout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Params",ResourceKind.UniformBuffer,ShaderStages.Vertex|ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{layout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{vs,ps}),Outputs=output};
        pipe=f.CreateGraphicsPipeline(ref pd);
        vb=f.CreateBuffer(new BufferDescription((uint)(4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer));
        ib=f.CreateBuffer(new BufferDescription(12,BufferUsage.IndexBuffer));
        cb=f.CreateBuffer(new BufferDescription(32,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        gd.UpdateBuffer(vb,0,new[]{new Vertex(-1,-1,0,0),new Vertex(-1,1,0,1),new Vertex(1,1,1,1),new Vertex(1,-1,1,0)});
        gd.UpdateBuffer(ib,0,new ushort[]{0,1,2,0,2,3});
    }

    public bool Render(CommandList cl,Texture main,Texture palette,Texture noise,Texture grab,float rain,float fogAmount,Vector4 spriteRect,float amount)
    {
        if(cl==null||main==null||palette==null||noise==null||grab==null||amount<=0f)return false;
        Array.Clear(p,0,p.Length);p[0]=rain;p[1]=fogAmount;p[2]=Math.Clamp(amount,0f,1f);p[4]=spriteRect.X;p[5]=spriteRect.Y;p[6]=spriteRect.Z;p[7]=spriteRect.W;
        cl.UpdateBuffer(cb,0,p);
        var set=BindingFor(main,palette,noise,grab);
        cl.SetPipeline(pipe);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,set);cl.DrawIndexed(6,1,0,0,0);
        RuntimeObjectLog.WriteOnceInterpolated("LEVEL-SHADER-PATH","VoidMelt","RoomEffect","RoomCamera.cs + Futile/LevelMelt.shader",$"source LevelMelt pass; amount={amount:0.###}; fog={fogAmount:0.###}; GrabPass=PreLevel/Shadows; no generic LevelColor replacement");
        return true;
    }
    internal static void PrewarmShaderBytecode()
    {
        _=Compile(Hlsl,"VSMain","vs_5_0");
        _=Compile(Hlsl,"PSMain","ps_5_0");
    }


    private static byte[] Compile(string source,string entry,string profile)


        => RexD3DShaderCache.GetOrCompile("RainWorldVoidMeltRenderer",source,entry,profile,()=>CompileUncached(source,entry,profile));


    private static byte[] CompileUncached(string source,string entry,string profile)
    {
        byte[] src=Encoding.ASCII.GetBytes(source);var pin=GCHandle.Alloc(src,GCHandleType.Pinned);IntPtr code=IntPtr.Zero,err=IntPtr.Zero;
        try
        {
            int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)src.Length,"RVE_LevelMelt_Source.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,1u<<11,0,out code,out err);
            if(hr<0||code==IntPtr.Zero)
            {
                string msg="";if(err!=IntPtr.Zero)try{object eo=Marshal.GetObjectForIUnknown(err);var eb=(ID3DBlob)eo;int len=checked((int)eb.GetBufferSize().ToUInt64());if(len>0)msg=Marshal.PtrToStringAnsi(eb.GetBufferPointer(),len)??"";Marshal.ReleaseComObject(eo);}catch{}
                throw new InvalidOperationException("D3DCompile LevelMelt source failed 0x"+hr.ToString("X8")+" "+msg);
            }
            object obj=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)obj;try{int len=checked((int)blob.GetBufferSize().ToUInt64());byte[] r=new byte[len];Marshal.Copy(blob.GetBufferPointer(),r,0,len);return r;}finally{Marshal.ReleaseComObject(obj);}
        }
        finally{if(err!=IntPtr.Zero)Marshal.Release(err);if(code!=IntPtr.Zero)Marshal.Release(code);if(pin.IsAllocated)pin.Free();}
    }

    public void Dispose()
    {
        foreach(var b in bindings)try{b.Dispose();}catch{}bindings.Clear();
        try{cb?.Dispose();}catch{}try{vb?.Dispose();}catch{}try{ib?.Dispose();}catch{}try{pipe?.Dispose();}catch{}try{layout?.Dispose();}catch{}try{vs?.Dispose();}catch{}try{ps?.Dispose();}catch{}
    }
}
