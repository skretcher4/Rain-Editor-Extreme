using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal enum RainWorldLizardBehavior { Idle,Hunt,Flee,Fighting,Lurk,FollowFriend,Frustrated,Travelling,GoToSpitPos,Injured,EscapeRain,ReturnPrey,InvestigateSound,ActingOutMission }
internal enum RainWorldLizardTongueState { Hidden,LashingOut,Attached,StuckInTerrain,Retracting }
internal enum RainWorldLizardCosmeticKind { SpineSpikes,BumpHawk,LongShoulderScales,ShortBodyScales,LongHeadScales,TailTuft,TailFin,WingScales,TailGeckoScales,JumpRings,AxolotlGills,Whiskers,Antennae,BodyStripes,SkinkStripes,SkinkSpeckles,BasiliskSlowField,BlizzardHalo,BlizzardBeam,BlizzardSteam,PeachHeadStripes,PeachBackFin,SnowAccumulation }

internal sealed class RainWorldLizardLimbRuntime
{
    public int Index,AnchorChunk; public Vector2 Pos,LastPos,Vel,GrabPos,HuntPos; public float Flip; public int GripCounter; public bool Reaching,Disabled,ExtraLongStep,TerrainContact,ReachedSnapPosition,Retract=true;
}
internal sealed class RainWorldLizardTailRuntime
{
    public Vector2 Pos,LastPos,Vel; public float Rad,ConnectionRad,StretchedRad;
}
internal sealed class RainWorldLizardTongueRuntime
{
    public RainWorldLizardTongueState State=RainWorldLizardTongueState.Hidden;
    public Vector2 Pos,LastPos,Vel; public Vector2[] Segments=Array.Empty<Vector2>(),LastSegments=Array.Empty<Vector2>(); public float[] SegmentRadii=Array.Empty<float>();
    public int Delay,StuckCounter,FallOff; public int AttachedCreatureId=-1;
    public float ReelIn=1f,ReelInSpeed,Range,ElasticRange,TotalRange,LashOutSpeed,ChunkDrag,TerrainDrag,DragElasticity,EmptyElasticity,InvoluntaryReleaseChance,VoluntaryReleaseChance,AttachTerrainChance=.5f,PullAtChunkRatio=1f,DetachMinTerrain=20f,DetachMinCreature=20f,TotRExtraLimit=40f;
    public bool BaseDragOnly,AttachesBackgroundWalls;
    public bool Out=>State!=RainWorldLizardTongueState.Hidden;
}
internal sealed class RainWorldLizardSpitRuntime
{
    public Vector2 Pos,LastPos,Vel; public float MassLeft=1f,DisappearSpeed; public int FallOff; public int StuckCreatureId=-1; public bool Exploded;
    public Vector2[,] Slime=new Vector2[0,0]; public int SlimeCount=>Slime.GetLength(0);
}
internal sealed class RainWorldLizardCosmeticRuntime
{
    public RainWorldLizardCosmeticKind Kind; public int Count=1,Graphic,Segments,ColoredMode; public float A,B,C,ScaleX=1f,Length,Sturdy; public bool Colored;
    public readonly List<Vector2> Points=new(); public readonly List<Vector2> PointVel=new();
    // Source-driven cosmetic layout. X is lateral spine factor, Y is normalized spine position.
    public readonly List<Vector2> ScalePositions=new(); public readonly List<float> ScaleLengths=new(); public readonly List<float> BackwardsFactors=new();
    // Zoop SnowAccumulation source state (16 Futile debris elements; hidden until hypothermia exposure reveals them).
    public string[] DebrisNames=Array.Empty<string>(); public float[] DebrisRotate=Array.Empty<float>(),DebrisSpinePos=Array.Empty<float>(),DebrisAlpha=Array.Empty<float>(); public int DebrisRevealed,DebrisRevealCounter;
}
internal sealed class RainWorldLizardBubbleRuntime
{
    public Vector2 Pos,LastPos,Vel,OriginPoint,LiberatedOrigin,LiberatedOriginVel,LastLiberatedOrigin;
    public float Life=1f,LastLife=1f,HollowNess=1f,LifeWhenFree=1f,Stickiness,Intensity,ExtraSpeed; public int LifeTime=30; public bool Hollow,StuckToOrigin,FreeFloating;
}
internal sealed class RainWorldLizardSmokeRuntime
{
    public Vector2 Pos,LastPos,Vel,LingerPos,LastLingerPos; public float Life=1f,LastLife=1f,LifeTime=60f,Rad=32f,ColorLerp,MoveDir,Stretched,LastStretched; public int Counter; public bool Big,Shield,Blizzard;
}
internal sealed class RainWorldLizardJumpLightRuntime
{
    public Vector2 Pos; public float Life=1f,LastLife=1f,LifeTime=12f,Intensity;
}

internal sealed class RainWorldLizardRuntimeState
{
    public RainWorldLizardBreedRuntimeParams P;
    public RainWorldLizardBehavior Behavior=RainWorldLizardBehavior.Idle;
    public Vector4 EffectColor,BodyColor,CamoColor,IvarBodyColor;
    public float IHeadSize=1f,Fatness=1f,TailLength=1f,TailFatness=1f,TailColor;
    public float RunSpeed,Excitement,Hunger=.5f,Fear,Swim,JawOpen,LastJawOpen,DepthRotation,HeadDepthRotation,Breath,BodyWiggle,ShowDominance,CamoAmount;
    public float Blink,LastBlink,BlackHeadLight,HypothermiaExposure;
    public int BehaviorCounter,IdleCounter,BiteDelay,LoungeDelay,LoungePrepareCounter,LoungeFrame,PostLoungeStun,BodyWiggleCounter,LookFocusDelay,FocusCreatureId=-1,JumpCooldown,SpitCooldown,VoiceCounter,OverrideHeadGraphic=-1,NoGripCounter,LegsGrabbing,FrontLegsGrabbing,HindLegsGrabbing,StuckCounter,CyanJumpPrepare,CyanJumpCounter,CyanJumpTick,BlizzardBeamTimer,BlizzardTargetInView,SnakeTicker;
    public int SpitRandomCycle,SpitDontWantCounter,SpitWantCounter,GoToSpitPosCounter,LurkResampleCounter; public float SpitGeneralAimUp=.5f,LurkScore=-100000f;
    public bool Lunging,Jumping,BlackSalamander,BlizzardOpenShield;
    public Vector2 LookPos,LimbsAimFor,TailDirection,Head,HeadLast,HeadVel,JumpDir,LoungeDir,LurkPos,LastCenter,CyanJumpGoal;
    public Vector2[] PositionHistory=new Vector2[40]; public int PositionHistoryIndex,PositionHistoryCount;
    public Vector2 CyanJumpVelocity,CyanJumpLandingDir; public float CyanJumpPower; public int CyanJumpExpectedTick; public bool CyanJumpGrabWhenLanding;
    public readonly List<RainWorldLizardLimbRuntime> Limbs=new();
    public readonly List<RainWorldLizardTailRuntime> Tail=new();
    public RainWorldLizardTongueRuntime Tongue;
    public readonly List<RainWorldLizardSpitRuntime> Spits=new();
    public readonly List<RainWorldLizardCosmeticRuntime> Cosmetics=new();
    public readonly List<RainWorldLizardBubbleRuntime> Bubbles=new();
    public readonly List<RainWorldLizardSmokeRuntime> Smoke=new();
    public readonly List<RainWorldLizardJumpLightRuntime> JumpLights=new();
    // Watcher modules / family-special runtime state.
    public float BasiliskField,BlizzardCharge,BlizzardBeam,BlizzardSteam,BlizzardShieldSpin,IndigoMud,PeachBurrow,BasiliskSinCounter; public Vector2 BasiliskSmoothedVel,BlizzardBeamHitPos;
    public float BlizzardBeamSize,BlizzardLastBeamSize,BlizzardHaloHeat; public int BlizzardBeamWibble,BlizzardHaloWibble; public readonly float[] BlizzardHeatersHeat=new float[3];
    public int YellowCallCounter;
    // Lizard.Act / StuckTracker / footing state used by the standalone LizardPather adapter.
    public bool ApplyGravity=true;
    public int InAllowedTerrainCounter,TimeSpentTryingMove;
    public float DesperationSmoother,StraightenOutNeeded;
    public Vector2 LastProgressCenter;
    public readonly List<(RainWorldMovementType type,int sx,int sy,int dx,int dy)> MoveBacklog=new();
    public int IdleRestlessness,IdleSpotWinStreak,UnableToFindComfortablePosition;
    // Lizard.Act / LizardPather current connection state. These are local-room adapters for the
    // vanilla followingConnection + upcomingConnections chain that drives procedural locomotion.
    public RainWorldMovementType FollowingType=RainWorldMovementType.Standard;
    public Vector2 FollowingStart,FollowingDest;
    public bool NarrowUpcoming,ClimbUpcoming,ShortcutUpcoming,BurrowUpcoming;
}


internal sealed partial class RainWorldCreatureRuntime
{
    private static bool IsConcreteLizard(string t)=>t is "PinkLizard" or "GreenLizard" or "BlueLizard" or "YellowLizard" or "WhiteLizard" or "RedLizard" or "BlackLizard" or "Salamander" or "CyanLizard" or "SpitLizard" or "EelLizard" or "ZoopLizard" or "TrainLizard" or "BlizzardLizard" or "BasiliskLizard" or "IndigoLizard" or "PeachLizard";
    private static float LScurve(float x,float k){x=x*2f-1f;if(x<0f){x=MathF.Abs(1f+x);return k*x/(k-x+1f)*.5f;}k=-1f-k;return .5f+k*x/(k-x+1f)*.5f;}
    private static float LElasticIn(float p){return -MathF.Pow(2f,10f*(p-1f))*MathF.Sin((p-1.1f)*2f*MathF.PI/.4f);}
    private static float LElasticOut(float p){return MathF.Pow(2f,-10f*p)*MathF.Sin((p-.1f)*2f*MathF.PI/.4f)+1f;}
    private static float LizardSnakeCoil(RainWorldLizardRuntimeState s){float n=MathF.Abs(MathF.Sin(s.SnakeTicker/60f*MathF.PI));return n<.6f?LElasticIn(n/.6f):LElasticOut((n-.6f)/.4f);}
    private static float LRandomDeviation(Random r,float k)=>LScurve((float)r.NextDouble()*.5f,k)*2f*(r.NextDouble()<.5?-1f:1f);
    private static float LClampedVariation(Random r,float b,float dev,float k)=>Math.Clamp(b+LRandomDeviation(r,k)*dev,0f,1f);
    private static float LWrappedVariation(Random r,float b,float dev,float k){float f=b+LRandomDeviation(r,k)*dev+1f;return f-MathF.Floor(f);}
    private static Vector4 LHsl(float h,float s,float l)
    {
        h-=MathF.Floor(h);float c=(1f-MathF.Abs(2f*l-1f))*s,x=c*(1f-MathF.Abs((h*6f)%2f-1f)),m=l-c*.5f;Vector3 v;
        float q=h*6f;if(q<1)v=new(c,x,0);else if(q<2)v=new(x,c,0);else if(q<3)v=new(0,c,x);else if(q<4)v=new(0,x,c);else if(q<5)v=new(x,0,c);else v=new(c,0,x);return new(v.X+m,v.Y+m,v.Z+m,1f);
    }
    private static Vector4 LColorLerp(Vector4 a,Vector4 b,float t)=>Vector4.Lerp(a,b,Math.Clamp(t,0f,1f));

    private void BuildExactLizardBody(RainWorldCreatureInstance c,Vector2 pos)
    {
        var p=RainWorldLizardBreedsPort.Get(c.Template.Type);if(p==null)return;
        float rad=8f*p.BodySizeFac*p.BodyRadFac,m=p.BodyMass/3f;
        for(int i=0;i<3;i++)AddChunk(c,pos,rad,m);
        float d=17f*p.BodyLengthFac*((p.BodySizeFac+1f)/2f);
        Connect(c,0,1,d,RainWorldConnectionType.Normal,.95f,.5f);Connect(c,1,2,d,RainWorldConnectionType.Normal,.95f,.5f);Connect(c,0,2,d*(1f+p.BodyStiffnes),RainWorldConnectionType.Push,1f-Lerp(.9f,.5f,p.BodyStiffnes),.5f);
        c.AirFriction=.999f;c.Gravity=.9f;c.Bounce=.1f;c.SurfaceFriction=.5f;c.WaterFriction=.92f;c.Buoyancy=p.Swimmer?.92f:1.06f;c.MoveForce=.55f;
        InitializeLizardState(c,pos,p);
    }

    private void InitializeLizardState(RainWorldCreatureInstance c,Vector2 pos,RainWorldLizardBreedRuntimeParams p)
    {
        var r=new Random(c.Seed);var s=new RainWorldLizardRuntimeState{P=p};c.Lizard=s;
        float d=c.Connections[0].Distance;
        c.Chunks[0].Pos=c.Chunks[0].LastPos=c.Chunks[0].LastLastPos=pos+new Vector2(d,0);c.Chunks[1].Pos=c.Chunks[1].LastPos=c.Chunks[1].LastLastPos=pos;c.Chunks[2].Pos=c.Chunks[2].LastPos=c.Chunks[2].LastLastPos=pos-new Vector2(d,0);
        s.EffectColor=LizardEffectColor(c.Template.Type,p,r);s.BodyColor=s.EffectColor;s.CamoColor=s.EffectColor;s.IvarBodyColor=Vector4.Zero;s.BlackSalamander=r.NextDouble()<1.0/3.0;s.LastCenter=c.Center;s.LurkPos=c.Center;s.CyanJumpGoal=c.Center;s.Blink=s.LastBlink=(float)r.NextDouble();s.SpitRandomCycle=r.Next(100,800);
        for(int hi=0;hi<s.PositionHistory.Length;hi++)s.PositionHistory[hi]=c.Center;
        // LizardGraphics ctor DLC individual body color. SpitLizard is the Caramel lizard.
        if(c.Template.Type=="SpitLizard")
        {
            float light=Lerp(.7f,1f,(float)r.NextDouble());float hue=Lerp(.075f,.125f,(float)r.NextDouble());float sat=light>=.8f?Lerp(.4f,.9f,(float)r.NextDouble()):Lerp(.3f,.5f,(float)r.NextDouble());s.IvarBodyColor=LHsl(hue,sat,light);
            if(light>=.8f)s.EffectColor=LHsl(LWrappedVariation(r,.1f,.03f,.2f),.55f,LClampedVariation(r,.55f,.05f,.2f));
        }
        else if(c.Template.Type=="ZoopLizard")s.IvarBodyColor=Vector4.One;
        // LizardGraphics constructor: Caramel/Spit overrides only the upper-head element to graphic 4 (75%) or 3 (25%).
        if(c.Template.Type=="SpitLizard")s.OverrideHeadGraphic=r.NextDouble()>=.25?4:3;
        // LizardGraphics.GenerateIvars() verbatim distributions.
        s.IHeadSize=LClampedVariation(r,.5f,.07f,.5f)*2f;if(r.NextDouble()<.5)s.IHeadSize=1f;
        s.Fatness=LClampedVariation(r,.5f,.12f,.5f)*2f;s.TailLength=LClampedVariation(r,.5f,.2f,.3f)*2f;s.TailFatness=LClampedVariation(r,.45f,.1f,.3f)*2f;s.TailColor=0f;
        if(c.Template.Type!="WhiteLizard"&&r.NextDouble()>.5)s.TailColor=(float)r.NextDouble();
        if(c.Template.Type=="RedLizard"){s.Fatness=Math.Min(1f,s.Fatness);s.TailFatness=Math.Min(1f,s.TailFatness);}else if(c.Template.Type=="BlackLizard")s.Fatness=LClampedVariation(r,.45f,.06f,.5f)*2f;else if(c.Template.Type is "SpitLizard" or "ZoopLizard"){s.Fatness=Math.Min(.8f,s.Fatness);s.TailFatness=Math.Min(.9f,s.TailFatness);}
        int limbCount=c.Template.Type=="SpitLizard"?6:4;for(int i=0;i<limbCount;i++){int anchor=limbCount==6?i/2:(i<2?0:2);var l=new RainWorldLizardLimbRuntime{Index=i,AnchorChunk=anchor,Pos=c.Chunks[anchor].Pos,LastPos=c.Chunks[anchor].Pos};s.Limbs.Add(l);}
        for(int i=0;i<p.TailSegments;i++)
        {
            float rd=8f*p.BodySizeFac*((p.TailSegments-i)/(float)p.TailSegments);float con=((i>0?8f:16f)+rd)*.5f*(p.TailLengthFactor*s.TailLength);
            if(c.Template.Type=="CyanLizard"){float f=InvLerp(0,p.TailSegments-1,i);rd+=MathF.Sin(MathF.Pow(f,.7f)*MathF.PI)*2.5f;rd*=1f-MathF.Sin(InvLerp(0,.4f,f)*MathF.PI)*.5f;}
            else if(c.Template.Type=="IndigoLizard"){float f=InvLerp(0,p.TailSegments-1,i);rd+=MathF.Sin(MathF.Pow(f,.7f)*MathF.PI)*4f*(1f-.2f*f);}
            Vector2 tp=c.Chunks[2].Pos-new Vector2(con*(i+1),0);s.Tail.Add(new RainWorldLizardTailRuntime{Pos=tp,LastPos=tp,Rad=rd,ConnectionRad=con,StretchedRad=rd});
        }
        s.Head=c.Chunks[0].Pos+new Vector2(11f*p.HeadSize,0);s.HeadLast=s.Head;s.LookPos=c.Destination;s.LimbsAimFor=c.Destination;s.TailDirection=LRandomUnit(r)*(float)r.NextDouble();s.LastProgressCenter=c.Center;
        foreach(var limb in s.Limbs){Vector2 anchor=c.Chunks[limb.AnchorChunk].Pos;limb.HuntPos=limb.GrabPos=anchor;limb.Pos=limb.LastPos=anchor;limb.Vel=Vector2.Zero;}
        if(p.Tongue){s.Tongue=CreateLizardTongue(c,p,s,r);}
        GenerateLizardCosmetics(c,s,r);
        ConfigureLizardCosmetics(c,s,r);
        s.CamoAmount=c.Template.Type=="WhiteLizard"?1f:0f;
    }

    private static Vector2 LRandomUnit(Random r){float a=(float)r.NextDouble()*MathF.PI*2f;return new(MathF.Cos(a),MathF.Sin(a));}
    private static Vector4 LizardEffectColor(string type,RainWorldLizardBreedRuntimeParams p,Random r)
    {
        return type switch
        {
            "PinkLizard"=>LHsl(LWrappedVariation(r,.87f,.1f,.6f),1f,LClampedVariation(r,.5f,.15f,.1f)),
            "GreenLizard"=>LHsl(LWrappedVariation(r,.32f,.1f,.6f),1f,LClampedVariation(r,.5f,.15f,.1f)),
            "BlueLizard"=>LHsl(LWrappedVariation(r,.57f,.08f,.6f),1f,LClampedVariation(r,.5f,.15f,.1f)),
            "YellowLizard"=>LHsl(LWrappedVariation(r,.1f,.05f,.6f),1f,LClampedVariation(r,.5f,.15f,.1f)),
            "Salamander"=>LHsl(LWrappedVariation(r,.9f,.15f,.6f),1f,LClampedVariation(r,.4f,.15f,.2f)),
            "RedLizard"=>LHsl(LWrappedVariation(r,1f/400f,.02f,.6f),1f,LClampedVariation(r,.5f,.15f,.1f)),
            "CyanLizard"=>LHsl(LWrappedVariation(r,.49f,.04f,.6f),1f,LClampedVariation(r,.5f,.15f,.1f)),
            "SpitLizard"=>LHsl(LWrappedVariation(r,.1f,.03f,.2f),.55f,LClampedVariation(r,.55f,.36f,.2f)),
            "BlizzardLizard"=>LHsl(LWrappedVariation(r,.6f,.05f,.44f),LClampedVariation(r,.3f,.05f,.85f),LClampedVariation(r,.58f,.05f,.85f)),
            "BasiliskLizard"=>LColorLerp(LHsl(LWrappedVariation(r,.11f,.06f,.44f),1f,LClampedVariation(r,.5f,.15f,.1f)),Vector4.UnitW,.85f),
            "IndigoLizard"=>LHsl(LWrappedVariation(r,.7f,.08f,.6f),1f,LClampedVariation(r,.52f,.15f,.1f)),
            "PeachLizard"=>LHsl(LWrappedVariation(r,1f,.07f,.5f),1f,LClampedVariation(r,.7f,.07f,.1f)),
            _=>p.StandardColor
        };
    }

    private static RainWorldLizardTongueRuntime CreateLizardTongue(RainWorldCreatureInstance c,RainWorldLizardBreedRuntimeParams p,RainWorldLizardRuntimeState s,Random r)
    {
        // LizardTongue constructor (1.11.8) -- keep values breed-exact.
        var t=new RainWorldLizardTongueRuntime
        {
            Pos=c.MainChunk.Pos,LastPos=c.MainChunk.Pos,Delay=p.TongueWarmUp,
            AttachTerrainChance=.5f,PullAtChunkRatio=1f,DetachMinTerrain=20f,DetachMinCreature=20f,TotRExtraLimit=40f
        };
        switch(c.Template.Type)
        {
            case "WhiteLizard": t.Range=540f;t.ElasticRange=.1f;t.LashOutSpeed=30f;t.ReelInSpeed=1f/300f;t.ChunkDrag=0;t.TerrainDrag=0;t.DragElasticity=.05f;t.EmptyElasticity=.01f;t.InvoluntaryReleaseChance=.000125f;t.VoluntaryReleaseChance=.05f;break;
            case "Salamander": t.Range=140f;t.ElasticRange=.55f;t.LashOutSpeed=16f;t.ReelInSpeed=.000625f;t.ChunkDrag=.01f;t.TerrainDrag=.01f;t.DragElasticity=.1f;t.EmptyElasticity=.8f;t.InvoluntaryReleaseChance=1f/400f;t.VoluntaryReleaseChance=.0125f;break;
            case "BlueLizard": t.Range=190f;t.ElasticRange=0f;t.LashOutSpeed=26f;t.ReelInSpeed=0f;t.ChunkDrag=.04f;t.TerrainDrag=.04f;t.DragElasticity=0;t.EmptyElasticity=.07f;t.InvoluntaryReleaseChance=1f/300f;t.VoluntaryReleaseChance=1f;t.BaseDragOnly=true;break;
            case "CyanLizard": t.Range=140f;t.ElasticRange=.55f;t.LashOutSpeed=16f;t.ReelInSpeed=1f/500f;t.ChunkDrag=.01f;t.TerrainDrag=.01f;t.DragElasticity=.1f;t.EmptyElasticity=.8f;t.InvoluntaryReleaseChance=.005f;t.VoluntaryReleaseChance=.02f;break;
            case "RedLizard": t.Range=340f;t.ElasticRange=.1f;t.LashOutSpeed=37f;t.ReelInSpeed=.00433333358f;t.ChunkDrag=0;t.TerrainDrag=0;t.DragElasticity=.05f;t.EmptyElasticity=.01f;t.InvoluntaryReleaseChance=1f;t.VoluntaryReleaseChance=1f;break;
            case "ZoopLizard": t.Range=280f;t.ElasticRange=.1f;t.LashOutSpeed=30f;t.ReelInSpeed=1f/500f;t.ChunkDrag=.1f;t.TerrainDrag=.05f;t.DragElasticity=.02f;t.EmptyElasticity=.003f;t.InvoluntaryReleaseChance=1f/400f;t.VoluntaryReleaseChance=.005f;t.BaseDragOnly=true;t.AttachesBackgroundWalls=true;t.AttachTerrainChance=1f;t.PullAtChunkRatio=.05f;t.DetachMinTerrain=60f;t.TotRExtraLimit=80f;break;
            case "IndigoLizard": t.Range=200f;t.ElasticRange=.55f;t.LashOutSpeed=20f;t.ReelInSpeed=1f/500f;t.ChunkDrag=.01f;t.TerrainDrag=.01f;t.DragElasticity=.1f;t.EmptyElasticity=.8f;t.InvoluntaryReleaseChance=.005f;t.VoluntaryReleaseChance=.02f;break;
            case "PeachLizard": t.Range=140f;t.ElasticRange=.55f;t.LashOutSpeed=16f;t.ReelInSpeed=1f/500f;t.ChunkDrag=.01f;t.TerrainDrag=.01f;t.DragElasticity=.1f;t.EmptyElasticity=.8f;t.InvoluntaryReleaseChance=.005f;t.VoluntaryReleaseChance=.02f;break;
            default: t.Range=Math.Max(1f,p.TongueAttackRange);t.ElasticRange=.55f;t.LashOutSpeed=16f;t.ReelInSpeed=1f/500f;t.ChunkDrag=.01f;t.TerrainDrag=.01f;t.DragElasticity=.1f;t.EmptyElasticity=.8f;t.InvoluntaryReleaseChance=.005f;t.VoluntaryReleaseChance=.02f;break;
        }
        t.TotalRange=t.Range*1.1f;
        int segCount=Math.Max(2,p.TongueSegments);
        t.Segments=new Vector2[segCount];t.LastSegments=new Vector2[segCount];t.SegmentRadii=new float[segCount];
        for(int i=0;i<segCount;i++)t.Segments[i]=t.LastSegments[i]=c.MainChunk.Pos;
        return t;
    }
    private static void AddLCos(RainWorldLizardRuntimeState s,RainWorldLizardCosmeticKind k,int count=1,float a=0,float b=0,float c=0)=>s.Cosmetics.Add(new RainWorldLizardCosmeticRuntime{Kind=k,Count=count,A=a,B=b,C=c});
    private static float LizardBodyLength(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s)
    {
        float body=11f*s.P.HeadSize*.5f;foreach(var cn in c.Connections)body+=cn.Distance;return body;
    }
    private static float LizardBodyAndTailLength(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s)
    {
        float v=LizardBodyLength(c,s);foreach(var t in s.Tail)v+=t.ConnectionRad;return Math.Max(1f,v);
    }
    private static void CosmeticPatch(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,RainWorldLizardCosmeticRuntime co,Random r,float start,int count,float max,float exponent)
    {
        float body=LizardBodyLength(c,s),total=LizardBodyAndTailLength(c,s),end=Lerp(start+.1f,Math.Max(start+.2f,max),MathF.Pow((float)r.NextDouble(),exponent));
        for(int i=0;i<count;i++){float a=(float)r.NextDouble()*MathF.PI*2f,mag=(float)r.NextDouble();Vector2 v=new(MathF.Cos(a)*mag,MathF.Sin(a)*mag);co.ScalePositions.Add(new Vector2(v.X,Lerp(start*body/total,end*body/total,(v.Y+1f)*.5f)));}
    }
    private static void CosmeticTwoLines(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,RainWorldLizardCosmeticRuntime co,Random r,float start,float max,float exponent,float spacing)
    {
        float total=LizardBodyAndTailLength(c,s),end=Lerp(start+.1f,Math.Max(start+.2f,max),MathF.Pow((float)r.NextDouble(),exponent)),sp=Lerp(2f,9f,(float)r.NextDouble());if(c.Template.Type=="BlueLizard")sp=2f;int rows=Math.Max(3,(int)(end*total/Math.Max(.001f,sp*spacing)));
        for(int i=0;i<rows;i++){float y=Lerp(0,end,i/(float)Math.Max(1,rows-1)),x=.6f+.4f*MathF.Sin(i/(float)Math.Max(1,rows-1)*MathF.PI);co.ScalePositions.Add(new Vector2(x,y));co.ScalePositions.Add(new Vector2(-x,y));}
    }
    private static void CosmeticSegments(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,RainWorldLizardCosmeticRuntime co,Random r,float start,float max,float exponent)
    {
        float total=LizardBodyAndTailLength(c,s),end=Lerp(start+.1f,Math.Max(start+.2f,max),MathF.Pow((float)r.NextDouble(),exponent)),spacing=Lerp(7f,14f,(float)r.NextDouble());if(c.Template.Type=="RedLizard")spacing=Math.Min(spacing,11f)*.75f;int rows=Math.Max(3,(int)(end*total/Math.Max(.001f,spacing))),cols=r.Next(1,4)*2;
        for(int i=0;i<rows;i++){float y=Lerp(0,end,i/(float)Math.Max(1,rows-1)),width=.6f+.6f*MathF.Sin(i/(float)Math.Max(1,rows-1)*MathF.PI);for(int j=0;j<cols;j++)co.ScalePositions.Add(new Vector2(width*Lerp(-1f,1f,j/(float)Math.Max(1,cols-1)),y));}
    }
    private static void MoveScaleLayoutToHead(RainWorldLizardCosmeticRuntime co)
    {
        if(co.ScalePositions.Count==0)return;float min=co.ScalePositions.Min(v=>v.Y);if(min<=.07f)return;float off=min-.07f;for(int i=0;i<co.ScalePositions.Count;i++)co.ScalePositions[i]=new Vector2(co.ScalePositions[i].X,co.ScalePositions[i].Y-off);
    }
    private static void MoveScaleLayoutToTail(RainWorldLizardCosmeticRuntime co)
    {
        if(co.ScalePositions.Count==0)return;float max=co.ScalePositions.Max(v=>v.Y),off=.9f-max;for(int i=0;i<co.ScalePositions.Count;i++)co.ScalePositions[i]=new Vector2(co.ScalePositions[i].X,co.ScalePositions[i].Y+off);
    }
    private static void GenerateLizardCosmetics(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,Random r)
    {
        string t=c.Template.Type;int n=0;bool longShoulder=false,shortScales=false;
        // LizardGraphics constructor source ordering / probabilities. Geometry is generated later by kind.
        if(t=="EelLizard")
        {
            AddLCos(s,RainWorldLizardCosmeticKind.AxolotlGills);AddLCos(s,RainWorldLizardCosmeticKind.TailGeckoScales);
            if(r.NextDouble()<.75){AddLCos(s,RainWorldLizardCosmeticKind.LongShoulderScales);AddLCos(s,RainWorldLizardCosmeticKind.TailFin);}else{AddLCos(s,RainWorldLizardCosmeticKind.ShortBodyScales);if(r.NextDouble()<.75)AddLCos(s,RainWorldLizardCosmeticKind.TailFin);else AddLCos(s,RainWorldLizardCosmeticKind.TailTuft);}
        }
        if(t=="ZoopLizard"){AddLCos(s,r.NextDouble()>=.175?RainWorldLizardCosmeticKind.SpineSpikes:RainWorldLizardCosmeticKind.WingScales);AddLCos(s,RainWorldLizardCosmeticKind.TailTuft);}
        if(t=="CyanLizard")
        {
            if(r.NextDouble()<.75)AddLCos(s,RainWorldLizardCosmeticKind.WingScales);
            AddLCos(s,r.NextDouble()>=.5||s.TailColor!=0?RainWorldLizardCosmeticKind.TailGeckoScales:RainWorldLizardCosmeticKind.TailTuft);AddLCos(s,RainWorldLizardCosmeticKind.JumpRings);return;
        }
        if(t=="WhiteLizard")
        {
            double q=r.NextDouble();if(q<.4)AddLCos(s,RainWorldLizardCosmeticKind.BumpHawk);else if(r.NextDouble()<.4)AddLCos(s,RainWorldLizardCosmeticKind.ShortBodyScales);else if(r.NextDouble()<.2)AddLCos(s,RainWorldLizardCosmeticKind.LongShoulderScales);else if(r.NextDouble()<.2)AddLCos(s,RainWorldLizardCosmeticKind.LongHeadScales);if(r.NextDouble()<.5)AddLCos(s,RainWorldLizardCosmeticKind.TailTuft);return;
        }
        if(t=="IndigoLizard"){AddLCos(s,RainWorldLizardCosmeticKind.SkinkStripes);AddLCos(s,RainWorldLizardCosmeticKind.SkinkSpeckles);}
        else if(t=="SpitLizard"&&r.NextDouble()<.6){AddLCos(s,RainWorldLizardCosmeticKind.BodyStripes);n++;}
        else if(r.NextDouble()<.06666667 || (t=="GreenLizard"&&r.NextDouble()<.8) || (t=="BlackLizard"&&r.NextDouble()<.7)){AddLCos(s,RainWorldLizardCosmeticKind.SpineSpikes);n++;}
        else if(r.NextDouble()<.033333335&&t!="SpitLizard"){AddLCos(s,RainWorldLizardCosmeticKind.BumpHawk);n++;}
        else if((r.NextDouble()<.04761905||(t=="PinkLizard"&&r.NextDouble()<.5)||(t=="RedLizard"&&r.NextDouble()<.9))&&t!="Salamander"){AddLCos(s,RainWorldLizardCosmeticKind.LongShoulderScales);longShoulder=true;n++;}
        else if((r.NextDouble()<.0625||(t=="BlueLizard"&&r.NextDouble()<.5))&&t!="Salamander"){AddLCos(s,RainWorldLizardCosmeticKind.ShortBodyScales);shortScales=true;n++;}
        else if(t=="GreenLizard"&&r.NextDouble()<.5){AddLCos(s,RainWorldLizardCosmeticKind.ShortBodyScales);shortScales=true;n++;}
        if(t!="Salamander"&&t!="IndigoLizard")
        {
            if(t=="SpitLizard"&&r.NextDouble()<.5)AddLCos(s,RainWorldLizardCosmeticKind.TailTuft);
            else if(r.NextDouble()<.11111111 || (n==0&&r.NextDouble()<.7) || (t=="PinkLizard"&&r.NextDouble()<.6) || (t=="BlueLizard"&&r.NextDouble()<.96))AddLCos(s,RainWorldLizardCosmeticKind.TailTuft);
            else if(n<2&&t=="GreenLizard"&&r.NextDouble()<.7){if(r.NextDouble()<.5||longShoulder||shortScales)AddLCos(s,RainWorldLizardCosmeticKind.TailTuft);else{AddLCos(s,RainWorldLizardCosmeticKind.LongShoulderScales);longShoulder=true;n++;}}
        }
        if(r.NextDouble()<(n==0?.7:.1)&&t!="Salamander"&&t!="YellowLizard"&&t!="IndigoLizard"&&((!longShoulder&&r.NextDouble()<.9)||r.NextDouble()<.033333335))AddLCos(s,RainWorldLizardCosmeticKind.LongHeadScales);
        if(t=="Salamander"){AddLCos(s,RainWorldLizardCosmeticKind.AxolotlGills);AddLCos(s,RainWorldLizardCosmeticKind.TailFin);}
        else if(t=="BlackLizard")AddLCos(s,RainWorldLizardCosmeticKind.Whiskers);
        else if(t=="YellowLizard"){AddLCos(s,RainWorldLizardCosmeticKind.Antennae);if(n==0&&r.NextDouble()<.6){AddLCos(s,RainWorldLizardCosmeticKind.ShortBodyScales);n++;}}
        else if(t is "RedLizard" or "TrainLizard"){AddLCos(s,RainWorldLizardCosmeticKind.LongShoulderScales);AddLCos(s,RainWorldLizardCosmeticKind.SpineSpikes);AddLCos(s,r.NextDouble()>=.5?RainWorldLizardCosmeticKind.TailTuft:RainWorldLizardCosmeticKind.TailFin);}
        else if(t=="BasiliskLizard")
        {
            AddLCos(s,RainWorldLizardCosmeticKind.BumpHawk);AddLCos(s,RainWorldLizardCosmeticKind.TailGeckoScales,2);for(int i=0;i<9;i++){AddLCos(s,RainWorldLizardCosmeticKind.ShortBodyScales);AddLCos(s,RainWorldLizardCosmeticKind.TailTuft);}AddLCos(s,RainWorldLizardCosmeticKind.LongHeadScales);AddLCos(s,RainWorldLizardCosmeticKind.BasiliskSlowField);AddLCos(s,RainWorldLizardCosmeticKind.SkinkSpeckles);
        }
        else if(t=="BlizzardLizard")
        {
            AddLCos(s,RainWorldLizardCosmeticKind.LongHeadScales);for(int i=0;i<8;i++)if(r.NextDouble()<.5)AddLCos(s,RainWorldLizardCosmeticKind.ShortBodyScales);for(int i=0;i<5;i++){if(r.NextDouble()<.5)AddLCos(s,RainWorldLizardCosmeticKind.AxolotlGills);if(r.NextDouble()<.8)AddLCos(s,RainWorldLizardCosmeticKind.SpineSpikes);}AddLCos(s,RainWorldLizardCosmeticKind.TailTuft,10);AddLCos(s,RainWorldLizardCosmeticKind.BlizzardHalo);AddLCos(s,RainWorldLizardCosmeticKind.BlizzardBeam);AddLCos(s,RainWorldLizardCosmeticKind.BlizzardSteam);
        }
        else if(t=="PeachLizard"){AddLCos(s,RainWorldLizardCosmeticKind.PeachHeadStripes);AddLCos(s,RainWorldLizardCosmeticKind.TailFin);AddLCos(s,RainWorldLizardCosmeticKind.PeachBackFin);}
        if(n==0&&t=="SpitLizard")AddLCos(s,RainWorldLizardCosmeticKind.BumpHawk);
        // DLC source adds Zoop snow after all other cosmetics, not inside its exclusive prefix.
        if(t=="ZoopLizard")AddLCos(s,RainWorldLizardCosmeticKind.SnowAccumulation);
    }

    private static void ConfigureLizardCosmetics(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,Random r)
    {
        int inheritedGraphic=-1;
        foreach(var co in s.Cosmetics)
        {
            switch(co.Kind)
            {
                case RainWorldLizardCosmeticKind.SpineSpikes:
                {
                    float total=LizardBodyAndTailLength(c,s),spacing=Lerp(5f,8f,MathF.Pow((float)r.NextDouble(),.7f));co.A=Lerp(.2f,.95f,(float)r.NextDouble());co.B=Lerp(.1f,.5f,MathF.Pow((float)r.NextDouble(),2f));co.C=Lerp(co.B,1.1f,(float)r.NextDouble());co.Length=Lerp(.1f,.9f,(float)r.NextDouble());co.Count=Math.Max(1,(int)(co.A*total/Math.Max(.001f,spacing)));
                    co.Graphic=r.Next(0,5);if(co.Graphic==1)co.Graphic=0;if(co.Graphic==4)co.Graphic=3;co.ScaleX=1f;if(co.Graphic==3&&r.NextDouble()<.5)co.ScaleX=-1f;else if(r.NextDouble()<.06666667)co.ScaleX=-1f;if(c.Template.Type=="PinkLizard"&&r.NextDouble()<.7)co.Graphic=0;else if(c.Template.Type=="GreenLizard"&&r.NextDouble()<.5)co.Graphic=3;co.ColoredMode=r.Next(0,3);co.Colored=co.ColoredMode>0;if(c.Template.Type=="TrainLizard"){/* SpineSpikes ctor: Train forces colored=1 and size range 1..3. */co.ColoredMode=1;co.Colored=true;co.B=1f;co.C=3f;}inheritedGraphic=co.Graphic;break;
                }
                case RainWorldLizardCosmeticKind.BumpHawk:
                {
                    float total=LizardBodyAndTailLength(c,s),spacing;if(c.Template.Type=="GreenLizard"){spacing=Lerp(3f,8f,MathF.Pow((float)r.NextDouble(),.7f));co.A=Lerp(.3f,.7f,(float)r.NextDouble());co.B=Lerp(.1f,.2f,(float)r.NextDouble());co.C=Lerp(co.B,.35f,MathF.Pow((float)r.NextDouble(),.5f));}else{spacing=Lerp(6f,12f,MathF.Pow((float)r.NextDouble(),.5f));co.A=Lerp(.3f,.9f,(float)r.NextDouble());co.B=Lerp(.2f,.3f,MathF.Pow((float)r.NextDouble(),.5f));co.C=Lerp(co.B,.5f,(float)r.NextDouble());}co.Length=Lerp(.1f,.7f,(float)r.NextDouble());co.Count=Math.Max(1,(int)(co.A*total/Math.Max(.001f,spacing)));co.Colored=r.NextDouble()<.5;break;
                }
                case RainWorldLizardCosmeticKind.LongShoulderScales:
                {
                    int mode=0;if(c.Template.Type!="PinkLizard"||r.NextDouble()<1.0/3.0)mode=r.Next(0,3);else if(c.Template.Type=="GreenLizard"||r.NextDouble()<.5)mode=2;
                    if(mode==0)CosmeticPatch(c,s,co,r,.05f,r.Next(4,15),.9f,2f);else if(mode==1)CosmeticTwoLines(c,s,co,r,.07f,1f,1.5f,3f);else CosmeticSegments(c,s,co,r,.1f,.8f,5f);MoveScaleLayoutToHead(co);co.Count=co.ScalePositions.Count;
                    co.Graphic=r.NextDouble()<.1?r.Next(0,7):r.Next(3,6);if(c.Template.Type=="PinkLizard"&&r.NextDouble()<.25)co.Graphic=0;if(c.Template.Type=="RedLizard"){co.Graphic=r.NextDouble()<.3?3:0;if(co.Graphic==3)co.ScaleX=r.NextDouble()<.5?-1f:1f;}co.Colored=(c.Template.Type is "GreenLizard" or "RedLizard")||r.NextDouble()<.4;inheritedGraphic=co.Graphic;break;
                }
                case RainWorldLizardCosmeticKind.ShortBodyScales:
                {
                    int mode=r.Next(0,3);if(c.Template.Type=="GreenLizard"&&r.NextDouble()<.7)mode=2;else if(c.Template.Type=="BlueLizard"&&r.NextDouble()<.93)mode=1;if(mode==0)CosmeticPatch(c,s,co,r,.1f,r.Next(4,15),.9f,1.2f);else if(mode==1)CosmeticTwoLines(c,s,co,r,.1f,1f,1.5f,1f);else CosmeticSegments(c,s,co,r,.1f,.9f,c.Template.Type=="PinkLizard"?1.5f:.6f);co.Count=co.ScalePositions.Count;break;
                }
                case RainWorldLizardCosmeticKind.LongHeadScales:
                {
                    float y=Lerp(0f,.07f,(float)r.NextDouble()),x=Lerp(.5f,1.5f,(float)r.NextDouble());co.ScalePositions.Add(new Vector2(-x,y));co.ScalePositions.Add(new Vector2(x,y));co.Count=2;float t=MathF.Pow((float)r.NextDouble(),.7f)*s.P.HeadSize;co.Graphic=r.Next(4,6);if(t<.5f&&r.NextDouble()<.5)co.Graphic=6;else if(t>.8f)co.Graphic=5;co.Colored=r.NextDouble()<.5&&c.Template.Type!="WhiteLizard";if(t<.2f&&c.Template.Type!="WhiteLizard")co.Colored=true;if(c.Template.Type=="BlackLizard")co.Colored=false;co.Length=Lerp(5f,35f,t);inheritedGraphic=co.Graphic;break;
                }
                case RainWorldLizardCosmeticKind.AxolotlGills:
                {
                    co.Graphic=r.Next(0,6);if(co.Graphic==2)co.Graphic=r.Next(0,6);co.Colored=true;int pairs=r.Next(2,8);co.Count=pairs*2;float headFac=MathF.Pow((float)r.NextDouble(),.7f)*s.P.HeadSize,back=Lerp(.1f,.9f,(float)r.NextDouble());for(int pi=0;pi<pairs;pi++){float y=Lerp(0,.07f,MathF.Pow((float)r.NextDouble(),1.3f)),x=Lerp(.5f,1.5f,(float)r.NextDouble()),len=Lerp(5f,35f,headFac*Lerp(.2f,1f,MathF.Pow((float)r.NextDouble(),.5f))),bf=back*MathF.Pow((float)r.NextDouble(),.5f);co.ScalePositions.Add(new Vector2(-x,y));co.ScalePositions.Add(new Vector2(x,y));co.ScaleLengths.Add(len);co.ScaleLengths.Add(len);co.BackwardsFactors.Add(bf);co.BackwardsFactors.Add(bf);}inheritedGraphic=co.Graphic;break;
                }
                case RainWorldLizardCosmeticKind.WingScales:
                    co.Segments=r.NextDouble()<.2?3:2;co.Count=co.Segments*2;co.Graphic=r.NextDouble()<.4?0:r.Next(0,5);co.Sturdy=(float)r.NextDouble();co.C=(float)r.NextDouble();co.Length=Lerp(5f,40f,MathF.Pow((float)r.NextDouble(),.75f+1.25f*co.Sturdy));co.A=Lerp(-.1f,.2f,(float)r.NextDouble());co.B=Lerp(Math.Max(0f,co.A),co.A+co.Segments*.2f,(float)r.NextDouble());inheritedGraphic=co.Graphic;break;
                case RainWorldLizardCosmeticKind.TailFin:
                {
                    float total=LizardBodyAndTailLength(c,s),spacing=Lerp(4f,7f,MathF.Pow((float)r.NextDouble(),.7f));co.A=LClampedVariation(r,c.Template.Type=="PeachLizard"?.4f:.5f,.17f,.5f);if(c.Template.Type=="RedLizard")co.A=LClampedVariation(r,.3f,.17f,.5f);co.B=Lerp(.1f,.3f,MathF.Pow((float)r.NextDouble(),2f));co.C=Lerp(co.B,.6f,(float)r.NextDouble());co.Length=Lerp(.3f,.9f,(float)r.NextDouble());co.Count=Math.Max(1,(int)(co.A*total/Math.Max(.001f,spacing)));
                    co.Graphic=r.Next(0,6);if(c.Template.Type=="RedLizard"&&inheritedGraphic>=0)co.Graphic=inheritedGraphic;co.ScaleX=Lerp(1f,2f,(float)r.NextDouble());if(co.Graphic==3&&r.NextDouble()<.5)co.ScaleX=-co.ScaleX;else if(co.Graphic!=0&&r.NextDouble()<.06666667)co.ScaleX=-co.ScaleX;co.Colored=r.NextDouble()>1.0/3.0;inheritedGraphic=co.Graphic;break;
                }
                case RainWorldLizardCosmeticKind.TailTuft:
                {
                    bool lines=r.NextDouble()<1.0/7.0||(r.NextDouble()<.9&&c.Template.Type=="BlueLizard")||c.Template.Type is "RedLizard" or "ZoopLizard";if(lines)CosmeticTwoLines(c,s,co,r,0f,c.Template.Type=="RedLizard"?.3f:(c.Template.Type=="BlueLizard"?.7f:.4f),c.Template.Type is "BlueLizard" or "RedLizard"?1f:1.2f,c.Template.Type is "BlueLizard" or "RedLizard"?3f:1.3f);else CosmeticPatch(c,s,co,r,0f,r.Next(3,7),1.6f,1.5f);MoveScaleLayoutToTail(co);co.Count=co.ScalePositions.Count;
                    co.Graphic=r.Next(3,7);if(co.Graphic==3)co.Graphic=1;if(r.NextDouble()<.033333335)co.Graphic=r.Next(0,7);if(inheritedGraphic>=0&&(r.NextDouble()<.8||c.Template.Type is "RedLizard" or "ZoopLizard"))co.Graphic=inheritedGraphic;co.Colored=r.NextDouble()<.8;inheritedGraphic=co.Graphic;break;
                }
                case RainWorldLizardCosmeticKind.TailGeckoScales:
                    co.A=r.Next(7,14);co.B=r.Next(3,r.Next(3,4));if(r.NextDouble()<.5){co.A+=r.Next(0,Math.Max(1,r.Next(0,7)));co.B+=r.Next(0,Math.Max(1,r.Next(0,3)));}co.Count=Math.Max(1,(int)co.A*Math.Max(1,(int)co.B));break;
                case RainWorldLizardCosmeticKind.Whiskers:
                    co.Count=r.Next(3,5);co.Segments=4;co.Length=1f;break;
                case RainWorldLizardCosmeticKind.Antennae:
                    co.Length=(float)r.NextDouble();co.Segments=Math.Max(3,(int)MathF.Floor(Lerp(3f,8f,MathF.Pow(co.Length,Lerp(1f,6f,co.Length)))));co.Count=2;co.A=co.Length*.9f+(float)r.NextDouble()*.1f;break;
                case RainWorldLizardCosmeticKind.BodyStripes:
                {
                    // LizardCosmetics.BodyStripes ctor: paired lateral stripe roots along 0..b of the spine.
                    const float num1=1.5f;float b=Lerp(.4f,.8f,(float)r.NextDouble());int pairs=(int)(b*LizardBodyAndTailLength(c,s)/(Lerp(5f,12f,(float)r.NextDouble())*num1));pairs=Math.Max(3,pairs);
                    co.ScalePositions.Clear();for(int i=0;i<pairs;i++){float y=Lerp(0f,b,i/(float)Math.Max(1,pairs-1)),x=.6f+.4f*MathF.Sin(i/(float)Math.Max(1,pairs-1)*MathF.PI);co.ScalePositions.Add(new Vector2(x,y));co.ScalePositions.Add(new Vector2(-x,y));}co.Count=co.ScalePositions.Count;break;
                }
                case RainWorldLizardCosmeticKind.SkinkStripes:
                    // Watcher.SkinkStripes: one base mesh + one shader overlay; segs is always even.
                    co.Segments=4+(s.Tail.Count/2)*2+2;co.Count=2;break;
                case RainWorldLizardCosmeticKind.SkinkSpeckles:
                {
                    // Watcher.SkinkSpeckles ctor: Range(Range(0,20),50), then (sin(rand*pi/2), rand*2-1, rand*.6+.4).
                    int lo=r.Next(0,20);co.Count=r.Next(lo,50);co.ScalePositions.Clear();co.ScaleLengths.Clear();for(int i=0;i<co.Count;i++){co.ScalePositions.Add(new Vector2(MathF.Sin((float)r.NextDouble()*MathF.PI*.5f),(float)r.NextDouble()*2f-1f));co.ScaleLengths.Add((float)r.NextDouble()*.6f+.4f);}break;
                }
                case RainWorldLizardCosmeticKind.JumpRings:
                    co.Count=8;break;
                case RainWorldLizardCosmeticKind.PeachHeadStripes:
                    // Watcher.PeachHeadStripes: one atlas sprite, randomized alpha.
                    co.Count=1;co.A=(float)r.NextDouble();break;
                case RainWorldLizardCosmeticKind.PeachBackFin:
                    // Watcher.PeachBackFin ctor.
                    co.Length=.08f;co.B=Lerp(.27f,.35f,MathF.Pow((float)r.NextDouble(),2f));co.C=Lerp(co.B,.7f,(float)r.NextDouble());co.A=Lerp(.5f,1.5f,(float)r.NextDouble());co.Graphic=r.NextDouble()<.5?4:5;co.Count=r.NextDouble()<.5?3:4;co.ScaleX=Lerp(1.5f,2.5f,(float)r.NextDouble());co.Colored=true;break;
                case RainWorldLizardCosmeticKind.SnowAccumulation:
                {
                    co.Count=16;co.DebrisNames=new string[16];co.DebrisRotate=new float[16];co.DebrisSpinePos=new float[16];co.DebrisAlpha=new float[16];for(int i=0;i<16;i++){float q=(float)r.NextDouble();co.DebrisNames[i]=q<.2f?"Cicada6head":(q<.4f?"Cicada8head":(q<.6f?"JellyFish0A":(q<.8f?"mouseHeadDown":"Cicada3head")));co.DebrisRotate[i]=Lerp(-40f,40f,(float)r.NextDouble());co.DebrisSpinePos[i]=Lerp(.06f,.7f,(float)r.NextDouble());}break;
                }
                default: break;
            }
        }
    }
    private static void EnsureLCosPoints(RainWorldLizardCosmeticRuntime co,int n,Vector2 p)
    {
        while(co.Points.Count<n){co.Points.Add(p);co.PointVel.Add(Vector2.Zero);}while(co.Points.Count>n){co.Points.RemoveAt(co.Points.Count-1);co.PointVel.RemoveAt(co.PointVel.Count-1);}
    }
    private static Vector2 LizardRuntimeBodyPos(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,int p)
    {
        if(p<0||p>3)return c.Center;int index=p<2?1:2;if((p&1)==1)return c.Chunks[index].Pos;
        Vector2 a=c.Chunks[index].Pos;Vector2 next=index==1?c.Chunks[2].Pos:(s.Tail.Count>0?s.Tail[0].Pos:c.Chunks[2].Pos);Vector2 before=c.Chunks[index-1].Pos;
        Vector2 da=SafeNormalize(a-before),db=SafeNormalize(next-a);if(da==Vector2.Zero)da=Vector2.UnitX;if(db==Vector2.Zero)db=da;Vector2 curve=SafeNormalize(Vector2.Lerp(da,db,.35f))*(-.5f*Vector2.Distance(a,before));
        return a+curve;
    }
    private static (Vector2 pos,Vector2 dir,Vector2 perp,float rad) LizardRuntimeSpine(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,float q)
    {
        q=Math.Clamp(q,0f,1f);var points=new List<Vector2>{Vector2.Lerp(LizardRuntimeBodyPos(c,s,0),s.Head,.5f),LizardRuntimeBodyPos(c,s,0),LizardRuntimeBodyPos(c,s,1),LizardRuntimeBodyPos(c,s,2),LizardRuntimeBodyPos(c,s,3)};points.AddRange(s.Tail.Select(x=>x.Pos));
        if(points.Count<2)return(c.Center,Vector2.UnitX,Vector2.UnitY,5f);float f=q*(points.Count-1),ix=MathF.Floor(f),t=f-ix;int i=Math.Clamp((int)ix,0,points.Count-2);Vector2 a=points[i],b=points[i+1],dir=SafeNormalize(b-a);if(dir==Vector2.Zero)dir=Vector2.UnitX;Vector2 perp=new(-dir.Y,dir.X),pos=Vector2.Lerp(a,b,t);
        float rad=i<4?c.Chunks[i<2?1:2].Rad/Math.Max(.01f,s.P.BodyRadFac)*s.Fatness:s.Tail[Math.Clamp(i-4,0,s.Tail.Count-1)].StretchedRad*s.Fatness*s.TailFatness;return(pos,dir,perp,rad);
    }
    private void UpdateLizardCosmeticsRuntime(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        Vector2 headDir=SafeNormalize(s.Head-c.Chunks[0].Pos);if(headDir==Vector2.Zero)headDir=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);if(headDir==Vector2.Zero)headDir=Vector2.UnitX;Vector2 hp=LPerp(headDir);
        foreach(var co in s.Cosmetics)
        {
            if(co.Kind==RainWorldLizardCosmeticKind.WingScales)
            {
                int seg=Math.Max(2,co.Segments),n=seg*2;EnsureLCosPoints(co,n,c.Chunks[1].Pos);
                for(int val=0;val<seg;val++)
                {
                    float f=seg==1?0:val/(float)(seg-1),front=Lerp(co.A,co.B,f),spQ=.025f+(.025f+.15f*val)*co.C;var sp=LizardRuntimeSpine(c,s,spQ);
                    for(int side=0;side<2;side++)
                    {
                        int k=side*seg+val;float sd=side==0?-1f:1f;Vector2 anchor=sp.pos+sp.perp*sd*sp.rad*(1f-MathF.Abs(s.DepthRotation));Vector2 desired=SafeNormalize(Vector2.Lerp(sp.perp*sd*(1f-MathF.Abs(s.DepthRotation)),sp.dir*front,MathF.Abs(front)));desired=SafeNormalize(Vector2.Lerp(desired,sp.perp*MathF.Sign(s.DepthRotation),MathF.Abs(s.DepthRotation)*.5f));Vector2 target=anchor+desired*(co.Length*1.5f);Vector2 vel=co.PointVel[k],pos=co.Points[k];vel*=Lerp(.8f,.999f,co.Sturdy);pos+=vel;float ideal=co.Length*(val>1?.6f:1f);Vector2 d=pos-anchor;float l=Math.Max(.001f,d.Length());if(l>ideal){Vector2 corr=d/l*(l-ideal);pos-=corr;vel-=corr;}vel+=(target-pos)*Lerp(.1f,.3f,co.Sturdy);pos+=(target-pos)*(.6f*MathF.Pow(co.Sturdy,3f));co.Points[k]=pos;co.PointVel[k]=vel;
                    }
                }
            }
            else if(co.Kind==RainWorldLizardCosmeticKind.Antennae)
            {
                int seg=Math.Max(3,co.Segments);EnsureLCosPoints(co,seg*2,s.Head);float cr=Lerp(10f,7f,co.Length);float flick=s.YellowCallCounter>0?1f:0f;
                for(int side=0;side<2;side++)for(int i=0;i<seg;i++)
                {
                    int k=side*seg+i;float q=Lerp(i/(float)Math.Max(1,seg-1),InvLerp(0f,5f,i),.2f);Vector2 dir=SafeNormalize(headDir+hp*(side==0?-1.5f:1.5f)*(1f-MathF.Abs(s.HeadDepthRotation)));Vector2 anchor=s.Head+dir*(3f*s.IHeadSize);Vector2 pos=co.Points[k],vel=co.PointVel[k]*.9f;vel+=dir*(1f-q+.6f*flick);if(IsWater(pos,doc))vel*=.8f;else vel.Y-=.4f*q*(1f-flick);if(flick>0)vel+=LRandomUnit(rng)*(3f*flick);pos+=vel;if(i==0){Vector2 d=pos-anchor;float l=Math.Max(.001f,d.Length());if(l>cr){Vector2 corr=d/l*(l-cr);pos-=corr;vel-=corr;}vel+=dir*5f;}else{Vector2 prev=co.Points[k-1],d=pos-prev;float l=Math.Max(.001f,d.Length()),dif=(cr-l)*.5f;Vector2 corrLen=d/l*dif;pos-=corrLen;co.Points[k-1]+=corrLen;co.PointVel[k-1]+=corrLen;}if(Vector2.Distance(pos,s.Head)>200f){pos=s.Head;vel=Vector2.Zero;}co.Points[k]=pos;co.PointVel[k]=vel;
                }
            }
            else if(co.Kind==RainWorldLizardCosmeticKind.Whiskers)
            {
                int amt=Math.Max(3,co.Count),seg=4;EnsureLCosPoints(co,amt*2*seg,s.Head);
                for(int m=0;m<amt;m++)for(int side=0;side<2;side++)for(int i=0;i<seg;i++)
                {
                    int k=(m*2+side)*seg+i;float spread=Lerp(.15f,.75f,m/(float)Math.Max(1,amt-1)),sd=side==0?-1f:1f;Vector2 dir=SafeNormalize(headDir+hp*sd*spread);Vector2 anchor=s.Head+dir*(3f*s.IHeadSize);float ideal=Lerp(7f,12f,m/(float)Math.Max(1,amt-1));Vector2 pos=co.Points[k],vel=co.PointVel[k]*.9f;vel.Y-=.12f*i;vel+=dir*(.35f*(seg-i));pos+=vel;Vector2 prev=i==0?anchor:co.Points[k-1],d=pos-prev;float l=Math.Max(.001f,d.Length());Vector2 corr=d/l*(l-ideal);pos-=corr;if(i>0){co.Points[k-1]+=corr*.25f;co.PointVel[k-1]+=corr*.25f;}co.Points[k]=pos;co.PointVel[k]=vel-corr*.5f;
                }
            }
            else if(co.Kind==RainWorldLizardCosmeticKind.SnowAccumulation)
            {
                // SnowAccumulation.Update(): 1 debris revealed per 61 ticks while HypothermiaExposure > 0; fade existing debris toward 1.
                for(int i=0;i<co.DebrisAlpha.Length;i++){if(i+1<=co.DebrisRevealed)co.DebrisAlpha[i]=Lerp(co.DebrisAlpha[i],1f,.1f);else if(co.DebrisAlpha[i]>0f)co.DebrisAlpha[i]=0f;}
                if(co.DebrisRevealed<co.Count&&s.HypothermiaExposure>0f){co.DebrisRevealCounter++;if(co.DebrisRevealCounter>60){co.DebrisRevealed++;co.DebrisRevealCounter=0;}}
            }
        }
    }

    private void UpdateLizardPrePhysics(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c.Lizard;if(s==null||c.Chunks.Count<3)return;
        // Lizard.Update(): tongue and Act() happen before base.Update(eu). Keep the position history and
        // breathing clock here too so AI/locomotion read the current logical tick.
        s.PositionHistory[s.PositionHistoryIndex]=c.Center;s.PositionHistoryIndex=(s.PositionHistoryIndex+1)%s.PositionHistory.Length;s.PositionHistoryCount=Math.Min(s.PositionHistory.Length,s.PositionHistoryCount+1);
        s.LastBlink=s.Blink;s.Breath+=.0125f;
        // Lizard.Act decides applyGravity from pre-physics body positions and the previous graphics noGripCounter.
        UpdateLizardTerrainAndGravityPrePhysics(c,s,doc);
        UpdateLizardStuckTracker(c,s);
        UpdateLizardAI(c,s,doc);
        UpdateLizardTongue(c,s,doc);
        UpdateLizardLocomotion(c,s,doc);
        // Lizard.Update() sets these immediately before base.Update(eu). This is essential to procedural gait:
        // with good footing the body becomes gravity-free and heavily damped, so the limbs support/steer it;
        // after grip is lost gravity and near-unity air friction return.
        if(s.Lunging||s.PostLoungeStun>0){c.AirFriction=.999f;c.Gravity=.9f;c.Bounce=.1f;c.SurfaceFriction=s.Lunging?.5f:.4f;}
        else if(s.ApplyGravity){c.AirFriction=.999f;c.Gravity=.9f;c.Bounce=.1f;c.SurfaceFriction=.3f;}
        else {c.AirFriction=.8f;c.Gravity=0f;c.Bounce=.1f;c.SurfaceFriction=.5f;}
        UpdateLizardSpit(c,s,doc);
        UpdateLizardSpecialModules(c,s,doc);
    }

    private void UpdateLizardTerrainAndGravityPrePhysics(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        var p=s.P;bool frontAllowed=false,backAllowed=false;
        for(int i=0;i<Math.Min(3,c.Chunks.Count);i++)
        {
            int acc=LizardAccessibility(c.Chunks[i].Pos,doc,p);bool allowed=acc>0&&acc<8&&p.AccessibilityAllowed[Math.Clamp(acc,0,p.AccessibilityAllowed.Length-1)];
            if(IsWater(c.Chunks[i].Pos,doc)&&p.Swimmer)allowed=true;
            if(allowed){if(i==0)frontAllowed=true;else backAllowed=true;}
        }
        if((frontAllowed||backAllowed)&&s.InAllowedTerrainCounter<100)s.InAllowedTerrainCounter++;
        else
        {
            bool neighbor=false;
            for(int ci=0;ci<Math.Min(3,c.Chunks.Count)&&!neighbor;ci++)
            {
                var tile=WorldToTile(c.Chunks[ci].Pos,doc);foreach(var d in new[]{(-1,0),(1,0),(0,-1),(0,1)})
                {int x=tile.x+d.Item1,y=tile.y+d.Item2;if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))continue;int a=LizardAccessibilityAtTile(x,y,doc,p);Vector2 tc=TileCenter((x,y));if(a>0&&a<8&&p.AccessibilityAllowed[Math.Clamp(a,0,p.AccessibilityAllowed.Length-1)]&&!IsWater(tc,doc)){neighbor=true;break;}}
            }
            s.InAllowedTerrainCounter=neighbor?Math.Max(0,s.InAllowedTerrainCounter-10):0;
        }
        s.ApplyGravity=s.InAllowedTerrainCounter<p.RegainFootingCounter || s.NoGripCounter>10 || s.Swim>.5f;
    }

    private void UpdateLizardPostPhysics(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c.Lizard;if(s==null||c.Chunks.Count<3)return;
        // LizardGraphics.Update()/BodyPart side of the vanilla tick: graphical body parts and limbs see
        // the body positions AFTER base physics, and their grip counters feed the next Act() tick.
        UpdateLizardHead(c,s,doc);
        UpdateLizardLimbs(c,s,doc);
        UpdateLizardTail(c,s,doc);
        UpdateLizardCosmeticsRuntime(c,s,doc);
        UpdateLizardEffects(c,s,doc);
        UpdateLizardFootingAndBodyState(c,s,doc);
        if((tick%40)==0)LogLizardRuntime(c,s);
    }

    private void LogLizardRuntime(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s)
    {
        c.Behavior=$"LizardAI: {s.Behavior} run={s.RunSpeed:0.00} path={c.PathIndex}/{c.Path.Count} vel={c.MainChunk.Vel.Length():0.00} grips={s.LegsGrabbing} noGrip={s.NoGripCounter}";
        RuntimeObjectLog.Write("LIZARD-RUNTIME",c.Template.Type,$"id={c.Id}","CreaturePreview",$"behavior={s.Behavior} run={s.RunSpeed:0.000} path={c.PathIndex}/{c.Path.Count} vel={c.MainChunk.Vel.Length():0.000} grips={s.LegsGrabbing} noGrip={s.NoGripCounter} dest={(c.HasDestination?$"{c.Destination.X:0.0},{c.Destination.Y:0.0}":"none")} pos={c.MainChunk.Pos.X:0.0},{c.MainChunk.Pos.Y:0.0}");
    }

    private float LizardVisibilityBonus(RainWorldCreatureInstance target,RainWorldLizardBreedRuntimeParams viewer)
    {
        if(target?.MainChunk==null)return 0f;
        float movement=InvLerp(1f,10f,Vector2.Distance(target.MainChunk.LastPos,target.MainChunk.Pos));
        float ownerBonus=0f;
        if(target.Lizard!=null&&target.Template.Type=="WhiteLizard")ownerBonus=-Math.Clamp(target.Lizard.CamoAmount,0f,1f);
        return Math.Clamp(Lerp(-viewer.MovementBasedVision,1f,movement)*viewer.MovementBasedVision+ownerBonus*(1f-viewer.MovementBasedVision*.5f),-1f,1f);
    }

    private float LizardVisualScore(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,RainWorldCreatureInstance target,LevelDocument doc)
    {
        if(target?.MainChunk==null)return 0f;var p=s.P;Vector2 eye=c.MainChunk.Pos,look=target.MainChunk.Pos;float bonus=LizardVisibilityBonus(target,p);float radius=p.VisualRadius*(1f+bonus);
        float dist=Vector2.Distance(eye,look);if(radius<=0f||dist>=radius)return 0f;
        float score=InvLerp(radius,0f,dist);
        bool eyeWater=IsWater(eye,doc),targetWater=IsWater(look,doc);if(eyeWater!=targetWater)score-=1f-p.ThroughSurfaceVision;if(eyeWater||targetWater)score-=1f-p.WaterVision;
        int acc=LizardAccessibilityAtTile((int)MathF.Floor(look.X/20f),(int)MathF.Floor(look.Y/20f),doc,p);if(acc==3)score-=.5f;
        Vector2 forward=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos),to=SafeNormalize(look-c.Chunks[1].Pos);if(forward!=Vector2.Zero&&to!=Vector2.Zero)score-=InvLerp(p.PerfectVisionAngle,p.PeriferalVisionAngle,Vector2.Dot(forward,to));
        if(score<=0f||!VultureVisualContact(eye,look,doc))return 0f;return score;
    }

    private void UpdateLizardAI(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        var p=s.P;s.BehaviorCounter++;
        if(c.ManualDestination){s.Behavior=RainWorldLizardBehavior.Travelling;s.RunSpeed=Vlerp(s.RunSpeed,1f,.01f);s.LookPos=c.Destination;return;}
        RainWorldCreatureInstance bestPrey=null,bestThreat=null,bestRival=null,bestFriend=null;float preyScore=0f,threatScore=0f,rivalScore=0f,friendScore=0f;
        // LizardAI SuperHearing applies to BlackLizard and Watcher IndigoLizard; local Preview noise reach is 350 px.
        bool superHearing=c.Template.Type is "BlackLizard" or "IndigoLizard";
        foreach(var o in Creatures)
        {
            if(o==c||o.Dead)continue;float dist=Math.Max(1f,Vector2.Distance(c.Center,o.Center));var rel=RainWorldCreatureCatalog.GetRelationship(c.Template.Type,o.Template.Type);
            if(rel.Kind is CreatureRelationshipKind.Ignores or CreatureRelationshipKind.DoesntTrack)continue;
            float vision=LizardVisualScore(c,s,o,doc);bool heard=superHearing&&dist<350f;bool remembered=o.Id==s.FocusCreatureId&&dist<p.VisualRadius*1.15f;
            if(vision<=0f&&!heard&&!remembered)continue;
            float certainty=Math.Max(heard ? .35f : 0f,Math.Max(vision,remembered ? .12f : 0f));float score=rel.Intensity*certainty/(dist/100f+.2f);
            switch(rel.Kind)
            {
                case CreatureRelationshipKind.Eats:case CreatureRelationshipKind.Attacks:if(score>preyScore){preyScore=score;bestPrey=o;}break;
                case CreatureRelationshipKind.Afraid:case CreatureRelationshipKind.StayOutOfWay:case CreatureRelationshipKind.Uncomfortable:if(score>threatScore){threatScore=score;bestThreat=o;}break;
                case CreatureRelationshipKind.AgressiveRival:case CreatureRelationshipKind.Antagonizes:if(score>rivalScore){rivalScore=score;bestRival=o;}break;
                case CreatureRelationshipKind.Pack:case CreatureRelationshipKind.SocialDependent:case CreatureRelationshipKind.PlaysWith:if(score>friendScore){friendScore=score;bestFriend=o;}break;
            }
        }
        s.Hunger=Vlerp(s.Hunger,Math.Clamp(preyScore,0f,1f),.15f);s.Fear=Vlerp(s.Fear,Math.Clamp(threatScore,0f,1f),.15f);s.Excitement=Vlerp(s.Excitement,Math.Max(s.Hunger,s.Fear),.1f);
        if(c.Template.Type=="BlackLizard")s.BlackHeadLight=Vlerp(s.BlackHeadLight,Math.Clamp(s.Excitement*.75f,0f,1f),.05f);
        if(bestThreat!=null&&threatScore>Math.Max(.05f,preyScore*.95f))
        {
            s.Behavior=RainWorldLizardBehavior.Flee;s.FocusCreatureId=bestThreat.Id;Vector2 away=SafeNormalize(c.Center-bestThreat.Center);if(away==Vector2.Zero)away=Vector2.UnitX;c.Destination=ClampWorld(c.Center+away*Lerp(100f,400f,s.Fear),doc);c.HasDestination=true;
            s.RunSpeed=Vlerp(s.RunSpeed,MathF.Pow(Math.Max(.0001f,s.Fear),.1f),.5f);
        }
        else if(bestPrey!=null)
        {
            s.Behavior=RainWorldLizardBehavior.Hunt;s.FocusCreatureId=bestPrey.Id;c.Destination=bestPrey.Center;c.HasDestination=true;s.RunSpeed=Vlerp(s.RunSpeed,Math.Max(s.Hunger,.3f),.1f);
        }
        else if(bestRival!=null&&rivalScore>.05f)
        {
            s.Behavior=RainWorldLizardBehavior.Fighting;s.FocusCreatureId=bestRival.Id;c.Destination=bestRival.Center;c.HasDestination=true;bool close=LizardVisualScore(c,s,bestRival,doc)>0f&&Vector2.Distance(c.MainChunk.Pos,bestRival.MainChunk.Pos)<160f;s.RunSpeed=Vlerp(s.RunSpeed,close ? .2f : .8f,.15f);
        }
        else if((c.Template.Type is "YellowLizard" or "PeachLizard")&&bestFriend!=null)
        {
            s.Behavior=RainWorldLizardBehavior.FollowFriend;s.FocusCreatureId=bestFriend.Id;float dist=Vector2.Distance(c.Center,bestFriend.Center);if(dist>60f){c.Destination=bestFriend.Center;c.HasDestination=true;}s.RunSpeed=Vlerp(s.RunSpeed,Math.Clamp(InvLerp(40f,240f,dist),.15f,1f),.6f);
        }
        else
        {
            // LizardAI.Idle: long-lived idle destinations, restlessness near the goal, and 0/.25 runSpeed.
            // The old adapter picked a new random spot every ~240 frames, which made idle lizards pace constantly.
            s.Behavior=RainWorldLizardBehavior.Idle;s.FocusCreatureId=-1;
            if(!c.HasDestination){c.Destination=PickLizardIdleDestination(c,s,doc);c.HasDestination=true;s.IdleCounter=rng.Next(1000,4001);c.Path.Clear();c.PathTypes.Clear();c.PathIndex=0;}
            s.IdleCounter--;
            var hereTile=WorldToTile(c.Center,doc);var destTile=WorldToTile(c.Destination,doc);int man=Math.Abs(hereTile.x-destTile.x)+Math.Abs(hereTile.y-destTile.y);
            bool seekIdle=true;
            if(man<5)
            {
                s.IdleCounter-=p.IdleCounterSubtractWhenCloseToIdlePos;s.IdleRestlessness--;
                seekIdle=s.IdleCounter<1||s.IdleRestlessness>0;
                bool fast=c.Chunks.Take(3).Any(ch=>ch.Vel.Length()>2f);
                if(!fast)s.UnableToFindComfortablePosition=0;else s.UnableToFindComfortablePosition++;
                if(s.UnableToFindComfortablePosition>40){s.IdleCounter=0;s.UnableToFindComfortablePosition=0;seekIdle=true;}
                if(s.IdleRestlessness<40&&rng.NextDouble()<1.0/600.0)s.IdleRestlessness=rng.Next(1,40);
            }
            if(s.IdleCounter<1)
            {
                Vector2 candidate=PickLizardIdleDestination(c,s,doc);c.Destination=candidate;c.HasDestination=true;c.Path.Clear();c.PathTypes.Clear();c.PathIndex=0;
                s.IdleSpotWinStreak++;if(s.IdleSpotWinStreak>50){s.IdleCounter=rng.Next(1000,4001);s.IdleSpotWinStreak=0;}else s.IdleCounter=rng.Next(120,360);
                seekIdle=true;
            }
            s.RunSpeed=Vlerp(s.RunSpeed,seekIdle?.25f:0f,.5f);
        }
        // CreatureLooker: retain a focus for the breed's framesBetweenLookFocusChange instead of snapping the head every tick.
        if(s.LookFocusDelay>0)s.LookFocusDelay--;if(s.LookFocusDelay<=0)
        {
            s.LookFocusDelay=Math.Max(1,p.FramesBetweenLookFocusChange==0?80:p.FramesBetweenLookFocusChange);var f=Creatures.FirstOrDefault(x=>x.Id==s.FocusCreatureId&&!x.Dead);s.LookPos=f?.Center??c.Destination;
        }
        // YellowAI exists for Yellow and Peach. Local preview pack members share visually acquired prey.
        if((c.Template.Type is "YellowLizard" or "PeachLizard")&&bestPrey!=null&&LizardVisualScore(c,s,bestPrey,doc)>0f)
        {
            foreach(var y in Creatures.Where(x=>x!=c&&x.Template.Type==c.Template.Type&&Vector2.Distance(x.Center,c.Center)<500f))
            {
                y.Destination=bestPrey.Center;y.HasDestination=true;if(y.Lizard!=null){y.Lizard.FocusCreatureId=bestPrey.Id;y.Lizard.Behavior=RainWorldLizardBehavior.Hunt;y.Lizard.YellowCallCounter=Math.Clamp((int)Lerp(3f,50f,RainWorldCreatureCatalog.GetRelationship(c.Template.Type,y.Template.Type).Intensity),3,50);}
            }
        }
        if(s.Behavior==RainWorldLizardBehavior.Hunt&&s.StuckCounter>75&&c.Template.Type!="RedLizard")
        {
            s.Behavior=RainWorldLizardBehavior.Frustrated;s.RunSpeed=Vlerp(s.RunSpeed,1f,.5f);if(rng.NextDouble()<.1){c.Destination=PickLizardIdleDestination(c,s,doc);c.HasDestination=true;c.Path.Clear();c.PathTypes.Clear();c.PathIndex=0;}
        }
        UpdateLizardLurkAI(c,s,doc,bestPrey);UpdateLizardSpitTrackerAI(c,s,doc,bestPrey);
        if(c.Template.Type=="RedLizard"&&s.Behavior!=RainWorldLizardBehavior.Idle)s.RunSpeed=MathF.Pow(Math.Clamp(s.RunSpeed,0f,1f),.7f);
        s.RunSpeed=Math.Max(s.RunSpeed,Math.Clamp(s.StuckCounter/400f,0f,1f));
    }

    private Vector2 PickLizardIdleDestination(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        // Local-room adaptation of LizardAI.IdleSpotScore: only choose tiles that this exact breed can occupy.
        // This prevents the old random-air destination from producing an empty LizardPather generation.
        var p=s.P;var here=WorldToTile(c.Center,doc);Vector2 best=c.Center;float bestScore=float.MaxValue;
        for(int i=0;i<64;i++)
        {
            int x=rng.Next(0,Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc))),y=rng.Next(0,Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc)));int acc=LizardAccessibilityAtTile(x,y,doc,p);if(acc<=0||acc>=8||!p.AccessibilityAllowed[Math.Clamp(acc,0,p.AccessibilityAllowed.Length-1)])continue;
            Vector2 pos=TileCenter((x,y));bool water=IsWater(pos,doc);if(water&&!p.Swimmer&&p.WaterPathingResistance>=5f)continue;float score=10f;int floor=LizardFloorAltitude(pos,doc),prox=LizardTerrainProximity(pos,doc);
            if(water&&!p.Swimmer)score+=100f;
            if(c.Template.Type=="GreenLizard"){if(acc==1)score*=.5f;if(acc==3)score+=20f;}
            else if(c.Template.Type=="BlueLizard"){score+=Math.Clamp(10-floor,0,10)+Math.Clamp(3-prox,0,3);if(acc is 4 or 5)score*=.5f;}
            else if(c.Template.Type=="PinkLizard")score+=floor*2f;
            else if(c.Template.Type=="BlackLizard"){if(acc==3)score-=20f;score+=prox*.1f;}
            else if(p.Swimmer){if(!water)score+=20f;score+=Math.Max(0f,MathF.Abs(x-here.x)+MathF.Abs(y-here.y)-30f)*1.5f+prox*10f;}
            float man=MathF.Abs(x-here.x)+MathF.Abs(y-here.y);if(man<4f)score+=25f;
            if(score<bestScore){bestScore=score;best=pos;}
        }
        return bestScore<float.MaxValue?best:c.Center;
    }

    private void UpdateLizardStuckTracker(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s)
    {
        int idx=s.PositionHistoryIndex;s.PositionHistory[idx]=c.Center;s.PositionHistoryIndex=(idx+1)%s.PositionHistory.Length;s.PositionHistoryCount=Math.Min(s.PositionHistory.Length,s.PositionHistoryCount+1);
        if(s.PositionHistoryCount>=31){int past=(s.PositionHistoryIndex-31+s.PositionHistory.Length)%s.PositionHistory.Length;float d=Vector2.Distance(c.Center,s.PositionHistory[past]);if(d<5f)s.StuckCounter=Math.Min(400,s.StuckCounter+10);else s.StuckCounter=Math.Max(0,s.StuckCounter-2);}else s.StuckCounter=0;
    }
    private static int LizardTerrainProximity(Vector2 p,LevelDocument doc)
    {
        if(IsSolid(p,doc,false))return 0;for(int r=1;r<=8;r++){float d=r*20f;for(int k=0;k<8;k++){float a=k*MathF.PI/4f;if(IsSolid(p+new Vector2(MathF.Cos(a),MathF.Sin(a))*d,doc,false))return r;}}return 9;
    }
    private static int LizardFloorAltitude(Vector2 p,LevelDocument doc)
    {
        for(int i=0;i<20;i++)if(IsSolid(p-new Vector2(0,(i+1)*20f),doc,true))return i+1;return 20;
    }
    private float LizardLurkScore(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,Vector2 pos,LevelDocument doc)
    {
        if(IsSolid(pos,doc,false))return -100000f;float score=0f;int prox=LizardTerrainProximity(pos,doc);
        if(c.Template.Type=="WhiteLizard")score=Math.Clamp(LizardFloorAltitude(pos,doc),1,5)/(float)Math.Max(1,prox);
        else if(s.P.Swimmer){bool wet=IsWater(pos,doc);if(prox>2&&!wet)return -100000f;score=(wet?20f:4f)+(prox<=1?20f:0f);}
        // Low visibility / cover is preferred; long clear sight lines from the hiding spot add a smaller bonus.
        score-=Math.Max(0,8-prox)*.05f;for(int i=0;i<8;i++){Vector2 d=LRotate(Vector2.UnitX,i*45f);if(VultureVisualContact(pos,pos+d*200f,doc))score+=.25f;}
        return score;
    }
    private void UpdateLizardLurkAI(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc,RainWorldCreatureInstance prey)
    {
        if(c.Template.Type is not ("WhiteLizard" or "Salamander" or "EelLizard" or "PeachLizard"))return;
        if(--s.LurkResampleCounter<=0||Vector2.Distance(c.Center,s.LurkPos)>220f){s.LurkResampleCounter=20;for(int i=0;i<8;i++){Vector2 test=ClampWorld(c.Center+new Vector2(rng.Next(-15,16)*20f,rng.Next(-15,16)*20f),doc);float sc=LizardLurkScore(c,s,test,doc);if(sc>s.LurkScore){s.LurkScore=sc;s.LurkPos=test;}}}
        bool want=(s.Behavior==RainWorldLizardBehavior.Hunt&&prey!=null&&s.RunSpeed<.1f&&Vector2.Distance(c.Center,prey.Center)>340f)||(s.Behavior==RainWorldLizardBehavior.Idle&&s.LurkScore>0f&&rng.NextDouble()<.002);
        if(!want&&s.Behavior!=RainWorldLizardBehavior.Lurk)return;s.Behavior=RainWorldLizardBehavior.Lurk;
        if(Vector2.Distance(c.Center,s.LurkPos)>100f){c.Destination=s.LurkPos;c.HasDestination=true;s.RunSpeed=Vlerp(s.RunSpeed,.5f,.5f);}else if(prey!=null&&VultureVisualContact(c.Center,prey.Center,doc)){c.Destination=s.LurkPos;c.HasDestination=true;s.RunSpeed=Vlerp(s.RunSpeed,0f,.5f);s.LookPos=prey.Center;}else{Vector2 around=s.LurkPos+LRandomUnit(rng)*20f;c.Destination=ClampWorld(around,doc);c.HasDestination=true;s.RunSpeed=Vlerp(s.RunSpeed,.7f,.2f);}
    }
    private float LizardSpitPosScore(Vector2 test,Vector2 target,LevelDocument doc)
    {
        if(IsSolid(test,doc,false))return float.MinValue;float score=-Vector2.Distance(test,target)/20f;if(VultureVisualContact(test,target,doc))score+=1000f;return score;
    }
    private void UpdateLizardSpitTrackerAI(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc,RainWorldCreatureInstance prey)
    {
        if(c.Template.Type is not ("RedLizard" or "SpitLizard"))return;if(--s.SpitRandomCycle<-100)s.SpitRandomCycle=rng.Next(100,800);if(prey==null||Vector2.Distance(c.Center,prey.Center)<120f)return;
        bool direct=VultureVisualContact(c.Center,prey.Center,doc);bool want=s.SpitRandomCycle<0||!direct;
        if(want){s.SpitWantCounter=Math.Min(200,s.SpitWantCounter+1);s.SpitDontWantCounter=0;for(int i=0;i<10;i++){Vector2 test=i<5?ClampWorld(c.Center+LRandomUnit(rng)*(200f*(float)rng.NextDouble()),doc):ClampWorld(new Vector2((float)rng.NextDouble()*RainWorldRoomSpace.RuntimeWidth(doc)*20f,(float)rng.NextDouble()*RainWorldRoomSpace.RuntimeHeight(doc)*20f),doc);if(LizardSpitPosScore(test,prey.Center,doc)>LizardSpitPosScore(s.LurkPos,prey.Center,doc))s.LurkPos=test;}if(!direct&&Vector2.Distance(c.Center,s.LurkPos)>50f){s.GoToSpitPosCounter=200;s.Behavior=RainWorldLizardBehavior.GoToSpitPos;c.Destination=s.LurkPos;c.HasDestination=true;s.RunSpeed=Vlerp(s.RunSpeed,1f,.2f);}}
        else {s.SpitDontWantCounter++;s.SpitWantCounter=Math.Max(0,s.SpitWantCounter-1);}
        if(s.GoToSpitPosCounter>0)s.GoToSpitPosCounter--;
    }

    private static Vector2 LizardSlerpDir(Vector2 a,Vector2 b,float t)
    {
        a=SafeNormalize(a);b=SafeNormalize(b);if(a==Vector2.Zero)return b;if(b==Vector2.Zero)return a;
        float dot=Math.Clamp(Vector2.Dot(a,b),-1f,1f);float ang=MathF.Acos(dot);if(ang<.0001f)return b;
        float sin=MathF.Sin(ang);return SafeNormalize(a*(MathF.Sin((1f-t)*ang)/sin)+b*(MathF.Sin(t*ang)/sin));
    }

    private void BeginLizardLounge(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,RainWorldCreatureInstance focus)
    {
        var p=s.P;s.Lunging=true;s.LoungeFrame=0;s.LoungePrepareCounter=Math.Max(1,p.PreLoungeCrouch);s.LoungeDir=focus!=null?SafeNormalize(focus.Center-c.MainChunk.Pos):SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);
        if(s.LoungeDir==Vector2.Zero)s.LoungeDir=Vector2.UnitX;
    }

    private bool UpdateLizardLounge(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc,RainWorldCreatureInstance focus)
    {
        var p=s.P;if(!s.Lunging)return false;
        bool visual=focus!=null&&!focus.Dead&&VultureVisualContact(c.MainChunk.Pos,focus.Center,doc);
        if(s.LoungePrepareCounter>0)
        {
            // Lizard.Animation.PrepareToLounge: canExitLoungeWarmUp only aborts when the hunt target/contact disappears.
            if(p.CanExitLoungeWarmUp&&!visual){s.Lunging=false;s.LoungePrepareCounter=0;return false;}
            if(focus==null||focus.Dead){s.Lunging=false;s.LoungePrepareCounter=0;return false;}
            if(s.LegsGrabbing>0)
                for(int i=0;i<Math.Min(3,c.Chunks.Count);i++)c.Chunks[i].Vel+=SafeNormalize(focus.Center-c.Chunks[i].Pos)*p.PreLoungeCrouchMovement;
            // SpitLizard dominance/crouch pose from the DLC block in Lizard.Update().
            if(c.Template.Type=="SpitLizard")
            {
                s.ShowDominance=Vlerp(s.ShowDominance,1f,.3f);Vector2 d=s.LoungeDir;
                c.Chunks[1].Vel+=SafeNormalize(new Vector2(c.Chunks[2].Pos.X+d.X*10f,c.Chunks[2].Pos.Y+15f)-c.Chunks[1].Pos);
                c.Chunks[0].Vel+=SafeNormalize(c.Chunks[1].Pos+d*10f-c.Chunks[0].Pos);s.Head=Vector2.Lerp(s.Head,c.Chunks[0].Pos+d*20f,.25f);s.HeadVel=d*20f;
            }
            s.LoungePrepareCounter--;
            if(s.LoungePrepareCounter>0)return true;
            Vector2 desired=SafeNormalize(focus.Center-c.MainChunk.Pos);s.LoungeDir=LizardSlerpDir(s.LoungeDir,desired,p.FindLoungeDirection);
            Vector2 bodyDir=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);
            if(Vector2.Dot(bodyDir,s.LoungeDir)<0f)
            {
                if(p.CanExitLounge||p.CanExitLoungeWarmUp){s.Lunging=false;return false;}
                s.LoungeDir=bodyDir;
            }
            if(s.LoungeDir.Y>0f)s.LoungeDir.Y+=p.LoungeJumpyness;s.LoungeDir.Y*=.5f;s.LoungeDir=SafeNormalize(s.LoungeDir);
            s.LoungeFrame=1;s.LoungeDelay=p.LoungeDelay*(rng.NextDouble()<p.RiskOfDoubleLoungeDelay?2:1)+p.LoungeMaximumFrames;
        }
        if(s.LoungeFrame>0)
        {
            // Lizard.Animation.Lounge. Running is suppressed; propulsion only exists while feet actually grip.
            if(s.LoungeFrame>=p.LoungeMaximumFrames||(p.CanExitLounge&&!visual))
            {
                s.JawOpen=0f;s.Lunging=false;s.LoungeFrame=0;s.PostLoungeStun=40;return false;
            }
            s.JawOpen=Math.Min(1f,s.JawOpen+.1f);
            if(s.LoungeFrame<p.LoungePropulsionFrames&&s.LegsGrabbing>0)
                for(int i=0;i<Math.Min(3,c.Chunks.Count);i++)c.Chunks[i].Vel+=s.LoungeDir*p.LoungeSpeed/(i+1f);
            s.LoungeFrame++;return true;
        }
        return false;
    }


    private bool ApplyLizardMovementAnimation(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        if(c.PathIndex<=0||c.PathIndex>=c.Path.Count||c.PathIndex>=c.PathTypes.Count)return false;
        var type=c.PathTypes[c.PathIndex];
        if(type is not (RainWorldMovementType.ReachOverGap or RainWorldMovementType.ReachUp or RainWorldMovementType.ReachDown or RainWorldMovementType.SemiDiagonalReach or RainWorldMovementType.DoubleReachUp or RainWorldMovementType.LizardTurn))return false;
        Vector2 start=c.Path[c.PathIndex-1],dest=c.Path[c.PathIndex],mid=(start+dest)*.5f;
        var goals=new List<(int chunk,Vector2 pos,float done)>();
        if(type is RainWorldMovementType.ReachOverGap or RainWorldMovementType.ReachUp or RainWorldMovementType.ReachDown)
        {
            // Lizard.MovementAnimation ctor: step 1 pulls the head to the midpoint; step 2 lays the body across the connection.
            if(Vector2.Distance(c.Chunks[0].Pos,mid)>10f)goals.Add((0,mid,10f));
            else {goals.Add((0,dest,5f));goals.Add((1,mid,100f));goals.Add((2,start,12f));}
        }
        else if(type==RainWorldMovementType.SemiDiagonalReach){goals.Add((0,dest,5f));goals.Add((2,start,15f));}
        else if(type==RainWorldMovementType.DoubleReachUp){goals.Add((0,dest,5f));goals.Add((2,Vector2.Lerp(dest,start,.5f),15f));}
        else if(type==RainWorldMovementType.LizardTurn)
        {
            Vector2 up=new(0,20f);bool step1=Vector2.Distance(c.Chunks[0].Pos,start)>8f||Vector2.Distance(c.Chunks[1].Pos,start+up)>9f;
            if(step1){goals.Add((0,start,8f));goals.Add((1,start+up,9f));goals.Add((2,dest+up,10f));}
            else {goals.Add((0,dest,5f));goals.Add((1,start,5f));goals.Add((2,start+up,8f));}
        }
        else {goals.Add((0,dest+new Vector2(0,5f),5f));goals.Add((1,start,12f));}
        // Lizard.MovementAnimation.Update(speedFac): speed=.75, then speedFac is
        // ActAnimationResult * baseSpeed * .5. The earlier adapter accidentally folded runSpeed into
        // speed itself and omitted speedFac, making reaches/turns use a different force scale.
        float run=Math.Clamp(s.RunSpeed,0f,1f);float speed=.75f;float speedFac=run*s.P.BaseSpeed*.5f;
        float desperation=InvLerp(120f,400f,s.DesperationSmoother);float bodyForce=Math.Clamp(s.DesperationSmoother*.025f,1f,s.P.MaxMusclePower);bool all=true;
        foreach(var g in goals)
        {
            var ch=c.Chunks[g.chunk];float dist=Vector2.Distance(ch.Pos,g.pos);if(dist>g.done)all=false;ch.Vel*=.99f;
            float dst=speed*(g.chunk==0?bodyForce:1f)*MathF.Pow(Math.Max(.0001f,run),.2f);dst=Math.Min(dst,dist);
            float force=dst*(desperation*s.P.MaxMusclePower*2f*(float)rng.NextDouble()+1f);
            ch.Vel+=SafeNormalize(g.pos-ch.Pos)*(force*speedFac);
            ch.Vel+=LRandomUnit(rng)*(desperation*s.P.MaxMusclePower*2f*(float)rng.NextDouble()*speed);
        }
        if(all&&c.PathIndex<c.Path.Count)c.PathIndex++;
        return true;
    }

    private void UpdateLizardLocomotion(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        var p=s.P;
        if(c.Template.Type=="CyanLizard"&&UpdateCyanLizardJump(c,s,doc))return;
        var focus=Creatures.FirstOrDefault(x=>x.Id==s.FocusCreatureId&&!x.Dead);
        if(s.JumpCooldown>0)s.JumpCooldown--;if(s.LoungeDelay>0)s.LoungeDelay--;if(s.PostLoungeStun>0)s.PostLoungeStun--;
        bool loungeActive=UpdateLizardLounge(c,s,doc,focus);
        if(!loungeActive&&ApplyLizardMovementAnimation(c,s,doc)){s.LimbsAimFor=c.PathIndex<c.Path.Count?c.Path[c.PathIndex]:c.Destination;return;}
        Vector2 target=c.HasDestination?c.Destination:c.Center;bool hasPathStep=c.PathIndex<c.Path.Count;
        if(hasPathStep)
        {
            target=c.Path[c.PathIndex];
            // Vanilla follows MovementConnections from mainBodyChunk tile. Advance once the head reaches
            // the destination tile/center, not from weighted creature Center (which can lag behind by a body length).
            if(Vector2.Distance(c.MainChunk.Pos,target)<11f){c.PathIndex++;hasPathStep=c.PathIndex<c.Path.Count;if(hasPathStep)target=c.Path[c.PathIndex];}
        }
        // Reconstruct Lizard.Act's followingConnection/upcomingConnections chain from the generated local path.
        // The procedural gait depends on looking several legal connections ahead instead of steering at one tile.
        s.NarrowUpcoming=false;s.ClimbUpcoming=false;s.ShortcutUpcoming=false;s.BurrowUpcoming=false;
        s.FollowingStart=c.PathIndex>0&&c.PathIndex-1<c.Path.Count?c.Path[c.PathIndex-1]:TileCenter(WorldToTile(c.MainChunk.Pos,doc));
        s.FollowingDest=target;
        s.FollowingType=hasPathStep&&c.PathIndex<c.PathTypes.Count?c.PathTypes[c.PathIndex]:RainWorldMovementType.Standard;
        // StuckTracker.moveBacklog parity: timeSpentTryingThisMove measures repetition of the same connection,
        // not raw body displacement. Slow heavy breeds must not become "desperate" merely for moving slowly.
        // Lizard.Act() applies terrainSqueeze/collideWithSlopes BEFORE computing this tick's new
        // timeSpentTryingThisMove, so collision uses the previous accumulated attempt count.
        float squeezeT=InvLerp(10f,30f,s.TimeSpentTryingMove);
        foreach(var ch in c.Chunks){ch.TerrainSqueeze=Lerp(1f,.05f,squeezeT);ch.CollideWithSlopes=s.TimeSpentTryingMove<30;}
        float moveRun=Math.Clamp(s.RunSpeed,0f,1f);
        if(hasPathStep)
        {
            var st=WorldToTile(s.FollowingStart,doc);var dt=WorldToTile(s.FollowingDest,doc);var key=(s.FollowingType,st.x,st.y,dt.x,dt.y);
            int window=Math.Clamp((int)MathF.Round(Lerp(1f,20f,moveRun)),1,20);bool seen=s.MoveBacklog.Skip(Math.Max(0,s.MoveBacklog.Count-window)).Contains(key);
            s.TimeSpentTryingMove=moveRun<=.1f||!seen?0:Math.Clamp(s.TimeSpentTryingMove+1,0,600);
            s.MoveBacklog.Add(key);if(s.MoveBacklog.Count>24)s.MoveBacklog.RemoveRange(0,s.MoveBacklog.Count-24);
        }
        else
        {
            // Exact Lizard.Act boolean: an EMPTY followingConnection does not trigger the
            // "move not in backlog" reset. While runSpeed > .1 it therefore keeps accumulating.
            s.TimeSpentTryingMove=moveRun<=.1f?0:Math.Clamp(s.TimeSpentTryingMove+1,0,600);
        }
        float stuckUtility=Math.Clamp(s.StuckCounter/400f,0f,1f);float desiredDesperation=Math.Max(s.TimeSpentTryingMove+Lerp(-300f,0f,moveRun),stuckUtility*100f);
        float ds=Lerp(s.DesperationSmoother,desiredDesperation,.05f);s.DesperationSmoother=ds>=desiredDesperation?Math.Max(ds-.5f,desiredDesperation):Math.Min(ds+.5f,desiredDesperation);
        if(s.DesperationSmoother>Lerp(40f,10f,moveRun))s.BodyWiggleCounter=Math.Min(100,s.BodyWiggleCounter+2);else s.BodyWiggleCounter=Math.Max(0,s.BodyWiggleCounter-1);
        if(hasPathStep)
        {
            int maxLook=Math.Min(c.Path.Count-1,c.PathIndex+4);
            for(int pi=c.PathIndex;pi<=maxLook;pi++)
            {
                Vector2 pp=c.Path[pi];int aa=LizardAccessibility(pp,doc,p);
                if(LizardNarrowAt(pp,doc))s.NarrowUpcoming=true;
                if(aa==4)s.ClimbUpcoming=true;
                if(aa==9)s.BurrowUpcoming=true;
            }
            // FollowConnection() may target a farther upcoming connection when the intervening AImap tiles
            // are accessible/visible. This is what keeps the body flowing through turns instead of stopping tile-by-tile.
            for(int pi=maxLook;pi>c.PathIndex;pi--)
            {
                if(LizardAccessibleRay(c.MainChunk.Pos,c.Path[pi],doc,p)){target=c.Path[pi];break;}
            }
        }
        // Lizard.Act Watcher burrow chain. Only Indigo/Peach have Sand accessibility in the
        // supplied 1.11.8 LizardBreeds, so only those realized breeds may enter BurrowAllowed terrain.
        bool burrower=c.Template.Type is "IndigoLizard" or "PeachLizard";
        if(burrower)
        {
            RainWorldTerrainRuntime.Ensure(doc);
            bool burrow=RainWorldTerrainRuntime.Models.Count>0&&(c.Chunks.Any(x=>x.Buried)||s.BurrowUpcoming);
            c.Chunks[0].Burrow=burrow;
            for(int bi=1;bi<c.Chunks.Count;bi++)if(c.Chunks[bi-1].Buried==burrow)c.Chunks[bi].Burrow=burrow;
            s.NarrowUpcoming=false;
        }
        else foreach(var bc in c.Chunks)bc.Burrow=false;

        // Lizard.FollowConnection: CurvedFloor destinations are projected back to the continuous
        // TerrainManager surface, and the head is pulled toward that surface before body steering.
        if(hasPathStep)
        {
            var destTile=WorldToTile(s.FollowingDest,doc);
            if(RainWorldTerrainRuntime.TileAccessibility(doc,destTile.x,destTile.y)==2)
            {
                Vector2 snap=RainWorldTerrainRuntime.SnapToTerrain(doc,c.MainChunk.Pos,13f,out _,c.MainChunk.LastPos,false);
                c.MainChunk.Vel.Y-=Math.Clamp(c.MainChunk.Pos.Y-snap.Y,-20f,20f)*.5f;
                target=RainWorldTerrainRuntime.SnapToTerrain(doc,target,10f,out _,c.Chunks[0].Pos,false);
            }
        }

        // No invented local steering fallback here. Vanilla LizardPather may return an empty connection;
        // Lizard.Act/GripPointBehavior/StuckTracker then recover procedurally rather than stepping outside the path generation.
        Vector2 dir=SafeNormalize(target-c.Center);if(dir==Vector2.Zero)dir=SafeNormalize(c.Chunks[0].Pos-c.Chunks[2].Pos);
        // Lizard.Act(): limbsAimFor is the IMMEDIATE followingConnection destination. FollowConnection
        // may steer the body farther down upcomingConnections, but the feet must not anticipate that far.
        s.LimbsAimFor=hasPathStep?s.FollowingDest:target;
        float sub=c.Chunks.Average(x=>x.Submersion);s.Swim=Vlerp(s.Swim,sub>.5f?1f:0f,.12f);
        // Lizard.GetFrameSpeed() (Assembly-CSharp 1.11.8): LegsGripping/NoGrip/BodyForce first,
        // then the SUM of TerrainSpeed for all three body chunks, divided by three.
        float bodyForce=Math.Clamp(s.DesperationSmoother*.025f,1f,p.MaxMusclePower);
        float bodyDesperation=InvLerp(120f,400f,s.DesperationSmoother);
        float gripFac=(s.LegsGrabbing/4f)*(1f-p.NoGripSpeed)+p.NoGripSpeed;
        if(s.NoGripCounter<1)gripFac=Lerp(gripFac,1f+bodyDesperation,bodyForce-1f);
        float wiggleFacNow=Math.Clamp((s.BodyWiggleCounter-p.WiggleDelay)/(50f+p.WiggleDelay),0f,1f);
        if(gripFac==0f&&wiggleFacNow>0f&&c.Chunks.Take(3).Any(ch=>ch.ContactPoint!=Vector2.Zero))
            gripFac=wiggleFacNow*(.5f+.5f*MathF.Sin(s.BodyWiggle*2f*MathF.PI))*.2f;
        if(gripFac<.1f||bodyForce>1.2f)s.BodyWiggleCounter=Math.Min(100,s.BodyWiggleCounter+1);else s.BodyWiggleCounter=Math.Max(0,s.BodyWiggleCounter-1);
        if(s.PostLoungeStun>0)gripFac*=.1f;if(loungeActive)gripFac=0f;
        float sourceRun=Math.Clamp(s.RunSpeed,0f,1f);
        float frameSpeed=p.BaseSpeed*gripFac*Lerp(sourceRun,1f,bodyForce-1f);
        RainWorldLizardTerrainSpeed ts=new(0f,0f,0f,0f);
        for(int ti=0;ti<Math.Min(3,c.Chunks.Count);ti++)
        {
            int a=LizardAccessibility(c.Chunks[ti].Pos,doc,p);var z=p.TerrainSpeeds[Math.Clamp(a,0,p.TerrainSpeeds.Length-1)];
            ts=new RainWorldLizardTerrainSpeed(ts.Speed+z.Speed,ts.Horizontal+z.Horizontal,ts.Up+z.Up,ts.Down+z.Down);
        }
        ts=new RainWorldLizardTerrainSpeed(ts.Speed/3f,ts.Horizontal/3f,ts.Up/3f,ts.Down/3f);
        frameSpeed*=ts.Speed;
        if(c.Template.Type=="EelLizard"&&sub<=.001f&&!IsSolid(c.MainChunk.Pos,doc,false)){s.SnakeTicker++;frameSpeed*=Lerp(.25f,1f,LizardSnakeCoil(s));}
        if(p.Swimmer&&sub>.4f&&!loungeActive)
        {
            // Lizard.SwimBehavior(): swimmers propel the main chunk forward and counter-push chunk 1.
            s.Swim=Math.Clamp(s.Swim+.06666667f,0f,1f);
            if(s.Behavior==RainWorldLizardBehavior.Lurk&&Vector2.Distance(c.Chunks[2].Pos,c.Destination)<60f)
            {
                c.Chunks[2].Vel+=LClampVector(c.Destination-c.Chunks[2].Pos,10f)/7f;c.Chunks[0].Vel+=SafeNormalize(s.LookPos-c.Chunks[2].Pos)*.2f;
            }
            else
            {
                Vector2 swimDir=dir;if(swimDir==Vector2.Zero)swimDir=SafeNormalize(c.Destination-c.MainChunk.Pos);if(swimDir==Vector2.Zero)swimDir=SafeNormalize(c.Chunks[0].Pos-c.Chunks[2].Pos);
                float mul=c.Template.Type=="EelLizard"?1.4f:1f;float surface=IsWater(c.MainChunk.Pos+new Vector2(0,8f),doc)&&!IsWater(c.MainChunk.Pos+new Vector2(0,20f),doc)?.7f:1f;Vector2 v=swimDir*mul;float rs=Lerp(.5f,1f,sourceRun)*surface;c.Chunks[0].Vel+=v*(1.3f*rs);c.Chunks[1].Vel-=v*(.3f*rs);
            }
            return;
        }
        else if(!p.Swimmer&&sub>.5f&&!loungeActive)
        {
            // Lizard.SwimBehavior() non-Swimmer branch: ordinary terrestrial lizards paddle horizontally
            // toward the current FollowPath destination using breed swimSpeed * BodyForce.
            s.InAllowedTerrainCounter=0;s.Swim=Math.Clamp(s.Swim+.06666667f,0f,1f);
            Vector2 swimTarget=hasPathStep?s.FollowingDest:(c.HasDestination?c.Destination:c.MainChunk.Pos);
            float dx=Math.Clamp(swimTarget.X-c.MainChunk.Pos.X,-1f,1f);
            c.MainChunk.Vel.X+=dx*p.SwimSpeed*bodyForce;
            if(hasPathStep&&IsWater(s.FollowingDest,doc)&&WorldToTile(c.MainChunk.Pos,doc)==WorldToTile(s.FollowingDest,doc)){c.PathIndex=Math.Min(c.PathIndex+1,c.Path.Count);}
            return;
        }
        Vector2 moveDelta=s.FollowingDest-s.FollowingStart;
        float axis=MathF.Abs(moveDelta.X)>.01f?ts.Horizontal:(moveDelta.Y>0f?ts.Up:ts.Down);frameSpeed*=axis;
        Vector2 forward=SafeNormalize(c.Chunks[0].Pos-c.Chunks[2].Pos);if(forward==Vector2.Zero)forward=dir;
        // Lizard.FollowConnection(): in a narrow turn, preload the front chunk into the next direction
        // and damp the rear body. This prevents tile-corner pivots from looking like a rigid sled turn.
        if(!loungeActive&&hasPathStep&&s.TimeSpentTryingMove<20&&s.NarrowUpcoming&&frameSpeed>.2f&&c.PathIndex+1<c.Path.Count&&LizardNarrowAt(c.Path[c.PathIndex+1],doc))
        {
            Vector2 first=SafeNormalize(c.Path[c.PathIndex]-s.FollowingStart),second=SafeNormalize(c.Path[c.PathIndex+1]-c.Path[c.PathIndex]);
            bool changed=MathF.Abs(first.X-second.X)>.5f&&MathF.Abs(first.Y-second.Y)>.5f;
            if(changed){c.Chunks[0].Vel*=.75f;c.Chunks[0].Vel+=second*2f;sourceRun=Math.Min(sourceRun,.2f);c.Chunks[1].Vel*=.75f;c.Chunks[2].Vel*=.5f;}
        }
        bool standardFollow=s.FollowingType is RainWorldMovementType.Standard or RainWorldMovementType.Slope or RainWorldMovementType.CeilingSlope or RainWorldMovementType.OpenDiagonal;
        bool dropFollow=s.FollowingType is RainWorldMovementType.DropToFloor or RainWorldMovementType.DropToClimb or RainWorldMovementType.DropToWater;
        if(!loungeActive&&hasPathStep&&dropFollow)
        {
            // Lizard.FollowConnection() DropToFloor / DropToClimb branch. Do not fake this as ordinary steering:
            // the vanilla body commits to the shaft, centers horizontally, tips front/back very slightly,
            // and lets gravity perform the actual drop while the chunks guide toward start/destination tiles.
            Vector2 destCenter=s.FollowingDest,startCenter=s.FollowingStart;
            c.Chunks[0].Vel.Y-=.01f;c.Chunks[2].Vel.Y+=.01f;
            float dx=destCenter.X-c.MainChunk.Pos.X;
            if(MathF.Abs(dx)<5f){if(MathF.Abs(c.MainChunk.Vel.X)<5f)c.MainChunk.Vel.X*=.8f;}
            else c.MainChunk.Vel.X+=MathF.Sign(dx)*.5f;
            var startTile=WorldToTile(startCenter,doc);bool guided=false,anyFloorContact=false,anyAtStartHeight=false;
            for(int bi=0;bi<Math.Min(3,c.Chunks.Count);bi++)
            {
                var ch=c.Chunks[bi];if(ch.ContactPoint.Y<0)anyFloorContact=true;var ct=WorldToTile(ch.Pos,doc);
                if(ct.y>=startTile.y)
                {
                    anyAtStartHeight=true;Vector2 guide=ct.x==startTile.x?destCenter:startCenter;
                    ch.Vel+=SafeNormalize(guide-ch.Pos)*(frameSpeed*(bi==0?bodyForce:1f));
                    if(ct.x==startTile.x)guided=true;
                }
                if(ct.x==startTile.x)ch.Vel.Y-=1f;
            }
            if(!guided&&c.PathIndex+1<c.Path.Count)
            {
                float side=MathF.Sign(s.FollowingDest.X-c.Path[Math.Min(c.Path.Count-1,c.PathIndex+1)].X);
                c.Chunks[0].Vel.X-=.3f*side;c.Chunks[2].Vel.X+=.3f*side;
            }
            // Once a DropToClimb reaches climb accessibility on descent, stop vertical velocity so limb grip can take over.
            if(s.FollowingType==RainWorldMovementType.DropToClimb && c.MainChunk.Pos.Y<=c.MainChunk.LastPos.Y)
            {
                var mt=WorldToTile(c.MainChunk.Pos,doc);if(LizardAccessibilityAtTile(mt.x,mt.y,doc,p)==4)c.MainChunk.Vel.Y=0f;
            }
            if(!anyFloorContact||anyAtStartHeight){ /* committed drop remains active */ }
        }
        else if(!loungeActive&&hasPathStep&&standardFollow)
        {
            // Lizard.FollowConnection() Standard/Slope/CeilingSlope/OpenDiagonal core. The destination drives chunk 0, while chunk 1
            // aims one body-connection length behind it. This is the source locomotion that makes the limbs
            // alternate grips instead of the whole animal being pushed as a rigid sled.
            Vector2 leverage=Vector2.Zero;int destAcc=LizardAccessibility(s.FollowingDest,doc,p);
            Vector2 connDelta=s.FollowingDest-s.FollowingStart;Vector2 connDir=SafeNormalize(connDelta);if(connDir==Vector2.Zero)connDir=dir;
            if(destAcc==4)
            {
                // Lizard.FollowConnection(): climb leverage points in the direction of the upcoming chain.
                Vector2 lookDir=connDir;if(c.PathIndex+1<c.Path.Count)lookDir=SafeNormalize(c.Path[Math.Min(c.PathIndex+2,c.Path.Count-1)]-s.FollowingStart);
                if(MathF.Abs(connDelta.X)>=MathF.Abs(connDelta.Y))leverage.Y=MathF.Sign(lookDir.Y)*8f;else leverage.X=MathF.Sign(lookDir.X)*8f;
            }
            else if(s.NoGripCounter==0&&MathF.Abs(connDelta.Y)<1f&&!IsSolid(c.MainChunk.Pos+new Vector2(0,c.MainChunk.Rad+3f),doc,false))leverage.Y=p.FloorLeverage;
            // Vanilla recenters against the tile axis while following cardinal connections. This prevents a body
            // that is slightly off-axis from scraping a wall and stalling every limb.
            if(MathF.Abs(connDelta.Y)>.1f&&MathF.Abs(connDelta.X)<.1f)c.MainChunk.Vel.X-=(c.MainChunk.Pos.X-TileCenter(WorldToTile(c.MainChunk.Pos,doc)).X)*.25f;
            else if(MathF.Abs(connDelta.X)>.1f&&MathF.Abs(connDelta.Y)<.1f)c.MainChunk.Vel.Y-=(c.MainChunk.Pos.Y-TileCenter(WorldToTile(c.MainChunk.Pos,doc)).Y)*.25f;
            Vector2 center=target+leverage;Vector2 toHead=SafeNormalize(center-c.Chunks[0].Pos);Vector2 p2=center+SafeNormalize(c.Chunks[0].Pos-center)*c.Connections[0].Distance;
            c.Chunks[0].Vel+=toHead*(frameSpeed*bodyForce);
            Vector2 d10=SafeNormalize(center-c.Chunks[1].Pos),d11=SafeNormalize(p2-c.Chunks[1].Pos);float align=.75f+.25f*Vector2.Dot(d10,d11);c.Chunks[1].Vel+=d11*(frameSpeed*bodyForce*Math.Clamp(align,.5f,1f));
            if(sourceRun>.1f)
            {
                float turn=InvLerp(0f,-1f,Vector2.Dot(SafeNormalize(center-c.Chunks[0].Pos),SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos)));
                if(turn>.5f)s.StraightenOutNeeded=Vlerp(s.StraightenOutNeeded,1f,.1f);
                float upcoming=Math.Max(s.NarrowUpcoming||s.ShortcutUpcoming?1f:.2f,s.ClimbUpcoming?.5f:.2f);
                float extra=Lerp(turn,1f,InvLerp(20f,40f,s.TimeSpentTryingMove))*Math.Max(upcoming,Math.Max(InvLerp(5f,20f,s.TimeSpentTryingMove),s.StraightenOutNeeded));
                c.Chunks[0].Vel+=SafeNormalize(center-c.Chunks[1].Pos)*((extra*2f*bodyForce+bodyDesperation*2f)*frameSpeed);
                float counterFade=Lerp(1f,.5f,InvLerp(20f,60f,s.TimeSpentTryingMove));Vector2 counter=SafeNormalize(center-c.Chunks[1].Pos)*((extra*2f*bodyForce+bodyDesperation*2f)*.5f*counterFade*frameSpeed);c.Chunks[1].Vel-=counter;c.Chunks[2].Vel-=counter;
            }
        }
        s.StraightenOutNeeded=Vlerp(s.StraightenOutNeeded,0f,.1f);
        // Lizard.Update pullDownFac: only out of water and when solid terrain is one/two tiles below.
        if(p.PullDownFac!=1f&&sub<=0.001f)
        {
            Vector2 basePos=c.MainChunk.Pos;if(IsSolid(basePos-new Vector2(0,20f),doc,false)||IsSolid(basePos-new Vector2(0,40f),doc,false))
                for(int i=0;i<Math.Min(3,c.Chunks.Count);i++)c.Chunks[i].Vel.Y-=p.PullDownFac-1f;
        }
        // Lizard.Act(): desperation injects opposite random momentum into the front/back body chunks.
        // This is not an animation; it physically frees a body that the procedural legs cannot unstick.
        if(bodyDesperation>0f&&s.Swim<.5f){Vector2 rv=LRandomUnit(rng)*(bodyDesperation*p.MaxMusclePower*2f*(float)rng.NextDouble());c.Chunks[0].Vel+=rv*.5f;c.Chunks[1].Vel-=rv;c.Chunks[2].Vel+=rv*.5f;}
        float wiggleFac=Math.Clamp((s.BodyWiggleCounter-p.WiggleDelay)/(50f+p.WiggleDelay),0f,1f);if(wiggleFac>0f&&s.Swim<.5f)
        {
            // Lizard.Act() BodyWiggle: this has its own phase; it is not tied to breathing.
            s.BodyWiggle+=Lerp(.05f,.15f,wiggleFac)*Lerp(.5f,.8f,p.WiggleSpeed);
            float wave=MathF.Sin(s.BodyWiggle*2f*MathF.PI);
            Vector2 d1=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos),d2=SafeNormalize(c.Chunks[1].Pos-c.Chunks[2].Pos);
            Vector2 mid=SafeNormalize(d1+d2);if(mid==Vector2.Zero)mid=d1;Vector2 perp=LPerp(mid);
            float amp=(wiggleFac+2f)/(MathF.Pow(1f-p.WiggleSpeed,2f)+2f);Vector2 wiggle=perp*(wave*amp);
            c.Chunks[0].Vel+=wiggle;c.Chunks[1].Vel-=wiggle*2f;c.Chunks[2].Vel+=wiggle;
        }
        if(focus!=null&&VultureVisualContact(c.MainChunk.Pos,focus.Center,doc))
        {
            float dist=Vector2.Distance(c.MainChunk.Pos,focus.Center);
            if(c.Template.Type=="CyanLizard"&&s.JumpCooldown<=0&&dist>70f&&dist<700f&&TryPlanCyanLizardJump(c,s,doc,focus.Center)){s.JumpCooldown=20;}
            else if(!s.Lunging&&p.LoungeTendensy>0&&s.LoungeDelay<=0&&s.LegsGrabbing>2&&dist<p.LoungeDistance&&dist>30f&&!LizardNarrowAt(c.MainChunk.Pos,doc)&&!LizardNarrowAt(focus.MainChunk.Pos,doc)&&rng.NextDouble()<p.LoungeTendensy)BeginLizardLounge(c,s,focus);
            if(dist<p.AttemptBiteRadius+p.BiteRadBonus&&s.BiteDelay<=0)
            {
                s.JawOpen=1f;s.BiteDelay=p.BiteDelay;Vector2 fwd=SafeNormalize(c.MainChunk.Pos-c.Chunks[1].Pos);if(fwd==Vector2.Zero)fwd=SafeNormalize(focus.Center-c.MainChunk.Pos);Vector2 bitePoint=c.MainChunk.Pos+fwd*p.BiteInFront;bool hit=false;
                bool biteRoll=rng.NextDouble()<p.BiteChance;
                if(biteRoll)foreach(var tch in focus.Chunks)
                {
                    float hitRad=Math.Max(8f,tch.Rad)+p.BiteRadBonus;if(Vector2.Distance(bitePoint,tch.Pos)>=hitRad)continue;hit=true;
                    if(rng.NextDouble()<p.BiteDamageChance||p.BiteDamage>=1f)focus.Dead=p.BiteDamage>=1f||rng.NextDouble()<Math.Clamp(p.BiteDamage*.5f,0f,1f);
                    for(int bi=0;bi<Math.Min(3,c.Chunks.Count);bi++)c.Chunks[bi].Vel+=LRandomUnit(rng)*7f;break;
                }
                // Lizard.AttemptBite(): a missed bite homes the body toward the target while feet grip.
                if(!hit&&s.LegsGrabbing>0&&(s.Tongue==null||!s.Tongue.Out))
                {
                    Vector2 homing=SafeNormalize(focus.MainChunk.Pos-c.MainChunk.Pos)*p.BiteHomingSpeed;
                    c.MainChunk.Vel+=homing*3f;c.Chunks[1].Vel-=homing;c.Chunks[2].Vel-=homing;
                }
            }
        }
        if(s.BiteDelay>0)s.BiteDelay--;else if(!s.Lunging)s.JawOpen=Vlerp(s.JawOpen,0f,.15f);
    }
    private bool TryPlanCyanLizardJump(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc,Vector2 desired)
    {
        if(s.CyanJumpPrepare>0||s.Jumping)return false;Vector2 start=TileCenter(WorldToTile(c.Center,doc));float startGoal=Vector2.Distance(start,desired);float bestGain=20f;Vector2 bestVel=default,bestPos=default,bestLanding=default;float bestPower=0;int bestTick=0;bool bestGrab=false;
        int terrainProx=LizardTerrainProximity(start,doc);
        for(int test=0;test<64;test++)
        {
            float power=(float)rng.NextDouble()*MathF.Sqrt(Math.Clamp(s.RunSpeed,0f,1f));if(terrainProx>1)power*=.5f;float speed=Lerp(14f,50f,power);float angle=(45f*MathF.Pow((float)rng.NextDouble(),.75f)+135f*MathF.Pow((float)rng.NextDouble(),2f))*(rng.NextDouble()<.5?-1f:1f);Vector2 vel=LRotate(Vector2.UnitX,angle)*speed;
            // Bias half the source-style random tests toward current path goal without changing their power distribution.
            if((test&1)==0){float desiredAng=MathF.Atan2(desired.Y-start.Y,desired.X-start.X)*180f/MathF.PI;vel=LRotate(Vector2.UnitX,desiredAng+((float)rng.NextDouble()-.5f)*45f)*speed;}
            Vector2 pos=start,last=start,v=vel;bool ventured=false;
            for(int tick=1;tick<=180;tick++)
            {
                last=pos;pos+=v;v*=.999f;v.Y-=.9f;if(IsSolid(pos,doc,false)||(!s.P.Swimmer&&IsWater(pos,doc)))break;int prox=LizardTerrainProximity(pos,doc);if(!ventured&&prox>1)ventured=true;
                if(ventured&&prox<=1&&LizardAccessibility(pos,doc,s.P)!=8&&Vector2.Distance(start,pos)>Math.Clamp(speed/3f,5f,20f)*20f)
                {
                    float goal=Vector2.Distance(pos,desired),gain=startGoal-goal;if(gain>bestGain){bestGain=gain;bestVel=vel;bestPos=pos;bestPower=power;bestTick=tick;Vector2 dir=SafeNormalize(pos-last);Vector2 pdir=LPerp(dir);bestGrab=!IsSolid(pos+pdir*15f+dir*20f,doc,false)||!IsSolid(pos-pdir*15f+dir*20f,doc,false);bestLanding=SafeNormalize(desired-pos);}break;
                }
            }
        }
        if(bestGain<=20f)return false;s.CyanJumpVelocity=bestVel;s.CyanJumpGoal=bestPos;s.CyanJumpPower=bestPower;s.CyanJumpExpectedTick=bestTick;s.CyanJumpGrabWhenLanding=bestGrab;s.CyanJumpLandingDir=bestLanding;s.CyanJumpCounter=0;s.CyanJumpTick=0;s.CyanJumpPrepare=bestPower>.75f?45:(bestPower>.25f?30:15);s.JumpDir=SafeNormalize(bestVel);s.Jumping=false;return true;
    }
    private bool UpdateCyanLizardJump(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        if(s.JumpCooldown>0)s.JumpCooldown--;
        if(s.CyanJumpPrepare>0)
        {
            s.CyanJumpPrepare--;s.JawOpen=Vlerp(s.JawOpen,.15f,.15f);Vector2 back=-SafeNormalize(s.CyanJumpVelocity);for(int i=0;i<3;i++)c.Chunks[i].Vel+=back*(i==1?.08f:.04f);
            if(s.CyanJumpPrepare==0)
            {
                Vector2 pos=TileCenter(WorldToTile(c.Center,doc)),n=SafeNormalize(s.CyanJumpVelocity);for(int i=0;i<3;i++){c.Chunks[i].Pos=pos+n*((1-i)*8f);c.Chunks[i].LastPos=c.Chunks[i].Pos;c.Chunks[i].Vel=s.CyanJumpVelocity;}s.Jumping=true;s.CyanJumpCounter=0;s.CyanJumpTick=0;s.JumpCooldown=20;
                s.HeadVel-=s.CyanJumpVelocity*(.15f+.15f*s.CyanJumpPower);foreach(var t in s.Tail)t.Vel-=s.CyanJumpVelocity*((float)rng.NextDouble()*.5f);
            }
            return true;
        }
        if(!s.Jumping)return false;s.CyanJumpCounter++;s.CyanJumpTick++;
        if(s.CyanJumpCounter>s.CyanJumpExpectedTick-30&&s.CyanJumpLandingDir!=Vector2.Zero){c.Chunks[0].Vel+=s.CyanJumpLandingDir*3f;c.Chunks[2].Vel-=s.CyanJumpLandingDir*3f;}
        else {Vector2 d=SafeNormalize(s.CyanJumpGoal-c.Chunks[1].Pos);float steer=Lerp(2f,0f,InvLerp(10f,60f,s.CyanJumpCounter));c.Chunks[0].Vel+=d*steer;c.Chunks[2].Vel-=d*steer;}
        bool landed=c.Chunks.Any(x=>Vector2.Distance(x.Pos,s.CyanJumpGoal)<40f)||(s.CyanJumpCounter>s.CyanJumpExpectedTick+20);
        if(landed){if(s.CyanJumpGrabWhenLanding)for(int i=0;i<3;i++)c.Chunks[i].Vel*=.5f;s.Jumping=false;s.JumpCooldown=40;s.CyanJumpCounter=0;}
        return true;
    }

    private static float iSafe(int i)=>i*.0137f;

    private static bool LizardNarrowAt(Vector2 pos,LevelDocument doc)
    {
        var t=WorldToTile(pos,doc);return (LizardTileSolid(t.x-1,t.y,doc)&&LizardTileSolid(t.x+1,t.y,doc))||(LizardTileSolid(t.x,t.y-1,doc)&&LizardTileSolid(t.x,t.y+1,doc));
    }
    private static bool LizardAccessibleRay(Vector2 from,Vector2 to,LevelDocument doc,RainWorldLizardBreedRuntimeParams p)
    {
        float dist=Vector2.Distance(from,to);int steps=Math.Max(1,(int)MathF.Ceiling(dist/8f));
        for(int i=0;i<=steps;i++){Vector2 q=Vector2.Lerp(from,to,i/(float)steps);int a=LizardAccessibility(q,doc,p);if(a<=0||a>=8)return false;if(!p.AccessibilityAllowed[Math.Clamp(a,0,p.AccessibilityAllowed.Length-1)])return false;}
        return true;
    }

    private static int LizardAccessibility(Vector2 pos,LevelDocument doc,RainWorldLizardBreedRuntimeParams p)
    {
        var t=WorldToTile(pos,doc);return LizardAccessibilityAtTile(t.x,t.y,doc,p);
    }
    private static int LizardAccessibilityAtTile(int x,int y,LevelDocument doc,RainWorldLizardBreedRuntimeParams p)
    {
        // Water is a separate tile state in Rain World; never alias water to an AItile.Accessibility value.
        // AItile.Accessibility order: OffScreen, Floor, CurvedFloor, Corridor, Climb, Wall, Ceiling, Air, Solid, Sand.
        if(doc?.Cells==null||!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))return 0;
        int terrainOverride=RainWorldTerrainRuntime.TileAccessibility(doc,x,y);
        if(terrainOverride>=0)return terrainOverride;
        RainWorldRoomSpace.TryRuntimeCell(doc,x,y,out GeoCell cell);int terrain=cell?.Terrain??0;
        // Standard room solids. Watcher TerrainManager overrides were handled above.
        if(terrain==1||terrain==7||terrain==9)return 8;
        // AImapper.FindAccessibilityOfCurrentTile(): ordinary room slopes are NOT CurvedFloor.
        // CurvedFloor is supplied by Watcher TerrainManager; the standalone room geometry must run
        // through the normal Floor/Corridor/Climb/Wall/Ceiling/Air classification sequence.
        bool belowSolid=LizardTileSolid(x,y-1,doc),belowFloor=LizardTilePlatform(x,y-1,doc);
        bool left=LizardTileSolid(x-1,y,doc),right=LizardTileSolid(x+1,y,doc),up=LizardTileSolid(x,y+1,doc);
        bool lowerLeft=LizardTileSolid(x-1,y-1,doc),lowerRight=LizardTileSolid(x+1,y-1,doc);
        bool upperLeft=LizardTileSolid(x-1,y+1,doc),upperRight=LizardTileSolid(x+1,y+1,doc);
        bool sideLeftOpen=!LizardTileSolid(x-1,y,doc),sideRightOpen=!LizardTileSolid(x+1,y,doc),aboveOpen=!LizardTileSolid(x,y+1,doc);
        bool hBeam=cell?.Features?.Contains(1)==true,vBeam=cell?.Features?.Contains(2)==true;
        if(belowSolid||belowFloor||(lowerLeft&&sideLeftOpen)||(lowerRight&&sideRightOpen))return 1;
        if(left&&right)return 3;
        if(hBeam||vBeam)return 4;
        // wallbehind is not represented as a baked AImap channel in LevelDocument; preserve every
        // geometry-derived Wall case from AImapper instead of inventing a replacement flag.
        if(left||right||(upperLeft&&aboveOpen)||(upperRight&&aboveOpen))return 5;
        if(up)return 6;
        return 7;
    }
    private static bool LizardTileSolid(int x,int y,LevelDocument doc){if(doc?.Cells==null||!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))return true;int dyn=RainWorldTerrainRuntime.TileAccessibility(doc,x,y);if(dyn==8)return true;int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);return t==1||t==7||t==9;}
    private static bool LizardTilePlatform(int x,int y,LevelDocument doc){if(doc?.Cells==null||!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))return false;return RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y)==6;}
    private static bool LizardTileSlope(int x,int y,LevelDocument doc){if(doc?.Cells==null||!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))return false;int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);return t>=2&&t<=5;}
    private static bool IsSand(Vector2 pos,LevelDocument doc)
    {
        int x=(int)MathF.Floor(pos.X/20f),y=(int)MathF.Floor(pos.Y/20f);
        return RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y)&&RainWorldTerrainRuntime.TileAccessibility(doc,x,y)==9;
    }

    private static Vector2 LPerp(Vector2 v)=>new(-v.Y,v.X);
    private static Vector2 LClampVector(Vector2 v,float max){float l=v.Length();return l>max&&l>.0001f?v/l*max:v;}
    private static float LDistToLine(Vector2 p,Vector2 a,Vector2 b)
    {
        Vector2 ab=b-a;float l=ab.Length();if(l<.0001f)return 0f;return Vector2.Dot(p-a,new Vector2(-ab.Y,ab.X)/l);
    }
    private static Vector2 LRotate(Vector2 v,float deg){float a=deg*MathF.PI/180f,c=MathF.Cos(a),si=MathF.Sin(a);return new(v.X*c-v.Y*si,v.X*si+v.Y*c);}
    private static void LIntegratePart(ref Vector2 pos,ref Vector2 last,ref Vector2 vel,float damping,float gravity,LevelDocument doc,float rad=2f,bool collide=true)
    {
        last=pos;pos+=vel;vel*=damping;vel.Y-=gravity;
        if(!collide)return;
        // GenericBodyPart/BodyPart.PushOutOfTerrain also sees Watcher TerrainManager.
        if(RainWorldTerrainRuntime.TrySnapToTerrain(doc,pos,rad,out Vector2 terrainSnap,out _,last,false))
        {
            pos=terrainSnap;vel.Y=0f;vel.X*=.7f;
        }
        if(IsSolid(pos,doc,false))
        {
            Vector2 tryX=new(last.X,pos.Y),tryY=new(pos.X,last.Y);
            if(!IsSolid(tryX,doc,false)){pos=tryX;vel.X*=-.2f;vel.Y*=.8f;}
            else if(!IsSolid(tryY,doc,false)){pos=tryY;vel.Y*=-.2f;vel.X*=.8f;}
            else {pos=last;vel*=-.1f;}
        }
    }
    // Exact BodyPart.ConnectToPoint() semantics from Assembly-CSharp.
    // IMPORTANT: LizardLimb calls this with push=false, so the joint is a MAXIMUM radius,
    // not a rigid rod forced to jointDist every frame. The old adapter always forced the
    // limb to exactly dist and destroyed the reach -> grip -> release procedural gait.
    private static void LConnectPoint(ref Vector2 pos,ref Vector2 vel,Vector2 point,float connectionRad,bool push,float elasticMovement,Vector2 hostVel,float adaptVel,float exaggerateVel)
    {
        Vector2 toPoint=point-pos;float num=toPoint.Length();Vector2 dir=num>.0001f?toPoint/num:Vector2.Zero;
        if(elasticMovement>0f)vel+=dir*(num*elasticMovement);
        vel+=hostVel*exaggerateVel;
        if(push||num>=connectionRad)
        {
            Vector2 correction=dir*(connectionRad-num);
            pos-=correction;
            vel-=correction;
        }
        vel-=hostVel;
        vel*=1f-adaptVel;
        vel+=hostVel;
    }

    private void UpdateLizardFootingAndBodyState(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        var p=s.P;bool frontAllowed=false,backAllowed=false;
        for(int i=0;i<Math.Min(3,c.Chunks.Count);i++)
        {
            int acc=LizardAccessibility(c.Chunks[i].Pos,doc,p);bool allowed=acc>0&&acc<8&&p.AccessibilityAllowed[Math.Clamp(acc,0,p.AccessibilityAllowed.Length-1)];
            if(IsWater(c.Chunks[i].Pos,doc)&&p.Swimmer)allowed=true;
            if(allowed){if(i==0)frontAllowed=true;else backAllowed=true;}
        }
        s.LastProgressCenter=c.Center;
        float bodyForce=Math.Clamp(s.DesperationSmoother*.025f,1f,p.MaxMusclePower);
        if(c.Connections.Count>=3)
        {
            // Final Lizard.Update() state before base.Update(): without a Standard MovementAnimation,
            // both longitudinal BodyChunkConnections are Normal. The previous standalone adapter kept
            // connection[1] as Pull permanently, making the torso unnaturally taut during every step.
            c.Connections[0].Type=RainWorldConnectionType.Normal;c.Connections[1].Type=RainWorldConnectionType.Normal;
            c.Connections[2].Elasticity=.7f+.3f/Math.Max(1f,bodyForce);
        }
        // Lizard.Act recovery: when only part of the body is in allowed terrain and no following connection
        // can be produced, push the rear chunk toward a neighbouring legal tile instead of remaining inert.
        if(c.HasDestination&&c.PathIndex>=c.Path.Count&&frontAllowed&&!backAllowed&&s.TimeSpentTryingMove>20&&c.Chunks.Count>1)
        {
            var bt=WorldToTile(c.Chunks[1].Pos,doc);foreach(var d in new[]{(0,-1),(-1,0),(1,0),(0,1)})
            {int x=bt.x+d.Item1,y=bt.y+d.Item2;if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))continue;int a=LizardAccessibilityAtTile(x,y,doc,p);if(a>0&&a<8&&p.AccessibilityAllowed[Math.Clamp(a,0,p.AccessibilityAllowed.Length-1)]){c.Chunks[1].Vel+=SafeNormalize(TileCenter((x,y))-c.Chunks[1].Pos);break;}}
        }
    }

    private void UpdateLizardHead(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        if(c.Chunks.Count<3)return;var p=s.P;
        Vector2 oldDelta=s.Head-s.HeadLast;
        LIntegratePart(ref s.Head,ref s.HeadLast,ref s.HeadVel,.99f,0f,doc,6f*p.HeadSize,true);
        Vector2 look=SafeNormalize(s.LookPos-c.Chunks[0].Pos);if(look==Vector2.Zero)look=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);
        if(c.PathIndex<c.Path.Count)
        {
            Vector2 path=SafeNormalize(c.Path[^1]-c.Chunks[0].Pos);
            float blend=.15f+p.NeckStiffness*.15f;look=SafeNormalize(Vector2.Lerp(look,path,blend));
        }
        Vector2 bodyForward=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);if(bodyForward==Vector2.Zero)bodyForward=Vector2.UnitX;
        float back=Math.Clamp(-Vector2.Dot(look,bodyForward),0f,1f);float t=(1f-MathF.Pow(1f-back,3f))*(1f-p.NeckStiffness);look=SafeNormalize(Vector2.Lerp(look,bodyForward,t));
        if(s.Tongue?.Out==true)s.HeadVel=SafeNormalize(s.Tongue.Pos-c.Chunks[0].Pos)*5f;
        else s.HeadVel+=look*Lerp(6f,2f,p.NeckStiffness);
        Vector2 anchor=c.Chunks[0].Pos+bodyForward*(12f*p.HeadSize);float conn=11f*p.HeadSize;
        LConnectPoint(ref s.Head,ref s.HeadVel,anchor,conn,false,.2f,c.Chunks[0].Vel,.5f,.1f);
        // LizardGraphics updates depthRotation from all limb flips first, then headDepthRotation from look/head alignment.
        Vector2 hv=SafeNormalize(s.Head-c.Chunks[0].Pos),lv=SafeNormalize(s.LookPos-c.Chunks[0].Pos);float align=MathF.Abs(Vector2.Dot(lv,hv));
        s.HeadDepthRotation=Vlerp(s.HeadDepthRotation,s.DepthRotation*InvLerp(0f,.6f,align),.5f);
        if((s.Head-(s.HeadLast+oldDelta)).Length()>40f)s.HeadVel*=.7f;
    }

    private void UpdateLizardLimbs(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        var p=s.P;if(s.Limbs.Count==0)return;Vector2 bodyDir=SafeNormalize(c.Chunks[0].Pos-c.Chunks[2].Pos);if(bodyDir==Vector2.Zero)bodyDir=Vector2.UnitX;Vector2 aim=SafeNormalize(s.LimbsAimFor-c.Center);if(aim==Vector2.Zero)aim=bodyDir;float jointDist=25f*((p.BodySizeFac+1f)/2f);s.LegsGrabbing=s.FrontLegsGrabbing=s.HindLegsGrabbing=0;bool noGrip=true;float depthVotes=0f;
        Vector2 swimPerp=LPerp(bodyDir);
        for(int i=0;i<s.Limbs.Count;i++)
        {
            var l=s.Limbs[i];int pair=i%2==0?Math.Min(i+1,s.Limbs.Count-1):i-1;var other=s.Limbs[pair];Vector2 anchor=c.Chunks[l.AnchorChunk].Pos;
            // Exact BodyChunk.rotationChunk state after Lizard's three BodyChunkConnections are constructed:
            // connection 0->1, then 1->2, then 0->2 leaves chunk0.rotationChunk=2,
            // chunk1.rotationChunk=2 and chunk2.rotationChunk=0. LizardLimb.Update() uses THIS,
            // not bodyChunk[1] for every limb. This is especially critical for Caramel's middle pair.
            int rotationIndex=l.AnchorChunk==2?0:2;
            Vector2 rotChunk=c.Chunks[Math.Clamp(rotationIndex,0,c.Chunks.Count-1)].Pos;
            Vector2 a=SafeNormalize(anchor-rotChunk);if(l.AnchorChunk==2)a*=-1f;
            // Source: Vector2.Lerp(a, Custom.DirVec(connection.pos, lizard.limbsAimFor), .4f).
            // The previous port incorrectly used creature center as the origin for the second vector.
            Vector2 limbAim=SafeNormalize(s.LimbsAimFor-anchor);if(limbAim==Vector2.Zero)limbAim=bodyDir;
            Vector2 v=SafeNormalize(Vector2.Lerp(a,limbAim,.4f));if(v==Vector2.Zero)v=bodyDir;
            if(s.Swim>.5f)
            {
                float phase=i/(float)s.Limbs.Count+s.Breath*1.5f,sn=MathF.Sin(phase*MathF.PI*2f);
                if(p.Swimmer)
                {
                    if(c.Template.Type=="PeachLizard")l.Vel-=bodyDir*3f+swimPerp*(sn*1.3f);
                    else {l.Vel+=bodyDir*(sn*3f);if(sn>0){l.Vel*=.7f;Vector2 lineA=c.Chunks[1].Pos-bodyDir,lineB=c.Chunks[1].Pos+bodyDir;Vector2 ab=lineB-lineA;float tt=ab.LengthSquared()>.0001f?Math.Clamp(Vector2.Dot(l.Pos-lineA,ab)/ab.LengthSquared(),0f,1f):0f;Vector2 center=lineA+ab*tt+swimPerp*(i%2==0?-5f:5f);l.Vel+=(center-l.Pos)/5f;}else l.Vel+=swimPerp*((.5f+.5f*MathF.Cos(phase*MathF.PI*2f))*1.5f*(i%2==0?-1f:1f));}
                }
                else l.Vel.X+=MathF.Sin((i/(float)s.Limbs.Count*(p.SmoothenLegMovement?1f:.1f)+s.Breath*2f)*MathF.PI*2f)*s.Swim*.5f;
                // LizardLimb.Update() enters Dangle while swim > .5.
                l.Vel.Y-=.9f;l.Reaching=false;l.GripCounter=0;l.ExtraLongStep=false;
                Vector2 dangleTarget=anchor+LRotate(new Vector2(30f-60f*(i%2),10f),MathF.Atan2(a.Y,a.X)*180f/MathF.PI);l.Vel+=SafeNormalize(dangleTarget-l.Pos)*.6f;
                LIntegratePart(ref l.Pos,ref l.LastPos,ref l.Vel,.99f,0f,doc,2.5f,true);LConnectPoint(ref l.Pos,ref l.Vel,anchor,jointDist,false,0f,c.Chunks[l.AnchorChunk].Vel,0f,0f);
            }
            else
            {
                float line=LDistToLine(l.Pos,anchor,anchor+LPerp(v));float step=Lerp(-.5f,.5f,p.StepLength);
                if(!l.Reaching)
                {
                    l.HuntPos=Vector2.Lerp(l.Pos,anchor,p.LiftFeet)+v*(jointDist+1f);
                    if(l.ExtraLongStep){if(other.Disabled||other.GripCounter>p.LimbGripDelay)l.ExtraLongStep=false;}
                    if(!l.ExtraLongStep&&line<jointDist*-step)l.Reaching=true;
                }
                else
                {
                    // LizardLimb.Update(): keep the acquired terrain grip stable once the foot overlaps it.
                    // The previous adapter called FindGrip every tick even after contact, which continuously
                    // retargeted the foot and produced nervous/skating procedural motion.
                    float preHuntSpeed=p.LimbSpeed+c.Chunks[l.AnchorChunk].Vel.Length();float preHuntDist=Vector2.Distance(l.Pos,l.HuntPos);bool overlappingBeforeMove=preHuntDist<preHuntSpeed||preHuntDist<3.5f;
                    if(!overlappingBeforeMove)
                    {
                        Vector2 candidate=v+LPerp(v)*((6f-12f*(i%2))*.2f);candidate.Y-=.3f*p.FeetDown;candidate.X+=(i%2==0?-1f:1f)*p.LegPairDisplacement*l.Flip;Vector2 wanted=anchor+candidate*50f;
                        if(TryFindLizardGrip(anchor,wanted,jointDist-1f,p.WallClimber,doc,out Vector2 grip)){l.GrabPos=grip;l.HuntPos=grip;}
                    }
                    else
                    {
                        float d=Vector2.Distance(l.Pos,anchor),hd=Vector2.Distance(l.HuntPos,anchor);
                        if(line>jointDist*-.5f*(p.StepLength+.1f)&&d>=jointDist-1f&&hd>=jointDist)
                        {
                            l.ExtraLongStep=p.SmoothenLegMovement&&other.GripCounter<1;
                            l.Reaching=false;
                        }
                        if(s.RunSpeed>.1f&&p.SmoothenLegMovement)
                        {
                            bool oldest=true;
                            foreach(var q in s.Limbs)if(q.GripCounter>l.GripCounter||q.GripCounter==0){oldest=false;break;}
                            if(oldest)l.Reaching=false;
                        }
                    }
                }
                // Limb.Update() source order: snap when huntSpeed reaches the target; otherwise Lerp velocity
                // directly toward dir*huntSpeed by quickness. There is NO extra limb gravity in HuntAbsolutePosition.
                // Limb.Update() exact mode semantics. New/reset lizard limbs start Retracted and first
                // snap back to their connection before entering HuntAbsolutePosition.
                float huntSpeed=p.LimbSpeed+c.Chunks[l.AnchorChunk].Vel.Length();float quick=Math.Clamp(p.LimbQuickness,.1f,1f);
                if(l.Retract)
                {
                    l.HuntPos=anchor;Vector2 rt=anchor-l.Pos;float rd=rt.Length();l.LastPos=l.Pos;
                    if(rd<huntSpeed){l.Vel=rt;l.Pos+=l.Vel;l.ReachedSnapPosition=true;l.Retract=false;l.Reaching=false;}
                    else {if(rd>.0001f)l.Vel=Vector2.Lerp(l.Vel,rt/rd*huntSpeed,quick);l.Pos+=l.Vel;l.ReachedSnapPosition=false;}
                    l.Vel*=.99f;l.TerrainContact=LizardPushOutOfTerrain(ref l.Pos,ref l.Vel,l.LastPos,2.5f,.7f,doc);
                    LConnectPoint(ref l.Pos,ref l.Vel,anchor,jointDist,false,0f,c.Chunks[l.AnchorChunk].Vel,0f,0f);l.GripCounter=0;
                }
                else
                {
                    Vector2 to=l.HuntPos-l.Pos;float toLen=to.Length();bool reachedSnap=toLen<huntSpeed;l.LastPos=l.Pos;
                    if(reachedSnap){l.Vel=to;l.ReachedSnapPosition=true;}else {if(toLen>.0001f)l.Vel=Vector2.Lerp(l.Vel,to/toLen*huntSpeed,quick);l.ReachedSnapPosition=false;}
                    l.Pos+=l.Vel;l.Vel*=.99f;
                    l.TerrainContact=LizardPushOutOfTerrain(ref l.Pos,ref l.Vel,l.LastPos,2.5f,.7f,doc);
                    LConnectPoint(ref l.Pos,ref l.Vel,anchor,jointDist,false,0f,c.Chunks[l.AnchorChunk].Vel,0f,0f);
                    // Limb.OverLappingHuntPos = reachedSnapPosition || DistLess(pos,huntPos,rad+1).
                    bool overlap=l.ReachedSnapPosition||Vector2.Distance(l.Pos,l.HuntPos)<3.5f;if(l.Reaching&&(l.ReachedSnapPosition||(overlap&&l.TerrainContact)))l.GripCounter++;else l.GripCounter=0;
                }
            }
            // LizardLimb.Update(): paired feet repel when closer than rad*3 (rad is 2.5 in LizardGraphics).
            if(other!=l&&Vector2.DistanceSquared(l.Pos,other.Pos)<7.5f*7.5f){float pd=Vector2.Distance(l.Pos,other.Pos);Vector2 pv=SafeNormalize(other.Pos-l.Pos)*((7.5f-pd)*.5f);l.Vel-=pv;other.Vel+=pv;}
            if(l.GripCounter>=p.LimbGripDelay){s.LegsGrabbing++;if(i<2)s.FrontLegsGrabbing++;if(i>=s.Limbs.Count-2)s.HindLegsGrabbing++;}if(l.GripCounter>0)noGrip=false;float f=LDistToLine(l.Pos,anchor,rotChunk)*(i>1?1f:-1f);if(MathF.Abs(f)>10f)depthVotes+=MathF.Sign(f);l.Flip=Vlerp(l.Flip,f<0?1f:-1f,.3f);
        }
        s.NoGripCounter=noGrip?s.NoGripCounter+1:0;float depth=Math.Clamp(depthVotes,-1f,1f);if(s.Swim>0f)depth=Vlerp(depth,c.Chunks[0].Pos.X>c.Chunks[1].Pos.X?-1f:1f,s.Swim);s.DepthRotation=Vlerp(s.DepthRotation,depth,.1f);
    }

    private static bool LizardPushOutOfTerrain(ref Vector2 pos,ref Vector2 vel,Vector2 last,float rad,float surfaceFric,LevelDocument doc)
    {
        bool contact=false;
        if(doc?.Cells==null)return false;
        // BodyPart.PushOutOfTerrain: Watcher TerrainManager is tested before baked room terrain.
        // The exact response is vertical velocity zero + horizontal surface friction.
        Vector2 original=pos;
        if(RainWorldTerrainRuntime.TrySnapToTerrain(doc,pos,rad,out Vector2 terrainSnap,out _,last,false))
        {
            pos=terrainSnap;vel.Y=0f;vel.X*=surfaceFric;contact=true;
        }
        // Then resolve the ordinary room tile/floor/slope surfaces.
        if(IsSolid(pos,doc,false))
        {
            Vector2 tryX=new(last.X,pos.Y),tryY=new(pos.X,last.Y);
            if(!IsSolid(tryX,doc,false)){pos=tryX;vel.X=0f;vel.Y*=surfaceFric;contact=true;}
            else if(!IsSolid(tryY,doc,false)){pos=tryY;vel.Y=0f;vel.X*=surfaceFric;contact=true;}
            else {pos=last;vel*=surfaceFric;contact=true;}
        }
        // Floor/platform and slope surface contact can happen without the limb center being inside a solid tile.
        int tx=(int)MathF.Floor(pos.X/TileSize),ty=(int)MathF.Floor(pos.Y/TileSize);
        for(int ox=-1;ox<=1;ox++)for(int oy=-1;oy<=1;oy++)
        {
            int x=tx+ox,y=ty+oy;if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))continue;int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);Vector2 mid=new((x+.5f)*TileSize,(y+.5f)*TileSize);
            if(t==6 && last.Y>=mid.Y+10f && pos.Y-rad<mid.Y+10f){pos.Y=mid.Y+10f+rad;vel.Y=0;vel.X*=surfaceFric;contact=true;}
            else if(t>=2&&t<=5 && MathF.Abs(pos.X-mid.X)<=10f+rad)
            {
                float lx=Math.Clamp(pos.X-(mid.X-10f),0f,20f);float sy=(t==2||t==5)?mid.Y-10f+lx:mid.Y+10f-lx;
                if((t==2||t==3) && pos.Y-rad<sy && last.Y>=sy-rad){pos.Y=sy+rad;vel.Y=0;vel.X*=surfaceFric;contact=true;}
            }
        }
        return contact || Vector2.DistanceSquared(pos,original)>.0001f;
    }

    private static bool TryFindLizardGrip(Vector2 attachedPos,Vector2 goalPos,float maximumRadiusFromAttachedPos,bool wallClimber,LevelDocument doc,out Vector2 result)
    {
        // Direct local port of Limb.FindGrip(room, attachedPos, attachedPos, radius, goalPos, 2, 2, wallClimber).
        // RVE only adapts Room.GetTile / beams / slopes to LevelDocument.
        if(doc?.Cells==null){result=goalPos;return false;}
        Vector2 d=goalPos-attachedPos;if(d.Length()>maximumRadiusFromAttachedPos)goalPos=attachedPos+SafeNormalize(d)*maximumRadiusFromAttachedPos;
        int tx=(int)MathF.Floor(attachedPos.X/TileSize),ty=(int)MathF.Floor(attachedPos.Y/TileSize);
        Vector2 best=new(-100000f,-100000f);float bestD=float.MaxValue;
        (int x,int y)[] dirs={(0,0),(1,0),(-1,0),(0,1),(0,-1),(1,1),(-1,1),(1,-1),(-1,-1)};
        bool Tile(int x,int y,out int terrain,out List<int> features)
        {
            terrain=0;features=null;if(!RainWorldRoomSpace.TryRuntimeCell(doc,x,y,out GeoCell cell))return false;terrain=cell.Terrain;features=cell.Features;return true;
        }
        bool SolidTile(int x,int y){return Tile(x,y,out int t,out _)&&(t==1||t==7||t==9);}
        void Consider(Vector2 p){float dd=Vector2.DistanceSquared(goalPos,p);if(dd<bestD&&Vector2.Distance(attachedPos,p)<maximumRadiusFromAttachedPos){bestD=dd;best=p;}}
        foreach(var q in dirs)
        {
            int x=tx+q.x,y=ty+q.y;if(!Tile(x,y,out int t,out var f))continue;Vector2 mid=new((x+.5f)*TileSize,(y+.5f)*TileSize);Vector2 p2=new(Math.Clamp(goalPos.X,mid.X-10f,mid.X+10f),Math.Clamp(goalPos.Y,mid.Y-10f,mid.Y+10f));
            if(t==1||t==7||t==9)
            {
                if(q.x!=0&&!SolidTile(x-q.x,y))p2.X=mid.X-q.x*10f;
                if(q.y!=0&&!SolidTile(x,y-q.y))p2.Y=mid.Y-q.y*10f;
                Consider(p2);
            }
            else if(t==6) // Room.Tile.TerrainType.Floor / one-way platform
            {
                p2.Y=mid.Y+10f;Consider(p2);
            }
            else if(t>=2&&t<=5) // four editor slope rotations
            {
                float lx=Math.Clamp(p2.X-(mid.X-10f),0f,20f);
                // Editor slope ids: 2 Right Up, 4 Right Down, 5 Left Down, 3 Left Up.
                // The two rising surfaces use y=bottom+localX; the descending surfaces y=top-localX.
                if(t==2||t==5)p2.Y=mid.Y-10f+lx;else p2.Y=mid.Y+10f-lx;
                Consider(p2);
            }
            // The exact Limb.FindGrip also tests horizontal/vertical beams on every neighboring tile.
            if(f!=null&&f.Contains(1)){p2=new Vector2(Math.Clamp(goalPos.X,mid.X-10f,mid.X+10f),mid.Y);Consider(p2);}
            if(f!=null&&f.Contains(2)){p2=new Vector2(mid.X,Math.Clamp(goalPos.Y,mid.Y-10f,mid.Y+10f));Consider(p2);}
            // The vanilla behindWalls branch depends on Room.Tile.wallbehind. RVE has no equivalent
            // LevelDocument field, so it is intentionally not fabricated here.
        }
        // Limb.FindGrip's Watcher extension samples the continuous TerrainManager surface at
        // goal X offsets -20..20 in 5 px increments, subtracts limb radius, and rejects points
        // embedded in ordinary baked solid tiles. LizardLimb.rad is 2.5.
        for(float ox=-20f;ox<=20.0001f;ox+=5f)
        {
            Vector2 tp=RainWorldTerrainRuntime.SnapToTerrain(doc,goalPos+new Vector2(ox,0),2.5f,out _,attachedPos,false);
            tp.Y-=2.5f;
            int gx=(int)MathF.Floor(tp.X/TileSize),gy=(int)MathF.Floor(tp.Y/TileSize);
            int gt=RainWorldRoomSpace.RuntimeTileInBounds(doc,gx,gy)?RainWorldRoomSpace.RuntimeTerrainAt(doc,gx,gy):1;
            if(gt!=1&&gt!=7&&gt!=9)Consider(tp);
        }
        if(best.X<=-99999f||best.Y<=-99999f){result=goalPos;return false;}result=best;return true;
    }

    private void UpdateLizardTail(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        if(s.Tail.Count==0)return;float stiffness=Lerp(s.P.TailStiffness,900f,s.ShowDominance);IEnumerable<int> order=s.Swim>.5f?Enumerable.Range(0,s.Tail.Count):Enumerable.Range(0,s.Tail.Count).Reverse();
        foreach(int i in order)
        {
            var t=s.Tail[i];LIntegratePart(ref t.Pos,ref t.LastPos,ref t.Vel,.85f,IsWater(t.Pos,doc)?0f:.9f*MathF.Pow(i/(float)Math.Max(1,s.Tail.Count-1),3f),doc,t.Rad,true);if(IsWater(t.Pos,doc))t.Vel*=.8f;
            float max=15f*(i+1);Vector2 from=c.Chunks[2].Pos;if(Vector2.Distance(t.Pos,from)>max)t.Pos=from+SafeNormalize(t.Pos-from)*max;
            Vector2 a=c.Chunks[1].Pos;if(i==1)a=c.Chunks[2].Pos;else if(i>1)a=s.Tail[i-2].Pos;Vector2 pivot=Vector2.Lerp(a,c.Chunks[1].Pos,.2f);Vector2 d=t.Pos-pivot;float dl=Math.Max(.001f,d.Length());t.Vel+=d/dl*(stiffness*MathF.Pow(s.P.TailStiffnessDecline,i))/dl;
            if(i==0)t.Vel+=s.TailDirection;
            if(s.Swim>.5f)
            {
                Vector2 body=SafeNormalize(c.Chunks[2].Pos-c.Chunks[1].Pos),perp=LPerp(SafeNormalize(t.Pos-pivot));float sub=InvLerp(.5f,1f,s.Swim);
                if(s.P.Swimmer)t.Vel+=(body*.2f+perp*MathF.Sin((s.Breath*7f-i/(float)s.Tail.Count)*1.5f*MathF.PI))*sub*MathF.Pow(.85f,i)*4f;
                else {t.Vel*=1f-.5f*sub;t.Vel+=(body+perp*MathF.Sin((s.Breath*5f-i/(float)s.Tail.Count)*.3f*MathF.PI))*sub*MathF.Pow(.85f,i)*7f;}
            }
            else if(s.ShowDominance>0)t.Vel+=LRandomUnit(rng)*(s.ShowDominance*(float)rng.NextDouble()*2f);
            Vector2 prev=i==0?c.Chunks[2].Pos:s.Tail[i-1].Pos;float ideal=t.ConnectionRad;Vector2 dd=t.Pos-prev;float len=Math.Max(.001f,dd.Length());Vector2 corr=dd/len*(len-ideal);t.Pos-=corr*.5f;if(i>0){s.Tail[i-1].Pos+=corr*.5f;s.Tail[i-1].Vel+=corr*.5f;}else c.Chunks[2].Vel+=corr*.05f;t.Vel-=corr*.5f;
            t.StretchedRad=t.Rad*Math.Clamp(MathF.Sqrt(Math.Max(.15f,ideal/Math.Max(.001f,len))),.55f,1.65f);
        }
        if(rng.NextDouble()<.05)s.TailDirection=LRandomUnit(rng)*(float)rng.NextDouble();
    }

    private static float LTongueRange(RainWorldLizardTongueRuntime t)=>t.TotalRange*t.ReelIn;
    private static float LTongueElasticRange(RainWorldLizardTongueRuntime t)=>t.TotalRange*t.ElasticRange*t.ReelIn*t.ReelIn;
    private static float LTongueDrag(RainWorldLizardTongueRuntime t,float dist,bool terrain)
    {
        float baseDrag=(terrain?t.TerrainDrag:t.ChunkDrag)*dist;if(t.BaseDragOnly)return baseDrag;float el=LTongueElasticRange(t),tot=LTongueRange(t);float inv=InvLerp(el,tot,dist);float stretch=(dist<tot?t.DragElasticity:1f)*(dist-el)*inv;return Math.Max(baseDrag,stretch);
    }

    private void UpdateLizardTongue(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        var t=s.Tongue;if(t==null)return;Vector2 mouth=c.MainChunk.Pos;var focus=Creatures.FirstOrDefault(x=>x.Id==s.FocusCreatureId&&!x.Dead);
        if(t.Out)
        {
            float dist=Vector2.Distance(t.Pos,mouth);Vector2 pullDir=SafeNormalize(t.Pos-c.Chunks[0].Pos);c.Chunks[0].Vel+=pullDir*4f;c.Chunks[1].Vel-=pullDir*4f;
            Vector2 bodyForward=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);if(bodyForward==Vector2.Zero)bodyForward=Vector2.UnitX;
            if(t.State!=RainWorldLizardTongueState.Retracting&&!VultureVisualContact(c.Chunks[0].Pos,t.Pos,doc))t.State=RainWorldLizardTongueState.Retracting;
            if((t.State is RainWorldLizardTongueState.Attached or RainWorldLizardTongueState.StuckInTerrain)&&
               (t.ReelIn<0f||Vector2.Dot(SafeNormalize(t.Pos-c.Chunks[0].Pos),bodyForward)<-.5f||dist>t.TotalRange+t.TotRExtraLimit))
            {t.State=RainWorldLizardTongueState.Retracting;t.AttachedCreatureId=-1;}
            if(t.State==RainWorldLizardTongueState.StuckInTerrain&&dist<t.DetachMinTerrain)t.State=RainWorldLizardTongueState.Retracting;
            if(t.State==RainWorldLizardTongueState.Attached&&dist<t.DetachMinCreature){t.State=RainWorldLizardTongueState.Retracting;t.AttachedCreatureId=-1;}
            if(t.State is RainWorldLizardTongueState.Attached or RainWorldLizardTongueState.StuckInTerrain)
            {
                t.StuckCounter++;bool wants=focus!=null&&focus.Id==t.AttachedCreatureId;
                if(wants){if(rng.NextDouble()<t.InvoluntaryReleaseChance&&dist>LTongueElasticRange(t)){t.State=RainWorldLizardTongueState.Retracting;t.AttachedCreatureId=-1;}}
                else if(rng.NextDouble()<t.VoluntaryReleaseChance){t.State=RainWorldLizardTongueState.Retracting;t.AttachedCreatureId=-1;}
                if(c.Template.Type=="BlueLizard"&&((s.JawOpen<.1f&&rng.NextDouble()<.125)||rng.NextDouble()<InvLerp(20f,120f,t.StuckCounter))){t.State=RainWorldLizardTongueState.Retracting;t.AttachedCreatureId=-1;}
            }
            else t.StuckCounter=0;
        }
        if(t.State==RainWorldLizardTongueState.Hidden)
        {
            if(t.Delay>0)t.Delay--;t.LastPos=t.Pos=mouth;t.Vel=Vector2.Zero;t.ReelIn=1f;
            for(int i=0;i<t.Segments.Length;i++){t.LastSegments[i]=t.Segments[i]=mouth;t.SegmentRadii[i]=1f;}
            float tongueBehaviorChance=s.Behavior==RainWorldLizardBehavior.Hunt?1f:(s.Behavior==RainWorldLizardBehavior.Fighting?.025f:0f);
            float focusDist=focus==null?float.MaxValue:Vector2.Distance(mouth,focus.Center);
            float tongueMin=Lerp(s.P.AttemptBiteRadius,s.P.TongueAttackRange,.2f);
            bool tongueWaterOK=focus!=null&&(c.Chunks.Average(ch=>ch.Submersion)<.5f||focus.Chunks.Average(ch=>ch.Submersion)<.5f);
            if(focus!=null&&t.Delay<=0&&focusDist<t.Range&&focusDist>=tongueMin&&tongueWaterOK&&rng.NextDouble()<s.P.TongueChance*tongueBehaviorChance&&VultureVisualContact(mouth,focus.Center,doc))
            {
                Vector2 target=focus.Center+new Vector2(0,Vector2.Distance(mouth,focus.Center)*.05f);Vector2 bodyForward=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos),aim=SafeNormalize(target-c.Chunks[0].Pos);
                if(Vector2.Dot(bodyForward,aim)>.3f)
                {
                    float el=t.TotalRange*t.ElasticRange;float num=Lerp(InvLerp(el*.5f,t.TotalRange,Vector2.Distance(mouth,target)),1f,.75f);t.Vel=aim*(t.LashOutSpeed*num);t.State=RainWorldLizardTongueState.LashingOut;t.ReelIn=1f;t.Delay=20;s.JawOpen=1f;
                    c.Chunks[1].Vel-=aim*(c.Template.Type=="BlueLizard"?5f:t.LashOutSpeed);
                }
            }
            return;
        }
        float oldDist=Vector2.Distance(t.Pos,mouth);
        if(t.State==RainWorldLizardTongueState.LashingOut)
        {
            t.LastPos=t.Pos;t.Pos+=t.Vel;if(IsWater(t.Pos,doc))t.Vel*=.9f;else t.Vel.Y-=.1f;float dist=Vector2.Distance(t.Pos,mouth);float total=LTongueRange(t),el=LTongueElasticRange(t);
            if(dist>total){Vector2 back=SafeNormalize(mouth-t.Pos);t.Vel+=back*(dist-total);t.Pos+=back*(dist-total);}else if(dist>el)t.Vel+=SafeNormalize(mouth-t.Pos)*((dist-el)*t.EmptyElasticity);
            RainWorldCreatureInstance hit=null;float hd=float.MaxValue;foreach(var o in Creatures){if(o==c||o.Dead)continue;foreach(var ch in o.Chunks){float d=DistancePointSegment(ch.Pos,t.LastPos,t.Pos)-ch.Rad;if(d<3f&&d<hd){hit=o;hd=d;}}}
            if(hit!=null)
            {
                t.Pos=hit.MainChunk.Pos;t.State=RainWorldLizardTongueState.Attached;t.AttachedCreatureId=hit.Id;t.Vel*=.15f/Math.Max(.01f,hit.MainChunk.Mass);t.FallOff=100;
                if(c.Template.Type=="IndigoLizard")s.IndigoMud=1f;
            }
            else if(IsSolid(t.Pos,doc,false))
            {
                Vector2 safe=t.LastPos;for(float q=0;q<1f;q+=.05f){Vector2 z=Vector2.Lerp(t.LastPos,t.Pos,q);if(IsSolid(z,doc,false))break;safe=z;}t.Pos=safe;t.State=rng.NextDouble()<t.AttachTerrainChance?RainWorldLizardTongueState.StuckInTerrain:RainWorldLizardTongueState.Retracting;t.Vel=Vector2.Zero;t.StuckCounter=0;
            }
            else
            {
                Vector2 forward=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);if(Vector2.Dot(SafeNormalize(t.Vel),forward)<0f)t.State=RainWorldLizardTongueState.Retracting;
            }
            s.JawOpen=Math.Clamp(s.JawOpen+.4f,0f,1f);
        }
        else if(t.State==RainWorldLizardTongueState.Attached)
        {
            var o=Creatures.FirstOrDefault(x=>x.Id==t.AttachedCreatureId&&!x.Dead);if(o==null){t.State=RainWorldLizardTongueState.Retracting;t.AttachedCreatureId=-1;}
            else
            {
                t.LastPos=t.Pos;t.Pos=o.MainChunk.Pos;t.Vel=o.MainChunk.Vel;t.ReelIn-=t.ReelInSpeed;float dist=Vector2.Distance(t.Pos,mouth);float el=LTongueElasticRange(t),tot=LTongueRange(t);if(rng.NextDouble()<.5&&dist>Lerp(el,tot,.75f))t.ReelIn=Math.Min(t.ReelIn+.01f,1f);
                Vector2 d=SafeNormalize(t.Pos-mouth);float massFac=c.MainChunk.Mass/(c.MainChunk.Mass+o.MainChunk.Mass);float drag=LTongueDrag(t,dist,false);Vector2 a=d*(drag*(1f-massFac));c.MainChunk.Vel+=a;c.MainChunk.Pos+=a;Vector2 b=d*(drag*massFac*t.PullAtChunkRatio);o.MainChunk.Vel-=b;o.MainChunk.Pos-=b;
            }
        }
        else if(t.State==RainWorldLizardTongueState.StuckInTerrain)
        {
            t.LastPos=t.Pos;t.Vel=Vector2.Zero;float dist=Vector2.Distance(t.Pos,mouth);Vector2 d=SafeNormalize(t.Pos-mouth);float drag=LTongueDrag(t,dist,true);c.MainChunk.Vel+=d*drag;c.MainChunk.Pos+=d*drag;t.ReelIn-=t.ReelInSpeed;
        }
        else if(t.State==RainWorldLizardTongueState.Retracting)
        {
            t.LastPos=t.Pos;t.Pos+=t.Vel;float dist=Vector2.Distance(t.Pos,mouth);Vector2 forward=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);Vector2 retractTarget=mouth+forward*(dist*.5f);t.Vel=Vector2.Lerp(t.Vel,SafeNormalize(retractTarget-t.Pos)*((Vector2.Distance(t.Pos,retractTarget)+5f)*.5f),.5f);if(Vector2.Distance(t.Pos,mouth)<10f){t.State=RainWorldLizardTongueState.Hidden;t.AttachedCreatureId=-1;}
        }
        float dNow=Vector2.Distance(t.Pos,mouth);float elNow=Math.Max(.0001f,LTongueElasticRange(t)),totNow=Math.Max(elNow+.0001f,LTongueRange(t));float stretched=InvLerp(0f,elNow,dNow),super=InvLerp(elNow,totNow,dNow),combined=InvLerp(0f,Math.Max(.0001f,t.TotalRange),dNow);Vector2 tongueDir=SafeNormalize(t.Pos-mouth);if(tongueDir==Vector2.Zero)tongueDir=Vector2.UnitX;
        for(int i=0;i<t.Segments.Length;i++)
        {
            t.LastSegments[i]=t.Segments[i];float q=i/(float)Math.Max(1,t.Segments.Length-1),edge=MathF.Abs(i-(t.Segments.Length-1)*.5f)/Math.Max(.5f,(t.Segments.Length-1)*.5f);float ff=t.State==RainWorldLizardTongueState.Retracting?1f:edge;
            Vector2 graph=t.Pos;Vector2 aDir=SafeNormalize(graph-mouth);Vector2 bodyForward=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);Vector2 shaped=SafeNormalize(Vector2.Lerp(aDir,bodyForward,MathF.Pow(1f-q,1f+MathF.Pow(stretched,2f)*10f)*.5f));Vector2 target=mouth+shaped*(Vector2.Distance(mouth,graph)*q);float lerp=Math.Max(stretched*.05f+super*.2f,MathF.Pow(ff,3f));t.Segments[i]=Vector2.Lerp(t.Segments[i],target,lerp);if(IsSolid(t.Segments[i],doc,false))t.Segments[i]=t.LastSegments[i];
            float rad=1f;if(c.Template.Type is "BlueLizard" or "CyanLizard" or "PeachLizard")rad=(2f+Lerp(3f,1f,edge)*(1f-MathF.Sqrt(combined)))/(1f+q*.5f+(super+.5f)*.5f*(1f-edge));else if(c.Template.Type=="WhiteLizard")rad=(2f+.75f*(1f-combined)+Lerp(8f,1f,edge)*(1f-MathF.Sqrt(combined)))/(1f+q*.5f+(super+.5f)*3f*(1f-edge));else if(c.Template.Type=="Salamander")rad=(3f+.5f*(1f-combined)+Lerp(8f,1f,edge)*(1f-MathF.Pow(combined,.3f)))/(1f+q*.5f+(super+.5f)*2f*(1f-edge));else if(c.Template.Type=="IndigoLizard")rad=((2f+Lerp(3f,1f,edge)*(1f-MathF.Sqrt(combined)))/(1f+q*.5f+(super+.5f)*.5f*(1f-edge)))*1.5f;t.SegmentRadii[i]=Math.Max(.5f,rad);
        }
    }

    private void UpdateLizardSpit(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        bool can=c.Template.Type is "RedLizard" or "SpitLizard";if(!can)return;if(s.SpitCooldown>0)s.SpitCooldown--;
        var focus=Creatures.FirstOrDefault(x=>x.Id==s.FocusCreatureId&&!x.Dead);
        if(focus!=null&&s.SpitCooldown<=0&&Vector2.Distance(c.Center,focus.Center)>120f&&Vector2.Distance(c.Center,focus.Center)<900f)
        {
            bool atSpit=s.Behavior!=RainWorldLizardBehavior.GoToSpitPos||Vector2.Distance(c.Center,s.LurkPos)<50f;bool visual=VultureVisualContact(s.Head,focus.Center,doc);
            if(atSpit&&visual&&(s.SpitRandomCycle<0||s.SpitWantCounter>40||rng.NextDouble()<.02))
            {
                Vector2 target=focus.Center;float dist=Vector2.Distance(target,c.MainChunk.Pos);float aimUp=s.SpitGeneralAimUp+Lerp(-.15f,.15f,(float)rng.NextDouble());target.Y+=MathF.Pow(dist,Lerp(1.2f,1.55f,aimUp))*.015f*aimUp;target+=focus.MainChunk.Vel*(dist*.01f*(float)rng.NextDouble());Vector2 muzzle=c.Chunks[0].Pos+SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos)*10f,aim=SafeNormalize(target-muzzle),forward=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);
                if(Vector2.Dot(aim,forward)>.3f){SpawnLizardSpit(s,muzzle,aim*40f);s.SpitCooldown=12;c.Chunks[2].Pos-=aim*8f;c.Chunks[1].Pos-=aim*4f;c.Chunks[2].Vel-=aim*2f;c.Chunks[1].Vel-=aim;s.JawOpen=1f;s.SpitGeneralAimUp=Lerp(s.SpitGeneralAimUp,.5f,.003f);}
            }
        }
        for(int si=s.Spits.Count-1;si>=0;si--)
        {
            var sp=s.Spits[si];sp.LastPos=sp.Pos;sp.Pos+=sp.Vel;sp.Vel.Y-=.9f;
            for(int i=0;i<sp.SlimeCount;i++)
            {
                sp.Slime[i,1]=sp.Slime[i,0];sp.Slime[i,0]+=sp.Slime[i,2];sp.Slime[i,2]*=.99f;sp.Slime[i,2].Y-=.9f;int parent=(int)sp.Slime[i,3].X;Vector2 anchor=parent<0||parent>=sp.SlimeCount?sp.Pos:sp.Slime[parent,0];float ideal=sp.Slime[i,3].Y*sp.MassLeft;Vector2 d=anchor-sp.Slime[i,0];float len=Math.Max(.001f,d.Length());Vector2 corr=d/len*(ideal-len)*(parent<0?.9f:.5f);sp.Slime[i,0]-=corr;sp.Slime[i,2]-=corr;if(parent>=0){sp.Slime[parent,0]+=corr;sp.Slime[parent,2]+=corr;}
            }
            bool hit=IsSolid(sp.Pos,doc,false);RainWorldCreatureInstance victim=null;foreach(var o in Creatures){if(o==c||o.Dead)continue;if(Vector2.Distance(sp.Pos,o.Center)<o.MainChunk.Rad+4f){victim=o;break;}}
            if(victim!=null){victim.MainChunk.Vel+=sp.Vel*.6f/Math.Max(1f,victim.MainChunk.Mass);sp.Vel*=.25f;sp.StuckCreatureId=victim.Id;sp.MassLeft=.99f;hit=true;}
            if(hit){sp.Pos=sp.LastPos;sp.Vel*=new Vector2(.2f,.8f);if(sp.MassLeft>=1f)sp.MassLeft=.99f;}
            if(sp.MassLeft<1f)sp.MassLeft-=Lerp(.5f,1.5f,sp.DisappearSpeed)/(sp.StuckCreatureId>=0?120f:30f);
            if(sp.MassLeft<=0f||sp.Pos.Y<-300)s.Spits.RemoveAt(si);
        }
    }

    private void SpawnLizardSpit(RainWorldLizardRuntimeState s,Vector2 pos,Vector2 vel)
    {
        int n=(int)Lerp(8f,15f,(float)rng.NextDouble());var sp=new RainWorldLizardSpitRuntime{LastPos=pos,Vel=vel,Pos=pos+vel,FallOff=rng.Next(2,100),DisappearSpeed=(float)rng.NextDouble(),Slime=new Vector2[n,4]};
        for(int i=0;i<n;i++){sp.Slime[i,0]=pos+LRandomUnit(rng)*(4f*(float)rng.NextDouble());sp.Slime[i,1]=sp.Slime[i,0];sp.Slime[i,2]=vel+LRandomUnit(rng)*(4f*(float)rng.NextDouble());int parent=i==0||rng.NextDouble()<.3?-1:(rng.NextDouble()>=.7?rng.Next(0,n):i-1);sp.Slime[i,3]=new Vector2(parent,Lerp(3f,8f,(float)rng.NextDouble()));}s.Spits.Add(sp);
    }

    private void UpdateLizardSpecialModules(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        string t=c.Template.Type;float speed=c.MainChunk.Vel.Length();
        if(t=="WhiteLizard"||t=="ZoopLizard")
        {
            // LizardGraphics.DrawSprites samples RoomCamera.PixelColorAtCoordinate at all 3 body chunks.
            Vector4 c0=s.EffectColor,c1=s.EffectColor,c2=s.EffectColor;bool p0=Program.TrySampleCreatureRoomColor(c.Chunks[0].Pos,out c0),p1=Program.TrySampleCreatureRoomColor(c.Chunks[1].Pos,out c1),p2=Program.TrySampleCreatureRoomColor(c.Chunks[2].Pos,out c2);
            Vector4 sample=(p0&&p1&&p2)?((Vector4.DistanceSquared(c0,c1)<.000001f)?c0:(Vector4.DistanceSquared(c1,c2)<.000001f?c1:(Vector4.DistanceSquared(c2,c0)<.000001f?c2:(c0+c1+c2)/3f))):s.EffectColor;
            s.CamoColor=Vector4.Lerp(s.CamoColor,sample,.1f);
            if(t=="WhiteLizard")
            {
                // CamoAmountControlled(): run speed controls drag, while tongue/lunge forces camouflage off.
                float drag=InvLerp(.65f,.4f,s.RunSpeed);float target=(s.Lunging||s.Tongue?.Out==true)?0f:drag;s.CamoAmount=Math.Clamp(Vlerp(s.CamoAmount,target,.1f*(float)rng.NextDouble()),.15f,1f);
                s.BodyColor=Vector4.Lerp(s.EffectColor,s.CamoColor,s.CamoAmount);
            }
            else s.BodyColor=s.EffectColor; // Zoop only tracks whitePickUpColor; snow saturation controls its blend.
        }
        else s.BodyColor=s.EffectColor;
        if(t=="BasiliskLizard")
        {
            // Watcher.BasiliskSlowField.Update verbatim math. BasiliskMushroomField is 1 for a conscious, non-muddy fresh preview spawn.
            s.BasiliskSmoothedVel=Vector2.Lerp(s.BasiliskSmoothedVel,c.MainChunk.Vel,.2f);float sm=s.BasiliskSmoothedVel.Length();s.BasiliskSinCounter+=1f/Lerp(50f,10f,InvLerp(3f,20f,sm));if(s.BasiliskSinCounter>1f)s.BasiliskSinCounter-=1f;float num=.1f+.9f*MathF.Pow(InvLerp(.1f,20f,sm),2f);float intensity=(1f-num)*InvLerp(.1f,20f,sm)+num*(.5f+.5f*MathF.Sin(s.BasiliskSinCounter*MathF.PI*2f));intensity=MathF.Pow(Math.Max(0f,intensity),InvLerp(18f,3f,sm));s.BasiliskField=intensity*10f;
            float mushroomField=1f;foreach(var o in Creatures)if(o!=c&&!o.Dead&&Vector2.Distance(o.Center,c.Center)<150f*mushroomField)o.MainChunk.Vel*=.97f;
        }
        if(t=="BlizzardLizard")
        {
            // Watcher.BlizzardBeam / BlizzardHaloShine / BlizzardSteam Update() state.
            s.BlizzardLastBeamSize=s.BlizzardBeamSize;s.BlizzardBeamWibble++;s.BlizzardBeamSize=MathF.Abs(MathF.Sin(s.BlizzardBeamWibble*.44f));s.BlizzardHaloWibble++;
            bool preHasBeam=s.BlizzardBeamTimer>85&&s.BlizzardBeamTimer<170;if(preHasBeam)s.BlizzardHaloHeat+=.02f;else{s.BlizzardHaloHeat*=.97f+Math.Clamp(s.BlizzardHaloHeat,0f,1f)*.03f;s.BlizzardHaloHeat=Math.Max(s.BlizzardHaloHeat-.0019f,0f);}
            s.BlizzardHeatersHeat[1]=s.BlizzardHeatersHeat[0];s.BlizzardHeatersHeat[2]=Math.Min(s.BlizzardHeatersHeat[2]+1f/600f,1f);s.BlizzardHeatersHeat[0]=Lerp(s.BlizzardHeatersHeat[0],s.BlizzardHeatersHeat[2],.7f);if(MathF.Pow((float)rng.NextDouble(),2f)<.3f&&MathF.Pow((float)rng.NextDouble(),2f)<s.BlizzardHeatersHeat[2]*2f)s.BlizzardHeatersHeat[0]=Math.Min(s.BlizzardHeatersHeat[0],(1f-(float)rng.NextDouble()*.3f)*s.BlizzardHeatersHeat[2]);
            var prey=Creatures.FirstOrDefault(x=>x.Id==s.FocusCreatureId&&!x.Dead);bool visible=prey!=null&&VultureVisualContact(c.MainChunk.Pos,prey.Center,doc);
            if(s.Behavior==RainWorldLizardBehavior.Hunt&&s.BlizzardBeamTimer==0&&visible)
            {
                s.BlizzardTargetInView=Math.Min(s.BlizzardTargetInView+1,220);float fac=Math.Min(s.BlizzardTargetInView/220f,1f);float dist=Vector2.Distance(prey.Center,c.MainChunk.Pos);if(rng.NextDouble()<(dist<700f?.03f:.05f)*fac)s.BlizzardBeamTimer=1;
            }
            else if(s.BlizzardTargetInView>0)s.BlizzardTargetInView--;
            s.BlizzardOpenShield=s.BlizzardBeamTimer==0&&!c.Dead;
            if(s.BlizzardBeamTimer>0){s.BlizzardBeamTimer++;if(c.Dead||prey==null)s.BlizzardBeamTimer+=5;if(s.BlizzardBeamTimer>=1000)s.BlizzardBeamTimer=0;}
            if(s.BlizzardOpenShield)
            {
                if(MathF.Abs(s.BlizzardShieldSpin)<.0001f)s.BlizzardShieldSpin=rng.NextDouble()>.5?.01f:-.01f;float targetSpin=s.BlizzardShieldSpin>0?1f:-1f;s.BlizzardShieldSpin=MathF.Abs(targetSpin-s.BlizzardShieldSpin)<=.01f?targetSpin:s.BlizzardShieldSpin+MathF.Sign(targetSpin-s.BlizzardShieldSpin)*.01f;
                foreach(var o in Creatures)if(o!=c&&!o.Dead)foreach(var ch in o.Chunks){float dist=Vector2.Distance(c.MainChunk.Pos,ch.Pos);if(dist>=170f)continue;Vector2 v=SafeNormalize(ch.Pos-c.MainChunk.Pos)*(1f-dist/170f)*(VultureVisualContact(c.MainChunk.Pos,ch.Pos,doc)?2f:.5f);Vector2 push=v+LPerp(v)*(.3f*s.BlizzardShieldSpin);ch.Vel+=LClampVector(push/Math.Max(.001f,ch.Mass),10f);}
            }
            else {float d=.01f;s.BlizzardShieldSpin=MathF.Abs(s.BlizzardShieldSpin)<=d?0f:s.BlizzardShieldSpin-MathF.Sign(s.BlizzardShieldSpin)*d;}
            s.BlizzardCharge=Math.Min(s.BlizzardBeamTimer/85f,1f);bool hasBeam=s.BlizzardBeamTimer>85&&s.BlizzardBeamTimer<170;s.BlizzardBeam=hasBeam?1f:0f;s.BlizzardSteam=Vlerp(s.BlizzardSteam,hasBeam?1f:(MathF.Abs(s.BlizzardShieldSpin)>.01f?.35f:.05f),.08f);
            Vector2 beamAim=prey?.Center??s.LookPos;s.BlizzardBeamHitPos=BlizzardRayEnd(c.MainChunk.Pos,beamAim,doc);
            if(hasBeam)
            {
                Vector2 aim=beamAim;Vector2 end=s.BlizzardBeamHitPos,dir=SafeNormalize(end-c.MainChunk.Pos);float maxDist=Vector2.Distance(c.MainChunk.Pos,end);
                foreach(var o in Creatures)if(o!=c&&!o.Dead)for(int ci=0;ci<o.Chunks.Count;ci++){var ch=o.Chunks[ci];float ray=DistancePointSegment(ch.Pos,c.MainChunk.Pos,end)-ch.Rad;if(ray<10f&&Vector2.Distance(c.MainChunk.Pos,ch.Pos)<maxDist){ch.Vel+=dir*4f;if(rng.NextDouble()<(o.Template.Type=="Slugcat"?.2f:.02f))o.Dead=true;}}
            }
        }
        if(t=="IndigoLizard")s.IndigoMud=Vlerp(s.IndigoMud,IsSand(c.Center,doc)?1f:0f,.08f);
        if(t=="PeachLizard")s.PeachBurrow=Vlerp(s.PeachBurrow,IsSand(c.Center,doc)?.9f:0f,.08f);
        if(s.YellowCallCounter>0)s.YellowCallCounter--;
    }

    private static float DistancePointSegment(Vector2 p,Vector2 a,Vector2 b){Vector2 ab=b-a;float d=Vector2.Dot(ab,ab);if(d<.0001f)return Vector2.Distance(p,a);float q=Math.Clamp(Vector2.Dot(p-a,ab)/d,0,1);return Vector2.Distance(p,a+ab*q);}
    private static Vector2 BlizzardRayEnd(Vector2 from,Vector2 aim,LevelDocument doc){Vector2 d=SafeNormalize(aim-from);if(d==Vector2.Zero)d=Vector2.UnitX;Vector2 p=from;for(int i=0;i<80;i++){Vector2 n=p+d*10f;if(IsSolid(n,doc,false))break;p=n;}return p;}

    private static IEnumerable<((int x,int y) tile,float cost,RainWorldMovementType type)> LizardNeighbors(RainWorldCreatureInstance c,(int x,int y) p,LevelDocument doc)
    {
        // Rain World 1.11.8 AImapper.FindPassagesOfCurrentTile() local-room translation.
        // IMPORTANT: Standard links are FOUR-DIRECTIONAL only. Diagonals are authored as Slope/OpenDiagonal/
        // SemiDiagonalReach; treating all eight neighbours as Standard destroys LizardPather topology.
        var lp=c.Lizard?.P;if(lp==null)yield break;
        int Acc(int x,int y)=>!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y)?8:LizardAccessibilityAtTile(x,y,doc,lp);
        bool Walkable(int x,int y){int a=Acc(x,y);return a!=0&&a!=7&&a!=8;}
        bool AllowedTile(int x,int y)
        {
            int a=Acc(x,y);if(a<=0||a>=8)return false;
            if(!lp.AccessibilityAllowed[Math.Clamp(a,0,lp.AccessibilityAllowed.Length-1)])return false;
            Vector2 wc=TileCenter((x,y));if(IsWater(wc,doc)&&!lp.Swimmer&&lp.WaterPathingResistance>=5f)return false;
            return true;
        }
        bool Allows(RainWorldMovementType mt)=>mt==RainWorldMovementType.Standard||mt==RainWorldMovementType.Slope||mt==RainWorldMovementType.OpenDiagonal||lp.ConnectionResistance.ContainsKey(mt);
        float Resistance(RainWorldMovementType mt)=>lp.ConnectionResistance.TryGetValue(mt,out float r)?Math.Max(.01f,r):1f;
        float TerrainCost(int x,int y,int dx,int dy)
        {
            int a=Acc(x,y);var ts=lp.TerrainSpeeds[Math.Clamp(a,0,lp.TerrainSpeeds.Length-1)];
            float axis=dx!=0?ts.Horizontal:(dy>0?ts.Up:ts.Down);float cost=1f/Math.Max(.02f,ts.Speed*Math.Max(.05f,axis));
            if(IsWater(TileCenter((x,y)),doc))cost*=Math.Max(.05f,lp.WaterPathingResistance);
            // LizardAI.TravelPreference Watcher burrow costs. Indigo and Peach are the two
            // supplied breeds whose template allows AItile.Accessibility.Sand.
            if(c.Template.Type is "IndigoLizard" or "PeachLizard")
            {
                if(c.Chunks.Count>0&&c.Chunks[0].Burrow&&a!=9)cost+=5f;
                if(c.HasDestination&&RainWorldTerrainRuntime.Models.Count>0)
                {
                    Vector2 surface=RainWorldTerrainRuntime.SnapToTerrain(doc,TileCenter((x,y)),0f,out _,TileCenter(p),false);
                    int sy=(int)(surface.Y/20f);var gd=WorldToTile(c.Destination,doc);int man=Math.Abs(x-gd.x)+Math.Abs(y-gd.y);
                    if(y<=sy&&man>5)cost+=Lerp(7f,0f,Math.Min(sy-y,4)/4f);
                }
            }
            return cost;
        }
        float LinkCost(RainWorldMovementType mt,int x,int y,int dx,int dy,int distance=1)=>TerrainCost(x,y,dx,dy)*Resistance(mt)*Math.Max(1,distance);

        // AImapper: four cardinal Standard outgoing paths are created first; creature-template legality filters them later.
        foreach(var d in new[]{(dx:1,dy:0),(dx:-1,dy:0),(dx:0,dy:1),(dx:0,dy:-1)})
        {
            int x=p.x+d.dx,y=p.y+d.dy;if(!AllowedTile(x,y))continue;
            yield return ((x,y),LinkCost(RainWorldMovementType.Standard,x,y,d.dx,d.dy),RainWorldMovementType.Standard);
        }

        // ReachUp: exactly x, y+2. DoubleReachUp: x, y+3. ReachDown: x, y-2.
        if(Allows(RainWorldMovementType.ReachUp) && Acc(p.x,p.y+1)!=8 && Walkable(p.x,p.y+2) && Acc(p.x,p.y+1)>Acc(p.x,p.y) && Acc(p.x,p.y+2)<Acc(p.x,p.y+1) && AllowedTile(p.x,p.y+2))
            yield return ((p.x,p.y+2),LinkCost(RainWorldMovementType.ReachUp,p.x,p.y+2,0,1,2),RainWorldMovementType.ReachUp);
        if(Allows(RainWorldMovementType.DoubleReachUp) && Walkable(p.x,p.y+3) && Acc(p.x,p.y+1)!=8 && Acc(p.x,p.y+2)!=8 && Acc(p.x,p.y+1)>Acc(p.x,p.y) && Acc(p.x,p.y+1)>Acc(p.x,p.y+3) && Acc(p.x,p.y+2)>Acc(p.x,p.y) && Acc(p.x,p.y+2)>Acc(p.x,p.y+3) && AllowedTile(p.x,p.y+3))
            yield return ((p.x,p.y+3),LinkCost(RainWorldMovementType.DoubleReachUp,p.x,p.y+3,0,1,3),RainWorldMovementType.DoubleReachUp);
        if(Allows(RainWorldMovementType.ReachDown) && Acc(p.x,p.y-1)!=8 && Walkable(p.x,p.y-2) && Acc(p.x,p.y-1)>Acc(p.x,p.y) && Acc(p.x,p.y-2)<Acc(p.x,p.y+1) && AllowedTile(p.x,p.y-2))
            yield return ((p.x,p.y-2),LinkCost(RainWorldMovementType.ReachDown,p.x,p.y-2,0,-1,2),RainWorldMovementType.ReachDown);

        // Exact straight-drop scan. Unlike the old adapter this includes water-surface destinations.
        if(Acc(p.x,p.y-1)!=8 && Acc(p.x,p.y-1)>Acc(p.x,p.y))
        {
            int dropCount=0;var reserved=new HashSet<int>();
            for(int y=p.y-1;y>0;y--)
            {
                int a=Acc(p.x,y);dropCount++;
                if(Allows(RainWorldMovementType.DropToFloor) && (a==1||a==2) && (LizardTileSolid(p.x,y-1,doc)||LizardTilePlatform(p.x,y-1,doc)))
                {if(AllowedTile(p.x,y))yield return ((p.x,y),LinkCost(RainWorldMovementType.DropToFloor,p.x,y,0,-1,p.y-y),RainWorldMovementType.DropToFloor);reserved.Add(y);reserved.Add(y-1);reserved.Add(y+1);break;}
                if(Allows(RainWorldMovementType.DropToClimb) && a==4 && Acc(p.x,y+1)>a)
                {if(AllowedTile(p.x,y))yield return ((p.x,y),LinkCost(RainWorldMovementType.DropToClimb,p.x,y,0,-1,p.y-y),RainWorldMovementType.DropToClimb);reserved.Add(y);}
                if(Allows(RainWorldMovementType.DropToWater) && IsWater(TileCenter((p.x,y)),doc))
                {if(AllowedTile(p.x,y)||lp.Swimmer)yield return ((p.x,y),LinkCost(RainWorldMovementType.DropToWater,p.x,y,0,-1,p.y-y),RainWorldMovementType.DropToWater);reserved.Add(y);}
                if(a==8)break;
            }
            // AImapper side-drop search after a fall of >=4 tiles. This is important around ledges.
            if(dropCount>=4)
            {
                foreach(int sx in new[]{1,-1})
                {
                    for(int y=p.y-4;y>0 && Acc(p.x+sx,y)!=8 && Acc(p.x,y)!=8;y--)
                    {
                        int a=Acc(p.x+sx,y);
                        if(Allows(RainWorldMovementType.DropToFloor) && (a==1||a==2) && Acc(p.x+sx,y+1)!=8 && Acc(p.x+sx,y+2)!=8 && (LizardTileSolid(p.x+sx,y-1,doc)||LizardTilePlatform(p.x+sx,y-1,doc)))
                        {if(!reserved.Contains(y)&&AllowedTile(p.x+sx,y))yield return ((p.x+sx,y),LinkCost(RainWorldMovementType.DropToFloor,p.x+sx,y,sx,-1,p.y-y),RainWorldMovementType.DropToFloor);break;}
                        if(Allows(RainWorldMovementType.DropToClimb) && a==4 && Acc(p.x+sx,y+1)!=8 && Acc(p.x+sx,y+2)!=8 && Acc(p.x+sx,y+1)>a && !reserved.Contains(y) && AllowedTile(p.x+sx,y))
                            yield return ((p.x+sx,y),LinkCost(RainWorldMovementType.DropToClimb,p.x+sx,y,sx,-1,p.y-y),RainWorldMovementType.DropToClimb);
                    }
                }
            }
        }

        // Horizontal/diagonal lizard passages from FindPassagesOfCurrentTile().
        foreach(int dx in new[]{-1,1})
        {
            if(Allows(RainWorldMovementType.ReachOverGap) && Acc(p.x+dx,p.y)!=8 && Walkable(p.x+dx*2,p.y) && Acc(p.x+dx,p.y)>Acc(p.x,p.y) && Acc(p.x+dx*2,p.y)<Acc(p.x+dx,p.y) && AllowedTile(p.x+dx*2,p.y))
                yield return ((p.x+dx*2,p.y),LinkCost(RainWorldMovementType.ReachOverGap,p.x+dx*2,p.y,dx,0,2),RainWorldMovementType.ReachOverGap);
            if(Allows(RainWorldMovementType.LizardTurn) && Acc(p.x,p.y)==1 && Acc(p.x+dx,p.y)==1 && Acc(p.x,p.y+1)!=8 && Acc(p.x+dx,p.y+1)!=8 && AllowedTile(p.x+dx,p.y))
                yield return ((p.x+dx,p.y),LinkCost(RainWorldMovementType.LizardTurn,p.x+dx,p.y,dx,0),RainWorldMovementType.LizardTurn);

            // Floor slope forward and the explicit reverse link AImapper inserts into the upper tile.
            if(Allows(RainWorldMovementType.Slope) && Acc(p.x,p.y)==1 && LizardTileSlope(p.x+dx,p.y,doc) && Acc(p.x+dx,p.y+1)==1 && AllowedTile(p.x+dx,p.y+1))
                yield return ((p.x+dx,p.y+1),LinkCost(RainWorldMovementType.Slope,p.x+dx,p.y+1,dx,1),RainWorldMovementType.Slope);
            if(Allows(RainWorldMovementType.Slope) && Acc(p.x,p.y)==1 && LizardTileSlope(p.x,p.y-1,doc) && Acc(p.x+dx,p.y-1)==1 && AllowedTile(p.x+dx,p.y-1))
                yield return ((p.x+dx,p.y-1),LinkCost(RainWorldMovementType.Slope,p.x+dx,p.y-1,dx,-1),RainWorldMovementType.Slope);

            // OpenDiagonal is symmetric because AImapper stores both forward and reverse connections.
            if(Allows(RainWorldMovementType.OpenDiagonal))
            {
                foreach(int dy in new[]{1,-1})
                {
                    int tx=p.x+dx,ty=p.y+dy;if(Acc(tx,p.y)==8||Acc(p.x,ty)==8||!AllowedTile(tx,ty))continue;
                    int da=Acc(tx,ty),mx=Math.Max(Acc(p.x,p.y),da);
                    if(Acc(tx,p.y)>mx&&Acc(p.x,ty)>mx)
                        yield return ((tx,ty),LinkCost(RainWorldMovementType.OpenDiagonal,tx,ty,dx,dy),RainWorldMovementType.OpenDiagonal);
                }
            }

            // CeilingSlope forward and its explicit reverse.
            if(Allows(RainWorldMovementType.CeilingSlope) && (Acc(p.x,p.y)==6||Acc(p.x,p.y)==5) && LizardTileSlope(p.x+dx,p.y,doc) && (Acc(p.x+dx,p.y-1)==6||Acc(p.x+dx,p.y-1)==5) && AllowedTile(p.x+dx,p.y-1))
                yield return ((p.x+dx,p.y-1),LinkCost(RainWorldMovementType.CeilingSlope,p.x+dx,p.y-1,dx,-1),RainWorldMovementType.CeilingSlope);
            if(Allows(RainWorldMovementType.CeilingSlope) && (Acc(p.x,p.y)==6||Acc(p.x,p.y)==5) && LizardTileSlope(p.x,p.y+1,doc) && (Acc(p.x+dx,p.y+1)==6||Acc(p.x+dx,p.y+1)==5) && AllowedTile(p.x+dx,p.y+1))
                yield return ((p.x+dx,p.y+1),LinkCost(RainWorldMovementType.CeilingSlope,p.x+dx,p.y+1,dx,1),RainWorldMovementType.CeilingSlope);
        }

        if(Allows(RainWorldMovementType.SemiDiagonalReach))
        {
            // Vertical-major +/-1,+/-2 forms. AImapper authors one direction and explicitly inserts reverse.
            foreach(int dx in new[]{-1,1})foreach(int sy in new[]{-1,1})
            {
                int tx=p.x+dx,ty=p.y+2*sy,sa=Acc(p.x,p.y),da=Acc(tx,ty);if(!Walkable(tx,ty)||!AllowedTile(tx,ty))continue;
                int a1=Acc(p.x,p.y+sy),a2=Acc(tx,p.y+sy),a3=Acc(tx,p.y),a4=Acc(p.x,ty);
                if(a1==8||a2==8||(a3==8&&a4==8))continue;
                if(a1>sa&&a1>da&&a2>sa&&a2>da&&a3>sa&&a3>da&&a4>sa&&a4>da)
                    yield return ((tx,ty),LinkCost(RainWorldMovementType.SemiDiagonalReach,tx,ty,dx,sy,3),RainWorldMovementType.SemiDiagonalReach);
            }
            // Horizontal-major +/-2,+/-1 forms.
            foreach(int sx in new[]{-1,1})foreach(int dy in new[]{-1,1})
            {
                int tx=p.x+2*sx,ty=p.y+dy,sa=Acc(p.x,p.y),da=Acc(tx,ty);if(!Walkable(tx,ty)||!AllowedTile(tx,ty))continue;
                int a1=Acc(p.x+sx,p.y),a2=Acc(p.x+sx,ty),a3=Acc(p.x,ty),a4=Acc(tx,p.y);
                if(a1==8||a2==8||(a3==8&&a4==8))continue;
                if(a1>sa&&a1>da&&a2>sa&&a2>da&&a3>sa&&a3>da&&a4>sa&&a4>da)
                    yield return ((tx,ty),LinkCost(RainWorldMovementType.SemiDiagonalReach,tx,ty,sx,dy,3),RainWorldMovementType.SemiDiagonalReach);
            }
        }

    }


}
