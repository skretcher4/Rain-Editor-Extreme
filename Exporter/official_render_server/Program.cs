using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Drizzle.Lingo.Runtime;
using Drizzle.Logic;
using Drizzle.Logic.Rendering;
using Drizzle.Ported;

internal static class Program
{
    private const string ServerVersion = "0.3.675-official-daemon-v10";
    private static readonly object RenderGate = new();
    private static readonly object ActiveGate = new();
    private static readonly object RendererGate = new();
    private static string ActiveRequest = string.Empty;
    private static LevelRenderer? ActiveRenderer;
    private static TcpListener? Listener;
    private static volatile bool Quit;
    private static volatile bool HasCompletedRender;
    private static long LastActivityTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
    private static readonly TimeSpan PostRenderIdleTimeout = TimeSpan.FromSeconds(10);
    private static LingoRuntime Zygote = null!;

    private static string Decode(string s) => Encoding.UTF8.GetString(Convert.FromBase64String(s));

    public static int Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("Usage: REX.OfficialRenderServer <DrizzleDataRoot> <statePath> <token> <proofTag>");
            return 2;
        }

        string dataRoot = Path.GetFullPath(args[0]);
        string statePath = Path.GetFullPath(args[1]);
        string token = args[2];
        string proofTag = args[3];
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        Directory.CreateDirectory(Path.Combine(dataRoot, "Levels"));

        Environment.SetEnvironmentVariable("RVE_PREVIEW_FINAL_ONLY", "1");
        LingoRuntime.MovieBasePath = dataRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        LingoRuntime.CastPath = Path.Combine(dataRoot, "Cast");
        SixLabors.ImageSharp.Configuration.Default.PreferContiguousImageBuffers = true;

        Zygote = new LingoRuntime(typeof(MovieScript).Assembly);
        Zygote.Init();
        EditorRuntimeHelpers.RunStartup(Zygote);

        try
        {
            Listener = new TcpListener(IPAddress.Loopback, 0);
            Listener.Start(16);
            int port = ((IPEndPoint)Listener.LocalEndpoint).Port;
            var state = new
            {
                schema = "REX.OfficialRenderDaemon/2",
                version = ServerVersion,
                pid = Environment.ProcessId,
                port,
                token,
                proof = proofTag,
                dataRoot,
                startedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            };
            string tmp = statePath + ".tmp-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            File.WriteAllText(tmp, JsonSerializer.Serialize(state), new UTF8Encoding(false));
            File.Move(tmp, statePath, true);
            Console.Error.WriteLine("OFFICIAL_DAEMON_READY port=" + port.ToString(CultureInfo.InvariantCulture));
            Console.Error.Flush();

            var idleThread = new Thread(IdleShutdownLoop)
            {
                IsBackground = true,
                Name = "REX Official Render Idle Shutdown"
            };
            idleThread.Start();

            while (!Quit)
            {
                TcpClient client;
                try { client = Listener.AcceptTcpClient(); }
                catch (SocketException) when (Quit) { break; }
                catch (ObjectDisposedException) when (Quit) { break; }

                var thread = new Thread(() => HandleClient(client, token, proofTag))
                {
                    IsBackground = true,
                    Name = "REX Official Render Client"
                };
                thread.Start();
            }
            return 0;
        }
        finally
        {
            try { Listener?.Stop(); } catch { }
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

    private static void HandleClient(TcpClient client, string token, string proofTag)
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
                TouchActivity();
                writer.WriteLine("PONG\t" + ServerVersion + "\t" + proofTag);
                return;
            }
            if (string.Equals(kind, "SHUTDOWN", StringComparison.Ordinal))
            {
                Quit = true;
                CancelActive();
                writer.WriteLine("BYE");
                try { Listener?.Stop(); } catch { }
                return;
            }
            if (string.Equals(kind, "CANCEL", StringComparison.Ordinal))
            {
                string requestId = p.Length >= 3 ? p[2] : string.Empty;
                bool matches;
                lock (ActiveGate)
                    matches = string.IsNullOrEmpty(requestId) || string.Equals(requestId, ActiveRequest, StringComparison.Ordinal);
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
            TouchActivity();
            int cameras = Math.Max(1, int.Parse(p[3], CultureInfo.InvariantCulture));
            string txt = Decode(p[4]);
            lock (RenderGate)
            {
                lock (ActiveGate) ActiveRequest = req;
                try { RenderRequest(req, cameras, txt, writer); }
                finally
                {
                    lock (ActiveGate)
                    {
                        if (string.Equals(ActiveRequest, req, StringComparison.Ordinal)) ActiveRequest = string.Empty;
                    }
                    HasCompletedRender = true;
                    TouchActivity();
                }
            }
        }
    }

    private static string[] ReadEffectNames(MovieScript movie)
    {
        try
        {
            var effects = (LingoList)movie.gEEprops.effects;
            return effects.List.Select(e => (string)((dynamic)e!).nm).ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string EffectNameForRawIndex(string[] names, int rawIndex)
    {
        if (rawIndex >= 1 && rawIndex <= names.Length) return names[rawIndex - 1];
        if (rawIndex >= 0 && rawIndex < names.Length) return names[rawIndex];
        return string.Empty;
    }

    private static string EncodeText(string value) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));

    private static void RenderRequest(string requestId, int cameras, string txtPath, StreamWriter writer)
    {
        var total = System.Diagnostics.Stopwatch.StartNew();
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
                var loadSw = System.Diagnostics.Stopwatch.StartNew();
                var runtime = Zygote.Clone();
                EditorRuntimeHelpers.RunLoadLevel(runtime, txtPath);
                var movie = (MovieScript)runtime.MovieScriptInstance;
                movie.gPrioCam = camera + 1;
                writer.WriteLine("OFFICIAL_LOAD\t" + requestId + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                    + "\t" + loadSw.Elapsed.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture));

                var renderer = new LevelRenderer(runtime, null, camera);
                lock (RendererGate) ActiveRenderer = renderer;
                RenderStage? lastStage = null;
                var stageSw = System.Diagnostics.Stopwatch.StartNew();
                string[] effectNames = ReadEffectNames(movie);
                int activeEffectRaw = int.MinValue;
                int activeEffectVert = 0;
                System.Diagnostics.Stopwatch? effectSw = null;

                void FlushEffectTiming()
                {
                    if (effectSw == null || activeEffectRaw == int.MinValue) return;
                    string effectName = EffectNameForRawIndex(effectNames, activeEffectRaw);
                    writer.WriteLine("OFFICIAL_EFFECT\t" + requestId + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                        + "\t" + activeEffectRaw.ToString(CultureInfo.InvariantCulture)
                        + "\t" + activeEffectVert.ToString(CultureInfo.InvariantCulture)
                        + "\t" + effectSw.Elapsed.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture)
                        + "\t" + EncodeText(effectName));
                    effectSw = null;
                }

                Action<int, int> effectHandler = (rawIndex, vert) =>
                {
                    FlushEffectTiming();
                    activeEffectRaw = rawIndex;
                    activeEffectVert = vert;
                    effectSw = System.Diagnostics.Stopwatch.StartNew();
                };

                Action<RenderStatus> handler = status =>
                {
                    if (status.Stage.Stage == lastStage) return;
                    if (lastStage != null)
                    {
                        if (lastStage == RenderStage.RenderEffects) FlushEffectTiming();
                        writer.WriteLine("OFFICIAL_STAGE\t" + requestId + "\t" + camera.ToString(CultureInfo.InvariantCulture)
                            + "\t" + lastStage.Value.ToString() + "\t" + stageSw.Elapsed.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture));
                    }
                    lastStage = status.Stage.Stage;
                    stageSw.Restart();
                };
                renderer.RexEffectChanged += effectHandler;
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
                    FlushEffectTiming();
                    renderer.RexEffectChanged -= effectHandler;
                    renderer.StatusChanged -= handler;
                    lock (RendererGate)
                    {
                        if (ReferenceEquals(ActiveRenderer, renderer)) ActiveRenderer = null;
                    }
                }

                string officialPath = Path.Combine(levels, $"{movie.gLoadedName}_{camera + 1}.png");
                if (!File.Exists(officialPath)) throw new FileNotFoundException("Official Drizzle camera PNG was not produced.", officialPath);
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

    private static void TouchActivity()
    {
        Interlocked.Exchange(ref LastActivityTimestamp, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    private static void IdleShutdownLoop()
    {
        while (!Quit)
        {
            Thread.Sleep(1000);
            if (!HasCompletedRender) continue;

            bool active;
            lock (ActiveGate) active = !string.IsNullOrEmpty(ActiveRequest);
            if (active) continue;

            long last = Interlocked.Read(ref LastActivityTimestamp);
            double idleSeconds = (System.Diagnostics.Stopwatch.GetTimestamp() - last) / (double)System.Diagnostics.Stopwatch.Frequency;
            if (idleSeconds < PostRenderIdleTimeout.TotalSeconds) continue;

            Quit = true;
            Console.Error.WriteLine("OFFICIAL_DAEMON_IDLE_EXIT idleSeconds=" + idleSeconds.ToString("0.###", CultureInfo.InvariantCulture));
            Console.Error.Flush();
            try { Listener?.Stop(); } catch { }
            break;
        }
    }

    private static void CancelActive()
    {
        LevelRenderer? renderer;
        lock (RendererGate) renderer = ActiveRenderer;
        if (renderer == null) return;
        try { renderer.CancelRender(); } catch { }
    }
}
