using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// RoomSettings Gameplay effects which own visible runtime objects in Rain World 1.11.8.
// Serialization stays in IntegratedDevToolsState; this file is only Room.Loaded/runtime behavior.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class GameplayFxVisualState
    {
        public sealed class ElectricFlashState
        {
            public Vector2 Pos; public float Life,LastLife,LifeTime,Rad;
        }
        public sealed class ElectricSparkFlashState
        {
            public Vector2 Pos; public float Size,Life,LastLife,LifeTime;
        }
        public sealed class ElectricSparkParticle
        {
            public Vector2 Pos,LastPos,Vel; public float Life,MaxLife;
        }
        public sealed class SKStrikeState
        {
            public bool Lethal, IsBG, Ready;
            public Vector2 Pos;
            public int Buildup, ReadyHold;
            public float Anim;
            public uint Seed;
            public readonly List<(Vector2 a,Vector2 b,float rot,float sx,float sy,Vector2 coord,uint seed)> Segments=new();
        }
        public string Document="";
        public double SKLastTime=-1, SKCarry;
        public int SKLethalCounter, SKCosmeticCounter; public float SKPrevLethal=float.NaN, SKPrevCosmetic=float.NaN; public float SKBlinded, SKLastBlinded;
        public uint SKRng=0x51A7E11u;
        public readonly List<SKStrikeState> SKStrikes=new();
        public readonly ElectricFlashState[] ElectricFlashes={new(),new(),new(),new(),new(),new(),new(),new()};
        public readonly List<ElectricSparkFlashState> ElectricSparkFlashes=new();
        public readonly List<ElectricSparkParticle> ElectricSparkParticles=new();
        public readonly List<(int x,int y)> ElectricNearWallTiles=new();
        public string ElectricNearWallDocument="";
        public double ElectricLastTime=-1,ElectricCarry; public uint ElectricRng=0xE1EC7A1u;
        public Vector3 ElectricColor,ElectricLastColor,ElectricTargetColor; public float ElectricSin,ElectricLastSin;
        public Texture DustFlowTexture; public TextureView DustFlowView; public string DustFlowDocument=""; public int DustFlowDirection=-1; public int DustFlowSignature=int.MinValue;
        public readonly List<SwarmerState> SSSwarmers=new();
        public readonly List<Vector2> SSAccessibleTiles=new();
        public string SSAccessDocument=""; public int SSAccessSignature=int.MinValue; public int SSTargetCount=-1;
        public double SSLastTime=-1,SSCarry; public uint SSRng=0x53A2B1u;
    }
    private readonly GameplayFxVisualState gameplayFxVisual=new();

    private bool RenderGameplayEffects(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,MainForm.PreviewRuntimeSettingsBridge roomSettings,byte[] paletteBytes)
    {
        if(state?.Effects==null||atmosphere==null||!atmosphere.ShowEffects)return false;
        string docKey=doc?.FilePath??"";
        if(!string.Equals(gameplayFxVisual.Document,docKey,StringComparison.OrdinalIgnoreCase))
        {
            gameplayFxVisual.Document=docKey;gameplayFxVisual.SKLastTime=-1;gameplayFxVisual.SKCarry=0;gameplayFxVisual.SKLethalCounter=0;gameplayFxVisual.SKCosmeticCounter=0;gameplayFxVisual.SKPrevLethal=float.NaN;gameplayFxVisual.SKPrevCosmetic=float.NaN;gameplayFxVisual.SKBlinded=gameplayFxVisual.SKLastBlinded=0;gameplayFxVisual.SKRng=HashFx(unchecked((uint)(docKey?.GetHashCode()??0))^0x51A7E11u);gameplayFxVisual.SKStrikes.Clear();
            gameplayFxVisual.ElectricLastTime=-1;gameplayFxVisual.ElectricCarry=0;gameplayFxVisual.ElectricRng=HashFx(unchecked((uint)(docKey?.GetHashCode()??0))^0xE1EC7A1u);
            gameplayFxVisual.ElectricColor=gameplayFxVisual.ElectricLastColor=gameplayFxVisual.ElectricTargetColor=Vector3.Zero;gameplayFxVisual.ElectricSin=gameplayFxVisual.ElectricLastSin=0;
            foreach(var ef in gameplayFxVisual.ElectricFlashes){ef.Life=ef.LastLife=0;ef.LifeTime=1;ef.Rad=40;ef.Pos=Vector2.Zero;}
            gameplayFxVisual.ElectricSparkFlashes.Clear();gameplayFxVisual.ElectricSparkParticles.Clear();gameplayFxVisual.ElectricNearWallTiles.Clear();gameplayFxVisual.ElectricNearWallDocument="";
            try{gameplayFxVisual.DustFlowView?.Dispose();}catch{} try{gameplayFxVisual.DustFlowTexture?.Dispose();}catch{} gameplayFxVisual.DustFlowView=null;gameplayFxVisual.DustFlowTexture=null;gameplayFxVisual.DustFlowDocument="";gameplayFxVisual.DustFlowDirection=-1;gameplayFxVisual.DustFlowSignature=int.MinValue;
            gameplayFxVisual.SSSwarmers.Clear();gameplayFxVisual.SSAccessibleTiles.Clear();gameplayFxVisual.SSAccessDocument="";gameplayFxVisual.SSAccessSignature=int.MinValue;gameplayFxVisual.SSTargetCount=-1;gameplayFxVisual.SSLastTime=-1;gameplayFxVisual.SSCarry=0;gameplayFxVisual.SSRng=HashFx(unchecked((uint)(docKey?.GetHashCode()??0))^0x53A2B1u);
        }
        bool any=false;
        var swarm=IntegratedDevToolsRuntime.GetEffect("SSSwarmers");
        if(swarm!=null&&swarm.Amount>0f) any|=RenderSSSwarmersEffect(cl,doc,swarm.Amount,camX,camY,W,H,atmosphere,paletteBytes);
        var electric=IntegratedDevToolsRuntime.GetEffect("ElectricDeath");
        if(electric!=null&&electric.Amount>0f) any|=RenderElectricDeathEffect(cl,doc,electric.Amount,camX,camY,W,H,atmosphere);
        var sk=IntegratedDevToolsRuntime.GetEffect("SKLightning");
        if(sk!=null&&sk.Amount>0f) any|=RenderSKLightningEffect(cl,sk,doc,camX,camY,W,H,atmosphere);
        var dust=IntegratedDevToolsRuntime.GetEffect("DustWave");
        if(dust!=null) any|=RenderDustWaveEffect(cl,doc,dust.Amount,camX,camY,W,H,atmosphere,roomSettings);
        // Lighting/SunBlock/SuperStructureProjector/ProjectedScanLines are owned by
        // RenderPreLevelShadows() because vanilla inserts them in RoomCamera.Shadows.
        // DayNight is already rendered by RainWorldRuntimeRenderer.ResolveDayNightPalette().
        return any;
    }

    private static int DustDirectionBucket(float dir)
    {
        if(dir<.1f)return 0;if(dir<.2f)return 1;if(dir<.3f)return 2;if(dir<.4f)return 3;if(dir<.5f)return 4;return 5;
    }

    private TextureView EnsureDustFlow(LevelDocument doc,float direction)
    {
        if(doc==null)return null;
        int bucket=DustDirectionBucket(direction),rw=Math.Max(1,doc.Width),rh=Math.Max(1,doc.Height);
        string key=doc.FilePath??"";
        // RenderFlowMap is rebuilt from the realized Room tiles. Cache must therefore include geometry,
        // not just filename/direction (editing solids in-place previously left a stale flow texture).
        int sig=HashCode.Combine(rw,rh,bucket);
        unchecked{for(int y=0;y<rh;y++)for(int x=0;x<rw;x++)if(RainWorldGameplayPlacedObjects.Solid(doc,x,y))sig=(sig*16777619)^HashCode.Combine(x,y);}
        if(gameplayFxVisual.DustFlowView!=null&&gameplayFxVisual.DustFlowDirection==bucket&&gameplayFxVisual.DustFlowSignature==sig&&string.Equals(gameplayFxVisual.DustFlowDocument,key,StringComparison.OrdinalIgnoreCase))return gameplayFxVisual.DustFlowView;
        try{gameplayFxVisual.DustFlowView?.Dispose();}catch{} try{gameplayFxVisual.DustFlowTexture?.Dispose();}catch{}
        gameplayFxVisual.DustFlowView=null;gameplayFxVisual.DustFlowTexture=null;gameplayFxVisual.DustFlowDocument=key;gameplayFxVisual.DustFlowDirection=bucket;gameplayFxVisual.DustFlowSignature=sig;

        // Exact structure of MoreSlugcats.DustWave.RenderFlowMap / DustFlowRender.shader:
        // 1) room mask Texture2D (open=R1, solid=R0), 2) firstPass=1 copy into room+40 RT,
        // 3) 127 loop iterations = step 0..253 (first step .6, all remaining .4),
        // 4) firstPass=0 final 8-neighbour max on R. Both RTs are ARGB32, so EVERY blit is
        // quantized to UNorm8; keeping float precision until the end materially changes the field.
        int w=rw+40,h=rh+40,n=w*h;
        byte Q(float v)=>(byte)Math.Clamp((int)MathF.Round(Math.Clamp(v,0f,1f)*255f),0,255);
        float U(byte v)=>v/255f;
        bool Open(int x,int y)=>!RainWorldGameplayPlacedObjects.Solid(doc,Math.Clamp(x,0,rw-1),Math.Clamp(y,0,rh-1));
        float Smooth(float a,float b,float x){float t=Math.Clamp((x-a)/(b-a),0f,1f);return t*t*(3f-2f*t);}
        float Slice(float pos,float width,float x)=>Smooth(1f-width,1f,1f-MathF.Abs(x-pos));
        float Sample(byte[] a,float u,float v){u=Math.Clamp(u,0f,1f);v=Math.Clamp(v,0f,1f);int xx=Math.Clamp((int)MathF.Floor(u*w),0,w-1),yy=Math.Clamp((int)MathF.Floor(v*h),0,h-1);return U(a[yy*w+xx]);}

        System.Drawing.Bitmap uni=null;
        string uniPath=null;
        try
        {
            // RainWorld.DustFlowRenderer samples the real Illustrations/UniNoise.png during the
            // _firstPass=.6 source seeding pass. 0.3.267 had the file in the source tree but the
            // ImGui csproj did not copy it to the build output, so packaged builds silently hit the
            // old fallback value 1.0. That makes specks.r+specks.g == 2, Slice(.9,.1,2) == 0,
            // therefore EVERY directional source texel becomes zero and the whole DustFlow map
            // stays black forever. Use only the authoritative Rain World texture and search every
            // location in which RVE can legitimately carry it.
            uniPath=FirstExisting(
                Path.Combine(extraAssetRoot??"","RainWorld_Data","StreamingAssets","Illustrations","UniNoise.png"),
                Path.Combine(extraAssetRoot??"","RainWorld_Data","StreamingAssets","Illustrations","uninoise.png"),
                Path.Combine(extraAssetRoot??"","Illustrations","UniNoise.png"),
                Path.Combine(extraAssetRoot??"","Illustrations","uninoise.png"),
                Path.Combine(AppContext.BaseDirectory,"Assets","runtime","UniNoise.png"),
                Path.Combine(AppContext.BaseDirectory,"Assets","runtime","uninoise.png"),
                Path.Combine(AppContext.BaseDirectory,"Assets","runtime","Illustrations","UniNoise.png"),
                Path.Combine(AppContext.BaseDirectory,"Assets","runtime","Illustrations","uninoise.png"));
            if(!string.IsNullOrEmpty(uniPath))uni=new System.Drawing.Bitmap(uniPath);
        }
        catch(Exception ex){RuntimeObjectLog.WriteOnce("EFFECT-ASSET-ERROR","DustWave","Illustrations/UniNoise.png","DustFlowRenderer",ex.Message);}
        if(uni==null)
        {
            RuntimeObjectLog.WriteOnce("EFFECT-ASSET-MISSING","DustWave","Illustrations/UniNoise.png","DustFlowRenderer","Authoritative UniNoise texture was not found; refusing the old constant fallback because it mathematically zeroes the DustFlow source pass.");
            return null;
        }
        RuntimeObjectLog.WriteOnce("EFFECT-ASSET","DustWave","Illustrations/UniNoise.png","DustFlowRenderer","loaded "+uniPath);
        float Uni(float u,float v,int ch){u-=MathF.Floor(u);v-=MathF.Floor(v);int xx=Math.Clamp((int)MathF.Floor(u*uni.Width),0,uni.Width-1),yy=Math.Clamp((int)MathF.Floor((1f-v)*uni.Height),0,uni.Height-1);var c=uni.GetPixel(xx,yy);return(ch==0?c.R:c.G)/255f;}
        void Quad(float u,float v,out float qu,out float qv){float tx=1f/w,ty=1f/h;if(tx>ty){qu=u*(ty/tx);qv=v;}else{qu=u;qv=v*(tx/ty);}}
        bool SeedEdge(float u,float v)
        {
            float texel,axis;
            if(bucket==0){texel=1f/h;axis=v;}else if(bucket==1){texel=1f/w;axis=u;}else if(bucket==2){texel=1f/h;axis=1f-v;}else if(bucket==3){texel=1f/w;axis=1f-u;}else if(bucket==4){texel=1f/w;axis=MathF.Abs(u*2f-1f);}else{texel=1f/h;axis=MathF.Abs(v*2f-1f);}
            return axis>=1f-texel*10f;
        }

        // firstPass=1: shader's final if(_firstPass>.75) returns tex2D(_MainTex,i.uv), while
        // vertex expands UV by 40 texels. Source Texture2D is Bilinear+Clamp; source is binary, but
        // emulate bilinear sampling before ARGB32 quantization because the padded rim depends on it.
        byte[] r=new byte[n],g=new byte[n],b=new byte[n];
        float RoomMaskBilinear(float su,float sv)
        {
            su=Math.Clamp(su,0f,1f);sv=Math.Clamp(sv,0f,1f);float fx=su*rw-.5f,fy=sv*rh-.5f;int x0=(int)MathF.Floor(fx),y0=(int)MathF.Floor(fy);float tx=fx-x0,ty=fy-y0;
            float M(int x,int y)=>Open(Math.Clamp(x,0,rw-1),Math.Clamp(y,0,rh-1))?1f:0f;
            float a=M(x0,y0)+(M(x0+1,y0)-M(x0,y0))*tx,c=M(x0,y0+1)+(M(x0+1,y0+1)-M(x0,y0+1))*tx;return a+(c-a)*ty;
        }
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)
        {
            float u=(x+.5f)/w,v=(y+.5f)/h;float su=u*(1f+40f/rw)-20f/rw,sv=v*(1f+40f/rh)-20f/rh;byte q=Q(RoomMaskBilinear(su,sv));int k=y*w+x;r[k]=q;g[k]=0;b[k]=0;
        }

        int[] dx={0,0,1,-1,-1,1,1,-1},dy={1,-1,0,0,-1,1,-1,1};
        byte[] nr=new byte[n],ng=new byte[n],nb=new byte[n];
        for(int stepIndex=0;stepIndex<=253;stepIndex++)
        {
            bool first=stepIndex==0;float step=stepIndex/256f;
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)
            {
                int k=y*w+x;float tr=U(r[k]),tg=U(g[k]),tb=U(b[k]);
                if(first)
                {
                    // _firstPass=.6 block overwrites the propagation result with source seed data.
                    float u=(x+.5f)/w,v=(y+.5f)/h;float right=Sample(r,u+1f/w,v),sos=Math.Max(tr,right);Quad(u,v,out float qu,out float qv);float specks=Uni(qu*.3f,qv*.3f,0)+Uni(qu*.3f,qv*.3f,1);float seed=(SeedEdge(u,v)?1f:0f)*tr*Slice(.9f,.1f,specks);
                    nr[k]=Q(seed);ng[k]=Q(sos);nb[k]=Q(1f-tr);continue;
                }
                float windMap=tg;if(tg>0)tg=1f;float sumR=0,sumB=0;
                for(int j=0;j<8;j++){int xx=Math.Clamp(x+dx[j],0,w-1),yy=Math.Clamp(y+dy[j],0,h-1),kk=yy*w+xx;sumR+=U(r[kk]);sumB+=U(b[kk]);}
                float ur=tr,vb=tb;if(sumR*.1f*tg>0&&ur<1)ur+=1f/255f;if(sumB*.1f>0&&vb<1)vb+=1f/255f;
                float uvx=(x+.5f)/w,uvy=(y+.5f)/h,shadow=0;
                for(int j=0;j<20;j++)
                {
                    float q=j/20f,px=15f,py=-15f+30f*q,vx=uvx-px,vy=uvy-py,len=MathF.Sqrt(vx*vx+vy*vy);if(len<1e-8f)len=1;vx/=len;vy/=len;float nu=uvx-vx*(1f/w)*(step*128f)*2f,nv=uvy-vy*(1f/h)*(step*128f)*2f;float sh=(MathF.Abs(nu-.5f)>.5f||MathF.Abs(nv-.5f)>1f)?1f:Sample(g,nu,nv);shadow+=Math.Clamp(sh,0f,1f);
                }
                shadow=Math.Clamp(Smooth(0,.5f,shadow/20f),0f,1f);shadow=Math.Min(shadow,windMap-.03f);
                nr[k]=Q(ur*tg);ng[k]=Q((shadow+.03f)*tg);nb[k]=Q(vb);
            }
            (r,nr)=(nr,r);(g,ng)=(ng,g);(b,nb)=(nb,b);
        }
        uni?.Dispose();

        // firstPass=0: final output R=max of 8 neighboring R values; G/B unchanged, ARGB32 quantized.
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){int k=y*w+x;byte mx=0;for(int j=0;j<8;j++){int xx=Math.Clamp(x+dx[j],0,w-1),yy=Math.Clamp(y+dy[j],0,h-1);mx=Math.Max(mx,r[yy*w+xx]);}nr[k]=mx;ng[k]=g[k];nb[k]=b[k];}
        var pxOut=new byte[n*4];for(int k=0;k<n;k++){int o=k*4;pxOut[o]=nr[k];pxOut[o+1]=ng[k];pxOut[o+2]=nb[k];pxOut[o+3]=255;}
        var tex=f.CreateTexture(TextureDescription.Texture2D((uint)w,(uint)h,1,1,PixelFormat.R8_G8_B8_A8_UNorm,TextureUsage.Sampled));gd.UpdateTexture(tex,pxOut,0,0,0,(uint)w,(uint)h,1,0,0);gameplayFxVisual.DustFlowTexture=tex;gameplayFxVisual.DustFlowView=f.CreateTextureView(tex);
        RuntimeObjectLog.WriteOnceInterpolated("EFFECT-FLOW","DustWave","DustFlowRender.shader","RenderFlowMap",$"0.3.268 exact RT path + authoritative UniNoise seed: {w}x{h}, step=0..253, per-blit ARGB32 quantization, firstPass=.6 seed, final 8-neighbour R max, geometrySig={sig}");
        return gameplayFxVisual.DustFlowView;
    }

    private bool RenderDustWaveEffect(CommandList cl,LevelDocument doc,float direction,float camX,float camY,int W,int H,RuntimeAtmosphereLayer at,MainForm.PreviewRuntimeSettingsBridge roomSettings)
    {
        // Room.DustStormIntensity = dustStorm ? RainCycle.DustStormProgress * RoomSettings.RainIntensity : 0.
        // DustWave itself sets room.dustStorm=true on load. In preview, Rain Intensity is the room-settings
        // multiplier; the time component emulates only RainCycle.DustStormProgress (InverseLerp(1000,300,timer)).
        float roomRain=Math.Clamp(roomSettings?.RainIntensity??1f,0f,1f);
        float progress;
        if(at!=null&&at.Rain)progress=Math.Clamp(at.RainIntensity,0f,1f);
        else
        {
            // Inspector cycle through the exact DustStormProgress domain, deliberately independent of
            // ordinary rain: vanilla DustWave begins before death rain and is driven by RainCycle.timer.
            double phase=(at?.RuntimeTime??0.0)/17.5;progress=(float)(phase-Math.Floor(phase));
        }
        float dustStormIntensity=progress*roomRain;
        float mPos=Math.Clamp((dustStormIntensity+.04f)/.39f,0f,1f);
        if(mPos>=1f)return false; // DustWave.DrawSprites: isVisible = mPos < 1
        var flow=EnsureDustFlow(doc,direction);if(flow==null)return false;

        // InitiateSprites uses Futile_White scaleX/Y=100. Futile_White is 16x16 => a fixed 1600x1600
        // GrabShaders sprite, centered on screen (not a W x H quad). Overscan is intentional vanilla behavior.
        Vector2 center=new(camX+W*.5f,camY+H*.5f);
        bool drew=DrawPass3Quad(cl,center,1600f,1600f,0,new Vector4(mPos,0,0,1),56,flow,at?.ShaderRainTime??0f,new Vector4(doc?.Width??1,doc?.Height??1,direction,dustStormIntensity),camX,camY,W,H,false,.5f,.5f,activeCameraBindings?.GrabView);
        RuntimeObjectLog.WriteOnceInterpolated("EFFECT-RUNTIME","DustWave","RoomEffect","MoreSlugcats.DustWave + DustFlowRenderer + DustWaveLevel",$"0.3.268 full source parity + fixed DustFlow source seed: fixed 1600px GrabShaders sprite; DustStormIntensity=progress*RoomSettings.RainIntensity; direction={direction:0.###}, progress={progress:0.###}, roomRain={roomRain:0.###}, intensity={dustStormIntensity:0.###}, mPos={mPos:0.###}");
        return drew;
    }

    private int EnsureSSAccessibleTiles(LevelDocument doc)
    {
        if(doc==null)return 0;
        int rw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),rh=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));
        // CoralNeuronSystem uses Fly CreatureSpecificAImap.accessableTiles. Preview has no realized
        // AImap, so reconstruct the local contract from actual room terrain: every non-solid tile
        // connected to room air is a candidate, with solid/out-of-bounds cells excluded.
        int sig=HashCode.Combine(rw,rh);
        unchecked
        {
            int h=17;
            for(int y=0;y<rh;y++)for(int x=0;x<rw;x++)if(RainWorldGameplayPlacedObjects.Solid(doc,x,y))h=h*31+HashCode.Combine(x,y);
            sig=HashCode.Combine(sig,h);
        }
        string key=doc.FilePath??"";
        if(sig==gameplayFxVisual.SSAccessSignature&&string.Equals(key,gameplayFxVisual.SSAccessDocument,StringComparison.OrdinalIgnoreCase))return gameplayFxVisual.SSAccessibleTiles.Count;
        gameplayFxVisual.SSAccessSignature=sig;gameplayFxVisual.SSAccessDocument=key;gameplayFxVisual.SSAccessibleTiles.Clear();
        for(int y=0;y<rh;y++)for(int x=0;x<rw;x++)
        {
            if(RainWorldGameplayPlacedObjects.Solid(doc,x,y))continue;
            gameplayFxVisual.SSAccessibleTiles.Add(new Vector2(x*20f+10f,y*20f+10f));
        }
        // Geometry changed => vanilla would rebuild the AI map and PlaceSwarmers from scratch.
        gameplayFxVisual.SSSwarmers.Clear();gameplayFxVisual.SSTargetCount=-1;gameplayFxVisual.SSLastTime=-1;gameplayFxVisual.SSCarry=0;
        return gameplayFxVisual.SSAccessibleTiles.Count;
    }

    private void SyncSSSwarmers(LevelDocument doc,float amount)
    {
        int poolCount=EnsureSSAccessibleTiles(doc);
        int target=Math.Max(0,(int)(poolCount*.05f*Math.Clamp(amount,0f,1f)));
        // No arbitrary preview cap: PlaceSwarmers uses the exact 5% * Amount rule.
        if(target==gameplayFxVisual.SSTargetCount&&gameplayFxVisual.SSSwarmers.Count==target)return;
        gameplayFxVisual.SSTargetCount=target;
        var list=gameplayFxVisual.SSSwarmers;
        while(list.Count>target)list.RemoveAt(list.Count-1);
        SwarmerBehavior shared=list.Count>0?list[0].CurrentBehavior:null;
        while(list.Count<target&&poolCount>0)
        {
            int pick=Math.Min(poolCount-1,(int)(GP01(ref gameplayFxVisual.SSRng)*poolCount));
            var sw=NewSwarmer(gameplayFxVisual.SSAccessibleTiles[pick],ref gameplayFxVisual.SSRng);
            // CoralNeuronSystem.PlaceSwarmers creates one Behavior and assigns the same struct
            // to all following SSOracleSwarmers, which is what causes the room-wide coherent swarm.
            if(shared==null)shared=sw.CurrentBehavior;else sw.CurrentBehavior=shared;
            sw.Color=sw.CurrentBehavior.Color;
            sw.Dark=(IntegratedDevToolsRuntime.State?.Room?.Palette??0)==24 || (IntegratedDevToolsRuntime.State?.Room?.FadePalette??-1)==24;
            list.Add(sw);
        }
    }

    private bool RenderSSSwarmersEffect(CommandList cl,LevelDocument doc,float amount,float camX,float camY,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        SyncSSSwarmers(doc,amount);
        var swarm=gameplayFxVisual.SSSwarmers;if(swarm.Count==0)return false;
        double now=at?.RuntimeTime??0;
        if(gameplayFxVisual.SSLastTime<0)gameplayFxVisual.SSLastTime=now-1.0/40.0;
        double dt=Math.Clamp(now-gameplayFxVisual.SSLastTime,0,.25);gameplayFxVisual.SSLastTime=now;gameplayFxVisual.SSCarry+=dt*40.0;
        int steps=Math.Min(10,(int)gameplayFxVisual.SSCarry);gameplayFxVisual.SSCarry-=steps;
        float gravity=CBRoomGravity(IntegratedDevToolsRuntime.State,now);
        for(int q=0;q<steps;q++)for(int i=0;i<swarm.Count;i++)StepSwarmer(swarm[i],swarm,doc,gravity);
        for(int i=0;i<swarm.Count;i++)DrawSwarmer(cl,swarm[i],camX,camY,W,H,pal);
        RuntimeObjectLog.WriteOnceInterpolated("EFFECT-RUNTIME","SSSwarmers","RoomEffect","Room.Loaded -> CoralNeuronSystem.AIMapReady -> PlaceSwarmers",$"0.3.298: Fly-accessible air pool={gameplayFxVisual.SSAccessibleTiles.Count}; count=floor(pool*.05*Amount)={swarm.Count}; shared Behavior swarm; 40Hz OracleSwarmer/SSOracleSwarmer movement + terrain collision; exact inherited 5-sprite lease Futile_White + JetFishEyeA + 2x deerEyeA2 + JetFishEyeB now preloaded for RoomEffect; palette24Dark={(swarm.Count>0&&swarm[0].Dark)}");
        return true;
    }

    private static float ElectricRand(ref uint r)
    {
        r^=r<<13;r^=r>>17;r^=r<<5;return (r&0x00ffffff)/16777215f;
    }

    private static float ElectricLerp(float a,float b,float t)=>a+(b-a)*t;

    private static float ElectricInvLerp(float a,float b,float v)=>Math.Clamp((v-a)/(b-a),0f,1f);

    private void EnsureElectricNearWallTiles(LevelDocument doc)
    {
        string key=doc?.FilePath??"";
        if(string.Equals(key,gameplayFxVisual.ElectricNearWallDocument,StringComparison.OrdinalIgnoreCase)&&gameplayFxVisual.ElectricNearWallTiles.Count>0)return;
        gameplayFxVisual.ElectricNearWallDocument=key;gameplayFxVisual.ElectricNearWallTiles.Clear();
        if(doc==null)return;
        // ElectricDeath.AIMapReady(): every tile with aimap.getTerrainProximity(x,y) == 1.
        // The standalone editor has no realized AImap, so derive the same one-tile wall ring from
        // the room geometry instead of scattering sparks arbitrarily through open space.
        for(int y=0;y<doc.Height;y++)for(int x=0;x<doc.Width;x++)
            if(GameplayTerrainProximityTile(doc,x,y,2)==1)gameplayFxVisual.ElectricNearWallTiles.Add((x,y));
    }

    private void SpawnElectricSparkFlash(Vector2 pos,float size,ref uint rng)
    {
        gameplayFxVisual.ElectricSparkFlashes.Add(new GameplayFxVisualState.ElectricSparkFlashState{
            Pos=pos,Size=size,Life=1f,LastLife=1f,LifeTime=ElectricLerp(2f,16f,size*ElectricRand(ref rng))});
    }

    private void StepElectricDeath(LevelDocument doc,float intensity,float camX,float camY,int W,int H)
    {
        ref uint rng=ref gameplayFxVisual.ElectricRng;
        gameplayFxVisual.ElectricLastSin=gameplayFxVisual.ElectricSin;
        gameplayFxVisual.ElectricSin+=intensity*.1f;
        foreach(var f in gameplayFxVisual.ElectricFlashes)
        {
            if(f.Life<=0f&&f.LastLife<=0f)
            {
                // LightFlash.Reset(): screen-space, not room-space.
                f.Pos=new Vector2(W*ElectricRand(ref rng),H*ElectricRand(ref rng));
                f.LifeTime=ElectricLerp(3f,ElectricLerp(34f,12f,intensity),ElectricRand(ref rng));
                f.Rad=ElectricLerp(40f,800f,ElectricRand(ref rng)*ElectricLerp(.5f,1f,intensity));
                f.Life=f.LastLife=1f;
            }
            else { f.LastLife=f.Life;f.Life=Math.Max(0f,f.Life-1f/Math.Max(.001f,f.LifeTime)); }
        }

        gameplayFxVisual.ElectricLastColor=gameplayFxVisual.ElectricColor;
        gameplayFxVisual.ElectricColor=Vector3.Lerp(gameplayFxVisual.ElectricColor,gameplayFxVisual.ElectricTargetColor,ElectricRand(ref rng)*.3f);
        // Preserve the decompiled branch structure exactly: each else-if consumes a fresh Random.value.
        if(ElectricRand(ref rng)<1f/3f)gameplayFxVisual.ElectricTargetColor.X=ElectricRand(ref rng);
        else if(ElectricRand(ref rng)<1f/3f)gameplayFxVisual.ElectricTargetColor.Y=ElectricRand(ref rng);
        else if(ElectricRand(ref rng)<1f/3f)gameplayFxVisual.ElectricTargetColor.Z=ElectricRand(ref rng);

        EnsureElectricNearWallTiles(doc);
        // Update(): spontaneous wall spark chance = InverseLerp(1000,9120,tile area) * Intensity.
        int area=Math.Max(1,(doc?.Width??1)*(doc?.Height??1));
        if(gameplayFxVisual.ElectricNearWallTiles.Count>0 && ElectricRand(ref rng)<ElectricInvLerp(1000f,9120f,area)*intensity)
        {
            var t=gameplayFxVisual.ElectricNearWallTiles[Math.Min(gameplayFxVisual.ElectricNearWallTiles.Count-1,(int)(ElectricRand(ref rng)*gameplayFxVisual.ElectricNearWallTiles.Count))];
            Vector2 pos=new(t.x*20f+10f+ElectricLerp(-10f,10f,ElectricRand(ref rng)),t.y*20f+10f+ElectricLerp(-10f,10f,ElectricRand(ref rng)));
            float size=ElectricRand(ref rng)*intensity;
            if(pos.X>=camX-50&&pos.X<=camX+W+50&&pos.Y>=camY-50&&pos.Y<=camY+H+50)SpawnElectricSparkFlash(pos,size,ref rng);
        }

        // SparkFlash.Update(): one green Spark every 40 Hz tick, then lifetime decay.
        for(int i=gameplayFxVisual.ElectricSparkFlashes.Count-1;i>=0;i--)
        {
            var sf=gameplayFxVisual.ElectricSparkFlashes[i];
            float ang=ElectricRand(ref rng)*MathF.PI*2f,spd=60f*ElectricRand(ref rng);
            int lifeFrames=4+(int)(ElectricRand(ref rng)*47f);
            gameplayFxVisual.ElectricSparkParticles.Add(new GameplayFxVisualState.ElectricSparkParticle{Pos=sf.Pos,LastPos=sf.Pos,Vel=new Vector2(MathF.Cos(ang),MathF.Sin(ang))*spd/40f,Life=lifeFrames,MaxLife=lifeFrames});
            if(sf.Life<=0f&&sf.LastLife<=0f){gameplayFxVisual.ElectricSparkFlashes.RemoveAt(i);continue;}
            sf.LastLife=sf.Life;sf.Life=Math.Max(0f,sf.Life-1f/Math.Max(.001f,sf.LifeTime));
        }
        for(int i=gameplayFxVisual.ElectricSparkParticles.Count-1;i>=0;i--)
        {
            var sp=gameplayFxVisual.ElectricSparkParticles[i];sp.LastPos=sp.Pos;sp.Pos+=sp.Vel;sp.Vel*=.9f;sp.Life-=1f;
            if(sp.Life<=0)gameplayFxVisual.ElectricSparkParticles.RemoveAt(i);
        }
    }

    private bool RenderElectricDeathEffect(CommandList cl,LevelDocument doc,float amount,float camX,float camY,int W,int H,RuntimeAtmosphereLayer at)
    {
        // ElectricDeath.Intensity = effect.amount * Pow(InverseLerp(cycleLength-400,cycleLength+1200,timer),2.2).
        // Preview has no story RainCycle timer. Its Rain toggle means the cycle has entered the end-rain
        // interval, while RainIntensity is the exposed progress/strength adapter for that interval.
        float cycleRamp=at.Rain?MathF.Pow(Math.Clamp(at.RainIntensity,0f,1f),2.2f):0f;
        float intensity=Math.Clamp(amount,0f,1f)*cycleRamp;
        if(intensity<=0f)
        {
            gameplayFxVisual.ElectricLastTime=at.RuntimeTime;gameplayFxVisual.ElectricCarry=0;
            gameplayFxVisual.ElectricSparkFlashes.Clear();gameplayFxVisual.ElectricSparkParticles.Clear();
            RuntimeObjectLog.WriteOnce("EFFECT-INERT","ElectricDeath","RoomEffect","ElectricDeath.Intensity","Vanilla is cycle-driven. Preview Rain must be active and Rain Intensity supplies the end-cycle progress adapter; effect presence alone draws nothing");
            return false;
        }

        double now=at.RuntimeTime;if(gameplayFxVisual.ElectricLastTime<0)gameplayFxVisual.ElectricLastTime=now-1.0/40.0;
        double ticks=Math.Max(0,now-gameplayFxVisual.ElectricLastTime)*40.0+gameplayFxVisual.ElectricCarry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);
        gameplayFxVisual.ElectricCarry=ticks-Math.Floor(ticks);gameplayFxVisual.ElectricLastTime=now;for(int q=0;q<steps;q++)StepElectricDeath(doc,intensity,camX,camY,W,H);
        float ts=Math.Clamp((float)gameplayFxVisual.ElectricCarry,0f,1f);
        Vector3 col=Vector3.Lerp(gameplayFxVisual.ElectricLastColor,gameplayFxVisual.ElectricColor,ts);
        float sin=ElectricLerp(gameplayFxVisual.ElectricLastSin,gameplayFxVisual.ElectricSin,ts);
        float alpha=MathF.Pow(intensity,.5f)*ElectricLerp(.5f+.5f*MathF.Sin(sin*MathF.PI*2f),1f,MathF.Pow(intensity,4f));

        // InitiateSprites sprite[0]: Futile_White, ElectricDeath shader, scaleX=87.5 scaleY=50,
        // centered on the RainWorld screen. Its vertex color carries the evolving RGB and alpha.
        bool any=DrawPass3Quad(cl,new Vector2(camX+W*.5f,camY+H*.5f),W,H,0,new Vector4(col.X,col.Y,col.Z,alpha),55,extraWhiteView,at.ShaderRainTime,Vector4.Zero,camX,camY,W,H,false,.5f,.5f,grabOverride:activeCameraBindings?.GrabView);

        // DrawSprites sprites[1..8]: green LightSource sprites in the Water container.
        for(int i=0;i<gameplayFxVisual.ElectricFlashes.Length;i++)
        {
            var f=gameplayFxVisual.ElectricFlashes[i];float life=ElectricLerp(f.LastLife,f.Life,ts);if(life<=0f)continue;
            uint h=HashFx((uint)(i*977)^unchecked((uint)(now*4000)));float jitter=.8f+((h&0xffff)/65535f)*.4f,aj=.6f+(((h>>16)&0xffff)/65535f)*.4f;
            float scale=ElectricLerp(.5f,1f,MathF.Sin(life*MathF.PI))*jitter*f.Rad/8f;
            float a=MathF.Sin(life*MathF.PI)*aj*.6f*intensity;
            // Futile_White is 16 px: sprite.scale * 16 => diameter = scale*16 = rad*2*factor.
            float radius=scale*8f;if(radius>1f&&a>0f)RenderExplicitLight(cl,new Vector2(camX+f.Pos.X,camY+f.Pos.Y),radius,new Vector4(0,1,0,1),a,camX,camY,W,H,false);
            any=true;
        }

        // SparkFlash: exact three green layers (LightSourceBothSides, FlatLightBothSides,
        // FlareBombBothSides) plus the emitted green Spark trail. The existing runtime light paths
        // reproduce the first two shaders; the flare core is represented by an atlas white radial core.
        foreach(var sf in gameplayFxVisual.ElectricSparkFlashes)
        {
            float life=ElectricLerp(sf.LastLife,sf.Life,ts);if(life<=0)continue;uint h=HashFx(unchecked((uint)(sf.Pos.X*17+sf.Pos.Y*31+now*1000)));
            float pulse=MathF.Pow(Math.Max(0,MathF.Sin(life*MathF.PI)),.5f);float num=ElectricLerp(20f,120f,MathF.Pow(sf.Size,1.5f));float j=.8f+(h&0xffff)/65535f*.4f,aj=.6f+((h>>16)&0xffff)/65535f*.4f;
            Vector2 p=sf.Pos;RenderExplicitLight(cl,p,pulse*j*num*2f,new Vector4(0,1,0,1),pulse*aj,camX,camY,W,H,false);
            RenderExplicitLight(cl,p,pulse*j*num*2f,new Vector4(0,1,0,1),pulse*aj*.2f,camX,camY,W,H,true);
            float flareScale=ElectricLerp(.5f,1f,MathF.Sin(life*MathF.PI))*j*num/8f,flareA=MathF.Sin(life*MathF.PI)*((h>>8)&0xffff)/65535f;
            DrawFutileSprite(cl,"Futile_White",p,Math.Max(.01f,flareScale),Math.Max(.01f,flareScale),0,new Vector4(0,1,0,flareA),.5f,.5f,camX,camY,W,H);any=true;
        }
        foreach(var sp in gameplayFxVisual.ElectricSparkParticles)
        {
            float a=Math.Clamp(sp.Life/Math.Max(1f,sp.MaxLife),0f,1f);Vector2 p=Vector2.Lerp(sp.LastPos,sp.Pos,ts);float rot=MathF.Atan2(sp.Vel.Y,sp.Vel.X)*180f/MathF.PI-90f;
            DrawFutileSprite(cl,"pixel",p,1f,Math.Max(1.5f,sp.Vel.Length()*2f),rot,new Vector4(0,1,0,a),.5f,0f,camX,camY,W,H);any=true;
        }
        RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","ElectricDeath","RoomEffect","ElectricDeath.cs + ElectricDeath.shader + SparkFlash","Full source revamp: cycle intensity curve, full-screen depth/noise field, 8 LightFlash instances, AI-map-equivalent wall-ring spontaneous SparkFlash events and green Spark emission");
        return any;
    }

    private uint SKNext()
    {
        uint x=gameplayFxVisual.SKRng;if(x==0)x=0x51A7E11u;x^=x<<13;x^=x>>17;x^=x<<5;gameplayFxVisual.SKRng=x;return x;
    }
    private float SKRand()=> (SKNext()&0x00ffffff)/16777215f;
    private int SKRange(int minInclusive,int maxExclusive)
    {
        if(maxExclusive<=minInclusive)return minInclusive;return minInclusive+(int)(SKRand()*(maxExclusive-minInclusive));
    }

    private bool RenderSKLightningEffect(CommandList cl,IntegratedDevToolsState.EffectInstance e,LevelDocument doc,float camX,float camY,int W,int H,RuntimeAtmosphereLayer at)
    {
        float amount=Math.Clamp(e.Amount,0,1);
        float lethal=e.ExtraAmounts!=null&&e.ExtraAmounts.Length>0?Math.Clamp(e.ExtraAmounts[0],0,1):.1f;
        float cosmetic=e.ExtraAmounts!=null&&e.ExtraAmounts.Length>1?Math.Clamp(e.ExtraAmounts[1],0,1):.1f;
        float hue=Math.Clamp(IntegratedDevToolsRuntime.GetEffect("SKLightningHue")?.Amount??.535f,0,1);Vector4 main=Hsl(hue,1f,.5f);
        int LethalDelay()=>SKRange(120,280+(int)(1200f*(1f-amount*lethal)));
        int CosmeticDelay()=>SKRange(20,120+(int)(4800f*(1f-amount*cosmetic)));

        // Constructor -> UpdateEffectParameters(): changing lethal/cosmetic resets that Counter to max.
        // This includes first realization because both fields start at 0 before effect values are read.
        if(float.IsNaN(gameplayFxVisual.SKPrevLethal)||gameplayFxVisual.SKPrevLethal!=lethal){gameplayFxVisual.SKPrevLethal=lethal;gameplayFxVisual.SKLethalCounter=LethalDelay();}
        if(float.IsNaN(gameplayFxVisual.SKPrevCosmetic)||gameplayFxVisual.SKPrevCosmetic!=cosmetic){gameplayFxVisual.SKPrevCosmetic=cosmetic;gameplayFxVisual.SKCosmeticCounter=CosmeticDelay();}

        double now=at?.RuntimeTime??0.0;if(gameplayFxVisual.SKLastTime<0)gameplayFxVisual.SKLastTime=now;
        double dt=Math.Clamp(now-gameplayFxVisual.SKLastTime,0,.25);gameplayFxVisual.SKLastTime=now;gameplayFxVisual.SKCarry+=dt*40.0;
        int steps=Math.Min(20,(int)gameplayFxVisual.SKCarry);gameplayFxVisual.SKCarry-=steps;
        for(int step=0;step<steps;step++)
        {
            gameplayFxVisual.SKLastBlinded=gameplayFxVisual.SKBlinded;
            // LightningMaker.Update uses beamVisible from the preceding DrawSprites call.
            bool oldBeam=gameplayFxVisual.SKStrikes.Exists(q=>!q.IsBG&&q.Segments.Count>0&&q.Anim<1f);
            if(oldBeam&&gameplayFxVisual.SKBlinded<2f)gameplayFxVisual.SKBlinded+=.1f;else if(gameplayFxVisual.SKBlinded>0)gameplayFxVisual.SKBlinded-=.02f;
            gameplayFxVisual.SKBlinded=Math.Clamp(gameplayFxVisual.SKBlinded,0,2f);

            if(gameplayFxVisual.SKLethalCounter>0)--gameplayFxVisual.SKLethalCounter;
            if(gameplayFxVisual.SKCosmeticCounter>0)--gameplayFxVisual.SKCosmeticCounter;
            if(gameplayFxVisual.SKLethalCounter<=0&&lethal!=0&&amount!=0)
            {
                Vector2? p=FindSKStrikePosition(doc,20);
                if(p.HasValue)
                {
                    Vector2 sp=p.Value-Vector2.UnitY*10f;int tx=(int)MathF.Floor(p.Value.X/20f),ty=(int)MathF.Floor(p.Value.Y/20f);
                    if(RainWorldRoomSpace.RuntimeFeaturesAt(doc,tx,ty)?.Contains(2)==true)sp+=Vector2.UnitY*20f;
                    if(at?.Water!=null&&sp.Y<at.Water.FWaterLevel)sp.Y=at.Water.FWaterLevel;
                    gameplayFxVisual.SKStrikes.Add(new GameplayFxVisualState.SKStrikeState{Lethal=true,IsBG=false,Pos=sp,Buildup=400,ReadyHold=0,Anim=0,Seed=SKNext()});
                    gameplayFxVisual.SKLethalCounter=LethalDelay();
                }
                // Source does NOT reset the counter when FindStrikePosition fails; it tries again next tick.
            }
            if(gameplayFxVisual.SKCosmeticCounter<=0&&cosmetic!=0&&amount!=0)
            {
                Vector2 p=new(W*.5f+SKRange(-300,300),H*.5f+SKRange(-200,0));var st=new GameplayFxVisualState.SKStrikeState{IsBG=true,Pos=p,Buildup=0,Anim=0,Seed=SKNext()};BuildSKSegments(st,doc);gameplayFxVisual.SKStrikes.Add(st);gameplayFxVisual.SKCosmeticCounter=CosmeticDelay();
            }
            for(int i=gameplayFxVisual.SKStrikes.Count-1;i>=0;i--)
            {
                var st=gameplayFxVisual.SKStrikes[i];
                if(st.Buildup>0)
                {
                    --st.Buildup;
                    if(st.Buildup==0){BuildSKSegments(st,doc);st.Ready=true;st.ReadyHold=4;st.Anim=0;}
                }
                else if(st.ReadyHold>0)--st.ReadyHold;
                if(st.Segments.Count>0)
                {
                    st.Anim+=st.IsBG?.10f:.05f;
                    if(st.Anim>5f)gameplayFxVisual.SKStrikes.RemoveAt(i);
                }
            }
        }

        bool any=false;float waterLevel=at?.Water!=null?1f-((at.Water.FWaterLevel-camY)/Math.Max(1f,H)):-1000f;
        float blind=Math.Clamp(gameplayFxVisual.SKBlinded,0,2f);
        foreach(var st in gameplayFxVisual.SKStrikes)
        {
            if(st.Buildup>0)
            {
                float perc=1f-st.Buildup/400f;if(st.Buildup>=400)perc=0;float exp=perc<=0?0:MathF.Pow(2f,10f*(perc-1f));float rr=(perc+exp)*.5f;
                // StaticBuildup DrawSprites uses a real LightningBolt shader sprite, scaleX=8, scaleY=6,
                // anchorY=.1 and color=(rr,0,hue,1). Reuse RVE's source port of LightningBolt.shader.
                DrawExtraQuad(cl,st.Pos,64f,48f,0,4,new Vector4(0,rr,0,hue),Vector4.One,camX,camY,W,H,(float)(at?.ShaderRainTime??0),true,false,-1,1f);any=true;continue;
            }

            float num=st.Anim,alpha=1f-MathF.Abs(Math.Clamp(num*.5f,0f,1f)-.5f)*2f,red=Math.Clamp(num,0f,1f),blue=Math.Clamp((num-1f)/4f,0f,1f);
            foreach(var seg in st.Segments)
            {
                Vector2 a=seg.a;if(st.IsBG)a+=new Vector2(camX,camY);
                DrawSKLightningMeshExact(cl,a,seg.rot,seg.sx,seg.sy,seg.coord,new Vector4(red,0,blue,alpha),main,st.IsBG?57:58,waterLevel,blind,at?.ShaderRainTime??0f,camX,camY,W,H);any=true;
            }
            if(st.IsBG)
            {
                Vector2 p=st.Pos+new Vector2(camX,camY);DrawPass3Quad(cl,p,3200f,3200f,0,new Vector4(main.X,main.Y,main.Z,num*.25f),59,extraWhiteView,at?.ShaderRainTime??0f,new Vector4(main.X,main.Y,main.Z,0),camX,camY,W,H,true,.5f,.5f,activeCameraBindings?.GrabView);
            }
            else if(num<=5f)
            {
                // type 2 is LightSource.shader with the "bright" keyword: alpha is multiplied by 4.
                float flashA=num>0?Math.Clamp(1f-num,0f,1f):0f;if(flashA>0)RenderExplicitLight(cl,st.Pos,Math.Max(W,H)*2f,Vector4.One,Math.Clamp(flashA*4f,0f,4f),camX,camY,W,H,false);
                // type 3 is FlatLight: source color is white->mainColor over num and has the exact alpha envelope.
                float flatA=num>0?Math.Clamp(1f-num,0f,1f)*.5f+Math.Clamp(1f-num*3f,0f,1f)*2f:0f;Vector4 flat=Lerp(Vector4.One,main,Math.Clamp(num,0f,1f));if(flatA>0)RenderExplicitLight(cl,st.Pos,400f,flat,flatA,camX,camY,W,H,true);
            }
        }
        RuntimeObjectLog.WriteOnceInterpolated("EFFECT-RUNTIME","SKLightning","RoomEffect","Watcher.LethalThunderStorm + LightningMaker + LightningBolt.shader + SKLightning.shader",$"0.3.267 deep parity: constructor counter reset, exact delays, StaticBuildup position/LightningBolt shader/ExpEase, 400+4 frame strike sequence, foreground blindness, source flashes and ArrangeSprites/Branch; hue={hue:0.###}");
        return any;
    }

    private bool DrawSKLightningMeshExact(CommandList cl,Vector2 pos,float ang,float scaleX,float scaleY,Vector2 coord,Vector4 spriteColor,Vector4 main,int kind,float waterLevel,float blinded,float rain,float camX,float camY,int W,int H)
    {
        // LightningMaker.boltVerts = (-8,-2),(-8,18),(8,-2),(8,18), UVs=(0,0),(0,1),(1,0),(1,1).
        float rad=ang*MathF.PI/180f;Vector2 up=new(MathF.Sin(rad),MathF.Cos(rad)),right=new(MathF.Cos(rad),-MathF.Sin(rad));
        Vector2 P(float x,float y)=>pos+right*(x*scaleX)+up*(y*scaleY);
        Vector2 p0=P(-8,-2),p1=P(-8,18),p2=P(8,-2),p3=P(8,18);
        var v=new List<Pass3Vertex>(4){P3V(p0,new Vector2(0,0),spriteColor,p0/20f,camX,camY,W,H),P3V(p1,new Vector2(0,1),spriteColor,p1/20f,camX,camY,W,H),P3V(p2,new Vector2(1,0),spriteColor,p2/20f,camX,camY,W,H),P3V(p3,new Vector2(1,1),spriteColor,p3/20f,camX,camY,W,H)};
        var ii=new List<ushort>{0,1,2,2,1,3};
        return DrawPass3Mesh(cl,v,ii,kind,extraWhiteView,rain,new Vector4(main.X,main.Y,main.Z,0),true,W,H,p2:new Vector4(coord.X,coord.Y,waterLevel,blinded));
    }

    private Vector2? FindSKStrikePosition(LevelDocument doc,int tries)
    {
        if(doc==null)return null;int rw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),rh=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));
        for(int t=0;t<tries;t++)
        {
            int x=SKRange(0,rw);
            // AImapper.FindFallRiskOfCurrentTile propagates the lowest air tile sitting on solid
            // upward through the contiguous open column.  Reconstruct that exact fallRiskTile.y.
            int landing=-1;for(int y=0;y<rh;y++){bool open=!RainWorldGameplayPlacedObjects.Solid(doc,x,y);bool support=y==0||RainWorldGameplayPlacedObjects.Solid(doc,x,y-1);if(open&&support){landing=y;break;}}
            if(landing<0)continue;
            if(landing<=0)return RainWorldGameplayPlacedObjects.TileCenter(x,landing);
            bool blocked=false;
            for(int y=rh;y>landing;y--)
            {
                var features=RainWorldRoomSpace.RuntimeFeaturesAt(doc,x,y);
                if(features?.Contains(2)==true)return RainWorldGameplayPlacedObjects.TileCenter(x,y); // verticalBeam
                if(features?.Contains(1)==true&&SKRand()>.8f)return RainWorldGameplayPlacedObjects.TileCenter(x,y); // horizontalBeam
                for(int d=1;d<8;d++)
                {
                    int lx=x-d,rx=x+d;
                    if(lx>=0&&RainWorldRoomSpace.RuntimeFeaturesAt(doc,lx,y)?.Contains(2)==true)return RainWorldGameplayPlacedObjects.TileCenter(lx,y);
                    if(rx<rw&&RainWorldRoomSpace.RuntimeFeaturesAt(doc,rx,y)?.Contains(2)==true)return RainWorldGameplayPlacedObjects.TileCenter(rx,y);
                }
                if(y<rh&&RainWorldGameplayPlacedObjects.Solid(doc,x,y)){blocked=true;break;}
            }
            if(!blocked)return RainWorldGameplayPlacedObjects.TileCenter(x,landing);
        }
        return null;
    }

    private static Vector2 SKDegVec(float ang){float r=ang*MathF.PI/180f;return new Vector2(MathF.Sin(r),MathF.Cos(r));}

    private void BuildSKSegments(GameplayFxVisualState.SKStrikeState st,LevelDocument doc)
    {
        st.Segments.Clear();int pixelH=Math.Max(20,(doc==null?40:RainWorldRoomSpace.RuntimeHeight(doc))*20);int total=st.IsBG?20:(int)(pixelH*1.5f)/150;
        int segNum=total;float rotation=0f;Vector2 pos=st.Pos;int maxExclusive=st.IsBG?25:15;int number=0;
        while(segNum>=0&&number<400)
        {
            float ang;if(segNum==total){ang=rotation;pos+=new Vector2(0,-20f);}else ang=rotation+SKRange(-maxExclusive,maxExclusive);
            Vector2 b=pos+SKDegVec(ang)*(st.IsBG?60f:150f);
            Vector2 coord=new(segNum/(float)(total+1),(segNum+1)/(float)(total+1));
            st.Segments.Add((pos,b,ang,st.IsBG?3f:16f,(b-pos).Length()/16f,coord,SKNext()));number++;
            pos=b;rotation=ang;
            if(SKRand()<.3f&&st.IsBG)BuildSKBranch(st,ref number,pos,rotation,segNum,total);
            --segNum;
        }
    }

    private void BuildSKBranch(GameplayFxVisualState.SKStrikeState st,ref int number,Vector2 start,float rotation,int segNum,int total)
    {
        rotation+=SKRange(25,45)*(SKRand()-.5f<0?-1f:1f);int total1=total-2;if(segNum>total1)return;float rot=rotation;Vector2 pos=start;
        while(number<400)
        {
            float ang=rot+SKRange(-25,25);Vector2 delta=SKDegVec(ang)*(st.IsBG?40f:140f);Vector2 b=pos-delta;
            Vector2 coord=new(segNum/(float)(total+1),(segNum+1)/(float)(total+1));
            st.Segments.Add((b,pos,ang,st.IsBG?2f:12f,delta.Length()/16f,coord,SKNext()));number++;pos=b;rot=ang;++segNum;
            if(SKRand()<.3f&&st.IsBG)BuildSKBranch(st,ref number,pos,rot,segNum,total1);
            if(segNum>total-1)break;
        }
    }



    private bool RenderProjectedScanLinesEffect(CommandList cl,LevelDocument doc,float amount,float camX,float camY,int W,int H,RuntimeAtmosphereLayer at)
    {
        float roomW=Math.Max(20,(doc?.Width??70)*20f),roomH=Math.Max(20,(doc?.Height??40)*20f);
        int ideal=(int)((((roomW/20f)*(roomH/20f))+(Math.Max(roomW/20f,roomH/20f)-((roomW/20f)*(roomH/20f)))*.5f)/2000f*10f*Math.Clamp(amount,0,1));
        if(ideal<=0)return false;
        var v=new List<ColorVertex>();var ii=new List<ushort>();float tick=(float)(at.RuntimeTime*40.0);
        for(int n=0;n<ideal;n++)
        {
            uint h=HashFx((uint)(n*977+31));bool vertical=((h&0xffff)/65535f)>roomH/(roomH+roomW);float speed=.5f+3f*(((h>>16)&255)/255f);if((h&0x10000)!=0)speed=-speed;
            float span=vertical?roomW:roomH;float pos=((h>>8)&0xffff)/65535f*span+speed*tick;pos=(pos+200f)%(span+400f)-200f;
            Vector4 c=new(0,0,0,1);
            if(vertical)AddQuad(v,ii,new(pos-1,0),new(pos+1,0),new(pos+1,roomH),new(pos-1,roomH),c,camX,camY,W,H);
            else AddQuad(v,ii,new(0,pos-1),new(roomW,pos-1),new(roomW,pos+1),new(0,pos+1),c,camX,camY,W,H);
        }
        DrawShapes(cl,v,ii);
        RuntimeObjectLog.WriteOnceInterpolated("EFFECT-RUNTIME","ProjectedScanLines","RoomEffect","ProjectedScanLines",$"Amount={amount:0.###}; moving 2px Shadows scan lines; ideal count follows Room.TileWidth/TileHeight formula; ElectricPower visibility gate is represented as always-powered Preview unless BrokenZeroG state is active");
        return v.Count>0;
    }

    private bool RenderSuperStructureProjectorEffect(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float amount,float camX,float camY,int W,int H,RuntimeAtmosphereLayer at)
    {
        return RenderSuperStructureProjectorSource(cl,doc,state,amount,camX,camY,W,H,at);
    }

    private static uint HashFx(uint x){x^=x>>16;x*=0x7feb352d;x^=x>>15;x*=0x846ca68b;x^=x>>16;return x;}
}
