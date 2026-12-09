using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal sealed class RainWorldVoidChainHaloState
{
    public const int Circles=3;
    public int RingsActive=2;
    public bool FirstUpdate=true;
    public Vector2 Pos,LastPos;
    public float SavDisruption,Activity;
    public readonly float[,] Rotation=new float[Circles,2];
    public readonly float[,] Lines=new float[10,4];
    public readonly float[,] SmallCircles=new float[5,5];
    public readonly float[,] Rad=new float[2,3];
    public int[] Glyphs=Array.Empty<int>();
    public float[,] GlyphPositions=new float[0,0];
}

internal sealed class RainWorldVoidChainState
{
    public Vector2 StuckPosA,StuckPosB;
    public float ConRad,PushApart=.5f,ColorFlash,DriftTime,ProximityAlpha;
    public Vector2[] Pos=Array.Empty<Vector2>(),Last=Array.Empty<Vector2>(),Vel=Array.Empty<Vector2>();
    public RainWorldVoidChainHaloState Halo=new();
    public uint Rng=1;
}

internal sealed class RainWorldChainFragmentState
{
    public Vector2 Pos,LastPos,Vel;
    public float Rotation,LastRotation,RotVel,ZRotation,LastZRotation,ZRotVel;
    public int DisappearCounter;
    public float Lifetime=80f;
}

internal sealed class RainWorldHRGuardState
{
    public Vector2 StartPos;
    public int HitsToKill=3;
    public bool Triggered,ChainsActive,Consumed;
    public int TimeOnCamera,PlayerInRoomTime;
    public float HurtTime,ChainsActiveTime;
    public uint Rng=1;
    public readonly List<RainWorldVoidChainState> Chains=new();
    public readonly List<RainWorldChainFragmentState> Fragments=new();
}

internal sealed partial class RainWorldCreatureRuntime
{
    private static float HRLerp(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
    private static float HRInv(float a,float b,float v)=>Math.Abs(b-a)<.00001f?0f:Math.Clamp((v-a)/(b-a),0f,1f);
    private static Vector2 HRDir(Vector2 a,Vector2 b){Vector2 d=b-a;float l=d.Length();return l>.00001f?d/l:Vector2.Zero;}
    private static Vector2 HRDeg(float d){float a=d*MathF.PI/180f;return new(MathF.Cos(a),MathF.Sin(a));}
    private static float HRNext(ref uint s){s^=s<<13;s^=s>>17;s^=s<<5;return (s&0xFFFFFF)/16777216f;}
    private static int HRRangeInt(ref uint s,int min,int max){if(max<=min)return min;return min+(int)(HRNext(ref s)*(max-min));}
    private static Vector2 HRRNV(ref uint s){float a=HRNext(ref s)*MathF.PI*2f;return new(MathF.Cos(a),MathF.Sin(a));}

    private void InitializeHRGuardState(RainWorldCreatureInstance c,Vector2 pos)
    {
        uint seed=unchecked((uint)Math.Max(1,c.Seed));c.HRGuard=new RainWorldHRGuardState{StartPos=pos,Rng=seed,HitsToKill=3};
        c.SourceSpawnPos=pos;c.Destination=pos;c.HasDestination=true;c.ManualDestination=false;c.Behavior="HRGuardManager / TempleGuard battle room";
    }

    private void ResetHRGuardState(RainWorldCreatureInstance c,Vector2 pos)
    {
        ResetTempleGuardState(c,pos);InitializeHRGuardState(c,pos);c.Dead=false;
    }

    private RainWorldCreatureInstance SpawnPlacedHRGuard(IntegratedDevToolsState.ObjectInstance source)
    {
        var t=RainWorldCreatureCatalog.Get("TempleGuard");if(t==null){Status="Creature catalog is missing TempleGuard (required by HRGuard)";return null;}
        var c=new RainWorldCreatureInstance
        {
            Id=nextId++,Template=t,Seed=rng.Next(),Destination=source.Pos,
            IsPlacedObjectSpawn=true,SourcePlacedObjectType="HRGuard",SourcePlacedObject=source,SourceSpawnPos=source.Pos,
            HasDestination=true,ManualDestination=false,Behavior="HRGuardManager / TempleGuard battle room"
        };
        BuildBody(c,source.Pos);ResetHRGuardState(c,source.Pos);Creatures.Add(c);
        Status=$"Realized HRGuard manager #{c.Id} + TempleGuard at {source.Pos.X:0.#}, {source.Pos.Y:0.#}";return c;
    }

    // Room.ShorcutEntranceHoleDirection: Custom.fourDirections order is left, down, right, up;
    // return the first adjacent tile that is not Solid.
    private static Vector2 HRShortcutHoleDir(LevelDocument doc,int tx,int ty)
    {
        (int x,int y)[] d={(-1,0),(0,-1),(1,0),(0,1)};
        foreach(var q in d)if(RainWorldRoomSpace.RuntimeTerrainAt(doc,tx+q.x,ty+q.y)!=1)return new Vector2(q.x,q.y);
        return Vector2.Zero;
    }

    private static bool HRHasRoomEntranceNeighbour(LevelDocument doc,int tx,int ty)
    {
        (int x,int y)[] d={(-1,0),(0,-1),(1,0),(0,1)};
        foreach(var q in d){var f=RainWorldRoomSpace.RuntimeFeaturesAt(doc,tx+q.x,ty+q.y);if(f!=null&&f.Contains(6))return true;}
        return false;
    }

    private static List<Vector2> HRRoomExitAnchors(LevelDocument doc)
    {
        var outp=new List<Vector2>();if(doc==null)return outp;int w=RainWorldRoomSpace.RuntimeWidth(doc),h=RainWorldRoomSpace.RuntimeHeight(doc);
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)
        {
            if(RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y)!=7||!HRHasRoomEntranceNeighbour(doc,x,y))continue;
            Vector2 dir=HRShortcutHoleDir(doc,x,y);Vector2 p=new(x*20f+10f,y*20f+10f);p+=dir*15f;
            if(!outp.Any(q=>Vector2.DistanceSquared(q,p)<1f))outp.Add(p);
        }
        return outp;
    }

    private static bool HRViewedByAnyCamera(LevelDocument doc,Vector2 p,float margin)
    {
        if(doc?.Cameras==null||doc.Cameras.Count==0)return true; // standalone preview has no RoomCamera object; no authored cameras means current editor view.
        for(int i=0;i<doc.Cameras.Count;i++)
        {
            Vector2 c=RainWorldRoomSpace.RuntimeCameraOrigin(doc,i);if(p.X>=c.X-margin&&p.X<=c.X+1400f+margin&&p.Y>=c.Y-margin&&p.Y<=c.Y+800f+margin)return true;
        }
        return false;
    }

    private static Vector2 HRPreviewFollowPos(LevelDocument doc,RainWorldCreatureInstance c)
    {
        // HRGuardManager keys player/chains to cameras[0].followAbstractCreature. The standalone RVE
        // has no Player object; the active RoomCamera equivalent is represented by the authored
        // camera viewport. Its centre is the least-invasive proxy for the followed player.
        if(doc?.Cameras!=null&&doc.Cameras.Count>0)return RainWorldRoomSpace.RuntimeCameraOrigin(doc,0)+new Vector2(683f,384f);
        return c?.MainChunk?.Pos??Vector2.Zero;
    }

    private RainWorldVoidChainState CreateVoidChain(Vector2 a,Vector2 b,ref uint rngState)
    {
        const int n=128;var s=new RainWorldVoidChainState{StuckPosA=a,StuckPosB=b,Pos=new Vector2[n],Last=new Vector2[n],Vel=new Vector2[n],Rng=rngState};s.ConRad=Vector2.Distance(a,b)/n;
        for(int i=0;i<n;i++){float t=i/(float)(n-1);s.Pos[i]=s.Last[i]=Vector2.Lerp(a,b,t)+HRRNV(ref s.Rng)*HRNext(ref s.Rng);s.Vel[i]=HRRNV(ref s.Rng)*HRNext(ref s.Rng);}
        var h=s.Halo;h.Rad[0,0]=h.Rad[0,1]=h.Rad[0,2]=0f;h.Rad[1,0]=h.Rad[1,1]=h.Rad[1,2]=1f;
        int glyphCount=(int)((2f*MathF.PI*20f)/15f);h.Glyphs=new int[glyphCount];h.GlyphPositions=new float[glyphCount,3];
        for(int i=0;i<glyphCount;i++)h.Glyphs[i]=HRNext(ref s.Rng)>=1f/30f?HRRangeInt(ref s.Rng,0,7):-1;
        for(int i=0;i<RainWorldVoidChainHaloState.Circles;i++){float v=HRNext(ref s.Rng);h.Rotation[i,0]=h.Rotation[i,1]=v;}
        for(int i=0;i<10;i++){h.Lines[i,0]=h.Lines[i,1]=HRNext(ref s.Rng);h.Lines[i,2]=HRRangeInt(ref s.Rng,0,3);h.Lines[i,3]=HRLerp(-1f,1f,HRNext(ref s.Rng));}
        for(int i=0;i<5;i++)
        {
            h.SmallCircles[i,0]=h.SmallCircles[i,1]=HRNext(ref s.Rng);int inner=HRRangeInt(ref s.Rng,0,6),r0=HRRangeInt(ref s.Rng,0,inner);h.SmallCircles[i,2]=r0;
            h.SmallCircles[i,3]=HRRangeInt(ref s.Rng,r0+1,RainWorldVoidChainHaloState.Circles);h.SmallCircles[i,4]=HRLerp(-1f,1f,HRNext(ref s.Rng));
        }
        h.Pos=h.LastPos=a;rngState=s.Rng;return s;
    }

    private static float HRHaloRad(RainWorldVoidChainHaloState h,float circle,float ts,float disruption,ref uint rr)
    {
        float noise=HRNext(ref rr);return (circle+1f)*20f+HRLerp(h.Rad[0,1],h.Rad[0,0],ts)*HRLerp(h.Rad[1,1],h.Rad[1,0],ts)*HRLerp(1f,noise*disruption,disruption*disruption);
    }

    private void StepVoidChain(RainWorldVoidChainState s)
    {
        if(s?.Pos==null||s.Pos.Length<2)return;int n=s.Pos.Length;s.DriftTime++;
        for(int i=2;i<n;i++){Vector2 d=HRDir(s.Pos[i-2],s.Pos[i]);s.Vel[i-2]-=d*s.PushApart;s.Vel[i]+=d*s.PushApart;}
        Vector2 drift=.2f*new Vector2(MathF.Sin(MathF.PI*(s.DriftTime/1200f)),MathF.Cos(MathF.PI*(s.DriftTime/1200f)));
        for(int i=0;i<n;i++){s.Vel[i]+=drift;s.Last[i]=s.Pos[i];s.Pos[i]+=s.Vel[i];s.Vel[i]*=.599f;}
        void Walls(){s.Pos[0]=s.StuckPosA;s.Vel[0]=Vector2.Zero;s.Pos[n-1]=s.StuckPosB;s.Vel[n-1]=Vector2.Zero;}
        void Connect(int a,int b){Vector2 d=s.Pos[a]-s.Pos[b];float l=d.Length();if(l<.00001f)return;Vector2 norm=d/l;float iv=HRInv(0f,s.ConRad,l);Vector2 q=norm*((s.ConRad-l)*.5f*iv);s.Pos[a]+=q;s.Vel[a]+=q;s.Pos[b]-=q;s.Vel[b]-=q;}
        Walls();for(int a=n-1;a>0;a--)Connect(a,a-1);Walls();for(int a=1;a<n;a++)Connect(a,a-1);Walls();
        StepVoidChainHalo(s);
    }

    private static float HRHaloRadUpdate(RainWorldVoidChainHaloState h,float circle,float disruption,ref uint rr)
    {
        float jitter=HRNext(ref rr);return (circle+1f)*20f+h.Rad[0,0]*h.Rad[1,0]*HRLerp(1f,jitter*disruption,disruption*disruption);
    }

    private static Vector2 HRHaloGlyphPosUpdate(RainWorldVoidChainHaloState h,int glyph,float disruption,ref uint rr)
    {
        float gp=h.GlyphPositions[glyph,0];if(-gp<0f)return Vector2.Zero;float ang=(glyph/(float)Math.Max(1,h.Glyphs.Length)+h.Rotation[0,0])*MathF.PI*2f;float rad=HRHaloRadUpdate(h,-gp,disruption,ref rr);return new Vector2(MathF.Cos(ang),MathF.Sin(ang))*rad;
    }

    private void StepVoidChainHalo(RainWorldVoidChainState s)
    {
        // VoidChain.Halo.Update source port. activity is hard-reset to zero by vanilla each frame.
        var h=s.Halo;h.Activity=0f;Vector2 stuck=s.StuckPosA;h.LastPos=h.Pos;Vector2 d=stuck-h.Pos;float l=d.Length();if(l>10f)d*=10f/l;h.Pos+=d;h.Pos=Vector2.Lerp(h.Pos,stuck,.1f);
        if(h.FirstUpdate){h.Pos=h.LastPos=stuck;h.FirstUpdate=false;}h.SavDisruption=HRInv(10f,150f,Vector2.Distance(h.Pos,stuck));float speed=HRLerp(.2f,1.8f,h.Activity);uint rr=s.Rng;
        for(int c=0;c<RainWorldVoidChainHaloState.Circles;c++)
        {
            h.Rotation[c,1]=h.Rotation[c,0];float rad=HRHaloRadUpdate(h,c,h.SavDisruption,ref rr),circ=2f*MathF.PI*rad;h.Rotation[c,0]+=(.2f/Math.Max(1f,circ))*(c%2!=0?1f:-1f)*speed;
        }
        for(int i=0;i<10;i++){h.Lines[i,1]=h.Lines[i,0];h.Lines[i,0]+=.008333334f*h.Lines[i,3]*speed;}
        for(int i=0;i<5;i++){h.SmallCircles[i,1]=h.SmallCircles[i,0];h.SmallCircles[i,0]+=.004166667f*h.SmallCircles[i,4]*speed;}
        for(int i=0;i<h.Glyphs.Length;i++)
        {
            h.GlyphPositions[i,1]=h.GlyphPositions[i,0];
            if(HRNext(ref rr)<speed/160f)
            {
                if(HRNext(ref rr)<1f/30f&&h.GlyphPositions[i,0]==0f&&h.Glyphs[i]>-1)h.GlyphPositions[i,0]=-1f;
                else h.GlyphPositions[i,0]=HRNext(ref rr)>=.05f?0f:1f;
            }
            if(h.GlyphPositions[i,0]==1f&&h.Glyphs[i]==-1)h.Glyphs[i]=HRRangeInt(ref rr,0,7);
            if(h.GlyphPositions[i,2]>0f&&h.Glyphs[i]>-1){h.GlyphPositions[i,2]-=.05f;h.Glyphs[i]=HRRangeInt(ref rr,0,7);}
        }
        // Small orbiting circles can scramble glyphs whose ring position intersects them.
        for(int i=0;i<5;i++)
        {
            if(HRNext(ref rr)>=speed/120f||h.SmallCircles[i,3]>=h.RingsActive*2)continue;float a=HRHaloRadUpdate(h,h.SmallCircles[i,2]-.5f,h.SavDisruption,ref rr),b=HRHaloRadUpdate(h,h.SmallCircles[i,3]-.5f,h.SavDisruption,ref rr);
            float ang=h.SmallCircles[i,0]*MathF.PI*2f;Vector2 p=new Vector2(MathF.Cos(ang),MathF.Sin(ang))*HRLerp(a,b,.5f);float range=(b-a)*.5f;
            for(int g=0;g<h.Glyphs.Length;g++){Vector2 gp=HRHaloGlyphPosUpdate(h,g,h.SavDisruption,ref rr);if(Vector2.Distance(p,gp)<range)h.GlyphPositions[g,2]=1f;}
        }
        int hidden=0;for(int i=0;i<h.Glyphs.Length;i++)if(h.GlyphPositions[i,0]==1f)hidden++;if(hidden>1)for(int i=0;i<h.Glyphs.Length;i++)h.GlyphPositions[i,0]=0f;
        for(int i=0;i<2;i++){h.Rad[i,1]=h.Rad[i,0];float step=i!=0?1f/280f:.15f;h.Rad[i,0]=h.Rad[i,0]>=h.Rad[i,2]?Math.Max(h.Rad[i,2],h.Rad[i,0]-step):Math.Min(h.Rad[i,2],h.Rad[i,0]+step);h.Rad[i,0]=HRLerp(h.Rad[i,0],h.Rad[i,2],.01f);}
        if(HRNext(ref rr)<speed/120f){h.Rad[0,2]=HRNext(ref rr)<=h.Activity?HRRangeInt(ref rr,-1,3)*20f:0f;h.Rad[1,2]=HRNext(ref rr)>=1f/HRLerp(1f,5f,h.Activity)?HRLerp(.75f,1.25f,HRNext(ref rr)):1f;}
        s.Rng=rr;
    }

    private RainWorldChainFragmentState CreateChainFragment(Vector2 pos,ref uint rr)
    {
        Vector2 vel=HRRNV(ref rr)*HRLerp(1f,8f,HRNext(ref rr));var f=new RainWorldChainFragmentState{LastPos=pos,Vel=vel};f.Pos=pos+vel;f.Rotation=HRNext(ref rr)*360f;f.LastRotation=f.Rotation;
        float speed=vel.Length();f.RotVel=HRLerp(-1f,1f,HRNext(ref rr))*HRLerp(5f,26f,HRInv(0f,18f,speed));f.ZRotation=HRNext(ref rr)*360f;f.LastZRotation=f.Rotation;f.ZRotVel=HRLerp(-1f,1f,HRNext(ref rr))*HRLerp(2f,16f,HRInv(0f,18f,speed));f.DisappearCounter=(int)(HRNext(ref rr)*60f);return f;
    }

    private void StepHRGuardFragments(RainWorldHRGuardState s,LevelDocument doc)
    {
        for(int i=s.Fragments.Count-1;i>=0;i--)
        {
            var f=s.Fragments[i];f.LastRotation=f.Rotation;float moved=Vector2.Distance(f.LastPos,f.Pos);f.Rotation+=f.RotVel*moved;f.LastZRotation=f.ZRotation;f.ZRotation+=f.ZRotVel*moved;
            // ChainFragment's SharedPhysics collisions use radius 3, bounce .15 on first impact,
            // then contact tangential damping .6. Use the editor's tile collision bridge here.
            Vector2 old=f.Pos;f.LastPos=f.Pos;f.Pos+=f.Vel;bool hitX=false,hitY=false;const float rad=3f;
            if(RainWorldRoomSpace.RuntimeTerrainAt(doc,(int)MathF.Floor((f.Pos.X-rad)/20f),(int)MathF.Floor(f.Pos.Y/20f))==1&&f.Vel.X<0){int tx=(int)MathF.Floor((f.Pos.X-rad)/20f);f.Pos.X=(tx+1)*20f+rad+.01f;f.Vel.X=MathF.Abs(f.Vel.X)*.15f;hitX=true;}
            if(RainWorldRoomSpace.RuntimeTerrainAt(doc,(int)MathF.Floor((f.Pos.X+rad)/20f),(int)MathF.Floor(f.Pos.Y/20f))==1&&f.Vel.X>0){int tx=(int)MathF.Floor((f.Pos.X+rad)/20f);f.Pos.X=tx*20f-rad-.01f;f.Vel.X=-MathF.Abs(f.Vel.X)*.15f;hitX=true;}
            if(RainWorldRoomSpace.RuntimeTerrainAt(doc,(int)MathF.Floor(f.Pos.X/20f),(int)MathF.Floor((f.Pos.Y-rad)/20f))==1&&f.Vel.Y<0){int ty=(int)MathF.Floor((f.Pos.Y-rad)/20f);f.Pos.Y=(ty+1)*20f+rad+.01f;f.Vel.Y=MathF.Abs(f.Vel.Y)*.15f;hitY=true;}
            if(RainWorldRoomSpace.RuntimeTerrainAt(doc,(int)MathF.Floor(f.Pos.X/20f),(int)MathF.Floor((f.Pos.Y+rad)/20f))==1&&f.Vel.Y>0){int ty=(int)MathF.Floor((f.Pos.Y+rad)/20f);f.Pos.Y=ty*20f-rad-.01f;f.Vel.Y=-MathF.Abs(f.Vel.Y)*.15f;hitY=true;}
            if(hitX){f.Vel.Y*=.6f;f.RotVel*=.8f;f.ZRotVel*=.8f;}if(hitY){f.Vel.X*=.6f;f.RotVel*=.8f;f.ZRotVel*=.8f;}f.Vel*=.95f;f.RotVel*=.98f;f.ZRotVel*=.98f;f.DisappearCounter++;
            if(f.DisappearCounter>f.Lifetime-10f||f.Pos.X<-100f||f.Pos.Y<-100f)s.Fragments.RemoveAt(i);
        }
    }

    private void UpdateHRGuardManager(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c?.HRGuard;if(s==null||c.MainChunk==null)return;StepHRGuardFragments(s,doc);if(s.Consumed)return;if(s.HurtTime>0)s.HurtTime--;
        bool viewed=HRViewedByAnyCamera(doc,c.MainChunk.Pos,100f);if(viewed)s.TimeOnCamera++;
        Vector2 follow=HRPreviewFollowPos(doc,c);if(viewed)s.PlayerInRoomTime++;
        if(s.Chains.Count>0)
        {
            s.ChainsActiveTime++;foreach(var ch in s.Chains)
            {
                ch.ProximityAlpha=1f-HRInv(150f,750f,Vector2.Distance(follow,ch.StuckPosA));ch.StuckPosB=c.MainChunk.Pos;
                if(s.HurtTime>0){ch.ColorFlash=HRNext(ref s.Rng);ch.ProximityAlpha=1f;}else ch.ColorFlash=MathF.Sin(MathF.PI*(s.PlayerInRoomTime/400f)-MathF.PI)*.25f+.25f+.5f*Math.Min(1f,s.ChainsActiveTime/80f);
                StepVoidChain(ch);
            }
        }
        if((s.TimeOnCamera>40||s.PlayerInRoomTime>160)&&!s.ChainsActive)
        {
            foreach(Vector2 a in HRRoomExitAnchors(doc))s.Chains.Add(CreateVoidChain(a,c.MainChunk.Pos,ref s.Rng));s.ChainsActive=true;s.Triggered=true;
        }
        if(s.Triggered)
        {
            if(c.Dead&&s.HitsToKill>0)
            {
                Vector2 respawn=c.MainChunk.Pos;int oldHits=s.HitsToKill;ResetTempleGuardState(c,respawn);c.Dead=false;c.MainChunk.Vel+=HRRNV(ref s.Rng)*4f;s.HitsToKill=oldHits-1;s.HurtTime=40f;
            }
            if(!c.Dead&&Vector2.Distance(c.MainChunk.Pos,s.StartPos)>90f)
            {
                c.Destination=s.StartPos;c.HasDestination=true;c.ManualDestination=false;float maxX=RainWorldRoomSpace.RuntimeWidth(doc)*20f,maxY=RainWorldRoomSpace.RuntimeHeight(doc)*20f;c.MainChunk.Pos=new Vector2(Math.Clamp(c.MainChunk.Pos.X,0f,maxX),Math.Clamp(c.MainChunk.Pos.Y,0f,maxY));if(c.TempleGuard!=null)c.TempleGuard.SpawnPosition=s.StartPos;
            }
            if(s.HitsToKill<=0)
            {
                c.Dead=true;s.Consumed=true;foreach(var chain in s.Chains)for(int i=0;i<chain.Pos.Length;i+=4)s.Fragments.Add(CreateChainFragment(chain.Pos[i],ref s.Rng));s.Chains.Clear();s.ChainsActive=false;c.Behavior="HRGuard consumed / chains broken";return;
            }
            if(s.HitsToKill<3&&HRNext(ref s.Rng)<HRLerp(.01f,.08f,1f-s.HitsToKill/2f))s.HurtTime=HRNext(ref s.Rng)*20f;
        }
        c.SourceSpawnPos=s.StartPos;
    }
}
