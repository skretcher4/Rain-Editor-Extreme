using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 gameplay PlacedObjects selected for the 0.3.205 pass.
// This partial owns only local room/runtime behavior which exists in the standalone editor.
// Session/world-AI-only branches are deliberately not replaced with fake behavior.
internal readonly struct RainWorldRuntimeExitSymbolContext
{
    internal readonly int TileX,TileY;
    internal readonly bool Connected,SourceGate,SourceShelter,TargetShelter,TargetAncientShelter,TargetGate;
    internal RainWorldRuntimeExitSymbolContext(int tileX,int tileY,bool connected,bool sourceGate,bool sourceShelter,bool targetShelter,bool targetAncientShelter,bool targetGate)
    {
        TileX=tileX;TileY=tileY;Connected=connected;SourceGate=sourceGate;SourceShelter=sourceShelter;
        TargetShelter=targetShelter;TargetAncientShelter=targetAncientShelter;TargetGate=targetGate;
    }
}

internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    // ShortcutGraphics asks which ExitSymbol override owns each RoomExit tile. The old preview
    // rescanned every placed object for every exit, every camera, every frame. Preserve the
    // original list-order "first matching object wins" rule in a revision-keyed tile map.
    private IntegratedDevToolsState gameplayExitOverrideState;
    private int gameplayExitOverrideRevision=int.MinValue,gameplayExitOverrideObjectCount=-1;
    private readonly Dictionary<long,int> gameplayExitOverrides=new();
    private Dictionary<long,int> GameplayExitOverrides(IntegratedDevToolsState state)
    {
        int count=state?.Objects?.Count??0;
        if(state!=null&&ReferenceEquals(gameplayExitOverrideState,state)&&gameplayExitOverrideRevision==state.Revision&&gameplayExitOverrideObjectCount==count)return gameplayExitOverrides;
        gameplayExitOverrides.Clear();
        if(state?.Objects!=null)for(int i=0;i<state.Objects.Count;i++)
        {
            var x=state.Objects[i];if(x==null||!RainWorldGameplayPlacedObjects.ObjectActiveStandalone(state,x))continue;
            int kind=x.Type.Equals("ExitSymbolAncientShelter",StringComparison.OrdinalIgnoreCase)?1:x.Type.Equals("ExitSymbolShelter",StringComparison.OrdinalIgnoreCase)?2:x.Type.Equals("ExitSymbolHidden",StringComparison.OrdinalIgnoreCase)?3:0;
            if(kind==0)continue;int tx=(int)MathF.Floor(x.Pos.X/20f),ty=(int)MathF.Floor(x.Pos.Y/20f);long key=((long)tx<<32)|(uint)ty;if(!gameplayExitOverrides.ContainsKey(key))gameplayExitOverrides.Add(key,kind);
        }
        gameplayExitOverrideState=state;gameplayExitOverrideRevision=state?.Revision??int.MinValue;gameplayExitOverrideObjectCount=count;return gameplayExitOverrides;
    }
    // The standalone runtime normally has singleRoomWorld semantics and therefore cannot know
    // whether a RoomExit leads to a shelter/gate. REX supplies only the already-resolved world slot
    // metadata for the current room; ShortcutGraphics rendering below still owns the exact icon rules.
    private readonly Dictionary<long,RainWorldRuntimeExitSymbolContext> gameplayWorldExitContext=new();
    private LevelDocument gameplayShortcutDocument;
    private int gameplayShortcutRevision=int.MinValue;
    private readonly List<GameplayShortcutEntrance> gameplayShortcutEntrances=new();
    internal void SetRoomExitWorldContext(IReadOnlyList<RainWorldRuntimeExitSymbolContext> exits)
    {
        gameplayWorldExitContext.Clear();if(exits==null)return;
        for(int i=0;i<exits.Count;i++)
        {
            RainWorldRuntimeExitSymbolContext x=exits[i];long key=((long)x.TileX<<32)|(uint)x.TileY;
            if(!gameplayWorldExitContext.ContainsKey(key))gameplayWorldExitContext.Add(key,x);
        }
    }

    private sealed class GPBody
    {
        public Vector2 Pos,Last,Vel;
        public float Rad,Mass;
    }
    private sealed class VoidAntennaState
    {
        public Vector2[] Pos=Array.Empty<Vector2>(),Last=Array.Empty<Vector2>(),Vel=Array.Empty<Vector2>();
        public float ConRad,Thickness,Rigid,ForceDirection,Ang,StartLength;
        public int RigidSegments;
        public bool Tail;
    }
    private sealed class VoidEggState
    {
        public RRVoidSim Spawn;
        public Vector2 Pos,LastPos;
        public float Rad,LastRad,Popping,InEggMode=1f;
        public bool Holding=true;
        public readonly List<VoidAntennaState> Antennae=new();
    }
    private sealed class SwarmerBehavior
    {
        public float Dom,IdealDistance,AimInFront,Torque,RandomVibrations,RevolveSpeed,Life=1f,DeathSpeed;
        public Vector2 Color;
        public bool Suckle;
        public SwarmerState Leader;
    }
    private sealed class SwarmerState
    {
        public Vector2 Pos,Last,Vel,Dir,LastDir,LazyDir,LastLazyDir,TravelDirection;
        public float Rotation=.25f,LastRotation=.25f,RevolveSpeed,Torque;
        public Vector2 Color;
        public SwarmerBehavior CurrentBehavior;
        public int ListBreakPoint;
        public int ContactY;
        public bool Dark;
        public uint Rng;
    }
    private sealed class NeuronSpawnerState
    {
        public readonly List<SwarmerState> Swarmers=new();
        public int Counter,CounterMax;
        public uint Rng;
        public double LastTime=-1,Carry;
    }
    private sealed class TreasuryItem
    {
        public Vector2 Pos;
        public string Type="Spear";
        public bool Explosive,Electric;
        public float Rotation;
        public float Glimmer,GlimmerLast,GlimmerProg=1f,GlimmerSpeed;
        public int GlimmerWait;
        public uint Rng;
    }
    private sealed class TreasuryState
    {
        public int Signature;
        public readonly List<TreasuryItem> Items=new();
        public double LastTime=-1,Carry;
    }
    private sealed class GPOutpostAntlerPart
    {
        public int LastBranchingSegment=2;
        public Vector3[] Positions=Array.Empty<Vector3>();
        public float[] Rads=Array.Empty<float>();
        public Vector3[,] IndPos;
        public Vector3 GetTransformedPos(int pos,float flip)=>Positions[pos]+(IndPos==null?Vector3.Zero:IndPos[flip<0f?0:1,pos]);
    }
    private sealed class GPOutpostAntlers
    {
        public float Rad,Thickness;
        public GPOutpostAntlerPart[] Parts=Array.Empty<GPOutpostAntlerPart>();
    }
    private sealed class GPOutpostGenerateValues
    {
        public float CircumferenceTend,GoalTend,RandomTend,CircumferenceTendChange,GoalTendChange,RandomTendChange,AttractRad;
    }
    private sealed class OutpostPearlString
    {
        public Vector2 Attached;
        public readonly List<GPBody> Pearls=new();
        public readonly List<float> ConnectionRads=new();
        public readonly List<bool> ActiveConnections=new();
    }
    private sealed class OutpostState
    {
        public int Signature;
        public GPOutpostAntlers Antlers;
        public readonly List<OutpostPearlString> Strings=new();
        public readonly List<TreasuryItem> PropertySpears=new();
        public bool PaintJob;
        public int SkullKind;
        public float AntlerFlip;
        public Vector2 AntlerPos;
        public double LastTime=-1,Carry;
    }

    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,VoidEggState> gameplayVoidEggs=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,NeuronSpawnerState> gameplayNeuronSpawners=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,TreasuryState> gameplayTreasuries=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,OutpostState> gameplayOutposts=new();

    private static bool IsGameplayVisualType(string type)
        => type!=null&&(type.Equals("VoidSpawnEgg",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("ScavengerOutpost",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("ScavengerTreasury",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("NeuronSpawner",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("Vine",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("HarmfulSteam",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("MudPit",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("MSArteryPush",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("KarmaShrine",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("PrinceBulb",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("SpinToy",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("BallToy",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("SoftToy",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("WeirdToy",StringComparison.OrdinalIgnoreCase)||
                       type.StartsWith("ARZapper",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("DaemonClaw",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("DaemonEye",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("DaemonCrown",StringComparison.OrdinalIgnoreCase)||
                       type.Equals("PearlReader",StringComparison.OrdinalIgnoreCase));

    private static void GameplayAtlasNamesForType(IntegratedDevToolsState.ObjectInstance o,HashSet<string> wanted)
    {
        if(o==null||wanted==null)return;
        string t=o.Type??"";
        if(t.Equals("ScavengerOutpost",StringComparison.OrdinalIgnoreCase))
        {
            wanted.Add("Futile_White");wanted.Add("pixel");wanted.Add("SmallSpear");wanted.Add("JetFishEyeA");wanted.Add("tinyStar");
            for(int k=1;k<=4;k++)for(int p=1;p<=4;p++)wanted.Add($"skull{k}_{p}");
        }
        else if(t.Equals("ScavengerTreasury",StringComparison.OrdinalIgnoreCase))
        {
            wanted.Add("SmallSpear");wanted.Add("SpearRag");wanted.Add("JetFishEyeA");wanted.Add("tinyStar");wanted.Add("DangleFruit0A");wanted.Add("DangleFruit0B");wanted.Add("Circle20");wanted.Add("Futile_White");
        }
        else if(t.Equals("NeuronSpawner",StringComparison.OrdinalIgnoreCase))
        {
            wanted.Add("Futile_White");wanted.Add("JetFishEyeA");wanted.Add("JetFishEyeB");wanted.Add("deerEyeA2");
        }
        else if(t.Equals("VoidSpawnEgg",StringComparison.OrdinalIgnoreCase))wanted.Add("Futile_White");
        else if(t.Equals("Vine",StringComparison.OrdinalIgnoreCase)){wanted.Add("Leaf0");wanted.Add("Leaf1");wanted.Add("Leaf2");wanted.Add("Leaf3");wanted.Add("Leaf4");}
        else if(t.Equals("KarmaShrine",StringComparison.OrdinalIgnoreCase))wanted.Add("smallKarma9-9");
        else if(t.Equals("MSArteryPush",StringComparison.OrdinalIgnoreCase))wanted.Add("Circle20");
        else if(t.Equals("SpinToy",StringComparison.OrdinalIgnoreCase)){wanted.Add("LizardLowerTeeth3.2");wanted.Add("Cicada8body");wanted.Add("Futile_White");for(int i=0;i<10;i++)wanted.Add($"BigGlyph{i}");}
        else if(t.Equals("BallToy",StringComparison.OrdinalIgnoreCase)){wanted.Add("Futile_White");}
        else if(t.Equals("SoftToy",StringComparison.OrdinalIgnoreCase)){wanted.Add("Futile_White");}
        else if(t.Equals("WeirdToy",StringComparison.OrdinalIgnoreCase)){wanted.Add("Futile_White");wanted.Add("SmallSpear");}
        else if(t.Equals("PrinceBulb",StringComparison.OrdinalIgnoreCase)){wanted.Add("Futile_White");}
        else if(t.Equals("DaemonClaw",StringComparison.OrdinalIgnoreCase)){wanted.Add("Futile_White");wanted.Add("Circle20");wanted.Add("pixel");wanted.Add("Cicada5body");wanted.Add("SpiderLeg1B");wanted.Add("SpiderLeg2B");for(int i=0;i<6;i++)wanted.Add($"RootBall{i}");}
        else if(t.Equals("DaemonEye",StringComparison.OrdinalIgnoreCase)||t.Equals("DaemonCrown",StringComparison.OrdinalIgnoreCase)||t.StartsWith("ARZapper",StringComparison.OrdinalIgnoreCase)){wanted.Add("Futile_White");}
        else if(t.Equals("PearlReader",StringComparison.OrdinalIgnoreCase)){wanted.Add("Futile_White");wanted.Add("Circle20");wanted.Add("pixel");wanted.Add("mouseHeadUp");}
    }

    private void GameplayDocumentAtlasNames(LevelDocument doc,IntegratedDevToolsState state,HashSet<string> wanted)
    {
        if(doc==null||wanted==null)return;
        // Match what a normal controlled Slugcat actually sees through ShortcutGraphics.Draw().
        // Normal entrances are always visible, but MSC CreatureHole / NPCTransportation /
        // RegionTransportation symbols are explicitly hidden unless the controlled creature's
        // template advertises the matching transport ability. Slugcat has none of those flags.
        // RoomExit then chooses Dots/Shelter/AShelter/Gate from the resolved world destination.
        wanted.Add("ShortcutArrow");
        wanted.Add("ShortcutDots");wanted.Add("ShortcutShelter");wanted.Add("ShortcutAShelter");wanted.Add("ShortcutGate");
        if(!GameplayRoomRequiresDeathFall(doc,state))return;
        // DeathFallGraphic.InitiateSprites always has Futile_White as the fallback and substitutes
        // RainMask_<abstractRoom.name> only when that atlas element exists. This is room-owned and
        // must be prepared even when the room contains zero DeathFallFocus placed objects.
        wanted.Add("Futile_White");
        string room=Path.GetFileNameWithoutExtension(doc.FilePath??string.Empty);
        if(!string.IsNullOrWhiteSpace(room))wanted.Add("RainMask_"+room);
    }

    private bool RenderGameplayObject(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,int cam,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        if(o==null||!RainWorldGameplayPlacedObjects.ObjectActiveStandalone(state,o))return false;
        if(o.Type.Equals("VoidSpawnEgg",StringComparison.OrdinalIgnoreCase))return RenderVoidSpawnEggGameplay(cl,doc,state,o,camX,camY,W,H,atmosphere,paletteBytes);
        if(o.Type.Equals("ScavengerOutpost",StringComparison.OrdinalIgnoreCase))return RenderScavengerOutpostGameplay(cl,doc,o,camX,camY,W,H,atmosphere,paletteBytes);
        if(o.Type.Equals("ScavengerTreasury",StringComparison.OrdinalIgnoreCase))return RenderScavengerTreasuryGameplay(cl,doc,o,camX,camY,W,H,paletteBytes);
        if(o.Type.Equals("NeuronSpawner",StringComparison.OrdinalIgnoreCase))return RenderNeuronSpawnerGameplay(cl,doc,state,o,camX,camY,W,H,atmosphere,paletteBytes);
        if(o.Type.Equals("Vine",StringComparison.OrdinalIgnoreCase))return RenderVineGameplay(cl,doc,o,camX,camY,W,H,atmosphere,paletteBytes);
        if(o.Type.Equals("HarmfulSteam",StringComparison.OrdinalIgnoreCase))return RenderHarmfulSteamGameplay(cl,doc,o,camX,camY,W,H,atmosphere,paletteBytes);
        if(o.Type.Equals("MudPit",StringComparison.OrdinalIgnoreCase))return RenderMudPitGameplay(cl,doc,o,camX,camY,W,H,atmosphere,paletteBytes);
        if(o.Type.Equals("MSArteryPush",StringComparison.OrdinalIgnoreCase))return RenderMSArteryPushGameplay(cl,doc,o,camX,camY,W,H,atmosphere,paletteBytes);
        if(o.Type.Equals("KarmaShrine",StringComparison.OrdinalIgnoreCase))return RenderKarmaShrineGameplay(cl,doc,o,camX,camY,W,H,atmosphere,paletteBytes);
        if(IsGameplayWatcherPass2Type(o.Type))return RenderGameplayWatcherPass2(cl,doc,state,o,camX,camY,W,H,atmosphere,paletteBytes);
        return false;
    }

    private VoidEggState GetVoidEggState(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atmosphere)
    {
        if(gameplayVoidEggs.TryGetValue(o,out var st))return st;
        uint seed=unchecked((uint)HashCode.Combine(o.Pos.X,o.Pos.Y,FieldFloat(o,"minRegen",2),FieldFloat(o,"maxRegen",3),FieldFloat(o,"exit",0)))|1u;
        uint dirSeed=seed^0xA511E9B3u;Vector2 dir=GPRnv(ref dirSeed);
        int tx=(int)MathF.Floor(o.Pos.X/20f),ty=(int)MathF.Floor(o.Pos.Y/20f);
        Vector2 place=RainWorldRoomSpace.RuntimeTileInBounds(doc,tx,ty)?RainWorldGameplayPlacedObjects.TileCenter(tx,ty):o.Pos;
        // VoidSpawnEgg ctor creates a normal VoidSpawn and immediately PlaceInRoom()s it at
        // room.MiddleOfTile(worldCoordinate), using one Custom.RNV direction for the body chain.
        var sim=RRNewVoidSim("VoidSpawn",seed,place,dir,false,ObjectRuntimeTime(o,atmosphere));
        sim.Wiggle=0;sim.Conscious=true;
        st=new VoidEggState{Spawn=sim,Pos=o.Pos,LastPos=o.Pos,Rad=15f,LastRad=15f,Holding=true,InEggMode=1f};
        GPBuildVoidAntennae(st,seed);
        gameplayVoidEggs[o]=st;
        StepVoidEggGameplay(o,st,doc,false);
        return st;
    }

    private VoidAntennaState GPNewVoidAntenna(RRVoidSim sim,bool tail,int segs,float conRad,float thickness,float ang,float rigid,int rigidSegments,float forceDirection)
    {
        segs=Math.Max(2,segs);var a=new VoidAntennaState{Tail=tail,ConRad=conRad,Thickness=thickness,Ang=ang,Rigid=rigid,RigidSegments=rigidSegments,ForceDirection=forceDirection,Pos=new Vector2[segs],Last=new Vector2[segs],Vel=new Vector2[segs]};
        Vector2 resetPos=tail?sim.Pos[^1]:sim.Pos[0];Vector2 axis;
        if(tail)axis=sim.Pos.Length>1?SafeNormalize(sim.Pos[^1]-sim.Pos[^2],Vector2.UnitY):Vector2.UnitY;
        else axis=sim.Pos.Length>1?SafeNormalize(sim.Pos[0]-sim.Pos[1],Vector2.UnitY):Vector2.UnitY;
        axis=GPRotateRW(axis,ang);
        for(int i=0;i<segs;i++)a.Pos[i]=a.Last[i]=resetPos+axis*conRad;
        return a;
    }

    private void GPBuildVoidAntennae(VoidEggState st,uint seed)
    {
        var sim=st.Spawn;if(sim==null||sim.Pos.Length<2)return;uint r=seed^0x6C8E9CF5u;float size=sim.Model.Size;
        // VoidSpawnGraphics normal VoidSpawn branch. Keep the constructor's exact distribution/formulas;
        // only the RNG source is deterministic per placed object so preview reloads stay stable.
        float num1=Lerp(size,.5f+.5f*GP01(ref r),GP01(ref r));
        int style=GPRangeInt(ref r,0,3);
        if(style==0)
        {
            st.Antennae.Add(GPNewVoidAntenna(sim,true,GPRangeInt(ref r,3,18),12f*num1,sim.Model.R[^1],0f,.1f*num1,2,2.2f));
        }
        else if(style==1)
        {
            int inner=GPRangeInt(ref r,2,5),count=GPRangeInt(ref r,2,inner);float b=Lerp(Lerp(2f,15f,GP01(ref r))*count,Lerp(8f,70f,GP01(ref r)),GP01(ref r));int segs=GPRangeInt(ref r,3,18);float aa=Lerp(.2f,1f,GP01(ref r));
            for(int i=0;i<count;i++){float t=count<=1?0:i/(float)(count-1);st.Antennae.Add(GPNewVoidAntenna(sim,true,segs,12f*num1*Lerp(aa,1f,MathF.Sin(t*MathF.PI)),sim.Model.R[^1],Lerp(-b,b,t),.1f*num1,2,2.2f));}
        }
        else
        {
            int count=GPRangeInt(ref r,2,6);float rigid=Lerp(.1f,1.8f,GP01(ref r));float b=Lerp(Lerp(2f,15f,GP01(ref r))*count,Lerp(8f,70f,GP01(ref r)),GP01(ref r));int inner=GPRangeInt(ref r,5,8),segs=GPRangeInt(ref r,3,inner),rigSeg=GPRangeInt(ref r,1,segs+1);float force=Lerp(1.5f,7f,GP01(ref r))*rigid/Lerp(1f,rigSeg,.5f),baseLen=Lerp(4f,12f,GP01(ref r))*num1,aa=Lerp(.2f,1f,GP01(ref r));
            for(int i=0;i<count;i++){float t=count<=1?0:i/(float)(count-1);st.Antennae.Add(GPNewVoidAntenna(sim,true,segs,baseLen*Lerp(aa,1f,MathF.Sin(t*MathF.PI)),2f,Lerp(-b,b,t),rigid,rigSeg,force));}
        }
        int frontInner=GPRangeInt(ref r,2,7),frontCount=GPRangeInt(ref r,2,frontInner);int maxSeg=Math.Max(4,(int)GPLerpMapPow(sim.Pos.Length,3f,16f,6f,12f,.5f));int segInner=GPRangeInt(ref r,4,maxSeg),frontSegs=GPRangeInt(ref r,2,segInner),frontRigidSegs=frontSegs;if(GP01(ref r)<.5f)frontRigidSegs=GPRangeInt(ref r,1,frontSegs+1);float con=Lerp(3f,8f,GP01(ref r)),b3=Lerp(12f,50f,MathF.Pow(GP01(ref r),1.5f)),force2=Lerp(2f,7f,GP01(ref r))/Lerp(1f,frontRigidSegs,.5f),rigid2=Lerp(.4f,2.2f,GP01(ref r));
        for(int i=0;i<frontCount;i++){float t=frontCount<=1?0:i/(float)(frontCount-1);st.Antennae.Add(GPNewVoidAntenna(sim,false,frontSegs,con,2f*num1,Lerp(-b3,b3,t),rigid2,frontRigidSegs,force2));}
    }

    private static void GPStepVoidAntenna(VoidAntennaState a,RRVoidSim sim)
    {
        if(a==null||a.Pos.Length<2||sim==null||sim.Pos.Length<2)return;
        for(int i=0;i<a.Pos.Length;i++){a.Last[i]=a.Pos[i];a.Pos[i]+=a.Vel[i];float damp=GPLerpMapPow(a.Vel[i].Length(),.2f*sim.Model.Size,6f*sim.Model.Size,1f,.7f,1f);a.Vel[i]*=damp;}
        for(int i=1;i<a.Pos.Length;i++)
        {
            Vector2 d=a.Pos[i-1]-a.Pos[i];float len=d.Length();if(len<.0001f)continue;Vector2 corr=d/len*((a.ConRad-len)*.5f);a.Pos[i]-=corr;a.Vel[i]-=corr;a.Pos[i-1]+=corr;a.Vel[i-1]+=corr;
        }
        for(int i=2;i<a.Pos.Length;i++){Vector2 d=SafeNormalize(a.Pos[i-2]-a.Pos[i],Vector2.Zero);a.Vel[i]-=d*a.Rigid;a.Vel[i-2]+=d*a.Rigid;}
        Vector2 axis;
        if(a.Tail){a.Pos[0]=sim.Pos[^1];a.Vel[0]=Vector2.Zero;axis=SafeNormalize(sim.Pos[^1]-sim.Pos[^2],Vector2.UnitY);}
        else{axis=SafeNormalize(sim.Pos[0]-sim.Pos[1],Vector2.UnitY);a.Pos[0]=sim.Pos[0]+GPRotateRW(axis,a.Ang)*a.StartLength;a.Vel[0]=Vector2.Zero;}
        axis=GPRotateRW(axis,a.Ang);
        for(int i=1;i<a.Pos.Length&&i<a.RigidSegments;i++)a.Vel[i]+=axis*(a.ForceDirection*GPInverseLerp(a.RigidSegments,1f,i));
    }

    private static void GPConstrainVoidAntennaeToEgg(VoidEggState st)
    {
        if(st==null||!st.Holding)return;
        foreach(var a in st.Antennae)for(int i=0;i<a.Pos.Length;i++)
        {
            float dist=Vector2.Distance(a.Pos[i],st.Pos);if(dist<st.Rad)continue;Vector2 toward=SafeNormalize(st.Pos-a.Pos[i],Vector2.Zero);float delta=st.Rad-dist;a.Vel[i]-=delta*toward;a.Pos[i]-=delta*toward;
        }
    }

    private bool DrawGameplayVoidAntennae(CommandList cl,IntegratedDevToolsState state,VoidEggState st,float inEgg,float voidMelt,float darkness,float camX,float camY,int W,int H,float rain)
    {
        var sim=st?.Spawn;if(sim==null||sim.Pos.Length<2)return false;Vector2 glowPos=new(camX+W*.5f,camY+H*.5f);var cr=RainWorldCreatureRuntime.Active;var player=cr?.Creatures?.FirstOrDefault(x=>x?.Template?.Type=="Slugcat"&&!x.Dead&&x.MainChunk!=null);if(player!=null)glowPos=player.MainChunk.Pos;float hide=state==null?1f:HideVoidAlpha(state,RRMassCenter(sim),"VoidSpawn",false);if(hide<=.001f)return false;
        float mr=.7f+.3f*GPInverseLerp(.1f,.9f,darkness),inner=GPLerpMapPow(darkness,.1f,.9f,.1f,.075f,.5f),mg=Lerp(Lerp(inner,.24f,inEgg),.8f,voidMelt),ts=Math.Clamp((float)sim.Carry,0f,1f);bool drew=false;
        foreach(var a in st.Antennae)
        {
            if(a.Pos.Length<2)continue;var wp=new Vector2[a.Pos.Length*4];var vc=new Vector4[wp.Length];Vector2 seg0=Vector2.Lerp(a.Last[0],a.Pos[0],ts),previous=seg0,guide;
            if(a.Tail){Vector2 secondLast=Vector2.Lerp(sim.Last[^2],sim.Pos[^2],ts);guide=seg0+SafeNormalize(secondLast-seg0,Vector2.UnitY)*(Vector2.Distance(seg0,secondLast)/5f*2f+1f);previous=secondLast;}
            else guide=seg0+SafeNormalize(seg0-Vector2.Lerp(a.Last[1],a.Pos[1],ts),Vector2.UnitY)*(a.ConRad*.3f);
            float prevTh=a.Thickness;
            for(int i=0;i<a.Pos.Length;i++)
            {
                float f=i/(float)(a.Pos.Length-1);Vector2 cur=Vector2.Lerp(a.Last[i],a.Pos[i],ts),normal=SafeNormalize(cur-previous,Vector2.UnitY),perp=new(-normal.Y,normal.X);float d=Vector2.Distance(cur,previous)/5f,th=Lerp(a.Thickness,.5f,MathF.Pow(f,.2f));Vector2 mid=perp*((prevTh+th)*.5f);int k=i*4;wp[k]=guide-mid+normal*d;wp[k+1]=guide+mid+normal*d;wp[k+2]=cur-perp*th-normal*d;wp[k+3]=cur+perp*th-normal*d;for(int q=0;q<4;q++)vc[k+q]=new Vector4(mr,mg,0f,GameplayVoidAlpha(wp[k+q],glowPos,inEgg,hide));guide=cur;previous=cur;prevTh=th;
            }
            var verts=new List<Pass3Vertex>(wp.Length);for(int i=0;i<wp.Length;i++)verts.Add(P3V(wp[i],new Vector2(i%2,(i/2f)/Math.Max(1,a.Pos.Length*2-1)),vc[i],wp[i]/20f,camX,camY,W,H));drew|=DrawPass3Mesh(cl,verts,BuildOutpostLongMeshIndices(a.Pos.Length),37,extraWhiteView,rain,Vector4.Zero,false,W,H,grabOverride:activeCameraBindings?.GrabView);
        }
        return drew;
    }

    private void StepVoidEggGameplay(IntegratedDevToolsState.ObjectInstance o,VoidEggState st,LevelDocument doc,bool allowPlayerPop=true)
    {
        var sim=st?.Spawn;if(sim==null||sim.Pos.Length==0)return;
        // VoidSpawnEgg.Update happens before the spawn's own movement for this local simulation:
        // toggle consciousness/wiggle, apply egg forces, constrain to the authored egg, update the
        // CosmeticSprite position/radius, then let VoidSpawn.Update advance the body chain.
        if(st.Holding)
        {
            sim.Wiggle--;
            if(sim.Wiggle<1){sim.Conscious=!sim.Conscious;sim.Wiggle=RRInt(ref sim.Rng,10,sim.Conscious?80:220);}
            if(sim.Conscious)for(int i=0;i<sim.Pos.Length;i++)sim.Vel[i]+=GPRnv(ref sim.Rng)*RR01(ref sim.Rng);
            st.InEggMode=1f;
        }

        float total=sim.Model.M.Sum();Vector2 massCenter=RRMassCenter(sim);
        Vector2 preferred=Vector2.Lerp(massCenter,o.Pos,.9f);float avg=0f;
        for(int i=0;i<sim.Pos.Length;i++)avg+=(Vector2.Distance(preferred,sim.Pos[i])+sim.Model.R[i])*sim.Model.M[i];
        avg/=Math.Max(.0001f,total);float b=Lerp(total*7f,15f,.65f);float target=avg>=b?Lerp(avg,b,.2f):Lerp(avg,b,.8f);
        if(st.Holding)
        {
            for(int i=0;i<sim.Pos.Length;i++)
            {
                float dst=Math.Max(0f,target-sim.Model.R[i]),dist=Vector2.Distance(sim.Pos[i],preferred);if(dist<dst)continue;
                Vector2 correction=SafeNormalize(preferred-sim.Pos[i],Vector2.Zero)*((dst-dist)*.5f);sim.Vel[i]-=correction;sim.Pos[i]-=correction;
            }
        }
        st.LastPos=st.Pos;massCenter=RRMassCenter(sim);st.Pos=Vector2.Lerp(massCenter,preferred,.5f);st.LastRad=st.Rad;
        if(st.Popping>0f)
        {
            st.Popping=Math.Min(1f,st.Popping+.0333333351f);st.Rad+=3f*MathF.Sin(st.Popping*MathF.PI);
        }
        else
        {
            st.Rad=target;for(int i=0;i<sim.Pos.Length;i++)st.Rad=Math.Max(st.Rad,Vector2.Distance(st.Pos,sim.Pos[i])+sim.Model.R[i]);
            if(allowPlayerPop&&st.Holding)
            {
                var cr=RainWorldCreatureRuntime.Active;if(cr!=null)foreach(var pl in cr.Creatures)
                {
                    if(pl?.Template?.Type!="Slugcat")continue;
                    foreach(var ch in pl.Chunks)if(Vector2.Distance(ch.Pos,st.Pos)<ch.Rad+st.Rad){st.Popping=.01f;st.Holding=false;sim.Conscious=true;break;}
                    if(!st.Holding)break;
                }
            }
        }
        RRStepVoid(sim);
        // VoidSpawn.Update decays inEggMode after VoidSpawnEgg.Update sets it to 1 while held.
        st.InEggMode=Math.Max(0f,st.InEggMode-.0166666675f);
        foreach(var antenna in st.Antennae)GPStepVoidAntenna(antenna,sim);
        GPConstrainVoidAntennaeToEgg(st);
    }

    private static float GameplayVoidAlpha(Vector2 vertex,Vector2 glowPos,float inEgg,float hide)
    {
        // VoidSpawnGraphics.AlphaFromGlowDist with dev-preview glow vision = 1. Normal VoidSpawn
        // uses a 400 -> 50 falloff; egg mode lerps the sine envelope toward the raw inverse lerp.
        float dist=Vector2.Distance(vertex,glowPos),t=GPInverseLerp(400f,50f,dist);
        float a=MathF.Sin(t*MathF.PI);if(inEgg>0f)a=Lerp(a,t,inEgg);return Math.Clamp(a*hide,0f,1f);
    }

    private bool DrawGameplayVoidBody(CommandList cl,IntegratedDevToolsState state,RRVoidSim sim,float inEgg,Vector2 eggCenter,float eggRad,float voidMelt,float darkness,float camX,float camY,int W,int H,float rain)
    {
        if(sim==null||sim.Pos.Length==0)return false;
        Vector2 glowPos=new(camX+W*.5f,camY+H*.5f);var cr=RainWorldCreatureRuntime.Active;
        var player=cr?.Creatures?.FirstOrDefault(x=>x?.Template?.Type=="Slugcat"&&!x.Dead&&x.MainChunk!=null);if(player!=null)glowPos=player.MainChunk.Pos;
        float hide=1f;if(state!=null)hide=HideVoidAlpha(state,RRMassCenter(sim),"VoidSpawn",false);if(hide<=.001f)return false;
        float mr=.7f+.3f*GPInverseLerp(.1f,.9f,darkness);
        float inner=GPLerpMapPow(darkness,.1f,.9f,.1f,.075f,.5f);float mg=Lerp(Lerp(inner,.24f,inEgg),.8f,voidMelt);
        var verts=new List<Pass3Vertex>(sim.Pos.Length*4);var inds=new List<ushort>(sim.Pos.Length*6);
        float ts=Math.Clamp((float)sim.Carry,0f,1f);Vector2 P(int i)=>Vector2.Lerp(sim.Last[i],sim.Pos[i],ts);
        Vector2 p0=P(0),baseDir=sim.Pos.Length>1?SafeNormalize(p0-P(1),Vector2.UnitX):Vector2.UnitX;
        Vector2 prev=p0+baseDir*sim.Model.R[0];float prevR=sim.Model.R[0]/2f;
        for(int i=0;i<sim.Pos.Length;i++)
        {
            Vector2 q=P(i),d=SafeNormalize(q-prev,baseDir),n=new(-d.Y,d.X);float step=Vector2.Distance(q,prev)/5f,w=(prevR+sim.Model.R[i])*.5f,f=i/(float)Math.Max(1,sim.Pos.Length-1);
            Vector2 a=prev-n*w+d*step,bp=prev+n*w+d*step,cc=q-n*sim.Model.R[i]-d*step,dd=q+n*sim.Model.R[i]-d*step;
            ushort k=(ushort)verts.Count;
            Vector4 C(Vector2 v)=>new(mr,mg,0f,GameplayVoidAlpha(v,glowPos,inEgg,hide));
            verts.Add(P3V(a,new(0,f),C(a),a/20f,camX,camY,W,H));verts.Add(P3V(bp,new(1,f),C(bp),bp/20f,camX,camY,W,H));verts.Add(P3V(cc,new(0,f),C(cc),cc/20f,camX,camY,W,H));verts.Add(P3V(dd,new(1,f),C(dd),dd/20f,camX,camY,W,H));
            inds.Add(k);inds.Add((ushort)(k+1));inds.Add((ushort)(k+2));inds.Add((ushort)(k+1));inds.Add((ushort)(k+3));inds.Add((ushort)(k+2));prev=q;prevR=sim.Model.R[i];
        }
        bool drew=DrawPass3Mesh(cl,verts,inds,37,extraWhiteView,rain,Vector4.Zero,false,W,H,grabOverride:activeCameraBindings?.GrabView);
        float total=sim.Model.M.Sum();Vector2 bodyCenter=Vector2.Lerp(P(0),eggCenter,Math.Clamp(inEgg,0f,1f));
        float alpha=GameplayVoidAlpha(bodyCenter,glowPos,inEgg,hide);
        Vector4 gold=new(.529f,.365f,.184f,1f);float scale=2.8f*total*Lerp(.6f,1f,darkness);if(inEgg>.9f)scale=Lerp(scale,eggRad/4f,GPInverseLerp(.9f,1f,inEgg));
        RenderExplicitLight(cl,bodyCenter,Math.Max(12f,scale*8f),gold,alpha*Lerp(Lerp(.1f,.4f,darkness*darkness),1f,voidMelt*.5f),camX,camY,W,H,false);
        if(voidMelt<=.0001f)RenderExplicitLight(cl,bodyCenter,Math.Max(20f,6f*total*8f),gold,MathF.Pow(alpha,.6f)*GPLerpMapPow(darkness,.1f,.9f,.3f,1f,1.5f)*.35f,camX,camY,W,H,false);
        return drew;
    }

    private bool RenderVoidSpawnEggGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        var st=GetVoidEggState(doc,o,atmosphere);double now=ObjectRuntimeTime(o,atmosphere);RRAdvanceVoid(st.Spawn,now,()=>StepVoidEggGameplay(o,st,doc,true));if(st.Popping>=1f)return false;
        float rain=ObjectShaderTime(o,atmosphere),darkness=Math.Clamp(1f-PalettePixel(paletteBytes,30,7).X,0f,1f);
        float voidMelt=0f;if(state?.Effects!=null){var fx=ReferenceEquals(IntegratedDevToolsRuntime.State,state)?IntegratedDevToolsRuntime.GetEffect("VoidMelt"):state.Effects.FirstOrDefault(e=>e!=null&&e.Type.Equals("VoidMelt",StringComparison.OrdinalIgnoreCase));if(fx!=null)voidMelt=Math.Clamp(fx.Amount,0f,1f);}
        float interp=Math.Clamp((float)st.Spawn.Carry,0f,1f),eggRad=Lerp(st.LastRad,st.Rad,interp);Vector2 eggPos=Vector2.Lerp(st.LastPos,st.Pos,interp);
        bool drew=DrawGameplayVoidBody(cl,state,st.Spawn,st.InEggMode,eggPos,eggRad,voidMelt,darkness,camX,camY,W,H,rain);
        drew|=DrawGameplayVoidAntennae(cl,state,st,st.InEggMode,voidMelt,darkness,camX,camY,W,H,rain);
        float ts=interp,rad=eggRad;Vector2 pos=eggPos;
        // VoidSpawnEgg.DrawSprites literal VectorCircleFadable contract:
        // color.r = 4/255 (normal VoidSpawn), color.g = 0, color.b = AlphaFromGlowDist *
        // Lerp(.9,.4,darkness) * (1-popping), sprite alpha = 1/rad (encoded as color.a).
        Vector2 glow=new(camX+W*.5f,camY+H*.5f);var cr=RainWorldCreatureRuntime.Active;var pl=cr?.Creatures?.FirstOrDefault(x=>x?.Template?.Type=="Slugcat"&&!x.Dead&&x.MainChunk!=null);if(pl!=null)glow=pl.MainChunk.Pos;
        float hide=state==null?1f:HideVoidAlpha(state,pos,"VoidSpawn",false);float shellA=GameplayVoidAlpha(pos,glow,st.InEggMode,hide)*Lerp(.9f,.4f,darkness)*(1f-st.Popping);
        Vector4 edge=new(4f/255f,0f,Math.Clamp(shellA,0f,1f),Math.Clamp(1f/Math.Max(.001f,rad),0f,1f));
        drew|=DrawPass3Quad(cl,pos,rad*2f,rad*2f,0,edge,29,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false);
        RuntimeObjectLog.WriteOnce("RENDER","VoidSpawnEgg",o.DataClass,o.Representation,"Rain World 1.11.8 VoidSpawnEgg + VoidSpawn local runtime: exact GenerateBody radii/mass/swim-speed RNG contract, tile-center PlaceInRoom body chain, 40Hz egg consciousness wiggle, body physics/Normal connections, authored enclosure, pop collision, VoidSpawnBody GrabPass and literal VectorCircleFadable shell; story consume/exit behavior remains session/world-owned");
        return drew;
    }

    private static float GameplayGroundedSpearRotation(int signature,int ordinal,Vector2 pos)
    {
        // Spear.Update uses the global Unity RNG only when the realized free spear actually lands.
        // Keep that later RNG event separate from the constructor RNG streams that decide spawn
        // count/tile/type, while matching the exact grounded angle range: [-50,+50] + 180 degrees.
        uint rr=unchecked((uint)HashCode.Combine(signature,ordinal,(int)MathF.Round(pos.X*10f),(int)MathF.Round(pos.Y*10f),0x53504541))|1u;
        return Lerp(-50f,50f,GP01(ref rr))+180f;
    }

    private OutpostState GetOutpostState(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o)
    {
        int sig=HashCode.Combine((int)o.Pos.X,(int)o.Pos.Y,(int)o.Handle.X,(int)o.Handle.Y,(int)(FieldFloat(o,"direction")*10000),FieldFloat(o,"skullSeed"),FieldFloat(o,"pearlsSeed"));
        if(gameplayOutposts.TryGetValue(o,out var cached)&&cached.Signature==sig)return cached;
        var st=new OutpostState{Signature=sig};
        st.AntlerFlip=Lerp(-.8f,.8f,Math.Clamp(FieldFloat(o,"direction",.5f),0,1));
        st.SkullKind=Math.Clamp((int)MathF.Round(MathF.Abs(st.AntlerFlip)*4f)+1,1,4);
        Vector2 h=o.Handle,hdir=h.LengthSquared()>.001f?Vector2.Normalize(h):Vector2.UnitY;

        // ScavengerOutpost saves UnityEngine.Random.state, InitState(skullSeed), constructs
        // DeerGraphics.Antlers(70,.7), then rolls paintJob. Use one deterministic stream in that order.
        uint skullR=unchecked((uint)((int)FieldFloat(o,"skullSeed",0)+0x6D2B79F5))|1u;
        st.Antlers=BuildOutpostAntlers(70f,.7f,ref skullR);
        st.AntlerPos=o.Pos+h+hdir*st.Antlers.Rad;
        st.PaintJob=GP01(ref skullR)<.5f;

        // PearlString ctor uses a second InitState(pearlsSeed) stream and attaches each chain to
        // a real generated Antlers.Part endpoint on either mirrored antler.
        uint pearlR=(unchecked((uint)(int)FieldFloat(o,"pearlsSeed",0))+0x9E3779B9u)|1u;
        int strings=GPRangeInt(ref pearlR,5,15);
        for(int si=0;si<strings;si++)
        {
            float length=20f+Lerp(20f,150f,GP01(ref pearlR))*GPLerpMap(strings,5f,15f,1f,.1f);
            int partIndex=st.Antlers.Parts.Length==0?0:GPRangeInt(ref pearlR,0,st.Antlers.Parts.Length);
            int side=GP01(ref pearlR)<.5f?-1:1;
            var ps=new OutpostPearlString();
            if(st.Antlers.Parts.Length>0)
            {
                var part=st.Antlers.Parts[partIndex];
                ps.Attached=TransformOutpostAntler(st.Antlers,part.GetTransformedPos(part.Positions.Length-1,side),st.AntlerPos,RwVecToDeg(st.AntlerPos-o.Pos),side,st.AntlerFlip);
            }
            else ps.Attached=st.AntlerPos;
            float conn=Lerp(40f,70f,GP01(ref pearlR)),sum=0f;Vector2 pp=ps.Attached;
            for(int i=0;(float)i<length;i++)
            {
                if(GP01(ref pearlR)<.5f||i==1)conn=Lerp(5f,40f,GP01(ref pearlR));
                sum+=conn;pp.Y-=conn;ps.Pearls.Add(new GPBody{Pos=pp,Last=pp,Vel=Vector2.Zero,Rad=5f,Mass=.07f});ps.ConnectionRads.Add(conn);ps.ActiveConnections.Add(true);if(sum>length)break;
            }
            st.Strings.Add(ps);
        }

        // firstTimeRealized property spears are global-Random owned, not skullSeed/pearlsSeed owned.
        // Keep a stable room/object stream for preview while preserving Random.Range(12,24) inclusive-loop count.
        uint propR=unchecked((uint)HashCode.Combine(sig,RainWorldRoomSpace.RuntimeWidth(doc),RainWorldRoomSpace.RuntimeHeight(doc)))|1u;
        var floors=GameplayOutpostFloorTiles(doc,o.Pos,RainWorldGameplayPlacedObjects.Radius(o));
        int props=GPRangeInt(ref propR,12,24)+1;
        for(int i=0;i<props&&floors.Count>0;i++)
        {
            Vector2 p=floors[GPRangeInt(ref propR,0,floors.Count)];
            // Spawned outpost spears are ordinary free Spear objects. After gravity makes a free,
            // spinning spear contact the floor, Spear.Update stops it and sets
            // rotation = DegToVec(Lerp(-50,50,Random.value)+180). BodyChunk radius is 5, so a
            // spear resting on the floor sits 5 px below the center of the open floor tile.
            // The landing RNG is intentionally separate from propR: in vanilla it happens later,
            // after the outpost constructor has already selected all property tiles.
            float groundedRot=GameplayGroundedSpearRotation(sig,i,p);
            st.PropertySpears.Add(new TreasuryItem{Pos=p-new Vector2(0,5f),Type="Spear",Rotation=groundedRot});
        }
        gameplayOutposts[o]=st;return st;
    }

    private GPOutpostAntlers BuildOutpostAntlers(float rad,float thickness,ref uint r)
    {
        var ant=new GPOutpostAntlers{Rad=rad,Thickness=thickness};
        var vals=NewOutpostGenerateValues(rad,ref r);var parts=new List<GPOutpostAntlerPart>();
        float ang=Lerp(10f,45f,GP01(ref r));Vector2 goal2=GPDegToVec(ang)*rad;
        Vector3 init=GPSafeNormalize3(new Vector3(Lerp(.4f,1f,GP01(ref r)),1f,Lerp(-1f,1f,GP01(ref r))),Vector3.UnitY);
        var spine=GenerateOutpostAntlerPart(ant,true,5f,null,new Vector3(0,-rad,0),new Vector3(goal2.X,goal2.Y,0),init,vals,ref r);
        if(spine==null){ant.Parts=Array.Empty<GPOutpostAntlerPart>();return ant;}
        vals.GoalTend=Lerp(vals.GoalTend,.2f,.5f);parts.Add(spine);int total=spine.Positions.Length;
        const int goals=30;var target=new Vector3[goals];Vector3 v=GPOnUnitSphere(ref r);
        for(int i=0;i<goals;i++){target[i]=v;v=GPSafeNormalize3(-v+GPOnUnitSphere(ref r),Vector3.UnitY);if(target[i].X<0)target[i].X*=-1;}
        target[0].Z-=1;target[0]=GPSafeNormalize3(target[0],Vector3.UnitY);target[1].Z+=1;target[1]=GPSafeNormalize3(target[1],Vector3.UnitY);
        for(int gi=0;gi<goals&&total<80;gi++)
        {
            target[gi]*=rad*Lerp(.2f,2f,MathF.Pow(GP01(ref r),.45f));float best=float.MaxValue;int bestSeg=0,bestPart=0;
            for(int pi=0;pi<parts.Count;pi++)for(int si=0;si<parts[pi].Positions.Length-1;si++)
            {
                float dist=Vector3.Distance(parts[pi].Positions[si],target[gi]);
                float score=Lerp(dist,parts[pi].Positions[si].Y+rad,GPInverseLerp(0,rad*2.5f,dist)*.15f)*(2f-MathF.Pow(MathF.Sin(MathF.Pow(si/(float)Math.Max(1,parts[pi].Positions.Length-2),1f)*MathF.PI),.5f));
                if(score<best){best=score;bestSeg=si;bestPart=pi;}
            }
            int branch=Math.Max(1,bestSeg-(int)MathF.Floor(Vector3.Distance(parts[bestPart].Positions[bestSeg],target[gi])/30f));
            parts[bestPart].LastBranchingSegment=branch;Vector3 start=parts[bestPart].Positions[branch];Vector3 idir=GPSafeNormalize3(start-parts[bestPart].Positions[branch-1],Vector3.UnitY);
            var child=GenerateOutpostAntlerPart(ant,false,parts[bestPart].Rads[branch],parts[bestPart].Positions[branch-1],start,target[gi],idir,vals,ref r);
            if(child!=null){parts.Add(child);total+=child.Positions.Length;}
        }
        ant.Parts=parts.ToArray();foreach(var p in ant.Parts)GenerateOutpostAntlerInds(p,rad,ref r);return ant;
    }

    private GPOutpostGenerateValues NewOutpostGenerateValues(float rad,ref uint r)
    {
        return new GPOutpostGenerateValues{
            AttractRad=rad*Lerp(.7f,1f,GP01(ref r)),CircumferenceTend=Lerp(0,.01f,GP01(ref r)),GoalTend=Lerp(0,.02f,GP01(ref r)),RandomTend=Lerp(.1f,.4f,GP01(ref r)),
            CircumferenceTendChange=Lerp(-1f,1f,GP01(ref r))*.01f*.5f,GoalTendChange=Lerp(-1f,1f,GP01(ref r))*.02f*.5f,RandomTendChange=Lerp(-1f,1f,GP01(ref r))*.1f*.5f};
    }

    private GPOutpostAntlerPart GenerateOutpostAntlerPart(GPOutpostAntlers ant,bool spine,float startRad,Vector3? beforeStart,Vector3 start,Vector3 goal,Vector3 initDir,GPOutpostGenerateValues vals,ref uint r)
    {
        var pos=new List<Vector3>();var radii=new List<float>();if(beforeStart.HasValue){pos.Add(beforeStart.Value);radii.Add(startRad*.5f);}
        Vector3 a=start,dir=initDir;float circum=vals.CircumferenceTend,attract=vals.AttractRad,goalT=vals.GoalTend,randomT=vals.RandomTend;const float step=10f;
        int count=(int)MathF.Floor(Vector3.Distance(start,goal)/step);if(count<=2)return null;
        for(int i=0;i<count;i++)
        {
            float f=i/(float)(count-1);pos.Add(a);
            float rr=Lerp(Lerp(startRad,1.2f,MathF.Pow(f,.5f)),GPLerpMap(Vector3.Distance(a,new Vector3(0,ant.Rad*-.5f,0)),0,ant.Rad*1.5f,6f,1.2f),.5f);radii.Add(rr);
            a+=dir*step;if(spine)a.Z-=11f*MathF.Sin(i/(float)(count-1)*MathF.PI);if(a.X<15f)a.X=15f;a=Vector3.Lerp(a,goal,MathF.Pow(f,4f));
            Vector3 nd=dir+GPOnUnitSphere(ref r)*randomT+GPSafeNormalize3(a,Vector3.Zero)*((attract-a.Length())*(a.Length()>ant.Rad?Math.Max(circum,.2f):circum))+GPSafeNormalize3(goal-a,Vector3.Zero)*goalT;
            dir=GPSafeNormalize3(nd,dir);circum=Math.Clamp(circum+vals.CircumferenceTendChange,0,.5f);goalT=Math.Clamp(goalT+vals.GoalTendChange,0,.5f);randomT=Math.Clamp(randomT+vals.RandomTendChange,0,.5f);
        }
        Vector3 last=pos[^1],prev=pos[^2];Vector3 inserted=Vector3.Lerp(Vector3.Lerp(last,prev,.75f),last-GPSafeNormalize3(last-prev,Vector3.UnitY)*3f,1f);pos.Insert(pos.Count-1,inserted);
        radii.Insert(radii.Count-1,Lerp(startRad,GPLerpMap(Vector3.Distance(goal,new Vector3(0,ant.Rad*-.5f,0)),0,ant.Rad*1.5f,7f,4f),.5f));radii[^1]*=.15f;
        return new GPOutpostAntlerPart{Positions=pos.ToArray(),Rads=radii.ToArray()};
    }

    private void GenerateOutpostAntlerInds(GPOutpostAntlerPart part,float rad,ref uint r)
    {
        part.IndPos=new Vector3[2,part.Positions.Length];for(int side=0;side<2;side++)
        {
            Vector3 v=GPOnUnitSphere(ref r)*(11f*MathF.Pow(GP01(ref r),.75f));
            for(int i=part.LastBranchingSegment+2;i<part.Positions.Length;i++){part.IndPos[side,i]+=v;v=v*1.1f+GPOnUnitSphere(ref r)*(2f*GP01(ref r));}
        }
    }

    private static Vector2 TransformOutpostAntler(GPOutpostAntlers ant,Vector3 p,Vector2 antlerPos,float rotation,float flip,float deerFaceDir)
    {
        float deg=Lerp(-116.999992f,116.999992f,GPInverseLerp(-1.3f,1.3f,deerFaceDir));p.X*=flip;Vector2 xz=GPRotateRW(new Vector2(p.X,p.Z),deg);return GPRotateRW(new Vector2(xz.X,p.Y),rotation)+antlerPos;
    }

    private static List<ushort> BuildOutpostLongMeshIndices(int segments)
    {
        var inds=new List<ushort>(Math.Max(0,(segments-1)*12+6));
        if(segments<=0)return inds;
        for(int seg=0;seg<segments-1;seg++)
        {
            int n=seg*4;
            for(int j=0;j<4;j++){inds.Add((ushort)(n+j));inds.Add((ushort)(n+j+1));inds.Add((ushort)(n+j+2));}
        }
        int last=(segments-1)*4;inds.Add((ushort)last);inds.Add((ushort)(last+1));inds.Add((ushort)(last+2));
        inds.Add((ushort)(last+1));inds.Add((ushort)(last+2));inds.Add((ushort)(last+3));
        return inds;
    }

    private Vector2[] BuildOutpostAntlerWorldVerts(OutpostState st,Vector2 headPos,GPOutpostAntlerPart part,int sideIndex)
    {
        int segments=part?.Positions?.Length??0;if(segments<=0)return Array.Empty<Vector2>();
        float flip=sideIndex==0?-1f:1f,rotation=RwVecToDeg(st.AntlerPos-headPos);
        var verts=new Vector2[segments*4];
        Vector2 prev=TransformOutpostAntler(st.Antlers,part.GetTransformedPos(0,flip),st.AntlerPos,rotation,flip,st.AntlerFlip);float prevRad=.2f;
        for(int pos=0;pos<segments;pos++)
        {
            Vector2 cur=TransformOutpostAntler(st.Antlers,part.GetTransformedPos(pos,flip),st.AntlerPos,rotation,flip,st.AntlerFlip);
            Vector2 dir=SafeNormalize(cur-prev,Vector2.Zero),perp=new(-dir.Y,dir.X);float shorten=Vector2.Distance(cur,prev)/5f;
            Vector2 pwidth=perp*((prevRad+part.Rads[pos])*.5f*st.Antlers.Thickness),cwidth=perp*(part.Rads[pos]*st.Antlers.Thickness);
            int v=pos*4;verts[v]=prev-pwidth+dir*shorten;verts[v+1]=prev+pwidth+dir*shorten;verts[v+2]=cur-cwidth-dir*shorten;verts[v+3]=cur+cwidth-dir*shorten;
            prevRad=part.Rads[pos];prev=cur;
        }
        return verts;
    }

    private void DrawOutpostAntlerSide(CommandList cl,OutpostState st,Vector2 headPos,int sideIndex,Vector4 bone,Vector4 red,float camX,float camY,int W,int H)
    {
        if(st.Antlers?.Parts==null)return;
        foreach(var part in st.Antlers.Parts)
        {
            var world=BuildOutpostAntlerWorldVerts(st,headPos,part,sideIndex);int segments=part?.Positions?.Length??0;if(world.Length==0||segments<=0)continue;
            var inds=BuildOutpostLongMeshIndices(segments);
            var cv=new List<ColorVertex>(world.Length);foreach(var q in world)cv.Add(new ColorVertex(ToClip(q,camX,camY,W,H),bone));DrawShapes(cl,cv,inds);
            // DeerGraphics.Antlers uses TriangleMesh.MakeLongMesh(segments,false,false). Its UVs are
            // x=0/1 alternating and y=(vertex/2)/((segments-1)*2+1). ScavengerOutpost applies
            // Futile/OutPostAntler only to the second copy of this exact mesh.
            float inv=1f/Math.Max(1,(segments-1)*2+1);var pv=new List<Pass3Vertex>(world.Length);
            for(int vi=0;vi<world.Length;vi++)pv.Add(P3V(world[vi],new Vector2((vi&1)==0?0f:1f,(vi/2)*inv),red,world[vi]/20f,camX,camY,W,H));
            DrawPass3Mesh(cl,pv,inds,36,extraWhiteView,0,Vector4.Zero,false,W,H);
        }
    }

    private static void StepOutpostPearlBodyTerrain(GPBody p,LevelDocument doc)
    {
        p.Last=p.Pos;p.Vel.Y-=.9f;p.Vel*=.999f;p.Pos+=p.Vel;if(doc==null)return;
        float w=RainWorldRoomSpace.RuntimeWidth(doc)*20f,h=RainWorldRoomSpace.RuntimeHeight(doc)*20f;p.Pos.X=Math.Clamp(p.Pos.X,p.Rad,Math.Max(p.Rad,w-p.Rad));p.Pos.Y=Math.Clamp(p.Pos.Y,p.Rad,Math.Max(p.Rad,h-p.Rad));
        int tx=(int)MathF.Floor(p.Pos.X/20f),ty=(int)MathF.Floor((p.Pos.Y-p.Rad)/20f);
        if(RainWorldGameplayPlacedObjects.Solid(doc,tx,ty)){p.Pos.Y=(ty+1)*20f+p.Rad;if(p.Vel.Y<0)p.Vel.Y=-p.Vel.Y*.4f;p.Vel.X*=.4f;}
    }

    private static void ConstrainOutpostPearlPair(GPBody a,GPBody b,float rad)
    {
        Vector2 delta=b.Pos-a.Pos;float dist=delta.Length();if(dist<=rad||dist<.0001f)return;Vector2 corr=delta/dist*((rad-dist)*.5f);b.Pos+=corr;b.Vel+=corr;a.Pos-=corr;a.Vel-=corr;
    }

    private static void AttachOutpostPearlString(OutpostPearlString ps)
    {
        if(ps.Pearls.Count==0||ps.ActiveConnections.Count==0||!ps.ActiveConnections[0])return;var p=ps.Pearls[0];Vector2 d=p.Pos-ps.Attached;float dist=d.Length();if(dist<.0001f)return;Vector2 corr=d/dist*(ps.ConnectionRads[0]-dist);p.Pos+=corr;p.Vel+=corr;
    }

    private void StepOutpostPearlStrings(OutpostState st,LevelDocument doc)
    {
        foreach(var ps in st.Strings)
        {
            foreach(var pearl in ps.Pearls)StepOutpostPearlBodyTerrain(pearl,doc);
            for(int i=1;i<ps.Pearls.Count;i++)if(ps.ActiveConnections[i]&&ps.ActiveConnections[i-1])ConstrainOutpostPearlPair(ps.Pearls[i-1],ps.Pearls[i],ps.ConnectionRads[i]);
            AttachOutpostPearlString(ps);
            for(int i=ps.Pearls.Count-2;i>=0;i--)if(ps.ActiveConnections[i]&&ps.ActiveConnections[i+1])ConstrainOutpostPearlPair(ps.Pearls[i+1],ps.Pearls[i],ps.ConnectionRads[i]);
            AttachOutpostPearlString(ps);
        }
    }

    private bool RenderScavengerOutpostGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        var st=GetOutpostState(doc,o);double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now;double dt=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;st.Carry+=dt*40;int steps=Math.Min(10,(int)st.Carry);st.Carry-=steps;for(int i=0;i<steps;i++)StepOutpostPearlStrings(st,doc);
        Vector4 black=PalettePixel(paletteBytes,2,7);black.W=1;float dark=Math.Clamp(1f-PalettePixel(paletteBytes,30,7).X,0f,1f);
        Vector4 bone=Lerp(black,new Vector4(.9f,.9f,.8f,1),Lerp(.9f,.2f,dark));Vector4 red=Lerp(black,Lerp(bone,new Vector4(1,0,0,1),.9f),Lerp(.5f,.15f,dark));
        Vector2 h=o.Handle,dir=h.LengthSquared()>.001f?Vector2.Normalize(h):Vector2.UnitY,perp=new(-dir.Y,dir.X);
        int backSide=st.AntlerFlip<0f?0:1,frontSide=1-backSide;
        // ScavengerOutpost.AddToContainer: one mirrored antler side + detail behind the pole, then
        // pole, then the other side + detail, then the three skull layers.
        DrawOutpostAntlerSide(cl,st,o.Pos,backSide,bone,red,camX,camY,W,H);
        // ScavengerOutpost PoleSprite is a centered Futile_White: scaleX=.5 (8 px),
        // scaleY=handle.magnitude*2/16 (2*handle length), JaggedSquare, alpha=0.
        // It therefore spans roughly placedObj.pos-handle -> placedObj.pos+handle; it is not a
        // one-sided rectangle from the object to the handle like the old preview approximation.
        if(h.LengthSquared()>.0001f)
            DrawPass3Quad(cl,o.Pos,8f,h.Length()*2f,RwVecToDeg(dir),new Vector4(black.X,black.Y,black.Z,0f),21,extraWhiteView,0,Vector4.Zero,camX,camY,W,H,false);
        DrawOutpostAntlerSide(cl,st,o.Pos,frontSide,bone,red,camX,camY,W,H);
        Vector2 skull=o.Pos+h;float rot=RwVecToDeg(dir)+st.SkullKind*2.5f*MathF.Sign(st.AntlerFlip);float sx=-MathF.Sign(st.AntlerFlip);
        Vector4 skull0=Lerp(Lerp(bone,new Vector4(.6f,.5f,.1f,1),.3f),black,Lerp(.6f,1f,dark));
        for(int p=0;p<3;p++){int variant=(!st.PaintJob||p!=2?1:2)+p;DrawFutileSprite(cl,$"skull{st.SkullKind}_{variant}",skull,sx,1,rot,p==0?skull0:(p==1?bone:red),.5f,.85f,camX,camY,W,H);}
        // PearlString draws black pixel connections in Items; each node is a realized Misc DataPearl.
        Vector4 pearlBody=Lerp(new Vector4(.7f,.7f,.7f,1),Vector4.One,.08f),pearlStar=Lerp(pearlBody*1.3f,Vector4.One,.5f);pearlStar.W=1;
        foreach(var ps in st.Strings)
        {
            Vector2 prev=ps.Attached;bool visible=true;for(int i=0;i<ps.Pearls.Count;i++)
            {
                if(i>=ps.ActiveConnections.Count||!ps.ActiveConnections[i]){visible=false;continue;}var pearl=ps.Pearls[i];if(visible)DrawGameplayLine(cl,prev,pearl.Pos,1f,black,camX,camY,W,H);
                DrawConsumableSprite(cl,"JetFishEyeA",pearl.Pos,1,1,0,pearlBody,.5f,.5f,camX,camY,W,H);DrawFutileSprite(cl,"tinyStar",pearl.Pos+new Vector2(-.5f,1.5f),1,1,0,pearlStar,.5f,.5f,camX,camY,W,H);prev=pearl.Pos;
            }
        }
        foreach(var p in st.PropertySpears)DrawConsumableSprite(cl,"SmallSpear",p.Pos,1,1,p.Rotation,black,.5f,.5f,camX,camY,W,H);
        RuntimeObjectLog.WriteOnce("RENDER","ScavengerOutpost",o.DataClass,o.Representation,"1.11.8 local outpost: ScavengerOutpostData defaults/order; DeerGraphics.Antlers generation + exact MakeLongMesh vertex/UV topology + OutPostAntler shader; Midground side/pole/skull ordering; seeded PearlString constraints with visible Misc DataPearls; accessible-floor property spears with vanilla grounded Spear angle/5px floor settle; world AI/social/reputation remains external");return true;
    }

    private TreasuryState GetTreasuryState(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o)
    {
        int sig=HashCode.Combine((int)o.Pos.X,(int)o.Pos.Y,(int)o.Handle.X,(int)o.Handle.Y,RainWorldRoomSpace.RuntimeWidth(doc),RainWorldRoomSpace.RuntimeHeight(doc));if(gameplayTreasuries.TryGetValue(o,out var st)&&st.Signature==sig)return st;st=new TreasuryState{Signature=sig};uint r=unchecked((uint)sig)|1;float rad=RainWorldGameplayPlacedObjects.Radius(o);var floors=GameplayFloorTiles(doc,o.Pos,rad);
        string roomStem=string.IsNullOrEmpty(doc?.FilePath)?"":Path.GetFileNameWithoutExtension(doc.FilePath);string region=roomStem;int us=region.IndexOf('_');if(us>0)region=region.Substring(0,us);bool denseLanterns=region.Equals("SH",StringComparison.OrdinalIgnoreCase)||region.Equals("SB",StringComparison.OrdinalIgnoreCase);float lanternChance=denseLanterns?.2f:.05f;
        int floorOrdinal=0;
        foreach(Vector2 p in floors)
        {
            // Constructor uses sequential independent Random.value calls; do not collapse these into one roll.
            float chance=GPInverseLerp(rad,rad/5f,Vector2.Distance(p,o.Pos));if(GP01(ref r)>=chance)continue;var it=new TreasuryItem{Pos=p,Rotation=0};if(GP01(ref r)<.1f)it.Type="Pearl";else if(GP01(ref r)<.142857149f)it.Type="Bomb";else if(GP01(ref r)<lanternChance)it.Type="Lantern";else
            {
                it.Type="Spear";it.Explosive=GP01(ref r)<.75f;/* No StoryGameSession in standalone => num2/num3 stay 0 exactly. */
                // Treasury creates ordinary AbstractSpears on valid floor tiles. Once realized they
                // fall as free weapons; on ground contact Spear.Update fixes their angle to
                // Lerp(-50,50,Random.value)+180 rather than leaving an arbitrary 0..360 rotation.
                // Landing happens after constructor spawning, so do not consume the constructor RNG here.
                it.Rotation=GameplayGroundedSpearRotation(sig,floorOrdinal,p);
                it.Pos-=new Vector2(0,5f); // Spear BodyChunk radius 5 resting on the floor.
            }st.Items.Add(it);floorOrdinal++;
        }
        gameplayTreasuries[o]=st;return st;
    }

    private bool RenderScavengerTreasuryGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,byte[] paletteBytes)
    {
        var st=GetTreasuryState(doc,o);Vector4 black=PalettePixel(paletteBytes,2,7);black.W=1;foreach(var it in st.Items)
        {
            if(it.Type=="Pearl"){DrawConsumableSprite(cl,"JetFishEyeA",it.Pos,.55f,.55f,it.Rotation,new Vector4(.8f,.75f,.65f,1),.5f,.5f,camX,camY,W,H);DrawFutileSprite(cl,"tinyStar",it.Pos,.25f,.25f,it.Rotation,new Vector4(1,1,1,.8f),.5f,.5f,camX,camY,W,H);}
            else if(it.Type=="Bomb")DrawFutileSprite(cl,"Circle20",it.Pos,.7f,.7f,0,new Vector4(.18f,.18f,.18f,1),.5f,.5f,camX,camY,W,H);
            else if(it.Type=="Lantern"){DrawConsumableSprite(cl,"DangleFruit0A",it.Pos,.65f,.65f,it.Rotation,new Vector4(1,.25f,.05f,1),.5f,.5f,camX,camY,W,H);RenderExplicitLight(cl,it.Pos,80,new Vector4(1,.35f,.1f,1),.2f,camX,camY,W,H,false);}
            else DrawConsumableSprite(cl,"SmallSpear",it.Pos,1,1,it.Rotation,it.Electric?new Vector4(.35f,.75f,1,1):(it.Explosive?new Vector4(.45f,.12f,.08f,1):black),.5f,.5f,camX,camY,W,H);
        }
        RuntimeObjectLog.WriteOnce("RENDER","ScavengerTreasury",o.DataClass,o.Representation,"1.11.8 local treasury: exact valid floor-tile test, radial spawn density, SH/SB 1/5 vs other-region 1/20 Lantern branch and sequential Pearl/Bomb/Lantern/Spear rolls; without StoryGameSession the Assembly leaves electric-spear chance at 0; spawned spears use vanilla free-Spear grounded angle/5px floor settle; property theft/reputation remains session-owned");return st.Items.Count>0;
    }

    private bool RenderNeuronSpawnerGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        if(!gameplayNeuronSpawners.TryGetValue(o,out var st)){uint r=unchecked((uint)HashCode.Combine(o.Pos.X,o.Pos.Y,o.Handle.X,o.Handle.Y))|1;st=new NeuronSpawnerState{Rng=r,CounterMax=GPRangeInt(ref r,100,600),LastTime=ObjectRuntimeTime(o,atmosphere)};st.Rng=r;gameplayNeuronSpawners[o]=st;}
        double now=ObjectRuntimeTime(o,atmosphere);float gravity=CBRoomGravity(state,now);double dt=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;st.Carry+=dt*40;int steps=Math.Min(10,(int)st.Carry);st.Carry-=steps;for(int q=0;q<steps;q++)StepNeuronSpawner(state,o,st,doc,gravity);
        foreach(var s in st.Swarmers)DrawSwarmer(cl,s,camX,camY,W,H,paletteBytes);
        RuntimeObjectLog.WriteOnce("RENDER","NeuronSpawner",o.DataClass,o.Representation,"1.11.8 SSSwarmerSpawner: 40Hz counter, Random.Range(100,600), room-wide max 25 via Room.SwarmerCount, spawn at owner.pos+handlePos, density-dependent next delay; OracleSwarmer gravity/order + SSOracleSwarmer five-sprite local Swarm branch ported");return st.Swarmers.Count>0;
    }

    private int GameplaySwarmerCount(IntegratedDevToolsState state)
    {
        int count=0;if(state?.Objects==null)return count;
        foreach(var pair in gameplayNeuronSpawners)
        {
            if(pair.Key==null||pair.Value==null||!state.Objects.Contains(pair.Key)||!pair.Key.Type.Equals("NeuronSpawner",StringComparison.OrdinalIgnoreCase)||!RainWorldGameplayPlacedObjects.ObjectActiveStandalone(state,pair.Key))continue;
            count+=pair.Value.Swarmers.Count;
        }
        return count;
    }

    private void StepNeuronSpawner(IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,NeuronSpawnerState st,LevelDocument doc,float gravity)
    {
        st.Counter++;
        if(st.Counter>st.CounterMax)
        {
            // SSSwarmerSpawner.SpawnSwarmer uses room.SwarmerCount, not a per-spawner count.
            if(GameplaySwarmerCount(state)<25)st.Swarmers.Add(NewSwarmer(o.Pos+o.Handle,ref st.Rng));
            st.Counter=0;
            st.CounterMax=GPRangeInt(ref st.Rng,100,600);
            st.CounterMax=(int)(st.CounterMax*GPInverseLerp(-20,25,GameplaySwarmerCount(state)));
        }
        foreach(var sw in st.Swarmers)StepSwarmer(sw,st.Swarmers,doc,gravity);
    }

    // OracleSwarmer owns one BodyChunk(rad=3, mass=.2), bounce=.4 and surfaceFriction=.4.
    // In-game this collision is performed by PhysicalObject/BodyChunk.Update; the placed-object
    // preview has no Unity Room physics, so reproduce the same terrain contract locally instead
    // of merely clamping the neuron to the room bounds.
    private static void StepSwarmerBodyChunkTerrain(SwarmerState s,LevelDocument doc)
    {
        const float rad=3f,bounce=.4f,surfaceFriction=.4f,tile=20f;
        s.ContactY=0;
        Vector2 delta=s.Vel;
        int sub=Math.Clamp((int)MathF.Ceiling(Math.Max(MathF.Abs(delta.X),MathF.Abs(delta.Y))/2f),1,32);
        Vector2 step=delta/sub;
        for(int i=0;i<sub;i++)
        {
            Vector2 prev=s.Pos;
            // BodyChunk cardinal collision is axis-resolved. This also prevents high-gravity
            // swarmers from tunnelling across a 20px terrain tile in one preview frame.
            s.Pos.X+=step.X;
            ResolveSwarmerHorizontal(s,doc,prev.X,rad,bounce,tile);
            s.Pos.Y+=step.Y;
            ResolveSwarmerVertical(s,doc,prev.Y,rad,bounce,surfaceFriction,tile);
            ResolveSwarmerSlope(s,doc,prev,rad,bounce,surfaceFriction,tile);
        }
        float w=RainWorldRoomSpace.RuntimeWidth(doc)*tile,h=RainWorldRoomSpace.RuntimeHeight(doc)*tile;
        if(s.Pos.X<rad){s.Pos.X=rad;if(s.Vel.X<0)s.Vel.X=-s.Vel.X*bounce;}
        if(s.Pos.X>w-rad){s.Pos.X=Math.Max(rad,w-rad);if(s.Vel.X>0)s.Vel.X=-s.Vel.X*bounce;}
        if(s.Pos.Y<rad){s.Pos.Y=rad;if(s.Vel.Y<0)s.Vel.Y=-s.Vel.Y*bounce;s.ContactY=-1;}
        if(s.Pos.Y>h-rad){s.Pos.Y=Math.Max(rad,h-rad);if(s.Vel.Y>0)s.Vel.Y=-s.Vel.Y*bounce;s.ContactY=1;}
    }

    private static bool SwarmerCardinalSolid(LevelDocument doc,int x,int y,bool falling)
    {
        if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))return true;
        int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);
        if(t==0||t is >=2 and <=5)return false; // slopes are resolved separately
        if(t==6)return falling;                  // Floor/platform is one-way from above
        return t==1||t==7||t==8||t==9;
    }

    private static void ResolveSwarmerHorizontal(SwarmerState s,LevelDocument doc,float previousX,float rad,float bounce,float tile)
    {
        if(s.Vel.X>0f)
        {
            int tx=(int)MathF.Floor((s.Pos.X+rad)/tile),ty=(int)MathF.Floor(s.Pos.Y/tile);
            if(SwarmerCardinalSolid(doc,tx,ty,false)){float edge=tx*tile-rad-.01f;if(previousX<=edge+rad)s.Pos.X=edge;s.Vel.X=-MathF.Abs(s.Vel.X)*bounce;}
        }
        else if(s.Vel.X<0f)
        {
            int tx=(int)MathF.Floor((s.Pos.X-rad)/tile),ty=(int)MathF.Floor(s.Pos.Y/tile);
            if(SwarmerCardinalSolid(doc,tx,ty,false)){float edge=(tx+1)*tile+rad+.01f;if(previousX>=edge-rad)s.Pos.X=edge;s.Vel.X=MathF.Abs(s.Vel.X)*bounce;}
        }
    }

    private static void ResolveSwarmerVertical(SwarmerState s,LevelDocument doc,float previousY,float rad,float bounce,float friction,float tile)
    {
        if(s.Vel.Y<=0f)
        {
            int tx=(int)MathF.Floor(s.Pos.X/tile),ty=(int)MathF.Floor((s.Pos.Y-rad)/tile);
            if(SwarmerCardinalSolid(doc,tx,ty,true))
            {
                float edge=(ty+1)*tile+rad+.01f;
                if(previousY>=edge-rad){s.Pos.Y=edge;if(s.Vel.Y<0)s.Vel.Y=MathF.Abs(s.Vel.Y)*bounce;s.Vel.X*=friction;s.ContactY=-1;}
            }
        }
        if(s.Vel.Y>0f)
        {
            int tx=(int)MathF.Floor(s.Pos.X/tile),ty=(int)MathF.Floor((s.Pos.Y+rad)/tile);
            if(SwarmerCardinalSolid(doc,tx,ty,false))
            {
                float edge=ty*tile-rad-.01f;
                if(previousY<=edge+rad){s.Pos.Y=edge;s.Vel.Y=-MathF.Abs(s.Vel.Y)*bounce;s.ContactY=1;}
            }
        }
    }

    private static void ResolveSwarmerSlope(SwarmerState s,LevelDocument doc,Vector2 previous,float rad,float bounce,float friction,float tile)
    {
        int tx=(int)MathF.Floor(s.Pos.X/tile),ty=(int)MathF.Floor(s.Pos.Y/tile);
        for(int ox=-1;ox<=1;ox++)for(int oy=-1;oy<=1;oy++)
        {
            int x=tx+ox,y=ty+oy;if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))continue;
            int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);if(t<2||t>5)continue;
            Vector2 mid=new((x+.5f)*tile,(y+.5f)*tile);if(MathF.Abs(s.Pos.X-mid.X)>10f+rad)continue;
            float lx=Math.Clamp(s.Pos.X-(mid.X-10f),0f,20f);
            float surface=(t==2||t==5)?mid.Y-10f+lx:mid.Y+10f-lx;
            bool floorFacing=t==2||t==3;
            if(floorFacing&&s.Pos.Y-rad<surface&&previous.Y-rad>=surface-.5f)
            {s.Pos.Y=surface+rad+.01f;if(s.Vel.Y<0)s.Vel.Y=MathF.Abs(s.Vel.Y)*bounce;s.Vel.X*=friction;s.ContactY=-1;}
            else if(!floorFacing&&s.Pos.Y+rad>surface&&previous.Y+rad<=surface+.5f)
            {s.Pos.Y=surface-rad-.01f;if(s.Vel.Y>0)s.Vel.Y=-MathF.Abs(s.Vel.Y)*bounce;s.ContactY=1;}
        }
    }

    private SwarmerBehavior NewSwarmerBehavior(SwarmerState leader,ref uint r)
    {
        var b=new SwarmerBehavior();
        b.Leader=leader;
        b.Dom=GP01(ref r);
        float id=GP01(ref r);b.IdealDistance=Lerp(10f,300f,id*id);
        b.AimInFront=Lerp(40f,300f,GP01(ref r));
        b.Torque=GP01(ref r)<.5f?0f:Lerp(-1f,1f,GP01(ref r));
        float rv=GP01(ref r);b.RandomVibrations=rv*rv*rv;
        b.RevolveSpeed=(GP01(ref r)<.5f?-1f:1f)/Lerp(15f,65f,GP01(ref r));
        b.Life=1f;b.DeathSpeed=1f/Lerp(40f,220f,GP01(ref r));
        b.Color=new Vector2(GPRangeInt(ref r,0,3)/2f,GP01(ref r)<.75f?0f:1f);
        b.Suckle=GP01(ref r)<.1666666716f;
        return b;
    }

    private SwarmerState NewSwarmer(Vector2 pos,ref uint r)
    {
        uint rr=r|1u;
        var sw=new SwarmerState{Pos=pos,Last=pos,TravelDirection=GPRnv(ref rr)};
        // OracleSwarmer starts rotation at .25 and direction/lazyDirection at zero; SSOracleSwarmer
        // then constructs one Behavior and copies its color.
        sw.CurrentBehavior=NewSwarmerBehavior(sw,ref rr);sw.Color=sw.CurrentBehavior.Color;sw.Rng=rr;r=rr;return sw;
    }

    private static bool SwarmerBehaviorDead(SwarmerBehavior b)
        => b==null||b.Life<=0f||b.Leader==null||!ReferenceEquals(b.Leader.CurrentBehavior,b);
    private static float SwarmerDominance(SwarmerBehavior b)
        => SwarmerBehaviorDead(b)?-1f:b.Dom*MathF.Pow(Math.Max(0f,b.Life),.25f);

    private void StepSwarmer(SwarmerState s,List<SwarmerState> swarm,LevelDocument doc,float gravity)
    {
        // SSOracleSwarmer.Update calls OracleSwarmer.Update/base.Update FIRST. OracleSwarmer
        // manually applies room.gravity before PhysicalObject advances the BodyChunk, whose
        // airFriction is .999. SS steering is added only afterwards and affects the next tick.
        s.Last=s.Pos;s.LastDir=s.Dir;s.LastLazyDir=s.LazyDir;
        s.Vel.Y-=gravity; // affectedByGravity == 1 on OracleSwarmer
        s.LazyDir=GPSlerp2(s.LazyDir,s.Dir,.06f);
        s.LastRotation=s.Rotation;s.Rotation+=s.RevolveSpeed;
        s.Vel*=.999f;
        StepSwarmerBodyChunkTerrain(s,doc);

        // OracleSwarmer.Update checks ContactPoint after PhysicalObject/BodyChunk terrain response.
        // Preserve the vanilla grounded branch now that the standalone swarmer has real terrain contact.
        if(gravity>.5f)
        {
            if(s.ContactY<0)
            {
                Vector2 horizontal=new(MathF.Sign(s.Dir.X),0f);
                s.Dir=GPSlerp2(s.Dir,horizontal,.4f);
                s.RevolveSpeed*=.8f;
            }
            else s.Dir=GPSlerp2(s.Dir,SafeNormalize(s.Pos-s.Last,s.Dir),.4f);
            s.RevolveSpeed*=.5f;
            s.Rotation=Lerp(s.Rotation,MathF.Floor(s.Rotation)+.25f,GPInverseLerp(.5f,1f,gravity)*.1f);
            return;
        }

        // Standalone rooms have no CoralNeuronSystem/mycelia nor abstract-world AImap/Dijkstra
        // graph. The local Swarm branch below is the source-backed branch available here.
        s.Dir=s.TravelDirection;
        SwarmBehaviorExactLocal(s,swarm,doc);
        s.Vel+=s.TravelDirection*(.8f*(1f-gravity));
        s.Vel*=GPLerpMap(s.Vel.Length(),.2f,3f,1f,.9f);

        if(SwarmerBehaviorDead(s.CurrentBehavior))
        {
            Vector2 old=s.CurrentBehavior?.Color??s.Color;
            s.CurrentBehavior=NewSwarmerBehavior(s,ref s.Rng);
            if(GP01(ref s.Rng)>.25f)s.CurrentBehavior.Color=old;
        }
        else if(ReferenceEquals(s.CurrentBehavior.Leader,s))s.CurrentBehavior.Life-=s.CurrentBehavior.DeathSpeed;
    }

    private void SwarmBehaviorExactLocal(SwarmerState s,List<SwarmerState> swarm,LevelDocument doc)
    {
        Vector2 avg=Vector2.Zero,colorAvg=Vector2.Zero;float posWeight=0f,colorWeight=0f;
        float torque=s.CurrentBehavior?.Torque??0f,revolve=s.CurrentBehavior?.RevolveSpeed??0f,rotAvg=0f;int processed=0,breakAt=-1;
        int start=Math.Clamp(s.ListBreakPoint,0,Math.Max(0,swarm.Count));
        for(int k=start;k<swarm.Count;k++)
        {
            var other=swarm[k];if(ReferenceEquals(other,s))continue;
            float dist=Vector2.Distance(s.Pos,other.Pos);if(dist>=400f)continue;
            float x=GPInverseLerp(400f,0f,dist);
            avg+=other.Pos*x;torque+=other.Torque*x;revolve+=other.RevolveSpeed*x;
            rotAvg+=(other.Rotation-MathF.Floor(other.Rotation))*x;posWeight+=x;
            float cw=GPInverseLerp(.9f,1f,x);colorAvg+=other.Color*cw;colorWeight+=cw;
            Vector2 ahead=other.Pos+other.TravelDirection*((s.CurrentBehavior?.AimInFront??40f)*x)-s.Pos;
            s.TravelDirection+=SafeNormalize(ahead,Vector2.Zero)*(x*.01f);
            s.TravelDirection+=SafeNormalize(s.Pos-other.Pos,Vector2.Zero)*(GPInverseLerp(s.CurrentBehavior?.IdealDistance??10f,0f,dist)*.1f);
            if(SwarmerDominance(s.CurrentBehavior)<SwarmerDominance(other.CurrentBehavior)*MathF.Pow(x,4f))s.CurrentBehavior=other.CurrentBehavior;
            processed++;if(processed>30){breakAt=k;break;}
        }
        s.ListBreakPoint=breakAt+1;
        s.TravelDirection+=GPRnv(ref s.Rng)*(.5f*(s.CurrentBehavior?.RandomVibrations??0f));
        if(posWeight>0f)
        {
            Vector2 toward=s.Pos-avg/posWeight;Vector2 perp=SafeNormalize(new Vector2(-toward.Y,toward.X),Vector2.Zero);
            s.TravelDirection+=perp*s.Torque;
            float b=rotAvg/posWeight+MathF.Floor(s.Rotation);if(MathF.Abs(s.Rotation-b)<.4f)s.Rotation=Lerp(s.Rotation,b,.05f);
        }
        s.Torque=Lerp(s.Torque,torque/(1f+posWeight),.1f);
        s.RevolveSpeed=Lerp(s.RevolveSpeed,revolve/(1f+posWeight),.2f);
        if(colorWeight>0f)s.Color=Vector2.Lerp(s.Color,colorAvg/colorWeight,.4f);
        if(s.CurrentBehavior!=null)s.Color=Vector2.Lerp(s.Color,s.CurrentBehavior.Color,.05f);

        // AImap.getTerrainProximity() is not available in the standalone runtime. Reproduce the
        // same near-wall steering from actual room solids with a five-tile local proximity probe.
        int prox=GameplayTerrainProximity(doc,s.Pos,5);
        if(prox<5)
        {
            int tx=(int)MathF.Floor(s.Pos.X/20f),ty=(int)MathF.Floor(s.Pos.Y/20f);Vector2 escape=Vector2.Zero;
            (int x,int y)[] dirs={(-1,0),(1,0),(0,-1),(0,1)};
            foreach(var d in dirs)
            {
                if(RainWorldGameplayPlacedObjects.Solid(doc,tx+d.x,ty+d.y))continue;
                float score=0;foreach(var e in dirs)score+=GameplayTerrainProximityTile(doc,tx+d.x+e.x,ty+d.y+e.y,5);
                escape+=new Vector2(d.x,d.y)*score;
            }
            float mix=.5f*MathF.Pow(GPInverseLerp(5f,1f,prox),.25f);
            if(escape.LengthSquared()>.00001f)s.TravelDirection=Vector2.Lerp(s.TravelDirection,Vector2.Normalize(escape)*2f,mix);
        }
        s.TravelDirection=SafeNormalize(s.TravelDirection,Vector2.UnitX);
    }

    private static int GameplayTerrainProximity(LevelDocument doc,Vector2 p,int cap)
        => GameplayTerrainProximityTile(doc,(int)MathF.Floor(p.X/20f),(int)MathF.Floor(p.Y/20f),cap);
    private static int GameplayTerrainProximityTile(LevelDocument doc,int tx,int ty,int cap)
    {
        if(RainWorldGameplayPlacedObjects.Solid(doc,tx,ty))return 0;
        for(int r=1;r<=cap;r++)for(int x=-r;x<=r;x++)for(int y=-r;y<=r;y++)if(Math.Abs(x)==r||Math.Abs(y)==r)if(RainWorldGameplayPlacedObjects.Solid(doc,tx+x,ty+y))return r;
        return cap;
    }

    private void DrawSwarmer(CommandList cl,SwarmerState s,float camX,float camY,int W,int H,byte[] paletteBytes)
    {
        Vector2 dir=SafeNormalize(s.Dir,s.TravelDirection.LengthSquared()>.001f?s.TravelDirection:Vector2.UnitX),lazy=SafeNormalize(s.LazyDir,dir),perp=new(-dir.Y,dir.X);
        float f1=MathF.Sin(s.Rotation*MathF.PI*2),f2=MathF.Cos(s.Rotation*MathF.PI*2);
        float hue=s.Dark?(s.Color.X<=.5f?.6666667f:GPLerpMap(s.Color.X,.5f,1,.6666667f,.997222245f)):(s.Color.X<.5f?GPLerpMap(s.Color.X,0,.5f,.444444448f,.6666667f):GPLerpMap(s.Color.X,.5f,1,.6666667f,.997222245f));
        Vector4 col=GPHsl(hue,1,s.Dark?Lerp(.1f,.5f,s.Color.Y):.5f+.5f*s.Color.Y);
        float eyeLight=s.Dark?Lerp(.75f,.9f,s.Color.Y):Lerp(.8f+.2f*GPInverseLerp(.4f,.1f,s.Color.X),.35f,s.Color.Y*s.Color.Y);
        Vector4 eyeCol=GPHsl(hue,s.Dark?1f:1f-s.Color.Y,eyeLight);float rot=RwVecToDeg(dir);
        // OracleSwarmer sprite contract: light behind terrain, body 0.75x/1.2y, two deerEyeA2 wings,
        // JetFishEyeB side eye whose X scale collapses with cos(rotation).
        // Futile_White is 16px and OracleSwarmer sets scale=1.5 => 24px diameter; the
        // renderer helper takes a radius/half-size, so use 12 rather than doubling it to 48px.
        if(!s.Dark)RenderExplicitLight(cl,s.Pos,12,col,.2f,camX,camY,W,H,true);
        DrawConsumableSprite(cl,"JetFishEyeA",s.Pos,.75f,1.2f,rot,col,.5f,.5f,camX,camY,W,H);
        Vector2 eye=s.Pos+perp*2f*f2*MathF.Sign(f1);DrawConsumableSprite(cl,"JetFishEyeB",eye,Math.Max(0f,1f-MathF.Abs(f2)),1f,rot,eyeCol,.5f,.5f,camX,camY,W,H);
        float wing=GPLerpMapPow(Vector2.Distance(dir,lazy),.06f,.7f,10f,45f,2f);
        for(int i=0;i<2;i++)
        {
            Vector2 wp=s.Pos-dir*4f;float sign=i==0?-1f:1f;
            DrawConsumableSprite(cl,"deerEyeA2",wp,1f,sign*f1,RwVecToDeg(lazy)+90f+sign*wing*f1,col,0f,.5f,camX,camY,W,H);
        }
    }

    private readonly struct GameplayShortcutEntrance
    {
        internal readonly int X,Y,Type;
        internal GameplayShortcutEntrance(int x,int y,int type){X=x;Y=y;Type=type;}
    }

    private static int GameplayShortcutCode(LevelDocument doc,int x,int y)
    {
        if(doc==null||!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))return 0;
        var f=RainWorldRoomSpace.RuntimeFeaturesAt(doc,x,y);if(f==null)return 0;
        // Room.Loaded terminal markers override the ordinary shortcut marker exactly like the game.
        if(f.Contains(6))return 2;   // RoomExit
        if(f.Contains(7))return 3;   // CreatureHole
        if(f.Contains(19))return 4;  // NPCTransportation
        if(f.Contains(21))return 5;  // RegionTransportation
        if(f.Contains(5))return 1;   // ordinary shortcut path
        return 0;
    }

    private static List<GameplayShortcutEntrance> GameplayMapShortcutEntrances(LevelDocument doc)
    {
        var result=new List<GameplayShortcutEntrance>();if(doc==null)return result;
        int rw=RainWorldRoomSpace.RuntimeWidth(doc),rh=RainWorldRoomSpace.RuntimeHeight(doc);if(rw<=0||rh<=0)return result;
        (int X,int Y)[] dirs={(-1,0),(0,-1),(1,0),(0,1)}; // RWCustom.Custom.fourDirections exact order
        bool Inside(int x,int y)=>x>=0&&y>=0&&x<rw&&y<rh;

        // ShortcutMapper.Update scans runtime rows top-to-bottom (Height-1..0), x left-to-right,
        // and maps every terrain==ShortcutEntrance independently.
        for(int sy=rh-1;sy>=0;sy--)for(int sx=0;sx<rw;sx++)
        {
            if(RainWorldRoomSpace.RuntimeTerrainAt(doc,sx,sy)!=7)continue;
            int cx=sx,cy=sy,lx=sx,ly=sy,type=0;
            for(int length=0;length<=1000;length++)
            {
                int dx=cx-lx,dy=cy-ly,nx=cx,ny=cy;
                // ShortcutHandler.NextShortcutPosition source behavior: keep going straight when
                // possible; otherwise first non-backtracking Custom.fourDirections cell; if no
                // branch is available, perform the same dead-end back-step.
                if((dx!=0||dy!=0)&&Inside(cx+dx,cy+dy)&&GameplayShortcutCode(doc,cx+dx,cy+dy)!=0)
                {
                    nx=cx+dx;ny=cy+dy;
                }
                else
                {
                    for(int d=0;d<dirs.Length;d++)
                    {
                        int vx=dirs[d].X,vy=dirs[d].Y;if(vx==-dx&&vy==-dy)continue;
                        int tx=cx+vx,ty=cy+vy;
                        if(!Inside(tx,ty)||GameplayShortcutCode(doc,tx,ty)==0)continue;
                        nx=tx;ny=ty;break;
                    }
                    if(nx==lx&&ny==ly){nx=cx-dx;ny=cy-dy;}
                }

                int oldx=cx,oldy=cy;cx=nx;cy=ny;lx=oldx;ly=oldy;
                if(cx==oldx&&cy==oldy)break; // DeadEnd
                if(Inside(cx,cy)&&RainWorldRoomSpace.RuntimeTerrainAt(doc,cx,cy)==7){type=1;break;} // Normal
                int code=GameplayShortcutCode(doc,cx,cy);
                if(code>=2&&code<=5){type=code;break;}
            }
            if(type!=0)result.Add(new GameplayShortcutEntrance(sx,sy,type));
        }
        return result;
    }

    private IReadOnlyList<GameplayShortcutEntrance> GameplayMappedShortcutEntrances(LevelDocument doc)
    {
        // Geometry shortcut topology changes on the same source revision already used by the runtime
        // renderer. Cache ShortcutMapper's walk so multi-camera Rendered Preview does not rescan and
        // retrace the whole room every frame just to draw static entrance symbols.
        if(ReferenceEquals(gameplayShortcutDocument,doc)&&gameplayShortcutRevision==editorContentRevision)return gameplayShortcutEntrances;
        gameplayShortcutEntrances.Clear();
        gameplayShortcutEntrances.AddRange(GameplayMapShortcutEntrances(doc));
        gameplayShortcutDocument=doc;gameplayShortcutRevision=editorContentRevision;
        return gameplayShortcutEntrances;
    }

    private bool RenderGameplayExitSymbols(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,int cam,float camX,float camY,int W,int H,byte[] paletteBytes)
    {
        if(doc==null)return false;
        bool drew=false;int rw=RainWorldRoomSpace.RuntimeWidth(doc),rh=RainWorldRoomSpace.RuntimeHeight(doc);
        // ShortcutGraphics does not leave an idle entrance at ColorFromLightness(0). Room.Update
        // continuously eases shortcutsBlinking[index,2] toward 1, and Draw() then eases the
        // entrance toward Lerp(palette.shortcutColors[2], currentPalette.shortCutSymbol, .75).
        // Use that steady-state vanilla entrance colour in the standalone preview instead of the
        // much darker first-frame shortcutColors[0]. Palette pixels: shortcutColors[2]=(12,7),
        // shortCutSymbol=(13,7).
        Vector4 color=Vector4.Lerp(PalettePixel(paletteBytes,12,7),PalettePixel(paletteBytes,13,7),.75f);color.W=1f;
        Vector2 cameraDepthPoint=RainWorldRoomSpace.RuntimeCameraOrigin(doc,Math.Max(0,cam))+new Vector2(700f,533.3334f);
        var exitOverrides=GameplayExitOverrides(state);

        bool DrawMappedEntrance(int tx,int ty,int type,bool hasWorldContext,RainWorldRuntimeExitSymbolContext worldExit)
        {
            if(tx<0||ty<0||tx>=rw||ty>=rh||RainWorldRoomSpace.RuntimeTerrainAt(doc,tx,ty)!=7)return false;
            string el=null;bool visible=true,gate=false;

            if(type==1)el="ShortcutArrow";
            // ShortcutGraphics.Draw() hides these MSC-only symbols for the player unless the
            // currently controlled creature uses that transport class. A normal Slugcat does not,
            // so Rendered Preview / DevTools must not expose these otherwise-hidden entrances.
            else if(type==3||type==4||type==5)return false;
            else if(type==2)
            {
                bool shelter=false,ancient=false;
                long exitKey=((long)tx<<32)|(uint)ty;
                if(hasWorldContext)
                {
                    // ShortcutGraphics.GenerateSprites non-singleRoomWorld path from Assembly-CSharp:
                    // destination shelter/ancient/gate chooses the base symbol; a disconnected normal
                    // room exit is hidden, while a gate room is allowed to retain its foreign-side symbol.
                    shelter=worldExit.TargetShelter;ancient=worldExit.TargetAncientShelter;
                    gate=worldExit.TargetGate&&!worldExit.SourceShelter;
                    visible=worldExit.Connected||worldExit.SourceGate;
                }
                // Exact placed-object list-order override. With world context this follows the normal
                // world branch; without it this is the game's singleRoomWorld behavior.
                if(exitOverrides.TryGetValue(exitKey,out int exitKind))
                {
                    if(hasWorldContext)
                    {
                        if(exitKind==1){shelter=worldExit.SourceGate||!shelter;ancient=true;}
                        else if(exitKind==2)shelter=worldExit.SourceGate||!shelter;
                        else if(exitKind==3)visible=false;
                    }
                    else
                    {
                        if(exitKind==1){shelter=true;ancient=true;}
                        else if(exitKind==2)shelter=true;
                        else if(exitKind==3)visible=false;
                    }
                }
                if(!visible)return false;
                el=gate?"ShortcutGate":(!shelter?"ShortcutDots":(ancient?"ShortcutAShelter":"ShortcutShelter"));
            }
            if(string.IsNullOrEmpty(el))return false;

            Vector2 hole=GameplayShortcutHoleDirection(doc,tx,ty);if(hole.LengthSquared()<.5f)return false;
            Vector2 pos=RainWorldGameplayPlacedObjects.TileCenter(tx,ty)+hole*15f;
            // ShortcutGraphics places every entrance symbol at MiddleOfTile(StartTile)+hole*15 and
            // RoomCamera.ApplyDepth(pos,-5). Only ShortcutGate deliberately ignores hole rotation.
            pos=GameplayApplyDepthOnVector(pos,cameraDepthPoint,-5f);
            float rot=gate?0f:RwVecToDeg(-hole);
            return DrawFutileSprite(cl,el,pos,1,1,rot,color,.5f,.5f,camX,camY,W,H);
        }

        IReadOnlyList<GameplayShortcutEntrance> mapped=GameplayMappedShortcutEntrances(doc);
        for(int i=0;i<mapped.Count;i++)
        {
            GameplayShortcutEntrance x=mapped[i];
            // World context owns RoomExit because it carries destination metadata. Room-local
            // entries still pass through DrawMappedEntrance, which filters the MSC-only entrance
            // symbols that ShortcutGraphics hides from a normal controlled Slugcat.
            if(x.Type==2&&gameplayWorldExitContext.Count>0)continue;
            drew|=DrawMappedEntrance(x.X,x.Y,x.Type,false,default);
        }
        if(gameplayWorldExitContext.Count>0)
        {
            foreach(var kv in gameplayWorldExitContext)
            {
                RainWorldRuntimeExitSymbolContext x=kv.Value;
                drew|=DrawMappedEntrance(x.TileX,x.TileY,2,true,x);
            }
        }
        if(drew)RuntimeObjectLog.WriteOnce("RENDER-SYSTEM","ShortcutGraphics.Entrances","Player-visible ShortcutMapper entrance sprites + world RoomExit context","Shortcuts","Normal=ShortcutArrow; player-hidden CreatureHole/NPCTransportation/RegionTransportation symbols suppressed like ShortcutGraphics.Draw for Slugcat; RoomExit uses exact world destination Dots/Shelter/AShelter/Gate rules; MiddleOfTile + hole*15; ApplyDepth(-5); steady-state vanilla shortcut symbol color");
        return drew;
    }

    private bool RenderDeathFallGraphicGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,int cam,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        // Room.Loaded adds active DeathFallFocus positions to room.deathFallFocalPoints, but the
        // DeathFallGraphic itself is created independently whenever RoomRequiresDeathFall(room).
        // Therefore a room with an open bottom still renders the fall graphic with zero focus objects.
        if(!GameplayRoomRequiresDeathFall(doc,state))return false;
        float defaultHeight=0f;
        if(doc.Cameras!=null&&doc.Cameras.Count>0)
        {
            defaultHeight=float.MaxValue;
            for(int i=0;i<doc.Cameras.Count;i++)defaultHeight=Math.Min(defaultHeight,RainWorldRoomSpace.RuntimeCameraOrigin(doc,i).Y);
            if(defaultHeight==float.MaxValue)defaultHeight=0f;
        }
        float height=defaultHeight;
        // DeathFallGraphic.Update resets height to defaultHeight, then uses the first focal point
        // viewed by any room camera. CameraViewingPoint selects that camera and supplies its Y.
        if(state?.Objects!=null)
        {
            var deathFallFocus=IntegratedDevToolsRuntime.GetObjects("DeathFallFocus");
            for(int fi=0;fi<deathFallFocus.Count;fi++)
            {
                var fp=deathFallFocus[fi];if(fp==null||!RainWorldGameplayPlacedObjects.ObjectActiveStandalone(state,fp))continue;
                int viewing=-1;
                if(doc.Cameras!=null)
                {
                    for(int i=0;i<doc.Cameras.Count;i++)
                    {
                        Vector2 cp=RainWorldRoomSpace.RuntimeCameraOrigin(doc,i);
                        if(fp.Pos.X>cp.X&&fp.Pos.X<cp.X+1366f&&fp.Pos.Y>cp.Y&&fp.Pos.Y<cp.Y+768f){viewing=i;break;}
                    }
                }
                if(viewing>=0){height=RainWorldRoomSpace.RuntimeCameraOrigin(doc,viewing).Y;break;}
            }
        }
        float tick=(float)((atmosphere?.RuntimeTime??0)*40.0);float alpha=.85f+.15f*MathF.Sin(tick/25f);Vector2 anchor=new(camX+W*.5f,height);
        // InitiateSprites prefers RainMask_<abstractRoom.name>, otherwise Futile_White; anchorY=0,
        // scaleY resolves to exactly 180 source pixels and scaleX to camera width + 20.
        TextureView deathTex=extraWhiteView;string room=Path.GetFileNameWithoutExtension(doc.FilePath??string.Empty);
        if(!string.IsNullOrWhiteSpace(room)&&atlasCache.TryGetLoaded("RainMask_"+room,out var rm)&&rm?.View!=null)deathTex=rm.View;
        bool ok=DrawPass3Quad(cl,anchor,W+20,180,0,new Vector4(1,1,1,alpha),35,deathTex,(float)(atmosphere?.ShaderRainTime??0),Vector4.Zero,camX,camY,W,H,false,.5f,0f,activeCameraBindings?.GrabView,false,activeCameraBindings?.LevelGrabView);
        RuntimeObjectLog.WriteOnce("RENDER","DeathFallGraphic","Room-owned","Bloom","RoomRequiresDeathFall => one global DeathFallGraphic even with zero DeathFallFocus; focus list only selects camera-height; RainMask_<room> fallback Futile_White; 180px anchorY=0; alpha .85+.15*sin(counter/25); DeathFall shader");return ok;
    }

    private static bool GameplayRoomRequiresDeathFall(LevelDocument doc,IntegratedDevToolsState state)
    {
        if(doc==null)return false;
        // DeathFallGraphic.RoomRequiresDeathFall: RoomWrap or any TerrainManager disables it.
        if(ReferenceEquals(state,IntegratedDevToolsRuntime.State)?IntegratedDevToolsRuntime.GetEffect("RoomWrap")!=null:state?.Effects?.Any(e=>e!=null&&e.Type.Equals("RoomWrap",StringComparison.OrdinalIgnoreCase))==true)return false;
        bool hasActiveTerrainManager=false;
        foreach(string terrainType in new[]{"TerrainHandle","LocalTerrain","CurvedSlope","SuperSlope"})
        {
            var terrainObjects=IntegratedDevToolsRuntime.GetObjects(terrainType);
            for(int i=0;i<terrainObjects.Count;i++)
            {
                var terrainObject=terrainObjects[i];
                if(terrainObject!=null&&RainWorldGameplayPlacedObjects.ObjectActiveStandalone(state,terrainObject)){hasActiveTerrainManager=true;break;}
            }
            if(hasActiveTerrainManager)break;
        }
        if(hasActiveTerrainManager)return false;
        // With an authored Room water object, FloatWaterLevel at row zero is far above -1200,
        // so the water branch of the original predicate is false.
        if(doc.HasWater)return false;
        int w=RainWorldRoomSpace.RuntimeWidth(doc);for(int x=0;x<w;x++)if(!RainWorldGameplayPlacedObjects.Solid(doc,x,0))return true;return false;
    }

    // ScavengerTreasury constructor: inside Rad, current and tile-above non-solid, tile-below solid.
    private static List<Vector2> GameplayFloorTiles(LevelDocument doc,Vector2 center,float rad)
    {
        var a=new List<Vector2>();if(doc==null||rad<=0)return a;
        int cx=(int)MathF.Floor(center.X/20f),cy=(int)MathF.Floor(center.Y/20f),rr=(int)(rad/20f);
        for(int x=cx-rr;x<=cx+rr;x++)for(int y=cy-rr;y<=cy+rr;y++)
        {
            // ScavengerTreasury uses Room.GetTile without explicit bounds checks; the helper
            // preserves Room.GetTile's edge-clamp semantics for radii touching the room border.
            if(RainWorldGameplayPlacedObjects.Solid(doc,x,y)||RainWorldGameplayPlacedObjects.Solid(doc,x,y+1)||!RainWorldGameplayPlacedObjects.Solid(doc,x,y-1))continue;
            Vector2 p=RainWorldGameplayPlacedObjects.TileCenter(x,y);if(Vector2.Distance(p,center)<rad)a.Add(p);
        }
        return a;
    }

    // ScavengerOutpost constructor / AIMapReady use a square scan and only require this tile open
    // with solid floor below. Preserve the 1.11.8 source's unusual Y upper bound (center X + rr):
    // it is present in both constructor and AIMapReady in the shipped Assembly.
    private static List<Vector2> GameplayOutpostFloorTiles(LevelDocument doc,Vector2 center,float rad)
    {
        var a=new List<Vector2>();if(doc==null||rad<=0)return a;
        int cx=(int)MathF.Floor(center.X/20f),cy=(int)MathF.Floor(center.Y/20f),rr=(int)MathF.Round(rad/20f);
        for(int x=cx-rr;x<=cx+rr;x++)for(int y=cy-rr;y<=cx+rr;y++)
        {
            // Same Room.GetTile edge-clamp behavior as the shipped constructor/AIMapReady.
            if(RainWorldGameplayPlacedObjects.Solid(doc,x,y)||!RainWorldGameplayPlacedObjects.Solid(doc,x,y-1))continue;
            a.Add(RainWorldGameplayPlacedObjects.TileCenter(x,y));
        }
        return a;
    }

    private static Vector2 GameplayApplyDepthOnVector(Vector2 v,Vector2 depthPoint,float d)
    {
        // RWCustom.Custom.ApplyDepthOnVector, source-exact.
        d*=-.025f;v-=depthPoint;d=(10f-d)*.1f;v/=d;v+=depthPoint;return v;
    }

    private static Vector2 GameplayShortcutHoleDirection(LevelDocument doc,int x,int y)
    {
        // Room.ShorcutEntranceHoleDirection is deliberately simpler than the DevTools authoring
        // shortcut-validation gizmo: Custom.fourDirections = left, down, right, up and the
        // first neighbour whose Room.Tile.Terrain != Solid wins. It does not inspect shortcut
        // feature connectivity and it does not require a unique open neighbour.
        Vector2[] d={new(-1,0),new(0,-1),new(1,0),new(0,1)};
        foreach(var q in d)
            if(RainWorldGameplayPlacedObjects.TerrainLikeRoomGetTile(doc,x+(int)q.X,y+(int)q.Y)!=1)return q;
        return Vector2.Zero;
    }

    private void DrawGameplayRing(CommandList cl,Vector2 c,float r,float thick,Vector4 col,float camX,float camY,int W,int H)
    {
        int n=32;var v=new List<ColorVertex>(n*4);var ind=new List<ushort>(n*6);for(int i=0;i<n;i++){float a=i*MathF.PI*2/n,b=(i+1)*MathF.PI*2/n;Vector2 oa=c+new Vector2(MathF.Cos(a),MathF.Sin(a))*r,ob=c+new Vector2(MathF.Cos(b),MathF.Sin(b))*r,ia=c+new Vector2(MathF.Cos(a),MathF.Sin(a))*Math.Max(0,r-thick),ib=c+new Vector2(MathF.Cos(b),MathF.Sin(b))*Math.Max(0,r-thick);AddQuad(v,ind,ia,ib,ob,oa,col,camX,camY,W,H);}DrawShapes(cl,v,ind);
    }
    private void DrawGameplayLine(CommandList cl,Vector2 a,Vector2 b,float width,Vector4 col,float camX,float camY,int W,int H)
    {
        Vector2 d=b-a;if(d.LengthSquared()<.0001f)return;d=Vector2.Normalize(d);Vector2 p=new Vector2(-d.Y,d.X)*width*.5f;var v=new List<ColorVertex>();var i=new List<ushort>();AddQuad(v,i,a-p,a+p,b+p,b-p,col,camX,camY,W,H);DrawShapes(cl,v,i);
    }

    private static Vector2 GPDegToVec(float deg){float r=deg*MathF.PI/180f;return new Vector2(MathF.Sin(r),MathF.Cos(r));}
    private static Vector2 GPRotateRW(Vector2 v,float deg){float r=-deg*MathF.PI/180f,c=MathF.Cos(r),sn=MathF.Sin(r);return new Vector2(c*v.X-sn*v.Y,sn*v.X+c*v.Y);}
    private static Vector3 GPSafeNormalize3(Vector3 v,Vector3 fallback)=>v.LengthSquared()>.0000001f?Vector3.Normalize(v):fallback;
    private static Vector3 GPOnUnitSphere(ref uint s){float z=Lerp(-1f,1f,GP01(ref s));float a=GP01(ref s)*MathF.PI*2f,rr=MathF.Sqrt(Math.Max(0f,1f-z*z));return new Vector3(MathF.Cos(a)*rr,MathF.Sin(a)*rr,z);}
    private static float GPInverseLerp(float a,float b,float v)=>a==b?0f:Math.Clamp((v-a)/(b-a),0f,1f);
    private static float GP01(ref uint s){s^=s<<13;s^=s>>17;s^=s<<5;return (s&0xFFFFFF)/16777216f;}
    private static int GPRangeInt(ref uint s,int min,int max)=>max<=min?min:min+(int)(GP01(ref s)*(max-min));
    private static Vector2 GPRnv(ref uint s){float a=GP01(ref s)*MathF.PI*2;return new Vector2(MathF.Cos(a),MathF.Sin(a));}
    private static float GPLerpMap(float v,float a,float b,float c,float d)=>Lerp(c,d,Math.Clamp((v-a)/Math.Max(.00001f,b-a),0,1));
    private static float GPLerpMapPow(float v,float a,float b,float c,float d,float exponent)=>Lerp(c,d,MathF.Pow(GPInverseLerp(a,b,v),exponent));
    private static Vector2 GPSlerp2(Vector2 a,Vector2 b,float t)
    {
        if(a.LengthSquared()<.000001f)return b*t; if(b.LengthSquared()<.000001f)return a*(1f-t);
        float la=a.Length(),lb=b.Length();Vector2 na=a/la,nb=b/lb;float dot=Math.Clamp(Vector2.Dot(na,nb),-1f,1f);
        float ang=MathF.Acos(dot);if(ang<.0001f)return Vector2.Lerp(a,b,t);float sin=MathF.Sin(ang);
        Vector2 n=(MathF.Sin((1f-t)*ang)/sin)*na+(MathF.Sin(t*ang)/sin)*nb;return n*Lerp(la,lb,t);
    }
    private static Vector4 GPHsl(float h,float s,float l)
    {
        h=h-MathF.Floor(h);float q=l<.5f?l*(1+s):l+s-l*s,p=2*l-q;float H(float t){if(t<0)t+=1;if(t>1)t-=1;if(t<1f/6)return p+(q-p)*6*t;if(t<.5f)return q;if(t<2f/3)return p+(q-p)*(2f/3-t)*6;return p;}return new Vector4(H(h+1f/3),H(h),H(h-1f/3),1);
    }
}
