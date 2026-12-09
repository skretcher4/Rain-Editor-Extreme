using System;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// MoreSlugcats RoomEffectType.Advertisements force-preview adapter.
// Source: Overseer.Update/TryAddHologram + OverseerHolograms.OverseerImage,
// OverseerHologram and Futile/HologramImage.shader from Rain World 1.11.8.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class DecorAdvertisementState
    {
        public string RoomSignature="";
        public uint Rng=1;
        public int ImageIndex,RandomImage,LastImg;
        public int TimeOnEachImage,ShowTime,Counter,AdCounter;
        public bool ShowRandomFlickerImage,StillRelevant=true,Initialized;
        public float RandomImageTime,RandomFlicker=1f;
        public Vector2 PanPos,LastPanPos,PanVel,PanCenter;
        public float MyAlpha,LastMyAlpha;
        public float Fade,LastFade;
        public float HoloPartFade=1f,HoloLastPartFade=1f,HoloFadeExponent=1f;
        public float FramePartFade=1f,FrameLastPartFade=1f,FrameFadeExponent=1f;
        public Vector4 HoloColor=Vector4.Zero,HoloLastColor=Vector4.Zero;
        public Vector4 FrameColor=Vector4.Zero,FrameLastColor=Vector4.Zero;
        public Vector2 Pos,LastPos,Target;
        public double LastTime=-1,Carry;
        public int RestartDelay;
    }
    private readonly DecorAdvertisementState decorAdvertisement=new();

    private static float AdLerpAndTick(float from,float to,float lerp,float tick)
    {
        float n=Lerp(from,to,lerp);return n>=to?Math.Max(n-tick,to):Math.Min(n+tick,to);
    }
    private static float AdLerpMap(float v,float a,float b,float c,float d)=>Lerp(c,d,InverseLerp(a,b,v));
    private static float AdSCurve(float x,float k)
    {
        x=x*2f-1f;if(x<0){x=MathF.Abs(1+x);return k*x/(k-x+1)*.5f;}k=-1-k;return .5f+k*x/(k-x+1)*.5f;
    }
    private static Vector2 AdRNV(ref uint rng)
    {
        float a=Next01(ref rng)*MathF.PI*2f;return new Vector2(MathF.Sin(a),MathF.Cos(a)); // Custom.DegToVec
    }
    private static Vector2 AdMoveTowards(Vector2 from,Vector2 to,float maxDelta)
    {
        Vector2 d=to-from;float m=d.Length();return m<=maxDelta||m<=1e-6f?to:from+d/m*maxDelta;
    }
    private static Vector2 AdClampMagnitude(Vector2 v,float max)
    {
        float l=v.Length();return l>max&&l>1e-6f?v/l*max:v;
    }

    private Vector2 AdvertisementDisplayTarget(LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H)
    {
        // OverseerImage constructor stores the FIRST ProjectedImagePosition and DisplayPosScore
        // drives displayTile toward it. At convergence, pos is Room.MiddleOfTile(displayTile).
        var marker=state?.Objects?.FirstOrDefault(o=>o!=null&&o.Type.Equals("ProjectedImagePosition",StringComparison.OrdinalIgnoreCase));
        Vector2 p=marker?.Pos??new Vector2(cx+W*.5f,cy+H*.5f);
        int tx=(int)MathF.Floor(p.X/20f),ty=(int)MathF.Floor(p.Y/20f);
        return new Vector2(tx*20f+10f,ty*20f+10f);
    }

    private void ResetAdvertisement(LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,bool preserveClock=true)
    {
        var s=decorAdvertisement;double lt=s.LastTime,carry=s.Carry;string room=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"")??"";
        s.RoomSignature=room;s.Rng=StableStringHash("Advertisements:"+(doc?.FilePath??""));if(s.Rng==0)s.Rng=1;
        // Source construction order matters: HoloImage ctor consumes randomImage [0,25) BEFORE
        // OverseerImage.setAdvertisement() consumes the one advertised ImageID and duration.
        s.RandomImage=DecorInt(ref s.Rng,0,25);s.ImageIndex=DecorInt(ref s.Rng,0,25);s.LastImg=0;
        int n=DecorInt(ref s.Rng,400,1200);s.TimeOnEachImage=n;s.ShowTime=n;s.Counter=0;s.AdCounter=0;
        s.ShowRandomFlickerImage=false;s.StillRelevant=true;s.RandomImageTime=0;s.RandomFlicker=1f;
        s.PanPos=s.LastPanPos=s.PanVel=s.PanCenter=Vector2.Zero;s.MyAlpha=s.LastMyAlpha=0;
        s.Fade=s.LastFade=0;s.HoloPartFade=s.HoloLastPartFade=1;s.FramePartFade=s.FrameLastPartFade=1;s.HoloFadeExponent=s.FrameFadeExponent=1;
        s.HoloColor=s.HoloLastColor=Vector4.Zero;s.FrameColor=s.FrameLastColor=Vector4.Zero;
        s.Target=AdvertisementDisplayTarget(doc,state,cx,cy,W,H);s.Pos=s.LastPos=s.Target;s.RestartDelay=0;s.Initialized=true;
        s.LastTime=preserveClock?lt:-1;s.Carry=preserveClock?carry:0;
    }

    private void StepAdvertisement(LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H)
    {
        var s=decorAdvertisement;
        if(!s.Initialized){ResetAdvertisement(doc,state,cx,cy,W,H);return;}
        s.Target=AdvertisementDisplayTarget(doc,state,cx,cy,W,H);

        // OverseerHologram.Update order: every HologramPart.Update() (HoloImage then Frame),
        // then lastFade/fade/pos movement, then OverseerImage.Update's image/ad counters.
        float oldFade=s.Fade;

        // HoloImage.HologramPart.Update(). partFade is permanently visible here, just as the
        // freshly-created advertisement part is. fadeExponent only rerolls at exact 0/1 crossings.
        s.HoloLastPartFade=s.HoloPartFade;s.HoloPartFade=AdLerpAndTick(s.HoloPartFade,1,.01f,.05f);
        float holoProd=s.HoloPartFade*oldFade,oldHoloProd=s.HoloLastPartFade*s.LastFade;
        if((holoProd==0||holoProd==1)&&holoProd!=oldHoloProd)s.HoloFadeExponent=Lerp(.5f,1.5f,Next01(ref s.Rng));
        s.HoloLastColor=s.HoloColor;s.HoloColor=Vector4.Lerp(s.HoloColor,Vector4.One,.5f);

        // HoloImage.Update() exact advertisement branch (audio calls intentionally omitted).
        bool imageChanged=0!=s.LastImg;
        if(imageChanged){s.RandomFlicker=Lerp(s.RandomFlicker,1,Next01(ref s.Rng)*.2f);s.LastImg=0;}
        s.LastPanPos=s.PanPos;s.PanPos+=s.PanVel;s.PanPos=Vector2.Lerp(AdClampMagnitude(s.PanPos,1),s.PanCenter,.05f);
        s.PanPos=s.PanCenter; // MSC advertisement
        s.PanVel*=.8f;s.PanVel+=AdRNV(ref s.Rng)*(.1f*MathF.Pow(Next01(ref s.Rng),4));s.PanVel+=(s.PanCenter-s.PanPos)*.01f;
        s.LastMyAlpha=s.MyAlpha;float num=InverseLerp(.5f,1f,s.HoloPartFade*oldFade);
        s.MyAlpha=Math.Min(num,AdLerpAndTick(s.MyAlpha,num,.01f,.008333334f)); // ImmediatelyToContent == 0
        float to=InverseLerp(1f,.5f,s.MyAlpha);
        float mapped=AdLerpMap(s.ShowTime,20,300,10,to<s.RandomFlicker?Lerp(20,200,s.RandomFlicker):80);
        s.RandomFlicker=AdLerpAndTick(s.RandomFlicker,to,0,1f/Math.Max(.0001f,mapped));
        s.RandomFlicker*=.2f;
        bool priorRandom=s.ShowRandomFlickerImage;
        s.RandomImageTime+=1f/Lerp(15,1,MathF.Sqrt(Math.Max(0,s.RandomFlicker)));
        if(s.RandomImageTime>=1)
        {
            s.ShowRandomFlickerImage=Next01(ref s.Rng)<s.RandomFlicker;int prevRandom=s.RandomImage;s.RandomImage=DecorInt(ref s.Rng,0,25);s.RandomImageTime=0;
            s.PanCenter*=0; // advertisement never random-pans
            if(priorRandom!=s.ShowRandomFlickerImage||(s.ShowRandomFlickerImage&&prevRandom!=s.RandomImage))s.PanPos=s.LastPanPos=s.PanCenter;
        }

        // Frame.HologramPart.Update().
        s.FrameLastPartFade=s.FramePartFade;s.FramePartFade=AdLerpAndTick(s.FramePartFade,1,.01f,.05f);
        float frameProd=s.FramePartFade*oldFade,oldFrameProd=s.FrameLastPartFade*s.LastFade;
        if((frameProd==0||frameProd==1)&&frameProd!=oldFrameProd)s.FrameFadeExponent=Lerp(.5f,1.5f,Next01(ref s.Rng));
        s.FrameLastColor=s.FrameColor;s.FrameColor=Vector4.Lerp(s.FrameColor,Vector4.One,.5f);

        // OverseerHologram fade and position. Force Runtime supplies a synthetic always-Watching
        // owner; all source fade/movement equations remain intact around that single adaptation.
        s.LastFade=s.Fade;s.Fade=AdLerpAndTick(s.Fade,s.StillRelevant?1f:0f,.01f,s.StillRelevant?.05f:.1f);
        s.LastPos=s.Pos;
        if(s.Fade==0&&s.LastFade==0)s.Pos=s.Target;
        else if(Vector2.DistanceSquared(s.Pos,s.Target)<200f*200f){s.Pos=AdMoveTowards(s.Pos,s.Target,30);s.Pos=Vector2.Lerp(s.Pos,s.Target,.05f);}
        s.Fade=Math.Min(s.Fade,.2f+.8f*InverseLerp(20,2,Vector2.Distance(s.LastPos,s.Pos)));

        // OverseerImage.Update() after base.Update(). A one-image advertisement never visibly cycles.
        if(s.RandomFlicker>.5f){} // currImage remains zero
        if(s.RandomFlicker<.2f){s.Counter++;if(s.Counter>s.TimeOnEachImage)s.Counter=0;}
        s.AdCounter++;if(s.AdCounter>s.ShowTime)s.StillRelevant=false;

        // Vanilla destroys once the finished hologram reaches two consecutive zero-fade ticks.
        // Force Runtime immediately models the next non-guide Overseer emergence so the effect
        // remains inspectable in a static editor room; individual advertisements still retain
        // their exact 400..1199 tick lifetime and fade-out.
        if(!s.StillRelevant&&s.Fade==0&&s.LastFade==0)
        {
            if(++s.RestartDelay>=1)ResetAdvertisement(doc,state,cx,cy,W,H);
        }
    }

    private static Vector3 AdvertisementDepthProject(Vector3 p,float cx,float cy,int W,int H)
    {
        p.X-=cx;p.Y-=cy;p.X-=W*.5f;p.X*=1-p.Z*.0015f;p.X+=W*.5f;p.Y-=H*.6666667f;p.Y*=1-p.Z*.0015f;p.Y+=H*.6666667f;return p;
    }

    private bool DrawAdvertisementFrameLine(CommandList cl,Vector3 a,Vector3 b,Vector2 partPos,Vector2 head,float popOut,float useFade,Vector4 color,float cx,float cy,int W,int H,float rain)
    {
        var s=decorAdvertisement;
        if(Next01(ref s.Rng)>=useFade*useFade)return false;
        Vector3 h=new(head,0),aa=Vector3.Lerp(h,a+new Vector3(partPos,0),popOut),bb=Vector3.Lerp(h,b+new Vector3(partPos,0),popOut);
        if(Next01(ref s.Rng)>useFade)
        {
            if(Next01(ref s.Rng)>MathF.Pow(Math.Max(0,useFade),.05f))aa=h;else if(Next01(ref s.Rng)>useFade)aa=Vector3.Lerp(aa,h,Next01(ref s.Rng));
            if(Next01(ref s.Rng)>MathF.Pow(Math.Max(0,useFade),.05f))bb=h;else if(Next01(ref s.Rng)>useFade)bb=Vector3.Lerp(bb,h,Next01(ref s.Rng));
        }
        Vector3 sa=AdvertisementDepthProject(aa,cx,cy,W,H),sb=AdvertisementDepthProject(bb,cx,cy,W,H);
        Vector2 wa=new(sa.X+cx,sa.Y+cy),wb=new(sb.X+cx,sb.Y+cy);float len=Vector2.Distance(wa,wb);if(len<=.001f)return false;
        Vector4 c=color;c.W=MathF.Sqrt(Math.Max(0,useFade));return DrawTutorialPass3Sprite(cl,"pixel",wa,1,len,RwVecToDeg(wb-wa),c,.5f,0,cx,cy,W,H,rain,22);
    }

    private bool RenderAdvertisementFrame(CommandList cl,Vector2 partPos,Vector2 head,float popOut,float useFade,Vector4 color,float cx,float cy,int W,int H,float rain)
    {
        bool drew=false;const float radius=50,depth=5;
        for(int k=0;k<8;k++)
        {
            float a0=((k+.5f)/8f)*MathF.PI*2f,a1=((k+1.5f)/8f)*MathF.PI*2f;
            // Custom.DegToVec(angle): (sin,cos), same convention as OverseerImage.Frame.
            Vector2 A=new(MathF.Sin(a0)*radius,MathF.Cos(a0)*radius),B=new(MathF.Sin(a1)*radius,MathF.Cos(a1)*radius);
            drew|=DrawAdvertisementFrameLine(cl,new Vector3(A,-depth),new Vector3(B,-depth),partPos,head,popOut,useFade,color,cx,cy,W,H,rain);
            drew|=DrawAdvertisementFrameLine(cl,new Vector3(A, depth),new Vector3(B, depth),partPos,head,popOut,useFade,color,cx,cy,W,H,rain);
            drew|=DrawAdvertisementFrameLine(cl,new Vector3(A,-depth),new Vector3(A, depth),partPos,head,popOut,useFade,color,cx,cy,W,H,rain);
        }
        return drew;
    }

    private bool RenderAdvertisementsEffect(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        float effectAmount=DecorEffectAmount(state,"Advertisements");
        if(effectAmount<=0)
        {
            decorAdvertisement.Initialized=false;decorAdvertisement.LastTime=-1;decorAdvertisement.Carry=0;return false;
        }
        string room=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"")??"";
        if(!decorAdvertisement.Initialized||!decorAdvertisement.RoomSignature.Equals(room,StringComparison.OrdinalIgnoreCase))ResetAdvertisement(doc,state,cx,cy,W,H,false);
        double now=at?.RuntimeTime??0;if(decorAdvertisement.LastTime<0)decorAdvertisement.LastTime=now;
        decorAdvertisement.Carry+=Math.Clamp(now-decorAdvertisement.LastTime,0,.25)*40;decorAdvertisement.LastTime=now;
        int steps=Math.Min(10,(int)decorAdvertisement.Carry);decorAdvertisement.Carry-=steps;for(int i=0;i<steps;i++)StepAdvertisement(doc,state,cx,cy,W,H);
        float ts=Math.Clamp((float)decorAdvertisement.Carry,0,1),rain=(float)(at?.ShaderRainTime??0);
        var s=decorAdvertisement;float fade=Lerp(s.LastFade,s.Fade,ts);if(fade<=0)return false;
        float popOut=MathF.Pow(Math.Max(0,fade),.2f);Vector2 partPos=Vector2.Lerp(s.LastPos,s.Pos,ts);
        // Synthetic owner has no graphicsModule, so OverseerHologram.color's exact fallback is white.
        // Place its head at the projection center; the source popOut math still expands the frame
        // from the owner point while avoiding an invented region-specific Overseer body location.
        Vector2 head=partPos;
        float holoPart=Lerp(s.HoloLastPartFade,s.HoloPartFade,ts),holoUse=MathF.Pow(Math.Max(0,holoPart*fade),s.HoloFadeExponent);
        Vector4 holoColor=Vector4.Lerp(s.HoloLastColor,s.HoloColor,ts);
        bool drew=false;
        if(holoUse>0)
        {
            int index=s.ShowRandomFlickerImage?s.RandomImage:s.ImageIndex;string projection="ADS_PROJ";
            bool moonRoom=room.Equals("SL_AI",StringComparison.OrdinalIgnoreCase)||room.Equals("RM_AI",StringComparison.OrdinalIgnoreCase);
            if(moonRoom)
            {
                // Source chooses Saint sheet only inside a real StorySession at/after Saint.
                // Standalone preview has no StoryGameSession, so the literal false branch is MOONAI_PROJ.
                projection="MOONAI_PROJ";
                if(room.Equals("SL_AI",StringComparison.OrdinalIgnoreCase)&&index==16)index=1;
                if(room.Equals("RM_AI",StringComparison.OrdinalIgnoreCase)&&(index<5||index>9)&&index!=16)
                {
                    index=Next01(ref s.Rng)>=.25f?DecorInt(ref s.Rng,5,10):16;s.RandomImage=index;s.ImageIndex=index;
                }
            }
            Vector2 pan=Vector2.Lerp(s.LastPanPos,s.PanPos,ts);
            float myAlpha=Lerp(s.LastMyAlpha,s.MyAlpha,ts),num=AdSCurve(MathF.Pow(holoUse,2)*myAlpha,.4f);
            if(atlasCache.TryGetLoaded(projection,out var atlas)&&atlas?.View!=null)
            {
                // HologramImage declares its own GrabPass at Bloom-layer draw time; the shared
                // Futile helper snapshots the live framebuffer immediately before this draw.
                Vector4 payload=new(.5f+.5f*pan.X,.5f+.5f*pan.Y,index/25f,num);
                float scale=.1f*Lerp(.5f,1f,holoUse);
                drew|=DrawTutorialPass3Sprite(cl,projection,partPos,scale,scale,0,payload,.5f,.5f,cx,cy,W,H,rain,64,true);
            }
            else RuntimeObjectLog.WriteOnceInterpolated("ADS-PROJECTION-MISSING",projection,"OverseerImage.HoloImage.LoadFile","Projections",$"Expected AssetManager.ResolveFilePath(Projections/{projection}.png); frame/light still render, projection pixels unavailable in prepared Rain World root");

            float t=Lerp(Math.Min(num,holoPart),num,.5f);float spriteScale=15f*Lerp(.5f,1f,t);
            // Futile_White is 16x16 in Futile's built-in atlas: scale 15 => 240px diameter.
            RenderExplicitLight(cl,partPos,8f*spriteScale,holoColor,t*.5f,cx,cy,W,H,true);drew=true;
        }
        float framePart=Lerp(s.FrameLastPartFade,s.FramePartFade,ts),frameUse=MathF.Pow(Math.Max(0,framePart*fade),s.FrameFadeExponent);
        if(frameUse>0)drew|=RenderAdvertisementFrame(cl,partPos,head,popOut,frameUse,Vector4.Lerp(s.FrameLastColor,s.FrameColor,ts),cx,cy,W,H,rain);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","Advertisements","RoomEffect","Overseer.Update + OverseerImage/HoloImage/Frame + HologramImage.shader",$"0.3.313 source parity: Effect amount is >0 spawn gate only (not opacity). Force Runtime creates the non-guide Overseer advertisement owner absent from editor sessions; construction consumes HoloImage randomImage 0..24 first, then setAdvertisement image 0..24 + 400..1199 tick showTime; exact 40Hz HoloImage pan/flicker/myAlpha, HologramImage 5x5 projection sheet including RGBA effect-color lerp, FlatLight and 8*Add3DLine frame (24 Hologram lines). ProjectedImagePosition={(state?.Objects?.Any(o=>o!=null&&o.Type.Equals("ProjectedImagePosition",StringComparison.OrdinalIgnoreCase))==true?"first marker":"camera-center force fallback")}; source audio loop/flicker sounds are not emitted by the visual-only preview backend.");
        return drew;
    }
}
