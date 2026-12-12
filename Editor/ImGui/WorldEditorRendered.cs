using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ImGuiNET;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.346: World Editor Rendered mode is a VIEW of the room images that already exist on disk.
    // It must never invoke Drizzle, start an external process, or create a second room-render cache.
    // Rain World's <ROOM>_<camera>.png files are encoded LevelTexture data, so the only missing step
    // here is the same LevelColor/palette decode already used by the Level Editor preview.
    private sealed class WorldRenderedSource
    {
        public int CameraIndex;
        public int Sequence;
        public string Path = string.Empty;
        public Vector2 TopLeft;
        public int Width;
        public int Height;
        public bool EncodedLevelTexture;
    }


    // World Editor Rendered mode is a static capture of the existing full Preview Runtime.
    // The capture is generated lazily once, uploaded to one small GPU thumbnail, then never ticked
    // again until the room/world cache is invalidated. This deliberately avoids a second realtime
    // runtime in World Editor while still preserving the same DevTools/effects/shader pipeline.
    private sealed class WorldRuntimeRenderedMemo
    {
        public string RoomName=string.Empty;
        public string SettingsPath=string.Empty;
        public List<WorldRenderedSource> Sources=new();
        public List<WorldRenderedSource> EncodedSources=new();
        public bool SourcesLoaded;
        public int QualityTier=-1;
        public ImageGpu Gpu;
        // Only the lightweight authoring document may be prepared ahead. Camera PNGs are NEVER
        // retained in a RAM lookahead cache: they are decoded just-in-time for the exact visible
        // room capture and disposed before returning to the UI.
        public System.Threading.Tasks.Task<LevelDocument> DocumentPrefetchTask;
        public System.Threading.Tasks.Task<WorldRenderedPreparedSources> SourcePrefetchTask;
        // Reliability fix 2026-10-24: a room whose capture raises a managed error must not retry
        // the full DevTools/runtime pass on every visible frame while pan/zoom keeps requeueing
        // it. Failures are time-limited and only repeat after this cooldown (or explicit reload).
        public long LastCaptureAttemptTicks;
        public long LastCaptureFailTicks;
        public string LastCaptureFailReason=string.Empty;
        public int CaptureFailCount;
        // Perf 2026-10-24: the disk-cache path stamp walks settings/template dependencies with real
        // file I/O. The quick-first strip probes it for many rooms per frame, so cache the q1 result
        // per memo and recompute only when the timeline, the discovered camera count, or nothing is
        // cached yet. A stale value can only ever make the strip attempt a cheap quick card — never
        // wrong content (the exact load/save still compute their own fresh paths).
        public string DiskCachePathCardTier=string.Empty;
        public string DiskCachePathCardTierTimeline=string.Empty;
        public int DiskCachePathCardTierCams=-1;
    }

    private sealed class WorldRenderedPreparedSources
    {
        public List<WorldRenderedSource> Sources=new();
        public List<WorldRenderedSource> EncodedSources=new();
        public string SettingsPath=string.Empty;
    }

    // Bounded camera decoder used only by exact static World cards. The old path decoded every
    // camera PNG in parallel and retained every Bitmap until the room finished, so a 10-20 camera
    // room could hold tens of megabytes of duplicate LevelTexture pixels before GPU scratch targets
    // were even counted. Keep only the requested camera plus a two-camera lookahead. While the
    // runtime records camera N, N+1/N+2 can finish PNG decompression on worker threads.
    private sealed class WorldRuntimeEncodedBitmapStream : IDisposable
    {
        private readonly WorldRenderedSource[] ordered;
        private readonly Dictionary<int,int> ordinalByCamera=new();
        private readonly Dictionary<int,System.Threading.Tasks.Task<Bitmap>> pending=new();
        private readonly object gate=new();
        private readonly int lookahead;
        private bool disposed;
        private long decodeWaitTicks;

        public WorldRuntimeEncodedBitmapStream(IEnumerable<WorldRenderedSource> sources,int lookahead=2)
        {
            ordered=(sources??Enumerable.Empty<WorldRenderedSource>())
                .Where(x=>x!=null&&x.EncodedLevelTexture&&!string.IsNullOrWhiteSpace(x.Path)&&File.Exists(x.Path))
                .OrderBy(x=>x.CameraIndex).ToArray();
            this.lookahead=Math.Clamp(lookahead,0,3);
            for(int i=0;i<ordered.Length;i++)ordinalByCamera[ordered[i].CameraIndex]=i;
            if(ordered.Length>0)PrimeFromOrdinal(0);
        }

        // Render-thread stall spent waiting for a camera decode; prefetched worker time is hidden.
        public double DecodeMs=>decodeWaitTicks*1000.0/System.Diagnostics.Stopwatch.Frequency;

        private System.Threading.Tasks.Task<Bitmap> StartDecode(WorldRenderedSource src)
            =>System.Threading.Tasks.Task.Run(()=>
            {
                // Reliability fix 2026-10-24: camera PNGs reach GDI+ (native code). A corrupt or
                // truncated camera used to abort the whole process inside GDI+ with no managed
                // exception and no managed log. Validate the encoded pixel data first and return
                // null so this room degrades to a managed "camera decode failed" error instead.
                if(!WorldLoadBitmap32TransientGuarded(src.Path,out string cameraWhy,out Bitmap b))
                {
                    Log($"WORLD camera safe-decode rejected {src.Path}: {cameraWhy}");
                    // Fault the task (never return null): Take() previously surfaced corrupt files
                    // as task exceptions, so the exact-capture catch records a clean managed error
                    // for this room ("camera N decode rejected: ...") and starts the retry cooldown.
                    throw new InvalidOperationException($"camera {src.CameraIndex} decode rejected: {cameraWhy}");
                }
                if(b!=null)
                {
                    // GDI+ can defer PNG decompression until pixel access. Force it on the worker
                    // so the render thread receives a fully materialized, detached Bitmap.
                    BitmapData data=null;
                    try
                    {
                        data=b.LockBits(new Rectangle(0,0,b.Width,b.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                        if(data!=null&&data.Scan0!=IntPtr.Zero)System.Runtime.InteropServices.Marshal.ReadByte(data.Scan0);
                    }
                    finally{if(data!=null)b.UnlockBits(data);}
                }
                return b;
            });

        private void PrimeFromOrdinal(int ordinal)
        {
            lock(gate)
            {
                if(disposed)return;
                int end=Math.Min(ordered.Length,ordinal+lookahead+1);
                for(int i=Math.Max(0,ordinal);i<end;i++)
                {
                    int cam=ordered[i].CameraIndex;
                    if(!pending.ContainsKey(cam))pending[cam]=StartDecode(ordered[i]);
                }
            }
        }

        public Bitmap Take(int cameraIndex)
        {
            System.Threading.Tasks.Task<Bitmap> task;int ordinal;
            lock(gate)
            {
                if(disposed)return null;
                if(!ordinalByCamera.TryGetValue(cameraIndex,out ordinal))return null;
                if(!pending.TryGetValue(cameraIndex,out task))
                {
                    task=StartDecode(ordered[ordinal]);
                    pending[cameraIndex]=task;
                }
                // Start the next bounded slice before waiting for this camera. Those decodes then
                // overlap the current camera's runtime/GPU command recording.
                int end=Math.Min(ordered.Length,ordinal+lookahead+1);
                for(int i=ordinal+1;i<end;i++)
                {
                    int cam=ordered[i].CameraIndex;
                    if(!pending.ContainsKey(cam))pending[cam]=StartDecode(ordered[i]);
                }
            }
            long waitStamp=System.Diagnostics.Stopwatch.GetTimestamp();
            Bitmap result=task.GetAwaiter().GetResult();
            System.Threading.Interlocked.Add(ref decodeWaitTicks,System.Diagnostics.Stopwatch.GetTimestamp()-waitStamp);
            lock(gate)pending.Remove(cameraIndex);
            return result;
        }

        public void Dispose()
        {
            System.Threading.Tasks.Task<Bitmap>[] leftovers;
            lock(gate)
            {
                if(disposed)return;
                disposed=true;leftovers=pending.Values.ToArray();pending.Clear();
            }
            // At most lookahead+1 tasks can exist. Drain/dispose them so an exception cannot leave
            // a decoded GDI bitmap alive after the World-card capture has been abandoned.
            foreach(var task in leftovers)
            {
                try{task.GetAwaiter().GetResult()?.Dispose();}catch{}
            }
        }
    }

    // One memo per physical room. Source discovery/path probing is intentionally NOT repeated every
    // ImGui frame; World/Project edits explicitly invalidate the affected room instead.
    private static readonly Dictionary<WorldRoom,WorldRuntimeRenderedMemo> worldRuntimeRenderedCache=new();
    private static int worldRuntimeSnapshotRevision=1000000;

    // World cards must never borrow the live Level Editor Preview renderer. The card path tears down
    // room-local GPU/runtime state aggressively to keep RAM bounded; doing that on the shared renderer
    // can invalidate DevTools/Rendered Preview resources when the user returns to the Level Editor.
    // Keep a renderer dedicated to static World captures and dispose it whenever Rendered World mode
    // is left. The live rainWorldRuntimeRenderer is therefore never mutated by card capture/cleanup.
    private static RainWorldRuntimeRenderer worldRenderedRuntimeRenderer;
    private static string worldRenderedRuntimeInitError=string.Empty;

    private static void WorldEnsureRenderedRuntimeRenderer()
    {
        if(worldRenderedRuntimeRenderer!=null||gd==null||renderer==null)return;
        try
        {
            worldRenderedRuntimeRenderer=new RainWorldRuntimeRenderer(gd,renderer);
            worldRenderedRuntimeInitError=string.Empty;
            Log("WORLD dedicated rendered-card runtime initialized");
        }
        catch(Exception ex)
        {
            worldRenderedRuntimeInitError=ex.GetType().Name+": "+ex.Message;
            try{worldRenderedRuntimeRenderer?.Dispose();}catch{}
            worldRenderedRuntimeRenderer=null;
            Log("WORLD dedicated rendered-card runtime init failed: "+ex);
        }
    }

    private static void WorldDisposeRenderedRuntimeRenderer()
    {
        if(worldRenderedRuntimeRenderer==null)return;
        try{worldRenderedRuntimeRenderer.Dispose();}catch{}
        worldRenderedRuntimeRenderer=null;worldRenderedRuntimeInitError=string.Empty;
    }

    // Persistent cache contains the RESULT of the required first DevTools/runtime frame, never a
    // substitute for it. The signature includes every room-local authored input that can change the
    // static card, so edits naturally miss the old entry and execute a fresh first frame. Keeping it
    // under render-cache-v1 also means the existing Preferences > Clear render cache removes it.
    private const string WorldRuntimeRenderedDiskCacheSchema="world-layout-runtime-frame-v6-room-addressable";

    private static string WorldRuntimeRenderedFileStamp(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return "-";
        try
        {
            var f=new FileInfo(path);
            return f.Exists?(Path.GetFullPath(path)+"|"+f.Length.ToString(CultureInfo.InvariantCulture)+"|"+f.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)):Path.GetFullPath(path)+"|missing";
        }
        catch{return path+"|error";}
    }

    private static void WorldRuntimeRenderedAppendBackgroundStamps(StringBuilder sb,WorldRoom room,WorldRenderedSource src)
    {
        if(sb==null||room==null||src==null)return;
        string file=(room.Name??string.Empty)+"_"+(src.CameraIndex+1).ToString(CultureInfo.InvariantCulture)+"_bkg.png";
        var candidates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string dir)
        {
            try{if(!string.IsNullOrWhiteSpace(dir))candidates.Add(Path.Combine(dir,file));}catch{}
        }
        Add(Path.GetDirectoryName(src.Path));
        Add(Path.GetDirectoryName(room.RoomTxtPath));
        try
        {
            string drizzle=core?.ImGuiGetDrizzleDataRoot()??string.Empty;
            if(drizzle.Length>0){Add(Path.Combine(drizzle,"Levels"));Add(Path.Combine(drizzle,"levels"));}
        }
        catch{}
        try
        {
            string rw=core?.ImGuiGetRainWorldRoot()??string.Empty;
            if(rw.Length>0)Add(Path.Combine(rw,"RainWorld_Data","StreamingAssets","levels"));
        }
        catch{}
        foreach(string candidate in candidates.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
            sb.Append("|bkg:").Append(WorldRuntimeRenderedFileStamp(candidate));
    }

    private static void WorldRuntimeRenderedAppendSettingsDependencies(StringBuilder sb,WorldRoom room,WorldRuntimeRenderedMemo memo)
    {
        if(sb==null||room==null||memo==null)return;
        string region=room.Name??string.Empty;int us=region.IndexOf('_');if(us>0)region=region[..us];
        var dirs=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddDir(string d)
        {
            try{if(string.IsNullOrWhiteSpace(d)||!Directory.Exists(d))return;d=Path.GetFullPath(d);if(seen.Add(d))dirs.Add(d);}catch{}
        }
        void AddFrom(string path)
        {
            try
            {
                if(string.IsNullOrWhiteSpace(path))return;
                string d=File.Exists(path)?Path.GetDirectoryName(path)??string.Empty:path;if(string.IsNullOrWhiteSpace(d))return;
                if(Path.GetFileName(d).Equals(region,StringComparison.OrdinalIgnoreCase))AddDir(d);
                if(Path.GetFileName(d).Equals(region+"-Rooms",StringComparison.OrdinalIgnoreCase))
                {string parent=Directory.GetParent(d)?.FullName??string.Empty;AddDir(Path.Combine(parent,region));}
                string walk=d;
                for(int i=0;i<8&&!string.IsNullOrWhiteSpace(walk);i++)
                {
                    if(Path.GetFileName(walk).Equals("World",StringComparison.OrdinalIgnoreCase)){AddDir(Path.Combine(walk,region));break;}
                    walk=Directory.GetParent(walk)?.FullName??string.Empty;
                }
            }
            catch{}
        }
        AddFrom(memo.SettingsPath);AddFrom(room.RoomTxtPath);AddFrom(worldFilePath);
        try
        {
            string rw=core?.ImGuiGetRainWorldRoot()??string.Empty;
            if(rw.Length>0)AddDir(Path.Combine(rw,"RainWorld_Data","StreamingAssets","World",region));
        }
        catch{}

        string requested=string.Empty;
        try
        {
            if(!string.IsNullOrWhiteSpace(memo.SettingsPath)&&File.Exists(memo.SettingsPath))
                foreach(string line in File.ReadLines(memo.SettingsPath))
                {
                    Match m=Regex.Match(line,@"^\s*Template\s*:\s*(.+?)\s*$",RegexOptions.IgnoreCase);
                    if(m.Success){requested=m.Groups[1].Value.Trim();break;}
                }
        }
        catch{}
        if(requested.Equals("NONE",StringComparison.OrdinalIgnoreCase))
        {sb.Append("|template:NONE");return;}
        if(string.IsNullOrWhiteSpace(requested))
        {
            foreach(string dir in dirs)
            {
                string props=Path.Combine(dir,"properties.txt");sb.Append("|props:").Append(WorldRuntimeRenderedFileStamp(props));
                try
                {
                    if(!File.Exists(props))continue;
                    foreach(string line in File.ReadLines(props))
                    {
                        Match m=Regex.Match(line,@"^\s*Room Setting Templates\s*:\s*([^,\r\n]+)",RegexOptions.IgnoreCase);
                        if(m.Success){requested=m.Groups[1].Value.Trim();break;}
                    }
                }
                catch{}
                if(!string.IsNullOrWhiteSpace(requested))break;
            }
        }
        if(string.IsNullOrWhiteSpace(requested)){sb.Append("|template:none-resolved");return;}
        string lower=requested.ToLowerInvariant();int marker=lower.LastIndexOf("_settingstemplate_",StringComparison.OrdinalIgnoreCase);if(marker>=0)lower=lower[(marker+"_settingstemplate_".Length)..];
        bool found=false;
        foreach(string dir in dirs)
        {
            string exact=Path.Combine(dir,region+"_settingstemplate_"+lower+".txt");
            if(File.Exists(exact)){sb.Append("|template:").Append(WorldRuntimeRenderedFileStamp(exact));found=true;break;}
            try
            {
                foreach(string f in Directory.EnumerateFiles(dir,"*_settingstemplate_*.txt",SearchOption.TopDirectoryOnly))
                {
                    string stem=Path.GetFileNameWithoutExtension(f)??string.Empty;int mi=stem.LastIndexOf("_settingstemplate_",StringComparison.OrdinalIgnoreCase);
                    if(mi>=0&&stem[(mi+"_settingstemplate_".Length)..].Equals(lower,StringComparison.OrdinalIgnoreCase))
                    {sb.Append("|template:").Append(WorldRuntimeRenderedFileStamp(f));found=true;break;}
                }
            }
            catch{}
            if(found)break;
        }
        if(!found)sb.Append("|template:").Append(requested).Append("|missing");
    }

    // Quick-first strip helper: memoized q1 disk-cache path (see memo fields). One expensive
    // dependency walk per room per (timeline, Discovered source), not per frame.
    private static string WorldRuntimeRenderedCardTierDiskCachePath(WorldRoom room,WorldRuntimeRenderedMemo memo)
    {
        string timeline=WorldVisualTimeline();
        int cams=memo?.EncodedSources?.Count??0;
        if(memo==null||string.IsNullOrEmpty(memo.DiskCachePathCardTier)||
           !string.Equals(memo.DiskCachePathCardTierTimeline,timeline,StringComparison.Ordinal)||
           memo.DiskCachePathCardTierCams!=cams)
        {
            string path=WorldRuntimeRenderedDiskCachePath(room,memo,WorldRenderedCardTier);
            memo.DiskCachePathCardTier=path;
            memo.DiskCachePathCardTierTimeline=timeline;
            memo.DiskCachePathCardTierCams=cams;
            return path;
        }
        return memo.DiskCachePathCardTier;
    }

    private static string WorldRuntimeRenderedDiskCachePath(WorldRoom room,WorldRuntimeRenderedMemo memo,int tier)
    {
        if(room==null||memo==null)return string.Empty;
        try
        {
            var sb=new StringBuilder(1024);
            sb.Append(WorldRuntimeRenderedDiskCacheSchema).Append('|').Append(tier).Append('|')
              .Append(room.Name??string.Empty).Append('|').Append(WorldVisualTimeline()).Append('|')
              .Append(room.GeometryWidth).Append('x').Append(room.GeometryHeight).Append('|')
              .Append(WorldRuntimeRenderedFileStamp(room.RoomTxtPath)).Append('|')
              .Append(WorldRuntimeRenderedFileStamp(memo.SettingsPath));
            WorldRuntimeRenderedAppendSettingsDependencies(sb,room,memo);
            foreach(var src in memo.EncodedSources.OrderBy(x=>x.CameraIndex))
            {
                sb.Append("|cam:").Append(src.CameraIndex).Append('@').Append(src.TopLeft.X.ToString("R",CultureInfo.InvariantCulture)).Append(',').Append(src.TopLeft.Y.ToString("R",CultureInfo.InvariantCulture))
                  .Append('|').Append(WorldRuntimeRenderedFileStamp(src.Path));
                WorldRuntimeRenderedAppendBackgroundStamps(sb,room,src);
            }
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
            string dirOut=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Cache","render-cache-v1","world-layout-runtime-v3");
            string safeRoom=Regex.Replace((room.Name??string.Empty).Trim().ToUpperInvariant(),@"[^A-Z0-9_-]","_");
            if(string.IsNullOrWhiteSpace(safeRoom))safeRoom="ROOM";
            return Path.Combine(dirOut,safeRoom+"__"+hash+".bmp");
        }
        catch{return string.Empty;}
    }

    private static ImageGpu WorldTryLoadRuntimeRenderedDiskCache(WorldRoom room,WorldRuntimeRenderedMemo memo,int tier)
    {
        string path=WorldRuntimeRenderedDiskCachePath(room,memo,tier);
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return null;
        try
        {
            SetCrashPhase("WorldDraw:RenderedDiskUpload:"+(room?.Name??"unknown"));
            // Reliability fix 2026-10-24: the disk cache is decoded by GDI+ (native). A BMP that
            // was only partially written by an older build or CRUCIALLY a half-completed save
            // used to abort the process inside GDI+ on every open of this room, with no managed
            // log at all. Validate the file first; on rejection delete the poisoned cache entry
            // and let the room recapture normally.
            if(!WorldLoadBitmap32TransientGuarded(path,out string diskWhy,out Bitmap cachedGuard))
            {
                Log($"WORLD rendered disk cache REJECTED (poisoned?) room={room?.Name} file={Path.GetFileName(path)}: {diskWhy}");
                try{File.Delete(path);}catch{}
                return null;
            }
            using Bitmap cached=cachedGuard;
            ImageGpu gpu=UploadBitmapPersistent(cached);
            ImageGpu old=memo.Gpu;memo.Gpu=gpu;memo.QualityTier=tier;
            // A disk-cache tier upgrade replaces the resident texture too. Retire the previous
            // binding after the draw instead of silently losing its reference (native/VRAM leak).
            if(old!=null&&!ReferenceEquals(old,gpu))worldRetiredPreviewGpu.Add(old);
            room.RenderedInfo=$"cached static runtime frame | q{tier} {cached.Width}x{cached.Height}";
            room.RenderedError=string.Empty;
            try{File.SetLastWriteTimeUtc(path,DateTime.UtcNow);}catch{}
            return gpu;
        }
        catch(Exception ex)
        {
            Log($"WORLD rendered disk upload failed room={room?.Name} file={path}: {ex}");
            try{File.Delete(path);}catch{}
            return null;
        }
        finally{SetCrashPhase("WorldDraw:Canvas");}
    }

    private static void WorldSaveRuntimeRenderedDiskCache(WorldRoom room,WorldRuntimeRenderedMemo memo,int tier,Bitmap bitmap)
    {
        if(bitmap==null)return;
        string path=WorldRuntimeRenderedDiskCachePath(room,memo,tier);if(string.IsNullOrWhiteSpace(path))return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)??string.Empty);
            // BMP is intentional here: this is a local hot cache. It avoids PNG compression on the
            // first render and decodes much faster on later World Editor sessions/builds.
            string tmp=path+".tmp";
            try{if(File.Exists(tmp))File.Delete(tmp);}catch{}
            bitmap.Save(tmp,ImageFormat.Bmp);
            File.Move(tmp,path,true);
        }
        catch{}
    }

    // Rendered-layout loading is a single exact pipeline. Geometry may remain visible as a zero-cost
    // placeholder while a room is pending, but we never spend CPU time building an intermediate
    // LevelColor card that will be thrown away. Full DevTools/runtime captures stay strictly serial
    // (one room at a time); only independent CPU input decode is prefetched in the background.
    private static readonly List<WorldRoom> worldRenderedWarmupQueue=new();
    private static int worldRenderedWarmupIndex;
    private static string worldRenderedWarmupRoomName=string.Empty;
    private static readonly List<WorldRoom> worldRenderedRefineQueue=new();
    private static int worldRenderedRefineIndex;
    private static bool worldRenderedExactCaptureGate;
    private static bool worldRenderedQuickLoadGate;
    private static readonly HashSet<WorldRoom> worldRenderedVisibleThisFrame=new();
    // Exact-only batch pipeline. Rendered cards never expose the old raw-PNG/LevelColor intermediate.
    // Several completed DevTools/runtime snapshots may be submitted in one UI frame so a 60 FPS cap
    // does not turn N rooms into an artificial N-frame minimum. A heavy room still ends the burst
    // naturally once the wall-clock budget is consumed.
    private const double WorldRenderedExactPumpBudgetMs=22.0;
    // Perf 2026-10-24: separate cold first-load burst budget. The old single 22 ms budget let one
    // heavy DevTools/runtime capture consume the entire burst, so N visible rooms loaded at best
    // one-per-frame, and any viewport input froze progress completely. Cold rooms (never resident
    // in this session) may now consume far more per frame; the first capture of a frame is still
    // unbounded, disk-cache hits stay bounded by their own upload cap, and refinement upgrades
    // (re-sharpening an already-loaded room) keep the small calm-budget above.
    private const double WorldRenderedExactColdPumpBudgetMs=300.0;
    // Perf rodada 4 (chunked capture): one DevTools runtime action (setup/slice/finalize ≈50-140ms)
    // per frame. Disk-cache and failed-cooldown completions remain cheap and can chain; runtime
    // captures stop the burst after the first heavy action so a frame cannot stack two slices.
    private const double WorldRenderedExactChunkFrameBudgetMs=140.0;
    private const int WorldRenderedExactPumpMaxRooms=12;
    // Perf 2026-10-24 (round 2): quick-first strip for encoded rooms. Up to this many visible
    // rooms per frame receive an immediate static card inside the small wall-clock budget below;
    // the exact DevTools/runtime capture keeps running on later frames and replaces the card.
    // Failures cooldown like the exact capture so one bad file cannot crowd the strip forever.
    private const int WorldRenderedQuickFirstPerFrame=3;
    private const double WorldRenderedQuickFirstBudgetMs=110.0;
    private const int WorldRenderedQuickStripFailCooldownMs=4000;
    private static readonly Dictionary<WorldRoom,long> worldRenderedQuickStripFailTicks=new();
    // A burst of 7-8 BMP -> GPU binding uploads per frame coincided with the
    // Rendered World GPU/managed-memory pressure events in the supplied crash logs.
    // Limit uploads per frame without changing q1 texture quality, rendered content,
    // or the slower exact renderer's own wall-clock budget.
    private const int WorldRenderedDiskUploadsPerFrame=4;
    // Keep at most one parsed room document ahead. Full camera bitmaps are never prefetched.
    // Keep CPU/I/O preparation several rooms ahead while GPU/DevTools capture remains strictly
    // serialized. 4..6 workers overlap source discovery, settings resolution and authoring-TXT
    // parsing without creating multiple heavyweight runtime renderers.
    private static readonly int WorldRenderedPrefetchAhead=Math.Clamp(Math.Max(4,Environment.ProcessorCount/4),4,6);
    private static readonly List<WorldRoom> worldRenderedQualityUpgradeQueue=new();

    // World cards intentionally use one fixed lightweight quality. Viewport zoom only scales this
    // texture in ImGui; it never asks the runtime to recapture a sharper card. The selected room
    // gets its own independent full-quality first-frame capture for the Layout inspector instead.
    private const int WorldRenderedCardTier=1;
    private const int WorldRenderedSelectedHdTier=4;
    private static int worldRenderedCaptureTierOverride=-1;
    private static bool worldRenderedSelectedHdCaptureMode;
    private static WorldRoom worldSelectedRenderedHdRoom;
    private static ImageGpu worldSelectedRenderedHdGpu;
    private static string worldSelectedRenderedHdSignature=string.Empty;
    private static string worldSelectedRenderedHdError=string.Empty;
    // Reliability fix 2026-10-24: failed HD captures used to retry on EVERY inspector frame.
    // Time-limit identical failures instead of hammering the exact-capture stack each frame.
    private static long worldSelectedRenderedHdFailTicks;
    private static string worldSelectedRenderedHdFailSignature=string.Empty;

    // Source discovery used to enumerate every PNG in the same room directory once PER ROOM.
    // Large regions therefore turned the Rendered switch into an O(rooms * files) directory scan.
    // Index each directory once for the current cache lifetime and do O(1) room-name lookups.
    private static readonly Dictionary<string,Dictionary<string,List<(int Sequence,string Path)>>> worldRenderedDirectoryIndex
        =new(StringComparer.OrdinalIgnoreCase);
    private static readonly object worldRenderedDirectoryIndexGate=new();
    private static int worldRenderedDirectoryIndexGeneration;
    // Exact World cards become visible as soon as their GPU composite is ready. Persisting the
    // small composite to disk is deliberately deferred until the region is fully refined, so cache
    // I/O never sits on the critical "all rooms rendered" path.
    private static readonly List<(WorldRoom Room,WorldRuntimeRenderedMemo Memo,int Tier)> worldRenderedPendingDiskSaves=new();
    private static long worldRenderedLastDiskSaveStamp;
    private static int WorldRenderedWarmupDone=>Math.Clamp(worldRenderedWarmupIndex,0,worldRenderedWarmupQueue.Count);
    private static int WorldRenderedWarmupTotal=>worldRenderedWarmupQueue.Count;
    private static bool WorldRenderedWarmupActive=>worldPreviewMode==WorldRoomPreviewMode.Rendered&&worldRenderedWarmupIndex<worldRenderedWarmupQueue.Count;
    private static bool WorldRenderedRefineActive=>worldPreviewMode==WorldRoomPreviewMode.Rendered&&!WorldRenderedWarmupActive&&worldRenderedRefineIndex<worldRenderedRefineQueue.Count;

    // Rendered Preview in Level Editor owns these existing encoded room-camera PNGs for as long as
    // the special preview-only document is open. The Level Editor runtime reads them through the
    // same external snapshot bridge used by static World cards, so opening this mode never asks
    // Drizzle to render the room again.
    private static readonly Dictionary<int,Bitmap> renderedPreviewLevelEncoded=new();

    // Opening another World Editor -> Rendered Preview room is a content/context switch, not a
    // request to rearrange the DevTools frontend. Keep the user's current runtime edit mode and
    // UI navigation/search state stable across the room load. Object/sound/trigger selections are
    // intentionally NOT preserved because their indices belong to the previous room's content.
    private sealed class WorldRenderedPreviewUiState
    {
        public EditMode Mode;
        public int Page,RoomTab,ObjectLayer,LastSpecificObjectLayer,SoundTypeIndex,SoundPage;
        public string EffectGroup=string.Empty,ObjectGroup=string.Empty,Search=string.Empty,SoundSearch=string.Empty;
        public string CreatureSearch=string.Empty,CreaturePack=string.Empty;
        public string RelationshipCreature=string.Empty,RelationshipCategory=string.Empty,RelationshipOrder=string.Empty,RelationshipSearch=string.Empty;
    }

    private static WorldRenderedPreviewUiState WorldCaptureRenderedPreviewUiState()
    {
        return new WorldRenderedPreviewUiState
        {
            Mode=core?.CurrentMode??EditMode.Preview,
            Page=devTools.Page,RoomTab=devTools.RoomTab,
            EffectGroup=devTools.EffectGroup??string.Empty,ObjectGroup=devTools.ObjectGroup??string.Empty,Search=devTools.Search??string.Empty,
            ObjectLayer=devObjectLayer,LastSpecificObjectLayer=devLastSpecificObjectLayer,
            SoundTypeIndex=devSoundTypeIndex,SoundPage=devSoundPage,SoundSearch=devSoundSearch??string.Empty,
            CreatureSearch=devCreatureSearch??string.Empty,CreaturePack=devCreaturePack??string.Empty,
            RelationshipCreature=devRelationshipPage.SelectedCreature??string.Empty,
            RelationshipCategory=devRelationshipPage.Category??string.Empty,
            RelationshipOrder=devRelationshipPage.Order??string.Empty,
            RelationshipSearch=devRelationshipPage.Search??string.Empty
        };
    }

    private static void WorldRestoreRenderedPreviewUiState(WorldRenderedPreviewUiState state)
    {
        if(state==null)return;
        devTools.Page=Math.Clamp(state.Page,0,4);devTools.RoomTab=Math.Clamp(state.RoomTab,0,3);
        devTools.EffectGroup=state.EffectGroup;devTools.ObjectGroup=state.ObjectGroup;devTools.Search=state.Search;
        devObjectLayer=Math.Clamp(state.ObjectLayer,0,99);devLastSpecificObjectLayer=Math.Clamp(state.LastSpecificObjectLayer,1,99);
        devSoundTypeIndex=Math.Max(0,state.SoundTypeIndex);devSoundPage=Math.Max(0,state.SoundPage);devSoundSearch=state.SoundSearch;
        devCreatureSearch=state.CreatureSearch;devCreaturePack=string.IsNullOrWhiteSpace(state.CreaturePack)?"All":state.CreaturePack;
        devRelationshipPage.SelectedCreature=string.IsNullOrWhiteSpace(state.RelationshipCreature)?"Slugcat":state.RelationshipCreature;
        devRelationshipPage.Category=string.IsNullOrWhiteSpace(state.RelationshipCategory)?"CurrentRegion":state.RelationshipCategory;
        devRelationshipPage.Order=string.IsNullOrWhiteSpace(state.RelationshipOrder)?"RegisterOrder":state.RelationshipOrder;
        devRelationshipPage.Search=state.RelationshipSearch;

        // Rendered Preview only has a runtime canvas, so preserve the user's runtime mode exactly.
        // If the previous Level Editor state was a non-runtime authoring mode, Preview remains the
        // only sensible fallback; opening the preview must still actually show the rendered room.
        EditMode mode=state.Mode==EditMode.DevTools||state.Mode==EditMode.Preview?state.Mode:EditMode.Preview;
        core?.ImGuiSetMode((int)mode);
    }

    private static void WorldEndRenderedPreviewLevelMode()
    {
        if(!renderedPreviewLevelMode&&renderedPreviewLevelEncoded.Count==0)return;
        try{core?.ImGuiEndExternalRuntimeSnapshot();}catch{}
        foreach(Bitmap b in renderedPreviewLevelEncoded.Values)try{b?.Dispose();}catch{}
        renderedPreviewLevelEncoded.Clear();
        renderedPreviewLevelMode=false;renderedPreviewRoomName=string.Empty;
    }

    private static bool WorldCanOpenRenderedPreviewInLevelEditor(WorldRoom room)
    {
        if(room==null)return false;
        // Inspector/menu enable state must be memory-only. Source discovery enumerates directories,
        // parses camera metadata and touches PNGs; doing that on room selection made the World Editor
        // hitch even though the user never clicked Open Rendered Preview. The click path performs the
        // authoritative WorldFindRenderedSources lookup and reports a normal "not found" status.
        try
        {
            WorldRuntimeRenderedMemo memo=WorldRuntimeRenderedMemoFor(room);
            if(memo!=null&&memo.SourcesLoaded)return memo.EncodedSources.Count>0;
            return !string.IsNullOrWhiteSpace(room.PreviewPath)||worldPreviewMode==WorldRoomPreviewMode.Rendered;
        }
        catch{return false;}
    }

    private static void WorldReloadRenderedPreviewDevTools(WorldRoom room)
    {
        if(room==null)return;
        projectDevToolsCampaign=string.Empty;projectDevToolsCampaignRoom=room.Name??string.Empty;
        projectDevToolsAutosaveRoom=room.Name??string.Empty;projectDevToolsAutosaveDocument=core?.Document?.FilePath??string.Empty;
        string settings=string.Empty;
        try
        {
            settings=currentProject!=null&&currentProject.Kind==RexProjectKind.World
                ? ProjectResolveProjectSettingsSource(currentProject,room.Name,string.Empty)
                : WorldRuntimeSettingsPath(room);
        }
        catch{settings=WorldRuntimeSettingsPath(room);}
        bool loaded=false;
        bool settingsFileExisted=!string.IsNullOrWhiteSpace(settings)&&File.Exists(settings);
        try
        {
            if(settingsFileExisted)
            {
                // The settings TXT contains only room-local overrides. Seed the load with the
                // effective preview values so inherited Palette/effect colors/etc stay visible
                // instead of falling back to REX hard-coded defaults.
                loaded=LoadDevToolsSettingsWithLayers(settings,DevResolvedRoomSettingsFromPreview());
                if(loaded)
                    devTools.SettingsPath=currentProject!=null&&currentProject.Kind==RexProjectKind.World
                        ? ProjectAuthoringSettingsPath(currentProject,room.Name,string.Empty) : settings;
            }
        }
        catch(Exception ex){Log($"WORLD rendered preview DevTools load failed {room.Name}: {ex.Message}");}

        if(!loaded)
        {
            // Rendered-preview room switches must never inherit the previous room's DevTools state.
            // A room with no ROOM_settings.txt is Rain World's default/empty room settings state.
            devTools.Room=new IntegratedDevToolsState.DevRoomSettings();devTools.TemplateName="NONE";devTools.ResetRoomSettingsSerializationState();
            devTools.Effects.Clear();devTools.Objects.Clear();devTools.Sounds.Clear();devTools.Triggers.Clear();devTools.UnknownLines.Clear();
            string target=string.Empty;
            try
            {
                if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
                    target=ProjectAuthoringSettingsPath(currentProject,room.Name,string.Empty);
                else
                {
                    string dir=!string.IsNullOrWhiteSpace(room.RoomTxtPath)?Path.GetDirectoryName(room.RoomTxtPath)??string.Empty:
                        Path.GetDirectoryName(room.PreviewPath??string.Empty)??string.Empty;
                    if(dir.Length>0)target=Path.Combine(dir,room.Name+"_settings.txt");
                }
            }
            catch{}
            devTools.SettingsPath=target;
            RebindDevToolsAfterHistoryRestore();devTools.Touch(false);devTools.ResetUndoHistoryBaseline();

            // Open Rendered Preview must never leave DevTools pointing at a settings path that does
            // not exist. The runtime preview/effect pipeline assumes that the current room owns a
            // concrete ROOM_settings.txt. Create a vanilla-compatible empty/default settings file
            // only when no settings file existed at all; never overwrite a malformed/existing file.
            if(!settingsFileExisted&&!string.IsNullOrWhiteSpace(target))
            {
                bool created=false;
                try
                {
                    if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
                        created=ProjectSaveDevToolsSettingsForRoom(currentProject,room.Name);
                    else
                    {
                        string dir=Path.GetDirectoryName(target)??string.Empty;if(dir.Length>0)Directory.CreateDirectory(dir);
                        created=SaveDevToolsSettingsWithLayers(target);
                    }
                    if(created)
                    {
                        settingsFileExisted=true;
                        Log($"WORLD rendered preview created missing DevTools settings room={room.Name} path={target}");
                    }
                    else Log($"WORLD rendered preview could not create missing DevTools settings room={room.Name} path={target}");
                }
                catch(Exception ex){Log($"WORLD rendered preview settings create failed {room.Name}: {ex.Message}");}
            }
            devTools.Status=settingsFileExisted
                ?$"{room.Name}: default DevTools settings ready."
                :$"{room.Name}: default DevTools settings (settings file creation failed).";
        }
        devTools.Initialized=true;RebindDevToolsAfterHistoryRestore();
        projectDevToolsAutosaveRevision=devTools.Revision;
        projectDevToolsAutosaveNextAt=ProjectDevToolsNow()+ProjectDevToolsAutosaveIntervalSeconds;
    }

    private static string WorldEnsureRenderedPreviewDevToolsSettings(WorldRoom room)
    {
        if(room==null||string.IsNullOrWhiteSpace(room.Name))return string.Empty;
        try
        {
            string existing=currentProject!=null&&currentProject.Kind==RexProjectKind.World
                ? ProjectResolveProjectSettingsSource(currentProject,room.Name,string.Empty)
                : WorldRuntimeSettingsPath(room);
            if(!string.IsNullOrWhiteSpace(existing)&&File.Exists(existing))return Path.GetFullPath(existing);

            if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
            {
                string authoring=ProjectAuthoringSettingsPath(currentProject,room.Name,string.Empty);
                string authoringDir=Path.GetDirectoryName(authoring)??string.Empty;if(authoringDir.Length>0)Directory.CreateDirectory(authoringDir);
                if(!File.Exists(authoring))File.WriteAllText(authoring,string.Empty,new UTF8Encoding(false));

                currentProject.LevelSettings[room.Name]=authoring;
                currentProject.EmbeddedSettingsText[room.Name]=string.Empty;
                currentProject.PendingEmbeddedSettingsFiles.Remove(room.Name);
                currentProject.LazyEmbeddedSettings.Remove(room.Name);

                string runtimeFolder=ProjectRuntimeSettingsFolder(currentProject,room.Name);
                if(!string.IsNullOrWhiteSpace(runtimeFolder))
                {
                    Directory.CreateDirectory(runtimeFolder);
                    string runtime=Path.Combine(runtimeFolder,ProjectRoomSettingsFileName(room.Name,string.Empty));
                    if(!File.Exists(runtime))File.WriteAllText(runtime,string.Empty,new UTF8Encoding(false));
                }
                Log($"WORLD rendered preview created missing DevTools settings before document load room={room.Name} path={authoring}");
                return authoring;
            }

            string dir=!string.IsNullOrWhiteSpace(room.RoomTxtPath)?Path.GetDirectoryName(room.RoomTxtPath)??string.Empty:
                Path.GetDirectoryName(room.PreviewPath??string.Empty)??string.Empty;
            if(dir.Length==0)return string.Empty;
            Directory.CreateDirectory(dir);
            string target=Path.Combine(dir,room.Name+"_settings.txt");
            if(!File.Exists(target))File.WriteAllText(target,string.Empty,new UTF8Encoding(false));
            Log($"WORLD rendered preview created missing standalone DevTools settings before document load room={room.Name} path={target}");
            return target;
        }
        catch(Exception ex)
        {
            Log($"WORLD rendered preview pre-load settings ensure failed {room.Name}: {ex}");
            return string.Empty;
        }
    }

    // Drizzle finalImage starts white and the renderer paints only inside the room rect, so
    // encoded camera PNGs carry pure-white margins outside the runtime room. RainEd's own
    // renderer clears its canvas instead of baking those margins; in this preview the encoded
    // snapshot is the visual authority, so rewrite outside-rect pure-white pixels to the
    // vanilla margin code (1,0,0) in memory. Official render files are untouched.
    private static void WorldFixRenderedPreviewMargins(WorldRoom room, Bitmap bmp, int cameraIndex)
    {
        try
        {
            string txtPath=room?.RoomTxtPath??string.Empty;
            if(bmp==null||cameraIndex<0||string.IsNullOrWhiteSpace(txtPath)||!File.Exists(txtPath))return;
            // Scoped per user: official vanilla/Downpour/Watcher rooms only; mod maps untouched.
            if(txtPath.IndexOf("LevelEditorProjects",StringComparison.OrdinalIgnoreCase)<0)return;
            if(bmp.Width!=1400||bmp.Height!=800)return;
            var head=new List<string>();
            using(var reader=new StreamReader(txtPath,Encoding.UTF8,true,65536))
            {
                string line;
                while(head.Count<4&&(line=reader.ReadLine())!=null)head.Add(line);
            }
            if(head.Count<4||head[0].TrimStart().StartsWith("[",StringComparison.Ordinal))return;
            string[] dims=head[1].Split('|')[0].Split('*');
            if(dims.Length<2||!int.TryParse(dims[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int w)||!int.TryParse(dims[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out int h)||w<=0||h<=0)return;
            string[] camSegs=head[3].Split('|');
            if(cameraIndex>=camSegs.Length)return;
            string[] xy=camSegs[cameraIndex].Split(',');
            if(xy.Length<2||!float.TryParse(xy[0],NumberStyles.Float,CultureInfo.InvariantCulture,out float cx)||!float.TryParse(xy[1],NumberStyles.Float,CultureInfo.InvariantCulture,out float cy))return;
            int x0=(int)Math.Round(-cx),y0=(int)Math.Round(-cy),x1=x0+w*20,y1=y0+h*20;
            var rect=new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height);
            var data=bmp.LockBits(rect,System.Drawing.Imaging.ImageLockMode.ReadWrite,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int stride=data.Stride;
                if(stride<=0)return;
                byte[] buf=new byte[stride*bmp.Height];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0,buf,0,buf.Length);
                bool changed=false;
                for(int y=0;y<bmp.Height;y++)
                {
                    bool yIn=y>=y0&&y<y1;
                    int row=y*stride;
                    for(int x=0;x<bmp.Width;x++)
                    {
                        if(yIn&&x>=x0&&x<x1)continue;
                        int o=row+x*4;
                        if(buf[o]==255&&buf[o+1]==255&&buf[o+2]==255&&buf[o+3]==255){buf[o]=0;buf[o+1]=0;buf[o+2]=1;buf[o+3]=255;changed=true;}
                    }
                }
                if(changed)System.Runtime.InteropServices.Marshal.Copy(buf,0,data.Scan0,buf.Length);
            }
            finally{try{bmp.UnlockBits(data);}catch{}}
        }
        catch{}
    }

    private static void WorldOpenRenderedPreviewInLevelEditor(WorldRoom room)
    {
        if(room==null||core==null)return;
        List<WorldRenderedSource> sources;
        try{sources=WorldFindRenderedSources(room).Where(x=>x!=null&&x.EncodedLevelTexture&&File.Exists(x.Path)).ToList();}
        catch(Exception ex){worldStatus=$"Rendered preview unavailable: {ex.Message}";return;}
        if(sources.Count==0){worldStatus=$"No rendered camera PNGs found for {room.Name}.";return;}

        RequestUnsavedAction("Open rendered preview",()=>
        {
            WorldRenderedPreviewUiState uiState=WorldCaptureRenderedPreviewUiState();
            SetCrashPhase("WorldDraw:OpenRenderedPreview:"+(room.Name??"unknown"));
            Log($"WORLD rendered Level Editor open begin room={room.Name} cameras={sources.Count}");
            try
            {
                WorldEndRenderedPreviewLevelMode();
                // Static World cards use a separate aggressively-trimmed renderer. Drop it before
                // entering the live Level Editor so no card runtime resource/state can leak into
                // the Rendered Preview/DevTools session. The normal preview renderer is independent.
                WorldDisposeRenderedRuntimeRenderer();
                WorldEnsureRenderedPreviewDevToolsSettings(room);
                LevelDocument doc=WorldBuildRuntimeSnapshotDocument(room,sources);
                if(doc==null)throw new InvalidOperationException("could not build runtime room document");
                doc.Dirty=false;doc.NewDocument=false;
                foreach(var src in sources)
                {
                    // Reliability fix 2026-10-24: validate before GDI+; invalid cameras are replaced
                    // by a placeholder instead of reaching native code and killing the process.
                    if(!WorldLoadBitmap32TransientGuarded(src.Path,out string openWhy,out Bitmap guardedOpen))
                    {
                        Log($"WORLD rendered Level Editor camera safe-decode rejected {room.Name} cam{src.CameraIndex}: {openWhy}");
                        var ph=new Bitmap(Math.Max(1,src.Width),Math.Max(1,src.Height),System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        try
                        {
                            using(var g2=System.Drawing.Graphics.FromImage(ph))
                            {
                                g2.Clear(System.Drawing.Color.FromArgb(80,255,120,120));
                                using(var pen=new System.Drawing.Pen(System.Drawing.Color.Red,3))
                                {
                                    g2.DrawLine(pen,0,0,ph.Width-1,ph.Height-1);
                                    g2.DrawLine(pen,ph.Width-1,0,0,ph.Height-1);
                                }
                            }
                        }
                        catch{}
                        renderedPreviewLevelEncoded[src.CameraIndex]=ph;
                        continue;
                    }
                    WorldFixRenderedPreviewMargins(room,guardedOpen,src.CameraIndex);
                    renderedPreviewLevelEncoded[src.CameraIndex]=guardedOpen;
                }
                Log($"WORLD rendered Level Editor source decode complete room={room.Name} cameras={renderedPreviewLevelEncoded.Count}");
                core.ImGuiLoadDocument(doc);
                WorldReloadRenderedPreviewDevTools(room);
                renderedPreviewLevelMode=true;renderedPreviewRoomName=room.Name;
                core.ImGuiBeginExternalRuntimeSnapshot(renderedPreviewLevelEncoded,unchecked(++worldRuntimeSnapshotRevision));
                // This mode already owns rendered camera PNGs. Do not start/enable the normal
                // Preview Mode (which is the editable Level Editor -> Drizzle workflow). Keep the
                // runtime edit mode and DevTools frontend state the user already had instead of
                // forcing Preview every time a room is opened from the World Editor.
                core.SetPreviewModeEnabled(false);WorldRestoreRenderedPreviewUiState(uiState);
                runtimeAtmosphere.Reset();SetMainEditorTab(MainEditorTab.LevelEditor);
                worldStatus=$"Opened rendered runtime preview: {room.Name} ({sources.Count} camera{(sources.Count==1?string.Empty:"s")}).";
                Log($"WORLD opened rendered preview in Level Editor room={room.Name} cameras={sources.Count}");
            }
            catch(Exception ex)
            {
                WorldEndRenderedPreviewLevelMode();worldStatus=$"Rendered preview failed: {ex.Message}";Log($"WORLD rendered Level Editor preview failed {room.Name}: {ex}");
            }
            finally{SetCrashPhase("WorldDraw:RightPanel");}
        });
    }

    private static void WorldDisposeRuntimePrefetch(WorldRuntimeRenderedMemo memo)
    {
        if(memo==null)return;
        // Reload is a hard generation boundary. A Task.Run(LevelDocument.Load) from the previous
        // generation can otherwise finish after the cache dictionary was cleared and keep the old
        // room/document graph alive until a later GC. There is at most the current + one lookahead
        // parse, so a short bounded join is cheaper than allowing reload-after-reload retention.
        var task=memo.DocumentPrefetchTask;memo.DocumentPrefetchTask=null;
        var sourceTask=memo.SourcePrefetchTask;memo.SourcePrefetchTask=null;
        if(task!=null&&!task.IsCompleted)
            try{task.Wait(350);}catch{}
        if(sourceTask!=null&&!sourceTask.IsCompleted)
            try{sourceTask.Wait(350);}catch{}
    }

    private static void WorldStartRuntimePreparation(WorldRoom room)
    {
        if(room==null)return;
        WorldRuntimeRenderedMemo memo=WorldRuntimeRenderedMemoFor(room);if(memo==null||memo.Gpu!=null)return;
        // CPU/I/O-only preparation may run concurrently for several visible rooms. Source/settings
        // discovery and authoring TXT parsing do not touch the GPU or IntegratedDevToolsRuntime.
        WorldStartRuntimeSourcePrefetch(room,memo);
        WorldStartRuntimeDocumentPrefetch(room,memo);
    }

    private static void WorldPrimeNextRuntimePreparation()
    {
        if(!WorldRenderedWarmupActive)return;
        int next=worldRenderedWarmupIndex+1,pendingAhead=0;
        while(next<worldRenderedWarmupQueue.Count&&pendingAhead<WorldRenderedPrefetchAhead)
        {
            WorldRoom room=worldRenderedWarmupQueue[next++];
            if(room==null)continue;
            WorldRuntimeRenderedMemo memo=WorldRuntimeRenderedMemoFor(room);
            if(memo?.Gpu!=null)continue;
            WorldStartRuntimeSourcePrefetch(room,memo);
            WorldStartRuntimeDocumentPrefetch(room,memo);
            if(memo.SourcePrefetchTask!=null||memo.DocumentPrefetchTask!=null)pendingAhead++;
        }
    }

    private static void WorldReleaseSelectedRenderedHd()
    {
        if(worldSelectedRenderedHdGpu!=null)worldRetiredPreviewGpu.Add(worldSelectedRenderedHdGpu);
        worldSelectedRenderedHdGpu=null;worldSelectedRenderedHdRoom=null;
        worldSelectedRenderedHdSignature=string.Empty;worldSelectedRenderedHdError=string.Empty;
    }

    private static ImageGpu WorldGetSelectedRenderedHdPreview(WorldRoom room)
    {
        if(room==null||worldPreviewMode!=WorldRoomPreviewMode.Rendered||worldEditMode!=WorldEditMode.Layout)return null;
        WorldRuntimeRenderedMemo memo=WorldRuntimeRenderedMemoFor(room);
        WorldRuntimeRenderedLoadSources(room,memo);
        string signature=WorldRuntimeRenderedDiskCachePath(room,memo,WorldRenderedSelectedHdTier);
        if(ReferenceEquals(worldSelectedRenderedHdRoom,room)&&worldSelectedRenderedHdGpu!=null&&
           string.Equals(worldSelectedRenderedHdSignature,signature,StringComparison.Ordinal))return worldSelectedRenderedHdGpu;

        if(!ReferenceEquals(worldSelectedRenderedHdRoom,room)||!string.Equals(worldSelectedRenderedHdSignature,signature,StringComparison.Ordinal))
            WorldReleaseSelectedRenderedHd();
        worldSelectedRenderedHdRoom=room;worldSelectedRenderedHdSignature=signature;

        // Reliability fix 2026-10-24: identical failed signature cooldown (5 s), keeps the error
        // text instead of re-running a full 4096x4096 exact capture every visible frame.
        if(worldSelectedRenderedHdGpu==null&&worldSelectedRenderedHdFailSignature.Equals(signature,StringComparison.Ordinal))
        {
            long hdCooldown=Environment.TickCount64-worldSelectedRenderedHdFailTicks;
            if(hdCooldown>=0&&hdCooldown<5000)return null;
        }

        // Do not add a second heavyweight runtime capture while the visible-card burst is active.
        // The selected card itself has first priority in that queue; HD follows on the next calm frame.
        if(WorldRenderedWarmupActive||worldRenderedExactCaptureGate||worldPreviewLoadsThisFrame>0||worldRenderedExactChunk!=null||
           (worldViewportInputFrame!=int.MinValue&&worldUiFrameSerial-worldViewportInputFrame<=1))return null;

        ImageGpu cardGpu=memo.Gpu;int cardTier=memo.QualityTier;ImageGpu capturedGpu=null;
        int retiredBefore=worldRetiredPreviewGpu.Count;
        int oldOverride=worldRenderedCaptureTierOverride;bool oldHdMode=worldRenderedSelectedHdCaptureMode;bool oldGate=worldRenderedExactCaptureGate;
        try
        {
            worldRenderedCaptureTierOverride=WorldRenderedSelectedHdTier;
            worldRenderedSelectedHdCaptureMode=true;worldRenderedExactCaptureGate=true;
            ImageGpu result=WorldGetRuntimeRenderedPreview(room,new Vector2(4096f,4096f));
            capturedGpu=memo.Gpu;
            if(capturedGpu==null||ReferenceEquals(capturedGpu,cardGpu)||memo.QualityTier!=WorldRenderedSelectedHdTier)
            {
                worldSelectedRenderedHdError=string.IsNullOrWhiteSpace(room.RenderedError)?"HD runtime frame unavailable":room.RenderedError;
                worldSelectedRenderedHdFailTicks=Environment.TickCount64;
                worldSelectedRenderedHdFailSignature=signature;
                return null;
            }
            worldSelectedRenderedHdGpu=capturedGpu;worldSelectedRenderedHdError=string.Empty;
            worldSelectedRenderedHdFailSignature=string.Empty;
            return result;
        }
        catch(Exception ex)
        {
            worldSelectedRenderedHdError=ex.Message;Log($"WORLD selected HD preview failed {room.Name}: {ex}");
            worldSelectedRenderedHdFailTicks=Environment.TickCount64;
            worldSelectedRenderedHdFailSignature=signature;
            return null;
        }
        finally
        {
            memo.Gpu=cardGpu;memo.QualityTier=cardTier;
            // The normal exact-capture path retires the previous memo texture when replacing it.
            // Here that previous texture is still the live map card, so cancel only that retirement.
            for(int i=worldRetiredPreviewGpu.Count-1;i>=retiredBefore;i--)
                if(ReferenceEquals(worldRetiredPreviewGpu[i],cardGpu))worldRetiredPreviewGpu.RemoveAt(i);
            // If capture allocated a replacement but did not become the selected HD image, retire it.
            if(capturedGpu!=null&&!ReferenceEquals(capturedGpu,cardGpu)&&!ReferenceEquals(capturedGpu,worldSelectedRenderedHdGpu))
                worldRetiredPreviewGpu.Add(capturedGpu);
            worldRenderedCaptureTierOverride=oldOverride;worldRenderedSelectedHdCaptureMode=oldHdMode;worldRenderedExactCaptureGate=oldGate;
            if(!renderedPreviewLevelMode)try{worldRenderedRuntimeRenderer?.ReleaseStaticCaptureTargets();}catch{}
        }
    }

    private static void WorldReleaseRuntimeRenderedResidentWorkingSet()
    {
        WorldReleaseSelectedRenderedHd();
        // Chunked capture leftovers die with the world working set (mode exit / region reload).
        WorldDisposeRenderedExactChunk(false);
        // Keep only lightweight source/signature metadata. GPU cards and in-flight decoded documents
        // are viewport working-set data and must not survive a switch to Geometry/Map.
        foreach(var memo in worldRuntimeRenderedCache.Values)
        {
            WorldDisposeRuntimePrefetch(memo);
            if(memo?.Gpu!=null)
            {
                worldRetiredPreviewGpu.Add(memo.Gpu);
                memo.Gpu=null;memo.QualityTier=-1;
            }
        }
        foreach(string key in worldPreviewCache.Keys.Where(k=>k.StartsWith("rendered-levelcolor|",StringComparison.OrdinalIgnoreCase)).ToList())
        {
            ImageGpu gpu=worldPreviewCache[key];worldPreviewCache.Remove(key);
            if(gpu!=null)worldRetiredPreviewGpu.Add(gpu);
        }
        worldRenderedVisibleThisFrame.Clear();
        worldRenderedQualityUpgradeQueue.Clear();
        worldRenderedPendingDiskSaves.Clear();worldRenderedLastDiskSaveStamp=0;
        worldRenderedWarmupQueue.Clear();worldRenderedWarmupIndex=0;worldRenderedWarmupRoomName=string.Empty;
        worldRenderedRefineQueue.Clear();worldRenderedRefineIndex=0;worldRenderedExactCaptureGate=false;worldRenderedQuickLoadGate=false;
        if(!renderedPreviewLevelMode)try{worldRenderedRuntimeRenderer?.ReleaseStaticCaptureTargets();}catch{}
        // Geometry/Map does not need any static-card runtime alive. Free all shader/object/atlas
        // residents here instead of keeping a second preview renderer around in the background.
        if(worldPreviewMode!=WorldRoomPreviewMode.Rendered||worldEditMode==WorldEditMode.Map)WorldDisposeRenderedRuntimeRenderer();
    }

    private static void WorldDisposeRuntimeRenderedCache()
    {
        WorldReleaseSelectedRenderedHd();
        foreach(var e in worldRuntimeRenderedCache.Values)
        {
            WorldDisposeRuntimePrefetch(e);
            if(e?.Gpu!=null)worldRetiredPreviewGpu.Add(e.Gpu);
        }
        worldRuntimeRenderedCache.Clear();
        lock(worldRenderedDirectoryIndexGate){worldRenderedDirectoryIndex.Clear();unchecked{worldRenderedDirectoryIndexGeneration++;}}
        worldRenderedVisibleThisFrame.Clear();
        worldRenderedQualityUpgradeQueue.Clear();
        worldRenderedPendingDiskSaves.Clear();worldRenderedLastDiskSaveStamp=0;
        worldRenderedWarmupQueue.Clear();worldRenderedWarmupIndex=0;worldRenderedWarmupRoomName=string.Empty;
        worldRenderedRefineQueue.Clear();worldRenderedRefineIndex=0;worldRenderedExactCaptureGate=false;worldRenderedQuickLoadGate=false;

        // A normal World reload/timeline invalidation is a content-generation boundary, not a
        // graphics-device boundary. Recreating the complete dedicated renderer on every reload
        // repeatedly allocates shaders/pipelines/atlas infrastructure and lets the process/native
        // allocators keep their old high-water pages, so working set climbed on each Reload even
        // though the old renderer had been Dispose()d. Keep immutable renderer infrastructure and
        // synchronously retire only room-specific camera/object/atlas residents. Full renderer
        // destruction still happens when leaving World Editor, switching to Map/Geometry, opening
        // Rendered Preview in Level Editor, and on application shutdown.
        if(!renderedPreviewLevelMode)
            try{worldRenderedRuntimeRenderer?.ReleaseStaticCaptureTargets();}catch{}
    }

    private static void WorldDeleteRuntimeRenderedDiskCacheForRoom(string roomName)
    {
        if(string.IsNullOrWhiteSpace(roomName))return;
        try
        {
            string safeRoom=Regex.Replace(roomName.Trim().ToUpperInvariant(),@"[^A-Z0-9_-]","_");
            if(string.IsNullOrWhiteSpace(safeRoom))return;
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Cache","render-cache-v1","world-layout-runtime-v3");
            if(!Directory.Exists(dir))return;
            foreach(string file in Directory.EnumerateFiles(dir,safeRoom+"__*.bmp",SearchOption.TopDirectoryOnly))
            {
                try{File.Delete(file);}catch(Exception ex){Log($"WORLD rendered disk cache delete failed room={roomName} file={file}: {ex.Message}");}
            }
        }
        catch(Exception ex){Log($"WORLD rendered disk cache invalidate failed room={roomName}: {ex.Message}");}
    }

    // Project DevTools/room autosave calls this directly. External/manual file edits intentionally
    // use World Editor R reload, avoiding filesystem probes for every visible card every frame.
    private static void WorldInvalidateRuntimeRenderedRoom(string roomName)
    {
        if(string.IsNullOrWhiteSpace(roomName))return;
        if(worldSelectedRenderedHdRoom!=null&&worldSelectedRenderedHdRoom.Name.Equals(roomName,StringComparison.OrdinalIgnoreCase))WorldReleaseSelectedRenderedHd();
        // Render/save of an exact same-name room supersedes both resident and persistent World-card
        // captures. Delete only that room's addressable disk cache; other rooms remain hot.
        WorldDeleteRuntimeRenderedDiskCacheForRoom(roomName);
        foreach(WorldRoom key in worldRuntimeRenderedCache.Where(kv=>kv.Value!=null&&kv.Value.RoomName.Equals(roomName,StringComparison.OrdinalIgnoreCase)).Select(kv=>kv.Key).ToList())
        {
            WorldRuntimeRenderedMemo e=worldRuntimeRenderedCache[key];worldRuntimeRenderedCache.Remove(key);
            WorldDisposeRuntimePrefetch(e);
            if(e?.Gpu!=null)worldRetiredPreviewGpu.Add(e.Gpu);
        }
        foreach(string key in worldPreviewCache.Keys.Where(k=>k.StartsWith("rendered-levelcolor|"+roomName+"|",StringComparison.OrdinalIgnoreCase)).ToList())
        {
            ImageGpu g=worldPreviewCache[key];worldPreviewCache.Remove(key);if(g!=null)worldRetiredPreviewGpu.Add(g);
        }
        for(int i=worldRenderedPendingDiskSaves.Count-1;i>=0;i--)
            if(worldRenderedPendingDiskSaves[i].Room!=null&&worldRenderedPendingDiskSaves[i].Room.Name.Equals(roomName,StringComparison.OrdinalIgnoreCase))
                worldRenderedPendingDiskSaves.RemoveAt(i);
        // A room save can add/remove numbered camera PNGs. Rebuild directory indexes lazily rather
        // than risking a stale source list; this is still far cheaper than rescanning per room.
        lock(worldRenderedDirectoryIndexGate){worldRenderedDirectoryIndex.Clear();unchecked{worldRenderedDirectoryIndexGeneration++;}}
    }

    private static bool WorldRenderedPreviewAlreadyResident(WorldRoom room)
    {
        if(room==null)return true;
        if(worldRuntimeRenderedCache.TryGetValue(room,out var memo)&&memo?.Gpu!=null)return true;
        string prefix=WorldRenderedPreviewCacheKey(room)+"|q";
        foreach(string key in worldPreviewCache.Keys)if(key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    private static bool WorldRenderedWarmupRoomMatches(WorldRoom room)
    {
        if(room==null||!WorldRoomVisibleForVisualTimeline(room))return false;
        return string.IsNullOrWhiteSpace(worldSearch)
            ||room.Name.Contains(worldSearch,StringComparison.OrdinalIgnoreCase)
            ||room.Flags.Contains(worldSearch,StringComparison.OrdinalIgnoreCase);
    }

    private static void WorldBeginRenderedWarmup()
    {
        WorldRenderedFirstApplyCacheWipeProbe();
        // A rebuilt warmup queue invalidates the room a chunked capture was walked for.
        WorldDisposeRenderedExactChunk(false);
        worldRenderedWarmupQueue.Clear();worldRenderedWarmupIndex=0;worldRenderedWarmupRoomName=string.Empty;
        worldRenderedRefineQueue.Clear();worldRenderedRefineIndex=0;worldRenderedExactCaptureGate=false;worldRenderedQuickLoadGate=false;
        worldRenderedVisibleThisFrame.Clear();worldRenderedQualityUpgradeQueue.Clear();
        worldRenderedQuickStripFailTicks.Clear();
        // Do not preload a whole region into RAM/VRAM. DrawWorldCanvas knows the actual viewport;
        // after cards are culled it queues only the rooms that are visible and need a tier.
        Log($"WORLD Rendered lazy-visible mode begin; prepareWorkers={WorldRenderedPrefetchAhead}; GPU/runtime capture serialized; full-room bitmap preload disabled; cameraDecodeLookahead=2");
    }

    // Apagar limitador do preview — TESTE TEMPORÁRIO do usuário (24/10/2026):
    // na PRIMEIRA aplicação do Rendered por sessão, apaga UMA vez todo o cache em disco do
    // World Rendered, para saber se cache antigo influía no comportamento/tempo. O usuário
    // pediu para remover isto depois — procurar por "Apagar limitador do preview" aí.
    private static bool WorldRenderedCacheWipeProbeDone;
    private static void WorldRenderedFirstApplyCacheWipeProbe()
    {
        // Apagar limitador do preview — marque aqui para remove este bloco depois
        if(WorldRenderedCacheWipeProbeDone)return;
        WorldRenderedCacheWipeProbeDone=true;
        try
        {
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Cache","render-cache-v1","world-layout-runtime-v3");
            if(!string.IsNullOrWhiteSpace(dir)&&Directory.Exists(dir))
            {
                int files=0;long bytes=0;
                foreach(string f in Directory.EnumerateFiles(dir))
                {
                    try
                    {
                        var fi=new FileInfo(f);bytes+=fi.Length;fi.Delete();files++;
                    }
                    catch{}
                }
                Log($"WORLD rendered disk cache WIPED on first Rendered apply (Apagar limitador do preview, TESTE TEMPORÁRIO): {files} arquivo(s), {bytes/1024} KB em {Path.GetFileName(dir)}");
            }
        }
        catch(Exception ex){Log("WORLD rendered cache wipe probe failed: "+ex.Message);}
    }

    private static void WorldQueueVisibleRenderedWarmup()
    {
        if(worldPreviewMode!=WorldRoomPreviewMode.Rendered)return;
        if(worldRenderedWarmupIndex>=worldRenderedWarmupQueue.Count)
        {
            worldRenderedWarmupQueue.Clear();worldRenderedWarmupIndex=0;worldRenderedWarmupRoomName=string.Empty;
        }
        else
        {
            // The viewport may have moved before all queued rooms were processed. Compact away the
            // consumed prefix and drop pending rooms that are no longer visible; otherwise a fast pan
            // would quietly turn the lazy working set back into a region-wide preload.
            if(worldRenderedWarmupIndex>0)
            {
                worldRenderedWarmupQueue.RemoveRange(0,worldRenderedWarmupIndex);
                worldRenderedWarmupIndex=0;
            }
            for(int i=worldRenderedWarmupQueue.Count-1;i>=0;i--)
                if(worldRenderedWarmupQueue[i]==null||!worldRenderedVisibleThisFrame.Contains(worldRenderedWarmupQueue[i]))
                    worldRenderedWarmupQueue.RemoveAt(i);
            // Chunked capture room panned out of the pending queue: free its snapshot/stream/composite
            // promptly instead of carrying the working set until the next capture borrows the runtime.
            if(worldRenderedExactChunk!=null)
            {
                bool pending=false;
                for(int i=worldRenderedWarmupIndex;i<worldRenderedWarmupQueue.Count;i++)
                    if(ReferenceEquals(worldRenderedWarmupQueue[i],worldRenderedExactChunk.Room)){pending=true;break;}
                if(!pending)WorldDisposeRenderedExactChunk(false);
            }
        }

        // Same containment when the queue was fully cleared/rebuilt (warmup finished or reset while a
        // chunked capture was still in flight): drop the chunk there too.
        if(worldRenderedExactChunk!=null&&!WorldRenderedWarmupActive)
            WorldDisposeRenderedExactChunk(false);

        IEnumerable<WorldRoom> ordered=worldRenderedVisibleThisFrame;
        if(worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count)
        {
            WorldRoom selected=worldRooms[worldSelectedRoom];
            if(worldRenderedVisibleThisFrame.Contains(selected))
                ordered=worldRenderedVisibleThisFrame.OrderBy(r=>ReferenceEquals(r,selected)?0:1);
        }

        foreach(WorldRoom room in ordered)
        {
            if(room==null||!WorldRenderedWarmupRoomMatches(room))continue;
            WorldRuntimeRenderedMemo memo=WorldRuntimeRenderedMemoFor(room);
            Vector2 display=WorldRoomVisualSize(room)*Math.Clamp(worldZoom,.12f,2.4f);
            int wanted=WorldRuntimeRenderedResidentTier(room,display);
            if(memo?.Gpu!=null&&memo.QualityTier>=wanted)continue;
            bool already=false;
            for(int i=worldRenderedWarmupIndex;i<worldRenderedWarmupQueue.Count;i++)
                if(ReferenceEquals(worldRenderedWarmupQueue[i],room)){already=true;break;}
            if(!already)worldRenderedWarmupQueue.Add(room);
        }

        if(WorldRenderedWarmupActive)
        {
            worldRenderedWarmupRoomName=worldRenderedWarmupQueue[worldRenderedWarmupIndex]?.Name??string.Empty;
            WorldStartRuntimePreparation(worldRenderedWarmupQueue[worldRenderedWarmupIndex]);
            WorldPrimeNextRuntimePreparation();
        }
    }

    private static void WorldPumpRenderedWarmup()
    {
        if(worldPreviewMode!=WorldRoomPreviewMode.Rendered){WorldDisposeRenderedExactChunk(false);return;}

        // Perf 2026-10-24 (round 2): quick-first strip for encoded rooms. A cold Rendered apply of a
        // big region previously stayed geometry-only for tens of seconds because every card waits
        // for a measured 300-670 ms DevTools/runtime capture. Up to WorldRenderedQuickFirstPerFrame
        // visible rooms per frame now show an immediate static LevelColor / display-PNG card; the
        // exact runtime card still refines behind it and replaces it (quick cards never set
        // memo.Gpu, so rooms remain queued for the real capture). 0.3.675 removed this strip for
        // "exact-only" memory-pressure reasons; those concerns are now covered by: the per-frame
        // cap + budget, a 4 s strip-failure cooldown, skip-when-a-disk-cache-exists, and
        // REXImageGuard on every camera decode this path performs.
        if(worldRenderedCaptureTierOverride<0&&!worldRenderedExactCaptureGate&&!renderedPreviewLevelMode&&worldRenderedExactChunk==null&&worldRenderedVisibleThisFrame.Count>0)
        {
            worldRenderedQuickLoadsCapThisFrame=WorldRenderedQuickFirstPerFrame;
            try
            {
                IEnumerable<WorldRoom> ordered=worldRenderedVisibleThisFrame;
                if(worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count)
                {
                    WorldRoom selectedRoom=worldRooms[worldSelectedRoom];
                    if(worldRenderedVisibleThisFrame.Contains(selectedRoom))
                        ordered=worldRenderedVisibleThisFrame.OrderBy(r=>ReferenceEquals(r,selectedRoom)?0:1);
                }
                long quickStamp=System.Diagnostics.Stopwatch.GetTimestamp();
                int quickTried=0,quickBuilt=0;
                foreach(WorldRoom quickRoom in ordered)
                {
                    if(quickRoom==null||!WorldRenderedWarmupRoomMatches(quickRoom))continue;
                    WorldRuntimeRenderedMemo quickMemo=WorldRuntimeRenderedMemoFor(quickRoom);
                    if(quickMemo==null||quickMemo.Gpu!=null)continue;
                    string quickKey=WorldRenderedPreviewCacheKey(quickRoom)+"|q"+WorldRenderedCardTier.ToString(CultureInfo.InvariantCulture);
                    if(worldPreviewCache.TryGetValue(quickKey,out ImageGpu quickHave)&&quickHave!=null)continue;
                    if(quickMemo.SourcesLoaded&&quickMemo.EncodedSources.Count==0&&string.IsNullOrWhiteSpace(quickRoom.PreviewPath))continue;
                    if(worldRenderedQuickStripFailTicks.TryGetValue(quickRoom,out long quickFailTs)&&Environment.TickCount64-quickFailTs<WorldRenderedQuickStripFailCooldownMs)continue;
                    // Budget check runs BEFORE each build; the first attempt is always allowed so a
                    // single visible room still gets its card even on a busy frame.
                    if(quickTried>0&&RuntimePerformanceLog.ElapsedMs(quickStamp)>=WorldRenderedQuickFirstBudgetMs)break;
                    // A resident exact disk cache loads quickly on the exact path; leave the budget
                    // to rooms that genuinely need a static card first.
                    if(quickMemo.EncodedSources.Count>0&&File.Exists(WorldRuntimeRenderedCardTierDiskCachePath(quickRoom,quickMemo)))continue;
                    quickTried++;
                    try
                    {
                        WorldRuntimeRenderedLoadSources(quickRoom,quickMemo);
                        Vector2 quickDisplay=WorldRoomVisualSize(quickRoom)*Math.Clamp(worldZoom,.12f,2.4f);
                        ImageGpu quickGpu=WorldGetFastRenderedPreview(quickRoom,quickMemo,quickDisplay);
                        if(quickGpu!=null)quickBuilt++;
                        else if(!worldRenderedQuickStripFailTicks.ContainsKey(quickRoom))
                            worldRenderedQuickStripFailTicks.Add(quickRoom,Environment.TickCount64);
                    }
                    catch(Exception quickEx)
                    {
                        if(!worldRenderedQuickStripFailTicks.ContainsKey(quickRoom))
                            worldRenderedQuickStripFailTicks.Add(quickRoom,Environment.TickCount64);
                        Log($"WORLD quick strip failed {quickRoom.Name}: {quickEx.Message}");
                    }
                    if(quickBuilt>=WorldRenderedQuickFirstPerFrame)break;
                }
                if(quickTried>0)
                    Log($"WORLD Rendered quick strip built={quickBuilt} tried={quickTried} ms={RuntimePerformanceLog.ElapsedMs(quickStamp):0.00}");
            }
            finally{worldRenderedQuickLoadsCapThisFrame=1;}
        }

        if(WorldRenderedWarmupActive)
        {
            // Perf 2026-10-24: any viewport input used to freeze the entire warmup burst for two
            // frames (a pointer resting over the canvas refreshes worldViewportInputFrame every
            // frame), so a cold first load could stall indefinitely while the user simply moves
            // the mouse. Cold rooms (nothing resident yet) keep loading during input, under the
            // larger cold budget; refinement upgrades still wait for calm input as before.
            // Perf 2026-10-24 (rodada 3b): frames that built quick cards used to skip the whole
            // exact burst, starving the DevTools pipeline forever on slow pan sessions. Both lanes
            // now share the frame — the strip above is already wall-capped at ~110 ms and the cold
            // burst below is wall-capped when the first capture finishes.
            bool inputBusy=worldViewportInputFrame!=int.MinValue&&worldUiFrameSerial-worldViewportInputFrame<=1;

            long burstStamp=System.Diagnostics.Stopwatch.GetTimestamp();
            int completed=0,runtimeCompleted=0,diskCompleted=0;
            while(WorldRenderedWarmupActive&&completed<WorldRenderedExactPumpMaxRooms)
            {
                WorldRoom room=worldRenderedWarmupQueue[worldRenderedWarmupIndex];
                worldRenderedWarmupRoomName=room?.Name??string.Empty;
                if(room==null){worldRenderedWarmupIndex++;completed++;continue;}

                WorldRuntimeRenderedMemo memo=WorldRuntimeRenderedMemoFor(room);
                Vector2 display=WorldRoomVisualSize(room)*Math.Clamp(worldZoom,.12f,2.4f);
                int wantedTier=WorldRuntimeRenderedResidentTier(room,display);
                if(memo?.Gpu!=null&&memo.QualityTier>=wantedTier){worldRenderedWarmupIndex++;completed++;continue;}

                // Cold load keeps its momentum under input; refinement parks this frame instead.
                bool coldLoad=memo==null||memo.Gpu==null;
                if(!coldLoad&&inputBusy){worldRenderedWarmupIndex++;completed++;continue;}
                if(completed>0&&RuntimePerformanceLog.ElapsedMs(burstStamp)>=
                   (coldLoad?WorldRenderedExactColdPumpBudgetMs:WorldRenderedExactPumpBudgetMs))break;

                // Keep only the next lightweight authoring document prepared. Camera PNGs are decoded
                // just-in-time for this visible room so the World Editor never builds a bitmap lookahead.
                WorldStartRuntimePreparation(room);
                WorldPrimeNextRuntimePreparation();

                int runtimeBefore=worldPreviewLoadsThisFrame;
                int diskBefore=worldRenderedDiskCacheLoadsThisFrame;
                ImageGpu gpu=null;
                worldRenderedExactCaptureGate=true;
                try{gpu=WorldGetRuntimeRenderedPreview(room,display);}
                finally{worldRenderedExactCaptureGate=false;}

                bool noEncoded=memo!=null&&memo.SourcesLoaded&&memo.EncodedSources.Count==0;
                if(memo?.Gpu!=null||noEncoded&&gpu!=null||!string.IsNullOrWhiteSpace(room.RenderedError))
                {
                    worldRenderedWarmupIndex++;completed++;
                    // Chunked capture: pending slices also bump the load counter, but the shared
                    // runtime targets must NOT be retired while a chunk still has cameras queued —
                    // Count only frames where a runtime capture actually finished/completed.
                    if(worldPreviewLoadsThisFrame>runtimeBefore&&worldRenderedExactChunk==null)runtimeCompleted++;
                    if(worldRenderedDiskCacheLoadsThisFrame>diskBefore)diskCompleted++;
                }
                else break;

                // A run of persistent exact-cache hits is cheap, but cap uploads/bindings per frame.
                if(worldRenderedDiskCacheLoadsThisFrame>=WorldRenderedDiskUploadsPerFrame)break;
                // Rodada 4 (chunked capture): setup/slice/finalize each cost 50-140 ms on the UI
                // thread; only the FIRST heavy action rides a frame, otherwise a completion frame
                // stacked another room's slice/editor setup and the lag came back. Cheap actions
                // (disk-cache hits) finish well under this sliver and still chain freely.
                if(RuntimePerformanceLog.ElapsedMs(burstStamp)>=WorldRenderedExactChunkFrameBudgetMs)break;
            }
            worldRenderedWarmupRoomName=WorldRenderedWarmupActive
                ?(worldRenderedWarmupQueue[worldRenderedWarmupIndex].Name??string.Empty)
                :string.Empty;
            if(completed>1)
                Log($"WORLD Rendered exact burst rooms={completed} runtime={runtimeCompleted} disk={diskCompleted} ms={RuntimePerformanceLog.ElapsedMs(burstStamp):0.00} remaining={Math.Max(0,worldRenderedWarmupQueue.Count-worldRenderedWarmupIndex)}");
            // Resident World cards own independent composite textures. The Preview Runtime camera
            // targets/object state are scratch data even when more rooms remain queued for a later
            // frame. Waiting for the *entire* queue to empty meant continuous pan/zoom could keep the
            // previous rooms' DevTools/runtime working set alive indefinitely. Retire it after every
            // burst that actually executed a runtime capture; disk-cache-only bursts allocate none.
            if(runtimeCompleted>0&&!renderedPreviewLevelMode)
                try{worldRenderedRuntimeRenderer?.ReleaseStaticCaptureTargets();}catch{}
            return;
        }

        // Display-only PNG rooms can still request a sharper tier after zoom. Encoded rooms never use
        // this path as an intermediate; their exact DevTools/runtime texture is already resident.
        if(worldRenderedQualityUpgradeQueue.Count>0)
        {
            for(int i=worldRenderedQualityUpgradeQueue.Count-1;i>=0;i--)
                if(worldRenderedQualityUpgradeQueue[i]==null)worldRenderedQualityUpgradeQueue.RemoveAt(i);
            if(worldRenderedQualityUpgradeQueue.Count>0&&
               (worldViewportInputFrame==int.MinValue||worldUiFrameSerial-worldViewportInputFrame>1)&&
               worldRenderedQuickLoadsThisFrame==0&&worldPreviewLoadsThisFrame==0&&worldRenderedDiskCacheLoadsThisFrame==0)
            {
                int pick=worldRenderedQualityUpgradeQueue.FindIndex(r=>worldRenderedVisibleThisFrame.Contains(r));
                if(pick<0)pick=0;
                WorldRoom room=worldRenderedQualityUpgradeQueue[pick];worldRenderedQualityUpgradeQueue.RemoveAt(pick);
                Vector2 display=WorldRoomVisualSize(room)*Math.Clamp(worldZoom,.12f,2.4f);
                worldRenderedQuickLoadGate=true;
                try{WorldGetRuntimeRenderedPreview(room,display);}
                finally{worldRenderedQuickLoadGate=false;}
            }
        }
    }

    private static void WorldQueueRuntimeRenderedDiskSave(WorldRoom room,WorldRuntimeRenderedMemo memo,int tier)
    {
        if(room==null||memo?.Gpu?.Texture==null)return;
        string path=WorldRuntimeRenderedDiskCachePath(room,memo,tier);
        if(string.IsNullOrWhiteSpace(path)||File.Exists(path))return;
        for(int i=0;i<worldRenderedPendingDiskSaves.Count;i++)
            if(ReferenceEquals(worldRenderedPendingDiskSaves[i].Memo,memo)&&worldRenderedPendingDiskSaves[i].Tier==tier)return;
        worldRenderedPendingDiskSaves.Add((room,memo,tier));
    }

    private static void WorldPumpRenderedDiskCacheSaves()
    {
        if(worldPreviewMode!=WorldRoomPreviewMode.Rendered||worldRenderedPendingDiskSaves.Count==0)return;
        if(worldRenderedQuickLoadsThisFrame>0||worldRenderedDiskCacheLoadsThisFrame>0)return;
        if(worldViewportInputFrame!=int.MinValue&&worldUiFrameSerial-worldViewportInputFrame<=2)return;
        // Normally keep readback away from an exact capture frame. If several finished cards are
        // waiting, persist one anyway so panning cannot grow an unbounded off-screen GPU working set.
        bool backlog=worldRenderedPendingDiskSaves.Count>=6;
        if(worldPreviewLoadsThisFrame>0&&!backlog)return;
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        double saveInterval=backlog?0.05:0.20;
        if(worldRenderedLastDiskSaveStamp!=0&&
           (now-worldRenderedLastDiskSaveStamp)/(double)System.Diagnostics.Stopwatch.Frequency<saveInterval)return;

        var req=worldRenderedPendingDiskSaves[0];worldRenderedPendingDiskSaves.RemoveAt(0);
        if(req.Room==null||req.Memo?.Gpu?.Texture==null)return;
        // The queue stores a memo reference. If the room was upgraded before this deferred save,
        // never write the newer texture under the older tier's cache signature.
        if(req.Memo.QualityTier!=req.Tier)return;
        string path=WorldRuntimeRenderedDiskCachePath(req.Room,req.Memo,req.Tier);
        if(string.IsNullOrWhiteSpace(path)||File.Exists(path))return;
        try
        {
            WorldEnsureRenderedRuntimeRenderer();
            worldRenderedRuntimeRenderer?.UseTextureBitmap(req.Memo.Gpu.Texture,bmp=>
            {
                if(bmp!=null)WorldSaveRuntimeRenderedDiskCache(req.Room,req.Memo,req.Tier,bmp);
                return true;
            });
            worldRenderedLastDiskSaveStamp=now;
        }
        catch(Exception ex){Log($"WORLD deferred rendered cache save failed {req.Room.Name}: {ex.Message}");}
    }

    private static void WorldTrimRuntimeRenderedGpuWorkingSet()
    {
        if(worldPreviewMode!=WorldRoomPreviewMode.Rendered)return;
        foreach(var kv in worldRuntimeRenderedCache)
        {
            WorldRoom room=kv.Key;WorldRuntimeRenderedMemo memo=kv.Value;
            if(room==null||memo?.Gpu==null||worldRenderedVisibleThisFrame.Contains(room))continue;
            // Never drop a freshly captured card before its persistent BMP exists. Once on disk, the
            // GPU copy is only a viewport working-set item and can be recreated lazily when visible.
            string disk=WorldRuntimeRenderedDiskCachePath(room,memo,memo.QualityTier);
            if(memo.EncodedSources.Count>0&&(!string.IsNullOrWhiteSpace(disk)&&!File.Exists(disk)))continue;
            ImageGpu old=memo.Gpu;memo.Gpu=null;memo.QualityTier=-1;
            worldRetiredPreviewGpu.Add(old);
            WorldDisposeRuntimePrefetch(memo);
        }

        // Display-only/legacy PNG cards use the older worldPreviewCache. Treat those as the same
        // viewport working set instead of retaining every room the user has ever panned across.
        var visibleBaseKeys=new HashSet<string>(worldRenderedVisibleThisFrame.Select(WorldRenderedPreviewCacheKey),StringComparer.OrdinalIgnoreCase);
        foreach(string key in worldPreviewCache.Keys.Where(k=>k.StartsWith("rendered-levelcolor|",StringComparison.OrdinalIgnoreCase)).ToList())
        {
            int qi=key.LastIndexOf("|q",StringComparison.OrdinalIgnoreCase);
            if(qi<=0||visibleBaseKeys.Contains(key[..qi]))continue;
            ImageGpu old=worldPreviewCache[key];worldPreviewCache.Remove(key);
            if(old!=null)worldRetiredPreviewGpu.Add(old);
        }
    }

    private static void WorldFlushRenderedPreviewEditsBeforeWorldTab()
    {
        if(!renderedPreviewLevelMode||string.IsNullOrWhiteSpace(renderedPreviewRoomName))return;
        string roomName=renderedPreviewRoomName;
        // T/World Editor is an action boundary too. Do not make the user wait for the 5 s autosave
        // before the World card can reflect a DevTools change made in the direct rendered preview.
        if(devTools.Initialized&&projectDevToolsAutosaveRevision!=devTools.Revision)
        {
            if(DevToolsSaveSettingsForCurrentRoom(roomName))projectDevToolsAutosaveRevision=devTools.Revision;
        }
    }

    private static string WorldRuntimeSettingsPath(WorldRoom room)
    {
        if(room==null)return string.Empty;
        try
        {
            // Rain World RoomSettings is timeline-aware: ROOM_settings-<Timeline>.txt wins and
            // ROOM_settings.txt is the fallback. World cards previously hard-wired the global file,
            // so campaign-only Effects/PlacedObjects/palette/template data silently disappeared.
            string timeline=WorldVisualTimeline();
            string visual=WorldResolveRoomVisualSettingsPath(room,timeline);
            if(!string.IsNullOrWhiteSpace(visual)&&File.Exists(visual))return Path.GetFullPath(visual);

            // Retain the old broad fallbacks for detached/partially configured worlds.
            if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
            {
                string projectResolved=ProjectResolveProjectSettingsSource(currentProject,room.Name,string.Empty);
                if(!string.IsNullOrWhiteSpace(projectResolved)&&File.Exists(projectResolved))return Path.GetFullPath(projectResolved);
            }
            if(currentProject!=null&&currentProject.LevelSettings.TryGetValue(room.Name,out string mapped)&&File.Exists(mapped))return Path.GetFullPath(mapped);
            string sibling=ProjectFindSettingsSibling(room.RoomTxtPath);if(File.Exists(sibling))return Path.GetFullPath(sibling);
            string previewDir=Path.GetDirectoryName(room.PreviewPath??string.Empty)??string.Empty;
            if(previewDir.Length>0)
            {
                string nearPreview=FindCaseInsensitiveFile(previewDir,room.Name+"_settings.txt");
                if(File.Exists(nearPreview))return Path.GetFullPath(nearPreview);
            }
        }
        catch{}
        return string.Empty;
    }

    private static WorldRuntimeRenderedMemo WorldRuntimeRenderedMemoFor(WorldRoom room)
    {
        if(room==null)return null;
        if(worldRuntimeRenderedCache.TryGetValue(room,out WorldRuntimeRenderedMemo memo))return memo;
        memo=new WorldRuntimeRenderedMemo{RoomName=room.Name??string.Empty};
        worldRuntimeRenderedCache[room]=memo;
        return memo;
    }

    private static void WorldStartRuntimeSourcePrefetch(WorldRoom room,WorldRuntimeRenderedMemo memo)
    {
        if(room==null||memo==null||memo.SourcesLoaded||memo.SourcePrefetchTask!=null)return;
        memo.SourcePrefetchTask=System.Threading.Tasks.Task.Run(()=>
        {
            var r=new WorldRenderedPreparedSources();
            try
            {
                r.Sources=WorldFindRenderedSources(room);
                r.EncodedSources=r.Sources.Where(x=>x!=null&&x.EncodedLevelTexture&&File.Exists(x.Path)).ToList();
                r.SettingsPath=WorldRuntimeSettingsPath(room);
            }
            catch{}
            return r;
        });
    }

    private static bool WorldConsumeRuntimeSourcePrefetch(WorldRuntimeRenderedMemo memo,bool wait)
    {
        if(memo==null||memo.SourcesLoaded)return memo?.SourcesLoaded??false;
        var task=memo.SourcePrefetchTask;if(task==null)return false;
        if(!wait&&!task.IsCompleted)return false;
        memo.SourcePrefetchTask=null;
        try
        {
            WorldRenderedPreparedSources r=task.GetAwaiter().GetResult();
            if(r!=null)
            {
                memo.Sources=r.Sources??new List<WorldRenderedSource>();
                memo.EncodedSources=r.EncodedSources??new List<WorldRenderedSource>();
                memo.SettingsPath=r.SettingsPath??string.Empty;
                memo.SourcesLoaded=true;return true;
            }
        }
        catch{}
        return false;
    }

    private static void WorldRuntimeRenderedLoadSources(WorldRoom room,WorldRuntimeRenderedMemo memo)
    {
        if(memo==null||memo.SourcesLoaded)return;
        if(room==null)
        {
            memo.SourcesLoaded=true;memo.Sources.Clear();memo.EncodedSources.Clear();memo.SettingsPath=string.Empty;return;
        }
        // If a background preparation was queued, consume it here. This is the synchronization
        // boundary before the single-threaded GPU/DevTools capture. Usually it is already complete.
        if(WorldConsumeRuntimeSourcePrefetch(memo,true))return;
        memo.Sources=WorldFindRenderedSources(room);
        memo.EncodedSources=memo.Sources.Where(x=>x.EncodedLevelTexture&&File.Exists(x.Path)).ToList();
        memo.SettingsPath=WorldRuntimeSettingsPath(room);
        memo.SourcesLoaded=true;
    }

    private static int WorldRuntimeRenderedQualityTier(Vector2 displaySize)
    {
        float needW=Math.Max(1f,displaySize.X)*1.30f,needH=Math.Max(1f,displaySize.Y)*1.30f;
        if(needW<=320f&&needH<=192f)return 0;
        if(needW<=640f&&needH<=384f)return 1;
        if(needW<=1024f&&needH<=640f)return 2;
        return 3;
    }

    private static (int Width,int Height) WorldRuntimeRenderedTierBounds(int tier)
        => tier switch{0=>(320,192),1=>(640,384),2=>(1024,640),3=>(1536,960),_=>(4096,4096)};

    // Rendered World cards are deliberately fixed at q1. Pan/zoom only changes the screen-space
    // rectangle. The one exception is the selected-room inspector capture, which temporarily forces
    // q4 and renders the runtime cameras at their native physical scale before composing the HD view.
    private static int WorldRuntimeRenderedResidentTier(WorldRoom room,Vector2 displaySize)
        => worldRenderedCaptureTierOverride>=0?worldRenderedCaptureTierOverride:WorldRenderedCardTier;

    private static string WorldRuntimeSnapshotRoomPath(WorldRoom room)
    {
        string snapshotRoomPath=room?.RoomTxtPath??string.Empty;
        try
        {
            // If this room has REX authoring data, use it for the editor/runtime snapshot while the
            // physical world tree remains authoritative for game-facing runtime outputs.
            if(room!=null&&currentProject!=null&&currentProject.Kind==RexProjectKind.World)
            {
                string projectRoom=ProjectRoomCachePath(currentProject,room.Name);
                if(File.Exists(projectRoom))snapshotRoomPath=projectRoom;
            }
        }
        catch{}
        return snapshotRoomPath;
    }

    private static void WorldStartRuntimeDocumentPrefetch(WorldRoom room,WorldRuntimeRenderedMemo memo)
    {
        if(room==null||memo==null||memo.DocumentPrefetchTask!=null)return;
        string path=WorldRuntimeSnapshotRoomPath(room);
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;
        memo.DocumentPrefetchTask=System.Threading.Tasks.Task.Run(()=>
        {
            try
            {
                // Runtime room TXT is handled by the lightweight synthetic-document path below.
                // Only authoring TXT benefits from LevelDocument.Load parsing ahead of the GPU frame.
                using var reader=new StreamReader(path,Encoding.UTF8,true,4096);
                int ch;do{ch=reader.Read();}while(ch>=0&&char.IsWhiteSpace((char)ch));
                if(ch!='[')return null;
                return LevelDocument.Load(path);
            }
            catch{return null;}
        });
    }

    private static LevelDocument WorldTakeRuntimeSnapshotDocument(WorldRoom room,WorldRuntimeRenderedMemo memo)
    {
        if(memo?.DocumentPrefetchTask!=null)
        {
            var task=memo.DocumentPrefetchTask;memo.DocumentPrefetchTask=null;
            try
            {
                LevelDocument prefetched=task.GetAwaiter().GetResult();
                if(prefetched!=null)return prefetched;
            }
            catch{}
        }
        return WorldBuildRuntimeSnapshotDocument(room,memo?.EncodedSources??new List<WorldRenderedSource>());
    }

    private static LevelDocument WorldBuildRuntimeSnapshotDocument(WorldRoom room,List<WorldRenderedSource> sources)
    {
        string snapshotRoomPath=WorldRuntimeSnapshotRoomPath(room);
        bool haveTxt=!string.IsNullOrWhiteSpace(snapshotRoomPath)&&File.Exists(snapshotRoomPath);
        if(haveTxt)
        {
            // Probe only the small header first. Runtime room TXT can end in a multi-megabyte packed
            // geometry line which is already cached by WorldLoadRoomGeometry and must not be read again.
            var header=new List<string>(11);
            using(var reader=new StreamReader(snapshotRoomPath,Encoding.UTF8,true,32768))
                for(int i=0;i<11&&!reader.EndOfStream;i++)header.Add(reader.ReadLine()??string.Empty);
            string[] lines=header.ToArray();
            string first=lines.Length>0?(lines[0]??string.Empty).TrimStart():string.Empty;
            if(first.StartsWith("[",StringComparison.Ordinal))return LevelDocument.Load(snapshotRoomPath);

            ParsedGeometry pg=WorldLoadRoomGeometry(room);
            // WorldParseRuntimeRoomGeometry exposes cells in Rain World's bottom-up tile Y so the World
            // Editor can draw them with GeometryRuntimeFormat. LevelDocument/RainWorldRoomSpace stores
            // source/editor cells top-down, so convert once before handing this synthetic document to the
            // existing Preview Runtime. Without this, terrain masks and physics would be vertically mirrored.
            var editorCells=new GeoCell[3,pg.Width,pg.Height];
            for(int l=0;l<3;l++)for(int x=0;x<pg.Width;x++)for(int ey=0;ey<pg.Height;ey++)
                editorCells[l,x,ey]=pg.Cells[l,x,pg.Height-1-ey];
            var d=new LevelDocument
            {
                Width=pg.Width,Height=pg.Height,Cells=editorCells,RawLines=lines,FilePath=snapshotRoomPath,
                BufferLeft=0,BufferTop=0,BufferRight=0,BufferBottom=0,
                HasWater=room.HasWater,WaterLevel=room.WaterLevel,WaterInFront=room.WaterInFront,
                Tiles=REXTileMatrix.CreateEmpty(pg.Width,pg.Height),TilesLoaded=true,TilesDirty=false
            };
            d.Cameras.Clear();
            List<Vector2> positions=WorldReadRenderedCameraPixels(snapshotRoomPath);
            int wanted=Math.Max(1,sources.Where(x=>x.EncodedLevelTexture).Select(x=>x.CameraIndex+1).DefaultIfEmpty(1).Max());
            for(int i=0;i<wanted;i++)
            {
                WorldRenderedSource source=sources.FirstOrDefault(x=>x.EncodedLevelTexture&&x.CameraIndex==i);
                Vector2 p=i<positions.Count?positions[i]:(source!=null?source.TopLeft:new Vector2(20f+i*1400f,20f));
                d.Cameras.Add(new CameraData(p.X/20f,p.Y/20f));
            }
            return d;
        }

        // No source/runtime room TXT: build a deliberately blank preview-only document from the
        // dimensions already present in map_<region>.txt and from the existing numbered camera PNGs.
        // The special Level Editor mode hides Environment..Misc, so this synthetic geometry can never
        // be mistaken for editable authored room data. It only supplies camera/world coordinates to
        // Preview + DevTools + Creatures while the encoded PNG remains the visual authority.
        int pxW=Math.Max(20,room!=null&&room.MapRoomWidth>0?room.MapRoomWidth*20:0);
        int pxH=Math.Max(20,room!=null&&room.MapRoomHeight>0?room.MapRoomHeight*20:0);
        sources??=new List<WorldRenderedSource>();
        foreach(var source in sources)
        {
            if(source==null)continue;
            pxW=Math.Max(pxW,(int)MathF.Ceiling(source.TopLeft.X+Math.Max(1,source.Width)));
            pxH=Math.Max(pxH,(int)MathF.Ceiling(source.TopLeft.Y+Math.Max(1,source.Height)));
        }
        int w=Math.Max(1,(int)MathF.Ceiling(pxW/20f)),h=Math.Max(1,(int)MathF.Ceiling(pxH/20f));
        var dBlank=LevelDocument.CreateNew(new NewLevelSettings
        {
            Width=w,Height=h,BufferLeft=0,BufferTop=0,BufferRight=0,BufferBottom=0,
            Fill1=false,Fill2=false,Fill3=false,AutoCameras=false,Shadowed=false
        });
        dBlank.RawLines=Array.Empty<string>();dBlank.FilePath=string.Empty;dBlank.NewDocument=false;dBlank.Dirty=false;
        dBlank.CamerasDirty=false;dBlank.TilesDirty=false;dBlank.EffectsDirty=false;dBlank.PropsDirty=false;
        dBlank.HasWater=room!=null&&room.HasWater;dBlank.WaterLevel=room!=null?room.WaterLevel:-1;dBlank.WaterInFront=room==null||room.WaterInFront;
        dBlank.Cameras.Clear();
        int count=Math.Max(1,sources.Where(x=>x!=null&&x.EncodedLevelTexture).Select(x=>x.CameraIndex+1).DefaultIfEmpty(1).Max());
        for(int i=0;i<count;i++)
        {
            WorldRenderedSource source=sources.FirstOrDefault(x=>x!=null&&x.EncodedLevelTexture&&x.CameraIndex==i);
            Vector2 p=source!=null?source.TopLeft:new Vector2(20f+i*1400f,20f);
            dBlank.Cameras.Add(new CameraData(p.X/20f,p.Y/20f));
        }
        return dBlank;
    }

    private static IntegratedDevToolsState.DevRoomSettings WorldResolvedDevRoomSettingsFromRuntime(WorldRoom room,LevelDocument doc,string settingsPath,out string resolvedTemplatePath)
    {
        resolvedTemplatePath=string.Empty;
        var fallback=new IntegratedDevToolsState.DevRoomSettings();
        try
        {
            string roomStem=room?.Name??(string.IsNullOrEmpty(doc?.FilePath)?string.Empty:Path.GetFileNameWithoutExtension(doc.FilePath));
            string sourcePath=doc?.FilePath??room?.RoomTxtPath??string.Empty;

            // Parse the exact Rain World parent template through the same IntegratedDevToolsState
            // parser used by the live Runtime Preview. The old card path copied only palette/rain/
            // wave values through PreviewRuntimeSettingsBridge, silently dropping inherited fields
            // such as terrain settings, random-item density, drone volumes and room script state.
            resolvedTemplatePath=core?.ImGuiResolvePreviewTemplatePathFromExplicitSettings(roomStem,sourcePath,settingsPath)??string.Empty;
            if(!string.IsNullOrWhiteSpace(resolvedTemplatePath)&&File.Exists(resolvedTemplatePath))
            {
                var parentState=new IntegratedDevToolsState{Initialized=true};
                if(parentState.LoadSettingsTxt(resolvedTemplatePath,false,null))
                    return parentState.Room;
                Log($"WORLD rendered template parse failed room={roomStem} template={resolvedTemplatePath} status={parentState.Status}");
            }

            // Template:NONE or a missing external template falls back to DefaultRoomSettings.ancestor.
            // Preserve the previous bridge as a last-resort source for palette/effect adjustments so
            // detached rooms still render instead of becoming unusable.
            MainForm.PreviewRuntimeSettingsBridge Resolve(int camera)
                => core?.ImGuiGetPreviewRuntimeSettingsFromExplicitSettings(roomStem,sourcePath,settingsPath,Math.Max(0,camera));
            var settings=Resolve(0);
            if(settings!=null)
            {
                fallback.DangerType=settings.DangerType??fallback.DangerType;fallback.RainIntensity=settings.RainIntensity;fallback.RumbleIntensity=settings.RumbleIntensity;
                fallback.CeilingDrips=settings.CeilingDrips;fallback.WaveSpeed=settings.WaveSpeed;fallback.WaveLength=settings.WaveLength;fallback.WaveAmplitude=settings.WaveAmplitude;
                fallback.SecondWaveLength=settings.SecondWaveLength;fallback.SecondWaveAmplitude=settings.SecondWaveAmplitude;fallback.Clouds=settings.Clouds;fallback.Grime=settings.Grime;fallback.WetTerrain=settings.WetTerrain;
                fallback.Palette=settings.Palette;fallback.EffectColorA=settings.EffectColorA;fallback.EffectColorB=settings.EffectColorB;fallback.FadePalette=settings.FadePalette;fallback.FadeAmount=settings.FadeAmount;
            }
            int screens=Math.Max(0,doc?.Cameras?.Count??0);
            fallback.FadeAmounts=new float[screens];
            for(int i=0;i<screens;i++)
            {
                var perCamera=Resolve(i);
                if(perCamera!=null)fallback.FadeAmounts[i]=Math.Clamp(perCamera.FadeAmount,0f,1f);
            }
            if(screens>0)fallback.FadeAmount=fallback.FadeAmounts[0];
        }
        catch(Exception ex){Log("WORLD rendered parent settings resolve failed: "+ex.Message);}
        return fallback;
    }

    private static Bitmap WorldBuildRuntimeSnapshotThumbnail(WorldRoom room,List<WorldRenderedSource> sources,IReadOnlyDictionary<int,Bitmap> rendered,int maxWidth,int maxHeight)
    {
        float minX=0f,minY=0f,maxX=Math.Max(1,room.GeometryWidth*20),maxY=Math.Max(1,room.GeometryHeight*20);
        foreach(var s in sources)
        {
            if(!rendered.TryGetValue(s.CameraIndex,out Bitmap bmp)||bmp==null)continue;
            minX=Math.Min(minX,s.TopLeft.X);minY=Math.Min(minY,s.TopLeft.Y);
            maxX=Math.Max(maxX,s.TopLeft.X+bmp.Width);maxY=Math.Max(maxY,s.TopLeft.Y+bmp.Height);
        }
        float fullW=Math.Max(1f,maxX-minX),fullH=Math.Max(1f,maxY-minY);
        float scale=Math.Min(1f,Math.Min(Math.Max(1,maxWidth)/fullW,Math.Max(1,maxHeight)/fullH));
        int tw=Math.Max(1,(int)MathF.Ceiling(fullW*scale)),th=Math.Max(1,(int)MathF.Ceiling(fullH*scale));
        var thumb=new Bitmap(tw,th,PixelFormat.Format32bppArgb);
        using Graphics g=Graphics.FromImage(thumb);
        g.Clear(Color.Transparent);g.CompositingMode=CompositingMode.SourceOver;
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        foreach(var s in sources.OrderBy(x=>x.CameraIndex))
        {
            if(!rendered.TryGetValue(s.CameraIndex,out Bitmap bmp)||bmp==null)continue;
            int x=(int)MathF.Round((s.TopLeft.X-minX)*scale),y=(int)MathF.Round((s.TopLeft.Y-minY)*scale);
            int w=Math.Max(1,(int)MathF.Round(bmp.Width*scale)),h=Math.Max(1,(int)MathF.Round(bmp.Height*scale));
            g.DrawImage(bmp,new Rectangle(x,y,w,h),0,0,bmp.Width,bmp.Height,GraphicsUnit.Pixel);
        }
        return thumb;
    }

    private static ImageGpu WorldGetFastRenderedPreview(WorldRoom room,WorldRuntimeRenderedMemo memo,Vector2 displaySize)
    {
        if(room==null||memo==null)return null;
        string baseKey=WorldRenderedPreviewCacheKey(room);
        int desiredTier=WorldRuntimeRenderedResidentTier(room,displaySize);
        ImageGpu fallback=null;int fallbackTier=-1;
        for(int q=3;q>=0;q--)
        {
            if(!worldPreviewCache.TryGetValue(baseKey+"|q"+q.ToString(CultureInfo.InvariantCulture),out ImageGpu cached)||cached==null)continue;
            fallback=cached;fallbackTier=q;break;
        }
        if(fallback!=null&&fallbackTier>=desiredTier)return fallback;
        // Perf 2026-10-24: cap is normally 1 (unchanged behavior). The Rendered quick-first strip
        // temporarily raises it so several visible rooms can receive a static card in one frame.
        if(worldRenderedQuickLoadsThisFrame>=worldRenderedQuickLoadsCapThisFrame)return fallback;

        List<WorldRenderedSource> sources=memo.Sources;
        // Prefer an already-authored display thumbnail/preview for the *initial* card when one is
        // available beside the encoded camera set. It is dramatically cheaper than decoding every
        // 1400x800 LevelTexture on switch-to-Rendered, and the exact runtime refinement still replaces
        // it afterwards. Numbered <ROOM>_<camera>.png files are never mistaken for display images.
        if(!string.IsNullOrWhiteSpace(room.PreviewPath)&&File.Exists(room.PreviewPath))
        {
            bool encodedPath=Regex.IsMatch(Path.GetFileName(room.PreviewPath)??string.Empty,"^"+Regex.Escape(room.Name??string.Empty)+@"_(\d+)\.png$",RegexOptions.IgnoreCase);
            if(!encodedPath)
            {
                try
                {
                    string previewFull=Path.GetFullPath(room.PreviewPath);
                    encodedPath=memo.EncodedSources.Any(x=>x!=null&&!string.IsNullOrWhiteSpace(x.Path)&&Path.GetFullPath(x.Path).Equals(previewFull,StringComparison.OrdinalIgnoreCase));
                }
                catch{}
            }
            if(!encodedPath&&WorldTryReadBitmapSize(room.PreviewPath,out int pw,out int ph))
                sources=new List<WorldRenderedSource>{new WorldRenderedSource{CameraIndex=0,Sequence=1,Path=room.PreviewPath,TopLeft=Vector2.Zero,Width=pw,Height=ph,EncodedLevelTexture=false}};
        }
        if(sources==null||sources.Count==0)return fallback;
        var bounds=WorldRuntimeRenderedTierBounds(desiredTier);
        string key=baseKey+"|q"+desiredTier.ToString(CultureInfo.InvariantCulture);
        try
        {
            Bitmap thumb;
            if(sources.Count==1&&!sources[0].EncodedLevelTexture)
            {
                thumb=WorldBuildDirectRenderedThumbnail(sources[0],bounds.Width,bounds.Height);
                room.RenderedInfo="existing display PNG";room.RenderedError=string.Empty;
            }
            else
            {
                thumb=WorldBuildEncodedRenderedThumbnail(room,sources,bounds.Width,bounds.Height,out string info,out string error);
                room.RenderedInfo=info;room.RenderedError=error;
            }
            using(thumb)
            {
                ImageGpu gpu=UploadBitmapPersistent(thumb);
                if(worldPreviewCache.TryGetValue(key,out ImageGpu old)&&old!=null&&!ReferenceEquals(old,gpu))worldRetiredPreviewGpu.Add(old);
                worldPreviewCache[key]=gpu;worldRenderedQuickLoadsThisFrame++;return gpu;
            }
        }
        catch(Exception ex)
        {
            room.RenderedError=ex.Message;Log($"WORLD quick rendered preview failed {room.Name}: {ex.Message}");return fallback;
        }
    }

    private static WorldRenderedExactChunk worldRenderedExactChunk;

    // Perf 2026-10-24 (rodada 4): chunked World Rendered capture. Previously ALL of a room's cameras
    // were captured inside ONE UI frame because the DevTools/GPU runtime may only touch the UI thread
    // (D3D11/Veldrid shared state; a worker thread caused native crashes in earlier builds), so a
    // multi-camera room produced a single 100-750 ms frame and the editor visibly lagged while a
    // region loaded. The capture is now split across frames: one camera per frame, with the frozen
    // t=1/40 atmosphere snapshot, the isolated snapshot document/settings held between slices, a
    // fresh PushRenderState scope per slice frame, and a partial composite texture that lives until
    // the final camera settles. Visual output matches the synchronous capture exactly.
    private sealed class WorldRenderedExactChunk
    {
        public WorldRoom Room;
        public WorldRuntimeRenderedMemo Memo;
        public int WantedTier;
        public LevelDocument Doc;
        public MainForm Core;
        public IntegratedDevToolsState LiveRuntimeState;
        public IntegratedDevToolsState SnapshotState;
        public bool RestoreDirectRenderedSnapshot;
        public LevelDocument OldDocument;
        public bool OldPreview;
        public EditMode OldMode;
        public WorldRuntimeEncodedBitmapStream Stream;
        public RuntimeAtmosphereLayer Atmosphere;
        public RainWorldRuntimeRenderer Runtime;
        public Veldrid.Texture Composite;
        public bool CompositeOwned;
        public int Tw,Th;
        public float MinX,MinY,CompositeScale;
        public float RuntimePhysicalScale;
        public List<RainWorldRuntimeRenderer.CameraCompositePlacement> Placements;
        public int CameraIndex;
        public int Pass;
        public bool SettledDeferredObjects;
        public int CapturedCount;
        public long TotalStamp;
        public long RuntimeStamp;
        public double RuntimePrepMs,RuntimePrepAtlasMs,RuntimePrepExtraMs,RuntimePrepDecorMs,RuntimeSettingsMs,RuntimeSubmitMs,RuntimeCompositeMs;
    }

    // Advances a chunked capture by exactly one camera. Returns the finished resident card once the
    // composite (or the deferred-object settle pass) is complete, or null while more slices remain;
    // the pump keeps the room queued until then. Throws are converted into the standard failed-capture
    // bookkeeping (4 s cooldown + room.RenderedError) and the chunk is disposed.
    private static ImageGpu WorldContinueRenderedExactChunk(WorldRenderedExactChunk chunk)
    {
        if(chunk==null||chunk.Room==null||chunk.Memo==null){worldRenderedExactChunk=null;return null;}
        WorldRoom room=chunk.Room;WorldRuntimeRenderedMemo memo=chunk.Memo;
        try
        {
            if(chunk.Placements==null||chunk.Placements.Count==0)
                throw new InvalidOperationException("chunked World Rendered capture lost its placement list");
            if(chunk.CameraIndex>=chunk.Placements.Count)return WorldFinishRenderedExactChunk(chunk);
            var core=chunk.Core;
            if(core==null||chunk.Doc==null)throw new InvalidOperationException("chunked capture lost its editor host");

            var placement=chunk.Placements[chunk.CameraIndex];
            int slot=chunk.CameraIndex%RainWorldRuntimeRenderer.WorldStaticCaptureSlotCount;
            SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":cam"+placement.CameraIndex+"slot"+slot);
            // Per-frame isolated scope: the snapshot document swap, DevTools render state and external
            // runtime snapshot are re-established for exactly this frame (the synchronous capture held
            // them for the whole pass) and released before the frame boundary.
            core.Document=chunk.Doc;core.PreviewMode=true;core.CurrentMode=EditMode.Preview;
            using(var captureScope=IntegratedDevToolsRuntime.PushRenderState(chunk.SnapshotState))
            {
                core.ImGuiBeginExternalRuntimeSnapshot(chunk.Stream.Take,unchecked(++worldRuntimeSnapshotRevision));
                try
                {
                    chunk.Runtime.WaitWorldStaticCaptureSlot(slot);
                    chunk.Runtime.UpdateAndRender(core,chunk.Atmosphere,true,true,chunk.RuntimePhysicalScale,true,
                        placement.CameraIndex,slot,chunk.CameraIndex==0);
                    chunk.RuntimePrepMs+=chunk.Runtime.LastPrepareAssetsMs;
                    chunk.RuntimePrepAtlasMs+=chunk.Runtime.LastPrepAtlasMs;
                    chunk.RuntimePrepExtraMs+=chunk.Runtime.LastPrepExtraMs;
                    chunk.RuntimePrepDecorMs+=chunk.Runtime.LastPrepDecorMs;
                    chunk.RuntimeSettingsMs+=chunk.Runtime.LastSettingsReadMs;
                    chunk.RuntimeSubmitMs+=chunk.Runtime.LastSubmitMs;
                    if(chunk.Runtime.LastFrameHadError)throw new InvalidOperationException(chunk.Runtime.LastFrameError);

                    long compositeStamp=System.Diagnostics.Stopwatch.GetTimestamp();
                    SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":composite");
                    bool appended=chunk.Runtime.AppendWorldLayoutComposite(chunk.Composite,placement,chunk.MinX,chunk.MinY,chunk.CompositeScale,chunk.Tw,chunk.Th,slot,chunk.CapturedCount==0);
                    chunk.RuntimeCompositeMs+=RuntimePerformanceLog.ElapsedMs(compositeStamp);
                    if(appended)chunk.CapturedCount++;
                }
                finally
                {
                    try{core.ImGuiEndExternalRuntimeSnapshot();}catch{}
                    if(chunk.RestoreDirectRenderedSnapshot)
                        try{core.ImGuiBeginExternalRuntimeSnapshot(renderedPreviewLevelEncoded,unchecked(++worldRuntimeSnapshotRevision));}catch{}
                }
            }
            try{IntegratedDevToolsRuntime.Sync(chunk.LiveRuntimeState);}catch{}
            try{core.Document=chunk.OldDocument;core.PreviewMode=chunk.OldPreview;core.CurrentMode=chunk.OldMode;}catch{}

            chunk.CameraIndex++;
            if(chunk.CameraIndex>=chunk.Placements.Count)
            {
                if(chunk.Pass==0&&chunk.Runtime.HasDeferredPlacedObjectSnapshotWork)
                {
                    // Same second-pass contract as the synchronous capture: discard the provisional
                    // composite and render every camera again at the exact SAME atmosphere time after
                    // PrepareAssets consumes the deferred atlas queue.
                    chunk.SettledDeferredObjects=true;chunk.Pass=1;chunk.CameraIndex=0;chunk.CapturedCount=0;
                    Veldrid.Texture provisional=chunk.Composite;
                    chunk.Composite=chunk.Runtime.CreateWorldLayoutCompositeTarget(chunk.Tw,chunk.Th);
                    chunk.CompositeOwned=chunk.Composite!=null;
                    if(chunk.Composite==null)throw new InvalidOperationException("Preview Runtime could not allocate settled room composite");
                    try{gd.DisposeWhenIdle(provisional);}catch{try{provisional.Dispose();}catch{}}
                }
                else return WorldFinishRenderedExactChunk(chunk);
            }
        }
        catch(Exception ex)
        {
            WorldDisposeRenderedExactChunk(true,ex);
        }
        return null;
    }

    private static ImageGpu WorldFinishRenderedExactChunk(WorldRenderedExactChunk chunk)
    {
        if(chunk==null)return null;
        WorldRoom room=chunk.Room;WorldRuntimeRenderedMemo memo=chunk.Memo;
        if(chunk.Composite==null||chunk.CapturedCount==0)throw new InvalidOperationException("Preview Runtime produced no camera frame");
        double decodeMs=chunk.Stream?.DecodeMs??0;
        ImageGpu gpu=new ImageGpu
        {
            Texture=chunk.Composite,
            Binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,chunk.Composite),
            W=chunk.Tw,H=chunk.Th
        };
        chunk.CompositeOwned=false;
        SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":upload-exact");
        ImageGpu old=memo.Gpu;memo.Gpu=gpu;memo.QualityTier=chunk.WantedTier;
        // Capture succeeded: clear any earlier failure bookkeeping for the 4 s cooldown.
        memo.LastCaptureFailTicks=0;memo.CaptureFailCount=0;memo.LastCaptureFailReason=string.Empty;
        // Retire the previous tier only after the current draw list is submitted.
        if(old!=null)worldRetiredPreviewGpu.Add(old);
        WorldQueueRuntimeRenderedDiskSave(room,memo,chunk.WantedTier);
        room.RenderedInfo=$"static runtime frame | q{chunk.WantedTier} {gpu.W}x{gpu.H} | {chunk.CapturedCount} camera"+(chunk.CapturedCount==1?string.Empty:"s")+
            $" | {chunk.SnapshotState.Effects.Count} effects | {chunk.SnapshotState.Objects.Count} objects"+
            (string.IsNullOrWhiteSpace(memo.SettingsPath)?" | no settings TXT":" | "+Path.GetFileName(memo.SettingsPath));
        room.RenderedError=string.Empty;
        Log($"WORLD rendered exact timings room={room.Name} cams={chunk.CapturedCount} streamSlots={RainWorldRuntimeRenderer.WorldStaticCaptureSlotCount} objectSettle={(chunk.SettledDeferredObjects?2:1)} renderScale={chunk.RuntimePhysicalScale:0.###} decodeMs={decodeMs:0.00} runtimeMs={RuntimePerformanceLog.ElapsedMs(chunk.RuntimeStamp):0.00} prepMs={chunk.RuntimePrepMs:0.00} prepAtlasMs={chunk.RuntimePrepAtlasMs:0.00} prepExtraMs={chunk.RuntimePrepExtraMs:0.00} prepDecorMs={chunk.RuntimePrepDecorMs:0.00} settingsMs={chunk.RuntimeSettingsMs:0.00} submitMs={chunk.RuntimeSubmitMs:0.00} compositeMs={chunk.RuntimeCompositeMs:0.00} totalMs={RuntimePerformanceLog.ElapsedMs(chunk.TotalStamp):0.00}");
        worldRenderedExactChunk=null;
        try{chunk.Atmosphere?.Dispose();}catch{}
        try{chunk.Stream?.Dispose();}catch{}
        return gpu;
    }

    // Kills an in-flight chunked capture and releases everything it still owns (partial composite,
    // atmosphere, decode stream, isolated runtime scope). Called when the warmup queue drifts, a
    // slice fails, the warmup/mode deactivates, or the resident working set must be released.
    // bookFailure=true additionally books the 4 s failed-capture cooldown so visible frames throttle.
    private static void WorldDisposeRenderedExactChunk(bool bookFailure,Exception failReason=null)
    {
        var chunk=worldRenderedExactChunk;worldRenderedExactChunk=null;
        if(chunk==null)return;
        try
        {
            if(chunk.Core!=null)
            {
                try{chunk.Core.ImGuiEndExternalRuntimeSnapshot();}catch{}
                if(chunk.RestoreDirectRenderedSnapshot)
                    try{chunk.Core.ImGuiBeginExternalRuntimeSnapshot(renderedPreviewLevelEncoded,unchecked(++worldRuntimeSnapshotRevision));}catch{}
                try{IntegratedDevToolsRuntime.Sync(chunk.LiveRuntimeState);}catch{}
                try{chunk.Core.Document=chunk.OldDocument;chunk.Core.PreviewMode=chunk.OldPreview;chunk.Core.CurrentMode=chunk.OldMode;}catch{}
            }
        }
        catch{}
        if(chunk.CompositeOwned&&chunk.Composite!=null)
        {try{gd.DisposeWhenIdle(chunk.Composite);}catch{try{chunk.Composite.Dispose();}catch{}}}
        try{chunk.Atmosphere?.Dispose();}catch{}
        try{chunk.Stream?.Dispose();}catch{}
        if(bookFailure&&chunk.Memo!=null&&failReason!=null)
        {
            string reason=failReason.Message;
            if(chunk.Room!=null)chunk.Room.RenderedError=reason;
            chunk.Memo.LastCaptureFailTicks=Environment.TickCount64;
            chunk.Memo.LastCaptureFailReason=reason;
            chunk.Memo.CaptureFailCount++;
            if(chunk.Memo.Gpu==null&&chunk.Room!=null)chunk.Room.RenderedInfo=string.Empty;
            Log($"WORLD static runtime preview failed {chunk.Room?.Name}: {failReason}");
        }
    }

    private static ImageGpu WorldGetRuntimeRenderedPreview(WorldRoom room,Vector2 displaySize)
    {
        if(room==null)return null;
        room.RenderedError=string.Empty;

        WorldRuntimeRenderedMemo memo=WorldRuntimeRenderedMemoFor(room);
        int wantedTier=WorldRuntimeRenderedResidentTier(room,displaySize);
        // Reliability fix 2026-10-24: same as memo.Gpu check but failing captures retry at most
        // every 4 seconds instead of every frame; render/logs stay dense while the memo recovers.
        long monoNow=Environment.TickCount64;
        if(memo.Gpu==null&&memo.LastCaptureFailTicks!=0&&monoNow-memo.LastCaptureFailTicks<4000)
        {
            room.RenderedError=memo.LastCaptureFailReason;
            string baseKey=WorldRenderedPreviewCacheKey(room);
            ImageGpu best=null;
            for(int q=3;q>=0&&best==null;q--)
                worldPreviewCache.TryGetValue(baseKey+"|q"+q.ToString(CultureInfo.InvariantCulture),out best);
            return best;
        }
        // Perf 2026-10-24 (rodada 4): chunked exact capture. Re-entrant continuation: the visible pump
        // enters this same helper once per frame while a chunked capture is in flight and each entry
        // advances exactly one camera instead of re-running the snapshot/preparation stage. The
        // selected-room HD capture keeps its historical single-frame synchronous behavior.
        if(worldRenderedExactChunk!=null&&worldRenderedExactCaptureGate&&!worldRenderedSelectedHdCaptureMode)
        {
            if(ReferenceEquals(worldRenderedExactChunk.Room,room))
            {
                worldPreviewLoadsThisFrame++;
                return WorldContinueRenderedExactChunk(worldRenderedExactChunk);
            }
            // The warmup queue drifted past this room (pan/rebuild). Abandon its pending resources
            // before any other capture reuses the shared runtime.
            WorldDisposeRenderedExactChunk(false);
            return null;
        }
        // Keep the current card while the viewport is satisfied. If zoom now needs a sharper tier,
        // the visible-room queue will run one exact upgrade and retire the old GPU after submission.
        if(memo.Gpu!=null&&memo.QualityTier>=wantedTier)return memo.Gpu;
        if(memo.Gpu!=null&&!worldRenderedExactCaptureGate)return memo.Gpu;

        // DrawWorldRoomCard is now a pure cache lookup. It must never synchronously decode a room
        // image while ImGui is traversing every visible card; otherwise a fitted region serializes
        // dozens of LevelColor decodes into the same frame. The post-draw warmup gate prepares one
        // card at a time, while the exact gate owns the required DevTools/runtime capture.
        ImageGpu quick=null;
        if(!worldRenderedQuickLoadGate&&!worldRenderedExactCaptureGate)
        {
            string baseKey=WorldRenderedPreviewCacheKey(room);
            int desiredTier=WorldRuntimeRenderedResidentTier(room,displaySize);
            ImageGpu best=null;int bestTier=-1;
            for(int q=3;q>=0;q--)
                if(worldPreviewCache.TryGetValue(baseKey+"|q"+q.ToString(CultureInfo.InvariantCulture),out ImageGpu cached)&&cached!=null)
                {best=cached;bestTier=q;break;}
            if(best!=null&&bestTier<desiredTier&&!worldRenderedQualityUpgradeQueue.Contains(room))
                worldRenderedQualityUpgradeQueue.Add(room);
            return best;
        }

        // When the controlled quick-load gate is open, prefer an authored display thumbnail before
        // source discovery. Numbered encoded camera PNGs remain excluded from this shortcut.
        if(!memo.SourcesLoaded&&!worldRenderedExactCaptureGate)
        {
            quick=WorldGetFastRenderedPreview(room,memo,displaySize);
            if(quick!=null)return quick;
        }

        // Source discovery is memoized per room. Exact warmup intentionally skips the intermediate
        // LevelColor thumbnail and goes straight from source discovery to disk-cache/runtime.
        WorldRuntimeRenderedLoadSources(room,memo);

        // A finished exact first-frame cache always wins. Several cached rooms may materialize in one
        // frame because this is only BMP decode + GPU upload, not a runtime capture.
        if(memo.EncodedSources.Count>0&&!worldRenderedSelectedHdCaptureMode)
        {
            string diskPath=WorldRuntimeRenderedDiskCachePath(room,memo,wantedTier);
            if(!string.IsNullOrWhiteSpace(diskPath)&&File.Exists(diskPath))
            {
                // Hard limit: BOTH cache-hit paths must obey the same per-frame upload budget.
                // Previously this branch silently fell through to the second, unguarded disk
                // upload below. Logs proved 8+ BMP -> GPU uploads despite a limit of four.
                // Leave this room pending until the next frame, without reconstructing the runtime.
                if(worldRenderedDiskCacheLoadsThisFrame>=WorldRenderedDiskUploadsPerFrame)
                    return memo.Gpu??quick;
                ImageGpu disk=WorldTryLoadRuntimeRenderedDiskCache(room,memo,wantedTier);
                if(disk!=null){worldRenderedDiskCacheLoadsThisFrame++;return disk;}
            }
        }

        // A room with no encoded LevelTexture has no DevTools/runtime frame to produce; its authored
        // display PNG is already the final Rendered result. Encoded rooms skip this intermediate path
        // during exact warmup so total load time is not quick-pass + runtime-pass.
        if(memo.EncodedSources.Count==0)
        {
            quick??=WorldGetFastRenderedPreview(room,memo,displaySize);
            return quick;
        }
        if(!worldRenderedExactCaptureGate)quick??=WorldGetFastRenderedPreview(room,memo,displaySize);

        // DrawWorldRoomCard must never start a full runtime capture. Only the controlled exact
        // warmup pump opens this gate, so panning/zooming cannot accidentally turn into a room-render loop.
        if(!worldRenderedExactCaptureGate)return quick;
        if(worldPreviewLoadsThisFrame>=WorldRenderedExactPumpMaxRooms)return quick;
        worldPreviewLoadsThisFrame++;
        // Reliability fix 2026-10-24: remember this attempt so the 4 s failure cooldown can gate
        // the next visible frame when the capture below raises any managed error.
        memo.LastCaptureAttemptTicks=Environment.TickCount64;
        long exactTotalStamp=System.Diagnostics.Stopwatch.GetTimestamp();
        double exactDecodeMs=0,exactRuntimeMs=0,exactCompositeMs=0;
        // Per-stage crash phase markers. SetCrashPhase writes Editor\Logs\editor_session_state.txt
        // synchronously, so if any native stage ever aborts the process again the LAST phase names
        // the exact failing step (doc/settings/stream/atmo/cam/composite/upload).
        SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":doc");

        // DevTools/GPU work remains ordered and authoritative, but multiple rooms can be submitted during
        // one UI frame. Only the lightweight document parse may already be prepared; camera decode is JIT.
        LevelDocument oldDocument=core?.Document;bool oldPreview=core?.PreviewMode??false;EditMode oldMode=core?.CurrentMode??EditMode.Geometry;
        // LoadSettingsTxt() performs IntegratedDevToolsRuntime.Sync(this) as part of a normal live
        // DevTools load. A World-card snapshot is NOT a live load, so preserve the real runtime
        // state before parsing the card settings and restore it immediately afterwards.
        IntegratedDevToolsState liveRuntimeState=IntegratedDevToolsRuntime.State;
        bool restoreDirectRenderedSnapshot=renderedPreviewLevelMode&&renderedPreviewLevelEncoded.Count>0;
        WorldRuntimeEncodedBitmapStream encodedStream=null;
        RuntimeAtmosphereLayer snapshotAtmosphere=null;
        IDisposable runtimeStateScope=null;
        RainWorldRuntimeRenderer cardRuntime=null;
        Veldrid.Texture pendingCompositeTexture=null;
        bool pendingCompositeOwned=false;
        // Perf rodada 4: set when the capture hands its persistent resources to the chunk state
        // machine; the finally below then only restores inter-frame state (the chunk disposes
        // the composite/stream/atmosphere at finalize/cancel).
        bool chunkSurvivesFrames=false;
        try
        {
            if(core==null)throw new InvalidOperationException("editor runtime host unavailable");

            LevelDocument doc=WorldTakeRuntimeSnapshotDocument(room,memo);
            room.GeometryWidth=doc.Width;room.GeometryHeight=doc.Height;
            // Runtime-format rooms can reveal their exact geometry only here. Re-evaluate the tier
            // against the current viewport before creating/replacing the visible working-set texture.
            wantedTier=WorldRuntimeRenderedResidentTier(room,displaySize);
            // This is a fallback for files that appeared between source discovery and snapshot
            // construction, NOT permission to bypass the disk GPU-upload budget.
            ImageGpu exactDisk=worldRenderedSelectedHdCaptureMode||worldRenderedDiskCacheLoadsThisFrame>=WorldRenderedDiskUploadsPerFrame
                ?null:WorldTryLoadRuntimeRenderedDiskCache(room,memo,wantedTier);
            if(exactDisk!=null)
            {
                worldPreviewLoadsThisFrame=Math.Max(0,worldPreviewLoadsThisFrame-1);
                worldRenderedDiskCacheLoadsThisFrame++;return exactDisk;
            }
            // Only a cache miss needs the heavyweight static-card renderer. Persistent exact-cache
            // hits stay image-only and never allocate the World Preview shader/runtime working set.
            WorldEnsureRenderedRuntimeRenderer();
            cardRuntime=worldRenderedRuntimeRenderer;
            if(cardRuntime==null)throw new InvalidOperationException(string.IsNullOrWhiteSpace(worldRenderedRuntimeInitError)?"World rendered-card runtime unavailable":worldRenderedRuntimeInitError);
            // Resolve the room's inherited/template values from the exact snapshot document first,
            // then overlay only the room-local lines from the project-resolved settings source.
            // This mirrors RoomSettings' parent + sparse override model and prevents World cards from
            // replacing omitted inherited values with REX defaults.
            core.Document=doc;core.PreviewMode=true;core.CurrentMode=EditMode.Preview;
            SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":settings");
            var resolvedBase=WorldResolvedDevRoomSettingsFromRuntime(room,doc,memo.SettingsPath,out string resolvedTemplatePath);
            var snapshotState=new IntegratedDevToolsState{Initialized=true};
            if(!string.IsNullOrWhiteSpace(memo.SettingsPath)&&File.Exists(memo.SettingsPath))
            {
                if(!snapshotState.LoadSettingsTxt(memo.SettingsPath,false,resolvedBase))
                    throw new InvalidOperationException("DevTools settings load failed: "+snapshotState.Status);
            }
            else
            {
                snapshotState.Room=resolvedBase;
                snapshotState.ResetRoomSettingsSerializationState();
            }
            Log($"WORLD rendered DevTools parity room={room.Name} timeline={WorldVisualTimeline()} settings={(string.IsNullOrWhiteSpace(memo.SettingsPath)?"<default>":memo.SettingsPath)} template={(string.IsNullOrWhiteSpace(resolvedTemplatePath)?"<ancestor/NONE>":resolvedTemplatePath)} effects={snapshotState.Effects.Count} objects={snapshotState.Objects.Count} sounds={snapshotState.Sounds.Count} triggers={snapshotState.Triggers.Count} palette={snapshotState.Room.Palette} fade={snapshotState.Room.FadePalette} waterPhysics=1");
            // LoadSettingsTxt is authored for the live DevTools frontend and syncs globally. Undo
            // that side effect before the isolated render scope starts, otherwise the last World
            // room captured becomes the active DevTools runtime state for the Level Editor.
            IntegratedDevToolsRuntime.Sync(liveRuntimeState);
            // Static World cards must not replace the live DevTools runtime state just to render a
            // room that entered the viewport. Runtime adapters see this isolated state only while
            // the card is captured; zoom/pan/room loading cannot trigger a real DevTools state swap.
            runtimeStateScope=IntegratedDevToolsRuntime.PushRenderState(snapshotState);

            // Do NOT materialize the entire room's camera PNG set. Keep the current camera plus a
            // two-camera decode lookahead; RainWorldRuntimeRenderer owns/disposes each returned
            // Bitmap immediately after uploading it. This preserves decode overlap without the old
            // full-room RAM spike. Lightweight source/document prep for following rooms continues.
            encodedStream=new WorldRuntimeEncodedBitmapStream(memo.EncodedSources,2);
            SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":stream");
            WorldPrimeNextRuntimePreparation();
            core.ImGuiBeginExternalRuntimeSnapshot(encodedStream.Take,unchecked(++worldRuntimeSnapshotRevision));
            snapshotAtmosphere=new RuntimeAtmosphereLayer();snapshotAtmosphere.Reset();
            snapshotAtmosphere.WaterPhysics=true;
            // Render the exact first Rain World frame. Most rooms are complete after this one pass.
            // A few PlacedObjects (notably PearlReader) discover their exact atlas members only
            // while drawing, because allocating textures inside the active command list is unsafe.
            // If that happened, render once more at the SAME atmosphere time: PrepareAssets consumes
            // the deferred names, but physics/effects do not advance to a different visual moment.
            snapshotAtmosphere.Update((1f/40f)+0.0001f,core,true);
            SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":atmo");

            // Compute the final resident-card scale BEFORE runtime. Previously every camera rendered
            // at full gameplay resolution and was immediately downscaled here. For large multi-camera
            // rooms that means tens of millions of pixels were shaded only to be thrown away.
            var bounds=WorldRuntimeRenderedTierBounds(wantedTier);
            float minX=0f,minY=0f,maxX=Math.Max(1,room.GeometryWidth*20),maxY=Math.Max(1,room.GeometryHeight*20);
            foreach(var src in memo.EncodedSources)
            {
                minX=Math.Min(minX,src.TopLeft.X);minY=Math.Min(minY,src.TopLeft.Y);
                maxX=Math.Max(maxX,src.TopLeft.X+Math.Max(1,src.Width));
                maxY=Math.Max(maxY,src.TopLeft.Y+Math.Max(1,src.Height));
            }
            float fullW=Math.Max(1f,maxX-minX),fullH=Math.Max(1f,maxY-minY);
            float compositeScale=Math.Min(1f,Math.Min(Math.Max(1,bounds.Width)/fullW,Math.Max(1,bounds.Height)/fullH));
            // Perf 2026-10-24: supersampling removed (was 1.15). Rendered cards stay at the fixed
            // tier q1 and the measured slowdown is CPU-side prepare/simulate work, so the extra 15%
            // physical fill-rate was pure overhead on 2..14-camera rooms.
            float runtimePhysicalScale=worldRenderedSelectedHdCaptureMode?1f:Math.Clamp(compositeScale,0.12f,1f);
            int tw=Math.Max(1,(int)MathF.Ceiling(fullW*compositeScale)),th=Math.Max(1,(int)MathF.Ceiling(fullH*compositeScale));

            long runtimeStamp=System.Diagnostics.Stopwatch.GetTimestamp();
            double runtimePrepMs=0,runtimePrepAtlasMs=0,runtimePrepExtraMs=0,runtimePrepDecorMs=0,runtimeSettingsMs=0,runtimeSubmitMs=0;
            // Assembly-CSharp RoomCamera does not keep every authored camera's framebuffer stack alive.
            // It streams the current/queued LevelTexture through one persistent room runtime. Mirror that
            // for World cards with two scratch CameraTargets: render one camera, append it immediately to
            // the final room texture, and reuse that slot only after its fence signals.
            var placements=memo.EncodedSources
                .OrderBy(src=>src.CameraIndex)
                .Select(src=>new RainWorldRuntimeRenderer.CameraCompositePlacement(
                    src.CameraIndex,src.TopLeft.X,src.TopLeft.Y,Math.Max(1,src.Width),Math.Max(1,src.Height))).ToList();
            Veldrid.Texture compositeTexture=cardRuntime.CreateWorldLayoutCompositeTarget(tw,th);
            pendingCompositeTexture=compositeTexture;pendingCompositeOwned=compositeTexture!=null;
            if(compositeTexture==null)throw new InvalidOperationException("Preview Runtime could not allocate room composite");
            int capturedCount=0;
            bool settledDeferredObjects=false;
            int pass=0;
            // Perf 2026-10-24 (rodada 4): chunked handoff. Everything above (snapshot document,
            // isolated DevTools settings, t=1/40 atmosphere, JIT decode stream, composite target and
            // camera placements) is prepared; the DevTools/GPU capture itself is stateful on the UI
            // thread, so the pump slices it camera by camera across frames instead of blocking one
            // frame for 100-750 ms. The selected-room HD capture keeps the synchronous loop below.
            if(!worldRenderedSelectedHdCaptureMode&&!renderedPreviewLevelMode)
            {
                if(worldRenderedExactChunk!=null&&!ReferenceEquals(worldRenderedExactChunk.Room,room))
                    WorldDisposeRenderedExactChunk(false);
                worldRenderedExactChunk=new WorldRenderedExactChunk
                {
                    Room=room,Memo=memo,WantedTier=wantedTier,Doc=doc,Core=core,
                    LiveRuntimeState=liveRuntimeState,SnapshotState=snapshotState,
                    RestoreDirectRenderedSnapshot=restoreDirectRenderedSnapshot,
                    OldDocument=oldDocument,OldPreview=oldPreview,OldMode=oldMode,
                    Stream=encodedStream,Atmosphere=snapshotAtmosphere,
                    Runtime=cardRuntime,Composite=pendingCompositeTexture,CompositeOwned=pendingCompositeOwned,
                    Tw=tw,Th=th,MinX=minX,MinY=minY,CompositeScale=compositeScale,
                    RuntimePhysicalScale=runtimePhysicalScale,Placements=placements,
                    CameraIndex=0,Pass=0,SettledDeferredObjects=false,CapturedCount=0,
                    TotalStamp=exactTotalStamp,RuntimeStamp=System.Diagnostics.Stopwatch.GetTimestamp(),
                    RuntimePrepMs=runtimePrepMs,RuntimePrepAtlasMs=runtimePrepAtlasMs,
                    RuntimePrepExtraMs=runtimePrepExtraMs,RuntimePrepDecorMs=runtimePrepDecorMs,
                    RuntimeSettingsMs=runtimeSettingsMs,RuntimeSubmitMs=runtimeSubmitMs,RuntimeCompositeMs=exactCompositeMs
                };
                chunkSurvivesFrames=true;
                return null;
            }
            while(true)
            {
                // If pass 0 discovered an atlas dependency that cannot be allocated inside the active
                // command list (PearlReader etc.), discard that provisional composite and rebuild every
                // camera at the exact SAME atmosphere time after PrepareAssets consumes the queue.
                if(pass>0)
                {
                    Veldrid.Texture provisional=compositeTexture;
                    compositeTexture=cardRuntime.CreateWorldLayoutCompositeTarget(tw,th);
                    pendingCompositeTexture=compositeTexture;pendingCompositeOwned=compositeTexture!=null;
                    if(compositeTexture==null)throw new InvalidOperationException("Preview Runtime could not allocate settled room composite");
                    try{gd.DisposeWhenIdle(provisional);}catch{try{provisional.Dispose();}catch{}}
                    capturedCount=0;
                }

                bool firstCameraInPass=true;
                for(int i=0;i<placements.Count;i++)
                {
                    var placement=placements[i];
                    int slot=i%RainWorldRuntimeRenderer.WorldStaticCaptureSlotCount;
                    SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":cam"+placement.CameraIndex+"slot"+slot);
                    cardRuntime.WaitWorldStaticCaptureSlot(slot);
                    cardRuntime.UpdateAndRender(core,snapshotAtmosphere,true,true,runtimePhysicalScale,true,
                        placement.CameraIndex,slot,firstCameraInPass);
                    runtimePrepMs+=cardRuntime.LastPrepareAssetsMs;
                    runtimePrepAtlasMs+=cardRuntime.LastPrepAtlasMs;
                    runtimePrepExtraMs+=cardRuntime.LastPrepExtraMs;
                    runtimePrepDecorMs+=cardRuntime.LastPrepDecorMs;
                    runtimeSettingsMs+=cardRuntime.LastSettingsReadMs;
                    runtimeSubmitMs+=cardRuntime.LastSubmitMs;
                    if(cardRuntime.LastFrameHadError)throw new InvalidOperationException(cardRuntime.LastFrameError);

                    long compositeStamp=System.Diagnostics.Stopwatch.GetTimestamp();
                    SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":composite");
                    bool appended=cardRuntime.AppendWorldLayoutComposite(compositeTexture,placement,minX,minY,compositeScale,tw,th,slot,capturedCount==0);
                    exactCompositeMs+=RuntimePerformanceLog.ElapsedMs(compositeStamp);
                    if(appended)capturedCount++;
                    firstCameraInPass=false;
                }

                if(pass==0&&cardRuntime.HasDeferredPlacedObjectSnapshotWork)
                {
                    settledDeferredObjects=true;pass++;continue;
                }
                break;
            }
            exactRuntimeMs=RuntimePerformanceLog.ElapsedMs(runtimeStamp);
            exactDecodeMs=encodedStream?.DecodeMs??0;
            if(compositeTexture==null||capturedCount==0)throw new InvalidOperationException("Preview Runtime produced no camera frame");
            ImageGpu gpu=new ImageGpu
            {
                Texture=compositeTexture,
                Binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,compositeTexture),
                W=tw,H=th
            };
            pendingCompositeOwned=false;pendingCompositeTexture=null;
            SetCrashPhase("WorldDraw:RenderedCard:"+(room.Name??"unknown")+":upload-exact");
            ImageGpu old=memo.Gpu;memo.Gpu=gpu;memo.QualityTier=wantedTier;
            // Capture succeeded: clear any earlier failure bookkeeping for the 4 s cooldown.
            memo.LastCaptureFailTicks=0;memo.CaptureFailCount=0;memo.LastCaptureFailReason=string.Empty;
            // Retire the previous tier only after the current draw list is submitted.
            if(old!=null)worldRetiredPreviewGpu.Add(old);
            if(!worldRenderedSelectedHdCaptureMode)WorldQueueRuntimeRenderedDiskSave(room,memo,wantedTier);
            room.RenderedInfo=$"static runtime frame | q{wantedTier} {gpu.W}x{gpu.H} | {capturedCount} camera"+(capturedCount==1?string.Empty:"s")+
                $" | {snapshotState.Effects.Count} effects | {snapshotState.Objects.Count} objects"+
                (string.IsNullOrWhiteSpace(memo.SettingsPath)?" | no settings TXT":" | "+Path.GetFileName(memo.SettingsPath));
            room.RenderedError=string.Empty;
            Log($"WORLD rendered exact timings room={room.Name} cams={capturedCount} streamSlots={RainWorldRuntimeRenderer.WorldStaticCaptureSlotCount} objectSettle={(settledDeferredObjects?2:1)} renderScale={runtimePhysicalScale:0.###} decodeMs={exactDecodeMs:0.00} runtimeMs={exactRuntimeMs:0.00} prepMs={runtimePrepMs:0.00} prepAtlasMs={runtimePrepAtlasMs:0.00} prepExtraMs={runtimePrepExtraMs:0.00} prepDecorMs={runtimePrepDecorMs:0.00} settingsMs={runtimeSettingsMs:0.00} submitMs={runtimeSubmitMs:0.00} compositeMs={exactCompositeMs:0.00} totalMs={RuntimePerformanceLog.ElapsedMs(exactTotalStamp):0.00}");
            return gpu;
        }
        catch(Exception ex)
        {
            room.RenderedError=ex.Message;
            // Reliability fix 2026-10-24: book the failure so visible frames throttle instead of
            // rerunning the whole DevTools/runtime capture per frame.
            memo.LastCaptureFailTicks=Environment.TickCount64;
            memo.LastCaptureFailReason=ex.Message;
            memo.CaptureFailCount++;
            if(memo.Gpu==null&&quick==null)room.RenderedInfo=string.Empty;
            Log($"WORLD static runtime preview failed {room.Name}: {ex}");return memo.Gpu??quick;
        }
        finally
        {
            if(chunkSurvivesFrames)
            {
                // The chunk owns the snapshot doc/state, atmosphere, decode stream and the partial
                // composite; it re-establishes the isolated render scope on every slice frame and
                // disposes all of that at finalize or cancel. Between frames only the standard
                // inter-frame restoration runs, so UI consumers never observe the card's snapshot.
                try{core?.ImGuiEndExternalRuntimeSnapshot();}catch{}
                try{runtimeStateScope?.Dispose();}catch{}
                try{IntegratedDevToolsRuntime.Sync(liveRuntimeState);}catch{}
                if(core!=null)
                {
                    core.Document=oldDocument;core.PreviewMode=oldPreview;core.CurrentMode=oldMode;
                    if(restoreDirectRenderedSnapshot)
                        try{core.ImGuiBeginExternalRuntimeSnapshot(renderedPreviewLevelEncoded,unchecked(++worldRuntimeSnapshotRevision));}catch{}
                }
            }
            else
            {
                try{core?.ImGuiEndExternalRuntimeSnapshot();}catch{}
                try{runtimeStateScope?.Dispose();}catch{}
                // Defensive restore: no static World capture may escape with its snapshot as the global
                // DevTools runtime, even if a future helper calls Sync() while the capture is running.
                try{IntegratedDevToolsRuntime.Sync(liveRuntimeState);}catch{}
                if(core!=null)
                {
                    core.Document=oldDocument;core.PreviewMode=oldPreview;core.CurrentMode=oldMode;
                    // A World card temporarily borrows the same external-snapshot bridge used by the
                    // direct rendered Level preview. Put that bridge back afterwards so returning to the
                    // Level tab does not leave the direct preview detached/stale.
                    if(restoreDirectRenderedSnapshot)
                        try{core.ImGuiBeginExternalRuntimeSnapshot(renderedPreviewLevelEncoded,unchecked(++worldRuntimeSnapshotRevision));}catch{}
                }
                try{snapshotAtmosphere?.Dispose();}catch{}
                try{encodedStream?.Dispose();}catch{}
                if(pendingCompositeOwned&&pendingCompositeTexture!=null)
                {
                    try{gd?.DisposeWhenIdle(pendingCompositeTexture);}catch{try{pendingCompositeTexture.Dispose();}catch{}}
                }
            }
        }
    }

    private static bool WorldTryParseFloat(string text,out float value)
        => float.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value);

    private static List<Vector2> WorldReadRenderedCameraPixels(string roomTxt)
    {
        var result=new List<Vector2>();
        if(string.IsNullOrWhiteSpace(roomTxt)||!File.Exists(roomTxt))return result;
        try
        {
            // Camera coordinates live in the tiny header (authoring line 6 / runtime line 3).
            // Never read the packed runtime geometry tail just to locate camera images.
            var head=new List<string>(7);
            using(var reader=new StreamReader(roomTxt,Encoding.UTF8,true,16384))
                for(int i=0;i<7&&!reader.EndOfStream;i++)head.Add(reader.ReadLine()??string.Empty);
            string[] lines=head.ToArray();
            string first=lines.Length>0?(lines[0]??string.Empty).TrimStart():string.Empty;

            if(first.StartsWith("[",StringComparison.Ordinal))
            {
                // authoring/source format: line 6 stores #cameras: [point(px, py), ...].
                string cameraLine=lines.Length>6?lines[6]:string.Empty;
                int qi=cameraLine.IndexOf("#quads",StringComparison.OrdinalIgnoreCase);
                if(qi>=0)cameraLine=cameraLine[..qi];
                foreach(Match m in Regex.Matches(cameraLine,@"point\(\s*([-+0-9.eE]+)\s*,\s*([-+0-9.eE]+)\s*\)",RegexOptions.IgnoreCase))
                {
                    if(WorldTryParseFloat(m.Groups[1].Value,out float x)&&WorldTryParseFloat(m.Groups[2].Value,out float y))
                        result.Add(new Vector2(x,y));
                }
            }
            else if(lines.Length>3)
            {
                // Rain World runtime format: Room.LoadFromDataString reads lines[3] as rawX,rawY.
                // Runtime camera Y is H*20 - 800 - rawY, therefore rawY is exactly the camera
                // image's top-left Y in full-room image space (same authoring convention).
                foreach(string token in (lines[3]??string.Empty).Split('|'))
                {
                    string[] xy=token.Split(',');
                    if(xy.Length<2)continue;
                    if(WorldTryParseFloat(xy[0].Trim(),out float x)&&WorldTryParseFloat(xy[1].Trim(),out float y))
                        result.Add(new Vector2(x,y));
                }
            }
        }
        catch(Exception ex){Log("WORLD rendered camera parse failed: "+ex.Message);}
        return result;
    }

    private static bool WorldTryReadBitmapSize(string path,out int width,out int height)
    {
        width=height=0;
        try
        {
            // Numbered Rain World camera files are PNGs. Their IHDR stores dimensions in the first
            // 24 bytes, so source discovery does not need to instantiate a GDI+ decoder per camera.
            using(FileStream fs=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                byte[] h=new byte[24];int n=fs.Read(h,0,h.Length);
                if(n==24&&h[0]==137&&h[1]==80&&h[2]==78&&h[3]==71&&h[4]==13&&h[5]==10&&h[6]==26&&h[7]==10
                   &&h[12]==73&&h[13]==72&&h[14]==68&&h[15]==82)
                {
                    width=(h[16]<<24)|(h[17]<<16)|(h[18]<<8)|h[19];
                    height=(h[20]<<24)|(h[21]<<16)|(h[22]<<8)|h[23];
                    if(width>0&&height>0)return true;
                }
            }
            // Reliability fix 2026-10-24: the GDI+ Image.FromFile fallback is only opened for files
            // that LOOK like a real image container. Unknown payloads (a torn save, a webp/gif
            // renamed .png, garbage) previously went straight into GDI+ and could abort the
            // process natively. Non-container files now report "no size" and callers degrade.
            using var probe=File.OpenRead(path);
            var probeHead=new byte[16];int probeN=probe.Read(probeHead,0,probeHead.Length);
            bool jpegLike=probeN>=3&&probeHead[0]==0xFF&&probeHead[1]==0xD8&&probeHead[2]==0xFF;
            if(!jpegLike)return false;
            using var img=Image.FromFile(path);
            width=img.Width;height=img.Height;
            return width>0&&height>0;
        }
        catch{return false;}
    }

    private static Dictionary<string,List<(int Sequence,string Path)>> WorldRenderedIndexDirectory(string dir)
    {
        if(string.IsNullOrWhiteSpace(dir))return null;
        try{dir=Path.GetFullPath(dir);}catch{return null;}
        int indexGeneration;
        lock(worldRenderedDirectoryIndexGate)
        {
            if(worldRenderedDirectoryIndex.TryGetValue(dir,out var cached))return cached;
            indexGeneration=worldRenderedDirectoryIndexGeneration;
        }

        var index=new Dictionary<string,List<(int Sequence,string Path)>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach(string path in Directory.EnumerateFiles(dir,"*.png",SearchOption.TopDirectoryOnly))
            {
                string stem=Path.GetFileNameWithoutExtension(path)??string.Empty;
                Match m=Regex.Match(stem,@"^(?<room>.+)_(?<seq>\d+)$",RegexOptions.CultureInvariant);
                if(!m.Success||!int.TryParse(m.Groups["seq"].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int seq)||seq<1)continue;
                string roomName=m.Groups["room"].Value;
                if(!index.TryGetValue(roomName,out var list))index[roomName]=list=new List<(int Sequence,string Path)>();
                list.Add((seq,path));
            }
            foreach(var list in index.Values)list.Sort((a,b)=>a.Sequence.CompareTo(b.Sequence));
        }
        catch(Exception ex){Log($"WORLD rendered directory index failed {dir}: {ex.Message}");}
        lock(worldRenderedDirectoryIndexGate)
        {
            if(worldRenderedDirectoryIndex.TryGetValue(dir,out var existing))return existing;
            // A room render/reload may have invalidated the directory index while this background
            // enumeration was running. Never repopulate the shared cache with that stale generation.
            if(indexGeneration==worldRenderedDirectoryIndexGeneration)worldRenderedDirectoryIndex[dir]=index;
        }
        return index;
    }

    private static List<WorldRenderedSource> WorldFindRenderedSources(WorldRoom room)
    {
        var result=new List<WorldRenderedSource>();
        if(room==null||string.IsNullOrWhiteSpace(room.Name))return result;

        // The card PreviewPath is allowed to prefer *_thumb.png / *_preview.png. The special
        // Level Editor rendered-preview command must NOT inherit that preference: numbered
        // <ROOM>_<camera>.png files are the encoded LevelTexture authority and may exist beside a
        // thumbnail even when PreviewPath points at the thumbnail. Probe likely room directories
        // directly and use the first directory that contains a numbered camera set.
        var dirs=new List<string>();var seenDirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddDir(string d)
        {
            try
            {
                if(string.IsNullOrWhiteSpace(d))return;d=Path.GetFullPath(d);
                if(Directory.Exists(d)&&seenDirs.Add(d))dirs.Add(d);
            }
            catch{}
        }
        if(!string.IsNullOrWhiteSpace(room.PreviewPath))AddDir(Path.GetDirectoryName(room.PreviewPath));
        if(!string.IsNullOrWhiteSpace(room.RoomTxtPath))AddDir(Path.GetDirectoryName(room.RoomTxtPath));
        if(currentProject!=null)
        {
            AddDir(currentProject.RoomFolder);
            try{AddDir(ProjectWorkingFolder(currentProject));}catch{}
        }
        if(!string.IsNullOrWhiteSpace(worldManualRoomDataRoot))AddDir(worldManualRoomDataRoot);
        if(!string.IsNullOrWhiteSpace(worldFilePath))
        {
            try{foreach(string d in WorldRoomDirectories(worldFilePath,string.IsNullOrWhiteSpace(worldRegion)?NormalizeRegionFromRoom(room.Name):worldRegion))AddDir(d);}catch{}
        }

        List<(int Sequence,string Path)> files=null;
        foreach(string dir in dirs)
        {
            var index=WorldRenderedIndexDirectory(dir);
            if(index!=null&&index.TryGetValue(room.Name,out var found)&&found.Count>0)
            {
                // Copy the tiny list so callers remain free to sort/use it without mutating the
                // shared directory index.
                files=new List<(int Sequence,string Path)>(found);
                break;
            }
        }

        var cameraPositions=WorldReadRenderedCameraPixels(room.RoomTxtPath);
        if(files!=null&&files.Count>0)
        {
            files.Sort((a,b)=>a.Sequence.CompareTo(b.Sequence));
            float fallbackX=20f;
            foreach(var file in files)
            {
                if(!WorldTryReadBitmapSize(file.Path,out int w,out int h))continue;
                int cameraIndex=Math.Max(0,file.Sequence-1);
                Vector2 pos=cameraIndex<cameraPositions.Count?cameraPositions[cameraIndex]:new Vector2(fallbackX,20f);
                result.Add(new WorldRenderedSource
                {
                    CameraIndex=cameraIndex,Sequence=file.Sequence,Path=file.Path,TopLeft=pos,
                    Width=w,Height=h,EncodedLevelTexture=true
                });
                fallbackX=Math.Max(fallbackX,pos.X+w);
            }
            return result;
        }

        // No numbered render exists: keep ordinary World-card behavior for explicit thumbnail,
        // preview or legacy bare PNG. These are display images only and never treated as encoded
        // LevelTexture by the Level Editor fallback.
        string primary=room.PreviewPath;
        if(string.IsNullOrWhiteSpace(primary)||!File.Exists(primary))
        {
            try
            {
                if(!string.IsNullOrWhiteSpace(worldFilePath))
                    primary=WorldFindRoomAsset(dirs,WorldAssetRoots(worldFilePath),room.Name,true);
            }
            catch{}
        }
        if(string.IsNullOrWhiteSpace(primary)||!File.Exists(primary))return result;
        primary=Path.GetFullPath(primary);
        if(WorldTryReadBitmapSize(primary,out int pw,out int ph))
            result.Add(new WorldRenderedSource{CameraIndex=0,Sequence=1,Path=primary,TopLeft=Vector2.Zero,Width=pw,Height=ph,EncodedLevelTexture=false});
        return result;
    }

    private static string WorldRenderedPreviewCacheKey(WorldRoom room)
        => "rendered-levelcolor|"+(room?.Name??string.Empty)+"|"+(room?.PreviewPath??string.Empty)+"|"+(room?.RoomTxtPath??string.Empty);

    private static Bitmap WorldLoadBitmap32(string path)
    {
        // Long-lived callers (notably direct Rendered Preview) must not keep the source PNG locked.
        // Materialize an owned 32bpp bitmap and release the file-backed decoder immediately.
        using var src=new Bitmap(path);
        return src.Clone(new Rectangle(0,0,src.Width,src.Height),PixelFormat.Format32bppArgb);
    }

    // Reliability fix 2026-10-24, shared by every World card decode path (camera stream, quick
    // thumbnails, inspector HD, disk cache): validate the encoded file before GDI+ (native) is
    // touched. GDI+ AccessViolations are fatal to the process with NO managed exception, which is
    // exactly the reported "a specific room kills the editor instantly with no log" signature.
    // Rejected data returns false + reason and the callers continue with placeholders/errors.
    internal static bool WorldLoadBitmap32TransientGuarded(string path,out string reason,out Bitmap bitmap)
    {
        bitmap=RexImageGuard.TryLoadBitmap32(path,false,out reason);
        if(bitmap==null)return false;
        // WorldLoadBitmap32Transient contract: the caller owns this bitmap until the capture ends.
        return true;
    }

    private static Bitmap WorldLoadBitmap32Transient(string path)
    {
        // Static World-card capture owns this bitmap only until the single runtime frame completes.
        // In that short synchronous path an already-32bpp decoder can be used directly, avoiding a
        // second full-camera clone. The caller disposes it before returning to the UI.
        var src=new Bitmap(path);
        if(src.PixelFormat==PixelFormat.Format32bppArgb)return src;
        try{return src.Clone(new Rectangle(0,0,src.Width,src.Height),PixelFormat.Format32bppArgb);}
        finally{src.Dispose();}
    }

    private static Bitmap WorldBuildDirectRenderedThumbnail(WorldRenderedSource source,int maxWidth,int maxHeight)
    {
        // Reliability fix 2026-10-24: display-only PNG is also validated before GDI+.
        if(!WorldLoadBitmap32TransientGuarded(source.Path,out string directWhy,out Bitmap src))
        {
            Log($"WORLD display thumbnail safe-decode rejected {source.Path}: {directWhy}");
            var placeholder=new Bitmap(Math.Max(1,maxWidth),Math.Max(1,maxHeight),PixelFormat.Format32bppArgb);
            using(var ph=Graphics.FromImage(placeholder))
            {
                ph.Clear(Color.FromArgb(80,255,120,120));
                ph.DrawLine(new Pen(Color.Red,3),0,0,placeholder.Width-1,placeholder.Height-1);
                ph.DrawLine(new Pen(Color.Red,3),placeholder.Width-1,0,0,placeholder.Height-1);
            }
            return placeholder;
        }
        float sc=Math.Min(1f,Math.Min(Math.Max(1,maxWidth)/(float)Math.Max(1,src.Width),Math.Max(1,maxHeight)/(float)Math.Max(1,src.Height)));
        int w=Math.Max(1,(int)MathF.Round(src.Width*sc)),h=Math.Max(1,(int)MathF.Round(src.Height*sc));
        var thumb=new Bitmap(w,h,PixelFormat.Format32bppArgb);
        try{
        using(Graphics g=Graphics.FromImage(thumb))
        {
            g.Clear(Color.Transparent);g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.DrawImage(src,new Rectangle(0,0,w,h),0,0,src.Width,src.Height,GraphicsUnit.Pixel);
        }
        return thumb;}
        finally{src.Dispose();}
    }

    private static Bitmap WorldBuildEncodedRenderedThumbnail(WorldRoom room,List<WorldRenderedSource> sources,int maxWidth,int maxHeight,out string info,out string error)
    {
        info=string.Empty;error=string.Empty;
        float minX=0f,minY=0f;
        float maxX=Math.Max(1,room.GeometryWidth*20),maxY=Math.Max(1,room.GeometryHeight*20);
        foreach(var s in sources)
        {
            minX=Math.Min(minX,s.TopLeft.X);minY=Math.Min(minY,s.TopLeft.Y);
            maxX=Math.Max(maxX,s.TopLeft.X+s.Width);maxY=Math.Max(maxY,s.TopLeft.Y+s.Height);
        }
        float fullW=Math.Max(1f,maxX-minX),fullH=Math.Max(1f,maxY-minY);
        float scale=Math.Min(1f,Math.Min(Math.Max(1,maxWidth)/fullW,Math.Max(1,maxHeight)/fullH));
        int tw=Math.Max(1,(int)MathF.Ceiling(fullW*scale)),th=Math.Max(1,(int)MathF.Ceiling(fullH*scale));
        var thumb=new Bitmap(tw,th,PixelFormat.Format32bppArgb);
        var paletteInfos=new List<string>();
        var invalidCameras=new List<int>();
        int decoded=0;
        try
        {
            using Graphics g=Graphics.FromImage(thumb);
            g.Clear(Color.Transparent);g.CompositingMode=CompositingMode.SourceOver;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            foreach(var s in sources)
            {
                // Reliability fix 2026-10-24: per-camera guard. An invalid camera is drawn as a
                // visible "camera X" placeholder instead of reaching native GDI+ decoding and
                // aborting the process. Other cameras (and the card itself) keep working.
                int x=(int)MathF.Round((s.TopLeft.X-minX)*scale),y=(int)MathF.Round((s.TopLeft.Y-minY)*scale);
                int w=Math.Max(1,(int)MathF.Round(s.Width*scale)),h=Math.Max(1,(int)MathF.Round(s.Height*scale));
                if(!WorldLoadBitmap32TransientGuarded(s.Path,out string cameraGuardWhy,out Bitmap guardedDisplay))
                {
                    Log($"WORLD quick card camera safe-decode rejected {room.Name} cam{s.CameraIndex}: {cameraGuardWhy}");
                    var placeholder=new Bitmap(w,h,PixelFormat.Format32bppArgb);
                    try
                    {
                        using(var ph=Graphics.FromImage(placeholder))
                        {
                            ph.Clear(Color.FromArgb(80,255,120,120));
                            ph.DrawLine(new Pen(Color.Red,3),0,0,placeholder.Width-1,placeholder.Height-1);
                            ph.DrawLine(new Pen(Color.Red,3),placeholder.Width-1,0,0,placeholder.Height-1);
                        }
                        g.DrawImage(placeholder,new Rectangle(x,y,w,h),0,0,placeholder.Width,placeholder.Height,GraphicsUnit.Pixel);
                    }
                    finally{placeholder.Dispose();}
                    invalidCameras.Add(s.CameraIndex);
                    error=$"Camera(s) {string.Join(",",invalidCameras)} file invalid/skipped: {cameraGuardWhy}";
                    continue;
                }
                Bitmap display=guardedDisplay;
                if(s.EncodedLevelTexture&&core!=null)
                {
                    Bitmap input=display;
                    try
                    {
                        display=core.ImGuiApplyRainWorldLevelColor(input,room.Name,room.RoomTxtPath,s.CameraIndex,out string paletteInfo);
                        if(!string.IsNullOrWhiteSpace(paletteInfo))paletteInfos.Add(paletteInfo);
                        if(paletteInfo.StartsWith("Rain World LevelColor",StringComparison.OrdinalIgnoreCase))decoded++;
                    }
                    catch
                    {
                        // The bridge owns/disposes its input only after a successful conversion.
                        // If it throws before that point, keep ownership local and avoid leaking GDI handles.
                        try{input.Dispose();}catch{}
                        throw;
                    }
                }
                try
                {
                    g.DrawImage(display,new Rectangle(x,y,w,h),0,0,display.Width,display.Height,GraphicsUnit.Pixel);
                }
                finally{display?.Dispose();}
            }
        }
        catch
        {
            thumb.Dispose();throw;
        }

        string palette=paletteInfos.FirstOrDefault(p=>p.StartsWith("Rain World LevelColor",StringComparison.OrdinalIgnoreCase))
            ??paletteInfos.FirstOrDefault()??string.Empty;
        info=$"{sources.Count} existing camera PNG"+(sources.Count==1?string.Empty:"s")+$" | LevelColor {decoded}/{sources.Count}";
        if(!string.IsNullOrWhiteSpace(palette))info+=" | "+palette;
        if(decoded<sources.Count||invalidCameras.Count>0)
        {
            string why=paletteInfos.FirstOrDefault(p=>!p.StartsWith("Rain World LevelColor",StringComparison.OrdinalIgnoreCase))??"palette decode unavailable";
            string colorizeNote=$"Some encoded cameras could not be colorized: {why}";
            error=error.Length>0?error+" | "+colorizeNote:colorizeNote;
        }
        return thumb;
    }

    private static ImageGpu WorldGetRenderedPreview(WorldRoom room,Vector2 displaySize)
    {
        if(room==null)return null;
        room.RenderedError=string.Empty;
        string baseKey=WorldRenderedPreviewCacheKey(room);
        // Hot path first: once a preview is cached, pan/zoom must not even touch the filesystem.
        // The REX's own edits invalidate these keys explicitly; manual external changes use R reload.
        ImageGpu fallback=null;
        for(int q=3;q>=0&&fallback==null;q--)
            worldPreviewCache.TryGetValue(baseKey+"|q"+q.ToString(CultureInfo.InvariantCulture),out fallback);
        if(fallback!=null)return fallback;
        if(string.IsNullOrWhiteSpace(room.PreviewPath)||!File.Exists(room.PreviewPath))
        {
            room.RenderedInfo=string.Empty;room.RenderedError="existing rendered PNG not found";return null;
        }

        // Existing display/LevelColor PNGs follow the same resident-LOD rule as runtime snapshots:
        // decode once at enough resolution for this room's maximum World Editor zoom.
        int tier=WorldRuntimeRenderedResidentTier(room,displaySize);
        var bounds=WorldRuntimeRenderedTierBounds(tier);
        string key=baseKey+"|q"+tier.ToString(CultureInfo.InvariantCulture);
        // Keep the same lazy budget as the pre-0.3.345 World Editor: one room image is decoded per
        // UI frame. There is no background renderer/queue and no file is generated.
        if(worldPreviewLoadsThisFrame>=1)return fallback;
        List<WorldRenderedSource> sources=WorldFindRenderedSources(room);
        if(sources.Count==0)
        {
            room.RenderedInfo=string.Empty;room.RenderedError="existing rendered PNG could not be opened";return fallback;
        }
        worldPreviewLoadsThisFrame++;
        try
        {
            Bitmap thumb;
            if(sources.Count==1&&!sources[0].EncodedLevelTexture)
            {
                thumb=WorldBuildDirectRenderedThumbnail(sources[0],bounds.Width,bounds.Height);
                room.RenderedInfo="existing display PNG";room.RenderedError=string.Empty;
            }
            else
            {
                thumb=WorldBuildEncodedRenderedThumbnail(room,sources,bounds.Width,bounds.Height,out string info,out string error);
                room.RenderedInfo=info;room.RenderedError=error;
            }
            using(thumb)
            {
                var gpu=UploadBitmapPersistent(thumb);worldPreviewCache[key]=gpu;return gpu;
            }
        }
        catch(Exception ex)
        {
            room.RenderedInfo=string.Empty;room.RenderedError=ex.Message;
            Log($"WORLD existing rendered preview failed {room.Name}: {ex}");return null;
        }
    }
}
