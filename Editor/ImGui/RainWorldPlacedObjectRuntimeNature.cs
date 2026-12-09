using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.87 - source-driven room-load Decoration runtimes that are forced live in the editor.
// Sources: SkyDandelions.cs, PlacedObject.FairyParticleData, MoreSlugcats.FairyParticle,
// Room.Loaded FairyParticles branch. The editor removes only the vanilla "must reload room" gate.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class DandelionPatchState
    {
        public string Signature="";
        public readonly List<DandelionRuntimeItem> Items=new();
    }
    private sealed class DandelionRuntimeItem
    {
        public Vector2 FlowerPos,LastFlowerPos,Vel,DriftDir;
        public Vector2 StalkBase;
        public Vector2 StalkDir;
        public float StalkLength;
        public int Segs;
        public float Health=1f,LastHealth=1f;
    }
    private sealed class SkyDandelionParticle
    {
        public Vector2 Pos,LastPos,Vel,DriftDir;
        public float Health=1f,LastHealth=1f,Depth;
        public uint Rng=1;
    }
    private sealed class SkyDandelionEffectState
    {
        public float Amount=-1f,SpawnChance=-1f,Wait;
        public int RoomW=-1,RoomH=-1;
        public double LastTime=-1,Carry;
        public uint Rng=1;
        public readonly List<SkyDandelionParticle> Particles=new();
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,DandelionPatchState> dandelionPatchStates=new();
    private readonly SkyDandelionEffectState skyDandelionRuntime=new();

    private sealed class FairyRuntimeParticle
    {
        public Vector2 Pos,LastPos,LastLastPos;
        public bool Reset=true;
        public float Depth;
        public float PulseMin=1f,PulseMax=1f,PulseRate;
        public bool AbsPulse;
        public float ScaleMin=1f,ScaleMax=4f,ScaleMultiplier=1f,Scale=1f;
        public string SpriteName="pixel";
        public int NumKeyframes=1,KeyframeIndex=1,PulseTicker;
        public float InterpTrans=.5f,AlphaTrans=.75f;
        public float InterpDurMin=60f,InterpDurMax=180f,InterpDistMin=40f,InterpDistMax=100f;
        public float DirDevMin=5f,DirDevMax=30f,DirMin,DirMax=360f;
        public float GlowRad=80f,GlowStrength=.5f,RotationRate;
        public float Ticker,LocalSpeed,Direction,Alpha,Rotation,ZRotation;
        // FairyParticle.ResetNoPositionChange() does NOT immediately choose a new scale/color.
        // It marks these two flags and DrawSprites() consumes them, which matters for the exact
        // RNG sequence and for sprite/color changes made live by FairyParticleSettings.Apply().
        public bool ResetScale=true,ResetSprite=true;
        public string DirLerp="SIN_IO",SpeedLerp="SIN_IO";
        public Vector3 HslMin=new(.5f,1f,.5f),HslMax=new(.7f,1f,1f);
        public Vector4 Color=Vector4.One;
        public float[] KeyDir=Array.Empty<float>(),KeyDur=Array.Empty<float>(),KeySpeed=Array.Empty<float>();
        public uint Rng=1;
    }
    private sealed class FairyRuntimeSystem
    {
        public string SettingsSignature="";
        public float EffectAmount=-1f;
        public double LastTime=-1;
        public double Carry;
        public uint SpawnRng=1;
        public readonly List<FairyRuntimeParticle> Particles=new();
    }
    private readonly FairyRuntimeSystem fairyRuntime=new();

    private sealed class LanternRuntimeState
    {
        public Vector2 LastPos;
        public Vector2 LastHandle;
        public Vector2[] StickPositions=Array.Empty<Vector2>();
        public readonly float[,] Flicker=new float[2,3]{{1,1,1},{1,1,1}};
        public double LastTime=-1;
        public double Carry;
        public uint Rng=1;
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,LanternRuntimeState> lanternRuntimeStates=new();

    private static uint StableStringHash(string s)
    {
        unchecked
        {
            uint h=2166136261u;
            if(s!=null)foreach(char c in s){h^=c;h*=16777619u;}
            return h==0?1u:h;
        }
    }
    private static float Seeded01(int seed)
    {
        unchecked
        {
            uint x=(uint)seed+0x9E3779B9u;
            x^=x>>16;x*=0x7FEB352Du;x^=x>>15;x*=0x846CA68Bu;x^=x>>16;
            return (x&0x00FFFFFF)/16777216f;
        }
    }
    private static float LerpMapClamped(float v,float a,float b,float c,float d)=>Lerp(c,d,InverseLerp(a,b,v));
    private static Vector2 Bezier(Vector2 a,Vector2 b,Vector2 c,Vector2 d,float t)
    {
        float u=1f-t;return a*(u*u*u)+b*(3f*u*u*t)+c*(3f*u*t*t)+d*(t*t*t);
    }
    private static Vector4 HslToRgb(float h,float s,float l)
    {
        h=h-MathF.Floor(h);s=Math.Clamp(s,0f,1f);l=Math.Clamp(l,0f,1f);
        if(s<=0.00001f)return new Vector4(l,l,l,1f);
        float q=l<.5f?l*(1f+s):l+s-l*s,p=2f*l-q;
        float H(float t){t=t-MathF.Floor(t);if(t<1f/6f)return p+(q-p)*6f*t;if(t<.5f)return q;if(t<2f/3f)return p+(q-p)*(2f/3f-t)*6f;return p;}
        return new Vector4(H(h+1f/3f),H(h),H(h-1f/3f),1f);
    }
    private static float FairyEase(string method,float a,float b,float t)
    {
        t=Math.Clamp(t,0f,1f);
        if(method.Equals("LINEAR",StringComparison.OrdinalIgnoreCase))return Lerp(a,b,t);
        if(method.Equals("QUAD_IN",StringComparison.OrdinalIgnoreCase))return Lerp(a,b,t*t);
        if(method.Equals("QUAD_OUT",StringComparison.OrdinalIgnoreCase)){float q=1f-(1f-t)*(1f-t);return Lerp(a,b,q);}
        if(method.Equals("EXP",StringComparison.OrdinalIgnoreCase)){float q=MathF.Pow(2f,10f*(t-1f));return Lerp(a,b,q);}
        // Custom.LerpSinEaseInOut
        return Lerp(a,b,.5f-.5f*MathF.Cos(t*MathF.PI));
    }

    private string DandelionGeometrySignature(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float rad)
    {
        int tx=(int)MathF.Floor(o.Pos.X/20f),ty=(int)MathF.Floor(o.Pos.Y/20f),rr=(int)(rad/20f);
        unchecked
        {
            uint h=2166136261u;
            for(int x=tx-rr-1;x<=tx+rr+1;x++)for(int y=ty-rr-1;y<=ty+rr+1;y++)
            {h^=(uint)(WorldSolid(doc,new Vector2(x*20f+10f,y*20f+10f))?1:0);h*=16777619u;}
            return o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+","+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture)+","+rad.ToString("R",CultureInfo.InvariantCulture)+","+h.ToString("X8",CultureInfo.InvariantCulture);
        }
    }

    private DandelionPatchState BuildDandelionPatch(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float rad,string signature)
    {
        var st=new DandelionPatchState{Signature=signature};
        int tileX=(int)MathF.Floor(o.Pos.X/20f),tileY=(int)MathF.Floor(o.Pos.Y/20f);
        int rr=(int)(rad/20f);
        int roomIndex=unchecked((int)StableStringHash(doc?.FilePath??"Rain Editor Xtreme"));
        int seededIndex=roomIndex;
        for(int x=tileX-rr;x<=tileX+rr;x++)
        for(int y=tileY-rr;y<=tileY+rr;y++)
        {
            if(x<=0||x>=doc.Width||y<=0||y>=doc.Height)continue;
            Vector2 center=new Vector2(x*20f+10f,y*20f+10f);
            bool here=WorldSolid(doc,center),above=WorldSolid(doc,center+new Vector2(0,20)),below=WorldSolid(doc,center-new Vector2(0,20));
            bool left=WorldSolid(doc,center-new Vector2(20,0)),right=WorldSolid(doc,center+new Vector2(20,0));
            if(here||above||!below||(left&&right))continue;
            float num1=InverseLerp(rad,rad/3f,Vector2.Distance(o.Pos,center))*LerpMapClamped(rad,40f,200f,.5f,1f);
            for(int k=0;k<3f*num1;k++)
            {
                if(Seeded01(seededIndex)<MathF.Sqrt(Math.Max(0f,num1)))
                {
                    float num2=.1f+.9f*MathF.Pow(Seeded01(seededIndex+1000),Lerp(.5f,2.5f,num1));
                    Vector2 flower=center+new Vector2(Seeded01(seededIndex-1000)*20f-10f,num2*30f-10f);
                    Vector2 stalkBase=new Vector2(flower.X,MathF.Floor(flower.Y/20f)*20f+10f-11f);
                    if(!WorldSolid(doc,stalkBase))stalkBase.Y-=20f;
                    float len=Vector2.Distance(stalkBase,flower);
                    int segs=Math.Clamp((int)(len/2f),2,15);
                    float stalkDeg=Lerp(-45f,45f,Seeded01((int)stalkBase.X+(int)stalkBase.Y+roomIndex));
                    st.Items.Add(new DandelionRuntimeItem{FlowerPos=flower,LastFlowerPos=flower,Vel=Vector2.Zero,DriftDir=DegVec(Seeded01(seededIndex+2000)*360f),StalkBase=stalkBase,StalkLength=len,Segs=segs,StalkDir=DegVec(stalkDeg)});
                }
                seededIndex++;
            }
        }
        return st;
    }

    private bool RenderDandelionPatchExact(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int w,int h,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        var fx=IntegratedDevToolsRuntime.GetEffect("SkyDandelions");
        if(fx==null)
        {
            RuntimeObjectLog.WriteOnce("RUNTIME-WAIT-EFFECT","DandelionPatch",o.DataClass,o.Representation,"vanilla SkyDandelions constructor only processes DandelionPatch when RoomEffect SkyDandelions exists");
            return false;
        }
        float rad=Math.Max(1f,o.Handle.Length());
        string sig=DandelionGeometrySignature(doc,o,rad);
        if(!dandelionPatchStates.TryGetValue(o,out var st)||st.Signature!=sig)
        {
            st=BuildDandelionPatch(doc,o,rad,sig);dandelionPatchStates[o]=st;
        }

        // Attached SkyDandelion + DandelionStalk.Update, 40 Hz. No fake static stalk: the flower
        // gets the same gravity/spring/rope-length correction as the game. Creature detachment is
        // intentionally absent because the standalone editor has no PhysicalObject list.
        double now=atmosphere?.RuntimeTime??0;
        if(!patchRuntimeTimes.TryGetValue(o,out var pt)){pt=(now,0);}
        double dt=Math.Clamp(now-pt.last,0,.25);double carry=pt.carry+dt*40.0;int steps=Math.Min(10,(int)carry);carry-=steps;patchRuntimeTimes[o]=(now,carry);
        uint prng=StableStringHash("DandelionPatchPhysics:"+sig);
        for(int step=0;step<steps;step++)
        foreach(var it in st.Items)
        {
            // Room constructor adds DandelionStalk before SkyDandelion, so the stalk's Update
            // runs first. Preserve that order exactly: spring/length constraint first, then the
            // stuck SkyDandelion Update (0.9 damping + gravity + terrain health).
            Vector2 target=it.StalkBase+new Vector2(0,it.StalkLength);
            it.Vel+=(target-it.FlowerPos)*.05f;
            float dist=Vector2.Distance(it.FlowerPos,it.StalkBase);
            if(dist>=it.StalkLength)
            {
                Vector2 dir=SafeNormalize(it.StalkBase-it.FlowerPos,Vector2.UnitY);float excess=dist-it.StalkLength;
                it.FlowerPos+=excess*dir;it.Vel+=excess*dir;
            }

            it.Vel*=.9f;
            it.DriftDir=SafeNormalize(it.DriftDir+RandomUnit(ref prng)*.2f,Vector2.UnitY); // source updates drift even while stuck
            // stuck=true: source intentionally does NOT add driftDir * 0.1f here.
            it.Vel.Y+=.2f;
            it.LastFlowerPos=it.FlowerPos;it.LastHealth=it.Health;
            it.FlowerPos+=it.Vel; // depth is exactly zero for patch plants
            if(WorldSolid(doc,it.FlowerPos))
            {
                if(!WorldSolid(doc,it.LastFlowerPos))it.FlowerPos=it.LastFlowerPos;
                it.Health-=.0333333351f;
            }
            else it.Health=Math.Min(1f,it.Health+1f/70f);
        }

        Vector4 stalkStart=PalettePixel(paletteBytes,5,2);stalkStart.W=1f;
        Vector4 fog=PalettePixel(paletteBytes,1,7);fog.W=1f;
        Vector4 flower=Lerp(fog,Vector4.One,.5f);flower.W=1f;
        bool spriteOk=true;
        foreach(var it in st.Items)
        {
            var verts=new List<ColorVertex>(it.Segs*4);var inds=new List<ushort>(it.Segs*6);
            Vector2 B=it.FlowerPos,a=it.StalkBase;float width=.5f;
            for(int seg=0;seg<it.Segs;seg++)
            {
                float t=seg/(float)Math.Max(1,it.Segs-1);Vector2 bend=it.StalkDir*(it.StalkLength*.5f);
                Vector2 b=Bezier(it.StalkBase,it.StalkBase+bend,B,B-bend,t);Vector2 n=SafeNormalize(a-b,new Vector2(0,1));Vector2 perp=new Vector2(-n.Y,n.X);float pad=Vector2.Distance(a,b)/5f;
                Vector4 col=Lerp(stalkStart,Vector4.One,(seg*4f+2f)/Math.Max(1f,it.Segs*4f-1f));col.W=1f;
                AddQuad(verts,inds,a-n*pad-perp*width,a-n*pad+perp*width,b+n*pad+perp*width,b+n*pad-perp*width,col,camX,camY,w,h);a=b;
            }
            DrawShapes(cl,verts,inds);
            float scale=MathF.Pow(Math.Max(0,it.Health),.2f);
            spriteOk&=DrawFutileSprite(cl,"SkyDandelion",it.FlowerPos,scale,scale,0f,flower,.5f,.5f,camX,camY,w,h);
        }
        if(!spriteOk)RuntimeObjectLog.WriteOnce("DANDELION-ASSET-MISSING","SkyDandelion","SkyDandelions.SkyDandelion","FutileAtlas","exact SkyDandelion element could not be resolved from loose or packed Rain World Futile atlases");
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","DandelionPatch",o.DataClass,o.Representation,$"0.3.85 SkyDandelions constructor patch scan forced live; exact tile predicates/density/falloff + attached SkyDandelion/DandelionStalk 40Hz spring physics; plants={st.Items.Count}");
        return st.Items.Count>0;
    }

    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,(double last,double carry)> patchRuntimeTimes=new();

    private SkyDandelionParticle NewSkyDandelion(ref uint rng,Vector2 pos,bool playLayerOnly)
    {
        var p=new SkyDandelionParticle{Pos=pos,LastPos=pos,DriftDir=RandomUnit(ref rng),Rng=XorShift(ref rng)|1u};
        if(playLayerOnly||Next01(ref p.Rng)<.2f)p.Depth=0f;
        else if(Next01(ref p.Rng)<.5f)p.Depth=-.5f*Next01(ref p.Rng);
        else p.Depth=MathF.Pow(Next01(ref p.Rng),1.5f)*5f;
        return p;
    }
    private float SkyDandelionSpawnChance(float amount,RuntimeAtmosphereLayer atmosphere,MainForm.PreviewRuntimeSettingsBridge roomSettings)
    {
        // SkyDandelions.SpawnChance in Rain World 1.11.8 reads:
        // effect.amount * Pow(1 - room.world.rainCycle.ProximityToMiddleOfCycle, .15)
        //               * (1 - Pow(room.game.globalRain.Intensity, .1)).
        //
        // IMPORTANT: RoomSettings.RainIntensity is NOT GlobalRain.Intensity. 0.3.85-0.3.90
        // incorrectly used the authored room rain cap here. Most rooms have that cap at 1, which
        // made (1 - Pow(1,.1)) == 0 and permanently killed the forced-live SkyDandelions runtime.
        // RuntimeAtmosphere.Rain is the editor's explicit GlobalRain-equivalent override; when it
        // is off, vanilla GlobalRain.Intensity is effectively zero through the normal/mid cycle.
        float elapsed=atmosphere==null?.5f:atmosphere.CycleElapsed01;
        float prox=Math.Clamp(MathF.Abs(elapsed-.5f)/.5f,0f,1f);
        float globalRain=atmosphere!=null&&atmosphere.Rain?Math.Clamp(atmosphere.RainIntensity,0f,1f):0f;
        return Math.Clamp(amount*MathF.Pow(Math.Max(0f,1f-prox),.15f)*(1f-MathF.Pow(globalRain,.1f)),0f,1f);
    }
    private bool RenderSkyDandelionsEffect(CommandList cl,LevelDocument doc,float camX,float camY,int w,int h,RuntimeAtmosphereLayer atmosphere,MainForm.PreviewRuntimeSettingsBridge roomSettings,byte[] paletteBytes)
    {
        var effect=IntegratedDevToolsRuntime.GetEffect("SkyDandelions");
        if(effect==null)
        {
            skyDandelionRuntime.Particles.Clear();skyDandelionRuntime.Amount=-1;skyDandelionRuntime.SpawnChance=-1;skyDandelionRuntime.LastTime=-1;skyDandelionRuntime.Wait=0;return false;
        }
        float amount=Math.Clamp(effect.Amount,0f,1f),spawnChance=SkyDandelionSpawnChance(amount,atmosphere,roomSettings);
        bool rebuild=skyDandelionRuntime.RoomW!=doc.Width||skyDandelionRuntime.RoomH!=doc.Height||MathF.Abs(skyDandelionRuntime.Amount-amount)>.0001f||MathF.Abs(skyDandelionRuntime.SpawnChance-spawnChance)>.025f;
        if(rebuild)
        {
            skyDandelionRuntime.Particles.Clear();skyDandelionRuntime.RoomW=doc.Width;skyDandelionRuntime.RoomH=doc.Height;skyDandelionRuntime.Amount=amount;skyDandelionRuntime.SpawnChance=spawnChance;skyDandelionRuntime.Wait=0;skyDandelionRuntime.LastTime=-1;skyDandelionRuntime.Carry=0;
            skyDandelionRuntime.Rng=StableStringHash("SkyDandelions:"+(doc.FilePath??"")+":"+amount.ToString("R",CultureInfo.InvariantCulture));
            int initial=(int)MathF.Ceiling(doc.Width*doc.Height*20f*spawnChance/1000f);
            for(int i=0;i<initial;i++)
            {
                int tx=Math.Clamp((int)(Next01(ref skyDandelionRuntime.Rng)*doc.Width),0,Math.Max(0,doc.Width-1));int ty=Math.Clamp((int)(Next01(ref skyDandelionRuntime.Rng)*doc.Height),0,Math.Max(0,doc.Height-1));
                Vector2 center=new(tx*20f+10f,ty*20f+10f);if(WorldSolid(doc,center))continue;
                center+=new Vector2(Next01(ref skyDandelionRuntime.Rng)*20f-10f,Next01(ref skyDandelionRuntime.Rng)*20f-10f);
                skyDandelionRuntime.Particles.Add(NewSkyDandelion(ref skyDandelionRuntime.Rng,center,false));
            }
        }
        double now=atmosphere?.RuntimeTime??0;if(skyDandelionRuntime.LastTime<0)skyDandelionRuntime.LastTime=now;double dt=Math.Clamp(now-skyDandelionRuntime.LastTime,0,.25);skyDandelionRuntime.LastTime=now;skyDandelionRuntime.Carry+=dt*40.0;int steps=Math.Min(10,(int)skyDandelionRuntime.Carry);skyDandelionRuntime.Carry-=steps;
        for(int step=0;step<steps;step++)
        {
            if(skyDandelionRuntime.Wait>0)skyDandelionRuntime.Wait-=1f;
            else
            {
                skyDandelionRuntime.Wait+=Lerp(30f,.4f,amount);
                if(Next01(ref skyDandelionRuntime.Rng)<spawnChance)
                {
                    Vector2 p=new(Lerp(-150f,doc.Width*20f+150f,Next01(ref skyDandelionRuntime.Rng)),-100f);
                    skyDandelionRuntime.Particles.Add(NewSkyDandelion(ref skyDandelionRuntime.Rng,p,false));
                }
            }
            for(int i=skyDandelionRuntime.Particles.Count-1;i>=0;i--)
            {
                var p=skyDandelionRuntime.Particles[i];p.Vel*=.9f;p.DriftDir=SafeNormalize(p.DriftDir+RandomUnit(ref p.Rng)*.2f,Vector2.UnitY);p.Vel+=p.DriftDir*.1f;p.Vel.Y+=.2f;
                if(GPWindPoint(IntegratedDevToolsRuntime.State,p.Pos,now*40.0,out float windTarget)){if(MathF.Sign(p.Vel.X)!=MathF.Sign(windTarget)||MathF.Abs(p.Vel.X)<=MathF.Abs(windTarget))p.Vel.X=Lerp(p.Vel.X,windTarget,.02f);}
                p.LastPos=p.Pos;p.LastHealth=p.Health;p.Pos+=p.Vel/(p.Depth+1f);
                if(MathF.Abs(p.Depth)<.0001f)
                {
                    if(WorldSolid(doc,p.Pos)){if(!WorldSolid(doc,p.LastPos))p.Pos=p.LastPos;p.Health-=.0333333351f;}else p.Health=Math.Min(1f,p.Health+1f/70f);
                }
                if(p.Health<-.05f||p.Pos.Y>doc.Height*20f+300f)skyDandelionRuntime.Particles.RemoveAt(i);
            }
        }
        Vector4 fog=PalettePixel(paletteBytes,1,7);fog.W=1;Vector4 col=Lerp(fog,Vector4.One,.5f);col.W=1;bool drew=false;
        foreach(var p in skyDandelionRuntime.Particles)
        {
            float scale=MathF.Pow(Math.Max(0,p.Health),.2f)/(p.Depth*.6f+1f);if(scale<=0)continue;
            drew|=DrawFutileSprite(cl,"SkyDandelion",p.Pos,scale,scale,0,col,.5f,.5f,camX,camY,w,h);
        }
        if(amount<=0)RuntimeObjectLog.WriteOnce("SKYDANDELIONS-ZERO-AMOUNT","SkyDandelions","RoomEffect","SkyDandelions.cs","Effect Amount is 0: vanilla SpawnChance is 0, so no flying dandelions are expected; DandelionPatch plants are still created by the constructor");
        float logGlobalRain=atmosphere!=null&&atmosphere.Rain?Math.Clamp(atmosphere.RainIntensity,0f,1f):0f;
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","SkyDandelions","RoomEffect.SkyDandelions","SkyDandelions.cs",$"0.3.91 FORCED-LIVE exact SpawnChance(globalRain, not RoomSettings.RainIntensity) + ctor initial population + Update wait/spawn + SkyDandelion drift/depth/health; amount={amount:0.###}; spawnChance={spawnChance:0.###}; globalRain={logGlobalRain:0.###}; cyclePhase={(atmosphere?.CyclePhase??0.5f):0.###}; flying={skyDandelionRuntime.Particles.Count}");
        return drew;
    }

    private FairyRuntimeParticle NewFairy(ref uint rng)
    {
        var p=new FairyRuntimeParticle{Rng=XorShift(ref rng)|1u,Direction=NextRange(ref rng,0f,360f)};
        float v=Next01(ref p.Rng);if(v<.4f)p.Depth=0f;else if(Next01(ref p.Rng)<.3f)p.Depth=-.5f*Next01(ref p.Rng);else p.Depth=MathF.Pow(Next01(ref p.Rng),1.5f)*3f;
        FairyResetNoPosition(p,false);p.Reset=true;return p;
    }
    private void FairyResetKeyframes(FairyRuntimeParticle p)
    {
        p.KeyframeIndex=1;int n=Math.Max(1,p.NumKeyframes);p.KeyDir=new float[n+2];p.KeyDur=new float[n+2];p.KeySpeed=new float[n+2];p.KeyDir[0]=p.Direction;
        for(int i=1;i<=n;i++)
        {
            float dist=NextRange(ref p.Rng,p.InterpDistMin,p.InterpDistMax);float sign=Next01(ref p.Rng)<.5f?1f:-1f;float dev=sign*NextRange(ref p.Rng,p.DirDevMin,p.DirDevMax);
            p.KeyDir[i]=p.KeyDir[i-1]+dev;p.KeyDur[i]=Math.Max(.001f,NextRange(ref p.Rng,p.InterpDurMin,p.InterpDurMax));p.KeySpeed[i]=dist/p.KeyDur[i];
        }
        p.KeySpeed[0]=p.KeySpeed[1];p.KeySpeed[n+1]=p.KeySpeed[n];p.KeyDir[n+1]=p.KeyDir[n];p.KeyDur[n+1]=0f;
    }
    private void FairyChooseSprite(FairyRuntimeParticle p,string type)
    {
        // Exact PlacedObject.FairyParticleData.Apply() SpriteType dispatch.  The random Leaf/Glyph
        // variant is chosen when Apply() runs, NOT every time the particle respawns.
        p.ScaleMultiplier=1f;
        if(type.Equals("Circle",StringComparison.OrdinalIgnoreCase)){p.SpriteName="Circle20";p.ScaleMultiplier=.05f;}
        else if(type.Equals("Dandelion",StringComparison.OrdinalIgnoreCase)){p.SpriteName="SkyDandelion";p.ScaleMultiplier=.1f;}
        else if(type.Equals("Star_Thick",StringComparison.OrdinalIgnoreCase)){p.SpriteName="mouseEyeA5";p.ScaleMultiplier=.1f;}
        else if(type.Equals("Star_Thin",StringComparison.OrdinalIgnoreCase)){p.SpriteName="mouseSparkB";p.ScaleMultiplier=.1f;}
        else if(type.Equals("Bubble_Thick",StringComparison.OrdinalIgnoreCase)){p.SpriteName="LizardBubble3";p.ScaleMultiplier=.1f;}
        else if(type.Equals("Bubble_Thin",StringComparison.OrdinalIgnoreCase)){p.SpriteName="LizardBubble6";p.ScaleMultiplier=.1f;}
        else if(type.Equals("Bubble_Thinnest",StringComparison.OrdinalIgnoreCase)){p.SpriteName="LizardBubble7";p.ScaleMultiplier=.1f;}
        else if(type.Equals("Leaf",StringComparison.OrdinalIgnoreCase))
        {
            float n=Next01(ref p.Rng);
            p.SpriteName=n<.17f?"deerEyeA":n<.34f?"Pebble12":n<.51f?"LizardArm_10":n<.68f?"LizardArm_20":n<.85f?"JellyFish2A":"DangleFruit2A";
            p.ScaleMultiplier=.1f;
        }
        else if(type.Equals("Glyph",StringComparison.OrdinalIgnoreCase)){p.SpriteName="haloGlyph"+Math.Clamp((int)(Next01(ref p.Rng)*7f),0,6).ToString(CultureInfo.InvariantCulture);p.ScaleMultiplier=.1f;}
        else if(type.Equals("AncientGlyph",StringComparison.OrdinalIgnoreCase)){p.SpriteName="BigGlyph"+Math.Clamp((int)(Next01(ref p.Rng)*13f),0,12).ToString(CultureInfo.InvariantCulture);p.ScaleMultiplier=.1f;}
        else {p.SpriteName="pixel";p.ScaleMultiplier=1f;}
    }
    private void FairyResetNoPosition(FairyRuntimeParticle p,bool unusedChooseSprite)
    {
        // Literal FairyParticle.ResetNoPositionChange() state transition.
        p.Ticker=0;p.PulseTicker=0;p.Direction=NextRange(ref p.Rng,p.DirMin,p.DirMax);
        p.ResetScale=true;p.ResetSprite=true;
        FairyResetKeyframes(p);
        if(p.RotationRate!=0){p.Rotation=NextRange(ref p.Rng,0,360);p.ZRotation=NextRange(ref p.Rng,0,360);}else{p.Rotation=0;p.ZRotation=0;}
    }
    private void FairyConsumeDrawReset(FairyRuntimeParticle p)
    {
        // DrawSprites(): resetSprite -> SetElementByName + resetPalette.
        if(p.ResetSprite)
        {
            p.Color=HslToRgb(NextRange(ref p.Rng,p.HslMin.X,p.HslMax.X),NextRange(ref p.Rng,p.HslMin.Y,p.HslMax.Y),NextRange(ref p.Rng,p.HslMin.Z,p.HslMax.Z));
            p.ResetSprite=false;
        }
        // DrawSprites(): depth-dependent base scale, then Random.Range(scale_min,scale_max).
        if(p.ResetScale)
        {
            float depthScale=p.Depth<0?LerpMapClamped(p.Depth,0f,-.5f,1.5f,2f):p.Depth>0?LerpMapClamped(p.Depth,0f,5f,1.5f,.1f):1.5f;
            p.Scale=depthScale*NextRange(ref p.Rng,p.ScaleMin,p.ScaleMax)*p.ScaleMultiplier;
            p.ResetScale=false;
        }
    }
    private void ApplyFairySettings(FairyRuntimeParticle p,IntegratedDevToolsState.ObjectInstance s)
    {
        if(s==null)
        {
            // Constructor defaults. Note FairyParticle's decompiled constructor forcibly sets
            // num_keyframes=1 even though Room.Loaded passes a random 3/4.
            p.PulseMin=1;p.PulseMax=1;p.PulseRate=0;p.AbsPulse=false;p.ScaleMin=1;p.ScaleMax=4;p.InterpDurMin=60;p.InterpDurMax=180;p.InterpDistMin=40;p.InterpDistMax=100;p.DirDevMin=5;p.DirDevMax=30;p.DirMin=0;p.DirMax=360;p.HslMin=new Vector3(.5f,1f,.5f);p.HslMax=new Vector3(.7f,1f,1f);p.InterpTrans=.5f;p.AlphaTrans=.75f;p.NumKeyframes=1;p.DirLerp="SIN_IO";p.SpeedLerp="SIN_IO";p.GlowRad=80;p.GlowStrength=.5f;p.RotationRate=0;FairyChooseSprite(p,"Pixel");
        }
        else
        {
            p.PulseMin=FieldFloat(s,"pulseMin",1);p.PulseMax=FieldFloat(s,"pulseMax",1);p.PulseRate=FieldFloat(s,"pulseRate",0);p.AbsPulse=FieldBool(s,"absPulse",false);
            p.ScaleMin=FieldFloat(s,"scaleMin",1);p.ScaleMax=FieldFloat(s,"scaleMax",4);p.InterpDurMin=FieldFloat(s,"interpDurMin",60);p.InterpDurMax=FieldFloat(s,"interpDurMax",180);p.InterpDistMin=FieldFloat(s,"interpDistMin",40);p.InterpDistMax=FieldFloat(s,"interpDistMax",100);p.DirDevMin=FieldFloat(s,"dirDevMin",5);p.DirDevMax=FieldFloat(s,"dirDevMax",30);p.DirMin=FieldFloat(s,"dirMin",0);p.DirMax=FieldFloat(s,"dirMax",360);
            p.HslMin=new Vector3(FieldFloat(s,"colorHmin",.5f),FieldFloat(s,"colorSmin",1),FieldFloat(s,"colorLmin",.5f));p.HslMax=new Vector3(FieldFloat(s,"colorHmax",.7f),FieldFloat(s,"colorSmax",1),FieldFloat(s,"colorLmax",1));p.InterpTrans=Math.Clamp(FieldFloat(s,"interpTrans",.5f),0f,1f);p.AlphaTrans=Math.Clamp(FieldFloat(s,"alphaTrans",.75f),0f,1f);p.NumKeyframes=Math.Max(1,(int)FieldFloat(s,"numKeyframes",4));p.DirLerp=FieldString(s,"dirLerpType","SIN_IO");p.SpeedLerp=FieldString(s,"speedLerpType","SIN_IO");p.GlowRad=Math.Max(0,FieldFloat(s,"glowRad",80));p.GlowStrength=Math.Max(0,FieldFloat(s,"glowStrength",.5f));p.RotationRate=FieldFloat(s,"rotationRate",0);FairyChooseSprite(p,FieldString(s,"spriteType","Pixel"));
        }
        // PlacedObject.FairyParticleData.Apply() ends with ResetNoPositionChange().
        FairyResetNoPosition(p,false);
    }
    private void FairyResetMe(FairyRuntimeParticle p){FairyResetNoPosition(p,false);p.Reset=true;}
    private void StepFairy(FairyRuntimeParticle p,float camX,float camY,int screenW)
    {
        if(p.Reset)
        {
            // Room.MiddleOfTile(RoomCamera.pos + random screen position). The editor's exact
            // Drizzle surface can be wider than the vanilla 1366 viewport, so use the active
            // target width for the initial MMF ScreenSize analogue while preserving y=968.
            float x=camX+Lerp(-200f,screenW+200f,Next01(ref p.Rng));float y=camY+Lerp(-200f,968f,Next01(ref p.Rng));
            p.Pos=new Vector2(MathF.Floor(x/20f)*20f+10f,MathF.Floor(y/20f)*20f+10f);p.LastPos=p.Pos;p.Reset=false;p.Ticker=0;p.KeyframeIndex=1;p.Alpha=0;return;
        }
        p.Rotation=(p.Rotation+p.RotationRate*(.5f+Next01(ref p.Rng)*.5f))%360f;p.ZRotation=(p.ZRotation+p.RotationRate*(.5f+Next01(ref p.Rng)*.5f))%360f;p.LastLastPos=p.LastPos;p.LastPos=p.Pos;p.PulseTicker++;
        float pulseSin=MathF.Sin(p.PulseTicker*p.PulseRate);float pulse=(pulseSin>0||p.AbsPulse)?MathF.Abs(pulseSin)*(p.PulseMax-p.PulseMin)+p.PulseMin:p.PulseMin;p.Ticker+=pulse;
        int ki=Math.Clamp(p.KeyframeIndex,1,Math.Max(1,p.NumKeyframes));float dur=Math.Max(.000001f,p.KeyDur.Length>ki?p.KeyDur[ki]:1);float t=p.Ticker/dur;
        if(t>1f)
        {
            t=0;p.Ticker=0;p.KeyframeIndex++;
            if(p.KeyframeIndex>p.NumKeyframes)
            {
                // Vanilla calls ResetMe() but DOES NOT return from Update(); it continues this
                // same update using the newly reset keyframe arrays, then repositions next tick.
                FairyResetMe(p);
            }
            ki=Math.Clamp(p.KeyframeIndex,1,Math.Max(1,p.NumKeyframes));
        }
        if(t<p.InterpTrans&&p.KeySpeed.Length>ki&&p.KeyDir.Length>ki)
        {float q=t/Math.Max(.000001f,p.InterpTrans);p.LocalSpeed=FairyEase(p.SpeedLerp,p.KeySpeed[ki-1],p.KeySpeed[ki],q);p.Direction=FairyEase(p.DirLerp,p.KeyDir[ki-1],p.KeyDir[ki],q);}
        p.Pos+=DegVec(p.Direction)*(p.LocalSpeed*pulse);
        if(p.AlphaTrans>0f&&p.KeyframeIndex==p.NumKeyframes&&t>=1f-p.AlphaTrans)p.Alpha=FairyEase("QUAD_OUT",1f,0f,(t-(1f-p.AlphaTrans))/p.AlphaTrans);
        else if(p.AlphaTrans>0f&&p.KeyframeIndex==1&&t<p.AlphaTrans)p.Alpha=FairyEase("QUAD_IN",0f,1f,t/p.AlphaTrans);else p.Alpha=1f;
        // Vanilla's non-zero-gravity branch respawns at these 1366x768 camera boundaries.
        if(p.Pos.X<camX-200f||p.Pos.X>camX+1366f+200f||p.Pos.Y<camY-200f||p.Pos.Y>camY+768f+200f)p.Reset=true;
    }

    private bool RenderFairyParticlesEffect(CommandList cl,IntegratedDevToolsState state,float camX,float camY,int w,int h,RuntimeAtmosphereLayer atmosphere,MainForm.PreviewRuntimeSettingsBridge roomSettings,byte[] paletteBytes)
    {
        var effect=IntegratedDevToolsRuntime.GetEffect("FairyParticles");
        if(effect==null){fairyRuntime.Particles.Clear();fairyRuntime.EffectAmount=-1;fairyRuntime.SettingsSignature="";fairyRuntime.LastTime=-1;fairyRuntime.Carry=0;fairyRuntime.SpawnRng=1;return false;}
        float amount=Math.Max(0,effect.Amount);int target=(int)Math.Ceiling(500f*amount);
        // Room.Loaded applies ONLY the first FairyParticleSettings object.
        var settings=ReferenceEquals(state,IntegratedDevToolsRuntime.State)
            ?IntegratedDevToolsRuntime.GetFirstObject("FairyParticleSettings")
            :state?.Objects?.FirstOrDefault(x=>x!=null&&x.Type.Equals("FairyParticleSettings",StringComparison.OrdinalIgnoreCase));
        string sig=settings==null?"<defaults>":settings.RawData??"";
        if(fairyRuntime.SpawnRng==1)fairyRuntime.SpawnRng=StableStringHash("FairyParticles:"+(settings?.Pos.ToString()??"default"));
        var spawned=new List<FairyRuntimeParticle>();
        while(fairyRuntime.Particles.Count<target){var p=NewFairy(ref fairyRuntime.SpawnRng);p.Reset=true;fairyRuntime.Particles.Add(p);spawned.Add(p);}while(fairyRuntime.Particles.Count>target)fairyRuntime.Particles.RemoveAt(fairyRuntime.Particles.Count-1);
        bool firstLifecycle=fairyRuntime.SettingsSignature.Length==0;
        if(firstLifecycle)
        {
            // Exact Room.Loaded order: construct every FairyParticle first, then Apply() the first
            // FairyParticleSettings once. If there is no settings object, no second Apply occurs.
            if(settings!=null)foreach(var p in fairyRuntime.Particles)ApplyFairySettings(p,settings);
            fairyRuntime.SettingsSignature=sig;
        }
        else if(fairyRuntime.SettingsSignature!=sig)
        {
            // DevTools representation calls data.Apply(room) whenever settings change. When the
            // object is removed live, reset all particles to constructor defaults.
            foreach(var p in fairyRuntime.Particles)ApplyFairySettings(p,settings);
            fairyRuntime.SettingsSignature=sig;
        }
        else if(settings!=null&&spawned.Count>0)
        {
            // RVE-only live Amount growth: newly created particles need the already-active settings.
            foreach(var p in spawned)ApplyFairySettings(p,settings);
        }
        if((firstLifecycle&&settings!=null)||(!firstLifecycle&&fairyRuntime.SettingsSignature==sig))
            RuntimeObjectLog.WriteOnce("FAIRY-APPLY",settings==null?"<defaults>":"FairyParticleSettings",settings?.DataClass??"RoomEffect.FairyParticles",settings?.Representation??"Room.Loaded","0.3.89 Room.Loaded lifecycle + FairyParticleData.Apply: construct population first, then first settings object; live edits re-Apply all 31 fields and ResetNoPositionChange");
        fairyRuntime.EffectAmount=amount;double now=atmosphere?.RuntimeTime??0;if(fairyRuntime.LastTime<0)fairyRuntime.LastTime=now;double dt=Math.Clamp(now-fairyRuntime.LastTime,0,.25);fairyRuntime.LastTime=now;fairyRuntime.Carry+=dt*40.0;int steps=Math.Min(10,(int)fairyRuntime.Carry);fairyRuntime.Carry-=steps;for(int step=0;step<steps;step++)foreach(var p in fairyRuntime.Particles)StepFairy(p,camX,camY,w);

        // RoomCamera.PaletteDarkness() == currentPalette.darkness. RoomCamera constructs that as
        // 1 - paletteTexture.GetPixel(30,7).r. The old RVE incorrectly used the RoomEffect
        // Darkness slider, which made FairyParticle LightSource creation fail in ordinary dark palettes.
        float paletteDarkness=1f-PalettePixel(paletteBytes,30,7).X;
        Vector4 sky=PalettePixel(paletteBytes,0,7);sky.W=1f;
        int drawn=0,deepDrawn=0,lightCandidates=0,lightsDrawn=0;
        var spriteCounts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);

        // FairyParticle sprites live in Foreground. Consume DrawSprites reset flags here first.
        foreach(var p in fairyRuntime.Particles)
        {
            FairyConsumeDrawReset(p);
            spriteCounts[p.SpriteName]=spriteCounts.TryGetValue(p.SpriteName,out int old)?old+1:1;
            Vector4 c=p.Depth>0?Lerp(sky,p.Color,InverseLerp(0f,5f,p.Depth)):p.Color;
            c.W=Math.Clamp(p.Alpha,0f,1f);
            float sy=p.Scale;
            if(p.RotationRate>0){float z=p.ZRotation>180f?(360f-p.ZRotation)/180f:p.ZRotation/180f;sy=p.Scale*z;}
            float rot=p.RotationRate==0?VecDeg(p.Pos-p.LastPos):p.Rotation;
            bool ok=p.Depth>0
                ? DrawFairyCustomDepthSprite(cl,p.SpriteName,p.Pos,p.Scale,sy,rot,c,.5f,.5f,camX,camY,w,h)
                : DrawFutileSprite(cl,p.SpriteName,p.Pos,p.Scale,sy,rot,c,.5f,.5f,camX,camY,w,h);
            if(ok){drawn++;if(p.Depth>0)deepDrawn++;}
        }

        // Every FairyParticle-created LightSource belongs to ForegroundLights, i.e. after the
        // Foreground particle sprites. Reproduce the exact creation condition and alpha/radius.
        if(paletteDarkness>0f)
        {
            foreach(var p in fairyRuntime.Particles)
            {
                if(p.Depth>0||p.GlowStrength<=0||p.GlowRad<=0)continue;
                lightCandidates++;
                int before=lightDrawCursor;
                RenderExplicitLight(cl,p.Pos,p.GlowRad+p.Scale,p.Color,Math.Max(.01f,p.GlowStrength*p.Alpha),camX,camY,w,h,false);
                if(lightDrawCursor>before)lightsDrawn++;
            }
        }

        if(amount<=0)RuntimeObjectLog.WriteOnce("FAIRYPARTICLES-ZERO-AMOUNT","FairyParticles","RoomEffect","Room.Loaded","Effect Amount is 0, so vanilla creates 500*0 = 0 particles. Raise Amount above 0 to see them.");
        if(target>0&&drawn==0)RuntimeObjectLog.WriteOnceInterpolated("FAIRYPARTICLES-NOT-DRAWN","FairyParticles","RoomEffect.FairyParticles",settings==null?"defaults":"FairyParticleSettings",$"target={target}, but no particle sprite draw succeeded. Check FAIRY-ASSET/ATLAS-MISSING entries; Pixel is a built-in Futile primitive and requires no atlas.");
        if(lightCandidates>0&&lightsDrawn==0)RuntimeObjectLog.WriteOnceInterpolated("FAIRYPARTICLES-LIGHT-NOT-DRAWN","FairyParticles","MoreSlugcats.FairyParticle.LightSource","ForegroundLights",$"paletteDarkness={paletteDarkness:0.###}, candidates={lightCandidates}; inspect GPU-DRAW-LIMIT/light logs");
        foreach(var kv in spriteCounts)RuntimeObjectLog.WriteOnceInterpolated("FAIRY-SPRITE",kv.Key,"FairyParticleData.SpriteType","Futile Atlas",$"0.3.89 active particle sprite variant; count={kv.Value}; loaded={(kv.Key.Equals("pixel",StringComparison.OrdinalIgnoreCase)||atlasCache.TryGetLoaded(kv.Key,out _))}");
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","FairyParticles","RoomEffect.FairyParticles",settings==null?"defaults":"FairyParticleSettings",$"0.3.89 textured sprite resource payload fix: Room.Loaded 500*Amount + FairyParticle.Update/DrawSprites/CustomDepth/RippleBasic-equivalent + palette darkness LightSource + exact FairyParticleData.Apply; target={target}; drawn={drawn}; deep={deepDrawn}; glow={lightsDrawn}/{lightCandidates}; paletteDarkness={paletteDarkness:0.###}; amount={amount.ToString("0.###",CultureInfo.InvariantCulture)}");
        return drawn>0||lightsDrawn>0;
    }

    private LanternRuntimeState GetLanternRuntimeState(IntegratedDevToolsState.ObjectInstance o,Vector2 handle,double now)
    {
        if(!lanternRuntimeStates.TryGetValue(o,out var st)||Vector2.DistanceSquared(st.LastPos,o.Pos)>.001f||Vector2.DistanceSquared(st.LastHandle,handle)>.001f)
        {
            uint stickRng=unchecked((uint)Math.Max(1,(int)o.Pos.X));st=new LanternRuntimeState{LastPos=o.Pos,LastHandle=handle,LastTime=now,Rng=StableStringHash("LanternFlicker:"+o.Pos.X.ToString("R",CultureInfo.InvariantCulture)+":"+o.Pos.Y.ToString("R",CultureInfo.InvariantCulture))};int n=Math.Clamp((int)(handle.Length()/11f),3,30);st.StickPositions=new Vector2[n];for(int i=0;i<n;i++)st.StickPositions[i]=RandomUnit(ref stickRng)*Next01(ref stickRng);lanternRuntimeStates[o]=st;
        }
        double dt=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;st.Carry+=dt*40.0;int steps=Math.Min(10,(int)st.Carry);st.Carry-=steps;
        for(int step=0;step<steps;step++)for(int i=0;i<2;i++)
        {
            st.Flicker[i,1]=st.Flicker[i,0];st.Flicker[i,0]+=MathF.Pow(Next01(ref st.Rng),3f)*.1f*(Next01(ref st.Rng)<.5f?-1f:1f);
            float target=st.Flicker[i,2],cur=st.Flicker[i,0];float lerped=Lerp(cur,target,.05f);float tick=.033333335f;st.Flicker[i,0]=MathF.Abs(lerped-target)<=tick?target:lerped+MathF.Sign(target-lerped)*tick;
            if(Next01(ref st.Rng)<.2f)st.Flicker[i,2]=1f+MathF.Pow(Next01(ref st.Rng),3f)*.2f*(Next01(ref st.Rng)<.5f?-1f:1f);st.Flicker[i,2]=Lerp(st.Flicker[i,2],1f,.01f);
        }
        return st;
    }
}
