using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Runtime dispatcher for PlacedObject classes which are actually drawable in Rain World.
// Important: the editor manifest describes serialization/DevTools representation. This class
// is the separate Room.Loaded -> runtime -> IDrawable layer. A type is never considered
// runtime-complete merely because it exists in VanillaPlacedObjectManifest.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer : IDisposable
{
    private static readonly HashSet<string> FreezeableObjectTypes=new(StringComparer.OrdinalIgnoreCase)
    {
        "AdjustableFan","HugeTurbine","FloatingDebris","GooDrips","EnergySwirl","BlinkingFlower","FlameJet",
        "PomegranateVine","LobeTree","SKLightningRod","UrbanLifePath","TerrainGrassPatch",
        "LightningMachine","InsectGroup","LanternOnStick","ScavengerOutpost",
        "Vine","HarmfulSteam","MudPit","MSArteryPush",
        "VoidSpawnEgg","NeuronSpawner","SpinToy","BallToy","SoftToy","WeirdToy","ARZapper","ARZapperOmni","ARZapperHorizontal","ARZapperVertical","DaemonEye","DaemonCrown","DaemonClaw",
        "FluxWaterfall","FluxDrain","Geyser","WaterCurrent"
    };

    // These adapters are spatially local: their drawables are bounded by Pos plus Radius/handles.
    // In a 10-20 camera room, drawing the same local object into every camera was pure waste. Keep
    // global/background/room-wide systems OUT of this set; culling is deliberately conservative.
    private static readonly HashSet<string> SpatiallyLocalVisualTypes=new(StringComparer.OrdinalIgnoreCase)
    {
        "CustomDecal","LightSource","LightBeam","LightFixture","SteamPipe","WallSteamer","Rainbow","RainbowNoFade",
        "AdjustableFan","HugeTurbine","FloatingDebris","GooDrips","PomegranateVine","LobeTree","PlateTree","RotPlateTree",
        "DandelionPatch","LanternOnStick"
    };

    private static bool DefinitelyOutsideCamera(IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int width,int height,float padding=384f)
    {
        if(o==null||!SpatiallyLocalVisualTypes.Contains(o.Type))return false;
        float ex=Math.Max(48f,Math.Abs(o.Radius)),ey=ex;
        // LightFixture has no authored radius/handle describing the light it spawns. Several vanilla
        // fixture variants are much larger than the generic 384 px cull margin (ZapCoilLight reaches
        // 2000 px, DeepProcessing ~880 px, GlowWeed 500 px). Culling only from the tiny DevTools
        // representation made a valid fixture disappear when its origin was just outside a camera even
        // though its light still covered that camera. Include the runtime light envelope in the bounds.
        if(o.Type.Equals("LightFixture",StringComparison.OrdinalIgnoreCase))
        {
            string fixture=FieldString(o,"type","RedLight");
            int seed=Math.Clamp((int)MathF.Round(FieldFloat(o,"randomSeed",0f)),0,100);
            float fixtureExtent=fixture.Equals("ZapCoilLight",StringComparison.OrdinalIgnoreCase)?Lerp(100f,2000f,seed/100f):
                fixture.Equals("DeepProcessing",StringComparison.OrdinalIgnoreCase)?Lerp(80f,800f,seed/100f)*1.1f:
                fixture.Equals("GlowWeedLight",StringComparison.OrdinalIgnoreCase)?(seed/100f)*500f:
                fixture.Equals("HolyFire",StringComparison.OrdinalIgnoreCase)?450f:
                fixture.Equals("SlimeMoldLight",StringComparison.OrdinalIgnoreCase)?Math.Min(320f,seed*2f+100f):100f;
            ex=Math.Max(ex,fixtureExtent);ey=Math.Max(ey,fixtureExtent);
        }
        if(float.IsFinite(o.Handle.X)&&float.IsFinite(o.Handle.Y))
        {
            ex=Math.Max(ex,Math.Abs(o.Handle.X));ey=Math.Max(ey,Math.Abs(o.Handle.Y));
        }
        if(o.Handles!=null)
        {
            for(int i=0;i<o.Handles.Length;i++)
            {
                Vector2 h=o.Handles[i];if(!float.IsFinite(h.X)||!float.IsFinite(h.Y))continue;
                ex=Math.Max(ex,Math.Abs(h.X));ey=Math.Max(ey,Math.Abs(h.Y));
            }
        }
        ex+=padding;ey+=padding;
        float right=camX+Math.Max(1,width),top=camY+Math.Max(1,height);
        return o.Pos.X+ex<camX||o.Pos.X-ex>right||o.Pos.Y+ey<camY||o.Pos.Y-ey>top;
    }

    // Alt-isolate is an editor gizmo aid only. Never hide or suppress the actual Rain World
    // object/runtime visuals: the user still needs the complete room to judge the isolated gizmo.
    // Keep the property for source compatibility with older call sites, but visibility is unconditional.
    public static IntegratedDevToolsState.ObjectInstance PreviewIsolatedObject { get; set; }
    public static bool PreviewObjectVisible(IntegratedDevToolsState.ObjectInstance o)=>o!=null;
    public static bool CanFreezeObject(string type)=>!string.IsNullOrWhiteSpace(type)&&(FreezeableObjectTypes.Contains(type)||ConsumableTypes.Contains(type));
    public static bool IsObjectFrozen(IntegratedDevToolsState.ObjectInstance o)=>o?.TransientFloats!=null&&o.TransientFloats.TryGetValue("__rve_freeze",out float f)&&f>.5f;
    public static void SetObjectFrozen(IntegratedDevToolsState.ObjectInstance o,bool frozen,RuntimeAtmosphereLayer atmosphere)
    {
        if(o==null||!CanFreezeObject(o.Type))return;
        float world=(float)(atmosphere?.RuntimeTime??0),shaderWorld=(float)(atmosphere?.ShaderRainTime??atmosphere?.RuntimeTime??0);
        if(frozen)
        {
            if(IsObjectFrozen(o))return;
            float off=o.TransientFloats.TryGetValue("__rve_pause_offset",out float ro)?ro:0f;
            float soff=o.TransientFloats.TryGetValue("__rve_shader_pause_offset",out float so)?so:0f;
            o.TransientFloats["__rve_freeze_runtime"]=world-off;o.TransientFloats["__rve_freeze_shader"]=shaderWorld-so;
            o.TransientFloats["__rve_freeze_world"]=world;o.TransientFloats["__rve_freeze_shader_world"]=shaderWorld;o.TransientFloats["__rve_freeze"]=1f;
        }
        else if(IsObjectFrozen(o))
        {
            float fw=o.TransientFloats.TryGetValue("__rve_freeze_world",out float x)?x:world,fsw=o.TransientFloats.TryGetValue("__rve_freeze_shader_world",out float y)?y:shaderWorld;
            float off=o.TransientFloats.TryGetValue("__rve_pause_offset",out float ro)?ro:0f,soff=o.TransientFloats.TryGetValue("__rve_shader_pause_offset",out float so)?so:0f;
            o.TransientFloats["__rve_pause_offset"]=off+Math.Max(0f,world-fw);o.TransientFloats["__rve_shader_pause_offset"]=soff+Math.Max(0f,shaderWorld-fsw);
            o.TransientFloats.Remove("__rve_freeze");o.TransientFloats.Remove("__rve_freeze_runtime");o.TransientFloats.Remove("__rve_freeze_shader");o.TransientFloats.Remove("__rve_freeze_world");o.TransientFloats.Remove("__rve_freeze_shader_world");
        }
    }
    private static double ObjectRuntimeTime(IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atmosphere)
    {
        if(IsObjectFrozen(o)&&o.TransientFloats.TryGetValue("__rve_freeze_runtime",out float t))return t;
        float off=o?.TransientFloats!=null&&o.TransientFloats.TryGetValue("__rve_pause_offset",out float ro)?ro:0f;return (atmosphere?.RuntimeTime??0)-off;
    }
    private static float ObjectShaderTime(IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atmosphere)
    {
        if(IsObjectFrozen(o)&&o.TransientFloats.TryGetValue("__rve_freeze_shader",out float t))return t;
        float off=o?.TransientFloats!=null&&o.TransientFloats.TryGetValue("__rve_shader_pause_offset",out float so)?so:0f;return (float)(atmosphere?.ShaderRainTime??atmosphere?.RuntimeTime??0)-off;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public Vector2 Position;
        public Vector2 SpriteUV;
        public Vector2 ScreenUV;
        public Vertex(float x,float y,float u,float v,float su,float sv){Position=new(x,y);SpriteUV=new(u,v);ScreenUV=new(su,sv);}
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorVertex
    {
        public Vector2 Position;
        public Vector4 Color;
        public ColorVertex(Vector2 p,Vector4 c){Position=p;Color=c;}
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TexVertex
    {
        public Vector2 Position;
        public Vector2 UV;
        public Vector4 Color;
        public TexVertex(Vector2 p,Vector2 uv,Vector4 c){Position=p;UV=uv;Color=c;}
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FairyDepthVertex
    {
        public Vector2 Position;
        public Vector2 UV;
        public Vector2 LevelUV;
        public Vector2 GrabUV;
        public Vector4 Color;
        public FairyDepthVertex(Vector2 p,Vector2 uv,Vector2 luv,Vector2 guv,Vector4 c){Position=p;UV=uv;LevelUV=luv;GrabUV=guv;Color=c;}
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SteamVertex
    {
        public Vector2 Position;
        public Vector2 UV;
        public Vector2 ScreenUV;
        public Vector4 Color;
        public SteamVertex(Vector2 p,Vector2 uv,Vector2 suv,Vector4 c){Position=p;UV=uv;ScreenUV=suv;Color=c;}
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DecalVertex
    {
        public Vector2 Position;
        public Vector2 UV;
        public Vector2 ScreenUV;
        public Vector4 Color;
        public DecalVertex(Vector2 p,Vector2 uv,Vector2 suv,Vector4 c){Position=p;UV=uv;ScreenUV=suv;Color=c;}
    }

    [ComImport, Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob { [PreserveSig] IntPtr GetBufferPointer(); [PreserveSig] UIntPtr GetBufferSize(); }
    [DllImport("d3dcompiler_47.dll", CallingConvention=CallingConvention.StdCall)]
    private static extern int D3DCompile(IntPtr pSrcData, UIntPtr SrcDataSize,[MarshalAs(UnmanagedType.LPStr)]string pSourceName,IntPtr pDefines,IntPtr pInclude,[MarshalAs(UnmanagedType.LPStr)]string pEntrypoint,[MarshalAs(UnmanagedType.LPStr)]string pTarget,uint Flags1,uint Flags2,out IntPtr ppCode,out IntPtr ppErrorMsgs);

    // Direct standalone D3D11 port of the core Futile/LightSource + Futile/FlatLight fragment
    // equations used by Rain World 1.11.8. Optional global systems (Ripple/BrainMold/Snow and
    // Watcher sloped-terrain mask) stay neutral unless their runtime textures are available;
    // the actual PlacedObject.LightSourceData, CircularSprite geometry, depth/shadow math,
    // palette colors, alpha, blink and FlatLight branch are preserved here.
    private const string LightHlsl=@"
cbuffer ObjGlobals:register(b0)
{
    float4 _ObjColor;    // xyz exact normalized LightSource.color, w final sprite alpha
    float4 _ObjMeta;     // x retained ColorType id; y flat; z exact LightSource.colorAlpha; w sample authored _MainTex
    float4 _CenterUV;    // xy level/screen center UV
    float4 _ScreenInfo;  // width,height,1/w,1/h
};
Texture2D _LevelTex:register(t0);
Texture2D _GrabTexture:register(t1);
Texture2D _PalTex:register(t2);
Texture2D _SlopedTerrainMask:register(t3);
Texture2D _MainTex:register(t4);
SamplerState _Point:register(s0);
SamplerState _Linear:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;return o;}
float4 Grab(float2 uv){return _GrabTexture.Sample(_Linear,uv);}
float4 Pal(int x,int y)
{
    return _PalTex.Sample(_Point,float2((x+0.5)/32.0,(y+0.5)/8.0));
}
float3 NormalizeLightColor(float3 c,out float colorAlpha)
{
    colorAlpha=max(c.r,max(c.g,c.b));
    if(colorAlpha<=0.00001){colorAlpha=0;return float3(1,1,1);}
    return c/colorAlpha;
}
// Literal RoomCamera.PixelColorAtCoordinate() used by LightSource.Update when
// colorFromEnvironment=true.  The previous RVE code sampled the already-colored
// framebuffer, which is NOT what Rain World does.
float3 PixelColorAtCenter()
{
    float4 pixel=_LevelTex.Sample(_Point,_CenterUV.xy);
    if(all(abs(pixel.rgb-float3(1,1,1))<0.00001))return Pal(0,7).rgb;
    int num=(int)floor(pixel.r*255.0);
    float tt=0.0;
    if(num>90)num-=90; else tt=1.0;
    int py=(int)floor(num/30.0);
    int px=(num-1)%30;
    px=max(px,0); py=clamp(py,0,4);
    float3 a=lerp(Pal(px,py+3).rgb,Pal(px,py).rgb,tt);
    return lerp(a,Pal(1,7).rgb,px*(1.0-Pal(9,7).r)/30.0);
}
float3 ResolveColor(out float colorAlpha)
{
    // 0.3.72: resolve every ColorType on the CPU exactly where Rain World does it.
    // Environment comes from RoomCamera.PixelColorAtCoordinate(); EffectColor1/2 from
    // LightSource.ApplyPalette(); all modes then pass through LightSource.color.
    colorAlpha=_ObjMeta.z;
    return _ObjColor.xyz;
}
float EncodedRedByte(float a){return round(saturate(a)*255.0);}
float DepthFromRedByte(float redByte)
{
    // Futile/LightSource.shader: fmod(round(texcol.x*255)-1,30)/30.
    // Do NOT collapse the three palette/layer bands before the modulo: each visible pixel
    // retains its authored depth within the 0..29 depth stack.
    return fmod(redByte-1.0,30.0)/30.0;
}
float4 TerrainInfoAt(float2 levelTc,float2 baseTc,float2 baseSuv)
{
    // _TerrainMask.cginc TerrainAtLevelPos. This LightSource port already works in the
    // direct camera surface, so preserve its local level->screen delta and sample the
    // render-target mask with D3D Y orientation.
    float2 scr=baseSuv+(levelTc-baseTc);
    float4 t=_SlopedTerrainMask.Sample(_Point,float2(scr.x,1-scr.y));
    t.r=2-t.r*3;return t;
}
int PaletteLayerFromRedByte(float redByte,float green)
{
    int rb=(int)redByte;
    int paletteColor=(rb%90)/30;
    if(green>=16.0/255.0)paletteColor=3;
    return paletteColor;
}
float4 PSMain(VO i):SV_Target
{
    float2 dUV=i.uv-float2(.5,.5);
    if(dot(dUV,dUV)>.250001)discard; // CircularSprite, exact radius boundary
    float colorAlpha=1.0;
    float3 outColor=ResolveColor(colorAlpha);
    float strength=saturate(_ObjColor.w)*colorAlpha;
    float centerDist=saturate(distance(i.uv,float2(.5,.5))*.0+distance(i.uv,float2(.5,.5)));
    if(_ObjMeta.y>.5)
    {
        float cd=saturate(distance(i.uv,float2(.5,.5))*2.0);
        float c=pow(pow(max(0,1-pow(cd,2.0)),3.5),1.0);
        return float4(outColor,c*strength);
    }

    // The Drizzle camera bitmap is the encoded Rain World LevelTex. Sample it at
    // texel centers so layer/depth decoding cannot bleed between adjacent encoded pixels.
    float2 textCoord=floor(i.suv*_ScreenInfo.xy)/_ScreenInfo.xy + 0.5*_ScreenInfo.zw;
    textCoord=clamp(textCoord,0.5*_ScreenInfo.zw,1.0-0.5*_ScreenInfo.zw);
    float4 texcol=_LevelTex.Sample(_Point,textCoord);
    float redByte=EncodedRedByte(texcol.x);
    int paletteColor=PaletteLayerFromRedByte(redByte,texcol.y);
    float dist=DepthFromRedByte(redByte);
    if(all(abs(texcol.rgb-float3(1,1,1))<0.00001))dist=1.0;
    bool onTerrain=false;
    float4 terrainInfo=TerrainInfoAt(textCoord,textCoord,i.suv);
    if(terrainInfo.r<dist){dist=terrainInfo.r;paletteColor=0;onTerrain=true;if(terrainInfo.b>.5)discard;}

    float2 dir=normalize(i.uv-float2(.5,.5)+float2(1e-7,0));
    centerDist=clamp(distance(i.uv,float2(.5,.5)),0,.5);
    float2 shadowPos=textCoord-dir*pow(centerDist,1.25)*pow(dist,2.0)*.3;
    float2 highLightPos=textCoord-dir*.003*pow(centerDist*2.0,.25);
    float2 oldShadowPos=i.suv-dir*pow(centerDist,1.25)*pow(dist,1.5)*.3;

    float4 shadowSample=_LevelTex.Sample(_Point,shadowPos);
    float shadowDist=DepthFromRedByte(EncodedRedByte(shadowSample.x));
    if(all(abs(shadowSample.rgb-float3(1,1,1))<0.00001))shadowDist=1.0;
    shadowDist=min(shadowDist,TerrainInfoAt(shadowPos,textCoord,i.suv).r);
    float4 highlightSample=_LevelTex.Sample(_Point,highLightPos);
    float highLightDist=DepthFromRedByte(EncodedRedByte(highlightSample.x));
    if(all(abs(highlightSample.rgb-float3(1,1,1))<0.00001))highLightDist=1.0;
    highLightDist=min(highLightDist,TerrainInfoAt(highLightPos,textCoord,i.suv).r);

    // Creature/object mask from the pre-light framebuffer, exactly the condition used by LightSource.shader.
    if(dist>5.0/30.0)
    {
        float4 g=Grab(i.suv);
        if(g.x>1.0/255.0 || g.y!=0.0 || g.z!=0.0)return float4(0,0,0,0);
    }
    if(shadowDist>5.0/30.0)
    {
        float4 g=Grab(oldShadowPos);
        if(g.x>1.0/255.0 || g.y!=0.0 || g.z!=0.0)shadowDist=6.0/30.0;
    }

    float shadow=dist-shadowDist-(paletteColor==1?0:2.0/30.0);
    shadow=pow(saturate(shadow),lerp(1.0-dist,.5,.5));
    float highLight=0;
    if(highLightDist>dist+.05)highLight=sin(centerDist*3.14159265*2.0);
    if(paletteColor==0)
    {
        float2 sd2Pos=textCoord-dir*.01*centerDist;
        float4 sd2Sample=_LevelTex.Sample(_Point,sd2Pos);
        float sd2=DepthFromRedByte(EncodedRedByte(sd2Sample.x));
        if(all(abs(sd2Sample.rgb-float3(1,1,1))<0.00001))sd2=1.0;
        sd2=min(sd2,TerrainInfoAt(sd2Pos,textCoord,i.suv).r+1.0/30.0);
        if(sd2<dist && sd2>dist-.1 && !onTerrain)shadow=lerp(shadow,1,pow(centerDist*2.0,2.5-4.0*centerDist));
    }
    float dep=dist;
    if(dist<.2 && onTerrain)dist=1.0-dist/.2;
    else if(dist<.2)dist=pow(1.0-dist*5.0,.35);
    else dist=saturate((dist-.2)*1.3);
    dist=1.0-dist;
    dist*=pow(pow(max(0,1-pow(centerDist*2.0,2.0)),3.5),lerp(.5,3.5,dep));
    dist=saturate(lerp(dist,0,shadow)-shadow*.3);
    if(paletteColor==0)dist*=.8;
    else if(paletteColor==2)dist=pow(max(dist,0),.8);
    else if(paletteColor==3){dist*=.2;highLight=0;}
    if(onTerrain)dist*=.8;
    // LightSource.shader: the authored Futile element modulates the final depth falloff.
    // Ordinary LightSource uses Futile_White (1.0); Redlight.RedlightLight uses LightMask0.
    if(_ObjMeta.w>.5)dist*=_MainTex.Sample(_Linear,i.uv).x;
    return float4(outColor,dist*strength*(.65+highLight*.35));
}";

    // Literal core of Futile/LightBeam.shader. The live room-global _SlopedTerrainMask is now
    // merged into the encoded depth gate exactly where _TerrainMask.cginc does it; snow/ripple
    // remain separate systems. Mesh, UV falloff, color normalization, alpha/depth bands and blink
    // are copied from LightBeam.cs + LightBeam.shader.
    private const string BeamHlsl=@"
cbuffer BeamGlobals:register(b0)
{
    float4 _BeamColor;   // xyz normalized LightBeam.color, w DrawSprites alpha
    float4 _ScreenInfo;  // width,height,1/w,1/h
};
Texture2D _LevelTex:register(t0);
Texture2D _GrabTexture:register(t1);
Texture2D _SlopedTerrainMask:register(t2);
SamplerState _Point:register(s0);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;return o;}
float4 PSMain(VO i):SV_Target
{
    float2 textCoord=floor(i.suv*_ScreenInfo.xy)/_ScreenInfo.xy;
    textCoord=clamp(textCoord,0.0,1.0-_ScreenInfo.zw);
    float alpha=i.uv.y*sin(i.uv.x*3.14);
    float4 levCol=_LevelTex.Sample(_Point,textCoord);
    float dp=((int)(levCol.x*254.0)%30)/30.0;
    if(all(abs(levCol.rgb-float3(1,1,1))<0.00001))dp=1.0;
    float terrainDp=2-_SlopedTerrainMask.Sample(_Point,float2(i.suv.x,1-i.suv.y)).r*3;
    dp=min(dp,terrainDp);
    if(dp>6.0/30.0)
    {
        float4 grabColor=_GrabTexture.Sample(_Point,i.suv);
        if(grabColor.x>1.0/255.0 || grabColor.y!=0.0 || grabColor.z!=0.0)dp=6.0/30.0;
    }
    int tp=(int)floor(_BeamColor.w*3.0);
    if(tp==1)alpha*=saturate((dp-0.2)*10.0);
    else if(tp==2)alpha*=saturate((dp-0.5)*20.0);
    alpha*=(_BeamColor.w*3.0-tp);
    return float4(_BeamColor.xyz,alpha);
}";

    // Rainbow.cs + Futile/Rainbow.shader runtime port. DevTools' RainbowRepresentation
    // explicitly creates the runtime object and sets alwaysShow=true, so editor preview must
    // render it regardless of per-cycle spawn chance. The Unity Resources atlas is not
    // exposed to this standalone process; the shader's vertical spectrum lookup is reproduced
    // analytically while the authored ring/thickness/fades/depth gate are preserved.
    private const string RainbowHlsl=@"
cbuffer RainbowGlobals:register(b0)
{
    float4 _CornerFades;
    float4 _RainbowMeta;
    float4 _ScreenInfo;
};
Texture2D _LevelTex:register(t0);
Texture2D _GrabTexture:register(t1);
SamplerState _Point:register(s0);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;return o;}
float hash21(float2 p){p=frac(p*float2(123.34,456.21));p+=dot(p,p+45.32);return frac(p.x*p.y);}
float3 spectrum(float t)
{
    t=saturate(t);
    float3 c=saturate(abs(frac(t+float3(0.0,0.6666667,0.3333333))*6.0-3.0)-1.0);
    return saturate(c*c*(3.0-2.0*c));
}
float cornerFade(float2 uv)
{
    float bottom=lerp(_CornerFades.z,_CornerFades.w,uv.x);
    float top=lerp(_CornerFades.y,_CornerFades.x,uv.x);
    return lerp(bottom,top,uv.y);
}
float4 PSMain(VO i):SV_Target
{
    float dst=distance(i.uv,float2(.5,.5))*2.0;
    float thick=saturate(_RainbowMeta.x);
    if(dst>1.0 || dst<thick)discard;
    float d=saturate((dst-thick)/max(0.0001,1.0-thick));
    float2 tc=floor(i.suv*_ScreenInfo.xy)/_ScreenInfo.xy;
    tc=clamp(tc,0.0,1.0-_ScreenInfo.zw);
    float n1=hash21(floor(tc*float2(42000,12000)+_RainbowMeta.y*float2(0,37)));
    float n2=hash21(floor(tc*float2(5600,2400)+_RainbowMeta.y*float2(0,11)));
    float n=.5+.5*sin((n1*3.0+n2)*6.2831853*2.5);
    n=frac(n*3.0); n=.5+.5*n;
    n*=saturate(sin(d*3.14159265)*1.5);
    float4 lev=_LevelTex.Sample(_Point,tc);
    float dp=((int)(lev.x*254.0)%30)/30.0;
    if(all(abs(lev.rgb-float3(1,1,1))<0.00001))dp=1.0;
    float a=n*max(0.0,(dp-.2)*1.5)*cornerFade(i.uv)*_RainbowMeta.z;
    return float4(spectrum(d),a);
}";

    private const string ShapeHlsl=@"
struct VI{float2 p:POSITION;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.c=v.c;return o;}
float4 PSMain(VO i):SV_Target{return i.c;}";

    private const string TextureHlsl=@"
Texture2D _Tex:register(t0);
SamplerState _Sampler:register(s0);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.c=v.c;return o;}
float4 PSMain(VO i):SV_Target{return _Tex.Sample(_Sampler,i.uv)*i.c;}";

    // Literal Futile/CustomDepth behavior used by FairyParticle when depth > 0.
    // Rain World's shader maps framebuffer screen coords through _spriteRect because its
    // framebuffer differs from LevelTex. RVE already draws directly in the exact Drizzle camera
    // surface, so ScreenUV is the equivalent LevelTex coordinate (same adaptation as CustomDecal).
    // RippleClip is neutral because the standalone editor has no Watcher ripple plane.
    private const string FairyDepthHlsl=@"
Texture2D _MainTex:register(t0);
Texture2D _LevelTex:register(t1);
Texture2D _GrabTexture:register(t2);
SamplerState _Point:register(s0);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 luv:TEXCOORD1;float2 guv:TEXCOORD2;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 luv:TEXCOORD1;float2 guv:TEXCOORD2;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.luv=v.luv;o.guv=v.guv;o.c=v.c;return o;}
float4 PSMain(VO i):SV_Target
{
    uint W,H;_LevelTex.GetDimensions(W,H);
    float2 size=max(float2((float)W,(float)H),float2(1.0,1.0));
    float2 tc=(floor(saturate(i.luv)*size)+.5)/size;
    tc=clamp(tc,.5/size,1-.5/size);
    float4 lev=_LevelTex.Sample(_Point,tc);
    float dpth=1.0-i.c.a;
    int raw=(int)round(lev.r*255.0)-1;
    float terrainDpth=(raw%30)/30.0;
    if(all(abs(lev.rgb-float3(1,1,1))<0.00001))terrainDpth=1.0;
    if(terrainDpth>6.0/30.0)
    {
        float4 g=_GrabTexture.Sample(_Point,saturate(i.guv));
        if(g.r>1.0/255.0||g.g!=0.0||g.b!=0.0)terrainDpth=6.0/30.0;
    }
    if(dpth>terrainDpth)discard;
    // CustomDepth intentionally ignores MainTex RGB and vertex alpha in the final color;
    // sprite alpha is the depth key, and texture alpha defines visible coverage.
    return float4(i.c.rgb,_MainTex.Sample(_Point,i.uv).a);
}";


    // Direct source-port of Rain World 1.11.8 Futile/Decal.shader + CustomDecal.cs.
    // Vertex color channels are exactly CustomDecal.UpdateVerts():
    //   r=fromDepth, g=toDepth, b=noise-distorted erosion, a=noise-distorted alpha.
    // DynamicLevelClip/RippleClip/UrbanLife are neutral unless their separate global systems are
    // present in the standalone editor; the decal texture, grid deformation, depth gating,
    // palette/shadow/fog, wet-terrain displacement and alpha/erosion equations are preserved.
    private const string DecalHlsl=@"
cbuffer DecalGlobals:register(b0)
{
    float4 _SpriteRect;
    float4 _ScreenInfo;      // width,height,1/w,1/h
    float4 _LightDirPixel;   // xy light dir, zw pixel size
    float4 _Env0;            // x RAIN, y light, z fogAmount, w waterLevel
    float4 _Env1;            // x WetTerrain, y cloudsSpeed
};
Texture2D _MainTex:register(t0);
Texture2D _LevelTex:register(t1);
Texture2D _GrabTexture:register(t2);
Texture2D _NoiseTex:register(t3);
Texture2D _NoiseTex2:register(t4);
Texture2D _PalTex:register(t5);
SamplerState _Point:register(s0);
SamplerState _Linear:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;o.c=v.c;return o;}
float3 Multiply(float3 a,float3 b){return a*b;}
float3 Screen(float3 a,float3 b){return 1.0-(1.0-a)*(1.0-b);}
float4 Pal(int x,int y){return _PalTex.Sample(_Point,float2((x+.5)/32.0,(y+.5)/8.0));}
float4 FixEdgeShadowStretch(float2 sp)
{
    sp.y=1-sp.y;
    return float4(saturate(sp/0.3),saturate(sp/0.1));
}
float4 PSMain(VO i):SV_Target
{
    // RoomCamera's Futile/Decal shader first converts framebuffer screen coordinates through
    // _spriteRect because the game framebuffer (1024..1366 x 768) is NOT the 1400x800
    // LevelGraphic.  RVE renders this pass directly into the encoded Drizzle camera surface,
    // which is already the LevelGraphic itself.  Re-applying _spriteRect here shifts the lookup
    // by a different texel than the decal is actually covering and makes From/To Depth select
    // the wrong geometry.  In this standalone pass the mathematically equivalent mapping is a
    // 1:1 screen->LevelTex lookup at the exact texel centre.
    float2 textCoord=floor(i.suv*_ScreenInfo.xy)/_ScreenInfo.xy + 0.5*_ScreenInfo.zw;
    textCoord=clamp(textCoord,0.5*_ScreenInfo.zw,1.0-0.5*_ScreenInfo.zw);

    float ugh=fmod(fmod(round(_MainTex.Sample(_Point,textCoord).r*255.0),90.0)-1.0,30.0)/300.0;
    float displace=_NoiseTex.Sample(_Linear,float2(textCoord.x*1.5-ugh+_Env0.x*.01,textCoord.y*.25-ugh+_Env0.x*.05)).r;
    displace=saturate((sin((displace+textCoord.x+textCoord.y+_Env0.x*.1)*3.0*3.14159265)-.95)*20.0);
    if(_Env1.x<.5 || 1-i.suv.y>_Env0.w)displace=0;

    float4 texcol=_LevelTex.Sample(_Point,float2(textCoord.x,textCoord.y+displace*.001));
    if(all(abs(texcol.rgb-float3(1,1,1))<0.00001))discard;
    int red=(int)round(texcol.r*255.0);
    float shadow=_NoiseTex.Sample(_Linear,float2(textCoord.x*.5+_Env0.x*.1*_Env1.y-.003*fmod(red,30.0),1-textCoord.y*.5+_Env0.x*.2*_Env1.y-.003*fmod(red,30.0))).r;
    shadow=.5+sin(fmod(shadow+_Env0.x*.1*_Env1.y-textCoord.y,1.0)*6.2831853)*.5;
    shadow=saturate((shadow-.5)*6.0+.5-_Env0.y*4.0);
    if(red>90)red-=90; else shadow=1.0;
    int paletteColor=clamp((int)floor((red-1)/30.0),0,2);
    red=(int)fmod(red-1,30.0);
    if(red/30.0<i.c.r || red/30.0>i.c.g)discard;

    if(shadow!=1.0 && red>=5)
    {
        float4 sf=FixEdgeShadowStretch(i.suv);
        float2 gp=float2(i.suv.x-_LightDirPixel.x*_LightDirPixel.z*(red-5)*sf.x,i.suv.y+_LightDirPixel.y*_LightDirPixel.w*(red-5)*sf.y);
        gp=lerp(gp,((gp-float2(.5,.3))*(1+(red-5.0)/460.0))+float2(.5,.3),sf.zw);
        float4 gg=_GrabTexture.Sample(_Linear,gp);
        if(gg.r!=0 || gg.g!=0 || gg.b!=0)shadow=1.0;
    }

    float3 terrain=lerp(Pal(red,paletteColor+3).rgb,Pal(red,paletteColor).rgb,shadow);
    terrain=lerp(terrain,Pal(1,7).rgb,saturate(red*_Env0.z/30.0));
    if(red>=5)
    {
        float4 gg=_GrabTexture.Sample(_Point,i.suv);
        if(gg.r>1.0/255.0 || gg.g!=0 || gg.b!=0)discard;
    }

    float2 gp=i.uv-.5;
    gp*=lerp(1.0,1.5,red/30.0);
    gp+=.5;
    float h=textCoord.x;
    h=lerp(floor(h*700.0)/700.0,h,.5);
    gp.y+=pow(max(0,_NoiseTex2.Sample(_Linear,float2(h*4,textCoord.y*.01+red/100.0)).r-.5)*2.0,3.0-i.c.b)*.3*i.c.b;

    // CustomDecal.LoadFile() calls SafeWWWLoadTexture(..., clampWrapMode:true, crispPixels:true).
    // Mirror Unity's Point+Clamp here even when the shared Veldrid point sampler wraps:
    // clamp to texel centres so UV deformation cannot wrap the far edge back to the
    // beginning of the standalone decal PNG.
    uint decalW,decalH;
    _MainTex.GetDimensions(decalW,decalH);
    float2 decalHalfTexel=.5/float2(max(1u,decalW),max(1u,decalH));
    gp=clamp(gp,decalHalfTexel,1.0-decalHalfTexel);
    float4 myCol=_MainTex.Sample(_Point,gp);
    float3 lightCol=lerp(terrain,myCol.rgb,.5);
    lightCol=lerp(lightCol,Screen(terrain,myCol.rgb),(1-shadow)*(paletteColor == 2 ? 0.9 : 0.25));
    return float4(lerp(lightCol,Multiply(terrain,myCol.rgb),lerp(.2,.3,shadow)),myCol.a*lerp(1,.25+.25*i.c.a,shadow)*i.c.a);
}";

    // Direct source-port of Futile/Steam.shader used by Smoke.SteamSmoke.SteamParticle.
    // RippleClip is intentionally neutral in standalone preview; LevelTex depth/noise/grab tests are preserved.
    private const string SteamHlsl=@"
cbuffer SteamGlobals:register(b0){float4 _SteamMeta;float4 _ScreenInfo;};
Texture2D _LevelTex:register(t0);
Texture2D _GrabTexture:register(t1);
Texture2D _NoiseTex:register(t2);
SamplerState _Point:register(s0);
SamplerState _Linear:register(s1);
struct VI{float2 p:POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;};
struct VO{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 suv:TEXCOORD1;float4 c:COLOR0;};
VO VSMain(VI v){VO o;o.p=float4(v.p,0,1);o.uv=v.uv;o.suv=v.suv;o.c=v.c;return o;}
float4 PSMain(VO i):SV_Target
{
    float2 tc=floor(i.suv*_ScreenInfo.xy)/_ScreenInfo.xy;
    tc=clamp(tc,0.0,1.0-_ScreenInfo.zw);
    float dist=saturate(1.0-distance(i.uv,float2(.5,.5))*2.0)*pow(saturate(i.c.w),.5);
    float4 texcol=_LevelTex.Sample(_Point,tc);
    float dp=fmod(round(texcol.x*255.0),30.0)/30.0;
    if(dp>6.0/30.0){float4 g=_GrabTexture.Sample(_Point,i.suv);if(g.x>1.0/255.0||g.y!=0.0||g.z!=0.0)dp=6.0/30.0;}
    dp=lerp(dp,1.0,pow(saturate(i.c.w),4.0));
    if(all(abs(texcol.rgb-float3(1,1,1))<0.00001))dp=1.0;
    float h=(sin((dp+18.5*_SteamMeta.x+_NoiseTex.Sample(_Linear,float2(tc.x*8.2,_SteamMeta.x*-5.4+tc.y*4.2)).x*3.0)*6.2831853)*.5)+.5;
    h=lerp(h*dist,lerp(h,1.0,.8),dist);
    h*=i.c.w;
    h*=lerp(dp,1.0,pow(max(h,0.0001),50.0*(1.0-dist)));
    if(h<.35)discard;
    texcol=_LevelTex.Sample(_Point,clamp(tc+float2(0,(h-.5)/10.0),0.0,1.0));
    dp=fmod(round(texcol.x*255.0),30.0)/30.0;
    if(dp>6.0/30.0){float2 d=normalize(i.uv-float2(.5,.5));float4 g=_GrabTexture.Sample(_Point,clamp(i.suv+d*h/400.0,0.0,1.0));if(g.x>1.0/255.0||g.y!=0.0||g.z!=0.0)dp=6.0/30.0;}
    dp=.5+.5*dp;
    return float4(i.c.rgb*dp,1.0);
}";

    private readonly GraphicsDevice gd;
    private readonly ResourceFactory f;
    private readonly Shader lightVs,lightPs;
    private readonly ResourceLayout lightLayout;
    private readonly Pipeline lightPipe;
    private const int LightDrawSlots=1024;
    private const int SpriteDrawSlots=4096;
    private const int FairyDepthDrawSlots=1024;
    private const int ShapeVertexCapacity=262144;
    private const int ShapeIndexCapacity=524288;
    private readonly DeviceBuffer vb,ib;
    private readonly DeviceBuffer[] lightGlobalsRing=new DeviceBuffer[LightDrawSlots];
    private readonly Shader beamVs,beamPs;
    private readonly ResourceLayout beamLayout;
    private readonly Pipeline beamPipe;
    private readonly DeviceBuffer beamVb,beamIb,beamGlobals;
    private readonly Shader rainbowVs,rainbowPs;
    private readonly ResourceLayout rainbowLayout;
    private readonly Pipeline rainbowPipe;
    private readonly DeviceBuffer rainbowVb,rainbowIb,rainbowGlobals;
    private readonly Shader shapeVs,shapePs;
    private readonly Pipeline shapePipe;
    private readonly DeviceBuffer shapeVb,shapeIb;
    private readonly ColorVertex[] solidQuadVertexScratch=new ColorVertex[4];
    private readonly ushort[] solidQuadIndexScratch=new ushort[]{0,1,2,0,2,3};
    private readonly Shader texVs,texPs;
    private readonly ResourceLayout texLayout;
    private readonly Pipeline texPipe;
    private readonly DeviceBuffer texVb,texIb;
    private const int ExternalCompositeSlots=256;
    private readonly DeviceBuffer externalCompositeVb;
    private int externalCompositeDrawCursor;
    private readonly Dictionary<TextureView,ResourceSet> externalCompositeResourceSets=new();
    private readonly TexVertex[] texQuadScratch=new TexVertex[4];
    private readonly Shader fairyDepthVs,fairyDepthPs;
    private readonly ResourceLayout fairyDepthLayout;
    private readonly Pipeline fairyDepthPipe;
    private readonly DeviceBuffer fairyDepthVb,fairyDepthIb;
    private readonly FairyDepthVertex[] fairyDepthQuadScratch=new FairyDepthVertex[4];
    private readonly Shader decalVs,decalPs;
    private readonly ResourceLayout decalLayout;
    private readonly Pipeline decalPipe;
    private const int DecalVertexCapacity=65536;
    private const int DecalIndexCapacity=262144;
    private readonly DeviceBuffer decalVb,decalIb;
    // 0.3.445 hot-path scratch. These arrays are uploaded immediately and can be reused for the
    // next draw; keeping them persistent removes thousands of tiny GC allocations in rooms with
    // animated placed objects without changing topology, ordering or update cadence.
    private readonly Vertex[] lightQuadScratch=new Vertex[4];
    private readonly float[] lightGlobalsScratch=new float[16];
    private readonly Vector2[] objectQuadScratch=new Vector2[4];
    private readonly Dictionary<int,Vertex[]> beamVertexScratchByDiv=new();
    private readonly Dictionary<int,DecalVertex[]> decalVertexScratchByDiv=new();
    private readonly Dictionary<int,ushort[]> gridIndexScratchByDiv=new();
    private readonly float[] beamGlobalsScratch=new float[8];
    private readonly float[] decalGlobalsScratch=new float[20];
    private readonly float[] customDecalCornerScratch=new float[8];
    private static readonly string[] CustomDecalAlphaKeys={"vertices[0].alpha","vertices[1].alpha","vertices[2].alpha","vertices[3].alpha"};
    private static readonly string[] CustomDecalErosionKeys={"vertices[0].erosion","vertices[1].erosion","vertices[2].erosion","vertices[3].erosion"};
    private static readonly string[] ObjectHandleXKeys={"handles[0].x","handles[1].x","handles[2].x"};
    private static readonly string[] ObjectHandleYKeys={"handles[0].y","handles[1].y","handles[2].y"};
    private readonly Shader steamVs,steamPs;
    private readonly ResourceLayout steamLayout;
    private readonly Pipeline steamPipe;
    private readonly DeviceBuffer steamVb,steamIb,steamGlobals;
    private readonly SteamVertex[] steamVertexScratch=new SteamVertex[4];
    private readonly float[] steamGlobalsScratch=new float[8];
    private readonly Vertex[] rainbowVertexScratch=new Vertex[4];
    private readonly float[] rainbowGlobalsScratch=new float[12];
    private readonly float[] rainbowFadesScratch=new float[6];
    private sealed class CameraBindings : IDisposable
    {
        public Texture LevelTex, GrabTex, LevelGrabTex, PaletteTex;
        public TextureView LevelView, GrabView, LevelGrabView, PalView;
        public readonly ResourceSet[] LightSets=new ResourceSet[LightDrawSlots];
        public ResourceSet BeamSet,RainbowSet,SteamSet;
        public DeviceBuffer DecalGlobals;
        public readonly Dictionary<TextureView,ResourceSet> DecalSets=new();
        public readonly Dictionary<TextureView,ResourceSet> FairyDepthSets=new();
        public readonly ResourceSet[] CBFxPreSets=new ResourceSet[CBFxDrawSlots];
        public readonly ResourceSet[] CBFxNeutralSets=new ResourceSet[CBFxDrawSlots];
        public readonly ResourceSet[] CBFxLiveSets=new ResourceSet[CBFxDrawSlots];
        public TextureView NoiseView,Noise2View;
        public void Dispose()
        {
            foreach(var rs in LightSets)try{rs?.Dispose();}catch{}
            try{BeamSet?.Dispose();}catch{}try{RainbowSet?.Dispose();}catch{}try{SteamSet?.Dispose();}catch{}
            foreach(var rs in DecalSets.Values)try{rs?.Dispose();}catch{}
            foreach(var rs in FairyDepthSets.Values)try{rs?.Dispose();}catch{}
            foreach(var rs in CBFxPreSets)try{rs?.Dispose();}catch{}
            foreach(var rs in CBFxNeutralSets)try{rs?.Dispose();}catch{}
            foreach(var rs in CBFxLiveSets)try{rs?.Dispose();}catch{}
            try{DecalGlobals?.Dispose();}catch{}
            try{LevelView?.Dispose();}catch{}try{GrabView?.Dispose();}catch{}try{LevelGrabView?.Dispose();}catch{}try{PalView?.Dispose();}catch{}
        }
    }
    private readonly Dictionary<int,CameraBindings> cameraBindings=new();
    private readonly List<CameraBindings> retiredCameraBindings=new();
    private CameraBindings activeCameraBindings;
    private int activeCameraIndex=-1;
    private int lightDrawCursor,spriteDrawCursor,fairyDepthDrawCursor;
    private uint shapeVertexCursor,shapeIndexCursor,decalVertexCursor,decalIndexCursor;
    // Futile atlas resource sets must outlive the GPU command lists which reference them.
    // 0.3.76 created/disposed these every frame, which could hard-crash D3D11 when
    // LanternOnStick/HolyFire were the first atlas-backed runtime objects drawn.
    private readonly Dictionary<TextureView,ResourceSet> spriteResourceSets=new();
    private readonly RainWorldFutileAtlasCache atlasCache;
    private readonly RainWorldCustomDecalTextureCache decalCache;
    private string atlasRoot="";
    private int preparedAssetsRevision=int.MinValue;
    private string preparedAssetsRoot="";
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,SteamPipeRuntimeState> steamStates=new();
    private TextureView levelView,grabView,palView; // legacy aliases; no longer disposed/rebound per camera
    // Live GrabPass emulation: only shaders that declare GrabPass (e.g. GravityDisruptor) refresh
    // this snapshot at their actual container position. Shaders without GrabPass use LevelGrabView.
    private Texture activeOutputTexture;
    private Framebuffer activeOutputFramebuffer,activeSafeCopyFramebuffer;
    private readonly Texture neutralGrabTexture;
    private readonly TextureView neutralGrabView;
    private bool disposed;
    // Latest CPU LevelTex/palette mirror for RoomCamera.PixelColorAtCoordinate adapters (creatures/white camo).
    private byte[] lastLevelPixels,lastPaletteBytes;
    private int lastLevelW,lastLevelH;
    private float lastCamX,lastCamY;
    private string status="PlacedObject runtime initialized.";
    private readonly HashSet<string> warned=new(StringComparer.OrdinalIgnoreCase);
    private IntegratedDevToolsState visualObjectCacheState;
    private int visualObjectCacheRevision=int.MinValue,visualObjectCacheCount=-1;
    private readonly List<IntegratedDevToolsState.ObjectInstance> visualObjectCache=new();

    private IReadOnlyList<IntegratedDevToolsState.ObjectInstance> VisualObjects(IntegratedDevToolsState state)
    {
        if(state==null)return Array.Empty<IntegratedDevToolsState.ObjectInstance>();
        int count=state.Objects?.Count??0;
        if(!ReferenceEquals(visualObjectCacheState,state)||visualObjectCacheRevision!=state.Revision||visualObjectCacheCount!=count)
        {
            visualObjectCache.Clear();
            if(state.Objects!=null)for(int i=0;i<state.Objects.Count;i++)
            {
                var o=state.Objects[i];if(o==null||string.IsNullOrWhiteSpace(o.Type))continue;
                if(KindFor(o.Type)==RuntimeKind.Visual)visualObjectCache.Add(o);
            }
            visualObjectCacheState=state;visualObjectCacheRevision=state.Revision;visualObjectCacheCount=count;
        }
        return visualObjectCache;
    }

    private sealed class SteamParticleState
    {
        public Vector2 Pos,LastPos,Vel,Linger,LastLinger,Origin;
        public float Life=1f,LastLife=1f,LifeTime=100f,Rad=150f,Intensity=1f,Stretched,LastStretched,MoveDir,UpForce;
    }
    private sealed class SteamPipeRuntimeState
    {
        public readonly List<SteamParticleState> Particles=new();
        public double LastTime=-1,StepCarry;
        public int SteamCounter;
        public float Burst,TimeBurst=.25f;
        public uint Rng=1;
    }

    public string Status=>status;

    // Explicit classification is deliberate: every catalog entry must be either a standalone visual
    // runtime, a gameplay/session runtime, or a true non-drawable editor/logic marker. No silent RawData fallback.
    internal enum RuntimeKind { Visual, GameplayOrSession, LogicOnly }
    private static readonly HashSet<string> VisualTypes=new(StringComparer.OrdinalIgnoreCase)
    {
        "VoidSpawnEgg","ScavengerOutpost","ScavengerTreasury","NeuronSpawner","LightSource","LightFixture","SpotLight","LightBeam","CustomDecal","Rainbow","RainbowNoFade","FairyParticleSettings","DandelionPatch","LanternOnStick","InsectGroup","BlinkingFlower","SnowSource","LocalBlizzard","LightningMachine","SteamPipe","WallSteamer","CellDistortion","EnergySwirl","AdjustableFan","PomegranateVine","HugeTurbine","PlateTree","FloatingDebris","GooDrips","LobeTree","RotPlateTree","BrainMold","FlameJet","CoralStem","CoralStemWithNeurons","CoralNeuron","CoralCircuit","WallMycelia","ProjectedStars","SuperStructureFuses","DeepProcessing","GravityDisruptor","ZapCoil","SSLightRod","Corruption","CorruptionTube","CorruptionDarkness","StuckDaddy","PassiveCorruption","WarpPoint","CosmeticRipple","RippleSpawnEgg","RippleTree","RippleStalk","SpinningTopSpot","SpawnMigrationStream","DeadTokenStalk","BlueToken","GoldToken","GreenToken","WhiteToken","RedToken","DevToken","BlackSpot","LocalTerrain","TerrainGrassPatch","FluxWaterfall","FluxDrain","Geyser","WaterCurrent","SKLightningRod","OEsphere","AetherRainbow","WallLight","UrbanLife","UrbanLifePath","UrbanCandles","UrbanCandleHolder","KarmaFlowerPatch","Vine","HarmfulSteam","MudPit","MSArteryPush","KarmaShrine","PrinceBulb","SpinToy","BallToy","SoftToy","WeirdToy","ARZapperOmni","ARZapperVertical","ARZapperHorizontal","DaemonClaw","DaemonEye","DaemonCrown","PearlReader"
    };
    private static readonly HashSet<string> LogicTypes=new(StringComparer.OrdinalIgnoreCase)
    {
        "BrokenShelterWaterLevel","DayNightSettings","Filter","CompetitiveFilter","PrinceFilter","NoSpearStickZone","CentipedeAttractor","ExitSymbolShelter","ExitSymbolAncientShelter","ExitSymbolHidden","DeathFallFocus","ProjectedImagePosition","DynamicWarpTarget","RippleLevelFilter","RippleEggFilter","WarpFilter","RippleEggDestination","NoRippleSproutZone","HideVoidSpawn","TerrainHandle","TerrainRubble","TerrainSunOffset","SuperSlope","CurvedSlope","WaterCycleBottom","WaterCycleTop","NoCurrentZone","WaterCutoff","AirPocket","WindDirection","WindRect","ARKillRect","ShelterSpawnPoint","GhostSpot","EEGhostSpot","SkyWhalePathfinding","WeaverSpot"
    };
    internal static RuntimeKind KindFor(string type)=>(VisualTypes.Contains(type)||IsConsumableType(type))?RuntimeKind.Visual:(LogicTypes.Contains(type)?RuntimeKind.LogicOnly:RuntimeKind.GameplayOrSession);

    internal static void PrewarmShaderBytecode()
    {
        _=Compile(ConsumableHlsl,"VSMain","vs_5_0");
        _=Compile(ConsumableHlsl,"PSMain","ps_5_0");
        _=Compile(ExtraFxHlsl,"VSMain","vs_5_0");
        _=Compile(ExtraFxHlsl,"PSMain","ps_5_0");
        _=Compile(ProjectorGlyphHlsl,"VSMain","vs_5_0");
        _=Compile(ProjectorGlyphHlsl,"PSMain","ps_5_0");
        _=Compile(SpotHlsl,"VSMain","vs_5_0");
        _=Compile(SpotHlsl,"PSMain","ps_5_0");
        _=Compile(DynamicLevelSpriteHlsl,"VSMain","vs_5_0");
        _=Compile(DynamicLevelSpriteHlsl,"PSMain","ps_5_0");
        _=Compile(DynamicUrbanCandleHlsl,"VSMain","vs_5_0");
        _=Compile(DynamicUrbanCandleHlsl,"PSMain","ps_5_0");
        _=Compile(BrainBallSemanticHlsl,"VSMain","vs_5_0");
        _=Compile(BrainBallSemanticHlsl,"PSMain","ps_5_0");
        _=Compile(TerrainMaskHlsl,"VSMain","vs_5_0");
        _=Compile(TerrainMaskHlsl,"PSMain","ps_5_0");
        _=Compile(Pass3Hlsl,"VSMain","vs_5_0");
        _=Compile(Pass3Hlsl,"PSMain","ps_5_0");
        _=Compile(LightHlsl,"VSMain","vs_5_0");
        _=Compile(LightHlsl,"PSMain","ps_5_0");
        _=Compile(BeamHlsl,"VSMain","vs_5_0");
        _=Compile(BeamHlsl,"PSMain","ps_5_0");
        _=Compile(RainbowHlsl,"VSMain","vs_5_0");
        _=Compile(RainbowHlsl,"PSMain","ps_5_0");
        _=Compile(ShapeHlsl,"VSMain","vs_5_0");
        _=Compile(ShapeHlsl,"PSMain","ps_5_0");
        _=Compile(TextureHlsl,"VSMain","vs_5_0");
        _=Compile(TextureHlsl,"PSMain","ps_5_0");
        _=Compile(FairyDepthHlsl,"VSMain","vs_5_0");
        _=Compile(FairyDepthHlsl,"PSMain","ps_5_0");
        _=Compile(DecalHlsl,"VSMain","vs_5_0");
        _=Compile(DecalHlsl,"PSMain","ps_5_0");
        _=Compile(SteamHlsl,"VSMain","vs_5_0");
        _=Compile(SteamHlsl,"PSMain","ps_5_0");
    }
    public RainWorldPlacedObjectRuntimeRenderer(GraphicsDevice device,OutputDescription output)
    {
        gd=device;f=gd.ResourceFactory;
        lightVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(LightHlsl,"VSMain","vs_5_0"),"VSMain"));
        lightPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(LightHlsl,"PSMain","ps_5_0"),"PSMain"));
        lightLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("ObjGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_SlopedTerrainMask",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{lightLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{lightVs,lightPs}),Outputs=output};
        lightPipe=f.CreateGraphicsPipeline(ref pd);
        vb=f.CreateBuffer(new BufferDescription((uint)(LightDrawSlots*4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        ib=f.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));
        // Per-light constant buffers are allocated only for slots actually reached. This removes
        // 1024 D3D11 buffer creations from Preview runtime initialization.
        gd.UpdateBuffer(ib,0,new ushort[]{0,1,2,0,2,3});

        beamVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(BeamHlsl,"VSMain","vs_5_0"),"VSMain"));
        beamPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(BeamHlsl,"PSMain","ps_5_0"),"PSMain"));
        beamLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("BeamGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_SlopedTerrainMask",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment)));
        var bpd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{beamLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{beamVs,beamPs}),Outputs=output};
        beamPipe=f.CreateGraphicsPipeline(ref bpd);
        // LightBeam.GetIdealGridDiv() clamps to 20 => max 21x21 vertices, 20x20x6 indices.
        beamVb=f.CreateBuffer(new BufferDescription((uint)(441*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        beamIb=f.CreateBuffer(new BufferDescription((uint)(2400*sizeof(ushort)),BufferUsage.IndexBuffer|BufferUsage.Dynamic));
        beamGlobals=f.CreateBuffer(new BufferDescription(32,BufferUsage.UniformBuffer|BufferUsage.Dynamic));

        rainbowVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(RainbowHlsl,"VSMain","vs_5_0"),"VSMain"));
        rainbowPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(RainbowHlsl,"PSMain","ps_5_0"),"PSMain"));
        rainbowLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("RainbowGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment)));
        var rpd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{rainbowLayout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{rainbowVs,rainbowPs}),Outputs=output};
        rainbowPipe=f.CreateGraphicsPipeline(ref rpd);
        rainbowVb=f.CreateBuffer(new BufferDescription((uint)(4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        rainbowIb=f.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));
        rainbowGlobals=f.CreateBuffer(new BufferDescription(48,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        gd.UpdateBuffer(rainbowIb,0,new ushort[]{0,1,2,0,2,3});

        shapeVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(ShapeHlsl,"VSMain","vs_5_0"),"VSMain"));
        shapePs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(ShapeHlsl,"PSMain","ps_5_0"),"PSMain"));
        var shapeVl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        var spd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=Array.Empty<ResourceLayout>(),ShaderSet=new ShaderSetDescription(new[]{shapeVl},new[]{shapeVs,shapePs}),Outputs=output};
        shapePipe=f.CreateGraphicsPipeline(ref spd);
        shapeVb=f.CreateBuffer(new BufferDescription((uint)(ShapeVertexCapacity*Marshal.SizeOf<ColorVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        shapeIb=f.CreateBuffer(new BufferDescription((uint)(ShapeIndexCapacity*sizeof(ushort)),BufferUsage.IndexBuffer|BufferUsage.Dynamic));

        texVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(TextureHlsl,"VSMain","vs_5_0"),"VSMain"));
        texPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(TextureHlsl,"PSMain","ps_5_0"),"PSMain"));
        texLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("_Tex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Sampler",ResourceKind.Sampler,ShaderStages.Fragment)));
        var tvl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        var tpd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{texLayout},ShaderSet=new ShaderSetDescription(new[]{tvl},new[]{texVs,texPs}),Outputs=output};
        texPipe=f.CreateGraphicsPipeline(ref tpd);
        texVb=f.CreateBuffer(new BufferDescription((uint)(SpriteDrawSlots*4*Marshal.SizeOf<TexVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        externalCompositeVb=f.CreateBuffer(new BufferDescription((uint)(ExternalCompositeSlots*4*Marshal.SizeOf<TexVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        texIb=f.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));
        gd.UpdateBuffer(texIb,0,new ushort[]{0,1,2,0,2,3});
        try{InitProjectorGlyphRuntime(output);}catch(Exception ex){DisposeProjectorGlyphRuntime();LightingDebugLog.Write("PROJECTOR-INIT-FAIL",ex.GetType().Name+": "+ex.Message);RuntimeObjectLog.Write("INIT-FAIL","SuperStructureProjector","GlyphProjection.shader","Shadows",ex.GetType().Name+": "+ex.Message);}

        fairyDepthVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(FairyDepthHlsl,"VSMain","vs_5_0"),"VSMain"));
        fairyDepthPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(FairyDepthHlsl,"PSMain","ps_5_0"),"PSMain"));
        fairyDepthLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment)));
        var fdvl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        var fdpd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{fairyDepthLayout},ShaderSet=new ShaderSetDescription(new[]{fdvl},new[]{fairyDepthVs,fairyDepthPs}),Outputs=output};
        fairyDepthPipe=f.CreateGraphicsPipeline(ref fdpd);
        fairyDepthVb=f.CreateBuffer(new BufferDescription((uint)(FairyDepthDrawSlots*4*Marshal.SizeOf<FairyDepthVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        fairyDepthIb=f.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));
        gd.UpdateBuffer(fairyDepthIb,0,new ushort[]{0,1,2,0,2,3});

        decalVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(DecalHlsl,"VSMain","vs_5_0"),"VSMain"));
        decalPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(DecalHlsl,"PSMain","ps_5_0"),"PSMain"));
        decalLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("DecalGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex2",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var dvl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        var dpd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{decalLayout},ShaderSet=new ShaderSetDescription(new[]{dvl},new[]{decalVs,decalPs}),Outputs=output};
        decalPipe=f.CreateGraphicsPipeline(ref dpd);
        decalVb=f.CreateBuffer(new BufferDescription((uint)(DecalVertexCapacity*Marshal.SizeOf<DecalVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        decalIb=f.CreateBuffer(new BufferDescription((uint)(DecalIndexCapacity*sizeof(ushort)),BufferUsage.IndexBuffer|BufferUsage.Dynamic));

        steamVs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(SteamHlsl,"VSMain","vs_5_0"),"VSMain"));
        steamPs=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(SteamHlsl,"PSMain","ps_5_0"),"PSMain"));
        steamLayout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("SteamGlobals",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var svl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2),
            new VertexElementDescription("COLOR",VertexElementSemantic.Color,VertexElementFormat.Float4));
        var stpd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleAlphaBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{steamLayout},ShaderSet=new ShaderSetDescription(new[]{svl},new[]{steamVs,steamPs}),Outputs=output};
        steamPipe=f.CreateGraphicsPipeline(ref stpd);
        steamVb=f.CreateBuffer(new BufferDescription((uint)(4*Marshal.SizeOf<SteamVertex>()),BufferUsage.VertexBuffer|BufferUsage.Dynamic));
        steamIb=f.CreateBuffer(new BufferDescription(6*sizeof(ushort),BufferUsage.IndexBuffer));
        steamGlobals=f.CreateBuffer(new BufferDescription(32,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        gd.UpdateBuffer(steamIb,0,new ushort[]{0,1,2,0,2,3});

        atlasCache=new RainWorldFutileAtlasCache(gd);
        decalCache=new RainWorldCustomDecalTextureCache(gd);

        // Neutral transparent texture is still needed by shader paths that intentionally have no
        // corresponding Rain World GrabPass. LightSource itself does NOT use this anymore: its
        // _GrabTexture is LevelColor's pre-LevelColor GrabPass (LevelGrabView), matching the game.
        neutralGrabTexture=f.CreateTexture(TextureDescription.Texture2D(1,1,1,1,PixelFormat.R8_G8_B8_A8_UNorm,TextureUsage.Sampled));
        gd.UpdateTexture(neutralGrabTexture,new byte[]{0,0,0,0},0,0,0,1,1,1,0,0);
        neutralGrabView=f.CreateTextureView(neutralGrabTexture);
        InitExtraRuntime(output);
        InitDecorationPass2(output);
        InitDecorationPass3(output);
        InitDecorationEffectsRuntime(output);
        InitConsumableRuntime(output);
        InitCoralBrainShaders(output);
        InitTerrainRuntime(output);
        InitWaterRuntime(output);
        InitTutorialRuntime(output);
    }

    // Some object types (currently PearlReader) can only discover their exact Futile atlas
    // elements while their first draw is executing. PrepareAssets must consume that queue on a
    // following render pass. World Editor static snapshots use this signal to run that one extra
    // pass only when it is actually required, instead of slowing every room down with a blind
    // two-frame settle.
    public bool HasDeferredSnapshotAssetWork=>gpPearlReaderPendingAssets.Count>0;

    // Called by RainWorldRuntimeRenderer BEFORE commands.Begin().  Atlas-backed Futile sprites
    // are the only new 0.3.75/76 runtime path that allocates GPU textures dynamically. Loading
    // them here keeps all bitmap/Texture/View/ResourceSet creation off the active command list.
    // Perf instrumentation 2026-10-24: sub-phase timing inside PrepareAssets so the World Editor
    // "exact timings" log can break down where the per-room prepare cost goes (atlas resources /
    // extra runtime assets / decoration pass 2). Values are 0 whenever this call returned early
    // (same DevTools revision and nothing queued = no prepare ran this frame).
    internal double LastPrepAtlasMs,LastPrepExtraMs,LastPrepDecorMs;

    public void PrepareAssets(IntegratedDevToolsState state,string rainWorldRoot,LevelDocument doc)
    {
        if(disposed)return;
        LastPrepAtlasMs=LastPrepExtraMs=LastPrepDecorMs=0;
        rainWorldRoot??="";
        int revision=state?.Revision??int.MinValue;
        bool sameRevision=revision==preparedAssetsRevision&&string.Equals(preparedAssetsRoot,rainWorldRoot,StringComparison.OrdinalIgnoreCase);
        // PearlReader discovers the exact pearlsslides assets only after a pearl reaches LoadPearl.
        // That happens during the previous frame's active command list, so it queues names instead of
        // allocating GPU textures there. Even with an unchanged DevTools revision, consume that queue
        // here before CommandList.Begin on the next frame.
        if(sameRevision&&gpPearlReaderPendingAssets.Count==0)return;
        preparedAssetsRevision=revision;preparedAssetsRoot=rainWorldRoot;
        if(!string.Equals(atlasRoot,rainWorldRoot,StringComparison.OrdinalIgnoreCase))
        {
            ResetConsumableResourceSets();
            foreach(var rs in spriteResourceSets.Values){try{rs.Dispose();}catch{}}
            spriteResourceSets.Clear();
            foreach(var cb in cameraBindings.Values){foreach(var rs in cb.DecalSets.Values)try{rs.Dispose();}catch{}cb.DecalSets.Clear();}
            atlasCache.SetRoot(rainWorldRoot);
            decalCache.SetRoot(rainWorldRoot);
            atlasRoot=rainWorldRoot;
            preparedAssetsRoot=rainWorldRoot;
        }
        if(state==null)return;
        var wanted=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string n in gpPearlReaderPendingAssets)if(!string.IsNullOrWhiteSpace(n))wanted.Add(n);
        gpPearlReaderPendingAssets.Clear();

        // RoomRain.InitiateSprites + BulletDrip.InitiateSprites. Prepare the real Futile atlas
        // elements whenever this room can own rain visuals; the runtime chooses visibility from
        // RoomRain.intensity / bulletRainDensity exactly at draw time.
        bool cycleRainRoom=IntegratedDevToolsRuntime.HasObject("WaterCycleBottom")||IntegratedDevToolsRuntime.HasObject("WaterCycleTop");
        bool roomCanRain=(state.Room!=null&&(state.Room.DangerType.Equals("Rain",StringComparison.OrdinalIgnoreCase)||state.Room.DangerType.Equals("FloodAndRain",StringComparison.OrdinalIgnoreCase)||state.Room.DangerType.Equals("Flood",StringComparison.OrdinalIgnoreCase)||state.Room.DangerType.Equals("AerieBlizzard",StringComparison.OrdinalIgnoreCase)))||cycleRainRoom;
        bool authoredRain=state.Effects!=null&&state.Effects.Any(e=>e!=null&&(e.Type.Equals("LightRain",StringComparison.OrdinalIgnoreCase)||e.Type.Equals("HeavyRain",StringComparison.OrdinalIgnoreCase)||e.Type.Equals("HeavyRainFlux",StringComparison.OrdinalIgnoreCase)||e.Type.Equals("BulletRain",StringComparison.OrdinalIgnoreCase)||e.Type.Equals("BulletRainFlux",StringComparison.OrdinalIgnoreCase)));
        if(roomCanRain||authoredRain)
        {
            wanted.Add("90DegreeSplash");wanted.Add("TallSplash");wanted.Add("RainSplash");wanted.Add("Futile_White");
        }

        // Room.Loaded + CoralNeuronSystem.PlaceSwarmers creates normal SSOracleSwarmer drawables.
        // Their sprite lease is inherited from OracleSwarmer: Futile_White glow in Foreground plus
        // JetFishEyeA body, two deerEyeA2 wings and JetFishEyeB side eye in Items.  The placed
        // NeuronSpawner path already requested these atlases; the RoomEffect path historically did
        // not, which left only the procedural FlatLightBehindTerrain glow visible.
        if(state.Effects!=null&&state.Effects.Any(e=>e!=null&&e.Type.Equals("SSSwarmers",StringComparison.OrdinalIgnoreCase)&&e.Amount>0f))
        {
            wanted.Add("Futile_White");wanted.Add("JetFishEyeA");wanted.Add("JetFishEyeB");wanted.Add("deerEyeA2");
        }

        // WaterDrip.InitiateSprites() always allocates Circle20 for the shine sparkle.
        // Toxic Brine's BrineDissolve is the water-effect path that continuously creates
        // waterColor=true WaterDrips, so preload it even when no placed object requests it.
        if(state.Effects!=null&&state.Effects.Any(e=>e!=null&&e.Type.Equals("Toxic Brine Water",StringComparison.OrdinalIgnoreCase)&&e.Amount>0f))
            wanted.Add("Circle20");

        // CosmeticInsect sprite leases. `pixel` is Futile's built-in primitive and needs no atlas,
        // while RockFlea/RedSwarmer/Beetle/WaterGlowworm/Wasp/Moth need Circle20 and
        // RedSwarmer additionally needs tinyStar. Preload for either RoomEffects or InsectGroup.
        bool insectEffect=state.Effects!=null&&state.Effects.Any(e=>e!=null&&e.Amount>0f&&RwInsectEffectNames.Any(n=>n.Equals(e.Type,StringComparison.OrdinalIgnoreCase)));
        bool insectGroup=IntegratedDevToolsRuntime.HasObject("InsectGroup");
        if(insectEffect||insectGroup){wanted.Add("Circle20");wanted.Add("tinyStar");}

        var wantedDecals=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(state.Objects!=null)foreach(var o in state.Objects)
        {
            if(o==null||string.IsNullOrWhiteSpace(o.Type))continue;
            DecorationPass3AtlasNamesForType(o.Type,wanted);
            GameplayAtlasNamesForType(o,wanted);
            ConsumableAtlasNamesForType(o,wanted);
            TutorialAtlasNamesForType(o,wanted);
            if(o.Type.Equals("LanternOnStick",StringComparison.OrdinalIgnoreCase))
            {
                wanted.Add("DangleFruit0A");wanted.Add("DangleFruit0B");
            }
            else if(o.Type.Equals("LightFixture",StringComparison.OrdinalIgnoreCase) && FieldString(o,"type","RedLight").Equals("HolyFire",StringComparison.OrdinalIgnoreCase))
            {
                wanted.Add("deerEyeB");
            }
            else if(o.Type.Equals("PlateTree",StringComparison.OrdinalIgnoreCase))
            {
                for(int i=0;i<=5;i++)wanted.Add("RootBall"+i.ToString(CultureInfo.InvariantCulture));
            }
            else if(o.Type.Equals("RotPlateTree",StringComparison.OrdinalIgnoreCase))
            {
                wanted.Add("Circle20");
            }
            else if(o.Type.Equals("SpinningTopSpot",StringComparison.OrdinalIgnoreCase))
            {
                // Ghost.InitializeSprites()/Chains.InitiateSprites(): three loose Illustration textures
                // plus two Futile atlas elements used by the chain renderer.
                wanted.Add("ghostScales");wanted.Add("ghostPlates");wanted.Add("ghostBand");
                wanted.Add("ghostLink");wanted.Add("haloGlyph-1");wanted.Add("Circle20");
            }
            else if(o.Type.Equals("PomegranateVine",StringComparison.OrdinalIgnoreCase))
            {
                wanted.Add("DangleFruit0A");wanted.Add("PomegranateA");wanted.Add("PomegranateB");wanted.Add("PomegranateC");
            }
            else if(IsCoralBrainRuntimeType(o.Type))
            {
                // Futile names used by the original CoralBrain/DaddyCorruption sprite leases.
                wanted.Add("Circle20");wanted.Add("deerEyeB");wanted.Add("maze");wanted.Add("corruption");wanted.Add("Futile_White");wanted.Add("pixel");
            }
            else if(IsWaterRuntimeType(o.Type))
            {
                WaterAtlasNamesForType(o.Type,wanted);
            }
            else if(IsTerrainRuntimeType(o.Type))
            {
                TerrainAtlasNamesForType(o.Type,wanted);
            }
            else if(o.Type.Equals("CustomDecal",StringComparison.OrdinalIgnoreCase))
            {
                wantedDecals.Add(FieldString(o,"imageName","ph"));
            }
        }
        GameplayDocumentAtlasNames(doc,state,wanted);
        // Water.Update can create bottom/crossing/BubbleEmitter bubbles independently of LethalWater.
        // Bubble.InitiateSprites always uses LizardBubble5, so keep the real atlas available for any room.
        wanted.Add("LizardBubble5");
        // SuperStructureProjector.SingleGlyph/GlyphMatrix/Cursor all instantiate FSprite("glyphs")
        // and run Futile/GlyphProjection in the Shadows container. Prepare the real Unity texture
        // before CommandList.Begin so the projector never falls back to solid black rectangles.
        if(state.Effects!=null && state.Effects.Any(e=>e!=null&&e.Type.Equals("SuperStructureProjector",StringComparison.OrdinalIgnoreCase)&&e.Amount>0f))
            wanted.Add("glyphs");
        // DynamicLevelGrass needs the same point-filtered Illustrations/UniNoise.png that RainWorld
        // installs globally as _UniNoise. Load it before CommandList.Begin, not lazily in the prepass.
        long prepAtlasStamp=System.Diagnostics.Stopwatch.GetTimestamp();
        if(IntegratedDevToolsRuntime.HasObject("TerrainGrassPatch"))EnsureTerrainIllustrations(rainWorldRoot);
        PrepareRippleRuntimeAssets(state,rainWorldRoot,doc);
        DecorationEffectAtlasNames(state,wanted);
        UnsortedAtlasNames(state,wanted);
        PrepareUnsortedResources(state,doc);
        atlasCache.PrepareMany(wanted);
        decalCache.PrepareMany(wantedDecals);
        foreach(string name in wanted)
        {
            try
            {
                if(!atlasCache.TryGetLoaded(name,out var e)||e?.View==null)continue;
                if(!spriteResourceSets.ContainsKey(e.View))
                    spriteResourceSets[e.View]=f.CreateResourceSet(new ResourceSetDescription(texLayout,e.View,gd.PointSampler));
                RuntimeObjectLog.WriteOnce("ATLAS-PREPARED",name,"FutileAtlas","PrepareAssets","GPU Texture/View/ResourceSet prepared before CommandList.Begin");
            }
            catch(Exception ex)
            {
                RuntimeObjectLog.WriteOnce("ATLAS-PREP-ERROR",name,"FutileAtlas","PrepareAssets",ex.GetType().Name+": "+ex.Message);
            }
        }
        LastPrepAtlasMs=RuntimePerformanceLog.ElapsedMs(prepAtlasStamp);
        long prepExtraStamp=System.Diagnostics.Stopwatch.GetTimestamp();
        PrepareExtraRuntimeAssets(state,rainWorldRoot);
        LastPrepExtraMs=RuntimePerformanceLog.ElapsedMs(prepExtraStamp);
        long prepDecorStamp=System.Diagnostics.Stopwatch.GetTimestamp();
        PrepareDecorationPass2Assets(state,rainWorldRoot);
        LastPrepDecorMs=RuntimePerformanceLog.ElapsedMs(prepDecorStamp);
    }

    // One arena per submitted frame. Every draw gets a unique region until SubmitCommands,
    // so D3D11 never observes a later UpdateBuffer overwriting data referenced by an earlier draw.
    public void BeginFrame()
    {
        lightDrawCursor=0;spriteDrawCursor=0;fairyDepthDrawCursor=0;shapeVertexCursor=0;shapeIndexCursor=0;decalVertexCursor=0;decalIndexCursor=0;activeCameraBindings=null;activeCameraIndex=-1;activeOutputTexture=null;activeOutputFramebuffer=null;activeSafeCopyFramebuffer=null;BeginExtraRuntimeFrame();BeginDecorationPass2Frame();BeginDecorationPass3Frame();BeginDecorationEffectsFrame();BeginConsumableFrame();BeginCoralBrainFrame();BeginTutorialFrame();
    }

    // Live Level Preview room boundary. Keep GPU pipelines/atlases/camera bindings resident, but drop
    // simulation and classification state that belongs to ObjectInstance identities from the previous
    // LevelDocument. This prevents timers/flicker/room-power state from bleeding into a newly loaded room
    // while avoiding the destructive static-capture cleanup used by the World Editor renderer.
    public void ResetRoomSimulationState()
    {
        if(disposed)return;
        try
        {
            activeCameraBindings=null;activeCameraIndex=-1;
            // Partial runtime modules keep their per-object simulation in instance containers keyed by
            // ObjectInstance. Clearing only these instance containers is intentionally narrower than
            // ReleaseStaticCaptureWorkingSet(): no process-static state and no GPU resources are touched.
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            foreach(var fi in typeof(RainWorldPlacedObjectRuntimeRenderer).GetFields(flags))
            {
                Type ft=fi.FieldType;if(!ft.IsGenericType)continue;
                Type def=ft.GetGenericTypeDefinition();Type[] ga=ft.GetGenericArguments();
                bool objectContainer=ga.Length>0&&ga[0]==typeof(IntegratedDevToolsState.ObjectInstance)&&
                    (def==typeof(Dictionary<,>)||def==typeof(List<>)||def==typeof(HashSet<>));
                if(!objectContainer)continue;
                try{fi.GetValue(this)?.GetType().GetMethod("Clear",Type.EmptyTypes)?.Invoke(fi.GetValue(this),null);}catch{}
            }

            visualObjectCache.Clear();visualObjectCacheState=null;visualObjectCacheRevision=int.MinValue;visualObjectCacheCount=-1;
            dynamicLevelObjectCache.Clear();dynamicLevelObjectCacheState=null;dynamicLevelObjectCacheRevision=int.MinValue;dynamicLevelObjectCacheCount=-1;
            cbCircuits.Clear();cbCorruption=null;cbWallMyceliaShared=null;cbNeuronSparks.Clear();
            cbObjectIndexState=null;cbObjectIndexRevision=int.MinValue;cbObjectIndexCount=-1;cbFirstCoralSystemObject=null;cbFirstDaddyHost=null;
            cbIndexedNeurons.Clear();cbIndexedStems.Clear();cbIndexedDaddyPlaces.Clear();cbIndexedDaddySystem.Clear();
            cbCoralWind=Vector2.Zero;cbCoralWindRng=0x434F5241u;cbCoralSystemLast=-1;cbCoralSystemCarry=0;
            var gravity=cbBrokenGravity;gravity.Init=false;gravity.On=false;gravity.Counter=0;gravity.From=gravity.To=gravity.Progress=gravity.Lights=gravity.LightsGetTo=0f;gravity.Rng=0x4252475Au;gravity.Last=-1;gravity.Carry=0;gravity.Eval=double.NaN;gravity.CachedGravity=1f;gravity.CachedElectricPower=1f;
            rrFilterState=null;rrFilterCache=null;rrFilterRevision=int.MinValue;rrFilterObjectCount=-1;
            gameplayExitOverrides.Clear();gameplayExitOverrideState=null;gameplayExitOverrideRevision=int.MinValue;gameplayExitOverrideObjectCount=-1;
            // RefreshRuntimeEntranceNavigationContext() runs immediately before UpdateAndRender and
            // has already supplied the CURRENT room's resolved world exits, so do not clear that map
            // here. Only invalidate the document-derived shortcut entrance cache.
            gameplayShortcutEntrances.Clear();gameplayShortcutDocument=null;gameplayShortcutRevision=int.MinValue;
            gpPearlReaderPendingAssets.Clear();
            preparedAssetsRevision=int.MinValue;lastLevelPixels=null;lastPaletteBytes=null;lastLevelW=lastLevelH=0;
        }
        catch{}
    }

    // World Editor static cards instantiate transient room/object runtime state only long enough to
    // bake one composite texture. None of that state is useful after the card is resident. Before
    // 0.3.675 these dictionaries, old CameraBindings, and atlas/decal textures survived every room
    // that entered the viewport, so RAM/VRAM climbed as the user panned through a region. This is
    // called only after the GPU is idle and only when no direct rendered Level preview owns the
    // renderer, so it is safe to retire the complete static-capture working set.
    public void ReleaseStaticCaptureWorkingSet()
    {
        if(disposed)return;
        try
        {
            activeCameraBindings=null;activeCameraIndex=-1;
            foreach(var b in cameraBindings.Values)try{b?.Dispose();}catch{}
            cameraBindings.Clear();
            foreach(var b in retiredCameraBindings)try{b?.Dispose();}catch{}
            retiredCameraBindings.Clear();
            foreach(var rs in externalCompositeResourceSets.Values)try{rs?.Dispose();}catch{}
            externalCompositeResourceSets.Clear();
            foreach(var rs in spriteResourceSets.Values)try{rs?.Dispose();}catch{}
            spriteResourceSets.Clear();
            ResetConsumableResourceSets();

            // Clear every direct container whose key/item is an authored ObjectInstance. The runtime
            // is split across many partial files (water, ripple, gameplay, coral, decorations, etc.);
            // reflecting only these exact generic container shapes keeps the cleanup future-proof
            // without touching shader/pipeline caches or unrelated scratch buffers.
            // Only clear fields owned by THIS dedicated World-card renderer instance. The previous
            // cleanup included BindingFlags.Static, which reset process-wide runtime state used by
            // the normal Level Editor Preview/DevTools renderer as a side effect.
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            foreach(var fi in typeof(RainWorldPlacedObjectRuntimeRenderer).GetFields(flags))
            {
                object owner=this;Type ft=fi.FieldType;
                if(ft==typeof(IntegratedDevToolsState)&&!fi.IsInitOnly)
                {
                    try{fi.SetValue(owner,null);}catch{}
                    continue;
                }
                if(ft==typeof(LevelDocument)&&!fi.IsInitOnly)
                {
                    try{fi.SetValue(owner,null);}catch{}
                    continue;
                }
                if(!ft.IsGenericType)continue;
                Type def=ft.GetGenericTypeDefinition();Type[] ga=ft.GetGenericArguments();
                bool objectContainer=ga.Length>0&&ga[0]==typeof(IntegratedDevToolsState.ObjectInstance)&&
                    (def==typeof(Dictionary<,>)||def==typeof(List<>)||def==typeof(HashSet<>));
                if(!objectContainer)continue;
                try
                {
                    object value=fi.GetValue(owner);
                    value?.GetType().GetMethod("Clear",Type.EmptyTypes)?.Invoke(value,null);
                }
                catch{}
            }

            // A few room runtimes aggregate ObjectInstances inside non-generic root state objects.
            // Drop those roots as well; their GPU-independent simulation payload can be large.
            cbCircuits.Clear();cbCorruption=null;cbWallMyceliaShared=null;cbNeuronSparks.Clear();
            rrFilterCache=null;rrFilterRevision=int.MinValue;rrFilterObjectCount=-1;
            visualObjectCache.Clear();visualObjectCacheState=null;visualObjectCacheRevision=int.MinValue;visualObjectCacheCount=-1;
            dynamicLevelObjectCache.Clear();dynamicLevelObjectCacheState=null;dynamicLevelObjectCacheRevision=int.MinValue;dynamicLevelObjectCacheCount=-1;
            gameplayExitOverrides.Clear();gameplayWorldExitContext.Clear();gameplayShortcutEntrances.Clear();
            gpPearlReaderPendingAssets.Clear();
            // RainWorldTerrainRuntime is process-static and may currently describe the live Level
            // Editor preview. Do not invalidate it from World-card cleanup; its normal Ensure() key
            // (document/revision/size) will rebuild naturally when the capture context changes.
            preparedAssetsRevision=int.MinValue;
            lastLevelPixels=null;lastPaletteBytes=null;lastLevelW=lastLevelH=0;

            // ResourceSet variants cache TextureViews from the room's camera/atlas targets. They are
            // intentionally persistent during live Preview, but a static World card cannot keep them
            // after its composite has been baked. Dispose only the bindings/targets, not pipelines.
            foreach(var rs in dynLevelSets.Values)try{rs?.Dispose();}catch{}
            dynLevelSets.Clear();
            foreach(var variants in candleDynSetVariants)if(variants!=null)
            {
                foreach(var slot in variants)try{slot?.Set?.Dispose();}catch{}
                variants.Clear();
            }
            foreach(var variants in cbFxCustomSetVariants)if(variants!=null)
            {
                foreach(var slot in variants)try{slot?.Set?.Dispose();}catch{}
                variants.Clear();
            }
            foreach(var variants in pass3SetVariants)if(variants!=null)
            {
                foreach(var slot in variants)try{slot?.Set?.Dispose();}catch{}
                variants.Clear();
            }
            foreach(var t in urbanMaskTargets.Values)try{t?.Dispose();}catch{}urbanMaskTargets.Clear();currentUrbanMaskView=null;
            foreach(var t in warpTearMaskTargets.Values)try{t?.Dispose();}catch{}warpTearMaskTargets.Clear();currentWarpTearMaskView=null;
            foreach(var t in pearlReaderGrabTargets.Values)try{t?.Dispose();}catch{}pearlReaderGrabTargets.Clear();
            try{DisposeRippleRuntimeAssets();}catch{}

            // Terrain keeps per-room palette blends/sun masks and two illustration textures. These
            // are cheap to recreate but can be several MB and, more importantly, may retain the old
            // document. Static capture should leave no room-specific terrain resident behind.
            foreach(var x in terrainPaletteCache.Values)
            {
                try{x?.View?.Dispose();}catch{}try{x?.Texture?.Dispose();}catch{}
            }
            terrainPaletteCache.Clear();
            try{terrainSunView?.Dispose();}catch{}try{terrainSunTexture?.Dispose();}catch{}
            terrainSunView=null;terrainSunTexture=null;terrainSunDocument=null;terrainSunRevision=int.MinValue;terrainSunW=terrainSunH=0;
            try{terrainSandNormals?.View?.Dispose();}catch{}try{terrainSandNormals?.Texture?.Dispose();}catch{}
            try{terrainUniNoise?.View?.Dispose();}catch{}try{terrainUniNoise?.Texture?.Dispose();}catch{}
            terrainSandNormals=terrainUniNoise=null;terrainIllustrationRoot=string.Empty;

            // Futile/CustomDecal caches are global to this renderer, not to a room. Static World cards
            // must not turn them into a history of every unique atlas visited in the region. Shaders
            // and immutable pipelines stay alive; only room-demanded texture residents are released.
            atlasCache?.ClearResident();decalCache?.ClearResident();
        }
        catch{}
    }

    private CameraBindings GetCameraBindings(int cacheKey,int actualCamera,Texture levelTex,Texture grabTex,Texture levelGrabTex,Texture paletteTex,TextureView noiseView,TextureView noise2View)
    {
        if(cameraBindings.TryGetValue(cacheKey,out var b) && ReferenceEquals(b.LevelTex,levelTex) && ReferenceEquals(b.GrabTex,grabTex) && ReferenceEquals(b.LevelGrabTex,levelGrabTex) && ReferenceEquals(b.PaletteTex,paletteTex) && ReferenceEquals(b.NoiseView,noiseView) && ReferenceEquals(b.Noise2View,noise2View??noiseView))
        {
            activeCameraBindings=b;activeCameraIndex=actualCamera;return b;
        }
        if(b!=null){retiredCameraBindings.Add(b);cameraBindings.Remove(cacheKey);} // defer disposal until static-capture cleanup / renderer shutdown
        b=new CameraBindings{LevelTex=levelTex,GrabTex=grabTex,LevelGrabTex=levelGrabTex,PaletteTex=paletteTex,NoiseView=noiseView,Noise2View=noise2View??noiseView};
        b.LevelView=f.CreateTextureView(levelTex);b.GrabView=f.CreateTextureView(grabTex);b.LevelGrabView=f.CreateTextureView(levelGrabTex);b.PalView=f.CreateTextureView(paletteTex);
        b.DecalGlobals=f.CreateBuffer(new BufferDescription(80,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        b.BeamSet=f.CreateResourceSet(new ResourceSetDescription(beamLayout,beamGlobals,b.LevelView,neutralGrabView,TerrainSlopedMaskView(actualCamera)??neutralGrabView,gd.PointSampler));
        b.RainbowSet=f.CreateResourceSet(new ResourceSetDescription(rainbowLayout,rainbowGlobals,b.LevelView,b.GrabView,gd.PointSampler));
        if(noiseView!=null)b.SteamSet=f.CreateResourceSet(new ResourceSetDescription(steamLayout,steamGlobals,b.LevelView,neutralGrabView,noiseView,gd.PointSampler,gd.LinearSampler));
        cameraBindings[cacheKey]=b;activeCameraBindings=b;activeCameraIndex=actualCamera;return b;
    }

    private int ReserveLightSlot()
    {
        if(lightDrawCursor>=LightDrawSlots){RuntimeObjectLog.WriteOnceInterpolated("GPU-DRAW-LIMIT","LightSource","RuntimeArena","D3D11",$"more than {LightDrawSlots} light draws in one submitted frame; extras skipped");return -1;}
        int slot=lightDrawCursor++;
        if(lightGlobalsRing[slot]==null)lightGlobalsRing[slot]=f.CreateBuffer(new BufferDescription(64,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        return slot;
    }

    // Called only from PrepareAssets(), before the active frame command list begins. Light sets
    // bind the current LightMask0 view so a Rain World root/asset change must retire them before
    // the old TextureView is disposed.
    private void ResetLightResourceSetsBeforeFrame()
    {
        foreach(var b in cameraBindings.Values)
        {
            for(int i=0;i<b.LightSets.Length;i++)
            {
                try{b.LightSets[i]?.Dispose();}catch{}
                b.LightSets[i]=null;
            }
        }
    }

    private ResourceSet LightSetForSlot(int slot)
    {
        if(slot<0||activeCameraBindings==null)return null;
        var rs=activeCameraBindings.LightSets[slot];
        if(rs==null)
        {
            // LevelColor.shader performs an unnamed GrabPass immediately before drawing LevelColor.
            // LightSource.shader later samples that same global _GrabTexture for its creature/Items depth mask.
            // LevelGrabView is the standalone mirror of that pre-LevelColor grab; neutral black made
            // fixtures shine through foreground/Items and was visibly too strong.
            TextureView preLevelGrab=activeCameraBindings.LevelGrabView??neutralGrabView;
            TextureView mainTex=lightMaskView??extraWhiteView??neutralGrabView;
            rs=f.CreateResourceSet(new ResourceSetDescription(lightLayout,lightGlobalsRing[slot],activeCameraBindings.LevelView,preLevelGrab,activeCameraBindings.PalView,TerrainSlopedMaskView(activeCameraIndex)??neutralGrabView,mainTex,gd.PointSampler,gd.LinearSampler));
            activeCameraBindings.LightSets[slot]=rs;
        }
        return rs;
    }

    private ResourceSet DecalSetFor(RainWorldCustomDecalTextureCache.Entry e)
    {
        if(e?.View==null||activeCameraBindings==null||activeCameraBindings.NoiseView==null)return null;
        if(activeCameraBindings.DecalSets.TryGetValue(e.View,out var rs))return rs;
        // RainWorld.cs loads _NoiseTex2 from Resources/Palettes/noise2. RainWorldRuntimeRenderer
        // resolves an exposed noise2.png when available and otherwise supplies a deterministic
        // secondary fallback, keeping this shader branch independent from _NoiseTex.
        // Futile/Decal.shader consumes Unity's _GrabTexture produced by LevelColor's GrabPass,
        // i.e. the framebuffer BEFORE LevelColor draws the encoded room. Passing RVE's already
        // colorized LevelColor output here makes every terrain pixel look like a foreground
        // sprite and triggers the shader's red>=5 discard path, which incorrectly wipes decals
        // on deeper levels. The standalone editor has no pre-LevelColor creature/item pass, so
        // the exact neutral equivalent is black (same rule already used by LightSource).
        rs=f.CreateResourceSet(new ResourceSetDescription(decalLayout,activeCameraBindings.DecalGlobals,e.View,activeCameraBindings.LevelView,neutralGrabView,activeCameraBindings.NoiseView,activeCameraBindings.Noise2View??activeCameraBindings.NoiseView,activeCameraBindings.PalView,gd.PointSampler,gd.LinearSampler));
        activeCameraBindings.DecalSets[e.View]=rs;
        return rs;
    }

    public bool Render(CommandList cl,LevelDocument doc,int cam,int targetW,int targetH,IntegratedDevToolsState state,Texture levelTex,Texture preObjectGrab,Texture levelColorGrab,Texture palette,TextureView noiseView,TextureView noise2View,string rainWorldRoot,MainForm.PreviewRuntimeSettingsBridge roomSettings,RuntimeAtmosphereLayer atmosphere,Vector4 effectColor1,Vector4 effectColor2,byte[] levelPixels,byte[] paletteBytes,Texture outputTexture,Framebuffer outputFramebuffer,Framebuffer safeCopyFramebuffer,int cameraBindingCacheKey=-1)
    {
        if(disposed||state==null||doc==null)return false;
        bool any=false;
        // Camera views/resource sets are cached and NEVER disposed while the current command list
        // may still reference them. 0.3.76-0.3.78 rebound/disposed these per camera before the
        // multi-camera command list was submitted, which could hard-crash D3D11.
        int bindingKey=cameraBindingCacheKey>=0?cameraBindingCacheKey:cam;
        var cameraRes=GetCameraBindings(bindingKey,cam,levelTex,preObjectGrab,levelColorGrab,palette,noiseView,noise2View);
        levelView=cameraRes.LevelView;grabView=cameraRes.GrabView;palView=cameraRes.PalView;
        activeOutputTexture=outputTexture;activeOutputFramebuffer=outputFramebuffer;activeSafeCopyFramebuffer=safeCopyFramebuffer;

        float camX=0,camY=0;
        if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);camX=runtimeCam.X;camY=runtimeCam.Y;}
        lastLevelPixels=levelPixels;lastPaletteBytes=paletteBytes;lastLevelW=targetW;lastLevelH=targetH;lastCamX=camX;lastCamY=camY;
        RenderUrbanLifeMaskPrepass(cl,state,camX,camY,targetW,targetH,atmosphere);
        RenderWarpTearMaskPrepass(cl,state,camX,camY,targetW,targetH,atmosphere);
        if(outputFramebuffer!=null)cl.SetFramebuffer(outputFramebuffer);
        // AboveCloudsView / RoofTopView are BackgroundScene systems and must be behind all
        // Foreground/Midground/Items runtime adapters. Their shader masks them to physical sky.
        bool decorationBackgroundRendered=RenderDecorationBackgroundEffects(cl,doc,state,camX,camY,targetW,targetH,atmosphere,paletteBytes);
        if(decorationBackgroundRendered)any=true;
        bool unsortedForegroundRendered=RenderUnsortedForeground(cl,doc,state,camX,camY,targetW,targetH,atmosphere,paletteBytes,rainWorldRoot);
        if(unsortedForegroundRendered)any=true;
        int visualSeen=0,visualRendered=0;
        // CustomDecal.AddToContainer() always uses Foreground. Render all decals before the
        // ForegroundLights adapters regardless of object list order, matching RoomCamera container order.
        var customDecals=IntegratedDevToolsRuntime.GetObjects("CustomDecal");
        for(int customDecalIndex=0;customDecalIndex<customDecals.Count;customDecalIndex++)
        {
            var o=customDecals[customDecalIndex];if(!PreviewObjectVisible(o))continue;
            visualSeen++;if(DefinitelyOutsideCamera(o,camX,camY,targetW,targetH)){visualRendered++;continue;}RenderCustomDecal(cl,doc,o,camX,camY,targetW,targetH,roomSettings,atmosphere,paletteBytes);visualRendered++;any=true;
        }
        // Watcher WaterSurfaceLightSpawner creates WallLight objects directly from Toxic Brine
        // Water during Water construction. They live in ForegroundLights/Bloom; render them here
        // after LevelColor, never in the Background/Midground water pre-pass.
        if(atmosphere?.WaterRuntimeActive==true&&atmosphere.Water!=null&&IntegratedDevToolsRuntime.Amount("Toxic Brine Water")>0f)
            any|=RenderToxicBrineSurfaceLights(cl,doc,atmosphere,camX,camY,targetW,targetH,paletteBytes);
        bool terrainRendered=RenderTerrainRuntime(cl,doc,state,cam,rainWorldRoot,camX,camY,targetW,targetH,atmosphere,paletteBytes);if(terrainRendered)any=true;
        // Watcher MaskMaker owns ONE _RippleMask for the camera. All CosmeticRipple ShiftMask
        // sources are accumulated into it by material queue (normal, inverted erase), RippleGrab
        // feeds the persistent half-res saved history back, SaveRippleMask updates that history,
        // and LevelBlend/LevelColor run once for the whole camera. Never composite per object here.
        int cosmeticRippleCount=0,gameplayRippleCount=0;
        var cosmeticRippleObjects=IntegratedDevToolsRuntime.GetObjects("CosmeticRipple");
        for(int rippleIndex=0;rippleIndex<cosmeticRippleObjects.Count;rippleIndex++)
        {
            var ripple=cosmeticRippleObjects[rippleIndex];
            if(RRIsGameplayCosmeticRipple(ripple))gameplayRippleCount++;else if(RRIsNormalCosmeticRipple(ripple))cosmeticRippleCount++;
        }
        if(cosmeticRippleCount+gameplayRippleCount>0)
        {
            visualSeen+=cosmeticRippleCount+gameplayRippleCount;
            bool dr=RenderCosmeticRippleAggregate(cl,doc,state,cam,camX,camY,targetW,targetH,atmosphere,roomSettings,outputFramebuffer);
            visualRendered+=cosmeticRippleCount+gameplayRippleCount;if(dr)any=true;if(outputFramebuffer!=null)cl.SetFramebuffer(outputFramebuffer);
        }
        // Room.Loaded/NowViewed effect-owned systems. Lightning is a room-wide palette/fog/light
        // modifier; GreenSparks/ZeroG/Corruption/VoidSpawn are regular runtime drawables.
        bool decorationEffectsRendered=RenderDecorationEffects(cl,doc,state,camX,camY,targetW,targetH,atmosphere,roomSettings,paletteBytes);
        if(decorationEffectsRendered)any=true;
        // Room.Loaded normally creates these effect-owned cosmetic systems once. The editor runtime
        // deliberately removes only that reload gate: the same effect amount/data still controls them.
        bool skyDandelionsRendered=RenderSkyDandelionsEffect(cl,doc,camX,camY,targetW,targetH,atmosphere,roomSettings,paletteBytes);
        if(skyDandelionsRendered)any=true;
        bool fairyRendered=RenderFairyParticlesEffect(cl,state,camX,camY,targetW,targetH,atmosphere,roomSettings,paletteBytes);
        if(fairyRendered)any=true;
        bool gameplayEffectsRendered=RenderGameplayEffects(cl,doc,state,camX,camY,targetW,targetH,atmosphere,roomSettings,paletteBytes);
        if(gameplayEffectsRendered)any=true;
        // DeathFallGraphic is room-owned, not DeathFallFocus-owned. Rain World creates one whenever
        // RoomRequiresDeathFall is true; focus objects only alter its chosen camera-height anchor.
        bool deathFallRendered=RenderDeathFallGraphicGameplay(cl,doc,state,cam,camX,camY,targetW,targetH,atmosphere);
        if(deathFallRendered)any=true;
        // ShortcutGraphics owns RoomExit symbols. The three ExitSymbol* placed objects only modify
        // that global per-exit sprite; Hidden must therefore suppress the default ShortcutDots too.
        bool exitSymbolsRendered=RenderGameplayExitSymbols(cl,doc,state,cam,camX,camY,targetW,targetH,paletteBytes);
        if(exitSymbolsRendered)any=true;
        int urbanLifeIndex=0;
        // Classification is structural editor data, not per-frame animation state. Cache the live
        // object references by DevTools revision so rooms with many logic/session objects do not
        // repeat HashSet/string classification for every camera every frame.
        foreach(var o in VisualObjects(state))
        {
            if(!PreviewObjectVisible(o))continue;
            if(string.Equals(o.Type,"CustomDecal",StringComparison.OrdinalIgnoreCase))continue;
            visualSeen++;
            if(DefinitelyOutsideCamera(o,camX,camY,targetW,targetH)){visualRendered++;continue;}
            if(string.Equals(o.Type,"SnowSource",StringComparison.OrdinalIgnoreCase))continue; // dedicated exact renderer owns it
            if(IsGameplayVisualType(o.Type))
            {
                bool dg=RenderGameplayObject(cl,doc,state,o,cam,camX,camY,targetW,targetH,atmosphere,paletteBytes);visualRendered++;if(dg)any=true;continue;
            }
            if(IsTerrainRuntimeType(o.Type)){visualRendered++;if(terrainRendered)any=true;continue;}
            if(IsRippleRuntimeType(o.Type))
            {
                // CosmeticRipple is rendered above as one MaskMaker/RippleCameraData camera aggregate.
                if(string.Equals(o.Type,"CosmeticRipple",StringComparison.OrdinalIgnoreCase))continue;
                bool dr=RenderRippleObject(cl,doc,state,o,camX,camY,targetW,targetH,atmosphere,paletteBytes,roomSettings);visualRendered++;if(dr)any=true;continue;
            }
            if(IsTutorialVisualType(o.Type))
            {
                bool dt=RenderTutorialObject(cl,doc,o,camX,camY,targetW,targetH,atmosphere,paletteBytes);visualRendered++;if(dt)any=true;continue;
            }
            if(IsConsumableType(o.Type))
            {
                bool dc=RenderConsumable(cl,doc,o,camX,camY,targetW,targetH,atmosphere,paletteBytes);visualRendered++;if(dc)any=true;continue;
            }
            if(IsCoralBrainRuntimeType(o.Type))
            {
                if(string.Equals(o.Type,"ZapCoil",StringComparison.OrdinalIgnoreCase)&&IntegratedDevToolsRuntime.GetEffect("WaterLights")!=null&&IntegratedDevToolsRuntime.GetEffect("WaterLights").Amount>0f){visualRendered++;continue;}
                bool drew=RenderCoralBrainObject(cl,doc,state,o,camX,camY,targetW,targetH,atmosphere,roomSettings,paletteBytes);
                visualRendered++;if(drew)any=true;continue;
            }
            if(IsWaterRuntimeType(o.Type))
            {
                // Background/Midground Water objects are rendered before LevelColor by RenderPreLevelWater.
                visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"FairyParticleSettings",StringComparison.OrdinalIgnoreCase))
            {
                // Global FairyParticles effect renderer owns this object. Without the effect it is
                // correctly inert, matching Room.Loaded().
                visualRendered++;if(fairyRendered)any=true;continue;
            }
            if(string.Equals(o.Type,"DandelionPatch",StringComparison.OrdinalIgnoreCase))
            {
                bool drewPatch=RenderDandelionPatchExact(cl,doc,o,camX,camY,targetW,targetH,atmosphere,paletteBytes);visualRendered++;if(drewPatch)any=true;continue;
            }
            if(string.Equals(o.Type,"LightSource",StringComparison.OrdinalIgnoreCase))
            {
                if(IntegratedDevToolsRuntime.GetEffect("WaterLights")!=null&&IntegratedDevToolsRuntime.GetEffect("WaterLights").Amount>0f){visualRendered++;continue;}
                RenderLightSource(cl,o,camX,camY,targetW,targetH,roomSettings,atmosphere,effectColor1,effectColor2,levelPixels,paletteBytes);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"LightBeam",StringComparison.OrdinalIgnoreCase))
            {
                if(IntegratedDevToolsRuntime.GetEffect("WaterLights")!=null&&IntegratedDevToolsRuntime.GetEffect("WaterLights").Amount>0f){visualRendered++;continue;}
                RenderLightBeam(cl,o,camX,camY,targetW,targetH,roomSettings,atmosphere,levelPixels,paletteBytes);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"LightFixture",StringComparison.OrdinalIgnoreCase))
            {
                RenderLightFixture(cl,state,o,camX,camY,targetW,targetH,roomSettings,atmosphere,paletteBytes);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"SteamPipe",StringComparison.OrdinalIgnoreCase)||string.Equals(o.Type,"WallSteamer",StringComparison.OrdinalIgnoreCase))
            {
                RenderSteamPipe(cl,o,camX,camY,targetW,targetH,atmosphere,paletteBytes,string.Equals(o.Type,"WallSteamer",StringComparison.OrdinalIgnoreCase));visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"Rainbow",StringComparison.OrdinalIgnoreCase)||string.Equals(o.Type,"RainbowNoFade",StringComparison.OrdinalIgnoreCase))
            {
                RenderRainbow(cl,o,camX,camY,targetW,targetH,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"SpotLight",StringComparison.OrdinalIgnoreCase))
            {
                // Owned by RenderPreLevelShadows() because vanilla adds it to RoomCamera "Shadows" before LevelColor.
                visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"AdjustableFan",StringComparison.OrdinalIgnoreCase))
            {
                RenderSpinningFanExact(cl,o,camX,camY,targetW,targetH,atmosphere,false);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"HugeTurbine",StringComparison.OrdinalIgnoreCase))
            {
                RenderSpinningFanExact(cl,o,camX,camY,targetW,targetH,atmosphere,true);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"FloatingDebris",StringComparison.OrdinalIgnoreCase))
            {
                RenderFloatingDebrisExact(cl,o,camX,camY,targetW,targetH,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"GooDrips",StringComparison.OrdinalIgnoreCase))
            {
                RenderGooDripsExact(cl,doc,o,camX,camY,targetW,targetH,atmosphere,paletteBytes);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"PomegranateVine",StringComparison.OrdinalIgnoreCase))
            {
                RenderPomegranateVineExact(cl,doc,o,camX,camY,targetW,targetH,atmosphere,paletteBytes);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"LobeTree",StringComparison.OrdinalIgnoreCase))
            {
                RenderLobeTreeExact(cl,doc,o,camX,camY,targetW,targetH,atmosphere,paletteBytes);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"PlateTree",StringComparison.OrdinalIgnoreCase)||string.Equals(o.Type,"RotPlateTree",StringComparison.OrdinalIgnoreCase))
            {
                bool rotPlate=string.Equals(o.Type,"RotPlateTree",StringComparison.OrdinalIgnoreCase);
                if(!rotPlate&&atmosphere?.ShowEffects==true)
                {
                    float infection=Math.Clamp(IntegratedDevToolsRuntime.Amount("Sentient Rot Infection"),0f,1f);
                    float plateRad=o.Handle.LengthSquared()>=1f?o.Handle.Length():new Vector2(FieldFloat(o,"handlePos.x",0f),FieldFloat(o,"handlePos.y",100f)).Length();
                    rotPlate=infection>=1f||(infection>=.5f&&((int)(plateRad+MathF.Abs(o.Pos.X))%2==0));
                    if(rotPlate)RuntimeObjectLog.WriteOnce("EFFECT-DEPENDENCY","Sentient Rot Infection","RoomEffect","PlateTree.Update","0.3.319 normal PlateTree converts to Rot at amount==1, or at amount>=.5 when (int)(Data.Rad + abs(pos.x)) is even, matching source; nearby rwtw_platetree SpotSound muting remains audio-only in Preview.");
                }
                RenderPlateTree(cl,doc,o,camX,camY,targetW,targetH,paletteBytes,levelPixels,atmosphere,rotPlate);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"LanternOnStick",StringComparison.OrdinalIgnoreCase))
            {
                RenderLanternOnStick(cl,o,camX,camY,targetW,targetH,paletteBytes,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"LocalBlizzard",StringComparison.OrdinalIgnoreCase))
            {
                RenderLocalBlizzardExact(cl,o,camX,camY,targetW,targetH,roomSettings,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"CellDistortion",StringComparison.OrdinalIgnoreCase))
            {
                RenderCellDistortionExact(cl,o,camX,camY,targetW,targetH,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"EnergySwirl",StringComparison.OrdinalIgnoreCase))
            {
                RenderEnergySwirlExact(cl,o,camX,camY,targetW,targetH,atmosphere,effectColor1,effectColor2,levelPixels,paletteBytes);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"LightningMachine",StringComparison.OrdinalIgnoreCase))
            {
                RenderLightningMachineExact(cl,doc,o,camX,camY,targetW,targetH,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"InsectGroup",StringComparison.OrdinalIgnoreCase))
            {
                // Non-Ant group members were emitted in the real Midground pre-LevelColor pass.
                // This call emits only Ant/SpecificDepth and FireFly LightSource foreground work.
                if(RenderInsectGroupSource(cl,doc,o,camX,camY,targetW,targetH,atmosphere,paletteBytes,true))any=true;visualRendered++;continue;
            }
            if(string.Equals(o.Type,"BlinkingFlower",StringComparison.OrdinalIgnoreCase))
            {
                RenderBlinkingFlowerExact(cl,o,camX,camY,targetW,targetH,atmosphere,levelPixels,paletteBytes);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"BrainMold",StringComparison.OrdinalIgnoreCase))
            {
                RenderBrainMoldForced(cl,doc,state,o,camX,camY,targetW,targetH,paletteBytes);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"FlameJet",StringComparison.OrdinalIgnoreCase))
            {
                RenderFlameJetForced(cl,o,camX,camY,targetW,targetH,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"OEsphere",StringComparison.OrdinalIgnoreCase))
            {
                RenderOESphereForced(cl,o,camX,camY,targetW,targetH,paletteBytes,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"AetherRainbow",StringComparison.OrdinalIgnoreCase))
            {
                RenderAetherRainbowForced(cl,o,camX,camY,targetW,targetH,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"WallLight",StringComparison.OrdinalIgnoreCase))
            {
                RenderWallLightForced(cl,o,camX,camY,targetW,targetH,paletteBytes,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"SKLightningRod",StringComparison.OrdinalIgnoreCase))
            {
                RenderSKLightningRodForced(cl,o,camX,camY,targetW,targetH,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"UrbanLife",StringComparison.OrdinalIgnoreCase))
            {
                RenderUrbanLifeForced(cl,o,cam,camX,camY,targetW,targetH,paletteBytes,urbanLifeIndex++,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"UrbanLifePath",StringComparison.OrdinalIgnoreCase))
            {
                // Vanilla UrbanLifePath is not a visible colored sprite. It writes PuppetPart masks to UrbanShadowsGrab; prepass above owns it.
                visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"UrbanCandles",StringComparison.OrdinalIgnoreCase))
            {
                RenderUrbanCandlesForced(cl,o,camX,camY,targetW,targetH,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"UrbanCandleHolder",StringComparison.OrdinalIgnoreCase))
            {
                RenderUrbanCandleHolderForced(cl,o,camX,camY,targetW,targetH,atmosphere);visualRendered++;any=true;continue;
            }
            if(string.Equals(o.Type,"KarmaFlowerPatch",StringComparison.OrdinalIgnoreCase))
            {
                RenderKarmaFlowerPatchForced(cl,doc,state,o,camX,camY,targetW,targetH,atmosphere,paletteBytes);visualRendered++;any=true;continue;
            }
            if(warned.Add(o.Type)) RuntimeObjectLog.Write("UNIMPLEMENTED-VISUAL",o.Type,o.DataClass,o.Representation);
        }
        // OverseerHologram.AddToContainer(null) routes the entire advertisement lease to Bloom
        // (RoomCamera layer 11), above ForegroundLights/Water/GrabShaders. Draw it after ordinary
        // PlacedObject visuals so its HologramImage GrabPass snapshots the same late screen stage.
        bool advertisementsRendered=RenderAdvertisementsEffect(cl,doc,state,camX,camY,targetW,targetH,atmosphere);
        if(advertisementsRendered)any=true;
        if(visualSeen>0)status=$"PlacedObject runtime: rendered {visualRendered} visual object(s); {Math.Max(0,visualSeen-visualRendered-(IntegratedDevToolsRuntime.HasObject("SnowSource")?1:0))} visual adapter(s) still explicit-missing.";
        return any;
    }

    private ushort[] GridIndicesForDiv(int div)
    {
        if(gridIndexScratchByDiv.TryGetValue(div,out var ii))return ii;
        ii=new ushort[div*div*6];int at=0,side=div+1;
        for(int y=0;y<div;y++)for(int x=0;x<div;x++)
        {
            ushort a=(ushort)(y*side+x),n2=(ushort)(a+1),n1=(ushort)((y+1)*side+x),c=(ushort)(n1+1);
            ii[at++]=a;ii[at++]=n2;ii[at++]=n1;ii[at++]=n2;ii[at++]=n1;ii[at++]=c;
        }
        gridIndexScratchByDiv[div]=ii;return ii;
    }

    private void RenderCustomDecal(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int targetW,int targetH,MainForm.PreviewRuntimeSettingsBridge roomSettings,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        string image=FieldString(o,"imageName","ph").Trim().ToLowerInvariant();
        if(!decalCache.TryGetLoaded(image,out var tex))
        {
            RuntimeObjectLog.WriteOnce("DECAL-SKIP",image,o.DataClass,o.Representation,"texture was not prepared before CommandList.Begin");
            return;
        }
        var q=objectQuadScratch;q[0]=o.Pos;q[1]=o.Pos+ObjectHandle(o,0);q[2]=o.Pos+ObjectHandle(o,1);q[3]=o.Pos+ObjectHandle(o,2);
        float longest=0f;for(int i=0;i<3;i++)longest=Math.Max(longest,Vector2.Distance(q[i],q[i+1]));longest=Math.Max(longest,Vector2.Distance(q[0],q[3]));
        int div=Math.Clamp((int)MathF.Round(longest/150f),1,20);
        int vc=(div+1)*(div+1),ic=div*div*6;
        if(decalVertexCursor+(uint)vc>(uint)DecalVertexCapacity||decalIndexCursor+(uint)ic>(uint)DecalIndexCapacity)
        {
            RuntimeObjectLog.WriteOnce("GPU-DRAW-LIMIT","CustomDecal",o.DataClass,o.Representation,"decal mesh arena exhausted for submitted frame; extra decals skipped");return;
        }

        // CustomDecalData stores From/To exactly as 0..1 and Decal.shader compares them
        // directly against fmod(encodedRed-1,30)/30.  Do not silently swap invalid values:
        // vanilla DevTools prevents the invalid state while dragging, and imported raw data must
        // keep the same semantics the game would have.
        float from=Math.Clamp(FieldFloat(o,"fromDepth",0f),0f,1f),to=Math.Clamp(FieldFloat(o,"toDepth",1f),0f,1f),noise=Math.Clamp(FieldFloat(o,"noise",0f),0f,1f);
        var corners=customDecalCornerScratch;
        for(int i=0;i<4;i++)
        {
            corners[i*2]=Math.Clamp(FieldFloat(o,CustomDecalAlphaKeys[i],.5f),0f,1f);
            corners[i*2+1]=Math.Clamp(FieldFloat(o,CustomDecalErosionKeys[i],0f),0f,1f);
        }
        int seed=(int)(q[0].X+q[0].Y+q[1].X+q[1].Y+q[2].X+q[2].Y+q[3].X+q[3].Y);
        var rng=new DecalRandom(seed);
        if(!decalVertexScratchByDiv.TryGetValue(div,out var vv)){vv=new DecalVertex[vc];decalVertexScratchByDiv[div]=vv;}
        for(int ix=0;ix<=div;ix++)
        {
            float fx=ix/(float)div;
            for(int iy=0;iy<=div;iy++)
            {
                float fy=iy/(float)div;
                Vector2 A1=Vector2.Lerp(q[0],q[1],fy);
                Vector2 B2=Vector2.Lerp(q[1],q[2],fx);
                Vector2 B1=Vector2.Lerp(q[3],q[2],fy);
                Vector2 A2=Vector2.Lerp(q[0],q[3],fx);
                float f1=Lerp(Lerp(corners[7],corners[5],fx),Lerp(corners[1],corners[3],fx),fy);
                float f2=Lerp(Lerp(corners[6],corners[4],fx),Lerp(corners[0],corners[2],fx),fy);
                float a1=MathF.Pow(Math.Max(0f,f1),1f+Lerp(-.5f,.5f,rng.Value())*noise);
                float a2=MathF.Pow(Math.Max(0f,f2),1f+Lerp(-.5f,.5f,rng.Value())*noise);
                float b=Lerp(a1,rng.Value(),noise*MathF.Pow(Math.Max(0f,1f-2f*MathF.Abs(a1-.5f)),2.5f));
                float a3=Lerp(a2,rng.Value(),noise*MathF.Pow(Math.Max(0f,1f-2f*MathF.Abs(b-.5f)),2.5f));
                Vector2 world=LineIntersection(A1,B1,A2,B2);
                Vector2 suv=new((world.X-camX)/Math.Max(1,targetW),(world.Y-camY)/Math.Max(1,targetH));
                vv[iy*(div+1)+ix]=new DecalVertex(ToClip(world,camX,camY,targetW,targetH),new Vector2(fx,fy),suv,new Vector4(from,to,b,a3));
            }
        }
        ushort[] ii=GridIndicesForDiv(div);
        bool nonFinite=false;for(int i=0;i<vc;i++)if(!float.IsFinite(vv[i].Position.X)||!float.IsFinite(vv[i].Position.Y)){nonFinite=true;break;}
        if(nonFinite){RuntimeObjectLog.WriteOnce("GPU-SKIP-NONFINITE","CustomDecal",o.DataClass,o.Representation,"non-finite quad/grid vertex rejected before GPU upload");return;}

        uint vStart=decalVertexCursor,iStart=decalIndexCursor;
        cl.UpdateBuffer(decalVb,vStart*(uint)Marshal.SizeOf<DecalVertex>(),vv);
        cl.UpdateBuffer(decalIb,iStart*(uint)sizeof(ushort),ii);

        var g=decalGlobalsScratch;Array.Clear(g,0,g.Length);
        g[0]=-.5f/1400f;g[1]=.5f/800f;g[2]=(targetW-.5f)/1400f;g[3]=(targetH+.5f)/800f;
        g[4]=targetW;g[5]=targetH;g[6]=1f/Math.Max(1,targetW);g[7]=1f/Math.Max(1,targetH);
        float ang=(doc.LightAngle+90f)*MathF.PI/180f;g[8]=MathF.Cos(ang);g[9]=MathF.Sin(ang);g[10]=1f/1400f;g[11]=1f/800f;
        float light=1f;if(atmosphere!=null&&atmosphere.ShowEffects&&roomSettings!=null&&roomSettings.Clouds!=0f)light=Lerp(1f,-1f,Math.Clamp(roomSettings.Clouds,0f,1f));
        g[12]=atmosphere?.ShaderRainTime??0f;g[13]=light;g[14]=ComputeFogAmountFromPaletteBytes(paletteBytes);
        if(doc.HasWater)
        {
            float surface=atmosphere?.Water?.OriginalWaterLevel??(doc.WaterLevel*20f+10f);float n=surface+100f;
            g[15]=InverseLerp(800f,0f,n-camY);
        }
        else g[15]=-10f;
        g[16]=roomSettings!=null&&roomSettings.WetTerrain?1f:0f;g[17]=atmosphere?.CloudShaderSpeed??0f;
        cl.UpdateBuffer(activeCameraBindings.DecalGlobals,0,g);
        var rs=DecalSetFor(tex);if(rs==null)return;
        cl.SetPipeline(decalPipe);cl.SetVertexBuffer(0,decalVb);cl.SetIndexBuffer(decalIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,rs);cl.DrawIndexed((uint)ic,1,iStart,(int)vStart,0);
        decalVertexCursor+=(uint)vc;decalIndexCursor+=(uint)ic;
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","CustomDecal",o.DataClass,o.Representation,$"0.3.81 exact 30-level depth gate + CustomDecal.cs gridDiv={div} + exact PNG {tex.Width}x{tex.Height} + Decal.shader depth/noise/alpha/erosion/palette/shadow/wet-terrain path; image={image}");
    }


    public bool RenderWaterLightsLayer(CommandList cl,LevelDocument doc,int cam,int targetW,int targetH,IntegratedDevToolsState state,MainForm.PreviewRuntimeSettingsBridge roomSettings,RuntimeAtmosphereLayer atmosphere,Vector4 effectColor1,Vector4 effectColor2,byte[] levelPixels,byte[] paletteBytes)
    {
        var fx=IntegratedDevToolsRuntime.GetEffect("WaterLights");if(fx==null||fx.Amount<=0f||state?.Objects==null)return false;
        float camX=0,camY=0;if(doc?.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count){Vector2 rc=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);camX=rc.X;camY=rc.Y;}
        bool any=false;
        foreach(var o in VisualObjects(state))
        {
            if(!PreviewObjectVisible(o))continue;
            if(o==null)continue;
            if(DefinitelyOutsideCamera(o,camX,camY,targetW,targetH))continue;
            if(string.Equals(o.Type,"LightSource",StringComparison.OrdinalIgnoreCase)){RenderLightSource(cl,o,camX,camY,targetW,targetH,roomSettings,atmosphere,effectColor1,effectColor2,levelPixels,paletteBytes);any=true;}
            else if(string.Equals(o.Type,"LightBeam",StringComparison.OrdinalIgnoreCase)){RenderLightBeam(cl,o,camX,camY,targetW,targetH,roomSettings,atmosphere,levelPixels,paletteBytes);any=true;}
            else if(string.Equals(o.Type,"ZapCoil",StringComparison.OrdinalIgnoreCase)){RenderZapCoil(cl,state,o,camX,camY,targetW,targetH,atmosphere);any=true;}
        }
        if(any)RuntimeObjectLog.WriteOnce("EFFECT-RUNTIME","WaterLights","RoomEffect","LightSource/LightBeam/ZapCoil.AddToContainer","Amount > 0 reroutes affected light visuals to the Water container; The preview defers these three renderers until the Water layer instead of drawing them in ForegroundLights/Foreground");
        return any;
    }

    private void RenderLightSource(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int targetW,int targetH,MainForm.PreviewRuntimeSettingsBridge roomSettings,RuntimeAtmosphereLayer atmosphere,Vector4 effectColor1,Vector4 effectColor2,byte[] levelPixels,byte[] paletteBytes)
    {
        float rad=Math.Max(1f,o.Radius);
        float sx=o.Pos.X-camX,sy=o.Pos.Y-camY;
        float sw=Math.Max(1,targetW),sh=Math.Max(1,targetH);
        float l=(sx-rad)/sw,r=(sx+rad)/sw,b=(sy-rad)/sh,t=(sy+rad)/sh;
        float clipL=l*2f-1f,clipR=r*2f-1f,clipB=b*2f-1f,clipT=t*2f-1f;
        var v=lightQuadScratch;
        v[0]=new Vertex(clipL,clipT,0,1,l,t);v[1]=new Vertex(clipR,clipT,1,1,r,t);v[2]=new Vertex(clipR,clipB,1,0,r,b);v[3]=new Vertex(clipL,clipB,0,0,l,b);
        int lightSlot=ReserveLightSlot();if(lightSlot<0)return;
        uint lightVertexStart=(uint)(lightSlot*4);
        cl.UpdateBuffer(vb,lightVertexStart*(uint)Marshal.SizeOf<Vertex>(),v);
        float strength=FieldFloat(o,"strength",1f);
        string color=FieldString(o,"colorType","Environment");
        float colorMode=color.Equals("White",StringComparison.OrdinalIgnoreCase)?1:color.Equals("EffectColor1",StringComparison.OrdinalIgnoreCase)?2:color.Equals("EffectColor2",StringComparison.OrdinalIgnoreCase)?3:0;
        bool flat=FieldBool(o,"flat",false);
        string blink=FieldString(o,"blinkType","None");
        float blinkRate=FieldFloat(o,"blinkRate",0f);
        float blinkMul=Blink(blink,blinkRate,atmosphere);
        bool fadeWithSun=FieldBool(o,"fadeWithSun",true);
        bool nightLight=FieldBool(o,"nightLight",false);
        float temporal=ComputeVanillaTemporalAlpha(fadeWithSun,nightLight,roomSettings,atmosphere);
        float darken=roomSettings==null?0f:Math.Clamp(roomSettings.DarkenLights,0f,1f);
        var g=lightGlobalsScratch;Array.Clear(g,0,g.Length);
        // Rain World resolves color BEFORE DrawSprites:
        // Environment -> RoomCamera.PixelColorAtCoordinate(pos)
        // EffectColor1/2 -> LightSource.ApplyPalette()
        // then every mode passes through LightSource.color (normalize RGB, retain max channel as colorAlpha).
        Vector4 rawColor=colorMode==0
            ? PixelColorAtCoordinate(levelPixels,targetW,targetH,sx,sy,paletteBytes)
            : (colorMode==2?effectColor1:(colorMode==3?effectColor2:new Vector4(1,1,1,1)));
        Vector4 normalized=NormalizeLightColorCpu(rawColor,out float ca);
        // Assembly-CSharp/LightSource.color stores max(R,G,B) as colorAlpha, normalizes RGB by
        // that value, and DrawSprites multiplies sprite alpha by colorAlpha. This applies to
        // Environment too: PixelColorAtCoordinate() is NOT hue-only. Keep ca for every ColorType.
        g[0]=normalized.X;g[1]=normalized.Y;g[2]=normalized.Z;
        g[3]=Math.Clamp(strength*blinkMul*temporal*(1f-darken),0f,1f);
        g[4]=colorMode;g[5]=flat?1f:0f;g[6]=ca;
        g[8]=sx/sw;g[9]=sy/sh;
        g[12]=targetW;g[13]=targetH;g[14]=1f/Math.Max(1,targetW);g[15]=1f/Math.Max(1,targetH);
        cl.UpdateBuffer(lightGlobalsRing[lightSlot],0,g);
        var lightSet=LightSetForSlot(lightSlot);if(lightSet==null)return;
        cl.SetPipeline(lightPipe);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,lightSet);cl.DrawIndexed(6,1,0,(int)lightVertexStart,0);
        RuntimeObjectLog.WriteOnce("RENDER","LightSource","PlacedObject.LightSourceData","LightSourceRepresentation","0.3.470 Assembly match: Environment/White/EffectColor1/2 all use LightSource.color normalization + colorAlpha intensity; exact PixelColorAtCoordinate / ApplyPalette sources retained; ForegroundLights");
    }


    private void RenderLightBeam(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int targetW,int targetH,MainForm.PreviewRuntimeSettingsBridge roomSettings,RuntimeAtmosphereLayer atmosphere,byte[] levelPixels,byte[] paletteBytes)
    {
        var q=objectQuadScratch;
        q[0]=o.Pos;q[1]=o.Pos+ObjectHandle(o,0);q[2]=o.Pos+ObjectHandle(o,1);q[3]=o.Pos+ObjectHandle(o,2);

        float maxEdge=0f;
        for(int i=0;i<3;i++)maxEdge=Math.Max(maxEdge,Vector2.Distance(q[i],q[i+1]));
        maxEdge=Math.Max(maxEdge,Vector2.Distance(q[0],q[3]));
        int gridDiv=Math.Clamp((int)MathF.Round(maxEdge/250f,MidpointRounding.ToEven),1,20);

        int side=gridDiv+1,vc=side*side;
        if(!beamVertexScratchByDiv.TryGetValue(gridDiv,out var verts)){verts=new Vertex[vc];beamVertexScratchByDiv[gridDiv]=verts;}
        float sw=Math.Max(1,targetW),sh=Math.Max(1,targetH);
        for(int ix=0;ix<=gridDiv;ix++)
        {
            float fx=ix/(float)gridDiv;
            for(int iy=0;iy<=gridDiv;iy++)
            {
                float fy=iy/(float)gridDiv;
                Vector2 A1=Vector2.Lerp(q[0],q[1],fy);
                Vector2 B2=Vector2.Lerp(q[1],q[2],fx);
                Vector2 B1=Vector2.Lerp(q[3],q[2],fy);
                Vector2 A2=Vector2.Lerp(q[0],q[3],fx);
                Vector2 world=LineIntersection(A1,B1,A2,B2);
                float sx=world.X-camX,sy=world.Y-camY;
                verts[iy*side+ix]=new Vertex(sx/sw*2f-1f,sy/sh*2f-1f,fx,fy,sx/sw,sy/sh);
            }
        }
        ushort[] inds=GridIndicesForDiv(gridDiv);

        float alpha=Math.Clamp(FieldFloat(o,"alpha",0.4f),0f,1f);
        float band=MathF.Floor(alpha*3f);
        float low=(1f/3f)*band,high=(1f/3f)*(band+1f);
        float frac=InverseLerp(low,high,alpha);
        if(FieldBool(o,"sun",true))frac*=1f; // vanilla steady RainCycle.ShaderLight branch
        float nightFade=ComputeNightOnlyFade(FieldBool(o,"nightLight",false),roomSettings,atmosphere);
        float blink=Blink(FieldString(o,"blinkType","None"),FieldFloat(o,"blinkRate",0f),atmosphere);
        float darken=roomSettings==null?0f:Math.Clamp(roomSettings.DarkenLights,0f,1f);
        float drawAlpha=((Lerp(low,high,frac)-low)*nightFade*blink+low)*(1f-darken);

        Vector4 palLit=PalettePixel(paletteBytes,8,5);
        Vector4 env=PixelColorAtCoordinate(levelPixels,targetW,targetH,q[1].X-camX,q[1].Y-camY,paletteBytes);
        Vector4 raw=Lerp(Lerp(palLit,new Vector4(1,1,1,1),Math.Clamp(FieldFloat(o,"colorA",0f),0f,1f)),env,Math.Clamp(FieldFloat(o,"colorB",0f),0f,1f));
        Vector4 color=NormalizeLightColorCpu(raw,out _); // LightBeam.color normalizes, but does NOT multiply alpha by colorAlpha.

        cl.UpdateBuffer(beamVb,0,verts);
        cl.UpdateBuffer(beamIb,0,inds);
        var bg=beamGlobalsScratch;bg[0]=color.X;bg[1]=color.Y;bg[2]=color.Z;bg[3]=drawAlpha;bg[4]=targetW;bg[5]=targetH;bg[6]=1f/Math.Max(1,targetW);bg[7]=1f/Math.Max(1,targetH);
        cl.UpdateBuffer(beamGlobals,0,bg);
        cl.SetPipeline(beamPipe);
        cl.SetVertexBuffer(0,beamVb);
        cl.SetIndexBuffer(beamIb,IndexFormat.UInt16);
        cl.SetGraphicsResourceSet(0,activeCameraBindings?.BeamSet);
        cl.DrawIndexed((uint)inds.Length,1,0,0,0);
        RuntimeObjectLog.WriteOnce("RENDER","LightBeam","LightBeam.LightBeamData","LightBeamRepresentation","0.3.72 exact grid mesh + LightBeam.cs color/alpha bands + LightBeam.shader depth gate; ForegroundLights");
    }

    private static float FixtureLightAlpha(float sourceAlpha,float affectedByPaletteDarkness,float paletteDarkness,float darkenMul)
    {
        // LightSource.DrawSprites(): alpha *= Lerp(1, Room.Darkness(pos), affectedByPaletteDarkness)
        //                                  * (1 - room.darkenLightsFactor).
        // Room.Darkness(pos) resolves to RoomCamera.PaletteDarkness() for the room camera.
        return Math.Clamp(sourceAlpha*Lerp(1f,paletteDarkness,Math.Clamp(affectedByPaletteDarkness,0f,1f))*darkenMul,0f,1f);
    }

    private IntegratedDevToolsState.ObjectInstance FindZapCoilForLight(IntegratedDevToolsState state,Vector2 pos)
    {
        if(state?.Objects==null)return null;
        var coils=IntegratedDevToolsRuntime.GetObjects("ZapCoil");
        for(int ci=0;ci<coils.Count;ci++)
        {
            var candidate=coils[ci];if(candidate==null)continue;
            // ZapCoil.GetFloatRect expands the authored grid rect by two pixels on each side:
            // left/bottom = tile*20-2, right/top = tile*20+22. FloatRect.Vector2Inside is strict.
            var rr=CBGridRect(candidate);
            if(pos.X>rr.l-2f&&pos.X<rr.r+2f&&pos.Y>rr.b-2f&&pos.Y<rr.t+2f)return candidate;
        }
        return null;
    }

    private void RenderLightFixture(CommandList cl,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int targetW,int targetH,MainForm.PreviewRuntimeSettingsBridge roomSettings,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        string type=FieldString(o,"type","RedLight");
        int seed=Math.Clamp((int)MathF.Round(FieldFloat(o,"randomSeed",0f)),0,100);
        double now=atmosphere?.RuntimeTime??0.0;
        float t=(float)now;
        // RoomCamera builds RoomPalette.darkness as 1 - paletteTexture.GetPixel(30,7).r.
        // This is the dependency that makes ordinary fixtures weak/invisible in bright palettes.
        float paletteDarkness=Math.Clamp(1f-PalettePixel(paletteBytes,30,7).X,0f,1f);
        float darkenMul=1f-(roomSettings==null?0f:Math.Clamp(roomSettings.DarkenLights,0f,1f));
        float electricPower=CBRoomElectricPower(state,now);

        if(type.Equals("RedLight",StringComparison.OrdinalIgnoreCase)||type.Equals("RedSubmersible",StringComparison.OrdinalIgnoreCase))
        {
            bool gravityDependent=CBEffectAmount(state,"BrokenZeroG")>0f&&seed>0;
            float noElectricity=1f-electricPower;
            // Redlight.Update(): under BrokenZeroG this becomes an emergency/no-power light.
            SampleRedlightRuntime(o,seed,atmosphere,gravityDependent,noElectricity,out float rr,out float aa,out float flatRad,out float flatAlpha);
            aa=FixtureLightAlpha(aa,1f,paletteDarkness,darkenMul);
            flatAlpha=FixtureLightAlpha(flatAlpha,1f,paletteDarkness,darkenMul);
            if(!RenderRedlightMaskExact(cl,o.Pos,rr,aa,camX,camY,targetW,targetH))
            {
                RuntimeObjectLog.WriteOnce("ASSET-NEEDED","LightMask0","Redlight.RedlightLight","Unity Resources","Exact RedLight needs Resources.Load(\"Atlases/LightMask0\"). RVE decodes that Texture2D directly from installed Rain World resources; circular LightSource is fallback only if the game resource cannot be read.");
                RenderExplicitLight(cl,o.Pos,rr,new Vector4(1,0,0,1),aa,camX,camY,targetW,targetH,false);
            }
            RenderExplicitLight(cl,o.Pos,flatRad,new Vector4(1,.05f,.05f,1),flatAlpha,camX,camY,targetW,targetH,true);
        }
        else if(type.Equals("HolyFire",StringComparison.OrdinalIgnoreCase))
        {
            // HolyFire's three LightSources + FlatLight are ordinary environmentalLight=false lights,
            // therefore affectedByPaletteDarkness defaults to 1. The cosmetic deerEyeB ripple does not.
            float lightMul=FixtureLightAlpha(1f,1f,paletteDarkness,darkenMul);
            for(int i=0;i<3;i++)
            {
                float u=i/2f;float hue=Lerp(.01f,.07f,u);
                Vector4 c=Hsl(hue,1f,.5f);
                float ph=t*(.9f+i*.17f)+seed*.19f+i*4.7f;
                Vector2 offs=new(MathF.Sin(ph*1.71f),MathF.Cos(ph*1.13f));offs*=18f+22f*Hash01(seed+i*73,(int)(t*8));
                float max=Lerp(400f,200f,u);float r=Lerp(50f,max,MathF.Sqrt(Hash01(seed+i*101,(int)(t*5)+i)));
                RenderExplicitLight(cl,o.Pos+offs,r,c,lightMul,camX,camY,targetW,targetH,false);
            }
            float flatSourceAlpha=Lerp(.2f,.4f,Hash01(seed+9,(int)(t*40)));
            RenderExplicitLight(cl,o.Pos,Lerp(24f,33f,Hash01(seed,(int)(t*40))),new Vector4(1,1,1,1),FixtureLightAlpha(flatSourceAlpha,1f,paletteDarkness,darkenMul),camX,camY,targetW,targetH,true);
            bool holyAtlas=true;
            for(int k=0;k<4;k++)
            {
                float age=Frac(t*1.7f+k*.23f+seed*.017f),life=1f-age;
                Vector2 p=o.Pos+new Vector2(MathF.Sin((seed+k)*2.17f)*5f,age*28f);
                Vector4 cc=Hsl(Lerp(.01f,.08f,life),1f,Lerp(.5f,1f,life*life*life));
                if(!DrawFutileSprite(cl,"deerEyeB",p,life,life,0f,cc,.5f,.5f,camX,camY,targetW,targetH))holyAtlas=false;
            }
            if(!holyAtlas)RuntimeObjectLog.WriteOnce("ATLAS-MISSING","HolyFire/deerEyeB","HolyFireSprite","RippleBasic","send Futile atlas if the game install keeps deerEyeB only in packed Unity resources");
        }
        else if(type.Equals("ZapCoilLight",StringComparison.OrdinalIgnoreCase))
        {
            float baseRad=Lerp(100f,2000f,seed/100f);
            float num=1f;
            var coil=FindZapCoilForLight(state,o.Pos);
            if(coil!=null)
            {
                var zs=StepZapCoilRuntimeState(state,coil,atmosphere);
                float ts=Math.Clamp((float)zs.Carry,0f,1f);
                float turnedOn=Lerp(zs.LastTurnedOn,zs.TurnedOn,ts);
                // ZapCoilLight.Update samples Random.value once here. Use a stable 40 Hz sample so
                // preview timing is deterministic while preserving the exact formula/range.
                int tick=(int)Math.Floor(now*40.0);
                float random=Hash01(HashCode.Combine((int)o.Pos.X,(int)o.Pos.Y,seed),tick);
                num=Lerp(1f,.85f,zs.SmoothDisruption*random)*turnedOn;
            }
            float rad=baseRad*Lerp(.5f,1f,num);
            float sourceAlpha=MathF.Pow(Math.Max(0f,num),.8f);
            // ZapCoilLight explicitly sets affectedByPaletteDarkness = .5.
            float alpha=FixtureLightAlpha(sourceAlpha,.5f,paletteDarkness,darkenMul);
            RenderExplicitLight(cl,o.Pos,rad,new Vector4(0,0,1,1),alpha,camX,camY,targetW,targetH,false);
        }
        else if(type.Equals("DeepProcessing",StringComparison.OrdinalIgnoreCase))
        {
            // DeepProcessingLight ignores palette darkness but follows Room.ElectricPower exactly.
            float rad=Lerp(80f,800f,seed/100f)*electricPower*Lerp(.9f,1.1f,Hash01(seed,(int)(t*40)));
            float alpha=FixtureLightAlpha(electricPower*.5f,0f,paletteDarkness,darkenMul);
            RenderExplicitLight(cl,o.Pos,rad,new Vector4(0,0,1,1),alpha,camX,camY,targetW,targetH,false);
        }
        else if(type.Equals("SlimeMoldLight",StringComparison.OrdinalIgnoreCase))
        {
            // SlimeMoldLight is not a LightSource object. Its DrawSprites() uses palette.darkness^0.5
            // directly and therefore does NOT inherit LightSource's darkenLightsFactor multiplier.
            float darkness=paletteDarkness;
            float fogAmount=Math.Clamp(1f-PalettePixel(paletteBytes,9,7).X,0f,1f);
            Vector4 fog=PalettePixel(paletteBytes,1,7);
            Vector4 slime=Lerp(Hsl(Lerp(.07f,.05f,darkness),1f,.55f),fog,Lerp(.25f,.35f,fogAmount)*Lerp(.1f,1f,darkness));
            uint srng=unchecked((uint)Math.Max(1,(int)(o.Pos.X+o.Pos.Y)));
            for(int i=0;i<5;i++)
            {
                Vector2 rv=RandomUnit(ref srng)*Next01(ref srng);
                float diameter=Lerp(70f,200f,Next01(ref srng));
                float baseAlpha=Lerp(.2f,.35f,Next01(ref srng));
                Vector2 p=o.Pos+rv*seed*2f;
                RenderExplicitLight(cl,p,diameter*.5f,slime,baseAlpha*MathF.Sqrt(darkness),camX,camY,targetW,targetH,false);
            }
        }
        else if(type.Equals("GlowWeedLight",StringComparison.OrdinalIgnoreCase))
        {
            // GlowWeedLight creates LightSource(... environmentalLight:true ...), so affectedByPaletteDarkness=0.
            float alpha=FixtureLightAlpha(.8f,0f,paletteDarkness,darkenMul);
            RenderExplicitLight(cl,o.Pos,(seed/100f)*500f,new Vector4(.8f,1f,.4f,1f),alpha,camX,camY,targetW,targetH,false);
        }
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","LightFixture",o.DataClass,o.Representation,$"0.3.431 LightFixture source-accurate pass: palette darkness={paletteDarkness:0.000}, darkenLightsMul={darkenMul:0.000}, electricPower={electricPower:0.000}; RedLight now uses literal LightSource.shader depth/shadow/highlight + authored LightMask0 _MainTex + LevelColor pre-grab mask; fixture dependencies preserved");
    }

    private void RenderSteamPipe(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int targetW,int targetH,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes,bool wallSteamer)
    {
        if(activeCameraBindings?.SteamSet==null)return;
        Vector2 h=o.Handle;if(h.LengthSquared()<.0001f)h=new Vector2(FieldFloat(o,"handlePos.x",0),FieldFloat(o,"handlePos.y",100));
        float rad=h.Length();float intensity=Math.Clamp(rad/250f,0f,1f);Vector2 direction=h.LengthSquared()>.0001f?Vector2.Normalize(h):Vector2.UnitY;
        if(!steamStates.TryGetValue(o,out var st)){st=new SteamPipeRuntimeState{Rng=(uint)Math.Max(1,(int)(MathF.Abs(o.Pos.X)*73856093f+MathF.Abs(o.Pos.Y)*19349663f)+17)};steamStates[o]=st;}
        double now=atmosphere?.RuntimeTime??0.0;if(st.LastTime<0)st.LastTime=now-1.0/40.0;
        double ticks=Math.Max(0.0,now-st.LastTime)*40.0+st.StepCarry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);st.StepCarry=ticks-Math.Floor(ticks);st.LastTime=now;
        for(int step=0;step<steps;step++)
        {
            float num=Math.Clamp(intensity,.01f,1f);
            // MoreSlugcats.SteamPipe.Update(): WallSteamer multiplies by
            // 1 - Clamp(room.game.world.rainCycle.TimeUntilRain / 1000,0,1).
            // Runtime Preview exposes the current rain state rather than Story RainCycle ticks:
            // Rain ON is the exact already-raining endpoint (TimeUntilRain <= 0 => 1),
            // Rain OFF is the far-from-rain endpoint (TimeUntilRain >= 1000 => 0).
            if(wallSteamer)num*=atmosphere!=null&&atmosphere.Rain?1f:0f;
            if(st.SteamCounter>0){st.SteamCounter+=wallSteamer?2:1;if(st.SteamCounter>(int)((200f+intensity*800f)*st.TimeBurst))st.SteamCounter=0;}
            else
            {
                st.Burst=intensity>=.5f?Rand(ref st.Rng,.2f,.35f):(intensity>=.25f?Rand(ref st.Rng,.1f,.2f):Rand(ref st.Rng,0,.1f));
                st.TimeBurst=Rand(ref st.Rng,.2f,.35f);
                if(num>0f)SpawnSteam(st,o.Pos,direction*intensity,num+st.Burst);
                st.SteamCounter=1;
            }
            UpdateSteamParticles(st,intensity,(atmosphere?.RuntimeTime??0.0)*40.0);
        }
        Vector4 fog=PalettePixel(paletteBytes,1,7);float fogMix=Lerp(.03f,.35f,PalettePixel(paletteBytes,30,7).X);Vector4 col=Lerp(fog,new Vector4(1,1,1,1),fogMix);
        float rain=(float)(atmosphere?.RuntimeTime??0.0)*.015f;
        foreach(var p in st.Particles)
        {
            if(p.Life<=0f)continue;float useLife=p.Life,useStretch=p.Stretched;
            float mid=MathF.Max(0,MathF.Sin(useLife*MathF.PI));float tt=MathF.Pow(MathF.Max(0,Lerp(mid,1f-useLife,.7f)),.8f);
            float r0=Lerp(4f,p.Rad,tt+useStretch),r1=1.5f*Lerp(2f,p.Rad,tt),r2=Lerp(4f,p.Rad,tt);
            Vector2 linger=p.Linger;DrawSteamQuad(cl,p.Pos,linger,r0,Vector2.Distance(p.Pos,linger)+r2,new Vector4(col.X,col.Y,col.Z,useLife),camX,camY,targetW,targetH,rain,true);
            DrawSteamQuad(cl,p.Pos,p.Pos,r1,r1,new Vector4(col.X,col.Y,col.Z,useLife),camX,camY,targetW,targetH,rain,false);
        }
        RuntimeObjectLog.WriteOnce("RENDER",o.Type,o.DataClass,o.Representation,wallSteamer
            ?$"0.3.92 FORCED-LIVE MoreSlugcats.SteamPipe WallSteamer exact rain-cycle endpoint mapping + double steamCounter tick + Steam.shader source-port; PreviewRain={(atmosphere?.Rain==true?"ON":"OFF")}; intensity={intensity:0.###}"
            :"0.3.92 MoreSlugcats.SteamPipe + Smoke.SteamSmoke particle lifetime/motion/radius + Futile/Steam.shader source-port; Water container semantics");
    }

    private static void SpawnSteam(SteamPipeRuntimeState st,Vector2 pos,Vector2 vel,float intensity)
    {
        float life=Lerp(60f,180f,Next01(ref st.Rng)*intensity);float ang=Next01(ref st.Rng)*MathF.PI*2f;
        var p=new SteamParticleState{Pos=pos,LastPos=pos,Origin=pos,Vel=vel,LifeTime=life,Life=1,LastLife=1,Rad=Lerp(108f,286f,Next01(ref st.Rng))*Lerp(.5f,1f,intensity),Intensity=intensity,MoveDir=Next01(ref st.Rng)*360f,UpForce=Next01(ref st.Rng)*100f/life};
        p.Linger=pos+new Vector2(MathF.Cos(ang),MathF.Sin(ang))*Next01(ref st.Rng);p.LastLinger=p.Linger;st.Particles.Add(p);if(st.Particles.Count>64)st.Particles.RemoveAt(0);
    }
    private static void UpdateSteamParticles(SteamPipeRuntimeState st,float intensity,double clock)
    {
        // CosmeticSprite.Update -> SmokeSystemParticle.Update -> SpriteSmoke.Update -> SteamParticle.Update.
        // Keep that order: position first advances by the previous velocity, then life/link smoothing,
        // then SteamParticle modifies velocity for the next tick.
        for(int i=st.Particles.Count-1;i>=0;i--)
        {
            var p=st.Particles[i];
            p.LastLife=p.Life;p.LastPos=p.Pos;p.LastLinger=p.Linger;p.LastStretched=p.Stretched;
            p.Pos+=p.Vel;
            p.Life=Math.Max(0,p.Life-1f/p.LifeTime);
            if(p.Life<=0f&&p.LastLife<=0f){st.Particles.RemoveAt(i);continue;}
            if(i>0)
            {
                var next=st.Particles[i-1];Vector2 b=Vector2.Lerp(p.Vel,next.Vel,.5f);
                p.Vel=Vector2.Lerp(p.Vel,b,.4f);next.Vel=Vector2.Lerp(next.Vel,b,.7f);p.Linger=next.Pos;
            }
            p.Stretched=InverseLerp(60f,200f,Vector2.Distance(p.Pos,p.Linger));
            p.MoveDir+=Rand(ref st.Rng,-1f,1f)*50f;
            p.Vel*=.8f;float a=p.MoveDir*MathF.PI/180f;
            // RWCustom.DegToVec: (sin,cos), not (cos,sin).
            p.Vel+=new Vector2(MathF.Sin(a),MathF.Cos(a))*(1.8f*p.Intensity*p.Life);
            p.Vel.Y+=2.8f*p.Intensity*p.UpForce;
            if(GPWindPoint(IntegratedDevToolsRuntime.State,p.Pos,clock,out float windTarget)){if(MathF.Sign(p.Vel.X)!=MathF.Sign(windTarget)||MathF.Abs(p.Vel.X)<=MathF.Abs(windTarget))p.Vel.X=Lerp(p.Vel.X,windTarget,.02f);}
            // SteamPipe emits with a +/-150 FloatRect confinement.
            p.Pos.X=Math.Clamp(p.Pos.X,p.Origin.X-150f,p.Origin.X+150f);
            p.Pos.Y=Math.Clamp(p.Pos.Y,p.Origin.Y-150f,p.Origin.Y+150f);
        }
    }

    private void DrawSteamQuad(CommandList cl,Vector2 center,Vector2 linger,float width,float height,Vector4 color,float camX,float camY,int W,int H,float rain,bool stretched)
    {
        Vector2 dir=stretched?(linger-center):Vector2.UnitY;if(dir.LengthSquared()<.0001f)dir=Vector2.UnitY;dir=Vector2.Normalize(dir);Vector2 perp=new(-dir.Y,dir.X);Vector2 c=stretched?(center+linger)*.5f:center;float hw=width*.5f,hh=height*.5f;
        var v=steamVertexScratch;float iw=1f/Math.Max(1,W),ih=1f/Math.Max(1,H);
        Vector2 q0=c-perp*hw+dir*hh,q1=c+perp*hw+dir*hh,q2=c+perp*hw-dir*hh,q3=c-perp*hw-dir*hh;
        float sx=q0.X-camX,sy=q0.Y-camY;v[0]=new SteamVertex(new Vector2(sx*iw*2-1,sy*ih*2-1),new Vector2(0,1),new Vector2(sx*iw,sy*ih),color);
        sx=q1.X-camX;sy=q1.Y-camY;v[1]=new SteamVertex(new Vector2(sx*iw*2-1,sy*ih*2-1),new Vector2(1,1),new Vector2(sx*iw,sy*ih),color);
        sx=q2.X-camX;sy=q2.Y-camY;v[2]=new SteamVertex(new Vector2(sx*iw*2-1,sy*ih*2-1),new Vector2(1,0),new Vector2(sx*iw,sy*ih),color);
        sx=q3.X-camX;sy=q3.Y-camY;v[3]=new SteamVertex(new Vector2(sx*iw*2-1,sy*ih*2-1),new Vector2(0,0),new Vector2(sx*iw,sy*ih),color);
        cl.UpdateBuffer(steamVb,0,v);
        var g=steamGlobalsScratch;g[0]=rain;g[1]=g[2]=g[3]=0;g[4]=W;g[5]=H;g[6]=iw;g[7]=ih;
        cl.UpdateBuffer(steamGlobals,0,g);cl.SetPipeline(steamPipe);cl.SetVertexBuffer(0,steamVb);cl.SetIndexBuffer(steamIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,activeCameraBindings?.SteamSet);cl.DrawIndexed(6,1,0,0,0);
    }

    private void RenderRainbow(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int targetW,int targetH,RuntimeAtmosphereLayer atmosphere)
    {
        Vector2 handle=o.Handle;
        if(handle.LengthSquared()<0.0001f)handle=new Vector2(FieldFloat(o,"handlePos.x",0f),FieldFloat(o,"handlePos.y",100f));
        float baseRad=Math.Max(1f,handle.Length());
        Vector2 center=o.Pos-handle; // Rainbow.Refresh()
        float rad=baseRad*2f;
        float sx=center.X-camX,sy=center.Y-camY;
        float sw=Math.Max(1,targetW),sh=Math.Max(1,targetH);
        float l=(sx-rad)/sw,r=(sx+rad)/sw,b=(sy-rad)/sh,t=(sy+rad)/sh;
        var v=rainbowVertexScratch;v[0]=new Vertex(l*2f-1f,t*2f-1f,0,1,l,t);v[1]=new Vertex(r*2f-1f,t*2f-1f,1,1,r,t);v[2]=new Vertex(r*2f-1f,b*2f-1f,1,0,r,b);v[3]=new Vertex(l*2f-1f,b*2f-1f,0,0,l,b);
        cl.UpdateBuffer(rainbowVb,0,v);
        var fades=rainbowFadesScratch;FillRainbowFades(o,fades);
        var g=rainbowGlobalsScratch;g[0]=fades[0];g[1]=fades[1];g[2]=fades[2];g[3]=fades[3];g[4]=Math.Clamp(fades[4],0f,.9999f);g[5]=(float)(atmosphere?.RuntimeTime??0.0);g[6]=1f;g[7]=0f;g[8]=targetW;g[9]=targetH;g[10]=1f/Math.Max(1,targetW);g[11]=1f/Math.Max(1,targetH);
        cl.UpdateBuffer(rainbowGlobals,0,g);
        cl.SetPipeline(rainbowPipe);cl.SetVertexBuffer(0,rainbowVb);cl.SetIndexBuffer(rainbowIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,activeCameraBindings?.RainbowSet);cl.DrawIndexed(6,1,0,0,0);
        RuntimeObjectLog.WriteOnce("RENDER",o.Type,o.DataClass,o.Representation,"0.3.74 Rainbow.Refresh geometry + alwaysShow DevTools behavior + Futile/Rainbow ring/depth/fade shader path");
    }

    private static void FillRainbowFades(IntegratedDevToolsState.ObjectInstance o,float[] f)
    {
        f[0]=1f;f[1]=1f;f[2]=1f;f[3]=1f;f[4]=.5f;f[5]=.15f;
        string raw=FieldString(o,"fades","");
        if(string.IsNullOrWhiteSpace(raw))
        {
            string source=o.RawData??"";int sep=0,start=0;
            for(int i=0;i<=source.Length;i++)
            {
                if(i<source.Length&&source[i]!='~')continue;
                if(sep==4){raw=source.Substring(start,i-start);break;}
                sep++;start=i+1;
            }
        }
        if(string.IsNullOrEmpty(raw))return;
        int slot=0,partStart=0;
        for(int i=0;i<=raw.Length&&slot<f.Length;i++)
        {
            if(i<raw.Length&&raw[i]!=',')continue;
            if(float.TryParse(raw.AsSpan(partStart,i-partStart),NumberStyles.Any,CultureInfo.InvariantCulture,out float val))f[slot]=val;
            slot++;partStart=i+1;
        }
    }

    private sealed class PlateBranchSpec
    {
        public Vector2 LocalPos;
        public float Tilt,HandleRad,Attachment,Size;
        public int Danglers;
        public readonly List<(Vector2 offset,float radius,bool eye)> Circles=new();
    }

    private void RenderPlateTree(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int targetW,int targetH,byte[] paletteBytes,byte[] levelPixels,RuntimeAtmosphereLayer atmosphere,bool rotVariant)
    {
        RuntimeObjectLog.WriteOnce("RUNTIME-STAGE",o.Type,o.DataClass,o.Representation,"PlateTree ENTER 0.3.79 GPU arena path");
        // PlateTree.Reset()/DrawSprites() source-port.  Important details which were wrong in
        // 0.3.74: Plate caps are TriangleMesh("Futile_White"), NOT invented ellipse sprites;
        // Rot caps use the real Circle20 atlas element; roots use RootBall0..5; Rain World's
        // angle convention is VecToDeg(x,y) + RotateAroundOrigo(-deg), not atan2(y,x).
        Vector2 handle=o.Handle;
        if(handle.LengthSquared()<1f)handle=new Vector2(FieldFloat(o,"handlePos.x",0f),FieldFloat(o,"handlePos.y",100f));
        float rad=Math.Max(1f,handle.Length());
        Vector2 basePos=o.Pos;
        uint rng=unchecked((uint)Math.Max(1,(int)(rad+MathF.Abs(basePos.X))));
        float capBase=Math.Min(20f,rad/10f)*Rand(ref rng,.75f,1.25f);
        int branchCount=4+(int)(Rand(ref rng,1f,1.5f)*rad/40f)*2;
        branchCount=Math.Max(4,branchCount);
        var branches=new List<PlateBranchSpec>(branchCount);
        int half=Math.Max(2,branchCount/2);
        for(int index=0;index<branchCount;index++)
        {
            float side=index%2==0?-1f:1f;
            float t=(index/2)/(float)(half-1);
            float tilt=Rand(ref rng,.15f,1f)*side;
            float attachment=Lerp(.15f,1f,t);
            float scalar=Rand(ref rng,.85f,1f)*(3f*t*(1f-t)+.25f)*rad*.35f;
            Vector2 localPos=new Vector2(tilt,1f)*scalar;
            float handleRad=Rand(ref rng,.2f,.25f)*localPos.Length();
            float size=rotVariant ? 4f+8f*t*(1f-t) : capBase*(1.5f*t*(1f-t)+.5f);
            int danglers=0;
            if(!rotVariant && Next01(ref rng)<.4f)
            {
                int hi=Math.Max(2,(int)MathF.Ceiling(localPos.Length()/8f));
                danglers=1+(int)(Next01(ref rng)*(hi-1));
            }
            var b=new PlateBranchSpec{LocalPos=localPos,Tilt=tilt,HandleRad=handleRad,Attachment=attachment,Size=size,Danglers=danglers};
            if(rotVariant)
            {
                int count=(int)(size/2f)+(5+(int)(Next01(ref rng)*3f));
                count=Math.Max(2,count);
                for(int j=0;j<count;j++)
                {
                    float bb=1f-j/(float)(count-1);
                    Vector2 off=new Vector2(Rand(ref rng,-1f,1f)*3f*bb,j*4f);
                    float radius=Lerp(Next01(ref rng),bb,Next01(ref rng))*4f+1f;
                    b.Circles.Add((off,radius,false));
                }
                int baseCount=b.Circles.Count;
                for(int j=0;j<baseCount;j++)
                {
                    float tt=1f-j/(float)(count-1);
                    if(Next01(ref rng)<.6f*tt)
                    {
                        float pow=MathF.Pow(Next01(ref rng),Lerp(1.5f,.5f,tt));
                        float rr=b.Circles[j].radius*Lerp(.2f,.8f,pow);
                        b.Circles.Add((b.Circles[j].offset,rr,true));
                    }
                }
            }
            branches.Add(b);
        }
        branches.Sort((a,b)=>MathF.Abs(b.Tilt).CompareTo(MathF.Abs(a.Tilt)));

        // Source obtains the trunk normal by looking at nearby terrain and falls back to up.
        Vector2 v=PlateTreeOutwardNormal(doc,basePos);
        Vector2 sideVec=RwPerpendicular(v);
        Vector2 trunkHandle=v*(rad*.5f);
        Vector2 topHandle=-handle*.5f+rad*Rand(ref rng,-.5f,.5f)*sideVec;
        Vector2 top=basePos+handle;
        Vector2 cA=basePos+trunkHandle,cB=top+topHandle;
        Vector4 limb=PalettePixel(paletteBytes,0,3);
        Vector4 effect=PalettePixel(paletteBytes,31,3);
        Vector4 black=PalettePixel(paletteBytes,2,7);
        Vector4 metal=Lerp(new Vector4(.5f,.5f,.5f,1f),black,.25f);
        var verts=new List<ColorVertex>(8192);var inds=new List<ushort>(16384);

        // TriangleMesh.MakeLongMeshAtlased(segmentsPerLimb*2,false,false): 30 samples, two verts each.
        Vector2 prev=Cubic(basePos,cA,top,cB,0f);float prevW=PlateTrunkProfile(0f);
        for(int i=1;i<30;i++)
        {
            float f=i/29f;Vector2 cur=Cubic(basePos,cA,top,cB,f);float w=PlateTrunkProfile(f);
            AddRibbon(verts,inds,prev,cur,prevW,w,limb,camX,camY,targetW,targetH);prev=cur;prevW=w;
        }
        DrawShapes(cl,verts,inds);verts.Clear();inds.Clear();

        // RootBalls are actual Futile atlas sprites.  Exact terrain ray placement cannot exist
        // without a realized Room physics query, but the authored room geometry is used to pick
        // the same outward normal and the same deterministic root distribution.
        float rootHalf=Math.Min(rad*.25f,40f);
        int rootCount=Math.Max(1,(int)MathF.Ceiling(rootHalf/2.5f));
        bool rootAtlas=true;
        RuntimeObjectLog.WriteOnceInterpolated("RUNTIME-STAGE",o.Type+"/roots",o.DataClass,o.Representation,$"PlateTree ROOTS count={rootCount}");
        for(int i=0;i<rootCount;i++)
        {
            float val=rootCount==1?.5f:i/(float)(rootCount-1);
            float pushed=PushFromHalf(val,1.5f);
            Vector2 pos=basePos+Lerp(-rootHalf,rootHalf,pushed)*sideVec+RandomUnit(ref rng)*(Next01(ref rng)*5f);
            float rot=RwVecToDeg(v)+Rand(ref rng,-30f,30f);
            float scale=Rand(ref rng,1.5f,1.75f)*(val*(1f-val)*2f+.5f)*rootHalf/40f;
            int sprite=Math.Min(5,(int)(Next01(ref rng)*6f));
            if(!DrawFutileSprite(cl,"RootBall"+sprite,pos,scale,scale*1.25f,rot,limb,.5f,.75f,camX,camY,targetW,targetH))rootAtlas=false;
        }

        float clock=(float)(atmosphere?.RuntimeTime??0.0)*40f;
        RuntimeObjectLog.WriteOnceInterpolated("RUNTIME-STAGE",o.Type+"/branches",o.DataClass,o.Representation,$"PlateTree BRANCHES count={branches.Count}");
        bool circleAtlas=true;
        for(int index=0;index<branches.Count;index++)
        {
            PlateBranchSpec branch=branches[index];
            Vector2 trunkP=Cubic(basePos,cA,top,cB,branch.Attachment);
            Vector2 trunkDir=SafeNormalize(CubicDerivative(basePos,cA,top,cB,branch.Attachment),v);
            Vector2 lateral=-RwPerpendicular(trunkDir);
            Vector2 branchPos=trunkP+branch.LocalPos.X*lateral+branch.LocalPos.Y*trunkDir;
            // BranchCap.Update() adds a gentle Perlin positional wobble.
            branchPos+=new Vector2(PerlinNoise(clock/500f,branch.Attachment*20f)*10f-5f,PerlinNoise(clock/500f,branch.Attachment*20f+5f)*10f-5f);
            float rotation=RwVecToDeg(trunkDir)+branch.Tilt*25f;
            Vector2 handleVec=RwRotate(new Vector2(-branch.Tilt,-1f)*branch.HandleRad,rotation);
            Vector2 bcA=trunkP+trunkDir*(Vector2.Distance(trunkP,branchPos)*.25f);
            if(index>0)bcA+=(branchPos-trunkP)*.5f;
            Vector2 bcB=branchPos+handleVec;

            Vector2 bp=trunkP;float bw=PlateBranchProfile(0f,branch.Attachment,branch.Size,index);
            for(int j=1;j<15;j++)
            {
                float f=j/14f;Vector2 cur=Cubic(trunkP,bcA,branchPos,bcB,f);float cw=PlateBranchProfile(f,branch.Attachment,branch.Size,index);
                float grad=rotVariant?f*.5f:0f;
                Vector4 cc=Lerp(limb,effect,grad);
                AddRibbon(verts,inds,bp,cur,bw,cw,cc,camX,camY,targetW,targetH);bp=cur;bw=cw;
            }
            DrawShapes(cl,verts,inds);verts.Clear();inds.Clear();

            if(!rotVariant)
            {
                // Plate.DrawSprites(): exact four Futile_White vertices, no made-up sprite.
                Vector2 hv=SafeNormalize(-handleVec,new Vector2(0,1));
                float z=1f-MathF.Abs(branch.Tilt);
                float xyzLen=MathF.Sqrt(hv.X*hv.X+hv.Y*hv.Y+z*z);
                Vector2 normal2=xyzLen>.0001f?hv/xyzLen:hv;
                Vector2 sampleWorld=branchPos+normal2*300f;
                Vector4 roomCol=PixelColorAtCoordinate(levelPixels,targetW,targetH,sampleWorld.X-camX,sampleWorld.Y-camY,paletteBytes);
                Vector4 plateColor=new Vector4(metal.X+roomCol.X*.7f,metal.Y+roomCol.Y*.7f,metal.Z+roomCol.Z*.7f,1f);
                Vector2 up=RwRotate(new Vector2(0,1),rotation);
                Vector2 right=RwRotate(new Vector2(1,0),rotation);
                float side=branch.Size*.7f*(1f-.75f*MathF.Abs(branch.Tilt));
                AddQuad(verts,inds,branchPos+up*branch.Size,branchPos+right*side,branchPos-up*branch.Size,branchPos-right*side,plateColor,camX,camY,targetW,targetH);

                // PlateDangler equilibrium rendering using the exact mesh topology from
                // Plate.DrawSprites(): a black 1px string and a four-vertex metal dangler.
                Vector2 previousAttach=branchPos;
                float previousRadius=branch.Size/2f;
                Vector2 previousEnd=branchPos;
                for(int d=0;d<branch.Danglers;d++)
                {
                    float q=branch.Danglers<=1?0f:d/(float)(branch.Danglers-1);
                    float num=6f-q*3f;
                    Vector2 dangler=previousAttach+new Vector2(0,-(previousRadius+3f));
                    Vector2 normalized=SafeNormalize(previousAttach-dangler,new Vector2(0,1));
                    Vector2 perp=new(normalized.Y,-normalized.X);
                    AddQuad(verts,inds,dangler+normalized*(num*2f),dangler+normalized*num+perp*(num*.7f),dangler,dangler+normalized*num-perp*(num*.7f),plateColor,camX,camY,targetW,targetH);
                    float stringHalf=.5f;
                    AddQuad(verts,inds,dangler+normalized*num-perp*stringHalf,previousEnd-perp*stringHalf,previousEnd+perp*stringHalf,dangler+normalized*num+perp*stringHalf,black,camX,camY,targetW,targetH);
                    previousAttach=dangler;previousEnd=dangler+normalized*num;previousRadius=3f;
                }
                DrawShapes(cl,verts,inds);verts.Clear();inds.Clear();
            }
            else
            {
                float distance=Math.Max(.001f,Vector2.Distance(trunkP,branchPos));
                foreach(var circle in branch.Circles)
                {
                    float f=1f-circle.offset.Y/distance;
                    Vector2 cp=Cubic(trunkP,bcA,branchPos,bcB,f);
                    Vector2 pd=RwPerpendicular(SafeNormalize(CubicDerivative(trunkP,bcA,branchPos,bcB,f),trunkDir));
                    cp+=pd*circle.offset.X;
                    Vector4 col=circle.eye?effect:Lerp(limb,effect,f*.5f);
                    if(!DrawFutileSprite(cl,"Circle20",cp,circle.radius/10f,circle.radius/10f,0f,col,.5f,.5f,camX,camY,targetW,targetH))circleAtlas=false;
                }
            }
        }
        RuntimeObjectLog.WriteOnceInterpolated("RENDER",o.Type,o.DataClass,o.Representation,$"0.3.79 PlateTree.cs source topology: long-mesh trunk/limbs, exact Futile_White Plate quad, RootBall0..5={(rootAtlas?"atlas":"MISSING")}, Rot Circle20={(circleAtlas?"atlas":"MISSING")}; variant={(rotVariant?"Rot":"Plate")}");
    }

    private void RenderLanternOnStick(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int targetW,int targetH,byte[] paletteBytes,RuntimeAtmosphereLayer atmosphere)
    {
        Vector2 handle=o.Handle;float len=Math.Max(1f,handle.Length());Vector2 rotation=SafeNormalize(handle,new Vector2(0,1));Vector2 lantern=o.Pos,anchor=o.Pos+handle;double now=ObjectRuntimeTime(o,atmosphere);var rt=GetLanternRuntimeState(o,handle,now);int count=rt.StickPositions.Length;
        var verts=new List<ColorVertex>(count*4);var inds=new List<ushort>(Math.Max(6,(count-1)*12+6));Vector4 black=PalettePixel(paletteBytes,2,7);black.W=1f;
        // Lantern.DrawSprites() writes four vertices per segment into TriangleMesh.MakeLongMesh().
        // IMPORTANT: MakeLongMesh is NOT a set of isolated quads: neighboring four-vertex strips
        // are stitched by four sliding triangles. 0.3.84 used AddQuad here, which made the stick
        // kink/overlap differently from Rain World. Keep the exact vanilla vertex order and topology.
        Vector2 vector2_2=anchor;Vector2 vector2_3=lantern+SafeNormalize(o.Pos-vector2_2,-rotation)*25f;Vector2 a=vector2_2+SafeNormalize(vector2_2-vector2_3,rotation)*5f;float num1=1f;
        for(int i=0;i<count;i++)
        {
            float t=i/(float)Math.Max(1,count-1);float num2=Lerp(1f+Math.Min(len/190f,3f),.5f,t);Vector2 b=Vector2.Lerp(vector2_2,vector2_3,t)+rt.StickPositions[i]*Lerp(num2*.6f,1f,t);Vector2 normalized=SafeNormalize(a-b,rotation);Vector2 perp=RwPerpendicular(normalized);float num3=Vector2.Distance(a,b)/5f;Vector2 v5=perp*((num2+num1)*.5f),v6=perp*num2;
            Vector2[] q={a-normalized*num3-v5,a-normalized*num3+v5,b+normalized*num3-v6,b+normalized*num3+v6};
            foreach(Vector2 wp in q){float sx=(wp.X-camX)/Math.Max(1,targetW)*2f-1f,sy=(wp.Y-camY)/Math.Max(1,targetH)*2f-1f;verts.Add(new ColorVertex(new Vector2(sx,sy),black));}
            a=b;num1=num2;
        }
        // TriangleMesh.MakeLongMesh(count,false,false), byte-for-byte index topology.
        for(int seg=0;seg<count-1;seg++){int n=seg*4;for(int k=0;k<4;k++){inds.Add((ushort)(n+k));inds.Add((ushort)(n+k+1));inds.Add((ushort)(n+k+2));}}
        if(count>0){int n=(count-1)*4;inds.Add((ushort)n);inds.Add((ushort)(n+1));inds.Add((ushort)(n+2));inds.Add((ushort)(n+1));inds.Add((ushort)(n+2));inds.Add((ushort)(n+3));}
        DrawShapes(cl,verts,inds);
        float rotDeg=RwVecToDeg(rotation);bool bodyA=DrawFutileSprite(cl,"DangleFruit0A",lantern,.8f,.9f,rotDeg,new Vector4(1f,.2f,0f,1f),.5f,.5f,camX,camY,targetW,targetH);bool bodyB=DrawFutileSprite(cl,"DangleFruit0B",lantern,.8f,.9f,rotDeg,new Vector4(1f,1f,1f,1f),.5f,.5f,camX,camY,targetW,targetH);
        float flick0=rt.Flicker[0,0],flick1=rt.Flicker[1,0];Vector2 glowPos=lantern-rotation*3f;RenderExplicitLight(cl,glowPos,16f*flick0,Lerp(new Vector4(1f,.2f,0f,1f),new Vector4(1,1,1,1),.3f),1f,camX,camY,targetW,targetH,true);RenderExplicitLight(cl,glowPos,200f*flick1,new Vector4(1f,.4f,.3f,1f),1f,camX,camY,targetW,targetH,false);RenderExplicitLight(cl,lantern,250f*flick0,new Vector4(1f,.2f,0f,1f),1f,camX,camY,targetW,targetH,false);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","LanternOnStick",o.DataClass,o.Representation,$"0.3.92 LanternStick/Lantern exact TriangleMesh.MakeLongMesh stitched topology + persistent seeded stickPositions + 40Hz Lantern.Update flicker recurrence; DangleFruit0A={(bodyA?"atlas":"MISSING")} DangleFruit0B={(bodyB?"atlas":"MISSING")}; palette.blackColor stick");
    }

    private void RenderExplicitLight(CommandList cl,Vector2 world,float rad,Vector4 rawColor,float alpha,float camX,float camY,int targetW,int targetH,bool flat,bool sampleMainTex=false,float explicitHalfW=-1f,float explicitHalfH=-1f)
    {
        // Use CommandList.UpdateBuffer, not GraphicsDevice.UpdateBuffer, for per-draw data.
        // HolyFire and Lantern issue several LightSource draws in one command list; recording the
        // updates on the command list preserves draw/update ordering on D3D11.
        float sx=world.X-camX,sy=world.Y-camY,sw=Math.Max(1,targetW),sh=Math.Max(1,targetH);rad=Math.Max(1f,rad);
        float halfW=explicitHalfW>0f?explicitHalfW:rad,halfH=explicitHalfH>0f?explicitHalfH:rad;
        float l=(sx-halfW)/sw,r=(sx+halfW)/sw,b=(sy-halfH)/sh,t=(sy+halfH)/sh;
        int lightSlot=ReserveLightSlot();if(lightSlot<0)return;uint lightVertexStart=(uint)(lightSlot*4);
        Vertex[] v={new(l*2f-1f,t*2f-1f,0,1,l,t),new(r*2f-1f,t*2f-1f,1,1,r,t),new(r*2f-1f,b*2f-1f,1,0,r,b),new(l*2f-1f,b*2f-1f,0,0,l,b)};cl.UpdateBuffer(vb,lightVertexStart*(uint)Marshal.SizeOf<Vertex>(),v);
        Vector4 norm=NormalizeLightColorCpu(rawColor,out float ca);float[] g=new float[16];g[0]=norm.X;g[1]=norm.Y;g[2]=norm.Z;g[3]=Math.Clamp(alpha,0f,1f);g[5]=flat?1f:0f;g[6]=ca;g[7]=sampleMainTex?1f:0f;g[8]=sx/sw;g[9]=sy/sh;g[12]=targetW;g[13]=targetH;g[14]=1f/Math.Max(1,targetW);g[15]=1f/Math.Max(1,targetH);cl.UpdateBuffer(lightGlobalsRing[lightSlot],0,g);
        var lightSet=LightSetForSlot(lightSlot);if(lightSet==null)return;
        cl.SetPipeline(lightPipe);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,lightSet);cl.DrawIndexed(6,1,0,(int)lightVertexStart,0);
    }

    private void DrawShapes(CommandList cl,List<ColorVertex> verts,List<ushort> inds)
    {
        if(verts.Count==0||inds.Count==0)return;
        if(verts.Any(x=>!float.IsFinite(x.Position.X)||!float.IsFinite(x.Position.Y))){RuntimeObjectLog.WriteOnce("GPU-SKIP-NONFINITE","Shape","RuntimeArena","D3D11","non-finite PlateTree/runtime vertex rejected before GPU upload");return;}
        uint vc=(uint)verts.Count,ic=(uint)inds.Count;
        if(shapeVertexCursor+vc>(uint)ShapeVertexCapacity||shapeIndexCursor+ic>(uint)ShapeIndexCapacity){RuntimeObjectLog.WriteOnce("GPU-DRAW-LIMIT","Shape","RuntimeArena","D3D11","shape arena exhausted for submitted frame; extra geometry skipped");return;}
        uint vStart=shapeVertexCursor,iStart=shapeIndexCursor;
        cl.UpdateBuffer(shapeVb,vStart*(uint)Marshal.SizeOf<ColorVertex>(),verts.ToArray());
        cl.UpdateBuffer(shapeIb,iStart*(uint)sizeof(ushort),inds.ToArray());
        cl.SetPipeline(shapePipe);cl.SetVertexBuffer(0,shapeVb);cl.SetIndexBuffer(shapeIb,IndexFormat.UInt16);cl.DrawIndexed(ic,1,iStart,(int)vStart,0);
        shapeVertexCursor+=vc;shapeIndexCursor+=ic;
    }

    private ResourceSet FairyDepthSet(TextureView mainView)
    {
        if(mainView==null||activeCameraBindings==null)return null;
        if(activeCameraBindings.FairyDepthSets.TryGetValue(mainView,out var rs))return rs;
        // Futile/CustomDepth has no GrabPass of its own. It samples Unity's global _GrabTexture left by
        // Futile/LevelColor, i.e. the framebuffer captured BEFORE LevelColor draws. Feeding the
        // already-colorized room here makes every deep terrain pixel look like a foreground object
        // and collapses authored depths (notably SuperStructureFuses / GravityDisruptor bars).
        TextureView grab=activeCameraBindings.LevelGrabView??neutralGrabView;
        rs=f.CreateResourceSet(new ResourceSetDescription(fairyDepthLayout,mainView,activeCameraBindings.LevelView,grab,gd.PointSampler));
        activeCameraBindings.FairyDepthSets[mainView]=rs;return rs;
    }

    private bool DrawSolidQuad(CommandList cl,Vector2 a,Vector2 b,Vector2 c,Vector2 d,Vector4 color,float camX,float camY,int W,int H)
    {
        if(shapeVertexCursor+4>ShapeVertexCapacity||shapeIndexCursor+6>ShapeIndexCapacity)return false;
        solidQuadVertexScratch[0]=new ColorVertex(ToClip(a,camX,camY,W,H),color);solidQuadVertexScratch[1]=new ColorVertex(ToClip(b,camX,camY,W,H),color);solidQuadVertexScratch[2]=new ColorVertex(ToClip(c,camX,camY,W,H),color);solidQuadVertexScratch[3]=new ColorVertex(ToClip(d,camX,camY,W,H),color);
        uint vs=shapeVertexCursor,is0=shapeIndexCursor;cl.UpdateBuffer(shapeVb,vs*(uint)Marshal.SizeOf<ColorVertex>(),solidQuadVertexScratch);cl.UpdateBuffer(shapeIb,is0*(uint)sizeof(ushort),solidQuadIndexScratch);
        cl.SetPipeline(shapePipe);cl.SetVertexBuffer(0,shapeVb);cl.SetIndexBuffer(shapeIb,IndexFormat.UInt16);cl.DrawIndexed(6,1,is0,(int)vs,0);shapeVertexCursor+=4;shapeIndexCursor+=6;return true;
    }

    private FairyDepthVertex MakeFairyDepthVertex(Vector2 local,float scaleX,float scaleY,float cs,float sn,Vector2 world,Vector2 uv,Vector4 color,float camX,float camY,int W,int H)
    {
        Vector2 q=new(local.X*scaleX,local.Y*scaleY);q=new Vector2(q.X*cs-q.Y*sn,q.X*sn+q.Y*cs)+world;Vector2 luv=new((q.X-camX)/Math.Max(1,W),(q.Y-camY)/Math.Max(1,H));return new FairyDepthVertex(ToClip(q,camX,camY,W,H),uv,luv,new Vector2(luv.X,1f-luv.Y),color);
    }

    private bool DrawFairyCustomDepthSprite(CommandList cl,string elementName,Vector2 world,float scaleX,float scaleY,float rotationDeg,Vector4 color,float anchorX,float anchorY,float camX,float camY,int W,int H)
    {
        if(!float.IsFinite(world.X)||!float.IsFinite(world.Y)||!float.IsFinite(scaleX)||!float.IsFinite(scaleY)||!float.IsFinite(rotationDeg))return false;
        if(fairyDepthDrawCursor>=FairyDepthDrawSlots){RuntimeObjectLog.WriteOnceInterpolated("GPU-DRAW-LIMIT","FairyCustomDepth","RuntimeArena","D3D11",$"more than {FairyDepthDrawSlots} deep FairyParticle draws in one frame; extras skipped");return false;}
        TextureView view;float sourceW,sourceH,rectX,rectY,rectW,rectH,u0=0,u1=1,v0=0,v1=1;
        if(elementName.Equals("pixel",StringComparison.OrdinalIgnoreCase)||elementName.Equals("Futile_White",StringComparison.OrdinalIgnoreCase))
        {view=extraWhiteView;sourceW=sourceH=rectW=rectH=1;rectX=rectY=0;}
        else if(atlasCache.TryGetLoaded(elementName,out var e)&&e?.View!=null)
        {view=e.View;sourceW=e.SourceW;sourceH=e.SourceH;rectX=e.RectX;rectY=e.RectY;rectW=e.RectW;rectH=e.RectH;u0=e.U0;u1=e.U1;v0=e.V0;v1=e.V1;}
        else {RuntimeObjectLog.WriteOnce("ATLAS-MISSING-DRAW",elementName,"FutileAtlas","FairyParticle CustomDepth","particle sprite not available in installed Rain World Futile atlases");return false;}
        if(view==null)return false;var rs=FairyDepthSet(view);if(rs==null)return false;
        float tx=-anchorX*sourceW,ty=-anchorY*sourceH,lx=tx+rectX,ly=ty+(sourceH-rectY-rectH),ang=-rotationDeg*MathF.PI/180f,cs=MathF.Cos(ang),sn=MathF.Sin(ang);
        fairyDepthQuadScratch[0]=MakeFairyDepthVertex(new Vector2(lx,ly+rectH),scaleX,scaleY,cs,sn,world,new Vector2(u0,v1),color,camX,camY,W,H);fairyDepthQuadScratch[1]=MakeFairyDepthVertex(new Vector2(lx+rectW,ly+rectH),scaleX,scaleY,cs,sn,world,new Vector2(u1,v1),color,camX,camY,W,H);fairyDepthQuadScratch[2]=MakeFairyDepthVertex(new Vector2(lx+rectW,ly),scaleX,scaleY,cs,sn,world,new Vector2(u1,v0),color,camX,camY,W,H);fairyDepthQuadScratch[3]=MakeFairyDepthVertex(new Vector2(lx,ly),scaleX,scaleY,cs,sn,world,new Vector2(u0,v0),color,camX,camY,W,H);
        uint vertexStart=(uint)(fairyDepthDrawCursor++*4);cl.UpdateBuffer(fairyDepthVb,vertexStart*(uint)Marshal.SizeOf<FairyDepthVertex>(),fairyDepthQuadScratch);
        cl.SetPipeline(fairyDepthPipe);cl.SetVertexBuffer(0,fairyDepthVb);cl.SetIndexBuffer(fairyDepthIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,rs);cl.DrawIndexed(6,1,0,(int)vertexStart,0);return true;
    }

    private void SetTexQuadVertex(int index,float x,float y,float u,float v,float scaleX,float scaleY,float cs,float sn,Vector2 world,Vector4 color,float camX,float camY,int W,int H)
    {
        Vector2 q=new(x*scaleX,y*scaleY);q=new Vector2(q.X*cs-q.Y*sn,q.X*sn+q.Y*cs)+world;texQuadScratch[index]=new TexVertex(ToClip(q,camX,camY,W,H),new Vector2(u,v),color);
    }

    internal void BeginExternalCompositePass()
    {
        externalCompositeDrawCursor=0;
    }

    internal void ReleaseExternalCompositeView(TextureView view)
    {
        if(view==null)return;
        if(externalCompositeResourceSets.Remove(view,out ResourceSet rs))try{rs?.Dispose();}catch{}
    }

    internal bool DrawExternalTextureRect(CommandList cl,TextureView view,float x,float y,float w,float h,int targetW,int targetH)
    {
        if(cl==null||view==null||targetW<=0||targetH<=0||w<=0f||h<=0f)return false;
        if(externalCompositeDrawCursor>=ExternalCompositeSlots)return false;
        if(!externalCompositeResourceSets.TryGetValue(view,out ResourceSet rs))
        {
            rs=f.CreateResourceSet(new ResourceSetDescription(texLayout,view,gd.LinearSampler));
            externalCompositeResourceSets[view]=rs;
        }

        float x0=x/targetW*2f-1f,x1=(x+w)/targetW*2f-1f;
        float y0=gd.IsClipSpaceYInverted?(-1f+y/targetH*2f):(1f-y/targetH*2f);
        float y1=gd.IsClipSpaceYInverted?(-1f+(y+h)/targetH*2f):(1f-(y+h)/targetH*2f);
        float topV=gd.IsUvOriginTopLeft?0f:1f,bottomV=1f-topV;
        Vector4 white=Vector4.One;
        texQuadScratch[0]=new TexVertex(new Vector2(x0,y0),new Vector2(0f,topV),white);
        texQuadScratch[1]=new TexVertex(new Vector2(x1,y0),new Vector2(1f,topV),white);
        texQuadScratch[2]=new TexVertex(new Vector2(x1,y1),new Vector2(1f,bottomV),white);
        texQuadScratch[3]=new TexVertex(new Vector2(x0,y1),new Vector2(0f,bottomV),white);

        uint vertexStart=(uint)(externalCompositeDrawCursor++*4);
        cl.UpdateBuffer(externalCompositeVb,vertexStart*(uint)Marshal.SizeOf<TexVertex>(),texQuadScratch);
        cl.SetPipeline(texPipe);
        cl.SetVertexBuffer(0,externalCompositeVb);
        cl.SetIndexBuffer(texIb,IndexFormat.UInt16);
        cl.SetGraphicsResourceSet(0,rs);
        cl.DrawIndexed(6,1,0,(int)vertexStart,0);
        return true;
    }

    private bool DrawFutileSprite(CommandList cl,string elementName,Vector2 world,float scaleX,float scaleY,float rotationDeg,Vector4 color,float anchorX,float anchorY,float camX,float camY,int W,int H)
    {
        // IMPORTANT: do not lazy-load a bitmap/Texture/View/ResourceSet from inside an active
        // CommandList. PrepareAssets() performs that work before Begin(). If an element was not
        // prepared yet, skip this cosmetic sprite for one frame instead of risking a native crash.
        if(!float.IsFinite(world.X)||!float.IsFinite(world.Y)||!float.IsFinite(scaleX)||!float.IsFinite(scaleY)||!float.IsFinite(rotationDeg))
        {RuntimeObjectLog.WriteOnce("GPU-SKIP-NONFINITE",elementName,"FutileSprite","D3D11","non-finite sprite transform rejected before GPU upload");return false;}
        if(spriteDrawCursor>=SpriteDrawSlots){RuntimeObjectLog.WriteOnceInterpolated("GPU-DRAW-LIMIT","FutileSprite","RuntimeArena","D3D11",$"more than {SpriteDrawSlots} sprite draws in one submitted frame; extras skipped");return false;}
        if(!atlasCache.TryGetLoaded(elementName,out var e))
        {
            // Futile's built-in `pixel` is a one-pixel white primitive. It is not guaranteed to
            // exist in a TexturePacker metadata file, so trying to load it as an atlas element made
            // every default FairyParticle and most CosmeticInsects silently disappear. Draw the
            // exact 1x1 white primitive directly instead.
            if(elementName.Equals("pixel",StringComparison.OrdinalIgnoreCase)||elementName.Equals("Futile_White",StringComparison.OrdinalIgnoreCase))
            {
                float primitiveAngle=-rotationDeg*MathF.PI/180f,primitiveCos=MathF.Cos(primitiveAngle),primitiveSin=MathF.Sin(primitiveAngle);
                Vector2 T(float x,float y){Vector2 q=new(x*scaleX,y*scaleY);return new Vector2(q.X*primitiveCos-q.Y*primitiveSin,q.X*primitiveSin+q.Y*primitiveCos)+world;}
                return DrawSolidQuad(cl,T(-anchorX,1f-anchorY),T(1f-anchorX,1f-anchorY),T(1f-anchorX,-anchorY),T(-anchorX,-anchorY),color,camX,camY,W,H);
            }
            RuntimeObjectLog.WriteOnce("ATLAS-MISSING-DRAW",elementName,"FutileAtlas","DrawFutileSprite","requested runtime sprite is not available in the installed Rain World Futile atlases");
            return false;
        }
        if(!spriteResourceSets.TryGetValue(e.View,out var rs))
        {
            RuntimeObjectLog.WriteOnce("ATLAS-RESOURCESET-MISSING",elementName,"FutileAtlas","DrawFutileSprite","atlas element loaded but GPU TextureView has no pre-created texPipe ResourceSet");
            return false;
        }
        // FSprite.UpdateLocalVertices(), including TexturePacker trim offsets.  PrepareAssets()
        // already emits ATLAS-PREPARED once; do not format/hash another diagnostic for every sprite.
        float tx=-anchorX*e.SourceW,ty=-anchorY*e.SourceH,lx=tx+e.RectX,ly=ty+(e.SourceH-e.RectY-e.RectH);
        float a=-rotationDeg*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a);
        SetTexQuadVertex(0,lx,ly+e.RectH,e.U0,e.V1,scaleX,scaleY,cs,sn,world,color,camX,camY,W,H);SetTexQuadVertex(1,lx+e.RectW,ly+e.RectH,e.U1,e.V1,scaleX,scaleY,cs,sn,world,color,camX,camY,W,H);SetTexQuadVertex(2,lx+e.RectW,ly,e.U1,e.V0,scaleX,scaleY,cs,sn,world,color,camX,camY,W,H);SetTexQuadVertex(3,lx,ly,e.U0,e.V0,scaleX,scaleY,cs,sn,world,color,camX,camY,W,H);
        uint vertexStart=(uint)(spriteDrawCursor++*4);
        cl.UpdateBuffer(texVb,vertexStart*(uint)Marshal.SizeOf<TexVertex>(),texQuadScratch);
        cl.SetPipeline(texPipe);cl.SetVertexBuffer(0,texVb);cl.SetIndexBuffer(texIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,rs);cl.DrawIndexed(6,1,0,(int)vertexStart,0);
        return true;
    }

    private static void AddQuad(List<ColorVertex> v,List<ushort> ind,Vector2 a,Vector2 b,Vector2 c,Vector2 d,Vector4 col,float camX,float camY,int W,int H)
    {
        ushort k=(ushort)v.Count;v.Add(new(ToClip(a,camX,camY,W,H),col));v.Add(new(ToClip(b,camX,camY,W,H),col));v.Add(new(ToClip(c,camX,camY,W,H),col));v.Add(new(ToClip(d,camX,camY,W,H),col));ind.Add(k);ind.Add((ushort)(k+1));ind.Add((ushort)(k+2));ind.Add(k);ind.Add((ushort)(k+2));ind.Add((ushort)(k+3));
    }
    private static Vector2 ToClip(Vector2 w,float camX,float camY,int W,int H)=>new((w.X-camX)/Math.Max(1,W)*2f-1f,(w.Y-camY)/Math.Max(1,H)*2f-1f);
    private static void AddRibbon(List<ColorVertex> v,List<ushort> ind,Vector2 a,Vector2 b,float wa,float wb,Vector4 c,float camX,float camY,int W,int H)
    {
        Vector2 d=b-a;if(d.LengthSquared()<.0001f)return;d=Vector2.Normalize(d);Vector2 p=new(-d.Y,d.X);ushort k=(ushort)v.Count;
        v.Add(new(ToClip(a-p*wa,camX,camY,W,H),c));v.Add(new(ToClip(a+p*wa,camX,camY,W,H),c));v.Add(new(ToClip(b+p*wb,camX,camY,W,H),c));v.Add(new(ToClip(b-p*wb,camX,camY,W,H),c));ind.Add(k);ind.Add((ushort)(k+1));ind.Add((ushort)(k+2));ind.Add(k);ind.Add((ushort)(k+2));ind.Add((ushort)(k+3));
    }
    private static void AddEllipse(List<ColorVertex> v,List<ushort> ind,Vector2 c,float rx,float ry,float ang,Vector4 col,float camX,float camY,int W,int H,int steps)
    {
        steps=Math.Clamp(steps,6,32);ushort center=(ushort)v.Count;v.Add(new(ToClip(c,camX,camY,W,H),col));float cs=MathF.Cos(ang),sn=MathF.Sin(ang);
        for(int i=0;i<=steps;i++){float a=i/(float)steps*MathF.PI*2f;Vector2 q=new(MathF.Cos(a)*rx,MathF.Sin(a)*ry);q=new(q.X*cs-q.Y*sn,q.X*sn+q.Y*cs);v.Add(new(ToClip(c+q,camX,camY,W,H),col));}
        for(int i=0;i<steps;i++){ind.Add(center);ind.Add((ushort)(center+1+i));ind.Add((ushort)(center+2+i));}
    }
    private static Vector2 Cubic(Vector2 a,Vector2 ca,Vector2 b,Vector2 cb,float t){float u=1f-t;return u*u*u*a+3f*u*u*t*ca+3f*u*t*t*cb+t*t*t*b;}
    private static Vector2 CubicDerivative(Vector2 a,Vector2 ca,Vector2 b,Vector2 cb,float t){float u=1f-t;return 3f*u*u*(ca-a)+6f*u*t*(cb-ca)+3f*t*t*(b-cb);}
    private static float PlateTrunkProfile(float f)=>MathF.Pow(1f-f,4f)*20f+MathF.Pow(f,6f)+3f*PerlinNoise(f*20f,0f);
    private static float PlateBranchProfile(float f,float attach,float size,int index)=>f>=1f?0f:MathF.Pow(1f-f,4f)*(PlateTrunkProfile(attach)-.5f)+MathF.Pow(f,6f)*size*.25f+.5f+2f*PerlinNoise(f*10f,index);
    private static Vector2 Rotate(Vector2 v,float a){float c=MathF.Cos(a),sn=MathF.Sin(a);return new(v.X*c-v.Y*sn,v.X*sn+v.Y*c);}
    private static float VecToRad(Vector2 v)=>MathF.Atan2(v.Y,v.X);

    // RWCustom.Custom angle convention: 0 degrees is Vector2.up, positive angle rotates toward +X.
    private static float RwVecToDeg(Vector2 v)=>MathF.Atan2(v.X,v.Y)*180f/MathF.PI;
    private static Vector2 RwRotate(Vector2 v,float deg){float a=-deg*MathF.PI/180f,c=MathF.Cos(a),sn=MathF.Sin(a);return new Vector2(c*v.X-sn*v.Y,sn*v.X+c*v.Y);}
    private static Vector2 RwPerpendicular(Vector2 v){v=SafeNormalize(v,new Vector2(0,1));return new Vector2(-v.Y,v.X);}
    private static Vector2 SafeNormalize(Vector2 v,Vector2 fallback)=>v.LengthSquared()>.000001f?Vector2.Normalize(v):fallback;
    private static Vector2 RandomUnit(ref uint rng){float deg=Next01(ref rng)*360f;float a=deg*MathF.PI/180f;return new Vector2(MathF.Sin(a),MathF.Cos(a));}
    private static float PushFromHalf(float val,float exp)
    {
        if(MathF.Abs(val-.5f)<.000001f)return .5f;
        if(val<.5f)return .5f*MathF.Pow(Math.Clamp(val/.5f,0f,1f),exp);
        return 1f-.5f*MathF.Pow(Math.Clamp((1f-val)/.5f,0f,1f),exp);
    }
    private static float PerlinNoise(float x,float y)
    {
        // Deterministic smooth 2D gradient/value noise used only where PlateTree calls
        // Mathf.PerlinNoise.  Topology, frequencies and amplitudes are source-exact; Unity's
        // native Random/Perlin implementation is not exposed to the standalone .NET editor.
        int x0=(int)MathF.Floor(x),y0=(int)MathF.Floor(y);float tx=x-x0,ty=y-y0;
        float sx=tx*tx*(3f-2f*tx),sy=ty*ty*(3f-2f*ty);
        float n00=Hash01(x0,y0),n10=Hash01(x0+1,y0),n01=Hash01(x0,y0+1),n11=Hash01(x0+1,y0+1);
        return Lerp(Lerp(n00,n10,sx),Lerp(n01,n11,sx),sy);
    }
    private static Vector2 PlateTreeOutwardNormal(LevelDocument doc,Vector2 world)
    {
        if(doc?.Cells==null)return new Vector2(0,1);
        int tx=(int)MathF.Floor(world.X/20f),wy=(int)MathF.Floor(world.Y/20f);
        Vector2 n=Vector2.Zero;
        for(int iy=-2;iy<=2;iy++)for(int ix=-2;ix<=2;ix++)
        {
            if(ix==0&&iy==0)continue;int xx=tx+ix,yy=wy+iy;
            int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,xx,yy);bool solid=t==1||t==7||t>=8;
            if(solid)n-=new Vector2(ix,iy)/(float)(ix*ix+iy*iy);
        }
        return n.LengthSquared()<.000001f?new Vector2(0,1):Vector2.Normalize(n);
    }
    private static uint XorShift(ref uint state){state^=state<<13;state^=state>>17;state^=state<<5;return state;}
    private static float Next01(ref uint state)=>(XorShift(ref state)&0x00FFFFFF)/16777216f;

    private static Vector2 ObjectHandle(IntegratedDevToolsState.ObjectInstance o,int index)
    {
        if(o.Handles!=null&&index>=0&&index<o.Handles.Length)return o.Handles[index];
        if((uint)index<3u)return new Vector2(FieldFloat(o,ObjectHandleXKeys[index],index==0?0f:40f),FieldFloat(o,ObjectHandleYKeys[index],index==2?0f:40f));
        return new Vector2(FieldFloat(o,$"handles[{index}].x",index==0?0f:40f),FieldFloat(o,$"handles[{index}].y",index==2?0f:40f));
    }

    public bool TryPixelColorAtWorld(Vector2 world,out Vector4 color)
    {
        if(lastLevelPixels==null||lastPaletteBytes==null||lastLevelW<=0||lastLevelH<=0){color=Vector4.One;return false;}
        color=PixelColorAtCoordinate(lastLevelPixels,lastLevelW,lastLevelH,world.X-lastCamX,world.Y-lastCamY,lastPaletteBytes);return true;
    }

    private static Vector4 PixelColorAtCoordinate(byte[] levelPixels,int w,int h,float screenX,float screenY,byte[] paletteBytes)
    {
        if(levelPixels==null||levelPixels.Length<w*h*4||paletteBytes==null||paletteBytes.Length<32*8*4)
            return new Vector4(1,1,1,1);
        int x=Math.Clamp((int)MathF.Floor(screenX),0,Math.Max(0,w-1));
        int y=Math.Clamp((int)MathF.Floor(screenY),0,Math.Max(0,h-1));
        int o=(y*w+x)*4; // CPU mirror is BGRA with Unity y=0 at bottom.
        byte b=levelPixels[o],g=levelPixels[o+1],r=levelPixels[o+2];
        if(r==255&&g==255&&b==255)return PalettePixel(paletteBytes,0,7);
        int num=r;
        float t=0f;
        if(num>90)num-=90;else t=1f;
        int py=(int)MathF.Floor(num/30f);
        int px=(num-1)%30;
        px=Math.Clamp(px,0,31);py=Math.Clamp(py,0,4);
        Vector4 a=Lerp(PalettePixel(paletteBytes,px,py+3),PalettePixel(paletteBytes,px,py),t);
        Vector4 fog=PalettePixel(paletteBytes,1,7);
        float fogAmount=px*(1f-PalettePixel(paletteBytes,9,7).X)/30f;
        return Lerp(a,fog,fogAmount);
    }

    private static Vector4 PalettePixel(byte[] p,int x,int y)
    {
        if(p==null||p.Length<32*8*4)return new Vector4(1,1,1,1);
        x=Math.Clamp(x,0,31);y=Math.Clamp(y,0,7);
        int o=(y*32+x)*4;
        return new Vector4(p[o+2]/255f,p[o+1]/255f,p[o]/255f,p[o+3]/255f);
    }

    private static Vector4 NormalizeLightColorCpu(Vector4 c,out float colorAlpha)
    {
        colorAlpha=Math.Max(c.X,Math.Max(c.Y,c.Z));
        if(colorAlpha==0f)return new Vector4(1,1,1,c.W);
        return new Vector4(c.X/colorAlpha,c.Y/colorAlpha,c.Z/colorAlpha,c.W);
    }

    private static Vector4 Lerp(Vector4 a,Vector4 b,float t)=>a+(b-a)*t;
    private static float Lerp(float a,float b,float t)=>a+(b-a)*t;
    private static float InverseLerp(float a,float b,float v)=>a==b?0f:Math.Clamp((v-a)/(b-a),0f,1f);

    private static float ComputeNightOnlyFade(bool nightLight,MainForm.PreviewRuntimeSettingsBridge s,RuntimeAtmosphereLayer atmosphere)
    {
        if(!nightLight)return 1f;
        if(s==null||s.DayNight<=0f)return 0f;
        return atmosphere!=null&&atmosphere.NightExtensionActive?1f:0f;
    }

    private static Vector2 VerticalCrossPoint(Vector2 A,Vector2 B,float X)
    {
        if(A.Y==B.Y)return new Vector2(X,A.Y);
        float n1=(A.Y-B.Y)/(A.X-B.X),n2=A.Y-A.X*n1;
        return new Vector2(X,n2+n1*X);
    }
    private static Vector2 HorizontalCrossPoint(Vector2 A,Vector2 B,float Y)
    {
        if(A.X==B.X)return new Vector2(A.X,Y);
        float n1=(A.Y-B.Y)/(A.X-B.X),n2=A.Y-A.X*n1;
        return new Vector2((Y-n2)/n1,Y);
    }
    private static Vector2 LineIntersection(Vector2 A1,Vector2 B1,Vector2 A2,Vector2 B2)
    {
        if(A1.X==B1.X)return VerticalCrossPoint(A2,B2,A1.X);
        if(A2.X==B2.X)return VerticalCrossPoint(A1,B1,A2.X);
        if(A1.Y==B1.Y)return HorizontalCrossPoint(A2,B2,A1.Y);
        if(A2.Y==B2.Y)return HorizontalCrossPoint(A1,B1,A2.Y);
        float n1=(A1.Y-B1.Y)/(A1.X-B1.X);
        double n2=A1.Y-A1.X*n1;
        float n3=(A2.Y-B2.Y)/(A2.X-B2.X);
        float n4=A2.Y-A2.X*n3;
        float x=(float)((n2-n4)/(n3-n1));
        return new Vector2(x,n4+n3*x);
    }

    private static float Blink(string type,float rate,RuntimeAtmosphereLayer atmosphere)
    {
        if(string.IsNullOrWhiteSpace(type)||type.Equals("None",StringComparison.OrdinalIgnoreCase))return 1f;
        // LightSource.DrawSprites reads room.syncTicker. RuntimeAtmosphere advances at the same 40 Hz.
        double ticker=(atmosphere?.RuntimeTime??0.0)*40.0;
        double n=(1.01-Math.Clamp(rate,0f,1f))*1000.0;
        if(type.Equals("Flash",StringComparison.OrdinalIgnoreCase))n/=4.0;
        n=Math.Max(1.0,n);
        if(type.Equals("Flash",StringComparison.OrdinalIgnoreCase))return ticker%(n*2.0)<=n?0f:1f;
        if(type.Equals("Fade",StringComparison.OrdinalIgnoreCase))return (float)((Math.Sin((ticker%n)/n*Math.PI*2.0)+1.0)/2.0);
        return 1f;
    }

    private static float ComputeVanillaTemporalAlpha(bool fadeWithSun,bool nightLight,MainForm.PreviewRuntimeSettingsBridge s,RuntimeAtmosphereLayer atmosphere)
    {
        // In the in-game LightSource.Alpha getter nightLight takes precedence over fadeWithSun.
        // The editor RainMeter extension is the explicit post-cycle simulation control.
        if(nightLight)
        {
            if(s==null||s.DayNight<=0f)return 0f;
            return atmosphere!=null&&atmosphere.NightExtensionActive?1f:0f;
        }
        if(!fadeWithSun)return 1f;
        // Away from the end-of-cycle rain darkening, RainCycle.ShaderLight is positive and
        // InverseLerp(-.5,0,ShaderLight)^1.2 == 1. Preview has no complete RainCycle timer,
        // so preserve that vanilla steady-state rather than dimming the source arbitrarily.
        return 1f;
    }

    private sealed class FieldTokenCache
    {
        public string Raw=string.Empty,Type=string.Empty;
        public string[] Tokens=Array.Empty<string>();
        public Dictionary<string,int> Indices;
        public readonly Dictionary<int,float> ParsedFloats=new();
        public readonly HashSet<int> InvalidFloats=new();
    }
    private static readonly ConditionalWeakTable<IntegratedDevToolsState.ObjectInstance,FieldTokenCache> fieldTokenCache=new();
    private static readonly Dictionary<string,Dictionary<string,int>> fieldIndexCacheByType=new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string,int> FieldIndices(string type)
    {
        type??=string.Empty;
        if(fieldIndexCacheByType.TryGetValue(type,out var cached))return cached;
        var map=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        var d=VanillaPlacedObjectManifest.Get(type);
        if(d?.Fields!=null)for(int i=0;i<d.Fields.Length;i++){var f=d.Fields[i];if(f!=null&&!string.IsNullOrWhiteSpace(f.Name)&&!map.ContainsKey(f.Name))map.Add(f.Name,f.Index);}
        fieldIndexCacheByType[type]=map;return map;
    }
    private static FieldTokenCache FieldTokens(IntegratedDevToolsState.ObjectInstance o)
    {
        var c=fieldTokenCache.GetValue(o,_=>new FieldTokenCache());string type=o.Type??string.Empty,raw=o.RawData??string.Empty;
        if(!string.Equals(c.Type,type,StringComparison.OrdinalIgnoreCase)){c.Type=type;c.Indices=FieldIndices(type);c.ParsedFloats.Clear();c.InvalidFloats.Clear();}
        if(!string.Equals(c.Raw,raw,StringComparison.Ordinal))
        {
            c.Raw=raw;c.Tokens=raw.Split('~');c.ParsedFloats.Clear();c.InvalidFloats.Clear();
        }
        return c;
    }
    private static string FieldString(IntegratedDevToolsState.ObjectInstance o,string name,string fallback="")
    {
        if(o==null||string.IsNullOrWhiteSpace(name))return fallback;var c=FieldTokens(o);if(c.Indices==null||!c.Indices.TryGetValue(name,out int i)||i<0)return fallback;return i<c.Tokens.Length&&!string.IsNullOrEmpty(c.Tokens[i])?c.Tokens[i]:fallback;
    }
    private static float FieldFloat(IntegratedDevToolsState.ObjectInstance o,string name,float fallback=0f)
    {
        if(o==null||string.IsNullOrWhiteSpace(name))return fallback;var c=FieldTokens(o);if(c.Indices==null||!c.Indices.TryGetValue(name,out int i)||i<0||i>=c.Tokens.Length||string.IsNullOrEmpty(c.Tokens[i]))return fallback;
        if(c.ParsedFloats.TryGetValue(i,out float cached))return cached;if(c.InvalidFloats.Contains(i))return fallback;
        if(float.TryParse(c.Tokens[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)){c.ParsedFloats[i]=v;return v;}c.InvalidFloats.Add(i);return fallback;
    }
    private static bool FieldBool(IntegratedDevToolsState.ObjectInstance o,string name,bool fallback=false){string s=FieldString(o,name,fallback?"1":"0");return s=="1"||s.Equals("true",StringComparison.OrdinalIgnoreCase);}
    private static float Frac(float x)=>x-MathF.Floor(x);
    private static float Hash01(int a,int b){uint x=unchecked((uint)(a*374761393+b*668265263))+0x9E3779B9u;x=(x^(x>>13))*1274126177u;x^=x>>16;return (x&0x00FFFFFF)/16777216f;}
    private static float Rand(ref uint s,float a,float b)=>Lerp(a,b,Next01(ref s));
    private struct DecalRandom
    {
        // UnityEngine.Random is native; use the same xorshift128 family and preserve InitState's
        // deterministic per-quad behavior. This keeps CustomDecal noise stable while editing.
        private uint x,y,z,w;
        public DecalRandom(int seed)
        {
            uint s=unchecked((uint)seed);if(s==0)s=0x6D2B79F5u;
            x=Scramble(s);y=Scramble(x+0x9E3779B9u);z=Scramble(y+0x9E3779B9u);w=Scramble(z+0x9E3779B9u);
        }
        private static uint Scramble(uint v){v^=v>>16;v*=0x7FEB352Du;v^=v>>15;v*=0x846CA68Bu;v^=v>>16;return v==0?1u:v;}
        public float Value(){uint t=x^(x<<11);x=y;y=z;z=w;w=w^(w>>19)^t^(t>>8);return (w&0x00FFFFFF)/16777216f;}
    }
    private static float ComputeFogAmountFromPaletteBytes(byte[] p)
    {
        Vector4 c=PalettePixel(p,9,7);
        return c.X==0f&&c.Y==0f&&c.Z>0f?1f+c.Z:1f-c.X;
    }
    private static Vector4 Hsl(float h,float sat,float l)
    {
        h=Frac(h);float c=(1f-MathF.Abs(2f*l-1f))*sat;float hp=h*6f;float x=c*(1f-MathF.Abs(hp%2f-1f));float r=0,g=0,b=0;
        if(hp<1){r=c;g=x;}else if(hp<2){r=x;g=c;}else if(hp<3){g=c;b=x;}else if(hp<4){g=x;b=c;}else if(hp<5){r=x;b=c;}else{r=c;b=x;}float m=l-c*.5f;return new Vector4(r+m,g+m,b+m,1f);
    }

    private static byte[] Compile(string source,string entry,string profile)


        => RexD3DShaderCache.GetOrCompile("RainWorldPlacedObjectRuntimeRenderer",source,entry,profile,()=>CompileUncached(source,entry,profile));


    private static byte[] CompileUncached(string source,string entry,string profile)
    {
        byte[] src=Encoding.ASCII.GetBytes(source);var pin=GCHandle.Alloc(src,GCHandleType.Pinned);IntPtr code=IntPtr.Zero,err=IntPtr.Zero;
        try{int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)src.Length,"RVE_PlacedObjects.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,1u<<11,0,out code,out err);if(hr<0||code==IntPtr.Zero){string msg="";if(err!=IntPtr.Zero){try{object eo=Marshal.GetObjectForIUnknown(err);var eb=(ID3DBlob)eo;int n=checked((int)eb.GetBufferSize().ToUInt64());byte[] e=new byte[n];Marshal.Copy(eb.GetBufferPointer(),e,0,n);msg=Encoding.ASCII.GetString(e);}catch{}}throw new InvalidOperationException("PlacedObject D3DCompile failed 0x"+hr.ToString("X8")+" "+msg);}object obj=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)obj;try{int len=checked((int)blob.GetBufferSize().ToUInt64());byte[] b=new byte[len];Marshal.Copy(blob.GetBufferPointer(),b,0,len);return b;}finally{Marshal.ReleaseComObject(obj);}}
        finally{if(err!=IntPtr.Zero)Marshal.Release(err);if(code!=IntPtr.Zero)Marshal.Release(code);if(pin.IsAllocated)pin.Free();}
    }

    public void Dispose(){if(disposed)return;disposed=true;try{DisposeProjectorGlyphRuntime();DisposeTutorialRuntime();DisposeConsumableRuntime();DisposeWaterRuntime();DisposeTerrainRuntime();DisposeCoralBrainRuntime();DisposeDecorationEffectsRuntime();DisposeDecorationPass3();DisposeUnsortedEffectsRuntime();DisposeDecorationPass2();DisposeExtraRuntime();foreach(var rs in externalCompositeResourceSets.Values)try{rs.Dispose();}catch{}externalCompositeResourceSets.Clear();foreach(var rs in spriteResourceSets.Values)try{rs.Dispose();}catch{}spriteResourceSets.Clear();foreach(var b in cameraBindings.Values)try{b.Dispose();}catch{}cameraBindings.Clear();foreach(var b in retiredCameraBindings)try{b.Dispose();}catch{}retiredCameraBindings.Clear();atlasCache?.Dispose();decalCache?.Dispose();neutralGrabView?.Dispose();neutralGrabTexture?.Dispose();steamGlobals?.Dispose();steamIb?.Dispose();steamVb?.Dispose();steamPipe?.Dispose();steamLayout?.Dispose();steamVs?.Dispose();steamPs?.Dispose();decalIb?.Dispose();decalVb?.Dispose();decalPipe?.Dispose();decalLayout?.Dispose();decalVs?.Dispose();decalPs?.Dispose();fairyDepthIb?.Dispose();fairyDepthVb?.Dispose();fairyDepthPipe?.Dispose();fairyDepthLayout?.Dispose();fairyDepthVs?.Dispose();fairyDepthPs?.Dispose();externalCompositeVb?.Dispose();texIb?.Dispose();texVb?.Dispose();texPipe?.Dispose();texLayout?.Dispose();texVs?.Dispose();texPs?.Dispose();shapeIb?.Dispose();shapeVb?.Dispose();shapePipe?.Dispose();shapeVs?.Dispose();shapePs?.Dispose();rainbowGlobals?.Dispose();rainbowIb?.Dispose();rainbowVb?.Dispose();rainbowPipe?.Dispose();rainbowLayout?.Dispose();rainbowVs?.Dispose();rainbowPs?.Dispose();beamGlobals?.Dispose();beamIb?.Dispose();beamVb?.Dispose();beamPipe?.Dispose();beamLayout?.Dispose();beamVs?.Dispose();beamPs?.Dispose();foreach(var b in lightGlobalsRing)try{b?.Dispose();}catch{}ib?.Dispose();vb?.Dispose();lightPipe?.Dispose();lightLayout?.Dispose();lightVs?.Dispose();lightPs?.Dispose();}catch{}}
}

internal static class RuntimeObjectLog
{
    private readonly struct OnceKey : IEquatable<OnceKey>
    {
        private readonly string A,B,C,D;
        public OnceKey(string a,string b,string c,string d){A=a??string.Empty;B=b??string.Empty;C=c??string.Empty;D=d??string.Empty;}
        public bool Equals(OnceKey other)=>StringComparer.OrdinalIgnoreCase.Equals(A,other.A)&&StringComparer.OrdinalIgnoreCase.Equals(B,other.B)&&StringComparer.OrdinalIgnoreCase.Equals(C,other.C)&&StringComparer.OrdinalIgnoreCase.Equals(D,other.D);
        public override bool Equals(object obj)=>obj is OnceKey other&&Equals(other);
        public override int GetHashCode(){var h=new HashCode();h.Add(A,StringComparer.OrdinalIgnoreCase);h.Add(B,StringComparer.OrdinalIgnoreCase);h.Add(C,StringComparer.OrdinalIgnoreCase);h.Add(D,StringComparer.OrdinalIgnoreCase);return h.ToHashCode();}
    }
    private static readonly object Gate=new();
    private static readonly HashSet<OnceKey> Once=new();
    private static bool enabled;
    private static string PathName=>System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Logs","object_runtime.log");
    public static void SetEnabled(bool value){lock(Gate){if(enabled==value)return;enabled=value;Once.Clear();}}
    public static bool Enabled{get{lock(Gate)return enabled;}}
    public static void Write(string status,string type,string data,string rep,string extra="")
    {
        if(!Enabled)return;
        try{lock(Gate){if(!enabled)return;System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);System.IO.File.AppendAllText(PathName,$"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {status} type={type} data={data} rep={rep} {extra}{Environment.NewLine}");}}catch{}
    }
    private static bool TryClaim(string status,string type,string data,string rep)
    {lock(Gate){if(!enabled)return false;var k=new OnceKey(status,type,data,rep);return Once.Add(k);}}
    public static void WriteOnce(string status,string type,string data,string rep,string extra="")
    {
        // 0.3.445: identity is the stable source tuple, never animated detail. This prevents
        // synchronous disk I/O from reappearing when a position/timer/count changes.
        if(!TryClaim(status,type,data,rep))return;Write(status,type,data,rep,extra);
    }
    [InterpolatedStringHandler]
    public ref struct OnceInterpolatedStringHandler
    {
        private DefaultInterpolatedStringHandler inner;
        public readonly bool Enabled;
        public OnceInterpolatedStringHandler(int literalLength,int formattedCount,string status,string type,string data,string rep,out bool shouldAppend)
        {
            Enabled=shouldAppend=TryClaim(status,type,data,rep);
            inner=shouldAppend?new DefaultInterpolatedStringHandler(literalLength,formattedCount,CultureInfo.InvariantCulture):default;
        }
        public void AppendLiteral(string value){if(Enabled)inner.AppendLiteral(value);}
        public void AppendFormatted<T>(T value){if(Enabled)inner.AppendFormatted(value);}
        public void AppendFormatted<T>(T value,string format){if(Enabled)inner.AppendFormatted(value,format);}
        public void AppendFormatted<T>(T value,int alignment){if(Enabled)inner.AppendFormatted(value,alignment);}
        public void AppendFormatted<T>(T value,int alignment,string format){if(Enabled)inner.AppendFormatted(value,alignment,format);}
        public string GetFormattedText()=>Enabled?inner.ToStringAndClear():string.Empty;
    }
    public static void WriteOnceInterpolated(string status,string type,string data,string rep,
        [InterpolatedStringHandlerArgument("status","type","data","rep")] ref OnceInterpolatedStringHandler extra)
    {if(extra.Enabled)Write(status,type,data,rep,extra.GetFormattedText());}
}

// Dedicated, low-volume diagnostics for the Lighting Effects pipeline. This intentionally lives
// beside RuntimeObjectLog so every partial runtime file can report into one clean file that the
// user can send back without the thousands of unrelated placed-object messages.
internal static class LightingDebugLog
{
    private static readonly object Gate=new();
    private static readonly Dictionary<string,long> Last=new(StringComparer.OrdinalIgnoreCase);
    private static bool started,enabled;
    private static string PathName=>System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Logs","effects_lighting_debug.log");
    public static string FilePath=>PathName;
    public static void SetEnabled(bool value){lock(Gate){if(enabled==value)return;enabled=value;started=false;Last.Clear();}}
    public static bool Enabled{get{lock(Gate)return enabled;}}

    public static void StartSession(string extra="")
    {
        if(!Enabled)return;
        try
        {
            lock(Gate)
            {
                if(!enabled||started)return;started=true;Last.Clear();
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);
                System.IO.File.WriteAllText(PathName,$"=== RAIN EDITOR XTREME LIGHTING DEBUG SESSION {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} ==={Environment.NewLine}{extra}{Environment.NewLine}");
            }
        }
        catch{}
    }

    public static void Write(string tag,string extra="")
    {
        if(!Enabled)return;
        try
        {
            StartSession();
            lock(Gate){if(!enabled)return;System.IO.File.AppendAllText(PathName,$"[{DateTime.Now:HH:mm:ss.fff}] {tag} {extra}{Environment.NewLine}");}
        }
        catch{}
    }

    private static bool TryClaimThrottle(string key,double seconds)
    {
        long now=System.Diagnostics.Stopwatch.GetTimestamp();long min=(long)(Math.Max(.05,seconds)*System.Diagnostics.Stopwatch.Frequency);
        lock(Gate){if(!enabled)return false;if(Last.TryGetValue(key,out long prev)&&now-prev<min)return false;Last[key]=now;return true;}
    }
    public static void Throttle(string key,double seconds,string tag,string extra="")
    {if(TryClaimThrottle(key,seconds))Write(tag,extra);}
    // Used only for the few diagnostics whose payload is produced by a non-interpolated expensive
    // function (texture scans/signatures). Common interpolated hot paths use the zero-closure handler below.
    public static void ThrottleLazy(string key,double seconds,string tag,Func<string> extraFactory)
    {if(!TryClaimThrottle(key,seconds))return;string extra=string.Empty;try{extra=extraFactory?.Invoke()??string.Empty;}catch(Exception ex){extra="diagnostic factory failed: "+ex.Message;}Write(tag,extra);}
    [InterpolatedStringHandler]
    public ref struct ThrottleInterpolatedStringHandler
    {
        private DefaultInterpolatedStringHandler inner;public readonly bool Enabled;
        public ThrottleInterpolatedStringHandler(int literalLength,int formattedCount,string key,double seconds,out bool shouldAppend)
        {Enabled=shouldAppend=TryClaimThrottle(key,seconds);inner=shouldAppend?new DefaultInterpolatedStringHandler(literalLength,formattedCount,CultureInfo.InvariantCulture):default;}
        public void AppendLiteral(string value){if(Enabled)inner.AppendLiteral(value);}
        public void AppendFormatted<T>(T value){if(Enabled)inner.AppendFormatted(value);}
        public void AppendFormatted<T>(T value,string format){if(Enabled)inner.AppendFormatted(value,format);}
        public void AppendFormatted<T>(T value,int alignment){if(Enabled)inner.AppendFormatted(value,alignment);}
        public void AppendFormatted<T>(T value,int alignment,string format){if(Enabled)inner.AppendFormatted(value,alignment,format);}
        public string GetFormattedText()=>Enabled?inner.ToStringAndClear():string.Empty;
    }
    public static void ThrottleInterpolated(string key,double seconds,string tag,
        [InterpolatedStringHandlerArgument("key","seconds")] ref ThrottleInterpolatedStringHandler extra)
    {if(extra.Enabled)Write(tag,extra.GetFormattedText());}
}
