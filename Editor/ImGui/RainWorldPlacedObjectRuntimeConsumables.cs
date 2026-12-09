using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 DevTools Objects -> Consumable runtime preview.
// Source authority: DevInterface.ObjectsPage + Room.Loaded + each realized item's constructor,
// PlaceInRoom/Update and Graphics/InitiateSprites/DrawSprites in Assembly-CSharp.
// This is intentionally a realized/rest-state preview: player/session interactions (eating,
// throwing, arena chance rolls, save-state consumption) do not fire in the editor.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private static readonly HashSet<string> ConsumableTypes=new(StringComparer.OrdinalIgnoreCase)
    {
        "ReliableSpear","DataPearl","UniqueDataPearl","MoonCloak","DangleFruit","WaterNut","FlareBomb","PuffBall","GraffitiBomb","KarmaFlower","Mushroom","SlimeMold","CosmeticSlimeMold","CosmeticSlimeMold2","FlyLure","FirecrackerPlant","SporePlant","NeedleEgg","BubbleGrass","HangingPearls","Lantern","VultureMask","SeedCob","DeadSeedCob","Pomegranate","MultiplayerItem","DandelionPeach","RotFlyPaper","GooieDuck","LillyPuck","GlowWeed","RottenDangleFruit","RottenSeedCob"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct ConsumableVertex
    {
        public Vector2 Position;
        public Vector2 UV;
        public Vector2 ScreenUV;
        public Vector4 Color;
        public ConsumableVertex(Vector2 p,Vector2 uv,Vector2 suv,Vector4 c){Position=p;UV=uv;ScreenUV=suv;Color=c;}
    }

    private const int ConsumableVertexCapacity=32768;
    private const int ConsumableIndexCapacity=49152;
    private const string ConsumableHlsl=@"
Texture2D _SpriteTex:register(t0);
Texture2D _LevelTex:register(t1);
SamplerState _Linear:register(s0);
SamplerState _Point:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;o.c=v.c;return o;}
float4 PSMain(VO i):SV_Target
{
    float4 spr=_SpriteTex.Sample(_Linear,i.uv)*i.c;
    if(spr.a<=0.001)discard;
    uint W,H;_LevelTex.GetDimensions(W,H);float2 sz=max(float2((float)W,(float)H),float2(1.0,1.0));
    float2 tc=(floor(saturate(i.suv)*sz)+.5)/sz;tc=clamp(tc,.5/sz,1-.5/sz);
    float4 lev=_LevelTex.Sample(_Point,tc);
    // RVE/Drizzle LevelTexture: modulo-30 authored depth. User/runtime item is one layer
    // behind Layer 1 solids, but remains in front of authored Layer 2/3 background.
    bool air=(lev.a<=0.001)||(lev.r>=0.999&&lev.g>=0.999&&lev.b>=0.999);
    float raw=round(saturate(lev.r)*255.0);
    float depth=(raw>=255.0)?30.0:fmod(max(0.0,raw-1.0),30.0);
    if(!air&&depth<10.0)discard;
    return spr;
}";

    private Shader consumableVs,consumablePs;
    private ResourceLayout consumableLayout;
    private Pipeline consumablePipe;
    private DeviceBuffer consumableVb,consumableIb;
    private int consumableVertexCursor,consumableIndexCursor;
    private readonly Dictionary<(TextureView,TextureView),ResourceSet> consumableSets=new();

    private sealed class ConsumableRuntimeState
    {
        public Vector2 Pos,LastPos,Vel;
        public Vector2 Rotation=Vector2.UnitY,LastRotation=Vector2.UnitY;
        public Vector2 Root;
        public Vector2[] Segs=Array.Empty<Vector2>(),LastSegs=Array.Empty<Vector2>(),SegVels=Array.Empty<Vector2>();
        public Vector2[] Aux=Array.Empty<Vector2>();
        public Vector2[] ExtraPos=Array.Empty<Vector2>(),ExtraLast=Array.Empty<Vector2>(),ExtraVel=Array.Empty<Vector2>();
        public float[] Floats=Array.Empty<float>();
        public double LastTime=-1,Carry;
        public uint Rng=1;
        public bool Init,Attached,Captured;
        // Stateful source fields which are not safe to multiplex through Floats/Aux.
        public float Glimmer,LastGlimmer,GlimmerProg=1f,GlimmerSpeed;
        public float GlowCounter;
        public int GlimmerWait;
        // HangingPearlString realizes several independent Misc DataPearls.  Keep their source
        // glimmer state separate so the string does not pulse as one synthetic object.
        public float[] PearlGlimmer=Array.Empty<float>(),PearlLastGlimmer=Array.Empty<float>(),PearlProg=Array.Empty<float>(),PearlSpeed=Array.Empty<float>();
        public int[] PearlWait=Array.Empty<int>();
        public int SlimeStuckIndex;
        // Per-part metadata/directions for source procedural consumables (SlimeMold/KarmaFlower).
        public Vector2[] Meta=Array.Empty<Vector2>();
        public bool MaskKing;
        // MoreSlugcats.GooieDuck owns a wall-string rig which is not a body-part chain.
        public Vector2[] GooieStringGoals=Array.Empty<Vector2>();
        public float[] GooieStringSnap=Array.Empty<float>();
        public bool[] GooieStringFailed=Array.Empty<bool>(),GooieStringAnchorAtGoal=Array.Empty<bool>();
        public int[] GooieLegFrames=Array.Empty<int>();
        public float GooiePulserA,GooiePulserB;
        public Vector2 SecondaryPos,SecondaryLast,SecondaryVel;
        public int Signature;
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,ConsumableRuntimeState> consumableStates=new();

    private readonly struct PhysicalDef
    {
        public readonly float Rad,Mass,Air,Gravity,Bounce,Surface,Water,Buoyancy;
        public readonly int Collision;
        public PhysicalDef(float rad,float mass,float air,float grav,float bounce,float surface,int collision,float water,float buoyancy){Rad=rad;Mass=mass;Air=air;Gravity=grav;Bounce=bounce;Surface=surface;Collision=collision;Water=water;Buoyancy=buoyancy;}
    }

    private static PhysicalDef ConsumablePhysical(string t)
    {
        if(t.Equals("ReliableSpear",StringComparison.OrdinalIgnoreCase))return new(5,.07f,.999f,.9f,.4f,.4f,2,.98f,.4f);
        if(t.Equals("MoonCloak",StringComparison.OrdinalIgnoreCase))return new(8,.08f,.999f,.9f,.2f,.2f,1,.6f,1.1f);
        if(t.Equals("DataPearl",StringComparison.OrdinalIgnoreCase)||t.Equals("UniqueDataPearl",StringComparison.OrdinalIgnoreCase))return new(5,.07f,.999f,.9f,.4f,.4f,2,.98f,.4f);
        if(t.Equals("DangleFruit",StringComparison.OrdinalIgnoreCase)||t.Equals("RottenDangleFruit",StringComparison.OrdinalIgnoreCase))return new(8,.2f,.999f,.9f,.2f,.7f,1,.95f,1.1f);
        if(t.Equals("WaterNut",StringComparison.OrdinalIgnoreCase))return new(5,.07f,.999f,.9f,.4f,.4f,2,.98f,.4f);
        if(t.Equals("FlareBomb",StringComparison.OrdinalIgnoreCase))return new(5,.07f,.99f,.9f,.2f,.4f,2,.98f,.8f);
        if(t.Equals("PuffBall",StringComparison.OrdinalIgnoreCase))return new(7,.11f,.98f,.86f,.2f,.3f,2,.98f,1.8f);
        if(t.Equals("GraffitiBomb",StringComparison.OrdinalIgnoreCase))return new(7,.11f,.95f,.86f,.2f,.3f,2,.95f,1.8f);
        if(t.Equals("KarmaFlower",StringComparison.OrdinalIgnoreCase))return new(5,.05f,.93f,.6f,.2f,.7f,0,.95f,.9f);
        if(t.Equals("Mushroom",StringComparison.OrdinalIgnoreCase))return new(2,.05f,.998f,.9f,.2f,.7f,0,.95f,.9f);
        if(t.Equals("SlimeMold",StringComparison.OrdinalIgnoreCase))return new(5,.12f,.999f,.9f,.2f,.7f,1,.95f,1.1f);
        if(t.Equals("FlyLure",StringComparison.OrdinalIgnoreCase))return new(5,.07f,.991f,.9f,0,.3f,2,.92f,1.2f);
        if(t.Equals("FirecrackerPlant",StringComparison.OrdinalIgnoreCase))return new(5,.07f,.999f,.9f,.4f,.4f,2,.98f,.4f);
        if(t.Equals("SporePlant",StringComparison.OrdinalIgnoreCase))return new(8,.2f,.999f,.9f,.2f,.7f,1,.95f,1.1f);
        if(t.Equals("NeedleEgg",StringComparison.OrdinalIgnoreCase))return new(9,.4f,.999f,.9f,.2f,.7f,1,.95f,1.1f);
        if(t.Equals("BubbleGrass",StringComparison.OrdinalIgnoreCase))return new(2,.07f,.999f,.3f,.4f,.4f,2,.98f,1.8f); // BubbleGrass.Update sets gravity=Lerp(.7,.3,oxygenLeft); preview oxygen starts full (=1)
        if(t.Equals("Lantern",StringComparison.OrdinalIgnoreCase))return new(6,.2f,.999f,.9f,.4f,.8f,1,.95f,.8f);
        if(t.Equals("VultureMask",StringComparison.OrdinalIgnoreCase))return new(5,.14f,.999f,.9f,.4f,.3f,2,.98f,.6f);
        if(t.Equals("DandelionPeach",StringComparison.OrdinalIgnoreCase))return new(5.5f,.34f,.996f,.3f,.4f,.95f,1,.91f,1.2f);
        if(t.Equals("GooieDuck",StringComparison.OrdinalIgnoreCase))return new(8,.2f,.999f,.9f,.5f,.7f,1,.95f,1.1f);
        if(t.Equals("LillyPuck",StringComparison.OrdinalIgnoreCase))return new(5,.07f,.999f,.9f,.4f,.4f,1,.88f,.99f);
        if(t.Equals("GlowWeed",StringComparison.OrdinalIgnoreCase))return new(8,.2f,.999f,.9f,.2f,.7f,1,.95f,1.1f);
        if(t.Equals("SeedCob",StringComparison.OrdinalIgnoreCase)||t.Equals("DeadSeedCob",StringComparison.OrdinalIgnoreCase)||t.Equals("RottenSeedCob",StringComparison.OrdinalIgnoreCase))return new(8,.1f,.9f,0,.2f,.4f,1,.98f,.1f);
        if(t.Equals("Pomegranate",StringComparison.OrdinalIgnoreCase))return new(20,2f,.999f,1f,0,.7f,1,.9f,.25f);
        return new(5,.1f,.999f,.9f,.2f,.5f,1,.95f,1f);
    }

    private static bool IsConsumableType(string type)=>!string.IsNullOrWhiteSpace(type)&&ConsumableTypes.Contains(type);

    private void InitConsumableRuntime(OutputDescription output)
    {
        consumableVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(ConsumableHlsl,"VSMain","vs_5_0"),"VSMain"));
        consumablePs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(ConsumableHlsl,"PSMain","ps_5_0"),"PSMain"));
        consumableLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("_SpriteTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{consumableLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{consumableVs,consumablePs}),Outputs=output};
        consumablePipe=f.CreateGraphicsPipeline(ref pd);
        consumableVb=f.CreateBuffer(new BufferDescription((uint)(ConsumableVertexCapacity*Marshal.SizeOf<ConsumableVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        consumableIb=f.CreateBuffer(new BufferDescription((uint)(ConsumableIndexCapacity*sizeof(ushort)),BufferUsage.IndexBuffer|BufferUsage.Dynamic));
    }
    private void BeginConsumableFrame(){consumableVertexCursor=0;consumableIndexCursor=0;}
    private void ResetConsumableResourceSets(){foreach(var x in consumableSets.Values)try{x?.Dispose();}catch{}consumableSets.Clear();}
    private void DisposeConsumableRuntime()
    {
        foreach(var x in consumableSets.Values)try{x?.Dispose();}catch{}consumableSets.Clear();
        try{consumableIb?.Dispose();}catch{}try{consumableVb?.Dispose();}catch{}try{consumablePipe?.Dispose();}catch{}try{consumableLayout?.Dispose();}catch{}try{consumableVs?.Dispose();}catch{}try{consumablePs?.Dispose();}catch{}
    }

    private void ConsumableAtlasNamesForType(IntegratedDevToolsState.ObjectInstance o,HashSet<string> wanted)
    {
        if(o==null||!IsConsumableType(o.Type))return;
        void A(params string[] n){foreach(var s in n)wanted.Add(s);}
        switch(o.Type.ToLowerInvariant())
        {
            case "reliablespear": A("SmallSpear");break;
            case "datapearl":case "uniquedatapearl": A("JetFishEyeA","tinyStar","Futile_White");break;
            case "mooncloak": A("MoonCloakTex");break;
            case "danglefruit":case "rottendanglefruit": A("DangleFruit0A","DangleFruit0B","DangleFruit1A","DangleFruit1B","DangleFruit2A","DangleFruit2B");break;
            case "waternut": A("JetFishEyeA","tinyStar");break;
            case "flarebomb": A("Pebble5","Futile_White");break;
            case "puffball": A("BodyA","JetFishEyeB","pixel");break;
            case "graffitibomb": A("JetFishEyeB","pixel");break;
            case "karmaflower": A("KarmaPetal","EndGameCircle","Futile_White");break;
            case "mushroom": A("MushroomA","Futile_White");break;
            case "slimemold": A("DangleFruit0A","Circle20","Cicada8body","KrakenShield0","Cicada0head","JetFishEyeA","tinyStar","Futile_White");break;
            case "cosmeticslimemold":case "cosmeticslimemold2": A("Circle20");break;
            case "flylure": A("Circle20");break;
            case "firecrackerplant": A("Circle20","ScavengerHandA");break;
            case "sporeplant": A("Circle20","Futile_White","bee","pixel");break;
            case "needleegg": A("DangleFruit0A","DangleFruit0B");break;
            case "bubblegrass": A("Circle20");break;
            case "hangingpearls": A("JetFishEyeA","tinyStar","Futile_White","pixel");break;
            case "lantern": A("DangleFruit0A","DangleFruit0B","Futile_White");break;
            case "vulturemask": for(int i=0;i<=8;i++){A("KrakenMask"+i,"KrakenArrow"+i,"KingMask"+i,"TemplarMask"+i);} A("pixel","JetFishEyeA","tinyStar","Futile_White");break;
            case "seedcob":case "deadseedcob":case "rottenseedcob": A("CentipedeLegB","JetFishEyeA","pixel","tinyStar");break;
            case "pomegranate": A("DangleFruit0A","PomegranateA","PomegranateB","PomegranateC");break;
            case "multiplayeritem": for(int i=1;i<=14;i++)A("Pebble"+i); A("SmallSpear","SpearRag","Circle20","Futile_White","bee","pixel");break;
            case "dandelionpeach": A("DangleFruit0A","JellyFish0B","SkyDandelion","tinyStar");break;
            case "rotflypaper": A("Circle20","Futile_White","pixel","JetFishEyeA","JetFishEyeB","deerEyeA2");break;
            case "gooieduck": A("DangleFruit0A","Futile_White","pixel"); for(int i=0;i<=5;i++)A("LegsA"+i); break;
            case "lillypuck": A("SmallSpear","DangleFruit0A","DangleFruit0B");break;
            case "glowweed": A("Futile_White","DangleFruit0A","DangleFruit0B","DangleFruit2A");break;
        }
    }

    private ResourceSet ConsumableSet(TextureView sprite)
    {
        if(sprite==null||activeCameraBindings?.LevelView==null)return null;var key=(sprite,activeCameraBindings.LevelView);
        if(consumableSets.TryGetValue(key,out var rs))return rs;
        rs=f.CreateResourceSet(new ResourceSetDescription(consumableLayout,sprite,activeCameraBindings.LevelView,gd.LinearSampler,gd.PointSampler));consumableSets[key]=rs;return rs;
    }

    private bool DrawConsumableMesh(CommandList cl,TextureView view,List<ConsumableVertex> verts,List<ushort> inds)
    {
        if(view==null||verts==null||inds==null||verts.Count==0||inds.Count==0)return false;
        if(consumableVertexCursor+verts.Count>ConsumableVertexCapacity||consumableIndexCursor+inds.Count>ConsumableIndexCapacity){RuntimeObjectLog.WriteOnce("GPU-DRAW-LIMIT","Consumable","RuntimeArena","D3D11","consumable vertex/index arena exhausted for submitted frame");return false;}
        var rs=ConsumableSet(view);if(rs==null)return false;int vs=consumableVertexCursor,is0=consumableIndexCursor;
        cl.UpdateBuffer(consumableVb,(uint)(vs*Marshal.SizeOf<ConsumableVertex>()),verts.ToArray());cl.UpdateBuffer(consumableIb,(uint)(is0*sizeof(ushort)),inds.ToArray());
        cl.SetPipeline(consumablePipe);cl.SetVertexBuffer(0,consumableVb);cl.SetIndexBuffer(consumableIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,rs);cl.DrawIndexed((uint)inds.Count,1,(uint)is0,vs,0);consumableVertexCursor+=verts.Count;consumableIndexCursor+=inds.Count;return true;
    }

    private bool DrawConsumableSprite(CommandList cl,string elementName,Vector2 world,float scaleX,float scaleY,float rotationDeg,Vector4 color,float anchorX,float anchorY,float camX,float camY,int W,int H)
    {
        TextureView view;float sourceW,sourceH,rectX,rectY,rectW,rectH,u0=0,u1=1,v0=0,v1=1;
        if(elementName.Equals("pixel",StringComparison.OrdinalIgnoreCase)||elementName.Equals("Futile_White",StringComparison.OrdinalIgnoreCase)){view=extraWhiteView;sourceW=sourceH=rectW=rectH=1;rectX=rectY=0;}
        else if(atlasCache.TryGetLoaded(elementName,out var e)&&e?.View!=null){view=e.View;sourceW=e.SourceW;sourceH=e.SourceH;rectX=e.RectX;rectY=e.RectY;rectW=e.RectW;rectH=e.RectH;u0=e.U0;u1=e.U1;v0=e.V0;v1=e.V1;}
        else{RuntimeObjectLog.WriteOnce("CONSUMABLE-ATLAS-MISSING",elementName,"FutileAtlas","Consumable","sprite not found in installed Rain World Futile atlases");return false;}
        float tx=-anchorX*sourceW,ty=-anchorY*sourceH,lx=tx+rectX,ly=ty+(sourceH-rectY-rectH);Vector2[] local={new(lx,ly+rectH),new(lx+rectW,ly+rectH),new(lx+rectW,ly),new(lx,ly)};Vector2[] uv={new(u0,v1),new(u1,v1),new(u1,v0),new(u0,v0)};
        float a=-rotationDeg*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a);var v=new List<ConsumableVertex>(4);for(int i=0;i<4;i++){Vector2 q=new(local[i].X*scaleX,local[i].Y*scaleY);q=new(q.X*cs-q.Y*sn,q.X*sn+q.Y*cs);q+=world;v.Add(new(ToClip(q,camX,camY,W,H),uv[i],new((q.X-camX)/Math.Max(1,W),(q.Y-camY)/Math.Max(1,H)),color));}return DrawConsumableMesh(cl,view,v,new List<ushort>{0,1,2,0,2,3});
    }

    private static Vector2 ConsumableLineIntersection(Vector2 a1,Vector2 a2,Vector2 b1,Vector2 b2)
    {
        Vector2 r=a2-a1,s=b2-b1;float den=r.X*s.Y-r.Y*s.X;if(MathF.Abs(den)<.00001f)return (a1+a2+b1+b2)*.25f;Vector2 d=b1-a1;float t=(d.X*s.Y-d.Y*s.X)/den;return a1+r*t;
    }

    // TriangleMesh.MakeGridMesh + TriangleMesh.QuadGridMesh used by KarmaFlower.RingSprite.
    private bool DrawConsumableGridQuad(CommandList cl,string elementName,Vector2[] quad,int grid,Vector4 color,float camX,float camY,int W,int H)
    {
        if(quad==null||quad.Length<4||grid<1||!atlasCache.TryGetLoaded(elementName,out var e)||e?.View==null)return false;var v=new List<ConsumableVertex>((grid+1)*(grid+1));var ind=new List<ushort>(grid*grid*6);
        for(int iy=0;iy<=grid;iy++)for(int ix=0;ix<=grid;ix++)
        {
            float fx=ix/(float)grid,fy=iy/(float)grid;Vector2 A1=Vector2.Lerp(quad[0],quad[1],fy),B1=Vector2.Lerp(quad[3],quad[2],fy),A2=Vector2.Lerp(quad[0],quad[3],fx),B2=Vector2.Lerp(quad[1],quad[2],fx);Vector2 q=ConsumableLineIntersection(A1,B1,A2,B2);Vector2 uv=new(Lerp(e.U0,e.U1,fx),Lerp(e.V0,e.V1,fy));v.Add(new(ToClip(q,camX,camY,W,H),uv,new((q.X-camX)/Math.Max(1,W),(q.Y-camY)/Math.Max(1,H)),color));
        }
        for(int y=0;y<grid;y++)for(int x=0;x<grid;x++){ushort a=(ushort)(y*(grid+1)+x),b=(ushort)(a+1),c=(ushort)((y+1)*(grid+1)+x),d=(ushort)(c+1);ind.Add(a);ind.Add(b);ind.Add(c);ind.Add(b);ind.Add(c);ind.Add(d);}
        return DrawConsumableMesh(cl,e.View,v,ind);
    }

    // TriangleMesh.MakeGridMesh used by MoreSlugcats.MoonCloak.  Unlike QuadGridMesh,
    // MoonCloak moves every authored grid vertex independently and assigns color by X column.
    private bool DrawConsumableDeformedGrid(CommandList cl,string elementName,IReadOnlyList<Vector2> points,int divs,Func<int,int,Vector4> colorAt,float camX,float camY,int W,int H)
    {
        if(points==null||divs<2||points.Count<divs*divs||colorAt==null||!atlasCache.TryGetLoaded(elementName,out var e)||e?.View==null)return false;
        var v=new List<ConsumableVertex>(divs*divs);var ind=new List<ushort>((divs-1)*(divs-1)*6);
        // TriangleMesh.MakeGridMesh stores vertex index = y*(width+1)+x. MoonCloak.DrawSprites
        // writes index x*divs+y; therefore its clothPoints first dimension becomes mesh rows.  Keep
        // that exact indexing instead of "fixing" the decompiler's x/y naming.
        for(int y=0;y<divs;y++)for(int x=0;x<divs;x++)
        {
            int i=y*divs+x;Vector2 q=points[i];float fx=x/(float)(divs-1),fy=y/(float)(divs-1);
            Vector2 uv=new(Lerp(e.U0,e.U1,fx),Lerp(e.V0,e.V1,fy));Vector4 c=colorAt(x,y);
            v.Add(new(ToClip(q,camX,camY,W,H),uv,new((q.X-camX)/Math.Max(1,W),(q.Y-camY)/Math.Max(1,H)),c));
        }
        for(int y=0;y<divs-1;y++)for(int x=0;x<divs-1;x++)
        {
            ushort a=(ushort)(y*divs+x),b=(ushort)(a+1),c=(ushort)((y+1)*divs+x),d=(ushort)(c+1);
            ind.Add(a);ind.Add(b);ind.Add(c);ind.Add(b);ind.Add(c);ind.Add(d);
        }
        return DrawConsumableMesh(cl,e.View,v,ind);
    }

    private bool DrawConsumableRibbon(CommandList cl,Vector2 a,Vector2 b,float wa,float wb,Vector4 color,float camX,float camY,int W,int H)
    {
        Vector2 d=b-a;if(d.LengthSquared()<.0001f)return false;d=Vector2.Normalize(d);Vector2 p=new(-d.Y,d.X);Vector2[] q={a-p*wa,a+p*wa,b+p*wb,b-p*wb};var v=new List<ConsumableVertex>(4);for(int i=0;i<4;i++)v.Add(new(ToClip(q[i],camX,camY,W,H),Vector2.Zero,new((q[i].X-camX)/Math.Max(1,W),(q[i].Y-camY)/Math.Max(1,H)),color));return DrawConsumableMesh(cl,extraWhiteView,v,new List<ushort>{0,1,2,0,2,3});
    }

    // Exact TriangleMesh.MakeLongMesh topology from Rain World 1.11.8.  Keeping the bridge
    // triangles is important: independent quads leave visible gaps when a stalk/tail bends.
    private void DrawConsumableLongMesh(CommandList cl,IReadOnlyList<Vector2> points,float startWidth,float endWidth,Vector4 color,float camX,float camY,int W,int H)
    {
        if(points==null||points.Count<2)return;
        int segments=points.Count-1;
        var v=new List<ConsumableVertex>(segments*4);
        var ind=new List<ushort>((segments-1)*12+6);
        Vector2 prev=points[0]; float lastW=startWidth;
        for(int i=1;i<points.Count;i++)
        {
            float t=(i-1)/(float)Math.Max(1,points.Count-2);
            float w=Lerp(startWidth,endWidth,t);
            Vector2 b=points[i], dir=SafeNormalize(prev-b,Vector2.UnitY), perp=RwPerpendicular(dir);
            Vector2[] q={prev-perp*lastW,prev+perp*lastW,b-perp*w,b+perp*w};
            for(int k=0;k<4;k++)v.Add(new(ToClip(q[k],camX,camY,W,H),Vector2.Zero,new((q[k].X-camX)/Math.Max(1,W),(q[k].Y-camY)/Math.Max(1,H)),color));
            prev=b; lastW=w;
        }
        // TriangleMesh.MakeLongMesh: four sliding triangles bridge each neighbouring section.
        for(int seg=0;seg<segments-1;seg++)
        {
            int n=seg*4;
            for(int k=0;k<4;k++){ind.Add((ushort)(n+k));ind.Add((ushort)(n+k+1));ind.Add((ushort)(n+k+2));}
        }
        int e=(segments-1)*4;
        ind.Add((ushort)e);ind.Add((ushort)(e+1));ind.Add((ushort)(e+2));
        ind.Add((ushort)(e+1));ind.Add((ushort)(e+2));ind.Add((ushort)(e+3));
        DrawConsumableMesh(cl,extraWhiteView,v,ind);
    }

    private void DrawConsumableVariableLongMesh(CommandList cl,IReadOnlyList<Vector2> points,IReadOnlyList<float> widths,Vector4 color,float camX,float camY,int W,int H)
    {
        if(points==null||widths==null||points.Count<2||widths.Count<points.Count)return;
        int segments=points.Count-1;var v=new List<ConsumableVertex>(segments*4);var ind=new List<ushort>((segments-1)*12+6);
        Vector2 prev=points[0];float lastW=Math.Max(0,widths[0]);
        for(int i=1;i<points.Count;i++){Vector2 b=points[i],dir=SafeNormalize(prev-b,Vector2.UnitY),perp=RwPerpendicular(dir);float w=Math.Max(0,widths[i]);Vector2[] q={prev-perp*lastW,prev+perp*lastW,b-perp*w,b+perp*w};for(int k=0;k<4;k++)v.Add(new(ToClip(q[k],camX,camY,W,H),Vector2.Zero,new((q[k].X-camX)/Math.Max(1,W),(q[k].Y-camY)/Math.Max(1,H)),color));prev=b;lastW=w;}
        for(int seg=0;seg<segments-1;seg++){int n=seg*4;for(int k=0;k<4;k++){ind.Add((ushort)(n+k));ind.Add((ushort)(n+k+1));ind.Add((ushort)(n+k+2));}}int e=(segments-1)*4;ind.Add((ushort)e);ind.Add((ushort)(e+1));ind.Add((ushort)(e+2));ind.Add((ushort)(e+1));ind.Add((ushort)(e+2));ind.Add((ushort)(e+3));DrawConsumableMesh(cl,extraWhiteView,v,ind);
    }

    private void DrawConsumableVariableLongMeshCustom(CommandList cl,IReadOnlyList<Vector2> points,IReadOnlyList<float> widths,bool pointyTip,Func<float,Vector4> colorAt,float camX,float camY,int W,int H)
    {
        if(points==null||widths==null||points.Count<2||widths.Count<points.Count||colorAt==null)return;
        int segments=points.Count-1;var v=new List<ConsumableVertex>(segments*4);var ind=new List<ushort>((segments-1)*12+(pointyTip?3:6));
        Vector2 prev=points[0];float lastW=Math.Max(0,widths[0]);int totalVerts=Math.Max(1,segments*4-1);
        for(int i=1;i<points.Count;i++)
        {
            Vector2 b=points[i],dir=SafeNormalize(prev-b,Vector2.UnitY),perp=RwPerpendicular(dir);float w=Math.Max(0,widths[i]);Vector2[] q={prev-perp*lastW,prev+perp*lastW,b-perp*w,b+perp*w};int seg=i-1;
            for(int k=0;k<4;k++){float f=(seg*4+k)/(float)totalVerts;Vector4 color=colorAt(Math.Clamp(f,0f,1f));v.Add(new(ToClip(q[k],camX,camY,W,H),Vector2.Zero,new((q[k].X-camX)/Math.Max(1,W),(q[k].Y-camY)/Math.Max(1,H)),color));}
            prev=b;lastW=w;
        }
        for(int seg=0;seg<segments-1;seg++){int n=seg*4;for(int k=0;k<4;k++){ind.Add((ushort)(n+k));ind.Add((ushort)(n+k+1));ind.Add((ushort)(n+k+2));}}
        int e=(segments-1)*4;ind.Add((ushort)e);ind.Add((ushort)(e+1));ind.Add((ushort)(e+2));if(!pointyTip){ind.Add((ushort)(e+1));ind.Add((ushort)(e+2));ind.Add((ushort)(e+3));}
        DrawConsumableMesh(cl,extraWhiteView,v,ind);
    }

    // Source-style TriangleMesh.MakeLongMesh geometry with independent left/right widths.
    // SeedCob shells are intentionally one-sided in vanilla (side 0 owns only the -perp edge,
    // side 1 only the +perp edge); a centered ribbon makes the shell look inverted/outside the cob.
    private void DrawConsumableAsymmetricLongMeshCustom(CommandList cl,IReadOnlyList<Vector2> points,IReadOnlyList<float> leftWidths,IReadOnlyList<float> rightWidths,Func<float,Vector4> colorAt,float camX,float camY,int W,int H)
    {
        if(points==null||leftWidths==null||rightWidths==null||colorAt==null||points.Count<2||leftWidths.Count<points.Count||rightWidths.Count<points.Count)return;
        int sections=points.Count-1;var v=new List<ConsumableVertex>(sections*4);var ind=new List<ushort>((sections-1)*12+6);int totalVerts=Math.Max(1,sections*4-1);
        for(int sec=0;sec<sections;sec++)
        {
            Vector2 a=points[sec],b=points[sec+1],normalized=SafeNormalize(a-b,Vector2.UnitY),perp=RwPerpendicular(normalized);float overlap=Vector2.Distance(a,b)/5f;
            float l0=(Math.Max(0,leftWidths[sec])+Math.Max(0,leftWidths[sec+1]))*.5f,r0=(Math.Max(0,rightWidths[sec])+Math.Max(0,rightWidths[sec+1]))*.5f,l1=Math.Max(0,leftWidths[sec+1]),r1=Math.Max(0,rightWidths[sec+1]);
            Vector2[] q={a-normalized*overlap-perp*l0,a-normalized*overlap+perp*r0,b+normalized*overlap-perp*l1,b+normalized*overlap+perp*r1};
            for(int k=0;k<4;k++){float f=(sec*4+k)/(float)totalVerts;Vector4 c=colorAt(Math.Clamp(f,0f,1f));v.Add(new(ToClip(q[k],camX,camY,W,H),Vector2.Zero,new((q[k].X-camX)/Math.Max(1,W),(q[k].Y-camY)/Math.Max(1,H)),c));}
        }
        for(int sec=0;sec<sections-1;sec++){int n=sec*4;for(int k=0;k<4;k++){ind.Add((ushort)(n+k));ind.Add((ushort)(n+k+1));ind.Add((ushort)(n+k+2));}}int e=(sections-1)*4;ind.Add((ushort)e);ind.Add((ushort)(e+1));ind.Add((ushort)(e+2));ind.Add((ushort)(e+1));ind.Add((ushort)(e+2));ind.Add((ushort)(e+3));
        DrawConsumableMesh(cl,extraWhiteView,v,ind);
    }

    private bool DrawConsumableJaggedLongMesh(CommandList cl,IReadOnlyList<Vector2> points,IReadOnlyList<float> widths,Vector4 color,float shaderAlpha,float camX,float camY,int W,int H)
    {
        if(points==null||widths==null||points.Count<2||widths.Count<points.Count)return false;
        int sections=points.Count-1;var verts=new List<Pass3Vertex>(sections*4);var inds=new List<ushort>((sections-1)*12+6);
        Vector2 prev=points[0];float lastW=Math.Max(0,widths[0]),uvStep=1f/Math.Max(1,(sections-1)*2+1);
        for(int i=1;i<points.Count;i++)
        {
            Vector2 b=points[i],dir=SafeNormalize(prev-b,Vector2.UnitY),perp=RwPerpendicular(dir);float w=Math.Max(0,widths[i]);Vector2[] q={prev-perp*lastW,prev+perp*lastW,b-perp*w,b+perp*w};int sec=i-1;
            for(int k=0;k<4;k++){int vi=sec*4+k;Vector2 uv=new(vi%2==0?0f:1f,(vi/2)*uvStep);Vector4 c=color;c.W=shaderAlpha;verts.Add(P3V(q[k],uv,c,q[k]/20f,camX,camY,W,H));}
            prev=b;lastW=w;
        }
        for(int sec=0;sec<sections-1;sec++){int n=sec*4;for(int k=0;k<4;k++){inds.Add((ushort)(n+k));inds.Add((ushort)(n+k+1));inds.Add((ushort)(n+k+2));}}int e=(sections-1)*4;inds.Add((ushort)e);inds.Add((ushort)(e+1));inds.Add((ushort)(e+2));inds.Add((ushort)(e+1));inds.Add((ushort)(e+2));inds.Add((ushort)(e+3));
        return DrawPass3Mesh(cl,verts,inds,21,extraWhiteView,0,Vector4.Zero,false,W,H);
    }

    private static int ConsumableSignature(IntegratedDevToolsState.ObjectInstance o)=>HashCode.Combine(o.Type,(int)MathF.Round(o.Pos.X*10),(int)MathF.Round(o.Pos.Y*10),o.RawData??"");
    private ConsumableRuntimeState GetConsumableState(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,double now)
    {
        int sig=ConsumableSignature(o);if(!consumableStates.TryGetValue(o,out var st)){st=new ConsumableRuntimeState();consumableStates[o]=st;}if(!st.Init||st.Signature!=sig){st.Init=true;st.Signature=sig;st.Pos=st.LastPos=o.Pos;st.Vel=Vector2.Zero;st.Rotation=st.LastRotation=Vector2.UnitY;st.Rng=StableStringHash("Consumable:"+(o.Type??"")+":"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture)+":"+(o.RawData??""));if(st.Rng==0)st.Rng=1;InitConsumableAttachment(doc,o,st);st.LastTime=now-1.0/40.0;st.Carry=0;}return st;
    }
    private static Vector2 TileCenter(int x,int y)=>new(x*20f+10f,y*20f+10f);
    private static bool DownRootType(string t)=>t.Equals("WaterNut",StringComparison.OrdinalIgnoreCase)||t.Equals("FlareBomb",StringComparison.OrdinalIgnoreCase)||t.Equals("DandelionPeach",StringComparison.OrdinalIgnoreCase)||t.Equals("LillyPuck",StringComparison.OrdinalIgnoreCase)||t.Equals("GlowWeed",StringComparison.OrdinalIgnoreCase)||t.Equals("SporePlant",StringComparison.OrdinalIgnoreCase);
    private static bool UpRootType(string t)=>t.Equals("DangleFruit",StringComparison.OrdinalIgnoreCase)||t.Equals("RottenDangleFruit",StringComparison.OrdinalIgnoreCase)||t.Equals("NeedleEgg",StringComparison.OrdinalIgnoreCase);
    private static bool SourceDownStalkType(string t)=>t.Equals("WaterNut",StringComparison.OrdinalIgnoreCase)||t.Equals("FlareBomb",StringComparison.OrdinalIgnoreCase)||t.Equals("DandelionPeach",StringComparison.OrdinalIgnoreCase);
    private static bool DownRopeType(string t)=>t.Equals("LillyPuck",StringComparison.OrdinalIgnoreCase)||t.Equals("GlowWeed",StringComparison.OrdinalIgnoreCase);
    private static bool SourceRopeType(string t)=>UpRootType(t)||DownRopeType(t);
    private static bool GroundGrowType(string t)=>t.Equals("FirecrackerPlant",StringComparison.OrdinalIgnoreCase)||t.Equals("KarmaFlower",StringComparison.OrdinalIgnoreCase)||t.Equals("Mushroom",StringComparison.OrdinalIgnoreCase)||t.Equals("FlyLure",StringComparison.OrdinalIgnoreCase)||t.Equals("BubbleGrass",StringComparison.OrdinalIgnoreCase)||t.Equals("SeedCob",StringComparison.OrdinalIgnoreCase)||t.Equals("RottenSeedCob",StringComparison.OrdinalIgnoreCase)||t.Equals("DeadSeedCob",StringComparison.OrdinalIgnoreCase);

    private void InitConsumableAttachment(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st)
    {
        st.Attached=false;st.Root=o.Pos;int tx=(int)MathF.Floor(o.Pos.X/20f),ty=(int)MathF.Floor(o.Pos.Y/20f);
        bool isWater=o.Type.Equals("WaterNut",StringComparison.OrdinalIgnoreCase),isFlare=o.Type.Equals("FlareBomb",StringComparison.OrdinalIgnoreCase),isPeach=o.Type.Equals("DandelionPeach",StringComparison.OrdinalIgnoreCase);
        bool isLilly=o.Type.Equals("LillyPuck",StringComparison.OrdinalIgnoreCase),isGlow=o.Type.Equals("GlowWeed",StringComparison.OrdinalIgnoreCase),isSpore=o.Type.Equals("SporePlant",StringComparison.OrdinalIgnoreCase);
        bool isMush=o.Type.Equals("Mushroom",StringComparison.OrdinalIgnoreCase),isKarma=o.Type.Equals("KarmaFlower",StringComparison.OrdinalIgnoreCase),isFire=o.Type.Equals("FirecrackerPlant",StringComparison.OrdinalIgnoreCase),isFly=o.Type.Equals("FlyLure",StringComparison.OrdinalIgnoreCase),isBubble=o.Type.Equals("BubbleGrass",StringComparison.OrdinalIgnoreCase);
        if(UpRootType(o.Type))
        {
            // DangleFruit / RottenDangleFruit / NeedleEgg: the source scans upward and the stalk
            // disappears if no ceiling exists.  The root is the bottom face of that solid tile.
            for(int y=ty;y<RainWorldRoomSpace.RuntimeHeight(doc);y++)if(TileAnySolid(doc,tx,y)){st.Root=new(tx*20f+10f,y*20f);st.Attached=true;break;}
        }
        else if(isWater||isFlare||isPeach)
        {
            // WaterNut / FlareBomb / DandelionPeach source stalks always have a downward root.
            // If no floor is found, GetTilePosition reaches y=-1 and MiddleOfTile(-1)-10 = -20.
            int y=ty;while(y>=0&&!TileAnySolid(doc,tx,y))y--;st.Root=new(tx*20f+10f,y>=0?(y*20f): -20f);st.Attached=true;
        }
        else if(isLilly)
        {
            // LillyPuck only owns a stalk when a real floor is found.  Underwater it starts at water level.
            int startY=ty;if(doc.HasWater&&doc.WaterLevel>=0&&startY<doc.WaterLevel)startY=doc.WaterLevel;
            for(int y=startY;y>0;y--)if(TileAnySolid(doc,tx,y)){st.Root=new(tx*20f+10f,(y+1)*20f);st.Attached=true;break;}
        }
        else if(isGlow)
        {
            // GlowWeed differs from LillyPuck: y==0 is explicitly accepted by the source, so a
            // bottom root always exists even in a column with no solid tile.
            for(int y=ty;y>=0;y--)if(TileAnySolid(doc,tx,y)||y==0){st.Root=new(tx*20f+10f,(y+1)*20f);st.Attached=true;break;}
        }
        else if(isSpore)
        {
            // SporePlant.Stalk searches downward for an exposed top surface.  With no hit,
            // stuckPos.y remains zero; this is source behavior, not an unbounded synthetic branch.
            bool found=false;for(int y=ty;y>=0;y--){if(TileAnySolid(doc,tx,y)){st.Root=new(o.Pos.X,(y+1)*20f+5f);found=true;break;}}if(!found)st.Root=new(o.Pos.X,0f);st.Attached=true;
        }
        else if(isMush||isKarma)
        {
            // Mushroom/KarmaFlower TryRoot searches at most four tiles down and only accepts an
            // empty tile directly above solid terrain.
            uint sr=st.Rng;for(int y=ty;y>=0&&y>=ty-4;y--){if(!TileAnySolid(doc,tx,y)&&TileAnySolid(doc,tx,y-1)){st.Root=new(tx*20f+10f+Lerp(-9f,9f,Next01(ref sr)),y*20f);Vector2 hover=new(st.Root.X+Lerp(-7f,7f,Next01(ref sr)),st.Root.Y+Lerp(18f,36f,Next01(ref sr)));float hoverDir=Lerp(-25f,25f,Next01(ref sr));st.Pos=st.LastPos=hover;st.Meta=new[]{hover,new Vector2(hoverDir,0)};st.Attached=true;break;}}st.Rng=sr;
        }
        else if(isFire||isFly||isBubble)
        {
            // DevTools live preview follows the source's immediate-placement/sandbox stem branch.
            // FirecrackerPlant, FlyLure and BubbleGrass only get growPos when supporting solid is
            // found in the four tiles below.  If placed high in open air, growPos stays null and
            // the whole object (body + Parts) is free physical matter until it lands.
            Vector2 placedCenter=TileCenter(tx,ty);bool foundStemCase=false;
            for(int index=1;index<5;index++)
            {
                if(!TileSolidSafe(doc,tx,ty-index))continue;
                if(!TileSolidSafe(doc,tx,ty-index+2))
                {
                    st.Root=TileCenter(tx,ty-index+2)+new Vector2(0,-30f); // source growPos
                    st.Pos=st.LastPos=placedCenter+new Vector2(0,-10f);
                    st.Attached=true;foundStemCase=true;break;
                }
                if(!TileSolidSafe(doc,tx,ty-index+1))
                {
                    // Source marks placement handled but intentionally leaves growPos null.
                    st.Pos=st.LastPos=placedCenter;st.Root=placedCenter;st.Attached=false;
                    foundStemCase=true;break;
                }
            }
            if(!foundStemCase)
            {
                st.Pos=st.LastPos=placedCenter;st.Root=placedCenter;st.Attached=false;
            }
        }
        else if(GroundGrowType(o.Type))
        {
            for(int y=ty;y>=0;y--)if(TileAnySolid(doc,tx,y)){st.Root=new(tx*20f+10f,(y+1)*20f);st.Attached=true;break;}
        }
        if(o.Type.Equals("Pomegranate",StringComparison.OrdinalIgnoreCase)&&o.HasPrimaryHandle){st.Attached=true;}
        if(o.Type.Equals("GooieDuck",StringComparison.OrdinalIgnoreCase)){st.Root=TileCenter(tx,ty);st.Attached=true;}
        if(o.Type.Equals("SlimeMold",StringComparison.OrdinalIgnoreCase))
        {
            // SlimeMold.PlaceInRoom: shuffle the 8 adjacent tiles, choose a solid neighbour and
            // stick to the exact solid boundary from a randomized point in the current tile.
            uint sr=unchecked((uint)Math.Max(1,tx+ty));var dirs=new List<(int x,int y)>{(1,0),(-1,0),(0,1),(0,-1),(1,1),(1,-1),(-1,1),(-1,-1)};
            for(int i=dirs.Count-1;i>0;i--){int j=(int)(Next01(ref sr)*(i+1));(dirs[i],dirs[j])=(dirs[j],dirs[i]);}
            Vector2 lastPos=TileCenter(tx,ty)+new Vector2(Lerp(-9,9,Next01(ref sr)),Lerp(-9,9,Next01(ref sr)));st.Pos=st.LastPos=lastPos;st.Root=lastPos;
            foreach(var d in dirs)
            {
                if(!TileSolidSafe(doc,tx+d.x,ty+d.y))continue;Vector2 inside=TileCenter(tx+d.x,ty+d.y)+new Vector2(Lerp(-9,9,Next01(ref sr)),Lerp(-9,9,Next01(ref sr)));
                if(ExactSolidBoundary(doc,lastPos,inside,out Vector2 hit)){st.Root=hit;st.Pos=st.LastPos=hit;st.Attached=true;break;}
            }
            st.Rng=sr;
        }
        // Types whose source branch above did not author a separate realized position begin at the
        // exact PlacedObject position. Rooted plants deliberately keep their source hover/grow position.
        if(!isMush&&!isKarma&&!isFire&&!isFly&&!isBubble&&!o.Type.Equals("SlimeMold",StringComparison.OrdinalIgnoreCase))st.Pos=st.LastPos=o.Pos;

        if(o.Type.Equals("MoonCloak",StringComparison.OrdinalIgnoreCase))
        {
            // MoreSlugcats.MoonCloak ctor: the placed consumable is realized at the center of its
            // abstract WorldCoordinate tile, not at the raw sub-tile PlacedObject position.  The
            // cloak owns two 8px chunks joined at 18px and an 11x11 cloth grid.
            Vector2 home=TileCenter(tx,ty);st.Pos=st.LastPos=home;st.Vel=Vector2.Zero;
            st.SecondaryPos=st.SecondaryLast=home;st.SecondaryVel=Vector2.Zero;
            const int divs=11;int count=divs*divs;st.ExtraPos=new Vector2[count];st.ExtraLast=new Vector2[count];st.ExtraVel=new Vector2[count];
            for(int i=0;i<count;i++)st.ExtraPos[i]=st.ExtraLast[i]=home;
            st.Floats=new[]{(float)divs};st.Attached=true;st.Root=home;return;
        }

        bool seedCobType=o.Type.Equals("SeedCob",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("DeadSeedCob",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("RottenSeedCob",StringComparison.OrdinalIgnoreCase);
        if(seedCobType)
        {
            // SeedCob.PlaceInRoom: choose an exposed ground tile from x-1..x+1, seed from placedPos.x.
            uint sr=unchecked((uint)Math.Max(1,(int)MathF.Abs(o.Pos.X)));var candidates=new List<(int x,int y)>();
            for(int x=tx-1;x<=tx+1;x++){int start=ty+(x==0?0:-2);for(int y=start;y>=1;y--){if(TileAnySolid(doc,x,y-1)){if(!TileAnySolid(doc,x,y))candidates.Add((x,y-1));break;}}}
            if(candidates.Count>0){var c=candidates[(int)(Next01(ref sr)*candidates.Count)%candidates.Count];st.Root=new Vector2(c.x*20f+10f+Lerp(-10f,10f,Next01(ref sr)),(c.y+1)*20f);st.Attached=true;}else st.Root=new Vector2(o.Pos.X,-10f);
            float conn=Lerp(60f,Vector2.Distance(st.Root,o.Pos)*.5f,.3f);int leaves=Math.Clamp((int)MathF.Round(Lerp(conn/10f,10f,.5f)),4,14),seeds=Math.Clamp((int)MathF.Round(conn/2f),10,70);st.Aux=new Vector2[seeds];
            for(int i=0;i<seeds;i++){float yy=i/(float)Math.Max(1,seeds-1);st.Aux[i]=new Vector2(Lerp(-1f,1f,Next01(ref sr))*MathF.Sqrt(Math.Max(0,MathF.Sin(yy*MathF.PI))),yy);}
            Vector2 rootDir=DegVec(RwDeg(o.Pos-st.Root)+Lerp(-45f,45f,Next01(ref sr))),cobDir=DegVec(RwDeg(st.Root-o.Pos)+Lerp(-25f,25f,Next01(ref sr)));st.Floats=new[]{conn,rootDir.X,rootDir.Y,cobDir.X,cobDir.Y,(float)leaves,(float)seeds};
            st.ExtraPos=new Vector2[leaves];st.ExtraLast=new Vector2[leaves];st.ExtraVel=new Vector2[leaves];st.Meta=new Vector2[leaves];Vector2 leafBase=o.Pos+cobDir*conn;for(int i=0;i<leaves;i++){float len=Lerp(.5f,1.5f,Next01(ref sr))*conn*.2f,sx=Lerp(.5f,1.5f,Next01(ref sr))*Lerp(conn,100f,.5f)*.01f*(Next01(ref sr)<.5f?-1f:1f);st.Meta[i]=new Vector2(sx,len);st.ExtraPos[i]=st.ExtraLast[i]=leafBase;st.ExtraVel[i]=Vector2.Zero;}st.Rng=sr;
        }

        float dist=Math.Max(1,Vector2.Distance(st.Root,st.Pos));int n=Math.Clamp((int)(dist/15f),4,60);
        if(SourceRopeType(o.Type)){int minSeg=(o.Type.Equals("DangleFruit",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("RottenDangleFruit",StringComparison.OrdinalIgnoreCase))?2:1;n=Math.Max(minSeg,(int)(dist/(o.Type.Equals("NeedleEgg",StringComparison.OrdinalIgnoreCase)?13f:15f)));}
        if(GroundGrowType(o.Type))n=o.Type.Equals("FirecrackerPlant",StringComparison.OrdinalIgnoreCase)?8:(o.Type.Equals("BubbleGrass",StringComparison.OrdinalIgnoreCase)?6:6);
        if(o.Type.Equals("SporePlant",StringComparison.OrdinalIgnoreCase))n=Math.Max(1,(int)((dist*1.1f+30f)/8f));
        if(o.Type.Equals("Pomegranate",StringComparison.OrdinalIgnoreCase))n=Math.Clamp((int)(dist/12f),6,40);
        if(o.Type.Equals("PuffBall",StringComparison.OrdinalIgnoreCase))n=3+(int)(Next01(ref st.Rng)*12f);
        st.Segs=new Vector2[n];st.LastSegs=new Vector2[n];st.SegVels=new Vector2[n];
        bool sourceDownStalk=SourceDownStalkType(o.Type),sourceRopeInit=SourceRopeType(o.Type);
        for(int i=0;i<n;i++)
        {
            float t=sourceDownStalk?i/(float)Math.Max(1,n):(sourceRopeInit?(n<=1?.5f:i/(float)(n-1)):(i+1f)/Math.Max(1,n));
            Vector2 q=o.Type.Equals("PuffBall",StringComparison.OrdinalIgnoreCase)?st.Pos+new Vector2(0,5f*i):Vector2.Lerp(st.Root,st.Pos,t);st.Segs[i]=st.LastSegs[i]=q;
        }
        // FirecrackerPlant / FlyLure / BubbleGrass source Part arrays are ordered from the fruit/body
        // toward the rooted tail. Their final Part is hard-pinned at growPos-(0,7); the body couples
        // to index 3 (Fire/Fly) or index 0 (Bubble). Keep that ordering instead of the generic root->body chain.
        if(isFire||isFly||isBubble)
        {
            Vector2 tail=st.Root-new Vector2(0,7f);for(int i=0;i<n;i++){float f=i/(float)Math.Max(1,n-1);st.Segs[i]=st.LastSegs[i]=Vector2.Lerp(st.Pos,tail,f);st.SegVels[i]=Vector2.Zero;}
        }
        if(isSpore)
        {
            float stalkLength=MathF.Abs(st.Root.Y-o.Pos.Y)*1.1f+30f,conn=stalkLength/MathF.Pow(Math.Max(1,n),1.1f);uint sr=st.Rng;float ang=Lerp(30f,110f,Next01(ref sr))*(Next01(ref sr)<.5f?-1f:1f),side=Next01(ref sr)<.5f?-1f:1f;Vector2 sd=DegVec(ang),bd=SafeNormalize(o.Pos-st.Root,Vector2.UnitY);float cycles=stalkLength/40f*Lerp(.75f,1.25f,Next01(ref sr)),goal=Next01(ref sr),sinSpeed=Next01(ref sr),mode=Next01(ref sr);
            st.Floats=new[]{stalkLength,conn,cycles,side,goal,goal,goal,0f,mode,mode,sinSpeed,sd.X,sd.Y,bd.X,bd.Y};st.Rng=sr;
        }

        if(o.Type.Equals("DangleFruit",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("RottenDangleFruit",StringComparison.OrdinalIgnoreCase))
        {
            st.Aux=new Vector2[st.Segs.Length];for(int i=0;i<st.Aux.Length;i++)st.Aux[i]=RandomUnit(ref st.Rng);
        }
        if(o.Type.Equals("PuffBall",StringComparison.OrdinalIgnoreCase))
        {
            int dots=6+(int)(Next01(ref st.Rng)*5f);st.Aux=new Vector2[dots];
            for(int i=0;i<dots;i++){float a=i/(float)dots*MathF.PI*2f;Vector2 d=new(MathF.Sin(a),MathF.Cos(a));st.Aux[i]=d*Next01(ref st.Rng)+RandomUnit(ref st.Rng)*.2f;}
            for(int pass=0;pass<3;pass++)for(int i=0;i<dots;i++)for(int j=i+1;j<dots;j++){Vector2 d=st.Aux[j]-st.Aux[i];float l=d.Length();if(l<1.4f&&l>.0001f){Vector2 push=d/l*(1.4f-l)*.5f;st.Aux[i]-=push;st.Aux[j]+=push;}}
            float max=0;for(int i=0;i<dots;i++)max=Math.Max(max,st.Aux[i].Length());if(max>.001f)for(int i=0;i<dots;i++)st.Aux[i]/=max;
        }
        if(o.Type.Equals("GraffitiBomb",StringComparison.OrdinalIgnoreCase))
        {
            int dots=5+(int)(Next01(ref st.Rng)*3f);st.Aux=new Vector2[dots];for(int i=0;i<dots;i++){float y=Lerp(-1,1,i/(float)Math.Max(1,dots-1));float x=MathF.Sin((i*1.7f+Next01(ref st.Rng))*2.2f)*Lerp(.45f,1f,Next01(ref st.Rng));st.Aux[i]=SafeNormalize(new Vector2(x,y),Vector2.UnitY);}
        }
        if(o.Type.Equals("FirecrackerPlant",StringComparison.OrdinalIgnoreCase))
        {
            int lumps=6+(int)(Next01(ref st.Rng)*7);st.Aux=new Vector2[lumps];st.Floats=new float[lumps];st.Meta=new Vector2[lumps];st.ExtraPos=new Vector2[lumps];st.ExtraLast=new Vector2[lumps];st.ExtraVel=new Vector2[lumps];float flip=Next01(ref st.Rng)<.5f?-1f:1f;
            for(int i=0;i<lumps;i++)
            {
                float side=i%2==0?-flip:flip;st.Aux[i]=SafeNormalize(new Vector2(side,0)+RandomUnit(ref st.Rng)*.5f,Vector2.UnitY);st.Meta[i]=new Vector2(Next01(ref st.Rng)*360f,0);float lumpMap=Math.Clamp((lumps-6)/6f,0f,1f);float map=Lerp(1.6f,1.2f,lumpMap);float add=Lerp(.75f,1.25f,Next01(ref st.Rng))*i*Lerp(.4f,.1f,MathF.Pow(lumpMap,.8f))*(i==lumps-1?.5f:1f);st.Floats[i]=map+add;
            }
            // Part.Reset(): every stalk/lump begins within one random unit of firstChunk, not in a pre-authored fan.
            for(int i=0;i<st.Segs.Length;i++){Vector2 q=st.Pos+RandomUnit(ref st.Rng)*Next01(ref st.Rng);st.Segs[i]=st.LastSegs[i]=q;st.SegVels[i]=Vector2.Zero;}
            for(int i=0;i<lumps;i++){Vector2 q=st.Pos+RandomUnit(ref st.Rng)*Next01(ref st.Rng);st.ExtraPos[i]=st.ExtraLast[i]=q;st.ExtraVel[i]=Vector2.Zero;}
        }
        if(o.Type.Equals("BubbleGrass",StringComparison.OrdinalIgnoreCase))
        {
            int lumps=6+(int)(Next01(ref st.Rng)*4);st.Aux=new Vector2[lumps];st.Floats=new float[lumps*2];st.Meta=new Vector2[lumps];st.ExtraPos=new Vector2[lumps*2];st.ExtraLast=new Vector2[lumps*2];st.ExtraVel=new Vector2[lumps*2];float baseRad=Lerp(20f/lumps,4f,.75f);
            for(int i=0;i<lumps;i++)
            {
                float len=Lerp(2,10,Next01(ref st.Rng));int connection=0;if(i>4){int hi=(int)(Next01(ref st.Rng)*4f);hi=Math.Clamp(hi,0,3);connection=hi<=0?0:(int)(Next01(ref st.Rng)*hi);connection=Math.Clamp(connection,0,Math.Min(3,st.Segs.Length-2));}
                st.Aux[i]=RandomUnit(ref st.Rng)*Next01(ref st.Rng);float rad=Math.Clamp(baseRad*Lerp(.75f,1.25f,Next01(ref st.Rng)),3,8);st.Floats[i*2]=len;st.Floats[i*2+1]=rad;st.Meta[i]=new Vector2(connection,0);
            }
            for(int i=0;i<st.Segs.Length;i++){Vector2 q=st.Pos+RandomUnit(ref st.Rng)*Next01(ref st.Rng);st.Segs[i]=st.LastSegs[i]=q;st.SegVels[i]=Vector2.Zero;}
            for(int i=0;i<st.ExtraPos.Length;i++){Vector2 q=st.Pos+RandomUnit(ref st.Rng)*Next01(ref st.Rng);st.ExtraPos[i]=st.ExtraLast[i]=q;st.ExtraVel[i]=Vector2.Zero;}
        }
        if(o.Type.Equals("GooieDuck",StringComparison.OrdinalIgnoreCase))
        {
            // GooieDuck ctor: segmentCount=max(5,(int)(rand*7)), StringSnapPercent=max(8,(int)(rand*14)),
            // PulserA=rand*14, PulserB=rand*32. StringGoals are found by source tile ray-traces.
            int seg=Math.Max(5,(int)(Next01(ref st.Rng)*7f));int strings=Math.Max(8,(int)(Next01(ref st.Rng)*14f));
            st.Floats=new float[]{seg,strings};st.GooiePulserA=Next01(ref st.Rng)*14f;st.GooiePulserB=Next01(ref st.Rng)*32f;
            st.GooieStringGoals=new Vector2[strings];st.GooieStringSnap=new float[strings];st.GooieStringFailed=new bool[strings];st.GooieStringAnchorAtGoal=new bool[strings];st.GooieLegFrames=new int[seg];
            uint vr=StableStringHash("GooieDuckSprites:"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture)+":"+(o.RawData??""));if(vr==0)vr=1;
            for(int i=0;i<strings;i++)st.GooieStringAnchorAtGoal[i]=Next01(ref vr)<.5f;for(int i=0;i<seg;i++)st.GooieLegFrames[i]=(int)(Next01(ref vr)*6f)%6;
            BuildGooieStringGoals(doc,o,st,seg);
        }
        if(o.Type.Equals("LillyPuck",StringComparison.OrdinalIgnoreCase))
        {
            int leaves=8+(int)(Next01(ref st.Rng)*3);float hue=Lerp(Next01(ref st.Rng),.4f,.1f);Vector4 fc=Hsl(hue,1,.5f);fc.Z=Lerp(fc.Z,fc.Y,fc.Y);fc.Y=Lerp(1f,.3f,InvLerp(0,.3f,fc.Y));float mix=Lerp(Math.Clamp(fc.X+fc.Y/2f+fc.Z/3f,0,1)*.4f,.6f,fc.Z);fc=Next01(ref st.Rng)>=.2f?Lerp(fc,C(.7f,.7f,.7f),mix):Lerp(fc,C(.7f,.9f,.9f),.7f+mix/10f);float light=Lerp(190,260,Next01(ref st.Rng));st.Floats=new float[]{leaves,light,fc.X,fc.Y,fc.Z};
            st.Aux=new Vector2[st.Segs.Length];for(int i=0;i<st.Aux.Length;i++)st.Aux[i]=RandomUnit(ref st.Rng);
        }
        if(o.Type.Equals("GlowWeed",StringComparison.OrdinalIgnoreCase))
        {
            st.Floats=new float[]{Lerp(15,35,Next01(ref st.Rng))};st.GlowCounter=Next01(ref st.Rng)*100f;st.Aux=new Vector2[st.Segs.Length];st.Meta=new Vector2[st.Segs.Length];
            for(int i=0;i<st.Aux.Length;i++){st.Aux[i]=RandomUnit(ref st.Rng);st.Meta[i]=st.Aux[i];}
        }
        if(o.Type.Equals("Pomegranate",StringComparison.OrdinalIgnoreCase))
        {
            float size=Lerp(.9f,1.1f,Next01(ref st.Rng));Vector2 hv=o.Handle.LengthSquared()>.001f?o.Handle:new Vector2(FieldFloat(o,"handlePos.x",60),FieldFloat(o,"handlePos.y",0));Vector2 gen=SafeNormalize(hv,Vector2.UnitX);
            Vector2 rootA=TracePomegranateRoot(doc,o.Pos,gen,-1),rootB=TracePomegranateRoot(doc,o.Pos,gen,1);float ropeA=Math.Max(30f,Vector2.Distance(rootA,o.Pos)*.75f-10f),ropeB=Math.Max(30f,Vector2.Distance(rootB,o.Pos)*.75f-10f);int na=Math.Max(6,(int)(ropeA/5f)),nb=Math.Max(6,(int)(ropeB/5f));
            st.Segs=new Vector2[na];st.LastSegs=new Vector2[na];st.SegVels=new Vector2[na];st.ExtraPos=new Vector2[nb];st.ExtraLast=new Vector2[nb];st.ExtraVel=new Vector2[nb];for(int i=0;i<na;i++)st.Segs[i]=st.LastSegs[i]=Vector2.Lerp(rootA,o.Pos,i/(float)Math.Max(1,na-1));for(int i=0;i<nb;i++)st.ExtraPos[i]=st.ExtraLast[i]=Vector2.Lerp(rootB,o.Pos,i/(float)Math.Max(1,nb-1));st.Meta=new[]{rootA,rootB,gen};st.Aux=new[]{RandomUnit(ref st.Rng)};st.Root=rootA;st.Attached=true;st.Floats=new[]{size,ropeA/MathF.Pow(na,1.1f),ropeB/MathF.Pow(nb,1.1f),ropeA,ropeB};
        }
        if(o.Type.Equals("Lantern",StringComparison.OrdinalIgnoreCase))st.Floats=new float[]{1,1,1,1,1,1};
        if(o.Type.Equals("VultureMask",StringComparison.OrdinalIgnoreCase))
        {
            // Room.Loaded: placed masks have a 10% King chance. GenerateColor then consumes a deterministic seed.
            st.MaskKing=Next01(ref st.Rng)<=.1f;
            st.Floats=new float[]{Next01(ref st.Rng),Next01(ref st.Rng),Next01(ref st.Rng),Next01(ref st.Rng),Next01(ref st.Rng)};
        }
        if(o.Type.Equals("DataPearl",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("UniqueDataPearl",StringComparison.OrdinalIgnoreCase))
        {
            st.Glimmer=st.LastGlimmer=0f; st.GlimmerProg=1f; st.GlimmerSpeed=0f; st.GlimmerWait=0;
        }
        if(o.Type.Equals("KarmaFlower",StringComparison.OrdinalIgnoreCase))
        {
            // KarmaFlower ctor: faceCamera is a deterministic 0.2..0.8 projection factor.
            st.Floats=new float[]{Lerp(.2f,.8f,Next01(ref st.Rng))};
        }
        if(o.Type.Equals("SlimeMold",StringComparison.OrdinalIgnoreCase))
        {
            // SlimeMold ctor + ResetSlime. Parent index / target length live in Meta, the
            // procedural push vector in Aux, and Extra* are the actual slime endpoints.
            int sn=(int)Lerp(8f,15f,Next01(ref st.Rng));sn=Math.Clamp(sn,8,14);st.SlimeStuckIndex=(int)(Next01(ref st.Rng)*sn)%sn;st.ExtraPos=new Vector2[sn];st.ExtraLast=new Vector2[sn];st.ExtraVel=new Vector2[sn];st.Meta=new Vector2[sn];st.Aux=new Vector2[sn];
            for(int i=0;i<sn;i++)
            {
                int parent=(i==0||Next01(ref st.Rng)<.5f)?-1:(Next01(ref st.Rng)>=.2f?(int)(Next01(ref st.Rng)*i)%Math.Max(1,i):i-1);float len=Lerp(3,8,Next01(ref st.Rng));st.Meta[i]=new Vector2(parent,len);st.Aux[i]=RandomUnit(ref st.Rng);Vector2 q=st.Pos+RandomUnit(ref st.Rng)*(4f*Next01(ref st.Rng));st.ExtraPos[i]=st.ExtraLast[i]=q;st.ExtraVel[i]=st.Vel;
            }
        }
        if(o.Type.Equals("CosmeticSlimeMold",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CosmeticSlimeMold2",StringComparison.OrdinalIgnoreCase))
        {
            BuildCosmeticSlimeMold(doc,o,st,o.Type.EndsWith("2",StringComparison.Ordinal));
        }
        if(o.Type.Equals("RotFlyPaper",StringComparison.OrdinalIgnoreCase))
        {
            InitRotFlyPaper(o,st);
        }
        if(o.Type.Equals("HangingPearls",StringComparison.OrdinalIgnoreCase))
        {
            // MoreSlugcats.HangingPearlString ctor. Random is seeded from integer world position,
            // every realized child is a Misc DataPearl and connectionRads preserves each sampled gap.
            float length=Lerp(60f,180f,.5f+MathF.Sin(o.Pos.X*10f)*.5f);var pp=new List<Vector2>();var rrads=new List<float>();float y=0,step=Lerp(40,70,Next01(ref st.Rng));
            for(int index=0;index<(int)MathF.Ceiling(length)+1;index++)
            {
                if(Next01(ref st.Rng)<.5f||index==1)step=Lerp(5,40,Next01(ref st.Rng));
                y+=step;pp.Add(o.Pos-new Vector2(0,y));rrads.Add(step);if(y>length)break;
            }
            st.Segs=pp.ToArray();st.LastSegs=(Vector2[])st.Segs.Clone();st.SegVels=new Vector2[st.Segs.Length];st.Floats=rrads.ToArray();
            st.PearlGlimmer=new float[st.Segs.Length];st.PearlLastGlimmer=new float[st.Segs.Length];st.PearlProg=new float[st.Segs.Length];st.PearlSpeed=new float[st.Segs.Length];st.PearlWait=new int[st.Segs.Length];
            for(int i=0;i<st.Segs.Length;i++)st.PearlProg[i]=1f;
        }
        if(o.Type.Equals("WaterNut",StringComparison.OrdinalIgnoreCase)){float ang=Lerp(-90f,90f,Next01(ref st.Rng));Vector2 d=DegVec(ang);st.Floats=new[]{d.X,d.Y};SettleSourceDownStalk(st,d,.3f,.4f);}
        if(o.Type.Equals("FlareBomb",StringComparison.OrdinalIgnoreCase)){float ang=Lerp(-90f,90f,Next01(ref st.Rng));Vector2 d=DegVec(ang);st.Floats=new[]{d.X,d.Y};SettleSourceDownStalk(st,d,1.8f,1.4f);}
        if(o.Type.Equals("DandelionPeach",StringComparison.OrdinalIgnoreCase)){int puff=Math.Max(5,(int)(Next01(ref st.Rng)*8f));float ang=Lerp(-90f,90f,Next01(ref st.Rng));Vector2 d=DegVec(ang);st.Floats=new[]{(float)puff,d.X,d.Y};SettleSourceDownStalk(st,d,.3f,.4f);}
        if(o.Type.Equals("FlyLure",StringComparison.OrdinalIgnoreCase))
        {
            int lumps=6+(int)(Next01(ref st.Rng)*5f);st.Aux=new Vector2[lumps];st.Floats=new float[lumps];st.ExtraPos=new Vector2[lumps];st.ExtraLast=new Vector2[lumps];st.ExtraVel=new Vector2[lumps];float sign=Next01(ref st.Rng)<.5f?-1f:1f,pow=Lerp(.9f,1.5f,Next01(ref st.Rng));
            for(int i=0;i<lumps;i++){int c=i/2;float f=c/5f;float a=Lerp(10f,130f,MathF.Pow(f,pow))*(i%2==0?-sign:sign);st.Aux[i]=DegVec(a);float lumpMap=Math.Clamp((lumps-6)/6f,0f,1f);float rad=Lerp(1.6f,1.2f,lumpMap)+Lerp(.75f,1.25f,Next01(ref st.Rng))*i*Lerp(.4f,.1f,MathF.Pow(lumpMap,.8f))*(i==lumps-1?.65f:1f);if(lumps%2==1&&i==lumps-1)rad*=.5f;st.Floats[i]=rad;}
            if(st.Segs.Length!=6){st.Segs=new Vector2[6];st.LastSegs=new Vector2[6];st.SegVels=new Vector2[6];}
            for(int i=0;i<6;i++){Vector2 q=st.Pos+RandomUnit(ref st.Rng)*Next01(ref st.Rng);st.Segs[i]=st.LastSegs[i]=q;st.SegVels[i]=Vector2.Zero;}
            for(int i=0;i<lumps;i++){Vector2 q=st.Pos+RandomUnit(ref st.Rng)*Next01(ref st.Rng);st.ExtraPos[i]=st.ExtraLast[i]=q;st.ExtraVel[i]=Vector2.Zero;}
        }
    }

    private Vector2 TracePomegranateRoot(LevelDocument doc,Vector2 fruitPos,Vector2 generateDirection,int attachIndex)
    {
        Vector2 step=generateDirection*(attachIndex*5f),pos=fruitPos,stuck=Vector2.Zero;bool hit=false;int guard=0;
        while(pos.X>0&&pos.Y>0&&pos.X<RainWorldRoomSpace.RuntimeWidth(doc)*20f&&pos.Y<RainWorldRoomSpace.RuntimeHeight(doc)*20f&&guard++<4096){if(WorldSolid(doc,pos)){stuck=pos;hit=true;break;}pos+=step;}
        if(!hit)return stuck;Vector2 probe=stuck-step;bool r=WorldSolid(doc,probe+new Vector2(10,0)),u=WorldSolid(doc,probe+new Vector2(0,10)),d=WorldSolid(doc,probe-new Vector2(0,10)),l=WorldSolid(doc,probe-new Vector2(10,0));
        int tx=(int)MathF.Floor(probe.X/20f),ty=(int)MathF.Floor(probe.Y/20f);if(r&&!l)stuck.X=(tx+1)*20f;else if(u&&!d)stuck.Y=(ty+1)*20f-20f;else if(d&&!u)stuck.Y=(ty+1)*20f;else if(l&&!r)stuck.X=tx*20f;return stuck;
    }

    private static void SettleSourceDownStalk(ConsumableRuntimeState st,Vector2 direction,float yForce,float directionForce)
    {
        // WaterNut / DandelionPeach / FlareBomb Stalk ctors call Update(false) 100 times.
        // Reproduce that authored rest-shape without advancing the item itself.
        int n=st.Segs.Length;if(n==0)return;
        for(int pass=0;pass<100;pass++)
        {
            for(int i=0;i<n;i++)
            {
                st.LastSegs[i]=st.Segs[i];
                if(i==0){st.Segs[i]=st.Root;st.SegVels[i]=Vector2.Zero;}
                else if(i==n-1){st.Segs[i]=st.Pos;st.SegVels[i]=Vector2.Zero;}
                else{st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.7f;st.SegVels[i].Y+=yForce;st.SegVels[i]+=direction*(directionForce*(1f-(i+1f)/n));}
                if(i<n-1){Vector2 d=st.Segs[i]-st.Segs[i+1];float l=d.Length();if(l>.0001f){Vector2 c=d/l*((15f-l)*.5f);st.Segs[i]+=c;st.SegVels[i]+=c;st.Segs[i+1]-=c;st.SegVels[i+1]-=c;}}
                if(i<n-2){Vector2 d=SafeNormalize(st.Segs[i]-st.Segs[i+2],Vector2.UnitY)*1.5f;st.SegVels[i]+=d;st.SegVels[i+2]-=d;}
                if(i==0){st.Segs[i]=st.Root;st.SegVels[i]=Vector2.Zero;}
            }
        }
        Array.Copy(st.Segs,st.LastSegs,n);
    }

    private void StepPassiveConsumableBody(LevelDocument doc,ConsumableRuntimeState st,PhysicalDef pd,float bodyRad)
    {
        st.Pos+=st.Vel;st.Vel*=pd.Air;st.Vel.Y-=pd.Gravity;float tangent=Math.Clamp(pd.Surface*2f,0f,1f),stop=1f+9f*(1f-pd.Bounce);
        Vector2 down=st.Pos-new Vector2(0,bodyRad),up=st.Pos+new Vector2(0,bodyRad),left=st.Pos-new Vector2(bodyRad,0),right=st.Pos+new Vector2(bodyRad,0);
        if(WorldSolid(doc,down)){int y=(int)MathF.Floor(down.Y/20f);st.Pos.Y=(y+1)*20f+bodyRad+.01f;if(st.Vel.Y<0){st.Vel.Y=MathF.Abs(st.Vel.Y)*pd.Bounce;if(st.Vel.Y<pd.Gravity||st.Vel.Y<stop)st.Vel.Y=0;}st.Vel.X*=tangent;}
        if(WorldSolid(doc,up)){int y=(int)MathF.Floor(up.Y/20f);st.Pos.Y=y*20f-bodyRad-.01f;if(st.Vel.Y>0){st.Vel.Y=-MathF.Abs(st.Vel.Y)*pd.Bounce;if(MathF.Abs(st.Vel.Y)<stop)st.Vel.Y=0;}st.Vel.X*=tangent;}
        if(WorldSolid(doc,left)){int x=(int)MathF.Floor(left.X/20f);st.Pos.X=(x+1)*20f+bodyRad+.01f;if(st.Vel.X<0){st.Vel.X=MathF.Abs(st.Vel.X)*pd.Bounce;if(MathF.Abs(st.Vel.X)<stop)st.Vel.X=0;}st.Vel.Y*=tangent;}
        if(WorldSolid(doc,right)){int x=(int)MathF.Floor(right.X/20f);st.Pos.X=x*20f-bodyRad-.01f;if(st.Vel.X>0){st.Vel.X=-MathF.Abs(st.Vel.X)*pd.Bounce;if(MathF.Abs(st.Vel.X)<stop)st.Vel.X=0;}st.Vel.Y*=tangent;}
        if(MathF.Abs(st.Vel.X)<.0001f)st.Vel.X=0;if(MathF.Abs(st.Vel.Y)<.0001f)st.Vel.Y=0;
    }

    private void PushPreviewPartOutOfTerrain(LevelDocument doc,ref Vector2 pos,ref Vector2 vel,float rad)
    {
        Vector2 down=pos-new Vector2(0,rad),up=pos+new Vector2(0,rad),left=pos-new Vector2(rad,0),right=pos+new Vector2(rad,0);
        if(WorldSolid(doc,down)){int y=(int)MathF.Floor(down.Y/20f);pos.Y=(y+1)*20f+rad+.01f;if(vel.Y<0)vel.Y=0;}
        if(WorldSolid(doc,up)){int y=(int)MathF.Floor(up.Y/20f);pos.Y=y*20f-rad-.01f;if(vel.Y>0)vel.Y=0;}
        if(WorldSolid(doc,left)){int x=(int)MathF.Floor(left.X/20f);pos.X=(x+1)*20f+rad+.01f;if(vel.X<0)vel.X=0;}
        if(WorldSolid(doc,right)){int x=(int)MathF.Floor(right.X/20f);pos.X=x*20f-rad-.01f;if(vel.X>0)vel.X=0;}
    }

    private void StepRootedFlower(ConsumableRuntimeState st,PhysicalDef pd,bool karma)
    {
        if(!st.Attached||st.Segs.Length<4||st.Meta.Length<2)return;int n=st.Segs.Length;float wanted=karma?5f:2.5f,bend=karma?2.3f:3.3f;Vector2 hover=st.Meta[0];float hoverDir=st.Meta[1].X;
        for(int i=0;i<n;i++){st.LastSegs[i]=st.Segs[i];st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.95f;}
        void ConnectSourceIndex(int si)
        {
            int ai=n-1-si;if(ai<0||ai>=n)return;if(si==0){Vector2 d=st.Pos-st.Segs[ai];float l=d.Length();if(l>.0001f){Vector2 dir=d/l,c=dir*(l-wanted);st.Segs[ai]+=c;st.SegVels[ai]+=c;}return;}int bi=ai+1;if(bi>=n)return;Vector2 dd=st.Segs[bi]-st.Segs[ai];float ll=dd.Length();if(ll>.0001f){Vector2 dir=dd/ll,c=dir*((ll-wanted)*.5f);st.Segs[ai]+=c;st.SegVels[ai]+=c;st.Segs[bi]-=c;st.SegVels[bi]-=c;}
        }
        for(int si=0;si<n;si++)ConnectSourceIndex(si);for(int si=n-1;si>=0;si--)ConnectSourceIndex(si);
        for(int si=0;si<Math.Min(4,n);si++)
        {
            int ai=n-1-si;float w=InvLerp(4f,0f,si);Vector2 target=st.Pos-st.Rotation*((3+si)*5f),a=SafeNormalize(st.Pos-st.Segs[ai],Vector2.UnitY),b=SafeNormalize(st.Pos-target,Vector2.UnitY);float dot=Math.Clamp(Vector2.Dot(a,b),-1f,1f),follow=InvLerp(1f,-1f,dot)*w;if(!karma)st.SegVels[ai]-=st.Rotation*w;st.SegVels[ai]=Vector2.Lerp(st.SegVels[ai],st.Pos-st.LastPos,follow);st.SegVels[ai]+=(target-st.Segs[ai])/(3f+27f*InvLerp(-1f,1f,dot))*w;st.Segs[ai]+=(target-st.Segs[ai])/(3f+57f*InvLerp(-1f,1f,dot))*w;
        }
        for(int si=0;si<n;si++)ConnectSourceIndex(si);for(int si=n-1;si>=0;si--)ConnectSourceIndex(si);st.Segs[0]=st.Root;st.SegVels[0]=Vector2.Zero;st.Vel.Y+=pd.Gravity;st.Vel*=.7f;st.Vel+=(hover-st.Pos)/20f;st.Rotation=DegVec(RwDeg(st.Pos-st.Root)+hoverDir);
        for(int aidx=0;aidx<=n-3;aidx++){Vector2 dir=SafeNormalize(st.Segs[aidx]-st.Segs[aidx+2],Vector2.UnitY);st.SegVels[aidx]+=dir*bend;st.SegVels[aidx+2]-=dir*bend;}
    }

    private void StepPomegranate(LevelDocument doc,ConsumableRuntimeState st)
    {
        if(st.Meta.Length<2||st.Floats.Length<3)return;float size=st.Floats[0];Vector2 rootA=st.Meta[0],rootB=st.Meta[1];
        void StepStalk(Vector2[] segs,Vector2[] last,Vector2[] vels,Vector2 root,float conn,int side)
        {
            if(segs==null||segs.Length==0)return;Vector2 attach=st.Pos+RwPerpendicular(st.Rotation)*(side*-18f*size);
            void Connect(bool forward)
            {
                int i=forward?0:segs.Length-1;while(i>=0&&i<segs.Length)
                {
                    if(i==0){Vector2 dd=root-segs[0];float ll=dd.Length();if(ll>conn&&ll>.0001f){Vector2 c=dd/ll*(ll-conn);segs[0]+=c;vels[0]+=c;}}
                    else
                    {
                        Vector2 dd=segs[i-1]-segs[i];float ll=dd.Length();if(ll>conn&&ll>.0001f){Vector2 c=dd/ll*(ll-conn);segs[i]+=c*.75f;vels[i]+=c*.75f;segs[i-1]-=c*.75f;vels[i-1]-=c*.75f;}
                        if(i==segs.Length-1){dd=attach-segs[i];ll=dd.Length();if(ll>conn&&ll>.0001f){Vector2 c=dd/ll*(ll-conn);segs[i]+=c*.875f;vels[i]+=c*.875f;st.Vel-=c*.25f;}}
                    }
                    i+=forward?1:-1;
                }
            }
            Connect(true);Connect(false);for(int i=0;i<segs.Length;i++){last[i]=segs[i];segs[i]+=vels[i];vels[i]*=.98f;vels[i].Y-=.9f;if(i>0&&i<segs.Length-1)PushPreviewPartOutOfTerrain(doc,ref segs[i],ref vels[i],3f);}Connect(false);Connect(true);
        }
        StepStalk(st.Segs,st.LastSegs,st.SegVels,rootA,st.Floats[1],-1);StepStalk(st.ExtraPos,st.ExtraLast,st.ExtraVel,rootB,st.Floats[2],1);
        if(st.Segs.Length>0&&st.ExtraPos.Length>0)
        {
            Vector2 between=SafeNormalize(st.ExtraPos[0]-st.Segs[0],Vector2.UnitX),target=RwPerpendicular(between);float ratio=(st.Floats.Length>4)?(st.Floats[3]-st.Floats[4])/Math.Max(1f,st.Floats[3]+st.Floats[4]):0f;Vector2 idle=st.Aux.Length>0?st.Aux[0]-new Vector2(ratio*7.5f,0):target;target=SafeNormalize(Vector2.Lerp(target,idle,.05f),target);st.Rotation=SafeNormalize(Vector2.Lerp(st.Rotation,target,.2f),target);
        }
    }

    private void StepFirecrackerPlant(LevelDocument doc,ConsumableRuntimeState st,PhysicalDef pd)
    {
        if(st.Segs.Length!=8||st.ExtraPos.Length==0)return;bool attached=st.Attached;
        // FirecrackerPlant.Part.Update: integrate/damp first. Terrain collision only exists after
        // growPos is gone; the attached plant deliberately lets its Parts pass through terrain.
        for(int i=0;i<st.Segs.Length;i++)
        {
            st.LastSegs[i]=st.Segs[i];st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.95f;
            if(!attached){PushPreviewPartOutOfTerrain(doc,ref st.Segs[i],ref st.SegVels[i],0f);st.SegVels[i].Y-=InvLerp(0f,st.Segs.Length-1f,i)*.4f;}
        }
        for(int i=0;i<st.ExtraPos.Length;i++)
        {
            st.ExtraLast[i]=st.ExtraPos[i];st.ExtraPos[i]+=st.ExtraVel[i];st.ExtraVel[i]*=.95f;
            float rad=st.Floats.Length>i?st.Floats[i]:1.5f;if(!attached)PushPreviewPartOutOfTerrain(doc,ref st.ExtraPos[i],ref st.ExtraVel[i],rad);
            int c=Math.Min(st.Segs.Length-1,i/2);float ang=c!=0?RwDeg(st.Segs[c-1]-st.Segs[c]):RwDeg(st.Segs[c]-st.Segs[c+1]);Vector2 push=RwRotate(st.Aux[i],ang);st.ExtraVel[i]+=push;st.SegVels[c]-=push;if(!attached)st.ExtraVel[i].Y-=.9f;
        }
        void ConnectSeg(int i)
        {
            const float want=5f;if(i==3){Vector2 d=st.Pos-st.Segs[i];float l=d.Length();if(l>.0001f){Vector2 dir=d/l,c=dir*((want-l)*.9f),b=dir*((want-l)*.1f);st.Segs[i]-=c;st.SegVels[i]-=c;st.Pos+=b;st.Vel+=b;}}
            if(i<=0)return;Vector2 dd=st.Segs[i-1]-st.Segs[i];float ll=dd.Length();if(ll>.0001f){Vector2 dir=dd/ll,c=dir*((want-ll)*.5f);st.Segs[i]-=c;st.SegVels[i]-=c;st.Segs[i-1]+=c;st.SegVels[i-1]+=c;}
        }
        void ConnectLump(int i)
        {
            int c=Math.Min(st.Segs.Length-1,i/2);float rad=st.Floats.Length>i?st.Floats[i]:1.5f,want=rad*1.1f+.2f;Vector2 d=st.Segs[c]-st.ExtraPos[i];float l=d.Length();if(l>.0001f){Vector2 q=d/l*((want-l)*.5f);st.ExtraPos[i]-=q;st.ExtraVel[i]-=q;st.Segs[c]+=q;st.SegVels[c]+=q;}
            float max=6f+MathF.Abs(c-3)*5f,bd=Vector2.Distance(st.ExtraPos[i],st.Pos);if(bd>max&&bd>.0001f){Vector2 dir=(st.Pos-st.ExtraPos[i])/bd,a=dir*((max-bd)*.9f),b=dir*((max-bd)*.1f);st.ExtraPos[i]-=a;st.ExtraVel[i]-=a;st.Pos+=b;st.Vel+=b;}
        }
        for(int i=0;i<8;i++)ConnectSeg(i);for(int i=7;i>=0;i--)ConnectSeg(i);for(int i=0;i<st.ExtraPos.Length;i++)ConnectLump(i);
        for(int i=2;i<8;i++){Vector2 d=SafeNormalize(st.Segs[i-2]-st.Segs[i],Vector2.UnitY);st.SegVels[i]-=d*8.5f;st.SegVels[i-2]+=d*8.5f;}
        for(int i=0;i<8;i++)ConnectSeg(i);for(int i=7;i>=0;i--)ConnectSeg(i);for(int i=0;i<st.ExtraPos.Length;i++)ConnectLump(i);
        if(attached)
        {
            st.Segs[^1]=st.Root-new Vector2(0,7f);st.SegVels[^1]=Vector2.Zero;st.Vel.Y+=pd.Gravity;st.Vel+=(st.Root+new Vector2(0,30)-st.Pos)/100f;float dl=Vector2.Distance(st.Pos,st.Root);if(dl>50f)st.Pos=st.Root+SafeNormalize(st.Pos-st.Root,Vector2.UnitY)*50f;
        }
        else
        {
            // FirecrackerPlant.Update when growPos is null and the chunk is airborne.
            st.Rotation=SafeNormalize(st.Rotation+(st.Pos-st.Segs[2]),Vector2.UnitY);
        }
        if(attached)st.Rotation=SafeNormalize(st.Pos-st.Segs[Math.Min(2,st.Segs.Length-1)],Vector2.UnitY);
    }

    private void StepFlyLurePlant(LevelDocument doc,ConsumableRuntimeState st,PhysicalDef pd)
    {
        if(st.Segs.Length!=6||st.ExtraPos.Length==0)return;bool attached=st.Attached;
        for(int i=0;i<6;i++)
        {
            st.LastSegs[i]=st.Segs[i];st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.88f;
            if(!attached){PushPreviewPartOutOfTerrain(doc,ref st.Segs[i],ref st.SegVels[i],0f);st.SegVels[i].Y-=InvLerp(0f,5f,i)*.4f;}
        }
        for(int i=0;i<st.ExtraPos.Length;i++)
        {
            st.ExtraLast[i]=st.ExtraPos[i];st.ExtraPos[i]+=st.ExtraVel[i];st.ExtraVel[i]*=.88f;float rad=st.Floats.Length>i?st.Floats[i]:1.5f;if(!attached)PushPreviewPartOutOfTerrain(doc,ref st.ExtraPos[i],ref st.ExtraVel[i],rad);
            int c=Math.Min(5,i/2);float ang=c!=0?RwDeg(st.Segs[c-1]-st.Segs[c]):RwDeg(st.Segs[c]-st.Segs[c+1]);Vector2 push=RwRotate(st.Aux[i],ang);st.ExtraVel[i]+=push;st.SegVels[c]-=push;if(!attached)st.ExtraVel[i].Y-=.9f;
        }
        void ConnectSeg(int i){const float want=4f;if(i==3){Vector2 d=st.Pos-st.Segs[i];float l=d.Length();if(l>.0001f){Vector2 dir=d/l,a=dir*((want-l)*.95f),b=dir*((want-l)*.05f);st.Segs[i]-=a;st.SegVels[i]-=a;st.Pos+=b;st.Vel+=b;}}if(i<=0)return;Vector2 dd=st.Segs[i-1]-st.Segs[i];float ll=dd.Length();if(ll>.0001f){Vector2 q=dd/ll*((want-ll)*.5f);st.Segs[i]-=q;st.SegVels[i]-=q;st.Segs[i-1]+=q;st.SegVels[i-1]+=q;}}
        void ConnectLump(int i){int c=Math.Min(5,i/2);float want=(st.Floats.Length>i?st.Floats[i]:1.5f)*4.5f+1.8f;Vector2 d=st.Segs[c]-st.ExtraPos[i];float l=d.Length();if(l>.0001f){Vector2 q=d/l*((want-l)*.5f);st.ExtraPos[i]-=q;st.ExtraVel[i]-=q;st.Segs[c]+=q;st.SegVels[c]+=q;}}
        for(int i=0;i<6;i++)ConnectSeg(i);for(int i=5;i>=0;i--)ConnectSeg(i);for(int i=0;i<st.ExtraPos.Length;i++)ConnectLump(i);for(int i=2;i<6;i++){Vector2 d=SafeNormalize(st.Segs[i-2]-st.Segs[i],Vector2.UnitY);st.SegVels[i]-=d*8.5f;st.SegVels[i-2]+=d*8.5f;}for(int i=0;i<6;i++)ConnectSeg(i);for(int i=5;i>=0;i--)ConnectSeg(i);for(int i=0;i<st.ExtraPos.Length;i++)ConnectLump(i);
        if(attached){st.Segs[^1]=st.Root-new Vector2(0,6f);st.SegVels[^1]=Vector2.Zero;st.Vel.Y+=pd.Gravity;st.Vel+=(st.Root+new Vector2(0,30)-st.Pos)/100f;float dl=Vector2.Distance(st.Pos,st.Root);if(dl>50f)st.Pos=st.Root+SafeNormalize(st.Pos-st.Root,Vector2.UnitY)*50f;}
        // FlyLure has no separate rotation field in source; this is only the preview body axis.
        st.Rotation=SafeNormalize(st.Pos-st.Segs[2],Vector2.UnitY);
    }

    private void StepBubbleGrass(LevelDocument doc,ConsumableRuntimeState st,PhysicalDef pd)
    {
        if(st.Segs.Length!=6||st.ExtraPos.Length<2)return;bool attached=st.Attached;int lumps=st.ExtraPos.Length/2;
        for(int i=0;i<6;i++)
        {
            st.LastSegs[i]=st.Segs[i];st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.95f;
            if(!attached){PushPreviewPartOutOfTerrain(doc,ref st.Segs[i],ref st.SegVels[i],1f);st.SegVels[i].Y-=InvLerp(0f,5f,i)*.4f;}
        }
        for(int i=0;i<lumps;i++)
        {
            int bubble=i*2,end=i*2+1,c=st.Meta.Length>i?Math.Clamp((int)st.Meta[i].X,0,4):0;st.ExtraLast[bubble]=st.ExtraPos[bubble];st.ExtraLast[end]=st.ExtraPos[end];st.ExtraPos[bubble]+=st.ExtraVel[bubble];st.ExtraPos[end]+=st.ExtraVel[end];st.ExtraVel[bubble]*=.95f;st.ExtraVel[end]*=.95f;
            float bubbleRad=st.Floats.Length>i*2+1?st.Floats[i*2+1]:4f;if(!attached){PushPreviewPartOutOfTerrain(doc,ref st.ExtraPos[bubble],ref st.ExtraVel[bubble],bubbleRad);PushPreviewPartOutOfTerrain(doc,ref st.ExtraPos[end],ref st.ExtraVel[end],1f);}
            Vector2 v=SafeNormalize(st.Segs[c]-st.Segs[Math.Min(5,c+1)],Vector2.UnitY);st.ExtraVel[end]+=v*.1f;st.ExtraVel[bubble]-=v*.05f;Vector2 rd=RwRotate(st.Aux[i],RwDeg(v));st.ExtraVel[bubble]+=rd*.6f;st.ExtraVel[end]-=rd*.1f;st.SegVels[c]-=rd*.1f;
            // Preview starts with oxygenLeft=1, therefore t=1 for every bubble. In air this is +0.1.
            st.ExtraVel[bubble].Y+=.1f;
        }
        void ConnectSeg(int i){const float want=2f;if(i==0){Vector2 d=st.Pos-st.Segs[0];float l=d.Length();if(l>.0001f){Vector2 dir=d/l,a=dir*((want-l)*.9f),b=dir*((want-l)*.1f);st.Segs[0]-=a;st.SegVels[0]-=a;st.Pos+=b;st.Vel+=b;}}if(i<=0)return;Vector2 dd=st.Segs[i-1]-st.Segs[i];float ll=dd.Length();if(ll>.0001f){Vector2 q=dd/ll*((want-ll)*.5f);st.Segs[i]-=q;st.SegVels[i]-=q;st.Segs[i-1]+=q;st.SegVels[i-1]+=q;}}
        void ConnectLump(int i){int bubble=i*2,end=i*2+1,c=st.Meta.Length>i?Math.Clamp((int)st.Meta[i].X,0,4):0;float want=st.Floats.Length>i*2?st.Floats[i*2]:6f;Vector2 d=st.Segs[c]-st.ExtraPos[end];float l=d.Length();if(l>.0001f){Vector2 q=d/l*((want-l)*.5f);st.ExtraPos[end]-=q;st.ExtraVel[end]-=q;st.Segs[c]+=q;st.SegVels[c]+=q;}d=st.ExtraPos[end]-st.ExtraPos[bubble];l=d.Length();if(l>.0001f){Vector2 q=d/l*((want-l)*.5f);st.ExtraPos[bubble]-=q;st.ExtraVel[bubble]-=q;st.ExtraPos[end]+=q;st.ExtraVel[end]+=q;}float max=want*2f,bd=Vector2.Distance(st.ExtraPos[bubble],st.Pos);if(bd>max&&bd>.0001f){Vector2 dir=(st.Pos-st.ExtraPos[bubble])/bd,a=dir*((max-bd)*.8f),b=dir*((max-bd)*.2f);st.ExtraPos[bubble]-=a;st.ExtraVel[bubble]-=a;st.Pos+=b;st.Vel+=b;}}
        for(int i=0;i<6;i++)ConnectSeg(i);for(int i=5;i>=0;i--)ConnectSeg(i);for(int i=0;i<lumps;i++)ConnectLump(i);for(int i=2;i<6;i++){Vector2 d=SafeNormalize(st.Segs[i-2]-st.Segs[i],Vector2.UnitY);st.SegVels[i]-=d*8.5f;st.SegVels[i-2]+=d*8.5f;}for(int i=0;i<6;i++)ConnectSeg(i);for(int i=5;i>=0;i--)ConnectSeg(i);for(int i=0;i<lumps;i++)ConnectLump(i);
        if(attached){st.Segs[^1]=st.Root-new Vector2(0,7f);st.SegVels[^1]=Vector2.Zero;st.Vel.Y+=pd.Gravity;st.Vel=Vector2.Lerp(st.Vel,(st.Root+new Vector2(0,20)-st.Pos)/20f,.2f);float dl=Vector2.Distance(st.Pos,st.Root);if(dl>50f)st.Pos=st.Root+SafeNormalize(st.Pos-st.Root,Vector2.UnitY)*50f;}
        st.Rotation=SafeNormalize(st.Pos-st.Segs[0],Vector2.UnitY);
    }

    private void StepFixedGrowPlant(ConsumableRuntimeState st,PhysicalDef pd,bool fire)
    {
        int n=st.Segs.Length;if(!st.Attached||n==0)return;float wanted=fire?5f:2f,bodyTargetY=fire?30f:20f;int bodyIndex=fire?3:0;
        for(int i=0;i<n;i++){st.LastSegs[i]=st.Segs[i];st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.95f;}
        void Connect(int i)
        {
            if(i==bodyIndex){Vector2 d=st.Pos-st.Segs[i];float l=d.Length();if(l>.0001f){Vector2 dir=d/l,c=dir*((wanted-l)*.9f);st.Segs[i]-=c;st.SegVels[i]-=c;Vector2 b=dir*((wanted-l)*.1f);st.Pos+=b;st.Vel+=b;}}
            if(i<=0)return;Vector2 dd=st.Segs[i-1]-st.Segs[i];float ll=dd.Length();if(ll>.0001f){Vector2 c=dd/ll*((wanted-ll)*.5f);st.Segs[i]-=c;st.SegVels[i]-=c;st.Segs[i-1]+=c;st.SegVels[i-1]+=c;}
        }
        for(int i=0;i<n;i++)Connect(i);for(int i=n-1;i>=0;i--)Connect(i);
        for(int i=2;i<n;i++){Vector2 d=SafeNormalize(st.Segs[i]-st.Segs[i-2],Vector2.UnitY);st.SegVels[i]-=d*8.5f;st.SegVels[i-2]+=d*8.5f;}
        for(int i=0;i<n;i++)Connect(i);for(int i=n-1;i>=0;i--)Connect(i);
        st.Segs[^1]=st.Root-new Vector2(0,7f);st.SegVels[^1]=Vector2.Zero;
        // PhysicalObject.Update already applied gravity. The rooted source immediately cancels it and
        // applies its authored hover spring; this is what keeps the fruit planted instead of bouncing.
        st.Vel.Y+=pd.Gravity;
        if(fire)st.Vel+=(st.Root+new Vector2(0,bodyTargetY)-st.Pos)/100f;
        else st.Vel=Vector2.Lerp(st.Vel,(st.Root+new Vector2(0,bodyTargetY)-st.Pos)/20f,.2f);
        float dl=Vector2.Distance(st.Pos,st.Root);if(dl>50f)st.Pos=st.Root+SafeNormalize(st.Pos-st.Root,Vector2.UnitY)*50f;
        if(n>bodyIndex)st.Rotation=SafeNormalize(st.Pos-st.Segs[bodyIndex],Vector2.UnitY);
    }

    private static float ConsumableSCurve(float x,float k)
    {
        x=x*2f-1f;if(x<0f){x=MathF.Abs(1f+x);return k*x/(k-x+1f)*.5f;}k=-1f-k;return .5f+k*x/(k-x+1f)*.5f;
    }

    private void StepSporePlant(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st,PhysicalDef pd)
    {
        int n=st.Segs.Length;if(!st.Attached||n==0||st.Floats.Length<15)return;float stalkLength=st.Floats[0],conn=st.Floats[1],cycles=st.Floats[2],side=st.Floats[3],coil=st.Floats[4],coilGoal=st.Floats[5],coilGoalGoal=st.Floats[6],coilSin=st.Floats[7],coilMode=st.Floats[8],coilModeGoal=st.Floats[9],coilSinSpeed=st.Floats[10];Vector2 stalkDir=new(st.Floats[11],st.Floats[12]),baseDir=SafeNormalize(new Vector2(st.Floats[13],st.Floats[14]),Vector2.UnitY);
        st.Vel.Y+=pd.Gravity;st.Vel*=.8f;st.Vel-=(st.Pos-o.Pos)/30f;st.Vel.Y+=1.05f;st.SegVels[^1].Y-=1.95f;
        void Connect(bool forward)
        {
            int i=forward?0:n-1;while(i>=0&&i<n){if(i==0){Vector2 d=st.Root-st.Segs[0];float l=d.Length();if(l>conn&&l>.0001f){Vector2 c=d/l*(l-conn);st.Segs[0]+=c;st.SegVels[0]+=c;}}else{Vector2 d=st.Segs[i-1]-st.Segs[i];float l=d.Length();if(l>conn&&l>.0001f){Vector2 c=d/l*(l-conn);st.Segs[i]+=c*.5f;st.SegVels[i]+=c*.5f;st.Segs[i-1]-=c*.5f;st.SegVels[i-1]-=c*.5f;}if(i==n-1){d=st.Pos-st.Segs[i];l=d.Length();if(l>.0001f){Vector2 c=d/l*(l-12f);st.Segs[i]+=c*.65f;st.SegVels[i]+=c*.65f;st.Vel-=c*.35f;}}}i+=forward?1:-1;}
        }
        for(int i=0;i<n;i++)st.LastSegs[i]=st.Segs[i];Connect(true);Connect(false);Vector2 per=RwPerpendicular(baseDir)*side;
        for(int i=0;i<n;i++)
        {
            float f=n<=1?0f:i/(float)(n-1),t=MathF.Pow(Math.Clamp(coil,0f,1f),Lerp(.5f,3.5f,f));st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.94f;st.SegVels[i].Y+=3.6f*MathF.Pow(Math.Clamp(1f-MathF.Sin(f*MathF.PI),0f,1f),3f)*(1f-t);st.SegVels[i]+=SafeNormalize(st.Root-st.Segs[i],Vector2.Zero)*(Lerp(-.5f,.7f,t)*f);st.SegVels[i]+=per*(MathF.Sin(f*MathF.PI*Lerp(1.25f,.75f,t)*cycles)*Lerp(3f,5f,t)*MathF.Sin(MathF.Sqrt(Math.Max(0,f))*MathF.PI));st.SegVels[i]-=baseDir*(MathF.Sqrt(InvLerp(.75f,1f,f))*1.5f);st.SegVels[i].Y+=InvLerp(st.Root.Y+stalkLength/4f,st.Root.Y,st.Segs[i].Y)*5f;if(i>1){Vector2 d=SafeNormalize(st.Segs[i]-st.Segs[i-2],Vector2.UnitY);st.SegVels[i]-=d*.6f;st.SegVels[i-2]+=d*.6f;}
        }
        float target=Lerp(coilGoal,.5f+.5f*MathF.Sin(coilSin),ConsumableSCurve(coilMode,.2f));coil=Lerp(coil,target,.06f);coilSin+=Lerp(.007f,.013f,coilSinSpeed);coilGoal=Lerp(coilGoal,coilGoalGoal,.001f);coilMode=Lerp(coilMode,coilModeGoal,.001f);Connect(false);Connect(true);st.Rotation=SafeNormalize(st.Pos-st.Segs[^1],Vector2.UnitY);
        st.Floats[4]=coil;st.Floats[5]=coilGoal;st.Floats[7]=coilSin;st.Floats[8]=coilMode;
    }

    private static Vector2 ConsumableSlerpDir(Vector2 a,Vector2 b,float t)
    {
        a=SafeNormalize(a,Vector2.UnitY);b=SafeNormalize(b,Vector2.UnitY);t=Math.Clamp(t,0f,1f);float dot=Math.Clamp(Vector2.Dot(a,b),-1f,1f);
        if(dot>.9995f)return SafeNormalize(Vector2.Lerp(a,b,t),a);
        if(dot<-.9995f){Vector2 p=new(-a.Y,a.X);float ang=MathF.PI*t;return SafeNormalize(a*MathF.Cos(ang)+p*MathF.Sin(ang),a);}
        float th=MathF.Acos(dot),sn=MathF.Sin(th);return SafeNormalize(a*(MathF.Sin((1f-t)*th)/sn)+b*(MathF.Sin(t*th)/sn),a);
    }

    private void StepMoonCloak(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st)
    {
        // MoreSlugcats.MoonCloak.Update(), placed/unconsumed branch. The editor has no player pickup,
        // so free remains false and chunk 0 is re-pinned to AbstractConsumable.pos every tick.
        const float r=8f;const int divs=11;Vector2 home=TileCenter((int)MathF.Floor(o.Pos.X/20f),(int)MathF.Floor(o.Pos.Y/20f));
        // Source order is important: MoonCloak pins chunk0/zeros its velocity and gives chunk1
        // (2,0)+RNV BEFORE PhysicalObject.Update. BodyChunk.Update then applies gravity, air friction,
        // integration/collision to BOTH chunks, and BodyChunkConnection.Update runs afterwards.
        st.Pos=home;st.Vel=Vector2.Zero;st.SecondaryVel=new Vector2(2f,0f)+RandomUnit(ref st.Rng);
        void StepChunk(ref Vector2 pos,ref Vector2 last,ref Vector2 vel)
        {
            last=pos;vel.Y-=.9f;vel*=.999f;pos+=vel;float tangent=.4f,stop=8.2f;
            Vector2 down=pos-new Vector2(0,r),up=pos+new Vector2(0,r),left=pos-new Vector2(r,0),right=pos+new Vector2(r,0);
            if(WorldSolid(doc,down)){int y=(int)MathF.Floor(down.Y/20f);pos.Y=(y+1)*20f+r+.01f;if(vel.Y<0){vel.Y=MathF.Abs(vel.Y)*.2f;if(vel.Y<.9f||vel.Y<stop)vel.Y=0;}vel.X*=tangent;}
            if(WorldSolid(doc,up)){int y=(int)MathF.Floor(up.Y/20f);pos.Y=y*20f-r-.01f;if(vel.Y>0){vel.Y=-MathF.Abs(vel.Y)*.2f;if(MathF.Abs(vel.Y)<stop)vel.Y=0;}vel.X*=tangent;}
            if(WorldSolid(doc,left)){int x=(int)MathF.Floor(left.X/20f);pos.X=(x+1)*20f+r+.01f;if(vel.X<0){vel.X=MathF.Abs(vel.X)*.2f;if(MathF.Abs(vel.X)<stop)vel.X=0;}vel.Y*=tangent;}
            if(WorldSolid(doc,right)){int x=(int)MathF.Floor(right.X/20f);pos.X=x*20f-r-.01f;if(vel.X>0){vel.X=-MathF.Abs(vel.X)*.2f;if(MathF.Abs(vel.X)<stop)vel.X=0;}vel.Y*=tangent;}
        }
        // st.LastPos is assigned by StepConsumable before this method; BodyChunk.Update overwrites
        // chunk0.lastPos after the pre-pin, so mirror that here with a local last value.
        Vector2 chunk0Last=st.Pos;StepChunk(ref st.Pos,ref chunk0Last,ref st.Vel);StepChunk(ref st.SecondaryPos,ref st.SecondaryLast,ref st.SecondaryVel);
        Vector2 d=st.SecondaryPos-st.Pos;float len=d.Length();if(len>.0001f)
        {
            Vector2 dir=d/len;float signed=18f-len;
            // PhysicalObject.BodyChunkConnection.Update, Normal, elasticity=.9, weightSymmetry=.3.
            Vector2 c1=dir*(signed*.3f*.9f),c2=dir*(signed*.7f*.9f);
            st.Pos-=c1;st.Vel-=c1;st.SecondaryPos+=c2;st.SecondaryVel+=c2;
        }
        if(st.ExtraPos.Length!=divs*divs||st.ExtraLast.Length!=divs*divs||st.ExtraVel.Length!=divs*divs)
        {
            st.ExtraPos=new Vector2[divs*divs];st.ExtraLast=new Vector2[divs*divs];st.ExtraVel=new Vector2[divs*divs];for(int i=0;i<divs*divs;i++)st.ExtraPos[i]=st.ExtraLast[i]=st.Pos;
        }
        Vector2 bodyPos=st.Pos,bodyDir=SafeNormalize(st.Pos-st.SecondaryPos,Vector2.UnitY),perp=new(-bodyDir.Y,bodyDir.X);
        Vector2 Ideal(int x,int y)
        {
            float tx=x/(float)(divs-1),ty=y/(float)(divs-1);Vector2 pp=perp*Lerp(.6f,1.1f,ty);if(ty<.1f)pp=Vector2.Zero;
            return bodyPos+pp*(Lerp(-1f,1f,tx)*Lerp(5f,11f,ty))+bodyDir*(Lerp(5f,-18f,ty)*(1f+MathF.Sin(MathF.PI*tx)*.35f*Lerp(-1f,1f,ty)));
        }
        // clothPoints[x,y,*] is flattened as x*divs+y, exactly as DrawSprites indexes it.
        for(int x=0;x<divs;x++)for(int y=0;y<divs;y++)
        {
            int i=x*divs+y;float ty=y/(float)(divs-1);st.ExtraLast[i]=st.ExtraPos[i];st.ExtraPos[i]+=st.ExtraVel[i];st.ExtraVel[i]*=.999f;st.ExtraVel[i].Y-=.9f;
            Vector2 ideal=Ideal(x,y);Vector2 toward=SafeNormalize(ideal-st.SecondaryPos,bodyDir);st.ExtraVel[i]+=ConsumableSlerpDir(-bodyDir,toward,ty)*.02f;
            float dist=Vector2.Distance(st.ExtraPos[i],ideal),max=Lerp(0f,9f,ty);Vector2 toIdeal=SafeNormalize(ideal-st.ExtraPos[i],Vector2.Zero);
            if(dist>max){Vector2 c=(dist-max)*toIdeal;st.ExtraPos[i]+=c;st.ExtraVel[i]+=c;}
            for(int k=0;k<4;k++)
            {
                int nx=x+(k==0?1:k==1?-1:0),ny=y+(k==2?1:k==3?-1:0);if(nx<0||ny<0||nx>=divs||ny>=divs)continue;int j=nx*divs+ny;
                float cur=Vector2.Distance(st.ExtraPos[i],st.ExtraPos[j]),want=Vector2.Distance(ideal,Ideal(nx,ny));Vector2 link=SafeNormalize(st.ExtraPos[j]-st.ExtraPos[i],Vector2.Zero)*((want-cur)*.05f);st.ExtraVel[i]-=link;st.ExtraVel[j]+=link;
            }
        }
        st.Rotation=bodyDir;st.Attached=true;st.Root=home;
    }

    private void StepConsumable(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st)
    {
        st.LastPos=st.Pos;st.LastRotation=st.Rotation;var pd=ConsumablePhysical(o.Type);
        if(o.Type.Equals("MoonCloak",StringComparison.OrdinalIgnoreCase)){StepMoonCloak(doc,o,st);return;}
        if(o.Type.Equals("DataPearl",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("UniqueDataPearl",StringComparison.OrdinalIgnoreCase))
        {
            StepDataPearlGlimmer(o,st);
            // PearlReader.MovePearl disables terrain collision and owns the chunk position while held.
            // Keep the independent consumable body solver from pulling the pearl out of the reader claw.
            if(st.Captured){st.Vel=Vector2.UnitY;return;}
        }
        if(o.Type.Equals("HangingPearls",StringComparison.OrdinalIgnoreCase)) StepHangingPearlGlimmers(st);
        if(o.Type.Equals("GlowWeed",StringComparison.OrdinalIgnoreCase))
        {
            st.GlowCounter+=Lerp(.01f,.2f,Next01(ref st.Rng));
            // GlowWeed.Stalk displacements continuously drift toward seeded targets; the last
            // displacement also drives the fruit rotation. LillyPuck uses fixed seeded offsets.
            if(st.Aux.Length==st.Meta.Length)for(int i=0;i<st.Aux.Length;i++){if(Vector2.Distance(st.Aux[i],st.Meta[i])<2f){Vector2 q=RandomUnit(ref st.Rng)*3f;q.Y*=.5f;if(MathF.Sign(q.X)==MathF.Sign(st.Aux[i].X))q.X*=-1f;st.Meta[i]=q;}st.Aux[i]=Vector2.Lerp(st.Aux[i],st.Meta[i],.01f);}
        }
        if(o.Type.Equals("Lantern",StringComparison.OrdinalIgnoreCase)&&st.Floats.Length>=6)
        {
            for(int k=0;k<2;k++){int b=k*3;st.Floats[b+1]=st.Floats[b];st.Floats[b]+=MathF.Pow(Next01(ref st.Rng),3f)*.1f*(Next01(ref st.Rng)<.5f?-1f:1f);float target=st.Floats[b+2];st.Floats[b]=Lerp(st.Floats[b],target,.05f);if(MathF.Abs(st.Floats[b]-target)>.033333335f)st.Floats[b]+=MathF.Sign(target-st.Floats[b])*.033333335f;if(Next01(ref st.Rng)<.2f)st.Floats[b+2]=1f+MathF.Pow(Next01(ref st.Rng),3f)*.2f*(Next01(ref st.Rng)<.5f?-1f:1f);st.Floats[b+2]=Lerp(st.Floats[b+2],1f,.01f);}
        }
        if((o.Type.Equals("SeedCob",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("DeadSeedCob",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("RottenSeedCob",StringComparison.OrdinalIgnoreCase))&&st.ExtraPos.Length>0&&st.Floats.Length>=5)
        {
            float conn=st.Floats[0];Vector2 cobDir=SafeNormalize(new Vector2(st.Floats[3],st.Floats[4]),Vector2.UnitY),p2=st.Pos+cobDir*conn;float ang=RwDeg(p2-st.Pos);
            for(int i=0;i<st.ExtraPos.Length;i++){st.ExtraLast[i]=st.ExtraPos[i];st.ExtraPos[i]+=st.ExtraVel[i];st.ExtraVel[i]*=.9f;Vector2 d=p2-st.ExtraPos[i];float l=d.Length(),want=st.Meta.Length>i?st.Meta[i].Y:conn*.2f;if(l>.0001f){Vector2 corr=d/l*(l-want);st.ExtraPos[i]+=corr;st.ExtraVel[i]+=corr;}st.ExtraVel[i]+=DegVec(ang+Lerp(-45f,45f,i/(float)Math.Max(1,st.ExtraPos.Length-1)));}
        }
        if(o.Type.Equals("RotFlyPaper",StringComparison.OrdinalIgnoreCase)){StepRotFlyPaper(doc,o,st);return;}
        if(o.Type.Equals("GooieDuck",StringComparison.OrdinalIgnoreCase)){StepGooieDuck(doc,o,st,pd);return;}
        bool rootedFlower=o.Type.Equals("Mushroom",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("KarmaFlower",StringComparison.OrdinalIgnoreCase);bool fixedGrow=o.Type.Equals("FirecrackerPlant",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("BubbleGrass",StringComparison.OrdinalIgnoreCase);bool sporePlant=o.Type.Equals("SporePlant",StringComparison.OrdinalIgnoreCase);bool sourceFlyPlant=o.Type.Equals("FlyLure",StringComparison.OrdinalIgnoreCase);bool dynamicStalk=st.Attached&&(SourceDownStalkType(o.Type)||SourceRopeType(o.Type)||rootedFlower||fixedGrow||sourceFlyPlant||sporePlant||o.Type.Equals("Pomegranate",StringComparison.OrdinalIgnoreCase));
        bool hardAttached=st.Attached&&!dynamicStalk&&(UpRootType(o.Type)||DownRootType(o.Type)||GroundGrowType(o.Type)||o.Type.Equals("Pomegranate",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("NeedleEgg",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("GooieDuck",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("SlimeMold",StringComparison.OrdinalIgnoreCase));
        if(!hardAttached)
        {
            float bodyRad=o.Type.Equals("Pomegranate",StringComparison.OrdinalIgnoreCase)&&st.Floats.Length>0?20f*st.Floats[0]:pd.Rad;StepPassiveConsumableBody(doc,st,pd,bodyRad);
        }
        else
        {
            if((o.Type.Equals("KarmaFlower",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("Mushroom",StringComparison.OrdinalIgnoreCase))&&st.Attached){/* hover target initialized from vanilla TryRoot */}
            else if((o.Type.Equals("FirecrackerPlant",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("FlyLure",StringComparison.OrdinalIgnoreCase))&&st.Attached)st.Pos=st.Root+new Vector2(0,30);
            else if(o.Type.Equals("BubbleGrass",StringComparison.OrdinalIgnoreCase)&&st.Attached)st.Pos=st.Root+new Vector2(0,20);
            else if(o.Type.Equals("SlimeMold",StringComparison.OrdinalIgnoreCase)&&st.Attached){/* SlimeMold stuckPos spring owns body position */}
            else st.Pos=o.Pos;
        }
        if(o.Type.Equals("Pomegranate",StringComparison.OrdinalIgnoreCase)){StepPomegranate(doc,st);return;}
        if(o.Type.Equals("FirecrackerPlant",StringComparison.OrdinalIgnoreCase)){StepFirecrackerPlant(doc,st,pd);return;}
        if(o.Type.Equals("BubbleGrass",StringComparison.OrdinalIgnoreCase)){StepBubbleGrass(doc,st,pd);return;}
        if(o.Type.Equals("FlyLure",StringComparison.OrdinalIgnoreCase)){StepFlyLurePlant(doc,st,pd);return;}
        if(sporePlant&&st.Attached){StepSporePlant(doc,o,st,pd);return;}
        if(rootedFlower&&st.Attached)StepRootedFlower(st,pd,o.Type.Equals("KarmaFlower",StringComparison.OrdinalIgnoreCase));else{Vector2 targetRot=st.Attached?SafeNormalize(st.Root-st.Pos,Vector2.UnitY):SafeNormalize(new Vector2(st.Vel.X*.08f,1),Vector2.UnitY);st.Rotation=SafeNormalize(Vector2.Lerp(st.Rotation,targetRot,.15f),Vector2.UnitY);}
        if(o.Type.Equals("SlimeMold",StringComparison.OrdinalIgnoreCase)){StepSlimeMold(doc,o,st);return;}
        // PuffBall.Update: free 5px tail with the exact two-pass ConnectSegment weighting (0.52/0.48).
        if(o.Type.Equals("PuffBall",StringComparison.OrdinalIgnoreCase)&&st.Segs.Length>0)
        {
            int last=Math.Max(1,st.Segs.Length-1);
            for(int i=0;i<st.Segs.Length;i++)
            {
                float num=i/(float)last;st.LastSegs[i]=st.Segs[i];st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=Lerp(1f,.85f,num);
                Vector2 drift=new(Math.Clamp(st.Pos.X-st.Segs[i].X,-2f,2f)/400f,.25f);st.SegVels[i]+=Vector2.Lerp(st.Rotation*5f,drift*(1f-num),MathF.Pow(num,.01f));st.SegVels[i].Y+=.01f;
                PuffConnect(i);
            }
            for(int i=st.Segs.Length-1;i>=0;i--)PuffConnect(i);
            void PuffConnect(int i)
            {
                if(i==0){Vector2 rootDelta=st.Pos-st.Segs[0];float rootLen=rootDelta.Length();if(rootLen>.0001f){Vector2 rootDir=rootDelta/rootLen;float rootCorrection=5f-rootLen;st.Segs[0]-=rootDir*rootCorrection;st.SegVels[0]-=rootDir*rootCorrection;}return;}
                Vector2 d=st.Segs[i-1]-st.Segs[i];float l=d.Length();if(l<.0001f)return;Vector2 dir=d/l;float delta=5f-l;Vector2 a=dir*(delta*.52f),b=dir*(delta*.48f);st.Segs[i]-=a;st.SegVels[i]-=a;st.Segs[i-1]+=b;st.SegVels[i-1]+=b;
            }
        }
        bool sourceDown=SourceDownStalkType(o.Type);
        bool sourceRope=SourceRopeType(o.Type);
        bool sourceFly=o.Type.Equals("FlyLure",StringComparison.OrdinalIgnoreCase);
        if(sourceDown&&st.Attached&&st.Segs.Length>0)
        {
            Vector2 drift=st.Floats.Length>=3?new Vector2(st.Floats[^2],st.Floats[^1]):(st.Floats.Length>=2?new Vector2(st.Floats[0],st.Floats[1]):Vector2.Zero);bool flare=o.Type.Equals("FlareBomb",StringComparison.OrdinalIgnoreCase);float yForce=flare?1.8f:.3f,dirForce=flare?1.4f:.4f;
            for(int i=0;i<st.Segs.Length;i++){st.LastSegs[i]=st.Segs[i];if(i==0){st.Segs[i]=st.Root;st.SegVels[i]=Vector2.Zero;}else if(i==st.Segs.Length-1){st.Segs[i]=st.Pos;st.SegVels[i]=Vector2.Zero;}else{st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.7f;st.SegVels[i].Y+=yForce;st.SegVels[i]+=drift*(dirForce*(1f-(i+1f)/st.Segs.Length));}if(i<st.Segs.Length-1){Vector2 d=st.Segs[i]-st.Segs[i+1];float l=d.Length();if(l>.0001f){Vector2 c=d/l*((15f-l)*.5f);st.Segs[i]+=c;st.SegVels[i]+=c;st.Segs[i+1]-=c;st.SegVels[i+1]-=c;}}if(i<st.Segs.Length-2){Vector2 d=SafeNormalize(st.Segs[i]-st.Segs[i+2],Vector2.UnitY)*1.5f;st.SegVels[i]+=d;st.SegVels[i+2]-=d;}if(i==0){st.Segs[i]=st.Root;st.SegVels[i]=Vector2.Zero;}}
            st.Vel.Y+=pd.Gravity;st.Vel*=.6f;st.Vel+=(o.Pos-st.Pos)/20f;st.Rotation=st.Segs.Length>1?SafeNormalize(st.Pos-st.Segs[^2],Vector2.UnitY):st.Rotation;
        }
        if(sourceRope&&st.Attached&&st.Segs.Length>0)
        {
            float rope=Math.Max(1,Vector2.Distance(st.Root,o.Pos)),conn=rope/MathF.Pow(st.Segs.Length,1.1f);
            void Connect(bool forward){int i=forward?0:st.Segs.Length-1;while(i>=0&&i<st.Segs.Length){if(i==0){Vector2 d=st.Root-st.Segs[0];float l=d.Length();if(l>conn&&l>.0001f){Vector2 c=d/l*(l-conn);st.Segs[0]+=c;st.SegVels[0]+=c;}}if(i>0){Vector2 d=st.Segs[i-1]-st.Segs[i];float l=d.Length();if(l>conn&&l>.0001f){Vector2 c=d/l*(l-conn);st.Segs[i]+=c*.5f;st.SegVels[i]+=c*.5f;st.Segs[i-1]-=c*.5f;st.SegVels[i-1]-=c*.5f;}}if(i==st.Segs.Length-1){Vector2 d=st.Pos-st.Segs[i];float l=d.Length();if(l>conn&&l>.0001f){Vector2 c=d/l*(l-conn);st.Segs[i]+=c*.75f;st.SegVels[i]+=c*.75f;st.Vel-=c*.25f;}}i+=forward?1:-1;}}
            Connect(true);Connect(false);float ropeGravity=DownRopeType(o.Type)?.9f:-.9f;for(int i=0;i<st.Segs.Length;i++){st.LastSegs[i]=st.Segs[i];st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.99f;st.SegVels[i].Y+=ropeGravity;}Connect(false);Connect(true);
            if(o.Type.Equals("GlowWeed",StringComparison.OrdinalIgnoreCase)&&st.Aux.Length==st.Segs.Length&&st.Aux.Length>0)
                st.Rotation=SafeNormalize(Vector2.Lerp(st.Rotation,new Vector2(st.Aux[^1].X*.5f,1f),.4f),Vector2.UnitY);
            else if(o.Type.Equals("LillyPuck",StringComparison.OrdinalIgnoreCase))
                // LillyPuck.Update overwrites Stalk.setRotation while free: DegToVec(180 + firstChunk.vel.x*5).
                // That is the orientation actually seen by DrawSprites after the room update.
                st.Rotation=DegVec(180f+st.Vel.X*5f);
            else st.Rotation=SafeNormalize(st.Segs[^1]-st.Pos,Vector2.UnitY);
        }
        if(sourceFly&&st.Attached&&st.Segs.Length==6&&st.ExtraPos.Length>0)
        {
            for(int i=0;i<6;i++){st.LastSegs[i]=st.Segs[i];st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.88f;}for(int i=0;i<st.ExtraPos.Length;i++){st.ExtraLast[i]=st.ExtraPos[i];st.ExtraPos[i]+=st.ExtraVel[i];st.ExtraVel[i]*=.88f;int c=Math.Min(5,i/2);Vector2 baseDir=c!=0?SafeNormalize(st.Segs[c-1]-st.Segs[c],Vector2.UnitY):SafeNormalize(st.Segs[1]-st.Segs[0],Vector2.UnitY);Vector2 push=RwRotate(st.Aux[i],RwDeg(baseDir));st.ExtraVel[i]+=push;st.SegVels[c]-=push;}
            void FlyConnectSeg(int i){float want=4f;if(i==3){Vector2 d=st.Pos-st.Segs[i];float l=d.Length();if(l>.0001f){Vector2 c=d/l*(want-l);st.Segs[i]-=c*.95f;st.SegVels[i]-=c*.95f;st.Pos+=c*.05f;st.Vel+=c*.05f;}}if(i>0){Vector2 d=st.Segs[i-1]-st.Segs[i];float l=d.Length();if(l>.0001f){Vector2 c=d/l*(want-l)*.5f;st.Segs[i]-=c;st.SegVels[i]-=c;st.Segs[i-1]+=c;st.SegVels[i-1]+=c;}}}
            void FlyConnectLump(int i){int c=Math.Min(5,i/2);float want=(st.Floats[i]*4.5f+1.8f);Vector2 d=st.Segs[c]-st.ExtraPos[i];float l=d.Length();if(l>.0001f){Vector2 q=d/l*((want-l)*.5f);st.ExtraPos[i]-=q;st.ExtraVel[i]-=q;st.Segs[c]+=q;st.SegVels[c]+=q;}}
            for(int i=0;i<6;i++)FlyConnectSeg(i);for(int i=5;i>=0;i--)FlyConnectSeg(i);for(int i=0;i<st.ExtraPos.Length;i++)FlyConnectLump(i);for(int i=2;i<6;i++){Vector2 d=SafeNormalize(st.Segs[i-2]-st.Segs[i],Vector2.UnitY)*8.5f;st.SegVels[i]-=d;st.SegVels[i-2]+=d;}for(int i=0;i<6;i++)FlyConnectSeg(i);for(int i=5;i>=0;i--)FlyConnectSeg(i);for(int i=0;i<st.ExtraPos.Length;i++)FlyConnectLump(i);st.Segs[^1]=st.Root-new Vector2(0,6);st.SegVels[^1]=Vector2.Zero;
        }
        if(st.Segs.Length>0&&st.Attached&&!sourceDown&&!sourceRope&&!sourceFly&&!rootedFlower)
        {
            float conn=Math.Max(2,Vector2.Distance(st.Root,st.Pos)/Math.Max(1,st.Segs.Length));for(int pass=0;pass<2;pass++)
            {
                for(int i=0;i<st.Segs.Length;i++){st.LastSegs[i]=st.Segs[i];if(i==0){st.Segs[i]=st.Root;st.SegVels[i]=Vector2.Zero;}else{st.Segs[i]+=st.SegVels[i];bool soft=o.Type.Equals("WaterNut",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("FlareBomb",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("DandelionPeach",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("GlowWeed",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("LillyPuck",StringComparison.OrdinalIgnoreCase);st.SegVels[i]*=soft ? .7f : .99f;st.SegVels[i].Y+=DownRootType(o.Type) ? .3f : -.9f;}}
                for(int i=1;i<st.Segs.Length;i++){Vector2 d=st.Segs[i]-st.Segs[i-1];float l=d.Length();if(l>conn&&l>.001f){Vector2 c=d/l*(l-conn)*.5f;st.Segs[i]-=c;st.Segs[i-1]+=c;}}
                st.Segs[^1]=st.Pos;
            }
        }
        if(o.Type.Equals("HangingPearls",StringComparison.OrdinalIgnoreCase)&&st.Segs.Length>0)
        {
            // Child DataPearls update first, then HangingPearlString performs a forward constraint
            // pass, Attach(), reverse pass and Attach() again. connectionRads are constructor samples.
            for(int i=0;i<st.Segs.Length;i++)
            {
                st.LastSegs[i]=st.Segs[i];st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.999f;st.SegVels[i].Y-=.9f;
                // Hanging pearls are moved to collisionLayer 0, but still retain terrain collision.
                const float rad=5f,bounce=.4f,surface=.4f,gravity=.9f;float stop=1f+9f*(1f-bounce),tangent=Math.Clamp(surface*2f,0f,1f);Vector2 q=st.Segs[i];
                if(WorldSolid(doc,q-new Vector2(0,rad))){int y=(int)MathF.Floor((q.Y-rad)/20f);st.Segs[i].Y=(y+1)*20f+rad+.01f;if(st.SegVels[i].Y<0){st.SegVels[i].Y=MathF.Abs(st.SegVels[i].Y)*bounce;if(st.SegVels[i].Y<gravity||st.SegVels[i].Y<stop)st.SegVels[i].Y=0;}st.SegVels[i].X*=tangent;}
                if(WorldSolid(doc,q+new Vector2(0,rad))){int y=(int)MathF.Floor((q.Y+rad)/20f);st.Segs[i].Y=y*20f-rad-.01f;if(st.SegVels[i].Y>0){st.SegVels[i].Y=-MathF.Abs(st.SegVels[i].Y)*bounce;if(MathF.Abs(st.SegVels[i].Y)<stop)st.SegVels[i].Y=0;}st.SegVels[i].X*=tangent;}
                if(WorldSolid(doc,q-new Vector2(rad,0))){int x=(int)MathF.Floor((q.X-rad)/20f);st.Segs[i].X=(x+1)*20f+rad+.01f;if(st.SegVels[i].X<0){st.SegVels[i].X=MathF.Abs(st.SegVels[i].X)*bounce;if(MathF.Abs(st.SegVels[i].X)<stop)st.SegVels[i].X=0;}st.SegVels[i].Y*=tangent;}
                if(WorldSolid(doc,q+new Vector2(rad,0))){int x=(int)MathF.Floor((q.X+rad)/20f);st.Segs[i].X=x*20f-rad-.01f;if(st.SegVels[i].X>0){st.SegVels[i].X=-MathF.Abs(st.SegVels[i].X)*bounce;if(MathF.Abs(st.SegVels[i].X)<stop)st.SegVels[i].X=0;}st.SegVels[i].Y*=tangent;}
            }
            void Pair(int a,int b,float max)
            {
                if(a<0||b<0||a>=st.Segs.Length||b>=st.Segs.Length)return;Vector2 d=st.Segs[a]-st.Segs[b];float l=d.Length();if(l<=max||l<.0001f)return;Vector2 c=d/l*((max-l)*.5f);st.Segs[a]+=c;st.SegVels[a]+=c;st.Segs[b]-=c;st.SegVels[b]-=c;
            }
            void AttachFirst()
            {
                float max=st.Floats.Length>0?st.Floats[0]:40f;Vector2 d=st.Segs[0]-o.Pos;float l=d.Length();if(l<.0001f)return;Vector2 c=d/l*(max-l);st.Segs[0]+=c;st.SegVels[0]+=c;
            }
            for(int i=1;i<st.Segs.Length;i++)Pair(i,i-1,st.Floats.Length>i?st.Floats[i]:40f);AttachFirst();
            // Vanilla reverse loop intentionally indexes connectionRads[index], not index+1.
            for(int i=st.Segs.Length-2;i>=0;i--)Pair(i,i+1,st.Floats.Length>i?st.Floats[i]:40f);AttachFirst();
        }
    }

    private void StepGooieDuck(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st,PhysicalDef pd)
    {
        st.Pos+=st.Vel;st.Vel*=pd.Air;st.Vel.Y-=.1f;const float r=8f,bounce=.5f,surface=.7f,gravity=.1f;float stop=1f+9f*(1f-bounce),tangent=Math.Clamp(surface*2f,0f,1f);Vector2 down=st.Pos-new Vector2(0,r),up=st.Pos+new Vector2(0,r),left=st.Pos-new Vector2(r,0),right=st.Pos+new Vector2(r,0);
        if(WorldSolid(doc,down)){int y=(int)MathF.Floor(down.Y/20f);st.Pos.Y=(y+1)*20f+r+.01f;if(st.Vel.Y<0){st.Vel.Y=MathF.Abs(st.Vel.Y)*bounce;if(st.Vel.Y<gravity||st.Vel.Y<stop)st.Vel.Y=0;}st.Vel.X*=tangent;}if(WorldSolid(doc,up)){int y=(int)MathF.Floor(up.Y/20f);st.Pos.Y=y*20f-r-.01f;if(st.Vel.Y>0){st.Vel.Y=-MathF.Abs(st.Vel.Y)*bounce;if(MathF.Abs(st.Vel.Y)<stop)st.Vel.Y=0;}st.Vel.X*=tangent;}if(WorldSolid(doc,left)){int x=(int)MathF.Floor(left.X/20f);st.Pos.X=(x+1)*20f+r+.01f;if(st.Vel.X<0){st.Vel.X=MathF.Abs(st.Vel.X)*bounce;if(MathF.Abs(st.Vel.X)<stop)st.Vel.X=0;}st.Vel.Y*=tangent;}if(WorldSolid(doc,right)){int x=(int)MathF.Floor(right.X/20f);st.Pos.X=x*20f-r-.01f;if(st.Vel.X>0){st.Vel.X=-MathF.Abs(st.Vel.X)*bounce;if(MathF.Abs(st.Vel.X)<stop)st.Vel.X=0;}st.Vel.Y*=tangent;}
        Vector2 home=st.Root;float dist=Vector2.Distance(st.Pos,home);st.Rotation=SafeNormalize(home+new Vector2(0,50)-st.Pos,Vector2.UnitY);if(dist>1f)st.Vel+=SafeNormalize(home-st.Pos,Vector2.Zero)/1.3f;st.Vel*=.98f;if(dist<4f&&st.Vel.Length()<2f)st.Vel*=.5f;st.GooiePulserA+=.02f;st.GooiePulserB+=.01f;st.GooiePulserA+=MathF.Sin(st.GooiePulserB)/100f;
    }

    private static Vector4 C(float r,float g,float b,float a=1)=>new(r,g,b,a);
    private static Vector4 WithA(Vector4 c,float a){c.W=a;return c;}
    private static float RwDeg(Vector2 v)=>MathF.Atan2(v.X,v.Y)*180f/MathF.PI;
    private static Vector4 Hsl(float h,float s,float l,float a=1)
    {
        h=h-MathF.Floor(h);float q=l<.5f?l*(1+s):l+s-l*s,p=2*l-q;float Hue(float t){if(t<0)t+=1;if(t>1)t-=1;if(t<1f/6)return p+(q-p)*6*t;if(t<.5f)return q;if(t<2f/3)return p+(q-p)*(2f/3-t)*6;return p;}return new(Hue(h+1f/3),Hue(h),Hue(h-1f/3),a);
    }


    private static float InvLerp(float a,float b,float v)=>Math.Abs(b-a)<.00001f?0f:Math.Clamp((v-a)/(b-a),0f,1f);
    private static Vector4 Lerp3(Vector4 a,Vector4 b,float t)=>Vector4.Lerp(a,b,Math.Clamp(t,0,1));

    // DataPearl.UniquePearlMainColor / UniquePearlHighLightColor, Rain World 1.11.8.
    // Unknown/Misc intentionally returns the generic .7 gray selected by ApplyPalette.
    private static Vector4 PearlMainColor(string type,uint seed)
    {
        string t=(type??"Misc").Trim();
        if(t.Equals("Misc2",StringComparison.OrdinalIgnoreCase))return C(1f,.6f,.9f);
        if(t.Equals("PebblesPearl",StringComparison.OrdinalIgnoreCase))
        {
            int v=(int)(seed%3);return v==1?C(.7f,.7f,.7f):(v==2?C(.01f,.01f,.01f):C(1f,.478431374f,.007843138f));
        }
        if(t.Equals("SI_west",StringComparison.OrdinalIgnoreCase)||t.Equals("SI_top",StringComparison.OrdinalIgnoreCase)||t.Equals("SI_chat3",StringComparison.OrdinalIgnoreCase)||t.Equals("SI_chat4",StringComparison.OrdinalIgnoreCase)||t.Equals("SI_chat5",StringComparison.OrdinalIgnoreCase))return C(.01f,.01f,.01f);
        switch(t.ToLowerInvariant())
        {
            case "spearmasterpearl":return C(.04f,.01f,.04f);case "su_filt":return C(1f,.75f,.9f);case "dm":return C(.956862748f,.921568632f,.20784314f);case "lc":return Hsl(.34f,1f,.2f);case "lc_second":return C(.6f,0,0);case "oe":return C(.549019635f,.368627459f,.8f);case "ms":return C(.8156863f,.894117653f,.270588249f);case "rm":return C(.384313732f,.184313729f,.9843137f);case "rivulet_stomach":return C(.5882353f,.870588243f,.627451f);case "cl":return C(.484313726f,.284313738f,1f);case "vs":return C(.53f,.05f,.92f);case "broadcastmisc":return C(.9f,.7f,.8f);
            case "waua":return C(.95f,.2f,.1f);case "wora":return Lerp3(C(.5f,.9f,.1f),C(.7f,.7f,.7f),.3f);case "drone":return C(.9f,.7f,.5f);case "abstract":return C(0,.45f,.45f);case "text_audio_talkshow":return C(.8f,.08f,.65f);case "text_stardust":return C(.35f,.9f,.65f);case "text_notionofself":return C(.4f,.75f,.4f);case "text_kitesday":return C(.95f,.65f,.02f);case "text_secret":return C(.5f,.2f,.6f);case "text_contempt":return Lerp3(C(.8f,.15f,.3f),C(.7f,.7f,.7f),.6f);
            case "audio_jam1":return Lerp3(C(.384313732f,.184313729f,.9843137f),C(.7f,.7f,.7f),.13f);case "audio_jam2":return Lerp3(C(.384313732f,.184313729f,.9843137f),C(.7f,.7f,.7f),.2f);case "audio_jam3":return Lerp3(C(.384313732f,.184313729f,.9843137f),C(.7f,.7f,.7f),.08f);case "audio_jam4":return Lerp3(C(.384313732f,.184313729f,.9843137f),C(.7f,.7f,.7f),.05f);case "audio_groove":return Lerp3(C(.384313732f,.184313729f,.9843137f),C(.7f,.7f,.7f),.17f);case "audio_voicewind1":return Lerp3(C(.45f,.15f,.8f),C(.7f,.7f,.7f),.05f);case "audio_voicewind2":return Lerp3(C(.45f,.15f,.8f),C(.7f,.7f,.7f),.1f);
            case "cc":return C(.9f,.6f,.1f);case "ds":return C(0,.7f,.1f);case "gw":return C(0,.7f,.5f);case "hi":return C(.007843138f,.196078435f,1f);case "lf_bottom":return C(1,.1f,.1f);case "lf_west":return C(1,0,.3f);case "sb_filtration":return C(.1f,.5f,.5f);case "sh":return C(.2f,0,.1f);case "sl_bridge":return C(.4f,.1f,.9f);case "sl_moon":return C(.9f,.95f,.2f);case "sb_ravine":return C(.01f,.01f,.01f);case "su":return C(.5f,.6f,.9f);case "uw":return C(.4f,.6f,.4f);case "sl_chimney":return C(1,0,.55f);case "red_stomach":return C(.6f,1,.9f);
            default:return C(.7f,.7f,.7f);
        }
    }
    private static bool PearlHighlightColor(string type,out Vector4 c)
    {
        string t=(type??"").Trim().ToLowerInvariant();
        switch(t)
        {
            case "misc2":c=Vector4.One;return true;case "si_chat3":c=C(.4f,.1f,.6f);return true;case "si_chat4":c=C(.4f,.6f,.1f);return true;case "si_chat5":c=C(.6f,.1f,.4f);return true;case "spearmasterpearl":c=C(.95f,0,0);return true;case "rm":c=C(1,0,0);return true;case "lc_second":c=C(.8f,.8f,0);return true;case "cl":c=C(1,0,0);return true;case "vs":c=C(1,0,1);return true;case "broadcastmisc":c=C(.4f,.9f,.4f);return true;
            case "waua":c=C(1,.4f,.3f);return true;case "wora":c=Lerp3(C(.8f,1,.5f),Vector4.One,.3f);return true;case "drone":c=C(1,.9f,.8f);return true;case "abstract":c=C(.7f,.58f,.58f);return true;case "text_audio_talkshow":case "text_stardust":case "text_notionofself":case "text_kitesday":case "text_secret":case "text_contempt":c=C(.1f,.1f,.1f);return true;
            case "audio_jam1":c=Lerp3(C(.45f,1,0),Vector4.One,.13f);return true;case "audio_jam2":c=Lerp3(C(1,.8f,0),Vector4.One,.2f);return true;case "audio_jam3":c=Lerp3(C(0,1,.55f),Vector4.One,.08f);return true;case "audio_jam4":c=Lerp3(C(1,0,1),Vector4.One,.05f);return true;case "audio_groove":c=Lerp3(C(1,.4f,.5f),Vector4.One,.17f);return true;case "audio_voicewind1":c=Lerp3(C(.35f,0,.2f),Vector4.One,.05f);return true;case "audio_voicewind2":c=Lerp3(C(.35f,.2f,0),Vector4.One,.1f);return true;
            case "cc":c=C(1,1,0);return true;case "gw":c=C(.5f,1,.5f);return true;case "hi":c=C(.5f,.8f,1);return true;case "sh":c=C(1,.2f,.6f);return true;case "si_top":c=C(.1f,.4f,.6f);return true;case "si_west":c=C(.1f,.6f,.4f);return true;case "sl_bridge":c=C(1,.4f,1);return true;case "sb_ravine":c=C(.6f,.1f,.4f);return true;case "uw":c=C(1,.7f,1);return true;case "sl_chimney":c=C(.8f,.3f,1);return true;case "red_stomach":c=Vector4.One;return true;default:c=default;return false;
        }
    }
    private void StepSlimeMold(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st)
    {
        // SlimeMold.Update, bites=3 resting preview.  Every endpoint has the source .98 damping,
        // -0.9 gravity, parent/body distance constraint and rotated procedural push vector.
        int n=st.ExtraPos.Length;if(n==0)return;
        for(int i=0;i<n;i++)
        {
            st.ExtraLast[i]=st.ExtraPos[i];st.ExtraPos[i]+=st.ExtraVel[i];st.ExtraVel[i]*=.98f;st.ExtraVel[i].Y-=.9f;int parent=(int)st.Meta[i].X;float want=st.Meta[i].Y;
            if(parent<0||parent>=n)
            {
                Vector2 d=st.Pos-st.ExtraPos[i];float dist=d.Length();if(dist>.0001f){Vector2 vec=d/dist*((want-dist)*.9f);st.ExtraPos[i]-=vec;st.ExtraVel[i]-=vec;}if(!st.Attached)st.ExtraVel[i]-=st.Rotation*2f;
            }
            else
            {
                Vector2 d=st.ExtraPos[parent]-st.ExtraPos[i];float dist=d.Length();if(dist>.0001f){Vector2 vec=d/dist*((want-dist)*.5f);st.ExtraPos[i]-=vec;st.ExtraVel[i]-=vec;st.ExtraPos[parent]+=vec;st.ExtraVel[parent]+=vec;}Vector2 push=RwRotate(st.Aux[i],RwDeg(st.Rotation));st.ExtraVel[i]+=push;st.ExtraVel[parent]-=push;if(!st.Attached)st.ExtraVel[i]-=st.Rotation*Lerp(2f,0f,InvLerp(4f,12f,Vector2.Distance(st.ExtraPos[i],st.Pos)));
            }
            // Source uses a 3 px terrain collision radius for slime strands.
            Vector2 q=st.ExtraPos[i];const float r=3f;
            if(WorldSolid(doc,q-new Vector2(0,r))){int y=(int)MathF.Floor((q.Y-r)/20f);st.ExtraPos[i].Y=(y+1)*20f+r+.01f;if(st.ExtraVel[i].Y<0)st.ExtraVel[i].Y=0;}
            if(WorldSolid(doc,q+new Vector2(0,r))){int y=(int)MathF.Floor((q.Y+r)/20f);st.ExtraPos[i].Y=y*20f-r-.01f;if(st.ExtraVel[i].Y>0)st.ExtraVel[i].Y=0;}
            if(WorldSolid(doc,q-new Vector2(r,0))){int x=(int)MathF.Floor((q.X-r)/20f);st.ExtraPos[i].X=(x+1)*20f+r+.01f;if(st.ExtraVel[i].X<0)st.ExtraVel[i].X=0;}
            if(WorldSolid(doc,q+new Vector2(r,0))){int x=(int)MathF.Floor((q.X+r)/20f);st.ExtraPos[i].X=x*20f-r-.01f;if(st.ExtraVel[i].X>0)st.ExtraVel[i].X=0;}
        }
        if(st.Attached)
        {
            Vector2 d=st.Root-st.Pos;float dist=d.Length();if(dist>.0001f){Vector2 dir=d/dist,vec=dir*((dist-7f)*.2f);st.Vel+=vec;st.Pos+=vec;st.Rotation=-dir;}
            Vector2 grav=o.Pos-st.Pos;st.Vel+=SafeNormalize(grav,Vector2.Zero)*(grav.Length()*.02f);st.Pos+=st.Vel;st.Vel*=.999f;st.Vel.Y-=.9f;
            int si=Math.Clamp(st.SlimeStuckIndex,0,n-1);st.ExtraPos[si]=st.Root;st.ExtraVel[si]=Vector2.Zero;for(int i=0;i<n;i++)if(i!=si){float dd=Vector2.Distance(st.Root,st.ExtraPos[i]);if(dd>3f){Vector2 away=SafeNormalize(st.ExtraPos[i]-st.Root,Vector2.Zero);st.ExtraVel[i]+=away*Lerp(6f,0f,InvLerp(3f,24f,dd));}}
        }
    }

    private void StepDataPearlGlimmer(IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st)
    {
        st.LastGlimmer=st.Glimmer;st.Glimmer=MathF.Sin(st.GlimmerProg*MathF.PI)*Next01(ref st.Rng);
        string pt=FieldString(o,"pearlType","Misc");
        if(pt.Equals("PebblesPearl",StringComparison.OrdinalIgnoreCase))return;
        if(st.GlimmerProg<1f)st.GlimmerProg=Math.Min(1f,st.GlimmerProg+st.GlimmerSpeed);
        else if(st.GlimmerWait>0)st.GlimmerWait--;
        else{st.GlimmerWait=20+(int)(Next01(ref st.Rng)*20f);st.GlimmerProg=0;st.GlimmerSpeed=1f/Lerp(5f,15f,Next01(ref st.Rng));}
    }

    private void StepHangingPearlGlimmers(ConsumableRuntimeState st)
    {
        int n=Math.Min(st.Segs.Length,st.PearlGlimmer.Length);
        for(int i=0;i<n;i++)
        {
            st.PearlLastGlimmer[i]=st.PearlGlimmer[i];
            st.PearlGlimmer[i]=MathF.Sin(st.PearlProg[i]*MathF.PI)*Next01(ref st.Rng);
            if(st.PearlProg[i]<1f)st.PearlProg[i]=Math.Min(1f,st.PearlProg[i]+st.PearlSpeed[i]);
            else if(st.PearlWait[i]>0)st.PearlWait[i]--;
            else{st.PearlWait[i]=20+(int)(Next01(ref st.Rng)*20f);st.PearlProg[i]=0;st.PearlSpeed[i]=1f/Lerp(5f,15f,Next01(ref st.Rng));}
        }
    }

    private static bool TileSolidSafe(LevelDocument doc,int x,int y)=>RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y)&&TileAnySolid(doc,x,y);
    private static readonly (int x,int y)[] FourDirs={(1,0),(-1,0),(0,1),(0,-1)};
    private static readonly (int x,int y)[] EightDirs={(1,0),(-1,0),(0,1),(0,-1),(1,1),(1,-1),(-1,1),(-1,-1)};
    private static bool TileRayClear(LevelDocument doc,int ax,int ay,int bx,int by)
    {
        int dx=Math.Abs(bx-ax),sx=ax<bx?1:-1,dy=-Math.Abs(by-ay),sy=ay<by?1:-1,err=dx+dy,x=ax,y=ay;
        while(true){if(!(x==ax&&y==ay)&&TileSolidSafe(doc,x,y))return false;if(x==bx&&y==by)return true;int e2=2*err;if(e2>=dy){err+=dy;x+=sx;}if(e2<=dx){err+=dx;y+=sy;}}
    }
    private static bool ExactSolidBoundary(LevelDocument doc,Vector2 a,Vector2 b,out Vector2 hit)
    {
        const int steps=32;Vector2 prev=a;bool ps=WorldSolid(doc,prev);
        for(int i=1;i<=steps;i++){Vector2 q=Vector2.Lerp(a,b,i/(float)steps);bool s=WorldSolid(doc,q);if(s&&!ps){Vector2 lo=prev,hi=q;for(int k=0;k<7;k++){Vector2 m=(lo+hi)*.5f;if(WorldSolid(doc,m))hi=m;else lo=m;}hit=lo;return true;}prev=q;ps=s;}hit=default;return false;
    }

    private static bool FirstSolidTileOnRay(LevelDocument doc,int ax,int ay,int bx,int by,Vector2 previousGoal,out Vector2 goal)
    {
        int dx=Math.Abs(bx-ax),sx=ax<bx?1:-1,dy=-Math.Abs(by-ay),sy=ay<by?1:-1,err=dx+dy,x=ax,y=ay;
        while(true){if(TileSolidSafe(doc,x,y)){Vector2 q=TileCenter(x,y);if(Vector2.DistanceSquared(q,previousGoal)>.001f){goal=q;return true;}}if(x==bx&&y==by)break;int e2=2*err;if(e2>=dy){err+=dy;x+=sx;}if(e2<=dx){err+=dx;y+=sy;}}goal=default;return false;
    }

    private static void BuildGooieStringGoals(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st,int segmentCount)
    {
        if(st.GooieStringGoals.Length==0)return;Vector2 home=st.Root;int hx=(int)MathF.Floor(home.X/20f),hy=(int)MathF.Floor(home.Y/20f);Vector2 prev=new(float.MaxValue,float.MaxValue);
        for(int index=0;index<st.GooieStringGoals.Length;index++){bool found=false;for(int attempt=0;attempt<=20;attempt++){float num3=Math.Max(.3f,(float)(attempt/20));float num4=attempt/20f;float sin=MathF.Sin(segmentCount*index*Math.Max(.4f,num4));float vx=Lerp(-18f,18f,Math.Clamp(sin,0f,1f))*num3,vy=Lerp(10f,-3f,num4);if(FirstSolidTileOnRay(doc,hx,hy,hx+(int)vx,hy+(int)vy,index==0?new(float.MaxValue,float.MaxValue):prev,out Vector2 q)){st.GooieStringGoals[index]=q;st.GooieStringFailed[index]=false;prev=q;found=true;break;}}if(!found){st.GooieStringGoals[index]=home;st.GooieStringFailed[index]=true;}}
    }
    private void BuildCosmeticSlimeMold(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st,bool throughWalls)
    {
        float rad=Math.Max(1f,o.Handle.Length());int tx=(int)MathF.Floor(o.Pos.X/20f),ty=(int)MathF.Floor(o.Pos.Y/20f),r=(int)(rad/20f);uint rr=unchecked((uint)Math.Max(1,(int)(o.Pos.X+o.Pos.Y+rad)));var pos=new List<Vector2>();var vals=new List<float>();
        for(int x=tx-r;x<=tx+r;x++)for(int y=ty-r;y<=ty+r;y++)
        {
            if(x<=0||x>=RainWorldRoomSpace.RuntimeWidth(doc)||y<=0||y>=RainWorldRoomSpace.RuntimeHeight(doc)||TileSolidSafe(doc,x,y))continue;Vector2 center=TileCenter(x,y);
            if(throughWalls)
            {
                for(int d=0;d<4;d++){var fd=FourDirs[d];if(!TileSolidSafe(doc,x+fd.x,y+fd.y))continue;bool opposite=TileSolidSafe(doc,x-fd.x,y-fd.y);float dist=Vector2.Distance(center,o.Pos);float top=opposite?Lerp(6,8,Next01(ref rr)):Lerp(4,7,Next01(ref rr));int count=(int)Lerp(top,0,InvLerp(rad/3f,rad,dist));for(int k=0;k<count;k++){Vector2 dir=new(fd.x,fd.y);Vector2 q=center+dir*10;Vector2 tan=new(-dir.Y,dir.X);q+=tan*Lerp(-9,9,Next01(ref rr));float pr=Lerp(Lerp(1.5f,4.5f,Next01(ref rr)),Lerp(.75f,1f,Next01(ref rr)),InvLerp(rad/3f,rad,Vector2.Distance(q,o.Pos)));float br=InvLerp(.75f,Lerp(2,4,MathF.Pow(Next01(ref rr),1.5f)),pr);if(opposite)q+=SafeNormalize(q-TileCenter(x+fd.x,y+fd.y),dir)*Math.Max(0,pr-1);pos.Add(q);vals.Add(pr);vals.Add(br);}}
            }
            else
            {
                Vector2 normal=Vector2.Zero;foreach(var ed in EightDirs){if(!TileSolidSafe(doc,x+ed.x,y+ed.y)&&TileSolidSafe(doc,x-ed.x,y-ed.y))normal+=SafeNormalize(new Vector2(ed.x,ed.y),Vector2.Zero);}if(normal.LengthSquared()<.0001f||!TileRayClear(doc,tx,ty,x,y))continue;normal=SafeNormalize(normal,Vector2.UnitY);int count=(int)Lerp(Lerp(2,4,Next01(ref rr)),0,InvLerp(rad/3f,rad,Vector2.Distance(center,o.Pos)));for(int k=0;k<count;k++){Vector2 a=center+new Vector2(Lerp(-9,9,Next01(ref rr)),Lerp(-9,9,Next01(ref rr)));if(!ExactSolidBoundary(doc,a,a-normal*25,out Vector2 q))continue;float pr=Lerp(Lerp(1.5f,4.5f,Next01(ref rr)),Lerp(.75f,1f,Next01(ref rr)),InvLerp(rad/3f,rad,Vector2.Distance(q,o.Pos)));float br=InvLerp(.75f,Lerp(2,4,MathF.Pow(Next01(ref rr),1.5f)),pr);pos.Add(q);vals.Add(pr);vals.Add(br);}
            }
        }
        st.ExtraPos=pos.ToArray();st.Floats=vals.ToArray();st.Rng=rr;
    }

    private void InitRotFlyPaper(IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st)
    {
        Vector2 a=o.Pos,b=o.Pos+o.Handle;float len=Math.Max(1,Vector2.Distance(a,b));int n=Math.Max(2,Math.Clamp((int)(len/10f),1,200));st.Segs=new Vector2[n];st.LastSegs=new Vector2[n];st.SegVels=new Vector2[n];for(int i=0;i<n;i++){float t=i/(float)Math.Max(1,n-1);Vector2 q=Vector2.Lerp(a,b,t)+RandomUnit(ref st.Rng)*Next01(ref st.Rng);st.Segs[i]=st.LastSegs[i]=q;st.SegVels[i]=RandomUnit(ref st.Rng)*Next01(ref st.Rng);}int bumps=n/2+5+(int)(Next01(ref st.Rng)*3);st.Aux=new Vector2[bumps];st.Floats=new float[bumps*2];for(int i=0;i<bumps;i++){float f=MathF.Sqrt(Next01(ref st.Rng));if(i==0)f=1;st.Aux[i]=new Vector2(Lerp(-1,1,Next01(ref st.Rng))*3*f,Lerp(InvLerp(0,n,n-20),1,f));st.Floats[i*2]=Lerp(Next01(ref st.Rng),f,Next01(ref st.Rng));st.Floats[i*2+1]=Next01(ref st.Rng)*(1+Next01(ref st.Rng)/2)>=Lerp(0,.6f,f)?0:Lerp(.2f,.8f,MathF.Pow(Next01(ref st.Rng),Lerp(1.1f,.4f,f)));}st.Attached=true;st.Root=a;
    }
    private void StepRotFlyPaper(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,ConsumableRuntimeState st)
    {
        if(st.Segs.Length<2)return;for(int i=0;i<st.Segs.Length;i++)st.LastSegs[i]=st.Segs[i];
        for(int i=2;i<st.Segs.Length;i++){Vector2 d=SafeNormalize(st.Segs[i]-st.Segs[i-2],Vector2.UnitY);st.SegVels[i-2]-=d*.15f;st.SegVels[i]+=d*.15f;}
        for(int i=0;i<st.Segs.Length;i++){float grav=InvLerp(2,5,i);st.SegVels[i].Y-=.9f*grav;st.Segs[i]+=st.SegVels[i];st.SegVels[i]*=.999f;if(i>2&&WorldSolid(doc,st.Segs[i])){Vector2 old=st.Segs[i],best=old;float bd=float.MaxValue;foreach(var d in FourDirs){Vector2 q=old+new Vector2(d.x,d.y)*3;if(!WorldSolid(doc,q)&&Vector2.DistanceSquared(q,old)<bd){best=q;bd=Vector2.DistanceSquared(q,old);}}st.Segs[i]=best;st.SegVels[i]*=.6f;}}
        void Pin(){st.Segs[0]=o.Pos;st.SegVels[0]=Vector2.Zero;}
        void Connect(int A,int B){Vector2 d=st.Segs[A]-st.Segs[B];float l=d.Length();if(l<.0001f)return;float inv=InvLerp(0,10,l);Vector2 q=d/l*((10-l)*.5f*inv);st.Segs[A]+=q;st.SegVels[A]+=q;st.Segs[B]-=q;st.SegVels[B]-=q;}
        Pin();for(int a=st.Segs.Length-1;a>0;a--)Connect(a,a-1);Pin();for(int a=1;a<st.Segs.Length;a++)Connect(a,a-1);Pin();
        Vector2 mounted=SafeNormalize(o.Handle,Vector2.UnitY);for(int i=0;i<st.Segs.Length;i++)st.SegVels[i]+=mounted*InvLerp(5,1,i);
    }
    private static Vector2 SamplePolyline(IReadOnlyList<Vector2> pts,float t)
    {
        if(pts==null||pts.Count==0)return Vector2.Zero;if(pts.Count==1)return pts[0];t=Math.Clamp(t,0,1)*(pts.Count-1);int i=Math.Min(pts.Count-2,(int)MathF.Floor(t));return Vector2.Lerp(pts[i],pts[i+1],t-i);
    }

    private bool RenderConsumable(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        double now=ObjectRuntimeTime(o,atmosphere);var st=GetConsumableState(doc,o,now);double ticks=Math.Max(0,now-st.LastTime)*40+st.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);st.Carry=ticks-Math.Floor(ticks);st.LastTime=now;for(int i=0;i<steps;i++)StepConsumable(doc,o,st);float ts=Math.Clamp((float)st.Carry,0,1);Vector2 p=Vector2.Lerp(st.LastPos,st.Pos,ts),rot=SafeNormalize(Vector2.Lerp(st.LastRotation,st.Rotation,ts),Vector2.UnitY);Vector4 black=PalettePixel(paletteBytes,2,7);black.W=1;Vector4 fog=PalettePixel(paletteBytes,1,7);fog.W=1;float paletteDarkness=Math.Clamp(1f-PalettePixel(paletteBytes,30,7).X,0f,1f);bool drew=false;
        float sentientRot=UAmount("Sentient Rot Infection");
        bool normalDangle=o.Type.Equals("DangleFruit",StringComparison.OrdinalIgnoreCase),normalSeed=o.Type.Equals("SeedCob",StringComparison.OrdinalIgnoreCase);
        // DangleFruit.Update additionally requires a live stalk+fruit; the preview's Attached state is the
        // standalone equivalent of that source gate. SeedCob has no such stalk gate.
        bool infectionRotDangle=normalDangle&&st.Attached&&sentientRot>=1f;
        bool infectionRotSeed=normalSeed&&sentientRot>=1f;
        if((normalDangle||normalSeed)&&sentientRot>=.5f&&sentientRot<1f)
            RuntimeObjectLog.WriteOnce("EFFECT-DEPENDENCY","Sentient Rot Infection",o.Type,"DangleFruit/SeedCob.Update","0.3.319 amount 0.5..<1 conversion is EntityID.number%2==0 in the game. Room-settings preview has no authoritative game EntityID allocation, so it deliberately does not invent parity.");
        if(infectionRotDangle||infectionRotSeed)
            RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","Sentient Rot Infection",o.Type,"DangleFruit/SeedCob.Update -> DrawSprites","0.3.321 amount==1 source conversion applied to authored normal consumable; DangleFruit keeps the required stalk+fruit gate and RottenDangleFruit.ApplyPalette uses exact RainWorld.RippleColor.");
        void Sprite(string n,Vector2 q,float sx=1,float sy=1,float ang=0,Vector4? col=null,float ax=.5f,float ay=.5f){drew|=DrawConsumableSprite(cl,n,q,sx,sy,ang,col??Vector4.One,ax,ay,camX,camY,W,H);}
        void Ribbon(Vector2 a,Vector2 b,float wa,float wb,Vector4 c){drew|=DrawConsumableRibbon(cl,a,b,wa,wb,c,camX,camY,W,H);}
        void Stalk(float a=1.5f,float b=.7f,Vector4? col=null){if(st.Attached&&st.Segs.Length>0){var pts=new List<Vector2>{st.Root};for(int i=0;i<st.Segs.Length;i++)pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));DrawConsumableLongMesh(cl,pts,a,b,col??black,camX,camY,W,H);drew=true;}}
        void RopeStalk(bool glowStyle=false)
        {
            if(!st.Attached||st.Segs.Length==0)return;float rope=Math.Max(1f,Vector2.Distance(st.Root,p)),conn=rope/MathF.Pow(st.Segs.Length,1.1f);var pts=new List<Vector2>{st.Root};var widths=new List<float>{1.5f};Vector2 a=st.Root;
            for(int i=0;i<st.Segs.Length;i++)
            {
                float f=i/(float)Math.Max(1,st.Segs.Length-1),w=(glowStyle?Lerp(1.4f,0f,Math.Clamp(f/.5f,0,1)):Lerp(1f,0f,Math.Clamp(f/.5f,0,1)))+Lerp(1f,.5f,MathF.Sin(MathF.Pow(f,3.5f)*MathF.PI));Vector2 b=Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts);
                if(i==st.Segs.Length-1)b=p;Vector2 dir=SafeNormalize(a-b,Vector2.UnitY),per=RwPerpendicular(dir);if(i<st.Segs.Length-1&&i<st.Aux.Length){float far=glowStyle?25f:5f,amp=glowStyle?10f:4f,low=glowStyle?6f:0f,m=Lerp(amp,low,Math.Clamp(InvLerp(conn,conn*far,Vector2.Distance(a,b)),0,1));b+=(dir*st.Aux[i].Y+per*st.Aux[i].X)*m;}b=new Vector2(MathF.Floor(b.X)+.5f,MathF.Floor(b.Y)+.5f);pts.Add(b);widths.Add(w);a=b;
            }
            DrawConsumableVariableLongMesh(cl,pts,widths,black,camX,camY,W,H);drew=true;
        }
        void FlatGlow(Vector2 q,float pixelDiameter,Vector4 c,float alpha){if(pixelDiameter>0&&alpha>0)RenderExplicitLight(cl,q,pixelDiameter*.5f,c,alpha,camX,camY,W,H,true);}
        void LightGlow(Vector2 q,float radius,Vector4 c,float alpha){if(radius>0&&alpha>0)RenderExplicitLight(cl,q,radius,c,alpha,camX,camY,W,H,false);}
        void RootedFlowerStalk(Vector4 bodyColor,Vector4 rootColor)
        {
            if(!st.Attached||st.Segs.Length==0)return;var pts=new List<Vector2>{p};var widths=new List<float>{.75f};for(int i=st.Segs.Length-1;i>=0;i--){pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));widths.Add(.75f);}DrawConsumableVariableLongMeshCustom(cl,pts,widths,false,f=>Lerp(bodyColor,rootColor,f),camX,camY,W,H);drew=true;
        }
        void DrawSporeFruit(Vector2 center,Vector2 facing)
        {
            const float rad=8f;Vector4 red=C(1,0,0);Sprite("Circle20",center,6f/20f,rad*2f/20f,RwDeg(facing),black);uint sr=StableStringHash("SporeFruit:"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture)+":"+(o.RawData??""));if(sr==0)sr=1;int rows=5+(int)(Next01(ref sr)*2f);Vector2 perp=-RwPerpendicular(facing);
            for(int row=0;row<rows;row++){float f=row/(float)Math.Max(1,rows-1),sin=MathF.Sin(MathF.Sqrt(f)*MathF.PI);int scales=(int)MathF.Round(Lerp(4f-2f*f,5f,sin));scales=Math.Max(1,scales);for(int sc=0;sc<scales;sc++){float u=sc/(float)Math.Max(1,scales-1),j=Lerp(-.25f,.25f,Next01(ref sr));Vector2 q=center+facing*((1.5f*MathF.Pow(f,1.5f)-1f)*rad)+perp*((2f*u-1f)*rad*Lerp(.06f,.5f,sin));float sx=Lerp(7f,4f,f)*Lerp(.4f,1f,MathF.Sqrt(Math.Clamp(MathF.Sin(u*MathF.PI),0f,1f)))/20f,sy=(.25f+.75f*MathF.Pow(f,.35f))*Lerp(rad*.85f,rad*1.15f,MathF.Sin(f*MathF.PI))/20f,ang=RwDeg(facing)+((2f*u-1f)+j)*Lerp(45f,10f,MathF.Pow(f,.75f));Sprite("Circle20",q,sx,sy,ang,black,.5f,0f);Sprite("Circle20",q,sx*(1f+.1f*f),sy*1.2f,ang,Lerp(black,red,f*.6f),.5f,0f);}}
        }
        switch(o.Type.ToLowerInvariant())
        {
            case "reliablespear":
                Sprite("SmallSpear",p,1,1,RwDeg(rot),black,.5f,.5f);break;
            case "datapearl":case "uniquedatapearl":
            {
                string pt=FieldString(o,"pearlType","Misc");Vector4 pearl=PearlMainColor(pt,st.Rng);bool hidden=FieldBool(o,"hidden",false);Vector2 q=hidden?p-new Vector2(0,5):p;float t=Math.Clamp(Lerp(st.LastGlimmer,st.Glimmer,ts)*(hidden?1.2f:1f),0,1);float darkness=pt.Equals("PebblesPearl",StringComparison.OrdinalIgnoreCase)?0f:paletteDarkness;
                Vector4 body=Lerp(WithA(pearl*Lerp(1f,.2f,darkness),1),Vector4.One,t),star,bloom;
                if(PearlHighlightColor(pt,out Vector4 hi)){bloom=Lerp(hi,Vector4.One,t);star=Lerp(WithA(hi*Lerp(1f,.5f,darkness),1),bloom,t);}
                else{bloom=pearl;float tt=Lerp(.5f+.5f*t,.2f+.8f*t,darkness);star=Lerp(WithA(pearl*Lerp(1.3f,.5f,darkness),1),Vector4.One,tt);}
                Sprite("JetFishEyeA",q,1,1,0,body);Sprite("tinyStar",q+new Vector2(-.5f,1.5f),1,1,0,star);float mul=(pt.Equals("Misc",StringComparison.OrdinalIgnoreCase)||pt.Equals("Misc2",StringComparison.OrdinalIgnoreCase))?1f:1.35f;FlatGlow(q,20f*t*mul,bloom,t*.5f);break;
            }
            case "mooncloak":
            {
                const int divs=11;if(st.ExtraPos.Length>=divs*divs)
                {
                    // MoonCloak.DrawSprites writes vertex (clothX*divs+clothY) directly, while
                    // InitiateSprites colors vertex (clothY*divs+clothX) from clothX.  Keeping the
                    // raw flattened cloth index here deliberately preserves that source transpose:
                    // mesh row=clothX, mesh column=clothY, and color therefore follows clothY.
                    var pts=new Vector2[divs*divs];for(int i=0;i<divs*divs;i++)pts[i]=Vector2.Lerp(st.ExtraLast[i],st.ExtraPos[i],ts);
                    Vector4 CloakColor(int x,int y){float f=x/(float)(divs-1);return Hsl(Lerp(.38f,.32f,f*f),Lerp(0f,.1f,MathF.Pow(f,1.1f)),Lerp(.7f,.3f,MathF.Pow(f,6f)));}
                    drew|=DrawConsumableDeformedGrid(cl,"MoonCloakTex",pts,divs,CloakColor,camX,camY,W,H);
                }
                break;
            }
            case "danglefruit":case "rottendanglefruit":
            {
                RopeStalk();bool rotten=o.Type.Equals("RottenDangleFruit",StringComparison.OrdinalIgnoreCase)||infectionRotDangle;Vector4 fruit=rotten?Lerp(C(.373f,.11f,.831f),black,paletteDarkness):Lerp(C(0,0,1),black,paletteDarkness);int count=rotten?6:2;Vector2 perp=RwPerpendicular(rot);float t40=(float)now*40f;
                for(int i=0;i<count;i++){Vector2 q=p,dir=rot;float sc=1f;if(rotten){if(i>=4){float ang=RwDeg(perp)+MathF.Sin((t40+(st.Rng%1000))/MathF.PI/40f+MathF.PI*.5f)*45f;dir=DegVec(ang);q+=dir*4f;sc=.65f+MathF.Sin((t40+(st.Rng%10000))/MathF.PI/40f+MathF.PI*.5f)*.25f;}else if(i>=2){float ang=RwDeg(-perp)+MathF.Sin((t40+((st.Rng>>10)%1000))/MathF.PI/40f+MathF.PI*1.5f)*45f;dir=DegVec(ang);q+=dir*4f;sc=.65f+MathF.Sin((t40+(st.Rng%10000))/MathF.PI/40f+MathF.PI*1.5f)*.25f;}else sc=.9f+MathF.Sin((t40+(st.Rng%10000))/MathF.PI/40f)*.1f;}Sprite(i%2==0?"DangleFruit0A":"DangleFruit0B",q,sc,sc,RwDeg(dir),i%2==0?black:fruit);}break;
            }
            case "waternut":
            {
                if(st.Attached&&st.Segs.Length>1){var pts=new List<Vector2>();for(int i=0;i<st.Segs.Length;i++)pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));DrawConsumableLongMesh(cl,pts,.5f,.5f,black,camX,camY,W,H);drew=true;}Vector4 blue=Lerp(C(0,.4f,1),black,Lerp(0,.5f,paletteDarkness));Sprite("JetFishEyeA",p,1.2f,1.4f,RwDeg(rot),black);Sprite("tinyStar",p,1,2,RwDeg(rot),blue);break;
            }
            case "flarebomb":
            {
                Vector4 fc=C(.2f,0,1);
                // FlareBomb.Stalk: TriangleMesh.MakeLongMesh(n, pointy:true, customColor:true),
                // authored width 4 -> 1.  The source vertex palette fades black -> flare color;
                // this runtime keeps the exact silhouette/topology while the shared mesh pass is single-tint.
                if(st.Attached&&st.Segs.Length>1)
                {
                    var pts=new List<Vector2>();var widths=new List<float>();
                    for(int i=0;i<st.Segs.Length;i++)
                    {
                        float f=i/(float)Math.Max(1,st.Segs.Length);pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));widths.Add(Lerp(4f,1f,f));
                    }
                    DrawConsumableVariableLongMeshCustom(cl,pts,widths,true,f=>Lerp(black,fc,Math.Clamp(InvLerp(.3f,1f,f),0f,1f)),camX,camY,W,H);drew=true;
                }
                Sprite("Pebble5",p,1,1,0,Vector4.One); // resting: throw-tail hidden
                // DrawSprites uses FlatLightBehindTerrain at scale 2.5; Update maintains a real LightSource in darkness.
                FlatGlow(p,40f,fc,1f);LightGlow(p,60f,fc,.5f);break;
            }
            case "puffball":
            {
                Vector4 body=Lerp(C(.9f,1f,.8f),PalettePixel(paletteBytes,11,4),.5f);body.W=1;Vector4 spore=Lerp(body,C(.02f,.1f,.08f),.85f);Vector4 dot=Lerp(Lerp(C(.8f,1f,.5f),PalettePixel(paletteBytes,11,4),.2f),black,.5f);dot.W=spore.W=1;
                Sprite("BodyA",p,1,.9f,RwDeg(rot),body);Sprite("BodyA",p+RwRotate(new Vector2(-2.5f,2.5f),RwDeg(rot)),.5f,.45f,RwDeg(rot),WithA(body,.5f));
                for(int i=0;i<st.Aux.Length;i++){Vector2 dv=RwRotate(new Vector2(st.Aux[i].X*7f,st.Aux[i].Y*8.5f),RwDeg(rot));Vector2 q=p+dv;float mag=Math.Clamp(st.Aux[i].Length(),0,1),sy=Lerp(1f,.25f,MathF.Pow(mag,4));Sprite("JetFishEyeB",q,1,sy,RwDeg(RwRotate(st.Aux[i],RwDeg(rot))),dot);Sprite("pixel",q,1,1,0,spore);}
                if(st.Segs.Length>0){var pts=new List<Vector2>{p};for(int i=0;i<st.Segs.Length;i++)pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));DrawConsumableLongMesh(cl,pts,.5f,.5f,body,camX,camY,W,H);drew=true;}break;
            }
            case "graffitibomb":
            {
                // GraffitiBomb is three source long-mesh strips; it has no standalone circular body sprite.
                float[] offs={-10f,-9f,9f,10f};var pts=new List<Vector2>(4);for(int i=0;i<4;i++)pts.Add(p+rot*offs[i]);Vector4 main=C(.5f,.45f,.25f);DrawConsumableLongMesh(cl,pts,4,5,main,camX,camY,W,H);DrawConsumableLongMesh(cl,pts,3,4,WithA(Vector4.One,.2f),camX,camY,W,H);DrawConsumableLongMesh(cl,pts,3,4,WithA(black,.2f),camX,camY,W,H);drew=true;
                for(int i=0;i<st.Aux.Length;i++){Vector2 dv=RwRotate(new Vector2(st.Aux[i].X*4.5f,st.Aux[i].Y*9.5f),RwDeg(rot));Vector2 q=p+dv;float sy=Lerp(1f,.25f,MathF.Pow(MathF.Abs(st.Aux[i].X),4));Vector4 cc=Hsl((i*.19f+.93f)%1,.8f,.6f);Sprite("JetFishEyeB",q,1,sy,RwDeg(RwRotate(st.Aux[i],RwDeg(rot))),cc);Sprite("pixel",q,1,1,0,black);}break;
            }
            case "karmaflower":
            {
                Vector4 gold=C(.529f,.365f,.184f),stalkCol=Lerp(black,fog,.3f);RootedFlowerStalk(gold,stalkCol);float face=st.Floats.Length>0?st.Floats[0]:.5f;Vector2[] quad=new Vector2[4];Vector2 effectCenter=p;int effectCount=1;
                for(int i=0;i<4;i++)
                {
                    Vector2 d=DegVec(RwDeg(rot)+90f*i)*9.75f;Vector2 local=RwRotate(d,RwDeg(rot));local.Y*=face;local=RwRotate(local,-RwDeg(rot));Vector2 tip=p+rot*5.25f+local;Vector2 dir=SafeNormalize(tip-p,Vector2.UnitY);Sprite("KarmaPetal",p,.375f,Vector2.Distance(p,tip)/20f,RwDeg(dir),gold,.5f,0f);quad[i]=tip+dir*2f;effectCenter+=tip;effectCount++;
                }
                effectCenter/=effectCount;drew|=DrawConsumableGridQuad(cl,"EndGameCircle",quad,5,gold,camX,camY,W,H);float rain=ObjectShaderTime(o,atmosphere);Vector4 anti=Hsl(.5861111f,.6f,.2f);
                // KarmaFlower.DrawSprites: effect 0/1 are FlatLightBehindTerrain; effect 2 is GoldenGlow.
                drew|=DrawPass3Quad(cl,effectCenter,75f,75f,0,new Vector4(anti.X,anti.Y,anti.Z,.4f),7,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false);
                drew|=DrawPass3Quad(cl,effectCenter,40f,40f,0,new Vector4(gold.X,gold.Y,gold.Z,.7f),7,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false);
                drew|=DrawPass3Quad(cl,effectCenter,40f,40f,0,new Vector4(gold.X,gold.Y,gold.Z,.8f),8,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false);break;
            }
            case "mushroom":
            {
                float hue=.25f+.5f*((StableStringHash("MushroomHue:"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture))%10000)/9999f),dark=paletteDarkness;Vector4 sourceHat=Hsl(hue,.6f,.9f),mc=Lerp(sourceHat,fog,.2f*(1f-dark)),stalkCol=Lerp(black,fog,.5f);RootedFlowerStalk(mc,stalkCol);Sprite("MushroomA",p,1,1,RwDeg(rot),mc);Vector4 glow=Hsl(hue,.9f+.1f*dark,.7f+.2f*dark);float rain=ObjectShaderTime(o,atmosphere);float dia=Lerp(15f,30f,dark);drew|=DrawPass3Quad(cl,p,dia,dia,0,new Vector4(glow.X,glow.Y,glow.Z,.4f),7,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false);break;
            }
            case "slimemold":
            {
                // SlimeMold.DrawSprites / ApplyPalette (normal placed variant, bites=3).
                float darkMode=InvLerp(.3f,.7f,paletteDarkness);float fogAmount=Math.Clamp(1f-PalettePixel(paletteBytes,9,7).X,0,1);Vector4 sc=Lerp(Hsl(Lerp(.07f,.05f,paletteDarkness),1f,.55f),fog,Lerp(.25f,.35f,fogAmount)*Lerp(.1f,1f,paletteDarkness));sc.W=1;
                Sprite("DangleFruit0A",p,1,.85f,RwDeg(rot)+180,sc);Vector2 hi=p+new Vector2(-2f*(1-darkMode),2f*(1-darkMode))+rot*(1+darkMode);Sprite("Circle20",hi,.25f,.3f,RwDeg(rot)+180,Lerp(sc,Vector4.One,Lerp(.5f,.2f,darkMode)));
                for(int i=0;i<st.ExtraPos.Length;i++)
                {
                    Vector2 q=Vector2.Lerp(st.ExtraLast[i],st.ExtraPos[i],ts);int parent=i<st.Meta.Length?(int)st.Meta[i].X:-1;Vector2 target=(parent<0||parent>=st.ExtraPos.Length)?p:Vector2.Lerp(st.ExtraLast[parent],st.ExtraPos[parent],ts);float len=Vector2.Distance(q,target),desired=i<st.Meta.Length?st.Meta[i].Y:5f;float totalW=Lerp(4f,1.5f,MathF.Pow(InvLerp(0,desired*3.5f,len),2f));Ribbon(q,target,totalW*.5f,totalW*.5f,sc);
                }
                if(darkMode>0){LightGlow(p,70f,sc,.2f*darkMode);FlatGlow(p,30f,sc,.5f*darkMode);}break;
            }
            case "cosmeticslimemold":case "cosmeticslimemold2":
            {
                // SlimeMold.CosmeticSlimeMold source constructor precomputes circles on empty exposed faces.
                Vector4 mold=Hsl(Lerp(.07f,.05f,paletteDarkness),1f,.55f),baseC=Lerp(black,fog,.15f+.1f*Math.Clamp(1f-paletteDarkness,0,1));
                for(int i=0;i<st.ExtraPos.Length;i++){float rad=st.Floats.Length>i*2?st.Floats[i*2]:1f,br=st.Floats.Length>i*2+1?st.Floats[i*2+1]:0f;Vector4 cc=Lerp(baseC,mold,br);Sprite("Circle20",st.ExtraPos[i],rad/10f,rad/10f,0,cc);}break;
            }
            case "flylure":
            {
                Vector4 baseC=Lerp(C(.7f,.1f,0),fog,.3f);if(st.Segs.Length==6){Vector2 s0=Vector2.Lerp(st.LastSegs[0],st.Segs[0],ts),s1=Vector2.Lerp(st.LastSegs[1],st.Segs[1],ts);var pts=new List<Vector2>{s0+SafeNormalize(s0-s1,Vector2.UnitY)*4f};var lw=new List<float>{.6f};var rw=new List<float>{.6f};for(int i=0;i<6;i++){pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));lw.Add(.6f);rw.Add(.6f);}DrawConsumableAsymmetricLongMeshCustom(cl,pts,lw,rw,f=>Lerp(baseC,black,InvLerp(.3f,1f,f)),camX,camY,W,H);drew=true;}for(int i=0;i<st.ExtraPos.Length;i++){int c=Math.Min(5,i/2);Vector2 q=Vector2.Lerp(st.ExtraLast[i],st.ExtraPos[i],ts),stem=st.Segs.Length>c?Vector2.Lerp(st.LastSegs[c],st.Segs[c],ts):p;float f=c/5f;Vector4 cc=Lerp(baseC,black,InvLerp(.3f,1f,f));Sprite("Circle20",q,.1f,Vector2.Distance(q,stem)/20f,RwDeg(stem-q),cc,.5f,0f);}break;
            }
            case "firecrackerplant":
            {
                if(st.Segs.Length>1){Vector2 s0=Vector2.Lerp(st.LastSegs[0],st.Segs[0],ts),s1=Vector2.Lerp(st.LastSegs[1],st.Segs[1],ts);var pts=new List<Vector2>{s0+SafeNormalize(s0-s1,Vector2.UnitY)*4f};var lw=new List<float>{1.2f};var rw=new List<float>{1.2f};for(int i=0;i<st.Segs.Length;i++){pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));lw.Add(1.2f);rw.Add(1.2f);}DrawConsumableAsymmetricLongMeshCustom(cl,pts,lw,rw,f=>black,camX,camY,W,H);drew=true;}for(int i=0;i<st.ExtraPos.Length;i++){float rad=st.Floats.Length>i?st.Floats[i]:1.5f;int ci=Math.Min(Math.Max(0,i/2),Math.Max(0,st.Segs.Length-1));Vector2 stem=st.Segs.Length>0?Vector2.Lerp(st.LastSegs[ci],st.Segs[ci],ts):p,q=Vector2.Lerp(st.ExtraLast[i],st.ExtraPos[i],ts);float detailRot=st.Meta.Length>i?st.Meta[i].X:0f;Vector4 detail=Lerp(C(1,.4f,.3f),C(1,0,0),Lerp(.25f,.75f,.5f+.5f*MathF.Sin((float)now*17f+i*3.17f)));Sprite("Circle20",q,rad/9f,rad/7f,RwDeg(stem-q),black);Vector2 p1=q+SafeNormalize(q-stem,Vector2.UnitY)*(rad*.5f);Sprite("ScavengerHandA",p1,rad/12f,rad/12f,RwDeg(stem-p1)+detailRot,detail);}break;
            }
            case "sporeplant":
            {
                if(st.Attached&&st.Segs.Length>1){float stalkLength=st.Floats.Length>0?st.Floats[0]:MathF.Abs(st.Root.Y-p.Y)*1.1f+30f;var pts=new List<Vector2>{st.Root};var widths=new List<float>{1.5f};for(int i=0;i<st.Segs.Length;i++){float f=i/(float)Math.Max(1,st.Segs.Length-1),w=Lerp(Lerp(4f,1f,InvLerp(1f,5f,i)),Lerp(stalkLength/40f,3f,.5f),MathF.Sin(MathF.Pow(f,Lerp(3f/Math.Max(1,st.Segs.Length),.125f,.5f))*MathF.PI));Vector2 q=i==st.Segs.Length-1?p-rot*6f:Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts);pts.Add(q);widths.Add(w);}DrawConsumableVariableLongMesh(cl,pts,widths,black,camX,camY,W,H);drew=true;if(st.Segs.Length>2)for(int i=1;i<st.Segs.Length-1;i+=Math.Max(2,st.Segs.Length/6)){Vector2 q=Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts),to=q+RwPerpendicular(SafeNormalize(p-st.Root,Vector2.UnitY))*((i%2==0)?5:-5);Sprite("pixel",q,1,Vector2.Distance(q,to),RwDeg(to-q),black,.5f,0f);}}DrawSporeFruit(p,rot);break;
            }
            case "needleegg":
            {
                if(st.Attached&&st.Segs.Length>0){var pts=new List<Vector2>{st.Root};var widths=new List<float>{1.5f};for(int i=0;i<st.Segs.Length;i++){float f=i/(float)Math.Max(1,st.Segs.Length-1),pulse=Math.Clamp(1f-MathF.Abs(f-((float)now*.12f%1.5f))/.4f,0,1),w=(i%2==0)?Lerp(1.5f,2.5f+pulse,f):.5f;pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));widths.Add(w);}DrawConsumableVariableLongMesh(cl,pts,widths,black,camX,camY,W,H);drew=true;}uint rr=st.Rng;Vector4 egg=Hsl((1f+Lerp(-.04f,.05f,Next01(ref rr)))%1,Lerp(.8f,1f,Next01(ref rr)),.5f),bodyA=Lerp(black,Lerp(egg,fog,.4f),MathF.Pow(.5f+.4f*MathF.Sin((float)now*2f),1.5f)),bodyB=Lerp(egg,black,MathF.Pow(.4f+.4f*MathF.Sin((float)now*2f),1.75f));Sprite("DangleFruit0A",p,1,1.3f,RwDeg(rot),bodyA);Sprite("DangleFruit0B",p,1.3f,1.3f,RwDeg(rot),bodyB);Vector2 prp=RwPerpendicular(rot);for(int side=-1;side<=1;side+=2){int seg=7+(int)(Next01(ref rr)*3);var shell=new List<Vector2>();var ws=new List<float>();for(int i=0;i<seg;i++){float f=i/(float)Math.Max(1,seg-1),u=Next01(ref rr),v=Next01(ref rr)*.5f;float a=.5f+MathF.Pow(Math.Clamp(MathF.Sin(MathF.Pow(f,.6f)*MathF.PI),0,1),.4f)*(2.5f+u),b=a+1+MathF.Pow(Math.Clamp(MathF.Sin(MathF.Pow(f,.9f)*MathF.PI),0,1),1.5f)*(1.5f+2*v);if(i==0)a=0;Vector2 q=p+rot*Lerp(-10,11,f)+prp*((a+b)*.5f*side);shell.Add(q);ws.Add(Math.Max(.15f,(b-a)*.5f));}DrawConsumableVariableLongMesh(cl,shell,ws,black,camX,camY,W,H);drew=true;}break;
            }
            case "bubblegrass":
            {
                Vector4 green=Lerp(Lerp(black,C(0,1,.4f),.4f),fog,.2f);if(st.Segs.Length>1){Vector2 s0=Vector2.Lerp(st.LastSegs[0],st.Segs[0],ts),s1=Vector2.Lerp(st.LastSegs[1],st.Segs[1],ts);var pts=new List<Vector2>{s0+SafeNormalize(s0-s1,Vector2.UnitY)*4f};var lw=new List<float>{1.2f};var rw=new List<float>{1.2f};for(int i=0;i<st.Segs.Length;i++){pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));lw.Add(1.2f);rw.Add(1.2f);}DrawConsumableAsymmetricLongMeshCustom(cl,pts,lw,rw,f=>Lerp(black,green,MathF.Sqrt(Math.Max(0,1f-f))*.8f),camX,camY,W,H);drew=true;}int lumps=st.ExtraPos.Length/2;for(int i=0;i<lumps;i++){int bi=i*2,ei=bi+1,c=st.Meta.Length>i?Math.Clamp((int)st.Meta[i].X,0,Math.Max(0,st.Segs.Length-2)):0;Vector2 bubblePos=Vector2.Lerp(st.ExtraLast[bi],st.ExtraPos[bi],ts),endPos=Vector2.Lerp(st.ExtraLast[ei],st.ExtraPos[ei],ts),stem=st.Segs.Length>c?Vector2.Lerp(st.LastSegs[c],st.Segs[c],ts):p;float rad=st.Floats.Length>i*2+1?st.Floats[i*2+1]:4,t=1f,num4=Lerp(2f,rad*t,t);Vector4 bubble=Lerp(black,green,.2f+.8f*t);Sprite("Circle20",bubblePos,num4/10f,num4/10f,RwDeg(stem-bubblePos),bubble);Sprite("Circle20",bubblePos,(num4-1.5f)/10f,(num4-1.5f)/10f,RwDeg(stem-bubblePos),Lerp(bubble,Lerp(black,C(0,0,1),.4f),.6f));Sprite("Circle20",bubblePos+new Vector2(-num4*.4f,num4*.4f),num4/20f,num4/20f,0,WithA(Vector4.One,.3f*t));if(st.Segs.Length>1){Vector2 branchStart=Vector2.Lerp(st.LastSegs[1],st.Segs[1],ts);var branch=new List<Vector2>{branchStart,branchStart,Vector2.Lerp(st.LastSegs[0],st.Segs[0],ts),endPos,bubblePos};var bw=new List<float>{.75f,.75f,.75f,.75f,.75f};Vector4 a=Lerp(black,green,MathF.Sqrt(Math.Max(0,1f-c/(float)Math.Max(1,st.Segs.Length-1)))*.8f);DrawConsumableVariableLongMeshCustom(cl,branch,bw,false,f=>Lerp(a,bubble,f),camX,camY,W,H);drew=true;}}break;
            }
            case "hangingpearls":
            {
                // HangingPearlString itself draws black pixel links; each child is a real Misc DataPearl.
                Vector2 prev=o.Pos;Vector4 pc=C(.7f,.7f,.7f);
                for(int i=0;i<st.Segs.Length;i++)
                {
                    Vector2 q=Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts);Sprite("pixel",q,1,Vector2.Distance(q,prev),RwDeg(prev-q),black,.5f,0f);
                    float gl=i<st.PearlGlimmer.Length?Math.Clamp(Lerp(st.PearlLastGlimmer[i],st.PearlGlimmer[i],ts),0,1):0f;
                    Vector4 body=Lerp(WithA(pc*Lerp(1f,.2f,paletteDarkness),1),Vector4.One,gl);float tt=Lerp(.5f+.5f*gl,.2f+.8f*gl,paletteDarkness);Vector4 star=Lerp(WithA(pc*Lerp(1.3f,.5f,paletteDarkness),1),Vector4.One,tt);
                    Sprite("JetFishEyeA",q,1,1,0,body);Sprite("tinyStar",q+new Vector2(-.5f,1.5f),1,1,0,star);FlatGlow(q,20f*gl,pc,gl*.5f);prev=q;
                }break;
            }
            case "lantern":
            {
                Vector4 orange=C(1,.2f,0),lightC=C(1,.4f,.3f);Sprite("DangleFruit0A",p,.8f,.9f,RwDeg(rot),orange);Sprite("DangleFruit0B",p,.8f,.9f,RwDeg(rot),Vector4.One);float f0=st.Floats.Length>=6?Lerp(st.Floats[1],st.Floats[0],ts):1f,f1=st.Floats.Length>=6?Lerp(st.Floats[4],st.Floats[3],ts):1f;Vector2 lp=p-rot*3f;float rain=ObjectShaderTime(o,atmosphere);Vector4 flat=Lerp(orange,Vector4.One,.3f);drew|=DrawPass3Quad(cl,lp,32f*f0,32f*f0,0,new Vector4(flat.X,flat.Y,flat.Z,1),7,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false);LightGlow(lp,200f*f1,lightC,1);LightGlow(p,250f*f0,orange,1);break;
            }
            case "vulturemask":
            {
                float r0=st.Floats.Length>0?st.Floats[0]:.5f,r1=st.Floats.Length>1?st.Floats[1]:.5f,r2=st.Floats.Length>2?st.Floats[2]:.5f,r3=st.Floats.Length>3?st.Floats[3]:.5f,r4=st.Floats.Length>4?st.Floats[4]:.5f;Vector4 colorA,colorB;
                if(st.MaskKing){colorB=Hsl(Lerp(.93f,1.07f,r0),Lerp(.8f,1f,1-r1*r1),Lerp(.45f,1f,r2*r2));colorA=Hsl((Lerp(.93f,1.07f,r0)+Lerp(-.25f,.25f,r3))%1f,Lerp(.5f,.7f,r4),Lerp(.7f,.8f,r1));}
                else{float h=Lerp(.9f,1.6f,r0);colorA=Hsl(h,Lerp(.5f,.7f,r1),Lerp(.7f,.8f,r2));colorB=Hsl(h+Lerp(-.25f,.25f,r3),Lerp(.8f,1f,1-r4*r4),Lerp(.45f,1f,r1*r1));}
                Vector2 anchor=SafeNormalize(new Vector2(Math.Clamp(st.Vel.X*.08f,-1,1),1),Vector2.UnitY);float deg=RwDeg(anchor),sign=deg<0?-1f:1f,num3=st.MaskKing?1.15f:1f,anchorY=Lerp(.5f,.675f,MathF.Pow(Math.Clamp(MathF.Abs(deg)/100f,0,1),2.1f)),anchorX=.5f-anchor.X*.1f*sign;int frame=Math.Clamp((int)MathF.Round(MathF.Abs(deg/180f)*8f),0,8);float dark=Math.Clamp(paletteDarkness*.8f,0,1);Vector4 baseCol=Lerp(colorA,black,Lerp(.2f,1f,dark*dark)),shadow=Lerp(baseCol,black,Lerp(.75f,1f,dark));
                Sprite("KrakenMask"+frame,p,sign*num3,num3,RwDeg(rot),baseCol,anchorX,anchorY);Sprite("KrakenMask"+frame,p,sign*.85f*num3,.9f*num3,RwDeg(rot),shadow,anchorX,anchorY);Sprite("KrakenMask"+frame,p,sign*num3,1.1f*num3,RwDeg(rot),shadow,anchorX,anchorY+.015f);
                if(st.MaskKing){Vector4 arrow=Lerp(Lerp(Lerp(colorA,colorB,.8f),black,.53f),Lerp(colorA,Vector4.One,.35f),.1f);arrow=Lerp(arrow,black,.6f*dark);Sprite("KrakenArrow"+frame,p,sign*num3,num3,RwDeg(rot),arrow,anchorX,anchorY);}break;
            }
            case "seedcob":case "deadseedcob":case "rottenseedcob":
            {
                bool dead=o.Type.Equals("DeadSeedCob",StringComparison.OrdinalIgnoreCase),rott=o.Type.Equals("RottenSeedCob",StringComparison.OrdinalIgnoreCase)||infectionRotSeed;float conn=st.Floats.Length>0?st.Floats[0]:60f;Vector2 rootDir=st.Floats.Length>=5?SafeNormalize(new Vector2(st.Floats[1],st.Floats[2]),Vector2.UnitY):Vector2.UnitY,cobDir=st.Floats.Length>=5?SafeNormalize(new Vector2(st.Floats[3],st.Floats[4]),Vector2.UnitY):Vector2.UnitY;Vector2 p2=p+cobDir*conn;Vector4 plantPixel=PalettePixel(paletteBytes,0,5),ripple=C(.373f,.11f,.831f),shellBase=rott?ripple:C(1,0,0);
                int stalkSeg=Math.Clamp((int)(Vector2.Distance(st.Root,o.Pos)/10f),5,50);var stalkPts=new List<Vector2>();var outerW=new List<float>();var innerPts=new List<Vector2>();var innerW=new List<float>();float lightAng=(doc.LightAngle+90f)*MathF.PI/180f;Vector2 lightDir=SafeNormalize(new Vector2(MathF.Cos(lightAng),MathF.Sin(lightAng)),Vector2.UnitY);
                for(int i=0;i<=stalkSeg;i++){float f=i/(float)stalkSeg;Vector2 a=st.Root,b=st.Root+rootDir*(Vector2.Distance(st.Root,o.Pos)*.2f),c=p2,d=p2+SafeNormalize(p2-p,Vector2.UnitY)*(Vector2.Distance(st.Root,o.Pos)*.2f);float u=1-f;Vector2 q=u*u*u*a+3*u*u*f*b+3*u*f*f*d+f*f*f*c;float stalkWidth=Lerp(conn/14f,1.5f,MathF.Sqrt(Math.Max(0,MathF.Sin(f*f*MathF.PI))));stalkPts.Add(q);outerW.Add(stalkWidth);innerPts.Add(q-lightDir*(stalkWidth*.5f));innerW.Add(stalkWidth*.35f);}DrawConsumableVariableLongMesh(cl,stalkPts,outerW,black,camX,camY,W,H);DrawConsumableVariableLongMeshCustom(cl,innerPts,innerW,false,f=>Lerp(black,plantPixel,.4f+MathF.Sqrt(Math.Max(0,1f-f))*.4f),camX,camY,W,H);
                var cobPts=new List<Vector2>{p2+SafeNormalize(p2-p,Vector2.UnitY)};var cobL=new List<float>{2f};var cobR=new List<float>{2f};for(int i=0;i<10;i++){cobPts.Add(Vector2.Lerp(p2,p,i/9f));cobL.Add(2f);cobR.Add(2f);}Vector4 yellow=rott?ripple:Lerp(C(.9f,.83f,.5f),black,dead?.95f+.5f*paletteDarkness:.18f+.7f*paletteDarkness);yellow.W=1;DrawConsumableAsymmetricLongMeshCustom(cl,cobPts,cobL,cobR,f=>yellow,camX,camY,W,H);
                float open=dead?1f:0f;float baseAngle=RwDeg(p2-p);float shellStep=(Vector2.Distance(p,p2)*1.1f+8f)/10f;
                for(int sideIndex=0;sideIndex<2;sideIndex++)
                {
                    float sign=sideIndex*2f-1f,ang=baseAngle;var shellPts=new List<Vector2>{p+SafeNormalize(p-p2,Vector2.UnitY)*7f};var lw=new List<float>{sideIndex==0?2f:0f};var rw=new List<float>{sideIndex==1?2f:0f};
                    for(int i=0;i<10;i++){float f=i/9f;Vector2 b=shellPts[^1]+DegVec(ang+sign*MathF.Pow(open,Lerp(1f,.1f,f))*50f*MathF.Sqrt(f))*shellStep;float width=Lerp(2f,6f,MathF.Sqrt(Math.Max(0,MathF.Sin(MathF.Sqrt(f)*MathF.PI))));shellPts.Add(b);lw.Add(sideIndex==0?width:0f);rw.Add(sideIndex==1?width:0f);Vector2 normal=SafeNormalize(shellPts[^2]-b,Vector2.UnitY);ang=RwDeg(-normal);}
                    DrawConsumableAsymmetricLongMeshCustom(cl,shellPts,lw,rw,f=>Lerp(black,shellBase,MathF.Pow(1f-f,2.5f)*.4f),camX,camY,W,H);
                }
                Vector2 axis=SafeNormalize(p-p2,Vector2.UnitY),perp=RwPerpendicular(axis);if(open>0&&st.Aux.Length>0){Vector4 seedHi=yellow+new Vector4(.3f,.3f,.3f,0)*Lerp(1f,.15f,paletteDarkness);if(dead)seedHi=Lerp(yellow,plantPixel,.75f);Vector4 seedEdge=Lerp(shellBase,black,dead?.6f:.3f);if(rott){yellow=Lerp(yellow,black,.7f);seedHi=Lerp(seedHi,black,.5f);seedEdge=Lerp(seedEdge,black,.9f);}for(int i=0;i<st.Aux.Length;i++){Vector2 sp=p2+axis*(st.Aux[i].Y*(Vector2.Distance(p2,p)-10f))+perp*(st.Aux[i].X*3f);float val=(1+MathF.Sin(i/(float)Math.Max(1,st.Aux.Length-1)*MathF.PI))*(dead?.5f:1f);Sprite("JetFishEyeA",sp,dead?val:.35f,dead?val:.35f,0,yellow);if(dead){Vector2 off=perp*(MathF.Pow(MathF.Abs(st.Aux[i].X),Lerp(1f,.5f,InvLerp(1,2,val)))*MathF.Sign(st.Aux[i].X)*3.5f*val);Sprite("JetFishEyeA",sp+off*.35f,val*.5f,val*.5f,0,seedHi);Sprite("pixel",sp+off,MathF.Pow(1f-MathF.Abs(st.Aux[i].X),.2f),1,RwDeg(axis),seedEdge);}}}
                if(st.ExtraPos.Length>0){for(int i=0;i<st.ExtraPos.Length;i++){Vector2 leaf=Vector2.Lerp(st.ExtraLast[i],st.ExtraPos[i],ts);float sx=st.Meta.Length>i?st.Meta[i].X:1f;Sprite("CentipedeLegB",p2,sx,Vector2.Distance(p2,leaf)/26f,RwDeg(leaf-p2),black,.5f,0f);}}drew=true;break;
            }
            case "pomegranate":
            {
                float os=st.Floats.Length>0?st.Floats[0]:1f;Vector4 shell=C(.18f,.55f,.11f),baseC=C(.27f,.71f,.19f),shellHi=Lerp(shell,Lerp(fog,Vector4.One,.9f),.25f);Vector4 shellA=Lerp(shell,black,paletteDarkness),shellB=Lerp(shellHi,black,paletteDarkness);Sprite("PomegranateA",p,os,os,RwDeg(rot),shellA);Sprite("PomegranateB",p,os,os,RwDeg(rot),shellB);
                void DrawPomStalk(Vector2[] segs,Vector2[] last,Vector2 root,int side)
                {
                    if(segs==null||segs.Length==0)return;var pts=new List<Vector2>{root};var outer=new List<float>{4f};var inner=new List<float>{.5f};for(int i=0;i<segs.Length;i++){float f=i/(float)Math.Max(1,segs.Length-1),w=Lerp(4f,2f,f>=.999f?0f:MathF.Pow(Math.Max(0,MathF.Sin(f*MathF.PI)),.125f));if(f>=.999f)w=6f;Vector2 q=i==segs.Length-1?p+RwPerpendicular(rot)*(side*-18f*os):Vector2.Lerp(last[i],segs[i],ts);pts.Add(q);outer.Add(w);inner.Add(.5f);}DrawConsumableVariableLongMeshCustom(cl,pts,outer,false,f=>Lerp(black,shell,Math.Clamp((f-.72f)/.28f,0f,1f)),camX,camY,W,H);DrawConsumableVariableLongMeshCustom(cl,pts,inner,false,f=>Lerp(black,shellHi,Math.Clamp((f-.72f)/.28f,0f,1f)),camX,camY,W,H);drew=true;
                    // Source Stalk grows DangleFruit0A protrusions and occasional proto pomegranates along the vine.
                    uint rr=StableStringHash("PomStalk:"+side+":"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture));int protr=Math.Max(0,segs.Length/2-2);for(int i=0;i<protr;i++){float t=(i*2+2)/(float)Math.Max(1,segs.Length-1),sz=MathF.Pow(.15f+.85f*((rr>>(i%24))&255)/255f,.25f);Vector2 q=SamplePolyline(pts,Math.Clamp(t,0f,1f)),dir=SafeNormalize(SamplePolyline(pts,Math.Clamp(t+.03f,0f,1f))-SamplePolyline(pts,Math.Clamp(t-.03f,0f,1f)),Vector2.UnitY);float ang=RwDeg(dir)+(((int)((rr>>(i%16))&255)%241)-120);Vector4 pc=Lerp(black,shell,Math.Clamp((t-.72f)/.28f,0f,1f));Sprite("DangleFruit0A",q,.1f+.4f*sz,.5f*sz,ang,pc,.5f,0f);}
                }
                DrawPomStalk(st.Segs,st.LastSegs,st.Meta.Length>0?st.Meta[0]:p,-1);DrawPomStalk(st.ExtraPos,st.ExtraLast,st.Meta.Length>1?st.Meta[1]:p,1);break;
            }
            case "multiplayeritem":
            {
                string mt=FieldString(o,"type","Rock");
                if(mt.Equals("Spear",StringComparison.OrdinalIgnoreCase)){Sprite("SmallSpear",p,1,1,RwDeg(rot),black);}
                else if(mt.Equals("ExplosiveSpear",StringComparison.OrdinalIgnoreCase))
                {
                    Vector4 red=Lerp(C(1f,.05f,.04f),black,.1f+.8f*paletteDarkness);Sprite("SmallSpear",p,1,1,RwDeg(rot),black);Sprite("SpearRag",p,1,1,RwDeg(rot),red);Vector2 ragAttach=p+rot*15f;uint rr=StableStringHash("ExplosiveSpearRag:"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture));int inner=4+(int)(Next01(ref rr)*6f);int ragCount=inner<=4?4:4+(int)(Next01(ref rr)*(inner-4));ragCount=Math.Clamp(ragCount,4,8);float shaderAlpha=((StableStringHash("ExplosiveSpearJagged:"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture))&0x00FFFFFFu)/16777215f);var ragPts=new List<Vector2>{ragAttach};var ragW=new List<float>{2f};Vector2 per=RwPerpendicular(rot);Vector2 q=ragAttach;for(int i=0;i<ragCount;i++){float f=i/(float)Math.Max(1,ragCount-1),side=Lerp(-1f,1f,Next01(ref rr));q+=-rot*7f+per*(side*Lerp(.35f,1.3f,f));ragPts.Add(q);ragW.Add((2f+2f*MathF.Sin(f*f*MathF.PI))*Lerp(.85f,1.05f,Next01(ref rr)));}drew|=DrawConsumableJaggedLongMesh(cl,ragPts,ragW,red,shaderAlpha,camX,camY,W,H);
                }
                else if(mt.Equals("SporePlant",StringComparison.OrdinalIgnoreCase)){DrawSporeFruit(p,rot);}
                else if(mt.Equals("Bomb",StringComparison.OrdinalIgnoreCase))
                {
                    uint br=StableStringHash("Bomb:"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture));int spikes=3+(int)(Next01(ref br)*5f);float baseDeg=RwDeg(rot);Vector4 explode=C(1f,.4f,.3f),flash=Lerp(Lerp(explode,C(1,0,0),.5f+.2f*MathF.Pow(Next01(ref br),.2f)),Vector4.One,MathF.Pow(Next01(ref br),30f));for(int i=0;i<2;i++){float sx=Lerp(1f,2f,MathF.Pow(Next01(ref br),1.8f)),sy=Lerp(4f,7f,Next01(ref br));Sprite("pixel",p,sx,sy,baseDeg+i*90f,flash);}for(int i=0;i<spikes;i++){float ang=baseDeg+(i+Next01(ref br))*(360f/spikes),sx=Lerp(1.5f,3f,Next01(ref br)),sy=Lerp(5f,7f,Next01(ref br));Sprite("pixel",p,sx,sy,ang,black,.5f,0f);}float jag=Lerp(.2f,.4f,Next01(ref br)),rain=ObjectShaderTime(o,atmosphere);drew|=DrawPass3Quad(cl,p,10f,10f,0,new Vector4(black.X,black.Y,black.Z,jag),20,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false);
                }
                else {int peb=1+(int)(st.Rng%14);Sprite("Pebble"+peb,p,1,1,RwDeg(rot),black);}break;
            }
            case "dandelionpeach":
            {
                if(st.Attached&&st.Segs.Length>1){var pts=new List<Vector2>();var widths=new List<float>();for(int i=0;i<st.Segs.Length;i++){pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));widths.Add(.5f);}Vector4 stalkRoot=PalettePixel(paletteBytes,5,2),stalkTip=Lerp(C(.59f,.78f,.96f),black,paletteDarkness);DrawConsumableVariableLongMeshCustom(cl,pts,widths,false,f=>Lerp(stalkRoot,stalkTip,MathF.Pow(f,6f)),camX,camY,W,H);drew=true;}int puff=st.Floats.Length>0?(int)st.Floats[0]:5;Vector4 peach=Lerp(C(.59f,.78f,.96f),black,paletteDarkness*paletteDarkness),puffC=Lerp(Lerp(fog,Vector4.One,.5f),black,paletteDarkness),mid=Lerp(peach,puffC,.3f);float ang=RwDeg(rot)+180;Sprite("DangleFruit0A",p,.92f,1.11f,ang,WithA(peach,.6f));Sprite("JellyFish0B",p,.92f,1.11f,ang,puffC);Sprite("tinyStar",p,1,4,ang,WithA(mid,.9f));float baseLen=8f+MathF.Sin(st.Rng),arc=Lerp(90,170,(puff-1)/8f),start=-arc*.5f;for(int i=0;i<puff;i++){Vector2 d=RwRotate(rot,start+arc*(i/(float)Math.Max(1,puff-1)));float sc=.9f+MathF.Sin((st.Rng+i*puff))/10f,len=baseLen*sc+.2f*MathF.Sin((float)now*2f+i*puff);Sprite("SkyDandelion",p+d*len,sc,sc,RwDeg(rot),WithA(puffC,Lerp(.8f,.5f,i/(float)Math.Max(1,puff))));}break;
            }
            case "rotflypaper":
            {
                var pts=new List<Vector2>();for(int i=0;i<st.Segs.Length;i++)pts.Add(Vector2.Lerp(st.LastSegs[i],st.Segs[i],ts));if(pts.Count>=2){Vector4 tube=Lerp(C(.13f,0,.19f),black,.25f);DrawConsumableLongMesh(cl,pts,2f,2f,tube,camX,camY,W,H);drew=true;for(int i=0;i<st.Aux.Length;i++){Vector2 meta=st.Aux[i],q=SamplePolyline(pts,meta.Y),j=i+1<pts.Count?SafeNormalize(pts[Math.Min(pts.Count-1,(int)(meta.Y*(pts.Count-1))+1)]-pts[Math.Max(0,(int)(meta.Y*(pts.Count-1)))],Vector2.UnitY):Vector2.UnitY;q+=RwPerpendicular(j)*meta.X;float rad=st.Floats.Length>i*2?st.Floats[i*2]:.5f,eye=st.Floats.Length>i*2+1?st.Floats[i*2+1]:0;Vector4 bump=Lerp(tube,C(.36f,.06f,.38f),.35f);Sprite("Circle20",q,Lerp(.12f,.32f,rad),Lerp(.12f,.32f,rad),0,bump);if(eye>0)Sprite("Circle20",q,eye*.16f,eye*.16f,0,Lerp(C(.7f,.2f,.8f),Vector4.One,.25f));}
                    // NeuronFilledLeg constructor also mounts 2..6 SSOracleSwarmer objects along the distal leg.
                    int sw=Math.Clamp((int)Lerp(2,6,InvLerp(50,200,o.Handle.Length())),2,6);for(int i=0;i<sw;i++){if(((st.Rng>>(i%24))&1)==0)continue;float ft=Math.Clamp(1f-i*2f/Math.Max(2,pts.Count),.15f,.95f);Vector2 q=SamplePolyline(pts,ft),dir=SafeNormalize(SamplePolyline(pts,Math.Max(0,ft-.04f))-q,Vector2.UnitY),per=RwPerpendicular(dir);q+=per*(MathF.Sin(i)*7);Vector4 sc=Lerp(C(.65f,.85f,1f),black,.2f);FlatGlow(q,24,sc,.2f);Sprite("JetFishEyeA",q,.75f,1.2f,RwDeg(dir),sc);Sprite("deerEyeA2",q-dir*4,.65f,.7f,RwDeg(dir)+90,sc,0,.5f);Sprite("deerEyeA2",q-dir*4,.65f,-.7f,RwDeg(dir)+90,sc,0,.5f);Sprite("JetFishEyeB",q+per*2,1,Math.Max(.05f,.35f),RwDeg(dir),C(.5f,.5f,.5f));}}break;
            }
            case "gooieduck":
            {
                int seg=st.Floats.Length>0?(int)st.Floats[0]:5;Vector4 core=Lerp3(C(.35f,.8f,.82f),black,paletteDarkness/3f),husk=Lerp3(C(.19f,.16f,.07f),black,paletteDarkness);
                for(int i=0;i<st.GooieStringGoals.Length;i++){if(i<st.GooieStringFailed.Length&&st.GooieStringFailed[i])continue;float snap=i<st.GooieStringSnap.Length?st.GooieStringSnap[i]:0f;Vector2 goal=st.GooieStringGoals[i];float len=Math.Max(1f,Vector2.Distance(p,goal)*(1f-snap));Vector2 dir=SafeNormalize(goal-p,Vector2.UnitY);bool atGoal=i<st.GooieStringAnchorAtGoal.Length&&st.GooieStringAnchorAtGoal[i];Vector2 a=atGoal?goal:p,b=a+dir*(atGoal?-len:len);Ribbon(a,b,.5f,.5f,core);}
                Vector2 pulseOff=DegVec(st.GooiePulserB*100f);float bodyScale=.85f+MathF.Sin(st.GooiePulserA)/6f;Vector4 bodyCol=Lerp3(core,Vector4.One,.1f+MathF.Sin(st.GooiePulserA)/10f);Sprite("DangleFruit0A",p+pulseOff,bodyScale,bodyScale,RwDeg(rot),bodyCol);
                float step=360f/Math.Max(1,seg);Vector4 firstLeg=husk;for(int i=0;i<seg;i++){int sourceIndex=i+1;float ang=RwDeg(rot)+step*sourceIndex+270f,sx=.25f+MathF.Sin(st.GooiePulserB)/8f,sy=1.3f+MathF.Sin(st.GooiePulserB+st.GooiePulserA)/10f;Vector2 q=p+DegVec(ang)*-.1f;Vector4 lc=Lerp3(husk,black,.5f+MathF.Sin(sourceIndex*2f)/2f);if(i==0)firstLeg=lc;int frame=i<st.GooieLegFrames.Length?st.GooieLegFrames[i]:0;Sprite("LegsA"+frame,q,sx,sy,ang+MathF.Sin(st.GooiePulserA*sourceIndex)/8f,lc,.5f,.5f);}
                float glowScale=.95f+MathF.Sin(st.GooiePulserA)/25f;Vector4 glowTarget=Lerp3(Vector4.One,black,paletteDarkness/1.4f),glowCol=Lerp3(firstLeg,glowTarget,.34f+MathF.Sin(st.GooiePulserA)/20f);FlatGlow(p,160f*glowScale,glowCol,1f);break;
            }
            case "lillypuck":
            {
                RopeStalk();int leaves=st.Floats.Length>0?(int)st.Floats[0]:8;float lightRad=st.Floats.Length>1?st.Floats[1]:220f;Vector4 flower=st.Floats.Length>=5?C(st.Floats[2],st.Floats[3],st.Floats[4]):C(.7f,.9f,.9f),body=Lerp3(C(.04f,.35f,.2f),black,paletteDarkness);Sprite("DangleFruit0A",p,.8f,2f,RwDeg(rot),body,.5f,.5f);Vector2 root=p-rot*15f;float denom=Math.Max(1,leaves-2);Vector4 whiteDark=Lerp3(Vector4.One,black,paletteDarkness);
                for(int i=0;i<leaves;i++){float ang=i>=leaves-2?RwDeg(rot)-8f:RwDeg(rot)+180f+(i%2==0?1f:-1f)*(90f*(i/denom));Vector4 ca=Lerp3(flower,body,Math.Clamp(i/Math.Max(1f,leaves/2f),0f,1f)),cb=Lerp3(ca,whiteDark,paletteDarkness/20f);Sprite("DangleFruit0A",root,.5f,.9f,ang,ca,.5f,.02f);Sprite("DangleFruit0B",root,.5f,.9f,ang,cb,.5f,.02f);}
                LightGlow(root,lightRad,flower,paletteDarkness/4f);break;
            }
            case "glowweed":
            {
                RopeStalk(true);float lightRad=st.Floats.Length>0?st.Floats[0]:25f,pulse=7f+MathF.Sin(st.GlowCounter)*.3f;Vector4 gc=C(.8f,1f,.4f),leaf=Lerp3(gc,black,.4f),water=Lerp3(PalettePixel(paletteBytes,4,7),PalettePixel(paletteBytes,5,7),.5f);water.W=.6f+paletteDarkness/2f;
                // WaterNut shader is a GrabPass distortion. Keep its 1.2x1.6 authored footprint and water tint;
                // the actual source DangleFruit overlays and no-gameplay-impact LightSource are drawn below.
                Sprite("Futile_White",p,19.2f,25.6f,RwDeg(rot),water);Sprite("DangleFruit0A",p,.9f,1.3f,RwDeg(rot),gc);Sprite("DangleFruit0B",p,.9f,1.3f,RwDeg(rot),gc);Vector2 dir=SafeNormalize(rot,Vector2.UnitY);Sprite("DangleFruit2A",p+dir*10f,1.1f,-1.4f,RwDeg(rot),leaf);Sprite("DangleFruit2A",p-dir*10f,1.1f,1.4f,RwDeg(rot),leaf);LightGlow(p,lightRad*pulse,gc,pulse*paletteDarkness/8f);break;
            }
        }
        RuntimeObjectLog.WriteOnceInterpolated("RENDER-CONSUMABLE",o.Type,o.DataClass,o.Representation,$"0.3.155 ObjectsPage Consumable realized/rest preview; source body physics rad={ConsumablePhysical(o.Type).Rad:0.##}; attached={st.Attached}; real Futile atlas sprites; Layer1 occlusion; player/session interactions intentionally inert");return drew;
    }
}
