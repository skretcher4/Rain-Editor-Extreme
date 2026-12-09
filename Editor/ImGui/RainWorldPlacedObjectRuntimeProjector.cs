using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Futile/GlyphProjection.shader port used by SuperStructureProjector Glyph/GlyphMatrix/Cursor.
//
// Assembly anchors (supplied Assembly-CSharp):
//   RoomCamera.cs:768-845                    -> final camPos, levelGraphic overscan offset,
//                                               _spriteRect and _screenSize.
//   SuperStructureProjector.cs:390-415       -> Cursor GlyphProjection sprite position/size.
//   SuperStructureProjector.cs:533-547       -> SingleGlyph screen position + UpdateOffset.
//   SuperStructureProjector.cs:595-615       -> GlyphMatrix screen position/size/color/alpha.
// Shader anchor: shaders/GlyphProjection.shader:87-108 -> ComputeScreenPos, hardcoded 1400x800
//                                                        texSize, _gridOffset/_screenSize and
//                                                        _spriteRect remap.
//
// Critical coordinate rule: Unity ComputeScreenPos is in the 1366x768 gameplay framebuffer, NOT
// the 1400x800 LevelGraphic texture. RVE stores the gameplay framebuffer embedded in its 1400x800
// pre-Level target at the same overscan origin implied by RoomCamera.DrawUpdate. Every glyph vertex
// therefore carries (targetPixel - gameplayOrigin) / gameplayScreenSize as `scr`.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private const string ProjectorGlyphHlsl=@"
cbuffer GlyphGlobals:register(b0){float2 screenSize;float2 gridOffset;float4 spriteRect;float2 targetSize;float2 screenOrigin;};
Texture2D MainTex:register(t0);
Texture2D NoiseTex:register(t1);
SamplerState MainSamp:register(s0);
SamplerState NoiseSamp:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float2 scr:TEXCOORD0;float4 c:COLOR0;};
// v.uv is not sprite-local UV: DrawProjectorGlyphQuad feeds the ComputeScreenPos-equivalent
// gameplay-screen coordinate derived from RoomCamera.cs:768-845. GlyphProjection still uses
// _screenSize (1366x768) and _spriteRect exactly like shaders/GlyphProjection.shader:87-108.
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.scr=v.uv;o.c=v.c;return o;}
float4 PSMain(VO i):SV_Target
{
    float2 scrPos=i.scr;
    float2 texSize=float2(1400.0,800.0);
    float2 textCoord=floor(scrPos*texSize)/texSize;
    textCoord-=gridOffset/max(screenSize,float2(1.0,1.0));
    textCoord.x-=spriteRect.x;textCoord.y-=spriteRect.y;
    textCoord.x/=max(spriteRect.z-spriteRect.x,0.000001);
    textCoord.y/=max(spriteRect.w-spriteRect.y,0.000001);

    float2 sampleCoord=textCoord*texSize/15.0;
    sampleCoord.x=floor(sampleCoord.x)/texSize.x;
    sampleCoord.y=floor(sampleCoord.y)/texSize.y;
    float n0=NoiseTex.Sample(NoiseSamp,frac(float2(lerp(0.265,0.9455,sampleCoord.y),0.5))).r;
    float rnd=frac(sin((sampleCoord.x*12.98232)*sampleCoord.y*0.23532-n0)*lerp(43758.5453,23746.232,i.c.y));
    float n1=NoiseTex.Sample(NoiseSamp,frac(float2(lerp(0.235,0.973,sampleCoord.y),0.4))).r;
    float keep=frac(sin((sampleCoord.x*7.62232)*sampleCoord.y*0.19532-n1)*102438.543);
    if(keep>i.c.a)discard;

    float strtX=frac((textCoord.x*texSize.x)/15.0);
    float strtY=frac(textCoord.y*texSize.y/15.0);
    float glyph=floor(rnd*50.0)/50.0;
    float glyphValue=MainTex.Sample(MainSamp,float2(glyph+(strtX/50.0),strtY)).r;
    bool dark=glyphValue<0.5;
    bool selected=i.c.x==0.0;
    if(dark==selected)return float4(0,0,0,1);
    discard;
    return float4(0,0,0,0);
}";

    private Shader projectorGlyphVs,projectorGlyphPs;
    private ResourceLayout projectorGlyphLayout;
    private Pipeline projectorGlyphPipe;
    private DeviceBuffer projectorGlyphGlobals;
    private readonly Dictionary<(TextureView glyph,TextureView noise),ResourceSet> projectorGlyphSets=new();

    private void InitProjectorGlyphRuntime(OutputDescription output)
    {
        LightingDebugLog.Write("PROJECTOR-INIT","creating GlyphProjection runtime pipeline");
        projectorGlyphVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(ProjectorGlyphHlsl,"VSMain","vs_5_0"),"VSMain"));
        projectorGlyphPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(ProjectorGlyphHlsl,"PSMain","ps_5_0"),"PSMain"));
        projectorGlyphLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("GlyphGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("MainSamp",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("NoiseSamp",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        var pd=new GraphicsPipelineDescription{
            BlendState=BlendStateDescription.SingleAlphaBlend,
            DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,
            ResourceLayouts=new[]{projectorGlyphLayout},
            ShaderSet=new ShaderSetDescription(new[]{vl},new[]{projectorGlyphVs,projectorGlyphPs}),
            Outputs=output};
        projectorGlyphPipe=f.CreateGraphicsPipeline(ref pd);
        projectorGlyphGlobals=f.CreateBuffer(new BufferDescription(48,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        LightingDebugLog.Write("PROJECTOR-INIT","GlyphProjection pipeline ready; blend=SingleAlphaBlend; globals=48 bytes");
    }

    private ResourceSet BeginProjectorGlyphPass(CommandList cl,int W,int H,Vector2 gridOffset)
    {
        bool pipeReady=projectorGlyphPipe!=null&&projectorGlyphGlobals!=null;
        bool noiseReady=activeCameraBindings?.NoiseView!=null;
        bool glyphReady=atlasCache.TryGetLoaded("glyphs",out var glyph)&&glyph?.View!=null;
        LightingDebugLog.ThrottleInterpolated("projector-glyph-bind",.75,"PROJECTOR-GLYPH-BIND",$"pipeReady={pipeReady} noiseReady={noiseReady} glyphAtlasReady={glyphReady} W={W} H={H} gridOffset={gridOffset.X:0.##},{gridOffset.Y:0.##}");
        if(!pipeReady||!noiseReady||!glyphReady)return null;
        var key=(glyph.View,activeCameraBindings.NoiseView);
        if(!projectorGlyphSets.TryGetValue(key,out var set))
        {
            set=f.CreateResourceSet(new ResourceSetDescription(projectorGlyphLayout,projectorGlyphGlobals,glyph.View,activeCameraBindings.NoiseView,gd.PointSampler,gd.LinearSampler));
            projectorGlyphSets[key]=set;
        }
        // RoomCamera.cs:843-845 exact domains: _spriteRect and _screenSize are gameplay-screen
        // quantities even though levelGraphic itself is 1400x800.
        float sw=ProjectorScreenWidth(W),sh=ProjectorScreenHeight(H);
        Vector2 gameplayOrigin=ProjectorGameplayOrigin(W,H);
        float ox=gameplayOrigin.X,oy=gameplayOrigin.Y;
        float[] g={sw,sh,gridOffset.X,gridOffset.Y,(-ox-.48f)/sw,(-oy+.52f)/sh,(-ox-.48f+1400f)/sw,(-oy+.52f+800f)/sh,W,H,ox,oy};
        LightingDebugLog.ThrottleInterpolated("projector-glyph-globals",.75,"PROJECTOR-GLYPH-GLOBALS",$"screen={sw:0.##}x{sh:0.##} embeddedOrigin={ox:0.##},{oy:0.##} spriteRect={g[4]:0.####},{g[5]:0.####},{g[6]:0.####},{g[7]:0.####} target={W}x{H}");
        cl.UpdateBuffer(projectorGlyphGlobals,0,g);
        cl.SetPipeline(projectorGlyphPipe);
        cl.SetVertexBuffer(0,texVb);
        cl.SetIndexBuffer(texIb,IndexFormat.UInt16);
        cl.SetGraphicsResourceSet(0,set);
        return set;
    }

    private static float ProjectorScreenWidth(float targetW)=>Math.Max(1f,targetW-34f);
    private static float ProjectorScreenHeight(float targetH)=>Math.Min(768f,Math.Max(1f,targetH-32f));
    private static Vector2 ProjectorGameplayOrigin(float targetW,float targetH)
    {
        float sw=ProjectorScreenWidth(targetW);
        // RoomCamera.cs:780-797 + 821-845: normal 1400x800 LevelGraphic is offset by ~17px X
        // and ~18px Y relative to the 1366x768 screen after the -0.02 pixel stabilization.
        return new Vector2((targetW-sw)*.5f,18f);
    }
    private static Vector2 ProjectorTargetToGameplayScreenPos(Vector2 target,float targetW,float targetH)
    {
        Vector2 o=ProjectorGameplayOrigin(targetW,targetH);
        return new Vector2((target.X-o.X)/ProjectorScreenWidth(targetW),(target.Y-o.Y)/ProjectorScreenHeight(targetH));
    }
    private static Vector2 ProjectorTargetToClip(Vector2 target,float targetW,float targetH)
        =>new(target.X/Math.Max(1f,targetW)*2f-1f,target.Y/Math.Max(1f,targetH)*2f-1f);

    private bool DrawProjectorGlyphQuad(CommandList cl,Vector2 minTarget,Vector2 maxTarget,Vector4 shaderColor,float targetW,float targetH,ResourceSet set)
    {
        if(set==null||spriteDrawCursor>=SpriteDrawSlots)return false;
        // GlyphProjection.shader:87 uses ComputeScreenPos. Our raster clip position is in the 1400x800
        // target, but the source ComputeScreenPos was generated in the embedded 1366x768 gameplay
        // framebuffer. Convert target pixels back to that gameplay screen before entering the shader.
        Vector2 a=ProjectorTargetToGameplayScreenPos(minTarget,targetW,targetH);
        Vector2 b=ProjectorTargetToGameplayScreenPos(new Vector2(minTarget.X,maxTarget.Y),targetW,targetH);
        Vector2 c=ProjectorTargetToGameplayScreenPos(maxTarget,targetW,targetH);
        Vector2 d=ProjectorTargetToGameplayScreenPos(new Vector2(maxTarget.X,minTarget.Y),targetW,targetH);
        TexVertex[] q={
            new(ProjectorTargetToClip(minTarget,targetW,targetH),a,shaderColor),
            new(ProjectorTargetToClip(new Vector2(minTarget.X,maxTarget.Y),targetW,targetH),b,shaderColor),
            new(ProjectorTargetToClip(maxTarget,targetW,targetH),c,shaderColor),
            new(ProjectorTargetToClip(new Vector2(maxTarget.X,minTarget.Y),targetW,targetH),d,shaderColor)};
        uint vertexStart=(uint)(spriteDrawCursor++*4);
        cl.UpdateBuffer(texVb,vertexStart*(uint)Marshal.SizeOf<TexVertex>(),q);
        cl.DrawIndexed(6,1,0,(int)vertexStart,0);
        return true;
    }

    private void DisposeProjectorGlyphRuntime()
    {
        foreach(var s in projectorGlyphSets.Values)try{s?.Dispose();}catch{}
        projectorGlyphSets.Clear();
        try{projectorGlyphGlobals?.Dispose();}catch{}
        try{projectorGlyphPipe?.Dispose();}catch{}
        try{projectorGlyphLayout?.Dispose();}catch{}
        try{projectorGlyphVs?.Dispose();}catch{}
        try{projectorGlyphPs?.Dispose();}catch{}
        projectorGlyphGlobals=null;projectorGlyphPipe=null;projectorGlyphLayout=null;projectorGlyphVs=null;projectorGlyphPs=null;
    }
}
