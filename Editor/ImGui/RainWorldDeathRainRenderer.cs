using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Rain_Editor_Xtreme;
using Veldrid;
using VeldridPixelFormat = Veldrid.PixelFormat;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World's actual RoomRain fullscreen distortion pass.
// IMPORTANT: StreamingAssets/shaders/DeathRain.shader is SOURCE CG/HLSL in RW 1.11.8,
// not a compiled Unity DXBC dump. Compile an equivalent standalone D3D11 shader at runtime
// and feed it the same RainMask/noise/grab texture + globals used by RoomRain.DrawSprites().
internal sealed class RainWorldDeathRainRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public Vector2 Position;
        public Vector2 UV;
        public Vertex(float x,float y,float u,float v){Position=new Vector2(x,y);UV=new Vector2(u,v);}
    }

    private sealed class PerCamera : IDisposable
    {
        public Texture Mask;
        public TextureView MaskView;
        public TextureView GrabView;
        public ResourceSet Set;
        public Texture GrabTexture;
        public TextureView NoiseView;
        public int W,H,Revision=int.MinValue;
        public void Dispose()
        {
            try{Set?.Dispose();}catch{}
            try{GrabView?.Dispose();}catch{}
            try{MaskView?.Dispose();}catch{}
            try{Mask?.Dispose();}catch{}
            Set=null;GrabView=null;MaskView=null;Mask=null;GrabTexture=null;NoiseView=null;
        }
    }

    [ComImport, Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob
    {
        // ID3DBlob methods return their values directly; without PreserveSig the CLR
        // interprets the native return value as an HRESULT and drops the actual pointer.
        // That made D3DCompile succeed while GetBufferPointer() appeared as NULL.
        [PreserveSig]
        IntPtr GetBufferPointer();
        [PreserveSig]
        UIntPtr GetBufferSize();
    }

    [DllImport("d3dcompiler_47.dll", CallingConvention=CallingConvention.StdCall)]
    private static extern int D3DCompile(
        IntPtr pSrcData, UIntPtr SrcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string pSourceName,
        IntPtr pDefines, IntPtr pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
        [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint Flags1, uint Flags2,
        out IntPtr ppCode, out IntPtr ppErrorMsgs);

    // Direct standalone translation of Rain World's shaders/DeathRain.shader fragment logic.
    // Vertex work is intentionally reduced to the same fullscreen RainMask sprite in clip space;
    // the pixel math, RainMask sampling, noise, intensity, rainEverywhere and grab distortion are literal.
    private const string Hlsl = @"
cbuffer RainGlobals : register(b0)
{
    float _RAIN;
    float _rainDirection;
    float _rainEverywhere;
    float _rainIntensity;
    float _waterLevel;
    float3 _padding0;
    float4 _RainSpriteRect;
};

Texture2D _MainTex : register(t0);      // RainMask_<room>
Texture2D _NoiseTex : register(t1);     // Rain World NoiseTex
Texture2D _GrabTexture : register(t2);  // LevelColor result before rain
SamplerState _MainSampler : register(s0);
SamplerState _NoiseSampler : register(s1);
SamplerState _GrabSampler : register(s2);

struct VSIn { float2 pos : POSITION; float2 uv : TEXCOORD0; };
struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 scrPos : TEXCOORD1; };

VSOut VSMain(VSIn v)
{
    VSOut o;
    o.pos=float4(v.pos,0.0,1.0);
    o.uv=v.uv;
    o.scrPos=v.uv;
    return o;
}

float4 PSMain(VSOut i) : SV_Target
{
    float2 getPos=float2(i.uv.x*2.0 + _RAIN*0.2, i.uv.y*0.25 + _RAIN*3.0);
    float topPos=floor((i.uv.x + _rainDirection*0.05*i.uv.y)*1683.0)/683.0;

    float randv=frac(sin(topPos*12.98232 + _RAIN - _NoiseTex.Sample(_NoiseSampler,float2(topPos,_RAIN)).x)*43758.5453)
              + frac(sin((topPos+1.0/683.0)*12.98232 + _RAIN - _NoiseTex.Sample(_NoiseSampler,float2(topPos+1.0/683.0,_RAIN)).x)*43758.5453)
              + frac(sin((topPos-1.0/683.0)*12.98232 + _RAIN - _NoiseTex.Sample(_NoiseSampler,float2(topPos-1.0/683.0,_RAIN)).x)*43758.5453);
    randv/=3.0;

    float displace2=0.5 + 0.5*sin((_NoiseTex.Sample(_NoiseSampler,float2(i.uv.x*1.3, i.uv.y*0.25+_RAIN*2.0)).x + _RAIN*5.0)*6.28);
    float displace=0.5 + 0.5*sin((_NoiseTex.Sample(_NoiseSampler,getPos).x + _RAIN*3.0 + displace2)*6.28 + i.uv.y*7.0 + _RAIN*46.0 + getPos.x*4.2*_rainDirection);
    displace=lerp(displace,displace2,0.5);

    float2 maskUV=float2(_RainSpriteRect.x + i.uv.x*_RainSpriteRect.z,
                         _RainSpriteRect.y + i.uv.y*_RainSpriteRect.w);
    float fac=_MainTex.Sample(_MainSampler,maskUV).x;
    float lightness=(-1.0 + lerp(displace,randv,0.5)*2.0)*fac*pow(_rainIntensity,0.25);

    if(1.0-randv > _rainIntensity) fac=0.0;
    else fac=max(0.0,fac-(1.0-_rainIntensity));

    if(randv > 1.0-_rainEverywhere*1.5)
    {
        fac=lerp(fac,1.0,lerp(displace/5.0,1.0,max(0.0,_rainEverywhere-0.85)*10.0));
        lightness=(-1.0 + lerp(displace,randv,0.5)*2.0)*pow(_rainIntensity,0.1);
    }

    if(i.scrPos.y < (1.0-_waterLevel)-0.14)
    {
        fac=lerp(fac,0.0,saturate((((1.0-_waterLevel)-0.14)-i.scrPos.y)*5.0));
        lightness*=fac;
    }

    displace=lerp(displace,randv,0.8);
    fac*=_rainIntensity;

    // Veldrid D3D11 render textures are exposed with the opposite Y sampling orientation
    // from Unity GrabPass/ComputeScreenPos. Flip only the grab sample; RainMask UV remains
    // in Rain World room coordinates.
    float2 grabUV=float2(i.scrPos.x - displace*_rainDirection*0.05*randv*displace2*fac,
                         1.0 - (i.scrPos.y + (-0.5+displace)*0.25*fac));
    float4 returnCol=_GrabTexture.Sample(_GrabSampler,grabUV);
    returnCol=lerp(returnCol,float4(0.15*randv,0.15*randv,0.15*randv,1.0),max(0.0,_rainEverywhere-0.8)*3.0);

    if(lightness < -0.3) returnCol.xyz*=0.9;
    else if(lightness > 0.5) returnCol.xyz=pow(max(returnCol.xyz,0.0),0.8);

    return returnCol;
}
";

    private readonly GraphicsDevice gd;
    private readonly ResourceFactory factory;
    private readonly Shader vs,ps;
    private readonly ResourceLayout layout;
    private readonly Pipeline pipeline;
    private readonly DeviceBuffer globalsBuffer,vertexBuffer,indexBuffer;
    private readonly Texture fallbackTexture;
    private readonly TextureView fallbackView;
    private readonly Dictionary<int,PerCamera> cameras=new();
    private readonly string logPath;
    private readonly string logDir;
    private bool disposed;
    private string status;
    private DateTime lastFrameLogUtc=DateTime.MinValue;
    private readonly float[] rainGlobalsScratch=new float[12];
    private readonly Dictionary<int,int> lastDumpedMaskRevision=new();
    private static readonly object LogGate=new();

    public string Status=>status;

    public static RainWorldDeathRainRenderer TryCreate(GraphicsDevice gd,OutputDescription output,string rainWorldRoot,out string error)
    {
        try
        {
            string sourcePath=Path.Combine(rainWorldRoot??string.Empty,"RainWorld_Data","StreamingAssets","shaders","DeathRain.shader");
            if(!File.Exists(sourcePath))throw new FileNotFoundException("Rain World DeathRain.shader not found",sourcePath);
            var r=new RainWorldDeathRainRenderer(gd,output,sourcePath);error=string.Empty;return r;
        }
        catch(Exception ex)
        {
            error=ex.GetType().Name+": "+ex.Message;
            TryLogInitFailure(ex);
            return null;
        }
    }

    private RainWorldDeathRainRenderer(GraphicsDevice device,OutputDescription output,string sourcePath)
    {
        gd=device;factory=gd.ResourceFactory;
        logDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Logs");
        Directory.CreateDirectory(logDir);logPath=Path.Combine(logDir,"rain_runtime.log");
        Log("=== Rain runtime source-port init ===");
        Log("Rain World source: "+sourcePath);
        string rwSource=File.ReadAllText(sourcePath);
        Log($"Source loaded: {rwSource.Length} chars; GrabPass={rwSource.Contains("GrabPass")}; _GrabTexture={rwSource.Contains("_GrabTexture")}; distortion={rwSource.Contains("displace")}");

        byte[] vsBytes=Compile(Hlsl,"VSMain","vs_5_0");
        byte[] psBytes=Compile(Hlsl,"PSMain","ps_5_0");
        Log($"Standalone D3D11 source port compiled: VS={vsBytes.Length} PS={psBytes.Length}");
        vs=factory.CreateShader(new ShaderDescription(ShaderStages.Vertex,vsBytes,"VSMain"));
        ps=factory.CreateShader(new ShaderDescription(ShaderStages.Fragment,psBytes,"PSMain"));

        layout=factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("RainGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MainSampler",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseSampler",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabSampler",ResourceKind.Sampler,ShaderStages.Fragment)));

        globalsBuffer=factory.CreateBuffer(new BufferDescription(48,BufferUsage.UniformBuffer));
        vertexBuffer=factory.CreateBuffer(new BufferDescription((uint)(4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer));
        indexBuffer=factory.CreateBuffer(new BufferDescription(12,BufferUsage.IndexBuffer));
        // Same logical orientation used by the working LevelColor bridge: top-left carries UV y=1.
        Vertex[] verts={new(-1f,1f,0f,1f),new(1f,1f,1f,1f),new(1f,-1f,1f,0f),new(-1f,-1f,0f,0f)};
        ushort[] inds={0,1,2,0,2,3};
        gd.UpdateBuffer(vertexBuffer,0,verts);gd.UpdateBuffer(indexBuffer,0,inds);

        fallbackTexture=factory.CreateTexture(TextureDescription.Texture2D(1,1,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
        gd.UpdateTexture(fallbackTexture,new byte[]{255,255,255,255},0,0,0,1,1,1,0,0);fallbackView=factory.CreateTextureView(fallbackTexture);

        var vertexLayout=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        GraphicsPipelineDescription pd=new GraphicsPipelineDescription{
            // DeathRain returns the grabbed framebuffer itself (normally alpha 1). Override avoids
            // accidentally blending the already-composited image a second time in the standalone host.
            BlendState=BlendStateDescription.SingleOverrideBlend,
            DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,
            ResourceLayouts=new[]{layout},
            ShaderSet=new ShaderSetDescription(new[]{vertexLayout},new[]{vs,ps}),
            Outputs=output};
        pipeline=factory.CreateGraphicsPipeline(ref pd);
        status="Rain World DeathRain source-port loaded (real GrabTexture distortion + RainMask + NoiseTex).";
        Log(status);
    }

    public void Render(CommandList cl,LevelDocument doc,int cameraIndex,int targetW,int targetH,RuntimeAtmosphereLayer atmosphere,Texture levelColorOutput,TextureView noiseView)
    {
        if(disposed||doc==null||atmosphere==null||atmosphere.EffectiveRoomRainIntensity<=0f)return;
        Bitmap mask=null;
        try
        {
            int rev=atmosphere.ShelterMaskRevision;
            PerCamera pc=GetCamera(cameraIndex);
            if(pc.Mask==null||pc.Revision!=rev)
            {
                mask=atmosphere.GetShelterMaskCopy();
                if(mask==null){Log("Render skipped: RainMask is null");return;}
                DumpMaskIfNeeded(mask,cameraIndex,rev);
                pc.Dispose();pc.W=mask.Width;pc.H=mask.Height;pc.Revision=rev;
                pc.Mask=factory.CreateTexture(TextureDescription.Texture2D((uint)pc.W,(uint)pc.H,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
                UploadBitmap(pc.Mask,mask);pc.MaskView=factory.CreateTextureView(pc.Mask);
            }
            TextureView activeNoise=noiseView??fallbackView;
            if(pc.Set==null||!ReferenceEquals(pc.GrabTexture,levelColorOutput)||!ReferenceEquals(pc.NoiseView,activeNoise))
            {
                pc.Set?.Dispose();pc.Set=null;pc.GrabView?.Dispose();pc.GrabView=factory.CreateTextureView(levelColorOutput);pc.GrabTexture=levelColorOutput;pc.NoiseView=activeNoise;
                pc.Set=factory.CreateResourceSet(new ResourceSetDescription(layout,globalsBuffer,pc.MaskView,activeNoise,pc.GrabView,gd.LinearSampler,gd.LinearSampler,gd.LinearSampler));
            }
            UpdateGlobals(doc,cameraIndex,targetW,targetH,atmosphere);
            cl.SetPipeline(pipeline);cl.SetVertexBuffer(0,vertexBuffer);cl.SetIndexBuffer(indexBuffer,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,pc.Set);cl.DrawIndexed(6,1,0,0,0);
            if((DateTime.UtcNow-lastFrameLogUtc).TotalSeconds>=1)
            {
                lastFrameLogUtc=DateTime.UtcNow;
                Log($"DRAW source-port cam={cameraIndex} target={targetW}x{targetH} mask={pc.W}x{pc.H} rect=({GetCameraRect(doc,cameraIndex,targetW,targetH)}) intensity={atmosphere.EffectiveRoomRainIntensity:R} shaderIntensity={atmosphere.DeathRainShaderIntensity:R} rainEverywhere={GetRainEverywhere(atmosphere):R} rainTime={atmosphere.ShaderRainTime:R}");
            }
            status="Rain World DeathRain source-port active (screen distortion + mask + noise).";
        }
        catch(Exception ex){status="DeathRain source-port runtime error: "+ex.Message;Log(status+Environment.NewLine+ex);}
        finally{mask?.Dispose();}
    }

    private void UpdateGlobals(LevelDocument doc,int cameraIndex,int targetW,int targetH,RuntimeAtmosphereLayer a)
    {
        var g=rainGlobalsScratch;Array.Clear(g,0,g.Length);
        g[0]=a.ShaderRainTime;
        g[1]=Lerp(a.LastRainDirection,a.RainDirection,a.RenderTimeStacker);
        g[2]=GetRainEverywhere(a);
        g[3]=a.DeathRainShaderIntensity;
        // RoomCamera.DrawUpdate() normal-room branch ALWAYS publishes _waterLevel. `num` is 0 in
        // a dry room, or fWaterLevel+100 when Water exists, then InverseLerp(sSize.y,0,num-vector2.y).
        // Only gate/shelter rooms hard-set 0. Treating every dry room as 0 incorrectly faded almost
        // the entire DeathRain pass near the bottom of the screen.
        g[4]=0f;
        float baseCamX=0f,baseCamY=0f;
        if(doc.Cameras!=null&&cameraIndex>=0&&cameraIndex<doc.Cameras.Count)
        {
            Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cameraIndex);
            baseCamX=runtimeCam.X;
            baseCamY=runtimeCam.Y;
        }
        float roomW=Math.Max(20f,RainWorldRoomSpace.RuntimeWidth(doc)*20f),roomH=Math.Max(20f,RainWorldRoomSpace.RuntimeHeight(doc)*20f);

        // Literal RoomCamera / RoomRain mapping. LevelTexture is 1400x800, but the gameplay
        // screen inside it is normally 1366x768. RoomCamera seeks CamPos + hDisplace+8,+18;
        // hDisplace+8 == (1400-sSize.x)/2. RoomRain.DrawSprites then feeds THIS camPos and
        // sSize.x x 768 into _RainSpriteRect. Using raw CamPos or 1400x800 caused the residual
        // ~one-tile/edge offset in the shelter mask.
        float screenW=Math.Max(1f,targetW-34f);
        float screenH=Math.Min(768f,Math.Max(1f,targetH-32f));
        float camPosX=baseCamX+(1400f-screenW)*0.5f;
        float camPosY=baseCamY+18f;
        float waterNum=a.WaterRuntimeActive&&a.Water!=null?a.Water.FWaterLevel+100f:0f;
        g[4]=InverseLerp(screenH,0f,waterNum-camPosY);
        g[8]=camPosX/roomW;
        g[9]=camPosY/roomH;
        g[10]=screenW/roomW;
        g[11]=screenH/roomH;
        gd.UpdateBuffer(globalsBuffer,0,g);
    }

    private static string GetCameraRect(LevelDocument doc,int cameraIndex,int targetW,int targetH)
    {
        float baseCamX=0f,baseCamY=0f;
        if(doc?.Cameras!=null&&cameraIndex>=0&&cameraIndex<doc.Cameras.Count)
        {
            Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cameraIndex);
            baseCamX=runtimeCam.X;
            baseCamY=runtimeCam.Y;
        }
        float roomW=Math.Max(20f,RainWorldRoomSpace.RuntimeWidth(doc)*20f),roomH=Math.Max(20f,RainWorldRoomSpace.RuntimeHeight(doc)*20f);
        float screenW=Math.Max(1f,targetW-34f);
        float screenH=Math.Min(768f,Math.Max(1f,targetH-32f));
        float camPosX=baseCamX+(1400f-screenW)*0.5f;
        float camPosY=baseCamY+18f;
        return $"{camPosX/roomW:R},{camPosY/roomH:R},{screenW/roomW:R},{screenH/roomH:R}";
    }

    private static float Lerp(float x,float y,float t)=>x+(y-x)*t;
    private static float InverseLerp(float a,float b,float v)=>Math.Clamp((v-a)/(b-a),0f,1f);

    private static float GetRainEverywhere(RuntimeAtmosphereLayer a)
    {
        float under=Math.Clamp((a.EffectiveRoomRainIntensity-0.5f)/0.5f,0f,1f);
        bool normalRain=string.Equals(a.CurrentSettings.DangerType,"Rain",StringComparison.OrdinalIgnoreCase);
        return normalRain?Math.Max(0.1f,under):under;
    }

    private PerCamera GetCamera(int i){if(!cameras.TryGetValue(i,out var p)){p=new PerCamera();cameras[i]=p;}return p;}
    internal static void PrewarmShaderBytecode()
    {
        _=Compile(Hlsl,"VSMain","vs_5_0");
        _=Compile(Hlsl,"PSMain","ps_5_0");
    }


    private static byte[] Compile(string source,string entry,string profile)


        => RexD3DShaderCache.GetOrCompile("RainWorldDeathRainRenderer",source,entry,profile,()=>CompileUncached(source,entry,profile));


    private static byte[] CompileUncached(string source,string entry,string profile)
    {
        byte[] src=Encoding.ASCII.GetBytes(source);
        GCHandle pin=GCHandle.Alloc(src,GCHandleType.Pinned);
        IntPtr code=IntPtr.Zero,errors=IntPtr.Zero;
        try
        {
            const uint D3DCOMPILE_ENABLE_STRICTNESS=1u<<11;
            int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)src.Length,"RVE_DeathRain_SourcePort.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,D3DCOMPILE_ENABLE_STRICTNESS,0,out code,out errors);
            string err=BlobText(errors);
            if(hr<0||code==IntPtr.Zero)throw new InvalidDataException($"D3DCompile {profile}/{entry} failed 0x{hr:X8}: {err}");
            object obj=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)obj;
            try
            {
                UIntPtr nativeSize=blob.GetBufferSize();
                IntPtr nativePtr=blob.GetBufferPointer();
                int len=checked((int)nativeSize.ToUInt64());
                if(nativePtr==IntPtr.Zero)throw new InvalidDataException($"D3DCompile returned an ID3DBlob with NULL buffer pointer ({profile}/{entry}, size={len}).");
                if(len<=0)throw new InvalidDataException($"D3DCompile returned an empty ID3DBlob ({profile}/{entry}).");
                byte[] bytes=new byte[len];Marshal.Copy(nativePtr,bytes,0,len);return bytes;
            }
            finally{Marshal.ReleaseComObject(obj);}
        }
        finally
        {
            if(errors!=IntPtr.Zero)Marshal.Release(errors);
            if(code!=IntPtr.Zero)Marshal.Release(code);
            if(pin.IsAllocated)pin.Free();
        }
    }

    private static string BlobText(IntPtr ptr)
    {
        if(ptr==IntPtr.Zero)return string.Empty;
        object obj=null;
        try
        {
            obj=Marshal.GetObjectForIUnknown(ptr);var blob=(ID3DBlob)obj;
            int len=checked((int)blob.GetBufferSize().ToUInt64());if(len<=0)return string.Empty;
            byte[] b=new byte[len];Marshal.Copy(blob.GetBufferPointer(),b,0,len);return Encoding.ASCII.GetString(b).TrimEnd('\0','\r','\n');
        }
        catch{return string.Empty;}
        finally{if(obj!=null)try{Marshal.ReleaseComObject(obj);}catch{}}
    }

    private void UploadBitmap(Texture tex,Bitmap bmp)
    {
        using Bitmap b=bmp.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?new Bitmap(bmp):bmp.Clone(new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height),System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        System.Drawing.Rectangle r=new System.Drawing.Rectangle(0,0,b.Width,b.Height);var d=b.LockBits(r,System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int stride=Math.Abs(d.Stride);byte[] src=new byte[stride*b.Height];Marshal.Copy(d.Scan0,src,0,src.Length);byte[] dst=new byte[b.Width*b.Height*4];
            for(int y=0;y<b.Height;y++)Buffer.BlockCopy(src,y*stride,dst,(b.Height-1-y)*b.Width*4,b.Width*4);
            gd.UpdateTexture(tex,dst,0,0,0,(uint)b.Width,(uint)b.Height,1,0,0);
        }
        finally{b.UnlockBits(d);}
    }

    private void DumpMaskIfNeeded(Bitmap mask,int cameraIndex,int revision)
    {
        if(lastDumpedMaskRevision.TryGetValue(cameraIndex,out int old)&&old==revision)return;
        lastDumpedMaskRevision[cameraIndex]=revision;
        try
        {
            int red=0,blue=0,black=0;
            for(int y=0;y<mask.Height;y++)for(int x=0;x<mask.Width;x++){Color c=mask.GetPixel(x,y);if(c.R>127)red++;if(c.B>127)blue++;if(c.R<=127&&c.B<=127)black++;}
            string path=Path.Combine(logDir,$"rain_mask_cam{cameraIndex}_rev{revision}.png");mask.Save(path,System.Drawing.Imaging.ImageFormat.Png);
            Log($"MASK cam={cameraIndex} rev={revision} size={mask.Width}x{mask.Height} red={red} blue={blue} black={black} saved={path}");
        }
        catch(Exception ex){Log("Mask dump failed: "+ex.Message);}
    }

    private static void TryLogInitFailure(Exception ex)
    {
        try
        {
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Logs");Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir,"rain_runtime.log"),$"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] INIT FAILED: {ex}{Environment.NewLine}");
        }
        catch{}
    }

    private void Log(string message)
    {
        try{lock(LogGate)File.AppendAllText(logPath,$"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");}catch{}
    }

    public void Dispose()
    {
        if(disposed)return;disposed=true;
        foreach(var p in cameras.Values)try{p.Dispose();}catch{}cameras.Clear();
        try{pipeline?.Dispose();}catch{}try{layout?.Dispose();}catch{}try{vs?.Dispose();}catch{}try{ps?.Dispose();}catch{}
        try{globalsBuffer?.Dispose();}catch{}try{vertexBuffer?.Dispose();}catch{}try{indexBuffer?.Dispose();}catch{}
        try{fallbackView?.Dispose();}catch{}try{fallbackTexture?.Dispose();}catch{}
    }
}
