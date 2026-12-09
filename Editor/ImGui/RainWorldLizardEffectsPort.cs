using System;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal sealed partial class RainWorldCreatureRuntime
{
    private static Vector2 LFxRotate(Vector2 v,float deg){float a=deg*MathF.PI/180f,c=MathF.Cos(a),s=MathF.Sin(a);return new(v.X*c-v.Y*s,v.X*s+v.Y*c);}
    private static float LFxAngle(Vector2 v)=>MathF.Atan2(v.Y,v.X)*180f/MathF.PI;
    private static Vector2 LFxSlerp(Vector2 a,Vector2 b,float t)
    {
        float ma=a.Length(),mb=b.Length();if(ma<.0001f)return Vector2.Lerp(a,b,t);if(mb<.0001f)return Vector2.Lerp(a,b,t);
        Vector2 na=a/ma,nb=b/mb;float dot=Math.Clamp(Vector2.Dot(na,nb),-1f,1f),ang=MathF.Acos(dot);
        Vector2 n;if(ang<.0001f)n=Vector2.Normalize(Vector2.Lerp(na,nb,t));else{float si=MathF.Sin(ang);n=(na*MathF.Sin((1f-t)*ang)+nb*MathF.Sin(t*ang))/si;}
        return n*Lerp(ma,mb,t);
    }

    private void SpawnLizardBubble(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,float intensity,float stickiness,float extraSpeed)
    {
        if(s==null)return;float q=(float)rng.NextDouble();Vector2 head=s.Head,main=c.MainChunk.Pos;
        Vector2 pos=Vector2.Lerp(main,head,q)+LRandomUnit(rng)*(5f*(float)rng.NextDouble());
        float hrot=LFxAngle(SafeNormalize(head-c.Chunks[0].Pos));
        int r1=rng.Next(0,200),r2=rng.Next(0,Math.Max(1,r1)),r3=rng.Next(0,Math.Max(1,r2)),r4=rng.Next(0,Math.Max(1,r3));
        int life=10+r4;float dynamicStick=Math.Max(stickiness,InvLerp(4f,14f,s.HeadVel.Length()));
        var b=new RainWorldLizardBubbleRuntime
        {
            Pos=pos,LastPos=pos,OriginPoint=LFxRotate(pos-head,-hrot),Life=1f,LastLife=1f,LifeTime=Math.Max(1,life),
            Vel=s.HeadVel+LRandomUnit(rng)*(((float)rng.NextDouble()*(float)rng.NextDouble()*12f)*MathF.Pow(Math.Max(0f,intensity),1.5f)+extraSpeed),
            HollowNess=Lerp(.5f,1.5f,(float)rng.NextDouble()),Stickiness=stickiness,Intensity=intensity,ExtraSpeed=extraSpeed,
            LiberatedOrigin=pos,LastLiberatedOrigin=pos,FreeFloating=dynamicStick<=0f,StuckToOrigin=dynamicStick>0f
        };
        s.Bubbles.Add(b);
    }

    private void SpawnCyanSmoke(RainWorldLizardRuntimeState s,Vector2 pos,Vector2 vel,bool big,float maxLife)
    {
        float lt=maxLife*Lerp(.3f,1f,(float)rng.NextDouble());
        var sm=new RainWorldLizardSmokeRuntime{Pos=pos,LastPos=pos,LingerPos=pos,LastLingerPos=pos,Vel=vel,Life=1f,LastLife=1f,LifeTime=Math.Max(1f,lt),Rad=Lerp(28f,46f,(float)rng.NextDouble()),MoveDir=(float)rng.NextDouble()*360f,Big=big};
        s.Smoke.Add(sm);
    }


    private void SpawnBlizzardSmoke(RainWorldLizardRuntimeState s,Vector2 pos,Vector2 vel,bool big,float maxLife,bool shield)
    {
        float lt=maxLife*Lerp(.3f,1f,(float)rng.NextDouble());if(shield)pos+=vel;
        s.Smoke.Add(new RainWorldLizardSmokeRuntime{Pos=pos,LastPos=pos,LingerPos=pos,LastLingerPos=pos,Vel=vel,Life=1f,LastLife=1f,LifeTime=Math.Max(1f,lt),Rad=Lerp(28f,46f,(float)rng.NextDouble()),MoveDir=(float)rng.NextDouble()*360f,ColorLerp=(float)rng.NextDouble(),Big=big,Shield=shield,Blizzard=true});
    }

    private void SpawnCyanJumpBurst(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        Vector2 pos=TileCenter(WorldToTile(c.Center,doc));Vector2 iv=s.CyanJumpVelocity;float p=Math.Clamp(s.CyanJumpPower,0f,1f);
        for(int i=0;i<7;i++)SpawnCyanSmoke(s,pos,-iv*((float)rng.NextDouble()*.5f)+LRandomUnit(rng)*Lerp(6f,23f,p),true,Lerp(30f,140f,p));
        int bubbles=(int)(p*10f*(float)rng.NextDouble());for(int i=bubbles;i>=0;i--)SpawnLizardBubble(c,s,1f,0f,p*10f);
        Vector2 n=SafeNormalize(iv);s.JumpLights.Add(new RainWorldLizardJumpLightRuntime{Pos=pos-n*10f,Intensity=p,Life=1f,LastLife=1f,LifeTime=Lerp(4f,22f,p*p)});
    }

    private void UpdateLizardEffects(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,LevelDocument doc)
    {
        if(c==null||s==null)return;
        // LizardGraphics.Update(): one tethered bubble every Lounge frame.
        if(s.Lunging&&s.LoungeFrame>0)SpawnLizardBubble(c,s,0f,1f,0f);

        // LizardJumpModule.Jump(): launch burst and in-flight CyanLizardSmoke trail.
        if(c.Template.Type=="CyanLizard"&&s.Jumping)
        {
            if(s.CyanJumpCounter==1)SpawnCyanJumpBurst(c,s,doc);
            if(s.CyanJumpCounter<70f*s.CyanJumpPower)
            {
                float left=(70f*s.CyanJumpPower-s.CyanJumpCounter)*1.5f;
                Vector2 d=SafeNormalize(c.Chunks[2].Pos-c.Chunks[1].Pos);
                SpawnCyanSmoke(s,c.Chunks[1].Pos,c.Chunks[1].Vel+d*16f,false,left);
            }
        }

        if(c.Template.Type=="BlizzardLizard")
        {
            if(s.BlizzardBeam>.01f)
            {
                Vector2 hit=s.BlizzardBeamHitPos==Vector2.Zero?s.LookPos:s.BlizzardBeamHitPos;Vector2 mouth=SafeNormalize(c.Chunks[0].Pos-c.Chunks[1].Pos);
                for(int k=0;k<5;k++)SpawnBlizzardSmoke(s,c.Chunks[0].Pos,mouth*(30f+20f*(float)rng.NextDouble())+LRandomUnit(rng)*(10f*(float)rng.NextDouble()),rng.NextDouble()<.5,50f,false);
                for(int k=0;k<4;k++)SpawnBlizzardSmoke(s,hit,SafeNormalize(c.Chunks[1].Pos-hit)*(5f+20f*(float)rng.NextDouble())+LRandomUnit(rng)*(5f*(float)rng.NextDouble()),rng.NextDouble()<.5,30f,false);
            }
            if(MathF.Abs(s.BlizzardShieldSpin)>.0001f)
            {
                int ci=rng.Next(0,Math.Min(3,c.Chunks.Count));Vector2 rv=LRandomUnit(rng);SpawnBlizzardSmoke(s,c.Chunks[ci].Pos+LRandomUnit(rng)*(80f*(float)rng.NextDouble()),rv*(3f+2f*(float)rng.NextDouble()),rng.NextDouble()<.3,100f,true);
            }
        }

        float headRot=LFxAngle(SafeNormalize(s.Head-c.Chunks[0].Pos));
        for(int i=s.Bubbles.Count-1;i>=0;i--)
        {
            var b=s.Bubbles[i];b.LastPos=b.Pos;b.LastLife=b.Life;
            b.Vel=LFxSlerp(b.Vel,LRandomUnit(rng),.2f);
            b.Life-=1f/Math.Max(1,b.LifeTime);if(b.Life<=0f){s.Bubbles.RemoveAt(i);continue;}
            if(b.FreeFloating&&rng.NextDouble()<.5)b.Hollow=rng.NextDouble()<.5;
            if(IsSolid(b.Pos,doc,false))b.LifeTime=Math.Min(1,b.LifeTime-5);
            if(IsWater(b.Pos,doc)){b.Vel*=.9f;b.Vel.Y+=4f;}
            float stick=Math.Max(b.Stickiness,InvLerp(4f,14f,s.HeadVel.Length()));
            if(b.StuckToOrigin)
            {
                Vector2 p2=s.Head+LFxRotate(b.OriginPoint,headRot);b.LiberatedOriginVel=p2-b.LiberatedOrigin;b.LiberatedOrigin=p2;b.LastLiberatedOrigin=p2;
                if(b.Life<.5f||rng.NextDouble()<1f/(10f+stick*80f)||Vector2.Distance(b.Pos,p2)>=10f+90f*stick)b.StuckToOrigin=false;
            }
            else if(!b.FreeFloating)
            {
                b.LastLiberatedOrigin=b.LiberatedOrigin;Vector2 dir=SafeNormalize(b.Pos-b.LiberatedOrigin);float target=Lerp(Vector2.Distance(b.LiberatedOrigin,b.Pos),10f,.5f);
                b.LiberatedOriginVel=Vector2.Lerp(b.LiberatedOriginVel,dir*target,.7f);b.LiberatedOrigin+=b.LiberatedOriginVel;
                if(Vector2.Distance(b.LiberatedOrigin,b.Pos)<5f){b.Vel=Vector2.Lerp(b.Vel,b.LiberatedOriginVel,.3f);b.LifeWhenFree=b.Life;b.FreeFloating=true;}
            }
            b.Pos+=b.Vel;
        }

        // CyanLizardSmoke.CyanLizardParticle + SpriteSmoke core integration.
        for(int i=s.Smoke.Count-1;i>=0;i--)
        {
            var sm=s.Smoke[i];sm.LastPos=sm.Pos;sm.LastLife=sm.Life;sm.LastLingerPos=sm.LingerPos;sm.LastStretched=sm.Stretched;
            sm.Life-=1f/Math.Max(1f,sm.LifeTime);if(sm.Life<=0f){s.Smoke.RemoveAt(i);continue;}
            float speed=Math.Max(.001f,sm.Vel.Length());if(sm.Blizzard)sm.Vel*=sm.Shield?.92f:.99f;else sm.Vel*=.7f+.3f/MathF.Sqrt(speed);sm.MoveDir+=Lerp(-1f,1f,(float)rng.NextDouble())*50f;
            if(sm.Blizzard&&sm.Shield)
            {
                Vector2 from=c.Chunks[1].Pos+LRandomUnit(rng)*(20f*(float)rng.NextDouble()),v=SafeNormalize(sm.Pos-from);sm.Vel+=new Vector2(-v.Y,v.X)*(s.BlizzardShieldSpin*.9f);if(Vector2.Distance(c.Chunks[1].Pos,sm.Pos)>20f)sm.Vel-=v*1.2f;if(s.BlizzardBeamTimer>0){sm.Vel-=v*3f;if(Vector2.Distance(c.Chunks[1].Pos,sm.Pos)<40f){s.Smoke.RemoveAt(i);continue;}}
            }
            sm.Pos+=sm.Vel;
            if(IsWater(sm.Pos,doc)&&doc!=null&&doc.HasWater)sm.Pos.Y=(doc.WaterLevel+1)*TileSize;
            sm.Counter++;
            if((!sm.Shield||sm.Life<.5f)&&IsSolid(sm.Pos,doc,false)&&!IsSolid(sm.LastPos,doc,false))
            {
                Vector2 tryX=new(sm.LastPos.X,sm.Pos.Y),tryY=new(sm.Pos.X,sm.LastPos.Y);
                if(!IsSolid(tryX,doc,false)){sm.Pos=tryX;sm.Vel.X=-sm.Vel.X;}
                else if(!IsSolid(tryY,doc,false)){sm.Pos=tryY;sm.Vel.Y=-sm.Vel.Y;}else{sm.Pos=sm.LastPos;sm.Vel*=-.3f;}
            }
            if(i+1<s.Smoke.Count){var next=s.Smoke[i+1];Vector2 mid=(sm.Vel+next.Vel)*.5f;sm.Vel=Vector2.Lerp(sm.Vel,mid,.7f);next.Vel=Vector2.Lerp(next.Vel,mid,.7f);sm.LingerPos=next.Pos;}else sm.LingerPos=sm.LastPos;
            sm.Stretched=InvLerp(60f,200f,Vector2.Distance(sm.Pos,sm.LingerPos));
        }
        for(int i=s.JumpLights.Count-1;i>=0;i--){var j=s.JumpLights[i];j.LastLife=j.Life;j.Life-=1f/Math.Max(1f,j.LifeTime);if(j.Life<=0f)s.JumpLights.RemoveAt(i);}
    }
}
