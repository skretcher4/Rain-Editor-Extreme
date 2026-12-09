using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Veldrid;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 Objects > Water runtime.
// Source sweep: WaterFall/FluxWaterfall, FluxDrain, WaterCurrent, Geyser/GeyserEruption,
// Water/Surface/AirPocketSurface/WaterCutoff, RoomRain WaterCycle markers and WaterLevelCycle.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class WFallState
    {
        public IntegratedDevToolsState.ObjectInstance Source;
        public float Flow,LastFlow,SetFlow,Visual,LastVisual;
        public readonly float[] Top=new float[3],Bottom=new float[3];
        public readonly List<WBubble> Bubbles=new();
        public readonly List<WFreeBubble> FreeBubbles=new();
        public readonly List<WWaterDrop> Drops=new();
        public readonly List<(int X,int Y)> HitTerrainTiles=new();
        public double LastTime=-1,Carry;
        public uint Rng;
        public int Width,TileX,TileY,BubblesPerTile;
        public Vector2 Pos;
    }
    private struct WBubble { public Vector2 Pos,Last,Vel; public float Life,LifeRate; }
    // Bubble.cs Free-mode particle spawned by WaterFall when the fall contacts the water.
    // These are separate from WaterFall's persistent bubble matrix and live in Midground.
    private sealed class WFreeBubble
    {
        public Vector2 Pos,Last,Vel; public float Size,LastSize,FullSize=1f,GrowthSpeed=.02f; public int Age; public bool InitPop=true,Trapped;
    }
    private sealed class WWaterDrop
    {
        public Vector2 Pos,Last,LastLast,LastLastLast,Vel; public float Life=1,LastLife=1; public int LifeTime=40; public bool MustExitTerrain;
    }
    private sealed class WDrainParticle { public Vector2 Start,End,Curl; public float Life,MaxLife; }
    private sealed class WDrainState
    {
        public IntegratedDevToolsState.ObjectInstance Source;
        public readonly WDrainParticle[] P=new WDrainParticle[22];
        public float Flow,LastFlow,Tilt;
        public double LastTime=-1,Carry;
        public uint Rng; public int Clock;
        public WDrainState(){for(int i=0;i<P.Length;i++)P[i]=new WDrainParticle();}
    }
    private sealed class WCurrentState { public float Tilt; public double LastTime=-1,Carry; public uint Rng; }
    private sealed class WGeyserEruption { public Vector2 Origin,Offset; public float Width=60; public int Age; public float SeedX,SeedY; }
    private sealed class WGeyserSteam
    {
        public Vector2 Pos,Last,Vel,Linger,LastLinger;
        public Vector4 Confines;
        public float Life=1f,LastLife=1f,LifeTime=60f,Rad=108f,Intensity=.2f,Stretched,LastStretched,MoveDir,UpForce;
    }
    private sealed class WGeyserState
    {
        public readonly List<WGeyserEruption> Eruptions=new(); public readonly List<WGeyserSteam> Steam=new(); public readonly List<WWaterDrop> Drops=new(); public readonly List<WFreeBubble> Bubbles=new();
        public double LastTime=-1,Carry; public uint Rng; public int Clock,VentDelay;
    }

    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,WFallState> waterFalls=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,WFallState> geometryWaterFallStates=new();
    private readonly List<IntegratedDevToolsState.ObjectInstance> geometryWaterFallObjects=new();
    private LevelDocument geometryWaterFallDocument;
    private int geometryWaterFallRevision=int.MinValue;
    private int editorContentRevision=int.MinValue;
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,WDrainState> waterDrains=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,WCurrentState> waterCurrents=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,WGeyserState> waterGeysers=new();
    private IntegratedDevToolsState waterPreparedState;
    private int waterPreparedRevision=int.MinValue;

    private Shader waterFallPs,waterFallInvPs,whirlpoolPs,waterCurrentPs,geyserPs,waterSurfacePs,deepWaterPs,waterSplashPs,fireSmokePs,smokeTrailPs;
    private Pipeline waterFallPipe,waterFallInvPipe,whirlpoolPipe,waterCurrentPipe,geyserPipe,waterSurfacePipe,deepWaterPipe,waterSplashPipe,fireSmokePipe,smokeTrailPipe;

    private const string WaterFallFrag=@"
float4 Pal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 PSMain(VO i):SV_Target{
 float2 tc=FloorUV(i.luv);float sincol=sin((.8*_Meta0.x+_NoiseTex.Sample(_Linear,float2(tc.x*15,1.8*_Meta0.x+tc.y*.2)).r*3)*6.2831853)*.5+.5;
 float2 l=tc+float2(0,lerp(-.013,.013,sincol));float4 lev=_LevelTex.Sample(_Point,l);float grad=fmod(round(lev.r*255)-1,30)/30;if(all(abs(lev.rgb-1)<.00001))grad=1;grad=pow(floor(lerp(grad,sincol,.2)*10)/10,.7);
 float edge=i.uv.x<.5?i.uv.x*10:(1-i.uv.x)*10;edge=min(edge,i.uv.y<.5?i.uv.y*(1/max(i.c.y,.0001)):(1-i.uv.y)*(1/max(i.c.z,.0001)));
 if(lerp(edge,sincol,.5)<.5||sincol<1-i.c.x)discard;return lerp(Pal(5,7),Pal(4,7),grad);
}";
    private const string WaterFallInvFrag=@"
float4 Pal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 PSMain(VO i):SV_Target{
 float2 tc=FloorUV(i.luv);float sincol=sin((-.8*_Meta0.x+_NoiseTex.Sample(_Linear,float2(tc.x*15,-1.8*_Meta0.x+tc.y*.2)).r*3)*6.2831853)*.5+.5;
 float4 lev=_LevelTex.Sample(_Point,tc+float2(0,lerp(-.013,.013,sincol)));float grad=fmod(round(lev.r*255)-1,30)/30;if(all(abs(lev.rgb-1)<.00001))grad=1;grad=pow(floor(lerp(grad,sincol,.2)*10)/10,.7);
 float edge=i.uv.x<.5?i.uv.x*10:(1-i.uv.x)*10;edge=min(edge,i.uv.y<.5?i.uv.y*(1/max(i.c.y,.0001)):(1-i.uv.y)*(1/max(i.c.z,.0001)));
 if(lerp(edge,sincol,.5)<.5||sincol<1-i.c.x)discard;return lerp(Pal(5,7),Pal(4,7),grad);
}";
    private const string WhirlpoolFrag=@"
#define PI 3.1415926
float WV(float th,float tilt,float y){float time=_Meta0.x*4;float t=_NoiseTex.Sample(_Linear,float2(2,-1)*(th+time*8*tilt)/PI*.5+float2(-1,2)*tilt*(y*saturate(y*4)+time)).r;return saturate(pow(1-abs(t*2-lerp(1.4,1.7,y)),2));}
float4 PSMain(VO i):SV_Target{float t=(i.uv.x*2-1)*(1.5-i.uv.y*.5);if(abs(t)>1)discard;float th=acos(t),front=WV(th,i.c.r,i.uv.y),back=WV(-th,i.c.r,i.uv.y);float threshold=lerp(1,lerp(.5,1,pow(i.uv.y,.75)),i.c.a);threshold=lerp(1,threshold,saturate((i.c.g-i.uv.y)*2.5));if(abs(front)>threshold)return float4(0,1.0/255,0,1);if(abs(back)>threshold)return float4(1.0/255,1.0/255,1.0/255,1);discard;return 0;}";
    private const string WaterCurrentFrag=@"
#define PI 3.1415926
float CV(float th,float tilt,float y,float speed){float time=_Meta0.x*4;float2 uv=float2(5,-2)*(th+time*(abs(speed)+.5)*2*tilt)/PI*.5+float2(-1,4)*tilt*(y+time*speed);float t=abs(_NoiseTex.Sample(_Linear,uv).r-_NoiseTex.Sample(_Linear,uv*float2(-.2,.3)+.5).r)*2;return saturate(pow(1-abs(t*2-1.3),2));}
float4 PSMain(VO i):SV_Target{float left=.25*_NoiseTex.Sample(_Linear,float2(.2*_Meta0.x,0)+float2(.2,.25)*(i.uv.y+_Meta0.x*i.c.a*7)).r;float right=.25*_NoiseTex.Sample(_Linear,float2(0,.25)+float2(.2*_Meta0.x,0)+float2(.2,.25)*(i.uv.y+_Meta0.x*i.c.a*7)).r;float t=(i.uv.x*2-1)/(1-left-right)+(left-right);if(abs(t)>1)discard;float th=acos(t);float front=CV(th,i.c.r*.9,i.uv.y,i.c.a*1.25),back=CV(-th,i.c.r*.9,i.uv.y,i.c.a*1.25);if(abs(t*1.5)<1){float q=acos(t*1.5);front=max(CV(q,i.c.r*.75,i.uv.y,i.c.a*1.75),front);back=max(CV(-q,i.c.r*.75,i.uv.y,i.c.a*1.75),back);}float threshold=lerp(1,.75,abs(i.c.a));threshold=lerp(1,threshold,saturate((i.c.g-i.uv.y)*2.5));if(abs(front)>threshold)return float4(0,1.0/255,0,1);if(abs(back)>threshold)return float4(1.0/255,1.0/255,1.0/255,1);discard;return 0;}";

    // Futile/WaterSurface.shader semantic port. _AuxTex3 is the live _SlopedTerrainMask produced
    // by TerrainCurveMaskSource. WaterSurface uses TerrainAndLevelDepthUnclamped exactly: baked
    // LevelTex and placed TerrainCurve depth participate in the same cutoff.
    private const string WaterSurfaceFrag=@"
bool InAir(float2 p,float4 a){return a.z>a.x&&p.x>a.x&&p.y>a.y&&p.x<a.z&&p.y<a.w;}
float PulseW(float pos,float width,float x){return smoothstep(1-width,1,1-abs(x-pos));}
float TerrainCurveDepth01(float2 guv){float4 t=_AuxTex3.Sample(_Point,guv);return round((2-t.r*3)*30.0)/30.0;}
float TerrainAndLevelUnclamped01(float2 tc,float2 guv){float4 l=_LevelTex.Sample(_Point,tc);float td=TerrainCurveDepth01(guv);if(all(abs(l.rgb-1)<.00001))return td;float ld=fmod(round(l.r*255)-1,30.0)/30.0;return min(ld,td);}
float Magma(float2 tc,float y){
 float2 mc0=float2(tc.x*4,y)+float2(0,_Meta0.x*.2)+float2(.333,.777);
 float2 mc1=float2(tc.x*4,y)-float2(0,_Meta0.x*.2)+float2(.333,.666);
 float2 mc2=float2(tc.x*4,y)+float2(_Meta0.x*.2,0)+float2(.2,.4);
 float2 mc3=float2(tc.x*4,y)-float2(_Meta0.x*.2,0);
 float2 mc4=float2(tc.x*4,y*.5);
 float4 n=float4(_NoiseTex.Sample(_Linear,mc0).r,_NoiseTex.Sample(_Linear,mc1).r,_NoiseTex.Sample(_Linear,mc2).r,_NoiseTex.Sample(_Linear,mc3).r);
 float n2=_AuxTex2.Sample(_Linear,mc4).r;float mm=(n.x-n.y+n.z-n.w)*.5+.5;
 return 1-(mm-PulseW(.5,.05,mm+(n2*2-1)*mm*.31));
}
float4 PSMain(VO i):SV_Target{
 if(i.c.a==1&&(InAir(i.guv,_Air0)||InAir(i.guv,_Air1)||InAir(i.guv,_Air2)||InAir(i.guv,_Air3)||InAir(i.guv,_Air4)||InAir(i.guv,_Air5)||InAir(i.guv,_Air6)||InAir(i.guv,_Air7)))discard;
 float waterDepth=_Meta0.w;float2 tc=TexelUV(i.luv);
 float edge=i.uv.y+lerp(.02,-.075,1-waterDepth*31);
 // WaterSlush.shader + HR keyword (LavaSurface): white LevelTex pixels skip the
 // terrain-depth rejection entirely. Non-HR WaterSurface keeps TerrainAndLevelDepthUnclamped.
 if(_Meta1.y>.5){
  float4 lev=_LevelTex.Sample(_Point,tc);
  if(!all(abs(lev.rgb-1)<.00001)){float raw=fmod(round(lev.r*255)-1,30.0)/30.0;if(raw<edge)discard;}
  if(edge>6.0/30.0){float4 g=_GrabTexture.Sample(_Point,i.guv);if(g.r>1.0/255.0||g.g!=0||g.b!=0)discard;}
  float m=Magma(tc,i.uv.y);return float4((i.c.rgb+float3(.5,0,0))*m,i.c.a);
 }
 float depth=TerrainAndLevelUnclamped01(tc,i.guv);if(depth<edge)discard;
 if(edge>6.0/30.0){float4 g=_GrabTexture.Sample(_Point,i.guv);if(g.r>1.0/255.0||g.g!=0||g.b!=0)discard;}
 return float4(i.c.rgb,1);
}";


    // Futile/DeepWater.shader semantic port. _AuxTex3 carries the live _SlopedTerrainMask so
    // the final cutoff uses TerrainAndLevelDepth, not baked LevelTex alone.
    private const string DeepWaterFrag=@"
bool DWInAir(float2 p,float4 a){return a.z>a.x&&p.x>a.x&&p.y>a.y&&p.x<a.z&&p.y<a.w;}
float4 DWPal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float DWPulse(float pos,float width,float x){return smoothstep(1-width,1,1-abs(x-pos));}
float DWTerrainAndLevelDepth(float2 tc,float2 guv){float4 l=_LevelTex.Sample(_Point,tc);int red=(int)round(l.r*255);if(red>90)red-=90;float ld=fmod(red-1,30.0);if(all(abs(l.rgb-1)<.00001))ld=30;float td=round((2-_AuxTex3.Sample(_Point,guv).r*3)*30.0);return min(ld,td);}
float4 PSMain(VO i):SV_Target{
 if(i.c.a==1&&(DWInAir(i.guv,_Air0)||DWInAir(i.guv,_Air1)||DWInAir(i.guv,_Air2)||DWInAir(i.guv,_Air3)||DWInAir(i.guv,_Air4)||DWInAir(i.guv,_Air5)||DWInAir(i.guv,_Air6)||DWInAir(i.guv,_Air7)))discard;
 float2 tc=TexelUV(i.luv);
 float rb=sin((_Meta0.x+_NoiseTex.Sample(_Linear,tc*1.2).r*3)*6.2831853)*.5+.5;
 float2 distortion=float2(lerp(-.002,.002,rb)*lerp(1,20,pow(saturate(i.uv.x),200)),-.02*pow(saturate(i.uv.x),8));
 distortion=floor(distortion*_Meta0.yz)/max(_Meta0.yz,float2(1,1));
 float2 ltc=TexelUV(tc+distortion);
 float4 lev=_LevelTex.Sample(_Point,ltc);
 float grad=fmod(round(lev.r*255)-1,30.0)/30.0;
 float2 gp=TexelUV(i.guv+float2(distortion.x,-distortion.y));
 float4 grab=_GrabTexture.Sample(_Point,gp);
 float noisemix=0,garbagemask=0;
 if(_Meta1.x>.5){
   float creaturemask=step(max(max(grab.r,grab.g),grab.b),.0039);
   float2 data0=tc*float2(6,5)+float2(0,_Meta0.x*.5);
   float2 data1=-tc*float2(9,7.5)+float2(0,_Meta0.x*.25);
   float2 data2=tc*float2(1.5,1.25)+float2(_Meta0.x*.25,0);
   float2 data3=-tc*float2(1.2,1)+float2(_Meta0.x*.25,0);
   float n1=_NoiseTex.Sample(_Linear,data0+distortion).r,n2=_NoiseTex.Sample(_Linear,data1).r,n3=_NoiseTex.Sample(_Linear,data2).r,n4=_NoiseTex.Sample(_Linear,data3).r;
   noisemix=(n1-n2-n3-n4+1)*.25;
   garbagemask=saturate(DWPulse(.4,DWPulse(1,.4,i.uv.y),n2*n4-n1*n3)*DWPulse(1,.3,i.uv.y));
   float ease=(grad-1)*(grad-1)*(grad-1)+1;
   grad=grad-noisemix*creaturemask*ease+garbagemask*.3*creaturemask;
 }
 float aspect=_Meta0.y/max(_Meta0.z,1.0);
 float plr=saturate(length(float2(i.guv.x*aspect,i.guv.y))*21.0);
 plr=saturate(plr+pow(1-grad,3));
 if(all(abs(lev.rgb-1)<.00001))grad=1;
 if(abs(grab.r)<.00001&&abs(grab.g-2.0/255.0)<.00001&&abs(grab.b)<.00001)grad=1;
 else if(grad>6.0/30.0){
   if(grab.r>1.0/255.0||grab.g!=0||grab.b!=0){
     if(abs(grab.r)<.00001&&abs(grab.g-1.0/255.0)<.00001&&abs(grab.b)<.00001){grad=1;grab=0;}
     else{grad=6.0/30.0;grab*=lerp(DWPal(5,7),float4(1,1,1,1),.75);plr=1;}
   }
 }else grab=float4(0,0,0,1);
 float waterDepth=_Meta0.w;
 if(DWTerrainAndLevelDepth(tc,i.guv)<waterDepth*31.0)discard;
 grad=pow(max(grad,0.00001),clamp(1-pow(saturate(i.uv.y),10),.5,1))*saturate(i.uv.y);
 float w=(_Meta0.x*6)+_NoiseTex.Sample(_Linear,float2((grad/10)+lerp(tc.x,.5,grad/3)*2.1+distortion.x,(_Meta0.x*.1)+(grad/5)+lerp(tc.y,.5,grad/3)*2.1+distortion.y)).r*7;
 float c=sin(w*6.2831853)*.5+.5;
 w=(_Meta0.x*2.7)+_NoiseTex.Sample(_Linear,float2((grad/7)+lerp(tc.x,.5,grad/5)*1.3+distortion.x,(_Meta0.x*-.21)+(grad/8)+lerp(tc.y,.5,grad/6)*1.3+distortion.y)).r*6.33;
 float c2=sin(w*6.2831853)*.5+.5;
 c=pow(max(c,c2),47);
 if(c>=.8)grad=min(grad+.1*(1-abs(.5-grad)*2)*saturate(i.uv.y),1);
 plr=pow(saturate(plr),3);
 grad=lerp(grad,pow(max(grad,.00001),lerp(.2,1,plr)),i.c.z);
 float4 pal1=DWPal(5,7),pal2=DWPal(4,7);
 float4 col=lerp(pal1,pal2,grad);
 if(grab.r>1.0/255.0||grab.g!=0||grab.b!=0){
   if(_Meta1.x>.5)return lerp(pal1,pal2,grad+DWPulse(.7,.3,1-noisemix)+garbagemask*.2);
   return lerp(col,grab,pow(saturate((i.uv.y-.9)*10),3));
 }
 return col;
}";

    // SplashWater/WaterSplash.shader semantic port. Vertex B selects the Water (0) or
    // GrabShaders (1) pass; vertex alpha is 0.5*life exactly as Splash.DrawSprites.
    private const string WaterSplashFrag=@"
float4 Pal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 PSMain(VO i):SV_Target{
 float waterLevel=_Meta1.x;float waterProx=1-saturate((i.luv.y-((1-waterLevel)-.14))*5);
 float dist=lerp(saturate(distance(i.uv,float2(.5,.5))*2),pow(abs(i.uv.x-.5)*2,.7-i.c.w*.4),i.c.y);
 float2 tc=TexelUV(i.luv);float dstr=(sin((_Meta0.x+_NoiseTex.Sample(_Linear,tc*1.2).r*3)*6.2831853)*.5+.5);float2 du=float2(lerp(-.002,.002,dstr)*(1-dist),lerp(-.002,.002,dstr)*(1-dist));du=floor(du*_Meta0.yz)/max(_Meta0.yz,float2(1,1));tc=TexelUV(tc+du);
 float h=.5+sin((18.5*_Meta0.x+_NoiseTex.Sample(_Linear,float2(tc.x*18.2,_Meta0.x*2.4+tc.y*12.2)).r*3)*3.14159265)*.5;h*=_NoiseTex.Sample(_Linear,i.uv-_Meta0.x*23*i.c.x).r;h=max(0,lerp(h,1,i.c.w*(1-i.c.z))-dist);
 float4 lev=_LevelTex.Sample(_Point,tc);float dp=fmod(round(lev.r*255)-1,30)/30.0;if(all(abs(lev.rgb-1)<.00001))dp=1;float4 grab=_GrabTexture.Sample(_Point,TexelUV(i.guv+float2(du.x,-du.y)));
 if(dp>6.0/30.0){if(abs(grab.r)<.00001&&abs(grab.g-1.0/255.0)<.00001&&abs(grab.b)<.00001){dp=1;grab=Pal(4,7);}else if(grab.r>1.0/255.0||grab.g!=0||grab.b!=0)dp=6.0/30.0;}
 h*=i.c.w;if(i.c.z>.5)h-=.05;if(h<lerp(.05,.01,i.c.w))discard;float4 col=lerp(Pal(5,7),Pal(4,7),dp);col=lerp(col,Pal(0,7),(1-i.c.w)*.5*dp*(1-waterProx));if(i.c.z>.5)col=lerp(col,1,(.3+.2*pow(.5+sin(_Meta0.x*25+(tc.x-tc.y*2)/3)*.5,7)+.5*dp)*(1-waterProx));if(dp>=6.0/30.0&&(grab.r>1.0/255.0||grab.g!=0||grab.b!=0))col=lerp(col,grab,lerp(1,.5,waterProx));return float4(col.rgb,1);
}";

    // Futile/FireSmoke.shader semantic port used by Creature.cs LethalWater's
    // Explosion.ExplosionSmoke. _Meta1 is the source FSprite _spriteRect in normalized
    // camera space; _AuxTex2 is Rain World's _NoiseTex2.
    private const string FireSmokeFrag=@"
float4 PSMain(VO i):SV_Target{
 float2 tc=float2(floor(i.luv.x*_Meta0.y)/_Meta0.y,floor(i.luv.y*_Meta0.z-_Meta0.x*153.2)/_Meta0.z);
 float2 den=max(abs(_Meta1.zw-_Meta1.xy),float2(.000001,.000001));tc=(tc-_Meta1.xy)/den;tc.y+=.04;
 float dist=saturate(1-distance(i.uv,float2(.5,.5))*2);
 float h=sin((1.77*_Meta0.x+_NoiseTex.Sample(_Linear,float2(tc.x*5.2,_Meta0.x*.1+tc.y*2.6)).r*3)*6.2831853)*.5+.5;
 h*=sin((3.5*_Meta0.x+_NoiseTex.Sample(_Linear,float2(tc.x*12.2,_Meta0.x*.25+tc.y*6.6)).r*3)*6.2831853)*.5+.5;
 h*=.5+.5*sin((_NoiseTex.Sample(_Linear,i.uv).r+_Meta0.x)*6.28*3);
 h=lerp(h*dist,lerp(h,1,lerp(.3,.8,i.c.w)),dist);
 h-=_AuxTex2.Sample(_Linear,float2(tc.x*15.2,_Meta0.x*.1+tc.y*7.6)).r*lerp(.7,.3,i.c.w);
 if(h*i.c.w<.35)discard;return float4(i.c.rgb,1);
}";

    // Futile/SmokeTrail.shader semantic port for Smoke.Smolder.SmolderSegment. _Meta1 is
    // ShaderFix's normalized _spriteRect and _AuxTex2 is Rain World's _NoiseTex2.
    private const string SmokeTrailFrag=@"
float4 PSMain(VO i):SV_Target{
 float2 tc=float2(floor(i.luv.x*_Meta0.y)/_Meta0.y,floor(i.luv.y*_Meta0.z-_Meta0.x*153.2)/_Meta0.z);
 float2 den=max(abs(_Meta1.zw-_Meta1.xy),float2(.000001,.000001));tc=(tc-_Meta1.xy)/den;
 float h=1;h-=_AuxTex2.Sample(_Linear,float2(tc.x*15.2,_Meta0.x*.1+tc.y*7.6)).r*(1-i.c.w*.7);
 h-=_AuxTex2.Sample(_Linear,i.uv).g*.2;h*=1-abs(.5-i.uv.x)*2;
 if(h<.5+.5*pow(round(1-i.c.w),20))discard;return float4(i.c.rgb,1);
}";

    private const string GeyserFrag=@"
float4 Pal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float GDepth(float2 uv,float2 px){float2 tc=FloorUV(uv+px/max(_Meta0.yz,float2(1,1)));float4 l=_LevelTex.Sample(_Point,tc);float g=fmod(round(l.r*255)-1,30)/30;if(all(abs(l.rgb-1)<.00001))g=1;return g;}
float4 PSMain(VO i):SV_Target{float t=1-i.c.a,life=i.c.a;float2 uv=i.uv;uv.x-=.5;uv.x*=lerp(1.5+.5*life,1,pow(uv.y,.5));uv.y=pow(uv.y,1.3);float noise=_NoiseTex.Sample(_Linear,uv*float2(1,i.c.r)+float2(0,life*life)+i.c.gb).r;float threshold=pow(t,1.5);float2 fd=abs(uv/float2(.5,.75)-float2(0,.25));threshold=lerp(threshold,1,pow(fd.x,3)+pow(fd.y,3));float depth=sqrt(max(0,noise-threshold));float2 warp=float2(ddx(depth),ddy(depth))*-100;if(noise<=threshold)discard;float grad=GDepth(i.luv,warp)*.75+(1-depth)*.25;return lerp(Pal(5,7),Pal(4,7),grad);}";

    private void InitWaterRuntime(OutputDescription output)
    {
        waterFallPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+WaterFallFrag,"PSMain","ps_5_0"),"PSMain"));
        waterFallInvPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+WaterFallInvFrag,"PSMain","ps_5_0"),"PSMain"));
        whirlpoolPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+WhirlpoolFrag,"PSMain","ps_5_0"),"PSMain"));
        waterCurrentPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+WaterCurrentFrag,"PSMain","ps_5_0"),"PSMain"));
        geyserPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+GeyserFrag,"PSMain","ps_5_0"),"PSMain"));
        waterSurfacePs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+WaterSurfaceFrag,"PSMain","ps_5_0"),"PSMain"));
        deepWaterPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+DeepWaterFrag,"PSMain","ps_5_0"),"PSMain"));
        waterSplashPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+WaterSplashFrag,"PSMain","ps_5_0"),"PSMain"));
        fireSmokePs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+FireSmokeFrag,"PSMain","ps_5_0"),"PSMain"));
        smokeTrailPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+SmokeTrailFrag,"PSMain","ps_5_0"),"PSMain"));
        var vl=new VertexLayoutDescription(new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        Pipeline Make(Shader ps,BlendStateDescription blend){var pd=new GraphicsPipelineDescription{BlendState=blend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{cbFxLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{cbFxVs,ps}),Outputs=output};return f.CreateGraphicsPipeline(ref pd);}
        waterFallPipe=Make(waterFallPs,BlendStateDescription.SingleAlphaBlend);waterFallInvPipe=Make(waterFallInvPs,BlendStateDescription.SingleAlphaBlend);whirlpoolPipe=Make(whirlpoolPs,BlendStateDescription.SingleAlphaBlend);waterCurrentPipe=Make(waterCurrentPs,BlendStateDescription.SingleAlphaBlend);
        var geyserBlend=new BlendStateDescription(RgbaFloat.Black,new BlendAttachmentDescription(true,BlendFactor.One,BlendFactor.InverseSourceAlpha,BlendFunction.Add,BlendFactor.One,BlendFactor.InverseSourceAlpha,BlendFunction.Add));
        geyserPipe=Make(geyserPs,geyserBlend);
        waterSurfacePipe=Make(waterSurfacePs,BlendStateDescription.SingleAlphaBlend);deepWaterPipe=Make(deepWaterPs,BlendStateDescription.SingleAlphaBlend);waterSplashPipe=Make(waterSplashPs,BlendStateDescription.SingleAlphaBlend);fireSmokePipe=Make(fireSmokePs,BlendStateDescription.SingleAlphaBlend);smokeTrailPipe=Make(smokeTrailPs,BlendStateDescription.SingleAlphaBlend);
    }
    private void DisposeWaterRuntime(){waterFalls.Clear();geometryWaterFallStates.Clear();geometryWaterFallObjects.Clear();geometryWaterFallDocument=null;geometryWaterFallRevision=int.MinValue;waterDrains.Clear();waterCurrents.Clear();waterGeysers.Clear();try{waterFallPipe?.Dispose();}catch{}try{waterFallInvPipe?.Dispose();}catch{}try{whirlpoolPipe?.Dispose();}catch{}try{waterCurrentPipe?.Dispose();}catch{}try{geyserPipe?.Dispose();}catch{}try{waterSurfacePipe?.Dispose();}catch{}try{deepWaterPipe?.Dispose();}catch{}try{waterSplashPipe?.Dispose();}catch{}try{fireSmokePipe?.Dispose();}catch{}try{smokeTrailPipe?.Dispose();}catch{}try{waterFallPs?.Dispose();}catch{}try{waterFallInvPs?.Dispose();}catch{}try{whirlpoolPs?.Dispose();}catch{}try{waterCurrentPs?.Dispose();}catch{}try{geyserPs?.Dispose();}catch{}try{waterSurfacePs?.Dispose();}catch{}try{deepWaterPs?.Dispose();}catch{}try{waterSplashPs?.Dispose();}catch{}try{fireSmokePs?.Dispose();}catch{}try{smokeTrailPs?.Dispose();}catch{}}
    internal void SetEditorContentRevision(int revision)=>editorContentRevision=revision;

    private static long GeometryWaterFallKey(int x,int y)=>((long)x<<32)|(uint)y;
    private IReadOnlyList<IntegratedDevToolsState.ObjectInstance> GeometryWaterFalls(LevelDocument doc)
    {
        if(doc==null)return Array.Empty<IntegratedDevToolsState.ObjectInstance>();
        if(ReferenceEquals(geometryWaterFallDocument,doc)&&geometryWaterFallRevision==editorContentRevision)return geometryWaterFallObjects;

        geometryWaterFallStates.Clear();
        geometryWaterFallObjects.Clear();
        geometryWaterFallDocument=doc;
        geometryWaterFallRevision=editorContentRevision;

        int rw=Math.Max(0,RainWorldRoomSpace.RuntimeWidth(doc)),rh=Math.Max(0,RainWorldRoomSpace.RuntimeHeight(doc));
        if(rw==0||rh==0)return geometryWaterFallObjects;

        // Room.Loaded() builds WaterFall objects from geometry marker 8. REX stores that authored
        // marker as feature id 18. Reproduce the source grouping exactly: choose a marker with no
        // marker to its left or above, pair a second row below when present (flow=1), then consume
        // the contiguous horizontal run. This work is revision-cached and never runs because of pan/zoom.
        var markers=new HashSet<long>();
        for(int y=0;y<rh;y++)for(int x=0;x<rw;x++)
        {
            var f=RainWorldRoomSpace.RuntimeFeaturesAt(doc,x,y);
            if(f!=null&&f.Contains(18))markers.Add(GeometryWaterFallKey(x,y));
        }
        while(markers.Count>0)
        {
            long chosen=markers.First();int sx=(int)(chosen>>32),sy=(int)chosen;
            foreach(long k in markers)
            {
                int x=(int)(k>>32),y=(int)k;
                if(!markers.Contains(GeometryWaterFallKey(x-1,y))&&!markers.Contains(GeometryWaterFallKey(x,y+1))){sx=x;sy=y;break;}
            }
            bool doubled=markers.Contains(GeometryWaterFallKey(sx,sy-1));
            int width=0;
            for(int x=sx;x<rw&&markers.Contains(GeometryWaterFallKey(x,sy))&&markers.Contains(GeometryWaterFallKey(x,sy-1))==doubled;x++)
            {
                width++;markers.Remove(GeometryWaterFallKey(x,sy));
                if(doubled)markers.Remove(GeometryWaterFallKey(x,sy-1));
            }
            if(width<=0){markers.Remove(chosen);continue;}
            float flow=doubled?1f:.5f;
            geometryWaterFallObjects.Add(new IntegratedDevToolsState.ObjectInstance
            {
                Type="FluxWaterfall",
                Pos=new Vector2(sx*20f,sy*20f+20f),
                RawData=width.ToString(CultureInfo.InvariantCulture)+"~"+flow.ToString(CultureInfo.InvariantCulture)+"~S~0~0",
                DataClass="Room.Tile.WaterFall",
                Representation="Geometry Waterfall"
            });
        }
        return geometryWaterFallObjects;
    }

    private static bool IsWaterRuntimeType(string t)=>t!=null&&(t.Equals("FluxWaterfall",StringComparison.OrdinalIgnoreCase)||t.Equals("FluxDrain",StringComparison.OrdinalIgnoreCase)||t.Equals("Geyser",StringComparison.OrdinalIgnoreCase)||t.Equals("WaterCurrent",StringComparison.OrdinalIgnoreCase));
    private void WaterAtlasNamesForType(string t,HashSet<string> wanted){if(t!=null&&(t.Equals("FluxWaterfall",StringComparison.OrdinalIgnoreCase)||t.Equals("Geyser",StringComparison.OrdinalIgnoreCase)))wanted.Add("LizardBubble5");}

    private bool PreparePreLevelWater(IntegratedDevToolsState state)
    {
        if(state?.Objects==null)return false;
        // This cleanup is membership-only. It used to rebuild a HashSet and sweep four dictionaries
        // once PER CAMERA, PER FRAME. DevTools Touch() already revisions membership edits, so do the
        // exact same cleanup only when the authored object set changes.
        if(ReferenceEquals(waterPreparedState,state)&&waterPreparedRevision==state.Revision)return true;
        var live=new HashSet<IntegratedDevToolsState.ObjectInstance>();
        void AddType(string type){var list=IntegratedDevToolsRuntime.GetObjects(type);for(int i=0;i<list.Count;i++)if(list[i]!=null)live.Add(list[i]);}
        AddType("FluxWaterfall");AddType("FluxDrain");AddType("Geyser");AddType("WaterCurrent");
        foreach(var k in waterFalls.Keys.Where(k=>!live.Contains(k)).ToArray())waterFalls.Remove(k);
        foreach(var k in waterDrains.Keys.Where(k=>!live.Contains(k)).ToArray())waterDrains.Remove(k);
        foreach(var k in waterCurrents.Keys.Where(k=>!live.Contains(k)).ToArray())waterCurrents.Remove(k);
        foreach(var k in waterGeysers.Keys.Where(k=>!live.Contains(k)).ToArray())waterGeysers.Remove(k);
        waterPreparedState=state;waterPreparedRevision=state.Revision;
        return true;
    }

    // RoomCamera container 2: Background. Keep this separate from Midground so effect-owned
    // DustPuff/SandPuff children can be inserted at their real container boundary.
    public bool RenderPreLevelWaterBackground(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,RuntimeAtmosphereLayer atmosphere,float camX,float camY,int W,int H,byte[] pal)
    {
        if(cl==null||doc==null||atmosphere==null||!PreparePreLevelWater(state))return false;bool any=false;
        var geometryFalls=GeometryWaterFalls(doc);for(int i=0;i<geometryFalls.Count;i++){var o=geometryFalls[i];RenderFluxWaterfall(cl,doc,o,atmosphere,camX,camY,W,H,pal);any=true;}
        var falls=IntegratedDevToolsRuntime.GetObjects("FluxWaterfall");for(int i=0;i<falls.Count;i++){var o=falls[i];if(PreviewObjectVisible(o)){RenderFluxWaterfall(cl,doc,o,atmosphere,camX,camY,W,H,pal);any=true;}}
        var geysers=IntegratedDevToolsRuntime.GetObjects("Geyser");for(int i=0;i<geysers.Count;i++){var o=geysers[i];if(PreviewObjectVisible(o)){RenderGeyser(cl,doc,o,atmosphere,camX,camY,W,H,pal);any=true;}}
        return any;
    }

    // RoomCamera container 3: Midground. SaltFlakeStalks are created by the SaltFlakes RoomEffect
    // before the placed-object loop creates FluxDrain/WaterCurrent, so the caller runs Salt first
    // and this method second to preserve FContainer child order.
    public bool RenderPreLevelWaterMidgroundLayer(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,RuntimeAtmosphereLayer atmosphere,float camX,float camY,int W,int H,byte[] pal)
    {
        if(cl==null||doc==null||atmosphere==null||!PreparePreLevelWater(state))return false;bool any=false;
        var drains=IntegratedDevToolsRuntime.GetObjects("FluxDrain");for(int i=0;i<drains.Count;i++){var o=drains[i];if(PreviewObjectVisible(o)){RenderFluxDrain(cl,doc,state,o,atmosphere,camX,camY,W,H,pal);any=true;}}
        var currents=IntegratedDevToolsRuntime.GetObjects("WaterCurrent");for(int i=0;i<currents.Count;i++){var o=currents[i];if(PreviewObjectVisible(o)){RenderWaterCurrent(cl,doc,state,o,atmosphere,camX,camY,W,H);any=true;}}
        any|=RenderPreLevelWaterMidgroundParticles(cl,doc,state,atmosphere,camX,camY,W,H,pal);
        return any;
    }

    // Compatibility wrapper for any older call site: explicit container order.
    public bool RenderPreLevelWater(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,RuntimeAtmosphereLayer atmosphere,float camX,float camY,int W,int H,byte[] pal)
        =>RenderPreLevelWaterBackground(cl,doc,state,atmosphere,camX,camY,W,H,pal)|RenderPreLevelWaterMidgroundLayer(cl,doc,state,atmosphere,camX,camY,W,H,pal);


    private readonly struct BrineWallLight
    {
        public readonly Vector2 Pos,Right,Up,One;public readonly float Value;public readonly bool Flat;
        public BrineWallLight(Vector2 p,Vector2 r,Vector2 u,Vector2 o,float v,bool f){Pos=p;Right=r;Up=u;One=o;Value=v;Flat=f;}
    }
    private bool RenderToxicBrineSurfaceLights(CommandList cl,LevelDocument doc,RuntimeAtmosphereLayer atm,float cx,float cy,int W,int H,byte[] pal)
    {
        float brightness=WClamp01(IntegratedDevToolsRuntime.Amount("Toxic Brine Water"));if(brightness<=0||atm?.Water==null)return false;
        int tw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),th=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc)),wy=doc.HasWater?doc.WaterLevel:-10;
        bool Solid(int x,int y){x=Math.Clamp(x,0,tw-1);y=Math.Clamp(y,0,th-1);return RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y)==1;}
        Vector2 Mid(int x,int y)=>new(x*20f+10f,y*20f+10f);
        bool Check(int x){int num=0;for(int k=0;k<3;k++)if(Solid(x+k,wy))num++;return num<3;}
        (int x,int y)? start=null,end=null,roomStart=null,roomEnd=null;var lights=new List<BrineWallLight>();
        int tileX=0;
        while(tileX<=tw)
        {
            bool flag=Check(tileX);
            if(tileX==0&&!Solid(tileX,wy)){start=(tileX-20,wy);end=(tileX,wy);}
            else if(tileX==tw&&!Solid(tileX,wy)){start=(tileX,wy);end=(tileX+20,wy);}
            else if(!start.HasValue){if(flag)start=(tileX+2,wy);}
            else if(!flag)end=(tileX-1,wy);
            tileX++;
            if(start.HasValue&&end.HasValue)
            {
                var a=start.Value;var b=end.Value;if(!roomStart.HasValue)roomStart=a;roomEnd=b;start=null;end=null;
                Vector2 v1=Mid(a.x,a.y-4),v2=Mid(b.x,b.y-4),span=v2-v1;
                lights.Add(new BrineWallLight(v1,span,new Vector2(-100,600),span+new Vector2(100,600),.25f*brightness,false));
                lights.Add(new BrineWallLight(v1+new Vector2(-80,-96),span+new Vector2(160,0),new Vector2(-100,480),span+new Vector2(100,480),.25f*brightness,true));
            }
        }
        if(lights.Count>0)
        {
            Vector2 v1=Mid(tileX,wy),v2=Vector2.Zero,v3=new(tw*20f,0);
            if(roomStart.HasValue)v2=Mid(roomStart.Value.x,roomStart.Value.y);
            if(roomEnd.HasValue)v3=Mid(roomEnd.Value.x,roomEnd.Value.y)-v2;
            float num=200f+Math.Clamp(v3.X/3f,0f,300f);
            lights.Add(new BrineWallLight(new Vector2(v2.X-200,v1.Y-40),new Vector2(v3.X+400,0),new Vector2(0,150),new Vector2(v3.X+400,150),.5f*brightness,false));
            lights.Add(new BrineWallLight(new Vector2(-num+v2.X,v1.Y-150),new Vector2(v3.X+num*2,0),new Vector2(num*.5f,450),new Vector2(v3.X+num*1.5f,450),.75f*brightness,true));
        }
        foreach(var l in lights)RenderRuntimeWallLight(cl,l.Pos,l.Up,l.Right,l.One,l.Value,l.Flat,"WaterColor1",cx,cy,W,H,pal,atm);
        if(lights.Count>0)RuntimeObjectLog.WriteOnce("RENDER","Toxic Brine Water","WaterSurfaceLightSpawner","WallLight","0.3.300 exact 3-tile waterline scanner + open-water/whole-room WallLightData; WaterColor1 palette; flat lights enabled");
        return lights.Count>0;
    }

    private WFallState FallState(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm)
    {
        bool geometry=o!=null&&string.Equals(o.DataClass,"Room.Tile.WaterFall",StringComparison.Ordinal);
        var states=geometry?geometryWaterFallStates:waterFalls;
        if(!states.TryGetValue(o,out var s)){s=new WFallState{Source=o,Rng=unchecked((uint)HashCode.Combine(o.Pos.X,o.Pos.Y,FieldFloat(o,"preDelay",0),FieldFloat(o,"postDelay",0)))|1};states[o]=s;ResetFall(doc,o,s,atm);}
        int w=Math.Max(1,(int)MathF.Round(FieldFloat(o,"width",3)));int tx=(int)MathF.Floor((o.Pos.X+10)/20),ty=(int)MathF.Floor((o.Pos.Y-10)/20);if(w!=s.Width||tx!=s.TileX||ty!=s.TileY)ResetFall(doc,o,s,atm);return s;
    }
    private void ResetFall(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,WFallState s,RuntimeAtmosphereLayer atm)
    {
        s.Width=Math.Max(1,(int)MathF.Round(FieldFloat(o,"width",3)));s.TileX=(int)MathF.Floor((o.Pos.X+10)/20);s.TileY=(int)MathF.Floor((o.Pos.Y-10)/20);s.Pos=new Vector2(s.TileX*20,s.TileY*20+25);s.Flow=s.LastFlow=s.SetFlow=FieldFloat(o,"flow",.5f);s.Visual=0;s.Top[0]=s.Top[1]=s.Pos.Y;s.Top[2]=0;float strike=FallStrike(s,atm,doc);s.Bottom[0]=s.Bottom[1]=strike;s.Bottom[2]=0;if(s.Flow==0)s.Top[0]=s.Top[1]=strike;s.Bubbles.Clear();s.FreeBubbles.Clear();s.Drops.Clear();s.HitTerrainTiles.Clear();s.BubblesPerTile=atm?.WaterRuntimeActive==true?(int)Lerp(5,10,s.Flow):0;for(int i=0;i<s.BubblesPerTile*s.Width;i++)s.Bubbles.Add(new WBubble{Pos=new(-1000,1000),Last=new(-1000,1000),Life=0,LifeRate=10});
        bool inv=atm?.Water?.Inverted==true;int sy=s.TileY,ey=(int)(strike/20f);for(int x=s.TileX;x<=s.TileX+s.Width;x++){if(inv){for(int y=sy;y<ey;y++)if(RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y)==1&&RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y+1)!=1)s.HitTerrainTiles.Add((x,y));}else{for(int y=sy;y>ey;y--)if(RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y)==1&&RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y+1)!=1)s.HitTerrainTiles.Add((x,y));}}s.LastTime=ObjectRuntimeTime(o,atm);s.Carry=0;
    }
    private float FallStrike(WFallState s,RuntimeAtmosphereLayer atm,LevelDocument doc){if(atm?.WaterRuntimeActive!=true||atm.Water==null)return atm?.Water?.Inverted==true?doc.Height*20+200:-200;float mid=s.Pos.X+s.Width*10;float wl=atm.Water.MultiSurfaceFWaterLevel(new Vector2(mid,s.Pos.Y));float a=(atm.CurrentSettings?.WaveAmplitude??0)*40*1.5f;return atm.Water.Inverted?wl+a:wl-a;}
    private static float WaterFlow(bool waterfall,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm)
    {
        float flow=FieldFloat(o,"flow",.5f);
        string dyn=FieldString(o,"dynamic","D");
        if(dyn.Equals("S",StringComparison.OrdinalIgnoreCase)||dyn.Equals("false",StringComparison.OrdinalIgnoreCase)||dyn=="0")return flow;

        var c=atm?.WaterCycle;
        if(c==null)return flow;

        float? a=null,b=null;
        if(waterfall)
        {
            if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Fall)return 0;
            if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Min)a=c.TimeLeftInStage;
            else if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Rise)a=-c.TimeInStage;
            if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Rise)b=c.TimeLeftInStage;
            else if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Max)b=-c.TimeInStage;
        }
        else
        {
            if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Rise)return 0;
            if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Max)a=c.TimeLeftInStage;
            else if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Fall)a=-c.TimeInStage;
            if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Fall)b=c.TimeLeftInStage;
            else if(c.CurrentStage==RuntimeAtmosphereLayer.RuntimeWaterLevelCycle.Stage.Min)b=-c.TimeInStage;
        }

        float n=1f,pre=FieldFloat(o,"preDelay",0),post=FieldFloat(o,"postDelay",0);
        if(a.HasValue)n*=WClamp01((a.Value+pre)/-1f);
        if(b.HasValue)n*=MathF.Pow(WClamp01((b.Value+post)/2f),3);

        // Vanilla FluxWaterfall / FluxDrain fold GlobalRain.floodSpeed into the authored cycle flow.
        // Waterfall is helped by floodSpeed during active flood; drain is suppressed by it.
        float flood=Math.Max(0f,atm?.GlobalFloodSpeed??0f);
        float t=waterfall?Math.Min(n+flood,1f):Math.Max(n-flood,0f);
        return WSmoothStep(0,flow,t);
    }
    private void StepFall(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,WFallState s,RuntimeAtmosphereLayer atm)
    {
        bool inv=atm?.Water?.Inverted==true;s.LastFlow=s.Flow;s.LastVisual=s.Visual;s.SetFlow=WaterFlow(true,o,atm);float strike=FallStrike(s,atm,doc),bottom=inv?Math.Max(s.Pos.Y,strike):Math.Min(s.Pos.Y,strike);if(s.Top[0]==s.Pos.Y)s.Visual=Lerp(s.Visual,s.Flow,.1f);if(s.Top[0]==s.Pos.Y||(!inv&&s.Top[0]<=bottom)||(inv&&s.Top[0]>=bottom))s.Flow=s.SetFlow;s.Bottom[1]=s.Bottom[0];s.Bottom[0]+=s.Bottom[2];s.Bottom[2]+=inv?.9f:-.9f;if((!inv&&s.Bottom[0]<bottom)||(inv&&s.Bottom[0]>bottom)){s.Bottom[0]=bottom;s.Bottom[2]=0;}if(s.Flow==0){s.Top[1]=s.Top[0];s.Top[0]+=s.Top[2];s.Top[2]+=inv?.9f:-.9f;if((!inv&&s.Top[0]<bottom)||(inv&&s.Top[0]>bottom)){s.Top[0]=bottom;s.Top[2]=0;s.Visual=0;}}else{s.Top[0]=s.Top[1]=s.Pos.Y;s.Top[2]=0;if(s.LastFlow==0){s.Bottom[0]=s.Bottom[1]=s.Pos.Y;s.Bottom[2]=0;}}
        bool flooded=inv?strike<s.Pos.Y:strike>s.Pos.Y;bool contact=s.Flow>0&&!flooded&&(inv?s.Bottom[0]>strike-10:s.Bottom[0]<strike+10);if(contact&&atm?.Water!=null)atm.Water.WaterfallHitSurface(s.Pos+new Vector2(s.Width*10,0),s.Width*20,s.Flow);
        if(!flooded)foreach(var ht in s.HitTerrainTiles)if(WNext01(ref s.Rng)<s.Flow&&WNext01(ref s.Rng)<1f/3f){Vector2 p=new(ht.X*20+10+Lerp(-10,10,WNext01(ref s.Rng)),ht.Y*20+10+Lerp(-10,10,WNext01(ref s.Rng)));if(p.Y<s.Top[0]&&p.Y>s.Bottom[0])SpawnWaterDrop(s.Drops,p,(WDegVec(WNext01(ref s.Rng)*360)+Vector2.UnitY)*(WNext01(ref s.Rng)*7*WNext01(ref s.Rng)*s.Flow),ref s.Rng,true);}
        if(contact&&atm?.Water!=null)for(int x=s.TileX;x<s.TileX+s.Width;x++)if(WNext01(ref s.Rng)>s.Flow/2f)
        {
            // WaterFall.Update(): Bubble and WaterDrip have independent random gates after the common flow gate.
            if(WNext01(ref s.Rng)<.5f)
            {
                Vector2 bp=new(x*20+10+Lerp(-10,10,WNext01(ref s.Rng)),strike-10f);
                float ang=inv?Lerp(-20,20,WNext01(ref s.Rng)):Lerp(160,200,WNext01(ref s.Rng));
                Vector2 bv=WDegVec(ang)*(WNext01(ref s.Rng)*20f);
                s.FreeBubbles.Add(new WFreeBubble{Pos=bp,Last=bp,Vel=bv,Size=0f,LastSize=0f,FullSize=Lerp(.5f,1.5f,WNext01(ref s.Rng)),GrowthSpeed=1f/Lerp(5f,120f,WNext01(ref s.Rng)),InitPop=true});
            }
            if(WNext01(ref s.Rng)<.2f)
            {
                Vector2 p=new(x*20+10+Lerp(-10,10,WNext01(ref s.Rng)),strike);p.Y=atm.Water.DetailedWaterLevel(p)+2f;
                Vector2 v=new Vector2((p.X-(s.TileX*20+s.Width*10))*.4f/Math.Max(1,s.Width),0f)+WDegVec(Lerp(-45,45,WNext01(ref s.Rng)))*(WNext01(ref s.Rng)*10);
                SpawnWaterDrop(s.Drops,p,v,ref s.Rng,false);
            }
        }
        StepWaterDrops(doc,s.Drops,atm);
        StepFreeBubbles(doc,s.FreeBubbles,atm,ref s.Rng);
        for(int i=0;i<s.Bubbles.Count;i++){var b=s.Bubbles[i];b.Last=b.Pos;b.Pos+=b.Vel;b.Vel*=.9f;b.Vel.Y+=inv?-.2f:.2f;b.Life+=inv?1/Math.Min(-1,b.LifeRate):-1/Math.Max(1,b.LifeRate);bool escaped=atm?.Water==null||!atm.Water.PointSubmerged(b.Pos,inv?-40:0);if(b.Life<=0||escaped)ResetBubble(s,i,contact,strike,inv);else s.Bubbles[i]=b;}
        ApplyWaterfallPhysics(s,atm);
    }
    private void StepFreeBubbles(LevelDocument doc,List<WFreeBubble> list,RuntimeAtmosphereLayer atm,ref uint rng)
    {
        if(list==null)return;float visc=WClamp01(IntegratedDevToolsRuntime.Amount("WaterViscosity"));bool inv=atm?.Water?.Inverted==true;
        for(int i=list.Count-1;i>=0;i--)
        {
            var b=list[i];b.LastSize=b.Size;b.Last=b.Pos;b.Vel*=.8f;
            if(b.Trapped)
            {
                b.Vel.X+=Lerp(-.2f,.2f,WNext01(ref rng));float side=WNext01(ref rng)<.5f?-1f:1f;
                int sx=(int)MathF.Floor((b.Pos.X+20f*side)/20f),sy=(int)MathF.Floor((b.Pos.Y+10f)/20f);if(RainWorldRoomSpace.RuntimeTerrainAt(doc,sx,sy)!=1)b.Vel.X+=side;
                int tx=(int)MathF.Floor(b.Pos.X/20f),ty=(int)MathF.Floor(b.Pos.Y/20f);b.Pos.Y=ty*20f+10f+(inv?-9f:9f);
                int ux=(int)MathF.Floor(b.Pos.X/20f),uy=(int)MathF.Floor((b.Pos.Y+20f)/20f);if(RainWorldRoomSpace.RuntimeTerrainAt(doc,ux,uy)!=1)b.Trapped=false;
                b.Size-=b.GrowthSpeed;if(b.Size<=0){list.RemoveAt(i);continue;}b.Pos+=b.Vel;
            }
            else
            {
                if(b.Size==0f&&b.InitPop){b.Size=1f;b.InitPop=false;}
                Vector2 jitter=WDegVec(Lerp(-90,90,WNext01(ref rng)))*(WNext01(ref rng)*1.2f*(1-visc));b.Vel+=inv?-jitter:jitter;b.Age++;
                if(b.Age>600-570*visc){list.RemoveAt(i);continue;}Vector2 old=b.Pos;b.Pos+=b.Vel;
                int tx=(int)MathF.Floor(b.Pos.X/20),ty=(int)MathF.Floor(b.Pos.Y/20),otx=(int)MathF.Floor(old.X/20),oty=(int)MathF.Floor(old.Y/20);bool solid=RainWorldRoomSpace.RuntimeTerrainAt(doc,tx,ty)==1,oldSolid=RainWorldRoomSpace.RuntimeTerrainAt(doc,otx,oty)==1;
                if(solid)
                {
                    if(!oldSolid){if(ty==oty+1){b.Trapped=true;b.Vel.Y=0;b.Pos.Y=ty*20f-1f;}else if(tx!=otx)b.Pos.X=otx*20f+10f+(b.Pos.X<old.X?-10f:10f);}else{list.RemoveAt(i);continue;}}
            }
            if(atm?.Water!=null&&!atm.Water.PointSubmerged(b.Pos,10f)){if(b.Size==0f){list.RemoveAt(i);continue;}b.Size=0f;}
            list[i]=b;
        }
        if(list.Count>256)list.RemoveRange(0,list.Count-256);
    }

    private void ResetBubble(WFallState s,int i,bool contact,float strike,bool inv){int tile=s.TileX+(s.BubblesPerTile==0?0:i/s.BubblesPerTile);float x=tile*20+10+Lerp(-10,10,WNext01(ref s.Rng));Vector2 d=WDegVec(inv?Lerp(-20,20,WNext01(ref s.Rng)):Lerp(160,200,WNext01(ref s.Rng)));var b=s.Bubbles[i];b.Pos=new Vector2(x,strike+(inv?35:-15));if(inv)b.Pos.Y-=40;b.Vel=d*(WNext01(ref s.Rng)*Lerp(8,12,s.Flow))+WDegVec(WNext01(ref s.Rng)*360)*(WNext01(ref s.Rng)*2);b.Last=b.Pos;b.Life=1;b.LifeRate=inv?-WRangeInt(ref s.Rng,5,20):WRangeInt(ref s.Rng,5,20);if(!contact)b.Pos=b.Last=new Vector2(-1000,1000);s.Bubbles[i]=b;}
    private void ApplyWaterfallPhysics(WFallState s,RuntimeAtmosphereLayer atm){var cr=RainWorldCreatureRuntime.Active;if(cr==null||atm?.Water==null)return;float left=s.TileX*20,right=(s.TileX+s.Width)*20;foreach(var c in cr.Creatures)foreach(var ch in c.Chunks){float wl=atm.Water.DetailedWaterLevel(ch.Pos),sub=atm.Water.Submersion(ch.Pos,ch.Rad);if(ch.Pos.Y>wl-120&&ch.Pos.Y<wl+40&&sub>0){float n=MathF.Pow(WInvLerp(wl-120,wl-40,ch.Pos.Y),2)*MathF.Pow(sub,.1f)*s.Flow;if(ch.Pos.X>left&&ch.Pos.X<right)ch.Vel.Y-=n*.3f/Math.Max(.0001f,ch.Mass);for(int k=0;k<2;k++){float sign=k==0?-1:1;float edge=k==0?left:right;float e=k==0?(ch.Pos.X<left?WInvLerp(left-40,left,ch.Pos.X):WInvLerp(left+20,left,ch.Pos.X)):(ch.Pos.X>right?WInvLerp(right+40,right,ch.Pos.X):WInvLerp(right-20,right,ch.Pos.X));e*=((WInvLerp(wl-60,wl-10,ch.Pos.Y)-.5f)*2);ch.Vel.X-=n*.17f*sign*e/Math.Max(.0001f,ch.Mass);}}}}
    private void RenderFluxWaterfall(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm,float cx,float cy,int W,int H,byte[] pal)
    {
        var s=FallState(doc,o,atm);Advance(ref s.LastTime,ref s.Carry,o,atm,()=>StepFall(doc,o,s,atm));bool inv=atm?.Water?.Inverted==true;float strike=FallStrike(s,atm,doc);bool flooded=inv?strike<s.Pos.Y:strike>s.Pos.Y;if(!flooded){float ts=WClamp01((float)s.Carry);float a=inv?Lerp(s.Bottom[1],s.Bottom[0],ts):Lerp(s.Top[1],s.Top[0],ts),b=inv?Lerp(s.Top[1],s.Top[0],ts):Lerp(s.Bottom[1],s.Bottom[0],ts);float len=Math.Max(.001f,MathF.Abs(s.Pos.Y-strike)),vis=Math.Min(MathF.Abs(a-b)/len,1);float f1=inv?WInvLerp(strike,s.Pos.Y,b):WInvLerp(s.Pos.Y,strike,a),f2=inv?WInvLerp(s.Pos.Y,strike,a):WInvLerp(strike,s.Pos.Y,b);float t1=Lerp(MathF.Pow(WClamp01(f1),.2f),1,1-vis),t2=Lerp(MathF.Pow(WClamp01(f2),.2f),1,1-vis);Vector4 col=new(Lerp(s.LastVisual,s.Visual,ts),1/Lerp(100,2,t1),1/Lerp(100,2,t2),1);float y0=Math.Min(a,b),y1=Math.Max(a,b),x0=s.Pos.X,x1=x0+s.Width*20;if(inv){y0-=20f;y1-=20f;}var v=new[]{CBFV(new(x0,y1),new(0,0),col,cx,cy,W,H),CBFV(new(x1,y1),new(1,0),col,cx,cy,W,H),CBFV(new(x1,y0),new(1,1),col,cx,cy,W,H),CBFV(new(x0,y0),new(0,1),col,cx,cy,W,H)};DrawCBFx(cl,inv?waterFallInvPipe:waterFallPipe,null,v,new ushort[]{0,1,2,0,2,3},ObjectShaderTime(o,atm),W,H,CBFxGrabMode.Neutral);}
        Vector4 bubble=Lerp(PalettePixel(pal,4,7),PalettePixel(pal,5,7),.3f);for(int i=0;i<s.Bubbles.Count;i++){var b=s.Bubbles[i];if(b.Pos.X<-900)continue;float sc=MathF.Sqrt(WClamp01(b.Life));DrawFutileSprite(cl,"LizardBubble5",Vector2.Lerp(b.Last,b.Pos,WClamp01((float)s.Carry)),sc,sc,0,bubble,.5f,.5f,cx,cy,W,H);}RuntimeObjectLog.WriteOnce("RENDER","FluxWaterfall",o.DataClass,o.Representation,"0.3.178 WaterFall/FluxWaterfall exact room-space WaterFall shader noise + Futile negative-scale UV orientation + WaterLevelCycle/GlobalRain flow + surface/physics/bubbles");
    }

    private WDrainState DrainState(IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm){if(!waterDrains.TryGetValue(o,out var s)){uint r=unchecked((uint)((int)o.Pos.X+(int)o.Pos.Y+(int)(FieldFloat(o,"preDelay")*1000)+(int)(FieldFloat(o,"postDelay")*1000)))|1;s=new WDrainState{Source=o,Rng=r};s.Tilt=(WNext01(ref r)<.5?-1:1)*Lerp(.9f,1.1f,WNext01(ref r));s.Rng=r;s.LastTime=ObjectRuntimeTime(o,atm);waterDrains[o]=s;}return s;}
    private void StepDrain(LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,WDrainState s,RuntimeAtmosphereLayer atm){s.Clock++;s.LastFlow=s.Flow;s.Flow=WaterFlow(false,o,atm);foreach(var p in s.P)p.Life-=.025f;if(s.Flow<=0||atm?.Water==null)return;if(WNext01(ref s.Rng)<s.Flow)SpawnDrain(o,s,s.Clock%s.P.Length,atm);float width=Math.Max(1,FieldFloat(o,"width",3))*20,wl=atm.Water.DetailedWaterLevel(o.Pos+new Vector2(width*.5f,0)),dh=wl-o.Pos.Y;if(dh>0)atm.Water.DrainAffectSurface(o.Pos+new Vector2(width*.5f,0),width,(WClamp01(dh/10)*WInvLerp(400,200,dh)*.6f+.4f)*s.Flow);var cr=RainWorldCreatureRuntime.Active;if(cr!=null)foreach(var c in cr.Creatures)foreach(var ch in c.Chunks){Vector2 v=ch.Pos-o.Pos-new Vector2(width*.5f,0);float sub=atm.Water.Submersion(ch.Pos,ch.Rad);if(v.Y>=0&&v.Y<=250&&MathF.Abs(v.X)<=width*.5f&&sub>0){float to=.6f*sub*(.5f+.5f*s.Flow);ch.Vel.Y-=WLerpMap(v.Y,250,150,0,to);ch.Vel.X-=MathF.Sign(v.X)*.1f*to;}}}
    private void SpawnDrain(IntegratedDevToolsState.ObjectInstance o,WDrainState s,int i,RuntimeAtmosphereLayer atm){float width=Math.Max(1,FieldFloat(o,"width",3))*20;var p=s.P[i];p.End=o.Pos+new Vector2(WNext01(ref s.Rng)*width,WNext01(ref s.Rng)*10-5);p.Start=p.End+new Vector2(0,Lerp(30,130,WNext01(ref s.Rng)));p.Curl=WDegVec(WNext01(ref s.Rng)*360)*(WNext01(ref s.Rng)*10);p.MaxLife=Lerp(.3f,.5f,WNext01(ref s.Rng));p.Life=atm.Water.PointSubmerged(p.Start)?p.MaxLife:0;}
    private void RenderFluxDrain(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm,float cx,float cy,int W,int H,byte[] pal){var s=DrainState(o,atm);Advance(ref s.LastTime,ref s.Carry,o,atm,()=>StepDrain(doc,state,o,s,atm));float ts=WClamp01((float)s.Carry),width=Math.Max(1,FieldFloat(o,"width",3))*20,a=-1000;if(atm?.Water!=null){a=atm.Water.DetailedWaterLevel(o.Pos);for(int i=0;i<=10;i++)a=Math.Min(a,atm.Water.DetailedWaterLevel(o.Pos+Vector2.UnitX*(width*i/10f)));}Vector4 col=new(s.Tilt,(a-o.Pos.Y)/200,0,Lerp(s.LastFlow,s.Flow,ts));var q=new[]{o.Pos+new Vector2(width+10,200),o.Pos+new Vector2(-10,200),o.Pos+new Vector2(-10,0),o.Pos+new Vector2(width+10,0)};var uv=new[]{new Vector2(1,1),new Vector2(0,1),new Vector2(0,0),new Vector2(1,0)};var vv=new CBFxVertex[4];for(int i=0;i<4;i++)vv[i]=CBFV(q[i],uv[i],col,cx,cy,W,H);DrawCBFx(cl,whirlpoolPipe,null,vv,new ushort[]{0,1,2,0,2,3},ObjectShaderTime(o,atm),W,H,CBFxGrabMode.Neutral);Vector4 black=PalettePixel(pal,2,7);for(int i=0;i<s.P.Length;i++){var p=s.P[i];float t1=MathF.Sqrt(WClamp01((p.Life-ts/40)/Math.Max(.001f,p.MaxLife))),t2=MathF.Sqrt(WClamp01((p.Life-ts/40+.05f)/Math.Max(.001f,p.MaxLife)));if(t1<=0&&t2<=0)continue;Vector2 p1=Vector2.Lerp(p.End,p.Start,t1)+(1-t1)*4*t1*p.Curl,p2=Vector2.Lerp(p.End,p.Start,t2)+(1-t2)*4*t2*p.Curl;if(atm?.Water!=null&&(!atm.Water.PointSubmerged(p1)||!atm.Water.PointSubmerged(p2)))continue;Vector4 pc=i%20==0?new Vector4(0,1f/255,0,1):black;DrawWorldLine(cl,p1,p2,1,pc,cx,cy,W,H);}RuntimeObjectLog.WriteOnce("RENDER","FluxDrain",o.DataClass,o.Representation,"0.3.177 FluxDrain.cs exact 22 particle slots, inverse WaterLevelCycle flow - GlobalRain.floodSpeed, surface drain, body pull, Midground Whirlpool encoded shader");}

    private WCurrentState CurrentState(IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm){if(!waterCurrents.TryGetValue(o,out var s)){uint r=unchecked((uint)HashCode.Combine(o.Pos.X,o.Pos.Y,o.Handle.X,o.Handle.Y))|1;s=new WCurrentState{Rng=r,Tilt=Lerp(.4f,.5f,WNext01(ref r)),LastTime=ObjectRuntimeTime(o,atm)};waterCurrents[o]=s;}return s;}
    private void StepCurrent(LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,WCurrentState s,RuntimeAtmosphereLayer atm){Vector2 h=o.Handle;if(h.LengthSquared()<.001f||atm?.Water==null)return;Vector2 n=Vector2.Normalize(h),perp=new(-n.Y,n.X);float width=FieldFloat(o,"width",100),vel=FieldFloat(o,"velocity",20),b1=width/2,b2=h.Length()/2;var cr=RainWorldCreatureRuntime.Active;if(cr==null)return;IReadOnlyList<IntegratedDevToolsState.ObjectInstance> indexedNoCurrent=ReferenceEquals(IntegratedDevToolsRuntime.State,state)?IntegratedDevToolsRuntime.GetObjects("NoCurrentZone"):null;foreach(var c in cr.Creatures)foreach(var ch in c.Chunks){float sub=atm.Water.Submersion(ch.Pos,ch.Rad);if(sub==0)continue;Vector2 ahead=ch.Pos+n*(ch.Rad+3);int tx=(int)MathF.Floor(ahead.X/20),ty=(int)MathF.Floor(ahead.Y/20);if(RainWorldRoomSpace.RuntimeTerrainAt(doc,tx,ty)==1)continue;Vector2 d=ch.Pos-(o.Pos+h/2);float x=Vector2.Dot(d,perp),y=Vector2.Dot(d,n),f=sub*WInvLerp(b1+ch.Rad,b1,MathF.Abs(x))*WInvLerp(b2+ch.Rad,b2,MathF.Abs(y));if(f==0)continue;if(indexedNoCurrent!=null){for(int zi=0;zi<indexedNoCurrent.Count;zi++){var z=indexedNoCurrent[zi];float rad=z.Handle.Length();f*=WInvLerp(rad,rad+ch.Rad,Vector2.Distance(ch.Pos,z.Pos));}}else if(state?.Objects!=null)foreach(var z in state.Objects)if(z!=null&&z.Type.Equals("NoCurrentZone",StringComparison.OrdinalIgnoreCase)){float rad=z.Handle.Length();f*=WInvLerp(rad,rad+ch.Rad,Vector2.Distance(ch.Pos,z.Pos));}ch.Vel+=vel/300f*f*n;}}
    private void RenderWaterCurrent(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm,float cx,float cy,int W,int H){var s=CurrentState(o,atm);Advance(ref s.LastTime,ref s.Carry,o,atm,()=>StepCurrent(doc,state,o,s,atm));Vector2 h=o.Handle;if(h.LengthSquared()<.001f)return;Vector2 perp=new(-h.Y,h.X);perp=Vector2.Normalize(perp);float width=FieldFloat(o,"width",100),vel=FieldFloat(o,"velocity",20),a=WLerpMap(MathF.Abs(vel),20,200,.1f,1)*-MathF.Sign(vel),g=h.Length()/400;Vector4 col=new(s.Tilt,g,0,a);var v=new CBFxVertex[4];for(int ind=0;ind<4;ind++){float x=ind%2,y=ind/2;Vector2 p=o.Pos-((x-.5f)*width*1.25f)*perp+h*y;v[ind]=CBFV(p,new Vector2(x,y*h.Length()/400),col,cx,cy,W,H);}DrawCBFx(cl,waterCurrentPipe,null,v,new ushort[]{0,2,1,2,3,1},ObjectShaderTime(o,atm),W,H,CBFxGrabMode.Neutral);RuntimeObjectLog.WriteOnce("RENDER","WaterCurrent",o.DataClass,o.Representation,"0.3.173 WaterCurrent.cs exact Midground quad/UV/color + submerged BodyChunk push + NoCurrentZone attenuation and terrain-ahead rejection");}

    private WGeyserState GeyserState(IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm){if(!waterGeysers.TryGetValue(o,out var s)){s=new WGeyserState{Rng=unchecked((uint)HashCode.Combine(o.Pos.X,o.Pos.Y,o.Handle.X,o.Handle.Y))|1,LastTime=ObjectRuntimeTime(o,atm)};waterGeysers[o]=s;}return s;}
    private float GeyserTimeUntil(IntegratedDevToolsState.ObjectInstance o,int clock){var e=IntegratedDevToolsRuntime.GetEffect("GeyserFrequency");float amt=e==null ? .2f : IntegratedDevToolsRuntime.Amount("GeyserFrequency");float period=2f/amt,phase=clock/40f-FieldFloat(o,"timing",.5f)*period;return MathF.Ceiling(phase/period)*period-phase;}
    private void SpawnGeyserSteam(WGeyserState s,Vector2 pos,Vector2 vel,float intensity,Vector4 confines)
    {
        intensity=WClamp01(intensity);
        float life=Lerp(60f,180f,WNext01(ref s.Rng)*intensity);
        float ang=WNext01(ref s.Rng)*MathF.PI*2f;
        var p=new WGeyserSteam
        {
            Pos=pos,Last=pos,Vel=vel,
            Linger=pos+new Vector2(MathF.Sin(ang),MathF.Cos(ang)),
            LastLinger=pos,
            Confines=confines,
            Life=1f,LastLife=1f,LifeTime=life,
            Rad=Lerp(108f,286f,WNext01(ref s.Rng))*Lerp(.5f,1f,intensity),
            Intensity=intensity,
            MoveDir=WNext01(ref s.Rng)*360f,
            UpForce=WNext01(ref s.Rng)*100f/Math.Max(1f,life)
        };
        p.LastLinger=p.Linger;
        s.Steam.Add(p);
        if(s.Steam.Count>96)s.Steam.RemoveAt(0);
    }

    private void StepGeyserSteam(WGeyserState s,RuntimeAtmosphereLayer atm)
    {
        for(int i=s.Steam.Count-1;i>=0;i--)
        {
            var p=s.Steam[i];
            p.LastLife=p.Life;p.Last=p.Pos;p.LastLinger=p.Linger;p.LastStretched=p.Stretched;
            // CosmeticSprite.Update -> SmokeSystemParticle.Update -> SpriteSmoke.Update -> SteamParticle.Update.
            p.Pos+=p.Vel;
            p.Life=Math.Max(0f,p.Life-1f/Math.Max(1f,p.LifeTime));
            if(p.Life<=0f&&p.LastLife<=0f){s.Steam.RemoveAt(i);continue;}
            p.Stretched=WInvLerp(60f,200f,Vector2.Distance(p.Pos,p.Linger));
            p.MoveDir+=Lerp(-1f,1f,WNext01(ref s.Rng))*50f;
            p.Vel*=.8f;
            p.Vel+=WDegVec(p.MoveDir)*(1.8f*p.Intensity*p.Life);
            p.Vel.Y+=2.8f*p.Intensity*p.UpForce;
            if(atm?.Water!=null&&atm.Water.PointSubmerged(p.Pos))p.Pos.Y=atm.Water.DetailedWaterLevel(p.Pos);
            p.Pos.X=Math.Clamp(p.Pos.X,p.Confines.X,p.Confines.Z);
            p.Pos.Y=Math.Clamp(p.Pos.Y,p.Confines.Y,p.Confines.W);
        }
    }

    private void StepGeyser(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,WGeyserState s,RuntimeAtmosphereLayer atm)
    {
        s.Clock++;float n=GeyserTimeUntil(o,s.Clock),last=GeyserTimeUntil(o,s.Clock-1);Vector2 dir=WSafeNorm(o.Handle,Vector2.UnitY);
        if(n<2&&s.VentDelay--<=0)
        {
            s.VentDelay=WRangeInt(ref s.Rng,5,35);bool submerged=atm?.Water?.PointSubmerged(o.Pos)==true;
            if(submerged)for(int k=0;k<4;k++)
            {
                Vector2 p=o.Pos;
                if(RainWorldRoomSpace.RuntimeTerrainAt(doc,(int)MathF.Floor(p.X/20),(int)MathF.Floor(p.Y/20))==1)p.Y=MathF.Floor(p.Y/20)*20+21;
                Vector2 v=WRotate(dir,Lerp(-45,45,WNext01(ref s.Rng)))*Lerp(5,13,WNext01(ref s.Rng));
                s.Bubbles.Add(new WFreeBubble{Pos=p,Last=p,Vel=v,Size=0f,LastSize=0f,FullSize=Lerp(.5f,1.5f,WNext01(ref s.Rng)),GrowthSpeed=1f/Lerp(5f,120f,WNext01(ref s.Rng))});
            }
            if(atm?.Water==null||!atm.Water.PointSubmerged(o.Pos,35))
            {
                Vector2 d=WRotate(dir,Lerp(-45,45,WNext01(ref s.Rng)))*Lerp(12,15,WNext01(ref s.Rng));
                SpawnGeyserSteam(s,o.Pos,d,.2f,new Vector4(o.Pos.X-200f,o.Pos.Y-200f,o.Pos.X+200f,o.Pos.Y+200f));
            }
        }
        if(n>last)
        {
            Vector2 rhs=o.Pos+o.Handle;Vector2 mn=Vector2.Min(o.Pos,rhs)-new Vector2(200f,200f),mx=Vector2.Max(o.Pos,rhs)+new Vector2(200f,200f);
            for(int k=0;k<3;k++)
            {
                Vector2 d=o.Handle*Lerp(.05f,.15f,WNext01(ref s.Rng));
                SpawnGeyserSteam(s,o.Pos,d,.6f,new Vector4(mn.X,mn.Y,mx.X,mx.Y));
            }
            for(int k=0;k<10;k++)
            {
                Vector2 p=o.Pos;Vector2 v=WRotate(dir,Lerp(-20,20,WNext01(ref s.Rng)))*Lerp(5,24,WNext01(ref s.Rng));p.X+=Lerp(-5,5,WNext01(ref s.Rng));
                if(atm?.Water!=null){float wl=atm.Water.DetailedWaterLevel(p);if(wl>p.Y)p.Y=wl+1;}
                SpawnWaterDrop(s.Drops,p,v,ref s.Rng,false);
            }
            if(atm?.Water!=null&&atm.Water.PointSubmerged(o.Pos))
            {
                int sn=WRangeInt(ref s.Rng,4,7);
                for(int k=0;k<sn;k++)
                {
                    Vector2 p=o.Pos;p.X+=Lerp(-20,20,WNext01(ref s.Rng));p.Y=Math.Max(p.Y,atm.Water.DetailedWaterLevel(p));
                    Vector2 v=p+new Vector2(0,10)-o.Pos;v=WSafeNorm(v,Vector2.UnitY)*Lerp(5,20,WNext01(ref s.Rng));v.X+=Lerp(-2,2,WNext01(ref s.Rng));
                    atm.Water.SpawnSplash(p,v,10+10*WNext01(ref s.Rng),3+5*WNext01(ref s.Rng));
                }
            }
            var er=new WGeyserEruption{Origin=o.Pos,Offset=o.Handle,Age=0,SeedX=WNext01(ref s.Rng),SeedY=WNext01(ref s.Rng)};s.Eruptions.Add(er);
            if(atm?.Water!=null&&atm.Water.PointSubmerged(o.Pos,-5))atm.Water.Explosion(o.Pos+new Vector2(0,40),200,4);
        }
        for(int i=s.Eruptions.Count-1;i>=0;i--){var er=s.Eruptions[i];er.Age++;if(er.Age<20)ApplyGeyserPush(er);if(er.Age>=160)s.Eruptions.RemoveAt(i);}
        StepGeyserSteam(s,atm);
        StepFreeBubbles(doc,s.Bubbles,atm,ref s.Rng);
        StepWaterDrops(doc,s.Drops,atm);
    }
    private void ApplyGeyserPush(WGeyserEruption er){var cr=RainWorldCreatureRuntime.Active;if(cr==null||er.Offset.LengthSquared()<.001f)return;Vector2 n=Vector2.Normalize(er.Offset),rhs=new(-er.Offset.Y,er.Offset.X);if(rhs.LengthSquared()>.001f)rhs=Vector2.Normalize(rhs);float len=er.Offset.Length()*.8f;foreach(var c in cr.Creatures)foreach(var ch in c.Chunks){Vector2 d=ch.Pos-er.Origin;float y=Vector2.Dot(d,n),x=Vector2.Dot(d,rhs),r=ch.Rad*.5f;if(x>=-er.Width/2-r&&x<=er.Width/2+r&&y>=0&&y<=len){float force=Math.Max(2*MathF.Sqrt(Math.Max(0,len-y))-Vector2.Dot(n,ch.Vel),0)*.2f;ch.Vel+=n*(force/Math.Max(ch.Mass,1));}}}
    private void RenderGeyser(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm,float cx,float cy,int W,int H,byte[] pal){var s=GeyserState(o,atm);Advance(ref s.LastTime,ref s.Carry,o,atm,()=>StepGeyser(doc,o,s,atm));float ts=WClamp01((float)s.Carry);foreach(var er in s.Eruptions){float life=WClamp01((er.Age+ts)/80f),wid=er.Width+30*life,height=er.Offset.Length()*2.5f*(MathF.Sqrt(life)-MathF.Pow(life,1.5f));if(height<=.001f)continue;Vector2 n=WSafeNorm(er.Offset,Vector2.UnitY),perp=new(-n.Y,n.X),top=er.Origin+n*height;Vector4 col=new(er.Offset.Length()/200f,er.SeedX,er.SeedY,1-life);var v=new[]{CBFV(er.Origin-perp*wid*.5f,new(0,0),col,cx,cy,W,H),CBFV(er.Origin+perp*wid*.5f,new(1,0),col,cx,cy,W,H),CBFV(top+perp*wid*.5f,new(1,1),col,cx,cy,W,H),CBFV(top-perp*wid*.5f,new(0,1),col,cx,cy,W,H)};DrawCBFx(cl,geyserPipe,null,v,new ushort[]{0,1,2,0,2,3},ObjectShaderTime(o,atm),W,H,CBFxGrabMode.Neutral);}RuntimeObjectLog.WriteOnce("RENDER","Geyser",o.DataClass,o.Representation,"0.3.178 Geyser.cs/GeyserEruption + SteamSmoke exact buildup lifetime/radius/intensity/color alpha; 2s vent buildup, 160 tick eruption, first-20-tick BodyChunk jet push");}

    // CosmeticSprite default container is Midground. WaterFall/Geyser create WaterDrip/Bubble objects
    // there, after their Background base sprites but before Foreground/LevelColor.
    private bool RenderPreLevelWaterMidgroundParticles(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,RuntimeAtmosphereLayer atm,float cx,float cy,int W,int H,byte[] pal)
    {
        bool any=false;
        if(atm?.Water!=null)
        {
            float ts=.5f;Vector4 brine=PalettePixel(pal,4,7);
            if(fireSmokePipe!=null&&atm.Water.ExplosionSmokes.Count>0)
            {
                Vector4 fog=PalettePixel(pal,1,7),pixel=PalettePixel(pal,0,1);Vector4 colorA=Lerp(pixel,fog,.1f),colorB=Lerp(pixel,fog,.4f);
                TextureView n2=activeCameraBindings?.Noise2View??activeCameraBindings?.NoiseView;
                foreach(var sm in atm.Water.ExplosionSmokes)
                {
                    Vector2 p=Vector2.Lerp(sm.LastPos,sm.Pos,ts);float life=Lerp(sm.LastLife,sm.Life,ts),rot=Lerp(sm.LastRotation,sm.Rotation,ts);
                    for(int si=0;si<2;si++)
                    {
                        float fac=life>.5f?WLerpMap(life,1f,.5f,.5f,1f):MathF.Sin(life*MathF.PI);
                        float scale=11f*sm.Rad*fac*(si==0?1.1f:.9f);if(scale<=.0001f)continue;float size=16f*scale;
                        float alpha=MathF.Pow(Math.Max(0f,life),1.8f)*(si==0?.8f:.6f);Vector4 col=si==0?Lerp(colorB,colorA,.2f+.8f*MathF.Sqrt(Math.Max(0f,life))):Lerp(colorB,colorA,life);col.W=alpha;
                        float a=-rot*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a),h=size*.5f;Vector2 R(float x,float y)=>new Vector2(x*cs-y*sn,x*sn+y*cs)+p;
                        var q=new[]{R(-h,h),R(h,h),R(h,-h),R(-h,-h)};var uv=new[]{new Vector2(0,1),new Vector2(1,1),new Vector2(1,0),new Vector2(0,0)};var vv=new CBFxVertex[4];for(int vi=0;vi<4;vi++)vv[vi]=CBFV(q[vi],uv[vi],col,cx,cy,W,H);
                        // ShaderFix _spriteRect is the normalized screen-space bounds of the sprite.
                        float minX=q.Min(v=>v.X),maxX=q.Max(v=>v.X),minY=q.Min(v=>v.Y),maxY=q.Max(v=>v.Y);Vector4 rect=new((minX-cx)/Math.Max(1,W),(minY-cy)/Math.Max(1,H),(maxX-cx)/Math.Max(1,W),(maxY-cy)/Math.Max(1,H));
                        any|=DrawCBFx(cl,fireSmokePipe,null,vv,new ushort[]{0,1,2,0,2,3},atm.ShaderRainTime,W,H,CBFxGrabMode.Neutral,0f,rect,null,null,null,n2);
                    }
                }
            }
            foreach(var sp in atm.Water.HazardSparks)
            {
                Vector2 p=Vector2.Lerp(sp.LastPos,sp.Pos,ts),q=Vector2.Lerp(sp.LastLastLastPos,sp.LastLastPos,ts);
                Vector2 d=q-p;if(d.LengthSquared()<81f){Vector2 nd=d.LengthSquared()>.0001f?Vector2.Normalize(d):Vector2.UnitY;q=p+nd*9f;}
                Vector2 tail=Vector2.Lerp(p,q,WInvLerp(0f,.1f,sp.Life));Vector2 axis=p-tail;if(axis.LengthSquared()<.0001f)axis=Vector2.UnitY;
                Vector2 n=Vector2.Normalize(new Vector2(-axis.Y,axis.X));Vector4 col=sp.White?Vector4.One:brine;
                var vv=new List<ColorVertex>(3){new ColorVertex(ToClip(p+n,cx,cy,W,H),col),new ColorVertex(ToClip(p-n,cx,cy,W,H),col),new ColorVertex(ToClip(tail,cx,cy,W,H),col)};
                DrawShapes(cl,vv,new List<ushort>{0,1,2});any=true;
            }
            if(atm.Water.BrineDrips.Count>0)
            {
                Vector4 c0=Lerp(PalettePixel(pal,5,7),PalettePixel(pal,4,7),.5f),c1=PalettePixel(pal,4,7),c2=Vector4.One;
                float paletteDarkness=WClamp01(1f-PalettePixel(pal,30,7).X);
                float darknessShine=WInvLerp(1f,.5f,paletteDarkness);
                foreach(var d in atm.Water.BrineDrips)
                {
                    Vector2 q=Vector2.Lerp(d.LastPos,d.Pos,ts),tail=Vector2.Lerp(d.LastLastLastPos,d.LastLastPos,ts);
                    // WaterDrip.DrawSprites: on the final visible tick the tail itself is interpolated
                    // toward the current head before the 1.5px perpendicular triangle is formed.
                    if(d.LastLife>0f&&d.Life<=0f)tail=Vector2.Lerp(tail,q,ts);
                    Vector2 dv=q-tail;if(dv.LengthSquared()<.0001f)continue;Vector2 n=Vector2.Normalize(new Vector2(-dv.Y,dv.X))*1.5f;
                    float shine=MathF.Pow(.5f+.5f*MathF.Sin(((float)atm.RuntimeTime*(2f/3f)+(q.X-q.Y)/800f)*MathF.PI*2f),7);
                    float num1=shine*Lerp(d.LastRandomLightness,d.RandomLightness,ts)*darknessShine;
                    float num2=WInvLerp(0f,.5f,num1);
                    Vector4 col=num2>=.5f?Vector4.Lerp(c1,c2,WInvLerp(.5f,1f,num2)):Vector4.Lerp(c0,c1,WInvLerp(0f,.5f,num2));
                    DrawShapes(cl,new List<ColorVertex>{new ColorVertex(ToClip(q+n,cx,cy,W,H),col),new ColorVertex(ToClip(q-n,cx,cy,W,H),col),new ColorVertex(ToClip(tail,cx,cy,W,H),col)},new List<ushort>{0,1,2});any=true;
                    if(num1>.5f)
                    {
                        uint rr=unchecked((uint)((int)(q.X*31f)^((int)(q.Y*131f)<<1)^((int)(atm.RuntimeTime*40000.0)<<2)^d.LifeTime));
                        if(WNext01(ref rr)<.3f)
                        {
                            float sc=WNext01(ref rr)*.5f*WInvLerp(.5f,1f,num1)*1.5f;
                            if(sc>0f)DrawFutileSprite(cl,"Circle20",q,sc,sc,0f,Vector4.One,.5f,.5f,cx,cy,W,H);
                        }
                    }
                }
            }
        }
        // Bubble is CosmeticSprite -> Midground. Smolder's MeshSmoke explicitly moves each
        // SmokeTrail TriangleMesh to Items, so draw bubbles first and trails last in this pre-Level pass.
        if(atm?.Water!=null&&atm.Water.SmolderBubbles.Count>0)
        {
            Vector4 bc=new(0f,1f/255f,0f,1f);
            foreach(var b in atm.Water.SmolderBubbles)
            {
                float sc=Lerp(b.LastSize,b.Size,.5f)*b.FullSize*.45f;if(sc<=0f)continue;
                DrawFutileSprite(cl,"LizardBubble5",Vector2.Lerp(b.LastPos,b.Pos,.5f),sc,sc,0f,bc,.5f,.5f,cx,cy,W,H);any=true;
            }
        }
        if(atm?.Water!=null&&smokeTrailPipe!=null&&atm.Water.Smolders.Count>0)
        {
            const float ts=.5f;Vector4 black=PalettePixel(pal,2,7),fog=PalettePixel(pal,1,7);
            float darkness=WClamp01(1f-PalettePixel(pal,30,7).X);Vector4 colorB=Vector4.Lerp(black,fog,.2f*(1f-darkness));
            TextureView n2=activeCameraBindings?.Noise2View??activeCameraBindings?.NoiseView;
            Vector2 Perp(Vector2 a,Vector2 b){Vector2 d=a-b;float m=d.Length();return m>.000001f?new Vector2(-d.Y/m,d.X/m):Vector2.Zero;}
            float Con(RuntimeAtmosphereLayer.RuntimeWaterSurface.RuntimeSmolderSegment p,float t)=>Lerp(.6f,.01f,Lerp(p.LastLife,p.Life,t));
            Vector2 NextPos(RuntimeAtmosphereLayer.RuntimeWaterSurface.RuntimeSmolderSegment p,float t)
            {
                if(p.Next!=null&&!p.Next.Resting){p.LastLingerPos=p.Next.LastPos;p.LingerPos=p.Next.Pos;}return Vector2.Lerp(p.LastLingerPos,p.LingerPos,t);
            }
            Vector2 PrevPos(RuntimeAtmosphereLayer.RuntimeWaterSurface.RuntimeSmolderSegment p,float t)
            {
                if(p.Prev!=null&&!p.Prev.Resting){p.LastPrevLingerPos=p.Prev.LastPos;p.PrevLingerPos=p.Prev.Pos;}return Vector2.Lerp(p.LastPrevLingerPos,p.PrevLingerPos,t);
            }
            float Opacity(RuntimeAtmosphereLayer.RuntimeWaterSurface.RuntimeSmolderSegment p,float t)
            {
                if(p.Resting)return 0f;float life=Lerp(p.LastLife,p.Life,t),con=Con(p,t);Vector2 q=Vector2.Lerp(p.LastPos,p.Pos,t),n=NextPos(p,t);float dist=Vector2.Distance(q,n);
                float dmap=WLerpMap(dist,con*1.2f,con*500f,1f,.2f,1.5f);
                return MathF.Pow(WInvLerp(0f,.9f,life),2f)*Lerp(dmap,1f,WInvLerp(.9f,1f,life));
            }
            float Radius(RuntimeAtmosphereLayer.RuntimeWaterSurface.RuntimeSmolderSegment p,float t)
            {
                float life=Lerp(p.LastLife,p.Life,t),con=Con(p,t),op=Opacity(p,t);Vector2 q=Vector2.Lerp(p.LastPos,p.Pos,t),n=NextPos(p,t);float dist=Vector2.Distance(q,n);
                return Lerp(5f,1f,life)*Lerp(WLerpMap(dist,con/.03f,con*500f,3f,.2f,.2f),1f,p.Life)*(4f-3f*MathF.Sqrt(Math.Max(0f,op)));
            }
            Vector4 Col(RuntimeAtmosphereLayer.RuntimeWaterSurface.RuntimeSmolderSegment p,float t)
                =>Vector4.Lerp(colorB,black,MathF.Pow(Math.Max(0f,Lerp(p.LastLife,p.Life,t)),3f));
            foreach(var em in atm.Water.Smolders)foreach(var p in em.Particles)
            {
                if(p==null||p.Resting)continue;Vector2 q=Vector2.Lerp(p.LastPos,p.Pos,ts),next=NextPos(p,ts),prev=PrevPos(p,ts);float rad=Radius(p,ts);
                float prevRad=p.PrevLingerRad;if(p.Prev!=null&&!p.Prev.Resting){prevRad=Radius(p.Prev,ts);p.PrevLingerRad=prevRad;}
                Vector2 pa=Perp(q,prev),pb=Perp(next,q);float midRad=(prevRad+rad)*.5f;
                Vector2[] pts={Vector2.Lerp(q,prev,.2f)-pa*prevRad,Vector2.Lerp(q,prev,.2f)+pa*prevRad,Vector2.Lerp(q,next,.2f)-pb*midRad,Vector2.Lerp(q,next,.2f)+pb*midRad,Vector2.Lerp(next,q,.2f)-pb*rad,Vector2.Lerp(next,q,.2f)+pb*rad};
                float a=p.Prev!=null&&!p.Prev.Resting?Opacity(p.Prev,ts):0f,num=Opacity(p,ts),nextOp=p.Next!=null&&!p.Next.Resting?Opacity(p.Next,ts):0f;
                Vector4 c=Col(p,ts),other=p.LingerColor;if(p.Next!=null&&!p.Next.Resting){other=Col(p.Next,ts);p.LingerColor=other;}
                Vector4 ca=c,cb=c,cc=other;ca.W=Math.Min(a,num);cb.W=num;cc.W=Math.Min(num,nextOp);
                Vector2[] uv={new(0,0),new(1,0),new(0,.5f),new(1,.5f),new(0,1),new(1,1)};Vector4[] vc={ca,ca,cb,cb,cc,cc};var vv=new CBFxVertex[6];
                for(int vi=0;vi<6;vi++)vv[vi]=CBFV(pts[vi],uv[vi],vc[vi],cx,cy,W,H);
                float minX=pts.Min(v=>v.X),maxX=pts.Max(v=>v.X),minY=pts.Min(v=>v.Y),maxY=pts.Max(v=>v.Y);Vector4 rect=new((minX-cx)/Math.Max(1,W),(minY-cy)/Math.Max(1,H),(maxX-cx)/Math.Max(1,W),(maxY-cy)/Math.Max(1,H));
                any|=DrawCBFx(cl,smokeTrailPipe,null,vv,new ushort[]{0,1,2,1,2,3,2,3,4,3,4,5},atm.ShaderRainTime,W,H,CBFxGrabMode.Neutral,0f,rect,null,null,null,n2);
            }
        }
        if(state?.Objects==null)return any;
        for(int oi=0;oi<geometryWaterFallObjects.Count;oi++){var o=geometryWaterFallObjects[oi];if(geometryWaterFallStates.TryGetValue(o,out var fs))
        {
            float ts=WClamp01((float)fs.Carry);DrawWaterDrops(cl,fs.Drops,pal,atm,o,cx,cy,W,H,ts);
            foreach(var b in fs.FreeBubbles){float sc=Lerp(b.LastSize,b.Size,ts)*b.FullSize*.45f;if(sc<=0)continue;DrawFutileSprite(cl,"LizardBubble5",Vector2.Lerp(b.Last,b.Pos,ts),sc,sc,0,new Vector4(0,1f/255f,0,1),.5f,.5f,cx,cy,W,H);}any|=fs.Drops.Count>0||fs.FreeBubbles.Count>0;
        }}
        var fallObjects=IntegratedDevToolsRuntime.GetObjects("FluxWaterfall");for(int oi=0;oi<fallObjects.Count;oi++){var o=fallObjects[oi];if(PreviewObjectVisible(o)&&waterFalls.TryGetValue(o,out var fs))
        {
            float ts=WClamp01((float)fs.Carry);DrawWaterDrops(cl,fs.Drops,pal,atm,o,cx,cy,W,H,ts);
            foreach(var b in fs.FreeBubbles){float sc=Lerp(b.LastSize,b.Size,ts)*b.FullSize*.45f;if(sc<=0)continue;DrawFutileSprite(cl,"LizardBubble5",Vector2.Lerp(b.Last,b.Pos,ts),sc,sc,0,new Vector4(0,1f/255f,0,1),.5f,.5f,cx,cy,W,H);}any|=fs.Drops.Count>0||fs.FreeBubbles.Count>0;
        }}
        var geyserObjects=IntegratedDevToolsRuntime.GetObjects("Geyser");for(int oi=0;oi<geyserObjects.Count;oi++){var o=geyserObjects[oi];if(PreviewObjectVisible(o)&&waterGeysers.TryGetValue(o,out var gs))
        {
            float ts=WClamp01((float)gs.Carry);Vector4 bc=new(0,1f/255f,0,1);foreach(var b in gs.Bubbles){float sc=Lerp(b.LastSize,b.Size,ts)*b.FullSize*.45f;if(sc>0)DrawFutileSprite(cl,"LizardBubble5",Vector2.Lerp(b.Last,b.Pos,ts),sc,sc,0,bc,.5f,.5f,cx,cy,W,H);}DrawWaterDrops(cl,gs.Drops,pal,atm,o,cx,cy,W,H,ts);any|=gs.Bubbles.Count>0||gs.Drops.Count>0;
        }}
        return any;
    }

    // SteamSmoke.SteamParticle.AddToContainer() explicitly uses RoomCamera "Water".
    internal bool RenderWaterSteamLayer(CommandList cl,LevelDocument doc,int cam,int W,int H,RuntimeAtmosphereLayer atm,byte[] pal)
    {
        if(cl==null||doc==null||atm==null)return false;float cx=0,cy=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 c=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);cx=c.X;cy=c.Y;}bool any=false;
        Vector4 fog=PalettePixel(pal,1,7);float fogMix=Lerp(.03f,.35f,PalettePixel(pal,30,7).X);Vector4 steamCol=Lerp(fog,Vector4.One,fogMix);
        foreach(var kv in waterGeysers) if(PreviewObjectVisible(kv.Key))
        {
            var s=kv.Value;if(s==null||s.Steam.Count==0)continue;float ts=WClamp01((float)s.Carry);
            foreach(var p in s.Steam)
            {
                float useLife=Lerp(p.LastLife,p.Life,ts),useStretch=Lerp(p.LastStretched,p.Stretched,ts);
                Vector2 q=Vector2.Lerp(p.Last,p.Pos,ts),linger=Vector2.Lerp(p.LastLinger,p.Linger,ts);
                float mid=MathF.Max(0f,MathF.Sin(useLife*MathF.PI));float t=MathF.Pow(MathF.Max(0f,Lerp(mid,1f-useLife,.7f)),.8f);
                float r0=Lerp(4f,p.Rad,t+useStretch),r1=1.5f*Lerp(2f,p.Rad,t),r2=Lerp(4f,p.Rad,t);
                Vector4 c=new(steamCol.X,steamCol.Y,steamCol.Z,useLife);
                float localShader=ObjectShaderTime(kv.Key,atm);
                DrawSteamQuad(cl,q,linger,r0,Vector2.Distance(q,linger)+r2,c,cx,cy,W,H,localShader,true);
                DrawSteamQuad(cl,q,q,r1,r1,c,cx,cy,W,H,localShader,false);
                any=true;
            }
        }
        return any;
    }

    internal bool RenderWaterSurfaceLayer(CommandList cl,LevelDocument doc,int cam,int W,int H,RuntimeAtmosphereLayer atm,MainForm.PreviewRuntimeSettingsBridge settings,byte[] pal,Texture levelTex,Texture preObjectGrab,Texture levelColorGrab,Texture palette,TextureView noise,TextureView noise2,int cameraBindingCacheKey=-1)
    {
        if(cl==null||doc==null||atm?.WaterRuntimeActive!=true||atm.Water==null||waterSurfacePipe==null)return false;
        // Ensure the same camera bindings used by Futile object shaders are active even in a room
        // whose Water group has no post-Level drawable PlacedObject.
        GetCameraBindings(cameraBindingCacheKey>=0?cameraBindingCacheKey:cam,cam,levelTex,preObjectGrab,levelColorGrab,palette,noise,noise2);
        var water=atm.Water;if(water.TotalPoints<2)return false;
        float cx=0,cy=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 c=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);cx=c.X;cy=c.Y;}
        int first=Math.Clamp(water.PreviousPoint(cx-30),0,water.TotalPoints-1),count=Math.Clamp((int)(((double)W+60)/20)+2,0,water.TotalPoints),last=Math.Clamp(first+count,0,water.TotalPoints-1);
        if(last<=first)return false;float waterDepth=settings?.WaterDepth>=0?Math.Clamp(settings.WaterDepth,0,1):(doc.WaterInFront?0f:1f/31f);Vector2 dp=new(W*.5f,H*.6666667f);
        Vector4 surf1=PalettePixel(pal,6,7),surf2=PalettePixel(pal,7,7),shine=PalettePixel(pal,8,7);float fogAmount=WClamp01(1f-PalettePixel(pal,9,7).X);bool any=false;
        Vector2 DepthWorld(Vector2 w,float d){Vector2 q=w-new Vector2(cx,cy);d*=-.025f;q-=dp;d=(10-d)*.1f;q/=d;q+=dp;return q+new Vector2(cx,cy);}
        var airShader=new Vector4[8];int airN=0;for(int api=0;api<water.AirPockets.Count&&airN<8;api++){var ap=water.AirPockets[api];if(ap==null)continue;Vector2 mn=DepthWorld(new Vector2(ap.Bounds.X+.5f,ap.Bounds.Y+.5f),-10)-new Vector2(cx,cy),mx=DepthWorld(new Vector2(ap.Bounds.Z-.5f,ap.Bounds.W-.5f),-10)-new Vector2(cx,cy);float x0=Math.Min(mn.X,mx.X)/Math.Max(1f,W),x1=Math.Max(mn.X,mx.X)/Math.Max(1f,W),y0=1f-Math.Max(mn.Y,mx.Y)/Math.Max(1f,H),y1=1f-Math.Min(mn.Y,mx.Y)/Math.Max(1f,H);if(x1>0&&x0<1&&y1>0&&y0<1)airShader[airN++]=new Vector4(x0,y0,x1,y1);}
        Vector4 SurfaceColor(RuntimeAtmosphereLayer.RuntimeWaterSurface.WaterPoint[,] pp,int i)
        {
            int n=pp.GetLength(0);Vector2 a=pp[Math.Max(0,i-1),0].DrawPos(1),b=pp[Math.Min(n-1,i+1),0].DrawPos(1),t=b-a;if(t.LengthSquared()>.0001f)t=Vector2.Normalize(t);else t=Vector2.UnitX;
            Vector2 p=pp[Math.Clamp(i,0,n-1),0].DrawPos(1);float glitter=atm.WaterShinyness(p,1f);float dir=Vector2.Dot(t,WDegVec(60));float inv=WInvLerp(.9f-glitter*.1f,.98f-glitter*.05f,dir);return Vector4.Lerp(surf1,shine,MathF.Pow(glitter,.1f)*inv);
        }
        void DrawSurface(RuntimeAtmosphereLayer.RuntimeWaterSurface.WaterPoint[,] pp,int f0,int l0,bool pocket,float surfaceTag,Vector4? pocketBounds=null)
        {
            int n=pp?.GetLength(0)??0;if(n<2)return;f0=Math.Clamp(f0,0,n-1);l0=Math.Clamp(l0,0,n-1);
            Vector2 ClampPocket(Vector2 q)
            {
                if(!pocketBounds.HasValue)return q;var b=pocketBounds.Value;
                return new Vector2(Math.Clamp(q.X,b.X,b.Z),Math.Clamp(q.Y,b.Y,b.W));
            }
            int segs=Math.Max(0,l0-f0);if(segs==0)return;var v=new CBFxVertex[segs*4];var ind=new ushort[segs*6];int vi=0,ii=0;
            for(int i=f0;i<l0;i++)
            {
                Vector2 r0=pp[i,0].DrawPos(1),r1=pp[i,1].DrawPos(1),s0=pp[i+1,0].DrawPos(1),s1=pp[i+1,1].DrawPos(1);
                if(pocketBounds.HasValue){r0=ClampPocket(r0);r1=ClampPocket(r1);s0=ClampPocket(s0);s1=ClampPocket(s1);var pb=pocketBounds.Value;if(i==0){r0.X=r1.X=pb.X;}if(i==n-2){s0.X=s1.X=pb.Z;}}
                Vector2 a=DepthWorld(r0,-10),b=DepthWorld(r1,30),c=DepthWorld(s0,-10),d=DepthWorld(s1,30);if(water.Inverted){b.Y-=40;d.Y-=40;}
                if(!pocketBounds.HasValue){if(i==f0)b.X-=100;if(i==l0-1)d.X+=100;}
                float shine0=atm.WaterShinyness(r0,1f),shine1=atm.WaterShinyness(s0,1f);
                Vector4 ca=SurfaceColor(pp,i),cc=SurfaceColor(pp,i+1),cb=Vector4.Lerp(surf2,shine,shine0*(1f-fogAmount)),cd=Vector4.Lerp(surf2,shine,shine1*(1f-fogAmount));
                ca.W=cb.W=cc.W=cd.W=surfaceTag;ushort b0=(ushort)vi;
                v[vi++]=CBFV(a,new(0,0),ca,cx,cy,W,H);v[vi++]=CBFV(b,new(1,1),cb,cx,cy,W,H);v[vi++]=CBFV(c,new(0,0),cc,cx,cy,W,H);v[vi++]=CBFV(d,new(1,1),cd,cx,cy,W,H);
                ind[ii++]=b0;ind[ii++]=(ushort)(b0+1);ind[ii++]=(ushort)(b0+2);ind[ii++]=(ushort)(b0+1);ind[ii++]=(ushort)(b0+3);ind[ii++]=(ushort)(b0+2);
            }
            if(DrawCBFx(cl,waterSurfacePipe,null,v,ind,atm.ShaderRainTime,W,H,CBFxGrabMode.LevelColorPre,waterDepth,new Vector4(IntegratedDevToolsRuntime.Amount("DirtyWater")>0f?1f:0f,IntegratedDevToolsRuntime.GetEffect("LavaSurface")!=null?1f:0f,0f,0f),airShader,noiseOverride:null,auxOverride:null,aux2Override:noise2,aux3Override:TerrainSlopedMaskView(cam)??neutralGrabView))any=true;
        }
        DrawSurface(water.Points,first,last,false,1f,null);
        for(int api=0;api<water.AirPockets.Count;api++)
        {
            var ap=water.AirPockets[api];if(ap==null||ap.TotalPoints<2)continue;int af=Math.Clamp(ap.PreviousPoint(cx-30),0,ap.TotalPoints-1),al=Math.Clamp(af+count,0,ap.TotalPoints-1);
            float tag=water.AirPockets.Count<=0?0f:1f-(api+1)/(float)water.AirPockets.Count;DrawSurface(ap.Points,af,al,true,tag,ap.Bounds);
        }
        if(any)RuntimeObjectLog.WriteOnce("RENDER","WaterSurface","Water.Surface","Water.DrawSprites","0.3.173 WaterSurface layer: MainSurface + AirPocketSurface meshes, -10/+30 depth projection, WaterSurface shader depth/Grab clipping, palette shine and WaterCutoff-shaped target levels");return any;
    }


    internal bool RenderDeepWaterLayer(CommandList cl,LevelDocument doc,int cam,int W,int H,RuntimeAtmosphereLayer atm,MainForm.PreviewRuntimeSettingsBridge settings,Texture levelTex,Texture preObjectGrab,Texture levelColorGrab,Texture palette,TextureView noise,TextureView noise2,int cameraBindingCacheKey=-1)
    {
        if(cl==null||doc==null||atm?.WaterRuntimeActive!=true||atm.Water==null||deepWaterPipe==null)return false;
        GetCameraBindings(cameraBindingCacheKey>=0?cameraBindingCacheKey:cam,cam,levelTex,preObjectGrab,levelColorGrab,palette,noise,noise2);
        var water=atm.Water;if(water.TotalPoints<2)return false;
        float cx=0,cy=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 c=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);cx=c.X;cy=c.Y;}
        int pointsToRender=Math.Clamp((int)(((double)W+60)/20)+2,0,water.TotalPoints);
        int first=Math.Clamp(water.PreviousPoint(cx-30),0,water.TotalPoints-1),last=Math.Clamp(first+pointsToRender,0,water.TotalPoints-1);
        if(last<=first)return false;
        float waterDepth=settings?.WaterDepth>=0?Math.Clamp(settings.WaterDepth,0,1):(doc.WaterInFront?0f:1f/31f);
        Vector2 dp=new(W*.5f,H*.6666667f);
        Vector2 DepthWorld(Vector2 w,float d){Vector2 q=w-new Vector2(cx,cy);d*=-.025f;q-=dp;d=(10-d)*.1f;q/=d;q+=dp;return q+new Vector2(cx,cy);}
        var airShader=new Vector4[8];int airN=0;
        for(int api=0;api<water.AirPockets.Count&&airN<8;api++){var ap=water.AirPockets[api];if(ap==null)continue;Vector2 mn=DepthWorld(new Vector2(ap.Bounds.X+.5f,ap.Bounds.Y+.5f),-10)-new Vector2(cx,cy),mx=DepthWorld(new Vector2(ap.Bounds.Z-.5f,ap.Bounds.W-.5f),-10)-new Vector2(cx,cy);float x0=Math.Min(mn.X,mx.X)/Math.Max(1f,W),x1=Math.Max(mn.X,mx.X)/Math.Max(1f,W),y0=1f-Math.Max(mn.Y,mx.Y)/Math.Max(1f,H),y1=1f-Math.Min(mn.Y,mx.Y)/Math.Max(1f,H);if(x1>0&&x0<1&&y1>0&&y0<1)airShader[airN++]=new Vector4(x0,y0,x1,y1);}
        bool any=false;
        void DrawDeep(RuntimeAtmosphereLayer.RuntimeWaterSurface.WaterPoint[,] pp,int f0,int l0,float alpha,Vector4? pocketBounds=null)
        {
            int n=pp?.GetLength(0)??0;if(n<2)return;f0=Math.Clamp(f0,0,n-1);l0=Math.Clamp(l0,0,n-1);int segs=Math.Max(0,l0-f0);if(segs==0)return;
            var v=new CBFxVertex[segs*4];var ind=new ushort[segs*6];int vi=0,ii=0;
            // Water.DrawSprites computes the DeepWater lower border AFTER subtracting camPos:
            // normal water is screen Y=-10; inverted water is TileHeight*22 in screen space.
            // Our vertices remain world-space until CBFV(), so add camY here to preserve that exact
            // screen-space contract. The old world-space -10 caused the water to stop above the floor
            // whenever the camera itself had a non-zero Y origin.
            float lower=water.Inverted?cy+doc.Height*22f:cy-10f;float sideShear=(water.AirPockets.Count==0&&!water.HasWaterCutoffs&&!pocketBounds.HasValue)?.3f:0f;
            for(int i=f0;i<l0;i++)
            {
                Vector2 w0=pp[i,0].DrawPos(1),w1=pp[i+1,0].DrawPos(1);
                if(pocketBounds.HasValue){var pb=pocketBounds.Value;w0=new Vector2(Math.Clamp(w0.X,pb.X,pb.Z),Math.Clamp(w0.Y,pb.Y,pb.W));w1=new Vector2(Math.Clamp(w1.X,pb.X,pb.Z),Math.Clamp(w1.Y,pb.Y,pb.W));if(i==0)w0.X=pb.X;if(i==n-2)w1.X=pb.Z;}
                Vector2 top0=DepthWorld(w0,-10),top1=DepthWorld(w1,-10);
                float low=lower;if(pocketBounds.HasValue){var pb=pocketBounds.Value;low=Math.Max(DepthWorld(new Vector2(0,pb.Y),-10).Y,lower);}
                Vector2 bot0=new(top0.X+(top0.Y-cy)*sideShear,low),bot1=new(top1.X+(top1.Y-cy)*sideShear,low);
                if(!pocketBounds.HasValue){if(i==f0){bot0.X=cx-10;top0.X=cx-10;}if(i==l0-1){bot1.X=cx+W;top1.X=cx+W;}}

                // WaterTriangleMesh/DeepWater does not use a conventional left/right UV quad.
                // Every deep vertex is (0,0) and every surface vertex is (1,1). Feeding U as
                // left/right made DeepWater.shader's distortion term sweep horizontally in bands.
                float uvBot0=0f,uvTop0=1f,uvBot1=0f,uvTop1=1f;
                if(pocketBounds.HasValue)
                {
                    // Water.DrawSprites remaps each AirPocket's V against the MAIN water surface.
                    // That keeps the dark DeepWater gradient continuous through the pocket instead
                    // of restarting it from 0..1 at the pocket bounds.
                    float main0=DepthWorld(new Vector2(w0.X,water.CurrentWaterLevel(w0.X)),-10).Y;
                    float main1=DepthWorld(new Vector2(w1.X,water.CurrentWaterLevel(w1.X)),-10).Y;
                    if(lower<main0){uvBot0=WInvLerp(lower,main0,bot0.Y);uvTop0=WInvLerp(lower,main0,top0.Y);}else{uvBot0=uvTop0=1f;}
                    if(lower<main1){uvBot1=WInvLerp(lower,main1,bot1.Y);uvTop1=WInvLerp(lower,main1,top1.Y);}else{uvBot1=uvTop1=1f;}
                }
                ushort b=(ushort)vi;Vector4 col=new(0,0,0,alpha);
                v[vi++]=CBFV(bot0,new(0,uvBot0),col,cx,cy,W,H);v[vi++]=CBFV(top0,new(1,uvTop0),col,cx,cy,W,H);v[vi++]=CBFV(bot1,new(0,uvBot1),col,cx,cy,W,H);v[vi++]=CBFV(top1,new(1,uvTop1),col,cx,cy,W,H);
                ind[ii++]=b;ind[ii++]=(ushort)(b+1);ind[ii++]=(ushort)(b+2);ind[ii++]=(ushort)(b+1);ind[ii++]=(ushort)(b+3);ind[ii++]=(ushort)(b+2);
            }
            if(DrawCBFx(cl,deepWaterPipe,null,v,ind,atm.ShaderRainTime,W,H,CBFxGrabMode.LevelColorPre,waterDepth,new Vector4(IntegratedDevToolsRuntime.Amount("DirtyWater")>0f?1f:0f,0f,0f,0f),airShader,aux3Override:TerrainSlopedMaskView(cam)??neutralGrabView))any=true;
        }
        DrawDeep(water.Points,first,last,1f,null);
        for(int api=0;api<water.AirPockets.Count;api++){var ap=water.AirPockets[api];if(ap==null||ap.TotalPoints<2)continue;int af=Math.Clamp(ap.PreviousPoint(cx-30),0,ap.TotalPoints-1),al=Math.Clamp(af+pointsToRender,0,ap.TotalPoints-1);float alpha=water.AirPockets.Count<=0?0f:1f-(api+1)/(float)water.AirPockets.Count;DrawDeep(ap.Points,af,al,alpha,ap.Bounds);}
        if(any)RuntimeObjectLog.WriteOnce("RENDER","DeepWater","Water","DeepWater.shader","0.3.176 semantic DeepWater: real LevelTex + LevelColor pre-Grab + palette + noise; near-surface grab reveal/refraction restored");
        return any;
    }

    internal bool RenderWaterPostParticles(CommandList cl,LevelDocument doc,int cam,int W,int H,RuntimeAtmosphereLayer atm,byte[] pal,Texture levelTex,Texture preObjectGrab,Texture levelColorGrab,Texture palette,TextureView noise,TextureView noise2,int cameraBindingCacheKey=-1)
    {
        if(cl==null||doc==null||atm?.Water==null||atm.Water.Splashes.Count==0||waterSplashPipe==null)return false;GetCameraBindings(cameraBindingCacheKey>=0?cameraBindingCacheKey:cam,cam,levelTex,preObjectGrab,levelColorGrab,palette,noise,noise2);float cx=0,cy=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 c=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);cx=c.X;cy=c.Y;}
        float waterLevel=1f-((atm.Water.FWaterLevel+100f-cy)/Math.Max(1f,H));bool any=false;
        // Splash.AddToContainer: pass 0 -> Water, pass 1 -> GrabShaders. Draw all Water children
        // after WaterSurface/DeepWater, then the GrabShaders copy, preserving container order.
        for(int pass=0;pass<2;pass++)foreach(var sp in atm.Water.Splashes)
        {
            float ts=.5f;Vector2 pos=Vector2.Lerp(sp.LastPos,sp.Pos,ts),linger=Vector2.Lerp(sp.LastLingerPos,sp.LingerPos,ts);float rad=Lerp(sp.LastRad,sp.Rad,ts),life=Lerp(sp.LastLife,sp.Life,ts);Vector2 d=linger-pos;if(d.LengthSquared()<.0001f)d=Vector2.UnitY;Vector2 n=Vector2.Normalize(new Vector2(-d.Y,d.X))*rad;Vector4 col=new(0,0,pass,.5f*life);
            var v=new[]{CBFV(pos-n,new(0,0),col,cx,cy,W,H),CBFV(pos+n,new(1,0),col,cx,cy,W,H),CBFV(linger+n,new(1,1),col,cx,cy,W,H),CBFV(linger-n,new(0,1),col,cx,cy,W,H)};
            if(DrawCBFx(cl,waterSplashPipe,null,v,new ushort[]{0,1,2,0,2,3},atm.ShaderRainTime,W,H,CBFxGrabMode.LevelColorPre,0,new Vector4(waterLevel,0,0,0)))any=true;
        }
        if(any)RuntimeObjectLog.WriteOnce("RENDER","SplashWater.Splash","WaterParticle","Water/GrabShaders","0.3.173 Water.Update + Geyser.Erupt SplashWater.Splash two-pass WaterSplash.shader runtime");return any;
    }

    private static void SpawnWaterDrop(List<WWaterDrop> list,Vector2 pos,Vector2 vel,ref uint rng,bool mustExit)
    {
        if(list==null)return;list.Add(new WWaterDrop{Pos=pos,Last=pos,LastLast=pos,LastLastLast=pos,Vel=vel,Life=1,LastLife=1,LifeTime=WRangeInt(ref rng,10,120),MustExitTerrain=mustExit});if(list.Count>256)list.RemoveAt(0);
    }
    private void StepWaterDrops(LevelDocument doc,List<WWaterDrop> list,RuntimeAtmosphereLayer atm)
    {
        if(list==null)return;float grav=CBRoomGravity(IntegratedDevToolsRuntime.State,atm?.RuntimeTime??0);for(int i=list.Count-1;i>=0;i--){var d=list[i];d.LastLastLast=d.LastLast;d.LastLast=d.Last;d.Last=d.Pos;d.Vel.Y-=.9f*grav;d.LastLife=d.Life;d.Life-=1f/Math.Max(1,d.LifeTime);d.Pos+=d.Vel;int tx=(int)MathF.Floor(d.Pos.X/20),ty=(int)MathF.Floor(d.Pos.Y/20);bool solid=RainWorldRoomSpace.RuntimeTerrainAt(doc,tx,ty)==1;if(d.MustExitTerrain&&!solid)d.MustExitTerrain=false;bool under=atm?.Water?.PointSubmerged(d.Pos)==true;if(d.LastLife<=0||under||(solid&&!d.MustExitTerrain))list.RemoveAt(i);}
    }
    private void DrawWaterDrops(CommandList cl,List<WWaterDrop> list,byte[] pal,RuntimeAtmosphereLayer atm,IntegratedDevToolsState.ObjectInstance owner,float cx,float cy,int W,int H,float ts)
    {
        if(list==null||list.Count==0)return;Vector4 c0=Lerp(PalettePixel(pal,5,7),PalettePixel(pal,4,7),.5f),c1=PalettePixel(pal,4,7),c2=Vector4.One;foreach(var d in list){Vector2 p=Vector2.Lerp(d.Last,d.Pos,ts),tail=Vector2.Lerp(d.LastLastLast,d.LastLast,ts);Vector2 v=p-tail;if(v.LengthSquared()<.0001f)continue;Vector2 n=Vector2.Normalize(new Vector2(-v.Y,v.X))*1.5f;float gl=MathF.Pow(.5f+.5f*MathF.Sin(((float)ObjectRuntimeTime(owner,atm)*(2f/3f)+(p.X-p.Y)/800f)*MathF.PI*2f),7);Vector4 col=gl>=.5f?Vector4.Lerp(c1,c2,WInvLerp(.5f,1,gl)):Vector4.Lerp(c0,c1,WInvLerp(0,.5f,gl));var vv=new List<ColorVertex>(3);var ii=new List<ushort>(3);vv.Add(new ColorVertex(ToClip(p+n,cx,cy,W,H),col));vv.Add(new ColorVertex(ToClip(p-n,cx,cy,W,H),col));vv.Add(new ColorVertex(ToClip(tail,cx,cy,W,H),col));ii.Add(0);ii.Add(1);ii.Add(2);DrawShapes(cl,vv,ii);}
    }

    private void DrawWorldLine(CommandList cl,Vector2 a,Vector2 b,float width,Vector4 color,float cx,float cy,int W,int H){Vector2 d=b-a;if(d.LengthSquared()<.0001f)return;Vector2 n=Vector2.Normalize(new Vector2(-d.Y,d.X))*width*.5f;var vv=new List<ColorVertex>(4);var ii=new List<ushort>(6);AddQuad(vv,ii,a+n,b+n,b-n,a-n,color,cx,cy,W,H);DrawShapes(cl,vv,ii);}
    private static void Advance(ref double last,ref double carry,RuntimeAtmosphereLayer atm,Action step){double now=atm?.RuntimeTime??0;if(last<0)last=now;double ticks=Math.Max(0,now-last)*40+carry;int n=Math.Clamp((int)Math.Floor(ticks),0,16);carry=ticks-Math.Floor(ticks);last=now;for(int i=0;i<n;i++)step();}
    private static void Advance(ref double last,ref double carry,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm,Action step){double now=ObjectRuntimeTime(o,atm);if(last<0)last=now;double ticks=Math.Max(0,now-last)*40+carry;int n=Math.Clamp((int)Math.Floor(ticks),0,16);carry=ticks-Math.Floor(ticks);last=now;for(int i=0;i<n;i++)step();}
    private static float WNext01(ref uint s){s^=s<<13;s^=s>>17;s^=s<<5;return (s&0xFFFFFF)/16777216f;}
    private static int WRangeInt(ref uint s,int min,int max)=>min+(int)(WNext01(ref s)*Math.Max(1,max-min));
    private static Vector2 WDegVec(float deg){float r=deg*MathF.PI/180;return new(MathF.Sin(r),MathF.Cos(r));}
    private static Vector2 WRotate(Vector2 v,float deg){float r=-deg*MathF.PI/180,cs=MathF.Cos(r),sn=MathF.Sin(r);return new(v.X*cs-v.Y*sn,v.X*sn+v.Y*cs);}
    private static Vector2 WSafeNorm(Vector2 v,Vector2 fb)=>v.LengthSquared()>.00001f?Vector2.Normalize(v):fb;
    private static float WClamp01(float x)=>Math.Clamp(x,0,1);private static float WSmoothStep(float a,float b,float t){t=WClamp01(t);t=t*t*(3-2*t);return Lerp(a,b,t);}private static float WInvLerp(float a,float b,float x)=>MathF.Abs(b-a)<.00001f?0:WClamp01((x-a)/(b-a));private static float WLerpMap(float x,float a,float b,float c,float d)=>Lerp(c,d,WInvLerp(a,b,x));private static float WLerpMap(float x,float a,float b,float c,float d,float exp)=>Lerp(c,d,MathF.Pow(WInvLerp(a,b,x),exp));
}
