using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// BulletDrip sprite 1 / Items container. The vanilla object uses FSprite("RainSplash"),
// scale = sin(falling*pi)*.4 and a random rotation every DrawSprites call. This renderer
// reproduces that independent sprite/timing so the impact flare exists separately from
// the GrabShaders/BulletRain streak. The small white burst is generated in-shader because
// the vanilla rainWorld atlas lives inside Unity Resources rather than as a loose file.
internal sealed class RainWorldBulletSplashRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { public Vector2 Position, UV; public Vertex(Vector2 p,Vector2 uv){Position=p;UV=uv;} }

    [ComImport, Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob { [PreserveSig] IntPtr GetBufferPointer(); [PreserveSig] UIntPtr GetBufferSize(); }
    [DllImport("d3dcompiler_47.dll", CallingConvention=CallingConvention.StdCall)]
    private static extern int D3DCompile(IntPtr pSrcData, UIntPtr SrcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string pSourceName, IntPtr pDefines, IntPtr pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint, [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint Flags1,uint Flags2,out IntPtr ppCode,out IntPtr ppErrors);

    private const string Hlsl=@"
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;return o;}
float4 PSMain(VO i):SV_Target
{
    float2 p=(i.uv-.5)*2.0;
    float r=length(p);
    float core=saturate(1.0-r*2.2);
    float rayX=saturate(1.0-abs(p.y)*10.0)*saturate(1.0-abs(p.x));
    float rayY=saturate(1.0-abs(p.x)*10.0)*saturate(1.0-abs(p.y));
    float diag1=saturate(1.0-abs(p.x-p.y)*12.0)*saturate(1.0-r);
    float diag2=saturate(1.0-abs(p.x+p.y)*12.0)*saturate(1.0-r);
    float a=saturate(max(core,max(max(rayX,rayY),max(diag1,diag2)))*(1.0-r*.35));
    return float4(1,1,1,a);
}";

    private readonly GraphicsDevice gd; private readonly ResourceFactory factory;
    private readonly Shader vs,ps; private readonly Pipeline pipeline; private DeviceBuffer vb,ib; private int cap;
    public RainWorldBulletSplashRenderer(GraphicsDevice device,OutputDescription output)
    {
        gd=device;factory=gd.ResourceFactory;
        vs=factory.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(Hlsl,"VSMain","vs_5_0"),"VSMain"));
        ps=factory.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(Hlsl,"PSMain","ps_5_0"),"PSMain"));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD0",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=Array.Empty<ResourceLayout>(),
            ShaderSet=new ShaderSetDescription(new[]{vl},new[]{vs,ps}),Outputs=output};
        pipeline=factory.CreateGraphicsPipeline(ref pd);Ensure(64);
    }

    public void Render(CommandList cl,LevelDocument doc,int cameraIndex,int targetW,int targetH,RuntimeAtmosphereLayer atmosphere)
    {
        var drops=atmosphere?.BulletRainParticles;if(doc==null||drops==null||drops.Count==0)return;
        Ensure(drops.Count);var v=new Vertex[drops.Count*4];var ind=new ushort[drops.Count*6];int n=0;
        float camX=0,camY=0;if(doc.Cameras!=null&&cameraIndex>=0&&cameraIndex<doc.Cameras.Count){Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cameraIndex);float baseCamX=runtimeCam.X;float baseCamY=runtimeCam.Y;float screenW=Math.Max(1f,targetW-34f);camX=baseCamX+(1400f-screenW)*0.5f;camY=baseCamY+18f;}
        foreach(var d in drops)
        {
            float falling=d.LastFalling+(d.Falling-d.LastFalling)*.5f;
            float scale=MathF.Sin(Math.Clamp(falling,0f,1f)*MathF.PI)*.4f;
            if(scale<=.002f)continue;
            Vector2 tip=d.MoveTip?Vector2.Lerp(d.SkyPos,d.Pos,.5f):d.Pos;
            Vector2 c=new(tip.X-camX,tip.Y-camY);float half=20f*scale;
            if(c.X+half<0||c.X-half>targetW||c.Y+half<0||c.Y-half>targetH)continue;
            float a=d.SplashRotation*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a);
            Vector2[] q={new(-half,-half),new(half,-half),new(half,half),new(-half,half)};
            for(int k=0;k<4;k++){Vector2 p=q[k];q[k]=new Vector2(p.X*cs-p.Y*sn,p.X*sn+p.Y*cs)+c;}
            int vo=n*4,io=n*6;v[vo]=Make(q[0],0,1);v[vo+1]=Make(q[1],1,1);v[vo+2]=Make(q[2],1,0);v[vo+3]=Make(q[3],0,0);
            ind[io]=(ushort)vo;ind[io+1]=(ushort)(vo+1);ind[io+2]=(ushort)(vo+2);ind[io+3]=(ushort)vo;ind[io+4]=(ushort)(vo+2);ind[io+5]=(ushort)(vo+3);n++;
        }
        if(n==0)return;Array.Resize(ref v,n*4);Array.Resize(ref ind,n*6);gd.UpdateBuffer(vb,0,v);gd.UpdateBuffer(ib,0,ind);
        cl.SetPipeline(pipeline);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.DrawIndexed((uint)(n*6),1,0,0,0);
        Vertex Make(Vector2 p,float u,float vv)=>new(new Vector2(p.X/Math.Max(1f,targetW)*2f-1f,p.Y/Math.Max(1f,targetH)*2f-1f),new Vector2(u,vv));
    }
    private void Ensure(int q){if(q<=cap)return;cap=Math.Max(q,cap*2);vb?.Dispose();ib?.Dispose();vb=factory.CreateBuffer(new BufferDescription((uint)(cap*4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));ib=factory.CreateBuffer(new BufferDescription((uint)(cap*6*sizeof(ushort)),BufferUsage.IndexBuffer|BufferUsage.Dynamic));}
    internal static void PrewarmShaderBytecode()
    {
        _=Compile(Hlsl,"VSMain","vs_5_0");
        _=Compile(Hlsl,"PSMain","ps_5_0");
    }

    private static byte[] Compile(string src,string entry,string profile)

        => RexD3DShaderCache.GetOrCompile("RainWorldBulletSplashRenderer",src,entry,profile,()=>CompileUncached(src,entry,profile));

    private static byte[] CompileUncached(string src,string entry,string profile){byte[] b=Encoding.ASCII.GetBytes(src);var pin=GCHandle.Alloc(b,GCHandleType.Pinned);IntPtr code=IntPtr.Zero,err=IntPtr.Zero;try{int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)b.Length,"RVE_RainSplash.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,1u<<11,0,out code,out err);if(hr<0||code==IntPtr.Zero)throw new InvalidOperationException("D3DCompile RainSplash failed 0x"+hr.ToString("X8"));object o=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)o;try{int len=checked((int)blob.GetBufferSize().ToUInt64());IntPtr p=blob.GetBufferPointer();byte[] r=new byte[len];Marshal.Copy(p,r,0,len);return r;}finally{Marshal.ReleaseComObject(o);}}finally{if(err!=IntPtr.Zero)Marshal.Release(err);if(code!=IntPtr.Zero)Marshal.Release(code);if(pin.IsAllocated)pin.Free();}}
    public void Dispose(){try{vb?.Dispose();}catch{}try{ib?.Dispose();}catch{}try{pipeline?.Dispose();}catch{}try{vs?.Dispose();}catch{}try{ps?.Dispose();}catch{}}
}
