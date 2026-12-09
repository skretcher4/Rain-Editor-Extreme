using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.316 - Cosmetic insect source runtime.
// Source basis: InsectCoordinator.cs, CosmeticInsect.cs, MiniFly.cs, FireFly.cs,
// TinyDragonfly.cs, RockFlea.cs, RedSwarmer.cs, Ant.cs, Beetle.cs,
// WaterGlowworm.cs, Wasp.cs and Moth.cs from Rain World 1.11.8.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class RwInsect
    {
        public string Type="";
        public Vector2 Pos,LastPos,LastLastPos,Vel,Dir,LastDir,GoalDir,HoverPos,Rot,LastRot,FlyDir,BigFlyDir,WallDir,RunDir,SpawnPos;
        public Vector2? SitPos;
        public Vector2[,] Segments;
        public Vector2[,] Legs=new Vector2[2,2];
        public float Hue,ColorFac,Size=1f,Sin,Swim,Stressed,BodyMove,LastBodyMove,WingsOut=1f,LastWingsOut=1f,Flap,LastFlap,Breath,LastBreath,Dp;
        public int HoverTimer,RunCounter,SitStill;
        public bool Running,Submerged;
        public uint Rng=1;
        public Vector2 SwarmCenter;
        public float SwarmRad;
        public bool HasSwarm;
    }

    private sealed class RwInsectSet
    {
        public string Signature="",Type="";
        public uint Rng=1;
        public double LastTime=-1,Carry;
        public readonly List<RwInsect> Members=new();
    }

    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,RwInsectSet> rwInsectGroups=new();
    private readonly Dictionary<string,RwInsectSet> rwInsectEffects=new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] RwInsectEffectNames={"RockFlea","Flies","FireFlies","TinyDragonFly","RedSwarmer","Ant","Beetle","WaterGlowworm","Wasp","Moth"};

    private static string RwInsectTypeForEffect(string effect)=>effect switch
    {
        "Flies"=>"StandardFly",
        "FireFlies"=>"FireFly",
        _=>effect
    };

    private static float RwInsectDensity(string type)=>type.Equals("FireFly",StringComparison.OrdinalIgnoreCase)?.8f:
        type.Equals("Ant",StringComparison.OrdinalIgnoreCase)?6f:
        type.Equals("WaterGlowworm",StringComparison.OrdinalIgnoreCase)?.33f:
        type.Equals("Wasp",StringComparison.OrdinalIgnoreCase)?.15f:1f;

    private static float RwClamp01(float x)=>Math.Clamp(x,0f,1f);
    private static float RwInv(float a,float b,float x)=>Math.Abs(b-a)<.000001f?(x>=b?1f:0f):RwClamp01((x-a)/(b-a));
    private static Vector2 RwNorm(Vector2 v,Vector2 fallback)=>v.LengthSquared()>.000001f?Vector2.Normalize(v):fallback;
    private static Vector2 RwPerp(Vector2 v)=>new(-v.Y,v.X);
    private static Vector2 RwSlerpDir(Vector2 a,Vector2 b,float t)
    {
        a=RwNorm(a,Vector2.UnitY);b=RwNorm(b,a);float dot=Math.Clamp(Vector2.Dot(a,b),-1f,1f);float ang=MathF.Acos(dot);
        if(ang<.0001f)return RwNorm(Vector2.Lerp(a,b,t),b);float s=MathF.Sin(ang);return RwNorm(a*(MathF.Sin((1-t)*ang)/s)+b*(MathF.Sin(t*ang)/s),b);
    }
    private static Vector2 RwRotateTowards(Vector2 a,Vector2 b,float maxRadians,float maxMagnitudeDelta)
    {
        // Unity Vector3.RotateTowards for the unit-direction use in TinyDragonfly.
        float ma=a.Length(),mb=b.Length();Vector2 na=RwNorm(a,Vector2.UnitY),nb=RwNorm(b,na);float angle=MathF.Acos(Math.Clamp(Vector2.Dot(na,nb),-1f,1f));float t=angle<=maxRadians||angle<.000001f?1f:maxRadians/angle;
        float mag=ma<mb?Math.Min(ma+maxMagnitudeDelta,mb):Math.Max(ma-maxMagnitudeDelta,mb);return RwSlerpDir(na,nb,t)*mag;
    }
    private static float RwSCurve(float x,float k)=>DecorSCurve(x,k);
    private static Vector2 RwClampMagnitude(Vector2 v,float max)
    {
        float ls=v.LengthSquared();if(ls<=max*max||ls<=.000001f)return v;return v*(max/MathF.Sqrt(ls));
    }

    private bool RwInsectSubmerged(RuntimeAtmosphereLayer at,Vector2 p)=>at?.WaterRuntimeActive==true&&at.Water!=null&&at.Water.PointSubmerged(p);
    private bool RwInsectDeepWater(RuntimeAtmosphereLayer at,Vector2 p)=>at?.WaterRuntimeActive==true&&at.Water!=null&&at.Water.PointSubmerged(p,-20f);
    private float RwInsectWaterLevel(RuntimeAtmosphereLayer at,Vector2 p)=>at?.Water!=null?at.Water.DetailedWaterLevel(p):p.Y;
    private static bool RwInBounds(LevelDocument doc,Vector2 p)=>p.X>=0&&p.Y>=0&&p.X<RainWorldRoomSpace.RuntimeWidth(doc)*20f&&p.Y<RainWorldRoomSpace.RuntimeHeight(doc)*20f;

    private static Vector2 RwBringPosToGround(LevelDocument doc,Vector2 p)
    {
        int x=(int)MathF.Floor(p.X/20f),y=(int)MathF.Floor(p.Y/20f);
        for(int yy=y-1;yy>=0;yy--)if(DecorHasAnySolidTile(doc,x,yy))return new Vector2(p.X,yy*20f+20f);
        return new Vector2(p.X,-10f);
    }

    private bool RwTileLegal(string type,LevelDocument doc,RuntimeAtmosphereLayer at,Vector2 p)
    {
        bool anyWater=RwInsectSubmerged(at,p);
        if(type.Equals("WaterGlowworm",StringComparison.OrdinalIgnoreCase))return RwInsectDeepWater(at,p);
        if(type.Equals("RockFlea",StringComparison.OrdinalIgnoreCase))return true;
        return !anyWater;
    }

    private bool RwEffectSpawnChance(string type,LevelDocument doc,RuntimeAtmosphereLayer at,Vector2 p,float effectAmount,ref uint rng)
    {
        if(type.Equals("StandardFly",StringComparison.OrdinalIgnoreCase)||type.Equals("FireFly",StringComparison.OrdinalIgnoreCase)||type.Equals("TinyDragonFly",StringComparison.OrdinalIgnoreCase)||type.Equals("RedSwarmer",StringComparison.OrdinalIgnoreCase)||type.Equals("Moth",StringComparison.OrdinalIgnoreCase))
        {
            // Preview has no AImap; InsectCoordinator's readyForAI==false branch uses proximity 5.
            return MathF.Pow(Next01(ref rng),1f-effectAmount)>.25f;
        }
        return true;
    }

    private static Vector2 RwRayHit(LevelDocument doc,Vector2 a,Vector2 b,out bool hit)
    {
        float d=Vector2.Distance(a,b);int n=Math.Max(1,(int)MathF.Ceiling(d/4f));Vector2 dir=RwNorm(b-a,Vector2.UnitY);hit=false;
        for(int i=1;i<=n;i++){Vector2 p=Vector2.Lerp(a,b,i/(float)n);if(DecorHasAnySolidTile(doc,(int)MathF.Floor(p.X/20f),(int)MathF.Floor(p.Y/20f))){hit=true;return p-dir*2f;}}
        return b;
    }

    private RwInsect RwCreateInsect(string type,Vector2 p,LevelDocument doc,RuntimeAtmosphereLayer at,ref uint rng,Vector2 swarmCenter,float swarmRad,bool hasSwarm)
    {
        if(!RwTileLegal(type,doc,at,p)||at?.Rain==true)return null; // CreateInsect rain gate: active death rain is already <1200 ticks.
        if(type.Equals("RockFlea",StringComparison.OrdinalIgnoreCase)&&!RwInsectSubmerged(at,p))p=RwBringPosToGround(doc,p);
        else if(type.Equals("Beetle",StringComparison.OrdinalIgnoreCase)&&Next01(ref rng)>.14285715f)
        {
            bool hit=false;for(int i=0;i<5&&!hit;i++){Vector2 d=RandomUnit(ref rng);Vector2 q=RwRayHit(doc,p,p+d*200f,out hit);if(hit)p=q;}if(!hit)p=RwBringPosToGround(doc,p);
        }
        else if(type.Equals("Moth",StringComparison.OrdinalIgnoreCase))
        {
            for(int i=0;i<5;i++){Vector2 d=RandomUnit(ref rng);Vector2 q=RwRayHit(doc,p,p+d*100f,out bool hit);if(hit){p=q;break;}}
        }
        var qn=new RwInsect{Type=type,Pos=p,LastPos=p,LastLastPos=p,SpawnPos=p,SwarmCenter=swarmCenter,SwarmRad=swarmRad,HasSwarm=hasSwarm,Rng=XorShift(ref rng)|1,HoverPos=p};
        // Do not randomize shared vectors here: most CosmeticInsect subclass fields are Unity's
        // zero defaults. Only constructors that explicitly call Custom.RNV() are initialized below.
        if(type.Equals("FireFly",StringComparison.OrdinalIgnoreCase)){qn.Hue=NextRange(ref qn.Rng,.6f,.8f);qn.Sin=Next01(ref qn.Rng);}
        else if(type.Equals("TinyDragonFly",StringComparison.OrdinalIgnoreCase)){qn.HoverTimer=(int)NextRange(ref qn.Rng,20,120);qn.Hue=Next01(ref qn.Rng);qn.GoalDir=RandomUnit(ref qn.Rng);}
        else if(type.Equals("RedSwarmer",StringComparison.OrdinalIgnoreCase)){qn.HoverTimer=(int)NextRange(ref qn.Rng,20,120);qn.Hue=Next01(ref qn.Rng);}
        else if(type.Equals("RockFlea",StringComparison.OrdinalIgnoreCase))
        {
            // Custom.ClampedRandomVariation(.75,.25,.5) = base + RandomDeviation(.5)*.25.
            float deviation=DecorSCurve(Next01(ref qn.Rng)*.5f,.5f)*2f*(Next01(ref qn.Rng)<.5f?1f:-1f);
            qn.Size=Math.Clamp(.75f+deviation*.25f,0f,1f);qn.ColorFac=Next01(ref qn.Rng);
        }
        else if(type.Equals("Ant",StringComparison.OrdinalIgnoreCase))
        {
            if(Next01(ref qn.Rng)<.65f)qn.Dp=Next01(ref qn.Rng)<.5f?.366666675f:.7f; // preserve source's no-assignment else branch.
            // runDir/running/runCounter are zero/false until the first Act(), as in Ant.cs.
        }
        else if(type.Equals("Beetle",StringComparison.OrdinalIgnoreCase))
        {
            qn.WingsOut=1;for(int i=0;i<4;i++){Vector2 d=i==0?Vector2.UnitX:i==1?-Vector2.UnitX:i==2?Vector2.UnitY:-Vector2.UnitY;if(WorldSolid(doc,p+d*5)){qn.SitPos=p;qn.WingsOut=0;qn.WallDir=-d;break;}}qn.LastWingsOut=qn.WingsOut;qn.Rot=RandomUnit(ref qn.Rng);qn.LastRot=qn.Rot;
        }
        else if(type.Equals("WaterGlowworm",StringComparison.OrdinalIgnoreCase))
        {
            qn.Breath=qn.LastBreath=Next01(ref qn.Rng);int seg=2+(int)(Next01(ref qn.Rng)*2);qn.Segments=new Vector2[seg,3];for(int i=0;i<seg;i++){qn.Segments[i,0]=p+RandomUnit(ref qn.Rng);qn.Segments[i,1]=p;qn.Segments[i,2]=RandomUnit(ref qn.Rng)*Next01(ref qn.Rng);}
        }
        else if(type.Equals("Wasp",StringComparison.OrdinalIgnoreCase)){qn.ColorFac=Next01(ref qn.Rng);qn.BigFlyDir=RandomUnit(ref qn.Rng);}
        else if(type.Equals("Moth",StringComparison.OrdinalIgnoreCase))
        {
            qn.WingsOut=1;for(int i=0;i<4;i++){Vector2 d=i==0?Vector2.UnitX:i==1?-Vector2.UnitX:i==2?Vector2.UnitY:-Vector2.UnitY;if(WorldSolid(doc,p+d*5)){qn.SitPos=p;qn.WingsOut=0;qn.WallDir=-d;break;}}qn.LastWingsOut=qn.WingsOut;qn.Rot=RandomUnit(ref qn.Rng);qn.LastRot=qn.Rot;qn.SitStill=(int)NextRange(ref qn.Rng,20,90);
        }
        return qn;
    }

    private static bool RwOutOfBounds(RwInsect q)=>q.HasSwarm&&Vector2.DistanceSquared(q.Pos,q.SwarmCenter)>q.SwarmRad*q.SwarmRad;

    private void RwSimpleTerrainCollision(LevelDocument doc,RwInsect q)
    {
        if(!WorldSolid(doc,q.Pos))return;
        Vector2 old=q.LastPos;int tx=(int)MathF.Floor(q.Pos.X/20f),ty=(int)MathF.Floor(q.Pos.Y/20f);Vector2 center=new(tx*20f+10,ty*20f+10);Vector2 delta=q.Pos-center;
        Vector2 wall=MathF.Abs(delta.X)>MathF.Abs(delta.Y)?new Vector2(MathF.Sign(delta.X),0):new Vector2(0,MathF.Sign(delta.Y));q.Pos=old;q.Vel-=wall*Vector2.Dot(q.Vel,wall)*1.2f;
        if(q.Type.Equals("RockFlea",StringComparison.OrdinalIgnoreCase)&&!q.Submerged&&wall.Y<1){q.SitPos=q.Pos;Vector2 v=RwNorm(wall+RandomUnit(ref q.Rng)*.1f,Vector2.UnitY);q.Legs[0,0]=RwNorm(v+new Vector2(-1,.7f),new Vector2(-1,.7f));q.Legs[1,0]=RwNorm(v+new Vector2(1,.7f),new Vector2(1,.7f));q.Rot=RwNorm(RwPerp(v)*(Next01(ref q.Rng)<.5f?-1:1)+RandomUnit(ref q.Rng)*.2f,Vector2.UnitY);}
        else if((q.Type.Equals("Beetle",StringComparison.OrdinalIgnoreCase)||q.Type.Equals("Wasp",StringComparison.OrdinalIgnoreCase))&&!q.SitPos.HasValue){q.SitPos=q.Pos;q.WallDir=RwNorm(wall+RandomUnit(ref q.Rng)*.1f,wall);q.Rot=RwNorm(RwPerp(q.WallDir)*(Next01(ref q.Rng)<.5f?-1:1)+RandomUnit(ref q.Rng)*.2f,Vector2.UnitY);}
        else if(q.Type.Equals("Moth",StringComparison.OrdinalIgnoreCase)&&!q.SitPos.HasValue&&Next01(ref q.Rng)<.5f){q.SitPos=q.Pos;q.WallDir=RwNorm(wall+RandomUnit(ref q.Rng)*.1f,wall);q.Rot=RwNorm(RwPerp(q.WallDir)*(Next01(ref q.Rng)<.5f?-1:1)+RandomUnit(ref q.Rng)*.2f,Vector2.UnitY);if(Next01(ref q.Rng)<.5f)q.SitStill=(int)NextRange(ref q.Rng,20,90);}
        else if(q.Type.Equals("TinyDragonFly",StringComparison.OrdinalIgnoreCase)||q.Type.Equals("RedSwarmer",StringComparison.OrdinalIgnoreCase)){q.Vel-=wall*6f+RandomUnit(ref q.Rng)*NextRange(ref q.Rng,2,5);}
        else if(q.Type.Equals("WaterGlowworm",StringComparison.OrdinalIgnoreCase)){q.FlyDir=RwNorm(q.FlyDir-RandomUnit(ref q.Rng)*Next01(ref q.Rng)-wall,Vector2.UnitY);}
    }

    private void RwTakeOff(RwInsect q)
    {
        if(!q.SitPos.HasValue)return;q.FlyDir=RwNorm(-q.WallDir+RandomUnit(ref q.Rng)*Next01(ref q.Rng),Vector2.UnitY);q.Pos=q.SitPos.Value+q.FlyDir*2;q.Vel=q.FlyDir*6;q.SitPos=null;if(q.Type.Equals("Wasp",StringComparison.OrdinalIgnoreCase))q.BigFlyDir=RandomUnit(ref q.Rng);
    }

    private void RwStepInsect(LevelDocument doc,RuntimeAtmosphereLayer at,RwInsect q)
    {
        q.Submerged=RwInsectSubmerged(at,q.Pos);
        string t=q.Type;
        // Species Update() pre-base work.
        if(t.Equals("StandardFly",StringComparison.OrdinalIgnoreCase))
        {
            q.Vel*=.85f;q.Vel+=q.Dir*2.4f;q.Dir=Vector2.Lerp(q.Dir,RandomUnit(ref q.Rng)*MathF.Pow(Next01(ref q.Rng),.75f),MathF.Pow(Next01(ref q.Rng),1.5f));if(RwOutOfBounds(q))q.Dir=Vector2.Lerp(q.Dir,RwNorm(q.SwarmCenter-q.Pos,q.Dir),RwInv(q.SwarmRad,q.SwarmRad+100,Vector2.Distance(q.Pos,q.SwarmCenter)));if(q.Submerged)q.Pos.Y=RwInsectWaterLevel(at,q.Pos);q.LastLastPos=q.LastPos;
        }
        else if(t.Equals("FireFly",StringComparison.OrdinalIgnoreCase))
        {
            q.Vel*=.95f;q.Vel.X+=q.Dir.X*.3f;q.Vel.Y+=q.Dir.Y*.2f;q.Dir=RwNorm(Vector2.Lerp(q.Dir,RandomUnit(ref q.Rng)*MathF.Pow(Next01(ref q.Rng),.75f),.4f),q.Dir);if(RwOutOfBounds(q))q.Dir=Vector2.Lerp(q.Dir,RwNorm(q.SwarmCenter-q.Pos,q.Dir),RwInv(q.SwarmRad,q.SwarmRad+100,Vector2.Distance(q.Pos,q.SwarmCenter)));if(q.Submerged)q.Pos.Y=RwInsectWaterLevel(at,q.Pos);q.Sin+=1f/Lerp(20,80,Next01(ref q.Rng));q.LastLastPos=q.LastPos;
        }
        else if(t.Equals("TinyDragonFly",StringComparison.OrdinalIgnoreCase))q.LastDir=q.Dir;
        else if(t.Equals("RedSwarmer",StringComparison.OrdinalIgnoreCase))q.LastDir=q.Dir;
        else if(t.Equals("RockFlea",StringComparison.OrdinalIgnoreCase)){q.LastBodyMove=q.BodyMove;q.LastRot=q.Rot;}
        else if(t.Equals("Ant",StringComparison.OrdinalIgnoreCase)){q.LastDir=q.RunDir;q.Vel*=.8f;}
        else if(t.Equals("Beetle",StringComparison.OrdinalIgnoreCase)||t.Equals("Wasp",StringComparison.OrdinalIgnoreCase)||t.Equals("Moth",StringComparison.OrdinalIgnoreCase)){q.LastRot=q.Rot;q.LastWingsOut=q.WingsOut;if(t.Equals("Moth",StringComparison.OrdinalIgnoreCase))q.LastFlap=q.Flap;}
        else if(t.Equals("WaterGlowworm",StringComparison.OrdinalIgnoreCase)){q.LastRot=q.Rot;q.LastBreath=q.Breath;}

        // CosmeticSprite/base.Update: lastPos, position, terrain collision, then Act().
        q.LastPos=q.Pos;q.Pos+=q.Vel;RwSimpleTerrainCollision(doc,q);q.Submerged=RwInsectSubmerged(at,q.Pos);

        if(t.Equals("TinyDragonFly",StringComparison.OrdinalIgnoreCase))
        {
            q.Vel*=.9f;q.Vel.Y+=.5f;q.Vel+=RwClampMagnitude(q.HoverPos-q.Pos,10)/10*1.2f;q.Vel+=RandomUnit(ref q.Rng)*(Next01(ref q.Rng)*.6f);q.Dir=RwRotateTowards(q.Dir,q.GoalDir,.4f,1f);
            if(--q.HoverTimer<0){Vector2 p=q.Pos+RandomUnit(ref q.Rng)*Lerp(30,60,Next01(ref q.Rng));if(RwInBounds(doc,p)&&!WorldSolid(doc,p)&&!RwInsectSubmerged(at,p-new Vector2(0,20))){q.HoverPos=p;q.HoverTimer=(int)NextRange(ref q.Rng,20,120);q.GoalDir=RandomUnit(ref q.Rng);}}
            if(RwOutOfBounds(q))q.HoverPos+=RwNorm(q.SwarmCenter-q.HoverPos,Vector2.Zero);if(q.Submerged)q.Vel.Y+=4*Next01(ref q.Rng);else if(RwInsectSubmerged(at,q.Pos-new Vector2(0,20)))q.Vel.Y+=.2f;
            q.Vel.Y-=.5f;q.Vel*=.9f;q.Dir=RwNorm(q.Dir-q.Vel*.2f,q.Dir);if(q.Submerged)q.Vel*=.8f;
        }
        else if(t.Equals("RedSwarmer",StringComparison.OrdinalIgnoreCase))
        {
            q.Vel.Y+=.8f;q.Vel+=RwClampMagnitude(q.HoverPos-q.Pos,20)/20*.5f;q.Vel+=RandomUnit(ref q.Rng)*(Next01(ref q.Rng)*.8f);q.Dir=RwSlerpDir(q.Dir,new Vector2(0,-1),.2f);
            if(--q.HoverTimer<0){Vector2 p=q.Pos+RandomUnit(ref q.Rng)*Lerp(20,120,Next01(ref q.Rng));if(RwInBounds(doc,p)&&!WorldSolid(doc,p)&&!RwInsectSubmerged(at,p-new Vector2(0,60))){q.HoverPos=p;q.HoverTimer=(int)(Next01(ref q.Rng)*6);}}
            if(RwOutOfBounds(q))q.HoverPos+=RwNorm(q.SwarmCenter-q.HoverPos,Vector2.Zero);if(q.Submerged||RwInsectSubmerged(at,q.Pos-new Vector2(0,40)))q.Vel.Y+=.5f;q.Vel.Y-=.8f;q.Vel*=.87f;q.Dir=RwNorm(q.Dir-q.Vel*.3f,q.Dir);
        }
        else if(t.Equals("RockFlea",StringComparison.OrdinalIgnoreCase))
        {
            if(!q.SitPos.HasValue&&!q.Submerged)q.Vel.Y-=.8f;if(q.Submerged){q.Vel*=.9f;q.Swim+=1f/Lerp(40,10,q.Stressed);if(q.Swim>1)q.Swim=0;q.Vel+=q.Rot*(Lerp(1.2f,3,q.Stressed)*q.Size*MathF.Pow(q.Swim,2-q.Stressed));q.Rot=RwNorm(q.Rot+RandomUnit(ref q.Rng)*.2f,q.Rot);if(q.Pos.X<0)q.Rot.X+=1;else if(q.Pos.X>RainWorldRoomSpace.RuntimeWidth(doc)*20)q.Rot.X-=1;q.Rot=RwNorm(q.Rot,Vector2.UnitY);for(int i=0;i<2;i++){q.Legs[i,1]=q.Legs[i,0];q.Legs[i,0]=RwSlerpDir(q.Legs[i,0],DegVec(RwVecToDeg(q.Rot)+Lerp(80,170,q.Swim)*(i==0?-1:1)),.8f);}}else{for(int i=0;i<2;i++){q.Legs[i,1]=q.Legs[i,0];if(!q.SitPos.HasValue)q.Legs[i,0]=RwSlerpDir(q.Legs[i,0],RwNorm(-q.Vel+RwPerp(RwNorm(q.Vel,Vector2.UnitY))*(i==0?5:-5)+new Vector2(i==0?-1:1,.7f),q.Legs[i,0]),.2f);}q.BodyMove=q.BodyMove<.5f?Lerp(.5f,1,Next01(ref q.Rng)):Lerp(0,.5f,Next01(ref q.Rng));if(q.SitPos.HasValue&&Next01(ref q.Rng)<1f/Lerp(400,15,MathF.Sqrt(q.Stressed))){float side=MathF.Pow(Next01(ref q.Rng),.75f)*(Next01(ref q.Rng)<.5f?-1:1);if(RwOutOfBounds(q))side=MathF.Pow(Next01(ref q.Rng),.75f)*(q.SwarmCenter.X>q.Pos.X?1:-1);Vector2 vec=DegVec(Lerp(-20,20,Next01(ref q.Rng))+Lerp(30,60,Next01(ref q.Rng))*side);q.Pos=q.SitPos.Value+vec*2;q.Vel=vec*(Lerp(11,19,MathF.Pow(Next01(ref q.Rng),Lerp(1.2f,.6f,q.Stressed)))*q.Size);q.SitPos=null;}else if(!q.SitPos.HasValue)q.Rot=RwNorm(q.Vel,q.Rot);}
        }
        else if(t.Equals("Ant",StringComparison.OrdinalIgnoreCase))
        {
            if(q.Running){q.Vel+=q.RunDir*.4f;q.RunDir=RwNorm(q.RunDir+RandomUnit(ref q.Rng)*(Next01(ref q.Rng)*.9f),q.RunDir);q.RunDir=RwNorm(Vector2.Lerp(q.RunDir,RwNorm(q.SpawnPos-q.Pos,q.RunDir),RwInv(300,400,Vector2.Distance(q.Pos,q.SpawnPos))),q.RunDir);q.Dir=RwNorm(q.Pos-q.LastPos,q.Dir);}if(--q.RunCounter<1){q.Running=!q.Running;q.RunCounter=(int)NextRange(ref q.Rng,5,q.Running?200:80);}
        }
        else if(t.Equals("Beetle",StringComparison.OrdinalIgnoreCase))
        {
            if(q.SitPos.HasValue){q.Pos=q.SitPos.Value;q.Vel=Vector2.Zero;q.WingsOut=Math.Max(0,q.WingsOut-1f/Lerp(10,200,Next01(ref q.Rng)));if(Next01(ref q.Rng)<1f/400)RwTakeOff(q);}else{q.Vel.Y+=.7f;q.Vel*=.8f;q.FlyDir+=RandomUnit(ref q.Rng)*(Next01(ref q.Rng)*.3f);if(RwOutOfBounds(q))q.FlyDir+=RwNorm(q.SwarmCenter-q.Pos,Vector2.Zero)*(Next01(ref q.Rng)*.1f);q.FlyDir=RwNorm(q.FlyDir,q.Rot);q.Vel+=q.FlyDir*.9f+RandomUnit(ref q.Rng)*.3f;q.Rot=RwSlerpDir(q.Rot,RwNorm(-q.Vel-q.FlyDir+new Vector2(0,-8),q.Rot),.2f);q.WingsOut=1;}if(!q.SitPos.HasValue)q.Vel.Y-=.8f;if(q.Submerged){q.Vel*=.8f;q.Rot=RwSlerpDir(q.Rot,RandomUnit(ref q.Rng),.5f);}
        }
        else if(t.Equals("WaterGlowworm",StringComparison.OrdinalIgnoreCase))
        {
            q.Breath-=1f/Lerp(60,10,q.Stressed);if(q.Submerged){q.FlyDir+=RandomUnit(ref q.Rng)*(Next01(ref q.Rng)*.5f);if(q.Pos.X<0)q.FlyDir.X+=1;else if(q.Pos.X>RainWorldRoomSpace.RuntimeWidth(doc)*20)q.FlyDir.X-=1;if(q.Pos.Y<0)q.FlyDir.Y+=1;if(at?.Water!=null)q.FlyDir=RwSlerpDir(q.FlyDir,new Vector2(0,-1),RwInv(RwInsectWaterLevel(at,q.Pos)-100,RwInsectWaterLevel(at,q.Pos),q.Pos.Y)*.5f);q.FlyDir=RwNorm(q.FlyDir,Vector2.UnitY);q.Vel+=q.FlyDir*Lerp(.8f,1.1f,q.Stressed)+RandomUnit(ref q.Rng)*(Next01(ref q.Rng)*.1f);}q.Rot=RwSlerpDir(q.Rot,RwNorm(-q.Vel-q.FlyDir,q.Rot),.2f);if(q.Submerged)q.Vel*=.8f;else q.Vel.Y-=.9f;
            if(q.Segments!=null)for(int i=0;i<q.Segments.GetLength(0);i++){q.Segments[i,1]=q.Segments[i,0];q.Segments[i,0]+=q.Segments[i,2];if(RwInsectSubmerged(at,q.Segments[i,0]))q.Segments[i,2]*=.8f;else q.Segments[i,2].Y-=.9f;Vector2 target=i==0?q.Pos:q.Segments[i-1,0];Vector2 d=RwNorm(target-q.Segments[i,0],Vector2.UnitY);float dist=Vector2.Distance(q.Segments[i,0],target);Vector2 correction=d*((4-dist)*.5f);if(i==0){q.Pos+=correction;q.Vel+=correction;}else{q.Segments[i-1,0]+=correction;q.Segments[i-1,2]+=correction;}q.Segments[i,0]-=correction;q.Segments[i,2]-=correction;if(i>0)q.Segments[i-1,2]+=d*Lerp(.8f,1.2f,q.Stressed);else q.Vel+=d*Lerp(.8f,1.2f,q.Stressed);}
        }
        else if(t.Equals("Wasp",StringComparison.OrdinalIgnoreCase))
        {
            if(q.SitPos.HasValue){q.Pos=q.SitPos.Value;q.Vel=Vector2.Zero;q.WingsOut=Math.Max(0,q.WingsOut-1f/Lerp(10,200,Next01(ref q.Rng)));if(Next01(ref q.Rng)<.008333334f)RwTakeOff(q);}else{q.Vel.Y+=.7f;q.Vel*=.8f;q.BigFlyDir=RwNorm(q.BigFlyDir+RandomUnit(ref q.Rng)*(Next01(ref q.Rng)*.1f),q.BigFlyDir);q.FlyDir+=RandomUnit(ref q.Rng)*(Next01(ref q.Rng)*.6f)+q.BigFlyDir*(2*Next01(ref q.Rng));if(q.Pos.X<0)q.FlyDir.X+=Next01(ref q.Rng)*.05f;else if(q.Pos.X>RainWorldRoomSpace.RuntimeWidth(doc)*20)q.FlyDir.X-=Next01(ref q.Rng)*.05f;if(q.Pos.Y<0)q.FlyDir.Y+=Next01(ref q.Rng)*.05f;else if(q.Pos.Y>RainWorldRoomSpace.RuntimeHeight(doc)*20)q.FlyDir.Y-=Next01(ref q.Rng)*.05f;q.FlyDir=RwNorm(q.FlyDir,q.BigFlyDir);q.Vel+=q.FlyDir*1.8f;q.BigFlyDir+=q.Vel*.02f;q.Rot=RwSlerpDir(q.Rot,RwNorm(-q.Vel-q.FlyDir+new Vector2(0,-1),q.Rot),.3f);q.WingsOut=1;}if(!q.SitPos.HasValue)q.Vel.Y-=.8f;if(q.Submerged){q.Vel*=.8f;q.Rot=RwSlerpDir(q.Rot,RandomUnit(ref q.Rng),.5f);}
        }
        else if(t.Equals("Moth",StringComparison.OrdinalIgnoreCase))
        {
            if(q.SitPos.HasValue){q.Pos=q.SitPos.Value;q.Vel=Vector2.Zero;q.WingsOut=Math.Max(0,q.WingsOut-1f/Lerp(20,40,Next01(ref q.Rng)));q.Flap=q.Flap!=1?Math.Min(1,q.Flap+1f/(5-2*q.WingsOut)):0;if(q.SitStill>0)q.SitStill--;else if(Next01(ref q.Rng)<.016666668f)RwTakeOff(q);}else{q.Vel.Y+=.4f;q.Vel*=.82f;q.FlyDir+=RandomUnit(ref q.Rng)*(Next01(ref q.Rng)*.6f);if(RwOutOfBounds(q))q.FlyDir+=RwNorm(q.SwarmCenter-q.Pos,Vector2.Zero)*(Next01(ref q.Rng)*.075f);else{if(q.Pos.X<0)q.FlyDir.X+=Next01(ref q.Rng)*.05f;else if(q.Pos.X>RainWorldRoomSpace.RuntimeWidth(doc)*20)q.FlyDir.X-=Next01(ref q.Rng)*.05f;if(q.Pos.Y<0)q.FlyDir.Y+=Next01(ref q.Rng)*.05f;else if(q.Pos.Y>RainWorldRoomSpace.RuntimeHeight(doc)*20)q.FlyDir.Y-=Next01(ref q.Rng)*.05f;}q.FlyDir=RwNorm(q.FlyDir,q.Rot);q.Vel+=q.FlyDir*.5f+RandomUnit(ref q.Rng)*(.5f*Next01(ref q.Rng));q.Rot=RwSlerpDir(q.Rot,RwNorm(-q.Vel-q.FlyDir+new Vector2(0,-8),q.Rot),.2f);q.WingsOut=1;if(q.Flap==1){q.Flap=0;q.Vel.Y+=2.4f;q.Rot=RwSlerpDir(q.Rot,new Vector2(0,-1),.5f);}else q.Flap=Math.Min(1,q.Flap+.333333343f);}if(!q.SitPos.HasValue)q.Vel.Y-=.8f;if(q.Submerged){q.Vel*=.8f;q.Rot=RwSlerpDir(q.Rot,RandomUnit(ref q.Rng),.5f);}
        }
    }

    private void RwStepSet(LevelDocument doc,RuntimeAtmosphereLayer at,RwInsectSet set)
    {
        double now=at?.RuntimeTime??0;if(set.LastTime<0)set.LastTime=now;set.Carry+=Math.Clamp(now-set.LastTime,0,.25)*40.0;set.LastTime=now;int steps=Math.Min(10,(int)set.Carry);set.Carry-=steps;for(int s=0;s<steps;s++)for(int i=0;i<set.Members.Count;i++)RwStepInsect(doc,at,set.Members[i]);
    }

    private static Vector4 RwFog(byte[] pal){Vector4 c=PalettePixel(pal,1,7);c.W=1;return c;}
    private static Vector4 RwBlack(byte[] pal){Vector4 c=PalettePixel(pal,2,7);c.W=1;return c;}
    private static float RwPalDark(byte[] pal)=>Math.Clamp(1f-PalettePixel(pal,30,7).X,0f,1f);
    private static float RwFogAmount(byte[] pal)=>Math.Clamp(1f-PalettePixel(pal,9,7).X,0f,1f);

    private bool RwAntSpecificDepthVisible(Vector2 world,float dp,float cx,float cy,int W,int H)
    {
        // CPU mirror of Futile/SpecificDepth.shader for the tiny 2x4 Ant sprite. FSprite alpha
        // is only the depth key (1-dp); the shader outputs MainTex alpha after an exact 1/30
        // terrain-depth match. Sampling at the ant center is equivalent for this 1-pixel primitive.
        if(lastLevelPixels==null||lastLevelPixels.Length<W*H*4||W<=0||H<=0)return true;
        int x=Math.Clamp((int)MathF.Floor(world.X-cx),0,W-1),y=Math.Clamp((int)MathF.Floor(world.Y-cy),0,H-1);
        int o=(y*W+x)*4;byte b=lastLevelPixels[o],g=lastLevelPixels[o+1],r=lastLevelPixels[o+2];
        float terrain=(r==255&&g==255&&b==255)?1f:((r-1)%30)/30f;
        return MathF.Floor(dp*30f)==MathF.Floor(terrain*30f);
    }

    private bool RwDrawInsect(CommandList cl,LevelDocument doc,RwInsect q,float ts,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal,bool foregroundOnly)
    {
        bool ant=q.Type.Equals("Ant",StringComparison.OrdinalIgnoreCase);
        bool fire=q.Type.Equals("FireFly",StringComparison.OrdinalIgnoreCase);
        if(foregroundOnly&&!ant&&!fire)return false;
        if(!foregroundOnly&&ant)return false;
        Vector2 p=Vector2.Lerp(q.LastPos,q.Pos,ts);
        if(foregroundOnly&&fire)
        {
            float fireDark=RwPalDark(pal);if(fireDark<=0)return false;Vector4 c=new(1,q.Hue,0,1);float ss=MathF.Sin(q.Sin*MathF.PI*2);RenderExplicitLight(cl,p,60+20*ss,c,.15f-.1f*ss,cx,cy,W,H,false);return true;
        }
        Vector4 black=RwBlack(pal),fog=RwFog(pal);float dark=RwPalDark(pal),ing=0f;bool drew=false;string t=q.Type;
        void Sprite(string name,Vector2 pos,float sx,float sy,float rot,Vector4 col,float ax=.5f,float ay=.5f){drew|=DrawFutileSprite(cl,name,pos,sx,sy,rot,col,ax,ay,cx,cy,W,H);}
        if(t.Equals("StandardFly",StringComparison.OrdinalIgnoreCase)||t.Equals("FireFly",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 a=Vector2.Lerp(q.LastLastPos,q.LastPos,ts),b=p;float rot=RwVecToDeg(b-a);float sy=Math.Max(2,2+1.1f*Vector2.Distance(a,b));Vector4 c=t.Equals("FireFly",StringComparison.OrdinalIgnoreCase)?new Vector4(1,q.Hue,0,1):black;Sprite("pixel",p,2,sy,rot,c,.5f,0);
        }
        else if(t.Equals("TinyDragonFly",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 d=RwSlerpDir(q.LastDir,q.Dir,ts);float f=MathF.Pow(RwInv(.6f,1,Vector2.Dot(d,DegVec(47))),2)*MathF.Sqrt(Next01(ref q.Rng));bool si=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"").StartsWith("SI_",StringComparison.OrdinalIgnoreCase);Vector4 body=si?Lerp(Hsl(Lerp(.6f,.7f,q.Hue),1,.3f+.4f*f),black,.3f*(1-f)+.5f*dark):Lerp(Hsl(Lerp(.35f,.45f,q.Hue),.8f+.2f*MathF.Pow(f,.3f),.5f+.4f*f),black,.2f*(1-f)+.5f*dark);Sprite("pixel",p,2,7,RwVecToDeg(d),body,.5f,.2f);Vector4 wing=Lerp(Lerp(Vector4.One,fog,.5f),black,.5f*dark);for(int i=0;i<2;i++)Sprite("pixel",p,1,5,Lerp(-30,30,Next01(ref q.Rng))+(i==0?-90:90),wing,.5f,-.5f);
        }
        else if(t.Equals("RedSwarmer",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 d=RwSlerpDir(q.LastDir,q.Dir,ts);float rot=RwVecToDeg(d);Vector4 core=Lerp(Hsl(Lerp(.005f,.03f,q.Hue),1,.5f),black,.1f+.6f*dark),star=Lerp(Hsl(Lerp(.005f,.03f,q.Hue),1,.6f),black,.4f*dark),wing=Lerp(Lerp(Hsl(Lerp(.01f,.03f,q.Hue)+.02f,1,.6f),fog,.4f),black,.5f*dark);Sprite("Circle20",p,.15f,.3f,rot,core,.5f,.3f);Sprite("pixel",p,1,11,rot,core,.5f,0);Sprite("tinyStar",p+new Vector2(d.X*2f-.5f,d.X*2f+.5f),1,1,0,star,.5f,.5f);for(int i=0;i<2;i++)Sprite("pixel",p,1,4,MathF.Pow(Next01(ref q.Rng),.5f)*40*(Next01(ref q.Rng)<.5f?-1:1)+(i==0?-90:90),wing,.5f,-1.2f);
        }
        else if(t.Equals("RockFlea",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 rotv=RwSlerpDir(q.LastRot,q.Rot,ts);float rot=RwVecToDeg(rotv),bm=Lerp(q.LastBodyMove,q.BodyMove,ts);Vector4 c=Lerp(black,PalettePixel(pal,6,2),q.ColorFac);c.W=1;Sprite("Circle20",p,4.5f*q.Size/20f,(6+bm*3)*q.Size/20f,rot,c,.5f,.2f);for(int i=0;i<2;i++){Vector2 lv=RwSlerpDir(q.Legs[i,1],q.Legs[i,0],ts);Vector2 lp=p+RwPerp(lv)*(i==0?-1:1)*2*q.Size;Sprite("pixel",lp,1,(q.Submerged?7:5)*q.Size,RwVecToDeg(lv),c,.5f,0);}
        }
        else if(t.Equals("Ant",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 v=p-new Vector2(cx,cy),depthPoint=new(W/2f,H*.6666667f);float d=q.Dp*30f;d*=-.025f;v-=depthPoint;d=(10-d)*.1f;v/=d;v+=depthPoint;Vector2 world=v+new Vector2(cx,cy);if(!RwAntSpecificDepthVisible(world,q.Dp,cx,cy,W,H))return false;Vector2 dir=RwSlerpDir(q.LastDir,q.Dir,ts);int px=(int)Math.Clamp(30*q.Dp,0,31);Vector4 col=Lerp(Lerp(PalettePixel(pal,px,2),black,.5f),fog,q.Dp*(.3f+.2f*RwFogAmount(pal)));col.W=1;Sprite("pixel",world,2,4,RwVecToDeg(dir),col,.5f,.5f);
        }
        else if(t.Equals("Beetle",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 rv=RwSlerpDir(q.LastRot,q.Rot,ts);float rot=RwVecToDeg(rv),f=MathF.Pow(Math.Max(0,Lerp(q.LastWingsOut,q.WingsOut,ts)),.6f);Sprite("Circle20",p,(3.5f-f*.5f)/20f,6f/20f,rot,black,.5f,.2f);Vector4 wing=Lerp(Vector4.One,fog,.5f+.5f*dark);for(int i=0;i<2;i++){float side=i==0?-1:1;Sprite("pixel",p,f,3,(45+Next01(ref q.Rng)*90*MathF.Pow(f,4))*f*side+rot,wing,.5f,-f);Sprite("pixel",p,1,5,Lerp(0,135,f)*side+rot,black,.5f,0);}
        }
        else if(t.Equals("WaterGlowworm",StringComparison.OrdinalIgnoreCase)&&q.Segments!=null)
        {
            int n=q.Segments.GetLength(0);for(int i=0;i<n+1;i++){float n2=MathF.Sin((Lerp(q.LastBreath,q.Breath,ts)+.04f*i)*MathF.PI*2),tt=.5f+.5f*MathF.Sin((Lerp(q.LastBreath,q.Breath,ts)+.1f*i)*7*MathF.PI);Vector2 sp=i==0?p:Vector2.Lerp(q.Segments[i-1,1],q.Segments[i-1,0],ts);Vector2 v=i==0?-RwSlerpDir(q.LastRot,q.Rot,ts):i==1?RwNorm(p-sp,Vector2.UnitY):RwNorm(Vector2.Lerp(q.Segments[i-2,1],q.Segments[i-2,0],ts)-sp,Vector2.UnitY);float fac=Lerp(1,.5f,RwSCurve(i/(float)Math.Max(1,n),1.2f));Sprite("Circle20",sp,4*fac/20f,6.5f*fac/20f,RwVecToDeg(v),black,.5f,.3f);Sprite("Circle20",sp,3*fac*n2/20f,5.5f*fac*n2/20f,RwVecToDeg(v),new Vector4(0,.003921569f,0,1),.5f,.4f);for(int j=0;j<2;j++){Vector2 lp=sp-RwPerp(v)*2*fac*(j==0?-1:1);float rr=RwVecToDeg(v)+(Lerp(-20,70,tt)+Lerp(70,140,i/(float)Math.Max(1,n)))*(j==0?-1:1);float sy=Lerp(3.5f+i*2,3,MathF.Sin(RwInv(0,n,i)*MathF.PI))*fac;Sprite("pixel",lp,1,sy,rr,Vector4.One,.5f,0);}}
        }
        else if(t.Equals("Wasp",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 rv=RwSlerpDir(q.LastRot,q.Rot,ts),down=RwSlerpDir(rv,new Vector2(0,-1),.4f);float f=MathF.Pow(Math.Max(0,Lerp(q.LastWingsOut,q.WingsOut,ts)),.6f),bodyRot=RwVecToDeg(down);Vector4 body=Lerp(Hsl(Lerp(.35f,.4f,q.ColorFac),1,.07f),black,.2f+.8f*dark),wing=Lerp(Vector4.One,fog,.5f+.5f*dark);Sprite("Circle20",p,(3-f*.5f)/20f,5f/20f,bodyRot,body,.5f,-.2f);Sprite("Circle20",p,2.5f/20f,4f/20f,RwVecToDeg(rv),body,.5f,.7f);Sprite("pixel",p+down*4,1,5,RwVecToDeg(RwSlerpDir(rv,new Vector2(0,-1),.6f)),body,.5f,0);for(int i=0;i<2;i++)Sprite("pixel",p,1,5,(45+Next01(ref q.Rng)*90*MathF.Pow(f,4))*f*(i==0?-1:1)+RwVecToDeg(RwSlerpDir(rv,new Vector2(0,1),.8f*f)),wing,.5f,-.5f*f);
        }
        else if(t.Equals("Moth",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 rv=RwSlerpDir(q.LastRot,q.Rot,ts);float f=MathF.Pow(Math.Max(0,Lerp(q.LastWingsOut,q.WingsOut,ts)),.6f),fl=RwSCurve(Lerp(q.LastFlap,q.Flap,ts),.6f),rot=RwVecToDeg(rv);Vector4 c=Lerp(Lerp(PalettePixel(pal,(int)Lerp(14,20,q.ColorFac),2),Vector4.One,.85f),fog,.1f*RwFogAmount(pal)+.75f*dark);c.W=1;Sprite("Circle20",p,(2.5f-f*.5f)/20f,5f/20f,rot,c,.5f,.2f);for(int i=0;i<2;i++){Vector2 pp=p-rv*3+RwPerp(rv)*(i==0?-1:1)*1.6f;Sprite("pixel",pp,1,1,0,c,.5f,.5f);Sprite("pixel",p,f*1.2f,6,(30+fl*120*MathF.Pow(f,4))*f*(i==0?-1:1)+rot,c,.5f,-.1f);}
        }
        return drew;
    }

    private RwInsectSet RwBuildGroup(IntegratedDevToolsState.ObjectInstance o,LevelDocument doc,RuntimeAtmosphereLayer at)
    {
        string type=FieldString(o,"insectType","RockFlea");float density=Math.Clamp(FieldFloat(o,"density",.5f),0,1),rad=Math.Max(1,o.Handle.Length());string sig=type+":"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture)+":"+rad.ToString("R",CultureInfo.InvariantCulture)+":"+density.ToString("R",CultureInfo.InvariantCulture)+":"+(at?.Rain==true?1:0);
        if(!rwInsectGroups.TryGetValue(o,out var set)||set.Signature!=sig)
        {
            set=new RwInsectSet{Signature=sig,Type=type,Rng=StableStringHash("InsectGroup:"+sig)};if(at?.Rain!=true){int attempts=2+(int)(MathF.PI*Lerp(rad,150f,.5f)*2*(RwInsectDensity(type)*density)/50f);for(int i=0;i<attempts;i++){Vector2 p=o.Pos+RandomUnit(ref set.Rng)*(rad*Next01(ref set.Rng)+rad*.1f*MathF.Pow(Next01(ref set.Rng),3));if(WorldSolid(doc,p))continue;var q=RwCreateInsect(type,p,doc,at,ref set.Rng,o.Pos,rad,true);if(q!=null)set.Members.Add(q);}}rwInsectGroups[o]=set;
        }
        return set;
    }

    private bool RenderInsectGroupSource(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal,bool foreground)
    {
        var set=RwBuildGroup(o,doc,at);if(!foreground)RwStepSet(doc,at,set);float ts=Math.Clamp((float)set.Carry,0,1);bool any=false;foreach(var q in set.Members)any|=RwDrawInsect(cl,doc,q,ts,cx,cy,W,H,at,pal,foreground);RuntimeObjectLog.WriteOnceInterpolated("RENDER","InsectGroup",o.DataClass,o.Representation,$"0.3.316 InsectCoordinator.Swarm.Initiate + CosmeticInsect subclass runtime; type={set.Type}; members={set.Members.Count}; source containers: Ant=Foreground/SpecificDepth, FireFly LightSource=ForegroundLights, all other insect sprites=Midground");return any;
    }

    private RwInsectSet RwBuildEffect(string effect,IntegratedDevToolsState state,LevelDocument doc,RuntimeAtmosphereLayer at)
    {
        float amount=DecorEffectAmount(state,effect);string type=RwInsectTypeForEffect(effect);int tw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),th=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));string sig=(doc?.FilePath??"")+":"+effect+":"+amount.ToString("R",CultureInfo.InvariantCulture)+":"+tw+":"+th+":"+(at?.Rain==true?1:0);
        if(!rwInsectEffects.TryGetValue(effect,out var set)||set.Signature!=sig)
        {
            set=new RwInsectSet{Signature=sig,Type=type,Rng=StableStringHash("InsectEffect:"+sig)};if(amount>0&&at?.Rain!=true){int attempts=(int)(tw*th*amount*RwInsectDensity(type)/50f)+1;for(int i=0;i<attempts;i++){Vector2 p=new(Next01(ref set.Rng)*tw*20f,Next01(ref set.Rng)*th*20f);if(WorldSolid(doc,p)||!RwEffectSpawnChance(type,doc,at,p,.5f,ref set.Rng))continue;var q=RwCreateInsect(type,p,doc,at,ref set.Rng,Vector2.Zero,0,false);if(q!=null)set.Members.Add(q);}}rwInsectEffects[effect]=set;
        }
        return set;
    }

    private bool RenderRoomInsectEffectsSource(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal,bool foreground)
    {
        bool any=false;foreach(string effect in RwInsectEffectNames){if(!DecorEffectPresent(state,effect))continue;var set=RwBuildEffect(effect,state,doc,at);if(!foreground)RwStepSet(doc,at,set);float ts=Math.Clamp((float)set.Carry,0,1);foreach(var q in set.Members)any|=RwDrawInsect(cl,doc,q,ts,cx,cy,W,H,at,pal,foreground);RuntimeObjectLog.WriteOnceInterpolated("RENDER",effect,"RoomEffect","InsectCoordinator.NowViewed",$"0.3.316 source runtime: RoomEffect->{set.Type}, attempts=floor(TileW*TileH*Amount*SpeciesDensity/50)+1, EffectSpawnChance(.5), TileLegal/CreateInsect dependencies, 40 Hz subclass update; live={set.Members.Count}");}return any;
    }
}
