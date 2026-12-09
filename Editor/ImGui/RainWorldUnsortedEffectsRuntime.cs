using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Veldrid;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.321 - Unsorted corrections: Sentient Rot visual parity hooks, source-exact SurfaceSandstorm mask semantics, VoidSea preview runtime removed.
// No generic fullscreen "effect" is invented here: config-only effects remain dependency-driven.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class LocustShadowCluster
    {
        public Vector2 Last,Pos; public float Seed,Scale;
    }
    private readonly List<LocustShadowCluster> unsortedLocustClusters=new();
    private float unsortedLocustSpawnCounter,unsortedLocustCarry;
    private double unsortedLocustLast=-1;
    private int unsortedLocustTimer;
    private uint unsortedLocustRng=0xC0FFEEu;

    private Texture unsortedSandMaskTex;
    private TextureView unsortedSandMaskView;
    private int unsortedSandMaskW,unsortedSandMaskH,unsortedSandMaskSig;
    private double unsortedSandLast=-1;
    private float unsortedSandCarry;
    private Vector2 unsortedSandScroll,unsortedSandLastScroll,unsortedSandVel,unsortedSandTargetVel;
    private int unsortedSandSwitch;
    private uint unsortedSandRng=0x5A17D00Du;

    private static float UAmount(string type)
    {
        var e=IntegratedDevToolsRuntime.GetEffect(type);return e==null?0f:Math.Clamp(e.Amount,0f,1f);
    }
    private static bool UExists(string type)=>IntegratedDevToolsRuntime.GetEffect(type)!=null;

    private static bool UnsortedHasAnySolid(LevelDocument doc,int x,int y)
    {
        // Room.HasAnySolid() is NOT "any terrain that looks blocking". Vanilla is exactly:
        // Room.Tile.Solid (TerrainType.Solid only) || TerrainManager.ObstructsTile().
        // In particular, ordinary slopes/floors/shortcut markers do not become hard wind blockers.
        return RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y)==1 || RainWorldTerrainRuntime.ObstructsTile(doc,x,y);
    }

    private void UnsortedAtlasNames(IntegratedDevToolsState state,HashSet<string> wanted)
    {
        if(state?.Effects==null)return;
        if(state.Effects.Any(e=>e!=null&&e.Type.Equals("LocustSwarmConfig",StringComparison.OrdinalIgnoreCase))){wanted.Add("locust_cluster");wanted.Add("pixel");}
        if(state.Effects.Any(e=>e!=null&&e.Type.Equals("FakeGate",StringComparison.OrdinalIgnoreCase)&&e.Amount>0f))
        {
            string[] names={"RegionGate_CenterTrackA","RegionGate_CenterTrackB","RegionGate_BigScrew","RegionGate_Pansar1","RegionGate_Pansar2","RegionGate_TrackA","RegionGate_TrackB","RegionGate_Block1","RegionGate_Block2","RegionGate_Block3","RegionGate_Block4","RegionGate_Hand","RegionGate_Pixel","RegionGate_Cog","RegionGate_ClampA1","RegionGate_ClampA2","RegionGate_ClampB1","RegionGate_ClampB2","RegionGate_PansarSegment","RegionGate_PansarLock","RegionGate_Bolt"};
            foreach(string n in names)wanted.Add(n);
        }
    }

    private void PrepareUnsortedResources(IntegratedDevToolsState state,LevelDocument doc)
    {
        if(state==null||doc==null||!UExists("SurfaceSandstorm"))return;
        int w=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),h=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));var hc=new HashCode();hc.Add(w);hc.Add(h);
        // Room geometry is the source of Sandstorm.GenerateSurfaceMask. A compact terrain signature
        // ensures an editor geometry change regenerates the exact propagation/blur mask.
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)hc.Add(UnsortedHasAnySolid(doc,x,y));int sig=hc.ToHashCode();
        if(unsortedSandMaskTex!=null&&unsortedSandMaskW==w&&unsortedSandMaskH==h&&sig==unsortedSandMaskSig)return;
        try{unsortedSandMaskView?.Dispose();}catch{}try{unsortedSandMaskTex?.Dispose();}catch{}
        float[] a=new float[w*h],b=new float[w*h];int dir=1,x0=0,xEnd=w;
        for(int y=0;y<h;y++)a[x0+y*w]=UnsortedHasAnySolid(doc,x0,y)?0f:1f;
        float[] k={.15f,1f,.15f};
        for(int x=x0+dir;x!=xEnd;x+=dir)for(int y=0;y<h;y++)
        {
            float v=0;if(!UnsortedHasAnySolid(doc,x,y))for(int i=0;i<3;i++){int yy=Math.Clamp(y+i-1,0,h-1);v+=k[i]*a[(x-dir)+yy*w];}
            a[x+y*w]=Math.Min(v,1f);
        }
        for(int pass=0;pass<2;pass++)
        {
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){float v=0;for(int oy=-1;oy<=1;oy++)for(int ox=-1;ox<=1;ox++)v+=a[Math.Clamp(x+ox,0,w-1)+Math.Clamp(y+oy,0,h-1)*w];b[x+y*w]=v/9f;}
            (a,b)=(b,a);
        }
        byte[] px=new byte[w*h*4];for(int i=0;i<a.Length;i++){byte v=(byte)Math.Clamp((int)(a[i]*255f),0,255);px[i*4]=px[i*4+1]=px[i*4+2]=255;px[i*4+3]=v;}
        unsortedSandMaskTex=f.CreateTexture(TextureDescription.Texture2D((uint)w,(uint)h,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
        gd.UpdateTexture(unsortedSandMaskTex,px,0,0,0,(uint)w,(uint)h,1,0,0);unsortedSandMaskView=f.CreateTextureView(unsortedSandMaskTex);
        unsortedSandMaskW=w;unsortedSandMaskH=h;unsortedSandMaskSig=sig;
        RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","SurfaceSandstorm","RoomEffect","Sandstorm.GenerateSurfaceMask","0.3.321 source mask: windward [0.15,1,0.15] propagation + exactly two 3x3 blur passes over Room.HasAnySolid; tile mask uploaded for Futile/Sandstorm.");
    }

    private void DisposeUnsortedEffectsRuntime()
    {
        try{unsortedSandMaskView?.Dispose();}catch{}try{unsortedSandMaskTex?.Dispose();}catch{}
        unsortedSandMaskView=null;unsortedSandMaskTex=null;unsortedLocustClusters.Clear();
    }

    // RoomCamera Shadows container stage. This runs after the optional Background/BreakPalette seed
    // and before Foreground/LevelColor, matching LocustShadows.AddToContainer("Shadows").
    public bool RenderUnsortedPreLevelEffects(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] pal)
    {
        if(state==null||atmosphere?.ShowEffects!=true)return false;bool any=false;
        if(UExists("VoidSea"))
            RuntimeObjectLog.WriteOnce("EFFECT-DEPENDENCY","VoidSea","RoomEffect","VoidSeaScene / VoidWorm / VoidSea.VoidCeiling","0.3.321 preview runtime intentionally removed: the real system is a large gameplay/session scene with VoidSeaMode, worms, camera/session state and special containers. Effect remains editable/serializable, but the preview no longer synthesizes a fake Void Sea scene.");
        if(UExists("LocustSwarmConfig"))any|=RenderLocustShadows(cl,doc,camX,camY,W,H,atmosphere);
        return any;
    }

    private bool RenderLocustShadows(CommandList cl,LevelDocument doc,float camX,float camY,int W,int H,RuntimeAtmosphereLayer at)
    {
        var fx=IntegratedDevToolsRuntime.GetEffect("LocustSwarmConfig");if(fx==null)return false;float[] e=fx.ExtraAmounts??Array.Empty<float>();float amount=e.Length>2?Math.Clamp(e[2],0f,1f):0f; // slider 3 = Fg Shadows
        double now=at?.RuntimeTime??0;if(unsortedLocustLast<0)unsortedLocustLast=now;unsortedLocustCarry+=(float)Math.Clamp((now-unsortedLocustLast)*40.0,0,10);unsortedLocustLast=now;
        Vector2 dir=RotateDeg(Vector2.UnitX,-20f);const float speed=7f;float cpt=amount*amount;
        while(unsortedLocustCarry>=1f)
        {
            // LocustShadows.Update is hard-coded to FloatRect(0,0,1400,800).Grow(128),
            // independent of rCam.sSize. Preserve that authored gameplay-space contract here.
            unsortedLocustCarry-=1f;unsortedLocustTimer++;if(cpt>0){float interval=1f/cpt;unsortedLocustSpawnCounter+=1f;while(unsortedLocustSpawnCounter>interval){unsortedLocustSpawnCounter-=interval;float extra=unsortedLocustSpawnCounter*speed;float t=Next01(ref unsortedLocustRng);Vector2 p=LocustEdgePoint(dir,t,1400,800)+dir*extra;unsortedLocustClusters.Add(new LocustShadowCluster{Last=p,Pos=p,Seed=Next01(ref unsortedLocustRng),Scale=Lerp(.8f,1.2f,Next01(ref unsortedLocustRng))});}}
            foreach(var c in unsortedLocustClusters){c.Last=c.Pos;c.Pos+=dir*speed;}
            // liveBounds = the 128-grown source rect grown by another 50.
            unsortedLocustClusters.RemoveAll(c=>c.Pos.X<-178||c.Pos.X>1578||c.Pos.Y<-178||c.Pos.Y>978);
        }
        bool drew=false;
        // InitiateSprites creates a 2x800 black pixel strip and AddToContainer adds only sprites[0]
        // to Shadows. DrawSprites anchors it to the left/right screen edge from room.lightAngle.x.
        // (sprites[1] receives a Y in source but is never added to the container.)
        float la=((doc?.LightAngle??180f)+90f)*MathF.PI/180f;float lightX=MathF.Cos(la);
        float stripX=camX+(lightX>0f?0f:W-1f);
        drew|=DrawFutileSprite(cl,"pixel",new Vector2(stripX,camY),2f,800f,0f,new Vector4(0,0,0,1),0f,0f,camX,camY,W,H);
        if(amount<=0||unsortedLocustClusters.Count==0)
        {
            RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","LocustSwarmConfig","RoomEffect","Room.Loaded -> LocustShadows","0.3.319 source 1400x800 spawn/live bounds plus the 2x800 lightAngle.x edge strip in Shadows; Fg Shadows slider uses amount^2 cadence. Density/Grounded still require an actual LocustCloud; Volume/Proximity are audio-only.");
            return drew;
        }
        if(!atlasCache.TryGetLoaded("locust_cluster",out var a)||a?.View==null)return drew;float ts=Math.Clamp(unsortedLocustCarry,0,1);
        foreach(var c in unsortedLocustClusters)
        {
            float f=MathF.PI/180f*Lerp(-45,45,PingPong(c.Seed+(unsortedLocustTimer+ts)*Lerp(.7f,1.2f,c.Seed),1));Vector4 enc=new(MathF.Cos(f),MathF.Sin(f),0,1);Vector2 p=Vector2.Lerp(c.Last,c.Pos,ts)+new Vector2(camX,camY);
            drew|=DrawPass3FutileElement(cl,a,p,c.Scale,c.Scale,0,enc,69,(float)(at?.ShaderRainTime??0),Vector4.Zero,camX,camY,W,H);
        }
        RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","LocustSwarmConfig","RoomEffect","Room.Loaded -> LocustShadows","0.3.319 source 1400x800 spawn/live bounds, -20deg direction, speed 7, locust_cluster + LocustClusterShadow shader, plus the 2x800 lightAngle.x edge strip. Density/Grounded still require an actual LocustCloud; Volume/Proximity are audio-only.");return drew;
    }
    private static Vector2 LocustEdgePoint(Vector2 dir,float t,int W,int H)
    {
        float l=-128,r=W+128,b=-128,top=H+128;Vector2 p=(dir.Y>0)!=(dir.X>0)?Vector2.Lerp(new(l,b),new(r,top),t):Vector2.Lerp(new(l,top),new(r,b),t);
        // Intersect backwards ray with rect. Source uses Custom.RectCollision; this equivalent chooses the first boundary hit.
        Vector2 back=p-(r-l+top-b)*dir;Vector2 d=p-back;float best=1f;
        if(MathF.Abs(d.X)>1e-5f){float q=(l-back.X)/d.X;if(q>=0&&q<=best){float y=back.Y+d.Y*q;if(y>=b&&y<=top)best=q;}q=(r-back.X)/d.X;if(q>=0&&q<=best){float y=back.Y+d.Y*q;if(y>=b&&y<=top)best=q;}}
        if(MathF.Abs(d.Y)>1e-5f){float q=(b-back.Y)/d.Y;if(q>=0&&q<=best){float x=back.X+d.X*q;if(x>=l&&x<=r)best=q;}q=(top-back.Y)/d.Y;if(q>=0&&q<=best){float x=back.X+d.X*q;if(x>=l&&x<=r)best=q;}}
        return back+d*best;
    }
    private static float PingPong(float t,float len){t=t%(len*2);if(t<0)t+=len*2;return len-MathF.Abs(t-len);}

    // Pass3 equivalent of FSprite.UpdateLocalVertices(): preserve TexturePacker source size,
    // trim offsets, anchors, signed scale and rotation while sampling the cropped element view.
    private bool DrawPass3FutileElement(CommandList cl,RainWorldFutileAtlasCache.Element e,Vector2 world,float scaleX,float scaleY,float rotationDeg,Vector4 color,int kind,float rain,Vector4 p1,float camX,float camY,int W,int H,float anchorX=.5f,float anchorY=.5f,TextureView grabOverride=null,Vector4 p2=default,TextureView cloudOverride=null,TextureView extra0Override=null,TextureView extra1Override=null)
    {
        if(e?.View==null)return false;
        float tx=-anchorX*e.SourceW,ty=-anchorY*e.SourceH;
        float lx=tx+e.RectX,ly=ty+(e.SourceH-e.RectY-e.RectH);
        Vector2[] local={new(lx,ly+e.RectH),new(lx+e.RectW,ly+e.RectH),new(lx+e.RectW,ly),new(lx,ly)};
        Vector2[] uv={new(0,1),new(1,1),new(1,0),new(0,0)};
        float a=-rotationDeg*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a);
        var v=new List<Pass3Vertex>(4);
        for(int i=0;i<4;i++)
        {
            Vector2 q=new(local[i].X*scaleX,local[i].Y*scaleY);
            q=new Vector2(q.X*cs-q.Y*sn,q.X*sn+q.Y*cs)+world;
            v.Add(P3V(q,uv[i],color,q/20f,camX,camY,W,H));
        }
        return DrawPass3Mesh(cl,v,new List<ushort>{0,1,2,0,2,3},kind,e.View,rain,p1,false,W,H,grabOverride:grabOverride,p2:p2,cloudOverride:cloudOverride,extra0Override:extra0Override,extra1Override:extra1Override);
    }

    public bool RenderUnsortedForeground(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float camX,float camY,int W,int H,RuntimeAtmosphereLayer at,byte[] pal,string rainWorldRoot)
    {
        if(state==null||at?.ShowEffects!=true)return false;bool any=false;if(UAmount("FakeGate")>0)any|=RenderFakeGate(cl,doc,camX,camY,W,H,pal,rainWorldRoot,at);return any;
    }

    private bool RenderFakeGate(CommandList cl,LevelDocument doc,float camX,float camY,int W,int H,byte[] pal,string root,RuntimeAtmosphereLayer at)
    {
        // FakeGate is not an invented gate overlay. RegionGate's constructor forces the genuine graphics
        // into a static Broken/open state: closedFac=0, tracks/poles out, clamps stacked, pansar hidden,
        // battery/water depleted. Render that stable DoorGraphic state using ColoredSprite2.
        float fog=ComputeFogAmountFromPaletteBytes(pal);float rain=(float)(at?.ShaderRainTime??0);bool drew=false;
        float gateScreenW=Math.Max(1f,W-34f),gateScreenH=Math.Min(768f,Math.Max(1f,H-32f));float gateOriginX=(W-gateScreenW)*.5f,gateOriginY=18f;
        Vector4 gateSpriteRect=new((-gateOriginX-.48f)/gateScreenW,(-gateOriginY+.52f)/gateScreenH,(-gateOriginX-.48f+1400f)/gateScreenW,(-gateOriginY+.52f+800f)/gateScreenH);
        Vector4 metal=Lerp(PalettePixel(pal,0,7),PalettePixel(pal,1,7),.12f);
        Vector4 blockCol=Lerp(new Vector4(.05f,.05f,0,1),Lerp(PalettePixel(pal,6,4),PalettePixel(pal,1,7),.5f),.25f);blockCol.W=.9f;
        bool GateSprite(string name,Vector2 pos,float sx,float sy,float rot,float depth,float ax=.5f,float ay=.5f,Vector4? rgbOverride=null)
        {
            if(!atlasCache.TryGetLoaded(name,out var a)||a?.View==null)return false;Vector4 c=rgbOverride??new Vector4(1,1,1,depth);c.W=depth;
            return DrawPass3FutileElement(cl,a,pos,sx,sy,rot,c,72,rain,gateSpriteRect,camX,camY,W,H,anchorX:ax,anchorY:ay,grabOverride:activeCameraBindings?.GrabView,p2:new Vector4(fog,0,0,0));
        }
        // DoorGraphic source uses game.SeededRandom(abstractRoom.index) for door #1 flip and
        // SeededRandom(abstractRoom.index + door.number + side) for the two big-screw rotations.
        // A standalone room TXT has no authoritative AbstractRoom.index, so do not fabricate it from
        // document dimensions/path. Render only the deterministic source state here; the two seeded
        // details are explicitly dependency-bound below.
        for(int door=0;door<3;door++)
        {
            Vector2 z=new((15+9*door)*20f,340f);bool flip=door==2;
            // Eight cogs: stable open GearsTurned=0.
            for(int vert=0;vert<2;vert++)for(int side=0;side<2;side++)for(int cog=0;cog<2;cog++)
            {
                Vector2 cp=z;cp.Y-=90+(vert==0?-1:1)*(cog==0?150:175)*(vert==0?1:1.2f);cp.X+=(side==0?-1:1)*(cog==0?40:50)*(vert==0?1:.8f);
                drew|=GateSprite("RegionGate_Cog",cp,1,1,0,cog==0?.6f:.5f);
            }
            // Behind-panels only. PansarSprite itself is invisible when PC==0.
            for(int side=0;side<2;side++)drew|=GateSprite("RegionGate_Pansar"+(side+1),z+new Vector2(0,-90),1,1,0,.7f,side==0?1:0,.5f);
            // Four open poles use default pixel shader and ApplyPalette's metal colour.
            for(int pole=0;pole<4;pole++)
            {
                float x=((pole<=0||pole>=3?11f:14f)+(pole<2?1f:0f))*(pole-1.5f);float sign=((pole%2==0)==flip)?-1:1;Vector2 pp=z+new Vector2(x,-90+sign*200);
                var v=new List<ColorVertex>();var ind=new List<ushort>();AddRibbon(v,ind,pp-new Vector2(0,100),pp+new Vector2(0,100),1.5f,1.5f,metal,camX,camY,W,H);DrawShapes(cl,v,ind);drew=true;
            }
            // Center and side tracks are fully extended at closedFac==0.
            drew|=GateSprite("RegionGate_CenterTrackA",z+new Vector2(0,65),1,1,0,1-2.5f/30f,.5f,1);
            drew|=GateSprite("RegionGate_CenterTrackB",z+new Vector2(0,-310),1,1,0,1-2.5f/30f,.5f,0);
            for(int vert=0;vert<2;vert++)for(int side=0;side<2;side++)
            {
                string tn="RegionGate_Track"+(vert==0?"A":"B");Vector2 tp=z+new Vector2(side==0?-9:9,vert==0?130:-245);
                drew|=GateSprite(tn,tp,side==0?1:-1,1,0,1-2.5f/30f,1,vert==0?1:0);
                // Blocks at BlocksClosed=0; source chooses 3/4 on lower, 1/2 on upper.
                float num=0;Vector2 vec=new(MathF.Sin(30*MathF.PI/180f),MathF.Cos(30*MathF.PI/180f));vec.Y+=1;vec.X*=20*(2*side-1)*Lerp(num,1,.5f);vec.Y*=30*(2*vert-1);vec.Y+=60*InverseLerp(.2f,0,num)*(2*vert-1);Vector2 bp=z+vec;if(vert==0)bp.Y-=90;
                int bn=3-(vert+vert+(1-side))+1;drew|=GateSprite("RegionGate_Block"+bn,bp,1,1,0,.9f,side==0?1:0,1,blockCol);
                float handY=vert==0?-10:-80;Vector2 hp=bp+new Vector2(22*(2*side-1),handY);drew|=GateSprite("RegionGate_Hand",hp,side==0?1:-1,1,0,.933333337f);
                Vector2 target=z+new Vector2((2*side-1)*30,vert==1?60:-240);Vector2 delta=target-hp;float len=delta.Length(),rot=MathF.Atan2(delta.Y,delta.X)*180f/MathF.PI-90f;
                drew|=GateSprite("RegionGate_Pixel",hp,3,Math.Max(1,len),rot,.933333337f,.5f,0);
            }
            // Eighteen clamps, all stacked in the open/Broken state.
            for(int side=0;side<2;side++)for(int clamp=0;clamp<9;clamp++)
            {
                int after=8-clamp;Vector2 cp=new(z.X+(2*side-1)*(7+7*Math.Min(after,2)),z.Y-5+6*after);string cn="RegionGate_Clamp"+(clamp%2==0?"A":"B")+(side+1);
                drew|=GateSprite(cn,cp,1,1,(2*side-1)*45,1,side==0?1:0,0);
            }
            // Pansar lock segments: Update at LocksClosed=0 gives -0.3 position and odd locks +/-90 deg.
            for(int seg=0;seg<9;seg++)
            {
                string sn=seg%2==0?"RegionGate_PansarSegment":"RegionGate_PansarLock";float rot=0;if(seg%2==1)rot=90*(((seg/2%2==0)==flip)?-1:1);
                drew|=GateSprite(sn,z+new Vector2(0,54),1,1,rot,.8f);
            }
            // Open gates have no bolts. Big-screw resting angle is source-seeded from AbstractRoom.index;
            // keep neutral rotation rather than substituting an unrelated editor hash.
            for(int vert=0;vert<2;vert++)
                drew|=GateSprite("RegionGate_BigScrew",z+new Vector2(0,vert==0?-220:40),1,1,0,1);
        }
        RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","FakeGate","RoomEffect","Room.IsGateRoom + RegionGate ctor + RegionGateGraphics.DoorGraphic","0.3.319 source open/Broken pose: all 3 doors closedFac=0, extended rails/poles, stacked clamps, hidden front pansar, blocks/hands/arms/cogs/pansar-lock segments/big screws; ColoredSprite2 depth/palette shader port; battery/water visuals remain depleted and gate loops muted. Door #1 flip and big-screw resting rotations are not fabricated because source seeds them from AbstractRoom.index, unavailable in standalone room TXT.");return drew;
    }

    private Vector4 UnsortedSandstormColor(IntegratedDevToolsState state,int cam,byte[] pal)
    {
        // Sandstorm.ApplyPalette: terrainPalette?.SandstormColor ?? palette.skyColor.
        // TerrainPalette.SandstormColor is texturePixels[4] after authored terrain fade and rot fade.
        Vector4 sky=PalettePixel(pal,0,7);
        try
        {
            var rs=state?.Room;if(rs==null)return sky;
            var a=LoadTerrainPaletteImage(preparedAssetsRoot,rs.TerrainPalette);
            if(a==null||a.Pixels==null||a.Pixels.Length<=4)return sky;
            Vector4 c=a.Pixels[4];
            float fade=rs.TerrainFadeAmounts!=null&&cam>=0&&cam<rs.TerrainFadeAmounts.Length?Math.Clamp(rs.TerrainFadeAmounts[cam],0f,1f):0f;
            if(fade>0f)
            {
                var b=LoadTerrainPaletteImage(preparedAssetsRoot,rs.TerrainFadePalette);
                if(b!=null&&b.Pixels!=null&&b.Pixels.Length>4)c=Vector4.Lerp(c,b.Pixels[4],fade);
            }
            // RoomCamera.ApplyPalette passes rotMode directly into TerrainPalette.UpdateFade.
            float rot=UAmount("Sentient Rot Infection");
            if(rot>0f)
            {
                var r=LoadTerrainPaletteImage(preparedAssetsRoot,"rot");
                if(r!=null&&r.Pixels!=null&&r.Pixels.Length>4)c=Vector4.Lerp(c,r.Pixels[4],rot);
            }
            if(MathF.Abs(c.X)<1e-6f&&MathF.Abs(c.Y)<1e-6f&&MathF.Abs(c.Z)<1e-6f)return sky;
            c.W=1f;return c;
        }catch{return sky;}
    }

    public bool RenderSurfaceSandstorm(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,int cam,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        float authored=UAmount("SurfaceSandstorm");
        float global=at==null?0f:Math.Clamp(at.EffectiveRoomRainIntensity,0f,1f);
        float surface=Math.Max(authored,global);
        if(surface<=0f)
        {
            // Watcher.Sandstorm.Update inactive branch: windScroll=0 and windVel=minWindSpeed*right.
            // A removed/re-added effect is a new Sandstorm object, so clear the standalone timer too.
            unsortedSandScroll=unsortedSandLastScroll=Vector2.Zero;unsortedSandVel=new Vector2(50f,0f);unsortedSandTargetVel=Vector2.Zero;unsortedSandCarry=0f;unsortedSandLast=-1;unsortedSandSwitch=0;
            return false;
        }
        if(at?.ShowEffects!=true||unsortedSandMaskView==null||activeCameraBindings==null)return false;Vector2 camP=doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count?RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam):Vector2.Zero;
        double now=at?.RuntimeTime??0;if(unsortedSandLast<0)unsortedSandLast=now;unsortedSandCarry+=(float)Math.Clamp((now-unsortedSandLast)*40.0,0,10);unsortedSandLast=now;
        while(unsortedSandCarry>=1){unsortedSandCarry--;unsortedSandLastScroll=unsortedSandScroll;if(unsortedSandSwitch--<0){unsortedSandSwitch=(int)Lerp(20,60,Next01(ref unsortedSandRng));unsortedSandTargetVel=RotateDeg(Vector2.UnitX,Lerp(-10,10,Next01(ref unsortedSandRng)))*Lerp(50,100,Next01(ref unsortedSandRng))*Lerp(.65f,1,surface);}unsortedSandScroll+=unsortedSandVel;unsortedSandVel=Vector2.Lerp(unsortedSandVel,unsortedSandTargetVel,.05f);}
        float ts=Math.Clamp(unsortedSandCarry,0,1);Vector2 scroll=Vector2.Lerp(unsortedSandLastScroll,unsortedSandScroll,ts);Vector4 sandColor=UnsortedSandstormColor(state,cam,pal);float rain=(float)(at?.ShaderRainTime??0);
        float roomPxW=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc))*20f,roomPxH=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc))*20f;
        bool drew=DrawPass3Fullscreen(cl,68,unsortedSandMaskView,rain,new Vector4(scroll.X,scroll.Y,authored,global),W,H,premul:true,grabOverride:activeCameraBindings.GrabView,preLevelOverride:activeCameraBindings.LevelGrabView,p2:new Vector4(camP.X,camP.Y,roomPxW,roomPxH),p3:sandColor,extra0Override:DecorationGameplayRippleMaskView(cam),extra1Override:DecorationRippleMaskView(cam),cloudOverride:cloudTextureAsset?.View);
        RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","SurfaceSandstorm","RoomEffect","Watcher.Sandstorm + Futile/Sandstorm","0.3.323 Source parity refinement: shader now receives authored SurfaceIntensity in _sandstormParams.z and preview GlobalIntensity (EffectiveRoomRainIntensity) in _sandstormParams.w, with wind target scaling by max(surface, global) as in Sandstorm.Update/DrawSprites. Room.HasAnySolid uses Solid-only + TerrainManager obstruction, runtime room bounds and two source 3x3 blurs; TerrainPalette.SandstormColor and Water ordering preserved.");return drew;
    }

    // Standalone dependency boundary for FlowerWind: Assembly calls Unity-native Mathf.PerlinNoise.
    // That native implementation is not present in Assembly-CSharp or the supplied ShaderLab pack.
    // Keep a deterministic coherent preview sampler here, but never label it bit-identical Unity noise;
    // the surrounding minimum/maximum/turbulence equations and 40Hz windScroll are source-exact.
    private static float FlowerPerlin(float x,float y)
    {
        int x0=(int)MathF.Floor(x),y0=(int)MathF.Floor(y);float xf=x-x0,yf=y-y0;float u=xf*xf*xf*(xf*(xf*6-15)+10),v=yf*yf*yf*(yf*(yf*6-15)+10);
        float G(int ix,int iy,float dx,float dy){uint h=unchecked((uint)(ix*374761393+iy*668265263));h=(h^(h>>13))*1274126177u;float a=(h&1023)*(MathF.PI*2/1024f);return MathF.Cos(a)*dx+MathF.Sin(a)*dy;}
        float a=Lerp(G(x0,y0,xf,yf),G(x0+1,y0,xf-1,yf),u),b=Lerp(G(x0,y0+1,xf,yf-1),G(x0+1,y0+1,xf-1,yf-1),u);return Math.Clamp(.5f+.5f*Lerp(a,b,v),0,1);
    }
}
