using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Literal visual role of Rain World's BulletDrip sprite 0 / Futile/BulletRain.
// The sprite has no palette color: BulletRain is a GrabPass that refracts the scene behind
// the long streak and brightens the strike tip. This replaces the old fake gray ImGui line.
internal sealed class RainWorldBulletRainRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public Vector2 Position;
        public Vector2 UV;
        public Vector2 ScreenUV;
        public Vertex(Vector2 p, Vector2 uv, Vector2 suv){Position=p;UV=uv;ScreenUV=suv;}
    }

    [ComImport, Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob
    {
        [PreserveSig] IntPtr GetBufferPointer();
        [PreserveSig] UIntPtr GetBufferSize();
    }

    [DllImport("d3dcompiler_47.dll", CallingConvention=CallingConvention.StdCall)]
    private static extern int D3DCompile(IntPtr pSrcData, UIntPtr SrcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string pSourceName, IntPtr pDefines, IntPtr pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint, [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint Flags1, uint Flags2, out IntPtr ppCode, out IntPtr ppErrorMsgs);

    private const string Hlsl=@"
Texture2D _GrabTexture : register(t0);
SamplerState _GrabSampler : register(s0);
struct VSIn { float2 pos:POSITION; float2 uv:TEXCOORD0; float2 suv:TEXCOORD1; };
struct VSOut { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; float2 scrPos:TEXCOORD1; };
VSOut VSMain(VSIn v){ VSOut o; o.pos=float4(v.pos,0,1); o.uv=v.uv; o.scrPos=v.suv; return o; }
float4 PSMain(VSOut i):SV_Target
{
    // Rain World's BulletRain.shader: GrabTexture sampled slightly upward along the streak,
    // then lerped toward white at the impact/tip end. Veldrid's sampled RT Y is opposite
    // Unity GrabPass, so only the grab Y is flipped here.
    float y = 1.0 - (i.scrPos.y + (1.0-i.uv.y)*0.05);
    float4 col=_GrabTexture.Sample(_GrabSampler,float2(i.scrPos.x,y));
    col=lerp(col,float4(1,1,1,1),pow(saturate(1.0-i.uv.y),10.0)*0.5);
    return col;
}";

    private readonly GraphicsDevice gd;
    private readonly ResourceFactory factory;
    private readonly Shader vs,ps;
    private readonly ResourceLayout layout;
    private readonly Pipeline pipeline;
    private DeviceBuffer vb,ib;
    private int capacityQuads;
    private sealed class GrabBinding:IDisposable{public Texture Texture;public TextureView View;public ResourceSet Set;public void Dispose(){try{Set?.Dispose();}catch{}try{View?.Dispose();}catch{}}}
    private readonly Dictionary<Texture,GrabBinding> grabBindings=new(System.Collections.Generic.ReferenceEqualityComparer.Instance);
    private Vertex[] vertexScratch=Array.Empty<Vertex>();
    private ushort[] indexScratch=Array.Empty<ushort>();
    private readonly Vertex[] oneVertexScratch=new Vertex[4];
    private ResourceSet GrabSet(Texture texture){if(grabBindings.TryGetValue(texture,out var b))return b.Set;b=new GrabBinding{Texture=texture,View=factory.CreateTextureView(texture)};b.Set=factory.CreateResourceSet(new ResourceSetDescription(layout,b.View,gd.LinearSampler));grabBindings.Add(texture,b);return b.Set;}

    public RainWorldBulletRainRenderer(GraphicsDevice device, OutputDescription output)
    {
        gd=device;factory=gd.ResourceFactory;
        vs=factory.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(Hlsl,"VSMain","vs_5_0"),"VSMain"));
        ps=factory.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(Hlsl,"PSMain","ps_5_0"),"PSMain"));
        layout=factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabSampler",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD0",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD1",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription
        {
            BlendState=BlendStateDescription.SingleAlphaBlend,
            DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,
            ResourceLayouts=new[]{layout},
            ShaderSet=new ShaderSetDescription(new[]{vl},new[]{vs,ps}),
            Outputs=output
        };
        pipeline=factory.CreateGraphicsPipeline(ref pd);
        EnsureCapacity(64);
    }

    public void Render(CommandList cl, LevelDocument doc, int cameraIndex, int targetW, int targetH,
        RuntimeAtmosphereLayer atmosphere, Texture grabTexture)
    {
        var drops=atmosphere?.BulletRainParticles;
        if(doc==null||drops==null||drops.Count==0||grabTexture==null)return;
        int n=drops.Count;EnsureCapacity(n);
        float timeStacker=atmosphere.RenderTimeStacker;
        var verts=vertexScratch;
        float camX=0f,camY=0f;
        if(doc.Cameras!=null&&cameraIndex>=0&&cameraIndex<doc.Cameras.Count)
        {
            Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cameraIndex);
            float baseCamX=runtimeCam.X;
            float baseCamY=runtimeCam.Y;
            float screenW=Math.Max(1f,targetW-34f);
            camX=baseCamX+(1400f-screenW)*0.5f;
            camY=baseCamY+18f;
        }
        int written=0;
        for(int i=0;i<n;i++)
        {
            var d=drops[i];
            Vector2 tip=d.MoveTip?Vector2.Lerp(d.SkyPos,d.Pos,timeStacker):d.Pos;
            float falling=d.LastFalling+(d.Falling-d.LastFalling)*timeStacker;
            Vector2 tail=Vector2.Lerp(d.SkyPos,d.Pos,falling);
            Vector2 a=new Vector2(tip.X-camX,tip.Y-camY), b=new Vector2(tail.X-camX,tail.Y-camY);
            if((a.X<-100&&b.X<-100)||(a.X>targetW+100&&b.X>targetW+100)||(a.Y<-100&&b.Y<-100)||(a.Y>targetH+100&&b.Y>targetH+100))continue;
            Vector2 dir=b-a;float len=dir.Length();if(len<0.01f)continue;dir/=len;
            Vector2 perp=new Vector2(-dir.Y,dir.X); // Futile_White scaleX=.125 => about 2 px wide
            float halfW=1f;
            Vector2 a0=a-perp*halfW,a1=a+perp*halfW,b1=b+perp*halfW,b0=b-perp*halfW;
            int q=written++;int vo=q*4;
            verts[vo+0]=Make(a0,0,0);verts[vo+1]=Make(a1,1,0);verts[vo+2]=Make(b1,1,1);verts[vo+3]=Make(b0,0,1);
        }
        if(written==0)return;
        gd.UpdateBuffer(vb,0,verts);
        var set=GrabSet(grabTexture);
        cl.SetPipeline(pipeline);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,set);cl.DrawIndexed((uint)(written*6),1,0,0,0);

        Vertex Make(Vector2 gameScreen,float u,float v)
        {
            float sx=gameScreen.X/Math.Max(1f,targetW), sy=gameScreen.Y/Math.Max(1f,targetH); // preview surface equivalent of Futile screen coordinates
            Vector2 clip=new Vector2(sx*2f-1f,sy*2f-1f);
            Vector2 screenUV=new Vector2(sx,1f-sy); // top-down logical screen UV
            return new Vertex(clip,new Vector2(u,v),screenUV);
        }
    }

    // One BulletDrip sprite = one unnamed Unity GrabPass in the original shader. Rendering all
    // streaks against a single frozen grab is subtly wrong when they overlap: Unity captures the
    // framebuffer again for every sprite. RainWorldRuntimeRenderer uses this entry point in a
    // ping-pong loop so each streak samples the result of the previous streak, matching GrabPass {}.
    public bool RenderOne(CommandList cl, LevelDocument doc, int cameraIndex, int targetW, int targetH,
        RuntimeAtmosphereLayer.RuntimeBulletDrip d, float timeStacker, Texture grabTexture)
    {
        if(cl==null||doc==null||d==null||grabTexture==null)return false;
        EnsureCapacity(1);
        float camX=0f,camY=0f;
        if(doc.Cameras!=null&&cameraIndex>=0&&cameraIndex<doc.Cameras.Count)
        {
            Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cameraIndex);
            float screenW=Math.Max(1f,targetW-34f);
            camX=runtimeCam.X+(1400f-screenW)*0.5f;
            camY=runtimeCam.Y+18f;
        }
        Vector2 tip=d.MoveTip?Vector2.Lerp(d.SkyPos,d.Pos,timeStacker):d.Pos;
        float falling=d.LastFalling+(d.Falling-d.LastFalling)*timeStacker;
        Vector2 tail=Vector2.Lerp(d.SkyPos,d.Pos,falling);
        Vector2 a=new(tip.X-camX,tip.Y-camY),b=new(tail.X-camX,tail.Y-camY);
        if((a.X<-100&&b.X<-100)||(a.X>targetW+100&&b.X>targetW+100)||(a.Y<-100&&b.Y<-100)||(a.Y>targetH+100&&b.Y>targetH+100))return false;
        Vector2 dir=b-a;float len=dir.Length();if(len<0.01f)return false;dir/=len;
        Vector2 perp=new(-dir.Y,dir.X);float halfW=1f;
        Vector2 a0=a-perp*halfW,a1=a+perp*halfW,b1=b+perp*halfW,b0=b-perp*halfW;
        var verts=oneVertexScratch;verts[0]=Make(a0,0,0);verts[1]=Make(a1,1,0);verts[2]=Make(b1,1,1);verts[3]=Make(b0,0,1);
        gd.UpdateBuffer(vb,0,verts);
        var set=GrabSet(grabTexture);
        cl.SetPipeline(pipeline);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,set);cl.DrawIndexed(6,1,0,0,0);
        return true;

        Vertex Make(Vector2 gameScreen,float u,float v)
        {
            float sx=gameScreen.X/Math.Max(1f,targetW),sy=gameScreen.Y/Math.Max(1f,targetH);
            Vector2 clip=new(sx*2f-1f,sy*2f-1f);
            Vector2 screenUV=new(sx,1f-sy);
            return new Vertex(clip,new Vector2(u,v),screenUV);
        }
    }

    private void EnsureCapacity(int quads)
    {
        if(quads<=capacityQuads)return;
        capacityQuads=Math.Max(quads,capacityQuads*2);
        vb?.Dispose();ib?.Dispose();
        vb=factory.CreateBuffer(new BufferDescription((uint)(capacityQuads*4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        ib=factory.CreateBuffer(new BufferDescription((uint)(capacityQuads*6*sizeof(ushort)),BufferUsage.IndexBuffer|BufferUsage.Dynamic));
        vertexScratch=new Vertex[capacityQuads*4];indexScratch=new ushort[capacityQuads*6];
        for(int q=0;q<capacityQuads;q++){int vo=q*4,io=q*6;indexScratch[io]=(ushort)vo;indexScratch[io+1]=(ushort)(vo+1);indexScratch[io+2]=(ushort)(vo+2);indexScratch[io+3]=(ushort)vo;indexScratch[io+4]=(ushort)(vo+2);indexScratch[io+5]=(ushort)(vo+3);}gd.UpdateBuffer(ib,0,indexScratch);
    }
    internal static void PrewarmShaderBytecode()
    {
        _=Compile(Hlsl,"VSMain","vs_5_0");
        _=Compile(Hlsl,"PSMain","ps_5_0");
    }


    private static byte[] Compile(string source,string entry,string profile)


        => RexD3DShaderCache.GetOrCompile("RainWorldBulletRainRenderer",source,entry,profile,()=>CompileUncached(source,entry,profile));


    private static byte[] CompileUncached(string source,string entry,string profile)
    {
        byte[] src=Encoding.ASCII.GetBytes(source);var pin=GCHandle.Alloc(src,GCHandleType.Pinned);IntPtr code=IntPtr.Zero,err=IntPtr.Zero;
        try
        {
            int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)src.Length,"RVE_BulletRain.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,1u<<11,0,out code,out err);
            if(hr<0||code==IntPtr.Zero)throw new InvalidOperationException("D3DCompile BulletRain failed: 0x"+hr.ToString("X8"));
            object obj=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)obj;
            try{int len=checked((int)blob.GetBufferSize().ToUInt64());IntPtr ptr=blob.GetBufferPointer();if(ptr==IntPtr.Zero||len<=0)throw new InvalidOperationException("BulletRain compiler returned empty blob");byte[] b=new byte[len];Marshal.Copy(ptr,b,0,len);return b;}
            finally{Marshal.ReleaseComObject(obj);}
        }
        finally{if(err!=IntPtr.Zero)Marshal.Release(err);if(code!=IntPtr.Zero)Marshal.Release(code);if(pin.IsAllocated)pin.Free();}
    }

    public void Dispose(){foreach(var b in grabBindings.Values)try{b.Dispose();}catch{}grabBindings.Clear();try{vb?.Dispose();}catch{}try{ib?.Dispose();}catch{}try{pipeline?.Dispose();}catch{}try{layout?.Dispose();}catch{}try{vs?.Dispose();}catch{}try{ps?.Dispose();}catch{}}
}
