using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal enum RainWorldVultureBehavior { Idle, Hunt, EscapeRain, ReturnPrey, GetUnstuck, Disencouraged, GoToMask }
internal enum RainWorldVultureWingMode { Climb, Fly }

internal sealed class RainWorldVultureWingRuntime
{
    public int Side;
    public RainWorldVultureWingMode Mode=RainWorldVultureWingMode.Climb;
    public float FlyingMode;
    public Vector2[] Pos=new Vector2[8];
    public Vector2[] LastPos=new Vector2[8];
    public Vector2[] Vel=new Vector2[8];
    public float[] StretchedFac=new float[8];
    public bool[] TerrainContact=new bool[8];
    public bool HasAnyGrip;
    public int SegmentsGrippingTerrain;
    public int FramesHittingTerrain;
    public int FramesWithoutReaching;
    public int OtherTentacleIsFlying;
    public int GrabDelay;
    public bool HasGrabDest;
    public bool AttachedAtTip;
    public Vector2 GrabDest;
    public Vector2 DesiredGrabPos;
}

internal sealed class RainWorldVultureFeatherRuntime
{
    public float WingPosition,Width,ContractedLength,ExtendedLength,ExtendedFac,ContractSpeed=.02f,Lose,BrokenColor;
    public int ContractMode; // 0 Even, 1 Jerky, 2 Jammed (VultureFeather.ContractMode)
    public Vector2 Pos,LastPos,Vel;
    public float CurrentLength=>ContractedLength+(ExtendedLength-ContractedLength)*Math.Clamp(ExtendedFac,0f,1f);
}

internal enum RainWorldKingTuskMode { Attached, Charging, ShootingOut, StuckInCreature, StuckInWall, Dangling, Retracting }

internal sealed class RainWorldKingTuskRuntime
{
    public int Side,ModeCounter;
    public RainWorldKingTuskMode Mode=RainWorldKingTuskMode.Attached;
    public readonly Vector2[,] ChunkPoints=new Vector2[2,3];
    public readonly Vector2[,] Wire=new Vector2[20,4];
    public Vector2 ShootDir=Vector2.UnitX;
    public Vector2? StuckInWallPos;
    public float Attached=1f,CurrWireLength=500f,WireLoose,LastWireLoose,WireExtraSlack,Elasticity=.9f,LaserAlpha,LastLaserAlpha,LaserPower,Stuck;
    public int ImpaledCreatureId=-1;
    public bool ReadyToShoot=>Mode==RainWorldKingTuskMode.Attached&&LaserPower>=.999f;
}

internal sealed class RainWorldKingTusksRuntime
{
    public readonly RainWorldKingTuskRuntime[] Tusks={new RainWorldKingTuskRuntime{Side=0},new RainWorldKingTuskRuntime{Side=1}};
    public float HeadRot,LastHeadRot,EyesOut,LastEyesOut,EyesOutCycle,EyesHomeIn,LastEyesHome,PatternDisplace;
    public Vector2 PreyPos,LastPreyPos,PreyVelEstimate;
    public readonly Vector2[] TargetTrail=new Vector2[15];
    public int NoShootDelay=220,TargetId=-1;
    public readonly RainWorldVultureSmokeEmitterRuntime Smoke=new();
}

internal sealed class RainWorldVultureRuntimeState
{
    public RainWorldVultureBehavior Behavior=RainWorldVultureBehavior.Idle;
    public bool IsKing;
    public RainWorldKingTusksRuntime KingTusks;
    public int TimeInRoom,FocusCreatureId=-1,Stuck,StuckShake,StuckShakeDuration=30,StillTicks,IdleRetarget,SnapFrames,SnapTargetId=-1,StuckCounter;
    public int LandingBrake,DontSwitchModesCounter,TimeSinceLastTakeoff,ReleaseGrippingTentacle;
    public Vector2 LandingBrakePos;
    public readonly int[] ThrusterTicks=new int[4];
    public float Disencouraged,WingFlapAmplitude=1f,WingFlap,TuskCharge,JetFuel=1f;
    public bool HoverStill,LastHoverStill,PreyInTuskChargeRange,Mask=true,HangingInTentacle;
    public Vector2 HoverPos,MoveDirection,LastCenter,SnapAtPos,UnstuckGoal,LookPos;
    public int LookFocusDelay,LookCreatureId=-1;
    public readonly List<Vector2> PastPositions=new();
    public readonly RainWorldVultureWingRuntime[] Wings={new RainWorldVultureWingRuntime{Side=0},new RainWorldVultureWingRuntime{Side=1}};
    public readonly Vector2[] Neck=new Vector2[4],NeckLast=new Vector2[4],NeckVel=new Vector2[4];
    public readonly float[] NeckStretchedFac=new float[4];
    public readonly List<RainWorldVultureFeatherRuntime>[] Feathers={new(),new()};
    public readonly List<Vector2>[] Appendages={new(),new()};
    public readonly List<Vector2>[] AppendagesLast={new(),new()};
    public readonly List<Vector2>[] AppendageVel={new(),new()};
    public readonly List<float>[] AppendageRad={new(),new()};
    public readonly List<float>[] AppendageConRad={new(),new()};
    public readonly List<float>[] AppendageStretchedRad={new(),new()};
    public readonly Vector2[] Tusks=new Vector2[2],TuskLast=new Vector2[2],TuskVel=new Vector2[2];
    public readonly float[] TuskRotations=new float[2];
    public readonly Vector2[,] Shells=new Vector2[4,3];
    public readonly float[,] ShellModes=new float[2,2];
    public readonly int[] ShellModeChangeCounter=new int[2];
    public int FeathersPerWing,HeadGraphic=8,ChangeHeadGraphicCounter;
    public float ColorAH,ColorAS,ColorAL,ColorBH,ColorBS,ColorBL;
    public readonly RainWorldVultureSmokeEmitterRuntime[] Smoke={new(),new(),new(),new()};
    public readonly Vector2[,,] NeckTubes=new Vector2[2,15,3];
}

internal sealed partial class RainWorldCreatureRuntime
{
    private static float InvLerp(float a,float b,float v)=>Math.Abs(b-a)<.00001f?0f:Math.Clamp((v-a)/(b-a),0f,1f);
    private static float Vlerp(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
    private static Vector2 VPerp(Vector2 v)=>new(-v.Y,v.X);
    private static Vector2 VDir(Vector2 a,Vector2 b){Vector2 d=b-a;float l=d.Length();return l>.0001f?d/l:Vector2.Zero;}
    private static Vector2 VClamp(Vector2 v,float max){float l=v.Length();return l>max&&l>.0001f?v/l*max:v;}
    private static Vector2 VRotate(Vector2 v,float degrees){float a=degrees*MathF.PI/180f,c=MathF.Cos(a),sn=MathF.Sin(a);return new Vector2(v.X*c-v.Y*sn,v.X*sn+v.Y*c);}

    private void InitializeVultureState(RainWorldCreatureInstance c,Vector2 pos)
    {
        bool king=string.Equals(c.Template?.Type,"KingVulture",StringComparison.OrdinalIgnoreCase);
        var s=new RainWorldVultureRuntimeState{IsKing=king};c.Vulture=s;
        if(king)s.KingTusks=new RainWorldKingTusksRuntime();
        var rr=new Random(c.Seed);
        float R()=> (float)rr.NextDouble();
        if(king)
        {
            s.ColorBH=Vlerp(.93f,1.07f,R());float rs=R(),rl=R();s.ColorBS=Vlerp(.8f,1f,1f-rs*rs);s.ColorBL=Vlerp(.45f,1f,rl*rl);
            s.ColorAH=s.ColorBH+Vlerp(-.25f,.25f,R());s.ColorAS=Vlerp(.5f,.7f,R());s.ColorAL=Vlerp(.7f,.8f,R());
        }
        else
        {
            s.ColorAH=Vlerp(.9f,1.6f,R());s.ColorAS=Vlerp(.5f,.7f,R());s.ColorAL=Vlerp(.7f,.8f,R());
            s.ColorBH=s.ColorAH+Vlerp(-.25f,.25f,R());float rs=R(),rl=R();s.ColorBS=Vlerp(.8f,1f,1f-rs*rs);s.ColorBL=Vlerp(.45f,1f,rl*rl);
        }
        s.FeathersPerWing=king?rr.Next(15,25):rr.Next(13,20);
        float featherLossDenom=R()<.5f?40f:Vlerp(8f,15f,R());
        float featherStubDenom=R()<.5f?40f:Vlerp(8f,15f,R());
        float featherBrokenDenom=R()<.5f?20f:Vlerp(3f,6f,R());

        // Stable initial body layout matching the constructor distances; BodyChunkConnection then owns it.
        Vector2[] q={pos+new Vector2(0,0),pos+new Vector2(0,-26),pos+new Vector2(-20,-16),pos+new Vector2(20,-16),pos+new Vector2(0,46)};
        for(int i=0;i<Math.Min(q.Length,c.Chunks.Count);i++){c.Chunks[i].Pos=c.Chunks[i].LastPos=c.Chunks[i].LastLastPos=q[i];c.Chunks[i].Vel=Vector2.Zero;}
        s.LastCenter=c.Center;s.HoverPos=c.Center;s.UnstuckGoal=c.Center;s.LandingBrakePos=c.Chunks[1].Pos;s.LookPos=c.Destination;s.LookFocusDelay=0;
        for(int w=0;w<2;w++)
        {
            int wingChunks=king?10:8;
            s.Wings[w].Pos=new Vector2[wingChunks];s.Wings[w].LastPos=new Vector2[wingChunks];s.Wings[w].Vel=new Vector2[wingChunks];s.Wings[w].StretchedFac=new float[wingChunks];s.Wings[w].TerrainContact=new bool[wingChunks];
            Vector2 anchor=c.Chunks[2+w].Pos;float side=w==0?-1f:1f;float initialLen=king?180f:140f;
            for(int i=0;i<wingChunks;i++){float t=(i+1)/(float)wingChunks;Vector2 p=anchor+new Vector2(side*initialLen*t,20f*MathF.Sin(t*MathF.PI));s.Wings[w].Pos[i]=s.Wings[w].LastPos[i]=p;s.Wings[w].StretchedFac[i]=1f;}
            for(int p=0;p<s.FeathersPerWing;p++)
            {
                float num4=(p+.5f)/s.FeathersPerWing;
                float wingPos=InvLerp(.1f,1.1f,Vlerp(1f-MathF.Pow(.89f,p),MathF.Sqrt(num4),.5f));
                float cont0=VultureFeatherContour(num4,0f),cont1=VultureFeatherContour(num4,1f);
                float ext=cont1*Vlerp(65f,75f,R())*(king?1.3f:1f);
                var f=new RainWorldVultureFeatherRuntime{WingPosition=wingPos,ContractedLength=cont0*Vlerp(50f,75f,R()),ExtendedLength=ext,Width=Vlerp(3f,6f,VultureFeatherWidth(num4)),ExtendedFac=0f};
                bool damagedFlag=R()<.025f;
                if(R()<1f/featherLossDenom || (damagedFlag&&R()<.5f))
                {
                    float rv=R();f.Lose=1f-rv*rv*R();
                    if(R()<.4f){float bc=R();f.BrokenColor=1f-bc*bc;}
                }
                if(R()<1f/featherStubDenom)
                {
                    f.ExtendedLength/=5f;f.ContractedLength=f.ExtendedLength;f.BrokenColor=1f;f.Width/=1.7f;
                }
                if(R()<.025f || (damagedFlag&&R()<.5f))f.ContractedLength=f.ExtendedLength*.7f;
                if(R()<1f/featherBrokenDenom || (damagedFlag&&R()<.5f))f.BrokenColor=R()<.5f?1f:R();
                f.Pos=f.LastPos=anchor;s.Feathers[w].Add(f);
            }
        }
        for(int i=0;i<4;i++){Vector2 p=Vector2.Lerp(c.Chunks[0].Pos,c.Chunks[4].Pos,(i+1)/4f);s.Neck[i]=s.NeckLast[i]=p;s.NeckStretchedFac[i]=1f;}
        for(int side=0;side<2;side++)
        {
            // VultureGraphics constructor: exact appendage length/radius/conRad progression.
            int len=king?14-rr.Next(0,rr.Next(2,12)):rr.Next(2,12);Vector2 baseP=Vector2.Lerp(c.Chunks[0].Pos,c.Chunks[2+side].Pos,.45f);
            float num5=3f;bool flag1=false,flag2=false;
            for(int i=0;i<len;i++)
            {
                float num6=MathF.Sqrt(Math.Max(0f,1f-MathF.Pow((i+.5f)/len,3f)));
                if(i==len-1)num5=2f;
                float rad=num5*num6,con=i==0?15f:Vlerp(3f,5f,R());
                Vector2 pp=baseP+new Vector2((side==0?-1:1)*(i+1)*4f,-(i+1)*3f);
                s.Appendages[side].Add(pp);s.AppendagesLast[side].Add(pp);s.AppendageVel[side].Add(Vector2.Zero);
                s.AppendageRad[side].Add(rad);s.AppendageConRad[side].Add(con);s.AppendageStretchedRad[side].Add(rad);
                if(!flag1&&R()<.5f){flag1=true;num5=flag2?4f:6f;flag2=!flag2;}else flag1=false;
                num5=Math.Clamp(num5+Vlerp(-1f,1f,Vlerp(R(),.5f,.5f))*2f,3f,7f);
            }
        }
        for(int i=0;i<2;i++){s.Tusks[i]=s.TuskLast[i]=c.Chunks[4].Pos;s.TuskVel[i]=Vector2.Zero;s.TuskRotations[i]=0f;}
        for(int i=0;i<4;i++){s.Shells[i,0]=s.Shells[i,2]=c.Chunks[0].Pos;s.Shells[i,1]=Vector2.Zero;}
        if(king&&s.KingTusks!=null)
        {
            s.KingTusks.PreyPos=s.KingTusks.LastPreyPos=c.Center;s.KingTusks.PatternDisplace=R();
            for(int side=0;side<2;side++)for(int i=0;i<15;i++){Vector2 np=c.MainChunk.Pos+new Vector2(R()-.5f,R()-.5f);s.NeckTubes[side,i,0]=s.NeckTubes[side,i,1]=np;s.NeckTubes[side,i,2]=Vector2.Zero;}
            for(int i=0;i<s.KingTusks.TargetTrail.Length;i++)s.KingTusks.TargetTrail[i]=c.Center;
            for(int side=0;side<2;side++)ResetKingTusk(s.KingTusks.Tusks[side],c.Chunks[4].Pos,rr);
        }
        c.Behavior="VultureAI.Idle";
    }

    private static float VultureSCurve(float x,float k)
    {
        x=x*2f-1f;
        if(x<0f){x=MathF.Abs(1f+x);return k*x/(k-x+1f)*.5f;}
        k=-1f-k;return .5f+k*x/(k-x+1f)*.5f;
    }

    private static float VultureFeatherWidth(float x)=>MathF.Pow(MathF.Sin(InvLerp(-.45f,1f,x)*MathF.PI),2.6f);
    private static float VultureFeatherContour(float x,float k)
    {
        float px=MathF.Pow(x,1.5f);
        float num=Vlerp(.2f,1f,VultureSCurve(px,.1f));
        if(px>.5f)num*=MathF.Sqrt(Math.Max(0f,1f-MathF.Pow(InvLerp(.5f,1f,px),4.5f)));
        float b=MathF.Pow(Math.Max(0f,MathF.Sin(MathF.Pow(x,.5f)*MathF.PI)),.7f);
        if(x<.3f)b*=Vlerp(.7f,1f,VultureSCurve(InvLerp(0f,.3f,x),.5f));
        return Vlerp(num*.5f,b,k);
    }

    private void UpdateVultureAI(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c.Vulture;if(s==null||c.Chunks.Count<5)return;
        s.TimeInRoom++;
        s.Disencouraged=Math.Max(0f,s.Disencouraged-1f/Vlerp(600f,4800f,s.Disencouraged));
        s.PreyInTuskChargeRange=false;
        float preyWeight=.05f+.95f*InvLerp(9600f,6000f,s.TimeInRoom);

        RainWorldCreatureInstance prey=null;CreatureRelationshipValue preyRel=new(CreatureRelationshipKind.Ignores,0f);float bestUtility=0f;
        foreach(var o in Creatures)
        {
            if(o==c)continue; // VultureAI.TrackerToDiscardDeadCreature() is false.
            var r=RainWorldCreatureCatalog.GetRelationship("Vulture",o.Template.Type);
            // VultureAI.UpdateDynamicRelationship(): different mask states make live vultures attack;
            // a maskless normal Vulture otherwise keeps the static relationship type at 10% intensity.
            if(o.Template.Family=="Vulture"&&o.Vulture!=null&&!o.Dead&&s.Mask!=o.Vulture.Mask)r=new CreatureRelationshipValue(CreatureRelationshipKind.Attacks,s.Mask ? .8f : .1f);
            else if(!s.Mask)r=new CreatureRelationshipValue(r.Kind,r.Intensity*.1f);
            if(r.Kind is not (CreatureRelationshipKind.Eats or CreatureRelationshipKind.Attacks)||r.Intensity<=0f)continue;
            float dist=Vector2.Distance(c.Center,o.Center),tileDist=Math.Max(.001f,dist/20f);
            bool visible=VultureVisualContact(c.Chunks[4].Pos,o.Center,doc);
            // PreyTracker.Utility(): sureToGet=60, sureToLose=800, intensity^0.75.
            float near=1f-InvLerp(60f,800f,tileDist);
            float inverseDistance=Vlerp(60f,800f,.25f)/tileDist;
            float estimate=Vlerp(near,inverseDistance,.5f);
            float chance=visible?1f:.55f;
            float utility=Math.Min(estimate,chance)*MathF.Pow(Math.Max(0f,r.Intensity),.75f)*preyWeight;
            if(utility>bestUtility){bestUtility=utility;prey=o;preyRel=r;}
        }

        float moved=Vector2.Distance(c.Center,s.LastCenter);s.LastCenter=c.Center;
        if(moved<.8f&&!s.HoverStill)s.StillTicks++;else s.StillTicks=Math.Max(0,s.StillTicks-2);
        // StuckTracker(true,true): keep 80 positions, compare from sample 40 onward, <4 tiles, >30 matches.
        if(c.HasDestination&&Vector2.Distance(c.Center,c.Destination)>60f)
        {
            Vector2 tile=new(MathF.Floor(c.Center.X/20f),MathF.Floor(c.Center.Y/20f));s.PastPositions.Insert(0,tile);if(s.PastPositions.Count>80)s.PastPositions.RemoveAt(s.PastPositions.Count-1);
            int close=0;for(int pi=40;pi<s.PastPositions.Count;pi++)if(Vector2.Distance(tile,s.PastPositions[pi])<4f)close++;
            s.StuckCounter=Math.Clamp(s.StuckCounter+(close>30?1:-2),0,200);
            if(s.StuckCounter>0)
            {
                Vector2 cand=ClampWorld(c.Center+SafeNormalize(new Vector2((float)(rng.NextDouble()*2-1),(float)(rng.NextDouble()*2-1)))*(float)(rng.NextDouble()*300f),doc);
                float Score(Vector2 p){float td=Vector2.Distance(c.Center,p)/20f;return MathF.Abs(10f-td)-(td<20f&&VultureVisualContact(c.Center,p,doc)?1000f:0f);}
                if(!IsSolid(cand,doc,false)&&Score(cand)<Score(s.UnstuckGoal))s.UnstuckGoal=cand;
            }
        }
        else s.StuckCounter=Math.Max(0,s.StuckCounter-2);
        float stuckUtility=InvLerp(100f,200f,s.StuckCounter);
        float discouragedUtility=MathF.Pow(Math.Clamp(s.Disencouraged,0f,1f),3f)*.95f;
        s.Behavior=RainWorldVultureBehavior.Idle;
        float highest=.01f;
        if(bestUtility>highest){highest=bestUtility;s.Behavior=RainWorldVultureBehavior.Hunt;}
        if(stuckUtility>highest){highest=stuckUtility;s.Behavior=RainWorldVultureBehavior.GetUnstuck;}
        if(discouragedUtility>highest){highest=discouragedUtility;s.Behavior=RainWorldVultureBehavior.Disencouraged;}

        s.FocusCreatureId=-1;c.RelationshipTargetId=-1;c.ActiveRelationship=new(CreatureRelationshipKind.Ignores,0f);
        if(s.Behavior==RainWorldVultureBehavior.Hunt&&prey!=null)
        {
            s.FocusCreatureId=prey.Id;c.RelationshipTargetId=prey.Id;c.ActiveRelationship=preyRel;
            if(preyRel.Kind==CreatureRelationshipKind.Attacks)s.TimeInRoom=0;
            c.Destination=prey.Template.Family=="Vulture"&&prey.Chunks.Count>4?prey.Chunks[4].Pos:prey.Center;c.HasDestination=true;c.ManualDestination=false;
            bool visible=VultureVisualContact(c.Chunks[4].Pos,prey.Center,doc);
            if(visible)
            {
                float d=Vector2.Distance(c.MainChunk.Pos,prey.Center);s.PreyInTuskChargeRange=d<230f;
                bool airborne=s.Wings[0].Mode==RainWorldVultureWingMode.Fly&&s.Wings[1].Mode==RainWorldVultureWingMode.Fly;
                if(s.SnapFrames==0&&s.TuskCharge>=.999f&&d<130f&&(airborne||rng.NextDouble()<.0166666675))
                {s.TuskCharge=0f;s.SnapFrames=49;s.SnapTargetId=prey.Id;s.SnapAtPos=prey.Center;}
            }
        }
        else if(s.Behavior==RainWorldVultureBehavior.GetUnstuck)
        {
            c.Destination=s.UnstuckGoal;c.HasDestination=true;c.ManualDestination=false;
        }
        else if(s.Behavior==RainWorldVultureBehavior.Disencouraged)
        {
            c.Destination=FindVultureOpenDestination(c,doc,true);c.HasDestination=true;c.ManualDestination=false;s.FocusCreatureId=-1;
        }
        else if(!c.ManualDestination)
        {
            if(!c.HasDestination||Vector2.Distance(c.Center,c.Destination)<50f||--s.IdleRetarget<=0)
            {c.Destination=FindVultureOpenDestination(c,doc,false);c.HasDestination=true;s.IdleRetarget=80+rng.Next(160);}
        }
        c.Behavior="VultureAI."+s.Behavior;
    }

    private Vector2 FindVultureOpenDestination(RainWorldCreatureInstance c,LevelDocument doc,bool flee)
    {
        Vector2 best=c.Center;float bestScore=float.NegativeInfinity;
        for(int i=0;i<40;i++)
        {
            int x=rng.Next(1,Math.Max(2,doc.Width-1)),y=rng.Next(1,Math.Max(2,doc.Height-1));
            if(TileSolid(x,y,doc))continue;int prox=TerrainProximity((x,y),doc,10);
            Vector2 p=TileCenter((x,y));float score=prox*25f-Vector2.Distance(c.Center,p)*.08f+(flee?p.Y*.1f:0f);
            if(score>bestScore){bestScore=score;best=p;}
        }
        return best;
    }

    private static bool VultureVisualContact(Vector2 a,Vector2 b,LevelDocument doc)
    {
        float d=Vector2.Distance(a,b);int steps=Math.Clamp((int)(d/8f),1,300);
        for(int i=1;i<steps;i++)if(IsSolid(Vector2.Lerp(a,b,i/(float)steps),doc,false))return false;
        return true;
    }

    private static void VultureAirBrake(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,int frames)
    {
        s.LandingBrake=frames;s.LandingBrakePos=c.Chunks[1].Pos;
    }

    private static void ActivateVultureThruster(RainWorldVultureRuntimeState s,int index,int frames)
    {
        if(index>=0&&index<s.ThrusterTicks.Length&&s.ThrusterTicks[index]<frames)s.ThrusterTicks[index]=frames;
    }

    private static void VultureTakeOff(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s)
    {
        s.TimeSinceLastTakeoff=0;
        SwitchVultureWingToFly(s.Wings[0]);SwitchVultureWingToFly(s.Wings[1]);
        VultureAirBrake(c,s,5);
        ActivateVultureThruster(s,0,30);ActivateVultureThruster(s,1,30);
    }

    private void UpdateVultureThrusters(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,LevelDocument doc)
    {
        // Vulture.VultureThruster.Update(): physics + NewVultureSmoke emission.
        float[] angles={15f,-15f,100f,-100f};
        int[] chunkA={2,3,2,3},chunkB={0,0,1,1};float[] chunkLerp={.5f,.5f,.2f,.2f};
        bool any=false;Vector2 baseDir=VDir(c.Chunks[1].Pos,c.Chunks[0].Pos);
        for(int i=0;i<4;i++)
        {
            int ticks=s.ThrusterTicks[i];if(ticks>0)s.ThrusterTicks[i]--;
            bool active=s.LandingBrake>0||s.ThrusterTicks[i]>0;
            Vector2 thrust=VRotate(baseDir,angles[i]);
            Vector2 exhaust=Vector2.Lerp(c.Chunks[chunkA[i]].Pos,c.Chunks[chunkB[i]].Pos,chunkLerp[i])+thrust*14f;
            var smoke=s.Smoke[i];smoke.Pos=exhaust;
            if(active)
            {
                any=true;float f=MathF.Pow(MathF.Min(1f,s.JetFuel*2f)*MathF.Min(1f,s.ThrusterTicks[i]/5f),.4f);
                if(s.LandingBrake>0&&f<.5f)f=.5f;
                for(int b=0;b<4;b++)c.Chunks[b].Vel-=thrust*((s.IsKing?1.2f:.8f)*f);
                s.JetFuel=Math.Max(0f,s.JetFuel-1f/(s.IsKing?60f:40f));
                if(!IsWater(exhaust,doc))
                {
                    Vector2 emitVel=Vector2.Lerp(c.Chunks[chunkA[i]].Vel,c.Chunks[chunkB[i]].Vel,chunkLerp[i])+thrust*(s.IsKing?55f:45f);
                    EmitVultureSmoke(smoke,exhaust,emitVel,f);
                }
            }
            smoke.Counter++;
        }
        if(!any)s.JetFuel=Math.Min(1f,s.JetFuel+.008333334f);
    }

    private void ApplyVultureLocomotion(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c.Vulture;if(s==null||c.Chunks.Count<5)return;
        if(s.WingFlap<.5f)s.WingFlap+=.0333333351f;else s.WingFlap+=.02f;if(s.WingFlap>1f)s.WingFlap-=1f;
        Vector2 target=c.HasDestination?c.Destination:c.Center;if(c.PathIndex<c.Path.Count)target=c.Path[c.PathIndex];
        if(c.PathIndex<c.Path.Count&&Vector2.Distance(c.Center,target)<14f&&c.PathIndex<c.Path.Count-1){c.PathIndex++;target=c.Path[c.PathIndex];}

        bool air=s.Wings[0].Mode==RainWorldVultureWingMode.Fly&&s.Wings[1].Mode==RainWorldVultureWingMode.Fly;
        bool anyFly=s.Wings[0].Mode==RainWorldVultureWingMode.Fly||s.Wings[1].Mode==RainWorldVultureWingMode.Fly;
        bool bothClimb=!anyFly;
        int targetProx=TerrainProximity(WorldToTile(target,doc),doc,10);
        // Vulture.Act uses ManhattanDistance(current tile, AI.pathFinder.GetDestination) < 2.
        // It does NOT hover just because the next MovementConnection tile is nearby.
        var curTile=WorldToTile(c.Center,doc);var dstTile=WorldToTile(c.Destination,doc);
        s.HoverStill=!c.HasDestination||(Math.Abs(curTile.x-dstTile.x)+Math.Abs(curTile.y-dstTile.y)<2);

        // Vulture.Act mode switching. This is the missing part that left 0.3.111 sitting in Climb.
        s.TimeSinceLastTakeoff++;
        if(s.DontSwitchModesCounter>0)s.DontSwitchModesCounter--;
        if(s.LandingBrake>0)
        {
            s.LandingBrake--;
            for(int i=0;i<c.Chunks.Count;i++)c.Chunks[i].Vel*=.7f;
            c.Chunks[1].Vel+=VClamp(s.LandingBrakePos-c.Chunks[1].Pos,40f)/20f;
        }
        bool noGrip=!s.Wings[0].HasAnyGrip&&!s.Wings[1].HasAnyGrip;
        if(c.MainChunk.Vel.Y < -10f && bothClimb && noGrip && s.LandingBrake<1)
        { SwitchVultureWingToFly(s.Wings[0]);SwitchVultureWingToFly(s.Wings[1]);air=true;anyFly=true;bothClimb=false; }
        if(s.DontSwitchModesCounter<=0&&!s.HoverStill)
        {
            // Normal Vulture: near a safe landing path, flying wings return to Climb.
            if(targetProx<=8&&air)
            {
                s.Wings[0].Mode=RainWorldVultureWingMode.Climb;s.Wings[1].Mode=RainWorldVultureWingMode.Climb;
                s.Wings[0].FramesWithoutReaching=s.Wings[1].FramesWithoutReaching=0;
                VultureAirBrake(c,s,30);s.DontSwitchModesCounter=200;air=false;anyFly=false;bothClimb=true;
            }
            else if(bothClimb&&c.MainChunk.Vel.Y>4f&&s.MoveDirection.Y>0f&&targetProx>5&&VultureVisualContact(c.MainChunk.Pos,ClampWorld(c.MainChunk.Pos+s.MoveDirection*400f,doc),doc))
            {
                VultureTakeOff(c,s);
                s.DontSwitchModesCounter=200;air=true;anyFly=true;bothClimb=false;
            }
        }

        UpdateVultureThrusters(c,s,doc);

        // Exact wingFlapAmplitude branch from Vulture.Act for a normal Vulture.
        if(anyFly)s.WingFlapAmplitude=Math.Clamp(s.WingFlapAmplitude+.0333333351f,0f,1f);
        else if(bothClimb)s.WingFlapAmplitude=0f;
        else s.WingFlapAmplitude=Math.Clamp(s.WingFlapAmplitude+.0125f,0f,.5f);

        float support=0f;for(int wi=0;wi<2;wi++)support+=VultureWingSupport(s.Wings[wi])*.5f;
        float t=MathF.Max(MathF.Sqrt(Math.Max(0f,support)),.1f);
        c.Chunks[4].Vel*=.9f;
        for(int i=0;i<4;i++)
        {
            if(air){c.Chunks[i].Vel*=.98f;t=1f;}
            else{c.Chunks[i].Vel*=Vlerp(.98f,.9f,t);if(t>.1f)c.Chunks[i].Vel.Y+=Vlerp(1.2f,.5f,t);}
        }
        c.Chunks[1].Vel.Y+=1.9f*t*InvLerp(1f,7f,c.MainChunk.Vel.Length());
        c.Chunks[0].Vel.Y-=1.9f*t*InvLerp(1f,7f,c.MainChunk.Vel.Length());

        if(s.HoverStill)
        {
            if(!s.LastHoverStill||Vector2.Distance(c.MainChunk.Pos,s.HoverPos)>60f)s.HoverPos=c.MainChunk.Pos;
            c.Chunks[1].Vel.Y+=.1f*t;
            for(int i=0;i<4;i++){c.Chunks[i].Vel*=Vlerp(1f,.9f,t);c.Chunks[i].Vel+=.6f*t*VClamp(s.HoverPos-c.MainChunk.Pos,10f)/10f;}
        }
        else if(c.HasDestination)
        {
            Vector2 direct=VDir(c.MainChunk.Pos,target);
            Vector2 tileDir=new(MathF.Sign(direct.X),MathF.Sign(direct.Y));
            Vector2 dir=Vector2.Lerp(direct,tileDir,.5f);
            if(air)
            {
                dir.Y*=.5f;if(dir.Y<0f)dir.Y=0f;
                if(target.Y>c.MainChunk.Pos.Y+12f)c.Chunks[1].Vel.Y+=3.5f;
                else if(target.Y<c.MainChunk.Pos.Y-12f)s.WingFlap-=1f/70f;
            }
            float locomotion=(air ? .6f : (s.IsKing?1.9f:1.2f))*t;
            for(int i=0;i<4;i++)c.Chunks[i].Vel+=dir*locomotion;
            s.MoveDirection=SafeNormalize(s.MoveDirection+dir*.1f);
        }

        if(s.StillTicks>60){s.Stuck++;if(s.Stuck>60){s.StuckShake=s.StuckShakeDuration;s.StuckShakeDuration+=30;}}
        else{s.Stuck=0;if(s.StuckShakeDuration>30)s.StuckShakeDuration--;}
        if(s.StuckShake>0){s.StuckShake--;for(int i=0;i<4;i++)c.Chunks[i].Vel+=new Vector2((float)(rng.NextDouble()*4-2),(float)(rng.NextDouble()*5));}

        air=s.Wings[0].Mode==RainWorldVultureWingMode.Fly&&s.Wings[1].Mode==RainWorldVultureWingMode.Fly;
        if(s.SnapFrames==0)s.TuskCharge=s.PreyInTuskChargeRange||air?Math.Clamp(s.TuskCharge+.025f,0f,1f):Math.Clamp(s.TuskCharge-.0111111114f,0f,1f);
        else
        {
            var snapTarget=Creatures.FirstOrDefault(x=>x.Id==s.SnapTargetId);Vector2 snapPos=snapTarget?.Center??s.SnapAtPos;s.SnapAtPos=snapPos;
            if(s.SnapFrames<=21)c.MainChunk.Vel+=VDir(c.MainChunk.Pos,snapPos);else c.Chunks[1].Vel-=VDir(c.Chunks[1].Pos,snapPos)*.5f;
            if(s.SnapFrames<=21&&snapTarget!=null&&Vector2.Distance(c.Chunks[4].Pos,snapTarget.Center)<c.Chunks[4].Rad+12f)
            {if(c.ActiveRelationship.Kind==CreatureRelationshipKind.Eats)snapTarget.Dead=true;s.SnapFrames=0;s.SnapTargetId=-1;}
            else if(--s.SnapFrames<=0)s.SnapTargetId=-1;
        }
        s.LastHoverStill=s.HoverStill;
    }

    private static float VultureWingSupport(RainWorldVultureWingRuntime wing)
    {
        if(wing.Mode==RainWorldVultureWingMode.Fly)return .5f;
        float s=(wing.HasAnyGrip ? .5f : 0f)+wing.SegmentsGrippingTerrain/(float)Math.Max(1,wing.Pos.Length);
        return Math.Clamp(s,0f,1f);
    }

    private void UpdateVultureTentaclesAndGraphicsState(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c.Vulture;if(s==null||c.Chunks.Count<5)return;
        for(int w=0;w<2;w++)UpdateVultureWing(c,s,w,doc);
        UpdateVultureNeck(c,s,doc);UpdateVultureFeathers(c,s,doc);UpdateVultureAppendages(c,s);UpdateVultureTusksAndShells(c,s);if(s.IsKing){UpdateKingTusks(c,s,doc);UpdateKingNeckTubes(c,s,doc);}
        Vector2 neckTip=s.Neck[3];Vector2 head=c.Chunks[4].Pos;
        Vector2 bodyDir=VDir(c.Chunks[0].Pos,c.Chunks[1].Pos),headDir=VDir(neckTip,head);
        float a=MathF.Atan2(headDir.Y,headDir.X)-MathF.Atan2(bodyDir.Y,bodyDir.X);while(a>MathF.PI)a-=MathF.PI*2;while(a<-MathF.PI)a+=MathF.PI*2;
        int wanted=Math.Clamp(8-(int)(MathF.Abs(a/MathF.PI)*9f),0,8);
        if(wanted!=s.HeadGraphic){if(++s.ChangeHeadGraphicCounter>4){s.ChangeHeadGraphicCounter=0;s.HeadGraphic+=wanted<s.HeadGraphic?-1:1;}}else s.ChangeHeadGraphicCounter=0;
    }

    private void UpdateVultureWing(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,int w,LevelDocument doc)
    {
        var wing=s.Wings[w];
        var other=s.Wings[1-w];
        float side=w==0?-1f:1f;
        bool flag=w==0;
        Vector2 anchor=c.Chunks[2+w].Pos;
        Vector2 opposite=c.Chunks[flag?3:2].Pos;

        // VultureTentacle.Update() calls Tentacle.Update() FIRST. That base step owns the
        // segment-length constraint, velocity cap, integration and collision. Forces below
        // therefore affect the next tick instead of stretching the chain immediately.
        float ideal=Vlerp(s.IsKing?180f:140f,s.IsKing?270f:220f,wing.FlyingMode);
        BaseStepVultureWing(wing,c.Chunks[2+w],ideal,doc);
        wing.AttachedAtTip=false;

        if(wing.Mode==RainWorldVultureWingMode.Climb)
        {
            wing.FlyingMode=Math.Clamp(wing.FlyingMode-.025f,0f,1f);
            ideal=Vlerp(s.IsKing?180f:140f,s.IsKing?270f:220f,wing.FlyingMode);
            Vector2 downSide=SafeNormalize(new Vector2(side,-.8f));
            Vector2 move=s.MoveDirection.LengthSquared()>.001f?SafeNormalize(s.MoveDirection):VDir(c.MainChunk.Pos,c.HasDestination?c.Destination:c.MainChunk.Pos+new Vector2(side,0));
            Vector2 blended=SafeNormalize(Vector2.Lerp(move,downSide,.3f));
            wing.DesiredGrabPos=c.MainChunk.Pos+(s.HoverStill?downSide:blended)*(ideal*.7f);

            if(wing.GrabDelay>0)wing.GrabDelay--;
            if(!wing.HasGrabDest&&wing.GrabDelay<=0)wing.HasGrabDest=TryFindVultureGrab(wing.DesiredGrabPos,anchor,doc,ideal,out wing.GrabDest);

            if(wing.HasGrabDest && Vector2.Distance(wing.Pos[^1],wing.GrabDest)<40f && VultureVisualContact(anchor,wing.GrabDest,doc))
            {
                wing.Pos[^1]=wing.GrabDest;wing.Vel[^1]=Vector2.Zero;wing.AttachedAtTip=true;wing.FramesWithoutReaching=0;
            }

            wing.SegmentsGrippingTerrain=0;
            wing.HasAnyGrip=wing.AttachedAtTip;
            for(int i=0;i<wing.Pos.Length;i++)
            {
                float support=Math.Clamp((wing.AttachedAtTip ? .5f : 0f)+wing.SegmentsGrippingTerrain/(float)wing.Pos.Length,0f,1f);
                wing.Vel[i]*=Vlerp(.95f,.85f,support);
                bool gripping=wing.AttachedAtTip && GripVultureTerrain(ref wing.Pos[i],ref wing.Vel[i],doc,wing.TerrainContact[i]);
                if(gripping)wing.SegmentsGrippingTerrain++;
                wing.HasAnyGrip=wing.AttachedAtTip||wing.SegmentsGrippingTerrain>0;
                if(!gripping)
                {
                    wing.Vel[i].Y+=.1f;wing.Vel[i]+=c.Chunks[2+w].Vel*.1f;
                    if(!wing.HasAnyGrip)
                    {
                        Vector2 seek=wing.HasGrabDest?wing.GrabDest:wing.DesiredGrabPos+VDir(c.MainChunk.Pos,wing.DesiredGrabPos)*70f;
                        wing.Vel[i]+=VDir(wing.Pos[i],seek)*(wing.HasGrabDest ? .3f : .6f);
                    }
                }
                wing.Vel[i]+=VDir(opposite,wing.Pos[i])*.5f/(i+1f);
            }

            if(wing.AttachedAtTip)
            {
                float d=Vector2.Distance(wing.Pos[^1],anchor);
                if(d>ideal)
                {
                    Vector2 pull=VDir(wing.Pos[^1],anchor)*(ideal*.9f-d)*.2f;
                    c.Chunks[2+w].Pos+=pull;c.Chunks[2+w].Vel+=pull;
                }
            }
            else
            {
                wing.FramesWithoutReaching++;
                if(wing.HasGrabDest && (!VultureVisualContact(anchor,wing.GrabDest,doc)||Vector2.Distance(anchor,wing.GrabDest)>ideal*1.05f))wing.HasGrabDest=false;
                if(!wing.HasGrabDest)wing.HasGrabDest=TryFindVultureGrab(wing.DesiredGrabPos,anchor,doc,ideal,out wing.GrabDest);
                if(wing.FramesWithoutReaching>60&&!wing.HasGrabDest)SwitchVultureWingToFly(wing);
            }

            if(other.Mode==RainWorldVultureWingMode.Fly)
            {
                wing.OtherTentacleIsFlying++;int prox=TerrainProximity(WorldToTile(anchor,doc),doc,8);
                if(!wing.HasAnyGrip&&((wing.OtherTentacleIsFlying>30&&prox>=3)||wing.OtherTentacleIsFlying>100)){SwitchVultureWingToFly(wing);wing.OtherTentacleIsFlying=0;}
            }
            else wing.OtherTentacleIsFlying=0;
            return;
        }

        wing.FlyingMode=Math.Clamp(wing.FlyingMode+.05f,0f,1f);
        ideal=Vlerp(s.IsKing?180f:140f,s.IsKing?270f:220f,wing.FlyingMode);
        bool hit=false;
        for(int i=0;i<wing.Pos.Length;i++)
        {
            float tp=(i+1f)/wing.Pos.Length;
            wing.Vel[i]*=.95f;wing.Vel[i].X+=side*.6f;
            Vector2 v1=Vector2.Lerp(anchor-VDir(anchor,opposite)*(ideal*tp),anchor+new Vector2(side*ideal*tp,0),.5f);
            Vector2 v2=VPerp(SafeNormalize(anchor-v1))*(flag?-1f:1f);
            Vector2 desired=v1+v2*(MathF.Sin(MathF.PI*2f*(s.WingFlap-tp*.5f))*Vlerp(200f,600f,s.WingFlapAmplitude));
            wing.Vel[i]+=VClamp(desired-wing.Pos[i],30f)/30f*(5f*Vlerp(.2f,1f,s.WingFlapAmplitude));
            if(IsSolid(wing.Pos[i],doc,false))hit=true;
        }
        float num=.5f;c.Chunks[1].Vel.Y+=MathF.Pow(num+num*MathF.Sin(MathF.PI*2f*s.WingFlap),2f)*5.6f*Vlerp(.5f,1f,s.WingFlapAmplitude);
        c.Chunks[1].Vel.X+=(num+num*MathF.Sin(MathF.PI*2f*s.WingFlap))*-2.6f*side*Vlerp(.5f,1f,s.WingFlapAmplitude);
        wing.FramesHittingTerrain=Math.Clamp(wing.FramesHittingTerrain+(hit?1:-1),0,30);
        if(wing.FramesHittingTerrain>=30){wing.FramesHittingTerrain=0;wing.Mode=RainWorldVultureWingMode.Climb;wing.FramesWithoutReaching=0;}
        else if(other.Mode==RainWorldVultureWingMode.Climb)
        {
            Vector2 downSide=SafeNormalize(new Vector2(side,-.8f));wing.DesiredGrabPos=c.MainChunk.Pos+downSide*(ideal*.7f);
            if(TryFindVultureGrab(wing.DesiredGrabPos,anchor,doc,ideal,out wing.GrabDest)){wing.HasGrabDest=true;wing.Mode=RainWorldVultureWingMode.Climb;wing.FramesWithoutReaching=0;}
        }
    }

    private static void SwitchVultureWingToFly(RainWorldVultureWingRuntime wing)
    {
        wing.Mode=RainWorldVultureWingMode.Fly;
        wing.HasGrabDest=false;
        wing.AttachedAtTip=false;
        wing.HasAnyGrip=false;
        wing.FramesWithoutReaching=0;
    }

    private static bool GripVultureTerrain(ref Vector2 pos,ref Vector2 vel,LevelDocument doc,bool hadTerrainContact)
    {
        if(!hadTerrainContact)return false;
        // VultureTentacle.GripTerrain only reports a grip on solid neighbours when the TentacleChunk
        // also has a non-zero terrain contactPoint.  The old adapter treated mere adjacency as contact,
        // which made wings glue themselves to floors/ceilings several pixels away.
        var tile=WorldToTile(pos,doc);
        Vector2 tc=TileCenter(tile);
        ReadOnlySpan<(int dx,int dy)> dirs=stackalloc (int,int)[]{(-1,0),(1,0),(0,-1),(0,1)};
        for(int i=0;i<dirs.Length;i++)
        {
            var d=dirs[i];if(!TileSolid(tile.x+d.dx,tile.y+d.dy,doc))continue;
            float faceDist=d.dx<0?pos.X-(tc.X-10f):d.dx>0?(tc.X+10f)-pos.X:d.dy<0?pos.Y-(tc.Y-10f):(tc.Y+10f)-pos.Y;
            if(faceDist>2.25f)continue;
            vel*=.25f;vel+=new Vector2(d.dx,d.dy)*.8f;return true;
        }
        return false;
    }

    private static bool TryFindVultureGrab(Vector2 desired,Vector2 basePos,LevelDocument doc,float ideal,out Vector2 grab)
    {
        grab=Vector2.Zero;if(doc==null)return false;
        var goal=WorldToTile(desired,doc);var baseTile=WorldToTile(basePos,doc);
        (int x,int y)? candidate=null;
        if(TileSolid(goal.x,goal.y,doc))candidate=goal;
        else
        {
            // VultureTentacle.ClosestSolid checks only the eight cardinal/diagonal rays for each radius.
            ReadOnlySpan<(int x,int y)> dirs=stackalloc (int,int)[]{(-1,0),(-1,1),(0,1),(1,1),(1,0),(1,-1),(0,-1),(-1,-1)};
            for(int r=1;r<=8&&!candidate.HasValue;r++)
            for(int i=0;i<dirs.Length;i++)
            {
                int x=goal.x+dirs[i].x*r,y=goal.y+dirs[i].y*r;
                if(x<0||y<0||x>=doc.Width||y>=doc.Height||!TileSolid(x,y,doc))continue;
                float dx=x-baseTile.x,dy=y-baseTile.y;if(MathF.Sqrt(dx*dx+dy*dy)>=8f)continue;
                candidate=(x,y);break;
            }
        }
        if(!candidate.HasValue)return false;
        // SharedPhysics.RayTraceTilesForTerrainReturnFirstSolid(BasePos,candidate).
        var first=FirstSolidTileOnRay(baseTile,candidate.Value,doc);if(!first.HasValue)return false;
        Vector2 tc=TileCenter(first.Value);
        // Custom.RestrictInRect(FloatBase, tile center +/- 11) clamps the floating base into the grip tile.
        grab=new Vector2(Math.Clamp(basePos.X,tc.X-11f,tc.X+11f),Math.Clamp(basePos.Y,tc.Y-11f,tc.Y+11f));
        return true;
    }

    private static (int x,int y)? FirstSolidTileOnRay((int x,int y) a,(int x,int y) b,LevelDocument doc)
    {
        int x=a.x,y=a.y,dx=Math.Abs(b.x-a.x),sx=a.x<b.x?1:-1,dy=-Math.Abs(b.y-a.y),sy=a.y<b.y?1:-1,err=dx+dy;
        while(true){if(TileSolid(x,y,doc))return (x,y);if(x==b.x&&y==b.y)break;int e2=err*2;if(e2>=dy){err+=dy;x+=sx;}if(e2<=dx){err+=dx;y+=sy;}}
        return null;
    }

    private static void BaseStepVultureWing(RainWorldVultureWingRuntime wing,RainWorldBodyChunk connected,float ideal,LevelDocument doc)
    {
        float seg=ideal/wing.Pos.Length;
        for(int i=0;i<wing.Pos.Length;i++)wing.LastPos[i]=wing.Pos[i];
        for(int i=0;i<wing.Pos.Length;i++)
        {
            Vector2 prev=i==0?connected.Pos:wing.Pos[i-1];
            Vector2 dir=VDir(wing.Pos[i],prev);float dist=Vector2.Distance(wing.Pos[i],prev);
            if(dist>seg&&dist>.0001f)
            {
                if(i==0)
                {
                    Vector2 corr=dir*(seg-dist);wing.Pos[i]-=corr;wing.Vel[i]-=corr;
                }
                else
                {
                    Vector2 corr=dir*((seg-dist)*.5f);wing.Pos[i]-=corr;wing.Vel[i]-=corr;wing.Pos[i-1]+=corr;wing.Vel[i-1]+=corr;
                }
            }
            wing.StretchedFac[i]=seg/Math.Max(1f,dist);
            wing.Vel[i]=VClamp(wing.Vel[i],10f);
            wing.TerrainContact[i]=false;
            wing.Pos[i]+=wing.Vel[i];
            if(IsSolid(wing.Pos[i],doc,false)){wing.TerrainContact[i]=true;wing.Pos[i]=wing.LastPos[i];wing.Vel[i]=Vector2.Zero;}
        }
    }

    private void UpdateVultureNeck(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,LevelDocument doc)
    {
        Vector2 root=c.Chunks[0].Pos;bool air=s.Wings[0].Mode==RainWorldVultureWingMode.Fly&&s.Wings[1].Mode==RainWorldVultureWingMode.Fly;
        // VultureAI constructs CreatureLooker(..., chanceToLookAtNothing=1/60, framesBetweenFocusChange=70).
        // Keep a stable focus instead of steering the head at a path point that can change every path rebuild.
        // CreatureLooker(... chanceToLookAtNothing=1/60, framesBetweenFocusChange=70):
        // the represented creature can move continuously, but the *choice* of focus is not jittered every frame.
        if(s.LookFocusDelay>0)s.LookFocusDelay--;
        var aiFocus=Creatures.FirstOrDefault(x=>x.Id==s.FocusCreatureId&&!x.Dead);
        var lookCreature=Creatures.FirstOrDefault(x=>x.Id==s.LookCreatureId&&!x.Dead);
        // CreatureLooker.Update(): once the delay is zero, re-evaluation itself happens with probability 1/70 each tick.
        // It can deliberately choose nothing with chance 1/60. A newly acquired visible AI focus is favored like CreatureSpotted().
        if(aiFocus!=null&&aiFocus.Id!=s.LookCreatureId&&VultureVisualContact(c.Center,aiFocus.Center,doc))
        {
            s.LookCreatureId=aiFocus.Id;s.LookFocusDelay=70;lookCreature=aiFocus;
        }
        else if(s.LookFocusDelay<1&&rng.NextDouble()<1.0/70.0)
        {
            s.LookFocusDelay=70;
            if(rng.NextDouble()<0.0166666675){s.LookCreatureId=-1;lookCreature=null;}
            else
            {
                RainWorldCreatureInstance best=null;float bestScore=0f;
                foreach(var o in Creatures)
                {
                    if(o==c||o.Dead)continue;var rel=RainWorldCreatureCatalog.GetRelationship(c.Template.Type,o.Template.Type);float dist=Math.Max(20f,Vector2.Distance(c.Center,o.Center));float score=(1f+Lerp(o.Template.BodySize,1f,.5f)*rel.Intensity*Lerp(o.Template.DangerousToPlayer,1f,.7f))/MathF.Pow(dist/20f,.6f);if(o==aiFocus)score*=5f;if(VultureVisualContact(c.Center,o.Center,doc))score*=1f+o.MainChunk.Vel.Length();if(score>bestScore){bestScore=score;best=o;}
                }
                s.LookCreatureId=best?.Id??-1;lookCreature=best;
            }
        }
        s.LookPos=lookCreature!=null?lookCreature.Center:(c.HasDestination?c.Destination:c.Center);
        Vector2 look=s.LookPos;float seg=s.IsKing?30f:25f;

        // Tentacle.Update base step for the 100px / 4 chunk neck. No multi-pass hard clamp:
        // each TentacleChunk solves once, caps velocity at 10 and then integrates.
        for(int i=0;i<4;i++)s.NeckLast[i]=s.Neck[i];
        for(int i=0;i<4;i++)
        {
            Vector2 prev=i==0?root:s.Neck[i-1];Vector2 dir=VDir(s.Neck[i],prev);float dist=Vector2.Distance(s.Neck[i],prev);
            if(dist>seg&&dist>.0001f)
            {
                if(i==0){Vector2 corr=dir*(seg-dist);s.Neck[i]-=corr;s.NeckVel[i]-=corr;}
                else{Vector2 corr=dir*((seg-dist)*.5f);s.Neck[i]-=corr;s.NeckVel[i]-=corr;s.Neck[i-1]+=corr;s.NeckVel[i-1]+=corr;}
            }
            s.NeckStretchedFac[i]=seg/Math.Max(1f,dist);s.NeckVel[i]=VClamp(s.NeckVel[i],10f);s.Neck[i]+=s.NeckVel[i];
            if(IsSolid(s.Neck[i],doc,false)){s.Neck[i]=s.NeckLast[i];s.NeckVel[i]=Vector2.Zero;}
        }

        // Vulture.UpdateNeck forces happen AFTER Tentacle.Update and are not integrated again here.
        for(int i=0;i<4;i++)
        {
            s.NeckVel[i]*=.95f;s.NeckVel[i].Y-=.1f;
            s.NeckVel[i]+=VDir(c.Chunks[1].Pos,c.Chunks[0].Pos)*(i==0?1.2f:.8f);
            s.NeckVel[i]-=c.Chunks[0].Vel;s.NeckVel[i]*=air ? .2f : .75f;s.NeckVel[i]+=c.Chunks[0].Vel;
        }

        const float num1=.5f;Vector2 tip=s.Neck[^1];Vector2 toTip=VDir(c.Chunks[4].Pos,tip);float hd=Vector2.Distance(c.Chunks[4].Pos,tip);
        float neckTipDist=s.IsKing?7f:6f;Vector2 bodyCorrection=toTip*((neckTipDist-hd)*(1f-num1)),tipCorrection=toTip*((neckTipDist-hd)*num1);
        c.Chunks[4].Pos-=bodyCorrection;c.Chunks[4].Vel-=bodyCorrection;s.Neck[^1]+=tipCorrection;s.NeckVel[^1]+=tipCorrection;
        c.Chunks[4].Vel+=VDir(s.Neck[^2],c.Chunks[4].Pos)*(air?2f:6f)*(1f-num1);
        c.Chunks[4].Vel+=VDir(s.Neck[^1],c.Chunks[4].Pos)*(air?2f:6f)*(1f-num1);
        Vector2 pull=VDir(s.Neck[^2],c.Chunks[4].Pos)*((air?1f:3f)*num1);s.NeckVel[^1]-=pull;s.NeckVel[^2]-=pull;
        Vector2 lookDir=VDir(c.Chunks[4].Pos,look);
        if(s.SnapFrames>0)
        {
            var snapTarget=Creatures.FirstOrDefault(x=>x.Id==s.SnapTargetId);Vector2 p=snapTarget?.Center??s.SnapAtPos;s.SnapAtPos=p;
            if(s.SnapFrames>21){c.Chunks[4].Vel+=(c.MainChunk.Pos+VDir(c.MainChunk.Pos,p)*50f-c.Chunks[4].Pos)/6f;s.NeckVel[^1]-=VDir(c.Chunks[4].Pos,p)*10f*num1;}
            else{c.Chunks[4].Vel+=VDir(c.Chunks[4].Pos,p)*15f;s.NeckVel[^1]-=VDir(c.Chunks[4].Pos,p)*num1;}
        }
        else
        {
            s.NeckVel[^1]+=lookDir*num1;s.NeckVel[^2]-=lookDir*(.5f*num1);c.Chunks[4].Vel+=lookDir*(4f*(1f-num1));
            if(Vector2.Distance(c.Chunks[4].Pos,look)<80f)for(int i=0;i<4;i++)s.NeckVel[i]-=lookDir*(InvLerp(80f,20f,Vector2.Distance(c.Chunks[4].Pos,look))*8f*num1);
        }
    }

    private void UpdateVultureFeathers(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,LevelDocument doc)
    {
        for(int w=0;w<2;w++)
        {
            var wing=s.Wings[w];
            for(int fi=0;fi<s.Feathers[w].Count;fi++)
            {
                var f=s.Feathers[w][fi];float wp=f.WingPosition*wing.Pos.Length;int prev=Math.Clamp((int)MathF.Floor(wp),0,wing.Pos.Length-1),next=Math.Clamp(prev+1,0,wing.Pos.Length-1);float q=wp-MathF.Floor(wp);
                int pp=Math.Max(0,prev-1);Vector2 pprev=wing.Pos[pp],p=wing.Pos[prev],n=wing.Pos[next];Vector2 connected=Vector2.Lerp(p,n,q);
                Vector2 hostVel=wing.Vel[prev];
                f.LastPos=f.Pos;f.Pos+=f.Vel;f.Vel*=.7f;
                Vector2 norm=SafeNormalize(Vector2.Lerp(p-pprev,n-p,pp==prev?1f:q));Vector2 side=VPerp(norm)*(w==1?-1f:1f);
                float ideal=Vlerp(s.IsKing?180f:140f,s.IsKing?270f:220f,wing.FlyingMode);float num=Vlerp(Vlerp(1f,Vlerp(-.9f,1.5f,InvLerp(ideal*.5f,ideal,Vector2.Distance(c.Chunks[2+w].Pos,wing.Pos[^1]))),f.WingPosition),Vlerp(-.5f,4f,f.WingPosition),f.ExtendedFac);
                Vector2 target=connected+SafeNormalize(side+norm*num)*f.CurrentLength;f.Vel+=(target-f.Pos)*(Vlerp(.3f,.8f,wing.FlyingMode)*(1f-f.Lose));
                if(wing.FlyingMode>f.ExtendedFac)f.ExtendedFac=Math.Clamp(f.ExtendedFac+1f/Vlerp(10f,40f,(float)rng.NextDouble()),0f,1f);
                else if(wing.FlyingMode<f.ExtendedFac)
                {
                    if(f.ExtendedFac>=.99999f){f.ContractMode=0;float rv=(float)rng.NextDouble();f.ContractSpeed=1f/Vlerp(20f,800f,rv*rv*rv);if(rng.NextDouble()<.3)f.ContractMode=rng.NextDouble()>=.7?2:1;}
                    if(f.ContractMode!=0&&f.ExtendedFac>.5f)f.ExtendedFac-=.008333334f;
                    if(f.ContractMode==0)f.ExtendedFac-=f.ContractSpeed;else if(f.ContractMode==1&&rng.NextDouble()<1.0/600.0)f.ExtendedFac-=1f/Vlerp(4f,30f,(float)rng.NextDouble());else if(f.ContractMode==2&&rng.NextDouble()<.00071428570663556457)f.ContractMode=1;
                    f.ExtendedFac=Math.Clamp(f.ExtendedFac,0f,1f);
                }

                // BodyPart.ConnectToPoint(ConnectedPos, CurrentLength, true, 0, PreviousChunk.vel, .3, 0)
                Vector2 d=connected-f.Pos;float dist=d.Length();if(dist>.0001f){Vector2 corr=d/dist*(f.CurrentLength-dist);f.Pos-=corr;f.Vel-=corr;}
                f.Vel-=hostVel;f.Vel*=.7f;f.Vel+=hostVel;
                if(IsSolid(f.Pos,doc,false)){f.Pos=f.LastPos;f.Vel*=.1f;}
            }
        }
    }

    private static void UpdateVultureAppendages(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s)
    {
        for(int side=0;side<2;side++)
        {
            Vector2 root=Vector2.Lerp(c.Chunks[0].Pos,c.Chunks[2+side].Pos,.45f);
            for(int i=0;i<s.Appendages[side].Count;i++)
            {
                s.AppendagesLast[side][i]=s.Appendages[side][i];
                Vector2 pos=s.Appendages[side][i],vel=s.AppendageVel[side][i];
                pos+=vel;vel*=.98f;vel.Y-=.9f;vel-=c.MainChunk.Vel;vel*=.9f;vel+=c.MainChunk.Vel;
                if(i<4)vel+=VDir(c.Chunks[3-side].Pos,root)*3.5f/(i+1f);
                Vector2 prev=i==0?root:s.Appendages[side][i-1];float con=s.AppendageConRad[side][i];
                Vector2 d=prev-pos;float dist=d.Length();if(dist>.0001f)
                {
                    Vector2 dir=d/dist;float correction=con-dist;
                    if(i==0){pos-=dir*correction;vel-=dir*correction;}
                    else
                    {
                        Vector2 corr=dir*(correction*.5f);pos-=corr;vel-=corr;
                        s.Appendages[side][i-1]+=corr;s.AppendageVel[side][i-1]+=corr;
                    }
                    s.AppendageStretchedRad[side][i]=s.AppendageRad[side][i]*Math.Clamp(MathF.Pow(Math.Max(.001f,con/dist),.1f),.5f,1.5f);
                }
                float max=25f+7f*i;float fromRoot=Vector2.Distance(pos,root);if(fromRoot>max){Vector2 dir=VDir(pos,root);float corr=max-fromRoot;pos-=dir*corr;vel-=dir*corr;}
                // Push away from the four body chunks like VultureAppendage.PushFromPoint.
                for(int b=0;b<4;b++){Vector2 dd=pos-c.Chunks[b].Pos;float l=dd.Length(),min=c.Chunks[b].Rad+s.AppendageStretchedRad[side][i];if(l>.0001f&&l<min){Vector2 n=dd/l;pos+=n*(min-l);vel+=n*(min-l)*.2f;}}
                s.Appendages[side][i]=pos;s.AppendageVel[side][i]=vel;
            }
        }
    }

    private static void UpdateVultureTusksAndShells(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s)
    {
        Vector2 head=c.Chunks[4].Pos,neck=s.Neck[3],headDir=VDir(neck,head),headPerp=VPerp(headDir);
        Vector2 bodyDir=VDir(c.Chunks[0].Pos,c.Chunks[1].Pos);float headAng=MathF.Atan2(headDir.Y,headDir.X)*180f/MathF.PI-90f,bodyAng=MathF.Atan2(bodyDir.Y,bodyDir.X)*180f/MathF.PI-90f;
        float f=headAng-bodyAng;while(f>180f)f-=360f;while(f<-180f)f+=360f;
        if(MathF.Abs(f)<15f){s.TuskRotations[0]=Vlerp(s.TuskRotations[0],0f,.05f);s.TuskRotations[1]=Vlerp(s.TuskRotations[1],0f,.05f);}
        else if(MathF.Abs(f)<30f||MathF.Abs(f)>150f){s.TuskRotations[0]=Vlerp(s.TuskRotations[0],1f,.1f);s.TuskRotations[1]=Vlerp(s.TuskRotations[1],-1f,.1f);}
        else if(MathF.Abs(f)>60f&&MathF.Abs(f)<120f){s.TuskRotations[0]=Vlerp(s.TuskRotations[0],2f*MathF.Sign(f),.1f);s.TuskRotations[1]=Vlerp(s.TuskRotations[1],2f*MathF.Sign(f),.1f);}
        else{int same=f<0?0:1,other=1-same;s.TuskRotations[same]=Vlerp(s.TuskRotations[same],MathF.Sign(f),.1f);s.TuskRotations[other]=Vlerp(s.TuskRotations[other],2f*MathF.Sign(f),.1f);}
        for(int i=0;i<2;i++)
        {
            float side=i==0?-1f:1f;float n=side*MathF.Sqrt(MathF.Abs(MathF.Cos(f*MathF.PI/180f)))*(MathF.Abs(f)>90f?-1f:1f);
            Vector2 lateral=headPerp*n;float tusksStuck=s.SnapFrames<=0?Math.Clamp(s.TuskCharge,0f,1f):1f;bool snapping=s.SnapFrames>0&&s.SnapFrames<=21;
            Vector2 conn=head+headDir*Vlerp(7f,-13f,snapping?0f:tusksStuck)+lateral*Vlerp(4f,9f,tusksStuck);Vector2 target=conn+headDir*20f;
            s.TuskLast[i]=s.Tusks[i];Vector2 pos=s.Tusks[i],vel=s.TuskVel[i];pos+=vel;vel.Y-=.6f;
            vel+=headDir*(.7f*(2f*MathF.Sqrt(InvLerp(0f,180f,MathF.Abs(f)))-1f))+lateral*.3f;
            Vector2 dc=conn-pos;float dist=dc.Length();if(dist>20f&&dist>.0001f){Vector2 corr=dc/dist*(dist-20f);pos+=corr;vel+=corr;}
            vel=Vector2.Lerp(vel,target-pos,tusksStuck);s.Tusks[i]=pos;s.TuskVel[i]=vel;
        }

        Vector2 bodyPerp=VPerp(bodyDir);
        for(int i=0;i<4;i++)
        {
            float side=i<=1?1f:-1f;int wing=i<=1?0:1;int variant=i%2;
            s.Shells[i,2]=s.Shells[i,0];Vector2 pos=s.Shells[i,0],vel=s.Shells[i,1];pos+=vel;vel*=.9f;vel.Y-=.5f;
            Vector2 baseP=c.Chunks[1].Pos+bodyPerp*(13f*side);float mode=s.ShellModes[wing,0];Vector2 target;
            if(variant==1){Vector2 p1=baseP+bodyDir*Vlerp(14f,22f,mode)+bodyPerp*(14f*side*mode);target=p1+VDir(p1,s.Wings[wing].Pos[Math.Min(3,s.Wings[wing].Pos.Length-1)])*(2.5f*(1f-mode));}
            else{Vector2 p1=baseP+bodyDir*Vlerp(24f,28f,mode)+bodyPerp*(16f*side*mode);target=p1+VDir(p1,s.Wings[wing].Pos[Math.Min(3,s.Wings[wing].Pos.Length-1)])*(3.5f*mode);}
            vel+=bodyPerp*(side*.5f);float allowed=Vlerp(2f,4f,mode),d=Vector2.Distance(pos,target);
            if(d>allowed&&d>.0001f){Vector2 corr=VDir(pos,target)*(d-allowed);vel+=corr;pos+=corr;}else vel+=(target-pos)/5f;
            s.Shells[i,0]=pos;s.Shells[i,1]=vel;
        }
        for(int i=0;i<2;i++)
        {
            s.ShellModes[i,1]=s.ShellModes[i,0];float fly=s.Wings[i].FlyingMode;
            if(s.ShellModeChangeCounter[i]>=30){s.ShellModes[i,0]=Vlerp(s.ShellModes[i,0],fly,.2f);if(MathF.Abs(s.ShellModes[i,0]-fly)<.1f){s.ShellModes[i,0]=fly;s.ShellModeChangeCounter[i]=0;}}
            else if((fly>0f&&s.ShellModes[i,0]==0f)||(fly==0f&&s.ShellModes[i,0]!=0f))s.ShellModeChangeCounter[i]++;else s.ShellModeChangeCounter[i]=0;
        }
    }

    private static void ResetKingTusk(RainWorldKingTuskRuntime t,Vector2 head,Random rr)
    {
        t.Mode=RainWorldKingTuskMode.Attached;t.ModeCounter=0;t.Attached=1f;t.CurrWireLength=500f;t.WireLoose=t.LastWireLoose=t.WireExtraSlack=0f;t.Elasticity=.9f;t.LaserPower=t.LaserAlpha=t.LastLaserAlpha=0f;t.Stuck=0f;t.StuckInWallPos=null;t.ImpaledCreatureId=-1;
        for(int i=0;i<2;i++){Vector2 r=new((float)rr.NextDouble()*2f-1f,(float)rr.NextDouble()*2f-1f);t.ChunkPoints[i,0]=t.ChunkPoints[i,1]=head+r;t.ChunkPoints[i,2]=Vector2.Zero;}
        for(int i=0;i<20;i++){float q=i/20f;Vector2 r=new((float)rr.NextDouble()*2f-1f,(float)rr.NextDouble()*2f-1f);t.Wire[i,0]=t.Wire[i,1]=head+r*(1f-q);t.Wire[i,2]=t.Wire[i,3]=Vector2.Zero;}
    }

    private static float KingLerpTick(float v,float target,float lerp,float tick)
    {
        v=Vlerp(v,target,lerp);if(v<target)v=Math.Min(target,v+tick);else if(v>target)v=Math.Max(target,v-tick);return v;
    }

    private void UpdateKingTusks(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,LevelDocument doc)
    {
        var k=s.KingTusks;if(k==null||c.Chunks.Count<5)return;
        k.LastEyesOut=k.EyesOut;k.EyesOutCycle+=.06666667f;k.EyesOut=(.5f+.5f*MathF.Sin(k.EyesOutCycle))*(1f-k.EyesHomeIn);k.LastEyesHome=k.EyesHomeIn;k.LastPreyPos=k.PreyPos;if(k.NoShootDelay>0)k.NoShootDelay--;
        Vector2 head=c.Chunks[4].Pos,neck=s.Neck[^1],bodyDir=VDir(c.Chunks[0].Pos,c.Chunks[1].Pos),headDir=VDir(neck,head);k.LastHeadRot=k.HeadRot;k.HeadRot=(MathF.Atan2(headDir.Y,headDir.X)-MathF.Atan2(bodyDir.Y,bodyDir.X))*180f/MathF.PI;
        while(k.HeadRot>180f)k.HeadRot-=360f;while(k.HeadRot<-180f)k.HeadRot+=360f;

        var prey=Creatures.FirstOrDefault(x=>x.Id==s.FocusCreatureId&&!x.Dead);
        if(s.Behavior==RainWorldVultureBehavior.Hunt&&prey!=null)
        {
            if(k.TargetId==prey.Id)k.EyesHomeIn=Math.Min(1f,k.EyesHomeIn+InvLerp(.25f,.9f,Vector2.Dot(VDir(head,neck),VDir(k.PreyPos,head)))/40f);
            else{k.EyesHomeIn=Math.Max(0f,k.EyesHomeIn-.2f);if(k.EyesHomeIn<=0f&&k.LastEyesHome<=0f)k.TargetId=prey.Id;}
            Vector2 pv=prey.Center-prey.MainChunk.LastPos;k.PreyVelEstimate=Vector2.Lerp(k.PreyVelEstimate,pv,.1f);
            for(int i=k.TargetTrail.Length-1;i>0;i--)k.TargetTrail[i]=k.TargetTrail[i-1];k.TargetTrail[0]=prey.Center;
            k.PreyPos=k.TargetTrail[^1]+k.PreyVelEstimate*(k.TargetTrail.Length*Vlerp(1f,1.5f,InvLerp(100f,500f,Vector2.Distance(k.TargetTrail[^1],head))));
        }
        else{k.EyesHomeIn=KingLerpTick(k.EyesHomeIn,0f,.07f,.025f);k.TargetId=-1;}

        for(int side=0;side<2;side++)UpdateKingTusk(c,s,k,k.Tusks[side],doc,prey);k.Smoke.Counter++;
        if(prey!=null&&k.EyesHomeIn>=.999f&&k.NoShootDelay<1&&Vector2.Distance(k.PreyPos,head)<550f&&s.SnapFrames==0)
        {
            float d=Vector2.Distance(k.PreyPos,head);bool visible=VultureVisualContact(head,k.PreyPos,doc);float dot=Vector2.Dot(headDir,VDir(head,k.PreyPos));
            if(d>=250f&&visible&&dot>.8f)
            {
                var ready=k.Tusks.Where(x=>x.ReadyToShoot).ToArray();if(ready.Length>0){var t=ready[rng.Next(ready.Length)];t.Mode=RainWorldKingTuskMode.Charging;t.ModeCounter=0;VultureAirBrake(c,s,15);}
            }
        }
    }

    private void UpdateKingTusk(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,RainWorldKingTusksRuntime owner,RainWorldKingTuskRuntime t,LevelDocument doc,RainWorldCreatureInstance prey)
    {
        Vector2 head=c.Chunks[4].Pos,headDir=VDir(s.Neck[^1],head),perp=VPerp(headDir);float side=t.Side==0?-1f:1f;
        Vector2 hang=head-headDir*5f+perp*(side*7f);
        t.LastLaserAlpha=t.LaserAlpha;t.LaserPower=KingLerpTick(t.LaserPower,t.Attached,.01f,.008333334f);
        if(owner.Tusks[1-t.Side].Mode==RainWorldKingTuskMode.Charging)t.LaserAlpha=Math.Max(0f,t.LaserAlpha-.1f);else if(rng.NextDouble()<.25)t.LaserAlpha=rng.NextDouble()<t.LaserPower?Vlerp(t.LaserAlpha,MathF.Pow(t.LaserPower,.25f),MathF.Sqrt((float)rng.NextDouble())):t.LaserAlpha*(float)(rng.NextDouble()*rng.NextDouble());
        t.ModeCounter++;if(t.Mode!=RainWorldKingTuskMode.ShootingOut){t.WireExtraSlack=Math.Max(0f,t.WireExtraSlack-.033333335f);t.Elasticity=Math.Min(.9f,t.Elasticity+.025f);}
        if(t.Mode==RainWorldKingTuskMode.Attached)t.Attached=1f;
        else if(t.Mode==RainWorldKingTuskMode.Charging)
        {
            t.Attached=Vlerp(.2f,1f,InvLerp(0f,25f,t.ModeCounter));
            if(t.ModeCounter>25)
            {
                if(prey!=null&&owner.NoShootDelay<1&&VultureVisualContact(head,prey.Center,doc))ShootKingTusk(c,s,owner,t,hang,prey.Center);
                else{t.Mode=RainWorldKingTuskMode.Attached;t.ModeCounter=0;owner.NoShootDelay=Math.Max(owner.NoShootDelay,10);}
            }
        }
        else if(t.Mode==RainWorldKingTuskMode.ShootingOut)
        {
            t.Attached=0f;t.CurrWireLength=500f;ShootKingTuskStep(c,s,owner,t,doc,prey,60f);if(t.ModeCounter>10&&t.Mode==RainWorldKingTuskMode.ShootingOut){t.Mode=RainWorldKingTuskMode.Dangling;t.ModeCounter=0;}
        }
        else if(t.Mode==RainWorldKingTuskMode.Dangling){t.Attached=0f;if(t.ModeCounter>80){t.Mode=RainWorldKingTuskMode.Retracting;t.ModeCounter=0;}}
        else if(t.Mode==RainWorldKingTuskMode.Retracting)
        {
            if(t.CurrWireLength>0f){t.CurrWireLength=Math.Max(0f,t.CurrWireLength-500f/90f);t.Attached=0f;}else if(t.Attached<1f)t.Attached=Math.Min(1f,t.Attached+.05f);else{t.Mode=RainWorldKingTuskMode.Attached;t.ModeCounter=0;}
        }
        else if(t.Mode==RainWorldKingTuskMode.StuckInCreature)
        {
            t.Attached=0f;var imp=Creatures.FirstOrDefault(x=>x.Id==t.ImpaledCreatureId&&!x.Dead);if(imp==null){t.Mode=RainWorldKingTuskMode.Dangling;t.ModeCounter=0;t.ImpaledCreatureId=-1;}else{t.ChunkPoints[0,1]=t.ChunkPoints[0,0];t.ChunkPoints[1,1]=t.ChunkPoints[1,0];t.ChunkPoints[0,0]=imp.Center;t.ChunkPoints[1,0]=imp.Center-t.ShootDir*30f;if(t.ModeCounter>80)t.CurrWireLength=Math.Max(100f,t.CurrWireLength-500f/180f);}
        }
        else if(t.Mode==RainWorldKingTuskMode.StuckInWall)
        {
            t.Attached=0f;if(!t.StuckInWallPos.HasValue){t.Mode=RainWorldKingTuskMode.Dangling;t.ModeCounter=0;}else{t.ChunkPoints[0,1]=t.ChunkPoints[0,0];t.ChunkPoints[1,1]=t.ChunkPoints[1,0];t.ChunkPoints[0,0]=t.StuckInWallPos.Value;t.ChunkPoints[1,0]=t.StuckInWallPos.Value-t.ShootDir*30f;if(t.ModeCounter>240)t.CurrWireLength=Math.Max(100f,t.CurrWireLength-500f/180f);}
        }

        if(t.Mode is RainWorldKingTuskMode.Attached or RainWorldKingTuskMode.Charging or RainWorldKingTuskMode.Dangling or RainWorldKingTuskMode.Retracting)
        {
            Vector2 aim=t.Mode==RainWorldKingTuskMode.Charging&&prey!=null?VDir(head,prey.Center):headDir;Vector2 center=Vector2.Lerp(hang,t.ChunkPoints[0,0],1f-t.Attached);
            for(int i=0;i<2;i++){t.ChunkPoints[i,1]=t.ChunkPoints[i,0];Vector2 desired=center+aim*(i==0?15f:-15f);t.ChunkPoints[i,2]=Vector2.Lerp(t.ChunkPoints[i,2],desired-t.ChunkPoints[i,0],.2f);t.ChunkPoints[i,2].Y-=.3f;t.ChunkPoints[i,0]+=t.ChunkPoints[i,2];}
            Vector2 d=t.ChunkPoints[0,0]-t.ChunkPoints[1,0];float dl=d.Length();if(dl>.001f){Vector2 corr=d/dl*((30f-dl)*.5f);t.ChunkPoints[0,0]+=corr;t.ChunkPoints[1,0]-=corr;}
        }
        UpdateKingTuskWire(t,head);
    }

    private void ShootKingTusk(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,RainWorldKingTusksRuntime owner,RainWorldKingTuskRuntime t,Vector2 hang,Vector2 target)
    {
        t.Mode=RainWorldKingTuskMode.ShootingOut;t.ModeCounter=0;t.ShootDir=VDir(c.Chunks[4].Pos,target);owner.NoShootDelay=20;t.Stuck=0f;t.Attached=0f;t.CurrWireLength=500f;c.Chunks[4].Vel-=t.ShootDir*25f;c.Chunks[4].Pos-=t.ShootDir*25f;c.Chunks[4].LastPos-=t.ShootDir*25f;
        for(int i=0;i<s.Neck.Length;i++){Vector2 shove=t.ShootDir*(35f*InvLerp(0f,s.Neck.Length-1,i));s.Neck[i]-=shove;s.NeckLast[i]-=shove;s.NeckVel[i]-=shove;}
        c.Chunks[0].Vel-=t.ShootDir*5f;t.WireExtraSlack=t.WireLoose=t.LastWireLoose=1f;t.LaserPower=t.LaserAlpha=0f;
        t.ChunkPoints[0,0]=hang+t.ShootDir*20f;t.ChunkPoints[1,0]=hang-t.ShootDir*10f;t.ChunkPoints[0,1]=t.ChunkPoints[0,0];t.ChunkPoints[1,1]=t.ChunkPoints[1,0];
        EmitVultureSmoke(owner.Smoke,(t.ChunkPoints[0,0]+t.ChunkPoints[1,0]+c.Chunks[4].Pos)/3f,-t.ShootDir*45f,1f);
    }

    private void ShootKingTuskStep(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,RainWorldKingTusksRuntime owner,RainWorldKingTuskRuntime t,LevelDocument doc,RainWorldCreatureInstance prey,float speed)
    {
        for(int i=0;i<2;i++){t.ChunkPoints[i,1]=t.ChunkPoints[i,0];t.ChunkPoints[i,2]=Vector2.Zero;}
        Vector2 from=t.ChunkPoints[0,0]+t.ShootDir*20f,to=from+t.ShootDir*speed;
        var hit=Creatures.Where(x=>x.Id!=c.Id&&!x.Dead).OrderBy(x=>Vector2.Distance(x.Center,from)).FirstOrDefault(x=>DistanceToSegment(x.Center,from,to)<=Math.Max(5f,x.MainChunk.Rad));
        int steps=Math.Max(1,(int)(speed/4f));Vector2 terrain=to;bool wall=false;for(int i=1;i<=steps;i++){Vector2 q=Vector2.Lerp(from,to,i/(float)steps);if(IsSolid(q,doc,false)){terrain=q;wall=true;break;}}
        if(hit!=null&&(!wall||Vector2.Distance(from,hit.Center)<Vector2.Distance(from,terrain))){t.ChunkPoints[0,0]=hit.Center-t.ShootDir*20f;t.ChunkPoints[1,0]=hit.Center-t.ShootDir*50f;t.ImpaledCreatureId=hit.Id;t.Mode=RainWorldKingTuskMode.StuckInCreature;t.ModeCounter=0;return;}
        if(wall){t.StuckInWallPos=terrain-t.ShootDir*14f;t.ChunkPoints[0,0]=t.StuckInWallPos.Value;t.ChunkPoints[1,0]=t.ChunkPoints[0,0]-t.ShootDir*30f;t.Stuck=1f;t.Mode=RainWorldKingTuskMode.StuckInWall;t.ModeCounter=0;return;}
        t.ChunkPoints[0,0]=to-t.ShootDir*20f;t.ChunkPoints[1,0]=to-t.ShootDir*50f;EmitVultureSmoke(owner.Smoke,t.ChunkPoints[1,0],-t.ShootDir*2f,1f);
    }

    private static float DistanceToSegment(Vector2 p,Vector2 a,Vector2 b){Vector2 ab=b-a;float den=ab.LengthSquared();if(den<.0001f)return Vector2.Distance(p,a);float t=Math.Clamp(Vector2.Dot(p-a,ab)/den,0f,1f);return Vector2.Distance(p,a+ab*t);}

    private static void UpdateKingTuskWire(RainWorldKingTuskRuntime t,Vector2 head)
    {
        t.LastWireLoose=t.WireLoose;if(t.Mode is RainWorldKingTuskMode.ShootingOut or RainWorldKingTuskMode.StuckInCreature or RainWorldKingTuskMode.StuckInWall or RainWorldKingTuskMode.Dangling)t.WireLoose=Math.Min(1f,t.WireLoose+.1f);else t.WireLoose=Math.Max(0f,t.WireLoose-.05f);
        Vector2 end=t.ChunkPoints[1,0];for(int i=0;i<20;i++){float q=i/19f;t.Wire[i,1]=t.Wire[i,0];Vector2 desired=Vector2.Lerp(head,end,q)+new Vector2(0,-MathF.Sin(q*MathF.PI)*40f*t.WireLoose);t.Wire[i,2]=Vector2.Lerp(t.Wire[i,2],desired-t.Wire[i,0],.25f);t.Wire[i,2].Y-=.3f*t.WireLoose;t.Wire[i,0]+=t.Wire[i,2];}t.Wire[0,0]=head;t.Wire[19,0]=end;
    }

    private void UpdateKingNeckTubes(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,LevelDocument doc)
    {
        if(!s.IsKing)return;Vector2 avgVel=Vector2.Zero;for(int i=0;i<c.Chunks.Count;i++)avgVel+=c.Chunks[i].Pos-c.Chunks[i].LastPos;avgVel/=Math.Max(1,c.Chunks.Count);
        Vector2 head=c.Chunks[4].Pos,headDir=VDir(s.Neck[^1],head),perp=VPerp(headDir);Vector2 bodyDir=VDir(c.Chunks[1].Pos,c.Chunks[0].Pos);
        for(int side=0;side<2;side++)
        {
            float ss=side==0?-1f:1f;Vector2 tuskCon=head+headDir*7f+perp*(ss*4f);Vector2 p2=Vector2.Lerp(c.Chunks[2+side].Pos,c.Chunks[0].Pos,.5f);Vector2 end=p2+VDir(c.Chunks[1].Pos,p2)*11f;
            ConnectKingTube(s,side,tuskCon,headDir,perp,end);
            Vector2 wingDir=VDir(c.Chunks[1].Pos,Vector2.Lerp(c.Chunks[2+side].Pos,c.Chunks[0].Pos,.5f));
            for(int i=0;i<15;i++)
            {
                float q=i/14f;Vector2 pos=s.NeckTubes[side,i,0],vel=s.NeckTubes[side,i,2];vel+=wingDir*(InvLerp(.6f,1f,q)*2f);vel-=headDir*(InvLerp(.25f,0f,q)*2f);s.NeckTubes[side,i,1]=pos;pos+=vel;vel=Vector2.Lerp(vel,avgVel,.05f);vel.Y-=.9f;
                if(i>1){Vector2 d=VDir(pos,s.NeckTubes[side,i-2,0]);vel-=d;s.NeckTubes[side,i-2,2]+=d;}
                if(i>2&&i<12&&IsSolid(pos,doc,false)){pos=s.NeckTubes[side,i,1];vel*=.2f;}
                s.NeckTubes[side,i,0]=pos;s.NeckTubes[side,i,2]=vel;
            }
            ConnectKingTube(s,side,tuskCon,headDir,perp,end);
        }
    }

    private static void ConnectKingTube(RainWorldVultureRuntimeState s,int side,Vector2 tuskCon,Vector2 headDir,Vector2 perp,Vector2 end)
    {
        s.NeckTubes[side,0,0]=tuskCon+headDir*5f-perp*(side==0?-10f:10f);s.NeckTubes[side,0,2]=Vector2.Zero;s.NeckTubes[side,14,0]=end;s.NeckTubes[side,14,2]=Vector2.Zero;
        for(int i=0;i<14;i++){Vector2 d=s.NeckTubes[side,i+1,0]-s.NeckTubes[side,i,0];float dist=d.Length();if(dist<.001f)continue;Vector2 corr=d/dist*(dist-5f)*.5f;s.NeckTubes[side,i,0]+=corr;s.NeckTubes[side,i,2]+=corr;s.NeckTubes[side,i+1,0]-=corr;s.NeckTubes[side,i+1,2]-=corr;}
        s.NeckTubes[side,0,0]=tuskCon+headDir*5f-perp*(side==0?-10f:10f);s.NeckTubes[side,0,2]=Vector2.Zero;s.NeckTubes[side,14,0]=end;s.NeckTubes[side,14,2]=Vector2.Zero;
    }

}
