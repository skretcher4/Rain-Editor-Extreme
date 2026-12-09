using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.96 DynamicLevelElement real depth-occlusion fix on top of 0.3.95.
// CPU/runtime behavior is ported from Rain World 1.11.8 decompiled classes.  The few Watcher
// systems that depend on Unity's hidden level-texture combiner are explicitly logged as such
// rather than being silently presented as shader-exact.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class RawDecorationAsset : IDisposable
    {
        public Texture Texture;
        public TextureView View;
        public ResourceSet Set;
        public int W,H;
        public string Path="";
        public void Dispose(){try{Set?.Dispose();}catch{}try{View?.Dispose();}catch{}try{Texture?.Dispose();}catch{}Set=null;View=null;Texture=null;}
    }

    private sealed class FanRuntimeState
    {
        public bool Init;
        public float Speed,Rotation;
        public double LastTime=-1,Carry;
        public uint Rng=1;
    }

    private sealed class GooDropRuntime
    {
        public Vector2 Pos,LastPos,Tail,LastTail,Vel;
        public float Length;
        public int Attached,Sway;
    }
    private sealed class GooSourceRuntime
    {
        public readonly List<(int x,int y,int terrain)> Tiles=new();
        public readonly List<GooDropRuntime> Drops=new();
        public double LastTime=-1,Carry;
        public uint Rng=1;
        public int TerrainRevision=int.MinValue;
        public Vector2 Pos;
        public float Rad;
    }

    private sealed class FloatingPoint
    {
        public Vector2 Pos;
        public float OffsetAmount,DepthOffset,ScaleOffset;
        public Vector4 Extra;
    }
    private sealed class FloaterRuntime
    {
        public Vector2 RandomOffset,OrigPos,PreMovementPos;
        public float Depth,Scale,OffsetAmount,DepthOffset,ScaleOffset;
        public Vector4 Extra;
    }
    private sealed class FloatingRuntime
    {
        public int Signature;
        public readonly List<FloaterRuntime> Floaters=new();
        public double LastTime=-1;
        public float Time;
    }

    private sealed class PomSeg { public Vector2 Pos,LastPos,Vel; }
    private sealed class PomRuntime
    {
        public int Signature;
        public Vector2 A,B;
        public Vector2? WallA,WallB;
        public PomSeg[] Segs=Array.Empty<PomSeg>();
        public float RopeLength,ConnRad;
        public uint Rng=1;
        public double LastTime=-1,Carry;
        public readonly List<(float angle,float amount)> Protrusions=new();
        public float[] Proto=Array.Empty<float>();
    }

    private sealed class LobeChunk { public Vector2 Pos,LastPos,Vel,Target; public float Rad,Mass; public Vector4 Color; public float Rotation; }
    private sealed class LobeRopeSeg { public Vector2 Pos,LastPos,Vel; }
    private sealed class LobeRopeRuntime
    {
        public int ChunkIndex,DampingTimer;
        public Vector2 RelativeStart;
        public Vector2? End;
        public float IdealLength,Thickness;
        public LobeRopeSeg[] Segs=Array.Empty<LobeRopeSeg>();
    }
    private sealed class LobeDripRuntime
    {
        public int ChunkIndex;
        public Vector2 AttachmentOffset;
        public GooDropRuntime Drop;
    }
    private sealed class LobeRuntime
    {
        public int Signature;
        public readonly LobeChunk[] Chunks=Enumerable.Range(0,15).Select(_=>new LobeChunk()).ToArray();
        public readonly List<LobeRopeRuntime> Ropes=new();
        public readonly List<LobeDripRuntime> Drips=new();
        public Vector2 Center,TrunkStart,TrunkStartControl,TrunkEnd,TrunkEndControl,CenterOffset,LastCenterOffset,Recoil;
        public double LastTime=-1,Carry;
        public uint Rng=1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpotVertex
    {
        public Vector2 Position,UV;
        public SpotVertex(Vector2 p,Vector2 uv){Position=p;UV=uv;}
    }

    private const int SpotVertexCapacity=8192,SpotIndexCapacity=32768;
    private Shader spotVs,spotPs;
    private Pipeline spotPipe;
    private DeviceBuffer spotVb,spotIb;
    private uint spotVertexCursor,spotIndexCursor;
    private readonly Dictionary<int,SpotVertex[]> spotVertexScratchByDiv=new();
    private readonly Dictionary<int,ushort[]> spotIndexScratchByDiv=new();
    private Shader dynLevelVs,dynLevelPs;
    private Pipeline dynLevelPipe;
    private ResourceLayout dynLevelLayout;
    // DynamicLevel fans used to create one ResourceSet per object per camera per frame. Bindings are
    // immutable until either the asset or camera level texture changes, so cache those pairs.
    private readonly Dictionary<(TextureView Asset,TextureView Base),ResourceSet> dynLevelSets=new();
    private Shader candleDynVs,candleDynPs;
    private Pipeline candleDynPipe;
    private ResourceLayout candleDynLayout;
    private readonly DeviceBuffer[] candleDynGlobals=new DeviceBuffer[256];
    private sealed class CandleDynSetSlot
    {
        public ResourceSet Set; public TextureView Base,Noise,Noise2;
        public bool Matches(TextureView b,TextureView n,TextureView n2)=>ReferenceEquals(Base,b)&&ReferenceEquals(Noise,n)&&ReferenceEquals(Noise2,n2);
        public void SetKey(TextureView b,TextureView n,TextureView n2){Base=b;Noise=n;Noise2=n2;}
    }
    private readonly List<CandleDynSetSlot>[] candleDynSetVariants=new List<CandleDynSetSlot>[256];
    private readonly float[] candleDynGlobalsScratch=new float[4];
    private readonly List<DynamicCandlePart> dynamicCandlePartsScratch=new();
    private readonly List<CandleData> dynamicCandleDataScratch=new();
    private IntegratedDevToolsState dynamicLevelObjectCacheState;
    private int dynamicLevelObjectCacheRevision=int.MinValue,dynamicLevelObjectCacheCount=-1;
    private readonly List<IntegratedDevToolsState.ObjectInstance> dynamicLevelObjectCache=new();
    private int candleDynDrawCursor;
    private Shader brainBallVs,brainBallPs;
    private Pipeline brainBallPipe;

    // VectorCircle.shader is a loose game ShaderLab file, not embedded in Assembly-CSharp.
    // This HLSL preserves its required normalized radial-mask semantics and, critically, runs
    // in the correct RoomCamera Shadows -> LevelColor order.  The runtime log names the loose
    // ShaderLab dependency so exact byte-for-byte shader parity can be substituted when supplied.
    private const string SpotHlsl=@"
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;return o;}
float4 PSMain(VO i):SV_Target
{
    // SpotLight gives VectorCircle black vertex colors with alpha=1.
    // The loose VectorCircle.shader is not embedded in Assembly-CSharp; use a filled
    // circle with only an antialiased edge rather than 0.3.93's incorrect full radial fade.
    float d=length((i.uv-.5)*2.0);
    float aa=max(fwidth(d),1.0/512.0);
    float a=1.0-smoothstep(1.0-aa,1.0+aa,d);
    return float4(0,0,0,a);
}";

    private const string DynamicLevelSpriteHlsl=@"
Texture2D _Tex:register(t0);
Texture2D _BaseLevel:register(t1);
SamplerState _Sampler:register(s0);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.c=v.c;return o;}
float4 PSMain(VO i):SV_Target
{
    float4 c=_Tex.Sample(_Sampler,i.uv);
    if(c.a<=0.001)discard;
    if(all(c.rgb>float3(.999,.999,.999)))discard;
    int raw=(int)round(saturate(c.r)*255.0);
    // Rain World LevelTex has three palette bands (1..90) and the same three lit
    // bands shifted by +90 (91..180). Decode the lit flag before modifying depth.
    if(raw<1||raw>180)return c;
    int lit=raw>90?90:0;
    int baseRaw=raw-lit;
    int paletteBand=(baseRaw-1)/30;
    int dep=(baseRaw-1)%30;
    // DynamicLevelElement.setDepthOffset stores ((value+30)/60) in vertex color G.
    // SpinningFan passes value=floor(data.depth*30), therefore 0..30 here.
    int offs=(int)round(saturate(i.c.g)*60.0-30.0);
    dep=clamp(dep+offs,0,29);

    // DynamicLevelElementCombiner semantics: depth is not merely a recolor. The dynamic
    // element occupies one of the same 0..29 LevelTexture depths and is hidden by an
    // already-authored pixel that is closer to the camera.  Sampling SV_Position keeps
    // the comparison in the exact encoded render-target pixel being replaced.
    int2 pix=int2(i.p.xy);
    float4 baseC=_BaseLevel.Load(int3(pix,0));
    int authoredRaw=(int)round(saturate(baseC.r)*255.0);
    if(authoredRaw>=1&&authoredRaw<=180)
    {
        if(authoredRaw>90)authoredRaw-=90;
        int baseDep=(authoredRaw-1)%30;
        // Smaller depth index is nearer/front. Equal depth lets the dynamic element win,
        // matching its later DynamicLevelElement combiner pass.
        if(dep>baseDep)discard;
    }

    raw=lit+paletteBand*30+dep+1;
    return float4(raw/255.0,c.g,c.b,c.a);
}";

    private const string DynamicUrbanCandleHlsl=@"
cbuffer DynCandleGlobals:register(b0){float4 _Meta;}; // kind, rain, width, height
Texture2D _BaseLevel:register(t0);Texture2D _NoiseTex:register(t1);Texture2D _NoiseTex2:register(t2);SamplerState _Point:register(s0);SamplerState _Linear:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR0;};struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.c=v.c;return o;}
float ModF(float x,float y){return x-y*floor(x/y);} float ILerp(float a,float b,float v){return (v-a)/(b-a);} float Pulse(float v,float p,float a){return smoothstep(a,0,abs(v-p));}
float Stripe(float v,float w){return step(-w,v)*step(v,w);}
float CandleStream(float2 cuv,float2 uv,float variation,float pos,float noise1){float noise2=_NoiseTex.Sample(_Linear,uv+variation).r;float bottomOffset=smoothstep(0,-1,cuv.y)*.2;float topCutOff=smoothstep(.3,.5,uv.y+.1+abs(pos)*.3);float stream1=Pulse(cuv.x,pos+(noise1*2-1)*.10+(noise2*2-1)*.1+pos*bottomOffset,(.1+noise1*.1+bottomOffset)*topCutOff)*.1;return (1-abs(pos*2))*.9*step(.0001,stream1)+stream1;}
float2 Candle(float4 clr,float2 uv,bool applyDepth){float2 cuv=uv*2-1;float2 uv2=uv*float2(1,1/clr.w);uv=float2(uv.x,1-uv.y)*float2(1,1/clr.w);float noise=_NoiseTex.Sample(_Linear,uv*.4+clr.z).r;float cNoise=noise*2-1;float topOffset=smoothstep(.7,.3,uv.y)*.3;float topCutOff=smoothstep(.2,.3,uv.y);float bottomCutOff=smoothstep(1,.5,length((float2(uv2.x,clamp(uv2.y*1.5,0,.5))*2-1)*float2(.5,1)));float topCircle=smoothstep(.6,.2,length(float2(uv.x,uv.y*2+cNoise*.3)*2-1));cuv.x*=1-topOffset;float mainCylinder=Pulse(cuv.x,cNoise*(.05+topOffset*.5),(.5+noise*.1))*.9*topCutOff;cuv.x*=1-topOffset*.3;mainCylinder=lerp(mainCylinder,saturate(uv.y-.1)*4,topCircle);float combined=mainCylinder;float posVar=_NoiseTex.Sample(_Linear,float2(clr.y,clr.z)).r*111;combined=max(combined,CandleStream(cuv,uv,.2+clr.y,sin(posVar)*.5,noise));combined=max(combined,CandleStream(cuv,uv,.8+clr.z,sin(posVar+1.5)*.5,noise));combined=max(combined,CandleStream(cuv,uv,clr.y,sin(posVar+3)*.5,noise));combined=max(combined,CandleStream(cuv,uv,.5+clr.z,sin(posVar+4.5)*.5,noise));float wick=Stripe(uv.x*2-1,.11)*Stripe(uv.y-.05,.22);combined=max(combined,wick*.6)*bottomCutOff;if(combined<=0)return 0;if(applyDepth)combined=clamp(clr.x-.101+combined*.101,.00001,.96);return float2(combined,wick);}
float HalfSphere(float4 clr,float2 uv,float squish,bool applyDepth){squish=clamp(squish,.00001,1);float r=clr.y;float2 cuv=uv*2-1;float circle=step(length(cuv/float2(1,r)),1);float gradient=ILerp(r,-r,cuv.y);squish=lerp(1/squish,1,r);float aLen=length(cuv*float2(1,squish));float rad=1-aLen*aLen;float inside=step(0,rad);float a=sqrt(max(0,rad));float mask=step(cuv.y,0)*inside;a=mask*(a*.5+.5);mask=saturate(mask+circle);float br=1-(r*squish)*(r*squish);float b=sqrt(max(0,br));a=lerp(a,gradient,circle);a=lerp(a,lerp(-b,b,a)*.5+.5,circle);if(mask<=0||a<=0)return 0;if(applyDepth)a=clamp(clr.x-.101+a*.101,.00001,.96);return a;}
float RingCore(float4 clr,float2 uv,float scale,float offset,float squish,float thickness,bool bars){float r=squish;float2 cuv=uv*2-1;float variation=clr.z;cuv*=scale;cuv.y-=offset;float sgRad=1-cuv.x*cuv.x;float inside=step(0,sgRad);float sg=sqrt(max(0,sgRad));float ro=thickness*sin(1-r);float cylinder=inside*step(abs(cuv.y+sg*r),ro*.5);float cylinder2=inside*step(abs(-cuv.y+sg*r),ro*.5);float a=0;if(bars){float b1=Stripe(ModF(cuv.x+variation,.2+.2*sg),.08+.07*sg),b2=Stripe(ModF(cuv.x-.55-variation,.2+.2*sg),.06+.07*sg);a=lerp(0,lerp(.5,0,sg/scale),b2*cylinder2);a=lerp(a,lerp(.5,1,sg/scale),b1*cylinder);}else{a=lerp(0,lerp(.5,0,sg/scale),cylinder2);a=lerp(a,lerp(.5,1,sg/scale),cylinder);}return a;}
float CandleHolder(float4 clr,float2 uv,bool applyDepth){float squish=clr.y;if(uv.y<.5)uv.y+=sin((uv.x+clr.z)*11)*.01;clr.y=clamp(clr.y,.0001,1);float a=HalfSphere(clr,uv*1.1-.05,.5,false);a=max(a,RingCore(clr,uv,1.3,.1,squish,.4+clr.z*.4,false));a=max(a,RingCore(clr,uv,2.5,.1,squish,.8+clr.z*.8,false));a=max(a,RingCore(clr,uv,1.01,-.2,squish,.1+clr.z*.1,false));a=max(a,RingCore(clr,uv,1.02,-.1,squish,.3+clr.z*.3,true));if(a<=0)return 0;if(applyDepth)return clamp(clr.x-.166666667+a*.333333333,.00001,.96);return a;}
float CandlePole(float4 clr,float2 uv,bool applyDepth){float2 uv2=uv*float2(1,1/clr.w),cuv2=uv2*2-1,cuv=uv*2-1;float variation=clr.y;cuv.y-=abs(cuv.x)*clr.z;float noise=_NoiseTex2.Sample(_Linear,float2(ModF(cuv2.y*.01+variation,.2)-abs(cuv2.x)*.03,ModF(cuv2.y*.1,.1333)-abs(cuv2.x)*.03)*.125).r;float noise2=_NoiseTex2.Sample(_Linear,abs(cuv2)*.0025+variation).r;float irregular=noise*(1-noise2*.5);float rad=max(irregular*(1-uv.y*.9),.1*(1-uv.y))-(cuv.x*cuv.x)*1.3;if(rad<=0)return 0;float a=sqrt(rad);if(applyDepth)return clamp(clr.x-.066666667+a*.133333333,.00001,.96);return a;}
int BaseDepth(float4 b){int raw=(int)round(saturate(b.r)*255.0);if(raw<=0||raw>=255)return 30;if(raw>180)raw=180;if(raw>90)raw-=90;return abs(raw)%30;}
float4 PSMain(VO i):SV_Target{int kind=(int)round(_Meta.x);float shape=0,wick=0;if(kind==0){float2 c=Candle(i.c,i.uv,true);shape=c.x;wick=c.y;}else if(kind==1)shape=CandleHolder(i.c,i.uv,true);else shape=CandlePole(i.c,i.uv,true);if(shape<=.00001)discard;int dep=(int)trunc(saturate(1-shape)*30);int2 pix=int2(i.p.xy);float4 baseC=_BaseLevel.Load(int3(pix,0));int bd=BaseDepth(baseC);if(dep>bd)discard;float dx=clamp(ddx(shape),-.003,.003),dy=clamp(ddy(shape),-.003,.003);float3 normals=normalize(float3(dx,dy,max(.00001,shape*.003)));float light2=dot(normals,float3(0,-1,2.5));float light3=dot(normals,normalize(float3(0,-1,15)));int midlight=(int)step(.04,light3),highlight=(int)step(.32,light2);int pal=max(midlight,highlight*2);float red=(pal*30+dep)/255.0;float blue=i.c.z*.9-(kind==0?wick:shape);return float4(red,0,blue,1);}";

    // The loose Futile/BrainBall ShaderLab is not embedded in Assembly-CSharp. The vanilla
    // source proves brainmatter.png is only an input texture and BrainBall supplies the round
    // lobe silhouette. Preserve that contract here: radial silhouette + brainmatter modulation,
    // while color comes from the palette-backed fallback rather than displaying shader params as RGB.
    private const string BrainBallSemanticHlsl=@"
Texture2D _Tex:register(t0);
SamplerState _Sampler:register(s0);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.c=v.c;return o;}
float4 PSMain(VO i):SV_Target
{
    float2 q=(i.uv-.5)*2.0;
    float d=length(q);
    float aa=max(fwidth(d)*1.5,1.0/256.0);
    float radial=1.0-smoothstep(1.0-aa,1.0+aa,d);
    if(radial<=0.001)discard;
    float4 t=_Tex.Sample(_Sampler,i.uv);
    float lum=dot(t.rgb,float3(.299,.587,.114));
    float detail=lerp(.72,1.08,saturate(lum));
    return float4(saturate(i.c.rgb*detail),i.c.a*radial*max(t.a,.65));
}";

    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,FanRuntimeState> fanStates=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GooSourceRuntime> gooStates=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,FloatingRuntime> floatingStates=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,PomRuntime> pomStates=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,LobeRuntime> lobeStates=new();
    private RawDecorationAsset smallFanAsset,hugeTurbineAsset,brainMatterAsset,aetherRainbowAsset,cloudTextureAsset;
    private string decorationAssetRoot="";

    private void InitDecorationPass2(OutputDescription output)
    {
        spotVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(SpotHlsl,"VSMain","vs_5_0"),"VSMain"));
        spotPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(SpotHlsl,"PSMain","ps_5_0"),"PSMain"));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription{
            BlendState=BlendStateDescription.SingleAlphaBlend,
            DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,
            ResourceLayouts=Array.Empty<ResourceLayout>(),
            ShaderSet=new ShaderSetDescription(new[]{vl},new[]{spotVs,spotPs}),
            Outputs=output};
        spotPipe=f.CreateGraphicsPipeline(ref pd);
        spotVb=f.CreateBuffer(new BufferDescription((uint)(SpotVertexCapacity*Marshal.SizeOf<SpotVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        spotIb=f.CreateBuffer(new BufferDescription((uint)(SpotIndexCapacity*sizeof(ushort)),BufferUsage.IndexBuffer|BufferUsage.Dynamic));
        dynLevelVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(DynamicLevelSpriteHlsl,"VSMain","vs_5_0"),"VSMain"));
        dynLevelPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(DynamicLevelSpriteHlsl,"PSMain","ps_5_0"),"PSMain"));
        var dynVl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        dynLevelLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("_Tex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_BaseLevel",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Sampler",ResourceKind.Sampler,ShaderStages.Fragment)));
        var dynPd=new GraphicsPipelineDescription{
            BlendState=BlendStateDescription.SingleAlphaBlend,
            DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,
            ResourceLayouts=new[]{dynLevelLayout},
            ShaderSet=new ShaderSetDescription(new[]{dynVl},new[]{dynLevelVs,dynLevelPs}),
            Outputs=output};
        dynLevelPipe=f.CreateGraphicsPipeline(ref dynPd);

        candleDynVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(DynamicUrbanCandleHlsl,"VSMain","vs_5_0"),"VSMain"));
        candleDynPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(DynamicUrbanCandleHlsl,"PSMain","ps_5_0"),"PSMain"));
        candleDynLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("DynCandleGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_BaseLevel",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex2",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var candlePd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleOverrideBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{candleDynLayout},ShaderSet=new ShaderSetDescription(new[]{dynVl},new[]{candleDynVs,candleDynPs}),Outputs=output};
        candleDynPipe=f.CreateGraphicsPipeline(ref candlePd);

        brainBallVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(BrainBallSemanticHlsl,"VSMain","vs_5_0"),"VSMain"));
        brainBallPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(BrainBallSemanticHlsl,"PSMain","ps_5_0"),"PSMain"));
        var brainPd=new GraphicsPipelineDescription{
            BlendState=BlendStateDescription.SingleAlphaBlend,
            DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,
            ResourceLayouts=new[]{texLayout},
            ShaderSet=new ShaderSetDescription(new[]{dynVl},new[]{brainBallVs,brainBallPs}),
            Outputs=output};
        brainBallPipe=f.CreateGraphicsPipeline(ref brainPd);
    }

    private void BeginDecorationPass2Frame()
    {
        spotVertexCursor=spotIndexCursor=0;candleDynDrawCursor=0;
    }

    private void DisposeDecorationPass2()
    {
        foreach(var a in new[]{smallFanAsset,hugeTurbineAsset,brainMatterAsset,aetherRainbowAsset,cloudTextureAsset})try{a?.Dispose();}catch{}
        smallFanAsset=hugeTurbineAsset=brainMatterAsset=aetherRainbowAsset=cloudTextureAsset=null;
        foreach(var rs in dynLevelSets.Values)try{rs?.Dispose();}catch{}dynLevelSets.Clear();
        try{dynLevelPipe?.Dispose();}catch{}try{dynLevelLayout?.Dispose();}catch{}try{dynLevelVs?.Dispose();}catch{}try{dynLevelPs?.Dispose();}catch{}
        foreach(var variants in candleDynSetVariants)if(variants!=null)foreach(var slot in variants)try{slot?.Set?.Dispose();}catch{}foreach(var b in candleDynGlobals)try{b?.Dispose();}catch{}try{candleDynPipe?.Dispose();}catch{}try{candleDynLayout?.Dispose();}catch{}try{candleDynVs?.Dispose();}catch{}try{candleDynPs?.Dispose();}catch{}
        try{brainBallPipe?.Dispose();}catch{}try{brainBallVs?.Dispose();}catch{}try{brainBallPs?.Dispose();}catch{}
        try{spotIb?.Dispose();}catch{}try{spotVb?.Dispose();}catch{}try{spotPipe?.Dispose();}catch{}try{spotVs?.Dispose();}catch{}try{spotPs?.Dispose();}catch{}
    }

    private RawDecorationAsset LoadRawDecorationAsset(string root,string file,string owner)
    {
        string p=FirstExisting(
            Path.Combine(root??"","RainWorld_Data","StreamingAssets","Illustrations",file+".png"),
            Path.Combine(root??"","Illustrations",file+".png"),
            Path.Combine(AppContext.BaseDirectory,"Assets","runtime",file+".png"));
        if(string.IsNullOrEmpty(p)){RuntimeObjectLog.WriteOnce("ASSET-NEEDED",file,"Illustrations/"+file+".png",owner,"Rain World runtime loads this loose Illustration texture; object draw skipped until found");return null;}
        try
        {
            int w,h;using(var b=new System.Drawing.Bitmap(p)){w=b.Width;h=b.Height;}
            Texture t=LoadTextureFile(p,out TextureView v);if(t==null||v==null)return null;
            var a=new RawDecorationAsset{Texture=t,View=v,W=Math.Max(1,w),H=Math.Max(1,h),Path=p};
            a.Set=f.CreateResourceSet(new ResourceSetDescription(texLayout,v,gd.PointSampler));
            RuntimeObjectLog.WriteOnceInterpolated("RUNTIME-ASSET",file,"Illustrations/"+file+".png",owner,$"loaded {p} size={w}x{h}");return a;
        }
        catch(Exception ex){RuntimeObjectLog.WriteOnce("RUNTIME-ASSET-ERROR",file,"Illustrations/"+file+".png",owner,ex.GetType().Name+": "+ex.Message);return null;}
    }

    private RawDecorationAsset LoadUnityResourceDecorationAsset(string root,string textureName,string owner)
    {
        try
        {
            if(!RainWorldUnityResourceAtlasSource.TryLoadTexture2DByName(root,textureName,out var bmp,out var detail)||bmp==null)
            {RuntimeObjectLog.WriteOnce("ASSET-NEEDED",textureName,"Resources/Atlases/"+textureName,owner,detail);return null;}
            using(bmp)
            {
                Texture t=f.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
                var data=bmp.LockBits(new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height),System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try{gd.UpdateTexture(t,data.Scan0,(uint)(Math.Abs(data.Stride)*bmp.Height),0,0,0,(uint)bmp.Width,(uint)bmp.Height,1,0,0);}finally{bmp.UnlockBits(data);}
                TextureView v=f.CreateTextureView(t);var a=new RawDecorationAsset{Texture=t,View=v,W=bmp.Width,H=bmp.Height,Path="UnityResources:"+textureName};a.Set=f.CreateResourceSet(new ResourceSetDescription(texLayout,v,gd.PointSampler));
                RuntimeObjectLog.WriteOnce("RUNTIME-ASSET",textureName,"Resources/Atlases/"+textureName,owner,detail);return a;
            }
        }
        catch(Exception ex){RuntimeObjectLog.WriteOnce("RUNTIME-ASSET-ERROR",textureName,"Resources/Atlases/"+textureName,owner,ex.GetType().Name+": "+ex.Message);return null;}
    }

    private void PrepareDecorationPass2Assets(IntegratedDevToolsState state,string root)
    {
        root??="";
        if(!string.Equals(root,decorationAssetRoot,StringComparison.OrdinalIgnoreCase))
        {
            try{smallFanAsset?.Dispose();}catch{}try{hugeTurbineAsset?.Dispose();}catch{}try{brainMatterAsset?.Dispose();}catch{}try{aetherRainbowAsset?.Dispose();}catch{}try{cloudTextureAsset?.Dispose();}catch{}
            smallFanAsset=hugeTurbineAsset=brainMatterAsset=aetherRainbowAsset=cloudTextureAsset=null;decorationAssetRoot=root;
        }
        bool fan=false,turb=false,lobe=false,aether=false,urban=false,mudPit=false,lightningClouds=false;
        if(state?.Objects!=null)foreach(var o in state.Objects)if(PreviewObjectVisible(o)&&o!=null)
        {
            if(o.Type.Equals("AdjustableFan",StringComparison.OrdinalIgnoreCase))fan=true;
            else if(o.Type.Equals("HugeTurbine",StringComparison.OrdinalIgnoreCase))turb=true;
            else if(o.Type.Equals("LobeTree",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("BrainMold",StringComparison.OrdinalIgnoreCase))lobe=true;
            else if(o.Type.Equals("AetherRainbow",StringComparison.OrdinalIgnoreCase))aether=true;
            else if(o.Type.Equals("UrbanLife",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("UrbanLifePath",StringComparison.OrdinalIgnoreCase))urban=true;
            else if(o.Type.Equals("MudPit",StringComparison.OrdinalIgnoreCase))mudPit=true;
        }
        if(state?.Effects!=null)foreach(var e in state.Effects)if(e!=null)
        {
            string et=IntegratedDevToolsRuntime.NormalizeEffectName(e.Type);
            if((et.Equals("SKLightning",StringComparison.OrdinalIgnoreCase)||et.Equals("DustWave",StringComparison.OrdinalIgnoreCase))&&e.Amount>=0f)lightningClouds=true;
        }
        if(fan&&smallFanAsset==null)smallFanAsset=LoadRawDecorationAsset(root,"smallfan","SpinningFan/AdjustableFan");
        if(turb&&hugeTurbineAsset==null)hugeTurbineAsset=LoadRawDecorationAsset(root,"hugeturbine","SpinningFan/HugeTurbine");
        if(lobe&&brainMatterAsset==null)brainMatterAsset=LoadRawDecorationAsset(root,"brainmatter","LobeTree/BrainMold");
        if(aether&&aetherRainbowAsset==null)aetherRainbowAsset=LoadUnityResourceDecorationAsset(root,"Rainbow","AetherRainbow");
        if((urban||mudPit||lightningClouds)&&cloudTextureAsset==null)cloudTextureAsset=LoadUnityResourceDecorationAsset(root,"cloudsTexture",urban?"UrbanLife":mudPit?"MudPit/MudDecal":"SKLightning/DustWave");
    }

    private bool DrawRawDecorationSprite(CommandList cl,RawDecorationAsset a,Vector2 world,float width,float height,float rotationDeg,Vector4 color,float camX,float camY,int W,int H)
    {
        if(a?.Set==null||a.View==null||spriteDrawCursor>=SpriteDrawSlots)return false;
        float ang=-rotationDeg*MathF.PI/180f,cs=MathF.Cos(ang),sn=MathF.Sin(ang),hw=width*.5f,hh=height*.5f;
        Vector2 R(Vector2 q)=>new Vector2(q.X*cs-q.Y*sn,q.X*sn+q.Y*cs)+world;
        texQuadScratch[0]=new TexVertex(ToClip(R(new Vector2(-hw,hh)),camX,camY,W,H),new Vector2(0,1),color);
        texQuadScratch[1]=new TexVertex(ToClip(R(new Vector2(hw,hh)),camX,camY,W,H),new Vector2(1,1),color);
        texQuadScratch[2]=new TexVertex(ToClip(R(new Vector2(hw,-hh)),camX,camY,W,H),new Vector2(1,0),color);
        texQuadScratch[3]=new TexVertex(ToClip(R(new Vector2(-hw,-hh)),camX,camY,W,H),new Vector2(0,0),color);
        uint vs=(uint)(spriteDrawCursor++*4);cl.UpdateBuffer(texVb,vs*(uint)Marshal.SizeOf<TexVertex>(),texQuadScratch);cl.SetPipeline(texPipe);cl.SetVertexBuffer(0,texVb);cl.SetIndexBuffer(texIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,a.Set);cl.DrawIndexed(6,1,0,(int)vs,0);return true;
    }

    // Render-target LevelTexture rows are vertically opposite the final Futile screen surface in
    // the standalone D3D path. Normal post-LevelColor objects use ToClip(); DynamicLevelElement
    // writes into the encoded LevelTexture and therefore needs this Y inversion.
    private static Vector2 ToEncodedLevelClip(Vector2 w,float camX,float camY,int W,int H)
        =>new((w.X-camX)/Math.Max(1,W)*2f-1f,1f-(w.Y-camY)/Math.Max(1,H)*2f);

    private bool DrawBrainBallSemantic(CommandList cl,RawDecorationAsset a,Vector2 world,float width,float height,float rotationDeg,Vector4 color,float camX,float camY,int W,int H)
    {
        if(a?.Set==null||brainBallPipe==null||spriteDrawCursor>=SpriteDrawSlots)return false;
        float ang=-rotationDeg*MathF.PI/180f,cs=MathF.Cos(ang),sn=MathF.Sin(ang),hw=width*.5f,hh=height*.5f;
        Vector2 R(Vector2 q)=>new Vector2(q.X*cs-q.Y*sn,q.X*sn+q.Y*cs)+world;
        texQuadScratch[0]=new TexVertex(ToClip(R(new Vector2(-hw,hh)),camX,camY,W,H),new Vector2(0,1),color);
        texQuadScratch[1]=new TexVertex(ToClip(R(new Vector2(hw,hh)),camX,camY,W,H),new Vector2(1,1),color);
        texQuadScratch[2]=new TexVertex(ToClip(R(new Vector2(hw,-hh)),camX,camY,W,H),new Vector2(1,0),color);
        texQuadScratch[3]=new TexVertex(ToClip(R(new Vector2(-hw,-hh)),camX,camY,W,H),new Vector2(0,0),color);
        uint vs=(uint)(spriteDrawCursor++*4);cl.UpdateBuffer(texVb,vs*(uint)Marshal.SizeOf<TexVertex>(),texQuadScratch);cl.SetPipeline(brainBallPipe);cl.SetVertexBuffer(0,texVb);cl.SetIndexBuffer(texIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,a.Set);cl.DrawIndexed(6,1,0,(int)vs,0);return true;
    }

    // RoomCamera container order: Shadows is layer 0; levelGraphic/LevelColor is Foreground.
    // Render this before LevelColor so the room's encoded alpha/depth actually determines how
    // SpotLight appears, exactly like the game architecture.
    public bool RenderPreLevelShadows(CommandList cl,LevelDocument doc,int cam,int targetW,int targetH,IntegratedDevToolsState state,RuntimeAtmosphereLayer atmosphere,Texture levelTex,Texture liveGrab,Texture levelGrab,Texture paletteTex,TextureView noiseView,TextureView noise2View,byte[] paletteBytes,Framebuffer preLevelFramebuffer,int cameraBindingCacheKey=-1)
    {
        if(disposed||cl==null||doc==null||state==null)return false;
        float camX=0,camY=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);camX=runtimeCam.X;camY=runtimeCam.Y;}
        bool any=false;
        // Background/Midground Water shaders need LevelTex/Noise/Palette before the normal post-Level
        // placed-object pass establishes camera bindings. Bind the exact camera resources here;
        // Water shaders themselves use Neutral grab to avoid sampling the active PreLevel render target.
        GetCameraBindings(cameraBindingCacheKey>=0?cameraBindingCacheKey:cam,cam,levelTex,liveGrab,levelGrab,paletteTex,noiseView,noise2View??noiseView);

        // GameplayRippleGrab is evaluated before RoomCamera sprite containers consume
        // _GameplayRippleMask. In particular SaltFlake.rippleClip() runs in Shadows/Items/Foreground.
        // Build the camera-global gameplay mask first, then restore the real PreLevel framebuffer.
        if(preLevelFramebuffer!=null)any|=RenderGameplayRippleMaskPrepass(cl,doc,state,cam,camX,camY,targetW,targetH,atmosphere,preLevelFramebuffer);
        // Unsorted Background/Shadows systems: VoidSeaScene Background elements are emitted first,
        // then LocustSwarmConfig's LocustShadows in the same pre-Level camera stage.
        any|=RenderUnsortedPreLevelEffects(cl,doc,state,camX,camY,targetW,targetH,atmosphere,paletteBytes);

        // Room.Loaded creates RoomEffect.SunBlock -> new SunBlocker() before it loops
        // placedObjects. SunBlocker is a 1500x900 pixel sprite colored exactly
        // (1/255,0,0) in the same Shadows container. It therefore sits UNDER SpotLight.
        // For the canonical camera viewport it covers the whole target, so a framebuffer
        // clear is pixel-equivalent to the visible portion of that vanilla sprite.
        if(IntegratedDevToolsRuntime.GetEffect("SunBlock")!=null)
        {
            cl.ClearColorTarget(0,new RgbaFloat(1f/255f,0f,0f,1f));
            LightingDebugLog.ThrottleInterpolated("sunblock-mask",.75,"SUNBLOCK-MASK",$"ClearColorTarget submitted rgba=({1f/255f:0.######},0,0,1) target={targetW}x{targetH}");
            RuntimeObjectLog.WriteOnce("RENDER-EFFECT","SunBlock","RoomEffect","SunBlocker.cs","0.3.94 FORCED-LIVE exact SunBlocker Shadows mask: fullscreen visible coverage color=(1/255,0,0), inserted before placed-object SpotLight");
            any=true;
        }

        var projectorFx=IntegratedDevToolsRuntime.GetEffect("SuperStructureProjector");
        if(projectorFx!=null&&projectorFx.Amount>0f)
        {
            bool projectorDrew=RenderSuperStructureProjectorEffect(cl,doc,state,projectorFx.Amount,camX,camY,targetW,targetH,atmosphere);
            LightingDebugLog.ThrottleInterpolated("projector-prelevel-return",.75,"PROJECTOR-PRELEVEL",$"amount={projectorFx.Amount:0.###} RenderSuperStructureProjectorEffect returned={projectorDrew}");
            any|=projectorDrew;
        }
        var scanFx=IntegratedDevToolsRuntime.GetEffect("ProjectedScanLines");
        if(scanFx!=null&&scanFx.Amount>0f)any|=RenderProjectedScanLinesEffect(cl,doc,scanFx.Amount,camX,camY,targetW,targetH,atmosphere);

        // Watcher SaltFlake depth<0 owns a second sprite in RoomCamera "Shadows" using the
        // SaltFlakeShadow keyword variant. Keep it in the actual PreLevel/Shadows framebuffer so
        // LevelColor consumes the encoded red=1/255 mask exactly like the game.
        any|=RenderSaltShadows(cl,doc,state,camX,camY,targetW,targetH,atmosphere);

        if(ReferenceEquals(IntegratedDevToolsRuntime.State,state))
        {
            var spotLights=IntegratedDevToolsRuntime.GetObjects("SpotLight");
            for(int i=0;i<spotLights.Count;i++){var o=spotLights[i];if(PreviewObjectVisible(o)){RenderSpotLightPre(cl,o,camX,camY,targetW,targetH);any=true;}}
        }
        else if(state.Objects!=null)foreach(var o in state.Objects)if(PreviewObjectVisible(o)&&o!=null&&o.Type.Equals("SpotLight",StringComparison.OrdinalIgnoreCase))
        {
            RenderSpotLightPre(cl,o,camX,camY,targetW,targetH);any=true;
        }

        // StarMatrix.AddToContainer() uses RoomCamera "BackgroundShortcuts" (layer 1), which is
        // behind the Foreground LevelColor sprite (layer 5). Rendering ProjectedStars in the normal
        // post-Level placed-object pass made the exact black StarMatrix appear on top of the room
        // and was structurally unlike Rain World even when its math was correct. Draw it here after
        // Shadows (layer 0) but before LevelColor, matching RoomCamera container order.
        if(ReferenceEquals(IntegratedDevToolsRuntime.State,state))
        {
            var projectedStars=IntegratedDevToolsRuntime.GetObjects("ProjectedStars");
            for(int i=0;i<projectedStars.Count;i++){var o=projectedStars[i];if(PreviewObjectVisible(o)){RenderProjectedStars(cl,o,camX,camY,targetW,targetH,atmosphere);any=true;}}
        }
        else if(state.Objects!=null)foreach(var o in state.Objects)if(PreviewObjectVisible(o)&&o!=null&&o.Type.Equals("ProjectedStars",StringComparison.OrdinalIgnoreCase))
        {
            RenderProjectedStars(cl,o,camX,camY,targetW,targetH,atmosphere);any=true;
        }
        // RoomCamera container 2: placed-object WaterFall/Geyser children exist before puffs that
        // are dynamically appended by DustpuffSpawner/SandPuffSpawner. Draw those base Background
        // objects first, then the puffs. Midground is deliberately deferred until after Salt stalks.
        any|=RenderPreLevelWaterBackground(cl,doc,state,atmosphere,camX,camY,targetW,targetH,paletteBytes);
        any|=RenderDecorationBackgroundContainer(cl,doc,state,camX,camY,targetW,targetH,atmosphere,paletteBytes);
        return any;
    }

    private void RenderSpotLightPre(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H)
    {
        Vector2 q0=o.Pos,q1=o.Pos+ObjectHandle(o,0),q2=o.Pos+ObjectHandle(o,1),q3=o.Pos+ObjectHandle(o,2);
        float max=Math.Max(Math.Max(Vector2.Distance(q0,q1),Vector2.Distance(q1,q2)),Math.Max(Vector2.Distance(q2,q3),Vector2.Distance(q0,q3)));
        int div=Math.Clamp((int)MathF.Round(max/150f),1,20),vc=(div+1)*(div+1),ic=div*div*6;
        if(spotVertexCursor+(uint)vc>(uint)SpotVertexCapacity||spotIndexCursor+(uint)ic>(uint)SpotIndexCapacity){RuntimeObjectLog.WriteOnce("GPU-DRAW-LIMIT","SpotLight","SpotLight","Shadows","spot mesh arena exhausted");return;}
        if(!spotVertexScratchByDiv.TryGetValue(div,out var vv)){vv=new SpotVertex[vc];spotVertexScratchByDiv[div]=vv;}
        if(!spotIndexScratchByDiv.TryGetValue(div,out var ii)){ii=new ushort[ic];spotIndexScratchByDiv[div]=ii;}
        for(int i=0;i<=div;i++)for(int j=0;j<=div;j++)
        {
            Vector2 A1=Vector2.Lerp(q0,q1,j/(float)div),B2=Vector2.Lerp(q1,q2,i/(float)div),B1=Vector2.Lerp(q3,q2,j/(float)div),A2=Vector2.Lerp(q0,q3,i/(float)div);
            Vector2 p=LineIntersection(A1,B1,A2,B2);vv[j*(div+1)+i]=new SpotVertex(ToClip(p,camX,camY,W,H),new Vector2(i/(float)div,j/(float)div));
        }
        int z=0;for(int row=0;row<div;row++)for(int col=0;col<div;col++){ushort n1=(ushort)((row+1)*(div+1)+col),a=(ushort)(row*(div+1)+col),n2=(ushort)(row*(div+1)+col+1),c=(ushort)((row+1)*(div+1)+col+1);ii[z++]=a;ii[z++]=n2;ii[z++]=n1;ii[z++]=n2;ii[z++]=n1;ii[z++]=c;}
        uint vStart=spotVertexCursor,iStart=spotIndexCursor;cl.UpdateBuffer(spotVb,vStart*(uint)Marshal.SizeOf<SpotVertex>(),vv);cl.UpdateBuffer(spotIb,iStart*(uint)sizeof(ushort),ii);cl.SetPipeline(spotPipe);cl.SetVertexBuffer(0,spotVb);cl.SetIndexBuffer(spotIb,IndexFormat.UInt16);cl.DrawIndexed((uint)ic,1,iStart,(int)vStart,0);spotVertexCursor+=(uint)vc;spotIndexCursor+=(uint)ic;
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","SpotLight",o.DataClass,o.Representation,$"0.3.94 FORCED-LIVE SpotLight.cs exact QuadObjectData + GetIdealGridDiv + TriangleMesh.MakeGridMesh vertex/intersection topology; rendered after SunBlocker into the real per-camera pre-LevelColor GrabPass texture. VectorCircle loose ShaderLab is not embedded in Assembly-CSharp, so filled-circle AA edge semantic port remains until that shader is supplied; gridDiv={div}");
    }

    private static float LerpAndTick(float from,float to,float lerp,float tick)
    {
        float n=Lerp(from,to,lerp);return n>=to?Math.Max(n-tick,to):Math.Min(n+tick,to);
    }

    private IReadOnlyList<IntegratedDevToolsState.ObjectInstance> DynamicLevelObjects(IntegratedDevToolsState state)
    {
        if(state==null)return Array.Empty<IntegratedDevToolsState.ObjectInstance>();
        if(!ReferenceEquals(dynamicLevelObjectCacheState,state)||dynamicLevelObjectCacheRevision!=state.Revision||dynamicLevelObjectCacheCount!=state.Objects.Count)
        {
            dynamicLevelObjectCache.Clear();
            for(int i=0;i<state.Objects.Count;i++)
            {
                var o=state.Objects[i];if(o==null)continue;string t=o.Type??string.Empty;
                if(t.Equals("AdjustableFan",StringComparison.OrdinalIgnoreCase)||t.Equals("HugeTurbine",StringComparison.OrdinalIgnoreCase)||t.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase)||t.Equals("UrbanCandleHolder",StringComparison.OrdinalIgnoreCase))dynamicLevelObjectCache.Add(o);
            }
            dynamicLevelObjectCacheState=state;dynamicLevelObjectCacheRevision=state.Revision;dynamicLevelObjectCacheCount=state.Objects.Count;
        }
        return dynamicLevelObjectCache;
    }

    public bool HasDynamicLevelElements(IntegratedDevToolsState state)
    {
        if(state?.Objects==null)return false;
        return IntegratedDevToolsRuntime.HasObject("AdjustableFan")||IntegratedDevToolsRuntime.HasObject("HugeTurbine")||IntegratedDevToolsRuntime.HasObject("UrbanCandles")||IntegratedDevToolsRuntime.HasObject("UrbanCandleHolder")||IntegratedDevToolsRuntime.HasObject("TerrainGrassPatch");
    }

    public bool RenderDynamicLevelElements(CommandList cl,LevelDocument doc,int cam,int W,int H,IntegratedDevToolsState state,RuntimeAtmosphereLayer atmosphere,TextureView baseLevelView,TextureView noiseView,TextureView noise2View,Texture dynamicLevelTexture,Framebuffer dynamicLevelFramebuffer,Texture grassBaseTexture,TextureView grassBaseView,Framebuffer grassDepthFramebuffer,TextureView grassDepthView)
    {
        if(disposed||cl==null||doc==null||state?.Objects==null)return false;
        float camX=0,camY=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);camX=runtimeCam.X;camY=runtimeCam.Y;}
        bool any=false;
        // Preserve authored object-list draw order exactly. Only add a conservative camera cull to
        // the two bounded fan adapters; regrouping by type would change overlap order.
        foreach(var o in DynamicLevelObjects(state))if(PreviewObjectVisible(o))
        {
            if(o.Type.Equals("AdjustableFan",StringComparison.OrdinalIgnoreCase)){if(!DefinitelyOutsideCamera(o,camX,camY,W,H)){RenderSpinningFanEncoded(cl,o,camX,camY,W,H,atmosphere,baseLevelView,false);any=true;}}
            else if(o.Type.Equals("HugeTurbine",StringComparison.OrdinalIgnoreCase)){if(!DefinitelyOutsideCamera(o,camX,camY,W,H)){RenderSpinningFanEncoded(cl,o,camX,camY,W,H,atmosphere,baseLevelView,true);any=true;}}
            else if(o.Type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase)){dynamicCandlePartsScratch.Clear();foreach(var c in ParseUrbanCandles(o))CollectCandleDynamic(c,atmosphere,dynamicCandlePartsScratch);foreach(var p in dynamicCandlePartsScratch)DrawDynamicCandlePart(cl,p,camX,camY,W,H,atmosphere,baseLevelView,noiseView,noise2View);any|=dynamicCandlePartsScratch.Count>0;}
            else if(o.Type.Equals("UrbanCandleHolder",StringComparison.OrdinalIgnoreCase)){dynamicCandlePartsScratch.Clear();dynamicCandleDataScratch.Clear();BuildUrbanCandleHolder(o,atmosphere,dynamicCandlePartsScratch,dynamicCandleDataScratch);foreach(var p in dynamicCandlePartsScratch)DrawDynamicCandlePart(cl,p,camX,camY,W,H,atmosphere,baseLevelView,noiseView,noise2View);any|=dynamicCandlePartsScratch.Count>0;}
        }
        // Watcher.Grass is one room-global mesh even when multiple TerrainGrassPatch objects exist.
        // Run its DynamicLevelGrass mask once after the other dynamic-level contributors.
        any|=RenderTerrainGrassDynamicLevel(cl,doc,cam,W,H,state,atmosphere,baseLevelView,noise2View??noiseView,dynamicLevelTexture,dynamicLevelFramebuffer,grassBaseTexture,grassBaseView,grassDepthFramebuffer,grassDepthView);
        return any;
    }

    private void DrawDynamicCandlePart(CommandList cl,DynamicCandlePart part,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,TextureView baseLevelView,TextureView noiseView,TextureView noise2View)
    {
        if(candleDynPipe==null||candleDynLayout==null||baseLevelView==null||noiseView==null||candleDynDrawCursor>=candleDynGlobals.Length||spriteDrawCursor>=SpriteDrawSlots)return;
        float depth=Math.Clamp(part.Props.X,0,1);Vector2 center=ApplyUrbanCandleDepth(part.Pos,depth,camX,camY);float ang=-part.Rotation*MathF.PI/180f,cs=MathF.Cos(ang),sn=MathF.Sin(ang),hw=part.Width*.5f;
        // Candle/Pole custom DynamicLevel meshes are bottom-anchored; bowls use the normal centered quad.
        float bottom=part.Kind==1?-part.Height*.5f:0f,top=part.Kind==1?part.Height*.5f:part.Height;
        Vector2 R(float x,float y)=>new Vector2(x*cs-y*sn,x*sn+y*cs)+center;
        texQuadScratch[0]=new TexVertex(ToEncodedLevelClip(R(-hw,top),camX,camY,W,H),new Vector2(0,1),part.Props);
        texQuadScratch[1]=new TexVertex(ToEncodedLevelClip(R(hw,top),camX,camY,W,H),new Vector2(1,1),part.Props);
        texQuadScratch[2]=new TexVertex(ToEncodedLevelClip(R(hw,bottom),camX,camY,W,H),new Vector2(1,0),part.Props);
        texQuadScratch[3]=new TexVertex(ToEncodedLevelClip(R(-hw,bottom),camX,camY,W,H),new Vector2(0,0),part.Props);
        int slot=candleDynDrawCursor++;if(candleDynGlobals[slot]==null)candleDynGlobals[slot]=f.CreateBuffer(new BufferDescription(16,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        candleDynGlobalsScratch[0]=part.Kind;candleDynGlobalsScratch[1]=(float)(atmosphere?.RuntimeTime??0);candleDynGlobalsScratch[2]=W;candleDynGlobalsScratch[3]=H;cl.UpdateBuffer(candleDynGlobals[slot],0,candleDynGlobalsScratch);
        TextureView n2=noise2View??noiseView;var variants=candleDynSetVariants[slot]??=new List<CandleDynSetSlot>(2);CandleDynSetSlot sc=null;for(int vi=0;vi<variants.Count;vi++)if(variants[vi].Matches(baseLevelView,noiseView,n2)){sc=variants[vi];break;}if(sc==null){sc=new CandleDynSetSlot();sc.Set=f.CreateResourceSet(new ResourceSetDescription(candleDynLayout,candleDynGlobals[slot],baseLevelView,noiseView,n2,gd.PointSampler,gd.LinearSampler));sc.SetKey(baseLevelView,noiseView,n2);variants.Add(sc);}
        uint vs=(uint)(spriteDrawCursor++*4);cl.UpdateBuffer(texVb,vs*(uint)Marshal.SizeOf<TexVertex>(),texQuadScratch);cl.SetPipeline(candleDynPipe);cl.SetVertexBuffer(0,texVb);cl.SetIndexBuffer(texIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,sc.Set);cl.DrawIndexed(6,1,0,(int)vs,0);
    }

    private void RenderSpinningFanEncoded(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,TextureView baseLevelView,bool huge)
    {
        RawDecorationAsset asset=huge?hugeTurbineAsset:smallFanAsset;if(asset==null||asset.Set==null)return;
        if(!fanStates.TryGetValue(o,out var st)){st=new FanRuntimeState{Rng=(uint)(Math.Abs(HashCode.Combine(o.Pos.X,o.Pos.Y,o.Type))|1)};fanStates[o]=st;}
        if(!st.Init){st.Init=true;st.Rotation=Next01(ref st.Rng)*360f;}
        double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now-1.0/40.0;double ticks=Math.Max(0,now-st.LastTime)*40+st.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);st.Carry=ticks-Math.Floor(ticks);st.LastTime=now;
        float speedData=Math.Clamp(FieldFloat(o,"speed",.4f),0,1),to=Lerp(-10,10,speedData);
        for(int i=0;i<steps;i++){st.Speed=LerpAndTick(st.Speed,to,.035f,.0008f);st.Rotation+=st.Speed*.1f;}
        float scale=huge?25.6f:6.4f*Lerp(.25f,1.75f,Math.Clamp(FieldFloat(o,"scale",.5f),0,1));
        float worldSize=scale*16f,depth=Math.Clamp(FieldFloat(o,"depth",1),0,1);
        int depthOffset=(int)MathF.Floor(depth*30f);
        float depthProperty=(depthOffset+30f)/60f; // DynamicLevelElement.setDepthOffset -> MaskSource vertexColor[1]
        float ang=-st.Rotation*MathF.PI/180f,cs=MathF.Cos(ang),sn=MathF.Sin(ang),hw=worldSize*.5f,hh=worldSize*.5f;
        Vector2 R(Vector2 q)=>new Vector2(q.X*cs-q.Y*sn,q.X*sn+q.Y*cs)+o.Pos;Vector4 enc=new(0,depthProperty,0,1);
        texQuadScratch[0]=new TexVertex(ToEncodedLevelClip(R(new Vector2(-hw,hh)),camX,camY,W,H),new Vector2(0,1),enc);
        texQuadScratch[1]=new TexVertex(ToEncodedLevelClip(R(new Vector2(hw,hh)),camX,camY,W,H),new Vector2(1,1),enc);
        texQuadScratch[2]=new TexVertex(ToEncodedLevelClip(R(new Vector2(hw,-hh)),camX,camY,W,H),new Vector2(1,0),enc);
        texQuadScratch[3]=new TexVertex(ToEncodedLevelClip(R(new Vector2(-hw,-hh)),camX,camY,W,H),new Vector2(0,0),enc);
        if(spriteDrawCursor>=SpriteDrawSlots||baseLevelView==null||dynLevelLayout==null)return;
        var key=(asset.View,baseLevelView);if(!dynLevelSets.TryGetValue(key,out var dynSet)){dynSet=f.CreateResourceSet(new ResourceSetDescription(dynLevelLayout,asset.View,baseLevelView,gd.PointSampler));dynLevelSets[key]=dynSet;}
        uint vs=(uint)(spriteDrawCursor++*4);cl.UpdateBuffer(texVb,vs*(uint)Marshal.SizeOf<TexVertex>(),texQuadScratch);cl.SetPipeline(dynLevelPipe);cl.SetVertexBuffer(0,texVb);cl.SetIndexBuffer(texIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,dynSet);cl.DrawIndexed(6,1,0,(int)vs,0);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER-DYNAMIC-LEVEL",o.Type,o.DataClass,o.Representation,$"0.3.96 DynamicLevelElement real depth occupancy: source depth + floor(data.depth*30) is compared against original LevelTexture depth per pixel; farther fan pixels are discarded instead of merely recolored; rotation={st.Rotation:0.###}; speed={st.Speed:0.###}; depthOffset={depthOffset}; scale={scale:0.###}");
    }

    private void RenderSpinningFanExact(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,bool huge)
    {
        RawDecorationAsset asset=huge?hugeTurbineAsset:smallFanAsset;if(asset==null)return;
        if(!fanStates.TryGetValue(o,out var st)){st=new FanRuntimeState{Rng=(uint)(Math.Abs(HashCode.Combine(o.Pos.X,o.Pos.Y,o.Type))|1)};fanStates[o]=st;}
        if(!st.Init){st.Init=true;st.Rotation=Next01(ref st.Rng)*360f;}
        double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now-1.0/40.0;double ticks=Math.Max(0,now-st.LastTime)*40+st.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);st.Carry=ticks-Math.Floor(ticks);st.LastTime=now;
        float speedData=Math.Clamp(FieldFloat(o,"speed",.4f),0,1),to=Lerp(-10,10,speedData);
        for(int i=0;i<steps;i++){st.Speed=LerpAndTick(st.Speed,to,.035f,.0008f);st.Rotation+=st.Speed*.1f;}
        float scale=huge?25.6f:6.4f*Lerp(.25f,1.75f,Math.Clamp(FieldFloat(o,"scale",.5f),0,1));float depth=Math.Clamp(FieldFloat(o,"depth",1),0,1);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER",o.Type,o.DataClass,o.Representation,$"0.3.93 SpinningFan is rendered in encoded DynamicLevelElement pass before LevelColor; speed/rotation/scale live; scale={scale:0.###}; depthOffset=floor(depth*30)={MathF.Floor(depth*30)}");
    }

    private static int TerrainAt(LevelDocument doc,int tx,int wy)
    {
        return RainWorldRoomSpace.RuntimeTerrainAt(doc,tx,wy);
    }
    private static bool TerrainSolidOrSlope(int t)=>t==1||t==2||t==3||t==4||t==5;
    private static bool TileAnySolid(LevelDocument doc,int tx,int wy)=>TerrainAt(doc,tx,wy)==1;
    private static Vector2 GooCeilingPoint(LevelDocument doc,int tx,int wy,int terrain,float frac)
    {
        Vector2 baseP=new(tx*20f,wy*20f);frac=Math.Clamp(frac,0,1);if(terrain==1)return baseP+new Vector2(frac*20,0);
        bool left=TileAnySolid(doc,tx-1,wy),right=TileAnySolid(doc,tx+1,wy),below=TileAnySolid(doc,tx,wy-1),above=TileAnySolid(doc,tx,wy+1);bool upRight=(left&&below),downLeft=(right&&above);
        return (upRight||downLeft)?baseP+Vector2.Lerp(new Vector2(0,20),new Vector2(20,0),frac):baseP+Vector2.Lerp(Vector2.Zero,new Vector2(20,20),frac);
    }
    private static bool GooTailSolid(LevelDocument doc,Vector2 p)=>WorldSolid(doc,p);
    private static int GooTerrainFingerprint(LevelDocument doc,Vector2 pos,float rad)
    {
        unchecked{int h=17,cx=(int)MathF.Floor(pos.X/20f),cy=(int)MathF.Floor(pos.Y/20f),rr=(int)MathF.Ceiling(rad/20f)+2;for(int y=cy-rr;y<=cy+rr;y++)for(int x=cx-rr;x<=cx+rr;x++)h=h*31+TerrainAt(doc,x,y);return h;}
    }

    private void RenderGooDripsExact(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        float rad=Math.Max(0,o.Handle.Length());if(rad<.001f)rad=Math.Max(0,new Vector2(FieldFloat(o,"handlePos.x"),FieldFloat(o,"handlePos.y",100)).Length());float frequency=Math.Clamp(FieldFloat(o,"frequency",.5f),0,1);
        if(!gooStates.TryGetValue(o,out var st)){st=new GooSourceRuntime{Rng=(uint)(Math.Abs(HashCode.Combine(o.Pos.X,o.Pos.Y))|1)};gooStates[o]=st;}
        int terrainRevision=GooTerrainFingerprint(doc,o.Pos,rad);if(st.TerrainRevision!=terrainRevision||Vector2.DistanceSquared(st.Pos,o.Pos)>.01f||Math.Abs(st.Rad-rad)>.01f)
        {
            st.Tiles.Clear();st.TerrainRevision=terrainRevision;st.Pos=o.Pos;st.Rad=rad;int cx=(int)MathF.Floor(o.Pos.X/20f),cy=(int)MathF.Floor(o.Pos.Y/20f),rr=(int)MathF.Ceiling(rad/20f)+2;
            for(int y=cy-rr;y<=cy+rr;y++)for(int x=cx-rr;x<=cx+rr;x++){int t=TerrainAt(doc,x,y);Vector2 mid=new(x*20+10,y*20+10);if(Vector2.Distance(o.Pos,mid)<rad&&TerrainSolidOrSlope(t)&&!TileAnySolid(doc,x,y-1))st.Tiles.Add((x,y,t));}
        }
        double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now-1.0/40.0;double ticks=Math.Max(0,now-st.LastTime)*40+st.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);st.Carry=ticks-Math.Floor(ticks);st.LastTime=now;
        for(int step=0;step<steps;step++)
        {
            int tileCount=st.Tiles.Count;for(int n=0;n<tileCount;n++)if(Next01(ref st.Rng)<frequency*.02f&&tileCount>0){var t=st.Tiles[(int)(Next01(ref st.Rng)*tileCount)%tileCount];Vector2 p=GooCeilingPoint(doc,t.x,t.y,t.terrain,Next01(ref st.Rng));st.Drops.Add(new GooDropRuntime{Pos=p,LastPos=p,Tail=p,LastTail=p,Length=Rand(ref st.Rng,20,80),Attached=40+(int)(Next01(ref st.Rng)*100),Sway=(int)(Next01(ref st.Rng)*10000)});if(st.Drops.Count>512)st.Drops.RemoveAt(0);}
            for(int i=st.Drops.Count-1;i>=0;i--){var d=st.Drops[i];d.LastTail=d.Tail;d.LastPos=d.Pos;d.Pos+=d.Vel;d.Sway++;d.Attached--;if(d.Attached>=0){d.Vel=(d.Tail+new Vector2(0,-d.Length)-d.Pos)*new Vector2(.2f,.04f);if(d.Attached==0)d.Length=Vector2.Distance(d.Pos,d.Tail);}else{d.Vel.Y-=1;d.Tail=d.Pos+new Vector2(0,d.Length);d.Length=Lerp(d.Length,2+d.Vel.Length()*3,.25f);if((GooTailSolid(doc,d.Tail)&&d.Attached<-5)||d.Tail.Y<-100){st.Drops.RemoveAt(i);continue;}}}
        }
        Vector4 black=PalettePixel(paletteBytes,0,7);var verts=new List<ColorVertex>();var inds=new List<ushort>();foreach(var d in st.Drops){Vector2 head=d.Pos+new Vector2(MathF.Cos(d.Sway/40f*MathF.PI)*.5f,0),tail=d.Tail;float x=1+InverseLerp(40,10,Vector2.Distance(head,tail));AddQuad(verts,inds,head+new Vector2(x,0),head-new Vector2(x,0),tail-new Vector2(x*.5f,0),tail+new Vector2(x*.5f,0),black,camX,camY,W,H);}DrawShapes(cl,verts,inds);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","GooDrips",o.DataClass,o.Representation,$"0.3.92 FORCED-LIVE GooDripSource.FindCeilingTiles + frequency*.02 per eligible tile/tick + slope GetCeilingPoint + GooDrip 40Hz attachment/gravity/length/sway mesh; frequency={frequency:0.###}; radius={rad:0.###}; ceilingTiles={st.Tiles.Count}");
    }

    private static List<float> ParseFloatPipe(string s,float fallback)
    {
        var r=new List<float>();foreach(string p in (s??"").Split(new[]{'|'},StringSplitOptions.RemoveEmptyEntries))if(float.TryParse(p.Trim(),NumberStyles.Any,CultureInfo.InvariantCulture,out float v))r.Add(v);if(r.Count==0)r.Add(fallback);return r;
    }
    private static List<Vector4> ParseExtraPipe(string s)
    {
        var r=new List<Vector4>();foreach(string p in (s??"").Split(new[]{'|'},StringSplitOptions.RemoveEmptyEntries)){var a=p.Split('v');float F(int i)=>i<a.Length&&float.TryParse(a[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:0;r.Add(new Vector4(F(0),F(1),F(2),F(3)));}if(r.Count==0)r.Add(Vector4.Zero);return r;
    }
    private static float PolylineLength(List<FloatingPoint> p){float n=0;for(int i=1;i<p.Count;i++)n+=Vector2.Distance(p[i-1].Pos,p[i].Pos);return n;}
    private static FloatingPoint SampleFloatingPoint(List<FloatingPoint> pts,float distance)
    {
        if(pts.Count==0)return new FloatingPoint();if(pts.Count==1)return pts[0];float rem=distance;for(int i=1;i<pts.Count;i++){float d=Vector2.Distance(pts[i-1].Pos,pts[i].Pos);if(rem<=d||i==pts.Count-1){float t=d<=.0001f?0:Math.Clamp(rem/d,0,1);return new FloatingPoint{Pos=Vector2.Lerp(pts[i-1].Pos,pts[i].Pos,t),OffsetAmount=Lerp(pts[i-1].OffsetAmount,pts[i].OffsetAmount,t),DepthOffset=Lerp(pts[i-1].DepthOffset,pts[i].DepthOffset,t),ScaleOffset=Lerp(pts[i-1].ScaleOffset,pts[i].ScaleOffset,t),Extra=Vector4.Lerp(pts[i-1].Extra,pts[i].Extra,t)};}rem-=d;}return pts[^1];
    }

    private void RenderFloatingDebrisExact(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        int count=Math.Clamp((int)MathF.Round(FieldFloat(o,"numberOfFloaters",6)),0,256),seed=(int)MathF.Round(FieldFloat(o,"seed",0));float near=FieldFloat(o,"depthNear",0),far=FieldFloat(o,"depthFar",30),smin=FieldFloat(o,"scaleMinimum",.25f),smax=FieldFloat(o,"scaleMaximum",.5f),movement=FieldFloat(o,"movement",.5f);string type=FieldString(o,"type","Test Squares");
        var xs=ParseFloatPipe(FieldString(o,"controlPointPosX","-50"),-50);var ys=ParseFloatPipe(FieldString(o,"controlPointPosY","50"),50);var offs=ParseFloatPipe(FieldString(o,"controlPointOffsetAmount",".5"),.5f);var deps=ParseFloatPipe(FieldString(o,"controlPointDepthOffset","0"),0);var scs=ParseFloatPipe(FieldString(o,"controlPointScaleOffset","0"),0);var extras=ParseExtraPipe(FieldString(o,"controlPointExtraOffset","0v0v0v0"));int pc=new[]{xs.Count,ys.Count,offs.Count,deps.Count,scs.Count,extras.Count}.Max();
        var points=new List<FloatingPoint>();for(int i=0;i<pc;i++)points.Add(new FloatingPoint{Pos=o.Pos+new Vector2(xs[Math.Min(i,xs.Count-1)],ys[Math.Min(i,ys.Count-1)]),OffsetAmount=offs[Math.Min(i,offs.Count-1)]*150f,DepthOffset=deps[Math.Min(i,deps.Count-1)],ScaleOffset=scs[Math.Min(i,scs.Count-1)],Extra=extras[Math.Min(i,extras.Count-1)]});
        var sigHash=new HashCode();sigHash.Add(seed);sigHash.Add(count);sigHash.Add(near);sigHash.Add(far);sigHash.Add(smin);sigHash.Add(smax);sigHash.Add(type);sigHash.Add(string.Join("|",xs));sigHash.Add(string.Join("|",ys));sigHash.Add(string.Join("|",offs));sigHash.Add(string.Join("|",deps));sigHash.Add(string.Join("|",scs));int sig=sigHash.ToHashCode();if(!floatingStates.TryGetValue(o,out var st)){st=new FloatingRuntime();floatingStates[o]=st;}if(st.Signature!=sig){st.Signature=sig;st.Floaters.Clear();uint rng=(uint)(Math.Abs(seed)|1);float len=PolylineLength(points),step=len/Math.Max(count-1,.0001f)-.001f;for(int i=0;i<count;i++){var cp=SampleFloatingPoint(points,Math.Max(0,i*step));var fl=new FloaterRuntime{RandomOffset=new Vector2(Next01(ref rng),Next01(ref rng))*2-Vector2.One,OrigPos=cp.Pos,OffsetAmount=cp.OffsetAmount,DepthOffset=cp.DepthOffset,ScaleOffset=cp.ScaleOffset,Extra=cp.Extra,Depth=Lerp(near,far,Next01(ref rng))/30f,Scale=Lerp(smin,smax,Next01(ref rng))};fl.PreMovementPos=fl.OrigPos+fl.RandomOffset*fl.OffsetAmount;st.Floaters.Add(fl);}}
        double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now;float dt=(float)Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;st.Time+=dt*2f;
        if(type.Equals("Test Squares",StringComparison.OrdinalIgnoreCase))foreach(var fl in st.Floaters){Vector2 p=fl.PreMovementPos+Vector2.UnitY*((MathF.Sin(st.Time+fl.RandomOffset.X*MathF.PI*2)*fl.RandomOffset.Y*10+MathF.Sin(st.Time+fl.OrigPos.X/20)*10)*(1-fl.Depth)*movement);float scale=Math.Clamp(10*(fl.Scale-fl.ScaleOffset),0,99999),d=Math.Clamp(fl.Depth+fl.DepthOffset,0,1);DrawFairyCustomDepthSprite(cl,"Futile_White",p,scale,scale,0,new Vector4(d,d,d,1-d),.5f,.5f,camX,camY,W,H);}
        else RuntimeObjectLog.WriteOnceInterpolated("FLOATING-DEBRIS-SUBTYPE",type,"FloatingDebrisData","FloatingDebris",$"0.3.92 core seeded/control-point/movement runtime is live, but subtype '{type}' has its own Watcher shader/asset class and is not faked as Test Squares");
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","FloatingDebris",o.DataClass,o.Representation,$"0.3.92 FORCED-LIVE FloatingDebris seeded distribution + exact control-point position/scatter*radius(150)/depth/scale/extra interpolation + movement formula; type={type}; floaters={count}; Test Squares uses CustomDepth; specialized subtype shaders remain explicit per-type dependencies");
    }

    private static Vector2 PomTileMiddle(Vector2 p)
    {
        int tx=(int)MathF.Floor(p.X/20f),ty=(int)MathF.Floor(p.Y/20f);return new Vector2(tx*20f+10f,ty*20f+10f);
    }
    // Pomegranate.CosmeticStalk.Initialize wall attachment, including the intentionally
    // tangential wallStickDirection values used by the long-mesh end caps.
    private static Vector2 FindWallSnap(LevelDocument doc,Vector2 p,bool first,out Vector2? dir)
    {
        dir=null;Vector2 pr=p+new Vector2(10,0),pu=p+new Vector2(0,10),pd=p+new Vector2(0,-10),pl=p+new Vector2(-10,0);
        bool r=WorldSolid(doc,pr),u=WorldSolid(doc,pu),d=WorldSolid(doc,pd),l=WorldSolid(doc,pl);
        if(r&&!l){dir=first?new Vector2(0,1):new Vector2(0,-1);p.X=PomTileMiddle(pr).X-10f;}
        else if(u&&!d){dir=first?new Vector2(-1,0):new Vector2(1,0);p.Y=PomTileMiddle(pu).Y-10f;}
        else if(d&&!u){dir=first?new Vector2(1,0):new Vector2(-1,0);p.Y=PomTileMiddle(pd).Y+10f;}
        else if(l&&!r){dir=first?new Vector2(0,-1):new Vector2(0,1);p.X=PomTileMiddle(pl).X+10f;}
        return p;
    }
    private static int PomSignature(Vector2 a,Vector2 b)=>HashCode.Combine(
        BitConverter.SingleToInt32Bits(a.X),BitConverter.SingleToInt32Bits(a.Y),
        BitConverter.SingleToInt32Bits(b.X),BitConverter.SingleToInt32Bits(b.Y));
    private void InitPom(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,PomRuntime st)
    {
        st.LastTime=-1;st.Carry=0;
        Vector2 h=o.Handle;if(h.LengthSquared()<.0001f)h=new(FieldFloat(o,"handlePos.x"),FieldFloat(o,"handlePos.y",100));
        st.A=FindWallSnap(doc,o.Pos,true,out st.WallA);st.B=FindWallSnap(doc,o.Pos+h,false,out st.WallB);
        float dist=Vector2.Distance(st.A,st.B);st.RopeLength=Math.Max(30,Math.Abs(dist)*.75f-10);int n=Math.Max(6,(int)(st.RopeLength/5f));st.ConnRad=st.RopeLength/MathF.Pow(n,1.1f);
        st.Segs=new PomSeg[n];for(int i=0;i<n;i++){Vector2 q=Vector2.Lerp(st.A,st.B,i/(float)(n-1));st.Segs[i]=new PomSeg{Pos=q,LastPos=q};}
        // Vanilla seeds with (room.index + x)*(room.index + y). Standalone Preview has no
        // AbstractRoom index, so index=0 is the exact room-index-zero branch and stays stable.
        st.Rng=(uint)(Math.Abs((int)(o.Pos.X*o.Pos.Y))|1);
        int cosmeticSlots=Math.Max(0,n/2-2);st.Protrusions.Clear();for(int i=0;i<cosmeticSlots;i++)st.Protrusions.Add((Rand(ref st.Rng,-120f,120f),MathF.Pow(Next01(ref st.Rng),.125f)));
        st.Proto=new float[cosmeticSlots];int upper=Math.Max(2,n/12);int protoCount=1+(int)(Next01(ref st.Rng)*(upper-1));
        for(int i=0;i<protoCount&&st.Proto.Length>0;i++)
        {
            int pi=Math.Min(st.Proto.Length-1,(int)(Next01(ref st.Rng)*st.Proto.Length));float amount=(i>protoCount/6||!st.WallB.HasValue)?Rand(ref st.Rng,.7f,1f):1.1f;st.Proto[pi]=amount;
            if(Next01(ref st.Rng)<.4f&&pi>0&&pi<st.Proto.Length-1){int ni=pi+(Next01(ref st.Rng)<.5f?-1:1);st.Proto[ni]=amount*Rand(ref st.Rng,.75f,.9f);}
        }
    }
    private static void PomConnect(PomRuntime st,bool dir)
    {
        float mult=st.WallB.HasValue?1f:1.75f,ideal=st.ConnRad*mult;
        void Pair(PomSeg a,PomSeg b){Vector2 d=b.Pos-a.Pos;float m=d.Length();if(m<.0001f)return;Vector2 c=d/m*((m-ideal)*.75f);a.Pos+=c;a.Vel+=c;b.Pos-=c;b.Vel-=c;}
        if(st.Segs.Length<2)return;
        if(dir)
        {
            for(int i=0;i<st.Segs.Length;i++)
            {
                if(i==0){var a=st.Segs[0];Vector2 d=a.Pos-st.A;float m=d.Length();if(m>ideal&&m>.0001f){Vector2 c=d/m*(m-ideal);a.Pos-=c;a.Vel-=c;}}
                else Pair(st.Segs[i-1],st.Segs[i]);
                if(i==st.Segs.Length-1&&st.WallB.HasValue){var a=st.Segs[i];Vector2 d=a.Pos-st.B;float m=d.Length();if(m>ideal&&m>.0001f){Vector2 c=d/m*(m-ideal);a.Pos-=c;a.Vel-=c;}}
            }
        }
        else
        {
            for(int i=st.Segs.Length-1;i>=0;i--)
            {
                if(i==0){var a=st.Segs[0];Vector2 d=a.Pos-st.A;float m=d.Length();if(m>ideal&&m>.0001f){Vector2 c=d/m*(m-ideal);a.Pos-=c;a.Vel-=c;}}
                else Pair(st.Segs[i-1],st.Segs[i]);
                if(i==st.Segs.Length-1&&st.WallB.HasValue){var a=st.Segs[i];Vector2 d=a.Pos-st.B;float m=d.Length();if(m>ideal&&m>.0001f){Vector2 c=d/m*(m-ideal);a.Pos-=c;a.Vel-=c;}}
            }
        }
    }
    private static void PomTerrain(LevelDocument doc,PomSeg s)
    {
        // Source port of SharedPhysics.VerticalCollision -> HorizontalCollision for the Solid
        // terrain branch used by Pomegranate.Stalk (rad=3, goThroughFloors=true).  In particular
        // there is no bounce coefficient: only the velocity component normal to the hit is zeroed.
        const float rad=3f;Vector2 p=s.Pos,last=s.LastPos,v=s.Vel;
        int LastTX=(int)MathF.Floor(last.X/20f),LastTY=(int)MathF.Floor(last.Y/20f);bool lastSolid=TileAnySolid(doc,LastTX,LastTY);
        if(v.Y>0f)
        {
            int y1=(int)MathF.Floor((p.Y+rad+.01f)/20f),y2=(int)MathF.Floor((last.Y+rad)/20f);
            int x1=(int)MathF.Floor((p.X-rad+1f)/20f),x2=(int)MathF.Floor((p.X+rad-1f)/20f);bool hit=false;
            for(int y=y2;y<=y1&&!hit;y++)for(int x=x1;x<=x2&&!hit;x++)if(TileAnySolid(doc,x,y)&&!TileAnySolid(doc,x,y-1)&&(LastTY<y||lastSolid)){p.Y=y*20f-rad;v.Y=0f;hit=true;}
        }
        else if(v.Y<0f)
        {
            int y1=(int)MathF.Floor((p.Y-rad-.01f)/20f),y2=(int)MathF.Floor((last.Y-rad)/20f);
            int x1=(int)MathF.Floor((p.X-rad+1f)/20f),x2=(int)MathF.Floor((p.X+rad-1f)/20f);bool hit=false;
            for(int y=y2;y>=y1&&!hit;y--)for(int x=x1;x<=x2&&!hit;x++)if(TileAnySolid(doc,x,y)&&!TileAnySolid(doc,x,y+1)&&(LastTY>y||lastSolid)){p.Y=(y+1)*20f+rad;v.Y=0f;hit=true;}
        }
        if(v.X>0f)
        {
            int x1=(int)MathF.Floor((p.X+rad+.01f)/20f),x2=(int)MathF.Floor((last.X+rad)/20f);
            int y1=(int)MathF.Floor((p.Y+rad-1f)/20f),y2=(int)MathF.Floor((p.Y-rad+1f)/20f);bool hit=false;
            for(int x=x2;x<=x1&&!hit;x++)for(int y=y2;y<=y1&&!hit;y++)if(TileAnySolid(doc,x,y)&&!TileAnySolid(doc,x-1,y)&&(LastTX<x||lastSolid)){p.X=x*20f-rad;v.X=0f;hit=true;}
        }
        else if(v.X<0f)
        {
            int x1=(int)MathF.Floor((p.X-rad-.01f)/20f),x2=(int)MathF.Floor((last.X-rad)/20f);
            int y1=(int)MathF.Floor((p.Y+rad-1f)/20f),y2=(int)MathF.Floor((p.Y-rad+1f)/20f);bool hit=false;
            for(int x=x2;x>=x1&&!hit;x--)for(int y=y2;y<=y1&&!hit;y++)if(TileAnySolid(doc,x,y)&&!TileAnySolid(doc,x+1,y)&&(LastTX>x||lastSolid)){p.X=(x+1)*20f+rad;v.X=0f;hit=true;}
        }
        s.Pos=p;s.Vel=v;
    }

    private static Vector4 PomCosmeticColor(PomRuntime st,int index,int cap,int coloredPoints,bool shade,byte[] paletteBytes)
    {
        float num1=0f;float num2=Math.Max(1,cap/Math.Max(1,st.Segs.Length));float num3=index/num2,num4=coloredPoints/num2;
        for(int i=0;i<st.Proto.Length;i++)if(st.Proto[i]>1f)
        {
            float val=MathF.Abs(num3-(i+1)*2f)/Math.Max(.0001f,num4);
            float u=Math.Clamp((val-.5f)/1f,0f,1f);num1=Math.Clamp(Math.Max(num1,.25f*(1f-u)),0f,.25f);
        }
        // CosmeticStalk shellColor=(.18,.55,.11), then RGBToHSV/H+=.05/HSVToRGB.
        Vector4 shell=new(.11f,.55f,.172f,1f);Vector4 black=PalettePixel(paletteBytes,0,7),fog=PalettePixel(paletteBytes,1,7);
        if(shade)shell=Lerp(shell,Lerp(fog,Vector4.One,.9f),.25f);
        // room.Darkness*LightSourceExposure is unavailable as a standalone Room call; LevelColor
        // already applies authored room darkness to the frame. Do not double-darken here.
        return Lerp(black,shell,Lerp(.05f,1f,num1));
    }

    private static void AddRibbonGradient(List<ColorVertex> verts,List<ushort> inds,Vector2 a,Vector2 b,float wa,float wb,Vector4 ca,Vector4 cb,float camX,float camY,int W,int H)
    {
        Vector2 dir=SafeNormalize(b-a,Vector2.UnitY),perp=RwPerpendicular(dir);ushort n=(ushort)verts.Count;
        verts.Add(new ColorVertex(ToClip(a-perp*wa,camX,camY,W,H),ca));verts.Add(new ColorVertex(ToClip(a+perp*wa,camX,camY,W,H),ca));
        verts.Add(new ColorVertex(ToClip(b+perp*wb,camX,camY,W,H),cb));verts.Add(new ColorVertex(ToClip(b-perp*wb,camX,camY,W,H),cb));
        inds.Add(n);inds.Add((ushort)(n+1));inds.Add((ushort)(n+2));inds.Add(n);inds.Add((ushort)(n+2));inds.Add((ushort)(n+3));
    }

    // Pomegranate.Stalk.DrawSprites writes directly into TriangleMesh.MakeLongMesh(segCount,false,true).
    // Preserve that exact 4-vertices-per-segment topology, half-pixel position snapping and the
    // special wallStickDirection end-cap vectors instead of approximating the stalk as independent quads.
    private static void BuildPomLongMeshExact(PomRuntime st,Func<int,Vector2> drawPos,bool shade,byte[] paletteBytes,List<ColorVertex> verts,List<ushort> inds,float camX,float camY,int W,int H)
    {
        int n=st.Segs.Length;if(n<1)return;int baseVertex=verts.Count,cap=n*4;Vector2 previous=st.A;float previousWidth=4f;
        for(int i=0;i<n;i++)
        {
            float t=i/(float)Math.Max(1,n-1);float width=Lerp(4f,2f,i==n-1?0f:MathF.Pow(MathF.Max(0f,MathF.Sin(t*MathF.PI)),.125f));if(i==n-1)width=3f;
            Vector2 pos=drawPos(i);if(i==n-1&&st.WallB.HasValue)pos=st.B;pos=new Vector2(MathF.Floor(pos.X)+.5f,MathF.Floor(pos.Y)+.5f);
            Vector2 axis=previous-pos,perpA=RwPerpendicular(SafeNormalize(axis,Vector2.UnitY)),perpB=perpA;
            if(i==0&&st.WallA.HasValue)perpA=st.WallA.Value;if(i==n-1&&st.WallB.HasValue)perpB=st.WallB.Value;
            float wa=shade?.5f:previousWidth,wb=shade?.5f:width;
            Vector2 p0=previous-perpA*wa,p1=previous+perpA*wa,p2=pos-perpB*wb,p3=pos+perpB*wb;
            for(int k=0;k<4;k++){int ci=i*4+k;Vector4 c=PomCosmeticColor(st,ci,cap,20,shade,paletteBytes);Vector2 q=k==0?p0:k==1?p1:k==2?p2:p3;verts.Add(new ColorVertex(ToClip(q,camX,camY,W,H),c));}
            previous=pos;previousWidth=width;
        }
        // TriangleMesh.MakeLongMesh: four sliding triangles between every segment, then two end triangles.
        for(int i=0;i<n-1;i++){int q=baseVertex+i*4;for(int k=0;k<4;k++){inds.Add((ushort)(q+k));inds.Add((ushort)(q+k+1));inds.Add((ushort)(q+k+2));}}
        int e=baseVertex+(n-1)*4;inds.Add((ushort)e);inds.Add((ushort)(e+1));inds.Add((ushort)(e+2));inds.Add((ushort)(e+1));inds.Add((ushort)(e+2));inds.Add((ushort)(e+3));
    }
    private void RenderPomegranateVineExact(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        Vector2 h=o.Handle;if(h.LengthSquared()<.0001f)h=new(FieldFloat(o,"handlePos.x"),FieldFloat(o,"handlePos.y",100));int sig=PomSignature(o.Pos,o.Pos+h);if(!pomStates.TryGetValue(o,out var st)){st=new PomRuntime();pomStates[o]=st;}if(st.Signature!=sig){st.Signature=sig;InitPom(doc,o,st);}
        double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now-1.0/40.0;double ticks=Math.Max(0,now-st.LastTime)*40+st.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);st.Carry=ticks-Math.Floor(ticks);st.LastTime=now;
        for(int k=0;k<steps;k++)
        {
            PomConnect(st,true);PomConnect(st,false);
            for(int i=0;i<st.Segs.Length;i++){var q=st.Segs[i];float fruit=i%2==1||i/2>=st.Proto.Length?0:st.Proto[i/2];q.LastPos=q.Pos;q.Pos+=q.Vel;q.Vel*=.98f;q.Vel.Y-=.9f+fruit/4f;}
            PomConnect(st,false);PomConnect(st,true);for(int i=1;i<st.Segs.Length;i++)PomTerrain(doc,st.Segs[i]);
        }
        float interp=Math.Clamp((float)st.Carry,0f,1f);Vector2 DrawPos(int i)=>Vector2.Lerp(st.Segs[i].LastPos,st.Segs[i].Pos,interp);
        var v=new List<ColorVertex>();var ind=new List<ushort>();BuildPomLongMeshExact(st,DrawPos,false,paletteBytes,v,ind,camX,camY,W,H);BuildPomLongMeshExact(st,DrawPos,true,paletteBytes,v,ind,camX,camY,W,H);DrawShapes(cl,v,ind);
        for(int pi=0;pi<st.Protrusions.Count;pi++){int si=Math.Min(st.Segs.Length-1,pi*2+1);Vector2 pos=DrawPos(si);Vector2 prev=pi==0?DrawPos(0):DrawPos(Math.Max(0,(pi-1)*2+1));float ang=RwVecToDeg(pos-prev)+st.Protrusions[pi].angle;Vector2 sp=pos+DegVec(ang);Vector4 pc=PomCosmeticColor(st,(pi+1)*2,st.Segs.Length,5,false,paletteBytes);DrawFutileSprite(cl,"DangleFruit0A",sp,.1f+.4f*st.Protrusions[pi].amount,.5f*st.Protrusions[pi].amount,ang,pc,.5f,0,camX,camY,W,H);}
        for(int pi=0;pi<st.Proto.Length;pi++){float a=Math.Max(0,st.Proto[pi]);int si=Math.Min(st.Segs.Length-1,pi*2+1),ia=Math.Min(st.Segs.Length-1,pi*2),ib=Math.Min(st.Segs.Length-1,(pi+1)*2);float ang=RwVecToDeg(DrawPos(ib)-DrawPos(ia))-90f;float sx=.225f*MathF.Pow(a*2,1.5f),sy=.6f*a;Vector2 fp=DrawPos(si);Vector4 ca=PomCosmeticColor(st,pi*2+4,st.Segs.Length,5,false,paletteBytes),cc=PomCosmeticColor(st,pi*2,st.Segs.Length,5,false,paletteBytes),cb=PomCosmeticColor(st,pi*2+2,st.Segs.Length,5,true,paletteBytes);DrawFutileSprite(cl,"PomegranateA",fp,sx,sy,ang,ca,.5f,.5f,camX,camY,W,H);DrawFutileSprite(cl,"PomegranateC",fp,sx,sy,ang,cc,.5f,.5f,camX,camY,W,H);DrawFutileSprite(cl,"PomegranateB",fp,sx,sy,ang,cb,.5f,.5f,camX,camY,W,H);}
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","PomegranateVine",o.DataClass,o.Representation,$"0.3.95 FORCED-LIVE Pomegranate.CosmeticStalk: wall snap + source ConnectSegments order + radius-3 axis terrain collision + 40Hz interpolated draw + cosmetic shellColor HSV hue shift/palette GetColorAtLength for rope/protrusions/A-C-B proto sprites; segments={st.Segs.Length}. SubStalk branch and Unity room-index RNG remain pending standalone parity");
    }

    private static int LobeSignature(IntegratedDevToolsState.ObjectInstance o)=>HashCode.Combine((int)o.Pos.X,(int)o.Pos.Y,(int)FieldFloat(o,"handlePos.x"),(int)FieldFloat(o,"handlePos.y",100),(int)FieldFloat(o,"rootOffset.x"),(int)FieldFloat(o,"rootOffset.y"));
    private static Vector2 LobeOutward(LevelDocument doc,Vector2 a)
    {
        int cx=(int)MathF.Floor(a.X/20),cy=(int)MathF.Floor(a.Y/20);Vector2 n=Vector2.Zero;for(int y=-2;y<=2;y++)for(int x=-2;x<=2;x++){if(x==0&&y==0)continue;if(TileAnySolid(doc,cx+x,cy+y))n-=new Vector2(x,y)/(x*x+y*y);}return SafeNormalize(n,Vector2.UnitY);
    }
    private static Vector2 RotateDeg(Vector2 v,float deg){float a=deg*MathF.PI/180f,c=MathF.Cos(a),sn=MathF.Sin(a);return new Vector2(v.X*c-v.Y*sn,v.X*sn+v.Y*c);}
    private static Vector2? TerrainRay(LevelDocument doc,Vector2 a,Vector2 b)
    {
        float d=Vector2.Distance(a,b);if(d<.001f)return null;int n=Math.Max(1,(int)MathF.Ceiling(d/5f));Vector2 last=a;for(int i=1;i<=n;i++){Vector2 p=Vector2.Lerp(a,b,i/(float)n);if(WorldSolid(doc,p))return last;last=p;}return null;
    }
    private static float RandomDeviation(ref uint rng,float k)
    {
        float x=Next01(ref rng)*.5f;float sc=x*x*(3f-2f*x);return sc*2f*(Next01(ref rng)<.5f?1f:-1f);
    }
    private static void ResetLobeRope(LobeRuntime st,LobeRopeRuntime r)
    {
        Vector2 start=st.Chunks[Math.Clamp(r.ChunkIndex,0,st.Chunks.Length-1)].Pos+r.RelativeStart,end=r.End??st.Chunks[Math.Clamp(r.ChunkIndex,0,st.Chunks.Length-1)].Pos;
        for(int i=0;i<r.Segs.Length;i++){float t=i/(float)Math.Max(1,r.Segs.Length-1);Vector2 p=Vector2.Lerp(start,end,t);r.Segs[i].Pos=r.Segs[i].LastPos=p;r.Segs[i].Vel=Vector2.Zero;}
    }
    private static void LobeRopeConnectEnds(LobeRuntime st,LobeRopeRuntime r)
    {
        if(r.Segs.Length==0)return;var chunk=st.Chunks[Math.Clamp(r.ChunkIndex,0,st.Chunks.Length-1)];r.Segs[0].Pos=chunk.Pos+r.RelativeStart;r.Segs[0].Vel=chunk.Vel;if(r.End.HasValue){r.Segs[^1].Pos=r.End.Value;r.Segs[^1].Vel=Vector2.Zero;}
    }
    private static void LobeRopeConnectPair(LobeRopeRuntime r,int A,int B)
    {
        float b=r.IdealLength/Math.Max(1,r.Segs.Length-1)*.5f;Vector2 d=r.Segs[A].Pos-r.Segs[B].Pos;float m=d.Length();if(m<.0001f)return;float t=InverseLerp(0,b,m);Vector2 q=d/m*((b-m)*.5f*t);r.Segs[A].Pos+=q;r.Segs[A].Vel+=q;r.Segs[B].Pos-=q;r.Segs[B].Vel-=q;
    }
    private static void LobeRopeTerrain(LevelDocument doc,LobeRopeSeg q)
    {
        if(!WorldSolid(doc,q.Pos))return;if(!WorldSolid(doc,q.LastPos)){q.Pos=q.LastPos;q.Vel*=.6f;return;}for(int i=0;i<8&&WorldSolid(doc,q.Pos);i++)q.Pos+=Vector2.UnitY*2f;
    }
    private static void StepLobeRope(LevelDocument doc,LobeRuntime st,LobeRopeRuntime r)
    {
        if(r.DampingTimer>0){r.DampingTimer--;foreach(var q in r.Segs)q.Vel*=.7f;}
        for(int i=0;i<r.Segs.Length;i++){var q=r.Segs[i];q.Vel.Y-=.9f;q.LastPos=q.Pos;q.Pos+=q.Vel;q.Vel*=.999f;if(i>2)LobeRopeTerrain(doc,q);}
        LobeRopeConnectEnds(st,r);for(int i=r.Segs.Length-1;i>0;i--)LobeRopeConnectPair(r,i,i-1);LobeRopeConnectEnds(st,r);for(int i=1;i<r.Segs.Length;i++)LobeRopeConnectPair(r,i,i-1);LobeRopeConnectEnds(st,r);
    }
    private static void StepLobeDrip(LobeRuntime st,LobeDripRuntime ld)
    {
        if(ld?.Drop==null)return;var d=ld.Drop;var c=st.Chunks[Math.Clamp(ld.ChunkIndex,0,st.Chunks.Length-1)];d.LastTail=d.Tail;d.LastPos=d.Pos;d.Pos+=d.Vel;d.Sway++;d.Attached--;if(d.Attached>=0){d.Tail=c.Pos+ld.AttachmentOffset;d.Vel=(d.Tail+new Vector2(0,-d.Length)-d.Pos)*new Vector2(.2f,.04f)+c.Vel*.5f;if(d.Attached==0)d.Length=Vector2.Distance(d.Pos,d.Tail);}else{d.Vel.Y-=1;d.Tail=d.Pos+new Vector2(0,d.Length);d.Length=Lerp(d.Length,2+d.Vel.Length()*3,.25f);}
    }
    private void InitLobe(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,LobeRuntime st)
    {
        Vector2 handle=new(FieldFloat(o,"handlePos.x"),FieldFloat(o,"handlePos.y",100)),root=new(FieldFloat(o,"rootOffset.x"),FieldFloat(o,"rootOffset.y"));float rad=handle.Length();st.Center=o.Pos;st.TrunkStart=o.Pos+root;st.TrunkEnd=o.Pos+handle;float d=Vector2.Distance(st.TrunkStart,st.TrunkEnd);st.TrunkEndControl=st.TrunkEnd+SafeNormalize(handle,Vector2.UnitY)*d*.6f;st.TrunkStartControl=st.TrunkStart+LobeOutward(doc,st.TrunkStart)*d*.6f;st.Rng=(uint)(Math.Abs((int)(o.Pos.X+o.Pos.Y))|1);
        for(int i=0;i<st.Chunks.Length;i++){Vector2 p=st.Center+RandomUnit(ref st.Rng)*MathF.Sqrt(Next01(ref st.Rng))*rad;float rr=Rand(ref st.Rng,.3f,.5f)*rad;var c=st.Chunks[i];c.Pos=c.LastPos=p;c.Rad=rr;c.Mass=rr/10;c.Rotation=Next01(ref st.Rng)*360;}
        Vector2 perp=RwPerpendicular(handle);for(int it=0;it<100;it++)for(int i=0;i<st.Chunks.Length;i++){var a=st.Chunks[i];a.Pos=Vector2.Lerp(a.Pos,st.Center,.15f);a.Pos-=perp*Vector2.Dot(a.Pos-st.Center,perp)*.4f;for(int j=0;j<st.Chunks.Length;j++)if(i!=j){var b=st.Chunks[j];Vector2 dv=b.Pos-a.Pos;float m=dv.Length();if(m<.0001f)continue;float target=(a.Rad+b.Rad)/2,coef=m<target ? .15f : .01f;Vector2 push=dv/m*((m-target)*coef);a.Pos+=push;b.Pos-=push;}}
        Array.Sort(st.Chunks,(a,b)=>Vector2.Distance(b.Pos,st.Center).CompareTo(Vector2.Distance(a.Pos,st.Center)));Vector2 norm=SafeNormalize(st.Center-st.TrunkEnd,Vector2.UnitY),pp=RwPerpendicular(norm);float td=Math.Max(1,Vector2.Distance(st.Center,st.TrunkEnd));foreach(var c in st.Chunks){c.Target=c.Pos;Vector2 lhs=c.Target-st.Center;float n=MathF.Sqrt(MathF.Pow(Vector2.Dot(lhs,norm)*.3f,2)+MathF.Pow(Vector2.Dot(lhs,pp),2));c.Color=new Vector4(Math.Clamp((n+c.Rad)/td,0,1),c.Rad/50f,0,1);}
        st.Ropes.Clear();st.Drips.Clear();
        for(int i=0;i<10;i++)
        {
            int ci=Math.Min(st.Chunks.Length-1,(int)(Next01(ref st.Rng)*st.Chunks.Length));var chunk=st.Chunks[ci];Vector2 start=chunk.Pos+RandomUnit(ref st.Rng)*MathF.Sqrt(Next01(ref st.Rng))*st.Chunks[Math.Min(i,st.Chunks.Length-1)].Rad*.8f;Vector2 dir=RotateDeg(SafeNormalize(st.TrunkStart-start,Vector2.UnitY),Rand(ref st.Rng,-45,45));Vector2? hit=TerrainRay(doc,start,start+dir*500f);if(!hit.HasValue)continue;float dist=Vector2.Distance(start,hit.Value),len;Vector2? end;if(Next01(ref st.Rng)>=.2f){len=dist*Rand(ref st.Rng,.75f,1.25f);end=hit;}else{len=dist*Rand(ref st.Rng,.25f,.75f);end=null;}var r=new LobeRopeRuntime{ChunkIndex=ci,RelativeStart=start-chunk.Pos,End=end,IdealLength=len,DampingTimer=end.HasValue?80:0,Thickness=Math.Clamp(.5f+RandomDeviation(ref st.Rng,2f)*.25f,0,1)*2f};int sn=Math.Max(2,(int)(len/10f)+1);r.Segs=Enumerable.Range(0,sn).Select(_=>new LobeRopeSeg()).ToArray();ResetLobeRope(st,r);st.Ropes.Add(r);
        }
    }
    private void RenderLobeTreeExact(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        int sig=LobeSignature(o);if(!lobeStates.TryGetValue(o,out var st)){st=new LobeRuntime();lobeStates[o]=st;}if(st.Signature!=sig){st.Signature=sig;InitLobe(doc,o,st);}
        double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now-1.0/40.0;double ticks=Math.Max(0,now-st.LastTime)*40+st.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);st.Carry=ticks-Math.Floor(ticks);st.LastTime=now;
        for(int k=0;k<steps;k++)
        {
            st.LastCenterOffset=st.CenterOffset;st.CenterOffset=Vector2.Lerp(st.CenterOffset,st.Recoil,.05f);float rm=st.Recoil.Length();if(rm>0)st.Recoil=SafeNormalize(st.Recoil,Vector2.Zero)*Math.Max(0,rm-.05f);
            float mass=st.Chunks.Sum(c=>c.Mass),minX=st.Chunks[0].Pos.X,maxX=st.Chunks[0].Pos.X;
            foreach(var c in st.Chunks){c.LastPos=c.Pos;c.Pos+=c.Vel;Vector2 d=c.Target+st.LastCenterOffset-c.Pos;c.Pos+=d*.15f;c.Vel+=d*.15f;c.Vel*=.9f;st.CenterOffset-=d*(.35f*c.Mass)/Math.Max(.001f,mass);minX=Math.Min(minX,c.Pos.X-c.Rad+2);maxX=Math.Max(maxX,c.Pos.X+c.Rad-2);}
            foreach(var r in st.Ropes)StepLobeRope(doc,st,r);
            for(int di=st.Drips.Count-1;di>=0;di--){var ld=st.Drips[di];StepLobeDrip(st,ld);var d=ld.Drop;if((d.Attached<-5&&WorldSolid(doc,d.Tail))||d.Tail.Y<-100)st.Drips.RemoveAt(di);}
            float chance=1f-MathF.Pow(.9995f,MathF.Abs(minX-maxX));if(Next01(ref st.Rng)<chance)
            {
                float x=Rand(ref st.Rng,minX,maxX),fy=float.PositiveInfinity;int ci=-1;for(int i=0;i<st.Chunks.Length;i++){var c=st.Chunks[i];float dx=c.Pos.X-x,inside=c.Rad*c.Rad-dx*dx;if(inside<0)continue;float y=c.Pos.Y-MathF.Sqrt(inside);if(y<fy){fy=y;ci=i;}}
                if(ci>=0&&float.IsFinite(fy)){Vector2 q=new(x,fy+2);var d=new GooDropRuntime{Pos=q,LastPos=q,Tail=q,LastTail=q,Length=Rand(ref st.Rng,20,80),Attached=40+(int)(Next01(ref st.Rng)*100),Sway=(int)(Next01(ref st.Rng)*10000)};st.Drips.Add(new LobeDripRuntime{ChunkIndex=ci,AttachmentOffset=q-st.Chunks[ci].Pos,Drop=d});if(st.Drips.Count>128)st.Drips.RemoveAt(0);}
            }
        }

        // LobeTreeRope: source solver + Background long-mesh-equivalent ribbons.
        Vector4 ropeColor=PalettePixel(paletteBytes,11,1);var ropeVerts=new List<ColorVertex>();var ropeInds=new List<ushort>();foreach(var r in st.Ropes)for(int i=1;i<r.Segs.Length;i++)AddRibbon(ropeVerts,ropeInds,r.Segs[i-1].Pos,r.Segs[i].Pos,r.Thickness,r.Thickness,ropeColor,camX,camY,W,H);DrawShapes(cl,ropeVerts,ropeInds);

        // TriangleMesh.MakeLongMesh(20) exposes 40 cross-sections (80 vertices). Reproduce the
        // exact Bezier/profile samples, including the -20px extension of the first cross-section.
        var trunkVerts=new List<ColorVertex>();var trunkInds=new List<ushort>();Vector2 prevP=Vector2.Zero;float prevW=0;bool have=false;Vector4 trunkColor=ropeColor;trunkColor.W=1f;const int pairs=40;
        for(int pair=0;pair<pairs;pair++)
        {
            float f0=(pair*2f)/(pairs*2f-2f)*1.5f;Vector2 q,dir;float width;if(f0<1f){q=Cubic(st.TrunkStart,st.TrunkStartControl,st.TrunkEnd+st.CenterOffset,st.TrunkEndControl+st.CenterOffset,f0);dir=SafeNormalize(CubicDerivative(st.TrunkStart,st.TrunkStartControl,st.TrunkEnd+st.CenterOffset,st.TrunkEndControl+st.CenterOffset,f0),Vector2.UnitY);width=Lerp(20,12,MathF.Pow(Math.Max(0,f0),.5f));}else{float t=(f0-1)/.5f;q=Vector2.Lerp(st.TrunkEnd+st.CenterOffset,st.Center+st.CenterOffset,t);dir=SafeNormalize(st.Center-st.TrunkEnd,Vector2.UnitY);width=12+MathF.Pow(Math.Max(0,t),.3f)*20*MathF.Pow(Math.Max(0,1-t),.3f);}if(pair==0)q-=dir*20f;if(have)AddRibbon(trunkVerts,trunkInds,prevP,q,prevW,width,trunkColor,camX,camY,W,H);prevP=q;prevW=width;have=true;
        }
        DrawShapes(cl,trunkVerts,trunkInds);

        if(brainMatterAsset!=null)foreach(var c in st.Chunks){float bw=c.Rad*2.25f,bh=bw*brainMatterAsset.H/(float)Math.Max(1,brainMatterAsset.W);float shade=.72f+.28f*Math.Clamp(c.Color.X,0,1);Vector4 brownBase=Lerp(PalettePixel(paletteBytes,11,1),PalettePixel(paletteBytes,1,7),.18f);Vector4 ball=new Vector4(brownBase.X*shade,brownBase.Y*shade,brownBase.Z*shade,1f);DrawBrainBallSemantic(cl,brainMatterAsset,c.Pos,bw,bh,c.Rotation,ball,camX,camY,W,H);}

        Vector4 dripColor=PalettePixel(paletteBytes,7,1);var dv=new List<ColorVertex>();var di2=new List<ushort>();foreach(var ld in st.Drips){var d=ld.Drop;Vector2 head=d.Pos+new Vector2(MathF.Cos(d.Sway/40f*MathF.PI)*.5f,0),tail=d.Tail;float x=1+InverseLerp(40,10,Vector2.Distance(head,tail));AddQuad(dv,di2,head+new Vector2(x,0),head-new Vector2(x,0),tail-new Vector2(x*.5f,0),tail+new Vector2(x*.5f,0),dripColor,camX,camY,W,H);}DrawShapes(cl,dv,di2);

        RuntimeObjectLog.WriteOnceInterpolated("RENDER","LobeTree",o.DataClass,o.Representation,$"0.3.95 FORCED-LIVE LobeTree.Generate 15-body/rope/drip/trunk source port; BrainBall semantic radial silhouette now prevents raw brainmatter rectangles, while palette-backed brown fallback replaces shader-parameter RGB display; ropes={st.Ropes.Count}. Exact BrainBall/BrainStem pixel response still upgrades automatically when loose shader source is ported");
    }

}
