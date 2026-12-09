using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Visual-only hover renderer for DevTools -> Objects -> Creatures.
// It never creates PNGs/thumbnails and never uses creature-map icons. Every textured piece is
// resolved from the installed Rain World Futile atlases; procedural pieces mirror the geometry
// used by the corresponding Graphics class in Assembly-CSharp 1.11.8.
internal static partial class Program
{
    private readonly struct CreatureHoverCtx
    {
        public readonly ImDrawListPtr DL;
        public readonly Vector2 Center;
        public readonly float Scale;
        public CreatureHoverCtx(ImDrawListPtr dl,Vector2 center,float scale){DL=dl;Center=center;Scale=scale;}
        public Vector2 S(Vector2 p)=>new(Center.X+p.X*Scale,Center.Y-p.Y*Scale);
    }

    private static readonly HashSet<string> creatureHoverPrepared=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,ImageGpu> creatureHoverImageCache=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,string> creatureHoverImageNames=new(StringComparer.OrdinalIgnoreCase)
    {
        ["TempleGuard"]="TempleGuard.png",
        ["Hazer"]="Hazer.png", ["DeadHazer"]="Hazer.png",
        ["JellyFish"]="JellyFish.png",
        ["VultureGrub"]="VultureGrub.png", ["DeadVultureGrub"]="VultureGrub.png",
        ["SandGrubHole"]="SandGrub.png", ["SandGrubNetwork"]="SandGrub.png",
        ["Rattler"]="Rattler.png",
        ["LocustCloud"]="LocustCloud.png",
        ["BigJellyFish"]="BigJellyFish.png",
        ["Stowaway"]="Stowaway.png",
        ["PlacedBoxWorm"]="PlacedBoxWorm.png",
        ["PlacedFireSprite"]="PlacedFireSprite.png",
        ["PlacedDrillCrab"]="PlacedDrillCrab.png",
        ["PlacedRats"]="PlacedRats.png",
        ["PlacedFrog"]="PlacedFrog.png",
        ["PlacedLoach"]="PlacedLoach.png",
        ["PlacedRotLoach"]="PlacedRotLoach.png",
        ["PlacedBarnacles"]="PlacedBarnacles.png",
        ["BigSkyWhaleSpawner"]="BigSkyWhale.png", ["BigSkyWhaleTrigger"]="BigSkyWhale.png",
        ["TowerCrabSpawner"]="TowerCrabSpawner.png"
    };

    private static bool TryDrawCreatureHoverImage(ImDrawListPtr dl,string type,Vector2 p0,Vector2 size)
    {
        if(renderer==null||gd==null||!creatureHoverImageNames.TryGetValue(type,out string file))return false;
        string path=System.IO.Path.Combine(AppContext.BaseDirectory,"Assets","CreatureHover",file);
        if(!System.IO.File.Exists(path))return false;
        if(!creatureHoverImageCache.TryGetValue(file,out ImageGpu gpu))
        {
            try{using var bmp=new System.Drawing.Bitmap(path);gpu=UploadBitmapPersistent(bmp);creatureHoverImageCache[file]=gpu;}catch{return false;}
        }
        if(gpu==null||gpu.Binding==IntPtr.Zero||gpu.W<=0||gpu.H<=0)return false;
        float pad=8f,maxW=Math.Max(1f,size.X-pad*2f),maxH=Math.Max(1f,size.Y-pad*2f);
        float scale=Math.Min(maxW/gpu.W,maxH/gpu.H);
        if(!float.IsFinite(scale)||scale<=0f)return false;
        Vector2 draw=new(gpu.W*scale,gpu.H*scale);
        Vector2 a=p0+(size-draw)*.5f,b=a+draw;
        dl.AddImage(gpu.Binding,a,b,new Vector2(0,0),new Vector2(1,1),0xFFFFFFFFu);
        return true;
    }

    private static void DisposeCreatureHoverImageCache()
    {
        foreach(var g in creatureHoverImageCache.Values)
        {
            if(g==null)continue;
            try{renderer?.RemoveImGuiBinding(g.Texture);g.Texture?.Dispose();}catch{}
        }
        creatureHoverImageCache.Clear();
    }

    private static readonly Dictionary<string,string[]> creatureHoverAtlasNames=new(StringComparer.OrdinalIgnoreCase)
    {
        ["TempleGuard"]=["guardHead","guardEye","guardianArm","guardianArmB","haloGlyph-1"],
        ["Hazer"]=["Circle20","tinyStar"], ["DeadHazer"]=["Circle20","tinyStar"],
        ["JellyFish"]=["JellyFish0A","JellyFish0B","JetFishEyeA"],
        ["VultureGrub"]=["tinyStar"], ["DeadVultureGrub"]=["tinyStar"],
        ["SandGrubHole"]=["grubTooth"], ["SandGrubNetwork"]=["grubTooth"],
        ["Rattler"]=["Circle20","tinyStar","JetFishEyeB"],
        ["LocustCloud"]=["LocustBody","LocustWing","locust_cluster"],
        ["BigJellyFish"]=["DangleFruit0A","OralArm"],
        ["Stowaway"]=["mouseBodyA","mouseBodyB","TrapHook","SpiderLeg0A","SpiderLeg0B","DangleFruit0A","LizardScaleA6","KrakenShield0"],
        ["PlacedDrillCrab"]=["CrabDrillCoverA","CrabDrillCoverB","CrabDrillBodyA","CrabDrillBodyB","CrabDrillHead","SnailTail","Circle20"],
        ["TowerCrabSpawner"]=["CrabDrillCoverA","CrabDrillCoverB","CrabDrillBodyA","CrabDrillBodyB","CrabDrillHead","SnailTail","Circle20"],
        ["PlacedRats"]=["Circle20","RatLegA","RatLegB","RatHead0A","RatHead0B","tinyStar","Circle4"],
        ["PlacedFrog"]=["Circle20","FrogLeg00","tinyStar","Circle4","LizardScaleA0","LizardScaleB0"],
        ["PlacedLoach"]=["LoachEye","Circle4","deerLegA1","deerLegA2","deerLegB1","deerLegB2","GrowthA1","GrowthB1"],
        ["PlacedRotLoach"]=["LoachEye","Circle4","deerLegA1","deerLegA2","deerLegB1","deerLegB2","GrowthA0","GrowthB0"],
        ["PlacedBarnacles"]=["CentipedeLegA","CentipedeLegB","LizardScaleA5","Circle20"],
        ["BigSkyWhaleSpawner"]=["deerEyeA","deerEyeB"], ["BigSkyWhaleTrigger"]=["deerEyeA","deerEyeB"]
    };

    private static void EnsureCreatureHoverAtlas(string type)
    {
        if(creatureAtlasCache==null||renderer==null||core==null)return;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        if(!string.Equals(root,creatureAtlasRoot,StringComparison.OrdinalIgnoreCase))
        {
            DisposeCreatureAtlasBindings(false);creatureAtlasRoot=root;creatureAtlasCache.SetRoot(root);creatureHoverPrepared.Clear();
        }
        if(creatureHoverPrepared.Contains(type))return;
        if(creatureHoverAtlasNames.TryGetValue(type,out var names))creatureAtlasCache.PrepareMany(names);
        creatureHoverPrepared.Add(type);
    }

    private static uint HoverCol(float r,float g,float b,float a=1f)
    {
        byte R=(byte)Math.Clamp((int)MathF.Round(r*255f),0,255),G=(byte)Math.Clamp((int)MathF.Round(g*255f),0,255),B=(byte)Math.Clamp((int)MathF.Round(b*255f),0,255),A=(byte)Math.Clamp((int)MathF.Round(a*255f),0,255);
        return (uint)(A<<24|B<<16|G<<8|R);
    }
    private static Vector2 HNorm(Vector2 v){float l=v.Length();return l>.00001f?v/l:Vector2.UnitY;}
    private static Vector2 HPerp(Vector2 v)=>new(-v.Y,v.X);
    private static Vector2 HRot(Vector2 v,float deg){float a=deg*MathF.PI/180f,c=MathF.Cos(a),s=MathF.Sin(a);return new(v.X*c-v.Y*s,v.X*s+v.Y*c);}

    private static bool HoverAtlas(CreatureHoverCtx c,string name,Vector2 pos,Vector2 up,float sx,float sy,float ax,float ay,uint tint)
    {
        if(creatureAtlasCache==null||renderer==null||core==null)return false;
        if(!creatureAtlasCache.TryGet(name,out var e)||e?.Texture==null)return false;
        if(!creatureAtlasBindings.TryGetValue(e.Texture,out IntPtr binding)){binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,e.Texture);creatureAtlasBindings[e.Texture]=binding;}
        up=HNorm(up);Vector2 right=new(up.Y,-up.X);
        float tx=-ax*e.SourceW,ty=-ay*e.SourceH,lx=tx+e.RectX,ly=ty+(e.SourceH-e.RectY-e.RectH);
        Vector2 tl=pos+right*(lx*sx)+up*((ly+e.RectH)*sy),tr=pos+right*((lx+e.RectW)*sx)+up*((ly+e.RectH)*sy),br=pos+right*((lx+e.RectW)*sx)+up*(ly*sy),bl=pos+right*(lx*sx)+up*(ly*sy);
        c.DL.AddImageQuad(binding,c.S(tl),c.S(tr),c.S(br),c.S(bl),new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V1),new Vector2(e.U1,e.V0),new Vector2(e.U0,e.V0),tint);return true;
    }

    private static void HoverPixel(CreatureHoverCtx c,Vector2 pos,Vector2 up,float sx,float sy,float ax,float ay,uint col)
    {
        up=HNorm(up);Vector2 right=new(up.Y,-up.X);float x0=-ax*sx,x1=(1f-ax)*sx,y0=-ay*sy,y1=(1f-ay)*sy;
        c.DL.AddQuadFilled(c.S(pos+right*x0+up*y1),c.S(pos+right*x1+up*y1),c.S(pos+right*x1+up*y0),c.S(pos+right*x0+up*y0),col);
    }

    private static void HoverCircle(CreatureHoverCtx c,Vector2 p,float r,uint col)
        =>c.DL.AddCircleFilled(c.S(p),Math.Max(1f,r*c.Scale),col,24);

    private static void HoverLine(CreatureHoverCtx c,Vector2 a,Vector2 b,uint col,float thickness)
        =>c.DL.AddLine(c.S(a),c.S(b),col,Math.Max(1f,thickness*c.Scale));

    private static void HoverLongMesh(CreatureHoverCtx c,IReadOnlyList<Vector2> pts,float startRad,float endRad,uint col)
    {
        if(pts==null||pts.Count<2)return;
        for(int i=0;i<pts.Count-1;i++)
        {
            float t0=i/(float)Math.Max(1,pts.Count-1),t1=(i+1)/(float)Math.Max(1,pts.Count-1);Vector2 a=pts[i],b=pts[i+1],d=HNorm(b-a),p=HPerp(d);float r0=startRad+(endRad-startRad)*t0,r1=startRad+(endRad-startRad)*t1;
            c.DL.AddQuadFilled(c.S(a-p*r0),c.S(a+p*r0),c.S(b+p*r1),c.S(b-p*r1),col);
        }
    }

    private static void HoverBezierRibbon(CreatureHoverCtx c,Vector2 a,Vector2 ca,Vector2 b,Vector2 cb,float r0,float r1,uint col,int steps=10)
    {
        Vector2[] pts=new Vector2[steps+1];for(int i=0;i<=steps;i++){float t=i/(float)steps,u=1-t;pts[i]=u*u*u*a+3*u*u*t*ca+3*u*t*t*cb+t*t*t*b;}HoverLongMesh(c,pts,r0,r1,col);
    }

    private static void DrawCreatureHoverPreviewVisual(ImDrawListPtr dl,string type,Vector2 p0,Vector2 size)
    {
        // 0.3.147: primary DevTools hover is the user-supplied creature PNG itself.
        // No generated/upscaled asset is written: the original PNG bytes are packaged unchanged.
        if(TryDrawCreatureHoverImage(dl,type,p0,size))return;
        // Keep the old live renderer only as a missing-file fallback.
        EnsureCreatureHoverAtlas(type);
        Vector2 center=p0+size*.5f;float sc=1f;
        if(type is "BigSkyWhaleSpawner" or "BigSkyWhaleTrigger")sc=.50f;
        else if(type is "PlacedLoach" or "PlacedRotLoach")sc=.58f;
        else if(type is "BigJellyFish")sc=.72f;
        else if(type is "Stowaway")sc=.80f;
        else if(type is "Rattler")sc=.78f;
        else if(type is "PlacedDrillCrab" or "TowerCrabSpawner")sc=.82f;
        else sc=1.0f;
        var c=new CreatureHoverCtx(dl,center,sc);
        switch(type)
        {
            case "TempleGuard":HoverTempleGuard(c);break;
            case "Hazer":HoverHazer(c,false);break;case "DeadHazer":HoverHazer(c,true);break;
            case "JellyFish":HoverJelly(c);break;
            case "VultureGrub":HoverVultureGrub(c,false);break;case "DeadVultureGrub":HoverVultureGrub(c,true);break;
            case "SandGrubHole":case "SandGrubNetwork":HoverSandGrub(c);break;
            case "Rattler":HoverRattler(c);break;
            case "LocustCloud":HoverLocust(c);break;
            case "BigJellyFish":HoverBigJelly(c);break;
            case "Stowaway":HoverStowaway(c);break;
            case "PlacedBoxWorm":HoverBoxWorm(c);break;
            case "PlacedFireSprite":HoverFireSprite(c);break;
            case "PlacedDrillCrab":HoverDrillCrab(c,false);break;
            case "TowerCrabSpawner":HoverDrillCrab(c,true);break;
            case "PlacedRats":HoverRat(c);break;
            case "PlacedFrog":HoverFrog(c);break;
            case "PlacedLoach":HoverLoach(c,false);break;case "PlacedRotLoach":HoverLoach(c,true);break;
            case "PlacedBarnacles":HoverBarnacle(c);break;
            case "BigSkyWhaleSpawner":case "BigSkyWhaleTrigger":HoverSkyWhale(c);break;
        }
    }

    private static void HoverTempleGuard(CreatureHoverCtx c)
    {
        uint dark=HoverCol(.08f,.09f,.10f),gray=HoverCol(.52f,.53f,.50f),red=HoverCol(.95f,.12f,.10f),robe=HoverCol(.13f,.14f,.16f,.95f);
        // TempleGuardGraphics robes are 2x10 Dangler long meshes behind the body.
        for(int side=0;side<2;side++)for(int i=0;i<10;i++){float x=(side==0?-1:1)*(8+i*1.8f),len=48+i*3f;Vector2[] q=[new(x,-2),new(x+(side==0?-7:7),-len*.28f),new(x+(side==0?-10:10),-len*.62f),new(x+(side==0?-5:5),-len)];HoverLongMesh(c,q,1.7f,.45f,robe);}
        Vector2 head=new(0,24);HoverAtlas(c,"guardHead",head,Vector2.UnitY,1,1,.5f,.5f,dark);HoverAtlas(c,"guardEye",head+new Vector2(1,-1),Vector2.UnitY,1,1,.5f,.5f,red);
        Vector2[] shoulders=[new(-14,12),new(14,12),new(-14,-6),new(14,-6)];
        for(int i=0;i<4;i++){float s=i%2==0?-1:1;Vector2 sh=shoulders[i],el=sh+new Vector2(20*s,(i<2?4:-2)),hand=el+new Vector2(22*s,(i<2?-12:-18));HoverBezierRibbon(c,head+new Vector2(5*s,0),head+new Vector2(16*s,0),sh,sh-new Vector2(4*s,2),3.1f,2.6f,dark,6);Vector2 fore=HNorm(hand-el);HoverAtlas(c,"guardianArm",el,fore,s*.75f,Math.Max(.35f,(Vector2.Distance(el,sh)-5)/38f),.5f,.05f,dark);HoverAtlas(c,"guardianArmB",el,fore,s*.75f,Math.Max(.35f,(Vector2.Distance(el,sh)-5)/38f),.5f,.05f,gray);HoverCircle(c,hand,3.2f,gray);}
        for(int i=0;i<10;i++){float a=i/10f*MathF.PI*2;Vector2 p=head+new Vector2(MathF.Sin(a),MathF.Cos(a))*42f;HoverAtlas(c,"haloGlyph-1",p,HNorm(p-head),.7f,.7f,.5f,.5f,HoverCol(.95f,.78f,.28f,.85f));}
    }

    private static void HoverHazer(CreatureHoverCtx c,bool dead)
    {
        uint body=dead?HoverCol(.28f,.28f,.29f):HoverCol(.15f,.12f,.18f),eye=dead?HoverCol(.2f,.2f,.2f):HoverCol(.85f,.75f,.90f),scale=HoverCol(.45f,.35f,.48f);
        Vector2 root=dead?new(-8,-4):new(0,8),dir=dead?HNorm(new Vector2(1,.15f)):Vector2.UnitY;
        Vector2[] torso=[root-dir*18,root-dir*9,root,root+dir*9,root+dir*16];HoverLongMesh(c,torso,7.5f,2.5f,body);HoverAtlas(c,"Circle20",root+dir*3,dir,1.15f,1.25f,.5f,.5f,body);
        HoverCircle(c,root+dir*8+HPerp(dir)*2,5.5f,eye);HoverCircle(c,root+dir*9+HPerp(dir)*2,2.4f,HoverCol(.04f,.04f,.05f));HoverAtlas(c,"tinyStar",root+dir*10+HPerp(dir)*1.5f,dir,.45f,.45f,.5f,.5f,HoverCol(1,1,1));
        Vector2 bottom=root-dir*13;for(int k=0;k<6;k++){float s=(k-2.5f)/2.5f;Vector2[] q=[bottom+HPerp(dir)*s*5,bottom-dir*12+HPerp(dir)*s*10,bottom-dir*27+HPerp(dir)*s*14,bottom-dir*42+HPerp(dir)*s*12];HoverLongMesh(c,q,1.5f,.25f,body);}
        for(int i=0;i<7;i++){Vector2 p=root+HPerp(dir)*((i-3)*2.2f)-dir*(i%2*2);HoverPixel(c,p,HNorm(p-root),1.5f,4f,.5f,0f,scale);}
    }

    private static void HoverJelly(CreatureHoverCtx c)
    {
        uint white=HoverCol(.94f,.96f,1f,.92f),blue=HoverCol(.55f,.75f,.95f,.82f);Vector2 body=new(0,18);
        HoverAtlas(c,"JellyFish0A",body,Vector2.UnitY,1.15f,1.15f,.5f,.5f,white);HoverAtlas(c,"JellyFish0B",body,Vector2.UnitY,1.15f,1.15f,.5f,.5f,blue);HoverAtlas(c,"JetFishEyeA",body+new Vector2(4,5),Vector2.UnitY,.45f,.45f,.5f,.5f,HoverCol(.1f,.12f,.18f));
        for(int i=0;i<6;i++){float x=(i-2.5f)*4.2f;Vector2[] q=[body+new Vector2(x,-7),new(x*1.2f,0),new(x*1.35f,-18),new(x*.95f,-36),new(x*1.15f,-50)];HoverLongMesh(c,q,1.4f,.25f,blue);}
    }

    private static void HoverVultureGrub(CreatureHoverCtx c,bool dead)
    {
        uint body=dead?HoverCol(.38f,.38f,.34f):HoverCol(.62f,.58f,.25f),head=HoverCol(.20f,.20f,.18f),eye=dead?HoverCol(.15f,.15f,.15f):HoverCol(.95f,.85f,.15f);
        Vector2 h=dead?new(-18,-4):new(-22,10);Vector2[] q=[h,new(-12,7),new(0,2),new(14,-1),new(26,-9),new(35,-18)];HoverLongMesh(c,q,4f,2f,body);Vector2 up=HNorm(q[1]-h);HoverPixel(c,h,up,5,8,.5f,.5f,head);for(int side=-1;side<=1;side+=2)HoverPixel(c,h+HPerp(up)*side*3+up*2,HRot(up,side*30),2,6,.5f,.25f,head);HoverAtlas(c,"tinyStar",h,up,.7f,.7f,.5f,.5f,eye);
    }

    private static void HoverSandGrub(CreatureHoverCtx c)
    {
        uint dark=HoverCol(.14f,.13f,.11f),mid=HoverCol(.48f,.36f,.20f);Vector2[] body=[new(-36,12),new(-25,9),new(-14,5),new(0,1),new(16,-2),new(31,-8),new(45,-15)];HoverLongMesh(c,body,5f,2f,mid);Vector2 d=HNorm(body[1]-body[0]);Vector2 p=HPerp(d);HoverAtlas(c,"grubTooth",body[0]+d*4+p*2,d,.8f,.8f,.5f,.5f,dark);HoverAtlas(c,"grubTooth",body[0]+d*4-p*2,d,-.8f,.8f,.5f,.5f,dark);for(int i=2;i<body.Length;i++){Vector2 dir=i<body.Length-1?HNorm(body[i+1]-body[i-1]):HNorm(body[i]-body[i-1]);for(int s=-1;s<=1;s+=2)HoverLine(c,body[i],body[i]+HRot(HPerp(dir)*s,15*s)*(8+i),dark,1.1f);}
    }

    private static void HoverRattler(CreatureHoverCtx c)
    {
        uint body=HoverCol(.20f,.18f,.13f),bone=HoverCol(.67f,.58f,.38f),dark=HoverCol(.08f,.07f,.06f);Vector2 basep=new(0,-50),mouth=new(0,28);Vector2[] stalk=[basep,new(-3,-35),new(3,-18),new(-2,0),new(2,15),mouth];HoverLongMesh(c,stalk,6f,13f,body);
        for(int r=0;r<5;r++){float y=-42+r*12;float side=r%2==0?-1:1;Vector2 a=new(0,y),b=new(side*(25+r*4),y+8);HoverBezierRibbon(c,a,a+new Vector2(side*12,7),b,b+new Vector2(side*8,-4),2.5f,.5f,body,5);HoverCircle(c,b,4+r*.5f,bone);}
        for(int i=0;i<6;i++){float x=(i-2.5f)*4;Vector2 tip=mouth+new Vector2(x,7+MathF.Abs(x)*.35f);Vector2 l=HNorm(tip-mouth),p=HPerp(l)*2;c.DL.AddTriangleFilled(c.S(mouth-p),c.S(mouth+p),c.S(tip),dark);}
        HoverAtlas(c,"tinyStar",mouth+new Vector2(-7,-1),Vector2.UnitY,.55f,.55f,.5f,.5f,HoverCol(.9f,.7f,.25f));HoverAtlas(c,"tinyStar",mouth+new Vector2(7,-1),Vector2.UnitY,.55f,.55f,.5f,.5f,HoverCol(.9f,.7f,.25f));
    }

    private static void HoverLocust(CreatureHoverCtx c)
    {
        uint white=0xFFFFFFFF;Vector2[] pts=[new(-50,12),new(-25,30),new(0,10),new(26,26),new(48,4),new(-35,-18),new(5,-22),new(38,-18)];for(int i=0;i<pts.Length;i++){float a=(i*47)%360;Vector2 up=HRot(Vector2.UnitY,a);HoverAtlas(c,"LocustWing",pts[i]+HPerp(up)*3,up,.65f,.65f,.5f,.5f,HoverCol(1,1,1,.55f));HoverAtlas(c,"LocustBody",pts[i],up,.7f,.7f,.5f,.5f,white);}HoverAtlas(c,"locust_cluster",new(0,0),Vector2.UnitY,.55f,.55f,.5f,.5f,HoverCol(1,1,1,.28f));
    }

    private static void HoverBigJelly(CreatureHoverCtx c)
    {
        uint core=HoverCol(.48f,.32f,.58f,.92f),hood=HoverCol(.60f,.42f,.72f,.82f),dark=HoverCol(.15f,.08f,.18f,.9f);Vector2 top=new(0,34),corep=new(0,0);Vector2[] corePts=[new(0,28),new(-5,18),new(4,8),new(-3,-4),new(2,-17),new(0,-30)];HoverLongMesh(c,corePts,11f,7f,core);HoverCircle(c,corep,16,dark);
        Vector2[] left=[new(0,25),new(-18,31),new(-37,28),new(-54,17),new(-62,2),new(-52,-9)],right=[new(0,25),new(18,31),new(37,28),new(54,17),new(62,2),new(52,-9)];HoverLongMesh(c,left,9,2,hood);HoverLongMesh(c,right,9,2,hood);
        for(int i=0;i<8;i++){float x=(i-3.5f)*10;Vector2[] q=[new(x,-15),new(x*1.15f,-36),new(x*.8f,-60),new(x*1.05f,-82)];HoverLongMesh(c,q,2.2f,.35f,hood);}
        for(int i=0;i<5;i++){float x=(i-2)*18;HoverAtlas(c,"DangleFruit0A",new(x,-8),Vector2.UnitY,.55f,.8f,.5f,.5f,HoverCol(.9f,.78f,.9f));HoverAtlas(c,"OralArm",new(x,-32),Vector2.UnitY,.55f,.9f,.5f,.5f,HoverCol(.7f,.48f,.78f,.85f));}
    }

    private static void HoverStowaway(CreatureHoverCtx c)
    {
        uint dark=HoverCol(.10f,.08f,.08f),body=HoverCol(.40f,.28f,.22f),pale=HoverCol(.72f,.60f,.48f);Vector2 a=new(0,18),b=new(0,-2);HoverAtlas(c,"mouseBodyA",a,Vector2.UnitY,1.4f,1.4f,.5f,.5f,body);HoverAtlas(c,"mouseBodyB",b,Vector2.UnitY,1.2f,1.4f,.5f,.1f,dark);
        for(int i=0;i<4;i++){float side=i<2?-1:1,yy=12-(i%2)*10;Vector2 root=new(side*7,yy),tip=new(side*(40+(i%2)*9),yy-12-(i%2)*12);Vector2[] q=[root,Vector2.Lerp(root,tip,.35f)+new Vector2(side*4,8),Vector2.Lerp(root,tip,.7f),tip];HoverLongMesh(c,q,2.2f,.5f,body);HoverAtlas(c,"TrapHook",tip,HNorm(tip-q[^2]),side*.65f,.8f,.5f,.1f,pale);}
        for(int i=0;i<6;i++){float side=i<3?-1:1,off=(i%3-1)*5;Vector2 p=new(side*9,-5+off),d=HNorm(new Vector2(side,-.25f));HoverAtlas(c,"SpiderLeg0A",p,d,side*.4f,.85f,.5f,.1f,pale);HoverAtlas(c,"SpiderLeg0B",p+d*12,d,side,1f,.5f,.1f,dark);}for(int side=-1;side<=1;side+=2)HoverAtlas(c,"DangleFruit0A",new(side*17,29),Vector2.UnitY,side*.55f,1.2f,.5f,.5f,body);
    }

    private static void HoverBoxWorm(CreatureHoverCtx c)
    {
        // BoxWormGraphics body is shader-driven Futile_White; preview reconstructs its authored chain/box geometry, not an icon.
        uint cyan=HoverCol(.16f,.82f,.86f),dark=HoverCol(.05f,.16f,.18f),larva=HoverCol(.85f,.70f,.28f);for(int i=0;i<7;i++){float x=-42+i*14,y=MathF.Sin(i*.8f)*5;HoverCircle(c,new(x,y),8.5f,cyan);HoverCircle(c,new(x,y),4f,dark);}c.DL.AddQuadFilled(c.S(new(-16,-15)),c.S(new(25,-15)),c.S(new(25,16)),c.S(new(-16,16)),HoverCol(.08f,.52f,.56f,.65f));for(int i=0;i<4;i++)HoverCircle(c,new(-8+i*10,4+(i%2)*6),3.5f,larva);
    }

    private static void HoverFireSprite(CreatureHoverCtx c)
    {
        // FireSpriteGraphics is entirely Futile_White + FireSpriteBody/FireSpriteWing shaders.
        uint body=HoverCol(1f,.82f,.28f,.95f),wing=HoverCol(1f,.55f,.15f,.45f);HoverCircle(c,new(0,0),7,body);for(int w=0;w<3;w++){float a=-55+w*55;Vector2 dir=HRot(Vector2.UnitY,a);Vector2 side=HPerp(dir);Vector2[] p=[dir*5,dir*28+side*10,dir*50+side*15,dir*68+side*8];HoverLongMesh(c,p,7f,.5f,wing);}HoverCircle(c,new(0,0),3.2f,HoverCol(1,1,.8f));
    }

    private static void HoverDrillCrab(CreatureHoverCtx c,bool tower)
    {
        uint white=0xFFFFFFFF,dark=HoverCol(.18f,.20f,.22f),eye=HoverCol(.85f,.95f,1f);Vector2 p=new(-8,0),dir=Vector2.UnitX;float bodySc=tower?1.25f:1f;HoverAtlas(c,"CrabDrillBodyA",p,dir,bodySc,bodySc,.5f,.5f,white);HoverAtlas(c,"CrabDrillBodyB",p,dir,bodySc,bodySc,.5f,.5f,white);HoverAtlas(c,"CrabDrillCoverA",p+dir*4,dir,bodySc,bodySc,.5f,.5f,white);HoverAtlas(c,"CrabDrillCoverB",p+dir*4,dir,bodySc,bodySc,.5f,.5f,white);HoverAtlas(c,"CrabDrillHead",p+dir*25,dir,bodySc,bodySc,.5f,0f,white);
        for(int e=-1;e<=1;e+=2){Vector2 root=p-dir*18+new Vector2(0,e*8),tip=root+new Vector2(-18,e*10);HoverBezierRibbon(c,root,root+new Vector2(-8,e*2),tip,tip+new Vector2(4,0),3f,1.2f,dark,6);HoverPixel(c,tip,HNorm(tip-root),4*(tower?1.5f:1),7*(tower?1.5f:1),.5f,.1f,eye);}for(int leg=0;leg<6;leg++){float side=leg%2==0?-1:1,yy=(leg/2-1)*9;Vector2 a=p+new Vector2(-3,yy),b=a+new Vector2(side*26,-10-MathF.Abs(yy)*.4f),d=b+new Vector2(side*18,-10);HoverLongMesh(c,[a,b,d],3f,1f,dark);HoverAtlas(c,"Circle20",b,Vector2.UnitY,.25f,.25f,.5f,.5f,dark);}for(int i=0;i<4;i++)HoverAtlas(c,"SnailTail",p+dir*(28+i*7)+new Vector2(0,(i%2==0?-1:1)*4),dir,.25f,.45f,.5f,.5f,dark);
    }

    private static void HoverRat(CreatureHoverCtx c)
    {
        uint fur=HoverCol(.43f,.36f,.31f),dark=HoverCol(.07f,.06f,.06f),pink=HoverCol(.72f,.42f,.42f);Vector2 rear=new(-10,0),head=new(10,5);HoverAtlas(c,"Circle20",rear,Vector2.UnitY,.7f,.65f,.5f,.5f,fur);HoverAtlas(c,"Circle20",new(0,2),Vector2.UnitY,.75f,.7f,.5f,.5f,fur);HoverAtlas(c,"Circle20",head,Vector2.UnitY,.65f,.6f,.5f,.5f,fur);Vector2 fwd=HNorm(head-rear);HoverAtlas(c,"RatHead0A",head+fwd*4,fwd,.65f,.65f,0f,.5f,fur);HoverAtlas(c,"RatHead0B",head+fwd*4,fwd,.65f,.65f,0f,.5f,pink);for(int side=-1;side<=1;side+=2){Vector2 hip=new(-4,side*4),knee=new(-8,side*11),foot=new(3,side*15);HoverAtlas(c,"RatLegA",knee,HNorm(knee-hip),side*.7f,.7f,.5f,1f,fur);HoverAtlas(c,"RatLegB",foot,HNorm(foot-knee),side*.7f,.7f,.5f,1f,pink);}HoverAtlas(c,"tinyStar",head+new Vector2(4,4),Vector2.UnitY,.55f,.55f,.5f,.5f,dark);Vector2[] tail=[rear+new Vector2(-6,0),new(-28,-2),new(-45,-7),new(-60,-4)];HoverLongMesh(c,tail,2.3f,.4f,pink);for(int i=-1;i<=1;i+=2)HoverLine(c,head+new Vector2(7,1),head+new Vector2(25,i*6),dark,.5f);
    }

    private static void HoverFrog(CreatureHoverCtx c)
    {
        uint body=HoverCol(.34f,.55f,.28f),dark=HoverCol(.08f,.10f,.07f),horn=HoverCol(.72f,.76f,.40f);Vector2 rear=new(-5,-2),head=new(6,5);HoverAtlas(c,"Circle20",rear,Vector2.UnitY,.95f,.8f,.5f,.5f,body);HoverAtlas(c,"Circle20",head,Vector2.UnitY,.72f,.68f,.5f,.5f,body);for(int side=-1;side<=1;side+=2){Vector2 leg=new(-8,side*6),foot=new(-30,side*16);HoverAtlas(c,"FrogLeg00",foot,HNorm(foot-leg),side*.9f,.9f,.5f,.5f,body);Vector2 arm=new(7,side*5),hand=new(23,side*10);HoverAtlas(c,"FrogLeg00",hand,HNorm(hand-arm),side*.65f,.65f,.5f,.5f,body);HoverAtlas(c,"tinyStar",head+new Vector2(4,side*4),Vector2.UnitY,.6f,.6f,.5f,.5f,dark);HoverAtlas(c,"LizardScaleA0",head+new Vector2(-2,side*5),new Vector2(0,side),side*.5f,.8f,.5f,0f,horn);HoverAtlas(c,"LizardScaleB0",head+new Vector2(-2,side*5),new Vector2(0,side),side*.5f,.8f,.5f,0f,horn);}}

    private static void HoverLoach(CreatureHoverCtx c,bool rotted)
    {
        uint body=rotted?HoverCol(.25f,.29f,.22f):HoverCol(.42f,.46f,.37f),dark=HoverCol(.08f,.09f,.07f),growth=rotted?HoverCol(.38f,.31f,.19f):HoverCol(.62f,.55f,.32f);Vector2[] spine=[new(-70,4),new(-48,7),new(-23,9),new(3,8),new(31,3),new(57,-5)];float[] rr=[11,17,23,25,29,25];for(int i=0;i<spine.Length-1;i++){Vector2 d=HNorm(spine[i+1]-spine[i]),p=HPerp(d);c.DL.AddQuadFilled(c.S(spine[i]-p*rr[i]),c.S(spine[i]+p*rr[i]),c.S(spine[i+1]+p*rr[i+1]),c.S(spine[i+1]-p*rr[i+1]),body);}for(int side=-1;side<=1;side+=2)for(int leg=0;leg<3;leg++){Vector2 root=spine[2+leg]+new Vector2(0,side*rr[2+leg]*.65f),knee=root+new Vector2((leg-1)*5,side*28),foot=knee+new Vector2(18,side*23);string a=leg%2==0?"deerLegA1":"deerLegB1",b=leg%2==0?"deerLegA2":"deerLegB2";HoverAtlas(c,a,knee,HNorm(knee-root),side*.65f,.65f,.5f,.5f,body);HoverAtlas(c,b,foot,HNorm(foot-knee),side*.65f,.65f,.5f,.5f,dark);}HoverAtlas(c,"LoachEye",spine[0]+new Vector2(4,7),Vector2.UnitY,.8f,.8f,.5f,.5f,dark);HoverAtlas(c,"Circle4",spine[0]+new Vector2(6,8),Vector2.UnitY,.7f,.7f,.5f,.5f,HoverCol(.9f,.9f,.75f));string ga=rotted?"GrowthA0":"GrowthA1",gb=rotted?"GrowthB0":"GrowthB1";for(int i=1;i<5;i++){Vector2 p=spine[i]+new Vector2(0,(i%2==0?1:-1)*rr[i]*.7f);HoverAtlas(c,ga,p,Vector2.UnitY,.6f,.9f,.5f,0f,growth);HoverAtlas(c,gb,p,Vector2.UnitY,.6f,.9f,.5f,0f,growth);}}

    private static void HoverBarnacle(CreatureHoverCtx c)
    {
        uint shell=HoverCol(.37f,.32f,.27f),dark=HoverCol(.08f,.07f,.06f),eye=HoverCol(.8f,.65f,.28f);Vector2 body=new(0,0);HoverCircle(c,body,24,shell);HoverCircle(c,new(0,-5),13,dark);for(int side=-1;side<=1;side+=2)for(int i=0;i<4;i++){float y=(i-1.5f)*7;Vector2 root=new(side*16,y),knee=new(side*35,y+side*(i-1.5f)*3),tip=new(side*52,y-8);HoverAtlas(c,"CentipedeLegA",knee,HNorm(knee-root),side*.7f,.8f,.5f,.1f,shell);HoverAtlas(c,"CentipedeLegB",tip,HNorm(tip-knee),side*.7f,.8f,.5f,.1f,dark);}for(int side=-1;side<=1;side+=2){Vector2 root=new(side*8,12),tip=new(side*15,31);HoverAtlas(c,"LizardScaleA5",tip,HNorm(tip-root),side*.7f,.8f,.5f,0f,shell);HoverPixel(c,tip+new Vector2(0,2),Vector2.UnitY,2,5,.5f,.5f,eye);}for(int i=0;i<5;i++){float a=i/5f*MathF.PI*2;Vector2 p=new(MathF.Sin(a)*14,MathF.Cos(a)*14);HoverCircle(c,p,4f,HoverCol(.54f,.43f,.30f));HoverCircle(c,p,1.6f,eye);}}

    private static void HoverSkyWhale(CreatureHoverCtx c)
    {
        uint skin=HoverCol(.43f,.50f,.53f),under=HoverCol(.28f,.33f,.36f),eye=HoverCol(.85f,.90f,.85f),dark=HoverCol(.08f,.09f,.10f);Vector2[] spine=[new(-125,5),new(-95,10),new(-60,13),new(-20,12),new(23,8),new(64,2),new(98,-5),new(128,-12)];float[] r=[18,27,35,41,38,31,23,14];for(int i=0;i<spine.Length-1;i++){Vector2 d=HNorm(spine[i+1]-spine[i]),p=HPerp(d);c.DL.AddQuadFilled(c.S(spine[i]-p*r[i]),c.S(spine[i]+p*r[i]),c.S(spine[i+1]+p*r[i+1]),c.S(spine[i+1]-p*r[i+1]),skin);c.DL.AddQuadFilled(c.S(spine[i]-p*r[i]*.15f),c.S(spine[i]-p*r[i]),c.S(spine[i+1]-p*r[i+1]),c.S(spine[i+1]-p*r[i+1]*.15f),under);}Vector2 fwd=HNorm(spine[0]-spine[1]);HoverAtlas(c,"deerEyeA",spine[1]+new Vector2(-4,12),fwd,.8f,.8f,.5f,.5f,dark);HoverAtlas(c,"deerEyeB",spine[1]+new Vector2(-2,12),fwd,.8f,.8f,.5f,.5f,eye);for(int side=-1;side<=1;side+=2){Vector2 a=spine[3]+new Vector2(0,side*20),b=a+new Vector2(18,side*48),d=b+new Vector2(35,side*20);HoverLongMesh(c,[a,b,d],7f,.5f,skin);}Vector2 tail=spine[^1];for(int side=-1;side<=1;side+=2)HoverLongMesh(c,[tail,tail+new Vector2(34,side*18),tail+new Vector2(72,side*30)],9f,.5f,skin);for(int side=-1;side<=1;side+=2)HoverLongMesh(c,[spine[0],spine[0]+new Vector2(-45,side*10),spine[0]+new Vector2(-82,side*18)],1.8f,.2f,skin);
    }
}
