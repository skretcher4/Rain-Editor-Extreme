using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Veldrid;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 Watcher Terrain runtime renderer.
// Source: TerrainCurve / LocalTerrainCurve / BlackSpot / Watcher.GrassBlade and Futile terrain shaders.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private Shader terrainSurfacePs,terrainStainPs,terrainBlackSpotPs,terrainGrassPs,terrainGrassDepthPs,terrainGrassDynamicPs,terrainRubblePs;
    private Pipeline terrainSurfacePipe,terrainStainPipe,terrainBlackSpotPipe,terrainGrassPipe,terrainGrassDepthPipe,terrainGrassDynamicPipe,terrainRubblePipe;

    // TerrainCurveMaskSource / Watcher.MaskMaker runtime.  This is the missing global terrain bridge:
    // TerrainCurve and LocalTerrainCurve do not alter the baked room LevelTex.  They render a separate
    // _SlopedTerrainMask which all Watcher-aware shaders merge with LevelTex through _TerrainMask.cginc.
    [StructLayout(LayoutKind.Sequential)]
    private struct TerrainMaskVertex
    {
        public Vector3 Position; // room world XY + normalized terrain depth Z (0..1)
        public Vector2 UV;       // TerrainCurveMaskSource uv; only Y is used by goo mask
        public TerrainMaskVertex(Vector3 p,Vector2 uv){Position=p;UV=uv;}
    }
    private Shader terrainMaskVs,terrainMaskPs;
    private Pipeline terrainMaskPipe;
    private ResourceLayout terrainMaskLayout;
    private DeviceBuffer terrainMaskGlobals,terrainMaskVb,terrainMaskIb;
    private uint terrainMaskVertexCapacity,terrainMaskIndexCapacity;
    private TextureView currentTerrainMaskView;
    private int currentTerrainMaskCam=-1;
    internal TextureView TerrainSlopedMaskView(int cam)=>currentTerrainMaskCam==cam?currentTerrainMaskView:null;
    private sealed class TerrainPaletteGpu { public Texture Texture; public TextureView View; }
    private sealed class TerrainPaletteImage { public int W,H; public Vector4[] Pixels; }
    private readonly Dictionary<string,TerrainPaletteGpu> terrainPaletteCache=new(StringComparer.OrdinalIgnoreCase);
    // RoomCamera._SunlightTex equivalent. The editor's in-memory canonical lightmap is the
    // source of truth, so TerrainSunOffset and live Light edits affect Watcher Terrain too.
    private Texture terrainSunTexture;
    private TextureView terrainSunView;
    private sealed class TerrainIllustrationGpu { public Texture Texture; public TextureView View; public string Path; }
    private TerrainIllustrationGpu terrainSandNormals,terrainUniNoise;
    private string terrainIllustrationRoot="";
    private LevelDocument terrainSunDocument;
    private int terrainSunRevision=int.MinValue,terrainSunW,terrainSunH;

    private sealed class TerrainGrassBladeState
    {
        public Vector2 Pos;
        public float Depth,DepthInfluence,InitialBend,Bend,Time,Height,Width,Individual,SegmentHeight,ShuffleKey;
        public bool Active=true;
        public readonly Vector2[] Mesh=new Vector2[10],Last=new Vector2[10];
    }
    private sealed class TerrainGrassPatchState
    {
        public int Revision=int.MinValue;
        public double LastTime=-1,Carry;
        public readonly List<TerrainGrassBladeState> Blades=new();
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,TerrainGrassPatchState> terrainGrass=new();
    // Terrain-only ResourceSets that still depend on per-frame transient views. Keep the old one-frame lifetime
    // without reintroducing the global cbFxSets churn used by every CoralBrain draw.
    private readonly List<ResourceSet> terrainFrameResourceSets=new();
    private IntegratedDevToolsState terrainGrassListState;
    private int terrainGrassListRevision=int.MinValue,terrainGrassListObjectCount=-1;
    private readonly List<(IntegratedDevToolsState.ObjectInstance Object,TerrainGrassPatchState State)> terrainGrassPatchRefs=new();
    private readonly List<TerrainGrassBladeState> terrainGrassAllSorted=new();
    // Borrowed per-camera view owned by RainWorldRuntimeRenderer. The final GrassColor pass uses the
    // same ShadowCaster result that DynamicLevelGrass used, so a fragile owner-id lookup cannot erase
    // the whole local blade gradient and leave only the LevelColor/DynamicLevelGrass underlay visible.
    private TextureView terrainGrassFinalDepthView;
    private int terrainGrassFinalDepthCam=-1;

    private const string TerrainMaskHlsl=@"
cbuffer TMGlobals:register(b0)
{
    float4 _TM0; // camX, camY, screenW, screenH
    float4 _TM1; // _spriteRect
    float4 _TM2; // lightDir.xy, fixed RoomCamera pixel size .0007142857/.00125
    float4 _TM3; // _camInRoomRect
    float4 _TM4; // screenW, screenH, sunlightW, sunlightH
    float4 _TM5; // sunlightOffset.xy, TERRAIN_GOO_HEIGHT, _RAIN
    float4 _TM6; // WetTerrain, waterLevel, hasSunlight, unused
};
Texture2D _TMLevel:register(t0);
Texture2D _TMSun:register(t1);
Texture2D _TMNoise:register(t2);
SamplerState _TMPoint:register(s0);
SamplerState _TMLinear:register(s1);
struct TMVI{float3 p:POSITION;float2 uv:TEXCOORD0;};
struct TMVO{float4 p:SV_POSITION;noperspective float2 scr:TEXCOORD0;float3 world:TEXCOORD1;float2 uv:TEXCOORD2;};
float TMMod(float x,float y){return x-y*floor(x/y);}
TMVO VSMain(TMVI v)
{
    TMVO o;float2 size=max(_TM0.zw,float2(1,1));
    float2 baseClip=(v.p.xy-_TM0.xy)/size*2-1;
    float w=.985+v.p.z*.075;
    float2 pivot=(lerp(_TM1.xy,_TM1.zw,float2(.5,2.0/3.0))*2-1)*float2(1,-1);
    float2 clip=baseClip+pivot*(w-1);
    o.p=float4(clip,0,w);
    o.scr=clip/w*.5+.5;
    // TerrainCurveMaskSource.DrawSprites moves the MaskSource game object by -camPos.
    // Preserve that camera-local world XY; shader goo noise reads i.worldPos.x directly.
    o.world=float3(v.p.xy-_TM0.xy,v.p.z);o.uv=v.uv;return o;
}
float2 TMScreenToLevel(float2 screenPos)
{
    // TerrainCommon.cginc uses RoomCamera.sSize, not the 1400x800 render target.
    float2 size=max(_TM4.xy,float2(1,1));
    float2 tc=floor(screenPos*size)/size;
    tc=(tc-_TM1.xy)/max(_TM1.zw-_TM1.xy,float2(1e-6,1e-6));
    float raw=round(_TMLevel.Sample(_TMPoint,tc).r*255);
    float ugh=TMMod(TMMod(raw,90)-1,30)/300.0;
    float displace=_TMNoise.Sample(_TMLinear,float2(tc.x*1.5-ugh+_TM5.w*.01,tc.y*.25-ugh+_TM5.w*.05)).r;
    displace=saturate((sin((displace+tc.x+tc.y+_TM5.w*.1)*9.42477796)-.95)*20);
    if(_TM6.x<.5 || 1-screenPos.y>_TM6.y)displace=0;
    return float2(tc.x,tc.y+displace*.001);
}
float TMSunlight(float2 screenPos,float layer)
{
    if(_TM6.z<.5)return 1;
    float2 gp=screenPos+_TM2.xy*_TM2.zw*float2(-1,1)*layer;
    gp=((gp-float2(.5,.3))*(1+layer/460.0))+float2(.5,.3);
    gp=(_TM3.xy/max(_TM3.zw,float2(1e-6,1e-6))+gp)*_TM4.xy+_TM5.xy;
    return _TMSun.Sample(_TMLinear,gp/max(_TM4.zw,float2(1,1))).r;
}
float TMLevelShadows(float2 levelUv,float dpth)
{
    float src=dpth*30;
    [loop]for(float t=0;t<1;t+=.025)
    {
        float target=t*src;
        float2 gp=levelUv+float2(-1,1)*_TM2.xy*_TM2.zw*(src-target);
        float4 lc=_TMLevel.SampleLevel(_TMPoint,gp,0);
        float dep=TMMod(round(lc.r*255)-1,30);
        if(any(abs(lc.rgb-1)>.00001)&&dep<=target&&dep>target-2)return 0;
    }
    return 1;
}
float4 PSMain(TMVO i):SV_Target
{
    float2 levelUv=TMScreenToLevel(i.scr);
    float sunlight=TMSunlight(i.scr,i.world.z*30-1);
    if(i.world.z>0&&sunlight>0)sunlight*=TMLevelShadows(levelUv,i.world.z);
    float gooLevel=_TMNoise.Sample(_TMLinear,float2(i.world.x/3000.0,0)).r*25+_TM5.z;
    float goo=(i.uv.y-gooLevel+6-_TMNoise.Sample(_TMLinear,i.world.xx/float2(150,310)+float2(.5,.5)).r*14)>0?1:0;
    sunlight*=1-goo;
    return float4((2-i.world.z)/3.0,sunlight,goo,1);
}
";

    private const string TerrainSurfaceFrag=@"
float4 LPal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 TSurf(float lightness,float depth,float sunlit){
 if(_Air0.w<.5)return lerp(LPal(0,0),LPal(0,1),saturate(lightness));
 uint w,h;_MainTex.GetDimensions(w,h);float dl=(h-1)*.5;float dc=(dl-1)*saturate(depth);return _MainTex.Sample(_Linear,float2(saturate(lightness),(1.5+dc+dl*sunlit)/max(1.0,(float)h)));
}
float4 TGlitter(){if(_Air0.w<.5)return float4(1,1,1,1);uint w,h;_MainTex.GetDimensions(w,h);return _MainTex.Sample(_Point,float2(.5/max(1.0,(float)w),.5/max(1.0,(float)h)));}
float3 RotateTowardsZ(float3 normal,float3 tangent,float t){if(t>=1)return float3(0,0,1);float angle=acos(clamp(normal.z,-1,1));if(normal.y<0)angle=6.2831853-angle;angle*=1-t;float ss=sin(angle),cc=cos(angle);float3 up=cross(float3(0,0,1),tangent);return float3(0,0,cc)+up*ss;}
float3 ComputeNormal(float3 inNormal,float3 inTangent,float2 uv,float z,float2 noise,out float3 meshNormal){
 float3 normal=normalize(inNormal),tangent=normalize(inTangent);float2 normalMapOffset=.08*float2(_NoiseTex.Sample(_Linear,uv*.2).r*2-1,_NoiseTex.Sample(_Linear,uv*.2+float2(.5,0)).r*2-1);
 if(z<0){float t=min(z/-max(_Meta1.z,.0001),1);tangent=normalize(lerp(tangent,float3(1,0,0),t));normal=RotateTowardsZ(normal,tangent,t);}
 meshNormal=normal;float3 bitangent=cross(normal,tangent);
 float3 nm=_AuxTex2.Sample(_Linear,uv+normalMapOffset).rgb*2-1;nm=normalize(lerp(float3(0,0,1),nm,saturate(_Meta1.y)));
 float3 baseN=normal*nm.z+tangent*nm.y+bitangent*nm.x;float gf=saturate(dot(normalize(float2(-_Air1.x,_Air1.y)),baseN.xy)*(1-abs(baseN.z)*.5));gf=pow(max((gf-1)/max(1-_Meta1.x,.0001)+1,0),.2)*.8+.2;
 nm.x+=pow(noise.x*2-1,3)*_Meta1.w*gf*.5;nm.y+=pow(noise.y*2-1,3)*_Meta1.w*gf*.5;nm=normalize(nm);return normal*nm.z+tangent*nm.y+bitangent*nm.x;
}
float LevelShadow(float2 levelUv,float dpth){float src=dpth*30;[loop]for(float t=0;t<1;t+=.025){float target=t*src;float2 gp=levelUv+float2(-1,1)*_Air1.xy/float2(max(_Meta0.y,1),max(_Meta0.z,1))*(src-target);float4 lc=_LevelTex.SampleLevel(_Point,gp,0);float dep=fmod(round(lc.r*255)-1,30);if(any(abs(lc.rgb-1)>.00001)&&dep<=target&&dep>target-2)return 0;}return 1;}
float SampleTerrainSun(float2 levelUv,float layer){uint sw,sh;_AuxTex.GetDimensions(sw,sh);if(sw<2||sh<2)return 1;float2 px=levelUv*_Meta0.yz;px+=float2(-_Air1.x,_Air1.y)*layer;float2 pivot=float2(_Meta0.y*.5,_Meta0.z*.3);px=(px-pivot)*(1+layer/460.0)+pivot;float2 wp=_Air2.xy+px+_Air3.xy;return _AuxTex.Sample(_Linear,wp/float2(sw,sh)).r;}
float ObjectShadow(float2 levelUv,float2 grabUv,float layer){float shadow=_NoiseTex.Sample(_Linear,float2(levelUv.x*.5+_Meta0.x*.1*_Air4.y-.003*layer,1-levelUv.y*.5+_Meta0.x*.2*_Air4.y-.003*layer)).r;shadow=.5+sin(frac(shadow+_Meta0.x*.1*_Air4.y-levelUv.y)*6.2831853)*.5;shadow=saturate((shadow-.5)*6+.5-_Air4.x*4);if(shadow!=1&&layer>=5){float2 gp=grabUv+float2(-_Air1.x,-_Air1.y)/float2(max(_Meta0.y,1),max(_Meta0.z,1))*(layer-5);float4 g=_GrabTexture.Sample(_Point,gp);if(g.r!=0||g.g!=0||g.b!=0)shadow=1;}return 1-shadow;}
float4 PSMain(VO i):SV_Target{
 float d=i.c.a;float2 levelUv=TexelUV(i.luv);float td=DepthAtRaw(levelUv);if(td>6.0/30.0){float4 g=_GrabTexture.Sample(_Point,i.guv);if(g.r>1.0/255.0||g.g!=0||g.b!=0)td=6.0/30.0;}if(d>td)discard;
 float terrainLight=saturate(_Meta1.x),waves=saturate(_Meta1.y),edge=max(.0001,_Meta1.z),grain=saturate(_Meta1.w);
 float3 inN=float3(i.uv,sqrt(max(0,1-dot(i.uv,i.uv))));float3 tangent=normalize(float3(i.c.yz,0));if(dot(tangent,tangent)<.0001)tangent=float3(1,0,0);
 float fade=saturate(1-i.c.r/-edge);float worldX=_Air2.x+i.luv.x*_Meta0.y,worldY=_Air2.y+i.luv.y*_Meta0.z;float2 tuv=float2(worldX,d*120+min(i.c.r,0))/200.0;tuv.y+=tuv.x*.2;float n=_AuxTex3.Sample(_Point,levelUv*40).r,n2=_AuxTex3.Sample(_Point,levelUv*30+float2(.5,.5)).r;float3 meshN;float3 normal=ComputeNormal(inN,tangent,tuv,i.c.r,float2(n,n2),meshN);
 float3 lightDir=normalize(float3(-_Air1.x,_Air1.y,2));float sunlight=max(dot(lightDir,normal),0);sunlight=sqrt(max((sunlight-1)/max(1-terrainLight,.0001)+1,0));
 float layer=d*30-1;float maskSun=SampleTerrainSun(i.luv,layer);if(d>0&&maskSun>0)maskSun*=LevelShadow(levelUv,d);float goo=_Meta0.w;float gn=_NoiseTex.Sample(_Linear,float2(worldX/3000.0,0)).r*25+goo;float lightN=_NoiseTex.Sample(_Linear,float2(worldX/150.0,worldX/310.0)+float2(.5,.5)).r*14;float maskGoo=(-i.c.r-gn+6-lightN>0)?1:0;maskSun*=1-maskGoo;sunlight*=maskSun*ObjectShadow(levelUv,i.guv,layer);
 float pixelsAboveWater=_Air1.z-worldY+100;float wet=saturate((50-pixelsAboveWater)/100)*_Air4.z;sunlight*=pow(fade,3)*(1-wet);float ambient=(max(dot(normal,meshN),0)*(.5*waves+1)+max(normal.z*normal.z,0)*.25)*fade;float lum=saturate(sunlight*.75+ambient*.25);
 float4 amb=TSurf(lum,d,0),sun=TSurf(lum,d,1),c=lerp(amb,sun,sunlight);float4 fog=LPal(1,7),sky=LPal(0,7);float2 vd=(i.luv-float2(.5,.5))*_Meta0.yz;float3 viewDir=normalize(float3(vd,-2000));float spec=pow(saturate(dot(lightDir,reflect(viewDir,normal))),7);
 // SlopedTerrainSurface.shader: water filtering happens before glitter/fog/sky.
 c=lerp(c,LPal(5,7),saturate(-pixelsAboveWater/10.0)*clamp(i.c.r,0,0.1));
 c.rgb+=TGlitter().rgb*fade*saturate(n2*n*2-1)*grain*(spec*sunlight+ambient*.05);
 c=lerp(c,fog,saturate(i.c.r)*_Air0.y);c=lerp(c,sky,saturate(i.c.r*3-2)*_Air0.x);float darkN=_NoiseTex.Sample(_Linear,float2(worldX/120.0,worldX/200.0)).r*10;if(-i.c.r-gn-darkN>0)return LPal(0,0);float4 lightGoo=LPal(0,1);if(maskGoo>0)return lightGoo;if(i.c.r<0&&gn>0)c=lerp(c,lightGoo,pow(saturate(-i.c.r/gn),1.5)*.75);c.a=1;return c;
}";
    private const string TerrainStainFrag=@"
float4 LPal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 TSurf(float lightness,float depth,float sunlit){if(_Air0.w<.5)return lerp(LPal(0,0),LPal(0,1),saturate(lightness));uint w,h;_MainTex.GetDimensions(w,h);float dl=(h-1)*.5;float dc=(dl-1)*saturate(depth);return _MainTex.Sample(_Linear,float2(saturate(lightness),(1.5+dc+dl*sunlit)/max(1.0,(float)h)));}
float TStainObjectShadow(float2 levelUv,float2 grabUv,float layer){float shadow=_NoiseTex.Sample(_Linear,float2(levelUv.x*.5+_Meta0.x*.1*_Air4.y-.003*layer,1-levelUv.y*.5+_Meta0.x*.2*_Air4.y-.003*layer)).r;shadow=.5+sin(frac(shadow+_Meta0.x*.1*_Air4.y-levelUv.y)*6.2831853)*.5;shadow=saturate((shadow-.5)*6+.5-_Air4.x*4);if(shadow!=1&&layer>=5){float2 gp=grabUv+float2(-_Air1.x,-_Air1.y)/float2(max(_Meta0.y,1),max(_Meta0.z,1))*(layer-5);float4 g=_GrabTexture.Sample(_Point,gp);if(g.r!=0||g.g!=0||g.b!=0)shadow=1;}return 1-shadow;}
float4 PSMain(VO i):SV_Target{
 float4 lev=_LevelTex.Sample(_Point,TexelUV(i.luv));if(all(abs(lev.rgb-1)<.00001))discard;float td=DepthAtRaw(TexelUV(i.luv));
 if(td>=6.0/30.0){float4 g=_GrabTexture.Sample(_Point,i.guv);if(g.r>1.0/255.0||g.g!=0||g.b!=0)discard;}if(i.c.a>td)discard;
 float lit=(lev.r*255.0>90.0)?1.0:0.0;float brightness=saturate(_Meta1.y),terrainLight=saturate(_Meta1.z);
 float sunlight=lit*brightness;sunlight=sqrt(max((sunlight-1)/max(1-terrainLight,.0001)+1,0));sunlight*=TStainObjectShadow(TexelUV(i.luv),i.guv,td*30.0-1.0);float ambient=brightness;float lum=saturate(sunlight*.75+ambient*.25);
 float4 c=lerp(TSurf(lum,i.c.a,0),TSurf(lum,i.c.a,1),sunlight);c=lerp(c,LPal(1,7),saturate(td)*_Air0.y);c=lerp(c,LPal(0,7),saturate(td*3-2)*_Air0.x);
 float grad=saturate(lerp(i.uv.x,i.uv.y,td));c.a*=(1-grad)*saturate(_Meta1.x);return c;
}";
    private const string TerrainBlackSpotFrag=@"
float4 TPal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 PSMain(VO i):SV_Target{float d=min(min(i.c.x,i.c.y),min(i.c.z,i.c.w));float n=_NoiseTex.Sample(_Linear,i.uv).r;if(d<n)discard;return TPal(0,0);}";

    private const string TerrainRubbleFrag=@"
float4 TPalUV(float u,float v){return _PalTex.Sample(_Point,float2(u,v));}
float4 PSMain(VO i):SV_Target{
 float4 tex=_MainTex.Sample(_Linear,i.uv);if(tex.a<=.001)discard;float d=1-i.c.a;float td=DepthAtRaw(TexelUV(i.luv));
 if(td>6.0/30.0){float4 g=_GrabTexture.Sample(_Point,TexelUV(i.guv));if(g.r>1.0/255.0||g.g!=0||g.b!=0)td=6.0/30.0;}if(d>td)discard;
 float x=lerp(.5,29.5,d)/32.0;float y=lerp(.5,2.5,i.c.z)/8.0;float4 c=lerp(TPalUV(x,y),TPalUV(x,y+3.0/8.0),.3);
 float fog=saturate(_Meta1.x);c=lerp(c,TPalUV(1.5/32.0,7.5/8.0),d*fog*.85+.15);c.rgb=clamp(c.rgb,1.0/255.0,1);c.a=tex.a;return c;
}";

    private const string TerrainGrassFrag=@"
float3 GrassHue(float3 c,float hue){float a=radians(hue);float3 k=float3(.57735,.57735,.57735);float cs=cos(a);return c*cs+cross(k,c)*sin(a)+k*dot(k,c)*(1-cs);}
float4 GrassMods(float4 c){c.rgb*=_Air1.x;c.rgb=((c.rgb-.5)*_Air1.y)+.5;float g=dot(c.rgb,float3(.222,.707,.071));c.rgb=lerp(g.xxx,c.rgb,_Air1.z);c.rgb=GrassHue(c.rgb,_Air1.w);c.rgb+=_Air2.x;return c;}
float4 LPal(int x,int y){return GrassMods(_PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0)));}
float4 TSurf(float lightness,float depth){if(_Air0.w<.5)return lerp(LPal(0,0),LPal(0,1),saturate(lightness));uint w,h;_MainTex.GetDimensions(w,h);float dl=(h-1)*.5;float dc=(dl-1)*saturate(depth);return GrassMods(_MainTex.Sample(_Linear,float2(saturate(lightness),(1.5+dc+dl)/max(1.0,(float)h))));}
float Lum(float3 c){return max(max(c.r,c.g),c.b);}
float GrassFinalShadowDepth(float4 p){uint3 b=(uint3)round(saturate(p.rgb)*255.0);return (b.x+b.y*256u+b.z*65536u)/16777215.0;}
int GrassFinalLevelDepth(int raw){if(raw>=255)return 30;if(raw<=0)return -1;return (raw-1)%30;}
bool GrassFinalPaletteOne(int raw){if(raw<=0||raw>=255)return false;return (((raw-1)/30)%3)==1;}
float4 PSMain(VO i):SV_Target{
 // The final visible GrassColor mesh must be owned by the same nearest blade that won the
 // DynamicLevelGrass ShadowCaster. RVE's emulated depth target carries that blade id in alpha; this
 // is the standalone equivalent of Unity later finding the same id in the combined LevelTex.B.
 float2 tc=saturate(i.luv);
 float4 owner=_AuxTex2.Sample(_Point,tc);
 float ownerFlat=GrassFinalShadowDepth(owner);
 if(ownerFlat==0 || abs(ownerFlat-i.c.x)>.000002)discard;
 if(abs(owner.a-i.c.y)>.004 || owner.a==1)discard;

 // ShadowCaster covers the whole mesh before DynamicLevelGrass' visual noise/root discard. Repeat that
 // exact discard here so a ShadowCaster-only pixel never receives the final GrassColor overlay.
 float noise=_AuxTex3.Sample(_Point,frac(i.luv*10.0)).r;
 float airy=max(smoothstep(.8,.9,i.c.x),smoothstep(.8,.7,i.c.x)*.8);
 if((1-i.c.z)-noise*.4*airy<=0)discard;

 // The combined encoded level is still authoritative for terrain/Z-layer occlusion. Dynamic grass uses
 // palette 1; compare its packed depth band so sunlight's +90 red band cannot change the decision.
 float4 levelTex=_LevelTex.Sample(_Point,tc);
 int raw=(int)round(saturate(levelTex.r)*255.0);
 float shaderDepth=clamp(saturate(1-i.c.x)*30.0,2.0,30.0);
 int grassRaw=(int)round(30.0+shaderDepth);
 if(!GrassFinalPaletteOne(raw) || GrassFinalLevelDepth(raw)!=GrassFinalLevelDepth(grassRaw))discard;

 // LevelColor's named GrabPass (_PreLevelColorGrab) is supplied through _NoiseTex for this pass.
 float4 creatures=_NoiseTex.Sample(_Linear,i.guv);
 float creatureMask=abs(creatures.r)>0.00001?1:0;
 if(i.c.x<creatureMask*(1-0.0333333333*6))discard;

 // Literal Futile/GrassColor gradient: root blue marker darkens the base, UV.y then progressively
 // mixes back toward _PreGrassGrab and the lightness-tinted terrain color along EACH blade.
 float dpth=.9-i.c.x*1.08;
 float4 terrain=TSurf(.3,dpth);terrain.rgb*=.93;
 float4 grab=_GrabTexture.Sample(_Linear,i.guv);
 grab=lerp(float4(terrain.rgb,terrain.b),grab,saturate(i.uv.y*.5-i.c.z*.25));
 float l=Lum(grab.rgb);grab=lerp(grab,float4(l,l,l,l)*1.4*float4(terrain.rgb,terrain.b),i.uv.y);
 if(i.c.x>1-.072)grab.rgb=lerp(grab.rgb,LPal(0,0).rgb,smoothstep(.7,.1,i.uv.y));
 grab.a=1;return grab;
}";

    // DynamicLevelGrass ShadowCaster pass. Vanilla writes vertexColor.r directly to SV_Depth before
    // the visual/noise discard. The standalone renderer emulates that camera-depth target explicitly
    // so farther grass cannot leak through a nearer blade merely because its color fragment discards.
    // RGB stores 24 bits of the 0..1 depth value. Alpha carries the nearest blade's `individual` id.
    // Unity keeps only depth in the real depth attachment and writes the id later to DynamicLevelGrass;
    // carrying the same id beside our emulated depth avoids losing GrassColor ownership to an 8-bit
    // combined-LevelTex raster mismatch in the standalone renderer.
    private const string TerrainGrassDepthFrag=@"
float4 PSMain(VO i):SV_Target{
  uint q=(uint)round(saturate(i.c.x)*16777215.0);
  return float4((q&255u)/255.0,((q>>8)&255u)/255.0,((q>>16)&255u)/255.0,saturate(i.c.y));
}";

    // DynamicLevelGrass.shader semantic port. CBFxPrefix supplies the same screen/level bindings used
    // by the other Watcher shader ports; _NoiseTex is UniNoise and _AuxTex is RoomCamera._SunlightTex.
    private const string TerrainGrassDynamicFrag=@"
int GrassBaseDepth(float4 b){int raw=(int)round(saturate(b.r)*255.0);if(raw>=255)return 30;if(raw<=0)return -1;return (raw-1)%30;}
float GrassSunlight(float2 levelUv,float layer){if(_Air0.w<.5)return 1;uint sw,sh;_AuxTex.GetDimensions(sw,sh);if(sw<2||sh<2)return 1;float2 px=levelUv*_Meta0.yz;px+=float2(-_Air1.x,_Air1.y)*layer;float2 pivot=float2(_Meta0.y*.5,_Meta0.z*.3);px=(px-pivot)*(1+layer/460.0)+pivot;float2 wp=_Air2.xy+px+_Air3.xy;return _AuxTex.Sample(_Linear,wp/float2(sw,sh)).r;}
float GrassCameraDepth(int2 pix){float4 p=_AuxTex2.Load(int3(pix,0));uint3 b=(uint3)round(saturate(p.rgb)*255.0);return (b.x+b.y*256u+b.z*65536u)/16777215.0;}
float4 PSMain(VO i):SV_Target{
  int2 pix=int2(i.p.xy);float flat=i.c.x;
  // DynamicLevelGrass: ClipByDepth(flat, i.scrPos). The separate full-mesh prepass mirrors its
  // ShadowCaster, including the d==0 rejection at the very back plane.
  float d=GrassCameraDepth(pix);if((d-flat)>.000002 || d==0)discard;
  float4 baseC=_LevelTex.Load(int3(pix,0));
  float noise=_NoiseTex.Sample(_Point,frac(i.luv*10.0)).r;float airy=max(smoothstep(.8,.9,i.c.x),smoothstep(.8,.7,i.c.x)*.8);
  if((1-i.c.z)-noise*.4*airy<=0)discard;
  float shaderDepth=clamp(saturate(1-flat)*30.0,2.0,30.0);
  // Vanilla uses the camera-depth result d (not merely this blade's authored flat value) for the
  // sunlight layer. For the winning blade they normally match; keeping d preserves the exact contract.
  float layer=(1-d)*30.0-6.0;float shadow=(1-GrassSunlight(i.luv,layer))>0?1:0;
  int dynamicRaw=(int)round(30.0+shaderDepth+(1-shadow)*90.0);
  int dynamicDepth=(dynamicRaw-1)%30;
  // The snapshot is the already-combined DynamicLevel target, not just the baked LevelTex. This lets
  // grass obey depth against earlier DynamicLevelElement contributors as the shared Unity depth pass does.
  if(dynamicDepth>GrassBaseDepth(baseC))return baseC;
  return float4(dynamicRaw/255.0,0,i.c.y,1);
}";

    private void InitTerrainRuntime(OutputDescription output)
    {
        terrainMaskVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(TerrainMaskHlsl,"VSMain","vs_5_0"),"VSMain"));
        terrainMaskPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(TerrainMaskHlsl,"PSMain","ps_5_0"),"PSMain"));
        terrainMaskLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("TMGlobals",ResourceKind.UniformBuffer,ShaderStages.Vertex|ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_TMLevel",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_TMSun",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_TMNoise",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_TMPoint",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_TMLinear",ResourceKind.Sampler,ShaderStages.Fragment)));
        terrainMaskGlobals=f.CreateBuffer(new BufferDescription(112,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        terrainMaskVertexCapacity=65536;terrainMaskIndexCapacity=262144;
        terrainMaskVb=f.CreateBuffer(new BufferDescription(terrainMaskVertexCapacity*(uint)Marshal.SizeOf<TerrainMaskVertex>(),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        terrainMaskIb=f.CreateBuffer(new BufferDescription(terrainMaskIndexCapacity*sizeof(ushort),BufferUsage.IndexBuffer|BufferUsage.Dynamic));
        var tmvl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float3),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var maxAttachment=new BlendAttachmentDescription(true,BlendFactor.One,BlendFactor.One,BlendFunction.Maximum,BlendFactor.One,BlendFactor.One,BlendFunction.Maximum);
        var tmpd=new GraphicsPipelineDescription{BlendState=new BlendStateDescription(RgbaFloat.Black,maxAttachment),DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{terrainMaskLayout},ShaderSet=new ShaderSetDescription(new[]{tmvl},new[]{terrainMaskVs,terrainMaskPs}),Outputs=output};
        terrainMaskPipe=f.CreateGraphicsPipeline(ref tmpd);

        terrainSurfacePs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+TerrainSurfaceFrag,"PSMain","ps_5_0"),"PSMain"));
        terrainStainPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+TerrainStainFrag,"PSMain","ps_5_0"),"PSMain"));
        terrainBlackSpotPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+TerrainBlackSpotFrag,"PSMain","ps_5_0"),"PSMain"));
        terrainGrassPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+TerrainGrassFrag,"PSMain","ps_5_0"),"PSMain"));
        terrainGrassDepthPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+TerrainGrassDepthFrag,"PSMain","ps_5_0"),"PSMain"));
        terrainGrassDynamicPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+TerrainGrassDynamicFrag,"PSMain","ps_5_0"),"PSMain"));
        terrainRubblePs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(CBFxPrefix+TerrainRubbleFrag,"PSMain","ps_5_0"),"PSMain"));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        Pipeline Make(Shader ps){var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{cbFxLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{cbFxVs,ps}),Outputs=output};return f.CreateGraphicsPipeline(ref pd);}
        terrainSurfacePipe=Make(terrainSurfacePs);terrainStainPipe=Make(terrainStainPs);terrainBlackSpotPipe=Make(terrainBlackSpotPs);terrainGrassPipe=Make(terrainGrassPs);terrainRubblePipe=Make(terrainRubblePs);
        var gdepth=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleOverrideBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{cbFxLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{cbFxVs,terrainGrassDepthPs}),Outputs=output};
        terrainGrassDepthPipe=f.CreateGraphicsPipeline(ref gdepth);
        var gdyn=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{cbFxLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{cbFxVs,terrainGrassDynamicPs}),Outputs=output};
        terrainGrassDynamicPipe=f.CreateGraphicsPipeline(ref gdyn);
    }
    private void DisposeTerrainRuntime(){terrainGrass.Clear();terrainGrassPatchRefs.Clear();terrainGrassAllSorted.Clear();terrainGrassListState=null;terrainGrassListRevision=int.MinValue;terrainGrassListObjectCount=-1;currentTerrainMaskView=null;currentTerrainMaskCam=-1;try{terrainMaskPipe?.Dispose();}catch{}try{terrainMaskLayout?.Dispose();}catch{}try{terrainMaskGlobals?.Dispose();}catch{}try{terrainMaskVb?.Dispose();}catch{}try{terrainMaskIb?.Dispose();}catch{}try{terrainMaskVs?.Dispose();}catch{}try{terrainMaskPs?.Dispose();}catch{}terrainGrassFinalDepthView=null;terrainGrassFinalDepthCam=-1;try{terrainSandNormals?.View?.Dispose();}catch{}try{terrainSandNormals?.Texture?.Dispose();}catch{}try{terrainUniNoise?.View?.Dispose();}catch{}try{terrainUniNoise?.Texture?.Dispose();}catch{}terrainSandNormals=terrainUniNoise=null;terrainIllustrationRoot="";foreach(var x in terrainPaletteCache.Values){try{x.View?.Dispose();}catch{}try{x.Texture?.Dispose();}catch{}}terrainPaletteCache.Clear();try{terrainSunView?.Dispose();}catch{}try{terrainSunTexture?.Dispose();}catch{}terrainSunView=null;terrainSunTexture=null;terrainSunDocument=null;terrainSunRevision=int.MinValue;try{terrainSurfacePipe?.Dispose();}catch{}try{terrainStainPipe?.Dispose();}catch{}try{terrainBlackSpotPipe?.Dispose();}catch{}try{terrainGrassPipe?.Dispose();}catch{}try{terrainGrassDepthPipe?.Dispose();}catch{}try{terrainGrassDynamicPipe?.Dispose();}catch{}try{terrainRubblePipe?.Dispose();}catch{}try{terrainSurfacePs?.Dispose();}catch{}try{terrainStainPs?.Dispose();}catch{}try{terrainBlackSpotPs?.Dispose();}catch{}try{terrainGrassPs?.Dispose();}catch{}try{terrainGrassDepthPs?.Dispose();}catch{}try{terrainGrassDynamicPs?.Dispose();}catch{}try{terrainRubblePs?.Dispose();}catch{}}
    private static bool IsTerrainRuntimeType(string t)=>t!=null&&(t.Equals("TerrainHandle",StringComparison.OrdinalIgnoreCase)||t.Equals("TerrainRubble",StringComparison.OrdinalIgnoreCase)||t.Equals("TerrainSunOffset",StringComparison.OrdinalIgnoreCase)||t.Equals("BlackSpot",StringComparison.OrdinalIgnoreCase)||t.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase)||t.Equals("SuperSlope",StringComparison.OrdinalIgnoreCase)||t.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase)||t.Equals("TerrainGrassPatch",StringComparison.OrdinalIgnoreCase));
    private static void TerrainAtlasNamesForType(string t,HashSet<string> wanted){if(t!=null&&t.Equals("TerrainRubble",StringComparison.OrdinalIgnoreCase))for(int i=0;i<8;i++)wanted.Add("rubble"+i.ToString(CultureInfo.InvariantCulture));}
    private static TerrainPaletteImage LoadTerrainPaletteImage(string root,string name)
    {
        if(string.IsNullOrWhiteSpace(name)||name.Equals("NO PALETTE",StringComparison.OrdinalIgnoreCase)||name.Equals("INHERIT",StringComparison.OrdinalIgnoreCase))return null;
        string lower=(name+".png").ToLowerInvariant();
        string[] paths={
            // AssetManager.ResolveFilePath("terrainpalettes/<name>.png"): mergedmods wins, then RootFolderDirectory.
            System.IO.Path.Combine(root??"","mergedmods","terrainpalettes",lower),
            System.IO.Path.Combine(root??"","terrainpalettes",lower),
            System.IO.Path.Combine(root??"","TerrainPalettes",name+".png"),
            // Keep StreamingAssets/AppContext fallbacks for nonstandard editor installs.
            System.IO.Path.Combine(root??"","RainWorld_Data","StreamingAssets","terrainpalettes",name+".png"),
            System.IO.Path.Combine(root??"","RainWorld_Data","StreamingAssets","TerrainPalettes",name+".png"),
            System.IO.Path.Combine(AppContext.BaseDirectory,"terrainpalettes",name+".png")};
        string path=paths.FirstOrDefault(System.IO.File.Exists);if(path==null)return null;
        using var bmp=new System.Drawing.Bitmap(path);var im=new TerrainPaletteImage{W=bmp.Width,H=bmp.Height,Pixels=new Vector4[bmp.Width*bmp.Height]};
        for(int y=0;y<bmp.Height;y++)for(int x=0;x<bmp.Width;x++){var c=bmp.GetPixel(x,bmp.Height-1-y);im.Pixels[x+y*bmp.Width]=new Vector4(c.R/255f,c.G/255f,c.B/255f,c.A/255f);}return im;
    }
    private static Vector4 TerrainPaletteSample(TerrainPaletteImage p,float x,float y)
    {
        if(p==null||p.W<1||p.H<1)return Vector4.Zero;if(p.W==1||p.H==1)return p.Pixels[0];int x0=Math.Clamp((int)x,0,p.W-2),y0=Math.Clamp((int)y,0,p.H-2);float tx=x-x0,ty=y-y0;Vector4 a=Vector4.Lerp(p.Pixels[x0+y0*p.W],p.Pixels[x0+1+y0*p.W],tx),b=Vector4.Lerp(p.Pixels[x0+(y0+1)*p.W],p.Pixels[x0+1+(y0+1)*p.W],tx);return Vector4.Lerp(a,b,ty);
    }
    private static TerrainPaletteImage ResizeTerrainPalette(TerrainPaletteImage src,int w,int h)
    {
        if(src==null)return null;if(src.W==w&&src.H==h)return src;var dst=new TerrainPaletteImage{W=w,H=h,Pixels=new Vector4[w*h]};for(int x=0;x<w;x++)dst.Pixels[x]=src.Pixels[Math.Min(x,src.W-1)];int layers=(h-1)/2,at=w;for(int lit=0;lit<2;lit++)for(int d=0;d<layers;d++)for(int x=0;x<w;x++){float lx=w<=1?0:x/(float)(w-1),dep=d/(float)Math.Max(layers-1,1);int oldLayers=(src.H-1)/2;float sx=(src.W-1)*lx,sy=(oldLayers-1)*dep+(lit==1?oldLayers+1:1);if(at<dst.Pixels.Length)dst.Pixels[at++]=TerrainPaletteSample(src,sx,sy);}return dst;
    }
    private TextureView TerrainPaletteFor(IntegratedDevToolsState.DevRoomSettings rs,int cam,string root)
    {
        string main=rs?.TerrainPalette??"NO PALETTE";if(main.Equals("INHERIT",StringComparison.OrdinalIgnoreCase))main="NO PALETTE";if(main.Equals("NO PALETTE",StringComparison.OrdinalIgnoreCase))return null;
        string fadeName=rs?.TerrainFadePalette??"NO PALETTE";float fade=0;if(rs?.TerrainFadeAmounts!=null&&cam>=0&&cam<rs.TerrainFadeAmounts.Length)fade=Math.Clamp(rs.TerrainFadeAmounts[cam],0,1);fade=MathF.Round(fade*4096)/4096f;string key=$"{root}|{main}|{fadeName}|{fade.ToString("0.####",CultureInfo.InvariantCulture)}";if(terrainPaletteCache.TryGetValue(key,out var cached))return cached.View;
        TerrainPaletteImage a=LoadTerrainPaletteImage(root,main);if(a==null&& !main.Equals("test_sand",StringComparison.OrdinalIgnoreCase))a=LoadTerrainPaletteImage(root,"test_sand");if(a==null)return null;TerrainPaletteImage b=fade>0&&!fadeName.Equals("NO PALETTE",StringComparison.OrdinalIgnoreCase)?LoadTerrainPaletteImage(root,fadeName):null;int w=Math.Max(a.W,b?.W??0),h=Math.Max(a.H,b?.H??0);a=ResizeTerrainPalette(a,w,h);if(b!=null)b=ResizeTerrainPalette(b,w,h);byte[] px=new byte[w*h*4];for(int i=0;i<a.Pixels.Length;i++){Vector4 c=b==null?a.Pixels[i]:Vector4.Lerp(a.Pixels[i],b.Pixels[i],fade);px[i*4]=(byte)Math.Clamp((int)MathF.Round(c.X*255),0,255);px[i*4+1]=(byte)Math.Clamp((int)MathF.Round(c.Y*255),0,255);px[i*4+2]=(byte)Math.Clamp((int)MathF.Round(c.Z*255),0,255);px[i*4+3]=(byte)Math.Clamp((int)MathF.Round(c.W*255),0,255);}
        var tex=f.CreateTexture(TextureDescription.Texture2D((uint)w,(uint)h,1,1,PixelFormat.R8_G8_B8_A8_UNorm,TextureUsage.Sampled));gd.UpdateTexture(tex,px,0,0,0,(uint)w,(uint)h,1,0,0);var gpu=new TerrainPaletteGpu{Texture=tex,View=f.CreateTextureView(tex)};terrainPaletteCache[key]=gpu;RuntimeObjectLog.WriteOnceInterpolated("TERRAIN-PALETTE",main,"TerrainPalette",fadeName,$"loaded {w}x{h}; fade={fade:0.###}");return gpu.View;
    }


    private TerrainIllustrationGpu LoadTerrainIllustration(string root,string fileName)
    {
        string[] paths={
            System.IO.Path.Combine(root??"","mergedmods","illustrations",fileName.ToLowerInvariant()),
            System.IO.Path.Combine(root??"","illustrations",fileName.ToLowerInvariant()),
            System.IO.Path.Combine(root??"","Illustrations",fileName),
            System.IO.Path.Combine(root??"","RainWorld_Data","StreamingAssets","Illustrations",fileName),
            System.IO.Path.Combine(root??"","RainWorld_Data","StreamingAssets","illustrations",fileName.ToLowerInvariant())};
        string path=paths.FirstOrDefault(System.IO.File.Exists);if(path==null)return null;
        try
        {
            using var bmp=new System.Drawing.Bitmap(path);int w=bmp.Width,h=bmp.Height;if(w<1||h<1)return null;byte[] rgba=new byte[w*h*4];
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){var c=bmp.GetPixel(x,h-1-y);int di=(x+y*w)*4;rgba[di]=c.R;rgba[di+1]=c.G;rgba[di+2]=c.B;rgba[di+3]=c.A;}
            var tex=f.CreateTexture(TextureDescription.Texture2D((uint)w,(uint)h,1,1,PixelFormat.R8_G8_B8_A8_UNorm,TextureUsage.Sampled));gd.UpdateTexture(tex,rgba,0,0,0,(uint)w,(uint)h,1,0,0);return new TerrainIllustrationGpu{Texture=tex,View=f.CreateTextureView(tex),Path=path};
        }catch{return null;}
    }
    private void EnsureTerrainIllustrations(string root)
    {
        root??="";if(string.Equals(root,terrainIllustrationRoot,StringComparison.OrdinalIgnoreCase)&&terrainSandNormals?.View!=null&&terrainUniNoise?.View!=null)return;
        try{terrainSandNormals?.View?.Dispose();}catch{}try{terrainSandNormals?.Texture?.Dispose();}catch{}try{terrainUniNoise?.View?.Dispose();}catch{}try{terrainUniNoise?.Texture?.Dispose();}catch{}
        terrainSandNormals=LoadTerrainIllustration(root,"sandnormals.png");terrainUniNoise=LoadTerrainIllustration(root,"UniNoise.png");terrainIllustrationRoot=root;
        if(terrainSandNormals!=null)RuntimeObjectLog.WriteOnce("TERRAIN-ASSET","sandnormals.png","RainWorld.SetGlobalTextures","_SandNormals",terrainSandNormals.Path);
        if(terrainUniNoise!=null)RuntimeObjectLog.WriteOnce("TERRAIN-ASSET","UniNoise.png","RainWorld.SetGlobalTextures","_UniNoise",terrainUniNoise.Path);
    }

    private TextureView TerrainSunlightFor(LevelDocument doc)
    {
        if(doc==null)return null;
        try{doc.EnsureLightMapLoaded();}catch{return null;}
        lock(doc.LightBitmapSyncRoot)
        {
            var src=doc.LightMapBitmap;if(src==null||src.Width<1||src.Height<1)return null;
            int rev=doc.LightMapRevision,w=src.Width,h=src.Height;
            if(ReferenceEquals(terrainSunDocument,doc)&&terrainSunRevision==rev&&terrainSunView!=null&&terrainSunW==w&&terrainSunH==h)return terrainSunView;
            using var bmp=new System.Drawing.Bitmap(w,h,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using(var g=System.Drawing.Graphics.FromImage(bmp))g.DrawImageUnscaled(src,0,0);
            var rect=new System.Drawing.Rectangle(0,0,w,h);var bd=bmp.LockBits(rect,System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            byte[] raw=new byte[Math.Abs(bd.Stride)*h];System.Runtime.InteropServices.Marshal.Copy(bd.Scan0,raw,0,raw.Length);bmp.UnlockBits(bd);
            byte[] rgba=new byte[w*h*4];int astr=Math.Abs(bd.Stride);
            for(int y=0;y<h;y++){int sy=bd.Stride>=0?y:h-1-y,so=sy*astr,dy=h-1-y;for(int x=0;x<w;x++){int si=so+x*4,di=(x+dy*w)*4;rgba[di]=raw[si+2];rgba[di+1]=raw[si+1];rgba[di+2]=raw[si];rgba[di+3]=raw[si+3];}}
            if(terrainSunTexture==null||terrainSunW!=w||terrainSunH!=h){try{terrainSunView?.Dispose();}catch{}try{terrainSunTexture?.Dispose();}catch{}terrainSunTexture=f.CreateTexture(TextureDescription.Texture2D((uint)w,(uint)h,1,1,PixelFormat.R8_G8_B8_A8_UNorm,TextureUsage.Sampled));terrainSunView=f.CreateTextureView(terrainSunTexture);terrainSunW=w;terrainSunH=h;}
            gd.UpdateTexture(terrainSunTexture,rgba,0,0,0,(uint)w,(uint)h,1,0,0);terrainSunDocument=doc;terrainSunRevision=rev;return terrainSunView;
        }
    }
    private static Vector2 TerrainSunOffset(LevelDocument doc,IntegratedDevToolsState state,int sunW,int sunH)
    {
        var sunOffset = state == null ? null : IntegratedDevToolsRuntime.GetFirstObject("TerrainSunOffset");
        Vector2 handle = sunOffset != null ? sunOffset.Handle : Vector2.Zero;
        return new Vector2((sunW-RainWorldRoomSpace.RuntimeWidth(doc)*20f)*.5f+140f,(sunH-RainWorldRoomSpace.RuntimeHeight(doc)*20f)*.5f-120f)+handle;
    }

    // TerrainCurveMaskSource.InitiateSprites -> MaskMaker.MakeSource("SlopedTerrainMaskGrab",
    // "SlopedTerrainMask", mesh).  This is rendered before LevelColor so every later shader can
    // query the same continuous terrain that TerrainManager collision already uses.
    internal bool RenderTerrainCurveMask(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,int cam,int W,int H,RuntimeAtmosphereLayer atm,TextureView levelView,TextureView noiseView,TextureView maskView,Framebuffer maskFramebuffer)
    {
        if(cl==null||doc==null||state==null||maskFramebuffer==null||maskView==null||terrainMaskPipe==null||terrainMaskLayout==null||terrainMaskGlobals==null||terrainMaskVb==null||terrainMaskIb==null)return false;
        RainWorldTerrainRuntime.Ensure(doc);
        currentTerrainMaskView=maskView;currentTerrainMaskCam=cam;
        cl.SetFramebuffer(maskFramebuffer);
        // SlopedTerrainMaskGrab's Clear pass writes (0,0,0,1) before the source layer is rebuilt.
        cl.ClearColorTarget(0,new RgbaFloat(0f,0f,0f,1f));
        var curves=RainWorldTerrainRuntime.Curves;
        if(curves==null||curves.Count==0)return false;

        var vv=new List<TerrainMaskVertex>(4096);var ii=new List<ushort>(8192);
        foreach(var c in curves)
        {
            if(c==null||!c.Drawable||c.Segments<2)continue;
            // TerrainCurveMaskSource has three vertices per curve sample: deep bottom, front and back.
            // Preserve the complete room mesh; MaskMaker itself is not viewport-cropped.
            if(vv.Count+c.Segments*3>ushort.MaxValue)break;
            int root=vv.Count;
            for(int k=0;k<c.Segments;k++)
            {
                float bottom=float.IsNegativeInfinity(c.Bottom)?c.Front[k].Y-2000f:Math.Max(c.Front[k].Y-2000f,c.Bottom);
                float a=Math.Max(c.Front[k].Y-bottom,0f);
                vv.Add(new TerrainMaskVertex(new Vector3(c.Front[k].X,bottom,c.MinDepth/30f),new Vector2(0,a)));
                vv.Add(new TerrainMaskVertex(new Vector3(c.Front[k].X,c.Front[k].Y,c.MinDepth/30f),Vector2.Zero));
                vv.Add(new TerrainMaskVertex(new Vector3(c.Back[k].X,c.Back[k].Y,c.MaxDepth/30f),Vector2.Zero));
                if(k<c.Segments-1)
                {
                    ushort v=(ushort)(root+k*3);
                    // TerrainCurveMaskSource.AddQuad(indices, vert) then AddQuad(indices, vert+1).
                    ii.Add(v);ii.Add((ushort)(v+1));ii.Add((ushort)(v+3));ii.Add((ushort)(v+3));ii.Add((ushort)(v+1));ii.Add((ushort)(v+4));
                    ii.Add((ushort)(v+1));ii.Add((ushort)(v+2));ii.Add((ushort)(v+4));ii.Add((ushort)(v+4));ii.Add((ushort)(v+2));ii.Add((ushort)(v+5));
                }
            }
        }
        if(vv.Count==0||ii.Count==0)return false;
        if((uint)vv.Count>terrainMaskVertexCapacity||(uint)ii.Count>terrainMaskIndexCapacity)
        {
            RuntimeObjectLog.WriteOnceInterpolated("TERRAIN-MASK-LIMIT","TerrainCurveMaskSource","MaskMaker","_SlopedTerrainMask",$"mask mesh too large ({vv.Count} vertices/{ii.Count} indices); capacity {terrainMaskVertexCapacity}/{terrainMaskIndexCapacity}");
            return false;
        }

        float cx=0,cy=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 cp=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);cx=cp.X;cy=cp.Y;}
        float rw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)*20f),rh=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc)*20f);
        float la=((doc?.LightAngle??0f)+90f)*MathF.PI/180f;float lx=MathF.Cos(la),ly=MathF.Sin(la);
        float[] g=new float[28];
        g[0]=cx;g[1]=cy;g[2]=W;g[3]=H;
        // RoomCamera.sSize is the logical gameplay viewport (1366x768 on a 1400x800 target).
        // Match FillGlobals/RoomCamera.DrawUpdate exactly instead of pretending the render target is sSize.
        float screenW=Math.Max(1f,W-34f);
        float screenH=Math.Min(768f,Math.Max(1f,H-32f));
        float screenOriginX=(W-screenW)*.5f;
        float screenOriginY=18f;
        g[4]=(-screenOriginX-.48f)/screenW;
        g[5]=(-screenOriginY+.52f)/screenH;
        g[6]=(-screenOriginX-.48f+1400f)/screenW;
        g[7]=(-screenOriginY+.52f+800f)/screenH;
        g[8]=lx;g[9]=ly;g[10]=.0007142857f;g[11]=1f/800f;
        g[12]=cx/rw;g[13]=cy/rh;g[14]=screenW/rw;g[15]=screenH/rh;
        TextureView sun=TerrainSunlightFor(doc);g[16]=screenW;g[17]=screenH;g[18]=Math.Max(1,terrainSunW);g[19]=Math.Max(1,terrainSunH);
        Vector2 so=TerrainSunOffset(doc,state,terrainSunW,terrainSunH);float gh=state.Room?.TerrainGooHeight??1f;float goo=gh<=0?-1e20f:gh>=1?1e20f:gh*gh*1500f;
        g[20]=so.X;g[21]=so.Y;g[22]=goo;g[23]=atm?.ShaderRainTime??0;
        bool wet=atm?.CurrentSettings?.WetTerrain??true;
        // RoomCamera.DrawUpdate: _waterLevel = InverseLerp(sSize.y,0, waterY+100-camY).
        // Keep the same logical viewport even when no Water object is active (source uses num=0 there).
        float waterNum=atm?.WaterRuntimeActive==true&&atm.Water!=null?atm.Water.FWaterLevel+100f:0f;
        float waterLevel=Math.Clamp((screenH-(waterNum-cy))/screenH,0f,1f);
        g[24]=wet?1f:0f;g[25]=waterLevel;g[26]=sun!=null?1f:0f;g[27]=0;
        cl.UpdateBuffer(terrainMaskGlobals,0,g);
        cl.UpdateBuffer(terrainMaskVb,0,vv.ToArray());cl.UpdateBuffer(terrainMaskIb,0,ii.ToArray());
        TextureView lv=levelView??noiseView??sun??maskView,nv=noiseView??lv,sv=sun??lv;
        var rs=f.CreateResourceSet(new ResourceSetDescription(terrainMaskLayout,terrainMaskGlobals,lv,sv,nv,gd.PointSampler,gd.LinearSampler));terrainFrameResourceSets.Add(rs);
        cl.SetPipeline(terrainMaskPipe);cl.SetVertexBuffer(0,terrainMaskVb);cl.SetIndexBuffer(terrainMaskIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,rs);cl.DrawIndexed((uint)ii.Count,1,0,0,0);
        RuntimeObjectLog.WriteOnceInterpolated("TERRAIN-MASK","TerrainCurve/LocalTerrain","TerrainCurveMaskSource + MaskMaker","_SlopedTerrainMask",$"0.3.324 live mask source: {vv.Count} vertices/{ii.Count/3} tris; BlendOp Max; depth+sunlight+goo channels; camera={cam}");
        return true;
    }

    private Vector2 TerrainDepthWorld(Vector2 world,float depth,float cx,float cy,int W,int H)
    {
        Vector2 local=world-new Vector2(cx,cy),dp=new(W*.5f,H*2f/3f);local=RainWorldTerrainRuntime.ApplyDepth(local,dp,depth-6f);return local+new Vector2(cx,cy);
    }
    private static float TInvLerpUnclamped(float a,float b,float v)=>MathF.Abs(b-a)<.000001f?0f:(v-a)/(b-a);
    private static Vector2 TerrainMeshNormal2(RainWorldTerrainRuntime.CurveModel c,int index,bool back)
    {
        int k=Math.Clamp(index,1,c.Segments-2);Vector2[] q=back?c.Back:c.Front;Vector2 rhs=q[k+1]-q[k-1];Vector2 span=c.Back[k]-c.Front[k];
        Vector3 lhs=new(span.X,span.Y,c.MaxDepth-c.MinDepth),tan=new(rhs.X,rhs.Y,0);Vector3 n=Vector3.Cross(lhs,tan);if(n.LengthSquared()<.000001f)n=Vector3.UnitZ;else n=Vector3.Normalize(n);return new Vector2(n.X,n.Y);
    }
    private bool DrawTerrainCurveSurface(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,RainWorldTerrainRuntime.CurveModel c,float cx,float cy,int W,int H,IntegratedDevToolsState.DevRoomSettings rs,RuntimeAtmosphereLayer atm,TextureView terrainPal,TextureView sunView,bool lower)
    {
        if(c==null||!c.Drawable||c.Segments<3)return false;int first=Math.Clamp((int)MathF.Floor((cx-420-c.StartX)/c.SegmentWidth),0,c.Segments-2),last=Math.Clamp((int)MathF.Ceiling((cx+W+420-c.StartX)/c.SegmentWidth),first+1,c.Segments-1);int seg=last-first;if(seg<=0)return false;
        var v=new CBFxVertex[seg*4];var ii=new ushort[seg*6];int vi=0,ix=0;
        CBFxVertex V(int k,bool top)
        {
            int kc=Math.Clamp(k,0,c.Segments-1),kt=Math.Clamp(k,1,c.Segments-2);Vector2 rhs=c.Front[Math.Min(c.Segments-1,kt+1)]-c.Front[Math.Max(0,kt-1)];
            if(!lower)
            {
                bool back=top;Vector2 src=back?c.Back[kc]:c.Front[kc];float dep=back?c.MaxDepth:c.MinDepth;Vector2 p=TerrainDepthWorld(src,dep,cx,cy,W,H);Vector2 uv=TerrainMeshNormal2(c,kt,back);Vector4 col=new(back?1f:0f,rhs.X,rhs.Y,dep/30f);if(back){Vector2 br=c.Back[Math.Min(c.Segments-1,kt+1)]-c.Back[Math.Max(0,kt-1)];col.Y=br.X;col.Z=br.Y;}return CBFV(p,uv,col,cx,cy,W,H);
            }
            float by=float.IsNegativeInfinity(c.Bottom)?c.Front[kc].Y-2000f:Math.Max(c.Bottom,cy-100f);Vector2 src2=top?c.Front[kc]:new Vector2(c.Front[kc].X,by);Vector2 pp=TerrainDepthWorld(src2,c.MinDepth,cx,cy,W,H);Vector2 nu=TerrainMeshNormal2(c,kt,false);Vector4 cc=new(top?0f:by-c.Front[kc].Y,rhs.X,rhs.Y,c.MinDepth/30f);return CBFV(pp,nu,cc,cx,cy,W,H);
        }
        for(int k=first;k<last;k++){ushort b=(ushort)vi;v[vi++]=V(k,false);v[vi++]=V(k,true);v[vi++]=V(k+1,false);v[vi++]=V(k+1,true);ii[ix++]=b;ii[ix++]=(ushort)(b+1);ii[ix++]=(ushort)(b+2);ii[ix++]=(ushort)(b+1);ii[ix++]=(ushort)(b+3);ii[ix++]=(ushort)(b+2);}
        Vector4 meta=new(rs?.TerrainLight??.5f,rs?.TerrainWaves??0,Math.Max(.0001f,rs?.TerrainEdgeRadius??60),rs?.TerrainGrain??.35f);float gh=rs?.TerrainGooHeight??1f;float goo=gh<=0f?-1e20f:gh>=1f?1e20f:gh*gh*1500f;float fog=ComputeFogAmountFromPaletteBytes(lastPaletteBytes);float la=((doc?.LightAngle??0f)+90f)*MathF.PI/180f;float waterY=atm?.Water!=null?atm.Water.FWaterLevel:1e20f;int sw=terrainSunW,sh=terrainSunH;Vector2 so=TerrainSunOffset(doc,state,sw,sh);float clouds=Math.Clamp(rs==null?0f:rs.Clouds,0f,1f),shaderLight=1f-2f*clouds;float wet=(atm?.CurrentSettings?.WetTerrain??true)?1f:0f;var extra=new[]{new Vector4(rs?.TerrainSkyFade??0,fog,0,terrainPal!=null?1:0),new Vector4(MathF.Cos(la),MathF.Sin(la),waterY,0),new Vector4(cx,cy,RainWorldRoomSpace.RuntimeWidth(doc)*20f,RainWorldRoomSpace.RuntimeHeight(doc)*20f),new Vector4(so.X,so.Y,sw,sh),new Vector4(shaderLight,1f,wet,0)};return DrawCBFx(cl,terrainSurfacePipe,terrainPal,v,ii,atm?.ShaderRainTime??0,W,H,CBFxGrabMode.LevelColorPre,goo,meta,extra,null,sunView,terrainSandNormals?.View??activeCameraBindings?.NoiseView,terrainUniNoise?.View??activeCameraBindings?.NoiseView);
    }
    private bool DrawTerrainStain(CommandList cl,LevelDocument doc,RainWorldTerrainRuntime.CurveModel c,float cx,float cy,int W,int H,IntegratedDevToolsState.DevRoomSettings rs,RuntimeAtmosphereLayer atm,TextureView terrainPal)
    {
        float amount=rs?.TerrainStainAmount??0,height=rs?.TerrainStainHeight??0;if(c==null||!c.Drawable||c.Segments<3||amount<=0||height<=0)return false;int first=Math.Clamp((int)MathF.Floor((cx-420-c.StartX)/c.SegmentWidth),0,c.Segments-2),last=Math.Clamp((int)MathF.Ceiling((cx+W+420-c.StartX)/c.SegmentWidth),first+1,c.Segments-1);int pts=last-first+1;if(pts<2)return false;
        var bot=new Vector2[pts];var top=new Vector2[pts];var uvb=new Vector2[pts];var uvt=new Vector2[pts];float h=height*60f;int bj=first;
        for(int pi=0;pi<pts;pi++)
        {
            int k=first+pi;Vector2 front=TerrainDepthWorld(c.Front[k],c.MinDepth,cx,cy,W,H);
            while(bj<last-1&&TerrainDepthWorld(c.Back[bj+1],c.MaxDepth,cx,cy,W,H).X<front.X)bj++;
            int b0=Math.Clamp(bj,0,c.Segments-2);Vector2 a2=TerrainDepthWorld(c.Back[b0],c.MaxDepth,cx,cy,W,H),b2p=TerrainDepthWorld(c.Back[b0+1],c.MaxDepth,cx,cy,W,H);float xt=TInvLerpUnclamped(a2.X,b2p.X,front.X);Vector2 back=Vector2.Lerp(a2,b2p,xt);
            Vector2 z0=Vector2.Lerp(front,back,TInvLerpUnclamped(c.MinDepth,c.MaxDepth,0f)),z30=Vector2.Lerp(front,back,TInvLerpUnclamped(c.MinDepth,c.MaxDepth,30f)),z0h=z0+Vector2.UnitY*h,z30h=z30+Vector2.UnitY*h;
            bot[pi]=front;top[pi]=new Vector2(z0h.X,Math.Max(z0h.Y,z30h.Y));uvb[pi]=new(TInvLerpUnclamped(z0.Y,z0h.Y,bot[pi].Y),TInvLerpUnclamped(z30.Y,z30h.Y,bot[pi].Y));uvt[pi]=new(TInvLerpUnclamped(z0.Y,z0h.Y,top[pi].Y),TInvLerpUnclamped(z30.Y,z30h.Y,top[pi].Y));
        }
        int seg=pts-1;var v=new CBFxVertex[seg*4];var ii=new ushort[seg*6];int vi=0,ix=0;Vector4 col=new(0,0,0,c.MinDepth/30f);for(int q=0;q<seg;q++){ushort z=(ushort)vi;v[vi++]=CBFV(bot[q],uvb[q],col,cx,cy,W,H);v[vi++]=CBFV(top[q],uvt[q],col,cx,cy,W,H);v[vi++]=CBFV(bot[q+1],uvb[q+1],col,cx,cy,W,H);v[vi++]=CBFV(top[q+1],uvt[q+1],col,cx,cy,W,H);ii[ix++]=z;ii[ix++]=(ushort)(z+1);ii[ix++]=(ushort)(z+2);ii[ix++]=(ushort)(z+1);ii[ix++]=(ushort)(z+3);ii[ix++]=(ushort)(z+2);}
        float fog=ComputeFogAmountFromPaletteBytes(lastPaletteBytes);float la=((doc?.LightAngle??0f)+90f)*MathF.PI/180f;float clouds=Math.Clamp(rs==null?0f:rs.Clouds,0f,1f),shaderLight=1f-2f*clouds;var extra=new[]{new Vector4(rs?.TerrainSkyFade??0,fog,0,terrainPal!=null?1:0),new Vector4(MathF.Cos(la),MathF.Sin(la),0,0),Vector4.Zero,Vector4.Zero,new Vector4(shaderLight,1f,0,0)};return DrawCBFx(cl,terrainStainPipe,terrainPal,v,ii,atm?.ShaderRainTime??0,W,H,CBFxGrabMode.LevelColorPre,0,new Vector4(amount,rs?.TerrainStainBrightness??.5f,rs?.TerrainLight??.5f,0),extra);
    }
    private static float TerrainDistanceToLine(Vector2 p,Vector2 a,Vector2 b){Vector2 d=b-a;float l=d.Length();return l<.00001f?0:Vector2.Dot(p-a,new Vector2(-d.Y,d.X)/l);}
    private bool DrawBlackSpot(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer atm)
    {
        if(o?.Handles==null||o.Handles.Length<3)return false;Vector2[] p={o.Pos,o.Pos+o.Handles[0],o.Pos+o.Handles[1],o.Pos+o.Handles[2]};var v=new CBFxVertex[4];for(int j=0;j<4;j++){Vector4 d=Vector4.Zero;for(int e=0;e<4;e++){float q=MathF.Abs(TerrainDistanceToLine(p[j],p[e],p[(e+1)%4])/15f);if(e==0)d.X=q;else if(e==1)d.Y=q;else if(e==2)d.Z=q;else d.W=q;}v[j]=CBFV(p[j],(p[j]-o.Pos)/200f,d,cx,cy,W,H);}return DrawCBFx(cl,terrainBlackSpotPipe,null,v,new ushort[]{0,1,2,0,2,3},atm?.ShaderRainTime??0,W,H,CBFxGrabMode.Neutral);
    }

    private struct TerrainRubbleDraw{public float Segment,Depth,ScaleX,ScaleY;public int Sprite;}
    private static float TRand(Random r,float a,float b)=>(float)(a+(b-a)*r.NextDouble());
    private IEnumerable<TerrainRubbleDraw> BuildTerrainRubble(RainWorldTerrainRuntime.CurveModel c,IntegratedDevToolsState state)
    {
        if(c==null||state?.Objects==null)yield break;var rubbleObjects=IntegratedDevToolsRuntime.GetObjects("TerrainRubble");for(int oi=0;oi<rubbleObjects.Count;oi++){var o=rubbleObjects[oi];if(!PreviewObjectVisible(o)||o==null)continue;float rad=o.Handle.Length();Vector2 sn=c.Snap(o.Pos,0,out _);float val=o.Pos.Y-sn.Y;var rng=new Random(unchecked((int)((o.Pos.X+o.Pos.Y+rad)*100f)));int count=(int)(rad/4f+(1f-rad/4f)*Math.Clamp((val+200f)/300f,0,1));for(int n=0;n<count;n++){float sc=MathF.Pow(TRand(rng,.75f,1f),2),ff=TRand(rng,-1,1),t=MathF.Sign(ff)*(1-MathF.Sqrt(MathF.Abs(ff)))*.5f+.5f,x=o.Pos.X-rad+(rad*2)*t,dep=(float)rng.NextDouble();yield return new TerrainRubbleDraw{Segment=(x-c.StartX)/c.SegmentWidth,Depth=dep,Sprite=rng.Next(0,8),ScaleX=sc*(rng.NextDouble()<.5?1:-1),ScaleY=sc};}}}
    private bool DrawTerrainRubbleSprite(CommandList cl,string name,Vector2 center,float sx,float sy,float rot,Vector4 color,float fog,float rain,float cx,float cy,int W,int H)
    {
        if(!atlasCache.TryGetLoaded(name,out var e)||e?.View==null)return false;float sourceW=Math.Max(1,e.SourceW),sourceH=Math.Max(1,e.SourceH);float lx=-.5f*sourceW+e.RectX,ly=-.5f*sourceH+(sourceH-e.RectY-e.RectH);Vector2 off=new((lx+e.RectW*.5f)*sx,(ly+e.RectH*.5f)*sy);float a=-rot*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a);off=new Vector2(off.X*cs-off.Y*sn,off.X*sn+off.Y*cs);float hw=e.RectW*MathF.Abs(sx)*.5f,hh=e.RectH*MathF.Abs(sy)*.5f;float xa=sx<0?1:0,xb=sx<0?0:1,ya=sy<0?1:0,yb=sy<0?0:1;Vector2 R(float x,float y)=>new Vector2(x*cs-y*sn,x*sn+y*cs)+center+off;var q=new[]{R(-hw,hh),R(hw,hh),R(hw,-hh),R(-hw,-hh)};var uv=new[]{new Vector2(xa,yb),new Vector2(xb,yb),new Vector2(xb,ya),new Vector2(xa,ya)};var vv=new CBFxVertex[4];for(int i=0;i<4;i++)vv[i]=CBFV(q[i],uv[i],color,cx,cy,W,H);return DrawCBFx(cl,terrainRubblePipe,e.ShaderView??e.View,vv,new ushort[]{0,1,2,0,2,3},rain,W,H,CBFxGrabMode.LevelColorPre,0,new Vector4(fog,0,0,0));
    }
    private bool DrawTerrainRubble(CommandList cl,RainWorldTerrainRuntime.CurveModel c,IntegratedDevToolsState state,float cx,float cy,int W,int H,byte[] pal,RuntimeAtmosphereLayer atm)
    {
        bool any=false;float fog=ComputeFogAmountFromPaletteBytes(pal);foreach(var r in BuildTerrainRubble(c,state)){int k=(int)MathF.Floor(r.Segment);if(k<0||k>=c.Segments-1)continue;float t=r.Segment-k,depth=c.MinDepth+(c.MaxDepth-c.MinDepth)*r.Depth;Vector2 a=TerrainDepthWorld(Vector2.Lerp(c.Front[k],c.Back[k],r.Depth),depth,cx,cy,W,H),b=TerrainDepthWorld(Vector2.Lerp(c.Front[k+1],c.Back[k+1],r.Depth),depth,cx,cy,W,H),p=Vector2.Lerp(a,b,t);float rot=-MathF.Atan2((b-a).Y,(b-a).X)*180f/MathF.PI;Vector4 col=new(0,0,.5f,Math.Clamp(1-depth/30f,.01f,.99f));any|=DrawTerrainRubbleSprite(cl,"rubble"+r.Sprite.ToString(CultureInfo.InvariantCulture),p,r.ScaleX,r.ScaleY,rot,col,fog,atm?.ShaderRainTime??0,cx,cy,W,H);}return any;
    }

    private TerrainGrassPatchState GrassState(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,IntegratedDevToolsState state,RuntimeAtmosphereLayer atm)
    {
        if(!terrainGrass.TryGetValue(o,out var gs)){gs=new TerrainGrassPatchState();terrainGrass[o]=gs;}int rev=state?.Revision??0;if(gs.Revision==rev)return gs;gs.Revision=rev;gs.Blades.Clear();gs.LastTime=ObjectRuntimeTime(o,atm);gs.Carry=0;RainWorldTerrainRuntime.Ensure(doc);var terrain=RainWorldTerrainRuntime.RoomTerrain;
        string[] q=(o.RawData??"").Split('~');float P(int i,float d=0)=>i<q.Length&&float.TryParse(q[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
        // TerrainGrassPatchRepresentation.Refresh() always mirrors data.pos from pObj.pos before it can respawn.
        // ObjectInstance.Pos is the RVE equivalent of PlacedObject.pos, so it is authoritative here; serialized
        // data.pos may still contain the ctor default 0,0 immediately after a new object is created.
        Vector2 pos=o.Pos;int amount=Math.Clamp((int)P(2,50),0,10000);float depthOffset=P(3,.566f),depthRange=P(4,1),mx=P(5,30),mn=P(6,5),fall=P(7,1),range=P(8,100),widthMul=P(9,1);float lo=Math.Min(mn,mx),hi=Math.Max(mn,mx);var rng=new Random(unchecked((int)(pos.X*73856093f+pos.Y*19349663f+amount*83492791)));
        for(int i=0;i<amount&&gs.Blades.Count<1500;i++){float dep=TRand(rng,Math.Max(0,depthOffset-depthRange*.5f),Math.Min(1,depthOffset+depthRange*.5f));float off=TRand(rng,-range,range)*(1-MathF.Abs(depthOffset-dep)*.2f*depthRange);float den=range*fall*.999f-range;float tt=MathF.Abs(den)<.00001f?0:Math.Clamp((MathF.Abs(off)-range)/den,0,1);float maxH=lo+(hi-lo)*tt;
            // GrassBlade ctor only maps/snap depth when room.terrain exists. With no TerrainHandle-backed
            // roomTerrain it still creates a visible blade at the authored position with depth left at 0.
            float bladeDepth=0f;Vector2 bp=pos+Vector2.UnitX*off;if(terrain!=null&&terrain.Segments>=2){bladeDepth=.0333f+(1-.0333f)*dep;bp=terrain.SnapDepth(pos.X+off,bladeDepth);}
            float influence=Math.Clamp((.16f-MathF.Abs(bladeDepth-.16f))/.16f,0,1),ib=rng.Next(-7,7),v0=(float)rng.NextDouble(),v1=(float)rng.NextDouble(),v2=(float)rng.NextDouble(),height=.5f+Math.Clamp((bladeDepth-.1f)/.2f,0,1)*.5f+Math.Clamp((bladeDepth-.5f)/.5f,0,1)*.3f;if(dep<.04f){height+=.4f;bp.Y-=30+MathF.Pow(state?.Room?.TerrainGooHeight??0,2)*1500;}float fh=height*maxH;fh=fh*.7f+(fh-fh*.7f)*v0;float wid=(2+6*height);wid=wid*.7f+(wid-wid*.7f)*v1;wid*=widthMul;var b=new TerrainGrassBladeState{Pos=bp,Depth=bladeDepth,DepthInfluence=influence,InitialBend=ib,Bend=ib,Height=height,Width=wid,Individual=.004f+(1-bladeDepth)*.5f+(v2>.5f?.5f:0),SegmentHeight=fh/3f,ShuffleKey=(float)rng.NextDouble()};UpdateGrassMesh(b,true);gs.Blades.Add(b);}return gs;
    }
    private static void UpdateGrassMesh(TerrainGrassBladeState b,bool init=false)
    {
        b.Mesh.CopyTo(b.Last,0);float ang=b.Bend*-(3+b.Height*5)*MathF.PI/180f;Vector2 tip=new(MathF.Sin(ang),MathF.Cos(ang)),perp=new(-tip.Y,tip.X);for(int i=0;i<=4;i++){float t=i/4f;Vector2 dir=Vector2.Lerp(Vector2.UnitY,tip,t),side=Vector2.Lerp(-Vector2.UnitX,perp,t);if(side.LengthSquared()>.000001f)side=Vector2.Normalize(side);side*=b.Width*(1-t*t);Vector2 p=b.Pos+dir*(i*b.SegmentHeight)+side;if(i==0)p.Y-=10;b.Mesh[i*2]=p;b.Mesh[i*2+1]=p-side*2;}if(init)b.Mesh.CopyTo(b.Last,0);
    }
    private static void StepGrass(TerrainGrassPatchState gs)
    {
        var cr=RainWorldCreatureRuntime.Active;foreach(var b in gs.Blades){b.Time+=.01f;if(!b.Active)continue;if(b.DepthInfluence>0&&cr!=null)foreach(var c in cr.Creatures)foreach(var ch in c.Chunks){float d=Vector2.Distance(ch.Pos,b.Pos);if(d-ch.Rad<=20)b.Bend=Math.Clamp(b.Bend-ch.Vel.X*(.1f*Math.Clamp(1-d/20f,0,1)),-40,40);}b.Bend+=((MathF.Sin(b.Pos.X*.005f+b.Time)*.5f+.5f)*.4f+(MathF.Sin(b.Pos.X*.073f+b.Time*3.5f)*.5f+.5f)*.2f)*(10-MathF.Abs(b.Bend))*.01f;b.Bend=b.InitialBend+(b.Bend-b.InitialBend)*.95f;UpdateGrassMesh(b);b.Active=false;}
    }
    private static void AdvanceGrass(TerrainGrassPatchState gs,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm)
    {
        double now=ObjectRuntimeTime(o,atm);if(gs.LastTime<0)gs.LastTime=now;double ticks=Math.Max(0,now-gs.LastTime)*40+gs.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);gs.Carry=ticks-Math.Floor(ticks);gs.LastTime=now;for(int i=0;i<steps;i++)StepGrass(gs);
    }
    private List<TerrainGrassBladeState> CollectVisibleTerrainGrass(LevelDocument doc,IntegratedDevToolsState state,RuntimeAtmosphereLayer atm,float cx,float cy,int W,int H,out float timeStacker)
    {
        timeStacker=0;bool gotTs=false;if(state?.Objects==null)return new List<TerrainGrassBladeState>();
        int objectCount=state.Objects.Count;
        if(!ReferenceEquals(terrainGrassListState,state)||terrainGrassListRevision!=state.Revision||terrainGrassListObjectCount!=objectCount)
        {
            terrainGrassPatchRefs.Clear();terrainGrassAllSorted.Clear();
            var patches=IntegratedDevToolsRuntime.GetObjects("TerrainGrassPatch");
            for(int i=0;i<patches.Count;i++)
            {
                var o=patches[i];if(!PreviewObjectVisible(o)||o==null)continue;var gs=GrassState(doc,o,state,atm);terrainGrassPatchRefs.Add((o,gs));terrainGrassAllSorted.AddRange(gs.Blades);
            }
            // ShuffleKey is authored/spawn-time data, not camera data. The old path sorted this same
            // room-global blade set once for every render pass of every camera. Keep the exact order
            // until authored room data changes.
            terrainGrassAllSorted.Sort((a,b)=>a.ShuffleKey.CompareTo(b.ShuffleKey));
            terrainGrassListState=state;terrainGrassListRevision=state.Revision;terrainGrassListObjectCount=objectCount;
        }
        for(int i=0;i<terrainGrassPatchRefs.Count;i++)
        {
            var p=terrainGrassPatchRefs[i];AdvanceGrass(p.State,p.Object,atm);if(!gotTs){timeStacker=Math.Clamp((float)p.State.Carry,0,1);gotTs=true;}
        }
        var visible=new List<TerrainGrassBladeState>(Math.Min(1500,terrainGrassAllSorted.Count));
        for(int i=0;i<terrainGrassAllSorted.Count;i++)
        {
            var b=terrainGrassAllSorted[i];if(b.Pos.X<cx-20||b.Pos.X>cx+W+20||b.Pos.Y<cy-20||b.Pos.Y>cy+H+20)continue;b.Active=true;visible.Add(b);if(visible.Count>=1500)break;
        }
        return visible;
    }
    private static ushort[] BuildGrassIndices(int blades)
    {
        var ii=new ushort[blades*24];int z=0;for(int n=0;n<blades;n++){ushort root=(ushort)(n*10);for(ushort row=0;row<4;row++){ushort a=(ushort)(root+row*2),b=(ushort)(a+1),c=(ushort)(a+2),d=(ushort)(a+3);ii[z++]=a;ii[z++]=b;ii[z++]=c;ii[z++]=b;ii[z++]=d;ii[z++]=c;}}return ii;
    }
    private CBFxVertex[] BuildGrassVertices(IReadOnlyList<TerrainGrassBladeState> blades,float ts,float cx,float cy,int W,int H,bool encodedLevel=false)
    {
        var vv=new CBFxVertex[blades.Count*10];int z=0;foreach(var b in blades)for(int i=0;i<10;i++)
        {
            int row=i/2;float bladeY=row/4f;Vector2 p=Vector2.Lerp(b.Last[i],b.Mesh[i],ts);
            // Futile places the visual node at +1 X relative to the MaskSource because the two Unity/Futile
            // paths have different raster conventions. RVE submits both as direct D3D triangles, so applying
            // that framework compensation as world-space geometry would separate the final GrassColor from
            // its ShadowCaster owner. Keep one direct-raster position for both passes.
            Vector2 drawPos=p+new Vector2(0,-5);
            // GrassBlade.color is (1-depth, individual, 0, 0); only the root pair gets blue=1 in
            // UpdateBladeMesh. UV.y is independently assigned 0..1 by Grass.SetUVMaps.
            Vector4 col=new(1-b.Depth,b.Individual,row==0?1:0,0);
            CBFxVertex v=CBFV(drawPos,new Vector2(i%2,bladeY),col,cx,cy,W,H);
            // DynamicLevelElement renders into the encoded LevelTexture, whose render-target rows are
            // vertically opposite the final Futile screen surface in the standalone D3D path.
            if(encodedLevel)v.Position=ToEncodedLevelClip(drawPos,cx,cy,W,H);
            vv[z++]=v;
        }
        return vv;
    }

    // Called from the pre-LevelColor dynamic-level stage. Vanilla Watcher.Grass owns one MaskSource
    // with shader DynamicLevelGrass, so every TerrainGrassPatch contributes to one global mesh here.
    internal bool RenderTerrainGrassDynamicLevel(CommandList cl,LevelDocument doc,int cam,int W,int H,IntegratedDevToolsState state,RuntimeAtmosphereLayer atm,TextureView baseLevelView,TextureView fallbackNoise,Texture dynamicLevelTexture,Framebuffer dynamicLevelFramebuffer,Texture grassBaseTexture,TextureView grassBaseView,Framebuffer grassDepthFramebuffer,TextureView grassDepthView)
    {
        if(cl==null||doc==null||state?.Objects==null||terrainGrassDepthPipe==null||terrainGrassDynamicPipe==null||cbFxLayout==null||baseLevelView==null||dynamicLevelTexture==null||dynamicLevelFramebuffer==null||grassBaseTexture==null||grassBaseView==null||grassDepthFramebuffer==null||grassDepthView==null)return false;
        float cx=0,cy=0;if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 c=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);cx=c.X;cy=c.Y;}
        var visible=CollectVisibleTerrainGrass(doc,state,atm,cx,cy,W,H,out float ts);if(visible.Count==0)return false;
        if(cbFxDrawCursor>=CBFxDrawSlots||cbFxVCursor+(uint)(visible.Count*10)>(uint)CBFxVertexCapacity||cbFxICursor+(uint)(visible.Count*24)>(uint)CBFxIndexCapacity)return false;

        // Watcher/Grass.cs uses one room-global Mesh and DynamicLevelGrass has a literal ShadowCaster
        // pass that writes SV_Depth = vertexColor.r for the FULL blade before its noise/root discard.
        // The old RVE path merely sorted the color draw and therefore did not have the same depth owner.
        // Far->near replacement into this 24-bit packed scratch target is the exact 2D equivalent of
        // Unity's reversed camera-depth result for these constant-per-blade depth values.
        visible.Sort((a,b)=>b.Depth.CompareTo(a.Depth));
        var vv=BuildGrassVertices(visible,ts,cx,cy,W,H,true);var ii=BuildGrassIndices(visible.Count);
        TextureView uni=terrainUniNoise?.View??fallbackNoise??baseLevelView,sunReal=TerrainSunlightFor(doc),sun=sunReal??baseLevelView;
        int slot=cbFxDrawCursor++;if(cbFxGlobals[slot]==null)cbFxGlobals[slot]=f.CreateBuffer(new BufferDescription(160,BufferUsage.UniformBuffer|BufferUsage.Dynamic));var gv=cbFxCpuGlobals[slot]??=new float[40];Array.Clear(gv,0,gv.Length);gv[0]=atm?.ShaderRainTime??0;gv[1]=W;gv[2]=H;gv[11]=sunReal!=null?1:0;float la=((doc?.LightAngle??0f)+90f)*MathF.PI/180f;gv[12]=MathF.Cos(la);gv[13]=MathF.Sin(la);gv[16]=cx;gv[17]=cy;Vector2 so=TerrainSunOffset(doc,state,terrainSunW,terrainSunH);gv[20]=so.X;gv[21]=so.Y;cl.UpdateBuffer(cbFxGlobals[slot],0,gv);

        // Unbind DynamicLevelTex before copying it. The copy contains every dynamic contributor that
        // has already rendered this frame, so the grass combiner compares against their real encoded depth
        // instead of comparing only against the original baked room texture.
        cl.SetFramebuffer(grassDepthFramebuffer);
        cl.CopyTexture(dynamicLevelTexture,grassBaseTexture);
        cl.ClearColorTarget(0,new RgbaFloat(0f,0f,0f,0f));

        var rsDepth=f.CreateResourceSet(new ResourceSetDescription(cbFxLayout,cbFxGlobals[slot],grassBaseView,grassBaseView,neutralGrabView,uni,grassBaseView,sun,grassBaseView,grassBaseView,gd.PointSampler,gd.LinearSampler));terrainFrameResourceSets.Add(rsDepth);
        var rsColor=f.CreateResourceSet(new ResourceSetDescription(cbFxLayout,cbFxGlobals[slot],grassBaseView,grassBaseView,neutralGrabView,uni,grassBaseView,sun,grassDepthView,grassBaseView,gd.PointSampler,gd.LinearSampler));terrainFrameResourceSets.Add(rsColor);
        uint vs=cbFxVCursor,is0=cbFxICursor;cl.UpdateBuffer(cbFxVb,vs*(uint)System.Runtime.InteropServices.Marshal.SizeOf<CBFxVertex>(),vv);cl.UpdateBuffer(cbFxIb,is0*(uint)sizeof(ushort),ii);

        // Pass 1 = DynamicLevelGrass ShadowCaster. No visual mask/discard is applied here.
        cl.SetPipeline(terrainGrassDepthPipe);cl.SetVertexBuffer(0,cbFxVb);cl.SetIndexBuffer(cbFxIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,rsDepth);cl.DrawIndexed((uint)ii.Length,1,is0,(int)vs,0);
        terrainGrassFinalDepthView=grassDepthView;terrainGrassFinalDepthCam=cam;

        // Pass 2 = DynamicLevelGrass color pass. It samples the prepass and performs the literal
        // ClipByDepth contract before noise masking and encoded-level output.
        cl.SetFramebuffer(dynamicLevelFramebuffer);cl.SetPipeline(terrainGrassDynamicPipe);cl.SetGraphicsResourceSet(0,rsColor);cl.DrawIndexed((uint)ii.Length,1,is0,(int)vs,0);
        cbFxVCursor+=(uint)vv.Length;cbFxICursor+=(uint)ii.Length;
        RuntimeObjectLog.WriteOnceInterpolated("RENDER-DYNAMIC-GRASS","TerrainGrassPatch","Watcher.Grass/GrassBlade","DynamicLevelGrass",$"0.3.202 global mesh blades={visible.Count}; ShadowCaster depth+owner id / ClipByDepth + DynamicLevelElementCombiner");return true;
    }

    private bool DrawTerrainGrass(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,RuntimeAtmosphereLayer atm,int cam,float cx,float cy,int W,int H,TextureView terrainPal)
    {
        var visible=CollectVisibleTerrainGrass(doc,state,atm,cx,cy,W,H,out float ts);if(visible.Count==0)return false;
        if(terrainGrassFinalDepthCam!=cam||terrainGrassFinalDepthView==null)return false;
        // Grass.InitiateSprites creates exactly one TriangleMesh/GrabPass for the room-global Grass object.
        // Capture once after terrain and draw the full mesh once, not once per TerrainGrassPatch.
        RefreshLiveGrab(cl);var vv=BuildGrassVertices(visible,ts,cx,cy,W,H);var ii=BuildGrassIndices(visible.Count);
        var cs=atm?.CurrentSettings;float darkness=1f-Math.Clamp(cs?.Darkness??0f,0f,1f),brightness=Math.Clamp(cs?.Brightness??0f,0f,1f),contrast=1f+Math.Clamp(cs?.Contrast??0f,0f,1f)*2f,saturation=1f-Math.Clamp(cs?.Desaturation??0f,0f,1f),hue=360f*Math.Clamp(cs?.Hue??0f,0f,1f);
        var grassGlobals=new[]{new Vector4(0,0,0,terrainPal!=null?1:0),new Vector4(darkness,contrast,saturation,hue),new Vector4(brightness,0,0,0)};
        return DrawCBFx(cl,terrainGrassPipe,terrainPal,vv,ii,atm?.ShaderRainTime??0,W,H,CBFxGrabMode.LiveGrabPass,0,null,grassGlobals,activeCameraBindings?.LevelGrabView,null,terrainGrassFinalDepthView,terrainUniNoise?.View??activeCameraBindings?.NoiseView);
    }

    private bool RenderTerrainRuntime(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,int cam,string rainWorldRoot,float cx,float cy,int W,int H,RuntimeAtmosphereLayer atm,byte[] pal)
    {
        if(state?.Objects==null)return false;RainWorldTerrainRuntime.Ensure(doc);EnsureTerrainIllustrations(rainWorldRoot);bool any=false;var rs=state.Room;TextureView terrainPal=TerrainPaletteFor(rs,cam,rainWorldRoot),sunView=TerrainSunlightFor(doc);
        // Foreground stain first, then Sand surface/rubble/blackspots/lower surface, mirroring TerrainCurve.AddToContainer.
        foreach(var c in RainWorldTerrainRuntime.Curves)any|=DrawTerrainStain(cl,doc,c,cx,cy,W,H,rs,atm,terrainPal);
        foreach(var c in RainWorldTerrainRuntime.Curves){any|=DrawTerrainCurveSurface(cl,doc,state,c,cx,cy,W,H,rs,atm,terrainPal,sunView,false);any|=DrawTerrainRubble(cl,c,state,cx,cy,W,H,pal,atm);}
        // BlackSpot is one CosmeticSprite. TerrainCurve.AddToContainer moves that same sprite into
        // the curve's internal Sand container; multiple curves do not duplicate it.
        var blackSpots=IntegratedDevToolsRuntime.GetObjects("BlackSpot");
        for(int i=0;i<blackSpots.Count;i++){var o=blackSpots[i];if(PreviewObjectVisible(o))any|=DrawBlackSpot(cl,o,cx,cy,W,H,atm);}
        foreach(var c in RainWorldTerrainRuntime.Curves)any|=DrawTerrainCurveSurface(cl,doc,state,c,cx,cy,W,H,rs,atm,terrainPal,sunView,true);
        any|=DrawTerrainGrass(cl,doc,state,atm,cam,cx,cy,W,H,terrainPal);
        if(any)RuntimeObjectLog.WriteOnce("RENDER","Terrain","TerrainManager/TerrainCurve","SlopedTerrainSurface/Stain + BlackSpot/Rubble/GrassColor","0.3.324 Watcher Terrain runtime: TerrainManager collision/coverage + live TerrainCurve/LocalTerrain _SlopedTerrainMask; SlopedTerrainSurface/Stain and placed terrain now feed shared room consumers; GrassColor retains ShadowCaster owner-id + DynamicLevelGrass depth confirmation");return any;
    }
}
