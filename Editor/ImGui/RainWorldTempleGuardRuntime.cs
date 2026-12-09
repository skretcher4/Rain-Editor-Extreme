using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal sealed class RainWorldTempleGuardBead
{
    public Vector2 Pos,LastPos,Vel;
}

internal sealed class RainWorldTempleGuardArm
{
    public int Height,Side,Cut=-1,MoveHand;
    public bool Working;
    public Vector2 Pos,LastPos,Vel,HandMovement;
    public float Flip,LastFlip;
    public RainWorldTempleGuardBead[] Beads=Array.Empty<RainWorldTempleGuardBead>();
}

internal sealed class RainWorldTempleGuardRobe
{
    public float Alpha,BaseRad,ConRad=20f;
    public Vector2[] Pos=Array.Empty<Vector2>(),Last=Array.Empty<Vector2>(),Vel=Array.Empty<Vector2>();
    public float[] StretchedRad=Array.Empty<float>();
}

internal sealed class RainWorldTempleGuardHalo
{
    public int Circles=7,RingsActive=2;
    public float Activity,SlowRingsActive=2f,LastSlowRingsActive=2f;
    public Vector2 Pos,LastPos;
    public bool FirstUpdate=true,Deactivated;
    public float[] RadNow={0f,1f},RadLast={0f,1f},RadTarget={0f,1f};
    public float[,] Rotation=new float[7,2];
    public int[][] Glyphs=Array.Empty<int[]>();
    public float[][,] GlyphPositions=Array.Empty<float[,]>();
    public float[,] Lines=new float[40,4];
    public float[,] SmallCircles=new float[10,5];
}

internal sealed class RainWorldTempleGuardRuntimeState
{
    public Vector2 SpawnPosition,TelekineticPoint,TelekineticDir,DanglerMedPos,LastDanglerMedPos;
    public float Telekinesis,LastTelekinesis,Stress,EyeBlinking,LastEyeBlinking;
    public bool Moving,ArmsPos,TelekinesisActive,FloorSlam,FloorSlamDir,BowDown;
    public int ArmsPosCounter,FocusCreatureId=-1,TelekinArmSide,TelekinArmHeight,Patience,ThrowBackCounter;
    public readonly List<int> ProtectExitDistances=new();
    public RainWorldTempleGuardArm[,] Arms=new RainWorldTempleGuardArm[2,2];
    public RainWorldTempleGuardRobe[,] Robes=new RainWorldTempleGuardRobe[2,10];
    public RainWorldTempleGuardHalo Halo=new();
}

internal sealed partial class RainWorldCreatureRuntime
{
    private static Vector2 TGNorm(Vector2 v){float l=v.Length();return l>.0001f?v/l:Vector2.UnitY;}
    private static Vector2 TGPerp(Vector2 v)=>new(-v.Y,v.X);
    private static Vector2 TGClampMagnitude(Vector2 v,float max){float ls=v.LengthSquared();float mm=max*max;if(ls<=mm||ls<=1e-12f)return v;return v*(max/MathF.Sqrt(ls));}
    private static Vector2 TGSlerpDir(Vector2 a,Vector2 b,float t)
    {
        a=TGNorm(a);b=TGNorm(b);t=Math.Clamp(t,0f,1f);float dot=Math.Clamp(Vector2.Dot(a,b),-1f,1f);
        if(dot>.9995f)return TGNorm(Vector2.Lerp(a,b,t));
        if(dot<-.9995f){Vector2 p=TGPerp(a);float ang=MathF.PI*t;return TGNorm(a*MathF.Cos(ang)+p*MathF.Sin(ang));}
        float th=MathF.Acos(dot),sn=MathF.Sin(th);return TGNorm(a*(MathF.Sin((1f-t)*th)/sn)+b*(MathF.Sin(t*th)/sn));
    }
    private static float TGDistanceToLine(Vector2 v,Vector2 l2,Vector2 l1)
    {
        float dx=l2.X-l1.X,dy=l2.Y-l1.Y,den=MathF.Sqrt(dy*dy+dx*dx);
        if(den<1e-6f)return 0f;
        return (dy*v.X-dx*v.Y+l2.X*l1.Y-l2.Y*l1.X)/den;
    }
    private static float TGLerp(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
    private static float TGInv(float a,float b,float v)=>Math.Abs(b-a)<.0001f?0f:Math.Clamp((v-a)/(b-a),0f,1f);
    private static Vector2 TGRandomDir(Random r){float a=(float)(r.NextDouble()*Math.PI*2);return new(MathF.Cos(a),MathF.Sin(a));}

    private void InitializeTempleGuardState(RainWorldCreatureInstance c,Vector2 pos)
    {
        var s=new RainWorldTempleGuardRuntimeState{SpawnPosition=pos,TelekineticPoint=pos,TelekineticDir=Vector2.UnitX};
        var rr=new Random(c.Seed);
        s.ArmsPos=rr.NextDouble()<.5;s.ArmsPosCounter=rr.Next(50,1500);
        for(int h=0;h<2;h++)for(int side=0;side<2;side++)
        {
            var a=new RainWorldTempleGuardArm{Height=h,Side=side};int n=h==0?28:24;a.Beads=new RainWorldTempleGuardBead[n];
            if(rr.NextDouble()<1.0/30.0&&n>0)a.Cut=rr.Next(n);
            for(int i=0;i<n;i++)a.Beads[i]=new RainWorldTempleGuardBead{Pos=pos,LastPos=pos};
            s.Arms[h,side]=a;
        }
        for(int side=0;side<2;side++)for(int i=0;i<10;i++)
        {
            float q=i/9f;int n=rr.Next(14,25);float baseRad=TGLerp(3f,6f,MathF.Sin(q*MathF.PI));
            var robe=new RainWorldTempleGuardRobe{Alpha=.5f+(float)rr.NextDouble()*.4f,BaseRad=baseRad,ConRad=20f,Pos=new Vector2[n],Last=new Vector2[n],Vel=new Vector2[n],StretchedRad=new float[n]};
            for(int k=0;k<n;k++)robe.StretchedRad[k]=baseRad;s.Robes[side,i]=robe;
        }
        var halo=s.Halo;
        for(int i=0;i<halo.Circles;i++){float v=(float)rr.NextDouble();halo.Rotation[i,0]=halo.Rotation[i,1]=v;}
        halo.Glyphs=new int[4][];halo.GlyphPositions=new float[4][,];
        for(int ring=0;ring<4;ring++)
        {
            float rad=(ring*2+1)*20f;int n=Math.Max(1,(int)(2*MathF.PI*rad/15f));halo.Glyphs[ring]=new int[n];halo.GlyphPositions[ring]=new float[n,3];
            for(int g=0;g<n;g++)halo.Glyphs[ring][g]=rr.NextDouble()<1.0/30.0?-1:rr.Next(0,7);
        }
        for(int i=0;i<40;i++){halo.Lines[i,0]=halo.Lines[i,1]=(float)rr.NextDouble();halo.Lines[i,2]=rr.Next(0,3);halo.Lines[i,3]=TGLerp(-1,1,(float)rr.NextDouble());}
        for(int i=0;i<10;i++)
        {
            halo.SmallCircles[i,0]=halo.SmallCircles[i,1]=(float)rr.NextDouble();int max=rr.Next(0,6);halo.SmallCircles[i,2]=max<=0?0:rr.Next(0,max);halo.SmallCircles[i,3]=rr.Next((int)halo.SmallCircles[i,2]+1,7);halo.SmallCircles[i,4]=TGLerp(-1,1,(float)rr.NextDouble());
        }
        c.TempleGuard=s;ResetTempleGuardState(c,pos);
    }

    private void ResetTempleGuardState(RainWorldCreatureInstance c,Vector2 pos)
    {
        var s=c.TempleGuard;if(s==null)return;var rr=new Random(c.Seed);
        // TempleGuard constructor/authored body formation. Do not randomize the five chunks at spawn:
        // the complete 10-connection graph otherwise has to explode outward from one point and can
        // settle mirrored, which also makes the graphics anchors lag behind the body on first frames.
        Vector2[] authored={new(0,0),new(-15,10),new(15,10),new(15,-10),new(-15,-10)};
        for(int i=0;i<c.Chunks.Count;i++){Vector2 p=pos+(i<authored.Length?authored[i]:Vector2.Zero);var ch=c.Chunks[i];ch.Pos=ch.LastPos=ch.LastLastPos=p;ch.Vel=Vector2.Zero;ch.ContactPoint=Vector2.Zero;}
        s.SpawnPosition=pos;s.TelekineticPoint=pos;s.TelekineticDir=Vector2.UnitX;s.Telekinesis=0;s.LastTelekinesis=0;s.Stress=0;s.FocusCreatureId=-1;s.Moving=false;
        Vector2 stone=TempleGuardStoneDir(c,1f),armDir=stone;
        s.DanglerMedPos=s.LastDanglerMedPos=c.MainChunk.Pos+stone*20f;
        for(int h=0;h<2;h++)for(int side=0;side<2;side++)
        {
            var a=s.Arms[h,side];Vector2 conn=TempleGuardArmConnPos(c,s,a,armDir,1f);a.Pos=a.LastPos=conn;a.Vel=Vector2.Zero;
            for(int i=0;i<a.Beads.Length;i++){a.Beads[i].Pos=a.Beads[i].LastPos=conn;a.Beads[i].Vel=Vector2.Zero;}
        }
        for(int side=0;side<2;side++)for(int i=0;i<10;i++)
        {
            var r=s.Robes[side,i];Vector2 resetPoint=c.MainChunk.Pos+stone*9.5f;for(int k=0;k<r.Pos.Length;k++){resetPoint.Y-=r.ConRad;r.Pos[k]=r.Last[k]=resetPoint;r.Vel[k]=Vector2.Zero;if(k<r.StretchedRad.Length)r.StretchedRad[k]=r.BaseRad;}
        }
        s.Halo.Pos=s.Halo.LastPos=c.MainChunk.Pos-stone*200f;s.Halo.FirstUpdate=true;
        c.SourceSpawnPos=pos;c.Destination=pos;c.HasDestination=true;c.ManualDestination=false;c.Path.Clear();c.PathTypes.Clear();c.PathIndex=0;c.Behavior="TempleGuard idle / protect exit";
    }

    private static Vector2 TempleGuardStoneDir(RainWorldCreatureInstance c,float ts)
    {
        if(c?.Chunks==null||c.Chunks.Count<5)return Vector2.UnitY;
        Vector2 a=Vector2.Lerp(Vector2.Lerp(c.Chunks[1].LastPos,c.Chunks[1].Pos,ts),Vector2.Lerp(c.Chunks[2].LastPos,c.Chunks[2].Pos,ts),.5f);
        Vector2 b=Vector2.Lerp(Vector2.Lerp(c.Chunks[3].LastPos,c.Chunks[3].Pos,ts),Vector2.Lerp(c.Chunks[4].LastPos,c.Chunks[4].Pos,ts),.5f);
        return TGNorm(b-a);
    }

    private static Vector2 TempleGuardArmDir(RainWorldCreatureInstance c,RainWorldTempleGuardRuntimeState s,float ts)
    {
        Vector2 stone=TempleGuardStoneDir(c,ts);Vector2 med=Vector2.Lerp(s.LastDanglerMedPos,s.DanglerMedPos,ts);Vector2 d=TGNorm(med-c.MainChunk.Pos);
        // Vector3.Slerp(...,.6) for normalized 2-D directions.
        float dot=Math.Clamp(Vector2.Dot(stone,d),-1f,1f),ang=MathF.Acos(dot);if(ang<.001f)return TGNorm(Vector2.Lerp(stone,d,.6f));float sn=MathF.Sin(ang);return TGNorm(stone*(MathF.Sin(.4f*ang)/sn)+d*(MathF.Sin(.6f*ang)/sn));
    }

    private static Vector2 TempleGuardArmConnPos(RainWorldCreatureInstance c,RainWorldTempleGuardRuntimeState s,RainWorldTempleGuardArm a,Vector2 armDir,float ts)
    {
        Vector2 head=Vector2.Lerp(c.MainChunk.LastPos,c.MainChunk.Pos,ts);return head+armDir*(57f-a.Height*27f)+TGPerp(armDir)*((a.Height==0?22f:17f)*(a.Side==0?-1f:1f));
    }

    private void CheckTempleGuardFlip(RainWorldCreatureInstance c)
    {
        if(c?.TempleGuard==null||c.Chunks.Count<5)return;
        // TempleGuard.CheckFlip(), Assembly-CSharp 1.11.8, copied literally.
        // The vanilla method looks asymmetric: the attempted 1<->2 swap writes chunk 1 twice and
        // therefore leaves the upper pair unchanged; only chunks 3 and 4 are actually exchanged.
        Vector2 stone=TempleGuardStoneDir(c,1f);
        float signed=TGDistanceToLine(c.Chunks[1].Pos,c.Chunks[0].Pos,c.Chunks[0].Pos+stone);
        if(signed>=0f)return;

        Vector2 pos1=c.Chunks[1].Pos,vel1=c.Chunks[1].Vel,last1=c.Chunks[1].LastPos;
        c.Chunks[1].Pos=c.Chunks[2].Pos;c.Chunks[1].Vel=c.Chunks[2].Vel;c.Chunks[1].LastPos=c.Chunks[2].LastPos;
        c.Chunks[1].Pos=pos1;c.Chunks[1].Vel=vel1;c.Chunks[1].LastPos=last1;

        Vector2 pos3=c.Chunks[3].Pos,vel3=c.Chunks[3].Vel,last3=c.Chunks[3].LastPos;
        c.Chunks[3].Pos=c.Chunks[4].Pos;c.Chunks[3].Vel=c.Chunks[4].Vel;c.Chunks[3].LastPos=c.Chunks[4].LastPos;
        c.Chunks[4].Pos=pos3;c.Chunks[4].Vel=vel3;c.Chunks[4].LastPos=last3;
    }

    private void UpdateTempleGuard(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c.TempleGuard;if(s==null||c.MainChunk==null)return;
        // TempleGuard.Update(): AI + Act happen after Creature/base physics.
        RainWorldCreatureInstance focus=null;float best=float.MaxValue;
        foreach(var o in Creatures)
        {
            if(o==c||o.Dead||o.Template?.Type=="TempleGuard")continue;var rel=RainWorldCreatureCatalog.GetRelationship("TempleGuard",o.Template.Type);if(rel.Kind!=CreatureRelationshipKind.Uncomfortable)continue;
            float d=Vector2.Distance(c.MainChunk.Pos,o.MainChunk?.Pos??o.Center);if(d<best&&d<1000f){best=d;focus=o;}
        }
        s.FocusCreatureId=focus?.Id??-1;s.TelekinesisActive=false;s.BowDown=false;
        // TempleGuardAI bowDown: another realized guard above, within 100px, moving while this guard is not.
        foreach(var other in Creatures)
        {
            if(other==c||other.Template?.Type!="TempleGuard"||other.TempleGuard==null||other.MainChunk==null)continue;
            if(other.MainChunk.Pos.Y>c.MainChunk.Pos.Y&&Vector2.Distance(other.MainChunk.Pos,c.MainChunk.Pos)<100f&&other.TempleGuard.Moving){s.BowDown=true;break;}
        }
        if(focus!=null)
        {
            Vector2 fp=focus.MainChunk?.Pos??focus.Center;float dist=Vector2.Distance(c.MainChunk.Pos,fp);s.Stress=TGLerp(s.Stress,Math.Clamp(.2f+TGInv(800f,120f,dist)*.8f,0f,1f),.1f);
            // Preview-room analogue of TempleGuardAI: hang around/guard the authored spawn rather than generic flee AI.
            Vector2 away=TGNorm(s.SpawnPosition-fp);Vector2 hover=s.SpawnPosition+away*80f;c.Destination=ClampWorld(hover,doc);c.HasDestination=true;c.Behavior="TempleGuard guarding / uncomfortable target";
            if(dist<700f)
            {
                s.TelekinesisActive=true;s.TelekineticPoint=Vector2.Lerp(s.TelekineticPoint,fp,.1f);s.TelekineticDir=TGNorm(s.SpawnPosition-fp);s.TelekinArmSide=fp.X<c.MainChunk.Pos.X?0:1;s.TelekinArmHeight=(tick+c.Id)&1;
            }
        }
        else
        {
            s.Stress=TGLerp(s.Stress,Vector2.Distance(c.MainChunk.Pos,s.SpawnPosition)<60f?0f:.2f,.01f);c.Destination=s.SpawnPosition;c.HasDestination=true;c.Behavior="TempleGuard idle / authored spawn";
        }

        Vector2 move=Vector2.Zero;s.Moving=false;
        if(s.BowDown)move.Y=-1f;
        else if(Vector2.Distance(c.MainChunk.Pos,c.Destination)<60f)move=TGClampMagnitude(c.Destination-c.MainChunk.Pos,30f)/30f;
        else
        {
            s.Moving=true;Vector2 target=c.Destination;if(c.PathIndex<c.Path.Count)target=c.Path[c.PathIndex];if(c.PathIndex<c.Path.Count&&Vector2.Distance(c.MainChunk.Pos,target)<18f)c.PathIndex++;
            move=TGClampMagnitude(target-c.MainChunk.Pos,30f)/30f;
            // TempleGuard.Act does 15 StandardPather look-aheads. The standalone path stores those nodes already.
            for(int i=c.PathIndex;i<Math.Min(c.Path.Count,c.PathIndex+15);i++)move+=TGNorm(c.Path[i]-c.MainChunk.Pos);
            if(move.LengthSquared()>1f)move=Vector2.Normalize(move);
        }
        for(int i=0;i<c.Chunks.Count;i++)
        {
            var ch=c.Chunks[i];ch.Vel*=.96f;ch.Vel.Y+=c.Gravity;ch.Vel+=move*.2f;if(i>0)ch.Vel.Y+=.9f*(i<3?1f:-1f);
        }
        s.LastTelekinesis=s.Telekinesis;s.Telekinesis=s.TelekinesisActive?Math.Min(1f,s.Telekinesis+.05f):Math.Max(0f,s.Telekinesis-.05f);
        s.TelekineticPoint+=TGClampMagnitude((focus?.MainChunk?.Pos??c.MainChunk.Pos)-s.TelekineticPoint,30f);s.TelekineticPoint=Vector2.Lerp(s.TelekineticPoint,focus?.MainChunk?.Pos??c.MainChunk.Pos,s.FloorSlam ? .9f : .1f);
        if(s.TelekinesisActive&&focus!=null)
        {
            s.TelekineticDir=Vector2.Lerp(s.TelekineticDir,TGNorm(s.SpawnPosition-(focus.MainChunk?.Pos??focus.Center)),.5f);
            foreach(var ch in focus.Chunks)
            {
                float d=Vector2.Distance(s.TelekineticPoint,ch.Pos);if(d>=200f)continue;float fac=TGInv(200f,100f,d)/TGLerp(ch.Mass,.7f,.5f);ch.Vel+=(s.TelekineticDir*.8f+TGRandomDir(rng)*1.3f)*(s.Telekinesis*fac*.7f);
            }
        }
        UpdateTempleGuardGraphicsState(c,s,doc);
    }

    private void UpdateTempleGuardGraphicsState(RainWorldCreatureInstance c,RainWorldTempleGuardRuntimeState s,LevelDocument doc)
    {
        s.LastEyeBlinking=s.EyeBlinking;s.EyeBlinking=Math.Max(0,s.EyeBlinking-.2f);s.ArmsPosCounter--;if(s.Telekinesis>0)s.ArmsPosCounter-=10;if(s.ArmsPosCounter<1){s.ArmsPos=!s.ArmsPos&&s.Telekinesis<=0;s.ArmsPosCounter=rng.Next(50,1500);}
        Vector2 stone=TempleGuardStoneDir(c,1f),perp=TGPerp(stone);
        s.LastDanglerMedPos=s.DanglerMedPos;Vector2 toward=TGNorm(s.LastDanglerMedPos-c.MainChunk.Pos);s.DanglerMedPos=Vector2.Zero;int count=0;
        for(int side=0;side<2;side++)for(int ri=0;ri<10;ri++)
        {
            var r=s.Robes[side,ri];float q=ri/9f;Vector2 root=c.MainChunk.Pos+stone*9.5f;
            // Dangler.Update / DanglerSegment.Update from Assembly-CSharp: 20px constraints, elasticity=1, weight symmetry=.55, air friction=.9.
            for(int k=0;k<r.Pos.Length;k++)
            {
                r.Last[k]=r.Pos[k];r.Pos[k]+=r.Vel[k];r.Vel[k]*=.9f;r.Vel[k].Y-=.9f;
                Vector2 target=k==0?root:r.Pos[k-1];Vector2 dir=TGNorm(target-r.Pos[k]);float dist=Math.Max(.0001f,Vector2.Distance(r.Pos[k],target));
                if(k==0)
                {
                    Vector2 corr=dir*(r.ConRad-dist);r.Pos[k]-=corr;r.Vel[k]-=corr;
                }
                else
                {
                    float prevRad=r.BaseRad,weight=TGLerp(prevRad/(r.BaseRad+prevRad),.55f,.5f);
                    Vector2 self=dir*((r.ConRad-dist)*weight),prev=dir*((r.ConRad-dist)*(1f-weight));
                    r.Pos[k]-=self;r.Vel[k]-=self;r.Pos[k-1]+=prev;r.Vel[k-1]+=prev;
                }
                if(k<r.StretchedRad.Length)r.StretchedRad[k]=r.BaseRad*Math.Clamp(TGLerp(MathF.Sqrt(r.ConRad/dist),1f,.5f),.2f,1.8f);
            }
            // TempleGuardGraphics.Update's robe-specific forces, applied after Dangler.Update.
            Vector2 spread=stone*MathF.Sin(q*MathF.PI)+perp*(TGLerp(-1f,1f,q)*MathF.Pow(1f-MathF.Sin(q*MathF.PI),.1f)*1.5f);
            float accumulated=0f;
            for(int k=0;k<r.Pos.Length;k++)
            {
                float fq=k/(float)Math.Max(1,r.Pos.Length-1);accumulated+=r.ConRad;
                r.Vel[k]+=spread*(TGInv(2f,0f,k)*2f);
                r.Vel[k].Y+=fq*TGLerp(.5f,.1f,s.Telekinesis);
                Vector2 spineTarget=c.MainChunk.Pos+toward*accumulated;
                float pull=MathF.Pow(MathF.Sin(MathF.Pow(fq,.5f)*MathF.PI),5f)*60f*(1f-MathF.Sin(q*MathF.PI));
                r.Vel[k]+=TGClampMagnitude(spineTarget-r.Pos[k],pull)/80f;
                r.Vel[k]+=TGNorm(r.Pos[k]-spineTarget)*(TGInv(.5f,1f,fq)*.4f*(1f-MathF.Sin(q*MathF.PI)));
                if(s.Telekinesis>0)r.Vel[k]+=TGRandomDir(rng)*(fq*3f*s.Telekinesis);
                s.DanglerMedPos+=r.Pos[k];count++;
            }
        }
        if(count>0)s.DanglerMedPos/=count;else s.DanglerMedPos=c.MainChunk.Pos+stone*20f;
        Vector2 armDir=TempleGuardArmDir(c,s,1f);
        for(int h=0;h<2;h++)for(int side=0;side<2;side++)UpdateTempleGuardArm(c,s,s.Arms[h,side],armDir,doc);
        UpdateTempleGuardHalo(c,s);
    }

    private void UpdateTempleGuardArm(RainWorldCreatureInstance c,RainWorldTempleGuardRuntimeState s,RainWorldTempleGuardArm a,Vector2 armDir,LevelDocument doc)
    {
        // GenericBodyPart.Update() + BodyPart.ConnectToPoint(ConnPos,70,false,0,mainBodyChunk.vel,.25,0)
        // from TempleGuardGraphics.Arm.Update.  The host-velocity adaptation is NOT conditional on
        // exceeding 70 px; omitting it makes the distal guardianArm sprites lag away from the body.
        a.LastPos=a.Pos;a.Pos+=a.Vel;a.Vel*=.92f;
        // GenericBodyPart.Update() also calls PushOutOfTerrain(room, connection.pos).
        // This is part of the vanilla arm simulation, not an optional creature-body collision.
        TGPushBodyPartOutOfTerrain(a,c.MainChunk.Pos,5f,.5f,doc);
        Vector2 conn=TempleGuardArmConnPos(c,s,a,armDir,1f);
        Vector2 dc=conn-a.Pos;float dl=dc.Length();
        if(dl>70f&&dl>.0001f)
        {
            // Exact ConnectToPoint push=false correction. DirVec(pos,pnt)*(connectionRad-distance),
            // then pos -= vector / vel -= vector.  Algebraically this is the positive correction below.
            Vector2 corr=dc/dl*(dl-70f);a.Pos+=corr;a.Vel+=corr;
        }
        // Exact host velocity adaptation: vel -= hostVel; vel *= (1-adaptVel); vel += hostVel.
        Vector2 hostVel=c.MainChunk.Vel;a.Vel-=hostVel;a.Vel*=.75f;a.Vel+=hostVel;
        a.Vel.Y-=a.Height==1?.6f:.9f;a.Vel.X+=.4f*(a.Side==0?-1:1);
        Vector2 idle;if(a.MoveHand>0)idle=conn+a.HandMovement;else idle=s.ArmsPos?c.MainChunk.Pos+armDir*(95-a.Height*75)+TGPerp(armDir)*(50*(a.Side==0?-1:1)):c.MainChunk.Pos+armDir*(55-a.Height*13)+TGPerp(armDir)*((a.Height==0?.5f:1.5f)*(a.Side==0?-1:1));
        if(s.TelekinArmSide==a.Side&&s.TelekinArmHeight==a.Height&&s.Telekinesis>0)idle=Vector2.Lerp(idle,s.TelekineticPoint+s.TelekineticDir*(50*s.Telekinesis),s.Telekinesis);
        a.Vel+=TGClampMagnitude(idle-a.Pos,20f)/10f;if(a.MoveHand>0)a.MoveHand--;if(a.MoveHand<1&&a.Working&&s.Telekinesis<.5f){a.MoveHand=rng.Next(10,40);float ang=TGLerp(45,135,(float)rng.NextDouble())*(a.Side==0?-1:1);a.HandMovement=new Vector2(MathF.Sin(ang*MathF.PI/180f),MathF.Cos(ang*MathF.PI/180f))*TGLerp(10,80,(float)rng.NextDouble());}
        if(rng.NextDouble()<.005)a.Working=!a.Working&&c.MainChunk.Vel.Length()<1f&&(rng.NextDouble()<.02||s.FocusCreatureId<0&&rng.NextDouble()<.2);
        a.LastFlip=a.Flip;
        // Exact TempleGuardGraphics.Arm.Update flip source: signed distance from the hand/bodyPart
        // to the line mainBodyChunk -> ConnPos, then RWCustom.LerpMap(-10..10 => -1..1).
        float lineDist=TGDistanceToLine(a.Pos,c.MainChunk.Pos,conn);
        a.Flip=TGLerp(a.Flip,Math.Clamp((lineDist+10f)/20f,0f,1f)*2f-1f,.1f);
        Vector2 beadForce=Vector2.UnitY*(1f);for(int i=0;i<a.Beads.Length;i++){var b=a.Beads[i];b.LastPos=b.Pos;b.Vel-=beadForce;b.Pos+=b.Vel;b.Vel*=.99f;}
        if(a.Beads.Length==0)return;a.Beads[^1].Pos=a.Pos;a.Beads[0].Pos=c.MainChunk.Pos+TempleGuardStoneDir(c,1f)*20f;
        for(int pass=0;pass<2;pass++)for(int jj=0;jj<a.Beads.Length-1;jj++)
        {
            int i=pass==0?jj:a.Beads.Length-2-jj;if(i==a.Cut)continue;Vector2 d=a.Beads[i+1].Pos-a.Beads[i].Pos;float l=d.Length();if(l<=7f||l<.0001f)continue;Vector2 corr=d/l*(l-7f);a.Beads[i].Pos+=corr*.5f;a.Beads[i].Vel+=corr*.5f;a.Beads[i+1].Pos-=corr*.5f;a.Beads[i+1].Vel-=corr*.5f;
        }
        a.Beads[^1].Pos=a.Pos;a.Beads[0].Pos=c.MainChunk.Pos+TempleGuardStoneDir(c,1f)*20f;
    }

    private static void TGPushBodyPartOutOfTerrain(RainWorldTempleGuardArm a,Vector2 basePoint,float rad,float surfaceFric,LevelDocument doc)
    {
        if(a==null||doc?.Cells==null)return;
        int tx=(int)MathF.Floor(a.Pos.X/TileSize),ty=(int)MathF.Floor(a.Pos.Y/TileSize);
        for(int oy=-1;oy<=1;oy++)for(int ox=-1;ox<=1;ox++)
        {
            int x=tx+ox,y=ty+oy;if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))continue;
            int terrain=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);
            Vector2 mid=new((x+.5f)*TileSize,(y+.5f)*TileSize);
            if(terrain==1)
            {
                float hitX=0f,hitY=0f;
                if(a.Pos.Y>=mid.Y-10f&&a.Pos.Y<=mid.Y+10f)
                {
                    if(a.LastPos.X<mid.X)
                    {
                        if(a.Pos.X>mid.X-10f-rad&&!TGTileTerrainIsSolid(x-1,y,doc))hitX=mid.X-10f-rad;
                    }
                    else if(a.Pos.X<mid.X+10f+rad&&!TGTileTerrainIsSolid(x+1,y,doc))hitX=mid.X+10f+rad;
                }
                if(a.Pos.X>=mid.X-10f&&a.Pos.X<=mid.X+10f)
                {
                    if(a.LastPos.Y<mid.Y)
                    {
                        if(a.Pos.Y>mid.Y-10f-rad&&!TGTileTerrainIsSolid(x,y-1,doc))hitY=mid.Y-10f-rad;
                    }
                    else if(a.Pos.Y<mid.Y+10f+rad&&!TGTileTerrainIsSolid(x,y+1,doc))hitY=mid.Y+10f+rad;
                }
                if(hitX!=0f&&MathF.Abs(a.Pos.X-hitX)<MathF.Abs(a.Pos.Y-hitY))
                {
                    a.Pos.X=hitX;a.Vel.X=0f;a.Vel.Y*=surfaceFric;continue;
                }
                if(hitY!=0f)
                {
                    a.Pos.Y=hitY;a.Vel.Y=0f;a.Vel.X*=surfaceFric;continue;
                }
                Vector2 closest=new(Math.Clamp(a.Pos.X,mid.X-10f,mid.X+10f),Math.Clamp(a.Pos.Y,mid.Y-10f,mid.Y+10f));
                Vector2 delta=closest-a.Pos;float d=delta.Length();
                if(d<rad&&d>.00001f)
                {
                    Vector2 dir=delta/d,corr=dir*(rad-d);a.Vel*=surfaceFric;a.Pos-=corr;a.Vel-=corr;
                }
                else if(d<=.00001f)
                {
                    // Exact center/inside fallback: use the nearest face so the body part cannot remain embedded.
                    float dl=MathF.Abs(a.Pos.X-(mid.X-10f)),dr=MathF.Abs((mid.X+10f)-a.Pos.X),db=MathF.Abs(a.Pos.Y-(mid.Y-10f)),dt=MathF.Abs((mid.Y+10f)-a.Pos.Y);
                    float m=Math.Min(Math.Min(dl,dr),Math.Min(db,dt));
                    if(m==dl)a.Pos.X=mid.X-10f-rad;else if(m==dr)a.Pos.X=mid.X+10f+rad;else if(m==db)a.Pos.Y=mid.Y-10f-rad;else a.Pos.Y=mid.Y+10f+rad;a.Vel*=surfaceFric;
                }
            }
            else if(terrain>=2&&terrain<=5)
            {
                // Room slope collision equivalent for the editor's 2..5 slope terrain encoding.
                if(MathF.Abs(a.Pos.X-mid.X)>10f+rad)continue;
                float lx=Math.Clamp(a.Pos.X-(mid.X-10f),0f,20f);
                float surface=(terrain==2||terrain==5)?mid.Y-10f+lx:mid.Y+10f-lx;
                bool floorFacing=terrain==2||terrain==3;
                if(floorFacing&&a.Pos.Y<surface+rad)
                {a.Pos.Y=surface+rad;a.Vel.Y=0f;a.Vel.X*=surfaceFric;}
                else if(!floorFacing&&a.Pos.Y>surface-rad)
                {a.Pos.Y=surface-rad;a.Vel.Y=0f;a.Vel.X*=surfaceFric;}
            }
        }
    }

    private static bool TGTileTerrainIsSolid(int x,int y,LevelDocument doc)
    {
        if(doc?.Cells==null||!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))return true;
        return RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y)==1;
    }

    private void UpdateTempleGuardHalo(RainWorldCreatureInstance c,RainWorldTempleGuardRuntimeState s)
    {
        var h=s.Halo;h.Activity=h.Activity<=s.Stress?s.Stress:Math.Max(s.Stress-1f/300f,s.Stress);if(rng.NextDouble()<.01)h.RingsActive=Math.Clamp((int)TGLerp(2,9,MathF.Sqrt(s.Stress)),2,4);h.LastSlowRingsActive=h.SlowRingsActive;h.SlowRingsActive=h.SlowRingsActive>=h.RingsActive?Math.Max(h.RingsActive,h.SlowRingsActive-.05f):Math.Min(h.RingsActive,h.SlowRingsActive+.1f);
        Vector2 stone=TempleGuardStoneDir(c,1f);float outer=TempleGuardHaloRad(h,2+h.SlowRingsActive*2,1f,s.Telekinesis);Vector2 target=c.MainChunk.Pos-stone*TGLerp(200f,outer,.5f);h.LastPos=h.Pos;h.Pos+=TGClampMagnitude(target-h.Pos,10f);h.Pos=Vector2.Lerp(h.Pos,target,.1f);if(h.FirstUpdate){h.Pos=h.LastPos=target;h.FirstUpdate=false;}
        float speed=TGLerp(.2f,1.8f,h.Activity);for(int ring=0;ring<h.Circles;ring++){h.Rotation[ring,1]=h.Rotation[ring,0];float rad=TempleGuardHaloRad(h,ring,1f,s.Telekinesis);float circ=Math.Max(1f,2*MathF.PI*rad);h.Rotation[ring,0]+=.2f/circ*(ring%2==0?-1:1)*TGLerp(speed,3f,s.Telekinesis);}
        for(int i=0;i<40;i++){h.Lines[i,1]=h.Lines[i,0];h.Lines[i,0]+=.008333334f*h.Lines[i,3]*speed;}for(int i=0;i<10;i++){h.SmallCircles[i,1]=h.SmallCircles[i,0];h.SmallCircles[i,0]+=.004166667f*h.SmallCircles[i,4]*speed;}
        for(int ring=0;ring<h.Glyphs.Length;ring++)for(int g=0;g<h.Glyphs[ring].Length;g++){h.GlyphPositions[ring][g,1]=h.GlyphPositions[ring][g,0];if(rng.NextDouble()<speed/160f)h.GlyphPositions[ring][g,0]=rng.NextDouble()<.05?1f:0f;if(h.GlyphPositions[ring][g,0]==1f&&h.Glyphs[ring][g]==-1)h.Glyphs[ring][g]=rng.Next(0,7);}
        for(int i=0;i<2;i++){h.RadLast[i]=h.RadNow[i];float step=i==0?.15f:1f/280f;h.RadNow[i]=h.RadNow[i]>=h.RadTarget[i]?Math.Max(h.RadTarget[i],h.RadNow[i]-step):Math.Min(h.RadTarget[i],h.RadNow[i]+step);h.RadNow[i]=TGLerp(h.RadNow[i],h.RadTarget[i],.01f);}if(rng.NextDouble()<speed/120f){h.RadTarget[0]=rng.NextDouble()>h.Activity?0f:rng.Next(-1,3)*20f;h.RadTarget[1]=rng.NextDouble()<1.0/TGLerp(1,5,h.Activity)?1f:TGLerp(.75f,1.25f,(float)rng.NextDouble());}
    }

    internal static float TempleGuardHaloRad(RainWorldTempleGuardHalo h,float circle,float ts,float telekinesis)
    {
        float r0=TGLerp(h.RadLast[0],h.RadNow[0],ts),r1=TGLerp(h.RadLast[1],h.RadNow[1],ts);return ((circle+1)*20+r0*(1-telekinesis))*TGLerp(r1,.7f,telekinesis);
    }
}
