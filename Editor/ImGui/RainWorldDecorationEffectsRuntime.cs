using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.304 - Decoration solid-occlusion + VoidMelt visibility correction pass.
// Source basis: Lightning.cs, GreenSparks.cs, MeltLights.cs, GenericZeroGSpeck.cs,
// BlinkSpeck.cs, CorruptionSpore.cs, AboveCloudsView.cs, RoofTopView.cs,
// VoidSpawnKeeper.cs and Room.Loaded/Room.NowViewed from Rain World 1.11.8.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private static string DecorEffectKey(string s)=>new string((s??"").Where(char.IsLetterOrDigit).ToArray());
    private static IntegratedDevToolsState.EffectInstance DecorEffect(IntegratedDevToolsState state,string type)
    {
        // Preview always supplies IntegratedDevToolsRuntime.State. Its loose-name index implements
        // the exact same alphanumeric-only matching rule as this legacy helper, but O(1). Keep the
        // old scan as a fallback for isolated/tests so behavior cannot change.
        if(ReferenceEquals(state,IntegratedDevToolsRuntime.State))return IntegratedDevToolsRuntime.GetEffectLoose(type);
        string k=DecorEffectKey(type);return state?.Effects?.FirstOrDefault(e=>e!=null&&DecorEffectKey(e.Type).Equals(k,StringComparison.OrdinalIgnoreCase));
    }
    private static bool DecorEffectPresent(IntegratedDevToolsState state,string type)=>DecorEffect(state,type)!=null;
    private static float DecorEffectAmount(IntegratedDevToolsState state,string type)=>DecorEffect(state,type)?.Amount??0f;
    private sealed class DecorLightningThunder { public int CountDown; public float Distance,Power,Pan; }
    private sealed class DecorLightningSource
    {
        public bool IsBackground;
        public int Wait,Thunder,ThunderLength,RandomLevelChange;
        public float RandomLevel,LastIntensity,Intensity,Distance,Pan,Power,NoiseCounter,NoiseLevel,LoopVol,LoopPitch=1,LoopPan;
        public bool FrontShowInBackground;
        public readonly List<DecorLightningThunder> Sounds=new();
    }
    private sealed class DecorLightningState
    {
        public bool BackgroundOnly;
        public float Amount=-1,ScreenShake,BackgroundNoise,ExtraLoudPulse;
        public double LastTime=-1,Carry;
        public uint Rng=1;
        public readonly DecorLightningSource Front=new(){IsBackground=false};
        public readonly DecorLightningSource Back=new(){IsBackground=true};
    }
    private readonly DecorLightningState decorLightning=new();

    private sealed class DecorGreenSpark
    {
        public Vector2 Pos,LastPos,LastLastPos,Vel,Dir;
        public float Life=1,LifeTime,Depth;
        public uint Rng=1;
    }
    private sealed class DecorGreenSparkState
    {
        public float Amount=-1; public int Target; public Vector2 Wind;
        public double LastTime=-1,Carry; public uint Rng=1;
        public readonly List<DecorGreenSpark> Sparks=new();
    }
    private readonly DecorGreenSparkState decorGreenSparks=new();

    private sealed class DecorMeltLight
    {
        public Vector2 Pos,LastPos;
        public float Speed,Radius,CurrentRadius,Alpha;
        public Vector4 Color;
        public uint Rng=1;
    }
    private sealed class DecorMeltState
    {
        public float Amount=-1,Wait; public double LastTime=-1,Carry; public uint Rng=1;
        public readonly List<DecorMeltLight> Lights=new();
    }
    private readonly DecorMeltState decorMelt=new();

    private class DecorZeroSpeck
    {
        public Vector2 Pos,LastPos,Vel;
        public float FloatSpeed;
        public bool Reset=true;
        public int SavedCam=-1;
        public uint Rng=1;
    }
    private sealed class DecorBlinkSpeck:DecorZeroSpeck
    {
        public float Blink,LastBlink,RoomDarkness;
        public Vector4 Col=Vector4.One,LastCol=Vector4.One;
    }
    private sealed class DecorCorruptionSpore:DecorZeroSpeck
    {
        public float Scale,Rot,LastRot,YRot,LastYRot,RotSpeed,YRotSpeed,Col;
        public string Sprite="Pebble1";
    }
    private sealed class DecorSpeckState<T> where T:DecorZeroSpeck
    {
        public float Amount=-1; public double LastTime=-1,Carry; public uint Rng=1;
        public readonly List<T> Items=new();
    }
    private readonly DecorSpeckState<DecorBlinkSpeck> decorZeroSpecks=new();
    private readonly DecorSpeckState<DecorCorruptionSpore> decorCorruptionSpores=new();

    private sealed class DecorVoidSpawnState
    {
        public float Amount=-1; public int Ideal; public double LastTime=-1,Carry; public uint Rng=1;
        public readonly List<RRVoidSim> Spawn=new();
    }
    private readonly DecorVoidSpawnState decorVoidSpawn=new();

    private sealed class DecorDistantLightning
    {
        public string Asset="AtC_Light1"; public Vector2 Neutral; public float Depth,MinusDepth;
        public int Wait,TinyWait=5,Tiny,TinyLength,Thunder,ThunderLength,RandomChange;
        public float RandomLevel,Power,LastIntensity,Intensity,Multiplier=1; public uint Rng=1;
    }
    private sealed class DecorBackgroundState
    {
        public string Type=""; public float Amount=-1; public uint Rng=12;
        public double LastTime=-1,Carry;
        public readonly List<DecorDistantLightning> Lightning=new();
    }
    private readonly DecorBackgroundState decorBackground=new();
    // 0.3.445: the LevelHeat bridge only depends on authored background-effect type/order.
    // Cache that classification by DevTools revision; animated atmosphere values are still
    // evaluated every frame below, so day/night behavior remains fully live.
    private IntegratedDevToolsState decorLevelGlobalsState;
    private int decorLevelGlobalsRevision=int.MinValue,decorLevelGlobalsEffectCount=-1,decorLevelGlobalsKind;

    private sealed class DecorAncientBuilding
    {
        public string Asset="au_buildingp_0"; public float X,RawY,Depth,Scale,Rotation;
    }
    private sealed class DecorAncientState
    {
        public string Signature=""; public readonly List<DecorAncientBuilding> Buildings=new();
        public readonly float[] SmokeRandom=new float[13]; public readonly float[] GradientRandom=new float[13];
    }
    private readonly DecorAncientState decorAncient=new();

    private sealed class DecorOuterDune
    {
        public float X,Depth,ScaleX,ScaleY;
    }
    private sealed class DecorOuterBuilding
    {
        public string Asset="otr_starcatcher1"; public float X,Y,Depth,Scale;
    }
    private sealed class DecorOuterStar
    {
        public float InitialX,InitialY,PrevX,PrevY,X,Y,PrevRotation,Rotation,Depth,Scale,RandomValue; public int TimeAlive;
    }
    private sealed class DecorOuterState
    {
        public string Signature=""; public double LastTime=-1; public float Carry;
        public readonly List<DecorOuterDune> Dunes=new(); public readonly List<DecorOuterBuilding> Buildings=new(); public readonly List<DecorOuterStar> Stars=new();
    }
    private readonly DecorOuterState decorOuter=new();

    private sealed class DecorRoofDustPuff
    {
        public Vector2 Pos,LastPos,Motion=new(.5f,.25f);
        public float Life=1f,LastLife=1f,LifeTime,Size; public bool Snow,JustSpawned=true;
    }
    private sealed class DecorRoofDustState
    {
        public readonly List<DecorRoofDustPuff> Puffs=new();
        // RoofTopView's constructor adds one spawner and the standalone Dustpuffs RoomEffect
        // adds a second one. Each UpdatableAndDeletable observes the same BodyChunk.lastContactPoint
        // independently, while all spawned DustPuffs advance only once per room tick.
        public int SpawnerCount;
        public double LastTime=-1,Carry; public uint Rng=1; public bool Active;
    }
    private readonly DecorRoofDustState decorRoofDust=new();

    // BackgroundScene shaders are special: they may only draw where the Level texture is sky.
    // This small source shader keeps that exact room-geometry clipping and implements the shader
    // equations needed by the generic AboveClouds/RoofTop layers used below. Cloud branches are
    // direct HLSL translations of Futile/Cloud and Futile/CloudDistant's core equations.
    [StructLayout(LayoutKind.Sequential)]
    private struct DecorBgVertex
    {
        public Vector2 Position,UV,ScreenUV; public Vector4 Color;
        public DecorBgVertex(Vector2 p,Vector2 uv,Vector2 suv,Vector4 c){Position=p;UV=uv;ScreenUV=suv;Color=c;}
    }
    private const int DecorBgSlots=2048;
    private Shader decorBgVs,decorBgPs; private Pipeline decorBgPipe,decorBgAddPipe; private ResourceLayout decorBgLayout;
    private DeviceBuffer decorBgVb,decorBgIb; private readonly DeviceBuffer[] decorBgGlobals=new DeviceBuffer[DecorBgSlots];
    private sealed class DecorBgSetSlot
    {
        public ResourceSet Set;
        public TextureView Main,Level,Grab,Noise,Clouds,Pal,GameplayRipple,Snow,Ripple,Terrain;
        public bool Matches(TextureView main,TextureView level,TextureView grab,TextureView noise,TextureView clouds,TextureView pal,TextureView gameplay,TextureView snow,TextureView ripple,TextureView terrain)
            =>ReferenceEquals(Main,main)&&ReferenceEquals(Level,level)&&ReferenceEquals(Grab,grab)&&ReferenceEquals(Noise,noise)&&ReferenceEquals(Clouds,clouds)&&ReferenceEquals(Pal,pal)&&ReferenceEquals(GameplayRipple,gameplay)&&ReferenceEquals(Snow,snow)&&ReferenceEquals(Ripple,ripple)&&ReferenceEquals(Terrain,terrain);
        public void SetKey(TextureView main,TextureView level,TextureView grab,TextureView noise,TextureView clouds,TextureView pal,TextureView gameplay,TextureView snow,TextureView ripple,TextureView terrain)
        {Main=main;Level=level;Grab=grab;Noise=noise;Clouds=clouds;Pal=pal;GameplayRipple=gameplay;Snow=snow;Ripple=ripple;Terrain=terrain;}
    }
    // Resource sets are immutable binding descriptions.  The old path recreated/disposed one for
    // EVERY background/effect sprite EVERY frame.  Reuse the same slot while its bound views are
    // unchanged; only the tiny dynamic uniform buffer is updated.  This preserves draw order and
    // exact shader inputs while removing a huge D3D11/GC hot path in object/effect-heavy rooms.
    private readonly List<DecorBgSetSlot>[] decorBgSetVariants=new List<DecorBgSetSlot>[DecorBgSlots];
    private readonly DecorBgVertex[] decorBgVertexScratch=new DecorBgVertex[4];
    private readonly float[] decorBgGlobalsScratch=new float[24];
    private int decorBgCursor;
    private const string DecorBgHlsl=@"
cbuffer BgGlobals:register(b0){float4 _Meta;float4 _Atmos;float4 _Multiply;float4 _Screen;float4 _SpriteRect;float4 _RoomSpriteRect;};
Texture2D _MainTex:register(t0);Texture2D _LevelTex:register(t1);Texture2D _GrabTexture:register(t2);Texture2D _NoiseTex:register(t3);Texture2D _CloudsTex:register(t4);Texture2D _PalTex:register(t5);Texture2D _GameplayRippleMask:register(t6);Texture2D _SnowTex:register(t7);Texture2D _RippleMask:register(t8);Texture2D _SlopedTerrainMask:register(t9);
SamplerState _Point:register(s0);SamplerState _Linear:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;};struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;o.c=v.c;return o;}
float4 Pal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float2 BgTextCoord(float2 suv){float2 tc=floor(suv*_Screen.xy)/_Screen.xy;return (tc-_RoomSpriteRect.xy)/max(_RoomSpriteRect.zw-_RoomSpriteRect.xy,float2(1e-6,1e-6));}
void SkyClip(float2 suv){float2 tc=BgTextCoord(suv);float4 l=_LevelTex.Sample(_Point,tc);if(all(abs(l.rgb-float3(1,1,1))>.00001))discard;float4 g=_GrabTexture.Sample(_Point,suv);if(g.x>1.0/255.0||g.y!=0||g.z!=0)discard;/* _TerrainMask.cginc BackgroundClip */float4 terrain=_SlopedTerrainMask.Sample(_Point,float2(suv.x,1-suv.y));terrain.r=2-terrain.r*3;if(terrain.r<1)discard;}
float2 RippleRTUV(float2 suv){return float2(suv.x,1.0-suv.y);}
float DefaultSmoothRippleMask(float2 suv){float2 uv=RippleRTUV(suv);float gameplay=smoothstep(0,.2,_GameplayRippleMask.Sample(_Linear,uv).x);float trail=smoothstep(.3,.9,_RippleMask.Sample(_Linear,uv).y);return 1-max(gameplay,trail*.8);}
float4 ApplySmoothRipple(float4 image,float2 suv){float m=DefaultSmoothRippleMask(suv);image.rgb=lerp(float3(.355,.31,.87)*.5,image.rgb,m);image.a*=m;return image;}
float4 ApplySmoothRippleAdditive(float4 image,float2 suv){float m=DefaultSmoothRippleMask(suv);image.rgb=lerp(float3(.355,.31,.87)*.5*image.a,image.rgb,m);image*=m;return image;}
float Overlay(float a,float b){return b>.5?2*a*b:1-2*(1-a)*(1-b);}
float SaltDecodeRG(float2 e){return dot(e,float2(1.0,1.0/255.0));}
float DustGetShadows(float a){a*=255;return (step(round(a),90)*-1+1);}
float SaltDepth(float level){level=saturate(level)*255.0;float sky=step(255.0,level);level-=1.0;float r=fmod(level,30.0);return lerp(r,30.0,sky);}
float SaltILerp(float a,float b,float v){return (v-a)/(b-a);}
float SaltShape(float2 uv,float scale,float offset){float2 suv=abs(abs(uv*1.2)+scale*.5-.65);return min(1-suv.x,1-suv.y);}
float3 SaltFlakeFn(float2 cuv,inout float s,float t){float shp=SaltShape(cuv,s,t);float flk=smoothstep(.88-s*s*.01,.94-s*s*.01,shp);s+=.1+sin((s+t)*1111)*.05;return float3(flk,step(.999999,flk),fmod(s*911,1));}
void SaltGrow(float2 cuv,inout float s,inout float3 f,float t){float2 offset=float2(sin((s+t)*9190),cos((s+t)*1999))*.09;float2 scale=1-float2(sin((s+t)*3130),cos((s+t)*4979))*.14;float3 flk=SaltFlakeFn((cuv+offset)*scale,s,t);f=lerp(f,flk*.25+fmod(s*.25,1),step(.1,flk.x));}
float4 PSMain(VO i):SV_Target
{
  int kind=(int)round(_Meta.x); float rain=_Meta.y,wind=_Meta.z;
  // _RippleClip.cginc default branch. Futile/Spores and SaltFlake/SaltFlakeShadow
  // discard on the normal side wherever GameplayRippleGrab channel Y exceeds .2. SporesSnow
  // deliberately does NOT include _RippleClip.cginc. A black fallback is a no-op when RIPPLE is absent.
  if((kind==8||kind==16||kind==17)&&_GameplayRippleMask.Sample(_Linear,RippleRTUV(i.suv)).g>.2)discard;
  // RoofTopView.DustpuffSpawner explicitly puts both Spores and SporesSnow in Background. Neither
  // source shader calls the BackgroundScene SkyClip path. Salt flakes also own their own clipping.
  if(kind!=8&&kind!=18&&kind!=16&&kind!=17)SkyClip(i.suv);
  if(kind==0){float4 c=_MainTex.Sample(_Linear,i.uv)*i.c;return c;}
  // Futile/Background.shader used by OuterRim/InnerOuterRim sky and Fog; source ends in smoothRippleClip.
  if(kind==19){float4 c=_MainTex.Sample(_Linear,i.uv)*i.c;return ApplySmoothRipple(c,i.suv);}
  if(kind==1){float4 c=_MainTex.Sample(_Linear,i.uv);c.rgb=lerp(c.rgb,_Atmos.rgb,saturate(i.c.r));c*=float4(_Multiply.rgb,1);c.a*=i.c.a;return c;}
  if(kind==2||kind==3)
  {
    float2 sc=float2(i.c.y+i.uv.x-.025*rain*wind*(1-i.c.x),min(.99,i.uv.y));
    float dp,clds,col; float4 outc;
    if(kind==2){float2 off=float2(.5,2.0/3.0)-i.suv;off.y/=2;float h=.5-sin((wind*.07*rain+_NoiseTex.Sample(_Linear,float2(sc.x*1.5,sc.y*.75+i.c.y)).r*2)*6.2831853)*.5;dp=_MainTex.Sample(_Linear,sc+off*.05*h+float2(0,lerp(-1,1,h)*.01)).r;dp=pow(max(dp-.1*h-.15,0),lerp(.2,.35,h*h));dp=min(1,dp+max(0,((1-i.uv.y)-.9)*15));clds=_CloudsTex.Sample(_Linear,float2(sc.x*5/max(.001,i.c.z),sc.y*1.5+rain*wind*.025)+off*.11*dp).r;float c2=_CloudsTex.Sample(_Linear,float2(sc.x*8/max(.001,i.c.z),sc.y*2.5+rain*wind*.018)*lerp(2,1,sin(i.c.x*3.14159))+off*lerp(.1,.2,clds)*dp).r;clds=Overlay(clds,c2);dp=Overlay(dp,clds);float4 mt=_MainTex.Sample(_Linear,sc+off*.15*dp);float n=_NoiseTex.Sample(_Linear,float2((sc.x+off.x*.5*dp)*3,(sc.y+off.y*.5*dp)*1.5)).r;n=.5-sin((wind*.0025*rain+n*2)*6.2831853)*.5;col=pow(mt.g,lerp(1.4,.7,n))*clamp((dp-.3)*6,.5,1);col=Overlay(col,clds);col=saturate(col*1.4);col=lerp(col,.5,clamp(((1-i.uv.y)-lerp(.8,.5,n))*lerp(5,2,n),0,1));outc=lerp(pow(Pal(0,7),lerp(1.6,.4,round(col*4)/4)),_Atmos,i.c.x);clds=lerp(clds,1,col);outc.a=round((pow(saturate(dp),lerp(1.2,.05,clds))*1.25-(1-clds)*.2+n*.05)*3)/3;return outc;}
    float4 mt=_MainTex.Sample(_Linear,sc);dp=mt.r;clds=_CloudsTex.Sample(_Linear,float2(sc.x*5/max(.001,i.c.z),sc.y*1.5+rain*wind*.025)).r;dp=Overlay(dp,clds);col=mt.g*clamp((dp-.3)*6,.5,1);outc=lerp(pow(Pal(0,7),lerp(1.6,.4,round(col*4)/4)),_Atmos,i.c.x);outc.a=round((pow(saturate(dp),lerp(1.2,.05,clds))*1.25-(1-clds)*.2)*3)/3*i.c.a;return ApplySmoothRipple(outc,i.suv);
  }
  // kind 4 = House. The room-owned city palette/apartments lookup is not available to this
  // standalone renderer, so preserve the authored silhouette/depth atmospheric stage here.
  if(kind==4){float4 t=_MainTex.Sample(_Linear,i.uv);if(t.a<=.001)discard;float fog=pow(saturate((1.0/max(.0001,i.c.z))/15.0),.6)*.9;t.rgb=lerp(t.rgb,_Atmos.rgb,fog);t*=_Multiply;return t;}
  // Futile/DistantBkgObjectRepeatHorizontal.shader
  if(kind==5){float2 q=float2((i.uv.x/max(.0001,i.c.z))/max(.0001,i.c.y)+_Meta.w/1400.0+i.c.w,i.uv.y);return _MainTex.Sample(_Linear,q)*_Multiply;}
  // Futile/BkgFloor.shader
  if(kind==6){float useY=i.uv.y*(1-i.c.y);float gd=(1/max(.0001,1-useY))-1;float2 q=float2(i.uv.x+(i.uv.x-.5)*gd+_Meta.w/1400.0,i.uv.y);float4 t=_MainTex.Sample(_Linear,q);float f0=saturate((1/max(.0001,i.c.x))/15.0)*.9;float f1=saturate((1/max(.0001,i.c.y))/15.0)*.9;float fog=lerp(f0,f1,pow(i.uv.y,12));return float4(lerp(t.rgb,_Atmos.rgb,fog),t.a)*_Multiply;}
  // Futile/Dust.shader core
  if(kind==7){float2 sc=float2(i.c.y+i.uv.x-.035*rain*wind*(1-i.c.x),min(.99,i.uv.y));float4 mt=_MainTex.Sample(_Linear,sc);float dp=mt.r;float clds=_CloudsTex.Sample(_Linear,float2(sc.x*5/max(.001,i.c.z),sc.y*1.5+rain*wind*.035)).r;dp=Overlay(dp,clds);dp*=.5-sin((wind*.32*rain+_NoiseTex.Sample(_Linear,float2(sc.x,sc.y*.25+i.c.y)).r*2)*3.14159265*3)*.5;float col=mt.g*clamp((dp-.3)*6,.5,1);float4 o=lerp(pow(Pal(0,7),lerp(1.6,.4,round(col*4)/4)),_Atmos,i.c.x);o.a=round((pow(saturate(dp),lerp(1.2,.05,clds))*1.25-(1-clds)*.2)*3)/3*i.c.a;return ApplySmoothRipple(o,i.suv);}
  // Futile/Spores.shader, used by RoofTopView.DustpuffSpawner.DustPuff. Futile_White
  // contributes geometry only; the source fragment is entirely procedural noise + vertex color.
  if(kind==8){float2 tc=float2(floor(i.suv.x*_Screen.x)/_Screen.x,floor(i.suv.y*_Screen.y+rain*153.2)/_Screen.y);tc-=_RoomSpriteRect.xy;tc/=max(_RoomSpriteRect.zw-_RoomSpriteRect.xy,float2(1e-6,1e-6));tc.y+=.04;float dist=saturate(1-distance(i.uv,float2(.5,.5))*2);float h=sin((1.77*rain+_NoiseTex.Sample(_Linear,float2(tc.x*5.2,rain*-.1+tc.y*2.6)).r*3)*6.2831853)*.5+.5;h*=sin((3.5*rain+_NoiseTex.Sample(_Linear,float2(tc.x*12.2,rain*-.25+tc.y*6.6)).r*3)*6.2831853)*.5+.5;h*=.5+.5*sin((_NoiseTex.Sample(_Linear,i.uv).r+rain)*18.84);h=lerp(h*dist,lerp(h,1,lerp(.3,.8,i.c.a)),dist);float rnd=frac(sin(dot(tc.x,12.98232)+tc.y-_NoiseTex.Sample(_Linear,tc).r)*43758.5453);h-=rnd*lerp(.7,.3,i.c.a);if(h*i.c.a<.35)discard;float k=(h*i.c.a>.5)?0.7:1.0;return float4(i.c.rgb*k,1);}
  // Futile/SporesSnow.shader. _SnowTex is the actual LevelSnowShader intermediate emitted by
  // RainWorldSnowSourceRenderer; vertex-color XY contains the source's camera-0 snow lookup.
  if(kind==18){float snowAlpha=i.c.a*_SnowTex.Sample(_Point,i.c.xy).g;if(snowAlpha<=.00001)discard;float2 tc2=float2(floor(i.suv.x*_Screen.x)/_Screen.x,floor(i.suv.y*_Screen.y+rain)/_Screen.y);tc2-=_RoomSpriteRect.xy;tc2/=max(_RoomSpriteRect.zw-_RoomSpriteRect.xy,float2(1e-6,1e-6));float2 tc=float2(floor(i.suv.x*_Screen.x)/_Screen.x,floor(i.suv.y*_Screen.y+rain*153.2)/_Screen.y);tc-=_RoomSpriteRect.xy;tc/=max(_RoomSpriteRect.zw-_RoomSpriteRect.xy,float2(1e-6,1e-6));tc.y+=.04;float dist=saturate(1-distance(i.uv,float2(.5,.5))*2);float h=sin((1.77*rain+_NoiseTex.Sample(_Linear,float2(tc.x*5.2,rain*-.1+tc.y*2.6)).r*3)*6.2831853)*.5+.5;h*=sin((3.5*rain+_NoiseTex.Sample(_Linear,float2(tc.x*12.2,rain*-.25+tc.y*6.6)).r*3)*6.2831853)*.5+.5;h*=.5+.5*sin((_NoiseTex.Sample(_Linear,i.uv).r+rain)*18.84);h=lerp(h*dist,lerp(h,1,lerp(.3,.8,snowAlpha)),dist);float rnd=frac(sin(dot(tc.x,12.98232)+tc.y-_NoiseTex.Sample(_Linear,tc).r)*43758.5453);h-=rnd*lerp(.7,.3,snowAlpha);float shadows=DustGetShadows(_LevelTex.Sample(_Point,tc2+float2(_Atmos.x*_Atmos.z*(6*h),-_Atmos.y*_Atmos.z*(8*h))).r);float shadow=_NoiseTex.Sample(_Linear,float2(tc2.x*.5+rain*.1*_Multiply.z-.003*6*h,1-tc2.y*.5+rain*.2*_Multiply.z-.003*6*h)).r;shadow=.5+sin(fmod(shadow+rain*.1*_Multiply.z-tc2.y,1)*6.2831853)*.5;shadow=saturate((shadow-.5)*6+.5-_Multiply.x*4);float4 fog=Pal(1,7);float4 snow=_PalTex.Sample(_Point,float2(6*.03333*.9375,.125+.125)),snowLight=_PalTex.Sample(_Point,float2(6*.03333*.9375,.57+.125));snow=lerp(snow,snowLight,(1-shadow)*shadows);snow+=.3;snow=lerp(snow,fog,_Multiply.y*(6.0/30.0));if(h*snowAlpha<.35)discard;if(h*snowAlpha>.5)return float4(snow.rgb*.7+.2,1);return float4(snow.rgb,1);}
  // Watcher/AncientUrbanBuilding.shader. MainTex RGB is authored payload:
  // R=shading, G=layer depth, B=in-light. Vertex color X=atmospheric depth, Y=current layer.
  if(kind==9){float4 tc=_MainTex.Sample(_Point,i.uv);if(tc.a<.9)discard;if(i.c.y<tc.g)discard;float inLight=step(.5,tc.b);float palettePos=3*tc.r-.5+inLight*3;float4 ret=_PalTex.Sample(_Point,float2(20.5/32.0,palettePos/8.0));float4 fogp=_PalTex.Sample(_Point,float2(1.5/32.0,7.5/8.0));float fog=1-_PalTex.Sample(_Point,float2(9.5/32.0,7.5/8.0)).r;float4 p9=_PalTex.Sample(_Point,float2(9.5/32.0,7.5/8.0));if(p9.r==0&&p9.g==0&&p9.b>0)fog=1+p9.b;ret=lerp(ret,fogp,fog);float3 black=_PalTex.Sample(_Point,float2(.5/32.0,7.5/8.0)).rgb*.85;ret=float4(lerp(ret.rgb,black,i.c.x),1)*_Multiply;return ApplySmoothRipple(ret,i.suv);}
  // Watcher/DustGradient.shader used by AncientUrbanView.SmokeGradient.
  if(kind==10){float2 uv=i.uv;if(uv.y>.99)return 0;float gradient=_MainTex.Sample(_Linear,uv).r*1.5;float2 nuv=float2(uv.x*5+i.c.x,uv.y)*3;float2 cuv=nuv;float wo=rain/max(.0001,i.c.z);nuv+=float2(wo*-.001,wo*-.01);cuv+=float2(wo*-.01,wo*-.005);float nt=_NoiseTex.Sample(_Linear,nuv).r*.2;float ct=_CloudsTex.Sample(_Linear,cuv+nt.xx).r;float adj=gradient-(1-ct);adj=floor(adj*12)/12;float4 c=_PalTex.Sample(_Point,float2(1.5/32.0,7.5/8.0));c=float4(lerp(c.rgb,c.rgb*.8,i.c.z),adj)*_Multiply;return ApplySmoothRipple(c,i.suv);}
  // Watcher/OuterRimBackgroundBuilding.shader. Vertex alpha carries atmosphere visibility.
  if(kind==11){float4 tc=_MainTex.Sample(_Point,i.uv);if(tc.a<.01)discard;float fogg=1-i.c.a;fogg*=fogg*fogg*fogg;return lerp(tc*float4(i.c.rgb,1),_Atmos,1-fogg);}
  // Watcher/OuterRimDustGradient.shader.
  if(kind==12){float2 bg=BgTextCoord(i.suv);float curve=1-bg.x;curve*=curve*curve*curve;float alpha=(-i.suv.y+lerp(1.3,.5,1-curve))*2;float nt=_NoiseTex.Sample(_Linear,bg*.5).r*2-1;float2 c0=bg*1.5+float2(-rain,rain*.1)*.25-nt*.1;float2 c1=bg+float2(-rain,rain*.5)*.175+nt*.1;float clouds=max(_CloudsTex.Sample(_Linear,c0).r,_CloudsTex.Sample(_Linear,c1).r);float cc=clouds*1.5-.5;alpha+=clouds*2-1;alpha=floor(alpha*12)/12;cc=lerp(cc,0,smoothstep(0,1,alpha*.5-1));cc=floor(cc*8)/8;return float4(i.c.rgb+cc*.05,alpha);}
  // Watcher/DustDunes.shader. i.c.a is min(depth/fogDepth,1), exactly as DustDune.InitiateSprites.
  if(kind==13){float weird0=_NoiseTex.Sample(_Linear,i.uv*float2(1,.2)*20+i.c.a*100).r;float weird=_NoiseTex.Sample(_Linear,i.uv*float2(1,.2)*20+i.c.a*100+float2(-rain*(1-i.c.a)*2+weird0*.1,0)).r;weird=floor(weird*12)/12;weird=weird*2-1;float middle=i.suv.x-.8;float2 uv=float2(i.uv.x+middle*i.uv.y*.2,i.c.a*.5)+float2(weird,0)*.01*(1-i.c.a);float4 c=_MainTex.Sample(_Linear,uv);float parabola=-4*i.uv.x*i.uv.x+4*i.uv.x;float height=(c.r*.8+.2)*sqrt(max(0,parabola))*1.2;if(i.uv.y>height||i.uv.y<(1-parabola)*.2)discard;float col=_NoiseTex.Sample(_Linear,float2(i.uv.x*5,i.c.a+i.uv.y*middle)).r+weird*.05;col*=height;float bright=c.g;float side=1-i.uv.x;side*=side*side*side*side;bright*=1-side;bright*=saturate(i.c.a*5);bright+=(col*2-1)*.5;bright=floor(bright*7)/7;bright=clamp(bright+.5,0,1.2);bright*=bright;float fogg=1-i.c.a;fogg*=fogg*fogg*fogg;float4 basec=lerp(float4(.5,.5,.5,.5),_Atmos*.5,1-bright);basec=lerp(basec,float4(.5,.5,.5,.5),.5);float4 finalc=lerp(basec,_Atmos,1-fogg);finalc.a*=smoothstep(0,.2,i.uv.x);return finalc;}
  // Watcher/FallingStar.shader. The caller selects the additive pipeline (Blend SrcAlpha One).
  if(kind==14){float4 tc=_MainTex.Sample(_Linear,i.uv);float glow=tc.r,star=tc.g;float4 finalc=float4(.2,1,.2,1)*glow+star*.2*float4(1,0,1,1);float fogg=1-i.c.a;finalc*=fogg*fogg;finalc+=star*.1;float fade=saturate((1-i.c.b)*5);finalc*=fade;finalc*=i.c.g;finalc+=star*.1;return ApplySmoothRippleAdditive(finalc,i.suv);}
  // Watcher/FirmamentCloud.shader.
  if(kind==15){float rnd=frac(i.c.a*3.141592*1000)*2-1;rnd*=.3;float2 winda=rain*float2(-.25+rnd,.25),windb=rain*float2(-.35+rnd,.125);float scale=(1.0/((1+i.c.a)*32))*36;float ca=_CloudsTex.Sample(_Linear,(i.uv*float2(1,1.4)*2+winda*.25)*scale+float2(0,i.c.a*1000)).r;float2 tuv=i.uv*float2(1.5,1)-float2(ca*.25,0);tuv.x=clamp(tuv.x,0,.99);tuv.y*=lerp(1,1.2,i.c.a);float4 c=_MainTex.Sample(_Linear,tuv);float shading=c.g,alpha=c.r;float cb=_CloudsTex.Sample(_Linear,(i.uv*float2(1,1.4)*5+winda*.5+shading*.25)*scale).r;float cc=_CloudsTex.Sample(_Linear,(i.uv*float2(1,1.4)*8+windb*.5+shading*.25)*scale).r;shading=shading*2-1;if(shading>0)shading*=1.5;shading=saturate(cc+shading*.6);shading=sqrt(shading);shading=floor(shading*6)/6;alpha=floor(alpha*16)/16;float dist=i.c.a*1.7-.45;float parab=-4*dist*dist+4*dist;parab=saturate(1-parab);float fog=(1-parab)*.25;shading=lerp(shading,.8,.4);shading*=smoothstep(1,.5,i.c.a);shading=lerp(shading*shading,shading,.5);alpha*=lerp(smoothstep(1,.5,i.c.a),1,.5);return float4(lerp(lerp(_Atmos.rgb*.2,float3(.8,.8,.8),shading),_Atmos.rgb,1-fog),alpha);}
  // Watcher/SaltFlake.shader. kind 16=main, kind 17=shadow keyword. Source vertex output remaps
  // ComputeScreenPos through _spriteRect before sampling _LevelTex; _RoomSpriteRect carries that camera rect.
  if(kind==16||kind==17){float seed=SaltDecodeRG(i.c.xy);float2 saltTc=(i.suv-_RoomSpriteRect.xy)/max(_RoomSpriteRect.zw-_RoomSpriteRect.xy,float2(1e-6,1e-6));if(i.c.a==0&&SaltDepth(_LevelTex.Sample(_Point,saltTc).r)<30)discard;float2 uv=i.uv,cuv=uv*2-1;float t=seed*11111,nt=fmod(t*.03,1);float tiny=_NoiseTex.Sample(_Linear,uv*1.66666+nt).r;float noise=_NoiseTex.Sample(_Linear,uv*.22+nt).r;float noise1=_NoiseTex.Sample(_Linear,uv*.10+nt+float2(.91,.14)).r;float2 nrm=length(cuv)>.000001?normalize(cuv):float2(0,0);float2 bigUV=cuv*(1.2+nt*.2)+nrm*step(.5,noise1)*.2;float big=min(1-abs(bigUV.x),1-abs(bigUV.y));float bfw=abs(sin(saturate(big)*20));bfw*=step((1-big)*.5+tiny*.2,noise);bfw*=tiny;if(kind==17){float fm=step(.1,bfw);return float4(fm*(1.0/255.0),0,0,fm);}
    float ss=.008;float3 shp=float3(0,0,0);[unroll]for(int j=0;j<12;j++)SaltGrow(cuv,ss,shp,t);ss=48.89;SaltGrow(cuv,ss,shp,t);float shine=smoothstep(.88,1,sin((shp.z*10+shp.x*2-4.4)*step(.001,shp.x)-(rain+seed)*6+uv.y+uv.x*2+noise1*4));float3 sky=_PalTex.Sample(_Point,float2(20.0/32.0,5.0/8.0)).rgb;float3 cd=lerp(_PalTex.Sample(_Point,float2(10.0/32.0,7.0/8.0)).rgb,sky,.75);float3 cl=lerp(_PalTex.Sample(_Point,float2(1.5/32.0,7.5/8.0)).rgb,float3(1,1,1),.5);float dd=saturate(distance(cd,cl)*4);cd=lerp(cd*.125,cd,dd);float grey=lerp(0,.7,step(.7,smoothstep(0,.55,bfw))*big);grey=lerp(grey,saturate(SaltILerp(0,.7,shp.x)*1.3),step(.001,shp.x));float3 g3=float3(grey,grey,grey);g3=lerp(g3,cl*1.9+.3,shine*step(.01,grey));return float4(lerp(cd,cl,g3),step(.001,grey));}
  float4 t=_MainTex.Sample(_Linear,i.uv);if(t.a<=.001)discard;t.rgb=lerp(t.rgb,_Atmos.rgb,saturate(i.c.r));t*=_Multiply;return t;
}";

    private void InitDecorationEffectsRuntime(OutputDescription output)
    {
        decorBgVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(DecorBgHlsl,"VSMain","vs_5_0"),"VSMain"));
        decorBgPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(DecorBgHlsl,"PSMain","ps_5_0"),"PSMain"));
        var vl=new VertexLayoutDescription(new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        decorBgLayout=f.CreateResourceLayout(new ResourceLayoutDescription(new ResourceLayoutElementDescription("BgGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_CloudsTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_GameplayRippleMask",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_SnowTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_RippleMask",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_SlopedTerrainMask",ResourceKind.TextureReadOnly,ShaderStages.Fragment),new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{decorBgLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{decorBgVs,decorBgPs}),Outputs=output};
        decorBgPipe=f.CreateGraphicsPipeline(ref pd);pd.BlendState=BlendStateDescription.SingleAdditiveBlend;decorBgAddPipe=f.CreateGraphicsPipeline(ref pd);decorBgVb=f.CreateBuffer(new BufferDescription((uint)(DecorBgSlots*4*Marshal.SizeOf<DecorBgVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));decorBgIb=f.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));gd.UpdateBuffer(decorBgIb,0,new ushort[]{0,1,2,0,2,3});
        // 0.3.445: per-draw uniforms are allocated lazily. A simple room no longer pays for 2048
        // D3D11 constant buffers before the first effect sprite exists.
    }
    private void BeginDecorationEffectsFrame(){decorBgCursor=0;}
    private void DisposeDecorationEffectsRuntime(){foreach(var variants in decorBgSetVariants)if(variants!=null)foreach(var s in variants)try{s?.Set?.Dispose();}catch{}foreach(var b in decorBgGlobals)try{b?.Dispose();}catch{}try{decorBgIb?.Dispose();}catch{}try{decorBgVb?.Dispose();}catch{}try{decorBgAddPipe?.Dispose();}catch{}try{decorBgPipe?.Dispose();}catch{}try{decorBgLayout?.Dispose();}catch{}try{decorBgVs?.Dispose();}catch{}try{decorBgPs?.Dispose();}catch{}}

    private void DecorationEffectAtlasNames(IntegratedDevToolsState state,HashSet<string> wanted)
    {
        if(state?.Effects==null)return;
        bool P(string n)=>DecorEffectPresent(state,n);
        bool E(string n)=>DecorEffectAmount(state,n)>0f;
        if(E("SkyDandelions"))wanted.Add("SkyDandelion");
        if(E("ZeroGSpecks"))wanted.Add("pixel");
        if(E("CorruptionSpores")||E("Sentient Rot Spores"))for(int i=1;i<15;i++)wanted.Add("Pebble"+i.ToString(CultureInfo.InvariantCulture));
        // MoreSlugcats.ColdRoom.ColdBreath uses Pebble1..9 for 80% of breaths.
        // Coldness is presence-gated in Room.Loaded, so preload these even when amount == 0.
        if(P("Coldness"))for(int i=1;i<=9;i++)wanted.Add("Pebble"+i.ToString(CultureInfo.InvariantCulture));
        if(P("AboveCloudsView")){foreach(string n in new[]{"AtC_NightSky","AtC_DuskSky","AtC_Sky","clouds1","clouds2","clouds3","cloudstexture","flyingClouds1","AtC_Light1","AtC_Light2","AtC_Light3"})wanted.Add(n);for(int i=1;i<=6;i++)wanted.Add("AtC_Structure"+i);for(int i=1;i<=9;i++)wanted.Add("AtC_Spire"+i);}
        if(P("PinkSky")){foreach(string n in new[]{"AtC_NightSky","AtC_DuskSky","pnk_sky","pnk_fog","pnk_sun","pnk_structure1","pnk_structure2","pnk_structure3","clouds1","clouds2","clouds3","cloudstexture","flyingClouds1","AtC_Spire1"})wanted.Add(n);}
        if(P("RoofTopView")){foreach(string n in new[]{"Rf_Sky","Rf_DuskSky","Rf_NightSky","floor","Rf_Rubble","Rf_HoleFix","RF_CityA","RF_CityB","RF_CityC","city1","city2","city3","smoke1","Futile_White"})wanted.Add(n);}
        if(P("Ancient Urban View")){wanted.Add("au_sky");wanted.Add("au_dustgradient");wanted.Add("smoke1");wanted.Add("cloudstexture");for(int i=0;i<16;i++)wanted.Add("au_buildingp_"+i.ToString(CultureInfo.InvariantCulture));}
        if(P("Inner Outer Rim View")){wanted.Add("otr_sky");wanted.Add("otr_bigtube");}
        if(P("Outer Rim View")){foreach(string n in new[]{"otr_sky","au_dustgradient","otr_dustdunes","otr_starcatcher1","otr_starcatcher2","otr_fallingstar","otr_firmamentcloud","cloudstexture"})wanted.Add(n);}
        if(P("Dustpuffs")||P("SandPuffs")||P("Salt Flakes")||P("Coldness"))wanted.Add("Futile_White");
        // OverseerImage.HoloImage constructor loads all three MSC advertisement projection atlases.
        // The effect amount is only a >0 spawn gate in Overseer.Update; it never scales opacity.
        if(E("Advertisements")){wanted.Add("ADS_PROJ");wanted.Add("MOONAI_PROJ");wanted.Add("MOONAI_PROJ-SAINT");}
    }

    // Room.UpdateWindDirection source port. A placed WindDirection object wins completely over
    // the room effect; otherwise effect[0] is angle turns and effect[1] is strength*200.
    private static Vector2 DecorWindDirection(IntegratedDevToolsState state)
    {
        if(state?.Objects!=null)
        {
            IntegratedDevToolsState.ObjectInstance po=null;
            if(ReferenceEquals(IntegratedDevToolsRuntime.State,state))
            {
                var windObjects=IntegratedDevToolsRuntime.GetObjects("WindDirection");
                if(windObjects.Count>0)po=windObjects[windObjects.Count-1]; // source semantics: last placed object wins
            }
            else foreach(var candidate in state.Objects)if(candidate!=null&&candidate.Type.Equals("WindDirection",StringComparison.OrdinalIgnoreCase))po=candidate;
            if(po!=null)
            {
                Vector2 h=po.Handle;
                if(!po.HasPrimaryHandle&&h.LengthSquared()<.000001f)h=new Vector2(FieldFloat(po,"handlePos.x",0f),FieldFloat(po,"handlePos.y",100f));
                return h;
            }
        }
        var e=DecorEffect(state,"WindDirection");if(e==null)return Vector2.Zero;
        float angle=e.Amount*360f, strength=e.ExtraAmounts!=null&&e.ExtraAmounts.Length>0?e.ExtraAmounts[0]:0f;
        float r=angle*MathF.PI/180f;return new Vector2(MathF.Sin(r),MathF.Cos(r))*(strength*200f);
    }

    private static float DecorSCurve(float x,float k)
    {
        // RWCustom.Custom.SCurve() literal source port. Lightning relies on this exact rational
        // curve before pow(intensity,10) chooses bkgGradient[0/1]; the previous power-ratio
        // approximation compressed high intensities and almost completely suppressed the green
        // bkgGradient[1] flash (0.211764708, 1, 0.223529413).
        x=x*2f-1f;
        if(x<0f)
        {
            x=MathF.Abs(1f+x);
            return k*x/(k-x+1f)*.5f;
        }
        k=-1f-k;
        return .5f+k*x/(k-x+1f)*.5f;
    }
    private static int DecorInt(ref uint r,int min,int max){if(max<=min)return min;return min+(int)(Next01(ref r)*(max-min));}
    private static Vector4 DecorColor(float r,float g,float b,float a=1)=>new(r,g,b,a);
    private static bool DecorHasAnySolidTile(LevelDocument doc,int x,int y)
    {
        // AImapper.TerrainProximityMapper uses Room.HasAnySolid(), not slope hulls.
        // Room.HasAnySolid = Tile.Solid || TerrainManager.ObstructsTile.
        return RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y)==1 || RainWorldTerrainRuntime.ObstructsTile(doc,x,y);
    }
    private static float DecorTerrainProximity(LevelDocument doc,Vector2 p,int max=12)
    {
        int tx=(int)MathF.Floor(p.X/20f),ty=(int)MathF.Floor(p.Y/20f);
        if(DecorHasAnySolidTile(doc,tx,ty))return 0;
        // TerrainProximityMapper is a cardinal flood/BFS. For the small <2 gate used by
        // GenericZeroGSpeck, Manhattan distance to the nearest HasAnySolid tile is exact.
        for(int d=1;d<=max;d++)for(int dx=-d;dx<=d;dx++)
        {
            int dy=d-Math.Abs(dx);
            if(DecorHasAnySolidTile(doc,tx+dx,ty+dy)||DecorHasAnySolidTile(doc,tx+dx,ty-dy))return d;
        }
        return max;
    }
    private static bool DecorFrontGeometryOccludesPoint(LevelDocument doc,Vector2 p)
    {
        int x=(int)MathF.Floor(p.X/20f),y=(int)MathF.Floor(p.Y/20f);
        int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);
        if(t==1||t==7||t==8||t==9||RainWorldTerrainRuntime.ObstructsTile(doc,x,y))return true;
        if(t<2||t>5)return false;
        // editor/Rain World slope tile orientations. This is only a FINAL-DRAW occlusion test;
        // GenericZeroGSpeck physics still uses AImap terrain proximity exactly as the Assembly does.
        float lx=p.X-x*20f,ly=p.Y-y*20f;
        float surface=(t==2||t==5)?lx:20f-lx;
        return (t==2||t==3)?ly<=surface:ly>=surface;
    }

    private void ResetDecorLightningSource(DecorLightningState st,DecorLightningSource s,float cycleBoost)
    {
        s.Wait=(int)(Lerp(10f,s.IsBackground?120f:440f,Next01(ref st.Rng))*Lerp(1.5f,1f,st.Amount)*(1f-cycleBoost));s.FrontShowInBackground=Next01(ref st.Rng)<1f/3f;
        if(s.IsBackground){s.Distance=Lerp(Lerp(1f,.5f,st.Amount),1f,MathF.Pow(Next01(ref st.Rng),Lerp(.5f,2f,st.Amount)));s.Power=Next01(ref st.Rng);}else{s.Distance=Lerp(Lerp(.25f,0f,st.Amount),.25f,MathF.Pow(Next01(ref st.Rng),Lerp(.5f,2f,st.Amount)));s.Power=Lerp(.7f,1f,Next01(ref st.Rng));}
        s.Pan=Lerp(-1f,1f,Next01(ref st.Rng));s.Pan=Lerp(s.Pan,0f,(1f-s.Distance)*MathF.Pow(Next01(ref st.Rng),.5f));s.ThunderLength=DecorInt(ref st.Rng,1,Math.Max(2,(int)Lerp(10,32,s.Power)));
    }
    private void StepDecorLightningSource(DecorLightningState st,DecorLightningSource s,float cycleBoost,float extraLoud)
    {
        st.BackgroundNoise=Math.Max(st.BackgroundNoise,MathF.Pow(s.NoiseCounter,1.4f)*MathF.Pow(InverseLerp(.1f,.7f,s.NoiseLevel),.5f));if(s.NoiseCounter>0)s.NoiseCounter=Math.Max(0,s.NoiseCounter-.008333334f);else s.NoiseLevel=0;
        s.RandomLevelChange--;if(s.RandomLevelChange<1){s.RandomLevelChange=DecorInt(ref st.Rng,1,6);s.RandomLevel=Next01(ref st.Rng);}if(s.Wait>0){s.Wait--;if(s.Wait<1){s.Thunder=s.ThunderLength;if((!s.IsBackground||Next01(ref st.Rng)*.5f<s.Power*(1-s.Distance))&&!st.BackgroundOnly)s.Sounds.Add(new DecorLightningThunder{CountDown=(int)(s.Distance*100),Distance=s.Distance,Power=s.Power,Pan=s.Pan});}}else{s.Thunder--;if(s.Thunder<1)ResetDecorLightningSource(st,s,cycleBoost);}
        DecorLightningThunder nearest=null;int nearestN=int.MaxValue;for(int i=s.Sounds.Count-1;i>=0;i--){var q=s.Sounds[i];q.CountDown--;if(q.CountDown<nearestN){nearest=q;nearestN=q.CountDown;}if(q.CountDown<10&&!st.BackgroundOnly)st.ScreenShake=Math.Max(st.ScreenShake,MathF.Pow((1-q.Distance)*q.Power*st.Amount,3)*Lerp(0,.9f*InverseLerp(.5f,1,st.Amount),InverseLerp(10,0,q.CountDown)));if(q.CountDown<1&&!st.BackgroundOnly){float vol=(1-q.Distance)*q.Power*MathF.Pow(InverseLerp(.2f,1,st.Amount),1.3f);s.NoiseCounter=1;s.NoiseLevel=vol;if(extraLoud>0)st.ExtraLoudPulse=Math.Max(st.ExtraLoudPulse,vol*extraLoud);s.Sounds.RemoveAt(i);}}
        if(nearest!=null){s.LoopVol=Lerp(s.LoopVol,(1-nearest.Distance)*nearest.Power*st.Amount,.2f);s.LoopPitch=Lerp(s.LoopPitch,Lerp(.5f,2,InverseLerp(40,5,nearestN)),.2f);s.LoopPan=Lerp(s.LoopVol,nearest.Pan,.2f);}else{s.LoopVol=Lerp(s.LoopVol,(1-s.Distance)*s.Power*st.Amount*InverseLerp(40,5,s.Wait),.04f);s.LoopPitch=Lerp(s.LoopPitch,1,.5f);s.LoopPan=Lerp(s.LoopVol,s.Pan,.1f);}s.LastIntensity=s.Intensity;s.Intensity=s.Thunder>=1?MathF.Pow(s.RandomLevel,Lerp(3,.1f,MathF.Sin((1-s.Thunder/(float)Math.Max(1,s.ThunderLength))*MathF.PI))):0;if(cycleBoost>0)s.Intensity=Lerp(s.Intensity,Next01(ref st.Rng),cycleBoost);
    }
    private float DecorLightningLight(DecorLightningSource s,bool bkgOnly,ref uint rng,float timeStacker){if(!s.IsBackground&&bkgOnly)return 0;float n=Lerp(s.LastIntensity,s.Intensity,timeStacker);if(Next01(ref rng)<1f/3f)n=Lerp(n,Next01(ref rng)<.5f?1:0,Next01(ref rng)*n);return DecorSCurve(n,.5f);}
    // Lightning is not drawable. RoomCamera.DrawUpdate consumes it before LevelColor:
    // CurrentLightLevel changes the camera light and CurrentBackground/FogColor replace palette 0,7/1,7.
    internal bool PrepareLightningRoomCamera(LevelDocument doc,IntegratedDevToolsState state,RuntimeAtmosphereLayer at,byte[] basePal,out bool bkgOnly,out float currentLight,out Vector4 background,out Vector4 fogColor)
    {
        bkgOnly=false;currentLight=1f;background=PalettePixel(basePal,0,7);fogColor=PalettePixel(basePal,1,7);
        var fx=state?.Effects?.FirstOrDefault(e=>e!=null&&e.Amount>0f&&(e.Type.Equals("Lightning",StringComparison.OrdinalIgnoreCase)||e.Type.Equals("BkgOnlyLightning",StringComparison.OrdinalIgnoreCase)));
        float a=fx?.Amount??0f;bkgOnly=fx!=null&&fx.Type.Equals("BkgOnlyLightning",StringComparison.OrdinalIgnoreCase);float extra=CBEffectAmount(state,"ExtraLoudThunder");
        if(a<=0){decorLightning.Amount=-1;decorLightning.LastTime=-1;decorLightning.Carry=0;decorLightning.Front.Sounds.Clear();decorLightning.Back.Sounds.Clear();return false;}
        if(decorLightning.Amount<0||MathF.Abs(decorLightning.Amount-a)>.0001f||decorLightning.BackgroundOnly!=bkgOnly){decorLightning.Amount=a;decorLightning.BackgroundOnly=bkgOnly;decorLightning.Rng=StableStringHash("Lightning:"+a.ToString("R",CultureInfo.InvariantCulture)+":"+bkgOnly);decorLightning.Front.Wait=decorLightning.Back.Wait=0;ResetDecorLightningSource(decorLightning,decorLightning.Front,0);ResetDecorLightningSource(decorLightning,decorLightning.Back,0);decorLightning.LastTime=-1;decorLightning.Carry=0;}
        double now=at?.RuntimeTime??0;if(decorLightning.LastTime<0)decorLightning.LastTime=now;decorLightning.Carry+=Math.Clamp(now-decorLightning.LastTime,0,.25)*40;decorLightning.LastTime=now;int n=Math.Min(10,(int)decorLightning.Carry);decorLightning.Carry-=n;decorLightning.ScreenShake=decorLightning.BackgroundNoise=decorLightning.ExtraLoudPulse=0;
        for(int i=0;i<n;i++){StepDecorLightningSource(decorLightning,decorLightning.Front,0,extra);StepDecorLightningSource(decorLightning,decorLightning.Back,0,extra);}
        uint rr=decorLightning.Rng;float ts=Math.Clamp((float)decorLightning.Carry,0f,1f);
        // Lightning.cs calls LightIntensity independently for every RoomCamera query; preserve that
        // repeated random flicker instead of caching one front/back sample for all three outputs.
        float frontLight=DecorLightningLight(decorLightning.Front,bkgOnly,ref rr,ts);
        currentLight=Lerp(-1,1,frontLight*a*MathF.Pow(InverseLerp(1.1f,0,decorLightning.Back.Distance)*decorLightning.Back.Power,.4f));
        float bgBack=DecorLightningLight(decorLightning.Back,bkgOnly,ref rr,ts);
        float bgNum=decorLightning.Front.FrontShowInBackground?Math.Max(bgBack,DecorLightningLight(decorLightning.Front,bkgOnly,ref rr,ts)):bgBack;
        string roomName=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"");
        string regionName=(roomName.Split('_').FirstOrDefault()??string.Empty);
        // Lightning ctor checks region.name.Length==4 && StartsWith("WSK"). Rain World room names
        // carry their region token before the first underscore, so use that token rather than the
        // whole room filename (which would incorrectly whiten every room merely starting WSK...).
        bool wsk=regionName.Length==4&&regionName.StartsWith("WSK",StringComparison.OrdinalIgnoreCase);
        Vector4 grad0=wsk?Vector4.One:DecorColor(.196078435f,.235294119f,.784313738f);
        Vector4 grad1=wsk?Vector4.One:DecorColor(.211764708f,1,.223529413f);
        Vector4 bgGrad=MathF.Floor(MathF.Pow(bgNum,10)*2f)>=1?grad1:grad0;float bgBlend=MathF.Pow(MathF.Pow(bgNum,3)*InverseLerp(1.1f,0,decorLightning.Back.Distance)*decorLightning.Back.Power*a,1.2f);background=Lerp(PalettePixel(basePal,0,7),bgGrad,Math.Clamp(bgBlend,0,1));
        float fogFrontPick=DecorLightningLight(decorLightning.Front,bkgOnly,ref rr,ts),fogBackPick=DecorLightningLight(decorLightning.Back,bkgOnly,ref rr,ts);float fogPick=Math.Max(fogFrontPick*.5f,fogBackPick);Vector4 fogGrad=MathF.Floor(MathF.Pow(fogPick,10)*2f)>=1?grad1:grad0;
        float fogFront=DecorLightningLight(decorLightning.Front,bkgOnly,ref rr,ts),fogBack=DecorLightningLight(decorLightning.Back,bkgOnly,ref rr,ts);float fogN=.5f*MathF.Pow(fogFront*InverseLerp(1.1f,0,decorLightning.Front.Distance)*decorLightning.Front.Power,1.5f)+.5f*MathF.Pow(fogBack*InverseLerp(1.1f,0,decorLightning.Back.Distance)*decorLightning.Back.Power,1.2f);fogColor=Lerp(PalettePixel(basePal,1,7),fogGrad,Math.Clamp(fogN*a,0,1));
        decorLightning.Rng=rr;
        RuntimeObjectLog.WriteOnceInterpolated("RENDER",bkgOnly?"BkgOnlyLightning":"Lightning","RoomEffect","Lightning.cs + RoomCamera.cs",$"0.3.315 LightningSource source parity: exact RWCustom.Custom.SCurve restores the high-intensity green flash bkgGradient[1]=(0.211764708,1,0.223529413); sky/fog palette + camera light remain source-driven; normal Lightning additionally gets RoomCamera LightBloom, BkgOnlyLightning never does; WSK gradient={(wsk?"white":"blue/green")}; ExtraLoudThunder remains audio-only; shake={decorLightning.ScreenShake:0.###}");return true;
    }

    private DecorGreenSpark NewGreenSpark(ref uint rng,Vector2 p)
    {
        var s=new DecorGreenSpark{Pos=p,LastPos=p,LastLastPos=p,LifeTime=Lerp(600,1200,Next01(ref rng)),Rng=XorShift(ref rng)|1};if(Next01(ref s.Rng)<.4f)s.Depth=0;else if(Next01(ref s.Rng)<.3f)s.Depth=-.5f*Next01(ref s.Rng);else s.Depth=MathF.Pow(Next01(ref s.Rng),1.5f)*3;s.Dir=Vector2.Zero;return s;
    }
    private static bool DecorFirstSolidTile(LevelDocument doc,Vector2 from,Vector2 to,out int hitX,out int hitY)
    {
        int x0=(int)MathF.Floor(from.X/20f),y0=(int)MathF.Floor(from.Y/20f),x1=(int)MathF.Floor(to.X/20f),y1=(int)MathF.Floor(to.Y/20f);
        int x=x0,y=y0,dx=Math.Abs(x1-x0),sx=x0<x1?1:-1,dy=-Math.Abs(y1-y0),sy=y0<y1?1:-1,err=dx+dy;
        while(true){if(!(x==x0&&y==y0)&&WorldSolid(doc,new Vector2(x*20+10,y*20+10))){hitX=x;hitY=y;return true;}if(x==x1&&y==y1)break;int e2=err*2;if(e2>=dy){err+=dy;x+=sx;}if(e2<=dx){err+=dx;y+=sy;}}
        if(WorldSolid(doc,to)){hitX=x1;hitY=y1;return true;}hitX=hitY=0;return false;
    }
    private static bool DecorSweepPointRect(Vector2 from,Vector2 to,float left,float bottom,float right,float top,out Vector2 hit,out Vector2 normal)
    {
        Vector2 d=to-from,nrm=Vector2.Zero;float enter=0f,exit=1f;
        bool Axis(float p,float v,float lo,float hi,Vector2 nLo,Vector2 nHi)
        {
            if(MathF.Abs(v)<1e-6f)return p>=lo&&p<=hi;
            float a=(lo-p)/v,b=(hi-p)/v;Vector2 na=nLo,nb=nHi;if(a>b){(a,b)=(b,a);(na,nb)=(nb,na);}if(a>enter){enter=a;nrm=na;}exit=Math.Min(exit,b);return enter<=exit;
        }
        if(!Axis(from.X,d.X,left,right,new Vector2(-1,0),new Vector2(1,0))||!Axis(from.Y,d.Y,bottom,top,new Vector2(0,-1),new Vector2(0,1))||enter<0||enter>1){hit=from;normal=Vector2.Zero;return false;}
        hit=from+d*enter;normal=nrm;return true;
    }
    private static bool DecorGreenSparkCollision(LevelDocument doc,Vector2 from,Vector2 to,out Vector2 hit,out Vector2 normal)
    {
        if(!DecorFirstSolidTile(doc,from,to,out int tx,out int ty)){hit=from;normal=Vector2.Zero;return false;}
        // GreenSpark uses TileRect(first solid).Grow(2f) before Custom.RectCollision.
        return DecorSweepPointRect(from,to,tx*20f-2f,ty*20f-2f,(tx+1)*20f+2f,(ty+1)*20f+2f,out hit,out normal);
    }
    private void AddGreenSpark(LevelDocument doc,DecorGreenSparkState st,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        int rw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),rh=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));bool bottom=Next01(ref st.Rng)>=rh/(float)rw;int tx,ty;if(bottom){tx=DecorInt(ref st.Rng,0,rw);ty=0;}else{tx=rw;ty=DecorInt(ref st.Rng,0,rh);}Vector2 p=new(tx*20+10,ty*20+10);if(WorldSolid(doc,p)||(at?.Water?.PointSubmerged(p)??(doc.HasWater&&p.Y<(doc.WaterLevel*20+10))))return;Vector2 center=new(rw*10,rh*10);for(int k=0;k<10&&p.X>cx-200&&p.X<cx+W+200&&p.Y>cy-200&&p.Y<cy+H+200;k++)p+=SafeNormalize(p-center,Vector2.UnitX)*100;st.Sparks.Add(NewGreenSpark(ref st.Rng,p));
    }
    private bool RenderGreenSparks(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal,IntegratedDevToolsState state,bool itemsLayer,bool advance)
    {
        float amount=CBEffectAmount(state,"GreenSparks");
        if(amount<=0){if(advance){decorGreenSparks.Sparks.Clear();decorGreenSparks.Amount=-1;decorGreenSparks.LastTime=-1;decorGreenSparks.Carry=0;}return false;}
        int rw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),rh=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));
        int target=Math.Clamp((int)(rw*rh*Lerp(0,.1f,amount)),1,300);
        if(advance)
        {
            if(decorGreenSparks.Amount<0||MathF.Abs(decorGreenSparks.Amount-amount)>.0001f)
            {
                decorGreenSparks.Sparks.Clear();decorGreenSparks.Amount=amount;decorGreenSparks.Target=target;
                decorGreenSparks.Rng=StableStringHash("GreenSparks:"+(doc.FilePath??"")+":"+amount.ToString("R",CultureInfo.InvariantCulture));
                decorGreenSparks.Wind=Vector2.Zero;
                // Room.NowViewed source loop uses a floating upper bound, so a fractional positive
                // count executes one final iteration (equivalent to ceiling).
                int initial=(int)MathF.Ceiling(rw*rh*amount/50f);
                for(int i=0;i<initial;i++)
                {
                    Vector2 q=new(Next01(ref decorGreenSparks.Rng)*rw*20,Next01(ref decorGreenSparks.Rng)*rh*20);
                    if(!WorldSolid(doc,q)&&MathF.Pow(Next01(ref decorGreenSparks.Rng),Math.Max(0,1-amount))>DecorTerrainProximity(doc,q)*.05f)
                        decorGreenSparks.Sparks.Add(NewGreenSpark(ref decorGreenSparks.Rng,q));
                }
                decorGreenSparks.LastTime=-1;decorGreenSparks.Carry=0;
            }
            decorGreenSparks.Target=target;
            double now=at?.RuntimeTime??0;if(decorGreenSparks.LastTime<0)decorGreenSparks.LastTime=now;
            decorGreenSparks.Carry+=Math.Clamp(now-decorGreenSparks.LastTime,0,.25)*40;decorGreenSparks.LastTime=now;
            int steps=Math.Min(10,(int)decorGreenSparks.Carry);decorGreenSparks.Carry-=steps;
            for(int z=0;z<steps;z++)
            {
                for(int i=decorGreenSparks.Sparks.Count-1;i>=0;i--)
                {
                    var s=decorGreenSparks.Sparks[i];
                    // GreenSparks.Update applies owner wind before the GreenSpark update.
                    s.Vel+=decorGreenSparks.Wind*.2f;
                    s.Vel*=.99f;
                    s.Vel+=new Vector2(-.11f,Lerp(-.1f,.05f,InverseLerp(0,.5f,s.Life)));
                    s.Vel+=s.Dir*.2f;
                    s.Dir=SafeNormalize(s.Dir+RandomUnit(ref s.Rng)*.6f,Vector2.UnitX);
                    s.Life-=1f/Math.Max(1,s.LifeTime);
                    s.LastLastPos=s.LastPos;s.LastPos=s.Pos;s.Pos+=s.Vel/(s.Depth+1f);
                    if(MathF.Abs(s.Depth)<.0001f)
                    {
                        if(WorldSolid(doc,s.Pos))
                        {
                            s.Life-=.025f;
                            if(!WorldSolid(doc,s.LastPos))
                            {
                                if(DecorGreenSparkCollision(doc,s.LastPos,s.Pos,out Vector2 hit,out Vector2 normal))
                                {
                                    s.Pos=hit;
                                    if(normal.X<0)s.Vel.X=MathF.Abs(s.Vel.X)*.3f;else if(normal.X>0)s.Vel.X=-MathF.Abs(s.Vel.X)*.3f;
                                    else if(normal.Y<0)s.Vel.Y=MathF.Abs(s.Vel.Y)*.3f;else if(normal.Y>0)s.Vel.Y=-MathF.Abs(s.Vel.Y)*.3f;
                                }
                            }
                            else s.Pos.Y=MathF.Floor(s.Pos.Y/20)*20+20;
                        }
                        if(at?.Water!=null&&at.Water.PointSubmerged(s.Pos)){s.Pos.Y=at.Water.DetailedWaterLevel(s.Pos);s.Life-=.025f;}
                    }
                    float dx=s.Pos.X<0?-s.Pos.X:s.Pos.X>rw*20?s.Pos.X-rw*20:0,dy=s.Pos.Y<0?-s.Pos.Y:s.Pos.Y>rh*20?s.Pos.Y-rh*20:0;
                    if(s.Life<0||(MathF.Sqrt(dx*dx+dy*dy)>100&&!(s.Pos.X>cx-400&&s.Pos.X<cx+W+400&&s.Pos.Y>cy-400&&s.Pos.Y<cy+H+400)))
                        decorGreenSparks.Sparks.RemoveAt(i);
                }
                if(decorGreenSparks.Sparks.Count<decorGreenSparks.Target)AddGreenSpark(doc,decorGreenSparks,cx,cy,W,H,at);
                decorGreenSparks.Wind+=RandomUnit(ref decorGreenSparks.Rng)*.1f;decorGreenSparks.Wind*=.98f;
                if(decorGreenSparks.Wind.Length()>1)decorGreenSparks.Wind=Vector2.Normalize(decorGreenSparks.Wind);
            }
        }

        Vector4 green=new(0,1,.0117647061f,1),sky=PalettePixel(pal,0,7);bool drew=false;
        float ts=Math.Clamp((float)decorGreenSparks.Carry,0f,1f);
        foreach(var s in decorGreenSparks.Sparks)
        {
            bool inItems=MathF.Abs(s.Depth)<.0001f;
            if(inItems!=itemsLayer)continue;
            Vector2 a=Vector2.Lerp(s.LastLastPos,s.LastPos,ts),b=Vector2.Lerp(s.LastPos,s.Pos,ts),d=b-a;
            // Final screen parity: Items sparks sit below LevelGraphic and CustomDepth sparks are
            // terrain-tested per pixel.  The standalone preview renders this pass after LevelColor,
            // so explicitly discard the spark where physical foreground geometry occupies the point
            // instead of moving the WHOLE effect behind the level (which made other cosmetics vanish).
            if(DecorFrontGeometryOccludesPoint(doc,b))continue;
            float sx=s.Depth<0?Lerp(1.5f,2,InverseLerp(0,-.5f,s.Depth)):s.Depth>0?Lerp(1.5f,.1f,InverseLerp(0,5,s.Depth)):1.5f;
            float sy=Math.Max(2,2+1.1f*Vector2.Distance(a,b));
            Vector4 c=s.Depth<=0?green:Lerp(sky,green,InverseLerp(0,5,s.Depth));
            if(s.Depth>0)
            {
                // InitiateSprites: CustomDepthBothSides + alpha=0. The zero alpha is DEPTH DATA,
                // not transparency; CustomDepth interprets dpth=1-alpha and terrain-occludes it.
                c.W=0;
                drew|=DrawFairyCustomDepthSprite(cl,"pixel",b,sx,sy,VecDeg(d),c,.5f,0,cx,cy,W,H);
            }
            else drew|=DrawFutileSprite(cl,"pixel",b,sx,sy,VecDeg(d),c,.5f,0,cx,cy,W,H);
        }
        // LightSource belongs to the later foreground-light path, even when the spark sprite itself
        // lives in Items. Do not emit lights into the pre-LevelColor Items pass.
        if(!itemsLayer)
        {
            float darkness=1-PalettePixel(pal,30,7).X;
            if(darkness>0)foreach(var s in decorGreenSparks.Sparks)if(s.Depth<=0)
                RenderExplicitLight(cl,s.Pos,80,green,.4f*InverseLerp(0,.2f,s.Life)*InverseLerp(-.6f,0,s.Depth),cx,cy,W,H,false);
            RuntimeObjectLog.WriteOnceInterpolated("RENDER","GreenSparks","RoomEffect","GreenSparks.cs",
                $"0.3.304 source counts/depth preserved; final physical-foreground mask emulates Items/CustomDepth terrain occlusion without burying the entire effect; target={target}, live={decorGreenSparks.Sparks.Count}");
        }
        return drew;
    }

    private DecorMeltLight NewDecorMeltLight(ref uint rng,float amount,int rw,int rh)
    {
        // MeltLights.Update + MeltLight ctor use UnityEngine.Random's shared stream in this order:
        // spawn X -> HSL hue -> setAlpha -> radius -> speed multiplier. Keep one subsystem stream;
        // do not give each light an independent RNG because source radius jitter also uses global Random.
        float x=Lerp(-150,rw*20+150,Next01(ref rng));
        float hue=Next01(ref rng);
        Vector4 baseC=new(.529f,.365f,.184f,1),rand=HslToRgb(hue,1,.5f),col=Lerp(baseC,rand,.1f*amount*amount);
        float initialAlpha=Next01(ref rng)*MathF.Sqrt(amount);
        float rad=Lerp(200,600,Next01(ref rng));
        float speed=Lerp(4,8,amount)*Lerp(.5f,1.5f,Next01(ref rng));
        Vector2 p=new(x,rh*20+600);
        return new DecorMeltLight{Pos=p,LastPos=p,Speed=speed,Radius=rad,CurrentRadius=rad,Alpha=initialAlpha,Color=col};
    }
    private static bool DecorIsRubiconRoom(LevelDocument doc)
    {
        string n=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"");
        return n.StartsWith("HR_",StringComparison.OrdinalIgnoreCase);
    }
    private bool RenderVoidMelt(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,IntegratedDevToolsState state,byte[] pal)
    {
        float amount=CBEffectAmount(state,"VoidMelt");
        if(amount<=0){decorMelt.Lights.Clear();decorMelt.Amount=-1;decorMelt.LastTime=-1;decorMelt.Carry=0;return false;}
        if(decorMelt.Amount<0||MathF.Abs(decorMelt.Amount-amount)>.0001f)
        {
            decorMelt.Lights.Clear();decorMelt.Amount=amount;
            decorMelt.Rng=StableStringHash("VoidMelt:"+(doc.FilePath??"")+":"+amount.ToString("R",CultureInfo.InvariantCulture));
            decorMelt.Wait=0;decorMelt.LastTime=-1;decorMelt.Carry=0;
        }
        double now=at?.RuntimeTime??0;if(decorMelt.LastTime<0)decorMelt.LastTime=now;
        decorMelt.Carry+=Math.Clamp(now-decorMelt.LastTime,0,.25)*40;decorMelt.LastTime=now;
        int steps=Math.Min(10,(int)decorMelt.Carry);decorMelt.Carry-=steps;
        int rw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),rh=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));
        float spawnChance=DecorIsRubiconRoom(doc) ? .9f : amount;
        for(int z=0;z<steps;z++)
        {
            if(decorMelt.Wait>0)decorMelt.Wait--;
            else
            {
                decorMelt.Wait+=Lerp(40,10,amount)/(rw/55f);
                if(Next01(ref decorMelt.Rng)<spawnChance)decorMelt.Lights.Add(NewDecorMeltLight(ref decorMelt.Rng,amount,rw,rh));
            }
            for(int i=decorMelt.Lights.Count-1;i>=0;i--)
            {
                var m=decorMelt.Lights[i];m.LastPos=m.Pos;m.Pos.Y-=m.Speed;
                m.CurrentRadius=Math.Clamp(m.CurrentRadius+Lerp(-10,10,Next01(ref decorMelt.Rng)),m.Radius*.5f,m.Radius*1.5f);
                m.Alpha=InverseLerp(-m.CurrentRadius,0,m.Pos.Y);
                if(m.Pos.Y< -m.CurrentRadius)decorMelt.Lights.RemoveAt(i);
            }
        }
        var cr=RainWorldCreatureRuntime.Active;
        if(cr!=null)foreach(var c in cr.Creatures)
        {
            if(!c.Dead&&c.Template?.Type=="Fly")c.Dead=true;
            foreach(var ch in c.Chunks){float sub=at?.Water?.Submersion(ch.Pos,ch.Rad)??0;ch.Vel.Y+=c.Gravity*.5f*amount*(1-sub);}
        }
        // MeltLight owns a normal (non-environmental) LightSource, whose DrawSprites multiplies alpha
        // by Room.Darkness because affectedByPaletteDarkness defaults to 1.
        float darkness=Math.Clamp(1f-PalettePixel(pal,30,7).X,0f,1f);
        bool drew=false;float ts=Math.Clamp((float)decorMelt.Carry,0f,1f);
        foreach(var m in decorMelt.Lights)
        {
            Vector2 p=Vector2.Lerp(m.LastPos,m.Pos,ts);
            float alpha=m.Alpha*darkness;
            if(alpha>.0001f){RenderExplicitLight(cl,p,m.CurrentRadius,m.Color,alpha,cx,cy,W,H,false);drew=true;}
        }
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","VoidMelt","RoomEffect","MeltLights.cs + LevelMelt.shader + LevelMelt2.shader + LightSource.shader",
            $"0.3.314 three-part source runtime: encoded LevelGraphic uses LevelMelt, Bloom container uses LevelMelt2 when it wins RoomCamera priority, and MeltLight->LightSource supplies falling gold lights; source Random order/spawn/descent/radius/alpha preserved; lights={decorMelt.Lights.Count}");
        return drew;
    }

    private T NewDecorSpeck<T>(ref uint rng,float cx,float cy,int W,int H) where T:DecorZeroSpeck,new()
    {var s=new T{Rng=XorShift(ref rng)|1,SavedCam=-1,Reset=false};ResetDecorSpeckData(s);if(s is DecorBlinkSpeck b)b.Blink=Next01(ref b.Rng);if(s is DecorCorruptionSpore c)c.Sprite="Pebble"+DecorInt(ref c.Rng,1,15);return s;}
    private Vector2 DecorTerrainEscape(LevelDocument doc,Vector2 p)
    {int tx=(int)MathF.Floor(p.X/20),ty=(int)MathF.Floor(p.Y/20);Vector2 sum=Vector2.Zero;int[,] d={{1,0},{0,1},{-1,0},{0,-1}};for(int q=0;q<4;q++){float v=0;for(int z=0;z<4;z++)v+=DecorTerrainProximity(doc,new Vector2((tx+d[q,0]+d[z,0])*20+10,(ty+d[q,1]+d[z,1])*20+10),6);sum+=new Vector2(d[q,0],d[q,1])*v;}return SafeNormalize(sum,Vector2.UnitY);}
    private int DecorCameraIndex(LevelDocument doc,float cx,float cy)
    {
        if(doc?.Cameras==null||doc.Cameras.Count==0)return 0;int best=0;float bd=float.MaxValue;for(int i=0;i<doc.Cameras.Count;i++){Vector2 q=RainWorldRoomSpace.RuntimeCameraOrigin(doc,i);float d=Vector2.DistanceSquared(q,new Vector2(cx,cy));if(d<bd){bd=d;best=i;}}return best;
    }
    private void ResetDecorSpeckData(DecorZeroSpeck s)
    {
        s.FloatSpeed=Lerp(.1f,3f,Next01(ref s.Rng));s.Vel=RandomUnit(ref s.Rng)*s.FloatSpeed;
        if(s is DecorCorruptionSpore c){c.Col=Next01(ref c.Rng);c.Scale=Next01(ref c.Rng);c.Rot=c.LastRot=Next01(ref c.Rng)*360;c.RotSpeed=Lerp(-10,10,Next01(ref c.Rng));c.YRot=c.LastYRot=Next01(ref c.Rng)*MathF.PI;c.YRotSpeed=Lerp(-1,1,Next01(ref c.Rng))*.05f;}
    }
    private bool TryResetDecorSpeck(LevelDocument doc,DecorZeroSpeck s,float cx,float cy,int W,int H)
    {
        Vector2 sample=new(Lerp(cx-200,cx+W+200,Next01(ref s.Rng)),Lerp(cy-200,cy+H+200,Next01(ref s.Rng)));int tx=(int)MathF.Floor(sample.X/20),ty=(int)MathF.Floor(sample.Y/20);Vector2 center=new(tx*20+10,ty*20+10);if(!WorldSolid(doc,center))return false;int[,] dirs={{1,0},{0,1},{-1,0},{0,-1}};for(int i=0;i<4;i++){Vector2 n=new((tx+dirs[i,0])*20+10,(ty+dirs[i,1])*20+10);if(WorldSolid(doc,n))continue;s.Pos=s.LastPos=center;ResetDecorSpeckData(s);s.Reset=false;return true;}return false;
    }
    private void StepDecorSpeck(LevelDocument doc,DecorZeroSpeck s,float grav,float cx,float cy,int W,int H,int cam)
    {
        // GenericZeroGSpeck.Update starts with CosmeticSprite.Update: lastPos=pos; pos+=vel.
        // All terrain steering/gravity/wrap tests therefore read the post-integration position.
        s.LastPos=s.Pos;s.Pos+=s.Vel;
        if(grav==0){if(DecorTerrainProximity(doc,s.Pos,3)<2){Vector2 e=DecorTerrainEscape(doc,s.Pos);s.Vel+=e*.2f;s.Vel=Vector2.Lerp(s.Vel,e*s.FloatSpeed,.02f);}else s.Vel=Vector2.Lerp(s.Vel,SafeNormalize(s.Vel,Vector2.UnitX)*s.FloatSpeed,.01f);s.Vel+=RandomUnit(ref s.Rng)*(Next01(ref s.Rng)*.05f);}else{s.Vel.Y-=grav*.2f;s.Vel+=DegVec(180+Lerp(-45,45,Next01(ref s.Rng)))*(grav*.1f);if(WorldSolid(doc,s.Pos)&&WorldSolid(doc,s.LastPos))s.Reset=true;}
        if(s.Pos.X<cx-200){if(grav==0)s.Pos.X=cx+W+200;else s.Reset=true;}if(s.Pos.X>cx+W+200){if(grav==0)s.Pos.X=cx-200;else s.Reset=true;}if(s.Pos.Y<cy-200){if(grav==0)s.Pos.Y=cy+H+200;else s.Reset=true;}if(s.Pos.Y>cy+H+200){if(grav==0)s.Pos.Y=cy-200;else s.Reset=true;}
        // Source camera-change relocation happens AFTER integration/wrap and overwrites lastPos too.
        if(grav==0&&s.SavedCam!=cam){s.Pos=new Vector2(Lerp(cx-200,cx+W+200,Next01(ref s.Rng)),Lerp(cy-200,cy+H+200,Next01(ref s.Rng)));s.LastPos=s.Pos;s.SavedCam=cam;}
    }
    private bool RenderZeroGSpecks(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal,IntegratedDevToolsState state)
    {
        float amount=CBEffectAmount(state,"ZeroGSpecks");if(amount<=0){decorZeroSpecks.Items.Clear();decorZeroSpecks.Amount=-1;decorZeroSpecks.LastTime=-1;return false;}int target=Math.Clamp((int)MathF.Ceiling(1000f*amount),0,1000);
        if(decorZeroSpecks.Amount<0||MathF.Abs(amount-decorZeroSpecks.Amount)>.0001f){decorZeroSpecks.Items.Clear();decorZeroSpecks.Amount=amount;decorZeroSpecks.Rng=StableStringHash("ZeroGSpecks:"+(doc.FilePath??""));for(int i=0;i<target;i++)decorZeroSpecks.Items.Add(NewDecorSpeck<DecorBlinkSpeck>(ref decorZeroSpecks.Rng,cx,cy,W,H));decorZeroSpecks.LastTime=-1;}
        while(decorZeroSpecks.Items.Count<target)decorZeroSpecks.Items.Add(NewDecorSpeck<DecorBlinkSpeck>(ref decorZeroSpecks.Rng,cx,cy,W,H));if(decorZeroSpecks.Items.Count>target)decorZeroSpecks.Items.RemoveRange(target,decorZeroSpecks.Items.Count-target);
        double now=at?.RuntimeTime??0;if(decorZeroSpecks.LastTime<0)decorZeroSpecks.LastTime=now;decorZeroSpecks.Carry+=Math.Clamp(now-decorZeroSpecks.LastTime,0,.25)*40;decorZeroSpecks.LastTime=now;int steps=Math.Min(10,(int)decorZeroSpecks.Carry);decorZeroSpecks.Carry-=steps;float g=CBRoomGravity(state,now),dark=1-PalettePixel(pal,30,7).X;int cam=DecorCameraIndex(doc,cx,cy);
        for(int z=0;z<steps;z++)foreach(var s in decorZeroSpecks.Items){if(s.Reset){if(g==0&&Next01(ref s.Rng)<.025f)TryResetDecorSpeck(doc,s,cx,cy,W,H);}else StepDecorSpeck(doc,s,g,cx,cy,W,H,cam);s.LastBlink=s.Blink;if(Next01(ref s.Rng)<1f/3f)s.Blink=Next01(ref s.Rng);s.RoomDarkness=dark;s.LastCol=s.Col;s.Col=Vector4.Zero;}
        float ts=Math.Clamp((float)decorZeroSpecks.Carry,0f,1f);bool drew=false;foreach(var s in decorZeroSpecks.Items)if(!s.Reset)
        {
            float b=Lerp(s.LastBlink,s.Blink,ts);Vector4 lc=Lerp(s.LastCol,s.Col,ts);Vector4 gray=new(b,b,b,1);
            // BlinkSpeck asks Room.LightSourceColor(). The preview does not yet own Rain World's one
            // authoritative room.lightSources registry; treating "no registry" as a real black light
            // was the cause of the 0.3.303 black specks. Keep Blink's grayscale endpoint until an
            // actual light color is available instead of manufacturing black.
            bool haveLightColor=lc.X>.0001f||lc.Y>.0001f||lc.Z>.0001f;
            Vector4 c=s.RoomDarkness!=0&&haveLightColor?Lerp(gray,lc,s.RoomDarkness):gray;
            Vector2 p=Vector2.Lerp(s.LastPos,s.Pos,ts);
            if(DecorFrontGeometryOccludesPoint(doc,p))continue;
            drew|=DrawFutileSprite(cl,"pixel",p,1,1,0,c,.5f,.5f,cx,cy,W,H);
        }
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","ZeroGSpecks","RoomEffect","Room.NowViewed + GenericZeroGSpeck/BlinkSpeck + RoomCamera containers",$"0.3.304 1000*amount population; drawn in final cosmetic pass but clipped only where foreground physical geometry exists (the preview-safe equivalent of Midground under LevelGraphic); GenericZeroGSpeck terrain-proximity steering (not fake hard collision), reset/wrap/camera ordering and timeStacker interpolation preserved; count={decorZeroSpecks.Items.Count}");return drew;
    }
    private bool RenderCorruptionSpores(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,IntegratedDevToolsState state)
    {
        float amount=CBEffectAmount(state,"CorruptionSpores");if(amount<=0){decorCorruptionSpores.Items.Clear();decorCorruptionSpores.Amount=-1;decorCorruptionSpores.LastTime=-1;return false;}int target=Math.Clamp((int)MathF.Ceiling(200f*amount),0,200);
        if(decorCorruptionSpores.Amount<0||MathF.Abs(amount-decorCorruptionSpores.Amount)>.0001f){decorCorruptionSpores.Items.Clear();decorCorruptionSpores.Amount=amount;decorCorruptionSpores.Rng=StableStringHash("CorruptionSpores:"+(doc.FilePath??""));for(int i=0;i<target;i++)decorCorruptionSpores.Items.Add(NewDecorSpeck<DecorCorruptionSpore>(ref decorCorruptionSpores.Rng,cx,cy,W,H));decorCorruptionSpores.LastTime=-1;}
        while(decorCorruptionSpores.Items.Count<target)decorCorruptionSpores.Items.Add(NewDecorSpeck<DecorCorruptionSpore>(ref decorCorruptionSpores.Rng,cx,cy,W,H));if(decorCorruptionSpores.Items.Count>target)decorCorruptionSpores.Items.RemoveRange(target,decorCorruptionSpores.Items.Count-target);double now=at?.RuntimeTime??0;if(decorCorruptionSpores.LastTime<0)decorCorruptionSpores.LastTime=now;decorCorruptionSpores.Carry+=Math.Clamp(now-decorCorruptionSpores.LastTime,0,.25)*40;decorCorruptionSpores.LastTime=now;int steps=Math.Min(10,(int)decorCorruptionSpores.Carry);decorCorruptionSpores.Carry-=steps;float g=CBRoomGravity(state,now);int cam=DecorCameraIndex(doc,cx,cy);
        for(int z=0;z<steps;z++)foreach(var s in decorCorruptionSpores.Items){if(s.Reset){if(g==0&&Next01(ref s.Rng)<.025f)TryResetDecorSpeck(doc,s,cx,cy,W,H);}else StepDecorSpeck(doc,s,g,cx,cy,W,H,cam);s.LastRot=s.Rot;s.Rot+=s.RotSpeed;s.RotSpeed=Math.Clamp(s.RotSpeed+Lerp(-1,1,Next01(ref s.Rng))/30,-10,10);s.LastYRot=s.YRot;s.YRot+=s.YRotSpeed;s.YRotSpeed=Math.Clamp(s.YRotSpeed+Lerp(-1,1,Next01(ref s.Rng))/320,-.05f,.05f);}
        bool sentient=DecorEffectAmount(state,"Sentient Rot Spores")>0||DecorEffectAmount(state,"Sentient Rot Infection")>0;bool calcified=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"").StartsWith("WSSR",StringComparison.OrdinalIgnoreCase);Vector4 ripple=new(.373f,.11f,.831f,1);float ts=Math.Clamp((float)decorCorruptionSpores.Carry,0f,1f);bool drew=false;foreach(var s in decorCorruptionSpores.Items)if(!s.Reset){Vector4 c=calcified?new Vector4(.25f,.25f,.25f,1):sentient?Lerp(new Vector4(0,0,0,1),ripple,s.Col):new Vector4(0,0,s.Col,1);float yr=Lerp(s.LastYRot,s.YRot,ts),rot=Lerp(s.LastRot,s.Rot,ts);float sx=Lerp(.15f,.35f,s.Scale)*MathF.Sin(yr*MathF.PI),sy=Lerp(.25f,.55f,s.Scale);Vector2 p=Vector2.Lerp(s.LastPos,s.Pos,ts);if(DecorFrontGeometryOccludesPoint(doc,p))continue;drew|=DrawFutileSprite(cl,s.Sprite,p,sx,sy,rot,c,.5f,.5f,cx,cy,W,H);}
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","CorruptionSpores","RoomEffect","Room.NowViewed + CorruptionSpore.cs + GenericZeroGSpeck + RoomCamera containers",$"0.3.321 200*amount; inherited GenericZeroGSpeck movement kept; authored Sentient Rot Infection proxies DaddyCorruption.SentientRotMode for room preview, so spores use exact RainWorld.RippleColor (0.373,0.11,0.831); WSSR calcified gray preserved; count={decorCorruptionSpores.Items.Count}");return drew;
    }

    private Vector2 DecorBgDrawPos(Vector2 neutral,float depth,float cx,float cy,int W,int H,LevelDocument doc)
    {Vector2 c0=doc?.Cameras!=null&&doc.Cameras.Count>0?RainWorldRoomSpace.RuntimeCameraOrigin(doc,0):Vector2.Zero;Vector2 delta=new(cx-c0.X,cy-c0.Y);return new Vector2(cx+W*.5f+neutral.X-delta.X/Math.Max(.001f,depth)-8f/Math.Max(.001f,depth),cy+H*2f/3f+neutral.Y-delta.Y/Math.Max(.001f,depth));}
    private Vector2 DecorBgDrawRawPos(Vector2 scenePos,float depth,float cx,float cy,int W,int H,LevelDocument doc)
    {float rw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc))*10f,rh=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc))*10f;Vector2 conv=new(W*.5f,H*2f/3f);Vector2 v=scenePos+new Vector2(rw-cx,rh-cy);v.X-=8;Vector2 screen=(v-conv)/Math.Max(.001f,depth)+conv;return new Vector2(cx+screen.X,cy+screen.Y);}
    private Vector2 DecorInnerOuterRimDrawPos(Vector2 scenePos,float depth,float cx,float cy,int W,int H,LevelDocument doc)
    {
        // InnerOuterRimView uses BackgroundScene.DrawPos exactly. Its sceneOrigo is
        // RoomToWorldPos(roomSize*10), so the world/map component cancels against
        // RoomToWorldPos(camPos); the remaining source-only term is hDisplace-8.
        float rw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc))*10f,rh=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc))*10f;
        Vector2 conv=new(W*.5f,H*2f/3f);float hDisplace=(1400f-W)*.5f-8f;
        Vector2 v=scenePos+new Vector2(rw-cx,rh-cy);v.X+=hDisplace-8f;
        Vector2 screen=(v-conv)/Math.Max(.001f,depth)+conv;return new Vector2(cx+screen.X,cy+screen.Y);
    }
    private Vector2 DecorBgNeutralXRawY(float neutralX,float rawY,float depth,float cx,float cy,int W,int H,LevelDocument doc)
    {Vector2 a=DecorBgDrawPos(new Vector2(neutralX,0),depth,cx,cy,W,H,doc),b=DecorBgDrawRawPos(new Vector2(0,rawY),depth,cx,cy,W,H,doc);return new Vector2(a.X,b.Y);}
    private Vector2 SetDecorBgVertex(int index,float localX,float localY,float u,float v,float sx,float sy,float rotationDeg,float rc,float rsn,Vector2 world,float cx,float cy,int W,int H,Vector4 color)
    {
        Vector2 z=new(localX*sx,localY*sy);
        if(MathF.Abs(rotationDeg)>.00001f)z=new Vector2(z.X*rc-z.Y*rsn,z.X*rsn+z.Y*rc);
        Vector2 q=z+world,suv=new((q.X-cx)/Math.Max(1,W),(q.Y-cy)/Math.Max(1,H));
        decorBgVertexScratch[index]=new DecorBgVertex(ToClip(q,cx,cy,W,H),new Vector2(u,v),suv,color);
        return suv;
    }

    private bool DrawDecorBgSprite(CommandList cl,string name,Vector2 world,float sx,float sy,Vector4 color,int kind,Vector4 atmosphere,Vector4 multiply,float rain,float wind,float cx,float cy,int W,int H,float anchorX=.5f,float anchorY=0f,float worldCamX=0f,float rotationDeg=0f,bool additive=false)
    {
        if(decorBgCursor>=DecorBgSlots||activeCameraBindings==null)return false;
        RainWorldFutileAtlasCache.Element e=null;TextureView mainView=null;
        float sourceW,sourceH,rectX,rectY,rectW,rectH,u0,u1,v0,v1;
        if(name.Equals("Futile_White",StringComparison.OrdinalIgnoreCase)||name.Equals("pixel",StringComparison.OrdinalIgnoreCase))
        {mainView=extraWhiteView;sourceW=sourceH=name.Equals("Futile_White",StringComparison.OrdinalIgnoreCase)?16f:1f;rectX=rectY=0;rectW=sourceW;rectH=sourceH;u0=v0=0;u1=v1=1;}
        else
        {if(!atlasCache.TryGetLoaded(name,out e)||e?.View==null)return false;mainView=e.View;sourceW=e.SourceW;sourceH=e.SourceH;rectX=e.RectX;rectY=e.RectY;rectW=e.RectW;rectH=e.RectH;u0=e.U0;u1=e.U1;v0=e.V0;v1=e.V1;}
        TextureView clouds=extraWhiteView;if(atlasCache.TryGetLoaded("cloudstexture",out var ce)&&ce?.View!=null)clouds=ce.View;
        TextureView noise=activeCameraBindings.NoiseView??extraWhiteView;
        int slot=decorBgCursor++;
        if(decorBgGlobals[slot]==null)decorBgGlobals[slot]=f.CreateBuffer(new BufferDescription(96,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        float tx=-anchorX*sourceW,ty=-anchorY*sourceH,lx=tx+rectX,ly=ty+(sourceH-rectY-rectH);
        float rr=rotationDeg*MathF.PI/180f,rc=MathF.Cos(rr),rsn=MathF.Sin(rr);
        Vector2 s0=SetDecorBgVertex(0,lx,ly+rectH,u0,v1,sx,sy,rotationDeg,rc,rsn,world,cx,cy,W,H,color),s1=SetDecorBgVertex(1,lx+rectW,ly+rectH,u1,v1,sx,sy,rotationDeg,rc,rsn,world,cx,cy,W,H,color),s2=SetDecorBgVertex(2,lx+rectW,ly,u1,v0,sx,sy,rotationDeg,rc,rsn,world,cx,cy,W,H,color),s3=SetDecorBgVertex(3,lx,ly,u0,v0,sx,sy,rotationDeg,rc,rsn,world,cx,cy,W,H,color);
        uint off=(uint)(slot*4);cl.UpdateBuffer(decorBgVb,off*(uint)Marshal.SizeOf<DecorBgVertex>(),decorBgVertexScratch);
        float minSx=MathF.Min(MathF.Min(s0.X,s1.X),MathF.Min(s2.X,s3.X)),minSy=MathF.Min(MathF.Min(s0.Y,s1.Y),MathF.Min(s2.Y,s3.Y));
        float maxSx=MathF.Max(MathF.Max(s0.X,s1.X),MathF.Max(s2.X,s3.X)),maxSy=MathF.Max(MathF.Max(s0.Y,s1.Y),MathF.Max(s2.Y,s3.Y));
        float screenW=Math.Max(1f,W-34f),screenH=Math.Min(768f,Math.Max(1f,H-32f)),screenOriginX=(W-screenW)*.5f,screenOriginY=18f;
        var g=decorBgGlobalsScratch;
        g[0]=kind;g[1]=rain;g[2]=wind;g[3]=worldCamX;g[4]=atmosphere.X;g[5]=atmosphere.Y;g[6]=atmosphere.Z;g[7]=atmosphere.W;g[8]=multiply.X;g[9]=multiply.Y;g[10]=multiply.Z;g[11]=multiply.W;g[12]=W;g[13]=H;g[14]=1f/Math.Max(1,W);g[15]=1f/Math.Max(1,H);g[16]=minSx;g[17]=minSy;g[18]=maxSx;g[19]=maxSy;g[20]=(-screenOriginX-.48f)/screenW;g[21]=(-screenOriginY+.52f)/screenH;g[22]=(-screenOriginX-.48f+1400f)/screenW;g[23]=(-screenOriginY+.52f+800f)/screenH;
        cl.UpdateBuffer(decorBgGlobals[slot],0,g);
        TextureView gameplayRippleMask=activeCameraIndex>=0?(DecorationGameplayRippleMaskView(activeCameraIndex)??neutralGrabView):neutralGrabView;
        TextureView snowMask=activeCameraIndex>=0?(RainWorldSnowSourceRenderer.MaskViewForCamera(activeCameraIndex)??neutralGrabView):neutralGrabView;
        TextureView ordinaryRippleMask=activeCameraIndex>=0?(DecorationRippleMaskView(activeCameraIndex)??neutralGrabView):neutralGrabView;
        TextureView terrainMask=activeCameraIndex>=0?(TerrainSlopedMaskView(activeCameraIndex)??neutralGrabView):neutralGrabView;
        var variants=decorBgSetVariants[slot]??=new List<DecorBgSetSlot>(2);
        DecorBgSetSlot cache=null;
        for(int vi=0;vi<variants.Count;vi++)if(variants[vi].Matches(mainView,activeCameraBindings.LevelView,neutralGrabView,noise,clouds,activeCameraBindings.PalView,gameplayRippleMask,snowMask,ordinaryRippleMask,terrainMask)){cache=variants[vi];break;}
        if(cache==null)
        {
            cache=new DecorBgSetSlot();
            cache.Set=f.CreateResourceSet(new ResourceSetDescription(decorBgLayout,decorBgGlobals[slot],mainView,activeCameraBindings.LevelView,neutralGrabView,noise,clouds,activeCameraBindings.PalView,gameplayRippleMask,snowMask,ordinaryRippleMask,terrainMask,gd.PointSampler,gd.LinearSampler));
            cache.SetKey(mainView,activeCameraBindings.LevelView,neutralGrabView,noise,clouds,activeCameraBindings.PalView,gameplayRippleMask,snowMask,ordinaryRippleMask,terrainMask);variants.Add(cache);
        }
        cl.SetPipeline(additive?decorBgAddPipe:decorBgPipe);cl.SetVertexBuffer(0,decorBgVb);cl.SetIndexBuffer(decorBgIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,cache.Set);cl.DrawIndexed(6,1,0,(int)off,0);return true;
    }
    private void StepDistantLightning(DecorDistantLightning l)
    {l.RandomChange--;if(l.RandomChange<1){l.RandomChange=DecorInt(ref l.Rng,1,6);l.RandomLevel=Next01(ref l.Rng);}if(l.Wait>0){l.Wait--;if(l.Wait<1)l.Thunder=l.ThunderLength;}else{l.Thunder--;if(l.Thunder<1){l.Wait=(int)Lerp(10,440,Next01(ref l.Rng));l.Power=Lerp(.7f,1,Next01(ref l.Rng));l.ThunderLength=DecorInt(ref l.Rng,1,Math.Max(2,(int)Lerp(10,32,l.Power)));}}if(l.TinyWait>0){l.TinyWait--;if(l.TinyWait<1){l.TinyWait=DecorInt(ref l.Rng,10,80);l.TinyLength=DecorInt(ref l.Rng,5,Math.Max(6,l.TinyWait));l.Tiny=l.TinyLength;}}l.LastIntensity=l.Intensity;float a=0,b=0;if(l.Thunder>0)a=MathF.Pow(l.RandomLevel,Lerp(3,.1f,MathF.Sin((1-l.Thunder/(float)Math.Max(1,l.ThunderLength))*MathF.PI)));if(l.Tiny>0){l.Tiny--;b=MathF.Pow(Next01(ref l.Rng),Lerp(3,.1f,MathF.Sin((1-l.Tiny/(float)Math.Max(1,l.TinyLength))*MathF.PI)))*.4f;}l.Intensity=Math.Max(a,b);}
    private float DistantLightningIntensity(DecorDistantLightning l){float n=Lerp(l.LastIntensity,l.Intensity,1);if(Next01(ref l.Rng)<1f/3f)n=Lerp(n,Next01(ref l.Rng)<.5f?1:0,Next01(ref l.Rng)*n);return DecorSCurve(n,.5f)*l.Multiplier;}
    private void EnsureBackgroundLightning()
    {if(decorBackground.Lightning.Count>0)return;void Add(string a,float x,float y,float d,float m,int seed){var q=new DecorDistantLightning{Asset=a,Neutral=new(x,y),Depth=d,MinusDepth=m,Rng=(uint)seed|1};q.Wait=(int)Lerp(10,440,Next01(ref q.Rng));q.Power=Lerp(.7f,1,Next01(ref q.Rng));q.ThunderLength=DecorInt(ref q.Rng,1,Math.Max(2,(int)Lerp(10,32,q.Power)));decorBackground.Lightning.Add(q);}Add("AtC_Light1",-520,-119,160,55,101);Add("AtC_Light2",88,-53,350,250,202);Add("AtC_Light3",-316,-32,600,80,303);Add("AtC_Light1",670,-119,120,55,404);}
    private static void DecorDayNight(RuntimeAtmosphereLayer at,bool roof,out float day,out float dusk,out float night,out Vector4 atmosphere,out Vector4 multiply)
    {
        day=1f;dusk=night=0f;
        Vector4 dayAtmos=new(.160784319f,.23137255f,.31764707f,1f);
        Vector4 sunset=roof?new(.0627451f,.384313732f,.3019608f,1f):new(.5176471f,.3254902f,.407843143f,1f);
        Vector4 nightAtmos=new(.04882353f,.0527451f,.06843138f,1f);
        Vector4 duskMultiply=roof?new Vector4(.75686276f,.466666669f,.458823532f,1f):new Vector4(1f,.79f,.47f,1f);
        Vector4 nightMultiply=new(.0784313753f,.141176477f,.211764708f,1f);
        atmosphere=dayAtmos;multiply=Vector4.One;
        if(at==null||!at.NightExtensionActive)return;
        const float a=1320f,duskEnd=a*1.47f,nightEnd=a*1.92f;
        float counter=at.PreviewDayNightCounter;
        if(counter<duskEnd)
        {
            float q=InverseLerp(a,duskEnd,counter);
            day=1f-q;dusk=q;night=0f;
            atmosphere=Lerp(dayAtmos,sunset,q);
            multiply=Lerp(Vector4.One,duskMultiply,q);
            return;
        }
        float n=InverseLerp(duskEnd,nightEnd,counter);
        day=0f;dusk=1f-n;night=n;
        atmosphere=Lerp(sunset,nightAtmos,n);
        multiply=Lerp(duskMultiply,nightMultiply,n);
    }

    // Room.NowViewed sets _rimFix from EFFECT PRESENCE, while the corresponding background-scene
    // constructors/Update methods publish _AboveCloudsAtmosphereColor globally. LevelHeat consumes
    // both globals, so expose the exact Decoration-side state to the level shader instead of letting
    // HeatWave invent its own sky colour. If several background effects are authored (invalid but
    // possible in DevTools), constructor/effect-list order wins just like successive Shader.SetGlobal*.
    public bool TryGetDecorationLevelShaderGlobals(IntegratedDevToolsState state,RuntimeAtmosphereLayer at,out bool rimFix,out Vector4 atmosphere)
    {
        rimFix=false;atmosphere=new Vector4(.160784319f,.23137255f,.31764707f,1);
        if(state?.Effects==null)return false;
        int count=state.Effects.Count;
        if(!ReferenceEquals(decorLevelGlobalsState,state)||decorLevelGlobalsRevision!=state.Revision||decorLevelGlobalsEffectCount!=count)
        {
            // Preserve the old successive effect-list semantics: the last matching authored
            // background effect wins. We only cache the type classification, never live values.
            int kind=0;
            foreach(var e in state.Effects)
            {
                if(e==null)continue;string k=DecorEffectKey(e.Type);
                if(k.Equals("AboveCloudsView",StringComparison.OrdinalIgnoreCase))kind=1;
                else if(k.Equals("RoofTopView",StringComparison.OrdinalIgnoreCase))kind=2;
                else if(k.Equals("PinkSky",StringComparison.OrdinalIgnoreCase))kind=3;
                else if(k.Equals("OuterRimView",StringComparison.OrdinalIgnoreCase))kind=4;
                else if(k.Equals("InnerOuterRimView",StringComparison.OrdinalIgnoreCase)||k.Equals("AncientUrbanView",StringComparison.OrdinalIgnoreCase))kind=5;
            }
            decorLevelGlobalsState=state;decorLevelGlobalsRevision=state.Revision;decorLevelGlobalsEffectCount=count;decorLevelGlobalsKind=kind;
        }
        switch(decorLevelGlobalsKind)
        {
            case 1:DecorDayNight(at,false,out _,out _,out _,out atmosphere,out _);rimFix=true;return true;
            case 2:DecorDayNight(at,true,out _,out _,out _,out atmosphere,out _);rimFix=true;return true;
            case 3:atmosphere=new Vector4(.682f,.286f,.529f,1);rimFix=true;return true;
            case 4:atmosphere=new Vector4(.258823544f,.2509804f,.2784314f,1);rimFix=true;return true;
            case 5:atmosphere=new Vector4(.160784319f,.23137255f,.31764707f,1);rimFix=true;return true;
            default:return false;
        }
    }
    private bool TryAboveCloudsWorldAltitude(LevelDocument doc,float cx,float cy,out float altitude,out string source,out string region)
    {
        altitude=0;source="unresolved";region="";
        string roomName=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"").Trim();
        int us=roomName.IndexOf('_');if(us>0)region=roomName.Substring(0,us).ToUpperInvariant();
        float start=20000f,end=31400f;
        if(region=="SI"){start=9000;end=26400;}
        else if(region=="LM"||region=="SL"){start=21000;end=32400;}
        else if(region=="OE"){start=0;end=36900;}
        Vector2 mapPos=Vector2.Zero;bool have=false;
        // BackgroundScene.RoomToWorldPos hard-overrides LC mapPos in MSC.
        if(region=="LC"){mapPos=new Vector2(500,5000);have=true;source="BackgroundScene LC override";}
        if(!have&&!string.IsNullOrWhiteSpace(preparedAssetsRoot)&&!string.IsNullOrWhiteSpace(region))
        {
            try
            {
                string sa=System.IO.Path.Combine(preparedAssetsRoot,"RainWorld_Data","StreamingAssets");
                string world=System.IO.Directory.Exists(sa)?System.IO.Directory.EnumerateDirectories(sa).FirstOrDefault(d=>System.IO.Path.GetFileName(d).Equals("World",StringComparison.OrdinalIgnoreCase)):null;
                string rd=null;
                if(world!=null)
                {
                    foreach(string d in System.IO.Directory.EnumerateDirectories(world))
                    {
                        if(System.IO.Path.GetFileName(d).Equals(region,StringComparison.OrdinalIgnoreCase)){rd=d;break;}
                    }
                }
                string mf=null;
                if(rd!=null)
                {
                    string wantedMap="map_"+region+".txt";
                    foreach(string f in System.IO.Directory.EnumerateFiles(rd))
                    {
                        if(System.IO.Path.GetFileName(f).Equals(wantedMap,StringComparison.OrdinalIgnoreCase)){mf=f;break;}
                    }
                }
                if(mf!=null)
                {
                    foreach(string raw in System.IO.File.ReadLines(mf))
                    {
                        string line=raw.Trim();if(!line.StartsWith(roomName+":",StringComparison.OrdinalIgnoreCase))continue;
                        string rest=line.Substring(line.IndexOf(':')+1);
                        string[] tok=rest.Split(new[]{',',' ','\t','>','<',';','|'},StringSplitOptions.RemoveEmptyEntries);
                        var nums=new List<float>();
                        foreach(string q in tok)if(float.TryParse(q,NumberStyles.Float,CultureInfo.InvariantCulture,out float v)){nums.Add(v);if(nums.Count>=2)break;}
                        if(nums.Count>=2){mapPos=new Vector2(nums[0],nums[1]);have=true;source=System.IO.Path.GetFileName(mf);break;}
                    }
                }
            }
            catch(Exception ex){source="map read "+ex.GetType().Name;}
        }
        if(!have)return false;
        float roomH=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc))*20f;
        float worldY=(mapPos.Y/3f+10f)*20f+cy-roomH*.5f;
        altitude=InverseLerp(start,end,worldY);
        source+=" mapY="+mapPos.Y.ToString("0.##",CultureInfo.InvariantCulture)+" worldY="+worldY.ToString("0.##",CultureInfo.InvariantCulture);
        return true;
    }

    private bool RenderAboveClouds(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,IntegratedDevToolsState state)
    {
        var aboveFx=DecorEffect(state,"AboveCloudsView");if(aboveFx==null)return false;float amount=aboveFx.Amount;
        string roomName=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"").Trim();
        bool haveWorldAltitude=TryAboveCloudsWorldAltitude(doc,cx,cy,out float altitude,out string altitudeSource,out string region);if(!haveWorldAltitude)altitude=0f;
        bool si=region.Equals("SI",StringComparison.OrdinalIgnoreCase),oe=region.Equals("OE",StringComparison.OrdinalIgnoreCase);
        bool siSpecial=roomName.Equals("SI_A07",StringComparison.OrdinalIgnoreCase)||roomName.Equals("SI_SAINTINTRO",StringComparison.OrdinalIgnoreCase);
        bool saintIntro=roomName.Equals("SI_SAINTINTRO",StringComparison.OrdinalIgnoreCase);
        bool normalStructureSet=!oe&&(!si||siSpecial);
        bool distantCloudSet=!si||siSpecial;

        if(decorBackground.Type!="AboveCloudsView")
        {
            decorBackground.Type="AboveCloudsView";decorBackground.Lightning.Clear();decorBackground.LastTime=-1;decorBackground.Carry=0;
        }
        // The constructor does NOT use the normal AtC structure/lightning set for ordinary SI rooms
        // or OE rooms. Keeping the generic set there was one reason 0.3.302 looked far too obvious.
        if(normalStructureSet&&!saintIntro)EnsureBackgroundLightning();else decorBackground.Lightning.Clear();
        double now=at?.RuntimeTime??0;if(decorBackground.LastTime<0)decorBackground.LastTime=now;decorBackground.Carry+=Math.Clamp(now-decorBackground.LastTime,0,.25)*40;decorBackground.LastTime=now;int steps=Math.Min(10,(int)decorBackground.Carry);decorBackground.Carry-=steps;for(int z=0;z<steps;z++)foreach(var l in decorBackground.Lightning)StepDistantLightning(l);

        DecorDayNight(at,false,out float day,out float dusk,out float night,out Vector4 atmos,out Vector4 mult);float rain=(float)(at?.ShaderRainTime??0),wind=1f;bool drew=false;
        Vector2 skyCenter=new(cx+W*.5f,cy+H*.5f);float skySX=W/1366f,skySY=H/768f;
        drew|=DrawDecorBgSprite(cl,"AtC_NightSky",skyCenter,skySX,skySY,new Vector4(1,1,1,night),0,atmos,mult,rain,wind,cx,cy,W,H,.5f,.5f);
        drew|=DrawDecorBgSprite(cl,"AtC_DuskSky",skyCenter,skySX,skySY,new Vector4(1,1,1,dusk),0,atmos,mult,rain,wind,cx,cy,W,H,.5f,.5f);
        drew|=DrawDecorBgSprite(cl,"AtC_Sky",skyCenter,skySX,skySY,new Vector4(1,1,1,day),0,atmos,mult,rain,wind,cx,cy,W,H,.5f,.5f);

        // SIClouds always adds this one close spire. Ordinary SI rooms then skip the whole generic
        // city set; SI_A07/SI_SAINTINTRO are the explicit exceptions in AboveCloudsView.cs.
        if(si)
        {
            Vector2 sp=DecorBgDrawPos(new Vector2(517,-148),50,cx,cy,W,H,doc);
            float fog=MathF.Pow(InverseLerp(0,600,50-30),.3f)*.9f;
            drew|=DrawDecorBgSprite(cl,"AtC_Spire1",sp,1,1,new Vector4(fog,0,0,1),1,atmos,mult,rain,wind,cx,cy,W,H);
        }

        if(normalStructureSet)
        {
            float ox=si?200f:0f;
            // Exact non-OE structure/spire set. SI_A07/SI_SAINTINTRO use the same coordinates shifted
            // +200 X by the source constructor. Saint-specific atlas variants are unavailable in the
            // supplied standalone illustrations, so SI_SAINTINTRO keeps geometry but suppresses the
            // lightning that the Saint timeline also suppresses.
            (string n,float x,float y,float d,float add)[] buildings={
              ("AtC_Structure6",-242,-20,850,-350),("AtC_Structure5",156,-22,800,-350),("AtC_Structure4",-648,-21,700,-200),("AtC_Structure3",-316,-24,600,-100),("AtC_Structure2",88,-37,350,0),("AtC_Structure1",-520,-85,160,-20),
              ("AtC_Spire9",-207,-1,395,-50),("AtC_Spire8",-380,3,380,-50),("AtC_Spire7",155,-7,370,-85),("AtC_Spire5",-276,-24,360,-100),("AtC_Spire6",-39,-33,280,0),("AtC_Spire4",-224,-20,190,80),("AtC_Spire3",0,-46,155,0),("AtC_Spire2",-653,-57,100,10),("AtC_Spire1",-587,-134,80,-60),
              ("AtC_Structure1",670,-85,120,-20),("AtC_Spire2",470,-57,160,10),("AtC_Spire5",220,-24,365,-100),("AtC_Spire6",520,-33,285,0),("AtC_Spire7",340,-7,375,-85),("AtC_Spire8",600,3,380,-50),("AtC_Spire9",175,-1,390,-50)};
            foreach(var b in buildings){float fog=MathF.Pow(InverseLerp(0,600,b.d+b.add),.3f)*.9f;Vector2 pos=DecorBgDrawPos(new Vector2(b.x+ox,b.y),b.d,cx,cy,W,H,doc);drew|=DrawDecorBgSprite(cl,b.n,pos,1,1,new Vector4(fog,0,0,1),1,atmos,mult,rain,wind,cx,cy,W,H);}
        }
        else if(oe)
        {
            // OE has room-specific AtC_LocalSpire/RetainingWall/FivePebbles assets. Those textures are
            // absent from the supplied illustrations archive; deliberately draw NO generic metropolis
            // here rather than inventing the wrong scene. Clouds/sky below still follow OE altitude.
            RuntimeObjectLog.WriteOnce("ASSET-MISSING","AboveCloudsView-OE",roomName,"AboveCloudsView.cs","OE room-specific AtC_LocalSpire / AtC_RetainingWall / AtC_FivePebbles illustrations were not present in supplied assets; generic AtC city is intentionally suppressed instead of substituted");
        }

        float lightningAltitude=InverseLerp(.67f,1f,altitude);float lightOffsetX=si?200f:0f;
        foreach(var l in decorBackground.Lightning){float q=DistantLightningIntensity(l)*.2f*lightningAltitude;if(q<=.001f)continue;Vector2 pos=DecorBgDrawPos(l.Neutral+new Vector2(lightOffsetX,0),l.Depth,cx,cy,W,H,doc);drew|=DrawDecorBgSprite(cl,l.Asset,pos,1,1,new Vector4(1,1,1,q),0,atmos,mult,rain,wind,cx,cy,W,H);}

        // DistantCloud/FlyingCloud are not even constructed for ordinary SI rooms. When they exist,
        // DrawSprites hides them below normalized world altitude .33.
        if(distantCloudSet&&altitude>=.33f)for(int i=10;i>=0;i--){float d=i/10f,depth=Lerp(40,200,MathF.Pow(d,1.5f)),flat=Lerp(.3f,.01f,d);if(i==8)flat*=1.5f;float y=cy+H*2f/3f+(-1600f*(1-d))/Math.Max(.001f,depth);Vector2 pos=new(cx+W*.5f,y);drew|=DrawDecorBgSprite(cl,"clouds"+(i%3+1),pos,2,flat*2,new Vector4(Lerp(.75f,.95f,d),Seeded01(1200+i),Lerp(flat,1,.5f),1),3,atmos,mult,rain,wind,cx,cy,W,H);}

        // CloseCloud is always constructed for AboveCloudsView. SI has its own vertical offset and
        // forces flattening=1 exactly as AboveCloudsView.CloseCloud.DrawSprites does.
        for(int i=6;i>=0;i--){float cloudDepth=i/6f,num1=cloudDepth;if(altitude>.5f)num1=Lerp(num1,1,InverseLerp(.5f,1,altitude)*.5f);float depth=Lerp(5,40,num1),sc=Lerp(10,2,num1);float y=cy+H*2f/3f;y+=Lerp(MathF.Pow(cloudDepth,.75f),MathF.Sin(cloudDepth*MathF.PI),.5f)*InverseLerp(.5f,0,altitude)*600f;y-=InverseLerp(.18f,.1f,altitude)*MathF.Pow(1-cloudDepth,3)*100f;float flat=Lerp(1,Lerp(.75f,.25f,altitude),num1);if(si){y+=200f*num1-100f;flat=1f;}Vector2 pos=new(cx+W*.5f,y);drew|=DrawDecorBgSprite(cl,"clouds"+(i%3+1),pos,sc,flat*sc,new Vector4(num1*.75f,Seeded01(2200+i),Lerp(flat,1,.5f),1),2,atmos,mult,rain,wind,cx,cy,W,H);}

        if(distantCloudSet&&altitude>=.33f){Vector2 f1=DecorBgDrawPos(new Vector2(0,75),355,cx,cy,W,H,doc);f1.X=cx+W*.5f;Vector2 f2=DecorBgDrawPos(new Vector2(0,43),920,cx,cy,W,H,doc);f2.X=cx+W*.5f;drew|=DrawDecorBgSprite(cl,"flyingClouds1",f1,2,.7f,new Vector4(.9f,Seeded01(4401),Lerp(.35f,1,.5f),.5f),3,atmos,mult,rain,wind,cx,cy,W,H,.5f,1f);drew|=DrawDecorBgSprite(cl,"flyingClouds1",f2,2,.3f,new Vector4(.95f,Seeded01(4402),Lerp(.15f,1,.5f),.3f),3,atmos,mult,rain,wind,cx,cy,W,H,.5f,1f);}
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","AboveCloudsView","RoomEffect","AboveCloudsView.cs/BackgroundScene.cs",$"0.3.303 non-Arena amount is NOT altitude. RoomToWorldPos/map_<region> drives altitude; resolved={haveWorldAltitude} altitude={altitude:0.###} source={altitudeSource}; SI ordinary rooms use only SI close-spire + CloseCloud set; Distant/FlyingCloud construction/visibility gates restored; OE generic skyline substitution removed; region={region}");return drew;
    }

    private bool RenderPinkSky(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,IntegratedDevToolsState state)
    {
        var fx=DecorEffect(state,"PinkSky");if(fx==null)return false;
        string roomName=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"").Trim();
        bool have=TryAboveCloudsWorldAltitude(doc,cx,cy,out float altitude,out string altitudeSource,out string region);if(!have)altitude=0;
        bool si=region.Equals("SI",StringComparison.OrdinalIgnoreCase);bool distant=!si||roomName.Equals("SI_A07",StringComparison.OrdinalIgnoreCase)||roomName.Equals("SI_SAINTINTRO",StringComparison.OrdinalIgnoreCase);
        float startAltitude=region.Equals("SI",StringComparison.OrdinalIgnoreCase)?9000f:(region.Equals("LM",StringComparison.OrdinalIgnoreCase)||region.Equals("SL",StringComparison.OrdinalIgnoreCase)?21000f:(region.Equals("OE",StringComparison.OrdinalIgnoreCase)?0f:20000f));
        float endAltitude=region.Equals("SI",StringComparison.OrdinalIgnoreCase)?26400f:(region.Equals("LM",StringComparison.OrdinalIgnoreCase)||region.Equals("SL",StringComparison.OrdinalIgnoreCase)?32400f:(region.Equals("OE",StringComparison.OrdinalIgnoreCase)?36900f:31400f));
        float yShift=0f; // OEshiftView is zero outside OE; room-map driven OE shift remains handled by the shared AboveClouds path when available.
        float rain=(float)(at?.ShaderRainTime??0),wind=1f;Vector4 atmos=new(.682f,.286f,.529f,1),mult=Vector4.One;DecorDayNight(at,false,out float day,out float dusk,out float night,out _,out _);bool drew=false;
        Vector4 skyColor=PalettePixel(lastPaletteBytes,0,7);
        float CloudHeight(string asset,float scaleY){return atlasCache.TryGetLoaded(asset,out var ae)&&ae!=null?ae.SourceH*scaleY:0f;}
        Vector2 RawDraw(Vector2 scenePos,float depth,float camYAdd)
        {
            // BackgroundScene.DrawPos verbatim for raw AboveClouds element positions. AboveCloudsView
            // uses sceneOrigo=(2514,(startAltitude+endAltitude)/2) outside Arena and convergence at
            // screen center X / 2/3 Y. Renderer positions are room-world, so add camera origin back.
            Vector2 conv=new Vector2(W*.5f,H*2f/3f),sceneOrigo=new Vector2(2514f,(startAltitude+endAltitude)*.5f);
            Vector2 world=DecorRoomToWorldPos(doc,new Vector2(cx,cy+camYAdd));Vector2 v=scenePos+sceneOrigo-world;v.X-=8f;Vector2 screen=(v-conv)/Math.Max(.001f,depth)+conv;return new Vector2(cx+screen.X,cy+screen.Y);
        }
        bool DrawCloudBase(float bottom,Vector4 color)
        {
            float h=Math.Max(0f,bottom-cy+1f);if(h<=.001f)return false;
            return DrawDecorBgSprite(cl,"pixel",new Vector2(cx+W*.5f,cy),Math.Max(1400f,W),h,color,0,atmos,mult,rain,wind,cx,cy,W,H,.5f,0f);
        }

        // Simple2DBackgroundIllustration has depth=float.MaxValue. BackgroundScene's stable
        // OrderByDescending therefore draws these first in insertion order: night, dusk, day.
        Vector2 skyCenter=new(cx+W*.5f,cy+H*.5f);float skySX=W/1366f,skySY=H/768f;
        drew|=DrawDecorBgSprite(cl,"AtC_NightSky",skyCenter,skySX,skySY,new Vector4(1,1,1,night),0,atmos,mult,rain,wind,cx,cy,W,H,.5f,.5f);
        drew|=DrawDecorBgSprite(cl,"AtC_DuskSky",skyCenter,skySX,skySY,new Vector4(1,1,1,dusk),0,atmos,mult,rain,wind,cx,cy,W,H,.5f,.5f);
        drew|=DrawDecorBgSprite(cl,"pnk_sky",skyCenter,skySX,skySY,new Vector4(1,1,1,day),0,atmos,mult,rain,wind,cx,cy,W,H,.5f,.5f);

        // Everything else is one BackgroundScene element and must be globally depth-sorted, not
        // rendered category-by-category. Stable seq preserves constructor order on equal depth.
        var order=new List<(float depth,int seq,Action draw)>();int seq=0;
        void Add(float depth,Action draw){order.Add((depth,seq++,draw));}

        // generalFog is actually inserted before the skies, but depth=0 sorts it to the frontmost end.
        float worldY=DecorRoomToWorldPos(doc,new Vector2(cx,cy)).Y+yShift;
        float generalFogAlpha=InverseLerp(9000f,5700f,worldY)*.6f;
        Add(0f,()=>{if(generalFogAlpha>.0001f){Vector4 fc=skyColor;fc.W=generalFogAlpha;drew|=DrawDecorBgSprite(cl,"pixel",new Vector2(cx+W*.5f,cy+H*.5f),W+20f,H+20f,fc,0,atmos,mult,rain,wind,cx,cy,W,H,.5f,.5f);}});

        if(si)
        {
            Add(50f,()=>{Vector2 sp=DecorBgDrawPos(new Vector2(517,-148),50,cx,cy,W,H,doc);float fog=MathF.Pow(InverseLerp(0,600,20),.3f)*.9f;drew|=DrawDecorBgSprite(cl,"AtC_Spire1",sp,1,1,new Vector4(fog,0,0,1),1,atmos,mult,rain,wind,cx,cy,W,H);});
        }
        (string n,float x,float y,float d,float sc,float add)[] b={
            ("pnk_structure2",-674,-50.9427f,196.1146f,.1233124f,.2f),("pnk_structure1",-651,-135.1355f,79.7291f,.8216254f,.2f),("pnk_structure2",-580,-80,205,.4f,0),
            ("pnk_structure3",-442,-134.1671f,81.66579f,.8100052f,.2f),("pnk_structure1",-308,-124.9811f,130.0379f,.6997727f,.2f),("pnk_structure2",-100,-145.9757f,58.04863f,.9517083f,.2f),
            ("pnk_structure1",-60,-96.92464f,156.1507f,.3630957f,.2f),("pnk_structure1",513,-124.9381f,100.1239f,.6992567f,.2f),("pnk_structure1",577,-108.278f,133.444f,.4993357f,.2f),("pnk_structure3",700,-250,70,1,.2f)};
        foreach(var q0 in b)
        {
            var q=q0;Add(q.d,()=>{float fog=MathF.Pow(InverseLerp(0,600,q.d+q.add),.3f)*.9f;Vector2 pos=DecorBgDrawPos(new Vector2(q.x,q.y),q.d,cx,cy,W,H,doc);drew|=DrawDecorBgSprite(cl,q.n,pos,q.sc,q.sc,new Vector4(fog,0,0,1),1,atmos,mult,rain,wind,cx,cy,W,H);});
        }

        // AboveCloudsView: distantCloudsEndDepth is 200, therefore pnk_fog depth is 195 (NOT 1195).
        Add(195f,()=>{Vector2 hp=RawDraw(new Vector2(683f,384f),195f,yShift+30000f);drew|=DrawDecorBgSprite(cl,"pnk_fog",new Vector2(cx+W*.5f,hp.Y),W/1366f,1.5f*H/768f,Vector4.One,0,atmos,mult,rain,wind,cx,cy,W,H,.5f,.5f);});
        Add(22.5f,()=>{Vector2 sun=DecorBgDrawPos(Vector2.Zero,22.5f,cx,cy,W,H,doc);drew|=DrawDecorBgSprite(cl,"pnk_sun",sun,1,1,Vector4.One,0,atmos,mult,rain,wind,cx,cy,W,H,.5f,.5f,0f,0f,true);});

        // Constructor adds CloseCloud index 0..6 first, then DistantCloud 0..10, then two FlyingClouds.
        // Their random color offsets stay bound to the source index; depth sort is performed afterwards.
        for(int i=0;i<7;i++)
        {
            int ci=i;float cd=ci/6f,n=cd;if(altitude>.5f)n=Lerp(n,1,InverseLerp(.5f,1,altitude)*.5f);float depth=Lerp(5,40,n);
            Add(depth,()=>
            {
                float nn=cd;if(altitude>.5f)nn=Lerp(nn,1,InverseLerp(.5f,1,altitude)*.5f);float dep=Lerp(5,40,nn),sc=Lerp(10,2,nn);
                Vector2 raw=RawDraw(Vector2.Zero,dep,yShift);float y=raw.Y;
                y+=Lerp(MathF.Pow(cd,.75f),MathF.Sin(cd*MathF.PI),.5f)*InverseLerp(.5f,0,altitude)*600f;y-=InverseLerp(.18f,.1f,altitude)*MathF.Pow(1-cd,3)*100f;
                float flat=Lerp(1,Lerp(.75f,.25f,altitude),nn);if(si){y+=200*nn-100;flat=1;}
                string asset="clouds"+(ci%3+1);float sy=flat*sc,bottom=MathF.Floor(y-CloudHeight(asset,sy));
                drew|=DrawCloudBase(bottom,Lerp(skyColor,atmos,nn*.75f));
                drew|=DrawDecorBgSprite(cl,asset,new Vector2(cx+W*.5f,bottom),sc,sy,new Vector4(nn*.75f,Seeded01(2200+ci),Lerp(flat,1,.5f),1),2,atmos,mult,rain,wind,cx,cy,W,H);
            });
        }
        if(distant&&altitude>=.33f)
        {
            for(int i=0;i<11;i++)
            {
                int di=i;float dd=di/10f,depth=Lerp(40,200,MathF.Pow(dd,1.5f));
                Add(depth,()=>
                {
                    float d=di/10f,dep=Lerp(40,200,MathF.Pow(d,1.5f)),flat=Lerp(.3f,.01f,d);if(di==8)flat*=1.5f;
                    Vector2 raw=RawDraw(new Vector2(0,-40f*40f*(1-d)),dep,yShift);string asset="clouds"+(di%3+1);float sy=flat*2f,bottom=MathF.Floor(raw.Y-CloudHeight(asset,sy));float fogMix=Lerp(.75f,.95f,d);
                    drew|=DrawCloudBase(bottom,Lerp(skyColor,atmos,fogMix));
                    drew|=DrawDecorBgSprite(cl,asset,new Vector2(cx+W*.5f,bottom),2,sy,new Vector4(fogMix,Seeded01(1200+di),Lerp(flat,1,.5f),1),3,atmos,mult,rain,wind,cx,cy,W,H);
                });
            }
            Add(355f,()=>{Vector2 f1=DecorBgDrawPos(new Vector2(0,75),355,cx,cy,W,H,doc);f1.X=cx+W*.5f;drew|=DrawDecorBgSprite(cl,"flyingClouds1",f1,2,.7f,new Vector4(.9f,Seeded01(4401),Lerp(.35f,1,.5f),.5f),3,atmos,mult,rain,wind,cx,cy,W,H,.5f,1f);});
            Add(920f,()=>{Vector2 f2=DecorBgDrawPos(new Vector2(0,43),920,cx,cy,W,H,doc);f2.X=cx+W*.5f;drew|=DrawDecorBgSprite(cl,"flyingClouds1",f2,2,.3f,new Vector4(.95f,Seeded01(4402),Lerp(.15f,1,.5f),.3f),3,atmos,mult,rain,wind,cx,cy,W,H,.5f,1f);});
        }
        order.Sort((a,bx)=>{int d=bx.depth.CompareTo(a.depth);return d!=0?d:a.seq.CompareTo(bx.seq);});
        foreach(var e in order)e.draw();
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","PinkSky","RoomEffect","AboveCloudsView.cs + BackgroundScene.cs + Background/Cloud shaders",$"0.3.311 source parity: stable global depth sort; pnk_fog depth=195; Close/Distant pixel fills; raw BackgroundScene.DrawPos for clouds/horizon; Pink generalFog uses actual RoomToWorldPos.y alpha={generalFogAlpha:0.###}; non-Arena amount does not control altitude; altitudeSource={altitudeSource}.");return drew;
    }

    private bool TryDecorRoomMapPos(LevelDocument doc,out Vector2 mapPos,out string region)
    {
        mapPos=Vector2.Zero;region="";string roomName=System.IO.Path.GetFileNameWithoutExtension(doc?.FilePath??"").Trim();int us=roomName.IndexOf('_');if(us>0)region=roomName.Substring(0,us).ToUpperInvariant();
        if(region=="LC"){mapPos=new Vector2(500,5000);return true;}
        if(string.IsNullOrWhiteSpace(preparedAssetsRoot)||string.IsNullOrWhiteSpace(region))return false;
        try
        {
            string sa=System.IO.Path.Combine(preparedAssetsRoot,"RainWorld_Data","StreamingAssets"),world=System.IO.Directory.Exists(sa)?System.IO.Directory.EnumerateDirectories(sa).FirstOrDefault(d=>System.IO.Path.GetFileName(d).Equals("World",StringComparison.OrdinalIgnoreCase)):null;if(world==null)return false;
            string regionName=region;string rd=System.IO.Directory.EnumerateDirectories(world).FirstOrDefault(d=>System.IO.Path.GetFileName(d).Equals(regionName,StringComparison.OrdinalIgnoreCase));if(rd==null)return false;string wanted="map_"+regionName+".txt";string mf=System.IO.Directory.EnumerateFiles(rd).FirstOrDefault(f=>System.IO.Path.GetFileName(f).Equals(wanted,StringComparison.OrdinalIgnoreCase));if(mf==null)return false;
            foreach(string raw in System.IO.File.ReadLines(mf)){string line=raw.Trim();if(!line.StartsWith(roomName+":",StringComparison.OrdinalIgnoreCase))continue;string rest=line.Substring(line.IndexOf(':')+1);string[] tok=rest.Split(new[]{',',' ','\t','>','<',';','|'},StringSplitOptions.RemoveEmptyEntries);var nums=new List<float>();foreach(string q in tok)if(float.TryParse(q,NumberStyles.Float,CultureInfo.InvariantCulture,out float v)){nums.Add(v);if(nums.Count>=2)break;}if(nums.Count>=2){mapPos=new Vector2(nums[0],nums[1]);return true;}}
        }catch{}
        return false;
    }
    private Vector2 DecorRoomToWorldPos(LevelDocument doc,Vector2 inRoomPos)
    {
        TryDecorRoomMapPos(doc,out Vector2 mp,out _);Vector2 size=new(Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc))*20f,Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc))*20f);return (mp/3f+new Vector2(10,10))*20f+inRoomPos-size*.5f;
    }
    private Vector2 DecorOuterDrawPos(LevelDocument doc,Vector2 elementPos,float depth,float cx,float cy,int W,int H)
    {
        const float depthMult=8f;Vector2 perspective=new(W*.4f,H*.5f),worldPos=DecorRoomToWorldPos(doc,new Vector2(cx,cy)),sceneOrigo=new(-50000f,6000f);float sc=1f/(depth*depthMult+1f);return new Vector2((elementPos.X-(worldPos.X+cx+sceneOrigo.X))*sc+cx+perspective.X,(elementPos.Y-(worldPos.Y+cy+sceneOrigo.Y))*sc+cy+perspective.Y);
    }
    private void ResetOuterStar(DecorOuterStar s){s.X=s.InitialX;s.Y=s.InitialY;s.PrevX=s.InitialX;s.PrevY=s.InitialY;s.TimeAlive=0;}
    private void InitOuterRim(LevelDocument doc)
    {
        string sig=doc?.FilePath??"";if(decorOuter.Signature==sig&&decorOuter.Stars.Count==64)return;decorOuter.Signature=sig;decorOuter.Dunes.Clear();decorOuter.Buildings.Clear();decorOuter.Stars.Clear();decorOuter.LastTime=-1;decorOuter.Carry=0;
        DecalRandom rng=new DecalRandom(1);float R(float a,float b)=>Lerp(a,b,rng.Value());int RI(int a,int b)=>a+Math.Min(b-a-1,(int)(rng.Value()*(b-a)));
        const int dunes=32;for(int i=0;i<dunes;i++){float t=MathF.Pow(i/(float)(dunes-1),1.75f),d=Lerp(2,30,t),n=PerlinNoise(d/4f,0)*2000f*t;decorOuter.Dunes.Add(new DecorOuterDune{X=n-2000f,Depth=d,ScaleX=8000f+n,ScaleY=400f});}
        for(int i=0;i<4;i++){float x=R(-100,7000),d=R(7.5f,30);string asset="otr_starcatcher"+RI(1,3).ToString(CultureInfo.InvariantCulture);decorOuter.Buildings.Add(new DecorOuterBuilding{Asset=asset,X=x,Y=0,Depth=d,Scale=5});}
        // Constructor evaluation order in OuterRimView is significant for the seeded scene:
        // scale -> x -> y -> depth -> randomValue. Keep it in that exact order.
        for(int i=0;i<64;i++){float sc=R(5,12)/512f,x=R(-1800,1500),y=R(3000,4000),d=R(6,30),rv=rng.Value();var st=new DecorOuterStar{InitialX=x*20f,InitialY=y*20f,Depth=d,Scale=sc*20f,RandomValue=rv,Rotation=rv*360f,PrevRotation=rv*360f};ResetOuterStar(st);st.Y=Lerp(st.InitialY,150f,rv);decorOuter.Stars.Add(st);}
    }
    private void StepOuterRimTick()
    {
        foreach(var s in decorOuter.Stars)
        {
            s.TimeAlive++;s.PrevX=s.X;s.PrevY=s.Y;s.PrevRotation=s.Rotation;
            float n=PerlinNoise(s.X/3000f,s.Y/3000f+s.Depth);
            // Custom.MapRangeClamped(n,-1,1,-.2,1); Mathf.PerlinNoise itself is [0,1].
            float mapped=Lerp(-.2f,1f,Math.Clamp((n+1f)*.5f,0f,1f));
            float speed=n*mapped;s.X+=2f*20f*speed;s.Y-=1f*20f;
            s.Rotation+=MathF.Sin(s.TimeAlive/40f*.1f);
            if(s.Y<=150f)ResetOuterStar(s);
        }
    }
    private void StepOuterRim(RuntimeAtmosphereLayer? at)
    {
        // BackgroundScene.Update is a room update, i.e. the gameplay 40 Hz clock. Rendering may
        // run at hundreds of FPS in the editor, so never advance FallingStar once per draw call.
        double now=at?.RuntimeTime??0;
        if(decorOuter.LastTime<0)decorOuter.LastTime=now;
        decorOuter.Carry+=(float)(Math.Clamp(now-decorOuter.LastTime,0,.25)*40.0);decorOuter.LastTime=now;
        int steps=Math.Min(10,(int)decorOuter.Carry);decorOuter.Carry-=steps;
        for(int i=0;i<steps;i++)StepOuterRimTick();
    }
    private bool RenderOuterRim(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer? at,IntegratedDevToolsState state,byte[] pal)
    {
        var fx=DecorEffect(state,"Outer Rim View");if(fx==null)return false;InitOuterRim(doc);StepOuterRim(at);
        bool drew=false;float rain=(float)(at?.ShaderRainTime??0),ts=Math.Clamp(decorOuter.Carry,0f,1f);Vector4 atmos=new(.258823544f,.2509804f,.2784314f,1),mult=Vector4.One,sky=PalettePixel(pal,0,7);Vector2 center=new(cx+W*.5f,cy+H*.5f);
        // Simple2DBackgroundIllustration is float.MaxValue, so it is always first after BackgroundScene's
        // stable depth-descending sort.
        drew|=DrawDecorBgSprite(cl,"otr_sky",new Vector2(cx+683f,cy+384f),1f,1f,Vector4.One,19,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);

        // BackgroundScene.AddElement + Update() performs a stable OrderByDescending(depth) over *all*
        // scene elements. Do not render category-by-category: depth 0 FirmamentCloud must come after
        // DustGradient and Fog because those two were inserted first at the same depth.
        var order=new List<(float depth,int seq,int kind,int index)>(2+decorOuter.Dunes.Count+decorOuter.Buildings.Count+decorOuter.Stars.Count+12);
        int seq=0;order.Add((0,seq++,0,0));order.Add((0,seq++,1,0));
        for(int i=0;i<decorOuter.Dunes.Count;i++)order.Add((decorOuter.Dunes[i].Depth,seq++,2,i));
        for(int i=0;i<decorOuter.Buildings.Count;i++)order.Add((decorOuter.Buildings[i].Depth,seq++,3,i));
        for(int i=0;i<decorOuter.Stars.Count;i++)order.Add((decorOuter.Stars[i].Depth,seq++,4,i));
        for(int i=0;i<12;i++)order.Add(((i/12f)*30f,seq++,5,i));
        order.Sort((a,b)=>{int d=b.depth.CompareTo(a.depth);return d!=0?d:a.seq.CompareTo(b.seq);});

        foreach(var it in order)
        {
            if(it.kind==0)
            {
                // DustGradient.width/height are set to screenSize, not hard-coded 1366x768.
                float sx=W,sy=H;if(atlasCache.TryGetLoaded("au_dustgradient",out var ge)&&ge!=null){sx/=Math.Max(1,ge.SourceW);sy/=Math.Max(1,ge.SourceH);}
                drew|=DrawDecorBgSprite(cl,"au_dustgradient",center,sx,sy,sky,12,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);
                continue;
            }
            if(it.kind==1)
            {
                Vector4 fogc=sky;fogc.W=Math.Clamp(1-fx.Amount,0,1);drew|=DrawDecorBgSprite(cl,"pixel",center,W+20,H+20,fogc,19,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);continue;
            }
            if(it.kind==2)
            {
                var d=decorOuter.Dunes[it.index];float sc=1f/(d.Depth*8f+1f),fog=Math.Min(d.Depth/30f,1f);Vector2 pos=DecorOuterDrawPos(doc,new Vector2(d.X*20f,0),d.Depth,cx,cy,W,H);
                if(atlasCache.TryGetLoaded("otr_dustdunes",out var de)&&de!=null)drew|=DrawDecorBgSprite(cl,"otr_dustdunes",pos,d.ScaleX*20f*sc/Math.Max(1,de.SourceW),d.ScaleY*20f*sc/Math.Max(1,de.SourceH),new Vector4(1,1,1,fog),13,atmos,mult,rain,1,cx,cy,W,H,0,.5f);continue;
            }
            if(it.kind==3)
            {
                var b=decorOuter.Buildings[it.index];float sc=1f/(b.Depth*8f+1f),fog=Math.Min(b.Depth/30f,1f);Vector2 pos=DecorOuterDrawPos(doc,new Vector2(b.X*20f,b.Y*20f),b.Depth,cx,cy,W,H);drew|=DrawDecorBgSprite(cl,b.Asset,pos,b.Scale*20f*sc,b.Scale*20f*sc,new Vector4(1,1,1,fog),11,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);continue;
            }
            if(it.kind==4)
            {
                var s=decorOuter.Stars[it.index];float x=Lerp(s.PrevX,s.X,ts),y=Lerp(s.PrevY,s.Y,ts),rot=Lerp(s.PrevRotation,s.Rotation,ts),fog=Math.Min(s.Depth/30f,1f),fade=InverseLerp(s.InitialY,150f,y);Vector2 pos=DecorOuterDrawPos(doc,new Vector2(x,y),s.Depth,cx,cy,W,H);drew|=DrawDecorBgSprite(cl,"otr_fallingstar",pos,s.Scale,s.Scale,new Vector4(1,s.RandomValue,fade,fog),14,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f,0,rot,true);continue;
            }
            int ci=it.index;float f0=ci/12f,d0=f0*30f,sc0=1f/(d0*8f+1f),fog0=Math.Min(d0/30f,1f);Vector2 ep=new((-2000f+20000f*f0)*20f,(600f-300f*f0)*20f),cp=DecorOuterDrawPos(doc,ep,d0,cx,cy,W,H);drew|=DrawDecorBgSprite(cl,"otr_firmamentcloud",cp,12f*20f*sc0,8f*20f*sc0,new Vector4(1,1,1,fog0),15,atmos,mult,rain,1,cx,cy,W,H,1f,.25f);
        }
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","Outer Rim View","RoomEffect","Watcher.OuterRimView.cs + exact supplied shaders",$"0.3.312 source parity: stable cross-category depth sort; ViewOffset=(-50000,6000), convergence=(.4,.5), sceneScale=20, depthScale=8, 32 dunes, 4 seeded starcatchers, 64 persistent 40Hz falling stars, 12 firmament clouds, screen-sized DustGradient with source screenCoords sampling, source Fog alpha=1-amount, Background/FallingStar smooth Ripple clipping and camera _spriteRect LevelTex mapping. liveStars={decorOuter.Stars.Count}");return drew;
    }

    private void InitAncientUrban(LevelDocument doc)
    {
        string sig=doc?.FilePath??"";if(decorAncient.Signature==sig&&decorAncient.Buildings.Count==400)return;decorAncient.Signature=sig;decorAncient.Buildings.Clear();
        DecalRandom rng=new DecalRandom(0);float R(float a,float b)=>Lerp(a,b,rng.Value());int RI(int a,int b)=>a+Math.Min(b-a-1,(int)(rng.Value()*(b-a)));const float floor=-2000f,num1=300f,max=6500f;
        for(int i=0;i<400;i++){float d=R(1.2f,8f);decorAncient.Buildings.Add(new DecorAncientBuilding{Depth=d,X=R(-max,max),RawY=floor+num1*d+R(-300,0),Asset="au_buildingp_"+RI(0,16).ToString(CultureInfo.InvariantCulture),Scale=R(.75f,1.75f),Rotation=R(-1.5f,1.5f)});}
        for(int i=1;i<13;i++){decorAncient.SmokeRandom[i]=rng.Value();decorAncient.GradientRandom[i]=rng.Value();}
        decorAncient.SmokeRandom[0]=rng.Value();decorAncient.GradientRandom[0]=rng.Value();
    }

    private bool RenderAncientUrban(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,IntegratedDevToolsState state,byte[] pal)
    {
        if(!DecorEffectPresent(state,"Ancient Urban View"))return false;InitAncientUrban(doc);bool drew=false;float rain=(float)(at?.ShaderRainTime??0);Vector4 atmos=new(.160784319f,.23137255f,.31764707f,1),mult=Vector4.One;Vector4 sky=PalettePixel(pal,0,7);
        // Simple2DBackgroundIllustration is inserted first at depth=float.MaxValue. It is not a
        // stretched fullscreen quad in source: au_sky is a normal 1:1 FSprite at (683,384).
        drew|=DrawDecorBgSprite(cl,"au_sky",new Vector2(cx+683f,cy+384f),1,1,sky,19,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);

        // BackgroundScene.Update performs ONE stable OrderByDescending(depth) over every element.
        // The previous preview sorted only buildings and then rendered smoke by category, which put
        // the depth-9 CloudDistant smoke in front/back of the wrong buildings. Recreate constructor
        // insertion order and sort by each element's BASE depth; a Building's three sprite layers
        // are emitted afterwards in its own source index order.
        var order=new List<(float depth,int seq,int kind,int index)>(426);int seq=0;
        for(int i=0;i<decorAncient.Buildings.Count;i++)order.Add((decorAncient.Buildings[i].Depth,seq++,0,i));
        for(int i=1;i<13;i++){float n=i/13f;order.Add((n*8f,seq++,1,i));order.Add((n*8f+.1f,seq++,2,i));}
        order.Add((9f,seq++,3,0));order.Add((1f,seq++,4,0));
        order.Sort((a,b)=>{int d=b.depth.CompareTo(a.depth);return d!=0?d:a.seq.CompareTo(b.seq);});
        const float floor=-2000f,num1=300f;float hDisplace=(1400f-W)*.5f-8f;
        foreach(var it in order)
        {
            if(it.kind==0)
            {
                var b=decorAncient.Buildings[it.index];
                for(int i=0;i<3;i++){float layer=1f-i/3f,d=b.Depth+layer*.1f;Vector2 pos=DecorBgNeutralXRawY(b.X,b.RawY,d,cx,cy,W,H,doc);Vector4 vc=new(Math.Clamp(d/8.2f,0,1),layer,d/8.2f,1);drew|=DrawDecorBgSprite(cl,b.Asset,pos,b.Scale/d,b.Scale/d,vc,9,atmos,mult,rain,1,cx,cy,W,H,.5f,0,0,b.Rotation);}
                continue;
            }
            if(it.kind==1)
            {
                int i=it.index;float n=i/13f,d=n*8f;Vector2 sp=DecorBgDrawRawPos(new Vector2(0,floor+14+num1*n+1000),d,cx,cy,W,H,doc);sp.X=cx+683f-hDisplace;
                drew|=DrawDecorBgSprite(cl,"smoke1",sp,2,6,new Vector4(0,decorAncient.SmokeRandom[i],Lerp(3,1,.5f),.1f),7,atmos,mult,rain,1,cx,cy,W,H,.5f,0);continue;
            }
            if(it.kind==2)
            {
                int i=it.index;float n=i/13f,d=n*8f+.1f;Vector2 gp=DecorBgDrawRawPos(new Vector2(0,floor+num1*n+1000),d,cx,cy,W,H,doc);gp.X=cx+683f+hDisplace;
                drew|=DrawDecorBgSprite(cl,"au_dustgradient",gp,24,3,new Vector4(decorAncient.GradientRandom[i],cx,Math.Clamp(d/8.2f,0,1),1),10,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);continue;
            }
            if(it.kind==3)
            {
                Vector2 sm=DecorBgDrawRawPos(new Vector2(0,floor+560),9,cx,cy,W,H,doc);sm.X=cx+683f-hDisplace;
                drew|=DrawDecorBgSprite(cl,"smoke1",sm,2,5,new Vector4(.8f,decorAncient.SmokeRandom[0],Lerp(2.5f,1,.5f),.1f),3,atmos,mult,rain,1,cx,cy,W,H,.5f,0);continue;
            }
            Vector2 gr=DecorBgDrawRawPos(new Vector2(0,-200),1,cx,cy,W,H,doc);gr.X=cx+683f+hDisplace;
            drew|=DrawDecorBgSprite(cl,"au_dustgradient",gr,24,3,new Vector4(decorAncient.GradientRandom[0],cx,Math.Clamp(1f/8.2f,0,1),1),10,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);
        }
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","Ancient Urban View","RoomEffect","Watcher.AncientUrbanView.cs + BackgroundScene.Update + AncientUrbanBuilding/Dust/DustGradient shaders",$"0.3.313 source parity: au_sky remains 1:1 at (683,384); all 400 Buildings + 24 paired smoke/gradients + final depth-9 CloudDistant smoke + depth-1 gradient share the source stable BASE-depth sort; Smoke/Gradient x use RoomCamera.hDisplace; 3-layer building depth/thickness and shader payload preserved. slots={DecorBgSlots}");return drew;
    }

    private bool RenderInnerOuterRim(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,IntegratedDevToolsState state)
    {
        if(!DecorEffectPresent(state,"Inner Outer Rim View"))return false;bool drew=false;float rain=(float)(at?.ShaderRainTime??0);Vector4 atmos=new(.160784319f,.23137255f,.31764707f,1),mult=Vector4.One;drew|=DrawDecorBgSprite(cl,"otr_sky",new Vector2(cx+683f,cy+384f),1f,1f,Vector4.One,19,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);
        const int layers=64;for(int i=0;i<layers;i++){float layer=1f-i/(float)layers,d=1f+layer*4.2f;Vector2 pos=DecorInnerOuterRimDrawPos(new Vector2(-30,0),d,cx,cy,W,H,doc);Vector4 vc=new(Math.Clamp(d/8.2f,0,1),layer,0,1);drew|=DrawDecorBgSprite(cl,"otr_bigtube",pos,20f/d,20f/d,vc,9,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);}
        RuntimeObjectLog.WriteOnce("RENDER","Inner Outer Rim View","RoomEffect","Watcher.InnerOuterRimView.cs + AncientUrbanBuilding.shader","0.3.312 source parity: otr_sky plus otr_bigtube 64-layer depth stack, GetDepthForLayer=1+layer*4.2, scale=20/depth, atmosphere threshold payload, default centered FSprite anchor, Background/AncientUrbanBuilding smooth Ripple clipping and camera _spriteRect LevelTex mapping.");return drew;
    }

    private void SpawnRoofDustPuff(Vector2 pos,float size,bool snow)
    {
        decorRoofDust.Puffs.Add(new DecorRoofDustPuff{Pos=pos,LastPos=pos,Size=size,Snow=snow,Motion=snow?Vector2.Zero:new Vector2(.5f,.25f),Life=1,LastLife=1,LifeTime=Lerp(40,120,Next01(ref decorRoofDust.Rng))*Lerp(.5f,1.5f,size)});
    }
    private void SpawnRoofDustFromContacts(bool snow)
    {
        var cr=RainWorldCreatureRuntime.Active;
        if(cr==null)return;
        foreach(var c in cr.Creatures)
        {
            if(c==null||c.Dead||c.Template?.Type!="Slugcat")continue;
            for(int i=0;i<c.Chunks.Count;i++)
            {
                var ch=c.Chunks[i];
                if(ch.ContactPoint.Y>=0)continue;
                float fall=ch.LastPos.Y-ch.Pos.Y;
                if(ch.LastContactPoint.Y>=0&&fall>5f)
                    SpawnRoofDustPuff(ch.Pos+new Vector2(0,-ch.Rad),Lerp(.5f,1f,InverseLerp(5f,10f,fall)),snow);
                else if(Next01(ref decorRoofDust.Rng)<.1f&&MathF.Abs(ch.LastPos.X-ch.Pos.X)>3f)
                    SpawnRoofDustPuff(ch.Pos+new Vector2(0,-ch.Rad),.25f*Next01(ref decorRoofDust.Rng),snow);
            }
        }
    }
    private void StepRoofDust(LevelDocument doc,IntegratedDevToolsState state)
    {
        // There can literally be two DustpuffSpawner instances: RoofTopView ctor + Dustpuffs effect.
        // Run the spawn test once per source spawner, then update each resulting CosmeticSprite once.
        bool snow=ReferenceEquals(state,IntegratedDevToolsRuntime.State)?IntegratedDevToolsRuntime.HasObject("SnowSource"):state?.Objects?.Any(o=>o!=null&&o.Type.Equals("SnowSource",StringComparison.OrdinalIgnoreCase))==true;for(int spawner=0;spawner<decorRoofDust.SpawnerCount;spawner++)SpawnRoofDustFromContacts(snow);
        for(int i=decorRoofDust.Puffs.Count-1;i>=0;i--)
        {
            var p=decorRoofDust.Puffs[i];if(p.JustSpawned){p.JustSpawned=false;continue;}
            p.LastPos=p.Pos;p.Pos.Y+=p.Motion.X;p.Pos.X+=p.Motion.Y;
            p.LastLife=p.Life;p.Life-=1f/Math.Max(1f,p.LifeTime);if(p.LastLife<0)decorRoofDust.Puffs.RemoveAt(i);
        }
    }
    private bool RenderRoofDustPuffs(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        if(decorRoofDust.Puffs.Count==0)return false;Vector4 normal=PalettePixel(pal,9,5);bool drew=false;float rain=(float)(at?.ShaderRainTime??0),ts=Math.Clamp((float)decorRoofDust.Carry,0f,1f);Vector2 cam0=doc?.Cameras!=null&&doc.Cameras.Count>0?RainWorldRoomSpace.RuntimeCameraOrigin(doc,0):Vector2.Zero;float ang=((doc?.LightAngle??0f)+90f)*MathF.PI/180f;Vector4 lightDirPixel=new(MathF.Cos(ang),MathF.Sin(ang),1f/1400f,1f/800f);float light=1f;if(at?.ShowEffects==true&&state?.Room!=null&&state.Room.Clouds!=0)light=Lerp(1,-1,Math.Clamp(state.Room.Clouds,0,1));float fog=ComputeFogAmountFromPaletteBytes(pal),cloudSpeed=at?.CloudShaderSpeed??0f;foreach(var p in decorRoofDust.Puffs){float life=Lerp(p.LastLife,p.Life,ts);float scale=10f*MathF.Pow(Math.Max(0,1-life),.35f)*Lerp(.5f,1.5f,p.Size);Vector2 pos=Vector2.Lerp(p.LastPos,p.Pos,ts);if(p.Snow){Vector2 snowCoord=(p.Pos-cam0);Vector4 cc=new(snowCoord.X/1400f,snowCoord.Y/800f,0,life);drew|=DrawDecorBgSprite(cl,"Futile_White",pos,scale,scale,cc,18,lightDirPixel,new Vector4(light,fog,cloudSpeed,1),rain,1,cx,cy,W,H,.5f,.5f);}else{Vector4 cc=normal;cc.W=life;drew|=DrawDecorBgSprite(cl,"Futile_White",pos,scale,scale,cc,8,Vector4.Zero,Vector4.One,rain,1,cx,cy,W,H,.5f,.5f);}}RuntimeObjectLog.WriteOnceInterpolated("RENDER","Dustpuffs","RoomEffect","RoofTopView.DustpuffSpawner + Spores.shader/SporesSnow.shader + LevelSnowShader",$"source player-contact dependency; spawners={decorRoofDust.SpawnerCount}; puffs={decorRoofDust.Puffs.Count}; room.snow branch is frozen per DustPuff InitiateSprites, zeroes motion, binds SporesSnow, and samples the real LevelSnow intermediate channel Y at camera-0-relative position");return drew;
    }

    private bool RenderRoofTop(CommandList cl,LevelDocument doc,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,IntegratedDevToolsState state,byte[] pal)
    {
        var roofFx=DecorEffect(state,"RoofTopView");if(roofFx==null)return false;float amount=roofFx.Amount;DecorDayNight(at,true,out float day,out float dusk,out float night,out Vector4 atmos,out Vector4 mult);float rain=(float)(at?.ShaderRainTime??0);bool drew=false;Vector2 skyCenter=new(cx+W*.5f,cy+H*.5f);float skySX=W/1366f,skySY=H/768f;float floor=26f;float worldCamX=cx-Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc))*10f;
        drew|=DrawDecorBgSprite(cl,"Rf_NightSky",skyCenter,skySX,skySY,new Vector4(1,1,1,night),0,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);
        drew|=DrawDecorBgSprite(cl,"Rf_DuskSky",skyCenter,skySX,skySY,new Vector4(1,1,1,dusk),0,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);
        drew|=DrawDecorBgSprite(cl,"Rf_Sky",skyCenter,skySX,skySY,new Vector4(1,1,1,day),0,atmos,mult,rain,1,cx,cy,W,H,.5f,.5f);

        // Floor(pos=(0,26), fromDepth=1,toDepth=12), shader BkgFloor.
        if(atlasCache.TryGetLoaded("floor",out var floorAtlas)&&floorAtlas!=null){Vector2 to=DecorBgDrawRawPos(new Vector2(0,floor),12,cx,cy,W,H,doc),from=DecorBgDrawRawPos(new Vector2(0,floor),1,cx,cy,W,H,doc);float sx=1400f/Math.Max(1,floorAtlas.SourceW),sy=(to.Y-from.Y)/Math.Max(1,floorAtlas.SourceH);drew|=DrawDecorBgSprite(cl,"floor",new Vector2(cx+W*.5f,to.Y),sx,sy,new Vector4(1,1f/12f,0,1),6,atmos,mult,rain,1,cx,cy,W,H,.5f,1f,worldCamX);}

        // 16 source Rubble layers using the exact seeded random phase and repeat-horizontal shader.
        for(int i=15;i>=0;i--){float depth=Lerp(1.5f,8,MathF.Pow(i/15f,1.5f));float random=Seeded01(i);Vector2 pos=DecorBgDrawRawPos(new Vector2(0,floor),depth,cx,cy,W,H,doc);pos.X=cx+W*.5f;drew|=DrawDecorBgSprite(cl,"Rf_Rubble",pos,1,1f/depth,new Vector4(Math.Clamp(depth/15f,0,1)*.9f,1f/depth,1f,random),5,atmos,mult,rain,1,cx,cy,W,H,.5f,0f,worldCamX);}

        // Rf_HoleFix is a raw scene-space DistantBuilding at (-2676,9), depth 1.
        Vector2 hole=DecorBgDrawRawPos(new Vector2(-2676,9),1,cx,cy,W,H,doc);drew|=DrawDecorBgSprite(cl,"Rf_HoleFix",hole,1,1,new Vector4(1f/15f*.9f,0,0,1),1,atmos,mult,rain,1,cx,cy,W,H);

        // Generic (non-LC/non-DM) skyline. X comes from PosFromDrawPosAtNeutralCamPos; Y is raw floor-space.
        (string n,float nx,float rawY,float depth)[] distant={("RF_CityA",300,floor-25.5f,8.5f),("RF_CityB",515,floor-13f,6.5f),("RF_CityC",400,floor-8.5f,5f)};
        foreach(var b in distant){Vector2 pos=DecorBgNeutralXRawY(b.nx,b.rawY,b.depth,cx,cy,W,H,doc);float fog=Math.Clamp(b.depth/15f,0,1)*.9f;drew|=DrawDecorBgSprite(cl,b.n,pos,1,1,new Vector4(fog,0,0,1),1,atmos,mult,rain,1,cx,cy,W,H);}
        (string n,float nx,float depth,float scale)[] houses={("city2",1780,11.5f,3f),("city1",880,10.5f,3f)};
        foreach(var b in houses){Vector2 pos=DecorBgNeutralXRawY(b.nx,floor,b.depth,cx,cy,W,H,doc);Vector4 houseColor=new(1,1,1f/b.depth,1);if(atlasCache.TryGetLoaded(b.n,out var he)&&he!=null)houseColor=new Vector4(he.SourceW*b.scale/4000f,he.SourceH*b.scale/1500f,1f/b.depth,1);drew|=DrawDecorBgSprite(cl,b.n,pos,b.scale,b.scale,houseColor,4,atmos,mult,rain,1,cx,cy,W,H);}

        // Four source smoke layers. First is CloudDistant; the other three are Dust.shader.
        float[] depths={7f,4.2f,2f,1.2f},flats={2.5f,.2f,.5f,.75f},offs={560f,0f,28f,14f},inputs={.8f,0f,0f,0f};
        for(int i=0;i<4;i++){Vector2 pos=DecorBgDrawRawPos(new Vector2(0,floor+offs[i]),depths[i],cx,cy,W,H,doc);pos.X=cx+W*.5f;int kind=i==0?3:7;drew|=DrawDecorBgSprite(cl,"smoke1",pos,2,flats[i]*2,new Vector4(inputs[i],Seeded01(3300+i),Lerp(flats[i],1,.5f),.1f),kind,atmos,mult,rain,1,cx,cy,W,H,.5f,0f);}
        // DustPuffs are appended by RenderDecorationBackgroundEffects after all BackgroundScene elements,
        // matching Room.AddObject(DustpuffSpawner) container order and also allowing standalone Dustpuffs.
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","RoofTopView","RoomEffect","RoofTopView.cs + BkgFloor/DistantBkgObjectRepeatHorizontal/Dust shaders",$"0.3.302 generic rooftop source set: floor perspective shader, 16 repeat-horizontal rubble layers, Rf_HoleFix, city1/2, RF_CityA/B/C, four exact smoke layer configurations, and DustpuffSpawner contact/landing puffs using the Spores shader. House procedural window shader keeps the authored silhouette/depth stage because the Unity Resources cityPalette texture is not available in the standalone extracted runtime; Amount={amount:0.###}");return drew;
    }

    private bool RenderVoidSpawnEffect(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {float amount=CBEffectAmount(state,"VoidSpawn");if(amount<=0){decorVoidSpawn.Spawn.Clear();decorVoidSpawn.Amount=-1;decorVoidSpawn.LastTime=-1;return false;}int rw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),rh=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc)),ideal=Math.Min((int)(rw*rh*amount),4000)/40;if(decorVoidSpawn.Amount<0||MathF.Abs(decorVoidSpawn.Amount-amount)>.0001f){decorVoidSpawn.Spawn.Clear();decorVoidSpawn.Amount=amount;decorVoidSpawn.Ideal=ideal;decorVoidSpawn.Rng=StableStringHash("VoidSpawn:"+(doc.FilePath??"")+":"+amount.ToString("R",CultureInfo.InvariantCulture));int initial=(int)MathF.Ceiling(ideal*.7f);double now=at?.RuntimeTime??0;for(int i=0;i<initial;i++){Vector2 p=new(Next01(ref decorVoidSpawn.Rng)*rw*20,Next01(ref decorVoidSpawn.Rng)*rh*20);Vector2 dir=SafeNormalize(new Vector2(cx+W+200,p.Y)-p,Vector2.UnitX);decorVoidSpawn.Spawn.Add(RRNewVoidSim("VoidSpawn",XorShift(ref decorVoidSpawn.Rng)|1,p,dir,false,now));}decorVoidSpawn.LastTime=-1;}decorVoidSpawn.Ideal=ideal;double tm=at?.RuntimeTime??0;if(decorVoidSpawn.LastTime<0)decorVoidSpawn.LastTime=tm;decorVoidSpawn.Carry+=Math.Clamp(tm-decorVoidSpawn.LastTime,0,.25)*40;decorVoidSpawn.LastTime=tm;int steps=Math.Min(10,(int)decorVoidSpawn.Carry);decorVoidSpawn.Carry-=steps;for(int z=0;z<steps;z++){if(decorVoidSpawn.Spawn.Count<ideal&&Next01(ref decorVoidSpawn.Rng)<.2f){Vector2 p=new(Next01(ref decorVoidSpawn.Rng)*rw*20,Next01(ref decorVoidSpawn.Rng)*rh*20);decorVoidSpawn.Spawn.Add(RRNewVoidSim("VoidSpawn",XorShift(ref decorVoidSpawn.Rng)|1,p,Vector2.UnitX,false,tm));}foreach(var s in decorVoidSpawn.Spawn){Vector2 mc=RRMassCenter(s),target=new(cx+W+250,mc.Y+MathF.Sin((float)tm*.7f+s.Rng*.0001f)*80);RRStepVoid(s,SafeNormalize(target-mc,Vector2.UnitX));if(mc.X>cx+W+400){Vector2 shift=new(-W-600,Lerp(-H*.2f,H*.2f,Next01(ref s.Rng)));for(int i=0;i<s.Pos.Length;i++){s.Pos[i]+=shift;s.Last[i]+=shift;}}}}
      bool drew=false;float rain=(float)(at?.ShaderRainTime??0);foreach(var s in decorVoidSpawn.Spawn)drew|=RRRenderVoidSim(cl,state,s,false,cx,cy,W,H,rain,0,out _);RuntimeObjectLog.WriteOnceInterpolated("RENDER","VoidSpawn","RoomEffect","VoidSpawnKeeper.cs",$"0.3.303 NORMAL VoidSpawn only: IdealSpawnNumber=min(TileW*TileH*amount,4000)/40, ScatterSpawn~70%, AddOneSpawn 20% tick; graphics now route to VoidSpawnBody/GoldenGlow rather than RippleSpawnBody. VoidSpawnWorldAI path routing and story CanSeeVoidSpawn/playerGlowing gate are unavailable in isolated editor room, so preview keeps local steering; ideal={ideal}, live={decorVoidSpawn.Spawn.Count}");return drew;}

    private void UpdateDecorationDustpuffSpawner(LevelDocument doc,IntegratedDevToolsState state,RuntimeAtmosphereLayer at)
    {
        // Room.Loaded creates RoofTopView.DustpuffSpawner both from RoofTopView's constructor and
        // independently from the Dustpuffs RoomEffect. Presence, not amount, is the activation gate.
        int spawners=(DecorEffectPresent(state,"RoofTopView")?1:0)+(DecorEffectPresent(state,"Dustpuffs")?1:0);
        bool active=spawners>0;
        if(!active){decorRoofDust.Puffs.Clear();decorRoofDust.SpawnerCount=0;decorRoofDust.LastTime=-1;decorRoofDust.Carry=0;decorRoofDust.Active=false;return;}
        decorRoofDust.SpawnerCount=spawners;
        if(!decorRoofDust.Active){decorRoofDust.Active=true;decorRoofDust.Rng=StableStringHash("DustpuffSpawner:"+(doc?.FilePath??""));decorRoofDust.LastTime=-1;}
        double now=at?.RuntimeTime??0;if(decorRoofDust.LastTime<0)decorRoofDust.LastTime=now;decorRoofDust.Carry+=Math.Clamp(now-decorRoofDust.LastTime,0,.25)*40;decorRoofDust.LastTime=now;int steps=Math.Min(10,(int)decorRoofDust.Carry);decorRoofDust.Carry-=steps;for(int z=0;z<steps;z++)StepRoofDust(doc,state);
    }

    // Literal RoomCamera container 2 (Background) effect-owned CosmeticSprites.  These cannot share
    // the later BackgroundScene pass: RoofTopView.DustPuff and SandPuff explicitly request
    // ReturnFContainer("Background"), so Foreground/LevelColor must naturally occlude them.
    private bool RenderDecorationBackgroundContainer(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        UpdateDecorationDustpuffSpawner(doc,state,at);
        bool any=false;
        any|=RenderRoofDustPuffs(cl,doc,state,cx,cy,W,H,at,pal);
        any|=RenderSandPuffs(cl,doc,state,cx,cy,W,H,at);
        return any;
    }

    private bool RenderDecorationBackgroundEffects(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        bool any=false;
        // These two RoomEffects are control/state effects, not drawable scene objects. Keep them
        // visually inert by themselves and document the exact downstream consumers instead of
        // inventing a fullscreen/arrow preview that Rain World never creates.
        if(DecorEffectPresent(state,"WindDirection"))RuntimeObjectLog.WriteOnce("CONTROL-EFFECT","WindDirection","RoomEffect","Room.UpdateWindDirection + Watcher.SaltFlakes/BigMothGraphics","0.3.312 source parity: no own visual; room.windDirection is effect Angle/Strength unless the last placed WindDirection object overrides it. Salt Flakes consumes this vector live; BigMothGraphics is a creature-side consumer when that graphics runtime is active.");
        if(DecorEffectPresent(state,"SKLightningHue"))RuntimeObjectLog.WriteOnce("CONTROL-EFFECT","SKLightningHue","RoomEffect","Watcher.LightningMaker.SetHue","0.3.312 source parity: no own visual; effect amount sets LightningMaker mainColor=HSL(hue,1,.5), source default .535 when absent. SKLightning and dependency-correct SKLightningRod consume the hue live.");
        // BackgroundScene.BackgroundSceneElement defaults to the Water container in the source.
        // These scene systems stay in the later scene pass; do NOT move explicit Background puffs
        // back here merely because their conceptual artwork is a background.
        any|=RenderAboveClouds(cl,doc,cx,cy,W,H,at,state);
        any|=RenderPinkSky(cl,doc,cx,cy,W,H,at,state);
        any|=RenderRoofTop(cl,doc,cx,cy,W,H,at,state,pal);
        any|=RenderOuterRim(cl,doc,cx,cy,W,H,at,state,pal);
        any|=RenderInnerOuterRim(cl,doc,cx,cy,W,H,at,state);
        any|=RenderAncientUrban(cl,doc,cx,cy,W,H,at,state,pal);
        return any;
    }

    // IMPORTANT: the standalone renderer cannot safely "fake" Midground by painting these
    // particles into LevelColor's GrabPass target. That made BlinkSpeck colors collapse to black
    // and could bury CorruptionSpores behind the entire LevelColor pass instead of only behind the
    // physical foreground geometry. We therefore advance/draw them in the normal post-LevelColor
    // runtime pass and explicitly reproduce the final foreground-geometry occlusion at particle
    // position. This keeps the particles visible in air while still hiding them inside solid/slope
    // foreground, which is the final on-screen result of RoomCamera's Midground -> Foreground order.
    public bool RenderDecorationMidgroundLayer(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal)
    {
        // RoomCamera order: Midground then Items, both before Foreground/LevelColor. SaltFlakeStalk
        // and every CosmeticInsect in this batch except Ant use CosmeticSprite's default Midground
        // container. FireFly's LightSource is deferred to the post-LevelColor ForegroundLights pass.
        bool any=RenderSaltMidgroundItems(cl,doc,state,cx,cy,W,H,at,pal);
        any|=RenderRoomInsectEffectsSource(cl,doc,state,cx,cy,W,H,at,pal,false);
        if(state?.Objects!=null)
        {
            if(ReferenceEquals(IntegratedDevToolsRuntime.State,state))
            {
                var groups=IntegratedDevToolsRuntime.GetObjects("InsectGroup");
                for(int i=0;i<groups.Count;i++)any|=RenderInsectGroupSource(cl,doc,groups[i],cx,cy,W,H,at,pal,false);
            }
            else foreach(var o in state.Objects)if(o!=null&&string.Equals(o.Type,"InsectGroup",StringComparison.OrdinalIgnoreCase))any|=RenderInsectGroupSource(cl,doc,o,cx,cy,W,H,at,pal,false);
        }
        return any;
    }

    private bool RenderDecorationEffects(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,MainForm.PreviewRuntimeSettingsBridge roomSettings,byte[] pal)
    {
        bool any=false;
        // Ant sprites are explicitly added to Foreground with SpecificDepth. FireFly sprites were
        // already emitted in Midground; only their LightSource belongs to this post-LevelColor pass.
        any|=RenderRoomInsectEffectsSource(cl,doc,state,cx,cy,W,H,at,pal,true);
        // ZeroGSpecks/CorruptionSpores are Midground in vanilla, and GreenSpark depth==0 is Items.
        // Draw them here over the already-colored room, but with explicit physical foreground
        // occlusion. Do NOT move the whole effect "behind everything" again.
        any|=RenderZeroGSpecks(cl,doc,cx,cy,W,H,at,pal,state);
        any|=RenderCorruptionSpores(cl,doc,cx,cy,W,H,at,state);
        any|=RenderGreenSparks(cl,doc,cx,cy,W,H,at,pal,state,true,true);
        any|=RenderGreenSparks(cl,doc,cx,cy,W,H,at,pal,state,false,false);
        any|=RenderVoidMelt(cl,doc,cx,cy,W,H,at,state,pal);
        any|=RenderVoidSpawnEffect(cl,doc,state,cx,cy,W,H,at);
        any|=RenderSentientRotSpores(cl,doc,state,cx,cy,W,H,at,pal);
        any|=RenderSaltForeground(cl,doc,state,cx,cy,W,H,at);
        any|=RenderColdness(cl,doc,state,cx,cy,W,H,at);
        float extra=CBEffectAmount(state,"ExtraLoudThunder");
        if(extra>0&&CBEffectAmount(state,"Lightning")<=0&&CBEffectAmount(state,"BkgOnlyLightning")<=0)
            RuntimeObjectLog.WriteOnce("INERT","ExtraLoudThunder","RoomEffect","Lightning.LightningSource.Update","ExtraLoudThunder has no standalone visual/runtime owner; vanilla only multiplies Thunder_Close when a Lightning source fires");
        return any;
    }
}
