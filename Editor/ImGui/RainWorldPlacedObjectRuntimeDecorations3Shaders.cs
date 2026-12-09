using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.98 - source ports of the loose Rain World 1.11.8 ShaderLab files supplied by the user.
// These are intentionally isolated from the shared RVE_PlacedObjects shader so a mistake here
// cannot make every Decoration adapter fail to initialize at once.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Pass3Vertex
    {
        public Vector2 Position;
        public Vector2 UV;
        public Vector2 ScreenUV;
        public Vector4 Color;
        public Vector2 WorldPos;
        public Pass3Vertex(Vector2 p,Vector2 uv,Vector2 suv,Vector4 c,Vector2 wp){Position=p;UV=uv;ScreenUV=suv;Color=c;WorldPos=wp;}
    }

    private const int Pass3MaxVertices=131072;
    private const int Pass3MaxIndices=393216;
    private const int Pass3DrawSlots=512;
    private Shader pass3Vs,pass3Ps;
    private Pipeline pass3AlphaPipe,pass3AddPipe,pass3OneOnePipe,pass3PremulPipe;
    private ResourceLayout pass3Layout;
    private DeviceBuffer pass3Vb,pass3Ib;
    private readonly DeviceBuffer[] pass3Globals=new DeviceBuffer[Pass3DrawSlots];
    private sealed class Pass3SetSlot
    {
        public ResourceSet Set;
        public TextureView Main,Level,Grab,PreLevel,Pal,Noise,Noise2,Uni,Cloud,Extra0,Extra1,Terrain;
        public bool Matches(TextureView main,TextureView level,TextureView grab,TextureView pre,TextureView pal,TextureView noise,TextureView noise2,TextureView uni,TextureView cloud,TextureView e0,TextureView e1,TextureView terrain)
            =>ReferenceEquals(Main,main)&&ReferenceEquals(Level,level)&&ReferenceEquals(Grab,grab)&&ReferenceEquals(PreLevel,pre)&&ReferenceEquals(Pal,pal)&&ReferenceEquals(Noise,noise)&&ReferenceEquals(Noise2,noise2)&&ReferenceEquals(Uni,uni)&&ReferenceEquals(Cloud,cloud)&&ReferenceEquals(Extra0,e0)&&ReferenceEquals(Extra1,e1)&&ReferenceEquals(Terrain,terrain);
        public void SetKey(TextureView main,TextureView level,TextureView grab,TextureView pre,TextureView pal,TextureView noise,TextureView noise2,TextureView uni,TextureView cloud,TextureView e0,TextureView e1,TextureView terrain)
        {Main=main;Level=level;Grab=grab;PreLevel=pre;Pal=pal;Noise=noise;Noise2=noise2;Uni=uni;Cloud=cloud;Extra0=e0;Extra1=e1;Terrain=terrain;}
    }
    private readonly List<Pass3SetSlot>[] pass3SetVariants=new List<Pass3SetSlot>[Pass3DrawSlots];
    private readonly float[] pass3GlobalsScratch=new float[16];
    private readonly Dictionary<int,Pass3Vertex[]> pass3VertexScratch=new();
    private readonly Dictionary<int,ushort[]> pass3IndexScratch=new();
    private readonly List<Pass3Vertex> pass3QuadVerts=new(4);
    private readonly List<ushort> pass3QuadInds=new(6);
    private uint pass3VertexCursor,pass3IndexCursor;
    private int pass3DrawCursor;
    private sealed class UrbanMaskTarget:IDisposable{public Texture Texture;public TextureView View;public Framebuffer Framebuffer;public int W,H;public void Dispose(){try{Framebuffer?.Dispose();}catch{}try{View?.Dispose();}catch{}try{Texture?.Dispose();}catch{}}}
    private readonly Dictionary<long,UrbanMaskTarget> urbanMaskTargets=new();
    private readonly Dictionary<long,UrbanMaskTarget> warpTearMaskTargets=new();
    private readonly Dictionary<long,UrbanMaskTarget> pearlReaderGrabTargets=new();
    private TextureView currentUrbanMaskView;
    private TextureView currentWarpTearMaskView;

    private const string Pass3Hlsl=@"
cbuffer P3Globals:register(b0)
{
    float4 _P0; // kind, _RAIN, width, height
    float4 _P1; // generic flags/params
    float4 _P2; // extended source-port params
    float4 _P3; // extended source-port params
};
Texture2D _MainTex:register(t0);
Texture2D _LevelTex:register(t1);
Texture2D _GrabTexture:register(t2);
Texture2D _PreLevelColorGrab:register(t3);
Texture2D _PalTex:register(t4);
Texture2D _NoiseTex:register(t5);
Texture2D _NoiseTex2:register(t6);
Texture2D _UniNoise:register(t7);
Texture2D _CloudsTex:register(t8);
Texture2D _ExtraTex0:register(t9); // gameplay ripple mask / source-specific auxiliary
Texture2D _ExtraTex1:register(t10); // gameplay ripple destination / source-specific auxiliary
Texture2D _TerrainMask:register(t11); // room-global Watcher _SlopedTerrainMask
SamplerState _Point:register(s0);
SamplerState _Linear:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;float2 world:TEXCOORD2;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;float2 world:TEXCOORD2;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;o.c=v.c;o.world=v.world;return o;}
float ILerp(float a,float b,float v){return (v-a)/(b-a);}
float Pulse(float value,float p,float a,float b){return lerp(smoothstep(p+b,p,value),smoothstep(p-a,p,value),step(value,p));}
float Pulse(float value,float p,float a){return smoothstep(a,0,abs(value-p));}
float SineSmoothP3(float v){v=saturate(v);return saturate(-v*v*(2*v-3));}
float Depth30(float level){level=saturate(level)*255.0;float sky=step(255.0,level);level-=1;float r=fmod(level,30.0);return lerp(r,30.0,sky);}
float Depth01(float level){return Depth30(level)/30.0;}
float4 TerrainMaskAtP3(float2 suv){float4 t=_TerrainMask.Sample(_Point,float2(suv.x,1-suv.y));t.r=2-t.r*3;return t;}
float TerrainDepth30P3(float2 suv){return round(TerrainMaskAtP3(suv).r*30.0);}
float TerrainAndLevel30P3(float level,float2 suv){return min(Depth30(level),TerrainDepth30P3(suv));}
float4 Pal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 PalF(float x,float y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 RipplePal(int x,int y){return _MainTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 RipplePalF(float x,float y){return _MainTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float ModF(float x,float y){return x-y*floor(x/y);}
float2 P3ScreenRTUV(float2 suv){return float2(suv.x,1.0-suv.y);}
float Mirror(float v){return 1-abs(1-ModF(v,2));}
float Ease(float v){return v*(2-v);}
float StripeP3(float v,float w){return step(-w,v)*step(v,w);}
float CandleStreamP3(float2 cuv,float2 uv,float variation,float pos,float noise1){float noise2=_NoiseTex.Sample(_Linear,uv+variation).r;float bottomOffset=smoothstep(0,-1,cuv.y)*.2;float topCutOff=smoothstep(.3,.5,uv.y+.1+abs(pos)*.3);float stream1=Pulse(cuv.x,pos+(noise1*2-1)*.10+(noise2*2-1)*.1+pos*bottomOffset,(.1+noise1*.1+bottomOffset)*topCutOff)*.1;return (1-abs(pos*2))*.9*step(.0001,stream1)+stream1;}
float2 CandleP3(float4 clr,float2 uv,bool applyDepth){float2 cuv=uv*2-1;float2 uv2=uv*float2(1,1/clr.w);uv=float2(uv.x,1-uv.y)*float2(1,1/clr.w);float noise=_NoiseTex.Sample(_Linear,uv*.4+clr.z).r;float cNoise=noise*2-1;float topOffset=smoothstep(.7,.3,uv.y)*.3;float topCutOff=smoothstep(.2,.3,uv.y);float bottomCutOff=smoothstep(1,.5,length((float2(uv2.x,clamp(uv2.y*1.5,0,.5))*2-1)*float2(.5,1)));float topCircle=smoothstep(.6,.2,length(float2(uv.x,uv.y*2+cNoise*.3)*2-1));cuv.x*=1-topOffset;float mainCylinder=Pulse(cuv.x,cNoise*(.05+topOffset*.5),(.5+noise*.1))*.9*topCutOff;cuv.x*=1-topOffset*.3;mainCylinder=lerp(mainCylinder,saturate(uv.y-.1)*4,topCircle);float combined=mainCylinder;float posVar=_NoiseTex.Sample(_Linear,float2(clr.y,clr.z)).r*111;combined=max(combined,CandleStreamP3(cuv,uv,.2+clr.y,sin(posVar)*.5,noise));combined=max(combined,CandleStreamP3(cuv,uv,.8+clr.z,sin(posVar+1.5)*.5,noise));combined=max(combined,CandleStreamP3(cuv,uv,clr.y,sin(posVar+3)*.5,noise));combined=max(combined,CandleStreamP3(cuv,uv,.5+clr.z,sin(posVar+4.5)*.5,noise));float wick=StripeP3(uv.x*2-1,.11)*StripeP3(uv.y-.05,.22);combined=max(combined,wick*.6)*bottomCutOff;if(combined<=0)return 0;if(applyDepth)combined=clamp(clr.x-.101+combined*.101,.00001,.96);return float2(combined,wick);}

float UrbanBlurP3(float2 uv)
{
    uint mw,mh;_MainTex.GetDimensions(mw,mh);float2 px=1/max(float2(mw,mh),float2(1,1));float2 h=px*.5;float blur=_MainTex.Sample(_Linear,uv).r;
    blur+=_MainTex.Sample(_Linear,uv+float2(0,px.y)+h).r;blur+=_MainTex.Sample(_Linear,uv+(float2(0,px.y)+h)*2).r;blur+=_MainTex.Sample(_Linear,uv+(float2(0,px.y)+h)*3).r;
    blur+=_MainTex.Sample(_Linear,uv+float2(-px.x,px.y)+h).r;blur+=_MainTex.Sample(_Linear,uv+(float2(-px.x,px.y)+h)*2).r;blur+=_MainTex.Sample(_Linear,uv+(float2(-px.x,px.y)+h)*3).r;
    blur+=_MainTex.Sample(_Linear,uv+float2(-px.x,0)+h).r;blur+=_MainTex.Sample(_Linear,uv+(float2(-px.x,0)+h)*2).r;blur+=_MainTex.Sample(_Linear,uv+(float2(-px.x,0)+h)*3).r;
    blur+=_MainTex.Sample(_Linear,uv+float2(-px.x,-px.y)+h).r;blur+=_MainTex.Sample(_Linear,uv+(float2(-px.x,-px.y)+h)*2).r;blur+=_MainTex.Sample(_Linear,uv+(float2(-px.x,-px.y)+h)*3).r;
    blur+=_MainTex.Sample(_Linear,uv+float2(0,-px.y)+h).r;blur+=_MainTex.Sample(_Linear,uv+(float2(0,-px.y)+h)*2).r;blur+=_MainTex.Sample(_Linear,uv+(float2(0,-px.y)+h)*3).r;
    blur+=_MainTex.Sample(_Linear,uv+float2(px.x,-px.y)+h).r;blur+=_MainTex.Sample(_Linear,uv+(float2(px.x,-px.y)+h)*2).r;blur+=_MainTex.Sample(_Linear,uv+(float2(px.x,-px.y)+h)*3).r;
    blur+=_MainTex.Sample(_Linear,uv+float2(px.x,0)+h).r;blur+=_MainTex.Sample(_Linear,uv+(float2(px.x,0)+h)*2).r;blur+=_MainTex.Sample(_Linear,uv+(float2(px.x,0)+h)*3).r;
    blur+=_MainTex.Sample(_Linear,uv+float2(px.x,px.y)+h).r;blur+=_MainTex.Sample(_Linear,uv+(float2(px.x,px.y)+h)*2).r;blur+=_MainTex.Sample(_Linear,uv+(float2(px.x,px.y)+h)*3).r;
    blur/=24;return blur*blur;
}
float3 FlameJet(VO i,bool bloom)
{
    float3 s0=Pal(20,5).rgb*.4+.3;
    s0=clamp(s0,.3,.8)*(1-i.uv.x*.9);
    float3 f0=float3(.82,.365,.106),f1=float3(.098,.133,.424);
    float t=_P0.y+i.c.z;
    float2 cuv=i.uv*2-1;cuv.y*=1+saturate(smoothstep(.4-i.c.x*.2,-i.c.x*.2,i.uv.x))*5;
    float center=abs(cuv.x);float middle=smoothstep(.5,-center*.2-.1,abs(cuv.y)*.5);float edgeFade=smoothstep(.1,1,abs(cuv.x));
    float firstHalf=step(.5,i.uv.x),secondHalf=1-firstHalf,pipeFade=smoothstep(.95,1,abs(cuv.x))*secondHalf;center=smoothstep(0,1,abs(cuv.x));
    float bigNoise=_NoiseTex.Sample(_Linear,i.uv*float2(1,.123)*.5+i.c.z-float2(t*3-middle*.03,0)).r;
    float noise=_NoiseTex.Sample(_Linear,i.uv*float2(1,.32)+i.c.z-float2(t*3+middle*.125,bigNoise*.5)).r;
    float noise1=.5,tiny=.5,tinyRev=.5;
    if(!bloom){noise1=_NoiseTex.Sample(_Linear,i.uv*float2(1,.32)*1.9+float2(.11,24+i.c.z)-float2(t*4.5+middle*.13,bigNoise*.7)).r;tiny=_NoiseTex.Sample(_Linear,i.uv*float2(1,.32)*4.1+float2(.51,84+i.c.z)-float2(t*18.5+middle*.19,bigNoise*.5)).r;tinyRev=_NoiseTex.Sample(_Linear,i.uv*float2(1,.32)*5.1+float2(.91,34+i.c.z)-float2(t*14.3+middle*.39,bigNoise*.25)).r;}
    noise+=noise1-(tinyRev*.5+tiny*.5)*i.c.x;noise*=.5;
    float smokeNoise=(tiny*(1+i.c.x*.2)+tinyRev*(.3+i.c.x*.3)+noise1*.5)*.6;
    float fire=middle+noise*(.9+edgeFade*.3);float firetransition=smoothstep(.47-fire*.1,.53-fire*.1,i.c.y);
    float fireMix=.7+edgeFade*(1-i.c.x*.8)+.3*center*firstHalf;
    float smoke=middle*(.7+i.uv.x*.3)*(1-center*firstHalf)+smokeNoise*(1-center*firstHalf*.9)-(smoothstep(.6-i.uv.x*.4*i.c.x,.9-i.uv.x*.4*i.c.x,tiny)*i.uv.x*30*smoothstep(.5,1,i.c.x));
    float smokeMix=.8+center*firstHalf+i.c.x*.2;
    float slowSmoke=Pulse(sin(i.uv.x*10+(bigNoise*2-1)+smoke-t*30)*.5+cuv.y,0,.6)+Pulse(sin(i.uv.x*12+noise1*2+fire-t*33.3)*.5+cuv.y,0,.6)+Pulse(sin(i.uv.x*11+smoke*(1+i.c.x)-t*25.3)*.5+cuv.y,0,.6);
    float slowSmokeMix=.6+center*.2+pipeFade+center*firstHalf+edgeFade*firstHalf;smokeMix=lerp(slowSmokeMix,smokeMix,i.c.x)+firetransition;smoke=lerp(slowSmoke,smoke,i.c.x);
    float smallFire=middle+bigNoise*(.9+edgeFade*.3)+slowSmoke*.3+noise1*.4;float smallFireMix=1.1+center*.1*firstHalf+i.uv.x*1.9-bigNoise*.2+smoothstep(.1,0,middle);fireMix=lerp(smallFireMix,fireMix,i.c.x);fire=lerp(smallFire,fire,i.c.x);
    float mask=step(lerp(smokeMix,fireMix,firetransition),lerp(smoke,fire,firetransition));
    float fcm=smoothstep(center*(1+i.c.x*.2),1.6-i.c.x*.3,noise+middle);float3 fireColor=lerp(f1,f0*(1+(1-center)*4*(1-i.c.x*.5)),fcm)*(1+smoothstep(.4,1,fcm)*2);
    float3 smokeColor=s0*smokeNoise,slowSmokeColor=s0*1.8*(.2+smoothstep(0,2.6+pipeFade+i.uv.x*2,slowSmoke)*.8),finalSmoke=lerp(slowSmokeColor,smokeColor,i.c.x);
    float sfcm=.5+smoothstep(1,3,smallFire)*.5+saturate(1-center*secondHalf)*.1;float3 smallFireColor=lerp(f1,f0,sfcm)*(1+smoothstep(.3,1,sfcm)*2);float3 finalFire=lerp(smallFireColor,fireColor,i.c.x);finalSmoke=lerp(finalSmoke,finalFire,(1-center)*.5*smoothstep(.2,.6,i.c.y));float3 finalColor=lerp(finalSmoke,finalFire,firetransition);
    if(bloom){center=smoothstep(0,.6,center);float depth=saturate(ILerp(0,5,Depth30(_LevelTex.Sample(_Point,i.suv).r)));mask=smoothstep(fireMix-.5,fireMix+.3,fire)*(1-center*.9)*(.05+.15*i.c.x)*firetransition*depth;return float3(mask,max(max(finalColor.r,finalColor.g),finalColor.b),0);}
    return float3(mask,0,0)+finalColor*0; // mask in x; final color recomputed below in branch for clarity
}
float ARZEdgeFade(float2 q,float amount,float rr){q=1-abs(q);q*=float2(1,1/rr);return smoothstep(0,amount,q.x)*smoothstep(0,amount,q.y);}
float3 ARZZCol(float tt){float h=1.0-tt*.05,s=.8,v=tt*5;float3 K=float3(1,2.0/3.0,1.0/3.0);float3 p=abs(frac(h+K)*6-3);return v*lerp(1,saturate(p-1),s);}

// LevelColor palette core used by the CosmeticRipple direct composite. `ripple` selects
// _RipplePalTex (bound to _MainTex for pass3); `targetScreen` selects the encoded destination
// room texture bound as _PreLevelColorGrab for RippleEffectSettings.destRoom/screenMap.
float4 P3RipplePaletteSample(bool ripple,float x,float y)
{
    return ripple?_MainTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0)):_PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));
}
float4 P3RippleEncodedSample(bool targetScreen,float2 uv)
{
    return targetScreen?_PreLevelColorGrab.Sample(_Point,uv):_LevelTex.Sample(_Point,uv);
}
float3 P3RippleDecodeLevel(float4 levelSample,float2 suv,bool ripple,bool targetScreen)
{
    if(all(abs(levelSample.rgb-float3(1,1,1))<0.00001))return P3RipplePaletteSample(ripple,0,7).rgb;
    int red=(int)round(levelSample.r*255.0),green=(int)round(levelSample.g*255.0);
    float notFloorDark=1.0;if(green>=16){notFloorDark=0.0;green-=16;}
    int effectCol=green;if(green>=8){effectCol=100;green-=8;}
    float shadow=_NoiseTex.Sample(_Linear,float2(suv.x*.5+(_P0.y*.1*_P1.z)-(.003*fmod((float)red,30.0)),1-suv.y*.5+(_P0.y*.2*_P1.z)-(.003*fmod((float)red,30.0)))).r;
    shadow=.5+sin(fmod(shadow+(_P0.y*.1*_P1.z)-suv.y,1.0)*6.2831853)*.5;
    shadow=saturate(((shadow-.5)*6)+.5-(_P1.y*4));
    if(red>90)red-=90;else shadow=1.0;
    int paletteColor=clamp((int)floor((red-1)/30.0),0,2);red=(int)fmod((float)(red-1),30.0);
    int px=(int)round(red*notFloorDark);
    float3 c=lerp(P3RipplePaletteSample(ripple,px,paletteColor+3).rgb,P3RipplePaletteSample(ripple,px,paletteColor).rgb,shadow);
    float rbcol=sin((_P0.y+_NoiseTex.Sample(_Linear,suv*2).r*4+red/12.0)*6.2831853)*.5+.5;
    if(green>=4)c=lerp(c,P3RipplePaletteSample(ripple,5+rbcol*25,6).rgb,.2*_P1.w);
    if(effectCol==100)
    {
        // LevelColor's colored-prop lookup is stored in the encoded room image's bottom decal row.
        float2 duv=float2((255.5-round(levelSample.b*255.0))/1400.0,799.5/800.0);
        float3 decal=P3RippleEncodedSample(targetScreen,duv).rgb;
        float3 fog=P3RipplePaletteSample(ripple,1,7).rgb;
        if(paletteColor==2)decal=lerp(decal,1,.2-shadow*.1);
        decal=lerp(decal,fog,red/60.0);
        c=lerp(lerp(c,decal,.7),c*decal*1.5,lerp(.9,.3+.4*shadow,saturate((red-3.5)*.3)));
    }
    else if(effectCol>0&&effectCol<3)
    {
        int ey=5-(effectCol-1)*2,ey2=4-(effectCol-1)*2;
        float3 effectTarget=lerp(lerp(P3RipplePaletteSample(ripple,30,ey).rgb,P3RipplePaletteSample(ripple,31,ey).rgb,shadow),lerp(P3RipplePaletteSample(ripple,30,ey2).rgb,P3RipplePaletteSample(ripple,31,ey2).rgb,shadow),red/30.0);
        c=lerp(c,effectTarget,levelSample.b);
    }
    // green==3 (swarm nests) depends on RoomEffect SSSwarmers; the already-rendered source room
    // carries that term. Destination-only swarm whitening is intentionally left neutral unless RVE
    // has a realized swarm-room scalar, rather than inventing one.
    float4 pf=P3RipplePaletteSample(ripple,9,7);float fogAmount=(pf.r==0&&pf.g==0&&pf.b>0)?1+pf.b:1-pf.r;
    float fogDepth=red*(red<10?lerp(notFloorDark,1.0,.5):1.0)/30.0;
    c=lerp(c,P3RipplePaletteSample(ripple,1,7).rgb,saturate(fogDepth*fogAmount));
    return c;
}

// RippleCameraData.LoadGameplayPalette() always loads palette 332. Bind that 32x8 texture to
// _NoiseTex2 for the aggregate cosmetic-ripple composite so the saved trail follows the exact
// LevelColor RIPPLE gameplay-palette branch instead of being recolored with the normal ripple palette.
float4 P3GameplayRipplePaletteSample(float x,float y)
{
    return _NoiseTex2.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));
}
float4 P3GameplayEncodedSample(bool targetScreen,float2 uv)
{
    return targetScreen?_ExtraTex1.Sample(_Point,uv):_LevelTex.Sample(_Point,uv);
}
float3 P3GameplayRippleDecodeLevel(float4 levelSample,float2 suv,bool targetScreen)
{
    if(all(abs(levelSample.rgb-float3(1,1,1))<0.00001))return P3GameplayRipplePaletteSample(0,7).rgb;
    int red=(int)round(levelSample.r*255.0),green=(int)round(levelSample.g*255.0);
    float notFloorDark=1.0;if(green>=16){notFloorDark=0.0;green-=16;}
    int effectCol=green;if(green>=8){effectCol=100;green-=8;}
    float shadow=_NoiseTex.Sample(_Linear,float2(suv.x*.5+(_P0.y*.1*_P1.z)-(.003*fmod((float)red,30.0)),1-suv.y*.5+(_P0.y*.2*_P1.z)-(.003*fmod((float)red,30.0)))).r;
    shadow=.5+sin(fmod(shadow+(_P0.y*.1*_P1.z)-suv.y,1.0)*6.2831853)*.5;
    shadow=saturate(((shadow-.5)*6)+.5-(_P1.y*4));
    if(red>90)red-=90;else shadow=1.0;
    int paletteColor=clamp((int)floor((red-1)/30.0),0,2);red=(int)fmod((float)(red-1),30.0);
    int px=(int)round(red*notFloorDark);
    float3 c=lerp(P3GameplayRipplePaletteSample(px,paletteColor+3).rgb,P3GameplayRipplePaletteSample(px,paletteColor).rgb,shadow);
    float rbcol=sin((_P0.y+_NoiseTex.Sample(_Linear,suv*2).r*4+red/12.0)*6.2831853)*.5+.5;
    if(green>=4)c=lerp(c,P3GameplayRipplePaletteSample(5+rbcol*25,6).rgb,.2*_P1.w);
    if(effectCol==100)
    {
        float2 duv=float2((255.5-round(levelSample.b*255.0))/1400.0,799.5/800.0);
        float3 decal=P3GameplayEncodedSample(targetScreen,duv).rgb;
        float3 fog=P3GameplayRipplePaletteSample(1,7).rgb;
        if(paletteColor==2)decal=lerp(decal,1,.2-shadow*.1);
        decal=lerp(decal,fog,red/60.0);
        c=lerp(lerp(c,decal,.7),c*decal*1.5,lerp(.9,.3+.4*shadow,saturate((red-3.5)*.3)));
    }
    else if(effectCol>0&&effectCol<3)
    {
        int ey=5-(effectCol-1)*2,ey2=4-(effectCol-1)*2;
        float3 effectTarget=lerp(lerp(P3GameplayRipplePaletteSample(30,ey).rgb,P3GameplayRipplePaletteSample(31,ey).rgb,shadow),lerp(P3GameplayRipplePaletteSample(30,ey2).rgb,P3GameplayRipplePaletteSample(31,ey2).rgb,shadow),red/30.0);
        c=lerp(c,effectTarget,levelSample.b);
    }
    c=lerp(c,P3GameplayRipplePaletteSample(1,7).rgb,saturate(red*(red<10?lerp(notFloorDark,1.0,.5):1.0)*.033));
    return c;
}

float2 P3ScaleFrom(float2 uv,float2 pivot,float scale)
{
    float2 off=(uv-pivot)*scale+pivot;return off-uv;
}

float4 PSMain(VO i):SV_Target
{
    int kind=(int)round(_P0.x);
    if(kind==1) // BrainMold.shader, literal palette/noise/fade contract
    {
        float noise=pow(max(_MainTex.Sample(_Linear,i.world/10.0).r,1e-5),.75);
        float hair=pow(1-_MainTex.Sample(_Linear,i.world/5.6).r,3);noise=max(noise,hair*.5);
        float fade=pow(max(0,length(i.uv*2-1)*1.25-.25),1.5);clip(noise-fade);
        float effect=pow(round(saturate((noise-fade-max(0,.5-i.uv.y)*2.25)*1.5)*3)/3,1.5)*.5;
        return lerp(Pal(0,0),Pal(31,3),effect);
    }
    if(kind==2 || kind==3) // FlameJet / FlameJetGlow
    {
        // Keep the exact ShaderLab helper in a local copy so the procedural mask/noise is no longer a colored quad.
        float3 s0=Pal(20,5).rgb*.4+.3;s0=clamp(s0,.3,.8)*(1-i.uv.x*.9);float3 f0=float3(.82,.365,.106),f1=float3(.098,.133,.424);float t=_P0.y+i.c.z;
        float2 cuv=i.uv*2-1;cuv.y*=1+saturate(smoothstep(.4-i.c.x*.2,-i.c.x*.2,i.uv.x))*5;float center=abs(cuv.x),middle=smoothstep(.5,-center*.2-.1,abs(cuv.y)*.5),edgeFade=smoothstep(.1,1,abs(cuv.x));float firstHalf=step(.5,i.uv.x),secondHalf=1-firstHalf,pipeFade=smoothstep(.95,1,abs(cuv.x))*secondHalf;center=smoothstep(0,1,abs(cuv.x));
        float bigNoise=_NoiseTex.Sample(_Linear,i.uv*float2(1,.123)*.5+i.c.z-float2(t*3-middle*.03,0)).r;float noise=_NoiseTex.Sample(_Linear,i.uv*float2(1,.32)+i.c.z-float2(t*3+middle*.125,bigNoise*.5)).r;float noise1=.5,tiny=.5,tinyRev=.5;
        if(kind==2){noise1=_NoiseTex.Sample(_Linear,i.uv*float2(1,.32)*1.9+float2(.11,24+i.c.z)-float2(t*4.5+middle*.13,bigNoise*.7)).r;tiny=_NoiseTex.Sample(_Linear,i.uv*float2(1,.32)*4.1+float2(.51,84+i.c.z)-float2(t*18.5+middle*.19,bigNoise*.5)).r;tinyRev=_NoiseTex.Sample(_Linear,i.uv*float2(1,.32)*5.1+float2(.91,34+i.c.z)-float2(t*14.3+middle*.39,bigNoise*.25)).r;}
        noise+=noise1-(tinyRev*.5+tiny*.5)*i.c.x;noise*=.5;float smokeNoise=(tiny*(1+i.c.x*.2)+tinyRev*(.3+i.c.x*.3)+noise1*.5)*.6;float fire=middle+noise*(.9+edgeFade*.3),firetransition=smoothstep(.47-fire*.1,.53-fire*.1,i.c.y),fireMix=.7+edgeFade*(1-i.c.x*.8)+.3*center*firstHalf;
        float smoke=middle*(.7+i.uv.x*.3)*(1-center*firstHalf)+smokeNoise*(1-center*firstHalf*.9)-(smoothstep(.6-i.uv.x*.4*i.c.x,.9-i.uv.x*.4*i.c.x,tiny)*i.uv.x*30*smoothstep(.5,1,i.c.x));float smokeMix=.8+center*firstHalf+i.c.x*.2;
        float slowSmoke=Pulse(sin(i.uv.x*10+(bigNoise*2-1)+smoke-t*30)*.5+cuv.y,0,.6)+Pulse(sin(i.uv.x*12+noise1*2+fire-t*33.3)*.5+cuv.y,0,.6)+Pulse(sin(i.uv.x*11+smoke*(1+i.c.x)-t*25.3)*.5+cuv.y,0,.6);float slowSmokeMix=.6+center*.2+pipeFade+center*firstHalf+edgeFade*firstHalf;smokeMix=lerp(slowSmokeMix,smokeMix,i.c.x)+firetransition;smoke=lerp(slowSmoke,smoke,i.c.x);
        float smallFire=middle+bigNoise*(.9+edgeFade*.3)+slowSmoke*.3+noise1*.4,smallFireMix=1.1+center*.1*firstHalf+i.uv.x*1.9-bigNoise*.2+smoothstep(.1,0,middle);fireMix=lerp(smallFireMix,fireMix,i.c.x);fire=lerp(smallFire,fire,i.c.x);float mask=step(lerp(smokeMix,fireMix,firetransition),lerp(smoke,fire,firetransition));float fcm=smoothstep(center*(1+i.c.x*.2),1.6-i.c.x*.3,noise+middle);
        float3 fireColor=lerp(f1,f0*(1+(1-center)*4*(1-i.c.x*.5)),fcm)*(1+smoothstep(.4,1,fcm)*2),smokeColor=s0*smokeNoise,slowSmokeColor=s0*1.8*(.2+smoothstep(0,2.6+pipeFade+i.uv.x*2,slowSmoke)*.8),finalSmoke=lerp(slowSmokeColor,smokeColor,i.c.x);float sfcm=.5+smoothstep(1,3,smallFire)*.5+saturate(1-center*secondHalf)*.1;float3 smallFireColor=lerp(f1,f0,sfcm)*(1+smoothstep(.3,1,sfcm)*2),finalFire=lerp(smallFireColor,fireColor,i.c.x);finalSmoke=lerp(finalSmoke,finalFire,(1-center)*.5*smoothstep(.2,.6,i.c.y));float3 finalColor=lerp(finalSmoke,finalFire,firetransition);
        if(kind==3){center=smoothstep(0,.6,center);float2 levelUV=i.suv;float2 grabUV=float2(i.suv.x,1-i.suv.y);float depth=saturate(ILerp(0,5,Depth30(_LevelTex.Sample(_Point,levelUV).r)));mask=smoothstep(fireMix-.5,fireMix+.3,fire)*(1-center*.9)*(.05+.15*i.c.x)*firetransition*depth;float3 grab=_GrabTexture.Sample(_Linear,grabUV).rgb;return float4(grab+finalColor*mask,smoothstep(0,.1,mask));}
        return float4(finalColor,mask*i.c.w);
    }
    if(kind==4) // AetherRainbow.shader
    {
        float2 uv=i.uv;uv.y+=.5;float fade=Ease(i.c.a)*smoothstep(1,.9,abs(uv.x*2-1));float blend=smoothstep(0,.5,Mirror(uv.y-.5)*2-1+.2);float2 muv=float2(Mirror(uv.y),Mirror(uv.y+1));muv=clamp(muv,.01,.99);float4 col=lerp(_MainTex.Sample(_Linear,float2(.5,muv.x)),_MainTex.Sample(_Linear,float2(.5,muv.y)),blend);
        float2 levelUV=i.suv;float2 grabUV=float2(i.suv.x,1-i.suv.y);float n=.5+.5*sin((_NoiseTex2.Sample(_Linear,float2(levelUV.x*30,levelUV.y*15+_P0.y*.12)).r*3+_NoiseTex.Sample(_Linear,float2(levelUV.x*4,levelUV.y*2+_P0.y*.04)).r)*6.28*2.5);n=n*3-floor(n*3);n=.5+n*.5;float specks=n;if(n>.99995){float add=_NoiseTex2.Sample(_Linear,float2(levelUV.x*30,levelUV.y*15+_P0.y*.2812)).g;col=float4(saturate(col.rgb*(1+3*add)),1);n*=1+add;}specks=n-specks;n=saturate(n*fade);col.a*=n;
        float4 cr=_PreLevelColorGrab.Sample(_Point,grabUV);float creatures=(cr.r!=0||cr.g!=0||cr.b!=0||cr.a!=0)?1:0;float depth=Depth30(_LevelTex.Sample(_Point,levelUV).r);depth=lerp(depth,min(depth,creatures*6),creatures);float td=i.c.g*42;col.a*=saturate(ILerp(clamp(-6+td,-1,29),clamp(td,0,30),depth));col.a+=specks*i.c.r;float3 grab=_GrabTexture.Sample(_Linear,grabUV).rgb;float3 result=1-(1-grab)*(1-col.rgb*col.a);return float4(result,fade);
    }
    if(kind==5) // WallLight.shader (SNOW branch intentionally neutral; room snow has its own pass)
    {
        float2 uv=i.uv;uv.y*=.7+smoothstep(.8,1,uv.y)*.3;float4 texcol=_LevelTex.Sample(_Point,i.suv);int raw=(int)round(texcol.r*255);int pal=((raw%90)/30);if(texcol.g>=16.0/255.0)pal=3;float fade=1-(1-Pulse(abs(uv.x*2-1),1,.1+uv.y*.5))*(1-uv.y);float dist=Depth01(texcol.r);
        // Standalone parity guard: encoded pure air is white/sky depth 30. The source WallLight math
        // naturally collapses to zero there, but tiny RT/format deviations in RVE left residual additive
        // light in empty space. Treat the canonical LevelTex sky code as authoritative so wall lights
        // terminate on geometry instead of painting a floating cone through air.
        float isSky=step(254.5,round(texcol.r*255.0));if(isSky>.5)return 0;
        float2 dir=float2(cos(i.c.a*6.2831853),sin(i.c.a*6.2831853))*2;float uni=.5,n=0;
        if(_P1.x>.5){uni=_UniNoise.Sample(_Linear,i.suv*float2(2,1)*8+dir).g;float2 move=(_P1.y>.5)?0:dir*_P0.y*.05;uni+=_UniNoise.Sample(_Linear,i.suv*float2(2,1)*8-move+i.suv*3*uni).r;uni*=.5;n=uni*2-1;fade+=n*.01;}
        float centerDist=fade*.48;float2 hi=i.suv-dir*.003*pow(max(centerDist*2,1e-5),.25);if(_P1.x>.5){centerDist+=uni*(.04+dist*.08)*saturate(uv.y);float a=(i.c.a+n*(.12+dist*.08)*saturate(uv.y))*6.2831853;dir=float2(cos(a),sin(a))*2;}
        float2 sh=i.suv-dir*pow(centerDist+.5,1.25)*pow(dist,2)*.1,oldScreen=i.suv-dir*pow(centerDist+.5,1.25)*pow(dist,2)*.1;centerDist=1-(1-centerDist)*saturate(ILerp(-.1,.1,uv.y));float sd=Depth01(_LevelTex.Sample(_Point,sh).r),hd=Depth01(_LevelTex.Sample(_Point,hi).r);
        // Unity's _GrabTexture lookup is screen-space. RVE's GPU render target is vertically flipped
        // relative to LevelTex, so convert only at the actual grab sample. The old port sampled i.suv
        // directly and vertically mirrored terrain occlusion/shadows.
        float2 grabNow=float2(i.suv.x,1-i.suv.y);
        if(dist>5.0/30.0){float4 g=_GrabTexture.Sample(_Point,grabNow);if(g.r>1.0/255.0||g.g!=0||g.b!=0)return 0;}if(sd>5.0/30.0){float2 oldGrab=float2(oldScreen.x,1-oldScreen.y);float4 g=_GrabTexture.Sample(_Point,oldGrab);if(g.r>1.0/255.0||g.g!=0||g.b!=0)sd=6.0/30.0;}
        float shadow=dist-sd-(pal==1?0:2.0/30.0);shadow=pow(saturate(shadow),lerp(1-dist,.5,.5));float hiL=hd>dist+.05?sin(centerDist*6.28):0;if(pal==0){float sd2=Depth01(_LevelTex.Sample(_Point,i.suv-dir*.01*centerDist).r);if(sd2<dist&&sd2>dist-.1)shadow=lerp(shadow,1,pow(centerDist*2,2.5-4*centerDist));}float d=dist;if(dist<.2)dist=pow(1-dist*5,.35);else dist=saturate((dist-.2)*1.3);dist=1-dist;dist*=pow(max(0,pow(max(0,1-pow(centerDist*2,2)),3.5)),lerp(.5,3.5,d));dist=saturate(lerp(dist,0,shadow)-shadow*.3);if(pal==0)dist*=.8;else if(pal==2)dist=pow(max(dist,0),.8);else if(pal==3){dist*=.2;hiL=0;}float mask=dist*(.65+hiL*.35);float3 col=i.c.rgb*(1+smoothstep(0,1,mask))*mask*2;float4 result=float4(saturate(col),saturate(mask));if(_P1.z>.5)result*=Pulse(uv.x*2-1,0,.8);return result;
    }
    if(kind==6) // WallLightFlat first/alpha pass; second additive pass uses same shape with additive pipeline
    {
        float glw=(1-Pulse(abs(i.uv.x*2-1),1,1+i.uv.y*.1))*saturate(Pulse(i.uv.y,.3,.3,.7))*(1-i.uv.y)*.65;return saturate(float4(i.c.rgb,glw*i.c.a));
    }
    if(kind==7) // FlatLightBehindTerrain.shader
    {
        float dist=Depth01(_LevelTex.Sample(_Point,i.suv).r);if(dist<6.0/30.0)discard;float4 gr=_GrabTexture.Sample(_Point,i.suv);if(gr.r>1.0/255.0||gr.g!=0||gr.b!=0)discard;float cd=saturate(distance(i.uv,float2(.5,.5))*2);float c=pow(pow(max(0,1-pow(cd,2)),3.5),1);return float4(i.c.rgb,c*i.c.a);
    }
    if(kind==8) // GoldenGlow.shader
    {
        float dist=saturate(distance(i.uv,float2(.5,.5))*2);
        float effect=pow(pow(max(0,1-pow(dist,2)),3.5),1);
        float2 gp=(floor(i.suv*float2(_P0.z,_P0.w))+.5)/float2(_P0.z,_P0.w);
        float4 preGrab=_GrabTexture.Sample(_Point,gp);
        float4 grab=preGrab;
        float3 eff=float3(.529,.365,.184);
        float av=(abs(eff.r-grab.r)+abs(eff.g-grab.g)+abs(eff.b-grab.b))/3;
        grab=lerp(grab,lerp(float4(0,0,0,1),float4(eff,1),pow(1-av,10)*2),i.c.a);
        float3 vanillaOut=(grab*lerp(1,3+1-av,((grab.r+grab.g+grab.b)/3)*pow(i.c.a,3))).rgb;
        // Unity's GoldenGlow owns a GrabPass in the GrabShaders container. That grab occurs AFTER
        // KarmaFlower's two FlatLightBehindTerrain sprites in Foreground. RVE's camera GrabView is
        // captured before placed-object passes, so feeding it directly into the source formula can
        // turn the glow dark. Preserve the ShaderLab transform, but reconstruct the missing golden
        // foreground contribution as a lower bound instead of inventing a different coloured halo.
        float a=effect*i.c.a;
        float3 foregroundGold=max(preGrab.rgb,eff*(.72+effect*.78));
        float3 liveGrabApprox=lerp(preGrab.rgb,foregroundGold,saturate(a));
        float3 outc=max(vanillaOut,liveGrabApprox);
        return float4(outc,a);
    }

    if(kind==10) // HeatDistortion.shader supplied by user
    {
        // HeatDistortion.shader computes all motion in Unity screen space first, then samples
        // the GrabPass at that displaced screen position. RVE's GrabTexture is a D3D render
        // target, so ONLY the final texture lookup converts screen Y -> D3D texture Y.
        // Flipping before adding distortion mirrors the displacement and is not vanilla.
        float2 screenPos=i.suv;
        float2 textCoord=(floor(screenPos*float2(_P0.z,_P0.w))+.5)/float2(_P0.z,_P0.w);
        float h=sin((2.5*_P0.y+_NoiseTex.Sample(_Linear,float2(textCoord.x*2.2,_P0.y*-.4+textCoord.y*1.05)).r*3)*6.2831853)*.5+.5;
        float h2=sin((1.163*_P0.y+_NoiseTex.Sample(_Linear,float2(textCoord.x*1.5,_P0.y*-.4+textCoord.y*.8782)).r*3)*6.2831853)*.5+.5;
        float2 distort=float2(lerp(-1,1,h),lerp(-1,1,h2));
        float amount=saturate(distance(i.uv,float2(.5,.5))*2);amount=pow(max(0,pow(max(0,1-pow(amount,2)),3.5)),1);
        distort*=.0025*amount*i.c.a;distort.y/=_P0.w/_P0.z;
        float2 grabScreen=screenPos+distort;
        grabScreen=(floor(grabScreen*float2(_P0.z,_P0.w))+.5)/float2(_P0.z,_P0.w);
        float2 grabUV=float2(grabScreen.x,1-grabScreen.y);
        return _GrabTexture.Sample(_Point,grabUV);
    }
    if(kind==11) // WallLightFlat.shader second additive pass
    {
        float glw=(1-Pulse(abs(i.uv.x*2-1),1,1.0+i.uv.y*.1))*saturate(Pulse(i.uv.y,.3,.3,.7))*(1-i.uv.y)*.65;
        return saturate(float4(i.c.rgb*glw*i.c.a,glw));
    }
    if(kind==9) // UrbanCandleFlame.shader, supplied 1.11.8 source
    {
        float agitation=.1+i.c.a*.9;float4 creatures=_PreLevelColorGrab.Sample(_Point,i.suv);float creatureMask=(creatures.r!=0||creatures.g!=0||creatures.b!=0||creatures.a!=0)?1:0;float depth=Depth01(_LevelTex.Sample(_Point,i.suv).r);if(depth<(1-i.c.r))discard;if(i.c.r<.9&&creatureMask>0)discard;float3 bright=float3(1,.61,.38),cold=float3(.01,.12,.5);float noise=_NoiseTex.Sample(_Linear,i.uv*float2(.01,.2)+float2(_P0.y*.05+i.c.b,-_P0.y*2)).r;float n1=_NoiseTex2.Sample(_Linear,i.uv*float2(.001,.02)+float2(_P0.y*.03+i.c.g,-_P0.y)).r;float n2=_NoiseTex.Sample(_Linear,i.uv*float2(.01,.1)+float2(_P0.y*.03+i.c.b,-_P0.y)).r;noise=(noise+n1*.2)*agitation;float2 uv=i.uv;uv.x+=(n2*2-1)*uv.y*.5*agitation;float2 cuv=uv*2-1;cuv.x*=1.6;cuv.x*=1-noise*.6*uv.y;uv.y=saturate(uv.y);float tip=smoothstep(.3-noise*.01,.95,uv.y-noise*.05+.05),bot=smoothstep(.1,.6,uv.y+noise*.1);float flame=1-length(float2(cuv.x*(1.7+tip*.1),clamp(cuv.y*3.3+2.2,-1,0)-tip));float empty=1-length(float2(cuv.x*2,clamp(abs(cuv.y*2.3+1.1)-.5,0,1)));float main=smoothstep(.0001,.03+(1-uv.y)*.4,flame),emptyShape=smoothstep(.0001,.3,empty),glow=1-length(float2(cuv.x*(1.1-tip*.2),clamp(cuv.y*2.6+1.8,-2.9,0)-tip*.9)),glowShape=smoothstep(.07,.7,glow),coldBottom=smoothstep(.31,.41,glow);float3 fc=0;float smoothEmpty=saturate(1-(1-empty)*(1-empty));fc=lerp(fc,cold*2.4,(coldBottom-smoothEmpty*1.1)*(1+bot)*.5*(1-tip*3));fc=lerp(fc,lerp(cold,bright*1.7,saturate(uv.y*2-.4)),saturate(glowShape-smoothEmpty*.3*(1-bot))-main*bot);fc=lerp(fc,bright*1.5,main*(bot-smoothEmpty*.3));fc=lerp(fc,bright*1.5,(main-emptyShape)*bot);return float4(fc,max(max(fc.r,fc.g),fc.b)*.7);
    }
    if(kind==12) // UrbanCandleSSS.shader supplied by user
    {
        float candle=max(.01,CandleP3(i.c,i.uv,false).x);float d=_LevelTex.Sample(_Point,i.suv).b;if(abs(i.c.b*.9-d)>.004||d>=.999)discard;float4 creatures=_PreLevelColorGrab.Sample(_Point,i.suv);if(i.c.r<.9&&(creatures.r!=0||creatures.g!=0||creatures.b!=0||creatures.a!=0))discard;float noise=(_NoiseTex.Sample(_Linear,i.uv*float2(.02,.2)*.1+float2(_P0.y*.02+i.c.b,-_P0.y*.6+i.c.g)).r*2-1);float3 grab=_GrabTexture.Sample(_Point,i.suv).rgb;float glowGradient=i.uv.y*(1/i.c.w);glowGradient=glowGradient*1.1-candle*.1;glowGradient=smoothstep(.2-i.c.w*.1+noise*.15,1+noise*.05,glowGradient);float topIndent=(2+smoothstep(.5,1,saturate(length((float2(i.uv.x,1-i.uv.y)*float2(1,1/i.c.w)*2-1)+float2(0,1.1)))))*.333;glowGradient*=topIndent;candle=step(.01,candle)*(.1+glowGradient*.9);float3 cc=float3(1,.75-i.c.b*.1,.5-i.c.r*.1)*candle;cc=max(cc,grab);return float4(cc,.5+i.c.r*.2-(i.c.g+i.c.b)*.1);
    }

    if(kind==20) // JaggedCircle.shader (ScavengerBomb core, custom_depth)
    {
        if(TerrainAndLevel30P3(_LevelTex.Sample(_Point,i.suv).r,i.suv)<10)discard;
        float f=1-min(distance(i.uv,float2(.5,.5))*2,1);
        float n=_NoiseTex.Sample(_Linear,i.uv).r;
        f-=pow(max(n,1e-6),f*lerp(10,200,i.c.a));
        if(f<=0)discard;
        return float4(i.c.rgb,1);
    }
    if(kind==21) // JaggedSquare.shader (ExplosiveSpear rag)
    {
        if(Depth30(_LevelTex.Sample(_Point,i.suv).r)<10)discard;
        float random=frac(i.c.a*1000.0);
        float n=_NoiseTex.Sample(_Linear,float2(i.uv.y*lerp(1,10,i.c.a),(i.uv.x<.5?random:1-random)+i.uv.y)).r;
        float edgeDist=min(i.uv.x,abs(1-i.uv.x));
        n=saturate(n-1+edgeDist*4);
        if(n<.5)discard;
        return float4(i.c.rgb,1);
    }

    if(kind==17) // OESphereBase.shader
    {
        float2 suv=float2(i.suv.x,1-i.suv.y);
        float depth=i.c.a*30.0;
        float4 grabNow=_GrabTexture.Sample(_Point,suv);
        if(depth>5.0 && (grabNow.r>1.0/255.0 || grabNow.g!=0 || grabNow.b!=0)) discard;
        float levelDepth=Depth30(_LevelTex.Sample(_Point,suv).r);
        float depthMask=1-step(levelDepth,depth);
        float2 uv=i.uv;
        float2 cuv=uv*2-1;
        float fallOff=dot(cuv,cuv);
        float circleMask=smoothstep(1,.99,fallOff);
        float a1=atan2(uv.y-.5,uv.x-.5)/6.2831853;
        float a2=atan2(.5-uv.y,uv.x-.5)/6.2831853;
        float a3=atan2(uv.x-.5,uv.y-.5)/6.2831853;
        float a4=atan2(.5-uv.x,uv.y-.5)/6.2831853;
        float t=_P0.y*.5;
        float n1=_NoiseTex.Sample(_Linear,float2(a1-t,fallOff)).r;
        float n2=_NoiseTex.Sample(_Linear,float2(a2+.6+t,fallOff)).r;
        float n3=_NoiseTex.Sample(_Linear,float2(a3+.3-t*.5,fallOff)).r;
        float n4=_NoiseTex.Sample(_Linear,float2(a4+.7+t*.5,fallOff)).r;
        float maskH=saturate(abs(a2)*.3),maskV=saturate(abs(a4)*.3);
        float vert=saturate(n1-abs(maskH-1))+saturate(n2-maskH);
        float hor=saturate(n3-abs(maskV-1))+saturate(n4-maskV);
        float ring=(vert+hor)*fallOff*smoothstep(1,.7,fallOff)*circleMask;
        float3 c1=float3(1,.52,.25),c2=float3(.5,0,1);
        float3 col=lerp(c1,c2,smoothstep(.6,0,ring))*ring;
        float3 col2=saturate((1-fallOff)*c1*2-ring);
        float4 fog=Pal(1,7);
        float3 rgb=lerp(col+col2,fog.rgb,0);
        return float4(rgb*circleMask*depthMask,circleMask*depthMask);
    }
    if(kind==18) // OESphereTop.shader
    {
        float2 suv=float2(i.suv.x,1-i.suv.y);
        float depth=i.c.a*30.0;
        float levelDepth=Depth30(_LevelTex.Sample(_Point,suv).r);
        float depthMask=1-step(levelDepth,depth);
        float2 uv=i.uv*2-1;
        float basecircle=length(uv);
        float falloff=pow(max(0,smoothstep(1,.02,basecircle)*2-1),3)-.1;
        float circle=pow(max(0,smoothstep(.08,.35,basecircle)-smoothstep(.347,.351,basecircle)),3);
        float rim=pow(max(0,smoothstep(.25,.35,basecircle)-smoothstep(.347,.351,basecircle)),3)*.6;
        float2 dir=normalize(uv*float2(.5,1)+1e-6);
        float2 distCoord=suv-dir*float2(-falloff,falloff);
        float4 g=_GrabTexture.Sample(_Linear,distCoord);
        float lum=max(g.r,max(g.g,g.b));
        float4 result=float4((g.rgb*(1-(1-lum)*(1-lum))*circle + rim*float3(1,.52,.25))*depthMask, circle*depthMask);
        result.rgb*=result.a;
        return result;
    }
    if(kind==19) // OESphereLight.shader -- full 1.11.8 source port
    {
        // LevelTex is uploaded to RVE in Unity bottom-origin space. GrabTexture is a D3D render
        // target, so screen-space positions are converted only at the final Grab lookup.
        float2 textCoord=floor(i.suv*float2(_P0.z,_P0.w))/float2(_P0.z,_P0.w);
        float4 texcol=_LevelTex.Sample(_Point,textCoord);
        float falloff=smoothstep(.2,.1,distance(i.uv,.5));
        float falloff2=smoothstep(.2,0,distance(i.uv,.5));
        falloff*=falloff;
        float depth=(30*i.c.a)-5;
        float raw=round(texcol.r*255.0);
        float paletteColor=floor((fmod(raw,90.0)-depth)/30.0);
        if(texcol.g>=16.0/255.0) paletteColor=3;
        float dist=(fmod(raw-1,30.0)-depth)/30.0;
        if(texcol.r==1.0 && texcol.g==1.0 && texcol.b==1.0) dist=1.0;

        float2 dir=normalize(i.uv-float2(.5,.5)+1e-8);
        float getDepth=(texcol.r==1.0)?255.0:fmod(round(texcol.r*255.0)-((1-step(round(texcol.r*255.0),90.0))*90.0)-1.0,30.0);
        float flicker=(_NoiseTex.Sample(_Linear,float2(textCoord.x+getDepth*.2,textCoord.y+_P0.y*2)+dir).r
                     + _NoiseTex.Sample(_Linear,float2(textCoord.x+getDepth*.1,textCoord.y-_P0.y*2)+dir*.1).r)*.5;
        float flicker2=(_NoiseTex.Sample(_Linear,float2(textCoord.x+getDepth*.3,textCoord.y-_P0.y*1.5)+dir).r
                      + _NoiseTex.Sample(_Linear,float2(textCoord.x+getDepth*.2,textCoord.y+_P0.y*1.5)+dir*.1).r)*.5;

        float centerDist=clamp(distance(i.uv,.5),0,.5);
        float2 shadowPos=textCoord-dir*pow(centerDist,1.25)*pow(dist,2)*.3;
        float2 highLightPos=textCoord-(dir*.006)*(1-distance(i.uv,.5));

        float4 shadowTex=_LevelTex.Sample(_Point,shadowPos);
        float shadowRaw=round(shadowTex.r*255.0);
        float shadowDist=(fmod(shadowRaw-1,30.0)-depth)/30.0;
        if(shadowTex.r==1.0 && shadowTex.g==1.0 && shadowTex.b==1.0) shadowDist=1.0;
        float4 hiTex=_LevelTex.Sample(_Point,highLightPos);
        float hiRaw=round(hiTex.r*255.0);
        float highLightDist=(fmod(hiRaw-1,30.0)-depth)/30.0;
        if(hiTex.r==1.0 && hiTex.g==1.0 && hiTex.b==1.0) highLightDist=1.0;

        // Creature/foreground mask from the current framebuffer.
        float2 grabHere=float2(i.suv.x,1-i.suv.y);
        float4 grabColor=_GrabTexture.Sample(_Point,grabHere);
        if(grabColor.r>1.0/255.0 || grabColor.g!=0.0 || grabColor.b!=0.0) discard;

        if(shadowDist>(5.0+depth)/30.0)
        {
            float2 oldShadowScreen=i.suv-dir*pow(centerDist,1.25)*pow(dist,1.5)*.3;
            float2 oldShadowGrab=float2(oldShadowScreen.x,1-oldShadowScreen.y);
            float4 oldGrab=_GrabTexture.Sample(_Point,oldShadowGrab);
            if(oldGrab.r>1.0/255.0 || oldGrab.g!=0.0 || oldGrab.b!=0.0) shadowDist=(6.0+depth)/30.0;
        }

        float shadow=dist-shadowDist-(paletteColor==1?0:2.0/30.0);
        shadow=pow(saturate(shadow),lerp(1.0-dist,.5,.5));
        float highLight=(highLightDist>dist+.05)?6.2831853:0;
        if(paletteColor==0)
        {
            float2 sd2Pos=textCoord-dir*.01*centerDist;
            float sd2Raw=round(_LevelTex.Sample(_Point,sd2Pos).r*255.0);
            float sd2=(fmod(sd2Raw-1,30.0)-depth)/30.0;
            if(sd2<dist && sd2>dist-.1) shadow=lerp(shadow,1,pow(centerDist*2.0,2.5-4.0*centerDist));
        }

        float d=dist;
        if(dist<.2) dist=pow(max(0,1-dist*5),.35); else dist=saturate((dist-.2)*1.3);
        dist=1-dist;
        dist*=pow(max(0,pow(max(0,1-pow(centerDist*2,2)),3.5)),lerp(.5,3.5,d));
        dist=saturate(lerp(dist,0,shadow)-shadow*.3);
        if(paletteColor==0) dist*=.8; else if(paletteColor==2) dist=pow(max(dist,0),.8); else if(paletteColor==3){dist*=.2;highLight=0;}
        dist*=_MainTex.Sample(_Point,i.uv).r;

        float3 sphere1=float3(1,.24,0),sphere2=float3(1,.23,1);
        float4 fog=Pal(1,7);
        float4 light=float4(lerp(sphere1,sphere2,abs(dist-flicker2)),dist*2*(.65+highLight*5*.35));
        light=lerp(light,fog,_P1.x*i.c.a*.5);
        float gate=dist*i.c.a*5*(.65+highLight*(1+falloff)*smoothstep(0,saturate(1-falloff),flicker)*.35)*(1-i.c.a)*i.c.r;
        return float4(light.rgb,1)*gate;
    }
    if(kind==24) // Warp.shader / WarpCircle.shader: authored WarpPoint screen-space distortion
    {
        // At rest WarpPoint.cs feeds _warpPointTime=-1. Warp.shader then returns the room grab unchanged.
        // Keep the exact contract: no invented orange/purple disc in idle state. _P1.y is preview warpTime.
        float warpTime=_P1.y;
        float2 grabUV=float2(i.suv.x,1-i.suv.y);
        float3 realScreen=_GrabTexture.Sample(_Linear,grabUV).rgb;
        if(warpTime<=-0.999) return float4(realScreen,0);

        float2 cuv=i.uv*2-1;float dist=length(cuv);float angleRad=atan2(cuv.x,cuv.y);float2 polar=float2(angleRad*0.318310,dist);
        float rawR=round(i.c.r*255.0),rawG=round(i.c.g*255.0),rawB=round(i.c.b*255.0),rawA=round(i.c.a*255.0);
        float vignette=floor(rawR/16.0)/15.0,darkness=fmod(rawR,16.0)/15.0;
        float spiralGap=lerp(-.3,.25,floor(rawG/16.0)/15.0),swirlIntensity=(fmod(rawG,16.0)/15.0)*3.0;
        float lensingIntensity=(floor(rawB/16.0)/15.0)*2.0,noiseIntensity=(fmod(rawB,16.0)/15.0)*4.0;
        float spiralTwist=(floor(rawA/16.0)/15.0)*120.0,agitation=(fmod(rawA,16.0)/15.0);
        float wt=saturate(warpTime),touch=saturate(warpTime+1.0);float smoothTouch=1-(cos(touch*3.14159265)*.5+.5);
        float transition=1-abs(wt-.5)*2,smoothTransition=1-(cos(saturate(transition)*3.14159265)*.5+.5);
        float firstSwirl=1-saturate(abs(ILerp(.25,.5,wt))),smoothFirst=1-(cos(firstSwirl*3.14159265)*.5+.5);
        float stabilization=saturate(ILerp(.5,1,transition)),smoothStab=1-(cos(stabilization*3.14159265)*.5+.5);
        float bell=smoothstep(0,1,saturate(transition-.5)),deact=1-saturate(abs(ILerp(.75,1,wt)));if(wt>.75)deact=smoothstep(0,1,deact);float smoothDeact=1-(cos(deact*3.14159265)*.5+.5);
        float newWorld=saturate(ILerp(.5,1,wt)),smoothNew=1-(cos(newWorld*3.14159265)*.5+.5),second=step(.50001,wt),first=1-second;
        float RAIN=_P0.y*agitation*4.0,radius=.105+transition*first+smoothTransition*second;
        float ring=1-abs(dist-radius),circle=saturate(smoothstep(radius+.1*smoothFirst,radius-.01,dist));float lensMask=circle*2-1;
        if(_P1.z>0.5) lensMask*=smoothStab; // noRing flag
        float twistIntensity=.5+smoothFirst;lensMask*=smoothTouch*(1-smoothStab)*first;
        lensMask*=lerp(smoothstep(.99-smoothTouch*.19*twistIntensity,1,ring),smoothstep(.99-smoothTouch*.09*twistIntensity,1,ring),circle);
        float2 n1uv=polar*float2(-1,10-dist*9)+float2(-RAIN*.5*(second*2-1),-polar.x+RAIN*.45*(second*2-1));
        float2 n2uv=polar*float2(1,-2.8)+float2(RAIN*.25*(second*2-1),0);float swirl=_NoiseTex.Sample(_Linear,n1uv).r+_NoiseTex.Sample(_Linear,n2uv).r;
        float spiral=sin(dist*spiralTwist-RAIN*6+angleRad*-(second*2-1))*0.5+0.5;spiral*=1-dist;swirl+=spiral*1.5*(smoothFirst+smoothNew);float swirlAvg=swirl*.5;swirl=1-swirl;
        float2 fall1=grabUV*1.5;float ang=RAIN;float ca=cos(ang),sa=sin(ang);fall1-=float2(.75,.75);fall1=float2(fall1.x*ca-fall1.y*sa,fall1.x*sa+fall1.y*ca)+float2(.75,.75);
        float2 fall2=(grabUV*.5-.25)*(2+(1-sin(_P0.y*3)*.125))+float2(1,RAIN*.25);float falling1=_NoiseTex.Sample(_Linear,fall1).r,falling2=_NoiseTex.Sample(_Linear,fall2).r,fall=1-(falling1+falling2);
        float2 warpPos=float2(_P1.w,0); // unused compatibility slot; local center is cuv origin in standalone
        float2 dir=normalize(cuv+1e-7);float localRot=(smoothFirst+smoothDeact)*swirl*-(second*2-1);
        float cs=cos(localRot),sn=sin(localRot);float2 q=cuv;q=float2(q.x*cs-q.y*sn,q.x*sn+q.y*cs);q*=1-ring*fall*.5*smoothFirst;float2 swirlOff=(q-cuv)*.5;
        float lr=lensMask*twistIntensity*lerp(swirl,1,smoothFirst);cs=cos(lr);sn=sin(lr);q=cuv;q=float2(q.x*cs-q.y*sn,q.x*sn+q.y*cs);q*=1-ring*lensMask*twistIntensity*fall*.5;float2 lensOff=(q-cuv)*.5;
        float2 fallOff=normalize(float2(falling2,falling1)+1e-7)*(fall*bell*.0025);float2 sampleUV=grabUV+swirlOff*swirlIntensity+lensOff*lensingIntensity+fallOff*noiseIntensity;
        float3 composed=_GrabTexture.Sample(_Linear,sampleUV).rgb;float darkEdge=smoothstep(2-vignette*.25+.001,2-vignette,length(grabUV*2-1));composed*=darkEdge;
        composed*=1-smoothstep(.2+transition*2,transition*2,dist+(swirl+fall)*.1)*(darkness*.9-bell*.4*(1-darkness))*smoothTouch;
        composed*=1+smoothstep(.99,1,ring)*.4*smoothTouch*first*float3(.25,.25,1);
        return float4(composed,1);
    }
    // kind 25 legacy per-object CosmeticRipple path removed in 0.3.306.
    // Source uses one camera-global MaskMaker/RippleCameraData aggregate; kinds 60-63 + 67 below
    // are the only CosmeticRipple renderer path so normal, inverted, temporal trail and gameplay
    // masks cannot diverge through an old per-object fallback.
    if(kind==60) // Aggregate CosmeticRipple ShiftMask source; draw into _RippleMask RT
    {
        int flags=(int)round(i.c.g*255.0);bool inverted=(flags&1)!=0;bool squareFlag=(flags&2)!=0;bool trail=(flags&4)!=0;
        float intensity=i.c.r,fallOff=i.c.b*.99,depthMix=i.c.a;float2 uv=i.uv*2-1;bool hasTarget=_P2.y>.5;
        float2 offset=i.suv*float2(_P0.z/max(_P0.w,1.0),1);float2 nuv=offset*5+float2(0,_P0.y*2);float2 nuv2=offset+float2(sin(_P0.y),cos(_P0.y))*.5;float2 nuv3=offset*.5+float2(0,-_P0.y*.25);
        float n=_NoiseTex.Sample(_Linear,nuv).r*.3,n2=_NoiseTex.Sample(_Linear,nuv2).r*.8,n3=_NoiseTex.Sample(_Linear,nuv3).r*.8;n=-n+n2+n3;
        fallOff+=n*fallOff;
        float4 rippleLevel=hasTarget?_PreLevelColorGrab.Sample(_Point,i.suv):_LevelTex.Sample(_Point,i.suv);
        float tDepth=Depth01(rippleLevel.r),depthIntensity=abs(depthMix*2-1);
        float depthOffset=lerp(tDepth,1-tDepth,step(depthMix,.5))*(depthIntensity+n3*depthIntensity);
        float circle=ILerp(.99-fallOff,1,length(uv)+depthOffset);
        float2 pp=smoothstep(1-fallOff,1,abs(uv));
        float square=lerp(max(pp.x,pp.y),length(pp),step(.00001,pp.x*pp.y))+depthOffset;
        float result=saturate((1-(squareFlag?square:circle))*intensity);
        float inv=1-(inverted?1.0:0.0);
        return float4(inv,inv*(trail?1.0:0.0),inv*(trail?.5:0.0),result);
    }
    if(kind==61) // RippleGrab first pass: saved trail -> current mask green channel, Blend One One
    {
        float prop=max(0,_P2.x);if(prop==0)discard;
        float2 rtuv=P3ScreenRTUV(i.suv);
        float4 low=_MainTex.SampleLevel(_Linear,rtuv,3);if(low.g==0)discard;
        float2 texUV=rtuv*float2(100,150)+_P0.y*50;
        float2 sampleUV=rtuv+float2(cos(texUV.x)*.0008,sin(texUV.y)*.0008)*saturate(.8-low.g);
        float4 old=_MainTex.SampleLevel(_Linear,sampleUV,0);
        float mapped=1.005-.005/(prop+.025);
        float noise=_NoiseTex.Sample(_Linear,rtuv*float2(6,4)-float2(0,_P0.y)).r*2-1;
        return float4(0,(old.g-saturate(noise)*.01)*mapped-.0008,0,0);
    }
    if(kind==62) // Camera LevelBlend -> LevelColor RIPPLE composite: normal + gameplay masks
    {
        float2 rtuv=P3ScreenRTUV(i.suv);
        float3 shift=_CloudsTex.Sample(_Linear,rtuv).rgb;float rippleMask=shift.x,trailMask=shift.y;
        float gameplayShiftTex=_ExtraTex0.Sample(_Linear,rtuv).x;
        bool hasTarget=_P2.y>.5,hasGameplayTarget=_P2.z>.5;
        float gameplayShiftMask=lerp(gameplayShiftTex,trailMask*.2,trailMask*1.1);
        float2 pivot=float2(.5,.5);
        float2 tailDist=P3ScaleFrom(i.suv,pivot,1-trailMask*.1+saturate(trailMask-.8)*.8);
        float normalSource=max(rippleMask,gameplayShiftTex);
        float noGameplayTargetShape=smoothstep(.2,0,abs(gameplayShiftTex-.25))*.5-saturate(gameplayShiftTex-.2);
        float sourceFactor=hasGameplayTarget?(1-normalSource*.5):(1-max(rippleMask,noGameplayTargetShape)*.5);
        float2 sourceDist=P3ScaleFrom(i.suv,pivot,sourceFactor);
        float destMix=(gameplayShiftTex>.2)?(gameplayShiftTex*.25+saturate(gameplayShiftTex-.3)):rippleMask;
        float2 destDist=P3ScaleFrom(i.suv,pivot,1-saturate(smoothstep(.3,0,destMix))*.25);
        float2 sourceUV=saturate(i.suv+sourceDist+tailDist),destUV=saturate(i.suv+destDist+tailDist);
        float4 sourceLevel=_LevelTex.Sample(_Point,sourceUV);
        float4 destination=hasTarget?_PreLevelColorGrab.Sample(_Point,destUV):_LevelTex.Sample(_Point,destUV);
        float4 gameplayDest=hasGameplayTarget?_ExtraTex1.Sample(_Point,destUV):sourceLevel;
        float4 combinedLevel=sourceLevel;bool usingNormalDestination=false,usingGameplayDestination=false;
        if(hasGameplayTarget&&gameplayShiftMask>.2)
        {
            combinedLevel=gameplayDest;usingGameplayDestination=true;
            // LevelBlend: shiftTex.z marks trail/tear depth holes. Preserve encoded .029 sentinel.
            if(shift.z>.5&&Depth30(gameplayDest.r)<5)combinedLevel=float4(.029,.029,.029,.029);
        }
        else
        {
            float grain=abs(fmod(_UniNoise.Sample(_Linear,i.uv*float2(36,16)).r+_P0.y*4,1)-.5)*2;
            if(rippleMask>.10+grain*.03)
            {
                float destDepth=Depth30(destination.r),sourceDepth=Depth30(sourceLevel.r);
                if(shift.z>.5&&destDepth<5)combinedLevel=float4(.029,.029,.029,.029);
                else{float mixv=smoothstep(.1,.20-grain*.01,rippleMask);destination.r+=-destDepth/255.0+trunc(lerp(sourceDepth,destDepth,mixv))/255.0;combinedLevel=destination;}
                usingNormalDestination=true;
            }
        }
        float2 grabUV=float2(sourceUV.x,1-sourceUV.y);float3 room=_GrabTexture.Sample(_Linear,grabUV).rgb;
        float3 sourceCurrent=P3RippleDecodeLevel(sourceLevel,sourceUV,false,false);
        float3 combinedCurrent=usingGameplayDestination?P3GameplayRippleDecodeLevel(combinedLevel,destUV,true):P3RippleDecodeLevel(combinedLevel,destUV,false,usingNormalDestination);
        float3 normalRipple=P3RippleDecodeLevel(combinedLevel,destUV,true,usingNormalDestination);
        float3 gameplayRipple=P3GameplayRippleDecodeLevel(combinedLevel,destUV,usingGameplayDestination);
        float3 outc=saturate(room+(combinedCurrent-sourceCurrent));
        float normalAmount=smoothstep(.1,.4,rippleMask)*saturate(_P1.x);outc=lerp(outc,normalRipple,normalAmount);
        float gameplayRippleMask=lerp(gameplayShiftTex,trailMask*.5,trailMask);
        float gameplayPaletteAmount=lerp(gameplayRippleMask,1.0,saturate(saturate(trailMask-.5)*2));
        float gameplayAmount=smoothstep(.1,.4,gameplayPaletteAmount);outc=lerp(outc,gameplayRipple,gameplayAmount);
        float shiftWave=smoothstep(.2,-.0,abs(rippleMask-.2))*(-.02);
        float gameplayShiftWave=smoothstep(.2,-.0,abs(gameplayRippleMask-.2))*(-.02);
        shiftWave=min(lerp(shiftWave,0,step(.2,gameplayRippleMask)),gameplayShiftWave);
        shiftWave=min(shiftWave,-smoothstep(.25,0,abs(trailMask-.8))*.02);
        outc=lerp(outc,outc*float3(.85,.89,1.4),saturate(shiftWave*-80));
        float coverage=saturate(max(max(rippleMask,trailMask),max(gameplayShiftTex,max(normalAmount,max(gameplayAmount,shiftWave*-50)))));
        return float4(outc,coverage);
    }
    if(kind==63) // SaveRippleMask: current full-res mask -> persistent half-res mask before mip generation
    {
        return float4(_MainTex.Sample(_Linear,P3ScreenRTUV(i.suv)).rgb,1);
    }
    if(kind==64) // Futile/HologramImage.shader - OverseerImage advertisement projection
    {
        // _P1 = normalized spriteRect, exactly like kind22/Hologram. i.c.rgb carries
        // (0.5+.5*panX, 0.5+.5*panY, imageIndex/25), i.c.a is the SCurve image alpha.
        float2 screenSize=max(float2(_P0.z,_P0.w),float2(1,1));
        float2 textCoord=floor(i.suv*screenSize)/screenSize;
        float2 span=max(_P1.zw-_P1.xy,1.0/screenSize);
        textCoord=(textCoord-_P1.xy)/span;
        float dst=saturate(distance(i.uv,float2(.5,.5))*2);
        float2 p=i.uv*.5+i.c.xy*.5+(float2(.5,.5)-i.uv)*.2*pow(dst,4);
        int img=(int)round(i.c.z*25.0);
        float2 atlasUV=float2((1.0/5.0)*fmod((float)img,5.0)+p.x/5.0,(1.0/5.0)*floor(img/5.0)+p.y/5.0);
        float4 texCol=_MainTex.Sample(_Linear,atlasUV);
        float4 grabCol=_GrabTexture.Sample(_Linear,float2(i.suv.x,1-i.suv.y));
        float3 effectCol=float3(1,.8,.3);
        float3 over;
        over.r=texCol.r>.5?1-(1-texCol.r)*(1-effectCol.r):texCol.r*effectCol.r;
        over.g=texCol.g>.5?1-(1-texCol.g)*(1-effectCol.g):texCol.g*effectCol.g;
        over.b=texCol.b>.5?1-(1-texCol.b)*(1-effectCol.b):texCol.b*effectCol.b;
        texCol.rgb=lerp(texCol.rgb,over,lerp(1,.56,i.c.a));
        texCol.rgb=1-(1-texCol.rgb)*(1-grabCol.rgb);
        float effectMix=pow(1-i.c.a,1.5);
        texCol.rgb=lerp(texCol.rgb,effectCol,effectMix);
        texCol.a=lerp(texCol.a,1.0,effectMix);
        float h=_NoiseTex2.Sample(_Linear,float2(textCoord.x*4,textCoord.y*8-_P0.y*10)).r;
        if(fmod(round((textCoord.y-_P0.y*.15)*400),3)==0)h+=lerp(.25,.05,i.c.a);
        if(dst>=1)discard;
        h=pow(max(h,0),lerp(lerp(.5,10,i.c.a),.5,dst));
        // RainWorld.cs: _hologramThreshold=.65 at the editor's 1x preview render scale.
        if(h>.65*i.c.a)discard;
        return texCol;
    }
    if(kind==65) // Futile/FlatLight.shader - ColdRoom.ColdBreath 20% branch
    {
        // FlatLight.shader finishes with smoothRippleClip(result,i.scrPos). Under RIPPLE the
        // default side combines GameplayRippleMask.x with ordinary RippleMask.y trail, then
        // fades RGB toward RainWorld.RippleGold*.5 while multiplying alpha by the same mask.
        float centerDist=saturate(distance(i.uv,float2(.5,.5))*2.0);
        float c=pow(pow(max(0.0,1.0-pow(centerDist,2.0)),3.5),1.0);
        float4 result=float4(i.c.rgb,c*i.c.a);
        float2 rtuv=P3ScreenRTUV(i.suv);
        float gameplay=smoothstep(0.0,.2,_ExtraTex0.Sample(_Linear,rtuv).x);
        float trail=smoothstep(.3,.9,_ExtraTex1.Sample(_Linear,rtuv).y);
        float mask=1.0-max(gameplay,trail*.8);
        result.rgb=lerp(float3(.355,.31,.87)*.5,result.rgb,mask);
        result.a*=mask;
        return result;
    }
    if(kind==66) // Futile/Hologram + local keyword ripple_both_sides - ColdRoom.ColdBreath 80% branch
    {
        // RainWorld registers HologramBothSides as Futile/Hologram with ripple_both_sides.
        // That keyword makes rippleClip() an intentional no-op, so no ripple-mask resource is needed here.
        float2 screenSize=max(float2(_P0.z,_P0.w),float2(1,1));
        float2 textCoord=floor(i.suv*screenSize)/screenSize;
        float2 span=max(_P1.zw-_P1.xy,1.0/screenSize);
        textCoord=(textCoord-_P1.xy)/span;
        float h=_NoiseTex2.Sample(_Linear,float2(textCoord.x*4,textCoord.y*8-_P0.y*10)).r*2.0;
        h-=pow(i.c.a,2.0);
        if(fmod(round((textCoord.y-_P0.y*.15)*400.0),3.0)==0.0)h+=.25;
        // RainWorld.cs sets _hologramThreshold=.65 at Futile renderScale 1 (the editor preview path).
        if(h>.65)discard;
        float h2=sin(_NoiseTex2.Sample(_Linear,float2(textCoord.x*.5+_P0.y*.002,textCoord.y*.4)).r*16+_P0.y*145.14);
        h2*=pow(abs(h2),lerp(.5,40.0,i.c.a));
        float2 uv=i.uv+float2(h2*lerp(.008+.008*h,0,pow(i.c.a,.25)),0);
        float alpha=_MainTex.Sample(_Linear,uv).a;
        return float4(i.c.rgb,alpha);
    }
    if(kind==67) // Futile/RippleMask local keyword tear - GameplayRippleGrab persistent tear
    {
        float2 cuv=i.uv*2-1;
        float depth=saturate(ILerp(-6,3,Depth30(_LevelTex.Sample(_Point,i.suv).r)));
        float rippleTrail=_MainTex.Sample(_Linear,P3ScreenRTUV(i.suv)).g;
        float t=i.c.r;
        float t1=saturate(-saturate(t*1.8)*saturate(t*1.8)*(2*saturate(t*1.8)-3));
        float tv2=saturate(t*4-1.5),t2=saturate(-tv2*tv2*(2*tv2-3));
        float tv3=saturate(t*3-1.5),t3=saturate(-tv3*tv3*(2*tv3-3));
        float rain=_P0.y*(.9+i.c.b*.3)+i.c.b*111;
        float edgeFade=smoothstep(0,.3,(1-abs(cuv.x))*(1-abs(cuv.y)*(1.2+sin((i.uv.x*2-1)*10+rain*10)*.2)));
        cuv.y+=(sin((i.uv.x*2-1)*4+rain)*.125+sin((i.uv.x*2-1)*3+rain*4.7)*.125)*t2*saturate(ILerp(.2,.5,1-abs(cuv.x)));
        float ends=Pulse(cuv.x,-2+SineSmoothP3(t2)*2,.9);
        float hOffset=_NoiseTex.Sample(_Linear,float2(cuv.x,0)*float2(1.2-ends,1.2)+float2(rain*2.5*sign(cuv.x),cuv.y*.01+rain*1.1)).r*2-1;
        hOffset*=(1-ends)*t3;cuv.y+=hOffset*.05;
        float t1ends=Pulse(cuv.x,-2+t1*2,.9),timeNoise=rain*.75,signY=sign(cuv.y);
        float noise=_NoiseTex.Sample(_Linear,cuv*float2(1.3,.4)*1.3+float2(timeNoise*2.5*signY,0)).r;
        float tinyNoise=_NoiseTex.Sample(_Linear,cuv*float2(1.3,.4)*4.3+float2(timeNoise*2.8*signY,0)).r;
        noise+=_NoiseTex.Sample(_Linear,cuv*float2(1.5,1)*.75+float2(0,timeNoise*1.5*signY)).r;
        noise+=_NoiseTex.Sample(_Linear,cuv*float2(.5,.25)-float2(timeNoise*signY,0)).r*3;
        noise=lerp(noise,2,smoothstep(.3,0,abs(cuv.y)));noise-=tinyNoise;
        float fluctTime=rain*.9+noise*.05;
        float2 fluctEnds=cuv*2*float2(1,.7-ends*.3)*.5;
        float fluctuations=sin(length(fluctEnds+float2(.5,0))*25-fluctTime*18)*.1+sin(length(fluctEnds-float2(sin(fluctTime),cos(fluctTime))*.13)*31-fluctTime*30)*.1+sin(length(fluctEnds-float2(.5,0))*20+fluctTime*20)*.1+.3;
        fluctuations*=Pulse(length(cuv),t3*.57+(1-ends)*.1,.2+noise*.10);
        float strands=_NoiseTex.Sample(_Linear,float2(cuv.x*2+cuv.y*.4,abs(cuv.y*(.01+t1*.1))-rain*.8)).r;
        float r=saturate((noise-2)*.03);float rip=Pulse(cuv.y,0,t1ends*t1*2)*.1-r;
        rippleTrail=saturate(smoothstep(0,.1+rippleTrail,rippleTrail))*t1*3*(1-t*.5)*t1ends*rip*10;
        strands=Pulse(strands,abs(cuv.y)*.5,.2+t3*2)+.1;
        float bigRip=Pulse(cuv.y,0,(.02+noise*(.07+.35*t3)*3.3*t2*(1-abs(cuv.x)))*ends)*.4*strands;
        rip+=bigRip;rip-=fluctuations*.6*t3;rip+=rippleTrail;rip=saturate(rip*depth);
        int flags=(int)round(i.c.g*255.0);float inverted=(flags&1)!=0?1.0:0.0;float leavesTrail=(flags&4)!=0?1.0:0.0;float inv=1-inverted;
        return float4(inv,inv*leavesTrail,inv*leavesTrail*.5,rip*edgeFade);
    }
    if(kind==26) // RippleDialLevel.shader
    {
        // _TerrainMask.cginc::TerrainAndLevelDepth.
        float dpth=1-i.c.a;float terrainDpth=TerrainAndLevel30P3(_LevelTex.Sample(_Point,i.suv).r,i.suv)/30.0;
        if(dpth>terrainDpth || terrainDpth==0)discard;return float4(i.c.rgb,1);
    }
    if(kind==27) // RippleTreeGlow.shader
    {
        float dpth=1-i.c.a;float terrainDpth=TerrainAndLevel30P3(_LevelTex.Sample(_Point,i.suv).r,i.suv)/30.0;
        if(dpth>terrainDpth || terrainDpth==0)discard;
        float noise=_NoiseTex.Sample(_Linear,float2(i.world.x*.02+_P0.y*.08,i.world.y*.02-_P0.y*.12)).r;
        float pulse=.55+.45*sin(_P0.y*3+i.uv.y*14+noise*5);float a=saturate(i.c.a*(.35+.65*pulse));return float4(float3(.373,.11,.831)*a,a);
    }
    if(kind==28) // RippleSpawnBody.shader core contract
    {
        float fade=smoothstep(0,.3,saturate(i.c.a));fade*=fade;float2 guv=float2(i.suv.x,1-i.suv.y);float2 nz=_NoiseTex2.Sample(_Linear,float2(i.suv.x*1.5,i.suv.y*.75+_P0.y*.1)).rg-float2(.5,.5);float2 grabPos=guv+nz*.008*fade;float4 grab=_GrabTexture.Sample(_Point,grabPos);
        float3 rippleColor=float3(.373,.11,.831)*2;float light=max(grab.r,max(grab.g,grab.b));float contrast=abs(fmod(light-_P0.y*.1,.2)-.1)/.1;float bodyAlpha=saturate(i.c.a);contrast=lerp(contrast,1-contrast,1);float3 distorted=rippleColor*lerp(.5,1,contrast);float mixv=bodyAlpha*bodyAlpha*.75*(.5+contrast*.5)*fade;return float4(lerp(grab.rgb,distorted,mixv),fade);
    }
    if(kind==37) // VoidSpawnBody.shader, Rain World 1.11.8 literal normal-spawn GrabPass core
    {
        float2 screenSize=max(float2(_P0.z,_P0.w),float2(1,1));
        float2 textCoord=floor(i.suv*screenSize)/screenSize;
        float2 grabPos=float2(i.suv.x,1-i.suv.y);
        float2 nz=_NoiseTex2.Sample(_Linear,float2(textCoord.x*1.5,textCoord.y*.75+_P0.y*.1)).rg-float2(.5,.5);
        grabPos+=nz*.008*i.c.a;
        grabPos=(floor(grabPos*screenSize)+.5)/screenSize;
        float4 grab=_GrabTexture.Sample(_Point,clamp(grabPos,0,1));
        float3 gold=float3(.529,.365,.184)*(1+i.c.r);
        return float4(lerp(grab.rgb,gold,i.c.g*i.c.a),1);
    }
    if(kind==38) // Futile/MudPit.shader source-parity pass
    {
        float2 screenSize=max(float2(_P0.z,_P0.w),float2(1,1));
        float2 textCoord=floor(i.suv*screenSize)/screenSize;
        float red=max(0,i.uv.y)*30.0;
        float light=_P1.x,cloudsSpeed=_P1.y;
        float2 lightDir=_P2.xy;float2 pixelSize=max(_P2.zw,float2(1e-6,1e-6));
        float shadow=_NoiseTex.Sample(_Linear,float2(textCoord.x*.5+_P0.y*.1*cloudsSpeed-.003*(red+1),1-textCoord.y*.5+_P0.y*.2*cloudsSpeed-.003*(red+1))).r;
        shadow=.5+sin(ModF(shadow+_P0.y*.1*cloudsSpeed-textCoord.y,1)*6.2831853)*.5;
        shadow=saturate((shadow-.5)*6+.5-light*4);
        float4 levelCol=_LevelTex.Sample(_Point,clamp(textCoord,0,1));
        float raw=round(levelCol.r*255.0);if(raw>90)raw-=90;
        float levelDepth=ModF(raw-1,30.0);if(all(abs(levelCol.rgb-float3(1,1,1))<.00001))levelDepth=30;
        // MudPit.shader GetDepth = min(LevelDepth, TerrainDepth + 1.5).
        float terrainDepth=TerrainDepth30P3(i.suv)+1.5;
        if(min(levelDepth,terrainDepth)<=red)discard;
        if(shadow!=1 && red>=5)
        {
            float2 grabScreen=textCoord+float2(-lightDir.x*pixelSize.x*(red-5),lightDir.y*pixelSize.y*(red-5));
            grabScreen=lerp(grabScreen,((grabScreen-float2(.5,.3))*(1+(red-5)/460.0))+float2(.5,.3),0);
            float4 g=_GrabTexture.Sample(_Point,clamp(float2(grabScreen.x,1-grabScreen.y),0,1));if(any(abs(g.rgb)>1.0/255.0))shadow=1;
        }
        if(red>=5)
        {
            float4 g=_GrabTexture.Sample(_Point,float2(textCoord.x,1-textCoord.y));if(g.r>1.0/255.0||g.g!=0||g.b!=0)discard;
        }
        float2 wp=i.world;
        float noise=_NoiseTex.Sample(_Linear,float2(wp.x/100.0,max(i.uv.y,0)+wp.x/300.0)).r+min(i.uv.y,0);
        float fadeNoise=_NoiseTex.Sample(_Linear,float2(wp.x,wp.y+wp.x*.2)/50.0).r;
        float lightness=(noise>.6+i.c.a*.1)*.5*saturate(light*4)+.5;
        lightness*=round(pow(min(1+i.uv.y,1),1+fadeNoise*4)*i.uv.x*5)/5.0;
        lightness*=Pal(30,7).r;
        float disturbance=saturate((abs(i.uv.y*30-(3+7*fadeNoise))-i.c.a*4)/5+1);
        lightness*=pow(disturbance,2)*.5+.5;
        return lerp(Pal(0,0),float4(i.c.rgb,1),lightness);
    }
    if(kind==39) // Futile/MudDecal.shader source-parity pass
    {
        float2 screenSize=max(float2(_P0.z,_P0.w),float2(1,1));
        // Unity's source shader can reuse the same ComputeScreenPos coordinate for both procedural
        // clouds and LevelTex because Unity's texture sampling convention lands on the authored
        // LevelGraphic texel. In RVE the encoded LevelTex is an explicitly uploaded D3D texture.
        // Sampling exactly on floor(...)/size hits texel boundaries and can read the neighbouring
        // zero/empty encoded pixel, making red==0 -> lightness<=0 -> the decal collapses to palette
        // black. Keep the source coordinate for Clouds/Noise, but sample encoded LevelTex at the
        // exact texel centre, same adaptation already used by the working Futile/Decal port.
        float2 tc=floor(i.suv*screenSize)/screenSize;
        // MudDecal's procedural clouds use screen-space tc exactly as before. LevelTex is different in
        // the standalone D3D path: depending on which camera surface supplied the encoded Drizzle
        // texture, its row origin can be opposite to the post-LevelColor target. Do not flip the whole
        // decal (that breaks the now-correct clouds/alpha). Probe the two texel-centred LevelTex rows
        // and select the one that actually contains Rain World's encoded level data. This is the same
        // semantic input MudDecal.shader receives in Unity; raw R==0 is an empty/unencoded texel, while
        // authored terrain/depth pixels are non-zero (white 255 remains the sky sentinel and is discarded).
        float2 levelTcA=(floor(i.suv*screenSize)+.5)/screenSize;
        float2 levelTcB=float2(levelTcA.x,1-levelTcA.y);
        levelTcA=clamp(levelTcA,.5/screenSize,1-.5/screenSize);
        levelTcB=clamp(levelTcB,.5/screenSize,1-.5/screenSize);
        float4 levelA=_LevelTex.Sample(_Point,levelTcA);
        float4 levelB=_LevelTex.Sample(_Point,levelTcB);
        float rawA=round(levelA.r*255.0),rawB=round(levelB.r*255.0);
        bool validA=rawA>0.5;
        bool validB=rawB>0.5;
        float2 levelTc=(!validA && validB)?levelTcB:levelTcA;
        float light=_P1.x,cloudsSpeed=_P1.y,fogAmount=_P1.z;
        float wetTerrain=_P3.x,waterLevel=_P3.y;
        float2 lightDir=_P2.xy;float2 pixelSize=max(_P2.zw,float2(1e-6,1e-6));
        float raw0=round(_LevelTex.Sample(_Point,levelTc).r*255.0);
        float ugh=ModF(ModF(raw0,90)-1,30)/300.0;
        float displace=_NoiseTex.Sample(_Linear,float2(tc.x*1.5-ugh+_P0.y*.01,tc.y*.25-ugh+_P0.y*.05)).r;
        displace=saturate((sin((displace+tc.x+tc.y+_P0.y*.1)*9.42477796)-.95)*20);
        if(wetTerrain<.5 || 1-tc.y>waterLevel)displace=0;
        float4 texcol=_LevelTex.Sample(_Point,clamp(levelTc+float2(0,displace*.001),.5/screenSize,1-.5/screenSize));
        if(all(abs(texcol.rgb-float3(1,1,1))<.00001))discard;
        float red=round(texcol.r*255.0);
        float shadow=_NoiseTex.Sample(_Linear,float2(tc.x*.5+_P0.y*.1*cloudsSpeed-.003*ModF(red,30),1-tc.y*.5+_P0.y*.2*cloudsSpeed-.003*ModF(red,30))).r;
        shadow=.5+sin(ModF(shadow+_P0.y*.1*cloudsSpeed-tc.y,1)*6.2831853)*.5;shadow=saturate((shadow-.5)*6+.5-light*4);
        if(red>90)red-=90;else shadow=1;
        int paletteColor=(int)clamp(floor((red-1)/30.0),0,2);red=ModF(red-1,30);
        if(shadow!=1 && red>=5)
        {
            float2 gp=tc+float2(-lightDir.x*pixelSize.x*(red-5),lightDir.y*pixelSize.y*(red-5));
            float4 g=_GrabTexture.Sample(_Point,clamp(float2(gp.x,1-gp.y),0,1));if(any(abs(g.rgb)>1.0/255.0))shadow=1;
        }
        float4 terrainCol=lerp(PalF(red,paletteColor+3),PalF(red,paletteColor),shadow);
        terrainCol=lerp(terrainCol,PalF(1,7),saturate(red*fogAmount/30.0));
        if(red>=5){float4 g=_GrabTexture.Sample(_Point,float2(tc.x,1-tc.y));if(g.r>1.0/255.0||g.g!=0||g.b!=0)discard;}
        float lightness=(1-shadow)*(paletteColor!=2?.2:.9);
        lightness=lightness*.5+min(red/15.0,1);
        // MudDecal.shader samples this factor from _PalTex itself. Do the same here.
        // The previous adapter supplied a CPU-side value through _P3.z; that can disagree with the
        // palette texture actually bound to this camera and collapses the whole mud tint to black.
        float pal30r=saturate(Pal(30,7).r);
        lightness*=pal30r;
        // MudPit creates this grid with TriangleMesh.MakeGridMesh(""Futile_White"", 3), then
        // ApplyPalette sets sprite.color = Region.regionParams.mudColor. Futile_White is white by
        // definition; sampling the standalone atlas view here was incorrectly multiplying mudColor
        // by a non-white/black atlas texel. Preserve the actual vanilla result directly.
        float4 sourceColor=float4(i.c.rgb,1);
        // _CloudsTex only shapes alpha. It never participates in RGB.
        float spots=(1-_NoiseTex2.Sample(_Linear,tc*float2(1400.0/397.0,800.0/212.0)).r)*.5+(1-_NoiseTex2.Sample(_Linear,tc*float2(1400.0/397.0*2.3,800.0/212.0*2.3)).r)*.5;
        float radial=pow(length(i.uv*2-1),.5);
        lightness*=radial;
        lightness=max(lightness,0);
        // Vanilla MudDecal's centre is very dark because lightness is multiplied by the radial term,
        // but in Rain World that centre sits BEHIND MudPit's surface mesh (Sand index 0 decal, then
        // surface). In the standalone renderer the surface shader cannot reproduce the exact
        // SlopedTerrainMaskGrab coverage, so letting the hidden centre contribute makes the decal
        // look like a generic black noise overlay. Preserve the source lightness, but keep the
        // visible fringe on the authoritative Region.mudColor hue instead of collapsing it to black.
        // Do not saturate source lightness before lerp: the original shader can legitimately exceed 1.
        // RVE standalone parity rule for MudDecal RGB:
        // The vanilla shader derives a lighting mix from RoomCamera's encoded _LevelTex.  Our
        // standalone LevelTex is not produced by that exact RoomCamera render-target chain, and in
        // practice its derived lightness was collapsing to palette black.  That is why every prior
        // pass changed alpha/noise but the visible decal stayed black.  The authoritative sprite
        // color in MudPit.ApplyPalette is Region.regionParams.mudColor; preserve that color directly
        // for the decal RGB and keep the vanilla CloudsTex/radial calculation exclusively for alpha.
        // This is deliberately not a guessed brown: sourceColor is the same mudColor already used by
        // the MudPit surface and assigned to sLeaser.sprites[1].color in Assembly-CSharp.
        float4 col=sourceColor;
        col.a=1.5-1.5*length(i.uv*2-1)-spots*spots;float rounded=round(col.a*4)/4.0;if(rounded<0)discard;col.a=saturate(pow(rounded,.75));return col;
    }
    if(kind==29) // VectorCircleFadable.shader literal color-index/ring contract
    {
        float centerDist=clamp(distance(i.uv,float2(.5,.5))*2,0,1);if(centerDist<1-i.c.a || centerDist==1)return 0;int ci=(int)round(i.c.r*255.0);float3 col=float3(1,1,1);if(ci==1)col=float3(1,0,0);else if(ci==2)col=float3(0,1,0);else if(ci==3)col=float3(0,0,1);else if(ci==4)col=float3(.529,.365,.184);else if(ci==5)col=0;else if(ci==6)col=float3(1,.7,.35);else if(ci==7)col=float3(.373,.11,.831);return float4(col,i.c.b);
    }
    if(kind==30) // WarpTear.shader root composite; _MainTex is the additive WarpTearMask prepass
    {
        float fade=smoothstep(0,1,i.c.b);if(fade<=0)discard;float2 cuv=i.uv*2-1;float dist=length(cuv);if(dist>=1)discard;
        float2 levelUV=i.suv,grabUV=float2(i.suv.x,1-i.suv.y),dir=normalize(cuv+1e-7);float4 levelRaw=_LevelTex.Sample(_Point,levelUV);float raw=round(levelRaw.r*255.0);float depth=Depth30(levelRaw.r);float terrainDepth=TerrainDepth30P3(i.suv);float terrainSun=TerrainMaskAtP3(i.suv).g;if(terrainDepth<depth){depth=terrainDepth;raw=clamp(terrainDepth,0,29)+31+(terrainSun>.5?90:0);}float depth01=depth/30.0;float palRaw=raw;if(palRaw>90)palRaw-=90;float pal=(palRaw/255.0)/.3;float sky=step(29.999,depth);
        float weaverBlock=i.c.g*fade,riftOpen=smoothstep(0,1,i.c.r*fade+0.00001),weaverCompleteBlock=smoothstep(.8,1,weaverBlock),weaverCompleteGold=smoothstep(.7,.9,weaverBlock);
        float time=ModF(_P0.y*.8,1.7),grain=abs(ModF(_UniNoise.Sample(_Linear,levelUV*float2(6,4)).r+_P0.y*4,1)-.5)*2;
        float noise1=_NoiseTex.Sample(_Linear,cuv*2+_P0.y*.1).r,noise2=_NoiseTex.Sample(_Linear,-cuv*1.9+_P0.y*.1*float2(1,-1)).r,noise=noise2*noise1;
        float4 tearMap=_MainTex.Sample(_Linear,grabUV+(noise*2-.5)*.06*(1-weaverCompleteGold*.3))*fade;
        float preRipple=_P1.x>.5?1.0:0.0;float3 gold=float3(1,.6,0),rippleGold=float3(.355,.31,.87),weaverCol=lerp(gold,rippleGold,preRipple);float rippleMask=_P1.x>.5?preRipple:1-preRipple;rippleMask=smoothstep(.2,.5,rippleMask);
        float weaverMask=smoothstep(.14-tearMap.r*.06,.02-tearMap.r*.06,dist)*weaverBlock*2+smoothstep(.6,0,dist+.6-weaverBlock)*.8;float goldMask=smoothstep(.7,0,dist+.6-weaverBlock*1.7)*Pulse(tearMap.r,.01+dist*.5,.3);weaverMask+=weaverCompleteBlock;riftOpen*=1-weaverMask;
        float fg=saturate(ILerp(1,5,depth)),invFg=1-fg,sinWave=sin(dist*40-_P0.y*10)*.5+.5,perBranchSin=saturate(sin(dist*7+_P0.y*9+tearMap.b*3.14159265*3)*.5+.5),revSinWave=sin(dist*40+_P0.y*2)*.5+.5;
        float waveTime=Pulse(time,.03,.03,.8),waveProg=smoothstep(.3,1,time),ring=Pulse(dist,waveProg-.1,.2,.1),bigRing=Pulse(dist,waveProg-.2,1.4-smoothstep(.3,1.7,time)*1.3,.1)*smoothstep(1.5,1,time);bigRing*=saturate(1-weaverBlock*2);ring*=saturate(1-weaverBlock*2);
        float entrance=smoothstep(.12*riftOpen+bigRing*.01-noise*.05*riftOpen,bigRing*.01+noise*.05*riftOpen,saturate(dist*(1+noise*10*(1-riftOpen)))-.01);entrance*=saturate(1-weaverBlock*2)*smoothstep(.5,1,riftOpen);
        float dro=dist*.5-riftOpen*.8,bigCrack=smoothstep(saturate(.5+dro),saturate(.7+dro)+.1,tearMap.r+entrance*riftOpen);riftOpen+=bigRing*.2*smoothstep(.75,0,dist);
        float chaosMask=smoothstep(saturate(.65+dro)+.04,saturate(.7+dro)+.07,tearMap.r+(entrance-invFg*(.1-.1*bigRing)*smoothstep(.2,0,weaverBlock))*riftOpen);float portalMask=smoothstep(.01,.2,entrance-noise*.5+bigCrack*saturate(1-dist)*.25)*riftOpen;
        float3 bgPortal=float3(0,.2,.7),portal=bgPortal*depth01*(1+grain*.2);portal=lerp(portal,float3(0,0,.07),smoothstep(.11*riftOpen,(.01+depth01*.08)*riftOpen,dist+tearMap.r*.04));portal=lerp(portal,weaverCol,saturate(weaverMask*5+weaverBlock+goldMask*(1+depth01)));
        float2 nzuv=cuv*.02+depth01*float2(0,1)*.007+noise*.01-_P0.y*float2(0,.003)+(revSinWave+bigRing*.5)*dir*saturate(.01-entrance*.01-goldMask*.02)+grain*.0005*(1+invFg);float4 colNoise=_NoiseTex2.Sample(_Linear,nzuv);colNoise*=1-(pal*2-1)*.2;colNoise.r*=.7;colNoise.g*=.5;colNoise.rgb=lerp(colNoise.rgb,weaverCol,saturate(weaverMask*(2+depth01*2)+goldMask*depth01));float3 colNoiseRaw=colNoise.rgb;
        float playerLayerHighlight=Pulse(depth,5,3),poleLayer=Pulse(depth,4,6);float3 otherSide=saturate(ILerp(15,0,depth))*colNoise.rgb;otherSide=lerp(portal,otherSide,.75);otherSide=lerp(otherSide,0,saturate(sky-goldMask));otherSide=lerp(colNoise.rgb,otherSide,saturate(fg));otherSide=lerp(otherSide,portal,entrance*.7);otherSide=lerp(otherSide,otherSide*saturate(.8+bigRing*.2+fg)+colNoise.rgb*poleLayer*(.2+bigRing*.2),smoothstep(.75+dist*.1,1+dist*.1,riftOpen));otherSide=lerp(otherSide,weaverCol,weaverCompleteGold);
        float bigDimm=smoothstep(1,.2,dist+weaverBlock)*(.2+smoothstep(.5,1,riftOpen)*.2);float distortMag=ring*(.1-depth*.002)*waveTime*(.1+rippleMask*.9)+(smoothstep(0,1,tearMap.r)*.2*bigRing+smoothstep(0,1,tearMap.g)*.1*sinWave+bigCrack*rippleMask*(.05+revSinWave))*saturate(1-playerLayerHighlight*4)+smoothstep(0,1,tearMap.r)*smoothstep(0,.35,dist)*weaverMask*.08;
        float2 distortedUV=grabUV-dir*distortMag*fade;distortedUV=float2(Mirror(distortedUV.x),Mirror(distortedUV.y));float3 grab=_GrabTexture.Sample(_Linear,distortedUV).rgb,grabNoDist=_GrabTexture.Sample(_Linear,grabUV).rgb;float greyGrab=max(grabNoDist.r,max(grabNoDist.g,grabNoDist.b));float3 recolored=greyGrab*colNoiseRaw;
        float cracks=saturate(step(.3-.2*bigRing+weaverMask*.7,tearMap.g)),tiny=step(.2+perBranchSin+weaverBlock*.8,tearMap.g);float3 final=grab;float grabGrey=max(grab.r,max(grab.g,grab.b));float3 tinted=max(grabGrey*colNoise.rgb,grabGrey*rippleGold);final=lerp(final,tinted,bigDimm*fade);final=lerp(final,otherSide,max(cracks,tiny));final=lerp(final,max(otherSide,recolored),chaosMask);final=lerp(final,portal,portalMask*saturate(fg+.5)*(1-poleLayer)+smoothstep(.4,0,dist)*chaosMask*.5*fg);final=lerp(grab,final,rippleMask);final=lerp(final,weaverCol*1.4,saturate((smoothstep(.01,1,tearMap.g*(.5+invFg*pal))+tearMap.r*.2)*weaverMask*smoothstep(1,-.2,dist)*1.6));
        return float4(final,saturate(smoothstep(1,.7,dist)));
    }
    if(kind==34) // WarpTearMask.shader exact additive branch mask; clr=(branchRandom,open,randomOffset,1)
    {
        float2 uv=i.uv*2-1;float riftOpen=smoothstep(0,1,i.c.g),noise=_NoiseTex2.Sample(_Linear,float2(abs(uv.x)+_P0.y*.5,uv.y+i.c.b)*.1).r+_NoiseTex2.Sample(_Linear,float2(abs(uv.x)-_P0.y*.25,uv.y)*.6).g;noise*=.5;
        float thin=ILerp(.1,0,abs(uv.x)),edge=smoothstep(1,.27,abs(uv.y)),side=smoothstep(1,.5,abs(uv.x));float field=saturate(ILerp(1,noise*.3,abs(uv.x)+noise*.4))-sin(uv.y*10+_P0.y*10+i.c.r*13)*.05-sin(uv.y*8+_P0.y*12+i.c.r*11)*.07;float distEdge=saturate(smoothstep(.99,.27,abs(uv.y)));
        float sinMix=max(sin(uv.y*2+i.c.b*13),sin(uv.y*2.5+i.c.b*11)),open=smoothstep(0,1,abs(uv.x*(2-1.9*smoothstep(0,1,saturate(riftOpen*1.2-.3))))),strandThin=.8*smoothstep(0,1,saturate(riftOpen*8-.9)),tearVis=saturate(smoothstep(1,.8,riftOpen));float strands=Pulse(sinMix,1,open*4+.9-strandThin)*tearVis;float riftOpening=saturate(Pulse(riftOpen,.5,.5)*2);field*=side;thin*=saturate(1-strands*riftOpening);
        return float4(field*(1-strands)*distEdge*.2,thin*edge*.3,smoothstep(.5,.1,abs(uv.x))*i.c.r*distEdge,0);
    }
    if(kind==22) // Hologram.shader - CollectToken Main/Trail/Lines
    {
        // Rain World 1.11.8 Futile/Hologram.shader. _P1 is the normalized screen spriteRect
        // (xMin,yMin,xMax,yMax); _P0.y is the global _RAIN and _P0.zw are screen dimensions.
        float2 textCoord=floor(i.suv*float2(_P0.z,_P0.w))/float2(_P0.z,_P0.w);
        float2 span=max(_P1.zw-_P1.xy,1.0/float2(_P0.z,_P0.w));
        textCoord=(textCoord-_P1.xy)/span;
        float h=_NoiseTex2.Sample(_Linear,float2(textCoord.x*4,textCoord.y*8-_P0.y*10)).r*2;
        h-=pow(i.c.a,2);
        if(fmod(round((textCoord.y-_P0.y*.15)*400),3)==0)h+=.25;
        // RainWorld.cs sets _hologramThreshold=.65 at renderScale 1 (.5 only above 1x).
        if(h>.65)discard;
        float h2=sin(_NoiseTex2.Sample(_Linear,float2(textCoord.x*.5+_P0.y*.002,textCoord.y*.4)).r*16+_P0.y*145.14);
        h2*=pow(abs(h2),lerp(.5,40,i.c.a));
        float2 duv=float2(h2*lerp(.008+.008*h,0,pow(i.c.a,.25)),0);
        float a=_MainTex.Sample(_Linear,i.uv+duv).a;
        return float4(i.c.rgb,a);
    }
    if(kind==23) // UnderWaterLight.shader - CollectToken underwater light
    {
        // Rain World 1.11.8 Futile/UnderWaterLight.shader. _P1 is normalized spriteRect.
        float2 screenSize=max(float2(_P0.z,_P0.w),float2(1,1));
        float2 textCoord=floor(i.suv*screenSize)/screenSize;
        float2 span=max(_P1.zw-_P1.xy,1.0/screenSize);
        textCoord=(textCoord-_P1.xy)/span;
        float rbcol=sin((_P0.y+_NoiseTex.Sample(_Linear,textCoord*1.2).r*3)*6.2831853)*.5+.5;
        float2 distortion=float2(lerp(-.002,.002,rbcol)*lerp(1,20,pow(i.uv.y,200)),-.02*pow(i.uv.y,8));
        distortion=floor(distortion*screenSize)/screenSize;
        float2 levelCoord=(floor(i.suv*screenSize)/screenSize-_P1.xy)/span+distortion;
        // The source shader samples LevelTex in screen coordinates after spriteRect normalization.
        // RVE's LevelTex is bottom-origin, matching P3V.suv; clamp only to avoid sampler wrap at the edge.
        levelCoord=clamp(levelCoord,0,1);
        float4 texcol=_LevelTex.Sample(_Point,levelCoord);
        float raw=round(texcol.r*255.0);
        float dist=fmod(raw-1.0,30.0)/30.0;
        if(texcol.r==1.0 && texcol.g==1.0 && texcol.b==1.0)dist=1.0;
        if(dist>6.0/30.0)
        {
            float2 grabUV=float2(i.suv.x,1-i.suv.y);
            float4 grabColor=_GrabTexture.Sample(_Linear,grabUV);
            if(grabColor.r>1.0/255.0 || grabColor.g!=0.0 || grabColor.b!=0.0)dist=6.0/30.0;
        }
        float2 dir=normalize(i.uv-float2(.5,.5)+1e-8);
        float centerDist=saturate(distance(i.uv,float2(.5,.5))*2);
        textCoord+=centerDist*dir*.02;
        float d=dist;
        if(dist<.2)dist=pow(max(0,1-dist*5),.35);else dist=saturate((dist-.2)*1.3);
        dist=1-dist;
        dist*=pow(max(0,pow(max(0,1-pow(min(centerDist+d*.5,1),2)),3.5)),1);
        float whatToSine=_P0.y*6+_NoiseTex.Sample(_Linear,float2((d/10)+lerp(textCoord.x,.5,d/3)*2.1,(_P0.y*.1)+(d/5)+lerp(textCoord.y,.5,d/3)*2.1)).r*7;
        float col=sin(whatToSine*6.2831853)*.5+.5;
        textCoord+=dir*.15*pow(1-centerDist,1.7);
        whatToSine=_P0.y*2.7+_NoiseTex.Sample(_Linear,float2((d/7)+lerp(textCoord.x,.5,d/5)*1.3,(_P0.y*-.21)+(d/8)+lerp(textCoord.y,.5,d/6)*1.3)).r*6.33;
        float col2=sin(whatToSine*6.2831853)*.5+.5;
        if(pow(max(col,col2),47)>=.8)dist=pow(max(dist,0),.6+.4*centerDist);
        dist*=lerp(1,max(col,col2),pow(centerDist,1.5));
        return float4(i.c.rgb,dist*i.c.a*lerp(.75,.5,centerDist));
    }
    if(kind==16) // UrbanShadowGradient.shader (vehicle mask)
    {
        float g=smoothstep(.5,.2,abs(i.uv.x-.5))*smoothstep(.5,.2,abs(i.uv.y-.5));
        g*=.2+i.c.a*.7;return float4(g,g,g,g);
    }
    if(kind==13 || kind==14 || kind==15) // UrbanLife / UrbanLifeShadow / UrbanLifeFirstLayer
    {
        bool shadow=(kind==14);bool first=(kind==15);float intensity=i.c.g;float2 windowCoord=shadow?float2(lerp(_P1.z,_P1.w,i.uv.x),lerp(_P1.x,_P1.y,i.uv.y)):float2(lerp(_P1.z,_P1.w,i.uv.x),lerp(_P1.y,_P1.x,i.uv.y));
        float clouds=0;if(first){clouds=_NoiseTex.Sample(_Linear,i.uv*float2(.5,.1)+i.c.a*3.14159265).r+_NoiseTex.Sample(_Linear,i.uv*float2(1.5,-.8)+i.c.a*6.2831853).r*.25;intensity=.8*clouds;float4 creatures=_PreLevelColorGrab.Sample(_Point,i.suv);if(creatures.r!=0||creatures.g!=0||creatures.b!=0)return 0;}
        float startingOpacity=lerp(0,.3,intensity);float2 fade=float2(.5,.1+i.c.r*.39);float dither=abs(frac(_UniNoise.Sample(_Linear,i.suv*float2(6,4)).r+_P0.y*4)-.5)*2;float edgeFade=smoothstep(fade.x,fade.y,abs(i.uv.x-.5))*smoothstep(fade.x,fade.y,abs(i.uv.y-.5));float opacity=lerp(0,startingOpacity,i.c.r);
        float blur=UrbanBlurP3(windowCoord);
        float shadows=saturate(1-blur*1.3);if(first)shadows=saturate(shadows+clouds*2);float alpha=shadows*edgeFade;alpha=clamp(alpha+dither*lerp(.2-opacity*.2,.02,intensity)*step(.0001,alpha),0,1);return float4(Pal(8,5).rgb,alpha*opacity);
    }

    if(kind==31) // GhostSkin.shader - loose Illustrations ghostScales/ghostBand/ghostPlates
    {
        float2 getPos=float2((i.uv.x-.5-lerp(-1.0,1.0,i.c.y))*lerp(.05,1.0,i.c.x),i.uv.y*2.7);
        getPos.x=floor(getPos.x*32.0)/32.0;getPos.y=floor(getPos.y*64.0)/64.0;
        float4 texCol=_MainTex.Sample(_Point,getPos);float glimmer=0;
        if(texCol.r>0)glimmer=_NoiseTex2.Sample(_Linear,float2(texCol.r,_P0.y*.02+i.c.y*.2+i.c.w*.3)).r;
        glimmer=max(0,glimmer-i.c.z);float4 base=Pal(2,7);base.a=1;
        return lerp(base,float4(.529,.365,.184,1),glimmer);
    }
    if(kind==32) // GhostBall.shader - SpinningTop head, GhostBall/GhostBallRipple share the same source shader
    {
        const float PI=3.14159265359;float3 pos=float3(i.uv.x*2-1,i.uv.y*2-1,0);float z2=1-pos.x*pos.x-pos.y*pos.y;if(z2<=0)discard;pos.z=sqrt(z2);
        float cc=cos(i.c.y*PI*2),ss=sin(i.c.y*PI*2);pos.yz=float2(pos.y*cc+pos.z*ss,pos.z*cc-pos.y*ss);
        float2 uv=float2(atan2(pos.x,pos.z)/PI+.5+i.c.x,1-acos(pos.y)/PI);uv.x=floor(uv.x*32)/32;uv.y=floor(uv.y*64)/64;
        float4 texCol=_MainTex.Sample(_Point,uv*float2(2,1));float glimmer=0;if(texCol.r>0)glimmer=_NoiseTex2.Sample(_Linear,float2(texCol.r,_P0.y*.02+i.c.x*.2)).r;
        glimmer=max(0,glimmer-saturate(uv.y*3-1.8));float4 base=Pal(2,7);base.a=1;return lerp(base,float4(.529,.365,.184,1),glimmer);
    }

    if(kind==36) // OutPostAntler.shader, Rain World 1.11.8
    {
        float y=(i.uv.y+i.c.a)*1.5; y-=floor(y);
        float h=_NoiseTex.Sample(_Linear,float2(i.uv.x,y)).r;
        h=(h<.5)?(h*h):sqrt(max(h,0));
        h-=sin(y*7.0*3.14)*.7;
        h=lerp(h,i.uv.y*2.0,min(abs(.5-i.uv.y)*3.0,1.0));
        if(h<.8)return 0;
        if(h<.9)return float4(i.c.rgb,.5);
        return float4(i.c.rgb,1);
    }

    if(kind==40) // Watcher/BallToy.shader - source port core
    {
        const float PI=3.14159265359;float2 uv=i.uv*2-1;float len=length(uv);float3 light=Pal(20,5).rgb;float3 color=i.c.rgb;
        float h1=smoothstep(1,0,length(uv+float2(.5,-.5))),h2=smoothstep(1,0,length(uv+float2(-.5,.5)));float edge=smoothstep(.7,1,len);float circle=step(len,.95);
        float ring=step(.90,len)*step(len,1.0);float rot=i.c.a*PI*8;float cs=cos(rot),sn=sin(rot);float2 q=uv+.2;q=float2(q.x*cs-q.y*sn,q.x*sn+q.y*cs)-.2;
        float2 m=abs(fmod(q*float2(PI*.5,1)*1.25,2)-1);m=lerp((.2+edge*.3).xx*.5,1-(.2+edge*.3).xx*.5,m);float a=saturate(ILerp(.3,.7,m.y));float hex=step(abs(m.x-a),.2+edge*.3);
        float3 col=color*.75+h2*.4*light;col=lerp(col,color+h1*.5*light,saturate(hex+ring));return float4(col,saturate(hex*circle+ring));
    }
    if(kind==41) // Watcher/SoftToy.shader body
    {
        const float PI=3.14159265359;float2 uv=i.uv*2-1;float len=length(uv);float angle=atan2(uv.x,uv.y);float noise=_NoiseTex.Sample(_Linear,float2(angle*.30+_P0.y*sin(i.c.a*11)*.01,len*.1+i.c.a*1.3)).r;
        return float4(i.c.rgb*(.5+noise*smoothstep(.3,1,len)*.7),step(len+noise*.67,1));
    }
    if(kind==42) // Watcher/SoftToy.shader eye keyword
    {
        float2 uv=i.uv*2-1;float len=length(uv);float3 basec=lerp(PalF(1,7).rgb,.5,.5);float3 ep=float3(sin(i.c.a*11+_P0.y*.1*i.c.a)*.75,cos(i.c.a*9+_P0.y*.11*i.c.a)*.75,.3+.1*sin(i.c.a+_P0.y*.23*i.c.a));
        float hole=step(length(uv+float2(ep.y*.8,-ep.x*.8)),.15);float pulsev=smoothstep(.7,0,abs(uv.y-ep.x));float shape=step(abs(uv.x+sin(ep.y)*pulsev),ep.z*pulsev)*step(len,1);float3 ec=lerp(i.c.rgb,basec,.5);ec=lerp(ec,ec.zxy*.5,hole);return float4(ec*(.75+len*.25),shape);
    }
    if(kind==43) // Watcher/SpinToy.shader body (non-glyph pass)
    {
        const float PI=3.14159265359;float tilt=i.c.x*2-1;if(abs(tilt)<.00001)tilt=.00001;float3 light=Pal(20,5).rgb;float3 color=lerp(PalF(1,7).rgb,.5,.5);float3 hi=color+light*.3*-sign(tilt);float2 cuv=(i.uv*2-1)*2;float2 tc=cuv;tc.y+=(1-abs(tilt))*sign(tilt)*.76;tc.y/=tilt;float tm=i.c.a;float ang=tm*PI;float cs=cos(-ang),sn=sin(-ang);tc=float2(tc.x*cs-tc.y*sn,tc.x*sn+tc.y*cs);tc=abs(tc)*1.4;float sq=step(tc.x,1)*step(tc.y,1);
        float p1=sin((tm+1)*PI+PI*1.25),p2=sin((tm+.5)*PI+PI*1.25),p3=sin(tm*PI+PI*1.25),p4=sin((tm-.5)*PI+PI*1.25);float pl1=(p2<p1)*step(cuv.x,p1)*step(p2,cuv.x),pl2=(p3<p2)*step(cuv.x,p2)*step(p3,cuv.x),pl3=(p4<p3)*step(cuv.x,p3)*step(p4,cuv.x);
        float l1=saturate(ILerp(p1,p2,cuv.x)),l2=saturate(ILerp(p2,p3,cuv.x)),l3=saturate(ILerp(p3,p4,cuv.x));float hh1=lerp(p4,p1,l1),hh2=lerp(p1,p2,l2),hh3=lerp(p2,p3,l3);float coord=cuv.y;coord+=(1-abs(tilt))*sign(tilt)*.76;coord/=tilt;float aa=(1/abs(tilt))*1.518-abs(tilt);pl1*=step(hh1,coord)*step(coord,hh1+aa);pl2*=step(hh2,coord)*step(coord,hh2+aa);pl3*=step(hh3,coord)*step(coord,hh3+aa);
        float3 sides=color+light*.4,forward=color*.7;float3 c1=lerp(sides,forward,sin((tm+.5)*PI)),c2=lerp(sides,forward,sin(tm*PI)),c3=lerp(sides,forward,sin((tm-.5)*PI));float3 outc=0;outc=lerp(outc,c1,pl1);outc=lerp(outc,c2,pl2);outc=lerp(outc,c3,pl3);outc=lerp(outc,hi,sq);return float4(outc,saturate(sq+pl1+pl2+pl3));
    }
    if(kind==44) // Watcher/DaemonEye.shader - standalone source port core
    {
        const float PI=3.14159265359;float2 n=(i.uv*2-1)*2;float wave=sin(length(n)*15-_P0.y*10);float depth=i.c.a+wave*.01;float levelDepth=TerrainAndLevel30P3(_LevelTex.Sample(_Point,i.suv).r,i.suv)/30.0;float depthDif=saturate(levelDepth-depth);float2 rn=n+wave*normalize(n+1e-6)*.1;rn+=float2(0,-1)*_NoiseTex.Sample(_Linear,n*float2(1,.3)).r*.1;float2 eye=(i.c.rg*2-1)*.8;float dist=length(rn-eye),refl=length(rn+eye*.5);float circle=smoothstep(.8,0,dist);circle=floor(circle*15)/15;circle=pow(circle,7)*8;float glow=1/((dist+1)*(dist+1));float anti=floor(smoothstep(.3,0,refl)*5)/5*.1;float3 gold=float3(1,.72,.12);float3 eyeCol=(circle+anti)*gold+glow*.2*lerp(float3(.373,.11,.831),1,.2);eyeCol*=smoothstep(2,.4,length(n));eyeCol*=1+smoothstep(0,1,smoothstep(.4,0,abs(i.c.b-.8))*.5);
        float2 guv=float2(i.suv.x,1-i.suv.y);float2 dir=normalize(n+1e-6);guv+=wave*float2(dir.x,-dir.y)*.05*smoothstep(1,.8,length(n))*pow(depthDif,1.5);float3 grab=_GrabTexture.Sample(_Linear,guv).rgb;float3 fog=PalF(1,7).rgb;float3 blk=PalF(saturate(depth)*29,0).rgb;blk=lerp(blk,fog,depth);float3 finalc=grab;finalc=lerp(blk,finalc,max(smoothstep(.1,0,depthDif),smoothstep(.7,1,length(n))));finalc=lerp(grab,finalc,max(.5,i.c.b));if(depth<levelDepth)finalc+=eyeCol*saturate(depthDif*10)*smoothstep(1,.8,length(n))*.5*i.c.b;return float4(finalc,1);
    }

    if(kind==45) // Watcher/ARZapper.shader - source formula + standalone depth integration
    {
        float2 cuv=i.uv*2-1;
        float temp=i.c.r,coolDown=i.c.g,ratio=max(.0001,i.c.b);
        float distortionAmount=smoothstep(0,1,ILerp(.5,1,temp));
        float variant=_P1.x;
        float2 grabUV=float2(i.suv.x,1-i.suv.y);

        if(variant>2.5) // keyword: glow
        {
            float3 g=_GrabTexture.Sample(_Linear,grabUV).rgb;
            float m=ARZEdgeFade(cuv,.95,1)*(.25*temp+.4*distortionAmount);
            float3 col=ARZZCol(temp*(.3+m*.3));

            // ARZapperGlow itself has no LevelTex branch in Unity; its natural fit comes from the
            // full RoomCamera/LevelColor composition underneath it. RVE's standalone grab lacks part
            // of that depth-composited context, so a large glow quad could read as a flat rectangle in
            // pure air. Reconstruct only that missing integration: look for nearby non-sky LevelTex
            // samples and let the glow reach full strength as it approaches actual room surfaces.
            float2 px=float2(1.0/max(_P0.z,1.0),1.0/max(_P0.w,1.0));
            float d0=Depth30(_LevelTex.Sample(_Point,i.suv).r);
            float dn=d0;
            dn=min(dn,Depth30(_LevelTex.Sample(_Point,i.suv+float2(px.x*3,0)).r));
            dn=min(dn,Depth30(_LevelTex.Sample(_Point,i.suv-float2(px.x*3,0)).r));
            dn=min(dn,Depth30(_LevelTex.Sample(_Point,i.suv+float2(0,px.y*3)).r));
            dn=min(dn,Depth30(_LevelTex.Sample(_Point,i.suv-float2(0,px.y*3)).r));
            float surfaceNear=saturate(ILerp(30,8,dn));
            float airMix=lerp(.18,1.0,surfaceNear);
            m*=airMix;
            col*=lerp(.35,1.0,surfaceNear);

            float3 glowResult=lerp(g,g+col,distance(g,saturate(col)));
            return float4(glowResult,m);
        }

        float middle,bars,ends;
        if(variant>1.5) // keyword: omniDirectional
        {
            middle=ARZEdgeFade(cuv,.9,1)*(.5*temp+.4*distortionAmount);
            bars=smoothstep(3,.6,length(cuv))*2;
            ends=ARZEdgeFade(cuv,.9,.5+temp*.5)*(.5*temp+.4*distortionAmount);
        }
        else
        {
            middle=Pulse(cuv.y,0,2);
            bars=Pulse(abs(cuv.x),.5,.5);
            if(variant>.5)ends=Pulse(i.uv.y,1,saturate(.5+temp*2));
            else ends=Pulse(abs(cuv.y),1,.5+saturate(temp*.5*2));
        }

        float2 dir=normalize(cuv+1e-7);
        float strength=1-length(cuv);
        float2 distortion=dir*sin(middle*40+strength*40-_P0.y*50)*bars*middle*.00005*distortionAmount;
        float2 sampleGrab=float2(i.suv.x+distortion.x,1-(i.suv.y+distortion.y));
        float3 grab=_GrabTexture.Sample(_Linear,sampleGrab).rgb;
        float depth=Depth30(_LevelTex.Sample(_Point,i.suv+distortion).r);

        // Literal ARZapper.shader depth path. In particular sky/air decodes to 30, which makes
        // firstLayer=0 and therefore mask=0: the electric field does not become a flat overlay in air.
        float firstLayer=saturate(ILerp(9,0,depth));
        float fade=ARZEdgeFade(cuv,.1+firstLayer*.3,ratio);
        float innerGlow=Pulse(firstLayer,.6,.5);
        float glowShape=lerp(middle,ends,coolDown+temp*.2);
        temp*=1+innerGlow*.2;
        float3 zapperCol=ARZZCol(temp*glowShape);
        float3 finalColor=grab+zapperCol*innerGlow*3;
        float mask=step(.1,firstLayer);
        float4 pre=_PreLevelColorGrab.Sample(_Point,grabUV);
        float creatures=(pre.r==0)?1:0;
        if(depth>5)mask*=creatures;
        grab=lerp(grab,finalColor,fade);
        return float4(grab,mask);
    }

    if(kind==46) // Futile/JaggedCircle - core fragment from Watcher toy shader
    {
        float2 uv=i.uv;float2 p=uv-float2(.5,.5);float f=1-min(length(p)*2,1);float n=_NoiseTex.Sample(_Linear,uv).r;
        f-=pow(max(n,1e-5),max(.001,f*lerp(10,200,saturate(i.c.a))));if(f<=0)return 0;return float4(i.c.rgb,1);
    }
    if(kind==47) // Futile/DynamicLevelDaemonCrown - exact CrownSegment shape core
    {
        float2 uv=i.uv*2-1;uv*=float2(2,.5);if(uv.y>0)uv*=float2(1,3);uv+=float2(0,-.5);uv*=1.2;
        float depth=1-i.c.r*.95;float sphere=pow(saturate(length(uv)),2);depth+=sphere*.05;if(sphere>.9)return 0;
        float blob=1-depth;
        // The Unity shader writes this into DynamicLevelElementGrab then LevelTexCombiner.
        // For the standalone preview, resolve the same depth into palette terrain color instead of drawing a fake noisy sprite.
        float d=saturate(1-blob);float3 blk=PalF(saturate(d)*29,0).rgb;float edge=saturate((.9-sphere)/.18);
        float light=step(.1,dot(normalize(float3(-uv.x*.35,-uv.y*.35,1)),normalize(float3(.25,.45,8))));
        float3 col=blk*(.55+.45*light);return float4(col,edge);
    }

    if(kind==48) // Watcher/PearlReaderArm.shader - exact source fragment
    {
        float alpha=i.c.a*.5+.5;float s=.15*(1-alpha*.4);float seg=smoothstep(2,0,abs((ModF(i.uv.y,s)/s)*2-1));float roundness=Pulse(i.uv.x,.5,.5);float wide=step(seg,.95);float shape=step(smoothstep(.8,1.2,seg),roundness);float3 col=i.c.rgb;col=lerp(col*.2,col,wide);col=lerp(col,lerp(col*.9,1,(1-roundness)*.2),wide);col=lerp(col,lerp(col*3,1,.5),(1-wide)*step(roundness,.87));return float4(col,shape);
    }
    if(kind==49) // Watcher/PearlReaderHolder.shader - exact holder distortion core
    {
        float2 uv=i.uv*2-1;float len=length(uv);float2 dist=normalize(uv+1e-7);float aspect=_P0.z/max(1.0,_P0.w);float ring=Pulse(len,.5+sin(_P0.y*10)*.05,.2);float halfMask=smoothstep(-.5,.2,uv.y);ring*=halfMask;dist.y*=aspect;float2 guv=float2(i.suv.x,1-i.suv.y);float2 dscreen=float2(dist.x,-dist.y);float4 grab=_GrabTexture.Sample(_Linear,clamp(guv-dscreen*ring*.004*i.c.a,0,1));grab.rgb=lerp(grab.rgb,grab.rgb*(1+.51*smoothstep(.5,1,i.c.a+sin((_P0.y*10)*.1)*i.c.a)*halfMask),saturate(1-len));return float4(grab.rgb,1);
    }
    if(kind==50) // Watcher/PearlReaderProjectionGlow.shader, ray keyword
    {
        // Source encodes the ray endpoint's screen coordinate in vertex color RG and samples
        // _PearlReaderGrab there; B is unused and A is rayFade*.25.
        float2 src=float2(i.c.x,1-i.c.y);float3 col=_MainTex.Sample(_Linear,clamp(src,0,1)).rgb*i.c.a;
        float4 clr=float4(col,i.c.a);clr=lerp(clr.wwww*.2,clr,saturate(i.uv.y*3));return clr*Pulse(i.uv.y,.2,.2,.8)*smoothstep(1,0,length(i.uv.x*2-1));
    }
    if(kind==51) // Watcher/PearlReaderProjectionGlow.shader, non-ray
    {
        // RG = projection center in screen coordinates, B = max(rawSize/screenSize), A = rayFade.
        float2 center=float2(i.c.x,1-i.c.y);float3 sum=0;[unroll]for(int j=0;j<10;j++){float a=j*.2*3.14159265359+_P0.y*333;float2 off=float2(sin(a),-cos(a))*i.c.z*.25*(1+sin(_P0.y*777)*.1);sum+=_MainTex.Sample(_Linear,clamp(center-off,0,1)).rgb;}
        float l=max(1e-6,length(sum));float3 col=sum/l*.5*i.c.a;return float4(col,i.c.a)*smoothstep(1,0,length(i.uv*2-1));
    }
    if(kind==52) // PearlReaderGrab + PearlReaderContent + PearlReaderProjection combined for standalone preview
    {
        // _P1 = projection center.xy / owner size.zw, _P2.x = debug, _P2.y = opaque.
        // Vanilla first renders each PearlContent element into _PearlReaderGrab and then samples that
        // target through PearlReaderProjection. RVE cannot insert an extra Unity GrabPass mid-frame,
        // so perform both source stages in one pass while preserving the content texture, crop geometry,
        // scanlines, radial mask, noise and screen blend.
        float4 tex=_MainTex.Sample(_Linear,i.uv);float contentA=tex.a*i.c.a;float3 content=tex.rgb*i.c.rgb;
        // PearlReaderContent.shader uses _IsText for the glyph mesh: RGB comes from vertex color and
        // alpha is (1-lightness(texture))*vertex alpha rather than the texture alpha.
        if(_P2.z>.5){float glyphL=max(tex.r,max(tex.g,tex.b));content=i.c.rgb;contentA=(1-glyphL)*i.c.a;}
        if(contentA<=.0001)return 0;
        if(_P2.x>.5)return float4(content,contentA);
        float2 psz=max(_P1.zw,float2(1,1));float2 pc=(i.world-_P1.xy)/psz+.5;float2 puv=pc*2-1;float len=saturate(length(puv*1.2));if(len>=1)return 0;
        float alpha=smoothstep(0,1,contentA);float2 ncoord1=float2(pc.x*4+_P0.y*.4,pc.y*8-_P0.y*10);float2 ncoord2=float2(pc.x*4.1-_P0.y*.4,pc.y*8.1-_P0.y*9);
        float h=_NoiseTex2.Sample(_Linear,ncoord1).b,h2=_NoiseTex2.Sample(_Linear,ncoord2).g;float distMask=smoothstep(.5*alpha,.8+.4*alpha,len);
        float n=.2;float scl=pc.y*20-_P0.y*.15*40;float scan=ModF(scl,n)/n;float every=step(ModF(scl,n*2),n);h=lerp(h,h2,every);scan=smoothstep(.5,0,abs(scan-.5));
        float l=max(content.r,max(content.g,content.b));if(_P2.y>.5)l=saturate(ILerp(-.1+scan*.1,.3,l));l*=alpha;h+=scan*lerp(.1,.08,l);content*=1+h*.2;h=pow(max(h,1e-5),lerp(lerp(.5,10,l),.5,len));
        float3 raw=content;
        if(_P2.y<=.5)
        {
            float3 grab=_GrabTexture.Sample(_Linear,float2(i.suv.x,1-i.suv.y)).rgb;float3 effect=float3(.4,.4,.4);
            float3 over;over.r=raw.r>.5?1-(1-raw.r)*(1-effect.r):raw.r*effect.r;over.g=raw.g>.5?1-(1-raw.g)*(1-effect.g):raw.g*effect.g;over.b=raw.b>.5?1-(1-raw.b)*(1-effect.b):raw.b*effect.b;
            raw=lerp(raw,over,1-l);raw=1-(1-raw)*(1-grab);raw=lerp(raw,effect,pow(1-l,1.5));
        }
        float thresh=.65*(1-distMask*.4);if(_P2.y<=.5)thresh*=.5+l*.9;float activation=1.5-alpha*.5+smoothstep(.3,.8,h)*.6;float mask=step(h*(3-alpha*2),thresh);return float4(raw*activation,mask*contentA);
    }

    if(kind==53) // PearlContent -> _PearlReaderGrab composition prepass
    {
        // _P1=center.xy/raw crop size.zw; _P2.z = _IsText.
        float2 halfSz=max(_P1.zw*.5,float2(.5,.5));float2 rel=abs(i.world-_P1.xy);if(rel.x>halfSz.x||rel.y>halfSz.y)return 0;
        float4 tex=_MainTex.Sample(_Linear,i.uv);if(_P2.z>.5){float glyphL=max(tex.r,max(tex.g,tex.b));return float4(i.c.rgb,(1-glyphL)*i.c.a);}return float4(tex.rgb*i.c.rgb,tex.a*i.c.a);
    }
    if(kind==54) // Watcher/PearlReaderProjection.shader over composed _PearlReaderGrab
    {
        // _MainTex is RVE's PearlReaderGrab target. _P2.x=debug, _P2.y=opaque.
        float2 luv=i.uv*2-1;float len=saturate(length(luv*1.2));float2 scr=float2(i.suv.x,1-i.suv.y);
        if(_P2.x>.5){float3 dbg=_MainTex.Sample(_Linear,clamp(scr,0,1)).rgb;return float4(dbg*(1-step(1,len)*.2),i.c.a);}
        if(len>=1)return 0;float alpha=smoothstep(0,1,i.c.a);float2 tc=i.uv;
        float2 ncoord1=float2(tc.x*4+_P0.y*.4,tc.y*8-_P0.y*10),ncoord2=float2(tc.x*4.1-_P0.y*.4,tc.y*8.1-_P0.y*9);
        float h=_NoiseTex2.Sample(_Linear,ncoord1).b,h2=_NoiseTex2.Sample(_Linear,ncoord2).g;float distMask=smoothstep(.5*alpha,.8+.4*alpha,len);float2 dst=normalize(luv+1e-7)*distMask*(.09-alpha*.05);
        float n=.2,scl=tc.y*20-_P0.y*.15*40-dst.y*3;float scan=ModF(scl,n)/n;float every=step(ModF(scl,n*2),n);h=lerp(h,h2,every);scan=smoothstep(.5,0,abs(scan-.5));dst*=1+scan*(1-alpha*.9)*.5;
        float2 displaced=clamp(scr-float2(dst.x,-dst.y),0,1);float3 raw=_MainTex.Sample(_Linear,displaced).rgb;float thresh=.65*(1-distMask*.4);float l=max(raw.r,max(raw.g,raw.b));
        if(_P2.y>.5)l=saturate(ILerp(-.1+scan*.1,.3,l));l*=alpha;h+=scan*lerp(.1,.08,l);raw*=1+h*.2;h=pow(max(h,1e-5),lerp(lerp(.5,10,l),.5,len));
        if(_P2.y<=.5){float3 grab=_GrabTexture.Sample(_Linear,scr).rgb;float3 effect=float3(.4,.4,.4);float3 over;over.r=raw.r>.5?1-(1-raw.r)*(1-effect.r):raw.r*effect.r;over.g=raw.g>.5?1-(1-raw.g)*(1-effect.g):raw.g*effect.g;over.b=raw.b>.5?1-(1-raw.b)*(1-effect.b):raw.b*effect.b;raw=lerp(raw,over,1-l);raw=1-(1-raw)*(1-grab);raw=lerp(raw,effect,pow(1-l,1.5));thresh*=.5+l*.9;}
        float activation=1.5-alpha*.5+smoothstep(.3,.8,h)*.6;float mask=step(h*(3-alpha*2),thresh);return float4(raw*activation,mask);
    }

    if(kind==57 || kind==58) // Futile/SKLightning.shader default / foreground keyword
    {
        // _P1.xyz = _SKLightningColor; _P2.xy = LightningMaker.coord; _P2.z = _waterLevel;
        // _P2.w = _SKLightningBlindness.x.  Vertex green is reconstructed from the exact
        // TriangleMesh endpoint colors: bottom=coord.y, top=coord.x.
        float2 texCoord=i.suv;float levelCol=_LevelTex.Sample(_Point,texCoord).r;float depth=Depth30(levelCol);
        float3 skCol=_P1.xyz;float g=lerp(_P2.y,_P2.x,i.uv.y);float4 clr=float4(i.c.r,g,i.c.b,i.c.a);
        float edgeFade=smoothstep(.5,.3,abs(i.uv.y-.5));float sidesFade=smoothstep(.5,.2,abs(i.uv.x-.5));
        float fgMult=(kind==58) ? .5 : 1.0;
        float bigNoise=_NoiseTex.Sample(_Linear,texCoord+clr.y*.2+float2(_P0.y*.01,-_P0.y*4)).r;
        float bn=bigNoise*2-1;
        float noise=_NoiseTex2.Sample(_Linear,i.uv*.0001+clr.y*.5*fgMult+float2(_P0.y*.01,-_P0.y*.09)).r;
        noise+=_NoiseTex2.Sample(_Linear,-i.uv*.0005+clr.y*.4*fgMult+float2(_P0.y*.1,_P0.y*.01)).r;
        float n=noise-1;n*=smoothstep(.4,.2,abs(i.uv.y-.5));
        float reveal=saturate(ILerp(.1+clr.x,clr.x,clr.y));float peak=Pulse(clr.y,clr.x,.1);float fade=smoothstep(1,.9,clr.z);
        float breakup=saturate(ILerp(.25,1,clr.z));float discharge=Pulse(clr.z,.125,.125,.75)+clr.a*.5;float mask=1-abs(clr.y*2-1);
        if(kind==58)
        {
            float blind=smoothstep(0,2,_P2.w);float instability=smoothstep(.5,1,clr.x);float c=smoothstep(0,.125,clr.x)*fade*.05+Pulse(clr.y,1,.3)*.3*(1-clr.x)-.02*blind;
            float coreField=abs(i.uv.x-.5+n*(.1+clr.x*.5)+bn*instability*.2)+bigNoise*instability*.3;
            float glowField=abs(i.uv.x-.5+n*(.05+clr.x*.05)+bn*instability*.1)+bigNoise*instability*.3;
            float core=smoothstep(c,-.2+c,coreField+clr.z+clr.z*noise)*edgeFade;
            float glow=smoothstep(.2+c,-.1+c,glowField+clr.z)*edgeFade;
            float levelMask=saturate(ILerp(3,6,depth));
            return float4(core.xxx*(1-blind*.3)+glow*lerp(float3(1,1,.5),skCol,blind),core*blind)*levelMask;
        }
        else
        {
            float watermask=clamp(1-smoothstep(_P2.z,_P2.z+.20*smoothstep(0,.82,bigNoise),1-i.suv.y),0,1);
            float levelMask=saturate(ILerp(28,30,depth));
            float c=reveal*fade*(.05+peak*.2+discharge*saturate(.1-bn*clr.z))*saturate(lerp(1-clr.y,mask,discharge)+peak*(1-clr.x)*.5);
            float coreField=abs(i.uv.x-.5+n*(.1+clr.z*.3))+breakup;
            float core=smoothstep(c,-.08+c,coreField);float coreGlow=smoothstep(c*3,-.6+c*3,coreField);
            float glow=smoothstep(.3-(1-discharge),-.5-(1-discharge),abs(i.uv.x-.5))*.25*saturate(discharge-breakup);glow+=coreGlow;glow*=edgeFade*sidesFade;
            float alpha=max(min(glow,edgeFade)*.3*clr.x,core);core=saturate(core*step(abs(i.uv.y-.5),.43));glow*=.3;
            return float4(core.xxx+glow*skCol,core)*levelMask*watermask;
        }
    }

    if(kind==59) // Futile/SKLightning.shader flash keyword (BG flash)
    {
        float2 dir=normalize(i.uv*2-1+1e-7);float depth=Depth30(_LevelTex.Sample(_Point,i.suv).r);float levelMask=saturate(ILerp(20,30,depth));
        // Rain World uses the global cloudsTexture here; Pass3 binds that same runtime texture as _CloudsTex.
        float clouds=_CloudsTex.Sample(_Linear,i.suv*.7+float2(_P0.y*.01,0)).r;
        float highlight=clouds-_CloudsTex.Sample(_Linear,i.suv*.7+float2(_P0.y*.01,0)-dir*.055+sin(_P0.y*20)*.0005).r;highlight=smoothstep(0,.45,highlight);
        float3 flashCol=lerp(float3(1,1,1),_P1.xyz,.25);float len=length(i.uv*2-1),l1=ILerp(1,0,len),l2=smoothstep(.8,.3,len);
        float t=Pulse(i.c.a,.3,.2,.8),t2=Pulse(i.c.a,.3,.2,.5);clouds=l2*levelMask*(Pulse(clouds,1.9-t*1.3,.3)+highlight*t);
        return float4(flashCol*clouds*.1+(l1*.2+l1*levelMask*.3)*t2,l1*levelMask*.3*t2);
    }

    if(kind==56) // Futile/DustWaveLevel.shader + DustFlowRenderer final-field contract
    {
        float mPos=i.c.r;
        float2 screenSize=max(float2(_P0.z,_P0.w),float2(1,1));
        float2 tc=(floor(saturate(i.suv)*screenSize)+.5)/screenSize;
        float4 levelTex=_LevelTex.Sample(_Point,tc);
        float sky=0;
        if(levelTex.r*255.0>90.0){sky=.1;levelTex.r-=0.3529411764705882;}
        float depth=ModF(levelTex.r*254.0,30.0);
        if(levelTex.r>0.3529411764705882)depth=255.0;
        float2 grabUV=float2(i.suv.x,1-i.suv.y);float4 grab=_GrabTexture.Sample(_Point,grabUV);
        bool hasGrab=(grab.r>1.0/255.0||grab.g>1.0/255.0||grab.b>1.0/255.0);
        if(depth<1.0)return 0;
        if(hasGrab)depth=7.0;
        depth*=.03;

        // _MainTex is the CPU-resolved output of DustFlowRenderer. WorldPos maps exactly to
        // DustWave's room+40 padded texture (20 tiles on every side).
        float2 roomTiles=max(_P1.xy,float2(1,1));
        float2 mapCoord=(i.world+float2(400,400))/((roomTiles+40.0)*20.0);
        float3 flow=_MainTex.Sample(_Linear,clamp(mapCoord,0,1)).rgb;
        float2 dustFlow=flow.xz;
        float t=_P0.y;
        float noise1=_NoiseTex.Sample(_Linear,dustFlow*float2(2,4)+float2(t,t*.3)*.4).r;
        float edge=smoothstep(.9,1,dustFlow.y)*.1;
        float mask2=smoothstep(mPos+.02,mPos+.02+noise1*.3,dustFlow.x+edge);
        float mask3=saturate(smoothstep(mPos,mPos+.1,dustFlow.x+edge))*.2;
        float2 tileCorr=float2(400.0/((roomTiles.x+40.0)*20.0),400.0/((roomTiles.y+40.0)*20.0));
        float noise3=_CloudsTex.Sample(_Linear,tc*2+float2(-t*.05+noise1*.1,t*.1)-mask3+tileCorr).r;
        float windNoise1=_CloudsTex.Sample(_Linear,tc*2+float2(t*1.5+noise1*.1,t*.1)-mask3+tileCorr).r;
        float noise4=_CloudsTex.Sample(_Linear,tc*3*float2(.571,.891-noise1*.1)+mask3+float2(.123,-t*.2+.311)+tileCorr).r;
        float windNoise2=_CloudsTex.Sample(_Linear,tc*3*float2(.371,.891-noise1*.1)+mask3+float2(t*1.8,-.1)+tileCorr).r;
        float noisemix=smoothstep(.5,1.5,lerp(noise3+noise4,windNoise1+windNoise2,(flow.g+sky)*(1-mPos)));
        float resultv=smoothstep(-.5,2,noisemix+noise1);float3 result=resultv*float3(.44,.36,.37);
        float3 result2=float3(.176,.144,.148)+noise1*float3(.132,.108,.111);
        float mask=smoothstep(0,1-noisemix*.8,depth+mask2*.4)*step(mPos+(1-result.x)*.1,dustFlow.x+edge);
        result=lerp(result2,result,mask);
        return float4(result,mask2*depth);
    }

    if(kind==55) // Futile/ElectricDeath.shader, Rain World 1.11.8 source port
    {
        float2 screenSize=max(float2(_P0.z,_P0.w),float2(1,1));
        float2 textCoord=floor(i.suv*screenSize)/screenSize;
        float4 texcol=_LevelTex.Sample(_Point,textCoord);
        if(texcol.r>=.9999 && texcol.g>=.9999 && texcol.b>=.9999)return 0;
        float depth=ModF(round(texcol.r*255.0)-1.0,30.0)/30.0;
        if(depth<1.0/30.0)return 0;
        float2 grabScreen=float2(i.suv.x,1-i.suv.y);
        if(depth>5.0/30.0){float4 g=_GrabTexture.Sample(_Point,grabScreen);if(g.r!=0||g.g!=0||g.b!=0)return 0;}
        float2 grabCoord=textCoord+(textCoord-float2(.5,.5))*.4*depth;
        grabCoord+=(_NoiseTex2.Sample(_Linear,float2(grabCoord.x*.5,grabCoord.y*.25+_P0.y*124.12)).xy-float2(.5,.5))*.01;
        float h1=_NoiseTex2.Sample(_Linear,float2(depth*.055+_P0.y*.01,_P0.y*.07)).r;
        float l=.5-.5*sin(_NoiseTex.Sample(_Linear,float2(grabCoord.x*.1-_P0.y*.012,grabCoord.y*.15+_P0.y*.32)).r*3.14159265*lerp(4,7,h1)-h1*2+_P0.y*9.16);
        float l2=.5+.5*sin(_NoiseTex.Sample(_Linear,float2(grabCoord.x*.1-_P0.y*.012,grabCoord.y*.15+.5+_P0.y*.32)).r*3.14159265*lerp(7,4,l)+h1*.1+_P0.y*9.16);
        l=l*min(l2+.5,1);
        float h2=.5-.5*sin(_NoiseTex.Sample(_Linear,float2(grabCoord.x*.8+_P0.y*.0421,grabCoord.y*.6+_P0.y*.091)).r*3.14159265*lerp(7.2,5.4,h1)+l*lerp(0,4,h1)+_P0.y*14.6+depth*.20);
        float h3=.5+.5*sin(_NoiseTex.Sample(_Linear,float2(grabCoord.x*1.2+_P0.y*.0621,grabCoord.y*.8+_P0.y*.16)).r*3.14159265*(5+h2)-l*lerp(3,0,h1)+_P0.y*11.6-depth);
        float h4=.5+.5*sin(_NoiseTex.Sample(_Linear,float2(grabCoord.x*2-_P0.y*.0121,grabCoord.y*1.2+_P0.y*.182)).r*3.14159265*(6-h3)+i.c.b*2.21+_P0.y*8.6+depth*.95);
        h4*=lerp(.9999,1,l*i.c.a);h2=max(h2,lerp(l*l,l2*l2,h3)*i.c.a);h3*=lerp(.9999,1,i.c.a);
        float h=1-(1-h2)*(1-h3)*(1-h4);h=pow(max(h,1e-6),lerp(300000,12000,l*i.c.a*i.c.a));h*=pow(max(l,1e-6),lerp(.8,.2,i.c.a));
        if(h>.5)return float4(0,1,0,(1-depth)*.6*i.c.a);
        return float4(l,0,0,0);
    }

    if(kind==35) // DeathFall.shader, exact 1.11.8 core fragment contract
    {
        float dist=Depth01(_LevelTex.Sample(_Point,i.suv).r);
        float2 grabUV=float2(i.suv.x,1-i.suv.y);
        if(dist>6.0/30.0)
        {
            float4 pre=_PreLevelColorGrab.Sample(_Point,grabUV);
            if(pre.r>1.0/255.0 || pre.g!=0 || pre.b!=0)return 0;
        }
        float4 grab=_GrabTexture.Sample(_Point,grabUV);
        dist=saturate(ILerp(.1,.3,dist));
        float amount=pow(max(dist,0),.3)*smoothstep(1,-.5,i.uv.y);
        float l=max(grab.r,max(grab.g,grab.b)); // _Functions.cginc lightness()
        float blend=saturate(ILerp(.2+sin(_P0.y*10)*.1,0,l));
        float3 col=lerp(grab.rgb*l*.2,(1-grab.rgb)*.1*i.c.a,blend);
        float denom=max(1e-6,1-i.c.a*.1);
        return float4(col,ILerp(0,denom,amount)*i.c.a);
    }

    if(kind==33) // GhostDistortion.shader - SpinningTop/Ghost local distortion sprite
    {
        float2 screenSize=max(float2(_P0.z,_P0.w),float2(1,1));float dist=saturate(distance(i.uv,float2(.5,.5))*2);float2 dir=normalize(i.uv-float2(.5,.5)+1e-8);
        float h=0;[unroll]for(int j=0;j<4;j++)h+=_NoiseTex2.Sample(_Linear,float2(i.uv.x*.25,i.uv.y*.125+_P0.y*.2)+normalize(float2(.5,.5)-i.uv+1e-8)*.2*j).r;h=h*.25;h=lerp(-1,1,h);
        float effect=pow(pow(sin(saturate((dist-.5)*2)*3.14159265),5),.65);if(dist<.75)effect=max(effect,pow(saturate((dist-.2)*1.8),2));
        float2 g=float2(i.suv.x,1-i.suv.y),gdir=float2(dir.x,-dir.y);float2 grabPos=g+gdir*.01*h*saturate(sin(dist*3.14159265))*i.c.a;grabPos+=gdir*.04*effect*sin(dist*20-_P0.y*13.1);
        grabPos=(floor(grabPos*screenSize)+.5)/screenSize;float4 grab=_GrabTexture.Sample(_Point,clamp(grabPos,0,1));float4 scr=float4(max(grab.r,-66.0/255.0),max(grab.g,131.0/255.0),max(grab.b,203.0/255.0),1);return lerp(grab,scr,(1-dist)*.5);
    }

    if(kind==68) // Watcher/Futile/Sandstorm.shader, source port
    {
        float2 worldPos=_P2.xy+i.suv*float2(_P0.z,_P0.w);
        float levelDpth=Depth30(_LevelTex.Sample(_Point,i.suv).r)/30.0;
        // _TerrainMask.cginc: terrain.r = 2 - mask.r*3; TerrainAndLevelDepth=min(level,terrain).
        // Dedicated room-global Watcher _SlopedTerrainMask.
        float terrainDpth=TerrainMaskAtP3(i.suv).r;
        levelDpth=min(levelDpth,terrainDpth);
        if(levelDpth>6.0/30.0)
        {
            float4 g=_GrabTexture.Sample(_Point,float2(i.suv.x,1-i.suv.y));
            if(g.r>1.0/255.0||g.g!=0||g.b!=0)levelDpth=6.0/30.0;
        }
        float4 dustColor=_P3;float4 blackColor=Pal(0,0);
        float SampleN1=_NoiseTex.Sample(_Linear,float2(worldPos.x/10000.0,_P0.y*.5)*.4).r*_NoiseTex.Sample(_Linear,float2(worldPos.x/10000.0,_P0.y*.5)*1.5).r*1.5;
        float SampleN2=_NoiseTex.Sample(_Linear,float2(worldPos.y/8000.0+.5,_P0.y*.35)*.4).r*_NoiseTex.Sample(_Linear,float2(worldPos.y/8000.0+.5,_P0.y*.35)*1.5).r*1.5;
        float distortion=SampleN1*.5+SampleN2*.25;
        float2 scroll=_P1.xy;float surface=_P1.z;float intensity=_P1.w;
        if(surface>0)
        {
            float2 muv=clamp(worldPos/max(_P2.zw,float2(1,1)),0,1);
            float mask=_MainTex.Sample(_Linear,muv).a;
            float2 muv2=clamp((worldPos+float2(0,distortion*200-50))/max(_P2.zw,float2(1,1)),0,1);
            mask=max(mask,_MainTex.Sample(_Linear,muv2).a);mask=pow(min(mask*1.5,1.0),.8);mask*=lerp(.2,1,min(levelDpth*2,1));intensity=lerp(intensity,1,surface*mask);
        }
        distortion=lerp(.5,distortion,intensity);
        float2 aCoord=worldPos+float2(0,distortion*500)-scroll;
        float2 auv=aCoord/256.0*float2(.05,.3);float layerA=_NoiseTex.Sample(_Linear,auv*.4).r*_NoiseTex.Sample(_Linear,auv*1.5).r*1.5;
        float4 grain=_UniNoise.Sample(_Point,frac(floor(aCoord)/256.0));layerA*=lerp(grain.r,1,layerA*.9);
        float2 bCoord=worldPos+float2(0,distortion*400+100)-scroll*.7;float layerB=_CloudsTex.Sample(_Linear,bCoord/256.0*float2(.05,.3)).r;
        bCoord=worldPos+float2(0,distortion*50)-scroll*.5;layerB=max(layerB,_CloudsTex.Sample(_Linear,bCoord/256.0*float2(.05,.3)+.5).r);
        float2 cCoord=worldPos-scroll*.2;float layerC=_CloudsTex.Sample(_Linear,cCoord/256.0*float2(.2,.6)).r;cCoord=worldPos-scroll*.18;layerC=max(layerC,_CloudsTex.Sample(_Linear,cCoord/256.0*float2(.15,.3)+.5).r);layerC*=saturate(_NoiseTex.Sample(_Linear,cCoord/256.0*float2(.06,.15)).r*4-1);layerC*=step(1.0,levelDpth);
        layerA=(pow(max(layerA,0),.8)*.25+.75)*pow(intensity,2);layerB=sqrt(max(layerB-max(1-2*intensity,0),0))*intensity;layerC*=min(max(_P1.w,surface)*3,1);
        float4 col=lerp(dustColor,blackColor,.5*(1-i.uv.y)+grain.g*.02)*layerA;col+=lerp(dustColor,blackColor,.6)*layerB*(1-col.a);col+=blackColor*layerC*.1*(1-col.a);col+=lerp(dustColor,blackColor,pow(saturate(1-levelDpth),1.25))*.5*pow(intensity,2)*(1-col.a);
        // _RippleClip.cginc smoothRippleClipAdditive, normal side:
        // mask = 1 - max(gameplay ripple color mask, 0.8 * trail mask).
        float2 rtuv=P3ScreenRTUV(i.suv);
        float gm=smoothstep(0,.2,_ExtraTex0.Sample(_Linear,rtuv).x);
        float trail=smoothstep(.3,.9,_ExtraTex1.Sample(_Linear,rtuv).y);
        float mask=1-max(gm,trail*.8);
        col.rgb=lerp(float3(.355,.31,.87)*.5*col.a,col.rgb,mask);
        col*=mask;
        return col;
    }
    if(kind==69) // Futile/LocustClusterShadow.shader
    {
        float4 data=_MainTex.Sample(_Linear,i.uv);if(data.a<=0)discard;float4 shadow=float4(1.0/255.0,0,0,1);
        if(any(data.rg>0)){float2 wing=float2(1-data.g,data.b*2-1);wing=wing*i.c.r+float2(wing.y,-wing.x)*i.c.g;if(abs(wing.y)<wing.x*.3)return shadow;}
        if(data.r<=.5)discard;return shadow;
    }
    if(kind==70) // Futile/VoidCeiling.shader, source visual contract
    {
        float2 sampleCoord=float2(((i.uv.x/max(i.c.x,1e-4))/max(i.c.y,1e-4)+(_P1.x/700.0))*.1+i.c.z,min(.99,i.uv.y));
        float2 dpOff=float2(.5,2.0/3.0)-i.suv;dpOff.y/=-2;
        float dp=_MainTex.Sample(_Linear,sampleCoord).r;dp=min(1,dp+max(0,((1-i.uv.y)-.9)*15));
        float clds=_CloudsTex.Sample(_Linear,sampleCoord*float2(35,30)+float2(0,-_P0.y*.025)+dpOff*2.21*dp).r;
        float clds2=_CloudsTex.Sample(_Linear,sampleCoord*float2(70/max(i.c.x,1e-4),60)+float2(0,_P0.y*.018)+dpOff*lerp(.1,.2,clds)*dp).r;
        clds=clds2>.5?2*clds*clds2:1-2*(1-clds)*(1-clds2);float sv=dp;dp=clds>.5?2*dp*clds:1-2*(1-dp)*(1-clds);dp=lerp(sv,dp,pow(i.uv.y,3));
        float4 texCol=_MainTex.Sample(_Linear,sampleCoord+dpOff*.15*dp);texCol.r=clds>.5?2*texCol.r*clds:1-2*(1-texCol.r)*(1-clds);
        float noise=_NoiseTex.Sample(_Linear,float2((sampleCoord.x*2+dpOff.x*.25*dp)*3,((sampleCoord.y+clds*.05)*4+dpOff.y*.25*dp)*.75-.125*_P0.y)).r;noise=.5+sin(noise*3*6.2831853+.05*_P0.y)*.5;
        float n2=_NoiseTex.Sample(_Linear,float2((sampleCoord.x*2+dpOff.x*.2*dp)*6,((sampleCoord.y+clds*.05)*4+dpOff.y*.2*dp)*1.5-.175*_P0.y)).r;noise*=.5+sin(n2*3*6.2831853+.05*_P0.y)*.5;noise=pow(1-noise,4);clds*=pow(lerp(1,.5,noise),.4);dp=saturate((dp-lerp(.05,.15,noise))*1.2);
        float3 eff=Pal(31,5).rgb;float q=round(max(.01,texCol.r)*max(.01,clds)*4)/4;float3 col=lerp(float3(0,0,0),float3(.3,.3,.3),q);col=lerp(col,eff,1-i.uv.y);eff=lerp(eff,float3(0,0,1),pow(i.uv.y,3)*noise);col=lerp(col,eff,round(pow(noise,10)*3)/3)*saturate(i.c.x*1.5+.05);float alpha=round(saturate(pow(dp,lerp(.01,.2,noise)))*3)/3;
        float2 rtuv=P3ScreenRTUV(i.suv);float gm=smoothstep(0,.2,_ExtraTex0.Sample(_Linear,rtuv).x);float trail=smoothstep(.3,.9,_ExtraTex1.Sample(_Linear,rtuv).y);float mask=1-max(gm,trail*.8);float4 result=float4(col*i.c.w,alpha);result.rgb=lerp(float3(.355,.31,.87)*.5,result.rgb,mask);result.a*=mask;return result;
    }
    if(kind==71) // Futile/FlatWaterLight.shader - VoidSea worm lights
    {
        float2 textCoord=(floor(i.suv*float2(_P0.z,_P0.w))+.5)/float2(_P0.z,_P0.w);
        // RoomCamera.cs:843 _spriteRect remap, exactly as FlatWaterLight.shader.
        textCoord=(textCoord-_P1.xy)/max(_P1.zw-_P1.xy,float2(1e-6,1e-6));
        float rbcol=sin((_P0.y+_NoiseTex.Sample(_Linear,textCoord*1.2).r*3)*6.2831853)*.5+.5;
        float2 distortion=float2(lerp(-.002,.002,rbcol)*lerp(1,20,pow(i.uv.y,200)),-.02*pow(i.uv.y,8));
        distortion=floor(distortion*float2(_P0.z,_P0.w))/float2(_P0.z,_P0.w);
        float dist=1.0;float2 dir=normalize(i.uv-float2(.5,.5)+1e-8);float centerDist=saturate(distance(i.uv,float2(.5,.5))*2);
        textCoord+=centerDist*dir*.02;dist*=pow(max(0,pow(max(0,1-pow(min(centerDist,1),2)),3.5)),1);
        float what=(_P0.y*6)+_NoiseTex.Sample(_Linear,float2(lerp(textCoord.x,.5,0)*2.1,_P0.y*.1+lerp(textCoord.y,.5,0)*2.1)).r*7;
        float col=sin(what*6.2831853)*.5+.5;textCoord+=dir*.15*pow(1-centerDist,1.7);
        what=(_P0.y*2.7)+_NoiseTex.Sample(_Linear,float2(lerp(textCoord.x,.5,0)*1.3,_P0.y*-.21+lerp(textCoord.y,.5,0)*1.3)).r*6.33;
        float col2=sin(what*6.2831853)*.5+.5;if(pow(max(col,col2),47)>=.8)dist=pow(max(dist,0),.6+.4*centerDist);
        dist*=lerp(1,max(col,col2),pow(centerDist,1.5));float4 result=float4(i.c.rgb,dist*i.c.a*lerp(.75,.5,centerDist));
        float2 rtuv=P3ScreenRTUV(i.suv);float gm=_ExtraTex0.Sample(_Linear,rtuv).x;float rm=_ExtraTex1.Sample(_Linear,rtuv).y;float mask=1-max(smoothstep(0,.2,gm),smoothstep(.3,.9,rm)*.8);
        result.rgb=lerp(float3(.355,.31,.87)*.5,result.rgb,mask);result.a*=mask;return result;
    }
    if(kind==72) // Futile/ColoredSprite2.shader - RegionGate graphics
    {
        float2 textCoord=(floor(i.suv*float2(_P0.z,_P0.w))+.5)/float2(_P0.z,_P0.w);
        textCoord=(textCoord-_P1.xy)/max(_P1.zw-_P1.xy,float2(1e-6,1e-6));
        float4 texcol=_MainTex.Sample(_Linear,i.uv);if(texcol.a<=0)discard;
        float dpth=lerp(1-i.c.a,1,texcol.r);float terrain=Depth30(_LevelTex.Sample(_Point,textCoord).r)/30.0;
        // ColoredSprite2.shader uses TerrainAndLevelDepth(_LevelTex,textCoord,_spriteRect).
        // Direct screen-mask sampling is the inverse of TerrainAtLevelPos's spriteRect remap.
        terrain=min(terrain,TerrainDepth30P3(i.suv)/30.0);
        if(terrain>6.0/30.0){float4 g=_GrabTexture.Sample(_Point,float2(i.suv.x,1-i.suv.y));if(g.r>1.0/255.0||g.g!=0||g.b!=0)terrain=6.0/30.0;}
        if(dpth>terrain)discard;float4 rc=PalF(lerp(.5,29.5,dpth),lerp(.5,2.5,texcol.b));
        if(any(i.c.rgb<.999))rc=lerp(rc,i.c,.25);rc=lerp(rc,Pal(1,7),dpth*saturate(_P2.x));return float4(clamp(rc.rgb,1.0/255.0,1),texcol.a);
    }
    if(kind==73) // Futile/VoidWormBody.shader, supplied 1.11.8 source
    {
        float jagg=_NoiseTex.Sample(_Linear,float2(i.uv.y*lerp(300,900,i.c.z)+i.c.w*(i.uv.x<.5?-1:1)*.2,((i.uv.y*lerp(3,1,pow(max(i.uv.y,0),.5)))+i.c.w)*30)).r*min(i.uv.y+.1,1);
        jagg-=pow(max(1-abs(i.uv.x-.5)*2,0),.15)*1.5;if(jagg>0)discard;
        float h=pow(max(i.uv.y,0),1+sin(i.uv.y*3.14159265))*lerp(30,100,i.c.z);h=frac(h);
        float d=1-abs(.5-i.uv.x)*2;d*=1-jagg;d=pow(max(d,0),.2);d-=.2+pow(abs(h-.5)*2,3)*.6;if(d<0)discard;
        d=pow(max(d,0),lerp(.5,1.5,_MainTex.Sample(_Linear,float2(i.uv.x,i.uv.y*lerp(90,150,i.c.z))).r));d=floor(d*8)/8;d=saturate(.5+.5*d);d*=1-i.c.w;
        float l=_MainTex.Sample(_Linear,float2(i.uv.x+i.uv.y*5,i.uv.y*lerp(60,140,i.c.z))).b*pow(max(1-abs(.5-i.uv.x)*2,0),.2);
        float light=(.5+.5*sin((_NoiseTex.Sample(_Linear,float2(i.uv.x,i.uv.y*40+_P0.y*10)).r*5+_P0.y*10+i.uv.y)*3.14159265))*pow(abs(frac(i.uv.y*3+_P0.y*2)-.5)*2,.5);
        light=saturate(light+max(i.uv.y-.92,0)*20);light=floor(light*l*6)/6;d*=lerp(1,.9,l);
        float y=max(0,_MainTex.Sample(_Linear,float2(i.uv.x,i.uv.y*lerp(90,150,i.c.z))).g*abs(i.uv.x-i.c.y)*(1-pow(abs(h-.5)*2,3)*.4));y=floor(y*8)/8;d*=lerp(1,lerp(.25,.75,d),(1-y)*abs(i.uv.x-i.c.y));
        float4 lc=float4(lerp(.529,1,max(0,(light-.5)*2))*pow(max(1-i.c.w,0),.2),lerp(.365,1,max(0,(light-.5)*2))*pow(max(1-i.c.w,0),.2),lerp(.184,1,max(0,(light-.5)*2))*pow(max(1-i.c.w,0),.2),1);
        lc=lerp(float4(d,d,d,1),lc,min(1,light*2));lc.a=lerp(1,pow(clamp(i.uv.y*2,.3,1),2),max(0,i.c.w-.5)*2)*i.c.x;return lc;
    }
    if(kind==74) // Futile/VoidWormFin.shader, supplied 1.11.8 source
    {
        float n=_NoiseTex.Sample(_Linear,float2(i.c.y,i.uv.y*lerp(1,3,i.c.x)*3)).r;
        n=min(1,n+.1);n-=pow(max(i.uv.x,0),1.5);if(n<=0)return 0;
        float4 texCol=_MainTex.Sample(_Linear,float2(i.uv.x*lerp(1,.5,i.uv.y),i.uv.y*10));
        float d=sin(pow(max(i.uv.x,0),.4)*3.14);d-=(1-n)*pow(max(i.uv.x,0),.5);d=pow(clamp(d,.01,1),lerp(1.5,.5,texCol.x));
        d=.8*d+.2*texCol.x;d=floor(d*8)/8;d*=saturate((i.uv.y-.1)*10);d=.5+.5*d;
        float r=max(0,pow(max(i.uv.x-n,0),.5)-max(0,(.1-i.uv.y)*20));float3 col=float3(d,d,d);
        if(r>.4){n=_NoiseTex2.Sample(_Linear,float2((i.uv.y+i.uv.x*lerp(.025,-.05,i.uv.y))*2,(i.uv.y+i.uv.x*lerp(.025,-.05,i.uv.y))*20)).r;if(n-pow(max((r-.5)*2,0),.9)<=0)return 0;n=lerp(n,1,1-r);n=floor(n*4)/4;col=float3(.5+.5*n,.45+.3*pow(n,4),.45+.3*pow(n,4));}
        else if(r>.3)col=lerp(col,float3(.75+d*.25,.5+d*.25,.5+d*.25),.6);
        return float4(lerp(col,float3(0,0,0),i.c.w),i.c.x);
    }
    if(kind==75) // Futile/VoidWormPincher.shader, supplied 1.11.8 source
    {
        float h=pow(max(i.uv.y,0),1+i.uv.y)*20;h=frac(h);float d=1-abs(.5-i.uv.x)*2;d=pow(max(d,0),.2);d-=.2+pow(abs(h-.5)*2,3)*.6;d=lerp(d,1,pow(max(i.uv.y,0),3)*.1);if(d<0)return 0;
        float tx=_MainTex.Sample(_Linear,float2(i.uv.x*.2+i.uv.y,i.uv.y*7)).x;d*=lerp(pow(max(tx,1e-5),lerp(.75,.25,d)),1,d*.5);d=floor(d*6)/6;
        float z=_MainTex.Sample(_Linear,float2(i.uv.x*.5+i.uv.y,i.uv.y*7)).z;float3 c=lerp(i.c.rgb*lerp(d,1.5,.5),float3(1,1,1),z > .1 ? .65*d : 0);return float4(c,1);
    }
    if(kind==76) // Futile/JaggedCircle.shader, default (non-custom_depth) path used by VoidWorm Head/Scales
    {
        if(_ExtraTex0.Sample(_Linear,P3ScreenRTUV(i.suv)).y>.2)return 0;float f=1-min(distance(i.uv,float2(.5,.5))*2,1);float n=_NoiseTex.Sample(_Linear,i.uv).r;f-=pow(max(n,1e-6),f*lerp(10,200,i.c.a));if(f<=0)return 0;return float4(i.c.rgb,1);
    }
    return 0;
}";

    private void InitDecorationPass3(OutputDescription output)
    {
        pass3Vs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(Pass3Hlsl,"VSMain","vs_5_0"),"VSMain"));
        pass3Ps=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(Pass3Hlsl,"PSMain","ps_5_0"),"PSMain"));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        pass3Layout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("P3Globals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PreLevelColorGrab",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex2",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_UniNoise",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_CloudsTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_ExtraTex0",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_ExtraTex1",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_TerrainMask",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var basePd=new GraphicsPipelineDescription{DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{pass3Layout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{pass3Vs,pass3Ps}),Outputs=output};
        basePd.BlendState=BlendStateDescription.SingleAlphaBlend;pass3AlphaPipe=f.CreateGraphicsPipeline(ref basePd);
        basePd.BlendState=BlendStateDescription.SingleAdditiveBlend;pass3AddPipe=f.CreateGraphicsPipeline(ref basePd);
        var oneOneAttachment=new BlendAttachmentDescription(true,BlendFactor.One,BlendFactor.One,BlendFunction.Add,BlendFactor.One,BlendFactor.One,BlendFunction.Add);
        basePd.BlendState=new BlendStateDescription(RgbaFloat.Black,oneOneAttachment);pass3OneOnePipe=f.CreateGraphicsPipeline(ref basePd);
        var premulAttachment=new BlendAttachmentDescription(true,BlendFactor.One,BlendFactor.InverseSourceAlpha,BlendFunction.Add,BlendFactor.One,BlendFactor.InverseSourceAlpha,BlendFunction.Add);
        basePd.BlendState=new BlendStateDescription(RgbaFloat.Black,premulAttachment);pass3PremulPipe=f.CreateGraphicsPipeline(ref basePd);
        pass3Vb=f.CreateBuffer(new BufferDescription((uint)(Pass3MaxVertices*Marshal.SizeOf<Pass3Vertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        pass3Ib=f.CreateBuffer(new BufferDescription((uint)(Pass3MaxIndices*sizeof(ushort)),BufferUsage.IndexBuffer|BufferUsage.Dynamic));
        // Per-draw constant buffers are allocated lazily; most rooms never reach most of 512 slots.
    }

    private void BeginDecorationPass3Frame()
    {
        pass3VertexCursor=pass3IndexCursor=0;pass3DrawCursor=0;currentUrbanMaskView=null;currentWarpTearMaskView=null;
    }

    private void DisposeDecorationPass3()
    {
        DisposeRippleRuntimeAssets();
        foreach(var variants in pass3SetVariants)if(variants!=null)foreach(var slot in variants)try{slot?.Set?.Dispose();}catch{}
        foreach(var t in urbanMaskTargets.Values)try{t?.Dispose();}catch{}urbanMaskTargets.Clear();currentUrbanMaskView=null;
        foreach(var t in warpTearMaskTargets.Values)try{t?.Dispose();}catch{}warpTearMaskTargets.Clear();currentWarpTearMaskView=null;
        foreach(var t in pearlReaderGrabTargets.Values)try{t?.Dispose();}catch{}pearlReaderGrabTargets.Clear();
        foreach(var b in pass3Globals)try{b?.Dispose();}catch{}
        try{pass3Ib?.Dispose();}catch{}try{pass3Vb?.Dispose();}catch{}try{pass3AlphaPipe?.Dispose();}catch{}try{pass3AddPipe?.Dispose();}catch{}try{pass3OneOnePipe?.Dispose();}catch{}try{pass3PremulPipe?.Dispose();}catch{}try{pass3Layout?.Dispose();}catch{}try{pass3Vs?.Dispose();}catch{}try{pass3Ps?.Dispose();}catch{}
    }

    private UrbanMaskTarget EnsureUrbanMaskTarget(int W,int H)
    {
        long key=((long)W<<32)|(uint)H;if(urbanMaskTargets.TryGetValue(key,out var t))return t;
        var tex=f.CreateTexture(TextureDescription.Texture2D((uint)Math.Max(1,W),(uint)Math.Max(1,H),1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));var view=f.CreateTextureView(tex);var fb=f.CreateFramebuffer(new FramebufferDescription(null,tex));t=new UrbanMaskTarget{Texture=tex,View=view,Framebuffer=fb,W=W,H=H};urbanMaskTargets[key]=t;return t;
    }

    private UrbanMaskTarget EnsureWarpTearMaskTarget(int W,int H)
    {
        long key=((long)W<<32)|(uint)H;if(warpTearMaskTargets.TryGetValue(key,out var t))return t;
        var tex=f.CreateTexture(TextureDescription.Texture2D((uint)Math.Max(1,W),(uint)Math.Max(1,H),1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));var view=f.CreateTextureView(tex);var fb=f.CreateFramebuffer(new FramebufferDescription(null,tex));t=new UrbanMaskTarget{Texture=tex,View=view,Framebuffer=fb,W=W,H=H};warpTearMaskTargets[key]=t;return t;
    }

    private UrbanMaskTarget EnsurePearlReaderGrabTarget(int W,int H)
    {
        long key=((long)W<<32)|(uint)H;if(pearlReaderGrabTargets.TryGetValue(key,out var t))return t;
        var tex=f.CreateTexture(TextureDescription.Texture2D((uint)Math.Max(1,W),(uint)Math.Max(1,H),1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));var view=f.CreateTextureView(tex);var fb=f.CreateFramebuffer(new FramebufferDescription(null,tex));t=new UrbanMaskTarget{Texture=tex,View=view,Framebuffer=fb,W=W,H=H};pearlReaderGrabTargets[key]=t;return t;
    }

    private bool DrawPass3Mesh(CommandList cl,List<Pass3Vertex> verts,List<ushort> inds,int kind,TextureView mainView,float rain,Vector4 p1,bool additive,int W,int H,TextureView noiseOverride=null,TextureView noise2Override=null,TextureView uniOverride=null,TextureView grabOverride=null,bool oneOne=false,TextureView preLevelOverride=null,Vector4 p2=default,Vector4 p3=default,TextureView cloudOverride=null,TextureView extra0Override=null,TextureView extra1Override=null,bool premul=false)
    {
        if(cl==null||verts==null||inds==null||verts.Count==0||inds.Count==0||pass3DrawCursor>=Pass3DrawSlots||pass3VertexCursor+(uint)verts.Count>Pass3MaxVertices||pass3IndexCursor+(uint)inds.Count>Pass3MaxIndices||activeCameraBindings==null)return false;
        TextureView main=mainView??extraWhiteView??activeCameraBindings.NoiseView;
        TextureView noise=noiseOverride??activeCameraBindings.NoiseView??extraWhiteView,noise2=noise2Override??activeCameraBindings.Noise2View??noise,uni=uniOverride??uniNoiseView??noise,cloud=cloudOverride??cloudTextureAsset?.View??noise2;
        TextureView terrainMask=TerrainSlopedMaskView(activeCameraIndex)??neutralGrabView??extraWhiteView;
        if(main==null||noise==null||activeCameraBindings.LevelView==null||activeCameraBindings.PalView==null)return false;
        int slot=pass3DrawCursor++;if(pass3Globals[slot]==null)pass3Globals[slot]=f.CreateBuffer(new BufferDescription(64,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        var g=pass3GlobalsScratch;g[0]=kind;g[1]=rain;g[2]=W;g[3]=H;g[4]=p1.X;g[5]=p1.Y;g[6]=p1.Z;g[7]=p1.W;g[8]=p2.X;g[9]=p2.Y;g[10]=p2.Z;g[11]=p2.W;g[12]=p3.X;g[13]=p3.Y;g[14]=p3.Z;g[15]=p3.W;cl.UpdateBuffer(pass3Globals[slot],0,g);
        TextureView grab=grabOverride??activeCameraBindings.GrabView??neutralGrabView,pre=preLevelOverride??activeCameraBindings.LevelGrabView??neutralGrabView,e0=extra0Override??neutralGrabView??extraWhiteView,e1=extra1Override??neutralGrabView??extraWhiteView;
        var variants=pass3SetVariants[slot]??=new List<Pass3SetSlot>(2);
        Pass3SetSlot cache=null;
        for(int vi=0;vi<variants.Count;vi++)if(variants[vi].Matches(main,activeCameraBindings.LevelView,grab,pre,activeCameraBindings.PalView,noise,noise2,uni,cloud,e0,e1,terrainMask)){cache=variants[vi];break;}
        if(cache==null)
        {
            cache=new Pass3SetSlot();
            cache.Set=f.CreateResourceSet(new ResourceSetDescription(pass3Layout,pass3Globals[slot],main,activeCameraBindings.LevelView,grab,pre,activeCameraBindings.PalView,noise,noise2,uni,cloud,e0,e1,terrainMask,gd.PointSampler,gd.LinearSampler));
            cache.SetKey(main,activeCameraBindings.LevelView,grab,pre,activeCameraBindings.PalView,noise,noise2,uni,cloud,e0,e1,terrainMask);variants.Add(cache);
        }
        if(!pass3VertexScratch.TryGetValue(verts.Count,out var va)){va=new Pass3Vertex[verts.Count];pass3VertexScratch[verts.Count]=va;}verts.CopyTo(va);
        if(!pass3IndexScratch.TryGetValue(inds.Count,out var ia)){ia=new ushort[inds.Count];pass3IndexScratch[inds.Count]=ia;}inds.CopyTo(ia);
        uint vs=pass3VertexCursor,is0=pass3IndexCursor;cl.UpdateBuffer(pass3Vb,vs*(uint)Marshal.SizeOf<Pass3Vertex>(),va);cl.UpdateBuffer(pass3Ib,is0*(uint)sizeof(ushort),ia);cl.SetPipeline(premul?pass3PremulPipe:(oneOne?pass3OneOnePipe:(additive?pass3AddPipe:pass3AlphaPipe)));cl.SetVertexBuffer(0,pass3Vb);cl.SetIndexBuffer(pass3Ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,cache.Set);cl.DrawIndexed((uint)inds.Count,1,is0,(int)vs,0);pass3VertexCursor+=(uint)verts.Count;pass3IndexCursor+=(uint)inds.Count;return true;
    }


    private bool DrawPass3Quad(CommandList cl,Vector2 center,float width,float height,float rotationDeg,Vector4 color,int kind,TextureView mainView,float rain,Vector4 p1,float camX,float camY,int W,int H,bool additive=false,float anchorX=.5f,float anchorY=.5f,TextureView grabOverride=null,bool oneOne=false,TextureView preLevelOverride=null,Vector4 p2=default,Vector4 p3=default,TextureView noise2Override=null,TextureView cloudOverride=null,TextureView extra0Override=null,TextureView extra1Override=null,bool premul=false)
    {
        float ang=-rotationDeg*MathF.PI/180f,cs=MathF.Cos(ang),sn=MathF.Sin(ang);
        Vector2 R(float x,float y)=>new Vector2(x*cs-y*sn,x*sn+y*cs)+center;
        float left=-width*anchorX,right=width*(1-anchorX),bottom=-height*anchorY,top=height*(1-anchorY);
        Vector2 a=R(left,top),b=R(right,top),c=R(right,bottom),d=R(left,bottom);
        var v=pass3QuadVerts;v.Clear();v.Add(P3V(a,new Vector2(0,1),color,a/20f,camX,camY,W,H));v.Add(P3V(b,new Vector2(1,1),color,b/20f,camX,camY,W,H));v.Add(P3V(c,new Vector2(1,0),color,c/20f,camX,camY,W,H));v.Add(P3V(d,new Vector2(0,0),color,d/20f,camX,camY,W,H));
        var ii=pass3QuadInds;ii.Clear();ii.Add(0);ii.Add(1);ii.Add(2);ii.Add(0);ii.Add(2);ii.Add(3);
        return DrawPass3Mesh(cl,v,ii,kind,mainView,rain,p1,additive,W,H,noise2Override:noise2Override,grabOverride:grabOverride,oneOne:oneOne,preLevelOverride:preLevelOverride,p2:p2,p3:p3,cloudOverride:cloudOverride,extra0Override:extra0Override,extra1Override:extra1Override,premul:premul);
    }

    private bool DrawPass3Fullscreen(CommandList cl,int kind,TextureView mainView,float rain,Vector4 p1,int W,int H,bool additive=false,bool oneOne=false,TextureView grabOverride=null,TextureView preLevelOverride=null,Vector4 p2=default,Vector4 p3=default,TextureView noise2Override=null,TextureView cloudOverride=null,TextureView extra0Override=null,TextureView extra1Override=null,bool premul=false)
    {
        var c=Vector4.One;var v=pass3QuadVerts;v.Clear();
        v.Add(new Pass3Vertex(new Vector2(-1,1),new Vector2(0,1),new Vector2(0,1),c,Vector2.Zero));
        v.Add(new Pass3Vertex(new Vector2(1,1),new Vector2(1,1),new Vector2(1,1),c,Vector2.Zero));
        v.Add(new Pass3Vertex(new Vector2(1,-1),new Vector2(1,0),new Vector2(1,0),c,Vector2.Zero));
        v.Add(new Pass3Vertex(new Vector2(-1,-1),new Vector2(0,0),new Vector2(0,0),c,Vector2.Zero));
        var ii=pass3QuadInds;ii.Clear();ii.Add(0);ii.Add(1);ii.Add(2);ii.Add(0);ii.Add(2);ii.Add(3);
        return DrawPass3Mesh(cl,v,ii,kind,mainView,rain,p1,additive,W,H,noise2Override:noise2Override,grabOverride:grabOverride,oneOne:oneOne,preLevelOverride:preLevelOverride,p2:p2,p3:p3,cloudOverride:cloudOverride,extra0Override:extra0Override,extra1Override:extra1Override,premul:premul);
    }

    private Pass3Vertex P3V(Vector2 world,Vector2 uv,Vector4 color,Vector2 worldPos,float camX,float camY,int W,int H)
    {
        Vector2 suv=new((world.X-camX)/Math.Max(1,W),(world.Y-camY)/Math.Max(1,H));return new Pass3Vertex(ToClip(world,camX,camY,W,H),uv,suv,color,worldPos);
    }
    private Pass3Vertex P3VFutile(Vector2 world,Vector2 uv,Vector4 color,Vector2 worldPos,float camX,float camY,int W,int H)
    {
        // Do not use one flipped UV for both LevelTex and Grab textures. RVE uploads LevelTex
        // with Unity bottom-origin semantics, while GPU Grab render targets use D3D screen-space Y.
        // Source ports must keep LevelTex UV and Grab/PreLevel screen UV as separate coordinate spaces.
        Vector2 suv=new((world.X-camX)/Math.Max(1,W),1f-(world.Y-camY)/Math.Max(1,H));
        return new Pass3Vertex(ToClip(world,camX,camY,W,H),uv,suv,color,worldPos);
    }
}
