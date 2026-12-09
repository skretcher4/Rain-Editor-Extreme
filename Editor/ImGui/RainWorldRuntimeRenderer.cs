using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using VeldridPixelFormat = Veldrid.PixelFormat;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Hosts Rain World's compiled Futile/LevelColor D3D11 shader over Drizzle's encoded LevelTexture.
// This is deliberately a GPU render pass, not a visual approximation drawn with ImGui.
internal sealed class RainWorldRuntimeRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        // Match Futile/LevelColor.VS.dxbc ISGN exactly:
        // POSITION0 float4, NORMAL0 float3, TEXCOORD0 float4.
        public Vector4 Position;
        public Vector3 Normal;
        public Vector4 UV;
        public Vertex(float x,float y,float u,float v)
        {
            Position=new Vector4(x,y,0f,1f);
            Normal=Vector3.Zero; // Present because it is part of the DXBC input signature.
            UV=new Vector4(u,v,0f,0f);
        }
    }

    internal readonly struct CameraCompositePlacement
    {
        public readonly int CameraIndex;
        public readonly float X,Y,Width,Height;
        public CameraCompositePlacement(int cameraIndex,float x,float y,float width,float height)
        {CameraIndex=cameraIndex;X=x;Y=y;Width=width;Height=height;}
    }

    private sealed class CameraTarget : IDisposable
    {
        public int Revision=int.MinValue;
        // Static World capture reuses a tiny ring of CameraTargets across authored camera positions.
        // External snapshot revision is room-wide, so remember which authored camera currently occupies
        // this slot; otherwise camera 1 could incorrectly reuse camera 0 just because the revision matches.
        public int SourceCameraIndex=-1;
        // Encoded camera revisions are local to the preview producer and can restart/reuse values
        // when another LevelDocument is loaded. Tie cached LevelTex/background CPU+GPU content to
        // an explicit document generation as well so a same-number revision can never reuse the
        // previous room's depth/geometry mask.
        public long DocumentGeneration=-1;
        // W/H are the logical Rain World camera dimensions. RenderW/RenderH are the physical
        // framebuffer dimensions used by World Editor static-card capture; normal Preview keeps 1:1.
        public int W,H,RenderW,RenderH;
        public Texture MainTex;
        public TextureView MainView;
        // RoomCamera.BackgroundTexture (<room>_<camera>_bkg.png), masked by Background.shader's
        // LevelTex gate. This participates in LevelColor's named _PreLevelColorGrab but is NOT LevelTex.
        public Texture BackgroundTex;
        public bool HasBackground;
        public Texture DynamicLevelTex;
        public TextureView DynamicLevelView;
        // TerrainGrassPatch reproduces DynamicLevelGrass' ShadowCaster/CameraDepthTexture path
        // in two explicit GPU passes. These per-camera scratch targets keep the prepass exact
        // without changing the rest of the dynamic-level pipeline.
        public Texture TerrainGrassDepthTex;
        public TextureView TerrainGrassDepthView;
        public Framebuffer TerrainGrassDepthFramebuffer;
        public Texture TerrainGrassBaseTex;
        public TextureView TerrainGrassBaseView;
        // Watcher MaskMaker global _SlopedTerrainMask. TerrainCurve/LocalTerrainCurve render here
        // before LevelColor; later water/effects/object shaders sample this independent terrain layer.
        public Texture SlopedTerrainMaskTex;
        public TextureView SlopedTerrainMaskView;
        public Framebuffer SlopedTerrainMaskFramebuffer;
        public Texture OutputTex;
        public TextureView OutputView;
        // Raw fragment output of the serialized LevelColor blob. Current Rain World 1.11.8 adds
        // Darkness/Contrast/Desaturation/Hue/Brightness at the end of LevelColor.shader, but the
        // bundled legacy DXBC does not contain those uniforms. Preserve raw RGBA here so the exact
        // source final block can run before alpha-compositing over Shadows/Background.
        public Texture LevelColorRawTex;
        public Framebuffer LevelColorRawFramebuffer;
        // Futile/LevelColor GrabPass input: RoomCamera's Shadows container rendered before levelGraphic.
        public Texture PreLevelTex;
        public Texture RainTex;
        // Lazy CPU-readback staging surface reused by static World Editor captures. Creating and
        // destroying a full camera-sized staging texture for every room was measurable overhead.
        public Texture ReadbackStagingTex;
        public Framebuffer DynamicLevelFramebuffer;
        public Framebuffer PreLevelFramebuffer;
        public Framebuffer Framebuffer;
        public Framebuffer RainFramebuffer;
        public Texture PaletteTex;
        // 0.3.289: preserve the 0.3.286 private LevelColor palette Darkness path; the
        // authoritative LevelColor draw without darkening LightSource/placed-object palettes.
        public Texture LevelPaletteTex;
        // TextureViews created only to populate the LevelColor ResourceSets are owned by this
        // CameraTarget too. ResourceSet.Dispose() releases its descriptor/native set, not these
        // standalone Veldrid TextureView objects. Keeping explicit references prevents native-view
        // accumulation when World cards rebuild camera targets at different sizes.
        public TextureView ResourcePaletteView;
        public TextureView PreLevelView;
        public ResourceSet ResourceSet;
        public ResourceSet DynamicLevelResourceSet;
        public IntPtr Binding;
        public IntPtr RainBinding;
        public bool UseRain;
        public string PaletteSignature=string.Empty;
        // Exact RoomPalette.texture pixels used by LightSource.ApplyPalette(). Stored in Unity semantic coordinates.
        public Vector4 LightEffectColor1=new Vector4(1,1,1,1);
        public Vector4 LightEffectColor2=new Vector4(1,1,1,1);
        // CPU mirrors in Unity logical orientation (y=0 bottom). These are kept because
        // LightSource.colorFromEnvironment and LightBeam.environmentColor call
        // RoomCamera.PixelColorAtCoordinate() on CPU in the real game.
        public byte[] LevelPixels;
        public byte[] BasePaletteBytes;
        public byte[] PaletteBytes;
        // Reused 32x8 scratch buffer for LevelColor darkness. Avoids one 1 KiB allocation
        // per visible camera per Preview frame when animated effects are active.
        public byte[] LevelPaletteBytes;
        public void Dispose()
        {
            try{DynamicLevelResourceSet?.Dispose();}catch{}
            try{ResourceSet?.Dispose();}catch{}
            try{DynamicLevelView?.Dispose();}catch{}
            try{ResourcePaletteView?.Dispose();}catch{}
            try{PreLevelView?.Dispose();}catch{}
            try{MainView?.Dispose();}catch{}
            try{TerrainGrassDepthView?.Dispose();}catch{}
            try{TerrainGrassBaseView?.Dispose();}catch{}
            try{SlopedTerrainMaskView?.Dispose();}catch{}
            try{LevelColorRawFramebuffer?.Dispose();}catch{}
            try{LevelColorRawTex?.Dispose();}catch{}
            try{TerrainGrassDepthFramebuffer?.Dispose();}catch{}
            try{SlopedTerrainMaskFramebuffer?.Dispose();}catch{}
            try{DynamicLevelFramebuffer?.Dispose();}catch{}
            try{PreLevelFramebuffer?.Dispose();}catch{}
            try{Framebuffer?.Dispose();}catch{}
            try{LevelPaletteTex?.Dispose();}catch{}
            try{PaletteTex?.Dispose();}catch{}
            try{RainFramebuffer?.Dispose();}catch{}
            try{RainTex?.Dispose();}catch{}
            try{ReadbackStagingTex?.Dispose();}catch{}
            try{OutputView?.Dispose();}catch{}
            try{OutputTex?.Dispose();}catch{}
            try{PreLevelTex?.Dispose();}catch{}
            try{TerrainGrassDepthTex?.Dispose();}catch{}
            try{TerrainGrassBaseTex?.Dispose();}catch{}
            try{SlopedTerrainMaskTex?.Dispose();}catch{}
            try{DynamicLevelTex?.Dispose();}catch{}
            try{BackgroundTex?.Dispose();}catch{}
            try{MainTex?.Dispose();}catch{}
            DynamicLevelResourceSet=null;ResourceSet=null;DynamicLevelView=null;ResourcePaletteView=null;PreLevelView=null;MainView=null;TerrainGrassDepthView=null;TerrainGrassBaseView=null;SlopedTerrainMaskView=null;TerrainGrassDepthFramebuffer=null;SlopedTerrainMaskFramebuffer=null;DynamicLevelFramebuffer=null;PreLevelFramebuffer=null;LevelColorRawFramebuffer=null;RainFramebuffer=null;Framebuffer=null;LevelPaletteTex=null;PaletteTex=null;RainTex=null;ReadbackStagingTex=null;OutputView=null;OutputTex=null;LevelColorRawTex=null;PreLevelTex=null;TerrainGrassDepthTex=null;TerrainGrassBaseTex=null;SlopedTerrainMaskTex=null;DynamicLevelTex=null;BackgroundTex=null;MainTex=null;HasBackground=false;LevelPixels=null;BasePaletteBytes=null;PaletteBytes=null;LevelPaletteBytes=null;Binding=IntPtr.Zero;RainBinding=IntPtr.Zero;UseRain=false;
        }
    }

    private sealed class RuntimeSettingsCache
    {
        public MainForm.PreviewRuntimeSettingsBridge Base;
        public MainForm.PreviewRuntimeSettingsBridge Applied;
        public MainForm.PreviewRuntimeSettingsBridge Snapshot;
        public long LastDiskReadStamp;
    }

    private readonly GraphicsDevice gd;
    private readonly ImGuiRenderer imgui;
    private readonly ResourceFactory factory;
    private readonly CommandList commands;
    // Reused for World Editor card downscale/composite. CommandList instances can be re-recorded
    // after submission, avoiding one native command-list allocation per room.
    private CommandList worldCompositeCommands;
    // Assembly-CSharp RoomCamera streams authored camera textures instead of keeping every camera's
    // render-target stack resident at once. Static World cards mirror that lifecycle with a two-slot
    // GPU ring: while one slot is executing, the next can be recorded/uploaded; a slot is waited only
    // immediately before it is reused. This bounds a 10-20-camera room to two CameraTarget stacks.
    internal const int WorldStaticCaptureSlotCount=2;
    private readonly Fence[] worldStaticCaptureFences=new Fence[WorldStaticCaptureSlotCount];
    private readonly bool[] worldStaticCaptureFencePending=new bool[WorldStaticCaptureSlotCount];
    private readonly DeviceBuffer vertexBuffer;
    private readonly DeviceBuffer indexBuffer;
    private readonly DeviceBuffer globalsBuffer;
    private readonly DeviceBuffer unityPerDrawBuffer;
    private readonly Shader vertexShader;
    private readonly Shader fragmentShader;
    private readonly ResourceLayout resourceLayout;
    private readonly Pipeline pipeline;
    private readonly Pipeline levelColorRawPipeline;
    private readonly RainWorldDeepWaterRenderer deepWater;
    private RainWorldDeathRainRenderer deathRain;
    private RainWorldBulletRainRenderer bulletRain;
    private RainWorldSnowSourceRenderer snowSourceRenderer;
    private RainWorldPlacedObjectRuntimeRenderer placedObjectRenderer;
    private RainWorldCreatureStaticPreviewRenderer creatureStaticPreviewRenderer;
    private RainWorldColorEffectsRenderer colorEffectsRenderer;
    private RainWorldHeatWaveRenderer heatWaveRenderer;
    private RainWorldVoidMeltRenderer voidMeltRenderer;
    private RainWorldLightingEffectsRenderer lightingEffectsRenderer;
    private bool deathRainInitAttempted;
    private string deathRainInitRoot = string.Empty;
    private string deathRainInitError=string.Empty;
    private readonly string deepWaterInitError;
    private readonly Texture grabTexture;
    private readonly TextureView grabView;
    private Texture noiseTexture;
    private TextureView noiseView;
    private string noiseSource=string.Empty;
    private Texture noise2Texture;
    private TextureView noise2View;
    private string noise2Source=string.Empty;
    private readonly Dictionary<int,CameraTarget> cameras=new Dictionary<int,CameraTarget>();
    private readonly Dictionary<int,RuntimeSettingsCache> runtimeSettingsCache=new Dictionary<int,RuntimeSettingsCache>();
    // Palette PNGs are immutable runtime assets for a session. The old Preview path decoded them
    // again whenever CyclePhase changed, which can be every frame. Keep detached bitmaps/raw colors
    // in memory so animated day/night/effects only do the tiny palette math.
    private readonly Dictionary<string,Bitmap> paletteBitmapCache=new Dictionary<string,Bitmap>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,Color[,]> paletteColorCache=new Dictionary<string,Color[,]>(StringComparer.OrdinalIgnoreCase);
    private string runtimeSettingsDocument=string.Empty;
    private LevelDocument runtimeDocumentRef;
    private long runtimeDocumentGeneration;
    private int runtimeSettingsStateRevision=int.MinValue;
    private string cachedRainWorldRoot=string.Empty;
    private long lastRainWorldRootProbeStamp;
    private readonly float[] globals=new float[32]; // exact 128-byte $Globals cbuffer
    private readonly float[] unityPerDraw=new float[84]; // exact 336-byte UnityPerDraw cbuffer
    private string status="LevelColor runtime not initialized.";
    internal double LastPrepareAssetsMs{get;private set;}
    // Perf instrumentation 2026-10-24: passthrough of the placed-object renderer's PrepareAssets
    // sub-phase timings so the World Editor card capture can log the exact breakdown for free.
    internal double LastPrepAtlasMs{get;private set;}
    internal double LastPrepExtraMs{get;private set;}
    internal double LastPrepDecorMs{get;private set;}
    internal double LastSettingsReadMs{get;private set;}
    internal double LastWaterRecordMs{get;private set;}
    internal double LastSubmitMs{get;private set;}
    internal int LastRenderedCameraCount{get;private set;}
    internal int LastSkippedCameraCount{get;private set;}
    private bool disposed;

    public string Status=>status;
    public bool LastFrameHadError { get; private set; }
    public string LastFrameError { get; private set; } = string.Empty;
    public bool HasExactNoise=>noiseTexture!=null && !noiseSource.StartsWith("fallback:",StringComparison.Ordinal);
    // True only when a placed-object draw discovered an atlas dependency that could not legally
    // be allocated inside the active command list. A second static-snapshot pass will consume it.
    internal bool HasDeferredPlacedObjectSnapshotWork=>placedObjectRenderer?.HasDeferredSnapshotAssetWork??false;

    // Runtime entrance navigation context is owned by the placed-object/ShortcutGraphics renderer.
    // Program talks to the top-level runtime renderer, so forward the already-resolved room-exit slots here.
    internal void SetRoomExitWorldContext(IReadOnlyList<RainWorldRuntimeExitSymbolContext> exits)
        => placedObjectRenderer?.SetRoomExitWorldContext(exits);

    // Exposes the already-resolved RoomPalette values to ImGui-only creature overlays.
    // RoomCamera creates RoomPalette from paletteTexture pixels (1,7)=fog, (2,7)=black,
    // and darkness = 1 - paletteTexture(30,7).r. Reuse the exact CPU mirror rather than
    // approximating creature colors independently from the active preview palette.
    public bool TryPixelColorAtWorld(Vector2 world,out Vector4 color)
    {
        if(placedObjectRenderer!=null&&placedObjectRenderer.TryPixelColorAtWorld(world,out color))return true;
        color=Vector4.One;
        return false;
    }

    public bool TryGetCurrentRoomPalette(out Vector4 fogColor,out Vector4 blackColor,out float darkness)
    {
        fogColor=new Vector4(.45f,.45f,.45f,1f);
        blackColor=new Vector4(.08f,.08f,.08f,1f);
        darkness=.5f;
        CameraTarget t=null;
        if(!cameras.TryGetValue(0,out t)||t?.PaletteBytes==null)
        {
            foreach(var kv in cameras)if(kv.Value?.PaletteBytes!=null){t=kv.Value;break;}
        }
        if(t?.PaletteBytes==null||t.PaletteBytes.Length<32*8*4)return false;
        fogColor=PalettePixelFromBytes(t.PaletteBytes,1,7);
        blackColor=PalettePixelFromBytes(t.PaletteBytes,2,7);
        darkness=Math.Clamp(1f-PalettePixelFromBytes(t.PaletteBytes,30,7).X,0f,1f);
        return true;
    }

    public RainWorldRuntimeRenderer(GraphicsDevice device, ImGuiRenderer imGuiRenderer)
    {
        gd=device ?? throw new ArgumentNullException(nameof(device));
        imgui=imGuiRenderer ?? throw new ArgumentNullException(nameof(imGuiRenderer));
        factory=gd.ResourceFactory;
        LightingDebugLog.StartSession($"backend={gd.BackendType}; base={AppContext.BaseDirectory}; purpose=trace Darkness/SuperStructureProjector/LevelColor/PreLevel without changing Fog");
        if(gd.BackendType!=GraphicsBackend.Direct3D11)throw new NotSupportedException("Rain World LevelColor bytecode is D3D11 DXBC; Preview Runtime requires Direct3D11.");

        string dir=Path.Combine(AppContext.BaseDirectory,"RuntimeShaders");
        byte[] vs=File.ReadAllBytes(Path.Combine(dir,"LevelColor.VS.dxbc"));
        byte[] ps=File.ReadAllBytes(Path.Combine(dir,"LevelColor.PS.dxbc"));
        vertexShader=factory.CreateShader(new ShaderDescription(ShaderStages.Vertex,vs,"VS"));
        fragmentShader=factory.CreateShader(new ShaderDescription(ShaderStages.Fragment,ps,"FS"));

        // D3D11 CreateInputLayout must match the compiled Unity vertex shader input signature.
        // LevelColor.VS.dxbc ISGN: POSITION0.xyzw, NORMAL0.xyz, TEXCOORD0.xyzw.
        VertexLayoutDescription vertexLayout=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float4),
            new VertexElementDescription("NORMAL",VertexElementSemantic.Normal,VertexElementFormat.Float3),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float4));

        resourceLayout=factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("$Globals",ResourceKind.UniformBuffer,ShaderStages.Vertex|ShaderStages.Fragment),
            new ResourceLayoutElementDescription("UnityPerDraw",ResourceKind.UniformBuffer,ShaderStages.Vertex),
            new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabSampler",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MainSampler",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PalSampler",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseSampler",ResourceKind.Sampler,ShaderStages.Fragment)));

        vertexBuffer=factory.CreateBuffer(new BufferDescription((uint)(6*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer));
        indexBuffer=factory.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));
        globalsBuffer=factory.CreateBuffer(new BufferDescription(128,BufferUsage.UniformBuffer));
        unityPerDrawBuffer=factory.CreateBuffer(new BufferDescription(336,BufferUsage.UniformBuffer));

        // Logical Unity UV has y=0 at bottom. Main textures are uploaded bottom-row first below.
        Vertex[] verts={
            new Vertex(-1f, 1f,0f,1f), new Vertex(1f, 1f,1f,1f), new Vertex(1f,-1f,1f,0f),
            new Vertex(-1f, 1f,0f,1f), new Vertex(1f,-1f,1f,0f), new Vertex(-1f,-1f,0f,0f)};
        gd.UpdateBuffer(vertexBuffer,0,verts);
        ushort[] inds={0,1,2,3,4,5};gd.UpdateBuffer(indexBuffer,0,inds);

        Array.Clear(unityPerDraw,0,unityPerDraw.Length);
        unityPerDraw[0]=unityPerDraw[5]=unityPerDraw[10]=unityPerDraw[15]=1f; // glstate_matrix_mvp identity
        gd.UpdateBuffer(unityPerDrawBuffer,0,unityPerDraw);

        grabTexture=factory.CreateTexture(TextureDescription.Texture2D(1,1,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
        gd.UpdateTexture(grabTexture,new byte[]{0,0,0,0},0,0,0,1,1,1,0,0);
        grabView=factory.CreateTextureView(grabTexture);
        commands=factory.CreateCommandList();

        // OutputDescription is format-only; all per-camera framebuffers below use the same format.
        Texture probe=factory.CreateTexture(TextureDescription.Texture2D(1,1,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
        Framebuffer probeFb=factory.CreateFramebuffer(new FramebufferDescription(null,probe));
        GraphicsPipelineDescription pd=new GraphicsPipelineDescription
        {
            BlendState=BlendStateDescription.SingleAlphaBlend,
            DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,
            ResourceLayouts=new[]{resourceLayout},
            ShaderSet=new ShaderSetDescription(new[]{vertexLayout},new[]{vertexShader,fragmentShader}),
            Outputs=probeFb.OutputDescription
        };
        pipeline=factory.CreateGraphicsPipeline(ref pd);
        // Same exact serialized LevelColor shaders, but with blending disabled so we retain the
        // fragment shader's raw RGBA. Keep that intermediate in FP16: the real LevelColor.shader
        // executes Darkness/Contrast/etc in one fragment shader before the final UNorm target.
        // A BGRA8 intermediate clipped and quantized the raw source between those two source stages.
        Texture rawProbe=factory.CreateTexture(TextureDescription.Texture2D(1,1,1,1,VeldridPixelFormat.R16_G16_B16_A16_Float,TextureUsage.RenderTarget));
        Framebuffer rawProbeFb=factory.CreateFramebuffer(new FramebufferDescription(null,rawProbe));
        pd.BlendState=BlendStateDescription.SingleOverrideBlend;
        pd.Outputs=rawProbeFb.OutputDescription;
        levelColorRawPipeline=factory.CreateGraphicsPipeline(ref pd);
        try { deepWater=new RainWorldDeepWaterRenderer(gd,probeFb.OutputDescription); deepWaterInitError=string.Empty; }
        catch(Exception waterEx) { deepWater=null; deepWaterInitError=waterEx.Message; }
        try { snowSourceRenderer=new RainWorldSnowSourceRenderer(gd,probeFb.OutputDescription); }
        catch { snowSourceRenderer=null; }
        try { placedObjectRenderer=new RainWorldPlacedObjectRuntimeRenderer(gd,probeFb.OutputDescription); }
        catch(Exception objEx) { placedObjectRenderer=null; RuntimeObjectLog.Write("INIT-FAIL","*","*","*",objEx.GetType().Name+": "+objEx.Message); }
        try { colorEffectsRenderer=new RainWorldColorEffectsRenderer(gd,probeFb.OutputDescription); LightingDebugLog.Write("DARKNESS-INIT","RainWorldColorEffectsRenderer ready"); }
        catch(Exception colorFxEx) { colorEffectsRenderer=null; LightingDebugLog.Write("DARKNESS-INIT-FAIL",colorFxEx.GetType().Name+": "+colorFxEx.Message); RuntimeObjectLog.Write("INIT-FAIL","ColorEffects","RoomEffect","Futile/LevelColor",colorFxEx.GetType().Name+": "+colorFxEx.Message); }
        try { heatWaveRenderer=new RainWorldHeatWaveRenderer(gd,probeFb.OutputDescription); RuntimeObjectLog.Write("INIT","HeatWave","RoomEffect","Futile/LevelColor + local keyword levelheat","source shader runtime ready"); }
        catch(Exception heatEx) { heatWaveRenderer=null; RuntimeObjectLog.Write("INIT-FAIL","HeatWave","RoomEffect","Futile/LevelColor(levelheat)",heatEx.GetType().Name+": "+heatEx.Message); }
        try { voidMeltRenderer=new RainWorldVoidMeltRenderer(gd,probeFb.OutputDescription); RuntimeObjectLog.Write("INIT","VoidMelt","RoomEffect","Futile/LevelMelt","source shader runtime ready"); }
        catch(Exception meltEx) { voidMeltRenderer=null; RuntimeObjectLog.Write("INIT-FAIL","VoidMelt","RoomEffect","Futile/LevelMelt",meltEx.GetType().Name+": "+meltEx.Message); }
        try { lightingEffectsRenderer=new RainWorldLightingEffectsRenderer(gd,probeFb.OutputDescription); }
        catch(Exception lightFxEx) { lightingEffectsRenderer=null; RuntimeObjectLog.Write("INIT-FAIL","LightingEffects","RoomEffect","RoomCamera.ApplyPalette",lightFxEx.GetType().Name+": "+lightFxEx.Message); }
        try { creatureStaticPreviewRenderer=new RainWorldCreatureStaticPreviewRenderer(gd,probeFb.OutputDescription); }
        catch { creatureStaticPreviewRenderer=null; }
        rawProbeFb.Dispose();rawProbe.Dispose();
        probeFb.Dispose();probe.Dispose();
        status=placedObjectRenderer!=null ? "Rain World Futile/LevelColor + semantic DeepWater runtime loaded." : "Rain World LevelColor loaded; PlacedObject/DeepWater runtime unavailable.";
    }

    public void UpdateAndRender(MainForm core,RuntimeAtmosphereLayer atmosphere,bool active,bool forceAllCameras=false,float physicalRenderScale=1f,bool isolatedStateSettings=false,int onlyCameraIndex=-1,int cameraTargetSlot=-1,bool prepareAssets=true)
    {
        if(disposed||!active||core?.Document==null)return;
        LastFrameHadError=false;
        LastFrameError=string.Empty;
        try
        {
            LastPrepareAssetsMs=LastPrepAtlasMs=LastPrepExtraMs=LastPrepDecorMs=LastSettingsReadMs=LastWaterRecordMs=LastSubmitMs=0;
            LastRenderedCameraCount=LastSkippedCameraCount=0;
            EnsureNoise(core);
            EnsureNoise2(core);
            if(noiseTexture==null){status="LevelColor waiting for Rain World NoiseTex.";return;}
            LevelDocument doc=core.Document;
            string documentKey=doc.FilePath??string.Empty;
            // FilePath is not a sufficient room identity: reloads can create a fresh LevelDocument
            // with the same path, and external/static preview documents may have an empty path. The
            // preview camera revision can also restart at a value already used by the previous room.
            // Track the actual document instance and force every per-camera encoded LevelTex/background
            // cache to refresh on a document boundary. This is particularly important for LightSource /
            // LightFixture because their shader depth/occlusion comes from target.LevelPixels/MainTex.
            bool documentChanged=!ReferenceEquals(runtimeDocumentRef,doc)||!string.Equals(runtimeSettingsDocument,documentKey,StringComparison.OrdinalIgnoreCase);
            if(documentChanged)
            {
                runtimeDocumentRef=doc;
                runtimeDocumentGeneration++;
                runtimeSettingsDocument=documentKey;runtimeSettingsCache.Clear();runtimeSettingsStateRevision=int.MinValue;
                try{placedObjectRenderer?.ResetRoomSimulationState();}catch{}
            }
            var devState=IntegratedDevToolsRuntime.State;
            int stateRevision=devState?.Revision??int.MinValue;
            bool settingsStateChanged=stateRevision!=runtimeSettingsStateRevision;
            runtimeSettingsStateRevision=stateRevision;
            string rainWorldRoot=GetRainWorldRootCached(core);
            bool hasDynamicLevel=placedObjectRenderer!=null&&devState!=null&&placedObjectRenderer.HasDynamicLevelElements(devState);
            // World Editor cards do not need a 1400x800 framebuffer per camera only to downscale it
            // immediately afterwards. Preserve the logical camera size for all DevTools/runtime math,
            // but allow a smaller physical framebuffer. DynamicLevel and BrokenPalette depend on raw
            // encoded-texture copies, so keep those uncommon branches 1:1 rather than resampling encoded data.
            float effectivePhysicalScale=Math.Clamp(physicalRenderScale,0.05f,1f);
            if(hasDynamicLevel||IntegratedDevToolsRuntime.Amount("BrokenPalette")>0f)effectivePhysicalScale=1f;
            int count=Math.Max(1,doc.Cameras?.Count??0);
            if(cameraTargetSlot<0)PruneTargets(count);
            // Preload Futile atlas-backed PlacedObject sprites before recording the GPU frame.
            // Loading them lazily inside Render() caused native D3D11 crashes for LanternOnStick
            // and HolyFire in 0.3.76.
            long prepStamp=System.Diagnostics.Stopwatch.GetTimestamp();
            placedObjectRenderer?.SetEditorContentRevision(core.ImGuiGetPreviewSourceRevision());
            if(prepareAssets)
            {
                try{placedObjectRenderer?.PrepareAssets(devState,rainWorldRoot,doc);}
                catch(Exception ex){RuntimeObjectLog.WriteOnce("ATLAS-PREP-ERROR","frame","RainWorldRuntimeRenderer","PrepareAssets",ex.GetType().Name+": "+ex.Message);}
            }
            LastPrepareAssetsMs=RuntimePerformanceLog.ElapsedMs(prepStamp);
            var prepOwner=placedObjectRenderer;
            LastPrepAtlasMs=prepOwner!=null?prepOwner.LastPrepAtlasMs:0;
            LastPrepExtraMs=prepOwner!=null?prepOwner.LastPrepExtraMs:0;
            LastPrepDecorMs=prepOwner!=null?prepOwner.LastPrepDecorMs:0;
            placedObjectRenderer?.BeginFrame();
            commands.Begin();
            bool any=false;
            for(int cam=0;cam<count;cam++)
            {
                if(onlyCameraIndex>=0&&cam!=onlyCameraIndex)continue;
                // Normal live Preview owns one CameraTarget per authored camera. Static World capture
                // passes cameraTargetSlot>=0 and reuses a bounded RoomCamera-like streaming slot.
                int targetKey=cameraTargetSlot>=0?cameraTargetSlot:cam;
                // Each camera owns an independent 1400x800-ish runtime pipeline. In a large room
                // the editor may have 10-20 cameras while only a few intersect the current canvas.
                // Offscreen camera output cannot contribute to the clipped ImGui viewport, so skip
                // all GPU passes for it and render it immediately when the user pans into range.
                if(!forceAllCameras && core.ImGuiFrontendActive && doc.Cameras!=null && cam<doc.Cameras.Count && core.ImGuiCanvas!=null && !core.ImGuiCanvas.ImGuiCameraIntersectsViewport(doc.Cameras[cam]))
                {
                    LastSkippedCameraCount++;
                    continue;
                }
                LastRenderedCameraCount++;
                Bitmap encoded=null;bool encodedBorrowed=false;
                try
                {
                    int rev=core.ImGuiGetPreviewCameraRevision(cam);
                    CameraTarget target=GetOrCreateTarget(targetKey);
                    if(target.SourceCameraIndex!=cam||target.DocumentGeneration!=runtimeDocumentGeneration||target.Revision!=rev||target.MainTex==null)
                    {
                        encoded=core.ImGuiGetEncodedPreviewCameraForRuntime(cam,out encodedBorrowed);
                        if(encoded==null)continue;
                        EnsureCameraTextures(target,encoded.Width,encoded.Height,effectivePhysicalScale);
                        target.LevelPixels=UploadUnityBitmap(target.MainTex,encoded);
                        // RoomCamera loads <room>_<camera>_bkg.png into a separate BackgroundTexture.
                        // It is drawn BEFORE LevelColor and therefore exists in LevelColor's named
                        // _PreLevelColorGrab. Never fold it into LevelTex: LightBloom's Lit test must
                        // remain sourced exclusively from the encoded main camera PNG.
                        using(Bitmap bkg=TryLoadPreviewBackground(core,doc,cam))
                        using(Bitmap preBkg=BuildBackgroundPreLevelMask(bkg,encoded))
                        {
                            target.HasBackground=preBkg!=null;
                            if(preBkg!=null)
                            {
                                EnsureBackgroundTexture(target);
                                UploadUnityBitmap(target.BackgroundTex,preBkg);
                            }
                            LightingDebugLog.Write("LEVELTEX-AUTHORITY",$"cam={cam} source=encoded-camera-png size={encoded.Width}x{encoded.Height} background={(target.HasBackground?"separate-masked-bkg":"none")}; finalImage-is-display-only");
                        }
                        target.SourceCameraIndex=cam;
                        target.Revision=rev;
                        target.DocumentGeneration=runtimeDocumentGeneration;
                    }
                    long settingsStamp=System.Diagnostics.Stopwatch.GetTimestamp();
                    MainForm.PreviewRuntimeSettingsBridge s=SnapshotRuntimeSettings(cam,GetRuntimeSettings(core,cam,settingsStateChanged,isolatedStateSettings));
                    LastSettingsReadMs+=RuntimePerformanceLog.ElapsedMs(settingsStamp);
                    var debugDarkFx=IntegratedDevToolsRuntime.GetEffect("Darkness");
                    var debugProjectorFx=IntegratedDevToolsRuntime.GetEffect("SuperStructureProjector");
                    var debugSunFx=IntegratedDevToolsRuntime.GetEffect("SunBlock");
                    bool lightingDebugActive=debugDarkFx!=null||debugProjectorFx!=null||debugSunFx!=null;
                    if(lightingDebugActive)
                    {
                        LightingDebugLog.ThrottleLazy($"cam-state-{cam}",.75,"FRAME-STATE",()=>
                            $"cam={cam} rev={rev} stateRev={stateRevision} changed={settingsStateChanged} size={target.W}x{target.H} ShowEffects={atmosphere.ShowEffects} " +
                            $"DarknessFx={(debugDarkFx==null?"missing":debugDarkFx.Amount.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture))} appliedDarkness={s.Darkness:0.###} " +
                            $"ProjectorFx={(debugProjectorFx==null?"missing":debugProjectorFx.Amount.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture))} SunBlock={(debugSunFx==null?"missing":"present amount="+debugSunFx.Amount.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture))} " +
                            $"effects=[{IntegratedDevToolsRuntime.EffectSignature()}]");
                    }
                    if(debugProjectorFx!=null&&debugProjectorFx.Amount>0f&&target.LevelPixels!=null)
                        LightingDebugLog.ThrottleLazy($"level-shadow-stats-{cam}",.75,"LEVEL-SHADOW-ENCODING",()=>
                            AnalyzeLevelShadowEncoding(target.LevelPixels,target.W,target.H));
                    EnsurePalette(core,target,s,atmosphere);
                    // Lightning.cs is not a drawable. RoomCamera mutates palette sky/fog pixels and,
                    // for non-background-only Lightning, replaces the rain-cycle base light BEFORE
                    // Clouds are applied. Restore the immutable base palette every frame so removing
                    // the effect cannot leave a stale flash behind.
                    float? lightningBaseLight=null;
                    if(target.BasePaletteBytes!=null)
                    {
                        if(target.PaletteBytes==null||target.PaletteBytes.Length!=target.BasePaletteBytes.Length)
                            target.PaletteBytes=(byte[])target.BasePaletteBytes.Clone();
                        else System.Buffer.BlockCopy(target.BasePaletteBytes,0,target.PaletteBytes,0,target.BasePaletteBytes.Length);
                        if(placedObjectRenderer!=null&&devState!=null&&placedObjectRenderer.PrepareLightningRoomCamera(doc,devState,atmosphere,target.BasePaletteBytes,out bool lightningBkgOnly,out float lightningLight,out Vector4 lightningSky,out Vector4 lightningFog))
                        {
                            SetPalettePixelBytes(target.PaletteBytes,0,7,lightningSky);
                            SetPalettePixelBytes(target.PaletteBytes,1,7,lightningFog);
                            if(!lightningBkgOnly)lightningBaseLight=lightningLight;
                        }
                        target.LevelPaletteBytes=ApplyLevelColorDarknessToPalette(target.PaletteBytes,Math.Clamp(s.Darkness,0f,1f),target.LevelPaletteBytes);
                        gd.UpdateTexture(target.PaletteTex,target.PaletteBytes,0,0,0,32,8,1,0,0);
                        gd.UpdateTexture(target.LevelPaletteTex,target.LevelPaletteBytes,0,0,0,32,8,1,0,0);
                    }
                    float roomCameraBaseLight=lightningBaseLight??ComputeRoomCameraBaseLight(s,atmosphere);
                    EnsureResourceSet(target,hasDynamicLevel);
                    FillGlobals(doc,cam,target.W,target.H,s,atmosphere,lightningBaseLight);
                    // RoomCamera.DrawUpdate PixelShift: only active when Futile reports aspect-ratio
                    // irregularity. It moves both levelGraphic and backgroundGraphic by integer pixels:
                    // x -= ((int)(amount*8)%3), y -= ((int)(amount*8)/3). In the shader path the
                    // equivalent content translation is an equal offset of _spriteRect's sample origin.
                    float pixelShiftAmount=atmosphere.ShowEffects?Math.Clamp(IntegratedDevToolsRuntime.Amount("PixelShift"),0f,1f):0f;
                    if(pixelShiftAmount>0f)
                    {
                        // Futile.subjectToAspectRatioIrregularity is based on the canvas/reference
                        // resolution aspect, not RoomCamera's inner (screen-34, min(768,screen-32)) rect.
                        // Rain World's canonical reference is 1366:768 ~= 1.77864587.
                        float referenceW=Math.Max(1f,target.W),referenceH=Math.Max(1f,target.H);
                        bool aspectIrregular=MathF.Abs((referenceW/referenceH)/1.77864587f-1f)>0.00001f;
                        if(aspectIrregular)
                        {
                            int pshift=(int)(pixelShiftAmount*8f),dx=pshift%3,dy=pshift/3;
                            // The gate is reference-resolution aspect, but the LevelGraphic translation
                            // is represented in the same RoomCamera.sSize domain used to build _spriteRect.
                            float spriteW=Math.Max(1f,target.W-34f),spriteH=Math.Min(768f,Math.Max(1f,target.H-32f));
                            globals[8]+=dx/spriteW;globals[10]+=dx/spriteW;globals[9]+=dy/spriteH;globals[11]+=dy/spriteH;
                            RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","PixelShift","RoomEffect","RoomCamera.DrawUpdate","0.3.318 aspect-irregular branch exact integer shift: n=(int)(amount*8), x-=n%3, y-=n/3; represented in LevelGraphic _spriteRect sampling.");
                        }
                        else RuntimeObjectLog.WriteOnce("EFFECT-DEPENDENCY","PixelShift","RoomEffect","Futile.subjectToAspectRatioIrregularity","PixelShift authored but inactive because Preview camera uses Rain World's regular 1366:768 viewport aspect; source does nothing in this condition.");
                    }
                    // The same globals buffer is reused by every camera. Record the update in the
                    // command list so each camera draw observes its own RoomCamera snapshot.
                    commands.UpdateBuffer(globalsBuffer,0,globals);
                    if(lightingDebugActive)
                        LightingDebugLog.ThrottleInterpolated($"level-globals-{cam}",.75,"LEVELCOLOR-GLOBALS",
                            $"spriteRect={globals[8]:0.####},{globals[9]:0.####},{globals[10]:0.####},{globals[11]:0.####} lightDir={globals[12]:0.####},{globals[13]:0.####} pixel={globals[14]:0.######},{globals[15]:0.######} light={globals[6]:0.###} clouds={s.Clouds:0.###} danger={s.DangerType} rain={atmosphere.Rain}");
                    if(debugProjectorFx!=null&&debugProjectorFx.Amount>0f)
                    {
                        // Source relationship: both projector lighting and LightBloom target the encoded
                        // light-capable LevelTex family (red > 90), but they are separate passes. Projector
                        // is resolved here by LevelColor's Shadows GrabPass; LightBurn runs later in Bloom.
                        bool hardLocked=globals[6]<=-0.875f;
                        LightingDebugLog.ThrottleInterpolated($"projector-light-gate-{cam}",.75,"PROJECTOR-LIGHT-GATE",
                            $"clouds={s.Clouds:0.###} danger={s.DangerType} rain={atmosphere.Rain} effectiveLight={globals[6]:0.###} hardShadowLocked={hardLocked} LevelColorGate=red>90 depth>=5 GrabPass=PreLevel LightBurnDependency=False; LightBurnGate=CreatureMask literal(depth<=5 pass; depth>5 requires PreLevelGrab==0)");
                    }
                    // Watcher TerrainCurveMaskSource is a MaskMaker producer, not a normal Sand
                    // sprite. Build the room-global _SlopedTerrainMask before LevelColor / placed objects /
                    // Water so all later source ports see continuous TerrainCurve/LocalTerrain geometry.
                    if(placedObjectRenderer!=null&&devState!=null&&target.SlopedTerrainMaskFramebuffer!=null&&target.SlopedTerrainMaskView!=null)
                    {
                        placedObjectRenderer.RenderTerrainCurveMask(commands,doc,devState,cam,target.W,target.H,atmosphere,target.MainView,noiseView,target.SlopedTerrainMaskView,target.SlopedTerrainMaskFramebuffer);
                        commands.SetFramebuffer(target.Framebuffer);
                    }

                    Texture frameLevelTex=target.MainTex;
                    ResourceSet frameLevelSet=target.ResourceSet;
                    if(hasDynamicLevel)
                    {
                        // Watcher DynamicLevelElement is not a normal sprite. Its encoded Illustration
                        // is merged into the room LevelTexture and only then consumed by Futile/LevelColor.
                        // Drawing smallfan/hugeturbine as RGBA after LevelColor exposes the raw red/white
                        // level-data texture, which is exactly the 0.3.92 bug reported from Preview.
                        commands.CopyTexture(target.MainTex,target.DynamicLevelTex);
                        commands.SetFramebuffer(target.DynamicLevelFramebuffer);
                        placedObjectRenderer.RenderDynamicLevelElements(commands,doc,cam,target.W,target.H,devState,atmosphere,target.MainView,noiseView,noise2View??noiseView,target.DynamicLevelTex,target.DynamicLevelFramebuffer,target.TerrainGrassBaseTex,target.TerrainGrassBaseView,target.TerrainGrassDepthFramebuffer,target.TerrainGrassDepthView);
                        frameLevelTex=target.DynamicLevelTex;
                        frameLevelSet=target.DynamicLevelResourceSet;
                    }
                    // Futile/LevelColor uses a GrabPass. In vanilla, the RoomCamera "Shadows"
                    // container has already rendered when levelGraphic/LevelColor samples _GrabTexture.
                    // 0.3.93 incorrectly drew SpotLight into OutputTex while LevelColor still sampled a
                    // permanent 1x1 black texture, so Spotlight could never affect the level.
                    // LevelColor.shader owns `GrabPass {}` + `GrabPass {"_PreLevelColorGrab"}`.
                    // Keep the existing Shadows/BackgroundShortcuts emulation intact here: the optional
                    // RoomCamera BackgroundTexture is tracked separately and folded into LightBloom's
                    // CreatureMask eligibility.  Seeding it here would let SunBlock's fullscreen clear
                    // overwrite the background afterwards, reversing the real RoomCamera container order.
                    bool brokenPalettePre=atmosphere.ShowEffects&&IntegratedDevToolsRuntime.Amount("BrokenPalette")>0f;
                    // BrokenPalette branch: RoomCamera changes levelGraphic to FShader.defaultShader and
                    // moves it from Foreground to Background. Seed PreLevel with the raw encoded graphic
                    // BEFORE Shadows. VoidSea intentionally has no standalone preview runtime in RVE.
                    if(brokenPalettePre)
                    {
                        commands.SetFramebuffer(target.Framebuffer); // detach PreLevelTex before CopyTexture
                        commands.CopyTexture(frameLevelTex,target.PreLevelTex);
                        commands.SetFramebuffer(target.PreLevelFramebuffer);
                        RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","BrokenPalette","RoomEffect","RoomCamera.MoveCamera2","0.3.318 defaultShader raw LevelGraphic moved to Background container before Shadows; Amount is a nonzero gate, not blend strength.");
                    }
                    else
                    {
                        commands.SetFramebuffer(target.PreLevelFramebuffer);
                        commands.ClearColorTarget(0,new RgbaFloat(0f,0f,0f,0f));
                    }
                    bool debugPreLevelAny=false;
                    if(placedObjectRenderer!=null && devState!=null)
                        debugPreLevelAny=placedObjectRenderer.RenderPreLevelShadows(commands,doc,cam,target.W,target.H,devState,atmosphere,frameLevelTex,target.RainTex,target.PreLevelTex,target.PaletteTex,noiseView,noise2View??noiseView,target.PaletteBytes,target.PreLevelFramebuffer,cameraTargetSlot);
                    // CosmeticSprite defaults to Midground. ZeroGSpecks/CorruptionSpores therefore
                    // exist before the Foreground LevelGraphic and are naturally occluded by solid
                    // room geometry. GreenSpark depth==0 lives in Items, also before LevelColor.
                    if(placedObjectRenderer!=null&&devState!=null)
                        placedObjectRenderer.RenderDecorationMidgroundLayer(commands,doc,devState,
                            doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count?RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam).X:0f,
                            doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count?RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam).Y:0f,
                            target.W,target.H,atmosphere,target.PaletteBytes);
                    // Remaining RoomCamera Midground children created by placed objects come after
                    // SaltFlakeStalk (effect constructor runs before the placed-object load loop).
                    if(placedObjectRenderer!=null&&devState!=null)
                    {
                        Vector2 midCam=doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count?RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam):Vector2.Zero;
                        placedObjectRenderer.RenderPreLevelWaterMidgroundLayer(commands,doc,devState,atmosphere,midCam.X,midCam.Y,target.W,target.H,target.PaletteBytes);
                    }
                    // RoomCamera container 4 (Items) is already present when Foreground/LevelColor
                    // executes its GrabPass. RoomRain splashes and BulletDrip RainSplash therefore
                    // belong in PreLevelTex, not in the later placed-object overlay.
                    if(placedObjectRenderer!=null)
                        placedObjectRenderer.RenderRoomRainItemsLayer(commands,doc,cam,target.W,target.H,atmosphere,target.PaletteBytes);
                    if(lightingDebugActive)
                        LightingDebugLog.ThrottleInterpolated($"prelevel-{cam}",.75,"PRELEVEL",$"cam={cam} renderer={(placedObjectRenderer!=null)} state={(devState!=null)} returnedAny={debugPreLevelAny} tex={target.PreLevelTex?.Width}x{target.PreLevelTex?.Height} frameLevel={(ReferenceEquals(frameLevelTex,target.DynamicLevelTex)?"dynamic":"main")}");

                    // 0.3.284 rebuild -- source-faithful LevelColor colour path.
                    //
                    // Assembly-CSharp/RoomCamera.cs:896-900 publishes the five colour globals, and
                    // shaders/LevelColor.shader:459-471 applies them to setColor BEFORE the sprite
                    // returns into `Blend SrcAlpha OneMinusSrcAlpha`. The supplied legacy serialized
                    // LevelColor DXBC does not contain those five current uniforms, so reproduce the
                    // exact missing source stage without moving Darkness outside LevelColor:
                    //
                    //   serialized LevelColor DXBC (blend OFF, RAW RGBA, GrabPass still exact)
                    //       -> source lines 459-464 (RGB only)
                    //       -> hardware SingleAlphaBlend over the same PreLevel/Shadows target.
                    //
                    // This replaces both failed approaches: no manual alpha equation (0.3.282) and no
                    // post-process of an already-composited room (0.3.283).
                    // RoomCamera.cs shader precedence (current 1.11.8 source): VoidMelt owns
                    // LevelMelt first; HeatWave is the following else-if and uses LevelHeat with
                    // levelGraphic.alpha = amount / 2. Never allow HeatWave to override VoidMelt.
                    float heatWaveAmount=atmosphere.ShowEffects?Math.Clamp(IntegratedDevToolsRuntime.Amount("HeatWave"),0f,1f):0f;
                    float voidMeltAmount=atmosphere.ShowEffects?Math.Clamp(IntegratedDevToolsRuntime.Amount("VoidMelt"),0f,1f):0f;
                    float brokenPaletteAmount=atmosphere.ShowEffects?Math.Clamp(IntegratedDevToolsRuntime.Amount("BrokenPalette"),0f,1f):0f;
                    // RoomCamera.NewRoom: BrokenPalette is the first branch, then VoidMelt, then HeatWave.
                    // Even though BrokenPalette belongs to Unsorted rather than this Decoration block,
                    // it must suppress LevelHeat when effects are combined in one _settings file.
                    bool voidMeltSelected=voidMeltAmount>0f&&brokenPaletteAmount<=0f&&voidMeltRenderer!=null;
                    bool heatSelected=heatWaveAmount>0f&&brokenPaletteAmount<=0f&&voidMeltAmount<=0f&&heatWaveRenderer!=null;
                    bool renderedLevel=false;
                    if(brokenPaletteAmount>0f)
                    {
                        // BrokenPalette already rendered raw LevelGraphic in Background/PreLevel above.
                        // Foreground LevelColor must not execute now; just promote current PreLevel.
                        // VoidSea is deliberately ignored by Preview rendering and stays serialization-only.
                        commands.SetFramebuffer(target.RainFramebuffer);
                        commands.CopyTexture(target.PreLevelTex,target.OutputTex);
                        commands.SetFramebuffer(target.Framebuffer);
                        renderedLevel=true;
                    }
                    else if(voidMeltSelected)
                    {
                        try
                        {
                            commands.SetFramebuffer(target.RainFramebuffer);
                            commands.CopyTexture(target.PreLevelTex,target.OutputTex);
                            commands.SetFramebuffer(target.Framebuffer);
                            renderedLevel=voidMeltRenderer.Render(commands,frameLevelTex,target.PaletteTex,noiseTexture,target.PreLevelTex,
                                atmosphere.ShaderRainTime,globals[16],new Vector4(globals[8],globals[9],globals[10],globals[11]),voidMeltAmount);
                        }
                        catch(Exception meltEx)
                        {
                            renderedLevel=false;RuntimeObjectLog.WriteOnce("RUNTIME-FAIL","VoidMelt","RoomEffect","Futile/LevelMelt",meltEx.GetType().Name+": "+meltEx.Message+"; falling back to LevelColor");
                        }
                    }
                    else if(heatSelected)
                    {
                        try
                        {
                            bool rimFix=false;Vector4 atmosphereColor=new(.160784319f,.23137255f,.31764707f,1f);
                            placedObjectRenderer?.TryGetDecorationLevelShaderGlobals(devState,atmosphere,out rimFix,out atmosphereColor);
                            commands.SetFramebuffer(target.RainFramebuffer);
                            commands.CopyTexture(target.PreLevelTex,target.OutputTex);
                            commands.SetFramebuffer(target.Framebuffer);
                            renderedLevel=heatWaveRenderer.Render(commands,frameLevelTex,target.PaletteTex,noiseTexture,target.PreLevelTex,
                                atmosphere.ShaderRainTime,globals[6],new Vector4(globals[8],globals[9],globals[10],globals[11]),
                                new Vector4(globals[12],globals[13],globals[14],globals[15]),globals[16],globals[17],globals[18],globals[19],globals[20]>.5f,globals[21],
                                s,heatWaveAmount,rimFix,atmosphereColor,placedObjectRenderer?.DecorationGameplayRippleMaskView(cam));
                            RuntimeObjectLog.WriteOnceInterpolated("LEVEL-SHADER-PATH","HeatWave","RoomEffect","RoomCamera.cs precedence + RainWorld.cs LevelHeat=Futile/LevelColor(levelheat)",
                                $"LevelHeat selected; HeatWave={heatWaveAmount:0.###}; levelGraphic.alpha={heatWaveAmount*.5f:0.###}; VoidMelt={voidMeltAmount:0.###}; rimFix={(rimFix?1:0)}");
                        }
                        catch(Exception heatEx)
                        {
                            renderedLevel=false;RuntimeObjectLog.WriteOnce("RUNTIME-FAIL","HeatWave","RoomEffect","Futile/LevelColor(levelheat)",heatEx.GetType().Name+": "+heatEx.Message+"; falling back to LevelColor");
                        }
                    }
                    else if(voidMeltAmount>0f&&brokenPaletteAmount>0f)
                        RuntimeObjectLog.WriteOnce("LEVEL-SHADER-PRECEDENCE","VoidMelt","RoomEffect","RoomCamera.cs","VoidMelt LevelGraphic suppressed because BrokenPalette is active; MeltLights and the independent Bloom-container selection remain separate RoomCamera systems.");
                    else if(heatWaveAmount>0f&&brokenPaletteAmount>0f)
                        RuntimeObjectLog.WriteOnce("LEVEL-SHADER-PRECEDENCE","HeatWave","RoomEffect","RoomCamera.cs","HeatWave suppressed because BrokenPalette is active; source selects the default level shader/background branch before VoidMelt/LevelHeat.");
                    else if(heatWaveAmount>0f&&voidMeltAmount>0f)
                        RuntimeObjectLog.WriteOnce("LEVEL-SHADER-PRECEDENCE","HeatWave","RoomEffect","RoomCamera.cs","HeatWave suppressed because VoidMelt is present/active; source chooses LevelMelt before LevelHeat.");

                    bool hasColorAdjustments=!renderedLevel&&colorEffectsRenderer!=null&&colorEffectsRenderer.HasActiveAdjustments(s);
                    if(lightingDebugActive)
                        LightingDebugLog.ThrottleInterpolated($"levelcolor-select-{cam}",.75,"LEVELCOLOR-SELECT",$"cam={cam} voidMeltSelected={voidMeltSelected} heatSelected={heatSelected} specialLevelRendered={renderedLevel} colorRenderer={(colorEffectsRenderer!=null)} activeAdjustments={hasColorAdjustments} intendedPath={(renderedLevel?(voidMeltSelected?"LEVELMELT-SOURCE":"LEVELHEAT-SOURCE"):hasColorAdjustments?"RAW-DXBC -> source-lines-459-464 -> hardware-alpha":"DIRECT-DXBC")}");

                    if(!renderedLevel&&hasColorAdjustments&&colorEffectsRenderer!=null)
                    {
                        try
                        {
                            EnsureLevelColorRawTarget(target);
                            // RAW fragment path: frameLevelSet still binds PreLevelTex as _GrabTexture,
                            // so Projector/SpotLight/shadow-mask decisions remain inside the exact DXBC.
                            commands.SetFramebuffer(target.LevelColorRawFramebuffer);
                            commands.ClearColorTarget(0,new RgbaFloat(0f,0f,0f,0f));
                            commands.SetPipeline(levelColorRawPipeline);
                            commands.SetVertexBuffer(0,vertexBuffer);
                            commands.SetIndexBuffer(indexBuffer,IndexFormat.UInt16);
                            commands.SetGraphicsResourceSet(0,frameLevelSet);
                            commands.DrawIndexed(6,1,0,0,0);

                            // Seed destination with vanilla Shadows/GrabPass container. Then the rebuilt
                            // colour stage alpha-blends adjusted RAW RGBA exactly like LevelColor.shader.
                            commands.SetFramebuffer(target.RainFramebuffer);
                            commands.CopyTexture(target.PreLevelTex,target.OutputTex);
                            commands.SetFramebuffer(target.Framebuffer);
                            renderedLevel=colorEffectsRenderer.RenderAdjustedSource(commands,target.LevelColorRawTex,s);
                            if(lightingDebugActive)
                                LightingDebugLog.ThrottleInterpolated($"levelcolor-composite-{cam}",.75,"LEVELCOLOR-COMPOSITE",$"cam={cam} sourceAdjustedReturned={renderedLevel} raw={target.LevelColorRawTex?.Width}x{target.LevelColorRawTex?.Height} dst=PreLevel/Shadows output={target.OutputTex?.Width}x{target.OutputTex?.Height} source=RoomCamera.cs:896-900+LevelColor.shader:459-471");
                            if(renderedLevel)
                                RuntimeObjectLog.WriteOnce("LEVELCOLOR-PATH","Darkness","RoomEffect","Assembly-CSharp/RoomCamera.cs:896-900 + shaders/LevelColor.shader:459-471","0.3.284 RAW serialized DXBC + literal source colour block + hardware SrcAlpha/OneMinusSrcAlpha over PreLevel/Shadows");
                        }
                        catch(Exception colorCompositeEx)
                        {
                            RuntimeObjectLog.WriteOnce("RUNTIME-FAIL","LevelColorAdjust","RoomEffect","source-stage LevelColor rebuild",colorCompositeEx.GetType().Name+": "+colorCompositeEx.Message+"; falling back to direct serialized LevelColor");
                            renderedLevel=false;
                        }
                    }

                    if(!renderedLevel)
                    {
                        if(lightingDebugActive)
                            LightingDebugLog.ThrottleInterpolated($"levelcolor-direct-{cam}",.75,"LEVELCOLOR-DIRECT",$"cam={cam} using serialized DXBC + PreLevel GrabPass; reason={(hasColorAdjustments?"rebuilt source stage failed":"no active color adjustment")}");
                        commands.SetFramebuffer(target.RainFramebuffer);
                        commands.CopyTexture(target.PreLevelTex,target.OutputTex);
                        commands.SetFramebuffer(target.Framebuffer);
                        commands.SetPipeline(pipeline);
                        commands.SetVertexBuffer(0,vertexBuffer);
                        commands.SetIndexBuffer(indexBuffer,IndexFormat.UInt16);
                        commands.SetGraphicsResourceSet(0,frameLevelSet);
                        commands.DrawIndexed(6,1,0,0,0);
                    }

                    // RoomCamera.ApplyPalette puts Fog's full-screen Futile_White in Foreground,
                    // not in the later Bloom container. Run it immediately after LevelColor and before
                    // Sand/ForegroundLights/Water so its ordering matches the actual RoomCamera layer.
                    if(lightingEffectsRenderer!=null && atmosphere.ShowEffects)
                    {
                        // D3D11: detach OutputTex before using it as a CopyTexture source, then detach
                        // RainTex before copying the rendered Foreground/Fog result back. The old path
                        // copied while the same textures were still bound as RTVs; on some drivers that
                        // silently leaves the destination unchanged, which made Fog look completely dead.
                        commands.SetFramebuffer(target.PreLevelFramebuffer);
                        commands.CopyTexture(target.OutputTex,target.RainTex);
                        commands.SetFramebuffer(target.RainFramebuffer);
                        bool foregroundFx=lightingEffectsRenderer.RenderForeground(commands,target.OutputTex,frameLevelTex,target.PreLevelTex,(target.BackgroundTex??grabTexture),target.HasBackground,noiseTexture,target.SlopedTerrainMaskTex,target.PaletteBytes,atmosphere.ShaderRainTime,globals[17],roomCameraBaseLight);
                        commands.SetFramebuffer(target.PreLevelFramebuffer);
                        if(foregroundFx)commands.CopyTexture(target.RainTex,target.OutputTex);
                        commands.SetFramebuffer(target.Framebuffer);
                    }

                    // MoreSlugcats.SnowSource is not a drawable sprite. Vanilla Room.AddObject adds it to
                    // room.snowSources and RoomCamera.UpdateSnowLight drives LevelSnowShader/DisplaySnowShader.
                    // Run the fused runtime port before Water/Rain, using the same encoded LevelTex + palette.
                    if(snowSourceRenderer!=null && target.PaletteTex!=null && devState!=null)
                    {
                        commands.CopyTexture(target.OutputTex,target.RainTex);
                        commands.SetFramebuffer(target.RainFramebuffer);
                        if(snowSourceRenderer.Render(commands,doc,cam,target.W,target.H,devState,frameLevelTex,target.OutputTex,target.PaletteTex,noiseView,noise2View??noiseView,target.RainFramebuffer))
                        {
                            // Render() leaves RainFramebuffer bound. Detach RainTex before copying it
                            // back into OutputTex; D3D11 must not read/copy a texture while it is still
                            // attached as the active render target.
                            commands.SetFramebuffer(target.PreLevelFramebuffer);
                            commands.CopyTexture(target.RainTex,target.OutputTex);
                            commands.SetFramebuffer(target.Framebuffer);
                        }
                        else commands.SetFramebuffer(target.Framebuffer);
                    }

                    // Static creature previews are preview-only PNGs placed one editor geometry layer behind Layer 1.
                    // They render over the baked LevelColor result, but the encoded LevelTexture masks only
                    // depth 0..9 (Layer 1). Layers 2/3 stay behind the creature instead of occluding it.
                    // Creatures edit mode keeps its separate interactive runtime.
                    if(creatureStaticPreviewRenderer!=null && devState!=null && core.CurrentMode!=EditMode.Creatures)
                    {
                        commands.SetFramebuffer(target.Framebuffer);
                        creatureStaticPreviewRenderer.Render(commands,doc,cam,target.W,target.H,devState,frameLevelTex);
                    }

                    // PlacedObject runtime is a separate layer from DevTools serialization.
                    // Room.Loaded creates runtime IDrawable objects such as LightSource, LightBeam,
                    // LocalBlizzard etc. Render the supported vanilla adapters over the current frame.
                    // A copy is used as _GrabTexture so GrabPass/creature-mask shaders never sample
                    // the same texture that is currently bound as render target.
                    if(placedObjectRenderer!=null && target.PaletteTex!=null && devState!=null)
                    {
                        commands.CopyTexture(target.OutputTex,target.RainTex);
                        commands.SetFramebuffer(target.Framebuffer);
                        placedObjectRenderer.Render(commands,doc,cam,target.W,target.H,devState,frameLevelTex,target.RainTex,target.PreLevelTex,target.PaletteTex,noiseView,noise2View??noiseView,rainWorldRoot,s,atmosphere,target.LightEffectColor1,target.LightEffectColor2,target.LevelPixels,target.PaletteBytes,target.OutputTex,target.Framebuffer,target.PreLevelFramebuffer,cameraTargetSlot);
                    }

                    // Water is SpriteLayer "Water" (after Foreground/LevelColor) in RoomCamera.
                    // Vanilla Water sprite order is WaterSurface then DeepWater for MainSurface and each AirPocket.
                    long waterStamp=System.Diagnostics.Stopwatch.GetTimestamp();
                    if(placedObjectRenderer!=null&&target.PaletteTex!=null)
                        placedObjectRenderer.RenderWaterSurfaceLayer(commands,doc,cam,target.W,target.H,atmosphere,s,target.PaletteBytes,frameLevelTex,target.RainTex,target.PreLevelTex,target.PaletteTex,noiseView,noise2View??noiseView,cameraTargetSlot);
                    if(placedObjectRenderer!=null&&target.PaletteTex!=null)
                        placedObjectRenderer.RenderDeepWaterLayer(commands,doc,cam,target.W,target.H,atmosphere,s,frameLevelTex,target.RainTex,target.PreLevelTex,target.PaletteTex,noiseView,noise2View??noiseView,cameraTargetSlot);
                    // Watcher Sandstorm sprite is explicitly in RoomCamera "Water" and SurfaceSandstorm
                    // creates/reuses it during Room.Loaded. Render after Water itself and before later
                    // Water-container SteamSmoke created by placed Geyser/steam systems.
                    if(placedObjectRenderer!=null&&target.PaletteTex!=null&&devState!=null)
                    {
                        commands.SetFramebuffer(target.Framebuffer);
                        placedObjectRenderer.RenderSurfaceSandstorm(commands,doc,devState,cam,target.W,target.H,atmosphere,target.PaletteBytes);
                    }
                    // SteamSmoke.SteamParticle is explicitly added to the Water container by SteamSmoke.
                    // Geyser creates it after the Water object, so it renders after WaterSurface/DeepWater.
                    if(placedObjectRenderer!=null&&target.PaletteTex!=null)
                        placedObjectRenderer.RenderWaterSteamLayer(commands,doc,cam,target.W,target.H,atmosphere,target.PaletteBytes);
                    if(placedObjectRenderer!=null&&target.PaletteTex!=null)
                        placedObjectRenderer.RenderWaterPostParticles(commands,doc,cam,target.W,target.H,atmosphere,target.PaletteBytes,frameLevelTex,target.RainTex,target.PreLevelTex,target.PaletteTex,noiseView,noise2View??noiseView,cameraTargetSlot);
                    LastWaterRecordMs+=RuntimePerformanceLog.ElapsedMs(waterStamp);
                    if(placedObjectRenderer!=null&&devState!=null&&IntegratedDevToolsRuntime.GetEffect("WaterLights")!=null&&IntegratedDevToolsRuntime.GetEffect("WaterLights").Amount>0f)
                    {
                        commands.SetFramebuffer(target.Framebuffer);
                        placedObjectRenderer.RenderWaterLightsLayer(commands,doc,cam,target.W,target.H,devState,s,atmosphere,target.LightEffectColor1,target.LightEffectColor2,target.LevelPixels,target.PaletteBytes);
                    }

                    // RoomCamera container 10: GrabShaders. RoomRain's DeathRain sprite is created
                    // before its BulletDrips, so the exact order is DeathRain -> each BulletRain streak.
                    // Both shaders use unnamed GrabPass {}, which means every drawable captures the
                    // framebuffer immediately before itself. Ping-pong EACH bullet separately instead
                    // of batching all streaks against one stale grab. Container 11 (Bloom) runs after.
                    target.UseRain=false;
                    bool roomRainVisible=atmosphere.HasRoomRainVisual;
                    bool bulletRainVisible=atmosphere.HasBulletRainVisual;
                    if(roomRainVisible||bulletRainVisible)
                    {
                        EnsureDeathRain(core,target);
                        if(target.RainFramebuffer!=null)
                        {
                            if(roomRainVisible&&deathRain!=null)
                            {
                                // Detach both resources from RTV state before CopyTexture, then render
                                // DeathRain into RainTex while sampling the pre-rain OutputTex GrabPass.
                                commands.SetFramebuffer(target.PreLevelFramebuffer);
                                commands.CopyTexture(target.OutputTex,target.RainTex);
                                commands.SetFramebuffer(target.RainFramebuffer);
                                deathRain.Render(commands,doc,cam,target.W,target.H,atmosphere,target.OutputTex,noiseView);
                                commands.SetFramebuffer(target.PreLevelFramebuffer);
                                commands.CopyTexture(target.RainTex,target.OutputTex);
                            }
                            if(bulletRainVisible&&bulletRain!=null)
                            {
                                float ts=atmosphere.RenderTimeStacker;
                                foreach(var drop in atmosphere.BulletRainParticles)
                                {
                                    // BulletRain.shader has its own GrabPass for every BulletDrip FSprite.
                                    // Seed RainTex with the current frame so transparent/outside pixels
                                    // remain unchanged, draw this single streak, then make it current.
                                    commands.SetFramebuffer(target.PreLevelFramebuffer);
                                    commands.CopyTexture(target.OutputTex,target.RainTex);
                                    commands.SetFramebuffer(target.RainFramebuffer);
                                    bulletRain.RenderOne(commands,doc,cam,target.W,target.H,drop,ts,target.OutputTex);
                                    commands.SetFramebuffer(target.PreLevelFramebuffer);
                                    commands.CopyTexture(target.RainTex,target.OutputTex);
                                }
                            }
                            // Subsequent RoomCamera containers (Bloom/WarpPoint/HUD) see GrabShaders' result.
                            commands.SetFramebuffer(target.Framebuffer);
                        }
                    }

                    // RoomCamera container 11: Bloom. Apply exactly one fullscreen effect according
                    // to RoomCamera.ApplyPalette priority, now sampling the already rain-distorted frame.
                    if(lightingEffectsRenderer!=null && atmosphere.ShowEffects)
                    {
                        // D3D11 resource-state parity with the Foreground/Fog path above: detach
                        // OutputTex before copying it into the Bloom scratch, then detach RainTex
                        // before copying the completed Bloom/LightBloom/LevelMelt2 pass back.
                        // Leaving either texture bound as RTV can make CopyTexture a silent no-op.
                        commands.SetFramebuffer(target.PreLevelFramebuffer);
                        commands.CopyTexture(target.OutputTex,target.RainTex);
                        commands.SetFramebuffer(target.RainFramebuffer);
                        bool postFx=lightingEffectsRenderer.RenderPostWater(commands,target.OutputTex,frameLevelTex,target.PreLevelTex,(target.BackgroundTex??grabTexture),target.HasBackground,noiseTexture,target.SlopedTerrainMaskTex,target.PaletteBytes,atmosphere.ShaderRainTime,globals[17],roomCameraBaseLight);
                        commands.SetFramebuffer(target.PreLevelFramebuffer);
                        if(postFx)commands.CopyTexture(target.RainTex,target.OutputTex);
                        commands.SetFramebuffer(target.Framebuffer);
                    }
                    target.UseRain=false;
                    any=true;
                }
                finally{if(!encodedBorrowed)encoded?.Dispose();}
            }
            commands.End();
            if(any)
            {
                long submitStamp=System.Diagnostics.Stopwatch.GetTimestamp();
                gd.SubmitCommands(commands);
                LastSubmitMs=RuntimePerformanceLog.ElapsedMs(submitStamp);
                string waterStatus=placedObjectRenderer==null ? " DeepWater semantic runtime unavailable." : (atmosphere.WaterRuntimeActive ? (atmosphere.WaterPhysics ? " DeepWater semantic runtime active + physics." : " DeepWater semantic runtime active (static physics).") : " DeepWater inactive: room has no Water.");
                string rainStatus=!atmosphere.HasRoomRainVisual&&!atmosphere.HasBulletRainVisual ? " RoomRain inactive." : $" RoomRain={atmosphere.EffectiveRoomRainIntensity:0.###} BulletDensity={atmosphere.GlobalBulletRainDensity:0.###}."+(deathRain!=null?" "+deathRain.Status:" DeathRain unavailable: "+deathRainInitError);
                status=(HasExactNoise?"Rain World LevelColor runtime active (DXBC + NoiseTex).":"Rain World LevelColor runtime active (DXBC; generated NoiseTex fallback).")+waterStatus+rainStatus;
            }
        }
        catch(Exception ex){try{if(commands!=null)commands.End();}catch{} LastFrameHadError=true;LastFrameError=ex.ToString().Replace(Environment.NewLine," | "); LightingDebugLog.Write("RUNTIME-EXCEPTION",LastFrameError); status="LevelColor runtime error: "+ex.Message;}
    }

    private string GetRainWorldRootCached(MainForm core)
    {
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        if(!string.IsNullOrEmpty(cachedRainWorldRoot))return cachedRainWorldRoot;
        if(lastRainWorldRootProbeStamp!=0&&(now-lastRainWorldRootProbeStamp)/(double)System.Diagnostics.Stopwatch.Frequency<1.0)return string.Empty;
        lastRainWorldRootProbeStamp=now;cachedRainWorldRoot=core?.ImGuiGetRainWorldRoot()??string.Empty;return cachedRainWorldRoot;
    }

    private MainForm.PreviewRuntimeSettingsBridge GetRuntimeSettings(MainForm core,int cameraIndex,bool stateChanged,bool isolatedStateSettings=false)
    {
        if(!runtimeSettingsCache.TryGetValue(cameraIndex,out var c))
        {
            c=new RuntimeSettingsCache();runtimeSettingsCache[cameraIndex]=c;stateChanged=true;
        }
        // Static World cards already parsed the complete inherited + room-local settings into the
        // isolated IntegratedDevToolsState. Reading PreviewRoomSettings from disk again here used to
        // perform a second room/settings reload for every newly captured card. Start from the bridge
        // defaults and let Apply() copy the resolved snapshot instead. Live Level Preview keeps the
        // normal throttled disk bridge below.
        if(isolatedStateSettings)
        {
            c.Base??=new MainForm.PreviewRuntimeSettingsBridge();
            c.Applied??=new MainForm.PreviewRuntimeSettingsBridge();
            CopyRuntimeSettings(c.Base,c.Applied);
            IntegratedDevToolsRuntime.Apply(c.Applied,cameraIndex);
            return c.Applied;
        }
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        bool refreshBase=c.Base==null||c.LastDiskReadStamp==0||(now-c.LastDiskReadStamp)/(double)System.Diagnostics.Stopwatch.Frequency>=1.0;
        if(refreshBase)
        {
            c.Base=core.ImGuiGetPreviewRuntimeSettings(cameraIndex)??new MainForm.PreviewRuntimeSettingsBridge();
            c.LastDiskReadStamp=now;stateChanged=true;
        }
        if(c.Applied==null)c.Applied=new MainForm.PreviewRuntimeSettingsBridge();

        // RoomCamera.Update rescans RoomSettings.effects every update. Do the same for the live
        // DevTools overlay instead of keying it to Revision: slider drags can change Amount between
        // revision observations, and a cached Applied bridge then renders a stale Darkness value.
        // The disk/base settings remain throttled above; this is only the in-memory overlay copy.
        CopyRuntimeSettings(c.Base,c.Applied);
        IntegratedDevToolsRuntime.Apply(c.Applied,cameraIndex);
        return c.Applied;
    }

    private static void CopyRuntimeSettings(MainForm.PreviewRuntimeSettingsBridge a,MainForm.PreviewRuntimeSettingsBridge b)
    {
        if(a==null||b==null)return;
        b.Palette=a.Palette;b.FadePalette=a.FadePalette;b.FadeAmount=a.FadeAmount;
        int morePaletteCount=a.MoreFadePalettes?.Length??0;if(b.MoreFadePalettes==null||b.MoreFadePalettes.Length!=morePaletteCount)b.MoreFadePalettes=morePaletteCount==0?Array.Empty<int>():new int[morePaletteCount];if(morePaletteCount>0)Array.Copy(a.MoreFadePalettes,b.MoreFadePalettes,morePaletteCount);
        int moreAmountCount=a.MoreFadeAmounts?.Length??0;if(b.MoreFadeAmounts==null||b.MoreFadeAmounts.Length!=moreAmountCount)b.MoreFadeAmounts=moreAmountCount==0?Array.Empty<float>():new float[moreAmountCount];if(moreAmountCount>0)Array.Copy(a.MoreFadeAmounts,b.MoreFadeAmounts,moreAmountCount);
        b.EffectColorA=a.EffectColorA;b.EffectColorB=a.EffectColorB;
        b.Clouds=a.Clouds;b.Grime=a.Grime;b.RainIntensity=a.RainIntensity;b.CeilingDrips=a.CeilingDrips;b.RumbleIntensity=a.RumbleIntensity;
        b.WaveAmplitude=a.WaveAmplitude;b.WaveLength=a.WaveLength;b.WaveSpeed=a.WaveSpeed;b.SecondWaveAmplitude=a.SecondWaveAmplitude;b.SecondWaveLength=a.SecondWaveLength;
        b.WaterViscosity=a.WaterViscosity;b.WaterDepth=a.WaterDepth;b.WetTerrain=a.WetTerrain;b.Darkness=a.Darkness;b.Brightness=a.Brightness;b.Contrast=a.Contrast;b.Desaturation=a.Desaturation;b.Hue=a.Hue;b.DayNight=a.DayNight;b.DarkenLights=a.DarkenLights;
        b.DuskPalette=a.DuskPalette;b.NightPalette=a.NightPalette;b.DangerType=a.DangerType;b.SettingsPath=a.SettingsPath;
    }

    // RoomCamera.Update copies effect/settings state once, then DrawUpdate consumes that snapshot.
    // Keep the preview render camera-frame immutable too; the cached bridge itself is reused/mutated
    // when DevTools revisions change.
    private MainForm.PreviewRuntimeSettingsBridge SnapshotRuntimeSettings(int cameraIndex,MainForm.PreviewRuntimeSettingsBridge a)
    {
        if(!runtimeSettingsCache.TryGetValue(cameraIndex,out var c))
        {
            c=new RuntimeSettingsCache();runtimeSettingsCache[cameraIndex]=c;
        }
        c.Snapshot??=new MainForm.PreviewRuntimeSettingsBridge();
        if(a==null)a=new MainForm.PreviewRuntimeSettingsBridge();
        CopyRuntimeSettings(a,c.Snapshot);
        return c.Snapshot;
    }

    // Assembly-CSharp/RoomCamera.DrawUpdate source:
    //   a=1; if DangerType!=None a=rainCycle.ShaderLight; lightning may override a;
    //   if Clouds==0 _light=1; else _light=Lerp(Lerp(a,-1,Clouds),-.4,ghostMode).
    // Preview has no realized Ghost/lightning object in this renderer; ghostMode is therefore 0.
    // When the explicit Rain toggle represents active death-rain, GlobalRain.ShaderLight is -1 for
    // the normal death-rain modes (the calm-before-storm oscillation is owned by the rain runtime).
    private static float ComputeRoomCameraBaseLight(MainForm.PreviewRuntimeSettingsBridge s,RuntimeAtmosphereLayer atmosphere)
    {
        if(s==null||atmosphere==null||!atmosphere.ShowEffects)return 1f;
        float a=1f;
        string danger=s.DangerType??string.Empty;
        if(!danger.Equals("None",StringComparison.OrdinalIgnoreCase))
        {
            // RoomCamera.cs:871-873 uses rainCycle.ShaderLight before Clouds are applied.
            // Direct-preview Rain represents the realized death-rain endpoint; otherwise keep the
            // pre-rain bright endpoint because Preview has no authored RainCycle.TimeUntilRain field.
            a=atmosphere.Rain?-1f:1f;
        }
        return a;
    }

    private static float ComputeRoomCameraShaderLight(MainForm.PreviewRuntimeSettingsBridge s,RuntimeAtmosphereLayer atmosphere,float? lightningBaseLight=null)
    {
        if(s==null||atmosphere==null||!atmosphere.ShowEffects)return 1f;
        float clouds=Math.Clamp(s.Clouds,0f,1f);
        // RoomCamera.cs:884: Clouds==0 hard-forces _light=1 even while Lightning exists.
        if(clouds==0f)return 1f;
        float a=lightningBaseLight??ComputeRoomCameraBaseLight(s,atmosphere);
        return Lerp(a,-1f,clouds); // ghostMode=0 => outer Lerp is identity
    }

    public IntPtr GetCameraBinding(int cameraIndex)
    {
        CameraTarget t;if(!cameras.TryGetValue(cameraIndex,out t))return IntPtr.Zero;return t.UseRain&&t.RainBinding!=IntPtr.Zero?t.RainBinding:t.Binding;
    }

    // Synchronous one-shot readback used only by World Editor's static Rendered thumbnails.
    private Texture GetOrCreateReadbackStaging(CameraTarget target)
    {
        if(target==null||target.RenderW<=0||target.RenderH<=0)return null;
        if(target.ReadbackStagingTex==null)
            target.ReadbackStagingTex=factory.CreateTexture(TextureDescription.Texture2D((uint)target.RenderW,(uint)target.RenderH,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Staging));
        return target.ReadbackStagingTex;
    }

    // Normal Level Editor Preview never calls this; it keeps rendering directly from the GPU binding.
    public Bitmap CaptureCameraBitmap(int cameraIndex)
    {
        Dictionary<int,Bitmap> batch=CaptureCameraBitmaps(new[]{cameraIndex});
        return batch.TryGetValue(cameraIndex,out Bitmap bmp)?bmp:null;
    }

    // World Editor rooms can span many cameras. The old one-shot path submitted a copy and called
    // WaitForIdle once PER camera, which turned a static thumbnail into a chain of GPU stalls.
    // Batch all requested camera copies into one command list and synchronize only once.
    public Dictionary<int,Bitmap> CaptureCameraBitmaps(IEnumerable<int> cameraIndices)
    {
        var result=new Dictionary<int,Bitmap>();
        if(disposed||cameraIndices==null)return result;
        var pending=new List<(int Index,CameraTarget Target,Texture Staging)>();
        CommandList copy=null;
        try
        {
            foreach(int cameraIndex in cameraIndices)
            {
                if(result.ContainsKey(cameraIndex)||pending.Exists(x=>x.Index==cameraIndex))continue;
                if(!cameras.TryGetValue(cameraIndex,out CameraTarget t)||t==null||t.RenderW<=0||t.RenderH<=0)continue;
                Texture src=t.UseRain&&t.RainTex!=null?t.RainTex:t.OutputTex;if(src==null)continue;
                Texture staging=GetOrCreateReadbackStaging(t);if(staging==null)continue;
                pending.Add((cameraIndex,t,staging));
            }
            if(pending.Count==0)return result;

            copy=factory.CreateCommandList();copy.Begin();
            foreach(var q in pending)
            {
                Texture src=q.Target.UseRain&&q.Target.RainTex!=null?q.Target.RainTex:q.Target.OutputTex;
                if(src!=null)copy.CopyTexture(src,q.Staging);
            }
            copy.End();
            // Wait only for this readback submission. WaitForIdle blocked the whole GraphicsDevice,
            // including unrelated UI/GPU work, once for every rendered World room. Submission order
            // guarantees this fence is signalled only after the preceding runtime frame and copies.
            using(Fence captureFence=factory.CreateFence(false))
            {
                gd.SubmitCommands(copy,captureFence);
                gd.WaitForFence(captureFence);
            }

            foreach(var q in pending)
            {
                MappedResource mapped=gd.Map(q.Staging,MapMode.Read);
                try
                {
                    int w=q.Target.RenderW,h=q.Target.RenderH;
                    var bmp=new Bitmap(w,h,DrawingPixelFormat.Format32bppArgb);
                    System.Drawing.Rectangle rect=new System.Drawing.Rectangle(0,0,w,h);BitmapData bd=bmp.LockBits(rect,ImageLockMode.WriteOnly,DrawingPixelFormat.Format32bppArgb);
                    try
                    {
                        int rowBytes=checked(w*4);int dstStride=Math.Abs(bd.Stride);
                        unsafe
                        {
                            for(int y=0;y<h;y++)
                            {
                                byte* srcRow=(byte*)mapped.Data+checked((int)(y*(long)mapped.RowPitch));
                                byte* dstRow=(byte*)bd.Scan0+checked(y*dstStride);
                                System.Buffer.MemoryCopy(srcRow,dstRow,dstStride,rowBytes);
                            }
                        }
                    }
                    finally{bmp.UnlockBits(bd);}
                    result[q.Index]=bmp;
                }
                finally{gd.Unmap(q.Staging);}
            }
            return result;
        }
        catch
        {
            foreach(Bitmap b in result.Values)try{b?.Dispose();}catch{}
            result.Clear();throw;
        }
        finally
        {
            try{copy?.Dispose();}catch{}
        }
    }
    // World Editor's static room card only needs to composite/downscale the finished cameras. Expose
    // temporary GDI bitmap views directly over mapped staging memory so that path does NOT allocate
    // and copy another full 1400x800-ish CPU bitmap for every camera. The views are valid only while
    // consume executes; any result that escapes the callback must own its own storage.
    public T UseCapturedCameraBitmaps<T>(IEnumerable<int> cameraIndices,Func<IReadOnlyDictionary<int,Bitmap>,T> consume)
    {
        if(consume==null)throw new ArgumentNullException(nameof(consume));
        if(disposed||cameraIndices==null)return consume(new Dictionary<int,Bitmap>());
        var pending=new List<(int Index,CameraTarget Target,Texture Staging)>();
        var mapped=new List<(Texture Staging,Bitmap View)>();
        var views=new Dictionary<int,Bitmap>();
        CommandList copy=null;
        try
        {
            foreach(int cameraIndex in cameraIndices)
            {
                if(pending.Exists(x=>x.Index==cameraIndex))continue;
                if(!cameras.TryGetValue(cameraIndex,out CameraTarget t)||t==null||t.RenderW<=0||t.RenderH<=0)continue;
                Texture src=t.UseRain&&t.RainTex!=null?t.RainTex:t.OutputTex;if(src==null)continue;
                Texture staging=GetOrCreateReadbackStaging(t);if(staging==null)continue;
                pending.Add((cameraIndex,t,staging));
            }
            if(pending.Count==0)return consume(views);

            copy=factory.CreateCommandList();copy.Begin();
            foreach(var q in pending)
            {
                Texture src=q.Target.UseRain&&q.Target.RainTex!=null?q.Target.RainTex:q.Target.OutputTex;
                if(src!=null)copy.CopyTexture(src,q.Staging);
            }
            copy.End();
            using(Fence captureFence=factory.CreateFence(false))
            {
                gd.SubmitCommands(copy,captureFence);
                gd.WaitForFence(captureFence);
            }

            foreach(var q in pending)
            {
                MappedResource mr=gd.Map(q.Staging,MapMode.Read);
                try
                {
                    int stride=checked((int)mr.RowPitch);
                    if(stride<checked(q.Target.RenderW*4))throw new InvalidOperationException("camera staging row pitch is smaller than BGRA width");
                    // System.Drawing accepts a caller-owned scan0. It does not copy the image here;
                    // Graphics.DrawImage reads the mapped staging bytes directly during consume().
                    Bitmap view=new Bitmap(q.Target.RenderW,q.Target.RenderH,stride,DrawingPixelFormat.Format32bppArgb,mr.Data);
                    mapped.Add((q.Staging,view));views[q.Index]=view;
                }
                catch
                {
                    gd.Unmap(q.Staging);throw;
                }
            }
            return consume(views);
        }
        finally
        {
            foreach(var q in mapped)
            {
                try{q.View?.Dispose();}catch{}
                try{gd.Unmap(q.Staging);}catch{}
            }
            try{copy?.Dispose();}catch{}
        }
    }

    internal void WaitWorldStaticCaptureSlot(int slot)
    {
        if(disposed)return;
        slot=Math.Clamp(slot,0,WorldStaticCaptureSlotCount-1);
        Fence fence=worldStaticCaptureFences[slot];
        if(fence==null)
        {
            worldStaticCaptureFences[slot]=factory.CreateFence(false);
            return;
        }
        if(!worldStaticCaptureFencePending[slot])return;
        gd.WaitForFence(fence);
        gd.ResetFence(fence);
        worldStaticCaptureFencePending[slot]=false;
    }

    internal Texture CreateWorldLayoutCompositeTarget(int outputW,int outputH)
    {
        if(disposed||outputW<=0||outputH<=0)return null;
        return factory.CreateTexture(TextureDescription.Texture2D((uint)outputW,(uint)outputH,1,1,
            VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
    }

    // RoomCamera-style static capture: append one authored camera immediately after its runtime
    // submission, then fence only this tiny scratch slot. The room composite persists while the
    // expensive per-camera target stack is reused two cameras later.
    internal bool AppendWorldLayoutComposite(Texture result,CameraCompositePlacement placement,
        float minX,float minY,float scale,int outputW,int outputH,int targetSlot,bool clear)
    {
        if(disposed||result==null||placedObjectRenderer==null||outputW<=0||outputH<=0)return false;
        targetSlot=Math.Clamp(targetSlot,0,WorldStaticCaptureSlotCount-1);
        if(!cameras.TryGetValue(targetSlot,out CameraTarget target)||target?.OutputTex==null)return false;
        Framebuffer framebuffer=null;
        try
        {
            framebuffer=factory.CreateFramebuffer(new FramebufferDescription(null,result));
            worldCompositeCommands??=factory.CreateCommandList();
            placedObjectRenderer.BeginExternalCompositePass();
            worldCompositeCommands.Begin();
            worldCompositeCommands.SetFramebuffer(framebuffer);
            worldCompositeCommands.SetFullViewport(0);worldCompositeCommands.SetFullScissorRect(0);
            if(clear)worldCompositeCommands.ClearColorTarget(0,new RgbaFloat(0f,0f,0f,0f));
            target.OutputView??=factory.CreateTextureView(target.OutputTex);
            float x=(placement.X-minX)*scale,y=(placement.Y-minY)*scale;
            float w=Math.Max(1f,placement.Width*scale),h=Math.Max(1f,placement.Height*scale);
            bool drawn=placedObjectRenderer.DrawExternalTextureRect(worldCompositeCommands,target.OutputView,x,y,w,h,outputW,outputH);
            worldCompositeCommands.End();
            if(!drawn)return false;
            Fence fence=worldStaticCaptureFences[targetSlot]??=factory.CreateFence(false);
            gd.SubmitCommands(worldCompositeCommands,fence);
            worldStaticCaptureFencePending[targetSlot]=true;
            gd.DisposeWhenIdle(framebuffer);framebuffer=null;
            return true;
        }
        catch
        {
            try{worldCompositeCommands?.End();}catch{}
            throw;
        }
        finally
        {
            try{framebuffer?.Dispose();}catch{}
        }
    }

    public Texture CreateWorldLayoutComposite(IReadOnlyList<CameraCompositePlacement> placements,
        float minX,float minY,float scale,int outputW,int outputH,out int drawnCount)
    {
        drawnCount=0;
        if(disposed||placedObjectRenderer==null||placements==null||placements.Count==0||outputW<=0||outputH<=0)return null;
        Texture result=null;
        Framebuffer framebuffer=null;
        CommandList cl=null;
        try
        {
            result=factory.CreateTexture(TextureDescription.Texture2D((uint)outputW,(uint)outputH,1,1,
                VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
            framebuffer=factory.CreateFramebuffer(new FramebufferDescription(null,result));
            worldCompositeCommands??=factory.CreateCommandList();
            cl=worldCompositeCommands;
            placedObjectRenderer.BeginExternalCompositePass();
            cl.Begin();
            cl.SetFramebuffer(framebuffer);
            cl.SetFullViewport(0);cl.SetFullScissorRect(0);
            cl.ClearColorTarget(0,new RgbaFloat(0f,0f,0f,0f));
            for(int i=0;i<placements.Count;i++)
            {
                CameraCompositePlacement p=placements[i];
                if(!cameras.TryGetValue(p.CameraIndex,out CameraTarget target)||target?.OutputTex==null)continue;
                target.OutputView??=factory.CreateTextureView(target.OutputTex);
                float x=(p.X-minX)*scale,y=(p.Y-minY)*scale;
                float w=Math.Max(1f,p.Width*scale),h=Math.Max(1f,p.Height*scale);
                if(placedObjectRenderer.DrawExternalTextureRect(cl,target.OutputView,x,y,w,h,outputW,outputH))drawnCount++;
            }
            cl.End();
            if(drawnCount<=0)
            {
                result.Dispose();result=null;return null;
            }
            // D3D11 submissions on this GraphicsDevice are ordered. The ImGui frame that samples
            // result is submitted after this command list, so no CPU-side fence/readback is needed.
            gd.SubmitCommands(cl);
            // SubmitCommands is asynchronous. Defer only the transient framebuffer; the output
            // texture remains owned by the World card and the command list is reused next room.
            gd.DisposeWhenIdle(framebuffer);framebuffer=null;
            return result;
        }
        catch
        {
            try{result?.Dispose();}catch{}
            throw;
        }
        finally
        {
            try{framebuffer?.Dispose();}catch{}
        }
    }

    public T UseTextureBitmap<T>(Texture source,Func<Bitmap,T> consume)
    {
        if(consume==null)throw new ArgumentNullException(nameof(consume));
        if(disposed||source==null)return consume(null);
        Texture staging=null;CommandList copy=null;
        try
        {
            staging=factory.CreateTexture(TextureDescription.Texture2D(source.Width,source.Height,1,1,
                VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Staging));
            copy=factory.CreateCommandList();copy.Begin();copy.CopyTexture(source,staging);copy.End();
            using(Fence fence=factory.CreateFence(false))
            {
                gd.SubmitCommands(copy,fence);gd.WaitForFence(fence);
            }
            MappedResource mr=gd.Map(staging,MapMode.Read);
            try
            {
                int w=checked((int)source.Width),h=checked((int)source.Height),stride=checked((int)mr.RowPitch);
                if(stride<checked(w*4))throw new InvalidOperationException("texture staging row pitch is smaller than BGRA width");
                using Bitmap view=new Bitmap(w,h,stride,DrawingPixelFormat.Format32bppArgb,mr.Data);
                return consume(view);
            }
            finally{gd.Unmap(staging);}
        }
        finally
        {
            try{copy?.Dispose();}catch{}
            try{staging?.Dispose();}catch{}
        }
    }

    public bool TryGetCameraSize(int cameraIndex,out int w,out int h){CameraTarget t;if(cameras.TryGetValue(cameraIndex,out t)){w=t.W;h=t.H;return t.Binding!=IntPtr.Zero;}w=h=0;return false;}

    public bool TryGetWaterDripPalette(MainForm core,int cameraIndex,RuntimeAtmosphereLayer atmosphere,out Vector4 blackColor,out float darkness)
    {
        blackColor=new Vector4(0f,0f,0f,1f);darkness=1f;
        try
        {
            // UpdateAndRender runs before the ImGui ceiling-drip overlay in the same frame. Reuse
            // that exact CPU palette mirror instead of decoding/rebuilding the RoomPalette a second
            // time for every UI frame. This also includes same-frame lightning palette changes.
            if(cameras.TryGetValue(cameraIndex,out CameraTarget target)&&target?.PaletteBytes!=null&&target.PaletteBytes.Length>=32*8*4)
            {
                Vector4 black=PalettePixelFromBytes(target.PaletteBytes,2,7);
                Vector4 dark=PalettePixelFromBytes(target.PaletteBytes,30,7);
                blackColor=black;darkness=1f-dark.X;return true;
            }
            if(core?.Document==null)return false;
            MainForm.PreviewRuntimeSettingsBridge s=IntegratedDevToolsRuntime.Apply(core.ImGuiGetPreviewRuntimeSettings(cameraIndex),cameraIndex);
            byte[] pal=BuildPaletteBytes(core,s,atmosphere);
            Color blackFallback=PalettePixel(pal,2,7);
            Color darkFallback=PalettePixel(pal,30,7);
            blackColor=new Vector4(blackFallback.R/255f,blackFallback.G/255f,blackFallback.B/255f,blackFallback.A/255f);
            darkness=1f-darkFallback.R/255f;
            return true;
        }
        catch{return false;}
    }
    private static Color PalettePixel(byte[] p,int x,int y)
    {
        int o=(Math.Clamp(y,0,7)*32+Math.Clamp(x,0,31))*4;
        if(p==null||o+3>=p.Length)return Color.Black;
        return Color.FromArgb(p[o+3],p[o+2],p[o+1],p[o]);
    }


    private void EnsureDeathRain(MainForm core,CameraTarget target)
    {
        // BulletRain is its own Futile shader/GrabPass and must not depend on DeathRain being
        // available. RoomRain can legitimately have bulletRainDensity > 0 while intensity == 0.
        if(bulletRain==null)
        {
            try{bulletRain=new RainWorldBulletRainRenderer(gd,target.RainFramebuffer.OutputDescription);}
            catch(Exception ex){deathRainInitError += " BulletRain init: "+ex.Message;}
        }
        if(deathRain!=null)return;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        // Do not hammer shader creation every ImGui frame. A failed constructor used to
        // retry thousands of times/second, hiding the actual exception and never letting
        // the runtime reach MASK/DRAW. Retry only when the Rain World root changes.
        if(deathRainInitAttempted && string.Equals(root,deathRainInitRoot,StringComparison.OrdinalIgnoreCase))return;
        deathRainInitAttempted=true;
        deathRainInitRoot=root;
        deathRain=RainWorldDeathRainRenderer.TryCreate(gd,target.RainFramebuffer.OutputDescription,root,out string rainError);
        if(!string.IsNullOrEmpty(rainError))deathRainInitError=rainError+(string.IsNullOrEmpty(deathRainInitError)?string.Empty:" "+deathRainInitError);
    }
    private CameraTarget GetOrCreateTarget(int index){CameraTarget t;if(!cameras.TryGetValue(index,out t)){t=new CameraTarget();cameras[index]=t;}return t;}

    private void DisposeCameraTarget(CameraTarget target)
    {
        if(target==null)return;
        // ImGuiRenderer owns ResourceSets/TextureViews behind these bindings. Disposing only the
        // Veldrid textures leaves those binding objects resident, which became a native-memory leak
        // whenever World Editor zoom changed the physical framebuffer size. Remove bindings first.
        try{if(target.OutputTex!=null&&target.Binding!=IntPtr.Zero)imgui.RemoveImGuiBinding(target.OutputTex);}catch{}
        try{if(target.RainTex!=null&&target.RainBinding!=IntPtr.Zero)imgui.RemoveImGuiBinding(target.RainTex);}catch{}
        try{placedObjectRenderer?.ReleaseExternalCompositeView(target.OutputView);}catch{}
        try{target.Dispose();}catch{}
    }

    public void ReleaseStaticCaptureTargets()
    {
        if(disposed)return;
        // CreateWorldLayoutComposite submits GPU work asynchronously. This method is called only
        // after a World Editor exact batch is complete, so pay one fence here and release all hidden
        // per-camera scratch targets instead of keeping the last many-camera room resident forever.
        try{gd.WaitForIdle();}catch{}
        for(int i=0;i<worldStaticCaptureFencePending.Length;i++)
        {
            if(!worldStaticCaptureFencePending[i])continue;
            try{if(worldStaticCaptureFences[i]!=null)gd.ResetFence(worldStaticCaptureFences[i]);}catch{}
            worldStaticCaptureFencePending[i]=false;
        }
        // Camera bindings and room-demanded atlas/runtime object state live inside the placed-object
        // renderer, not CameraTarget. They must be retired while the device is idle too; otherwise
        // every newly visible World room leaves the previous room's resource sets/object states alive.
        try{placedObjectRenderer?.ReleaseStaticCaptureWorkingSet();}catch{}
        foreach(CameraTarget target in cameras.Values)DisposeCameraTarget(target);
        cameras.Clear();
        runtimeSettingsCache.Clear();
        runtimeSettingsDocument=string.Empty;
        runtimeDocumentRef=null;
        runtimeDocumentGeneration++;
        runtimeSettingsStateRevision=int.MinValue;
    }

    private void PruneTargets(int count){List<int> dead=null;foreach(var kv in cameras)if(kv.Key>=count){dead??=new List<int>();dead.Add(kv.Key);}if(dead!=null)foreach(int k in dead){DisposeCameraTarget(cameras[k]);cameras.Remove(k);}}

    // RoomCamera.MoveCamera2 source: the optional background is a distinct
    // <room>_<camera>_bkg.png loaded into PersistentData.BackgroundTexture. Prefer the live
    // Drizzle Data/Levels copy, then the room/source directory, then the installed RW levels.
    private static Bitmap TryLoadPreviewBackground(MainForm core,LevelDocument doc,int cam)
    {
        if(core==null||doc==null)return null;
        string stem=Path.GetFileNameWithoutExtension(doc.FilePath??string.Empty);
        if(string.IsNullOrWhiteSpace(stem))return null;
        string file=stem+"_"+(cam+1).ToString(System.Globalization.CultureInfo.InvariantCulture)+"_bkg.png";
        var candidates=new List<string>();
        string drizzle=core.ImGuiGetDrizzleDataRoot();
        if(!string.IsNullOrEmpty(drizzle)){candidates.Add(Path.Combine(drizzle,"Levels",file));candidates.Add(Path.Combine(drizzle,"levels",file));}
        string docDir=Path.GetDirectoryName(doc.FilePath??string.Empty)??string.Empty;
        if(!string.IsNullOrEmpty(docDir))candidates.Add(Path.Combine(docDir,file));
        string rw=core.ImGuiGetRainWorldRoot();
        if(!string.IsNullOrEmpty(rw))candidates.Add(Path.Combine(rw,"RainWorld_Data","StreamingAssets","levels",file));
        foreach(string c in candidates)
        {
            try
            {
                if(!File.Exists(c))continue;
                var src=new Bitmap(c);
                if(src.PixelFormat==DrawingPixelFormat.Format32bppArgb)return src;
                try{return src.Clone(new System.Drawing.Rectangle(0,0,src.Width,src.Height),DrawingPixelFormat.Format32bppArgb);}
                finally{src.Dispose();}
            }
            catch{}
        }
        return null;
    }

    // Background.shader::BackgroundClipVanilla: discard background when ALL LevelTex RGB
    // channels are non-white. CreatureMask only needs the pre-Level framebuffer's zero/non-zero
    // occupancy, but preserving the actual background pixels also makes LevelColor's GrabPass exact.
    private static Bitmap BuildBackgroundPreLevelMask(Bitmap background,Bitmap encodedLevel)
    {
        if(background==null||encodedLevel==null||background.Width!=encodedLevel.Width||background.Height!=encodedLevel.Height)return null;
        int w=background.Width,h=background.Height;
        var dst=new Bitmap(w,h,DrawingPixelFormat.Format32bppArgb);
        System.Drawing.Rectangle r=new System.Drawing.Rectangle(0,0,w,h);
        var bd=background.LockBits(r,ImageLockMode.ReadOnly,DrawingPixelFormat.Format32bppArgb);
        var ld=encodedLevel.LockBits(r,ImageLockMode.ReadOnly,DrawingPixelFormat.Format32bppArgb);
        var dd=dst.LockBits(r,ImageLockMode.WriteOnly,DrawingPixelFormat.Format32bppArgb);
        try
        {
            int bs=Math.Abs(bd.Stride),ls=Math.Abs(ld.Stride),ds=Math.Abs(dd.Stride);
            unsafe
            {
                for(int y=0;y<h;y++)
                {
                    int by=bd.Stride>=0?y:(h-1-y),ly=ld.Stride>=0?y:(h-1-y),dy=dd.Stride>=0?y:(h-1-y);
                    byte* bp=(byte*)bd.Scan0+checked(by*bs);
                    byte* lp=(byte*)ld.Scan0+checked(ly*ls);
                    byte* dp=(byte*)dd.Scan0+checked(dy*ds);
                    for(int x=0;x<w;x++)
                    {
                        int o=x*4;
                        // BGRA memory. Shader condition is `if (all(levelCol.rgb != 1)) discard;`.
                        if(lp[o]!=255 && lp[o+1]!=255 && lp[o+2]!=255)continue;
                        dp[o]=bp[o];dp[o+1]=bp[o+1];dp[o+2]=bp[o+2];dp[o+3]=bp[o+3];
                    }
                }
            }
        }
        finally{background.UnlockBits(bd);encodedLevel.UnlockBits(ld);dst.UnlockBits(dd);}
        return dst;
    }

    private void EnsureCameraTextures(CameraTarget t,int w,int h,float physicalScale=1f)
    {
        int logicalW=Math.Max(1,w),logicalH=Math.Max(1,h);
        int renderW=Math.Max(1,(int)MathF.Ceiling(logicalW*Math.Clamp(physicalScale,0.05f,1f)));
        int renderH=Math.Max(1,(int)MathF.Ceiling(logicalH*Math.Clamp(physicalScale,0.05f,1f)));
        if(t.MainTex!=null&&t.W==logicalW&&t.H==logicalH&&t.RenderW==renderW&&t.RenderH==renderH)return;
        DisposeCameraTarget(t);t.W=logicalW;t.H=logicalH;t.RenderW=renderW;t.RenderH=renderH;
        // Encoded LevelTexture and RoomCamera BackgroundTexture stay at their authored logical size.
        // All expensive intermediate/output targets are physical-card resolution. Runtime projection
        // still receives logical W/H, so DevTools semantics and camera positions remain unchanged.
        t.MainTex=factory.CreateTexture(TextureDescription.Texture2D((uint)t.W,(uint)t.H,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
        // BackgroundTexture is optional in Rain World. Do not allocate another authored-size BGRA
        // surface for every camera unless <room>_<camera>_bkg.png actually exists. Effects bind the
        // renderer's 1x1 transparent grabTexture when HasBackground=false.
        t.BackgroundTex=null;
        // Watcher DynamicLevel/TerrainGrass surfaces are uncommon. Allocate their 3 physical
        // render targets only when the current room actually contains a DynamicLevelElement.
        t.DynamicLevelTex=null;t.TerrainGrassDepthTex=null;t.TerrainGrassDepthView=null;t.TerrainGrassDepthFramebuffer=null;
        t.TerrainGrassBaseTex=null;t.TerrainGrassBaseView=null;
        t.SlopedTerrainMaskTex=factory.CreateTexture(TextureDescription.Texture2D((uint)t.RenderW,(uint)t.RenderH,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
        t.SlopedTerrainMaskView=factory.CreateTextureView(t.SlopedTerrainMaskTex);
        t.SlopedTerrainMaskFramebuffer=factory.CreateFramebuffer(new FramebufferDescription(null,t.SlopedTerrainMaskTex));
        t.OutputTex=factory.CreateTexture(TextureDescription.Texture2D((uint)t.RenderW,(uint)t.RenderH,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
        t.OutputView=factory.CreateTextureView(t.OutputTex);
        // The FP16 RAW LevelColor target is only needed by active source-stage colour adjustments
        // (Darkness/Contrast/etc.). Most static World cards use direct serialized LevelColor and
        // should not reserve an 8-byte-per-pixel scratch surface per camera.
        t.LevelColorRawTex=null;
        t.PreLevelTex=factory.CreateTexture(TextureDescription.Texture2D((uint)t.RenderW,(uint)t.RenderH,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
        t.RainTex=factory.CreateTexture(TextureDescription.Texture2D((uint)t.RenderW,(uint)t.RenderH,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
        t.DynamicLevelFramebuffer=null;
        t.LevelColorRawFramebuffer=null;
        t.PreLevelFramebuffer=factory.CreateFramebuffer(new FramebufferDescription(null,t.PreLevelTex));
        t.Framebuffer=factory.CreateFramebuffer(new FramebufferDescription(null,t.OutputTex));
        t.RainFramebuffer=factory.CreateFramebuffer(new FramebufferDescription(null,t.RainTex));
        t.Binding=imgui.GetOrCreateImGuiBinding(factory,t.OutputTex);
        t.RainBinding=imgui.GetOrCreateImGuiBinding(factory,t.RainTex);
        t.Revision=int.MinValue;t.SourceCameraIndex=-1;t.PaletteSignature=string.Empty;
    }

    private void EnsureDynamicLevelTargets(CameraTarget t)
    {
        if(t==null||t.DynamicLevelTex!=null)return;
        t.DynamicLevelTex=factory.CreateTexture(TextureDescription.Texture2D((uint)Math.Max(1,t.RenderW),(uint)Math.Max(1,t.RenderH),1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
        t.DynamicLevelFramebuffer=factory.CreateFramebuffer(new FramebufferDescription(null,t.DynamicLevelTex));
        t.TerrainGrassDepthTex=factory.CreateTexture(TextureDescription.Texture2D((uint)Math.Max(1,t.RenderW),(uint)Math.Max(1,t.RenderH),1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
        t.TerrainGrassDepthView=factory.CreateTextureView(t.TerrainGrassDepthTex);
        t.TerrainGrassDepthFramebuffer=factory.CreateFramebuffer(new FramebufferDescription(null,t.TerrainGrassDepthTex));
        t.TerrainGrassBaseTex=factory.CreateTexture(TextureDescription.Texture2D((uint)Math.Max(1,t.RenderW),(uint)Math.Max(1,t.RenderH),1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
        t.TerrainGrassBaseView=factory.CreateTextureView(t.TerrainGrassBaseTex);
    }

    private void EnsureBackgroundTexture(CameraTarget t)
    {
        if(t==null||t.BackgroundTex!=null)return;
        t.BackgroundTex=factory.CreateTexture(TextureDescription.Texture2D((uint)Math.Max(1,t.W),(uint)Math.Max(1,t.H),1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
    }

    private void EnsureLevelColorRawTarget(CameraTarget t)
    {
        if(t==null||t.LevelColorRawTex!=null)return;
        t.LevelColorRawTex=factory.CreateTexture(TextureDescription.Texture2D((uint)Math.Max(1,t.RenderW),(uint)Math.Max(1,t.RenderH),1,1,VeldridPixelFormat.R16_G16_B16_A16_Float,TextureUsage.RenderTarget|TextureUsage.Sampled));
        t.LevelColorRawFramebuffer=factory.CreateFramebuffer(new FramebufferDescription(null,t.LevelColorRawTex));
    }

    private void EnsureResourceSet(CameraTarget t,bool needsDynamicLevel)
    {
        if(t.ResourceSet!=null&&(!needsDynamicLevel||t.DynamicLevelResourceSet!=null))return;
        if(t.PaletteTex==null||noiseView==null)return;
        if(t.MainView==null)t.MainView=factory.CreateTextureView(t.MainTex);
        TextureView mainView=t.MainView;
        if(needsDynamicLevel)
        {
            EnsureDynamicLevelTargets(t);
            if(t.DynamicLevelView==null)t.DynamicLevelView=factory.CreateTextureView(t.DynamicLevelTex);
        }
        // LevelColor uses a dedicated palette. Rain World applies `_darkness` inside
        // LevelColor.shader immediately before return; the serialized DXBC bundled with this
        // standalone preview predates that uniform. Multiplying only this private palette by
        // (1-Darkness) keeps the effect inside the authoritative LevelColor path while the normal
        // PaletteTex below remains unchanged for LightSource/objects/water.
        if(t.ResourcePaletteView==null)t.ResourcePaletteView=factory.CreateTextureView(t.LevelPaletteTex??t.PaletteTex);
        if(t.PreLevelView==null)t.PreLevelView=factory.CreateTextureView(t.PreLevelTex);
        if(t.ResourceSet==null)
            t.ResourceSet=factory.CreateResourceSet(new ResourceSetDescription(resourceLayout,
                globalsBuffer,unityPerDrawBuffer,mainView,noiseView,t.ResourcePaletteView,t.PreLevelView,
                gd.PointSampler,gd.PointSampler,gd.PointSampler,gd.LinearSampler));
        if(needsDynamicLevel&&t.DynamicLevelResourceSet==null)
            t.DynamicLevelResourceSet=factory.CreateResourceSet(new ResourceSetDescription(resourceLayout,
                globalsBuffer,unityPerDrawBuffer,t.DynamicLevelView,noiseView,t.ResourcePaletteView,t.PreLevelView,
                gd.PointSampler,gd.PointSampler,gd.PointSampler,gd.LinearSampler));
    }

    private void EnsurePalette(MainForm core,CameraTarget t,MainForm.PreviewRuntimeSettingsBridge s,RuntimeAtmosphereLayer atmosphere)
    {
        // ApplyEffectColorsToAllPaletteTextures is re-run by vanilla when the ModifyEffectColor
        // DevTools sliders change. The old preview cache key only included EffectColorA/B indices,
        // so dragging ModifyEffectColorA/B could leave an already-uploaded palette unchanged.
        string EffectModSig(string type)
        {
            var e=IntegratedDevToolsRuntime.GetEffect(type);if(e==null)return "none";
            float x=e.ExtraAmounts!=null&&e.ExtraAmounts.Length>0?e.ExtraAmounts[0]:.5f;
            float y=e.ExtraAmounts!=null&&e.ExtraAmounts.Length>1?e.ExtraAmounts[1]:.5f;
            return e.Amount.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+x.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+y.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
        }
        float sentientRotInfectionAmount=atmosphere?.ShowEffects==true?Math.Clamp(IntegratedDevToolsRuntime.Amount("Sentient Rot Infection"),0f,1f):0f;
        // RoomCamera.fadeCoord.y is RoomCamera.DarkPalette. The current RegionKit MoreFadePalettes
        // implementation uses that exact value when it folds each MorePalette into paletteTexture.
        // Include the resolved value (not raw CyclePhase) in the cache key so normal portions of the
        // cycle stay static, while the late-rain dark-palette transition still updates correctly.
        float roomDarkPalette=ComputeRoomCameraDarkPalette(s,atmosphere);
        string timePaletteSig=atmosphere?.NightExtensionActive==true
            ? atmosphere.PreviewDayNightCounter.ToString("R",System.Globalization.CultureInfo.InvariantCulture)
            : "static";
        string moreFadeSig="none";
        if(s.MoreFadePalettes!=null&&s.MoreFadeAmounts!=null&&s.MoreFadePalettes.Length>0)
        {
            int mc=Math.Min(s.MoreFadePalettes.Length,s.MoreFadeAmounts.Length);var msb=new System.Text.StringBuilder();
            for(int mi=0;mi<mc;mi++)msb.Append(s.MoreFadePalettes[mi]).Append('@').Append(s.MoreFadeAmounts[mi].ToString("R",System.Globalization.CultureInfo.InvariantCulture)).Append(';');
            moreFadeSig=msb.ToString();
        }
        string sig=s.Palette+":"+s.FadePalette+":"+s.FadeAmount.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+":RK"+moreFadeSig+":"+s.EffectColorA+":"+s.EffectColorB+":MCA"+EffectModSig("ModifyEffectColorA")+":MCB"+EffectModSig("ModifyEffectColorB")+":DN"+s.DayNight.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+":DP"+s.DuskPalette+":NP"+s.NightPalette+":T"+timePaletteSig+":RDP"+roomDarkPalette.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+":DARK"+Math.Clamp(s.Darkness,0f,1f).ToString("R",System.Globalization.CultureInfo.InvariantCulture)+":SRI"+sentientRotInfectionAmount.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
        if(t.PaletteTex!=null&&t.LevelPaletteTex!=null&&sig==t.PaletteSignature)return;
        byte[] pixels=BuildPaletteBytes(core,s,atmosphere);

        // Palette contents can animate every frame (CyclePhase, lightning, day/night), but the
        // texture objects and ResourceSets do not. Recreating them invalidated/rebuilt Veldrid/D3D
        // resources for only 32x8 pixels. Allocate once; UpdateAndRender uploads the authoritative
        // live bytes below in this same frame, after lightning/darkness have been applied.
        if(t.PaletteTex==null)
            t.PaletteTex=factory.CreateTexture(TextureDescription.Texture2D(32,8,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
        if(t.LevelPaletteTex==null)
            t.LevelPaletteTex=factory.CreateTexture(TextureDescription.Texture2D(32,8,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
        if(s.Darkness>0f)
            LightingDebugLog.ThrottleInterpolated("darkness-palette-source",.75,"DARKNESS-PALETTE",$"amount={s.Darkness:0.###} multiplier={1f-Math.Clamp(s.Darkness,0f,1f):0.###} levelPalette=private normalPalette=unchanged source=RoomCamera.cs:896/LevelColor.shader:459");
        // LightSource.ApplyPalette reads palette.texture.GetPixel(30,5-effectColor*2) on the CPU.
        // Resolve those two exact pixels here from the same bytes that were uploaded to _PalTex,
        // instead of making the standalone LightSource re-sample them through a second GPU path.
        t.LightEffectColor1=PalettePixelFromBytes(pixels,30,5);
        t.LightEffectColor2=PalettePixelFromBytes(pixels,30,3);
        if(t.BasePaletteBytes==null||t.BasePaletteBytes.Length!=pixels.Length)t.BasePaletteBytes=new byte[pixels.Length];
        if(t.PaletteBytes==null||t.PaletteBytes.Length!=pixels.Length)t.PaletteBytes=new byte[pixels.Length];
        System.Buffer.BlockCopy(pixels,0,t.BasePaletteBytes,0,pixels.Length);
        System.Buffer.BlockCopy(pixels,0,t.PaletteBytes,0,pixels.Length);
        t.PaletteSignature=sig;
    }

    // Technical bridge for Rain World 1.11.8 source parity. The shipped standalone
    // LevelColor.PS.dxbc predates `_darkness`, but the source shader's first final-colour
    // operation is exactly `setColor.rgb *= _darkness` (LevelColor.shader:459), with
    // RoomCamera.cs:896 publishing `_darkness = 1 - effect_darkness`. Since the base
    // LevelColor path derives its colour from _PalTex, feed it a private palette multiplied
    // by that same scalar. Alpha is preserved byte-for-byte. The public PaletteTex is NOT
    // modified, so realized lights/objects still consume the vanilla room palette.
    private static void SetPalettePixelBytes(byte[] p,int x,int y,Vector4 c)
    {
        if(p==null||p.Length<32*8*4)return;
        x=Math.Clamp(x,0,31);y=Math.Clamp(y,0,7);int o=(y*32+x)*4;
        p[o]=(byte)Math.Clamp((int)MathF.Round(Math.Clamp(c.Z,0f,1f)*255f),0,255);
        p[o+1]=(byte)Math.Clamp((int)MathF.Round(Math.Clamp(c.Y,0f,1f)*255f),0,255);
        p[o+2]=(byte)Math.Clamp((int)MathF.Round(Math.Clamp(c.X,0f,1f)*255f),0,255);
        p[o+3]=(byte)Math.Clamp((int)MathF.Round(Math.Clamp(c.W,0f,1f)*255f),0,255);
    }

    private static byte[] ApplyLevelColorDarknessToPalette(byte[] src,float effectAmount,byte[] reuse=null)
    {
        if(src==null)return null;
        byte[] dst=reuse!=null&&reuse.Length==src.Length?reuse:new byte[src.Length];
        System.Buffer.BlockCopy(src,0,dst,0,src.Length);
        float mul=1f-Math.Clamp(effectAmount,0f,1f);
        if(mul>=.999999f)return dst;
        for(int i=0;i+3<dst.Length;i+=4)
        {
            dst[i]=(byte)Math.Clamp((int)MathF.Round(dst[i]*mul),0,255);       // B
            dst[i+1]=(byte)Math.Clamp((int)MathF.Round(dst[i+1]*mul),0,255); // G
            dst[i+2]=(byte)Math.Clamp((int)MathF.Round(dst[i+2]*mul),0,255); // R
            // A unchanged: source shader multiplies RGB only.
        }
        return dst;
    }


    private static Vector4 PalettePixelFromBytes(byte[] p,int x,int y)
    {
        x=Math.Clamp(x,0,31);y=Math.Clamp(y,0,7);int o=(y*32+x)*4;
        // BuildPaletteBytes is BGRA because the GPU texture is B8_G8_R8_A8_UNorm.
        return new Vector4(p[o+2]/255f,p[o+1]/255f,p[o]/255f,p[o+3]/255f);
    }

    private static float ComputeRoomCameraDarkPalette(MainForm.PreviewRuntimeSettingsBridge s,RuntimeAtmosphereLayer atmosphere)
    {
        if(s==null||atmosphere==null)return 0f;
        string danger=s.DangerType??string.Empty;
        if(danger.Length==0||danger.Equals("None",StringComparison.OrdinalIgnoreCase))
        {
            // Vanilla has a BrokenZeroG branch here that depends on BrokenAntiGravity.CurrentLightsOn.
            // The standalone preview does not expose that camera state to the palette renderer yet,
            // so keep the neutral value rather than inventing a different cycle.
            return 0f;
        }

        // RainCycle.RainDarkPalette in story mode (Rain World 1.11.8):
        // RainApproaching = InverseLerp(0,2400,TimeUntilRain)
        // LightChangeBecauseOfRain = InverseLerp(.4,1,RainApproaching)
        // RainDarkPalette = InverseLerp(1,0,LightChangeBecauseOfRain)
        // RoomCamera.DarkPalette = RainDarkPalette * RoomSettings.RainIntensity.
        float timeUntilRain=(1f-atmosphere.CycleElapsed01)*atmosphere.PreviewCycleLengthTicks;
        float rainApproaching=InverseLerp(0f,2400f,timeUntilRain);
        float lightChange=InverseLerp(.4f,1f,rainApproaching);
        float rainDarkPalette=InverseLerp(1f,0f,lightChange);
        return Math.Clamp(rainDarkPalette*Math.Clamp(s.RainIntensity,0f,1f),0f,1f);
    }

    private byte[] BuildPaletteBytes(MainForm core,MainForm.PreviewRuntimeSettingsBridge s,RuntimeAtmosphereLayer atmosphere)
    {
        string dir=core.ImGuiGetPaletteDirectory();
        int paletteA=s.Palette;
        int paletteB=s.FadePalette>=0?s.FadePalette:s.Palette;
        float paletteBlend=s.FadePalette>=0?s.FadeAmount:0f;
        ResolveDayNightPalette(s,atmosphere,ref paletteA,ref paletteB,ref paletteBlend);
        string pa=ResolveRainWorldAsset(core,Path.Combine("palettes","palette"+paletteA+".png"));
        if(string.IsNullOrEmpty(pa))pa=Path.Combine(dir??string.Empty,"palette"+paletteA+".png");
        if(!File.Exists(pa))
        {
            string fallback=ResolveRainWorldAsset(core,Path.Combine("palettes","palette-1.png"));
            pa=!string.IsNullOrEmpty(fallback)?fallback:Path.Combine(dir??string.Empty,"palette-1.png");
        }
        if(!File.Exists(pa))throw new FileNotFoundException("Rain World palette not found",pa);
        string pb=ResolveRainWorldAsset(core,Path.Combine("palettes","palette"+paletteB+".png"));
        if(string.IsNullOrEmpty(pb))pb=Path.Combine(dir??string.Empty,"palette"+paletteB+".png");
        Bitmap a=GetCachedPaletteBitmap(pa);
        Bitmap b=File.Exists(pb)?GetCachedPaletteBitmap(pb):null;
        Bitmap effect=LoadEffectColors(core,dir);
        // RoomCamera.UpdateRotMode: Sentient Rot forces EffectColorB to slot 21 while the
        // effect is active, and ModifyEffectColorB is deliberately bypassed for that swatch.
        // This is camera palette state, not a drawable effect.
        float sentientRotAmount=IntegratedDevToolsRuntime.GetEffect("Sentient Rot Infection") is { } rotFx?Math.Clamp(rotFx.Amount,0f,1f):0f;
        bool sentientRot=sentientRotAmount>0f;
        // RoomCamera.UpdateRotMode only sets usingSentientRotEffectColor when it actually has to
        // replace an authored EffectColorB with slot 21. If the room was already authored as 21,
        // ModifyEffectColorB is NOT bypassed. Keep that subtle source distinction here.
        bool sentientRotForcedColor=sentientRot&&s.EffectColorB!=21;
        int effectColorB=sentientRot?21:s.EffectColorB;
        Color[,] aa=ReadAndPatchPalette(GetCachedPaletteColors(pa,a),effect,s.EffectColorA,effectColorB,sentientRotForcedColor);
        Color[,] bb=b!=null?ReadAndPatchPalette(GetCachedPaletteColors(pb,b),effect,s.EffectColorA,effectColorB,sentientRotForcedColor):null;
        if(sentientRot)
        {
            string ecPath=ResolveRainWorldAsset(core,Path.Combine("palettes","effectColors.png"));
            Color probe=effect!=null&&effect.Width>=44?UnityPixel(effect,42,0):Color.Empty;
            RuntimeObjectLog.WriteOnceInterpolated("EFFECT-ASSET","Sentient Rot Infection","RoomEffect","AssetManager.ResolveFilePath",
                $"0.3.322 resolved Watcher palette assets before vanilla: effectColors='{ecPath}', size={(effect==null?"missing":effect.Width+"x"+effect.Height)}, slot21RGB={(probe==Color.Empty?"unavailable":probe.R+","+probe.G+","+probe.B)}, basePalette='{pa}'.");
        }
        float roomDarkPalette=ComputeRoomCameraDarkPalette(s,atmosphere);
        byte[] data=new byte[32*8*4];
        for(int y=0;y<8;y++)for(int x=0;x<32;x++)
        {
            // RoomCamera.ApplyFade() resolves each source palette vertically with fadeCoord.y
            // (DarkPalette) before applying the normal A/B fade. Current RegionKit uses the same
            // vertical resolution for every MorePalette, so keep one authoritative camera value.
            Color ca=Lerp(aa[x,y+8],aa[x,y],roomDarkPalette);
            Color c=ca;
            if(bb!=null)
            {
                Color cb=Lerp(bb[x,y+8],bb[x,y],roomDarkPalette);
                c=Lerp(ca,cb,paletteBlend);
            }
            int o=(y*32+x)*4;data[o]=c.B;data[o+1]=c.G;data[o+2]=c.R;data[o+3]=c.A;
        }
        // Current RegionKit MoreFadePalettes injects each MorePalette sequentially into
        // RoomCamera.ApplyFade. Each extra palette first resolves its y=8..15/y=0..7 pair with
        // fadeCoord.y, then blends onto the result using this camera's stored MorePalette amount.
        // Effect colors are patched on every extra palette just like RegionKit's camera hook.
        if(RexModSupport.RegionKitEnabled&&s.MoreFadePalettes!=null&&s.MoreFadeAmounts!=null)
        {
            int moreCount=Math.Min(s.MoreFadePalettes.Length,s.MoreFadeAmounts.Length);
            for(int mi=0;mi<moreCount;mi++)
            {
                int morePalette=s.MoreFadePalettes[mi];float moreAmount=Math.Clamp(s.MoreFadeAmounts[mi],0f,1f);
                if(morePalette<0||moreAmount<=0f)continue;
                string mp=ResolveRainWorldAsset(core,Path.Combine("palettes","palette"+morePalette+".png"));
                if(string.IsNullOrEmpty(mp))mp=Path.Combine(dir??string.Empty,"palette"+morePalette+".png");
                if(!File.Exists(mp))continue;
                Bitmap mb=GetCachedPaletteBitmap(mp);
                Color[,] mm=ReadAndPatchPalette(GetCachedPaletteColors(mp,mb),effect,s.EffectColorA,effectColorB,sentientRotForcedColor);
                for(int y=0;y<8;y++)for(int x=0;x<32;x++)
                {
                    int o=(y*32+x)*4;
                    Color cur=Color.FromArgb(data[o+3],data[o+2],data[o+1],data[o]);
                    Color moreColor=Lerp(mm[x,y+8],mm[x,y],roomDarkPalette);
                    Color c=Lerp(cur,moreColor,moreAmount);
                    data[o]=c.B;data[o+1]=c.G;data[o+2]=c.R;data[o+3]=c.A;
                }
            }
        }
        // RoomCamera.UpdateRotMode + ApplyFade: Sentient Rot Infection is camera palette state.
        // It forces EffectColorB=21, then blends the palette toward rotPalette (default 466):
        // grayscale baseFade=pow(rotMode,1.25), texture fade=rotMode*.9, with skipEffect=true.
        if(sentientRotAmount>0f)
        {
            string rp=ResolveRainWorldAsset(core,Path.Combine("palettes","palette466.png"));
            if(string.IsNullOrEmpty(rp))rp=Path.Combine(dir??string.Empty,"palette466.png");
            if(!File.Exists(rp))
            {
                string fallback=ResolveRainWorldAsset(core,Path.Combine("palettes","palette-1.png"));
                rp=!string.IsNullOrEmpty(fallback)?fallback:Path.Combine(dir??string.Empty,"palette-1.png"); // RoomCamera.LoadPalette fallback
            }
            if(File.Exists(rp))
            {
                Bitmap rotBmp=GetCachedPaletteBitmap(rp);
                Color[,] rotPixels=GetCachedPaletteColors(rp,rotBmp);
                float baseFade=MathF.Pow(sentientRotAmount,1.25f),texFade=sentientRotAmount*.9f;
                for(int y=0;y<8;y++)for(int x=0;x<32;x++)
                {
                    // ApplyFadeTexToPalleteTexture(skipEffect:true): preserve effect swatches x>=30,y 2..5.
                    if(x>=30&&y>=2&&y<=5)continue;
                    int o=(y*32+x)*4;float br=data[o]/255f,bg=data[o+1]/255f,rr=data[o+2]/255f,aa0=data[o+3]/255f;
                    float gray=(rr+bg+br)/3f;rr=Lerp(rr,gray,baseFade);bg=Lerp(bg,gray,baseFade);br=Lerp(br,gray,baseFade);aa0=Lerp(aa0,1f,baseFade);
                    Color rc=rotPixels[x,y+8];rr=Lerp(rr,rc.R/255f,texFade);bg=Lerp(bg,rc.G/255f,texFade);br=Lerp(br,rc.B/255f,texFade);aa0=Lerp(aa0,rc.A/255f,texFade);
                    data[o]=(byte)Math.Clamp((int)MathF.Round(br*255f),0,255);data[o+1]=(byte)Math.Clamp((int)MathF.Round(bg*255f),0,255);data[o+2]=(byte)Math.Clamp((int)MathF.Round(rr*255f),0,255);data[o+3]=(byte)Math.Clamp((int)MathF.Round(aa0*255f),0,255);
                }
                RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","Sentient Rot Infection","RoomEffect","RoomCamera.UpdateRotMode + ApplyFadeTexToPalleteTexture","0.3.322 camera palette source path: EffectColorB=21, default rotPalette 466, pow(amount,1.25) grayscale + amount*.9 texture fade, skipEffect swatches preserved; authored rot visuals also consume RainWorld.RippleColor in their own render paths. A Region.regionParams.rotPalette override requires live region context.");
                RuntimeObjectLog.WriteOnce("EFFECT-DEPENDENCY","Sentient Rot Infection","RoomEffect","Room.InitializeSentientRotPresenceInRoom","0.3.321 source boundary: Preview transiently exposes the source SentientRotParticles branch at infection >= .5 using the exact nested amount range plus a stable room-file seed. GooDrips, BrainMold, Rot PlateTree/LobeTree procedural placement, Flies chance, rattlers and progression-only KarmaFlowerPatch are not fabricated because their source gates/positions depend on live AI-map accessibility, abstractRoom.index/danger/subregion, EntityID allocation and Watcher progression. Authored/source-provable object conversions still run normally.");
            }
        }
        return data;
    }

    // RoomCamera.UpdateDayNightPalette() port driven by the RainMeter scrubber. The white ring is
    // the real RainCycle timer. Once it reaches zero, the editor-only blue extension exposes the
    // visible post-cycle day/night section using the source thresholds 1320, 1320*1.47 and 1320*1.92.
    private static void ResolveDayNightPalette(MainForm.PreviewRuntimeSettingsBridge s,RuntimeAtmosphereLayer atmosphere,ref int paletteA,ref int paletteB,ref float blend)
    {
        if(s==null||atmosphere==null||!atmosphere.NightExtensionActive)return;
        const float a=1320f,duskEndMul=1.47f,nightEndMul=1.92f;
        float counter=atmosphere.PreviewDayNightCounter;
        float effectStrength=s.DayNight>0f?Math.Clamp(s.DayNight,0f,1f):1f;
        int authoredB=paletteB;
        if(counter<a*duskEndMul)
        {
            paletteA=authoredB;
            paletteB=s.DuskPalette;
            blend=InverseLerp(a,a*duskEndMul,counter);
            return;
        }
        paletteA=s.DuskPalette;
        paletteB=s.NightPalette;
        if(counter<a*nightEndMul)
            blend=InverseLerp(a*duskEndMul,a*nightEndMul,counter)*(effectStrength*0.99f);
        else
            blend=effectStrength*0.99f;
    }

    // Mirrors the important standalone part of AssetManager.ResolveFilePath(): Rain World looks in
    // StreamingAssets/mergedmods before the vanilla StreamingAssets tree. Watcher owns palette466
    // and the expanded effectColors table (including EffectColorB slot 21), so reading only the base
    // palettes directory silently loses Sentient Rot colour and leaves mostly the grayscale rot fade.
    private static string ResolveRainWorldAsset(MainForm core,string relativePath)
    {
        try
        {
            string root=core?.ImGuiGetRainWorldRoot()??string.Empty;
            if(string.IsNullOrWhiteSpace(root))return string.Empty;
            string sa=Path.Combine(root,"RainWorld_Data","StreamingAssets");
            string rel=(relativePath??string.Empty).Replace('/',Path.DirectorySeparatorChar).Replace('\\',Path.DirectorySeparatorChar).ToLowerInvariant();
            string merged=Path.Combine(sa,"mergedmods",rel);
            if(File.Exists(merged))return merged;

            // AssetManager next walks active mods. The standalone editor does not own ModManager's
            // active-order table, but mergedmods normally already represents the resolved active set.
            // Fall back to a bounded mod-tree lookup so a clean Watcher install still resolves its
            // palette assets before vanilla. Prefer the known Watcher bundle when present.
            string mods=Path.Combine(sa,"mods");
            if(Directory.Exists(mods))
            {
                foreach(string id in new[]{"moreslugcatswatcher","watcher"})
                {
                    string direct=Path.Combine(mods,id,rel);
                    if(File.Exists(direct))return direct;
                    try
                    {
                        string file=Path.GetFileName(rel);
                        foreach(string hit in Directory.EnumerateFiles(Path.Combine(mods,id),file,SearchOption.AllDirectories))
                        {
                            string norm=hit.Replace('/',Path.DirectorySeparatorChar).ToLowerInvariant();
                            if(norm.EndsWith(rel,StringComparison.OrdinalIgnoreCase))return hit;
                        }
                    }catch{}
                }
                try
                {
                    string file=Path.GetFileName(rel);
                    foreach(string hit in Directory.EnumerateFiles(mods,file,SearchOption.AllDirectories))
                    {
                        string norm=hit.Replace('/',Path.DirectorySeparatorChar).ToLowerInvariant();
                        if(norm.EndsWith(rel,StringComparison.OrdinalIgnoreCase))return hit;
                    }
                }catch{}
            }
            string vanilla=Path.Combine(sa,rel);
            return File.Exists(vanilla)?vanilla:string.Empty;
        }catch{return string.Empty;}
    }

    private Bitmap GetCachedPaletteBitmap(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return null;
        if(paletteBitmapCache.TryGetValue(path,out Bitmap cached)&&cached!=null)return cached;
        // Bitmap(path) keeps the source file locked on Windows. Clone through a temporary stream/image
        // so the user can still replace Rain World assets while REX is open.
        using FileStream fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using Bitmap source=new Bitmap(fs);
        Bitmap detached=new Bitmap(source);
        paletteBitmapCache[path]=detached;
        return detached;
    }
    private Color[,] GetCachedPaletteColors(string path,Bitmap bmp=null)
    {
        if(string.IsNullOrWhiteSpace(path))return null;
        if(paletteColorCache.TryGetValue(path,out Color[,] cached)&&cached!=null)return cached;
        bmp??=GetCachedPaletteBitmap(path);if(bmp==null)return null;
        Color[,] raw=new Color[32,16];
        for(int y=0;y<16;y++)for(int x=0;x<32;x++)raw[x,y]=UnityPixel(bmp,x,y);
        paletteColorCache[path]=raw;
        return raw;
    }
    private Bitmap LoadEffectColors(MainForm core,string paletteDir)
    {
        string p=ResolveRainWorldAsset(core,Path.Combine("palettes","effectColors.png"));
        if(string.IsNullOrEmpty(p))p=Path.Combine(paletteDir??string.Empty,"effectColors.png");
        return GetCachedPaletteBitmap(p);
    }
    private static Color[,] ReadAndPatchPalette(Color[,] source,Bitmap effect,int a,int b,bool sentientRot=false)
    {
        if(source==null)return new Color[32,16];
        Color[,] p=new Color[32,16];for(int y=0;y<16;y++)for(int x=0;x<32;x++)p[x,y]=source[x,y];
        if(effect!=null&&effect.Width>=40&&effect.Height>=4)
        {
            if(a>=0)CopyEffect(p,effect,a,4,12,"ModifyEffectColorA");
            // RoomCamera.ModifyEffectColorB returns the source swatches unchanged while
            // usingSentientRotEffectColor is true. Preserve that exact exception here.
            if(b>=0)CopyEffect(p,effect,b,2,10,sentientRot?null:"ModifyEffectColorB");
        }
        return p;
    }
    private static void CopyEffect(Color[,] p,Bitmap e,int colorIndex,int lowerY,int upperY,string effectType)
    {
        int sx=Math.Clamp(colorIndex*2,0,Math.Max(0,e.Width-2));
        for(int yy=0;yy<2;yy++)for(int xx=0;xx<2;xx++)
        {
            Color lo=ModifyEffectColor(UnityPixel(e,sx+xx,yy),effectType);
            Color hi=ModifyEffectColor(UnityPixel(e,sx+xx,2+yy),effectType);
            p[30+xx,lowerY+yy]=lo;p[30+xx,upperY+yy]=hi;
        }
    }

    // Exact RoomCamera.ModifyEffectColorA/B -> ModifyColors -> RWCustom.Custom RGB2HSL/HSL2RGB
    // float math. Custom.HSL2RGB(h,s,l) returns alpha=1, so source swatches become opaque.
    private static Color ModifyEffectColor(Color c,string effectType)
    {
        if(string.IsNullOrEmpty(effectType))return c;
        var e=IntegratedDevToolsRuntime.GetEffect(effectType);if(e==null)return c;
        float h=e.Amount,
              sm=e.ExtraAmounts!=null&&e.ExtraAmounts.Length>0?e.ExtraAmounts[0]*2f:1f,
              lm=e.ExtraAmounts!=null&&e.ExtraAmounts.Length>1?e.ExtraAmounts[1]*2f:1f;
        float r=c.R/255f,g=c.G/255f,b=c.B/255f;
        float max=MathF.Max(MathF.Max(r,g),b),min=MathF.Min(MathF.Min(r,g),b),l=(max+min)/2f;
        float hh,sl;
        if(max==min)hh=sl=0f;
        else
        {
            float d=max-min;
            sl=l>.5f?d/(2f-max-min):d/(max+min);
            hh=max!=r?(max!=g?(r-g)/d+4f:(b-r)/d+2f):((g-b)/d+(g<b?6f:0f));
            hh/=6f;
        }
        hh=(float)((((double)hh+(double)h)%1.0+1.0)%1.0);
        sl=Math.Clamp(sl*sm,0f,1f);l=Math.Clamp(l*lm,0f,1f);

        float rr=l,gg=l,bb=l;
        float q=l<=.5f?l*(1f+sl):l+sl-l*sl;
        if(q>0f)
        {
            float p0=l+l-q,n=(q-p0)/q,h6=hh*6f;int sector=(int)h6;float f0=h6-sector;
            float rise=q*n*f0,up=p0+rise,down=q-rise;
            switch(sector)
            {
                case 0: rr=q;gg=up;bb=p0;break;
                case 1: rr=down;gg=q;bb=p0;break;
                case 2: rr=p0;gg=q;bb=up;break;
                case 3: rr=p0;gg=down;bb=q;break;
                case 4: rr=up;gg=p0;bb=q;break;
                case 5: rr=q;gg=p0;bb=down;break;
            }
        }
        return Color.FromArgb(255,(int)Math.Clamp(MathF.Round(rr*255f),0,255),(int)Math.Clamp(MathF.Round(gg*255f),0,255),(int)Math.Clamp(MathF.Round(bb*255f),0,255));
    }

    private static Color UnityPixel(Bitmap b,int x,int y){x=Math.Clamp(x,0,b.Width-1);y=Math.Clamp(y,0,b.Height-1);return b.GetPixel(x,b.Height-1-y);}
    private static Color Lerp(Color a,Color b,float t){t=Math.Clamp(t,0f,1f);return Color.FromArgb(Lb(a.A,b.A,t),Lb(a.R,b.R,t),Lb(a.G,b.G,t),Lb(a.B,b.B,t));}
    private static byte Lb(byte a,byte b,float t)=>(byte)Math.Clamp((int)MathF.Round(a+(b-a)*t),0,255);

    private void FillGlobals(LevelDocument doc,int cameraIndex,int w,int h,MainForm.PreviewRuntimeSettingsBridge s,RuntimeAtmosphereLayer atmosphere,float? lightningBaseLight=null)
    {
        Array.Clear(globals,0,globals.Length);
        float sourceLight=ComputeRoomCameraShaderLight(s,atmosphere,lightningBaseLight);
        float light=sourceLight;
        // Assembly truth: SunBlocker and SuperStructureProjector never mutate RoomCamera `_light`.
        // In the editor preview, however, an authored Clouds=1 state can pin the simplified preview
        // rain-cycle endpoint at _light=-1 forever. At that endpoint LevelColor:230 saturates shadow=1
        // before its Shadows GrabPass test, so a perfectly valid projector mask is mathematically dead.
        // Keep SunBlock polarity/source untouched and apply a PROJECTOR-ONLY preview light assist that
        // is independent of SunBlock presence. This restores the projector without making toggling
        // SunBlock flip the room lighting as 0.3.287 did.
        var projectorFx=IntegratedDevToolsRuntime.GetEffect("SuperStructureProjector");
        bool projectorPresent=projectorFx!=null&&projectorFx.Amount>0f;
        bool sunBlockPresent=IntegratedDevToolsRuntime.GetEffect("SunBlock")!=null;
        bool projectorPreviewAssist=projectorPresent&&light<=-0.875f;
        if(projectorPreviewAssist)light=0f;
        bool projectorMask=projectorPresent&&sunBlockPresent;
        globals[5]=atmosphere.ShaderRainTime; // byte 20 _RAIN
        globals[6]=light;                     // byte 24 _light; assist never depends on SunBlock
        if(projectorPresent)
            LightingDebugLog.ThrottleInterpolated("projector-levelcolor-link",.75,"PROJECTOR-LEVELCOLOR-LINK",$"sourceLight={sourceLight:0.###} effectiveLight={light:0.###} previewAssist={projectorPreviewAssist} SunBlockPresent={sunBlockPresent} SunBlockMutatesLight=False LevelTexGate=Lit(red>90)+depth>=5 Shadows=SunBlock+Projector LightBurnDependency=False; LightBurnGate=CreatureMask literal(depth<=5 pass; depth>5 requires PreLevelGrab==0)");
        // RoomCamera.DrawUpdate builds _spriteRect in RoomCamera.sSize space, NOT in the
        // 1400x800 LevelGraphic texture domain. With the normal 1366x768 gameplay screen,
        // vector2 is CamPos+(17,18)-.02 and levelGraphic is 1400x800, yielding approximately:
        // (-0.0128,-0.0228,1.0121,1.0189). 0.3.278 incorrectly used 1400x800 denominators
        // here, while GlyphProjection already used the correct 1366x768 domain. The two
        // shaders therefore sampled different screen positions from the same PreLevel mask.
        float screenW=Math.Max(1f,w-34f);
        float screenH=Math.Min(768f,Math.Max(1f,h-32f));
        float screenOriginX=(w-screenW)*.5f;
        float screenOriginY=18f;
        globals[8]=(-screenOriginX-.48f)/screenW;              // byte 32 _spriteRect.x
        globals[9]=(-screenOriginY+.52f)/screenH;              // _spriteRect.y
        globals[10]=(-screenOriginX-.48f+1400f)/screenW;       // _spriteRect.z
        globals[11]=(-screenOriginY+.52f+800f)/screenH;        // _spriteRect.w
        float ang=(doc.LightAngle+90f)*MathF.PI/180f;
        globals[12]=MathF.Cos(ang);           // _lightDirAndPixelSize.x
        globals[13]=MathF.Sin(ang);
        globals[14]=1f/1400f;
        globals[15]=1f/800f;
        // RoomCamera.ApplyPalette(): special blue encoding is preserved.
        globals[16]=ComputeFogAmountFromPalette(doc,cameraIndex,s);
        float camX=0f,camY=0f;
        if(doc.Cameras!=null&&cameraIndex<doc.Cameras.Count)
        {
            Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cameraIndex);
            camX=runtimeCam.X;
            camY=runtimeCam.Y;
        }
        // RoomCamera.DrawUpdate does NOT set _waterLevel=0 just because a room has no water.
        // For ordinary rooms it starts num=0, optionally replaces it with waterLevel+100 (or a
        // death-fall height), then always does InverseLerp(screenHeight,0,num-cameraY). Only gates
        // and shelters hard-set zero. Using zero for every dry room made Fog almost entirely vanish.
        float waterNum=0f;
        if(doc.HasWater)
        {
            float surface=atmosphere.Water?.OriginalWaterLevel??(doc.WaterLevel*20f+10f);
            waterNum=surface+100f;
        }
        globals[17]=InverseLerp(800f,0f,waterNum-camY); // _waterLevel, RoomCamera.cs source formula
        globals[18]=atmosphere.ShowEffects?s.Grime:0f;
        globals[19]=0f; // _SwarmRoom: requires the realized world-state flag.
        globals[20]=s.WetTerrain?1f:0f;
        globals[21]=atmosphere.CloudShaderSpeed;

        // IMPORTANT: slots 24..31 are NOT the 1.11.8 colour-effect uniforms. They are part of
        // the already-verified legacy LevelColor constant layout used by the serialized DXBC:
        // room-space camera data followed by _MainTex_ST. 0.3.272 zeroed them while trying to
        // avoid guessed Darkness slots; that collapsed LevelColor UVs/camera anchoring and could
        // turn the whole runtime preview into a flat near-black frame. Preserve the known-good
        // 0.3.271 values here. The five current RoomCamera colour adjustments never overwrite
        // these legacy slots; current colour controls are applied only to RAW serialized LevelColor output.
        globals[22]=0f;globals[23]=0f;
        globals[24]=camX;globals[25]=camY;
        globals[26]=camX/Math.Max(1f,w);globals[27]=camY/Math.Max(1f,h);
        globals[28]=1f;globals[29]=1f;globals[30]=0f;globals[31]=0f; // _MainTex_ST
    }

    private float ComputeFogAmountFromPalette(LevelDocument doc,int cameraIndex,MainForm.PreviewRuntimeSettingsBridge s)
    {
        try
        {
            string dir=doc==null?string.Empty:""; // kept local to avoid retaining game bitmaps
            // BuildPaletteBytes already follows RoomCamera palette construction; re-read the one
            // authoritative pixel (9,7). 256 pixels total, so this remains cheap and deterministic.
            string pd=FindPaletteDirectoryFallback();
            string pa=Path.Combine(pd,"palette"+s.Palette+".png");if(!File.Exists(pa))pa=Path.Combine(pd,"palette-1.png");
            Bitmap a=GetCachedPaletteBitmap(pa);
            Color[,] ac=GetCachedPaletteColors(pa,a);
            Color c=ac!=null?ac[9,15]:Color.Black; // source y=15 -> paletteTexture y=7 when DarkPalette=0
            if(s.FadePalette>=0)
            {
                string pb=Path.Combine(pd,"palette"+s.FadePalette+".png");
                if(File.Exists(pb)){Bitmap b=GetCachedPaletteBitmap(pb);Color[,] bc=GetCachedPaletteColors(pb,b);if(bc!=null)c=Lerp(c,bc[9,15],s.FadeAmount);}
            }
            float r=c.R/255f,g=c.G/255f,bl=c.B/255f;return r==0f&&g==0f&&bl>0f?1f+bl:1f-r;
        }
        catch{return 1f;}
    }
    private string paletteDirCache=string.Empty;
    private string FindPaletteDirectoryFallback()=>paletteDirCache;

    private void EnsureNoise(MainForm core)
    {
        if(noiseTexture!=null)return;
        paletteDirCache=core.ImGuiGetPaletteDirectory()??string.Empty;
        string data=core.ImGuiGetDrizzleDataRoot()??string.Empty;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        string[] candidates={
            Path.Combine(paletteDirCache,"noise.png"),Path.Combine(paletteDirCache,"Noise.png"),
            Path.Combine(data,"Graphics","noise.png"),Path.Combine(data,"Graphics","Noise.png"),
            Path.Combine(data,"Palettes","noise.png"),Path.Combine(data,"palettes","noise.png"),
            Path.Combine(root,"Assets","Futile","Resources","Palettes","noise.png"),
            Path.Combine(root,"Assets","Futile","Resources","palettes","noise.png"),
            Path.Combine(root,"RainWorld_Data","StreamingAssets","palettes","noise.png"),
            Path.Combine(root,"RainWorld_Data","StreamingAssets","Assets","Futile","Resources","Palettes","noise.png"),
            Path.Combine(root,"RainWorld_Data","Resources","Palettes","noise.png")};
        string path=null;foreach(string p in candidates)if(!string.IsNullOrEmpty(p)&&File.Exists(p)){path=p;break;}
        if(path==null&&!string.IsNullOrEmpty(data)&&Directory.Exists(data))
        {
            try{foreach(string p in Directory.EnumerateFiles(data,"noise.png",SearchOption.AllDirectories)){path=p;break;}}catch{}
        }
        Bitmap bmp=null;
        try{if(path!=null)bmp=new Bitmap(path);else bmp=CreateFallbackNoise(256,256);}catch{bmp=CreateFallbackNoise(256,256);path=null;}
        using(bmp)
        {
            noiseTexture=factory.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
            UploadUnityBitmap(noiseTexture,bmp);
            noiseView=factory.CreateTextureView(noiseTexture);
        }
        noiseSource=path??"fallback:deterministic-noise";
    }

    private void EnsureNoise2(MainForm core)
    {
        if(noise2Texture!=null)return;
        string paletteDir=core.ImGuiGetPaletteDirectory()??string.Empty;
        string data=core.ImGuiGetDrizzleDataRoot()??string.Empty;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        string[] candidates={
            Path.Combine(paletteDir,"noise2.png"),Path.Combine(paletteDir,"Noise2.png"),
            Path.Combine(data,"Graphics","noise2.png"),Path.Combine(data,"Graphics","Noise2.png"),
            Path.Combine(data,"Palettes","noise2.png"),Path.Combine(data,"palettes","noise2.png"),
            Path.Combine(root,"Assets","Futile","Resources","Palettes","noise2.png"),
            Path.Combine(root,"RainWorld_Data","StreamingAssets","palettes","noise2.png"),
            Path.Combine(root,"RainWorld_Data","StreamingAssets","Assets","Futile","Resources","Palettes","noise2.png"),
            Path.Combine(root,"RainWorld_Data","Resources","Palettes","noise2.png")};
        string path=null;foreach(string p in candidates)if(!string.IsNullOrEmpty(p)&&File.Exists(p)){path=p;break;}
        if(path==null&&!string.IsNullOrEmpty(data)&&Directory.Exists(data))
        {
            try{foreach(string p in Directory.EnumerateFiles(data,"noise2.png",SearchOption.AllDirectories)){path=p;break;}}catch{}
        }
        Bitmap bmp=null;
        try{if(path!=null)bmp=new Bitmap(path);else bmp=CreateFallbackNoise2(256,256);}catch{bmp=CreateFallbackNoise2(256,256);path=null;}
        using(bmp)
        {
            noise2Texture=factory.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,VeldridPixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
            UploadUnityBitmap(noise2Texture,bmp);noise2View=factory.CreateTextureView(noise2Texture);
        }
        noise2Source=path??"fallback:deterministic-noise2";
        RuntimeObjectLog.WriteOnce("DECAL-NOISE2",System.IO.Path.GetFileName(path??"fallback"),"RainWorld._NoiseTex2","Resources/Palettes/noise2",noise2Source);
    }

    private static Bitmap CreateFallbackNoise(int w,int h)
    {
        Bitmap b=new Bitmap(w,h,DrawingPixelFormat.Format32bppArgb);Random r=new Random(0x5241494E);
        System.Drawing.Rectangle rc=new System.Drawing.Rectangle(0,0,w,h);BitmapData d=b.LockBits(rc,ImageLockMode.WriteOnly,DrawingPixelFormat.Format32bppArgb);
        try{byte[] p=new byte[Math.Abs(d.Stride)*h];for(int y=0;y<h;y++)for(int x=0;x<w;x++){byte v=(byte)r.Next(256);int o=y*d.Stride+x*4;p[o]=p[o+1]=p[o+2]=v;p[o+3]=255;}Marshal.Copy(p,0,d.Scan0,p.Length);}finally{b.UnlockBits(d);}return b;
    }

    private static Bitmap CreateFallbackNoise2(int w,int h)
    {
        Bitmap b=new Bitmap(w,h,DrawingPixelFormat.Format32bppArgb);Random r=new Random(0x4E4F4953);
        System.Drawing.Rectangle rc=new System.Drawing.Rectangle(0,0,w,h);BitmapData d=b.LockBits(rc,ImageLockMode.WriteOnly,DrawingPixelFormat.Format32bppArgb);
        try{byte[] p=new byte[Math.Abs(d.Stride)*h];for(int y=0;y<h;y++)for(int x=0;x<w;x++){byte v=(byte)r.Next(256);int o=y*d.Stride+x*4;p[o]=p[o+1]=p[o+2]=v;p[o+3]=255;}Marshal.Copy(p,0,d.Scan0,p.Length);}finally{b.UnlockBits(d);}return b;
    }

    private static string AnalyzeLevelShadowEncoding(byte[] pixels,int w,int h)
    {
        if(pixels==null||pixels.Length<4)return "missing";
        long opaque=0,sky=0,lit=0,litDepth5=0,maskableDepth5=0,nonZero=0;
        long litD0_4=0,litD5_9=0,litD10_19=0,litD20_29=0;
        int n=Math.Min(pixels.Length/4,Math.Max(1,w*h));
        for(int i=0;i<n;i++)
        {
            int k=i*4;byte b=pixels[k],g=pixels[k+1],r=pixels[k+2],a=pixels[k+3];
            if(a==0)continue;
            opaque++;
            bool white=r==255&&g==255&&b==255;
            if(white){sky++;continue;}
            if(r!=0||g!=0||b!=0)nonZero++;
            int rr=r;
            bool isLit=rr>90;
            if(isLit){lit++;rr-=90;}
            if(rr<1)rr=1;
            int depth=(rr-1)%30;
            if(depth>=5)maskableDepth5++;
            if(isLit)
            {
                if(depth<5)litD0_4++;else if(depth<10)litD5_9++;else if(depth<20)litD10_19++;else litD20_29++;
                if(depth>=5)litDepth5++;
            }
        }
        double pct=opaque>0?litDepth5*100.0/opaque:0.0;
        return $"pixels={n} opaque={opaque} skyWhite={sky} nonZero={nonZero} red>90(Lit)={lit} LitDepth[0-4]={litD0_4} [5-9]={litD5_9} [10-19]={litD10_19} [20-29]={litD20_29} Lit&&depth>=5={litDepth5} ({pct:0.###}%) depth>=5(any)={maskableDepth5}";
    }

    private byte[] UploadUnityBitmap(Texture texture,Bitmap source)
    {
        Bitmap b=source.PixelFormat==DrawingPixelFormat.Format32bppArgb?source:source.Clone(new System.Drawing.Rectangle(0,0,source.Width,source.Height),DrawingPixelFormat.Format32bppArgb);
        System.Drawing.Rectangle r=new System.Drawing.Rectangle(0,0,b.Width,b.Height);BitmapData d=b.LockBits(r,ImageLockMode.ReadOnly,DrawingPixelFormat.Format32bppArgb);
        try
        {
            int rowBytes=checked(b.Width*4);int stride=Math.Abs(d.Stride);
            byte[] dst=new byte[checked(rowBytes*b.Height)];
            // Copy straight from locked GDI memory into the final bottom-up upload buffer. The old
            // path first copied the whole bitmap into a second temporary byte[] and then copied it
            // again row-by-row, doubling memory bandwidth and allocation for every camera.
            for(int y=0;y<b.Height;y++)
            {
                int sourceY=d.Stride>=0?y:(b.Height-1-y);
                IntPtr srcRow=IntPtr.Add(d.Scan0,checked(sourceY*stride));
                Marshal.Copy(srcRow,dst,checked((b.Height-1-y)*rowBytes),rowBytes);
            }
            gd.UpdateTexture(texture,dst,0,0,0,(uint)b.Width,(uint)b.Height,1,0,0);
            return dst;
        }
        finally{b.UnlockBits(d);if(!ReferenceEquals(b,source))b.Dispose();}
    }

    private static float Lerp(float a,float b,float t)=>a+(b-a)*t;
    private static float InverseLerp(float a,float b,float v)=>a==b?0f:Math.Clamp((v-a)/(b-a),0f,1f);

    public void Dispose()
    {
        if(disposed)return;disposed=true;
        // Static streaming may still have render/composite submissions in flight when the user leaves
        // Rendered World mode. Retire them before destroying scratch targets/fences.
        try{gd.WaitForIdle();}catch{}
        foreach(var c in cameras.Values)DisposeCameraTarget(c);cameras.Clear();
        foreach(Bitmap b in paletteBitmapCache.Values){try{b?.Dispose();}catch{}}
        paletteBitmapCache.Clear();paletteColorCache.Clear();
        try{noise2View?.Dispose();}catch{}try{noise2Texture?.Dispose();}catch{}
        try{noiseView?.Dispose();}catch{}try{noiseTexture?.Dispose();}catch{}
        try{grabView?.Dispose();}catch{}try{grabTexture?.Dispose();}catch{}
        try{deepWater?.Dispose();}catch{}try{snowSourceRenderer?.Dispose();}catch{}try{placedObjectRenderer?.Dispose();}catch{}try{creatureStaticPreviewRenderer?.Dispose();}catch{}try{colorEffectsRenderer?.Dispose();}catch{}try{heatWaveRenderer?.Dispose();}catch{}try{voidMeltRenderer?.Dispose();}catch{}try{lightingEffectsRenderer?.Dispose();}catch{}
        try{levelColorRawPipeline?.Dispose();}catch{}try{pipeline?.Dispose();}catch{}try{resourceLayout?.Dispose();}catch{}
        try{vertexShader?.Dispose();}catch{}try{fragmentShader?.Dispose();}catch{}
        try{deathRain?.Dispose();}catch{}
        try{bulletRain?.Dispose();}catch{}try{globalsBuffer?.Dispose();}catch{}try{unityPerDrawBuffer?.Dispose();}catch{}
        try{worldCompositeCommands?.Dispose();}catch{}
        foreach(Fence fence in worldStaticCaptureFences)try{fence?.Dispose();}catch{}
        try{vertexBuffer?.Dispose();}catch{}try{indexBuffer?.Dispose();}catch{}try{commands?.Dispose();}catch{}
    }
}
