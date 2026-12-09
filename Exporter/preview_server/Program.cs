using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Drizzle.Lingo.Runtime;
using Drizzle.Logic;
using Drizzle.Logic.Rendering;
using Drizzle.Ported;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Bmp;

internal sealed record PreviewRequest(
    int Revision,
    int SelectedCamera,
    int CameraCount,
    string TxtPath,
    string OutDir,
    string RoomKey,
    HashSet<int> TargetCameras,
    string DirtyStage,
    int MinX,
    int MinY,
    int MaxX,
    int MaxY,
    int EffectIndex);

internal sealed class CameraStageCache
{
    public int Revision;
    public LingoRuntime? AfterLayers;
    public LingoRuntime? AfterPreProps;
    public LingoRuntime? AfterEffects;
    public LingoRuntime? AfterPostProps;
    public LingoRuntime? AfterLightStart;
    // Full Light result, captured immediately before Finalize. Layers/Props edits can
    // replay the unchanged Light delta without executing renderLight again.
    public LingoRuntime? AfterLight;
    public LingoImage? FinalColored;
    // Effects gets a single stage-INTERNAL checkpoint immediately before
    // the selected effect. Once built, the old four pipeline checkpoints are released.
    public LingoRuntime? EffectsPrefix;
    public int EffectsPrefixIndex = -1;
    // Some translated props (notably rope-style props) keep transient indexing state that is
    // not safe to graft onto an old post-Layers runtime. Once that incompatibility is observed,
    // keep this camera on the correctness-first full path for later prop edits.
    public bool PropsIncrementalUnsafe;
    // Some Effects renderers keep stage-global/transient state and cannot be safely sliced into
    // the spatial fast path. Remember only the failing effect indices so unrelated effects in the
    // same room can still use the fast path. A full-camera fallback is always correctness-first.
    public readonly HashSet<int> EffectsIncrementalUnsafeIndices = new();
    // Fast Effects replay is only safe while the authored effect structure is unchanged.
    // Matrix painting may reuse the checkpoint, but add/remove/reorder/option changes must
    // rebuild the stock Drizzle camera so effect-specific setup state is recreated.
    public int EffectCount = -1;
    public string EffectStructureSignature = string.Empty;

    public bool EffectsReady => EffectsPrefix != null || AfterPreProps != null;
    public bool LightReady => AfterLightStart != null || AfterPostProps != null;
    public bool LayersReady => AfterLayers != null && AfterPreProps != null && AfterEffects != null
        && AfterPostProps != null && AfterLightStart != null && AfterLight != null;
}

internal static class Program
{
    private const string ServerVersion = "0.3.675-lowram-nosnapshots-v3-retryfix";
    private static readonly object Gate = new();
    private static readonly object WriteGate = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static readonly ConcurrentDictionary<int, CameraStageCache> StageCaches = new();
    // Full LingoRuntime stage snapshots MUST stay disabled in the low-memory profile.
    // Each checkpoint retains a complete Drizzle runtime/cast graph; keeping Layers/Props/Effects/Light
    // checkpoints was enough to hold hundreds of MiB (and could push the Preview .NET host past 1 GiB).
    // Keep only the pristine startup/cast runtime warm. Every room render uses a transient clone which
    // becomes collectible at the camera/request lifetime boundary. This trades some incremental replay
    // speed for a hard reduction in retained RAM without changing rendered output.
    private const bool EnableRuntimeStageSnapshots = false;
    // 0.2.77: keep stage checkpoints only for the actively edited camera.
    // Keeping five deep LingoRuntime clones PER camera was the main Preview RAM explosion.
    private static string HotCacheRoomPath = string.Empty;
    // 0.2.97: one hot camera may retain four COW stage checkpoints. Eviction is based on
    // LIVE managed memory / working set after the per-camera trim. PrivateMemorySize64 by
    // itself is not a reliable live-memory signal for a long-running .NET host because reserved
    // GC segments can stay committed after the working set has already been dumped.
    private const long SoftManagedMemoryBudgetBytes = 1350L * 1024L * 1024L;
    private const long SoftWorkingSetBudgetBytes = 1800L * 1024L * 1024L;
    private const long HardPrivateMemoryBudgetBytes = 3200L * 1024L * 1024L;
    private const long PrivateGuardManagedFloorBytes = 900L * 1024L * 1024L;
    // 0.3.01: one hot stage cache is intentional retained managed memory. Do not evict it merely
    // because GC.GetTotalMemory() is above the old batch-style threshold. Track the post-trim
    // retained baseline and only treat GROWTH beyond it as cache pressure.
    private const long HotCacheManagedGrowthBudgetBytes = 700L * 1024L * 1024L;
    private static long HotCacheManagedBaselineBytes;
    private static PreviewRequest? Pending;
    private static LevelRenderer? ActiveRenderer;
    private static volatile bool Quit;
    // Incremented by every new request/cancel. Deferred memory trimming only runs if this
    // token stays unchanged long enough for the server to be genuinely idle.
    private static long ActivityToken;
    // Pristine startup/cast runtime. NEVER load a room or render into this instance.
    // Each camera render clones it, so mutable room/render state becomes transient again.
    private static LingoRuntime Zygote = null!;
    private static readonly bool TraceMemory = string.Equals(
        Environment.GetEnvironmentVariable("RVE_PREVIEW_TRACE_MEMORY"), "1", StringComparison.Ordinal);

    private static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private static void Say(string line)
    {
        lock (WriteGate)
        {
            Console.Out.WriteLine(line);
            Console.Out.Flush();
        }
    }

    private static string Decode(string s) => Encoding.UTF8.GetString(Convert.FromBase64String(s));

    public static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: RVE.PreviewServer <DrizzleDataRoot>");
            return 2;
        }

        try
        {
            Environment.SetEnvironmentVariable("RVE_PREVIEW_FINAL_ONLY", "1");
            string dataRoot = Path.GetFullPath(args[0]);
            Directory.CreateDirectory(Path.Combine(dataRoot, "Levels"));
            LingoRuntime.MovieBasePath = dataRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            LingoRuntime.CastPath = Path.Combine(dataRoot, "Cast");
            SixLabors.ImageSharp.Configuration.Default.PreferContiguousImageBuffers = true;
            // Drizzle's LingoImage/GetSinglePixelSpan path REQUIRES contiguous images.
            // Keep Drizzle/ImageSharp's normal parallelism: forcing a single worker made live
            // Preview refresh/cancellation stall inside long render stages.

            Zygote = new LingoRuntime(typeof(MovieScript).Assembly);
            Zygote.Init();
            EditorRuntimeHelpers.RunStartup(Zygote);

            if (args.Length >= 2 && string.Equals(args[1], "OFFICIAL_DAEMON", StringComparison.OrdinalIgnoreCase))
                return RunOfficialDaemon(args, dataRoot);

            Say("READY\t" + ServerVersion);
            Say("MEMMODE\tLOW_RAM\tstageSnapshots=0");

            var worker = new Thread(WorkerLoop) { IsBackground = true, Name = "RVE Drizzle Preview Worker" };
            worker.Start();

            string? line;
            while ((line = Console.ReadLine()) != null)
            {
                if (line == "QUIT")
                {
                    System.Threading.Interlocked.Increment(ref ActivityToken);
                    Quit = true;
                    CancelActive();
                    StageCaches.Clear();
                    HotCacheRoomPath = string.Empty;
                    HotCacheManagedBaselineBytes = 0;
                    Wake.Set();
                    break;
                }
                if (line == "CANCEL")
                {
                    System.Threading.Interlocked.Increment(ref ActivityToken);
                    lock (Gate) Pending = null;
                    CancelActive();
                    continue;
                }
                if (line == "RESET")
                {
                    // 0.3.496: clean-session recovery without paying another process/Cast startup.
                    // A failed cold render may have populated partial hot checkpoints even though
                    // the pristine Zygote itself is still valid. Drop only mutable request/cache state.
                    System.Threading.Interlocked.Increment(ref ActivityToken);
                    lock (Gate) Pending = null;
                    CancelActive();
                    StageCaches.Clear();
                    HotCacheRoomPath = string.Empty;
                    HotCacheManagedBaselineBytes = 0;
                    Say("RESETDONE");
                    continue;
                }
                if (!line.StartsWith("RENDER\t", StringComparison.Ordinal))
                    continue;

                try
                {
                    string[] p = line.Split('\t');
                    if (p.Length < 8) throw new InvalidDataException("bad request field count");
                    int revision = int.Parse(p[1], CultureInfo.InvariantCulture);
                    int selected = int.Parse(p[2], CultureInfo.InvariantCulture);
                    int cameras = Math.Max(1, int.Parse(p[3], CultureInfo.InvariantCulture));
                    string txt = Decode(p[4]);
                    string outDir = Decode(p[5]);
                    var targets = new HashSet<int>();
                    foreach (string part in p[7].Split(',', StringSplitOptions.RemoveEmptyEntries))
                        if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) && c >= 0 && c < cameras) targets.Add(c);
                    if (targets.Count == 0) targets.Add(Math.Max(0, Math.Min(cameras - 1, selected)));
                    if (!targets.Contains(selected)) selected = targets.First();

                    string dirtyStage = p.Length >= 9 ? p[8].Trim().ToUpperInvariant() : "FULL";
                    int minX = p.Length >= 13 ? int.Parse(p[9], CultureInfo.InvariantCulture) : -1;
                    int minY = p.Length >= 13 ? int.Parse(p[10], CultureInfo.InvariantCulture) : -1;
                    int maxX = p.Length >= 13 ? int.Parse(p[11], CultureInfo.InvariantCulture) : -1;
                    int maxY = p.Length >= 13 ? int.Parse(p[12], CultureInfo.InvariantCulture) : -1;
                    string roomKey = p.Length >= 14 ? Decode(p[13]) : BuildLegacyStableRoomKey(txt);
                    int effectIndex = p.Length >= 15 && int.TryParse(p[14], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedEffect) ? parsedEffect : -1;
                    if (dirtyStage != "LAYERS" && dirtyStage != "GEOMETRY" && dirtyStage != "TILES" && dirtyStage != "LIGHT" && dirtyStage != "EFFECTS" && dirtyStage != "PROPS") dirtyStage = "FULL";

                    var req = new PreviewRequest(revision, Math.Max(0, selected), cameras, txt, outDir, roomKey, targets, dirtyStage, minX, minY, maxX, maxY, effectIndex);
                    System.Threading.Interlocked.Increment(ref ActivityToken);
                    lock (Gate) Pending = req;
                    CancelActive();
                    Wake.Set();
                }
                catch (Exception ex)
                {
                    Say("ERROR\t-1\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(ex.Message)));
                }
            }

            Quit = true;
            Wake.Set();
            worker.Join(3000);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }


    private static readonly object OfficialDaemonRenderGate = new();
    private static readonly object OfficialDaemonActiveGate = new();
    private static string OfficialDaemonActiveRequest = string.Empty;
    private static TcpListener? OfficialDaemonListener;

    private static int RunOfficialDaemon(string[] args, string dataRoot)
    {
        if (args.Length < 5)
        {
            Console.Error.WriteLine("Usage: REX.PreviewServer <DrizzleDataRoot> OFFICIAL_DAEMON <statePath> <token> <proofTag>");
            return 3;
        }

        string statePath = Path.GetFullPath(args[2]);
        string token = args[3];
        string proofTag = args[4];
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);

        try
        {
            OfficialDaemonListener = new TcpListener(IPAddress.Loopback, 0);
            OfficialDaemonListener.Start(16);
            int port = ((IPEndPoint)OfficialDaemonListener.LocalEndpoint).Port;
            var state = new
            {
                schema = "REX.OfficialRenderDaemon/1",
                version = ServerVersion,
                pid = Environment.ProcessId,
                port,
                token,
                proof = proofTag,
                dataRoot = Path.GetFullPath(dataRoot),
                startedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            };
            string tmp = statePath + ".tmp-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            File.WriteAllText(tmp, JsonSerializer.Serialize(state), new UTF8Encoding(false));
            File.Move(tmp, statePath, true);
            Console.Error.WriteLine("OFFICIAL_DAEMON_READY port=" + port.ToString(CultureInfo.InvariantCulture));
            Console.Error.Flush();

            while (!Quit)
            {
                TcpClient client;
                try { client = OfficialDaemonListener.AcceptTcpClient(); }
                catch (SocketException) when (Quit) { break; }
                catch (ObjectDisposedException) when (Quit) { break; }

                var t = new Thread(() => HandleOfficialDaemonClient(client, token, proofTag))
                {
                    IsBackground = true,
                    Name = "REX Official Render Client"
                };
                t.Start();
            }
            return 0;
        }
        finally
        {
            try { OfficialDaemonListener?.Stop(); } catch { }
            try
            {
                if (File.Exists(statePath))
                {
                    string text = File.ReadAllText(statePath);
                    if (text.Contains("\"pid\":" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                        File.Delete(statePath);
                }
            }
            catch { }
        }
    }

    private static void HandleOfficialDaemonClient(TcpClient client, string token, string proofTag)
    {
        using (client)
        using (var stream = client.GetStream())
        using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true })
        {
            string? line;
            try { line = reader.ReadLine(); }
            catch { return; }
            if (string.IsNullOrWhiteSpace(line)) return;

            string[] p = line.Split('\t');
            string kind = p[0];
            if (p.Length < 2 || !string.Equals(p[1], token, StringComparison.Ordinal))
            {
                writer.WriteLine("AUTH_ERROR");
                return;
            }

            if (string.Equals(kind, "PING", StringComparison.Ordinal))
            {
                writer.WriteLine("PONG\t" + ServerVersion + "\t" + proofTag);
                return;
            }
            if (string.Equals(kind, "SHUTDOWN", StringComparison.Ordinal))
            {
                Quit = true;
                CancelActive();
                writer.WriteLine("BYE");
                try { OfficialDaemonListener?.Stop(); } catch { }
                return;
            }
            if (string.Equals(kind, "CANCEL", StringComparison.Ordinal))
            {
                string requestId = p.Length >= 3 ? p[2] : string.Empty;
                bool matches;
                lock (OfficialDaemonActiveGate)
                    matches = string.IsNullOrEmpty(requestId) || string.Equals(requestId, OfficialDaemonActiveRequest, StringComparison.Ordinal);
                if (matches) CancelActive();
                writer.WriteLine("CANCEL_ACK\t" + requestId);
                return;
            }
            if (!string.Equals(kind, "RENDER", StringComparison.Ordinal) || p.Length < 5)
            {
                writer.WriteLine("BAD_REQUEST");
                return;
            }

            string req = p[2];
            int cameras = Math.Max(1, int.Parse(p[3], CultureInfo.InvariantCulture));
            string txt = Decode(p[4]);
            lock (OfficialDaemonRenderGate)
            {
                lock (OfficialDaemonActiveGate) OfficialDaemonActiveRequest = req;
                try { RenderOfficialDaemonRequest(req, cameras, txt, writer); }
                finally
                {
                    lock (OfficialDaemonActiveGate)
                    {
                        if (string.Equals(OfficialDaemonActiveRequest, req, StringComparison.Ordinal))
                            OfficialDaemonActiveRequest = string.Empty;
                    }
                }
            }
        }
    }

    private static void RenderOfficialDaemonRequest(string requestId, int cameras, string txtPath, StreamWriter writer)
    {
        var total = Stopwatch.StartNew();
        try
        {
            txtPath = Path.GetFullPath(txtPath);
            if (!File.Exists(txtPath)) throw new FileNotFoundException("Official render TXT missing.", txtPath);
            string lightPath = Path.ChangeExtension(txtPath, ".png");
            if (!File.Exists(lightPath)) throw new FileNotFoundException("Official render lightmap missing.", lightPath);

            string levelName = Path.GetFileNameWithoutExtension(txtPath);
            string levels = Path.Combine(LingoRuntime.MovieBasePath, "Levels");
            Directory.CreateDirectory(levels);
            foreach (string old in Directory.EnumerateFiles(levels, levelName + "_*.png"))
            {
                string stem = Path.GetFileNameWithoutExtension(old);
                int us = stem.LastIndexOf('_');
                if (us >= 0 && int.TryParse(stem.AsSpan(us + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    try { File.Delete(old); } catch { }
                }
            }
            try { File.Delete(Path.Combine(levels, levelName + ".txt")); } catch { }

            writer.WriteLine("OFFICIAL_START\t" + requestId + "\t" + cameras.ToString(CultureInfo.InvariantCulture));
            for (int camera = 0; camera < cameras; camera++)
            {
                var loadSw = Stopwatch.StartNew();
                var runtime = Zygote.Clone();
                EditorRuntimeHelpers.RunLoadLevel(runtime, txtPath);
                var movie = (MovieScript)runtime.MovieScriptInstance;
                movie.gPrioCam = camera + 1;
                writer.WriteLine("OFFICIAL_LOAD\t" + requestId + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                    + "\t" + loadSw.Elapsed.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture));

                var renderer = new LevelRenderer(runtime, null, camera);
                lock (Gate) ActiveRenderer = renderer;
                RenderStage? lastStage = null;
                Stopwatch stageSw = Stopwatch.StartNew();
                Action<RenderStatus> handler = status =>
                {
                    if (status.Stage.Stage == lastStage) return;
                    if (lastStage != null)
                    {
                        writer.WriteLine("OFFICIAL_STAGE\t" + requestId + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                            + "\t" + lastStage.Value.ToString() + "\t" + stageSw.Elapsed.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture));
                    }
                    lastStage = status.Stage.Stage;
                    stageSw.Restart();
                };
                renderer.StatusChanged += handler;
                try
                {
                    renderer.DoRender();
                    if (lastStage != null)
                    {
                        writer.WriteLine("OFFICIAL_STAGE\t" + requestId + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                            + "\t" + lastStage.Value.ToString() + "\t" + stageSw.Elapsed.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture));
                    }
                }
                catch (RenderCancelledException)
                {
                    writer.WriteLine("OFFICIAL_CANCELLED\t" + requestId);
                    return;
                }
                finally
                {
                    renderer.StatusChanged -= handler;
                    lock (Gate)
                    {
                        if (ReferenceEquals(ActiveRenderer, renderer)) ActiveRenderer = null;
                    }
                }

                string officialPath = Path.Combine(levels, $"{movie.gLoadedName}_{camera + 1}.png");
                if (!File.Exists(officialPath))
                    throw new FileNotFoundException("Official Drizzle camera PNG was not produced.", officialPath);
                writer.WriteLine("OFFICIAL_FRAME\t" + requestId + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                    + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(officialPath)));
            }

            string renderedTxt = Path.Combine(levels, levelName + ".txt");
            writer.WriteLine("OFFICIAL_DONE\t" + requestId + "\t"
                + total.Elapsed.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture) + "\t"
                + Convert.ToBase64String(Encoding.UTF8.GetBytes(renderedTxt)) + "\t"
                + (File.Exists(renderedTxt) ? "1" : "0"));
        }
        catch (Exception ex)
        {
            writer.WriteLine("OFFICIAL_ERROR\t" + requestId + "\t"
                + Convert.ToBase64String(Encoding.UTF8.GetBytes(ex.ToString())));
        }
    }

    private static void CancelActive()
    {
        LevelRenderer? renderer;
        lock (Gate) renderer = ActiveRenderer;
        if (renderer == null) return;
        try { renderer.CancelRender(); } catch { }
    }

    private static string BuildLegacyStableRoomKey(string txtPath)
    {
        // Editor snapshots live at .../editor-preview/<pid>/<revision>/<room>.txt.
        // Revision is intentionally excluded: stage caches must survive from revision N to N+1.
        try
        {
            string full = Path.GetFullPath(txtPath);
            var file = new FileInfo(full);
            DirectoryInfo? revisionDir = file.Directory;
            DirectoryInfo? processDir = revisionDir?.Parent;
            if (revisionDir != null && processDir != null
                && int.TryParse(revisionDir.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                return Path.Combine(processDir.FullName, file.Name);
            }
            return full;
        }
        catch
        {
            return txtPath ?? string.Empty;
        }
    }

    private static void WorkerLoop()
    {
        while (!Quit)
        {
            Wake.WaitOne();
            if (Quit) break;
            PreviewRequest? req;
            lock (Gate)
            {
                req = Pending;
                Pending = null;
            }
            if (req == null) continue;
            Render(req);
            bool hasPending;
            lock (Gate)
            {
                hasPending = Pending != null;
                if (hasPending) Wake.Set();
            }
            // 0.2.92: keep only the pristine cast/startup host alive. Mutable room/render
            // runtimes are transient clones and die after a request. If the queue is actually
            // idle, give the GC a chance to reclaim their large buffers without doing this in
            // the middle of rapid editing.
            if (!hasPending) ScheduleIdleMemoryTrim();
        }
    }

    private static void Render(PreviewRequest req)
    {
        try
        {
            Say("START\t" + req.Revision.ToString(CultureInfo.InvariantCulture));
            PrepareHotStageCache(req);
            foreach (int camera in OrderedTargets(req))
            {
                if (Quit) break;
                bool cameraCompleted = false;
                try
                {
                    bool usedIncremental = false;
                    CameraStageCache? cache = null;
                    // 0.3.18 correctness boundary: Light uses a fresh stock Drizzle room load.
                    // loadLevel owns BOTH the companion PNG -> member("lightImage") import and the
                    // line-4 gLightEProps load. Do not splice current Light into an old runtime.
                    if (req.DirtyStage == "LIGHT")
                    {
                        Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                            + "\tLIGHT STOCK FULL-CAMERA; fresh loadLevel consumes current TXT+PNG");
                        RenderFullCamera(req, camera);
                        usedIncremental = true;
                    }
                    else if (EnableRuntimeStageSnapshots && req.DirtyStage == "EFFECTS"
                        && StageCaches.TryGetValue(camera, out cache) && cache.LayersReady)
                    {
                        try
                        {
                            usedIncremental = TryRenderEffectsIncremental(req, camera, cache);
                        }
                        catch (RenderCancelledException) { throw; }
                        catch (Exception ex)
                        {
                            // 0.3.494: EFFECTS fast preview is now stage-isolated rather than
                            // spatially slicing individual effect scripts. A real stage failure
                            // still completes the same revision through stock Drizzle, but it does
                            // not permanently blacklist the effect index.
                            Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                                + "\tEFFECTS STAGE-ONLY GUARD -> STOCK FULL; "
                                + ex.GetType().Name + ": " + ex.Message);
                            StageCaches.TryRemove(camera, out _);
                            RenderFullCamera(req, camera);
                            usedIncremental = true;
                        }
                    }
                    else if (EnableRuntimeStageSnapshots && req.DirtyStage == "PROPS"
                        && StageCaches.TryGetValue(camera, out cache) && cache.LayersReady)
                    {
                        if (cache.PropsIncrementalUnsafe)
                        {
                            Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                                + "\tPROPS SAFE FULL-CAMERA; incremental disabled after translated prop-state mismatch");
                            RenderFullCamera(req, camera);
                            if (StageCaches.TryGetValue(camera, out var replacementCache)) replacementCache.PropsIncrementalUnsafe = true;
                            usedIncremental = true;
                        }
                        else
                        {
                            try
                            {
                                usedIncremental = TryRenderPropsIncremental(req, camera, cache);
                            }
                            catch (RenderCancelledException) { throw; }
                            catch (Exception ex)
                            {
                                // 0.3.462: a rope-style prop proved that copying current gProps/gPEprops
                                // into an old stage checkpoint can leave translated renderProps indexing
                                // state inconsistent. Never poison the live Preview or retry the same
                                // revision forever: mark this cache unsafe and complete the request using
                                // the stock full-camera path.
                                cache.PropsIncrementalUnsafe = true;
                                Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                                    + "\tPROPS INCREMENTAL GUARD -> FULL; " + ex.GetType().Name + ": " + ex.Message);
                                RenderFullCamera(req, camera);
                                if (StageCaches.TryGetValue(camera, out var replacementCache)) replacementCache.PropsIncrementalUnsafe = true;
                                usedIncremental = true;
                            }
                        }
                    }
                    else if (EnableRuntimeStageSnapshots &&
                        (req.DirtyStage == "LAYERS" || req.DirtyStage == "GEOMETRY" || req.DirtyStage == "TILES")
                        && StageCaches.TryGetValue(camera, out cache) && cache.LayersReady)
                    {
                        // 0.3.04: preserve dirty-subsystem identity and keep replay buffer writes COW-safe.
                        // GEOMETRY and TILES both feed Drizzle RenderLayers, but they are no longer
                        // indistinguishable in the protocol/log/cache decision. A mixed Geometry+Tiles
                        // debounce is represented as LAYERS.
                        try
                        {
                            usedIncremental = TryRenderLayersIncremental(req, camera, cache);
                        }
                        catch (RenderCancelledException) { throw; }
                        catch (Exception ex)
                        {
                            // 0.3.493: a stale/mixed hot checkpoint must never pause Preview.
                            // Effects structural edits can arrive in the same debounce window as a
                            // Geometry/Tiles invalidation. If any layer-domain fast replay rejects
                            // that state, discard the cache and finish this SAME revision through
                            // the fresh stock full-camera path.
                            Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                                + "\t" + req.DirtyStage + " INCREMENTAL GUARD -> STOCK FULL; "
                                + ex.GetType().Name + ": " + ex.Message);
                            StageCaches.TryRemove(camera, out _);
                            RenderFullCamera(req, camera);
                            usedIncremental = true;
                        }
                    }

                    if (!usedIncremental)
                        RenderFullCamera(req, camera);
                    cameraCompleted = true;
                }
                finally
                {
                    // 0.2.92: a successfully completed camera is the lifetime boundary for the
                    // huge Drizzle work set. Do NOT force a stop-the-world collection on a
                    // cancellation path: a fresh edit must stay responsive and start immediately.
                    // Completed cameras, however, are hard-trimmed before camera N+1 begins.
                    if (cameraCompleted)
                    {
                        ReleaseTransientRenderMemory("after-camera-" + camera.ToString(CultureInfo.InvariantCulture));
                        TrimManagedMemoryIfNeeded(false);
                    }
                }
            }
            Say("DONE\t" + req.Revision.ToString(CultureInfo.InvariantCulture));
        }
        catch (RenderCancelledException)
        {
            Say("CANCELLED\t" + req.Revision.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            Say("ERROR\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(ex.ToString())));
        }
        finally
        {
            lock (Gate) ActiveRenderer = null;
            // Do not force a GC while newer edits may already be queued. WorkerLoop performs
            // the cleanup only at a real idle point.
            if (TraceMemory) LogManagedMemory("request-finished");
        }
    }

    private static void PrepareHotStageCache(PreviewRequest req)
    {
        if (!EnableRuntimeStageSnapshots)
        {
            if (!StageCaches.IsEmpty) StageCaches.Clear();
            HotCacheManagedBaselineBytes = 0;
            HotCacheRoomPath = req.RoomKey;
            return;
        }
        string room = req.RoomKey;
        bool roomChanged = !string.Equals(HotCacheRoomPath, room, StringComparison.OrdinalIgnoreCase);
        bool wrongCamera = StageCaches.Count > 0 && !StageCaches.ContainsKey(req.SelectedCamera);
        if (StageCaches.Count > 0)
            Say("CACHE	" + req.Revision.ToString(CultureInfo.InvariantCulture) + "	" + req.SelectedCamera.ToString(CultureInfo.InvariantCulture)
                + "	CHECK roomChanged=" + roomChanged.ToString() + " wrongCamera=" + wrongCamera.ToString());
        if (roomChanged || wrongCamera || StageCaches.Count > 1)
        {
            int oldCount = StageCaches.Count;
            StageCaches.Clear();
            HotCacheManagedBaselineBytes = 0;
            HotCacheRoomPath = room;
            if (oldCount > 0)
            {
                Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + req.SelectedCamera.ToString(CultureInfo.InvariantCulture) + "\tEVICT cold-camera checkpoints=" + oldCount.ToString(CultureInfo.InvariantCulture));
                TrimManagedMemoryIfNeeded(true);
            }
        }
        else if (string.IsNullOrEmpty(HotCacheRoomPath))
        {
            HotCacheRoomPath = room;
        }
    }

    private static void TrimManagedMemoryIfNeeded(bool force)
    {
        long managed = GC.GetTotalMemory(false);
        long working = 0;
        long priv = 0;
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            working = proc.WorkingSet64;
            priv = proc.PrivateMemorySize64;
        }
        catch { }

        bool hasHotCache = StageCaches.Count > 0;
        // The hot cache itself is large managed memory by design. after-camera ReleaseTransientRenderMemory()
        // already performed a full compacting GC + EmptyWorkingSet, so the managed value observed here is
        // the retained cache baseline, not transient render garbage. Capture/update that baseline and only
        // evict when retained memory grows materially beyond it, or when the process is under a hard live
        // working/private pressure condition. This preserves the cache across brush strokes while keeping
        // the old per-camera physical-memory dump.
        if (hasHotCache && !force)
        {
            if (HotCacheManagedBaselineBytes <= 0 || managed < HotCacheManagedBaselineBytes)
                HotCacheManagedBaselineBytes = managed;
        }

        bool hotCacheGrowthPressure = hasHotCache
            && HotCacheManagedBaselineBytes > 0
            && managed >= HotCacheManagedBaselineBytes + HotCacheManagedGrowthBudgetBytes;
        bool hardLivePressure = working >= SoftWorkingSetBudgetBytes
            || (priv >= HardPrivateMemoryBudgetBytes
                && managed >= PrivateGuardManagedFloorBytes
                && (working >= 768L * 1024L * 1024L || hotCacheGrowthPressure));
        bool memoryPressure = hasHotCache
            ? (hotCacheGrowthPressure || hardLivePressure)
            : (managed >= SoftManagedMemoryBudgetBytes
                || working >= SoftWorkingSetBudgetBytes
                || (priv >= HardPrivateMemoryBudgetBytes && managed >= PrivateGuardManagedFloorBytes));

        if (memoryPressure && hasHotCache)
        {
            int evicted = StageCaches.Count;
            Say("CACHE\t-1\t-1\tEVICT memory-pressure managedMB="
                + (managed / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
                + " baselineMB=" + (HotCacheManagedBaselineBytes / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
                + " workingMB=" + (working / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
                + " privateMB=" + (priv / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture));
            StageCaches.Clear();
            HotCacheRoomPath = string.Empty;
            HotCacheManagedBaselineBytes = 0;
            Say("MEM\tPRESSURE-EVICT\tcheckpoints=" + evicted.ToString(CultureInfo.InvariantCulture));
            force = true;
        }

        if (!force && !memoryPressure)
        {
            if (hasHotCache)
            {
                Say("CACHE\t-1\t-1\tKEEP hot-cache managedMB="
                    + (managed / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
                    + " baselineMB=" + (HotCacheManagedBaselineBytes / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
                    + " workingMB=" + (working / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
                    + " privateMB=" + (priv / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture));
            }
            LogManagedMemory(hasHotCache ? "hot-cache-retained" : "steady");
            return;
        }

        try
        {
            // Lingo/ImageSharp allocate many large arrays. Compact the LOH so dead runtime clones
            // do not leave the persistent Preview server with ever-growing reserved segments.
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, true, true);
        }
        catch { }

        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            EmptyWorkingSet(proc.Handle);
        }
        catch { }

        LogManagedMemory(memoryPressure ? "pressure-trim" : (force ? "forced-trim" : "budget-trim"));
    }

    // Keep hot LingoRuntime checkpoints for incremental replay, but do not let every finished
    // stage remain resident in physical RAM until the whole camera completes. EmptyWorkingSet
    // pages cold snapshot data out without collecting or destroying the live runtime/cache.
    private static void TrimWorkingSetAfterStage(int revision, int camera, string stage)
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            EmptyWorkingSet(proc.Handle);
        }
        catch { }
        if (TraceMemory) LogStageMemory(revision, camera, "TRIM-" + stage);
    }

    private static void ScheduleIdleMemoryTrim()
    {
        long token = System.Threading.Interlocked.Read(ref ActivityToken);
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            // Do not put a stop-the-world LOH compaction directly on the render critical path.
            // If the user keeps editing, ActivityToken changes and this cleanup disappears.
            System.Threading.Thread.Sleep(700);
            if (Quit || System.Threading.Interlocked.Read(ref ActivityToken) != token) return;
            lock (Gate)
            {
                if (Pending != null || ActiveRenderer != null) return;
            }
            ReleaseTransientRenderMemory("idle-after-request");
        });
    }

    private static void ReleaseTransientRenderMemory(string reason)
    {
        // At this point the transient room runtime/renderer are out of scope. Compact the LOH
        // and trim the process working set so Task Manager reflects the real warm baseline
        // (pristine Cast/startup runtime) instead of keeping the ~camera-sized dead heap reserved.
        if (!EnableRuntimeStageSnapshots && !StageCaches.IsEmpty) StageCaches.Clear();
        try
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
        catch { }
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            EmptyWorkingSet(proc.Handle);
        }
        catch { }
        if (TraceMemory) LogManagedMemory(reason);
    }

    private static void LogStageMemory(int revision, int camera, string label)
    {
        if (!TraceMemory) return;
        long managed = GC.GetTotalMemory(false);
        long working = 0;
        long priv = 0;
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            working = proc.WorkingSet64;
            priv = proc.PrivateMemorySize64;
        }
        catch { }
        Say("STAGEMEM\t" + revision.ToString(CultureInfo.InvariantCulture)
            + "\tcam=" + camera.ToString(CultureInfo.InvariantCulture)
            + "\t" + label
            + "\tmanagedMB=" + (managed / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
            + "\tworkingMB=" + (working / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
            + "\tprivateMB=" + (priv / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture));
    }

    private static void LogManagedMemory(string reason)
    {
        if (!TraceMemory) return;
        long managed = GC.GetTotalMemory(false);
        long working = 0;
        long priv = 0;
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            working = proc.WorkingSet64;
            priv = proc.PrivateMemorySize64;
        }
        catch { }
        Say("MEM\t" + reason
            + "\tmanagedMB=" + (managed / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
            + "\tworkingMB=" + (working / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
            + "\tprivateMB=" + (priv / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture)
            + "\thotCameraCaches=" + StageCaches.Count.ToString(CultureInfo.InvariantCulture));
    }

    private static IEnumerable<int> OrderedTargets(PreviewRequest req)
    {
        if (req.TargetCameras.Contains(req.SelectedCamera)) yield return req.SelectedCamera;
        foreach (int c in req.TargetCameras.OrderBy(x => x))
            if (c != req.SelectedCamera) yield return c;
    }

    private static void RenderFullCamera(PreviewRequest req, int camera)
    {
        // Keep the heavy mutable runtime inside a separate frame so it is definitely unreachable
        // before the worker reaches its idle cleanup. This mirrors normal Drizzle's disposable
        // render state while keeping the expensive pristine Cast/startup runtime warm.
        RenderFullCameraCore(req, camera);
    }

    private static void RenderFullCameraCore(PreviewRequest req, int camera)
    {
        // IMPORTANT: never call RunLoadLevel on Zygote. loadLevel mutates Movie globals and Cast
        // members. Keeping that same runtime forever was the main semantic difference between
        // the persistent editor Preview and normal one-shot Drizzle. Clone() shares immutable
        // Cast bitmap buffers copy-on-write, then gives this camera its own mutable room state.
        var runtime = Zygote.Clone();
        EditorRuntimeHelpers.RunLoadLevel(runtime, req.TxtPath);
        int currentEffectCount = GetEffectCount(runtime);
        string currentEffectStructure = GetEffectStructureSignature(runtime);

        // 0.3.20: force the companion PNG from THIS exact preview revision into the Cast.
        // Drizzle loadLevel already calls importFileInto(<same-basename>.png), but live Preview
        // has repeatedly shown a stale light result even with a fresh runtime. Bypass any Cast/import
        // caching ambiguity and make the current snapshot file the final source of truth. Preview
        // snapshots are emitted at canonical room*20+300 size, so no post-import centering/adaptation
        // is required here. This does NOT affect normal batch/export Drizzle.
        string rveLightPng = Path.ChangeExtension(req.TxtPath, ".png");
        if (File.Exists(rveLightPng))
        {
            var forcedLight = LingoImage.LoadFromPath(rveLightPng);
            runtime.GetCastMember("lightImage")!.image = forcedLight;
            Say("LIGHTSRC\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t"
                + camera.ToString(CultureInfo.InvariantCulture) + "\tFORCED-PNG " + rveLightPng
                + " fp=" + ImageFingerprint(forcedLight));
        }
        else
        {
            Say("LIGHTSRC\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t"
                + camera.ToString(CultureInfo.InvariantCulture) + "\tMISSING-PNG " + rveLightPng);
        }

        var movie = (MovieScript)runtime.MovieScriptInstance;
        movie.gPrioCam = camera + 1;
        // Preview consumes finalImage only. Drizzle's optional lvlPropOutput path makes an
        // additional 2800x801 image and writes a prop helper file during unify; that output is
        // useful for batch/export tooling, but is dead work for the live editor Preview.
        SetMovieGlobalIfPresent(runtime, "lvlPropOutput", new LingoNumber(0));

        var renderer = new LevelRenderer(runtime, null, camera);
        lock (Gate) ActiveRenderer = renderer;
        bool keepHotCheckpoints = EnableRuntimeStageSnapshots && camera == req.SelectedCamera;
        var cache = new CameraStageCache
        {
            Revision = req.Revision,
            EffectCount = currentEffectCount,
            EffectStructureSignature = currentEffectStructure
        };
        RenderStage? lastStage = null;
        Action<RenderStatus> statusHandler = status =>
        {
            if (status.Stage.Stage != lastStage)
            {
                if (lastStage != null) LogStageMemory(req.Revision, camera, "END-" + lastStage.Value.ToString());
                lastStage = status.Stage.Stage;
                Say("STAGE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + status.Stage.Stage.ToString());
                LogStageMemory(req.Revision, camera, "BEGIN-" + status.Stage.Stage.ToString());
            }

            if (!keepHotCheckpoints) return;
            switch (status.Stage.Stage)
            {
                case RenderStage.RenderPropsPreEffects:
                    // Entering PreProps means RenderLayers just finished. Keep one COW checkpoint
                    // for the actively edited camera so a later tile/geometry edit does not force
                    // Effects and Light to execute again.
                    cache.AfterLayers ??= runtime.Clone();
                    break;
                case RenderStage.RenderEffects:
                    cache.AfterPreProps ??= runtime.Clone();
                    break;
                case RenderStage.RenderPropsPostEffects:
                    cache.AfterEffects ??= runtime.Clone();
                    break;
                case RenderStage.RenderLight:
                    cache.AfterPostProps ??= runtime.Clone();
                    break;
                case RenderStage.Finalize:
                    // Stage transition occurs after RenderLight has completed. This is the exact
                    // post-Light state needed to replay unchanged lighting after a Layers edit.
                    cache.AfterLight ??= runtime.Clone();
                    break;
            }
            // The snapshot is now safely retained by the cache. Drop its resident pages immediately
            // instead of letting Layers -> Effects -> Light checkpoints accumulate in Task Manager.
            TrimWorkingSetAfterStage(req.Revision, camera, status.Stage.Stage.ToString());
        };
        Action lightStartHandler = () =>
        {
            if (keepHotCheckpoints && cache.AfterLightStart == null)
            {
                cache.AfterLightStart = runtime.Clone();
                TrimWorkingSetAfterStage(req.Revision, camera, "LightStartCheckpoint");
            }
        };
        renderer.StatusChanged += statusHandler;
        renderer.RveLightStartCompleted += lightStartHandler;

        try
        {
            LogStageMemory(req.Revision, camera, "BEGIN-CAMERA");
            try
            {
                renderer.DoRender();
            }
            catch (RenderCancelledException) { throw; }
            catch (Exception ex)
            {
                string stage = lastStage == null ? "Load/Init" : lastStage.Value.ToString();
                string detail = currentEffectStructure;
                if (detail.Length > 900) detail = detail.Substring(0, 900) + "...";
                throw new InvalidOperationException("Stock Drizzle failed at " + stage + " (camera "
                    + camera.ToString(CultureInfo.InvariantCulture) + "). Effects: " + detail, ex);
            }
            if (keepHotCheckpoints)
            {
                var final = runtime.GetCastMember("finalImage")?.image;
                if (final != null) cache.FinalColored = final.duplicate();
            }
            string officialPath = Path.Combine(
                LingoRuntime.MovieBasePath,
                "Levels",
                $"{movie.gLoadedName}_{camera + 1}.png");
            PublishOfficialFile(req, camera, officialPath);
            LogStageMemory(req.Revision, camera, "END-CAMERA");
            if (EnableRuntimeStageSnapshots && cache.EffectsReady && camera == req.SelectedCamera)
            {
                StageCaches.Clear();
                StageCaches[camera] = cache;
                HotCacheRoomPath = req.RoomKey;
                HotCacheManagedBaselineBytes = 0;
                Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                    + "\tHOT Layers+Props+Effects+Light checkpoints key=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(req.RoomKey)));
            }
        }
        finally
        {
            renderer.StatusChanged -= statusHandler;
            renderer.RveLightStartCompleted -= lightStartHandler;
            lock (Gate)
            {
                if (object.ReferenceEquals(ActiveRenderer, renderer)) ActiveRenderer = null;
            }
        }
    }

    private static bool TryRenderLightIncremental(PreviewRequest req, int camera, CameraStageCache cache)
    {
        // LIGHT must start from the exact pre-Light checkpoint. The old path cloned AfterLightStart
        // and rebuilt activeLightImage with a handwritten approximation; that bypassed parts of
        // stock renderLightStart and could leave the preview using stale lightmap pixels.
        if (cache.AfterPostProps == null || cache.AfterLight == null || cache.FinalColored == null) return false;
        if (req.MinX < 0 || req.MinY < 0 || req.MaxX < req.MinX || req.MaxY < req.MinY) return false;

        var incoming = Zygote.Clone();
        EditorRuntimeHelpers.RunLoadLevel(incoming, req.TxtPath);
        var target = cache.AfterPostProps.Clone();
        // Cache is allowed to keep expensive rendered surfaces, but NONE of the room source
        // state may come from the previous revision. Import the whole current loadLevel state
        // exactly as we already do for Geometry/Props, then replace the companion light image.
        CopyCurrentRoomSourceState(incoming, target);
        CopyMovieGlobal(incoming, target, "gCustomLights");
        CopyCastImage(incoming, target, "lightImage");

        var inLight = incoming.GetCastMember("lightImage")?.image;
        var targetLight = target.GetCastMember("lightImage")?.image;
        dynamic currentMovie = target.MovieScriptInstance;
        Say("LIGHTSRC\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
            + "\tin=" + ImageFingerprint(inLight) + " target=" + ImageFingerprint(targetLight)
            + " angle=" + Convert.ToString(currentMovie.gLightEProps.lightAngle, CultureInfo.InvariantCulture)
            + " flatness=" + Convert.ToString(currentMovie.gLightEProps.flatness, CultureInfo.InvariantCulture));

        var renderer = new LevelRenderer(target, null, camera);
        lock (Gate) ActiveRenderer = renderer;
        Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
            + "\tEXACT LIGHT START; reuse Layers+Props+Effects; load current PNG + gLightEProps");

        // Run the ORIGINAL Drizzle/RWLE light setup, byte-for-byte through the ported script.
        // This is the important correctness boundary: current lightImage, lightAngle and flatness
        // are now consumed by the same code as a normal render instead of RefreshActiveLightOnly().
        var swRefresh = System.Diagnostics.Stopwatch.StartNew();
        target.CreateScript<renderLightStart>().exitframe();
        long refreshMs = swRefresh.ElapsedMilliseconds;
        cache.AfterLightStart = target.Clone();

        int lightHalo = GetLightDirtyHaloTiles(target);
        var stageClip = ComputeStagePixelRect(target,
            Math.Max(1, req.MinX - lightHalo), Math.Max(1, req.MinY - lightHalo),
            req.MaxX + lightHalo, req.MaxY + lightHalo);
        var finalClip = ComputeFinalDirtyRect(target, req, lightHalo + 2);

        var swLight = System.Diagnostics.Stopwatch.StartNew();
        Invoke(renderer, "RveRenderLightBodyOnly");
        long lightMs = swLight.ElapsedMilliseconds;
        cache.AfterLight = target.Clone();

        var swFinalize = System.Diagnostics.Stopwatch.StartNew();
        RenderFinalizeDirty(renderer, target, stageClip, finalClip, false);
        long finalizeMs = swFinalize.ElapsedMilliseconds;
        var swColors = System.Diagnostics.Stopwatch.StartNew();
        // LIGHT is not spatial after renderLight: shadows are propagated through every layer
        // along lightAngle/flatness. RenderFinalize above already rebuilt the coherent full
        // finalImage, so compositing the previous colored frame outside finalClip would throw
        // those new light/shadow pixels away. Rained/Drizzle treat light as a whole-frame
        // render concern; colorize the coherent full finalImage too. RenderColors is cheap
        // compared with RenderLight/Finalize and preserves exact current light output.
        Invoke(renderer, "RenderColors");
        long colorsMs = swColors.ElapsedMilliseconds;
        Invoke(renderer, "RenderFinished");

        cache.Revision = req.Revision;
        cache.EffectsPrefix = null;
        cache.EffectsPrefixIndex = -1;
        var finalImage = target.GetCastMember("finalImage")!.image!;
        cache.FinalColored = finalImage.duplicate();
        SaveAndAnnounceFast(req, camera, finalImage);

        Say("FASTSTAGE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
            + "\tLIGHT exactStartMs=" + refreshMs.ToString(CultureInfo.InvariantCulture)
            + " lightBodyMs=" + lightMs.ToString(CultureInfo.InvariantCulture)
            + " finalizeDirtyMs=" + finalizeMs.ToString(CultureInfo.InvariantCulture)
            + " colorsFullMs=" + colorsMs.ToString(CultureInfo.InvariantCulture));
        lock (Gate) { if (object.ReferenceEquals(ActiveRenderer, renderer)) ActiveRenderer = null; }
        return true;
    }

    private static bool TryRenderEffectsIncremental(PreviewRequest req, int camera, CameraStageCache cache)
    {
        // 0.3.497: Effects now uses an output-diff driven fast path instead of trusting the
        // authored brush rectangle. Rain World effects are allowed to draw far outside the matrix
        // cell that triggered them, and structural edits (delete/reorder/options) do not have a
        // matrix rect at all. The old 0.3.494 path rendered RenderEffects correctly, but then
        // finalized only the requested brush area; that could splice old pixels over new effect
        // output and visually warp/ghost the room. We now measure what RenderEffects ACTUALLY
        // changed, and that exact stage-space delta drives every downstream replay/finalize clip.
        if (!cache.LayersReady || cache.AfterPreProps == null || cache.AfterEffects == null ||
            cache.AfterPostProps == null || cache.AfterLightStart == null || cache.AfterLight == null ||
            cache.FinalColored == null)
            return false;

        var swTotal = System.Diagnostics.Stopwatch.StartNew();
        var incoming = Zygote.Clone();
        EditorRuntimeHelpers.RunLoadLevel(incoming, req.TxtPath);
        int currentEffectCount = GetEffectCount(incoming);
        string currentEffectStructure = GetEffectStructureSignature(incoming);

        // The exact checkpoint immediately before RenderEffects is independent of the effect list.
        // Import only the current authored source and execute the stock Drizzle effect stage.
        var effectsRuntime = cache.AfterPreProps.Clone();
        CopyCurrentRoomSourceState(incoming, effectsRuntime);
        CopyCastImage(incoming, effectsRuntime, "lightImage");
        SetMovieGlobalIfPresent(effectsRuntime, "lvlPropOutput", new LingoNumber(0));
        try { ((MovieScript)effectsRuntime.MovieScriptInstance).gPrioCam = camera + 1; } catch { }

        var effectsRenderer = new LevelRenderer(effectsRuntime, null, camera);
        lock (Gate) ActiveRenderer = effectsRenderer;
        Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
            + "\tEFFECTS OUTPUT-DIFF fast path; cached Layers+PreProps; currentEffects="
            + currentEffectCount.ToString(CultureInfo.InvariantCulture));

        var swEffects = System.Diagnostics.Stopwatch.StartNew();
        Invoke(effectsRenderer, "RenderEffects");
        long effectsMs = swEffects.ElapsedMilliseconds;
        var newEffects = effectsRuntime.Clone();
        CopyCurrentRoomSourceState(incoming, newEffects);

        LingoRect changedStageRect;
        long diffBytesScanned;
        bool hasVisualDelta = TryComputeStageVisualDiffRect(cache.AfterEffects, newEffects, out changedStageRect, out diffBytesScanned);

        // Adding an empty effect, deleting an effect that had no painted output, or changing an
        // option whose current matrix produces identical pixels is a true visual no-op. Still
        // advance the authored effect metadata/cache revision so the NEXT paint can remain fast.
        if (!hasVisualDelta)
        {
            cache.AfterEffects = newEffects;
            var samePost = cache.AfterPostProps.Clone(); CopyCurrentRoomSourceState(incoming, samePost); cache.AfterPostProps = samePost;
            var sameLightStart = cache.AfterLightStart.Clone(); CopyCurrentRoomSourceState(incoming, sameLightStart); cache.AfterLightStart = sameLightStart;
            var sameLight = cache.AfterLight.Clone(); CopyCurrentRoomSourceState(incoming, sameLight); cache.AfterLight = sameLight;
            cache.Revision = req.Revision;
            cache.EffectCount = currentEffectCount;
            cache.EffectStructureSignature = currentEffectStructure;
            cache.EffectsPrefix = null;
            cache.EffectsPrefixIndex = -1;
            SaveAndAnnounceFast(req, camera, cache.FinalColored);
            Say("FASTSTAGE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                + "\tEFFECTS ONLY no-visual-delta effectsMs=" + effectsMs.ToString(CultureInfo.InvariantCulture)
                + " diffScanMB=" + (diffBytesScanned / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture)
                + " totalMs=" + swTotal.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
            lock (Gate) { if (object.ReferenceEquals(ActiveRenderer, effectsRenderer)) ActiveRenderer = null; }
            return true;
        }

        // A few pixels of guard are enough here because the rect already comes from the actual
        // rendered effect output, not from the input brush. This also makes DELETE fast: the delta
        // is measured against the previous AfterEffects checkpoint, so disappearing pixels are
        // discovered automatically even though the editor had no dirty rectangle to send.
        var stageRect = ExpandStageRect(changedStageRect, 4);
        int sx0 = (int)stageRect.left, sy0 = (int)stageRect.top;
        int sx1 = (int)stageRect.right, sy1 = (int)stageRect.bottom;

        // Recompose PostEffects props EXACTLY only where the effect output changed. Replaying the
        // old final prop pixels was not composition-safe for translucent/inked props because those
        // pixels had been blended against the OLD effect background. Running the stock PostProps
        // stage with a write clip preserves the same speed model while fixing that distortion.
        var swPost = System.Diagnostics.Stopwatch.StartNew();
        var postScratch = newEffects.Clone();
        CopyCurrentRoomSourceState(incoming, postScratch);
        var postRenderer = new LevelRenderer(postScratch, null, camera);
        lock (Gate) ActiveRenderer = postRenderer;
        bool postClip = sx1 > sx0 && sy1 > sy0 && (sx0 > 0 || sy0 > 0 || sx1 < 2000 || sy1 < 1200);
        if (postClip) LingoImage.RveSetLayerWriteClip(sx0, sy0, sx1, sy1);
        try
        {
            Invoke(postRenderer, "RenderPropsPostEffects");
        }
        finally
        {
            if (postClip) LingoImage.RveClearLayerWriteClip();
        }
        long postMs = swPost.ElapsedMilliseconds;

        var newPost = cache.AfterPostProps.Clone();
        CopyCurrentRoomSourceState(incoming, newPost);
        RestoreStageRegionExclusive(postScratch, newPost, stageRect);

        // Keep the expensive Light/shadow computation. Patch its checkpoints with an ownership-
        // aware replay so ordinary stage pixels follow the new Effects/PostProps result while
        // true Light-owned buffers remain cached. Unlike the generic Geometry replay, this helper
        // treats gradients/DC/rainbow the same as layers; Effects can legitimately write those.
        var swReplay = System.Diagnostics.Stopwatch.StartNew();
        var newLightStart = PatchCheckpointVisualExact(cache.AfterPostProps, cache.AfterLightStart, newPost, sx0, sy0, sx1, sy1);
        CopyCurrentRoomSourceState(incoming, newLightStart);
        var finalRuntime = PatchCheckpointVisualExact(cache.AfterLightStart, cache.AfterLight, newLightStart, sx0, sy0, sx1, sy1);
        CopyCurrentRoomSourceState(incoming, finalRuntime);
        long replayMs = swReplay.ElapsedMilliseconds;

        cache.AfterEffects = newEffects;
        cache.AfterPostProps = newPost;
        cache.AfterLightStart = newLightStart;
        cache.AfterLight = finalRuntime.Clone();
        cache.Revision = req.Revision;
        cache.EffectCount = currentEffectCount;
        cache.EffectStructureSignature = currentEffectStructure;
        cache.EffectsPrefix = null;
        cache.EffectsPrefixIndex = -1;

        // Derive the camera-space update from the ACTUAL changed effect pixels. This is the key
        // correctness difference from 0.3.494-0.3.496: cross-screen/root/grower style effects can
        // expand this rect to the whole camera, while ordinary local effects stay cheap.
        var finalClip = ComputeFinalDirtyRectFromStage(stageRect, 48);
        bool visibleDelta = (int)finalClip.right > (int)finalClip.left && (int)finalClip.bottom > (int)finalClip.top;
        if (!visibleDelta)
        {
            SaveAndAnnounceFast(req, camera, cache.FinalColored);
            Say("FASTSTAGE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                + "\tEFFECTS ONLY off-camera-delta effectsMs=" + effectsMs.ToString(CultureInfo.InvariantCulture)
                + " postMs=" + postMs.ToString(CultureInfo.InvariantCulture)
                + " replayMs=" + replayMs.ToString(CultureInfo.InvariantCulture)
                + " totalMs=" + swTotal.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
            lock (Gate)
            {
                if (object.ReferenceEquals(ActiveRenderer, effectsRenderer) || object.ReferenceEquals(ActiveRenderer, postRenderer)) ActiveRenderer = null;
            }
            return true;
        }

        var finalRenderer = new LevelRenderer(finalRuntime, null, camera);
        lock (Gate) ActiveRenderer = finalRenderer;
        var swFinalize = System.Diagnostics.Stopwatch.StartNew();
        RenderFinalizeDirty(finalRenderer, finalRuntime, stageRect, finalClip, true);
        long finalizeMs = swFinalize.ElapsedMilliseconds;

        var swColors = System.Diagnostics.Stopwatch.StartNew();
        RenderColorsDirty(finalRenderer, finalRuntime, cache.FinalColored, finalClip);
        long colorsMs = swColors.ElapsedMilliseconds;
        Invoke(finalRenderer, "RenderFinished");

        var finalImage = finalRuntime.GetCastMember("finalImage")!.image!;
        cache.FinalColored = finalImage.duplicate();
        SaveAndAnnounceFast(req, camera, finalImage);

        long bboxPixels = Math.Max(0, sx1 - sx0) * (long)Math.Max(0, sy1 - sy0);
        Say("FASTSTAGE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
            + "\tEFFECTS ONLY outputDiff=" + sx0.ToString(CultureInfo.InvariantCulture) + "," + sy0.ToString(CultureInfo.InvariantCulture)
            + ".." + sx1.ToString(CultureInfo.InvariantCulture) + "," + sy1.ToString(CultureInfo.InvariantCulture)
            + " bboxPixels=" + bboxPixels.ToString(CultureInfo.InvariantCulture)
            + " effectsMs=" + effectsMs.ToString(CultureInfo.InvariantCulture)
            + " postDirtyMs=" + postMs.ToString(CultureInfo.InvariantCulture)
            + " cachedLightReplayMs=" + replayMs.ToString(CultureInfo.InvariantCulture)
            + " lightMs=0"
            + " finalizeDirtyMs=" + finalizeMs.ToString(CultureInfo.InvariantCulture)
            + " colorsDirtyMs=" + colorsMs.ToString(CultureInfo.InvariantCulture)
            + " diffScanMB=" + (diffBytesScanned / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture)
            + " totalMs=" + swTotal.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
        lock (Gate)
        {
            if (object.ReferenceEquals(ActiveRenderer, finalRenderer) || object.ReferenceEquals(ActiveRenderer, effectsRenderer) || object.ReferenceEquals(ActiveRenderer, postRenderer))
                ActiveRenderer = null;
        }
        return true;
    }

    private static bool TryRenderPropsIncremental(PreviewRequest req, int camera, CameraStageCache cache)
    {
        if (cache.AfterLayers == null || cache.AfterPreProps == null || cache.AfterEffects == null ||
            cache.AfterPostProps == null || cache.AfterLightStart == null || cache.AfterLight == null ||
            cache.FinalColored == null) return false;
        if (req.MinX < 0 || req.MinY < 0 || req.MaxX < req.MinX || req.MaxY < req.MinY) return false;

        var swTotal = System.Diagnostics.Stopwatch.StartNew();
        var incoming = Zygote.Clone();
        EditorRuntimeHelpers.RunLoadLevel(incoming, req.TxtPath);
        SetMovieGlobalIfPresent(incoming, "lvlPropOutput", new LingoNumber(0));

        // 0.3.493: every hot checkpoint after Layers contains the Effect list/state that existed
        // when that checkpoint was captured. If an Effects structural edit was coalesced with a
        // Props invalidation, do not execute RenderEffects/Light on that stale checkpoint. Let the
        // caller fall back to a fresh stock full-camera render for this revision.
        int currentEffectCount = GetEffectCount(incoming);
        string currentEffectStructure = GetEffectStructureSignature(incoming);
        if (cache.EffectCount != currentEffectCount ||
            !string.Equals(cache.EffectStructureSignature, currentEffectStructure, StringComparison.Ordinal))
        {
            Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                + "\tPROPS sees changed Effect structure -> STOCK FULL");
            return false;
        }

        // 0.3.462: do NOT graft a new prop list onto an old post-Layers runtime. The translated
        // renderrope path proved that some props retain per-room/per-render indexing state, and
        // mixing revisions can produce ArgumentOutOfRangeException. Rebuild only the cheap
        // pre-prop foundation (Start + SetupCamera + Layers) from THIS revision, then keep the
        // expensive unchanged Effects + Light as cached visual deltas below.
        var prepRenderer = new LevelRenderer(incoming, null, camera);
        lock (Gate) ActiveRenderer = prepRenderer;
        var swFoundation = System.Diagnostics.Stopwatch.StartNew();
        Invoke(prepRenderer, "RenderStart");
        Invoke(prepRenderer, "RenderSetupCamera", camera + 1);
        Invoke(prepRenderer, "RenderLayers");
        long foundationMs = swFoundation.ElapsedMilliseconds;
        var freshAfterLayers = incoming.Clone();
        var target = freshAfterLayers.Clone();

        const int propHaloTiles = 4;
        int rx0 = Math.Max(1, req.MinX - propHaloTiles);
        int ry0 = Math.Max(1, req.MinY - propHaloTiles);
        int rx1 = req.MaxX + propHaloTiles;
        int ry1 = req.MaxY + propHaloTiles;
        var stageRect = ComputeStagePixelRect(target, rx0, ry0, rx1, ry1);
        int sx0 = (int)stageRect.left, sy0 = (int)stageRect.top;
        int sx1 = (int)stageRect.right, sy1 = (int)stageRect.bottom;

        var renderer = new LevelRenderer(target, null, camera);
        lock (Gate) ActiveRenderer = renderer;
        Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
            + "\tISOLATED PROPS; fresh Layers foundation; rerun Effects exact; reuse Light; rerun Props rect="
            + req.MinX + "," + req.MinY + ".." + req.MaxX + "," + req.MaxY);

        var swPre = System.Diagnostics.Stopwatch.StartNew();
        Invoke(renderer, "RenderPropsPreEffects");
        long preMs = swPre.ElapsedMilliseconds;
        var newPre = target.Clone();
        CopyCurrentRoomSourceState(incoming, newPre);
        cache.AfterLayers = freshAfterLayers;

        // 0.3.488 correctness: prop renderTime is part of Drizzle's authored bake order.
        // A PreEffects prop must exist BEFORE RenderEffects, and changing/removing/moving it can
        // change the pixels produced by the effects stage. Replaying the old cached effect delta
        // was therefore not faithful (and also broke PreEffects <-> PostEffects switches).
        // Re-run RenderEffects from the current revision every time the PROPS subsystem changes.
        // PostEffects props are then drawn only after that freshly-rendered effects state.
        // Rain World's runtime only loads the finished room texture; this relationship has to be
        // resolved here, before Preview Runtime consumes the baked frame.
        var swReplay = System.Diagnostics.Stopwatch.StartNew();
        var effectsRenderer = new LevelRenderer(newPre, null, camera);
        lock (Gate) ActiveRenderer = effectsRenderer;
        Invoke(effectsRenderer, "RenderEffects");
        long replayEffectsMs = swReplay.ElapsedMilliseconds;
        var newEffects = newPre.Clone();
        CopyCurrentRoomSourceState(incoming, newEffects);
        CopyMovieGlobal(incoming, newEffects, "gPEprops");
        CopyMovieGlobal(incoming, newEffects, "gProps");
        CopyMovieGlobal(incoming, newEffects, "gMegaTrash");
        CopyMovieGlobal(incoming, newEffects, "gTrashPropOptions");

        var postRenderer = new LevelRenderer(newEffects, null, camera);
        lock (Gate) ActiveRenderer = postRenderer;
        var swPost = System.Diagnostics.Stopwatch.StartNew();
        Invoke(postRenderer, "RenderPropsPostEffects");
        long postMs = swPost.ElapsedMilliseconds;
        var newPost = newEffects.Clone();
        CopyCurrentRoomSourceState(incoming, newPost);

        // Keep the expensive Light/shadow result. Update only ordinary stage surfaces around the
        // prop; shadow buffers remain the cached exact ones until LIGHT itself is edited.
        var swLightReplay = System.Diagnostics.Stopwatch.StartNew();
        var newLightStart = PatchCheckpoint(cache.AfterPostProps, cache.AfterLightStart, newPost, sx0, sy0, sx1, sy1);
        CopyCurrentRoomSourceState(incoming, newLightStart);
        var finalRuntime = cache.AfterLight.Clone();
        CopyCurrentRoomSourceState(incoming, finalRuntime);
        RestoreStageRegionExclusive(newLightStart, finalRuntime, stageRect);
        long lightReplayMs = swLightReplay.ElapsedMilliseconds;

        cache.AfterPreProps = newPre;
        cache.AfterEffects = newEffects;
        cache.AfterPostProps = newPost;
        cache.AfterLightStart = newLightStart;
        cache.AfterLight = finalRuntime.Clone();
        cache.EffectsPrefix = null;
        cache.EffectsPrefixIndex = -1;
        cache.Revision = req.Revision;

        var finalRenderer = new LevelRenderer(finalRuntime, null, camera);
        lock (Gate) ActiveRenderer = finalRenderer;
        var finalClip = ComputeFinalDirtyRect(finalRuntime, req, propHaloTiles + 2);
        var swFinalize = System.Diagnostics.Stopwatch.StartNew();
        // 0.3.07 stays on the stable 0.3.06 Finalize path. Do not reintroduce unsafe clipping of
        // Finalize's temporary full-frame buffers.
        RenderFinalizeDirty(finalRenderer, finalRuntime, stageRect, finalClip);
        long finalizeMs = swFinalize.ElapsedMilliseconds;
        var swColors = System.Diagnostics.Stopwatch.StartNew();
        RenderColorsDirty(finalRenderer, finalRuntime, cache.FinalColored, finalClip);
        long colorsMs = swColors.ElapsedMilliseconds;
        Invoke(finalRenderer, "RenderFinished");

        var finalImage = finalRuntime.GetCastMember("finalImage")!.image!;
        cache.FinalColored = finalImage.duplicate();
        SaveAndAnnounceFast(req, camera, finalImage);
        Say("FASTSTAGE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
            + "\tPROPS foundationMs=" + foundationMs.ToString(CultureInfo.InvariantCulture)
            + " preMs=" + preMs.ToString(CultureInfo.InvariantCulture)
            + " effectsExactMs=" + replayEffectsMs.ToString(CultureInfo.InvariantCulture)
            + " postMs=" + postMs.ToString(CultureInfo.InvariantCulture)
            + " lightMs=0 lightReplayMs=" + lightReplayMs.ToString(CultureInfo.InvariantCulture)
            + " finalizeDirtyMs=" + finalizeMs.ToString(CultureInfo.InvariantCulture)
            + " colorsDirtyMs=" + colorsMs.ToString(CultureInfo.InvariantCulture)
            + " totalMs=" + swTotal.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));

        lock (Gate)
        {
            if (object.ReferenceEquals(ActiveRenderer, prepRenderer) || object.ReferenceEquals(ActiveRenderer, renderer) || object.ReferenceEquals(ActiveRenderer, effectsRenderer) || object.ReferenceEquals(ActiveRenderer, postRenderer) || object.ReferenceEquals(ActiveRenderer, finalRenderer))
                ActiveRenderer = null;
        }
        return true;
    }

    private static bool TryRenderLayersIncremental(PreviewRequest req, int camera, CameraStageCache cache)
    {
        if (!cache.LayersReady || cache.FinalColored == null)
            return false;
        if (req.MinX < 0 || req.MinY < 0 || req.MaxX < req.MinX || req.MaxY < req.MinY)
            return false;

        var swTotal = System.Diagnostics.Stopwatch.StartNew();

        // 0.3.05: subsystem-isolated Preview. GEOMETRY/TILES edits rerender RenderLayers only.
        // Props/Effects/Light are retained as their already-rendered visual contributions. This
        // deliberately prioritizes interactive Preview latency: those subsystems are refreshed
        // when the user edits them, rather than being transitively recomputed for every tile poke.
        var fresh = Zygote.Clone();
        EditorRuntimeHelpers.RunLoadLevel(fresh, req.TxtPath);
        SetMovieGlobalIfPresent(fresh, "lvlPropOutput", new LingoNumber(0));

        // 0.3.493: LAYERS/GEOMETRY/TILES replays cached Props+Effects+Light deltas. Those deltas
        // are only valid while the authored Effect structure is identical. This also protects
        // against a structural Effects edit being mis/coalesced into a layer-domain dispatch.
        int currentEffectCount = GetEffectCount(fresh);
        string currentEffectStructure = GetEffectStructureSignature(fresh);
        if (cache.EffectCount != currentEffectCount ||
            !string.Equals(cache.EffectStructureSignature, currentEffectStructure, StringComparison.Ordinal))
        {
            Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                + "\t" + req.DirtyStage + " sees changed Effect structure -> STOCK FULL");
            return false;
        }

        var freshRenderer = new LevelRenderer(fresh, null, camera);
        lock (Gate) ActiveRenderer = freshRenderer;

        // 0.3.460: RenderStart/SetupCamera are still exact, but RenderLayers is allowed to
        // rasterize only the edited stage rectangle. The partial result is merged into the
        // previous full AfterLayers checkpoint before downstream cached deltas are replayed.
        // This keeps the exact old layer pixels outside the dirty region while avoiding most
        // tile/geometry copyPixels work for a one-cell edit.
        const int replayHaloTiles = 6;
        var swLayers = System.Diagnostics.Stopwatch.StartNew();
        Invoke(freshRenderer, "RenderStart");
        Invoke(freshRenderer, "RenderSetupCamera", camera + 1);
        int rx0 = Math.Max(1, req.MinX - replayHaloTiles);
        int ry0 = Math.Max(1, req.MinY - replayHaloTiles);
        int rx1 = req.MaxX + replayHaloTiles;
        int ry1 = req.MaxY + replayHaloTiles;
        var stageRect = ComputeStagePixelRect(fresh, rx0, ry0, rx1, ry1);
        int sx0 = (int)stageRect.left, sy0 = (int)stageRect.top;
        int sx1 = (int)stageRect.right, sy1 = (int)stageRect.bottom;
        long dirtyStagePixels = Math.Max(0, sx1 - sx0) * (long)Math.Max(0, sy1 - sy0);
        bool useLayerClip = dirtyStagePixels > 0 && dirtyStagePixels < (2000L * 1200L * 3L / 5L);
        if (useLayerClip) LingoImage.RveSetLayerWriteClip(sx0, sy0, sx1, sy1);
        try
        {
            Invoke(freshRenderer, "RenderLayers");
        }
        finally
        {
            if (useLayerClip) LingoImage.RveClearLayerWriteClip();
        }
        long layersMs = swLayers.ElapsedMilliseconds;

        var oldLayers = cache.AfterLayers!;
        var partialLayers = fresh.Clone();
        var newLayers = MergeLayerCheckpointDirty(oldLayers, partialLayers, stageRect);
        CopyCurrentRoomSourceState(fresh, newLayers);

        var swReplay = System.Diagnostics.Stopwatch.StartNew();

        // Reapply each unchanged subsystem as a cached delta only inside the dirty region.
        // The COW-safe PatchCheckpoint keeps fresh Geometry/Tiles where a later stage did not
        // own the pixel, while retaining unchanged Props/Effects visual output where it did.
        var newPre = PatchCheckpoint(oldLayers, cache.AfterPreProps!, newLayers, sx0, sy0, sx1, sy1);
        CopyCurrentRoomSourceState(fresh, newPre);

        var newEffects = PatchCheckpoint(cache.AfterPreProps!, cache.AfterEffects!, newPre, sx0, sy0, sx1, sy1);
        CopyCurrentRoomSourceState(fresh, newEffects);

        var newPost = PatchCheckpoint(cache.AfterEffects!, cache.AfterPostProps!, newEffects, sx0, sy0, sx1, sy1);
        CopyCurrentRoomSourceState(fresh, newPost);

        var newLightStart = PatchCheckpoint(cache.AfterPostProps!, cache.AfterLightStart!, newPost, sx0, sy0, sx1, sy1);
        CopyCurrentRoomSourceState(fresh, newLightStart);

        // The full post-Light checkpoint contains the expensive shadow buffers. Keep those exact
        // buffers and replace only the ordinary layer/gradient/decal pixels in the edited region.
        // This makes "Geometry changed" mean Geometry changes; it does not spend 6s rebuilding
        // a Light stage the user did not touch.
        var finalRuntime = cache.AfterLight!.Clone();
        CopyCurrentRoomSourceState(fresh, finalRuntime);
        RestoreStageRegionExclusive(newLightStart, finalRuntime, stageRect);
        long replayMs = swReplay.ElapsedMilliseconds;

        cache.AfterLayers = newLayers;
        cache.AfterPreProps = newPre;
        cache.AfterEffects = newEffects;
        cache.AfterPostProps = newPost;
        cache.AfterLightStart = newLightStart;
        cache.AfterLight = finalRuntime.Clone();
        cache.EffectsPrefix = null;
        cache.EffectsPrefixIndex = -1;
        cache.Revision = req.Revision;

        var finalRenderer = new LevelRenderer(finalRuntime, null, camera);
        lock (Gate) ActiveRenderer = finalRenderer;

        // Finalize was ~3.3s by itself because it composited every 1400x800/2000x1200 surface.
        // Clip all Preview-only finalize writes to the edited region and splice the result into
        // the previous exact colored frame. Normal exporter/render is untouched.
        var finalClip = ComputeFinalDirtyRect(finalRuntime, req, replayHaloTiles + 8);
        var swFinalize = System.Diagnostics.Stopwatch.StartNew();
        RenderFinalizeDirty(finalRenderer, finalRuntime, stageRect, finalClip);
        long finalizeMs = swFinalize.ElapsedMilliseconds;

        var swColors = System.Diagnostics.Stopwatch.StartNew();
        RenderColorsDirty(finalRenderer, finalRuntime, cache.FinalColored, finalClip);
        long colorsMs = swColors.ElapsedMilliseconds;
        Invoke(finalRenderer, "RenderFinished");
        var finalImage = finalRuntime.GetCastMember("finalImage")!.image!;
        cache.FinalColored = finalImage.duplicate();
        SaveAndAnnounceFast(req, camera, finalImage);

        Say("CACHE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
            + "\tISOLATED " + req.DirtyStage + " only; DIRTY-LAYER-CLIP=" + useLayerClip.ToString() + "; cached Props+Effects+Light; SAFE camera-space Finalize; dirty Colors rect="
            + req.MinX + "," + req.MinY + ".." + req.MaxX + "," + req.MaxY);
        Say("FASTSTAGE\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture)
            + "\t" + req.DirtyStage
            + " layerClip=" + useLayerClip.ToString()
            + " layersDirtyMs=" + layersMs.ToString(CultureInfo.InvariantCulture)
            + " replayCachedMs=" + replayMs.ToString(CultureInfo.InvariantCulture)
            + " effectsMs=0 lightMs=0"
            + " finalizeDirtyMs=" + finalizeMs.ToString(CultureInfo.InvariantCulture)
            + " colorsDirtyMs=" + colorsMs.ToString(CultureInfo.InvariantCulture)
            + " totalMs=" + swTotal.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
        lock (Gate)
        {
            if (object.ReferenceEquals(ActiveRenderer, finalRenderer) || object.ReferenceEquals(ActiveRenderer, freshRenderer))
                ActiveRenderer = null;
        }
        return true;
    }

    private static LingoRuntime PatchCheckpointVisualExact(LingoRuntime oldBase, LingoRuntime oldStage, LingoRuntime freshBase, int x0, int y0, int x1, int y1)
    {
        var target = oldStage.Clone();
        for (int i = 0; i < 30; i++)
        {
            string n = i.ToString(CultureInfo.InvariantCulture);
            PatchLayerWhereStageDidNotOwnPixel(oldBase, oldStage, freshBase, target, "layer" + n, x0, y0, x1, y1);
            PatchLayerWhereStageDidNotOwnPixel(oldBase, oldStage, freshBase, target, "gradientA" + n, x0, y0, x1, y1);
            PatchLayerWhereStageDidNotOwnPixel(oldBase, oldStage, freshBase, target, "gradientB" + n, x0, y0, x1, y1);
            PatchLayerWhereStageDidNotOwnPixel(oldBase, oldStage, freshBase, target, "layer" + n + "dc", x0, y0, x1, y1);
        }
        PatchLayerWhereStageDidNotOwnPixel(oldBase, oldStage, freshBase, target, "rainBowMask", x0, y0, x1, y1);
        return target;
    }

    private static bool TryComputeStageVisualDiffRect(LingoRuntime beforeRt, LingoRuntime afterRt, out LingoRect rect, out long bytesScanned)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        bytesScanned = 0;
        for (int i = 0; i < 30; i++)
        {
            string n = i.ToString(CultureInfo.InvariantCulture);
            AccumulateImageDiffBounds(beforeRt, afterRt, "layer" + n, ref minX, ref minY, ref maxX, ref maxY, ref bytesScanned);
            AccumulateImageDiffBounds(beforeRt, afterRt, "gradientA" + n, ref minX, ref minY, ref maxX, ref maxY, ref bytesScanned);
            AccumulateImageDiffBounds(beforeRt, afterRt, "gradientB" + n, ref minX, ref minY, ref maxX, ref maxY, ref bytesScanned);
            AccumulateImageDiffBounds(beforeRt, afterRt, "layer" + n + "dc", ref minX, ref minY, ref maxX, ref maxY, ref bytesScanned);
        }
        AccumulateImageDiffBounds(beforeRt, afterRt, "rainBowMask", ref minX, ref minY, ref maxX, ref maxY, ref bytesScanned);
        if (maxX < minX || maxY < minY)
        {
            rect = new LingoRect(0, 0, 0, 0);
            return false;
        }
        rect = new LingoRect(Math.Clamp(minX, 0, 2000), Math.Clamp(minY, 0, 1200),
            Math.Clamp(maxX + 1, 0, 2000), Math.Clamp(maxY + 1, 0, 1200));
        return true;
    }

    private static void AccumulateImageDiffBounds(LingoRuntime beforeRt, LingoRuntime afterRt, string name,
        ref int minX, ref int minY, ref int maxX, ref int maxY, ref long bytesScanned)
    {
        var a = beforeRt.GetCastMember(name)?.image;
        var b = afterRt.GetCastMember(name)?.image;
        if (a == null && b == null) return;
        if (a == null || b == null || a.Width != b.Width || a.Height != b.Height || a.Depth != b.Depth)
        {
            var img = b ?? a!;
            minX = Math.Min(minX, 0); minY = Math.Min(minY, 0);
            maxX = Math.Max(maxX, Math.Min(1999, img.Width - 1));
            maxY = Math.Max(maxY, Math.Min(1199, img.Height - 1));
            return;
        }
        if (ReferenceEquals(a.RveBackingBuffer, b.RveBackingBuffer)) return;
        Span<byte> aa = a.ImageBufferNoPadding;
        Span<byte> bb = b.ImageBufferNoPadding;
        int n = Math.Min(aa.Length, bb.Length);
        bytesScanned += n;
        if (n == aa.Length && n == bb.Length && aa.SequenceEqual(bb)) return;

        int bpp = BytesPerPixel(a);
        int width = a.Width;
        int height = a.Height;
        int rowBytes = width * bpp;
        for (int y = 0; y < height; y++)
        {
            int off = y * rowBytes;
            if (off + rowBytes > aa.Length || off + rowBytes > bb.Length) break;
            var ar = aa.Slice(off, rowBytes);
            var br = bb.Slice(off, rowBytes);
            if (ar.SequenceEqual(br)) continue;

            int first = 0;
            while (first < rowBytes && ar[first] == br[first]) first++;
            int last = rowBytes - 1;
            while (last >= first && ar[last] == br[last]) last--;
            int lx = Math.Clamp(first / bpp, 0, width - 1);
            int rx = Math.Clamp(last / bpp, 0, width - 1);
            minX = Math.Min(minX, lx); minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, rx); maxY = Math.Max(maxY, y);
        }
    }

    private static LingoRect ExpandStageRect(LingoRect rect, int pixels)
    {
        int l = Math.Clamp((int)Math.Floor(rect.left.DecimalValue) - pixels, 0, 2000);
        int t = Math.Clamp((int)Math.Floor(rect.top.DecimalValue) - pixels, 0, 1200);
        int r = Math.Clamp((int)Math.Ceiling(rect.right.DecimalValue) + pixels, l, 2000);
        int b = Math.Clamp((int)Math.Ceiling(rect.bottom.DecimalValue) + pixels, t, 1200);
        return new LingoRect(l, t, r, b);
    }

    private static LingoRect ComputeFinalDirtyRectFromStage(LingoRect stageRect, int haloPixels)
    {
        int l = Math.Clamp((int)Math.Floor(stageRect.left.DecimalValue) - 300 - haloPixels, 0, 1400);
        int t = Math.Clamp((int)Math.Floor(stageRect.top.DecimalValue) - 200 - haloPixels, 0, 800);
        int r = Math.Clamp((int)Math.Ceiling(stageRect.right.DecimalValue) - 300 + haloPixels, 0, 1400);
        int b = Math.Clamp((int)Math.Ceiling(stageRect.bottom.DecimalValue) - 200 + haloPixels, 0, 800);
        if (r <= l || b <= t) return new LingoRect(0, 0, 0, 0);
        return new LingoRect(l, t, r, b);
    }

    private static void RenderFinalizeDirty(LevelRenderer renderer, LingoRuntime runtime, LingoRect stageClip, LingoRect finalClip, bool allowFinalSpaceClip = true)
    {
        int fl = Math.Clamp((int)Math.Floor(finalClip.left.DecimalValue), 0, 1400);
        int ft = Math.Clamp((int)Math.Floor(finalClip.top.DecimalValue), 0, 800);
        int fr = Math.Clamp((int)Math.Ceiling(finalClip.right.DecimalValue), fl, 1400);
        int fb = Math.Clamp((int)Math.Ceiling(finalClip.bottom.DecimalValue), ft, 800);
        bool fullFinal = fl <= 0 && ft <= 0 && fr >= 1400 && fb >= 800;
        if (!allowFinalSpaceClip || fullFinal)
        {
            Invoke(renderer, "RenderFinalize");
            return;
        }

        // 0.3.459: only camera-space output writes are clipped. Finalize's 2000x1200 and
        // 2300x1500 stage/dump dependency images remain FULL, fixing the corruption boundary
        // that made the old 0.3.05 clip unsafe. We only avoid full-frame 1400x800 compositing,
        // then RenderColorsDirty splices this exact dirty area into the previous exact frame.
        int sl = Math.Clamp((int)Math.Floor(stageClip.left.DecimalValue), 0, 2000);
        int st = Math.Clamp((int)Math.Floor(stageClip.top.DecimalValue), 0, 1200);
        int sr = Math.Clamp((int)Math.Ceiling(stageClip.right.DecimalValue), sl, 2000);
        int sb = Math.Clamp((int)Math.Ceiling(stageClip.bottom.DecimalValue), st, 1200);
        LingoImage.RveSetWriteClips(sl, st, sr, sb, fl, ft, fr, fb);
        try
        {
            Invoke(renderer, "RenderFinalize");
        }
        finally
        {
            LingoImage.RveClearWriteClips();
        }
    }

    private static LingoRuntime MergeLayerCheckpointDirty(LingoRuntime oldLayers, LingoRuntime partialLayers, LingoRect rect)
    {
        var merged = oldLayers.Clone();
        int x0 = (int)rect.left, y0 = (int)rect.top, x1 = (int)rect.right, y1 = (int)rect.bottom;
        for (int i = 0; i < 30; i++)
        {
            string n = i.ToString(CultureInfo.InvariantCulture);
            CopyRectImage(partialLayers, merged, "layer" + n, x0, y0, x1, y1);
            CopyRectImage(partialLayers, merged, "gradientA" + n, x0, y0, x1, y1);
            CopyRectImage(partialLayers, merged, "gradientB" + n, x0, y0, x1, y1);
            CopyRectImage(partialLayers, merged, "layer" + n + "dc", x0, y0, x1, y1);
        }
        CopyRectImage(partialLayers, merged, "rainBowMask", x0, y0, x1, y1);
        return merged;
    }

    private static LingoRuntime PatchCheckpoint(LingoRuntime oldBase, LingoRuntime oldStage, LingoRuntime freshBase, int x0, int y0, int x1, int y1)
    {
        var target = oldStage.Clone();
        for (int i = 0; i < 30; i++)
        {
            PatchLayerWhereStageDidNotOwnPixel(oldBase, oldStage, freshBase, target, "layer" + i.ToString(CultureInfo.InvariantCulture), x0, y0, x1, y1);
            CopyRectImage(freshBase, target, "gradientA" + i.ToString(CultureInfo.InvariantCulture), x0, y0, x1, y1);
            CopyRectImage(freshBase, target, "gradientB" + i.ToString(CultureInfo.InvariantCulture), x0, y0, x1, y1);
            CopyRectImage(freshBase, target, "layer" + i.ToString(CultureInfo.InvariantCulture) + "dc", x0, y0, x1, y1);
        }
        CopyRectImage(freshBase, target, "rainBowMask", x0, y0, x1, y1);
        return target;
    }

    private static void PatchLayerWhereStageDidNotOwnPixel(LingoRuntime oldBaseRt, LingoRuntime oldStageRt, LingoRuntime freshRt, LingoRuntime targetRt, string name, int x0, int y0, int x1, int y1)
    {
        var oldBase = oldBaseRt.GetCastMember(name)?.image;
        var oldStage = oldStageRt.GetCastMember(name)?.image;
        var fresh = freshRt.GetCastMember(name)?.image;
        var targetMember = targetRt.GetCastMember(name);
        if (oldBase == null || oldStage == null || fresh == null || targetMember?.image == null) return;
        if (oldBase.Width != oldStage.Width || oldBase.Height != oldStage.Height || oldBase.Width != fresh.Width || oldBase.Height != fresh.Height) return;

        var target = oldStage.duplicate();
        targetMember.image = target;
        Span<byte> a = oldBase.ImageBufferNoPadding;
        Span<byte> b = oldStage.ImageBufferNoPadding;
        Span<byte> f = fresh.ImageBufferNoPadding;
        Span<byte> d = target.ImageBufferNoPadding;
        bool writable = false;
        int bpp = BytesPerPixel(oldBase);
        int width = oldBase.Width;
        int xx0 = Math.Clamp(x0, 0, width);
        int yy0 = Math.Clamp(y0, 0, oldBase.Height);
        int xx1 = Math.Clamp(x1, 0, width);
        int yy1 = Math.Clamp(y1, 0, oldBase.Height);
        for (int y = yy0; y < yy1; y++)
        {
            int row = y * width;
            for (int x = xx0; x < xx1; x++)
            {
                int off = (row + x) * bpp;
                bool stageOwned = false;
                for (int k = 0; k < bpp; k++)
                {
                    if (a[off + k] != b[off + k]) { stageOwned = true; break; }
                }
                if (stageOwned) continue;

                bool differs = false;
                for (int k = 0; k < bpp; k++)
                {
                    if (d[off + k] != f[off + k]) { differs = true; break; }
                }
                if (!differs) continue;
                if (!writable)
                {
                    target.RveEnsureWritable();
                    d = target.ImageBufferNoPadding;
                    writable = true;
                }
                for (int k = 0; k < bpp; k++) d[off + k] = f[off + k];
            }
        }
    }

    private static void CopyRectImage(LingoRuntime sourceRt, LingoRuntime targetRt, string name, int x0, int y0, int x1, int y1)
    {
        var src = sourceRt.GetCastMember(name)?.image;
        var member = targetRt.GetCastMember(name);
        var old = member?.image;
        if (src == null || old == null || member == null) return;
        if (src.Width != old.Width || src.Height != old.Height || src.Depth != old.Depth) return;
        var dst = old.duplicate();
        member.image = dst;
        Span<byte> sBuf = src.ImageBufferNoPadding;
        Span<byte> dBuf = dst.ImageBufferNoPadding;
        int bpp = BytesPerPixel(src);
        int width = src.Width;
        int xx0 = Math.Clamp(x0, 0, width);
        int yy0 = Math.Clamp(y0, 0, src.Height);
        int xx1 = Math.Clamp(x1, 0, width);
        int yy1 = Math.Clamp(y1, 0, src.Height);
        int bytesPerRow = Math.Max(0, xx1 - xx0) * bpp;
        bool needsWrite = false;
        for (int y = yy0; y < yy1 && !needsWrite; y++)
        {
            int off = (y * width + xx0) * bpp;
            needsWrite = !sBuf.Slice(off, bytesPerRow).SequenceEqual(dBuf.Slice(off, bytesPerRow));
        }
        if (!needsWrite) return;
        dst.RveEnsureWritable();
        dBuf = dst.ImageBufferNoPadding;
        for (int y = yy0; y < yy1; y++)
        {
            int off = (y * width + xx0) * bpp;
            sBuf.Slice(off, bytesPerRow).CopyTo(dBuf.Slice(off, bytesPerRow));
        }
    }

    private static int BytesPerPixel(LingoImage image)
    {
        if (image.Depth == 32) return 4;
        if (image.Depth == 16) return 2;
        if (image.Depth == 33 || image.Depth == 8) return 1;
        return Math.Max(1, image.ImageBufferNoPadding.Length / Math.Max(1, image.Width * image.Height));
    }

    private static string ImageFingerprint(LingoImage? image)
    {
        if (image == null) return "null";
        try
        {
            Span<byte> data = image.ImageBufferNoPadding;
            // Fast FNV-1a over a deterministic sample plus dimensions. This is diagnostics only;
            // enough to prove whether the CURRENT edited lightmap reached Drizzle.
            uint h = 2166136261u;
            int step = Math.Max(1, data.Length / 8192);
            for (int i = 0; i < data.Length; i += step)
            {
                h ^= data[i];
                h *= 16777619u;
            }
            h ^= (uint)image.Width; h *= 16777619u;
            h ^= (uint)image.Height; h *= 16777619u;
            return image.Width.ToString(CultureInfo.InvariantCulture) + "x" + image.Height.ToString(CultureInfo.InvariantCulture) + ":" + h.ToString("X8", CultureInfo.InvariantCulture);
        }
        catch { return "error"; }
    }

    private static void CopyCastImage(LingoRuntime source, LingoRuntime target, string name)
    {
        var src = source.GetCastMember(name)?.image;
        var dstMember = target.GetCastMember(name);
        if (src != null && dstMember != null) dstMember.image = src.DuplicateShared();
    }

    private static void RefreshActiveLightOnly(LingoRuntime runtime)
    {
        dynamic movie = runtime.MovieScriptInstance;
        var light = runtime.GetCastMember("lightImage")?.image ?? throw new InvalidOperationException("lightImage missing");
        var black = runtime.GetCastMember("blackOutImg2")?.image ?? throw new InvalidOperationException("blackOutImg2 missing");
        var activeMember = runtime.GetCastMember("activeLightImage") ?? throw new InvalidOperationException("activeLightImage missing");
        var active = LingoImage.CreateSharedBlank(2300, 1500, 1);
        active.setpixel(0, 0, new LingoColor(0, 0, 0));
        active.setpixel(2299, 1499, new LingoColor(0, 0, 0));
        var inverse = light.makesilhouette(new LingoNumber(1));
        var cam = (LingoPoint)movie.gRenderCameraTilePos;
        int ox = (int)cam.loch * 20 + 150;
        int oy = (int)cam.locv * 20 + 150;
        active.copypixels(inverse, new LingoRect(ox, oy, ox + 2300, oy + 1500), new LingoRect(0, 0, 2300, 1500));
        var ink = new LingoPropertyList();
        ink.setaprop(new LingoSymbol("ink"), new LingoNumber(36));
        ink.setaprop(new LingoSymbol("color"), new LingoColor(255, 255, 255));
        active.copypixels(black, new LingoRect(150, 150, 2150, 1350), new LingoRect(0, 0, 2000, 1200), ink);
        activeMember.image = active;
        SetMovieGlobalIfPresent(runtime, "DRActiveLight", active);
        SetMovieGlobalIfPresent(runtime, "c", new LingoNumber(0));
        SetMovieGlobalIfPresent(runtime, "keepLooping", new LingoNumber(1));
        SetMovieGlobalIfPresent(runtime, "pos", new LingoPoint(0, 0));
    }

    private static int GetLightDirtyHaloTiles(LingoRuntime runtime)
    {
        try { dynamic movie = runtime.MovieScriptInstance; int flatness = Math.Max(0, (int)movie.gLightEProps.flatness); return Math.Clamp((flatness + 19) / 20 + 4, 4, 24); }
        catch { return 8; }
    }

    private static LingoRect ComputeStagePixelRect(LingoRuntime runtime, int minX, int minY, int maxX, int maxY)
    {
        dynamic movie = runtime.MovieScriptInstance;
        var cam = (LingoPoint)movie.gRenderCameraTilePos;
        int cx = (int)cam.loch, cy = (int)cam.locv;
        int l = Math.Clamp((minX - cx) * 20, 0, 2000), tt = Math.Clamp((minY - cy) * 20, 0, 1200);
        int r = Math.Clamp((maxX + 1 - cx) * 20, 0, 2000), b = Math.Clamp((maxY + 1 - cy) * 20, 0, 1200);
        return new LingoRect(l, tt, Math.Max(l, r), Math.Max(tt, b));
    }

    private static LingoRect ComputeFinalDirtyRect(LingoRuntime runtime, PreviewRequest req, int haloTiles)
    {
        if (req.MinX < 0 || req.MinY < 0 || req.MaxX < req.MinX || req.MaxY < req.MinY) return new LingoRect(0, 0, 1400, 800);
        var stage = ComputeStagePixelRect(runtime, Math.Max(1, req.MinX - haloTiles), Math.Max(1, req.MinY - haloTiles), req.MaxX + haloTiles, req.MaxY + haloTiles);
        int l = Math.Clamp((int)stage.left - 300, 0, 1400), tt = Math.Clamp((int)stage.top - 200, 0, 800);
        int r = Math.Clamp((int)stage.right - 300, 0, 1400), b = Math.Clamp((int)stage.bottom - 200, 0, 800);
        if (r <= l || b <= tt) return new LingoRect(0, 0, 1400, 800);
        return new LingoRect(l, tt, r, b);
    }

    private static void RenderColorsDirty(LevelRenderer renderer, LingoRuntime runtime, LingoImage? previousColored, LingoRect clip)
    {
        if (previousColored == null || ((int)clip.left <= 0 && (int)clip.top <= 0 && (int)clip.right >= 1400 && (int)clip.bottom >= 800)) { Invoke(renderer, "RenderColors"); return; }
        var member = runtime.GetCastMember("finalImage") ?? throw new InvalidOperationException("finalImage missing");
        var raw = member.image ?? throw new InvalidOperationException("finalImage image missing");
        var composite = previousColored.duplicate();
        composite.copypixels(raw, clip, clip);
        member.image = composite;
        LevelRenderer.RveColorClipEnabled = true;
        LevelRenderer.RveColorMinX = (int)clip.left; LevelRenderer.RveColorMinY = (int)clip.top;
        LevelRenderer.RveColorMaxX = (int)clip.right; LevelRenderer.RveColorMaxY = (int)clip.bottom;
        try { Invoke(renderer, "RenderColors"); } finally { LevelRenderer.RveColorClipEnabled = false; }
    }

    private static void RestoreStageRegionExclusive(LingoRuntime sourceRt, LingoRuntime targetRt, LingoRect rect)
    {
        int x0=(int)rect.left, y0=(int)rect.top, x1=(int)rect.right, y1=(int)rect.bottom;
        for (int i=0;i<30;i++) {
            CopyRectImageExclusive(sourceRt,targetRt,"layer"+i,x0,y0,x1,y1);
            CopyRectImageExclusive(sourceRt,targetRt,"gradientA"+i,x0,y0,x1,y1);
            CopyRectImageExclusive(sourceRt,targetRt,"gradientB"+i,x0,y0,x1,y1);
            CopyRectImageExclusive(sourceRt,targetRt,"layer"+i+"dc",x0,y0,x1,y1);
        }
        CopyRectImageExclusive(sourceRt,targetRt,"rainBowMask",x0,y0,x1,y1);
    }

    private static void CopyRectImageExclusive(LingoRuntime sourceRt, LingoRuntime targetRt, string name, int x0, int y0, int x1, int y1)
    {
        var src=sourceRt.GetCastMember(name)?.image; var dst=targetRt.GetCastMember(name)?.image;
        if (src==null || dst==null || src.Width!=dst.Width || src.Height!=dst.Height || src.Depth!=dst.Depth) return;
        if (ReferenceEquals(src.RveBackingBuffer, dst.RveBackingBuffer)) return;
        int bpp=BytesPerPixel(src), width=src.Width, xx0=Math.Clamp(x0,0,width), yy0=Math.Clamp(y0,0,src.Height), xx1=Math.Clamp(x1,0,width), yy1=Math.Clamp(y1,0,src.Height);
        int n=Math.Max(0,xx1-xx0)*bpp; var sb=src.ImageBufferNoPadding; var db=dst.ImageBufferNoPadding;
        bool needsWrite=false;
        for(int y=yy0;y<yy1 && !needsWrite;y++){ int off=(y*width+xx0)*bpp; needsWrite=!sb.Slice(off,n).SequenceEqual(db.Slice(off,n)); }
        if(!needsWrite) return;
        dst.RveEnsureWritable(); db=dst.ImageBufferNoPadding;
        for(int y=yy0;y<yy1;y++){ int off=(y*width+xx0)*bpp; sb.Slice(off,n).CopyTo(db.Slice(off,n)); }
    }

    private static LingoPropertyList? BuildEffectsRegionSlice(LingoRuntime runtime, int startZero, int count, int minX, int minY, int maxX, int maxY)
    {
        var props = BuildEffectsSlice(runtime, startZero, count); if (props == null) return null;
        try {
            if (!props.Dict.TryGetValue("effects", out dynamic? raw) || raw is not LingoList effects) return props;
            foreach (var obj in effects.List) {
                if (obj is not LingoPropertyList effect) continue;
                if (!effect.Dict.TryGetValue("mtrx", out dynamic? rawMatrix) || rawMatrix is not LingoList matrix) continue;
                for (int x=0;x<matrix.List.Count;x++) {
                    if (matrix.List[x] is not LingoList col) continue; int gx=x+1;
                    for(int y=0;y<col.List.Count;y++){ int gy=y+1; if(gx<minX||gx>maxX||gy<minY||gy>maxY) col.List[y]=new LingoNumber(0); }
                }
            }
        } catch { }
        return props;
    }

    private static int GetEffectCount(LingoRuntime runtime)
    {
        try
        {
            object movie = runtime.MovieScriptInstance;
            FieldInfo? f = movie.GetType().GetField("gEEprops", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (f?.GetValue(movie) is LingoPropertyList props && props.Dict.TryGetValue("effects", out dynamic? raw) && raw is LingoList list)
                return list.List.Count;
        }
        catch { }
        return 0;
    }

    private static string GetEffectStructureSignature(LingoRuntime runtime)
    {
        try
        {
            object movie = runtime.MovieScriptInstance;
            FieldInfo? f = movie.GetType().GetField("gEEprops", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (f?.GetValue(movie) is not LingoPropertyList props) return string.Empty;
            if (!props.Dict.TryGetValue("effects", out dynamic? raw) || raw is not LingoList effects) return string.Empty;

            var sb = new StringBuilder(Math.Max(32, effects.List.Count * 48));
            sb.Append(effects.List.Count.ToString(CultureInfo.InvariantCulture)).Append('|');
            for (int i = 0; i < effects.List.Count; i++)
            {
                if (effects.List[i] is not LingoPropertyList effect)
                {
                    sb.Append("<non-effect>;");
                    continue;
                }

                AppendEffectStructureValue(sb, effect, "nm");
                AppendEffectStructureValue(sb, effect, "tp");
                AppendEffectStructureValue(sb, effect, "crossScreen");
                AppendEffectStructureValue(sb, effect, "repeats");
                AppendEffectStructureValue(sb, effect, "affectOpenAreas");
                AppendEffectStructureValue(sb, effect, "Options");
                sb.Append(';');
            }
            return sb.ToString();
        }
        catch
        {
            // Failure to fingerprint must be correctness-first: force stock full render instead
            // of claiming an old stage checkpoint is compatible with the current effect list.
            return "<unavailable>";
        }
    }

    private static void AppendEffectStructureValue(StringBuilder sb, LingoPropertyList effect, string key)
    {
        sb.Append(key).Append('=');
        if (effect.Dict.TryGetValue(key, out dynamic? value) && value != null)
            sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        sb.Append('|');
    }

    private static LingoPropertyList? BuildEffectsSlice(LingoRuntime runtime, int startZero, int count)
    {
        try
        {
            object movie = runtime.MovieScriptInstance;
            FieldInfo? f = movie.GetType().GetField("gEEprops", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (f?.GetValue(movie) is not LingoPropertyList source) return null;
            if (!source.Dict.TryGetValue("effects", out dynamic? raw) || raw is not LingoList full) return null;
            int start = Math.Clamp(startZero, 0, full.List.Count);
            int end = Math.Clamp(start + Math.Max(0, count), start, full.List.Count);
            var slice = new LingoList(end - start);
            for (int i = start; i < end; i++)
                slice.Add(LingoList.DuplicateIfList(full.List[i]));
            var props = source.duplicate();
            props.setaprop(new LingoSymbol("effects"), slice);
            return props;
        }
        catch
        {
            return null;
        }
    }

    // A replayed stage carries expensive rendered images from the previous revision, but
    // room-source globals must always come from the CURRENT snapshot.  In particular, Finalize
    // reads gLEProps.matrix directly for geometry-dependent shortcut holes.  Keeping the old
    // Movie globals made a freshly rendered Geometry edit disappear again during Finalize.
    private static void CopyCurrentRoomSourceState(LingoRuntime source, LingoRuntime target)
    {
        string[] fields = new string[]
        {
            "gLEProps", "gTEprops", "gEEprops", "gLightEProps", "gLEVEL", "gLOprops",
            "gCameraProps", "gEnvEditorProps", "gPEprops", "gEffects", "gCustomEffects",
            "gLoadedName", "gCurrentRenderCamera", "gRenderCameraPixelPos", "gRenderCameraTilePos",
            "gGradientImages", "gAnyDecals", "gDecalColors"
        };
        for (int i = 0; i < fields.Length; i++) CopyMovieGlobal(source, target, fields[i]);
    }

    private static void CopyMovieGlobal(LingoRuntime source, LingoRuntime target, string fieldName)
    {
        object srcMovie = source.MovieScriptInstance;
        object dstMovie = target.MovieScriptInstance;
        FieldInfo? f = srcMovie.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (f == null) return;
        f.SetValue(dstMovie, f.GetValue(srcMovie));
    }

    private static void SetMovieGlobalIfPresent(LingoRuntime target, string fieldName, object value)
    {
        try
        {
            object movie = target.MovieScriptInstance;
            Type type = movie.GetType();
            FieldInfo? field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null)
            {
                field.SetValue(movie, value);
                return;
            }
            PropertyInfo? prop = type.GetProperty(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop != null && prop.CanWrite) prop.SetValue(movie, value);
        }
        catch
        {
            // Optional Preview-only optimization. Never fail a render if an upstream generated
            // MovieScript changes the shape/type of this global.
        }
    }

    private static void Invoke(LevelRenderer renderer, string name, params object[] args)
    {
        MethodInfo? m = typeof(LevelRenderer).GetMethod(name, PrivateInstance);
        if (m == null) throw new MissingMethodException(typeof(LevelRenderer).FullName, name);
        try
        {
            m.Invoke(renderer, args);
        }
        catch (TargetInvocationException tie) when (tie.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
            throw;
        }
    }

    private static void PublishOfficialFile(PreviewRequest req, int camera, string sourcePath)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Drizzle finished without official camera PNG", sourcePath);
        string dir = Path.Combine(req.OutDir, "camera_" + camera.ToString("00", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "official_final.png");
        string tmp = path + ".tmp.png";
        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        File.Copy(sourcePath, tmp, true);
        File.Move(tmp, path, true);
        Say("FRAME\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture) + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(path)));
    }

    private static void SaveAndAnnounceFast(PreviewRequest req, int camera, LingoImage image)
    {
        // Incremental live transport does not need PNG compression. BMP is uncompressed,
        // quick to write, and System.Drawing decodes it directly in the editor. Full renders
        // keep the existing PNG path so persistent .re preview cache remains PNG-compatible.
        string dir = Path.Combine(req.OutDir, "camera_" + camera.ToString("00", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "official_final_live.bmp");
        string tmp = path + ".tmp.bmp";
        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        using (var outImage = image.GetImgSharpImage()) outImage.Save(tmp, new BmpEncoder());
        File.Move(tmp, path, true);
        Say("FRAME\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture) + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(path)));
    }

    private static void SaveAndAnnounce(PreviewRequest req, int camera, LingoImage image)
    {
        string dir = Path.Combine(req.OutDir, "camera_" + camera.ToString("00", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "official_final.png");
        string tmp = path + ".tmp.png";
        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        using (var outImage = image.GetImgSharpImage()) outImage.SaveAsPng(tmp);
        File.Move(tmp, path, true);
        Say("FRAME\t" + req.Revision.ToString(CultureInfo.InvariantCulture) + "\t" + camera.ToString(CultureInfo.InvariantCulture) + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(path)));
    }
}
