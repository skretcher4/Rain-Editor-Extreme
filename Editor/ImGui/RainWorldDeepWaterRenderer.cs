using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Runtime host for the actual compiled SBCameraScroll/DeepWater D3D11 shader bundled
// with the user's VoxelWorld. The selected subprogram pair is the serialized variant
// with no local/global shader keywords: vertex blob 0, fragment blob 40.
// Geometry below follows Water.DrawSprites from Rain World 1.11.8.
internal sealed class RainWorldDeepWaterRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WaterVertex
    {
        public Vector4 Position;
        public Vector4 UV;
        public Vector4 Color;
        public WaterVertex(Vector2 clip, Vector2 uv, float alpha=1f)
        {
            Position = new Vector4(clip, 0f, 1f);
            UV = new Vector4(uv, 0f, 0f);
            // Water.DrawSprites uses vertex alpha==1 only on MainSurface; DeepWater.shader
            // uses that bit to cut the main mesh around _airPockets. Pocket surfaces use 0.
            Color = new Vector4(0f, 0f, 0f, alpha);
        }
    }

    private readonly GraphicsDevice gd;
    private readonly ResourceFactory factory;
    private readonly Shader vs;
    private readonly Shader ps;
    private readonly ResourceLayout layout;
    private readonly Pipeline pipeline;
    private readonly DeviceBuffer globals;
    private readonly DeviceBuffer unityPerCamera;
    private readonly DeviceBuffer unityPerDraw;
    private readonly DeviceBuffer unityPerFrame;
    private DeviceBuffer vertices;
    private uint vertexCapacity;
    private WaterVertex[] vertexScratch=new WaterVertex[512];
    private readonly Texture blackTexture;
    private readonly TextureView blackView;
    private readonly ResourceSet resources;

    // Exact serialized cbuffer sizes for DeepWater blob 0/40.
    private readonly float[] g = new float[68];       // $Globals 272 bytes, b0
    private readonly float[] perCamera = new float[36]; // 144 bytes, b1
    private readonly float[] perDraw = new float[44];   // 176 bytes, b2
    private readonly float[] perFrame = new float[92];  // 368 bytes, b3

    public RainWorldDeepWaterRenderer(GraphicsDevice device, OutputDescription output)
    {
        gd = device ?? throw new ArgumentNullException(nameof(device));
        factory = gd.ResourceFactory;
        string dir = Path.Combine(AppContext.BaseDirectory, "RuntimeShaders");
        vs = factory.CreateShader(new ShaderDescription(ShaderStages.Vertex, File.ReadAllBytes(Path.Combine(dir, "DeepWater.VS.dxbc")), "VS"));
        ps = factory.CreateShader(new ShaderDescription(ShaderStages.Fragment, File.ReadAllBytes(Path.Combine(dir, "DeepWater.PS.dxbc")), "FS"));

        VertexLayoutDescription vl = new VertexLayoutDescription(
            new VertexElementDescription("POSITION", VertexElementSemantic.Position, VertexElementFormat.Float4),
            new VertexElementDescription("TEXCOORD", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
            new VertexElementDescription("COLOR", VertexElementSemantic.Color, VertexElementFormat.Float4));

        // Serialized shader reflection for the no-keyword variant:
        // b0 $Globals, b1 UnityPerCamera, b2 UnityPerDraw, b3 UnityPerFrame;
        // t2 _SlopedTerrainMask; s1 its sampler. Dummy t0/t1 and s0 preserve slots.
        layout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("$Globals", ResourceKind.UniformBuffer, ShaderStages.Vertex | ShaderStages.Fragment),
            new ResourceLayoutElementDescription("UnityPerCamera", ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("UnityPerDraw", ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("UnityPerFrame", ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("_DummyT0", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_DummyT1", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_SlopedTerrainMask", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_DummyS0", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_SlopedSampler", ResourceKind.Sampler, ShaderStages.Fragment)));

        globals = factory.CreateBuffer(new BufferDescription(272, BufferUsage.UniformBuffer));
        unityPerCamera = factory.CreateBuffer(new BufferDescription(144, BufferUsage.UniformBuffer));
        unityPerDraw = factory.CreateBuffer(new BufferDescription(176, BufferUsage.UniformBuffer));
        unityPerFrame = factory.CreateBuffer(new BufferDescription(368, BufferUsage.UniformBuffer));

        SetIdentity(perDraw, 0);       // unity_ObjectToWorld @ 0
        SetIdentity(perFrame, 68);     // unity_MatrixVP @ 272
        perCamera[20] = 1f;            // _ProjectionParams.x; matrices are already clip-space
        perCamera[21] = 0.3f;
        perCamera[22] = 1000f;
        perCamera[23] = 0.001f;
        gd.UpdateBuffer(unityPerCamera, 0, perCamera);
        gd.UpdateBuffer(unityPerDraw, 0, perDraw);
        gd.UpdateBuffer(unityPerFrame, 0, perFrame);

        blackTexture = factory.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.Sampled));
        gd.UpdateTexture(blackTexture, new byte[] { 0, 0, 0, 255 }, 0, 0, 0, 1, 1, 1, 0, 0);
        blackView = factory.CreateTextureView(blackTexture);
        resources = factory.CreateResourceSet(new ResourceSetDescription(layout,
            globals, unityPerCamera, unityPerDraw, unityPerFrame,
            blackView, blackView, blackView,
            gd.PointSampler, gd.PointSampler));

        GraphicsPipelineDescription pd = new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleAlphaBlend, // ShaderLab: SrcAlpha OneMinusSrcAlpha
            DepthStencilState = DepthStencilStateDescription.Disabled,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { layout },
            ShaderSet = new ShaderSetDescription(new[] { vl }, new[] { vs, ps }),
            Outputs = output
        };
        pipeline = factory.CreateGraphicsPipeline(ref pd);
        EnsureVertexCapacity(512);
    }

    public bool Render(CommandList cl, LevelDocument doc, int cameraIndex, int screenW, int screenH,
        RuntimeAtmosphereLayer atmosphere, MainForm.PreviewRuntimeSettingsBridge settings)
    {
        if (doc == null || atmosphere == null || !atmosphere.WaterRuntimeActive || atmosphere.Water == null)
            return false;
        RuntimeAtmosphereLayer.RuntimeWaterSurface surface = atmosphere.Water;
        if (surface.TotalPoints < 2) return false;

        float camX = 0f, camY = 0f;
        if (doc.Cameras != null && cameraIndex >= 0 && cameraIndex < doc.Cameras.Count)
        {
            camX = doc.Cameras[cameraIndex].X * 20f;
            // Room.LoadFromDataString exact conversion from authored top-down camera Y.
            camY = doc.Height * 20f - 800f - doc.Cameras[cameraIndex].Y * 20f;
        }

        int pointsToRender = Math.Clamp((int)(((double)screenW + 60.0) / 20.0) + 2, 0, surface.TotalPoints);
        int first = Math.Clamp(surface.PreviousPoint(camX - 30f), 0, surface.TotalPoints - 1);
        int last = Math.Clamp(first + pointsToRender, 0, surface.TotalPoints - 1);
        if (last <= first) return false;

        int estimated=Math.Max(6,(last-first)*6);
        for(int api=0;api<surface.AirPockets.Count;api++)estimated+=Math.Max(0,Math.Min(pointsToRender,surface.AirPockets[api]?.TotalPoints??0)-1)*6;
        EnsureScratch(estimated);
        int vertCount=0;
        void AddVertex(WaterVertex v){if(vertCount>=vertexScratch.Length)EnsureScratch(vertCount+1);vertexScratch[vertCount++]=v;}
        Vector2 depthPoint = new Vector2(screenW / 2f, screenH * 0.6666667f);
        float lower = surface.Inverted ? doc.Height * 22f : -10f; // Water.DrawSprites: inverted water uses room.TileHeight*22
        float sideShear = (surface.AirPockets.Count==0 && !surface.HasWaterCutoffs) ? 0.3f : 0f; // Water.DrawSprites exact branch

        for (int i = first; i < last; i++)
        {
            Vector2 v1 = surface.GetPoint(i, 0).DrawPos(1f) - new Vector2(camX, camY);
            Vector2 v3 = surface.GetPoint(i + 1, 0).DrawPos(1f) - new Vector2(camX, camY);
            Vector2 topL = ApplyDepthOnVector(v1, depthPoint, -10f);
            Vector2 topR = ApplyDepthOnVector(v3, depthPoint, -10f);
            Vector2 bottomL = new Vector2(topL.X + topL.Y * sideShear, lower);
            Vector2 bottomR = new Vector2(topR.X + topR.Y * sideShear, lower);

            // Water.DrawSprites explicitly pins the first/last deep vertices to the viewport edges.
            if (i == first) { bottomL.X = -10f; topL.X = -10f; }
            if (i == last - 1) { bottomR.X = screenW; topR.X = screenW; }

            Vector2 cBL = ToClip(bottomL, screenW, screenH);
            Vector2 cTL = ToClip(topL, screenW, screenH);
            Vector2 cBR = ToClip(bottomR, screenW, screenH);
            Vector2 cTR = ToClip(topR, screenW, screenH);
            // WaterTriangleMesh(false) does NOT map U across the horizontal span. Its
            // generated Futile UV pattern is BL for every deep/bottom vertex and TR for every
            // surface/top vertex: (0,0) -> (1,1). DeepWater.shader depends on that diagonal pair.
            AddVertex(new WaterVertex(cBL, new Vector2(0f, 0f)));
            AddVertex(new WaterVertex(cTL, new Vector2(1f, 1f)));
            AddVertex(new WaterVertex(cBR, new Vector2(0f, 0f)));
            AddVertex(new WaterVertex(cTL, new Vector2(1f, 1f)));
            AddVertex(new WaterVertex(cBR, new Vector2(0f, 0f)));
            AddVertex(new WaterVertex(cTR, new Vector2(1f, 1f)));
        }
        // AirPocketSurface has its own Surface + DeepWater mesh. InitiateSprites sets each
        // pocket sprite alpha to 1-index/(surfaces.Length-1); preserve that exact per-pocket value.
        for(int pocketIndex=0;pocketIndex<surface.AirPockets.Count;pocketIndex++)
        {
            var ap=surface.AirPockets[pocketIndex];
            float pocketAlpha=surface.AirPockets.Count<=0?0f:1f-(pocketIndex+1)/(float)surface.AirPockets.Count;
            if(ap==null||ap.TotalPoints<2)continue;
            int af=Math.Clamp(ap.PreviousPoint(camX-30f),0,ap.TotalPoints-1);
            int al=Math.Clamp(af+pointsToRender,0,ap.TotalPoints-1);
            float pocketLower=Math.Max(ApplyDepthOnVector(new Vector2(0,ap.Bounds.Y-camY),depthPoint,-10f).Y,lower);
            for(int i=af;i<al;i++)
            {
                Vector2 w1=ap.Points[i,0].DrawPos(1f),w3=ap.Points[i+1,0].DrawPos(1f);
                w1=new Vector2(Math.Clamp(w1.X,ap.Bounds.X,ap.Bounds.Z),Math.Clamp(w1.Y,ap.Bounds.Y,ap.Bounds.W));
                w3=new Vector2(Math.Clamp(w3.X,ap.Bounds.X,ap.Bounds.Z),Math.Clamp(w3.Y,ap.Bounds.Y,ap.Bounds.W));
                if(i==0)w1.X=ap.Bounds.X;if(i==ap.TotalPoints-2)w3.X=ap.Bounds.Z;
                Vector2 tl=ApplyDepthOnVector(w1-new Vector2(camX,camY),depthPoint,-10f),tr=ApplyDepthOnVector(w3-new Vector2(camX,camY),depthPoint,-10f);
                Vector2 bl=new(tl.X,pocketLower),br=new(tr.X,pocketLower);

                // Water.DrawSprites remaps each AirPocket DeepWater V coordinate against the
                // MAIN water surface so the gradient continues through the pocket instead of
                // restarting from 0..1 inside its bounds. U remains Futile's BL/TR pair.
                float mainLeftY=ApplyDepthOnVector(new Vector2(w1.X,surface.CurrentWaterLevel(w1.X))-new Vector2(camX,camY),depthPoint,-10f).Y;
                float mainRightY=ApplyDepthOnVector(new Vector2(w3.X,surface.CurrentWaterLevel(w3.X))-new Vector2(camX,camY),depthPoint,-10f).Y;
                float uvBl=lower<mainLeftY?InverseLerp(lower,mainLeftY,bl.Y):1f;
                float uvTl=lower<mainLeftY?InverseLerp(lower,mainLeftY,tl.Y):1f;
                float uvBr=lower<mainRightY?InverseLerp(lower,mainRightY,br.Y):1f;
                float uvTr=lower<mainRightY?InverseLerp(lower,mainRightY,tr.Y):1f;
                AddVertex(new WaterVertex(ToClip(bl,screenW,screenH),new Vector2(0,uvBl),pocketAlpha));AddVertex(new WaterVertex(ToClip(tl,screenW,screenH),new Vector2(1,uvTl),pocketAlpha));AddVertex(new WaterVertex(ToClip(br,screenW,screenH),new Vector2(0,uvBr),pocketAlpha));
                AddVertex(new WaterVertex(ToClip(tl,screenW,screenH),new Vector2(1,uvTl),pocketAlpha));AddVertex(new WaterVertex(ToClip(br,screenW,screenH),new Vector2(0,uvBr),pocketAlpha));AddVertex(new WaterVertex(ToClip(tr,screenW,screenH),new Vector2(1,uvTr),pocketAlpha));
            }
        }
        if (vertCount == 0) return false;
        EnsureVertexCapacity((uint)vertCount);
        // Upload only the populated prefix. The scratch array is deliberately larger than the
        // current draw so it can be reused without allocations; uploading the full capacity would
        // overrun a vertex buffer sized for vertCount. Veldrid 4.9 exposes the ref+size overload.
        gd.UpdateBuffer(vertices, 0, ref vertexScratch[0], (uint)(vertCount * Marshal.SizeOf<WaterVertex>()));

        Array.Clear(g, 0, g.Length);
        g[20] = atmosphere.ShaderRainTime; // _RAIN @ 80
        FillSpriteRect(g, 24, doc, cameraIndex, screenW, screenH, camX, camY); // _spriteRect @ 96
        g[28] = screenW; g[29] = screenH; // _screenSize @ 112
        float waterDepth = settings.WaterDepth >= 0f ? Math.Clamp(settings.WaterDepth, 0f, 1f) : (doc.WaterInFront ? 0f : (1f / 31f));
        g[30] = waterDepth; // _waterDepth @ 120; RoomCamera.ChangeRoom exact override semantics
        // Water.UpdateAirPockets(): up to 8 screen-normalized, depth-projected pocket bounds.
        for(int i=0;i<8;i++){int q=32+i*4;g[q]=g[q+1]=g[q+2]=g[q+3]=0f;}
        for(int i=0;i<Math.Min(8,surface.AirPockets.Count);i++)
        {
            var ap=surface.AirPockets[i];Vector2 mn=new(ap.Bounds.X-camX-.5f,ap.Bounds.Y-camY-.5f),mx=new(ap.Bounds.Z-camX+.5f,ap.Bounds.W-camY+.5f);
            Vector2 d0=ApplyDepthOnVector(mn,depthPoint,-10f),d1=ApplyDepthOnVector(mx,depthPoint,-10f);int q=32+i*4;g[q]=Math.Min(d0.X,d1.X)/Math.Max(1f,screenW);g[q+1]=Math.Min(d0.Y,d1.Y)/Math.Max(1f,screenH);g[q+2]=Math.Max(d0.X,d1.X)/Math.Max(1f,screenW);g[q+3]=Math.Max(d0.Y,d1.Y)/Math.Max(1f,screenH);
        }
        g[64] = 1f; g[65] = 1f; g[66] = 0f; g[67] = 0f; // _MainTex_ST @ 256
        gd.UpdateBuffer(globals, 0, g);

        cl.SetPipeline(pipeline);
        cl.SetVertexBuffer(0, vertices);
        cl.SetGraphicsResourceSet(0, resources);
        cl.Draw((uint)vertCount, 1, 0, 0);
        return true;
    }

    private static void FillSpriteRect(float[] dst, int o, LevelDocument doc, int cam, int w, int h, float camX, float camY)
    {
        // For camera-sized Drizzle LevelTexture the authored camera origin is the levelGraphic origin.
        // Keep the exact RoomCamera half-pixel convention.
        dst[o] = -0.5f / Math.Max(1f, w);
        dst[o + 1] = 0.5f / Math.Max(1f, h);
        dst[o + 2] = (w - 0.5f) / Math.Max(1f, w);
        dst[o + 3] = (h + 0.5f) / Math.Max(1f, h);
    }

    private static float InverseLerp(float a,float b,float value)
    {
        if (MathF.Abs(b-a)<0.000001f) return 0f;
        return Math.Clamp((value-a)/(b-a),0f,1f);
    }

    private static Vector2 ApplyDepthOnVector(Vector2 v, Vector2 depthPoint, float d)
    {
        // RWCustom.Custom.ApplyDepthOnVector, byte-for-byte math.
        d *= -0.025f;
        v -= depthPoint;
        d = (10f - d) * 0.1f;
        v /= d;
        v += depthPoint;
        return v;
    }

    private static Vector2 ToClip(Vector2 screen, int w, int h)
    {
        return new Vector2(-1f + 2f * screen.X / Math.Max(1f, w), -1f + 2f * screen.Y / Math.Max(1f, h));
    }


    private void EnsureScratch(int count)
    {
        if(vertexScratch.Length>=count)return;
        int n=vertexScratch.Length;while(n<count)n=Math.Max(n*2,512);Array.Resize(ref vertexScratch,n);
    }

    private void EnsureVertexCapacity(uint count)
    {
        if (vertices != null && vertexCapacity >= count) return;
        try { vertices?.Dispose(); } catch { }
        vertexCapacity = Math.Max(512u, NextPow2(count));
        vertices = factory.CreateBuffer(new BufferDescription(vertexCapacity * (uint)Marshal.SizeOf<WaterVertex>(), BufferUsage.VertexBuffer));
    }

    private static uint NextPow2(uint v)
    {
        if (v <= 1) return 1;
        v--; v |= v >> 1; v |= v >> 2; v |= v >> 4; v |= v >> 8; v |= v >> 16; return v + 1;
    }

    private static void SetIdentity(float[] dst, int start)
    {
        for (int i = 0; i < 16; i++) dst[start + i] = 0f;
        dst[start] = dst[start + 5] = dst[start + 10] = dst[start + 15] = 1f;
    }

    public void Dispose()
    {
        try { resources?.Dispose(); } catch { }
        try { blackView?.Dispose(); } catch { }
        try { blackTexture?.Dispose(); } catch { }
        try { vertices?.Dispose(); } catch { }
        try { pipeline?.Dispose(); } catch { }
        try { layout?.Dispose(); } catch { }
        try { vs?.Dispose(); } catch { }
        try { ps?.Dispose(); } catch { }
        try { globals?.Dispose(); } catch { }
        try { unityPerCamera?.Dispose(); } catch { }
        try { unityPerDraw?.Dispose(); } catch { }
        try { unityPerFrame?.Dispose(); } catch { }
    }
}
