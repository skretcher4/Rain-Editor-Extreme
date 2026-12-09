using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal sealed class RainWorldTentacleChain
{
    public Vector2[] Pos=Array.Empty<Vector2>();
    public Vector2[] Last=Array.Empty<Vector2>();
    public Vector2[] Vel=Array.Empty<Vector2>();
    public Vector2[] Noise=Array.Empty<Vector2>();
    public float Scale=1f;
}

internal sealed class RainWorldPlacedCreatureVanillaState
{
    public string Kind="";
    public readonly List<RainWorldTentacleChain> Tentacles=new();
    public Vector2 Rotation=Vector2.UnitY,LastRotation=Vector2.UnitY;
    public Vector2 LookDir,LastLookDir,LookPos,BodDir,HeadDir,LastHeadDir;
    public float Wiggle;
    public float Swim,SwimCycle,FloatHeight=30f;
    public Vector2 SwimDir=Vector2.UnitX;
    public int HopDir=1,MoveCounter=-120;
    public float DeadColor,LastDeadColor,EyeOpen=1f,LastEyeOpen=1f,PupSize=1f,LastPupSize=1f,PupGetToSize=1f,Camo,CamoGetTo;
    public int Blink;
    public float[] HeadFlaps=new float[6]; // side * 3 + current/last/target
    public float LaserActive,LastLaserActive,Flash,LastFlash;
    public int SignalCounter,CallingMode;
    public Vector4 LaserColor=new(1f,.9f,0f,1f),LastLaserColor=new(1f,.9f,0f,1f);
    public Vector4 SkinColor,SecondColor,EyeColor;
    public Vector2[] Scales=Array.Empty<Vector2>();
    public float HoodPulse,HoodSwayingPulse,OralArmSway;
    public float[] MouthBeads=Array.Empty<float>();
    public Vector2[] OralArmOffsets=Array.Empty<Vector2>();
    public float[] OralArmScaleX=Array.Empty<float>(),OralArmScaleY=Array.Empty<float>(),OralArmRot=Array.Empty<float>();
    public Vector2 DriftPos;
    public float InkLeft=1f;
    public float JellyTentaclesWithdrawn;
    public bool BigJellyStarted,BigJellyGoHome;
    public float BigJellyDriftCounter,BigJellyDriftMax;
}

internal sealed partial class RainWorldCreatureRuntime
{
    private static float PVLerp(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
    private static Vector2 PVNorm(Vector2 v){float l=v.Length();return l>.00001f?v/l:Vector2.Zero;}
    private static Vector2 PVRandUnit(Random r){double a=r.NextDouble()*Math.PI*2;return new Vector2((float)Math.Cos(a),(float)Math.Sin(a));}
    private static float PVLerpAndTick(float a,float b,float lerp,float tick)
    {
        a=PVLerp(a,b,lerp);if(a<b)return Math.Min(b,a+tick);if(a>b)return Math.Max(b,a-tick);return a;
    }
    private static Vector2 PVSlerp2(Vector2 a,Vector2 b,float t)
    {
        float la=a.Length(),lb=b.Length();if(la<.00001f)return b;if(lb<.00001f)return a;
        Vector2 na=a/la,nb=b/lb;float dot=Math.Clamp(Vector2.Dot(na,nb),-1f,1f),ang=MathF.Acos(dot);
        if(ang<.0001f)return PVNorm(Vector2.Lerp(na,nb,t))*PVLerp(la,lb,t);
        float s=MathF.Sin(ang);Vector2 n=(MathF.Sin((1-t)*ang)/s)*na+(MathF.Sin(t*ang)/s)*nb;return n*PVLerp(la,lb,t);
    }
    private static Vector4 PVHsl(float h,float s,float l)
    {
        h-=MathF.Floor(h);s=Math.Clamp(s,0f,1f);l=Math.Clamp(l,0f,1f);if(s<=.00001f)return new Vector4(l,l,l,1);
        float q=l<.5f?l*(1+s):l+s-l*s,p=2*l-q;float H(float t){t-=MathF.Floor(t);if(t<1f/6f)return p+(q-p)*6*t;if(t<.5f)return q;if(t<2f/3f)return p+(q-p)*(2f/3f-t)*6;return p;}return new Vector4(H(h+1f/3f),H(h),H(h-1f/3f),1);
    }

    private RainWorldCreatureInstance SpawnPlacedVanillaCreature(IntegratedDevToolsState.ObjectInstance source)
    {
        string type=source.Type;string template=type switch{"Hazer"=>"Hazer","DeadHazer"=>"Hazer","JellyFish"=>"JellyFish","VultureGrub"=>"VultureGrub","BigJellyFish"=>"BigJelly",_=>type};
        var t=RainWorldCreatureCatalog.Get(template);if(t==null){Status=$"Creature catalog is missing {template}";return null;}
        var c=new RainWorldCreatureInstance{Id=nextId++,Template=t,Seed=rng.Next(),Destination=source.Pos,Dead=type.StartsWith("Dead",StringComparison.OrdinalIgnoreCase),IsPlacedObjectSpawn=true,SourcePlacedObjectType=type,SourcePlacedObject=source,SourceSpawnPos=source.Pos,HasDestination=false,ManualDestination=false,Behavior=$"Vanilla placed {type} runtime"};
        BuildBody(c,source.Pos);ResetPlacedVanillaCreature(c,source);Creatures.Add(c);Status=$"Realized {type} #{c.Id} from PlacedObject";return c;
    }

    private static RainWorldTentacleChain PVChain(int n,Vector2 p,Random r,bool noise)
    {
        var q=new RainWorldTentacleChain{Pos=new Vector2[n],Last=new Vector2[n],Vel=new Vector2[n],Noise=new Vector2[n]};
        for(int i=0;i<n;i++){q.Pos[i]=q.Last[i]=p;if(noise)q.Noise[i]=PVRandUnit(r)*(float)r.NextDouble();}return q;
    }

    private void InitPlacedVanillaCreature(RainWorldCreatureInstance c,IntegratedDevToolsState.ObjectInstance source)
    {
        var s=new RainWorldPlacedCreatureVanillaState{Kind=source.Type,DeadColor=c.Dead?1f:0f,LastDeadColor=c.Dead?1f:0f};var r=new Random(c.Seed);c.PlacedVanilla=s;
        if(source.Type.Equals("Hazer",StringComparison.OrdinalIgnoreCase)||source.Type.Equals("DeadHazer",StringComparison.OrdinalIgnoreCase))
        {
            s.InkLeft=c.Dead?0f:1f;
            s.HopDir=r.NextDouble()<.5?-1:1;s.MoveCounter=-r.Next(120,2500);s.SwimDir=PVRandUnit(r);s.LookPos=source.Pos+new Vector2(80,30);
            float hue=(r.NextDouble()<.5?.348f:.56f)+PVLerp(-.03f,.03f,(float)r.NextDouble()),sat=.6f+(float)r.NextDouble()*.1f,light=.7f+(float)r.NextDouble()*.1f;
            s.SkinColor=PVHsl(hue,sat,light);float h2=hue+PVLerp(-.1f,.1f,(float)r.NextDouble()),s2=PVLerp(sat,1f,(float)r.NextDouble()),l2=light-(float)r.NextDouble()*.4f;s.SecondColor=PVHsl(h2,s2,l2);s.EyeColor=PVHsl((hue+h2)*.5f+.5f,1f,.4f+(float)r.NextDouble()*.1f);
            int count=r.NextDouble()<.5?r.Next(3,6):r.Next(2,7);
            for(int k=0;k<count;k++)
            {
                int n=Math.Max(2,(int)MathF.Round(PVLerp(34f/count*PVLerp(.7f,1.2f,(float)r.NextDouble()),8f,.2f)));
                var ch=PVChain(n,c.Chunks[1].Pos+new Vector2(0,5*k),r,true);s.Tentacles.Add(ch);
            }
            s.Scales=new Vector2[r.Next(4,14)];for(int i=0;i<s.Scales.Length;i++)s.Scales[i]=new Vector2((float)r.NextDouble(),(float)r.NextDouble());s.CamoGetTo=(float)r.NextDouble();
        }
        else if(source.Type.Equals("JellyFish",StringComparison.OrdinalIgnoreCase))
        {
            s.Rotation=s.LastRotation=Vector2.Zero;s.JellyTentaclesWithdrawn=0f;int count=r.Next(4,8);
            for(int k=0;k<count;k++)
            {
                var q=PVChain(r.Next(4,17),source.Pos,r,false);
                for(int i=0;i<q.Pos.Length;i++){Vector2 pp=source.Pos+PVRandUnit(r);q.Pos[i]=q.Last[i]=pp;q.Vel[i]=Vector2.Zero;}
                s.Tentacles.Add(q);
            }
        }
        else if(source.Type.Equals("VultureGrub",StringComparison.OrdinalIgnoreCase))
        {s.SignalCounter=0;s.CallingMode=0;s.DeadColor=0;s.LastDeadColor=0;}
        else if(source.Type.Equals("BigJellyFish",StringComparison.OrdinalIgnoreCase))
        {
            s.Rotation=s.LastRotation=Vector2.UnitY;s.DriftPos=source.Pos+source.Handle;s.BigJellyStarted=false;s.BigJellyGoHome=false;s.BigJellyDriftCounter=0f;s.BigJellyDriftMax=Vector2.Distance(source.Pos,s.DriftPos);
            int count=r.Next(16,21);
            for(int k=0;k<count;k++)
            {
                int n=r.Next(4,17);var ch=PVChain(n,c.Chunks[0].Pos,r,false);
                for(int i=0;i<ch.Pos.Length;i++){Vector2 pp=c.Chunks[0].Pos+PVRandUnit(r);ch.Pos[i]=ch.Last[i]=pp;ch.Vel[i]=Vector2.Zero;}
                ch.Scale=PVLerp(18,60,(n-4)/13f);s.Tentacles.Add(ch);
            }
            s.MouthBeads=new float[r.Next(17,23)];for(int i=0;i<s.MouthBeads.Length;i++){s.MouthBeads[i]=90f+((float)r.NextDouble()*16f-8f);if(r.NextDouble()<.5)s.MouthBeads[i]+=180f;}
            s.OralArmOffsets=new Vector2[r.Next(25,40)];s.OralArmScaleX=new float[s.OralArmOffsets.Length];s.OralArmScaleY=new float[s.OralArmOffsets.Length];s.OralArmRot=new float[s.OralArmOffsets.Length];
            for(int i=0;i<s.OralArmOffsets.Length;i++){float f=i/(float)s.OralArmOffsets.Length,max=96*f;s.OralArmOffsets[i]=new Vector2(PVLerp(-max,max,(float)r.NextDouble()),-60*(1-f));s.OralArmScaleX[i]=PVLerp(.75f,1f,(float)r.NextDouble());s.OralArmScaleY[i]=PVLerp(.45f,.9f,(float)r.NextDouble());s.OralArmRot[i]=180f;}
        }
    }

    private void ResetPlacedVanillaCreature(RainWorldCreatureInstance c,IntegratedDevToolsState.ObjectInstance source)
    {
        c.SourceSpawnPos=source.Pos;c.SourcePlacedObject=source;c.Destination=source.Pos;c.Path.Clear();c.PathIndex=0;
        var placeRng=new Random(unchecked(c.Seed*1103515245+12345));
        for(int i=0;i<c.Chunks.Count;i++)
        {
            Vector2 pp=source.Pos;
            if(c.Template?.Family!="JellyFish")pp+=PVRandUnit(placeRng);
            c.Chunks[i].Pos=c.Chunks[i].LastPos=c.Chunks[i].LastLastPos=pp;c.Chunks[i].Vel=Vector2.Zero;
        }
        if(c.Template?.Family=="JellyFish"&&c.Chunks.Count>0)c.Chunks[0].Pos=c.Chunks[0].LastPos=c.Chunks[0].LastLastPos=source.Pos;
        InitPlacedVanillaCreature(c,source);
    }

    private void UpdatePlacedVanillaPrePhysics(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c.PlacedVanilla;if(s==null)return;
        if((s.Kind.Equals("Hazer",StringComparison.OrdinalIgnoreCase)||s.Kind.Equals("DeadHazer",StringComparison.OrdinalIgnoreCase))&&c.Chunks.Count>=3)
        {
            Vector2 d=c.Chunks[1].Pos-c.Chunks[2].Pos;float dist=d.Length(),force=1f-Math.Clamp((dist-3.5f)/4.5f,0f,1f);WeightedPush(c.Chunks[1],c.Chunks[2],PVNorm(d),force);
        }
        if(s.Kind.Equals("VultureGrub",StringComparison.OrdinalIgnoreCase)&&c.Chunks.Count>=3)
        {
            // VultureGrub.Update always performs this before Act/base behavior; generic hook already runs the same family push.
        }
    }

    private void UpdatePlacedVanillaPostPhysics(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c.PlacedVanilla;if(s==null)return;var r=new Random(unchecked(c.Seed*397+c.AgeTicks*7919));
        if(s.Kind.Equals("Hazer",StringComparison.OrdinalIgnoreCase)||s.Kind.Equals("DeadHazer",StringComparison.OrdinalIgnoreCase))UpdateHazerExact(c,s,doc,r);
        else if(s.Kind.Equals("JellyFish",StringComparison.OrdinalIgnoreCase))UpdateJellyExact(c,s,doc,r);
        else if(s.Kind.Equals("VultureGrub",StringComparison.OrdinalIgnoreCase))UpdateVultureGrubExact(c,s,doc,r);
        else if(s.Kind.Equals("BigJellyFish",StringComparison.OrdinalIgnoreCase))UpdateBigJellyExact(c,s,doc,r);
    }

    private void UpdateHazerExact(RainWorldCreatureInstance c,RainWorldPlacedCreatureVanillaState s,LevelDocument doc,Random r)
    {
        s.LastDeadColor=s.DeadColor;s.LastLookDir=s.LookDir;s.LastEyeOpen=s.EyeOpen;s.LastPupSize=s.PupSize;if(c.Dead)s.DeadColor=Math.Min(1,s.DeadColor+1f/154f);
        s.MoveCounter++;
        // Hazer.Act keys swimming off Submersion >= .8, not simply whether the center point is below water.
        bool anyWater=IsWater(c.MainChunk.Pos,doc),deepWater=c.MainChunk.Submersion>=.8f;
        if(!c.Dead)
        {
            if(!deepWater){s.Swim=Math.Max(0,s.Swim-1f/30f);if(anyWater)for(int k=0;k<c.Chunks.Count;k++)c.Chunks[k].Vel.Y-=.3f;if(s.MoveCounter>0&&s.MoveCounter%6==0){WeightedPush(c.Chunks[2],c.Chunks[1],new Vector2(s.HopDir,0),4f);c.Chunks[1].Vel+=new Vector2(-s.HopDir,0);c.Chunks[0].Vel+=new Vector2(s.HopDir*3,4);c.Chunks[2].Vel+=new Vector2(s.HopDir*3,4);if(s.MoveCounter>r.Next(30,400)){if(r.NextDouble()<1d/3)s.HopDir=-s.HopDir;s.MoveCounter=-r.Next(120,2500);}}}
            else if(s.MoveCounter>0){s.Swim=Math.Min(1,s.Swim+1f/30f);s.SwimCycle+=s.Swim/18f;s.SwimDir=PVNorm(s.SwimDir+PVRandUnit(r)*(float)r.NextDouble()*.1f);c.Chunks[2].Vel+=s.SwimDir;if(s.MoveCounter>r.Next(120,8000))s.MoveCounter=-r.Next(120,800);float waterBase=doc!=null&&doc.HasWater?doc.WaterLevel*20f:c.Chunks[2].Pos.Y;s.FloatHeight=Math.Max(30f,MathF.Abs(waterBase-c.Chunks[2].Pos.Y));}
            else{s.Swim=Math.Max(0,s.Swim-1f/130f);s.SwimCycle+=1f/160f;float waterY=doc!=null&&doc.HasWater?doc.WaterLevel*20f:c.Chunks[0].Pos.Y,targetY=waterY-s.FloatHeight+MathF.Sin(s.SwimCycle*MathF.PI*2)*10f;c.Chunks[1].Vel.Y+=.25f*(1-s.Swim);c.Chunks[0].Vel.Y-=Math.Clamp(c.Chunks[0].Pos.Y-targetY,-.6f,.6f)*(1-s.Swim);c.Chunks[2].Vel.Y-=.25f*(1-s.Swim);if(s.SwimDir.Y<.5f)s.SwimDir=PVNorm(s.SwimDir+new Vector2(0,.1f));}
            s.Blink--;if(s.Blink<-r.Next(80,1000)||(r.NextDouble()<.05&&s.Blink<0&&s.Blink>-10))s.Blink=r.Next(6,27);s.EyeOpen=PVLerpAndTick(s.EyeOpen,(s.Blink>=0||s.MoveCounter>=0&&s.Swim<=.5f)?0:1,.08f,.1f);s.PupSize=PVLerpAndTick(s.PupSize,s.PupGetToSize,.04f,1f/21f);if(r.NextDouble()<1d/41)s.PupGetToSize=r.NextDouble()<.5?1f:(float)r.NextDouble();
        }
        else{s.Swim=Math.Max(0,s.Swim-1f/30f);s.EyeOpen=PVLerpAndTick(s.EyeOpen,1,.08f,1f/30f);s.LookDir*=.9f;}
        if(!c.Dead&&r.NextDouble()<.14)s.LookPos=c.Center+PVRandUnit(r)*(float)r.NextDouble()*100;s.LookDir=Vector2.Lerp(s.LookDir,PVClampMagnitude((s.LookPos-c.Chunks[1].Pos)/60f,1f),.3f);
        Vector2 bodyVector=c.Chunks[1].Pos-c.Chunks[0].Pos;float bodyAim=MathF.Atan2(bodyVector.X,bodyVector.Y)*180f/MathF.PI;Vector2 a=PVNorm(bodyVector);
        for(int t=0;t<s.Tentacles.Count;t++)
        {
            var q=s.Tentacles[t];float ti=s.Tentacles.Count<=1?0:t/(float)(s.Tentacles.Count-1);float pulse=PVLerp(0,MathF.Sqrt(.5f+.5f*MathF.Sin(s.SwimCycle*MathF.PI*2)),s.Swim);float spread=s.Swim<=0?80f:PVLerp(20,160,pulse);float ang=(bodyAim+(-1+2*ti)*spread)*MathF.PI/180f;Vector2 b=new(MathF.Sin(ang),MathF.Cos(ang));
            float conSpread=s.Swim<=0?30f:PVLerp(10,70,pulse);float ca=(bodyAim+(-1+2*ti)*conSpread)*MathF.PI/180f;Vector2 conDir=new(MathF.Sin(ca),MathF.Cos(ca));Vector2 conPos=c.Chunks[1].Pos+a*4+conDir*4;
            for(int i=0;i<q.Pos.Length;i++){float f=i/(float)Math.Max(1,q.Pos.Length-1);q.Last[i]=q.Pos[i];q.Pos[i]+=q.Vel[i];q.Vel[i]*=1-.5f*f;q.Vel[i]+=PVSlerp2(a,b,MathF.Pow(f,1-.7f*s.Swim))*((2.5f+s.Swim)*MathF.Pow(1-f,1.5f));if(IsWater(q.Pos[i],doc)){q.Vel[i]*=.8f;q.Vel[i].Y+=.3f*f;}else q.Vel[i].Y-=.9f*c.Gravity*f;Vector2 nv=q.Noise[i];float ra=-bodyAim*MathF.PI/180f,rc=MathF.Cos(ra),rs=MathF.Sin(ra);q.Vel[i]+=new Vector2(rc*nv.X-rs*nv.Y,rs*nv.X+rc*nv.Y)*(1f+f);if(!c.Dead){if(r.NextDouble()<.025)q.Noise[i]=PVRandUnit(r)*(float)r.NextDouble();else if(i>0)q.Noise[i]=Vector2.Lerp(q.Noise[i],q.Noise[i-1],.1f);}float cc=(2+MathF.Sin(ti*MathF.PI)*3);if(i==0){Vector2 dd=conPos-q.Pos[i];float dist=dd.Length();Vector2 dir=PVNorm(dd);q.Pos[i]-=dir*(cc-dist);q.Vel[i]-=dir*(cc-dist);}else{Vector2 dd=q.Pos[i-1]-q.Pos[i];float dist=dd.Length();Vector2 dir=PVNorm(dd),v=dir*(cc-dist);q.Pos[i]-=v*.6f;q.Vel[i]-=v*.6f;q.Pos[i-1]+=v*.4f;q.Vel[i-1]+=v*.4f;}}
            for(int i=q.Pos.Length-1;i>=0;i--){float cc=2+MathF.Sin(ti*MathF.PI)*3;if(i==0){Vector2 dd=conPos-q.Pos[i];float dist=dd.Length();Vector2 dir=PVNorm(dd);q.Pos[i]-=dir*(cc-dist);q.Vel[i]-=dir*(cc-dist);}else{Vector2 dd=q.Pos[i-1]-q.Pos[i];float dist=dd.Length();Vector2 dir=PVNorm(dd),v=dir*(cc-dist);q.Pos[i]-=v*.6f;q.Pos[i-1]+=v*.4f;}}
        }
    }

    private void UpdateJellyExact(RainWorldCreatureInstance c,RainWorldPlacedCreatureVanillaState s,LevelDocument doc,Random r)
    {
        s.LastRotation=s.Rotation;float sub=c.MainChunk.Submersion;s.Rotation=PVNorm(s.Rotation-PCPerpRuntime(s.Rotation)*(.1f*c.MainChunk.Vel.X*(c.MainChunk.ContactPoint.Y<0?1f:.3f)));s.Rotation=PVSlerp2(s.Rotation,Vector2.UnitY,(1f-2f*MathF.Abs(.5f-sub))*.1f);if(c.MainChunk.ContactPoint.Y<0)c.MainChunk.Vel.X*=.8f;
        // JellyFish.Update: tentaclesWithdrawn is persistent state, not a direct submersion mapping.
        s.JellyTentaclesWithdrawn=PVLerpAndTick(s.JellyTentaclesWithdrawn,Math.Clamp((.5f-sub)/.5f,0f,1f),.1f,1f/60f);
        float withdrawn=PVLerp(10f,1f,s.JellyTentaclesWithdrawn);
        for(int rag=0;rag<s.Tentacles.Count;rag++)
        {
            var q=s.Tentacles[rag];for(int i=0;i<q.Pos.Length;i++){float t=i/(float)Math.Max(1,q.Pos.Length-1);q.Last[i]=q.Pos[i];q.Pos[i]+=q.Vel[i];q.Vel[i]-=s.Rotation*(Math.Clamp((4f-i)/4f,0f,1f)*.8f);if(IsWater(q.Pos[i],doc)){float mag=q.Vel[i].Length();float damp=PVLerp(1f,.5f,Math.Clamp((mag-1f)/9f,0f,1f));damp=MathF.Pow(damp,PVLerp(1.4f,.4f,t));q.Vel[i]*=damp;q.Vel[i]+=PVRandUnit(r)*.2f;}else{q.Vel[i]*=.999f;q.Vel[i].Y-=c.Gravity*.6f;}}
            for(int i=0;i<q.Pos.Length;i++){if(i==0){q.Pos[i]=c.MainChunk.Pos-s.Rotation*7f;q.Vel[i]=Vector2.Zero;}else{Vector2 dd=q.Pos[i]-q.Pos[i-1];float len=dd.Length();Vector2 corr=PVNorm(dd)*(withdrawn-len)*.5f;q.Pos[i]+=corr;q.Vel[i]+=corr;q.Pos[i-1]-=corr;q.Vel[i-1]-=corr;if(i>1){Vector2 bend=PVNorm(q.Pos[i]-q.Pos[i-2])*.2f;q.Vel[i]+=bend;q.Vel[i-2]-=bend;}}}
        }
    }

    private static Vector2 PCPerpRuntime(Vector2 v){v=PVNorm(v);return new Vector2(-v.Y,v.X);}

    private void UpdateVultureGrubExact(RainWorldCreatureInstance c,RainWorldPlacedCreatureVanillaState s,LevelDocument doc,Random r)
    {
        s.LastHeadDir=s.HeadDir;s.HeadDir*=.9f;s.LastDeadColor=s.DeadColor;if(c.Dead)s.DeadColor=Math.Min(1,s.DeadColor+1f/154f);
        if(!c.Dead)
        {
            if(s.SignalCounter>0)
            {
                s.LookDir=PVClampMagnitude(s.LookDir+PVRandUnit(r)*(float)r.NextDouble()*.15f+new Vector2(0,.25f*(float)r.NextDouble()),1f);if(c.Chunks[2].Pos.Y>c.Chunks[1].Pos.Y){c.Chunks[2].Vel.Y-=.5f;c.Chunks[1].Vel.Y+=.5f;c.Chunks[2].Vel+=PVRandUnit(r)*(float)r.NextDouble();c.Chunks[1].Vel+=PVRandUnit(r)*(float)r.NextDouble();}WeightedPush(c.Chunks[1],c.Chunks[0],PVNorm(s.LookDir),s.LookDir.Length());WeightedPush(c.Chunks[1],c.Chunks[2],PVNorm(s.LookDir),s.LookDir.Length());s.HeadDir=PVClampMagnitude(s.HeadDir+Vector2.UnitY*(float)r.NextDouble(),1f);
            }
            else
            {
                s.LookDir=PVClampMagnitude(s.LookDir+PVRandUnit(r)*(float)r.NextDouble()*.25f+new Vector2(0,.025f*c.Gravity*(float)r.NextDouble()*(float)r.NextDouble()),1f);s.BodDir=PVClampMagnitude(s.BodDir+PVRandUnit(r)*(float)r.NextDouble()*.25f,1f);WeightedPush(c.Chunks[1],c.Chunks[0],PVNorm(s.LookDir),s.LookDir.Length());WeightedPush(c.Chunks[1],c.Chunks[2],PVNorm(s.LookDir),s.LookDir.Length());c.Chunks[0].Vel+=s.BodDir*.2f;c.Chunks[1].Vel-=s.BodDir*.2f;c.Chunks[2].Vel-=s.BodDir*.2f;WeightedPush(c.Chunks[0],c.Chunks[1],PVNorm(s.BodDir),s.BodDir.Length());WeightedPush(c.Chunks[0],c.Chunks[2],PVNorm(s.BodDir),s.BodDir.Length());s.Wiggle=PVLerpAndTick(s.Wiggle,0,.05f,.025f);if(r.NextDouble()<1d/60)s.Wiggle=Math.Max(s.Wiggle,(float)r.NextDouble());if(s.Wiggle>0){c.Chunks[1].Vel+=PVRandUnit(r)*(float)r.NextDouble()*MathF.Pow(s.Wiggle,.1f)*5f;c.Chunks[2].Vel+=PVRandUnit(r)*(float)r.NextDouble()*MathF.Pow(s.Wiggle,.1f)*5f;}
            }
        }
        for(int k=0;k<2;k++){int b=k*3;s.HeadFlaps[b+1]=s.HeadFlaps[b];s.HeadFlaps[b]=PVLerpAndTick(s.HeadFlaps[b],s.HeadFlaps[b+2],.02f,.05f);if(!c.Dead&&r.NextDouble()<.1)s.HeadFlaps[b+2]=Math.Clamp(s.HeadFlaps[b+2]+PVLerp(-.5f,.5f,(float)r.NextDouble()),0,1);}s.LastLaserActive=s.LaserActive;s.LaserActive=PVLerpAndTick(s.LaserActive,s.SignalCounter>0&&!c.Dead?1:0,.05f,1f/20f);s.LastLaserColor=s.LaserColor;Vector4 target=s.CallingMode==1?new Vector4(0,1,.1f,1):s.CallingMode==-1?new Vector4(1,0,.1f,1):new Vector4(1,.9f,0,1);s.LaserColor=Vector4.Lerp(s.LaserColor,target,.3f);s.LastFlash=s.Flash;s.Flash=PVLerpAndTick(s.Flash,0,.02f,.025f);if(s.SignalCounter>0)s.SignalCounter--;
    }

    private static Vector2 PVClampMagnitude(Vector2 v,float max){float l=v.Length();return l>max&&l>.00001f?v/l*max:v;}

    private void UpdateBigJellyExact(RainWorldCreatureInstance c,RainWorldPlacedCreatureVanillaState s,LevelDocument doc,Random r)
    {
        s.LastRotation=s.Rotation;s.OralArmSway+=.05f;Vector2 start=c.SourceSpawnPos,drift=s.DriftPos==Vector2.Zero?start:s.DriftPos;
        if(!s.BigJellyStarted)
        {
            s.BigJellyStarted=true;s.BigJellyGoHome=false;s.BigJellyDriftCounter=0f;s.BigJellyDriftMax=Vector2.Distance(start,drift);
            c.Chunks[0].Pos=start;c.Chunks[1].Pos=start+new Vector2(0,-40f);c.Chunks[1].Vel=Vector2.Zero;
            c.Chunks[2].Pos=start+new Vector2(-20f,-10f);c.Chunks[2].Vel=Vector2.Zero;c.Chunks[3].Pos=start+new Vector2(20f,-10f);c.Chunks[3].Vel=Vector2.Zero;
        }
        c.Chunks[1].Vel+=new Vector2(0,-.28f);c.Chunks[0].Vel+=new Vector2(0,(c.Gravity*1.95000005f+1f)*.72f);c.Chunks[4].Vel=new Vector2(0,c.Gravity*3f*.72f);c.Chunks[5].Vel=new Vector2(0,c.Gravity*3f*.72f);c.Chunks[6].Vel=new Vector2(0,c.Gravity*3f*.72f);
        c.Chunks[4].Pos=PVMoveTowards(c.Chunks[4].Pos,c.Chunks[0].Pos+s.Rotation*40f,25f);Vector2 side=PCPerpRuntime(PVNorm((c.Chunks[0].Pos+s.Rotation)-c.Chunks[4].Pos));c.Chunks[5].Pos=PVMoveTowards(c.Chunks[4].Pos,c.Chunks[0].Pos-s.Rotation*20f-side*135f,25f);c.Chunks[6].Pos=PVMoveTowards(c.Chunks[4].Pos,c.Chunks[0].Pos-s.Rotation*20f+side*135f,25f);
        Vector2 active=s.BigJellyGoHome?drift:start;s.BigJellyDriftCounter++;if(s.BigJellyDriftCounter>s.BigJellyDriftMax*2f||Vector2.Distance(c.Chunks[0].Pos,active)>s.BigJellyDriftMax){s.BigJellyGoHome=!s.BigJellyGoHome;s.BigJellyDriftCounter=0f;}Vector2 goal=!s.BigJellyGoHome?drift:start;
        c.Chunks[2].Vel*=.2f;c.Chunks[3].Vel*=.2f;Vector2 move=PVNorm(goal-c.Chunks[0].Pos)/10f;float ay=Math.Clamp(MathF.Abs(move.Y*10),0f,1f);bool nearVertical=MathF.Abs(start.Y-drift.Y)<40f;if(nearVertical){s.HoodPulse+=.02f;s.HoodSwayingPulse=.5f+MathF.Sin(s.HoodPulse)*.5f;}if(move.Y<0){if(!nearVertical)s.HoodPulse=Math.Clamp(s.HoodPulse-.01f,.1f,1f);move.Y*=8f*ay;}if(move.Y>0){if(!nearVertical)s.HoodPulse=Math.Clamp(s.HoodPulse+.03f,.1f,1f);move.Y*=-7f*(1-ay);}c.Chunks[0].Vel+=move;s.HoodSwayingPulse=.1f+(nearVertical?s.HoodSwayingPulse:s.HoodPulse)*.9f;c.Chunks[1].Vel+=PVNorm(c.Chunks[0].Pos-c.Chunks[1].Pos)/5f;
        Vector2 hoodCenter=c.Chunks[0].Pos+PVNorm(c.Chunks[4].Pos-c.Chunks[0].Pos)*20f+PVNorm(c.Chunks[1].Pos-c.Chunks[0].Pos)*(130f*s.HoodSwayingPulse);Vector2 hoodSide=PCPerpRuntime(hoodCenter)*30f;c.Chunks[2].Pos=PVMoveTowards(c.Chunks[2].Pos,hoodCenter-hoodSide,29f);c.Chunks[3].Pos=PVMoveTowards(c.Chunks[3].Pos,hoodCenter+hoodSide,29f);
        // BigJellyFish.Update applies both Slerps.  The first is submersion-driven (anyTentaclePulled is false
        // in the standalone preview), then the second forces the authored upright tendency.
        float rotToUp=(1f-2f*MathF.Abs(.5f-c.Chunks[0].Submersion))*.1f;s.Rotation=PVSlerp2(s.Rotation,Vector2.UnitY,rotToUp);s.Rotation=PVSlerp2(s.Rotation,Vector2.UnitY,1f-MathF.Abs(s.Rotation.Y));if(c.Chunks[0].ContactPoint.Y<0)c.Chunks[0].Vel.X*=.8f;
        float gap=PVLerp(7.1f,2.4f,s.HoodSwayingPulse);Vector2 center=(c.Chunks[2].Pos+c.Chunks[3].Pos)*.5f;
        for(int rag=0;rag<s.Tentacles.Count;rag++)
        {
            var q=s.Tentacles[rag];float seg=q.Scale;
            for(int i=0;i<q.Pos.Length;i++){float t=i/(float)Math.Max(1,q.Pos.Length-1);q.Last[i]=q.Pos[i];q.Pos[i]+=q.Vel[i];q.Vel[i]-=s.Rotation*(Math.Clamp((4f-i)/4f,0f,1f)*.8f);if(IsWater(q.Pos[i],doc)){float mag=q.Vel[i].Length();float damp=PVLerp(1f,.5f,Math.Clamp((mag-1f)/9f,0f,1f));damp=MathF.Pow(damp,PVLerp(1.4f,.4f,t));q.Vel[i]*=damp;q.Vel[i]+=PVRandUnit(r)*.2f;}else{q.Vel[i]*=.999f;q.Vel[i].Y-=c.Gravity*.6f;}}
            for(int i=0;i<q.Pos.Length;i++){if(i>0){Vector2 dd=q.Pos[i]-q.Pos[i-1];float len=dd.Length();Vector2 corr=PVNorm(dd)*(seg-len)*.5f;q.Pos[i]+=corr;q.Vel[i]+=corr;q.Pos[i-1]-=corr;q.Vel[i-1]-=corr;if(i>1){Vector2 bend=PVNorm(q.Pos[i]-q.Pos[i-2])*.2f;q.Vel[i]+=bend;q.Vel[i-2]-=bend;}}else{Vector2 attach=center+new Vector2(MathF.Sin(rag)*rag*gap,0);q.Pos[i]=attach;q.Vel[i]=Vector2.Zero;}}
        }
    }

    private static Vector2 PVMoveTowards(Vector2 a,Vector2 b,float max){Vector2 d=b-a;float l=d.Length();return l<=max||l<.00001f?b:a+d/l*max;}

}

internal static partial class Program
{
    private static Vector2 PCDir(Vector2 a,Vector2 b){Vector2 d=b-a;float l=d.Length();return l>.00001f?d/l:Vector2.UnitY;}
    private static Vector2 PCPerp(Vector2 v)=>new(-v.Y,v.X);
    private static Vector4 PCLerp(Vector4 a,Vector4 b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
    private static uint PCU32(Vector4 x){byte r=(byte)Math.Clamp((int)MathF.Round(x.X*255),0,255),g=(byte)Math.Clamp((int)MathF.Round(x.Y*255),0,255),b=(byte)Math.Clamp((int)MathF.Round(x.Z*255),0,255),a=(byte)Math.Clamp((int)MathF.Round(x.W*255),0,255);return (uint)(a<<24|b<<16|g<<8|r);}
    private static Vector2 PCBezier(Vector2 A,Vector2 cA,Vector2 B,Vector2 cB,float f){Vector2 m=Vector2.Lerp(cA,cB,f);cA=Vector2.Lerp(A,cA,f);cB=Vector2.Lerp(cB,B,f);cA=Vector2.Lerp(cA,m,f);cB=Vector2.Lerp(m,cB,f);return Vector2.Lerp(cA,cB,f);}
    private static Vector2 PCBez(Vector2 A,Vector2 B,Vector2 C,float f)=>f<.5f?PCBezier(A,(A+C)/2,C,C+PCDir(B,A)*Vector2.Distance(A,C)/4,f):PCBezier(C,C+PCDir(A,B)*Vector2.Distance(C,B)/2,B,(B+C)/2,f);
    private static Vector2 PCSlerpDir(Vector2 a,Vector2 b,float t)
    {
        float la=a.Length(),lb=b.Length();if(la<.00001f)return lb<.00001f?Vector2.UnitY:b/lb;if(lb<.00001f)return a/la;
        Vector2 na=a/la,nb=b/lb;float dot=Math.Clamp(Vector2.Dot(na,nb),-1f,1f),ang=MathF.Acos(dot);
        if(ang<.0001f)return PCDir(Vector2.Zero,Vector2.Lerp(na,nb,t));
        float sn=MathF.Sin(ang);return PCDir(Vector2.Zero,na*(MathF.Sin((1f-t)*ang)/sn)+nb*(MathF.Sin(t*ang)/sn));
    }
    private static float PCAimDeg(Vector2 a,Vector2 b){Vector2 d=b-a;return MathF.Atan2(d.X,d.Y)*180f/MathF.PI;}
    private static Vector2 PCDegToVec(float deg){float a=deg*MathF.PI/180f;return new Vector2(MathF.Sin(a),MathF.Cos(a));}
    private static float PCInvLerp(float a,float b,float x)=>Math.Clamp((x-a)/(b-a),0f,1f);
    private static void PCDrawLongMeshVertices(ImDrawListPtr dl,Vector2 canvasMin,Vector2[] verts,Func<int,uint> triangleColor)
    {
        if(verts==null||verts.Length<3)return;
        // Exact TriangleMesh.MakeLongMesh topology: consecutive triples.  This includes the four
        // bridge triangles between DrawSprites' four-vertex sections, so the body/tentacle is one
        // continuous mesh instead of detached quads.
        for(int t=0;t<verts.Length-2;t++)
        {
            uint col=triangleColor(t);
            dl.AddTriangleFilled(DevWorldToScreen(verts[t],canvasMin),DevWorldToScreen(verts[t+1],canvasMin),DevWorldToScreen(verts[t+2],canvasMin),col);
        }
    }
    private static void PCLongMesh(ImDrawListPtr dl,Vector2 canvasMin,Vector2 root,Vector2[] pts,Func<int,float> rad,Func<float,uint> color)
    {
        if(pts==null||pts.Length==0)return;
        Vector2[] verts=new Vector2[pts.Length*4];Vector2 prev=root;float previousRad=rad(-1);
        for(int i=0;i<pts.Length;i++)
        {
            Vector2 cur=pts[i],dir=PCDir(prev,cur),per=PCPerp(dir);float rr=rad(i),overlap=Vector2.Distance(prev,cur)/5f,join=(previousRad+rr)*.5f;
            verts[i*4]=prev-per*join+dir*overlap;verts[i*4+1]=prev+per*join+dir*overlap;
            verts[i*4+2]=cur-per*rr-dir*overlap;verts[i*4+3]=cur+per*rr-dir*overlap;prev=cur;previousRad=rr;
        }
        PCDrawLongMeshVertices(dl,canvasMin,verts,t=>color(Math.Clamp((t/4f)/Math.Max(1,pts.Length-1),0f,1f)));
    }
    private static void PCDrawVectorCircle(ImDrawListPtr dl,Vector2 canvasMin,Vector2 worldPos,float futileScale,uint color)
    {
        // Futile.CreateDefaultAtlases() creates Futile_White at 16x16. VectorCircle.shader turns
        // that quad into a disk, so the vanilla world-space radius is exactly 8 * FSprite.scale.
        float worldRadius=8f*futileScale;Vector2 c=DevWorldToScreen(worldPos,canvasMin),e=DevWorldToScreen(worldPos+new Vector2(worldRadius,0),canvasMin);
        dl.AddCircleFilled(c,Vector2.Distance(c,e),color,32);
    }

    private static void DrawPlacedVanillaCreature(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin)
    {
        var s=c.PlacedVanilla;if(s==null)return;if(s.Kind.Equals("Hazer",StringComparison.OrdinalIgnoreCase)||s.Kind.Equals("DeadHazer",StringComparison.OrdinalIgnoreCase))DrawHazerVanilla(dl,c,s,canvasMin);else if(s.Kind.Equals("JellyFish",StringComparison.OrdinalIgnoreCase))DrawJellyVanilla(dl,c,s,canvasMin);else if(s.Kind.Equals("VultureGrub",StringComparison.OrdinalIgnoreCase))DrawVultureGrubVanilla(dl,c,s,canvasMin);else if(s.Kind.Equals("BigJellyFish",StringComparison.OrdinalIgnoreCase))DrawBigJellyVanilla(dl,c,s,canvasMin);
    }

    private static void DrawHazerVanilla(ImDrawListPtr dl,RainWorldCreatureInstance c,RainWorldPlacedCreatureVanillaState s,Vector2 canvasMin)
    {
        if(c.Chunks.Count<3)return;float ts=creatureRuntime.RenderAlpha;
        // Hazer.ChunkInOrder: 0->chunk1, 1->chunk0, 2->chunk2.
        Vector2 p2=Vector2.Lerp(c.Chunks[1].LastPos,c.Chunks[1].Pos,ts),center=Vector2.Lerp(c.Chunks[0].LastPos,c.Chunks[0].Pos,ts),tail=Vector2.Lerp(c.Chunks[2].LastPos,c.Chunks[2].Pos,ts);
        Vector2 b1=p2+PCDir(center,p2)*5f,a1=b1,vector2_1=center,vector2_2=a1,vector2_3=tail,bodyDir=PCDir(vector2_3,vector2_2),v5=vector2_3+PCDir(vector2_1,vector2_3)*5f;
        Vector2 look=Vector2.Lerp(s.LastLookDir,s.LookDir,ts);float eye=PVLerpStatic(s.LastEyeOpen,s.EyeOpen,ts),pup=PVLerpStatic(s.LastPupSize,s.PupSize,ts),dead=PVLerpStatic(s.LastDeadColor,s.DeadColor,ts);

        Vector4 fog=new(.45f,.45f,.45f,1),black=new(.08f,.08f,.08f,1);if(rainWorldRuntimeRenderer!=null&&rainWorldRuntimeRenderer.TryGetCurrentRoomPalette(out var f,out var bl,out _)){fog=f;black=bl;}
        Vector4 bodyCol=PCLerp(PCLerp(s.SkinColor,fog,.2f+.1f*dead),black,.2f*dead);
        Vector4 second=PCLerp(s.SecondColor,black,.05f+.2f*dead);
        Vector4 tentEnd=PCLerp(second,black,.1f+.3f*dead);
        Vector4 closed=PCLerp(PCLerp(bodyCol,second,.8f),black,.3f);
        Vector4 scaleCol=PCLerp(PCLerp(bodyCol,black,.7f-.5f*dead),second,.6f);
        uint bodyU=PCU32(bodyCol);

        // HazerGraphics.MeshSprite: literal DrawSprites vertices + MakeLongMesh(6,false,false).
        Vector2[] mesh=new Vector2[24];Vector2 previous=b1;
        for(int index=0;index<6;index++)
        {
            float f2=index/5f,f3=(index+1)/5f;Vector2 a3=PCBez(vector2_2,v5,vector2_1,f2),b2=PCBez(vector2_2,v5,vector2_1,f3);
            Vector2 n=PCDir(a3,previous),per=PCPerp(n);float num2=Vector2.Distance(a3,previous)/5f,num3=Vector2.Distance(a3,b2)/5f;
            float num4=2f*f2+MathF.Sin(f2*MathF.PI)*PVLerpStatic(1f,3f,s.InkLeft),num5=num4;if(f2==0f)num4*=.5f;else if(f2==1f)num5*=.5f;
            mesh[index*4]=previous-per*num4-n*num2;mesh[index*4+1]=previous+per*num4-n*num2;mesh[index*4+2]=a3-per*num5+n*num3;mesh[index*4+3]=a3+per*num5+n*num3;previous=a3;
        }
        PCDrawLongMeshVertices(dl,canvasMin,mesh,_=>bodyU);

        Vector2 bodySpriteDir=PCSlerpDir(PCDir(v5,vector2_2),bodyDir,.5f);
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Circle20",vector2_2,bodySpriteDir,.45f,.6f,.5f,.5f,bodyU);

        float fEye=eye;Vector2 eyePos=vector2_2+bodyDir*1.5f,eyeDir=fEye==1f?Vector2.UnitY:bodyDir;
        DrawVanillaPixelQuad(dl,canvasMin,eyePos,bodyDir,1f,9f,.5f,.5f,PCU32(closed));
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Circle20",eyePos,eyeDir,PVLerpStatic(1f,7f,MathF.Sqrt(Math.Clamp(fEye,0f,1f)))/20f,.35f,.5f,.5f,PCU32(black));
        float num1=PVLerpStatic(1.2f,2.25f,pup)*MathF.Pow(Math.Max(0f,fEye),.75f);Vector2 pupil=eyePos+look*((3.5f-num1)*fEye);
        Vector4 pupilCol=PCLerp(s.EyeColor,new Vector4(.35f,.35f,.35f,1),dead);
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Circle20",pupil,Vector2.UnitY,num1*2f/20f,num1*2f/20f,.5f,.5f,PCU32(pupilCol));
        DrawVanillaPixelQuad(dl,canvasMin,pupil,Vector2.UnitY,1f,1f,.5f,.5f,PCU32(black));
        Vector4 hi=new(1,1,1,.5f*PCInvLerp(.5f,1f,fEye)*(1f-dead));DrawVanillaAtlasSpriteRotated(dl,canvasMin,"tinyStar",eyePos+new Vector2(-2f*fEye,2f*fEye),Vector2.UnitY,1,1,.5f,.5f,PCU32(hi));

        // ScaleSprite(s): exact path and offset around the body spline.
        for(int i=0;i<s.Scales.Length;i++)
        {
            float x=s.Scales[i].X,y=s.Scales[i].Y;Vector2 pathDir=PCDir(Vector2.Lerp(vector2_2,vector2_1,y),Vector2.Lerp(vector2_1,v5,y));
            Vector2 baseP=y<.5f?Vector2.Lerp(vector2_2,vector2_1,PCInvLerp(0,.5f,y)):Vector2.Lerp(vector2_1,v5,PCInvLerp(.5f,1f,y));
            Vector2 right=new(pathDir.Y,-pathDir.X);Vector2 sp=baseP+right*((2f*x-1f)*(2f+2f*s.InkLeft));
            DrawVanillaPixelQuad(dl,canvasMin,sp,pathDir,1.5f,3f,.5f,0f,PCU32(scaleCol));
        }

        // TentacleSprite(t): pointy MakeLongMesh and exact HazerGraphics widths/root.
        float aim=PCAimDeg(center,p2);
        for(int t=0;t<s.Tentacles.Count;t++)
        {
            var q=s.Tentacles[t];float ti=s.Tentacles.Count<=1?0:t/(float)(s.Tentacles.Count-1);
            float pulse=PVLerpStatic(0f,MathF.Sqrt(.5f+.5f*MathF.Sin(s.SwimCycle*MathF.PI*2f)),s.Swim);
            float spread=s.Swim<=0f?30f:PVLerpStatic(10f,70f,pulse);
            Vector2 conDir=PCDegToVec(aim+PVLerpStatic(-1f,1f,ti)*spread);
            Vector2 root=p2+PCDir(center,p2)*4f+conDir*4f;
            int n=q.Pos.Length;Vector2[] verts=new Vector2[n*4-1];Vector2 prev=root;float prevWidth=2f;
            for(int j=0;j<n;j++)
            {
                Vector2 cur=Vector2.Lerp(q.Last[j],q.Pos[j],ts),dir=PCDir(prev,cur),per=PCPerp(dir);float overlap=Vector2.Distance(cur,prev)/5f;
                float width=.5f+.6f*MathF.Pow(Math.Clamp(MathF.Sin(PCInvLerp(0f,5f,j)*MathF.PI),0f,1f),2f),join=(prevWidth+width)*.5f;
                if(j==0){verts[j*4]=prev-per*join;verts[j*4+1]=prev+per*join;}else{verts[j*4]=prev-per*join+dir*overlap;verts[j*4+1]=prev+per*join+dir*overlap;}
                verts[j*4+2]=cur-per*width-dir*overlap;if(j<n-1)verts[j*4+3]=cur+per*width-dir*overlap;prev=cur;prevWidth=width;
            }
            PCDrawLongMeshVertices(dl,canvasMin,verts,tri=>{float k=Math.Clamp((tri+1f)/Math.Max(1f,verts.Length-1f),0f,1f);return PCU32(PCLerp(bodyCol,tentEnd,k));});
        }
    }

    private static float PVLerpStatic(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);

    private static void DrawJellyVanilla(ImDrawListPtr dl,RainWorldCreatureInstance c,RainWorldPlacedCreatureVanillaState s,Vector2 canvasMin)
    {
        if(c.Chunks.Count<1)return;float ts=creatureRuntime.RenderAlpha;Vector2 pos=Vector2.Lerp(c.MainChunk.LastPos,c.MainChunk.Pos,ts),v=PCSlerpDir(s.LastRotation,s.Rotation,ts);
        Vector4 fog=new(.45f,.45f,.45f,1),black=new(.08f,.08f,.08f,1);if(rainWorldRuntimeRenderer!=null&&rainWorldRuntimeRenderer.TryGetCurrentRoomPalette(out var f,out var b,out _)){fog=f;black=b;}
        Vector4 purple=new(.6f,.3f,.6f,1),a1=PCLerp(fog,purple,.3f),a2=PCLerp(a1,Vector4.One,.5f),end=PCLerp(purple,black,.25f);
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"JellyFish0A",pos,v,1,1,.5f,.5f,PCU32(a2));DrawVanillaAtlasSpriteRotated(dl,canvasMin,"JellyFish0B",pos,v,1,1,.5f,.5f,PCU32(a1));
        Vector2 hi=pos+v*4f+PCDegToVec(-35f)*3f;DrawVanillaAtlasSpriteRotated(dl,canvasMin,"JetFishEyeA",hi,PCDir(hi,pos+v*9.5f),.45f,.8f,.5f,.5f,PCU32(a2));

        Vector2 attach=pos-v*7f;
        for(int t=0;t<s.Tentacles.Count;t++)
        {
            var q=s.Tentacles[t];int n=q.Pos.Length;Vector2[] verts=new Vector2[n*4];Vector2 prev=attach;float previousWidth=0f;
            for(int i=0;i<n;i++)
            {
                Vector2 cur=Vector2.Lerp(q.Last[i],q.Pos[i],ts),dir=PCDir(cur,prev),per=PCPerp(dir); // (a-b).normalized in JellyFish.DrawSprites
                float overlap=Vector2.Distance(prev,cur)/5f,width=.5f,join=(width+previousWidth)*.5f;
                verts[i*4]=prev-dir*overlap-per*join;verts[i*4+1]=prev-dir*overlap+per*join;
                verts[i*4+2]=cur+dir*overlap-per*width;verts[i*4+3]=cur+dir*overlap+per*width;prev=cur;previousWidth=width;
            }
            PCDrawLongMeshVertices(dl,canvasMin,verts,tri=>PCU32(PCLerp(a1,end,Math.Clamp(tri/(float)Math.Max(1,verts.Length-3),0f,1f))));
        }
    }

    private static void DrawVultureGrubVanilla(ImDrawListPtr dl,RainWorldCreatureInstance c,RainWorldPlacedCreatureVanillaState s,Vector2 canvasMin)
    {
        if(c.Chunks.Count<3)return;float ts=creatureRuntime.RenderAlpha;
        Vector2 p2=Vector2.Lerp(c.Chunks[1].LastPos,c.Chunks[1].Pos,ts),body=Vector2.Lerp(c.Chunks[0].LastPos,c.Chunks[0].Pos,ts),tail=Vector2.Lerp(c.Chunks[2].LastPos,c.Chunks[2].Pos,ts);
        Vector2 b1=p2+PCDir(body,p2)*5f,headPos=b1,B=tail+PCDir(body,tail)*5f;
        Vector2 baseHead=PCDir(b1,PCBez(b1,B,body,.1f)),hd=Vector2.Lerp(s.LastHeadDir,s.HeadDir,ts),hdn=PCDir(Vector2.Zero,hd);
        float map=PVLerpStatic(0f,.8f,Math.Clamp((Vector2.Dot(baseHead,-hdn)+1f),0f,1f));Vector2 head=PCDir(Vector2.Zero,Vector2.Lerp(baseHead,-hd,hd.Length()*map));

        Vector4 fog=new(.45f,.45f,.45f,1),black=new(.08f,.08f,.08f,1);float dark=.5f;if(rainWorldRuntimeRenderer!=null&&rainWorldRuntimeRenderer.TryGetCurrentRoomPalette(out var f,out var b,out var d)){fog=f;black=b;dark=d;}
        float dead=PVLerpStatic(s.LastDeadColor,s.DeadColor,ts);Vector4 yellow=new(1,1,0,1),bodyC=PCLerp(PCLerp(fog,yellow,PVLerpStatic(.4f,.3f,dead)),black,PVLerpStatic(dark*dark,1f,.5f*dead)),headC=PCLerp(fog,black,.7f+.3f*dark),eyeC=PCLerp(fog,black,.92f+.08f*dark);

        Vector2[] mesh=new Vector2[24];Vector2 previous=b1;
        for(int index=0;index<6;index++)
        {
            float f1=index/5f,f2=(index+1)/5f;Vector2 a3=PCBez(headPos,B,body,f1),b2=PCBez(headPos,B,body,f2),n=PCDir(a3,previous),per=PCPerp(n);
            float num3=Vector2.Distance(a3,previous)/5f,num4=Vector2.Distance(a3,b2)/5f,num5=2f+MathF.Sin(f1*MathF.PI),num6=num5;if(f1==0f)num5*=.5f;else if(f1==1f)num6*=.5f;
            mesh[index*4]=previous-per*num5-n*num3;mesh[index*4+1]=previous+per*num5-n*num3;mesh[index*4+2]=a3-per*num6+n*num4;mesh[index*4+3]=a3+per*num6+n*num4;previous=a3;
        }
        PCDrawLongMeshVertices(dl,canvasMin,mesh,_=>PCU32(bodyC));
        DrawVanillaPixelQuad(dl,canvasMin,headPos,head,5f,8f,.5f,.5f,PCU32(headC));
        Vector2 perHead=PCPerp(head);
        for(int k=0;k<2;k++)
        {
            float side=k==0?-1f:1f,flap=PVLerpStatic(s.HeadFlaps[k*3+1],s.HeadFlaps[k*3],ts);Vector2 fp=headPos+head*2f+perHead*(3f*side);
            Vector2 baseDir=PCDir(Vector2.Zero,head+perHead*side),flapDir=PCDegToVec(PCAimDeg(Vector2.Zero,baseDir)+PVLerpStatic(-30f,30f,flap));
            DrawVanillaPixelQuad(dl,canvasMin,fp,flapDir,2f,6f,.5f,.25f,PCU32(headC));
        }
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"tinyStar",headPos,Vector2.UnitY,1,1,.5f,.5f,PCU32(eyeC));
        float laser=PVLerpStatic(s.LastLaserActive,s.LaserActive,ts);if(laser>.01f){Vector4 lc=PCLerp(s.LastLaserColor,s.LaserColor,ts);Vector2 end=headPos-head*1200f,perp=PCPerp(head);uint lu=PCU32(new Vector4(lc.X,lc.Y,lc.Z,laser));dl.AddQuadFilled(DevWorldToScreen(headPos-head*4+perp*.5f,canvasMin),DevWorldToScreen(headPos-head*4-perp*.5f,canvasMin),DevWorldToScreen(end-perp*.5f,canvasMin),DevWorldToScreen(end+perp*.5f,canvasMin),lu);}
    }

    private static void DrawBigJellyVanilla(ImDrawListPtr dl,RainWorldCreatureInstance c,RainWorldPlacedCreatureVanillaState s,Vector2 canvasMin)
    {
        if(c.Chunks.Count<7)return;float ts=creatureRuntime.RenderAlpha;
        Vector2 p1=Vector2.Lerp(c.Chunks[5].LastPos,c.Chunks[5].Pos,ts),body=Vector2.Lerp(c.Chunks[0].LastPos,c.Chunks[0].Pos,ts),corePos=Vector2.Lerp(c.Chunks[1].LastPos,c.Chunks[1].Pos,ts);
        Vector2 v1=PCSlerpDir(s.LastRotation,s.Rotation,ts),perV1=PCPerp(v1);
        Vector2 left=Vector2.Lerp(c.Chunks[2].LastPos,c.Chunks[2].Pos,ts),right=Vector2.Lerp(c.Chunks[3].LastPos,c.Chunks[3].Pos,ts);
        float gap=PVLerpStatic(7.1f,2.4f,s.HoodSwayingPulse);Vector2 attach0=(left+right)*.5f;
        Vector2 mouthLeft=attach0+new Vector2(-s.Tentacles.Count*gap,0),mouthRight=attach0+new Vector2(s.Tentacles.Count*gap,0);

        Vector4 fog=new(.45f,.45f,.45f,1),black=new(.08f,.08f,.08f,1);float darkness=.5f;if(rainWorldRuntimeRenderer!=null&&rainWorldRuntimeRenderer.TryGetCurrentRoomPalette(out var f,out var b,out var d)){fog=f;black=b;darkness=d;}
        Vector4 jelly=new(.87f,.78f,.55f,1),coreC=new(.82f,.42f,.24f,1),coreDark=new(.64f,.14f,.09f,1);
        Vector4 a1=PCLerp(PCLerp(fog,jelly,.3f),black,darkness*darkness),a2=PCLerp(PCLerp(a1,Vector4.One,.5f),black,darkness*darkness),tentEnd=PCLerp(jelly,black,Math.Clamp(darkness,.1f,1f));

        // Mouth sprites (DangleFruit0A) first, and use their actual first/last positions as the core mesh's mouth edge.
        Vector2 b1=mouthLeft,b2=mouthRight;
        for(int i=0;i<s.MouthBeads.Length;i++)
        {
            float t=i/(float)Math.Max(1,s.MouthBeads.Length);Vector2 pos=perV1*-8f+v1*3f+Vector2.Lerp(mouthLeft,mouthRight,t);Vector2 beadPos=pos+new Vector2(0f,-5f);
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"DangleFruit0A",beadPos,PCDegToVec(s.MouthBeads[i]),1.34f,1.34f,.5f,.5f,PCU32(a1));
            if(i==0)b1=pos;if(i==s.MouthBeads.Length-1)b2=pos;
        }

        // CoreSpriteStart = MakeLongMesh(8,false,true), literal BigJellyFish.DrawSprites vertices.
        Vector2[] coreMesh=new Vector2[32];Vector2 cur=body,v2=PCDir(body,corePos),perCore=PCPerp(v2);float step=Vector2.Distance(body,corePos)/8f,waveDen=Vector2.Distance(body,corePos)/3.137254f,wave=0f;
        for(int index=0;index<8;index++)
        {
            Vector2 normalized1=PCDir(body,corePos),normalized2=PCDir(p1,body);
            // Assembly literally performs integer index/num1 here, therefore this is zero for 0..7.
            v2=Vector2.Lerp(normalized1,normalized2,index/8);
            Vector2 section=cur;float sn=waveDen>.00001f?MathF.Sin(wave/waveDen):0f;Vector2 width=perCore*(20f-10f*sn);
            if(index==0){coreMesh[0]=b1;coreMesh[1]=b2;coreMesh[2]=Vector2.Lerp(section-width,b1,.5f);coreMesh[3]=Vector2.Lerp(section+width,b2,.5f);}
            else{coreMesh[index*4]=section-width;coreMesh[index*4+1]=section+width;coreMesh[index*4+2]=section-width;coreMesh[index*4+3]=section+width;}
            wave+=step;cur=section+v2*step;
        }
        PCDrawLongMeshVertices(dl,canvasMin,coreMesh,tri=>PCU32(PCLerp(a1,coreC,Math.Clamp(tri/(float)Math.Max(1,coreMesh.Length-3),0f,1f))));

        // Core VectorCircle sprites: Futile_White is 16x16; scales are 2.5 and 1.92307687.
        PCDrawVectorCircle(dl,canvasMin,corePos,2.5f,PCU32(coreC));PCDrawVectorCircle(dl,canvasMin,corePos,1.92307687f,PCU32(coreDark));

        // BodySpriteStart+1..+3 VectorCircle sprites map to chunks 6,5,4 in DrawSprites().
        Vector2 ch6=Vector2.Lerp(c.Chunks[6].LastPos,c.Chunks[6].Pos,ts),ch5=Vector2.Lerp(c.Chunks[5].LastPos,c.Chunks[5].Pos,ts),ch4=Vector2.Lerp(c.Chunks[4].LastPos,c.Chunks[4].Pos,ts);
        // BigJellyFish.DrawSprites has an odd but real mapping: sprite +1 is positioned on chunk6
        // while retaining chunk4's scale; +2 uses chunk5; +3 is positioned on chunk4 with chunk6's scale.
        PCDrawVectorCircle(dl,canvasMin,ch6,c.Chunks[4].Rad/10f,PCU32(PCLerp(a2,coreDark,.2f)));
        PCDrawVectorCircle(dl,canvasMin,ch5,c.Chunks[5].Rad/10f,PCU32(PCLerp(a2,coreDark,.2f)));
        PCDrawVectorCircle(dl,canvasMin,ch4,c.Chunks[6].Rad/10f,PCU32(PCLerp(a2,coreDark,.3f)));

        // Two six-section hood meshes, both present in vanilla. 0.3.142 omitted them entirely.
        Vector2[] hoodBack=new Vector2[24],hoodFront=new Vector2[24];Vector2 hoodStart=body+v1*10f,hoodCur=hoodStart,hoodStepDir=v1*-1f;
        float hoodStep=Vector2.Distance(hoodStart,attach0)/6f,hoodWaveDen=Vector2.Distance(hoodStart,attach0)/3.137254f,hoodWave=0f;
        for(int index=0;index<6;index++)
        {
            float t=index/5f;Vector2 section=hoodCur,behind=hoodCur-v1*25f;float sn=hoodWaveDen>.00001f?MathF.Sin(hoodWave/hoodWaveDen):0f;
            Vector2 wide=perCore*(50f+20f*sn),inner=perCore*(10f+60f*sn);
            hoodBack[index*4]=Vector2.Lerp(behind-inner,b1,t);hoodBack[index*4+1]=Vector2.Lerp(behind+inner,b2,t);hoodBack[index*4+2]=hoodBack[index*4];hoodBack[index*4+3]=hoodBack[index*4+1];
            hoodFront[index*4]=Vector2.Lerp(section-wide,b1,t);hoodFront[index*4+1]=Vector2.Lerp(section+wide,b2,t);hoodFront[index*4+2]=hoodFront[index*4];hoodFront[index*4+3]=hoodFront[index*4+1];
            hoodWave+=hoodStep;hoodCur=section+hoodStepDir*hoodStep;
        }
        PCDrawLongMeshVertices(dl,canvasMin,hoodBack,tri=>PCU32(PCLerp(PCLerp(a2,coreDark,.3f),a1,Math.Clamp(tri/(float)Math.Max(1,hoodBack.Length-3),0f,1f))));
        PCDrawLongMeshVertices(dl,canvasMin,hoodFront,tri=>PCU32(PCLerp(PCLerp(a2,coreDark,.3f),a1,Math.Clamp(tri/(float)Math.Max(1,hoodFront.Length-3),0f,1f))));

        // BodySpriteStart+4 = MakeLongMesh(3,false,true), exact 12 vertices.
        Vector2[] connector=new Vector2[12];Vector2 v16=ch4+v1*c.Chunks[4].Rad/2f,v17=ch6,v18=ch5;
        connector[0]=body+v1*-15f+perV1*(c.Chunks[4].Rad*-.3f);connector[1]=body+v1*-15f+perV1*(c.Chunks[4].Rad*.3f);
        connector[2]=body+v1*-10f+perV1*(c.Chunks[4].Rad*-.45f);connector[3]=body+v1*-10f+perV1*(c.Chunks[4].Rad*.45f);
        connector[4]=body+v1*5f+PCPerp(v2)*PVLerpStatic(48f,55f,1f-s.HoodSwayingPulse);connector[5]=body+v1*5f+PCPerp(v2)*PVLerpStatic(-48f,-55f,1f-s.HoodSwayingPulse);
        connector[6]=v17+perV1*(c.Chunks[6].Rad*PVLerpStatic(-.8f,-.6f,1f-s.HoodSwayingPulse));connector[7]=v18+perV1*(c.Chunks[5].Rad*PVLerpStatic(.8f,.6f,1f-s.HoodSwayingPulse));
        connector[8]=v17+v1*c.Chunks[6].Rad/1.9f+perV1*(c.Chunks[5].Rad*-.4f);connector[9]=v18+v1*c.Chunks[5].Rad/1.9f+perV1*(c.Chunks[6].Rad*.4f);
        connector[10]=v16+perV1*(c.Chunks[4].Rad*-.5f);connector[11]=v16+perV1*(c.Chunks[4].Rad*.5f);
        PCDrawLongMeshVertices(dl,canvasMin,connector,tri=>PCU32(PCLerp(a2,PCLerp(a2,coreDark,.3f),Math.Clamp(tri/(float)Math.Max(1,connector.Length-3),0f,1f))));

        // Tentacle meshes: exact AttachPos and MakeLongMesh(n,false,true) vertices.
        for(int t=0;t<s.Tentacles.Count;t++)
        {
            var q=s.Tentacles[t];int n=q.Pos.Length;Vector2[] verts=new Vector2[n*4];Vector2 prev=attach0+new Vector2(MathF.Sin(t)*t*gap,0);float previousWidth=0f;
            for(int i=0;i<n;i++)
            {
                Vector2 curP=Vector2.Lerp(q.Last[i],q.Pos[i],ts);float width=PVLerpStatic(3f,.2f,i/(float)n);Vector2 delta=prev-curP,dir=PCDir(curP,prev),per=PCPerp(dir);float overlap=delta.Length()/5f,join=(width+previousWidth)*.5f;
                verts[i*4]=prev-dir*overlap-per*join;verts[i*4+1]=prev-dir*overlap+per*join;verts[i*4+2]=curP+dir*overlap-per*width;verts[i*4+3]=curP+dir*overlap+per*width;prev=curP;previousWidth=width;
            }
            PCDrawLongMeshVertices(dl,canvasMin,verts,tri=>PCU32(PCLerp(a1,tentEnd,Math.Clamp(tri/(float)Math.Max(1,verts.Length-3),0f,1f))));
        }

        // OralArm sprites are real atlas elements, not generated art.
        for(int i=0;i<s.OralArmOffsets.Length;i++)
        {
            float x=s.OralArmOffsets[i].X*(1f-s.HoodSwayingPulse),rot=180f+MathF.Sin(s.OralArmSway+x)*5f;
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"OralArm",body+new Vector2(x,0),PCDegToVec(rot),s.OralArmScaleX[i],s.OralArmScaleY[i],.5f,.05f,PCU32(PCLerp(a1,coreC,.4f)));
        }
    }
}
