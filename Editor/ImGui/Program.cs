using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text.Json;
using System.Windows.Forms;
using ImGuiNET;
using Veldrid;
using Veldrid.Sdl2;
using Veldrid.StartupUtilities;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("SDL2",CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr SDL_CreateSystemCursor(int type);
    [DllImport("SDL2",CallingConvention=CallingConvention.Cdecl)] private static extern void SDL_SetCursor(IntPtr cursor);
    private static ImGuiMouseCursor lastAppliedMouseCursor=(ImGuiMouseCursor)(-1);
    private static readonly System.Collections.Generic.Dictionary<ImGuiMouseCursor,IntPtr> sdlCursorCache=new();

    // Veldrid.ImGui's renderer never applies ImGui's desired mouse cursor to the OS window, so
    // every SetMouseCursor call in the UI (button Hand, resize handles, text input) was a visual
    // no-op. Apply changes ourselves through SDL, one cached system cursor per kind.
    private static void ApplyImGuiMouseCursor()
    {
        try{
            if(window==null||!window.Exists)return;
            ImGuiMouseCursor cursor=ImGui.GetMouseCursor();if(cursor==lastAppliedMouseCursor)return;
            if(!sdlCursorCache.TryGetValue(cursor,out IntPtr handle)){
                int sdlType=cursor switch{
                    ImGuiMouseCursor.TextInput=>1,
                    ImGuiMouseCursor.ResizeNWSE=>5,ImGuiMouseCursor.ResizeNESW=>6,
                    ImGuiMouseCursor.ResizeEW=>7,ImGuiMouseCursor.ResizeNS=>8,
                    ImGuiMouseCursor.ResizeAll=>9,ImGuiMouseCursor.NotAllowed=>10,
                    ImGuiMouseCursor.Hand=>11,_=>0};
                handle=SDL_CreateSystemCursor(sdlType);sdlCursorCache[cursor]=handle;
            }
            if(handle!=IntPtr.Zero)SDL_SetCursor(handle);
            lastAppliedMouseCursor=cursor;
        }catch{}
    }
    private static readonly IntPtr HWND_TOPMOST=new IntPtr(-1),HWND_NOTOPMOST=new IntPtr(-2);
    private const int SW_RESTORE=9;
    private const uint SWP_NOSIZE=0x0001,SWP_NOMOVE=0x0002,SWP_SHOWWINDOW=0x0040;

    private static IntPtr FindEditorWindowHandle()
    {
        IntPtr found=IntPtr.Zero;
        try
        {
            uint pid=(uint)Process.GetCurrentProcess().Id;
            EnumWindows(delegate(IntPtr h,IntPtr _)
            {
                uint owner;GetWindowThreadProcessId(h,out owner);
                if(owner!=pid||!IsWindowVisible(h))return true;
                var text=new System.Text.StringBuilder(256);
                GetWindowText(h,text,text.Capacity);
                string title=text.ToString();
                if(title.IndexOf("Rain Editor Xtreme",StringComparison.OrdinalIgnoreCase)>=0){found=h;return false;}
                return true;
            },IntPtr.Zero);
        }
        catch{}
        return found;
    }

    // Pulse TOPMOST only long enough to win foreground activation. The editor immediately returns
    // to normal z-order, so it opens in front without becoming an always-on-top application.
    private static void RaiseEditorToForeground()
    {
        try
        {
            IntPtr h=FindEditorWindowHandle();if(h==IntPtr.Zero)return;
            ShowWindow(h,SW_RESTORE);
            SetWindowPos(h,HWND_TOPMOST,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_SHOWWINDOW);
            SetWindowPos(h,HWND_NOTOPMOST,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_SHOWWINDOW);
            BringWindowToTop(h);SetForegroundWindow(h);
        }
        catch{}
    }

    private sealed class StartupLoadingForm : Form
    {
        private readonly Label statusLabel;
        private readonly ProgressBar progressBar;
        public StartupLoadingForm()
        {
            Text="Rain Editor Xtreme";
            StartPosition=FormStartPosition.CenterScreen;
            FormBorderStyle=FormBorderStyle.FixedDialog;
            MaximizeBox=false;MinimizeBox=false;ControlBox=false;ShowInTaskbar=false;TopMost=true;
            ClientSize=new Size(430,142);BackColor=Color.FromArgb(25,27,35);ForeColor=Color.White;
            var title=new Label{Text="Loading editor",AutoSize=false,Left=24,Top=18,Width=380,Height=30,Font=new Font("Segoe UI",14f,FontStyle.Bold),ForeColor=Color.White,BackColor=Color.Transparent};
            statusLabel=new Label{Text="Starting editor...",AutoSize=false,Left=24,Top=54,Width=380,Height=24,Font=new Font("Segoe UI",9.5f),ForeColor=Color.FromArgb(185,190,205),BackColor=Color.Transparent};
            progressBar=new ProgressBar{Left=24,Top=91,Width=382,Height=18,Minimum=0,Maximum=100,Value=2,Style=ProgressBarStyle.Continuous};
            Controls.Add(title);Controls.Add(statusLabel);Controls.Add(progressBar);
        }
        public void SetStage(string text,int progress)
        {
            statusLabel.Text=text??string.Empty;progressBar.Value=Math.Clamp(progress,0,100);
        }
    }
    private static Thread startupLoadingThread;
    private static StartupLoadingForm startupLoadingForm;
    private static readonly ManualResetEventSlim startupLoadingReady=new(false);
    private static void StartStartupLoading()
    {
        startupLoadingReady.Reset();
        startupLoadingThread=new Thread(()=>
        {
            try
            {
                startupLoadingForm=new StartupLoadingForm();
                startupLoadingForm.Shown+=(s,e)=>startupLoadingReady.Set();
                Application.Run(startupLoadingForm);
            }
            catch{startupLoadingReady.Set();}
        });
        startupLoadingThread.IsBackground=true;startupLoadingThread.SetApartmentState(ApartmentState.STA);startupLoadingThread.Start();startupLoadingReady.Wait(2000);
    }
    private static void SetStartupLoading(string text,int progress)
    {
        var f=startupLoadingForm;if(f==null||f.IsDisposed)return;
        try{f.BeginInvoke(new Action(()=>{if(!f.IsDisposed)f.SetStage(text,progress);}));}catch{}
    }
    private static void CloseStartupLoading()
    {
        var f=startupLoadingForm;if(f==null||f.IsDisposed)return;
        try{f.BeginInvoke(new Action(()=>{if(!f.IsDisposed)f.Close();}));}catch{}
    }
    private static Sdl2Window window;
    private static GraphicsDevice gd;
    private static CommandList cl;
    private static ImGuiRenderer renderer;
    private static ImFontPtr rainWorldThemeFont;
    private static bool rainWorldThemeFontLoaded;
    private static bool rainWorldThemeFontMissingLogged;
    private static MainForm core;
    private static RexEditorPreferences prefs;
    private const string RainedOpenPipeName="RainEditorXtreme.OpenLevel.v1";
    private const string RainedOpenMutexName="Local\\RainEditorXtreme.OpenLevel.v1";
    private static System.Threading.Mutex rainedOpenMutex;
    private static Thread rainedOpenPipeThread;
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> rainedOpenQueue=new();
    private static string effectPrefabNameBuffer="Effects";
    private static readonly HashSet<int> effectPrefabSelection=new HashSet<int>();
    private static string geometryPrefabNameBuffer="Geometry";
    private static string tilePrefabNameBuffer="Tiles";
    private static string propPrefabNameBuffer="Props";
    private static bool lightWarpActive;
    private static PointF[] lightWarpQuad=Array.Empty<PointF>();
    private static int lightWarpDragCorner=-1;
    private static bool radialViewActive;
    private static Vector2 radialViewCenter;
    private static int radialViewSelection=-1;
    private static string keybindCaptureId=string.Empty;
    private static int keybindCaptureFrame=-1;
    private static int keybindCaptureModifierMask;
    private static bool shortcutConsumedThisFrame;
    private static ImGuiMouseButton activeNativePanButton=ImGuiMouseButton.Middle;
    private static bool showPreferences;
    private static bool showNewLevel;
    private static bool showResizeLevel;
    private static bool showOfficialRenderWindow;
    private static bool unsavedPopupRequested;
    private static string unsavedPopupActionName="Continue";
    private static Action unsavedPopupAction;
    private static bool renderedPreviewLevelMode;
    private static string renderedPreviewRoomName=string.Empty;
    private sealed class RuntimeEntranceNavigationLink
    {
        public RainWorldRuntimeExitSymbolContext Symbol;
        public string Destination=string.Empty;
    }
    private static readonly List<RuntimeEntranceNavigationLink> runtimeEntranceNavigationLinks=new();
    private static int resizeW=72,resizeH=43,resizeL=12,resizeT=3,resizeR=12,resizeB=5;
    private static float resizeScreenW=1f,resizeScreenH=1f;
    private static bool resizeSizeSync;
    private static bool resizeFill1=true,resizeFill2=true,resizeFill3=false,resizeAuto=true,resizeShadow=true;
    private static NewLevelSettings pendingResizeSettings;
    private static int newW=72,newH=43,newL=12,newT=3,newR=12,newB=5;
    private static float newScreenW=1f,newScreenH=1f;
    private static bool newSizeSync;
    private static bool newFill1=true,newFill2=true,newFill3=false,newAuto=true,newShadow=true;

    // First-run gate. Rain Editor Xtreme keeps the normal editor inaccessible until the
    // official Drizzle.Data + pinned renderer payload are ready, matching the editor's
    // install-before-edit workflow while keeping all download feedback inside ImGui.
    private static readonly object assetBootstrapSync=new object();
    private static bool assetBootstrapNeeded,assetInstallRunning,assetInstallFailed,assetInstallApplyPending;
    private static float assetInstallProgress;
    private static string assetInstallStatus="Checking Drizzle assets...",assetInstallError=string.Empty,assetInstallLog=string.Empty;
    private static Process assetInstallProcess;

    // First-run welcome. This is deliberately NOT tied to the REX version: once the user has
    // seen it after the Drizzle/assets gate becomes ready, future editor updates stay quiet.
    private static bool firstRunWelcomePending,firstRunWelcomeOpened;
    private static string FirstRunWelcomeMarkerPath
    {
        get
        {
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(string.IsNullOrWhiteSpace(local))local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".cache");
            return Path.Combine(local,"REX","Settings","welcome_seen_v2.txt");
        }
    }

    private static ImageGpu officialRenderPreviewGpu;
    private static string officialRenderPreviewLoadedPath=string.Empty;
    private static long officialRenderPreviewLoadedTicks=-1;
    private static readonly string[] ModeNames={"Environment","Geometry","Tiles","Cameras","Light","Effects","Props","Misc","Preview","Dev Tools"};
    private static Texture canvasTexture;
    private static IntPtr canvasBinding;
    private static int canvasTexW,canvasTexH;
    private static readonly Dictionary<Image,ImageGpu> imageCache=new Dictionary<Image,ImageGpu>(ReferenceEqualityComparer<Image>.Instance);
    private static readonly Dictionary<string,ImageGpu> decalPreviewCache=new(StringComparer.OrdinalIgnoreCase);
    private static long imageGpuLastCleanupTick;
    private const long ImageGpuIdleMs=15000;
    private const long ImageGpuBudgetBytes=8L*1024L*1024L;
    private const long DecalGpuBudgetBytes=4L*1024L*1024L;
    private const long ControlGpuBudgetBytes=4L*1024L*1024L;
    // Global RAM pressure guard. This is deliberately based on process WorkingSet (the number the
    // user sees as RAM in Task Manager), not only managed GC heap. Above 500 MiB the editor
    // aggressively drops derived/reloadable caches at the safe post-present boundary and gives
    // committed pages back to Windows. The authored document and current undo entry stay intact.
    private const long EditorMemoryPressureThresholdBytes=500L*1024L*1024L;
    private const long EditorMemoryPressureAggressiveBytes=620L*1024L*1024L;
    private const long EditorMemoryPressureTargetBytes=430L*1024L*1024L;
    private static long editorMemoryPressureLastCheckTick;
    private static long editorMemoryPressureLastPurgeTick;
    private static long editorMemoryPressureLastDeferredLogTick;
    private static int editorMemoryPressureEventSerial;
    private static bool editorMemoryPressurePurgeActive;
    private static readonly Dictionary<string,uint> catalogColorOverrides=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Control,ImageGpu> controlCache=new Dictionary<Control,ImageGpu>(ReferenceEqualityComparer<Control>.Instance);
    private static bool canvasWasHovered;
    private static int lastCanvasRevision=-1;
    private static bool lastCanvasWasRuntimeViewport;
    private static int lastCanvasMouseX=int.MinValue,lastCanvasMouseY=int.MinValue;
    private static MouseButtons lastCanvasButtons=MouseButtons.None;
    private static string selectionToastText=string.Empty;
    private static double selectionToastUntil;
    private static Vector2 selectionToastPos;
    private static float inspectorWidth=320f;
    private static Vector2 devLayerCanvasMin,devLayerCanvasSize;
    private static bool devLayerCanvasValid;
    private const float DevLayerOverlayWidth=238f,DevLayerOverlayHeight=38f,DevLayerOverlayRightGap=4f;
    private static double lastWinFormsPumpTime;
    private static double lastCanvasUploadTime;
    private const double CanvasUploadInterval = 0.0;
    private static readonly RuntimeAtmosphereLayer runtimeAtmosphere=new RuntimeAtmosphereLayer();
    private static RainWorldRuntimeRenderer rainWorldRuntimeRenderer;
    private static bool rainWorldRuntimeInitAttempted;
    private static string rainWorldRuntimeInitError=string.Empty;
    private static double rainWorldRuntimeInactiveSince=-1;
    // Reliability fix 2026-11-07: 1.0 s was below a single human interaction gap, so every pause
    // of one second disposed the entire Rain World GPU runtime (shaders/atlases/textures) and the
    // next click rebuilt it from scratch. The 03:34 crash session showed a full dispose/recreate
    // churn cycle inside ~8 s just from walking between previews. A real idle gap is safe; 1 s is not.
    private const double RainWorldRuntimeIdleDisposeSeconds=60.0;
    // 0.3.496: one automatic GPU-runtime rebuild per Preview activation if the very first
    // active frame throws. This mirrors the user's old off/on recovery without a render loop.
    private static bool previewRuntimeRecoveryUsed;
    private static bool previewModeWasEnabled;
    private static volatile bool runtimeShaderPrewarmStarted;
    private static volatile bool runtimeShaderPrewarmDone;
    private static RainWorldFutileAtlasCache creatureAtlasCache;
    private static string creatureAtlasRoot=string.Empty;
    private static readonly Dictionary<Texture,IntPtr> creatureAtlasBindings=new Dictionary<Texture,IntPtr>(ReferenceEqualityComparer<Texture>.Instance);
    private static readonly IntegratedDevToolsState devTools=new IntegratedDevToolsState();
    private static int devRegionKitFadeSelection; // 0 = vanilla FadePalette, 1+ = RegionKit MorePalette(index-1)
    private static int devSoundTypeIndex;
    private static int devSoundPage;
    private static string devSoundSearch=string.Empty;
    private static string devSoundCacheRoot=string.Empty;
    private static string[] devSoundSamples=Array.Empty<string>();
    private static bool devSoundSamplesLoaded;
    private static readonly Dictionary<string,string> devSoundFileByName=new(StringComparer.OrdinalIgnoreCase);
    // Only names exposed through the same ambient roots used by Rain World's SoundPage are
    // authoring-valid. Shared Source is preview backing only and must never make an arbitrary
    // filename appear valid in-game.
    private static readonly HashSet<string> devGameAmbientSoundNames=new(StringComparer.OrdinalIgnoreCase);
    private static readonly DevSoundPreviewAudio devSoundPreview=new DevSoundPreviewAudio();
    private static Vector2 devSoundListenerPos=new(683f,384f);
    private static bool devSoundListenerInitialized,devSoundListenerDragging;
    private static int devSelectedSound=-1,devDraggingSound=-1,devDraggingSoundHandle=-1;
    private static int devSelectedTrigger=-1,devDraggingTrigger=-1,devDraggingTriggerHandle=-1;
    private static readonly RainWorldCreatureRuntime creatureRuntime=new RainWorldCreatureRuntime();
    private static string devCreatureSearch="",devCreaturePack="All";
    private static string creatureModeSearch="",creatureModePack="All",creatureModeGroup="All",creatureModeSelectedType="Slugcat";
    private static readonly string[] CreatureModeGroups={"All","Players & NPCs","Lizards","Aquatic","Flying","Large / Giants","Small / Critters","Harmless / Passive","Predators / Hostile","Scavengers","Arthropods","Mimics / Stationary","Watcher","Templates / Debug"};
    private static readonly HashSet<string> CreatureAquatic=new(StringComparer.OrdinalIgnoreCase){"Leech","SeaLeech","JetFish","BigEel","Hazer","Salamander","EelLizard","AquaCenti","BigJelly","JungleLeech","Loach","RotLoach","Frog","Angler"};
    private static readonly HashSet<string> CreatureFlying=new(StringComparer.OrdinalIgnoreCase){"Fly","CicadaA","CicadaB","Vulture","KingVulture","MirosVulture","Centiwing","Overseer","SmallNeedleWorm","BigNeedleWorm","BigMoth","SmallMoth","FireSprite","SkyWhale"};
    private static readonly HashSet<string> CreatureLarge=new(StringComparer.OrdinalIgnoreCase){"Vulture","KingVulture","MirosVulture","BigEel","Deer","DaddyLongLegs","BrotherLongLegs","TerrorLongLegs","MirosBird","TempleGuard","RedCentipede","BigNeedleWorm","BigJelly","ScavengerKing","TrainLizard","TowerCrab","BigSandGrub","SkyWhale","Tardigrade","Millipede"};
    private static readonly HashSet<string> CreatureSmall=new(StringComparer.OrdinalIgnoreCase){"Fly","Leech","SeaLeech","Snail","LanternMouse","Spider","TubeWorm","SmallCentipede","VultureGrub","EggBug","SmallNeedleWorm","Hazer","JungleLeech","Yeek","SmallMoth","BoxWorm","FireSprite","Rattler","Rat","Frog","MothGrub"};
    private static readonly HashSet<string> CreaturePassive=new(StringComparer.OrdinalIgnoreCase){"Fly","Snail","LanternMouse","Deer","TubeWorm","Overseer","VultureGrub","EggBug","SmallNeedleWorm","Hazer","Yeek","SkyWhale","SmallMoth","Rat","Frog","MothGrub"};
    private static readonly HashSet<string> CreaturePlayersNpc=new(StringComparer.OrdinalIgnoreCase){"Slugcat","SlugNPC","Overseer","Inspector","TempleGuard"};
    private static readonly HashSet<string> CreatureStationary=new(StringComparer.OrdinalIgnoreCase){"GarbageWorm","TentaclePlant","PoleMimic","StowawayBug","Barnacle"};
    private static string devTemplateName="template";
    private static string devTemplatePendingLoad=string.Empty;
    private static string devTemplateConfigTarget=string.Empty;
    private static IntegratedDevToolsState.TemplateSection devTemplateApplySections=IntegratedDevToolsState.TemplateSection.All;
    private static bool devTemplateNewPopupOpen,devTemplateLoadPopupOpen;
    private static string devCampaignAddBuffer=string.Empty,devCampaignAddError=string.Empty;
    private static string devCampaignPendingSwitch=string.Empty;
    private static bool devCampaignDeletePromptRequested;
    private static readonly DevRelationshipPageState devRelationshipPage=new();
    private static int devSelectedObject=-1,devDraggingObject=-1,devFocusObjectWindow=-1;
    private static IntegratedDevToolsState.ObjectInstance devObjectClipboard;
    private static IntegratedDevToolsState.SoundInstance devSoundClipboard;
    private static IntegratedDevToolsState.ObjectInstance devIsolatedObject,devGhostObject,devGhostSnapshot,devHoveredPlacedObjectList;
    private static bool devGhostActive;
    private static float previewEffectsFastTravel;
    private static float previewEffectsFastTravelAnchor;
    private static bool previewCycleTimerDragging;
    private static float previewCycleTimerLastAngle;
    private static bool previewRainTimerAtlasPrepared;
    private static bool devDependencyPopupRequested;
    private static int devObjectContextIndex=-1;
    // Editor-only object layers. 0 = ALL; authored PlacedObjects are assigned to layers 1..99.
    // This metadata never enters Rain World _settings.txt serialization.
    private static int devObjectLayer=0,devLastSpecificObjectLayer=1;
    private static readonly Dictionary<IntegratedDevToolsState.ObjectInstance,int> devObjectLayers=new(ReferenceEqualityComparer<IntegratedDevToolsState.ObjectInstance>.Instance);
    private static readonly Dictionary<int,string> devObjectLayerNames=new();
    private static Vector2 devDragOffset;
    // CustomDecal rotation is an editor-only gizmo operation. Rain World itself stores the
    // rotated result natively as the four QuadObjectData corners (pObj.pos + three handles),
    // so there is no extra rotation field and nothing custom enters the _settings.txt format.
    private static readonly Vector2[] devDecalRotateStartCorners=new Vector2[4];
    private static Vector2 devDecalRotateCenter;
    private static float devDecalRotateStartAngle;
    private static bool devDecalRotateActive;

    private sealed class ImageGpu
    {
        public Texture Texture;
        public IntPtr Binding;
        public int W,H;
        public long LastUseTick;
        public long EstimatedBytes => Math.Max(1L, (long)W * (long)H * 4L);
    }
    private sealed class ReferenceEqualityComparer<T> : IEqualityComparer<T> where T:class
    { public static readonly ReferenceEqualityComparer<T> Instance=new ReferenceEqualityComparer<T>(); public bool Equals(T a,T b){return ReferenceEquals(a,b);} public int GetHashCode(T o){return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);} }

    private static string LogPath
    {
        get { string editor=Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))?.FullName??AppContext.BaseDirectory; string d=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Logs"); Directory.CreateDirectory(d); return Path.Combine(d,"editor_imgui_runtime.log"); }
    }
    private static void PreservePreviousLog(string path,string previousName)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(path)||!File.Exists(path)||new FileInfo(path).Length<=0)return;
            string dir=Path.GetDirectoryName(path)??string.Empty;if(string.IsNullOrWhiteSpace(dir))return;
            Directory.CreateDirectory(dir);
            File.Copy(path,Path.Combine(dir,previousName),true);
        }
        catch{}
    }
    private static void Log(string s){try{File.AppendAllText(LogPath,$"[{DateTime.Now:HH:mm:ss.fff}] {s}\r\n");}catch{}}
    internal static void LogPreviewDiagnostic(string s)=>Log("PREVIEW "+(s??string.Empty));
    internal static void LogOfficialRenderRuntimeOnly(string s)=>Log("OFFICIAL PERF "+(s??string.Empty));
    internal static void LogOfficialRenderDiagnostic(string s)
    {
        string text=s??string.Empty;
        LogOfficialRenderRuntimeOnly(text);
        try
        {
            string editor=Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))?.FullName??AppContext.BaseDirectory;
            string d=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Logs");Directory.CreateDirectory(d);
            File.AppendAllText(Path.Combine(d,"official_render_performance.log"),$"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] CSHARP {text}\r\n");
        }
        catch{}
    }

    // 0.3.619: distinguish a real unexpected process death from an ordinary editor close.
    // The previous runtime log had no graceful-shutdown marker, so a normal X/Exit and a native
    // crash could produce the same abruptly-ended file. Keep this instrumentation tiny and
    // synchronous so it remains useful even when the failure happens around World reload/render.
    private static string crashPhase="startup";
    private static bool userCloseCommitted;
    private static string userCloseReason=string.Empty;
    private static bool cleanShutdownCompleted;
    private static readonly string crashSessionId=DateTime.Now.ToString("yyyyMMdd-HHmmss.fff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static string SessionStatePath
    {
        get { string editor=Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))?.FullName??AppContext.BaseDirectory; string d=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Logs");Directory.CreateDirectory(d);return Path.Combine(d,"editor_session_state.txt"); }
    }
    private static string EditorVersionText()
    {
        try
        {
            string[] c={Path.Combine(AppContext.BaseDirectory,"VERSION.txt"),Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","VERSION.txt"))};
            foreach(string f in c)if(File.Exists(f)){string v=File.ReadAllText(f).Trim();if(v.Length>0)return v;}
        }
        catch{}
        return "unknown";
    }
    private static long crashPhaseLastPersistStamp;
    private static string crashPhaseLastPersisted=string.Empty;
    private static void SetCrashPhase(string phase)
    {
        crashPhase=string.IsNullOrWhiteSpace(phase)?"unknown":phase;
        try
        {
            long now=Stopwatch.GetTimestamp();
            bool important=crashPhase.StartsWith("WorldLoad:",StringComparison.Ordinal)||crashPhase.StartsWith("WorldDraw:",StringComparison.Ordinal)||crashPhase.StartsWith("WorldPreviewGpuUpload:",StringComparison.Ordinal)||crashPhase.StartsWith("Project",StringComparison.OrdinalIgnoreCase)||crashPhase.StartsWith("shutdown",StringComparison.OrdinalIgnoreCase)||crashPhase.Equals("user-close",StringComparison.OrdinalIgnoreCase);
            bool timed=crashPhaseLastPersistStamp==0||(now-crashPhaseLastPersistStamp)>Stopwatch.Frequency/2;
            if(important||timed||!string.Equals(crashPhase,crashPhaseLastPersisted,StringComparison.Ordinal)&&crashPhase.StartsWith("startup",StringComparison.OrdinalIgnoreCase))
            {
                crashPhaseLastPersistStamp=now;crashPhaseLastPersisted=crashPhase;WriteSessionState("running");
            }
        }
        catch{}
    }
    private static string CrashContext()
    {
        try{return $"phase={crashPhase} tab={mainEditorTab} mode={core?.CurrentMode} world={worldRegion} preview={core?.PreviewMode==true} userClose={userCloseCommitted} closeReason={userCloseReason}";}catch{return $"phase={crashPhase} userClose={userCloseCommitted} closeReason={userCloseReason}";}
    }
    private static void WriteSessionState(string state)
    {
        try{File.WriteAllText(SessionStatePath,$"state={state}\r\nsession={crashSessionId}\r\npid={Environment.ProcessId}\r\ntime={DateTime.Now:O}\r\nversion={EditorVersionText()}\r\n{CrashContext()}\r\n");}catch{}
    }
    private static void StartCrashDiagnostics()
    {
        try
        {
            if(File.Exists(SessionStatePath))
            {
                string previous=File.ReadAllText(SessionStatePath);
                if(previous.IndexOf("state=running",StringComparison.OrdinalIgnoreCase)>=0)Log("DIAG previous session did not reach clean shutdown | "+previous.Replace("\r"," ").Replace("\n"," | ").Trim());
            }
        }
        catch{}
        WriteSessionState("running");
        AppDomain.CurrentDomain.UnhandledException+=(sender,e)=>
        {
            try{Exception ex=e.ExceptionObject as Exception??new Exception(Convert.ToString(e.ExceptionObject,System.Globalization.CultureInfo.InvariantCulture));Log("UNHANDLED AppDomain terminating="+e.IsTerminating+" | "+CrashContext()+" | "+ex);WriteSessionState("managed-unhandled");}catch{}
        };
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException+=(sender,e)=>
        {
            try{Log("UNHANDLED WinForms thread | "+CrashContext()+" | "+e.Exception);WriteSessionState("winforms-thread-exception");}catch{}
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException+=(sender,e)=>
        {
            try{Log("UNOBSERVED TASK | "+CrashContext()+" | "+e.Exception);e.SetObserved();}catch{}
        };
        AppDomain.CurrentDomain.ProcessExit+=(sender,e)=>
        {
            try{Log("PROCESS EXIT clean="+cleanShutdownCompleted+" | "+CrashContext());if(!cleanShutdownCompleted)WriteSessionState("process-exit-unclean");}catch{}
        };
    }
    private static void CommitEditorClose(string reason)
    {
        userCloseCommitted=true;userCloseReason=reason??"user-close";SetCrashPhase("user-close");Log("CLOSE committed reason="+userCloseReason+" | "+CrashContext());
        try{window.SetCloseRequestedHandler(null);}catch{}
        try{window.Close();}catch(Exception ex){Log("CLOSE failed | "+ex);throw;}
    }

    private sealed class DevObjectLayerSidecar
    {
        public int Version{get;set;}=1;
        public int[] Layers{get;set;}=Array.Empty<int>();
        public Dictionary<int,string> Names{get;set;}=new();
    }

    private static int DevObjectLayerOf(IntegratedDevToolsState.ObjectInstance o)
    {
        if(o==null)return 1;
        if(devObjectLayers.TryGetValue(o,out int layer))return Math.Clamp(layer,1,99);
        layer=Math.Clamp(o.EditorLayer,1,99);devObjectLayers[o]=layer;return layer;
    }
    private static bool DevObjectInCurrentLayer(IntegratedDevToolsState.ObjectInstance o)
        => devObjectLayer==0 || DevObjectLayerOf(o)==devObjectLayer;
    private static float DevObjectGizmoOpacity(IntegratedDevToolsState.ObjectInstance o)
    {
        if(devIsolatedObject!=null&&!ReferenceEquals(o,devIsolatedObject))return 0f;
        return devObjectLayer==0 || DevObjectLayerOf(o)==devObjectLayer ? 1f : .30f;
    }
    private static bool DevObjectViewportVisible(IntegratedDevToolsState.ObjectInstance o)
        =>o!=null&&(devIsolatedObject==null||ReferenceEquals(o,devIsolatedObject));
    private static IntegratedDevToolsState.ObjectInstance CloneDevObjectGizmoSnapshot(IntegratedDevToolsState.ObjectInstance o)
    {
        if(o==null)return null;
        return new IntegratedDevToolsState.ObjectInstance
        {
            Type=o.Type,Pos=o.Pos,Handle=o.Handle,Handles=o.Handles?.ToArray()??Array.Empty<Vector2>(),
            HandleNames=o.HandleNames?.ToArray()??Array.Empty<string>(),HandleTokenX=o.HandleTokenX?.ToArray()??Array.Empty<int>(),HandleTokenY=o.HandleTokenY?.ToArray()??Array.Empty<int>(),
            PrimaryTokenX=o.PrimaryTokenX,PrimaryTokenY=o.PrimaryTokenY,HasPrimaryHandle=o.HasPrimaryHandle,Radius=o.Radius,Open=o.Open,RawData=o.RawData,Raw=o.Raw,
            DataClass=o.DataClass,Representation=o.Representation,PanelPos=o.PanelPos,ParamA=o.ParamA,ParamB=o.ParamB,ParamC=o.ParamC,EnumValue=o.EnumValue,EditorLayer=o.EditorLayer,
            TransientFloats=o.TransientFloats==null?new Dictionary<string,float>(StringComparer.OrdinalIgnoreCase):new Dictionary<string,float>(o.TransientFloats,StringComparer.OrdinalIgnoreCase)
        };
    }
    private static void RebindDevToolsAfterHistoryRestore()
    {
        devObjectLayers.Clear();
        foreach(var o in devTools.Objects){int layer=Math.Clamp(o?.EditorLayer??1,1,99);if(o!=null){o.EditorLayer=layer;devObjectLayers[o]=layer;}}
        devDraggingObject=-1;devDraggingHandle=-1;devFocusObjectWindow=-1;devDecalRotateActive=false;
        devGhostObject=null;devGhostSnapshot=null;devGhostActive=false;devIsolatedObject=null;devHoveredPlacedObjectList=null;RainWorldPlacedObjectRuntimeRenderer.PreviewIsolatedObject=null;
        if(devSelectedObject>=devTools.Objects.Count)devSelectedObject=devTools.Objects.Count-1;if(devSelectedObject<0)devSelectedObject=-1;
        if(devSelectedSound>=devTools.Sounds.Count)devSelectedSound=devTools.Sounds.Count-1;if(devSelectedSound<0)devSelectedSound=-1;devDraggingSound=-1;devDraggingSoundHandle=-1;
        if(devSelectedTrigger>=devTools.Triggers.Count)devSelectedTrigger=devTools.Triggers.Count-1;if(devSelectedTrigger<0)devSelectedTrigger=-1;devDraggingTrigger=-1;devDraggingTriggerHandle=-1;
    }
    private static bool DevToolsUndo()
    {
        if(!devTools.Undo())return false;RebindDevToolsAfterHistoryRestore();return true;
    }
    private static bool DevToolsRedo()
    {
        if(!devTools.Redo())return false;RebindDevToolsAfterHistoryRestore();return true;
    }

    private static bool DevToolsDeleteSelectedRuntimePlacement()
    {
        if(core?.CurrentMode!=EditMode.DevTools)return false;
        if(devTools.Page==1)
        {
            if(devSelectedObject<0||devSelectedObject>=devTools.Objects.Count)return false;
            int index=devSelectedObject;var o=devTools.Objects[index];
            if(ReferenceEquals(devIsolatedObject,o)){devIsolatedObject=null;RainWorldPlacedObjectRuntimeRenderer.PreviewIsolatedObject=null;}
            if(ReferenceEquals(devGhostObject,o)){devGhostObject=null;devGhostSnapshot=null;devGhostActive=false;}
            devObjectLayers.Remove(o);devTools.Objects.RemoveAt(index);
            devSelectedObject=Math.Min(index,devTools.Objects.Count-1);
            devDraggingObject=-1;devDraggingHandle=-1;devFocusObjectWindow=-1;
            devTools.Touch();return true;
        }
        if(devTools.Page==2)
        {
            if(devSelectedSound<0||devSelectedSound>=devTools.Sounds.Count)return false;
            int index=devSelectedSound;devTools.Sounds.RemoveAt(index);
            devSelectedSound=Math.Min(index,devTools.Sounds.Count-1);devDraggingSound=-1;devDraggingSoundHandle=-1;
            devTools.Touch();return true;
        }
        if(devTools.Page==3)
        {
            if(devSelectedTrigger<0||devSelectedTrigger>=devTools.Triggers.Count)return false;
            int index=devSelectedTrigger;devTools.Triggers.RemoveAt(index);
            devSelectedTrigger=Math.Min(index,devTools.Triggers.Count-1);devDraggingTrigger=-1;devDraggingTriggerHandle=-1;
            devTools.Touch();return true;
        }
        return false;
    }

    private static bool DevToolsCopySelectedObject()
    {
        if(devTools.Page!=1||devSelectedObject<0||devSelectedObject>=devTools.Objects.Count)return false;
        var source=devTools.Objects[devSelectedObject];if(source==null)return false;
        devObjectClipboard=CloneDevObjectGizmoSnapshot(source);
        return devObjectClipboard!=null;
    }

    private static bool DevToolsPasteCopiedObject()
    {
        if(devTools.Page!=1||devObjectClipboard==null)return false;
        var pasted=CloneDevObjectGizmoSnapshot(devObjectClipboard);if(pasted==null)return false;
        // Paste literally where the copied PlacedObject lived. Do not use viewport center/mouse.
        pasted.Open=false;
        pasted.EditorLayer=Math.Clamp(devObjectClipboard.EditorLayer,1,99);
        devTools.DecodeObjectData(pasted);
        devTools.Objects.Add(pasted);
        devObjectLayers[pasted]=pasted.EditorLayer;
        devTools.Touch();
        devSelectedObject=devTools.Objects.Count-1;
        devDraggingObject=-1;devDraggingHandle=-1;devFocusObjectWindow=-1;
        devIsolatedObject=null;RainWorldPlacedObjectRuntimeRenderer.PreviewIsolatedObject=null;
        return true;
    }

    private static IntegratedDevToolsState.SoundInstance CloneDevSoundClipboard(IntegratedDevToolsState.SoundInstance source)
    {
        if(source==null)return null;
        return new IntegratedDevToolsState.SoundInstance
        {
            Type=source.Type??"Omnidirectional",Sample=source.Sample??string.Empty,Pos=source.Pos,PanelPos=source.PanelPos,Direction=source.Direction,
            RadHandle=source.RadHandle,Volume=source.Volume,Pitch=source.Pitch,Range=source.Range,DopplerFac=source.DopplerFac,Taper=source.Taper,Open=source.Open,Raw=source.Raw??string.Empty
        };
    }

    private static bool DevToolsCopySelectedSound()
    {
        if(devTools.Page!=2||devSelectedSound<0||devSelectedSound>=devTools.Sounds.Count)return false;
        devSoundClipboard=CloneDevSoundClipboard(devTools.Sounds[devSelectedSound]);
        return devSoundClipboard!=null;
    }

    private static bool DevToolsPasteCopiedSound()
    {
        if(devTools.Page!=2||devSoundClipboard==null)return false;
        var pasted=CloneDevSoundClipboard(devSoundClipboard);if(pasted==null)return false;
        // Sounds paste exactly where/configured as copied; the new instance becomes the active selection.
        pasted.Open=false;
        devTools.Sounds.Add(pasted);
        devTools.Touch();
        devSelectedSound=devTools.Sounds.Count-1;
        devDraggingSound=-1;devDraggingSoundHandle=-1;
        return true;
    }

    private static uint DevAlpha(uint color,float mul)
    {
        uint a=(color>>24)&255u;a=(uint)Math.Clamp((int)MathF.Round(a*Math.Clamp(mul,0f,1f)),0,255);
        return (color&0x00FFFFFFu)|(a<<24);
    }
    private static void SetDevObjectLayer(int layer)
    {
        layer=Math.Clamp(layer,0,99);devObjectLayer=layer;if(layer>0)devLastSpecificObjectLayer=layer;
        if(devSelectedObject>=0&&devSelectedObject<devTools.Objects.Count&&!DevObjectInCurrentLayer(devTools.Objects[devSelectedObject]))
        {devSelectedObject=-1;devDraggingObject=-1;devDraggingHandle=-1;devFocusObjectWindow=-1;}
    }
    private static void AssignNewDevObjectLayer(IntegratedDevToolsState.ObjectInstance o)
    {
        int layer=devObjectLayer>0?devObjectLayer:Math.Clamp(devLastSpecificObjectLayer,1,99);o.EditorLayer=layer;devObjectLayers[o]=layer;
    }
    private static string DevObjectLayerSidecarPath(string settingsPath)=>string.IsNullOrWhiteSpace(settingsPath)?"":settingsPath+".rve-object-layers.json";
    private static void LoadDevObjectLayerSidecar(string settingsPath)
    {
        devObjectLayers.Clear();devObjectLayerNames.Clear();SetDevObjectLayer(0);
        foreach(var o in devTools.Objects){o.EditorLayer=1;devObjectLayers[o]=1;}
        try
        {
            string side=DevObjectLayerSidecarPath(settingsPath);if(string.IsNullOrWhiteSpace(side)||!File.Exists(side))return;
            var dto=JsonSerializer.Deserialize<DevObjectLayerSidecar>(File.ReadAllText(side));if(dto==null)return;
            if(dto.Names!=null)foreach(var kv in dto.Names)if(kv.Key>=1&&kv.Key<=99&&!string.IsNullOrWhiteSpace(kv.Value))devObjectLayerNames[kv.Key]=kv.Value;
            if(dto.Layers!=null)for(int i=0;i<devTools.Objects.Count&&i<dto.Layers.Length;i++){int layer=Math.Clamp(dto.Layers[i],1,99);devTools.Objects[i].EditorLayer=layer;devObjectLayers[devTools.Objects[i]]=layer;}
        }
        catch(Exception ex){Log("DEVOBJ LAYER sidecar load failed: "+ex.Message);}
    }
    private static void SaveDevObjectLayerSidecar(string settingsPath)
    {
        try
        {
            string side=DevObjectLayerSidecarPath(settingsPath);if(string.IsNullOrWhiteSpace(side))return;
            var dto=new DevObjectLayerSidecar{Layers=devTools.Objects.Select(DevObjectLayerOf).ToArray(),Names=new Dictionary<int,string>(devObjectLayerNames)};
            File.WriteAllText(side,JsonSerializer.Serialize(dto,new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){Log("DEVOBJ LAYER sidecar save failed: "+ex.Message);}
    }
    private static bool LoadDevToolsSettingsWithLayers(string path,IntegratedDevToolsState.DevRoomSettings resolvedBase=null,bool preserveExisting=false)
    {
        // Loading a large room used to deep-clone the complete DevTools state twice: once inside
        // LoadSettingsTxt(Touch(false)) and once again after the editor-layer sidecar was applied.
        // Defer the baseline snapshot until the sidecar is final so first entry is one O(N) clone.
        bool ok=devTools.LoadSettingsTxt(path,false,resolvedBase,preserveExisting);
        if(ok)
        {
            if(!preserveExisting)LoadDevObjectLayerSidecar(path);
            else
            {
                // Campaign overlay keeps objects that survived the previous campaign. Never clear
                // their editor-only layer assignments just because the destination settings file
                // has no matching sidecar entry. Newly overlaid objects simply start on layer 1.
                foreach(var o in devTools.Objects)if(!devObjectLayers.ContainsKey(o)){o.EditorLayer=1;devObjectLayers[o]=1;}
            }
            devTools.ResetUndoHistoryBaseline();
        }
        return ok;
    }
    private static bool SaveDevToolsSettingsWithLayers(string path=null)
    {
        // Rain World indexes both FadePalette.fades and TerrainFadePalette.fades by the realized
        // room camera position. A modded region can add cameras to a vanilla room, so normalize
        // these arrays at the save boundary even when the user never opened Palette/Terrain.
        string saveRoomName=DevToolsCampaignCurrentRoomName();
        int runtimeScreens=RippleSettingsCountScreens(saveRoomName);
        int documentScreens=Math.Max(0,core?.Document?.Cameras?.Count??0);
        // Detection can legitimately disagree for a vanilla room replaced by a modded region.
        // Expanding is safe; shrinking is destructive. Keep every authored fade and only append
        // missing screens up to the largest camera count we can prove.
        if(devTools.Room.FadePalette>=0)
        {
            var a=devTools.Room.FadeAmounts??Array.Empty<float>();
            int screens=Math.Max(a.Length,Math.Max(runtimeScreens,documentScreens));
            if(a.Length<screens){Array.Resize(ref a,screens);devTools.Room.FadeAmounts=a;devTools.Room.FadeAmount=a.Length>0?a[0]:0f;}
        }
        if(!string.IsNullOrWhiteSpace(devTools.Room.TerrainFadePalette)&&!devTools.Room.TerrainFadePalette.Equals("NO PALETTE",StringComparison.OrdinalIgnoreCase))
        {
            var a=devTools.Room.TerrainFadeAmounts??Array.Empty<float>();
            int screens=Math.Max(a.Length,Math.Max(runtimeScreens,documentScreens));
            if(a.Length<screens){Array.Resize(ref a,screens);devTools.Room.TerrainFadeAmounts=a;}
        }

        bool ok=devTools.SaveSettingsTxt(path);
        if(ok)
        {
            SaveDevObjectLayerSidecar(devTools.SettingsPath);
            // World/map AirPocket previews cache ROOM_settings by room. Invalidate only the room
            // that was actually saved so changes remain instant without bringing back per-frame I/O.
            WorldInvalidateVisualSettingsCacheForPath(devTools.SettingsPath);
        }
        return ok;
    }
    private static Vector2 DevObjectLayerOverlayPos(Vector2 canvasMin,Vector2 canvasSize)
    {
        // Dock visually to the preview side of the main splitter. Because this is derived from
        // the live canvas rectangle every frame, resizing the right inspector pushes the control
        // with the preview instead of leaving it behind like a floating popup.
        float x=canvasMin.X+Math.Max(0f,canvasSize.X-DevLayerOverlayWidth-DevLayerOverlayRightGap);
        float y=canvasMin.Y+Math.Max(4f,canvasSize.Y*.50f-DevLayerOverlayHeight*.50f);
        return new Vector2(x,y);
    }
    private static bool DevObjectLayerOverlayHit(Vector2 mouse,Vector2 canvasMin,Vector2 canvasSize)
    {
        Vector2 p=DevObjectLayerOverlayPos(canvasMin,canvasSize);
        return mouse.X>=p.X&&mouse.X<=p.X+DevLayerOverlayWidth&&mouse.Y>=p.Y&&mouse.Y<=p.Y+DevLayerOverlayHeight;
    }
    private static void DrawLayerArrowButton(string id,bool up,Action click)
    {
        Vector2 sz=new Vector2(25,23);
        if(RexImGui.Button(id,sz))click();
        Vector2 a=ImGui.GetItemRectMin(),b=ImGui.GetItemRectMax(),c=(a+b)*.5f;
        float hw=5.2f,hh=3.8f;
        uint col=ImGui.GetColorU32(ImGuiCol.Text);
        var dl=ImGui.GetWindowDrawList();
        if(up) dl.AddTriangleFilled(c+new Vector2(0,-hh),c+new Vector2(-hw,hh),c+new Vector2(hw,hh),col);
        else   dl.AddTriangleFilled(c+new Vector2(-hw,-hh),c+new Vector2(hw,-hh),c+new Vector2(0,hh),col);
    }
    private static void DrawDevObjectLayerOverlayWindow()
    {
        // Must be a top-level ImGui window: the runtime preview is drawn inside the canvas child,
        // so root-window items positioned over that child can end up behind its draw list and cannot
        // receive mouse input through the child. Submit this AFTER ##RVERoot instead.
        if(core?.CurrentMode!=EditMode.DevTools||!devLayerCanvasValid)return;
        Vector2 pos=DevObjectLayerOverlayPos(devLayerCanvasMin,devLayerCanvasSize);
        ImGui.SetNextWindowPos(pos,ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(DevLayerOverlayWidth,DevLayerOverlayHeight),ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(.96f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(5,6));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(4,4));
        // Do NOT use NoBringToFrontOnFocus here: clicking the strip must make/keep it the frontmost
        // interactive window. The fullscreen root is marked NoBringToFrontOnFocus instead, so a
        // click on the preview cannot cover this strip again.
        ImGuiWindowFlags flags=ImGuiWindowFlags.NoDecoration|ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoResize|ImGuiWindowFlags.NoCollapse|ImGuiWindowFlags.NoNav|ImGuiWindowFlags.NoFocusOnAppearing;
        ImGui.Begin("##rve_dev_object_layers",flags);
        if(devObjectLayer>0)
        {
            string name=devObjectLayerNames.TryGetValue(devObjectLayer,out var n)?n:"";
            ImGui.SetNextItemWidth(78f);
            if(RexImGui.InputTextWithHint("##rve_dev_layer_name","name",ref name,32))
            {if(string.IsNullOrWhiteSpace(name))devObjectLayerNames.Remove(devObjectLayer);else devObjectLayerNames[devObjectLayer]=name;}
        }
        else
        {
            ImGui.BeginDisabled();ImGui.SetNextItemWidth(78f);string allName="";RexImGui.InputTextWithHint("##rve_dev_layer_all_name","no name",ref allName,8);ImGui.EndDisabled();
        }
        ImGui.SameLine();
        DrawLayerArrowButton("##rve_dev_layer_up",true,()=>SetDevObjectLayer(devObjectLayer==0?1:Math.Min(99,devObjectLayer+1)));
        ImGui.SameLine();
        string layerText=devObjectLayer==0?"ALL":devObjectLayer.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Vector2 textSz=ImGui.CalcTextSize(layerText);
        ImGui.Dummy(new Vector2(34f,23f));
        Vector2 r0=ImGui.GetItemRectMin(),r1=ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddText((r0+r1-textSz)*.5f,ImGui.GetColorU32(ImGuiCol.Text),layerText);
        if(devObjectLayer>0&&devObjectLayerNames.TryGetValue(devObjectLayer,out var lname)&&!string.IsNullOrWhiteSpace(lname)&&ImGui.IsItemHovered())
        {RexImGui.BeginTooltip();ImGui.TextUnformatted(lname);ImGui.EndTooltip();}
        ImGui.SameLine();
        DrawLayerArrowButton("##rve_dev_layer_down",false,()=>SetDevObjectLayer(devObjectLayer<=1?0:devObjectLayer-1));
        ImGui.SameLine();
        int count=devObjectLayer==0?devTools.Objects.Count:devTools.Objects.Count(o=>DevObjectLayerOf(o)==devObjectLayer);
        ImGui.TextDisabled(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    private static string[] StartupLevelPaths(string[] args)
    {
        if(args==null)return Array.Empty<string>();
        return args.Where(a=>!string.IsNullOrWhiteSpace(a)&&(a.EndsWith(".txt",StringComparison.OrdinalIgnoreCase)||a.EndsWith(".rwlz",StringComparison.OrdinalIgnoreCase)))
            .Select(a=>{try{return Path.GetFullPath(a);}catch{return a;}}).Where(File.Exists).ToArray();
    }

    private static bool ForwardOpenToExistingInstance(string[] args)
    {
        string[] paths=StartupLevelPaths(args);bool created=false;
        try
        {
            rainedOpenMutex=new System.Threading.Mutex(true,RainedOpenMutexName,out created);
            if(created)return false;
            if(paths.Length==0)return false;
            using var pipe=new System.IO.Pipes.NamedPipeClientStream(".",RainedOpenPipeName,System.IO.Pipes.PipeDirection.Out);
            pipe.Connect(1400);using var writer=new StreamWriter(pipe,System.Text.Encoding.UTF8,4096,true){AutoFlush=true};
            foreach(string path in paths)writer.WriteLine(path);
            return true;
        }
        catch{return false;}
    }

    private static void StartOpenPipeServer()
    {
        if(rainedOpenPipeThread!=null)return;
        rainedOpenPipeThread=new Thread(()=>
        {
            while(true)
            {
                try
                {
                    using var server=new System.IO.Pipes.NamedPipeServerStream(RainedOpenPipeName,System.IO.Pipes.PipeDirection.In,1,System.IO.Pipes.PipeTransmissionMode.Byte,System.IO.Pipes.PipeOptions.None);
                    server.WaitForConnection();using var reader=new StreamReader(server,System.Text.Encoding.UTF8,true,4096,true);string line;
                    while((line=reader.ReadLine())!=null)if(!string.IsNullOrWhiteSpace(line))rainedOpenQueue.Enqueue(line.Trim());
                }
                catch{Thread.Sleep(150);}
            }
        }){IsBackground=true,Name="REX open-level receiver"};
        rainedOpenPipeThread.Start();
    }

    private static void PumpExternalOpenRequests()
    {
        if(core==null||unsavedPopupRequested)return;
        if(!rainedOpenQueue.TryDequeue(out string path)||string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;
        RaiseEditorToForeground();
        if(core.ImGuiDocumentDirty)RequestUnsavedAction("Open room",()=>core.ImGuiOpenPath(path));
        else core.ImGuiOpenPath(path);
    }

    // Rebuild detection is owned by the Studio's Editor button.
    // Direct editor launches must not depend on external BAT launcher files.

    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            if(ForwardOpenToExistingInstance(args))return;
            StartOpenPipeServer();
            string currentVersion=EditorVersionText();
            PreservePreviousLog(LogPath,"editor_imgui_runtime.previous.log");
            File.WriteAllText(LogPath,"Rain Editor Xtreme "+currentVersion+"\r\n");
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            StartCrashDiagnostics();
            Log("SESSION start id="+crashSessionId+" version="+currentVersion+" pid="+Environment.ProcessId);
            StartStartupLoading();SetStartupLoading("Preparing editor core...",8);
            Log("Creating existing editor core (logic host)...");
            core=new MainForm(args); core.CreateControl(); core.ImGuiFrontendActive=true;
            SetStartupLoading("Loading preferences and assets...",28);
            prefs=core.EditorPreferences;
            SyncDebugLoggingPreference();
            RexModSupport.RegionKitEnabled=prefs!=null&&prefs.RegionKitEnabled;
            if(string.IsNullOrWhiteSpace(prefs.Theme)||prefs.Theme.Equals("Dark",StringComparison.OrdinalIgnoreCase)||prefs.Theme.Equals("System",StringComparison.OrdinalIgnoreCase)||prefs.Theme.Equals("Discord Dark",StringComparison.OrdinalIgnoreCase))prefs.Theme="Purple Comfy";
            LoadCatalogColorOverrides();
            SyncMaterialColorOverridesToCore();
            RefreshAssetBootstrapState();
            SetStartupLoading("Creating editor window...",48);
            Log("Creating ImGui window...");
            WindowCreateInfo wci=new WindowCreateInfo(80,60,1500,900,WindowState.Normal,"Rain Editor Xtreme "+currentVersion);
            // The editor already owns an explicit FPS limiter. Avoid a second hidden presentation throttle
            // in SwapBuffers; this is especially costly when runtime work misses a compositor VBlank.
            GraphicsDeviceOptions gdo=new GraphicsDeviceOptions(false,null,false,ResourceBindingModel.Improved,true,true);
            VeldridStartup.CreateWindowAndGraphicsDevice(wci,gdo,GraphicsBackend.Direct3D11,out window,out gd);
            RaiseEditorToForeground();
            SetStartupLoading("Initializing renderer...",68);
            renderer=new ImGuiRenderer(gd,gd.MainSwapchain.Framebuffer.OutputDescription,window.Width,window.Height);
            // 0.3.556: Veldrid.ImGui 5.89.2 already consumes ImDrawCmd.VtxOffset in DrawIndexed,
            // but its renderer never advertises RendererHasVtxOffset to Dear ImGui. With 16-bit
            // ImDrawIdx, a large World Map draw list (DT + all connection segments at zoom-out) can
            // therefore wrap past 65,535 vertices and render giant stretched lines/triangles. Enable
            // the capability the backend already implements so ImGui starts a new vertex-offset
            // command before the 16-bit local index range overflows. UI/rendering only: no map data.
            ImGui.GetIO().BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
            // 0.3.445: do NOT construct the entire Rain World Preview runtime during editor startup.
            // The DevTools runtime has grown into dozens of shader pipelines and GPU arenas; none of
            // that work is needed until Preview/DevTools/Creatures is actually active.  Keeping it
            // lazy makes normal editor launch independent of Preview complexity without changing a
            // single DevTools simulation/update rule.
            creatureAtlasCache=new RainWorldFutileAtlasCache(gd);
            creatureAtlasRoot=core.ImGuiGetRainWorldRoot()??string.Empty;
            creatureAtlasCache.SetRoot(creatureAtlasRoot);
            cl=gd.ResourceFactory.CreateCommandList(); ConfigureStyle(); ApplyImGuiTheme();
            SetStartupLoading("Loading workspace...",86);
            window.Resized+=()=>{gd.ResizeMainWindow((uint)window.Width,(uint)window.Height);renderer.WindowResized(window.Width,window.Height);};
            window.SetCloseRequestedHandler(()=>
            {
                Log("CLOSE requested source=window dirty="+(core?.ImGuiDocumentDirty==true)+" | "+CrashContext());
                if(core?.ImGuiDocumentDirty==true)
                {
                    RequestUnsavedAction("Exit editor",()=>CommitEditorClose("window-close-confirmed"));
                    return true;
                }
                userCloseCommitted=true;userCloseReason="window-close";SetCrashPhase("user-close");
                Log("CLOSE committed reason=window-close | "+CrashContext());
                return false;
            });
            Stopwatch sw=Stopwatch.StartNew(); double last=sw.Elapsed.TotalSeconds;
            RuntimePerformanceLog.StartSession(prefs.FpsLimit,gd.SyncToVerticalBlank);
            bool startupLoadingClosed=false;
            double foregroundRaiseAt=-1;
            while(window.Exists)
            {
                SetCrashPhase("PumpEvents");InputSnapshot snap=window.PumpEvents(); if(!window.Exists)break;
                PumpExternalOpenRequests();
                double pumpNow=sw.Elapsed.TotalSeconds;
                // The hidden WinForms core only needs an occasional message pump for async
                // completion/Invoke work. Pumping it every ImGui frame caused re-entrant layout
                // and paint work and could freeze the editor under asset/light activity.
                if(pumpNow-lastWinFormsPumpTime>=0.10){Application.DoEvents();lastWinFormsPumpTime=pumpNow;}
                double now=sw.Elapsed.TotalSeconds; float dt=(float)Math.Clamp(now-last,0.001,0.1); last=now;
                EnsureRainWorldThemeFontLoaded();
                SetCrashPhase("ImGuiRenderer.Update");long t0=Stopwatch.GetTimestamp();renderer.Update(dt,snap); core.ImGuiTickPropSpinPreview();double m0=RuntimePerformanceLog.ElapsedMs(t0);
                bool previewEnabledNow=core.PreviewMode;
                if(previewEnabledNow!=previewModeWasEnabled)
                {
                    Log("PREVIEW [MODE] "+(previewEnabledNow?"enabled":"disabled")+" mode="+core.CurrentMode+" tab="+mainEditorTab);
                    previewModeWasEnabled=previewEnabledNow;
                    if(!previewEnabledNow)previewRuntimeRecoveryUsed=false;
                }
                // Rendered Preview opened from World Editor is already a complete external runtime source.
                // It must run without turning on the normal Preview Mode/Drizzle toggle.
                bool runtimeActive=mainEditorTab==MainEditorTab.LevelEditor&&(previewEnabledNow||renderedPreviewLevelMode)&&(core.CurrentMode==EditMode.Preview||core.CurrentMode==EditMode.DevTools||core.CurrentMode==EditMode.Creatures);
                if(runtimeActive)
                {
                    rainWorldRuntimeInactiveSince=-1;
                }
                else if(rainWorldRuntimeRenderer!=null)
                {
                    if(rainWorldRuntimeInactiveSince<0)rainWorldRuntimeInactiveSince=now;
                    else if(now-rainWorldRuntimeInactiveSince>=RainWorldRuntimeIdleDisposeSeconds)
                    {
                        Log("PREVIEW [RUNTIME-IDLE-DISPOSE] releasing inactive Rain World GPU/runtime caches");
                        // Reliability fix 2026-11-07: fence before dispose — the previous frame's
                        // command list may still be executing on the GPU. The memory pressure purge
                        // has always fenced (WaitForIdle) before releasing these caches; the idle
                        // path did not. Fence first, same contract as the purge path.
                        try{gd?.WaitForIdle();}catch{}
                        try{rainWorldRuntimeRenderer.Dispose();}catch{}
                        rainWorldRuntimeRenderer=null;
                        rainWorldRuntimeInitAttempted=false;
                        rainWorldRuntimeInitError=string.Empty;
                        rainWorldRuntimeInactiveSince=-1;
                        try{runtimeAtmosphere.Reset();}catch{}
                    }
                }
                SetCrashPhase("RuntimeAtmosphere.Update");long t1=Stopwatch.GetTimestamp();runtimeAtmosphere.Update(dt,core,runtimeActive);double m1=RuntimePerformanceLog.ElapsedMs(t1);
                SetCrashPhase("CreatureRuntime.Update");long t2=Stopwatch.GetTimestamp();creatureRuntime.Update(dt,core,runtimeActive);double m2=RuntimePerformanceLog.ElapsedMs(t2);
                long t3=Stopwatch.GetTimestamp();
                if(runtimeActive&&rainWorldRuntimeRenderer==null)
                {
                    // 0.3.446: switching to DevTools/Preview must never synchronously compile dozens
                    // of HLSL programs. Let UI/gizmos become interactive immediately; once the
                    // CPU-only prewarm finishes, GPU resource creation uses cached bytecode.
                    if(runtimeShaderPrewarmDone||!runtimeShaderPrewarmStarted)EnsureRainWorldRuntimeRenderer();
                }
                RefreshRuntimeEntranceNavigationContext(runtimeActive);
                SetCrashPhase("RainWorldRuntime.UpdateAndRender");rainWorldRuntimeRenderer?.UpdateAndRender(core,runtimeAtmosphere,runtimeActive);
                if(runtimeActive&&rainWorldRuntimeRenderer!=null&&rainWorldRuntimeRenderer.LastFrameHadError)
                {
                    Log("PREVIEW [RUNTIME-ERROR] "+rainWorldRuntimeRenderer.LastFrameError);
                    if(!previewRuntimeRecoveryUsed)
                    {
                        previewRuntimeRecoveryUsed=true;
                        Log("PREVIEW [RUNTIME-AUTO-RECOVER] rebuilding GPU runtime once after first active-frame exception");
                        try{rainWorldRuntimeRenderer.Dispose();}catch{}
                        rainWorldRuntimeRenderer=null;
                        rainWorldRuntimeInitAttempted=false;
                        rainWorldRuntimeInitError=string.Empty;
                        try{runtimeAtmosphere.Reset();}catch{}
                    }
                }
                double m3=RuntimePerformanceLog.ElapsedMs(t3);
                long t4=Stopwatch.GetTimestamp();
                bool rainWorldFontPushed=IsRainWorldExperimentalTheme()&&rainWorldThemeFontLoaded;
                if(rainWorldFontPushed)ImGui.PushFont(rainWorldThemeFont);
                SetCrashPhase("DrawUi");try{DrawUi();}
                finally{if(rainWorldFontPushed)ImGui.PopFont();}
                double m4=RuntimePerformanceLog.ElapsedMs(t4);
                ApplyImGuiMouseCursor();
                SetCrashPhase("GPU submit/present");long t5=Stopwatch.GetTimestamp();cl.Begin();cl.SetFramebuffer(gd.MainSwapchain.Framebuffer);cl.ClearColorTarget(0,new RgbaFloat(.11f,.11f,.13f,1));renderer.Render(gd,cl);cl.End();gd.SubmitCommands(cl);SetCrashPhase("SwapBuffers");gd.SwapBuffers(gd.MainSwapchain);SetCrashPhase("RetiredPreviewGpu");WorldFlushRetiredPreviewGpu();WorldProcessPendingRenderedReloadMemoryTrim();TrimTransientImageGpuCache();ProcessEditorMemoryPressure(runtimeActive);double m5=RuntimePerformanceLog.ElapsedMs(t5);
                if(!startupLoadingClosed){SetStartupLoading("Editor ready",100);CloseStartupLoading();startupLoadingClosed=true;RaiseEditorToForeground();foregroundRaiseAt=sw.Elapsed.TotalSeconds+0.12;StartRuntimeShaderPrewarm();}
                if(foregroundRaiseAt>0&&sw.Elapsed.TotalSeconds>=foregroundRaiseAt){foregroundRaiseAt=-1;RaiseEditorToForeground();}
                int fps=Math.Max(0,prefs.FpsLimit);double sleepMs=0;
                // World Rendered exact warmup is a finite batch job. Sleeping to honor the normal UI
                // FPS cap between bursts artificially adds one frame of latency per chunk/room. Keep
                // presenting normally, but do not idle until the exact queue has drained.
                bool renderedBatchBusy=WorldRenderedWarmupActive;
                if(fps>0&&!renderedBatchBusy){double target=1.0/fps;double spent=sw.Elapsed.TotalSeconds-now;if(spent<target){long ts=Stopwatch.GetTimestamp();Thread.Sleep((int)Math.Max(0,(target-spent)*1000));sleepMs=RuntimePerformanceLog.ElapsedMs(ts);}}
                SetCrashPhase("RuntimePerformanceLog.RecordFrame");RuntimePerformanceLog.RecordFrame(m0,m1,m2,m3,m4,m5,sleepMs,rainWorldRuntimeRenderer,runtimeAtmosphere,core,fps);
                // Geometry thumbnails may prepare CPU bitmaps during DrawUi, but texture/binding
                // creation happens only after the submitted frame has fully presented.
                WorldPumpDeferredGeometryPreviewUpload();
                SetCrashPhase("frame-idle");
            }
            SetCrashPhase("shutdown-begin");Log("SHUTDOWN begin userClose="+userCloseCommitted+" reason="+userCloseReason);
            try{lock(assetBootstrapSync){if(assetInstallProcess!=null&&!assetInstallProcess.HasExited)assetInstallProcess.Kill(true);}}catch{}
            SetCrashPhase("shutdown-cleanup");prefs.Save(); devSoundPreview.Dispose(); DisposeGpu(); DisposeCreatureAtlasBindings(); runtimeAtmosphere.Dispose(); rainWorldRuntimeRenderer?.Dispose(); WorldDisposeRenderedRuntimeRenderer(); try{core.ImGuiShutdownOfficialRenderDaemon();}catch{} core.Dispose(); gd.WaitForIdle();renderer.Dispose();cl.Dispose();gd.Dispose();
            cleanShutdownCompleted=true;SetCrashPhase("shutdown-clean");WriteSessionState("clean");Log("SHUTDOWN clean");
        }
        catch(Exception ex){CloseStartupLoading();Log("FATAL: "+CrashContext()+" | "+ex);WriteSessionState("fatal-managed");try{MessageBox.Show(ex.ToString()+"\r\n\r\nLog: "+LogPath,"Rain Editor Xtreme crash",MessageBoxButtons.OK,MessageBoxIcon.Error);}catch{}}
    }

    private static void ConfigureStyle()
    {
        // REX default: Purple Comfy / styleRegularLunar from ImThemes.
        SetupImGuiStyle();
    }

    public static void SetupImGuiStyle()
    {
        // Purple Comfy styleRegularLunar from ImThemes - REX default.
        ImGui.StyleColorsDark();
        ImGuiStylePtr style = ImGui.GetStyle();

        style.Alpha = 1.0f;
        style.DisabledAlpha = 0.1f;
        style.WindowPadding = new Vector2(8.0f, 8.0f);
        style.WindowRounding = 10.0f;
        style.WindowBorderSize = 0.0f;
        style.WindowMinSize = new Vector2(30.0f, 30.0f);
        style.WindowTitleAlign = new Vector2(0.5f, 0.5f);
        style.WindowMenuButtonPosition = ImGuiDir.Right;
        style.ChildRounding = 5.0f;
        style.ChildBorderSize = 1.0f;
        style.PopupRounding = 10.0f;
        style.PopupBorderSize = 0.0f;
        style.FramePadding = new Vector2(5.0f, 3.5f);
        style.FrameRounding = 5.0f;
        style.FrameBorderSize = 0.0f;
        style.ItemSpacing = new Vector2(5.0f, 4.0f);
        style.ItemInnerSpacing = new Vector2(5.0f, 5.0f);
        style.CellPadding = new Vector2(4.0f, 2.0f);
        style.IndentSpacing = 5.0f;
        style.ColumnsMinSpacing = 5.0f;
        style.ScrollbarSize = 15.0f;
        style.ScrollbarRounding = 9.0f;
        style.GrabMinSize = 15.0f;
        style.GrabRounding = 5.0f;
        style.TabRounding = 5.0f;
        style.TabBorderSize = 0.0f;
        style.TabMinWidthForCloseButton = 0.0f;
        style.ColorButtonPosition = ImGuiDir.Right;
        style.ButtonTextAlign = new Vector2(0.5f, 0.5f);
        style.SelectableTextAlign = new Vector2(0.0f, 0.0f);

        style.Colors[(int)ImGuiCol.Text] = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
        style.Colors[(int)ImGuiCol.TextDisabled] = new Vector4(1.0f, 1.0f, 1.0f, 0.360515f);
        style.Colors[(int)ImGuiCol.WindowBg] = new Vector4(0.09803922f, 0.09803922f, 0.09803922f, 1.0f);
        style.Colors[(int)ImGuiCol.ChildBg] = new Vector4(1.0f, 0.0f, 0.0f, 0.0f);
        style.Colors[(int)ImGuiCol.PopupBg] = new Vector4(0.09803922f, 0.09803922f, 0.09803922f, 1.0f);
        style.Colors[(int)ImGuiCol.Border] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.BorderShadow] = new Vector4(0.0f, 0.0f, 0.0f, 0.0f);
        style.Colors[(int)ImGuiCol.FrameBg] = new Vector4(0.15686275f, 0.15686275f, 0.15686275f, 1.0f);
        style.Colors[(int)ImGuiCol.FrameBgHovered] = new Vector4(0.38039216f, 0.42352942f, 0.57254905f, 0.54901963f);
        style.Colors[(int)ImGuiCol.FrameBgActive] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.TitleBg] = new Vector4(0.09803922f, 0.09803922f, 0.09803922f, 1.0f);
        style.Colors[(int)ImGuiCol.TitleBgActive] = new Vector4(0.09803922f, 0.09803922f, 0.09803922f, 1.0f);
        style.Colors[(int)ImGuiCol.TitleBgCollapsed] = new Vector4(0.25882354f, 0.25882354f, 0.25882354f, 0.0f);
        style.Colors[(int)ImGuiCol.MenuBarBg] = new Vector4(0.0f, 0.0f, 0.0f, 0.0f);
        style.Colors[(int)ImGuiCol.ScrollbarBg] = new Vector4(0.15686275f, 0.15686275f, 0.15686275f, 0.0f);
        style.Colors[(int)ImGuiCol.ScrollbarGrab] = new Vector4(0.15686275f, 0.15686275f, 0.15686275f, 1.0f);
        style.Colors[(int)ImGuiCol.ScrollbarGrabHovered] = new Vector4(0.23529412f, 0.23529412f, 0.23529412f, 1.0f);
        style.Colors[(int)ImGuiCol.ScrollbarGrabActive] = new Vector4(0.29411766f, 0.29411766f, 0.29411766f, 1.0f);
        style.Colors[(int)ImGuiCol.CheckMark] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.SliderGrab] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.SliderGrabActive] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.Button] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.ButtonHovered] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.ButtonActive] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.Header] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.HeaderHovered] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.HeaderActive] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.Separator] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.SeparatorHovered] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.SeparatorActive] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.ResizeGrip] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.ResizeGripHovered] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.ResizeGripActive] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.Tab] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.TabHovered] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.TabActive] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.TabUnfocused] = new Vector4(0.0f, 0.4509804f, 1.0f, 0.0f);
        style.Colors[(int)ImGuiCol.TabUnfocusedActive] = new Vector4(0.13333334f, 0.25882354f, 0.42352942f, 0.0f);
        style.Colors[(int)ImGuiCol.PlotLines] = new Vector4(0.29411766f, 0.29411766f, 0.29411766f, 1.0f);
        style.Colors[(int)ImGuiCol.PlotLinesHovered] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.PlotHistogram] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.PlotHistogramHovered] = new Vector4(0.7372549f, 0.69411767f, 0.8862745f, 0.54901963f);
        style.Colors[(int)ImGuiCol.TableHeaderBg] = new Vector4(0.1882353f, 0.1882353f, 0.2f, 1.0f);
        style.Colors[(int)ImGuiCol.TableBorderStrong] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.TableBorderLight] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.2901961f);
        style.Colors[(int)ImGuiCol.TableRowBg] = new Vector4(0.0f, 0.0f, 0.0f, 0.0f);
        style.Colors[(int)ImGuiCol.TableRowBgAlt] = new Vector4(1.0f, 1.0f, 1.0f, 0.03433478f);
        style.Colors[(int)ImGuiCol.TextSelectedBg] = new Vector4(0.5019608f, 0.3019608f, 1.0f, 0.54901963f);
        style.Colors[(int)ImGuiCol.DragDropTarget] = new Vector4(1.0f, 1.0f, 0.0f, 0.9f);
        style.Colors[(int)ImGuiCol.NavHighlight] = new Vector4(0.0f, 0.0f, 0.0f, 1.0f);
        style.Colors[(int)ImGuiCol.NavWindowingHighlight] = new Vector4(1.0f, 1.0f, 1.0f, 0.7f);
        style.Colors[(int)ImGuiCol.NavWindowingDimBg] = new Vector4(0.8f, 0.8f, 0.8f, 0.2f);
        style.Colors[(int)ImGuiCol.ModalWindowDimBg] = new Vector4(0.8f, 0.8f, 0.8f, 0.35f);
    }

    private static void SetupDiscordDarkStyle()
    {
        // Discord (Dark) styleBttrDrgn from ImThemes - legacy selectable theme.
        // Start from Dear ImGui dark so any version-specific colors not emitted by
        // ImThemes still have deterministic values, then apply the exported style.
        ImGui.StyleColorsDark();
        ImGuiStylePtr style = ImGui.GetStyle();

        style.Alpha = 1.0f;
        style.DisabledAlpha = 0.6f;
        style.WindowPadding = new Vector2(8.0f, 8.0f);
        style.WindowRounding = 0.0f;
        style.WindowBorderSize = 1.0f;
        style.WindowMinSize = new Vector2(32.0f, 32.0f);
        style.WindowTitleAlign = new Vector2(0.0f, 0.5f);
        style.WindowMenuButtonPosition = ImGuiDir.Left;
        style.ChildRounding = 0.0f;
        style.ChildBorderSize = 1.0f;
        style.PopupRounding = 0.0f;
        style.PopupBorderSize = 1.0f;
        style.FramePadding = new Vector2(4.0f, 3.0f);
        style.FrameRounding = 0.0f;
        style.FrameBorderSize = 0.0f;
        style.ItemSpacing = new Vector2(8.0f, 4.0f);
        style.ItemInnerSpacing = new Vector2(4.0f, 4.0f);
        style.CellPadding = new Vector2(4.0f, 2.0f);
        style.IndentSpacing = 21.0f;
        style.ColumnsMinSpacing = 6.0f;
        style.ScrollbarSize = 14.0f;
        style.ScrollbarRounding = 0.0f;
        style.GrabMinSize = 10.0f;
        style.GrabRounding = 0.0f;
        style.TabRounding = 0.0f;
        style.TabBorderSize = 0.0f;
        style.TabMinWidthForCloseButton = 0.0f;
        style.ColorButtonPosition = ImGuiDir.Right;
        style.ButtonTextAlign = new Vector2(0.5f, 0.5f);
        style.SelectableTextAlign = new Vector2(0.0f, 0.0f);

        style.Colors[(int)ImGuiCol.Text] = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
        style.Colors[(int)ImGuiCol.TextDisabled] = new Vector4(0.49803922f, 0.49803922f, 0.49803922f, 1.0f);
        style.Colors[(int)ImGuiCol.WindowBg] = new Vector4(0.21176471f, 0.22352941f, 0.24705882f, 1.0f);
        style.Colors[(int)ImGuiCol.ChildBg] = new Vector4(0.18431373f, 0.19215687f, 0.21176471f, 1.0f);
        style.Colors[(int)ImGuiCol.PopupBg] = new Vector4(0.078431375f, 0.078431375f, 0.078431375f, 0.94f);
        style.Colors[(int)ImGuiCol.Border] = new Vector4(0.42745098f, 0.42745098f, 0.49803922f, 0.5f);
        style.Colors[(int)ImGuiCol.BorderShadow] = new Vector4(0.0f, 0.0f, 0.0f, 0.0f);
        style.Colors[(int)ImGuiCol.FrameBg] = new Vector4(0.30980393f, 0.32941177f, 0.36078432f, 1.0f);
        style.Colors[(int)ImGuiCol.FrameBgHovered] = new Vector4(0.30980393f, 0.32941177f, 0.36078432f, 1.0f);
        style.Colors[(int)ImGuiCol.FrameBgActive] = new Vector4(0.34509805f, 0.39607844f, 0.9490196f, 1.0f);
        style.Colors[(int)ImGuiCol.TitleBg] = new Vector4(0.18431373f, 0.19215687f, 0.21176471f, 1.0f);
        style.Colors[(int)ImGuiCol.TitleBgActive] = new Vector4(0.1254902f, 0.13333334f, 0.14509805f, 1.0f);
        style.Colors[(int)ImGuiCol.TitleBgCollapsed] = new Vector4(0.1254902f, 0.13333334f, 0.14509805f, 1.0f);
        style.Colors[(int)ImGuiCol.MenuBarBg] = new Vector4(0.1254902f, 0.13333334f, 0.14509805f, 1.0f);
        style.Colors[(int)ImGuiCol.ScrollbarBg] = new Vector4(0.019607844f, 0.019607844f, 0.019607844f, 0.53f);
        style.Colors[(int)ImGuiCol.ScrollbarGrab] = new Vector4(0.30980393f, 0.30980393f, 0.30980393f, 1.0f);
        style.Colors[(int)ImGuiCol.ScrollbarGrabHovered] = new Vector4(0.40784314f, 0.40784314f, 0.40784314f, 1.0f);
        style.Colors[(int)ImGuiCol.ScrollbarGrabActive] = new Vector4(0.50980395f, 0.50980395f, 0.50980395f, 1.0f);
        style.Colors[(int)ImGuiCol.CheckMark] = new Vector4(0.23137255f, 0.64705884f, 0.3647059f, 1.0f);
        style.Colors[(int)ImGuiCol.SliderGrab] = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
        style.Colors[(int)ImGuiCol.SliderGrabActive] = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
        style.Colors[(int)ImGuiCol.Button] = new Vector4(0.30980393f, 0.32941177f, 0.36078432f, 1.0f);
        style.Colors[(int)ImGuiCol.ButtonHovered] = new Vector4(0.40784314f, 0.42745098f, 0.4509804f, 1.0f);
        style.Colors[(int)ImGuiCol.ButtonActive] = new Vector4(0.1254902f, 0.13333334f, 0.14509805f, 1.0f);
        style.Colors[(int)ImGuiCol.Header] = new Vector4(0.30980393f, 0.32941177f, 0.36078432f, 1.0f);
        style.Colors[(int)ImGuiCol.HeaderHovered] = new Vector4(0.40784314f, 0.42745098f, 0.4509804f, 1.0f);
        style.Colors[(int)ImGuiCol.HeaderActive] = new Vector4(0.40784314f, 0.42745098f, 0.4509804f, 1.0f);
        style.Colors[(int)ImGuiCol.Separator] = new Vector4(0.42745098f, 0.42745098f, 0.49803922f, 0.5f);
        style.Colors[(int)ImGuiCol.SeparatorHovered] = new Vector4(0.09803922f, 0.4f, 0.7490196f, 0.78f);
        style.Colors[(int)ImGuiCol.SeparatorActive] = new Vector4(0.09803922f, 0.4f, 0.7490196f, 1.0f);
        style.Colors[(int)ImGuiCol.ResizeGrip] = new Vector4(0.25882354f, 0.5882353f, 0.9764706f, 0.2f);
        style.Colors[(int)ImGuiCol.ResizeGripHovered] = new Vector4(0.25882354f, 0.5882353f, 0.9764706f, 0.67f);
        style.Colors[(int)ImGuiCol.ResizeGripActive] = new Vector4(0.25882354f, 0.5882353f, 0.9764706f, 0.95f);
        style.Colors[(int)ImGuiCol.Tab] = new Vector4(0.18431373f, 0.19215687f, 0.21176471f, 1.0f);
        style.Colors[(int)ImGuiCol.TabHovered] = new Vector4(0.23529412f, 0.24705882f, 0.27058825f, 1.0f);
        style.Colors[(int)ImGuiCol.TabActive] = new Vector4(0.25882354f, 0.27450982f, 0.3019608f, 1.0f);
        style.Colors[(int)ImGuiCol.TabUnfocused] = new Vector4(0.06666667f, 0.101960786f, 0.14509805f, 0.9724f);
        style.Colors[(int)ImGuiCol.TabUnfocusedActive] = new Vector4(0.13333334f, 0.25882354f, 0.42352942f, 1.0f);
        style.Colors[(int)ImGuiCol.PlotLines] = new Vector4(0.60784316f, 0.60784316f, 0.60784316f, 1.0f);
        style.Colors[(int)ImGuiCol.PlotLinesHovered] = new Vector4(0.34509805f, 0.39607844f, 0.9490196f, 1.0f);
        style.Colors[(int)ImGuiCol.PlotHistogram] = new Vector4(0.34509805f, 0.39607844f, 0.9490196f, 1.0f);
        style.Colors[(int)ImGuiCol.PlotHistogramHovered] = new Vector4(0.36078432f, 0.4f, 0.42745098f, 1.0f);
        style.Colors[(int)ImGuiCol.TableHeaderBg] = new Vector4(0.1882353f, 0.1882353f, 0.2f, 1.0f);
        style.Colors[(int)ImGuiCol.TableBorderStrong] = new Vector4(0.30980393f, 0.30980393f, 0.34901962f, 1.0f);
        style.Colors[(int)ImGuiCol.TableBorderLight] = new Vector4(0.22745098f, 0.22745098f, 0.24705882f, 1.0f);
        style.Colors[(int)ImGuiCol.TableRowBg] = new Vector4(0.0f, 0.0f, 0.0f, 0.0f);
        style.Colors[(int)ImGuiCol.TableRowBgAlt] = new Vector4(1.0f, 1.0f, 1.0f, 0.06f);
        style.Colors[(int)ImGuiCol.TextSelectedBg] = new Vector4(0.050980393f, 0.41960785f, 0.85882354f, 1.0f);
        style.Colors[(int)ImGuiCol.DragDropTarget] = new Vector4(0.34509805f, 0.39607844f, 0.9490196f, 1.0f);
        style.Colors[(int)ImGuiCol.NavHighlight] = new Vector4(0.25882354f, 0.5882353f, 0.9764706f, 1.0f);
        style.Colors[(int)ImGuiCol.NavWindowingHighlight] = new Vector4(1.0f, 1.0f, 1.0f, 0.7f);
        style.Colors[(int)ImGuiCol.NavWindowingDimBg] = new Vector4(0.8f, 0.8f, 0.8f, 0.2f);
        style.Colors[(int)ImGuiCol.ModalWindowDimBg] = new Vector4(0.8f, 0.8f, 0.8f, 0.35f);
    }

    private static bool IsRainWorldExperimentalTheme()
        => (prefs?.Theme??string.Empty).Trim().Equals("Rain World (Experimental)",StringComparison.OrdinalIgnoreCase);

    private static string RainWorldThemeFontPath()
    {
        string relDir=Path.Combine("Assets","RainWorldTheme");
        string baseDir=AppContext.BaseDirectory;
        string editorDir=Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar))?.FullName??baseDir;
        string[] dirs={Path.Combine(baseDir,relDir),Path.Combine(editorDir,"ImGui",relDir),baseDir};
        foreach(string dir in dirs)
        {
            try
            {
                if(!Directory.Exists(dir))continue;
                string canonical=Path.Combine(dir,"rainworld-menu-font.otf");
                if(File.Exists(canonical))return Path.GetFullPath(canonical);
                string any=Directory.GetFiles(dir,"*.otf").OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if(!string.IsNullOrWhiteSpace(any))return Path.GetFullPath(any);
            }
            catch{}
        }
        return Path.Combine(baseDir,relDir,"rainworld-menu-font.otf");
    }

    private static void EnsureRainWorldThemeFontLoaded()
    {
        if(rainWorldThemeFontLoaded||!IsRainWorldExperimentalTheme()||renderer==null)return;
        string path=RainWorldThemeFontPath();
        if(!File.Exists(path))
        {
            if(!rainWorldThemeFontMissingLogged)
            {
                rainWorldThemeFontMissingLogged=true;
                Log("Rain World experimental theme font not found: "+path+"; using normal ImGui font fallback.");
            }
            return;
        }
        try
        {
            ImGuiIOPtr io=ImGui.GetIO();
            rainWorldThemeFont=io.Fonts.AddFontFromFileTTF(path,16.0f);
            renderer.RecreateFontDeviceTexture();
            rainWorldThemeFontLoaded=true;
            rainWorldThemeFontMissingLogged=false;
            Log("Rain World experimental theme font loaded: "+path);
        }
        catch(Exception ex)
        {
            if(!rainWorldThemeFontMissingLogged)Log("Rain World experimental theme font load failed: "+ex.Message);
            rainWorldThemeFontMissingLogged=true;
        }
    }

    // Theme presets are allowed to change visual identity, but the editor layout itself must
    // stay invariant. The UI was authored around these 0.3.431 metrics; importing spacing/padding
    // from arbitrary ImThemes presets makes fixed-size tool grids wrap and look "ungrouped".
    private static void ApplyStableRexLayoutMetrics()
    {
        ImGuiStylePtr s=ImGui.GetStyle();
        s.WindowPadding=new Vector2(8.0f,8.0f);
        s.WindowMinSize=new Vector2(32.0f,32.0f);
        s.FramePadding=new Vector2(7.0f,5.0f);
        s.ItemSpacing=new Vector2(6.0f,5.0f);
        s.ItemInnerSpacing=new Vector2(4.0f,4.0f);
        s.CellPadding=new Vector2(4.0f,2.0f);
        s.IndentSpacing=21.0f;
        s.ColumnsMinSpacing=6.0f;
        s.ScrollbarSize=14.0f;
        s.GrabMinSize=10.0f;
    }

    private static void ApplyImGuiTheme()
    {
        string theme=(prefs?.Theme??"Purple Comfy").Trim();
        if(theme.Equals("Light",StringComparison.OrdinalIgnoreCase))
        {
            ImGui.StyleColorsLight();
        }
        else if(theme.Equals("Classic",StringComparison.OrdinalIgnoreCase))
        {
            ImGui.StyleColorsClassic();
        }
        else if(theme.Equals("Discord Dark (Legacy)",StringComparison.OrdinalIgnoreCase))
        {
            SetupDiscordDarkStyle();
        }
        else if(theme.Equals("Rain World (Experimental)",StringComparison.OrdinalIgnoreCase))
        {
            SetupRainWorldExperimentalStyle();
            try{creatureAtlasCache?.PrepareMany(new[]{"UIroundedCorner","UIroundedCornerInside","Menu_Symbol_CheckBox","Menu_Subtle_Slider_Nob","Menu_Symbol_Clear_All","Big_Menu_Arrow","Menu_Symbol_Arrow","GamepadIcon"});}catch{}
        }
        else if(theme.Equals("AdobeInspired",StringComparison.OrdinalIgnoreCase)) SetupAdobeInspiredStyle();
        else if(theme.Equals("Comfortable Dark Cyan",StringComparison.OrdinalIgnoreCase)) SetupComfortableDarkCyanStyle();
        else if(theme.Equals("Darky",StringComparison.OrdinalIgnoreCase)) SetupDarkyStyle();
        else if(theme.Equals("Enemymouse",StringComparison.OrdinalIgnoreCase)) SetupEnemymouseStyle();
        else if(theme.Equals("Everforest",StringComparison.OrdinalIgnoreCase)) SetupEverforestStyle();
        else if(theme.Equals("Excellency",StringComparison.OrdinalIgnoreCase)) SetupExcellencyStyle();
        else if(theme.Equals("Future Dark",StringComparison.OrdinalIgnoreCase)) SetupFutureDarkStyle();
        else if(theme.Equals("Gold",StringComparison.OrdinalIgnoreCase)) SetupGoldStyle();
        else if(theme.Equals("Green Leaf",StringComparison.OrdinalIgnoreCase)) SetupGreenLeafStyle();
        else if(theme.Equals("Modern",StringComparison.OrdinalIgnoreCase)) SetupModernStyle();
        else if(theme.Equals("Moonlight",StringComparison.OrdinalIgnoreCase)) SetupMoonlightStyle();
        else if(theme.Equals("Photoshop",StringComparison.OrdinalIgnoreCase)) SetupPhotoshopStyle();
        else if(theme.Equals("Visual Studio",StringComparison.OrdinalIgnoreCase)) SetupVisualStudioStyle();
        else
        {
            // New REX default. Old Dark/System/Discord Dark preferences migrate here.
            SetupImGuiStyle();
        }

        // Never let a theme preset resize/reflow the editor. Keep its colors, rounding, borders,
        // title alignment, etc., but restore the structural metrics expected by all inspector grids.
        ApplyStableRexLayoutMetrics();
    }

    private static string CatalogColorPath
    {
        get{string d=Path.Combine(RexStateRoot(),"Settings");Directory.CreateDirectory(d);return Path.Combine(d,"catalog-colors.json");}
    }
    private static void LoadCatalogColorOverrides()
    {
        catalogColorOverrides.Clear();try{if(!File.Exists(CatalogColorPath))return;var d=JsonSerializer.Deserialize<Dictionary<string,uint>>(File.ReadAllText(CatalogColorPath));if(d!=null)foreach(var kv in d)catalogColorOverrides[kv.Key]=kv.Value;}catch{}
    }
    private static void SyncMaterialColorOverridesToCore()
    {
        if(core==null)return;
        const string prefix="0:";
        foreach(var kv in catalogColorOverrides)
        {
            if(kv.Key==null||!kv.Key.StartsWith(prefix,StringComparison.Ordinal))continue;
            string name=kv.Key.Substring(prefix.Length);if(string.IsNullOrWhiteSpace(name))continue;
            uint c=kv.Value;int r=(int)(c&255u),g=(int)((c>>8)&255u),b=(int)((c>>16)&255u);
            core.ImGuiSetMaterialColorOverride(name,r,g,b);
        }
    }
    private static void SaveCatalogColorOverrides(){try{File.WriteAllText(CatalogColorPath,JsonSerializer.Serialize(catalogColorOverrides,new JsonSerializerOptions{WriteIndented=true}));}catch{}}
    private static string CatalogColorKey(int tab,string name)=>tab.ToString(System.Globalization.CultureInfo.InvariantCulture)+":"+(name??string.Empty);
    private static Vector4 CatalogItemColor(int tab,MainForm.ImGuiCatalogBridgeItem item)
    {
        uint packed;if(catalogColorOverrides.TryGetValue(CatalogColorKey(tab,item.Name),out packed))return ImGui.ColorConvertU32ToFloat4(packed);
        return new Vector4(item.Color.R/255f,item.Color.G/255f,item.Color.B/255f,1f);
    }
    private static void DrawCatalogSelectedColorPicker(int tab,MainForm.ImGuiCatalogBridgeItem selected)
    {
        if(selected==null||tab==2)return;Vector4 col=CatalogItemColor(tab,selected);string key=CatalogColorKey(tab,selected.Name);
        if(RexImGui.ColorButton("##catalog_selected_color",col,ImGuiColorEditFlags.NoTooltip,new Vector2(24,24)))ImGui.OpenPopup("##catalog_selected_color_popup");
        if(RexImGui.BeginPopup("##catalog_selected_color_popup"))
        {
            Vector3 edit=new Vector3(col.X,col.Y,col.Z);if(RexImGui.ColorPicker3("##catalog_color_picker",ref edit,ImGuiColorEditFlags.NoSidePreview|ImGuiColorEditFlags.NoSmallPreview))
            {
                Vector4 packedColor=new Vector4(edit.X,edit.Y,edit.Z,1f);catalogColorOverrides[key]=ImGui.ColorConvertFloat4ToU32(packedColor);SaveCatalogColorOverrides();
                if(tab==0&&core!=null)core.ImGuiSetMaterialColorOverride(selected.Name,(int)Math.Round(Math.Max(0f,Math.Min(1f,edit.X))*255f),(int)Math.Round(Math.Max(0f,Math.Min(1f,edit.Y))*255f),(int)Math.Round(Math.Max(0f,Math.Min(1f,edit.Z))*255f));
            }
            if(RexImGui.Button("Reset")){catalogColorOverrides.Remove(key);SaveCatalogColorOverrides();if(tab==0&&core!=null)core.ImGuiClearMaterialColorOverride(selected.Name);ImGui.CloseCurrentPopup();}
            ImGui.EndPopup();
        }
    }

    private static bool ComboString(string label,ref string value,string[] choices)
    {
        bool changed=false;string current=value??string.Empty;if(RexImGui.BeginCombo(label,current)){foreach(string c in choices){bool sel=string.Equals(current,c,StringComparison.OrdinalIgnoreCase);if(RexImGui.Selectable(c,sel)){value=c;changed=true;}if(sel)ImGui.SetItemDefaultFocus();}ImGui.EndCombo();}return changed;
    }

    private static Vector4 DevCatalogColor(string group,string name,bool objectItem)
    {
        Vector4[] palette=objectItem?new[]{new Vector4(.48f,.86f,1f,1),new Vector4(.70f,1f,.58f,1),new Vector4(1f,.72f,.43f,1),new Vector4(.92f,.58f,1f,1),new Vector4(1f,.55f,.64f,1),new Vector4(.67f,.74f,1f,1)}:new[]{new Vector4(.54f,.82f,1f,1),new Vector4(.70f,1f,.72f,1),new Vector4(1f,.83f,.48f,1),new Vector4(.82f,.66f,1f,1),new Vector4(1f,.62f,.76f,1),new Vector4(.61f,1f,.93f,1)};
        unchecked{int h=17;foreach(char c in (group??name??string.Empty))h=h*31+c;return palette[(h&0x7fffffff)%palette.Length];}
    }

    private static string RexEditorRoot()
    {
        try{return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));}
        catch{return AppContext.BaseDirectory;}
    }

    private static string RexDataRoot()
    {
        string d=Path.Combine(RexEditorRoot(),"Data");Directory.CreateDirectory(d);return d;
    }

    private static string RexStateRoot()
    {
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrWhiteSpace(local))local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".cache");
        string d=Path.Combine(local,"REX");Directory.CreateDirectory(d);return d;
    }

    private static string SharedDrizzleDataRoot()=>Path.Combine(RexDataRoot(),"Shared Source","Drizzle.Data");
    private static string SharedRainWorldSoundsRoot()=>Path.Combine(RexDataRoot(),"Shared Source","Ambient Sounds");

    private static bool DevAudioFileSignatureValid(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return false;
        try
        {
            using var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            Span<byte> h=stackalloc byte[12];int n=fs.Read(h);
            string ext=Path.GetExtension(path);
            if(ext.Equals(".wav",StringComparison.OrdinalIgnoreCase))return n>=12&&h[0]=='R'&&h[1]=='I'&&h[2]=='F'&&h[3]=='F'&&h[8]=='W'&&h[9]=='A'&&h[10]=='V'&&h[11]=='E';
            if(ext.Equals(".ogg",StringComparison.OrdinalIgnoreCase))return n>=4&&h[0]=='O'&&h[1]=='g'&&h[2]=='g'&&h[3]=='S';
        }catch{}
        return false;
    }

    private static bool SharedAmbientSoundsReady()
    {
        string root=SharedRainWorldSoundsRoot();
        if(!Directory.Exists(root))return false;
        try{return Directory.EnumerateFiles(root,"*",SearchOption.TopDirectoryOnly).Any(DevAudioFileSignatureValid);}
        catch{return false;}
    }

    private static void RefreshAssetBootstrapState()
    {
        string dataRoot=SharedDrizzleDataRoot();
        bool dataReady=File.Exists(Path.Combine(dataRoot,"Graphics","Init.txt"));
        bool soundsReady=SharedAmbientSoundsReady();
        string exporter=core?.ImGuiFindExporterRootForPreview()??string.Empty;
        bool rendererReady=!string.IsNullOrWhiteSpace(exporter)&&File.Exists(Path.Combine(exporter,"proof","BUILD_PROOF.json"));
        lock(assetBootstrapSync)
        {
            assetBootstrapNeeded=!(dataReady&&rendererReady&&soundsReady);
            if(!assetBootstrapNeeded && !firstRunWelcomeOpened && !firstRunWelcomePending)
            {
                bool seen=false;try{seen=File.Exists(FirstRunWelcomeMarkerPath);}catch{}
                if(!seen)firstRunWelcomePending=true;
            }
            if(!assetInstallRunning&&!assetInstallFailed)
            {
                if(!dataReady&&!rendererReady&&!soundsReady)assetInstallStatus="Drizzle.Data, the pinned renderer and Rain World ambient sounds are not installed yet.";
                else if(!dataReady)assetInstallStatus="Drizzle.Data assets are not installed yet.";
                else if(!rendererReady)assetInstallStatus="Pinned Drizzle renderer is not prepared yet.";
                else if(!soundsReady)assetInstallStatus="Rain World ambient sound preview assets are not installed yet.";
                else assetInstallStatus="Editor assets ready.";
            }
        }
    }

    private static string QuoteProcessArg(string value)=>"\""+(value??string.Empty).Replace("\"","\\\"")+"\"";

    private static Process BuildAssetInstallerProcess(string executable,string arguments,string workDir)
    {
        var p=new Process();
        p.StartInfo.FileName=executable;
        p.StartInfo.Arguments=arguments;
        p.StartInfo.WorkingDirectory=workDir;
        p.StartInfo.UseShellExecute=false;
        p.StartInfo.CreateNoWindow=true;
        p.StartInfo.RedirectStandardOutput=true;
        p.StartInfo.RedirectStandardError=true;
        Action<string> onLine=line=>
        {
            if(string.IsNullOrWhiteSpace(line))return;
            lock(assetBootstrapSync)
            {
                if(line.StartsWith("RVE_ASSET_PROGRESS|",StringComparison.Ordinal))
                {
                    string[] parts=line.Split(new[]{'|'},3);
                    if(parts.Length>=2&&float.TryParse(parts[1],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out float f))assetInstallProgress=Math.Clamp(f,0f,1f);
                    if(parts.Length>=3)assetInstallStatus=parts[2];
                }
                else if(line.StartsWith("RVE_ASSET_ERROR|",StringComparison.Ordinal))
                {
                    assetInstallError=line.Substring("RVE_ASSET_ERROR|".Length);
                    assetInstallStatus=assetInstallError;
                }
                else if(line.StartsWith("RVE_ASSET_LOG|",StringComparison.Ordinal))
                {
                    string msg=line.Substring("RVE_ASSET_LOG|".Length);
                    assetInstallLog+=(assetInstallLog.Length==0?"":"\n")+msg;
                    if(assetInstallLog.Length>12000)assetInstallLog=assetInstallLog.Substring(assetInstallLog.Length-12000);
                }
            }
        };
        p.OutputDataReceived+=(o,e)=>{if(e.Data!=null)onLine(e.Data);};
        p.ErrorDataReceived+=(o,e)=>{if(e.Data!=null)onLine(e.Data);};
        p.EnableRaisingEvents=true;
        p.Exited+=(o,e)=>
        {
            int code=-1;try{code=p.ExitCode;}catch{}
            lock(assetBootstrapSync)
            {
                assetInstallRunning=false;
                assetInstallProcess=null;
                if(code==0)
                {
                    assetInstallProgress=1f;
                    assetInstallStatus="Applying downloaded Drizzle assets...";
                    assetInstallApplyPending=true;
                    assetInstallFailed=false;
                }
                else
                {
                    assetInstallFailed=true;
                    if(string.IsNullOrWhiteSpace(assetInstallError))assetInstallError="Installer exited with code "+code.ToString(System.Globalization.CultureInfo.InvariantCulture)+".";
                    assetInstallStatus=assetInstallError;
                }
            }
        };
        return p;
    }

    private static void StartAssetBootstrapInstall()
    {
        lock(assetBootstrapSync)
        {
            if(assetInstallRunning)return;
            assetInstallFailed=false;assetInstallError=string.Empty;assetInstallLog=string.Empty;assetInstallProgress=.01f;assetInstallStatus="Starting Drizzle asset installer...";assetInstallApplyPending=false;
        }
        string exporter=core?.ImGuiFindExporterRootForPreview()??string.Empty;
        if(string.IsNullOrWhiteSpace(exporter))
        {
            lock(assetBootstrapSync){assetInstallFailed=true;assetInstallStatus=assetInstallError="Exporter folder could not be found in this Rain Editor Xtreme package.";}
            return;
        }
        string package=Path.GetFullPath(Path.Combine(exporter,".."));
        string script=Path.Combine(package,"Editor","Tools","install_drizzle_assets.py");
        if(!File.Exists(script))
        {
            lock(assetBootstrapSync){assetInstallFailed=true;assetInstallStatus=assetInstallError="Drizzle asset installer is missing: "+script;}
            return;
        }
        string args=QuoteProcessArg(script)+" --package-root "+QuoteProcessArg(package);
        Process p=null;
        try
        {
            p=BuildAssetInstallerProcess("python",args,package);p.Start();
        }
        catch
        {
            try{p?.Dispose();}catch{}
            try{p=BuildAssetInstallerProcess("py","-3 "+args,package);p.Start();}
            catch(Exception ex)
            {
                try{p?.Dispose();}catch{}
                lock(assetBootstrapSync){assetInstallFailed=true;assetInstallStatus=assetInstallError="Could not start Python for Drizzle setup: "+ex.Message;}
                return;
            }
        }
        lock(assetBootstrapSync){assetInstallProcess=p;assetInstallRunning=true;}
        p.BeginOutputReadLine();p.BeginErrorReadLine();
    }

    private static void DrawAssetBootstrapGate()
    {
        bool apply=false;
        lock(assetBootstrapSync){if(assetInstallApplyPending&&!assetInstallRunning){assetInstallApplyPending=false;apply=true;}}
        if(apply)
        {
            bool reload=core?.ImGuiReloadEditorAssets()??false;
            devSoundSamplesLoaded=false;devSoundFileByName.Clear();
            RefreshAssetBootstrapState();
            lock(assetBootstrapSync)
            {
                if(assetBootstrapNeeded)
                {
                    assetInstallFailed=true;
                    assetInstallError=reload?"Assets were installed, but the readiness check still failed.":"Assets downloaded, but the editor could not reload Drizzle.Data.";
                    assetInstallStatus=assetInstallError;
                }
            }
        }
        lock(assetBootstrapSync){if(!assetBootstrapNeeded)return;}

        ImGuiViewportPtr vp=ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(vp.WorkPos);ImGui.SetNextWindowSize(vp.WorkSize);
        ImGui.Begin("##RVEAssetGate",ImGuiWindowFlags.NoDecoration|ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoResize|ImGuiWindowFlags.NoSavedSettings);
        Vector2 avail=ImGui.GetContentRegionAvail();
        Vector2 size=new Vector2(Math.Min(720f,Math.Max(480f,avail.X-80f)),Math.Min(520f,Math.Max(360f,avail.Y-80f)));
        ImGui.SetCursorPos(new Vector2(Math.Max(20f,(avail.X-size.X)*.5f),Math.Max(20f,(avail.Y-size.Y)*.5f)));
        RexImGui.BeginChild("##DrizzleBootstrap",size,true);
        ImGui.Text("Editor assets / Drizzle setup");RexImGui.Separator();
        ImGui.TextWrapped("Rain Editor Xtreme installs Drizzle.Data, the pinned official renderer, and the Ambient Sounds subset used by the Sound DevTools preview. Sound files stay on disk and are streamed only while Play is active.");
        ImGui.Spacing();
        string dataRoot=SharedDrizzleDataRoot();
        bool dataReady=File.Exists(Path.Combine(dataRoot,"Graphics","Init.txt"));
        string exporter=core?.ImGuiFindExporterRootForPreview()??string.Empty;
        bool rendererReady=!string.IsNullOrWhiteSpace(exporter)&&File.Exists(Path.Combine(exporter,"proof","BUILD_PROOF.json"));
        bool soundsReady=SharedAmbientSoundsReady();
        ImGui.BulletText("Drizzle.Data: "+(dataReady?"Ready":"Missing"));
        ImGui.BulletText("Pinned Drizzle renderer: "+(rendererReady?"Ready":"Missing"));
        ImGui.BulletText("Rain World Ambient Sounds: "+(soundsReady?"Ready":"Missing"));
        float progress;string status,error,log;bool running,failed;
        lock(assetBootstrapSync){progress=assetInstallProgress;status=assetInstallStatus;error=assetInstallError;log=assetInstallLog;running=assetInstallRunning;failed=assetInstallFailed;}
        ImGui.Spacing();RexImGui.ProgressBar(progress,new Vector2(-1,26),$"{Math.Clamp(progress,0f,1f)*100f:0}%");
        ImGui.TextWrapped(status??string.Empty);
        if(failed&&!string.IsNullOrWhiteSpace(error)){ImGui.Spacing();ImGui.TextWrapped("Error: "+error);}
        if(!string.IsNullOrWhiteSpace(log))
        {
            ImGui.Spacing();ImGui.TextDisabled("Installer log");
            RexImGui.BeginChild("##assetlog",new Vector2(0,145),true,ImGuiWindowFlags.HorizontalScrollbar);
            ImGui.TextUnformatted(log);if(running)ImGui.SetScrollHereY(1f);ImGui.EndChild();
        }
        ImGui.SetCursorPosY(Math.Max(ImGui.GetCursorPosY()+8,size.Y-55));
        if(!running)
        {
            if(RexImGui.Button(failed?"Retry":"Download / Prepare Assets",new Vector2(250,34)))StartAssetBootstrapInstall();
            ImGui.SameLine();if(RexImGui.Button("Close Editor",new Vector2(130,34)))RequestUnsavedAction("Exit editor",()=>CommitEditorClose("close-editor-button"));
        }
        else
        {
            ImGui.BeginDisabled();RexImGui.Button("Installing...",new Vector2(250,34));ImGui.EndDisabled();
            ImGui.SameLine();if(RexImGui.Button("Cancel",new Vector2(130,34)))
            {
                Process proc=null;lock(assetBootstrapSync)proc=assetInstallProcess;
                try{proc?.Kill(true);}catch{try{proc?.Kill();}catch{}}
            }
        }
        ImGui.EndChild();ImGui.End();
    }

    private static int KeybindModifierMask()
    {
        ImGuiIOPtr io=ImGui.GetIO();int mask=0;if(io.KeyCtrl)mask|=1;if(io.KeyShift)mask|=2;if(io.KeyAlt)mask|=4;return mask;
    }

    private static bool KeybindParseAlternative(string alternative,out int modifiers,out string keyToken)
    {
        modifiers=0;keyToken=string.Empty;if(string.IsNullOrWhiteSpace(alternative))return false;
        foreach(string raw in alternative.Split('+'))
        {
            string part=raw.Trim();if(part.Length==0)continue;
            if(part.Equals("Ctrl",StringComparison.OrdinalIgnoreCase)||part.Equals("Control",StringComparison.OrdinalIgnoreCase)){modifiers|=1;continue;}
            if(part.Equals("Shift",StringComparison.OrdinalIgnoreCase)){modifiers|=2;continue;}
            if(part.Equals("Alt",StringComparison.OrdinalIgnoreCase)){modifiers|=4;continue;}
            keyToken=part;
        }
        return modifiers!=0||keyToken.Length!=0;
    }

    private static string KeybindCompose(int modifiers,string keyToken)
    {
        var parts=new List<string>();if((modifiers&1)!=0)parts.Add("Ctrl");if((modifiers&2)!=0)parts.Add("Shift");if((modifiers&4)!=0)parts.Add("Alt");if(!string.IsNullOrWhiteSpace(keyToken))parts.Add(keyToken.Trim());return parts.Count==0?"None":string.Join("+",parts);
    }

    private static bool KeybindTryMouseButton(string token,out ImGuiMouseButton button)
    {
        button=ImGuiMouseButton.Left;string n=(token??string.Empty).Trim().Replace("_"," ");
        if(n.Equals("Left Mouse",StringComparison.OrdinalIgnoreCase)||n.Equals("Mouse Left",StringComparison.OrdinalIgnoreCase)){button=ImGuiMouseButton.Left;return true;}
        if(n.Equals("Right Mouse",StringComparison.OrdinalIgnoreCase)||n.Equals("Mouse Right",StringComparison.OrdinalIgnoreCase)){button=ImGuiMouseButton.Right;return true;}
        if(n.Equals("Middle Mouse",StringComparison.OrdinalIgnoreCase)||n.Equals("Mouse Middle",StringComparison.OrdinalIgnoreCase)){button=ImGuiMouseButton.Middle;return true;}
        if(n.Equals("Mouse 4",StringComparison.OrdinalIgnoreCase)||n.Equals("XButton1",StringComparison.OrdinalIgnoreCase)){button=(ImGuiMouseButton)3;return true;}
        if(n.Equals("Mouse 5",StringComparison.OrdinalIgnoreCase)||n.Equals("XButton2",StringComparison.OrdinalIgnoreCase)){button=(ImGuiMouseButton)4;return true;}
        return false;
    }

    private static MouseButtons KeybindWinFormsMouseButton(ImGuiMouseButton button)
    {
        if(button==ImGuiMouseButton.Left)return MouseButtons.Left;if(button==ImGuiMouseButton.Right)return MouseButtons.Right;if(button==ImGuiMouseButton.Middle)return MouseButtons.Middle;if((int)button==3)return MouseButtons.XButton1;if((int)button==4)return MouseButtons.XButton2;return MouseButtons.None;
    }

    private static bool KeybindTryImGuiKey(string token,out ImGuiKey key)
    {
        key=ImGuiKey.None;string raw=(token??string.Empty).Trim();if(raw.Length==0)return false;
        string n=raw.Replace(" ",string.Empty);
        if(n.Equals("Esc",StringComparison.OrdinalIgnoreCase))n="Escape";
        if(n.Equals("UpArrow",StringComparison.OrdinalIgnoreCase)||n.Equals("Up",StringComparison.OrdinalIgnoreCase))n="UpArrow";
        if(n.Equals("DownArrow",StringComparison.OrdinalIgnoreCase)||n.Equals("Down",StringComparison.OrdinalIgnoreCase))n="DownArrow";
        if(n.Equals("LeftArrow",StringComparison.OrdinalIgnoreCase)||n.Equals("Left",StringComparison.OrdinalIgnoreCase))n="LeftArrow";
        if(n.Equals("RightArrow",StringComparison.OrdinalIgnoreCase)||n.Equals("Right",StringComparison.OrdinalIgnoreCase))n="RightArrow";
        if(n.Length==1&&char.IsDigit(n[0]))n="_"+n;
        if(n.StartsWith("NumPad",StringComparison.OrdinalIgnoreCase))n="Keypad"+n.Substring(6);
        return Enum.TryParse(n,true,out key)&&key!=ImGuiKey.None;
    }

    private static bool KeybindModifierPressed(int modifiers)
    {
        string[] names=(modifiers&1)!=0?new[]{"LeftCtrl","RightCtrl"}:Array.Empty<string>();
        foreach(string n in names)if(Enum.TryParse<ImGuiKey>(n,true,out var k)&&ImGui.IsKeyPressed(k,false))return true;
        names=(modifiers&2)!=0?new[]{"LeftShift","RightShift"}:Array.Empty<string>();
        foreach(string n in names)if(Enum.TryParse<ImGuiKey>(n,true,out var k)&&ImGui.IsKeyPressed(k,false))return true;
        names=(modifiers&4)!=0?new[]{"LeftAlt","RightAlt"}:Array.Empty<string>();
        foreach(string n in names)if(Enum.TryParse<ImGuiKey>(n,true,out var k)&&ImGui.IsKeyPressed(k,false))return true;
        return false;
    }

    private static bool KeybindPressed(string binding)
    {
        if(string.IsNullOrWhiteSpace(binding)||binding.Trim().Equals("None",StringComparison.OrdinalIgnoreCase))return false;
        int currentMods=KeybindModifierMask();
        foreach(string raw in binding.Split('/'))
        {
            if(!KeybindParseAlternative(raw,out int mods,out string token)||mods!=currentMods)continue;
            if(string.IsNullOrWhiteSpace(token)){if(mods!=0&&KeybindModifierPressed(mods))return true;continue;}
            if(token.Equals("Mouse Wheel",StringComparison.OrdinalIgnoreCase)){if(Math.Abs(ImGui.GetIO().MouseWheel)>.001f)return true;continue;}
            if(KeybindTryMouseButton(token,out ImGuiMouseButton mb)){if(ImGui.IsMouseClicked(mb))return true;continue;}
            if(KeybindTryImGuiKey(token,out ImGuiKey key)&&ImGui.IsKeyPressed(key,false))return true;
        }
        return false;
    }

    private static bool KeybindDown(string binding)
    {
        if(string.IsNullOrWhiteSpace(binding)||binding.Trim().Equals("None",StringComparison.OrdinalIgnoreCase))return false;
        int currentMods=KeybindModifierMask();
        foreach(string raw in binding.Split('/'))
        {
            if(!KeybindParseAlternative(raw,out int mods,out string token)||mods!=currentMods)continue;
            if(string.IsNullOrWhiteSpace(token))return true;
            if(token.Equals("Mouse Wheel",StringComparison.OrdinalIgnoreCase))continue;
            if(KeybindTryMouseButton(token,out ImGuiMouseButton mb)){if(ImGui.IsMouseDown(mb))return true;continue;}
            if(KeybindTryImGuiKey(token,out ImGuiKey key)&&ImGui.IsKeyDown(key))return true;
        }
        return false;
    }

    private static bool KeybindTryConfiguredMouseButton(string binding,out ImGuiMouseButton button,out int requiredModifiers)
    {
        button=ImGuiMouseButton.Middle;requiredModifiers=0;if(string.IsNullOrWhiteSpace(binding))return false;
        foreach(string raw in binding.Split('/'))if(KeybindParseAlternative(raw,out int mods,out string token)&&KeybindTryMouseButton(token,out button)){requiredModifiers=mods;return true;}
        return false;
    }

    private static bool KeybindWheelActive(string binding)
    {
        if(Math.Abs(ImGui.GetIO().MouseWheel)<=.001f||string.IsNullOrWhiteSpace(binding))return false;int currentMods=KeybindModifierMask();
        foreach(string raw in binding.Split('/'))if(KeybindParseAlternative(raw,out int mods,out string token)&&mods==currentMods&&token.Equals("Mouse Wheel",StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    private static string KeybindDisplayForImGuiKey(ImGuiKey key)
    {
        string n=key.ToString();if(n.Length==2&&n[0]=='_'&&char.IsDigit(n[1]))return n.Substring(1);
        if(n.EndsWith("Arrow",StringComparison.Ordinal))return n.Substring(0,n.Length-5)+" Arrow";
        if(n.StartsWith("Keypad",StringComparison.Ordinal))return "NumPad "+n.Substring(6);
        return n switch
        {
            "PageUp"=>"Page Up","PageDown"=>"Page Down","CapsLock"=>"Caps Lock","ScrollLock"=>"Scroll Lock","NumLock"=>"Num Lock","PrintScreen"=>"Print Screen",
            "LeftBracket"=>"Left Bracket","RightBracket"=>"Right Bracket","GraveAccent"=>"Grave Accent","KeypadDecimal"=>"NumPad Decimal","KeypadDivide"=>"NumPad Divide","KeypadMultiply"=>"NumPad Multiply","KeypadSubtract"=>"NumPad Subtract","KeypadAdd"=>"NumPad Add","KeypadEnter"=>"NumPad Enter",
            _=>n
        };
    }

    private static bool TryImGuiKeyToWinFormsKey(ImGuiKey key,out Keys result)
    {
        result=Keys.None;string n=key.ToString();
        if(n.Length==1&&char.IsLetter(n[0]))return Enum.TryParse(n,true,out result);
        if(n.Length==2&&n[0]=='_'&&char.IsDigit(n[1])){result=(Keys)((int)Keys.D0+(n[1]-'0'));return true;}
        if(n.Length>=2&&n[0]=='F'&&int.TryParse(n.Substring(1),out int fn)&&fn>=1&&fn<=24){result=(Keys)((int)Keys.F1+fn-1);return true;}
        if(n.StartsWith("Keypad",StringComparison.Ordinal)&&int.TryParse(n.Substring(6),out int kn)&&kn>=0&&kn<=9){result=(Keys)((int)Keys.NumPad0+kn);return true;}
        switch(n)
        {
            case "LeftCtrl":case "RightCtrl":result=Keys.ControlKey;return true;case "LeftShift":case "RightShift":result=Keys.ShiftKey;return true;case "LeftAlt":case "RightAlt":result=Keys.Menu;return true;
            case "UpArrow":result=Keys.Up;return true;case "DownArrow":result=Keys.Down;return true;case "LeftArrow":result=Keys.Left;return true;case "RightArrow":result=Keys.Right;return true;
            case "Escape":result=Keys.Escape;return true;case "Enter":case "KeypadEnter":result=Keys.Enter;return true;case "Tab":result=Keys.Tab;return true;case "Backspace":result=Keys.Back;return true;case "Space":result=Keys.Space;return true;
            case "Insert":result=Keys.Insert;return true;case "Delete":result=Keys.Delete;return true;case "Home":result=Keys.Home;return true;case "End":result=Keys.End;return true;case "PageUp":result=Keys.PageUp;return true;case "PageDown":result=Keys.PageDown;return true;
            case "CapsLock":result=Keys.CapsLock;return true;case "ScrollLock":result=Keys.Scroll;return true;case "NumLock":result=Keys.NumLock;return true;case "PrintScreen":result=Keys.PrintScreen;return true;case "Pause":result=Keys.Pause;return true;
            case "Apostrophe":result=Keys.OemQuotes;return true;case "Comma":result=Keys.Oemcomma;return true;case "Minus":result=Keys.OemMinus;return true;case "Period":result=Keys.OemPeriod;return true;case "Slash":result=Keys.OemQuestion;return true;case "Semicolon":result=Keys.OemSemicolon;return true;case "Equal":result=Keys.Oemplus;return true;case "LeftBracket":result=Keys.OemOpenBrackets;return true;case "Backslash":result=Keys.OemPipe;return true;case "RightBracket":result=Keys.OemCloseBrackets;return true;case "GraveAccent":result=Keys.Oemtilde;return true;
            case "KeypadDecimal":result=Keys.Decimal;return true;case "KeypadDivide":result=Keys.Divide;return true;case "KeypadMultiply":result=Keys.Multiply;return true;case "KeypadSubtract":result=Keys.Subtract;return true;case "KeypadAdd":result=Keys.Add;return true;
        }
        return false;
    }

    private static readonly ImGuiKey[] ForwardableImGuiKeys=Enum.GetValues(typeof(ImGuiKey)).Cast<ImGuiKey>().Where(k=>TryImGuiKeyToWinFormsKey(k,out _)).ToArray();
    private static bool KeybindIsModifierImGuiKey(ImGuiKey key){string n=key.ToString();return n=="LeftCtrl"||n=="RightCtrl"||n=="LeftShift"||n=="RightShift"||n=="LeftAlt"||n=="RightAlt"||n=="LeftSuper"||n=="RightSuper";}

    private static bool TryCaptureKeybind(out string binding)
    {
        binding=string.Empty;if(ImGui.GetFrameCount()<=keybindCaptureFrame)return false;
        int mods=KeybindModifierMask();if(mods!=0)keybindCaptureModifierMask|=mods;
        foreach(ImGuiKey key in ForwardableImGuiKeys)
        {
            if(KeybindIsModifierImGuiKey(key)||!ImGui.IsKeyPressed(key,false))continue;
            binding=KeybindCompose(mods|keybindCaptureModifierMask,KeybindDisplayForImGuiKey(key));keybindCaptureModifierMask=0;return true;
        }
        for(int i=0;i<5;i++)
        {
            ImGuiMouseButton mb=(ImGuiMouseButton)i;if(!ImGui.IsMouseClicked(mb))continue;
            string name=i==0?"Left Mouse":i==1?"Right Mouse":i==2?"Middle Mouse":i==3?"Mouse 4":"Mouse 5";
            binding=KeybindCompose(mods|keybindCaptureModifierMask,name);keybindCaptureModifierMask=0;return true;
        }
        if(Math.Abs(ImGui.GetIO().MouseWheel)>.001f){binding=KeybindCompose(mods|keybindCaptureModifierMask,"Mouse Wheel");keybindCaptureModifierMask=0;return true;}
        if(mods==0&&keybindCaptureModifierMask!=0){binding=KeybindCompose(keybindCaptureModifierMask,string.Empty);keybindCaptureModifierMask=0;return true;}
        return false;
    }

    private static void SyncDebugLoggingPreference()
    {
        bool enabled=prefs!=null&&prefs.EnableDebugLogging;RuntimeObjectLog.SetEnabled(enabled);LightingDebugLog.SetEnabled(enabled);
    }


    private static void FirstRunWelcomeShortcutRow(string action,string shortcut)
    {
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);ImGui.TextUnformatted(action);
        ImGui.TableSetColumnIndex(1);ImGui.TextColored(new Vector4(.72f,.76f,1f,1f),shortcut);
    }

    private static void DrawFirstRunWelcomeShortcuts()
    {
        ImGui.TextWrapped("These are the editor shortcuts currently implemented in Rain Editor Xtreme.");
        ImGui.Spacing();
        if(ImGui.BeginTable("##welcome_shortcuts",2,ImGuiTableFlags.BordersInnerH|ImGuiTableFlags.RowBg|ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Action",ImGuiTableColumnFlags.WidthStretch,.66f);
            ImGui.TableSetupColumn("Shortcut",ImGuiTableColumnFlags.WidthStretch,.34f);
            ImGui.TableHeadersRow();
            FirstRunWelcomeShortcutRow("Switch Level Editor / World Editor",prefs.KeySwitchEditorTab);
            FirstRunWelcomeShortcutRow("Copy selection",prefs.KeyCopy);FirstRunWelcomeShortcutRow("Paste selection",prefs.KeyPaste);
            FirstRunWelcomeShortcutRow("Undo",prefs.KeyUndo);FirstRunWelcomeShortcutRow("Redo",prefs.KeyRedo);
            FirstRunWelcomeShortcutRow("Preview mode",prefs.KeyPreviewToggle);FirstRunWelcomeShortcutRow("Toggle grid",prefs.KeyGridToggle);FirstRunWelcomeShortcutRow("Render room",prefs.KeyRenderLevel);
            FirstRunWelcomeShortcutRow("Create room",prefs.KeyCreateLevel);FirstRunWelcomeShortcutRow("Load room",prefs.KeyLoadRoom);FirstRunWelcomeShortcutRow("Save room",prefs.KeySaveRoom);FirstRunWelcomeShortcutRow("Save room as",prefs.KeySaveAs);
            FirstRunWelcomeShortcutRow("New project",prefs.KeyNewProject);FirstRunWelcomeShortcutRow("Load project",prefs.KeyLoadProject);FirstRunWelcomeShortcutRow("Save project",prefs.KeySaveProject);
            FirstRunWelcomeShortcutRow("Force tile placement","Hold "+prefs.KeyForcePlacement+" while placing the tile");FirstRunWelcomeShortcutRow("Force tile geometry","Hold "+prefs.KeyForceGeometry+" while placing the tile");FirstRunWelcomeShortcutRow("Force DevTools item with requirements","Hold "+prefs.KeyForcePlacement+" while placing it");
            FirstRunWelcomeShortcutRow("Cycle layers / rotate Geometry mask",prefs.KeyCycleWorkLayer);FirstRunWelcomeShortcutRow("Layer keys (toggle in Geometry)",prefs.KeyWorkLayer1+" / "+prefs.KeyWorkLayer2+" / "+prefs.KeyWorkLayer3);
            FirstRunWelcomeShortcutRow("Geometry tool navigation",prefs.KeyGeometryUp+" / "+prefs.KeyGeometryDown+" / "+prefs.KeyGeometryPrevious+" / "+prefs.KeyGeometryNext);
            FirstRunWelcomeShortcutRow("Brush / asset previous",prefs.KeyBrushPrevious);FirstRunWelcomeShortcutRow("Brush / asset next",prefs.KeyBrushNext);
            FirstRunWelcomeShortcutRow("Geometry rectangle brush","Hold "+prefs.KeyGeometryRectangleModifier+" + drag");FirstRunWelcomeShortcutRow("Geometry circle brush","Hold "+prefs.KeyGeometryCircleModifier+" + drag");FirstRunWelcomeShortcutRow("Geometry line brush","Hold "+prefs.KeyGeometryLine+" + drag");FirstRunWelcomeShortcutRow("Select Geometry / Tiles area","Hold "+prefs.KeyAreaSelectionModifier+" + drag");
            FirstRunWelcomeShortcutRow("Environment / Geometry / Tiles / Cameras",prefs.KeyModeEnvironment+" / "+prefs.KeyModeGeometry+" / "+prefs.KeyModeTiles+" / "+prefs.KeyModeCameras);
            FirstRunWelcomeShortcutRow("Light / Effects / Props / Misc",prefs.KeyModeLight+" / "+prefs.KeyModeEffects+" / "+prefs.KeyModeProps+" / "+prefs.KeyModeMisc);
            FirstRunWelcomeShortcutRow("Preview / Dev Tools",prefs.KeyModePreview+" / "+prefs.KeyModeDevTools);
            FirstRunWelcomeShortcutRow("Rotate slope / beam / tile / selection",prefs.KeyRotate);FirstRunWelcomeShortcutRow("Pan canvas",prefs.KeyPan);FirstRunWelcomeShortcutRow("Zoom canvas",prefs.KeyZoom);
            FirstRunWelcomeShortcutRow("World Editor: connect shortcut","Hold "+prefs.KeyWorldConnectModifier+" + click");FirstRunWelcomeShortcutRow("World Editor: disconnect shortcut","Hold "+prefs.KeyWorldDisconnectModifier+" + click");FirstRunWelcomeShortcutRow("World Editor: cancel connection/condition pick",prefs.KeyWorldCancel);FirstRunWelcomeShortcutRow("World Map: cycle room HUD map layer","Hold "+prefs.KeyWorldMapLayerModifier+" + Left Click room");FirstRunWelcomeShortcutRow("World Map: brush size","Hold "+prefs.KeyWorldMapBrushSizeModifier+" + Mouse Wheel");
            ImGui.EndTable();
        }
        ImGui.Spacing();RexImGui.Separator();ImGui.Spacing();ImGui.TextColored(new Vector4(.78f,.82f,1f,1f),"Props mode");
        ImGui.BulletText(prefs.KeyPropLeft+" / "+prefs.KeyPropRight+": change prop group, or move the selected prop left / right.");
        ImGui.BulletText(prefs.KeyPropUp+" / "+prefs.KeyPropDown+": change prop item, or move the selected prop up / down.");
        ImGui.BulletText(prefs.KeyPropPlace+": place the selected prop at the mouse.");ImGui.BulletText(prefs.KeyPropSample+": sample the selected prop back into the catalog.");ImGui.BulletText(prefs.KeyPropDelete+": delete the selected prop.");
    }

    private static void DrawFirstRunWelcomePopup()
    {
        if(firstRunWelcomePending&&!firstRunWelcomeOpened)
        {
            ImGui.OpenPopup("Welcome to Rain Editor Xtreme!");
            firstRunWelcomeOpened=true;
        }
        if(!firstRunWelcomeOpened)return;

        ImGuiViewportPtr vp=ImGui.GetMainViewport();
        Vector2 size=new Vector2(Math.Min(900f,Math.Max(560f,vp.WorkSize.X-90f)),Math.Min(700f,Math.Max(430f,vp.WorkSize.Y-90f)));
        ImGui.SetNextWindowPos(vp.WorkPos+vp.WorkSize*.5f,ImGuiCond.Appearing,new Vector2(.5f,.5f));
        ImGui.SetNextWindowSize(size,ImGuiCond.Appearing);
        ImGuiWindowFlags flags=ImGuiWindowFlags.NoCollapse|ImGuiWindowFlags.NoSavedSettings;
        bool popupOpen=true;
        if(!RexImGui.BeginPopupModal("Welcome to Rain Editor Xtreme!",ref popupOpen,flags))
        {
            if(!popupOpen)MarkFirstRunWelcomeSeen();
            else firstRunWelcomeOpened=false;
            return;
        }

        float footer=48f;
        RexImGui.BeginChild("##welcome_body",new Vector2(0,-footer),false);
        if(ImGui.BeginTabBar("##welcome_tabs"))
        {
            if(RexImGui.BeginTabItem("Welcome"))
            {
                ImGui.Spacing();
                ImGui.TextColored(new Vector4(.74f,.78f,1f,1f),"Welcome to the Rain Editor Xtreme!");
                ImGui.TextDisabled("some tips:");
                ImGui.Spacing();

                ImGui.TextWrapped("tabs: switch between world editor and level editor tabs, level editor tabs lets you create and decorate a room with many unique feature such as integrated devtools and preview mode! World editor lets you edit your room when its fully done and link connections to other rooms and conditions!");
                ImGui.Spacing();
                ImGui.TextWrapped("File: You can add/save/load projects/open devtools settings.txt/save devtools settings and more");
                ImGui.Spacing();
                ImGui.TextWrapped("What project means? Means you can build an entire region or group of arenas and everything will be saved in one spot, you can open your region by just opening the project, which means you can edit rooms and regions without closing the editor and not opening Rain World to check how it looks!");
                ImGui.Spacing();
                ImGui.TextWrapped("You can enable preview mode by going to the level editor and then misc! (full camera wip)");
                ImGui.Spacing();
                ImGui.TextWrapped("Preview Mode lets you see how the room looks in-game without closing the editor and opening Rain World. There are many features you can test in Preview Mode, such as rain intensity, in-game time and DevTools.");
                ImGui.Spacing();
                ImGui.TextWrapped("This editor has DevTools integration, which means you can completely edit your room and region from the editor without closing it. Some things may not be as visually accurate as Rain World itself, but they will still work in Rain World; most of the integration is visually accurate.");
                ImGui.Spacing();
                ImGui.TextWrapped("I guess that's it! Enjoy editing your room/region!");
                ImGui.EndTabItem();
            }
            if(RexImGui.BeginTabItem("Shortcuts"))
            {
                ImGui.Spacing();DrawFirstRunWelcomeShortcuts();ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.EndChild();

        RexImGui.Separator();
        float bw=150f;ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(),ImGui.GetWindowContentRegionMax().X-bw));
        if(RexImGui.Button("Got it!",new Vector2(bw,32f)))
        {
            MarkFirstRunWelcomeSeen();ImGui.CloseCurrentPopup();
        }
        if(!popupOpen){MarkFirstRunWelcomeSeen();ImGui.CloseCurrentPopup();}
        ImGui.EndPopup();
    }

    private static void MarkFirstRunWelcomeSeen()
    {
        try
        {
            string dir=Path.GetDirectoryName(FirstRunWelcomeMarkerPath)??string.Empty;
            if(!string.IsNullOrWhiteSpace(dir))Directory.CreateDirectory(dir);
            File.WriteAllText(FirstRunWelcomeMarkerPath,"seen");
        }catch{}
        firstRunWelcomePending=false;firstRunWelcomeOpened=false;
    }

    private static void HandleGlobalEditorShortcuts()
    {
        if(!showPreferences&&!string.IsNullOrEmpty(keybindCaptureId)){keybindCaptureId=string.Empty;keybindCaptureModifierMask=0;}
        if(firstRunWelcomePending||firstRunWelcomeOpened||!string.IsNullOrEmpty(keybindCaptureId)||prefs==null)return;
        var io=ImGui.GetIO();if(io.WantTextInput)return;

        if(KeybindPressed(prefs.KeySwitchEditorTab))
        {
            if(mainEditorTab==MainEditorTab.WorldEditor)SetMainEditorTab(MainEditorTab.LevelEditor);
            else if(ProjectWorldEditorAvailable())SetMainEditorTab(MainEditorTab.WorldEditor);
            shortcutConsumedThisFrame=true;return;
        }
        if(mainEditorTab!=MainEditorTab.LevelEditor)return;

        if(core?.Document!=null)
        {
            string[] modeBindings={prefs.KeyModeEnvironment,prefs.KeyModeGeometry,prefs.KeyModeTiles,prefs.KeyModeCameras,prefs.KeyModeLight,prefs.KeyModeEffects,prefs.KeyModeProps,prefs.KeyModeMisc};
            for(int i=0;i<modeBindings.Length;i++)if(KeybindPressed(modeBindings[i]))
            {
                if(!renderedPreviewLevelMode)core.ImGuiSetMode(i);shortcutConsumedThisFrame=true;return;
            }
            if(KeybindPressed(prefs.KeyModePreview)){core.ImGuiSetMode(8);shortcutConsumedThisFrame=true;return;}
            if(KeybindPressed(prefs.KeyModeDevTools)){if(!renderedPreviewLevelMode)core.SetPreviewModeEnabled(true);core.ImGuiSetMode(9);shortcutConsumedThisFrame=true;return;}
            if(KeybindPressed(prefs.KeyRenderLevel)&&!core.ImGuiOfficialRenderRunning)
            {
                if(ProjectHasActiveProjectForRender())ProjectRequestRenderNameUi();else{core.ImGuiStartOfficialRender();showOfficialRenderWindow=true;}shortcutConsumedThisFrame=true;return;
            }
        }

        if(KeybindPressed(prefs.KeyLoadProject)){ProjectLoadDialog();shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeySaveProject)){ProjectSave();shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyNewProject)){ProjectOpenNewWizard();shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyCreateLevel)){showNewLevel=true;shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyLoadRoom)){OpenLevelFilePicker();shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeySaveRoom)){if(!renderedPreviewLevelMode&&core?.Document!=null)core.ImGuiSave();shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeySaveAs)){if(core?.Document!=null)SaveLevelAsPicker();shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyGridToggle)){core.ImGuiSetGridVisible(!core.ShowGrid);shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyPreviewToggle)){if(!renderedPreviewLevelMode)core.SetPreviewModeEnabled(!core.PreviewMode);shortcutConsumedThisFrame=true;return;}

        bool devUndoMode=core?.CurrentMode==EditMode.DevTools;
        if(KeybindPressed(prefs.KeyUndo)){if(devUndoMode)DevToolsUndo();else core.ImGuiUndo();shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyRedo)){if(devUndoMode)DevToolsRedo();else core.ImGuiRedo();shortcutConsumedThisFrame=true;return;}
        if(devUndoMode&&KeybindPressed(prefs.KeyDevToolsDelete)){if(DevToolsDeleteSelectedRuntimePlacement())ShowSelectionToast("deleted");shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyCopy))
        {
            if(devUndoMode&&devTools.Page==1){if(DevToolsCopySelectedObject())ShowSelectionToast("copied");shortcutConsumedThisFrame=true;return;}
            if(devUndoMode&&devTools.Page==2){if(DevToolsCopySelectedSound())ShowSelectionToast("copied");shortcutConsumedThisFrame=true;return;}
            if(core.ImGuiCopyLevelSelection())ShowSelectionToast("copied");shortcutConsumedThisFrame=true;return;
        }
        if(KeybindPressed(prefs.KeyPaste))
        {
            if(devUndoMode&&devTools.Page==1){if(DevToolsPasteCopiedObject())ShowSelectionToast("pasted");shortcutConsumedThisFrame=true;return;}
            if(devUndoMode&&devTools.Page==2){if(DevToolsPasteCopiedSound())ShowSelectionToast("pasted");shortcutConsumedThisFrame=true;return;}
            if(core.ImGuiPasteLevelSelection())ShowSelectionToast("pasted");shortcutConsumedThisFrame=true;return;
        }
        if(KeybindPressed(prefs.KeyCycleWorkLayer)){if(core.CurrentMode==EditMode.Geometry)core.ImGuiRotateGeometryLayerMask();else core.ImGuiSetLayer((core.WorkLayer+1)%3);shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyWorkLayer1)){if(core.CurrentMode==EditMode.Geometry)core.ImGuiToggleGeometryLayer(0);else core.ImGuiSetLayer(0);shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyWorkLayer2)){if(core.CurrentMode==EditMode.Geometry)core.ImGuiToggleGeometryLayer(1);else core.ImGuiSetLayer(1);shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyWorkLayer3)){if(core.CurrentMode==EditMode.Geometry)core.ImGuiToggleGeometryLayer(2);else core.ImGuiSetLayer(2);shortcutConsumedThisFrame=true;return;}
    }

    private static void ShowSelectionToast(string text)
    {
        selectionToastText=text??string.Empty;selectionToastPos=ImGui.GetMousePos()+new Vector2(14f,14f);selectionToastUntil=ImGui.GetTime()+1.0;
    }

    private static void DrawSelectionToast()
    {
        if(string.IsNullOrEmpty(selectionToastText)||ImGui.GetTime()>=selectionToastUntil)return;
        Vector2 textSize=ImGui.CalcTextSize(selectionToastText),pad=new Vector2(7f,4f);
        Vector2 p=selectionToastPos;ImGuiViewportPtr vp=ImGui.GetMainViewport();
        p.X=Math.Clamp(p.X,vp.WorkPos.X+4f,vp.WorkPos.X+vp.WorkSize.X-textSize.X-pad.X*2f-4f);
        p.Y=Math.Clamp(p.Y,vp.WorkPos.Y+4f,vp.WorkPos.Y+vp.WorkSize.Y-textSize.Y-pad.Y*2f-4f);
        var dl=ImGui.GetForegroundDrawList();
        dl.AddRectFilled(p,p+textSize+pad*2f,ImGui.ColorConvertFloat4ToU32(new Vector4(.06f,.07f,.08f,.92f)),5f);
        dl.AddText(p+pad,ImGui.ColorConvertFloat4ToU32(new Vector4(.90f,.96f,1f,1f)),selectionToastText);
    }

    private const float EditorRightSplitterWidth=8f;

    private static void DrawResizableRightPanelSplitter(string id,float height,ref float rightWidth,float totalWidth,float minRight,float minLeft)
    {
        ImGui.InvisibleButton(id,new Vector2(EditorRightSplitterWidth,height));
        bool hovered=ImGui.IsItemHovered(),active=ImGui.IsItemActive();
        Vector2 p0=ImGui.GetItemRectMin(),p1=ImGui.GetItemRectMax();
        if(hovered||active)ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
        if(active)
        {
            float maxRight=Math.Max(minRight,totalWidth-minLeft-EditorRightSplitterWidth-4f);
            rightWidth=Math.Clamp(rightWidth-ImGui.GetIO().MouseDelta.X,minRight,maxRight);
        }
        uint color=ImGui.GetColorU32(active?ImGuiCol.ResizeGripActive:hovered?ImGuiCol.ResizeGripHovered:ImGuiCol.Separator);
        float x=MathF.Floor((p0.X+p1.X)*.5f)+.5f;
        ImGui.GetWindowDrawList().AddLine(new Vector2(x,p0.Y+2f),new Vector2(x,Math.Max(p0.Y+2f,p1.Y-2f)),color,active?3f:hovered?2f:1f);
    }

    private static void DrawUi()
    {
        bool gate;lock(assetBootstrapSync)gate=assetBootstrapNeeded;
        if(gate){DrawAssetBootstrapGate();return;}
        devLayerCanvasValid=false;
        ProjectProcessPendingUiActions();
        // World-project DevTools RoomSettings are serialized on a 5 second cadence. Campaign
        // switches still flush immediately so each timeline remains a distinct physical file.
        devTools.FinalizeUndoGroupIfIdle();
        bool worldPostLoadGuardActive=mainEditorTab==MainEditorTab.WorldEditor&&worldPostLoadGuardFrames>0;
        if(!worldPostLoadGuardActive)ProjectDevToolsAutosaveAtActionBoundary();
        shortcutConsumedThisFrame=false;
        HandleGlobalEditorShortcuts();
        ImGuiViewportPtr vp=ImGui.GetMainViewport();ImGui.SetNextWindowPos(vp.WorkPos);ImGui.SetNextWindowSize(vp.WorkSize);
        ImGuiWindowFlags f=ImGuiWindowFlags.NoDecoration|ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoResize|ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.MenuBar|ImGuiWindowFlags.NoBringToFrontOnFocus;
        ImGui.Begin("##RVERoot",f); DrawMenu();
        if(mainEditorTab==MainEditorTab.WorldEditor)
        {
            DrawWorldEditor();
            ImGui.End();
            DrawWorldShortcutsWindow();
            if(showOfficialRenderWindow)DrawOfficialRenderWindow();
            if(showPreferences)DrawPreferences(); if(showNewLevel)DrawNewLevel(); if(showResizeLevel)DrawResizeLevel();
            DrawProjectWindows();
            DrawFirstRunWelcomePopup();
            DrawImGuiFilePicker();
            DrawUnsavedChangesPopup();
            return;
        }

        Vector2 content=ImGui.GetContentRegionAvail();
        bool hasOpenRoom=core.Document!=null;
        if(hasOpenRoom)
        {
            inspectorWidth=Math.Clamp(inspectorWidth,220f,Math.Max(220f,content.X-260f));
            float canvasW=Math.Max(180f,content.X-inspectorWidth-EditorRightSplitterWidth-4f);

            RexImGui.BeginChild("##canvaspane",new Vector2(canvasW,-24),true); DrawCanvas(); ImGui.EndChild();
            ImGui.SameLine(0,2);
            DrawResizableRightPanelSplitter("##main_splitter",-24,ref inspectorWidth,content.X,220f,260f);
            ImGui.SameLine(0,2);
            RexImGui.BeginChild("##inspector",new Vector2(0,-24),true); DrawRightPanel(); ImGui.EndChild();
        }
        else
        {
            // Home state is not a room-editing state: do not reserve or submit the right inspector
            // or its splitter. Give the welcome/project launcher the whole Level Editor viewport.
            RexImGui.BeginChild("##canvaspane_home",new Vector2(0,-24),true); DrawCanvas(); ImGui.EndChild();
        }
        RexImGui.Separator(); ImGui.TextDisabled(core.ImGuiStatusText);
        ImGui.End();
        if(hasOpenRoom)
        {
            // These are room-editing overlays and must not leak onto the Level Editor home screen.
            DrawDevObjectLayerOverlayWindow();
            DrawDeferredDevObjectWindows();
            DrawSelectionToast();
        }
        if(showPreferences)DrawPreferences(); if(showNewLevel)DrawNewLevel(); if(showResizeLevel)DrawResizeLevel();
        if(showOfficialRenderWindow)DrawOfficialRenderWindow();
        DrawProjectWindows();
        DrawFirstRunWelcomePopup();
        DrawImGuiFilePicker();
        DrawUnsavedChangesPopup();
    }

    internal static void RequestUnsavedAction(string actionName,Action action)
    {
        if(action==null)return;
        if(core?.ImGuiDocumentDirty!=true){action();return;}
        unsavedPopupActionName=string.IsNullOrWhiteSpace(actionName)?"Continue":actionName;
        unsavedPopupAction=action;unsavedPopupRequested=true;
    }

    private static void DrawUnsavedChangesPopup()
    {
        if(unsavedPopupRequested){ImGui.OpenPopup("Unsaved changes##rex");unsavedPopupRequested=false;}
        bool open=true;
        if(!RexImGui.BeginPopupModal("Unsaved changes##rex",ref open,ImGuiWindowFlags.AlwaysAutoResize))return;
        ImGui.TextWrapped("The current level has unsaved changes. Save before continuing?");
        ImGui.Spacing();
        Action pending=unsavedPopupAction;
        if(RexImGui.Button("Save",new Vector2(120,30)))
        {
            core?.ImGuiSave();
            if(core?.ImGuiDocumentDirty!=true){unsavedPopupAction=null;ImGui.CloseCurrentPopup();pending?.Invoke();}
        }
        ImGui.SameLine();
        if(RexImGui.Button("Don't Save",new Vector2(120,30)))
        {
            unsavedPopupAction=null;ImGui.CloseCurrentPopup();pending?.Invoke();
        }
        ImGui.SameLine();
        if(RexImGui.Button("Cancel",new Vector2(120,30)))
        {
            unsavedPopupAction=null;ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private static void DrawMenu()
    {
        if(!ImGui.BeginMenuBar())return;
        DrawTabsMenu();
        if(mainEditorTab==MainEditorTab.WorldEditor)
        {
            DrawWorldFileMenu();
            DrawProjectTopMenu();
            ImGui.EndMenuBar();
            return;
        }
        if(RexImGui.BeginMenu("File"))
        {
            if(RexImGui.MenuItem("Create Level...",prefs.KeyCreateLevel))showNewLevel=true;
            if(RexImGui.MenuItem("Open Level...",prefs.KeyLoadRoom))OpenLevelFilePicker();
            if(RexImGui.MenuItem("Open DevTools Settings TXT..."))
            {
                string initial=Path.GetDirectoryName(devTools.SettingsPath??string.Empty)??Path.GetDirectoryName(core?.Document?.FilePath??string.Empty)??string.Empty;
                RexOpenFilePicker("Open Rain World DevTools room settings",initial,new[]{".txt"},path=>{EnsureDevToolsInitialized();LoadDevToolsSettingsWithLayers(path);core.SetPreviewModeEnabled(true);core.ImGuiSetMode(9);});
            }
            bool canSaveDevToolsSettings=!string.IsNullOrWhiteSpace(devTools.SettingsPath)||(renderedPreviewLevelMode&&!string.IsNullOrWhiteSpace(renderedPreviewRoomName));
            if(RexImGui.MenuItem("Save DevTools Settings TXT",null,false,canSaveDevToolsSettings))
            {
                string saveRoom=DevToolsCampaignCurrentRoomName();
                if(ProjectDevToolsCampaignAvailable()&&!string.IsNullOrWhiteSpace(saveRoom))
                {
                    if(DevToolsSaveSettingsForCurrentRoom(saveRoom))
                    {
                        projectDevToolsAutosaveRevision=devTools.Revision;
                        projectDevToolsAutosaveNextAt=ProjectDevToolsNow()+ProjectDevToolsAutosaveIntervalSeconds;
                        string timeline=ProjectDevToolsTimelineForRoom(saveRoom);
                        devTools.Status=$"Saved DevTools settings: {ProjectRoomSettingsFileName(saveRoom,timeline)}";
                    }
                }
                else SaveDevToolsSettingsWithLayers();
            }
            if(RexImGui.MenuItem("Save settings.txt to...",null,false,core.Document!=null))SaveDevToolsSettingsToPicker();
            RexImGui.Separator();
            if(!renderedPreviewLevelMode&&RexImGui.MenuItem("Save",prefs.KeySaveRoom,false,core.Document!=null))core.ImGuiSave();
            if(RexImGui.MenuItem("Save As...",prefs.KeySaveAs,false,core.Document!=null))SaveLevelAsPicker();
            if(RexImGui.MenuItem("Execute Script..."))
            {
                string initial=Path.GetDirectoryName(core?.Document?.FilePath??string.Empty)??Environment.CurrentDirectory;
                RexOpenFilePicker("Execute Lua Script",initial,new[]{".lua"},path=>core?.ImGuiExecuteRainedLuaScript(path));
            }

            // Rained keeps room rendering and Preferences under File, separated from saving.
            RexImGui.Separator();
            bool rr=core.ImGuiOfficialRenderRunning;
            if(RexImGui.MenuItem(rr ? "Rendering..." : "Render Level",null,false,core.Document!=null&&!rr))
            {
                if(ProjectHasActiveProjectForRender())ProjectRequestRenderNameUi();
                else{core.ImGuiStartOfficialRender();showOfficialRenderWindow=true;}
            }
            RexImGui.Separator();
            if(RexImGui.MenuItem("Preferences..."))showPreferences=true;
            RexImGui.Separator();
            if(RexImGui.MenuItem("Exit"))RequestUnsavedAction("Exit editor",()=>CommitEditorClose("file-menu-exit"));
            ImGui.EndMenu();
        }
        DrawProjectTopMenu();
        if(RexImGui.BeginMenu("Edit"))
        {
            bool devUndoMode=core?.CurrentMode==EditMode.DevTools;
            if(RexImGui.MenuItem("Undo",prefs.KeyUndo,false,!devUndoMode||devTools.CanUndo)){if(devUndoMode)DevToolsUndo();else core.ImGuiUndo();}
            if(RexImGui.MenuItem("Redo",prefs.KeyRedo,false,!devUndoMode||devTools.CanRedo)){if(devUndoMode)DevToolsRedo();else core.ImGuiRedo();}
            RexImGui.Separator();
            if(RexImGui.MenuItem("Resize Level...",null,false,core.Document!=null))
            {
                resizeW=Math.Max(1,core.Document.Width);
                resizeH=Math.Max(1,core.Document.Height);
                resizeL=Math.Max(0,core.Document.BufferLeft);
                resizeT=Math.Max(0,core.Document.BufferTop);
                resizeR=Math.Max(0,core.Document.BufferRight);
                resizeB=Math.Max(0,core.Document.BufferBottom);
                resizeScreenW=Math.Max(0f,(resizeW-20f)/52f);
                resizeScreenH=Math.Max(0f,(resizeH-3f)/40f);
                resizeFill1=true;resizeFill2=true;resizeFill3=false;
                resizeAuto=true;
                resizeShadow=core.Document.Shadowed;
                showResizeLevel=true;
            }
            ImGui.EndMenu();
        }
        if(RexImGui.BeginMenu("View"))
        {
            if(RexImGui.MenuItem("Zoom In"))core.ImGuiZoomIn();
            if(RexImGui.MenuItem("Zoom Out"))core.ImGuiZoomOut();
            if(RexImGui.MenuItem("Reset View"))core.ImGuiResetView();
            RexImGui.Separator();

            bool v=core.ShowGrid;if(RexImGui.MenuItem("Grid",null,v)){core.ImGuiSetGridVisible(!v);}
            v=core.ShowTiles;if(RexImGui.MenuItem("Tiles",null,v)){core.ShowTiles=!v;core.ImGuiRefreshView();}
            v=core.ShowProps;if(RexImGui.MenuItem("Props",null,v)){core.ShowProps=!v;core.ImGuiRefreshView();}
            v=core.ShowCameras;if(RexImGui.MenuItem("Camera Borders",null,v)){core.ShowCameras=!v;core.ImGuiRefreshView();}
            v=core.ShowTileGraphics;if(RexImGui.MenuItem("Tile Graphics",null,v)){core.ShowTileGraphics=!v;core.ImGuiRefreshView();}

            if(RexImGui.BeginMenu("Node Indices"))
            {
                v=core.ShowNodeIndices;if(RexImGui.MenuItem("Show",null,v)){core.ShowNodeIndices=!v;core.ImGuiRefreshView();}
                RexImGui.Separator();
                v=core.ShowNodeRoomExits;if(RexImGui.MenuItem("Room Exits",null,v)){core.ShowNodeRoomExits=!v;core.ImGuiRefreshView();}
                v=core.ShowNodeCreatureDens;if(RexImGui.MenuItem("Creature Dens",null,v)){core.ShowNodeCreatureDens=!v;core.ImGuiRefreshView();}
                v=core.ShowNodeScavTransports;if(RexImGui.MenuItem("Scav Transports",null,v)){core.ShowNodeScavTransports=!v;core.ImGuiRefreshView();}
                v=core.ShowNodeSideExits;if(RexImGui.MenuItem("Side Exits",null,v)){core.ShowNodeSideExits=!v;core.ImGuiRefreshView();}
                v=core.ShowNodeSkyExits;if(RexImGui.MenuItem("Sky Exits",null,v)){core.ShowNodeSkyExits=!v;core.ImGuiRefreshView();}
                v=core.ShowNodeSeaExits;if(RexImGui.MenuItem("Sea Exits",null,v)){core.ShowNodeSeaExits=!v;core.ImGuiRefreshView();}
                v=core.ShowNodeHives;if(RexImGui.MenuItem("Hives",null,v)){core.ShowNodeHives=!v;core.ImGuiRefreshView();}
                v=core.ShowNodeGarbageHoles;if(RexImGui.MenuItem("Garbage Holes",null,v)){core.ShowNodeGarbageHoles=!v;core.ImGuiRefreshView();}
                ImGui.EndMenu();
            }

            v=core.ShowObscuredBeams;if(RexImGui.MenuItem("Obscured Beams",null,v)){core.ShowObscuredBeams=!v;core.ImGuiRefreshView();}
            v=core.ShowTileHeads;if(RexImGui.MenuItem("Tile Heads",null,v)){core.ShowTileHeads=!v;core.ImGuiRefreshView();}
            RexImGui.Separator();
            if(RexImGui.MenuItem("Home"))RequestUnsavedAction("Go Home",()=>{renderedPreviewLevelMode=false;renderedPreviewRoomName=string.Empty;core.ImGuiGoHomeNoConfirm();});
            ImGui.EndMenu();
        }
        if(RexImGui.BeginMenu("Image"))
        {
            if(renderedPreviewLevelMode)ImGui.TextDisabled("Preview Mode (not used by rendered preview)");
            else {bool p=core.PreviewMode;if(RexImGui.MenuItem("Preview Mode",prefs.KeyPreviewToggle,p)){core.SetPreviewModeEnabled(!p);}}
            ImGui.EndMenu();
        }
        ImGui.EndMenuBar();
    }

    private static void SaveDevToolsSettingsToPicker()
    {
        if(core.Document==null)return;
        EnsureDevToolsInitialized();
        string roomPath=core.Document.FilePath??string.Empty;
        string roomStem=renderedPreviewLevelMode&&!string.IsNullOrWhiteSpace(renderedPreviewRoomName)
            ? renderedPreviewRoomName.Trim()
            : (!string.IsNullOrWhiteSpace(roomPath)?Path.GetFileNameWithoutExtension(roomPath):"room");
        if(string.IsNullOrWhiteSpace(roomStem))roomStem="room";
        string initialDir=renderedPreviewLevelMode&&!string.IsNullOrWhiteSpace(devTools.SettingsPath)
            ? Path.GetDirectoryName(devTools.SettingsPath)??string.Empty
            : (!string.IsNullOrWhiteSpace(roomPath)?Path.GetDirectoryName(roomPath)??string.Empty:Path.GetDirectoryName(devTools.SettingsPath??string.Empty)??string.Empty);
        RexSaveFilePicker("Save Rain World DevTools settings",initialDir,roomStem+"_settings.txt",".txt",path=>SaveDevToolsSettingsWithLayers(path));
    }

    private static void DrawCanvas()
    {
        Vector2 avail=ImGui.GetContentRegionAvail(); int w=Math.Max(1,(int)avail.X),h=Math.Max(1,(int)avail.Y);
        if(core.Document==null)
        {
            Vector2 p=ImGui.GetCursorScreenPos();ImGui.GetWindowDrawList().AddRectFilled(p,p+avail,ImGui.ColorConvertFloat4ToU32(new Vector4(.14f,.14f,.15f,1)));
            float gap=ImGui.GetStyle().ItemSpacing.X;
            const float buttonW=200f,buttonH=52f;
            float groupW=buttonW*2f+gap;
            float homeX=Math.Max(20f,(avail.X-groupW)*0.5f);
            float homeY=Math.Max(42f,avail.Y*0.5f-125f);

            ImGui.SetWindowFontScale(1.8f);
            Vector2 titleSize=ImGui.CalcTextSize("Rain Editor Xtreme");
            ImGui.SetCursorPos(new Vector2(Math.Max(20f,(avail.X-titleSize.X)*0.5f),homeY));
            ImGui.Text("Rain Editor Xtreme");
            ImGui.SetWindowFontScale(1f);
            Vector2 subSize=ImGui.CalcTextSize("Rain World room and world editor");
            ImGui.SetCursorPosX(Math.Max(20f,(avail.X-subSize.X)*0.5f));
            ImGui.TextDisabled("Rain World room and world editor");
            ImGui.Spacing();

            ImGui.SetCursorPosX(homeX);
            if(ProjectHasActiveProject())
            {
                float exitW=buttonW*2f+gap;
                if(RexImGui.Button("Exit project",new Vector2(exitW,buttonH)))RequestUnsavedAction("Exit project",ProjectExit);
            }
            else
            {
                if(RexImGui.Button("New project",new Vector2(buttonW,buttonH)))ProjectOpenNewWizard();
                ImGui.SameLine(0,gap);
                if(RexImGui.Button("Load project",new Vector2(buttonW,buttonH)))ProjectLoadDialog();
            }
            ImGui.SetCursorPosX(homeX);
            if(RexImGui.Button("Create room",new Vector2(buttonW,buttonH)))showNewLevel=true;
            ImGui.SameLine(0,gap);
            if(RexImGui.Button("Open room",new Vector2(buttonW,buttonH)))OpenLevelFilePicker();

            float recentW=Math.Min(620f,Math.Max(groupW,avail.X-80f));
            ImGui.SetCursorPosX(Math.Max(20f,(avail.X-recentW)*0.5f));
            RexImGui.BeginChild("##home_recent_center",new Vector2(recentW,Math.Max(80f,avail.Y-ImGui.GetCursorPosY()-20f)),false);
            DrawProjectHomeRecent();
            ImGui.EndChild();
            return;
        }

        // Feed the legacy canvas only when mouse state actually changes. The old bridge sent
        // a synthetic MouseMove every ImGui frame, which needlessly invalidated previews and
        // made the editor feel delayed even while the cursor was stationary.
        Vector2 min=ImGui.GetCursorScreenPos(); Vector2 mp=ImGui.GetIO().MousePos;
        int x=(int)(mp.X-min.X),y=(int)(mp.Y-min.Y);
        bool hovered=ImGui.IsWindowHovered() && x>=0 && y>=0 && x<w && y<h;
        bool lightWarpOwnsCanvas=lightWarpActive&&core.CurrentMode==EditMode.Light;
        if(lightWarpOwnsCanvas)UpdateLightWarpInteraction(min,new Vector2(w,h),hovered);
        bool shortcutInputAllowed=!ImGui.GetIO().WantTextInput&&string.IsNullOrEmpty(keybindCaptureId);
        core.ImGuiSetTileAutoSolidHeld(shortcutInputAllowed&&KeybindDown(prefs.KeyForceGeometry));
        core.ImGuiSetTileForcePlacementHeld(shortcutInputAllowed&&KeybindDown(prefs.KeyForcePlacement));
        core.ImGuiSetGeometryLineShortcutHeld(shortcutInputAllowed&&KeybindDown(prefs.KeyGeometryLine));
        Keys syntheticMods=Keys.None;
        if(shortcutInputAllowed&&(core.CurrentMode==EditMode.Geometry||core.CurrentMode==EditMode.Tiles))
        {
            if(KeybindDown(prefs.KeyGeometryCircleModifier))syntheticMods|=Keys.Shift|Keys.Control;
            else
            {
                if(KeybindDown(prefs.KeyGeometryRectangleModifier))syntheticMods|=Keys.Shift;
                if(KeybindDown(prefs.KeyAreaSelectionModifier))syntheticMods|=Keys.Control;
            }
        }
        else
        {
            if(ImGui.GetIO().KeyCtrl)syntheticMods|=Keys.Control;if(ImGui.GetIO().KeyShift)syntheticMods|=Keys.Shift;if(ImGui.GetIO().KeyAlt)syntheticMods|=Keys.Alt;
        }
        core.ImGuiCanvas.ImGuiSetModifiers(syntheticMods);
        MouseButtons down=MouseButtons.None;
        if(ImGui.IsMouseDown(ImGuiMouseButton.Left))down|=MouseButtons.Left;if(ImGui.IsMouseDown(ImGuiMouseButton.Right))down|=MouseButtons.Right;if(ImGui.IsMouseDown(ImGuiMouseButton.Middle))down|=MouseButtons.Middle;
        if(core.CurrentMode==EditMode.Creatures)down=MouseButtons.None;

        // Entrance navigation owns its selected click before canvas pan/edit gestures.
        bool entranceHovered=RuntimeTryGetHoveredEntranceNavigation(min,new Vector2(w,h),mp,out _,out _,out _);
        bool entranceMiddleClick=entranceHovered&&(prefs?.PreviewMiddleClickEntrance??false);
        bool entranceDoubleClickOwnsLeft=entranceHovered&&!(prefs?.PreviewMiddleClickEntrance??false);

        // Pan uses the user-configured mouse bind. The optimized native path stays the same; only
        // the input that owns it changes. Non-middle pan binds never trigger the middle-click picker.
        bool panConfigured=KeybindTryConfiguredMouseButton(prefs.KeyPan,out ImGuiMouseButton panButton,out int panRequiredMods);
        bool panModsMatch=shortcutInputAllowed&&panConfigured&&panRequiredMods==KeybindModifierMask();
        bool panBlockedByEntrance=(entranceMiddleClick&&panButton==ImGuiMouseButton.Middle)||(entranceDoubleClickOwnsLeft&&panButton==ImGuiMouseButton.Left);
        bool nativePanAllowed=core.CurrentMode!=EditMode.Creatures&&panModsMatch&&!panBlockedByEntrance;
        if(core.ImGuiCanvas.ImGuiNativePanActive)
        {
            bool released=!ImGui.IsMouseDown(activeNativePanButton);
            bool blocked=core.CurrentMode==EditMode.Creatures||(entranceMiddleClick&&activeNativePanButton==ImGuiMouseButton.Middle)||(entranceDoubleClickOwnsLeft&&activeNativePanButton==ImGuiMouseButton.Left);
            if(released||blocked)core.ImGuiCanvas.ImGuiEndNativePan(x,y,blocked||activeNativePanButton!=ImGuiMouseButton.Middle);
        }
        if(nativePanAllowed&&hovered&&ImGui.IsMouseClicked(panButton))
        {
            activeNativePanButton=panButton;core.ImGuiCanvas.ImGuiBeginNativePan(x,y);
        }

        bool nativePanDown=core.ImGuiCanvas.ImGuiNativePanActive&&ImGui.IsMouseDown(activeNativePanButton);
        MouseButtons panLegacyButton=panConfigured?KeybindWinFormsMouseButton(panButton):MouseButtons.None;
        if(nativePanDown)
        {
            core.ImGuiCanvas.ImGuiMoveNativePan(x,y);lastCanvasMouseX=x;lastCanvasMouseY=y;lastCanvasButtons=down&~KeybindWinFormsMouseButton(activeNativePanButton);
        }
        else if(hovered&&(x!=lastCanvasMouseX||y!=lastCanvasMouseY||down!=lastCanvasButtons||!canvasWasHovered))
        {
            MouseButtons legacyDown=down;
            if(panModsMatch)legacyDown&=~panLegacyButton;
            core.ImGuiCanvas.ImGuiMouseMove(x,y,legacyDown);lastCanvasMouseX=x;lastCanvasMouseY=y;lastCanvasButtons=legacyDown;
        }
        if(hovered)
        {
            bool panOwnsLeft=nativePanAllowed&&panButton==ImGuiMouseButton.Left;
            bool panOwnsRight=nativePanAllowed&&panButton==ImGuiMouseButton.Right;
            if(ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&!panOwnsLeft&&!lightWarpOwnsCanvas)
            {
                if(!entranceDoubleClickOwnsLeft)
                {
                    if(core.CurrentMode==EditMode.Creatures)HandleCreatureModeLeftClick(mp,min);else core.ImGuiCanvas.ImGuiMouseDown(x,y,MouseButtons.Left);
                }
            }
            if(ImGui.IsMouseClicked(ImGuiMouseButton.Right)&&!panOwnsRight&&!lightWarpOwnsCanvas)
            {
                if(core.CurrentMode==EditMode.Creatures)
                {
                    var hit=HitCreatureAtScreen(mp,min);if(hit!=null){creatureRuntime.SelectedId=hit.Id;creatureRuntime.Status=$"Selected {hit.Template.Type} #{hit.Id}";}else{creatureRuntime.SelectedId=-1;creatureRuntime.Status="Creature deselected";}
                }
                else
                {
                    if(core.CurrentMode==EditMode.Props&&core.PropPlacementDefinition!=null)core.ImGuiStopPropPlacement();
                    else{core.ImGuiCanvas.ImGuiMouseDown(x,y,MouseButtons.Right);if(core.CurrentMode==EditMode.Props&&core.GetSelectedProp()!=null)ImGui.OpenPopup("PropCanvasContext");}
                }
            }
            if(ImGui.IsMouseClicked(ImGuiMouseButton.Middle)&&core.CurrentMode==EditMode.Creatures&&!entranceMiddleClick)
            {
                var hit=HitCreatureAtScreen(mp,min);if(hit!=null)creatureRuntime.RemoveById(hit.Id);
            }
            if(KeybindWheelActive(prefs.KeyZoom))core.ImGuiCanvas.ImGuiMouseWheel(x,y,(int)(ImGui.GetIO().MouseWheel*120));
        }
        if((canvasWasHovered||hovered)&&core.CurrentMode!=EditMode.Creatures)
        {
            bool panOwnsLeft=panConfigured&&panButton==ImGuiMouseButton.Left&&(panModsMatch||activeNativePanButton==ImGuiMouseButton.Left&&core.ImGuiCanvas.ImGuiNativePanActive);
            bool panOwnsRight=panConfigured&&panButton==ImGuiMouseButton.Right&&(panModsMatch||activeNativePanButton==ImGuiMouseButton.Right&&core.ImGuiCanvas.ImGuiNativePanActive);
            if(ImGui.IsMouseReleased(ImGuiMouseButton.Left)&&!entranceDoubleClickOwnsLeft&&!panOwnsLeft&&!lightWarpOwnsCanvas)core.ImGuiCanvas.ImGuiMouseUp(x,y,MouseButtons.Left);
            if(ImGui.IsMouseReleased(ImGuiMouseButton.Right)&&!panOwnsRight&&!lightWarpOwnsCanvas)core.ImGuiCanvas.ImGuiMouseUp(x,y,MouseButtons.Right);
        }
        if(canvasWasHovered&&!hovered&&!core.ImGuiCanvas.ImGuiNativePanActive)
        {
            core.ImGuiCanvas.ImGuiMouseLeave();lastCanvasMouseX=int.MinValue;lastCanvasMouseY=int.MinValue;lastCanvasButtons=MouseButtons.None;
        }
        canvasWasHovered=hovered;

        // Rained-style zoom path: wheel input transforms the cached viewport immediately.
        // The exact GDI raster rebases after the newest transform has been presented for one frame.
        core.ImGuiCanvas.ImGuiPollZoomSettle();
        int rev=core.ImGuiCanvas.ImGuiVisualRevision;
        double canvasNow=Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
        bool runtimeViewportRequested=(core.PreviewMode||renderedPreviewLevelMode)&&(core.CurrentMode==EditMode.Preview||core.CurrentMode==EditMode.DevTools||core.CurrentMode==EditMode.Creatures);
        bool rainWorldPreviewCanvas=runtimeViewportRequested&&rainWorldRuntimeRenderer!=null;
        bool sizeChanged=canvasTexW!=w || canvasTexH!=h;
        bool leavingRuntimeViewport=lastCanvasWasRuntimeViewport&&!rainWorldPreviewCanvas;
        // Preview/DevTools/Creatures reserve this rectangle and draw the Rain World camera textures
        // directly below. canvasBinding is never sampled in that path, so rebuilding + uploading a
        // full GDI bitmap is pure wasted CPU/memory bandwidth. Keep its revision pending and force
        // one refresh when returning to a normal editor canvas.
        bool needsUpload=!rainWorldPreviewCanvas&&(canvasBinding==IntPtr.Zero || sizeChanged || rev!=lastCanvasRevision || leavingRuntimeViewport);
        if(needsUpload)
        {
            Bitmap bmp=core.ImGuiCanvas.RenderForImGui(w,h); UploadCanvas(bmp,core.ImGuiCanvas.ImGuiLastRenderDirtyRect);
            lastCanvasRevision=core.ImGuiCanvas.ImGuiVisualRevision;
            lastCanvasUploadTime=canvasNow;
        }
        lastCanvasWasRuntimeViewport=rainWorldPreviewCanvas;
        // Layer UI docking is editor geometry, not runtime-preview state. Record the canvas
        // rectangle every frame even if the Rain World runtime texture is unavailable/rebuilding.
        devLayerCanvasMin=min;devLayerCanvasSize=new Vector2(w,h);devLayerCanvasValid=true;
        if(rainWorldPreviewCanvas)
        {
            // Preview Edit Mode is a runtime viewport, not an overlay pasted over the editor canvas.
            // Reserve the canvas rectangle first, then draw the Rain World camera textures inside it.
            // This keeps the runtime image behind all native ImGui UI/status/inspector chrome instead
            // of covering the editor presentation that was already baked into canvasBinding.
            ImGui.Dummy(new Vector2(w,h));
            DrawRainWorldRuntimePreview(min,new Vector2(w,h));
            DrawCycleEndRainPreview(min,new Vector2(w,h));
            DrawCeilingDripsPreview(min,new Vector2(w,h));
            if(core.CurrentMode==EditMode.DevTools) DrawDevToolsOverlay(min,new Vector2(w,h));
            else if(core.CurrentMode==EditMode.Creatures)
            {
                var dl=ImGui.GetWindowDrawList();dl.PushClipRect(min,min+new Vector2(w,h),true);
                DrawPlacedCreatureRuntimeOverlay(dl,min);
                DrawCreatureRuntimeOverlay(dl,min,new Vector2(w,h),false);
                DrawCreatureSpawnGhost(dl,min);
                dl.PopClipRect();
            }
            DrawRuntimeEntranceNavigationOverlay(min,new Vector2(w,h));
        }
        else if(canvasBinding!=IntPtr.Zero)
        {
            // During active wheel zoom, do not ask the GDI editor canvas to rebuild and upload a
            // full viewport for every tick. Transform the already-resident texture directly in
            // ImGui/GPU space, clipped to the canvas. One presented frame is enough before rebase.
            if(core.ImGuiCanvas.ImGuiTryGetZoomViewportTransform(out float zoomRatio,out float zoomOffsetX,out float zoomOffsetY))
            {
                ImGui.Dummy(new Vector2(w,h));
                var dl=ImGui.GetWindowDrawList();
                dl.PushClipRect(min,min+new Vector2(w,h),true);
                Color bgc=core.ImGuiCanvas.BackColor;
                uint bg=ImGui.ColorConvertFloat4ToU32(new Vector4(bgc.R/255f,bgc.G/255f,bgc.B/255f,1f));
                dl.AddRectFilled(min,min+new Vector2(w,h),bg);
                Vector2 dstMin=min+new Vector2(zoomOffsetX,zoomOffsetY);
                Vector2 dstMax=dstMin+new Vector2(w*zoomRatio,h*zoomRatio);
                dl.AddImage(canvasBinding,dstMin,dstMax);
                dl.PopClipRect();
            }
            else ImGui.Image(canvasBinding,new Vector2(w,h));
            core.ImGuiCanvas.ImGuiAcknowledgeZoomViewportFrame();
        }
        else ImGui.Dummy(new Vector2(w,h));
        if(runtimeViewportRequested&&!rainWorldPreviewCanvas)
        {
            // Runtime shader warmup is CPU-only and non-blocking. Keep the already-cached room visible
            // and preserve DevTools/creature editing overlays until the runtime texture is ready.
            if(core.CurrentMode==EditMode.DevTools)DrawDevToolsOverlay(min,new Vector2(w,h));
            else if(core.CurrentMode==EditMode.Creatures)
            {
                var dl=ImGui.GetWindowDrawList();dl.PushClipRect(min,min+new Vector2(w,h),true);
                DrawPlacedCreatureRuntimeOverlay(dl,min);
                DrawCreatureRuntimeOverlay(dl,min,new Vector2(w,h),false);
                DrawCreatureSpawnGhost(dl,min);
                dl.PopClipRect();
            }
        }
        // MMB pan safety overlay: the normal grid remains in the cached editor canvas with its
        // original z-order, but while native pan is active we redraw the same grid on top so an
        // asynchronously swapped Preview frame can never visually cover it mid-drag.
        if(core.PreviewMode&&!runtimeViewportRequested&&core.ShowGrid&&core.ImGuiCanvas.ImGuiNativePanActive)
            DrawEditablePreviewGridOverlay(min,new Vector2(w,h));
        if(!rainWorldPreviewCanvas)
        {
            DrawLightGpuCursor(min,new Vector2(w,h),hovered,down);
            if(lightWarpOwnsCanvas)DrawLightWarpOverlay(min,new Vector2(w,h));
        }
        if(RexImGui.BeginPopup("PropCanvasContext"))
        {
            if(core.GetSelectedProp()!=null && RexImGui.MenuItem("Delete"))core.DeleteSelectedProp();
            ImGui.EndPopup();
        }
        // Preview progress is native ImGui, not baked into the cached GDI canvas. This keeps
        // startup/render stage diagnostics moving even when no canvas texture upload is needed.
        if(core.PreviewMode)
        {
            string ps=core.ImGuiPreviewStatusText;
            if(!string.IsNullOrWhiteSpace(ps))
            {
                Vector2 tp=min+new Vector2(10,10);
                Vector2 sz=ImGui.CalcTextSize(ps);
                float bw=Math.Min(Math.Max(260f,sz.X+20f),Math.Max(260f,w-20f));
                var dl=ImGui.GetWindowDrawList();
                dl.AddRectFilled(tp- new Vector2(4,3),tp+new Vector2(bw,25),ImGui.ColorConvertFloat4ToU32(new Vector4(0,0,0,.78f)));
                dl.AddText(tp+new Vector2(4,2),ImGui.ColorConvertFloat4ToU32(new Vector4(.95f,.95f,.98f,1)),ps);
            }
        }
        HandleRadialViewMenu();
        if(hovered&&!radialViewActive&&!firstRunWelcomePending&&!firstRunWelcomeOpened&&!ImGui.GetIO().WantTextInput)ForwardShortcuts();
    }

    private static void DrawEditablePreviewGridOverlay(Vector2 canvasMin,Vector2 canvasSize)
    {
        if(core?.Document==null||core.ImGuiCanvas==null||!core.ShowGrid)return;
        float ts=core.ImGuiCanvas.ImGuiTileScale;if(ts<5f)return;
        float panX=core.ImGuiCanvas.ImGuiPanX,panY=core.ImGuiCanvas.ImGuiPanY;
        int width=core.Document.Width,height=core.Document.Height;if(width<=0||height<=0)return;
        int minX=Math.Max(0,(int)MathF.Floor((-panX)/ts)-1),maxX=Math.Min(width-1,(int)MathF.Ceiling((canvasSize.X-panX)/ts)+1);
        int minY=Math.Max(0,(int)MathF.Floor((-panY)/ts)-1),maxY=Math.Min(height-1,(int)MathF.Ceiling((canvasSize.Y-panY)/ts)+1);
        if(maxX<minX||maxY<minY)return;
        float alpha=Math.Clamp((core.EditorPreferences?.GridOpacity??100)/100f,0f,1f);if(alpha<=0f)return;
        Vector4 c=(core.EditorPreferences?.ShowLayerColors??false)?new Vector4(1f,1f,1f,alpha):new Vector4(40f/255f,40f/255f,40f/255f,alpha);
        uint col=ImGui.ColorConvertFloat4ToU32(c);var dl=ImGui.GetWindowDrawList();
        Vector2 clipMax=canvasMin+canvasSize;dl.PushClipRect(canvasMin,clipMax,true);
        float top=canvasMin.Y+panY+minY*ts,bottom=canvasMin.Y+panY+(maxY+1)*ts;
        for(int x=minX;x<=maxX+1;x++){float sx=canvasMin.X+panX+x*ts;dl.AddLine(new Vector2(sx,top),new Vector2(sx,bottom),col,1f);}
        float left=canvasMin.X+panX+minX*ts,right=canvasMin.X+panX+(maxX+1)*ts;
        for(int y=minY;y<=maxY+1;y++){float sy=canvasMin.Y+panY+y*ts;dl.AddLine(new Vector2(left,sy),new Vector2(right,sy),col,1f);}
        dl.PopClipRect();
    }

    private static readonly string[] radialViewNames={"Grid","Tiles","Props","Cameras","T. Gfx","Nodes","O. Beams","Heads"};
    private static void HandleRadialViewMenu()
    {
        if(core?.Document==null){radialViewActive=false;radialViewSelection=-1;return;}
        ImGuiIOPtr io=ImGui.GetIO();
        bool down=!io.WantTextInput&&string.IsNullOrEmpty(keybindCaptureId)&&io.KeyShift&&ImGui.IsKeyDown(ImGuiKey.GraveAccent);
        if(down&&!radialViewActive){radialViewActive=true;radialViewCenter=io.MousePos;radialViewSelection=-1;}
        if(radialViewActive&&down)
        {
            Vector2 d=io.MousePos-radialViewCenter;float r=d.Length();
            if(r<30f)radialViewSelection=-1;
            else
            {
                float angle=MathF.Atan2(d.Y,d.X)+MathF.PI/2f;if(angle<0)angle+=MathF.PI*2f;
                radialViewSelection=((int)MathF.Floor((angle+MathF.PI/8f)/(MathF.PI/4f)))&7;
            }
        }
        if(radialViewActive&&!down)
        {
            int pick=radialViewSelection;radialViewActive=false;radialViewSelection=-1;if(pick>=0)ToggleRadialViewItem(pick);return;
        }
        if(!radialViewActive)return;
        ImDrawListPtr dl=ImGui.GetForegroundDrawList();uint bg=ImGui.ColorConvertFloat4ToU32(new Vector4(.08f,.08f,.10f,.92f));uint ring=ImGui.ColorConvertFloat4ToU32(new Vector4(.38f,.40f,.95f,.95f));uint hi=ImGui.ColorConvertFloat4ToU32(new Vector4(.65f,.72f,1f,1f));uint text=ImGui.ColorConvertFloat4ToU32(new Vector4(.95f,.95f,.98f,1f));
        dl.AddCircleFilled(radialViewCenter,112f,bg,64);dl.AddCircle(radialViewCenter,112f,ring,64,2f);dl.AddCircle(radialViewCenter,30f,ring,40,1.5f);
        for(int i=0;i<8;i++)
        {
            float a=-MathF.PI/2f+i*MathF.PI/4f;Vector2 p=radialViewCenter+new Vector2(MathF.Cos(a),MathF.Sin(a))*72f;bool sel=i==radialViewSelection;
            if(sel)dl.AddCircleFilled(p,26f,ImGui.ColorConvertFloat4ToU32(new Vector4(.34f,.39f,.95f,.72f)),32);
            bool enabled=RadialViewItemState(i);if(enabled)dl.AddCircle(p,27f,hi,32,2f);
            Vector2 sz=ImGui.CalcTextSize(radialViewNames[i]);dl.AddText(p-sz*.5f,sel?hi:text,radialViewNames[i]);
        }
    }
    private static bool RadialViewItemState(int i)
    {
        return i switch{0=>core.ShowGrid,1=>core.ShowTiles,2=>core.ShowProps,3=>core.ShowCameras,4=>core.ShowTileGraphics,5=>core.ShowNodeIndices,6=>core.ShowObscuredBeams,7=>core.ShowTileHeads,_=>false};
    }
    private static void ToggleRadialViewItem(int i)
    {
        if(i==0){core.ImGuiSetGridVisible(!core.ShowGrid);return;}
        switch(i){case 1:core.ShowTiles=!core.ShowTiles;break;case 2:core.ShowProps=!core.ShowProps;break;case 3:core.ShowCameras=!core.ShowCameras;break;case 4:core.ShowTileGraphics=!core.ShowTileGraphics;break;case 5:core.ShowNodeIndices=!core.ShowNodeIndices;break;case 6:core.ShowObscuredBeams=!core.ShowObscuredBeams;break;case 7:core.ShowTileHeads=!core.ShowTileHeads;break;}core.ImGuiRefreshView();
    }

    private static void BeginLightWarp()
    {
        if(core?.Document==null)return;
        try
        {
            core.Document.EnsureLightMapLoaded();
            Bitmap bmp=core.Document.LightMapBitmap;if(bmp==null)return;
            float maxX=Math.Max(0,bmp.Width),maxY=Math.Max(0,bmp.Height);
            // Rained models the warp quad on pixel *edges*, not pixel-center indices.
            // Using Width-1/Height-1 shrinks even an identity warp by one row/column.
            lightWarpQuad=new[]{new PointF(0,0),new PointF(maxX,0),new PointF(maxX,maxY),new PointF(0,maxY)};
            lightWarpDragCorner=-1;lightWarpActive=true;
        }
        catch{lightWarpActive=false;lightWarpQuad=Array.Empty<PointF>();}
    }

    private static void CancelLightWarp()
    {
        lightWarpActive=false;lightWarpDragCorner=-1;lightWarpQuad=Array.Empty<PointF>();
    }

    private static void CommitLightWarp()
    {
        if(!lightWarpActive||lightWarpQuad==null||lightWarpQuad.Length!=4)return;
        PointF[] q=lightWarpQuad.Select(p=>new PointF(p.X,p.Y)).ToArray();
        if(core.ApplyLightmapWarp(q))CancelLightWarp();
    }

    private static Vector2 LightWarpMapToScreen(PointF p,Vector2 canvasMin)
    {
        Bitmap bmp=core?.Document?.LightMapBitmap;if(bmp==null)return canvasMin;
        float zoom=Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale/20f);
        float ox=core.Document.Width*20f-bmp.Width,oy=core.Document.Height*20f-bmp.Height;
        return canvasMin+new Vector2(core.ImGuiCanvas.ImGuiPanX+(p.X+ox)*zoom,core.ImGuiCanvas.ImGuiPanY+(p.Y+oy)*zoom);
    }

    private static PointF LightWarpScreenToMap(Vector2 p,Vector2 canvasMin)
    {
        Bitmap bmp=core?.Document?.LightMapBitmap;if(bmp==null)return new PointF();
        float zoom=Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale/20f);
        float ox=core.Document.Width*20f-bmp.Width,oy=core.Document.Height*20f-bmp.Height;
        return new PointF((p.X-canvasMin.X-core.ImGuiCanvas.ImGuiPanX)/zoom-ox,(p.Y-canvasMin.Y-core.ImGuiCanvas.ImGuiPanY)/zoom-oy);
    }

    private static void UpdateLightWarpInteraction(Vector2 canvasMin,Vector2 canvasSize,bool hovered)
    {
        if(!lightWarpActive||lightWarpQuad==null||lightWarpQuad.Length!=4)return;
        Vector2 mouse=ImGui.GetIO().MousePos;
        if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Right)){CancelLightWarp();return;}
        if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            float best=16f;int hit=-1;
            for(int i=0;i<4;i++){float d=Vector2.Distance(mouse,LightWarpMapToScreen(lightWarpQuad[i],canvasMin));if(d<best){best=d;hit=i;}}
            lightWarpDragCorner=hit;
        }
        if(lightWarpDragCorner>=0&&ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            PointF q=LightWarpScreenToMap(mouse,canvasMin);
            Bitmap bmp=core.Document.LightMapBitmap;
            // Rained lets handles move outside the original rectangle; keep a generous finite range.
            q.X=Math.Clamp(q.X,-bmp.Width*2f,bmp.Width*3f);q.Y=Math.Clamp(q.Y,-bmp.Height*2f,bmp.Height*3f);
            lightWarpQuad[lightWarpDragCorner]=q;
        }
        if(ImGui.IsMouseReleased(ImGuiMouseButton.Left))lightWarpDragCorner=-1;
    }

    private static void DrawLightWarpOverlay(Vector2 canvasMin,Vector2 canvasSize)
    {
        if(!lightWarpActive||lightWarpQuad==null||lightWarpQuad.Length!=4)return;
        ImDrawListPtr dl=ImGui.GetWindowDrawList();dl.PushClipRect(canvasMin,canvasMin+canvasSize,true);
        uint line=ImGui.ColorConvertFloat4ToU32(new Vector4(.35f,.82f,1f,.95f));
        uint fill=ImGui.ColorConvertFloat4ToU32(new Vector4(.16f,.38f,.62f,.95f));
        for(int i=0;i<4;i++)
        {
            Vector2 a=LightWarpMapToScreen(lightWarpQuad[i],canvasMin),b=LightWarpMapToScreen(lightWarpQuad[(i+1)%4],canvasMin);
            dl.AddLine(a,b,line,2f);dl.AddCircleFilled(a,7f,fill);dl.AddCircle(a,9f,line,20,2f);
            dl.AddText(a+new Vector2(10,-10),line,(i+1).ToString());
        }
        dl.PopClipRect();
    }

    private static void DrawLightGpuCursor(Vector2 canvasMin, Vector2 canvasSize, bool hovered, MouseButtons down)
    {
        if(lightWarpActive || !hovered || core==null || core.Document==null || core.CurrentMode!=EditMode.Light)return;
        // Match Rained's architecture: the brush preview is a GPU texture/quad, not part of the
        // editor canvas raster. Panning/painting own the interaction while a mouse button is held.
        if((down&(MouseButtons.Middle|MouseButtons.Left|MouseButtons.Right))!=0)return;
        Image mask=core.ImGuiSelectedLightBrushMaskImage;
        if(mask==null)return;
        ImageGpu gpu=GetImage(mask);
        if(gpu==null || gpu.Binding==IntPtr.Zero)return;

        float zoom=Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale/20f);
        float width=Math.Max(1f,core.ImGuiLightBrushWidth)*zoom;
        float height=Math.Max(1f,core.ImGuiLightBrushHeight)*zoom;
        float rotation=core.ImGuiLightBrushRotation*(MathF.PI/180f);
        Vector2 center=ImGui.GetIO().MousePos;

        float corrected=(core.ImGuiLightAngle+90f)*(MathF.PI/180f);
        float castDistance=core.ImGuiLightDistance*20f*zoom;
        Vector2 castCenter=center-new Vector2(MathF.Cos(corrected),MathF.Sin(corrected))*castDistance;

        float globalAlpha=Math.Clamp(core.GetGlobalPreviewGhostAlpha()/255f,0f,1f);
        uint shadowTint=ImGui.ColorConvertFloat4ToU32(new Vector4(0f,0f,0f,(52f/255f)*globalAlpha));
        uint redTint=ImGui.ColorConvertFloat4ToU32(new Vector4(1f,0f,0f,(72f/255f)*globalAlpha));

        ImDrawListPtr dl=ImGui.GetWindowDrawList();
        dl.PushClipRect(canvasMin,canvasMin+canvasSize,true);
        DrawLightGpuQuad(dl,gpu.Binding,castCenter,width,height,rotation,shadowTint);
        DrawLightGpuQuad(dl,gpu.Binding,center,width,height,rotation,redTint);
        dl.PopClipRect();
    }

    private static void DrawLightGpuQuad(ImDrawListPtr dl, IntPtr binding, Vector2 center, float width, float height, float rotation, uint tint)
    {
        float hx=width*.5f,hy=height*.5f;
        float c=MathF.Cos(rotation),s=MathF.Sin(rotation);
        Vector2 Rot(float x,float y)=>center+new Vector2(x*c-y*s,x*s+y*c);
        Vector2 tl=Rot(-hx,-hy),tr=Rot(hx,-hy),br=Rot(hx,hy),bl=Rot(-hx,hy);
        dl.AddImageQuad(binding,tl,tr,br,bl,new Vector2(0,0),new Vector2(1,0),new Vector2(1,1),new Vector2(0,1),tint);
    }

    private static void StartRuntimeShaderPrewarm()
    {
        if(runtimeShaderPrewarmStarted)return;
        runtimeShaderPrewarmStarted=true;
        var t=new Thread(()=>
        {
            Stopwatch prewarmTimer=Stopwatch.StartNew();
            try
            {
                // Let the first editor frames settle. D3DCompile is CPU-only here; no GraphicsDevice,
                // Texture, ResourceSet or DevTools state is touched from this worker.
                Thread.Sleep(650);
                RainWorldPlacedObjectRuntimeRenderer.PrewarmShaderBytecode();
                RainWorldColorEffectsRenderer.PrewarmShaderBytecode();
                RainWorldHeatWaveRenderer.PrewarmShaderBytecode();
                RainWorldVoidMeltRenderer.PrewarmShaderBytecode();
                RainWorldLightingEffectsRenderer.PrewarmShaderBytecode();
                RainWorldSnowSourceRenderer.PrewarmShaderBytecode();
                RainWorldCreatureStaticPreviewRenderer.PrewarmShaderBytecode();
                RainWorldBulletRainRenderer.PrewarmShaderBytecode();
                RainWorldBulletSplashRenderer.PrewarmShaderBytecode();
                RainWorldDeathRainRenderer.PrewarmShaderBytecode();
                Log($"Preview shader bytecode prewarm complete in {prewarmTimer.Elapsed.TotalMilliseconds:0.0} ms.");
            }
            catch(Exception ex)
            {
                Log("Preview shader bytecode prewarm failed: "+ex);
            }
            finally{runtimeShaderPrewarmDone=true;}
        }){IsBackground=true,Name="REX Preview Shader Prewarm",Priority=ThreadPriority.BelowNormal};
        t.Start();
    }

    private static void EnsureRainWorldRuntimeRenderer()
    {
        if(rainWorldRuntimeRenderer!=null||rainWorldRuntimeInitAttempted||gd==null||renderer==null)return;
        rainWorldRuntimeInitAttempted=true;
        Stopwatch initTimer=Stopwatch.StartNew();
        try
        {
            rainWorldRuntimeRenderer=new RainWorldRuntimeRenderer(gd,renderer);
            rainWorldRuntimeInitError=string.Empty;
            Log($"Preview runtime GPU init complete in {initTimer.Elapsed.TotalMilliseconds:0.0} ms (shader prewarm done={runtimeShaderPrewarmDone}).");
        }
        catch(Exception ex)
        {
            rainWorldRuntimeInitError=ex.GetType().Name+": "+ex.Message;
            Log("Preview runtime lazy init failed: "+ex);
        }
    }

    private static string RuntimeEntranceNavigationRoomName()
    {
        if(renderedPreviewLevelMode&&!string.IsNullOrWhiteSpace(renderedPreviewRoomName))return renderedPreviewRoomName.Trim();
        try
        {
            string path=core?.Document?.FilePath??string.Empty;
            if(string.IsNullOrWhiteSpace(path))return string.Empty;
            return Path.GetFileNameWithoutExtension(path).Trim();
        }
        catch{return string.Empty;}
    }

    private static int RuntimeEntranceShortcutCode(LevelDocument doc,int x,int y)
    {
        if(doc==null||!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))return 0;
        var f=RainWorldRoomSpace.RuntimeFeaturesAt(doc,x,y);if(f==null)return 0;
        // Room.Loaded terminal shortcut markers override the ordinary shortcut marker.
        if(f.Contains(6))return 2;   // RoomExit
        if(f.Contains(7))return 3;   // CreatureHole
        if(f.Contains(19))return 4;  // NPCTransportation
        if(f.Contains(21))return 5;  // RegionTransportation
        if(f.Contains(5))return 1;   // ordinary shortcut path
        return 0;
    }

    private static List<Vector2> RuntimeEntranceMapRoomExitStarts(LevelDocument doc)
    {
        var result=new List<Vector2>();if(doc==null)return result;
        int rw=RainWorldRoomSpace.RuntimeWidth(doc),rh=RainWorldRoomSpace.RuntimeHeight(doc);
        if(rw<=0||rh<=0)return result;

        // ShortcutMapper constructor: RoomExit nodes are inserted first, scanning runtime rows from
        // top to bottom (y=Height-1..0), x left-to-right. Therefore a RoomExit ShortcutData.destNode
        // is exactly the connection-slot index used by abstractRoom.connections[].
        var nodeIndex=new Dictionary<(int X,int Y),int>();
        for(int y=rh-1;y>=0;y--)for(int x=0;x<rw;x++)
        {
            if(RuntimeEntranceShortcutCode(doc,x,y)!=2)continue;
            int slot=result.Count;nodeIndex[(x,y)]=slot;result.Add(new Vector2(float.NaN,float.NaN));
        }
        if(result.Count==0)return result;

        (int X,int Y)[] dirs={(-1,0),(0,-1),(1,0),(0,1)}; // RWCustom.Custom.fourDirections
        bool Inside(int x,int y)=>x>=0&&y>=0&&x<rw&&y<rh;
        for(int sy=rh-1;sy>=0;sy--)for(int sx=0;sx<rw;sx++)
        {
            if(RainWorldRoomSpace.RuntimeTerrainAt(doc,sx,sy)!=7)continue;
            int cx=sx,cy=sy,lx=sx,ly=sy;
            for(int length=0;length<=1000;length++)
            {
                int dx=cx-lx,dy=cy-ly,nx=cx,ny=cy;
                // ShortcutHandler.NextShortcutPosition: continue straight when possible, otherwise
                // choose the first non-backtracking Custom.fourDirections shortcut cell.
                if((dx!=0||dy!=0)&&Inside(cx+dx,cy+dy)&&RuntimeEntranceShortcutCode(doc,cx+dx,cy+dy)!=0)
                {
                    nx=cx+dx;ny=cy+dy;
                }
                else
                {
                    bool moved=false;
                    for(int d=0;d<dirs.Length;d++)
                    {
                        int vx=dirs[d].X,vy=dirs[d].Y;if(vx==-dx&&vy==-dy)continue;
                        int tx=cx+vx,ty=cy+vy;
                        if(!Inside(tx,ty)||RuntimeEntranceShortcutCode(doc,tx,ty)==0)continue;
                        nx=tx;ny=ty;moved=true;break;
                    }
                    if(!moved&&nx==lx&&ny==ly){nx=cx-dx;ny=cy-dy;}
                }

                int oldx=cx,oldy=cy;cx=nx;cy=ny;lx=oldx;ly=oldy;
                if(cx==oldx&&cy==oldy)break; // DeadEnd
                if(Inside(cx,cy)&&RainWorldRoomSpace.RuntimeTerrainAt(doc,cx,cy)==7)break; // Normal
                int code=RuntimeEntranceShortcutCode(doc,cx,cy);
                if(code==2)
                {
                    if(nodeIndex.TryGetValue((cx,cy),out int slot)&&slot>=0&&slot<result.Count&&float.IsNaN(result[slot].X))
                        result[slot]=new Vector2(sx,sy);
                    break;
                }
                if(code==3||code==4||code==5)break;
            }
        }
        return result;
    }

    private static Vector2 RuntimeEntranceHoleDirection(LevelDocument doc,int x,int y)
    {
        Vector2[] dirs={new(-1,0),new(0,-1),new(1,0),new(0,1)};
        foreach(Vector2 d in dirs)
            if(RainWorldGameplayPlacedObjects.TerrainLikeRoomGetTile(doc,x+(int)d.X,y+(int)d.Y)!=1)return d;
        return Vector2.Zero;
    }

    private static Vector2 RuntimeEntranceApplyDepth(Vector2 v,Vector2 depthPoint,float depth)
    {
        // RWCustom.Custom.ApplyDepthOnVector, identical to ShortcutGraphics via RoomCamera.ApplyDepth.
        depth*=-.025f;v-=depthPoint;depth=(10f-depth)*.1f;v/=depth;v+=depthPoint;return v;
    }

    private static void RefreshRuntimeEntranceNavigationContext(bool runtimeActive)
    {
        runtimeEntranceNavigationLinks.Clear();
        if(!runtimeActive||core?.Document==null)
        {
            rainWorldRuntimeRenderer?.SetRoomExitWorldContext(null);return;
        }
        string roomName=RuntimeEntranceNavigationRoomName();
        if(string.IsNullOrWhiteSpace(roomName)||!worldRoomByName.TryGetValue(roomName,out WorldRoom room)||room==null)
        {
            rainWorldRuntimeRenderer?.SetRoomExitWorldContext(null);return;
        }

        // Resolve ShortcutEntrance -> connection slot directly from the LevelDocument currently
        // displayed by Rendered Preview. This is the same ShortcutMapper/NextShortcutPosition walk
        // as Rain World, so it does not depend on World Editor metadata having been loaded first and
        // also works when the room TXT lives only inside the project.
        List<Vector2> exitStarts=RuntimeEntranceMapRoomExitStarts(core.Document);
        if(exitStarts.Count==0)
        {
            rainWorldRuntimeRenderer?.SetRoomExitWorldContext(null);return;
        }

        string[] connections=WorldVisualConnections(room);
        bool sourceGate=WorldIsGate(room),sourceShelter=WorldRoomHasFlagToken(room,"SHELTER");
        var symbols=new List<RainWorldRuntimeExitSymbolContext>(exitStarts.Count);
        for(int i=0;i<exitStarts.Count;i++)
        {
            Vector2 start=exitStarts[i];if(float.IsNaN(start.X)||float.IsNaN(start.Y))continue;
            int tx=(int)start.X,ty=(int)start.Y;
            string destination=i<connections.Length?(connections[i]??string.Empty).Trim():"DISCONNECTED";
            bool namedConnection=destination.Length>0&&!destination.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase);
            worldRoomByName.TryGetValue(destination,out WorldRoom target);
            // WorldLoader resolves a connection name to an AbstractRoom index. A name whose room
            // variant does not exist in the active timeline resolves like DISCONNECTED here.
            bool connected=namedConnection&&target!=null&&target.HasActiveWorldVariant;
            bool targetAncient=connected&&WorldRoomHasFlagToken(target,"ANCIENTSHELTER");
            bool targetShelter=connected&&(WorldRoomHasFlagToken(target,"SHELTER")||targetAncient);
            bool targetGate=connected&&WorldIsGate(target);
            var symbol=new RainWorldRuntimeExitSymbolContext(tx,ty,connected,sourceGate,sourceShelter,targetShelter,targetAncient,targetGate);
            symbols.Add(symbol);
            // A button exists only for a real resolved next room. DISCONNECTED/foreign slots may still
            // have a Rain World shortcut symbol (notably inside a gate) but cannot navigate locally.
            if(connected)runtimeEntranceNavigationLinks.Add(new RuntimeEntranceNavigationLink{Symbol=symbol,Destination=target.Name});
        }
        rainWorldRuntimeRenderer?.SetRoomExitWorldContext(symbols);
    }

    private static void RuntimeOpenEntranceDestination(string destination)
    {
        if(string.IsNullOrWhiteSpace(destination)||!worldRoomByName.TryGetValue(destination,out WorldRoom target)||target==null)return;
        // Keep navigation inside the rendered runtime path. Save any direct-preview DevTools edit
        // at this action boundary before swapping the room, then let the existing open path preserve
        // Preview/DevTools UI state and resolve the target camera PNGs/settings.
        WorldFlushRenderedPreviewEditsBeforeWorldTab();
        WorldOpenRenderedPreviewInLevelEditor(target);
    }

    private static bool RuntimeEntranceSymbolHiddenByDevTools(int tileX,int tileY)
    {
        if(devTools?.Objects==null)return false;
        for(int i=0;i<devTools.Objects.Count;i++)
        {
            var o=devTools.Objects[i];if(o==null||!RainWorldGameplayPlacedObjects.ObjectActiveStandalone(devTools,o))continue;
            bool ancient=o.Type.Equals("ExitSymbolAncientShelter",StringComparison.OrdinalIgnoreCase);
            bool shelter=o.Type.Equals("ExitSymbolShelter",StringComparison.OrdinalIgnoreCase);
            bool hidden=o.Type.Equals("ExitSymbolHidden",StringComparison.OrdinalIgnoreCase);
            if(!ancient&&!shelter&&!hidden)continue;
            int tx=(int)MathF.Floor(o.Pos.X/20f),ty=(int)MathF.Floor(o.Pos.Y/20f);
            if(tx!=tileX||ty!=tileY)continue;
            // ShortcutGraphics stops at the first active matching ExitSymbol object.
            return hidden;
        }
        return false;
    }

    private static bool RuntimeTryGetHoveredEntranceNavigation(Vector2 canvasMin,Vector2 canvasSize,Vector2 mouse,out RuntimeEntranceNavigationLink hoveredLink,out Vector2 hoveredScreen,out float hitRadius)
    {
        hoveredLink=null;hoveredScreen=Vector2.Zero;hitRadius=0f;
        if(runtimeEntranceNavigationLinks.Count==0||core?.Document==null||rainWorldRuntimeRenderer==null)return false;
        var cams=core.Document.Cameras;if(cams==null||cams.Count==0)return false;
        float panX=core.ImGuiCanvas.ImGuiPanX,panY=core.ImGuiCanvas.ImGuiPanY,ts=core.ImGuiCanvas.ImGuiTileScale;
        float scale=Math.Max(.0001f,ts/20f);hitRadius=Math.Clamp(13f*scale,8f,26f);float hoveredDist=float.MaxValue;
        for(int li=0;li<runtimeEntranceNavigationLinks.Count;li++)
        {
            RuntimeEntranceNavigationLink link=runtimeEntranceNavigationLinks[li];
            if(RuntimeEntranceSymbolHiddenByDevTools(link.Symbol.TileX,link.Symbol.TileY))continue;
            Vector2 hole=RuntimeEntranceHoleDirection(core.Document,link.Symbol.TileX,link.Symbol.TileY);if(hole.LengthSquared()<.5f)continue;
            Vector2 entrance=new(link.Symbol.TileX*20f+10f,link.Symbol.TileY*20f+10f);entrance+=hole*15f;
            for(int ci=0;ci<cams.Count;ci++)
            {
                if(rainWorldRuntimeRenderer.GetCameraBinding(ci)==IntPtr.Zero)continue;
                CameraData cam=cams[ci];Vector2 camOrigin=RainWorldRoomSpace.RuntimeCameraOrigin(core.Document,ci);
                Vector2 depthPoint=camOrigin+new Vector2(700f,533.3334f);
                Vector2 projected=RuntimeEntranceApplyDepth(entrance,depthPoint,-5f);
                Vector2 shake=-runtimeAtmosphere.CameraShakeOffset*scale;
                Vector2 p0=canvasMin+new Vector2(panX+cam.X*ts,panY+cam.Y*ts)+shake;
                Vector2 local=projected-camOrigin;
                Vector2 screen=p0+new Vector2(local.X,800f-local.Y)*scale;
                if(screen.X<canvasMin.X-hitRadius||screen.Y<canvasMin.Y-hitRadius||screen.X>canvasMin.X+canvasSize.X+hitRadius||screen.Y>canvasMin.Y+canvasSize.Y+hitRadius)continue;
                float dist=Vector2.Distance(mouse,screen);
                if(dist<=hitRadius&&dist<hoveredDist){hoveredDist=dist;hoveredLink=link;hoveredScreen=screen;}
            }
        }
        return hoveredLink!=null;
    }

    private static void DrawRuntimeEntranceNavigationOverlay(Vector2 canvasMin,Vector2 canvasSize)
    {
        if(!RuntimeTryGetHoveredEntranceNavigation(canvasMin,canvasSize,ImGui.GetIO().MousePos,out RuntimeEntranceNavigationLink hoveredLink,out Vector2 hoveredScreen,out float hitRadius))return;
        float scale=Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale/20f);

        // Keep the base-game ShortcutGraphics icon itself untouched; the hover affordance is a
        // small ImGui halo around exactly the same projected icon position. This makes the entrance
        // obviously interactive without replacing Rain World's ShortcutDots/Shelter/AShelter/Gate art.
        ImDrawListPtr dl=ImGui.GetWindowDrawList();dl.PushClipRect(canvasMin,canvasMin+canvasSize,true);
        float halo=Math.Clamp(hitRadius+3f,11f,30f);
        dl.AddCircleFilled(hoveredScreen,halo,ImGui.ColorConvertFloat4ToU32(new Vector4(1f,1f,1f,.10f)),24);
        dl.AddCircle(hoveredScreen,halo,ImGui.ColorConvertFloat4ToU32(new Vector4(1f,1f,1f,.78f)),24,Math.Clamp(1.4f*scale,1f,2.4f));
        dl.PopClipRect();
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        RexImGui.SetTooltip("Go to "+hoveredLink.Destination);
        bool middleClick=prefs?.PreviewMiddleClickEntrance??false;
        if((middleClick&&ImGui.IsMouseClicked(ImGuiMouseButton.Middle))||(!middleClick&&ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)))
            RuntimeOpenEntranceDestination(hoveredLink.Destination);
    }

    private static void DrawRainWorldRuntimePreview(Vector2 canvasMin,Vector2 canvasSize)
    {
        if(rainWorldRuntimeRenderer==null||core?.Document==null)return;
        var cams=core.Document.Cameras;
        if(cams==null||cams.Count==0)return;
        float panX=core.ImGuiCanvas.ImGuiPanX,panY=core.ImGuiCanvas.ImGuiPanY,ts=core.ImGuiCanvas.ImGuiTileScale;
        ImDrawListPtr dl=ImGui.GetWindowDrawList();
        dl.PushClipRect(canvasMin,canvasMin+canvasSize,true);
        for(int i=0;i<cams.Count;i++)
        {
            IntPtr binding=rainWorldRuntimeRenderer.GetCameraBinding(i);if(binding==IntPtr.Zero)continue;
            CameraData cam=cams[i];
            Vector2 shake=-runtimeAtmosphere.CameraShakeOffset*(ts/20f);
            Vector2 p0=canvasMin+new Vector2(panX+cam.X*ts,panY+cam.Y*ts)+shake;
            Vector2 p1=p0+new Vector2(70f*ts,40f*ts);
            dl.AddImage(binding,p0,p1,new Vector2(0,0),new Vector2(1,1),0xFFFFFFFF);
        }
        dl.PopClipRect();
    }


    private static void DrawCycleEndRainPreview(Vector2 canvasMin, Vector2 canvasSize)
    {
        // BulletDrip sprite 0 belongs to Rain World's GrabShaders container and is now rendered
        // by RainWorldBulletRainRenderer with the real BulletRain shader. Do not draw a fake
        // colored ImGui line/circle over it here.
    }


    private static void DrawCeilingDripsPreview(Vector2 canvasMin, Vector2 canvasSize)
    {
        if (core?.Document == null || runtimeAtmosphere == null || !runtimeAtmosphere.CeilingDrips) return;
        var particles = runtimeAtmosphere.CeilingDripParticles;
        if (particles == null || particles.Count == 0) return;
        float panX = core.ImGuiCanvas.ImGuiPanX, panY = core.ImGuiCanvas.ImGuiPanY, ts = core.ImGuiCanvas.ImGuiTileScale;
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(canvasMin, canvasMin + canvasSize, true);
        Vector4 black=new Vector4(0f,0f,0f,1f);
        float darkness=1f;
        rainWorldRuntimeRenderer?.TryGetWaterDripPalette(core,0,runtimeAtmosphere,out black,out darkness);
        Vector4 mid=Vector4.Lerp(black,Vector4.One,0.5f);
        for (int i = 0; i < particles.Count; i++)
        {
            var d = particles[i];
            Vector2 cur = Vector2.Lerp(d.LastPos, d.Pos, 0.5f);
            Vector2 tail = Vector2.Lerp(d.LastLastLastPos, d.LastLastPos, 0.5f);
            // WaterDrip.DrawSprites(): shininess * randomLightness * InverseLerp(1,.5,palette.darkness).
            float shine=runtimeAtmosphere.WaterShinyness(cur,0.5f);
            float rnd=d.LastRandomLightness+(d.RandomLightness-d.LastRandomLightness)*0.5f;
            float darkFac=Math.Clamp((darkness-1f)/(0.5f-1f),0f,1f);
            float num1=shine*rnd*darkFac;
            float num2=Math.Clamp(num1/0.5f,0f,1f);
            Vector4 dripCol=num2>=0.5f?Vector4.Lerp(mid,Vector4.One,Math.Clamp((num2-0.5f)/0.5f,0f,1f)):Vector4.Lerp(black,mid,Math.Clamp(num2/0.5f,0f,1f));
            uint col=ImGui.ColorConvertFloat4ToU32(dripCol);
            Vector2 delta = cur - tail;
            if (delta.LengthSquared() < .0001f) delta = new Vector2(0f, -1f);
            Vector2 perp = Vector2.Normalize(new Vector2(-delta.Y, delta.X));
            // WaterDrip positions are Rain World runtime-room coordinates. The editor canvas
            // includes #extraTiles/crop buffers, so convert through the shared room-space bridge
            // instead of flipping against Document.Height (which offsets drips in cropped rooms).
            Vector2 ToScreen(Vector2 game)
            {
                Vector2 editorPx = RainWorldRoomSpace.RuntimeWorldToEditorPixel(core.Document, game);
                return canvasMin + new Vector2(panX + editorPx.X / 20f * ts, panY + editorPx.Y / 20f * ts);
            }
            Vector2 a = ToScreen(cur + perp * d.Width);
            Vector2 b = ToScreen(cur - perp * d.Width);
            Vector2 c = ToScreen(tail);
            dl.AddTriangleFilled(a, b, c, col);
        }
        dl.PopClipRect();
    }

    private static void ForwardShortcuts()
    {
        if(shortcutConsumedThisFrame||!string.IsNullOrEmpty(keybindCaptureId)||ImGui.GetIO().WantTextInput)return;
        // Rotate has a native ImGui bridge so it cannot be blocked by the hidden WinForms
        // ActiveControl left behind by the legacy inspector. This also preserves the normal
        // priority: selected Geometry/Tiles rotate first, otherwise R rotates the active tile.
        if(KeybindPressed(prefs.KeyRotate)&&core.ImGuiHandleRotateShortcut())
        {
            shortcutConsumedThisFrame=true;
            return;
        }
        Keys mods=Keys.None;if(ImGui.GetIO().KeyCtrl)mods|=Keys.Control;if(ImGui.GetIO().KeyShift)mods|=Keys.Shift;if(ImGui.GetIO().KeyAlt)mods|=Keys.Alt;
        foreach(ImGuiKey key in ForwardableImGuiKeys)
        {
            if(!ImGui.IsKeyPressed(key,false)||!TryImGuiKeyToWinFormsKey(key,out Keys winKey))continue;
            core.ImGuiKeyDown(winKey|mods);
        }
    }

    private static void DrawRightPanel()
    {
        ImGui.TextDisabled("EDIT MODE");RexImGui.Separator();
        int mode=(int)core.CurrentMode;
        if(renderedPreviewLevelMode&&mode<8){core.ImGuiSetMode(8);mode=8;}
        int[] visibleModes=renderedPreviewLevelMode?new[]{8,9}:(core.PreviewMode?Enumerable.Range(0,10).ToArray():Enumerable.Range(0,8).ToArray());
        if(!visibleModes.Contains(mode)){core.ImGuiSetMode(renderedPreviewLevelMode?8:1);mode=(int)core.CurrentMode;}
        if(renderedPreviewLevelMode)ImGui.TextDisabled($"Rendered Preview only{(string.IsNullOrWhiteSpace(renderedPreviewRoomName)?string.Empty:" - "+renderedPreviewRoomName)}");
        if(RexImGui.BeginCombo("##mode",ModeNames[Math.Clamp(mode,0,ModeNames.Length-1)])){foreach(int i in visibleModes){bool sel=i==mode;if(RexImGui.Selectable(ModeNames[i],sel)){core.ImGuiSetMode(i);mode=i;if(i==8)runtimeAtmosphere.Reset();}if(sel)ImGui.SetItemDefaultFocus();}ImGui.EndCombo();}
        bool runtimeMode=core.CurrentMode==EditMode.Preview||core.CurrentMode==EditMode.DevTools||core.CurrentMode==EditMode.Creatures;
        if(core.CurrentMode==EditMode.DevTools)
        {
            ImGui.TextDisabled("DEV TOOLS");
            string[] pages={"Room Settings","Objects","Sound","Trigger","Relationships"};
            if(devTools.Page>4)devTools.Page=4;
            int dp=Math.Clamp(devTools.Page,0,pages.Length-1);
            if(RexImGui.BeginCombo("##devtoolpage",pages[dp])){for(int i=0;i<pages.Length;i++){bool sel=i==dp;if(RexImGui.Selectable(pages[i],sel)){devTools.Page=i;dp=i;}if(sel)ImGui.SetItemDefaultFocus();}ImGui.EndCombo();}
        }
        if(core.CurrentMode!=EditMode.DevTools||devTools.Page!=1)
        {
            devIsolatedObject=null;devHoveredPlacedObjectList=null;devGhostObject=null;devGhostSnapshot=null;devGhostActive=false;devDecalRotateActive=false;RainWorldPlacedObjectRuntimeRenderer.PreviewIsolatedObject=null;
        }
        else RainWorldPlacedObjectRuntimeRenderer.PreviewIsolatedObject=null;
        if(core.CurrentMode!=EditMode.DevTools||devTools.Page!=2)
        {
            if(devSoundPreview.IsPlaying)devSoundPreview.Stop();
            devSoundListenerDragging=false;devDraggingSound=-1;devDraggingSoundHandle=-1;
        }
        if(core.CurrentMode!=EditMode.DevTools||devTools.Page!=3)
        {
            devDraggingTrigger=-1;devDraggingTriggerHandle=-1;
        }
        if(!runtimeMode)
        {
            bool geometryLayers=core.CurrentMode==EditMode.Geometry;
            ImGui.TextDisabled(geometryLayers?"LAYERS":"LAYER");
            for(int i=0;i<3;i++)
            {
                if(i>0)ImGui.SameLine();
                bool sel=geometryLayers?core.ImGuiGeometryLayerActive(i):core.WorkLayer==i;
                if(sel)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(0.25882354f,0.27450982f,0.3019608f,1.0f));
                if(RexImGui.Button((i+1).ToString(),new Vector2(65,30)))
                {
                    if(geometryLayers)core.ImGuiToggleGeometryLayer(i);else core.ImGuiSetLayer(i);
                }
                if(sel)ImGui.PopStyleColor();
            }
            if(geometryLayers)ImGui.TextDisabled("Active: "+core.ImGuiGeometryLayerMaskText+"   Tab rotates mask");
        }
        RexImGui.Separator();
        if(core.CurrentMode==EditMode.Geometry) DrawGeometryInspector();
        else if(core.CurrentMode==EditMode.Tiles) DrawTilesInspector();
        else if(core.CurrentMode==EditMode.Light) DrawLightInspector();
        else if(core.CurrentMode==EditMode.Effects) DrawEffectsInspector();
        else if(core.CurrentMode==EditMode.Props) DrawPropsInspector();
        else if(core.CurrentMode==EditMode.Preview) DrawRuntimePreviewInspector();
        else if(core.CurrentMode==EditMode.DevTools) DrawDevToolsInspector();
        else if(core.CurrentMode==EditMode.Creatures) DrawCreaturesEditInspector();
        else RenderWinFormsControls(core.ImGuiModePanel.Controls,0);
    }

    private static void DrawRuntimePreviewInspector()
    {
        ImGui.Text("Rain World Runtime Preview");RexImGui.Separator();
        var rs=runtimeAtmosphere.CurrentSettings;
        bool floodRoom=rs.DangerType.Equals("Flood",StringComparison.OrdinalIgnoreCase)||rs.DangerType.Equals("FloodAndRain",StringComparison.OrdinalIgnoreCase);
        ImGui.PushItemWidth(DevParamControlWidth());
        ImGui.Spacing();
        bool show=runtimeAtmosphere.ShowEffects;if(RexImGui.Checkbox("Show Effects",ref show))runtimeAtmosphere.ShowEffects=show;
        bool effectsPaused=runtimeAtmosphere.EffectsPaused;
        if(RexImGui.Checkbox("Stop Effects",ref effectsPaused))
        {
            runtimeAtmosphere.EffectsPaused=effectsPaused;
            previewEffectsFastTravel=0f;previewEffectsFastTravelAnchor=0f;
        }
        if(effectsPaused)
        {
            float travel=previewEffectsFastTravel;
            ImGui.SetNextItemWidth(-1);
            if(RexImGui.SliderFloat("##effects_fast_travel",ref travel,0f,30f,"Fast travel  %.2fs",ImGuiSliderFlags.AlwaysClamp))
            {
                // Forward-only scrubber: positive motion advances runtime; backward thumb motion
                // only re-anchors the control and can never subtract time from the room.
                float delta=travel-previewEffectsFastTravelAnchor;
                if(delta>0.00001f)runtimeAtmosphere.FastForwardEffects(delta,core);
                previewEffectsFastTravel=travel;previewEffectsFastTravelAnchor=travel;
                if(travel>=29.999f){previewEffectsFastTravel=0f;previewEffectsFastTravelAnchor=0f;}
            }
            if(ImGui.IsItemHovered())RexImGui.SetTooltip("Forward-only effect fast travel. Reaching 30s resets the slider to 0 without rewinding; the next sweep adds another +30s.");
        }
        else {previewEffectsFastTravel=0f;previewEffectsFastTravelAnchor=0f;}
        bool clouds=runtimeAtmosphere.CloudMovement;if(RexImGui.Checkbox("Cloud Movement",ref clouds))runtimeAtmosphere.CloudMovement=clouds;
        if(clouds){float cs=runtimeAtmosphere.CloudMovementSpeed;if(RexImGui.SliderFloat("Cloud movement speed",ref cs,0f,4f,"%.2fx"))runtimeAtmosphere.CloudMovementSpeed=cs;}
        float es=runtimeAtmosphere.EffectsSpeed;if(RexImGui.SliderFloat("Effects speed",ref es,0f,4f,"%.2fx"))runtimeAtmosphere.EffectsSpeed=es;
        DrawRainCycleTimerControl();
        ImGui.Spacing();RexImGui.Separator();
        if(floodRoom)
        {
            int floodRise=(int)MathF.Round(runtimeAtmosphere.PreviewFloodRiseTiles);
            int maxFloodRise=Math.Max(0,RainWorldRoomSpace.RuntimeHeight(core.Document)+25);
            ImGui.SetNextItemWidth(220f);
            if(RexImGui.SliderInt("Flood rise",ref floodRise,0,maxFloodRise,"+%d tiles"))runtimeAtmosphere.PreviewFloodRiseTiles=floodRise;
            if(ImGui.IsItemHovered())RexImGui.SetTooltip("Adds GlobalRain.flood above the authored water level. It never replaces or lowers Environment > Water level.");
        }
        bool rain=runtimeAtmosphere.Rain;if(RexImGui.Checkbox("Rain",ref rain))runtimeAtmosphere.Rain=rain;
        if(rain){float ri=runtimeAtmosphere.RainIntensity;if(RexImGui.SliderFloat("Rain Intensity",ref ri,0f,1f,"%.3f"))runtimeAtmosphere.RainIntensity=ri;}
        bool waterPhysics=runtimeAtmosphere.WaterPhysics;if(RexImGui.Checkbox("Water physics",ref waterPhysics))runtimeAtmosphere.WaterPhysics=waterPhysics;
        bool drips=runtimeAtmosphere.CeilingDrips;if(RexImGui.Checkbox("Ceiling Drips",ref drips))runtimeAtmosphere.CeilingDrips=drips;
        if(drips){float di=runtimeAtmosphere.CeilingDripsIntensity;if(RexImGui.SliderFloat("Ceiling drips intensity",ref di,0f,1f,"%.3f"))runtimeAtmosphere.CeilingDripsIntensity=di;float cycle=runtimeAtmosphere.CycleStartUp;if(RexImGui.SliderFloat("Cycle startup",ref cycle,0f,1f,"%.3f"))runtimeAtmosphere.CycleStartUp=cycle;}
        ImGui.TextDisabled(runtimeAtmosphere.WaterRuntimeActive ? (runtimeAtmosphere.WaterPhysics ? "Water runtime active (40 Hz physics)." : "Water runtime active (static surface; physics off).") : "Water runtime inactive: this room has no authored water.");
        ImGui.Spacing();
        ImGui.PopItemWidth();
    }

    private static float RainTimerAngle(Vector2 center,Vector2 mouse)
    {
        // 0 at the top, positive clockwise. Unwrapping the delta while dragging allows the
        // synthetic blue night extension to occupy a complete second revolution.
        return MathF.Atan2(mouse.X-center.X,-(mouse.Y-center.Y));
    }

    private static float RainTimerInverseLerp(float a,float b,float v)
    {
        if(MathF.Abs(b-a)<0.000001f)return 0f;
        return Math.Clamp((v-a)/(b-a),0f,1f);
    }

    private static bool DrawRainTimerAtlasSprite(ImDrawListPtr dl,string name,Vector2 center,float scale,uint tint)
    {
        if(creatureAtlasCache==null||renderer==null||core==null)return false;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        if(!string.Equals(root,creatureAtlasRoot,StringComparison.OrdinalIgnoreCase))
        {
            DisposeCreatureAtlasBindings(false);creatureAtlasRoot=root;creatureAtlasCache.SetRoot(root);
            previewRainTimerAtlasPrepared=false;
        }
        if(!previewRainTimerAtlasPrepared)
        {
            try{creatureAtlasCache.PrepareMany(new[]{"smallEmptyCircle","Circle4"});}catch(Exception ex){Log("RainMeter atlas preload failed: "+ex.Message);}
            previewRainTimerAtlasPrepared=true;
        }
        if(!creatureAtlasCache.TryGet(name,out var e)||e?.Texture==null)return false;
        if(!creatureAtlasBindings.TryGetValue(e.Texture,out IntPtr binding))
        {binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,e.Texture);creatureAtlasBindings[e.Texture]=binding;}
        if(binding==IntPtr.Zero)return false;
        float x=(e.RectX-e.SourceW*.5f)*scale,y=(e.RectY-e.SourceH*.5f)*scale;
        Vector2 p0=center+new Vector2(x,y),p1=p0+new Vector2(e.RectW*scale,e.RectH*scale);
        dl.AddImage(binding,p0,p1,new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V0),tint);
        return true;
    }

    private static float RainMeterSourceMorph(float segmentFill)
    {
        // RainMeter.Update() num3: 0 = filled Circle4, 1 = smallEmptyCircle transition peak.
        float num2=Math.Clamp(segmentFill,0f,1f);
        float q=RainTimerInverseLerp(0.0333333351f,1f,num2);
        return RainTimerInverseLerp(0.5f,0.475f,MathF.Abs(0.5f-q));
    }

    private static void DrawRainMeterSourceDot(ImDrawListPtr dl,Vector2 p,float segmentFill,uint tint)
    {
        // HUD.RainMeter.Update(): num2 is the fill of one time segment. Fully-live segments snap to
        // Circle4; the boundary segment passes through the VectorCircleFadable state and
        // smallEmptyCircle. The preview keeps RainMeter fade/plop at their fully-visible values.
        float num2=Math.Clamp(segmentFill,0f,1f);
        if(num2<=0f)return;
        float appear=RainTimerInverseLerp(0f,0.0333333351f,num2);
        if(appear<=0.001f)return;
        float num3=RainMeterSourceMorph(num2);
        float rad=(2f+num3)*appear;
        if(appear>.995f&&num3<.01f)
        {
            if(!DrawRainTimerAtlasSprite(dl,"Circle4",p,1f,tint))dl.AddCircleFilled(p,2f,tint,12);
            return;
        }
        if(appear>.995f&&num3>.99f)
        {
            if(!DrawRainTimerAtlasSprite(dl,"smallEmptyCircle",p,1f,tint))dl.AddCircle(p,3f,tint,12,1f);
            return;
        }
        // HUDCircle uses VectorCircleFadable between the two snap graphics. ImGui has no copy of
        // that shader, so mirror its radius/thickness geometry for the single transitioning dot.
        float sourceThickness=num3<=0f?-1f:3.5f+(1f-3.5f)*num3;
        if(sourceThickness<0f||sourceThickness>=rad-.05f)dl.AddCircleFilled(p,rad,tint,16);
        else dl.AddCircle(p,rad,tint,16,Math.Max(.75f,sourceThickness));
    }

    private static void DrawRainCycleTimerControl()
    {
        ImGui.Text("Cycle Time");
        const float w=118f,h=86f;
        // KarmaMeter.rad defaults to 22.5. RainMeter positions each HUDCircle at
        // karmaMeter.Radius + 8.5 + num3 => 31..34 px when fully visible.
        const float sourceRingBase=31f;
        Vector2 size=new Vector2(w,h);
        ImGui.InvisibleButton("##rain_meter_cycle_gizmo",size);
        Vector2 p0=ImGui.GetItemRectMin(),center=p0+new Vector2(w*.5f,h*.5f);
        Vector2 mouse=ImGui.GetIO().MousePos;
        float mouseR=Vector2.Distance(mouse,center);
        bool overRing=ImGui.IsItemHovered()&&mouseR>=18f&&mouseR<=50f;
        if(overRing&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            previewCycleTimerDragging=true;
            previewCycleTimerLastAngle=RainTimerAngle(center,mouse);
        }
        if(previewCycleTimerDragging)
        {
            if(!ImGui.IsMouseDown(ImGuiMouseButton.Left))previewCycleTimerDragging=false;
            else
            {
                float a=RainTimerAngle(center,mouse),d=a-previewCycleTimerLastAngle;
                while(d>MathF.PI)d-=MathF.PI*2f;
                while(d<-MathF.PI)d+=MathF.PI*2f;
                if(MathF.Abs(d)<MathF.PI*.75f)
                    runtimeAtmosphere.CyclePhase=Math.Clamp(runtimeAtmosphere.CyclePhase+d/(MathF.PI*2f),0f,2f);
                previewCycleTimerLastAngle=a;
            }
        }

        ImDrawListPtr dl=ImGui.GetWindowDrawList();
        const int count=RuntimeAtmosphereLayer.PreviewRainMeterCircleCount;
        float amountLeft=runtimeAtmosphere.CycleAmountLeft;
        uint white=ImGui.ColorConvertFloat4ToU32(new Vector4(1f,1f,1f,1f));
        uint blue=ImGui.ColorConvertFloat4ToU32(new Vector4(0f,0f,1f,1f)); // Custom.FadableVectorCircleColors[3]
        for(int i=0;i<count;i++)
        {
            // RainMeter uses DegToVec((1-index/length)*360). Flip Unity Y for ImGui screen space.
            float deg=(1f-i/(float)count)*MathF.PI*2f;
            Vector2 dir=new Vector2(MathF.Sin(deg),-MathF.Cos(deg));
            float seg=RainTimerInverseLerp(i/(float)count,(i+1)/(float)count,amountLeft);
            Vector2 pos=center+dir*(sourceRingBase+RainMeterSourceMorph(seg));
            DrawRainMeterSourceDot(dl,pos,seg,white);
        }
        float night=runtimeAtmosphere.NightExtension01;
        if(night>0f)
        {
            // Synthetic second revolution requested by the editor: unlike RainMeter.AmountLeft this
            // grows forward and is blue, making post-cycle dusk/night explicit without pretending
            // that RainCycle itself contains extra HUD time after the meter reaches zero.
            float filled=night*count;
            for(int step=0;step<count;step++)
            {
                // The synthetic extension follows the gizmo direction: start at 12 o'clock and
                // grow clockwise so continuing the same circular drag feels continuous.
                float angle=(step/(float)count)*MathF.PI*2f;
                Vector2 dir=new Vector2(MathF.Sin(angle),-MathF.Cos(angle));
                float seg=Math.Clamp(filled-step,0f,1f);
                if(seg<=0f)continue;
                Vector2 pos=center+dir*(sourceRingBase+RainMeterSourceMorph(seg));
                DrawRainMeterSourceDot(dl,pos,seg,blue);
            }
        }
        if(overRing||previewCycleTimerDragging)
        {
            if(runtimeAtmosphere.NightExtensionActive)
                RexImGui.SetTooltip($"Post-cycle night preview  {runtimeAtmosphere.NightExtension01*100f:0}%\nBlue circles are the editor-only day/night extension.");
            else
                RexImGui.SetTooltip($"Rain Meter  {runtimeAtmosphere.CycleAmountLeft*100f:0}% left\n20 circles x 30s = 10:00 preview cycle. Drag around the ring; continue past zero for night.");
        }
    }

    private static void DrawDevToolsInspector()
    {
        EnsureDevToolsInitialized();
        devTools.FinalizeUndoGroupIfIdle();
        IntegratedDevToolsRuntime.Sync(devTools);
        string[] pages={"Room Settings","Objects","Sound","Trigger","Relationships"};
        if(devTools.Page>4)devTools.Page=4;
        ImGui.Text("Rain World DevTools - "+pages[Math.Clamp(devTools.Page,0,4)]);RexImGui.Separator();
        ProjectEchoFlush(false);
        if(devTools.Page==0) DrawDevRoomSettings();
        else if(devTools.Page==1) DrawDevObjects();
        else if(devTools.Page==2) DrawDevSound();
        else if(devTools.Page==3) DrawDevTriggers();
        else if(devTools.Page==4) DrawDevRelationshipsInspector();
        RexImGui.Separator();
        DrawDevToolsTemplateMenu();
        DrawDevToolsCampaignSelector();
        ImGui.TextWrapped(devTools.Status);
    }

    private static void DrawDevToolsTemplateMenu()
    {
        bool requestNew=false,requestKeepQuestion=false,requestDirectApply=false;
        bool templatePanelVisible=false;
        if(RexImGui.Button("Template",new Vector2(-1,27)))
        {
            devTemplatePendingLoad=string.Empty;
            ImGui.OpenPopup("DevTemplatePanel##rex_devtools");
        }

        ImGui.SetNextWindowSize(new Vector2(520f,320f),ImGuiCond.Appearing);
        if(RexImGui.BeginPopup("DevTemplatePanel##rex_devtools",ImGuiWindowFlags.NoSavedSettings))
        {
            templatePanelVisible=true;

            string[] templates=devTools.Templates();
            if(!string.IsNullOrWhiteSpace(devTemplateConfigTarget)&&!templates.Any(t=>t.Equals(devTemplateConfigTarget,StringComparison.OrdinalIgnoreCase)))
                devTemplateConfigTarget=string.Empty;

            float totalW=ImGui.GetContentRegionAvail().X;
            float totalH=Math.Max(250f,ImGui.GetContentRegionAvail().Y);
            float spacing=12f;
            float leftW=Math.Min(Math.Max(230f,totalW*0.58f),totalW-170f-spacing);
            if(leftW<180f)leftW=Math.Max(180f,totalW*0.55f);

            RexImGui.BeginChild("##dev_template_left_panel",new Vector2(leftW,totalH),true);
            if(RexImGui.Button("New Template",new Vector2(-1,29f)))
            {
                devTemplateName="template";
                requestNew=true;
                ImGui.CloseCurrentPopup();
            }

            ImGui.Spacing();
            RexImGui.BeginChild("##dev_template_list",new Vector2(0,0),true);
            if(templates.Length==0)
            {
                ImGui.Spacing();
                ImGui.TextDisabled("No templates yet.");
            }
            foreach(string n in templates)
            {
                bool configured=devTemplateConfigTarget.Equals(n,StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Selectable(n+"##devtemplate_"+n,configured,0,new Vector2(0,24f)))
                {
                    devTemplatePendingLoad=n;
                    devTemplateApplySections=devTools.TemplateApplySections(n);
                    ImGui.CloseCurrentPopup();
                    var content=IntegratedDevToolsState.TemplateSection.Effects|IntegratedDevToolsState.TemplateSection.Objects|IntegratedDevToolsState.TemplateSection.Sounds|IntegratedDevToolsState.TemplateSection.Triggers;
                    if((devTemplateApplySections&content)!=0)requestKeepQuestion=true;
                    else requestDirectApply=true;
                }
                if(ImGui.IsItemClicked(ImGuiMouseButton.Right))
                {
                    devTemplateConfigTarget=n;
                    devTemplateApplySections=devTools.TemplateApplySections(n);
                }
            }
            ImGui.EndChild();
            ImGui.EndChild();

            ImGui.SameLine(0f,spacing);

            RexImGui.BeginChild("##dev_template_right_panel",new Vector2(0,totalH),true);
            if(string.IsNullOrWhiteSpace(devTemplateConfigTarget))
            {
                ImGui.TextUnformatted("Template Options");
                RexImGui.Separator();
                ImGui.TextWrapped("Right click a template to configure it.");
            }
            else
            {
                ImGui.TextUnformatted(devTemplateConfigTarget);
                RexImGui.Separator();
                var before=devTemplateApplySections;
                var all=IntegratedDevToolsState.TemplateSection.All;
                var roomSections=IntegratedDevToolsState.TemplateSection.RoomSettings;

                bool allSelected=(devTemplateApplySections&all)==all;
                if(RexImGui.Checkbox("ALL",ref allSelected))
                    devTemplateApplySections=allSelected?all:IntegratedDevToolsState.TemplateSection.None;

                bool roomSelected=(devTemplateApplySections&roomSections)==roomSections;
                if(RexImGui.Checkbox("##template_room_settings_enabled",ref roomSelected))
                {
                    if(roomSelected)devTemplateApplySections|=roomSections;
                    else devTemplateApplySections&=~roomSections;
                }
                ImGui.SameLine();
                bool roomOpen=ImGui.TreeNodeEx("Room Settings##template_room_settings_tree",ImGuiTreeNodeFlags.SpanAvailWidth);
                if(roomOpen)
                {
                    DrawDevTemplateSectionToggle("General",IntegratedDevToolsState.TemplateSection.RoomGeneral);
                    DrawDevTemplateSectionToggle("Effects",IntegratedDevToolsState.TemplateSection.Effects);
                    DrawDevTemplateSectionToggle("Palette",IntegratedDevToolsState.TemplateSection.Palette);
                    DrawDevTemplateSectionToggle("Terrain",IntegratedDevToolsState.TemplateSection.Terrain);
                    ImGui.TreePop();
                }

                DrawDevTemplateSectionToggle("Objects",IntegratedDevToolsState.TemplateSection.Objects);
                DrawDevTemplateSectionToggle("Sound",IntegratedDevToolsState.TemplateSection.Sounds);
                DrawDevTemplateSectionToggle("Trigger",IntegratedDevToolsState.TemplateSection.Triggers);
                DrawDevTemplateSectionToggle("Mod Settings (other mods)",IntegratedDevToolsState.TemplateSection.ModSettings);

                if(before!=devTemplateApplySections)
                    devTools.SetTemplateApplySections(devTemplateConfigTarget,devTemplateApplySections);

                ImGui.Spacing();
                RexImGui.Separator();
                if(RexImGui.Button("Delete",new Vector2(-1,27f)))
                {
                    devTools.DeleteTemplate(devTemplateConfigTarget);
                    if(devTemplatePendingLoad.Equals(devTemplateConfigTarget,StringComparison.OrdinalIgnoreCase))devTemplatePendingLoad=string.Empty;
                    devTemplateConfigTarget=string.Empty;
                }
            }
            ImGui.EndChild();
            ImGui.EndPopup();
        }

        if(requestNew)
        {
            devTemplateNewPopupOpen=true;
            ImGui.OpenPopup("New Template##rex_devtools");
        }

        if(devTemplateNewPopupOpen)
        {
            bool open=devTemplateNewPopupOpen;
            if(RexImGui.BeginPopupModal("New Template##rex_devtools",ref open,ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.Text("Template name");
                ImGui.SetNextItemWidth(300f);RexImGui.InputText("##devtemplname",ref devTemplateName,96);
                bool valid=!string.IsNullOrWhiteSpace(devTemplateName);
                if(!valid)ImGui.BeginDisabled();
                if(RexImGui.Button("Create",new Vector2(145f,27f)))
                {
                    devTools.SaveTemplate(devTemplateName);devTemplateConfigTarget=devTemplateName;devTemplateApplySections=devTools.TemplateApplySections(devTemplateName);devTemplateNewPopupOpen=false;ImGui.CloseCurrentPopup();
                }
                if(!valid)ImGui.EndDisabled();
                ImGui.SameLine();
                if(RexImGui.Button("Cancel",new Vector2(145f,27f)))
                {
                    devTemplateNewPopupOpen=false;ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            devTemplateNewPopupOpen=open&&devTemplateNewPopupOpen;
        }

        if(requestDirectApply)
        {
            devTools.LoadTemplate(devTemplatePendingLoad,true,devTemplateApplySections);
            devTemplateName=devTemplatePendingLoad;devTemplatePendingLoad=string.Empty;
        }
        if(requestKeepQuestion)
        {
            devTemplateLoadPopupOpen=true;
            ImGui.OpenPopup("Load Template##rex_devtools");
        }

        if(devTemplateLoadPopupOpen)
        {
            bool open=devTemplateLoadPopupOpen;
            if(RexImGui.BeginPopupModal("Load Template##rex_devtools",ref open,ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.TextWrapped("Do you wish to keep the objects and more on this room?");
                ImGui.Spacing();
                ImGui.TextDisabled("Yes keeps existing content in the selected Effects / Objects / Sound / Trigger categories and adds the template contents.\nNo replaces only the selected categories. Unselected categories stay untouched.");
                ImGui.Spacing();
                if(RexImGui.Button("Yes",new Vector2(145f,27f)))
                {
                    devTools.LoadTemplate(devTemplatePendingLoad,true,devTemplateApplySections);devTemplateName=devTemplatePendingLoad;devTemplatePendingLoad=string.Empty;devTemplateLoadPopupOpen=false;ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if(RexImGui.Button("No",new Vector2(145f,27f)))
                {
                    devTools.LoadTemplate(devTemplatePendingLoad,false,devTemplateApplySections);devTemplateName=devTemplatePendingLoad;devTemplatePendingLoad=string.Empty;devTemplateLoadPopupOpen=false;ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            devTemplateLoadPopupOpen=open&&devTemplateLoadPopupOpen;
            if(!devTemplateLoadPopupOpen)devTemplatePendingLoad=string.Empty;
        }

        if(!templatePanelVisible&&!devTemplateNewPopupOpen&&!devTemplateLoadPopupOpen&&!requestKeepQuestion&&!requestDirectApply)
            devTemplatePendingLoad=string.Empty;
    }

    private static void DrawDevTemplateSectionToggle(string label,IntegratedDevToolsState.TemplateSection section)
    {
        bool selected=(devTemplateApplySections&section)!=0;
        if(!RexImGui.Checkbox(label,ref selected))return;
        if(selected)devTemplateApplySections|=section;
        else devTemplateApplySections&=~section;
    }

    private static void RequestDevToolsCampaignSwitch(string target)
    {
        target=(target??string.Empty).Trim();
        string current=ProjectDevToolsCampaignValue;
        if(target.Equals(current,StringComparison.OrdinalIgnoreCase))return;

        // Only Global -> campaign asks whether the Global state should be discarded first.
        // Campaign -> campaign is intentionally a fast overlay workflow; campaign -> Global
        // always reloads the untouched Global state.
        if(string.IsNullOrWhiteSpace(current)&&!string.IsNullOrWhiteSpace(target))
        {
            devCampaignPendingSwitch=target;
            devCampaignDeletePromptRequested=true;
            return;
        }

        bool overlay=!string.IsNullOrWhiteSpace(current)&&!string.IsNullOrWhiteSpace(target);
        ProjectLoadDevToolsCampaign(target,overlay);
    }

    private static void DrawDevToolsCampaignSelector()
    {
        // Campaign/timeline RoomSettings are valid Rain World authoring both inside a .RE World
        // project and for a loose room opened directly from vanilla/mod files.
        if(!ProjectDevToolsCampaignAvailable())return;
        ImGui.Spacing();ImGui.TextDisabled("CAMPAIGN");

        string current=ProjectDevToolsCampaignValue;
        string preview=string.IsNullOrWhiteSpace(current)?"Global / all campaigns":RexTimelineCatalog.DisplayName(current);
        if(RexImGui.BeginCombo("Campaign",preview))
        {
            bool global=string.IsNullOrWhiteSpace(current);
            if(RexImGui.Selectable("Global / all campaigns##devcampaign_global",global))RequestDevToolsCampaignSwitch(string.Empty);
            if(global)ImGui.SetItemDefaultFocus();
            foreach(string raw in RexTimelineCatalog.Entries(current))
            {
                bool sel=raw.Equals(current,StringComparison.OrdinalIgnoreCase);string label=RexTimelineCatalog.DisplayName(raw);
                if(RexImGui.Selectable(label+"##devcampaign_"+raw,sel))RequestDevToolsCampaignSwitch(raw);
                if(sel)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }

        if(devCampaignDeletePromptRequested)
        {
            devCampaignDeletePromptRequested=false;
            ImGui.OpenPopup("Delete everything?##devcampaign_switch");
        }
        bool campaignDeletePopupOpen=true;
        if(RexImGui.BeginPopupModal("Delete everything?##devcampaign_switch",ref campaignDeletePopupOpen,ImGuiWindowFlags.AlwaysAutoResize))
        {
            if(RexImGui.Button("Yes",new Vector2(120,27)))
            {
                string target=devCampaignPendingSwitch;devCampaignPendingSwitch=string.Empty;
                ProjectLoadDevToolsCampaign(target,false);ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if(RexImGui.Button("No",new Vector2(120,27)))
            {
                string target=devCampaignPendingSwitch;devCampaignPendingSwitch=string.Empty;
                ProjectLoadDevToolsCampaign(target,true);ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
        if(!campaignDeletePopupOpen)devCampaignPendingSwitch=string.Empty;

        if(RexImGui.Button("Add Mod Campaign...",new Vector2(-1,25)))
        {
            devCampaignAddBuffer=string.Empty;devCampaignAddError=string.Empty;ImGui.OpenPopup("DevCampaignAddPopup");
        }
        if(RexImGui.BeginPopup("DevCampaignAddPopup"))
        {
            ImGui.TextUnformatted("Exact campaign name");
            ImGui.SetNextItemWidth(300);RexImGui.InputText("##devcampaignadd",ref devCampaignAddBuffer,128);
            if(RexImGui.Button("Add",new Vector2(90,25)))
            {
                if(RexTimelineCatalog.AddCustom(devCampaignAddBuffer,out string saved,out string error))
                {
                    devCampaignAddError=string.Empty;RequestDevToolsCampaignSwitch(saved);ImGui.CloseCurrentPopup();
                }
                else devCampaignAddError=error;
            }
            ImGui.SameLine();if(RexImGui.Button("Cancel",new Vector2(90,25))){devCampaignAddError=string.Empty;ImGui.CloseCurrentPopup();}
            if(!string.IsNullOrWhiteSpace(devCampaignAddError))ImGui.TextDisabled(devCampaignAddError);
            ImGui.EndPopup();
        }

        string room=DevToolsCampaignCurrentRoomName();
        if(!string.IsNullOrWhiteSpace(room))
        {
            bool draft=!string.IsNullOrWhiteSpace(current)&&!ProjectDevToolsCampaignSpecificSettingsExists(room,current);
            if(draft)
            {
                ImGui.TextDisabled("No settings file for this campaign yet. Autosave is off.");
                if(RexImGui.Button("Create settings for this campaign",new Vector2(-1,27)))
                {
                    if(DevToolsSaveSettingsForCurrentRoom(room))
                    {
                        projectDevToolsAutosaveRevision=devTools.Revision;
                        projectDevToolsAutosaveNextAt=ProjectDevToolsNow()+ProjectDevToolsAutosaveIntervalSeconds;
                        devTools.Status=$"Created campaign settings: {ProjectRoomSettingsFileName(room,current)}";
                    }
                }
            }
            string fn=string.IsNullOrWhiteSpace(current)?room+"_settings.txt":room+"_settings-"+current+".txt";
            ImGui.TextDisabled(fn);
        }
    }

    private static IEnumerable<string> DevRelationshipCurrentRoomTypes()
    {
        // RelationshipPage.CurrentRegion is region-scoped in Rain World. In the standalone editor,
        // the authoritative region creature set is the World Editor spawner graph when a world is
        // loaded -- regardless of whether that world came from a .re project or a directly opened
        // vanilla/mod world_XX.txt. Include unsaved World Editor creature edits immediately.
        yield return "Slugcat";
        if(WorldRelationshipRegionLoaded())
        {
            foreach(string type in WorldRelationshipCurrentRegionCreatureTypes())yield return type;
            yield break; // loaded World Editor region is authoritative; do not pollute it with room-local DevTools creatures.
        }
        // No World Editor region has been loaded in this session: keep the old room-local fallback.
        foreach(var o in devTools.Objects)if(RainWorldCreatureCatalog.Get(o.Type)!=null)yield return o.Type;
        foreach(var c in creatureRuntime.Creatures)if(c?.Template!=null&&!string.IsNullOrWhiteSpace(c.Template.Type))yield return c.Template.Type;
    }

    private static void DrawDevRelationshipsInspector()
    {
        var selectedInfo=RainWorldCreatureCatalog.Get(devRelationshipPage.SelectedCreature)??RainWorldCreatureCatalog.Get("Slugcat");
        if(selectedInfo!=null)devRelationshipPage.SelectedCreature=selectedInfo.Type;
        ImGui.TextDisabled("VANILLA RELATIONSHIP PAGE");
        if(RexImGui.BeginCombo("Creature",selectedInfo?.DisplayName??devRelationshipPage.SelectedCreature))
        {
            foreach(var t in RainWorldCreatureCatalog.All)
            {
                bool sel=t.Type.Equals(devRelationshipPage.SelectedCreature,StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Selectable(t.DisplayName+"##relcrit_"+t.Type,sel))devRelationshipPage.SelectedCreature=t.Type;
                if(sel)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        if(RexImGui.BeginCombo("Category",devRelationshipPage.Category))
        {
            foreach(string c in DevRelationshipPageModel.Categories){bool sel=c.Equals(devRelationshipPage.Category,StringComparison.OrdinalIgnoreCase);if(RexImGui.Selectable(c,sel))devRelationshipPage.Category=c;if(sel)ImGui.SetItemDefaultFocus();}
            ImGui.EndCombo();
        }
        if(RexImGui.BeginCombo("Order",devRelationshipPage.Order))
        {
            foreach(string o in DevRelationshipPageModel.Orders){bool sel=o.Equals(devRelationshipPage.Order,StringComparison.OrdinalIgnoreCase);if(RexImGui.Selectable(o,sel))devRelationshipPage.Order=o;if(sel)ImGui.SetItemDefaultFocus();}
            ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(-1);RexImGui.InputText("##relationship_search",ref devRelationshipPage.Search,96);
        ImGui.TextDisabled($"Session relationship overrides: {DevRelationshipOverrides.Count}");
        if(DevRelationshipOverrides.Count>0&&RexImGui.Button("Remove changes",new Vector2(-1,27))){DevRelationshipOverrides.Clear();devTools.Touch();}
        ImGui.TextDisabled("Edit the A -> B and B -> A cards directly on the room viewport.");
    }

    private static Vector4 DevRelationshipColor(string from,string to)
    {
        if(DevRelationshipOverrides.TryGetDirect(from,to,out _))return new Vector4(0f,.6f,.2f,1f);
        if(DevRelationshipOverrides.TryGetInheritedEither(from,to,out _))return new Vector4(.3f,.5f,0f,1f);
        var t=RainWorldCreatureCatalog.Get(from);var baseRel=RainWorldCreatureCatalog.GetBaseRelationship(from,to);
        if(t!=null&&baseRel.Equals(t.DefaultRelationship))return new Vector4(1f,0f,0f,1f);
        if(t!=null&&!string.IsNullOrWhiteSpace(t.Ancestor)&&RainWorldCreatureCatalog.GetBaseRelationship(t.Ancestor,to).Equals(baseRel))return new Vector4(1f,.4f,0f,1f);
        return new Vector4(0f,.2f,.8f,1f);
    }

    private static bool DrawRelationshipValueEditor(string id,string from,string to)
    {
        bool changed=false;var rel=RainWorldCreatureCatalog.GetRelationship(from,to);int kind=(int)rel.Kind;float intensity=rel.Intensity;
        ImGui.PushStyleColor(ImGuiCol.Text,DevRelationshipColor(from,to));
        ImGui.SetNextItemWidth(112f);
        if(RexImGui.BeginCombo("##reltype_"+id,rel.Kind.ToString()))
        {
            foreach(CreatureRelationshipKind k in DevRelationshipPageModel.RelationOrder)
            {
                bool sel=k==rel.Kind;if(RexImGui.Selectable(k.ToString(),sel)){kind=(int)k;changed=true;}if(sel)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        ImGui.PopStyleColor();
        ImGui.SameLine();ImGui.SetNextItemWidth(72f);
        if(RexImGui.SliderFloat("##relint_"+id,ref intensity,0f,1f,"%.2f"))changed=true;
        if(changed)DevRelationshipOverrides.Set(from,to,new CreatureRelationshipValue((CreatureRelationshipKind)kind,Math.Clamp(intensity,0f,1f)));
        if(DevRelationshipOverrides.TryGetDirect(from,to,out _))
        {
            ImGui.SameLine();if(RexImGui.SmallButton("x##relreset_"+id)){DevRelationshipOverrides.Reset(from,to);changed=true;}
        }
        if(changed)devTools.Touch();
        return changed;
    }

    private static void DrawDevRelationshipsOverlay(Vector2 canvasMin,Vector2 canvasSize)
    {
        Vector2 pad=new(12,12),pos=canvasMin+pad,size=new(Math.Max(300,canvasSize.X-pad.X*2),Math.Max(180,canvasSize.Y-pad.Y*2));
        ImGui.SetNextWindowPos(pos,ImGuiCond.Always);ImGui.SetNextWindowSize(size,ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(.92f);
        ImGuiWindowFlags flags=ImGuiWindowFlags.NoTitleBar|ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoResize|ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoCollapse;
        if(!ImGui.Begin("##dev_relationship_page_overlay",flags)){ImGui.End();return;}
        string selected=devRelationshipPage.SelectedCreature;
        var baseList=DevRelationshipPageModel.Filter(devRelationshipPage.Category,DevRelationshipCurrentRoomTypes());
        if(!string.IsNullOrWhiteSpace(devRelationshipPage.Search))baseList=baseList.Where(x=>x.Type.Contains(devRelationshipPage.Search,StringComparison.OrdinalIgnoreCase)||x.DisplayName.Contains(devRelationshipPage.Search,StringComparison.OrdinalIgnoreCase)).ToList();
        var list=DevRelationshipPageModel.Order(baseList,devRelationshipPage.Order,selected).ToList();
        ImGui.TextDisabled($"{selected}   |   {devRelationshipPage.Category}   |   {devRelationshipPage.Order}   |   {list.Count} creatures");RexImGui.Separator();
        float cardW=250f,cardH=92f,gap=8f;int cols=Math.Max(1,(int)((ImGui.GetContentRegionAvail().X+gap)/(cardW+gap)));
        int col=0;
        foreach(var t in list)
        {
            ImGui.PushID("relcard_"+t.Type);
            ImGui.BeginGroup();
            Vector2 p0=ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(cardW,cardH));Vector2 p1=p0+new Vector2(cardW,cardH);
            var dl=ImGui.GetWindowDrawList();dl.AddRectFilled(p0,p1,0xD9232328u,4f);dl.AddRect(p0,p1,0x665E5E68u,4f);
            ImGui.SetCursorScreenPos(p0+new Vector2(7,5));ImGui.TextUnformatted(t.DisplayName);
            ImGui.SetCursorScreenPos(p0+new Vector2(7,27));ImGui.TextDisabled("Me -> them");ImGui.SameLine();DrawRelationshipValueEditor("a_"+t.Type,selected,t.Type);
            ImGui.SetCursorScreenPos(p0+new Vector2(7,56));ImGui.TextDisabled("Them -> me");ImGui.SameLine();DrawRelationshipValueEditor("b_"+t.Type,t.Type,selected);
            ImGui.SetCursorScreenPos(new Vector2(p0.X,p1.Y));ImGui.EndGroup();ImGui.PopID();
            col++;if(col<cols)ImGui.SameLine(0,gap);else col=0;
        }
        ImGui.End();
    }

    private static IntegratedDevToolsState.DevRoomSettings DevResolvedRoomSettingsFromPreview()
    {
        var r=new IntegratedDevToolsState.DevRoomSettings();
        try
        {
            var settings=core?.ImGuiGetPreviewRuntimeSettings();
            if(settings==null)return r;
            r.DangerType=settings.DangerType??r.DangerType;r.RainIntensity=settings.RainIntensity;r.RumbleIntensity=settings.RumbleIntensity;
            r.CeilingDrips=settings.CeilingDrips;r.WaveSpeed=settings.WaveSpeed;r.WaveLength=settings.WaveLength;r.WaveAmplitude=settings.WaveAmplitude;
            r.SecondWaveLength=settings.SecondWaveLength;r.SecondWaveAmplitude=settings.SecondWaveAmplitude;r.Clouds=settings.Clouds;r.Grime=settings.Grime;r.WetTerrain=settings.WetTerrain;
            r.Palette=settings.Palette;r.EffectColorA=settings.EffectColorA;r.EffectColorB=settings.EffectColorB;r.FadePalette=settings.FadePalette;r.FadeAmount=settings.FadeAmount;
            int screens=Math.Max(0,core?.Document?.Cameras?.Count??0);r.FadeAmounts=new float[screens];
            if(screens>0){int cam=Math.Clamp(core?.SelectedCameraIndex??0,0,screens-1);r.FadeAmounts[cam]=settings.FadeAmount;}
        }
        catch{}
        return r;
    }

    private static void EnsureDevToolsInitialized()
    {
        if(devTools.Initialized)return;
        Stopwatch initTimer=Stopwatch.StartNew();
        devTools.Initialized=true;
        try
        {
            // A DevTools state is room-local. Reinitializing after a room switch must start from
            // a clean state or a room with no settings file would keep the previous room's
            // Effects/PlacedObjects/Sounds/Triggers in memory.
            devTools.Room=DevResolvedRoomSettingsFromPreview();devTools.TemplateName="NONE";devTools.SettingsPath=string.Empty;devTools.ResetRoomSettingsSerializationState();
            devTools.Effects.Clear();devTools.Objects.Clear();devTools.Sounds.Clear();devTools.Triggers.Clear();devTools.UnknownLines.Clear();

            var settings=core.ImGuiGetPreviewRuntimeSettings();
            string source=settings?.SettingsPath??string.Empty;
            string campaignRoom=DevToolsCampaignCurrentRoomName();
            projectDevToolsCampaign=string.Empty;projectDevToolsCampaignRoom=campaignRoom;
            string projectRoom=string.Empty,target=string.Empty;
            bool projectRoomSettings=currentProject!=null&&currentProject.Kind==RexProjectKind.World&&core?.Document!=null;
            if(projectRoomSettings)
            {
                projectRoom=ProjectCurrentRoomNameForSave(currentProject);
                projectRoomSettings=!string.IsNullOrWhiteSpace(projectRoom);
                if(projectRoomSettings)
                {
                    projectDevToolsCampaign=string.Empty;projectDevToolsCampaignRoom=projectRoom;
                    target=ProjectAuthoringSettingsPath(currentProject,projectRoom,string.Empty);
                    string resolved=ProjectResolveProjectSettingsSource(currentProject,projectRoom,string.Empty);
                    if(File.Exists(resolved))source=resolved;
                }
            }

            if(!string.IsNullOrWhiteSpace(source)&&File.Exists(source))
            {
                LoadDevToolsSettingsWithLayers(source,devTools.Room);
                if(projectRoomSettings)
                {
                    // Imported vanilla/mergedmods settings are read-only sources. All edits from a
                    // Project go to the project's authoring/runtime ROOM_settings.txt.
                    devTools.SettingsPath=target;devTools.ResetUndoHistoryBaseline();
                    devTools.Status=$"Campaign: Global - {Path.GetFileName(source)}";
                }
            }
            else
            {
                if(projectRoomSettings)
                {
                    devTools.SettingsPath=target;
                    devTools.Status="Campaign: Global - new ROOM_settings.txt";
                }
                devTools.Touch(false);
            }
        }
        catch(Exception ex)
        {
            Log("DevTools initialization fallback: "+ex.Message);
            devTools.Touch(false);
        }
        // Initialization/load is the clean baseline. This is deliberately done before the
        // inspector controls are drawn, so an edit made on the very first DevTools frame is not
        // swallowed as if it were part of loading the room.
        ProjectDevToolsAutosaveBaselineCurrentDocument();
        Log($"DevTools editor state initialized in {initTimer.Elapsed.TotalMilliseconds:0.0} ms: effects={devTools.Effects.Count} objects={devTools.Objects.Count} sounds={devTools.Sounds.Count} triggers={devTools.Triggers.Count}.");
    }

    // Echo Extender (EEGhostSpot / EchoPresenceOverride) only exists while the project depends on
    // the RegionKit mod — it is enabled unconditionally by the RegionKit plugin when installed.
    // Hidden otherwise: absent from both the Objects palette and the Effects palette.
    private static bool EchoRegionKitEnabled()=>ProjectEchoRegionKitEnabled(currentProject);
    private static bool DevEchoPaletteVisible(string n)
        =>EchoRegionKitEnabled()||(!n.Equals("EEGhostSpot",StringComparison.OrdinalIgnoreCase)&&!n.Equals("EchoPresenceOverride",StringComparison.OrdinalIgnoreCase));

    private static string DevEchoCurrentRoomName()
    {
        try
        {
            string fp=core?.Document?.FilePath??string.Empty;
            if(string.IsNullOrWhiteSpace(fp))return string.Empty;
            string name=Path.GetFileNameWithoutExtension(fp);
            if(name.EndsWith("_settings",StringComparison.OrdinalIgnoreCase))name=name[..^"_settings".Length];
            return name;
        }
        catch{return string.Empty;}
    }

    private static float DevParamControlWidth()
    {
        // Vanilla DevTools panels keep a compact control column; labels/NumberText live beside it.
        // Cap the control width so enlarging a mini-window does not stretch sliders over their text.
        float avail=Math.Max(1f,ImGui.GetContentRegionAvail().X);
        return Math.Clamp(avail*.55f,150f,220f);
    }

    // DevTools 1.11.8 renders slider NumberText separately from the nub.  Keep RVE's
    // underlying float untouched and only mirror the vanilla display text beside the slider.
    private static bool DevSliderText(string label,ref float value,float min,float max,Func<float,string> display)
    {
        ImGui.SetNextItemWidth(DevParamControlWidth());
        bool changed=RexImGui.SliderFloat(label,ref value,min,max," ");
        ImGui.SameLine();ImGui.TextUnformatted(display(value));
        return changed;
    }
    private static bool DevUnitPercent(string label,ref float value)
        => DevSliderText(label,ref value,0f,1f,v=>((int)(v*100f)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"%");
    private static bool DevWindAngleGizmo(ref float normalizedAngle)
    {
        bool changed=false;float deg=(normalizedAngle-MathF.Floor(normalizedAngle))*360f;
        ImGui.TextUnformatted("Angle");
        Vector2 size=new(74,74);ImGui.InvisibleButton("##wind_effect_angle_gizmo",size);
        Vector2 min=ImGui.GetItemRectMin(),center=min+size*.5f;float radius=30f;var dl=ImGui.GetWindowDrawList();
        dl.AddCircle(center,radius,ImGui.GetColorU32(ImGuiCol.Border),48,1.5f);dl.AddCircleFilled(center,2.5f,ImGui.GetColorU32(ImGuiCol.Text));
        float rad=deg*MathF.PI/180f;Vector2 tip=center+new Vector2(MathF.Sin(rad),-MathF.Cos(rad))*radius;dl.AddLine(center,tip,ImGui.GetColorU32(ImGuiCol.Text),2.2f);
        if(ImGui.IsItemActive()&&ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Vector2 m=ImGui.GetIO().MousePos-center;float d=MathF.Atan2(m.X,-m.Y)*180f/MathF.PI;if(d<0)d+=360f;float nv=d/360f;if(MathF.Abs(nv-normalizedAngle)>.00001f){normalizedAngle=nv;changed=true;}
        }
        ImGui.SameLine();ImGui.TextUnformatted(((int)MathF.Round(deg)).ToString(System.Globalization.CultureInfo.InvariantCulture)+" deg");
        return changed;
    }

    private static bool TryGetEffectTooltip(string type,out string text)
    {
        // Keep the authored DevTools window compact: expose only the concise user-facing
        // dependency/behavior notes requested for these effects, not the long audit notes.
        if((type.Equals("BrokenZeroG",StringComparison.OrdinalIgnoreCase)||type.Equals("BorderPushBack",StringComparison.OrdinalIgnoreCase))&&VanillaDevToolsCatalog.GameplayEffectTooltips.TryGetValue(type,out text))return true;
        if((type.Equals("SunBlock",StringComparison.OrdinalIgnoreCase)||type.Equals("LightBurn",StringComparison.OrdinalIgnoreCase)||type.Equals("ProjectedScanLines",StringComparison.OrdinalIgnoreCase)||type.Equals("SuperStructureProjector",StringComparison.OrdinalIgnoreCase))&&VanillaDevToolsCatalog.LightingEffectTooltips.TryGetValue(type,out text))return true;
        if(VanillaDevToolsCatalog.DecorationEffectTooltips.TryGetValue(type,out text))return true;
        text=string.Empty;return false;
    }
    private static void DrawDevEffectTooltip(string type)
    {
        if(!ImGui.IsItemHovered())return;
        if(!TryGetEffectTooltip(type,out string text)||string.IsNullOrWhiteSpace(text))return;
        RexImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize()*28f);
        ImGui.TextWrapped(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }
    private static bool DevDragText(string label,ref float value,float speed,float min,float max,Func<float,string> display)
    {
        ImGui.SetNextItemWidth(DevParamControlWidth());
        bool changed=RexImGui.DragFloat(label,ref value,speed,min,max," ");
        ImGui.SameLine();ImGui.TextUnformatted(display(value));
        return changed;
    }
    private static string DevInt(float v)=>((int)v).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void DrawDevRoomSettings()
    {
        string[] tabs={"Room Settings","Effects","Palette","Terrain"};int t=Math.Clamp(devTools.RoomTab,0,3);
        if(RexImGui.BeginCombo("##roomsettingstab",tabs[t])){for(int i=0;i<tabs.Length;i++){bool sel=i==t;if(RexImGui.Selectable(tabs[i],sel)){devTools.RoomTab=i;t=i;}if(sel)ImGui.SetItemDefaultFocus();}ImGui.EndCombo();}
        RexImGui.Separator();var r=devTools.Room;
        ImGui.PushItemWidth(DevParamControlWidth());
        if(t==0)
        {
            // Rain World DevTools DangerTypeCycler walks the registered RoomRain.DangerType ExtEnum.
            // Keep the official 1.11.8 + Downpour + Watcher set here, while preserving an unknown
            // mod-registered value already authored in the room instead of silently showing None.
            string[] danger={"None","Rain","Flood","FloodAndRain","Thunder","AerieBlizzard","Blizzard","Sandstorm"};
            int di=Array.FindIndex(danger,x=>x.Equals(r.DangerType,StringComparison.OrdinalIgnoreCase));
            string dangerPreview=di>=0?danger[di]:(string.IsNullOrWhiteSpace(r.DangerType)?"None":r.DangerType);
            if(RexImGui.BeginCombo("Danger Type",dangerPreview)){for(int i=0;i<danger.Length;i++){bool selected=i==di;if(RexImGui.Selectable(danger[i],selected))r.DangerType=danger[i];if(selected)ImGui.SetItemDefaultFocus();}ImGui.EndCombo();}
            DevUnitPercent("Rain Intensity",ref r.RainIntensity);DevUnitPercent("Rumble Intensity",ref r.RumbleIntensity);DevUnitPercent("Ceiling Drips",ref r.CeilingDrips);
            DevSliderText("Wave Speed",ref r.WaveSpeed,0,1,v=>((int)((-0.0333333351f+(0.0666666702f*v))*1000f)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"kPX/f");
            DevSliderText("Wave Length",ref r.WaveLength,0,1,v=>((int)(50f+700f*v)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"px");
            DevSliderText("Wave Amplitude",ref r.WaveAmplitude,0,1,v=>((int)(1f+39f*v)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"px");
            DevSliderText("Rollback Lgth",ref r.SecondWaveLength,0,1,v=>((int)(200f*v)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"%");
            DevSliderText("Rollback amp",ref r.SecondWaveAmplitude,0,1,v=>((int)(100f*v)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"%");
            DevUnitPercent("Clouds",ref r.Clouds);DevUnitPercent("Grime",ref r.Grime);DevUnitPercent("Rndm Itm Density",ref r.RandomObjsDens);DevUnitPercent("Rndm Itm Spear %",ref r.RandomObjsSpearChance);DevUnitPercent("Water Light",ref r.WaterReflectionAlpha);RexImGui.Checkbox("Wet terrain",ref r.WetTerrain);RexImGui.Checkbox("Room specific script",ref r.RoomSpecificScript);
        }
        else if(t==1) DrawDevEffects();
        else if(t==2)
        {
            bool paletteChanged=false;
            bool regionKitFadeChanged=false;
            if(RexImGui.InputInt("Palette",ref r.Palette))paletteChanged=true;
            if(RexImGui.InputInt("Effect Color A",ref r.EffectColorA))paletteChanged=true;
            if(RexImGui.InputInt("Effect Color B",ref r.EffectColorB))paletteChanged=true;
            int fadeScreens=Math.Max(0,core?.Document?.Cameras?.Count??0);

            int contiguousMore=0;
            if(RexModSupport.RegionKitEnabled)while(contiguousMore<devTools.RegionKitMorePalettes.Count&&devTools.RegionKitMorePalettes[contiguousMore]!=null)contiguousMore++;
            if(!RexModSupport.RegionKitEnabled)devRegionKitFadeSelection=0;
            devRegionKitFadeSelection=Math.Clamp(devRegionKitFadeSelection,0,contiguousMore);

            // RegionKit selector: the vanilla FadePalette is slot 1, then MorePalette0/1/... are
            // shown as Fade Palette 2/3/... . Keep this combo immediately above the palette number.
            if(RexModSupport.RegionKitEnabled)
            {
                string selectedFadeLabel=devRegionKitFadeSelection==0?"Fade Palette 1 (Vanilla)":$"Fade Palette {devRegionKitFadeSelection+1}";
                if(RexImGui.BeginCombo("##regionkit_fade_palette_selector",selectedFadeLabel))
                {
                    for(int fi=0;fi<=contiguousMore;fi++)
                    {
                        string label=fi==0?"Fade Palette 1 (Vanilla)":$"Fade Palette {fi+1}";bool selected=fi==devRegionKitFadeSelection;
                        if(RexImGui.Selectable(label+"##regionkit_fade_slot_"+fi,selected))devRegionKitFadeSelection=fi;
                        if(selected)ImGui.SetItemDefaultFocus();
                    }
                    ImGui.EndCombo();
                }
            }

            if(devRegionKitFadeSelection==0)
            {
                if(RexImGui.InputInt("Fade Palette",ref r.FadePalette)){if(r.FadePalette<0)r.FadePalette=-1;paletteChanged=true;}
                if(r.FadeAmounts==null){r.FadeAmounts=Array.Empty<float>();paletteChanged=true;}
                if(r.FadeAmounts.Length!=fadeScreens){var old=r.FadeAmounts;Array.Resize(ref old,fadeScreens);r.FadeAmounts=old;paletteChanged=true;}
                bool noFadePalette=r.FadePalette<0;if(noFadePalette)ImGui.BeginDisabled();
                for(int i=0;i<fadeScreens;i++)
                {
                    float fade=r.FadeAmounts[i];
                    if(DevUnitPercent($"Screen {i}",ref fade)){r.FadeAmounts[i]=fade;r.FadeAmount=r.FadeAmounts.Length>0?r.FadeAmounts[0]:0f;paletteChanged=true;}
                }
                if(noFadePalette)ImGui.EndDisabled();
            }
            else
            {
                int moreIndex=devRegionKitFadeSelection-1;
                var more=moreIndex>=0&&moreIndex<devTools.RegionKitMorePalettes.Count?devTools.RegionKitMorePalettes[moreIndex]:null;
                if(more!=null)
                {
                    int fadePalette=more.Palette;
                    if(RexImGui.InputInt("Fade Palette",ref fadePalette)){more.Palette=Math.Max(0,fadePalette);paletteChanged=true;regionKitFadeChanged=true;}
                    if(more.FadeAmounts==null){more.FadeAmounts=Array.Empty<float>();paletteChanged=true;regionKitFadeChanged=true;}
                    if(more.FadeAmounts.Length!=fadeScreens){var old=more.FadeAmounts;Array.Resize(ref old,fadeScreens);more.FadeAmounts=old;paletteChanged=true;regionKitFadeChanged=true;}
                    bool disabled=more.Palette<0;if(disabled)ImGui.BeginDisabled();
                    for(int i=0;i<fadeScreens;i++)
                    {
                        float fade=more.FadeAmounts[i];
                        if(DevUnitPercent($"Screen {i}",ref fade)){more.FadeAmounts[i]=fade;paletteChanged=true;regionKitFadeChanged=true;}
                    }
                    if(disabled)ImGui.EndDisabled();
                    if(RexImGui.Button("Remove Fade Palette"))
                    {
                        devTools.RegionKitMorePalettes.RemoveAt(moreIndex);devRegionKitFadeSelection=Math.Clamp(devRegionKitFadeSelection-1,0,Math.Max(0,devTools.RegionKitMorePalettes.Count));paletteChanged=true;regionKitFadeChanged=true;
                    }
                }
            }
            if(regionKitFadeChanged)devTools.MarkRegionKitMorePalettesEdited();
            if(paletteChanged)devTools.Touch();

            // Requested RegionKit control: this remains the final button in the Palette group.
            if(RexModSupport.RegionKitEnabled&&RexImGui.Button("Add Fade Palette"))
            {
                devTools.RegionKitMorePalettes.Add(new IntegratedDevToolsState.RegionKitFadePaletteState{Palette=0,FadeAmounts=new float[fadeScreens]});
                devRegionKitFadeSelection=devTools.RegionKitMorePalettes.Count;devTools.MarkRegionKitMorePalettesEdited();devTools.Touch();
            }
        }
        else
        {
            bool terrainChanged=false;
            if(RexImGui.InputText("Terrain Palette",ref r.TerrainPalette,128))terrainChanged=true;
            if(RexImGui.InputText("Terrain Fade Palette",ref r.TerrainFadePalette,128))terrainChanged=true;
            int terrainScreens=Math.Max(0,core?.Document?.Cameras?.Count??0);
            if(!string.IsNullOrWhiteSpace(r.TerrainFadePalette)&&!r.TerrainFadePalette.Equals("NO PALETTE",StringComparison.OrdinalIgnoreCase))
            {
                if(r.TerrainFadeAmounts==null){r.TerrainFadeAmounts=Array.Empty<float>();terrainChanged=true;}
                if(r.TerrainFadeAmounts.Length!=terrainScreens){var old=r.TerrainFadeAmounts;Array.Resize(ref old,terrainScreens);r.TerrainFadeAmounts=old;terrainChanged=true;}
                for(int i=terrainScreens-1;i>=0;i--){float terrainFadePct=r.TerrainFadeAmounts[i]*100f;if(RexImGui.SliderFloat($"Screen {i}:##terrainfade{i}",ref terrainFadePct,0,100,"%.0f%%")){r.TerrainFadeAmounts[i]=terrainFadePct*.01f;terrainChanged=true;}}
            }
            if(DevUnitPercent("Sky Fade",ref r.TerrainSkyFade))terrainChanged=true;
            if(DevSliderText("Depth",ref r.TerrainDepth,-10,5,v=>v.ToString(".0",System.Globalization.CultureInfo.InvariantCulture)))terrainChanged=true;
            if(DevUnitPercent("Waves",ref r.TerrainWaves))terrainChanged=true;
            if(DevSliderText("Edge Radius",ref r.TerrainEdgeRadius,0,200,v=>((int)v).ToString(System.Globalization.CultureInfo.InvariantCulture)+"%"))terrainChanged=true;
            if(DevUnitPercent("Grain",ref r.TerrainGrain))terrainChanged=true;
            if(DevUnitPercent("Goo Height",ref r.TerrainGooHeight))terrainChanged=true;
            if(DevUnitPercent("Stain Height",ref r.TerrainStainHeight))terrainChanged=true;
            if(DevUnitPercent("Stain Brightness",ref r.TerrainStainBrightness))terrainChanged=true;
            if(DevUnitPercent("Stain Amount",ref r.TerrainStainAmount))terrainChanged=true;
            if(DevUnitPercent("Light",ref r.TerrainLight))terrainChanged=true;
            if(terrainChanged)devTools.Touch();
        }
        ImGui.PopItemWidth();
    }

    private static void DrawDevEffects()
    {
        // Same selector layout as the Props catalog: groups on the left, items on the right.
        ImGui.SetNextItemWidth(-1);RexImGui.InputText("##devfxsearch",ref devTools.Search,128);
        ImGui.Columns(2,"##dev_effect_catalog_columns",true);
        foreach(var kv in VanillaDevToolsCatalog.Effects)
        {
            bool selected=string.Equals(kv.Key,devTools.EffectGroup,StringComparison.OrdinalIgnoreCase);
            if(RexImGui.Selectable(kv.Key+"##devfxgroup_"+kv.Key,selected))devTools.EffectGroup=kv.Key;
        }
        ImGui.NextColumn();
        if(!string.IsNullOrWhiteSpace(devTools.Search))
        {
            foreach(var group in VanillaDevToolsCatalog.Effects)
            foreach(string n in group.Value)
            {
                if(!DevEchoPaletteVisible(n))continue;
                if(!n.Contains(devTools.Search,StringComparison.OrdinalIgnoreCase))continue;
                ImGui.PushStyleColor(ImGuiCol.Text,DevCatalogColor(group.Key,n,false));
                bool devFxChosen=RexImGui.Selectable(n+"  ["+group.Key+"]##devfxsearch_"+group.Key+"_"+n);ImGui.PopStyleColor();
                DrawDevEffectTooltip(n);
                if(devFxChosen)
                {
                    devTools.EffectGroup=group.Key;
                    ToggleDevEffect(n);
                }
            }
        }
        else
        {
            string g=devTools.EffectGroup;
            if(VanillaDevToolsCatalog.Effects.TryGetValue(g,out var list))
            foreach(string n in list)
            {
                if(!DevEchoPaletteVisible(n))continue;
                ImGui.PushStyleColor(ImGuiCol.Text,DevCatalogColor(g,n,false));bool devFxChosen=RexImGui.Selectable(n+"##devfxitem_"+n);ImGui.PopStyleColor();
                DrawDevEffectTooltip(n);
                if(devFxChosen)
                {
                    ToggleDevEffect(n);
                }
            }
        }
        ImGui.Columns(1);
        RexImGui.Separator();ImGui.TextDisabled("ACTIVE EFFECTS");
        for(int i=0;i<devTools.Effects.Count;i++)
        {
            var e=devTools.Effects[i];
            ImGui.PushStyleColor(ImGuiCol.Text,DevCatalogColor("active",e.Type,false));
            bool pick=RexImGui.Selectable(e.Type+"##activefx"+i);
            ImGui.PopStyleColor();
            DrawDevEffectTooltip(e.Type);
            if(pick)e.Open=true;
            DrawEffectWindow(e,i);
        }
        DrawRequiredDependencyPopup();
    }

    private static bool IsRippleSettingsUiType(string type)
        =>!string.IsNullOrWhiteSpace(type)&&type.Replace(" ","").Equals("RippleSettings",StringComparison.OrdinalIgnoreCase);

    // Watcher.RippleEffectSettings.CountScreens(): WorldLoader.FindRoomFile(name,false,".txt"),
    // then room file line index 3 split by '|'. Reuse the runtime's exact WorldLoader search order.
    private static int RippleSettingsCountScreens(string roomName)
    {
        if(string.IsNullOrWhiteSpace(roomName))return 0;
        try
        {
            string root=core?.ImGuiGetRainWorldRoot()??string.Empty;
            string file=RainWorldPlacedObjectRuntimeRenderer.RRFindRoomFileAppend(root,roomName.Trim(),".txt");
            if(string.IsNullOrWhiteSpace(file)||!File.Exists(file))return 0;
            string[] lines=File.ReadAllLines(file);if(lines.Length<=3)return 0;
            return lines[3].Split('|').Length;
        }
        catch{return 0;}
    }

    // RippleEffectSettings.destRoom setter recomputes rippleScreens and ResetScreenMap(). The
    // screenMap length belongs to the SOURCE room and stays fixed; only its values are reset.
    private static void ResetRippleSettingsScreenMap(IntegratedDevToolsState.EffectInstance e,string destRoom)
    {
        if(e==null)return;int len=e.RippleScreenMap?.Length??0;
        // Legacy/imported records can predate screenMap. A newly constructed source object would
        // have CountScreens(currentRoom) entries, which is equivalent to the editor camera count.
        if(len==0)len=Math.Max(0,core?.Document?.Cameras?.Count??0);
        int rippleScreens=string.IsNullOrWhiteSpace(destRoom)?0:RippleSettingsCountScreens(destRoom);
        var map=new int[len];for(int i=0;i<len;i++)map[i]=i<rippleScreens?i+1:0;e.RippleScreenMap=map;
    }

    private static void DrawEffectWindow(IntegratedDevToolsState.EffectInstance e,int index)
    {
        if(!e.Open)return;bool open=e.Open;bool changed=false;
        ImGui.SetNextWindowSize(new Vector2(340,e.Type.Equals("WaterFlux",StringComparison.OrdinalIgnoreCase)?390:(e.Type.Replace(" ","").Equals("RippleSettings",StringComparison.OrdinalIgnoreCase)?430:205)),ImGuiCond.FirstUseEver);
        if(ImGui.Begin(e.Type+"##devfxwindow"+index,ref open))
        {
            ImGui.PushItemWidth(DevParamControlWidth());
            if(TryGetEffectTooltip(e.Type,out string effectTip)&&!string.IsNullOrWhiteSpace(effectTip)){ImGui.TextWrapped(effectTip);RexImGui.Separator();}
            bool rippleSettings=IsRippleSettingsUiType(e.Type);
            if(e.Type.Equals("SunBlock",StringComparison.OrdinalIgnoreCase))
            {
                ImGui.TextDisabled("Presence effect (vanilla): enabled while this entry exists. Delete/toggle it to disable.");
            }
            else if(rippleSettings)
            {
                // RippleEffectPanel replaces the ordinary RoomEffect amount slider entirely. The
                // source constructor creates this effect at amount 0 and exposes only its custom data.
                ImGui.TextDisabled("Watcher RippleEffectPanel: RoomEffect Amount is fixed at its authored value (normally 0); no Amount slider in vanilla.");
            }
            else if(e.Type.Equals("WindDirection",StringComparison.OrdinalIgnoreCase))
            {
                // Room.UpdateWindDirection: DegToVec(effect.GetAmount(0) * 360) * (strength * 200).
                if(DevWindAngleGizmo(ref e.Amount))changed=true;
            }
            else if(DevUnitPercent(EffectSliderName(e.Type,0),ref e.Amount))changed=true;
            if(rippleSettings)
            {
                string tl=e.RippleDestTimeline??"";if(RexImGui.InputText("Destination timeline",ref tl,128))
                {
                    e.RippleDestTimeline=string.IsNullOrWhiteSpace(tl)?null:tl;
                    // RippleEffectPanel timeline selection invalidates region and invokes destRoom=null,
                    // whose setter resets all source screens to unmapped 0.
                    e.RippleDestRegion=null;e.RippleDestRoom=null;ResetRippleSettingsScreenMap(e,null);changed=true;
                }
                string rg=e.RippleDestRegion??"";if(RexImGui.InputText("Destination region",ref rg,128))
                {
                    e.RippleDestRegion=string.IsNullOrWhiteSpace(rg)?null:rg;
                    // Region selection always clears the previously selected destination room.
                    e.RippleDestRoom=null;ResetRippleSettingsScreenMap(e,null);changed=true;
                }
                string rm=e.RippleDestRoom??"";if(RexImGui.InputText("Destination room",ref rm,256))
                {
                    e.RippleDestRoom=string.IsNullOrWhiteSpace(rm)?null:rm;
                    // Literal RippleEffectSettings.destRoom setter semantics: CountScreens(destRoom)
                    // then screenMap[i] = i < rippleScreens ? i+1 : 0.
                    ResetRippleSettingsScreenMap(e,e.RippleDestRoom);changed=true;
                }
                float ta=e.RippleTrailAmount;if(RexImGui.SliderFloat("Trail Amount",ref ta,0f,1f,"%.3f")){e.RippleTrailAmount=ta;changed=true;}
                int pal=e.RipplePalette;if(RexImGui.InputInt("Ripple palette",ref pal)){e.RipplePalette=Math.Max(0,pal);changed=true;}
                float pa=e.RipplePaletteAmount;if(RexImGui.SliderFloat("Palette Amount",ref pa,0f,1f,"%.3f")){e.RipplePaletteAmount=pa;changed=true;}
                string map=e.RippleScreenMap==null?"":string.Join(".",e.RippleScreenMap);if(RexImGui.InputText("Screen map",ref map,256))
                {
                    int rippleScreens=string.IsNullOrWhiteSpace(e.RippleDestRoom)?0:RippleSettingsCountScreens(e.RippleDestRoom);
                    e.RippleScreenMap=map.Split('.',StringSplitOptions.RemoveEmptyEntries).Select(x=>int.TryParse(x,out int v)?Math.Clamp(v,0,rippleScreens):0).ToArray();changed=true;
                }
                int dstScreens=string.IsNullOrWhiteSpace(e.RippleDestRoom)?0:RippleSettingsCountScreens(e.RippleDestRoom);
                ImGui.TextDisabled($"screenMap: 0 = unmapped; 1..{dstScreens} = destination screen. destRoom changes reset mapping exactly like Watcher.RippleEffectSettings.");
            }
            if(e.Type.Equals("SuperStructureProjector",StringComparison.OrdinalIgnoreCase) && devTools.Room.Clouds>=0.999f)
            {
                ImGui.TextWrapped("SuperStructureProjector is evaluated through LevelColor + the Shadows GrabPass. It shares the encoded lit-level surface family with LightBurn, but LightBurn is not required and no longer consumes the projector mask in Preview.");
            }
            if((e.Type.Equals("FairyParticles",StringComparison.OrdinalIgnoreCase)||e.Type.Equals("SkyDandelions",StringComparison.OrdinalIgnoreCase))&&e.Amount<=0.000001f)
                ImGui.TextDisabled("Vanilla Amount 0 = no flying particles (raise Amount above 0).");
            int extra=EffectExtraCount(e.Type);
            if(e.ExtraAmounts==null||e.ExtraAmounts.Length!=extra)
            {
                var old=e.ExtraAmounts??Array.Empty<float>();Array.Resize(ref e.ExtraAmounts,extra);
                for(int j=old.Length;j<extra;j++)e.ExtraAmounts[j]=EffectDefault(e.Type,j+1);
            }
            for(int j=0;j<extra;j++)if(DevUnitPercent(EffectSliderName(e.Type,j+1),ref e.ExtraAmounts[j]))changed=true;
            if(RexImGui.InputFloat2("Panel position",ref e.PanelPos))changed=true;
            if(RexImGui.Button("Delete")){devTools.Effects.RemoveAt(index);open=false;changed=true;}
            ImGui.PopItemWidth();
        }
        ImGui.End();e.Open=open;if(changed)devTools.Touch();
    }

    private static void ToggleDevEffect(string type)
    {
        int ix=devTools.Effects.FindIndex(e=>e.Type.Equals(type,StringComparison.OrdinalIgnoreCase));
        if(ix>=0){devTools.Effects.RemoveAt(ix);devTools.Status="Removed effect: "+type;devTools.Touch();return;}
        if(!EnsureDevDependency(type,true))return;
        int extra=EffectExtraCount(type);var e=new IntegratedDevToolsState.EffectInstance{Type=type,Amount=EffectDefault(type,0),ExtraAmounts=new float[extra]};
        for(int i=0;i<extra;i++)e.ExtraAmounts[i]=EffectDefault(type,i+1);
        if(IsRippleSettingsUiType(type))
        {
            // RoomSettingsPage constructs RippleEffectSettings(type, 0, currentRoomName): screens is
            // CountScreens(current room), screenMap is that exact length and starts entirely at 0.
            e.Amount=0f;e.RipplePalette=0;e.RipplePaletteAmount=0f;
            e.RippleScreenMap=new int[Math.Max(0,core?.Document?.Cameras?.Count??0)];
        }
        devTools.Effects.Add(e);devTools.Status="Added effect: "+type;devTools.Touch();
    }

    private static void DrawDecorationObjectTooltip(string group,string type)
    {
        if(!ImGui.IsItemHovered())return;
        if(!VanillaDevToolsCatalog.DecorationObjectTooltips.TryGetValue(type,out string tip) || string.IsNullOrWhiteSpace(tip))return;
        RexImGui.BeginTooltip();
        foreach(string line in tip.Split('\n'))
        {
            bool semantic=line.StartsWith("Needs Effect:",StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Can edit Effect:",StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Overrides Effect:",StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Affected by Effect:",StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Optional Effect:",StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Needs at least",StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Needs water",StringComparison.OrdinalIgnoreCase);
            if(semantic)ImGui.Text(line);
            else ImGui.TextDisabled(line);
        }
        ImGui.EndTooltip();
    }

    private static void DrawCorruptionDependencyTooltip(string type)
    {
        if(!ImGui.IsItemHovered())return;
        bool needsHost=type.Equals("CorruptionTube",StringComparison.OrdinalIgnoreCase)
            || type.Equals("StuckDaddy",StringComparison.OrdinalIgnoreCase)
            || type.Equals("RotFlyPaper",StringComparison.OrdinalIgnoreCase);
        if(!needsHost)return;
        RexImGui.BeginTooltip();
        ImGui.Text("Corruption dependency");
        RexImGui.Separator();
        ImGui.TextWrapped("Needs at least one Corruption or PassiveCorruption object in the room.");
        ImGui.EndTooltip();
    }

    private static void DrawCreatureObjectTooltip(string group,string type)
    {
        if(!string.Equals(group,"Creatures",StringComparison.OrdinalIgnoreCase) || !ImGui.IsItemHovered())return;
        if(!VanillaCreaturePlacedObjectPreview.IsCreaturePlacedObject(type))return;
        // 0.3.147: requested behavior is a VISUAL image hover, not an informational tooltip.
        // Primary preview uses the user-supplied creature PNG pack verbatim.
        // The old live renderer remains only as a missing-asset fallback.
        RexImGui.BeginTooltip();
        Vector2 size=new Vector2(320,220);
        Vector2 p0=ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        ImDrawListPtr dl=ImGui.GetWindowDrawList();
        Vector2 p1=p0+size;
        dl.AddRectFilled(p0,p1,0xE61A1A1Eu,5f);
        dl.AddRect(p0,p1,0x553C3C48,5f,ImDrawFlags.None,1f);
        dl.PushClipRect(p0+new Vector2(3,3),p1-new Vector2(3,3),true);
        DrawCreatureHoverPreviewVisual(dl,type,p0,size);
        dl.PopClipRect();
        ImGui.EndTooltip();
    }

    private enum DevDependencyKind { None, Effect, Object }
    private readonly record struct DevDependency(DevDependencyKind Kind,string Name);
    private static DevDependency RequiredDependencyFor(string type,bool targetIsEffect)
    {
        if(string.IsNullOrWhiteSpace(type))return default;
        if(targetIsEffect)
        {
            if(type.Equals("ProjectedScanLines",StringComparison.OrdinalIgnoreCase)||type.Equals("SuperStructureProjector",StringComparison.OrdinalIgnoreCase))return new(DevDependencyKind.Effect,"SunBlock");
            if(type.Equals("CorruptionSpores",StringComparison.OrdinalIgnoreCase)||type.Equals("ZeroGSpecks",StringComparison.OrdinalIgnoreCase))return new(DevDependencyKind.Effect,"ZeroG");
            return default;
        }
        if(type.Equals("SpotLight",StringComparison.OrdinalIgnoreCase)||type.Equals("ProjectedStars",StringComparison.OrdinalIgnoreCase))return new(DevDependencyKind.Effect,"SunBlock");
        if(type.Equals("DandelionPatch",StringComparison.OrdinalIgnoreCase))return new(DevDependencyKind.Effect,"SkyDandelions");
        if(type.Equals("FairyParticleSettings",StringComparison.OrdinalIgnoreCase))return new(DevDependencyKind.Effect,"FairyParticles");
        if(type.Equals("DayNightSettings",StringComparison.OrdinalIgnoreCase))return new(DevDependencyKind.Effect,"DayNight");
        if(type.Equals("SKLightningRod",StringComparison.OrdinalIgnoreCase))return new(DevDependencyKind.Effect,"SKLightning");
        if(type.Equals("MSArteryPush",StringComparison.OrdinalIgnoreCase))return new(DevDependencyKind.Effect,"ZeroG");
        if(type.Equals("CorruptionTube",StringComparison.OrdinalIgnoreCase)||type.Equals("StuckDaddy",StringComparison.OrdinalIgnoreCase)||type.Equals("RotFlyPaper",StringComparison.OrdinalIgnoreCase))return new(DevDependencyKind.Object,"Corruption");
        return default;
    }
    private static bool HasDevDependency(DevDependency dep)
    {
        if(dep.Kind==DevDependencyKind.None)return true;
        if(dep.Kind==DevDependencyKind.Effect)return devTools.Effects.Any(e=>e.Type.Equals(dep.Name,StringComparison.OrdinalIgnoreCase) && (dep.Name.Equals("SunBlock",StringComparison.OrdinalIgnoreCase)||e.Amount>0.000001f));
        if(dep.Kind==DevDependencyKind.Object)
        {
            if(dep.Name.Equals("Corruption",StringComparison.OrdinalIgnoreCase))return devTools.Objects.Any(o=>o.Type.Equals("Corruption",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("PassiveCorruption",StringComparison.OrdinalIgnoreCase));
            return devTools.Objects.Any(o=>o.Type.Equals(dep.Name,StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }
    private static void AddDevEffectDirect(string type,bool activateDependency=false)
    {
        var existing=devTools.Effects.FirstOrDefault(e=>e.Type.Equals(type,StringComparison.OrdinalIgnoreCase));
        if(existing!=null)
        {
            if(activateDependency&&!type.Equals("SunBlock",StringComparison.OrdinalIgnoreCase)&&existing.Amount<=0.000001f){existing.Amount=Math.Max(1f,EffectDefault(type,0));devTools.Touch();}
            return;
        }
        int extra=EffectExtraCount(type);float amount=EffectDefault(type,0);
        if(activateDependency&&!type.Equals("SunBlock",StringComparison.OrdinalIgnoreCase)&&amount<=0.000001f)amount=1f;
        var e=new IntegratedDevToolsState.EffectInstance{Type=type,Amount=amount,ExtraAmounts=new float[extra]};for(int i=0;i<extra;i++)e.ExtraAmounts[i]=EffectDefault(type,i+1);devTools.Effects.Add(e);devTools.Touch();
    }
    private static IntegratedDevToolsState.ObjectInstance AddDevObjectDirect(string type,Vector2 position,bool select)
    {
        var obj=new IntegratedDevToolsState.ObjectInstance{Type=type,Pos=position};devTools.InitializeNewObject(obj);devTools.Objects.Add(obj);AssignNewDevObjectLayer(obj);devTools.Touch();
        if(select){devSelectedObject=devTools.Objects.Count-1;devFocusObjectWindow=-1;obj.Open=false;}
        return obj;
    }
    private static bool EnsureDevDependency(string type,bool targetIsEffect)
    {
        DevDependency dep=RequiredDependencyFor(type,targetIsEffect);if(dep.Kind==DevDependencyKind.None||HasDevDependency(dep))return true;
        bool force=KeybindDown(prefs.KeyForcePlacement);
        if(force)
        {
            if(dep.Kind==DevDependencyKind.Effect)AddDevEffectDirect(dep.Name,true);
            else if(dep.Kind==DevDependencyKind.Object)AddDevObjectDirect(dep.Name,DevViewportCenterWorld(),false);
            devTools.Status=$"Added required {dep.Kind.ToString().ToLowerInvariant()}: {dep.Name}";return true;
        }
        devDependencyPopupRequested=true;return false;
    }
    private static void DrawRequiredDependencyPopup()
    {
        if(devDependencyPopupRequested){ImGui.OpenPopup("##required_effect_object_not_found");devDependencyPopupRequested=false;}
        if(RexImGui.BeginPopup("##required_effect_object_not_found")){ImGui.TextUnformatted("Required effect/object not found");ImGui.EndPopup();}
    }
    private static bool TryAddDevObjectFromCatalog(string type)
    {
        if(!EnsureDevDependency(type,false))return false;
        var obj=AddDevObjectDirect(type,DevViewportCenterWorld(),true);
        Log($"DEVOBJ ADD type={type} index={devSelectedObject} fields={VanillaObjectPanelManifest.GetFields(type).Length} data={obj.DataClass} rep={obj.Representation}");devTools.Status="Added object: "+type+" at preview center";return true;
    }

    private static void DrawDevObjects()
    {
        // List hover is visual-only and lasts for this frame. It must never become selection/isolation state.
        devHoveredPlacedObjectList=null;
        // Objects is a first-class DevTools category. Keep its catalog literally in the Props
        // selector shape: group list at left, objects from that group at right.
        ImGui.SetNextItemWidth(-1);RexImGui.InputText("##devobjsearch",ref devTools.Search,128);
        ImGui.Columns(2,"##dev_object_catalog_columns",true);
        foreach(var kv in VanillaDevToolsCatalog.Objects)
        {
            bool selected=string.Equals(kv.Key,devTools.ObjectGroup,StringComparison.OrdinalIgnoreCase);
            if(RexImGui.Selectable(kv.Key+"##devobjgroup_"+kv.Key,selected))devTools.ObjectGroup=kv.Key;
        }
        ImGui.NextColumn();
        if(!string.IsNullOrWhiteSpace(devTools.Search))
        {
            foreach(var group in VanillaDevToolsCatalog.Objects)
            foreach(string n in group.Value)
            {
                if(!DevEchoPaletteVisible(n))continue;
                if(!n.Contains(devTools.Search,StringComparison.OrdinalIgnoreCase))continue;
                ImGui.PushStyleColor(ImGuiCol.Text,DevCatalogColor(group.Key,n,true));bool devObjChosen=RexImGui.Selectable(n+"  ["+group.Key+"]##devobjsearch_"+group.Key+"_"+n);ImGui.PopStyleColor();
                if(devObjChosen){devTools.ObjectGroup=group.Key;TryAddDevObjectFromCatalog(n);}
                DrawCorruptionDependencyTooltip(n);
                DrawDecorationObjectTooltip(group.Key,n);
                DrawCreatureObjectTooltip(group.Key,n);
            }
        }
        else
        {
            string g=devTools.ObjectGroup;
            if(VanillaDevToolsCatalog.Objects.TryGetValue(g,out var list))
            foreach(string n in list)
            {
                if(!DevEchoPaletteVisible(n))continue;
                ImGui.PushStyleColor(ImGuiCol.Text,DevCatalogColor(g,n,true));bool devObjChosen=RexImGui.Selectable(n+"##devobjitem_"+n);ImGui.PopStyleColor();
                if(devObjChosen)TryAddDevObjectFromCatalog(n);
                DrawCorruptionDependencyTooltip(n);
                DrawDecorationObjectTooltip(g,n);
                DrawCreatureObjectTooltip(g,n);
            }
        }
        ImGui.Columns(1);
        RexImGui.Separator();ImGui.TextDisabled("PLACED OBJECTS");
        for(int i=0;i<devTools.Objects.Count;i++)
        {
            var o=devTools.Objects[i];
            if(!DevObjectInCurrentLayer(o))continue;
            bool selected=i==devSelectedObject;
            ImGui.PushStyleColor(ImGuiCol.Text,DevCatalogColor("placed",o.Type,true));bool placedChosen=RexImGui.Selectable(o.Type+"##placedobj"+i,selected);ImGui.PopStyleColor();
            if(ImGui.IsItemHovered())devHoveredPlacedObjectList=o;
            if(placedChosen)
            {
                devSelectedObject=i;o.Open=true;devFocusObjectWindow=i;Log($"DEVOBJ SELECT list index={i} type={o.Type} fields={VanillaObjectPanelManifest.GetFields(o.Type).Length}");
            }
            DrawCorruptionDependencyTooltip(o.Type);
            DrawDecorationObjectTooltip("placed",o.Type);
            if(VanillaCreaturePlacedObjectPreview.IsCreaturePlacedObject(o.Type))DrawCreatureObjectTooltip("Creatures",o.Type);
        }
        DrawRequiredDependencyPopup();
    }

    private static void DrawDeferredDevObjectWindows()
    {
        if(core?.CurrentMode!=EditMode.DevTools || devTools.Page!=1)return;
        // Iterate over a snapshot of indices because Delete can mutate the list.
        for(int i=0;i<devTools.Objects.Count;)
        {
            int before=devTools.Objects.Count;
            if(DevObjectInCurrentLayer(devTools.Objects[i]))DrawObjectWindow(devTools.Objects[i],i);
            if(devTools.Objects.Count<before)continue;
            i++;
        }
    }

    private static void DrawObjectWindow(IntegratedDevToolsState.ObjectInstance o,int index)
    {
        if(!o.Open)return;
        bool open=o.Open;
        ImGui.SetNextWindowSize(new Vector2(390,290),ImGuiCond.FirstUseEver);
        if(devFocusObjectWindow==index)
        {
            Vector2 mp=ImGui.GetMousePos();
            ImGuiViewportPtr vp=ImGui.GetMainViewport();
            Vector2 sz=new Vector2(390,290);
            Vector2 pos=mp+new Vector2(18,18);
            pos.X=Math.Clamp(pos.X,vp.WorkPos.X+8,Math.Max(vp.WorkPos.X+8,vp.WorkPos.X+vp.WorkSize.X-sz.X-8));
            pos.Y=Math.Clamp(pos.Y,vp.WorkPos.Y+8,Math.Max(vp.WorkPos.Y+8,vp.WorkPos.Y+vp.WorkSize.Y-sz.Y-8));
            ImGui.SetNextWindowPos(pos,ImGuiCond.Always);
            ImGui.SetNextWindowFocus();
            Log($"DEVOBJ WINDOW focus index={index} type={o.Type} pos={pos.X:0},{pos.Y:0} fields={VanillaObjectPanelManifest.GetFields(o.Type).Length} rawLen={(o.RawData??"").Length}");
            devFocusObjectWindow=-1;
        }
        if(ImGui.Begin(o.Type+" Parameters##devobjwindow"+index,ref open))
        {
            ImGui.PushItemWidth(DevParamControlWidth());
            // EEGhostSpot configures the region echo inline (the echo room is the room being edited).
            if(o.Type.Equals("EEGhostSpot",StringComparison.OrdinalIgnoreCase))
            {
                if(EchoRegionKitEnabled())DevDrawEchoSettings(DevEchoCurrentRoomName());
                else ImGui.TextDisabled("EEGhostSpot requires RegionKit.");
            }
            else
            {
                // Match the vanilla mini control panel: only panel controls live here. Position, radius,
                // handles and panelPos are edited by their viewport gizmos and RawData stays internal.
                bool changed=devTools.DrawObjectParameters(o);
                if(changed)devTools.CommitObjectData(o);
            }
            RexImGui.Separator();
            if(RexImGui.Button("Delete")){if(ReferenceEquals(devIsolatedObject,o)){devIsolatedObject=null;RainWorldPlacedObjectRuntimeRenderer.PreviewIsolatedObject=null;}if(ReferenceEquals(devGhostObject,o)){devGhostObject=null;devGhostSnapshot=null;devGhostActive=false;}devObjectLayers.Remove(o);devTools.Objects.RemoveAt(index);devTools.Touch();if(devSelectedObject==index)devSelectedObject=-1;else if(devSelectedObject>index)devSelectedObject--;open=false;}
            ImGui.PopItemWidth();
        }
        ImGui.End();o.Open=open;
    }

    private static bool CreatureMatchesEditGroup(RainWorldCreatureTemplateInfo t,string group)
    {
        if(t==null)return false;
        if(group=="All")return true;
        bool template=t.Family.Equals("Template",StringComparison.OrdinalIgnoreCase)||t.Type.EndsWith("Template",StringComparison.OrdinalIgnoreCase);
        if(group=="Templates / Debug")return template;
        if(template)return false;
        if(group=="Players & NPCs")return CreaturePlayersNpc.Contains(t.Type);
        if(group=="Lizards")return t.Family.Equals("Lizard",StringComparison.OrdinalIgnoreCase)&&!t.Type.Equals("LizardTemplate",StringComparison.OrdinalIgnoreCase);
        if(group=="Aquatic")return CreatureAquatic.Contains(t.Type);
        if(group=="Flying")return CreatureFlying.Contains(t.Type);
        if(group=="Large / Giants")return CreatureLarge.Contains(t.Type);
        if(group=="Small / Critters")return CreatureSmall.Contains(t.Type);
        if(group=="Harmless / Passive")return CreaturePassive.Contains(t.Type);
        if(group=="Predators / Hostile")return t.DangerousToPlayer>0f||t.DefaultRelationship.Kind==CreatureRelationshipKind.Eats||t.DefaultRelationship.Kind==CreatureRelationshipKind.Attacks;
        if(group=="Scavengers")return t.Family.Equals("Scavenger",StringComparison.OrdinalIgnoreCase);
        if(group=="Arthropods")return t.Family is "Spider" or "BigSpider" or "Centipede" or "EggBug" or "DropBug" or "Stowaway" or "DrillCrab" or "TowerCrab" or "Barnacle" or "Millipede" or "RippleSpider";
        if(group=="Mimics / Stationary")return CreatureStationary.Contains(t.Type);
        if(group=="Watcher")return t.Pack.Equals("Watcher",StringComparison.OrdinalIgnoreCase);
        return true;
    }

    private static IEnumerable<RainWorldCreatureTemplateInfo> CreatureModeFilteredCatalog()
    {
        string q=(creatureModeSearch??"").Trim();
        foreach(var t in RainWorldCreatureCatalog.All)
        {
            if(!creatureModePack.Equals("All",StringComparison.OrdinalIgnoreCase)&&!t.Pack.Equals(creatureModePack,StringComparison.OrdinalIgnoreCase))continue;
            if(!CreatureMatchesEditGroup(t,creatureModeGroup))continue;
            if(q.Length>0&&t.Type.IndexOf(q,StringComparison.OrdinalIgnoreCase)<0&&t.DisplayName.IndexOf(q,StringComparison.OrdinalIgnoreCase)<0&&t.Family.IndexOf(q,StringComparison.OrdinalIgnoreCase)<0)continue;
            yield return t;
        }
    }

    private static RainWorldCreatureInstance HitCreatureAtScreen(Vector2 mouse,Vector2 canvasMin,float maxDistance=18f)
    {
        float best=maxDistance;RainWorldCreatureInstance hit=null;
        void Test(RainWorldCreatureInstance c,Vector2 world,float extra=0f)
        {
            float d=Vector2.Distance(mouse,DevWorldToScreen(world,canvasMin))-extra;
            if(d<best){best=d;hit=c;}
        }
        foreach(var c in creatureRuntime.Creatures)
        {
            Test(c,c.Center);
            foreach(var ch in c.Chunks)Test(c,ch.Pos,Math.Clamp(ch.Rad*.5f,2f,12f));
            foreach(var part in c.Parts)foreach(var p in part.Points)Test(c,p,3f);
            if(c.Vulture!=null)
            {
                foreach(var wing in c.Vulture.Wings)foreach(var p in wing.Pos)Test(c,p,5f);
                foreach(var p in c.Vulture.Neck)Test(c,p,4f);
                for(int w=0;w<2;w++)foreach(var f in c.Vulture.Feathers[w])Test(c,f.Pos,4f);
            }
        }
        return hit;
    }

    private static void HandleCreatureModeLeftClick(Vector2 mouse,Vector2 canvasMin)
    {
        if(core?.Document==null)return;
        var hit=HitCreatureAtScreen(mouse,canvasMin);
        if(hit!=null){creatureRuntime.SelectedId=hit.Id;creatureRuntime.Status=$"Selected {hit.Template.Type} #{hit.Id}";return;}
        if(string.IsNullOrWhiteSpace(creatureModeSelectedType))return;
        creatureRuntime.Spawn(creatureModeSelectedType,DevScreenToWorld(mouse,canvasMin));
    }

    private static void DrawCreatureSpawnGhost(ImDrawListPtr dl,Vector2 canvasMin)
    {
        if(core?.CurrentMode!=EditMode.Creatures||string.IsNullOrWhiteSpace(creatureModeSelectedType))return;
        Vector2 mouse=ImGui.GetIO().MousePos;
        uint col=ImGui.ColorConvertFloat4ToU32(new Vector4(.55f,.88f,1f,.9f));
        dl.AddCircle(mouse,8f,col,20,1.5f);dl.AddLine(mouse-new Vector2(12,0),mouse+new Vector2(12,0),col,1.2f);dl.AddLine(mouse-new Vector2(0,12),mouse+new Vector2(0,12),col,1.2f);
        dl.AddText(mouse+new Vector2(14,10),col,"Spawn "+creatureModeSelectedType);
    }

    private static void DrawCreaturesEditInspector()
    {
        ImGui.Text("Creatures");RexImGui.Separator();
        ImGui.TextWrapped("Live Rain World creature runtime. LEFT CLICK empty space to spawn; RIGHT CLICK empty space deselects; MIDDLE CLICK a creature deletes it.");
        ImGui.TextDisabled($"CreatureTemplate.Type: {RainWorldCreatureCatalog.All.Length}   Runtime: 40 Hz");
        bool paused=creatureRuntime.Paused;if(RexImGui.Checkbox("Pause runtime",ref paused))creatureRuntime.Paused=paused;
        bool chunks=creatureRuntime.ShowChunks;if(RexImGui.Checkbox("BodyChunks",ref chunks))creatureRuntime.ShowChunks=chunks;
        ImGui.SameLine();bool cons=creatureRuntime.ShowConnections;if(RexImGui.Checkbox("Connections",ref cons))creatureRuntime.ShowConnections=cons;
        bool paths=creatureRuntime.ShowPaths;if(RexImGui.Checkbox("Paths",ref paths))creatureRuntime.ShowPaths=paths;
        ImGui.SameLine();bool rels=creatureRuntime.ShowRelationships;if(RexImGui.Checkbox("Relationships",ref rels))creatureRuntime.ShowRelationships=rels;
        RexImGui.Separator();
        ImGui.TextDisabled("GROUP");ImGui.SetNextItemWidth(-1);
        if(RexImGui.BeginCombo("##creaturemodegroup",creatureModeGroup))
        {
            foreach(string g in CreatureModeGroups){bool sel=g==creatureModeGroup;if(RexImGui.Selectable(g,sel))creatureModeGroup=g;if(sel)ImGui.SetItemDefaultFocus();}ImGui.EndCombo();
        }
        ImGui.TextDisabled("PACK");ImGui.SetNextItemWidth(-1);
        if(RexImGui.BeginCombo("##creaturemodepack",creatureModePack))
        {
            foreach(string pack in new[]{"All","Vanilla","DLCShared","MSC","Watcher"}){bool sel=pack==creatureModePack;if(RexImGui.Selectable(pack,sel))creatureModePack=pack;if(sel)ImGui.SetItemDefaultFocus();}ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(-1);RexImGui.InputTextWithHint("##creaturemodesearch","Search creatures...",ref creatureModeSearch,128);
        var filtered=CreatureModeFilteredCatalog().OrderBy(t=>t.DisplayName,StringComparer.OrdinalIgnoreCase).ToArray();
        ImGui.TextDisabled($"CREATURES - {filtered.Length} shown / {RainWorldCreatureCatalog.All.Length} total");
        RexImGui.BeginChild("##creaturemodecatalog",new Vector2(0,280),true);
        foreach(var t in filtered)
        {
            bool sel=t.Type.Equals(creatureModeSelectedType,StringComparison.OrdinalIgnoreCase);
            if(RexImGui.Selectable($"{t.DisplayName}##creaturemode_{t.Type}",sel))creatureModeSelectedType=t.Type;
            if(ImGui.IsItemHovered())
            {
                RexImGui.BeginTooltip();ImGui.Text(t.Type);ImGui.TextDisabled($"Pack: {t.Pack}   Family: {t.Family}");
                ImGui.TextDisabled($"Body size: {t.BodySize:0.###}   Water: {t.WaterRelationship}");
                ImGui.TextDisabled($"AI: {t.AI}   AI map: {t.RequireAImap}   Fly: {t.CanFly}   Swim: {t.CanSwim}");ImGui.EndTooltip();
            }
        }
        ImGui.EndChild();
        var chosen=RainWorldCreatureCatalog.Get(creatureModeSelectedType);
        if(chosen!=null)
        {
            ImGui.Text($"Selected to spawn: {chosen.DisplayName}");
            ImGui.TextDisabled($"{chosen.Type} | {chosen.Pack} | {chosen.Family}");
            ImGui.TextWrapped("LEFT CLICK empty Preview space = spawn. LEFT CLICK creature = select. RIGHT CLICK empty space = deselect. MIDDLE CLICK creature = delete.");
        }
        RexImGui.Separator();ImGui.TextDisabled($"ACTIVE RUNTIME - {creatureRuntime.Creatures.Count}");
        if(RexImGui.Button("Clear runtime creatures"))creatureRuntime.Reset(core.Document);
        var selected=creatureRuntime.Selected;if(selected!=null){ImGui.SameLine();if(RexImGui.Button("Delete selected"))creatureRuntime.RemoveSelected();}
        RexImGui.BeginChild("##creaturemodeactive",new Vector2(0,130),true);
        foreach(var c in creatureRuntime.Creatures)
        {
            bool sel=c.Id==creatureRuntime.SelectedId;
            if(RexImGui.Selectable($"#{c.Id} {c.Template.DisplayName} - {c.Behavior}##cmactive{c.Id}",sel))creatureRuntime.SelectedId=c.Id;
        }
        ImGui.EndChild();
        selected=creatureRuntime.Selected;
        if(selected?.Vulture!=null)
        {
            var v=selected.Vulture;RexImGui.Separator();ImGui.TextDisabled("VULTURE RUNTIME");
            ImGui.Text($"Behavior: {v.Behavior}   TimeInRoom: {v.TimeInRoom}");
            ImGui.TextDisabled($"Mask: {v.Mask}   Tusk charge: {v.TuskCharge:0.000}   Snap: {v.SnapFrames}   Stuck: {v.StuckCounter}/200");
            ImGui.TextDisabled($"Wing flap: {v.WingFlap:0.000}   Head graphic: {v.HeadGraphic}   Feathers/wing: {v.FeathersPerWing}");
        }
        ImGui.TextWrapped(creatureRuntime.Status);
    }

    private static void DrawDevCreatures()
    {
        ImGui.TextWrapped("Rain World creature runtime: CreatureTemplate/StaticWorld relationships, realized-class body topology, BodyChunk constraints, terrain/water physics and room pathfinding run at the gameplay 40 Hz clock.");
        ImGui.TextDisabled($"CreatureTemplate.Type: {RainWorldCreatureCatalog.All.Length}   Relationships: {RainWorldCreatureCatalog.RelationshipCount}");
        bool paused=creatureRuntime.Paused;if(RexImGui.Checkbox("Pause runtime",ref paused))creatureRuntime.Paused=paused;
        ImGui.SameLine();bool paths=creatureRuntime.ShowPaths;if(RexImGui.Checkbox("Paths",ref paths))creatureRuntime.ShowPaths=paths;
        bool chunks=creatureRuntime.ShowChunks;if(RexImGui.Checkbox("BodyChunks",ref chunks))creatureRuntime.ShowChunks=chunks;
        ImGui.SameLine();bool rels=creatureRuntime.ShowRelationships;if(RexImGui.Checkbox("Relationships",ref rels))creatureRuntime.ShowRelationships=rels;
        bool cons=creatureRuntime.ShowConnections;if(RexImGui.Checkbox("Connections",ref cons))creatureRuntime.ShowConnections=cons;
        RexImGui.Separator();
        ImGui.SetNextItemWidth(-1);RexImGui.InputText("##creaturesearch",ref devCreatureSearch,128);
        ImGui.SetNextItemWidth(-1);
        if(RexImGui.BeginCombo("##creaturepack",devCreaturePack))
        {
            foreach(string pack in new[]{"All","Vanilla","DLCShared","MSC","Watcher"})
            { bool sel=devCreaturePack==pack;if(RexImGui.Selectable(pack,sel))devCreaturePack=pack;if(sel)ImGui.SetItemDefaultFocus(); }
            ImGui.EndCombo();
        }
        ImGui.TextDisabled("CREATURE CATALOG - click to spawn at preview center");
        RexImGui.BeginChild("##creaturecatalog",new Vector2(0,190),true);
        foreach(var t in RainWorldCreatureCatalog.Search(devCreatureSearch,devCreaturePack))
        {
            string label=$"{t.DisplayName}  [{t.Pack}]##crt_{t.Type}";
            if(RexImGui.Selectable(label,false))creatureRuntime.Spawn(t.Type,DevViewportCenterWorld());
            if(ImGui.IsItemHovered())
            {
                RexImGui.BeginTooltip();ImGui.Text(t.Type);ImGui.TextDisabled($"Family: {t.Family}   Ancestor: {(string.IsNullOrEmpty(t.Ancestor)?"-":t.Ancestor)}");
                ImGui.TextDisabled($"Body size: {t.BodySize:0.###}   Visual radius: {t.VisualRadius:0.#}");
                ImGui.TextDisabled($"AI: {t.AI}   AI map: {t.RequireAImap}   Fly: {t.CanFly}   Swim: {t.CanSwim}   Water: {t.WaterRelationship}");ImGui.EndTooltip();
            }
        }
        ImGui.EndChild();
        RexImGui.Separator();ImGui.TextDisabled($"ACTIVE CREATURES - {creatureRuntime.Creatures.Count}");
        if(RexImGui.Button("Clear all"))creatureRuntime.Reset(core.Document);
        var selected=creatureRuntime.Selected;
        if(selected!=null){ImGui.SameLine();if(RexImGui.Button("Delete selected"))creatureRuntime.RemoveSelected();}
        RexImGui.BeginChild("##activecreatures",new Vector2(0,125),true);
        foreach(var c in creatureRuntime.Creatures)
        {
            bool sel=c.Id==creatureRuntime.SelectedId;
            if(RexImGui.Selectable($"#{c.Id} {c.Template.DisplayName} - {c.Behavior}##activecrt{c.Id}",sel))creatureRuntime.SelectedId=c.Id;
        }
        ImGui.EndChild();
        selected=creatureRuntime.Selected;
        if(selected!=null)
        {
            RexImGui.Separator();ImGui.Text($"#{selected.Id} {selected.Template.Type}");
            ImGui.TextDisabled($"Realized family: {selected.Template.Family}   Age: {selected.AgeTicks/40f:0.0}s");
            ImGui.Text($"BodyChunks: {selected.Chunks.Count}   Connections: {selected.Connections.Count}   Procedural parts: {selected.Parts.Count}");
            ImGui.Text($"Path nodes: {selected.Path.Count}");
            if(selected.RelationshipTargetId>=0)ImGui.Text($"Relationship -> #{selected.RelationshipTargetId}: {selected.ActiveRelationship}");
            else ImGui.TextDisabled("Relationship target: none");
            ImGui.Text($"Behavior: {selected.Behavior}");
            if(selected.HasDestination)ImGui.TextDisabled($"Destination: {selected.Destination.X:0.#}, {selected.Destination.Y:0.#}{(selected.ManualDestination?" (manual)":"")}");
            ImGui.TextWrapped("Viewport: left-click a creature to select it; right-click sets a manual path destination for the selected creature.");
        }
        RexImGui.Separator();ImGui.TextWrapped(creatureRuntime.Status);
    }

    private static string[] DevAmbientSoundSamples()
    {
        string root=core?.ImGuiGetRainWorldRoot()??string.Empty;
        string shared=SharedRainWorldSoundsRoot();
        string projectRoot=ProjectCurrentRoot();
        string cacheKey=root+"|"+shared+"|"+projectRoot;
        if(devSoundSamplesLoaded&&string.Equals(cacheKey,devSoundCacheRoot,StringComparison.OrdinalIgnoreCase))return devSoundSamples;
        devSoundCacheRoot=cacheKey;devSoundSamplesLoaded=true;devSoundFileByName.Clear();devGameAmbientSoundNames.Clear();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool AmbientExtension(string n)=>n.EndsWith(".wav",StringComparison.OrdinalIgnoreCase)||n.EndsWith(".ogg",StringComparison.OrdinalIgnoreCase);
        string CanonicalStockName(string n)
        {
            string canonical=IntegratedDevToolsState.CanonicalAmbientSampleName(Path.GetFileName(n));
            return IntegratedDevToolsState.IsKnownRainWorldAmbientSample(canonical)?canonical:string.Empty;
        }
        void AddStockBackingDir(string dir,bool prefer)
        {
            try
            {
                if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir))return;
                foreach(string f in Directory.GetFiles(dir,"*",SearchOption.TopDirectoryOnly))
                {
                    string physicalName=Path.GetFileName(f);
                    if(physicalName.EndsWith(".meta",StringComparison.OrdinalIgnoreCase)||!AmbientExtension(physicalName))continue;
                    // Stock Rain World authoring names come from the canonical ambient catalog,
                    // not from the extension/name of the physical preview/backing file.
                    string authoredName=CanonicalStockName(physicalName);
                    if(string.IsNullOrWhiteSpace(authoredName))continue;
                    names.Add(authoredName);devGameAmbientSoundNames.Add(authoredName);
                    if(DevAudioFileSignatureValid(f)&&(prefer||!devSoundFileByName.ContainsKey(authoredName)))devSoundFileByName[authoredName]=f;
                }
            }catch{}
        }
        void AddCustomProjectAmbientDir(string dir,bool prefer)
        {
            try
            {
                if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir))return;
                foreach(string f in Directory.GetFiles(dir,"*",SearchOption.TopDirectoryOnly))
                {
                    string physicalName=Path.GetFileName(f);
                    if(physicalName.EndsWith(".meta",StringComparison.OrdinalIgnoreCase)||!AmbientExtension(physicalName))continue;
                    string authoredName=CanonicalStockName(physicalName);
                    if(string.IsNullOrWhiteSpace(authoredName))authoredName=physicalName;
                    names.Add(authoredName);devGameAmbientSoundNames.Add(authoredName);
                    if(DevAudioFileSignatureValid(f)&&(prefer||!devSoundFileByName.ContainsKey(authoredName)))devSoundFileByName[authoredName]=f;
                }
            }catch{}
        }
        void AddPreviewBackingDir(string dir)
        {
            try
            {
                if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir))return;
                foreach(string f in Directory.GetFiles(dir,"*",SearchOption.TopDirectoryOnly))
                {
                    string physicalName=Path.GetFileName(f);
                    if(!AmbientExtension(physicalName)||!DevAudioFileSignatureValid(f))continue;
                    string authoredName=CanonicalStockName(physicalName);
                    if(string.IsNullOrWhiteSpace(authoredName))continue;
                    names.Add(authoredName);
                    if(!devSoundFileByName.ContainsKey(authoredName))devSoundFileByName[authoredName]=f;
                }
            }catch{}
        }

        string sa=string.IsNullOrWhiteSpace(root)?string.Empty:Path.Combine(root,"RainWorld_Data","StreamingAssets");
        AddStockBackingDir(Path.Combine(sa,"LoadedSoundEffects","Ambient"),true);
        AddStockBackingDir(Path.Combine(sa,"soundeffects","ambient"),true);
        AddStockBackingDir(Path.Combine(root??string.Empty,"Assets","LoadedSoundEffects","Ambient"),true);
        if(!string.IsNullOrWhiteSpace(projectRoot))
        {
            AddCustomProjectAmbientDir(Path.Combine(projectRoot,"soundeffects","ambient"),true);
            AddCustomProjectAmbientDir(Path.Combine(projectRoot,"modify","soundeffects","ambient"),true);
        }
        AddPreviewBackingDir(shared);
        // Final normalization is intentional even though every stock add path already canonicalizes:
        // it prevents a stale/legacy cached physical filename from leaking into CREATE SOUND.
        devSoundSamples=names.Select(x=>IntegratedDevToolsState.CanonicalAmbientSampleName(Path.GetFileName(x)))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
        return devSoundSamples;
    }

    private static bool DevAmbientSoundIsGameResolvable(string sample)
    {
        if(string.IsNullOrWhiteSpace(sample))return false;
        DevAmbientSoundSamples();
        if(IntegratedDevToolsState.IsKnownRainWorldAmbientSample(sample))return true;
        return devGameAmbientSoundNames.Contains(Path.GetFileName(sample));
    }

    private static string DevResolveAmbientSoundPath(string sample)
    {
        if(string.IsNullOrWhiteSpace(sample))return string.Empty;
        DevAmbientSoundSamples();
        if(devSoundFileByName.TryGetValue(Path.GetFileName(sample),out string path)&&File.Exists(path))return path;
        string stem=Path.GetFileNameWithoutExtension(sample);
        if(!string.IsNullOrWhiteSpace(stem))
        {
            foreach(var kv in devSoundFileByName)
                if(Path.GetFileNameWithoutExtension(kv.Key).Equals(stem,StringComparison.OrdinalIgnoreCase)&&File.Exists(kv.Value))return kv.Value;
        }
        if(Path.GetExtension(sample).Length==0)
        {
            foreach(string ext in new[]{".wav",".ogg"})
                if(devSoundFileByName.TryGetValue(Path.GetFileName(sample)+ext,out path)&&File.Exists(path))return path;
        }
        return string.Empty;
    }

    private static void EnsureDevSoundListener()
    {
        if(devSoundListenerInitialized)return;
        devSoundListenerInitialized=true;
        try
        {
            if(core?.Document!=null)devSoundListenerPos=new Vector2(core.Document.Width*10f,core.Document.Height*10f);
            else devSoundListenerPos=new Vector2(683f,384f);
        }catch{devSoundListenerPos=new Vector2(683f,384f);}
    }

    private static void DevCreateOrToggleSound(string sample)
    {
        if(string.IsNullOrWhiteSpace(sample))return;
        // Stock preview aliases must never enter authored state with their local/download extension.
        // Custom mod samples that are not in the canonical Rain World list pass through unchanged.
        sample=IntegratedDevToolsState.CanonicalAmbientSampleName(sample);
        string type=VanillaDevToolsCatalog.SoundTypes[Math.Clamp(devSoundTypeIndex,0,VanillaDevToolsCatalog.SoundTypes.Length-1)];
        if(!type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
        {
            string canonicalSample=IntegratedDevToolsState.CanonicalAmbientSampleName(sample);
            int local=devTools.Sounds.FindIndex(x=>x.Type.Equals(type,StringComparison.OrdinalIgnoreCase)&&IntegratedDevToolsState.CanonicalAmbientSampleName(x.Sample).Equals(canonicalSample,StringComparison.OrdinalIgnoreCase));
            if(local>=0)
            {
                devTools.Sounds.RemoveAt(local);
                if(devSelectedSound==local)devSelectedSound=-1;else if(devSelectedSound>local)devSelectedSound--;
                devTools.Status="Removed "+type+" sound: "+sample;devTools.Touch();return;
            }
        }
        Vector2 pos=new(683,384);try{if(core?.Document!=null)pos=new Vector2(core.Document.Width*10f,core.Document.Height*10f);}catch{}
        float h=50f/MathF.Sqrt(2f);
        devTools.Sounds.Add(new IntegratedDevToolsState.SoundInstance{Type=type,Sample=sample,Pos=pos,PanelPos=new Vector2(80,80),Direction=new Vector2(0,-1),RadHandle=new Vector2(-h,-h),Range=50f,Volume=.5f,Pitch=1f,DopplerFac=0f,Taper=.1f});
        devSelectedSound=devTools.Sounds.Count-1;
        devTools.Status="Added "+type+" sound: "+sample;devTools.Touch();
    }

    private static bool DevSoundDirectionGizmo(ref Vector2 direction)
    {
        if(direction.LengthSquared()<.0001f)direction=new Vector2(0,1);
        float deg=MathF.Atan2(direction.X,direction.Y)*180f/MathF.PI;if(deg<0)deg+=360f;bool changed=false;
        ImGui.TextUnformatted("Direction");Vector2 size=new(68,68);ImGui.InvisibleButton("##sound_direction_gizmo",size);Vector2 c=ImGui.GetItemRectMin()+size*.5f;float r=27;var dl=ImGui.GetWindowDrawList();
        dl.AddCircle(c,r,ImGui.GetColorU32(ImGuiCol.Border),40,1.4f);float a=deg*MathF.PI/180f;Vector2 tip=c+new Vector2(MathF.Sin(a),-MathF.Cos(a))*r;dl.AddLine(c,tip,ImGui.GetColorU32(ImGuiCol.Text),2f);
        if(ImGui.IsItemActive()&&ImGui.IsMouseDown(ImGuiMouseButton.Left)){Vector2 m=ImGui.GetIO().MousePos-c;float nd=MathF.Atan2(m.X,-m.Y);direction=new Vector2(MathF.Sin(nd),MathF.Cos(nd));changed=true;deg=nd*180f/MathF.PI;if(deg<0)deg+=360f;}
        ImGui.SameLine();ImGui.TextUnformatted(((int)MathF.Round(deg)).ToString(System.Globalization.CultureInfo.InvariantCulture)+" deg");return changed;
    }

    private static float DevSoundUnderWaterEffect()
    {
        try
        {
            // VirtualMicrophone.Update() exact listener curve: a 60 px transition centered on
            // Room.FloatWaterLevel(listener), inverted for InvertedWater rooms. Runtime Water is
            // preferred because DetailedWaterLevel includes waves, WaterCutoff and AirPocket.
            if(runtimeAtmosphere.WaterRuntimeActive&&runtimeAtmosphere.Water!=null)
            {
                var water=runtimeAtmosphere.Water;
                float level=water.DetailedWaterLevel(devSoundListenerPos);
                float effect=Math.Clamp((devSoundListenerPos.Y-(level+30f))/((level-30f)-(level+30f)),0f,1f);
                if(water.Inverted)effect=1f-effect;
                return Math.Clamp(effect,0f,1f);
            }

            // SoundPage can also be used without Preview Mode. Fall back to the authored static
            // water plane so the blue listener still gets Rain World's underwater muffling.
            var doc=core?.Document;
            if(doc==null||!doc.HasWater)return 0f;
            float staticLevel=doc.WaterLevel*20f+10f;
            float under=Math.Clamp((devSoundListenerPos.Y-(staticLevel+30f))/((staticLevel-30f)-(staticLevel+30f)),0f,1f);
            bool inverted=doc.WaterLevel<=0&&devTools?.Effects!=null&&devTools.Effects.Any(e=>e!=null&&e.Type.Equals("InvertedWater",StringComparison.OrdinalIgnoreCase));
            if(inverted)under=1f-under;
            return Math.Clamp(under,0f,1f);
        }
        catch{return 0f;}
    }

    private static void DrawDevSound()
    {
        EnsureDevSoundListener();
        bool roomChanged=false;

        float playWidth=Math.Max(100f,ImGui.GetContentRegionAvail().X);
        if(devSoundPreview.IsPlaying)
        {
            if(RexImGui.Button("Stop",new Vector2(playWidth,32)))devSoundPreview.Stop();
        }
        else
        {
            if(RexImGui.Button("Play",new Vector2(playWidth,32)))
            {
                DevAmbientSoundSamples();
                devSoundPreview.Start(devTools.Sounds,DevResolveAmbientSoundPath,devSoundListenerPos,DevSoundUnderWaterEffect());
            }
        }
        ImGui.TextDisabled(devSoundPreview.Status);
        ImGui.TextDisabled("Blue point in the viewport = simulated player/listener. Drag it to hear Spot attenuation/pan, Doppler and underwater low-pass.");

        if(DevUnitPercent("Bkg Drone",ref devTools.Room.BkgDroneVolume))roomChanged=true;
        if(DevUnitPercent("No threat drone vol",ref devTools.Room.BkgDroneNoThreatVolume))roomChanged=true;
        if(roomChanged)devTools.Touch();
        RexImGui.Separator();

        // Vanilla SoundPage has three AddSoundType buttons rather than an enum combo.
        float gap=ImGui.GetStyle().ItemSpacing.X;
        float typeW=Math.Max(68f,(ImGui.GetContentRegionAvail().X-gap*2f)/3f);
        for(int i=0;i<VanillaDevToolsCatalog.SoundTypes.Length;i++)
        {
            if(i>0)ImGui.SameLine();
            bool sel=i==devSoundTypeIndex;
            if(sel)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(0.25882354f,0.27450982f,0.3019608f,1.0f));
            if(RexImGui.Button(VanillaDevToolsCatalog.SoundTypes[i]+"##soundtype"+i,new Vector2(typeW,27)))devSoundTypeIndex=i;
            if(sel)ImGui.PopStyleColor();
        }

        ImGui.Spacing();
        ImGui.TextDisabled("SEARCH SOUNDS");
        float searchGap=ImGui.GetStyle().ItemSpacing.X;
        bool hasSoundSearch=!string.IsNullOrWhiteSpace(devSoundSearch);
        float clearSearchW=hasSoundSearch?62f:0f;
        ImGui.SetNextItemWidth(Math.Max(100f,ImGui.GetContentRegionAvail().X-(hasSoundSearch?clearSearchW+searchGap:0f)));
        if(RexImGui.InputTextWithHint("##soundsearch","Search sounds...",ref devSoundSearch,128))devSoundPage=0;
        if(hasSoundSearch)
        {
            ImGui.SameLine();
            if(RexImGui.Button("Clear##soundsearchclear",new Vector2(clearSearchW,0f))){devSoundSearch=string.Empty;devSoundPage=0;}
        }
        string[] all=DevAmbientSoundSamples()
            .Select(x=>IntegratedDevToolsState.CanonicalAmbientSampleName(Path.GetFileName(x)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var filtered=all.Where(x=>string.IsNullOrWhiteSpace(devSoundSearch)||x.Contains(devSoundSearch,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(!string.IsNullOrWhiteSpace(devSoundSearch))ImGui.TextDisabled($"{filtered.Length} sound{(filtered.Length==1?string.Empty:"s")} found");
        const int perPage=28;
        int pages=Math.Max(1,(filtered.Length+perPage-1)/perPage);
        devSoundPage=Math.Clamp(devSoundPage,0,pages-1);
        if(all.Length==0)
        {
            ImGui.TextDisabled("Ambient assets are missing. Use the editor asset downloader; authored names still serialize.");
        }
        else
        {
            string currentType=VanillaDevToolsCatalog.SoundTypes[Math.Clamp(devSoundTypeIndex,0,2)];
            ImGui.TextDisabled($"CREATE SOUND - {currentType} | page {devSoundPage+1}/{pages}");
            RexImGui.BeginChild("##soundfiles",new Vector2(0,Math.Min(300f,28f*8f)),true);
            int from=devSoundPage*perPage,to=Math.Min(filtered.Length,from+perPage);
            if(filtered.Length==0)
            {
                ImGui.Spacing();
                ImGui.TextDisabled("No sounds match your search.");
            }
            else
            {
                for(int i=from;i<to;i++)
                {
                    string authoredName=IntegratedDevToolsState.CanonicalAmbientSampleName(Path.GetFileName(filtered[i]));
                    if(RexImGui.Selectable(authoredName+"##sndsample"+i))DevCreateOrToggleSound(authoredName);
                }
            }
            ImGui.EndChild();
            if(RexImGui.Button("Previous Page",new Vector2((ImGui.GetContentRegionAvail().X-gap)/2f,0)))devSoundPage=(devSoundPage+pages-1)%pages;
            ImGui.SameLine();if(RexImGui.Button("Next Page",new Vector2(-1,0)))devSoundPage=(devSoundPage+1)%pages;
        }

        RexImGui.Separator();ImGui.TextDisabled($"AUTHORED AMBIENT SOUNDS - {devTools.Sounds.Count}");
        if(devSelectedSound>=devTools.Sounds.Count)devSelectedSound=devTools.Sounds.Count-1;
        RexImGui.BeginChild("##authoredsounds",new Vector2(0,Math.Min(150f,Math.Max(52f,devTools.Sounds.Count*24f+8f))),true);
        for(int i=0;i<devTools.Sounds.Count;i++)
        {
            var snd=devTools.Sounds[i];
            string tag=snd.Type.Equals("Omnidirectional",StringComparison.OrdinalIgnoreCase)?"(O)":
                       snd.Type.Equals("Directional",StringComparison.OrdinalIgnoreCase)?"(D)":"(S)";
            if(RexImGui.Selectable($"{tag} {snd.Sample}##authsnd{i}",i==devSelectedSound))devSelectedSound=i;
        }
        ImGui.EndChild();

        if(devSelectedSound>=0&&devSelectedSound<devTools.Sounds.Count)
        {
            var snd=devTools.Sounds[devSelectedSound];
            bool changed=false;
            RexImGui.Separator();
            ImGui.Text($"{snd.Type}: {snd.Sample}");
            if(!DevAmbientSoundIsGameResolvable(snd.Sample))
            {
                ImGui.PushStyleColor(ImGuiCol.Text,new Vector4(1f,.58f,.20f,1f));
                ImGui.TextWrapped("Not exposed by Rain World's Ambient sound loader. REX may still preview this file, but the game will not play it unless an active mod provides soundeffects/ambient/"+Path.GetFileName(snd.Sample)+".");
                ImGui.PopStyleColor();
            }
            ImGui.PushItemWidth(DevParamControlWidth());
            if(DevSliderText("Volume",ref snd.Volume,0,1,v=>((int)(v*100f)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"%"))changed=true;
            float pitch=snd.Pitch;
            if(DevDragText("Pitch",ref pitch,.01f,.1f,1.9f,v=>((int)(v*100f)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"%")){snd.Pitch=pitch;changed=true;}
            if(snd.Type.Equals("Directional",StringComparison.OrdinalIgnoreCase))
            {
                if(DevSliderText("Doppler",ref snd.DopplerFac,0,1,v=>((int)(v*100f)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"%"))changed=true;
                float deg=MathF.Atan2(snd.Direction.X,snd.Direction.Y)*180f/MathF.PI;if(deg<0f)deg+=360f;
                ImGui.TextDisabled($"Direction: {deg:0.#} deg - drag the large arrow in the viewport.");
            }
            else if(snd.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
            {
                if(DevSliderText("Doppler",ref snd.DopplerFac,0,1,v=>((int)(v*100f)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"%"))changed=true;
                if(DevSliderText("Taper",ref snd.Taper,0,1,v=>((int)(v*100f)).ToString(System.Globalization.CultureInfo.InvariantCulture)+"%"))changed=true;
                float rad=snd.RadHandle.Length();
                float taperRad=rad+(rad*2f+1000f)*snd.Taper;
                float d=Vector2.Distance(snd.Pos,devSoundListenerPos);
                float radial=MathF.Abs(taperRad-rad)<.0001f?(d<=rad?1f:0f):Math.Clamp((d-taperRad)/(rad-taperRad),0f,1f);
                ImGui.TextDisabled($"Radius: {rad:0.0}   Taper radius: {taperRad:0.0}");
                ImGui.TextDisabled($"Listener distance: {d:0.0}   radial gain: {radial*100f:0}%");
                ImGui.TextDisabled("Drag the sound point or radius handle in the viewport.");
            }
            else ImGui.TextDisabled("Omnidirectional has no world-space gizmo.");
            ImGui.PopItemWidth();

            if(changed)devTools.Touch();
            if(RexImGui.Button("Delete selected sound",new Vector2(-1,27)))
            {
                devTools.Sounds.RemoveAt(devSelectedSound);
                devSelectedSound=Math.Min(devSelectedSound,devTools.Sounds.Count-1);
                devTools.Touch();
            }
        }
    }

    private static readonly string[] DevTriggerEventTypes={"MusicEvent","StopMusicEvent","PoleMimicsSubtleReveal","ShowProjectedImageEvent","PickUpObjectInstruction","RoomSpecificTextMessage","BringPlayerGuideToRoom"};
    private static readonly string[] DevTriggerSlugcats={"White","Yellow","Red","Gourmand","Artificer","Rivulet","Spear","Saint","Watcher"};

    private static string DevTriggerEventType(IntegratedDevToolsState.TriggerInstance t)
    {
        if(t==null||!t.Fields.TryGetValue("event",out var raw)||string.IsNullOrWhiteSpace(raw)||raw.Equals("NONE",StringComparison.OrdinalIgnoreCase))return "NONE";
        int k=raw.IndexOf("<eA>",StringComparison.Ordinal);return (k<0?raw:raw[..k]).Trim();
    }

    private static Dictionary<string,string> DevTriggerEventFields(IntegratedDevToolsState.TriggerInstance t)
    {
        var r=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(t==null||!t.Fields.TryGetValue("event",out var raw)||string.IsNullOrWhiteSpace(raw)||raw.Equals("NONE",StringComparison.OrdinalIgnoreCase))return r;
        var chunks=raw.Split(new[]{"<eA>"},StringSplitOptions.None);
        for(int i=1;i<chunks.Length;i++)
        {
            int k=chunks[i].IndexOf("<eB>",StringComparison.Ordinal);if(k<=0)continue;
            r[chunks[i][..k]]=chunks[i][(k+4)..];
        }
        return r;
    }

    private static string DevBuildTriggerEvent(string type,Dictionary<string,string> f)
    {
        if(string.IsNullOrWhiteSpace(type)||type.Equals("NONE",StringComparison.OrdinalIgnoreCase))return "NONE";
        string[] order=type switch
        {
            "MusicEvent"=>new[]{"songName","vol","prio","mxThrt","loop","droneTol","rooms","rest","fadeIn","oneSongPerCycle","stopAtDeath","stopAtGate"},
            "StopMusicEvent"=>new[]{"songName","prio","type","fadeOut"},
            "ShowProjectedImageEvent"=>new[]{"afterEncounter","fromCycle","onlyWhenShowingDirection"},
            _=>Array.Empty<string>()
        };
        string raw=type;
        foreach(string k in order)if(f.TryGetValue(k,out var v))raw+=$"<eA>{k}<eB>{v}";
        foreach(var kv in f)if(!order.Contains(kv.Key,StringComparer.OrdinalIgnoreCase))raw+=$"<eA>{kv.Key}<eB>{kv.Value}";
        return raw;
    }

    private static void DevSetTriggerEvent(IntegratedDevToolsState.TriggerInstance t,string type)
    {
        var f=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(type=="MusicEvent")
        {
            f["songName"]="NO SONG";f["vol"]="0.3";f["prio"]="0.5";f["mxThrt"]="1";f["loop"]="0";f["droneTol"]="0";f["rooms"]="-1";f["rest"]="5";f["fadeIn"]="0";f["oneSongPerCycle"]="0";f["stopAtDeath"]="0";f["stopAtGate"]="0";t.Fields["multiUse"]="0";
        }
        else if(type=="StopMusicEvent")
        {f["songName"]="NO SONG";f["prio"]="1";f["type"]="AllSongs";f["fadeOut"]="200";t.Fields["multiUse"]="1";}
        else if(type=="ShowProjectedImageEvent")
        {f["afterEncounter"]="0";f["fromCycle"]="0";f["onlyWhenShowingDirection"]="0";t.Fields["multiUse"]="1";}
        t.Fields["event"]=DevBuildTriggerEvent(type,f);devTools.Touch();
    }

    private static void DevSetTriggerEventField(IntegratedDevToolsState.TriggerInstance t,string key,string value)
    {
        string type=DevTriggerEventType(t);if(type=="NONE")return;var f=DevTriggerEventFields(t);f[key]=value;t.Fields["event"]=DevBuildTriggerEvent(type,f);devTools.Touch();
    }

    private static float DevTriggerEventFloat(IntegratedDevToolsState.TriggerInstance t,string key,float def)
    {var f=DevTriggerEventFields(t);return f.TryGetValue(key,out var s)&&float.TryParse(s,System.Globalization.NumberStyles.Any,System.Globalization.CultureInfo.InvariantCulture,out var v)?v:def;}
    private static int DevTriggerEventInt(IntegratedDevToolsState.TriggerInstance t,string key,int def)
    {var f=DevTriggerEventFields(t);return f.TryGetValue(key,out var s)&&int.TryParse(s,out var v)?v:def;}
    private static bool DevTriggerEventBool(IntegratedDevToolsState.TriggerInstance t,string key,bool def=false)
    {var f=DevTriggerEventFields(t);return f.TryGetValue(key,out var s)?s=="1"||s.Equals("true",StringComparison.OrdinalIgnoreCase):def;}
    private static string DevTriggerEventString(IntegratedDevToolsState.TriggerInstance t,string key,string def="")
    {var f=DevTriggerEventFields(t);return f.TryGetValue(key,out var s)?s:def;}

    private static IntegratedDevToolsState.TriggerInstance DevNewTrigger(string type)
    {
        var t=new IntegratedDevToolsState.TriggerInstance{Type=type,PanelPos=new Vector2(80,80)};
        t.Fields["event"]="NONE";t.Fields["multiUse"]="0";t.Fields["toCycle"]="-1";t.Fields["fromCycle"]="0";t.Fields["delay"]="0";t.Fields["fireChance"]="1";t.Fields["entrance"]="-1";t.Fields["karma"]="0";t.Fields["slugcats"]="";
        if(type.Equals("Spot",StringComparison.OrdinalIgnoreCase)){t.Pos=DevViewportCenterWorld();t.RadiusHandle=new Vector2(-35.35534f,-35.35534f);t.Radius=50f;}
        return t;
    }

    private static IntegratedDevToolsState.TriggerInstance DevCloneTrigger(IntegratedDevToolsState.TriggerInstance src)
    {
        var t=new IntegratedDevToolsState.TriggerInstance{Type=src.Type,Pos=src.Pos+new Vector2(20,20),PanelPos=src.PanelPos+new Vector2(24,-24),RadiusHandle=src.RadiusHandle,Radius=src.Radius,Open=true,Raw=src.Raw};
        foreach(var kv in src.Fields)t.Fields[kv.Key]=kv.Value;return t;
    }

    private static void DrawDevTriggerEventPicker(IntegratedDevToolsState.TriggerInstance t,int index)
    {
        string type=DevTriggerEventType(t);string label=type=="NONE"?"Add Event":"Event: "+type;
        if(RexImGui.Button(label+"##event_button_"+index,new Vector2(-1,30)))ImGui.OpenPopup("##event_context_"+index);
        if(ImGui.IsItemClicked(ImGuiMouseButton.Right))ImGui.OpenPopup("##event_context_"+index);
        if(ImGui.IsItemHovered())RexImGui.SetTooltip("Left or right click to choose the TriggeredEvent type.");
        if(RexImGui.BeginPopup("##event_context_"+index))
        {
            ImGui.TextDisabled("EVENT");RexImGui.Separator();
            if(RexImGui.MenuItem("None / remove event",null,type=="NONE")){t.Fields["event"]="NONE";devTools.Touch();ImGui.CloseCurrentPopup();}
            RexImGui.Separator();
            foreach(string e in DevTriggerEventTypes)
            {
                if(RexImGui.MenuItem(e,null,type.Equals(e,StringComparison.OrdinalIgnoreCase))){DevSetTriggerEvent(t,e);ImGui.CloseCurrentPopup();}
            }
            ImGui.EndPopup();
        }
    }

    private static void DrawDevTriggerEventPanel(IntegratedDevToolsState.TriggerInstance t)
    {
        string type=DevTriggerEventType(t);if(type=="NONE")return;
        ImGui.Spacing();ImGui.TextDisabled("EVENT SETTINGS");RexImGui.Separator();
        if(type=="MusicEvent")
        {
            string song=DevTriggerEventString(t,"songName","NO SONG");if(RexImGui.InputText("Song",ref song,256))DevSetTriggerEventField(t,"songName",song);
            float vol=DevTriggerEventFloat(t,"vol",.3f);if(RexImGui.SliderFloat("Volume",ref vol,0f,1f,"%.2f",ImGuiSliderFlags.AlwaysClamp))DevSetTriggerEventField(t,"vol",vol.ToString(System.Globalization.CultureInfo.InvariantCulture));
            float pr=DevTriggerEventFloat(t,"prio",.5f);if(RexImGui.SliderFloat("Priority",ref pr,0f,1f,"%.2f",ImGuiSliderFlags.AlwaysClamp))DevSetTriggerEventField(t,"prio",pr.ToString(System.Globalization.CultureInfo.InvariantCulture));
            float th=DevTriggerEventFloat(t,"mxThrt",1f);if(RexImGui.SliderFloat("Fade out at threat",ref th,0f,1f,th>=.9999f?"NA":"%.2f",ImGuiSliderFlags.AlwaysClamp))DevSetTriggerEventField(t,"mxThrt",th.ToString(System.Globalization.CultureInfo.InvariantCulture));
            float drone=DevTriggerEventFloat(t,"droneTol",0f);if(RexImGui.SliderFloat("Drone volume",ref drone,0f,1f,"%.2f",ImGuiSliderFlags.AlwaysClamp))DevSetTriggerEventField(t,"droneTol",drone.ToString(System.Globalization.CultureInfo.InvariantCulture));
            float fadeTicks=DevTriggerEventFloat(t,"fadeIn",0f),fadeSec=fadeTicks/40f;if(RexImGui.SliderFloat("Fade in",ref fadeSec,0f,15f,"%.2fs",ImGuiSliderFlags.AlwaysClamp))DevSetTriggerEventField(t,"fadeIn",(fadeSec*40f).ToString(System.Globalization.CultureInfo.InvariantCulture));
            int rooms=DevTriggerEventInt(t,"rooms",-1);if(RexImGui.SliderInt("Room transitions",ref rooms,-1,40,rooms<0?"NA":"%d",ImGuiSliderFlags.AlwaysClamp))DevSetTriggerEventField(t,"rooms",rooms.ToString(System.Globalization.CultureInfo.InvariantCulture));
            int rest=DevTriggerEventInt(t,"rest",5);if(RexImGui.SliderInt("Rest cycles",ref rest,-1,80,rest<0?"1tm":"%d",ImGuiSliderFlags.AlwaysClamp))DevSetTriggerEventField(t,"rest",rest.ToString(System.Globalization.CultureInfo.InvariantCulture));
            bool loop=DevTriggerEventBool(t,"loop");if(RexImGui.Checkbox("Loop",ref loop))DevSetTriggerEventField(t,"loop",loop?"1":"0");
            bool once=DevTriggerEventBool(t,"oneSongPerCycle");if(RexImGui.Checkbox("One song per cycle",ref once))DevSetTriggerEventField(t,"oneSongPerCycle",once?"1":"0");
            bool death=DevTriggerEventBool(t,"stopAtDeath");if(RexImGui.Checkbox("Stop at death",ref death))DevSetTriggerEventField(t,"stopAtDeath",death?"1":"0");
            ImGui.SameLine();bool gate=DevTriggerEventBool(t,"stopAtGate");if(RexImGui.Checkbox("Stop at gate",ref gate))DevSetTriggerEventField(t,"stopAtGate",gate?"1":"0");
        }
        else if(type=="StopMusicEvent")
        {
            string stopType=DevTriggerEventString(t,"type","AllSongs");string[] opts={"AllSongs","SpecificSong","AllButSpecific"};
            if(RexImGui.BeginCombo("Stop mode",stopType)){foreach(string o in opts){bool sel=o==stopType;if(RexImGui.Selectable(o,sel))DevSetTriggerEventField(t,"type",o);if(sel)ImGui.SetItemDefaultFocus();}ImGui.EndCombo();}
            if(!stopType.Equals("AllSongs",StringComparison.OrdinalIgnoreCase)){string song=DevTriggerEventString(t,"songName","NO SONG");if(RexImGui.InputText("Song",ref song,256))DevSetTriggerEventField(t,"songName",song);}
            float pr=DevTriggerEventFloat(t,"prio",1f);if(RexImGui.SliderFloat("Priority",ref pr,0f,1f,"%.2f",ImGuiSliderFlags.AlwaysClamp))DevSetTriggerEventField(t,"prio",pr.ToString(System.Globalization.CultureInfo.InvariantCulture));
            float ticks=DevTriggerEventFloat(t,"fadeOut",200f),sec=ticks/40f;if(RexImGui.SliderFloat("Fade out",ref sec,0f,30f,"%.2fs",ImGuiSliderFlags.AlwaysClamp))DevSetTriggerEventField(t,"fadeOut",(sec*40f).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else if(type=="ShowProjectedImageEvent")
        {
            bool after=DevTriggerEventBool(t,"afterEncounter");if(RexImGui.Checkbox("After encounter",ref after))DevSetTriggerEventField(t,"afterEncounter",after?"1":"0");
            bool dir=DevTriggerEventBool(t,"onlyWhenShowingDirection");if(RexImGui.Checkbox("Only when showing progression direction",ref dir))DevSetTriggerEventField(t,"onlyWhenShowingDirection",dir?"1":"0");
            int from=DevTriggerEventInt(t,"fromCycle",0);if(RexImGui.InputInt("Event from cycle",ref from))DevSetTriggerEventField(t,"fromCycle",Math.Max(0,from).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            ImGui.TextWrapped(type switch
            {
                "PoleMimicsSubtleReveal"=>"Registered vanilla event with no serialized parameters. Rain World 1.11.8 registers this EventType but ActiveTriggerChecker has no direct handler for it.",
                "PickUpObjectInstruction"=>"Vanilla event with no serialized parameters. Starts the pickup-object tutorial instruction.",
                "RoomSpecificTextMessage"=>"Vanilla event with no serialized parameters. Starts the room-specific text message handler.",
                "BringPlayerGuideToRoom"=>"Vanilla event with no serialized parameters. Requests the player guide for this room.",
                _=>"Custom/unknown event. Its raw event string is preserved."
            });
        }
        if(RexImGui.TreeNode("Raw event data"))
        {
            string raw=t.Fields.TryGetValue("event",out var raw0)?raw0:"NONE";
            ImGui.TextDisabled("Advanced: exact <eA>/<eB> serialized TriggeredEvent payload.");
            if(RexImGui.InputTextMultiline("##trigger_event_raw",ref raw,4096,new Vector2(-1,72))){t.Fields["event"]=string.IsNullOrWhiteSpace(raw)?"NONE":raw;devTools.Touch();}
            ImGui.TreePop();
        }
    }

    private static void DrawDevTriggerAvailability(IntegratedDevToolsState.TriggerInstance t)
    {
        string excluded=t.Fields.TryGetValue("slugcats",out var raw)?raw:"";
        var ex=new HashSet<string>((excluded??"").Split('|',StringSplitOptions.RemoveEmptyEntries),StringComparer.OrdinalIgnoreCase);
        if(RexImGui.TreeNode("Campaign availability"))
        {
            ImGui.TextDisabled("Checked = trigger is available for that campaign.");
            foreach(string sc in DevTriggerSlugcats)
            {
                bool allowed=!ex.Contains(sc);
                if(RexImGui.Checkbox(RexTimelineCatalog.DisplayName(sc)+"##trig_slug_"+sc,ref allowed)){if(allowed)ex.Remove(sc);else ex.Add(sc);t.Fields["slugcats"]=string.Join("|",ex);devTools.Touch();}
            }
            ImGui.TreePop();
        }
    }

    private static void DrawDevTriggers()
    {
        if(RexImGui.BeginCombo("Add trigger","Choose type..."))
        {
            foreach(string type in VanillaDevToolsCatalog.TriggerTypes)
            {
                if(RexImGui.Selectable(type)){var nt=DevNewTrigger(type);devTools.Triggers.Add(nt);devSelectedTrigger=devTools.Triggers.Count-1;nt.Open=true;devTools.Touch();}
            }
            ImGui.EndCombo();
        }
        if(devTools.Triggers.Count==0){ImGui.TextDisabled("No triggers in this room.");return;}
        ImGui.Spacing();ImGui.TextDisabled($"TRIGGERS  {devTools.Triggers.Count}");
        for(int i=0;i<devTools.Triggers.Count;i++)
        {
            var t=devTools.Triggers[i];string ev=DevTriggerEventType(t);bool selected=i==devSelectedTrigger;
            if(RexImGui.Selectable($"{t.Type}  |  {ev}##trigger_row_{i}",selected)){devSelectedTrigger=i;t.Open=true;}
            if(RexImGui.BeginPopupContextItem("##trigger_row_ctx_"+i))
            {
                if(RexImGui.MenuItem("Open")){devSelectedTrigger=i;t.Open=true;}
                if(RexImGui.MenuItem("Duplicate")){devTools.Triggers.Add(DevCloneTrigger(t));devTools.Touch();}
                if(RexImGui.MenuItem("Clear event",null,false,ev!="NONE")){t.Fields["event"]="NONE";devTools.Touch();}
                if(RexImGui.MenuItem("Reset conditions")){t.Fields["multiUse"]="0";t.Fields["fromCycle"]="0";t.Fields["toCycle"]="-1";t.Fields["delay"]="0";t.Fields["fireChance"]="1";t.Fields["entrance"]="-1";t.Fields["karma"]="0";devTools.Touch();}
                RexImGui.Separator();if(RexImGui.MenuItem("Delete")){devTools.Triggers.RemoveAt(i);if(devSelectedTrigger==i)devSelectedTrigger=-1;else if(devSelectedTrigger>i)devSelectedTrigger--;devTools.Touch();ImGui.EndPopup();i--;continue;}
                ImGui.EndPopup();
            }
        }
        if(devSelectedTrigger<0||devSelectedTrigger>=devTools.Triggers.Count)return;
        var tr=devTools.Triggers[devSelectedTrigger];
        ImGui.Spacing();RexImGui.Separator();ImGui.TextUnformatted(tr.Type+" Trigger");
        if(tr.Type.Equals("SeeCreature",StringComparison.OrdinalIgnoreCase))ImGui.TextWrapped("Compatibility note: TriggerType.SeeCreature is registered in Rain World 1.11.8, but ActiveTriggerChecker in this build has no SeeCreature execution branch. The trigger is still preserved/authorable.");
        ImGui.PushItemWidth(DevParamControlWidth());
        if(RexImGui.InputFloat2("Panel position",ref tr.PanelPos))devTools.Touch();
        if(tr.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
        {
            if(RexImGui.InputFloat2("Trigger position",ref tr.Pos))devTools.Touch();
            float radius=Math.Max(0f,tr.RadiusHandle.Length());
            if(RexImGui.DragFloat("Radius",ref radius,1f,0f,5000f,"%.1f")){Vector2 dir=tr.RadiusHandle.LengthSquared()<.000001f?Vector2.Normalize(new Vector2(-1,-1)):Vector2.Normalize(tr.RadiusHandle);tr.RadiusHandle=dir*radius;tr.Radius=radius;devTools.Touch();}
        }
        DrawDevTriggerEventPicker(tr,devSelectedTrigger);
        bool multi=tr.Fields.TryGetValue("multiUse",out var mu)&&mu=="1";if(RexImGui.Checkbox("Can fire multiple times",ref multi)){tr.Fields["multiUse"]=multi?"1":"0";devTools.Touch();}
        int fromCycle=DevTriggerFieldInt(tr,"fromCycle",0);if(RexImGui.SliderInt("Active from cycle",ref fromCycle,0,80,"%d",ImGuiSliderFlags.AlwaysClamp)){tr.Fields["fromCycle"]=fromCycle.ToString(System.Globalization.CultureInfo.InvariantCulture);int to=DevTriggerFieldInt(tr,"toCycle",-1);if(to>=0&&to<fromCycle)tr.Fields["toCycle"]=fromCycle.ToString(System.Globalization.CultureInfo.InvariantCulture);devTools.Touch();}
        int toCycle=DevTriggerFieldInt(tr,"toCycle",-1);if(RexImGui.SliderInt("Active up to cycle",ref toCycle,-1,80,toCycle<0?"NA":"%d",ImGuiSliderFlags.AlwaysClamp)){if(toCycle>=0)toCycle=Math.Max(toCycle,fromCycle);tr.Fields["toCycle"]=toCycle.ToString(System.Globalization.CultureInfo.InvariantCulture);devTools.Touch();}
        int delay=DevTriggerFieldInt(tr,"delay",0);if(RexImGui.DragInt("Trigger delay (ticks)",ref delay,1f,0,4800)){delay=Math.Clamp(delay,0,4800);tr.Fields["delay"]=delay.ToString(System.Globalization.CultureInfo.InvariantCulture);devTools.Touch();}ImGui.TextDisabled($"{delay/40f:0.00}s at Rain World's 40 Hz update.");
        float chance=DevTriggerFieldFloat(tr,"fireChance",1f);if(RexImGui.SliderFloat("Fire chance",ref chance,0f,1f,"%.2f",ImGuiSliderFlags.AlwaysClamp)){chance=Math.Clamp(chance,0f,1f);tr.Fields["fireChance"]=chance.ToString(System.Globalization.CultureInfo.InvariantCulture);devTools.Touch();}
        int entrance=DevTriggerFieldInt(tr,"entrance",-1);if(RexImGui.InputInt("Entrance requirement",ref entrance)){tr.Fields["entrance"]=Math.Max(-1,entrance).ToString(System.Globalization.CultureInfo.InvariantCulture);devTools.Touch();}if(ImGui.IsItemHovered())RexImGui.SetTooltip("-1 = no entrance requirement; otherwise abstract room connection/node index.");
        int karma=DevTriggerFieldInt(tr,"karma",0);if(RexImGui.SliderInt("Karma requirement",ref karma,0,4,karma<1?"NA":"%d",ImGuiSliderFlags.AlwaysClamp)){tr.Fields["karma"]=karma.ToString(System.Globalization.CultureInfo.InvariantCulture);devTools.Touch();}
        DrawDevTriggerAvailability(tr);
        DrawDevTriggerEventPanel(tr);
        ImGui.Spacing();
        if(RexImGui.Button("Duplicate trigger",new Vector2(150,28))){devTools.Triggers.Add(DevCloneTrigger(tr));devTools.Touch();}
        ImGui.SameLine();if(RexImGui.Button("Delete trigger",new Vector2(130,28))){int old=devSelectedTrigger;devTools.Triggers.RemoveAt(old);devSelectedTrigger=Math.Min(old,devTools.Triggers.Count-1);devTools.Touch();}
        ImGui.PopItemWidth();
    }

    private static int DevTriggerFieldInt(IntegratedDevToolsState.TriggerInstance t,string key,int def){return t.Fields.TryGetValue(key,out var s)&&int.TryParse(s,out var v)?v:def;}
    private static float DevTriggerFieldFloat(IntegratedDevToolsState.TriggerInstance t,string key,float def){return t.Fields.TryGetValue(key,out var s)&&float.TryParse(s,System.Globalization.NumberStyles.Any,System.Globalization.CultureInfo.InvariantCulture,out var v)?v:def;}
    private static float EffectDefault(string type,int index)
    {
        if(type=="ModifyEffectColorA"||type=="ModifyEffectColorB")return index==0?0f:.5f;
        if(type=="LocustSwarmConfig")return index switch{0=>.5f,1=>.5f,2=>1f,_=>0f};
        if(type=="WindDirection")return index==1?.25f:0f;
        if(type=="SKLightning")return index==0?1f:.1f;
        if(type=="FlowerWind")return .5f;
        if(type=="SunBlock")return 1f; // Amount is ignored by SunBlocker; non-zero avoids a misleading hidden-active slider state.
        if(type=="EchoPresenceOverride")return 1f; // 1 = full echo presence in this room; 0 = suppressed.
        return 0f;
    }
    private static int EffectExtraCount(string type)=>type=="WaterFlux"?7:type=="ModifyEffectColorA"||type=="ModifyEffectColorB"?2:type=="LocustSwarmConfig"?4:type=="WindDirection"?1:type=="SKLightning"||type=="FlowerWind"?2:0;
    private static string EffectSliderName(string type,int index){if(type=="WaterFlux")return new[]{"Frequency","Min Level","Max Level","Min Delay","Max Delay","Speed","Offset","Rumble"}[Math.Clamp(index,0,7)];if(type=="ModifyEffectColorA"||type=="ModifyEffectColorB")return new[]{"Hue","Saturation","Value"}[Math.Clamp(index,0,2)];if(type=="LocustSwarmConfig")return new[]{"Density","Volume","Sound Proximity","Fg Shadows","Grounded"}[Math.Clamp(index,0,4)];if(type=="WindDirection")return index==0?"Angle":"Strength";if(type=="SKLightning")return new[]{"Amount","Lethal Frequency","Cosmetic Frequency"}[Math.Clamp(index,0,2)];if(type=="FlowerWind")return new[]{"Minimum","Maximum","Turbulence"}[Math.Clamp(index,0,2)];return "Amount";}
    private static void DrawTriggerInt(IntegratedDevToolsState.TriggerInstance t,string key,int def){int v=def;if(t.Fields.TryGetValue(key,out var s))int.TryParse(s,out v);if(RexImGui.InputInt(key,ref v))t.Fields[key]=v.ToString(System.Globalization.CultureInfo.InvariantCulture);}
    private static void DrawTriggerFloat(IntegratedDevToolsState.TriggerInstance t,string key,float def){float v=def;if(t.Fields.TryGetValue(key,out var s))float.TryParse(s,System.Globalization.NumberStyles.Any,System.Globalization.CultureInfo.InvariantCulture,out v);if(RexImGui.InputFloat(key,ref v))t.Fields[key]=v.ToString(System.Globalization.CultureInfo.InvariantCulture);}

    private static Vector2 DevWorldToScreen(Vector2 world,Vector2 canvasMin)
    {
        if(core?.Document==null)return canvasMin;
        float panX=core.ImGuiCanvas.ImGuiPanX, panY=core.ImGuiCanvas.ImGuiPanY, ts=core.ImGuiCanvas.ImGuiTileScale;
        // PlacedObject.pos is Rain World runtime-room space; the editor canvas is
        // authoring source space including #extraTiles. Convert spaces first.
        Vector2 ep=RainWorldRoomSpace.RuntimeWorldToEditorPixel(core.Document,world);
        return canvasMin+new Vector2(panX+ep.X/20f*ts,panY+ep.Y/20f*ts);
    }

    private static Vector2 DevScreenToWorld(Vector2 screen,Vector2 canvasMin)
    {
        if(core?.Document==null)return Vector2.Zero;
        float panX=core.ImGuiCanvas.ImGuiPanX, panY=core.ImGuiCanvas.ImGuiPanY, ts=Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale);
        Vector2 q=screen-canvasMin-new Vector2(panX,panY);
        Vector2 ep=new Vector2(q.X/ts*20f,q.Y/ts*20f);
        return RainWorldRoomSpace.EditorPixelToRuntimeWorld(core.Document,ep);
    }

    private static Vector2 DevViewportCenterWorld()
    {
        if(core?.Document==null)return new Vector2(683,384);
        // Vanilla ObjectsPage places a new object into room/world coordinates. Use the center
        // of the first runtime camera rather than inspector coordinates; imported/multi-camera
        // rooms therefore get a stable world-space spawn point.
        if(core.Document.Cameras!=null&&core.Document.Cameras.Count>0)
        {
            var c=core.Document.Cameras[0];
            float camX=c.X*20f;
            float camY=core.Document.Height*20f-800f-c.Y*20f;
            return new Vector2(camX+700f,camY+400f);
        }
        return new Vector2(core.Document.Width*10f,core.Document.Height*10f);
    }

    private static int devDraggingHandle=-1;
    private const int DevCustomDecalRotationHandle=-2;

    private static bool IsCustomDecal(IntegratedDevToolsState.ObjectInstance o)
        =>o!=null&&o.Type.Equals("CustomDecal",StringComparison.OrdinalIgnoreCase)&&o.Handles!=null&&o.Handles.Length>=3;

    private static bool TryGetCustomDecalRotationGizmo(IntegratedDevToolsState.ObjectInstance o,Vector2 canvasMin,out Vector2 edgeMidScreen,out Vector2 knobScreen)
    {
        edgeMidScreen=knobScreen=Vector2.Zero;if(!IsCustomDecal(o))return false;
        // handles[0] and handles[1] are the decal's top edge in the vanilla default quad.
        // Derive the control from the current quad every frame so the gizmo itself rotates with it.
        Vector2 p0=DevWorldToScreen(o.Pos,canvasMin),p1=DevWorldToScreen(o.Pos+o.Handles[0],canvasMin);
        Vector2 p2=DevWorldToScreen(o.Pos+o.Handles[1],canvasMin),p3=DevWorldToScreen(o.Pos+o.Handles[2],canvasMin);
        Vector2 center=(p0+p1+p2+p3)*.25f;edgeMidScreen=(p1+p2)*.5f;
        Vector2 dir=edgeMidScreen-center;if(dir.LengthSquared()<.0001f)dir=new Vector2(0,-1);else dir=Vector2.Normalize(dir);
        knobScreen=edgeMidScreen+dir*28f;return true;
    }

    private static void BeginCustomDecalRotation(IntegratedDevToolsState.ObjectInstance o,Vector2 mouse,Vector2 canvasMin)
    {
        if(!IsCustomDecal(o)){devDecalRotateActive=false;return;}
        devDecalRotateStartCorners[0]=o.Pos;
        devDecalRotateStartCorners[1]=o.Pos+o.Handles[0];
        devDecalRotateStartCorners[2]=o.Pos+o.Handles[1];
        devDecalRotateStartCorners[3]=o.Pos+o.Handles[2];
        devDecalRotateCenter=(devDecalRotateStartCorners[0]+devDecalRotateStartCorners[1]+devDecalRotateStartCorners[2]+devDecalRotateStartCorners[3])*.25f;
        Vector2 d=DevScreenToWorld(mouse,canvasMin)-devDecalRotateCenter;
        if(d.LengthSquared()<.0001f)d=((devDecalRotateStartCorners[1]+devDecalRotateStartCorners[2])*.5f)-devDecalRotateCenter;
        if(d.LengthSquared()<.0001f)d=Vector2.UnitY;
        devDecalRotateStartAngle=MathF.Atan2(d.Y,d.X);devDecalRotateActive=true;
    }

    private static void UpdateCustomDecalRotation(IntegratedDevToolsState.ObjectInstance o,Vector2 mouse,Vector2 canvasMin)
    {
        if(!devDecalRotateActive||!IsCustomDecal(o))return;
        Vector2 d=DevScreenToWorld(mouse,canvasMin)-devDecalRotateCenter;if(d.LengthSquared()<.0001f)return;
        float delta=MathF.Atan2(d.Y,d.X)-devDecalRotateStartAngle,c=MathF.Cos(delta),sn=MathF.Sin(delta);
        Vector2 Rot(Vector2 p){Vector2 v=p-devDecalRotateCenter;return devDecalRotateCenter+new Vector2(v.X*c-v.Y*sn,v.X*sn+v.Y*c);}
        Vector2 q0=Rot(devDecalRotateStartCorners[0]),q1=Rot(devDecalRotateStartCorners[1]),q2=Rot(devDecalRotateStartCorners[2]),q3=Rot(devDecalRotateStartCorners[3]);
        o.Pos=q0;o.Handles[0]=q1-q0;o.Handles[1]=q2-q0;o.Handles[2]=q3-q0;
    }

    // AxisHandle constraints copied from the Decoration representations in Rain World 1.11.8.
    // The RVE stores child-axis handles in object-relative coordinates, so clamp/axis-lock here
    // before committing the scalar value back into PlacedObject.Data.
    private static float TerrainBezierLength(RainWorldTerrainRuntime.Bez b)
    {
        Vector2 prev=b.A;float len=0f;for(int i=1;i<=32;i++){Vector2 q=RainWorldTerrainRuntime.Eval(b,i/32f);len+=Vector2.Distance(prev,q);prev=q;}return Math.Max(.0001f,len);
    }
    private static RainWorldTerrainRuntime.Mid TerrainMidFromDirections(Vector2 pos,Vector2 dir1,Vector2 dir2)
    {
        Vector2 basis=dir1.LengthSquared()>.000001f?Vector2.Normalize(dir1):(dir2.LengthSquared()>.000001f?-Vector2.Normalize(dir2):Vector2.UnitX);
        float ang=MathF.Atan2(basis.X,basis.Y)*180f/MathF.PI-90f;
        return new RainWorldTerrainRuntime.Mid{Pos=pos,Angle=ang,L1=dir1.Length(),L2=dir2.Length()};
    }
    // DevInterface.BezierSplineControl: Shift-click within 10 px splits the nearest Bezier;
    // Ctrl-click a midpoint joins its two neighboring segments.
    private static bool TryTerrainSplineStructuralEdit(Vector2 mouse,Vector2 canvasMin,out int editedObject)
    {
        editedObject=-1;bool ctrl=ImGui.GetIO().KeyCtrl,shift=ImGui.GetIO().KeyShift;if(!ctrl&&!shift)return false;
        float best=10f;int bestObj=-1,bestSeg=-1,bestMid=-1;float bestT=0f;
        for(int oi=0;oi<devTools.Objects.Count;oi++)
        {
            var o=devTools.Objects[oi];if(o==null||!DevObjectInCurrentLayer(o)||(!o.Type.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase)&&!o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase)))continue;
            if(!RainWorldTerrainRuntime.TryParseSpline(o.RawData,out var sp))continue;
            if(ctrl)
            {
                for(int mi=0;mi<sp.Mids.Count;mi++){float d=Vector2.Distance(mouse,DevWorldToScreen(o.Pos+sp.Mids[mi].Pos,canvasMin));if(d<best){best=d;bestObj=oi;bestMid=mi;}}
            }
            else
            {
                var bz=RainWorldTerrainRuntime.GetBeziers(sp,o.Pos);for(int bi=0;bi<bz.Count;bi++){int n=Math.Max(1,(int)(TerrainBezierLength(bz[bi])/5f));for(int k=1;k<=n;k++){float t=k/(float)n;Vector2 q=RainWorldTerrainRuntime.Eval(bz[bi],t);float d=Vector2.Distance(mouse,DevWorldToScreen(q,canvasMin));if(d<best){best=d;bestObj=oi;bestSeg=bi;bestT=t;}}}
            }
        }
        if(bestObj<0)return false;var obj=devTools.Objects[bestObj];if(!RainWorldTerrainRuntime.TryParseSpline(obj.RawData,out var sdata))return false;
        // Structural spline controls are part of the gizmo too. Shift-clicking one must preserve
        // the complete pre-edit representation just like origin / primary / secondary handles.
        BeginDevGizmoGhost(obj);
        if(ctrl)
        {
            if(bestMid<0||bestMid>=sdata.Mids.Count)return false;var bz=RainWorldTerrainRuntime.GetBeziers(sdata,Vector2.Zero);if(bestMid+1>=bz.Count)return false;
            float left=TerrainBezierLength(bz[bestMid]),right=TerrainBezierLength(bz[bestMid+1]),total=left+right;
            if(bestMid==0)sdata.HandleA*=total/left;else{var m=sdata.Mids[bestMid-1];m.L2*=Math.Min(total/left,2f);sdata.Mids[bestMid-1]=m;}
            if(bestMid==sdata.Mids.Count-1)sdata.HandleB=sdata.PosB+(sdata.HandleB-sdata.PosB)*(total/right);else{var m=sdata.Mids[bestMid+1];m.L1*=Math.Min(total/right,2f);sdata.Mids[bestMid+1]=m;}
            sdata.Mids.RemoveAt(bestMid);
        }
        else
        {
            var bz=RainWorldTerrainRuntime.GetBeziers(sdata,Vector2.Zero);if(bestSeg<0||bestSeg>=bz.Count)return false;float t=Math.Clamp(bestT,0f,1f);var b=bz[bestSeg];
            Vector2 p01=Vector2.Lerp(b.A,b.HA,t),p12=Vector2.Lerp(b.HA,b.HB,t),p23=Vector2.Lerp(b.HB,b.B,t);Vector2 p012=Vector2.Lerp(p01,p12,t),p123=Vector2.Lerp(p12,p23,t),mid=Vector2.Lerp(p012,p123,t);
            sdata.Mids.Insert(bestSeg,TerrainMidFromDirections(mid,p012-mid,p123-mid));
        }
        obj.RawData=RainWorldTerrainRuntime.SerializeSpline(sdata);devTools.DecodeObjectData(obj);devTools.Touch();editedObject=bestObj;return true;
    }

    private static Vector2 ConstrainDecorationHandle(IntegratedDevToolsState.ObjectInstance o,int hi,Vector2 candidate)
    {
        if(o==null||o.HandleNames==null||hi<0||hi>=o.HandleNames.Length)return candidate;
        string n=o.HandleNames[hi]??"";
        int H(string name)=>Array.FindIndex(o.HandleNames,x=>x.Equals(name,StringComparison.OrdinalIgnoreCase));
        Vector2 P(string name){int i=H(name);return i>=0&&i<o.Handles.Length?o.Handles[i]:Vector2.Zero;}
        if(o.Type.Equals("AetherRainbow",StringComparison.OrdinalIgnoreCase)&&n.Contains('@'))
        {
            string parent=n[(n.IndexOf('@')+1)..];Vector2 p=P(parent);float off=n.Contains("Width",StringComparison.OrdinalIgnoreCase)?-60f:-30f;return new Vector2(candidate.X,p.Y+off);
        }
        if(o.Type.Equals("UrbanLife",StringComparison.OrdinalIgnoreCase)&&n.Equals("scale",StringComparison.OrdinalIgnoreCase))
        {Vector2 p=P("direction");return new Vector2(candidate.X,p.Y-30f);}
        if(o.Type.Equals("UrbanLifePath",StringComparison.OrdinalIgnoreCase)&&n.Equals("scale",StringComparison.OrdinalIgnoreCase))return new Vector2(candidate.X,-30f);
        if(o.Type.Equals("FloatingDebris",StringComparison.OrdinalIgnoreCase))
        {
            int c=n.LastIndexOf(':');if(c>0&&int.TryParse(n[(c+1)..],out int pi)){Vector2 cp=P("cp:"+pi);string k=n[..c];if(k.Equals("scatter",StringComparison.OrdinalIgnoreCase))return new Vector2(cp.X,candidate.Y);float y=k.Equals("depth",StringComparison.OrdinalIgnoreCase)?-30f:k.Equals("scale",StringComparison.OrdinalIgnoreCase)?-60f:k.Equals("extra0",StringComparison.OrdinalIgnoreCase)?-90f:k.Equals("extra1",StringComparison.OrdinalIgnoreCase)?-120f:k.Equals("extra2",StringComparison.OrdinalIgnoreCase)?-150f:k.Equals("extra3",StringComparison.OrdinalIgnoreCase)?-180f:float.NaN;if(!float.IsNaN(y))return new Vector2(candidate.X,cp.Y+y);}
        }
        if(o.Type.Equals("TerrainHandle",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("leftOffset",StringComparison.OrdinalIgnoreCase))candidate.X=Math.Min(0f,candidate.X);
            else if(n.Equals("rightOffset",StringComparison.OrdinalIgnoreCase))candidate.X=Math.Max(0f,candidate.X);
            else if(n.Equals("backHeight",StringComparison.OrdinalIgnoreCase))candidate.X=0f;
            return candidate;
        }
        if(o.Type.Equals("SuperSlope",StringComparison.OrdinalIgnoreCase)&&n.Equals("bottom",StringComparison.OrdinalIgnoreCase))return new Vector2(0f,Math.Min(-10f,candidate.Y));
        if((o.Type.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase))&&n.Equals("splineBottom",StringComparison.OrdinalIgnoreCase))return new Vector2(0f,Math.Min(0f,candidate.Y));
        if(o.Type.Equals("TerrainGrassPatch",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("range",StringComparison.OrdinalIgnoreCase))return new Vector2(MathF.Abs(candidate.X),-30f);
            if(n.Equals("fallOff",StringComparison.OrdinalIgnoreCase))return new Vector2(Math.Clamp(candidate.X,0,200),-60f);
            if(n.Equals("width",StringComparison.OrdinalIgnoreCase))return new Vector2(Math.Clamp(candidate.X,0,200),-90f);
            if(n.Equals("depthOffset",StringComparison.OrdinalIgnoreCase))return new Vector2(Math.Clamp(candidate.X,-100,100),-120f);
            if(n.Equals("depthRange",StringComparison.OrdinalIgnoreCase))return new Vector2(Math.Clamp(candidate.X,0,100),-150f);
            if(n.Equals("amount",StringComparison.OrdinalIgnoreCase))return new Vector2(-30f,Math.Clamp(candidate.Y,0,500));
            if(n.Equals("minHeight",StringComparison.OrdinalIgnoreCase))return new Vector2(30f,Math.Clamp(candidate.Y,0,1000));
            if(n.Equals("maxHeight",StringComparison.OrdinalIgnoreCase))return new Vector2(60f,Math.Clamp(candidate.Y,0,1000));
        }
        if(o.Type.Equals("UrbanCandleHolder",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("height",StringComparison.OrdinalIgnoreCase))return new Vector2(0,Math.Clamp(candidate.Y,0,800));
            float y=n.Equals("depth",StringComparison.OrdinalIgnoreCase)?-15f:n.Equals("scale",StringComparison.OrdinalIgnoreCase)?-30f:n.Equals("tilt",StringComparison.OrdinalIgnoreCase)?-45f:n.Equals("candleWidth",StringComparison.OrdinalIgnoreCase)?-60f:n.Equals("seed",StringComparison.OrdinalIgnoreCase)?-75f:candidate.Y;
            float x=candidate.X;if(n.Equals("depth",StringComparison.OrdinalIgnoreCase))x=Math.Clamp(x,0,100);else if(n.Equals("scale",StringComparison.OrdinalIgnoreCase))x=Math.Clamp(x,0,800);else if(n.Equals("tilt",StringComparison.OrdinalIgnoreCase))x=Math.Clamp(x,0,80);else if(n.Equals("candleWidth",StringComparison.OrdinalIgnoreCase))x=Math.Clamp(x,0,200);return new Vector2(x,y);
        }
        return candidate;
    }

    private enum WatcherAxisHandleVisual { None, X, Y }

    private static WatcherAxisHandleVisual WatcherAxisHandleFor(IntegratedDevToolsState.ObjectInstance o,int h)
    {
        if(o==null||o.HandleNames==null||h<0||h>=o.HandleNames.Length)return WatcherAxisHandleVisual.None;
        string n=o.HandleNames[h]??"",t=o.Type??"";
        // Exhaustive AxisHandle construction sites in Rain World 1.11.8 Assembly-CSharp/Watcher.
        if(t.Equals("TerrainGrassPatch",StringComparison.OrdinalIgnoreCase))
            return n.Equals("amount",StringComparison.OrdinalIgnoreCase)||n.Equals("minHeight",StringComparison.OrdinalIgnoreCase)||n.Equals("maxHeight",StringComparison.OrdinalIgnoreCase)?WatcherAxisHandleVisual.Y:WatcherAxisHandleVisual.X;
        if(t.Equals("UrbanLife",StringComparison.OrdinalIgnoreCase)&&n.Equals("scale",StringComparison.OrdinalIgnoreCase))return WatcherAxisHandleVisual.X;
        if(t.Equals("UrbanLifePath",StringComparison.OrdinalIgnoreCase)&&n.Equals("scale",StringComparison.OrdinalIgnoreCase))return WatcherAxisHandleVisual.X;
        if(t.Equals("UrbanCandleHolder",StringComparison.OrdinalIgnoreCase))
            return n.Equals("height",StringComparison.OrdinalIgnoreCase)?WatcherAxisHandleVisual.Y:
                   n.Equals("depth",StringComparison.OrdinalIgnoreCase)||n.Equals("scale",StringComparison.OrdinalIgnoreCase)||n.Equals("tilt",StringComparison.OrdinalIgnoreCase)||n.Equals("candleWidth",StringComparison.OrdinalIgnoreCase)||n.Equals("seed",StringComparison.OrdinalIgnoreCase)?WatcherAxisHandleVisual.X:WatcherAxisHandleVisual.None;
        if(t.Equals("AetherRainbow",StringComparison.OrdinalIgnoreCase)&&(n.Contains("Depth@",StringComparison.OrdinalIgnoreCase)||n.Contains("Width@",StringComparison.OrdinalIgnoreCase)))return WatcherAxisHandleVisual.X;
        if(t.Equals("FloatingDebris",StringComparison.OrdinalIgnoreCase))
        {
            int c=n.LastIndexOf(':');string k=c>0?n[..c]:n;
            if(k.Equals("scatter",StringComparison.OrdinalIgnoreCase))return WatcherAxisHandleVisual.Y;
            if(k.Equals("depth",StringComparison.OrdinalIgnoreCase)||k.Equals("scale",StringComparison.OrdinalIgnoreCase)||k.StartsWith("extra",StringComparison.OrdinalIgnoreCase))return WatcherAxisHandleVisual.X;
        }
        return WatcherAxisHandleVisual.None;
    }

    private static void DrawWatcherTwinArrow(ImDrawListPtr dl,Vector2 c,WatcherAxisHandleVisual axis,uint col)
    {
        // Exact geometry encoded by Futile/DevUIicons.shader's twin_arrow_horizontal/vertical keywords.
        // AxisHandle replaces Circle20 with Futile_White at scale 1; Handle.MouseOver uses a 10 px radius,
        // so the shader's normalized -1..1 square maps naturally to a 20x20 editor-space icon.
        const float h=10f,stem=.15f*h,baseAt=.4f*h,wide=.6f*h,stemEnd=.7f*h;
        if(axis==WatcherAxisHandleVisual.X)
        {
            dl.AddRectFilled(c+new Vector2(-stemEnd,-stem),c+new Vector2(stemEnd,stem),col);
            dl.AddTriangleFilled(c+new Vector2(baseAt,-wide),c+new Vector2(baseAt,wide),c+new Vector2(h,0),col);
            dl.AddTriangleFilled(c+new Vector2(-baseAt,-wide),c+new Vector2(-h,0),c+new Vector2(-baseAt,wide),col);
        }
        else if(axis==WatcherAxisHandleVisual.Y)
        {
            dl.AddRectFilled(c+new Vector2(-stem,-stemEnd),c+new Vector2(stem,stemEnd),col);
            dl.AddTriangleFilled(c+new Vector2(-wide,baseAt),c+new Vector2(0,h),c+new Vector2(wide,baseAt),col);
            dl.AddTriangleFilled(c+new Vector2(-wide,-baseAt),c+new Vector2(wide,-baseAt),c+new Vector2(0,-h),col);
        }
    }

    private static void BeginDevGizmoGhost(IntegratedDevToolsState.ObjectInstance o)
    {
        if(o==null||!ImGui.GetIO().KeyShift)return;
        devGhostObject=o;devGhostSnapshot=CloneDevObjectGizmoSnapshot(o);devGhostActive=devGhostSnapshot!=null;
    }

    private static void DrawDevToolsOverlay(Vector2 canvasMin,Vector2 canvasSize)
    {
        if(core?.Document==null)return;
        var dl=ImGui.GetWindowDrawList();
        Vector2 mouse=ImGui.GetIO().MousePos;
        bool inside=mouse.X>=canvasMin.X&&mouse.Y>=canvasMin.Y&&mouse.X<=canvasMin.X+canvasSize.X&&mouse.Y<=canvasMin.Y+canvasSize.Y;
        string devGizmoHover=null; float devGizmoHoverDistance=12f;
        void Hover(Vector2 screenPos,string label)
        {
            if(!inside||string.IsNullOrWhiteSpace(label))return;
            float d=Vector2.Distance(mouse,screenPos);
            if(d<=devGizmoHoverDistance){devGizmoHoverDistance=d;devGizmoHover=label;}
        }
        devLayerCanvasMin=canvasMin;devLayerCanvasSize=canvasSize;devLayerCanvasValid=true;
        bool devLayerUiHovered=DevObjectLayerOverlayHit(mouse,canvasMin,canvasSize);
        dl.PushClipRect(canvasMin,canvasMin+canvasSize,true);
        if(devTools.Page==4){dl.PopClipRect();DrawDevRelationshipsOverlay(canvasMin,canvasSize);return;}

        // Only the currently selected DevTools category owns viewport representations.
        // Vanilla DevUI swaps pages; Objects must not remain visible while Room Settings is open.
        if(devTools.Page==1)
        {
            RainWorldPlacedObjectRuntimeRenderer.PreviewIsolatedObject=null;
            if(devGhostActive&&!ImGui.GetIO().KeyShift){devGhostActive=false;devGhostObject=null;devGhostSnapshot=null;}
            float ts=Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale);
            if(inside&&!devLayerUiHovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                bool isolateClickHandled=false;
                if(ImGui.GetIO().KeyAlt)
                {
                    int hit=-1;float hitDist=13f;
                    for(int i=0;i<devTools.Objects.Count;i++)
                    {
                        var io=devTools.Objects[i];if(!DevObjectInCurrentLayer(io)||!DevObjectViewportVisible(io))continue;float d=Vector2.Distance(mouse,DevWorldToScreen(io.Pos,canvasMin));if(d<hitDist){hit=i;hitDist=d;}
                    }
                    if(hit>=0)
                    {
                        var io=devTools.Objects[hit];devIsolatedObject=ReferenceEquals(devIsolatedObject,io)?null:io;RainWorldPlacedObjectRuntimeRenderer.PreviewIsolatedObject=null;
                        devSelectedObject=hit;devDraggingObject=-1;devDraggingHandle=-1;devFocusObjectWindow=-1;isolateClickHandled=true;
                        Log($"DEVOBJ ISOLATE type={io.Type} active={devIsolatedObject!=null}");
                    }
                }
                if(!isolateClickHandled)
                {
                // Parameter windows intentionally mirror a stricter editor interaction:
                //   * single-click / drag on viewport origin or handles = select/edit only
                //   * double-click the object's POSITION marker = open parameters
                //   * single-click in PLACED OBJECTS = open parameters (handled in DrawDevObjects)
                bool originDoubleClick=ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
                bool terrainSplineEdited=TryTerrainSplineStructuralEdit(mouse,canvasMin,out int terrainSplineObject);
                devSelectedObject=terrainSplineEdited?terrainSplineObject:-1;devDraggingHandle=-1;float best=18f;
                if(terrainSplineEdited){devDraggingObject=-1;devFocusObjectWindow=-1;}
                for(int i=0;!terrainSplineEdited&&i<devTools.Objects.Count;i++)
                {
                    var o=devTools.Objects[i];if(!DevObjectInCurrentLayer(o)||!DevObjectViewportVisible(o))continue;Vector2 origin=DevWorldToScreen(o.Pos,canvasMin);
                    if(TryGetCustomDecalRotationGizmo(o,canvasMin,out _,out var rotateKnob) && Vector2.Distance(mouse,rotateKnob)<11f)
                    {
                        devSelectedObject=i;devDraggingObject=i;devDraggingHandle=DevCustomDecalRotationHandle;devDragOffset=Vector2.Zero;devFocusObjectWindow=-1;
                        BeginDevGizmoGhost(o);BeginCustomDecalRotation(o,mouse,canvasMin);Log($"DEVOBJ SELECT rotation-gizmo index={i} type={o.Type}");break;
                    }
                    if(o.HasPrimaryHandle)
                    {
                        Vector2 primaryOrigin=o.Pos;
                        if(o.Type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase) && o.HandleNames!=null)
                        {
                            int bi=Array.FindIndex(o.HandleNames,n=>n.Equals("brushHandlePos",StringComparison.OrdinalIgnoreCase));
                            if(bi>=0&&bi<o.Handles.Length)primaryOrigin+=o.Handles[bi];
                        }
                        Vector2 hp=DevWorldToScreen(primaryOrigin+o.Handle,canvasMin);
                        float hd=Vector2.Distance(mouse,hp);
                        if(hd<10f){devSelectedObject=i;devDraggingObject=i;devDraggingHandle=0;devDragOffset=Vector2.Zero;devFocusObjectWindow=-1;BeginDevGizmoGhost(o);Log($"DEVOBJ SELECT primary-handle index={i} type={o.Type}");break;}
                    }
                    if(o.Handles!=null)
                    {
                        for(int h=0;h<o.Handles.Length;h++)
                        {
                            Vector2 hp=DevWorldToScreen(o.Pos+o.Handles[h],canvasMin);
                            if(Vector2.Distance(mouse,hp)<10f){devSelectedObject=i;devDraggingObject=i;devDraggingHandle=h+1;devDragOffset=Vector2.Zero;devFocusObjectWindow=-1;BeginDevGizmoGhost(o);Log($"DEVOBJ SELECT handle index={i} type={o.Type} handle={h+1}");break;}
                        }
                        if(devDraggingHandle>=0)break;
                    }
                    float d=Vector2.Distance(mouse,origin);if(d<best){best=d;devSelectedObject=i;}
                }
                if(devSelectedObject>=0&&devDraggingObject<0)
                {
                    devDraggingObject=devSelectedObject;var o=devTools.Objects[devSelectedObject];
                    devDragOffset=mouse-DevWorldToScreen(o.Pos,canvasMin);
                    BeginDevGizmoGhost(o);
                    if(originDoubleClick && best<18f)
                    {
                        o.Open=true;devFocusObjectWindow=devSelectedObject;
                        Log($"DEVOBJ OPEN origin-doubleclick index={devSelectedObject} type={o.Type}");
                    }
                    else devFocusObjectWindow=-1;
                    Log($"DEVOBJ SELECT origin index={devSelectedObject} type={o.Type}");
                }
                } // !isolateClickHandled
            }
            if(inside&&!devLayerUiHovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                devObjectContextIndex=-1;float bestCtx=14f;
                for(int i=0;i<devTools.Objects.Count;i++)
                {
                    var o=devTools.Objects[i];if(!DevObjectInCurrentLayer(o)||!DevObjectViewportVisible(o)||!RainWorldPlacedObjectRuntimeRenderer.CanFreezeObject(o.Type))continue;
                    float d=Vector2.Distance(mouse,DevWorldToScreen(o.Pos,canvasMin));
                    if(o.HasPrimaryHandle)d=Math.Min(d,Vector2.Distance(mouse,DevWorldToScreen(o.Pos+o.Handle,canvasMin)));
                    if(o.Handles!=null)for(int h=0;h<o.Handles.Length;h++)d=Math.Min(d,Vector2.Distance(mouse,DevWorldToScreen(o.Pos+o.Handles[h],canvasMin)));
                    if(d<bestCtx){bestCtx=d;devObjectContextIndex=i;}
                }
                if(devObjectContextIndex>=0)ImGui.OpenPopup("##dev_moving_object_context");
            }
            if(RexImGui.BeginPopup("##dev_moving_object_context"))
            {
                if(devObjectContextIndex>=0&&devObjectContextIndex<devTools.Objects.Count)
                {
                    var co=devTools.Objects[devObjectContextIndex];bool frozen=RainWorldPlacedObjectRuntimeRenderer.IsObjectFrozen(co);
                    if(RexImGui.MenuItem(frozen?"Unfreeze":"Freeze")){RainWorldPlacedObjectRuntimeRenderer.SetObjectFrozen(co,!frozen,runtimeAtmosphere);devTools.Status=(frozen?"Unfrozen: ":"Frozen: ")+co.Type;ImGui.CloseCurrentPopup();}
                }
                ImGui.EndPopup();
            }
            if(devDraggingObject>=0&&devDraggingObject<devTools.Objects.Count)
            {
                var o=devTools.Objects[devDraggingObject];
                if(ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    if(devDraggingHandle==DevCustomDecalRotationHandle)
                    {
                        UpdateCustomDecalRotation(o,mouse,canvasMin);
                    }
                    else if(devDraggingHandle==0)
                    {
                        Vector2 primaryOrigin=o.Pos;
                        if(o.Type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase) && o.HandleNames!=null)
                        {
                            int bi=Array.FindIndex(o.HandleNames,n=>n.Equals("brushHandlePos",StringComparison.OrdinalIgnoreCase));
                            if(bi>=0&&bi<o.Handles.Length)primaryOrigin+=o.Handles[bi];
                        }
                        o.Handle=DevScreenToWorld(mouse,canvasMin)-primaryOrigin;
                        // WaterCutoffRepresentation.Refresh(): the cutoff handle is horizontal unless Shift is held.
                        if(o.Type.Equals("WaterCutoff",StringComparison.OrdinalIgnoreCase) && !ImGui.GetIO().KeyShift)o.Handle.Y=0f;
                        // WaterCurrentRepresentation.Refresh(): while Shift is held, snap the end handle
                        // to horizontal/vertical/45-degree diagonals using the vanilla 0.4142 sector test.
                        if(o.Type.Equals("WaterCurrent",StringComparison.OrdinalIgnoreCase) && ImGui.GetIO().KeyShift)
                        {
                            Vector2 rhs=o.Handle;float ax=MathF.Abs(rhs.X),ay=MathF.Abs(rhs.Y);
                            if(ax*.4142000079f<ay && ay*.4142000079f<ax)
                            {
                                Vector2 n=Vector2.Normalize(new Vector2(MathF.Sign(rhs.X),MathF.Sign(rhs.Y)));rhs=n*Vector2.Dot(n,rhs);
                            }
                            else if(ax<ay)rhs.X=0f;else rhs.Y=0f;o.Handle=rhs;
                        }
                        // WeaverSpotRepresentation.Refresh(): direction handle is always normalized to bodyLength=460.
                        if(o.Type.Equals("WeaverSpot",StringComparison.OrdinalIgnoreCase))
                        {
                            if(o.Handle.LengthSquared()<.000001f)o.Handle=new Vector2(0,460);
                            else o.Handle=Vector2.Normalize(o.Handle)*460f;
                        }
                    }
                    else if(devDraggingHandle>0&&o.Handles!=null&&devDraggingHandle-1<o.Handles.Length)
                    {
                        int hi=devDraggingHandle-1;Vector2 oldHandle=o.Handles[hi];Vector2 cand=DevScreenToWorld(mouse,canvasMin)-o.Pos;o.Handles[hi]=ConstrainDecorationHandle(o,hi,cand);
                        if(o.Type.Equals("TerrainHandle",StringComparison.OrdinalIgnoreCase)&&o.HandleNames!=null)
                        {
                            string hn=hi<o.HandleNames.Length?o.HandleNames[hi]:"";bool couple=ImGui.GetIO().KeyShift||ImGui.GetIO().KeyCtrl;
                            if(couple&&(hn.Equals("leftOffset",StringComparison.OrdinalIgnoreCase)||hn.Equals("rightOffset",StringComparison.OrdinalIgnoreCase)))
                            {
                                string other=hn.Equals("leftOffset",StringComparison.OrdinalIgnoreCase)?"rightOffset":"leftOffset";int oi=Array.FindIndex(o.HandleNames,n=>n.Equals(other,StringComparison.OrdinalIgnoreCase));
                                if(oi>=0&&oi<o.Handles.Length&&o.Handles[hi].LengthSquared()>.000001f){float mag=ImGui.GetIO().KeyCtrl?o.Handles[hi].Length():o.Handles[oi].Length();o.Handles[oi]=-Vector2.Normalize(o.Handles[hi])*mag;}
                            }
                        }
                        if((o.Type.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase))&&o.HandleNames!=null)
                        {
                            string hn=hi<o.HandleNames.Length?o.HandleNames[hi]:"";
                            int colon=hn.LastIndexOf(':');
                            if(colon>0&&int.TryParse(hn[(colon+1)..],out int mi)&&(hn.StartsWith("splineMid1:",StringComparison.OrdinalIgnoreCase)||hn.StartsWith("splineMid2:",StringComparison.OrdinalIgnoreCase)))
                            {
                                int m=Array.FindIndex(o.HandleNames,n=>n.Equals($"splineMid:{mi}",StringComparison.OrdinalIgnoreCase));string other=hn.StartsWith("splineMid1:",StringComparison.OrdinalIgnoreCase)?$"splineMid2:{mi}":$"splineMid1:{mi}";int oi=Array.FindIndex(o.HandleNames,n=>n.Equals(other,StringComparison.OrdinalIgnoreCase));
                                if(m>=0&&oi>=0){Vector2 d=o.Handles[hi]-o.Handles[m];float om=(o.Handles[oi]-o.Handles[m]).Length();if(d.LengthSquared()>.000001f)o.Handles[oi]=o.Handles[m]-Vector2.Normalize(d)*om;}
                            }
                            else if(hn.StartsWith("splineMid:",StringComparison.OrdinalIgnoreCase)&&colon>0&&int.TryParse(hn[(colon+1)..],out int mpi))
                            {
                                int a=Array.FindIndex(o.HandleNames,n=>n.Equals($"splineMid1:{mpi}",StringComparison.OrdinalIgnoreCase)),b=Array.FindIndex(o.HandleNames,n=>n.Equals($"splineMid2:{mpi}",StringComparison.OrdinalIgnoreCase));
                                Vector2 delta=o.Handles[hi]-oldHandle;if(a>=0)o.Handles[a]+=delta;if(b>=0)o.Handles[b]+=delta;
                            }
                        }
                    }
                    else o.Pos=DevScreenToWorld(mouse-devDragOffset,canvasMin);
                    o.Radius=o.Handle.Length();devTools.CommitObjectData(o,devDraggingHandle);
                }
                else {devDraggingObject=-1;devDraggingHandle=-1;devDecalRotateActive=false;}
            }
            // Rain World DevInterface.TileObjectRepresentation: these three ExitSymbol objects
            // always carry a white 20x20 WORLD-PIXEL tile sprite (FSprite("pixel"), scale=20, alpha=.4),
            // snapped to Room.MiddleOfTile(pObj.pos). In the editor, ImGuiTileScale is already the
            // on-screen size of one 20px Rain World tile, so the overlay size must be exactly ts
            // (using 20*ts incorrectly made it 20 tiles wide/high).
            float exitTilePx=ts;
            for(int ei=0;ei<devTools.Objects.Count;ei++)
            {
                var eo=devTools.Objects[ei];if(!DevObjectViewportVisible(eo))continue;
                bool isExitSymbol=eo.Type.Equals("ExitSymbolShelter",StringComparison.OrdinalIgnoreCase) ||
                                  eo.Type.Equals("ExitSymbolAncientShelter",StringComparison.OrdinalIgnoreCase) ||
                                  eo.Type.Equals("ExitSymbolHidden",StringComparison.OrdinalIgnoreCase);
                if(!isExitSymbol)continue;
                float eop=DevObjectGizmoOpacity(eo);
                int etx=(int)MathF.Floor(eo.Pos.X/20f), ety=(int)MathF.Floor(eo.Pos.Y/20f);
                Vector2 etc=DevWorldToScreen(new Vector2(etx*20f+10f,ety*20f+10f),canvasMin);
                Vector2 eth=new Vector2(exitTilePx*.5f,exitTilePx*.5f);
                dl.AddRectFilled(etc-eth,etc+eth,DevAlpha(0x66FFFFFF,eop)); // vanilla alpha = .4, faded for non-current editor layers
            }

            // Selection-only shortcut assist: when any ExitSymbol* is selected, highlight every
            // real ShortcutEntrance tile in the runtime geometry. This disappears immediately
            // when selection moves to another object, matching the requested editing-only aid.
            if(devSelectedObject>=0 && devSelectedObject<devTools.Objects.Count)
            {
                var sel=devTools.Objects[devSelectedObject];
                bool exitSymbolSelected=sel.Type.Equals("ExitSymbolShelter",StringComparison.OrdinalIgnoreCase) ||
                                        sel.Type.Equals("ExitSymbolAncientShelter",StringComparison.OrdinalIgnoreCase) ||
                                        sel.Type.Equals("ExitSymbolHidden",StringComparison.OrdinalIgnoreCase);
                if(exitSymbolSelected)
                {
                    int roomW=RainWorldRoomSpace.RuntimeWidth(core.Document), roomH=RainWorldRoomSpace.RuntimeHeight(core.Document);
                    uint shortcutFill=0x5537D7FF, shortcutEdge=0xDDD7F3FF;
                    for(int sy=0;sy<roomH;sy++)for(int sx=0;sx<roomW;sx++)
                    {
                        if(RainWorldRoomSpace.RuntimeTerrainAt(core.Document,sx,sy)!=7)continue;
                        Vector2 c=DevWorldToScreen(new Vector2(sx*20f+10f,sy*20f+10f),canvasMin);
                        Vector2 half=new Vector2(exitTilePx*.5f,exitTilePx*.5f);
                        dl.AddRectFilled(c-half,c+half,shortcutFill);
                        dl.AddRect(c-half,c+half,shortcutEdge,0,ImDrawFlags.None,1.5f);
                    }
                    // Keep the selected ExitSymbol's own vanilla tile square clearly on top.
                    int tx=(int)MathF.Floor(sel.Pos.X/20f), ty=(int)MathF.Floor(sel.Pos.Y/20f);
                    Vector2 tc=DevWorldToScreen(new Vector2(tx*20f+10f,ty*20f+10f),canvasMin);
                    Vector2 thalf=new Vector2(exitTilePx*.5f,exitTilePx*.5f);
                    dl.AddRectFilled(tc-thalf,tc+thalf,0x66FFFFFF);
                    dl.AddRect(tc-thalf,tc+thalf,0xFFFFFFFF,0,ImDrawFlags.None,1.5f);
                }
            }

            // Watcher DevInterface.WeaverSpotRepresentation: loose Illustrations/weaver-outline.png,
            // SaturatedGold, anchor (.543307066,.9241517), preview rotated toward -handle, plus a
            // pixel direction line. This is a DevTools representation, so it is drawn only on Objects page.
            for(int wi=0;wi<devTools.Objects.Count;wi++)
            {
                var wo=devTools.Objects[wi];if(!wo.Type.Equals("WeaverSpot",StringComparison.OrdinalIgnoreCase))continue;
                Vector2 h=wo.Handle;if(h.LengthSquared()<.000001f)h=new Vector2(0,460);else h=Vector2.Normalize(h)*460f;
                float wop=DevObjectGizmoOpacity(wo);uint gold=DevAlpha(0xFF5EBAFF,wop); // saturated GoldRGB (clamped 2x) in ImGui ABGR
                DrawVanillaAtlasSpriteOriented(dl,canvasMin,"weaver-outline",wo.Pos,-Vector2.Normalize(h),1f,1f,.543307066f,.9241517f,gold);
                dl.AddLine(DevWorldToScreen(wo.Pos,canvasMin),DevWorldToScreen(wo.Pos+h,canvasMin),DevAlpha(0xFFFFFFFF,wop),1.5f);
            }

            // RVE-only SkyWhale path preview. SkyWhaleNodePath.BuildPath orders placed path nodes
            // greedily by owner.pos from the whale's current point, then advances the reference to
            // ClosestPointOnLineSegment(owner.pos, owner.pos + handlePos, previousPoint).  The game
            // does not draw this connector in-room; this lightweight line exists only so the editor
            // can show the route implied by the same assembly ordering without altering export data.
            {
                var whaleNodes=devTools.Objects.Where(o=>o.Type.Equals("SkyWhalePathfinding",StringComparison.OrdinalIgnoreCase)).ToList();
                if(whaleNodes.Count>=2)
                {
                    Vector2 start=whaleNodes[0].Pos;
                    var liveWhale=creatureRuntime.Creatures.FirstOrDefault(c=>c.Template?.Family=="SkyWhale"&&c.MainChunk!=null);
                    if(liveWhale?.MainChunk!=null)start=liveWhale.MainChunk.Pos;
                    var pool=new List<IntegratedDevToolsState.ObjectInstance>(whaleNodes);
                    var ordered=new List<IntegratedDevToolsState.ObjectInstance>(pool.Count);
                    Vector2 at=start;
                    while(pool.Count>0)
                    {
                        int best=0;float bestD=Vector2.Distance(at,pool[0].Pos);
                        for(int n=1;n<pool.Count;n++){float d=Vector2.Distance(at,pool[n].Pos);if(d<bestD){bestD=d;best=n;}}
                        var node=pool[best];pool.RemoveAt(best);ordered.Add(node);
                        Vector2 a=node.Pos,b=node.Pos+node.Handle,ab=b-a;float den=ab.LengthSquared();
                        float t=den>.000001f?Math.Clamp(Vector2.Dot(at-a,ab)/den,0f,1f):0f;at=a+ab*t;
                    }
                    Vector2 prev=start;
                    for(int n=0;n<ordered.Count;n++)
                    {
                        var node=ordered[n];Vector2 a=node.Pos,b=node.Pos+node.Handle,ab=b-a;float den=ab.LengthSquared();
                        float t=den>.000001f?Math.Clamp(Vector2.Dot(prev-a,ab)/den,0f,1f):0f;Vector2 q=a+ab*t;
                        float op=DevObjectGizmoOpacity(node);uint pathCol=DevAlpha(0xFF80FFFFu,Math.Max(.25f,op));
                        if(n>0 || liveWhale!=null)dl.AddLine(DevWorldToScreen(prev,canvasMin),DevWorldToScreen(q,canvasMin),pathCol,1.5f);
                        // Show the path segment itself too; this is what SkyWhalePathfindingData.ClosestPoint targets.
                        dl.AddLine(DevWorldToScreen(a,canvasMin),DevWorldToScreen(b,canvasMin),pathCol,1.1f);
                        prev=q;
                    }
                }
            }

            // RVE-only LocustCloud route preview. LocustSystem.RefreshCloudLineObjects sorts every
            // LocustCloud by owner.pos.x. CloudLine(x,heightFac,isCluster) then linearly interpolates
            // both owner.pos.y and ResizableObjectData.Rad (= handlePos.magnitude) between adjacent
            // nodes. This overlay shows that authored corridor directly without touching save/export.
            {
                var locustNodes=devTools.Objects
                    .Where(o=>o.Type.Equals("LocustCloud",StringComparison.OrdinalIgnoreCase))
                    .OrderBy(o=>o.Pos.X).ToList();
                if(locustNodes.Count>=2)
                {
                    float Rad(IntegratedDevToolsState.ObjectInstance o)
                        =>o.HasPrimaryHandle?o.Handle.Length():Math.Max(0f,o.Radius);
                    Vector2 CloudPoint(float x,float heightFac,bool cluster)
                    {
                        int index=1;
                        while(index<locustNodes.Count-1&&locustNodes[index].Pos.X<x)index++;
                        if(index>=locustNodes.Count)
                            return new Vector2(x,RainWorldRoomSpace.RuntimeHeight(core.Document)*20f-80f);
                        var a=locustNodes[index-1];var b=locustNodes[index];float dx=b.Pos.X-a.Pos.X;
                        // Vanilla has no duplicate-X guard and would divide by zero. Keep the editor
                        // visualization finite while preserving the same route for valid authored data.
                        float t=MathF.Abs(dx)>.000001f?(x-a.Pos.X)/dx:0f;
                        float y=a.Pos.Y+(b.Pos.Y-a.Pos.Y)*t;float ra=Rad(a),rb=Rad(b);float rad=ra+(rb-ra)*t;
                        if(cluster)rad=Math.Max(rad-128f,0f);
                        y+=(heightFac*2f-1f)*rad;
                        if(t<0f||t>1f)y+=Math.Max(t-1f,-t)*dx*.5f;
                        return new Vector2(x,y);
                    }

                    float minX=locustNodes[0].Pos.X,maxX=locustNodes[^1].Pos.X;
                    float maxOpacity=0f;foreach(var n in locustNodes)maxOpacity=Math.Max(maxOpacity,DevObjectGizmoOpacity(n));
                    float op=Math.Max(.2f,maxOpacity);
                    uint edgeCol=DevAlpha(0xFF54D7FFu,op*.65f);
                    uint centerCol=DevAlpha(0xFF80FFFFu,op);
                    uint swarmCol=DevAlpha(0xFF72A6FFu,op*.9f);
                    uint clusterCol=DevAlpha(0xFFA86CFFu,op*.45f);
                    int samples=Math.Clamp((int)MathF.Ceiling(Math.Max(1f,maxX-minX)/20f),2,512);
                    Vector2 lastTop=CloudPoint(minX,1f,false),lastMid=CloudPoint(minX,.5f,false),lastBottom=CloudPoint(minX,0f,false);
                    Vector2 lastClusterTop=CloudPoint(minX,1f,true),lastClusterBottom=CloudPoint(minX,0f,true);
                    for(int j=1;j<=samples;j++)
                    {
                        float ft=j/(float)samples;float x=minX+(maxX-minX)*ft;
                        Vector2 top=CloudPoint(x,1f,false),mid=CloudPoint(x,.5f,false),bottom=CloudPoint(x,0f,false);
                        Vector2 clusterTop=CloudPoint(x,1f,true),clusterBottom=CloudPoint(x,0f,true);
                        dl.AddLine(DevWorldToScreen(lastTop,canvasMin),DevWorldToScreen(top,canvasMin),edgeCol,1.15f);
                        dl.AddLine(DevWorldToScreen(lastMid,canvasMin),DevWorldToScreen(mid,canvasMin),centerCol,1.55f);
                        // SpawnSwarms() starts a swarm at CloudLine(target.x,0,false), so make the
                        // bottom authored line slightly stronger than the upper envelope.
                        dl.AddLine(DevWorldToScreen(lastBottom,canvasMin),DevWorldToScreen(bottom,canvasMin),swarmCol,1.45f);
                        if((lastClusterTop-lastClusterBottom).LengthSquared()>.25f||(clusterTop-clusterBottom).LengthSquared()>.25f)
                        {
                            dl.AddLine(DevWorldToScreen(lastClusterTop,canvasMin),DevWorldToScreen(clusterTop,canvasMin),clusterCol,.9f);
                            dl.AddLine(DevWorldToScreen(lastClusterBottom,canvasMin),DevWorldToScreen(clusterBottom,canvasMin),clusterCol,.9f);
                        }
                        lastTop=top;lastMid=mid;lastBottom=bottom;lastClusterTop=clusterTop;lastClusterBottom=clusterBottom;
                    }
                    // CloudLocust starts and accelerates toward +X in source; tiny route arrows make
                    // the authored travel direction readable without pretending to simulate Perlin motion.
                    float arrowStep=220f;
                    for(float x=minX+arrowStep*.5f;x<maxX;x+=arrowStep)
                    {
                        Vector2 p0=CloudPoint(x-.1f,.5f,false),p1=CloudPoint(x+.1f,.5f,false);Vector2 d=p1-p0;
                        if(d.LengthSquared()<.000001f)d=Vector2.UnitX;else d=Vector2.Normalize(d);
                        Vector2 n=new(-d.Y,d.X),tip=CloudPoint(x,.5f,false),tail=tip-d*16f;
                        Vector2 a=tip-d*7f+n*5f,b=tip-d*7f-n*5f;
                        dl.AddLine(DevWorldToScreen(tail,canvasMin),DevWorldToScreen(tip,canvasMin),centerCol,1.2f);
                        dl.AddLine(DevWorldToScreen(a,canvasMin),DevWorldToScreen(tip,canvasMin),centerCol,1.2f);
                        dl.AddLine(DevWorldToScreen(b,canvasMin),DevWorldToScreen(tip,canvasMin),centerCol,1.2f);
                    }
                }
            }
            void DrawOneDevObjectGizmo(IntegratedDevToolsState.ObjectInstance o,int i,bool ghost)
            {
                if(o==null)return;
                if(!ghost&&!DevObjectViewportVisible(o))return;
                Vector2 p=DevWorldToScreen(o.Pos,canvasMin);
                float layerOpacity=ghost?.28f:DevObjectGizmoOpacity(o);
                bool listHover=!ghost&&ReferenceEquals(o,devHoveredPlacedObjectList);
                // ImGui color is ABGR. 0xFF00A5FF = RGB(255,165,0), orange.
                uint baseCol=ghost?0xFFFFFFFFu:(listHover?0xFF00A5FFu:(ReferenceEquals(o,devIsolatedObject)?0xFF45E06Bu:(i==devSelectedObject?0xFFFFFFFFu:0xFF54D7FFu)));
                uint col=DevAlpha(baseCol,layerOpacity);
                dl.AddCircleFilled(p,4.5f,col);dl.AddLine(p-new Vector2(7,0),p+new Vector2(7,0),col,1.5f);dl.AddLine(p-new Vector2(0,7),p+new Vector2(0,7),col,1.5f);
                if(!ghost&&DevObjectInCurrentLayer(o))Hover(p,"Position");
                if(o.HasPrimaryHandle)
                {
                    Vector2 primaryOrigin=o.Pos;
                    if(o.Type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase) && o.HandleNames!=null)
                    {
                        int bi=Array.FindIndex(o.HandleNames,n=>n.Equals("brushHandlePos",StringComparison.OrdinalIgnoreCase));
                        if(bi>=0&&bi<o.Handles.Length)primaryOrigin+=o.Handles[bi];
                    }
                    Vector2 primaryScreen=DevWorldToScreen(primaryOrigin,canvasMin);
                    Vector2 hp=DevWorldToScreen(primaryOrigin+o.Handle,canvasMin);
                    var primaryStyle=o.Type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase)?VanillaObjectGizmoManifest.PrimaryVisual.Ring:VanillaObjectGizmoManifest.Primary(o.Type,o.Representation,true);
                    if(primaryStyle==VanillaObjectGizmoManifest.PrimaryVisual.Ring)
                    {
                        float r=o.Handle.Length()/20f*ts;
                        dl.AddCircle(primaryScreen,r,col,48,1.5f);
                    }
                    else if(primaryStyle==VanillaObjectGizmoManifest.PrimaryVisual.GridRect)
                    {
                        // GridRectObjectData.Rect uses floor(min/max world tile coordinates), and the
                        // representation draws the far edge one tile beyond the max cell.
                        float ax=MathF.Floor(MathF.Min(o.Pos.X,o.Pos.X+o.Handle.X)/20f)*20f;
                        float ay=MathF.Floor(MathF.Min(o.Pos.Y,o.Pos.Y+o.Handle.Y)/20f)*20f;
                        float bx=(MathF.Floor(MathF.Max(o.Pos.X,o.Pos.X+o.Handle.X)/20f)+1f)*20f;
                        float by=(MathF.Floor(MathF.Max(o.Pos.Y,o.Pos.Y+o.Handle.Y)/20f)+1f)*20f;
                        Vector2 a=DevWorldToScreen(new Vector2(ax,ay),canvasMin);
                        Vector2 b=DevWorldToScreen(new Vector2(bx,by),canvasMin);
                        dl.AddRect(new Vector2(MathF.Min(a.X,b.X),MathF.Min(a.Y,b.Y)),new Vector2(MathF.Max(a.X,b.X),MathF.Max(a.Y,b.Y)),col,0,ImDrawFlags.None,1.5f);
                    }
                    dl.AddLine(primaryScreen,hp,col,1.5f);dl.AddCircleFilled(hp,5.5f,col);
                    if(!ghost&&DevObjectInCurrentLayer(o))Hover(hp,VanillaObjectGizmoManifest.HoverLabel(o.Type,o.Representation,null,true));
                }
                if(o.Handles!=null && o.Handles.Length>0)
                {
                    if(VanillaObjectGizmoManifest.IsQuad(o.Type,o.Representation) && o.Handles.Length>=3)
                    {
                        Vector2 h0=DevWorldToScreen(o.Pos+o.Handles[0],canvasMin);
                        Vector2 h1=DevWorldToScreen(o.Pos+o.Handles[1],canvasMin);
                        Vector2 h2=DevWorldToScreen(o.Pos+o.Handles[2],canvasMin);
                        dl.AddLine(p,h0,col,1.2f);dl.AddLine(h0,h1,col,1.2f);dl.AddLine(h1,h2,col,1.2f);dl.AddLine(h2,p,col,1.2f);
                    }
                    else
                    {
                        int H(string name)=>o.HandleNames==null?-1:Array.FindIndex(o.HandleNames,n=>n.Equals(name,StringComparison.OrdinalIgnoreCase));
                        Vector2 HS(int h)=>DevWorldToScreen(o.Pos+o.Handles[h],canvasMin);
                        void LineHandles(int a,int b){if(a>=0&&b>=0)dl.AddLine(HS(a),HS(b),col,1.2f);}
                        bool topologyHandled=false;
                        if(o.Type.Equals("TerrainHandle",StringComparison.OrdinalIgnoreCase))
                        {
                            int l=H("leftOffset"),r=H("rightOffset"),b=H("backHeight");if(l>=0)dl.AddLine(p,HS(l),col,1.2f);if(r>=0)dl.AddLine(p,HS(r),col,1.2f);if(b>=0){dl.AddLine(p,HS(b),col,1.2f);Vector2 bb=HS(b);dl.AddLine(bb-new Vector2(10,0),bb+new Vector2(10,0),col,2f);}topologyHandled=true;
                        }
                        else if(o.Type.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase))
                        {
                            int pb=H("splinePosB"),ha=H("splineHandleA"),hb=H("splineHandleB"),bot=H("splineBottom");if(ha>=0)dl.AddLine(p,HS(ha),col,1.1f);if(pb>=0&&hb>=0)dl.AddLine(HS(pb),HS(hb),col,1.1f);if(bot>=0)dl.AddLine(p,HS(bot),col,1.1f);
                            var mids=new List<(int point,int center)>();for(int h=0;h<o.HandleNames.Length;h++)if(o.HandleNames[h].StartsWith("splineMid:",StringComparison.OrdinalIgnoreCase)&&int.TryParse(o.HandleNames[h].AsSpan("splineMid:".Length),out int mi))mids.Add((mi,h));mids.Sort((a,b)=>a.point.CompareTo(b.point));
                            foreach(var m in mids){int a=H($"splineMid1:{m.point}"),b=H($"splineMid2:{m.point}");if(a>=0)LineHandles(m.center,a);if(b>=0)LineHandles(m.center,b);}
                            if(RainWorldTerrainRuntime.TryParseSpline(o.RawData,out var spline))
                            {
                                foreach(var bz in RainWorldTerrainRuntime.GetBeziers(spline,o.Pos)){int ns=Math.Max(2,(int)(TerrainBezierLength(bz)/5f));Vector2 last=DevWorldToScreen(RainWorldTerrainRuntime.Eval(bz,0),canvasMin);for(int z=1;z<=ns;z++){Vector2 cur=DevWorldToScreen(RainWorldTerrainRuntime.Eval(bz,z/(float)ns),canvasMin);dl.AddLine(last,cur,col,1.5f);last=cur;}}
                                if(o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase)){Vector2 down=new(0,-spline.Bottom);foreach(var bz0 in RainWorldTerrainRuntime.GetBeziers(spline,o.Pos)){var bz=bz0;bz.A+=down;bz.HA+=down;bz.B+=down;bz.HB+=down;int ns=Math.Max(2,(int)(TerrainBezierLength(bz)/5f));Vector2 last=DevWorldToScreen(RainWorldTerrainRuntime.Eval(bz,0),canvasMin);for(int z=1;z<=ns;z++){Vector2 cur=DevWorldToScreen(RainWorldTerrainRuntime.Eval(bz,z/(float)ns),canvasMin);dl.AddLine(last,cur,col,1.2f);last=cur;}}}
                                else if(pb>=0&&bot>=0){Vector2 a=o.Pos+o.Handles[bot],end=o.Pos+o.Handles[pb],corner=new(end.X,a.Y);dl.AddLine(DevWorldToScreen(end,canvasMin),DevWorldToScreen(corner,canvasMin),col,1.2f);dl.AddLine(DevWorldToScreen(a,canvasMin),DevWorldToScreen(corner,canvasMin),col,1.2f);}
                            }
                            topologyHandled=true;
                        }
                        else if(o.Type.Equals("SuperSlope",StringComparison.OrdinalIgnoreCase)&&o.HasPrimaryHandle)
                        {
                            int bot=H("bottom");float thick=bot>=0?Math.Max(10f,-o.Handles[bot].Y):20f;Vector2 a=o.Pos,b=o.Pos+o.Handle,c=b-new Vector2(0,thick),d=o.Pos-new Vector2(0,thick);dl.AddLine(DevWorldToScreen(a,canvasMin),DevWorldToScreen(d,canvasMin),col,1.2f);dl.AddLine(DevWorldToScreen(b,canvasMin),DevWorldToScreen(c,canvasMin),col,1.2f);dl.AddLine(DevWorldToScreen(d,canvasMin),DevWorldToScreen(c,canvasMin),col,1.2f);if(bot>=0)dl.AddLine(p,HS(bot),col,1.1f);topologyHandled=true;
                        }
                        else if(o.Type.Equals("TerrainGrassPatch",StringComparison.OrdinalIgnoreCase))
                        {
                            // Watcher.AxisHandle.Update() draws sprite[1] from the representation origin to the
                            // full axis-handle position (axis value + lane offset). The old RVE overlay suppressed
                            // those guide lines entirely, leaving eight detached handles with no readable topology.
                            for(int h=0;h<o.Handles.Length;h++)
                                dl.AddLine(p,HS(h),col,1.0f);
                            topologyHandled=true;
                        }
                        else if(o.Type.Equals("WallLight",StringComparison.OrdinalIgnoreCase))
                        {
                            int up=H("up"),right=H("right"),one=H("one");
                            if(up>=0)dl.AddLine(p,HS(up),col,1.2f);if(right>=0)dl.AddLine(p,HS(right),col,1.2f);LineHandles(right,one);topologyHandled=true;
                        }
                        else if(o.Type.Equals("AetherRainbow",StringComparison.OrdinalIgnoreCase))
                        {
                            foreach(string root in new[]{"start","arch","end"})
                            {
                                int r=H(root);if(r>=0)dl.AddLine(p,HS(r),col,1.2f);
                                int d=H(root+"Depth@"+root),w=H(root+"Width@"+root);LineHandles(r,d);LineHandles(r,w);
                            }
                            topologyHandled=true;
                        }
                        else if(o.Type.Equals("MudPit",StringComparison.OrdinalIgnoreCase) && o.HasPrimaryHandle)
                        {
                            // DevInterface.MudPitRepresentation.Refresh: draw the four rectangle edges from
                            // pObj.pos to pObj.pos+handlePos. Primary Resizeable line is hidden in vanilla.
                            Vector2 a=o.Pos,b=o.Pos+new Vector2(0,o.Handle.Y),c=o.Pos+o.Handle,d=o.Pos+new Vector2(o.Handle.X,0);
                            dl.AddLine(DevWorldToScreen(a,canvasMin),DevWorldToScreen(b,canvasMin),col,1.2f);
                            dl.AddLine(DevWorldToScreen(b,canvasMin),DevWorldToScreen(c,canvasMin),col,1.2f);
                            dl.AddLine(DevWorldToScreen(c,canvasMin),DevWorldToScreen(d,canvasMin),col,1.2f);
                            dl.AddLine(DevWorldToScreen(d,canvasMin),DevWorldToScreen(a,canvasMin),col,1.2f);
                            int ds=H("decalSize");if(ds>=0)dl.AddLine(p,HS(ds),col,1.0f);
                            topologyHandled=true;
                        }
                        else if(o.Type.Equals("WaterCurrent",StringComparison.OrdinalIgnoreCase) && o.HasPrimaryHandle)
                        {
                            int wh=H("width");Vector2 dir=o.Handle.LengthSquared()>0.0001f?Vector2.Normalize(o.Handle):Vector2.UnitY;
                            Vector2 perp=new Vector2(-dir.Y,dir.X);float half=wh>=0?MathF.Abs(Vector2.Dot(o.Handles[wh],perp)):50f;
                            Vector2 a=o.Pos+perp*half,b=o.Pos-perp*half,c=o.Pos+o.Handle-perp*half,d=o.Pos+o.Handle+perp*half;
                            dl.AddLine(DevWorldToScreen(a,canvasMin),DevWorldToScreen(b,canvasMin),col,1.2f);
                            dl.AddLine(DevWorldToScreen(b,canvasMin),DevWorldToScreen(c,canvasMin),col,1.2f);
                            dl.AddLine(DevWorldToScreen(c,canvasMin),DevWorldToScreen(d,canvasMin),col,1.2f);
                            dl.AddLine(DevWorldToScreen(d,canvasMin),DevWorldToScreen(a,canvasMin),col,1.2f);
                            int vh=H("velocity");if(vh>=0)dl.AddLine(p,HS(vh),listHover?col:DevAlpha(0xFFFF8080,layerOpacity),1.2f);topologyHandled=true;
                        }
                        else if(o.Type.Equals("AirPocket",StringComparison.OrdinalIgnoreCase) && o.HasPrimaryHandle)
                        {
                            Vector2 a=o.Pos,b=o.Pos+new Vector2(0,o.Handle.Y),c=o.Pos+o.Handle,d=o.Pos+new Vector2(o.Handle.X,0);
                            dl.AddLine(DevWorldToScreen(a,canvasMin),DevWorldToScreen(b,canvasMin),col,1.2f);dl.AddLine(DevWorldToScreen(b,canvasMin),DevWorldToScreen(c,canvasMin),col,1.2f);
                            dl.AddLine(DevWorldToScreen(c,canvasMin),DevWorldToScreen(d,canvasMin),col,1.2f);dl.AddLine(DevWorldToScreen(d,canvasMin),DevWorldToScreen(a,canvasMin),col,1.2f);
                            int wl=H("waterLevel");if(wl>=0){Vector2 y=o.Pos+o.Handles[wl];dl.AddLine(DevWorldToScreen(y,canvasMin),DevWorldToScreen(y+new Vector2(o.Handle.X,0),canvasMin),listHover?col:DevAlpha(0xFFFFFF00,layerOpacity),1.4f);}topologyHandled=true;
                        }
                        else if(o.Type.Equals("UrbanLife",StringComparison.OrdinalIgnoreCase))
                        {
                            int d=H("direction"),sc=H("scale");LineHandles(d,sc);topologyHandled=true;
                        }
                        else if(o.Type.Equals("UrbanLifePath",StringComparison.OrdinalIgnoreCase))
                        {
                            LineHandles(H("pointA"),H("pointB"));int sc=H("scale");if(sc>=0)dl.AddLine(p,HS(sc),col,1.2f);topologyHandled=true;
                        }
                        else if(o.Type.Equals("FloatingDebris",StringComparison.OrdinalIgnoreCase))
                        {
                            var cps=new List<(int point,int handle)>();
                            for(int h=0;h<o.HandleNames.Length;h++)if(o.HandleNames[h].StartsWith("cp:",StringComparison.OrdinalIgnoreCase)&&int.TryParse(o.HandleNames[h].AsSpan(3),out int pi))cps.Add((pi,h));
                            cps.Sort((a,b)=>a.point.CompareTo(b.point));for(int c=0;c<cps.Count-1;c++)LineHandles(cps[c].handle,cps[c+1].handle);
                            foreach(var cp in cps)for(int h=0;h<o.HandleNames.Length;h++)if(o.HandleNames[h].EndsWith(":"+cp.point,StringComparison.OrdinalIgnoreCase)&&h!=cp.handle)LineHandles(cp.handle,h);
                            topologyHandled=true;
                        }
                        else if(o.Type.Equals("LobeTree",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("KarmaFlowerPatch",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase))
                        {
                            // Their extra handles are plain Handle nodes. Vanilla does not draw an origin-to-handle line.
                            topologyHandled=true;
                        }
                        if(!topologyHandled)foreach(var h in o.Handles){Vector2 hp2=DevWorldToScreen(o.Pos+h,canvasMin);dl.AddLine(p,hp2,col,1.2f);}
                    }
                    for(int h=0;h<o.Handles.Length;h++)
                    {
                        Vector2 hp2=DevWorldToScreen(o.Pos+o.Handles[h],canvasMin);string hn=o.HandleNames!=null&&h<o.HandleNames.Length?o.HandleNames[h]:"";
                        var axisVisual=WatcherAxisHandleFor(o,h);
                        if(axisVisual!=WatcherAxisHandleVisual.None)
                        {
                            bool hov=!ghost&&inside&&Vector2.Distance(mouse,hp2)<10f;
                            bool drag=!ghost&&devDraggingObject==i&&devDraggingHandle==h+1;
                            uint hc=DevAlpha(drag?0xFFFF0000u:hov?0xFF0000FFu:listHover?0xFF00A5FFu:0xFFFFFFFFu,layerOpacity); // Direct gizmo interaction wins; list hover is orange otherwise.
                            DrawWatcherTwinArrow(dl,hp2,axisVisual,hc);
                        }
                        else dl.AddCircleFilled(hp2,5.5f,col);
                        if(!ghost&&DevObjectInCurrentLayer(o))Hover(hp2,VanillaObjectGizmoManifest.HoverLabel(o.Type,o.Representation,hn,false,h));
                    }
                    if(!ghost&&TryGetCustomDecalRotationGizmo(o,canvasMin,out var rotateStem,out var rotateKnob))
                    {
                        bool hov=inside&&Vector2.Distance(mouse,rotateKnob)<11f;
                        bool drag=devDraggingObject==i&&devDraggingHandle==DevCustomDecalRotationHandle;
                        uint rc=DevAlpha(drag?0xFFFF0000u:hov?0xFF0000FFu:listHover?0xFF00A5FFu:0xFFFFFFFFu,layerOpacity);
                        dl.AddLine(rotateStem,rotateKnob,rc,1.5f);dl.AddCircle(rotateKnob,8f,rc,20,2f);dl.AddCircleFilled(rotateKnob,2.5f,rc);
                        if(DevObjectInCurrentLayer(o))Hover(rotateKnob,"Rotate decal");
                    }
                }
            
            }
            // Shift + drag on ANY gizmo control leaves the complete original representation
            // underneath: origin, primary handle, every secondary handle and all topology lines.
            if(devGhostActive&&devGhostSnapshot!=null&&ImGui.GetIO().KeyShift)DrawOneDevObjectGizmo(devGhostSnapshot,-1,true);
            for(int i=0;i<devTools.Objects.Count;i++)DrawOneDevObjectGizmo(devTools.Objects[i],i,false);
            // Placed creature visuals are now composited into the runtime camera as static PNG previews
            // with Foreground occlusion. Do not paste the old live creature overlay on top here.
        }
        else if(devTools.Page==2)
        {
            // SoundPage viewport editing follows the supplied Rain World DevInterface classes:
            // DirectionalSoundHandle lives on a 500x300 ellipse around (683,384); SpotSoundHandle
            // owns the source point and Rad_Handle. The blue point is editor-only: it simulates
            // RoomCamera's listener position for live attenuation/pan/Doppler preview.
            EnsureDevSoundListener();
            if(devSelectedSound>=devTools.Sounds.Count)devSelectedSound=devTools.Sounds.Count-1;

            Vector2 listenerScreen=DevWorldToScreen(devSoundListenerPos,canvasMin);
            bool listenerHover=inside&&Vector2.Distance(mouse,listenerScreen)<=11f;
            // Vanilla DirectionalSoundHandle is DevUI/page-space, not room-world-space. Preserve
            // the 1366x768 coordinate system and letterbox it into the editor canvas.
            float soundPageScale=Math.Max(.0001f,Math.Min(canvasSize.X/1366f,canvasSize.Y/768f));
            Vector2 soundPageOrigin=canvasMin+(canvasSize-new Vector2(1366f,768f)*soundPageScale)*.5f;
            Vector2 SoundPageToScreen(Vector2 page)=>soundPageOrigin+new Vector2(page.X*soundPageScale,(768f-page.Y)*soundPageScale);
            Vector2 SoundScreenToPage(Vector2 screen)=>new Vector2((screen.X-soundPageOrigin.X)/soundPageScale,768f-(screen.Y-soundPageOrigin.Y)/soundPageScale);

            if(inside&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                devSoundListenerDragging=false;devDraggingSound=-1;devDraggingSoundHandle=-1;
                if(listenerHover)devSoundListenerDragging=true;
                else
                {
                    // Handles first, then source points. This mirrors the practical DevTools
                    // interaction and prevents the Spot source from swallowing its Rad_Handle.
                    for(int i=devTools.Sounds.Count-1;i>=0&&devDraggingSound<0;i--)
                    {
                        var snd=devTools.Sounds[i];
                        if(snd.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
                        {
                            Vector2 hp=DevWorldToScreen(snd.Pos+snd.RadHandle,canvasMin);
                            if(Vector2.Distance(mouse,hp)<=11f){devDraggingSound=i;devDraggingSoundHandle=1;devSelectedSound=i;}
                        }
                        else if(snd.Type.Equals("Directional",StringComparison.OrdinalIgnoreCase))
                        {
                            Vector2 d=snd.Direction.LengthSquared()<.000001f?new Vector2(0f,-1f):Vector2.Normalize(snd.Direction);
                            Vector2 hp=SoundPageToScreen(new Vector2(683f,384f)+new Vector2(d.X*500f,d.Y*300f));
                            if(Vector2.Distance(mouse,hp)<=14f){devDraggingSound=i;devDraggingSoundHandle=2;devSelectedSound=i;}
                        }
                    }
                    for(int i=devTools.Sounds.Count-1;i>=0&&devDraggingSound<0;i--)
                    {
                        var snd=devTools.Sounds[i];
                        if(!snd.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))continue;
                        Vector2 p=DevWorldToScreen(snd.Pos,canvasMin);
                        if(Vector2.Distance(mouse,p)<=11f){devDraggingSound=i;devDraggingSoundHandle=0;devSelectedSound=i;}
                    }
                }
            }

            if(ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if(devSoundListenerDragging)
                {
                    devSoundListenerPos=DevScreenToWorld(mouse,canvasMin);
                }
                else if(devDraggingSound>=0&&devDraggingSound<devTools.Sounds.Count)
                {
                    var snd=devTools.Sounds[devDraggingSound];
                    Vector2 world=DevScreenToWorld(mouse,canvasMin);
                    if(devDraggingSoundHandle==0&&snd.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
                    {
                        snd.Pos=world;devTools.Touch();
                    }
                    else if(devDraggingSoundHandle==1&&snd.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
                    {
                        snd.RadHandle=world-snd.Pos;snd.Range=snd.RadHandle.Length();devTools.Touch();
                    }
                    else if(devDraggingSoundHandle==2&&snd.Type.Equals("Directional",StringComparison.OrdinalIgnoreCase))
                    {
                        Vector2 page=SoundScreenToPage(mouse);
                        Vector2 delta=page-new Vector2(683f,384f);
                        if(delta.LengthSquared()>.000001f){snd.Direction=Vector2.Normalize(delta);devTools.Touch();}
                    }
                }
            }
            else
            {
                devSoundListenerDragging=false;devDraggingSound=-1;devDraggingSoundHandle=-1;
            }

            if(devSoundPreview.IsPlaying)
                devSoundPreview.Sync(devTools.Sounds,DevResolveAmbientSoundPath,devSoundListenerPos,Math.Max(0f,ImGui.GetIO().DeltaTime),DevSoundUnderWaterEffect());

            for(int i=0;i<devTools.Sounds.Count;i++)
            {
                var snd=devTools.Sounds[i];bool selected=i==devSelectedSound;
                uint col=selected?0xFF5FE7A1u:0xDDA9DB85u;
                if(snd.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
                {
                    Vector2 p=DevWorldToScreen(snd.Pos,canvasMin);
                    Vector2 hp=DevWorldToScreen(snd.Pos+snd.RadHandle,canvasMin);
                    float radWorld=Math.Max(0f,snd.RadHandle.Length());
                    float taperWorld=radWorld+(radWorld*2f+1000f)*Math.Clamp(snd.Taper,0f,1f);
                    Vector2 taperP=DevWorldToScreen(snd.Pos+new Vector2(taperWorld,0f),canvasMin);
                    float taperScreen=Vector2.Distance(p,taperP);
                    float radScreen=Vector2.Distance(p,hp);
                    if(taperScreen>0f)dl.AddCircle(p,taperScreen,selected?0x4490D7FFu:0x2877BBDD,64,1.1f);
                    if(radScreen>0f)dl.AddCircle(p,radScreen,col,64,1.7f);
                    dl.AddLine(p,hp,col,1.25f);
                    dl.AddCircleFilled(p,selected?6.3f:5.2f,col);
                    dl.AddCircleFilled(hp,selected?5.4f:4.4f,col);
                    if(inside&&Vector2.Distance(mouse,p)<=11f)Hover(p,$"Spot sound: {snd.Sample}\nDrag source position");
                    if(inside&&Vector2.Distance(mouse,hp)<=11f)Hover(hp,$"Spot radius: {radWorld:0.0}\nDrag radius handle");
                }
                else if(snd.Type.Equals("Directional",StringComparison.OrdinalIgnoreCase))
                {
                    Vector2 d=snd.Direction.LengthSquared()<.000001f?new Vector2(0f,-1f):Vector2.Normalize(snd.Direction);
                    Vector2 centerPage=new(683f,384f);
                    Vector2 handlePage=centerPage+new Vector2(d.X*500f,d.Y*300f);
                    Vector2 hp=SoundPageToScreen(handlePage);
                    // DirectionalSoundHandle.Refresh draws the pixel line to its parent AmbientSoundPanel.
                    dl.AddLine(hp,SoundPageToScreen(snd.PanelPos),selected?0x5577D5FFu:0x3377AACC,1.0f);
                    // TriangleMesh vertices from the Assembly: v=-direction, +20/-10 +/- perp*10.
                    Vector2 v=-d,perp=new(-v.Y,v.X);
                    Vector2 a=SoundPageToScreen(handlePage+v*20f);
                    Vector2 b=SoundPageToScreen(handlePage-v*10f-perp*10f);
                    Vector2 c=SoundPageToScreen(handlePage-v*10f+perp*10f);
                    dl.AddTriangleFilled(a,b,c,col);
                    dl.AddCircle(hp,selected?8f:6f,col,24,1.2f);
                    if(inside&&Vector2.Distance(mouse,hp)<=14f)Hover(hp,$"Directional sound: {snd.Sample}\nDrag direction handle");
                }
            }

            // Editor-only listener marker. ImGui uses ABGR; 0xFFFF0000 is pure blue.
            listenerScreen=DevWorldToScreen(devSoundListenerPos,canvasMin);
            dl.AddCircleFilled(listenerScreen,devSoundListenerDragging?7.5f:6.5f,0xFFFF0000u);
            if(listenerHover)Hover(listenerScreen,"Simulated player / sound listener\nDrag to test radial audio");
        }
        else if(devTools.Page==3)
        {
            if(devSelectedTrigger>=devTools.Triggers.Count)devSelectedTrigger=devTools.Triggers.Count-1;
            // Only SpotTrigger owns a room-space position/radius in vanilla. Region bump and
            // other trigger types are event conditions, not fake circles in the room viewport.
            if(inside&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                devDraggingTrigger=-1;devDraggingTriggerHandle=-1;
                for(int i=devTools.Triggers.Count-1;i>=0;i--)
                {
                    var t=devTools.Triggers[i];if(!t.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))continue;
                    Vector2 hp=DevWorldToScreen(t.Pos+t.RadiusHandle,canvasMin);
                    if(Vector2.Distance(mouse,hp)<=11f){devSelectedTrigger=i;devDraggingTrigger=i;devDraggingTriggerHandle=1;break;}
                }
                for(int i=devTools.Triggers.Count-1;i>=0&&devDraggingTrigger<0;i--)
                {
                    var t=devTools.Triggers[i];if(!t.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))continue;
                    Vector2 p=DevWorldToScreen(t.Pos,canvasMin);
                    if(Vector2.Distance(mouse,p)<=11f){devSelectedTrigger=i;devDraggingTrigger=i;devDraggingTriggerHandle=0;break;}
                }
            }
            if(ImGui.IsMouseDown(ImGuiMouseButton.Left)&&devDraggingTrigger>=0&&devDraggingTrigger<devTools.Triggers.Count)
            {
                var t=devTools.Triggers[devDraggingTrigger];Vector2 w=DevScreenToWorld(mouse,canvasMin);
                if(devDraggingTriggerHandle==0)t.Pos=w;
                else if(devDraggingTriggerHandle==1){t.RadiusHandle=w-t.Pos;t.Radius=t.RadiusHandle.Length();}
                devTools.Touch();
            }
            else if(!ImGui.IsMouseDown(ImGuiMouseButton.Left)){devDraggingTrigger=-1;devDraggingTriggerHandle=-1;}
            for(int i=0;i<devTools.Triggers.Count;i++)
            {
                var t=devTools.Triggers[i];if(!t.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))continue;
                bool sel=i==devSelectedTrigger;Vector2 p=DevWorldToScreen(t.Pos,canvasMin),hp=DevWorldToScreen(t.Pos+t.RadiusHandle,canvasMin);
                float r=Vector2.Distance(p,hp);uint col=sel?0xFF6AD5FFu:0xCC8A7CFFu;
                if(r>0f)dl.AddCircle(p,r,col,64,sel?2.2f:1.5f);dl.AddLine(p,hp,col,1.2f);dl.AddCircleFilled(p,sel?6.5f:5f,col);dl.AddCircleFilled(hp,sel?5.5f:4.5f,col);
                if(inside&&Vector2.Distance(mouse,p)<=11f)Hover(p,"Spot trigger position\nDrag to move trigger");
                if(inside&&Vector2.Distance(mouse,hp)<=11f)Hover(hp,$"Spot trigger radius: {t.RadiusHandle.Length():0.0}\nDrag radius handle");
            }
        }
        dl.PopClipRect();
        if(devGizmoHover!=null && devDraggingHandle==-1 && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            RexImGui.BeginTooltip();ImGui.TextUnformatted(devGizmoHover);ImGui.EndTooltip();
        }
    }

    private static void DrawPlacedCreatureRuntimeOverlay(ImDrawListPtr dl,Vector2 canvasMin)
    {
        foreach(var c in creatureRuntime.Creatures)
        {
            if(!c.IsPlacedObjectSpawn||!RainWorldPlacedObjectRuntimeRenderer.PreviewObjectVisible(c.SourcePlacedObject))continue;
            if(c.PlacedVanilla!=null)DrawPlacedVanillaCreature(dl,c,canvasMin);
            else if(c.SourcePlacedObjectType.Equals("DeadVultureGrub",StringComparison.OrdinalIgnoreCase)&&c.Chunks.Count>=3)DrawDeadVultureGrubRuntime(dl,c,canvasMin);
            else if(c.SourcePlacedObjectType.Equals("HRGuard",StringComparison.OrdinalIgnoreCase)&&c.Chunks.Count>=5){DrawTempleGuardRuntime(dl,c,canvasMin);DrawHRGuardRuntime(dl,c,canvasMin);}
            else if(c.SourcePlacedObjectType.Equals("TempleGuard",StringComparison.OrdinalIgnoreCase)&&c.Chunks.Count>=5)DrawTempleGuardRuntime(dl,c,canvasMin);
        }
    }

    private static void DrawDeadVultureGrubRuntime(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin)
    {
        // Literal VultureGrubGraphics port for the dead placed-object case.
        // Vanilla has NO body PNG: MeshSprite is TriangleMesh.MakeLongMesh(6), Head/HeadFlaps
        // use Futile's built-in pixel, and EyeSprite uses the real Futile atlas element tinyStar.
        // DeadVultureGrub is the same realized VultureGrub with VultureGrubState.Die(), so
        // deadColor=1, no laser/flash, no conscious flap animation, and BitesLeft remains 3.
        if(c.Chunks.Count<3)return;
        Vector2 ch0=c.Chunks[0].Pos, ch1=c.Chunks[1].Pos, ch2=c.Chunks[2].Pos;
        Vector2 Dir(Vector2 a,Vector2 b){Vector2 d=b-a;float l=d.Length();return l>.00001f?d/l:Vector2.Zero;}
        Vector2 Perp(Vector2 v)=>new Vector2(-v.Y,v.X);
        Vector2 LerpV(Vector2 a,Vector2 b,float t)=>a+(b-a)*t;
        Vector2 Bezier(Vector2 A,Vector2 cA,Vector2 B,Vector2 cB,float f)
        {
            Vector2 m=LerpV(cA,cB,f);cA=LerpV(A,cA,f);cB=LerpV(cB,B,f);cA=LerpV(cA,m,f);cB=LerpV(m,cB,f);return LerpV(cA,cB,f);
        }
        Vector2 Bez(Vector2 A,Vector2 B,Vector2 C,float f)
        {
            return f<.5f?Bezier(A,(A+C)/2f,C,C+Dir(B,A)*Vector2.Distance(A,C)/4f,f):Bezier(C,C+Dir(A,B)*Vector2.Distance(C,B)/2f,B,(B+C)/2f,f);
        }

        // VultureGrub.ChunkInOrder(): 0->bodyChunks[1], 1->bodyChunks[0], 2->bodyChunks[2].
        Vector2 p2_1=ch1;
        Vector2 b1=p2_1+Dir(ch0,p2_1)*5f;
        Vector2 bodyCenter=ch0;
        Vector2 tail=ch2;
        Vector2 headPos=b1; // swallowed==0 for a dead placed grub
        Vector2 B=tail+Dir(bodyCenter,tail)*5f;
        Vector2 headBaseDir=Dir(b1,Bez(b1,B,bodyCenter,.1f));
        Vector2 v=headBaseDir.LengthSquared()>.000001f?Vector2.Normalize(headBaseDir):new Vector2(0,1);

        // RoomPalette values exactly as VultureGrubGraphics.ApplyPalette() consumes them.
        Vector4 fog4,black4;float darkness;
        if(rainWorldRuntimeRenderer==null||!rainWorldRuntimeRenderer.TryGetCurrentRoomPalette(out fog4,out black4,out darkness))
        {fog4=new Vector4(.45f,.45f,.45f,1);black4=new Vector4(.08f,.08f,.08f,1);darkness=.5f;}
        Vector4 yellow=new Vector4(1,1,0,1);
        Vector4 LerpC(Vector4 a,Vector4 b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
        Vector4 bodyC=LerpC(LerpC(fog4,yellow,.3f),black4,(darkness*darkness+1f)*.5f); // deadColor=1
        Vector4 headC=LerpC(fog4,black4,.7f+.3f*darkness);
        Vector4 eyeC=LerpC(fog4,black4,.92f+.08f*darkness);
        uint Col(Vector4 x)
        {
            byte r=(byte)Math.Clamp((int)MathF.Round(x.X*255f),0,255),g=(byte)Math.Clamp((int)MathF.Round(x.Y*255f),0,255),b=(byte)Math.Clamp((int)MathF.Round(x.Z*255f),0,255),a=(byte)Math.Clamp((int)MathF.Round(x.W*255f),0,255);
            return (uint)(a<<24|b<<16|g<<8|r);
        }
        uint bodyCol=Col(bodyC),headCol=Col(headC),eyeCol=Col(eyeC);

        // TriangleMesh.MakeLongMesh(6,false,false) geometry from DrawSprites(). The vanilla mesh
        // is a connected strip, NOT six independent quads: its triangle list walks consecutive
        // vertices (0,1,2), (1,2,3), ... and bridges each 4-vertex DrawSprites block.
        Vector2[] meshVerts=new Vector2[24];
        Vector2 prev=b1;
        for(int index=0;index<6;index++)
        {
            float f1=index/5f,f2=(index+1)/5f;
            Vector2 a3=Bez(headPos,B,bodyCenter,f1),b2=Bez(headPos,B,bodyCenter,f2);
            Vector2 n=prev-a3;float nl=n.Length();n=nl>.00001f?n/nl:new Vector2(0,1);Vector2 pv=Perp(n);
            float num3=Vector2.Distance(a3,prev)/5f,num4=Vector2.Distance(a3,b2)/5f;
            float num5=2f+MathF.Sin(f1*MathF.PI),num6=2f+MathF.Sin(f1*MathF.PI);
            if(f1==0f)num5*=.5f;else if(f1==1f)num6*=.5f;
            meshVerts[index*4]=prev-pv*num5-n*num3;
            meshVerts[index*4+1]=prev+pv*num5-n*num3;
            meshVerts[index*4+2]=a3-pv*num6+n*num4;
            meshVerts[index*4+3]=a3+pv*num6+n*num4;
            prev=a3;
        }
        for(int seg=0;seg<5;seg++)
        {
            int n=seg*4;
            for(int j=0;j<4;j++)dl.AddTriangleFilled(DevWorldToScreen(meshVerts[n+j],canvasMin),DevWorldToScreen(meshVerts[n+j+1],canvasMin),DevWorldToScreen(meshVerts[n+j+2],canvasMin),bodyCol);
        }
        dl.AddTriangleFilled(DevWorldToScreen(meshVerts[20],canvasMin),DevWorldToScreen(meshVerts[21],canvasMin),DevWorldToScreen(meshVerts[22],canvasMin),bodyCol);
        dl.AddTriangleFilled(DevWorldToScreen(meshVerts[21],canvasMin),DevWorldToScreen(meshVerts[22],canvasMin),DevWorldToScreen(meshVerts[23],canvasMin),bodyCol);

        // HeadSprite = FSprite("pixel"), scaleX=5, scaleY=8, default anchor .5/.5.
        DrawVanillaPixelQuad(dl,canvasMin,headPos,v,5f,8f,.5f,.5f,headCol);

        // HeadFlapSprite(s) = pixel, scaleX=2, scaleY=6, anchorY=.25.
        // Dead grub is unconscious; headFlaps stay at zero, so vanilla adds -30 degrees.
        Vector2 pvHead=Perp(v);
        for(int flap=0;flap<2;flap++)
        {
            float side=flap==0?-1f:1f;
            Vector2 fp=headPos+v*2f+pvHead*(3f*side);
            Vector2 flapDir=v+pvHead*side;float fl=flapDir.Length();flapDir=fl>.00001f?flapDir/fl:v;
            flapDir=RotateWorld(flapDir,30f);
            DrawVanillaPixelQuad(dl,canvasMin,fp,flapDir,2f,6f,.5f,.25f,headCol);
        }

        // EyeSprite = FSprite("tinyStar") using the real Rain World Futile atlas element.
        if(!DrawVanillaAtlasSprite(dl,canvasMin,"tinyStar",headPos,1f,1f,.5f,.5f,eyeCol))
        {
            // Missing packed game data should be visible in the log; do not invent a replacement eye.
            RuntimeObjectLog.WriteOnce("CREATURE-ATLAS-MISSING","tinyStar","VultureGrubGraphics.EyeSprite","FutileAtlas","DeadVultureGrub exact graphics skipped EyeSprite because the installed Rain World tinyStar element could not be resolved");
        }
    }

    private static Vector2 RotateWorld(Vector2 v,float degrees)
    {
        float a=degrees*MathF.PI/180f,c=MathF.Cos(a),s=MathF.Sin(a);return new Vector2(v.X*c-v.Y*s,v.X*s+v.Y*c);
    }

    private static void DrawVanillaPixelQuad(ImDrawListPtr dl,Vector2 canvasMin,Vector2 pos,Vector2 up,float scaleX,float scaleY,float anchorX,float anchorY,uint color)
    {
        float l=up.Length();up=l>.00001f?up/l:new Vector2(0,1);Vector2 right=new Vector2(up.Y,-up.X);
        float x0=-anchorX*scaleX,x1=(1f-anchorX)*scaleX,y0=-anchorY*scaleY,y1=(1f-anchorY)*scaleY;
        Vector2 a=pos+right*x0+up*y1,b=pos+right*x1+up*y1,c=pos+right*x1+up*y0,d=pos+right*x0+up*y0;
        dl.AddQuadFilled(DevWorldToScreen(a,canvasMin),DevWorldToScreen(b,canvasMin),DevWorldToScreen(c,canvasMin),DevWorldToScreen(d,canvasMin),color);
    }

    private static bool DrawVanillaAtlasSprite(ImDrawListPtr dl,Vector2 canvasMin,string name,Vector2 pos,float scaleX,float scaleY,float anchorX,float anchorY,uint tint)
    {
        if(creatureAtlasCache==null||renderer==null||core==null)return false;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        if(!string.Equals(root,creatureAtlasRoot,StringComparison.OrdinalIgnoreCase))
        {DisposeCreatureAtlasBindings(false);creatureAtlasRoot=root;creatureAtlasCache.SetRoot(root);}
        if(!creatureAtlasCache.TryGet(name,out var e)||e?.Texture==null)return false;
        if(!creatureAtlasBindings.TryGetValue(e.Texture,out IntPtr binding))
        {binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,e.Texture);creatureAtlasBindings[e.Texture]=binding;}
        float tx=-anchorX*e.SourceW,ty=-anchorY*e.SourceH,lx=tx+e.RectX,ly=ty+(e.SourceH-e.RectY-e.RectH);
        Vector2 worldTL=pos+new Vector2(lx*scaleX,(ly+e.RectH)*scaleY),worldBR=pos+new Vector2((lx+e.RectW)*scaleX,ly*scaleY);
        Vector2 s0=DevWorldToScreen(worldTL,canvasMin),s1=DevWorldToScreen(worldBR,canvasMin);
        Vector2 pMin=new Vector2(MathF.Min(s0.X,s1.X),MathF.Min(s0.Y,s1.Y)),pMax=new Vector2(MathF.Max(s0.X,s1.X),MathF.Max(s0.Y,s1.Y));
        dl.AddImage(binding,pMin,pMax,new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V0),tint);return true;
    }

    private static bool DrawVanillaAtlasSpriteOriented(ImDrawListPtr dl,Vector2 canvasMin,string name,Vector2 pos,Vector2 up,float scaleX,float scaleY,float anchorX,float anchorY,uint tint)
    {
        if(creatureAtlasCache==null||renderer==null||core==null)return false;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        if(!string.Equals(root,creatureAtlasRoot,StringComparison.OrdinalIgnoreCase)){DisposeCreatureAtlasBindings(false);creatureAtlasRoot=root;creatureAtlasCache.SetRoot(root);}
        if(!creatureAtlasCache.TryGet(name,out var e)||e?.Texture==null)return false;
        if(!creatureAtlasBindings.TryGetValue(e.Texture,out IntPtr binding)){binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,e.Texture);creatureAtlasBindings[e.Texture]=binding;}
        float ul=up.Length();up=ul>.00001f?up/ul:new Vector2(0,1);Vector2 right=new Vector2(up.Y,-up.X);
        float tx=-anchorX*e.SourceW,ty=-anchorY*e.SourceH,lx=tx+e.RectX,ly=ty+(e.SourceH-e.RectY-e.RectH);
        Vector2 W(float x,float y)=>pos+right*(x*scaleX)+up*(y*scaleY);
        Vector2 a=DevWorldToScreen(W(lx,ly+e.RectH),canvasMin),b=DevWorldToScreen(W(lx+e.RectW,ly+e.RectH),canvasMin),c=DevWorldToScreen(W(lx+e.RectW,ly),canvasMin),d=DevWorldToScreen(W(lx,ly),canvasMin);
        dl.AddImageQuad(binding,a,b,c,d,new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V1),new Vector2(e.U1,e.V0),new Vector2(e.U0,e.V0),tint);return true;
    }

    private static void DisposeCreatureAtlasBindings(bool disposeCache=true)
    {
        if(renderer!=null)foreach(var kv in creatureAtlasBindings){try{renderer.RemoveImGuiBinding(kv.Key);}catch{}}
        creatureAtlasBindings.Clear();creatureHoverPrepared.Clear();previewRainTimerAtlasPrepared=false;
        if(disposeCache){try{creatureAtlasCache?.Dispose();}catch{}creatureAtlasCache=null;creatureAtlasRoot=string.Empty;}
    }

    private static void DrawCreatureRuntimeOverlay(ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasSize,bool handleInput=true)
    {
        Vector2 mouse=ImGui.GetIO().MousePos;
        bool inCanvas=mouse.X>=canvasMin.X&&mouse.Y>=canvasMin.Y&&mouse.X<=canvasMin.X+canvasSize.X&&mouse.Y<=canvasMin.Y+canvasSize.Y;
        if(handleInput&&inCanvas&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            float best=18f;int hit=-1;
            foreach(var c in creatureRuntime.Creatures)
            {
                float d=Vector2.Distance(mouse,DevWorldToScreen(c.Center,canvasMin));if(d<best){best=d;hit=c.Id;}
            }
            if(hit>=0)creatureRuntime.SelectedId=hit;
        }
        if(handleInput&&inCanvas&&ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            float best=18f;int hit=-1;
            foreach(var c in creatureRuntime.Creatures){float d=Vector2.Distance(mouse,DevWorldToScreen(c.Center,canvasMin));if(d<best){best=d;hit=c.Id;}}
            if(hit<0)creatureRuntime.SelectedId=-1;
            else
            {
                creatureRuntime.SelectedId=hit;var selected=creatureRuntime.Selected;if(selected!=null)creatureRuntime.SetDestination(selected,DevScreenToWorld(mouse,canvasMin),true);
            }
        }
        if(handleInput&&inCanvas&&ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
        {
            float best=18f;int hit=-1;
            foreach(var c in creatureRuntime.Creatures){float d=Vector2.Distance(mouse,DevWorldToScreen(c.Center,canvasMin));if(d<best){best=d;hit=c.Id;}}
            if(hit>=0)creatureRuntime.RemoveById(hit);
        }
        foreach(var c in creatureRuntime.Creatures)
        {
            bool selected=c.Id==creatureRuntime.SelectedId;
            if((c.Template.Type.Equals("Vulture",StringComparison.OrdinalIgnoreCase)||c.Template.Type.Equals("KingVulture",StringComparison.OrdinalIgnoreCase))&&c.Vulture!=null)
            {
                DrawVanillaVultureSmoke(dl,c,canvasMin);
                DrawVanillaVulture(dl,c,canvasMin);
            }
            else if(c.Template?.Family=="Lizard"&&c.Lizard!=null)
            {
                DrawVanillaLizard(dl,c,canvasMin);
            }
            uint baseCol=selected?0xFFFFFFFF:0xFF63D8FF;
            if(creatureRuntime.ShowPaths&&c.Path.Count>1)
            {
                Vector2 prev=DevWorldToScreen(c.Center,canvasMin);
                for(int i=Math.Clamp(c.PathIndex,0,c.Path.Count-1);i<c.Path.Count;i++){Vector2 q=DevWorldToScreen(c.Path[i],canvasMin);dl.AddLine(prev,q,selected?0xFF6CFF8A:0x996CFF8A,1.4f);prev=q;}
                dl.AddCircle(DevWorldToScreen(c.Destination,canvasMin),5f,0xFF6CFF8A,16,1.5f);
            }
            if(creatureRuntime.ShowRelationships&&c.RelationshipTargetId>=0)
            {
                var o=creatureRuntime.Creatures.FirstOrDefault(x=>x.Id==c.RelationshipTargetId);
                if(o!=null)
                {
                    uint rc=c.ActiveRelationship.Kind switch{CreatureRelationshipKind.Eats or CreatureRelationshipKind.Attacks=>0xFF5555FF,CreatureRelationshipKind.Afraid or CreatureRelationshipKind.StayOutOfWay=>0xFFFFAA55,CreatureRelationshipKind.Pack or CreatureRelationshipKind.SocialDependent=>0xFF66FFAA,_=>0xFFCCAAFF};
                    dl.AddLine(DevWorldToScreen(c.Center,canvasMin),DevWorldToScreen(o.Center,canvasMin),rc,1.1f);
                }
            }
            if(creatureRuntime.ShowConnections)
            {
                foreach(var con in c.Connections)dl.AddLine(DevWorldToScreen(con.Chunk1.Pos,canvasMin),DevWorldToScreen(con.Chunk2.Pos,canvasMin),selected?0xDDFFFFFF:0x997F9FB2,1.2f);
            }
            if(creatureRuntime.ShowChunks)
            {
                foreach(var part in c.Parts)
                {
                    if(part.AnchorChunk<0||part.AnchorChunk>=c.Chunks.Count)continue;Vector2 prev=DevWorldToScreen(c.Chunks[part.AnchorChunk].Pos,canvasMin);
                    foreach(var pp in part.Points){Vector2 q=DevWorldToScreen(pp,canvasMin);dl.AddLine(prev,q,selected?0xCCFFD38A:0x887FA56A,1.0f);prev=q;}
                }
                foreach(var ch in c.Chunks)
                {
                    Vector2 p=DevWorldToScreen(ch.Pos,canvasMin);float r=Math.Max(2.5f,ch.Rad/20f*Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale));
                    dl.AddCircle(p,r,baseCol,20,selected?2.1f:1.3f);dl.AddCircleFilled(p,2.2f,baseCol);
                }
            }
            Vector2 cp=DevWorldToScreen(c.Center,canvasMin);dl.AddText(cp+new Vector2(6,-13),baseCol,$"#{c.Id} {c.Template.Type}");
        }
    }

    private static bool DrawBridgeImageButton(MainForm.ImGuiToolBridgeItem item,string scope,int size)
    {
        if(item==null)return false;
        if(!item.Enabled)ImGui.BeginDisabled();
        if(item.Selected)
        {
            ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(0.34509805f,0.39607844f,0.9490196f,1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered,new Vector4(0.34509805f,0.39607844f,0.9490196f,1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive,new Vector4(0.1254902f,0.13333334f,0.14509805f,1.0f));
            ImGui.PushStyleColor(ImGuiCol.Border,new Vector4(0.25882354f,0.5882353f,0.9764706f,1.0f));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize,2f);
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(0.30980393f,0.32941177f,0.36078432f,1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered,new Vector4(0.40784314f,0.42745098f,0.4509804f,1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive,new Vector4(0.1254902f,0.13333334f,0.14509805f,1.0f));
        }
        bool clicked=false;
        ImGui.PushID(scope+"_"+item.Id.ToString());
        if(item.Icon!=null)
        {
            ImageGpu g=GetImage(item.Icon);
            clicked=RexImGui.ImageButton("##img",g.Binding,new Vector2(size,size));
        }
        else clicked=RexImGui.Button(item.Name,new Vector2(size,size));
        bool hovered=ImGui.IsItemHovered();
        ImGui.PopID();
        if(item.Selected){ImGui.PopStyleVar();ImGui.PopStyleColor(4);}else ImGui.PopStyleColor(3);
        if(hovered&&!string.IsNullOrWhiteSpace(item.Name))RexImGui.SetTooltip(item.Name);
        if(!item.Enabled)ImGui.EndDisabled();
        return clicked&&item.Enabled;
    }

    private static void DrawToolGrid(List<MainForm.ImGuiToolBridgeItem> items,string scope,int size,int columns,Action<int> click)
    {
        if(items==null)return;
        int col=0;
        foreach(MainForm.ImGuiToolBridgeItem item in items)
        {
            if(col>0)ImGui.SameLine();
            if(DrawBridgeImageButton(item,scope,size))click(item.Id);
            col++;
            if(col>=columns)col=0;
        }
        if(col!=0)ImGui.NewLine();
    }

    private static void DrawGeometryInspector()
    {
        ImGui.Text("Terrain brush");RexImGui.Separator();
        DrawToolGrid(core.ImGuiGetGeometryTerrainTools(),"terrain",42,5,core.ImGuiSelectGeometryTerrain);
        ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),core.ImGuiGeometryTerrainSelectionText);
        ImGui.Spacing();
        ImGui.Text("Geometry objects / features");RexImGui.Separator();
        DrawToolGrid(core.ImGuiGetGeometryFeatureTools(),"feature",42,5,core.ImGuiSelectGeometryFeature);
        ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),core.ImGuiGeometryFeatureSelectionText);
        if(core.ImGuiCanRotateGeometryFeature)
        {
            if(RexImGui.Button("Rotate Beam / Pole (R)",new Vector2(-1,26)))core.ImGuiRotateGeometryFeature();
        }
        ImGui.Spacing();
        ImGui.Text("Brush modifiers");RexImGui.Separator();
        if(core.ImGuiGeometryBrushSizeVisible)
        {
            int v=core.ImGuiGeometryBrushSize;
            if(RexImGui.SliderInt("Brush size",ref v,1,16,"%d"))core.ImGuiGeometryBrushSize=v;
        }
        ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),"Shift + drag  Rectangle");
        ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),"Shift + Ctrl + drag  Circle");
        ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),"Shift + Z + drag  Line");
        ImGui.TextColored(new Vector4(.72f,.78f,.9f,1f),"Ctrl + drag  Selection");
        ImGui.Spacing();
        DrawSelectionPrefabUi("geometry",ref geometryPrefabNameBuffer,"Save selected geometry");
    }

    private static void DrawTilesInspector()
    {
        ImGui.TextColored(new Vector4(.55f,1f,.55f,1f),core.ImGuiTileStatus);RexImGui.Separator();
        string[] tabs={"Materials","Tiles","Autotiles"};int tab=core.ImGuiTileTab;float tabW=Math.Max(60f,(ImGui.GetContentRegionAvail().X-ImGui.GetStyle().ItemSpacing.X*2f)/3f);
        for(int i=0;i<3;i++){if(i>0)ImGui.SameLine();bool sel=tab==i;if(sel)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(0.34509805f,0.39607844f,0.9490196f,1.0f));if(RexImGui.Button(tabs[i],new Vector2(tabW,28))){core.ImGuiTileTab=i;tab=i;}if(sel)ImGui.PopStyleColor();}
        if(tab!=2){string search=core.ImGuiTileSearch;ImGui.SetNextItemWidth(-1);if(RexImGui.InputText("##tile_search",ref search,128))core.ImGuiTileSearch=search;}else ImGui.TextDisabled("Autotiles");
        RexImGui.Separator();
        List<MainForm.ImGuiCatalogBridgeItem> groups=core.ImGuiGetTileGroups();List<MainForm.ImGuiCatalogBridgeItem> items=core.ImGuiGetTileItems();
        MainForm.ImGuiCatalogBridgeItem selectedItem=items.FirstOrDefault(x=>x.Selected);
        if(ImGui.BeginTable("##tile_catalog_table",2,ImGuiTableFlags.Resizable|ImGuiTableFlags.BordersInnerV|ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Groups",ImGuiTableColumnFlags.WidthStretch,.43f);ImGui.TableSetupColumn("Items",ImGuiTableColumnFlags.WidthStretch,.57f);ImGui.TableHeadersRow();ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);RexImGui.BeginChild("##tile_groups_scroll",new Vector2(0,-34),false);
            foreach(var item in groups){Vector4 tc=new(item.Color.R/255f,item.Color.G/255f,item.Color.B/255f,1f);ImGui.PushStyleColor(ImGuiCol.Text,tc);if(RexImGui.Selectable(item.Name+"##g"+item.Id,item.Selected))core.ImGuiSelectTileGroup(item.Id);ImGui.PopStyleColor();}ImGui.EndChild();
            ImGui.TableSetColumnIndex(1);RexImGui.BeginChild("##tile_items_scroll",new Vector2(0,-34),false);
            foreach(var item in items)
            {
                Vector4 tc=CatalogItemColor(tab,item);if(!item.Enabled)tc=new Vector4(.48f,.48f,.48f,1f);ImGui.PushStyleColor(ImGuiCol.Text,tc);string label=(item.Favorite?"[F] ":"")+item.Name+(item.Enabled?"":" [missing assets]")+"##i"+item.Id;if(!item.Enabled)ImGui.BeginDisabled();bool chosen=RexImGui.Selectable(label,item.Selected);bool hov=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);if(!item.Enabled)ImGui.EndDisabled();ImGui.PopStyleColor();if(chosen&&item.Enabled)core.ImGuiSelectTileItem(item.Id);if(hov&&!item.Enabled&&!string.IsNullOrWhiteSpace(item.DisabledReason)){RexImGui.BeginTooltip();ImGui.TextWrapped(item.DisabledReason);ImGui.EndTooltip();}
                if(tab==1&&ImGui.BeginPopupContextItem("##tile_fav_ctx"+item.Id)){if(RexImGui.MenuItem(item.Favorite?"Remove from favorites":"Add to favorites"))core.ImGuiToggleTileFavorite(item.Id);ImGui.EndPopup();}
                if(hov&&tab==1){Image preview=core.ImGuiGetTileItemHoverPreview(item.Id);RexImGui.BeginTooltip();ImGui.TextUnformatted(item.Name);if(item.CanRotate)ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),"Can rotate (R)");if(preview!=null){ImageGpu gpu=GetImage(preview);float max=280f,scale=Math.Min(1f,Math.Min(max/Math.Max(1,gpu.W),max/Math.Max(1,gpu.H)));ImGui.Image(gpu.Binding,new Vector2(Math.Max(1,gpu.W*scale),Math.Max(1,gpu.H*scale)));}else ImGui.TextDisabled("Preview unavailable");ImGui.EndTooltip();}
            }
            ImGui.EndChild();
            ImGui.TableNextRow();ImGui.TableSetColumnIndex(1);if(selectedItem!=null)DrawCatalogSelectedColorPicker(tab,selectedItem);
            ImGui.EndTable();
        }
        if(tab==2)
        {
            string atName=core.ImGuiSelectedAutotileName;
            string builtin=core.ImGuiSelectedAutotileBuiltin;
            if(string.IsNullOrWhiteSpace(atName)) ImGui.TextDisabled("Select an autotile.");
            else
            {
                ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),atName);
                if(builtin.StartsWith("crossbeam",StringComparison.OrdinalIgnoreCase))
                {
                    bool v=core.ImGuiGetAutotileBool("distant",false);if(RexImGui.Checkbox("Distant",ref v))core.ImGuiSetAutotileBool("distant",v);
                    v=core.ImGuiGetAutotileBool("secure",false);if(RexImGui.Checkbox("Secured Ends",ref v))core.ImGuiSetAutotileBool("secure",v);
                }
                else if(builtin.StartsWith("pattern-",StringComparison.OrdinalIgnoreCase))
                {
                    bool v=core.ImGuiGetAutotileBool("border",true);if(RexImGui.Checkbox("Place Border",ref v))core.ImGuiSetAutotileBool("border",v);
                }
                else if(string.Equals(builtin,"fence",StringComparison.OrdinalIgnoreCase))
                {
                    bool v=core.ImGuiGetAutotileBool("altWire",false);if(RexImGui.Checkbox("Alternate Wire",ref v))core.ImGuiSetAutotileBool("altWire",v);
                    v=core.ImGuiGetAutotileBool("poleMode",false);if(RexImGui.Checkbox("Pole Count Mode",ref v))core.ImGuiSetAutotileBool("poleMode",v);
                    int iv=core.ImGuiGetAutotileInt(v?"numPoles":"poleSpacing",v?5:8);
                    if(RexImGui.InputInt(v?"Pole Count":"Pole Spacing",ref iv))core.ImGuiSetAutotileInt(v?"numPoles":"poleSpacing",Math.Max(1,iv));
                    iv=core.ImGuiGetAutotileInt("wireHeight",1);if(RexImGui.InputInt("Wire Height",ref iv))core.ImGuiSetAutotileInt("wireHeight",Math.Max(0,iv));
                }
                else if(string.Equals(builtin,"wall-wires",StringComparison.OrdinalIgnoreCase))
                {
                    bool v=core.ImGuiGetAutotileBool("cap",false);if(RexImGui.Checkbox("Caps",ref v))core.ImGuiSetAutotileBool("cap",v);
                    v=core.ImGuiGetAutotileBool("junctions",true);if(RexImGui.Checkbox("Junctions",ref v))core.ImGuiSetAutotileBool("junctions",v);
                    v=core.ImGuiGetAutotileBool("square",false);if(RexImGui.Checkbox("Square Corners",ref v))core.ImGuiSetAutotileBool("square",v);
                    int iv=core.ImGuiGetAutotileInt("altChance",4);if(RexImGui.SliderInt("Alt Chance",ref iv,1,20,"1/%d"))core.ImGuiSetAutotileInt("altChance",Math.Clamp(iv,1,20));
                }
                if(!core.SelectedAutotileIsRect && (core.ImGuiAutotileHasValue("thickness") || core.ImGuiAutotileHasValue("length")))
                {
                    int thickness=core.ImGuiGetAutotileInt("thickness",1);
                    if(RexImGui.InputInt("Thickness",ref thickness))core.ImGuiSetAutotileInt("thickness",Math.Clamp(thickness,1,16));
                    int segmentLength=core.ImGuiGetAutotileInt("length",1);
                    if(RexImGui.InputInt("Segment Length",ref segmentLength))core.ImGuiSetAutotileInt("length",Math.Clamp(segmentLength,1,16));
                }
                ImGui.TextDisabled(core.SelectedAutotileIsRect?"Left-drag a rectangle. Right-drag removes tiles.":"Left-drag a path. Right-drag removes tiles.");
            }
        }
        if(tab==0)
        {
            ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),"Shift + drag  Rectangle");
            ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),"Shift + Ctrl + drag  Circle");
            ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),"Shift + Z + drag  Line");
            ImGui.TextColored(new Vector4(.72f,.78f,.9f,1f),"Ctrl + drag  Selection");
        }
        if(tab==1)ImGui.TextDisabled("Rotation-only sides are shown once; R rotates +90 degrees");
        ImGui.TextDisabled("Middle click picks the tile/material on the active layer only; middle drag pans.");
        RexImGui.Separator();
        DrawSelectionPrefabUi("tiles",ref tilePrefabNameBuffer,"Save selected tiles/materials");
    }

    private static void DrawSelectionPrefabUi(string kind,ref string nameBuffer,string saveLabel)
    {
        if(core?.Document==null)return;
        if(!ImGui.CollapsingHeader("Prefabs##"+kind,ImGuiTreeNodeFlags.DefaultOpen))return;
        ImGui.SetNextItemWidth(-1);RexImGui.InputText("Name##prefab_name_"+kind,ref nameBuffer,96);
        if(RexImGui.Button(saveLabel,new Vector2(-1,27)))core.ImGuiSaveSelectionPrefab(kind,nameBuffer);
        string[] names=core.ImGuiListSelectionPrefabs(kind);
        if(names.Length==0)ImGui.TextDisabled("No saved prefabs.");
        else foreach(string pf in names)
        {
            if(RexImGui.Selectable(pf+"##prefab_"+kind+"_"+pf,false))core.ImGuiApplySelectionPrefab(kind,pf);
            if(ImGui.BeginPopupContextItem("##prefab_ctx_"+kind+"_"+pf))
            {
                if(RexImGui.MenuItem("Delete prefab")){core.ImGuiDeleteSelectionPrefab(kind,pf);ImGui.EndPopup();break;}
                ImGui.EndPopup();
            }
            if(ImGui.IsItemHovered())RexImGui.SetTooltip("Place at the mouse position");
        }
        RexImGui.Separator();
    }

    private static void DrawEffectsInspector()
    {
        if(core.Document==null){ImGui.TextDisabled("Open a level first.");return;}
        ImGui.Text("Effects");RexImGui.Separator();
        ImGui.TextColored(new Vector4(.75f,.65f,1f,1f),core.ImGuiEffectStatus);

        if(ImGui.BeginTabBar("##effects_add_tabs"))
        {
            if(RexImGui.BeginTabItem("Effects"))
            {
                string search=core.ImGuiEffectSearch;
                ImGui.SetNextItemWidth(-1);
                if(RexImGui.InputText("##effect_search",ref search,128))core.ImGuiEffectSearch=search;
                ImGui.TextDisabled("Add Effect");
                ImGui.Columns(2,"##effect_catalog_cols",true);
                List<MainForm.ImGuiCatalogBridgeItem> groups=core.ImGuiGetEffectGroups();
                foreach(MainForm.ImGuiCatalogBridgeItem g in groups)
                    if(RexImGui.Selectable(g.Name+"##eg"+g.Id,g.Selected))core.ImGuiSelectEffectGroup(g.Id);
                ImGui.NextColumn();
                List<MainForm.ImGuiCatalogBridgeItem> items=core.ImGuiGetEffectCatalogItems();
                foreach(MainForm.ImGuiCatalogBridgeItem item in items)
                {
                    if(RexImGui.Selectable(item.Name+"##ei"+item.Id,false))core.ImGuiAddEffectCatalogItem(item.Id);
                    if(ImGui.IsItemHovered())RexImGui.SetTooltip("Add "+item.Name);
                }
                ImGui.Columns(1);
                ImGui.EndTabItem();
            }
            if(RexImGui.BeginTabItem("Prefabs"))
            {
                ImGui.SetNextItemWidth(-1);RexImGui.InputText("Name##effect_prefab_name",ref effectPrefabNameBuffer,96);
                List<MainForm.ImGuiCatalogBridgeItem> prefabEffects=core.ImGuiGetActiveEffects();
                effectPrefabSelection.RemoveWhere(i=>i<0||i>=prefabEffects.Count);
                ImGui.TextDisabled("Effects included in prefab");
                if(prefabEffects.Count==0)ImGui.TextDisabled("(no effects)");
                else
                {
                    RexImGui.BeginChild("##effect_prefab_pick",new Vector2(0,Math.Min(145f,28f*prefabEffects.Count+4f)),true);
                    foreach(MainForm.ImGuiCatalogBridgeItem item in prefabEffects)
                    {
                        bool include=effectPrefabSelection.Contains(item.Id);
                        if(RexImGui.Checkbox(item.Name+"##effect_prefab_pick_"+item.Id,ref include))
                        {if(include)effectPrefabSelection.Add(item.Id);else effectPrefabSelection.Remove(item.Id);}
                    }
                    ImGui.EndChild();
                }
                bool canSave=prefabEffects.Count>0&&effectPrefabSelection.Count>0;
                if(!canSave)ImGui.BeginDisabled();
                if(RexImGui.Button("Save selected effects as prefab",new Vector2(-1,28)))core.ImGuiSaveEffectsAsPrefab(effectPrefabNameBuffer,effectPrefabSelection.ToArray());
                if(!canSave)ImGui.EndDisabled();
                RexImGui.Separator();
                string[] prefabs=core.ImGuiListEffectPrefabs();
                if(prefabs.Length==0)ImGui.TextDisabled("No effect prefabs saved.");
                else foreach(string pf in prefabs)
                {
                    if(RexImGui.Selectable(pf+"##effect_prefab_"+pf,false))core.ImGuiApplyEffectPrefab(pf);
                    if(ImGui.IsItemHovered())RexImGui.SetTooltip("Add prefab effects");
                }
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }

        ImGui.Spacing();ImGui.Text("Active Effects");RexImGui.Separator();
        List<MainForm.ImGuiCatalogBridgeItem> active=core.ImGuiGetActiveEffects();
        if(active.Count==0)ImGui.TextDisabled("(no effects)");
        else
        {
            foreach(MainForm.ImGuiCatalogBridgeItem item in active)
            {
                if(RexImGui.Selectable(item.Name+"##activefx"+item.Id,item.Selected))core.SelectedEffectIndex=item.Id;
                if(RexImGui.BeginPopupContextItem("##activefxctx"+item.Id))
                {
                    if(RexImGui.MenuItem("Delete")){core.SelectedEffectIndex=item.Id;core.DeleteSelectedEffect();ImGui.EndPopup();break;}
                    ImGui.EndPopup();
                }
            }
        }

        RexEffectData effect=core.GetSelectedEffect();
        ImGui.Spacing();ImGui.Text("Effect Options");RexImGui.Separator();
        if(effect==null){ImGui.TextDisabled("No effect selected");return;}
        if(RexImGui.Button("Delete"))core.DeleteSelectedEffect();
        ImGui.SameLine();if(RexImGui.Button("Move Up"))core.MoveSelectedEffect(-1);
        ImGui.SameLine();if(RexImGui.Button("Move Down"))core.MoveSelectedEffect(1);

        int bs=core.GetEffectiveEffectBrushSize();
        if(effect.Single)ImGui.BeginDisabled();
        if(RexImGui.SliderInt("Brush Size",ref bs,1,10,"%d"))core.EffectBrushSize=bs;
        if(effect.Single)ImGui.EndDisabled();
        float strength=core.EffectBrushStrength;
        if(RexImGui.SliderFloat("Brush Strength",ref strength,.1f,10f,"%.1fx"))core.EffectBrushStrength=strength;
        if(ImGui.IsItemClicked(ImGuiMouseButton.Right)||ImGui.IsItemClicked(ImGuiMouseButton.Middle))core.EffectBrushStrength=1f;
        ImGui.TextWrapped("Effects brush: Shift + wheel = size; Ctrl + wheel = strength. Left paints; right erases. No rotation.");

        for(int oi=0;oi<effect.Options.Count;oi++)
        {
            RexEffectOption o=effect.Options[oi];
            if(string.Equals(o.Name,"Delete/Move",StringComparison.OrdinalIgnoreCase))continue;
            if(o.IsNumeric)
            {
                int v=o.IntValue;
                if(string.Equals(o.Name,"Seed",StringComparison.OrdinalIgnoreCase))
                {
                    if(RexImGui.SliderInt("Seed##fx"+oi,ref v,1,500))core.SetEffectOptionInt(oi,v);
                }
                else if(RexImGui.InputInt(o.Name+"##fx"+oi,ref v))core.SetEffectOptionInt(oi,v);
            }
            else if(o.Choices.Count==2 && string.Equals(o.Choices[0],"Off",StringComparison.OrdinalIgnoreCase) && string.Equals(o.Choices[1],"On",StringComparison.OrdinalIgnoreCase))
            {
                bool on=string.Equals(o.StringValue,"On",StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Checkbox(o.Name+"##fx"+oi,ref on))core.SetEffectOptionString(oi,on?"On":"Off");
            }
            else if(o.Choices.Count==2 && string.Equals(o.Choices[0],"Yes",StringComparison.OrdinalIgnoreCase) && string.Equals(o.Choices[1],"No",StringComparison.OrdinalIgnoreCase))
            {
                bool yes=string.Equals(o.StringValue,"Yes",StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Checkbox(o.Name+"##fx"+oi,ref yes))core.SetEffectOptionString(oi,yes?"Yes":"No");
            }
            else if(o.Choices.Count>0)
            {
                string current=o.StringValue;
                if(RexImGui.BeginCombo(o.Name+"##fx"+oi,current))
                {
                    for(int ci=0;ci<o.Choices.Count;ci++)
                    {
                        bool sel=string.Equals(current,o.Choices[ci],StringComparison.OrdinalIgnoreCase);
                        if(RexImGui.Selectable(o.Choices[ci],sel))core.SetEffectOptionString(oi,o.Choices[ci]);
                        if(sel)ImGui.SetItemDefaultFocus();
                    }
                    ImGui.EndCombo();
                }
            }
        }
    }

    private static void DrawPropsInspector()
    {
        if(core.Document==null){ImGui.TextDisabled("Open a level first.");return;}
        ImGui.Text("Props");RexImGui.Separator();
        ImGui.TextColored(new Vector4(.65f,.82f,1f,1f),core.ImGuiPropStatus);

        int snap=core.ImGuiPropSnapMode;
        string[] snapNames={"Off","0.25x","0.5x","1x"};
        if(RexImGui.BeginCombo("Snap",snapNames[Math.Max(0,Math.Min(3,snap))]))
        {
            for(int i=0;i<4;i++){bool sel=i==snap;if(RexImGui.Selectable(snapNames[i],sel))core.ImGuiPropSnapMode=i;if(sel)ImGui.SetItemDefaultFocus();}
            ImGui.EndCombo();
        }

        if(ImGui.BeginTabBar("##prop_selector_tabs"))
        {
            if(RexImGui.BeginTabItem("Props")) { if(core.ImGuiPropCatalogTab!=0)core.ImGuiPropCatalogTab=0; DrawPropCatalogBody(); ImGui.EndTabItem(); }
            if(RexImGui.BeginTabItem("Tiles")) { if(core.ImGuiPropCatalogTab!=1)core.ImGuiPropCatalogTab=1; DrawPropCatalogBody(); ImGui.EndTabItem(); }
            if(RexImGui.BeginTabItem("Favorites")) { if(core.ImGuiPropCatalogTab!=2)core.ImGuiPropCatalogTab=2; DrawPropCatalogBody(); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }

        ImGui.Spacing();RexImGui.Separator();
        DrawSelectionPrefabUi("props",ref propPrefabNameBuffer,"Save selected props");
        RexPropData p=core.GetSelectedProp();
        if(p==null)
        {
            ImGui.TextDisabled("No prop selected.");
            if(core.PropPlacementDefinition!=null)
            {
                if(RexImGui.Button("Stop placing",new Vector2(-1,28)))core.ImGuiStopPropPlacement();
            }
            return;
        }

        ImGui.Text("Selected: "+p.Name);
        ImGui.TextDisabled(core.GetSelectedPropDepthRangeText());
        RexImGui.Separator();

        if(p.Definition!=null && p.Definition.SupportsRotational)
        {
            ImGui.Spacing(); ImGui.Text("Rotational"); RexImGui.Separator();

            // True Immersive World owns the final rotational-prop behavior. Keep the
            // stored state visible for existing rooms, but do not let the editor mutate
            // any rotational fields until that integration is ready.
            bool rotationalDisplay=p.Rotational;
            if(RexImGui.Checkbox("Rotational##prop",ref rotationalDisplay))
                ImGui.OpenPopup("##rotational_true_immersive_wip");

            if(RexImGui.BeginPopup("##rotational_true_immersive_wip"))
            {
                ImGui.TextUnformatted("True immersive world mod WIP");
                ImGui.EndPopup();
            }
        }

        int renderOrder=p.RenderOrder;if(RexImGui.InputInt("Render Order",ref renderOrder))core.SetSelectedPropRenderOrder(renderOrder);
        int depth=p.DepthOffset;if(RexImGui.SliderInt("Depth Offset",ref depth,0,29,"%d"))core.SetSelectedPropDepthOffset(depth);
        int seed=p.Seed;if(RexImGui.SliderInt("Seed",ref seed,0,999,"%d"))core.SetSelectedPropSeed(seed);
        int rt=p.RenderTime==RexPropRenderTime.PostEffects?1:0;
        string rtName=rt==0?"PreEffects":"PostEffects";
        if(RexImGui.BeginCombo("Render Time",rtName)){if(RexImGui.Selectable("PreEffects",rt==0))core.SetSelectedPropRenderTime(0);if(RexImGui.Selectable("PostEffects",rt==1))core.SetSelectedPropRenderTime(1);ImGui.EndCombo();}

        RexPropDefinition d=p.Definition;
        if(d!=null&&d.CustomDepthAvailable){int cd=p.CustomDepth;if(RexImGui.SliderInt("Custom Depth",ref cd,0,30,"%d"))core.SetSelectedPropCustomDepth(cd);}
        if(d!=null&&d.CustomColorAvailable)
        {
            IList<string> colors=core.ImGuiPropColorNames;int ci=Math.Max(0,Math.Min(colors.Count-1,p.CustomColor));string cp=colors.Count==0?"None":colors[ci];
            if(RexImGui.BeginCombo("Custom Color",cp)){for(int i=0;i<colors.Count;i++){bool sel=i==ci;if(RexImGui.Selectable(colors[i],sel))core.SetSelectedPropCustomColor(i);if(sel)ImGui.SetItemDefaultFocus();}ImGui.EndCombo();}
        }
        if(d!=null&&d.VariationCount>1){int variation=p.Variation+1;if(RexImGui.SliderInt("Variation",ref variation,1,d.VariationCount,"%d"))core.SetSelectedPropVariation(variation-1);}
        if(d!=null&&d.Colorize){bool ac=p.ApplyColor;if(RexImGui.Checkbox("Apply Color",ref ac))core.SetSelectedPropApplyColor(ac);}

        if(d!=null&&d.IsRope)DrawSelectedRopeOptions(p,d);
        else core.EndSelectedRopeSimulation();
        if(d!=null&&d.IsFezTree)DrawSelectedFezTreeOptions(p);
        if(d!=null&&d.IsMosaicPlant)DrawSelectedMosaicOptions(p);

        if(d!=null)
        {
            ImGui.Spacing(); ImGui.Text("Notes"); RexImGui.Separator();
            string tl=(d.Type??string.Empty).ToLowerInvariant();
            bool decal=tl=="simpledecal"||tl=="varieddecal";
            if(!decal && p.DepthOffset<=5 && p.DepthOffset+p.CustomDepth>=6)ImGui.BulletText("Warning: this prop intersects the play layer (depth 5-6).");
            if(d.IsTile)ImGui.BulletText("Tile as Prop");
            if(d.Colorize)ImGui.BulletText(d.IsRope?"This rope can be colorized through Apply Color.":"Colorized props are usually best rendered PostEffects.");
            if(d.Notes!=null)for(int ni=0;ni<d.Notes.Length;ni++)if(!string.IsNullOrWhiteSpace(d.Notes[ni])){ImGui.Bullet();ImGui.SameLine();ImGui.TextWrapped(d.Notes[ni]);}
        }

        if(RexImGui.Button("Duplicate",new Vector2((ImGui.GetContentRegionAvail().X-ImGui.GetStyle().ItemSpacing.X)/2f,28)))core.DuplicateSelectedProp();ImGui.SameLine();
        if(RexImGui.Button("Delete",new Vector2(-1,28)))core.DeleteSelectedProp();
    }

    private static void DrawPropCatalogBody()
    {
        string search=core.ImGuiPropSearch;ImGui.SetNextItemWidth(-1);if(RexImGui.InputText("##prop_search",ref search,128))core.ImGuiPropSearch=search;
        bool favorites=core.ImGuiPropCatalogTab==2;
        if(!favorites)
        {
            ImGui.Columns(2,"##prop_catalog_columns",true);
            List<MainForm.ImGuiCatalogBridgeItem> groups=core.ImGuiGetPropGroups();
            foreach(MainForm.ImGuiCatalogBridgeItem g in groups)
            {
                Vector4 col=new Vector4(g.Color.R/255f,g.Color.G/255f,g.Color.B/255f,1f);ImGui.PushStyleColor(ImGuiCol.Text,col);
                if(RexImGui.Selectable(g.Name+"##pg"+g.Id,g.Selected))core.ImGuiSelectPropGroup(g.Id);ImGui.PopStyleColor();
            }
            ImGui.NextColumn();
        }
        List<MainForm.ImGuiCatalogBridgeItem> items=core.ImGuiGetPropCatalogItems();
        if(favorites&&items.Count==0)ImGui.TextDisabled("No favorite props yet.");
        foreach(MainForm.ImGuiCatalogBridgeItem item in items)
        {
            bool favoriteChanged=ImGui.SmallButton((item.Favorite?"F":"+")+"##pfav"+item.Id);
            if(favoriteChanged)
            {
                core.ImGuiTogglePropFavorite(item.Id);
                // Favorites is a filtered live list. Once an item is removed, its numeric bridge ID
                // may point at a different favorite, so do not use that stale ID again this frame.
                if(favorites)continue;
            }
            ImGui.SameLine();
            bool chosen=RexImGui.Selectable(item.Name+"##pi"+item.Id,item.Selected);
            bool hov=ImGui.IsItemHovered();
            bool rightClicked=ImGui.IsItemClicked(ImGuiMouseButton.Right);
            if(chosen)core.ImGuiSelectPropCatalogItem(item.Id);
            // RMB cancels the catalog/placement selection. This is deliberately separate from
            // selecting a prop instance that already exists on the room canvas.
            if(rightClicked && item.Selected)core.ImGuiStopPropPlacement();
            if(hov)
            {
                Image preview=core.ImGuiGetPropCatalogPreview(item.Id);
                if(preview!=null)
                {
                    // editor propItemPostRender: tooltip is the PropPreview texture itself, at pixel scale.
                    ImageGpu gpu=GetImage(preview);float scale=1f;
                    RexImGui.BeginTooltip();ImGui.Image(gpu.Binding,new Vector2(gpu.W*scale,gpu.H*scale));ImGui.EndTooltip();
                }
                else RexImGui.SetTooltip(item.Name);
            }
        }
        if(!favorites)ImGui.Columns(1);
    }

    private static int propDepthMoveValue;
    private static bool propDepthMoveWrap;
    private static void DrawPropDepthMovePopup()
    {
        bool popupOpen=RexImGui.BeginPopup("PropDepthMove");
        if(popupOpen)
        {
            // Rained ZTranslate: hidden-label -29..29 slider, then Wrap around. Changes
            // preview immediately; the document is not committed until OK.
            ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X,ImGui.GetTextLineHeight()*20f));
            bool changed=RexImGui.SliderInt("##prop_depth_move",ref propDepthMoveValue,-29,29,"%d");
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,Vector2.Zero);
            changed|=RexImGui.Checkbox("Wrap around",ref propDepthMoveWrap);
            ImGui.PopStyleVar();
            if(changed)core.UpdatePropDepthMovePreview(propDepthMoveValue,propDepthMoveWrap);

            float gap=ImGui.GetStyle().ItemSpacing.X;
            float buttonWidth=Math.Max(70f,(ImGui.GetContentRegionAvail().X-gap)*.5f);
            if(RexImGui.Button("OK",new Vector2(buttonWidth,26)))
            {
                core.CommitPropDepthMovePreview(propDepthMoveValue,propDepthMoveWrap);
                propDepthMoveValue=0;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if(RexImGui.Button("Cancel",new Vector2(-1,26)))
            {
                core.CancelPropDepthMovePreview();
                propDepthMoveValue=0;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
        else if(core.ImGuiPropDepthMovePreviewActive)
        {
            // Clicking outside / Esc closes ImGui popups. Rained treats any non-OK close
            // as no transform, so clear the temporary viewport depth without an undo entry.
            core.CancelPropDepthMovePreview();
            propDepthMoveValue=0;
        }
    }

    // Native ImGui implementation of the Light Editor ring. The previous bridge rendered a hidden
    // WinForms LightRingControl to a bitmap and tried to synthesize mouse messages into it; that
    // path is fragile under ImGui and could display the gizmo without actually behaving like
    // Keep the interaction in the active UI aligned with the authoring pipeline: direction = angle,
    // radius = distance, continuous while held, one undo record for the drag.
    private static bool lightRingDragging;
    private static void DrawEditorLightRing()
    {
        float avail=Math.Max(80f,ImGui.GetContentRegionAvail().X);
        // editor multiplies the ring by Boot.WindowScale. In this ImGui frontend the
        // framebuffer scale is the equivalent DPI/window scale.
        float scale=Math.Max(0.75f,ImGui.GetIO().DisplayFramebufferScale.X);
        float minRadius=8f*scale,maxRadius=70f*scale;
        float height=maxRadius*2f+8f;
        Vector2 screenCursor=ImGui.GetCursorScreenPos();
        Vector2 center=screenCursor+new Vector2(avail*.5f,maxRadius+2f);
        float dist=Math.Clamp(core.ImGuiLightDistance,1f,10f);
        float radius=(dist-1f)/9f*(maxRadius-minRadius)+minRadius;
        float centerRadius=(5f-1f)/9f*(maxRadius-minRadius)+minRadius;
        uint color=ImGui.ColorConvertFloat4ToU32(ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);
        var dl=ImGui.GetWindowDrawList();
        dl.AddCircle(center,centerRadius,color);
        dl.AddCircle(center,radius,color);
        float corrected=(core.ImGuiLightAngle+90f)*(MathF.PI/180f);
        Vector2 dot=center+new Vector2(MathF.Cos(corrected),MathF.Sin(corrected))*radius;
        dl.AddCircleFilled(dot,6f*scale,color);
        ImGui.InvisibleButton("LightRing##authoring_core_native",new Vector2(avail,height));
        bool active=ImGui.IsItemActive();
        if(active&&!lightRingDragging){lightRingDragging=true;core.BeginLightParameterUndo();}
        if(active)
        {
            Vector2 v=(ImGui.GetIO().MousePos-center)/scale;
            float a=MathF.Atan2(v.Y,v.X)*180f/MathF.PI-90f;
            while(a<0f)a+=360f;while(a>=360f)a-=360f;
            float d=(v.Length()-minRadius)/(maxRadius-minRadius)*9f+1f;
            d=Math.Clamp(d,1f,10f);
            core.ImGuiLightAngle=a;
            core.ImGuiLightDistance=d;
        }
        if(lightRingDragging&&!active)
        {
            lightRingDragging=false;
            core.CommitLightParameterUndo();
        }
    }

    private static void DrawSelectedRopeOptions(RexPropData p,RexPropDefinition d)
    {
        ImGui.Spacing();ImGui.Text("Rope Options");RexImGui.Separator();
        float flex=core.GetSelectedPropRopeFlexibility();float minFlex=0.5f/Math.Max(0.0001f,d.Height);
        if(RexImGui.DragFloat("Flexibility",ref flex,0.02f,minFlex,100f,"%.2f"))core.SetSelectedPropRopeFlexibility(flex);
        int release=Math.Max(0,Math.Min(2,p.RopeRelease));string[] names={"None","Left","Right"};
        if(RexImGui.BeginCombo("Release",names[release])){for(int i=0;i<3;i++){bool sel=i==release;if(RexImGui.Selectable(names[i],sel))core.SetSelectedPropRopeRelease(i);}ImGui.EndCombo();}
        if(d.CanSetThickness){float t=p.RopeThickness;if(RexImGui.SliderFloat("Thickness",ref t,1f,5f,"%.2f"))core.SetSelectedPropRopeThickness(t);}
        if(d.Colorize){bool ac=p.ApplyColor;if(RexImGui.Checkbox("Apply Color##rope",ref ac))core.SetSelectedPropApplyColor(ac);}
        bool zeroG=p.RopeZeroG;if(RexImGui.Checkbox("Zero-G",ref zeroG))core.SetSelectedPropRopeZeroG(zeroG);
        bool bezier=p.RopeBezierMode;if(RexImGui.Checkbox("Bezier Curve",ref bezier))core.SetSelectedPropRopeBezier(bezier);
        if(p.RopeBezierMode)
        {
            Vector2 ca=new(p.RopeBezierControlA.X,p.RopeBezierControlA.Y),cb=new(p.RopeBezierControlB.X,p.RopeBezierControlB.Y);bool bc=false;
            bc|=RexImGui.InputFloat2("Control A",ref ca,"%.2f");bc|=RexImGui.InputFloat2("Control B",ref cb,"%.2f");if(bc)core.SetSelectedPropRopeBezierControls(ca.X,ca.Y,cb.X,cb.Y);
            ImGui.TextDisabled("Hold Shift on the canvas to drag the orange Bezier handles.");
        }
        if(RexImGui.Button("Reset Simulation"))core.ResetSelectedRope();ImGui.SameLine();
        if(p.RopeBezierMode)ImGui.BeginDisabled();
        RexImGui.Button("Simulate");bool sim=ImGui.IsItemActive();ImGui.SameLine();RexImGui.Button("Fast");bool fast=ImGui.IsItemActive();
        if(p.RopeBezierMode)ImGui.EndDisabled();
        if(!p.RopeBezierMode&&sim)core.SimulateSelectedRope(1f);else if(!p.RopeBezierMode&&fast)core.SimulateSelectedRope(5f);else core.EndSelectedRopeSimulation();
    }

    private static void DrawSelectedFezTreeOptions(RexPropData p)
    {
        ImGui.Spacing();ImGui.Text("Fez Tree");RexImGui.Separator();
        float ld=p.LeafDensity;if(RexImGui.SliderFloat("Leaf Density",ref ld,0f,1f,"%.2f"))core.SetSelectedPropLeafDensity(ld);
        int ec=p.EffectColor;string[] names={"X","1","2"};if(RexImGui.BeginCombo("Effect Color##fez",names[Math.Max(0,Math.Min(2,ec))])){for(int i=0;i<3;i++)if(RexImGui.Selectable(names[i],i==ec))core.SetSelectedPropEffectColor(i);ImGui.EndCombo();}
        Vector2 trunk=new Vector2(p.TrunkPosition.X,p.TrunkPosition.Y);float angle=p.TrunkAngle;bool changed=RexImGui.InputFloat2("Trunk Position",ref trunk,"%.2f");changed|=RexImGui.DragFloat("Trunk Angle",ref angle,.5f,-3600f,3600f,"%.1f deg");if(changed)core.SetSelectedPropTrunk(trunk.X,trunk.Y,angle);
    }

    private static void DrawSelectedMosaicOptions(RexPropData p)
    {
        ImGui.Spacing();ImGui.Text("Mosaic Plant");RexImGui.Separator();
        string[] colors={"Dead","Color1","Color2"};string current=p.MosaicEffectColor??"Color2";if(RexImGui.BeginCombo("Effect Color##mosaic",current)){for(int i=0;i<colors.Length;i++)if(RexImGui.Selectable(colors[i],current==colors[i]))core.SetSelectedPropMosaicEffectColor(colors[i]);ImGui.EndCombo();}
        string[] intensities={"None","Low","Medium","High","Random"};current=p.MosaicColorIntensity??"Medium";if(RexImGui.BeginCombo("Color Intensity",current)){for(int i=0;i<intensities.Length;i++)if(RexImGui.Selectable(intensities[i],current==intensities[i]))core.SetSelectedPropMosaicIntensity(intensities[i]);ImGui.EndCombo();}
        current=p.MosaicFlowerColor??"Color1";if(RexImGui.BeginCombo("Flower Color",current)){for(int i=0;i<colors.Length;i++)if(RexImGui.Selectable(colors[i],current==colors[i]))core.SetSelectedPropMosaicFlowerColor(colors[i]);ImGui.EndCombo();}
        bool flowers=p.MosaicHasFlowers;if(RexImGui.Checkbox("Has Flowers",ref flowers))core.SetSelectedPropMosaicFlowers(flowers);
    }

    private static void DrawLightInspector()
    {
        if(core.Document==null){ImGui.TextDisabled("Open a level first.");return;}
        ImGui.Text("Light");RexImGui.Separator();
        Vector4 statusColor=core.ImGuiLightStatusReady?new Vector4(.55f,1f,.55f,1f):new Vector4(.7f,.7f,.72f,1f);
        ImGui.TextColored(statusColor,core.ImGuiLightStatus);

        ImGui.Spacing();ImGui.Text("Warp");RexImGui.Separator();
        if(!lightWarpActive)
        {
            if(RexImGui.Button("Warp Lightmap...",new Vector2(-1,28)))BeginLightWarp();
        }
        else
        {
            ImGui.TextDisabled("Drag the four handles on the canvas.");
            if(RexImGui.Button("Apply Warp",new Vector2(-1,28)))CommitLightWarp();
            if(RexImGui.Button("Cancel Warp",new Vector2(-1,28)))CancelLightWarp();
        }

        float angle=core.ImGuiLightAngle;
        if(RexImGui.SliderFloat("Light Angle",ref angle,0f,360f,"%.1f deg"))core.ImGuiLightAngle=angle;
        if(ImGui.IsItemActivated())core.BeginLightParameterUndo();
        if(ImGui.IsItemDeactivatedAfterEdit())core.CommitLightParameterUndo();

        float dist=core.ImGuiLightDistance;
        if(RexImGui.SliderFloat("Light Distance",ref dist,1f,10f,"%.3f"))core.ImGuiLightDistance=dist;
        if(ImGui.IsItemActivated())core.BeginLightParameterUndo();
        if(ImGui.IsItemDeactivatedAfterEdit())core.CommitLightParameterUndo();

        DrawEditorLightRing();

        ImGui.Spacing();ImGui.Text("Brush");RexImGui.Separator();
        if(RexImGui.Button("Reset Brush",new Vector2(-1,28)))core.ImGuiResetLightBrush();
        float bw=core.ImGuiLightBrushWidth,bh=core.ImGuiLightBrushHeight,br=core.ImGuiLightBrushRotation;
        if(RexImGui.InputFloat("Width px",ref bw,1f,10f,"%.0f"))core.ImGuiLightBrushWidth=bw;
        if(RexImGui.InputFloat("Height px",ref bh,1f,10f,"%.0f"))core.ImGuiLightBrushHeight=bh;
        if(RexImGui.InputFloat("Rotation",ref br,1f,5f,"%.1f"))core.ImGuiLightBrushRotation=br;
        ImGui.TextColored(new Vector4(.59f,.80f,1f,1f),$"{core.ImGuiLightBrushWidth:0} x {core.ImGuiLightBrushHeight:0} px   {core.ImGuiLightBrushRotation:0.0} deg");

        ImGui.Spacing();ImGui.Text("Brush Catalog");RexImGui.Separator();
        List<MainForm.ImGuiToolBridgeItem> brushes=core.ImGuiGetLightBrushes();
        if((brushes==null||brushes.Count==0)&&core.ImGuiLightBrushesLoading)ImGui.TextDisabled("Brushes loading in background...");
        else if(brushes==null||brushes.Count==0)ImGui.TextDisabled("No light brushes loaded.");
        else DrawToolGrid(brushes,"lightbrush",60,4,core.ImGuiSelectLightBrush);
    }


    // WinForms Control.Visible includes ancestor visibility. The legacy MainForm is intentionally
    // never shown in the ImGui bridge, so c.Visible would report false for every inspector child.
    // Read the control's own Visible state bit instead; this preserves per-control hiding (for
    // example Geometry brush-size controls) without requiring the hidden WinForms host to appear.
    private static readonly System.Reflection.MethodInfo controlGetState =
        typeof(Control).GetMethod("GetState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private static bool IsControlLocallyVisible(Control c)
    {
        if (c == null) return false;
        try
        {
            if (controlGetState != null)
            {
                // STATE_VISIBLE in WinForms Control is 0x00000002.
                object value = controlGetState.Invoke(c, new object[] { 0x00000002 });
                if (value is bool) return (bool)value;
            }
        }
        catch { }

        // Fallback for runtimes where the private method changes: controls in the active mode
        // panel are considered visible unless they were explicitly hidden and their parent is
        // otherwise visible. This still avoids inheriting the hidden top-level Form state.
        if (c.Parent == null) return c.Visible;
        if (!c.Parent.Visible) return true;
        return c.Visible;
    }

    private static void RenderWinFormsControls(Control.ControlCollection cs,int depth)
    {
        foreach(Control c in cs)
        {
            // The active inspector is rebuilt from scratch by the legacy core. Controls which
            // are not valid for the current layer are not added to these grids at all, so the
            // bridge must not second-guess visibility from WinForms' hidden host form. In
            // particular, querying Visible/GetState on image buttons caused Layer 1 to lose
            // every Layer-1-only Geometry tool. Containers, labels and buttons present in the
            // active tree are authoritative and are always bridged. Dynamic value controls
            // still honor their own local Visible state.
            bool structural = c is FlowLayoutPanel || c is Panel || c is GroupBox || c is Label || c is Button;
            if(!structural && !IsControlLocallyVisible(c))continue;
            string id="##wf"+c.GetHashCode();
            if(c is FlowLayoutPanel || c is Panel) { RenderWinFormsControls(c.Controls,depth+1); continue; }
            if(c is GroupBox gb){if(RexImGui.CollapsingHeader(gb.Text,ImGuiTreeNodeFlags.DefaultOpen))RenderWinFormsControls(gb.Controls,depth+1);continue;}
            if(c is Label l){if(l.Font.Bold)ImGui.Text(l.Text);else ImGui.TextWrapped(l.Text);continue;}
            if(c is CheckBox cb){bool v=cb.Checked;if(RexImGui.Checkbox(cb.Text+id,ref v)&&cb.Enabled)cb.Checked=v;continue;}
            if(c is NumericUpDown nu){double v=(double)nu.Value;double step=(double)nu.Increment;if(RexImGui.InputDouble((string.IsNullOrEmpty(c.Name)?"Value":c.Name)+id,ref v,step,step*10,"%.3f")&&nu.Enabled){decimal d=(decimal)v;if(d<nu.Minimum)d=nu.Minimum;if(d>nu.Maximum)d=nu.Maximum;nu.Value=d;}continue;}
            if(c is TrackBar tr){int v=tr.Value;if(RexImGui.SliderInt(id,ref v,tr.Minimum,tr.Maximum)&&tr.Enabled)tr.Value=v;continue;}
            if(c is ComboBox co){int idx=Math.Max(0,co.SelectedIndex);string preview=co.SelectedItem==null?"":co.SelectedItem.ToString();if(RexImGui.BeginCombo(id,preview)){for(int i=0;i<co.Items.Count;i++){bool sel=i==idx;if(RexImGui.Selectable(Convert.ToString(co.Items[i]),sel)&&co.Enabled)co.SelectedIndex=i;}ImGui.EndCombo();}continue;}
            if(c is TextBox tb){string s=tb.Text;if(RexImGui.InputText(id,ref s,2048)&&tb.Enabled)tb.Text=s;continue;}
            if(c is ListBox lb){RexImGui.BeginChild(id,new Vector2(0,Math.Min(220,Math.Max(80,lb.Items.Count*22))),true);for(int i=0;i<lb.Items.Count;i++){bool sel=lb.SelectedIndex==i;if(RexImGui.Selectable(Convert.ToString(lb.Items[i]),sel)&&lb.Enabled)lb.SelectedIndex=i;}ImGui.EndChild();continue;}
            if(c is Button b){DrawButton(b,id);continue;}
            DrawCustomControl(c,id);
        }
    }

    private static void DrawButton(Button b,string id)
    {
        bool enabled=b.Enabled; if(!enabled)ImGui.BeginDisabled(); bool clicked=false;
        string tip = core.ImGuiGetControlToolTip(b);
        if(b.Image!=null)
        {
            ImageGpu g=GetImage(b.Image);
            Vector2 sz=new Vector2(Math.Max(30,Math.Min(42,b.Width)),Math.Max(30,Math.Min(42,b.Height)));
            bool selected = b.FlatStyle==FlatStyle.Flat && (b.FlatAppearance.BorderSize>=2 || b.BackColor.ToArgb()==Color.FromArgb(55,83,125).ToArgb());
            if(selected)
            {
                ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(0.34509805f,0.39607844f,0.9490196f,1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered,new Vector4(0.34509805f,0.39607844f,0.9490196f,1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive,new Vector4(0.1254902f,0.13333334f,0.14509805f,1.0f));
                ImGui.PushStyleColor(ImGuiCol.Border,new Vector4(0.25882354f,0.5882353f,0.9764706f,1.0f));
                ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize,2f);
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(0.30980393f,0.32941177f,0.36078432f,1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered,new Vector4(0.40784314f,0.42745098f,0.4509804f,1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive,new Vector4(0.1254902f,0.13333334f,0.14509805f,1.0f));
            }
            ImGui.PushID(id);
            clicked=RexImGui.ImageButton(id,g.Binding,sz);
            bool hovered=ImGui.IsItemHovered();
            ImGui.PopID();
            if(selected){ImGui.PopStyleVar();ImGui.PopStyleColor(4);}else ImGui.PopStyleColor(3);
            if(hovered && !string.IsNullOrWhiteSpace(tip)) RexImGui.SetTooltip(tip);
        }
        else
        {
            string label=string.IsNullOrWhiteSpace(b.Text)?"Button":b.Text;
            clicked=RexImGui.Button(label+id,new Vector2(Math.Min(260,Math.Max(60,b.Width)),Math.Max(26,Math.Min(42,b.Height))));
            if(ImGui.IsItemHovered() && !string.IsNullOrWhiteSpace(tip)) RexImGui.SetTooltip(tip);
        }
        if(clicked&&enabled)b.PerformClick(); if(!enabled)ImGui.EndDisabled(); if(b.Width<80 && ImGui.GetContentRegionAvail().X>52)ImGui.SameLine();
    }

    private static void DrawCustomControl(Control c,string id)
    {
        int w=Math.Max(40,Math.Min(280,c.Width)),h=Math.Max(30,Math.Min(180,c.Height));
        try{using(Bitmap bmp=new Bitmap(Math.Max(1,c.Width),Math.Max(1,c.Height),System.Drawing.Imaging.PixelFormat.Format32bppArgb)){c.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height));ImageGpu g=UpdateControlImage(c,bmp);ImGui.Image(g.Binding,new Vector2(w,h));bool hov=ImGui.IsItemHovered();Vector2 min=ImGui.GetItemRectMin(),m=ImGui.GetIO().MousePos;int x=(int)((m.X-min.X)*c.Width/w),y=(int)((m.Y-min.Y)*c.Height/h);if(hov){InvokeMouse(c,"OnMouseMove",new MouseEventArgs(MouseButtons.None,0,x,y,0));if(ImGui.IsMouseClicked(ImGuiMouseButton.Left))InvokeMouse(c,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,x,y,0));if(ImGui.IsMouseReleased(ImGuiMouseButton.Left))InvokeMouse(c,"OnMouseUp",new MouseEventArgs(MouseButtons.Left,1,x,y,0));}}}catch{ImGui.TextDisabled(c.GetType().Name);}
    }
    private static void InvokeMouse(Control c,string name,MouseEventArgs e){try{var m=c.GetType().GetMethod(name,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);m?.Invoke(c,new object[]{e});}catch{}}

    private static byte[] canvasUploadScratch=Array.Empty<byte>();
    private const int MaxRetainedCanvasUploadScratch=2*1024*1024;
    private static void UploadCanvas(Bitmap bmp,System.Drawing.Rectangle dirty)
    {
        bool recreated=canvasTexture==null||canvasTexW!=bmp.Width||canvasTexH!=bmp.Height;
        if(recreated)
        {
            if(canvasTexture!=null){renderer.RemoveImGuiBinding(canvasTexture);canvasTexture.Dispose();}
            canvasTexture=gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
            canvasBinding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,canvasTexture);canvasTexW=bmp.Width;canvasTexH=bmp.Height;
            dirty=new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height);
        }
        dirty.Intersect(new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height));
        if(dirty.Width<=0||dirty.Height<=0)return;
        BitmapData d=bmp.LockBits(dirty,ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes=checked(dirty.Width*4);
            int total=checked(rowBytes*dirty.Height);
            int stride=d.Stride;
            if(stride==rowBytes)
            {
                gd.UpdateTexture(canvasTexture,d.Scan0,(uint)total,(uint)dirty.X,(uint)dirty.Y,0,(uint)dirty.Width,(uint)dirty.Height,1,0,0);
            }
            else
            {
                byte[] uploadBuffer;
                if(total<=MaxRetainedCanvasUploadScratch)
                {
                    if(canvasUploadScratch.Length<total)
                    {
                        int grown=Math.Max(total,Math.Min(MaxRetainedCanvasUploadScratch,Math.Max(65536,canvasUploadScratch.Length*2)));
                        canvasUploadScratch=new byte[grown];
                    }
                    uploadBuffer=canvasUploadScratch;
                }
                else
                {
                    // Large dirty rectangles are exceptional. Do not permanently pin/retain their
                    // full size after a resize or one full-canvas refresh.
                    uploadBuffer=new byte[total];
                }
                int absStride=Math.Abs(stride);
                for(int row=0;row<dirty.Height;row++)
                {
                    int srcRow=stride>=0?row:(dirty.Height-1-row);
                    IntPtr src=IntPtr.Add(d.Scan0,srcRow*absStride);
                    Marshal.Copy(src,uploadBuffer,row*rowBytes,rowBytes);
                }
                GCHandle pin=GCHandle.Alloc(uploadBuffer,GCHandleType.Pinned);
                try
                {
                    gd.UpdateTexture(canvasTexture,pin.AddrOfPinnedObject(),(uint)total,(uint)dirty.X,(uint)dirty.Y,0,(uint)dirty.Width,(uint)dirty.Height,1,0,0);
                }
                finally{pin.Free();}
            }
        }
        finally{bmp.UnlockBits(d);}
    }
    internal static void DrawCustomDecalHoverPreview(string name)
    {
        if(string.IsNullOrWhiteSpace(name)||!ImGui.IsItemHovered())return;
        try
        {
            string root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
            string path=Path.Combine(root,"Assets","decals",name.ToLowerInvariant()+".png");
            if(!File.Exists(path))path=Path.Combine(AppContext.BaseDirectory,"Assets","decals",name.ToLowerInvariant()+".png");
            if(!File.Exists(path))return;
            if(!decalPreviewCache.TryGetValue(path,out ImageGpu gpu))
            {
                using Bitmap b=new Bitmap(path);gpu=UploadBitmapPersistent(b);decalPreviewCache[path]=gpu;
            }
            gpu.LastUseTick=Environment.TickCount64;
            float max=280f,scale=Math.Min(1f,Math.Min(max/Math.Max(1,gpu.W),max/Math.Max(1,gpu.H)));
            RexImGui.BeginTooltip();ImGui.Text(name);ImGui.Image(gpu.Binding,new Vector2(Math.Max(1,gpu.W*scale),Math.Max(1,gpu.H*scale)));ImGui.EndTooltip();
        }
        catch{}
    }

    private static ImageGpu GetImage(Image img)
    {
        ImageGpu g;
        long now=Environment.TickCount64;
        if(imageCache.TryGetValue(img,out g)){g.LastUseTick=now;return g;}
        using(Bitmap b=new Bitmap(img.Width,img.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using(Graphics x=Graphics.FromImage(b)){x.Clear(Color.Transparent);x.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;x.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;x.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;x.DrawImageUnscaled(img,0,0);}
            g=UploadBitmapPersistent(b);g.LastUseTick=now;imageCache[img]=g;return g;
        }
    }

    private static void DisposeImageGpu(ImageGpu g)
    {
        if(g==null)return;
        try{renderer.RemoveImGuiBinding(g.Texture);g.Texture.Dispose();}catch{}
    }

    private static void EmergencyClearTransientGpuCaches()
    {
        // Called only after SwapBuffers, so no current ImGui draw list can still reference these
        // bindings. All sources remain available from disk/CPU state and are recreated lazily.
        foreach(var g in imageCache.Values)DisposeImageGpu(g);imageCache.Clear();
        foreach(var g in controlCache.Values)DisposeImageGpu(g);controlCache.Clear();
        foreach(var g in decalPreviewCache.Values)DisposeImageGpu(g);decalPreviewCache.Clear();
        DisposeCreatureHoverImageCache();
        try
        {
            DisposeCreatureAtlasBindings(false);
            creatureAtlasCache?.ClearResident();
        }
        catch{}
        // World creature icons keep their own "prepared" flag; reset it so the next frame
        // re-prepares the full palette in one batch instead of resolving icons one by one.
        WorldResetCreatureIcons();
        imageGpuLastCleanupTick=Environment.TickCount64;
    }

    private static long ReadEditorWorkingSet(out long privateBytes,out long managedBytes)
    {
        privateBytes=0;managedBytes=0;
        try{managedBytes=GC.GetTotalMemory(false);}catch{}
        try
        {
            using var p=Process.GetCurrentProcess();
            privateBytes=p.PrivateMemorySize64;
            return p.WorkingSet64;
        }
        catch{return 0;}
    }

    private static void ProcessEditorMemoryPressure(bool runtimeActive)
    {
        long now=Environment.TickCount64;
        if(editorMemoryPressurePurgeActive)return;
        // Checking Task Manager-style working set four times a second is enough; Process refreshes
        // are not free and RAM cannot meaningfully explode between individual 60 Hz frames.
        if(editorMemoryPressureLastCheckTick!=0&&now-editorMemoryPressureLastCheckTick<250)return;
        editorMemoryPressureLastCheckTick=now;
        long beforePrivate,beforeManaged;
        long before=ReadEditorWorkingSet(out beforePrivate,out beforeManaged);
        if(before<=EditorMemoryPressureThresholdBytes)return;
        // World-card capture is a D3D11 lifetime-critical operation: do NOT compact the entire
        // managed/native heap, finalize textures, and force EmptyWorkingSet between GPU captures.
        // The previous crash occurred immediately after that aggressive pass. This deferral is
        // bounded by private bytes (not the misleading post-EmptyWorkingSet resident size), so a
        // runaway region still gets the standard emergency cleanup at 1.5 GiB committed.
        if(mainEditorTab==MainEditorTab.WorldEditor&&worldPreviewMode==WorldRoomPreviewMode.Rendered&&
           WorldRenderedWarmupActive&&beforePrivate<1536L*1024L*1024L)
        {
            if(now-editorMemoryPressureLastDeferredLogTick>=2000)
            {
                editorMemoryPressureLastDeferredLogTick=now;
                Log($"WORLD rendered active: defer pressure purge until capture queue idle workingMB={before/1048576.0:0.0} privateMB={beforePrivate/1048576.0:0.0} pending={WorldRenderedWarmupTotal-WorldRenderedWarmupDone}");
            }
            return;
        }
        // A just-completed purge can temporarily refault a few pages. Do not thrash every frame,
        // except for a true >620 MiB emergency where the next pass is allowed immediately.
        if(before<EditorMemoryPressureAggressiveBytes&&editorMemoryPressureLastPurgeTick!=0&&now-editorMemoryPressureLastPurgeTick<1200)return;
        editorMemoryPressureLastPurgeTick=now;editorMemoryPressurePurgeActive=true;
        int serial=++editorMemoryPressureEventSerial;
        bool aggressive=before>=EditorMemoryPressureAggressiveBytes;
        Log($"MEMORY PRESSURE #{serial} begin workingMB={before/1048576.0:0.0} privateMB={beforePrivate/1048576.0:0.0} managedMB={beforeManaged/1048576.0:0.0} aggressive={aggressive}");
        try
        {
            // GPU/native caches first. They are invisible to GC and were the biggest reason an
            // apparently small managed heap could still leave the process hundreds of MB high.
            // Native Veldrid/D3D11 bindings may still be referenced by the just-submitted
            // ImGui frame.  In Rendered World warmup we used to SKIP this idle fence,
            // then immediately dispose the same texture views / GPU resource sets.
            // A successful fence is mandatory before native cache destruction, even
            // while the World card queue is busy.
            bool memoryPurgeGpuIdle=false;
            try{gd?.WaitForIdle();memoryPurgeGpuIdle=true;}
            catch(Exception ex){Log("MEMORY PRESSURE GPU idle wait failed; GPU cache purge skipped: "+ex);}
            if(memoryPurgeGpuIdle)
            {
                try{EmergencyClearTransientGpuCaches();}catch(Exception ex){Log("MEMORY PRESSURE transient cache purge: "+ex.Message);}
                try{WorldEmergencyMemoryPurge(aggressive);}catch(Exception ex){Log("MEMORY PRESSURE world purge: "+ex.Message);}
            }

            // The live Rain World renderer is intentionally disposable. If it is not the viewport
            // currently on screen, do not wait the normal idle timeout under memory pressure.
            if(memoryPurgeGpuIdle&&!runtimeActive&&rainWorldRuntimeRenderer!=null)
            {
                try{rainWorldRuntimeRenderer.Dispose();}catch{}
                rainWorldRuntimeRenderer=null;rainWorldRuntimeInitAttempted=false;rainWorldRuntimeInitError=string.Empty;rainWorldRuntimeInactiveSince=-1;
                try{runtimeAtmosphere.Reset();}catch{}
            }
            try{core?.ImGuiEmergencyMemoryPurge(aggressive);}catch(Exception ex){Log("MEMORY PRESSURE core purge: "+ex.Message);}

            // LOH/native Bitmap wrappers are finally collectible only after the cache owners above
            // release them. Compact at this action boundary, wait finalizers, then collect once more.
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode=System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2,GCCollectionMode.Forced,true,true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2,GCCollectionMode.Forced,true,true);
            }
            catch{}
            try
            {
                using var proc=Process.GetCurrentProcess();
                // -1/-1 is the documented EmptyWorkingSet-style trim. It actually returns resident
                // pages to Windows; it is not a diagnostic memory dump file.
                SetProcessWorkingSetSize(proc.Handle,new IntPtr(-1),new IntPtr(-1));
            }
            catch{}

            long afterPrivate,afterManaged;long after=ReadEditorWorkingSet(out afterPrivate,out afterManaged);
            // If the first cache-only pass did not get below the trigger, immediately escalate once.
            // This still preserves the newest undo tail, but releases older bitmap-heavy history and
            // every non-visible World cache instead of waiting for another 1.2 s watchdog cycle.
            if(after>EditorMemoryPressureThresholdBytes&&!aggressive&&memoryPurgeGpuIdle)
            {
                Log($"MEMORY PRESSURE #{serial} escalating workingMB={after/1048576.0:0.0}");
                try{WorldEmergencyMemoryPurge(true);}catch{}
                try{core?.ImGuiEmergencyMemoryPurge(true);}catch{}
                try
                {
                    System.Runtime.GCSettings.LargeObjectHeapCompactionMode=System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(2,GCCollectionMode.Forced,true,true);GC.WaitForPendingFinalizers();GC.Collect(2,GCCollectionMode.Forced,true,true);
                }
                catch{}
                try{using var proc=Process.GetCurrentProcess();SetProcessWorkingSetSize(proc.Handle,new IntPtr(-1),new IntPtr(-1));}catch{}
                after=ReadEditorWorkingSet(out afterPrivate,out afterManaged);
            }
            Log($"MEMORY PRESSURE #{serial} end workingMB={before/1048576.0:0.0}->{after/1048576.0:0.0} privateMB={beforePrivate/1048576.0:0.0}->{afterPrivate/1048576.0:0.0} managedMB={beforeManaged/1048576.0:0.0}->{afterManaged/1048576.0:0.0} targetMB={EditorMemoryPressureTargetBytes/1048576}");
        }
        finally{editorMemoryPressurePurgeActive=false;}
    }

    private static void TrimTransientImageGpuCache()
    {
        long now=Environment.TickCount64;
        if(imageGpuLastCleanupTick!=0&&now-imageGpuLastCleanupTick<1000)return;
        imageGpuLastCleanupTick=now;

        if(imageCache.Count>0)
        {
            long total=0;
            foreach(ImageGpu value in imageCache.Values)total+=value.EstimatedBytes;
            List<KeyValuePair<Image,ImageGpu>> entries=new List<KeyValuePair<Image,ImageGpu>>(imageCache);
            entries.Sort(delegate(KeyValuePair<Image,ImageGpu> a,KeyValuePair<Image,ImageGpu> b){return a.Value.LastUseTick.CompareTo(b.Value.LastUseTick);});
            for(int i=0;i<entries.Count;i++)
            {
                Image key=entries[i].Key;ImageGpu value=entries[i].Value;long age=now-value.LastUseTick;
                // Never dispose an image that was used by a just-submitted frame. Allow a short
                // temporary overshoot and trim it on the next cleanup pass instead.
                if(age<1000)break;
                bool idle=age>=ImageGpuIdleMs;if(!idle&&total<=ImageGpuBudgetBytes)break;
                ImageGpu current;if(!imageCache.TryGetValue(key,out current)||!object.ReferenceEquals(current,value))continue;
                imageCache.Remove(key);total-=value.EstimatedBytes;DisposeImageGpu(value);
            }
        }

        // Custom decal hover previews used to live forever after the first hover. Keep only a
        // small recent GPU working set; source PNGs remain on disk and reload on demand.
        if(decalPreviewCache.Count>0)
        {
            long total=0;foreach(ImageGpu value in decalPreviewCache.Values)total+=value.EstimatedBytes;
            List<KeyValuePair<string,ImageGpu>> entries=new List<KeyValuePair<string,ImageGpu>>(decalPreviewCache);
            entries.Sort(delegate(KeyValuePair<string,ImageGpu> a,KeyValuePair<string,ImageGpu> b){return a.Value.LastUseTick.CompareTo(b.Value.LastUseTick);});
            for(int i=0;i<entries.Count;i++)
            {
                string key=entries[i].Key;ImageGpu value=entries[i].Value;long age=now-value.LastUseTick;
                if(age<1000)break;bool idle=age>=ImageGpuIdleMs;if(!idle&&total<=DecalGpuBudgetBytes)break;
                ImageGpu current;if(!decalPreviewCache.TryGetValue(key,out current)||!object.ReferenceEquals(current,value))continue;
                decalPreviewCache.Remove(key);total-=value.EstimatedBytes;DisposeImageGpu(value);
            }
        }

        // Drawn WinForms controls can be recreated when inspector/preferences pages change. The old
        // dictionary kept those Control instances (and their textures) alive for the whole process.
        if(controlCache.Count>0)
        {
            long total=0;foreach(ImageGpu value in controlCache.Values)total+=value.EstimatedBytes;
            List<KeyValuePair<Control,ImageGpu>> entries=new List<KeyValuePair<Control,ImageGpu>>(controlCache);
            entries.Sort(delegate(KeyValuePair<Control,ImageGpu> a,KeyValuePair<Control,ImageGpu> b){return a.Value.LastUseTick.CompareTo(b.Value.LastUseTick);});
            for(int i=0;i<entries.Count;i++)
            {
                Control key=entries[i].Key;ImageGpu value=entries[i].Value;long age=now-value.LastUseTick;
                if(age<1000)break;bool idle=age>=ImageGpuIdleMs;if(!idle&&total<=ControlGpuBudgetBytes)break;
                ImageGpu current;if(!controlCache.TryGetValue(key,out current)||!object.ReferenceEquals(current,value))continue;
                controlCache.Remove(key);total-=value.EstimatedBytes;DisposeImageGpu(value);
            }
        }
    }
    private static ImageGpu UpdateControlImage(Control c,Bitmap bmp){ImageGpu g;if(!controlCache.TryGetValue(c,out g)||g.W!=bmp.Width||g.H!=bmp.Height){if(g!=null)DisposeImageGpu(g);g=UploadBitmapPersistent(bmp);controlCache[c]=g;return g;}g.LastUseTick=Environment.TickCount64;BitmapData d=bmp.LockBits(new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height),ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);try{gd.UpdateTexture(g.Texture,d.Scan0,(uint)(Math.Abs(d.Stride)*bmp.Height),0,0,0,(uint)bmp.Width,(uint)bmp.Height,1,0,0);}finally{bmp.UnlockBits(d);}return g;}
    private static ImageGpu UploadBitmapPersistent(Bitmap bmp){Texture t=gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));BitmapData d=bmp.LockBits(new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height),ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);try{gd.UpdateTexture(t,d.Scan0,(uint)(Math.Abs(d.Stride)*bmp.Height),0,0,0,(uint)bmp.Width,(uint)bmp.Height,1,0,0);}finally{bmp.UnlockBits(d);}return new ImageGpu{Texture=t,Binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,t),W=bmp.Width,H=bmp.Height,LastUseTick=Environment.TickCount64};}
    private static void DisposeGpu(){DisposeOfficialRenderPreviewGpu();WorldMapReset();WorldDisposePreviewCache();WorldFlushRetiredPreviewGpu();if(canvasTexture!=null){renderer.RemoveImGuiBinding(canvasTexture);canvasTexture.Dispose();}foreach(var g in imageCache.Values){try{renderer.RemoveImGuiBinding(g.Texture);g.Texture.Dispose();}catch{}}imageCache.Clear();foreach(var g in controlCache.Values){try{renderer.RemoveImGuiBinding(g.Texture);g.Texture.Dispose();}catch{}}controlCache.Clear();foreach(var g in decalPreviewCache.Values){try{renderer.RemoveImGuiBinding(g.Texture);g.Texture.Dispose();}catch{}}decalPreviewCache.Clear();DisposeCreatureHoverImageCache();}

    private static void DisposeOfficialRenderPreviewGpu()
    {
        if(officialRenderPreviewGpu==null)return;
        try{renderer.RemoveImGuiBinding(officialRenderPreviewGpu.Texture);officialRenderPreviewGpu.Texture.Dispose();}catch{}
        officialRenderPreviewGpu=null;officialRenderPreviewLoadedPath=string.Empty;officialRenderPreviewLoadedTicks=-1;
    }

    private static ImageGpu GetOfficialRenderPreviewGpu()
    {
        string path=core?.ImGuiOfficialRenderPreviewPath??string.Empty;
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return officialRenderPreviewGpu;
        long ticks;try{ticks=File.GetLastWriteTimeUtc(path).Ticks;}catch{return officialRenderPreviewGpu;}
        if(officialRenderPreviewGpu!=null&&string.Equals(path,officialRenderPreviewLoadedPath,StringComparison.OrdinalIgnoreCase)&&ticks==officialRenderPreviewLoadedTicks)return officialRenderPreviewGpu;
        try
        {
            using var src=new Bitmap(path);
            using var copy=new Bitmap(src.Width,src.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using(var g=Graphics.FromImage(copy)){g.Clear(Color.Transparent);g.DrawImage(src,0,0,src.Width,src.Height);}
            ImageGpu fresh=UploadBitmapPersistent(copy);
            DisposeOfficialRenderPreviewGpu();
            officialRenderPreviewGpu=fresh;officialRenderPreviewLoadedPath=path;officialRenderPreviewLoadedTicks=ticks;
        }
        catch{}
        return officialRenderPreviewGpu;
    }

    private static void DrawOfficialRenderWindow()
    {
        bool open=showOfficialRenderWindow;
        ImGui.SetNextWindowSize(new Vector2(1040,720),ImGuiCond.FirstUseEver);
        if(!ImGui.Begin("Official Drizzle Render",ref open,ImGuiWindowFlags.NoCollapse)){ImGui.End();showOfficialRenderWindow=open;return;}
        showOfficialRenderWindow=open;
        bool running=core.ImGuiOfficialRenderRunning;
        float progress=Math.Clamp(core.ImGuiOfficialRenderProgress,0f,1f);
        string status=core.ImGuiOfficialRenderStatus??string.Empty;
        ImGui.Text(running?"Rendering with pinned Drizzle...":"Official render");
        ImGui.SameLine();ImGui.TextDisabled($"{core.ImGuiOfficialRenderElapsedSeconds:0.0}s");
        RexImGui.ProgressBar(progress,new Vector2(-1,24),$"{progress*100f:0}%");
        ImGui.TextWrapped(status);
        RexImGui.Separator();

        Vector2 avail=ImGui.GetContentRegionAvail();
        float controlsH=46f;
        Vector2 previewArea=new Vector2(Math.Max(100f,avail.X),Math.Max(120f,avail.Y-controlsH));
        RexImGui.BeginChild("##official_render_preview",previewArea,true);
        ImageGpu gpu=GetOfficialRenderPreviewGpu();
        if(gpu!=null&&gpu.W>0&&gpu.H>0)
        {
            Vector2 pa=ImGui.GetContentRegionAvail();
            float sc=Math.Min(pa.X/gpu.W,pa.Y/gpu.H);sc=Math.Max(.01f,sc);
            Vector2 sz=new Vector2(gpu.W*sc,gpu.H*sc);
            Vector2 cur=ImGui.GetCursorPos();
            ImGui.SetCursorPos(cur+new Vector2(Math.Max(0,(pa.X-sz.X)*.5f),Math.Max(0,(pa.Y-sz.Y)*.5f)));
            ImGui.Image(gpu.Binding,sz);
        }
        else
        {
            Vector2 pa=ImGui.GetContentRegionAvail();
            string waiting=running?"Waiting for the first official camera to finish...":"No render preview available.";
            Vector2 ts=ImGui.CalcTextSize(waiting);
            ImGui.SetCursorPos(ImGui.GetCursorPos()+new Vector2(Math.Max(0,(pa.X-ts.X)*.5f),Math.Max(0,(pa.Y-ts.Y)*.5f)));
            ImGui.TextDisabled(waiting);
        }
        ImGui.EndChild();
        if(running)
        {
            if(RexImGui.Button("Cancel Render",new Vector2(150,32)))core.ImGuiCancelOfficialRender();
        }
        else
        {
            if(RexImGui.Button("Close",new Vector2(120,32)))showOfficialRenderWindow=false;
        }
        ImGui.SameLine();
        if(RexImGui.Button("Open Render Folder",new Vector2(180,32)))core.ImGuiOpenOfficialRenderFolder();
        ImGui.End();
    }

    private static void DrawResizeLevel()
    {
        if(core==null||core.Document==null){showResizeLevel=false;return;}
        ImGui.SetNextWindowSize(new Vector2(980,570),ImGuiCond.FirstUseEver);
        if(!ImGui.Begin("Resize Level",ref showResizeLevel,ImGuiWindowFlags.NoCollapse)){ImGui.End();return;}

        float leftW=350f;
        RexImGui.BeginChild("##resize_level_controls",new Vector2(leftW,-50),true);
        ImGui.Text("Level Size");RexImGui.Separator();
        bool tileChanged=false;
        tileChanged|=RexImGui.InputInt("Width",ref resizeW);
        tileChanged|=RexImGui.InputInt("Height",ref resizeH);
        resizeW=Math.Clamp(resizeW,1,999);resizeH=Math.Clamp(resizeH,1,999);
        if(tileChanged&&!resizeSizeSync)
        {
            resizeSizeSync=true;
            resizeScreenW=Math.Max(0f,(resizeW-20f)/52f);
            resizeScreenH=Math.Max(0f,(resizeH-3f)/40f);
            resizeSizeSync=false;
        }
        bool screenChanged=false;
        ImGui.SetNextItemWidth(140);screenChanged|=RexImGui.InputFloat("Screen Width",ref resizeScreenW,.125f,1f,"%.3f");
        ImGui.SetNextItemWidth(140);screenChanged|=RexImGui.InputFloat("Screen Height",ref resizeScreenH,.125f,1f,"%.3f");
        resizeScreenW=Math.Clamp(resizeScreenW,0f,99f);resizeScreenH=Math.Clamp(resizeScreenH,0f,99f);
        if(screenChanged&&!resizeSizeSync)
        {
            resizeSizeSync=true;
            resizeW=Math.Clamp((int)MathF.Truncate(resizeScreenW*52f+20f),1,999);
            resizeH=Math.Clamp((int)MathF.Truncate(resizeScreenH*40f+3f),1,999);
            resizeSizeSync=false;
        }

        ImGui.Spacing();ImGui.Text("Border Tiles");RexImGui.Separator();
        RexImGui.InputInt("Left",ref resizeL);RexImGui.InputInt("Top",ref resizeT);RexImGui.InputInt("Right",ref resizeR);RexImGui.InputInt("Bottom",ref resizeB);
        resizeL=Math.Clamp(resizeL,0,999);resizeT=Math.Clamp(resizeT,0,999);resizeR=Math.Clamp(resizeR,0,999);resizeB=Math.Clamp(resizeB,0,999);

        ImGui.Spacing();ImGui.Text("Fill Layers");RexImGui.Separator();
        RexImGui.Checkbox("Layer 1",ref resizeFill1);ImGui.SameLine();RexImGui.Checkbox("Layer 2",ref resizeFill2);ImGui.SameLine();RexImGui.Checkbox("Layer 3",ref resizeFill3);

        ImGui.Spacing();ImGui.Text("Options");RexImGui.Separator();
        RexImGui.Checkbox("Auto-place Cameras",ref resizeAuto);
        RexImGui.Checkbox("Shadowed",ref resizeShadow);

        ImGui.Spacing();RexImGui.Separator();
        ImGui.TextDisabled($"Current: {core.Document.Width} x {core.Document.Height} tiles");
        ImGui.TextDisabled($"New:     {resizeW} x {resizeH} tiles");
        ImGui.TextWrapped("After Resize, choose whether to recreate the room contents or keep the existing content where it still fits.");
        ImGui.EndChild();

        ImGui.SameLine();
        RexImGui.BeginChild("##resize_level_preview",new Vector2(0,-50),true);
        ImGui.Text("Room-size preview");ImGui.SameLine();ImGui.TextDisabled($"{resizeW} x {resizeH} tiles");
        Vector2 avail=ImGui.GetContentRegionAvail();
        float footer=28f;
        Vector2 p0=ImGui.GetCursorScreenPos();
        Vector2 area=new Vector2(Math.Max(100f,avail.X),Math.Max(100f,avail.Y-footer));
        ImGui.InvisibleButton("##resize_level_preview_canvas",area);
        var dl=ImGui.GetWindowDrawList();
        dl.AddRectFilled(p0,p0+area,ImGui.GetColorU32(new Vector4(.075f,.083f,.10f,1f)),3f);

        int oldW=Math.Max(1,core.Document.Width),oldH=Math.Max(1,core.Document.Height);
        float maxW=Math.Max(oldW,resizeW),maxH=Math.Max(oldH,resizeH);
        float scale=Math.Max(.01f,Math.Min((area.X-34f)/maxW,(area.Y-34f)/maxH));
        Vector2 origin=p0+new Vector2((area.X-maxW*scale)*.5f,(area.Y-maxH*scale)*.5f);
        Vector2 old1=origin+new Vector2(oldW*scale,oldH*scale);
        Vector2 new1=origin+new Vector2(resizeW*scale,resizeH*scale);
        dl.AddRectFilled(origin,new1,ImGui.GetColorU32(new Vector4(.047f,.055f,.067f,1f)));
        if(resizeFill1)dl.AddRectFilled(origin,new1,ImGui.GetColorU32(new Vector4(55/255f,70/255f,110/255f,.50f)));
        if(resizeFill2)dl.AddRectFilled(origin,new1,ImGui.GetColorU32(new Vector4(38/255f,75/255f,66/255f,.42f)));
        if(resizeFill3)dl.AddRectFilled(origin,new1,ImGui.GetColorU32(new Vector4(78/255f,49/255f,47/255f,.42f)));
        dl.AddRect(origin,old1,ImGui.GetColorU32(new Vector4(.95f,.55f,.25f,.72f)),0,ImDrawFlags.None,1.5f);
        dl.AddRect(origin,new1,ImGui.GetColorU32(new Vector4(.42f,.82f,1f,1f)),0,ImDrawFlags.None,2f);

        float ix=Math.Clamp(resizeL,0,resizeW)*scale,iy=Math.Clamp(resizeT,0,resizeH)*scale;
        float iw=Math.Max(1,resizeW-Math.Clamp(resizeL,0,resizeW)-Math.Clamp(resizeR,0,resizeW))*scale;
        float ih=Math.Max(1,resizeH-Math.Clamp(resizeT,0,resizeH)-Math.Clamp(resizeB,0,resizeH))*scale;
        dl.AddRect(origin+new Vector2(ix,iy),origin+new Vector2(ix+iw,iy+ih),ImGui.GetColorU32(new Vector4(1f,1f,1f,.88f)),0,ImDrawFlags.None,1f);

        List<CameraData> cams=resizeAuto
            ? LevelDocument.CalculateAuthoringCameraPositions(resizeW,resizeH,resizeL,resizeT,resizeR,resizeB)
            : new List<CameraData>{new CameraData(1f,1f)};
        uint outer=ImGui.GetColorU32(new Vector4(.25f,1f,.32f,.95f));
        uint inner=ImGui.GetColorU32(new Vector4(1f,.24f,.24f,.95f));
        for(int i=0;i<cams.Count;i++)
        {
            CameraData c=cams[i];
            Vector2 co=origin+new Vector2(c.X*scale,c.Y*scale);
            dl.AddRect(co,co+new Vector2(70f*scale,40f*scale),outer,0,ImDrawFlags.None,1.5f);
            Vector2 ci=origin+new Vector2((c.X+9.4f)*scale,(c.Y+.8f)*scale);
            dl.AddRect(ci,ci+new Vector2(51.2f*scale,38.4f*scale),inner,0,ImDrawFlags.None,1.5f);
        }
        ImGui.TextDisabled($"Orange = current  |  Blue = resized  |  cameras: {cams.Count}");
        ImGui.EndChild();

        RexImGui.Separator();
        if(RexImGui.Button("Resize",new Vector2(120,34)))
        {
            pendingResizeSettings=new NewLevelSettings{
                Width=Math.Max(1,resizeW),Height=Math.Max(1,resizeH),
                BufferLeft=Math.Max(0,resizeL),BufferTop=Math.Max(0,resizeT),BufferRight=Math.Max(0,resizeR),BufferBottom=Math.Max(0,resizeB),
                Fill1=resizeFill1,Fill2=resizeFill2,Fill3=resizeFill3,AutoCameras=resizeAuto,Shadowed=resizeShadow
            };
            ImGui.OpenPopup("Confirm Resize Level##rex");
        }
        ImGui.SameLine();if(RexImGui.Button("Cancel",new Vector2(120,34)))showResizeLevel=false;

        bool resizeConfirmOpen=true;
        if(RexImGui.BeginPopupModal("Confirm Resize Level##rex",ref resizeConfirmOpen,ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted("Wish to delete everything in this room?");
            if(pendingResizeSettings!=null)
                ImGui.TextDisabled($"{core.Document.Width} x {core.Document.Height} -> {pendingResizeSettings.Width} x {pendingResizeSettings.Height}");
            ImGui.Spacing();
            ImGui.TextDisabled("Yes = recreate room contents.  No = resize and keep existing content where possible.");
            ImGui.Spacing();
            if(RexImGui.Button("Yes",new Vector2(100,30)))
            {
                if(pendingResizeSettings!=null)core.ImGuiResizeLevel(pendingResizeSettings,true);
                showResizeLevel=false;ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();if(RexImGui.Button("No",new Vector2(100,30)))
            {
                if(pendingResizeSettings!=null)core.ImGuiResizeLevel(pendingResizeSettings,false);
                showResizeLevel=false;ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
        ImGui.End();
    }

    private static void DrawNewLevel()
    {
        ImGui.SetNextWindowSize(new Vector2(980,570),ImGuiCond.FirstUseEver);
        if(!ImGui.Begin("Create Level",ref showNewLevel,ImGuiWindowFlags.NoCollapse)){ImGui.End();return;}

        float leftW=350f;
        RexImGui.BeginChild("##new_level_controls",new Vector2(leftW,-50),true);
        ImGui.Text("Level Size");RexImGui.Separator();
        bool tileChanged=false;
        tileChanged|=RexImGui.InputInt("Width",ref newW);
        tileChanged|=RexImGui.InputInt("Height",ref newH);
        newW=Math.Clamp(newW,1,999);newH=Math.Clamp(newH,1,999);
        if(tileChanged&&!newSizeSync)
        {
            newSizeSync=true;
            newScreenW=Math.Max(0f,(newW-20f)/52f);
            newScreenH=Math.Max(0f,(newH-3f)/40f);
            newSizeSync=false;
        }
        bool screenChanged=false;
        ImGui.SetNextItemWidth(140);screenChanged|=RexImGui.InputFloat("Screen Width",ref newScreenW,.125f,1f,"%.3f");
        ImGui.SetNextItemWidth(140);screenChanged|=RexImGui.InputFloat("Screen Height",ref newScreenH,.125f,1f,"%.3f");
        newScreenW=Math.Clamp(newScreenW,0f,99f);newScreenH=Math.Clamp(newScreenH,0f,99f);
        if(screenChanged&&!newSizeSync)
        {
            newSizeSync=true;
            newW=Math.Clamp((int)MathF.Truncate(newScreenW*52f+20f),1,999);
            newH=Math.Clamp((int)MathF.Truncate(newScreenH*40f+3f),1,999);
            newSizeSync=false;
        }

        ImGui.Spacing();ImGui.Text("Border Tiles");RexImGui.Separator();
        RexImGui.InputInt("Left",ref newL);RexImGui.InputInt("Top",ref newT);RexImGui.InputInt("Right",ref newR);RexImGui.InputInt("Bottom",ref newB);
        newL=Math.Clamp(newL,0,999);newT=Math.Clamp(newT,0,999);newR=Math.Clamp(newR,0,999);newB=Math.Clamp(newB,0,999);
        ImGui.Spacing();ImGui.Text("Fill Layers");RexImGui.Separator();
        RexImGui.Checkbox("Layer 1",ref newFill1);ImGui.SameLine();RexImGui.Checkbox("Layer 2",ref newFill2);ImGui.SameLine();RexImGui.Checkbox("Layer 3",ref newFill3);
        ImGui.Spacing();ImGui.Text("Options");RexImGui.Separator();
        RexImGui.Checkbox("Auto-place Cameras",ref newAuto);
        RexImGui.Checkbox("Shadowed",ref newShadow);
        ImGui.EndChild();

        ImGui.SameLine();
        RexImGui.BeginChild("##new_level_preview",new Vector2(0,-50),true);
        ImGui.Text("Room-size preview");
        ImGui.SameLine();ImGui.TextDisabled($"{newW} x {newH} tiles");
        Vector2 avail=ImGui.GetContentRegionAvail();
        float footer=28f;
        Vector2 p0=ImGui.GetCursorScreenPos();
        Vector2 area=new Vector2(Math.Max(100f,avail.X),Math.Max(100f,avail.Y-footer));
        ImGui.InvisibleButton("##new_level_preview_canvas",area);
        var dl=ImGui.GetWindowDrawList();
        uint panel=ImGui.GetColorU32(new Vector4(.075f,.083f,.10f,1f));
        dl.AddRectFilled(p0,p0+area,panel,3f);
        float scale=Math.Min((area.X-30f)/Math.Max(1,newW),(area.Y-30f)/Math.Max(1,newH));
        scale=Math.Max(.01f,scale);
        float rw=newW*scale,rh=newH*scale;
        Vector2 room0=p0+new Vector2((area.X-rw)*.5f,(area.Y-rh)*.5f);
        Vector2 room1=room0+new Vector2(rw,rh);
        dl.AddRectFilled(room0,room1,ImGui.GetColorU32(new Vector4(.047f,.055f,.067f,1f)));
        if(newFill1)dl.AddRectFilled(room0,room1,ImGui.GetColorU32(new Vector4(55/255f,70/255f,110/255f,1f)));
        if(newFill2)dl.AddRectFilled(room0,room1,ImGui.GetColorU32(new Vector4(38/255f,75/255f,66/255f,.78f)));
        if(newFill3)dl.AddRectFilled(room0,room1,ImGui.GetColorU32(new Vector4(78/255f,49/255f,47/255f,.78f)));
        dl.AddRect(room0,room1,ImGui.GetColorU32(new Vector4(.72f,.74f,.79f,1f)),0,ImDrawFlags.None,1f);

        float ix=Math.Clamp(newL,0,newW)*scale,iy=Math.Clamp(newT,0,newH)*scale;
        float iw=Math.Max(1,newW-Math.Clamp(newL,0,newW)-Math.Clamp(newR,0,newW))*scale;
        float ih=Math.Max(1,newH-Math.Clamp(newT,0,newH)-Math.Clamp(newB,0,newH))*scale;
        dl.AddRect(room0+new Vector2(ix,iy),room0+new Vector2(ix+iw,iy+ih),ImGui.GetColorU32(new Vector4(1,1,1,.95f)),0,ImDrawFlags.None,1f);

        List<CameraData> cams=newAuto
            ? LevelDocument.CalculateAuthoringCameraPositions(newW,newH,newL,newT,newR,newB)
            : new List<CameraData>{new CameraData(1f,1f)};
        uint outer=ImGui.GetColorU32(new Vector4(.25f,1f,.32f,.95f));
        uint inner=ImGui.GetColorU32(new Vector4(1f,.24f,.24f,.95f));
        for(int i=0;i<cams.Count;i++)
        {
            CameraData c=cams[i];
            Vector2 co=room0+new Vector2(c.X*scale,c.Y*scale);
            dl.AddRect(co,co+new Vector2(70f*scale,40f*scale),outer,0,ImDrawFlags.None,1.5f);
            Vector2 ci=room0+new Vector2((c.X+9.4f)*scale,(c.Y+.8f)*scale);
            dl.AddRect(ci,ci+new Vector2(51.2f*scale,38.4f*scale),inner,0,ImDrawFlags.None,1.5f);
        }
        ImGui.TextDisabled($"Screen grid: {Math.Max(0f,(newW-20f)/52f):0.###} x {Math.Max(0f,(newH-3f)/40f):0.###}  |  cameras: {cams.Count}");
        ImGui.EndChild();

        RexImGui.Separator();
        if(RexImGui.Button("Create",new Vector2(120,34)))
        {
            NewLevelSettings settings=new NewLevelSettings{Width=Math.Max(1,newW),Height=Math.Max(1,newH),BufferLeft=Math.Max(0,newL),BufferTop=Math.Max(0,newT),BufferRight=Math.Max(0,newR),BufferBottom=Math.Max(0,newB),Fill1=newFill1,Fill2=newFill2,Fill3=newFill3,AutoCameras=newAuto,Shadowed=newShadow};
            showNewLevel=false;RequestUnsavedAction("Create room",()=>{WorldEndRenderedPreviewLevelMode();core.ImGuiCreateLevel(settings);});
        }
        ImGui.SameLine();if(RexImGui.Button("Cancel",new Vector2(120,34)))showNewLevel=false;
        ImGui.End();
    }

    private enum PrefTab{General,Editor,Controls,Appearance,Performance,Drizzle,Rendering,Preview,Light,Assets,Cameras,Files,Mods,LiveLink,Advanced}
    private static PrefTab prefTab;
    private static readonly (PrefTab,string)[] prefTabs={(PrefTab.General,"General"),(PrefTab.Editor,"Editor"),(PrefTab.Controls,"Controls / Input"),(PrefTab.Appearance,"Appearance"),(PrefTab.Performance,"Performance"),(PrefTab.Drizzle,"Drizzle"),(PrefTab.Rendering,"Rendering / Export"),(PrefTab.Light,"Light Editor"),(PrefTab.Assets,"Tiles & Assets"),(PrefTab.Cameras,"Cameras"),(PrefTab.Files,"Files & Saving"),(PrefTab.Mods,"MODS"),(PrefTab.Advanced,"Advanced / Debug")};
    private static void DrawPreferences(){ImGui.SetNextWindowSize(new Vector2(900,650),ImGuiCond.FirstUseEver);if(!ImGui.Begin("Preferences",ref showPreferences)){ImGui.End();return;}RexImGui.BeginChild("##nav",new Vector2(200,0),true);foreach(var t in prefTabs)if(RexImGui.Selectable(t.Item2,prefTab==t.Item1))prefTab=t.Item1;ImGui.EndChild();ImGui.SameLine();RexImGui.BeginChild("##body",new Vector2(0,-38));bool changed=DrawPrefBody();ImGui.EndChild();if(changed){core.ImGuiApplyPreferences();SyncDebugLoggingPreference();}RexImGui.Separator();if(RexImGui.Button("Close")){showPreferences=false;keybindCaptureId=string.Empty;keybindCaptureModifierMask=0;}ImGui.End();}
    private static bool DrawPrefBody(){bool c=false;switch(prefTab){case PrefTab.General:c|=General();break;case PrefTab.Editor:c|=Editor();break;case PrefTab.Controls:c|=Controls();break;case PrefTab.Appearance:c|=Appearance();break;case PrefTab.Performance:c|=Performance();break;case PrefTab.Drizzle:c|=Drizzle();break;case PrefTab.Rendering:c|=Rendering();break;case PrefTab.Preview:c|=Preview();break;case PrefTab.Light:c|=Light();break;case PrefTab.Assets:c|=Assets();break;case PrefTab.Cameras:c|=Cameras();break;case PrefTab.Files:c|=Files();break;case PrefTab.Mods:c|=Mods();break;case PrefTab.LiveLink:c|=LiveLink();break;case PrefTab.Advanced:c|=Advanced();break;}return c;}
    private static void H(string s){ImGui.Text(s);RexImGui.Separator();}
    private static bool P(string s,ref int v){return RexImGui.SliderInt(s,ref v,0,100,"%d%%");}
    private static bool B(string s,ref bool v){return RexImGui.Checkbox(s,ref v);}
    private static bool I(string s,ref int v,int a,int b){return RexImGui.SliderInt(s,ref v,a,b);}
    private static bool D(string s,ref double v,double a,double b){float x=(float)v;bool c=RexImGui.SliderFloat(s,ref x,(float)a,(float)b,"%.1fx");if(c)v=x;return c;}
    private static bool T(string s,ref string v){return RexImGui.InputText(s,ref v,1024);}
    private static bool General(){H("General");bool c=false;if(ComboString("Theme",ref prefs.Theme,new[]{"Purple Comfy","Rain World (Experimental)","AdobeInspired","Comfortable Dark Cyan","Darky","Enemymouse","Everforest","Excellency","Future Dark","Gold","Green Leaf","Modern","Moonlight","Photoshop","Visual Studio","Discord Dark (Legacy)","Light","Classic"})){ApplyImGuiTheme();c=true;}ImGui.BeginDisabled();T("Language",ref prefs.Language);ImGui.EndDisabled();c|=B("Reopen last room on startup",ref prefs.ReopenLastRoom);c|=B("Confirm before closing unsaved room",ref prefs.ConfirmUnsavedClose);c|=B("Remember last Edit Mode + selected layer",ref prefs.RememberEditModeAndLayer);c|=I("Recent room files limit",ref prefs.RecentFilesLimit,1,50);c|=I("Recent projects limit",ref prefs.RecentProjectsLimit,1,50);return c;}
    private static bool Editor(){H("Editor");bool c=false;c|=P("Grid opacity",ref prefs.GridOpacity);c|=B("Show mouse tile coordinates",ref prefs.ShowMouseTileCoordinates);c|=B("Show layer colors",ref prefs.ShowLayerColors);c|=P("Ghost opacity",ref prefs.GhostOpacity);c|=B("Hide unavailable tools on invalid layers",ref prefs.HideUnavailableTools);c|=P("Brush preview opacity",ref prefs.BrushPreviewOpacity);c|=B("Camera boundary overlays",ref prefs.CameraBoundaryOverlays);c|=B("Show object IDs / debug names",ref prefs.ShowObjectDebugNames);c|=D("Scroll / zoom sensitivity",ref prefs.ScrollZoomSensitivity,.1,4);
        ImGui.Text("Shortcut node visibility");RexImGui.Separator();
        bool n=false;n|=B("Room exits",ref prefs.ShowNodeRoomExits);n|=B("Creature dens",ref prefs.ShowNodeCreatureDens);n|=B("Scavenger transports",ref prefs.ShowNodeScavTransports);n|=B("Side exits",ref prefs.ShowNodeSideExits);n|=B("Sky exits",ref prefs.ShowNodeSkyExits);n|=B("Sea exits",ref prefs.ShowNodeSeaExits);n|=B("Hives",ref prefs.ShowNodeHives);n|=B("Garbage holes",ref prefs.ShowNodeGarbageHoles);
        if(n&&core!=null){core.ShowNodeRoomExits=prefs.ShowNodeRoomExits;core.ShowNodeCreatureDens=prefs.ShowNodeCreatureDens;core.ShowNodeScavTransports=prefs.ShowNodeScavTransports;core.ShowNodeSideExits=prefs.ShowNodeSideExits;core.ShowNodeSkyExits=prefs.ShowNodeSkyExits;core.ShowNodeSeaExits=prefs.ShowNodeSeaExits;core.ShowNodeHives=prefs.ShowNodeHives;core.ShowNodeGarbageHoles=prefs.ShowNodeGarbageHoles;core.ImGuiRefreshView();}c|=n;return c;}
    private static void KeybindInfoRow(string command,string binding){ImGui.TableNextRow();ImGui.TableSetColumnIndex(0);ImGui.TextUnformatted(command);ImGui.TableSetColumnIndex(1);ImGui.TextDisabled(binding);}
    private static void KeybindSectionRow(string title){ImGui.TableNextRow();ImGui.TableSetColumnIndex(0);ImGui.TextColored(new Vector4(.72f,.76f,1f,1f),title);}
    private static bool KeybindEditableRow(string id,string command,ref string binding)
    {
        bool changed=false;ImGui.TableNextRow();ImGui.TableSetColumnIndex(0);ImGui.TextUnformatted(command);ImGui.TableSetColumnIndex(1);
        bool capturing=string.Equals(keybindCaptureId,id,StringComparison.Ordinal);string shown=capturing?(keybindCaptureModifierMask!=0?"Press key / mouse... ("+KeybindCompose(keybindCaptureModifierMask,string.Empty)+")":"Press key / mouse..."):(string.IsNullOrWhiteSpace(binding)?"None":binding);
        if(RexImGui.Button(shown+"##"+id,new Vector2(Math.Max(120f,ImGui.GetContentRegionAvail().X),0f)))
        {
            if(capturing){keybindCaptureId=string.Empty;keybindCaptureModifierMask=0;}
            else{keybindCaptureId=id;keybindCaptureFrame=ImGui.GetFrameCount();keybindCaptureModifierMask=0;}
        }
        if(capturing&&TryCaptureKeybind(out string captured)){binding=captured;keybindCaptureId=string.Empty;keybindCaptureModifierMask=0;changed=true;}
        return changed;
    }
    private static bool Controls()
    {
        H("Controls / Input");bool changed=false;
        if(ImGui.BeginTable("##keybinds",2,ImGuiTableFlags.BordersInnerH|ImGuiTableFlags.RowBg|ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Command",ImGuiTableColumnFlags.WidthStretch,.54f);ImGui.TableSetupColumn("Keybind",ImGuiTableColumnFlags.WidthStretch,.46f);ImGui.TableHeadersRow();
            KeybindSectionRow("General");
            changed|=KeybindEditableRow("key_create_level","Create level",ref prefs.KeyCreateLevel);changed|=KeybindEditableRow("key_new_project","New project",ref prefs.KeyNewProject);changed|=KeybindEditableRow("key_load_project","Load project",ref prefs.KeyLoadProject);changed|=KeybindEditableRow("key_save_room","Save room",ref prefs.KeySaveRoom);changed|=KeybindEditableRow("key_save_project","Save project",ref prefs.KeySaveProject);changed|=KeybindEditableRow("key_save_as","Save as",ref prefs.KeySaveAs);changed|=KeybindEditableRow("key_load_room","Load room",ref prefs.KeyLoadRoom);changed|=KeybindEditableRow("key_grid","Grid toggle",ref prefs.KeyGridToggle);changed|=KeybindEditableRow("key_tab","Switch Level / World tab",ref prefs.KeySwitchEditorTab);changed|=KeybindEditableRow("key_undo","Undo",ref prefs.KeyUndo);changed|=KeybindEditableRow("key_redo","Redo",ref prefs.KeyRedo);changed|=KeybindEditableRow("key_copy","Copy selection",ref prefs.KeyCopy);changed|=KeybindEditableRow("key_paste","Paste selection",ref prefs.KeyPaste);changed|=KeybindEditableRow("key_preview_toggle","Preview mode",ref prefs.KeyPreviewToggle);
            KeybindSectionRow("Edit modes");
            changed|=KeybindEditableRow("key_mode_env","Environment",ref prefs.KeyModeEnvironment);changed|=KeybindEditableRow("key_mode_geo","Geometry",ref prefs.KeyModeGeometry);changed|=KeybindEditableRow("key_mode_tiles","Tiles",ref prefs.KeyModeTiles);changed|=KeybindEditableRow("key_mode_cameras","Cameras",ref prefs.KeyModeCameras);changed|=KeybindEditableRow("key_mode_light","Light",ref prefs.KeyModeLight);changed|=KeybindEditableRow("key_mode_effects","Effects",ref prefs.KeyModeEffects);changed|=KeybindEditableRow("key_mode_props","Props",ref prefs.KeyModeProps);changed|=KeybindEditableRow("key_mode_misc","Misc",ref prefs.KeyModeMisc);changed|=KeybindEditableRow("key_render","Render level",ref prefs.KeyRenderLevel);changed|=KeybindEditableRow("key_mode_preview","Preview",ref prefs.KeyModePreview);changed|=KeybindEditableRow("key_mode_devtools","DevTools",ref prefs.KeyModeDevTools);
            KeybindSectionRow("Canvas / Geometry / Tiles");
            changed|=KeybindEditableRow("key_cycle_layer","Cycle layer / rotate Geometry mask",ref prefs.KeyCycleWorkLayer);changed|=KeybindEditableRow("key_layer1","Layer 1 (toggle in Geometry)",ref prefs.KeyWorkLayer1);changed|=KeybindEditableRow("key_layer2","Layer 2 (toggle in Geometry)",ref prefs.KeyWorkLayer2);changed|=KeybindEditableRow("key_layer3","Layer 3 (toggle in Geometry)",ref prefs.KeyWorkLayer3);changed|=KeybindEditableRow("key_geom_up","Geometry up",ref prefs.KeyGeometryUp);changed|=KeybindEditableRow("key_geom_down","Geometry down",ref prefs.KeyGeometryDown);changed|=KeybindEditableRow("key_geom_prev","Geometry previous",ref prefs.KeyGeometryPrevious);changed|=KeybindEditableRow("key_geom_next","Geometry next",ref prefs.KeyGeometryNext);changed|=KeybindEditableRow("key_brush_prev","Brush / asset previous",ref prefs.KeyBrushPrevious);changed|=KeybindEditableRow("key_brush_next","Brush / asset next",ref prefs.KeyBrushNext);changed|=KeybindEditableRow("key_rotate","Rotate",ref prefs.KeyRotate);changed|=KeybindEditableRow("key_pan","Pan",ref prefs.KeyPan);changed|=KeybindEditableRow("key_zoom","Zoom",ref prefs.KeyZoom);changed|=KeybindEditableRow("key_force","Force placement",ref prefs.KeyForcePlacement);changed|=KeybindEditableRow("key_force_geo","Force geometry",ref prefs.KeyForceGeometry);changed|=KeybindEditableRow("key_rect","Rectangle brush modifier",ref prefs.KeyGeometryRectangleModifier);changed|=KeybindEditableRow("key_circle","Circle brush modifier",ref prefs.KeyGeometryCircleModifier);changed|=KeybindEditableRow("key_line","Line brush",ref prefs.KeyGeometryLine);changed|=KeybindEditableRow("key_select","Area selection modifier",ref prefs.KeyAreaSelectionModifier);
            KeybindSectionRow("Props");
            changed|=KeybindEditableRow("key_prop_left","Left / previous group",ref prefs.KeyPropLeft);changed|=KeybindEditableRow("key_prop_right","Right / next group",ref prefs.KeyPropRight);changed|=KeybindEditableRow("key_prop_up","Up / previous item",ref prefs.KeyPropUp);changed|=KeybindEditableRow("key_prop_down","Down / next item",ref prefs.KeyPropDown);changed|=KeybindEditableRow("key_prop_place","Place prop",ref prefs.KeyPropPlace);changed|=KeybindEditableRow("key_prop_sample","Sample prop",ref prefs.KeyPropSample);changed|=KeybindEditableRow("key_prop_delete","Delete prop",ref prefs.KeyPropDelete);
            KeybindSectionRow("DevTools");
            changed|=KeybindEditableRow("key_devtools_delete","Delete selected runtime placement",ref prefs.KeyDevToolsDelete);
            KeybindSectionRow("World Editor");
            changed|=KeybindEditableRow("key_world_layout","Layout mode",ref prefs.KeyWorldModeLayout);changed|=KeybindEditableRow("key_world_map","Map mode",ref prefs.KeyWorldModeMap);changed|=KeybindEditableRow("key_world_creatures","Creatures mode",ref prefs.KeyWorldModeCreatures);changed|=KeybindEditableRow("key_world_view","Map Canon / Dev view",ref prefs.KeyWorldMapToggleView);changed|=KeybindEditableRow("key_world_brush","Map brush mode",ref prefs.KeyWorldMapBrushMode);changed|=KeybindEditableRow("key_world_mat_prev","Map material previous",ref prefs.KeyWorldMapMaterialPrevious);changed|=KeybindEditableRow("key_world_mat_next","Map material next",ref prefs.KeyWorldMapMaterialNext);changed|=KeybindEditableRow("key_world_shape_prev","Map brush shape previous",ref prefs.KeyWorldMapShapePrevious);changed|=KeybindEditableRow("key_world_shape_next","Map brush shape next",ref prefs.KeyWorldMapShapeNext);changed|=KeybindEditableRow("key_world_cancel","Cancel connection / pick",ref prefs.KeyWorldCancel);changed|=KeybindEditableRow("key_world_layer","Cycle room HUD map layer modifier",ref prefs.KeyWorldMapLayerModifier);changed|=KeybindEditableRow("key_world_reload","Reload world",ref prefs.KeyWorldReload);changed|=KeybindEditableRow("key_world_connect","Connect shortcut modifier",ref prefs.KeyWorldConnectModifier);changed|=KeybindEditableRow("key_world_disconnect","Disconnect shortcut modifier",ref prefs.KeyWorldDisconnectModifier);changed|=KeybindEditableRow("key_world_brush_size","Map brush size modifier",ref prefs.KeyWorldMapBrushSizeModifier);changed|=KeybindEditableRow("key_world_finish_path","Finish map brush path",ref prefs.KeyWorldMapFinishPath);
            ImGui.EndTable();
        }
        if(RexImGui.Button("Reset keybinds")){prefs.ResetKeybinds();keybindCaptureId=string.Empty;keybindCaptureModifierMask=0;changed=true;}
        return changed;
    }
    private static bool AppearanceColor(string label,ref string html,Vector3 fallback)
    {
        Vector3 value=fallback;try{Color cc=ColorTranslator.FromHtml(html);value=new Vector3(cc.R/255f,cc.G/255f,cc.B/255f);}catch{}
        if(!RexImGui.ColorEdit3(label,ref value,ImGuiColorEditFlags.NoInputs))return false;
        Color c=Color.FromArgb(255,(int)(Math.Clamp(value.X,0,1)*255),(int)(Math.Clamp(value.Y,0,1)*255),(int)(Math.Clamp(value.Z,0,1)*255));html=ColorTranslator.ToHtml(c);return true;
    }
    private static bool Appearance()
    {
        H("Appearance");bool c=false;
        c|=AppearanceColor("Canvas background",ref prefs.CanvasBackground,new Vector3(.75f,.75f,.75f));
        ImGui.Spacing();ImGui.TextDisabled("Geometry edit mode");
        c|=AppearanceColor("Solid / block color",ref prefs.GeometrySolidColor,new Vector3(0f,0f,0f));
        c|=AppearanceColor("Feature / pole color",ref prefs.GeometryFeatureColor,new Vector3(245f/255f,220f/255f,130f/255f));
        c|=P("Geometry overlay opacity",ref prefs.GeometryOverlayOpacity);c|=P("Layer 1 visualization",ref prefs.Layer1Opacity);c|=P("Layer 2 visualization",ref prefs.Layer2Opacity);c|=P("Layer 3 visualization",ref prefs.Layer3Opacity);c|=P("Light mask opacity",ref prefs.LightMaskOpacity);c|=P("Light shadow-preview opacity",ref prefs.LightShadowPreviewOpacity);c|=P("Preview ghost opacity",ref prefs.PreviewGhostOpacity);c|=B("Show tooltips",ref prefs.ShowTooltips);return c;
    }
    private static bool Performance(){H("Performance");bool c=false;c|=B("Background asset preload",ref prefs.BackgroundAssetPreload);c|=B("Preview cache",ref prefs.PreviewCacheEnabled);if(prefs.PreviewCacheEnabled)c|=I("Preview cache size (MB)",ref prefs.PreviewCacheSizeMb,16,8192);c|=B("Thumbnail cache",ref prefs.ThumbnailCacheEnabled);if(prefs.ThumbnailCacheEnabled)c|=I("Thumbnail cache size (MB)",ref prefs.ThumbnailCacheSizeMb,16,8192);c|=B("Lazy-load Tiles",ref prefs.LazyLoadTiles);c|=B("Lazy-load Props",ref prefs.LazyLoadProps);c|=B("Preload Light brushes",ref prefs.PreloadLightBrushes);c|=I("FPS limit",ref prefs.FpsLimit,15,240);return c;}
    private static bool Drizzle(){H("Drizzle");bool c=false;c|=B("Persistent Drizzle runtime",ref prefs.PersistentDrizzleRuntime);c|=B("Show render preview",ref prefs.ShowRenderPreview);return c;}
    private static bool Rendering(){H("Rendering / Export");bool c=false;ImGui.SetNextItemWidth(Math.Max(180f,ImGui.GetContentRegionAvail().X-105f));c|=T("##export_output",ref prefs.ExportOutputDirectory);ImGui.SameLine();if(RexImGui.Button("Browse...")){string initial=Directory.Exists(prefs.ExportOutputDirectory)?prefs.ExportOutputDirectory:string.Empty;RexFolderPicker("Choose export output directory",initial,path=>{prefs.ExportOutputDirectory=path;prefs.Save();});}ImGui.TextDisabled("Export output directory");c|=B("PNG compression mode",ref prefs.PngCompression);c|=B("Reuse Drizzle build",ref prefs.ReuseDrizzleBuild);c|=B("Shared Drizzle.Data cache",ref prefs.SharedDrizzleDataCache);c|=B("Generate debug renders",ref prefs.GenerateDebugRenders);c|=ComboString("Full Room Camera handling",ref prefs.FullRoomCameraHandling,new[]{"Automatic","Always","Never"});c|=B("Open output folder after export",ref prefs.OpenOutputFolderAfterExport);return c;}
    private static bool Preview(){H("Preview");bool c=false;c|=ComboString("Final preview default",ref prefs.FinalPreviewDefault,new[]{"Normal"});c|=ComboString("Preview resolution",ref prefs.PreviewResolution,new[]{"Normal"});c|=B("Render shadows",ref prefs.PreviewRenderShadows);c|=B("Render props",ref prefs.PreviewRenderProps);c|=B("Render effects",ref prefs.PreviewRenderEffects);c|=B("Render Light",ref prefs.PreviewRenderLight);c|=D("Camera movement speed",ref prefs.PreviewCameraMovementSpeed,.1,10);c|=B("Reset preview camera when opening room",ref prefs.ResetPreviewCameraOnRoomOpen);c|=B("Middle click Entrance",ref prefs.PreviewMiddleClickEntrance);return c;}
    private static bool Light(){H("Light Editor");bool c=false;c|=I("Brush rotation step",ref prefs.LightBrushRotationStep,1,90);c|=I("Brush resize step",ref prefs.LightBrushResizeStep,1,50);c|=P("Hover preview opacity",ref prefs.LightHoverPreviewOpacity);c|=P("Shadow preview opacity",ref prefs.LightShadowOpacity);c|=ComboString("Shadow preview quality",ref prefs.LightShadowQuality,new[]{"Low","Normal","High"});return c;}
    private static bool Assets(){H("Tiles & Assets");bool c=false;bool oldPersist=prefs.FavoriteAssetsPersistence;c|=B("Favorite assets persistence",ref prefs.FavoriteAssetsPersistence);if(oldPersist!=prefs.FavoriteAssetsPersistence)core.ImGuiFavoritePersistenceChanged();c|=B("Show unavailable / missing assets",ref prefs.ShowUnavailableAssets);return c;}
    private static bool Cameras(){H("Cameras");bool c=false;c|=B("Always show camera numbers",ref prefs.AlwaysShowCameraNumbers);c|=B("Show 16:9 / 4:3 boundaries",ref prefs.ShowCameraAspectBoundaries);c|=P("Camera overlay opacity",ref prefs.CameraOverlayOpacity);c|=B("Snap camera movement",ref prefs.SnapCameraMovement);c|=B("Show corner gizmos",ref prefs.ShowCornerGizmos);c|=B("Full Room Camera default",ref prefs.FullRoomCameraDefault);c|=D("Camera handle size",ref prefs.CameraHandleSize,.5,3);return c;}
    private static bool Files(){H("Files & Saving");bool c=false;c|=B("Auto-save",ref prefs.AutoSaveEnabled);c|=I("Auto-save interval (seconds)",ref prefs.AutoSaveIntervalSeconds,1,3600);c|=B("Backup before save",ref prefs.BackupBeforeSave);c|=I("Number of backups",ref prefs.NumberOfBackups,1,50);c|=B("Send old backups to Recycle Bin",ref prefs.RecycleOldBackups);c|=B("Preserve original formatting",ref prefs.PreserveOriginalFormatting);c|=B("Warn about unsupported room data",ref prefs.WarnUnsupportedRoomData);c|=B("Save recovery file on crash",ref prefs.SaveRecoveryOnCrash);return c;}
    private static bool Mods(){H("MODS");bool c=false;ImGui.TextDisabled("Optional region/mod integrations. All mods are disabled by default.");bool before=prefs.RegionKitEnabled;if(B("RegionKit (WIP)",ref prefs.RegionKitEnabled)){c=true;if(before&&!prefs.RegionKitEnabled)devTools.PreserveRegionKitMorePaletteStateForDisable();RexModSupport.RegionKitEnabled=prefs.RegionKitEnabled;if(before!=prefs.RegionKitEnabled){devRegionKitFadeSelection=0;WorldDisposeRuntimeRenderedCache();WorldMapMarkLayerDisplaysDirty();}}return c;}
    private static bool LiveLink(){H("Live Link");bool c=false;c|=B("Auto-connect to Rain World",ref prefs.AutoConnectRainWorld);c|=I("Connection port",ref prefs.LiveLinkPort,1024,65535);c|=B("Auto reload room after save",ref prefs.AutoReloadRoomAfterSave);c|=B("Push Light changes live",ref prefs.PushLightChangesLive);c|=B("Push props live",ref prefs.PushPropsLive);c|=B("Push voxel patches live",ref prefs.PushVoxelPatchesLive);c|=B("Highlight selected object in-game",ref prefs.HighlightSelectedObjectInGame);c|=B("Reconnect automatically",ref prefs.ReconnectAutomatically);return c;}
    private static bool Advanced(){H("Advanced / Debug");bool c=false;c|=B("Enable debug logging",ref prefs.EnableDebugLogging);c|=B("Verbose Drizzle log",ref prefs.VerboseDrizzleLog);c|=B("Geometry validation overlays",ref prefs.GeometryValidationOverlays);c|=B("Shortcut validation debug",ref prefs.ShortcutValidationDebug);if(RexImGui.Button("Open log folder")){string d=Path.GetDirectoryName(LogPath);Process.Start(new ProcessStartInfo("explorer.exe",d){UseShellExecute=true});}ImGui.SameLine();if(RexImGui.Button("Reset all settings")){bool regionKitWasEnabled=prefs.RegionKitEnabled;if(regionKitWasEnabled)devTools.PreserveRegionKitMorePaletteStateForDisable();var d=new RexEditorPreferences();prefs.CopyDefaultsFrom(d);RexModSupport.RegionKitEnabled=prefs.RegionKitEnabled;if(regionKitWasEnabled!=prefs.RegionKitEnabled){devRegionKitFadeSelection=0;WorldDisposeRuntimeRenderedCache();WorldMapMarkLayerDisplaysDirty();}c=true;}return c;}
}
