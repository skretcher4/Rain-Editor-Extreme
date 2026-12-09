using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.108 creature runtime foundation + placed DeadVultureGrub realization.
// The vocabulary and the constraint math mirror Rain World 1.11.8's CreatureTemplate,
// MovementConnection, BodyChunk and PhysicalObject.BodyChunkConnection.  This host deliberately
// adapts only the Unity/Room boundaries to the standalone RVE editor.
internal enum RainWorldMovementType
{
    Standard, ReachOverGap, ReachUp, DoubleReachUp, ReachDown, SemiDiagonalReach,
    DropToFloor, DropToClimb, DropToWater, LizardTurn, OpenDiagonal, Slope, CeilingSlope,
    ShortCut, NPCTransportation, BigCreatureShortCutSqueeze, OutsideRoom, SideHighway,
    SkyHighway, SeaHighway, RegionTransportation, BetweenRooms, OffScreenMovement, OffScreenUnallowed
}

internal enum RainWorldConnectionType { Normal, Pull, Push }

internal sealed class RainWorldBodyChunk
{
    public int Index;
    public Vector2 Pos, LastPos, LastLastPos, Vel;
    public float Rad, Mass;
    // BodyChunk 1.11.8 terrain collision state. TerrainRad = max(rad * terrainSqueeze, 1).
    public float TerrainSqueeze=1f;
    public bool CollideWithSlopes=true;
    // Watcher BodyChunk burrowing state. Indigo/Peach lizards set Burrow while their
    // upcoming AImap connection is Sand; Buried follows sandSubmersion > .5 exactly.
    public bool Burrow,Buried,LastBuried;
    public Vector2 ContactPoint, LastContactPoint;
    // Watcher TerrainCurve contact normal; BodyChunk carries it into the next integration step.
    public Vector2 TerrainCurveNormal;
    public float Submersion;
    // BodyChunk.splashStop from Rain World 1.11.8; Water.Update uses it to throttle surface impacts.
    public int SplashStop;
    public RainWorldBodyChunk(int index, Vector2 pos, float rad, float mass)
    { Index=index;Pos=LastPos=LastLastPos=pos;Rad=rad;Mass=Math.Max(.0001f,mass); }
}

internal sealed class RainWorldBodyChunkConnection
{
    public readonly RainWorldBodyChunk Chunk1,Chunk2;
    public float Distance,Elasticity,WeightSymmetry;
    public RainWorldConnectionType Type;
    public bool Active=true;
    public RainWorldBodyChunkConnection(RainWorldBodyChunk a,RainWorldBodyChunk b,float distance,RainWorldConnectionType type,float elasticity=1f,float weightSymmetry=-1f)
    {
        Chunk1=a;Chunk2=b;Distance=distance;Type=type;Elasticity=elasticity;
        WeightSymmetry=weightSymmetry<0f?b.Mass/(a.Mass+b.Mass):weightSymmetry;
    }
    public void Update()
    {
        if(!Active)return;
        float num=Vector2.Distance(Chunk1.Pos,Chunk2.Pos);
        bool solve=Type==RainWorldConnectionType.Normal || (Type==RainWorldConnectionType.Pull&&num>Distance) || (Type==RainWorldConnectionType.Push&&num<Distance);
        if(!solve||num<.0001f)return;
        Vector2 dir=(Chunk2.Pos-Chunk1.Pos)/num;
        Vector2 v1=dir*((Distance-num)*WeightSymmetry*Elasticity);
        Vector2 v2=dir*((Distance-num)*(1f-WeightSymmetry)*Elasticity);
        // Exact PhysicalObject.BodyChunkConnection sign/order from Assembly-CSharp 1.11.8.
        Chunk1.Pos-=v1;Chunk1.Vel-=v1;Chunk2.Pos+=v2;Chunk2.Vel+=v2;
    }
}


internal sealed class RainWorldCreaturePart
{
    public string Kind="Part";
    public int AnchorChunk;
    public readonly List<Vector2> Points=new();
    public readonly List<Vector2> LastPoints=new();
    public float SegmentLength=8f,Gravity=.25f,Damping=.96f;
    public bool Collide=true;
}

internal sealed class RainWorldCreatureInstance
{
    public int Id;
    public RainWorldCreatureTemplateInfo Template;
    public readonly List<RainWorldBodyChunk> Chunks=new();
    public readonly List<RainWorldBodyChunkConnection> Connections=new();
    public readonly List<RainWorldCreaturePart> Parts=new();
    public readonly List<Vector2> Path=new();
    // For lizards this mirrors the MovementConnection type that leads into each Path node.
    // Non-lizard creatures leave entries as Standard.
    public readonly List<RainWorldMovementType> PathTypes=new();
    public int PathIndex;
    public Vector2 Destination;
    public bool HasDestination,ManualDestination;
    public int RelationshipTargetId=-1;
    public CreatureRelationshipValue ActiveRelationship=new(CreatureRelationshipKind.Ignores,0f);
    public string Behavior="Idle";
    public float Gravity=.9f,AirFriction=.999f,WaterFriction=.96f,Buoyancy=.95f,Bounce=.1f,SurfaceFriction=.4f;
    public float MoveForce=.55f;
    public int Seed;
    public int AgeTicks;
    public int StunTicks;
    // Creature.rainDeath accumulator used by RoomRain.ThrowAroundObjects.
    public float RainDeath;
    // Creature.cs LethalWater contact state.
    public int LavaContactCount;
    public bool LavaContact;
    public float LethalWaterHealth=1f;
    public bool Dead;
    public bool IsPlacedObjectSpawn;
    public string SourcePlacedObjectType="";
    public IntegratedDevToolsState.ObjectInstance SourcePlacedObject;
    public Vector2 SourceSpawnPos;
    public RainWorldVultureRuntimeState Vulture;
    public RainWorldLizardRuntimeState Lizard;
    public RainWorldTempleGuardRuntimeState TempleGuard;
    public RainWorldHRGuardState HRGuard;
    public RainWorldPlacedCreatureVanillaState PlacedVanilla;
    public Vector2 Center
    {
        get
        {
            if(Chunks.Count==0)return Vector2.Zero;
            float m=0f;Vector2 p=Vector2.Zero;
            foreach(var c in Chunks){float cm=Math.Max(.0001f,c.Mass);m+=cm;p+=c.Pos*cm;}
            return p/Math.Max(.0001f,m);
        }
    }
    public RainWorldBodyChunk MainChunk=>Chunks.Count==0?null:Chunks[0];
}

internal sealed partial class RainWorldCreatureRuntime
{
    internal static RainWorldCreatureRuntime Active { get; private set; }
    private const float FixedStep=1f/40f;
    private const float TileSize=20f;
    private readonly Random rng=new(31187);
    private float accumulator;
    private int nextId=1;
    private int tick;
    private int lastDevToolsRevision=-1;
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,int> placedCreatureIds=new();
    private LevelDocument lastDocument;
    public readonly List<RainWorldCreatureInstance> Creatures=new();
    public bool Paused;
    public bool ShowChunks=true;
    public bool ShowConnections=true;
    public bool ShowPaths=true;
    public bool ShowRelationships=true;
    public int SelectedId=-1;
    public string Status="Creature runtime idle";

    public RainWorldCreatureInstance Selected=>Creatures.FirstOrDefault(c=>c.Id==SelectedId);
    public float RenderAlpha=>Math.Clamp(accumulator/FixedStep,0f,1f);

    public void Reset(LevelDocument doc=null)
    { Creatures.Clear();placedCreatureIds.Clear();lastDevToolsRevision=-1;SelectedId=-1;accumulator=0f;tick=0;lastDocument=doc;Status="Creature runtime reset"; }

    public void Update(float dt,MainForm core,bool active)
    {
        Active=this;
        LevelDocument doc=core?.Document;
        if(doc==null){if(Creatures.Count>0)Reset();return;}
        if(!ReferenceEquals(lastDocument,doc)){Reset(doc);}
        SyncPlacedObjectCreatures();
        if(!active||Paused)return;
        accumulator=Math.Min(accumulator+Math.Clamp(dt,0f,.1f),.25f);
        while(accumulator>=FixedStep){Step(doc);accumulator-=FixedStep;}
    }

    private void SyncPlacedObjectCreatures()
    {
        var state=IntegratedDevToolsRuntime.State;
        if(state==null)return;
        if(state.Revision==lastDevToolsRevision)return;
        lastDevToolsRevision=state.Revision;

        var wantedTypes=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"TempleGuard","HRGuard","Hazer","DeadHazer","JellyFish","VultureGrub","DeadVultureGrub","BigJellyFish"};
        var wanted=new HashSet<IntegratedDevToolsState.ObjectInstance>(state.Objects.Where(o=>o!=null&&wantedTypes.Contains(o.Type)));
        foreach(var stale in placedCreatureIds.Keys.Where(o=>!wanted.Contains(o)).ToArray())
        {
            int id=placedCreatureIds[stale];
            Creatures.RemoveAll(c=>c.Id==id);
            if(SelectedId==id)SelectedId=-1;
            placedCreatureIds.Remove(stale);
        }

        foreach(var o in wanted)
        {
            if(!placedCreatureIds.TryGetValue(o,out int id))
            {
                var c=SpawnPlacedObjectCreature(o);
                if(c!=null)placedCreatureIds[o]=c.Id;
                continue;
            }
            var existing=Creatures.FirstOrDefault(c=>c.Id==id);
            if(existing==null)
            {
                var c=SpawnPlacedObjectCreature(o);
                if(c!=null)placedCreatureIds[o]=c.Id;
                continue;
            }
            if(existing.PlacedVanilla!=null&&existing.SourcePlacedObjectType.Equals("BigJellyFish",StringComparison.OrdinalIgnoreCase))existing.PlacedVanilla.DriftPos=o.Pos+o.Handle;
            if(Vector2.DistanceSquared(existing.SourceSpawnPos,o.Pos)>.01f)
            {
                if(existing.SourcePlacedObjectType.Equals("HRGuard",StringComparison.OrdinalIgnoreCase))ResetHRGuardState(existing,o.Pos);
                else if(existing.SourcePlacedObjectType.Equals("TempleGuard",StringComparison.OrdinalIgnoreCase))ResetTempleGuardState(existing,o.Pos);
                else if(existing.PlacedVanilla!=null)ResetPlacedVanillaCreature(existing,o);
                else ResetPlacedVultureGrub(existing,o.Pos);
            }
        }
    }

    private RainWorldCreatureInstance SpawnPlacedObjectCreature(IntegratedDevToolsState.ObjectInstance source)
    {
        if(source==null)return null;
        if(source.Type.Equals("HRGuard",StringComparison.OrdinalIgnoreCase))return SpawnPlacedHRGuard(source);
        if(source.Type.Equals("TempleGuard",StringComparison.OrdinalIgnoreCase))return SpawnPlacedTempleGuard(source);
        if(source.Type.Equals("DeadVultureGrub",StringComparison.OrdinalIgnoreCase))return SpawnPlacedDeadVultureGrub(source);
        if(source.Type.Equals("Hazer",StringComparison.OrdinalIgnoreCase)||source.Type.Equals("DeadHazer",StringComparison.OrdinalIgnoreCase)||source.Type.Equals("JellyFish",StringComparison.OrdinalIgnoreCase)||source.Type.Equals("VultureGrub",StringComparison.OrdinalIgnoreCase)||source.Type.Equals("BigJellyFish",StringComparison.OrdinalIgnoreCase))return SpawnPlacedVanillaCreature(source);
        return null;
    }

    private RainWorldCreatureInstance SpawnPlacedTempleGuard(IntegratedDevToolsState.ObjectInstance source)
    {
        var t=RainWorldCreatureCatalog.Get("TempleGuard");
        if(t==null){Status="Creature catalog is missing TempleGuard";return null;}
        var c=new RainWorldCreatureInstance
        {
            Id=nextId++,Template=t,Seed=rng.Next(),Destination=source.Pos,
            IsPlacedObjectSpawn=true,SourcePlacedObjectType="TempleGuard",SourcePlacedObject=source,SourceSpawnPos=source.Pos,
            HasDestination=true,ManualDestination=false,Behavior="TempleGuard placed-object runtime"
        };
        BuildBody(c,source.Pos);
        ResetTempleGuardState(c,source.Pos);
        Creatures.Add(c);
        Status=$"Realized TempleGuard #{c.Id} from PlacedObject at {source.Pos.X:0.#}, {source.Pos.Y:0.#}";
        return c;
    }

    private RainWorldCreatureInstance SpawnPlacedDeadVultureGrub(IntegratedDevToolsState.ObjectInstance source)
    {
        var t=RainWorldCreatureCatalog.Get("VultureGrub");
        if(t==null){Status="Creature catalog is missing VultureGrub";return null;}
        var c=new RainWorldCreatureInstance
        {
            Id=nextId++,Template=t,Seed=rng.Next(),Destination=source.Pos,Dead=true,
            IsPlacedObjectSpawn=true,SourcePlacedObjectType="DeadVultureGrub",SourcePlacedObject=source,SourceSpawnPos=source.Pos,
            HasDestination=false,ManualDestination=false,Behavior="Dead / passive VultureGrub physics"
        };
        BuildBody(c,source.Pos);
        ResetPlacedVultureGrub(c,source.Pos);
        Creatures.Add(c);
        Status=$"Realized DeadVultureGrub #{c.Id} from PlacedObject at {source.Pos.X:0.#}, {source.Pos.Y:0.#}";
        return c;
    }

    private static void ResetPlacedVultureGrub(RainWorldCreatureInstance c,Vector2 pos)
    {
        // Creature.PlaceInRoom places each BodyChunk at the spawn coordinate plus Custom.RNV().
        // RVE keeps the authored PlacedObject coordinate as the spawn origin rather than a gizmo radius.
        var rr=new Random(c.Seed);
        for(int i=0;i<c.Chunks.Count;i++)
        {
            float a=(float)(rr.NextDouble()*Math.PI*2.0);
            Vector2 p=pos+new Vector2(MathF.Cos(a),MathF.Sin(a));
            var ch=c.Chunks[i];ch.Pos=ch.LastPos=ch.LastLastPos=p;ch.Vel=Vector2.Zero;ch.ContactPoint=Vector2.Zero;
        }
        c.SourceSpawnPos=pos;c.Destination=pos;c.HasDestination=false;c.ManualDestination=false;c.Path.Clear();c.PathIndex=0;c.Behavior="Dead / passive VultureGrub physics";
    }

    public RainWorldCreatureInstance Spawn(string type,Vector2 pos)
    {
        var t=RainWorldCreatureCatalog.Get(type);
        if(t==null){Status="Unknown CreatureTemplate.Type: "+type;return null;}
        var c=new RainWorldCreatureInstance{Id=nextId++,Template=t,Seed=rng.Next(),Destination=pos};
        BuildBody(c,pos);
        Creatures.Add(c);SelectedId=c.Id;
        Status=$"Spawned {t.Type} #{c.Id}: {c.Chunks.Count} BodyChunks / {c.Connections.Count} connections";
        return c;
    }

    public void RemoveSelected()
    {
        int ix=Creatures.FindIndex(c=>c.Id==SelectedId);
        if(ix<0)return;string n=Creatures[ix].Template.Type;Creatures.RemoveAt(ix);SelectedId=-1;Status="Removed "+n;
    }

    public bool RemoveById(int id)
    {
        int ix=Creatures.FindIndex(c=>c.Id==id);
        if(ix<0)return false;
        string n=Creatures[ix].Template?.Type??"creature";
        Creatures.RemoveAt(ix);
        if(SelectedId==id)SelectedId=-1;
        foreach(var kv in placedCreatureIds.Where(kv=>kv.Value==id).ToArray())placedCreatureIds.Remove(kv.Key);
        Status=$"Removed {n} #{id}";
        return true;
    }

    public void SetDestination(RainWorldCreatureInstance c,Vector2 world,bool manual=true)
    {
        if(c==null)return;c.Destination=world;c.HasDestination=true;c.ManualDestination=manual;c.Path.Clear();c.PathTypes.Clear();c.PathIndex=0;
        if(lastDocument!=null)RebuildPath(c,lastDocument);
    }

    private void Step(LevelDocument doc)
    {
        tick++;
        foreach(var c in Creatures)
        {
            c.AgeTicks++;
            int repathPeriod=c.Lizard!=null?5:20;
            if(!c.Dead&&c.HasDestination&&(c.Path.Count==0||(tick%repathPeriod)==c.Id%repathPeriod))RebuildPath(c,doc);

            // Vulture.Update() calls CheckFlip() before base.Update(). It swaps the physical states
            // of bodyChunks 2/3 when the wing/body quadrilateral crosses itself.
            if(c.Template?.Type is "Vulture" or "KingVulture")CheckVultureFlip(c);
            if(c.Template?.Type=="TempleGuard"&&c.TempleGuard!=null)CheckTempleGuardFlip(c);

            // Creature-specific pre-physics. Lizard.Update() is special: Act() runs BEFORE base.Update(eu),
            // so AI/FollowConnection forces must be written before BodyChunk.Update and connection solving.
            ApplyCreatureSpecificPrePhysics(c);
            ApplyGameplayPlacedObjectsPrePhysics(c,doc);
            ApplyNoSpearStickZoneToSupportedTongues(c);
            if(c.PlacedVanilla!=null)UpdatePlacedVanillaPrePhysics(c,doc);
            if(!c.Dead && c.Template?.Family=="Lizard" && c.Lizard!=null)UpdateLizardPrePhysics(c,doc);
            UpdateChunks(c,doc);
            foreach(var con in c.Connections)con.Update();

            if(c.Dead)
            {
                // HRGuardManager is a separate PhysicalObject in vanilla and keeps updating after
                // its TempleGuard dies; that update owns the 3-hit respawn/consume sequence.
                if(c.HRGuard!=null)UpdateHRGuardManager(c,doc);
                if(c.PlacedVanilla!=null)UpdatePlacedVanillaPostPhysics(c,doc);
                if(c.Template?.Type is not ("Vulture" or "KingVulture") && c.Lizard==null)UpdateParts(c,doc);
                else if(c.Lizard!=null){UpdateLizardHead(c,c.Lizard,doc);UpdateLizardLimbs(c,c.Lizard,doc);UpdateLizardTail(c,c.Lizard,doc);}
                continue;
            }

            if(c.StunTicks>0)
            {
                c.StunTicks--;c.Behavior="Stunned / HarmfulSteam";
                if(c.Lizard!=null){UpdateLizardHead(c,c.Lizard,doc);UpdateLizardLimbs(c,c.Lizard,doc);UpdateLizardTail(c,c.Lizard,doc);}else UpdateParts(c,doc);
                continue;
            }

            if(c.Template?.Type is "Vulture" or "KingVulture")
            {
                // Vulture.Update(): tentacles -> neck -> thrusters/Act. AI.Update() happens inside Act,
                // so locomotion forces are intentionally written after the current tick's base physics.
                UpdateVultureTentaclesAndGraphicsState(c,doc);
                UpdateVultureAI(c,doc);
                ApplyVultureLocomotion(c,doc);
                UpdateVultureSmoke(c,doc);
            }
            else if(c.Template?.Family=="Lizard" && c.Lizard!=null)
            {
                UpdateLizardPostPhysics(c,doc);
            }
            else if(c.Template?.Type=="TempleGuard"&&c.TempleGuard!=null)
            {
                UpdateTempleGuard(c,doc);
                if(c.HRGuard!=null)UpdateHRGuardManager(c,doc);
            }
            else if(c.PlacedVanilla!=null)
            {
                UpdatePlacedVanillaPostPhysics(c,doc);
            }
            else
            {
                if((tick&3)==0)UpdateRelationshipAI(c,doc);
                ApplyLocomotion(c,doc);
                UpdateParts(c,doc);
            }
        }
    }

    private static void ApplyCreatureSpecificPrePhysics(RainWorldCreatureInstance c)
    {
        if(c.Template?.Family=="VultureGrub"&&c.Chunks.Count>=3)
        {
            // VultureGrub.Update(): always executed, including after VultureGrubState.Die().
            // WeightedPush(1,2, DirVec(bodyChunks[2],bodyChunks[1]),
            //              LerpMap(Distance(bodyChunks[2],bodyChunks[1]),3.5,8,1,0)).
            Vector2 delta=c.Chunks[1].Pos-c.Chunks[2].Pos;
            float dist=delta.Length();
            Vector2 dir=dist>.0001f?delta/dist:Vector2.Zero;
            float t=Math.Clamp((dist-3.5f)/(8f-3.5f),0f,1f);
            float force=1f-t;
            WeightedPush(c.Chunks[1],c.Chunks[2],dir,force);
        }
    }

    private static void WeightedPush(RainWorldBodyChunk a,RainWorldBodyChunk b,Vector2 dir,float force)
    {
        float num=b.Mass/(a.Mass+b.Mass);
        a.Vel+=dir*(force*num);
        b.Vel-=dir*(force*(1f-num));
    }

    private void UpdateRelationshipAI(RainWorldCreatureInstance c,LevelDocument doc)
    {
        if(c.ManualDestination){c.Behavior="Manual path";return;}
        float best=float.MaxValue;RainWorldCreatureInstance target=null;CreatureRelationshipValue rel=new(CreatureRelationshipKind.Ignores,0f);
        foreach(var o in Creatures)
        {
            if(o==c)continue;float d=Vector2.Distance(c.Center,o.Center);if(d>Math.Max(80f,c.Template.VisualRadius))continue;
            var r=RainWorldCreatureCatalog.GetRelationship(c.Template.Type,o.Template.Type);
            float relevance=r.Intensity;
            if(r.Kind==CreatureRelationshipKind.Ignores||r.Kind==CreatureRelationshipKind.DoesntTrack)relevance=0f;
            if(relevance<=0f)continue;
            float score=d/Math.Max(.05f,relevance);
            if(score<best){best=score;target=o;rel=r;}
        }
        c.RelationshipTargetId=target?.Id??-1;c.ActiveRelationship=rel;
        if(target!=null)
        {
            Vector2 me=c.Center, them=target.Center;
            switch(rel.Kind)
            {
                case CreatureRelationshipKind.Eats:
                case CreatureRelationshipKind.Attacks:
                case CreatureRelationshipKind.AgressiveRival:
                case CreatureRelationshipKind.Antagonizes:
                    c.Destination=them;c.HasDestination=true;c.Behavior=rel.GoForKill?"Hunt / kill":"Approach / antagonize";break;
                case CreatureRelationshipKind.Afraid:
                case CreatureRelationshipKind.StayOutOfWay:
                case CreatureRelationshipKind.Uncomfortable:
                    Vector2 away=SafeNormalize(me-them);if(away==Vector2.Zero)away=Vector2.UnitX;c.Destination=ClampWorld(me+away*(100f+180f*rel.Intensity),doc);c.HasDestination=true;c.Behavior="Avoid / flee";break;
                case CreatureRelationshipKind.Pack:
                case CreatureRelationshipKind.SocialDependent:
                case CreatureRelationshipKind.PlaysWith:
                    if(Vector2.Distance(me,them)>60f){c.Destination=them;c.HasDestination=true;}else c.HasDestination=false;c.Behavior="Social / pack";break;
                default:c.Behavior=rel.Kind.ToString();break;
            }
        }
        else if(!c.HasDestination || Vector2.Distance(c.Center,c.Destination)<25f)
        {
            // Gameplay placed-object AI hooks run only when the relationship utility left the creature idle.
            if(TryCentipedeAttractorIdle(c,doc)||TryScavengerGameplayIdle(c,doc))return;
            // AbstractCreature-like roaming target, constauthoring_core to the room and later legalised by pathing.
            Vector2 p=c.Center+new Vector2((float)(rng.NextDouble()*400-200),(float)(rng.NextDouble()*220-110));
            c.Destination=ClampWorld(p,doc);c.HasDestination=true;c.Behavior="Roam";
        }
    }

    private void ApplyLocomotion(RainWorldCreatureInstance c,LevelDocument doc)
    {
        if(c.MainChunk==null)return;
        Vector2 target=c.HasDestination?c.Destination:c.Center;
        if(c.PathIndex<c.Path.Count)target=c.Path[c.PathIndex];
        if(c.PathIndex<c.Path.Count&&Vector2.Distance(c.Center,target)<12f)c.PathIndex++;
        Vector2 dir=SafeNormalize(target-c.Center);
        bool inWater=IsWater(c.MainChunk.Pos,doc);
        bool flight=FamilyFlight(c.Template);
        bool waterOnly=c.Template.WaterRelationship.Equals("WaterOnly",StringComparison.OrdinalIgnoreCase);
        float force=c.MoveForce;
        if(flight)force*=1.35f;if(inWater||waterOnly)force*=1.15f;
        if(!flight&&!inWater&&!waterOnly)dir.Y*=.35f;
        foreach(var ch in c.Chunks)ch.Vel+=dir*force/Math.Max(1,c.Chunks.Count);
        if(!flight&&!inWater&&dir.Y>.15f&&Grounded(c.MainChunk,doc))c.MainChunk.Vel.Y+=Math.Min(4.6f,2.4f+dir.Y*2f);
    }

    private static void CheckVultureFlip(RainWorldCreatureInstance c)
    {
        if(c?.Chunks==null||c.Chunks.Count<4)return;
        Vector2 v=c.Chunks[2].Pos,l2=c.Chunks[0].Pos,l1=c.Chunks[1].Pos;
        float dx=l2.X-l1.X,dy=l2.Y-l1.Y;float den=MathF.Sqrt(dx*dx+dy*dy);
        if(den<.0001f)return;
        float signed=((l2.Y-l1.Y)*v.X-(l2.X-l1.X)*v.Y+l2.X*l1.Y-l2.Y*l1.X)/den;
        if(signed>=0f)return;
        var a=c.Chunks[2];var b=c.Chunks[3];
        (a.Pos,b.Pos)=(b.Pos,a.Pos);(a.Vel,b.Vel)=(b.Vel,a.Vel);(a.LastPos,b.LastPos)=(b.LastPos,a.LastPos);
    }

    private void UpdateChunks(RainWorldCreatureInstance c,LevelDocument doc)
    {
        bool flight=FamilyFlight(c.Template);
        bool vulture=c.Template?.Type is "Vulture" or "KingVulture";
        foreach(var ch in c.Chunks)
        {
            // BodyChunk.Update preserves the previous terrain contact before collision is recomputed.
            // Decoration DustpuffSpawner/SandPuffSpawner read lastContactPoint on this same 40 Hz tick.
            ch.LastContactPoint=ch.ContactPoint;
            ch.ContactPoint=Vector2.Zero;
            // BodyChunk.Update computes sandSubmersion before rotating position history.
            float sandSub=0f;if(ch.Burrow||ch.Buried)sandSub=RainWorldTerrainRuntime.SandSubmersion(doc,ch.Pos,ch.LastPos,ch.Rad);
            ch.LastBuried=ch.Buried;if(ch.Burrow||ch.Buried)ch.Buried=sandSub>.5f;
            ch.LastLastPos=ch.LastPos;ch.LastPos=ch.Pos;
            ch.Submersion=Submersion(ch,doc);
            if(ch.Submersion>0f)
            {
                ch.Vel*=Lerp(1f,c.WaterFriction,ch.Submersion);
                ch.Vel.Y+=c.Gravity*c.Buoyancy*ch.Submersion;
            }
            else ch.Vel*=c.AirFriction;
            bool applyGravity=c.Lizard?.ApplyGravity??true;
            if((!flight||vulture)&&applyGravity)ch.Vel.Y-=c.Gravity;
            else if(flight&&!vulture)ch.Vel*=.995f;
            if(ch.Burrow||ch.Buried)
            {
                // BodyChunk.Update: sand buoyancy cancels gravity with submersion and burrowers use .7 friction.
                ch.Vel.Y+=c.Gravity*sandSub;
                float burrowFriction=(c.Template?.Type is "IndigoLizard" or "PeachLizard") ? .7f : 1f;
                ch.Vel*=Lerp(1f,burrowFriction,sandSub);
            }
            // BodyChunk.Update(): an active TerrainCurve normal suppresses horizontal movement by
            // abs(normal.y) on the following tick before the collision normal is recomputed.
            if(ch.TerrainCurveNormal.LengthSquared()>.000001f)
            {
                ch.Pos.X+=MathF.Abs(ch.TerrainCurveNormal.Y)*ch.Vel.X;
                ch.Pos.Y+=ch.Vel.Y;
            }
            else ch.Pos+=ch.Vel;
            ch.TerrainCurveNormal=Vector2.Zero;

            // BodyChunk.Update() resolves Watcher TerrainManager + baked terrain before
            // BodyChunkConnection.Update(), matching the original ordering.
            ResolveTerrain(ch,c,doc);
            if(ch.SplashStop>0)ch.SplashStop--;
        }
    }

    private static bool FamilyFlight(RainWorldCreatureTemplateInfo t)
    {
        // Runtime mobility is keyed to the realized class, not a best-effort metadata flag.
        // This prevents descendant-template parsing quirks (e.g. lizard breed parameters) from
        // accidentally turning a ground family into a flying creature.
        if(t==null)return false;
        if(t.Type=="Centiwing"||t.Type=="MirosBird")return true;
        return t.Family is "Fly" or "Vulture" or "Cicada" or "Overseer" or "Moth" or "FireSprite" or "SkyWhale" or "RippleSpider";
    }

    private static void ResolveTerrain(RainWorldBodyChunk ch,RainWorldCreatureInstance c,LevelDocument doc)
    {
        // BodyChunk.TerrainRad = max(rad * terrainSqueeze, 1f). Lizards progressively squeeze this
        // radius while a move remains stuck; graphics still use the unsqueezed body radius.
        float tr=MathF.Max(ch.Rad*Math.Clamp(ch.TerrainSqueeze,0f,1f),1f);
        // BodyChunk.CheckVerticalCollision starts with TerrainManager.TrySnapToTerrain before
        // ordinary tile vertical collision. Keep it continuous rather than rasterizing curves.
        if(!ch.Buried)RainWorldTerrainRuntime.ResolveBodyChunk(doc,ch,c,tr);
        float minX=tr,maxX=RainWorldRoomSpace.RuntimeWidth(doc)*TileSize-tr,minY=tr,maxY=RainWorldRoomSpace.RuntimeHeight(doc)*TileSize-tr;
        if(ch.Pos.X<minX){ch.Pos.X=minX;ch.Vel.X=MathF.Abs(ch.Vel.X)*c.Bounce;ch.ContactPoint.X=-1;}
        if(ch.Pos.X>maxX){ch.Pos.X=maxX;ch.Vel.X=-MathF.Abs(ch.Vel.X)*c.Bounce;ch.ContactPoint.X=1;}
        if(ch.Pos.Y<minY){ch.Pos.Y=minY;ch.Vel.Y=MathF.Abs(ch.Vel.Y)*c.Bounce;ch.ContactPoint.Y=-1;}
        if(ch.Pos.Y>maxY){ch.Pos.Y=maxY;ch.Vel.Y=-MathF.Abs(ch.Vel.Y)*c.Bounce;ch.ContactPoint.Y=1;}
        if(ch.Buried)return;
        // Vanilla BodyChunk handles slopes separately behind collideWithSlopes. Cardinal collision must
        // therefore NOT treat a slope tile as a full solid square.
        bool SolidCardinal(Vector2 world,bool falling)
        {
            int wx=(int)MathF.Floor(world.X/TileSize),wy=(int)MathF.Floor(world.Y/TileSize);
            if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,wx,wy))return true;
            int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,wx,wy);
            if(t==0||t is >=2 and <=5)return false;
            if(t==6)return falling;
            return t==1||t==7||t==8||t==9;
        }
        for(int pass=0;pass<2;pass++)
        {
            Vector2 p=ch.Pos;
            if(SolidCardinal(p+new Vector2(0,-tr),true))
            {
                int wy=(int)MathF.Floor((p.Y-tr)/TileSize);float top=(wy+1)*TileSize;
                ch.Pos.Y=top+tr+.01f;if(ch.Vel.Y<0)ch.Vel.Y=-ch.Vel.Y*c.Bounce;ch.Vel.X*=c.SurfaceFriction;ch.ContactPoint.Y=-1;
            }
            if(SolidCardinal(ch.Pos+new Vector2(0,tr),false))
            {
                int wy=(int)MathF.Floor((ch.Pos.Y+tr)/TileSize);float bottom=wy*TileSize;
                ch.Pos.Y=bottom-tr-.01f;if(ch.Vel.Y>0)ch.Vel.Y=-ch.Vel.Y*c.Bounce;ch.ContactPoint.Y=1;
            }
            if(SolidCardinal(ch.Pos+new Vector2(-tr,0),false))
            {
                int wx=(int)MathF.Floor((ch.Pos.X-tr)/TileSize);float right=(wx+1)*TileSize;
                ch.Pos.X=right+tr+.01f;if(ch.Vel.X<0)ch.Vel.X=-ch.Vel.X*c.Bounce;ch.ContactPoint.X=-1;
            }
            if(SolidCardinal(ch.Pos+new Vector2(tr,0),false))
            {
                int wx=(int)MathF.Floor((ch.Pos.X+tr)/TileSize);float left=wx*TileSize;
                ch.Pos.X=left-tr-.01f;if(ch.Vel.X>0)ch.Vel.X=-ch.Vel.X*c.Bounce;ch.ContactPoint.X=1;
            }
            if(ch.CollideWithSlopes)ResolveBodyChunkSlope(ch,tr,c,doc);
        }
    }

    private static void ResolveBodyChunkSlope(RainWorldBodyChunk ch,float tr,RainWorldCreatureInstance c,LevelDocument doc)
    {
        int tx=(int)MathF.Floor(ch.Pos.X/TileSize),ty=(int)MathF.Floor(ch.Pos.Y/TileSize);
        for(int ox=-1;ox<=1;ox++)for(int oy=-1;oy<=1;oy++)
        {
            int x=tx+ox,y=ty+oy;if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))continue;
            int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);if(t<2||t>5)continue;
            Vector2 mid=new((x+.5f)*TileSize,(y+.5f)*TileSize);
            if(MathF.Abs(ch.Pos.X-mid.X)>10f+tr)continue;
            float lx=Math.Clamp(ch.Pos.X-(mid.X-10f),0f,20f);
            float surface=(t==2||t==5)?mid.Y-10f+lx:mid.Y+10f-lx;
            // editor slope rotations 2/3 are floor-facing, 4/5 ceiling-facing. Keep the response
            // one-sided so a body can pass the open half exactly like Room slope collision.
            bool floorFacing=t==2||t==3;
            if(floorFacing)
            {
                if(ch.Pos.Y-tr<surface && ch.LastPos.Y-tr>=surface-.5f)
                {ch.Pos.Y=surface+tr+.01f;if(ch.Vel.Y<0)ch.Vel.Y=-ch.Vel.Y*c.Bounce;ch.Vel.X*=c.SurfaceFriction;ch.ContactPoint.Y=-1;}
            }
            else if(ch.Pos.Y+tr>surface && ch.LastPos.Y+tr<=surface+.5f)
            {ch.Pos.Y=surface-tr-.01f;if(ch.Vel.Y>0)ch.Vel.Y=-ch.Vel.Y*c.Bounce;ch.ContactPoint.Y=1;}
        }
    }

    private static bool Grounded(RainWorldBodyChunk c,LevelDocument doc)=>IsSolid(c.Pos+new Vector2(0,-c.Rad-2f),doc,true);

    private static bool IsSolid(Vector2 world,LevelDocument doc,bool falling)
    {
        if(doc?.Cells==null)return false;
        int wx=(int)MathF.Floor(world.X/TileSize), wy=(int)MathF.Floor(world.Y/TileSize);
        if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,wx,wy))return true;
        // Generic creature navigation has no Sand-burrow permission. TerrainManager Solid and Sand
        // therefore obstruct generic pathing; concrete Indigo/Peach lizards use their dedicated
        // AImap path above and can traverse Sand. BodyChunk physics itself remains continuous.
        int dyn=RainWorldTerrainRuntime.TileAccessibility(doc,wx,wy);if(dyn==8||dyn==9)return true;
        int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,wx,wy);
        if(t==0)return false;
        if(t==6)return falling; // Rain World floor/platform: one-way from above.
        // Slopes are legal terrain surfaces. The standalone collision boundary keeps their tile hull
        // conservative; pathfinding still tags them as Slope movement rather than generic solids.
        return t==1||t==2||t==3||t==4||t==5||t==7||t==8||t==9;
    }

    private static bool IsWater(Vector2 world,LevelDocument doc)
    {
        var atm=RuntimeAtmosphereLayer.Active;
        if(atm?.WaterRuntimeActive==true&&atm.Water!=null)return atm.Water.PointSubmerged(world);
        if(doc==null||!doc.HasWater||doc.WaterLevel<0)return false;
        return world.Y < (doc.WaterLevel+1)*TileSize;
    }

    private static float Submersion(RainWorldBodyChunk c,LevelDocument doc)
    {
        var atm=RuntimeAtmosphereLayer.Active;
        if(atm?.WaterRuntimeActive==true&&atm.Water!=null)return atm.Water.Submersion(c.Pos,c.Rad);
        if(doc==null||!doc.HasWater||doc.WaterLevel<0)return 0f;
        float surface=(doc.WaterLevel+1)*TileSize;
        return Math.Clamp((surface-(c.Pos.Y-c.Rad))/(Math.Max(1f,c.Rad*2f)),0f,1f);
    }

    private static RainWorldCreaturePart AddPart(RainWorldCreatureInstance c,string kind,int anchor,int points,float segment,float gravity=.25f,float damping=.96f,bool collide=true)
    {
        var p=new RainWorldCreaturePart{Kind=kind,AnchorChunk=Math.Clamp(anchor,0,Math.Max(0,c.Chunks.Count-1)),SegmentLength=segment,Gravity=gravity,Damping=damping,Collide=collide};
        Vector2 root=c.Chunks.Count>0?c.Chunks[p.AnchorChunk].Pos:Vector2.Zero;
        for(int i=0;i<Math.Max(1,points);i++){Vector2 q=root+new Vector2((i+1)*segment*.35f,-(i+1)*segment*.2f);p.Points.Add(q);p.LastPoints.Add(q);}
        c.Parts.Add(p);return p;
    }

    private static void AddRadialParts(RainWorldCreatureInstance c,string kind,int anchor,int count,int points,float segment)
    {
        Vector2 root=c.Chunks[anchor].Pos;
        for(int n=0;n<count;n++)
        {
            var p=AddPart(c,kind,anchor,points,segment,.22f,.955f,true);float a=(n/(float)Math.Max(1,count))*MathF.PI*2f;
            for(int i=0;i<p.Points.Count;i++){Vector2 q=root+new Vector2(MathF.Cos(a),MathF.Sin(a))*(segment*(i+1));p.Points[i]=q;p.LastPoints[i]=q;}
        }
    }

    private static void UpdateParts(RainWorldCreatureInstance c,LevelDocument doc)
    {
        foreach(var p in c.Parts)
        {
            if(c.Chunks.Count==0||p.AnchorChunk<0||p.AnchorChunk>=c.Chunks.Count)continue;
            Vector2 root=c.Chunks[p.AnchorChunk].Pos;
            for(int i=0;i<p.Points.Count;i++)
            {
                Vector2 pos=p.Points[i],last=p.LastPoints[i];Vector2 vel=(pos-last)*p.Damping;p.LastPoints[i]=pos;pos+=vel+new Vector2(0,-p.Gravity);p.Points[i]=pos;
            }
            for(int pass=0;pass<3;pass++)
            {
                Vector2 prev=root;
                for(int i=0;i<p.Points.Count;i++)
                {
                    Vector2 d=p.Points[i]-prev;float l=d.Length();if(l>.0001f)p.Points[i]=prev+d/l*p.SegmentLength;
                    if(p.Collide)
                    {
                        // BodyPart/appendage consumers also see Watcher TerrainManager. Use the
                        // continuous surface first, then the existing baked-room fallback.
                        if(RainWorldTerrainRuntime.TrySnapToTerrain(doc,p.Points[i],2f,out Vector2 ps,out _,p.LastPoints[i],false))p.Points[i]=ps;
                        else if(IsSolid(p.Points[i],doc,false))p.Points[i]=Vector2.Lerp(p.Points[i],p.LastPoints[i],.75f);
                    }
                    prev=p.Points[i];
                }
            }
        }
    }

    private static void BuildProceduralParts(RainWorldCreatureInstance c)
    {
        if(c.Chunks.Count==0)return;string f=c.Template.Family,t=c.Template.Type;
        if(f=="Lizard")
        { /* Concrete lizards own LizardGraphics-style limbs/tail/tongue. LizardTemplate debug stays chunk-only. */ }
        else if(f=="Vulture")
        { /* Vulture owns its real neck/tentacles in RainWorldVultureRuntimeState. Do not create the old generic foundation parts. */ }
        else if(f=="Scavenger")
        { for(int i=0;i<2;i++)AddPart(c,"Arm",0,2,9f,.35f,.94f);for(int i=0;i<2;i++)AddPart(c,"Leg",1,2,10f,.4f,.94f); }
        else if(f=="BigSpider"||f=="Spider"||f=="RippleSpider") AddRadialParts(c,"Leg",Math.Min(1,c.Chunks.Count-1),8,2,9f);
        else if(f=="EggBug") AddRadialParts(c,"Leg",Math.Min(1,c.Chunks.Count-1),6,2,8f);
        else if(f=="DropBug") AddRadialParts(c,"Leg",1,6,2,9f);
        else if(f=="Centipede")
        { for(int i=1;i<c.Chunks.Count-1;i+=Math.Max(1,c.Chunks.Count/8)) { AddPart(c,"Leg L",i,2,7f,.2f,.94f);AddPart(c,"Leg R",i,2,7f,.2f,.94f); } }
        else if(f=="Deer") { for(int i=0;i<4;i++)AddPart(c,"Leg",Math.Min(1+i/2,c.Chunks.Count-1),5,13f,.45f,.95f); }
        else if(f=="Tardigrade") AddRadialParts(c,"Leg",0,8,2,7f);
        else if(f=="GrappleSnake") { for(int i=0;i<12;i++)AddPart(c,"Head hook",0,2,6f,.12f,.96f);for(int i=0;i<12;i++)AddPart(c,"Stabilizer",Math.Min(c.Chunks.Count-1,1+i%c.Chunks.Count),2,5f,.12f,.96f); }
        else if(f=="Moth"||f=="Cicada") { AddPart(c,"Wing L",0,4,12f,.05f,.97f,false);AddPart(c,"Wing R",0,4,12f,.05f,.97f,false); }
        else if(f=="MothGrub") { AddPart(c,"Tail",c.Chunks.Count-1,5,7f,.25f,.96f); }
        else if(t=="DaddyLongLegs"||t=="BrotherLongLegs"||t=="TerrorLongLegs"||t=="HunterDaddy"||t=="Inspector") AddRadialParts(c,"Tentacle",0,8,8,10f);
    }

    private void RebuildPath(RainWorldCreatureInstance c,LevelDocument doc)
    {
        c.Path.Clear();c.PathTypes.Clear();c.PathIndex=0;
        if(c.MainChunk==null||doc?.Cells==null)return;
        var start=WorldToTile(c.Lizard!=null?c.MainChunk.Pos:c.Center,doc);var requestedGoal=WorldToTile(c.Destination,doc);var goal=requestedGoal;
        if(start==goal){c.Path.Add(TileCenter(goal));c.PathTypes.Add(RainWorldMovementType.Standard);return;}
        bool fly=FamilyFlight(c.Template);
        bool waterOnly=c.Template.WaterRelationship.Equals("WaterOnly",StringComparison.OrdinalIgnoreCase);
        bool amphib=c.Template.CanSwim||c.Template.WaterRelationship.Equals("Amphibious",StringComparison.OrdinalIgnoreCase)||c.Template.WaterRelationship.Equals("AirAndSurface",StringComparison.OrdinalIgnoreCase);
        var open=new PriorityQueue<(int x,int y),float>();var came=new Dictionary<(int,int),(int,int)>();var cameType=new Dictionary<(int,int),RainWorldMovementType>();var g=new Dictionary<(int,int),float>{{start,0f}};var closed=new HashSet<(int,int)>();
        var best=start;float bestH=MathF.Abs(start.x-requestedGoal.x)+MathF.Abs(start.y-requestedGoal.y);
        open.Enqueue(start,0f);int guard=0;bool exact=false;
        while(open.Count>0&&guard++<Math.Max(512,doc.Width*doc.Height*4))
        {
            var cur=open.Dequeue();if(!closed.Add(cur))continue;float ch=MathF.Abs(cur.x-requestedGoal.x)+MathF.Abs(cur.y-requestedGoal.y);if(ch<bestH){bestH=ch;best=cur;}if(cur==requestedGoal){goal=cur;exact=true;break;}
            var nextNodes=c.Lizard!=null?LizardNeighbors(c,cur,doc):Neighbors(cur,fly,waterOnly,amphib,doc);
            foreach(var n in nextNodes)
            {
                if(closed.Contains(n.tile))continue;float stepCost=n.cost;
                if(c.Template?.Type is "Vulture" or "KingVulture"){int prox=TerrainProximity(n.tile,doc,10);stepCost+=Math.Clamp(6-prox,0,6)*5f;}
                float ng=g[cur]+stepCost;if(g.TryGetValue(n.tile,out float oldCost)&&ng>=oldCost)continue;
                g[n.tile]=ng;came[n.tile]=cur;cameType[n.tile]=n.type;float h=MathF.Abs(n.tile.x-requestedGoal.x)+MathF.Abs(n.tile.y-requestedGoal.y);open.Enqueue(n.tile,ng+h);
            }
        }
        if(!exact)goal=best;
        // LizardPather keeps the AI/AbstractAI destination intact even when the current generation cannot
        // reach it exactly. Follow the closest generated tile for this path, but never overwrite the AI goal.
        // Overwriting Destination here made lizards forget prey/idle targets and repeatedly settle on their own tile.
        if(goal==start){c.Path.Add(TileCenter(start));c.PathTypes.Add(RainWorldMovementType.Standard);c.PathIndex=0;return;}
        if(!came.ContainsKey(goal)){c.Path.Add(TileCenter(start));c.PathTypes.Add(RainWorldMovementType.Standard);c.PathIndex=0;return;}
        var rev=new List<(int x,int y)>();var at=goal;rev.Add(at);int pg=0;
        while(at!=start&&pg++<doc.Width*doc.Height+8){at=came[at];rev.Add(at);}rev.Reverse();
        foreach(var t in rev){c.Path.Add(TileCenter(t));c.PathTypes.Add(t==start?RainWorldMovementType.Standard:(cameType.TryGetValue(t,out var mt)?mt:RainWorldMovementType.Standard));}
        c.PathIndex=c.Path.Count>1?1:0;
    }

    private static IEnumerable<((int x,int y) tile,float cost,RainWorldMovementType type)> Neighbors((int x,int y) p,bool fly,bool waterOnly,bool amphib,LevelDocument doc)
    {
        (int dx,int dy)[] dirs={(1,0),(-1,0),(0,1),(0,-1),(1,1),(-1,1),(1,-1),(-1,-1)};
        foreach(var d in dirs)
        {
            int x=p.x+d.dx,y=p.y+d.dy;if(x<0||x>=doc.Width||y<0||y>=doc.Height)continue;
            Vector2 center=TileCenter((x,y));bool solid=IsSolid(center,doc,false);if(solid)continue;
            bool water=IsWater(center,doc);
            if(waterOnly&&!water)continue;
            if(!amphib&&!fly&&!waterOnly&&water)continue;
            bool diag=d.dx!=0&&d.dy!=0;
            if(!fly&&!water&&!waterOnly)
            {
                bool support=IsSolid(center+new Vector2(0,-11f),doc,true);
                if(!support&&d.dy>=0)continue;
                if(Math.Abs(d.dy)>0&&Math.Abs(d.dx)==0&&!support)continue;
            }
            RainWorldMovementType mt=diag?RainWorldMovementType.OpenDiagonal:(d.dy<0?RainWorldMovementType.DropToFloor:(d.dy>0?RainWorldMovementType.ReachUp:RainWorldMovementType.Standard));
            int terrain=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);if(terrain>=2&&terrain<=5)mt=RainWorldMovementType.Slope;
            float cost=diag?1.4142f:1f;if(water&&!waterOnly)cost+=.15f;
            yield return ((x,y),cost,mt);
        }
    }

    private static int TerrainProximity((int x,int y) tile,LevelDocument doc,int max)
    {
        if(doc?.Cells==null)return 0;
        for(int r=0;r<=max;r++)
        {
            for(int dx=-r;dx<=r;dx++)
            {
                int dy=r-Math.Abs(dx);
                if(TileSolid(tile.x+dx,tile.y+dy,doc)||(dy!=0&&TileSolid(tile.x+dx,tile.y-dy,doc)))return r;
            }
        }
        return max+1;
    }

    private static bool TileSolid(int x,int y,LevelDocument doc)
    {
        if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))return true;
        int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);
        return t==1||t==2||t==3||t==4||t==5||t==7||t==8||t==9;
    }

    private static (int x,int y) WorldToTile(Vector2 p,LevelDocument doc)
    { int w=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),h=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc)); return (Math.Clamp((int)MathF.Floor(p.X/TileSize),0,w-1),Math.Clamp((int)MathF.Floor(p.Y/TileSize),0,h-1)); }
    private static Vector2 TileCenter((int x,int y) p)=>new((p.x+.5f)*TileSize,(p.y+.5f)*TileSize);
    private static Vector2 ClampWorld(Vector2 p,LevelDocument d)=>new(Math.Clamp(p.X,1f,RainWorldRoomSpace.RuntimeWidth(d)*TileSize-1f),Math.Clamp(p.Y,1f,RainWorldRoomSpace.RuntimeHeight(d)*TileSize-1f));
    private static Vector2 SafeNormalize(Vector2 v){float l=v.Length();return l<.0001f?Vector2.Zero:v/l;}
    private static float Lerp(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);

    private static RainWorldBodyChunk AddChunk(RainWorldCreatureInstance c,Vector2 pos,float rad,float mass)
    { var ch=new RainWorldBodyChunk(c.Chunks.Count,pos+new Vector2(c.Chunks.Count*1.5f,0),rad,mass);c.Chunks.Add(ch);return ch; }
    private static void Connect(RainWorldCreatureInstance c,int a,int b,float dist,RainWorldConnectionType type=RainWorldConnectionType.Normal,float elasticity=1f,float weight=-1f)
    { if(a<0||b<0||a>=c.Chunks.Count||b>=c.Chunks.Count)return;c.Connections.Add(new RainWorldBodyChunkConnection(c.Chunks[a],c.Chunks[b],dist,type,elasticity,weight)); }

    private void BuildBody(RainWorldCreatureInstance c,Vector2 pos)
    {
        float bs=Math.Clamp(c.Template.BodySize,.08f,12f);float mass=Math.Max(.08f,bs*.7f);
        c.Gravity=.9f;c.AirFriction=.999f;c.WaterFriction=.96f;c.Buoyancy=.95f;c.Bounce=.1f;c.SurfaceFriction=.4f;c.MoveForce=.55f;
        string t=c.Template.Type,f=c.Template.Family;
        // Constructors below use the literal BodyChunk topology where it was directly recoverable
        // from the 1.11.8 classes; descendants share their realized-class family just like Realize().
        if(f=="Slugcat")
        {
            float m=.7f;AddChunk(c,pos,9f,m/2f);AddChunk(c,pos,8f,m/2f);Connect(c,0,1,17f,RainWorldConnectionType.Normal,1f,.5f);c.SurfaceFriction=.5f;
        }
        else if(f=="Lizard" && IsConcreteLizard(t))
        {
            BuildExactLizardBody(c,pos);
        }
        else if(f=="Lizard")
        {
            // Abstract LizardTemplate/debug type only; concrete breeds never use this fallback.
            float rad=8f,m=Math.Max(.3f,bs)/3f;for(int i=0;i<3;i++)AddChunk(c,pos,rad,m);Connect(c,0,1,17f,RainWorldConnectionType.Normal,.95f,.5f);Connect(c,1,2,17f,RainWorldConnectionType.Normal,.95f,.5f);Connect(c,0,2,20.4f,RainWorldConnectionType.Push,.2f,.5f);c.WaterFriction=.92f;c.Buoyancy=1.06f;c.SurfaceFriction=.5f;
        }
        else if(f=="Fly"||f=="Overseer"||f=="FireSprite")
        { AddChunk(c,pos,Math.Clamp(3.5f+bs*3f,3f,9f),mass);c.Gravity=0f;c.MoveForce=.8f;c.Buoyancy=1f; }
        else if(f=="Leech")
        { AddChunk(c,pos,t=="SeaLeech"?5f:3f,mass);c.Gravity=.5f;c.WaterFriction=.90f;c.Buoyancy=1.1f;c.MoveForce=.75f; }
        else if(f=="Snail")
        { float size=Math.Clamp(bs/.4f,.65f,1.8f);AddChunk(c,pos,4f*size,mass/2f);AddChunk(c,pos,9f*Math.Min(1f,size),mass/2f);Connect(c,0,1,0,RainWorldConnectionType.Pull);Connect(c,0,1,2f*size,RainWorldConnectionType.Push);c.Buoyancy=.8f; }
        else if(t=="TempleGuard")
        {
            // TempleGuard constructor, Assembly-CSharp 1.11.8: five chunks and a complete graph
            // of Normal BodyChunkConnections using the constructor's authored offsets.
            Vector2[] authored={new(0,0),new(-15,10),new(15,10),new(15,-10),new(-15,-10)};
            AddChunk(c,pos,17.5f,4f);
            for(int i=1;i<5;i++)AddChunk(c,pos,9.5f,2f);
            for(int a=0;a<5;a++)for(int b=a+1;b<5;b++)Connect(c,a,b,Vector2.Distance(authored[a],authored[b]),RainWorldConnectionType.Normal,1f,-1f);
            c.AirFriction=.99f;c.Gravity=.9f;c.Bounce=.1f;c.SurfaceFriction=.35f;c.WaterFriction=.9f;c.Buoyancy=.92f;c.MoveForce=.2f;
            InitializeTempleGuardState(c,pos);
        }
        else if(f=="Vulture")
        {
            // Literal Vulture constructor topology from Assembly-CSharp 1.11.8.
            float num=t=="KingVulture"?1.4f:1f;
            bool miros=t=="MirosVulture";
            for(int i=0;i<4;i++)AddChunk(c,pos,9.5f,miros?1.8f:1.2f*num);
            AddChunk(c,pos,6.5f,.3f*num);
            const float distance1=40f,distance2=26f,side=10f;
            Connect(c,0,1,distance2,RainWorldConnectionType.Normal,1f,.5f);
            Connect(c,2,3,distance1,RainWorldConnectionType.Normal,1f,.5f);
            float dA=MathF.Sqrt(side*side+(distance1*.5f)*(distance1*.5f));
            float dB=MathF.Sqrt((distance2-side)*(distance2-side)+(distance1*.5f)*(distance1*.5f));
            Connect(c,2,1,dA,RainWorldConnectionType.Normal,1f,.5f);
            Connect(c,1,3,dA,RainWorldConnectionType.Normal,1f,.5f);
            Connect(c,2,0,dB,RainWorldConnectionType.Normal,1f,.5f);
            Connect(c,3,0,dB,RainWorldConnectionType.Normal,1f,.5f);
            Connect(c,0,4,t=="KingVulture"?70f:60f,RainWorldConnectionType.Pull,.6f,0f);
            if(!miros)Connect(c,4,0,t=="KingVulture"?75f:65f,RainWorldConnectionType.Pull,1f,-1f);
            c.AirFriction=.99f;c.Gravity=.9f;c.Bounce=.1f;c.SurfaceFriction=.35f;c.WaterFriction=.9f;c.Buoyancy=.92f;c.MoveForce=.8f;
            if(t is "Vulture" or "KingVulture")InitializeVultureState(c,pos);
        }
        else if(f=="VultureGrub")
        {
            // VultureGrub constructor from Assembly-CSharp 1.11.8. DeadVultureGrub realizes this same
            // creature and immediately calls VultureGrubState.Die(); the body/physics are unchanged.
            const float num=.25f;
            AddChunk(c,pos,3.5f,num*.5f);   // bodyChunks[0]
            AddChunk(c,pos,3f,num*.25f);   // bodyChunks[1]
            AddChunk(c,pos,3f,num*.25f);   // bodyChunks[2]
            Connect(c,1,0,7f,RainWorldConnectionType.Normal,1f,-1f);
            Connect(c,0,2,7f,RainWorldConnectionType.Normal,1f,-1f);
            Connect(c,1,2,3.5f,RainWorldConnectionType.Push,1f,-1f);
            c.AirFriction=.995f;c.Gravity=.9f;c.Bounce=.1f;c.SurfaceFriction=.1f;c.WaterFriction=.96f;c.Buoyancy=.95f;c.MoveForce=0f;
        }
        else if(f=="Hazer")
        {
            bool dead=c.Dead;const float num=.27f;
            AddChunk(c,pos,dead?3f:3.5f,num*.3f);
            AddChunk(c,pos,dead?3f:4f,num*.5f);
            AddChunk(c,pos,3f,num*.2f);
            Connect(c,1,0,5f,RainWorldConnectionType.Normal,1f,-1f);
            Connect(c,0,2,5f,RainWorldConnectionType.Normal,1f,-1f);
            c.AirFriction=.995f;c.Gravity=.9f;c.Bounce=.1f;c.SurfaceFriction=.1f;c.WaterFriction=.96f;c.Buoyancy=.95f;c.MoveForce=0f;
        }
        else if(f=="JellyFish")
        {
            AddChunk(c,pos,9.5f,.2f);
            c.AirFriction=.999f;c.Gravity=.9f;c.Bounce=.2f;c.SurfaceFriction=.7f;c.WaterFriction=.95f;c.Buoyancy=1.1f;c.MoveForce=0f;
        }
        else if(f=="BigJelly")
        {
            var rr=new Random(c.Seed);
            AddChunk(c,pos,60.5f,70.2f);AddChunk(c,pos+new Vector2(0,-70),17f,20f);
            AddChunk(c,pos,0f,1f);AddChunk(c,pos,0f,1f);
            AddChunk(c,pos+new Vector2(0,10),17f+(float)rr.NextDouble()*6f,.5f);
            AddChunk(c,pos+new Vector2(-10,0),17f+(float)rr.NextDouble()*6f,.5f);
            AddChunk(c,pos+new Vector2(10,0),17f+(float)rr.NextDouble()*6f,.5f);
            Connect(c,0,1,120f,RainWorldConnectionType.Pull,.4f,.3f);
            Connect(c,4,0,50f,RainWorldConnectionType.Pull,.7f,.1f);Connect(c,5,0,50f,RainWorldConnectionType.Pull,.7f,.1f);Connect(c,6,0,50f,RainWorldConnectionType.Pull,.7f,.1f);
            Connect(c,0,2,150f,RainWorldConnectionType.Pull,.1f,1f);Connect(c,0,3,150f,RainWorldConnectionType.Pull,.1f,1f);
            c.AirFriction=.999f;c.Gravity=.9f;c.Bounce=.2f;c.SurfaceFriction=.7f;c.WaterFriction=.95f;c.Buoyancy=0f;c.MoveForce=0f;
        }
        else if(f=="LanternMouse")
        { AddChunk(c,pos,5.5f,mass/2f);AddChunk(c,pos,6f,mass/2f);Connect(c,0,1,12f); }
        else if(f=="Cicada")
        { AddChunk(c,pos,7.5f,mass/2f);AddChunk(c,pos,7f,mass/2f);Connect(c,0,1,14f);c.Gravity=0f;c.MoveForce=.75f; }
        else if(f=="JetFish")
        { AddChunk(c,pos,8.5f,mass/2f);AddChunk(c,pos,8f,mass/2f);Connect(c,0,1,14f);c.Buoyancy=.99f;c.MoveForce=.85f; }
        else if(f=="TubeWorm")
        { AddChunk(c,pos,6f,mass/2f);AddChunk(c,pos,6f,mass/2f);Connect(c,0,1,7f); }
        else if(f=="Scavenger")
        { AddChunk(c,pos,9.5f,.5f);AddChunk(c,pos,7f,.3f);AddChunk(c,pos,5f,.05f);Connect(c,0,1,18f,RainWorldConnectionType.Normal,1f,-1f);Connect(c,0,2,22f,RainWorldConnectionType.Pull,.8f,-1f); }
        else if(f=="BigSpider"||f=="Spider")
        { float num=Math.Max(.2f,mass);AddChunk(c,pos,5f,num*.333333343f);AddChunk(c,pos,9f,num*.6666667f);Connect(c,0,1,t=="SpitterSpider"?25f:15f); }
        else if(f=="EggBug")
        { float num=Math.Max(.2f,mass);AddChunk(c,pos,5f,num*.333333343f);AddChunk(c,pos,8f,num*.6666667f);Connect(c,0,1,t=="FireBug"?24f:12f); }
        else if(f=="DropBug")
        { float num=Math.Max(.2f,mass);AddChunk(c,pos,6f,num*.4f);AddChunk(c,pos,8f,num*.4f);AddChunk(c,pos,6f,num*.2f);Connect(c,0,1,12f);Connect(c,1,2,14f);Connect(c,0,2,8f,RainWorldConnectionType.Push); }
        else if(f=="NeedleWorm")
        {
            int n=t=="SmallNeedleWorm"?3:5;for(int i=0;i<n;i++){float q=n==1?0f:i/(float)(n-1);AddChunk(c,pos,Lerp(2f,5f,q),Lerp(.05f,.15f,q));}for(int a=0;a<n;a++)for(int b=a+1;b<n;b++)Connect(c,a,b,c.Chunks[a].Rad+c.Chunks[b].Rad,RainWorldConnectionType.Push);c.Bounce=.3f;c.Buoyancy=1.05f;
        }
        else if(f=="Centipede")
        {
            int n=t=="RedCentipede"?18:t=="SmallCentipede"?5:Math.Clamp(7+(int)(bs*2.2f),7,17);float cm=Math.Max(.04f,mass/n);for(int i=0;i<n;i++)AddChunk(c,pos,Lerp(4f,8f,MathF.Sin((i+1f)/(n+1f)*MathF.PI)),cm);for(int i=0;i<n-1;i++)Connect(c,i,i+1,c.Chunks[i].Rad+c.Chunks[i+1].Rad*.75f);c.Buoyancy=1f;
        }
        else if(f=="Tardigrade")
        { float s=Math.Clamp(bs/.4f,.6f,2f),cm=.4f*s/4f;for(int i=0;i<4;i++)AddChunk(c,pos,8f*s,cm);for(int i=0;i<3;i++)Connect(c,i,i+1,12f*s);Connect(c,0,2,24f*s,RainWorldConnectionType.Push);Connect(c,1,3,24f*s,RainWorldConnectionType.Push);c.WaterFriction=.9f;c.Buoyancy=.5f; }
        else if(f=="GrappleSnake")
        { int n=8+Math.Abs(c.Seed%8);float cm=Math.Max(.08f,1.1f/n);for(int i=0;i<n;i++)AddChunk(c,pos,Lerp(7f,12f,1f-MathF.Abs(i/(float)(n-1)*2f-1f)),cm);for(int i=0;i<n-1;i++)Connect(c,i,i+1,.75f*(c.Chunks[i].Rad+c.Chunks[i+1].Rad));c.Gravity=.6f;c.WaterFriction=.96f;c.Buoyancy=.95f; }
        else if(f=="Millipede")
        { for(int i=0;i<15;i++)AddChunk(c,pos,8f,.5f/15f);for(int i=0;i<14;i++)Connect(c,i,i+1,12f);c.WaterFriction=.9f;c.Buoyancy=1.2f; }
        else if(f=="Angler")
        { AddChunk(c,pos,25f,2f);AddChunk(c,pos,20f,1.8f);AddChunk(c,pos,15f,1.2f);Connect(c,0,1,20f);Connect(c,1,2,24f);Connect(c,0,2,44f,RainWorldConnectionType.Push);c.AirFriction=.999f;c.WaterFriction=.97f;c.Buoyancy=.9f;c.MoveForce=.9f; }
        else if(f=="RippleSpider")
        { float sm=Math.Clamp(bs,.5f,2f);AddChunk(c,pos,5.5f*sm,mass*.5f);AddChunk(c,pos,6f*sm,mass*.5f);Connect(c,0,1,12f*sm);c.Gravity=.3f;c.WaterFriction=.999f;c.Buoyancy=0f;c.MoveForce=.8f; }
        else if(f=="MothGrub")
        { for(int i=0;i<5;i++)AddChunk(c,pos,8f,1.1f/5f);Connect(c,0,1,12f);Connect(c,1,2,12f);Connect(c,2,3,12f);Connect(c,3,4,12f);Connect(c,0,2,24f,RainWorldConnectionType.Push);Connect(c,1,3,24f,RainWorldConnectionType.Push);Connect(c,2,4,24f,RainWorldConnectionType.Push);Connect(c,0,4,20f,RainWorldConnectionType.Pull,.35f);c.Bounce=.47f;c.SurfaceFriction=.25f;c.Buoyancy=1.3f;c.WaterFriction=.87f; }
        else if(f=="Deer"||f=="SkyWhale")
        { int n=f=="SkyWhale"?8:6;float total=Math.Max(2f,mass*3f);for(int i=0;i<n;i++){float q=i/(float)Math.Max(1,n-1);AddChunk(c,pos,Lerp(22f,10f,q),total/n);}for(int i=0;i<n-1;i++)Connect(c,i,i+1,Math.Max(c.Chunks[i].Rad,c.Chunks[i+1].Rad)*.8f);if(f=="SkyWhale"){c.Gravity=0f;c.MoveForce=.35f;} }
        else
        {
            // Unknown realized class still uses the same BodyChunk/connection substrate; this is
            // deliberately visible in the inspector as a Generic Family body rather than pretending
            // an unported species constructor is exact.
            int n=Math.Clamp((int)MathF.Round(1f+MathF.Sqrt(bs)),1,6);float cm=mass/n;for(int i=0;i<n;i++)AddChunk(c,pos,Math.Clamp(5f+MathF.Sqrt(bs)*2f,4f,20f),cm);for(int i=0;i<n-1;i++)Connect(c,i,i+1,c.Chunks[i].Rad+c.Chunks[i+1].Rad*.6f);c.Behavior="Generic family substrate";
        }
        BuildProceduralParts(c);
    }
}
