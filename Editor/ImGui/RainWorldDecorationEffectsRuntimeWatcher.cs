using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.321 - source ports for the remaining Decoration RoomEffects whose owners are
// ordinary UpdatableAndDeletable/CosmeticSprite systems. Source: MoreSlugcats.ColdRoom,
// SandPuffSpawner and SentientRotSpores + RotParticle.compute/RotParticleMesh.shader.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class DecorColdBreath
    {
        public Vector2 Pos,LastPos,Vel; public float Life,LifeTime,StartAlpha,Rotation; public string Sprite="Pebble1"; public bool JustSpawned=true;
    }
    private sealed class DecorColdState
    {
        public double LastTime=-1; public float Carry; public uint Rng=1;
        public readonly Dictionary<int,float> Breath=new(); public readonly List<DecorColdBreath> Items=new();
    }
    private readonly DecorColdState decorCold=new();

    private sealed class DecorSandPuff
    {
        public Vector2 Pos,LastPos,Motion=new(0,-.25f); public float Life=1,LastLife=1,LifeTime,Size; public bool JustSpawned=true;
    }
    private sealed class DecorSandState
    {
        public double LastTime=-1; public float Carry; public uint Rng=1;
        public readonly List<DecorSandPuff> Puffs=new();
    }
    private readonly DecorSandState decorSand=new();

    private sealed class DecorRotParticle
    {
        public Vector2 Pos,Prev; public float Rot,PrevRot,YRot,PrevYRot; public int Lifetime; public string Sprite="Pebble1";
    }
    private sealed class DecorRotState
    {
        public float InitialAmount=-1,LastAmount; public int HideAmount; public double LastTime=-1; public float Carry; public uint Rng=1; public int Clock;
        public readonly List<DecorRotParticle> Items=new();
    }
    private readonly DecorRotState decorRot=new();

    private static Vector2 DecorRandomUnit(ref uint rng)
    {
        float a=Next01(ref rng)*MathF.PI*2f;return new Vector2(MathF.Cos(a),MathF.Sin(a));
    }

    private void ResetCold()
    {
        decorCold.LastTime=-1;decorCold.Carry=0;decorCold.Breath.Clear();decorCold.Items.Clear();
    }
    private void StepCold(LevelDocument doc)
    {
        // PlayerGraphics.Update advances breath by 1/Lerp(60,15,pow(aerobic,1.5)). The standalone
        // Slugcat runtime has no aerobic/sleep/bodyMode graphics state, so use the exact aerobic=0
        // awake increment (1/60) while retaining ColdRoom's sine-crossing/spawn/velocity/lifetime math.
        var cr=RainWorldCreatureRuntime.Active;var live=new HashSet<int>();
        if(cr!=null)foreach(var c in cr.Creatures)
        {
            if(c==null||c.Dead||c.Template?.Type!="Slugcat"||c.MainChunk==null)continue;float creatureSubmersion=c.Chunks.Count>0?c.Chunks.Average(ch=>ch.Submersion):0f;if(creatureSubmersion>=.5f)continue;
            live.Add(c.Id);float last=decorCold.Breath.TryGetValue(c.Id,out var b)?b:0f,bn=last+1f/60f;decorCold.Breath[c.Id]=bn;
            float n1=MathF.Sin(bn*MathF.PI*2f),n2=MathF.Sin(last*MathF.PI*2f);
            if(!(n1<n2&&n1<.5f&&n1>-.5f))continue;
            var ch=c.MainChunk;float face=MathF.Abs(ch.Vel.X)>.05f?MathF.Sign(ch.Vel.X):(c.Chunks.Count>1&&MathF.Abs(c.Chunks[0].Pos.X-c.Chunks[1].Pos.X)>.05f?MathF.Sign(c.Chunks[0].Pos.X-c.Chunks[1].Pos.X):1f);
            Vector2 look=new(face,0),v1=look*8f,v2=new(0,5);Vector2 pos=ch.Pos+v2+v1;
            // ColdRoom.Update constructs ColdBreath with Custom.RNV() first, then lifetime.
            // ColdBreath.InitiateSprites subsequently consumes the 20% branch roll, optional
            // Random.Range(1,10), then rotation. Keep that source random-consumption order.
            Vector2 vel=DecorRandomUnit(ref decorCold.Rng)*.2f+v1*.1f+ch.Vel*.25f;
            float lt=Next01(ref decorCold.Rng)*20f+5f;bool flat=Next01(ref decorCold.Rng)<.2f;
            string sprite=flat?"Futile_White":"Pebble"+DecorInt(ref decorCold.Rng,1,10).ToString();
            float rotation=Next01(ref decorCold.Rng)*360f;
            // startAlpha is field-default 0 for HologramBothSides. FlatLight sets .5 during
            // InitiateSprites; both become 1 in ColdBreath.Update on the following room tick.
            decorCold.Items.Add(new DecorColdBreath{Pos=pos,LastPos=pos,Vel=vel,Life=lt,LifeTime=lt,StartAlpha=flat?.5f:0f,Rotation=rotation,Sprite=sprite});
        }
        foreach(int id in decorCold.Breath.Keys.Where(x=>!live.Contains(x)).ToArray())decorCold.Breath.Remove(id);
        for(int i=decorCold.Items.Count-1;i>=0;i--){var q=decorCold.Items[i];if(q.JustSpawned){q.JustSpawned=false;continue;}q.LastPos=q.Pos;q.Pos+=q.Vel;q.Vel-=q.Vel*.1f;q.StartAlpha=1f;q.Life-=1;if(q.Life<=0)decorCold.Items.RemoveAt(i);}
    }
    private bool DrawColdBreathSprite(CommandList cl,DecorColdBreath q,Vector2 world,Vector4 color,float rain,float cx,float cy,int W,int H)
    {
        // ColdRoom.ColdBreath.InitiateSprites has two genuinely different shader paths:
        //   20% Futile_White (16x16) + FlatLight
        //   80% Pebble1..9 + HologramBothSides
        // Preserve FSprite TexturePacker trim/source dimensions rather than routing both through texPipe.
        bool flat=q.Sprite.Equals("Futile_White",StringComparison.OrdinalIgnoreCase);
        TextureView view;float sourceW,sourceH,rectX,rectY,rectW,rectH;
        if(flat){view=extraWhiteView;sourceW=sourceH=rectW=rectH=16f;rectX=rectY=0f;}
        else if(atlasCache.TryGetLoaded(q.Sprite,out var e)&&e?.View!=null){view=e.View;sourceW=e.SourceW;sourceH=e.SourceH;rectX=e.RectX;rectY=e.RectY;rectW=e.RectW;rectH=e.RectH;}
        else return false;
        if(view==null)return false;
        float tx=-.5f*sourceW,ty=-.5f*sourceH,lx=tx+rectX,ly=ty+(sourceH-rectY-rectH);
        float a=-q.Rotation*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a);
        Vector2 R(float x,float y){Vector2 z=new(x,y);return new Vector2(z.X*cs-z.Y*sn,z.X*sn+z.Y*cs)+world;}
        Vector2[] wp={R(lx,ly+rectH),R(lx+rectW,ly+rectH),R(lx+rectW,ly),R(lx,ly)};
        float minX=float.MaxValue,minY=float.MaxValue,maxX=float.MinValue,maxY=float.MinValue;
        for(int i=0;i<4;i++){float sx=(wp[i].X-cx)/Math.Max(1,W),sy=(wp[i].Y-cy)/Math.Max(1,H);minX=Math.Min(minX,sx);minY=Math.Min(minY,sy);maxX=Math.Max(maxX,sx);maxY=Math.Max(maxY,sy);}
        var v=new List<Pass3Vertex>(4){P3V(wp[0],new(0,1),color,wp[0]/20f,cx,cy,W,H),P3V(wp[1],new(1,1),color,wp[1]/20f,cx,cy,W,H),P3V(wp[2],new(1,0),color,wp[2]/20f,cx,cy,W,H),P3V(wp[3],new(0,0),color,wp[3]/20f,cx,cy,W,H)};
        TextureView gameplayRipple=flat&&activeCameraIndex>=0?DecorationGameplayRippleMaskView(activeCameraIndex):null;
        TextureView ordinaryRipple=flat&&activeCameraIndex>=0?DecorationRippleMaskView(activeCameraIndex):null;
        return DrawPass3Mesh(cl,v,new List<ushort>{0,1,2,0,2,3},flat?65:66,view,rain,new Vector4(minX,minY,maxX,maxY),false,W,H,extra0Override:gameplayRipple,extra1Override:ordinaryRipple);
    }

    private bool RenderColdness(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        if(!DecorEffectPresent(state,"Coldness")){ResetCold();return false;}
        if(decorCold.Rng==1)decorCold.Rng=StableStringHash("Coldness:"+(doc?.FilePath??""));double now=at?.RuntimeTime??0;if(decorCold.LastTime<0)decorCold.LastTime=now;decorCold.Carry+=(float)(Math.Clamp(now-decorCold.LastTime,0,.25)*40.0);decorCold.LastTime=now;int steps=Math.Min(10,(int)decorCold.Carry);decorCold.Carry-=steps;for(int i=0;i<steps;i++)StepCold(doc);
        bool drew=false;float ts=Math.Clamp(decorCold.Carry,0,1),rain=(float)(at?.ShaderRainTime??now);foreach(var q in decorCold.Items){Vector2 p=Vector2.Lerp(q.LastPos,q.Pos,ts);float alpha=Lerp(0,q.StartAlpha,Math.Clamp((q.Life-ts)/Math.Max(.001f,q.LifeTime),0,1));Vector4 c=new(1,1,1,alpha);drew|=DrawColdBreathSprite(cl,q,p,c,rain,cx,cy,W,H);}RuntimeObjectLog.WriteOnce("RENDER","Coldness","RoomEffect","MoreSlugcats/ColdRoom.cs + FlatLight.shader + Hologram.shader","ColdRoom/ColdBreath 40Hz source port with original random-consumption order, first-frame startAlpha semantics, 20% Futile_White(16x16)+FlatLight and 80% Pebble1..9+HologramBothSides in ForegroundLights. Pebble1..9 are force-preloaded whenever Coldness is present. PlayerGraphics-only aerobic/bodyMode/lookDirection state is not authored by the standalone creature runtime, so preview uses awake aerobic=0 plus runtime facing while preserving the source dependency on a live unsubmerged Slugcat.");return drew;
    }

    private static bool DecorSandAccessibility(LevelDocument doc,Vector2 pos)
    {
        int x=(int)MathF.Floor(pos.X/20f),y=(int)MathF.Floor((pos.Y-20f)/20f);
        return RainWorldTerrainRuntime.TileAccessibility(doc,x,y)==9;
    }
    private void SpawnSand(Vector2 pos,float size,bool snow)
    {
        float life=Lerp(40,120,Next01(ref decorSand.Rng))*Lerp(.5f,1.5f,size);
        // SandPuff.InitiateSprites freezes the constructor motion when room.snow is true, but unlike
        // RoofTopView.DustPuff it deliberately keeps the ordinary Spores shader.
        decorSand.Puffs.Add(new DecorSandPuff{Pos=pos,LastPos=pos,Size=size,LifeTime=life,Motion=snow?Vector2.Zero:new Vector2(0,-.25f)});
    }
    private void StepSand(LevelDocument doc,bool snow)
    {
        var cr=RainWorldCreatureRuntime.Active;
        // SandPuffSpawner iterates room.game.Players and does not test Creature.dead. A realized
        // Slugcat corpse can therefore still kick sand while its chunks satisfy the contact gate.
        if(cr!=null)foreach(var c in cr.Creatures){if(c==null||c.Template?.Type!="Slugcat")continue;for(int i=0;i<c.Chunks.Count;i++)
        {
            var ch=c.Chunks[i];
            if(ch.ContactPoint.Y<0&&ch.TerrainCurveNormal.LengthSquared()>.000001f&&DecorSandAccessibility(doc,ch.Pos))
            {
                float fall=ch.LastPos.Y-ch.Pos.Y;if(ch.LastContactPoint.Y>=0&&fall>5)SpawnSand(ch.Pos+new Vector2(0,-ch.Rad),Lerp(.5f,1f,InverseLerp(5,10,fall)),snow);else if(Next01(ref decorSand.Rng)<.1f&&MathF.Abs(ch.LastPos.X-ch.Pos.X)>3)SpawnSand(ch.Pos+new Vector2(0,-ch.Rad),.25f*Next01(ref decorSand.Rng),snow);
            }
        }}
        for(int i=decorSand.Puffs.Count-1;i>=0;i--){var p=decorSand.Puffs[i];if(p.JustSpawned){p.JustSpawned=false;continue;}p.LastPos=p.Pos;p.Pos.Y+=p.Motion.X;p.Pos.X+=p.Motion.Y;p.LastLife=p.Life;p.Life-=1f/Math.Max(1,p.LifeTime);if(p.LastLife<0)decorSand.Puffs.RemoveAt(i);}
    }
    private Vector4 DecorSandDustColor(IntegratedDevToolsState state,bool light)
    {
        try{var im=LoadTerrainPaletteImage(preparedAssetsRoot,state?.Room?.TerrainPalette);if(im!=null&&im.Pixels.Length>3)return im.Pixels[light?3:2];}catch{}return light?new Vector4(.72f,.68f,.58f,1):new Vector4(.32f,.29f,.25f,1);
    }
    private bool DecorSandLitAtCoordinate(Vector2 world)
    {
        // RoomCamera.LitAtCoordinate: sample the encoded LevelTexture red byte. Pure white is null,
        // and ApplyPalette falls back to currentPalette.darkness < .5 for that case.
        bool? lit=null;
        if(lastLevelPixels!=null&&lastLevelW>0&&lastLevelH>0)
        {
            int x=(int)MathF.Floor(world.X-lastCamX),y=(int)MathF.Floor(world.Y-lastCamY);
            if(x>=0&&y>=0&&x<lastLevelW&&y<lastLevelH)
            {
                int o=(y*lastLevelW+x)*4;
                if(o>=0&&o+2<lastLevelPixels.Length)
                {
                    byte b=lastLevelPixels[o],g=lastLevelPixels[o+1],r=lastLevelPixels[o+2];
                    if(!(r==255&&g==255&&b==255))lit=r>90;
                }
            }
        }
        if(lit.HasValue)return lit.Value;
        float darkness=lastPaletteBytes==null?.5f:Math.Clamp(1f-PalettePixel(lastPaletteBytes,30,7).X,0f,1f);
        return darkness<.5f;
    }
    private bool RenderSandPuffs(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        if(!DecorEffectPresent(state,"SandPuffs")){decorSand.Puffs.Clear();decorSand.LastTime=-1;decorSand.Carry=0;return false;}
        bool snow=state?.Objects?.Any(o=>o!=null&&o.Type.Equals("SnowSource",StringComparison.OrdinalIgnoreCase))==true;
        if(decorSand.Rng==1)decorSand.Rng=StableStringHash("SandPuffs:"+(doc?.FilePath??""));double now=at?.RuntimeTime??0;if(decorSand.LastTime<0)decorSand.LastTime=now;decorSand.Carry+=(float)(Math.Clamp(now-decorSand.LastTime,0,.25)*40.0);decorSand.LastTime=now;int steps=Math.Min(10,(int)decorSand.Carry);decorSand.Carry-=steps;for(int z=0;z<steps;z++)StepSand(doc,snow);
        bool drew=false;float ts=Math.Clamp(decorSand.Carry,0,1);foreach(var p in decorSand.Puffs){Vector2 pos=Vector2.Lerp(p.LastPos,p.Pos,ts);float life=Lerp(p.LastLife,p.Life,ts),sc=10f*MathF.Pow(Math.Max(0,1-life),.35f)*Lerp(.5f,1.5f,p.Size);Vector4 c=DecorSandDustColor(state,DecorSandLitAtCoordinate(pos));c.W=life;drew|=DrawDecorBgSprite(cl,"Futile_White",pos,sc,sc,c,8,Vector4.Zero,Vector4.One,(float)(at?.ShaderRainTime??0),1,cx,cy,W,H,.5f,.5f);}RuntimeObjectLog.WriteOnceInterpolated("RENDER","SandPuffs","RoomEffect","SandPuffSpawner.cs + RoomCamera.LitAtCoordinate + Spores.shader",$"0.3.311 source parity: player contact/AItile.Sand gates, landing+walk probabilities, corpse chunks retained, room.snow={snow} freezes motion at puff sprite-init while shader remains Spores (never SporesSnow), and terrain palette LightDust/DarkDust follows LitAtCoordinate.");return drew;
    }

    private static float Fract(float x)=>x-MathF.Floor(x);
    private static Vector2 RotHash23(Vector3 p)
    {
        float x=Fract(p.X*.1031f),y=Fract(p.Y*.1030f),z=Fract(p.Z*.0973f);float d=x*(y+33.33f)+y*(z+33.33f)+z*(x+33.33f);x+=d;y+=d;z+=d;return new Vector2(Fract((x+y)*z),Fract((x+z)*y));
    }
    private static float Mod289(float x)=>x-MathF.Floor(x/289f)*289f;
    private static Vector4 Mod289(Vector4 x)=>new(Mod289(x.X),Mod289(x.Y),Mod289(x.Z),Mod289(x.W));
    private static Vector4 Perm(Vector4 x)=>Mod289((x*34f+Vector4.One)*x);
    private static Vector4 TaylorInv(Vector4 r)=>new Vector4(1.79284291400159f)-.85373472095314f*r;
    private static Vector4 Floor4(Vector4 x)=>new(MathF.Floor(x.X),MathF.Floor(x.Y),MathF.Floor(x.Z),MathF.Floor(x.W));
    private static Vector4 Abs4(Vector4 x)=>new(MathF.Abs(x.X),MathF.Abs(x.Y),MathF.Abs(x.Z),MathF.Abs(x.W));
    private static Vector4 Max4(Vector4 x,float y)=>new(Math.Max(x.X,y),Math.Max(x.Y,y),Math.Max(x.Z,y),Math.Max(x.W,y));
    private static Vector3 Step3(Vector3 edge,Vector3 x)=>new(x.X>=edge.X?1:0,x.Y>=edge.Y?1:0,x.Z>=edge.Z?1:0);
    private static Vector4 Step4(Vector4 edge,Vector4 x)=>new(x.X>=edge.X?1:0,x.Y>=edge.Y?1:0,x.Z>=edge.Z?1:0,x.W>=edge.W?1:0);
    private static float RotNoise(Vector3 v)
    {
        const float Cx=1f/6f,Cy=1f/3f;float d=(v.X+v.Y+v.Z)*Cy;Vector3 i=new(MathF.Floor(v.X+d),MathF.Floor(v.Y+d),MathF.Floor(v.Z+d));float di=(i.X+i.Y+i.Z)*Cx;Vector3 x0=v-i+new Vector3(di);
        Vector3 g=Step3(new Vector3(x0.Y,x0.Z,x0.X),x0),l=Vector3.One-g;Vector3 i1=Vector3.Min(g,new Vector3(l.Z,l.X,l.Y)),i2=Vector3.Max(g,new Vector3(l.Z,l.X,l.Y));Vector3 x1=x0-i1+new Vector3(Cx),x2=x0-i2+new Vector3(2*Cx),x3=x0-Vector3.One+new Vector3(3*Cx);i=new(Mod289(i.X),Mod289(i.Y),Mod289(i.Z));
        Vector4 p=Perm(Perm(Perm(new Vector4(i.Z,i.Z+i1.Z,i.Z+i2.Z,i.Z+1))+new Vector4(i.Y,i.Y+i1.Y,i.Y+i2.Y,i.Y+1))+new Vector4(i.X,i.X+i1.X,i.X+i2.X,i.X+1));
        float n=1f/7f;Vector3 ns=new Vector3(n*2f,n*.5f,n)-new Vector3(0,1,0); // n*D.wyz - D.xzx, D=(0,.5,1,2)
        Vector4 j=p-49f*Floor4(p*(ns.Z*ns.Z));Vector4 xx=Floor4(j*ns.Z),yy=Floor4(j-7f*xx);Vector4 x=xx*ns.X+new Vector4(ns.Y),y=yy*ns.X+new Vector4(ns.Y),h=Vector4.One-Abs4(x)-Abs4(y);Vector4 b0=new(x.X,x.Y,y.X,y.Y),b1=new(x.Z,x.W,y.Z,y.W);Vector4 s0=Floor4(b0)*2f+Vector4.One,s1=Floor4(b1)*2f+Vector4.One,sh=-Step4(h,Vector4.Zero);Vector4 a0=new Vector4(b0.X,b0.Z,b0.Y,b0.W)+new Vector4(s0.X,s0.Z,s0.Y,s0.W)*new Vector4(sh.X,sh.X,sh.Y,sh.Y),a1=new Vector4(b1.X,b1.Z,b1.Y,b1.W)+new Vector4(s1.X,s1.Z,s1.Y,s1.W)*new Vector4(sh.Z,sh.Z,sh.W,sh.W);Vector3 p0=new(a0.X,a0.Y,h.X),p1=new(a0.Z,a0.W,h.Y),p2=new(a1.X,a1.Y,h.Z),p3=new(a1.Z,a1.W,h.W);Vector4 norm=TaylorInv(new Vector4(Vector3.Dot(p0,p0),Vector3.Dot(p1,p1),Vector3.Dot(p2,p2),Vector3.Dot(p3,p3)));p0*=norm.X;p1*=norm.Y;p2*=norm.Z;p3*=norm.W;Vector4 m=Max4(new Vector4(.6f-Vector3.Dot(x0,x0),.6f-Vector3.Dot(x1,x1),.6f-Vector3.Dot(x2,x2),.6f-Vector3.Dot(x3,x3)),0);m*=m;return 42f*Vector4.Dot(m*m,new Vector4(Vector3.Dot(p0,x0),Vector3.Dot(p1,x1),Vector3.Dot(p2,x2),Vector3.Dot(p3,x3)));
    }
    private void ResetRot(){decorRot.Items.Clear();decorRot.InitialAmount=-1;decorRot.LastAmount=0;decorRot.HideAmount=0;decorRot.LastTime=-1;decorRot.Carry=0;decorRot.Clock=0;}
    private void InitRot(LevelDocument doc,float amount)
    {
        ResetRot();decorRot.InitialAmount=amount;decorRot.LastAmount=amount;decorRot.Rng=StableStringHash("SentientRotParticles:"+(doc?.FilePath??"")+":"+amount.ToString("R",System.Globalization.CultureInfo.InvariantCulture));int pw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc))*20,ph=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc))*20,count=Math.Clamp((int)(pw*ph*(amount/250f)),1,8192);
        // SentientRotSpores constructor first fills the ENTIRE ComputeBufferData array (RandomPos,
        // rotation, yRotation, lifetime). RotParticleMesh then runs a second loop and chooses Pebble1..14.
        // Interleaving the sprite roll per particle changed every later particle's seeded start state.
        for(int i=0;i<count;i++){Vector2 p=new(Next01(ref decorRot.Rng)*pw,Next01(ref decorRot.Rng)*ph);float r=Next01(ref decorRot.Rng)*MathF.PI*2f,yr=Next01(ref decorRot.Rng)*MathF.PI*2f;decorRot.Items.Add(new DecorRotParticle{Pos=p,Prev=p,Rot=r,PrevRot=r,YRot=yr,PrevYRot=yr,Lifetime=(int)(Next01(ref decorRot.Rng)*200)});}
        for(int i=0;i<decorRot.Items.Count;i++)decorRot.Items[i].Sprite="Pebble"+(1+(int)(Next01(ref decorRot.Rng)*14)).ToString();
    }
    private void StepRot(LevelDocument doc)
    {
        int pw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc))*20,ph=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc))*20;decorRot.Clock++;foreach(var p in decorRot.Items){p.Lifetime++;if(p.Lifetime>=200){Vector2 q=RotHash23(new Vector3(p.Pos,p.Rot));q=new Vector2(Lerp(-.25f*pw,1.25f*pw,q.X),Lerp(-.25f*ph,1.25f*ph,q.Y));p.Lifetime=0;p.Pos=p.Prev=q;}Vector2 vel=p.Pos-p.Prev;p.Prev=p.Pos;p.PrevRot=p.Rot;p.PrevYRot=p.YRot;Vector2 force=new(RotNoise(new Vector3(p.Pos*.005f,decorRot.Clock*.001f)),RotNoise(new Vector3(p.Pos*.005f,-3000f+decorRot.Clock*.001f)));force=SafeNormalize(force,Vector2.Zero)*.1f;vel*=.95f;vel+=force;p.Pos+=vel;p.YRot+=.175f;}}
    private float PreviewSentientRotParticleAmount(LevelDocument doc,IntegratedDevToolsState state,out bool injected)
    {
        float authored=Math.Clamp(DecorEffectAmount(state,"Sentient Rot Spores"),0f,1f);
        if(authored>0f){injected=false;return authored;}
        float infection=Math.Clamp(DecorEffectAmount(state,"Sentient Rot Infection"),0f,1f);
        if(infection<.5f){injected=false;return 0f;}

        // Room.InitializeSentientRotPresenceInRoom can add SentientRotParticles only at amount >= .5.
        // The live game first seeds UnityEngine.Random with abstractRoom.index, then gates this branch
        // using room danger/outside state and authored camera count. The standalone editor has neither
        // an AbstractRoom index nor the live AI-map/session state, so do NOT fake those gates. Once the
        // user authored enough infection to make this branch source-reachable, force-preview the branch
        // transiently and preserve the source's exact nested amount range:
        // Random.Range(Random.Range(.05*a,.1*a), Random.Range(.25*a,1*a)).
        uint rng=StableStringHash("SentientRotPresenceParticles:"+(doc?.FilePath??string.Empty));
        float lo=Lerp(.05f*infection,.1f*infection,Next01(ref rng));
        float hi=Lerp(.25f*infection,1f*infection,Next01(ref rng));
        injected=true;
        return Math.Clamp(Lerp(lo,hi,Next01(ref rng)),0f,1f);
    }
    private bool RenderSentientRotSpores(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        float amount=PreviewSentientRotParticleAmount(doc,state,out bool injected);
        if(amount<=0){ResetRot();return false;}
        // Increasing the transient source amount must allocate the source-sized particle buffer again;
        // decreasing amount keeps the original SentientRotSpores hideBeforeIndex behavior.
        if(decorRot.InitialAmount<0||amount>decorRot.InitialAmount+.000001f)InitRot(doc,amount);
        if(MathF.Abs(amount-decorRot.LastAmount)>.000001f){decorRot.HideAmount=(int)(InverseLerp(decorRot.InitialAmount,0,amount)*decorRot.Items.Count);decorRot.LastAmount=amount;}
        double now=at?.RuntimeTime??0;if(decorRot.LastTime<0)decorRot.LastTime=now;decorRot.Carry+=(float)(Math.Clamp(now-decorRot.LastTime,0,.25)*40.0);decorRot.LastTime=now;int steps=Math.Min(10,(int)decorRot.Carry);decorRot.Carry-=steps;for(int z=0;z<steps;z++)StepRot(doc);float ts=Math.Clamp(decorRot.Carry,0,1);Vector4 black=PalettePixel(pal,0,7);bool drew=false;for(int i=decorRot.HideAmount;i<decorRot.Items.Count;i++){var p=decorRot.Items[i];float life=(p.Lifetime+ts)/200f,sm=4f*(life-life*life),yr=Lerp(p.PrevYRot,p.YRot,ts),rot=Lerp(p.PrevRot,p.Rot,ts)*180f/MathF.PI;Vector2 pos=Vector2.Lerp(p.Prev,p.Pos,ts);if(DecorFrontGeometryOccludesPoint(doc,pos))continue;drew|=DrawFutileSprite(cl,p.Sprite,pos,.5f*sm,.35f*MathF.Cos(yr)*sm,-rot,black,.5f,.5f,cx,cy,W,H);}
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","Sentient Rot Spores","RoomEffect","SentientRotSpores.cs + RotParticle.compute + RotParticleMesh.shader",$"0.3.321 CPU source port: count=clamp(PixelW*PixelH*(initialAmount/250),1,8192), source two-phase RNG order, 200-tick hash23 respawn, Ashima simplex force, .95 velocity damping, +.175 yRotation and hideBeforeIndex amount change; live={decorRot.Items.Count}, hidden={decorRot.HideAmount}, transientFromInfection={injected}.");
        if(injected)RuntimeObjectLog.WriteOnceInterpolated("EFFECT-PREVIEW-SUBSTITUTE","Sentient Rot Infection -> SentientRotParticles","Room.InitializeSentientRotPresenceInRoom","Room.cs + SentientRotSpores.cs",$"0.3.321 infection={DecorEffectAmount(state,"Sentient Rot Infection"):0.###} made the source SentientRotParticles branch reachable (source threshold >= .5). Preview cannot reproduce abstractRoom.index/AI-map/outside/session gates, so it force-previews only this source branch using a stable room-file seed and the exact nested source amount range; derived amount={amount:0.###}. This is transient and is never serialized.");
        return drew;
    }
}
