using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 / Watcher Objects > Ripple source port.
// World/save/story mutations which fundamentally require RainWorldGame/World are represented as metadata,
// while all in-room authored data, filtering, terrain growth, spline flow, body generation and shaders are run here.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private static readonly HashSet<string> RippleVisualTypes=new(StringComparer.OrdinalIgnoreCase)
    {"WarpPoint","CosmeticRipple","RippleSpawnEgg","RippleTree","RippleStalk","SpinningTopSpot","SpawnMigrationStream"};
    private static readonly HashSet<string> RippleLogicTypes=new(StringComparer.OrdinalIgnoreCase)
    {"DynamicWarpTarget","RippleLevelFilter","RippleEggFilter","WarpFilter","RippleEggDestination","NoRippleSproutZone","HideVoidSpawn"};
    private static bool IsRippleRuntimeType(string t)=>t!=null&&(RippleVisualTypes.Contains(t)||RippleLogicTypes.Contains(t));

    // RoomCamera.UpdateRippleData() gives cosmetic ripple its own palette even when the room has
    // no explicit "Ripple Settings" effect: palette 33 at amount 1. Futile/LevelColor then samples
    // _RipplePalTex under _RippleMask. The old standalone renderer only displaced the framebuffer,
    // so the actual Watcher ripple recolor/rim was entirely missing.
    private Texture rrRipplePaletteTexture;
    private TextureView rrRipplePaletteView;
    private int rrRipplePaletteId=int.MinValue;
    private string rrRipplePaletteRoot="";
    // RippleCameraData.LoadGameplayPalette() always loads palette 332 for the saved/trail channel.
    private Texture rrGameplayRipplePaletteTexture;
    private TextureView rrGameplayRipplePaletteView;
    private string rrGameplayRipplePaletteRoot="";

    // RippleCameraData owns one destination screen per RoomCamera. RippleEffectSettings.screenMap maps
    // the source camera index to a 1-based destination room screen (0 = deliberately unmapped).
    // Keep these GPU textures prepared before CommandList.Begin, just like RoomCamera.PreLoadTexture().
    private sealed class RRTargetScreenAsset:IDisposable
    {
        public Texture Texture;public TextureView View;public string Path="";public int Screen;public int W,H;
        public void Dispose(){try{View?.Dispose();}catch{}try{Texture?.Dispose();}catch{}View=null;Texture=null;}
    }
    private readonly Dictionary<int,RRTargetScreenAsset> rrRippleTargetScreens=new();
    private string rrRippleTargetSignature="";

    // RippleCameraData.PreLoadGameplayTexture(): current room's _<camera+1>_ripple.png, independent
    // from Ripple Settings.destRoom/screenMap. This is the encoded other-side room image used by
    // LevelBlend when GAMEPLAYRIPPLETEXTURE is enabled.
    private readonly Dictionary<int,RRTargetScreenAsset> rrGameplayTargetScreens=new();
    private string rrGameplayTargetSignature="";

    // Watcher.RippleCameraData owns one persistent half-resolution saved mask per RoomCamera.
    // MaskMaker itself renders a full-resolution transient mask; SaveRippleMask downsamples it into
    // this mipmapped RT and RippleGrab feeds the history back on the next frame.
    private sealed class RRMaskTarget:IDisposable
    {
        public Texture Mask;public TextureView MaskView;public Framebuffer MaskFb;
        public Texture Saved;public TextureView SavedView;public Framebuffer SavedFb;
        public int W,H,SW,SH;public bool SavedValid;public string Signature="";public double LastTime=-1;
        public void Dispose()
        {
            try{MaskFb?.Dispose();}catch{}try{MaskView?.Dispose();}catch{}try{Mask?.Dispose();}catch{}
            try{SavedFb?.Dispose();}catch{}try{SavedView?.Dispose();}catch{}try{Saved?.Dispose();}catch{}
            MaskFb=null;MaskView=null;Mask=null;SavedFb=null;SavedView=null;Saved=null;
        }
    }
    private readonly Dictionary<int,RRMaskTarget> rrRippleMaskTargets=new();

    // GameplayRippleGrab owns a separate full-resolution grab texture (_GameplayRippleMask).
    // Unlike _RippleMaskSaved this is not a temporal half-res history target.
    private sealed class RRGameplayMaskTarget:IDisposable
    {
        public Texture Texture;public TextureView View;public Framebuffer Fb;public int W,H;public string Signature="";
        public void Dispose(){try{Fb?.Dispose();}catch{}try{View?.Dispose();}catch{}try{Texture?.Dispose();}catch{}Fb=null;View=null;Texture=null;}
    }
    private readonly Dictionary<int,RRGameplayMaskTarget> rrGameplayMaskTargets=new();

    // Filter membership is authored room data. The old path rebuilt this O(objects^2) graph for
    // every ripple object, on every camera, every frame. Cache it until the DevTools revision or
    // object membership changes; callers only read the sets/dictionaries.
    private IntegratedDevToolsState rrFilterState;
    private int rrFilterRevision=int.MinValue,rrFilterObjectCount=-1;
    private RippleFilterContext rrFilterCache;

    private static IntegratedDevToolsState.EffectInstance RRResolveRippleSettings(IntegratedDevToolsState state)
        =>state?.Effects?.FirstOrDefault(x=>x!=null&&(x.Type??"").Replace(" ","",StringComparison.Ordinal).Equals("RippleSettings",StringComparison.OrdinalIgnoreCase));

    private static void RRResolveRipplePalette(IntegratedDevToolsState state,out int palette,out float amount)
    {
        // RoomCamera.UpdateRippleData(): default when RippleSettings == null is palette 33 / amount 1.
        palette=33;amount=1f;var e=RRResolveRippleSettings(state);if(e==null)return;
        // 0.3.305 stores Watcher.RippleEffectSettings fields losslessly, so live edits no longer depend
        // on the stale Raw string. Legacy entries still populate these fields in ParseEffect().
        palette=Math.Max(0,e.RipplePalette);amount=Math.Clamp(e.RipplePaletteAmount,0f,1f);
    }

    private void DisposeRippleTargetScreens()
    {
        foreach(var a in rrRippleTargetScreens.Values)try{a?.Dispose();}catch{}
        rrRippleTargetScreens.Clear();rrRippleTargetSignature="";
    }

    private void DisposeGameplayRippleTargetScreens()
    {
        foreach(var a in rrGameplayTargetScreens.Values)try{a?.Dispose();}catch{}
        rrGameplayTargetScreens.Clear();rrGameplayTargetSignature="";
    }

    private void DisposeRippleRuntimeAssets()
    {
        try{rrRipplePaletteView?.Dispose();}catch{}rrRipplePaletteView=null;
        try{rrRipplePaletteTexture?.Dispose();}catch{}rrRipplePaletteTexture=null;
        try{rrGameplayRipplePaletteView?.Dispose();}catch{}rrGameplayRipplePaletteView=null;
        try{rrGameplayRipplePaletteTexture?.Dispose();}catch{}rrGameplayRipplePaletteTexture=null;
        rrRipplePaletteId=int.MinValue;rrRipplePaletteRoot="";rrGameplayRipplePaletteRoot="";
        foreach(var t in rrRippleMaskTargets.Values)try{t?.Dispose();}catch{}rrRippleMaskTargets.Clear();
        foreach(var t in rrGameplayMaskTargets.Values)try{t?.Dispose();}catch{}rrGameplayMaskTargets.Clear();
        DisposeRippleTargetScreens();DisposeGameplayRippleTargetScreens();
    }

    // Watcher.RippleEffectSettings.TryGetMappedScreen(), literal mapping semantics.
    // An empty map OR an out-of-range camera falls back to destination screen 1.
    private static bool RRTryGetMappedScreen(IntegratedDevToolsState.EffectInstance e,int cam,out int screen)
    {
        int[] map=e?.RippleScreenMap??Array.Empty<int>();
        screen=(map.Length==0||cam<0||cam>=map.Length)?1:map[Math.Min(cam,map.Length-1)];
        return screen!=0;
    }

    // WorldLoader.FindRoomFile(room,true,$"_{screen}.png") search order from Assembly-CSharp.
    internal static string RRFindRoomFileAppend(string rainWorldRoot,string roomName,string append)
    {
        if(string.IsNullOrWhiteSpace(rainWorldRoot)||string.IsNullOrWhiteSpace(roomName)||string.IsNullOrWhiteSpace(append))return null;
        roomName=roomName.Trim();
        string sa=Path.Combine(rainWorldRoot,"RainWorld_Data","StreamingAssets");
        string prefix=roomName.Split('_')[0];
        var candidates=new List<string>
        {
            Path.Combine(sa,"World",prefix+"-Rooms",roomName+append),
            Path.Combine(sa,"World","Gates",roomName+append),
            Path.Combine(sa,"World","Gates","gate_shelters",roomName+append),
            Path.Combine(sa,"Levels",roomName+append),
            Path.Combine(sa,"Levels","Challenges",roomName+append)
        };
        foreach(string c in candidates)if(File.Exists(c))return c;
        // Runtime is Windows/case-insensitive, but keeping this fallback makes source audits/tests on
        // case-sensitive hosts resolve installs copied from Windows without changing vanilla order.
        static string CiFile(string dir,string name)
        {
            try{if(!Directory.Exists(dir))return null;return Directory.EnumerateFiles(dir).FirstOrDefault(x=>string.Equals(Path.GetFileName(x),name,StringComparison.OrdinalIgnoreCase));}catch{return null;}
        }
        string world=Directory.Exists(Path.Combine(sa,"World"))?Path.Combine(sa,"World"):Path.Combine(sa,"world");
        try
        {
            if(Directory.Exists(world))
            {
                string roomDir=Directory.EnumerateDirectories(world).FirstOrDefault(x=>string.Equals(Path.GetFileName(x),prefix+"-Rooms",StringComparison.OrdinalIgnoreCase));
                string q=CiFile(roomDir,roomName+append);if(q!=null)return q;
                string gates=Directory.EnumerateDirectories(world).FirstOrDefault(x=>string.Equals(Path.GetFileName(x),"Gates",StringComparison.OrdinalIgnoreCase));
                q=CiFile(gates,roomName+append);if(q!=null)return q;
                if(gates!=null&&Directory.Exists(gates))
                {
                    string gs=Directory.EnumerateDirectories(gates).FirstOrDefault(x=>string.Equals(Path.GetFileName(x),"gate_shelters",StringComparison.OrdinalIgnoreCase));
                    q=CiFile(gs,roomName+append);if(q!=null)return q;
                }
            }
            string levels=Directory.Exists(Path.Combine(sa,"Levels"))?Path.Combine(sa,"Levels"):Path.Combine(sa,"levels");
            string z=CiFile(levels,roomName+append);if(z!=null)return z;
            if(Directory.Exists(levels))
            {
                string ch=Directory.EnumerateDirectories(levels).FirstOrDefault(x=>string.Equals(Path.GetFileName(x),"Challenges",StringComparison.OrdinalIgnoreCase));
                z=CiFile(ch,roomName+append);if(z!=null)return z;
            }
        }catch{}
        return null;
    }

    private static string RRFindRoomScreenFile(string rainWorldRoot,string roomName,int screen)
        =>screen<=0?null:RRFindRoomFileAppend(rainWorldRoot,roomName,"_"+screen.ToString(CultureInfo.InvariantCulture)+".png");

    private RRTargetScreenAsset RRLoadTargetScreen(string path,int screen)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return null;
        using var src=new System.Drawing.Bitmap(path);
        var bmp=src.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?src:src.Clone(new System.Drawing.Rectangle(0,0,src.Width,src.Height),System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int w=bmp.Width,h=bmp.Height;if(w<1||h<1)return null;
            var rect=new System.Drawing.Rectangle(0,0,w,h);var bd=bmp.LockBits(rect,System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            byte[] raw;
            try
            {
                raw=new byte[Math.Abs(bd.Stride)*h];System.Runtime.InteropServices.Marshal.Copy(bd.Scan0,raw,0,raw.Length);
            }
            finally{bmp.UnlockBits(bd);}
            byte[] data=new byte[w*h*4];
            // Same Unity Texture2D orientation as RainWorldRuntimeRenderer.UploadUnityBitmap:
            // logical y=0 is the bitmap bottom row, so D3D v=0 receives that row.
            int stride=Math.Abs(bd.Stride);
            for(int y=0;y<h;y++)Buffer.BlockCopy(raw,(h-1-y)*stride,data,y*w*4,w*4);
            var tex=f.CreateTexture(TextureDescription.Texture2D((uint)w,(uint)h,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
            gd.UpdateTexture(tex,data,0,0,0,(uint)w,(uint)h,1,0,0);
            return new RRTargetScreenAsset{Texture=tex,View=f.CreateTextureView(tex),Path=path,Screen=screen,W=w,H=h};
        }
        finally{if(!ReferenceEquals(bmp,src))bmp.Dispose();}
    }

    private void PrepareRippleTargetScreens(IntegratedDevToolsState state,string rainWorldRoot,LevelDocument doc)
    {
        var e=RRResolveRippleSettings(state);string dest=e?.RippleDestRoom;
        int camCount=Math.Max(1,doc?.Cameras?.Count??1);
        string map=e?.RippleScreenMap==null?"":string.Join(".",e.RippleScreenMap);
        string sig=$"{rainWorldRoot}|{dest}|{map}|{camCount}";
        if(string.Equals(sig,rrRippleTargetSignature,StringComparison.Ordinal))return;
        DisposeRippleTargetScreens();rrRippleTargetSignature=sig;
        if(e==null||string.IsNullOrWhiteSpace(dest))return;
        for(int cam=0;cam<camCount;cam++)
        {
            if(!RRTryGetMappedScreen(e,cam,out int screen))
            {
                RuntimeObjectLog.WriteOnceInterpolated("RIPPLE-TARGET-MAP","Ripple Settings","RippleEffectSettings.TryGetMappedScreen","_RippleLevelTex",$"cam={cam} screenMap entry=0: destination intentionally disabled");
                continue;
            }
            string path=RRFindRoomScreenFile(rainWorldRoot,dest,screen);
            if(path==null)
            {
                RuntimeObjectLog.WriteOnceInterpolated("RIPPLE-TARGET-MISSING","Ripple Settings","WorldLoader.FindRoomFile","_RippleLevelTex",$"cam={cam} destRoom={dest} mappedScreen={screen}; encoded destination PNG not found");
                continue;
            }
            try
            {
                var a=RRLoadTargetScreen(path,screen);if(a!=null){rrRippleTargetScreens[cam]=a;RuntimeObjectLog.WriteOnceInterpolated("RIPPLE-TARGET","Ripple Settings","RoomCamera.UpdateRippleData/RippleCameraData.SetGlobals","_RippleLevelTex",$"cam={cam} destRoom={dest} mappedScreen={screen} {a.W}x{a.H} path={path}");}
            }
            catch(Exception ex){RuntimeObjectLog.WriteOnceInterpolated("RIPPLE-TARGET-ERROR","Ripple Settings","RoomCamera.UpdateRippleData","_RippleLevelTex",$"cam={cam} screen={screen}: {ex.GetType().Name}: {ex.Message}");}
        }
    }

    private void PrepareGameplayRippleTargetScreens(IntegratedDevToolsState state,string rainWorldRoot,LevelDocument doc)
    {
        bool hasGameplay=false;
        var gameplayCandidates=IntegratedDevToolsRuntime.GetObjects("CosmeticRipple");
        for(int i=0;i<gameplayCandidates.Count;i++)if(RRIsGameplayCosmeticRipple(gameplayCandidates[i])){hasGameplay=true;break;}
        string roomName=Path.GetFileNameWithoutExtension(doc?.FilePath??"").Trim();int camCount=Math.Max(1,doc?.Cameras?.Count??1);
        string sig=$"{rainWorldRoot}|{roomName}|{camCount}|{hasGameplay}";
        if(string.Equals(sig,rrGameplayTargetSignature,StringComparison.Ordinal))return;
        DisposeGameplayRippleTargetScreens();rrGameplayTargetSignature=sig;if(!hasGameplay||string.IsNullOrWhiteSpace(roomName))return;
        for(int cam=0;cam<camCount;cam++)
        {
            string append="_"+(cam+1).ToString(CultureInfo.InvariantCulture)+"_ripple.png";
            string path=RRFindRoomFileAppend(rainWorldRoot,roomName,append);
            if(path==null){RuntimeObjectLog.WriteOnceInterpolated("RIPPLE-GAMEPLAY-TARGET-MISSING","CosmeticRipple","RippleCameraData.PreLoadGameplayTexture","_GameplayRippleTexture",$"cam={cam} room={roomName} append={append}; gameplay encoded PNG not found, GAMEPLAYRIPPLETEXTURE branch disabled");continue;}
            try{var a=RRLoadTargetScreen(path,cam+1);if(a!=null){rrGameplayTargetScreens[cam]=a;RuntimeObjectLog.WriteOnceInterpolated("RIPPLE-GAMEPLAY-TARGET","CosmeticRipple","RippleCameraData.PreLoadGameplayTexture","_GameplayRippleTexture",$"cam={cam} room={roomName} {a.W}x{a.H} path={path}");}}
            catch(Exception ex){RuntimeObjectLog.WriteOnce("RIPPLE-GAMEPLAY-TARGET-ERROR","CosmeticRipple","RippleCameraData.PreLoadGameplayTexture","_GameplayRippleTexture",ex.GetType().Name+": "+ex.Message);}
        }
    }

    private bool RRTryLoadPalette32x8(string rainWorldRoot,int palette,out Texture texture,out TextureView view,out string path)
    {
        texture=null;view=null;path="";rainWorldRoot??="";
        try
        {
            string sa=Path.Combine(rainWorldRoot,"RainWorld_Data","StreamingAssets");
            string dir=Directory.Exists(Path.Combine(sa,"palettes"))?Path.Combine(sa,"palettes"):Path.Combine(sa,"Palettes");
            path=Path.Combine(dir,"palette"+palette.ToString(CultureInfo.InvariantCulture)+".png");
            if(!File.Exists(path))throw new FileNotFoundException("Ripple palette not found",path);
            using var bmp=new System.Drawing.Bitmap(path);
            if(bmp.Width<32||bmp.Height<16)throw new InvalidDataException($"Ripple palette must be at least 32x16, got {bmp.Width}x{bmp.Height}");
            byte[] data=new byte[32*8*4];
            for(int y=0;y<8;y++)for(int x=0;x<32;x++)
            {
                // RoomCamera.ApplyFade copies source Unity y=8..15 into the 32x8 runtime palette texture.
                var c=bmp.GetPixel(x,bmp.Height-1-(y+8));int o=(y*32+x)*4;
                data[o]=c.B;data[o+1]=c.G;data[o+2]=c.R;data[o+3]=c.A;
            }
            texture=f.CreateTexture(TextureDescription.Texture2D(32,8,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
            gd.UpdateTexture(texture,data,0,0,0,32,8,1,0,0);view=f.CreateTextureView(texture);return true;
        }
        catch
        {
            try{view?.Dispose();}catch{}view=null;try{texture?.Dispose();}catch{}texture=null;throw;
        }
    }

    private void PrepareRippleRuntimeAssets(IntegratedDevToolsState state,string rainWorldRoot,LevelDocument doc)
    {
        bool hasCosmetic=IntegratedDevToolsRuntime.HasObject("CosmeticRipple");
        if(!hasCosmetic){DisposeRippleTargetScreens();DisposeGameplayRippleTargetScreens();foreach(var t in rrRippleMaskTargets.Values){try{t?.Dispose();}catch{}}rrRippleMaskTargets.Clear();foreach(var t in rrGameplayMaskTargets.Values){try{t?.Dispose();}catch{}}rrGameplayMaskTargets.Clear();return;}
        PrepareRippleTargetScreens(state,rainWorldRoot,doc);PrepareGameplayRippleTargetScreens(state,rainWorldRoot,doc);
        RRResolveRipplePalette(state,out int palette,out _);rainWorldRoot??="";

        if(rrRipplePaletteView==null||rrRipplePaletteId!=palette||!string.Equals(rrRipplePaletteRoot,rainWorldRoot,StringComparison.OrdinalIgnoreCase))
        {
            try{rrRipplePaletteView?.Dispose();}catch{}rrRipplePaletteView=null;
            try{rrRipplePaletteTexture?.Dispose();}catch{}rrRipplePaletteTexture=null;
            rrRipplePaletteId=palette;rrRipplePaletteRoot=rainWorldRoot;
            try
            {
                if(RRTryLoadPalette32x8(rainWorldRoot,palette,out rrRipplePaletteTexture,out rrRipplePaletteView,out string path))
                    RuntimeObjectLog.WriteOnceInterpolated("RIPPLE-PALETTE","CosmeticRipple","RoomCamera.UpdateRippleData","_RipplePalTex",$"palette={palette}, 32x8 source y=8..15 prepared from {path}");
            }
            catch(Exception ex){RuntimeObjectLog.WriteOnce("RIPPLE-PALETTE-ERROR","CosmeticRipple","RoomCamera.UpdateRippleData","_RipplePalTex",ex.GetType().Name+": "+ex.Message);}
        }

        // RippleCameraData.LoadGameplayPalette(): hard-coded palette 332, independent from Ripple Settings.
        if(rrGameplayRipplePaletteView==null||!string.Equals(rrGameplayRipplePaletteRoot,rainWorldRoot,StringComparison.OrdinalIgnoreCase))
        {
            try{rrGameplayRipplePaletteView?.Dispose();}catch{}rrGameplayRipplePaletteView=null;
            try{rrGameplayRipplePaletteTexture?.Dispose();}catch{}rrGameplayRipplePaletteTexture=null;
            rrGameplayRipplePaletteRoot=rainWorldRoot;
            try
            {
                if(RRTryLoadPalette32x8(rainWorldRoot,332,out rrGameplayRipplePaletteTexture,out rrGameplayRipplePaletteView,out string path))
                    RuntimeObjectLog.WriteOnceInterpolated("RIPPLE-GAMEPLAY-PALETTE","Ripple Settings","RippleCameraData.LoadGameplayPalette","_GameplayRipplePalTex",$"palette=332, 32x8 source y=8..15 prepared from {path}");
            }
            catch(Exception ex){RuntimeObjectLog.WriteOnce("RIPPLE-GAMEPLAY-PALETTE-ERROR","Ripple Settings","RippleCameraData.LoadGameplayPalette","_GameplayRipplePalTex",ex.GetType().Name+": "+ex.Message);}
        }
    }

    private static uint RRMipCount(int w,int h)
    {
        uint n=1;while(w>1||h>1){w=Math.Max(1,w/2);h=Math.Max(1,h/2);n++;}return n;
    }

    private RRMaskTarget RREnsureMaskTarget(int camera,int W,int H,string signature)
    {
        W=Math.Max(1,W);H=Math.Max(1,H);int sw=Math.Max(1,W/2),sh=Math.Max(1,H/2);
        if(rrRippleMaskTargets.TryGetValue(camera,out var old)&&old!=null)
        {
            if(old.W==W&&old.H==H&&old.SW==sw&&old.SH==sh)
            {
                if(!string.Equals(old.Signature,signature,StringComparison.Ordinal)){old.Signature=signature;old.SavedValid=false;old.LastTime=-1;}
                return old;
            }
            try{old.Dispose();}catch{}rrRippleMaskTargets.Remove(camera);
        }
        var t=new RRMaskTarget{W=W,H=H,SW=sw,SH=sh,Signature=signature,SavedValid=false,LastTime=-1};
        try
        {
            t.Mask=f.CreateTexture(TextureDescription.Texture2D((uint)W,(uint)H,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));
            t.MaskView=f.CreateTextureView(t.Mask);t.MaskFb=f.CreateFramebuffer(new FramebufferDescription(null,t.Mask));
            uint mips=RRMipCount(sw,sh);
            t.Saved=f.CreateTexture(TextureDescription.Texture2D((uint)sw,(uint)sh,mips,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled|TextureUsage.GenerateMipmaps));
            t.SavedView=f.CreateTextureView(t.Saved);t.SavedFb=f.CreateFramebuffer(new FramebufferDescription(null,t.Saved));
            rrRippleMaskTargets[camera]=t;
            RuntimeObjectLog.WriteOnceInterpolated("RIPPLE-MASK-RT","CosmeticRipple","RippleCameraData/MaskMaker","_RippleMask/_RippleMaskSaved",$"cam={camera} mask={W}x{H}; saved={sw}x{sh} mips={mips}");
            return t;
        }
        catch{try{t.Dispose();}catch{}throw;}
    }

    private RRGameplayMaskTarget RREnsureGameplayMaskTarget(int camera,int W,int H,string signature)
    {
        W=Math.Max(1,W);H=Math.Max(1,H);
        if(rrGameplayMaskTargets.TryGetValue(camera,out var old)&&old!=null)
        {
            if(old.W==W&&old.H==H){old.Signature=signature;return old;}
            try{old.Dispose();}catch{}rrGameplayMaskTargets.Remove(camera);
        }
        var t=new RRGameplayMaskTarget{W=W,H=H,Signature=signature};
        try{t.Texture=f.CreateTexture(TextureDescription.Texture2D((uint)W,(uint)H,1,1,PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.RenderTarget|TextureUsage.Sampled));t.View=f.CreateTextureView(t.Texture);t.Fb=f.CreateFramebuffer(new FramebufferDescription(null,t.Texture));rrGameplayMaskTargets[camera]=t;return t;}
        catch{t.Dispose();throw;}
    }

    private TextureView RRGameplayRippleMaskView(int camera)
        =>rrGameplayMaskTargets.TryGetValue(camera,out var t)&&t?.View!=null?t.View:null;

    // Expose the camera-global mask to the LevelColor+levelheat port. Neutral black preserves
    // LevelColor's non-RIPPLE result when no gameplay ripple target exists.
    internal TextureView DecorationGameplayRippleMaskView(int camera)
        =>RRGameplayRippleMaskView(camera)??neutralGrabView;

    // _RippleClip.cginc also reads the ordinary camera _RippleMask trail channel. Expose the
    // full-resolution MaskMaker target so Decoration shaders (FlatLight/Spores/etc.) can follow
    // the same global RIPPLE clipping path instead of only seeing GameplayRippleGrab.
    internal TextureView DecorationRippleMaskView(int camera)
        =>rrRippleMaskTargets.TryGetValue(camera,out var t)&&t?.MaskView!=null?t.MaskView:neutralGrabView;

    private static uint RRHash(string s){unchecked{uint h=2166136261;foreach(char c in s??""){h^=c;h*=16777619;}return h==0?1:h;}}
    private static float RR01(ref uint h){h^=h<<13;h^=h>>17;h^=h<<5;return (h&0xFFFFFF)/16777215f;}
    private static float RRRange(ref uint h,float a,float b)=>a+(b-a)*RR01(ref h);
    private static int RRInt(ref uint h,int min,int maxExclusive)=>maxExclusive<=min?min:min+(int)MathF.Floor(RR01(ref h)*(maxExclusive-min));
    private static float RRInv(float a,float b,float v)=>a==b?0:Math.Clamp((v-a)/(b-a),0f,1f);
    private static float RRInvU(float a,float b,float v)=>a==b?0:(v-a)/(b-a);
    private static float RRLerpMap(float v,float a,float b,float c,float d)=>c+(d-c)*RRInv(a,b,v);
    private static float RRLerpMapP(float v,float a,float b,float c,float d,float p)=>Lerp(c,d,MathF.Pow(RRInv(a,b,v),p));
    private static float RRLerpMapU(float v,float a,float b,float c,float d)=>c+(d-c)*RRInvU(a,b,v);
    private static Vector2 RRRot(Vector2 v,float deg){float a=deg*MathF.PI/180f,c=MathF.Cos(a),ss=MathF.Sin(a);return new(v.X*c-v.Y*ss,v.X*ss+v.Y*c);}
    private static Vector4 RipplePurple=>new(.373f,.11f,.831f,1f);
    private static Vector4 SaturatedGoldPreview=>new(1f,.72f,.05f,1f);

    private static string[] RRTok(IntegratedDevToolsState.ObjectInstance o)=>o==null?Array.Empty<string>():FieldTokens(o).Tokens;
    private static float RRF(string[] t,int i,float d=0)=>i>=0&&i<t.Length&&float.TryParse(t[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
    private static int RRI(string[] t,int i,int d=0)=>i>=0&&i<t.Length&&int.TryParse(t[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
    private static bool RRB(string[] t,int i,bool d=false){if(i<0||i>=t.Length)return d;string q=t[i].Trim();return q.Equals("true",StringComparison.OrdinalIgnoreCase)||q=="1"?true:q.Equals("false",StringComparison.OrdinalIgnoreCase)||q=="0"?false:d;}
    private static bool RRVec(string s,out Vector2 v){v=default;if(string.IsNullOrWhiteSpace(s))return false;var q=s.Split('^');return q.Length>=2&&float.TryParse(q[0],NumberStyles.Any,CultureInfo.InvariantCulture,out v.X)&&float.TryParse(q[1],NumberStyles.Any,CultureInfo.InvariantCulture,out v.Y);}
    private static float RRCross(Vector2 a,Vector2 b)=>a.X*b.Y-a.Y*b.X;
    private static bool RREdgeSameSide(Vector2 p,Vector2 a,Vector2 b,ref float sign)
    {float x=RRCross(b-a,p-a);if(MathF.Abs(x)<.001f)return true;float s=MathF.Sign(x);if(sign==0){sign=s;return true;}return s==sign;}
    private static bool RRPointInQuad(Vector2 p,Vector2 a,Vector2 b,Vector2 c,Vector2 d)
    {float sign=0;return RREdgeSameSide(p,a,b,ref sign)&&RREdgeSameSide(p,b,c,ref sign)&&RREdgeSameSide(p,c,d,ref sign)&&RREdgeSameSide(p,d,a,ref sign);}

    private sealed class RippleFilterContext
    {
        public readonly Dictionary<IntegratedDevToolsState.ObjectInstance,float> EggThreshold=new();
        public readonly Dictionary<IntegratedDevToolsState.ObjectInstance,string> EggDestination=new();
        public readonly HashSet<IntegratedDevToolsState.ObjectInstance> Inactive=new();
        public readonly HashSet<IntegratedDevToolsState.ObjectInstance> WarpFiltered=new();
    }
    private static readonly HashSet<string> RRNonDeactivattableTypes=new(StringComparer.OrdinalIgnoreCase){"CustomDecal","Filter","RippleLevelFilter","PrinceFilter","RippleEggFilter","RippleEggDestination","WarpFilter","SuperSlope","CurvedSlope","LocalTerrain","CompetitiveFilter","TerrainHandle"};
    private static bool RRDeactivattable(string t)=>!RRNonDeactivattableTypes.Contains(t??"");
    private RippleFilterContext BuildRippleFilters(IntegratedDevToolsState state)
    {
        int objectCount=state?.Objects?.Count??0;
        if(state!=null&&ReferenceEquals(rrFilterState,state)&&rrFilterRevision==state.Revision&&rrFilterObjectCount==objectCount&&rrFilterCache!=null)return rrFilterCache;
        var r=new RippleFilterContext();
        if(state?.Objects==null){rrFilterState=state;rrFilterRevision=state?.Revision??int.MinValue;rrFilterObjectCount=objectCount;rrFilterCache=r;return r;}
        // RoomSettings.LoadPlacedObjects applies inactive GenericFilterData before WarpFilter. In the standalone
        // editor RoomSettings.game is null, exactly making these Watcher generic filters inactive.
        foreach(var f0 in state.Objects)
        {
            if(f0==null)continue;float rad=f0.HasPrimaryHandle?f0.Handle.Length():0f;if(rad<=0)continue;
            bool level=f0.Type.Equals("RippleLevelFilter",StringComparison.OrdinalIgnoreCase),egg=f0.Type.Equals("RippleEggFilter",StringComparison.OrdinalIgnoreCase),dest=f0.Type.Equals("RippleEggDestination",StringComparison.OrdinalIgnoreCase);
            if(!level&&!egg&&!dest)continue;
            foreach(var o in state.Objects)
            {
                if(o==null||ReferenceEquals(o,f0)||Vector2.Distance(o.Pos,f0.Pos)>=rad||!RRDeactivattable(o.Type))continue;
                if(egg&&o.Type.Equals("RippleSpawnEgg",StringComparison.OrdinalIgnoreCase))r.EggThreshold[o]=RRF(RRTok(f0),4,0);
                else if(dest&&o.Type.Equals("RippleSpawnEgg",StringComparison.OrdinalIgnoreCase))r.EggDestination[o]=RRTok(f0).ElementAtOrDefault(4)??"";
                else if(level)r.Inactive.Add(o);
            }
        }
        var warpFilters=IntegratedDevToolsRuntime.GetObjects("WarpFilter");
        for(int fi=0;fi<warpFilters.Count;fi++)
        {var f0=warpFilters[fi];float rad=f0.HasPrimaryHandle?f0.Handle.Length():0;foreach(var o in state.Objects)if(o!=null&&!ReferenceEquals(o,f0)&&RRDeactivattable(o.Type)&&Vector2.Distance(o.Pos,f0.Pos)<rad)r.WarpFiltered.Add(o);}
        rrFilterState=state;rrFilterRevision=state.Revision;rrFilterObjectCount=objectCount;rrFilterCache=r;
        return r;
    }

    private float HideVoidAlpha(IntegratedDevToolsState state,Vector2 p,string spawnType,bool migration)
    {
        // VoidSpawnGraphics.AlphaFromGlowDist hide-zone component: min of the 20px feather, then migration * .4.
        float b=1f;var hideZones=IntegratedDevToolsRuntime.GetObjects("HideVoidSpawn");for(int oi=0;oi<hideZones.Count;oi++)
        {
            var o=hideZones[oi];if(o==null)continue;var t=RRTok(o);string ty=t.ElementAtOrDefault(2)??"VoidSpawn";if(!ty.Equals(spawnType,StringComparison.OrdinalIgnoreCase))continue;float rad=o.HasPrimaryHandle?o.Handle.Length():100f;float d=Vector2.Distance(p,o.Pos);if(d<rad)b=Math.Min(1f-RRInv(rad,rad-20f,d),b);
        }
        if(migration)b*=.4f;return Math.Clamp(b,0,1);
    }

    private bool RenderRippleObject(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,byte[] pal,MainForm.PreviewRuntimeSettingsBridge roomSettings)
    {
        if(o==null)return false;var filters=BuildRippleFilters(state);if(filters.Inactive.Contains(o)&&!o.Type.Equals("RippleSpawnEgg",StringComparison.OrdinalIgnoreCase))return false;
        float rain=(float)(at?.ShaderRainTime??at?.RuntimeTime??0);
        if(o.Type.Equals("WarpPoint",StringComparison.OrdinalIgnoreCase))return RenderWarpPointRipple(cl,o,cx,cy,W,H,rain,filters.WarpFiltered.Contains(o));
        // CosmeticRipple is camera-global in source: MaskMaker aggregates every non-gameplay ShiftMask,
        // then RippleCameraData performs exactly one camera composite. Never render it per-object here.
        if(o.Type.Equals("CosmeticRipple",StringComparison.OrdinalIgnoreCase))return false;
        if(o.Type.Equals("RippleTree",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("RippleStalk",StringComparison.OrdinalIgnoreCase))return RenderRippleTree(cl,doc,state,o,cx,cy,W,H,rain,pal);
        if(o.Type.Equals("RippleSpawnEgg",StringComparison.OrdinalIgnoreCase))return RenderRippleSpawnEgg(cl,state,o,cx,cy,W,H,rain,filters);
        if(o.Type.Equals("SpawnMigrationStream",StringComparison.OrdinalIgnoreCase))return RenderMigrationStream(cl,state,o,cx,cy,W,H,rain,at);
        if(o.Type.Equals("SpinningTopSpot",StringComparison.OrdinalIgnoreCase))return RenderSpinningTopSpot(cl,o,cx,cy,W,H,rain,pal);
        return false;
    }

    private static Vector2 RRDegVec(float deg){float a=deg*MathF.PI/180f;return new(MathF.Sin(a),MathF.Cos(a));}
    private static float RRVecDeg(Vector2 v)=>MathF.Atan2(v.X,v.Y)*180f/MathF.PI;
    private static float RRQuadEase(float a,float b,float t){t=Math.Clamp(t,0,1);float q=t<.5f?2*t*t:1-MathF.Pow(-2*t+2,2)/2;return Lerp(a,b,q);}
    private static Vector2 RRWarpOrbit(Vector2 center,Vector2 vel,Vector2 objPos,float radius,float intensity,float activation,float drag)
    {
        float tt=Math.Min(1,activation*2);float deg=((int)RRVecDeg(SafeNormalize(objPos-center,Vector2.UnitY))+60)%360;Vector2 target=center+RRDegVec(deg)*(radius*Lerp(.6f,.2f,activation));float toB=4*tt,fromB=24*tt;
        if(Vector2.Distance(center,objPos)>radius*1.5f){target=center;toB=16*tt;fromB=3*tt;}vel*=Lerp(1,drag,tt);float dst=Vector2.Distance(objPos,target),force=RRLerpMap(dst,30,radius*1.5f,fromB,toB)*intensity*RRInv(0,30,dst);return vel+SafeNormalize(target-objPos,Vector2.Zero)*force;
    }
    private void RRSpawnWarpTearChild(RRWarpState st,int parent,int nChildren,float chance,float? forcedRotation=null)
    {
        if(st.Tears.Count>600)return;var n=new RRWarpTearNode{Parent=parent,NChildren=nChildren,BranchChance=chance};
        n.RandomOffset=RR01(ref st.Rng);if(parent>=0){var p=st.Tears[parent];n.BranchRandom=p.BranchRandom;n.SizeVariation=p.SizeVariation;n.TotalLength=p.TotalLength;n.Rotation=forcedRotation??(p.Rotation+RRRange(ref st.Rng,-1,1)*(60f*Math.Max(p.TotalLength-nChildren/2f,0)/Math.Max(1,p.TotalLength)));}
        else{n.BranchRandom=RR01(ref st.Rng);n.SizeVariation=RR01(ref st.Rng);n.TotalLength=nChildren;float av=60f*Math.Max(n.TotalLength-nChildren/2f,0)/Math.Max(1,n.TotalLength);n.Rotation=forcedRotation.HasValue?forcedRotation.Value+RRRange(ref st.Rng,-1,1)*av:RRRange(ref st.Rng,0,360);}
        n.Size=(30f+10f*(1+nChildren))*(1+n.SizeVariation);int idx=st.Tears.Count;st.Tears.Add(n);if(nChildren<=0)return;
        RRSpawnWarpTearChild(st,idx,nChildren-1,chance);
        if(n.TotalLength-nChildren>1 && RR01(ref st.Rng)<=chance){float f=RR01(ref st.Rng)-.5f;float rot=n.Rotation+(f+MathF.Sign(f)*.5f)*70f;RRSpawnWarpTearChild(st,idx,nChildren+1,chance*.5f,rot);}
    }
    private RRWarpState RRGetWarpState(IntegratedDevToolsState.ObjectInstance o,double now)
    {
        string sig=$"{o.Pos.X:R}|{o.Pos.Y:R}|{o.RawData}";if(!rrWarpStates.TryGetValue(o,out var st)||st.Signature!=sig){st=new RRWarpState{Rng=RRHash("WarpTear:"+sig),Signature=sig,LastTime=now};st.Animation=RRInt(ref st.Rng,0,10000);int branches=RRInt(ref st.Rng,3,10);for(int i=0;i<branches;i++)RRSpawnWarpTearChild(st,-1,RRInt(ref st.Rng,5,10),.2f);rrWarpStates[o]=st;}return st;
    }
    private void RRUpdateWarpTear(RRWarpState st,Vector2 root,double now)
    {
        double dt=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;st.Carry+=dt*40;int ticks=Math.Min(10,(int)st.Carry);st.Carry-=ticks;st.LastOpen=st.Open;for(int q=0;q<ticks;q++)st.Animation++;
        for(int i=0;i<st.Tears.Count;i++){var n=st.Tears[i];float frac=(n.TotalLength-n.NChildren)/(float)Math.Max(1,n.TotalLength);float av=60f*Math.Max(n.TotalLength-n.NChildren/2f,0)/Math.Max(1,n.TotalLength);n.Movement=MathF.Sin(st.Animation*(1f/500f+1f/500f*frac)*(.25f+n.RandomOffset*.75f)+n.RandomOffset*100f)*av*.5f;n.Movement*=RRQuadEase(1,0,RRInv(frac*.8f,frac*.8f+.2f,0));if(n.Parent<0)n.Pos=root;else{var par=st.Tears[n.Parent];n.Pos=par.Pos+RRDegVec(par.Rotation+par.Movement)*par.Size;}st.Tears[i]=n;}
    }
    private bool RRWarpVisibleFromData(IntegratedDevToolsState.ObjectInstance o)
    {
        var t=RRTok(o);bool oneWay=RRB(t,24,false),entrance=RRB(t,26,false),limited=RRB(t,28,false);int uses=RRI(t,29,0);return (!oneWay||oneWay==entrance)&&(!limited||uses>0);
    }
    private void RRUpdateWarpOpen(RRWarpState st,Vector2 root,float cx,float cy,int W,int H,double now)
    {
        // WarpPoint.Update: ReadyForWarp opens when the nearest player is inside PullRadius*3 and
        // closes again beyond PullRadius*4.5. Preview has no Player, so camera center is the local
        // one-room stand-in; only the in-room proximity behavior is represented.
        Vector2 viewer=new(cx+W*.5f,cy+H*.5f);float d=Vector2.Distance(root,viewer);bool target=d<450f||(st.Open>.001f&&d<675f);
        double dt=st.LastTime<0?0:Math.Clamp(now-st.LastTime,0,.25);float step=(float)(dt*40.0/240.0);st.LastOpen=st.Open;st.Open=Math.Clamp(st.Open+(target?step:-step),0f,1f);
    }
    private bool RRDrawWarpTearMaskBranch(CommandList cl,RRWarpState st,RRWarpTearNode n,float cx,float cy,int W,int H,float rain)
    {
        // WarpTear.Tear: MaskSource quadVerts are shifted +0.3 local Y and MaskSource.magicScale=16.
        // scale=(1.5,2)*(size/20) => authored world dimensions 1.2*size by 1.6*size, anchorY=.2.
        Vector4 c=new(n.BranchRandom,st.Open,n.RandomOffset,1f);
        return DrawPass3Quad(cl,n.Pos,n.Size*1.2f,n.Size*1.6f,n.Rotation+n.Movement,c,34,extraWhiteView,rain,Vector4.Zero,cx,cy,W,H,false,anchorY:.2f,oneOne:true);
    }
    private void RenderWarpTearMaskPrepass(CommandList cl,IntegratedDevToolsState state,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at)
    {
        currentWarpTearMaskView=null;if(state?.Objects==null)return;var warps=IntegratedDevToolsRuntime.GetObjects("WarpPoint");bool anyWarp=false;for(int i=0;i<warps.Count;i++){var o=warps[i];if(PreviewObjectVisible(o)&&RRWarpVisibleFromData(o)){anyWarp=true;break;}}if(!anyWarp)return;
        float now=(float)(at?.ShaderRainTime??at?.RuntimeTime??0);var target=EnsureWarpTearMaskTarget(W,H);cl.SetFramebuffer(target.Framebuffer);cl.ClearColorTarget(0,new RgbaFloat(0,0,0,0));
        for(int i=0;i<warps.Count;i++){var o=warps[i];if(!PreviewObjectVisible(o)||!RRWarpVisibleFromData(o))continue;var st=RRGetWarpState(o,now);bool opened=RRB(RRTok(o),32,false);if(opened){st.LastOpen=1f;st.Open=1f;}else RRUpdateWarpOpen(st,o.Pos,cx,cy,W,H,now);RRUpdateWarpTear(st,o.Pos,now);foreach(var n in st.Tears)RRDrawWarpTearMaskBranch(cl,st,n,cx,cy,W,H,now);}currentWarpTearMaskView=target.View;
    }
    private bool RRDrawWarpTearRoot(CommandList cl,IntegratedDevToolsState.ObjectInstance o,RRWarpState st,bool ripple,float cx,float cy,int W,int H,float rain)
    {
        TextureView mask=currentWarpTearMaskView??extraWhiteView;if(mask==null)return false;
        // WarpTear.InitiateSprites: Futile_White scale=(rCam.sSize.x*.125+8). Futile_White is 16px,
        // yielding a square ~2*screenWidth+128 that owns the final WarpTear shader/composite.
        float full=W*2f+128f;Vector4 rootColor=new(st.Open,0f,st.Fade,1f);Vector4 meta=new(ripple?1f:0f,0,0,0);
        bool drew=DrawPass3Quad(cl,o.Pos,full,full,0,rootColor,30,mask,rain,meta,cx,cy,W,H,false,grabOverride:activeCameraBindings?.GrabView);
        float lightAlpha=RRInv(.5f,1f,st.Open*st.Fade)*.5f;if(lightAlpha>0.0001f)RenderExplicitLight(cl,o.Pos,1000f,new Vector4(0,.2f,.7f,1),lightAlpha,cx,cy,W,H,false);
        return drew;
    }
    private bool RenderWarpPointRipple(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,float rain,bool filtered)
    {
        if(!RRWarpVisibleFromData(o))return false;var t=RRTok(o);bool ripple=RRB(t,25,false);var st=RRGetWarpState(o,rain);
        // The authored Warp shader itself is visually neutral at _warpPointTime=-1. Preview does not
        // fabricate a cross-room transfer timer; the visible idle/open portal is WarpTear, exactly as
        // WarpPoint.UpdateWarpTear creates it. This removes the old fake 300px orange/purple disc.
        bool drew=RRDrawWarpTearRoot(cl,o,st,ripple,cx,cy,W,H,rain);
        RuntimeObjectLog.WriteOnce("RENDER","WarpPoint",o.DataClass,o.Representation,"WarpPoint 0.3.191: source WarpTear MaskSource prepass + one root full-screen WarpTear composite, exact blue/depth/noise/gold-ripple color chain, camera-as-player local open/close radius, plus the editor-only Opened flag forcing openAnimation=1 for immediate fully-open preview. LightSource(0,.2,.7)/1000; cross-room transfer remains intentionally absent in one-room Preview.");return drew;
    }

    // GameplayRippleGrab is a separate MaskMaker base node. Build its full-resolution
    // _GameplayRippleMask before the Shadows/Midground containers so shaders such as
    // SaltFlake can execute the exact default rippleClip() test against channel Y.
    // Authored gameplay CosmeticRipple objects use the default ShiftMask constructor; in
    // the room preview there is no cross-room gameplay animation controller, so the source
    // path that RippleCameraData takes while gameplayRippleAnimation < .1 is the persistent
    // RippleTearMask branch. This is the force-runtime equivalent of Room.NowViewed.
    private bool RenderGameplayRippleMaskPrepass(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,int camera,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,Framebuffer restoreFramebuffer)
    {
        if(cl==null||state?.Objects==null||activeCameraBindings==null||restoreFramebuffer==null)return false;
        var ripples=IntegratedDevToolsRuntime.GetObjects("CosmeticRipple");int gameplayRippleCount=0;
        for(int i=0;i<ripples.Count;i++)if(RRIsGameplayCosmeticRipple(ripples[i]))gameplayRippleCount++;
        string sig=(doc?.FilePath??"")+"|gameplay|"+W+"x"+H;
        if(gameplayRippleCount==0)
        {
            // Do not leave a removed gameplay ripple visible to later SaltFlake draws. Keep
            // the target allocated (GPU-safe for already-recorded command lists) but clear it.
            if(rrGameplayMaskTargets.TryGetValue(camera,out var stale)&&stale?.Fb!=null)
            {
                cl.SetFramebuffer(stale.Fb);cl.ClearColorTarget(0,new RgbaFloat(0,0,0,0));cl.SetFramebuffer(restoreFramebuffer);
            }
            return false;
        }
        RRGameplayMaskTarget target;
        try{target=RREnsureGameplayMaskTarget(camera,W,H,sig);}
        catch(Exception ex){RuntimeObjectLog.WriteOnce("GAMEPLAY-RIPPLE-MASK-ERROR","CosmeticRipple","GameplayRippleGrab","_GameplayRippleMask",ex.GetType().Name+": "+ex.Message);cl.SetFramebuffer(restoreFramebuffer);return false;}
        cl.SetFramebuffer(target.Fb);cl.ClearColorTarget(0,new RgbaFloat(0,0,0,0));
        TextureView savedHistory=neutralGrabView;
        if(rrRippleMaskTargets.TryGetValue(camera,out var normal)&&normal?.SavedValid==true&&normal.SavedView!=null)savedHistory=normal.SavedView;
        float time=(float)(at?.ShaderRainTime??at?.RuntimeTime??0);bool drew=false;
        // MaskLayer.GetMaterial assigns queue offset +0 to normal sources and +1 to inverted
        // sources, while GameplayRippleGrab's base node is +2. Preserve that order exactly: an
        // inverted RippleMask source is an erase pass and must run after all normal sources.
        foreach(bool invertedPass in new[]{false,true})
        {
            for(int rippleIndex=0;rippleIndex<ripples.Count;rippleIndex++)
            {
                var o=ripples[rippleIndex];if(!RRIsGameplayCosmeticRipple(o))continue;
                var t=RRTok(o);bool inverted=RRB(t,9,false);if(inverted!=invertedPass)continue;
                Vector2 h=o.HasPrimaryHandle?o.Handle:new(RRF(t,2,-100),RRF(t,3,0));
                // CosmeticRippleData.scale is token 6. MaskSource.magicScale=16 and the source
                // SetScale(displayScale/8) therefore yields a final quad diameter 2*displayScale.
                float displayScale=Math.Max(0,RRF(t,6,0));float squish=Math.Clamp(RRF(t,12,0),0,1);
                float sx=displayScale/Math.Max(.01f,1-squish*.99f),sy=displayScale*(1-squish);
                if(sx<=.0001f||sy<=.0001f)continue;
                int flags=(inverted?1:0)|(RRB(t,11)?2:0)|(RRB(t,13)?4:0);
                Vector4 col=new(Math.Clamp(RRF(t,8,1),0,1),flags/255f,Math.Clamp(RRF(t,7,.5f),0,1),Math.Clamp(RRF(t,10,.5f),0,1));
                drew|=DrawPass3Quad(cl,o.Pos,sx*2,sy*2,RwVecToDeg(h),col,67,savedHistory,time,Vector4.Zero,cx,cy,W,H);
            }
        }
        cl.SetFramebuffer(restoreFramebuffer);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","Gameplay CosmeticRipple","MaskMaker/GameplayRippleGrab","RippleTearMask + _GameplayRippleMask",$"0.3.307 gameplay prepass: {gameplayRippleCount} authored gameplay source(s), full-res mask {W}x{H}, persistent-tear source path, SaltFlake rippleClip channel-Y available before Shadows/Midground.");
        return drew;
    }

    private bool RenderCosmeticRippleAggregate(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,int camera,float cx,float cy,int W,int H,RuntimeAtmosphereLayer at,MainForm.PreviewRuntimeSettingsBridge roomSettings,Framebuffer outputFramebuffer)
    {
        if(cl==null||state?.Objects==null||activeCameraBindings==null)return false;
        // CosmeticRippleData token 16 is isGameplay. Normal sources accumulate in RippleGrab;
        // gameplay sources were already captured by the pre-Level GameplayRippleGrab pass. The
        // final LevelBlend/LevelColor composite still has to run when a room contains ONLY gameplay
        // ripples, so do not early-out on the normal list alone.
        var ripples=IntegratedDevToolsRuntime.GetObjects("CosmeticRipple");int normalRippleCount=0,gameplayRippleCount=0;
        for(int i=0;i<ripples.Count;i++){var o=ripples[i];if(RRIsGameplayCosmeticRipple(o))gameplayRippleCount++;else if(RRIsNormalCosmeticRipple(o))normalRippleCount++;}
        if(normalRippleCount==0&&gameplayRippleCount==0)return false;
        Framebuffer outFb=outputFramebuffer??activeOutputFramebuffer;if(outFb==null)return false;
        float time=(float)(at?.ShaderRainTime??at?.RuntimeTime??0);
        string roomSig=(doc?.FilePath??"")+"|"+rrRippleTargetSignature;
        RRMaskTarget mask;
        try{mask=RREnsureMaskTarget(camera,W,H,roomSig);}catch(Exception ex){RuntimeObjectLog.WriteOnce("RIPPLE-MASK-ERROR","CosmeticRipple","RippleCameraData","_RippleMaskSaved",ex.GetType().Name+": "+ex.Message);cl.SetFramebuffer(outFb);return false;}

        rrRippleTargetScreens.TryGetValue(camera,out var targetScreen);bool hasTarget=targetScreen?.View!=null;
        rrGameplayTargetScreens.TryGetValue(camera,out var gameplayTargetScreen);bool hasGameplayTarget=gameplayTargetScreen?.View!=null;
        TextureView gameplayMaskView=RRGameplayRippleMaskView(camera)??neutralGrabView;
        var settings=RRResolveRippleSettings(state);float trailAmount=Math.Clamp(settings?.RippleTrailAmount??0f,0f,1f);
        RRResolveRipplePalette(state,out int ripplePalette,out float ripplePaletteAmount);
        TextureView ripplePal=(rrRipplePaletteView!=null&&rrRipplePaletteId==ripplePalette)?rrRipplePaletteView:(activeCameraBindings.PalView??extraWhiteView);
        TextureView gameplayPal=rrGameplayRipplePaletteView??activeCameraBindings.PalView??extraWhiteView;
        float light=1f;if(at?.ShowEffects==true&&roomSettings!=null&&roomSettings.Clouds!=0f)light=Lerp(1f,-1f,Math.Clamp(roomSettings.Clouds,0f,1f));
        Vector4 rippleEnv=new(Math.Clamp(ripplePaletteAmount,0f,1f),light,at?.CloudShaderSpeed??0f,at?.ShowEffects==true?(roomSettings?.Grime??0f):0f);

        // MaskMaker queue order is material queue base+0 for normal ShiftMask and base+1 for inverted.
        // Both use SrcAlpha/OneMinusSrcAlpha; an inverted source writes RGB=0 with the same footprint,
        // which erases previously accumulated mask channels instead of drawing an inverse circle.
        cl.SetFramebuffer(mask.MaskFb);cl.ClearColorTarget(0,new RgbaFloat(0,0,0,0));bool drew=false;
        foreach(bool invertedPass in new[]{false,true})
        {
            for(int rippleIndex=0;rippleIndex<ripples.Count;rippleIndex++)
            {
                var o=ripples[rippleIndex];if(!RRIsNormalCosmeticRipple(o))continue;
                var t=RRTok(o);bool inverted=RRB(t,9,false);if(inverted!=invertedPass)continue;
                Vector2 h=o.HasPrimaryHandle?o.Handle:new(RRF(t,2,-100),RRF(t,3,0));float scale=Math.Max(0,RRF(t,6,0));float squish=Math.Clamp(RRF(t,12,0),0,1);
                float sx=scale/Math.Max(.01f,1-squish*.99f),sy=scale*(1-squish);if(sx<=.0001f||sy<=.0001f)continue;float rot=RwVecToDeg(h);
                int flags=(inverted?1:0)|(RRB(t,11)?2:0)|(RRB(t,13)?4:0);
                Vector4 col=new(Math.Clamp(RRF(t,8,1),0,1),flags/255f,Math.Clamp(RRF(t,7,.5f),0,1),Math.Clamp(RRF(t,10,.5f),0,1));
                drew|=DrawPass3Quad(cl,o.Pos,sx*2,sy*2,rot,col,60,extraWhiteView,time,Vector4.Zero,cx,cy,W,H,false,preLevelOverride:hasTarget?targetScreen.View:null,p2:new Vector4(0,hasTarget?1f:0f,0,0));
            }
        }

        // RippleCameraData.SetParams(): property0 = trailAmount / ((framesPerSecond + 20) * Time.deltaTime).
        // Rain World simulation is 40 Hz; Time.deltaTime is the actual rendered-frame delta.
        double now=at?.RuntimeTime??0;double dt=mask.LastTime<0?1.0/60.0:now-mask.LastTime;if(dt<=0||double.IsNaN(dt)||double.IsInfinity(dt))dt=1.0/60.0;dt=Math.Clamp(dt,1.0/240.0,.25);mask.LastTime=now;
        float trailProp=trailAmount<=0?0f:trailAmount/(float)(60.0*dt);
        if(mask.SavedValid&&trailProp>0f)
            drew|=DrawPass3Fullscreen(cl,61,mask.SavedView,time,Vector4.Zero,W,H,oneOne:true,p2:new Vector4(trailProp,0,0,0));

        // SaveRippleMask runs after the full ShiftMask layer. Its destination is exactly half screen,
        // useMipMap/autoGenerateMips true, so RippleGrab can sample LOD3 on the following frame.
        cl.SetFramebuffer(mask.SavedFb);
        drew|=DrawPass3Fullscreen(cl,63,mask.MaskView,time,Vector4.Zero,mask.SW,mask.SH);
        cl.SetFramebuffer(outFb);
        cl.GenerateMipmaps(mask.Saved);mask.SavedValid=true;

        // One LevelBlend -> LevelColor RIPPLE composite for the entire camera, not one composite per
        // placed object. _CloudsTex is the aggregate _RippleMask; _MainTex is _RipplePalTex; _NoiseTex2
        // carries the hard-coded gameplay palette 332 used by the saved trail branch.
        drew|=DrawPass3Fullscreen(cl,62,ripplePal,time,rippleEnv,W,H,grabOverride:activeCameraBindings.GrabView,preLevelOverride:hasTarget?targetScreen.View:null,p2:new Vector4(trailProp,hasTarget?1f:0f,hasGameplayTarget?1f:0f,0),noise2Override:gameplayPal,cloudOverride:mask.MaskView,extra0Override:gameplayMaskView,extra1Override:hasGameplayTarget?gameplayTargetScreen.View:null);
        string targetInfo=hasTarget?$"screen={targetScreen.Screen} {targetScreen.W}x{targetScreen.H}":"current room";
        string gameplayTargetInfo=hasGameplayTarget?$"screen={gameplayTargetScreen.Screen} {gameplayTargetScreen.W}x{gameplayTargetScreen.H}":"current room/no gameplay texture";
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","CosmeticRipple","MaskMaker/RippleCameraData","RippleGrab + GameplayRippleGrab + LevelBlend + LevelColor",$"CosmeticRipple 0.3.328 aggregate: normal={normalRippleCount}, gameplay={gameplayRippleCount}; normal queue normal->inverted erase, full-res _RippleMask + full-res _GameplayRippleMask, persistent half-res _RippleMaskSaved/mips, then one camera composite. cam={camera} target={targetInfo}; gameplayTarget={gameplayTargetInfo}; RipplePal={ripplePalette} amount={ripplePaletteAmount:0.###}; trail={trailAmount:0.###}, property0={trailProp:0.###}; gameplayPal=332.");
        return drew;
    }

    private static bool RRIsNormalCosmeticRipple(IntegratedDevToolsState.ObjectInstance o)
        => PreviewObjectVisible(o)&&o!=null&&o.Type.Equals("CosmeticRipple",StringComparison.OrdinalIgnoreCase)&&!RRB(RRTok(o),16,false);

    private static bool RRIsGameplayCosmeticRipple(IntegratedDevToolsState.ObjectInstance o)
        => PreviewObjectVisible(o)&&o!=null&&o.Type.Equals("CosmeticRipple",StringComparison.OrdinalIgnoreCase)&&RRB(RRTok(o),16,false);

    private readonly struct RRTreeCos
    {public readonly float Coils,Amount,Droopy,Depth,SinWidth,SinDist,SinOffset;public readonly bool Left;public RRTreeCos(float c,float a,float d,float dep,float sw,float sd,float so,bool l){Coils=c;Amount=a;Droopy=d;Depth=dep;SinWidth=sw;SinDist=sd;SinOffset=so;Left=l;}}
    private readonly struct RRStalkSet
    {public readonly List<Vector2>Main,Left,Right;public readonly Vector2 Center;public RRStalkSet(List<Vector2>m,List<Vector2>l,List<Vector2>r,Vector2 c){Main=m;Left=l;Right=r;Center=c;}}
    private static Dictionary<string,float> RRAttrs(string[] t,int start){var d=new Dictionary<string,float>(StringComparer.OrdinalIgnoreCase);for(int i=start;i<t.Length;i++){var q=t[i].Split('|');if(q.Length>=2&&float.TryParse(q[1],NumberStyles.Any,CultureInfo.InvariantCulture,out var v))d[q[0]]=v;}return d;}
    private static float? RRNA(Dictionary<string,float>d,string k)=>d.TryGetValue(k,out var x)?x:null;
    private RRTreeCos RRTreeCosmetics(IntegratedDevToolsState.ObjectInstance o,float scale,bool tree,bool sprout=false,uint? seedOverride=null)
    {
        var t=RRTok(o);int start=tree?5:3;var a=RRAttrs(t,start);uint r=seedOverride??RRHash($"RippleTree:{(int)o.Pos.X+(int)o.Pos.Y}");bool left=sprout?RR01(ref r)>.5f:(t.ElementAtOrDefault(tree?4:2)??"").Equals("left",StringComparison.OrdinalIgnoreCase);
        if(tree&&!sprout)
        {
            float droopVal=RRNA(a,"droopy")??0f;float toA=RRNA(a,"spiralAmount")??1f;
            float droopy=Lerp(RRRange(ref r,.7f,1f),droopVal,MathF.Pow(scale,RRRange(ref r,.15f,.25f)));
            float amount;float tt=MathF.Pow(RRInv(.2f,toA,scale),RRRange(ref r,.2f,.4f));amount=Lerp(0,1,tt);
            float toB=RRNA(a,"spiralCoils")??RRRange(ref r,3,5);float spiralRad=RRLerpMap(scale,.2f,1f,20,Math.Max(1,o.HasPrimaryHandle?o.Handle.Length():100))*(.5f+((RRHash("seed:"+((int)o.Pos.X+(int)o.Pos.Y))&0xffff)/65535f)*.2f);
            float coils=Lerp(1,RRLerpMap(spiralRad,20,100,2,toB),MathF.Pow(scale,RRRange(ref r,.7f,.9f)));
            float dist=RRNA(a,"sinDist")??RRRange(ref r,30,80),width=RRNA(a,"sinWidth")??RRRange(ref r,7,10),off=RRNA(a,"sinOffset")??RRRange(ref r,0,dist);
            float sd=Lerp(RRRange(ref r,12,20),dist,MathF.Pow(scale,RRRange(ref r,.7f,.9f))),sw=Lerp(RRRange(ref r,4,6),width,scale),dep=RRNA(a,"depth")??6f;return new(Math.Max(.01f,coils),amount,droopy,dep,sw,Math.Max(.01f,sd),off,left);
        }
        if(sprout)
        {
            float droopy=Lerp(RRRange(ref r,.5f,1),RRRange(ref r,0,.5f),MathF.Pow(scale,RRRange(ref r,.15f,.25f))),amount=Lerp(0,RRRange(ref r,.1f,.5f),MathF.Pow(scale,RRRange(ref r,.2f,.4f))),coils=Lerp(1,RRRange(ref r,1,2.5f),MathF.Pow(scale,RRRange(ref r,.7f,.9f)));float dist=RRRange(ref r,16,40),width=RRRange(ref r,4,7),off=RRRange(ref r,0,dist);return new(coils,amount,droopy,RRInt(ref r,0,9),Lerp(RRRange(ref r,2,4),width,scale),Lerp(RRRange(ref r,10,16),dist,MathF.Pow(scale,RRRange(ref r,.7f,.9f))),off,left);
        }
        float b1=RRNA(a,"droopy")??RRRange(ref r,0,.5f),b2=RRNA(a,"spiralAmount")??RRRange(ref r,.5f,.8f),b3=RRNA(a,"spiralCoils")??RRRange(ref r,1,2.5f);
        float d0=Lerp(RRRange(ref r,.5f,1),b1,MathF.Pow(scale,RRRange(ref r,.15f,.25f))),am=Lerp(0,b2,MathF.Pow(scale,RRRange(ref r,.2f,.4f))),co=Lerp(1,b3,MathF.Pow(scale,RRRange(ref r,.7f,.9f)));float dist0=RRNA(a,"sinDist")??RRRange(ref r,16,40),width0=RRNA(a,"sinWidth")??RRRange(ref r,4,7),off0=RRNA(a,"sinOffset")??RRRange(ref r,0,dist0),dep0=RRNA(a,"depth")??RRInt(ref r,0,9);return new(co,am,d0,dep0,Lerp(RRRange(ref r,2,4),width0,scale),Lerp(RRRange(ref r,10,16),dist0,MathF.Pow(scale,RRRange(ref r,.7f,.9f))),off0,left);
    }
    private static float RRSpiralAngleToLength(float angle,float spacing)=>spacing*angle*angle/(4*MathF.PI);
    private static float RRSpiralLengthToAngle(float x,float spacing)=>MathF.Sqrt(Math.Max(0,x)*4*MathF.PI/Math.Max(.0001f,spacing));
    private static Vector2 RRSpiralPos(float length,float spacing){float angle=RRSpiralLengthToAngle(length,spacing),rad=angle*spacing/(2*MathF.PI);return new(MathF.Cos(angle)*rad,MathF.Sin(angle)*rad);}
    private Vector2 RRFindTreeRoot(LevelDocument doc,Vector2 pos)
    {int x=(int)MathF.Floor(pos.X/20f),sy=(int)MathF.Floor(pos.Y/20f);for(int y=sy;y>=0&&y>=sy-25;y--)if(RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y)&&!TileAnySolid(doc,x,y)&&TileAnySolid(doc,x,y-1))return new(pos.X,y*20f-10f);return pos;}
    private RRStalkSet RRBuildStalkExact(IntegratedDevToolsState.ObjectInstance o,LevelDocument doc,float scale,bool tree,Vector2? rootOverride=null,Vector2? goalOverride=null,uint? seedOverride=null,bool sprout=false)
    {
        RRTreeCos cos=RRTreeCosmetics(o,scale,tree,sprout,seedOverride);Vector2 root=rootOverride??RRFindTreeRoot(doc,o.Pos),goal=goalOverride??o.Pos;float goalRad=sprout?20f:(o.HasPrimaryHandle?o.Handle.Length():100f);float var=.5f+((seedOverride??RRHash("seed:"+((int)o.Pos.X+(int)o.Pos.Y)))&0xffff)/65535f*.2f;float spiralRad=RRLerpMapP(scale,.2f,1f,tree?20f:10f,goalRad,var);float spacing=Math.Max(.001f,spiralRad/Math.Max(.001f,cos.Coils));float degAng=(cos.Coils-MathF.Ceiling(cos.Coils))*360f;float endAngle=(Lerp(270,90,cos.Droopy)+360*MathF.Ceiling(cos.Coils)+degAng)*MathF.PI/180f;float length=RRSpiralAngleToLength(endAngle,spacing);Vector2 side=cos.Left?new(-1,1):new(1,1);float num1=length*cos.Amount,num2=Math.Max(0,num1/4f),stalkLen=Lerp(tree?40f:(sprout?0f:20f),Math.Max(1,goal.Y-root.Y-goalRad*2),MathF.Pow(scale,.2f)),num3=stalkLen/4f;int mainN=Math.Max(0,(int)MathF.Ceiling(num3+num2)+1);float a1=Math.Max(0,RRSpiralAngleToLength(RRSpiralLengthToAngle(length,spacing)-Lerp(360,270,cos.Droopy)*MathF.PI/180f,spacing));float num4=cos.Amount*90f,num5=num4/4f,f=num3+num5;int sideN=tree?(int)MathF.Ceiling(f)+1:0;var main=new List<Vector2>(mainN);var left=new List<Vector2>(sideN);var right=new List<Vector2>(sideN);Vector2 center=root+new Vector2(0,stalkLen)+2*spiralRad*RRRot(Vector2.UnitX,Lerp(0,90,cos.Droopy))*side;
        int max=Math.Max(mainN,sideN);for(int ti=0;ti<max;ti++)
        {
            float num6=RRLerpMapU(ti,0,num3,0,stalkLen),num7=RRInv(0,40,num6),pw=RRLerpMap(num6,stalkLen-120,stalkLen+40,10,1),num8=MathF.Pow(RRInv(stalkLen-120,stalkLen+40,num6),pw),num9=num7*(1-num8),x1=MathF.Sin((num6+cos.SinOffset)/Math.Max(.001f,cos.SinDist))*cos.SinWidth*num9;
            if(ti<mainN){Vector2 a2=root+new Vector2(x1,num6);if(num8>0&&ti!=0){float lx=Lerp(length,length-num1,RRInv(num3,num3+num2,ti));Vector2 sp=RRRot(RRSpiralPos(lx,spacing),degAng)*side;a2=Vector2.Lerp(a2,center+sp,num8);}main.Add(a2);}
            if(tree&&ti<sideN){float t2=MathF.Pow(RRInv(stalkLen+120,stalkLen-40*num8,num6),1),t3=Lerp(MathF.Pow(RRInv(stalkLen-80,stalkLen+80,num6),2),num8,t2);Vector2 a3=root+new Vector2(x1,num6)+new Vector2(-20,0)*side;if(t3>0&&ti!=0){float x2=Lerp(length,length-num4,RRInv(num3,num3+num5,ti));if(ti==sideN-1)x2=length-num4;a3=Vector2.Lerp(a3,center+RRRot(RRSpiralPos(x2,spacing),degAng)*side+new Vector2(-20*t2,0)*side,t3);}left.Add(a3);
                float t4=MathF.Pow(RRInv(stalkLen+120,stalkLen-40*num8,num6),1),t5=Lerp(MathF.Pow(RRInv(stalkLen-40,stalkLen+80,num6),2),num8,t4);Vector2 a4=root+new Vector2(x1,num6)+new Vector2(20*t4,0)*side;float n10=ti-MathF.Floor(num3);if(t5>0&&n10>0&&ti!=0){float x3=Lerp(a1,a1+num4,RRInv(num3,num3+num5,ti));if(ti==sideN-1)x3=a1+num4;a4=Vector2.Lerp(a4,center+RRRot(RRSpiralPos(x3,spacing),degAng)*side,t5);}right.Add(a4);}
        }return new(main,left,right,center);
    }
    private bool RRDrawStalkMesh(CommandList cl,List<Vector2> p,float depth,float cx,float cy,int W,int H,float rain,byte[] pal,float glow=1)
    {
        if(p==null||p.Count<2)return false;var v=new List<Pass3Vertex>(p.Count*2);var ii=new List<ushort>((p.Count-1)*6);Vector4 black=PalettePixel(pal,2,7),fog=PalettePixel(pal,1,7),stalk=Lerp(black,fog,Math.Clamp(depth/31f,0,1));for(int i=0;i<p.Count;i++){float f=i/(float)(p.Count-1),w=Lerp(3f,.2f,MathF.Pow(f,3));Vector2 d=i==0?p[1]-p[0]:i==p.Count-1?p[^1]-p[^2]:p[i+1]-p[i-1];d=SafeNormalize(d,Vector2.UnitY);Vector2 n=new(-d.Y,d.X);Vector4 c=Lerp(stalk,RipplePurple,MathF.Pow(f,.2f));c.W=Math.Clamp(1-depth/30f,.001f,.999f);v.Add(P3V(p[i]-n*w,new(0,f),c,p[i]/20,cx,cy,W,H));v.Add(P3V(p[i]+n*w,new(1,f),c,p[i]/20,cx,cy,W,H));if(i<p.Count-1){ushort k=(ushort)(i*2);ii.Add(k);ii.Add((ushort)(k+1));ii.Add((ushort)(k+2));ii.Add((ushort)(k+1));ii.Add((ushort)(k+3));ii.Add((ushort)(k+2));}}bool a=DrawPass3Mesh(cl,v,ii,26,extraWhiteView,rain,Vector4.Zero,false,W,H);var gv=v.Select(x=>new Pass3Vertex(x.Position,x.UV,x.ScreenUV,new Vector4(x.Color.X,x.Color.Y,x.Color.Z,Math.Clamp(glow*(.15f+.85f*x.UV.Y),0,1)),x.WorldPos)).ToList();return DrawPass3Mesh(cl,gv,ii,27,extraWhiteView,rain,Vector4.Zero,true,W,H)||a;
    }
    private bool RRInsideNoSprout(IntegratedDevToolsState state,Vector2 world)
    {var zones=IntegratedDevToolsRuntime.GetObjects("NoRippleSproutZone");for(int i=0;i<zones.Count;i++){var z=zones[i];Vector2[] h=z.Handles??Array.Empty<Vector2>();if(h.Length>=3&&RRPointInQuad(world-z.Pos,Vector2.Zero,h[0],h[1],h[2]))return true;}return false;}
    private IEnumerable<(Vector2 root,uint seed)> RRPlantSprouts(LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o)
    {
        // RippleTree.PlantSprouts: 200 Unity-Random attempts, doubled vertical search offset,
        // ShortcutEntrance veto, NoRippleSproutZone quad test, duplicate probability and SeededRandom X offset.
        uint r=RRHash("sprouts:"+((int)o.Pos.X+(int)o.Pos.Y));var accepted=new List<(int x,int y)>();int ox=(int)MathF.Floor(o.Pos.X/20),oy=(int)MathF.Floor(o.Pos.Y/20);
        for(int k=0;k<200;k++)
        {
            float rv1=RR01(ref r),rv2=RR01(ref r);int p1=(int)(rv1*rv1*40)*(k%2==0?1:-1),p2=(int)(rv2*rv2*40)*((k/2)%2==0?1:-1);
            int tx=ox+p1,baseY=oy+p2,startY=baseY+p2;
            for(int y=startY;y>=0&&y>=startY-20;y--)
            {
                if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,tx,y)||TileAnySolid(doc,tx,y)||!TileAnySolid(doc,tx,y-1))continue;
                int solid=0;bool shortcut=false;
                for(int yy=-1;yy<=1;yy++)for(int xx=-1;xx<=1;xx++)if(xx!=0||yy!=0)
                {int terrain=RainWorldRoomSpace.RuntimeTerrainAt(doc,tx+xx,y+yy);if(TileAnySolid(doc,tx+xx,y+yy))solid++;if(terrain==7){shortcut=true;break;}}
                if(shortcut)solid=6;
                if(solid>=6||!TileAnySolid(doc,tx,y-2)||(!TileAnySolid(doc,tx-1,y-1)&&!TileAnySolid(doc,tx-1,y-2))||(!TileAnySolid(doc,tx+1,y-1)&&!TileAnySolid(doc,tx+1,y-2)))continue;
                float chance=RR01(ref r);Vector2 mid=new(tx*20+10,y*20+10);if(RRInsideNoSprout(state,mid))continue;
                int dup=accepted.Count(a=>a.x==tx&&a.y==y);if(chance<1f/(dup*2+1))
                {int seed=p1+p2+k;uint sr=RRHash("SeededRandom:"+(seed+k));float xoff=Lerp(-9,9,RR01(ref sr));accepted.Add((tx,y));yield return (new Vector2(mid.X+xoff,mid.Y-35),unchecked((uint)seed));}
            }
        }
    }
    private bool RenderRippleTree(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,float rain,byte[] pal)
    {
        bool tree=o.Type.Equals("RippleTree",StringComparison.OrdinalIgnoreCase);float scale=1f;if(tree){var t=RRTok(o);float th=RRF(t,2,0),end=RRF(t,3,.5f),value=o.TransientFloats.TryGetValue("testRippleAmount",out var q)?q:1f;float a=RRInv(.5f,1f,th),toA=RRLerpMap(end,0,.5f,a,1),b=Math.Max(0,1-th*2),toB=Math.Max(b,RRInv(1,.5f,end));scale=RRLerpMap(value,a,toA,b,toB);scale=Math.Clamp(scale,0,1);}var set=RRBuildStalkExact(o,doc,scale,tree);var cos=RRTreeCosmetics(o,scale,tree);bool drew=RRDrawStalkMesh(cl,set.Main,cos.Depth,cx,cy,W,H,rain,pal,scale);if(tree){drew|=RRDrawStalkMesh(cl,set.Left,cos.Depth,cx,cy,W,H,rain,pal,scale);drew|=RRDrawStalkMesh(cl,set.Right,cos.Depth,cx,cy,W,H,rain,pal,scale);RenderExplicitLight(cl,set.Center,Math.Max(20,o.Radius*.6f),RipplePurple,.12f*scale,cx,cy,W,H,false);
            foreach(var sp in RRPlantSprouts(doc,state,o)){uint rr=RRHash("SproutGoal:"+sp.seed);float goalH=Lerp(20,120,MathF.Pow(RR01(ref rr),3));Vector2 goal=sp.root+new Vector2(0,goalH);uint stuntR=RRHash("SeededRandom:"+(sp.seed+1));float stunt=RR01(ref stuntR)/2+.25f,ss=Math.Max(0,scale-stunt)*RRInv(1000,0,Vector2.Distance(o.Pos,goal));var spr=RRBuildStalkExact(o,doc,ss,false,sp.root,goal,sp.seed,true);var sc=RRTreeCosmetics(o,ss,false,true,sp.seed);drew|=RRDrawStalkMesh(cl,spr.Main,sc.Depth,cx,cy,W,H,rain,pal,ss*.55f);}}
        RuntimeObjectLog.WriteOnce("RENDER",o.Type,o.DataClass,o.Representation,"RippleTree: terrain root scan, GoalScale, exact three-stem spiral equations, nullable cosmetics, 200-attempt sprout planting with NoRippleSproutZone rejection, RippleDialLevel + RippleTreeGlow depth passes");return drew;
    }

    private sealed class RRVoidModel
    {
        public float[] R=Array.Empty<float>(),M=Array.Empty<float>(),Conn=Array.Empty<float>();
        public float Size,Swim,Dominance,MainFactor=.5f;
    }
    private sealed class RRVoidSim
    {
        public string Type="RippleSpawn";public RRVoidModel Model;public Vector2[] Pos=Array.Empty<Vector2>(),Last=Array.Empty<Vector2>(),Vel=Array.Empty<Vector2>();
        public float SwimCycle,Fade=1f,PathProgress,Offset;public bool Conscious=true,End;public int Wiggle=40,Tick;public uint Rng;public double LastTime=-1,Carry;
    }
    private sealed class RRMigrationState
    {public readonly List<RRVoidSim> Spawn=new();public int SpawnTimer,NextId;public uint Rng;public double LastTime=-1,Carry;public int Revision=-1;public string Signature="";}
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,RRVoidSim> rrEggSims=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,RRMigrationState> rrMigrationSims=new();
    private sealed class RRWarpTearNode
    {
        public int Parent=-1,NChildren,TotalLength;public float BranchChance,Rotation,Movement,Size,RandomOffset,BranchRandom,SizeVariation;public Vector2 Pos;
    }
    private sealed class RRWarpState
    {
        public readonly List<RRWarpTearNode> Tears=new();public uint Rng;public double LastTime=-1,Carry;public float Animation,Open,LastOpen,Fade=1f;public string Signature="";
    }
    private sealed class RRPart
    {public Vector2 Pos,Last,Vel,RandomMovement;}
    private sealed class RRRag
    {public Vector2[] Pos=Array.Empty<Vector2>(),Last=Array.Empty<Vector2>(),Vel=Array.Empty<Vector2>(),Facing=Array.Empty<Vector2>(),LastFacing=Array.Empty<Vector2>(),FacingVel=Array.Empty<Vector2>();}
    private sealed class RRChain
    {public Vector2[] Pos=new Vector2[27],Last=new Vector2[27],Vel=new Vector2[27];public float[] Phase=new float[27],LastPhase=new float[27],PhaseVel=new float[27];}
    private sealed class RRSpinningState
    {
        public readonly RRPart[] Spine=Enumerable.Range(0,11).Select(_=>new RRPart()).ToArray();public readonly RRPart[,] Legs=new RRPart[2,3];public readonly RRRag[] Rags=new RRRag[6];public readonly RRChain[] Chains={new(),new()};
        public uint Rng;public double LastTime=-1,Carry;public float SinBob,Flip,FlipFrom,FlipTo,FlipProg=1,FlipSpeed=1;public bool Initialized;
        public RRSpinningState(){for(int a=0;a<2;a++)for(int b=0;b<3;b++)Legs[a,b]=new RRPart();}
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,RRWarpState> rrWarpStates=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,RRSpinningState> rrSpinningStates=new();

    private RRVoidModel RRGenerateVoidBody(string type,uint seed)
    {
        // VoidSpawn.GenerateBody() source equations and per-variant constants.
        uint r=seed;int inner=RRInt(ref r,3,16),n=RRInt(ref r,3,inner);float mult=1f,main=.5f;
        if(type.Equals("RippleAmoeba",StringComparison.OrdinalIgnoreCase)){mult=2;n=RRInt(ref r,5,8);main=.2f;}
        else if(type.Equals("RippleJelly",StringComparison.OrdinalIgnoreCase))n=RRInt(ref r,3,4);
        else if(type.Equals("RippleNoodle",StringComparison.OrdinalIgnoreCase)){mult=.5f;n=RRInt(ref r,6,10);}
        else if(type.Equals("ElderRipple",StringComparison.OrdinalIgnoreCase)){mult=4;n=RRInt(ref r,20,25);main=.2f;}
        float a=Lerp(3,8,RR01(ref r));if(type.Equals("RippleAmoeba",StringComparison.OrdinalIgnoreCase))a=Lerp(8,12,RR01(ref r));else if(type.Equals("RippleNoodle",StringComparison.OrdinalIgnoreCase))a=Lerp(1,6,RR01(ref r));else if(type.Equals("ElderRipple",StringComparison.OrdinalIgnoreCase))a=20;
        float b=Lerp(Lerp(.5f,4,RR01(ref r)),a/2,RR01(ref r)),pow=Lerp(.1f,.7f,RR01(ref r)),size=Lerp(.5f,1.2f,RR01(ref r))*mult,sw=Lerp(.5f,1,RR01(ref r));
        float dom=RRInv(0,2.4f,size)*RRInv(3,8,n);if(type.Equals("ElderRipple",StringComparison.OrdinalIgnoreCase)){n=20;size=2.5f;b=5;pow=.4f;sw=.7f;}
        var rr=new float[Math.Max(3,n)];var mm=new float[rr.Length];var conn=new float[Math.Max(0,rr.Length-1)];
        for(int i=0;i<rr.Length;i++){float f=i/(float)(rr.Length-1);float rad=Lerp(Lerp(a,b,f),Lerp(b,a,MathF.Sin(MathF.Pow(f,pow)*MathF.PI)),.5f)*size;rr[i]=rad;mm[i]=rad*.1f;if(i>0)conn[i-1]=Lerp((rr[i-1]+rr[i])*1.25f,Math.Max(rr[i-1],rr[i]),.5f);}
        return new RRVoidModel{R=rr,M=mm,Conn=conn,Size=size,Swim=sw,Dominance=dom,MainFactor=main};
    }
    private RRVoidSim RRNewVoidSim(string type,uint seed,Vector2 p,Vector2 dir,bool migration,double now)
    {
        var m=RRGenerateVoidBody(type,seed);var s=new RRVoidSim{Type=type,Model=m,Rng=seed^0x9E3779B9u,SwimCycle=RRRange(ref seed,0,1),LastTime=now};int n=m.R.Length;s.Pos=new Vector2[n];s.Last=new Vector2[n];s.Vel=new Vector2[n];dir=SafeNormalize(dir,Vector2.UnitX);
        if(migration){Vector2 q=p;for(int i=0;i<n;i++){q-=dir*m.R[i];s.Pos[i]=s.Last[i]=q;q-=dir*m.R[i];}}
        else for(int i=0;i<n;i++)s.Pos[i]=s.Last[i]=p+dir*(n-i);
        return s;
    }
    private static void RRWeightedPush(RRVoidSim s,int a,int b,Vector2 dir,float force)
    {float sum=s.Model.M[a]+s.Model.M[b],w=sum<=.0001f?.5f:s.Model.M[b]/sum;s.Vel[a]+=dir*(force*w);s.Vel[b]-=dir*(force*(1-w));}
    private static void RRConnectVoid(RRVoidSim s)
    {
        for(int i=0;i<s.Model.Conn.Length;i++){Vector2 d=s.Pos[i+1]-s.Pos[i];float len=d.Length();if(len<.0001f)continue;Vector2 n=d/len;float m1=s.Model.M[i],m2=s.Model.M[i+1],sum=m1+m2,w=sum<=.0001f?.5f:m2/sum;Vector2 a=n*((s.Model.Conn[i]-len)*w),b=n*((s.Model.Conn[i]-len)*(1-w));s.Pos[i]-=a;s.Vel[i]-=a;s.Pos[i+1]+=b;s.Vel[i+1]+=b;}
    }
    private void RRStepVoid(RRVoidSim s,Vector2? behaviorDirection=null)
    {
        s.Tick++;float swim=s.Model.Swim;for(int i=0;i<s.Pos.Length;i++){float mag=s.Vel[i].Length();s.Vel[i]*=RRLerpMap(mag,.2f*s.Model.Size,6f*s.Model.Size,1,.7f);}
        if(s.Conscious)
        {
            s.SwimCycle+=.2f*swim;Vector2 dir=behaviorDirection??SafeNormalize(s.Pos[^1]-s.Pos[0],Vector2.UnitX);dir=SafeNormalize(dir,Vector2.UnitX);
            for(int i=0;i<s.Pos.Length;i++)
            {
                float f=i/(float)(s.Pos.Length-1);s.Vel[i]+=dir*(Lerp(1,-1,RRInv(0,.5f,f))*RRInv(.5f,0,f)*.06f*s.Model.Size*swim);
                if(i<s.Pos.Length-1){Vector2 v=SafeNormalize(s.Pos[i]-s.Pos[i+1],Vector2.UnitX),perp=new(-v.Y,v.X);s.Vel[i]+=SafeNormalize(v+perp*(MathF.Sin(s.SwimCycle-i*1.2f)*.8f*MathF.Pow(f,.3f)),v)*(.2f*s.Model.Size*swim);}
            }
            s.Vel[0]+=dir*(s.Model.MainFactor*s.Model.Size*MathF.Pow(swim,2));
        }
        for(int b=2;b<s.Pos.Length;b++)RRWeightedPush(s,b-2,b,SafeNormalize(s.Pos[b-2]-s.Pos[b],Vector2.UnitX),.1f*s.Model.Size);
        for(int i=0;i<s.Pos.Length;i++){s.Last[i]=s.Pos[i];s.Pos[i]+=s.Vel[i];}RRConnectVoid(s);
    }
    private int RRAdvanceVoid(RRVoidSim s,double now,Action step)
    {if(s.LastTime<0)s.LastTime=now;double dt=Math.Clamp(now-s.LastTime,0,.25);s.LastTime=now;s.Carry+=dt*40;int n=Math.Min(10,(int)s.Carry);s.Carry-=n;for(int i=0;i<n;i++)step();return n;}
    private static Vector2 RRMassCenter(RRVoidSim s)
    {float tm=0;Vector2 p=Vector2.Zero;for(int i=0;i<s.Pos.Length;i++){tm+=s.Model.M[i];p+=s.Pos[i]*s.Model.M[i];}return p/Math.Max(.0001f,tm);}
    private static float RREnclosure(RRVoidSim s,Vector2 preferred,out Vector2 center)
    {float tm=s.Model.M.Sum();Vector2 mc=RRMassCenter(s);center=Vector2.Lerp(mc,preferred,.9f);float ar=0;for(int i=0;i<s.Pos.Length;i++)ar+=(Vector2.Distance(center,s.Pos[i])+s.Model.R[i])*s.Model.M[i];ar/=Math.Max(.001f,tm);float br=Lerp(tm*7,15,.65f);return ar>=br?Lerp(ar,br,.2f):Lerp(ar,br,.8f);}
    private void RRConstrainEgg(RRVoidSim s,Vector2 authored,out Vector2 center,out float radius)
    {
        radius=RREnclosure(s,authored,out center);for(int i=0;i<s.Pos.Length;i++){float dst=Math.Max(0,radius-s.Model.R[i]),dist=Vector2.Distance(s.Pos[i],center);if(dist<dst)continue;Vector2 correction=SafeNormalize(center-s.Pos[i],Vector2.Zero)*((dst-dist)*.5f);s.Vel[i]-=correction;s.Pos[i]-=correction;}
        Vector2 mc=RRMassCenter(s);center=Vector2.Lerp(mc,center,.5f);for(int i=0;i<s.Pos.Length;i++)radius=Math.Max(radius,Vector2.Distance(center,s.Pos[i])+s.Model.R[i]);
    }
    private static bool RRRippleSpawnType(string type)=>!type.Equals("VoidSpawn",StringComparison.OrdinalIgnoreCase);
    private bool RRRenderVoidSim(CommandList cl,IntegratedDevToolsState state,RRVoidSim s,bool migration,float cx,float cy,int W,int H,float rain,float inEgg,out float enclosure,Vector2? eggCenter=null,float eggRadius=0)
    {
        Vector2 p=RRMassCenter(s);float hide=HideVoidAlpha(state,p,s.Type,migration)*s.Fade;Vector2 dummy;enclosure=eggRadius>0?eggRadius:RREnclosure(s,p,out dummy);if(hide<=.001f)return false;
        bool ripple=RRRippleSpawnType(s.Type);
        float darkness=lastPaletteBytes==null?.5f:Math.Clamp(1f-PalettePixel(lastPaletteBytes,30,7).X,0f,1f);
        float voidMelt=Math.Clamp(CBEffectAmount(state,"VoidMelt"),0f,1f);
        Vector4 bodyColor;
        if(ripple)bodyColor=new Vector4(RipplePurple.X,RipplePurple.Y,RipplePurple.Z,hide);
        else
        {
            // VoidSpawnGraphics.DrawSprites meshColor, non-daylight / non-RippleMigration path.
            float mr=.7f+.3f*RRInv(.1f,.9f,darkness);
            float mg=Lerp(Lerp(RRLerpMapP(darkness,.1f,.9f,.1f,.075f,.5f),.24f,inEgg),.8f,voidMelt);
            bodyColor=new Vector4(mr,mg,0f,1f);
        }

        // Normal VoidSpawn is revealed around the glowing player. The isolated preview has no
        // StoryGameSession.CanSeeVoidSpawn state, so use the realized Slugcat when available and
        // camera center otherwise, with playerGlowVision=1. RippleSpawn keeps its separate rules.
        Vector2 glowPos=new(cx+W*.5f,cy+H*.5f);
        if(!ripple)
        {
            var cr=RainWorldCreatureRuntime.Active;
            var pl=cr?.Creatures?.FirstOrDefault(x=>x!=null&&!x.Dead&&x.Template?.Type=="Slugcat"&&x.Chunks!=null&&x.Chunks.Count>0);
            if(pl!=null)glowPos=pl.Chunks[0].Pos;
        }
        float NormalAlpha(Vector2 wp)
        {
            if(ripple)return hide;
            float d=Vector2.Distance(wp,glowPos);
            return Math.Clamp(MathF.Sin(RRInv(400f,50f,d)*MathF.PI)*hide,0f,1f);
        }

        var v=new List<Pass3Vertex>();var ii=new List<ushort>();
        Vector2 baseDir=s.Pos.Length>1?SafeNormalize(s.Pos[0]-s.Pos[1],Vector2.UnitX):Vector2.UnitX;
        Vector2 prev=s.Pos[0]+baseDir*s.Model.R[0];float prevR=s.Type.Equals("ElderRipple",StringComparison.OrdinalIgnoreCase)?0:s.Model.R[0]/2;
        for(int i=0;i<s.Pos.Length;i++)
        {
            Vector2 q=s.Pos[i],d=SafeNormalize(q-prev,baseDir),n=new(-d.Y,d.X);float step=Vector2.Distance(q,prev)/5,w=(prevR+s.Model.R[i])*.5f,f=i/(float)(s.Pos.Length-1);
            Vector2 a=prev-n*w+d*step,bp=prev+n*w+d*step,cc=q-n*s.Model.R[i]-d*step,dd=q+n*s.Model.R[i]-d*step;
            Vector4 ca=bodyColor,cb=bodyColor,ccol=bodyColor,cd=bodyColor;ca.W=NormalAlpha(a);cb.W=NormalAlpha(bp);ccol.W=NormalAlpha(cc);cd.W=NormalAlpha(dd);
            ushort k=(ushort)v.Count;
            v.Add(P3V(a,new(0,f),ca,a/20,cx,cy,W,H));v.Add(P3V(bp,new(1,f),cb,bp/20,cx,cy,W,H));v.Add(P3V(cc,new(0,f),ccol,cc/20,cx,cy,W,H));v.Add(P3V(dd,new(1,f),cd,dd/20,cx,cy,W,H));
            ii.Add(k);ii.Add((ushort)(k+1));ii.Add((ushort)(k+2));ii.Add((ushort)(k+1));ii.Add((ushort)(k+3));ii.Add((ushort)(k+2));
            prev=q;prevR=s.Model.R[i];
        }
        int shaderKind=ripple?28:37;
        bool drew=DrawPass3Mesh(cl,v,ii,shaderKind,extraWhiteView,rain,new Vector4(migration?1:0,inEgg,0,0),false,W,H,grabOverride:activeCameraBindings?.GrabView);
        float total=s.Model.M.Sum();
        Vector4 glow=ripple?RipplePurple:Lerp(SaturatedGoldPreview,new Vector4(.529f,.365f,.184f,1),RRInv(.3f,.9f,darkness));
        float centerAlpha=ripple?hide:NormalAlpha(p);
        float glowA=ripple?(migration?.08f:.18f)*hide:centerAlpha*Lerp(Lerp(.1f,.4f,darkness*darkness),1f,voidMelt*.5f);
        RenderExplicitLight(cl,p,Math.Max(20,2.8f*total*10)*Lerp(.6f,1f,darkness),glow,glowA,cx,cy,W,H,false);
        if(!ripple&&voidMelt<=.0001f)
        {
            // VoidSpawnGraphics EffectSprite = Futile_White + GoldenGlow, scale=6*TotalMass.
            float effectA=MathF.Pow(Math.Max(0,centerAlpha),.6f)*RRLerpMapP(darkness,.1f,.9f,.3f,1f,1.5f);
            float size=Math.Max(1f,16f*6f*total);
            drew|=DrawPass3Quad(cl,p,size,size,0,new Vector4(1,1,1,effectA),8,extraWhiteView,rain,Vector4.Zero,cx,cy,W,H,false);
        }
        if(!ripple)RuntimeObjectLog.WriteOnce("VOIDSPAWN-SHADER","VoidSpawn","VoidSpawnGraphics","VoidSpawnBody.shader + GoldenGlow.shader","0.3.303 normal VoidSpawn is separated from RippleSpawn: VoidSpawnBody GrabPass, per-vertex glow-distance alpha, gold glow/effect; RippleSpawn remains RippleSpawnBody and purple");
        return drew;
    }

    private bool RenderRippleSpawnEgg(CommandList cl,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,float rain,RippleFilterContext filters)
    {
        double now=rain;if(!rrEggSims.TryGetValue(o,out var sim)){uint seed=RRHash($"Egg:{o.Pos.X}:{o.Pos.Y}");sim=RRNewVoidSim("RippleSpawn",seed,o.Pos,new Vector2(1,0),false,now);sim.Wiggle=20;rrEggSims[o]=sim;}
        Vector2 eggCenter=o.Pos;float eggRad=15;RRAdvanceVoid(sim,now,()=>{sim.Wiggle--;if(sim.Wiggle<1){sim.Conscious=!sim.Conscious;sim.Wiggle=RRInt(ref sim.Rng,10,sim.Conscious?80:220);}if(sim.Conscious)for(int i=0;i<sim.Pos.Length;i++){float ang=RRRange(ref sim.Rng,0,MathF.PI*2),mag=RR01(ref sim.Rng);sim.Vel[i]+=new Vector2(MathF.Cos(ang),MathF.Sin(ang))*mag;}RRStepVoid(sim);RRConstrainEgg(sim,o.Pos,out eggCenter,out eggRad);});
        RRConstrainEgg(sim,o.Pos,out eggCenter,out eggRad);bool drew=RRRenderVoidSim(cl,state,sim,false,cx,cy,W,H,rain,1,out _,eggCenter,eggRad);float alpha=HideVoidAlpha(state,eggCenter,"RippleSpawn",false)*.9f;Vector4 edge=new(7f/255f,0,Math.Clamp(alpha,0,1),Math.Clamp(1f/Math.Max(1,eggRad),0,1));drew|=DrawPass3Quad(cl,eggCenter,eggRad*2,eggRad*2,0,edge,29,extraWhiteView,rain,Vector4.Zero,cx,cy,W,H,false);
        string th=filters.EggThreshold.TryGetValue(o,out var q)?q.ToString("0.###",CultureInfo.InvariantCulture):"-1",dest=filters.EggDestination.TryGetValue(o,out var d)?d:"<auto>";RuntimeObjectLog.WriteOnceInterpolated("RENDER","RippleSpawnEgg",o.DataClass,o.Representation,$"VoidSpawnEgg source runtime: persistent RippleSpawn BodyChunks/Normal connections/swim wiggle, 0.9 mass-center anchor, enclosure constraint and VectorCircleFadable shell; filter threshold={th}, destRoom={dest}");return drew;
    }

    private static List<(RainWorldTerrainRuntime.Bez b,float len)> RRStreamSegments(IntegratedDevToolsState.ObjectInstance o)
    {if(!RainWorldTerrainRuntime.TryParseSpline("0~"+(o.RawData??""),out var s))return new();var bz=RainWorldTerrainRuntime.GetBeziers(s,o.Pos);var r=new List<(RainWorldTerrainRuntime.Bez,float)>();foreach(var b in bz){Vector2 prev=RainWorldTerrainRuntime.Eval(b,0);float l=0;for(int i=1;i<=80;i++){Vector2 q=RainWorldTerrainRuntime.Eval(b,i/80f);l+=Vector2.Distance(prev,q);prev=q;}r.Add((b,Math.Max(.001f,l)));}return r;}
    private static Vector2 RRStreamPoint(List<(RainWorldTerrainRuntime.Bez b,float len)> s,float dist,out bool end)
    {end=false;if(s.Count==0){end=true;return Vector2.Zero;}float full=s.Sum(x=>x.len);if(dist>=full){end=true;return RainWorldTerrainRuntime.Eval(s[^1].b,1);}dist=Math.Max(0,dist);foreach(var z in s){if(dist<=z.len)return RainWorldTerrainRuntime.Eval(z.b,Math.Clamp(dist/z.len,0,1));dist-=z.len;}end=true;return RainWorldTerrainRuntime.Eval(s[^1].b,1);}
    private RRVoidSim RRMigrationSpawn(IntegratedDevToolsState.ObjectInstance o,RRMigrationState st,List<(RainWorldTerrainRuntime.Bez b,float len)> seg,string ty,float width,float distance,double now)
    {
        Vector2 p=RRStreamPoint(seg,distance,out _),p2=RRStreamPoint(seg,distance+1,out _),dir=SafeNormalize(p2-p,Vector2.UnitX),perp=new(-dir.Y,dir.X);float off=RRRange(ref st.Rng,-width,width);p+=perp*off;var sim=RRNewVoidSim(ty,st.Rng^(uint)(++st.NextId*0x9e3779b9),p,dir,true,now);sim.PathProgress=distance;sim.Offset=off;st.Spawn.Add(sim);return sim;
    }
    private Vector2 RRMigrationDirection(RRVoidSim sim,List<(RainWorldTerrainRuntime.Bez b,float len)> seg,out bool end)
    {
        Vector2 p=RRStreamPoint(seg,sim.PathProgress,out end),p2=RRStreamPoint(seg,sim.PathProgress+1,out var e2),tangent=SafeNormalize(p2-p,Vector2.UnitX),perp=new(-tangent.Y,tangent.X);Vector2 cur=p+perp*sim.Offset,next=p2+perp*sim.Offset;
        while(Vector2.Distance(sim.Pos[0],cur)>Vector2.Distance(sim.Pos[0],next)&&!end){sim.PathProgress+=1;p=p2;p2=RRStreamPoint(seg,sim.PathProgress+1,out end);tangent=SafeNormalize(p2-p,tangent);perp=new(-tangent.Y,tangent.X);cur=p+perp*sim.Offset;next=p2+perp*sim.Offset;}
        if(end){sim.End=true;sim.Fade=Math.Max(0,sim.Fade-.025f);}Vector2 baseDir=SafeNormalize(cur-sim.Pos[0],tangent);if(sim.PathProgress==0)return baseDir;float num=RRInv(50,10,Vector2.Distance(sim.Pos[0],cur));return SafeNormalize(baseDir+2*num*tangent,tangent);
    }
    private bool RenderMigrationStream(CommandList cl,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,float rain,RuntimeAtmosphereLayer at)
    {
        var t=RRTok(o);float width=RRF(t,4,70);int cap=Math.Clamp(RRI(t,5,100),1,400),rate=Math.Clamp(RRI(t,6,120),5,400);string ty=t.ElementAtOrDefault(7)??"RippleSpawn";var seg=RRStreamSegments(o);if(seg.Count==0)return false;float full=seg.Sum(x=>x.len);double now=at?.RuntimeTime??rain;string sig=$"{o.Pos.X:R}|{o.Pos.Y:R}|{o.RawData}";
        if(!rrMigrationSims.TryGetValue(o,out var st)||st.Signature!=sig){st=new RRMigrationState{Rng=RRHash("Migration:"+sig),Signature=sig,LastTime=now};st.SpawnTimer=RRInt(ref st.Rng,0,rate);int initial=Math.Min(cap,(int)(full/rate/3.75f));for(int i=0;i<initial;i++){float d=i*rate*3.75f,max=d/4;RRMigrationSpawn(o,st,seg,ty,width,d+RRRange(ref st.Rng,-max,max),now);}rrMigrationSims[o]=st;}
        double dt=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;st.Carry+=dt*40;int ticks=Math.Min(10,(int)st.Carry);st.Carry-=ticks;
        for(int q=0;q<ticks;q++){
            if(st.Spawn.Count<cap&&st.SpawnTimer<=0){RRMigrationSpawn(o,st,seg,ty,width,0,now);st.SpawnTimer=rate;}st.SpawnTimer--;
            for(int i=st.Spawn.Count-1;i>=0;i--){var sim=st.Spawn[i];Vector2 dir=RRMigrationDirection(sim,seg,out _);RRStepVoid(sim,dir);if(sim.End&&sim.Fade<=0)st.Spawn.RemoveAt(i);}
        }
        bool drew=false;foreach(var sim in st.Spawn)drew|=RRRenderVoidSim(cl,state,sim,true,cx,cy,W,H,rain,0,out _);RuntimeObjectLog.WriteOnce("RENDER","SpawnMigrationStream",o.DataClass,o.Representation,"VoidSpawnMigrationStream source runtime: persistent Populate(), random initial spawnTimer, capacity/rate/width/type, 3.75 spacing estimate, FollowMigrationStream pathProgress+offset, tangent steering, end-of-path fade and HideVoidSpawn zones.");return drew;
    }

    private static Vector2 RRClampMag(Vector2 v,float max){float l=v.Length();return l>max&&l>1e-6f?v*(max/l):v;}
    private static float RRSCurve(float x,float k){x=Math.Clamp(x,0,1);float a=MathF.Pow(x,k),b=MathF.Pow(1-x,k);return a/(a+b);}
    private static Vector2 RRFlatten(Vector2 v,float axisDeg,float fac){Vector2 axis=RRDegVec(axisDeg),perp=new(-axis.Y,axis.X);return axis*Vector2.Dot(v,axis)+perp*Vector2.Dot(v,perp)*fac;}
    private Vector2 RRRnv(ref uint r){float a=RRRange(ref r,0,MathF.PI*2);return new(MathF.Cos(a),MathF.Sin(a));}
    private void RRPartStep(RRPart p,ref uint r,float scale){p.Last=p.Pos;p.Pos+=p.Vel;p.Vel+=p.RandomMovement*(1.4f*scale);p.RandomMovement=RRClampMag(p.RandomMovement+RRRnv(ref r)*(RR01(ref r)*.1f),1);}
    private RRSpinningState RRGetSpinning(IntegratedDevToolsState.ObjectInstance o,double now)
    {
        if(rrSpinningStates.TryGetValue(o,out var st))return st;st=new RRSpinningState{Rng=RRHash($"Spin:{o.Pos.X}:{o.Pos.Y}"),LastTime=now};
        st.Rng=RRHash($"Spin:{o.Pos.X}:{o.Pos.Y}");st.SinBob=RR01(ref st.Rng);st.Flip=st.FlipFrom=st.FlipTo=0;foreach(var p in st.Spine){p.Pos=p.Last=o.Pos+RRRnv(ref st.Rng);p.Vel=Vector2.Zero;}for(int a=0;a<2;a++)for(int b=0;b<3;b++){var p=st.Legs[a,b];p.Pos=p.Last=o.Pos+RRRnv(ref st.Rng);}
        for(int r=0;r<6;r++){int n=RRInt(ref st.Rng,7,27);var z=new RRRag{Pos=new Vector2[n],Last=new Vector2[n],Vel=new Vector2[n],Facing=new Vector2[n],LastFacing=new Vector2[n],FacingVel=new Vector2[n]};for(int i=0;i<n;i++){z.Pos[i]=z.Last[i]=o.Pos+RRRnv(ref st.Rng);z.Facing[i]=z.LastFacing[i]=Vector2.UnitX;}st.Rags[r]=z;}
        foreach(var ch in st.Chains)for(int i=0;i<27;i++)ch.Pos[i]=ch.Last[i]=o.Pos+RRRnv(ref st.Rng);st.Initialized=true;rrSpinningStates[o]=st;return st;
    }
    private void RRStepSpinning(RRSpinningState st,Vector2 authored)
    {
        const float scale=.5f,air=.6f;st.SinBob+=1f/Lerp(140,210,RR01(ref st.Rng));Vector2 center=authored+new Vector2(0,MathF.Sin(st.SinBob*MathF.PI*2)*18*scale);st.FlipProg=Math.Min(1,st.FlipProg+st.FlipSpeed);st.Flip=Lerp(st.FlipFrom,st.FlipTo,RRSCurve(st.FlipProg,.7f));if(st.FlipProg>=1&&RR01(ref st.Rng)<.1f){st.FlipFrom=st.Flip;float delta=Lerp(.05f,.5f,MathF.Pow(RR01(ref st.Rng),2.5f))*(RR01(ref st.Rng)<.5f?-1:1);st.FlipTo=Math.Clamp((st.Flip+0)/2+delta,-1,1);st.FlipProg=0;st.FlipSpeed=1/(Lerp(30,220,RR01(ref st.Rng))*Math.Max(.01f,MathF.Abs(st.FlipFrom-st.FlipTo)));}
        float con=30*scale;for(int i=0;i<11;i++){float f=i/10f;Vector2 ideal=RRFlatten(RRDegVec(Lerp(180,-75,f)),-15,1.3f)*(Lerp(100,40,f)*scale);ideal.X*=st.Flip;Vector2 target=center+ideal;var p=st.Spine[i];p.Vel*=air;RRPartStep(p,ref st.Rng,scale);p.Vel+=(target-p.Pos)/10;if(i>0){var prev=st.Spine[i-1];Vector2 d=p.Pos-prev.Pos;float len=d.Length(),weight=(len>=con||i!=7)?.5f:0;Vector2 corr=SafeNormalize(d,Vector2.UnitY)*((con-len)*weight);p.Pos+=corr;p.Vel+=corr;prev.Pos-=corr;prev.Vel-=corr;if(i>1){var p2=st.Spine[i-2];Vector2 n=SafeNormalize(p.Pos-p2.Pos,Vector2.UnitY);p.Vel+=n*.2f;p2.Vel-=n*.2f;}}}
        for(int side=0;side<2;side++){float sg=side==0?-1:1;for(int j=0;j<3;j++){Vector2 target;if(j==0)target=Vector2.Lerp(center,st.Spine[4].Pos,.5f)+new Vector2(st.Flip*-70+sg*Lerp(8,4,st.Flip*st.Flip),-20)*scale;else target=Vector2.Lerp(center,st.Spine[0].Pos,.5f)+new Vector2(st.Flip*40+sg*Lerp(20,10,st.Flip*st.Flip),j==1?-110:-130)*scale;var p=st.Legs[side,j];if(j==2)p.Vel+=SafeNormalize(p.Pos-st.Legs[side,0].Pos,Vector2.UnitY)*(2*scale);p.Vel*=air;RRPartStep(p,ref st.Rng,scale);p.Vel+=(target-p.Pos)/10;}
            var a=st.Legs[side,0];var b=st.Legs[side,1];Vector2 d=a.Pos-b.Pos,n=SafeNormalize(d,Vector2.UnitY);Vector2 c=n*((210*scale*.6f-d.Length())*.5f);a.Pos+=c;a.Vel+=c;b.Pos-=c;b.Vel-=c;d=a.Pos-st.Spine[0].Pos;n=SafeNormalize(d,Vector2.UnitY);c=n*((120*scale*.75f-d.Length())*.5f);a.Pos+=c;a.Vel+=c;st.Spine[0].Pos-=c;st.Spine[0].Vel-=c;var foot=st.Legs[side,2];d=b.Pos-foot.Pos;c=SafeNormalize(d,Vector2.UnitY)*(40*scale-d.Length());b.Pos+=c*.15f;b.Vel+=c*.15f;foot.Pos-=c*.85f;foot.Vel-=c*.85f;}
        // Ghost.Rags: six chains, 7..26 segments, conRad 30*scale, first node pinned to spine[4].
        foreach(var rag in st.Rags){for(int i=0;i<rag.Pos.Length;i++){rag.Last[i]=rag.Pos[i];rag.Pos[i]+=rag.Vel[i];rag.Vel[i]*=.999f;rag.Vel[i]+=RRRnv(ref st.Rng)*(.2f*scale);rag.LastFacing[i]=rag.Facing[i];rag.Facing[i]=SafeNormalize(rag.Facing[i]+rag.FacingVel[i]*.05f,Vector2.UnitX);rag.FacingVel[i]=SafeNormalize(rag.FacingVel[i]+RRRnv(ref st.Rng)*(RR01(ref st.Rng)*(rag.Vel[i].Length()/(scale*3))),Vector2.UnitX);}for(int i=0;i<rag.Pos.Length;i++){if(i==0){rag.Pos[i]=st.Spine[4].Pos;continue;}Vector2 d=rag.Pos[i]-rag.Pos[i-1],corr=SafeNormalize(d,Vector2.UnitY)*((30*scale-d.Length())*.5f);rag.Pos[i]+=corr;rag.Vel[i]+=corr;rag.Pos[i-1]-=corr;rag.Vel[i-1]-=corr;if(i>1){Vector2 n=SafeNormalize(rag.Pos[i]-rag.Pos[i-2],Vector2.UnitY);rag.Vel[i]+=n*.2f;rag.Vel[i-2]-=n*.2f;}}}
        // Ghost.Chains: two 27-link chains, alternating 19/.2 and 35/1 link data, forward+back constraints.
        for(int side=0;side<2;side++){var ch=st.Chains[side];for(int i=0;i<27;i++){ch.LastPhase[i]=ch.Phase[i];ch.Phase[i]+=ch.PhaseVel[i];ch.PhaseVel[i]*=.99f;if(RR01(ref st.Rng)<1f/14f)ch.PhaseVel[i]+=MathF.Pow(RR01(ref st.Rng),5)*(RR01(ref st.Rng)<.5f?-1:1)*ch.Vel[i].Length()/(15.5f*scale);ch.Last[i]=ch.Pos[i];ch.Pos[i]+=ch.Vel[i];ch.Vel[i]*=.999f;ch.Vel[i]+=RRRnv(ref st.Rng)*(.2f*scale);}Vector2 attach=st.Legs[side,2].Pos;void Pin(){Vector2 d=ch.Pos[0]-attach;float len0=(0%3>=2?35:19);Vector2 q=SafeNormalize(d,Vector2.UnitY)*(len0-d.Length());ch.Pos[0]+=q;ch.Vel[0]+=q;}Pin();for(int i=1;i<27;i++){float dist=(i%3>=2?35:19),mcur=(i%3>=2?1:.2f),mprev=((i-1)%3>=2?1:.2f);Vector2 d=ch.Pos[i]-ch.Pos[i-1],n=SafeNormalize(d,Vector2.UnitY);float w=mprev/(mcur+mprev);Vector2 a=n*((dist-d.Length())*w),b=n*((dist-d.Length())*(1-w));ch.Pos[i]+=a;ch.Vel[i]+=a;ch.Pos[i-1]-=b;ch.Vel[i-1]-=b;}Pin();for(int i=25;i>=0;i--){float dist=((i+1)%3>=2?35:19),mcur=(i%3>=2?1:.2f),mnext=((i+1)%3>=2?1:.2f);Vector2 d=ch.Pos[i]-ch.Pos[i+1],n=SafeNormalize(d,Vector2.UnitY);float w=mnext/(mcur+mnext);Vector2 a=n*((dist-d.Length())*w),b=n*((dist-d.Length())*(1-w));ch.Pos[i]+=a;ch.Vel[i]+=a;ch.Pos[i+1]-=b;ch.Vel[i+1]-=b;}Pin();}
    }
    private static float RRBackwardsSCurveExact(float x,float k)
    {
        x=x*2-1;if(x>=0)return .5f+k*x/(k-x+1)*.5f;x=MathF.Abs(1+x);k=-1-k;return k*x/(k-x+1)*.5f;
    }
    private static float RRAimDeg(Vector2 a,Vector2 b)=>RRVecDeg(b-a);
    private static float RRSignedAngleDeg(Vector2 from,Vector2 to)
    {from=SafeNormalize(from,Vector2.UnitY);to=SafeNormalize(to,Vector2.UnitY);return MathF.Atan2(from.X*to.Y-from.Y*to.X,Vector2.Dot(from,to))*180f/MathF.PI;}
    private static float RRSnoutContour(float f,float sideView)
    {
        float n=f<=.85f?RRLerpMap(f,0,.5f,Lerp(RRLerpMap(f,0,.5f,1.5f,2f),1,sideView),1):.2f+.8f*MathF.Sin(RRLerpMap(f,.85f,1,.5f,1)*MathF.PI);
        return n*Lerp(1,.3f,sideView*f)*5f; // Ghost.scale=.5
    }
    private static float RRThighContour(float f,bool side)
    {
        float n;if(f>=.3f){if(!side)n=f>=.65f?Math.Max(RRLerpMap(f,.65f,1,1,.2f),.1f+.6f*MathF.Sin(RRLerpMap(f,.85f,1,.5f,1)*MathF.PI)):RRLerpMapP(f,.3f,.65f,.8f,1,.5f);else n=f>=.85f?.2f+.8f*RRBackwardsSCurveExact(1-RRInv(.85f,1,f),.3f):RRLerpMapP(f,.3f,.85f,.8f,1,.5f);}else n=.2f+.6f*MathF.Sin(RRLerpMap(f,0,.3f,0,.5f)*MathF.PI);return n*7.5f;
    }
    private static float RRLowerLegContour(float f,bool side,float flip)
    {
        float a=f>=.1f?RRLerpMapP(f,.1f,.8f,1,.6f,.3f):.5f+.5f*RRBackwardsSCurveExact(RRInv(0,.1f,f),.3f);
        float n=(!side?Math.Max(a,MathF.Sin(MathF.Pow(RRInv(.2f,.5f,f),.6f)*MathF.PI)):Math.Max(a,.5f+MathF.Sin(MathF.Pow(RRInv(0,.3f,f),.5f)*MathF.PI)))+MathF.Sin(MathF.Pow(f,.5f)*MathF.PI)*(side?-1:1)*flip;
        if(f>.85f){if(side)n+=MathF.Sin(RRInv(.85f,1,f)*MathF.PI)*.7f;n*=.3f+.7f*RRInv(1,.94f,f);}return n*5f;
    }
    private static List<ushort> RRLongIndices(int segments)
    {
        var ii=new List<ushort>(Math.Max(0,segments-1)*12+6);for(int s=0;s<segments-1;s++){int n=s*4;for(int j=0;j<4;j++){ii.Add((ushort)(n+j));ii.Add((ushort)(n+j+1));ii.Add((ushort)(n+j+2));}}int k=(segments-1)*4;ii.Add((ushort)k);ii.Add((ushort)(k+1));ii.Add((ushort)(k+2));ii.Add((ushort)(k+1));ii.Add((ushort)(k+2));ii.Add((ushort)(k+3));return ii;
    }
    private static void RRLongSegment(Vector2[] vv,int seg,Vector2 a,Vector2 b,float prevL,float prevR,float curL,float curR)
    {
        Vector2 n=SafeNormalize(a-b,Vector2.UnitY),p=new(-n.Y,n.X);float d=Vector2.Distance(a,b)/5f;int k=seg*4;vv[k]=a-n*d-p*((prevL+curL)*.5f);vv[k+1]=a-n*d+p*((prevR+curR)*.5f);vv[k+2]=b+n*d-p*curL;vv[k+3]=b+n*d+p*curR;
    }
    private List<Pass3Vertex> RRGhostP3(Vector2[] pos,Vector4[] col,int segments,float cx,float cy,int W,int H)
    {
        float step=1f/Math.Max(1,(segments-1)*2+1);var v=new List<Pass3Vertex>(pos.Length);for(int i=0;i<pos.Length;i++){Vector2 uv=new(i%2==0?0:1,(i/2)*step);Vector4 c=col!=null&&i<col.Length?col[i]:Vector4.One;v.Add(P3V(pos[i],uv,c,pos[i]/20,cx,cy,W,H));}return v;
    }
    private bool RRDrawGhostSkinMesh(CommandList cl,string tex,Vector2[] pos,Vector4[] col,int segments,float rain,float cx,float cy,int W,int H)
    {
        if(!atlasCache.TryGetLoaded(tex,out var e)||e?.View==null)return false;return DrawPass3Mesh(cl,RRGhostP3(pos,col,segments,cx,cy,W,H),RRLongIndices(segments),31,e.View,rain,Vector4.Zero,false,W,H);
    }
    private bool RRDrawGhostRags(CommandList cl,RRSpinningState st,Vector4 black,Vector4 gold,float cx,float cy,int W,int H)
    {
        bool drew=false;const float scale=.5f;foreach(var rag in st.Rags){if(rag?.Pos==null||rag.Pos.Length<2)continue;int n=rag.Pos.Length;var pos=new Vector2[n*4];var col=new Vector4[n*4];float prevW=0,prevT=0,alpha=.3f+.7f*RRInv(7,27,n);Vector2 a=st.Spine[4].Pos;for(int i=0;i<n;i++){Vector2 b=rag.Pos[i],face=SafeNormalize(rag.Facing[i],Vector2.UnitX);float w=14*scale*face.X;RRLongSegment(pos,i,a,b,prevW,prevW,w,w);Vector2 norm=SafeNormalize(a-b,Vector2.UnitY);float t=.35f+.65f*RRBackwardsSCurveExact(MathF.Pow(MathF.Abs(Vector2.Dot(face,RRDegVec(45+RRVecDeg(norm)))),2),.5f);Vector4 prev=Lerp(black,gold,(t+prevT)*.5f),cur=Lerp(black,gold,t);prev.W*=alpha;cur.W*=alpha;int k=i*4;col[k]=col[k+1]=prev;col[k+2]=col[k+3]=cur;a=b;prevW=w;prevT=t;}var cv=new List<ColorVertex>(pos.Length);for(int i=0;i<pos.Length;i++)cv.Add(new ColorVertex(ToClip(pos[i],cx,cy,W,H),col[i]));DrawShapes(cl,cv,RRLongIndices(n));drew=true;}return drew;
    }
    private bool RRDrawGhostChains(CommandList cl,RRSpinningState st,Vector4 black,Vector4 gold,float cx,float cy,int W,int H)
    {
        bool drew=false;const float scale=.5f;for(int side=0;side<2;side++){var ch=st.Chains[side];Vector2 prev=st.Legs[side,2].Pos;for(int i=0;i<27;i++){Vector2 cur=ch.Pos[i];bool small=i%3<2;if(small){Vector2 m=(cur+prev)*.5f;Vector4 c0=Lerp(black,gold,.65f);bool a=DrawFutileSprite(cl,"haloGlyph-1",m,1,1,0,c0,.5f,.5f,cx,cy,W,H);bool b=DrawFutileSprite(cl,"pixel",m+new Vector2(-1,1),1,1,0,gold,.5f,.5f,cx,cy,W,H);if(!a){var vv=new List<ColorVertex>();var ii=new List<ushort>();AddEllipse(vv,ii,m,2,2,0,c0,cx,cy,W,H,8);DrawShapes(cl,vv,ii);}drew|=a||b;}else{Vector2 dir=SafeNormalize(cur-prev,Vector2.UnitY),perp=new(-dir.Y,dir.X);float ang=MathF.Sin(ch.Phase[i])*360f/MathF.PI,sx=Math.Max(.1f,MathF.Abs(RRDegVec(ang).X));float num=RRBackwardsSCurveExact(MathF.Abs(Vector2.Dot(RRDegVec(ang),SafeNormalize(cur-prev,Vector2.UnitY))),.3f);Vector4 c0=Lerp(black,gold,.65f+.1f*MathF.Sin(num*MathF.PI*2)),c1=Lerp(black,gold,.1f+.9f*num);float rot=RRAimDeg(cur,prev);bool a=DrawFutileSprite(cl,"ghostLink",cur-perp*(scale*.9f),sx,1,rot,c0,.5f,-.6666667f,cx,cy,W,H);bool b=DrawFutileSprite(cl,"ghostLink",cur+perp*(scale*.9f),sx,1,rot,c1,.5f,-.6666667f,cx,cy,W,H);if(!a&&!b){var vv=new List<ColorVertex>();var ii=new List<ushort>();AddRibbon(vv,ii,prev,cur,1.3f,1.1f,Lerp(c0,c1,.5f),cx,cy,W,H);DrawShapes(cl,vv,ii);}drew|=a||b;}prev=cur;}}return drew;
    }
    private bool RenderSpinningTopSpot(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,float rain,byte[] pal)
    {
        double now=rain;var st=RRGetSpinning(o,now);double dt=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;st.Carry+=dt*40;int ticks=Math.Min(10,(int)st.Carry);st.Carry-=ticks;for(int i=0;i<ticks;i++)RRStepSpinning(st,o.Pos);
        const float scale=.5f;var t=RRTok(o);Vector4 black=PalettePixel(pal,2,7);black.W=1;Vector4 gold=new(.5294118f,.3647059f,.1843137f,1);bool drew=false;
        float sideView=Math.Clamp((st.Spine[5].Pos.X-st.Spine[9].Pos.X)/(80*scale),-1,1);float prevL=10*scale,prevR=10*scale;Vector2 pLast=st.Spine[10].Pos,headDir=SafeNormalize(pLast-st.Spine[9].Pos,Vector2.UnitY),headBase=pLast+headDir*(5*scale),headFar=headBase+headDir*(130*scale)+new Vector2(-headDir.Y,headDir.X)*(40*scale*sideView);
        Vector2 vec=RRDegVec(180-90*sideView);vec.X=MathF.Pow(MathF.Abs(vec.X),8)*MathF.Sign(vec.X);vec*=40*scale;vec.Y-=7*scale;Vector2 distortionPos=(o.Pos+new Vector2(0,-170)+headBase+vec+st.Spine[5].Pos)/3f;
        drew|=DrawPass3Quad(cl,distortionPos,933*scale,933*scale,0,Vector4.One,33,extraWhiteView,rain,Vector4.Zero,cx,cy,W,H,false,grabOverride:activeCameraBindings?.GrabView);
        drew|=RRDrawGhostRags(cl,st,black,gold,cx,cy,W,H);drew|=RRDrawGhostChains(cl,st,black,gold,cx,cy,W,H);
        Vector2 p0=st.Spine[0].Pos,a1=p0+SafeNormalize(p0-st.Spine[1].Pos,Vector2.UnitY),neckBody=a1;var bodyPos=new Vector2[7*4];var bodyCol=Enumerable.Repeat(black,7*4).ToArray();for(int i=0;i<7;i++){float f=i/6f,bend=MathF.Sin(MathF.PI*MathF.Pow(f,1.3f));float l=Lerp(10,RRLerpMapP(sideView,-1,1,50,25,2),bend)*scale,r=Lerp(10,RRLerpMapP(sideView,1,-1,50,25,2),bend)*scale;Vector2 b=st.Spine[i].Pos;RRLongSegment(bodyPos,i,a1,b,prevL,prevR,l,r);if(i==5)neckBody=b;a1=b;prevL=l;prevR=r;}var bodyCv=new List<ColorVertex>(bodyPos.Length);for(int i=0;i<bodyPos.Length;i++)bodyCv.Add(new ColorVertex(ToClip(bodyPos[i],cx,cy,W,H),black));DrawShapes(cl,bodyCv,RRLongIndices(7));drew=true;
        Vector2 a2=st.Spine[7].Pos+SafeNormalize(st.Spine[7].Pos-st.Spine[8].Pos,Vector2.UnitY)+vec;var headPos=new Vector2[4*4];var headCol=new Vector4[4*4];Vector2 neckHead=st.Spine[7].Pos+vec;for(int j=0;j<4;j++){int si=7+j;float f=j/3f;Vector2 b=st.Spine[si].Pos+vec;float w;if(f<.15f)w=10*scale;else if(f<.4f)w=Lerp(10,20,MathF.Sin(RRLerpMap(f,.15f,.4f,0,.5f)*MathF.PI))*scale;else w=RRSnoutContour(RRInv(.4f,1,f),MathF.Abs(sideView));RRLongSegment(headPos,j,a2,b,prevL,prevR,w,w);a2=b;prevL=prevR=w;}float headAngle=RRAimDeg(headFar,headBase)/360f;for(int i=0;i<headCol.Length;i++){float f=(i/(float)(headCol.Length-1))*.25f;float w;if(f<.15f)w=10*scale;else if(f<.4f)w=Lerp(10,20,MathF.Sin(RRLerpMap(f,.15f,.4f,0,.5f)*MathF.PI))*scale;else w=RRSnoutContour(RRInv(.4f,1,f),MathF.Abs(sideView));float size=(w+w)/(2*scale);headCol[i]=new Vector4(RRInv(.1f,30,size),RRInv(-1,1,sideView),RRInv(.25f,.05f,f),headAngle);}drew|=RRDrawGhostSkinMesh(cl,"ghostScales",headPos,headCol,4,rain,cx,cy,W,H);
        Vector2 neckMid=(neckBody+neckHead)*.5f;float neckDist=Vector2.Distance(neckBody,neckHead);if(!DrawFutileSprite(cl,"Circle20",neckMid,scale*1.6f,Math.Max(scale/2f,neckDist*1.6f/20f),RRAimDeg(neckBody,neckHead),black,.5f,.5f,cx,cy,W,H)){var nv=new List<ColorVertex>();var ni=new List<ushort>();AddRibbon(nv,ni,neckBody,neckHead,4,4,black,cx,cy,W,H);DrawShapes(cl,nv,ni);} 
        if(atlasCache.TryGetLoaded("ghostScales",out var gs)&&gs?.View!=null){float rot=RRSignedAngleDeg(new Vector2(0,-1),headDir)*.25f;Vector4 hc=new(sideView*.25f,.055555556f,0,1);drew|=DrawPass3Quad(cl,headBase,64*scale,64*scale,rot,hc,32,gs.View,rain,Vector4.Zero,cx,cy,W,H,false);}
        Vector2 p24=Vector2.Lerp(st.Spine[0].Pos,st.Spine[1].Pos,.5f),hipAnchor=p24+SafeNormalize(p24-st.Spine[2].Pos,Vector2.UnitY)*(20*scale);for(int side=0;side<2;side++){Vector2 leg0=st.Legs[side,0].Pos,leg1=st.Legs[side,1].Pos,foot=st.Legs[side,2].Pos,hip=hipAnchor+SafeNormalize(headBase-hipAnchor,Vector2.UnitY)*(5*scale)+SafeNormalize(leg0-hipAnchor,Vector2.UnitY)*(10*scale),a4=hip+SafeNormalize(hip-leg0,Vector2.UnitY);float lPrev=prevL,rPrev=prevR;float bd=Vector2.Distance(hip,st.Spine[1].Pos);DrawFutileSprite(cl,"Circle20",(hipAnchor+hip)*.5f,scale,Math.Max(scale/2f,bd/40f),RRAimDeg(hip,st.Spine[1].Pos),black,.5f,.5f,cx,cy,W,H);
            var thighPos=new Vector2[7*4];var thighCol=new Vector4[7*4];for(int j=0;j<7;j++){float f=j/6f;Vector2 b=Vector2.Lerp(hip,leg0+SafeNormalize(leg0-hip,Vector2.UnitY)*(10*scale),f);float wl=RRThighContour(f,side==0),wr=RRThighContour(f,side==1);RRLongSegment(thighPos,j,a4,b,lPrev,rPrev,wl,wr);a4=b;lPrev=wl;rPrev=wr;}float a5=RRAimDeg(hip,leg0)/360f;for(int i=0;i<thighCol.Length;i++){float f=i/(float)(thighCol.Length-1);thighCol[i]=new Vector4(1,RRLerpMap(sideView,-1,1,.4f,.6f),f<.3f||f>.7f?1:0,a5);}drew|=RRDrawGhostSkinMesh(cl,"ghostBand",thighPos,thighCol,7,rain,cx,cy,W,H);
            Vector2 a6=leg0+SafeNormalize(leg0-leg1,Vector2.UnitY);var lowPos=new Vector2[17*4];var lowCol=new Vector4[17*4];for(int j=0;j<17;j++){float f=j/16f;Vector2 b=f>=.8f?Vector2.Lerp(leg1,foot,RRInv(.8f,1,f)):Vector2.Lerp(leg0,leg1,RRInv(0,.8f,f));float fl=Lerp(.7f,sideView*(side==1?-1:1),MathF.Abs(sideView)),wl=RRLowerLegContour(f,side==0,fl),wr=RRLowerLegContour(f,side==1,fl);RRLongSegment(lowPos,j,a6,b,lPrev,rPrev,wl,wr);a6=b;lPrev=wl;rPrev=wr;}float a7=RRAimDeg(leg0,foot)/360f;for(int i=0;i<lowCol.Length;i++){float f=i/(float)(lowCol.Length-1);lowCol[i]=new Vector4(1,RRLerpMap(sideView,-1,1,.4f,.6f),RRInv(.25f,.05f,f),a7);}drew|=RRDrawGhostSkinMesh(cl,"ghostPlates",lowPos,lowCol,17,rain,cx,cy,W,H);prevL=lPrev;prevR=rPrev;}
        RuntimeObjectLog.WriteOnce("RENDER","SpinningTopSpot",o.DataClass,o.Representation,"SpinningTop/Ghost source runtime + authored Ghost visual assets: ghostScales/ghostBand/ghostPlates LoadAtlasFromTexture mirror, GhostSkin/GhostBall shader equations, MakeLongMesh UV topology, Ghost chains using ghostLink/haloGlyph-1, 11 Part spine, 2x3 legs, six rags and two 27-link chains. Story/cross-room session mutations intentionally omitted from single-room preview.");return drew;
    }

}
