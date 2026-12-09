using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 CoralBrain / SS infrastructure runtime port.
// Source authority: Assembly-CSharp: CoralBrain/*, StarMatrix, ZapCoil,
// SuperStructureFuses, GravityDisruptor, DeepProcessing, SSLightRod and DaddyCorruption.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class CBPoint { public Vector2 Pos,Last,Vel; public CBPoint(Vector2 p){Pos=Last=p;} }
    private sealed class CBStemSeg
    {
        public CBPoint A=new(Vector2.Zero),B=new(Vector2.Zero); public Vector2 Direction=Vector2.UnitY,LastDirection=Vector2.UnitY; public float Size,Rad,Mass,ConRad,Rest; public bool First; public int MeshSegs,Dots; public readonly List<CBMycelium> Mycelia=new(); public CBNeuron Neuron;
    }
    private sealed class CBStem
    {
        public readonly List<CBStemSeg> Segs=new();
        // WallMycelia is a single shared CoralNeuronSystem runtime. The RVE reuses CBStem as
        // its lightweight holder for signature/RNG, so keep that holder's mycelia here too.
        public readonly List<CBMycelium> Mycelia=new();
        public Vector2 Root,RootDir; public float Size; public bool WithNeurons; public uint Rng; public int Sig; public double Last=-1,Carry;
    }
    private sealed class CBNeuron
    {
        public CBPoint[] P=Array.Empty<CBPoint>(); public Vector2? A,B,RootDirA,RootDirB; public float ConRad,Length; public uint Rng; public int Sig; public double Last=-1,Carry;
        public readonly List<CBMycelium> Mycelia=new(); public int MyceliaRows; public float[] BumpX=Array.Empty<float>(),BumpY=Array.Empty<float>(),Ping=Array.Empty<float>(),LastPing=Array.Empty<float>();
    }
    private sealed class CBMycelium { public CBPoint[] P=Array.Empty<CBPoint>(); public Vector2 Root,Dir,RandomMove; public float ConRad,Length; public uint Rng; public int OwnerIndex,Rest; public Vector4 Color; public object OwnerKey; public CBMycelium Connection; }
    private sealed class CBSpark { public Vector2 Pos; public float Life=1,LastLife=1,LifeTime; public uint Rng; }
    private sealed class CBCrabLeg { public CBPoint[] P=Array.Empty<CBPoint>(); public float ConRad; public Vector4 Color; }
    private sealed class CBCircuitBit { public int Tx,Ty; public Vector2 Pos,Last,Vel,Stuck,Size,Rot=Vector2.UnitY,DRot=Vector2.UnitY; public readonly List<int> Neighbors=new(); public readonly List<float> Dist=new(); public readonly List<float> Dir=new(); public bool InPlace=true; }
    private sealed class CBCircuit
    {
        public sealed class Connector { public int Bit; public Vector2 Rel; public readonly List<CBMycelium> Arms=new(); }
        public sealed class Crab { public int Bit,NextBit; public Vector2 Rel,NextRel; public float Prog=1,LastProg=1,MoveSpeed; public readonly List<CBCrabLeg> Legs=new(); public readonly List<Vector2> LegGrab=new(); public readonly List<int> LegBits=new(); }
        public readonly List<CBCircuitBit> Bits=new(); public readonly List<Connector> Connectors=new(); public readonly List<Crab> Crabs=new(); public uint Rng; public int Sig; public double Last=-1,Carry;
    }
    private sealed class CBStars
    {
        public sealed class Star { public Vector3 P; public int Circles; public readonly List<int> Links=new(); public readonly List<bool> Active=new(); }
        public readonly List<Star> Stars=new();
        public float X,Y,Z,LastX,LastY,LastZ,Xv,Yv,Zv,Xa,Ya,Za;
        public Vector3 Focus,LastFocus,GetToFocus;
        public uint Rng; public double Last=-1,Carry;
    }
    private sealed class CBZap { public float[,] Flicker=new float[2,4]; public float Disruption=-1,SmoothDisruption,TurnedOn=1,LastTurnedOn=1,ZapLit; public int Off; public bool Powered=true; public uint Rng; public double Last=-1,Carry; }
    private sealed class CBFuses { public int W,H,Depth; public float Size=10f; public float[,,] L= new float[1,1,5]; public float Broken,Power=1,PowerFlicker=1,Lightness,LastLightness,Smoothed; public int Mal,MalL,MalB,MalR,MalT; public bool GravityDependent; public uint Rng; public double Last=-1,Carry; public int Sig; }
    private sealed class CBGravity
    {
        public sealed class Speck { public Vector2 Pos,Last,Vel; public float Speed,Rad,NewRad; }
        public readonly List<Speck> Specks=new(); public float[,] Lights=new float[16,4]; public Vector2 PointDir,ToPointDir; public float DirFac,ToDirFac,Power=1,LastPower=1; public uint Rng; public double Last=-1,Carry; public int Sig;
    }
    private sealed class CBDeep { public float Power=1; public uint Rng; public double Last=-1,Carry; }
    private sealed class CBRod
    {
        public sealed class Vessel { public float Prog,LastProg,Speed,Size,Strength,LastStrength,Visible,LastVisible; }
        public readonly List<Vessel> Vessels=new(); public uint Rng; public int Sig; public double Last=-1,Carry;
    }
    private sealed class CBBulb { public int Tx,Ty; public Vector2 Pos,Stuck,EyeStalk,Dir,EyeDir,NextEyeDir,Vel; public float Rad,Rot,EyeSize,BodyTint,DotTint=1,DarknessScale=1,Focus,GetToFocus; public bool Eye,Dot,Black,CustomData,BodyInMidground; public int ReactionDelay; public string ColorMode="Default",Behavior="Passive"; public uint Rng; }
    private sealed class CBTubeBump { public Vector2 Pos; public float Size,Eye; }
    private sealed class CBTube { public CBPoint[] P=Array.Empty<CBPoint>(); public float ConRad,PushApart=.15f,Deadness; public Vector2 ADir,BDir; public Vector2? StuckA,StuckB; public uint Rng; public bool Restraint,Climbable; public int Kind,GraphicParts; public string ColorMode="Default"; public readonly List<CBTubeBump> Bumps=new(); }
    private sealed class CBStuckDaddy
    {
        public sealed class Chunk { public CBPoint P=new(Vector2.Zero); public float Rad,Mass; }
        public sealed class Tentacle { public int Chunk; public CBPoint[] P=Array.Empty<CBPoint>(); public float Ideal,ConRad; public Vector2 BaseDir; }
        public readonly List<Chunk> Chunks=new(); public readonly List<(int a,int b,float rest)> Connections=new(); public readonly List<Tentacle> Tentacles=new();
        public Vector2 Anchor,Handle; public bool Fixate; public int FixCounter; public Vector2[] Fixed=Array.Empty<Vector2>(); public uint Rng;
        public CBTube Restraint;
    }
    private sealed class CBCorruption { public readonly List<CBBulb> Bulbs=new(); public readonly List<CBTube> Tubes=new(); public readonly List<CBStuckDaddy> Daddies=new(); public int Sig; public uint Rng; public double Last=-1,Carry; }
    private sealed class CBBrokenAntiGravityState
    {
        public bool Init,On; public int Counter;
        public float From,To,Progress,Lights,LightsGetTo;
        public uint Rng=0x4252475Au; public double Last=-1,Carry,Eval=double.NaN;
        public float CachedGravity=1f,CachedElectricPower=1f;
    }
    private sealed class CBRegionRuntimeParams
    {
        public string Region="";
        public Vector4 CorruptionEffect=new(0f,0f,1f,1f);
        public Vector4 CorruptionEye=new(0f,0f,1f,1f);
        public Vector4 MudColor=new(.31f,.19f,.13f,1f);
        public float FuseSize=10f;
    }
    private readonly Dictionary<string,CBRegionRuntimeParams> cbRegionParamsCache=new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,CBStem> cbStems=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,CBNeuron> cbNeurons=new();
    private readonly Dictionary<int,CBCircuit> cbCircuits=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,CBStars> cbStars=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,CBZap> cbZaps=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,CBFuses> cbFuses=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,CBGravity> cbGravity=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,CBDeep> cbDeep=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,CBRod> cbRods=new();
    private CBCorruption cbCorruption;
    private CBStem cbWallMyceliaShared;
    private Vector2 cbCoralWind; private uint cbCoralWindRng=0x434F5241u; private double cbCoralSystemLast=-1,cbCoralSystemCarry;
    private readonly List<CBSpark> cbNeuronSparks=new();
    private readonly CBBrokenAntiGravityState cbBrokenGravity=new();

    // 0.3.445: CoralBrain/Daddy systems are rendered once by their first authored host but used to
    // rescan the full placed-object list several times every frame. Keep live object references in
    // revision-keyed ordered buckets; only classification is cached, not simulation state.
    private IntegratedDevToolsState cbObjectIndexState;
    private int cbObjectIndexRevision=int.MinValue,cbObjectIndexCount=-1;
    private IntegratedDevToolsState.ObjectInstance cbFirstCoralSystemObject,cbFirstDaddyHost;
    private readonly List<IntegratedDevToolsState.ObjectInstance> cbIndexedNeurons=new();
    private readonly List<IntegratedDevToolsState.ObjectInstance> cbIndexedStems=new();
    private readonly List<IntegratedDevToolsState.ObjectInstance> cbIndexedDaddyPlaces=new();
    private readonly List<IntegratedDevToolsState.ObjectInstance> cbIndexedDaddySystem=new();
    private void EnsureCBObjectIndex(IntegratedDevToolsState state)
    {
        int count=state?.Objects?.Count??0;
        if(ReferenceEquals(cbObjectIndexState,state)&&cbObjectIndexRevision==(state?.Revision??int.MinValue)&&cbObjectIndexCount==count)return;
        cbFirstCoralSystemObject=null;cbFirstDaddyHost=null;cbIndexedNeurons.Clear();cbIndexedStems.Clear();cbIndexedDaddyPlaces.Clear();cbIndexedDaddySystem.Clear();
        if(state?.Objects!=null)foreach(var o in state.Objects)
        {
            if(o==null)continue;string t=o.Type??"";
            if(cbFirstCoralSystemObject==null&&IsCoralNeuronSystemType(t))cbFirstCoralSystemObject=o;
            if(t.Equals("CoralNeuron",StringComparison.OrdinalIgnoreCase))cbIndexedNeurons.Add(o);
            else if(t.Equals("CoralStem",StringComparison.OrdinalIgnoreCase)||t.Equals("CoralStemWithNeurons",StringComparison.OrdinalIgnoreCase))cbIndexedStems.Add(o);
            if(t.Equals("Corruption",StringComparison.OrdinalIgnoreCase)||t.Equals("PassiveCorruption",StringComparison.OrdinalIgnoreCase)){cbIndexedDaddyPlaces.Add(o);if(cbFirstDaddyHost==null)cbFirstDaddyHost=o;}
            if(IsDaddySystemType(t))cbIndexedDaddySystem.Add(o);
        }
        cbObjectIndexState=state;cbObjectIndexRevision=state?.Revision??int.MinValue;cbObjectIndexCount=count;
    }

    private static bool IsCoralNeuronSystemType(string t)=>t is "CoralStem" or "CoralStemWithNeurons" or "CoralNeuron" or "CoralCircuit" or "WallMycelia";
    private static bool IsDaddySystemType(string t)=>t is "Corruption" or "PassiveCorruption" or "CorruptionTube" or "StuckDaddy";
    private static bool IsCoralBrainRuntimeType(string t)=>t is "CoralStem" or "CoralStemWithNeurons" or "CoralNeuron" or "CoralCircuit" or "WallMycelia" or "ProjectedStars" or "SuperStructureFuses" or "DeepProcessing" or "GravityDisruptor" or "ZapCoil" or "SSLightRod" or "Corruption" or "CorruptionTube" or "CorruptionDarkness" or "StuckDaddy" or "PassiveCorruption";
    private CBRegionRuntimeParams CBRegionParams(LevelDocument doc)
    {
        string room="";
        try{room=Path.GetFileNameWithoutExtension(doc?.FilePath??"")??"";}catch{}
        string region=room;int us=region.IndexOf('_');if(us>0)region=region.Substring(0,us);
        region=region.Trim().ToUpperInvariant();
        string key=(atlasRoot??"")+"|"+region;
        if(cbRegionParamsCache.TryGetValue(key,out var cached))return cached;
        var rp=new CBRegionRuntimeParams{Region=region};
        // Region.IsRubiconRegion(name) in RW 1.11.8 is exactly name == "hr".
        if(region.Equals("HR",StringComparison.OrdinalIgnoreCase))
        {
            // RainWorld.SaturatedGold = GoldRGB * 2; GoldRGB=(.529,.365,.184).
            rp.CorruptionEffect=rp.CorruptionEye=new Vector4(1.058f,.73f,.368f,1f);
        }
        else if(!string.IsNullOrWhiteSpace(atlasRoot)&&!string.IsNullOrWhiteSpace(region))
        {
            try
            {
                string props=Path.Combine(atlasRoot,"RainWorld_Data","StreamingAssets","World",region,"properties.txt");
                if(File.Exists(props))
                {
                    foreach(string raw in File.ReadAllLines(props))
                    {
                        // Region.LoadProperties does NOT strip '#': a six-digit mudColor may itself be
                        // written with a leading # by region packs/tools.  The old RVE parser removed
                        // everything from '#', silently falling back to MudPit.defaultColor.  Preserve
                        // the value and only ignore whole-line comments here.
                        string line=(raw??"").Trim();
                        if(line.Length==0||line.StartsWith("//",StringComparison.Ordinal)||line.StartsWith("# ",StringComparison.Ordinal))continue;
                        int colon=line.IndexOf(':');if(colon<=0)continue;string name=line.Substring(0,colon).Trim(),val=line.Substring(colon+1).Trim();
                        if(name.Equals("corruptionEffectColor",StringComparison.OrdinalIgnoreCase)&&CBParseRegionColor(val,out var ec))rp.CorruptionEffect=ec;
                        else if(name.Equals("corruptionEyeColor",StringComparison.OrdinalIgnoreCase)&&CBParseRegionColor(val,out var eye))rp.CorruptionEye=eye;
                        else if(name.Equals("mudColor",StringComparison.OrdinalIgnoreCase))
                        {
                            // Region.LoadProperties accepts either r,g,b floats or one hex token.
                            if(CBParseRegionColor(val,out var mc))rp.MudColor=mc;
                            else
                            {
                                string hx=val.Trim();if(hx.StartsWith("#",StringComparison.Ordinal))hx=hx.Substring(1);
                                if(hx.Length==6&&int.TryParse(hx,System.Globalization.NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int rgb))
                                    rp.MudColor=new Vector4(((rgb>>16)&255)/255f,((rgb>>8)&255)/255f,(rgb&255)/255f,1f);
                            }
                        }
                        else if(name.Equals("fuseSize",StringComparison.OrdinalIgnoreCase)&&float.TryParse(val,NumberStyles.Float,CultureInfo.InvariantCulture,out float fs)&&fs>0.01f)rp.FuseSize=fs;
                    }
                }
            }catch{}
        }
        cbRegionParamsCache[key]=rp;
        return rp;
    }
    private static bool CBParseRegionColor(string s,out Vector4 c)
    {
        c=new Vector4(0,0,1,1);var a=(s??"").Split(',');if(a.Length!=3)return false;
        if(!float.TryParse(a[0].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float r)||!float.TryParse(a[1].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float g)||!float.TryParse(a[2].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float b))return false;
        c=new Vector4(r,g,b,1f);return true;
    }
    private static float CBRad(IntegratedDevToolsState.ObjectInstance o)
    {
        Vector2 h=o.Handle; if(h.LengthSquared()<.0001f)h=new(FieldFloat(o,"handlePos.x"),FieldFloat(o,"handlePos.y",100)); return h.Length();
    }
    private static Vector2 CBHandle(IntegratedDevToolsState.ObjectInstance o)
    { Vector2 h=o.Handle;return h.LengthSquared()>.0001f?h:new(FieldFloat(o,"handlePos.x"),FieldFloat(o,"handlePos.y",100)); }
    private static float CBInv(float a,float b,float x)=>a==b?0:Math.Clamp((x-a)/(b-a),0,1);
    private static Vector2 CBPerp(Vector2 v)=>new(-v.Y,v.X);
    private static Vector2 CBNorm(Vector2 v,Vector2 fallback){return v.LengthSquared()<1e-8f?fallback:Vector2.Normalize(v);}
    private static float CBMap(float x,float a,float b,float c,float d)=>Lerp(c,d,CBInv(a,b,x));
    private static Vector2 CBRnv(ref uint r){float a=Next01(ref r)*MathF.PI*2;return new(MathF.Cos(a),MathF.Sin(a));}
    private static Vector3 CBInsideUnitSphere(ref uint r)
    {
        // Unity Random.insideUnitSphere semantics: uniform rejection inside a unit cube.
        for(int i=0;i<64;i++){var p=new Vector3(Lerp(-1,1,Next01(ref r)),Lerp(-1,1,Next01(ref r)),Lerp(-1,1,Next01(ref r)));if(p.LengthSquared()<=1f)return p;}
        return Vector3.Zero;
    }
    private static Vector2 CBSlerpDir(Vector2 a,Vector2 b,float t)
    {
        a=CBNorm(a,Vector2.UnitY);b=CBNorm(b,a);float aa=MathF.Atan2(a.Y,a.X),bb=MathF.Atan2(b.Y,b.X),d=bb-aa;while(d>MathF.PI)d-=MathF.PI*2;while(d<-MathF.PI)d+=MathF.PI*2;float q=aa+d*t;return new(MathF.Cos(q),MathF.Sin(q));
    }
    private static float CBDistanceToLine(Vector2 v,Vector2 l2,Vector2 l1)
    {
        float dx=l2.X-l1.X,dy=l2.Y-l1.Y,den=MathF.Sqrt(dx*dx+dy*dy);if(den<1e-6f)return 0;return (dy*v.X-dx*v.Y+l2.X*l1.Y-l2.Y*l1.X)/den;
    }
    private static int CBTerrainProximity(LevelDocument doc,int tx,int ty,int max=6)
    { if(TileAnySolid(doc,tx,ty))return 0;for(int d=1;d<=max;d++)for(int y=-d;y<=d;y++)for(int x=-d;x<=d;x++)if(Math.Abs(x)==d||Math.Abs(y)==d)if(TileAnySolid(doc,tx+x,ty+y))return d;return max+1; }
    private static Vector2 CBTerrainAway(LevelDocument doc,Vector2 p)
    { int tx=(int)MathF.Floor(p.X/20),ty=(int)MathF.Floor(p.Y/20);Vector2 n=Vector2.Zero;for(int y=-2;y<=2;y++)for(int x=-2;x<=2;x++){if(x==0&&y==0)continue;if(TileAnySolid(doc,tx+x,ty+y))n-=new Vector2(x,y)/(x*x+y*y);}return CBNorm(n,Vector2.Zero); }
    private static void CBConstrain(CBPoint a,CBPoint b,float dist,float fac=.5f)
    { Vector2 d=a.Pos-b.Pos;float l=d.Length();if(l<1e-5f)return;Vector2 m=d/l*((dist-l)*fac);a.Pos+=m;a.Vel+=m;b.Pos-=m;b.Vel-=m; }
    private static Vector2 CBClampMagnitude(Vector2 v,float max){float l=v.Length();return l>max&&l>1e-6f?v/l*max:v;}
    private static void CBConstrainRaw(CBPoint a,CBPoint b,float dist)
    {Vector2 d=a.Pos-b.Pos;float l=d.Length();if(l<1e-5f)return;Vector2 m=d/l*((dist-l)*.5f);a.Pos+=m;a.Vel+=m;b.Pos-=m;b.Vel-=m;}
    private static void CBNeuronConnect(CBPoint a,CBPoint b,float conRad)
    {Vector2 d=a.Pos-b.Pos;float l=d.Length();if(l<1e-5f)return;float f=CBInv(0,conRad,l);Vector2 m=d/l*((conRad-l)*.5f*f);a.Pos+=m;a.Vel+=m;b.Pos-=m;b.Vel-=m;}
    private static Vector2 CBTerrainAwayExact(LevelDocument doc,Vector2 p)
    {
        int tx=(int)MathF.Floor(p.X/20f),ty=(int)MathF.Floor(p.Y/20f);Vector2 sum=Vector2.Zero;Vector2[] ds={new(-1,0),new(0,-1),new(1,0),new(0,1)};
        for(int i=0;i<4;i++){int nx=tx+(int)ds[i].X,ny=ty+(int)ds[i].Y;if(TileAnySolid(doc,nx,ny))continue;float q=0;for(int j=0;j<4;j++)q+=CBTerrainProximity(doc,nx+(int)ds[j].X,ny+(int)ds[j].Y);sum+=ds[i]*q;}
        return CBNorm(sum,Vector2.Zero);
    }
    private static Vector2 CBStemTerrainAway(LevelDocument doc,Vector2 p)
    {
        // StemSegment.Update is slightly different from Mycelium/CorruptionTube: each candidate
        // non-solid cardinal tile sums Min(4, terrainProximity) over its four neighbours.
        // RVE has no compiled AIMap narrowSpace flag, so the Solid check is exact and narrowSpace
        // is the only unavailable AIMap predicate here.
        int tx=(int)MathF.Floor(p.X/20f),ty=(int)MathF.Floor(p.Y/20f);Vector2 sum=Vector2.Zero;Vector2[] ds={new(-1,0),new(0,-1),new(1,0),new(0,1)};
        for(int i=0;i<4;i++)
        {
            int nx=tx+(int)ds[i].X,ny=ty+(int)ds[i].Y;if(TileAnySolid(doc,nx,ny))continue;float q=0;
            for(int j=0;j<4;j++)q+=Math.Min(4,CBTerrainProximity(doc,nx+(int)ds[j].X,ny+(int)ds[j].Y));
            sum+=ds[i]*q;
        }
        return CBNorm(sum,Vector2.Zero);
    }
    private static void CBFindNeuronRoot(LevelDocument doc,Vector2 original,out Vector2? rootDir,out Vector2 adjusted)
    {
        rootDir=null;adjusted=original;int tx=(int)MathF.Floor(original.X/20f),ty=(int)MathF.Floor(original.Y/20f);Vector2[] ds={new(-1,0),new(0,-1),new(1,0),new(0,1)};
        for(int i=0;i<4;i++)if(TileAnySolid(doc,tx+(int)ds[i].X,ty+(int)ds[i].Y)){rootDir=-ds[i];Vector2 mid=new(tx*20+10,ty*20+10);adjusted=ds[i].X==0?new Vector2(original.X,mid.Y-rootDir.Value.Y*20f):new Vector2(mid.X-rootDir.Value.X*20f,original.Y);}
    }
    private static int CBSig(IntegratedDevToolsState.ObjectInstance o)=>HashCode.Combine(o.Type,(int)o.Pos.X,(int)o.Pos.Y,(int)CBHandle(o).X,(int)CBHandle(o).Y,o.RawData??"");
    private static int CBFixedSteps(ref double last,ref double carry,double now)
    {
        if(last<0)last=now-1.0/40.0;
        double ticks=Math.Max(0,now-last)*40.0+carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);carry=ticks-steps;last=now;return steps;
    }
    private static float CBSCurve(float x,float k)
    {
        x=x*2f-1f;if(x<0){x=Math.Abs(1f+x);return k*x/(k-x+1f)*.5f;}k=-1f-k;return .5f+k*x/(k-x+1f)*.5f;
    }
    private static bool CBRuntimeLayerTerrain(LevelDocument doc,int layer,int tx,int wy,out int terrain)
    {
        terrain=0;if(doc?.Cells==null||layer<0||layer>2||!RainWorldRoomSpace.RuntimeTileInBounds(doc,tx,wy))return false;
        int ex=tx+doc.BufferLeft,ey=doc.BufferTop+(RainWorldRoomSpace.RuntimeHeight(doc)-1-wy);if(ex<0||ex>=doc.Width||ey<0||ey>=doc.Height)return false;
        var cell=doc.Cells[layer,ex,ey];if(cell==null)return false;terrain=cell.Terrain;return true;
    }
    private static bool CBWallBehind(LevelDocument doc,int tx,int wy)
    {
        // authoring source geometry has three depth layers. Rain World's compiled Room.Tile.wallbehind
        // is the "there is terrain behind this front-air tile" bit; use the actual deeper geometry
        // instead of the old terrain-proximity guess.
        return (CBRuntimeLayerTerrain(doc,1,tx,wy,out int t1)&&t1!=0)||(CBRuntimeLayerTerrain(doc,2,tx,wy,out int t2)&&t2!=0);
    }
    private float CBRoomGravity(IntegratedDevToolsState state,double now)
    {
        if(cbBrokenGravity.Eval==now)return cbBrokenGravity.CachedGravity;
        float zero=Math.Clamp(CBEffectAmount(state,"ZeroG"),0f,1f);if(zero<1f)zero=Lerp(0f,.85f,zero);
        float broken=Math.Clamp(CBEffectAmount(state,"BrokenZeroG"),0f,1f);
        if(broken>0f)
        {
            var g=cbBrokenGravity;if(!g.Init){g.Init=true;g.On=Next01(ref g.Rng)<.5f;g.From=g.To=g.On?1f:0f;g.Lights=g.To;g.LightsGetTo=g.To;g.Counter=0;}
            int steps=CBFixedSteps(ref g.Last,ref g.Carry,now);for(int z=0;z<steps;z++)
            {
                g.Counter--;if(g.Counter<1){g.On=!g.On;g.Counter=8*40+(int)(Next01(ref g.Rng)*((18-8)*40));g.From=g.To;g.To=g.On?1f:0f;g.Progress=0f;}
                if(g.Progress<1f)
                {
                    g.Progress=Math.Min(1f,g.Progress+.008333334f);
                    if(Next01(ref g.Rng)<.125f)
                    {
                        float inv=CBInv(0f,.5f,g.Progress);
                        float exponent=CBMap(g.Progress,0f,.6f,1f,0f);
                        float f=MathF.Pow(Next01(ref g.Rng)*MathF.Pow(inv,.5f),exponent);
                        g.LightsGetTo=Lerp(g.From,g.To,f);
                    }
                }
                else g.LightsGetTo=g.To;
                float ln=Lerp(g.Lights,g.LightsGetTo,.15f);g.Lights=ln>=g.LightsGetTo?Math.Max(ln-.000833333354f,g.LightsGetTo):Math.Min(ln+.000833333354f,g.LightsGetTo);
            }
            float cur=Lerp(g.From,g.To,CBSCurve(CBInv(.35f,1f,g.Progress),.5f));zero=Math.Max(zero,broken*cur);
            g.CachedElectricPower=Math.Clamp(g.Lights,0f,1f);
        }
        cbBrokenGravity.Eval=now;cbBrokenGravity.CachedGravity=Math.Clamp(1f-zero,0f,1f);return cbBrokenGravity.CachedGravity;
    }
    private float CBRoomElectricPower(IntegratedDevToolsState state,double now)
    {
        _=CBRoomGravity(state,now);
        // Room.ElectricPower: BrokenZeroG uses BrokenAntiGravity.CurrentLightsOn; without it the neutral room-power state is 1.
        return CBEffectAmount(state,"BrokenZeroG")>0f?Math.Clamp(cbBrokenGravity.CachedElectricPower,0f,1f):1f;
    }
    private float CBBrokenCurrentAntiGravity(IntegratedDevToolsState state,double now)
    {
        // GravityDisruptor.Update reads BrokenAntiGravity.CurrentAntiGravity directly.
        // Re-evaluate the shared AntiGravity state once so mixed ZeroG/BrokenZeroG does not
        // collapse this into the derived room.gravity value.
        _=CBRoomGravity(state,now);
        if(CBEffectAmount(state,"BrokenZeroG")<=0f)return 1f;
        return Math.Clamp(Lerp(cbBrokenGravity.From,cbBrokenGravity.To,CBSCurve(CBInv(.35f,1f,cbBrokenGravity.Progress),.5f)),0f,1f);
    }
    private float CBDepthAtWorld(Vector2 world)
    {
        if(lastLevelPixels==null||lastLevelW<=0||lastLevelH<=0)return 1f;
        int x=Math.Clamp((int)MathF.Floor(world.X-lastCamX),0,lastLevelW-1),y=Math.Clamp((int)MathF.Floor(world.Y-lastCamY),0,lastLevelH-1);
        int k=(y*lastLevelW+x)*4;if(k+2>=lastLevelPixels.Length)return 1f;byte r=lastLevelPixels[k+2],g=lastLevelPixels[k+1],b=lastLevelPixels[k];
        if(r==255&&g==255&&b==255)return 1f;return ((Math.Max(1,(int)r)-1)%30)/30f;
    }

    private bool RenderCoralBrainObject(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,MainForm.PreviewRuntimeSettingsBridge roomSettings,byte[] paletteBytes)
    {
        EnsureCBObjectIndex(state);
        switch(o.Type)
        {
            case "CoralStem": case "CoralStemWithNeurons": case "CoralNeuron": case "CoralCircuit": case "WallMycelia":
                var first=cbFirstCoralSystemObject; if(!ReferenceEquals(first,o))return false;
                RenderCoralNeuronSystem(cl,doc,state,camX,camY,W,H,atmosphere,paletteBytes);return true;
            case "ProjectedStars":
                // StarMatrix lives in BackgroundShortcuts and is rendered by RenderPreLevelShadows()
                // before LevelColor. Do not duplicate it in this post-Level placed-object pass.
                return true;
            case "ZapCoil": RenderZapCoil(cl,state,o,camX,camY,W,H,atmosphere);return true;
            case "SuperStructureFuses": RenderSuperStructureFuses(cl,doc,state,o,camX,camY,W,H,atmosphere);return true;
            case "GravityDisruptor": RenderGravityDisruptor(cl,doc,state,o,camX,camY,W,H,atmosphere);return true;
            case "DeepProcessing": RenderDeepProcessing(cl,state,o,camX,camY,W,H,atmosphere);return true;
            case "SSLightRod": RenderSSLightRod(cl,doc,state,o,camX,camY,W,H,atmosphere,paletteBytes);return true;
            case "Corruption": case "PassiveCorruption": case "CorruptionTube": case "StuckDaddy":
                var df=cbFirstDaddyHost;
                if(df==null)return false; // exact Room.Loaded rule: no DaddyCorruption host => no tube/stuck daddy runtime.
                if(!ReferenceEquals(df,o))return false; RenderDaddyCorruption(cl,doc,state,camX,camY,W,H,atmosphere,paletteBytes);return true;
            case "CorruptionDarkness": RenderCorruptionDarkness(cl,o,camX,camY,W,H,atmosphere);return true;
        }
        return false;
    }

    private void RenderCoralNeuronSystem(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] pal)
    {
        double now=atmosphere?.RuntimeTime??0;float roomGravity=CBRoomGravity(state,now);var shapes=new List<ColorVertex>();var inds=new List<ushort>();
        // CoralNeuronSystem.Update is a Rain World tick, not a render-frame callback.
        int systemSteps=CBFixedSteps(ref cbCoralSystemLast,ref cbCoralSystemCarry,now);
        for(int z=0;z<systemSteps;z++)cbCoralWind=CBClampMagnitude(cbCoralWind+CBRnv(ref cbCoralWindRng)*(.2f*Next01(ref cbCoralWindRng)),1f);
        // Direct neurons are independent ropes but belong to the one CoralNeuronSystem.
        foreach(var o in cbIndexedNeurons) if(PreviewObjectVisible(o))
        {
            int sig=CBSig(o); if(!cbNeurons.TryGetValue(o,out var n)||n.P.Length==0||n.Sig!=sig){n=InitNeuron(doc,o.Pos,o.Pos+CBHandle(o),CBHandle(o).Length(),unchecked((uint)sig));n.Sig=sig;cbNeurons[o]=n;}
            StepNeuron(doc,n,now); DrawNeuron(shapes,inds,n,camX,camY,W,H,pal);
        }
        foreach(var o in cbIndexedStems) if(PreviewObjectVisible(o))
        {
            int sig=CBSig(o);if(!cbStems.TryGetValue(o,out var s)||s.Sig!=sig){s=InitStem(doc,o,sig,o.Type.Equals("CoralStemWithNeurons",StringComparison.OrdinalIgnoreCase));cbStems[o]=s;}
            StepStem(doc,s,roomGravity,now);DrawStem(shapes,inds,s,camX,camY,W,H,pal);
        }
        DrawWallMycelia(doc,state,shapes,inds,camX,camY,W,H,now);
        DrawCoralCircuits(cl,doc,state,shapes,inds,camX,camY,W,H,pal,now,atmosphere);
        StepCoralMyceliumNetwork(shapes,inds,camX,camY,W,H,systemSteps);
        DrawShapes(cl,shapes,inds);
        foreach(var o in cbIndexedStems) if(PreviewObjectVisible(o))if(cbStems.TryGetValue(o,out var stem))DrawStemFutileSprites(cl,stem,camX,camY,W,H,now,pal);
        RuntimeObjectLog.WriteOnce("RENDER-SYSTEM","CoralNeuronSystem","CoralBrain","Room.Loaded/AIMapReady","shared stems+neurons+wall mycelia+transitive CoralCircuit groups; 40 Hz physics and StemSegment main/highlight mesh + Circle20 connector/3-dot sprite topology");
    }

    private CBNeuron InitNeuron(LevelDocument doc,Vector2? a,Vector2? b,float length,uint seed)
    {
        var n=new CBNeuron{A=a,B=b,Length=Math.Max(1,length),Rng=unchecked((uint)(int)length)|1};
        Vector2? initA=a,initB=b;
        if(a.HasValue){CBFindNeuronRoot(doc,a.Value,out var rd,out var adj);n.RootDirA=rd;initA=adj;}
        if(b.HasValue){CBFindNeuronRoot(doc,b.Value,out var rd,out var adj);n.RootDirB=rd;initB=adj;}
        int count=Math.Clamp((int)(length/20f),1,200);if(count<2)count=2;n.P=new CBPoint[count];
        for(int i=0;i<count;i++)
        {
            float t=i/(float)(count-1);Vector2 p=Vector2.Zero;
            if(initA.HasValue&&initB.HasValue)p=Vector2.Lerp(initA.Value,initB.Value,t)+CBRnv(ref n.Rng)*Next01(ref n.Rng);else if(initB.HasValue)p=initB.Value;
            n.P[i]=new CBPoint(p);n.P[i].Vel=CBRnv(ref n.Rng)*Next01(ref n.Rng);
        }
        n.MyceliaRows=Math.Min(Math.Max(0,count-2),20);n.ConRad=length/count*1.5f;
        for(int row=0;row<n.MyceliaRows;row++)for(int side=0;side<2;side++)
        {
            int ownerIndex=row*2+side,seg=CBNeuronSegmentOfMycelium(n,ownerIndex);float contour=CBNeuronMycLengthContour(n,row);float len=Math.Min(Lerp(30,300,Next01(ref n.Rng)),Lerp(30,300,contour));Vector2 dir=CBPerp(CBNorm(n.P[Math.Min(n.P.Length-1,seg+1)].Pos-n.P[seg].Pos,Vector2.UnitX))*(side==0?-1:1);var m=InitMycelium(n.P[seg].Pos,dir,len,ref n.Rng);m.OwnerIndex=ownerIndex;m.OwnerKey=n;m.Color=NeuronColor(seg/(float)Math.Max(1,n.P.Length-1));n.Mycelia.Add(m);
        }
        int bumps=(int)(count*1.2f);n.BumpX=new float[bumps];n.BumpY=new float[bumps];n.Ping=new float[bumps];n.LastPing=new float[bumps];for(int i=0;i<bumps;i++){n.BumpX[i]=Lerp(-1,1,Next01(ref n.Rng));n.BumpY[i]=Next01(ref n.Rng);}
        return n;
    }
    private static int CBNeuronSegmentOfMycelium(CBNeuron n,int myc)
    {
        int rows=n.MyceliaRows;if(n.P.Length-2<=rows)return myc/2+1;int q=myc/2;
        if(n.RootDirA.HasValue&&n.RootDirB.HasValue)return n.P.Length/2-rows/2+q;
        if(n.RootDirA.HasValue&&!n.RootDirB.HasValue)return n.P.Length-1-rows+q;
        return !n.RootDirA.HasValue&&n.RootDirB.HasValue||q<rows/2?q+1:n.P.Length-1-rows+q;
    }
    private static float CBNeuronMycLengthContour(CBNeuron n,int i)
    {
        int rows=n.MyceliaRows;
        if(n.RootDirA.HasValue&&n.RootDirB.HasValue)return Math.Min(CBInv(0,4,i),CBInv(rows-1,rows-5,i));
        if(n.RootDirA.HasValue&&!n.RootDirB.HasValue)return CBInv(0,rows/2f,i);
        if(!n.RootDirA.HasValue&&n.RootDirB.HasValue)return CBInv(rows-1,rows/2f,i);
        return Math.Max(CBInv(10,0,i),CBInv(rows-11,rows-1,i));
    }
    private CBMycelium InitMycelium(Vector2 root,Vector2 dir,float len,ref uint seed)
    {
        Vector2 resetDir=dir.LengthSquared()<1e-8f?Vector2.Zero:Vector2.Normalize(dir);
        var m=new CBMycelium{Root=root,Dir=resetDir,Length=Math.Max(0,len),Rng=seed|1};int c=Math.Clamp((int)(Math.Max(len,Lerp(len,40,.5f))/15f),2,20);m.ConRad=len/c;m.P=new CBPoint[c];Vector2 end=root+len*.6f*resetDir;float span=Vector2.Distance(root,end);Vector2 ca=root+CBNorm(CBNorm(end-root,Vector2.Zero)+CBRnv(ref m.Rng),Vector2.UnitY)*(span*.5f);Vector2 cb=end+CBNorm(CBNorm(root-end,Vector2.Zero)+CBRnv(ref m.Rng),Vector2.UnitY)*(span*.5f);for(int i=0;i<c;i++){float f=i/(float)(c-1);Vector2 p=Bezier(root,ca,end,cb,f)+CBRnv(ref m.Rng);m.P[i]=new CBPoint(p);m.P[i].Vel=CBRnv(ref m.Rng);}seed=m.Rng;return m;
    }
    private void StepMycelium(LevelDocument doc,CBMycelium m)
    {
        for(int i=0;i<m.P.Length;i++){var p=m.P[i];p.Last=p.Pos;p.Pos+=p.Vel;p.Vel*=.999f;if(i>0){CBConstrainRaw(p,m.P[i-1],m.ConRad);if(i>1){Vector2 d=CBNorm(p.Pos-m.P[i-2].Pos,Vector2.Zero);p.Vel+=d*.2f;m.P[i-2].Vel-=d*.2f;}}int prox=CBTerrainProximity(doc,(int)MathF.Floor(p.Pos.X/20f),(int)MathF.Floor(p.Pos.Y/20f));if(prox<4)p.Vel+=CBTerrainAwayExact(doc,p.Pos)*CBMap(prox,0,3,2,.2f);}m.P[0].Pos=m.Root;m.P[0].Vel=Vector2.Zero;if(m.Rest>0)m.Rest--;
    }
    private void StepNeuron(LevelDocument doc,CBNeuron n,double now)
    {
        int steps=CBFixedSteps(ref n.Last,ref n.Carry,now);for(int z=0;z<steps;z++)StepNeuronTick(doc,n);
    }
    private void StepNeuronTick(LevelDocument doc,CBNeuron n)
    {
        for(int i=2;i<n.P.Length;i++){Vector2 d=CBNorm(n.P[i].Pos-n.P[i-2].Pos,Vector2.Zero);n.P[i-2].Vel-=d*.15f;n.P[i].Vel+=d*.15f;}
        for(int i=0;i<n.P.Length;i++)
        {
            float f=i/(float)Math.Max(1,n.P.Length-1);var p=n.P[i];p.Last=p.Pos;p.Pos+=p.Vel;p.Vel*=.999f;int prox=CBTerrainProximity(doc,(int)MathF.Floor(p.Pos.X/20f),(int)MathF.Floor(p.Pos.Y/20f));if(prox<4)p.Vel+=CBTerrainAwayExact(doc,p.Pos)*CBMap(prox,0,3,2,.2f);
            p.Vel+=cbCoralWind*.005f;
            if(f<.5f){if(n.RootDirA.HasValue)p.Vel+=n.RootDirA.Value*(CBInv(.25f,0,f)*.5f);else if(n.A.HasValue)p.Vel+=CBClampMagnitude(n.A.Value-p.Pos,40f)/420f*CBInv(.25f,0,f);}
            else if(f>.5f){if(n.RootDirB.HasValue)p.Vel+=n.RootDirB.Value*(CBInv(.75f,1,f)*.5f);else if(n.B.HasValue)p.Vel+=CBClampMagnitude(n.B.Value-p.Pos,40f)/420f*CBInv(.75f,1,f);}
        }
        CBNeuronPin(n);for(int i=n.P.Length-1;i>0;i--)CBNeuronConnect(n.P[i],n.P[i-1],n.ConRad);CBNeuronPin(n);for(int i=1;i<n.P.Length;i++)CBNeuronConnect(n.P[i],n.P[i-1],n.ConRad);CBNeuronPin(n);
        foreach(var m in n.Mycelia){int seg=CBNeuronSegmentOfMycelium(n,m.OwnerIndex);seg=Math.Clamp(seg,0,n.P.Length-2);m.Root=n.P[seg].Pos;m.Dir=CBPerp(CBNorm(n.P[seg+1].Pos-n.P[seg].Pos,Vector2.UnitX))*(m.OwnerIndex%2==0?-1:1);StepMycelium(doc,m);if(m.P.Length>1)m.P[1].Vel+=m.Dir;if(m.P.Length>2)m.P[2].Vel+=m.Dir*.5f;}
        for(int i=0;i<n.Ping.Length;i++){n.LastPing[i]=n.Ping[i];n.Ping[i]=Math.Max(0,n.Ping[i]-.1f);if(n.Ping[i]==0&&Next01(ref n.Rng)<1f/60f)n.Ping[i]=1;}
        }
    private static void CBNeuronPin(CBNeuron n)
    {if(n.RootDirA.HasValue&&n.A.HasValue){n.P[0].Pos=n.A.Value-n.RootDirA.Value*10f;n.P[0].Vel=Vector2.Zero;}if(n.RootDirB.HasValue&&n.B.HasValue){n.P[^1].Pos=n.B.Value-n.RootDirB.Value*10f;n.P[^1].Vel=Vector2.Zero;}}

    private static Vector4 NeuronColor(float f){f=Math.Abs(f-.5f)*2;float h=Lerp(1.025f,.9638889f,.5f+.5f*f*f*f);h-=MathF.Floor(h);return Hsl(h,CBMap(f,.8f,1f,1f,.5f),CBMap(f,.7f,1f,.5f,.15f));}
    private static float NeuronRad(float f)=>Lerp(.2f,1f,MathF.Pow(Math.Clamp(MathF.Sin(f*MathF.PI),0,1),.5f));
    private void DrawNeuron(List<ColorVertex> v,List<ushort> ind,CBNeuron n,float cx,float cy,int W,int H,byte[] pal)
    { for(int i=1;i<n.P.Length;i++){float f=(i-.5f)/(n.P.Length-1);float r=NeuronRad(f);AddRibbonGradient(v,ind,n.P[i-1].Pos,n.P[i].Pos,1.5f*r,3.5f*r,NeuronColor((i-1f)/(n.P.Length-1)),NeuronColor(i/(float)(n.P.Length-1)),cx,cy,W,H);}foreach(var m in n.Mycelia)DrawMycelium(v,ind,m,cx,cy,W,H);for(int i=0;i<n.BumpX.Length;i++){float fp=n.BumpY[i]*(n.P.Length-1);int a=Math.Clamp((int)MathF.Floor(fp),0,n.P.Length-2);float t=fp-a;Vector2 p=Vector2.Lerp(n.P[a].Pos,n.P[a+1].Pos,t);Vector2 d=CBNorm(n.P[a+1].Pos-n.P[a].Pos,Vector2.UnitX);p+=CBPerp(d)*n.BumpX[i]*4*NeuronRad(n.BumpY[i]);float s=Lerp(.8f,2.2f,Math.Abs(n.BumpX[i]));AddEllipse(v,ind,p,s,s,0,NeuronColor(n.BumpY[i]),cx,cy,W,H,10);if(n.Ping[i]>0)AddEllipse(v,ind,p,s*1.7f,s*1.7f,0,new Vector4(.1f,.45f,1,n.Ping[i]*.7f),cx,cy,W,H,10);}}
    private void DrawMycelium(List<ColorVertex> v,List<ushort> ind,CBMycelium m,float cx,float cy,int W,int H,float timeStacker=.5f)
    {
        // Mycelium.DrawSprites is NOT a simple ribbon. It uses TriangleMesh.MakeLongMesh(points,false,true)
        // and four vertices for every point, including the intentionally-degenerate first section.
        if(m?.P==null||m.P.Length==0)return;
        float ts=Math.Clamp(timeStacker,0f,1f);Vector4 teal=Hsl(.4888889f,.5f,.2f),blue=new(0,0,1,1);
        int count=m.P.Length,totalVerts=count*4;ushort baseVertex=(ushort)v.Count;Vector2 a=Vector2.Lerp(m.P[0].Last,m.P[0].Pos,ts);
        for(int i=0;i<count;i++)
        {
            Vector2 b=Vector2.Lerp(m.P[i].Last,m.P[i].Pos,ts),norm=CBNorm(a-b,Vector2.Zero),per=CBPerp(norm);float ext=Vector2.Distance(a,b)/5f;
            Vector2[] q={a-norm*ext-per*.5f,a-norm*ext+per*.5f,b+norm*ext-per*.5f,b+norm*ext+per*.5f};
            for(int k=0;k<4;k++)
            {
                int vi=i*4+k;float f=vi/(float)Math.Max(1,totalVerts-1);Vector4 col=Lerp(m.Color,teal,f);if(vi>=totalVerts-2)col=blue;
                v.Add(new ColorVertex(ToClip(q[k],cx,cy,W,H),col));
            }
            a=b;
        }
        // TriangleMesh.MakeLongMesh(count,false,true) exact index topology.
        for(int seg=0;seg<count-1;seg++){int n=seg*4;for(int k=0;k<4;k++){ind.Add((ushort)(baseVertex+n+k));ind.Add((ushort)(baseVertex+n+k+1));ind.Add((ushort)(baseVertex+n+k+2));}}
        int tail=(count-1)*4;ind.Add((ushort)(baseVertex+tail));ind.Add((ushort)(baseVertex+tail+1));ind.Add((ushort)(baseVertex+tail+2));ind.Add((ushort)(baseVertex+tail+1));ind.Add((ushort)(baseVertex+tail+2));ind.Add((ushort)(baseVertex+tail+3));
    }

    private List<CBMycelium> CBAllSystemMycelia()
    {
        var all=new List<CBMycelium>();
        foreach(var n in cbNeurons.Values)all.AddRange(n.Mycelia);
        foreach(var st in cbStems.Values)foreach(var seg in st.Segs){all.AddRange(seg.Mycelia);if(seg.Neuron!=null)all.AddRange(seg.Neuron.Mycelia);}
        if(cbWallMyceliaShared!=null)all.AddRange(cbWallMyceliaShared.Mycelia);
        foreach(var c in cbCircuits.Values)foreach(var co in c.Connectors)all.AddRange(co.Arms);
        return all;
    }
    private void StepCoralMyceliumNetwork(List<ColorVertex> v,List<ushort> ind,float cx,float cy,int W,int H,int steps)
    {
        var all=CBAllSystemMycelia();
        for(int z=0;z<steps;z++)foreach(var m in all)
        {
            if(m.P.Length==0)continue;
            if(m.Connection!=null)
            {
                var other=m.Connection;
                if(other.Connection!=m||Vector2.Distance(m.Root,other.Root)>=m.Length+other.Length||Next01(ref m.Rng)<.005f)
                {
                    if(other.Connection==m){other.Connection=null;other.Rest=20+(int)(Next01(ref other.Rng)*180f);}
                    m.Connection=null;m.Rest=20+(int)(Next01(ref m.Rng)*180f);continue;
                }
                var a=m.P[^1];var b=other.P[^1];float dist=Vector2.Distance(a.Pos,b.Pos);
                if(dist<10f)
                {
                    Vector2 move=CBNorm(b.Pos-a.Pos,Vector2.Zero)*((dist-1f)*.5f);a.Pos+=move;a.Vel+=move;b.Pos-=move;b.Vel-=move;
                    if(Next01(ref m.Rng)<.05f)
                    {
                        uint sr=m.Rng^other.Rng^0x53504152u;cbNeuronSparks.Add(new CBSpark{Pos=(a.Pos+b.Pos)*.5f,LifeTime=Lerp(1f,4f,Next01(ref sr)),Rng=sr|1});
                    }
                }
                else a.Vel=Vector2.Lerp(a.Vel,CBClampMagnitude(b.Pos-a.Pos,5f),.5f);
            }
            else if(m.Rest<1&&all.Count>0)
            {
                int pick=Math.Min(all.Count-1,(int)(Next01(ref m.Rng)*all.Count));var other=all[pick];
                if(!ReferenceEquals(other,m)&&!ReferenceEquals(other.OwnerKey,m.OwnerKey)&&other.Connection==null&&Vector2.Distance(m.Root,other.Root)<(m.Length+other.Length)*.75f){m.Connection=other;other.Connection=m;}
            }
        }
        for(int i=cbNeuronSparks.Count-1;i>=0;i--)
        {
            var sp=cbNeuronSparks[i];sp.LastLife=sp.Life;sp.Life-=1f/Math.Max(.001f,sp.LifeTime);if(sp.LastLife<0){cbNeuronSparks.RemoveAt(i);continue;}
            float f=Math.Clamp((sp.LastLife+sp.Life)*.5f,0,1),pix=MathF.Pow(f,3f)*Next01(ref sp.Rng),scale=4f*Next01(ref sp.Rng)*f;
            AddEllipse(v,ind,sp.Pos,Math.Max(.5f,scale*.5f),Math.Max(.5f,scale*.5f),MathF.PI*.25f,new Vector4(pix,pix,1,1),cx,cy,W,H,8);
            float glow=(15f*Next01(ref sp.Rng)+15f*MathF.Pow(Next01(ref sp.Rng),3f))*f/10f;AddEllipse(v,ind,sp.Pos,glow*10f,glow*10f,0,new Vector4(0,0,1,Next01(ref sp.Rng)*f*.35f),cx,cy,W,H,12);
        }
    }

    private CBStem InitStem(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,int sig,bool neurons)
    {
        var s=new CBStem{Sig=sig,Rng=unchecked((uint)((int)o.Pos.X+(int)o.Pos.Y))|1,Root=o.Pos,RootDir=Vector2.UnitY,Size=Math.Clamp(CBRad(o)/600f,0,1),WithNeurons=neurons};
        int rootX=(int)MathF.Floor(o.Pos.X/20f),rootY=(int)MathF.Floor(o.Pos.Y/20f);Vector2[] dirs={new(-1,0),new(0,-1),new(1,0),new(0,1)};
        // CoralStem keeps stem.rootPos at the authored position; only the local ctor rootPos is nudged while determining the root direction.
        Vector2 localRoot=o.Pos;
        for(int i=0;i<4;i++)if(TileAnySolid(doc,rootX+(int)dirs[i].X,rootY+(int)dirs[i].Y)){s.RootDir=-dirs[i];Vector2 mid=new(rootX*20+10,rootY*20+10);if(dirs[i].X!=0)localRoot.X=mid.X-s.RootDir.X*9f;else localRoot.Y=mid.Y-s.RootDir.Y*9f;}
        int cx=rootX,cy=rootY;var path=new List<(int x,int y)>();int iterations=(int)MathF.Ceiling(Lerp(2,60,s.Size));
        for(int k=0;k<iterations;k++)
        {
            float best=float.MinValue;Vector2 chosen=s.RootDir;
            for(int di=0;di<4;di++)
            {
                int nx=cx+(int)dirs[di].X,ny=cy+(int)dirs[di].Y;if(TileAnySolid(doc,nx,ny))continue;
                float num2=0;for(int dj=0;dj<4;dj++){int pr=Math.Min(CBTerrainProximity(doc,nx+(int)dirs[dj].X,ny+(int)dirs[dj].Y),5);num2+=pr*pr*pr;}
                float score=num2+Next01(ref s.Rng)*10f*CBInv(10,30,k);
                for(int j=path.Count-1;j>=0&&j>path.Count-10;j--){float dx=path[j].x-nx,dy=path[j].y-ny;score+=MathF.Sqrt(dx*dx+dy*dy)*.3f;}
                if(score>best){best=score;chosen=dirs[di];}
            }
            if(best==float.MinValue)break;path.Add((cx,cy));cx+=(int)chosen.X;cy+=(int)chosen.Y;
        }
        if(path.Count==0)return s;
        float total=path.Count*20f,num4=0;
        while(num4<total)
        {
            float t=1f-(1f-CBInv(0,total,num4))*Lerp(s.Size,1f,.05f);float num5=num4+Lerp(6,12,t);Vector2 a=CBStemPathPos(path,num5);num4=num5+Lerp(6,68,t);Vector2 b=CBStemPathPos(path,num4);if(num4>total)t=1f;float sz=1f-t;
            var initDir=CBNorm(b-a,s.RootDir);var seg=new CBStemSeg{A=new CBPoint(a),B=new CBPoint(b),Direction=initDir,LastDirection=initDir,Size=sz,Rad=Lerp(4,9,sz),Mass=Lerp(.015f,2.8f,sz),ConRad=Lerp(6,12,sz),Rest=Lerp(6,68,sz),First=s.Segs.Count==0,Dots=(int)Lerp(1,5,sz)};seg.MeshSegs=(int)CBMap(seg.Rest,6,68,5,16);seg.A.Vel=CBRnv(ref s.Rng);
            if(neurons&&sz>0&&Next01(ref s.Rng)>sz&&Next01(ref s.Rng)<.33f){float nl=Lerp(50,200,Next01(ref s.Rng));seg.Neuron=InitNeuron(doc,null,seg.B.Pos,nl,s.Rng);for(int q=0;q<seg.Neuron.P.Length;q++){seg.Neuron.P[q].Pos=seg.B.Pos;seg.Neuron.P[q].Last=seg.B.Pos;}}
            int mc=sz!=0?(Next01(ref s.Rng)>=.5f?0:2):20;for(int mi=0;mi<mc;mi++){float ml=Math.Max(Lerp(30,40,Next01(ref s.Rng)),seg.Rest);var m=InitMycelium(seg.B.Pos,Vector2.Zero,ml,ref s.Rng);m.OwnerIndex=mi;m.OwnerKey=seg;m.Color=new Vector4(0,0,.1f,1);seg.Mycelia.Add(m);}
            s.Segs.Add(seg);
        }
        return s;
    }
    private static Vector2 CBStemPathPos(List<(int x,int y)> path,float dist)
    {int i=Math.Min(path.Count-1,(int)MathF.Floor(dist/20f)),j=Math.Min(path.Count-1,i+1);float t=CBInv(i*20f,(i+1)*20f,dist);return Vector2.Lerp(new Vector2(path[i].x*20+10,path[i].y*20+10),new Vector2(path[j].x*20+10,path[j].y*20+10),t);}
    private static void CBBodyConnect(CBPoint a,float ma,CBPoint b,float mb,float rest,float weight=.5f)
    {float d=Vector2.Distance(a.Pos,b.Pos);if(d<1e-6f)return;Vector2 dir=(b.Pos-a.Pos)/d;Vector2 va=dir*((rest-d)*weight),vb=dir*((rest-d)*(1f-weight));a.Pos-=va;a.Vel-=va;b.Pos+=vb;b.Vel+=vb;}
    private void CBStemChunkPhysics(LevelDocument doc,CBPoint p,float rad,bool terrain,float roomGravity)
    {
        // StemSegment owns real PhysicalObject BodyChunks (rad 4..9, bounce=.5, surfaceFriction=.5).
        // Resolve full solid tiles with swept axis tests instead of four point samples: the old
        // approximation let a circular chunk tunnel into block corners and then be snapped from
        // the wrong tile on the next tick.
        p.Vel.Y-=.9f*roomGravity;
        float sub=0;
        if(doc.HasWater&&doc.WaterLevel>=0){float water=doc.WaterLevel*20f+10f;sub=CBInv(p.Pos.Y-rad,p.Pos.Y+rad,water);}
        if(sub>0){p.Vel.Y+=.95f*.9f*roomGravity*sub;p.Vel*=Lerp(.999f,.96f,sub);}else p.Vel*=.999f;
        p.Last=p.Pos;p.Pos+=p.Vel;if(!terrain)return;
        const float tile=20f,bounce=.5f,tangent=.5f,eps=.01f;
        bool Solid(int x,int y)=>TileAnySolid(doc,x,y);
        Vector2 last=p.Last;

        // Vertical sweep at the destination X span. This catches both cardinal and corner contact.
        if(p.Pos.Y<last.Y)
        {
            float oldEdge=last.Y-rad,newEdge=p.Pos.Y-rad;int x0=(int)MathF.Floor((p.Pos.X-rad+eps)/tile),x1=(int)MathF.Floor((p.Pos.X+rad-eps)/tile);
            int y0=(int)MathF.Floor(oldEdge/tile),y1=(int)MathF.Floor(newEdge/tile);float best=float.NegativeInfinity;
            for(int y=y0;y>=y1;y--)for(int x=x0;x<=x1;x++)if(Solid(x,y)){float top=(y+1)*tile;if(top<=oldEdge+eps&&top>=newEdge-eps)best=Math.Max(best,top);}
            if(float.IsFinite(best)){p.Pos.Y=best+rad+eps;if(p.Vel.Y<0)p.Vel.Y=MathF.Abs(p.Vel.Y)*bounce;p.Vel.X*=tangent;}
        }
        else if(p.Pos.Y>last.Y)
        {
            float oldEdge=last.Y+rad,newEdge=p.Pos.Y+rad;int x0=(int)MathF.Floor((p.Pos.X-rad+eps)/tile),x1=(int)MathF.Floor((p.Pos.X+rad-eps)/tile);
            int y0=(int)MathF.Floor(oldEdge/tile),y1=(int)MathF.Floor(newEdge/tile);float best=float.PositiveInfinity;
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)if(Solid(x,y)){float bottom=y*tile;if(bottom>=oldEdge-eps&&bottom<=newEdge+eps)best=Math.Min(best,bottom);}
            if(float.IsFinite(best)){p.Pos.Y=best-rad-eps;if(p.Vel.Y>0)p.Vel.Y=-MathF.Abs(p.Vel.Y)*bounce;p.Vel.X*=tangent;}
        }

        // Horizontal sweep after vertical resolution, matching BodyChunk's separate axis passes.
        if(p.Pos.X<last.X)
        {
            float oldEdge=last.X-rad,newEdge=p.Pos.X-rad;int y0=(int)MathF.Floor((p.Pos.Y-rad+eps)/tile),y1=(int)MathF.Floor((p.Pos.Y+rad-eps)/tile);
            int x0=(int)MathF.Floor(oldEdge/tile),x1=(int)MathF.Floor(newEdge/tile);float best=float.NegativeInfinity;
            for(int x=x0;x>=x1;x--)for(int y=y0;y<=y1;y++)if(Solid(x,y)){float right=(x+1)*tile;if(right<=oldEdge+eps&&right>=newEdge-eps)best=Math.Max(best,right);}
            if(float.IsFinite(best)){p.Pos.X=best+rad+eps;if(p.Vel.X<0)p.Vel.X=MathF.Abs(p.Vel.X)*bounce;p.Vel.Y*=tangent;}
        }
        else if(p.Pos.X>last.X)
        {
            float oldEdge=last.X+rad,newEdge=p.Pos.X+rad;int y0=(int)MathF.Floor((p.Pos.Y-rad+eps)/tile),y1=(int)MathF.Floor((p.Pos.Y+rad-eps)/tile);
            int x0=(int)MathF.Floor(oldEdge/tile),x1=(int)MathF.Floor(newEdge/tile);float best=float.PositiveInfinity;
            for(int x=x0;x<=x1;x++)for(int y=y0;y<=y1;y++)if(Solid(x,y)){float left=x*tile;if(left>=oldEdge-eps&&left<=newEdge+eps)best=Math.Min(best,left);}
            if(float.IsFinite(best)){p.Pos.X=best-rad-eps;if(p.Vel.X>0)p.Vel.X=-MathF.Abs(p.Vel.X)*bounce;p.Vel.Y*=tangent;}
        }

        // If constraints pushed the chunk into a solid after the sweep, project it out by the
        // shallowest circle-vs-AABB penetration. Two passes handle block corners deterministically.
        for(int pass=0;pass<2;pass++)
        {
            int tx0=(int)MathF.Floor((p.Pos.X-rad)/tile),tx1=(int)MathF.Floor((p.Pos.X+rad)/tile),ty0=(int)MathF.Floor((p.Pos.Y-rad)/tile),ty1=(int)MathF.Floor((p.Pos.Y+rad)/tile);
            float bestPen=0;Vector2 bestN=Vector2.Zero;
            for(int y=ty0;y<=ty1;y++)for(int x=tx0;x<=tx1;x++)if(Solid(x,y))
            {
                float l=x*tile,r=(x+1)*tile,b=y*tile,t=(y+1)*tile;float qx=Math.Clamp(p.Pos.X,l,r),qy=Math.Clamp(p.Pos.Y,b,t);Vector2 d=p.Pos-new Vector2(qx,qy);float ds=d.LengthSquared();
                if(ds>1e-8f&&ds<rad*rad){float dist=MathF.Sqrt(ds),pen=rad-dist;if(pen>bestPen){bestPen=pen;bestN=d/dist;}}
                else if(ds<=1e-8f)
                {
                    float dl=MathF.Abs(p.Pos.X-l),dr=MathF.Abs(r-p.Pos.X),db=MathF.Abs(p.Pos.Y-b),dt=MathF.Abs(t-p.Pos.Y);float m=Math.Min(Math.Min(dl,dr),Math.Min(db,dt));Vector2 n=m==dl?new(-1,0):m==dr?new(1,0):m==db?new(0,-1):new(0,1);float pen=rad+m;if(pen>bestPen){bestPen=pen;bestN=n;}
                }
            }
            if(bestPen<=0)break;p.Pos+=bestN*(bestPen+eps);float vn=Vector2.Dot(p.Vel,bestN);if(vn<0)p.Vel-=bestN*vn*(1f+bounce);Vector2 tang=p.Vel-bestN*Vector2.Dot(p.Vel,bestN);p.Vel=bestN*Vector2.Dot(p.Vel,bestN)+tang*tangent;
        }
    }
    private void StepStem(LevelDocument doc,CBStem s,float roomGravity,double now)
    {
        int steps=CBFixedSteps(ref s.Last,ref s.Carry,now);for(int z=0;z<steps;z++)StepStemTick(doc,s,roomGravity);
    }
    private void StepStemTick(LevelDocument doc,CBStem s,float roomGravity)
    {
        for(int i=0;i<s.Segs.Count;i++)
        {
            var seg=s.Segs[i];CBStemChunkPhysics(doc,seg.A,seg.Rad,!seg.First,roomGravity);CBStemChunkPhysics(doc,seg.B,seg.Rad,true,roomGravity);CBBodyConnect(seg.A,seg.Mass,seg.B,seg.Mass,seg.Rest,.5f);
            // StemSegment-owned mycelia fan from -30..+30 degrees around the A->B direction.
            for(int m=0;m<seg.Mycelia.Count;m++){float angle=-30f+(seg.Mycelia.Count<=1?0:m/(float)(seg.Mycelia.Count-1)*60f);float baseAng=MathF.Atan2(seg.B.Pos.Y-seg.A.Pos.Y,seg.B.Pos.X-seg.A.Pos.X)+angle*MathF.PI/180f;Vector2 dir=new(MathF.Cos(baseAng),MathF.Sin(baseAng));var my=seg.Mycelia[m];my.Root=seg.B.Pos;if(my.P.Length>1){my.P[1].Pos=Vector2.Lerp(my.P[1].Pos,seg.B.Pos+dir*my.ConRad,.01f);my.P[1].Vel+=dir*5f;}StepMycelium(doc,my);}
            if(seg.Neuron!=null)
            {
                seg.Neuron.B=seg.B.Pos;Vector2 dir=CBNorm(seg.Neuron.P[0].Pos-seg.B.Pos,Vector2.Zero);float dist=Vector2.Distance(seg.B.Pos,seg.Neuron.P[0].Pos),ratio=seg.Mass/(.5f+seg.Mass);Vector2 a=dir*((dist-1f)*(1f-ratio)),b=dir*((dist-1f)*ratio);seg.A.Vel+=a;seg.A.Pos+=a;seg.Neuron.P[0].Vel-=b;seg.Neuron.P[0].Pos-=b;
                if(i>0&&seg.Neuron.P.Length>1){float w=.8f;Vector2 push=CBNorm(seg.Neuron.P[1].Pos-s.Segs[i-1].A.Pos,Vector2.Zero)*CBInv(1,-1,Vector2.Dot(CBNorm(seg.B.Pos-seg.A.Pos,Vector2.UnitX),CBNorm(seg.Neuron.P[1].Pos-seg.B.Pos,Vector2.UnitX)));s.Segs[i-1].A.Vel-=push*((1-w)*1.8f);seg.Neuron.P[1].Vel+=push*(w*1.8f);}StepNeuronTick(doc,seg.Neuron);
            }
            if(i>0)
            {
                var prev=s.Segs[i-1];Vector2 dir=CBNorm(prev.B.Pos-seg.A.Pos,Vector2.Zero);float dist=Vector2.Distance(seg.A.Pos,prev.B.Pos),weight=prev.Mass/(prev.Mass+seg.Mass);Vector2 mvA=dir*((dist-seg.ConRad)*weight),mvB=dir*((dist-seg.ConRad)*(1-weight));seg.A.Pos+=mvA;seg.A.Vel+=mvA;prev.B.Pos-=mvB;prev.B.Vel-=mvB;
                if(i>1){var pp=s.Segs[i-2];Vector2 bend=CBNorm(seg.B.Pos-pp.A.Pos,Vector2.Zero);float mass=pp.Mass/(pp.Mass+seg.Mass);float fac=.5f+.5f*CBInv(0,-1,Vector2.Dot(CBNorm(prev.A.Pos-seg.B.Pos,Vector2.UnitX),CBNorm(prev.B.Pos-seg.A.Pos,Vector2.UnitX)));seg.B.Vel+=bend*(1.6f*fac*mass);pp.A.Vel-=bend*(1.6f*fac*(1-mass));}
            }
            if(seg.First){seg.A.Pos=s.Root-s.RootDir*seg.Rad;seg.A.Vel=Vector2.Zero;seg.B.Vel+=s.RootDir*2f;}
            else{seg.A.Vel+=CBStemTerrainAway(doc,seg.A.Pos)*.1f+cbCoralWind*.005f;seg.B.Vel+=CBStemTerrainAway(doc,seg.B.Pos)*.1f+cbCoralWind*.005f;}
            // StemSegment.Update stores this after physics; DrawSprites Slerps lastDirection -> direction.
            seg.LastDirection=seg.Direction;seg.Direction=CBNorm(seg.B.Pos-seg.A.Pos,seg.Direction);
        }
    }
    private static void AddStemLongMeshExact(List<ColorVertex> v,List<ushort> ind,Vector2[] verts,int segments,Vector4 col,float cx,float cy,int W,int H)
    {
        if(verts==null||segments<2||verts.Length<segments*4)return;ushort baseV=(ushort)v.Count;
        for(int i=0;i<segments*4;i++)v.Add(new ColorVertex(ToClip(verts[i],cx,cy,W,H),col));
        // TriangleMesh.MakeLongMesh(segments,false,false): four sliding triangles per span + two tail triangles.
        for(int seg=0;seg<segments-1;seg++){int n=seg*4;for(int k=0;k<4;k++){ind.Add((ushort)(baseV+n+k));ind.Add((ushort)(baseV+n+k+1));ind.Add((ushort)(baseV+n+k+2));}}
        int last=(segments-1)*4;ind.Add((ushort)(baseV+last));ind.Add((ushort)(baseV+last+1));ind.Add((ushort)(baseV+last+2));ind.Add((ushort)(baseV+last+1));ind.Add((ushort)(baseV+last+2));ind.Add((ushort)(baseV+last+3));
    }
    private void DrawStem(List<ColorVertex> v,List<ushort> ind,CBStem s,float cx,float cy,int W,int H,byte[] pal)
    {
        float ts=(float)Math.Clamp(s.Carry,0,1);
        float darkness=Math.Clamp(1f-PalettePixel(pal,30,7).X,0f,1f);
        for(int si=0;si<s.Segs.Count;si++)
        {
            var seg=s.Segs[si];float sz=seg.Size;
            Vector4 baseC=Lerp(Hsl(.025f,Lerp(.4f,.1f,MathF.Pow(sz,.5f)),Lerp(.05f,.7f-.5f*darkness,MathF.Pow(sz,.45f))),new Vector4(0,0,.1f,1),MathF.Pow(CBInv(.45f,-.05f,sz),.9f)*.5f);
            Vector4 hi=Lerp(Hsl(.025f,Lerp(.5f,.1f,MathF.Pow(sz,.5f)),Lerp(.15f,.85f-.65f*darkness,MathF.Pow(sz,.45f))),new Vector4(0,0,.15f,1),MathF.Pow(CBInv(.45f,-.05f,sz),.9f)*.4f);
            Vector2 A=Vector2.Lerp(seg.A.Last,seg.A.Pos,ts),B=Vector2.Lerp(seg.B.Last,seg.B.Pos,ts),cA=A,cB=B,start,end;
            Vector2 dirA,dirB;
            if(si>0){var p=s.Segs[si-1];Vector2 pB=Vector2.Lerp(p.B.Last,p.B.Pos,ts);dirA=CBNorm(A-pB,Vector2.UnitX);start=Vector2.Lerp(A,pB,.35f);cA=start+dirA*(seg.Rest*.45f);}else{dirA=CBNorm(Vector2.Lerp(seg.LastDirection,seg.Direction,ts),s.RootDir);start=A-dirA*(seg.Rest*.15f);}
            if(si+1<s.Segs.Count){var n=s.Segs[si+1];Vector2 nA=Vector2.Lerp(n.A.Last,n.A.Pos,ts);dirB=CBNorm(nA-B,Vector2.UnitX);end=Vector2.Lerp(B,nA,.35f);cB=end-dirB*(seg.Rest*.45f);}else{dirB=CBNorm(Vector2.Lerp(seg.LastDirection,seg.Direction,ts),s.RootDir);end=B+dirB*(seg.Rest*.15f);}
            int mesh=Math.Max(5,seg.MeshSegs);Vector2[] main=new Vector2[mesh*4],highlight=new Vector2[mesh*4];Vector2 a=start,v1=dirA;float num1=.5f;Vector2 middle=Bezier(start,cA,end,cB,.5f);
            for(int j=1;j<=mesh;j++)
            {
                // Literal StemSegment.DrawSprites math. The final j==mesh sample intentionally has f>1;
                // TriangleMesh.MakeLongMesh owns four vertices per segment and the vanilla code extrapolates that tail.
                float f=j/(float)(mesh-1);float num2=.6f+.5f*(1f-MathF.Sin(f*MathF.PI))+.3f*Math.Max(MathF.Sin(CBInv(0,.3f,f)*MathF.PI),MathF.Sin(CBInv(.7f,1f,f)*MathF.PI));if(f==1f)num2=.5f;
                Vector2 q=Bezier(start,cA,end,cB,f),v2=f>=1f?dirB:CBNorm(Bezier(start,cA,end,cB,(j+1f)/(mesh-1))-q,dirB);Vector2 p1=CBPerp(v1)*(seg.Rad*((num2+num1)*.5f)),p2=CBPerp(v2)*(seg.Rad*num2);int n=(j-1)*4;
                main[n]=(a+q)*.5f+p1;main[n+1]=(a+q)*.5f-p1;main[n+2]=q+p2;main[n+3]=q-p2;
                // Exact odd indexing from the second MakeLongMesh in StemSegment.DrawSprites.
                for(int idx=1;idx<5;idx++){int vi=j*4-idx;highlight[vi]=idx<2?Vector2.Lerp(main[vi],Vector2.Lerp(q,middle,.5f),.5f)+new Vector2(-num2*.25f,num2*.25f)*seg.Rad:Vector2.Lerp(main[vi],Vector2.Lerp(a,middle,.5f),.5f)+new Vector2(-num1*.25f,num1*.25f)*seg.Rad;}
                a=q;v1=v2;num1=num2;
            }
            AddStemLongMeshExact(v,ind,main,mesh,baseC,cx,cy,W,H);AddStemLongMeshExact(v,ind,highlight,mesh,hi,cx,cy,W,H);
            foreach(var m in seg.Mycelia)DrawMycelium(v,ind,m,cx,cy,W,H,(float)s.Carry);if(seg.Neuron!=null)DrawNeuron(v,ind,seg.Neuron,cx,cy,W,H,pal);
        }
    }
    private void DrawStemFutileSprites(CommandList cl,CBStem s,float cx,float cy,int W,int H,double now,byte[] pal)
    {
        // StemSegment.BaseColor/HighlightColor use room.Darkness(firstChunk.pos). In the standalone
        // preview the equivalent room palette darkness is 1 - palette(30,7).r. Keeping this at zero
        // made stems much brighter/flatter than the game even when the geometry was correct.
        float darkness=Math.Clamp(1f-PalettePixel(pal,30,7).X,0f,1f);
        for(int si=0;si<s.Segs.Count;si++)
        {
            var seg=s.Segs[si];float sz=seg.Size;Vector4 baseC=Lerp(Hsl(.025f,Lerp(.4f,.1f,MathF.Pow(sz,.5f)),Lerp(.05f,.7f-.5f*darkness,MathF.Pow(sz,.45f))),new Vector4(0,0,.1f,1),MathF.Pow(CBInv(.45f,-.05f,sz),.9f)*.5f);Vector4 hi=Lerp(Hsl(.025f,Lerp(.5f,.1f,MathF.Pow(sz,.5f)),Lerp(.15f,.85f-.65f*darkness,MathF.Pow(sz,.45f))),new Vector4(0,0,.15f,1),MathF.Pow(CBInv(.45f,-.05f,sz),.9f)*.4f);
            Vector2 A=seg.A.Pos,B=seg.B.Pos,cA=A,cB=B,start,end;
            if(si>0){var p=s.Segs[si-1];Vector2 d=CBNorm(A-p.B.Pos,Vector2.UnitX);start=Vector2.Lerp(A,p.B.Pos,.35f);cA=start+d*(seg.Rest*.45f);}else{Vector2 d=CBNorm(B-A,s.RootDir);start=A-d*(seg.Rest*.15f);}
            if(si+1<s.Segs.Count){var n=s.Segs[si+1];Vector2 d=CBNorm(n.A.Pos-B,Vector2.UnitX);end=Vector2.Lerp(B,n.A.Pos,.35f);cB=end-d*(seg.Rest*.45f);Vector2 link=Vector2.Lerp(end,n.A.Pos,.5f);DrawFutileSprite(cl,"Circle20",link,seg.Rad/20f,Vector2.Distance(end,n.A.Pos)/20f,RwVecToDeg(n.A.Pos-end),Hsl(.025f,1,.1f),.5f,.5f,cx,cy,W,H);}else{Vector2 d=CBNorm(B-A,s.RootDir);end=B+d*(seg.Rest*.15f);}
            for(int d=0;d<seg.Dots;d++)
            {
                float f=seg.Dots==1?.5f:Lerp(d/(float)Math.Max(1,seg.Dots-1),.5f,CBMap(seg.Dots,1,5,.6f,.35f));Vector2 q=Bezier(start,cA,end,cB,f);float off=Lerp(1,1.5f,sz),sc=Lerp(1.2f,7f,sz)/20f;
                DrawFutileSprite(cl,"Circle20",q+new Vector2(-off,off),sc,sc,0,baseC,.5f,.5f,cx,cy,W,H);DrawFutileSprite(cl,"Circle20",q+new Vector2(off,-off),sc,sc,0,hi,.5f,.5f,cx,cy,W,H);
                uint rr=unchecked((uint)HashCode.Combine(s.Sig,si,d,(int)Math.Floor(now*40)))|1;Vector4 third=Next01(ref rr)<.5f?Hsl(.6666667f,1,.1f+.4f*Next01(ref rr)):new Vector4(0,0,.1f,1);DrawFutileSprite(cl,"Circle20",q,sc*.9f,sc*.9f,0,third,.5f,.5f,cx,cy,W,H);
            }
        }
    }

    private void DrawWallMycelia(LevelDocument doc,IntegratedDevToolsState state,List<ColorVertex> v,List<ushort> ind,float cx,float cy,int W,int H,double now)
    {
        // Vanilla constructs exactly one WallMycelia from the full placed-object list and seeds from places[0].
        var wallObjects=IntegratedDevToolsRuntime.GetObjects("WallMycelia");var places=new List<IntegratedDevToolsState.ObjectInstance>();for(int i=0;i<wallObjects.Count;i++)if(PreviewObjectVisible(wallObjects[i]))places.Add(wallObjects[i]);if(places.Count==0){cbWallMyceliaShared=null;return;}
        int sig=23;foreach(var o in places)sig=HashCode.Combine(sig,CBSig(o));
        if(cbWallMyceliaShared==null||cbWallMyceliaShared.Sig!=sig)
        {
            var holder=new CBStem{Sig=sig,Rng=unchecked((uint)((int)places[0].Pos.X+(int)places[0].Pos.Y))|1};
            foreach(var o in places)
            {
                float rad=CBRad(o);int tx=(int)(o.Pos.X/20),ty=(int)(o.Pos.Y/20),tr=(int)(rad/20);
                for(int y=ty-tr;y<=ty+tr;y++)for(int x=tx-tr;x<=tx+tr;x++)
                {
                    if(x<=0||y<=0||TileAnySolid(doc,x,y))continue;Vector2 mid=new(x*20+10,y*20+10),dir=Vector2.Zero;
                    Vector2[] ds={new(1,0),new(1,1),new(0,1),new(-1,1),new(-1,0),new(-1,-1),new(0,-1),new(1,-1)};
                    foreach(var d in ds)if(!TileAnySolid(doc,x+(int)d.X,y+(int)d.Y)&&TileAnySolid(doc,x-(int)d.X,y-(int)d.Y))dir+=CBNorm(d,Vector2.Zero);
                    if(dir.LengthSquared()<.01f)continue;
                    int num=(int)CBMap(Vector2.Distance(mid,o.Pos),rad/3,rad,Lerp(1,4,Next01(ref holder.Rng)),Next01(ref holder.Rng));
                    for(int k=0;k<num;k++)
                    {
                        Vector2 p=mid+new Vector2(Lerp(-9,9,Next01(ref holder.Rng)),Lerp(-9,9,Next01(ref holder.Rng)));dir=CBNorm(dir+CBNorm(p-o.Pos,Vector2.Zero),dir);
                        // ExactTerrainRayTracePos(p,p-dir*20): first terrain hit along this 20px ray.
                        Vector2? root=null;for(int z=0;z<=20;z++){Vector2 q=p-dir*z;if(TileAnySolid(doc,(int)MathF.Floor(q.X/20),(int)MathF.Floor(q.Y/20))){root=q+dir;break;}}
                        if(!root.HasValue)continue;float radMap=Lerp(20f,180f,MathF.Pow(CBInv(50f,500f,rad),.5f));
                        float len=CBMap(Vector2.Distance(root.Value,o.Pos),0,rad,20+radMap*MathF.Pow(Next01(ref holder.Rng),.25f),20);
                        var my=InitMycelium(root.Value,dir,len,ref holder.Rng);my.OwnerKey=holder;my.Color=Vector4.Zero;holder.Mycelia.Add(my);
                    }
                }
            }
            cbWallMyceliaShared=holder;
        }
        int wmSteps=CBFixedSteps(ref cbWallMyceliaShared.Last,ref cbWallMyceliaShared.Carry,now);
        for(int z=0;z<wmSteps;z++)foreach(var m in cbWallMyceliaShared.Mycelia)
        {
            StepMycelium(doc,m);
            m.RandomMove=CBClampMagnitude(m.RandomMove+CBRnv(ref m.Rng)*.1f,1f);
            int lim=Math.Min(5,m.P.Length);
            for(int i=1;i<lim;i++){float f=i/(float)(lim-1);m.P[i].Vel+=(m.Dir+m.RandomMove)*(MathF.Sin(f*MathF.PI)*.75f);}
        }
        foreach(var m in cbWallMyceliaShared.Mycelia)DrawMycelium(v,ind,m,cx,cy,W,H,(float)cbWallMyceliaShared.Carry);
    }

    private void DrawCoralCircuits(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,List<ColorVertex> v,List<ushort> ind,float cx,float cy,int W,int H,byte[] pal,double now,RuntimeAtmosphereLayer at)
    {
        var circuitObjects=IntegratedDevToolsRuntime.GetObjects("CoralCircuit");var po=new List<IntegratedDevToolsState.ObjectInstance>();for(int i=0;i<circuitObjects.Count;i++)if(PreviewObjectVisible(circuitObjects[i]))po.Add(circuitObjects[i]);if(po.Count==0)return;var groups=new List<List<IntegratedDevToolsState.ObjectInstance>>();var left=new HashSet<IntegratedDevToolsState.ObjectInstance>(po);while(left.Count>0){var g=new List<IntegratedDevToolsState.ObjectInstance>();var q=new Queue<IntegratedDevToolsState.ObjectInstance>();var first=left.First();left.Remove(first);q.Enqueue(first);while(q.Count>0){var a=q.Dequeue();g.Add(a);foreach(var b in left.ToArray())if(Vector2.Distance(a.Pos,b.Pos)<CBRad(a)+CBRad(b)){left.Remove(b);q.Enqueue(b);}}groups.Add(g);}int gi=0;foreach(var g in groups){int sig=17;foreach(var o in g)sig=HashCode.Combine(sig,CBSig(o));if(!cbCircuits.TryGetValue(gi,out var c)||c.Sig!=sig){c=InitCircuit(doc,g,sig);cbCircuits[gi]=c;}int csteps=CBFixedSteps(ref c.Last,ref c.Carry,now);for(int z=0;z<csteps;z++)for(int i=0;i<c.Bits.Count;i++){var b=c.Bits[i];b.Last=b.Pos;b.Pos+=b.Vel;b.Vel*=.999f;if(Vector2.Distance(b.Pos,b.Stuck)>1){b.Vel+=(b.Stuck-b.Pos)*.01f;b.InPlace=false;}else{b.Pos=b.Stuck;b.Vel=Vector2.Zero;b.InPlace=true;}}for(int i=0;i<c.Bits.Count;i++){var b=c.Bits[i];DrawCoralCircuitBitFx(cl,b,(float)(at?.ShaderRainTime??at?.RuntimeTime??0),cx,cy,W,H);}
            // CircuitConnector: 5..9 Mycelium arms and four RippleBasicBothSides circles.
            foreach(var co in c.Connectors){if(co.Bit<0||co.Bit>=c.Bits.Count)continue;var bit=c.Bits[co.Bit];Vector2 root=bit.Pos+co.Rel;for(int q=0;q<co.Arms.Count;q++){var m=co.Arms[q];m.Root=root;m.Dir=Vector2.Zero;if(m.P.Length>1)m.P[1].Vel+=new Vector2(MathF.Cos(q/(float)Math.Max(1,co.Arms.Count)*MathF.PI*2),MathF.Sin(q/(float)Math.Max(1,co.Arms.Count)*MathF.PI*2));StepMycelium(doc,m);DrawMycelium(v,ind,m,cx,cy,W,H);}Vector4 c0=Hsl(.9638889f,1,.1f),c1=Hsl(.9638889f,1,.25f);AddEllipse(v,ind,root,8,8,0,c0,cx,cy,W,H,12);AddEllipse(v,ind,root+new Vector2(-1,1),4,4,0,c1,cx,cy,W,H,12);AddEllipse(v,ind,root+new Vector2(-1,1),3,3,0,c0,cx,cy,W,H,12);AddEllipse(v,ind,root+new Vector2(-1,1),1.5f,1.5f,0,new Vector4(0,0,Next01(ref c.Rng),1),cx,cy,W,H,10);}
            // CircuitCrab: source body circles plus 4..7 CrabLegs anchored to the circuit graph.
            foreach(var cr in c.Crabs){if(cr.Bit<0||cr.Bit>=c.Bits.Count)continue;cr.LastProg=cr.Prog;if(cr.Prog>=1&&Next01(ref c.Rng)<.05f){int nb=cr.Bit;if(c.Bits[cr.Bit].Neighbors.Count>0&&Next01(ref c.Rng)<.5f)nb=c.Bits[cr.Bit].Neighbors[(int)(Next01(ref c.Rng)*c.Bits[cr.Bit].Neighbors.Count)%c.Bits[cr.Bit].Neighbors.Count];Vector2 nr=new((Next01(ref c.Rng)-.5f)*c.Bits[nb].Size.X,(Next01(ref c.Rng)-.5f)*c.Bits[nb].Size.Y);float d=Vector2.Distance(c.Bits[cr.Bit].Pos+cr.Rel,c.Bits[nb].Pos+nr);if(d<50){cr.NextBit=nb;cr.NextRel=nr;cr.Prog=0;cr.LastProg=0;cr.MoveSpeed=.5f/Math.Max(.001f,d);}}else if(cr.Prog<1){cr.Prog=Math.Min(1,cr.Prog+cr.MoveSpeed);if(cr.Prog>=1){cr.Bit=cr.NextBit;cr.Rel=cr.NextRel;}}Vector2 crabPos=Vector2.Lerp(c.Bits[cr.Bit].Pos+cr.Rel,c.Bits[cr.NextBit].Pos+cr.NextRel,cr.Prog);for(int q=0;q<cr.Legs.Count;q++){var leg=cr.Legs[q];StepCrabLeg(leg,crabPos);Vector2 radial=new(MathF.Cos(q/(float)Math.Max(1,cr.Legs.Count)*MathF.PI*2f),MathF.Sin(q/(float)Math.Max(1,cr.Legs.Count)*MathF.PI*2f));leg.P[0].Vel=radial;if(leg.P.Length>1)leg.P[1].Vel+=radial*.1f;if(Next01(ref c.Rng)<.025f){cr.LegGrab[q]=new Vector2((Next01(ref c.Rng)-.5f)*c.Bits[cr.NextBit].Size.X,(Next01(ref c.Rng)-.5f)*c.Bits[cr.NextBit].Size.Y);cr.LegBits[q]=cr.NextBit;}else if(Next01(ref c.Rng)<1f/60f)cr.LegBits[q]=-1;if(cr.LegBits[q]>=0&&cr.LegBits[q]<c.Bits.Count){Vector2 target=c.Bits[cr.LegBits[q]].Pos+cr.LegGrab[q];var tip=leg.P[^1];tip.Vel*=.8f;tip.Vel+=CBNorm(target-tip.Pos,Vector2.Zero);if(Vector2.Distance(tip.Pos,target)<5f){tip.Vel=Vector2.Zero;tip.Pos=target;}}DrawCrabLeg(v,ind,leg,cx,cy,W,H);}AddEllipse(v,ind,crabPos,2,2,0,Hsl(.025f,.5f,.85f),cx,cy,W,H,10);AddEllipse(v,ind,crabPos+new Vector2(-1,1),1.2f,1.2f,0,new Vector4(1,1,1,1),cx,cy,W,H,10);}
            gi++;}
    }
    private CBCrabLeg InitCrabLeg(Vector2 root,float length,ref uint rng)
    {int count=Math.Clamp((int)(length/10f),1,100);count=Math.Max(2,count);var l=new CBCrabLeg{P=new CBPoint[count],ConRad=length/count,Color=Hsl(.025f,.5f,.85f)};for(int i=0;i<count;i++){var p=root+CBRnv(ref rng);l.P[i]=new CBPoint(p);l.P[i].Vel=CBRnv(ref rng);}return l;}
    private static void StepCrabLeg(CBCrabLeg l,Vector2 root)
    {for(int i=0;i<l.P.Length;i++){var p=l.P[i];p.Last=p.Pos;p.Pos+=p.Vel;p.Vel*=.999f;}for(int i=0;i<l.P.Length;i++)if(i>0){CBConstrain(l.P[i],l.P[i-1],l.ConRad);if(i>1){Vector2 d=CBNorm(l.P[i].Pos-l.P[i-2].Pos,Vector2.Zero);l.P[i].Vel+=d*.2f;l.P[i-2].Vel-=d*.2f;}}l.P[0].Pos=root;l.P[0].Vel=Vector2.Zero;}
    private static void DrawCrabLeg(List<ColorVertex> v,List<ushort> ind,CBCrabLeg l,float cx,float cy,int W,int H)
    {for(int i=1;i<l.P.Length;i++)AddRibbon(v,ind,l.P[i-1].Pos,l.P[i].Pos,.5f,.5f,l.Color,cx,cy,W,H);}

    private CBCircuit InitCircuit(LevelDocument doc,List<IntegratedDevToolsState.ObjectInstance> places,int sig)
    {
        var c=new CBCircuit{Sig=sig,Rng=unchecked((uint)((int)places[0].Pos.X+(int)places[0].Pos.Y))|1};
        var tiles=new HashSet<(int x,int y)>();
        foreach(var o in places){float r=CBRad(o);int tx=(int)(o.Pos.X/20),ty=(int)(o.Pos.Y/20),tr=(int)(r/20)+1;for(int y=ty-tr;y<=ty+tr;y++)for(int x=tx-tr;x<=tx+tr;x++)if(!TileAnySolid(doc,x,y)&&CBTerrainProximity(doc,x,y)>2&&Vector2.Distance(new Vector2(x*20+10,y*20+10),o.Pos)<r)tiles.Add((x,y));}
        foreach(var t in tiles){Vector2 mid=new(t.x*20+10,t.y*20+10);float strength=0;foreach(var o in places)strength=Math.Max(strength,CBInv(CBRad(o),CBRad(o)-220,Vector2.Distance(mid,o.Pos)));int count=strength<.5?2:1;for(int j=0;j<count;j++){Vector2 stuck=mid+new Vector2(Lerp(-9,9,Next01(ref c.Rng)),Lerp(-9,9,Next01(ref c.Rng)));Vector2 size=strength<=.5?new(Lerp(5,25,Next01(ref c.Rng)),Lerp(5,25,Next01(ref c.Rng))):new(Lerp(15,35,Next01(ref c.Rng)),Lerp(15,35,Next01(ref c.Rng)));size=new(MathF.Floor(size.X),MathF.Floor(size.Y));c.Bits.Add(new CBCircuitBit{Tx=t.x,Ty=t.y,Pos=stuck,Last=stuck,Stuck=stuck,Size=size});}}
        for(int i=0;i<c.Bits.Count;i++)for(int j=i+1;j<c.Bits.Count;j++){var aa=c.Bits[i];var bb=c.Bits[j];int md=Math.Abs(aa.Tx-bb.Tx)+Math.Abs(aa.Ty-bb.Ty);if(md<=1&&Math.Abs(aa.Stuck.X-bb.Stuck.X)<aa.Size.X+bb.Size.X&&Math.Abs(aa.Stuck.Y-bb.Stuck.Y)<aa.Size.Y+bb.Size.Y){aa.Neighbors.Add(j);aa.Dist.Add(Vector2.Distance(aa.Stuck,bb.Stuck));aa.Dir.Add(MathF.Atan2(bb.Stuck.Y-aa.Stuck.Y,bb.Stuck.X-aa.Stuck.X));bb.Neighbors.Add(i);bb.Dist.Add(Vector2.Distance(aa.Stuck,bb.Stuck));bb.Dir.Add(MathF.Atan2(aa.Stuck.Y-bb.Stuck.Y,aa.Stuck.X-bb.Stuck.X));}}
        // CoralCircuit ctor adds auxiliary life after the bit graph is connected. Counts are tile-based.
        if(c.Bits.Count>0&&tiles.Count>0){int connectorCount=Math.Clamp(tiles.Count/15,1,40),crabCount=Math.Clamp(tiles.Count/30,1,20);for(int k=0;k<connectorCount;k++){int bi=(int)(Next01(ref c.Rng)*c.Bits.Count)%c.Bits.Count;var bit=c.Bits[bi];var co=new CBCircuit.Connector{Bit=bi,Rel=new Vector2((Next01(ref c.Rng)-.5f)*bit.Size.X,(Next01(ref c.Rng)-.5f)*bit.Size.Y)};int arms=5+(int)(Next01(ref c.Rng)*5);Vector2 root=bit.Pos+co.Rel;for(int q=0;q<arms;q++){var my=InitMycelium(root,Vector2.Zero,30f,ref c.Rng);my.OwnerKey=co;my.Color=new Vector4(0,0,.1f,1);co.Arms.Add(my);}c.Connectors.Add(co);}for(int k=0;k<crabCount;k++){int bi=(int)(Next01(ref c.Rng)*c.Bits.Count)%c.Bits.Count;var bit=c.Bits[bi];var cr=new CBCircuit.Crab{Bit=bi,NextBit=bi,Rel=new Vector2((Next01(ref c.Rng)-.5f)*bit.Size.X,(Next01(ref c.Rng)-.5f)*bit.Size.Y)};cr.NextRel=cr.Rel;int legs=4+(int)(Next01(ref c.Rng)*4);Vector2 root=bit.Pos+cr.Rel;for(int q=0;q<legs;q++){cr.Legs.Add(InitCrabLeg(root,30f,ref c.Rng));cr.LegGrab.Add(Vector2.Zero);cr.LegBits.Add(-1);}c.Crabs.Add(cr);}}
        return c;
    }

    private void RenderProjectedStars(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        if(!cbStars.TryGetValue(o,out var s))
        {
            s=new CBStars{Rng=unchecked((uint)HashCode.Combine((int)o.Pos.X,(int)o.Pos.Y,0x53544152))|1};
            float rad=CBRad(o)+50f;
            int count=Math.Max(0,(int)(MathF.Pow(Math.Max(0,Lerp(rad,500f,.3f)),2f)*MathF.PI/4000f));
            for(int i=0;i<count;i++)
            {
                var st=new CBStars.Star{P=CBInsideUnitSphere(ref s.Rng)};
                if(Next01(ref s.Rng)<.5f)st.Circles=0;
                else{int inner=1+(int)(Next01(ref s.Rng)*3f);st.Circles=(int)(Next01(ref s.Rng)*inner);}
                int wanted=i>10?1+(int)(Next01(ref s.Rng)*2f):0;
                for(int tries=0;tries<wanted*100;tries++)
                {
                    int j=(int)(Next01(ref s.Rng)*i);
                    if(j>=0&&j<i&&Vector3.Distance(s.Stars[j].P,st.P)<.4f&&!st.Links.Contains(j))st.Links.Add(j);
                    if(st.Links.Count>=wanted)break;
                }
                for(int k=0;k<st.Links.Count;k++)st.Active.Add(Next01(ref s.Rng)<.5f);
                s.Stars.Add(st);
            }
            cbStars[o]=s;
        }
        StepStars(s,at?.RuntimeTime??0);
        float rad2=CBRad(o)+50f,ts=(float)Math.Clamp(s.Carry,0,1);
        Vector3 renderFocus=Vector3.Lerp(s.LastFocus,s.Focus,ts);
        float rx=Lerp(s.LastX,s.X,ts),ry=Lerp(s.LastY,s.Y,ts),rz=Lerp(s.LastZ,s.Z,ts);
        var v=new List<ColorVertex>();var ind=new List<ushort>();var pts=new Vector2[s.Stars.Count];
        for(int i=0;i<s.Stars.Count;i++)
        {
            // StarMatrix.Star.OnPlanePos interpolates BOTH focus and all three rotations.
            // 0.3.169 drew only the current state, which made the motion look stepped/unchanged.
            Vector3 p=RotateStar(s.Stars[i].P-renderFocus,rx,ry,rz);
            pts[i]=o.Pos+new Vector2(p.X,p.Y)*rad2;
            // StarMatrix uses a 5x5 black pixel.
            AddQuad(v,ind,pts[i]+new Vector2(-2.5f,-2.5f),pts[i]+new Vector2(-2.5f,2.5f),pts[i]+new Vector2(2.5f,2.5f),pts[i]+new Vector2(2.5f,-2.5f),new Vector4(0,0,0,1),cx,cy,W,H);
            for(int c=0;c<s.Stars[i].Circles;c++)
            {
                float r=8f+5f*c;int seg=20;Vector2 prev=pts[i]+new Vector2(r,0);
                for(int q=1;q<=seg;q++){float a=q/(float)seg*MathF.PI*2f;Vector2 cur=pts[i]+new Vector2(MathF.Cos(a),MathF.Sin(a))*r;AddRibbon(v,ind,prev,cur,1f,1f,new Vector4(0,0,0,1),cx,cy,W,H);prev=cur;}
            }
            for(int k=0;k<s.Stars[i].Links.Count;k++)if(s.Stars[i].Active[k]&&s.Stars[i].Links[k]<i)
                AddRibbon(v,ind,pts[i],pts[s.Stars[i].Links[k]],.75f,.75f,new Vector4(0,0,0,1),cx,cy,W,H);
        }
        DrawShapes(cl,v,ind);
        RuntimeObjectLog.WriteOnce("RENDER","ProjectedStars","StarMatrix","StarMatrix","Assembly-CSharp StarMatrix: exact star-count/link/circle construction, focus target, rotation inertia and stochastic connection toggles");
    }
    private void StepStars(CBStars s,double now)
    {
        if(s.Last<0)s.Last=now;double ticks=Math.Max(0,now-s.Last)*40+s.Carry;int n=Math.Min(8,(int)ticks);s.Carry=ticks-n;s.Last=now;
        for(int z=0;z<n;z++)
        {
            s.LastFocus=s.Focus;
            Vector3 d=s.GetToFocus-s.Focus;float dl=d.Length();if(dl>1f/500f&&dl>1e-8f)s.Focus+=d/dl*(1f/500f);else s.Focus=s.GetToFocus;
            s.Focus=Vector3.Lerp(s.Focus,s.GetToFocus,.007f);
            if(Next01(ref s.Rng)<.025f&&s.Stars.Count!=0){int pick=Math.Min(s.Stars.Count-1,(int)(Next01(ref s.Rng)*s.Stars.Count));var p=s.Stars[pick].P;if(p.Length()<.6f)s.GetToFocus=p+CBInsideUnitSphere(ref s.Rng)*.05f;}
            s.LastX=s.X;s.LastY=s.Y;s.LastZ=s.Z;s.X+=s.Xv;s.Y+=s.Yv;s.Z+=s.Zv;
            s.Xv=Math.Clamp(s.Xv,-.1f,.1f)*.9f;s.Yv=Math.Clamp(s.Yv,-.1f,.1f)*.9f;s.Zv=Math.Clamp(s.Zv,-.1f,.1f)*.9f;
            s.Xv+=s.Xa;s.Yv+=s.Ya;
            // This apparently odd line is literal 1.11.8 StarMatrix.Update: zRotatVelVel += zRotatVelVel.
            s.Za+=s.Za;
            s.Xa=Math.Clamp(s.Xa,-.01f,.01f)*.9f;s.Ya=Math.Clamp(s.Ya,-.01f,.01f)*.9f;s.Za=Math.Clamp(s.Za,-.01f,.01f)*.9f;
            if(Next01(ref s.Rng)<.05f)s.Xa+=Lerp(-1,1,Next01(ref s.Rng))*MathF.Pow(Next01(ref s.Rng),6f)*.005f;
            if(Next01(ref s.Rng)<.05f)s.Ya+=Lerp(-1,1,Next01(ref s.Rng))*MathF.Pow(Next01(ref s.Rng),6f)*.005f;
            if(Next01(ref s.Rng)<.05f)s.Za+=Lerp(-1,1,Next01(ref s.Rng))*MathF.Pow(Next01(ref s.Rng),6f)*.005f;
            foreach(var st in s.Stars)if(Next01(ref s.Rng)<.05f&&st.Active.Count>0){int k=Math.Min(st.Active.Count-1,(int)(Next01(ref s.Rng)*st.Active.Count));st.Active[k]=Next01(ref s.Rng)<.5f;}
        }
    }
    private static Vector3 RotateStar(Vector3 p,float xr,float yr,float zr)
    {
        float a=xr*MathF.PI*2,c=MathF.Cos(a),sn=MathF.Sin(a);float y=p.Y*c-p.Z*sn,z=p.Y*sn+p.Z*c,x=p.X;
        a=yr*MathF.PI*2;c=MathF.Cos(a);sn=MathF.Sin(a);float z2=z*c-x*sn,x2=z*sn+x*c;
        a=zr*MathF.PI*2;c=MathF.Cos(a);sn=MathF.Sin(a);return new(x2*c-y*sn,x2*sn+y*c,z2);
    }

    private static (float l,float b,float r,float t) CBGridRect(IntegratedDevToolsState.ObjectInstance o)
    {Vector2 h=CBHandle(o);float l=MathF.Floor(Math.Min(o.Pos.X,o.Pos.X+h.X)/20)*20,b=MathF.Floor(Math.Min(o.Pos.Y,o.Pos.Y+h.Y)/20)*20,r=(MathF.Floor(Math.Max(o.Pos.X,o.Pos.X+h.X)/20)+1)*20,t=(MathF.Floor(Math.Max(o.Pos.Y,o.Pos.Y+h.Y)/20)+1)*20;return(l,b,r,t);}
    private static (int l,int b,int r,int t) CBGridTileRect(IntegratedDevToolsState.ObjectInstance o)
    {Vector2 h=CBHandle(o);int l=(int)MathF.Floor(Math.Min(o.Pos.X,o.Pos.X+h.X)/20f),b=(int)MathF.Floor(Math.Min(o.Pos.Y,o.Pos.Y+h.Y)/20f),r=(int)MathF.Floor(Math.Max(o.Pos.X,o.Pos.X+h.X)/20f),t=(int)MathF.Floor(Math.Max(o.Pos.Y,o.Pos.Y+h.Y)/20f);return(l,b,r,t);}
    private CBZap StepZapCoilRuntimeState(IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer at)
    {
        if(!cbZaps.TryGetValue(o,out var s)){s=new CBZap{Rng=unchecked((uint)HashCode.Combine((int)o.Pos.X,(int)o.Pos.Y,0x5A4150))|1};cbZaps[o]=s;}
        double now=at?.RuntimeTime??0;if(s.Last<0)s.Last=now;double ticks=Math.Max(0,now-s.Last)*40+s.Carry;int steps=Math.Min(8,(int)ticks);s.Carry=ticks-steps;s.Last=now;
        for(int z=0;z<steps;z++)
        {
            s.LastTurnedOn=s.TurnedOn;
            if(Next01(ref s.Rng)<.005f)s.Disruption=Math.Max(s.Disruption,Next01(ref s.Rng));
            s.Disruption=Math.Max(0f,s.Disruption-1f/Lerp(70f,300f,Next01(ref s.Rng)));
            s.SmoothDisruption=Lerp(s.SmoothDisruption,s.Disruption,.2f);
            for(int side=0;side<2;side++)
            {
                s.Flicker[side,1]=s.Flicker[side,0];
                s.Flicker[side,3]=Math.Clamp(s.Flicker[side,3]+Lerp(-1,1,Next01(ref s.Rng))/10f,0f,1f);
                s.Flicker[side,2]+=1f/Lerp(70f,20f,s.Flicker[side,3]);
                s.Flicker[side,0]=Math.Clamp(.5f+s.SmoothDisruption*(Lerp(.2f,.1f,s.Flicker[side,3])*MathF.Sin(MathF.PI*2f*s.Flicker[side,2])+Lerp(-1,1,Next01(ref s.Rng))/20f),0f,1f);
            }
            if(Next01(ref s.Rng)<s.Disruption&&Next01(ref s.Rng)<1f/400f)s.Off=10+(int)(Next01(ref s.Rng)*90f);
            if(!s.Powered)s.TurnedOn=Math.Max(0,s.TurnedOn-.1f);
            if(s.Off>0)
            {
                s.Off--;
                s.TurnedOn=(Next01(ref s.Rng)<.5f||Next01(ref s.Rng)>s.Disruption||!s.Powered)?0f:Next01(ref s.Rng);
                if(s.Powered)s.TurnedOn=Lerp(s.TurnedOn,1f,s.ZapLit*Next01(ref s.Rng));
                s.SmoothDisruption=1f;
            }
            else if(s.Powered)s.TurnedOn=Math.Min(s.TurnedOn+Next01(ref s.Rng)/30f,1f);
            s.ZapLit=Math.Max(0,s.ZapLit-.1f);
            // ZapCoil.Update applies room.gravity AFTER smoothDisruption for this tick. This ordering
            // matters because ZapCoilLight reads smoothDisruption, so do not move it above the lerp.
            s.Disruption=Math.Max(s.Disruption,CBRoomGravity(state,now));
            if(CBEffectAmount(state,"BrokenZeroG")>0f)
            {
                bool fullOn=cbBrokenGravity.To==1f&&cbBrokenGravity.Progress>=1f;
                if(!fullOn){s.Disruption=1f;if(s.Powered&&Next01(ref s.Rng)<.2f)s.Powered=false;}
                else if(!s.Powered&&Next01(ref s.Rng)<.025f)s.Powered=true;
            }
        }
        return s;
    }

    private void RenderZapCoil(CommandList cl,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        var s=StepZapCoilRuntimeState(state,o,at);
        var rr=CBGridRect(o);bool hor=(rr.r-rr.l)>(rr.t-rr.b);float ts=(float)Math.Clamp(s.Carry,0,1);float on=Lerp(s.LastTurnedOn,s.TurnedOn,ts),num2=120f*on,num3=30f;
        float f0=Lerp(s.Flicker[0,1],s.Flicker[0,0],ts),f1=Lerp(s.Flicker[1,1],s.Flicker[1,0],ts);
        Vector2 a=new(rr.l,rr.b),b=new(rr.r,rr.t),c=new(rr.l,rr.t),d=new(rr.r,rr.b);
        Vector2[] m=new Vector2[8];
        if(hor)
        {
            a.X-=num3;c.X-=num3;b.X+=num3;d.X+=num3;a.Y-=num2*f0;d.Y-=num2*f1;c.Y+=num2*f0;b.Y+=num2*f1;
            m[0]=a;m[1]=c;m[2]=a+new Vector2(num3,0);m[3]=c+new Vector2(num3,0);m[4]=d-new Vector2(num3,0);m[5]=b-new Vector2(num3,0);m[6]=d;m[7]=b;
        }
        else
        {
            a.X-=num2*f0;c.X-=num2*f1;b.X+=num2*f1;d.X+=num2*f0;a.Y-=num3;d.Y-=num3;c.Y+=num3;b.Y+=num3;
            m[0]=c;m[1]=b;m[2]=c-new Vector2(0,num3);m[3]=b-new Vector2(0,num3);m[4]=a+new Vector2(0,num3);m[5]=d+new Vector2(0,num3);m[6]=a;m[7]=d;
        }
        float hot=CBInv(0,.5f,s.ZapLit)*on;Vector4 col=new(hot,hot,1,on);
        DrawZapCoilFx(cl,m,col,(float)(at?.ShaderRainTime??at?.RuntimeTime??0),cx,cy,W,H);
        RuntimeObjectLog.WriteOnce("RENDER","ZapCoil","GridRectObjectData","ZapCoil","40 Hz Assembly state + exact 8-vertex/6-triangle UV mesh through FlareBomb LevelTex/Grab depth shader port; room.gravity and BrokenZeroG powered toggling drive disruption");
    }
    private static ColorVertex CBVertex(Vector2 p,Vector4 c,float cx,float cy,int W,int H)
    {return new ColorVertex(new Vector2((p.X-cx)/Math.Max(1,W)*2f-1f,1f-(p.Y-cy)/Math.Max(1,H)*2f),c);}

    private void RenderSuperStructureFuses(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        var rr=CBGridRect(o);var regionParams=CBRegionParams(doc);float fuseSize=Math.Max(.01f,regionParams.FuseSize);int sig=HashCode.Combine(CBSig(o),(int)rr.l,(int)rr.b,(int)rr.r,(int)rr.t,fuseSize);
        if(!cbFuses.TryGetValue(o,out var s)||s.Sig!=sig)
        {
            s=new CBFuses{Sig=sig,Rng=unchecked((uint)sig)|1,Size=fuseSize};
            var tr=CBGridTileRect(o);
            // IntRect.Width/Height are abs(right-left), NOT the inclusive GetFloatRect span.
            // This was the hidden +1 tile bug that made the fuse field too large and shifted its authored depth footprint.
            s.W=Math.Max(1,Math.Abs(tr.r-tr.l)*(int)(20f/s.Size));s.H=Math.Max(1,Math.Abs(tr.t-tr.b)*(int)(20f/s.Size));s.L=new float[s.W,s.H,5];
            s.Depth=0;
            for(int y=tr.b;y<=tr.t;y++)for(int x=tr.l;x<=tr.r;x++)
                if(!TileAnySolid(doc,x,y))s.Depth=Math.Max(s.Depth,CBWallBehind(doc,x,y)?1:2);
            s.Broken=Math.Clamp(CBEffectAmount(state,"CorruptionSpores"),0,1);
            // SuperStructureFuses ctor: outside arena, every region except SS/UW forces broken=1.
            if(!string.IsNullOrEmpty(regionParams.Region)&&!regionParams.Region.Equals("SS",StringComparison.OrdinalIgnoreCase)&&!regionParams.Region.Equals("UW",StringComparison.OrdinalIgnoreCase))s.Broken=1f;
            s.GravityDependent=CBEffectAmount(state,"BrokenZeroG")>0;
            cbFuses[o]=s;
        }
        StepFuses(s,CBRoomGravity(state,at?.RuntimeTime??0),at?.RuntimeTime??0);
        var v=new List<ColorVertex>();var ind=new List<ushort>();float alpha=s.Depth==0?.983333349f:s.Depth==1?.6333333f:.3f;
        float ts=(float)Math.Clamp(s.Carry,0,1),t=Lerp(s.LastLightness,s.Lightness,ts);float malPow=MathF.Pow(Math.Max(0,s.Smoothed),.2f);
        for(int x=0;x<s.W;x++)for(int y=0;y<s.H;y++)
        {
            Vector4 c;
            bool inMal=x>=s.MalL&&x<=s.MalR&&y>=s.MalB&&y<=s.MalT;
            if(s.Smoothed>.2f&&s.L[x,y,0]>.5f&&inMal)c=new Vector4(Lerp(1f,.25f,malPow)*s.PowerFlicker,0,0,alpha);
            else if((int)s.L[x,y,3]==5)c=new Vector4((((int)s.L[x,y,4]%8)>3?1f:0f)*Lerp(1f,.25f,malPow)*s.PowerFlicker,0,0,alpha);
            else
            {
                float q=MathF.Pow(Math.Max(0,Lerp(s.L[x,y,1],s.L[x,y,0],ts)),2.5f-t)*Lerp(.3f,1f,t)*Lerp(1f,.5f,malPow)*s.PowerFlicker;
                c=new Vector4(0,0,q,alpha);
            }
            // SuperStructureFuses.DrawSprites uses placedObject.pos as the grid origin. Each cell is
            // Futile_White + CustomDepth, so alpha is a depth key, not ordinary translucency.
            Vector2 p=o.Pos+new Vector2(5f+s.Size*x,5f+s.Size*y);p=ApplyDepthExact(p,Math.Min(10f*s.Depth-4f,12f),cx,cy);
            DrawFairyCustomDepthSprite(cl,"Futile_White",p,s.Size,s.Size,0,c,.5f,.5f,cx,cy,W,H);
        }
        RuntimeObjectLog.WriteOnce("RENDER","SuperStructureFuses","GridRectObjectData","SuperStructureFuses","Assembly-CSharp 10px fuse matrix, terrain depth, malfunction rectangle/state machine and source color equations");
    }
    private void StepFuses(CBFuses s,float roomGravity,double now)
    {
        if(s.Last<0)s.Last=now;double ticks=Math.Max(0,now-s.Last)*40+s.Carry;int steps=Math.Min(8,(int)ticks);s.Carry=ticks-steps;s.Last=now;
        for(int z=0;z<steps;z++)
        {
            // SuperStructureFuses.Update: gravity-dependent fuses power on only while gravity is low.
            if(s.GravityDependent){float target=roomGravity>.5f?0f:1f;s.Power=Lerp(s.Power,target,.2f*Next01(ref s.Rng));if(Next01(ref s.Rng)<.1f)s.PowerFlicker=Lerp(Next01(ref s.Rng),s.Power,Math.Abs(s.Power-.5f)*2f);}
            s.LastLightness=s.Lightness;s.Lightness=Math.Clamp(s.Lightness+Lerp(-1,1,Next01(ref s.Rng))/40f,0,1);s.Lightness=Math.Min(Math.Min(s.Lightness,s.Smoothed),1f-s.Power);
            for(int x=0;x<s.W;x++)for(int y=0;y<s.H;y++)
            {
                if(MathF.Pow(Next01(ref s.Rng),.5f)<=s.Smoothed)continue;
                s.L[x,y,2]=s.L[x,y,1];s.L[x,y,1]=s.L[x,y,0];
                if(s.L[x,y,3]>0){s.L[x,y,4]--;if(s.L[x,y,4]<=0)s.L[x,y,3]=0;}
                if(MathF.Pow(Next01(ref s.Rng),.25f)<s.Smoothed){s.L[x,y,0]=Next01(ref s.Rng);s.L[x,y,3]=1+(int)(Next01(ref s.Rng)*5f);s.L[x,y,4]=2+(int)(Next01(ref s.Rng)*8f);}
                switch((int)s.L[x,y,3])
                {
                    case 1:s.L[x,y,0]=1;break;
                    case 2:s.L[x,y,0]=0;break;
                    case 3:s.L[x,y,0]=Next01(ref s.Rng);break;
                    case 4:if((int)s.L[x,y,4]%12>5)s.L[x,y,0]=s.L[x,y,0]!=0?0:1;break;
                    case 5:s.L[x,y,0]=1;break;
                    default:
                        s.L[x,y,0]=Math.Clamp(s.L[x,y,0]+Lerp(-1,1,Next01(ref s.Rng))/10f,0,1);float light=s.L[x,y,2];int n=1;
                        if(x>0){light+=s.L[x-1,y,2];n++;}if(x<s.W-1){light+=s.L[x+1,y,2];n++;}if(y>0){light+=s.L[x,y-1,2];n++;}if(y<s.H-1){light+=s.L[x,y+1,2];n++;}
                        s.L[x,y,0]=Lerp(s.L[x,y,0],light/n,.5f);
                        if(Next01(ref s.Rng)<1f/400f){int minType=Next01(ref s.Rng)<1f/3f?1:2;s.L[x,y,3]=minType+(int)(Next01(ref s.Rng)*(5-minType));s.L[x,y,4]=Lerp(2,80,Next01(ref s.Rng));if(Next01(ref s.Rng)<1f/Lerp(8000,50,s.Broken)){s.L[x,y,3]=5;s.L[x,y,4]=Lerp(60,120,Next01(ref s.Rng));}}
                        break;
                }
            }
            if(s.Mal>0)s.Mal--;
            else if(MathF.Pow(Next01(ref s.Rng),s.Broken)<1f/Lerp(600f,120f,s.Broken))
            {
                s.Mal=20+(int)(Next01(ref s.Rng)*60f);s.MalL=-10+(int)(Next01(ref s.Rng)*(s.W+20));s.MalR=-10+(int)(Next01(ref s.Rng)*(s.W+20));s.MalB=-10+(int)(Next01(ref s.Rng)*(s.H+20));s.MalT=-10+(int)(Next01(ref s.Rng)*(s.H+20));
                if(s.MalL>s.MalR)(s.MalL,s.MalR)=(s.MalR,s.MalL);if(s.MalB>s.MalT)(s.MalB,s.MalT)=(s.MalT,s.MalB);
            }
            s.Smoothed=Lerp(s.Smoothed,s.Mal>0?1f:0f,.02f);
        }
    }
    private static float CBEffectAmount(IntegratedDevToolsState state,string type)
    {
        if(ReferenceEquals(state,IntegratedDevToolsRuntime.State))return IntegratedDevToolsRuntime.GetEffect(type)?.Amount??0f;
        var e=state?.Effects?.FirstOrDefault(x=>x!=null&&x.Type.Equals(type,StringComparison.OrdinalIgnoreCase));return e?.Amount??0f;
    }

    private void RenderGravityDisruptor(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        int sig=HashCode.Combine((int)o.Pos.X,(int)o.Pos.Y);
        if(!cbGravity.TryGetValue(o,out var s)||s.Sig!=sig)
        {
            s=new CBGravity{Sig=sig,Rng=unchecked((uint)sig)|1};s.PointDir=CBRnv(ref s.Rng);s.ToPointDir=s.PointDir;s.DirFac=Next01(ref s.Rng);s.ToDirFac=s.DirFac;
            for(int i=0;i<20;i++){Vector2 p=o.Pos+CBRnv(ref s.Rng)*(400f*Next01(ref s.Rng));float sp=Lerp(2,8,Next01(ref s.Rng));s.Specks.Add(new CBGravity.Speck{Pos=p,Last=p,Speed=sp,Vel=CBRnv(ref s.Rng)*sp,Rad=Vector2.Distance(o.Pos,p),NewRad=Vector2.Distance(o.Pos,p)});}for(int i=0;i<16;i++)s.Lights[i,3]=Next01(ref s.Rng);cbGravity[o]=s;
        }
        double now=at?.RuntimeTime??0;
        // GravityDisruptor follows BrokenAntiGravity.CurrentAntiGravity itself, not 1-room.gravity.
        // Update() stores lastPower first and only then samples CurrentAntiGravity; preserve that tick order
        // so DrawSprites can interpolate the distortion/ring intensity instead of snapping each preview frame.
        bool broken=CBEffectAmount(state,"BrokenZeroG")>0f;
        float targetPower=broken?CBBrokenCurrentAntiGravity(state,now):1f;
        StepGravity(s,o.Pos,now,targetPower,broken);
        int tx=(int)MathF.Floor(o.Pos.X/20f),ty=(int)MathF.Floor(o.Pos.Y/20f);int depth=TileAnySolid(doc,tx,ty)?0:(CBWallBehind(doc,tx,ty)?1:2);
        float timeStacker=(float)Math.Clamp(s.Carry,0,1),renderPower=Lerp(s.LastPower,s.Power,timeStacker);
        Vector2 center=ApplyDepthExact(o.Pos,10f*depth-3f,cx,cy);var v=new List<ColorVertex>();var ind=new List<ushort>();
        // Vanilla bars are Futile_White + CustomDepth in Foreground; preserve their authored
        // 15x50 size, anchorY=-.55, rotation order and depth-key alpha.
        for(int i=0;i<16;i++){float blue=Lerp(s.Lights[i,1],s.Lights[i,0],timeStacker)*renderPower;float alpha=1f-(10f*depth+2f)/30f;DrawFairyCustomDepthSprite(cl,"Futile_White",center,15f,50f,i/16f*360f,new Vector4(0,0,blue,alpha),.5f,-.55f,cx,cy,W,H);}
        foreach(var sp in s.Specks){Vector2 pp=Vector2.Lerp(sp.Last,sp.Pos,timeStacker);AddQuad(v,ind,pp-new Vector2(.5f),pp+new Vector2(-.5f,.5f),pp+new Vector2(.5f),pp+new Vector2(.5f,-.5f),new Vector4(renderPower,renderPower,renderPower,1),cx,cy,W,H);}
        DrawShapes(cl,v,ind);
        // GravityDisruptor sprite is explicitly moved to the HUD container in vanilla, so draw it last.
        // FSprite Futile_White scale=37.5 => exact 600x600 GrabPass footprint.
        DrawGravityDisruptorFx(cl,center,renderPower,(float)(at?.ShaderRainTime??at?.RuntimeTime??0),cx,cy,W,H);
        RuntimeObjectLog.WriteOnce("RENDER","GravityDisruptor","PlacedObject.Data","GravityDisruptor","Assembly-CSharp 16-light Foreground ring + 20 DisruptorSpecks + exact Solid/wallbehind depth; HUD 600x600 GravityDisruptor GrabPass distortion core drawn last");
    }
    private void StepGravity(CBGravity s,Vector2 center,double now,float targetPower,bool broken)
    {
        if(s.Last<0)s.Last=now;double ticks=Math.Max(0,now-s.Last)*40+s.Carry;int steps=Math.Min(8,(int)ticks);s.Carry=ticks-steps;s.Last=now;
        for(int z=0;z<steps;z++)
        {
            s.PointDir=CBSlerpDir(s.PointDir,s.ToPointDir,.01f);if(Next01(ref s.Rng)<.0125f)s.ToPointDir=CBRnv(ref s.Rng);s.DirFac=Lerp(s.DirFac,s.ToDirFac,.01f);if(Next01(ref s.Rng)<.0125f)s.ToDirFac=Next01(ref s.Rng);
            for(int i=0;i<16;i++)
            {
                s.Lights[i,2]=s.Lights[i,1];s.Lights[i,1]=s.Lights[i,0];s.Lights[i,0]=Math.Clamp(s.Lights[i,0]+Lerp(-1,1,Next01(ref s.Rng))/120f+Lerp(-1,1,s.Lights[i,3])/60f,0,1);
                float ang=i/16f*MathF.PI*2f;Vector2 dir=new(MathF.Sin(ang),MathF.Cos(ang));float f=Vector2.Dot(dir,s.PointDir),fac=MathF.Pow(Math.Abs(f),8f)*.3f*s.DirFac*CBInv(.5f,0,Math.Abs(.5f-s.Lights[i,3]));s.Lights[i,0]=Lerp(s.Lights[i,0],MathF.Pow(CBInv(-1,1,f),1.5f),fac);
                float neighbors=s.Lights[i<15?i+1:0,2]+s.Lights[i>0?i-1:15,2];s.Lights[i,0]=Lerp(s.Lights[i,0],neighbors/2f,.05f);if(Next01(ref s.Rng)<.005f)s.Lights[i,3]=Next01(ref s.Rng);
            }
            foreach(var p in s.Specks)
            {
                p.Last=p.Pos;if(Next01(ref s.Rng)<.01f)p.NewRad=Lerp(50,400,Next01(ref s.Rng));p.Rad=Lerp(p.Rad,p.NewRad,.01f);Vector2 dir=CBNorm(p.Pos-center,Vector2.UnitX),per=CBPerp(dir);float sign=MathF.Sign(CBDistanceToLine(p.Pos+p.Vel,center,p.Pos));if(sign==0)sign=1;float val=Vector2.Distance(center,p.Pos);Vector2 corr=dir*((p.Rad-val)*.05f);p.Pos+=corr;p.Vel+=corr;p.Vel+=per*(sign*CBMap(val,400,100,.01f,.15f));float target=p.Speed/(Lerp(p.Rad,100,.5f)*.01f);p.Vel=Vector2.Lerp(p.Vel,CBNorm(p.Vel,per)*target,.01f)*s.Power;p.Pos+=p.Vel;
            }
            s.LastPower=s.Power;if(broken)s.Power=targetPower;
        }
    }

    private void RenderDeepProcessing(CommandList cl,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        if(!cbDeep.TryGetValue(o,out var st)){st=new CBDeep{Rng=unchecked((uint)o.Pos.GetHashCode())|1};cbDeep[o]=st;}
        double now=at?.RuntimeTime??0;if(st.Last<0)st.Last=now;double ticks=Math.Max(0,now-st.Last)*40+st.Carry;int steps=Math.Min(8,(int)ticks);st.Carry=ticks-steps;st.Last=now;
        float electric=CBRoomElectricPower(state,now);
        // DeepProcessing.Update samples Room.ElectricPower at 1/14 ticks; BrokenZeroG feeds CurrentLightsOn into that property.
        for(int i=0;i<steps;i++)if(Next01(ref st.Rng)<1f/14f)
        {
            if(st.Power>electric)st.Power=Math.Max(Next01(ref st.Rng)<.2f?0f:electric,st.Power-1f/Lerp(1,4,Next01(ref st.Rng)));
            else if(st.Power<electric)st.Power=Math.Min(Next01(ref st.Rng)<.2f?1f:electric,st.Power+1f/Lerp(1,4,Next01(ref st.Rng)));
        }
        Vector2[] q={o.Pos,o.Pos+ObjectHandle(o,0),o.Pos+ObjectHandle(o,1),o.Pos+ObjectHandle(o,2)};float longest=0;for(int i=0;i<3;i++)longest=Math.Max(longest,Vector2.Distance(q[i],q[i+1]));longest=Math.Max(longest,Vector2.Distance(q[0],q[3]));int div=Math.Clamp((int)MathF.Round(longest/150),1,20);
        // DeepProcessing.UpdateVerts / TriangleMesh.MakeGridMesh use vertex index
        // index2*(gridDiv+1)+index1. Keep that exact ordering; transposing the two axes
        // twists authored non-rectangular quads and makes the processing mask look like a flat block.
        var pts=new Vector2[(div+1)*(div+1)];for(int index1=0;index1<=div;index1++)for(int index2=0;index2<=div;index2++){float a=index2/(float)div,b=index1/(float)div;Vector2 A1=Vector2.Lerp(q[0],q[1],a),B1=Vector2.Lerp(q[3],q[2],a),A2=Vector2.Lerp(q[0],q[3],b),B2=Vector2.Lerp(q[1],q[2],b);pts[index2*(div+1)+index1]=LineIntersectionSafe(A1,B1,A2,B2);}
        float from=Math.Clamp(FieldFloat(o,"fromDepth",0),0,1),to=Math.Clamp(FieldFloat(o,"toDepth",1),0,1),intensity=Math.Clamp(FieldFloat(o,"intensity",.5f),0,1);float rain=(float)(at?.ShaderRainTime??at?.RuntimeTime??0);
        DrawDeepProcessingFx(cl,pts,div,new Vector4(from,to,st.Power,intensity),rain,cx,cy,W,H);
        RuntimeObjectLog.WriteOnce("RENDER","DeepProcessing","DeepProcessingData","DeepProcessing","exact MakeGridMesh topology + LevelTex/Grab/Noise DeepProcessing shader port; vertex color carries fromDepth/toDepth/power/intensity");
    }
    private static Vector2 LineIntersectionSafe(Vector2 a,Vector2 b,Vector2 c,Vector2 d){Vector2 r=b-a,s=d-c;float den=r.X*s.Y-r.Y*s.X;if(Math.Abs(den)<1e-5f)return (a+b+c+d)/4;float t=((c-a).X*s.Y-(c-a).Y*s.X)/den;return a+r*t;}

    private void RenderSSLightRod(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        float len=Math.Max(1,FieldFloat(o,"length",80)),rot=FieldFloat(o,"rotation",0),depth=Math.Clamp(FieldFloat(o,"depth",0),0,1),brightness=Math.Clamp(FieldFloat(o,"brightness",.5f),0,1);
        int sig=HashCode.Combine(CBSig(o),(int)len,(int)(rot*100));
        if(!cbRods.TryGetValue(o,out var s)||s.Sig!=sig)
        {
            s=new CBRod{Sig=sig,Rng=unchecked((uint)sig)|1};int n=Math.Clamp((int)(len/45),2,30);
            for(int i=0;i<n;i++){float prog=Next01(ref s.Rng);var q=new CBRod.Vessel{Prog=prog,LastProg=prog,Speed=Lerp(.5f,2,Next01(ref s.Rng)),Size=Next01(ref s.Rng),Visible=0,LastVisible=0};s.Vessels.Add(q);}cbRods[o]=s;
        }
        Vector2 dir=new(MathF.Sin(rot*MathF.PI/180),MathF.Cos(rot*MathF.PI/180));
        int steps=CBFixedSteps(ref s.Last,ref s.Carry,at?.RuntimeTime??0);
        for(int z=0;z<steps;z++)foreach(var q in s.Vessels)
        {
            q.LastProg=q.Prog;q.LastVisible=q.Visible;q.LastStrength=q.Strength;
            q.Strength=CBInv(.1f,1,MathF.Pow(Math.Max(0,MathF.Sin(q.Prog*MathF.PI)),.5f));Vector2 p=o.Pos+dir*(q.Prog*len);float vis=.7f;
            if(p.X>=cx-100&&p.X<=cx+W+100&&p.Y>=cy-100&&p.Y<=cy+H+100){vis=0;for(int si=-3;si<=3;si++)if(CBDepthAtWorld(p+dir*(2f*si))>=depth)vis++;vis/=7f;}
            q.Visible=Lerp(q.Visible,vis,Lerp(.2f,.05f,brightness));q.Strength*=q.Visible;
            q.Prog=Math.Min(1f,q.Prog+q.Speed/len);if(q.Prog>=1){q.Prog=0;q.LastProg=0;q.Speed=Lerp(.5f,2,Next01(ref s.Rng));q.Size=Next01(ref s.Rng);}
        }
        float electric=CBRoomElectricPower(state,at?.RuntimeTime??0);var rp=CBRegionParams(doc);
        Vector4 baseRod=rp.Region is "DM" or "MS" or "LM" or "SL"?new Vector4(.8f,1f,.4f,1f):rp.Region=="SB"?new Vector4(.829f,.829f,.261f,1f):new Vector4(.4f,1f,.8f,1f);
        // MSC SSLightRod.DrawSprites dims toward Lerp(palette.blackColor,palette.fogColor,fog-by-depth), not plain black.
        Vector4 black=PalettePixel(pal,2,7),fog=PalettePixel(pal,1,7);float fogAmount=Math.Clamp(1f-PalettePixel(pal,9,7).X,0f,1f),fogT=Lerp(fogAmount/4f,fogAmount,depth/1.1f);
        Vector4 rod=Lerp(baseRod,Lerp(black,fog,fogT),(1f-electric)*.9f);
        // pixel + CustomDepth is the actual rod sprite (anchorY=0, scaleX=4, scaleY=length).
        DrawFairyCustomDepthSprite(cl,"pixel",o.Pos,4f,len,rot,new Vector4(rod.X,rod.Y,rod.Z,1-depth),.5f,0f,cx,cy,W,H);
        float paletteDarkness=Math.Clamp(1f-PalettePixel(pal,30,7).X,0f,1f);
        float ts=(float)Math.Clamp(s.Carry,0,1);foreach(var q in s.Vessels){float prog=Lerp(q.LastProg,q.Prog,ts),vis=Lerp(q.LastVisible,q.Visible,ts),strength=Lerp(q.LastStrength,q.Strength,ts);Vector2 p=o.Pos+dir*(prog*len);float r=Lerp(100,400,q.Size)*vis*Lerp(.2f,1.5f,brightness);RenderExplicitLight(cl,p,r,baseRod,Lerp(1,.5f,q.Size)*strength*electric*paletteDarkness,cx,cy,W,H,false);}
        RuntimeObjectLog.WriteOnce("RENDER","SSLightRod","SSLightRodData","SSLightRod","40 Hz LightVessel.Update + interpolated light position/visibility; exact pixel CustomDepth rod footprint");
    }

    private void RenderCorruptionDarkness(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        Vector2 h=CBHandle(o);float rot=RwVecToDeg(h);float rain=(float)(at?.ShaderRainTime??at?.RuntimeTime??0);
        // DaddyCorruption.CorruptionDarkness is exactly FSprite("corruption") + BlackGoo in Shortcuts.
        if(!DrawBlackGooFx(cl,o.Pos,h.Length()/100f,rot,rain,cx,cy,W,H))
            RuntimeObjectLog.WriteOnce("ATLAS-MISSING-SKIP","CorruptionDarkness","corruption","BlackGoo","corruption atlas missing: skipped instead of drawing a fake black ellipse");
        RuntimeObjectLog.WriteOnce("RENDER","CorruptionDarkness","ResizableObjectData","DaddyCorruption.CorruptionDarkness","corruption atlas + BlackGoo depth/palette/noise shader; vanilla Rad/100 scale and handle rotation");
    }

    private void RenderDaddyCorruption(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        var places=cbIndexedDaddyPlaces;
        if(places.Count==0)return;
        int sig=19;foreach(var o in cbIndexedDaddySystem)sig=HashCode.Combine(sig,CBSig(o));
        if(cbCorruption==null||cbCorruption.Sig!=sig)cbCorruption=InitCorruption(doc,state,places,sig);
        StepCorruption(doc,state,cbCorruption,at?.RuntimeTime??0);
        float rain=(float)(at?.ShaderRainTime??at?.RuntimeTime??0);
        Vector4 black=PalettePixel(pal,2,7);if(black.W==0)black=new Vector4(0,0,0,1);
        Vector4 effectA=PalettePixel(pal,31,5),effectB=PalettePixel(pal,31,3);
        if(effectA.W==0)effectA=new Vector4(.05f,.15f,.8f,1);if(effectB.W==0)effectB=new Vector4(.15f,.35f,1,1);
        // DaddyCorruption.InitiateSprites: regionParams supply two independent colors; HR/Rubicon uses SaturatedGold.
        var regionParams=CBRegionParams(doc);Vector4 defaultEffect=regionParams.CorruptionEffect,defaultEye=regionParams.CorruptionEye;
        bool sentientRot=UAmount("Sentient Rot Infection")>0f;Vector4 rippleColor=new(.373f,.11f,.831f,1f);
        Vector4 EffectFor(CBBulb b)=>b.ColorMode.Equals("EffectColorA",StringComparison.OrdinalIgnoreCase)?effectA:b.ColorMode.Equals("EffectColorB",StringComparison.OrdinalIgnoreCase)?effectB:defaultEffect;
        // DaddyCorruption.Bulb.GetEyeColor / DaddyGraphics.DaddyTubeGraphic.GetEyeColor return
        // RainWorld.RippleColor in SentientRotMode, regardless of normal/custom corruption eye color.
        Vector4 EyeFor(CBBulb b)=>sentientRot?rippleColor:(b.ColorMode.Equals("EffectColorA",StringComparison.OrdinalIgnoreCase)?effectA:b.ColorMode.Equals("EffectColorB",StringComparison.OrdinalIgnoreCase)?effectB:defaultEye);

        // FContainer order in vanilla matters. Midground is behind Shortcuts, which is behind Water.
        // Draw source-equivalent groups in that order instead of flattening every bulb/tube into one pass.
        foreach(var bulb in cbCorruption.Bulbs.Where(x=>x.BodyInMidground))
        {
            Vector4 effect=EffectFor(bulb),body=bulb.CustomData?Lerp(black,effect,bulb.BodyTint):black;
            DrawJaggedCircleFx(cl,bulb.Pos,bulb.Rad,bulb.Rot,body,.6f,rain,cx,cy,W,H);
        }

        // LittleLeg/Tendril, climb tubes and DaddyRestraint are explicitly placed in Midground.
        var midV=new List<ColorVertex>();var midI=new List<ushort>();
        var bumpDraws=new List<(Vector2 p,float scale,Vector4 color,float eye,Vector4 eyeColor)>();
        float tubeTs=(float)Math.Clamp(cbCorruption.Carry,0,1);
        foreach(var tube in cbCorruption.Tubes)
        {
            Vector4 tubeEffect=tube.ColorMode.Equals("EffectColorA",StringComparison.OrdinalIgnoreCase)?effectA:tube.ColorMode.Equals("EffectColorB",StringComparison.OrdinalIgnoreCase)?effectB:defaultEffect;
            int parts=Math.Max(2,tube.GraphicParts>0?tube.GraphicParts:tube.P.Length);Vector2[] centers=new Vector2[parts];
            for(int i=0;i<parts;i++)centers[i]=CBTubeCenter(tube,i/(float)Math.Max(1,parts-1),tubeTs);
            int baseV=midV.Count;Vector2 prev=centers[0]+CBNorm(centers[0]-centers[Math.Min(1,parts-1)],Vector2.UnitY);
            for(int i=0;i<parts;i++)
            {
                Vector2 cur=centers[i],per=CBPerp(CBNorm(prev-cur,Vector2.UnitY));Vector2[] q={prev-per*2f,prev+per*2f,cur-per*2f,cur+per*2f};
                for(int k=0;k<4;k++){int vi=i*4+k;float fp=vi/(float)Math.Max(1,parts*4-1);midV.Add(new ColorVertex(ToClip(q[k],cx,cy,W,H),Lerp(black,tubeEffect,CBTubeEffectFac(tube,fp))));}
                prev=cur;
            }
            for(int seg=0;seg<parts-1;seg++){int n=baseV+seg*4;for(int k=0;k<4;k++){midI.Add((ushort)(n+k));midI.Add((ushort)(n+k+1));midI.Add((ushort)(n+k+2));}}
            int tail=baseV+(parts-1)*4;midI.Add((ushort)tail);midI.Add((ushort)(tail+1));midI.Add((ushort)(tail+2));midI.Add((ushort)(tail+1));midI.Add((ushort)(tail+2));midI.Add((ushort)(tail+3));
            foreach(var bp in tube.Bumps)
            {
                Vector2 q=CBTubeGraphicPos(tube,bp.Pos,tubeTs);float fac=CBTubeEffectFac(tube,bp.Pos.Y);Vector4 bc=Lerp(black,tubeEffect,fac);float scale=Lerp(2f,6f,bp.Size)/10f;
                bumpDraws.Add((q,scale,bc,bp.Eye,bp.Eye>0?(sentientRot?rippleColor:tubeEffect):Vector4.Zero));
            }
        }

        // StuckDaddy realizes an actual DaddyLongLegs and DaddyGraphics in vanilla. Port the visible
        // DaddyLegGraphic/Eye primitives rather than the old smooth ribbons + oversized ellipses.
        var daddyBodyDraws=new List<(Vector2 p,float rad,float rot)>();
        var daddyBumpDraws=new List<(Vector2 p,float scale,Vector4 color,float eye)>();
        var daddySlits=new List<(Vector2 p,Vector2 middle,float rad,float rot,float rotShape)>();
        foreach(var daddy in cbCorruption.Daddies)
        {
            float dts=tubeTs;Vector2 middle=Vector2.Zero;float totalMass=0;
            foreach(var ch in daddy.Chunks){Vector2 cp=Vector2.Lerp(ch.P.Last,ch.P.Pos,dts);middle+=cp*ch.Mass;totalMass+=ch.Mass;}
            middle/=Math.Max(.001f,totalMass);
            for(int ti=0;ti<daddy.Tentacles.Count;ti++)
            {
                var t=daddy.Tentacles[ti];if(t.P.Length==0)continue;
                Vector2 root=Vector2.Lerp(daddy.Chunks[t.Chunk].P.Last,daddy.Chunks[t.Chunk].P.Pos,dts),prev=root;
                for(int i=0;i<t.P.Length;i++)
                {
                    Vector2 cur=Vector2.Lerp(t.P[i].Last,t.P[i].Pos,dts);float fp=(i+1f)/Math.Max(1,t.P.Length);
                    AddRibbonGradient(midV,midI,prev,cur,2f,2f,Lerp(black,defaultEffect,MathF.Pow(Math.Max(0,fp-1f/Math.Max(1,t.P.Length)),1.5f)*.4f),Lerp(black,defaultEffect,MathF.Pow(fp,1.5f)*.4f),cx,cy,W,H);prev=cur;
                }
                // DaddyLegGraphic ctor: b/2 + Random.Range(5,8) Circle20 bumps, distributed toward
                // the tip with pow(random,.3), with optional smaller eye circles. Keep this stream
                // deterministic from authored StuckDaddy data so preview reloads don't reshuffle it.
                uint br=unchecked((uint)HashCode.Combine((int)daddy.Anchor.X,(int)daddy.Anchor.Y,ti,0x444C47))|1;
                int b=Math.Max(1,(int)(t.Ideal/10f)),bumps=b/2+5+(int)(Next01(ref br)*3f);
                for(int bi=0;bi<bumps;bi++)
                {
                    float num=MathF.Pow(Next01(ref br),.3f);if(bi==0)num=1f;
                    float minY=CBInv(0,b,Math.Max(0,b-20)),yy=Lerp(minY,1f,num),xx=Lerp(-1,1,Next01(ref br))*3f*num;
                    float size=Lerp(Next01(ref br),num,Next01(ref br));float eye=Next01(ref br)<Lerp(0,.6f,num)?Lerp(.2f,.8f,MathF.Pow(Next01(ref br),Lerp(1.5f,.5f,num))):0f;
                    Vector2 center=CBDaddyTentacleGraphicPos(root,t,yy,xx,dts);Vector4 bc=Lerp(black,defaultEffect,MathF.Pow(yy,1.5f)*.4f);
                    daddyBumpDraws.Add((center,Lerp(2f,6f,size)/10f,bc,eye));
                }
            }
            for(int ci=0;ci<daddy.Chunks.Count;ci++)
            {
                var ch=daddy.Chunks[ci];Vector2 cp=Vector2.Lerp(ch.P.Last,ch.P.Pos,dts);
                uint er=unchecked((uint)HashCode.Combine((int)daddy.Anchor.X,(int)daddy.Anchor.Y,ci,0x455945))|1;
                // Eye ctor consumes rotats[0]=Random.value*360 then rotats[1]=Random.value.
                float rot=Next01(ref er)*360f,rotShape=Next01(ref er);
                // DaddyGraphics.Eye: Futile_White scale=(rad*1.1+2)/8 on a 16px source =>
                // rendered radius is exactly rad*1.1+2. 0.3.171 accidentally halved it.
                daddyBodyDraws.Add((cp,ch.Rad*1.1f+2f,rot));daddySlits.Add((cp,middle,ch.Rad,rot,rotShape));
            }
        }
        DrawShapes(cl,midV,midI);
        foreach(var d in bumpDraws)
        {
            DrawFutileSprite(cl,"Circle20",d.p,d.scale,d.scale,0,d.color,.5f,.5f,cx,cy,W,H);
            if(d.eye>0)DrawFutileSprite(cl,"Circle20",d.p,d.scale*d.eye,d.scale*d.eye,0,d.eyeColor,.5f,.5f,cx,cy,W,H);
        }
        foreach(var d in daddyBumpDraws)
        {
            DrawFutileSprite(cl,"Circle20",d.p,d.scale,d.scale,0,d.color,.5f,.5f,cx,cy,W,H);
            if(d.eye>0)DrawFutileSprite(cl,"Circle20",d.p,d.scale*d.eye,d.scale*d.eye,0,sentientRot?rippleColor:defaultEffect,.5f,.5f,cx,cy,W,H);
        }
        foreach(var d in daddyBodyDraws)DrawJaggedCircleFx(cl,d.p,d.rad,d.rot,black,.25f,rain,cx,cy,W,H);
        var daddyEyeV=new List<ColorVertex>();var daddyEyeI=new List<ushort>();
        foreach(var d in daddySlits)AddDaddyEyeSlits(daddyEyeV,daddyEyeI,d.p,d.middle,d.rad,d.rot,d.rotShape,sentientRot?rippleColor:defaultEye,cx,cy,W,H);
        DrawShapes(cl,daddyEyeV,daddyEyeI);

        // BlackGoo sprites live in Shortcuts, between Midground and Water. Use the real corruption atlas.
        foreach(var bulb in cbCorruption.Bulbs.Where(x=>x.Black))
        {
            float sc=bulb.Rad*Math.Clamp(bulb.Rad*.35f,3,7)/100f*bulb.DarknessScale;
            if(!DrawBlackGooFx(cl,bulb.Stuck,sc,bulb.Rot,rain,cx,cy,W,H))
                RuntimeObjectLog.WriteOnce("ATLAS-MISSING-SKIP","DaddyCorruption.BlackGoo","corruption","BlackGooBothSides","corruption atlas missing: black-goo sprite skipped instead of approximated");
        }

        // Water pass: non-midground bulb bodies, then eyes/dots. This mirrors AddBodyToContainerP1/AddEyeToContainer.
        foreach(var bulb in cbCorruption.Bulbs.Where(x=>!x.BodyInMidground))
        {
            Vector4 effect=EffectFor(bulb),body=bulb.CustomData?Lerp(black,effect,bulb.BodyTint):black;
            DrawJaggedCircleFx(cl,bulb.Pos,bulb.Rad,bulb.Rot,body,.6f,rain,cx,cy,W,H);
        }
        var eyeV=new List<ColorVertex>();var eyeI=new List<ushort>();
        foreach(var bulb in cbCorruption.Bulbs)
        {
            Vector4 effect=EffectFor(bulb),eye=EyeFor(bulb);
            if(bulb.Eye)AddCorruptionSlits(eyeV,eyeI,bulb,eye,cx,cy,W,H);
            if(bulb.Dot)
            {
                Vector2 stalkDir=CBNorm(bulb.Pos-bulb.EyeStalk,bulb.EyeDir);
                Vector2 ep=bulb.Pos+stalkDir*(bulb.Rad*(1-bulb.EyeSize));Vector4 dc=Lerp(black,effect,bulb.DotTint);
                DrawJaggedCircleFx(cl,ep,bulb.Rad*bulb.EyeSize,RwVecToDeg(bulb.Pos-bulb.EyeStalk)+bulb.Rot,dc,.2f,rain,cx,cy,W,H);
            }
        }
        DrawShapes(cl,eyeV,eyeI);
        RuntimeObjectLog.WriteOnce("RENDER-SYSTEM","DaddyCorruption","Corruption/PassiveCorruption","AIMapReady","0.3.321 source bulb RNG/order + Midground/Shortcuts/Water layer order + JaggedCircle/BlackGoo + smoothed TubeGraphic; SentientRotMode eyes use exact RainWorld.RippleColor; CorruptionTube/StuckDaddy remain host-dependent");
    }
    private static Vector2 CBDaddyTentacleGraphicPos(Vector2 root,CBStuckDaddy.Tentacle t,float y,float x,float ts)
    {
        if(t.P==null||t.P.Length==0)return root;
        float f=Math.Clamp(y,0f,1f)*t.P.Length;int a=Math.Clamp((int)MathF.Floor(f),0,t.P.Length-1),b=Math.Clamp(a+1,0,t.P.Length-1),pa=Math.Max(0,a-1),nb=Math.Min(t.P.Length-1,b+1);
        float q=f-MathF.Floor(f);Vector2 p=Vector2.Lerp(Vector2.Lerp(t.P[a].Last,t.P[a].Pos,ts),Vector2.Lerp(t.P[b].Last,t.P[b].Pos,ts),q);
        Vector2 before=a==0?root:Vector2.Lerp(t.P[pa].Last,t.P[pa].Pos,ts),after=Vector2.Lerp(t.P[nb].Last,t.P[nb].Pos,ts);
        return p+CBPerp(CBNorm(after-before,Vector2.UnitY))*x;
    }
    private static void AddDaddyEyeSlits(List<ColorVertex> v,List<ushort> ind,Vector2 pos,Vector2 middle,float rad,float rot0,float rot1,Vector4 color,float cx,float cy,int W,int H)
    {
        // DaddyGraphics.Eye.RenderSlits neutral/open pose. Each eye owns TWO 10-vertex
        // RippleBasic TriangleMeshes, not two straight ribbons. With no tracked creature/noise
        // target in editor preview, Eye.dir=0 and closed/focus=0; preserve the remaining exact
        // geometry: random rotats[0/1], push-out from MiddleOfBody and BulgeVertex deformation.
        Vector2 outward=CBNorm(pos-middle,Vector2.UnitY);
        float lookRange=Lerp(30f,50f,rot1);
        float n3=CBInv(0f,lookRange,Vector2.Distance(middle,pos+outward*rad))*.9f;
        Vector2 bulgeDir=outward*n3;
        float rotation=RwVecToDeg(middle-pos)+rot0;
        const float bumpSize=1f; // StuckDaddy is the SizeClass Daddy spawned by DaddyCorruption.
        for(int part=0;part<2;part++)
        {
            float a=(rotation+90f*part)*MathF.PI/180f;Vector2 axis=new(MathF.Sin(a),MathF.Cos(a)),perp=CBPerp(axis);
            Vector2[] q=new Vector2[10];
            q[0]=pos+CBBulgeVertex(axis*(rad*.9f),bulgeDir,rad);
            q[9]=pos+CBBulgeVertex(axis*(-rad*.9f),bulgeDir,rad);
            for(int i=1;i<5;i++)for(int side=0;side<2;side++)
            {
                float along=rad*(i<3?.7f:.25f)*(side==0?1f:-1f);int idx=side==0?i:9-i;
                float across=bumpSize*(i<3?.5f:1f)*(idx%2==0?1f:-1f);
                q[idx]=pos+CBBulgeVertex(axis*along+perp*across,bulgeDir,rad);
            }
            ushort k=(ushort)v.Count;for(int i=0;i<10;i++)v.Add(new(ToClip(q[i],cx,cy,W,H),color));
            for(int i=0;i<8;i++){ind.Add((ushort)(k+i));ind.Add((ushort)(k+i+1));ind.Add((ushort)(k+i+2));}
        }
    }

    private static Vector2 CBBulgeVertex(Vector2 v,Vector2 dir,float rad)
    {
        Vector2 q=v+dir*rad;if(q.LengthSquared()>rad*rad&&q.LengthSquared()>1e-6f)q=Vector2.Normalize(q)*rad;
        return Vector2.Lerp(v,q,Math.Clamp(dir.Length(),0f,1f));
    }
    private static void AddCorruptionSlits(List<ColorVertex> v,List<ushort> ind,CBBulb bulb,Vector4 color,float cx,float cy,int W,int H)
    {
        // DaddyCorruption.Bulb.RenderSlits: two 10-vertex Futile_White TriangleMeshes at 90 degrees.
        float eyeRad=Math.Clamp(bulb.EyeSize,0f,1f),num1=Lerp(bulb.Rad*.5f,bulb.Rad,eyeRad);
        Vector2 stalkDir=CBNorm(bulb.Pos-bulb.EyeStalk,bulb.EyeDir),look=CBNorm(bulb.EyeDir,stalkDir);
        float facing=CBInv(-1f,1f,Vector2.Dot(stalkDir,look));
        float focus=Math.Max(bulb.Focus*MathF.Pow(Math.Clamp(facing,0f,1f),.7f),0f);
        float n4=Lerp(CBInv(0f,50f,Vector2.Distance(bulb.EyeStalk,bulb.Pos+stalkDir*bulb.Rad))*.9f,1f,.5f*focus);
        Vector2 bulgeDir=Vector2.Lerp(stalkDir*n4,look,Math.Clamp(look.Length()*.5f,0f,1f));
        float rotation=RwVecToDeg(bulb.Pos-bulb.EyeStalk)+bulb.Rot;
        for(int part=0;part<2;part++)
        {
            float a=(rotation+90f*part)*MathF.PI/180f;Vector2 axis=new(MathF.Sin(a),MathF.Cos(a));Vector2 perp=CBPerp(axis);
            Vector2[] q=new Vector2[10];q[0]=bulb.Pos+CBBulgeVertex(axis*(num1*.9f),bulgeDir,bulb.Rad);q[9]=bulb.Pos+CBBulgeVertex(axis*(-num1*.9f),bulgeDir,bulb.Rad);
            for(int i=1;i<5;i++)for(int side=0;side<2;side++)
            {
                float along=num1*(i<3?.7f:.25f)*(side==0?1f:-1f);int idx=side==0?i:9-i;
                float across=(i<3?.5f:1f)*(idx%2==0?1f:-1f);
                q[idx]=bulb.Pos+CBBulgeVertex(axis*along+perp*across,bulgeDir,bulb.Rad);
            }
            ushort k=(ushort)v.Count;for(int i=0;i<10;i++)v.Add(new(ToClip(q[i],cx,cy,W,H),color));
            for(int i=0;i<8;i++){ind.Add((ushort)(k+i));ind.Add((ushort)(k+i+1));ind.Add((ushort)(k+i+2));}
        }
    }

    private CBCorruption InitCorruption(LevelDocument doc,IntegratedDevToolsState state,List<IntegratedDevToolsState.ObjectInstance> places,int sig)
    {
        var s=new CBCorruption{Sig=sig,Rng=unchecked((uint)((int)places[0].Pos.X+(int)places[0].Pos.Y))|1};
        var tiles=new List<(int x,int y)>();
        var occupied=new HashSet<(int x,int y)>();
        Vector2[] eight={new(-1,0),new(-1,-1),new(0,-1),new(1,-1),new(1,0),new(1,1),new(0,1),new(-1,1)};

        // DaddyCorruption.AIMapReady: preserve placed-object -> X -> Y insertion order; bulbs and Random calls depend on it.
        foreach(var o in places)
        {
            float r=CBRad(o);int tx=(int)MathF.Floor(o.Pos.X/20f),ty=(int)MathF.Floor(o.Pos.Y/20f),tr=(int)(r/20f)+1;
            for(int x=tx-tr;x<=tx+tr;x++)for(int y=ty-tr;y<=ty+tr;y++)
            {
                Vector2 mid=new(x*20+10,y*20+10);
                if(TileAnySolid(doc,x,y)||Vector2.Distance(mid,o.Pos)>=r||occupied.Contains((x,y)))continue;
                bool surf=false;
                for(int i=0;i<8&&!surf;i++)if(TileAnySolid(doc,x+(int)eight[i].X,y+(int)eight[i].Y))surf=true;
                if(!surf)continue;occupied.Add((x,y));tiles.Add((x,y));
            }
        }

        // Literal two-pass DaddyCorruption.directions construction.
        var dirs=new Dictionary<(int x,int y),Vector2>();
        foreach(var t in tiles)
        {
            Vector2 d=Vector2.Zero;
            for(int dist=1;dist<3;dist++)for(int i=0;i<8;i++)
            {
                Vector2 n=CBNorm(eight[i],Vector2.Zero)/dist;
                if(TileAnySolid(doc,t.x+(int)eight[i].X*dist,t.y+(int)eight[i].Y*dist))d-=n;else d+=n;
            }
            dirs[t]=CBNorm(d,Vector2.Zero);
        }
        foreach(var t in tiles)
        {
            Vector2 bias=Vector2.Zero;
            for(int dist=1;dist<4;dist++)for(int i=0;i<8;i++)
            {
                int nx=t.x+(int)eight[i].X*dist,ny=t.y+(int)eight[i].Y*dist;
                if(TileAnySolid(doc,nx,ny))continue;
                Vector2 n=CBNorm(eight[i],Vector2.Zero)/dist;
                bias+=occupied.Contains((nx,ny))?-n:n;
            }
            dirs[t]=CBNorm(dirs[t]+bias*.15f,dirs[t]);
        }

        float LevelAt(Vector2 testPos)
        {
            float level=0;
            foreach(var o in places)
            {
                float r=CBRad(o),d=Vector2.Distance(testPos,o.Pos);if(d>=r)continue;
                float q=Lerp(CBInv(r,0,d),CBInv(0,200,r-d),.5f);if(q>level)level=q;
            }
            return level;
        }
        IntegratedDevToolsState.ObjectInstance CustomAt(Vector2 mid)
        {
            IntegratedDevToolsState.ObjectInstance best=null;float bestL=0;
            foreach(var o in places)
            {
                float r=CBRad(o),d=Vector2.Distance(mid,o.Pos);if(d>=r)continue;
                float q=Lerp(CBInv(r,0,d),CBInv(0,200,r-d),.5f);if(q>bestL){bestL=q;best=o;}
            }
            return best?.Type.Equals("PassiveCorruption",StringComparison.OrdinalIgnoreCase)==true?best:null;
        }

        foreach(var t in tiles)
        {
            Vector2 mid=new(t.x*20+10,t.y*20+10),dir=dirs[t];
            var custom=CustomAt(mid);bool passive=custom!=null;float tileLevel=LevelAt(mid);
            float density=passive?Math.Max(.1f,FieldFloat(custom,"density",2)):1f;
            int exclusive=1+(int)(density*Lerp(1,3,tileLevel));
            int start=exclusive<=1?1:1+(int)(Next01(ref s.Rng)*(exclusive-1));
            int count=start+1;
            for(int k=0;k<count;k++)
            {
                // DaddyCorruption creates the last bulb with BlackGoo eligibility BEFORE the Bulb ctor.
                // Preserve this random call order: later LittleLeg/Tendril counts depend on it.
                bool black=k==count-1;
                if(black&&passive&&Next01(ref s.Rng)>FieldFloat(custom,"darknessChance",0))black=false;

                // Bulb ctor order from DaddyCorruption.Bulb: occupied-neighbour lerps -> nextLookDir ->
                // corruption level/radius -> eye -> stuck correction -> eye stalk -> rotation -> eye radius ->
                // dot -> bodyInMidground -> leg/tendril gates. Keep structural RNG in this order.
                Vector2 rawStuck=mid;
                for(int n=0;n<8;n++)
                {
                    int nx=t.x+(int)eight[n].X,ny=t.y+(int)eight[n].Y;
                    if(occupied.Contains((nx,ny)))rawStuck=Vector2.Lerp(rawStuck,new Vector2(nx*20+10,ny*20+10),Next01(ref s.Rng)*.5f);
                }
                Vector2 next=CBRnv(ref s.Rng);
                float level=LevelAt(rawStuck);
                float min=passive?FieldFloat(custom,"minSize",7):4,max=passive?FieldFloat(custom,"maxSize",15):20;
                float rad=passive
                    ?Lerp(min,Lerp(min,max,Lerp(.5f,1f,Next01(ref s.Rng))),level)
                    :Lerp(4,10+10*Next01(ref s.Rng),level);

                float eyeChance=passive?FieldFloat(custom,"eyeChance",.8f):level;
                string eyeType=passive?FieldString(custom,"eyeType","Dot"):"Cross";
                bool eye;
                if(!passive)eye=Next01(ref s.Rng)<level;
                else if(eyeType.Equals("Cross",StringComparison.OrdinalIgnoreCase))
                    eye=Next01(ref s.Rng)<level*Math.Min(eyeChance*2,1)+Math.Max(eyeChance*2-1,0);
                else eye=false;
                if(eye)
                {
                    // Source checks same tile + four cardinal neighbours, not diagonals.
                    foreach(var prev in s.Bulbs)
                    {
                        if(!prev.Eye||Math.Abs(prev.Tx-t.x)+Math.Abs(prev.Ty-t.y)>1)continue;
                        if(Vector2.Distance(rawStuck,prev.Stuck)<rad+prev.Rad){eye=false;break;}
                    }
                }

                int stx=(int)MathF.Floor(rawStuck.X/20f),sty=(int)MathF.Floor(rawStuck.Y/20f);
                Vector2 stuckDir=dirs.TryGetValue((stx,sty),out var sd)?sd:dir;
                Vector2 stuck=rawStuck-stuckDir*(20-rad);
                Vector2 eyeStalk=stuck-dir*Lerp(10f,50f,Next01(ref s.Rng));
                float rotation=Next01(ref s.Rng)*360f;
                float eyeSize=.5f;
                if(eye)eyeSize=passive
                    ?Lerp(FieldFloat(custom,"minEyeSize",.3f),FieldFloat(custom,"maxEyeSize",.55f),Next01(ref s.Rng))
                    :Next01(ref s.Rng);

                // hasDot is only eligible on the first-created bulb in a tile. Its visual scale is chosen
                // later by InitiateSprites in vanilla, so do NOT consume structural RNG for it here.
                bool dot=eyeType.Equals("Dot",StringComparison.OrdinalIgnoreCase)&&k==0&&Next01(ref s.Rng)<eyeChance;
                bool bodyMid=!eye&&!dot&&Next01(ref s.Rng)<.5f;
                if(eyeType.Equals("Dot",StringComparison.OrdinalIgnoreCase)&&k>0)
                {
                    var first=s.Bulbs.FirstOrDefault(prev=>prev.Tx==t.x&&prev.Ty==t.y);
                    if(first?.Dot==true)bodyMid=true;
                }

                // ApplyPalette/InitiateSprites consume cosmetic random values later in vanilla. Use a separate
                // deterministic stream so palette/body-dot appearance cannot shift structural limb RNG.
                uint cosmetic=unchecked((uint)HashCode.Combine(t.x,t.y,k,0xB01DCAFE));
                float tint=passive&&eyeType.Equals("Cross",StringComparison.OrdinalIgnoreCase)
                    ?Lerp(FieldFloat(custom,"minColor",.05f),FieldFloat(custom,"maxColor",.15f),MathF.Sqrt(Next01(ref cosmetic))):0f;
                if(dot)eyeSize=Lerp(FieldFloat(custom,"minEyeSize",.3f),FieldFloat(custom,"maxEyeSize",.55f),Next01(ref cosmetic));
                float dotTint=passive?Lerp(FieldFloat(custom,"minColor",.05f),FieldFloat(custom,"maxColor",.15f),level):1f;
                var bulb=new CBBulb{Tx=t.x,Ty=t.y,Pos=stuck,Stuck=stuck,EyeStalk=eyeStalk,Dir=dir,EyeDir=next,NextEyeDir=next,Rad=rad,Rot=rotation,Eye=eye,Dot=dot,EyeSize=eyeSize,BodyTint=tint,DotTint=dotTint,Black=black,DarknessScale=passive?FieldFloat(custom,"darknessScale",1):1,ColorMode=passive?FieldString(custom,"color","Default"):"Default",Behavior=passive?FieldString(custom,"behavior","Passive"):"Hostile",CustomData=passive,BodyInMidground=bodyMid,Rng=s.Rng};
                s.Bulbs.Add(bulb);

                // Source evaluates the two hostile-leg random tests BEFORE checking Behavior. This matters for
                // PassiveCorruption because those consumed values shift the subsequent passive Tendril rolls.
                bool legA=Next01(ref s.Rng)<.2f;
                bool legB=legA&&Next01(ref s.Rng)<LevelAt(stuck);
                bool hostile=!passive||bulb.Behavior.Equals("Hostile",StringComparison.OrdinalIgnoreCase);
                if(legA&&legB&&hostile)
                {
                    float ll=Lerp(20,150,MathF.Sqrt(Next01(ref s.Rng))*LevelAt(stuck));
                    var leg=CBMakeTube(stuck,stuck+dir*ll,ll,true,false,unchecked((uint)HashCode.Combine(t.x,t.y,k,77)));
                    leg.ADir=dir;leg.ColorMode=bulb.CustomData?bulb.ColorMode:"Default";CBInitTubeGraphic(leg,1);s.Tubes.Add(leg);
                }
                int bstx=(int)MathF.Floor(stuck.X/20f),bsty=(int)MathF.Floor(stuck.Y/20f);Vector2 bulbSurfaceDir=dirs.TryGetValue((bstx,bsty),out var bsd)?bsd:stuckDir;
                if(passive&&bulb.Behavior.Equals("Passive",StringComparison.OrdinalIgnoreCase)&&Next01(ref s.Rng)<FieldFloat(custom,"legChance",.2f)&&Next01(ref s.Rng)<MathF.Sqrt(level)&&bulbSurfaceDir.Y<0&&TerrainAt(doc,bstx,bsty-1)==0)
                {
                    float tl=Lerp(35,65,MathF.Pow(Next01(ref s.Rng),.75f)*level);
                    var tendril=CBMakeTube(stuck,stuck-new Vector2(0,tl),tl,true,false,unchecked((uint)HashCode.Combine(t.x,t.y,k,91)));
                    tendril.ADir=Vector2.Zero;CBInitTubeGraphic(tendril,2);s.Tubes.Add(tendril);
                }
            }
        }
        foreach(var o in IntegratedDevToolsRuntime.GetObjects("CorruptionTube").Where(PreviewObjectVisible))
        {
            Vector2 h=CBHandle(o);float length=h.Length();float physicalLength=(length*1.1f+50)/3f;
            var tube=CBMakeTube(o.Pos,o.Pos+h,physicalLength,true,true,unchecked((uint)CBSig(o)));
            int ax=(int)MathF.Floor(o.Pos.X/20f),ay=(int)MathF.Floor(o.Pos.Y/20f),bx=(int)MathF.Floor((o.Pos.X+h.X)/20f),by=(int)MathF.Floor((o.Pos.Y+h.Y)/20f);
            tube.ADir=dirs.TryGetValue((ax,ay),out var ad)?ad:CBTerrainAway(doc,o.Pos);tube.BDir=dirs.TryGetValue((bx,by),out var bd)?bd:CBTerrainAway(doc,o.Pos+h);
            tube.ConRad*=3f;tube.PushApart/=3f;tube.Climbable=true;int graphicParts=Math.Clamp((int)((length*1.1f+50f)/10f),1,200);CBInitTubeGraphic(tube,0,graphicParts);s.Tubes.Add(tube);
        }
        foreach(var o in IntegratedDevToolsRuntime.GetObjects("StuckDaddy").Where(PreviewObjectVisible))
        {var daddy=InitStuckDaddy(o,unchecked((uint)CBSig(o)));s.Daddies.Add(daddy);s.Tubes.Add(daddy.Restraint);}
        return s;
    }
    private CBStuckDaddy InitStuckDaddy(IntegratedDevToolsState.ObjectInstance o,uint seed)
    {
        var d=new CBStuckDaddy{Anchor=o.Pos,Handle=CBHandle(o),Fixate=CBRad(o)<50,Rng=seed|1};
        // DaddyLongLegs(SizeClass=true) constructor morphology: 4..7 chunks, num1=12, complete graph rest lengths.
        float budget=12f;int count=4+(int)(Next01(ref d.Rng)*4);var local=new List<Vector2>();
        for(int i=0;i<count;i++){float f=i/(float)Math.Max(1,count-1);float part=Lerp(budget*.2f,budget*Lerp(.3f,1,f),MathF.Pow(Next01(ref d.Rng),1-f));budget-=part;float rad=part*3.5f+3.5f;Vector2 q=CBRnv(ref d.Rng)*rad;local.Add(q);d.Chunks.Add(new CBStuckDaddy.Chunk{P=new CBPoint(o.Pos+q),Rad=rad,Mass=Math.Max(.01f,part)});}
        for(int pass=0;pass<5;pass++){for(int i=0;i<count;i++)for(int j=0;j<count;j++)if(i!=j){float need=(d.Chunks[i].Rad+d.Chunks[j].Rad)*.85f;float dist=Vector2.Distance(local[i],local[j]);if(dist<need)local[j]-=CBNorm(local[j]-local[i],Vector2.UnitX)*(need-dist);}for(int i=0;i<count;i++)local[i]*=.9f;}
        for(int i=0;i<count;i++){d.Chunks[i].P.Pos=o.Pos+local[i];d.Chunks[i].P.Last=d.Chunks[i].P.Pos;}for(int i=0;i<count;i++)for(int j=i+1;j<count;j++)d.Connections.Add((i,j,Vector2.Distance(local[i],local[j])));
        int tentCount=5+(int)(Next01(ref d.Rng)*8);float total=Lerp(3000,tentCount*400,.5f);var lengths=Enumerable.Repeat(total/tentCount,tentCount).ToArray();for(int k=0;k<5*tentCount;k++){int from=(int)(Next01(ref d.Rng)*tentCount)%tentCount;float mv=lengths[from]*Next01(ref d.Rng)*.3f;if(lengths[from]-mv>100){int to=(int)(Next01(ref d.Rng)*tentCount)%tentCount;lengths[to]+=mv;lengths[from]-=mv;}}
        for(int i=0;i<tentCount;i++){int segs=Math.Max(3,(int)(lengths[i]/40f));var t=new CBStuckDaddy.Tentacle{Chunk=i%count,Ideal=lengths[i],ConRad=lengths[i]/segs,BaseDir=new Vector2(MathF.Sin(i/(float)tentCount*MathF.PI*2),MathF.Cos(i/(float)tentCount*MathF.PI*2)),P=new CBPoint[segs]};Vector2 root=d.Chunks[t.Chunk].P.Pos;for(int q=0;q<segs;q++){float f=(q+1f)/segs;Vector2 p=root+t.BaseDir*(lengths[i]*f*.55f)+CBRnv(ref d.Rng)*5;t.P[q]=new CBPoint(p);}d.Tentacles.Add(t);}
        d.Restraint=CBMakeTube(o.Pos,o.Pos+d.Handle,d.Handle.Length()*.5f,true,false,seed^0x9E3779B9u);d.Restraint.Restraint=true;CBInitTubeGraphic(d.Restraint,3);return d;
    }
    private void StepStuckDaddy(LevelDocument doc,CBStuckDaddy d,float roomGravity)
    {
        Vector2 middle=Vector2.Zero;float mass=0;foreach(var c in d.Chunks){c.P.Last=c.P.Pos;c.P.Pos+=c.P.Vel;c.P.Vel*=.999f;c.P.Vel.Y-=.9f*roomGravity;middle+=c.P.Pos*c.Mass;mass+=c.Mass;}middle/=Math.Max(.001f,mass);
        foreach(var c in d.Connections){var a=d.Chunks[c.a].P;var b=d.Chunks[c.b].P;CBConstrain(a,b,c.rest);}
        if(d.Fixate){if(d.Fixed.Length==0){if(++d.FixCounter>10){middle=Vector2.Zero;foreach(var c in d.Chunks)middle+=c.P.Pos;middle/=d.Chunks.Count;d.Fixed=d.Chunks.Select(c=>c.P.Pos+(d.Anchor-middle)).ToArray();}}else for(int i=0;i<d.Chunks.Count;i++){d.Chunks[i].P.Pos=d.Fixed[i];d.Chunks[i].P.Vel=Vector2.Zero;}}
        else{var main=d.Chunks[0].P;if(Vector2.Distance(main.Pos,d.Anchor)>d.Handle.Length()){Vector2 mv=CBNorm(d.Anchor-main.Pos,Vector2.Zero)*(Vector2.Distance(main.Pos,d.Anchor)-d.Handle.Length());main.Pos+=mv;main.Vel+=mv;}}
        middle=Vector2.Zero;foreach(var c in d.Chunks)middle+=c.P.Pos;middle/=d.Chunks.Count;d.Restraint.P[^1].Pos=middle;d.Restraint.P[^1].Vel=Vector2.Zero;
        foreach(var t in d.Tentacles){Vector2 root=d.Chunks[t.Chunk].P.Pos;for(int i=0;i<t.P.Length;i++){var p=t.P[i];p.Last=p.Pos;p.Pos+=p.Vel;p.Vel*=.9f;p.Vel.Y-=.7f*roomGravity;if(CBTerrainProximity(doc,(int)(p.Pos.X/20),(int)(p.Pos.Y/20))<3)p.Vel+=CBTerrainAway(doc,p.Pos)*.15f;if(i>0)CBConstrain(p,t.P[i-1],t.ConRad);}if(t.P.Length>0){CBConstrain(t.P[0],d.Chunks[t.Chunk].P,t.ConRad);t.P[0].Vel+=t.BaseDir*.12f;}}
    }

    private static CBTube CBMakeTube(Vector2 a,Vector2 b,float physicalLength,bool stuckA,bool stuckB,uint seed)
    {
        int count=Math.Max(2,Math.Clamp((int)(Math.Max(1,physicalLength)/10f),1,200));var t=new CBTube{P=new CBPoint[count],ConRad=10f,Rng=seed|1,StuckA=stuckA?a:null,StuckB=stuckB?b:null};
        for(int i=0;i<count;i++){float f=i/(float)(count-1);Vector2 p=Vector2.Lerp(a,b,f)+CBRnv(ref t.Rng)*Next01(ref t.Rng);t.P[i]=new CBPoint(p);t.P[i].Vel=CBRnv(ref t.Rng)*Next01(ref t.Rng);}return t;
    }
    private static void CBInitTubeGraphic(CBTube t,int kind,int graphicParts=0)
    {
        t.Kind=kind;t.Bumps.Clear();int parts=Math.Max(1,graphicParts>0?graphicParts:t.P.Length);t.GraphicParts=parts;
        if(kind==1)t.Deadness=Next01(ref t.Rng);
        int count=(kind==1||kind==2)?Math.Max(0,parts/2+5+(int)(Next01(ref t.Rng)*3f)):Math.Max(0,parts-5+(int)(Next01(ref t.Rng)*11f));
        for(int i=0;i<count;i++)
        {
            if(kind==1||kind==2)
            {
                float n=MathF.Sqrt(Next01(ref t.Rng));if(i==0)n=1f;
                float x=Lerp(-1,1,Next01(ref t.Rng))*3f*n;float low=CBInv(0,parts,parts-20);float y=Lerp(low,1,n);
                float size=Lerp(Next01(ref t.Rng),n,Next01(ref t.Rng));float eye=0;
                if(kind==1&&Next01(ref t.Rng)*(1+t.Deadness)<Lerp(0,.6f,n))eye=Lerp(.2f,.8f,MathF.Pow(Next01(ref t.Rng),Lerp(1.5f,.5f,n)));
                t.Bumps.Add(new CBTubeBump{Pos=new Vector2(x,y),Size=size,Eye=eye});
            }
            else
            {
                float x=Lerp(-1,1,Next01(ref t.Rng))*2f,y=Next01(ref t.Rng),size=MathF.Pow(Next01(ref t.Rng),1.4f);float eye=Next01(ref t.Rng)<.2f?Lerp(.2f,.8f,MathF.Sqrt(Next01(ref t.Rng))):0;
                t.Bumps.Add(new CBTubeBump{Pos=new Vector2(x,y),Size=size,Eye=eye});
            }
        }
    }
    private static Vector2 CBTubeBezierSample(CBTube t,float ps,bool last)
    {
        if(t.P.Length==0)return Vector2.Zero;if(t.P.Length==1)return last?t.P[0].Last:t.P[0].Pos;ps=Math.Clamp(ps,0,1);float scaled=ps*(t.P.Length-1);int a=Math.Clamp((int)MathF.Floor(scaled),0,t.P.Length-1),b=Math.Min(t.P.Length-1,a+1);float f=a==b?0:CBInv(a,b,scaled);
        Vector2 pa=last?t.P[a].Last:t.P[a].Pos,pb=last?t.P[b].Last:t.P[b].Pos,pp=last?t.P[Math.Max(0,a-1)].Last:t.P[Math.Max(0,a-1)].Pos,pn=last?t.P[Math.Min(t.P.Length-1,b+1)].Last:t.P[Math.Min(t.P.Length-1,b+1)].Pos;float d=Vector2.Distance(pa,pb);Vector2 cA=pa-CBNorm(pp-pa,Vector2.Zero)*(d*.25f),cB=pb-CBNorm(pn-pb,Vector2.Zero)*(d*.25f);return Bezier(pa,cA,pb,cB,f);
    }
    private static Vector2 CBTubeCenter(CBTube t,float ps,float ts)
    {
        if(t.P.Length==0)return Vector2.Zero;if(t.Climbable)return Vector2.Lerp(CBTubeBezierSample(t,ps,true),CBTubeBezierSample(t,ps,false),ts);float scaled=Math.Clamp(ps,0,1)*(t.P.Length-1);int a=Math.Clamp((int)MathF.Floor(scaled),0,t.P.Length-1),b=Math.Min(t.P.Length-1,a+1);float f=a==b?0:scaled-a;return Vector2.Lerp(Vector2.Lerp(t.P[a].Last,t.P[b].Last,f),Vector2.Lerp(t.P[a].Pos,t.P[b].Pos,f),ts);
    }
    private static Vector2 CBTubeGraphicPos(CBTube t,Vector2 coord,float ts)
    {
        int parts=Math.Max(2,t.GraphicParts>0?t.GraphicParts:t.P.Length);float delta=1f/(parts-1);float y=Math.Clamp(coord.Y,0,1);Vector2 p=CBTubeCenter(t,y,ts),p1=CBTubeCenter(t,y-delta,ts),p2=CBTubeCenter(t,y+delta,ts);Vector2 dir=CBNorm(p2-p1,Vector2.UnitY);return p+CBPerp(dir)*coord.X;
    }
    private static float CBTubeEffectFac(CBTube t,float f)
    {
        f=Math.Clamp(f,0,1);return t.Kind switch{2=>0f,1=>MathF.Pow(f,1.5f)*.4f*(1-t.Deadness),_=>MathF.Sin(f*MathF.PI)*.4f};
    }

    private static void CBTubeConnect(CBPoint a,CBPoint b,float conRad)
    {Vector2 delta=a.Pos-b.Pos;float d=delta.Length();if(d<1e-5f)return;Vector2 n=delta/d;float fac=CBInv(0,conRad,d);Vector2 corr=n*((conRad-d)*.5f*fac);a.Pos+=corr;a.Vel+=corr;b.Pos-=corr;b.Vel-=corr;}
    private static void CBTubePin(CBTube t)
    {if(t.StuckA.HasValue){t.P[0].Pos=t.StuckA.Value;t.P[0].Vel=Vector2.Zero;}if(t.StuckB.HasValue){t.P[^1].Pos=t.StuckB.Value;t.P[^1].Vel=Vector2.Zero;}}
    private void StepCorruption(LevelDocument doc,IntegratedDevToolsState state,CBCorruption s,double now)
    {
        if(s.Last<0)s.Last=now;double ticks=Math.Max(0,now-s.Last)*40+s.Carry;int steps=Math.Min(8,(int)ticks);s.Carry=ticks-steps;s.Last=now;
        float roomGravity=CBRoomGravity(state,now);
        for(int z=0;z<steps;z++)
        {
            foreach(var b in s.Bulbs){b.Pos+=b.Vel;b.Vel*=b.CustomData?.8f:.9f;b.Vel+=b.EyeDir*.1f;b.Vel-=(b.Pos-b.Stuck)/10f;float dist=Vector2.Distance(b.Pos,b.Stuck),lim=b.Rad*.5f;if(dist>lim&&dist>1e-5f){Vector2 n=(b.Pos-b.Stuck)/dist;Vector2 corr=n*(dist-lim);b.Vel-=corr;b.Pos-=corr;}if(b.ReactionDelay<1){b.EyeDir=b.NextEyeDir;b.ReactionDelay=10+(int)(Next01(ref b.Rng)*10f);}else b.ReactionDelay--;if(Next01(ref b.Rng)<1f/800f)b.NextEyeDir=CBRnv(ref b.Rng);if(b.Focus>=b.GetToFocus)b.Focus=Math.Max(b.Focus-.05f,b.GetToFocus);else b.Focus=Math.Min(b.Focus+.05f,b.GetToFocus);if(Next01(ref b.Rng)<1f/70f)b.GetToFocus=0;}
            foreach(var d in s.Daddies)StepStuckDaddy(doc,d,roomGravity);
            foreach(var t in s.Tubes)
            {
                // DaddyCorruption.CorruptionTube.Update: i-2 repulsion, gravity, 0.999 damping,
                // wall avoidance, pin/constraint/pin/constraint/pin. roomGravity is the source AntiGravity-derived Room.gravity state.
                for(int i=2;i<t.P.Length;i++){Vector2 d=CBNorm(t.P[i].Pos-t.P[i-2].Pos,Vector2.Zero);t.P[i-2].Vel-=d*t.PushApart;t.P[i].Vel+=d*t.PushApart;}
                for(int i=0;i<t.P.Length;i++)
                {
                    var p=t.P[i];float gravityAffected=1f;
                    if(t.Climbable)gravityAffected=Math.Min(CBInv(2,5,i),CBInv(t.P.Length-3,t.P.Length-6,i));else if(t.Kind==1)gravityAffected=CBInv(2,5,i);
                    p.Vel.Y-=.9f*roomGravity*gravityAffected;p.Last=p.Pos;p.Pos+=p.Vel;p.Vel*=.999f;
                    int prox=CBTerrainProximity(doc,(int)(p.Pos.X/20),(int)(p.Pos.Y/20));
                    if(roomGravity<1f&&prox<4){Vector2 away=CBTerrainAwayExact(doc,p.Pos);float fac=TileAnySolid(doc,(int)MathF.Floor(p.Pos.X/20f),(int)MathF.Floor(p.Pos.Y/20f))?1f:CBMap(prox,0,3,2f,.2f);p.Vel+=away*(fac*(1f-roomGravity));}
                    if(i>2&&prox<3&&TileAnySolid(doc,(int)MathF.Floor(p.Pos.X/20f),(int)MathF.Floor(p.Pos.Y/20f))){p.Pos=p.Last;p.Vel*=.6f;}
                    if(t.Kind==1)p.Vel+=t.ADir*CBInv(5,1,i);
                }
                if(t.Kind==2&&t.P.Length>0&&Next01(ref t.Rng)<1f/400f)t.P[Math.Min(t.P.Length-1,(int)(Next01(ref t.Rng)*t.P.Length))].Vel+=CBRnv(ref t.Rng)*Next01(ref t.Rng);
                CBTubePin(t);for(int i=t.P.Length-1;i>0;i--)CBTubeConnect(t.P[i],t.P[i-1],t.ConRad);
                CBTubePin(t);for(int i=1;i<t.P.Length;i++)CBTubeConnect(t.P[i],t.P[i-1],t.ConRad);CBTubePin(t);
                if(t.Climbable)
                {
                    for(int i=0;i<t.P.Length;i++){float mount=Lerp(.5f,.1f,roomGravity);t.P[i].Vel+=t.ADir*(CBInv(3,1,i)*mount);t.P[i].Vel+=t.BDir*(CBInv(t.P.Length-4,t.P.Length-2,i)*mount);t.P[i].Vel+=CBRnv(ref t.Rng)*(.15f*Next01(ref t.Rng)*MathF.Sin(i/(float)Math.Max(1,t.P.Length-1)*MathF.PI)*(1f-roomGravity));}
                }
                if(t.Restraint)t.P[^1].Vel*=.2f;
            }
        }
    }
    private void DisposeCoralBrainRuntime()
    {
        DisposeCoralBrainShaders(); cbStems.Clear(); cbNeurons.Clear(); cbCircuits.Clear(); cbStars.Clear(); cbZaps.Clear(); cbFuses.Clear(); cbGravity.Clear(); cbDeep.Clear(); cbRods.Clear(); cbCorruption=null; cbWallMyceliaShared=null; cbNeuronSparks.Clear(); cbCoralWind=Vector2.Zero;
    }
}
