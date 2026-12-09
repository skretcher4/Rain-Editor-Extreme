using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Watcher/SaltFlakes.cs source runtime.  This is deliberately separate from SkyDandelions even
// though the two CosmeticSprite implementations share part of their free-particle integrator:
// SaltFlakes has a different SpawnChance multiplier/cadence, procedural SaltFlake shader, shadow
// sprite, DandelionPatch-attached SaltFlakeStalk, water snap and WindRect participation.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class DecorSaltFlake
    {
        public Vector2 Pos,LastPos,Vel,DriftDir;
        public float LastHealth=1f,Health=1f,Depth,LastRotation,Rotation;
        public Vector3 Individual;
        public bool Stuck,Dead,WindRectAfterSelf,JustSpawned;
    }
    private sealed class DecorSaltStalk
    {
        public DecorSaltFlake Flake;
        public Vector2 Base,Tip,LastTip,StalkDir;
        public float Length,Straight,LastStraight;
        public int Segs;
        public bool Dead;
    }
    private sealed class DecorSaltState
    {
        public string Signature="";
        public double LastTime=-1,LastSignatureCheck=-1;
        public int LastStateRevision=int.MinValue;
        public string CachedSignature="";
        public float Carry,Wait,Amount,SpawnChance;
        public uint Rng=1;
        public readonly List<DecorSaltFlake> Flakes=new();
        public readonly List<DecorSaltStalk> Stalks=new();
    }
    private readonly DecorSaltState decorSalt=new();

    private void ResetSalt()
    {
        decorSalt.Signature="";decorSalt.CachedSignature="";decorSalt.LastTime=-1;decorSalt.LastSignatureCheck=-1;decorSalt.LastStateRevision=int.MinValue;decorSalt.Carry=0;decorSalt.Wait=0;decorSalt.Amount=0;decorSalt.SpawnChance=0;
        decorSalt.Rng=1;decorSalt.Flakes.Clear();decorSalt.Stalks.Clear();
    }

    private static float DecorSaltSpawnChance(float amount,RuntimeAtmosphereLayer at)
    {
        // SaltFlakes.SpawnChance. Watcher.cfgReduceFallingParticles is a process-wide mod option and
        // has no authored RoomSettings/DevTools field, so the standalone preview uses the vanilla
        // option-off multiplier 1 while preserving the rain-cycle/global-rain terms exactly.
        float elapsed=at==null?.5f:at.CycleElapsed01;
        float proximity=Math.Clamp(MathF.Abs(elapsed-.5f)/.5f,0f,1f);
        float globalRain=at==null?0f:Math.Clamp(at.GlobalRainIntensity,0f,1f);
        return Math.Clamp(amount*MathF.Pow(Math.Max(0f,1f-proximity),.15f)*(1f-MathF.Pow(globalRain,.1f)),0f,1f);
    }

    private static string SaltGeometrySignature(LevelDocument doc,IntegratedDevToolsState state)
    {
        unchecked
        {
            uint h=2166136261u;
            void Mix(uint v){h^=v;h*=16777619u;}
            Mix((uint)(doc?.Width??0));Mix((uint)(doc?.Height??0));
            if(doc!=null)
            {
                // Constructor free-flake population rejects solid random tiles.  Hash the source
                // terrain so a live geometry edit behaves like recreating the Room/SaltFlakes owner.
                for(int y=0;y<doc.Height;y++)for(int x=0;x<doc.Width;x++)
                    Mix(WorldSolid(doc,new Vector2(x*20f+10f,y*20f+10f))?1u:0u);
            }
            if(state?.Objects!=null)foreach(var o in state.Objects)
            {
                if(o==null||!o.Type.Equals("DandelionPatch",StringComparison.OrdinalIgnoreCase))continue;
                Mix((uint)BitConverter.SingleToInt32Bits(o.Pos.X));Mix((uint)BitConverter.SingleToInt32Bits(o.Pos.Y));
                Mix((uint)BitConverter.SingleToInt32Bits(o.Handle.X));Mix((uint)BitConverter.SingleToInt32Bits(o.Handle.Y));
            }
            return h.ToString("X8",CultureInfo.InvariantCulture);
        }
    }

    private DecorSaltFlake NewSaltFlake(ref uint rng,Vector2 pos,bool playLayerOnly,bool windRectAfterSelf,bool justSpawned=false)
    {
        var f=new DecorSaltFlake{Pos=pos,LastPos=pos,DriftDir=DecorRandomUnit(ref rng),LastHealth=1f,Health=1f,
            Individual=new Vector3(Next01(ref rng),Next01(ref rng),Next01(ref rng)),WindRectAfterSelf=windRectAfterSelf,JustSpawned=justSpawned};
        if(playLayerOnly||Next01(ref rng)<.2f)f.Depth=0f;
        else if(Next01(ref rng)<.5f)f.Depth=-.5f*Next01(ref rng);
        else f.Depth=MathF.Pow(Next01(ref rng),1.5f)*5f;
        return f;
    }

    private DecorSaltStalk NewSaltStalk(LevelDocument doc,DecorSaltFlake flake,int roomIndex)
    {
        Vector2 b=new(flake.Pos.X,MathF.Floor(flake.Pos.Y/20f)*20f+10f-11f);
        if(!WorldSolid(doc,b))b.Y-=20f;
        float len=Vector2.Distance(b,flake.Pos);
        return new DecorSaltStalk{Flake=flake,Base=b,Length=len,Segs=Math.Clamp((int)(len/2f),2,15),
            StalkDir=DegVec(Lerp(-45f,45f,Seeded01((int)b.X+(int)b.Y+roomIndex)))};
    }

    private void InitSalt(LevelDocument doc,IntegratedDevToolsState state,float amount,float spawnChance,string signature)
    {
        ResetSalt();decorSalt.Signature=signature;decorSalt.Amount=amount;decorSalt.SpawnChance=spawnChance;
        decorSalt.Rng=StableStringHash("SaltFlakes:"+(doc?.FilePath??"")+":"+signature);
        if(doc==null)return;

        // Constructor: for(int index=0; index < TileW*TileH*20*SpawnChance*2/1000; ++index).
        float initial=doc.Width*doc.Height*20f*spawnChance*2f/1000f;
        for(int i=0;i<initial;i++)
        {
            int tx=Math.Clamp((int)(Next01(ref decorSalt.Rng)*doc.Width),0,Math.Max(0,doc.Width-1));
            int ty=Math.Clamp((int)(Next01(ref decorSalt.Rng)*doc.Height),0,Math.Max(0,doc.Height-1));
            Vector2 center=new(tx*20f+10f,ty*20f+10f);
            if(WorldSolid(doc,center))continue;
            center+=new Vector2(20f*Next01(ref decorSalt.Rng)-10f,20f*Next01(ref decorSalt.Rng)-10f);
            decorSalt.Flakes.Add(NewSaltFlake(ref decorSalt.Rng,center,false,false));
        }

        // Constructor DandelionPatch scan.  Rain World's seed begins at abstractRoom.index; the
        // standalone single-room preview has no AbstractRoom identity, so use its stable room-file
        // hash as the deterministic adapter and keep every subsequent SeededRandom index literal.
        int roomIndex=unchecked((int)StableStringHash(doc.FilePath??"Rain Editor Xtreme"));
        int seededIndex=roomIndex;
        if(state?.Objects!=null)foreach(var o in state.Objects)
        {
            if(o==null||!o.Type.Equals("DandelionPatch",StringComparison.OrdinalIgnoreCase))continue;
            float rad=Math.Max(0f,o.Handle.Length());int tileX=(int)MathF.Floor(o.Pos.X/20f),tileY=(int)MathF.Floor(o.Pos.Y/20f),rr=(int)(rad/20f);
            for(int x=tileX-rr;x<=tileX+rr;x++)for(int y=tileY-rr;y<=tileY+rr;y++)
            {
                if(x<=0||x>=doc.Width||y<=0||y>=doc.Height)continue;
                Vector2 center=new(x*20f+10f,y*20f+10f);
                bool here=WorldSolid(doc,center),above=WorldSolid(doc,center+new Vector2(0,20)),below=WorldSolid(doc,center-new Vector2(0,20));
                bool left=WorldSolid(doc,center-new Vector2(20,0)),right=WorldSolid(doc,center+new Vector2(20,0));
                if(here||above||!below||(left&&right))continue;
                float num1=InverseLerp(rad,rad/3f,Vector2.Distance(o.Pos,center))*LerpMapClamped(rad,40f,200f,.5f,1f);
                for(int k=0;k<3f*num1;k++)
                {
                    if(Seeded01(seededIndex)<MathF.Pow(Math.Max(0f,num1),.5f))
                    {
                        float num2=.1f+.9f*MathF.Pow(Seeded01(seededIndex+1000),Lerp(.5f,2.5f,num1));
                        Vector2 p=center+new Vector2(Seeded01(seededIndex-1000)*20f-10f,num2*30f-10f);
                        var flake=NewSaltFlake(ref decorSalt.Rng,p,true,false);flake.Stuck=true;
                        var stalk=NewSaltStalk(doc,flake,roomIndex);
                        // Source adds stalk to Room updateList before the flake.
                        decorSalt.Stalks.Add(stalk);decorSalt.Flakes.Add(flake);
                    }
                    seededIndex++;
                }
            }
        }
    }

    private static bool SaltViewedByAnyCamera(LevelDocument doc,Vector2 p,float margin,int viewW,int viewH)
    {
        if(doc?.Cameras==null||doc.Cameras.Count==0)return true;
        for(int i=0;i<doc.Cameras.Count;i++)
        {
            Vector2 c=RainWorldRoomSpace.RuntimeCameraOrigin(doc,i);
            // Room.ViewedByAnyCamera tests each camera.pos against rCam.sSize plus the caller margin.
            if(p.X>=c.X-margin&&p.X<=c.X+viewW+margin&&p.Y>=c.Y-margin&&p.Y<=c.Y+viewH+margin)return true;
        }
        return false;
    }

    private void StepSaltStalks(LevelDocument doc,int viewW,int viewH)
    {
        var cr=RainWorldCreatureRuntime.Active;
        for(int i=decorSalt.Stalks.Count-1;i>=0;i--)
        {
            var s=decorSalt.Stalks[i];if(s.Dead){decorSalt.Stalks.RemoveAt(i);continue;}
            var flake=s.Flake;
            if(flake!=null&&!flake.Dead)
            {
                Vector2 target=s.Base+new Vector2(0,s.Length);flake.Vel+=(target-flake.Pos)*.05f;
                float dist=Vector2.Distance(flake.Pos,s.Base);
                if(dist>=s.Length&&dist>.000001f)
                {
                    Vector2 dir=(s.Base-flake.Pos)/dist;float over=dist-s.Length;flake.Pos+=over*dir;flake.Vel+=over*dir;
                }
                if(SaltViewedByAnyCamera(doc,flake.Pos,100f,viewW,viewH)&&cr!=null)
                {
                    bool detached=false;
                    foreach(var c in cr.Creatures)
                    {
                        if(c==null)continue;
                        foreach(var ch in c.Chunks)
                        {
                            if(Vector2.Distance(ch.Pos,flake.Pos)>=ch.Rad+3f)continue;
                            Vector2 b=ch.Pos-ch.LastPos;
                            flake.Vel=Vector2.Lerp(flake.Vel,b,Next01(ref decorSalt.Rng));
                            if(Next01(ref decorSalt.Rng)<InverseLerp(1f,8f,b.Length()))
                            {
                                flake.Vel+=SafeNormalize(flake.Pos-ch.Pos,Vector2.UnitY)*(b.Length()*.5f)+b*.5f;
                                flake.Stuck=false;s.Tip=s.LastTip=flake.Pos;s.Flake=null;detached=true;break;
                            }
                        }
                        if(detached)break;
                    }
                }
            }
            else
            {
                s.Flake=null;s.LastTip=s.Tip;s.Tip=Vector2.Lerp(s.Tip,s.Base,.1f);s.LastStraight=s.Straight;s.Straight=Math.Min(1f,s.Straight+Next01(ref decorSalt.Rng)/15f);
                if(Vector2.Distance(s.Tip,s.Base)<1f)s.Dead=true;
            }
        }
    }

    private void ApplySaltWindRect(DecorSaltFlake f,double clock)
    {
        if(GPWindPoint(IntegratedDevToolsRuntime.State,f.Pos,clock,out float target))
        {
            // WindRect.Update on SaltFlake uses ApplyWind(..., force1=.02), without BodyChunk overlap.
            if(MathF.Sign(f.Vel.X)!=MathF.Sign(target)||MathF.Abs(f.Vel.X)<=MathF.Abs(target))f.Vel.X=Lerp(f.Vel.X,target,.02f);
        }
    }

    private void StepSaltFlakes(LevelDocument doc,RuntimeAtmosphereLayer at,double clock)
    {
        Vector2 wind=DecorWindDirection(IntegratedDevToolsRuntime.State);
        for(int i=decorSalt.Flakes.Count-1;i>=0;i--)
        {
            var f=decorSalt.Flakes[i];if(f.Dead){decorSalt.Flakes.RemoveAt(i);continue;}
            // Room.Update walks updateList backwards. A flake appended by SaltFlakes.Update is beyond
            // the current update index and therefore receives neither SaltFlake.Update nor WindRect
            // until the next room tick. Constructor/Dandelion flakes start with JustSpawned=false.
            if(f.JustSpawned){f.JustSpawned=false;continue;}
            f.LastRotation=f.Rotation;f.Vel*=.9f;f.DriftDir=SafeNormalize(f.DriftDir+DecorRandomUnit(ref decorSalt.Rng)*.2f,Vector2.UnitY);
            if(!f.Stuck){f.Vel+=f.DriftDir*.1f;f.Rotation-=f.Vel.X*4f;}
            f.Vel.Y+=.2f;if(!f.WindRectAfterSelf)ApplySaltWindRect(f,clock);f.LastPos=f.Pos;
            f.Pos+=(f.Vel+(!f.Stuck?wind*.05f:Vector2.Zero))/(f.Depth+1f);f.LastHealth=f.Health;
            if(MathF.Abs(f.Depth)<.000001f)
            {
                if(WorldSolid(doc,f.Pos))
                {
                    if(!WorldSolid(doc,f.LastPos))f.Pos=f.LastPos;f.Health-=.0333333351f;
                    if(f.LastHealth<0f){f.Dead=true;continue;}
                }
                else f.Health=Math.Min(1f,f.Health+1f/70f);
                if(at?.Water!=null&&at.Water.PointSubmerged(f.Pos))f.Pos.Y=at.Water.DetailedWaterLevel(f.Pos);
            }
            if(wind==Vector2.Zero)
            {
                if(f.Pos.Y>doc.Height*20f+300f)f.Dead=true;
            }
            else if(f.Pos.X<-300f||f.Pos.Y<-150f||f.Pos.X>doc.Width*20f+300f||f.Pos.Y>doc.Height*20f+150f)f.Dead=true;
            // Constructor flakes/stalk-bound flakes were inserted before placed-object WindRect, so reverse
            // Room.Update runs WindRect before their self-update. Runtime-spawned flakes are appended
            // after WindRect and, from their next tick onward, self-update before WindRect.
            if(f.WindRectAfterSelf&&!f.Dead)ApplySaltWindRect(f,clock);
        }
        for(int i=decorSalt.Stalks.Count-1;i>=0;i--)
        {
            var s=decorSalt.Stalks[i];if(s.Flake!=null&&s.Flake.Dead){s.Tip=s.LastTip=s.Flake.Pos;s.Flake=null;}
            if(s.Dead)decorSalt.Stalks.RemoveAt(i);
        }
    }

    private void SpawnSaltFlakes(LevelDocument doc)
    {
        Vector2 wind=DecorWindDirection(IntegratedDevToolsRuntime.State);float pw=doc.Width*20f,ph=doc.Height*20f;
        if(wind==Vector2.Zero)
        {
            decorSalt.Flakes.Add(NewSaltFlake(ref decorSalt.Rng,new Vector2(Lerp(-150,pw+150,Next01(ref decorSalt.Rng)),-100),false,true,true));
            return;
        }
        if(wind.X>10f)decorSalt.Flakes.Add(NewSaltFlake(ref decorSalt.Rng,new Vector2(-250,Lerp(-100,ph+100,Next01(ref decorSalt.Rng))),false,true,true));
        else if(wind.X<10f)decorSalt.Flakes.Add(NewSaltFlake(ref decorSalt.Rng,new Vector2(pw+250,Lerp(-100,ph+100,Next01(ref decorSalt.Rng))),false,true,true));
        if(wind.Y>-30f)decorSalt.Flakes.Add(NewSaltFlake(ref decorSalt.Rng,new Vector2(Lerp(-150,pw+150,Next01(ref decorSalt.Rng)),-100),false,true,true));
        else if(wind.Y<-50f)decorSalt.Flakes.Add(NewSaltFlake(ref decorSalt.Rng,new Vector2(Lerp(-150,pw+150,Next01(ref decorSalt.Rng)),ph+100),false,true,true));
    }

    private bool EnsureSalt(LevelDocument doc,IntegratedDevToolsState state,RuntimeAtmosphereLayer at,int viewW,int viewH)
    {
        if(!DecorEffectPresent(state,"Salt Flakes")){ResetSalt();return false;}
        float amount=Math.Clamp(DecorEffectAmount(state,"Salt Flakes"),0f,1f),spawn=DecorSaltSpawnChance(amount,at);double now=at?.RuntimeTime??0;
        int stateRev=state?.Revision??int.MinValue;
        if(string.IsNullOrEmpty(decorSalt.CachedSignature)||decorSalt.LastSignatureCheck<0||now-decorSalt.LastSignatureCheck>=.25||stateRev!=decorSalt.LastStateRevision)
        {
            decorSalt.CachedSignature=SaltGeometrySignature(doc,state);decorSalt.LastSignatureCheck=now;decorSalt.LastStateRevision=stateRev;
        }
        string sig=decorSalt.CachedSignature;if(decorSalt.Signature!=sig)InitSalt(doc,state,amount,spawn,sig);
        decorSalt.Amount=amount;decorSalt.SpawnChance=spawn;
        if(decorSalt.LastTime<0)decorSalt.LastTime=now;decorSalt.Carry+=(float)(Math.Clamp(now-decorSalt.LastTime,0,.25)*40.0);decorSalt.LastTime=now;int steps=Math.Min(10,(int)decorSalt.Carry);decorSalt.Carry-=steps;
        for(int z=0;z<steps;z++)
        {
            if(decorSalt.Wait>0)decorSalt.Wait-=1f;
            else{decorSalt.Wait+=Lerp(30f,.4f,amount)/2f;if(Next01(ref decorSalt.Rng)<spawn)SpawnSaltFlakes(doc);}
            // Constructor adds SaltFlakeStalk before its SaltFlake, but Room.Update walks the list backwards:
            // the flake updates first and the stalk spring/collision response runs afterwards.
            StepSaltFlakes(doc,at,now*40.0-z);StepSaltStalks(doc,viewW,viewH);
        }
        RuntimeObjectLog.WriteOnceInterpolated("RUNTIME","Salt Flakes","RoomEffect","Watcher/SaltFlakes.cs",$"0.3.311 source runtime: SpawnChance/cycle/globalRain, ctor population, DandelionPatch stuck flakes+stalks, 40Hz free/stuck physics, terrain health, water snap, WindDirection + WindRect, exact source odd thresholds x<10/y>-30/y<-50; flakes={decorSalt.Flakes.Count}, stalks={decorSalt.Stalks.Count}, spawnChance={spawn:0.###}");
        return true;
    }

    private static float SaltFlakeScale(DecorSaltFlake f,float ts)
    {
        float health=Lerp(f.LastHealth,f.Health,ts);
        return MathF.Pow(Math.Max(0f,health*20f),.2f)/Math.Max(.0001f,1f+f.Depth*.4f)*.5f;
    }

    private bool DrawSaltFlake(CommandList cl,LevelDocument doc,DecorSaltFlake f,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,bool shadow)
    {
        float ts=Math.Clamp(decorSalt.Carry,0f,1f),scale=SaltFlakeScale(f,ts);if(f.Dead||(!shadow&&scale<=0))return false;
        Vector2 p=Vector2.Lerp(f.LastPos,f.Pos,ts);if(shadow)
        {
            if(f.Depth>=0)return false;float q=InverseLerp(0f,-.5f,f.Depth),ang=((doc?.LightAngle??180f)+90f)*MathF.PI/180f;
            Vector2 light=new(MathF.Cos(ang),MathF.Sin(ang));p+=new Vector2(q*light.X*15f,q*-light.Y*15f);
        }
        Vector4 col=new(f.Individual.X,f.Individual.Y,0f,f.Depth>0?0f:1f);float rot=Lerp(f.LastRotation,f.Rotation,ts);
        // SaltFlake.DrawSprites only updates sprite[0] scale. The shadow FSprite keeps Futile's
        // default scale=1 for its entire life; do not mirror the main flake health/depth scale.
        float sx=shadow?1f:scale*(1f+f.Individual.Z*.3f),sy=shadow?1f:scale;
        return DrawDecorBgSprite(cl,"Futile_White",p,sx,sy,col,shadow?17:16,Vector4.Zero,Vector4.One,(float)(at?.ShaderRainTime??0),1,cx,cy,W,H,.5f,.5f,0,rot);
    }

    private bool RenderSaltShadows(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        if(!EnsureSalt(doc,state,at,W,H))return false;bool any=false;
        foreach(var f in decorSalt.Flakes)if(f.Depth<0&&!f.Dead)any|=DrawSaltFlake(cl,doc,f,cx,cy,W,H,at,true);
        return any;
    }

    private bool RenderSaltStalks(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,byte[] pal)
    {
        float ts=Math.Clamp(decorSalt.Carry,0f,1f);bool any=false;Vector4 root=PalettePixel(pal,5,2);
        foreach(var s in decorSalt.Stalks)
        {
            if(s.Dead||s.Segs<2)continue;Vector2 B=s.Flake==null?Vector2.Lerp(s.LastTip,s.Tip,ts):Vector2.Lerp(s.Flake.LastPos,s.Flake.Pos,ts);
            float width=.5f,num2=1f-Lerp(s.LastStraight,s.Straight,ts);Vector2 a=s.Base;var vv=new List<ColorVertex>(s.Segs*4);var ii=RRLongIndices(s.Segs);
            for(int seg=0;seg<s.Segs;seg++)
            {
                float q=seg/(float)(s.Segs-1);Vector2 bend=s.StalkDir*(s.Length*.5f*num2);Vector2 b=Bezier(s.Base,s.Base+bend,B,B-bend,q);
                Vector2 norm=SafeNormalize(a-b,Vector2.UnitY),perp=new(-norm.Y,norm.X);float n3=Vector2.Distance(a,b)/5f;Vector2[] p={a-norm*n3-perp*width,a-norm*n3+perp*width,b+norm*n3-perp*width,b+norm*n3+perp*width};
                for(int k=0;k<4;k++){int index=seg*4+k;Vector4 c=Lerp(root,Vector4.One,index/(float)Math.Max(1,s.Segs*4-1));vv.Add(new ColorVertex(ToClip(p[k],cx,cy,W,H),c));}
                a=b;
            }
            DrawShapes(cl,vv,ii);any=true;
        }
        return any;
    }

    private bool RenderSaltMidgroundItems(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        if(!EnsureSalt(doc,state,at,W,H))return false;bool any=RenderSaltStalks(cl,doc,cx,cy,W,H,pal);
        foreach(var f in decorSalt.Flakes)if(MathF.Abs(f.Depth)<.000001f&&!f.Dead)any|=DrawSaltFlake(cl,doc,f,cx,cy,W,H,at,false);
        return any;
    }

    private bool RenderSaltForeground(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        if(!EnsureSalt(doc,state,at,W,H))return false;bool any=false;
        foreach(var f in decorSalt.Flakes)if(MathF.Abs(f.Depth)>.000001f&&!f.Dead)any|=DrawSaltFlake(cl,doc,f,cx,cy,W,H,at,false);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","Salt Flakes","RoomEffect","Watcher/SaltFlakes.cs + SaltFlake.shader",$"Source container split active: SaltFlakeShadow=Shadows, SaltFlakeStalk=Midground, depth0 SaltFlake=Items, nonzero depth SaltFlake=Foreground; procedural flake/shadow shader port active. SaltFlake/SaltFlakeShadow now sample the camera-global _GameplayRippleMask before fragment output, matching _RippleClip.cginc default branch (channel Y > .2 discard).");
        return any;
    }
}
