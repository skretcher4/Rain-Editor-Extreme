using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Preview-only placed-creature renderer.
// Deliberately NOT a creature runtime: no AI, no physics, no animation. It renders the exact
// user-supplied CreatureHover PNG at the PlacedObject position. The pass emulates RoomCamera's
// container ordering for creatures: Items (4) is behind Foreground (5), so encoded LevelTexture
// pixels occlude the preview instead of the PNG being pasted over solid room art.
internal sealed class RainWorldCreatureStaticPreviewRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public Vector2 Position;
        public Vector2 UV;
        public Vector2 ScreenUV;
        public Vertex(Vector2 p,Vector2 uv,Vector2 suv){Position=p;UV=uv;ScreenUV=suv;}
    }

    [ComImport,Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob{[PreserveSig]IntPtr GetBufferPointer();[PreserveSig]UIntPtr GetBufferSize();}
    [DllImport("d3dcompiler_47.dll",CallingConvention=CallingConvention.StdCall)]
    private static extern int D3DCompile(IntPtr pSrcData,UIntPtr SrcDataSize,[MarshalAs(UnmanagedType.LPStr)]string pSourceName,IntPtr pDefines,IntPtr pInclude,[MarshalAs(UnmanagedType.LPStr)]string pEntrypoint,[MarshalAs(UnmanagedType.LPStr)]string pTarget,uint Flags1,uint Flags2,out IntPtr ppCode,out IntPtr ppErrorMsgs);

    private const string Hlsl=@"
Texture2D _SpriteTex:register(t0);
Texture2D _LevelTex:register(t1);
SamplerState _Linear:register(s0);
SamplerState _Point:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;return o;}
float4 PSMain(VO i):SV_Target
{
    float4 spr=_SpriteTex.Sample(_Linear,i.uv);
    if(spr.a<=0.001)discard;
    float4 lev=_LevelTex.Sample(_Point,i.suv);
    // RVE static creature preview sits exactly one geometry layer behind Layer 1.
    // Drizzle/Rain World LevelTexture encodes room depth in R: 0..9 = editor Layer 1,
    // 10..19 = Layer 2, 20..29 = Layer 3, while pure white/transparent is air.
    // Only Layer 1 should occlude the creature. Layers 2/3 remain behind the PNG.
    bool air=(lev.a<=0.001)||(lev.r>=0.999&&lev.g>=0.999&&lev.b>=0.999);
    float raw=round(saturate(lev.r)*255.0);
    float depth=(raw>=255.0)?30.0:fmod(max(0.0,raw-1.0),30.0);
    if(!air && depth<10.0)discard;
    return spr;
}";

    private sealed class ImageEntry:IDisposable
    {
        public Texture Texture;public TextureView View;public int W,H;
        public void Dispose(){try{View?.Dispose();}catch{}try{Texture?.Dispose();}catch{}View=null;Texture=null;}
    }
    private sealed class CameraSet:IDisposable
    {
        public Texture Level;public TextureView LevelView;public readonly Dictionary<string,ResourceSet> Sets=new(StringComparer.OrdinalIgnoreCase);
        public void Dispose(){foreach(var s in Sets.Values)try{s?.Dispose();}catch{}Sets.Clear();try{LevelView?.Dispose();}catch{}LevelView=null;Level=null;}
    }
    private readonly struct PreviewDef
    {
        public readonly string File;public readonly Vector2 Anchor;
        public PreviewDef(string file,float ax=.5f,float ay=.5f){File=file;Anchor=new Vector2(ax,ay);}
    }

    private static readonly Dictionary<string,PreviewDef> Defs=new(StringComparer.OrdinalIgnoreCase)
    {
        ["TempleGuard"]=new("TempleGuard.png",.50f,.50f),
        ["Hazer"]=new("Hazer.png"),["DeadHazer"]=new("Hazer.png"),
        ["JellyFish"]=new("JellyFish.png"),
        ["VultureGrub"]=new("VultureGrub.png",.50f,.68f),["DeadVultureGrub"]=new("VultureGrub.png",.50f,.68f),
        ["SandGrubHole"]=new("SandGrub.png"),["SandGrubNetwork"]=new("SandGrub.png"),
        ["Rattler"]=new("Rattler.png"),
        ["LocustCloud"]=new("LocustCloud.png"),
        ["BigJellyFish"]=new("BigJellyFish.png",.82f,.50f),
        ["Stowaway"]=new("Stowaway.png",.50f,.88f),
        ["PlacedBoxWorm"]=new("PlacedBoxWorm.png"),
        ["PlacedFireSprite"]=new("PlacedFireSprite.png"),
        ["PlacedDrillCrab"]=new("PlacedDrillCrab.png"),
        ["PlacedRats"]=new("PlacedRats.png"),
        ["PlacedFrog"]=new("PlacedFrog.png",.50f,.70f),
        ["PlacedLoach"]=new("PlacedLoach.png",.52f,.63f),
        ["PlacedRotLoach"]=new("PlacedRotLoach.png",.52f,.63f),
        ["PlacedBarnacles"]=new("PlacedBarnacles.png"),
        ["BigSkyWhaleSpawner"]=new("BigSkyWhale.png"),["BigSkyWhaleTrigger"]=new("BigSkyWhale.png"),
        ["TowerCrabSpawner"]=new("TowerCrabSpawner.png",.50f,.80f)
    };

    private readonly GraphicsDevice gd;private readonly ResourceFactory f;private readonly Shader vs,ps;private readonly ResourceLayout layout;private readonly Pipeline pipe;
    private DeviceBuffer vb;
    private readonly DeviceBuffer ib;
    private int vbVertexCapacity=4;
    private readonly Dictionary<string,ImageEntry> images=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int,CameraSet> cameras=new();
    private readonly string assetDir;
    private bool disposed;

    public RainWorldCreatureStaticPreviewRenderer(GraphicsDevice device,OutputDescription output)
    {
        gd=device;f=gd.ResourceFactory;assetDir=Path.Combine(AppContext.BaseDirectory,"Assets","CreatureHover");
        vs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(Hlsl,"VSMain","vs_5_0"),"VSMain"));
        ps=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(Hlsl,"PSMain","ps_5_0"),"PSMain"));
        layout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("_SpriteTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{layout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{vs,ps}),Outputs=output};
        pipe=f.CreateGraphicsPipeline(ref pd);
        vb=f.CreateBuffer(new BufferDescription((uint)(vbVertexCapacity*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        ib=f.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));gd.UpdateBuffer(ib,0,new ushort[]{0,1,2,0,2,3});
    }

    private ImageEntry GetImage(string file)
    {
        if(images.TryGetValue(file,out var e))return e;
        string path=Path.Combine(assetDir,file);if(!File.Exists(path)){images[file]=null;return null;}
        try
        {
            using var src=new Bitmap(path);using var bmp=src.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?new Bitmap(src):src.Clone(new System.Drawing.Rectangle(0,0,src.Width,src.Height),System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            e=new ImageEntry{W=bmp.Width,H=bmp.Height};e.Texture=f.CreateTexture(TextureDescription.Texture2D((uint)e.W,(uint)e.H,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
            var data=bmp.LockBits(new System.Drawing.Rectangle(0,0,e.W,e.H),System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try{gd.UpdateTexture(e.Texture,data.Scan0,(uint)(Math.Abs(data.Stride)*e.H),0,0,0,(uint)e.W,(uint)e.H,1,0,0);}finally{bmp.UnlockBits(data);}e.View=f.CreateTextureView(e.Texture);images[file]=e;return e;
        }
        catch{images[file]=null;return null;}
    }

    private CameraSet GetCameraSet(int cam,Texture level)
    {
        if(!cameras.TryGetValue(cam,out var c)){c=new CameraSet();cameras[cam]=c;}
        if(!ReferenceEquals(c.Level,level)){c.Dispose();c.Level=level;c.LevelView=f.CreateTextureView(level);}return c;
    }

    private ResourceSet GetSet(CameraSet cam,PreviewDef def,ImageEntry img)
    {
        if(cam.Sets.TryGetValue(def.File,out var rs))return rs;
        rs=f.CreateResourceSet(new ResourceSetDescription(layout,img.View,cam.LevelView,gd.LinearSampler,gd.PointSampler));cam.Sets[def.File]=rs;return rs;
    }

    private readonly struct DrawItem
    {
        public readonly PreviewDef Def;
        public readonly ImageEntry Image;
        public readonly Vertex V0,V1,V2,V3;
        public DrawItem(PreviewDef def,ImageEntry image,Vertex v0,Vertex v1,Vertex v2,Vertex v3)
        {Def=def;Image=image;V0=v0;V1=v1;V2=v2;V3=v3;}
    }

    private void EnsureVertexCapacity(int vertices)
    {
        if(vertices<=vbVertexCapacity)return;
        int cap=vbVertexCapacity;while(cap<vertices)cap*=2;
        try{vb?.Dispose();}catch{}
        vbVertexCapacity=cap;
        vb=f.CreateBuffer(new BufferDescription((uint)(vbVertexCapacity*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
    }

    public bool Render(CommandList cl,LevelDocument doc,int cam,int W,int H,IntegratedDevToolsState state,Texture levelTex)
    {
        if(disposed||doc==null||state?.Objects==null||levelTex==null)return false;
        float camX=0,camY=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);camX=runtimeCam.X;camY=runtimeCam.Y;}
        var draws=new List<DrawItem>();
        foreach(var o in state.Objects)
        {
            if(o==null||!Defs.TryGetValue(o.Type,out var def))continue;var img=GetImage(def.File);if(img==null||img.W<=0||img.H<=0)continue;
            // User-provided wiki/game renders are kept at native pixel dimensions. Rain World camera
            // projection is 1 world unit per screen pixel, so this is the least lossy/static preview scale.
            float left=o.Pos.X-def.Anchor.X*img.W,right=left+img.W,bottom=o.Pos.Y-(1f-def.Anchor.Y)*img.H,top=bottom+img.H;
            float x0=(left-camX)/Math.Max(1,W)*2f-1f,x1=(right-camX)/Math.Max(1,W)*2f-1f;
            float y0=(bottom-camY)/Math.Max(1,H)*2f-1f,y1=(top-camY)/Math.Max(1,H)*2f-1f;
            float su0=(left-camX)/Math.Max(1,W),su1=(right-camX)/Math.Max(1,W),sv0=(bottom-camY)/Math.Max(1,H),sv1=(top-camY)/Math.Max(1,H);
            // Image UV is top-origin; world/LevelTex UV is bottom-origin.
            var v0=new Vertex(new Vector2(x0,y0),new Vector2(0,1),new Vector2(su0,sv0));
            var v1=new Vertex(new Vector2(x0,y1),new Vector2(0,0),new Vector2(su0,sv1));
            var v2=new Vertex(new Vector2(x1,y1),new Vector2(1,0),new Vector2(su1,sv1));
            var v3=new Vertex(new Vector2(x1,y0),new Vector2(1,1),new Vector2(su1,sv0));
            draws.Add(new DrawItem(def,img,v0,v1,v2,v3));
        }
        if(draws.Count==0)return false;

        // IMPORTANT: one shared 4-vertex buffer cannot be overwritten once per creature before
        // command-list submission: every recorded draw may then see the final quad. Upload all
        // creature quads once and draw each object from its own vertex range. This keeps every
        // PlacedObject independent, including multiple different PNGs and duplicate creature types.
        int vertexCount=draws.Count*4;EnsureVertexCapacity(vertexCount);
        var verts=new Vertex[vertexCount];
        for(int i=0;i<draws.Count;i++)
        {
            int b=i*4;var d=draws[i];verts[b]=d.V0;verts[b+1]=d.V1;verts[b+2]=d.V2;verts[b+3]=d.V3;
        }
        gd.UpdateBuffer(vb,0,verts);

        var cs=GetCameraSet(cam,levelTex);cl.SetPipeline(pipe);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);
        for(int i=0;i<draws.Count;i++)
        {
            var d=draws[i];
            cl.SetGraphicsResourceSet(0,GetSet(cs,d.Def,d.Image));
            cl.DrawIndexed(6,1,0,i*4,0);
        }
        return true;
    }
    internal static void PrewarmShaderBytecode()
    {
        _=Compile(Hlsl,"VSMain","vs_5_0");
        _=Compile(Hlsl,"PSMain","ps_5_0");
    }


    private static byte[] Compile(string src,string entry,string profile)


        => RexD3DShaderCache.GetOrCompile("RainWorldCreatureStaticPreviewRenderer",src,entry,profile,()=>CompileUncached(src,entry,profile));


    private static byte[] CompileUncached(string src,string entry,string profile)
    {
        byte[] b=Encoding.ASCII.GetBytes(src);var pin=GCHandle.Alloc(b,GCHandleType.Pinned);IntPtr code=IntPtr.Zero,err=IntPtr.Zero;
        try{int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)b.Length,"RVE_CreatureStaticPreview.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,1u<<11,0,out code,out err);if(hr<0||code==IntPtr.Zero)throw new InvalidOperationException("D3DCompile creature static preview failed 0x"+hr.ToString("X8"));object obj=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)obj;try{int len=checked((int)blob.GetBufferSize().ToUInt64());byte[] r=new byte[len];Marshal.Copy(blob.GetBufferPointer(),r,0,len);return r;}finally{Marshal.ReleaseComObject(obj);}}
        finally{if(err!=IntPtr.Zero)Marshal.Release(err);if(code!=IntPtr.Zero)Marshal.Release(code);if(pin.IsAllocated)pin.Free();}
    }

    public void Dispose(){if(disposed)return;disposed=true;foreach(var c in cameras.Values)c.Dispose();cameras.Clear();foreach(var e in images.Values)try{e?.Dispose();}catch{}images.Clear();try{vb?.Dispose();}catch{}try{ib?.Dispose();}catch{}try{pipe?.Dispose();}catch{}try{layout?.Dispose();}catch{}try{vs?.Dispose();}catch{}try{ps?.Dispose();}catch{}}
}
