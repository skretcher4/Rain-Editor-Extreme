using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using ImGuiNET;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.628 - Layout quick-connect latches after the first Shift-click so the two-click gesture survives Shift release.
    // 0.3.631 - Gate rows are normalized against the current world before topology/save; foreign unresolved targets become explicit DISCONNECTED slots.
    // 0.3.627 - Gate connections: manual editing is global again; one-sided reciprocal links can be repaired without special gate/shelter filters.
    // 0.3.371 - compile hotfix for EXCLUSIVEROOM green-lane local variable scope.
    // 0.3.372 - official Drizzle cancellation race/state hotfix lives in Source/Rain_Editor_Xtreme.cs.
    // 0.3.370 - EXCLUSIVEROOM visual: green conditional lane + slugcat icon(s), no connection-semantic change.
    // 0.3.366 - File > Add Room can append room rows (or bootstrap a scratch world) from individual room TXT files.
    // 0.3.365 - World Editor top menu gains File > Save World File to... (canonical world_<REGION>.txt + map family export).
    // 0.3.363 - Map live edits patch only changed rooms; Layout gets RVE organization layers and
    // a complete Rain World CONDITIONAL LINKS editor (Exclusive/Hide/Replace/connection variants).
    // 0.3.362 - Map preview packing kept a stable authored canvas; first CRS line-condition authoring pass.
    // 0.3.361 - HUD Map room hover/select is restricted to the currently focused map layer.
    // 0.3.360 - Den RMB creature popup now hides spawns from non-selected timelines.
    // 0.3.359 - Timeline changes are no longer blocked by unsaved Map edits; Map mode keeps per-map drafts in memory.
    // 0.3.358 - Map mode is a literal whole-HUD-map viewport: no normal room cards/geometry are drawn underneath.
    // 0.3.356 - World Editor Map edit mode restores authored HUD-map positions/layers only inside the dedicated Map mode and previews original map PNG texels.
    // 0.3.355 - World Editor map-layer editing UI removed from Layout; all rooms remain visible/editable while authored HUD-map metadata is preserved for Map mode.
    // 0.3.354 - Den menu Lineage checkbox converts between vanilla normal-spawn and LINEAGE formats.
    // 0.3.353 - Den menu timeline editing + popup persistence; custom-region condition support is always available.
    // 0.3.352 - RMB den creature menu: select spawn, inspect LINEAGE/progression %, remove repeatedly, edit lineage chance.
    // 0.3.351 - World Editor Ctrl+Z undo / Ctrl+Y redo history for layout, connections and creatures.
    // 0.3.350 - Connection actions are never UI-disabled by shortcut metadata; resolved ShortcutEntrance is preferred with RoomExit fallback.
    // 0.3.337 - World Editor creature-den edit mode + source-faithful world spawner serialization.
    private enum MainEditorTab { LevelEditor, WorldEditor }
    private enum WorldRoomPreviewMode { Geometry, Rendered }
    private enum WorldConnectionEditMode { None, RemoveConnection, PickSourceShortcut, PickTargetShortcut }
    private enum WorldQuickConnectionMode { None, Remove, Connect }
    private enum WorldCrsConditionKind { MSC, Region, ModId, Raw }

    private sealed class WorldCrsConditionDraftToken
    {
        public WorldCrsConditionKind Kind=WorldCrsConditionKind.MSC;
        public bool Inverted;
        public string Value=string.Empty;
    }
    private static MainEditorTab mainEditorTab = MainEditorTab.LevelEditor;

    private sealed class WorldRoomAuthoredVariant
    {
        public string SourcePrefix = string.Empty;
        public int SourceLineIndex = -1;
        public readonly List<string> Connections = new();
        public string Flags = string.Empty;
    }

    private sealed class WorldRoom
    {
        public string Name = string.Empty;
        public readonly List<string> Connections = new();
        public string Flags = string.Empty;
        // Keep every authored ROOMS row for this physical room. Rain World preprocesses the world
        // file for the selected timeline before MappingRooms(), so duplicate room-name rows are
        // alternate timeline variants rather than duplicate cards. REX resolves one active variant
        // at a time and swaps Connections/Flags/SourceLineIndex to match WorldLoader semantics.
        public readonly List<WorldRoomAuthoredVariant> AuthoredVariants = new();
        public int ActiveAuthoredVariant = -1;
        public bool HasActiveWorldVariant;
        // Prefix parsed from the authored ROOMS line, e.g. "(White,Yellow){MSC,!TR}".
        // The RVE edits only the CRS {..} clause and preserves the Rain World timeline clause.
        public string WorldSourcePrefix = string.Empty;
        public int WorldSourceLineIndex = -1;
        public Vector2 CanonMapPos;
        public Vector2 DevMapPos;
        public Vector2 EditorPos;
        // RVE-only Layout organization layer. This never enters Rain World world/map files.
        public int LayoutLayer = 1;
        // Dedicated HUD-map edit position in ImGui coordinates (Y inverted from authored canonPos).
        public Vector2 MapEditorPos;
        public bool HasMapPos;
        public bool HasDevMapPos;
        // Rain World HUD-map depth. Layout ignores it; dedicated Map edit mode edits it.
        public int MapLayer = 0;
        public int OriginalMapLayer = 0;
        public string MapSubregion = string.Empty;
        public int MapRoomWidth;
        public int MapRoomHeight;
        public readonly List<Vector2> ExitNodeTiles = new();
        // One entry per RoomExit abstract node, aligned to Connections. This is the actual
        // ShortcutEntrance tile where the slugcat enters, resolved with ShortcutMapper semantics.
        public readonly List<Vector2> ExitShortcutTiles = new();
        public string PreviewPath = string.Empty;
        public string RoomTxtPath = string.Empty;
        public int GeometryWidth;
        public int GeometryHeight;
        // Rain World's realized Room crops #extraTiles from the authoring canvas. Keep the runtime
        // dimensions/buffers separately: World Editor cards still use the full source canvas, while
        // HUD.Map / MapRenderOutput / AbstractRoom.size must use only the cropped runtime room.
        public int RuntimeRoomWidth;
        public int RuntimeRoomHeight;
        public int RuntimeBufferLeft;
        public int RuntimeBufferTop;
        public int RuntimeBufferRight;
        public int RuntimeBufferBottom;
        public string GeometryError = string.Empty;
        public string RenderedInfo = string.Empty;
        public string RenderedError = string.Empty;
        public bool GeometryRuntimeFormat;
        public bool HasWater;
        public int WaterLevel=-1;
        public bool WaterInFront;
        public int ShortcutEntrances;
        public int ShortcutDots;
        public int RoomEntrances;
        public int CreatureDens;
        public int ScavengerHoles;

        // World Editor hot-path caches. These are derived-only and never serialized.
        // Connection/map helpers must not reread and reparse the same room TXT repeatedly, but
        // the file can change under a loaded world (Open in Level Editor saves to the same path),
        // so cache validity is keyed by path + file stamp and reprobed at low frequency.
        public ParsedGeometry GeometryCache;
        public string GeometryCacheSource = string.Empty;
        public int GeometryCacheLastUseFrame=int.MinValue;
        public long GeometryFileStampTicks;
        public long GeometryFileStampLength=-1;
        public long GeometryStampNextProbeTicks;
        public bool ConnectionShortcutMetadataReady;
        public bool GeometrySourceMissing;

        // AirPocket/settings lookup used to hit the filesystem once per visible room per frame.
        // Keep the resolved file, timestamp and parsed pockets on the room and only reprobe at a
        // staggered low frequency (timeline switches explicitly invalidate this cache).
        public string VisualSettingsCacheTimeline = string.Empty;
        public string VisualSettingsCachePath = string.Empty;
        public long VisualSettingsCacheStamp;
        public long VisualSettingsNextProbeTicks;
        public List<WorldAirPocketMapVisual> AirPocketVisualCache;
        public string AirPocketVisualCachePath = string.Empty;
        public long AirPocketVisualCacheStamp = long.MinValue;
        public string GeometryPreviewCacheKey = string.Empty;
        public bool[] WaterMaskCache;
        public int WaterMaskCacheWidth;
        public int WaterMaskCacheHeight;
        public int WaterMaskCacheBaseLevel=int.MinValue;
        public bool WaterMaskCacheHasWater;
        public long WaterMaskCacheSettingsStamp=long.MinValue;
        public string WaterMaskCacheSettingsPath=string.Empty;

        // Per-frame caches for world visibility/topology queries. Large regions call these from
        // connection lines, cards, hit-testing and inspectors in the same frame; avoid rebuilding
        // the same arrays and conditional-link decisions several times.
        public int VisualConnectionsFrame = -1;
        public string[] VisualConnectionsFrameCache;
        public int MatchesFilterFrame = -1;
        public bool MatchesFilterFrameCache;
    }

    private sealed class WorldLayoutSidecar
    {
        public int Version { get; set; } = 5;
        public Dictionary<string, float[]> Rooms { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> RoomLayers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, string> LayerNames { get; set; } = new();
        public int LayerCount { get; set; } = 1;
        public int ActiveLayer { get; set; } = 0;
        // RVE-only feature flag. The checkbox itself stays in the sidecar; when enabled it exposes
        // authoring UI for CRS syntax that is serialized into world_XX.txt only when the user edits it.
        public bool CustomRegionSupportMod { get; set; }
    }

    private static readonly List<WorldRoom> worldRooms = new();
    private static readonly Dictionary<string, WorldRoom> worldRoomByName = new(StringComparer.OrdinalIgnoreCase);
    // Rooms removed from the in-memory world stay here until Save World removes their canonical
    // ROOMS rows. The set is part of World undo/redo so an accidental delete is fully reversible.
    private static readonly HashSet<string> worldDeletedRooms = new(StringComparer.OrdinalIgnoreCase);
    // Transient locator for rooms created in this World Editor session. Add Room and successful
    // Render -> World Editor imports get a thick green card outline until another world is loaded.
    private static readonly HashSet<string> worldNewRoomHighlights = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ImageGpu> worldPreviewCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ImageGpu> worldGeometryPreviewCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<WorldRoom> worldGeometryVisibleThisFrame = new();
    private const long WorldGeometryCpuCacheBudgetBytes=24L*1024L*1024L;
    private sealed class WorldDeferredGeometryPreviewUpload
    {
        public string RoomName=string.Empty;
        public string CacheKey=string.Empty;
        public string CachePrefix=string.Empty;
        public Bitmap Bitmap;
    }
    // Geometry preview bitmaps are built during DrawUi, but Veldrid texture/binding creation is
    // deferred until after the frame has been submitted/presented. Creating a new ImGui binding
    // while the World Editor draw list was being assembled could terminate the process natively.
    private static readonly Queue<WorldDeferredGeometryPreviewUpload> worldDeferredGeometryPreviewUploads = new();
    private static readonly HashSet<string> worldDeferredGeometryPreviewKeys = new(StringComparer.OrdinalIgnoreCase);
    // Bindings referenced by the current ImGui draw list cannot be removed until that frame has
    // actually rendered. Rename/load operations retire them here and Program flushes them after swap.
    private static readonly List<ImageGpu> worldRetiredPreviewGpu = new();
    private static string worldFilePath = string.Empty;
    private static string worldMapPath = string.Empty;
    private static string worldRegion = string.Empty;
    private static string worldStatus = "Open a world_XX.txt to begin.";
    private static string worldSearch = string.Empty;
    private static string worldManualRoomDataRoot = string.Empty;
    private static int worldSelectedRoom = -1;
    private static Vector2 worldPan = new(160, 100);
    private static float worldZoom = .9f;
    // Viewport navigation is intentionally independent between the three World Editor surfaces.
    // Layout + Creatures share one viewport; Map owns its own; Rendered room cards own a third.
    private static Vector2 worldLayoutPan = new(160, 100);
    private static float worldLayoutZoom = .9f;
    // Canon/Dev and Rendered Map are different coordinate spaces and keep independent cameras.
    private static Vector2 worldMapPan = Vector2.Zero;
    private static float worldMapZoom = 1f;
    private static Vector2 worldMapRenderedViewPan = Vector2.Zero;
    private static float worldMapRenderedViewZoom = 1f;
    private static bool worldMapRenderedViewViewportInitialized;
    private static Vector2 worldRenderedPan = new(160, 100);
    private static float worldRenderedZoom = .9f;
    private static float worldInspectorWidth = 250f;
    private static bool worldFitPending;
    // Post-load barrier: never build undo snapshots or new GPU preview/atlas bindings in the same
    // frame that a WorldLoad finishes. Frame 1 is UI-neutral, frame 2 draws topology without new
    // preview GPU resources, then normal World Editor behavior resumes.
    private static int worldPostLoadGuardFrames;
    private static bool worldPostLoadSafeDraw;
    private static bool worldShowConnections = true;
    private static WorldRoomPreviewMode worldPreviewMode = WorldRoomPreviewMode.Geometry;
    private static bool worldShowNames = true;
    private static bool worldShowShortcutsWindow;
    // Editor-sidecar feature flag. It gates Custom Regions Support authoring UI, while the authored
    // conditional prefix itself is real CRS syntax in world_XX.txt.
    private static bool worldCustomRegionSupportMod=true;
    private static DateTime worldLayoutLastChangeUtc=DateTime.MinValue;
    // RVE-only Layout organization layers. 0 = ALL, 1..LayerCount are authored editor layers.
    private static int worldLayoutLayer=0;
    private static int worldLayoutLayerCount=1;
    private static readonly Dictionary<int,string> worldLayoutLayerNames=new();
    private static bool worldLayoutLayerOverlayHovered;
    private static int worldConditionalRoomIndex=-1;
    private static bool worldConditionalPopupPending;
    private static readonly List<WorldCrsConditionDraftToken> worldConditionalDraft=new();
    private static int worldRenameRoomIndex=-1;
    private static bool worldRenameRoomPopupPending;
    private static string worldRenameRoomName=string.Empty;
    private static string worldRenameRoomStatus=string.Empty;
    private static bool worldDirtyLayout;
    private static bool worldProjectAutosaveBusy;
    // World source files stay action-boundary autosaved, but the .RE manifest can contain hundreds
    // of MiB of embedded preview-cache data. Rewriting that file after every room drag/connection
    // made every World Editor action stall. Debounce only the heavy manifest write; authored world
    // files/sidecars are still persisted immediately.
    private static bool worldProjectManifestAutosavePending;
    private static DateTime worldProjectManifestAutosaveDueUtc=DateTime.MinValue;
    private const double WorldProjectManifestAutosaveDelaySeconds=30.0;
    private static bool worldDirtyConnections;
    private static readonly HashSet<string> worldDirtyConnectionRooms = new(StringComparer.OrdinalIgnoreCase);
    private static WorldConnectionEditMode worldConnectionEditMode;
    private static int worldConnectionSourceRoom = -1;
    private static int worldConnectionSourceExit = -1;
    private static WorldQuickConnectionMode worldQuickConnectionMode;
    private static int worldQuickConnectionSourceRoom = -1;
    private static int worldQuickConnectionSourceExit = -1;
    private static bool worldDraggingRoom;
    private static int worldDraggingRoomIndex = -1;
    private static int worldPreviewLoadsThisFrame;
    private static int worldRenderedQuickLoadsThisFrame;
    // Perf 2026-10-24: quick-card per-frame allowance for the current frame. The default of 1 keeps
    // every pre-existing quick-preview behavior; the Rendered quick-first strip raises it for the
    // duration of its own iteration and restores 1 in finally.
    private static int worldRenderedQuickLoadsCapThisFrame=1;
    private static int worldRenderedDiskCacheLoadsThisFrame;
    private static int worldUiFrameSerial;
    private static int worldViewportInputFrame=int.MinValue;
    // Reload drops an entire Rendered-card generation during DrawUi, but the old GPU bindings are
    // intentionally retired only after the current frame is submitted. Run one compacting GC +
    // working-set trim immediately after that safe GPU retirement boundary, before the next frame
    // can start rebuilding cards. This keeps repeated Reload from accumulating the process high-water
    // working set without forcing GC in the middle of an active room capture.
    private static bool worldRenderedReloadMemoryTrimPending;

    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process,IntPtr minimumWorkingSetSize,IntPtr maximumWorkingSetSize);

    private static void WorldProcessPendingRenderedReloadMemoryTrim()
    {
        if(!worldRenderedReloadMemoryTrimPending)return;
        worldRenderedReloadMemoryTrimPending=false;
        long beforeManaged=0,beforeWorking=0,afterManaged=0,afterWorking=0;
        try{beforeManaged=GC.GetTotalMemory(false);}catch{}
        try{using var p=System.Diagnostics.Process.GetCurrentProcess();beforeWorking=p.WorkingSet64;}catch{}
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
            using var p=System.Diagnostics.Process.GetCurrentProcess();
            SetProcessWorkingSetSize(p.Handle,new IntPtr(-1),new IntPtr(-1));
            afterWorking=p.WorkingSet64;
        }
        catch{}
        try{afterManaged=GC.GetTotalMemory(false);}catch{}
        Log($"WORLD rendered reload RAM reset managedMB={beforeManaged/1048576.0:0.0}->{afterManaged/1048576.0:0.0} workingMB={beforeWorking/1048576.0:0.0}->{afterWorking/1048576.0:0.0}");
    }
    // Camera motion is presentation state. Rendered-card/map caches are invalidated by authored
    // content changes, never by a pan/zoom timer.
    // DevInterface.MiniMap.Scale in Dev View is exactly 2 pixels per room tile. map_XX stores
    // RoomPanel.devPos directly in DevTools screen coordinates, so do NOT multiply it again.
    private const float WorldDevTileScale = 2f;
    private const float WorldFallbackRoomW = 96f;
    private const float WorldFallbackRoomH = 58f;

    private static void WorldEmergencyMemoryPurge(bool aggressive)
    {
        // Preserve only what can be visible/current. Everything else is a derived World Editor
        // cache and is rebuilt from world/room/settings files on demand.
        try{WorldTrimGeometryPreviewGpuWorkingSet();}catch{}
        try{WorldTrimRuntimeRenderedGpuWorkingSet();}catch{}
        try{WorldTrimGeometryCpuWorkingSet();}catch{}

        WorldRoom selected=WorldSelectedRoomOrNull();
        foreach(WorldRoom room in worldRooms)
        {
            if(room==null)continue;
            bool keepGeometry=ReferenceEquals(room,selected)||worldGeometryVisibleThisFrame.Contains(room);
            if(aggressive&&!keepGeometry)
            {room.GeometryCache=null;room.GeometryCacheSource=string.Empty;room.GeometryCacheLastUseFrame=int.MinValue;}
            if(!ReferenceEquals(room,selected))
            {
                room.WaterMaskCache=null;room.WaterMaskCacheWidth=room.WaterMaskCacheHeight=0;
                room.AirPocketVisualCache=null;room.AirPocketVisualCachePath=string.Empty;room.AirPocketVisualCacheStamp=long.MinValue;
            }
        }

        // If the World rendered runtime is not on screen, keeping any of its room/atlas state is
        // waste. If it is on screen, keep immutable pipelines but drop hidden capture targets.
        if(mainEditorTab!=MainEditorTab.WorldEditor||worldPreviewMode!=WorldRoomPreviewMode.Rendered)
        {
            try{WorldDisposeRuntimeRenderedCache();}catch{}
            try{WorldDisposeRenderedRuntimeRenderer();}catch{}
        }
        else if(!WorldRenderedWarmupActive)
        {
            try{worldRenderedRuntimeRenderer?.ReleaseStaticCaptureTargets();}catch{}
        }

        if(aggressive&&mainEditorTab!=MainEditorTab.WorldEditor)
        {
            try{WorldDisposePreviewCache();}catch{}
        }
        try{WorldFlushRetiredPreviewGpu();}catch{}
    }

    private static void SetMainEditorTab(MainEditorTab tab)
    {
        if(tab==MainEditorTab.WorldEditor&&!ProjectWorldEditorAvailable())tab=MainEditorTab.LevelEditor;
        if(mainEditorTab==tab)return;
        if(tab==MainEditorTab.WorldEditor&&mainEditorTab==MainEditorTab.LevelEditor&&renderedPreviewLevelMode)
            WorldFlushRenderedPreviewEditsBeforeWorldTab();
        // The World rendered-card runtime is deliberately separate from the live Level Editor
        // renderer. Never keep the card renderer resident after leaving the World Editor.
        if(tab!=MainEditorTab.WorldEditor)WorldDisposeRenderedRuntimeRenderer();
        mainEditorTab=tab;
        if(tab!=MainEditorTab.WorldEditor){WorldCancelConnectionEdit();worldQuickConnectionMode=WorldQuickConnectionMode.None;worldQuickConnectionSourceRoom=-1;worldQuickConnectionSourceExit=-1;}
        if(tab==MainEditorTab.WorldEditor)
        {
            worldDraggingRoom=false;worldDraggingRoomIndex=-1;
            if(worldRooms.Count==0)
            {
                bool loadedProjectWorld=false;
                try
                {
                    if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
                    {
                        string projectWorld=ProjectCanonicalWorldPath(currentProject);
                        string editorWorld=ProjectWorldEditorPathForSource(currentProject,projectWorld);
                        if(!string.IsNullOrWhiteSpace(editorWorld)&&File.Exists(editorWorld)){WorldLoad(editorWorld);loadedProjectWorld=true;}
                    }
                }
                catch(Exception ex){Log("PROJECT deferred WorldLoad failed: "+ex.Message);}
                if(!loadedProjectWorld)WorldTryAutoLoadFromCurrentLevel();
            }
            if(worldPreviewMode==WorldRoomPreviewMode.Rendered)WorldBeginRenderedWarmup();
            if(prefs!=null&&!prefs.WorldEditorShortcutsShown)
            {
                worldShowShortcutsWindow=true;
                prefs.WorldEditorShortcutsShown=true;
                try{prefs.Save();}catch{}
            }
        }
    }

    private static void DrawWorldShortcutsWindow()
    {
        if(!worldShowShortcutsWindow)return;
        const string popupName="Shortcuts and commands";
        // This is guidance shown on first World Editor entry, so make it a real modal instead of
        // a loose utility window: centered, above the editor and with the background blocked/dimmed.
        ImGui.OpenPopup(popupName);
        ImGuiViewportPtr vp=ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(vp.WorkPos+vp.WorkSize*.5f,ImGuiCond.Appearing,new Vector2(.5f,.5f));
        ImGui.SetNextWindowSize(new Vector2(560,0),ImGuiCond.Appearing);
        bool open=worldShowShortcutsWindow;
        if(!RexImGui.BeginPopupModal(popupName,ref open,ImGuiWindowFlags.AlwaysAutoResize|ImGuiWindowFlags.NoCollapse))
        {
            worldShowShortcutsWindow=open;
            return;
        }
        ImGui.TextUnformatted(prefs.KeyUndo+" undo | "+prefs.KeyRedo+" redo");
        ImGui.TextUnformatted(prefs.KeyWorldModeLayout+" / "+prefs.KeyWorldModeMap+" / "+prefs.KeyWorldModeCreatures+": Layout / Map / Creatures");
        ImGui.TextUnformatted("Map: "+prefs.KeyWorldMapToggleView+" Canon/Dev | "+prefs.KeyWorldMapBrushMode+" Brush mode | "+prefs.KeyWorldMapMaterialPrevious+"/"+prefs.KeyWorldMapMaterialNext+" brush material | "+prefs.KeyWorldMapShapePrevious+"/"+prefs.KeyWorldMapShapeNext+" brush shape | "+prefs.KeyWorldMapBrushSizeModifier+"+Wheel brush size");
        ImGui.TextUnformatted("hold "+prefs.KeyWorldDisconnectModifier+" + click a highlighted connected shortcut: disconnect it");
        ImGui.TextUnformatted("hold "+prefs.KeyWorldConnectModifier+" + click 2 highlighted free shortcuts: connect them");
        ImGui.TextUnformatted("Right Click a room to see what you can do with it");
        ImGui.TextWrapped("Use timeline to configure creatures for each campaign (can add modded campaigns by using the modded campaign ID)");
        ImGui.TextWrapped("Go to map mode to organize the map-in game and see how it looks (checks rendered preview)");
        ImGui.EndPopup();
        worldShowShortcutsWindow=open;
    }

    private static void DrawTabsMenu()
    {
        if(!RexImGui.BeginMenu("Tabs"))return;
        bool level=mainEditorTab==MainEditorTab.LevelEditor;
        bool world=mainEditorTab==MainEditorTab.WorldEditor;
        if(RexImGui.MenuItem("Level Editor",null,level))SetMainEditorTab(MainEditorTab.LevelEditor);
        if(ProjectWorldEditorAvailable()&&RexImGui.MenuItem("World Editor",null,world))SetMainEditorTab(MainEditorTab.WorldEditor);
        ImGui.EndMenu();
    }

    private static string NormalizeRegionFromRoom(string room)
    {
        if(string.IsNullOrWhiteSpace(room))return string.Empty;
        int us=room.IndexOf('_');
        return (us>0?room[..us]:room).Trim().ToUpperInvariant();
    }

    private static string FindCaseInsensitiveFile(string directory,string fileName)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(directory)||!Directory.Exists(directory))return string.Empty;
            string exact=Path.Combine(directory,fileName);if(File.Exists(exact))return exact;
            return Directory.EnumerateFiles(directory).FirstOrDefault(f=>Path.GetFileName(f).Equals(fileName,StringComparison.OrdinalIgnoreCase))??string.Empty;
        }
        catch{return string.Empty;}
    }

    private static string FindCaseInsensitiveDirectory(string directory,string dirName)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(directory)||!Directory.Exists(directory))return string.Empty;
            string exact=Path.Combine(directory,dirName);if(Directory.Exists(exact))return exact;
            return Directory.EnumerateDirectories(directory).FirstOrDefault(d=>Path.GetFileName(d).Equals(dirName,StringComparison.OrdinalIgnoreCase))??string.Empty;
        }
        catch{return string.Empty;}
    }

    // 2026-11-12: the pre-placed region entries of the World Editor (Downpour bundles, the
    // official regions materialized into official World projects) have their authoring room
    // TXT sources inside the shared Drizzle.Data LevelEditorProjects folder. Previously the
    // "Open in Level Editor" action was disabled for those rooms because no .RE embeds the
    // authoring TXT. These reads are purely path resolution; the editor opens the shared file
    // directly. Nothing under the game install or the mod tree is modified by this lookup.
    private static string WorldSharedAuthoringRoomPath(WorldRoom room)
    {
        if(room==null||string.IsNullOrWhiteSpace(room.Name))return string.Empty;
        string name=room.Name.Trim();string region=NormalizeRegionFromRoom(name);
        string root=SharedDrizzleDataRoot();if(string.IsNullOrWhiteSpace(root))return string.Empty;
        string editorRoot=Path.Combine(root,"LevelEditorProjects","World");
        if(!Directory.Exists(editorRoot))return string.Empty;
        if(name.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase))
        {
            string gates=FindCaseInsensitiveDirectory(editorRoot,"Gates");
            return string.IsNullOrWhiteSpace(gates)?string.Empty:FindCaseInsensitiveFile(gates,name+".txt");
        }
        if(region.Length==0)return string.Empty;
        string dir=FindCaseInsensitiveDirectory(editorRoot,region);
        if(string.IsNullOrWhiteSpace(dir))return string.Empty;
        return FindCaseInsensitiveFile(dir,name+".txt");
    }

    private static bool WorldCanOpenSharedAuthoringRoom(WorldRoom room)=>!string.IsNullOrWhiteSpace(WorldSharedAuthoringRoomPath(room));

    private static void WorldOpenSharedAuthoringRoom(WorldRoom room)
    {
        string src=WorldSharedAuthoringRoomPath(room);
        if(string.IsNullOrWhiteSpace(src)||!File.Exists(src)){worldStatus=$"No authoring TXT found in Drizzle.Data Shared Source for {room?.Name}.";return;}
        RequestUnsavedAction("Open room",()=>{WorldEndRenderedPreviewLevelMode();core.ImGuiOpenPath(src);SetMainEditorTab(MainEditorTab.LevelEditor);});
    }

    private static void WorldTryAutoLoadFromCurrentLevel()
    {
        try
        {
            string roomPath=core?.Document?.FilePath??string.Empty;
            string roomName=string.IsNullOrWhiteSpace(roomPath)?string.Empty:Path.GetFileNameWithoutExtension(roomPath);
            string region=NormalizeRegionFromRoom(roomName);if(region.Length==0)return;
            var candidates=new List<string>();
            string rw=core?.ImGuiGetRainWorldRoot()??string.Empty;
            if(!string.IsNullOrWhiteSpace(rw))
            {
                string world=Path.Combine(rw,"RainWorld_Data","StreamingAssets","World");
                string rd=FindCaseInsensitiveDirectory(world,region);
                if(!string.IsNullOrEmpty(rd))candidates.Add(FindCaseInsensitiveFile(rd,$"world_{region}.txt"));
            }
            string d=string.IsNullOrWhiteSpace(roomPath)?string.Empty:Path.GetDirectoryName(roomPath)??string.Empty;
            for(int i=0;i<5&&!string.IsNullOrWhiteSpace(d);i++)
            {
                candidates.Add(FindCaseInsensitiveFile(d,$"world_{region}.txt"));
                string rd=FindCaseInsensitiveDirectory(d,region);if(!string.IsNullOrEmpty(rd))candidates.Add(FindCaseInsensitiveFile(rd,$"world_{region}.txt"));
                d=Directory.GetParent(d)?.FullName??string.Empty;
            }
            string found=candidates.FirstOrDefault(File.Exists)??string.Empty;
            if(!string.IsNullOrEmpty(found))WorldLoad(found);
        }
        catch(Exception ex){Log("WORLD auto-load failed: "+ex.Message);}
    }


    private sealed class WorldQuickOpenEntry
    {
        public string Acronym=string.Empty;
        public string DisplayName=string.Empty;
        public string Path=string.Empty;
        public bool ProjectWorld;
    }

    private static readonly HashSet<string> WorldDownpourRegionAcronyms=new(StringComparer.OrdinalIgnoreCase)
    {
        // Canonical REX region set: the ten DLC-only regions plus the twelve base acronyms after
        // Downpour's official world merges have been applied. Pre-DLC vanilla files are not used as
        // authoring bases for these acronyms.
        "VS","OE","LC","LM","DM","MS","RM","UG","CL","HR",
        "SU","HI","DS","GW","SL","SH","UW","SS","CC","SI","LF","SB"
    };

    private static readonly Dictionary<string,string> WorldKnownRegionDisplayNames=new(StringComparer.OrdinalIgnoreCase)
    {
        ["SU"]="Outskirts", ["HI"]="Industrial Complex", ["DS"]="Drainage System", ["GW"]="Garbage Wastes",
        ["SL"]="Shoreline", ["SH"]="Shaded Citadel", ["UW"]="The Exterior", ["SS"]="Five Pebbles",
        ["CC"]="Chimney Canopy", ["SI"]="Sky Islands", ["LF"]="Farm Arrays", ["SB"]="Subterranean",
        ["VS"]="Pipeyard", ["OE"]="Outer Expanse", ["LC"]="Metropolis", ["LM"]="Waterfront Facility",
        ["DM"]="Looks to the Moon", ["MS"]="Submerged Superstructure", ["RM"]="The Rot", ["UG"]="Undergrowth",
        ["CL"]="Silent Construct", ["HR"]="Rubicon",
        ["WARA"]="Shattered Terrace", ["WARB"]="Salination", ["WARC"]="Fetid Glen", ["WARD"]="Cold Storage",
        ["WARE"]="Heat Ducts", ["WARF"]="Aether Ridge", ["WARG"]="The Surface", ["WAUA"]="Ancient Urban",
        ["WBLA"]="Badlands", ["WDSR"]="Decaying Tunnels", ["WGWR"]="Infested Wastes", ["WHIR"]="Corrupted Factories",
        ["WMPA"]="Migration Path", ["WORA"]="Outer Rim", ["WPGA"]="Pillar Grove", ["WPTA"]="Signal Spires",
        ["WRFA"]="Coral Caves", ["WRFB"]="Turbulent Pump", ["WRRA"]="Rusted Wrecks", ["WRSA"]="Daemon",
        ["WSKA"]="Torrential Railways", ["WSKB"]="Sunlit Port", ["WSKC"]="Stormy Coast", ["WSKD"]="Shrouded Coast",
        ["WSSR"]="Unfortunate Evolution", ["WSUR"]="Crumbling Fringes", ["WTDA"]="Torrid Desert", ["WTDB"]="Desolate Tract",
        ["WVWA"]="Verdant Waterways", ["WVWB"]="Fractured Gateways"
    };

    private static string WorldAcronymFromWorldFile(string path)
    {
        try
        {
            string stem=Path.GetFileNameWithoutExtension(path??string.Empty);
            if(stem.StartsWith("world_",StringComparison.OrdinalIgnoreCase)&&stem.Length>6)return stem[6..].Trim().ToUpperInvariant();
        }
        catch{}
        return string.Empty;
    }

    private static string WorldReadDisplayNameBesideWorld(string worldPath,string fallbackAcronym="")
    {
        try
        {
            string dir=Path.GetDirectoryName(worldPath??string.Empty)??string.Empty;
            string display=FindCaseInsensitiveFile(dir,"displayname.txt");
            if(!string.IsNullOrWhiteSpace(display)&&File.Exists(display))
            {
                foreach(string raw in File.ReadLines(display))
                {
                    string line=(raw??string.Empty).Trim();
                    if(line.Length==0||line.StartsWith("//",StringComparison.Ordinal))continue;
                    return line;
                }
            }
        }
        catch{}
        string acr=string.IsNullOrWhiteSpace(fallbackAcronym)?WorldAcronymFromWorldFile(worldPath):fallbackAcronym.Trim().ToUpperInvariant();
        if(WorldKnownRegionDisplayNames.TryGetValue(acr,out string known))return known;
        return acr.Length>0?acr:Path.GetFileNameWithoutExtension(worldPath??string.Empty);
    }

    private static string WorldInstalledWorldRoot()
    {
        try
        {
            string rw=core?.ImGuiGetRainWorldRoot()??string.Empty;
            if(string.IsNullOrWhiteSpace(rw))return string.Empty;
            string root=Path.Combine(rw,"RainWorld_Data","StreamingAssets","World");
            return Directory.Exists(root)?root:string.Empty;
        }
        catch{return string.Empty;}
    }

    private static string WorldBundledWorldRoot()
    {
        try
        {
            // Built-in canonical world files shipped with REX. In normal builds Content files land
            // beside the executable under Assets/WorldFiles. Keep a couple of source-tree fallbacks
            // so RunMainEditorVisible/debug launches work without special cwd assumptions.
            string[] candidates=
            {
                Path.Combine(AppContext.BaseDirectory,"Assets","WorldFiles"),
                Path.Combine(Environment.CurrentDirectory,"Assets","WorldFiles"),
                Path.Combine(Environment.CurrentDirectory,"Editor","ImGui","Assets","WorldFiles")
            };
            foreach(string candidate in candidates)
            {
                try
                {
                    string full=Path.GetFullPath(candidate);
                    if(Directory.Exists(full))return full;
                }
                catch{}
            }
        }
        catch{}
        return string.Empty;
    }

    private static bool WorldIsBundledCanonicalWorldPath(string path)
    {
        try
        {
            string root=WorldBundledWorldRoot();
            if(string.IsNullOrWhiteSpace(root)||string.IsNullOrWhiteSpace(path))return false;
            string rf=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
            string pf=Path.GetFullPath(path);
            return pf.StartsWith(rf,StringComparison.OrdinalIgnoreCase);
        }
        catch{return false;}
    }

    private static List<WorldQuickOpenEntry> WorldBundledQuickOpenEntries(int group)
    {
        var result=new List<WorldQuickOpenEntry>();
        string root=WorldBundledWorldRoot();
        // Downpour is the single canonical base for every normal Rain World region in REX.
        // SU/HI/... and the DLC-only acronyms all live in the same quick-open group; there is no
        // separate pre-DLC/vanilla navigation path.
        if(group==1&&!string.IsNullOrWhiteSpace(root))
        {
            string downpour=Path.Combine(root,"Downpour");
            if(Directory.Exists(downpour))root=downpour;
        }
        else if(group==2&&!string.IsNullOrWhiteSpace(root))
        {
            string watcher=Path.Combine(root,"Watcher");
            if(Directory.Exists(watcher))root=watcher;
        }
        if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))return result;
        try
        {
            foreach(string wf in Directory.EnumerateFiles(root,"world_*.txt",SearchOption.TopDirectoryOnly))
            {
                string acr=WorldAcronymFromWorldFile(wf);
                if(acr.Length==0)continue;
                bool include=group switch
                {
                    1=>WorldDownpourRegionAcronyms.Contains(acr),
                    2=>acr.Length>=4&&acr[0]=='W',
                    _=>false
                };
                if(!include)continue;
                result.Add(new WorldQuickOpenEntry
                {
                    Acronym=acr,
                    DisplayName=WorldReadDisplayNameBesideWorld(wf,acr),
                    Path=Path.GetFullPath(wf)
                });
            }
        }
        catch(Exception ex){Log("WORLD quick-open bundled scan failed: "+ex.Message);}
        return result.OrderBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Acronym,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<WorldQuickOpenEntry> WorldInstalledQuickOpenEntries(int group)
    {
        var result=new List<WorldQuickOpenEntry>();
        string root=WorldInstalledWorldRoot();
        if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))return result;
        var scanRoots=new List<string>{root};
        if(group==2)
        {
            // Watcher regions ship under the DLC mod folder, not the merged World tree.
            string watcherRoot=Path.Combine(Path.GetDirectoryName(root)??string.Empty,"mods","watcher","world");
            if(Directory.Exists(watcherRoot))scanRoots.Add(watcherRoot);
        }
        try
        {
            foreach(string scanRoot in scanRoots)
            foreach(string dir in Directory.EnumerateDirectories(scanRoot))
            {
                string acr=(Path.GetFileName(dir)??string.Empty).Trim().ToUpperInvariant();
                if(acr.Length==0)continue;
                bool include=group switch
                {
                    1=>WorldDownpourRegionAcronyms.Contains(acr),
                    2=>acr.Length>=4&&acr[0]=='W',
                    _=>false
                };
                if(!include)continue;
                string wf=FindCaseInsensitiveFile(dir,$"world_{acr}.txt");
                if(string.IsNullOrWhiteSpace(wf)||!File.Exists(wf))continue;
                result.Add(new WorldQuickOpenEntry
                {
                    Acronym=acr,
                    DisplayName=WorldReadDisplayNameBesideWorld(wf,acr),
                    Path=Path.GetFullPath(wf)
                });
            }
        }
        catch(Exception ex){Log("WORLD quick-open installed scan failed: "+ex.Message);}
        return result.OrderBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Acronym,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<WorldQuickOpenEntry> WorldRegionQuickOpenEntries(int group)
    {
        // Normal regions are intentionally pinned to REX's bundled Downpour-complete set. Do not fill
        // missing SU/HI/... entries from StreamingAssets/World, because that can silently reintroduce
        // a pre-DLC vanilla world as the authoring base. Watcher discovery remains install-aware.
        var result=new List<WorldQuickOpenEntry>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var e in WorldBundledQuickOpenEntries(group))
            if(seen.Add(e.Acronym))result.Add(e);
        if(group==2)
            foreach(var e in WorldInstalledQuickOpenEntries(group))
                if(seen.Add(e.Acronym))result.Add(e);
        return result.OrderBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Acronym,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<WorldQuickOpenEntry> WorldProjectQuickOpenEntries()
    {
        var result=new List<WorldQuickOpenEntry>();
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World)return result;
        var byAcr=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);string canonical=string.Empty;
        try
        {
            ProjectEnsureCanonicalPaths(currentProject);canonical=ProjectCanonicalWorldPath(currentProject);
            if(!string.IsNullOrWhiteSpace(canonical)&&File.Exists(canonical))
            {
                string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(canonical));if(acr.Length>0)byAcr[acr]=Path.GetFullPath(canonical);
            }
            foreach(var kv in currentProject.ProjectWorlds)
            {
                string acr=ProjectNormalizeAcronym(kv.Key);if(acr.Length>0&&File.Exists(kv.Value))byAcr[acr]=Path.GetFullPath(kv.Value);
            }
            // Source discovery is logical-by-region: one acronym, one entry. Never expose internal
            // session copies, modify patches or legacy .rex-authoring duplicates as extra regions.
            foreach(string f in ProjectDiscoverWorldFiles(currentProject.Root))
            {
                string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(f));if(acr.Length==0||byAcr.ContainsKey(acr))continue;byAcr[acr]=Path.GetFullPath(f);
            }
        }
        catch(Exception ex){Log("WORLD quick-open project scan failed: "+ex.Message);}
        foreach(var kv in byAcr)
        {
            string acr=kv.Key,wf=kv.Value;string name=WorldReadDisplayNameBesideWorld(wf,acr);bool isCanonical=false;
            try{isCanonical=!string.IsNullOrWhiteSpace(canonical)&&wf.Equals(Path.GetFullPath(canonical),StringComparison.OrdinalIgnoreCase);}catch{}
            if((string.IsNullOrWhiteSpace(name)||name.Equals(acr,StringComparison.OrdinalIgnoreCase))&&isCanonical&&!string.IsNullOrWhiteSpace(currentProject.RegionDisplayName))name=currentProject.RegionDisplayName.Trim();
            if(string.IsNullOrWhiteSpace(name))name=acr;
            result.Add(new WorldQuickOpenEntry{Acronym=acr,DisplayName=name,Path=wf,ProjectWorld=true});
        }
        return result.OrderBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Acronym,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void WorldDrawQuickOpenRegionMenu(string label,List<WorldQuickOpenEntry> entries,string emptyText)
    {
        if(!RexImGui.BeginMenu(label))return;
        if(entries.Count==0)RexImGui.MenuItem(emptyText,null,false,false);
        else
        {
            foreach(var e in entries)
            {
                string visible=string.IsNullOrWhiteSpace(e.DisplayName)?e.Acronym:e.DisplayName;
                if(RexImGui.MenuItem(visible+"##world_quick_"+e.Path))
                {
                    string openPath=e.ProjectWorld&&currentProject!=null?ProjectWorldEditorPathForSource(currentProject,e.Path):e.Path;
                    if(e.ProjectWorld&&currentProject!=null)currentProject.LastWorld=e.Path;
                    WorldLoad(openPath);
                    worldFitPending=true;
                }
                if(ImGui.IsItemHovered())RexImGui.SetTooltip(e.Path);
            }
        }
        ImGui.EndMenu();
    }

    private static void DrawWorldOpenPopup()
    {
        if(!RexImGui.BeginPopup("Open World##world_quick_open"))return;
        WorldDrawQuickOpenRegionMenu("Downpour Regions",WorldRegionQuickOpenEntries(1),"No Downpour regions found");
        WorldDrawQuickOpenRegionMenu("Watcher Regions",WorldRegionQuickOpenEntries(2),"No Watcher regions found");
        WorldDrawQuickOpenRegionMenu("Project Worlds",WorldProjectQuickOpenEntries(),currentProject==null?"No project open":"No project worlds found");
        RexImGui.Separator();
        if(RexImGui.MenuItem("Open World..."))WorldOpenDialog();
        ImGui.EndPopup();
    }

    private static void WorldOpenDialog()
    {
        string initial=Path.GetDirectoryName(worldFilePath)??string.Empty;
        RexOpenFilePicker("Open Rain World region world file",initial,new[]{".txt"},WorldLoad);
    }

    private static void WorldDisposePreviewCache()
    {
        foreach(var g in worldPreviewCache.Values)if(g!=null)worldRetiredPreviewGpu.Add(g);
        worldPreviewCache.Clear();
        foreach(var g in worldGeometryPreviewCache.Values)if(g!=null)worldRetiredPreviewGpu.Add(g);
        worldGeometryPreviewCache.Clear();
        while(worldDeferredGeometryPreviewUploads.Count>0)
        {
            var pending=worldDeferredGeometryPreviewUploads.Dequeue();
            try{pending?.Bitmap?.Dispose();}catch{}
        }
        worldDeferredGeometryPreviewKeys.Clear();
        WorldDisposeRuntimeRenderedCache();
    }

    private static void WorldQueueDeferredGeometryPreviewUpload(WorldRoom room,string cacheKey,string cachePrefix,Bitmap bitmap)
    {
        if(room==null||bitmap==null||string.IsNullOrWhiteSpace(cacheKey)){try{bitmap?.Dispose();}catch{}return;}
        if(worldGeometryPreviewCache.ContainsKey(cacheKey)||!worldDeferredGeometryPreviewKeys.Add(cacheKey)){try{bitmap.Dispose();}catch{}return;}
        worldDeferredGeometryPreviewUploads.Enqueue(new WorldDeferredGeometryPreviewUpload
        {
            RoomName=room.Name??string.Empty,CacheKey=cacheKey,CachePrefix=cachePrefix??string.Empty,Bitmap=bitmap
        });
    }

    private static void WorldPumpDeferredGeometryPreviewUpload()
    {
        if(worldDeferredGeometryPreviewUploads.Count==0||renderer==null||gd==null)return;
        var pending=worldDeferredGeometryPreviewUploads.Dequeue();
        if(pending==null)return;
        worldDeferredGeometryPreviewKeys.Remove(pending.CacheKey);
        try
        {
            if(pending.Bitmap==null||worldGeometryPreviewCache.ContainsKey(pending.CacheKey))return;
            SetCrashPhase("WorldPreviewGpuUpload:"+pending.RoomName);
            Log($"WORLD geometry GPU upload begin room={pending.RoomName} size={pending.Bitmap.Width}x{pending.Bitmap.Height}");
            try{gd.WaitForIdle();}catch{}
            ImageGpu gpu=UploadBitmapPersistent(pending.Bitmap);
            try{gd.WaitForIdle();}catch{}
            if(!string.IsNullOrWhiteSpace(pending.CachePrefix))
            {
                foreach(string stale in worldGeometryPreviewCache.Keys.Where(k=>k.StartsWith(pending.CachePrefix,StringComparison.OrdinalIgnoreCase)&&!k.Equals(pending.CacheKey,StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    ImageGpu oldGpu=worldGeometryPreviewCache[stale];worldGeometryPreviewCache.Remove(stale);if(oldGpu!=null)worldRetiredPreviewGpu.Add(oldGpu);
                }
            }
            worldGeometryPreviewCache[pending.CacheKey]=gpu;
            if(worldRoomByName.TryGetValue(pending.RoomName,out var room)&&room!=null)room.GeometryPreviewCacheKey=pending.CacheKey;
            Log($"WORLD geometry GPU upload end room={pending.RoomName}");
        }
        catch(Exception ex){Log($"WORLD geometry GPU upload failed {pending.RoomName}: {ex}");}
        finally{try{pending.Bitmap?.Dispose();}catch{}}
    }

    private static void WorldFlushRetiredPreviewGpu()
    {
        if(worldRetiredPreviewGpu.Count==0||renderer==null||gd==null)return;
        // The old binding may have been used by the frame that just got submitted. This is rare
        // (rename/reload/cache reset), so prefer correctness over risking Veldrid binding id crashes.
        try{gd.WaitForIdle();}catch{}
        foreach(var g in worldRetiredPreviewGpu)
        {
            if(g==null)continue;
            try{renderer.RemoveImGuiBinding(g.Texture);}catch{}
            try{g.Texture?.Dispose();}catch{}
        }
        worldRetiredPreviewGpu.Clear();
    }

    private static void WorldAddExistingDir(List<string> list,HashSet<string> seen,string path)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(path)||!Directory.Exists(path))return;
            string full=Path.GetFullPath(path);
            if(seen.Add(full))list.Add(full);
        }
        catch{}
    }

    private static string WorldFindAncestorStreamingAssets(string path)
    {
        try
        {
            string d=File.Exists(path)?Path.GetDirectoryName(path)??string.Empty:path;
            for(int i=0;i<14&&!string.IsNullOrWhiteSpace(d);i++)
            {
                if(Path.GetFileName(d).Equals("StreamingAssets",StringComparison.OrdinalIgnoreCase)&&Directory.Exists(d))return d;
                string nested=Path.Combine(d,"RainWorld_Data","StreamingAssets");
                if(Directory.Exists(nested))return nested;
                d=Directory.GetParent(d)?.FullName??string.Empty;
            }
        }
        catch{}
        return string.Empty;
    }

    private static IEnumerable<string> WorldSteamLibraryRoots()
    {
        var result=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string p)
        {
            try{if(string.IsNullOrWhiteSpace(p)||!Directory.Exists(p))return;string f=Path.GetFullPath(p);if(seen.Add(f))result.Add(f);}catch{}
        }
        foreach(string p in new[]{Environment.GetEnvironmentVariable("STEAM_PATH")??string.Empty,Environment.GetEnvironmentVariable("STEAM_DIR")??string.Empty,@"C:\Program Files (x86)\Steam",@"C:\Program Files\Steam"})Add(p);
        try{using var k=Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");Add(k?.GetValue("SteamPath") as string??string.Empty);}catch{}
        try{using var k=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");Add(k?.GetValue("InstallPath") as string??string.Empty);}catch{}
        // libraryfolders.vdf contains every extra Steam library. Support both modern "path" and old numeric forms.
        foreach(string steam in result.ToArray())
        {
            try
            {
                string vdf=Path.Combine(steam,"steamapps","libraryfolders.vdf");if(!File.Exists(vdf))continue;
                foreach(string line in File.ReadLines(vdf))
                {
                    Match m=Regex.Match(line,"\\\"path\\\"\\s+\\\"([^\\\"]+)\\\"",RegexOptions.IgnoreCase);
                    if(!m.Success)m=Regex.Match(line,"\\\"\\d+\\\"\\s+\\\"([^\\\"]+)\\\"");
                    if(m.Success)Add(m.Groups[1].Value.Replace("\\\\","\\"));
                }
            }
            catch{}
        }
        return result;
    }

    private static IEnumerable<string> WorldStreamingAssetsRoots(string worldPath)
    {
        var roots=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string p)=>WorldAddExistingDir(roots,seen,p);
        void AddFrom(string p)
        {
            string sa=WorldFindAncestorStreamingAssets(p);if(!string.IsNullOrEmpty(sa))Add(sa);
            try
            {
                string d=File.Exists(p)?Path.GetDirectoryName(p)??string.Empty:p;
                for(int i=0;i<8&&!string.IsNullOrWhiteSpace(d);i++)
                {
                    string world=FindCaseInsensitiveDirectory(d,"World"),levels=FindCaseInsensitiveDirectory(d,"Levels");
                    if(!string.IsNullOrEmpty(world)||!string.IsNullOrEmpty(levels))Add(d);
                    d=Directory.GetParent(d)?.FullName??string.Empty;
                }
            }
            catch{}
        }
        AddFrom(worldPath);
        AddFrom(core?.Document?.FilePath??string.Empty);
        AddFrom(worldManualRoomDataRoot);
        string rw=core?.ImGuiGetRainWorldRoot()??string.Empty;
        if(!string.IsNullOrWhiteSpace(rw))Add(Path.Combine(rw,"RainWorld_Data","StreamingAssets"));
        foreach(string lib in WorldSteamLibraryRoots())
        {
            string game=Path.Combine(lib,"steamapps","common","Rain World");
            Add(Path.Combine(game,"RainWorld_Data","StreamingAssets"));
        }
        return roots;
    }

    private static IEnumerable<string> WorldAssetRoots(string worldPath)
    {
        var roots=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string p)=>WorldAddExistingDir(roots,seen,p);
        foreach(string sa in WorldStreamingAssetsRoots(worldPath))
        {
            Add(sa);
            Add(FindCaseInsensitiveDirectory(sa,"mergedmods"));
            string mods=FindCaseInsensitiveDirectory(sa,"mods");
            if(!string.IsNullOrEmpty(mods))
            {
                try
                {
                    foreach(string mod in Directory.EnumerateDirectories(mods))
                    {
                        Add(mod);
                        // ModManager may select a targeted/newest version subfolder. Add only shallow
                        // children that actually look like asset roots instead of recursively scanning everything.
                        try
                        {
                            foreach(string child in Directory.EnumerateDirectories(mod))
                            {
                                if(!string.IsNullOrEmpty(FindCaseInsensitiveDirectory(child,"World"))||!string.IsNullOrEmpty(FindCaseInsensitiveDirectory(child,"Levels")))Add(child);
                            }
                        }
                        catch{}
                    }
                }
                catch{}
            }
        }
        // A selected mod/workspace world file may live under <mod>/world/XX while the room data is
        // under <mod>/levels or <mod>/world/XX-Rooms. Treat ancestors with World/Levels as asset roots.
        try
        {
            string d=Path.GetDirectoryName(worldPath)??string.Empty;
            for(int i=0;i<8&&!string.IsNullOrWhiteSpace(d);i++)
            {
                if(!string.IsNullOrEmpty(FindCaseInsensitiveDirectory(d,"World"))||!string.IsNullOrEmpty(FindCaseInsensitiveDirectory(d,"Levels")))Add(d);
                d=Directory.GetParent(d)?.FullName??string.Empty;
            }
        }
        catch{}
        if(!string.IsNullOrWhiteSpace(worldManualRoomDataRoot))
        {
            Add(worldManualRoomDataRoot);
            try{Add(Directory.GetParent(worldManualRoomDataRoot)?.FullName??string.Empty);}catch{}
        }
        return roots;
    }

    private static string WorldResolveRelativeCaseInsensitive(string root,string relative)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))return string.Empty;
            string cur=root;string[] seg=relative.Replace('\\','/').Split('/',StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<seg.Length;i++)
            {
                if(i==seg.Length-1)return FindCaseInsensitiveFile(cur,seg[i]);
                cur=FindCaseInsensitiveDirectory(cur,seg[i]);if(string.IsNullOrEmpty(cur))return string.Empty;
            }
        }
        catch{}
        return string.Empty;
    }

    private static IEnumerable<string> WorldRoomDirectories(string worldPath,string region,IEnumerable<string> knownAssetRoots=null)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var dirs=new List<string>();
        void Add(string p)=>WorldAddExistingDir(dirs,seen,p);
        void AddNamedChild(string root,string child)
        {
            if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))return;
            string found=FindCaseInsensitiveDirectory(root,child);if(!string.IsNullOrWhiteSpace(found))Add(found);
        }
        string wd=Path.GetDirectoryName(worldPath)??string.Empty;
        Add(wd);AddNamedChild(wd,"Rooms");AddNamedChild(wd,region+"-Rooms");
        string a=wd;
        for(int depth=0;depth<7&&!string.IsNullOrWhiteSpace(a);depth++)
        {
            AddNamedChild(a,"Levels");AddNamedChild(a,"Rooms");AddNamedChild(a,region+"-Rooms");
            string world=FindCaseInsensitiveDirectory(a,"World");if(!string.IsNullOrEmpty(world))AddNamedChild(world,region+"-Rooms");
            a=Directory.GetParent(a)?.FullName??string.Empty;
        }
        string currentRoomPath=core?.Document?.FilePath??string.Empty;
        if(!string.IsNullOrWhiteSpace(currentRoomPath))
        {
            string currentDir=Path.GetDirectoryName(currentRoomPath)??string.Empty;Add(currentDir);
            string curParent=currentDir;
            for(int i=0;i<5&&!string.IsNullOrWhiteSpace(curParent);i++)
            {
                AddNamedChild(curParent,"Levels");AddNamedChild(curParent,region+"-Rooms");
                string world=FindCaseInsensitiveDirectory(curParent,"World");if(!string.IsNullOrEmpty(world))AddNamedChild(world,region+"-Rooms");
                curParent=Directory.GetParent(curParent)?.FullName??string.Empty;
            }
        }
        foreach(string root in knownAssetRoots??WorldAssetRoots(worldPath))
        {
            AddNamedChild(root,"Levels");
            string world=FindCaseInsensitiveDirectory(root,"World");if(!string.IsNullOrEmpty(world))AddNamedChild(world,region+"-Rooms");
            AddNamedChild(root,region+"-Rooms");
        }
        if(!string.IsNullOrWhiteSpace(worldManualRoomDataRoot))
        {
            Add(worldManualRoomDataRoot);AddNamedChild(worldManualRoomDataRoot,"Levels");AddNamedChild(worldManualRoomDataRoot,region+"-Rooms");
            string world=FindCaseInsensitiveDirectory(worldManualRoomDataRoot,"World");if(!string.IsNullOrEmpty(world))AddNamedChild(world,region+"-Rooms");
        }
        return dirs;
    }

    private static string WorldFindRoomAsset(IEnumerable<string> dirs,IEnumerable<string> assetRoots,string room,bool image)
    {
        string[] names=image?new[]{room+"_thumb.png",room+"_preview.png",room+"_1.png",room+".png"}:new[]{room+".txt"};
        foreach(string d in dirs)foreach(string n in names)
        {
            string p=FindCaseInsensitiveFile(d,n);if(!string.IsNullOrEmpty(p))return p;
        }
        string region=NormalizeRegionFromRoom(room);
        foreach(string root in assetRoots)foreach(string n in names)
        {
            // Exact Rain World 1.11.8 WorldLoader.FindRoomFile contract, plus preview-only thumb names.
            foreach(string rel in new[]{Path.Combine("World",region+"-Rooms",n),Path.Combine("World","Gates",n),Path.Combine("World","Gates","gate_shelters",n),Path.Combine("Levels",n),Path.Combine("Levels","Challenges",n)})
            {
                string p=WorldResolveRelativeCaseInsensitive(root,rel);if(!string.IsNullOrEmpty(p))return p;
            }
        }
        return string.Empty;
    }

    private static string WorldFindFileRecursiveBounded(string root,string fileName,int maxDepth=6,int maxDirs=12000)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))return string.Empty;
            var stack=new Stack<(string Dir,int Depth)>();stack.Push((Path.GetFullPath(root),0));int visited=0;
            while(stack.Count>0&&visited<maxDirs)
            {
                var cur=stack.Pop();visited++;
                string hit=FindCaseInsensitiveFile(cur.Dir,fileName);if(!string.IsNullOrEmpty(hit))return hit;
                if(cur.Depth>=maxDepth)continue;
                try
                {
                    foreach(string sub in Directory.EnumerateDirectories(cur.Dir))
                    {
                        string n=Path.GetFileName(sub);
                        if(n.Equals("bin",StringComparison.OrdinalIgnoreCase)||n.Equals("obj",StringComparison.OrdinalIgnoreCase)||n.Equals(".git",StringComparison.OrdinalIgnoreCase)||n.Equals("logs",StringComparison.OrdinalIgnoreCase))continue;
                        stack.Push((sub,cur.Depth+1));
                    }
                }
                catch{}
            }
        }
        catch{}
        return string.Empty;
    }

    private static string WorldProbeRoomDirectory(string worldPath,IEnumerable<string> assetRoots,string room)
    {
        string file=room+".txt";var roots=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string p)=>WorldAddExistingDir(roots,seen,p);
        foreach(string r in assetRoots)Add(r);
        Add(worldManualRoomDataRoot);
        try
        {
            string d=Path.GetDirectoryName(worldPath)??string.Empty;
            for(int i=0;i<5&&!string.IsNullOrWhiteSpace(d);i++){Add(d);d=Directory.GetParent(d)?.FullName??string.Empty;}
        }
        catch{}
        string current=core?.Document?.FilePath??string.Empty;
        if(!string.IsNullOrEmpty(current))
        {
            try{string d=Path.GetDirectoryName(current)??string.Empty;for(int i=0;i<4&&!string.IsNullOrWhiteSpace(d);i++){Add(d);d=Directory.GetParent(d)?.FullName??string.Empty;}}catch{}
        }
        foreach(string root in roots)
        {
            string hit=WorldFindFileRecursiveBounded(root,file);if(!string.IsNullOrEmpty(hit))return Path.GetDirectoryName(hit)??string.Empty;
        }
        return string.Empty;
    }

    private static void WorldLocateRoomData()
    {
        RexFolderPicker("Select Rain World room data folder",worldManualRoomDataRoot,path=>
        {
            worldManualRoomDataRoot=Path.GetFullPath(path);
            if(!string.IsNullOrWhiteSpace(worldFilePath))WorldLoad(worldFilePath);
        });
    }

    private sealed class WorldMapEntry
    {
        public Vector2 CanonPos;
        public Vector2 DevPos;
        public bool HasDevPos;
        public int Layer = 0;
        public string Subregion = string.Empty;
        public int RoomWidth;
        public int RoomHeight;
    }

    private static bool WorldTryParseMapEntry(string line,out WorldMapEntry entry)
    {
        entry=null;int colon=line.IndexOf(':');if(colon<0)return false;
        string rest=line[(colon+1)..].Trim();
        // MapPage.SaveMapConfig writes:
        // canonX><canonY><devX><devY><layer><subregion><roomW><roomH
        // Keep the parser tolerant of old two-field files but prefer devX/devY whenever present.
        string[] t=rest.Split(new[]{"><"},StringSplitOptions.None);
        if(t.Length<2||!float.TryParse(t[0].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float cx)||!float.TryParse(t[1].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float cy))return false;
        entry=new WorldMapEntry{CanonPos=new Vector2(cx,cy)};
        if(t.Length>=4&&float.TryParse(t[2].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float dx)&&float.TryParse(t[3].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float dy))
        { entry.DevPos=new Vector2(dx,dy);entry.HasDevPos=true; }
        else entry.DevPos=entry.CanonPos;
        if(t.Length>=5&&int.TryParse(t[4].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int layer))entry.Layer=Math.Clamp(layer,0,2);
        if(t.Length>=6)entry.Subregion=t[5].Trim();
        if(t.Length>=7&&int.TryParse(t[6].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int roomW))entry.RoomWidth=Math.Max(0,roomW);
        if(t.Length>=8&&int.TryParse(t[7].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int roomH))entry.RoomHeight=Math.Max(0,roomH);
        return true;
    }

    private static Dictionary<string,WorldMapEntry> WorldReadMapPositions(string mapPath)
    {
        var map=new Dictionary<string,WorldMapEntry>(StringComparer.OrdinalIgnoreCase);
        if(string.IsNullOrWhiteSpace(mapPath)||!File.Exists(mapPath))return map;
        try
        {
            foreach(string raw in File.ReadLines(mapPath))
            {
                string line=raw.Trim();if(line.Length==0||line.StartsWith("//"))continue;
                int c=line.IndexOf(':');if(c<=0)continue;
                string room=line[..c].Trim();if(WorldTryParseMapEntry(line,out var e))map[room]=e;
            }
        }catch(Exception ex){Log("WORLD map parse failed: "+ex.Message);}
        return map;
    }


    private static ParsedGeometry WorldParseRuntimeRoomGeometry(string[] roomText)
    {
        if(roomText==null||roomText.Length==0)throw new InvalidDataException("room TXT is empty");
        // RoomPreprocessor.VersionFix expands the old 8-line format to the current 12-line layout.
        if(roomText.Length==8)
        {
            var fixedText=new string[12];
            for(int i=0;i<5;i++)fixedText[i]=roomText[i]??string.Empty;
            fixedText[5]=fixedText[6]=fixedText[7]=fixedText[8]=string.Empty;
            for(int i=5;i<8;i++)fixedText[i+4]=roomText[i]??string.Empty;
            roomText=fixedText;
        }
        if(roomText.Length<=11)throw new InvalidDataException($"runtime room TXT has {roomText.Length} lines; expected at least 12");
        string[] dims=(roomText[1]??string.Empty).Split('|')[0].Split('*');
        if(dims.Length<2||!int.TryParse(dims[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int width)||!int.TryParse(dims[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out int height)||width<=0||height<=0)
            throw new InvalidDataException("runtime room dimensions are invalid on line 1");
        string[] packed=(roomText[11]??string.Empty).Split('|');
        int required=checked(width*height);
        int available=packed.Length;while(available>0&&string.IsNullOrEmpty(packed[available-1]))available--;
        if(available<required)throw new InvalidDataException($"runtime room geometry has {available} tiles; expected {required}");

        var cells=new GeoCell[3,width,height];
        var rawTerrain=new int[width,height];
        int idx=0;
        for(int x=0;x<width;x++)for(int y=height-1;y>=0;y--)
        {
            string entry=packed[idx++];string[] parts=entry.Split(',');
            if(parts.Length==0||!int.TryParse(parts[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int terrain))terrain=0;
            rawTerrain[x,y]=terrain;
            var c=new GeoCell();cells[0,x,y]=c;cells[1,x,y]=new GeoCell();cells[2,x,y]=new GeoCell();
            for(int i=1;i<parts.Length;i++)
            {
                switch(parts[i])
                {
                    // Runtime serialization numbers are axis-named opposite to the editor's
                    // internal feature ids. Normalize into the same contract used by Level Editor:
                    // feature 1 = horizontal pole, feature 2 = vertical pole.
                    case "1": c.Features.Add(2); break;              // runtime verticalBeam -> internal vertical
                    case "2": c.Features.Add(1); break;              // runtime horizontalBeam -> internal horizontal
                    case "3": c.Features.Add(5); break;              // shortCut=1 Normal shortcut target
                    case "4": c.Features.Add(6); break;              // shortCut=2 RoomExit
                    case "5": c.Features.Add(7); break;              // shortCut=3 CreatureHole / den
                    case "6": c.Features.Add(106); break;            // wallbehind (World Editor internal marker)
                    case "7": c.Features.Add(3); break;              // hive
                    case "8": c.Features.Add(18); break;             // waterfall
                    case "9": c.Features.Add(19); break;             // shortCut=4 NPCTransportation / Whack-a-Mole
                    case "10": c.Features.Add(13); break;            // garbage hole
                    case "11": c.Features.Add(20); break;            // worm grass
                    case "12": c.Features.Add(21); break;            // shortCut=5 RegionTransportation / scavenger hole
                }
            }
        }
        bool Solid(int x,int y)=>x>=0&&y>=0&&x<width&&y<height&&rawTerrain[x,y]==1;
        for(int x=0;x<width;x++)for(int y=0;y<height;y++)
        {
            var c=cells[0,x,y];int t=rawTerrain[x,y];
            if(t==1)c.Terrain=1;
            else if(t==3)c.Terrain=6;
            else if(t==4)c.Terrain=7;
            else if(t==2)
            {
                // Room.IdentifySlope(): infer orientation from the two neighboring solids.
                if(Solid(x-1,y)&&Solid(x,y-1))c.Terrain=2;      // UpRight / editor Right Up
                else if(Solid(x-1,y)&&Solid(x,y+1))c.Terrain=4; // DownRight / Right Down
                else if(Solid(x+1,y)&&Solid(x,y+1))c.Terrain=5; // DownLeft / Left Down
                else if(Solid(x+1,y)&&Solid(x,y-1))c.Terrain=3; // UpLeft / Left Up
                else c.Terrain=2;
            }
            else c.Terrain=0;
        }
        return new ParsedGeometry{Width=width,Height=height,Cells=cells};
    }

    private static bool WorldTryRoomGeometryStamp(string path,out long ticks,out long length)
    {
        ticks=0;length=-1;
        try{var fi=new FileInfo(path);if(!fi.Exists)return false;ticks=fi.LastWriteTimeUtc.Ticks;length=fi.Length;return true;}catch{return false;}
    }

    // Open-in-Level-Editor edits rewrite the room TXT at the same path while this world stays
    // loaded. The parsed-geometry cache is keyed by source path, so without a file-stamp probe
    // it (and the derived exit list / preview bitmap) would serve the pre-edit room forever.
    // Probe at most once per second per room; on change, drop the derived caches so the next
    // load/preview reparses and overwrites them instead of hitting the stale entries.
    private static void WorldProbeRoomGeometryStamp(WorldRoom room)
    {
        if(room==null||string.IsNullOrWhiteSpace(room.RoomTxtPath))return;
        long now=DateTime.UtcNow.Ticks;
        if(room.GeometryStampNextProbeTicks>now)return;
        room.GeometryStampNextProbeTicks=now+TimeSpan.FromSeconds(1).Ticks;
        if(!WorldTryRoomGeometryStamp(room.RoomTxtPath,out long ticks,out long length))return;
        bool seen=room.GeometryFileStampTicks!=0;
        bool changed=room.GeometryFileStampTicks!=ticks||room.GeometryFileStampLength!=length;
        room.GeometryFileStampTicks=ticks;room.GeometryFileStampLength=length;
        if(seen&&changed)
        {
            room.GeometryPreviewCacheKey=string.Empty;room.ConnectionShortcutMetadataReady=false;
            room.WaterMaskCache=null;room.WaterMaskCacheWidth=room.WaterMaskCacheHeight=0;
            room.AirPocketVisualCache=null;room.AirPocketVisualCachePath=string.Empty;room.AirPocketVisualCacheStamp=long.MinValue;
        }
    }

    private static ParsedGeometry WorldLoadRoomGeometry(WorldRoom room)
    {
        if(room==null||string.IsNullOrWhiteSpace(room.RoomTxtPath))throw new InvalidDataException("room TXT path is empty");
        string geometrySource;
        try{geometrySource=Path.GetFullPath(room.RoomTxtPath);}catch{geometrySource=room.RoomTxtPath;}
        WorldTryRoomGeometryStamp(room.RoomTxtPath,out long stampTicks,out long stampLength);
        geometrySource+="|"+stampTicks.ToString(CultureInfo.InvariantCulture)+"|"+stampLength.ToString(CultureInfo.InvariantCulture);
        room.GeometryFileStampTicks=stampTicks;room.GeometryFileStampLength=stampLength;
        if(room.GeometryCache!=null&&room.GeometryCacheSource.Equals(geometrySource,StringComparison.OrdinalIgnoreCase)){room.GeometryCacheLastUseFrame=worldUiFrameSerial;return room.GeometryCache;}
        // Geometry metadata lives entirely in the first 12 lines in both authoring and runtime
        // formats. Reading a multi-megabyte room to EOF for every World Editor card made project
        // activation scale with Tiles/Props/Effects data that this path never consumes.
        var headLines=new List<string>(12);
        using(var reader=new StreamReader(room.RoomTxtPath,Encoding.UTF8,true,65536))
            for(int i=0;i<12&&!reader.EndOfStream;i++)headLines.Add(reader.ReadLine()??string.Empty);
        string[] lines=headLines.ToArray();room.GeometrySourceMissing=false;
        if(lines.Length==0)throw new InvalidDataException("room TXT is empty");
        room.HasWater=false;room.WaterLevel=-1;room.WaterInFront=false;
        room.RuntimeBufferLeft=room.RuntimeBufferTop=room.RuntimeBufferRight=room.RuntimeBufferBottom=0;
        room.RuntimeRoomWidth=room.RuntimeRoomHeight=0;
        string first=(lines[0]??string.Empty).TrimStart();
        if(first.StartsWith("[",StringComparison.Ordinal))
        {
            room.GeometryRuntimeFormat=false;
            if(lines.Length>7)
            {
                Match wm=Regex.Match(lines[7]??string.Empty,@"#waterLevel\s*:\s*(-?\d+)",RegexOptions.IgnoreCase);
                if(wm.Success&&int.TryParse(wm.Groups[1].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int wl)){room.WaterLevel=wl;room.HasWater=wl>=0;}
                Match fm=Regex.Match(lines[7]??string.Empty,@"#waterInFront\s*:\s*(-?\d+)",RegexOptions.IgnoreCase);
                room.WaterInFront=fm.Success&&fm.Groups[1].Value!="0";
            }
            ParsedGeometry pg=FastGeometryParser.Parse(lines[0]);

            // LevelDocument defaults are the exact editor defaults when an old source omits
            // #extraTiles. The realized Rain World Room removes these margins before generating
            // AbstractRoom.size and MapObject.RoomRepresentation's map texture.
            int left=12,top=3,right=12,bottom=5;
            for(int i=0;i<Math.Min(lines.Length,10);i++)
            {
                Match em=Regex.Match(lines[i]??string.Empty,@"#extraTiles\s*:\s*\[\s*(-?\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*\]",RegexOptions.IgnoreCase);
                if(!em.Success)continue;
                int.TryParse(em.Groups[1].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out left);
                int.TryParse(em.Groups[2].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out top);
                int.TryParse(em.Groups[3].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out right);
                int.TryParse(em.Groups[4].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out bottom);
                break;
            }
            left=Math.Clamp(left,0,Math.Max(0,pg.Width-1));right=Math.Clamp(right,0,Math.Max(0,pg.Width-1));
            top=Math.Clamp(top,0,Math.Max(0,pg.Height-1));bottom=Math.Clamp(bottom,0,Math.Max(0,pg.Height-1));
            // LevelDocument allows independent margins; guard malformed sources from producing zero
            // or negative runtime rooms without ever enlarging beyond the source canvas.
            if(left+right>=pg.Width){int overflow=left+right-(pg.Width-1);right=Math.Max(0,right-overflow);}
            if(top+bottom>=pg.Height){int overflow=top+bottom-(pg.Height-1);bottom=Math.Max(0,bottom-overflow);}
            room.RuntimeBufferLeft=left;room.RuntimeBufferTop=top;room.RuntimeBufferRight=right;room.RuntimeBufferBottom=bottom;
            room.RuntimeRoomWidth=Math.Max(1,pg.Width-left-right);room.RuntimeRoomHeight=Math.Max(1,pg.Height-top-bottom);
            room.GeometryCache=pg;room.GeometryCacheSource=geometrySource;room.GeometryCacheLastUseFrame=worldUiFrameSerial;
            return pg;
        }
        room.GeometryRuntimeFormat=true;
        if(lines.Length>1)
        {
            string[] q=(lines[1]??string.Empty).Split('|');
            if(q.Length>1&&int.TryParse(q[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out int wl)){room.WaterLevel=wl;room.HasWater=wl>=0;}
            room.WaterInFront=q.Length>2&&q[2].Trim()=="1";
        }
        ParsedGeometry runtime=WorldParseRuntimeRoomGeometry(lines);
        room.RuntimeRoomWidth=Math.Max(1,runtime.Width);room.RuntimeRoomHeight=Math.Max(1,runtime.Height);
        room.GeometryCache=runtime;room.GeometryCacheSource=geometrySource;room.GeometryCacheLastUseFrame=worldUiFrameSerial;
        return runtime;
    }

    private static Vector2 WorldRoomLogicalSize(WorldRoom r)
    {
        if(r!=null&&r.GeometryWidth>0&&r.GeometryHeight>0)
            return new Vector2(Math.Max(24f,r.GeometryWidth*WorldDevTileScale),Math.Max(18f,r.GeometryHeight*WorldDevTileScale));
        // map_XX.txt already carries the realized room footprint. Use it while geometry metadata is
        // still lazy so a large world can become interactive without parsing every room TXT first.
        if(r!=null&&r.MapRoomWidth>0&&r.MapRoomHeight>0)
            return new Vector2(Math.Max(24f,r.MapRoomWidth*WorldDevTileScale),Math.Max(18f,r.MapRoomHeight*WorldDevTileScale));
        return new Vector2(WorldFallbackRoomW,WorldFallbackRoomH);
    }

    // Layout uses Rain World DevInterface room origins directly. Card geometry, preview sizing, hit
    // testing and rendering remain ordinary World Editor behavior.
    private static Vector2 WorldRoomVisualOffset(WorldRoom r) => Vector2.Zero;

    private static Vector2 WorldRoomVisualSize(WorldRoom r) => WorldRoomLogicalSize(r);

    private static Vector2 WorldRoomVisualPos(WorldRoom r) => r.EditorPos+WorldRoomVisualOffset(r);

    private static bool WorldFinite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
    private static bool WorldFinite(Vector2 v)=>WorldFinite(v.X)&&WorldFinite(v.Y);

    private static void WorldSanitizeRoomEditorPositions()
    {
        float nextX=0f,nextY=0f,rowH=0f;int fixedCount=0;
        foreach(var r in worldRooms)
        {
            if(r==null)continue;
            if(WorldFinite(r.EditorPos)&&WorldFinite(r.MapEditorPos)&&WorldFinite(r.CanonMapPos)&&WorldFinite(r.DevMapPos))continue;
            Vector2 sz=WorldRoomLogicalSize(r);
            if(!WorldFinite(sz)||sz.X<=0f||sz.Y<=0f)sz=new Vector2(WorldFallbackRoomW,WorldFallbackRoomH);
            if(nextX>760f){nextX=0f;nextY+=rowH+20f;rowH=0f;}
            if(!WorldFinite(r.EditorPos))r.EditorPos=new Vector2(nextX,nextY);
            if(!WorldFinite(r.MapEditorPos))r.MapEditorPos=Vector2.Zero;
            if(!WorldFinite(r.CanonMapPos)){r.CanonMapPos=Vector2.Zero;r.HasMapPos=false;}
            if(!WorldFinite(r.DevMapPos)){r.DevMapPos=Vector2.Zero;r.HasDevMapPos=false;}
            nextX+=sz.X+18f;rowH=Math.Max(rowH,sz.Y);fixedCount++;
        }
        if(fixedCount>0)Log("WORLD sanitized non-finite room positions count="+fixedCount);
    }

    private static int WorldShortcutCode(GeoCell c)
    {
        if(c==null)return 0;
        // Mirror Room.Loaded exactly for cells carrying both the normal shortcut marker and a
        // terminal marker. Runtime geometry commonly serializes a RoomExit as "...,3,4": token
        // 3 only sets shortCut=1 when no shortcut type is present, while 4/5/9/12 override it with
        // RoomExit/CreatureHole/NPCTransportation/RegionTransportation. Authoring geometry has the
        // same semantic pairing (Shortcut + Entrance/Den/etc.). Terminal markers must therefore win
        // over the normal tunnel marker, otherwise ShortcutMapper walks straight through the node and
        // the World Editor associates world connection slot N with the wrong physical entrance.
        if(WorldCellHas(c,6))return 2;   // RoomExit (runtime token 4 overrides token 3)
        if(WorldCellHas(c,7))return 3;   // CreatureHole (runtime token 5 overrides token 3)
        if(WorldCellHas(c,19))return 4;  // NPCTransportation (runtime token 9)
        if(WorldCellHas(c,21))return 5;  // RegionTransportation (runtime token 12)
        if(WorldCellHas(c,5))return 1;   // Normal shortcut path / target
        return 0;
    }

    private static void WorldRefreshExitShortcutMetadata(WorldRoom room,ParsedGeometry pg)
    {
        room.ExitNodeTiles.Clear();room.ExitShortcutTiles.Clear();
        var nodeIndex=new Dictionary<(int X,int Y),int>();

        // Assembly-CSharp ShortcutMapper builds nodesIndex with RoomExit nodes first. Runtime room
        // coordinates use Y=0 at the bottom, so the game scans y=Height-1..0. The authoring/Lingo
        // geometry used by the editor has Y=0 at the top, therefore the equivalent scan there is
        // y=0..Height-1. Keeping this conversion exact is what makes world-file connection slot N
        // refer to the same physical entrance in both the editor and Rain World.
        int minX=room.GeometryRuntimeFormat?0:room.RuntimeBufferLeft;
        int minY=room.GeometryRuntimeFormat?0:room.RuntimeBufferTop;
        int maxX=room.GeometryRuntimeFormat?pg.Width:Math.Min(pg.Width,minX+Math.Max(1,room.RuntimeRoomWidth));
        int maxY=room.GeometryRuntimeFormat?pg.Height:Math.Min(pg.Height,minY+Math.Max(1,room.RuntimeRoomHeight));
        IEnumerable<int> ScanRows()
        {
            if(room.GeometryRuntimeFormat)for(int y=maxY-1;y>=minY;y--)yield return y;
            else for(int y=minY;y<maxY;y++)yield return y;
        }
        foreach(int y in ScanRows())for(int x=minX;x<maxX;x++)
        {
            GeoCell c=pg.Cells[0,x,y];if(c==null||!WorldCellHas(c,6))continue;
            int idx=room.ExitNodeTiles.Count;room.ExitNodeTiles.Add(new Vector2(x,y));room.ExitShortcutTiles.Add(new Vector2(float.NaN,float.NaN));nodeIndex[(x,y)]=idx;
        }

        bool Inside(int x,int y)=>x>=minX&&y>=minY&&x<maxX&&y<maxY;
        int ShortcutAt(int x,int y)=>Inside(x,y)?WorldShortcutCode(pg.Cells[0,x,y]):0;
        int[,] dirs={{-1,0},{0,-1},{1,0},{0,1}}; // RWCustom.Custom.fourDirections exact order

        // Do NOT guess an entrance from adjacency. Rain World never does that. ShortcutMapper scans
        // every terrain==ShortcutEntrance in top-to-bottom / left-to-right order and runs
        // MapShortcut; the RoomExit slot is ShortcutData.destNode (= nodesIndex.IndexOf(DestTile)).
        // This matters in rooms with several exits, especially when shortcut paths pass close to
        // another RoomExit object.
        foreach(int sy in ScanRows())for(int sx=minX;sx<maxX;sx++)
        {
            GeoCell start=pg.Cells[0,sx,sy];if(start==null||start.Terrain!=7)continue;
            int cx=sx,cy=sy,lx=sx,ly=sy;
            for(int length=0;length<=1000;length++)
            {
                int dx=cx-lx,dy=cy-ly;
                int nx=cx,ny=cy;

                // ShortcutHandler.NextShortcutPosition, including its dead-end back-step.
                if((dx!=0||dy!=0)&&Inside(cx+dx,cy+dy)&&ShortcutAt(cx+dx,cy+dy)!=0)
                {
                    nx=cx+dx;ny=cy+dy;
                }
                else
                {
                    bool moved=false;
                    // Custom.fourDirections is expressed in Rain World's runtime tile space
                    // (Y grows upward). Source/Lingo geometry in REX is top-down (Y grows downward),
                    // so merely reversing the row scan is not enough: the vertical component of
                    // every candidate direction, and the incoming/backtrack comparison, must also
                    // be converted. Without this, a branching shortcut can be followed through the
                    // wrong branch and a world connection gets assigned another entrance's tile.
                    int runtimeDx=dx,runtimeDy=room.GeometryRuntimeFormat?dy:-dy;
                    for(int d=0;d<4;d++)
                    {
                        int vx=dirs[d,0],vy=dirs[d,1];
                        if(vx==-runtimeDx&&vy==-runtimeDy)continue;
                        int tx=cx+vx,ty=cy+(room.GeometryRuntimeFormat?vy:-vy);
                        if(Inside(tx,ty)&&ShortcutAt(tx,ty)!=0){nx=tx;ny=ty;moved=true;break;}
                    }
                    if(!moved&&nx==lx&&ny==ly){nx=cx-dx;ny=cy-dy;}
                }

                int oldx=cx,oldy=cy;cx=nx;cy=ny;lx=oldx;ly=oldy;
                if(cx==oldx&&cy==oldy)break; // ShortcutData.Type.DeadEnd
                GeoCell reached=Inside(cx,cy)?pg.Cells[0,cx,cy]:null;
                if(reached!=null&&reached.Terrain==7)break; // ShortcutData.Type.Normal
                int code=WorldShortcutCode(reached);
                if(code==2)
                {
                    if(nodeIndex.TryGetValue((cx,cy),out int exitIndex)&&!WorldExitHasShortcutEntrance(room,exitIndex))
                        room.ExitShortcutTiles[exitIndex]=new Vector2(sx,sy);
                    break;
                }
                if(code==3||code==4||code==5)break;
            }
        }
    }

    private static void WorldLogGateRelatedSlotMap(WorldRoom room)
    {
        if(room==null)return;
        bool related=WorldIsGate(room)||room.Connections.Any(c=>(c??string.Empty).Trim().StartsWith("GATE_",StringComparison.OrdinalIgnoreCase));
        if(!related)return;
        int exits=WorldExitCount(room);
        var parts=new List<string>(exits);
        for(int i=0;i<exits;i++)
        {
            Vector2 node=i<room.ExitNodeTiles.Count?room.ExitNodeTiles[i]:new Vector2(float.NaN,float.NaN);
            Vector2 entrance=i<room.ExitShortcutTiles.Count?room.ExitShortcutTiles[i]:new Vector2(float.NaN,float.NaN);
            string conn=i<room.Connections.Count?(room.Connections[i]??string.Empty).Trim():"<missing>";
            parts.Add($"{i}:conn={conn},node={node},entrance={entrance}");
        }
        Log($"WORLD SLOT MAP {room.Name} source={(room.GeometryRuntimeFormat?"runtime":"authoring")} exits={exits} [{string.Join(" | ",parts)}]");
    }

    private static void WorldPrimeGeometryMetadata(WorldRoom room,bool refreshCreatureDens=true,bool logSlotMap=true,bool retainGeometryCache=true)
    {
        if(room==null)return;
        if(string.IsNullOrWhiteSpace(room.RoomTxtPath)||!File.Exists(room.RoomTxtPath))
        {
            room.GeometryError="room TXT not found in world/mod/Levels search paths";
            room.GeometrySourceMissing=true;room.ConnectionShortcutMetadataReady=true;
            return;
        }
        try
        {
            ParsedGeometry pg=WorldLoadRoomGeometry(room);room.GeometryWidth=pg.Width;room.GeometryHeight=pg.Height;room.GeometryError=string.Empty;
            room.ShortcutEntrances=room.ShortcutDots=room.RoomEntrances=room.CreatureDens=room.ScavengerHoles=0;WorldRefreshExitShortcutMetadata(room,pg);if(logSlotMap)WorldLogGateRelatedSlotMap(room);
            // The current room source is the authoring authority. Do not remap its exit markers from a
            // separately discovered runtime TXT: that file may be stale or belong to another asset root.
            // WorldRefreshExitShortcutMetadata already mirrors ShortcutMapper on the source that will be saved.
            for(int y=0;y<pg.Height;y++)for(int x=0;x<pg.Width;x++)
            {
                GeoCell c=pg.Cells[0,x,y];if(c==null)continue;if(c.Terrain==7)room.ShortcutEntrances++;
                if(WorldCellHas(c,5))room.ShortcutDots++;if(WorldCellHas(c,6))room.RoomEntrances++;if(WorldCellHas(c,7))room.CreatureDens++;if(WorldCellHas(c,21))room.ScavengerHoles++;
            }
            if(refreshCreatureDens)WorldRefreshCreatureDenMetadata(room,pg);
            room.ConnectionShortcutMetadataReady=true;
            // Initial world loading needs the derived metadata, not a complete ParsedGeometry object
            // for every room. Drop each worker's parse as soon as metadata is committed so opening a
            // large region cannot briefly materialize the whole region's geometry in RAM at once.
            if(!retainGeometryCache){room.GeometryCache=null;room.GeometryCacheSource=string.Empty;room.GeometryCacheLastUseFrame=int.MinValue;}
        }
        catch(Exception ex){room.GeometryError=ex.Message;room.ConnectionShortcutMetadataReady=true;}
    }

    private static void WorldAutoLayoutMissing()
    {
        // Rain World's DevInterface map config is the canonical organization source. Rooms absent
        // from the selected map file are normally custom/conditional authoring additions, so only
        // those rooms receive the editor's overflow placement on initial load.
        var placed=worldRooms.Where(q=>q.HasMapPos).ToList();
        float baseY=placed.Count==0?0:placed.Max(r=>r.EditorPos.Y+WorldRoomLogicalSize(r).Y)+32f;
        float x=0,rowY=baseY,rowH=0;
        foreach(var r in worldRooms)
        {
            if(r.HasMapPos)continue;Vector2 sz=WorldRoomLogicalSize(r);
            if(x>760f){x=0;rowY+=rowH+20f;rowH=0;}
            r.EditorPos=new Vector2(x,rowY);x+=sz.X+18f;rowH=Math.Max(rowH,sz.Y);
        }
    }

    private static string WorldLayoutPath()=>string.IsNullOrWhiteSpace(worldFilePath)?string.Empty:worldFilePath+".rve-world-layout.json";

    // 2026-11-12: Save-to-Project. Only for untouched official game regions (bundled or installed)
    // whose region is not yet owned by the open project. Project regions keep their normal
    // "Save World" path; this button materializes the region in the project via the same
    // official-region workspace used by ProjectAddWorldToProject, emits a modify/world/<acr>
    // [MERGE] patch from the diff, registers the region as a project world and reloads the
    // session view of the region so subsequent edits/saves live inside the project. The
    // previously opened (possibly REX-install-owned bundled) file is restored byte-for-byte.
    private static bool WorldCanSaveWorldToProject()
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World)return false;
        if(string.IsNullOrWhiteSpace(worldFilePath)||!File.Exists(worldFilePath))return false;
        string acr=WorldAcronymFromWorldFile(worldFilePath);if(acr.Length==0)return false;
        if(!ProjectIsOfficialGameRegionAcronym(acr))return false;
        if(ProjectSessionAuthoringWorldPath(currentProject,acr).Equals(worldFilePath,StringComparison.OrdinalIgnoreCase))return false;
        if(currentProject.ProjectWorlds.ContainsKey(acr))return false;
        if(ProjectPathInside(ProjectWorkingFolder(currentProject),worldFilePath))return false;
        return true;
    }

    private static void RestoreBytes(string path,byte[] data)
    {
        try
        {
            if(data==null){if(File.Exists(path))File.Delete(path);return;}
            File.WriteAllBytes(path,data);
        }catch(Exception ex){Log("WORLD save-to-project restore failed "+path+": "+ex.Message);}
    }

    private static void WorldSaveWorldToProject()
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World){worldStatus="Open a World project first.";return;}
        string acr=WorldAcronymFromWorldFile(worldFilePath);if(acr.Length==0){worldStatus="Could not determine the region acronym of this world file.";return;}
        if(!ProjectIsOfficialGameRegionAcronym(acr)){worldStatus="Save to Project is only available for official game regions.";return;}
        if(currentProject.ProjectWorlds.ContainsKey(acr)){worldStatus=$"Region {acr} is already part of this project.";return;}
        if(ProjectIsSessionWorldView(currentProject,worldFilePath,out _)){worldStatus=$"Region {acr} is already owned by the session workspace of this project.";return;}

        byte[] originalWorld=null,originalSidecar=null;
        string sidecar=worldFilePath+".rve-world-layout.json";
        try{originalWorld=File.ReadAllBytes(worldFilePath);}catch{}
        try{if(File.Exists(sidecar))originalSidecar=File.ReadAllBytes(sidecar);}catch{}

        bool exported=false;
        try
        {
            // 1. Flush every dirty channel into the currently opened world file (the exact same
            //    operations the Save World button performs). This is what the user sees as their
            //    merged edited state of the bundled/base-game region.
            if(worldDirtyCreatures)WorldSaveCreatureChanges();
            if(worldDirtyConditionalLinks)WorldSaveConditionalLinks();
            if(worldDirtyConnections||worldDeletedRooms.Count>0)
            {
                if(!WorldSaveConnections())return;
            }
            if(worldDirtyLayout)WorldSaveLayout(true);
            if(worldDirtyMap)WorldSaveHudMap();

            // 2. Materialize the official-region workspace for this project (vanilla base + any
            //    project-owned direct/modify layers). For a never-registered region this is just
            //    the vanilla/Downpour base.
            string author=ProjectEnsureExistingRegionWorkspace(currentProject,acr,false);
            if(string.IsNullOrWhiteSpace(author)||!File.Exists(author)){worldStatus="Save to Project failed: the official region workspace could not be materialized.";return;}

            // 3. Overlay the user's edited world on top of the vanilla base, then emit the
            //    modify/world/<region>/world_<region>.txt patch from the diff.
            File.Copy(worldFilePath,author,true);
            // Keep a byte-identical copy of the layout sidecar for the session view too.
            try{if(File.Exists(sidecar))File.Copy(sidecar,author+".rve-world-layout.json",true);}catch{}
            // Keep region-adjacent assets (map/properties/displayname) so the region still works.
            try
            {
                string sourceDir=Path.GetDirectoryName(worldFilePath)??string.Empty,authorDir=Path.GetDirectoryName(author)??string.Empty;
                if(Directory.Exists(sourceDir)&&Directory.Exists(authorDir))
                {
                    string low=acr.ToLowerInvariant();
                    foreach(string file in Directory.EnumerateFiles(sourceDir,"*",SearchOption.TopDirectoryOnly))
                    {
                        string name=Path.GetFileName(file);
                        bool keep=name.StartsWith("map_"+low,StringComparison.OrdinalIgnoreCase)
                            ||name.StartsWith("map_image_"+low,StringComparison.OrdinalIgnoreCase)
                            ||name.Equals("properties.txt",StringComparison.OrdinalIgnoreCase)
                            ||name.Equals("displayname.txt",StringComparison.OrdinalIgnoreCase);
                        if(!keep)continue;
                        string dest=Path.Combine(authorDir,name);
                        if(!Path.GetFullPath(file).Equals(Path.GetFullPath(dest),StringComparison.OrdinalIgnoreCase))File.Copy(file,dest,true);
                    }
                }
            }catch(Exception ex){Log("WORLD save-to-project sidecars skipped: "+ex.Message);}

            ProjectSyncExistingRegionWorldPatch(currentProject,author);

            // 4. Register the region as a project world and persist the .RE manifest.
            currentProject.ProjectWorlds[acr]=author;
            currentProject.LastWorld=author;currentProject.LastEditorTab=nameof(MainEditorTab.WorldEditor);
            ProjectWriteRe(currentProject,false);
            // The mod ships its own rooms for every official region it tracks (<mod>/world/<region>-rooms).
            // Make sure the folder exists the moment this project starts writing to the new region,
            // even before the first official render creates room output there.
            try{string low2=ProjectNormalizeAcronym(acr).ToLowerInvariant();if(low2.Length>0)Directory.CreateDirectory(Path.Combine(ProjectWritableRoot(currentProject),"world",low2+"-rooms"));}catch(Exception dirEx){Log("WORLD save-to-project room folder creation skipped: "+dirEx.Message);}

            exported=true;
            Log($"WORLD save-to-project region={acr} author={author} source={worldFilePath}");
        }
        catch(Exception ex)
        {
            Log("WORLD save-to-project failed acr="+acr+": "+ex);
            worldStatus="Save to Project failed: "+ex.Message;
        }
        finally
        {
            // 5. Always restore the originally opened (possibly REX-install-owned) file byte-for-byte.
            if(originalWorld!=null)RestoreBytes(worldFilePath,originalWorld);
            if(originalSidecar!=null)RestoreBytes(sidecar,originalSidecar);else if(File.Exists(sidecar))try{File.Delete(sidecar);}catch{}
        }

        if(!exported)return;

        // 6. Reload the region from its project-owned session view so every subsequent edit/save
        //    lands inside the project instead of the bundled install-side world file.
        string sessionAuthor=ProjectSessionAuthoringWorldPath(currentProject,acr);
        if(string.IsNullOrWhiteSpace(sessionAuthor))sessionAuthor=ProjectWorldEditorPathForSource(currentProject,currentProject.ProjectWorlds[acr]);
        try{WorldEndRenderedPreviewLevelMode();WorldLoad(sessionAuthor);SetMainEditorTab(MainEditorTab.WorldEditor);}catch(Exception ex){Log("WORLD save-to-project reload failed: "+ex.Message);}
        worldStatus=$"Region {acr} registered in the project; modifications were written to modify/world/{acr.ToLowerInvariant()}/world_{acr.ToLowerInvariant()}.txt.";
    }

    private static void WorldLoadSidecar()
    {
        try
        {
            string p=WorldLayoutPath();if(string.IsNullOrEmpty(p)||!File.Exists(p))return;
            var dto=JsonSerializer.Deserialize<WorldLayoutSidecar>(File.ReadAllText(p));if(dto?.Rooms==null)return;
            // v1/v2 sidecars were authored in the incorrect canon*3.25 coordinate space. Applying
            // them would reintroduce the huge gaps this revision fixes, so only v3+ layouts are valid.
            if(dto.Version<3){RuntimeObjectLog.WriteOnce("WORLD-EDITOR","Legacy layout",Path.GetFileName(p),"map_XX devPos","0.3.331 ignored legacy sidecar because it used the pre-dev-map coordinate space");return;}
            foreach(var r in worldRooms)
            {
                if(dto.Rooms.TryGetValue(r.Name,out var v)&&v!=null&&v.Length>=2)r.EditorPos=new Vector2(v[0],v[1]);
                r.LayoutLayer=dto.RoomLayers!=null&&dto.RoomLayers.TryGetValue(r.Name,out int rl)?Math.Clamp(rl,1,99):1;
            }
            worldLayoutLayerNames.Clear();
            if(dto.LayerNames!=null)foreach(var kv in dto.LayerNames)if(kv.Key>=1&&kv.Key<=99&&!string.IsNullOrWhiteSpace(kv.Value))worldLayoutLayerNames[kv.Key]=kv.Value;
            worldLayoutLayerCount=Math.Clamp(Math.Max(dto.LayerCount,worldRooms.Count==0?1:worldRooms.Max(r=>r.LayoutLayer)),1,99);
            worldLayoutLayer=Math.Clamp(dto.ActiveLayer,0,worldLayoutLayerCount);
            worldCustomRegionSupportMod=true;
        }catch(Exception ex){Log("WORLD sidecar load failed: "+ex.Message);}
    }

    private static void WorldMarkLayoutDirty()
    {
        worldDirtyLayout=true;
        worldLayoutLastChangeUtc=DateTime.UtcNow;
    }

    private static void WorldAutosaveLayoutIfDue()
    {
        if(currentProject!=null)return; // Project mode saves on discrete action boundaries instead of a drag timer.
        if(!worldDirtyLayout||worldRooms.Count==0||string.IsNullOrWhiteSpace(worldFilePath))return;
        if(worldLayoutLastChangeUtc==DateTime.MinValue)worldLayoutLastChangeUtc=DateTime.UtcNow;
        if((DateTime.UtcNow-worldLayoutLastChangeUtc).TotalSeconds>=3.0)WorldSaveLayout(true);
    }

    private static void WorldSaveLayout(bool automatic=false)
    {
        if(worldRooms.Count==0||string.IsNullOrWhiteSpace(worldFilePath))return;
        bool sidecarOk=false;
        try
        {
            var dto=new WorldLayoutSidecar{CustomRegionSupportMod=true,LayerCount=worldLayoutLayerCount,ActiveLayer=worldLayoutLayer,LayerNames=new Dictionary<int,string>(worldLayoutLayerNames)};
            foreach(var r in worldRooms){dto.Rooms[r.Name]=new[]{r.EditorPos.X,r.EditorPos.Y};dto.RoomLayers[r.Name]=Math.Clamp(r.LayoutLayer,1,worldLayoutLayerCount);}
            string layoutText=JsonSerializer.Serialize(dto,new JsonSerializerOptions{WriteIndented=true});
            File.WriteAllText(WorldLayoutPath(),layoutText);
            // 2026-11-12: the session authoring workspace is disposable; mirror the editor layout into
            // the .RE so card placements survive every relaunch (same durability as the world rows).
            if(currentProject!=null&&currentProject.Kind==RexProjectKind.World&&!string.IsNullOrWhiteSpace(worldFilePath))
            {
                try{string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(worldFilePath));if(acr.Length>0){currentProject.WorldLayouts[acr]=layoutText;if(!projectActivationInProgress)ProjectWriteReDeferredWorldAutosave(currentProject);}}catch(Exception mirrorEx){Log("WORLD layout .RE mirror failed: "+mirrorEx.Message);}
            }
            worldDirtyLayout=false;sidecarOk=true;
        }
        catch(Exception ex){worldStatus="Layout save failed: "+ex.Message;Log("WORLD sidecar save failed: "+ex);}
        if(sidecarOk){worldStatus=automatic?"Layout autosaved.":"Layout saved (editor sidecar).";WorldUndoRefreshBaselineAfterSave();}
    }

    private static WorldRoomAuthoredVariant WorldCreateAuthoredVariant(string sourcePrefix,int sourceLineIndex,IEnumerable<string> connections,string flags)
    {
        var v=new WorldRoomAuthoredVariant{SourcePrefix=sourcePrefix??string.Empty,SourceLineIndex=sourceLineIndex,Flags=flags??string.Empty};
        if(connections!=null)foreach(string c in connections){string t=(c??string.Empty).Trim();if(t.Length>0)v.Connections.Add(t);}
        return v;
    }

    private static int WorldFindActiveAuthoredVariant(WorldRoom room)
    {
        if(room==null||room.AuthoredVariants.Count==0)return -1;
        for(int i=0;i<room.AuthoredVariants.Count;i++)
        {
            var v=room.AuthoredVariants[i];
            if(v!=null&&WorldTimelineSourceVisibleForVisual(v.SourcePrefix))return i;
        }
        return -1;
    }

    private static void WorldApplyActiveAuthoredVariant(WorldRoom room)
    {
        if(room==null)return;
        int active=WorldFindActiveAuthoredVariant(room);room.ActiveAuthoredVariant=active;room.HasActiveWorldVariant=active>=0;
        room.Connections.Clear();
        if(active<0)
        {
            room.Flags=string.Empty;room.WorldSourcePrefix=string.Empty;room.WorldSourceLineIndex=-1;
            return;
        }
        var v=room.AuthoredVariants[active];
        room.WorldSourcePrefix=v.SourcePrefix??string.Empty;room.WorldSourceLineIndex=v.SourceLineIndex;room.Flags=v.Flags??string.Empty;
        foreach(string c in v.Connections)room.Connections.Add(c);
    }

    private static void WorldApplyAllActiveAuthoredVariants()
    {
        foreach(var room in worldRooms)WorldApplyActiveAuthoredVariant(room);
    }

    private static void WorldSyncActiveAuthoredVariantFromRoom(WorldRoom room)
    {
        if(room==null||room.ActiveAuthoredVariant<0||room.ActiveAuthoredVariant>=room.AuthoredVariants.Count)return;
        var v=room.AuthoredVariants[room.ActiveAuthoredVariant];if(v==null)return;
        v.SourcePrefix=room.WorldSourcePrefix??string.Empty;v.SourceLineIndex=room.WorldSourceLineIndex;v.Flags=room.Flags??string.Empty;v.Connections.Clear();
        foreach(string c in room.Connections)v.Connections.Add(c??string.Empty);
    }

    private static void WorldRefreshAuthoredVariantsFromSavedWorld(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;
        var byName=new Dictionary<string,List<WorldRoomAuthoredVariant>>(StringComparer.OrdinalIgnoreCase);
        bool inRooms=false;string[] lines=File.ReadAllLines(path);
        for(int i=0;i<lines.Length;i++)
        {
            string raw=lines[i]??string.Empty;string line=raw;int comment=line.IndexOf("//",StringComparison.Ordinal);if(comment>=0)line=line[..comment];line=line.Trim();if(line.Length==0)continue;
            string marker=line.Replace(" ","").Replace("\t","").ToUpperInvariant();
            if(marker=="ROOMS"){inRooms=true;continue;}if(marker=="ENDROOMS"||marker=="ENDROOM"){inRooms=false;continue;}if(!inRooms)continue;
            string core=line;string sourcePrefix=WorldTakePreprocessorPrefix(ref core,out _);string[] parts=core.Split(':');if(parts.Length<2)continue;
            string name=parts[0].Trim();if(name.Length==0)continue;
            var cons=parts[1].Split(',').Select(x=>x.Trim()).Where(x=>x.Length>0);
            string flags=parts.Length>=3?string.Join(" : ",parts.Skip(2).Select(x=>x.Trim())).Trim():string.Empty;
            if(!byName.TryGetValue(name,out var list)){list=new List<WorldRoomAuthoredVariant>();byName[name]=list;}
            list.Add(WorldCreateAuthoredVariant(sourcePrefix,i,cons,flags));
        }
        foreach(var room in worldRooms)
        {
            if(!byName.TryGetValue(room.Name,out var list)||list.Count==0)continue;
            room.AuthoredVariants.Clear();room.AuthoredVariants.AddRange(list);WorldApplyActiveAuthoredVariant(room);
        }
    }

    private static void WorldLoad(string path)
    {
        long worldLoadStamp=System.Diagnostics.Stopwatch.GetTimestamp();
        string previousCrashPhase=crashPhase;
        SetCrashPhase("WorldLoad:begin");
        Log("WORLD load begin path="+(path??string.Empty)+" previousPhase="+previousCrashPhase);
        try
        {
            if(string.IsNullOrWhiteSpace(path)||!File.Exists(path)){SetCrashPhase(previousCrashPhase);return;}
            bool samePhysicalWorldReload=false;
            try{samePhysicalWorldReload=!string.IsNullOrWhiteSpace(worldFilePath)&&Path.GetFullPath(worldFilePath).Equals(Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase);}catch{}
            WorldRoomPreviewMode preservedPreviewMode=worldPreviewMode;WorldEditMode preservedEditMode=worldEditMode;bool preservedMapRenderedPreview=worldMapRenderedPreview;WorldMapEditorView preservedMapEditorView=worldMapEditorView;
            worldGateForeignSlotCache.Clear();
            WorldClearUndoHistory();
            worldDenMenuOpenPending=false;worldOffscreenCreatureNodeSelected=false;
            WorldMapReset();WorldDisposePreviewCache();worldRooms.Clear();worldRoomByName.Clear();worldDeletedRooms.Clear();worldNewRoomHighlights.Clear();worldSelectedRoom=-1;worldDirtyLayout=false;worldLayoutLastChangeUtc=DateTime.MinValue;worldDirtyConnections=false;worldDirtyConnectionRooms.Clear();worldConnectionEditMode=WorldConnectionEditMode.None;worldConnectionSourceRoom=-1;worldConnectionSourceExit=-1;worldQuickConnectionMode=WorldQuickConnectionMode.None;worldQuickConnectionSourceRoom=-1;worldQuickConnectionSourceExit=-1;worldCustomRegionSupportMod=true;worldLayoutLayer=0;worldLayoutLayerCount=1;worldLayoutLayerNames.Clear();WorldResetConditionalLinks();worldConditionalRoomIndex=-1;worldConditionalPopupPending=false;worldConditionalDraft.Clear();worldRenameRoomIndex=-1;worldRenameRoomPopupPending=false;worldRenameRoomName=string.Empty;worldRenameRoomStatus=string.Empty;
            // The old Rendered generation is now unreachable. Its GPU resources are retired after
            // this frame's submit; request one managed/native trim at that exact safe boundary.
            if(!samePhysicalWorldReload)WorldDisposeRenderedRuntimeRenderer();
            worldRenderedReloadMemoryTrimPending=true;
            worldFilePath=Path.GetFullPath(path);
            string stem=Path.GetFileNameWithoutExtension(path);
            worldRegion=stem.StartsWith("world_",StringComparison.OrdinalIgnoreCase)?stem[6..].ToUpperInvariant():stem.ToUpperInvariant();
            worldCreatureDataPath=currentProject==null?worldFilePath:WorldResolveEffectiveCreatureWorldPath(worldFilePath,worldRegion);
            string dir=Path.GetDirectoryName(path)??string.Empty;
            if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
            {
                string roomRoot=ProjectRoomReadRoot(currentProject,worldRegion);if(!string.IsNullOrWhiteSpace(roomRoot)&&Directory.Exists(roomRoot))worldManualRoomDataRoot=roomRoot;
            }
            worldMapPath=currentProject!=null&&currentProject.Kind==RexProjectKind.World
                ?ProjectResolveProjectMapForEditor(currentProject,worldFilePath,worldRegion,WorldVisualTimeline())
                :WorldResolveMapConfigPath(worldFilePath,worldRegion,WorldVisualTimeline());
            SetCrashPhase("WorldLoad:ReadMapPositions");Log("WORLD load stage ReadMapPositions map="+worldMapPath);
            var mapPos=WorldReadMapPositions(worldMapPath);
            WorldUpdateOffscreenCreatureNodeFromMap(mapPos);
            SetCrashPhase("WorldLoad:ReadWorldLines");
            bool inRooms=false;string[] authoredWorldLines=File.ReadAllLines(path);
            Log("WORLD load stage ReadWorldLines lines="+authoredWorldLines.Length);
            SetCrashPhase("WorldLoad:ConditionalLinks");WorldLoadConditionalLinks(authoredWorldLines);
            for(int worldLineIndex=0;worldLineIndex<authoredWorldLines.Length;worldLineIndex++)
            {
                string raw=authoredWorldLines[worldLineIndex];string line=raw;int comment=line.IndexOf("//",StringComparison.Ordinal);if(comment>=0)line=line[..comment];line=line.Trim();if(line.Length==0)continue;
                string marker=line.Replace(" ","").Replace("\t","").ToUpperInvariant();
                if(marker=="ROOMS"){inRooms=true;continue;}
                if(marker=="ENDROOMS"||marker=="ENDROOM"){inRooms=false;continue;}
                if(!inRooms)continue;
                string core=line;string sourcePrefix=WorldTakePreprocessorPrefix(ref core,out _);
                string[] parts=core.Split(':');if(parts.Length<2)continue;
                string name=parts[0].Trim();if(name.Length==0)continue;
                string flags=parts.Length>=3?string.Join(" : ",parts.Skip(2).Select(x=>x.Trim())).Trim():string.Empty;
                var connections=parts[1].Split(',').Select(x=>x.Trim()).Where(x=>x.Length>0).ToArray();
                if(worldRoomByName.TryGetValue(name,out var existingRoom))
                {
                    existingRoom.AuthoredVariants.Add(WorldCreateAuthoredVariant(sourcePrefix,worldLineIndex,connections,flags));
                    Log($"WORLD timeline room variant registered: {name} line={worldLineIndex+1} prefix={sourcePrefix}");
                    continue;
                }
                var room=new WorldRoom{Name=name};
                room.AuthoredVariants.Add(WorldCreateAuthoredVariant(sourcePrefix,worldLineIndex,connections,flags));
                if(mapPos.TryGetValue(name,out var mp))
                {
                    room.CanonMapPos=mp.CanonPos;room.DevMapPos=mp.DevPos;room.HasDevMapPos=mp.HasDevPos;room.MapLayer=mp.Layer;room.OriginalMapLayer=mp.Layer;
                    room.MapSubregion=mp.Subregion;room.MapRoomWidth=mp.RoomWidth;room.MapRoomHeight=mp.RoomHeight;room.MapEditorPos=new Vector2(mp.CanonPos.X,-mp.CanonPos.Y);
                    Vector2 p=mp.HasDevPos?mp.DevPos:mp.CanonPos;room.EditorPos=new Vector2(p.X,-p.Y);room.HasMapPos=true;
                }
                worldRooms.Add(room);worldRoomByName[name]=room;
            }
            // Match WorldLoader.PreprocessLine(): only one authored ROOMS variant survives for a
            // concrete timeline. Rooms with no surviving variant do not participate in topology.
            SetCrashPhase("WorldLoad:ApplyVariants");WorldApplyAllActiveAuthoredVariants();
            int repairedGateFlags=0,repairedGateNonLocal=0,repairedGateCrossWorldLeaks=0;
            foreach(var gate in worldRooms)if(WorldIsGate(gate))
            {
                string beforeFlags=gate.Flags??string.Empty;WorldEnsureGateFlag(gate);
                if(!string.Equals(beforeFlags,gate.Flags,StringComparison.Ordinal)){repairedGateFlags++;WorldSyncActiveAuthoredVariantFromRoom(gate);worldDirtyConnections=true;worldDirtyConnectionRooms.Add(gate.Name);}
                repairedGateNonLocal+=WorldGateRepairNonLocalConnections(gate,true);
                repairedGateCrossWorldLeaks+=WorldGateRepairLeakedCounterpartConnections(gate,true);
            }
            if(repairedGateFlags>0)Log($"WORLD load repaired GATE flag on {repairedGateFlags} gate row(s) in {worldRegion}; rows marked dirty for save");
            if(repairedGateNonLocal>0)Log($"WORLD load repaired {repairedGateNonLocal} non-local gate connection(s) in {worldRegion}; current-world rows marked dirty for save");
            if(repairedGateCrossWorldLeaks>0)Log($"WORLD load repaired {repairedGateCrossWorldLeaks} leaked counterpart gate connection(s) in {worldRegion}; current-world rows marked dirty for save");
            Log("WORLD load stage ApplyVariants rooms="+worldRooms.Count);
            SetCrashPhase("WorldLoad:ResolveRoomDirectories");var assetRoots=WorldAssetRoots(path).ToArray();
            var roomDirs=WorldRoomDirectories(path,worldRegion,assetRoots).ToList();
            SetCrashPhase("WorldLoad:ResolveRoomAssets");Log("WORLD load stage ResolveRoomAssets rooms="+worldRooms.Count);
            foreach(var r in worldRooms)
            {
                r.PreviewPath=WorldFindRoomAsset(roomDirs,assetRoots,r.Name,true);
                r.RoomTxtPath=WorldFindRoomAsset(roomDirs,assetRoots,r.Name,false);
                // In Project Mode the .RE embedded authoring TXT is authoritative for editor
                // metadata. Runtime room TXT is still useful as game output, but must not replace
                // the source used for geometry/shortcut/den inspection after a project reload.
                if(currentProject!=null&&ProjectTryGetRoomSource(r.Name,out string projectRoomSource))
                    r.RoomTxtPath=projectRoomSource;
            }
            // If the selected world file is a detached copy, probe once for an exact room TXT and
            // infer its directory instead of leaving every card silently blank. This is bounded and
            // runs only when the normal WorldLoader-compatible resolver found nothing.
            if(worldRooms.Count>0&&!worldRooms.Any(r=>!string.IsNullOrEmpty(r.RoomTxtPath)&&File.Exists(r.RoomTxtPath)))
            {
                string inferred=string.Empty;
                foreach(var probe in worldRooms.Take(3)){inferred=WorldProbeRoomDirectory(path,assetRoots,probe.Name);if(!string.IsNullOrEmpty(inferred))break;}
                if(!string.IsNullOrEmpty(inferred))
                {
                    roomDirs.Insert(0,inferred);
                    foreach(var r in worldRooms)
            {
                r.PreviewPath=WorldFindRoomAsset(roomDirs,assetRoots,r.Name,true);
                r.RoomTxtPath=WorldFindRoomAsset(roomDirs,assetRoots,r.Name,false);
                // In Project Mode the .RE embedded authoring TXT is authoritative for editor
                // metadata. Runtime room TXT is still useful as game output, but must not replace
                // the source used for geometry/shortcut/den inspection after a project reload.
                if(currentProject!=null&&ProjectTryGetRoomSource(r.Name,out string projectRoomSource))
                    r.RoomTxtPath=projectRoomSource;
            }
                }
            }
            // 0.3.620: keep WorldRoom geometry/shortcut/den metadata fully initialized before the
            // first World Editor frame. 0.3.618 made mapped rooms lazy here to reduce Open World
            // latency, but a number of World Editor/rendered-preview paths predate that contract and
            // can observe a partially initialized room immediately after tab entry/reload. Restore
            // the proven eager initialization boundary while keeping the unrelated room-open and
            // official-render startup optimizations from 0.3.618.
            SetCrashPhase("WorldLoad:PrimeGeometryMetadata");
            int geometryWorkers=Math.Clamp(Environment.ProcessorCount<=4?2:Environment.ProcessorCount/2,2,8);
            long geometryPrimeStamp=System.Diagnostics.Stopwatch.GetTimestamp();
            Log($"WORLD load stage PrimeGeometryMetadata begin rooms={worldRooms.Count} workers={geometryWorkers}");
            // Preserve the old fully-initialized WorldLoad boundary, but do the independent TXT/geometry
            // work concurrently. This is the desktop-app pattern we want here: parallel data preparation,
            // one deterministic commit boundary before the first World Editor frame. No lazy half-room state.
            System.Threading.Tasks.Parallel.ForEach(worldRooms,
                new System.Threading.Tasks.ParallelOptions{MaxDegreeOfParallelism=geometryWorkers},
                r=>WorldPrimeGeometryMetadata(r,true,false,false));
            // Gate slot diagnostics stay ordered and off the worker threads because Log() appends
            // to one physical file. All room geometry/shortcut/den metadata is already complete.
            foreach(var r in worldRooms)WorldLogGateRelatedSlotMap(r);
            double geometryPrimeMs=(System.Diagnostics.Stopwatch.GetTimestamp()-geometryPrimeStamp)*1000.0/System.Diagnostics.Stopwatch.Frequency;
            Log($"WORLD load stage PrimeGeometryMetadata end ms={geometryPrimeMs:0.00}");
            SetCrashPhase("WorldLoad:CreatureSpawns");Log("WORLD load stage CreatureSpawns begin");WorldLoadCreatureSpawns();Log("WORLD load stage CreatureSpawns end");
            // The game's own map_<region>[-Timeline].txt DevInterface positions are the layout
            // baseline. Bundled canonical worlds ignore old REX sidecars; custom/project worlds keep
            // their authored editor sidecar exactly as before.
            bool bundledCanonicalWorld=WorldIsBundledCanonicalWorldPath(worldFilePath);
            SetCrashPhase("WorldLoad:AutoLayout");Log("WORLD load stage AutoLayout begin");WorldAutoLayoutMissing();Log("WORLD load stage AutoLayout end");
            if(!bundledCanonicalWorld){SetCrashPhase("WorldLoad:Sidecar");Log("WORLD load stage Sidecar begin");WorldLoadSidecar();Log("WORLD load stage Sidecar end");}
            WorldSanitizeRoomEditorPositions();
            worldPreviewMode=preservedPreviewMode;worldEditMode=preservedEditMode;worldMapEditorView=preservedMapEditorView;
            if(worldPreviewMode==WorldRoomPreviewMode.Rendered)WorldBeginRenderedWarmup();
            if(worldEditMode==WorldEditMode.Map&&preservedMapRenderedPreview)WorldMapSetRenderedPreview(true);
            worldFitPending=true;
            int images=worldRooms.Count(r=>!string.IsNullOrEmpty(r.PreviewPath));
            int geometries=worldRooms.Count(r=>!string.IsNullOrEmpty(r.RoomTxtPath)&&File.Exists(r.RoomTxtPath));
            string creatureSource=!string.IsNullOrWhiteSpace(worldCreatureDataPath)&&!worldCreatureDataPath.Equals(worldFilePath,StringComparison.OrdinalIgnoreCase)?" | creatures: mergedmods":"";
            worldStatus=geometries==0
                ? $"Loaded {worldRooms.Count} rooms | 0 geometry TXT | use Locate Room Data... if Rain World was not auto-detected | {Path.GetFileName(worldFilePath)}{creatureSource}"
                : $"Loaded {worldRooms.Count} rooms | {geometries} geometry TXT | {images} rendered images | {Path.GetFileName(worldFilePath)}{creatureSource}";
            Log($"WORLD loaded region={worldRegion} timeline={WorldVisualTimeline()} rooms={worldRooms.Count} geometryTxt={geometries} images={images} map={worldMapPath} creatureData={worldCreatureDataPath} searchDirs=[{string.Join(" | ",roomDirs)}] assetRoots=[{string.Join(" | ",assetRoots)}]");
            // Loading/reloading a world is navigation only. Never capture/reconcile/sync project
            // files from inside WorldLoad: ProjectCaptureWorldFiles(false) still mutates world/map
            // authoring state and can race the just-loaded World model (notably after render return).
            worldPostLoadGuardFrames=2;worldPostLoadSafeDraw=false;
            double worldLoadMs=(System.Diagnostics.Stopwatch.GetTimestamp()-worldLoadStamp)*1000.0/System.Diagnostics.Stopwatch.Frequency;
            Log("WORLD load end region="+worldRegion+" rooms="+worldRooms.Count+" postLoadGuard=2 totalMs="+worldLoadMs.ToString("0.00",CultureInfo.InvariantCulture));
            SetCrashPhase(previousCrashPhase);
        }
        catch(Exception ex){worldStatus="World load failed: "+ex.Message;Log("WORLD load failed: "+CrashContext()+" | "+ex);SetCrashPhase(previousCrashPhase);}
    }

    private static ImageGpu WorldGetPreview(WorldRoom room,Vector2 displaySize)
        => WorldGetRuntimeRenderedPreview(room,displaySize);

    private static bool WorldCellHas(GeoCell c,int feature)=>c?.Features!=null&&c.Features.Contains(feature);

    private sealed class WorldAirPocketMapVisual
    {
        public Vector2 Pos;
        public Vector2 Handle;
        public float WaterLevel;
    }

    // Rain World RoomSettings first probes ROOM_settings-<Timeline>.txt and falls back to
    // ROOM_settings.txt. Resolve once per explicit cache lifetime: camera motion must never trigger
    // filesystem reprobes. Timeline/project/editor changes invalidate this cache explicitly; manual
    // external file edits are picked up by the World Editor reload command (R).
    private static string WorldResolveRoomVisualSettingsPath(WorldRoom room,string timeline)
    {
        if(room==null||string.IsNullOrWhiteSpace(room.Name))return string.Empty;
        try
        {
            if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
            {
                string specific=ProjectResolveProjectSettingsSource(currentProject,room.Name,timeline);
                if(!string.IsNullOrWhiteSpace(specific)&&File.Exists(specific))return specific;
                string global=ProjectResolveProjectSettingsSource(currentProject,room.Name,string.Empty);
                if(!string.IsNullOrWhiteSpace(global)&&File.Exists(global))return global;
            }

            string dirA=string.IsNullOrWhiteSpace(room.RoomTxtPath)?string.Empty:(Path.GetDirectoryName(room.RoomTxtPath)??string.Empty);
            string dirB=string.IsNullOrWhiteSpace(room.PreviewPath)?string.Empty:(Path.GetDirectoryName(room.PreviewPath)??string.Empty);
            for(int pass=0;pass<2;pass++)
            {
                string dir=pass==0?dirA:dirB;
                if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir)||(pass==1&&dir.Equals(dirA,StringComparison.OrdinalIgnoreCase)))continue;
                if(!string.IsNullOrWhiteSpace(timeline))
                {
                    string specific=FindCaseInsensitiveFile(dir,room.Name+"_settings-"+timeline+".txt");
                    if(!string.IsNullOrWhiteSpace(specific)&&File.Exists(specific))return specific;
                }
                string global=FindCaseInsensitiveFile(dir,room.Name+"_settings.txt");
                if(!string.IsNullOrWhiteSpace(global)&&File.Exists(global))return global;
            }
        }
        catch(Exception ex){Log($"WORLD AirPocket settings lookup failed {room.Name}: {ex.Message}");}
        return string.Empty;
    }

    [System.ThreadStatic]
    private static int WorldRefreshSettingsReentrancy;

    private static void WorldRefreshRoomVisualSettingsCache(WorldRoom room,bool force=false)
    {
        // Settings resolution can re-enter through the preview-runtime query; never recurse.
        if(WorldRefreshSettingsReentrancy>3)return;
        WorldRefreshSettingsReentrancy++;
        try{WorldRefreshRoomVisualSettingsCacheCore(room,force);}
        finally{WorldRefreshSettingsReentrancy--;}
    }

    private static void WorldRefreshRoomVisualSettingsCacheCore(WorldRoom room,bool force=false)
    {
        if(room==null)return;
        string timeline=WorldVisualTimeline();
        long now=DateTime.UtcNow.Ticks;
        bool timelineChanged=!room.VisualSettingsCacheTimeline.Equals(timeline,StringComparison.OrdinalIgnoreCase);
        bool cacheInitialized=room.VisualSettingsNextProbeTicks!=0;
        if(!force&&!timelineChanged&&cacheInitialized)return;

        string oldPath=room.VisualSettingsCachePath;long oldStamp=room.VisualSettingsCacheStamp;
        string path=timelineChanged?string.Empty:oldPath;
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))path=WorldResolveRoomVisualSettingsPath(room,timeline);
        long stamp=0;
        try{if(!string.IsNullOrWhiteSpace(path)&&File.Exists(path))stamp=File.GetLastWriteTimeUtc(path).Ticks;}catch{}

        room.VisualSettingsCacheTimeline=timeline;room.VisualSettingsCachePath=path;room.VisualSettingsCacheStamp=stamp;
        // Non-zero is an initialized sentinel, not a future polling deadline.
        room.VisualSettingsNextProbeTicks=now==0?1:now;

        bool changed=timelineChanged||!oldPath.Equals(path,StringComparison.OrdinalIgnoreCase)||oldStamp!=stamp;
        if(changed)
        {
            room.AirPocketVisualCache=null;room.AirPocketVisualCachePath=string.Empty;room.AirPocketVisualCacheStamp=long.MinValue;
            room.GeometryPreviewCacheKey=string.Empty;
        }
    }

    private static string WorldRoomVisualSettingsPath(WorldRoom room)
    {
        WorldRefreshRoomVisualSettingsCache(room);
        return room?.VisualSettingsCachePath??string.Empty;
    }

    private static void WorldInvalidateVisualSettingsCache(WorldRoom room)
    {
        if(room==null)return;
        room.VisualSettingsCacheTimeline=string.Empty;room.VisualSettingsCachePath=string.Empty;room.VisualSettingsCacheStamp=0;room.VisualSettingsNextProbeTicks=0;
        room.AirPocketVisualCache=null;room.AirPocketVisualCachePath=string.Empty;room.AirPocketVisualCacheStamp=long.MinValue;room.GeometryPreviewCacheKey=string.Empty;
        room.WaterMaskCache=null;room.WaterMaskCacheWidth=room.WaterMaskCacheHeight=0;room.WaterMaskCacheBaseLevel=int.MinValue;room.WaterMaskCacheSettingsStamp=long.MinValue;room.WaterMaskCacheSettingsPath=string.Empty;
    }

    private static void WorldInvalidateVisualSettingsCacheForPath(string settingsPath)
    {
        if(string.IsNullOrWhiteSpace(settingsPath))return;
        string stem=Path.GetFileNameWithoutExtension(settingsPath)??string.Empty;
        foreach(WorldRoom room in worldRooms)
        {
            if(room==null||string.IsNullOrWhiteSpace(room.Name))continue;
            string prefix=room.Name+"_settings";
            if(stem.Equals(prefix,StringComparison.OrdinalIgnoreCase)||stem.StartsWith(prefix+"-",StringComparison.OrdinalIgnoreCase))
            {
                WorldInvalidateVisualSettingsCache(room);return;
            }
        }
    }

    private static void WorldInvalidateVisualSettingsCaches()
    {
        foreach(WorldRoom room in worldRooms)WorldInvalidateVisualSettingsCache(room);
    }

    private static List<WorldAirPocketMapVisual> WorldReadRoomAirPockets(WorldRoom room)
    {
        if(room==null)return new List<WorldAirPocketMapVisual>();
        WorldRefreshRoomVisualSettingsCache(room);
        string settings=room.VisualSettingsCachePath;long stamp=room.VisualSettingsCacheStamp;
        if(room.AirPocketVisualCache!=null&&room.AirPocketVisualCachePath.Equals(settings,StringComparison.OrdinalIgnoreCase)&&room.AirPocketVisualCacheStamp==stamp)
            return room.AirPocketVisualCache;

        var result=new List<WorldAirPocketMapVisual>();
        if(string.IsNullOrWhiteSpace(settings)||stamp==0)
        {
            room.AirPocketVisualCache=result;room.AirPocketVisualCachePath=settings;room.AirPocketVisualCacheStamp=stamp;return result;
        }
        try
        {
            foreach(string rawLine in File.ReadLines(settings))
            {
                int split=rawLine.IndexOf(": ",StringComparison.Ordinal);if(split<=0)continue;
                if(!rawLine[..split].Equals("PlacedObjects",StringComparison.OrdinalIgnoreCase))continue;
                string value=rawLine[(split+2)..];
                foreach(string rawRecord in value.Split(new[]{", "},StringSplitOptions.RemoveEmptyEntries))
                {
                    string record=rawRecord.Trim().TrimEnd(',');
                    string[] fields=record.Split(new[]{"><"},StringSplitOptions.None);
                    if(fields.Length<4||!fields[0].Trim().Equals("AirPocket",StringComparison.OrdinalIgnoreCase))continue;
                    if(!float.TryParse(fields[1],NumberStyles.Any,CultureInfo.InvariantCulture,out float px)||
                       !float.TryParse(fields[2],NumberStyles.Any,CultureInfo.InvariantCulture,out float py))continue;
                    string data=string.Join("><",fields.Skip(3));string[] tok=data.Split('~');if(tok.Length<6)continue;
                    if(!float.TryParse(tok[0],NumberStyles.Any,CultureInfo.InvariantCulture,out float hx)||
                       !float.TryParse(tok[1],NumberStyles.Any,CultureInfo.InvariantCulture,out float hy)||
                       !float.TryParse(tok[5],NumberStyles.Any,CultureInfo.InvariantCulture,out float level))continue;
                    result.Add(new WorldAirPocketMapVisual{Pos=new Vector2(px,py),Handle=new Vector2(hx,hy),WaterLevel=level});
                }
                break;
            }
        }
        catch(Exception ex){Log($"WORLD AirPocket parse failed {room.Name}: {ex.Message}");}
        room.AirPocketVisualCache=result;room.AirPocketVisualCachePath=settings;room.AirPocketVisualCacheStamp=stamp;
        return result;
    }

    // Room.StaticGetTilePosition(Vector2), copied literally. The cast is intentionally truncation
    // toward zero; the +20/-1 form gives Rain World's floor-like behavior for negative coordinates.
    private static int WorldRainTilePosition(float pos)=>(int)((pos+20f)/20f)-1;

    // Static authoring/map equivalent of Room.ModifyTileWaterLevels' AirPocket pass. This has no
    // physics or wave simulation: it only answers which realized room tiles Rain World marks as
    // AnyWater before DevInterface.MiniMap.CreateMapTexture() samples them.
    private static bool[] WorldBuildRoomWaterMask(WorldRoom room,int width,int height)
    {
        width=Math.Max(1,width);height=Math.Max(1,height);
        if(room==null)return new bool[width*height];
        WorldRefreshRoomVisualSettingsCache(room);
        if(room.WaterMaskCache!=null&&room.WaterMaskCacheWidth==width&&room.WaterMaskCacheHeight==height&&
           room.WaterMaskCacheBaseLevel==room.WaterLevel&&room.WaterMaskCacheHasWater==room.HasWater&&
           room.WaterMaskCacheSettingsStamp==room.VisualSettingsCacheStamp&&room.WaterMaskCacheSettingsPath.Equals(room.VisualSettingsCachePath,StringComparison.OrdinalIgnoreCase))
            return room.WaterMaskCache;

        var water=new bool[width*height];
        if(room.HasWater&&room.WaterLevel>=0)
            for(int y=0;y<height;y++)if(y<=room.WaterLevel)for(int x=0;x<width;x++)water[y*width+x]=true;

        foreach(WorldAirPocketMapVisual pocket in WorldReadRoomAirPockets(room))
        {
            Vector2 a=Vector2.Min(pocket.Pos,pocket.Pos+pocket.Handle),b=Vector2.Max(pocket.Pos,pocket.Pos+pocket.Handle);
            int minX=Math.Max(WorldRainTilePosition(a.X),0),maxX=Math.Min(WorldRainTilePosition(b.X),width-1);
            int minY=Math.Max(WorldRainTilePosition(a.Y),0),maxY=Math.Min(WorldRainTilePosition(b.Y),height-1);
            if(minX>maxX||minY>maxY)continue;
            int surfaceY=WorldRainTilePosition(a.Y+pocket.WaterLevel);
            for(int y=minY;y<=maxY;y++)for(int x=minX;x<=maxX;x++)water[y*width+x]=y<=surfaceY;
        }
        room.WaterMaskCache=water;room.WaterMaskCacheWidth=width;room.WaterMaskCacheHeight=height;room.WaterMaskCacheBaseLevel=room.WaterLevel;room.WaterMaskCacheHasWater=room.HasWater;
        room.WaterMaskCacheSettingsStamp=room.VisualSettingsCacheStamp;room.WaterMaskCacheSettingsPath=room.VisualSettingsCachePath;
        return water;
    }

    private static long WorldGeometryCacheEstimateBytes(WorldRoom room)
    {
        ParsedGeometry pg=room?.GeometryCache;if(pg==null)return 0L;
        // GeoCell is a reference object with a List<int> even when empty; the object graph is much
        // larger than the raw terrain values. This intentionally overestimates a little so GC has
        // headroom for the actual editor/document working set.
        return Math.Max(4096L,(long)Math.Max(1,pg.Width)*Math.Max(1,pg.Height)*3L*96L);
    }

    private static void WorldTrimGeometryCpuWorkingSet()
    {
        var cached=worldRooms.Where(r=>r?.GeometryCache!=null)
            .OrderByDescending(r=>r==WorldSelectedRoomOrNull()?1:0)
            .ThenByDescending(r=>r.GeometryCacheLastUseFrame)
            .ToList();
        long used=0L;
        foreach(var room in cached)
        {
            long bytes=WorldGeometryCacheEstimateBytes(room);
            bool selected=ReferenceEquals(room,WorldSelectedRoomOrNull());
            if(selected||used+bytes<=WorldGeometryCpuCacheBudgetBytes){used+=bytes;continue;}
            room.GeometryCache=null;room.GeometryCacheSource=string.Empty;room.GeometryCacheLastUseFrame=int.MinValue;
        }
    }

    private static void WorldTrimGeometryPreviewGpuWorkingSet()
    {
        if(worldGeometryPreviewCache.Count==0)return;
        var keep=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var room in worldGeometryVisibleThisFrame)
            if(room!=null&&!string.IsNullOrWhiteSpace(room.GeometryPreviewCacheKey))keep.Add(room.GeometryPreviewCacheKey);
        foreach(string key in worldGeometryPreviewCache.Keys.ToList())
        {
            if(keep.Contains(key))continue;
            ImageGpu gpu=worldGeometryPreviewCache[key];worldGeometryPreviewCache.Remove(key);
            if(gpu!=null)worldRetiredPreviewGpu.Add(gpu);
        }
        foreach(var room in worldRooms)
            if(room!=null&&!string.IsNullOrWhiteSpace(room.GeometryPreviewCacheKey)&&!worldGeometryPreviewCache.ContainsKey(room.GeometryPreviewCacheKey))room.GeometryPreviewCacheKey=string.Empty;
    }

    private static WorldRoom WorldSelectedRoomOrNull()
        => worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count?worldRooms[worldSelectedRoom]:null;

    private static ImageGpu WorldGetGeometryPreview(WorldRoom room)
    {
        if(room==null)return null;
        WorldProbeRoomGeometryStamp(room);
        if(!string.IsNullOrWhiteSpace(room.GeometryPreviewCacheKey)&&
           worldGeometryPreviewCache.TryGetValue(room.GeometryPreviewCacheKey,out var hotCached))return hotCached;
        if(room.GeometrySourceMissing)return null;
        if(string.IsNullOrWhiteSpace(room.RoomTxtPath)||(room.GeometryCache==null&&!File.Exists(room.RoomTxtPath)))
        {
            room.GeometryError="room TXT not found in world/mod/Levels search paths";room.GeometrySourceMissing=true;
            return null;
        }

        // Only the one room that is allowed to build a new preview this frame may perform the
        // initial settings lookup. Previously every visible card hit Directory/File APIs first and
        // only then honored worldPreviewLoadsThisFrame, which made large worlds stall continuously.
        if(string.IsNullOrWhiteSpace(room.GeometryPreviewCacheKey)&&worldPreviewLoadsThisFrame>=1)return null;

        SetCrashPhase("WorldDraw:GeometryPreviewSettings:"+(room.Name??string.Empty));
        WorldRefreshRoomVisualSettingsCache(room);
        string waterSettings=room.VisualSettingsCachePath;long waterStamp=room.VisualSettingsCacheStamp;
        string geometryCacheKey=room.RoomTxtPath+"|room="+room.GeometryFileStampTicks.ToString(CultureInfo.InvariantCulture)+":"+room.GeometryFileStampLength.ToString(CultureInfo.InvariantCulture)+"|water="+waterSettings+"|"+waterStamp.ToString(CultureInfo.InvariantCulture)+"|timeline="+WorldVisualTimeline();
        if(worldGeometryPreviewCache.TryGetValue(geometryCacheKey,out var cached))
        {
            room.GeometryPreviewCacheKey=geometryCacheKey;return cached;
        }
        if(worldDeferredGeometryPreviewKeys.Contains(geometryCacheKey))return null;
        if(worldPreviewLoadsThisFrame>=1)return null;
        worldPreviewLoadsThisFrame++;
        try
        {
            ParsedGeometry pg=WorldLoadRoomGeometry(room);
            room.GeometryWidth=pg.Width;room.GeometryHeight=pg.Height;room.GeometryError=string.Empty;
            room.ShortcutEntrances=room.ShortcutDots=room.RoomEntrances=room.CreatureDens=room.ScavengerHoles=0;WorldRefreshExitShortcutMetadata(room,pg);
            for(int yy=0;yy<pg.Height;yy++)for(int xx=0;xx<pg.Width;xx++)
            {
                GeoCell qc=pg.Cells[0,xx,yy];if(qc==null)continue;if(qc.Terrain==7)room.ShortcutEntrances++;
                if(WorldCellHas(qc,5))room.ShortcutDots++;if(WorldCellHas(qc,6))room.RoomEntrances++;if(WorldCellHas(qc,7))room.CreatureDens++;if(WorldCellHas(qc,21))room.ScavengerHoles++;
            }
            WorldRefreshCreatureDenMetadata(room,pg);
            // DevInterface.MiniMap Dev View uses Scale=2. Keep the geometry texture at that
            // density so the World Editor footprint matches Rain World's dev-map model.
            float sc=WorldDevTileScale;
            int w=Math.Max(1,(int)MathF.Ceiling(pg.Width*sc)),h=Math.Max(1,(int)MathF.Ceiling(pg.Height*sc));
            SetCrashPhase("WorldDraw:GeometryPreviewBitmap:"+(room.Name??string.Empty)+":"+w.ToString(CultureInfo.InvariantCulture)+"x"+h.ToString(CultureInfo.InvariantCulture));
            using var bmp=new Bitmap(w,h,PixelFormat.Format32bppArgb);
            using Graphics g=Graphics.FromImage(bmp);
            g.Clear(Color.FromArgb(255,104,112,126));g.SmoothingMode=SmoothingMode.None;g.PixelOffsetMode=PixelOffsetMode.Half;
            // World-map convention: empty/background is the lighter neutral tone; physical terrain is darker.
            Color solid=Color.FromArgb(255,18,21,26), secondary=Color.FromArgb(255,73,80,92), platform=Color.FromArgb(255,139,149,164);
            Color shortcut=Color.FromArgb(255,238,196,82), entrance=Color.FromArgb(255,91,190,229), den=Color.FromArgb(255,194,112,211), scav=Color.FromArgb(255,230,137,76);
            void DrawRoomWater()
            {
                int rw=Math.Max(1,room.RuntimeRoomWidth>0?room.RuntimeRoomWidth:(room.GeometryRuntimeFormat?pg.Width:Math.Max(1,pg.Width-room.RuntimeBufferLeft-room.RuntimeBufferRight)));
                int rh=Math.Max(1,room.RuntimeRoomHeight>0?room.RuntimeRoomHeight:(room.GeometryRuntimeFormat?pg.Height:Math.Max(1,pg.Height-room.RuntimeBufferTop-room.RuntimeBufferBottom)));
                bool[] water=WorldBuildRoomWaterMask(room,rw,rh);bool anyWater=false;for(int wi=0;wi<water.Length;wi++)if(water[wi]){anyWater=true;break;}if(!anyWater)return;
                using var wb=new SolidBrush(Color.FromArgb(105,54,137,211));
                using var wp=new Pen(Color.FromArgb(235,104,196,244),Math.Max(1f,sc*.32f));
                for(int runtimeY=0;runtimeY<rh;runtimeY++)for(int runtimeX=0;runtimeX<rw;runtimeX++)
                {
                    if(!water[runtimeY*rw+runtimeX])continue;
                    int sx,sy,drawY;
                    if(room.GeometryRuntimeFormat){sx=runtimeX;sy=runtimeY;drawY=pg.Height-1-runtimeY;}
                    else{sx=runtimeX+room.RuntimeBufferLeft;sy=room.RuntimeBufferTop+(rh-1-runtimeY);drawY=sy;}
                    if(sx<0||sy<0||sx>=pg.Width||sy>=pg.Height)continue;
                    GeoCell wc=pg.Cells[0,sx,sy];
                    // DevInterface.MapObject first keeps terrain classification, then tints only
                    // AnyWater. Solid remains visually solid rather than getting an AirPocket
                    // rectangle painted above it.
                    if(wc!=null&&wc.Terrain==1)continue;
                    float x0=sx*sc,y0=drawY*sc;g.FillRectangle(wb,x0,y0,Math.Max(1f,sc+.2f),Math.Max(1f,sc+.2f));
                    bool surface=runtimeY==rh-1||!water[(runtimeY+1)*rw+runtimeX];
                    if(surface){float ly=(drawY+.5f)*sc;g.DrawLine(wp,x0,ly,(sx+1)*sc,ly);}
                }
            }
            bool CellAt(int x,int y,out GeoCell q){q=null;if(x<0||y<0||x>=pg.Width||y>=pg.Height)return false;q=pg.Cells[0,x,y];return q!=null;}
            bool ShortcutConnectableAt(int x,int y)=>CellAt(x,y,out var q)&&(WorldCellHas(q,5)||WorldCellHas(q,7)||WorldCellHas(q,6)||WorldCellHas(q,19)||WorldCellHas(q,21));
            bool SolidAt(int x,int y)=>CellAt(x,y,out var q)&&q.Terrain==1;
            bool FacingTerrainAt(int x,int y)=>CellAt(x,y,out var q)&&(q.Terrain==1||q.Terrain==9||(q.Terrain>=2&&q.Terrain<=5));
            int ShortcutDir(int x,int y)
            {
                int count=0,dx=0,dy=0,dir=0;
                if(ShortcutConnectableAt(x-1,y)){dir=1;dx=-1;dy=0;count++;}
                if(ShortcutConnectableAt(x+1,y)){dir=3;dx=1;dy=0;count++;}
                if(ShortcutConnectableAt(x,y-1)){dir=2;dx=0;dy=-1;count++;}
                if(ShortcutConnectableAt(x,y+1)){dir=4;dx=0;dy=1;count++;}
                if(count!=1)return 0;int fromX=x-dx,fromY=y-dy,toX=x+dx,toY=y+dy;
                if(!FacingTerrainAt(toX,toY)||!CellAt(fromX,fromY,out var from))return 0;
                if(from.Terrain!=0&&from.Terrain!=6)return 0;
                for(int i=-1;i<=1;i++){if(!SolidAt(x+dy+dx*i,y+dx+dy*i))return 0;if(!SolidAt(x-dy+dx*i,y-dx+dy*i))return 0;}
                return dir;
            }
            bool RouteNode(GeoCell q)=>q!=null&&(q.Terrain==7||WorldCellHas(q,5)||WorldCellHas(q,6)||WorldCellHas(q,7)||WorldCellHas(q,13)||WorldCellHas(q,19)||WorldCellHas(q,21));
            // Shortcut travel chain preview: connect cardinally-adjacent shortcut/target cells.
            // This mirrors how the geometry editor communicates a continuous shortcut path without
            // pretending that the world-file room connection itself is a physical line in the room.
            using(var routePen=new Pen(Color.FromArgb(180,238,196,82),Math.Max(1f,sc*.20f)))
            {
                for(int y=0;y<pg.Height;y++)for(int x=0;x<pg.Width;x++)
                {
                    GeoCell q=pg.Cells[0,x,y];if(!RouteNode(q))continue;
                    int drawY=room.GeometryRuntimeFormat?(pg.Height-1-y):y;float cx=(x+.5f)*sc,cy=(drawY+.5f)*sc;
                    if(x+1<pg.Width&&RouteNode(pg.Cells[0,x+1,y]))g.DrawLine(routePen,cx,cy,(x+1.5f)*sc,cy);
                    if(y+1<pg.Height&&RouteNode(pg.Cells[0,x,y+1]))
                    {int drawY2=room.GeometryRuntimeFormat?(pg.Height-1-(y+1)):(y+1);g.DrawLine(routePen,cx,cy,cx,(drawY2+.5f)*sc);}
                }
            }
            for(int y=0;y<pg.Height;y++)for(int x=0;x<pg.Width;x++)
            {
                GeoCell c=pg.Cells[0,x,y];if(c==null)continue;
                int drawY=room.GeometryRuntimeFormat?(pg.Height-1-y):y;
                float x0=x*sc,y0=drawY*sc,x1=(x+1)*sc,y1=(drawY+1)*sc;
                if(WorldCellHas(c,106)&&c.Terrain==0){using var wb=new SolidBrush(Color.FromArgb(255,48,53,61));g.FillRectangle(wb,x0,y0,Math.Max(1,sc+.2f),Math.Max(1,sc+.2f));}
                if(c.Terrain==1||c.Terrain==8){using var b=new SolidBrush(solid);g.FillRectangle(b,x0,y0,Math.Max(1,sc+.2f),Math.Max(1,sc+.2f));}
                else if(c.Terrain==9){using var pen=new Pen(Color.FromArgb(220,169,114,190),Math.Max(1,sc*.18f));g.DrawRectangle(pen,x0,y0,Math.Max(1,sc),Math.Max(1,sc));}
                else if(c.Terrain==6){using var pen=new Pen(platform,Math.Max(1,sc*.22f));g.DrawLine(pen,x0,y0+Math.Max(.5f,sc*.18f),x1,y0+Math.Max(.5f,sc*.18f));}
                else if(c.Terrain>=2&&c.Terrain<=5)
                {
                    PointF[] tri=c.Terrain switch
                    {
                        2=>new[]{new PointF(x0,y1),new PointF(x1,y1),new PointF(x0,y0)},
                        3=>new[]{new PointF(x0,y1),new PointF(x1,y1),new PointF(x1,y0)},
                        4=>new[]{new PointF(x0,y0),new PointF(x1,y0),new PointF(x0,y1)},
                        _=>new[]{new PointF(x0,y0),new PointF(x1,y0),new PointF(x1,y1)}
                    };using var b=new SolidBrush(solid);g.FillPolygon(b,tri);
                }
                if(c.Terrain==7)
                {
                    using var b=new SolidBrush(Color.FromArgb(115,238,196,82));g.FillRectangle(b,x0,y0,Math.Max(1,sc),Math.Max(1,sc));
                    using var pen=new Pen(shortcut,Math.Max(1,sc*.18f));g.DrawRectangle(pen,x0,y0,Math.Max(1,sc),Math.Max(1,sc));
                    int sd=ShortcutDir(x,y);if(room.GeometryRuntimeFormat){if(sd==2)sd=4;else if(sd==4)sd=2;}
                    float ccx=(x+.5f)*sc,ccy=(drawY+.5f)*sc,d=Math.Max(1f,sc*.32f);
                    if(sd==0){g.DrawLine(pen,ccx-d,ccy-d,ccx+d,ccy+d);g.DrawLine(pen,ccx+d,ccy-d,ccx-d,ccy+d);}
                    else
                    {
                        float ex=ccx,ey=ccy;if(sd==1)ex-=d;else if(sd==3)ex+=d;else if(sd==2)ey-=d;else ey+=d;
                        g.DrawLine(pen,ccx,ccy,ex,ey);
                        float ah=Math.Max(.7f,d*.45f);
                        if(sd==1||sd==3){float sx=sd==1?1:-1;g.DrawLine(pen,ex,ey,ex+sx*ah,ey-ah);g.DrawLine(pen,ex,ey,ex+sx*ah,ey+ah);}
                        else{float sy=sd==2?1:-1;g.DrawLine(pen,ex,ey,ex-ah,ey+sy*ah);g.DrawLine(pen,ex,ey,ex+ah,ey+sy*ah);}
                    }
                }
                // Geometry features: beams first, then shortcut/entrance targets on top.
                // Match the Level Editor/Rained authoring contract exactly: feature 1 is the
                // horizontal pole and feature 2 is the vertical pole. The old World preview drew
                // these reversed, so rooms opened directly from Level Editor looked ambiguous/wrong.
                if(WorldCellHas(c,1)){using var pen=new Pen(secondary,Math.Max(1,sc*.20f));g.DrawLine(pen,x0,(drawY+.5f)*sc,x1,(drawY+.5f)*sc);}
                if(WorldCellHas(c,2)){using var pen=new Pen(secondary,Math.Max(1,sc*.20f));g.DrawLine(pen,(x+.5f)*sc,y0,(x+.5f)*sc,y1);}
                float cx=(x+.5f)*sc,cy=(drawY+.5f)*sc,rad=Math.Max(1.15f,sc*.28f);
                if(WorldCellHas(c,5)){using var b=new SolidBrush(shortcut);g.FillEllipse(b,cx-rad,cy-rad,rad*2,rad*2);}
                if(WorldCellHas(c,6)){using var b=new SolidBrush(entrance);g.FillRectangle(b,cx-rad,cy-rad,rad*2,rad*2);}
                if(WorldCellHas(c,7)){using var b=new SolidBrush(den);g.FillEllipse(b,cx-rad,cy-rad,rad*2,rad*2);}
                if(WorldCellHas(c,21)){using var b=new SolidBrush(scav);g.FillEllipse(b,cx-rad,cy-rad,rad*2,rad*2);}
                if(WorldCellHas(c,13)){using var pen=new Pen(Color.FromArgb(255,112,194,118),Math.Max(1,sc*.22f));g.DrawEllipse(pen,cx-rad,cy-rad,rad*2,rad*2);}
                if(WorldCellHas(c,19)){using var pen=new Pen(Color.FromArgb(255,226,109,145),Math.Max(1,sc*.22f));g.DrawRectangle(pen,cx-rad,cy-rad,rad*2,rad*2);}
            }
            // Apply the minimap-style water tint after terrain classification. Solid tiles are skipped
            // inside DrawRoomWater(), while traversable terrain keeps the same water-visible layer.
            DrawRoomWater();
            string cachePrefix=room.RoomTxtPath+"|water=";
            // Keep GPU resource/binding creation out of DrawUi. The bitmap is a detached copy owned
            // by the deferred queue and is uploaded after SwapBuffers on the same main thread.
            WorldQueueDeferredGeometryPreviewUpload(room,geometryCacheKey,cachePrefix,new Bitmap(bmp));
            SetCrashPhase("WorldDraw:GeometryPreviewQueued:"+(room.Name??string.Empty));
            return null;
        }
        catch(Exception ex){room.GeometryError=ex.Message;Log($"WORLD geometry preview failed {room.Name}: {ex.Message}");return null;}
    }

    private static int WorldExitCount(WorldRoom room)=>room==null?0:room.ExitNodeTiles.Count;

    private static string WorldConnectionAt(WorldRoom room,int exitIndex)
        => room!=null&&exitIndex>=0&&exitIndex<room.Connections.Count?(room.Connections[exitIndex]??string.Empty).Trim():string.Empty;

    private static bool WorldExitIsFree(WorldRoom room,int exitIndex)
    {
        if(room==null||exitIndex<0||exitIndex>=WorldExitCount(room))return false;
        string c=WorldConnectionAt(room,exitIndex);
        return c.Length==0||c.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase);
    }

    private static bool WorldExitCanConnectTo(WorldRoom room,int exitIndex,string otherRoomName)
    {
        if(room==null||exitIndex<0||exitIndex>=WorldExitCount(room))return false;
        string c=WorldConnectionAt(room,exitIndex);
        if(c.Length==0||c.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase))return true;
        // A half-broken reciprocal is repairable, not "occupied". This matters for shelters/gates
        // because a shelter usually has only one RoomExit: if it already says GATE_X_Y while the
        // gate side became DISCONNECTED, requiring both ends to be free makes the pair impossible
        // to repair from the editor even though it is exactly the pair the user selected.
        return !string.IsNullOrWhiteSpace(otherRoomName)&&c.Equals(otherRoomName.Trim(),StringComparison.OrdinalIgnoreCase);
    }

    private static bool WorldExitIsConnected(WorldRoom room,int exitIndex)
    {
        if(room==null||exitIndex<0||exitIndex>=WorldExitCount(room))return false;
        string c=WorldConnectionAt(room,exitIndex);
        return c.Length>0&&!c.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)&&!c.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase);
    }

    private static void WorldEnsureConnectionSlot(WorldRoom room,int exitIndex)
    {
        if(room==null||exitIndex<0)return;
        while(room.Connections.Count<=exitIndex)room.Connections.Add("DISCONNECTED");
    }

    private static bool WorldExitHasShortcutEntrance(WorldRoom room,int exitIndex)
    {
        if(room==null||exitIndex<0||exitIndex>=room.ExitShortcutTiles.Count)return false;
        Vector2 t=room.ExitShortcutTiles[exitIndex];return !float.IsNaN(t.X)&&!float.IsNaN(t.Y);
    }

    private static Vector2 WorldExitShortcutTile(WorldRoom room,int exitIndex)
    {
        if(room!=null&&exitIndex>=0&&exitIndex<room.ExitShortcutTiles.Count)
        {
            Vector2 t=room.ExitShortcutTiles[exitIndex];if(!float.IsNaN(t.X)&&!float.IsNaN(t.Y))return t;
        }
        if(room!=null&&exitIndex>=0&&exitIndex<room.ExitNodeTiles.Count)return room.ExitNodeTiles[exitIndex];
        return new Vector2(float.NaN,float.NaN);
    }

    private static Vector2 WorldExitShortcutPoint(WorldRoom room,int exitIndex)
    {
        Vector2 tile=WorldExitShortcutTile(room,exitIndex);if(float.IsNaN(tile.X)||float.IsNaN(tile.Y))return WorldRoomCenter(room);
        float y=room.GeometryRuntimeFormat?(room.GeometryHeight-1-tile.Y):tile.Y;
        return room.EditorPos+new Vector2((tile.X+.5f)*WorldDevTileScale,(y+.5f)*WorldDevTileScale);
    }

    private static bool WorldRoomHasFreeExit(WorldRoom room)
    {
        if(room==null)return false;
        for(int i=0,n=WorldExitCount(room);i<n;i++)if(WorldExitIsFree(room,i))return true;
        return false;
    }

    private static int WorldFindConnectionExitTo(WorldRoom source,WorldRoom target)
    {
        if(source==null||target==null)return -1;
        for(int i=0;i<WorldExitCount(source);i++)
            if(WorldExitIsConnected(source,i)&&WorldConnectionAt(source,i).Equals(target.Name,StringComparison.OrdinalIgnoreCase))return i;
        return -1;
    }

    private static bool WorldRoomHasLoadedRemovableConnection(WorldRoom room)
    {
        if(room==null)return false;
        for(int i=0;i<WorldExitCount(room);i++)
        {
            if(!WorldExitIsConnected(room,i))continue;
            string target=WorldConnectionAt(room,i);
            if(worldRoomByName.ContainsKey(target))return true;
        }
        return false;
    }

    private static bool WorldQuickConnectionRoomEligible(int roomIndex,WorldRoom room)
    {
        if(worldQuickConnectionMode==WorldQuickConnectionMode.None||room==null)return false;
        if(worldQuickConnectionMode==WorldQuickConnectionMode.Remove)
        {
            for(int i=0,n=WorldExitCount(room);i<n;i++)if(WorldExitIsConnected(room,i))return true;
            return false;
        }
        if(worldQuickConnectionSourceRoom<0)return WorldRoomHasFreeExit(room);
        if(roomIndex==worldQuickConnectionSourceRoom)return true;
        if(worldQuickConnectionSourceRoom<0||worldQuickConnectionSourceRoom>=worldRooms.Count)return false;
        string sourceName=worldRooms[worldQuickConnectionSourceRoom].Name;
        for(int i=0,n=WorldExitCount(room);i<n;i++)if(WorldExitCanConnectTo(room,i,sourceName))return true;
        return false;
    }

    private static bool WorldQuickConnectionMarkerEligible(int roomIndex,WorldRoom room,int exitIndex)
    {
        if(worldQuickConnectionMode==WorldQuickConnectionMode.None||room==null||exitIndex<0||exitIndex>=WorldExitCount(room))return false;
        if(worldQuickConnectionMode==WorldQuickConnectionMode.Remove)return WorldExitIsConnected(room,exitIndex);
        if(worldQuickConnectionSourceRoom<0)return WorldExitIsFree(room,exitIndex);
        if(roomIndex==worldQuickConnectionSourceRoom)return exitIndex==worldQuickConnectionSourceExit;
        return worldQuickConnectionSourceRoom>=0&&worldQuickConnectionSourceRoom<worldRooms.Count&&WorldExitCanConnectTo(room,exitIndex,worldRooms[worldQuickConnectionSourceRoom].Name);
    }

    private static void WorldUpdateQuickConnectionMode()
    {
        var io=ImGui.GetIO();

        // Shift-connect is a two-click gesture. Once the first endpoint has been picked, keep the
        // gesture latched even after Shift is released. The old transient-modifier implementation
        // cleared worldQuickConnectionSourceRoom on the very next frame, which made Ctrl disconnect
        // work (one click) while Shift connect could never reach its second click.
        if(worldQuickConnectionMode==WorldQuickConnectionMode.Connect&&worldQuickConnectionSourceRoom>=0)
        {
            bool contextValid=worldEditMode==WorldEditMode.Layout&&!io.WantTextInput&&worldConnectionEditMode==WorldConnectionEditMode.None&&!WorldConditionalPickActive();
            if(contextValid)return;
            worldQuickConnectionMode=WorldQuickConnectionMode.None;worldQuickConnectionSourceRoom=-1;worldQuickConnectionSourceExit=-1;
            return;
        }

        WorldQuickConnectionMode next=WorldQuickConnectionMode.None;
        if(worldEditMode==WorldEditMode.Layout&&!io.WantTextInput&&worldConnectionEditMode==WorldConnectionEditMode.None&&!WorldConditionalPickActive())
        {
            if(KeybindDown(prefs.KeyWorldDisconnectModifier))next=WorldQuickConnectionMode.Remove;
            else if(KeybindDown(prefs.KeyWorldConnectModifier))next=WorldQuickConnectionMode.Connect;
        }
        if(next==worldQuickConnectionMode)return;
        worldQuickConnectionMode=next;worldQuickConnectionSourceRoom=-1;worldQuickConnectionSourceExit=-1;
        // Modifier presses must stay O(1). Geometry/shortcut metadata is primed on world load and
        // individual rooms can still resolve lazily when explicitly opened/edited. Never synchronously
        // parse every room just because Ctrl/Shift changed state.
        if(next==WorldQuickConnectionMode.Remove)worldStatus=prefs.KeyWorldDisconnectModifier+" disconnect: click an exact highlighted connected shortcut.";
        else if(next==WorldQuickConnectionMode.Connect)worldStatus=prefs.KeyWorldConnectModifier+" connect: click the first highlighted free shortcut. After that you can release it; "+prefs.KeyWorldCancel+"/RMB cancels.";
    }

    private static void WorldHandleQuickConnectionShortcutClick(int roomIndex,int exitIndex)
    {
        if(worldQuickConnectionMode==WorldQuickConnectionMode.None||roomIndex<0||roomIndex>=worldRooms.Count)return;
        WorldRoom room=worldRooms[roomIndex];
        if(!WorldQuickConnectionMarkerEligible(roomIndex,room,exitIndex))return;
        worldSelectedRoom=roomIndex;
        if(worldQuickConnectionMode==WorldQuickConnectionMode.Remove)
        {
            WorldRemoveConnectionAt(roomIndex,exitIndex);
            return;
        }
        if(worldQuickConnectionSourceRoom<0)
        {
            worldQuickConnectionSourceRoom=roomIndex;worldQuickConnectionSourceExit=exitIndex;
            worldStatus=$"Shift connect latched: {room.Name}[{exitIndex}] selected. Release Shift if you want, then click a highlighted shortcut in another room. Esc/RMB cancels.";
            Log($"WORLD QUICK CONNECT source latched {room.Name}[{exitIndex}]");
            return;
        }
        int sourceRoom=worldQuickConnectionSourceRoom,sourceExit=worldQuickConnectionSourceExit;
        if(sourceRoom<0||sourceRoom>=worldRooms.Count){worldQuickConnectionSourceRoom=-1;worldQuickConnectionSourceExit=-1;return;}
        if(roomIndex==sourceRoom)return;
        WorldConnectExits(sourceRoom,sourceExit,roomIndex,exitIndex);
        worldQuickConnectionSourceRoom=-1;worldQuickConnectionSourceExit=-1;
    }

    private static void WorldCancelConnectionEdit(string status=null)
    {
        worldConnectionEditMode=WorldConnectionEditMode.None;worldConnectionSourceRoom=-1;worldConnectionSourceExit=-1;
        if(!string.IsNullOrWhiteSpace(status))worldStatus=status;
    }

    private static void WorldEnsureConnectionShortcutMetadata(WorldRoom room)
    {
        if(room==null)return;
        WorldProbeRoomGeometryStamp(room);
        if(room.ConnectionShortcutMetadataReady)return;
        if(string.IsNullOrWhiteSpace(room.RoomTxtPath)||!File.Exists(room.RoomTxtPath))
        {
            room.GeometrySourceMissing=true;room.ConnectionShortcutMetadataReady=true;
            return;
        }
        try
        {
            ParsedGeometry pg=WorldLoadRoomGeometry(room);
            room.GeometryWidth=pg.Width;room.GeometryHeight=pg.Height;room.GeometryError=string.Empty;
            WorldRefreshExitShortcutMetadata(room,pg);WorldLogGateRelatedSlotMap(room);
        }
        catch(Exception ex){room.GeometryError=ex.Message;}
        finally{room.ConnectionShortcutMetadataReady=true;}
    }

    private static void WorldBeginRemoveConnection(int roomIndex)
    {
        if(roomIndex<0||roomIndex>=worldRooms.Count)return;
        WorldRoom room=worldRooms[roomIndex];WorldEnsureConnectionShortcutMetadata(room);
        worldSelectedRoom=roomIndex;worldConnectionSourceRoom=roomIndex;worldConnectionSourceExit=-1;worldConnectionEditMode=WorldConnectionEditMode.RemoveConnection;
        bool any=false;for(int i=0,n=WorldExitCount(room);i<n;i++)if(WorldExitIsConnected(room,i)){any=true;break;}
        worldStatus=any?$"Remove connection: click a highlighted shortcut in {room.Name}. Esc cancels.":$"Remove connection: {room.Name} has no connected RoomExit shortcut to remove. Esc cancels.";
    }

    private static void WorldBeginConnect(int roomIndex)
    {
        if(roomIndex<0||roomIndex>=worldRooms.Count)return;
        WorldRoom room=worldRooms[roomIndex];WorldEnsureConnectionShortcutMetadata(room);
        worldSelectedRoom=roomIndex;worldConnectionSourceRoom=roomIndex;worldConnectionSourceExit=-1;worldConnectionEditMode=WorldConnectionEditMode.PickSourceShortcut;
        bool any=false;for(int i=0,n=WorldExitCount(room);i<n;i++)if(WorldExitIsFree(room,i)){any=true;break;}
        worldStatus=any?$"Connect to: choose a free shortcut in {room.Name}. Esc cancels.":$"Connect to: {room.Name} has no free RoomExit shortcut. Esc cancels.";
    }

    private static int WorldFindReciprocalExit(WorldRoom source,int sourceExit,WorldRoom target)
    {
        if(source==null||target==null||sourceExit<0)return -1;
        // Assembly-CSharp AbstractRoom.ExitIndex(int) is Array.IndexOf(connections,targetRoom): the
        // destination ALWAYS resolves to the first matching room entry. Mirror that exact rule here
        // instead of pairing duplicate A->B links by ordinal, otherwise the editor can show one
        // entrance while Rain World actually spits the player out of another.
        string[] visual=WorldVisualConnections(target);
        for(int i=0;i<visual.Length;i++)
            if((visual[i]??string.Empty).Trim().Equals(source.Name,StringComparison.OrdinalIgnoreCase))return i;
        return -1;
    }

    private static void WorldRemoveConnectionAt(int roomIndex,int exitIndex)
    {
        if(roomIndex<0||roomIndex>=worldRooms.Count)return;WorldRoom a=worldRooms[roomIndex];if(!WorldExitIsConnected(a,exitIndex))return;
        string dest=WorldConnectionAt(a,exitIndex);
        WorldPushUndo($"Remove connection {a.Name}[{exitIndex}] -> {dest}");
        WorldEnsureConnectionSlot(a,exitIndex);a.Connections[exitIndex]="DISCONNECTED";
        string reciprocal="";
        if(worldRoomByName.TryGetValue(dest,out var b))
        {
            int bi=WorldFindReciprocalExit(a,exitIndex,b);
            if(bi>=0){WorldEnsureConnectionSlot(b,bi);b.Connections[bi]="DISCONNECTED";reciprocal=$" + {b.Name}[{bi}]";}
        }
        worldDirtyConnections=true;worldDirtyMap=true;worldDirtyConnectionRooms.Add(a.Name);if(worldRoomByName.TryGetValue(dest,out var dirtyOther))worldDirtyConnectionRooms.Add(dirtyOther.Name);WorldMapRefreshConnectionsFromTopology();WorldCancelConnectionEdit(currentProject!=null?$"Removed {a.Name}[{exitIndex}] -> {dest}{reciprocal}. Project autosaves after release.":$"Removed {a.Name}[{exitIndex}] -> {dest}{reciprocal}. Save World to write world_{worldRegion}.txt.");
    }

    private static void WorldConnectExits(int sourceRoomIndex,int sourceExit,int targetRoomIndex,int targetExit)
    {
        if(sourceRoomIndex<0||sourceRoomIndex>=worldRooms.Count||targetRoomIndex<0||targetRoomIndex>=worldRooms.Count)return;
        if(sourceRoomIndex==targetRoomIndex)return;
        WorldRoom a=worldRooms[sourceRoomIndex],b=worldRooms[targetRoomIndex];
        string oldA=WorldConnectionAt(a,sourceExit),oldB=WorldConnectionAt(b,targetExit);
        // Manual connection editing is intentionally global. Shortcut metadata is used to place the
        // marker, never to veto an authored pair: metadata can be missing/stale while world.txt is
        // still perfectly valid. Also allow a one-sided A->B/B->A remnant to be repaired in place.
        if(!WorldExitCanConnectTo(a,sourceExit,b.Name)||!WorldExitCanConnectTo(b,targetExit,a.Name))return;
        WorldPushUndo($"Connect {a.Name}[{sourceExit}] <-> {b.Name}[{targetExit}]");

        // Rain World cannot address a specific destination exit when the same two rooms are listed
        // more than once: AbstractRoom.ExitIndex() returns the FIRST B->A entry. Exact entrance
        // picking therefore requires one reciprocal pair per room pair. Reconnecting A<->B moves
        // that pair to the explicitly selected exits instead of leaving a stale earlier match that
        // would win in-game.
        int clearedA=0,clearedB=0;
        for(int i=0;i<a.Connections.Count;i++)
        {
            if(i==sourceExit)continue;
            if((a.Connections[i]??string.Empty).Trim().Equals(b.Name,StringComparison.OrdinalIgnoreCase)){a.Connections[i]="DISCONNECTED";clearedA++;}
        }
        for(int i=0;i<b.Connections.Count;i++)
        {
            if(i==targetExit)continue;
            if((b.Connections[i]??string.Empty).Trim().Equals(a.Name,StringComparison.OrdinalIgnoreCase)){b.Connections[i]="DISCONNECTED";clearedB++;}
        }

        WorldEnsureConnectionSlot(a,sourceExit);WorldEnsureConnectionSlot(b,targetExit);a.Connections[sourceExit]=b.Name;b.Connections[targetExit]=a.Name;
        Vector2 aShortcut=WorldExitShortcutTile(a,sourceExit),bShortcut=WorldExitShortcutTile(b,targetExit);
        Log($"WORLD CONNECT exact pair {a.Name}[{sourceExit}] {oldA} -> {b.Name}; {b.Name}[{targetExit}] {oldB} -> {a.Name}; shortcutA={aShortcut} shortcutB={bShortcut} duplicatesCleared={clearedA+clearedB}");
        worldDirtyConnections=true;worldDirtyMap=true;worldDirtyConnectionRooms.Add(a.Name);worldDirtyConnectionRooms.Add(b.Name);WorldMapRefreshConnectionsFromTopology();
        string moved=(clearedA+clearedB)>0?$" Replaced {clearedA+clearedB} older duplicate room-pair slot(s) so Rain World's first-match ExitIndex uses this exact entrance.":string.Empty;
        WorldCancelConnectionEdit(currentProject!=null?$"Connected {a.Name}[{sourceExit}] <-> {b.Name}[{targetExit}].{moved} Project autosaves after release.":$"Connected {a.Name}[{sourceExit}] <-> {b.Name}[{targetExit}].{moved} Save World to write world_{worldRegion}.txt.");
    }

    private static string WorldRoomCrsConditionBody(string sourcePrefix)
    {
        string p=(sourcePrefix??string.Empty).Trim();int open=p.IndexOf('{');if(open<0)return string.Empty;
        int close=p.IndexOf('}',open+1);return close>open?p.Substring(open+1,close-open-1).Trim():string.Empty;
    }

    private static string WorldRoomPrefixWithCrsCondition(string sourcePrefix,string body)
    {
        string p=(sourcePrefix??string.Empty).Trim();int open=p.IndexOf('{');
        if(open>=0)
        {
            int close=p.IndexOf('}',open+1);
            if(close>open)p=(p[..open]+p[(close+1)..]).Trim();
        }
        string clause=(body??string.Empty).Trim();
        return p+(clause.Length>0?"{"+clause+"}":string.Empty);
    }

    private static WorldCrsConditionDraftToken WorldParseCrsConditionToken(string raw)
    {
        string token=(raw??string.Empty).Trim();bool inverted=token.Contains('!');token=token.Replace("!",string.Empty).Trim();
        var d=new WorldCrsConditionDraftToken{Inverted=inverted};
        if(token.Equals("MSC",StringComparison.Ordinal))d.Kind=WorldCrsConditionKind.MSC;
        else if(token.StartsWith("#",StringComparison.Ordinal)){d.Kind=WorldCrsConditionKind.ModId;d.Value=token[1..].Trim();}
        else if(token.Length==2){d.Kind=WorldCrsConditionKind.Region;d.Value=token;}
        else{d.Kind=WorldCrsConditionKind.Raw;d.Value=token;}
        return d;
    }

    private static string WorldSerializeCrsConditionToken(WorldCrsConditionDraftToken d)
    {
        if(d==null)return string.Empty;string core=d.Kind switch
        {
            WorldCrsConditionKind.MSC=>"MSC",
            WorldCrsConditionKind.Region=>(d.Value??string.Empty).Trim().ToUpperInvariant(),
            WorldCrsConditionKind.ModId=>"#"+(d.Value??string.Empty).Trim().TrimStart('#'),
            _=>(d.Value??string.Empty).Trim().Trim('{','}')
        };
        if(core.Length==0)return string.Empty;
        // Match CRS' documented spelling for negated mod IDs ({#!mod.id}); the runtime accepts
        // ! anywhere, but writing the canonical form keeps authored world.txt files familiar.
        if(d.Inverted&&d.Kind==WorldCrsConditionKind.ModId)return "#!"+core.TrimStart('#');
        return d.Inverted?"!"+core:core;
    }

    private static void WorldOpenRoomConditionalEditor(int roomIndex)
    {
        if(roomIndex<0||roomIndex>=worldRooms.Count)return;worldConditionalRoomIndex=roomIndex;worldConditionalDraft.Clear();
        string body=WorldRoomCrsConditionBody(worldRooms[roomIndex].WorldSourcePrefix);
        foreach(string raw in body.Split(',')){if(string.IsNullOrWhiteSpace(raw))continue;worldConditionalDraft.Add(WorldParseCrsConditionToken(raw));}
        worldConditionalPopupPending=true;
    }

    private static void WorldApplyRoomConditionalEditor(bool clear=false)
    {
        if(worldConditionalRoomIndex<0||worldConditionalRoomIndex>=worldRooms.Count)return;WorldRoom room=worldRooms[worldConditionalRoomIndex];
        string body=clear?string.Empty:string.Join(",",worldConditionalDraft.Select(WorldSerializeCrsConditionToken).Where(x=>!string.IsNullOrWhiteSpace(x)));
        string next=WorldRoomPrefixWithCrsCondition(room.WorldSourcePrefix,body);if(next.Equals(room.WorldSourcePrefix,StringComparison.Ordinal))return;
        WorldPushUndo($"Conditional {room.Name}");room.WorldSourcePrefix=next;worldDirtyConnections=true;worldDirtyConnectionRooms.Add(room.Name);
        worldStatus=currentProject!=null
            ? (body.Length==0?$"{room.Name}: CRS conditional cleared. Project autosaves after the action.":$"{room.Name}: CRS conditional {{{body}}}. Project autosaves after the action.")
            : (body.Length==0?$"{room.Name}: CRS conditional cleared. Save World to update world_{worldRegion}.txt.":$"{room.Name}: CRS conditional {{{body}}}. Save World to update world_{worldRegion}.txt.");
    }

    private static void WorldDrawRoomConditionalPopup()
    {
        if(worldConditionalPopupPending){ImGui.OpenPopup("Conditional##world_room_conditional");worldConditionalPopupPending=false;}
        if(!RexImGui.BeginPopup("Conditional##world_room_conditional"))return;
        if(worldConditionalRoomIndex<0||worldConditionalRoomIndex>=worldRooms.Count){ImGui.TextDisabled("Room no longer available.");ImGui.EndPopup();return;}
        WorldRoom room=worldRooms[worldConditionalRoomIndex];ImGui.TextUnformatted("Conditional");ImGui.SameLine();ImGui.TextDisabled(room.Name);RexImGui.Separator();
        ImGui.TextWrapped("Custom Regions Support line conditions. Every token must pass (AND). 'Not' inverts that token.");
        if(worldConditionalDraft.Count==0)ImGui.TextDisabled("No condition: this ROOMS line is always included.");
        string[] kindNames={"MSC","Region","Mod ID","Raw"};
        for(int i=0;i<worldConditionalDraft.Count;i++)
        {
            var token=worldConditionalDraft[i];ImGui.PushID(i);int kind=(int)token.Kind;ImGui.SetNextItemWidth(92f);
            if(RexImGui.BeginCombo("##kind",kindNames[Math.Clamp(kind,0,kindNames.Length-1)]))
            {
                for(int k=0;k<kindNames.Length;k++)if(RexImGui.Selectable(kindNames[k],kind==k)){kind=k;token.Kind=(WorldCrsConditionKind)k;if(token.Kind==WorldCrsConditionKind.MSC)token.Value=string.Empty;}
                ImGui.EndCombo();
            }
            ImGui.SameLine();bool inv=token.Inverted;if(RexImGui.Checkbox("Not",ref inv))token.Inverted=inv;
            if(token.Kind!=WorldCrsConditionKind.MSC)
            {
                ImGui.SameLine();ImGui.SetNextItemWidth(190f);string value=token.Value??string.Empty;string hint=token.Kind==WorldCrsConditionKind.Region?"AR":token.Kind==WorldCrsConditionKind.ModId?"mod.id":"custom token";
                if(RexImGui.InputTextWithHint("##value",hint,ref value,192))token.Value=value;
            }
            ImGui.SameLine();if(RexImGui.SmallButton("X")){worldConditionalDraft.RemoveAt(i);ImGui.PopID();i--;continue;}ImGui.PopID();
        }
        if(RexImGui.Button("+ Condition"))worldConditionalDraft.Add(new WorldCrsConditionDraftToken());
        string preview=string.Join(",",worldConditionalDraft.Select(WorldSerializeCrsConditionToken).Where(x=>!string.IsNullOrWhiteSpace(x)));
        ImGui.Spacing();ImGui.TextDisabled("world.txt prefix preview");ImGui.TextWrapped((preview.Length>0?WorldRoomPrefixWithCrsCondition(room.WorldSourcePrefix,preview):WorldRoomPrefixWithCrsCondition(room.WorldSourcePrefix,string.Empty))+room.Name+" : ...");
        RexImGui.Separator();if(RexImGui.Button("Apply")){WorldApplyRoomConditionalEditor();ImGui.CloseCurrentPopup();}
        ImGui.SameLine();if(RexImGui.Button("Clear")){WorldApplyRoomConditionalEditor(true);ImGui.CloseCurrentPopup();}
        ImGui.SameLine();if(RexImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private static string WorldSerializeRoomRow(WorldRoom room)
    {
        if(room==null)return string.Empty;
        string row=(room.WorldSourcePrefix??string.Empty)+room.Name+" : "+string.Join(", ",room.Connections);
        if(!string.IsNullOrWhiteSpace(room.Flags))row+=" : "+room.Flags.Trim();
        return row;
    }

    private static bool WorldSaveConnections()
    {
        // Normalize against the CURRENT world first, then keep the older counterpart proof as an
        // extra diagnostic/safety net. The current-world rule is authoritative and does not depend
        // on the other region being imported or discoverable.
        foreach(var gate in worldRooms)if(WorldIsGate(gate))
        {
            string beforeFlags=gate.Flags??string.Empty;WorldEnsureGateFlag(gate);
            if(!string.Equals(beforeFlags,gate.Flags,StringComparison.Ordinal)){WorldSyncActiveAuthoredVariantFromRoom(gate);worldDirtyConnections=true;worldDirtyConnectionRooms.Add(gate.Name);}
            WorldGateRepairNonLocalConnections(gate,true);
            WorldGateRepairLeakedCounterpartConnections(gate,true);
        }
        if(!worldDirtyConnections&&worldDeletedRooms.Count==0)return true;
        string savePath=ProjectWorldSavePathOrCurrent();
        if(string.IsNullOrWhiteSpace(savePath)||!File.Exists(savePath)){worldStatus="World connection save failed: project world file not found.";return false;}
        try
        {
            var lines=File.ReadAllLines(savePath).ToList();bool inRooms=false;int changed=0;
            var pending=new HashSet<string>(worldDirtyConnectionRooms.Where(x=>!worldDeletedRooms.Contains(x)),StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<lines.Count&&pending.Count>0;i++)
            {
                string raw=lines[i];int comment=raw.IndexOf("//",StringComparison.Ordinal);string body=comment>=0?raw[..comment]:raw;string tail=comment>=0?raw[comment..]:string.Empty;
                string marker=body.Trim().Replace(" ","").Replace("\t","").ToUpperInvariant();
                if(marker=="ROOMS"){inRooms=true;continue;}if(marker=="ENDROOMS"||marker=="ENDROOM"){inRooms=false;continue;}if(!inRooms)continue;
                string bodyNoLead=body.TrimStart();string leading=body[..(body.Length-bodyNoLead.Length)];string core=bodyNoLead;WorldTakePreprocessorPrefix(ref core,out _);
                int c1=core.IndexOf(':');if(c1<=0)continue;string roomName=core[..c1].Trim();if(!pending.Contains(roomName)||!worldRoomByName.TryGetValue(roomName,out var room))continue;
                // SourceLineIndex is an identity hint for duplicate conditional variants. It is safe
                // to honor it before deletions because rows are removed only after all updates.
                if(room.WorldSourceLineIndex>=0&&room.WorldSourceLineIndex!=i)continue;
                int c2=core.IndexOf(':',c1+1);int midEnd=c2>=0?c2:core.Length;string middle=core[(c1+1)..midEnd];
                int lead=0;while(lead<middle.Length&&char.IsWhiteSpace(middle[lead]))lead++;int mend=middle.Length;while(mend>lead&&char.IsWhiteSpace(middle[mend-1]))mend--;
                string replacement=string.Join(", ",room.Connections);
                string flagSuffix=string.IsNullOrWhiteSpace(room.Flags)?string.Empty:" : "+room.Flags.Trim();
                string rebuiltCore=core[..(c1+1)]+middle[..lead]+replacement+middle[mend..]+flagSuffix;
                string rebuilt=leading+(room.WorldSourcePrefix??string.Empty)+rebuiltCore+tail;
                if(!rebuilt.Equals(raw,StringComparison.Ordinal)){lines[i]=rebuilt;changed++;}pending.Remove(roomName);
            }

            var additions=pending.Where(name=>worldRoomByName.TryGetValue(name,out var r)&&r.WorldSourceLineIndex<0).ToList();
            if(additions.Count>0)
            {
                int roomsStart=-1,roomsEnd=-1;
                for(int i=0;i<lines.Count;i++)
                {
                    string marker=lines[i];int ci=marker.IndexOf("//",StringComparison.Ordinal);if(ci>=0)marker=marker[..ci];marker=marker.Trim().Replace(" ","").Replace("\t","").ToUpperInvariant();
                    if(roomsStart<0&&marker=="ROOMS"){roomsStart=i;continue;}
                    if(roomsStart>=0&&(marker=="ENDROOMS"||marker=="ENDROOM")){roomsEnd=i;break;}
                }
                if(roomsStart<0)
                {
                    int creatureAt=lines.FindIndex(x=>WorldExportMarker(x)=="CREATURES");int at=creatureAt>=0?creatureAt:lines.Count;
                    var block=new List<string>{"ROOMS","END ROOMS",string.Empty};lines.InsertRange(at,block);roomsStart=at;roomsEnd=at+1;
                }
                else if(roomsEnd<0){roomsEnd=roomsStart+1;lines.Insert(roomsEnd,"END ROOMS");}
                int insertAt=roomsEnd;
                foreach(string name in additions)
                {
                    if(!worldRoomByName.TryGetValue(name,out var room))continue;
                    lines.Insert(insertAt,WorldSerializeRoomRow(room));room.WorldSourceLineIndex=insertAt;insertAt++;changed++;pending.Remove(name);
                }
            }

            if(worldDeletedRooms.Count>0)
            {
                bool rooms=false,creatures=false;
                for(int i=lines.Count-1;i>=0;i--)
                {
                    string raw=lines[i],code=raw;int ci=code.IndexOf("//",StringComparison.Ordinal);if(ci>=0)code=code[..ci];code=code.Trim();
                    string marker=code.Replace(" ","").Replace("\t","").ToUpperInvariant();
                    if(marker=="ENDROOMS"||marker=="ENDROOM"){rooms=true;continue;}
                    if(marker=="ROOMS"){rooms=false;continue;}
                    if(marker=="ENDCREATURES"){creatures=true;continue;}
                    if(marker=="CREATURES"){creatures=false;continue;}
                    if(code.Length==0)continue;
                    string stripped=code;WorldTakePreprocessorPrefix(ref stripped,out _);
                    string roomName=string.Empty;
                    if(rooms)
                    {
                        int colon=stripped.IndexOf(':');if(colon>0)roomName=stripped[..colon].Trim();
                    }
                    else if(creatures)
                    {
                        if(stripped.StartsWith("LINEAGE",StringComparison.OrdinalIgnoreCase))
                        {
                            string[] f=stripped.Split(new[]{" : "},StringSplitOptions.None);if(f.Length<2)f=stripped.Split(':');if(f.Length>=2)roomName=f[1].Trim();
                        }
                        else
                        {
                            int sep=stripped.IndexOf(" : ",StringComparison.Ordinal);if(sep<0)sep=stripped.IndexOf(':');if(sep>0)roomName=stripped[..sep].Trim();
                        }
                    }
                    if(roomName.Length>0&&worldDeletedRooms.Contains(roomName)){lines.RemoveAt(i);changed++;}
                }
            }

            File.WriteAllLines(savePath,lines,new UTF8Encoding(false));
            if(currentProject!=null)ProjectSyncExistingRegionWorldPatch(currentProject,savePath);
            // Rebuild authored variant identities from the just-saved world so duplicate timeline
            // rows keep their exact source line and active connection set without reloading layout/map state.
            WorldRefreshAuthoredVariantsFromSavedWorld(savePath);
            worldDirtyConnectionRooms.Clear();foreach(string name in pending)worldDirtyConnectionRooms.Add(name);worldDirtyConnections=pending.Count>0;
            if(pending.Count>0){worldStatus=$"World connection save incomplete: {pending.Count} room row(s) were not found in {Path.GetFileName(savePath)}.";return false;}
            worldDeletedRooms.Clear();worldStatus=$"Saved {changed} world room change(s) to {Path.GetFileName(savePath)}.";Log($"WORLD room rows saved file={savePath} changedRows={changed}");WorldUndoRefreshBaselineAfterSave();return true;
        }
        catch(Exception ex){worldStatus="World connection save failed: "+ex.Message;Log("WORLD connection save failed: "+ex);return false;}
    }

    private static bool WorldRoomMatchesFilter(WorldRoom r)
    {
        if(r==null)return false;
        if(r.MatchesFilterFrame==worldUiFrameSerial)return r.MatchesFilterFrameCache;
        bool value=WorldRoomVisibleForVisualTimeline(r)&&(string.IsNullOrWhiteSpace(worldSearch)||r.Name.Contains(worldSearch,StringComparison.OrdinalIgnoreCase)||r.Flags.Contains(worldSearch,StringComparison.OrdinalIgnoreCase));
        r.MatchesFilterFrame=worldUiFrameSerial;r.MatchesFilterFrameCache=value;return value;
    }

    private enum WorldViewportProfile { LayoutCreatures, MapSimple, MapRendered, RenderedRooms }

    private static WorldViewportProfile WorldActiveViewportProfile()
    {
        if(worldEditMode==WorldEditMode.Map)return worldMapRenderedPreview?WorldViewportProfile.MapRendered:WorldViewportProfile.MapSimple;
        return worldPreviewMode==WorldRoomPreviewMode.Rendered?WorldViewportProfile.RenderedRooms:WorldViewportProfile.LayoutCreatures;
    }

    private static void WorldStoreViewportProfile(WorldViewportProfile profile)
    {
        if(!WorldFinite(worldPan)||!WorldFinite(worldZoom)||worldZoom<=0f)return;
        switch(profile)
        {
            case WorldViewportProfile.MapSimple: worldMapPan=worldPan;worldMapZoom=worldZoom;break;
            case WorldViewportProfile.MapRendered: worldMapRenderedViewPan=worldPan;worldMapRenderedViewZoom=worldZoom;worldMapRenderedViewViewportInitialized=true;break;
            case WorldViewportProfile.RenderedRooms: worldRenderedPan=worldPan;worldRenderedZoom=worldZoom;break;
            default: worldLayoutPan=worldPan;worldLayoutZoom=worldZoom;break;
        }
    }

    private static void WorldStoreActiveViewportProfile()=>WorldStoreViewportProfile(WorldActiveViewportProfile());

    private static void WorldRestoreActiveViewportProfile()
    {
        switch(WorldActiveViewportProfile())
        {
            case WorldViewportProfile.MapSimple: worldPan=worldMapPan;worldZoom=worldMapZoom;break;
            case WorldViewportProfile.MapRendered: worldPan=worldMapRenderedViewPan;worldZoom=worldMapRenderedViewZoom;break;
            case WorldViewportProfile.RenderedRooms: worldPan=worldRenderedPan;worldZoom=worldRenderedZoom;break;
            default: worldPan=worldLayoutPan;worldZoom=worldLayoutZoom;break;
        }
        if(!WorldFinite(worldPan))worldPan=Vector2.Zero;
        if(!WorldFinite(worldZoom)||worldZoom<=0f)worldZoom=.9f;
    }

    private static readonly string[] WorldRoomAssignableTags={"SHELTER","PERF_HEAVY","ARENA","NOTRACKERS","ANCIENTSHELTER","SCAVOUTPOST","SCAVTRADER"};
    private static readonly string[] WorldRoomStructuralFlags={"GATE","SHELTER","SWARMROOM"};

    private static List<string> WorldRoomFlagTokens(WorldRoom room)
        =>(room?.Flags??string.Empty).Split(':',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Where(x=>x.Length>0).ToList();

    private static bool WorldRoomHasFlagToken(WorldRoom room,string token)
        =>WorldRoomFlagTokens(room).Any(x=>x.Equals(token,StringComparison.OrdinalIgnoreCase));

    private static bool WorldRoomHasNonTagFlag(WorldRoom room)
        // SHELTER is structurally special to WorldLoader, but the World Editor intentionally exposes it
        // as a normal toggle in the Tags menu. Gate/swarm identity still blocks generic tag editing.
        =>WorldRoomFlagTokens(room).Any(x=>
            x.Equals("GATE",StringComparison.OrdinalIgnoreCase)||
            x.Equals("SWARMROOM",StringComparison.OrdinalIgnoreCase));

    private static List<string> WorldRoomCustomTags(WorldRoom room)
        =>WorldRoomFlagTokens(room).Where(x=>
            !WorldRoomStructuralFlags.Any(flag=>flag.Equals(x,StringComparison.OrdinalIgnoreCase))&&
            !WorldRoomAssignableTags.Any(tag=>tag.Equals(x,StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static void WorldToggleRoomTag(WorldRoom room,string tag)
    {
        if(room==null||string.IsNullOrWhiteSpace(tag)||WorldRoomHasNonTagFlag(room))return;
        var flags=WorldRoomFlagTokens(room);
        int existing=flags.FindIndex(x=>x.Equals(tag,StringComparison.OrdinalIgnoreCase));
        bool removing=existing>=0;
        WorldPushUndo($"{(removing?"Remove":"Add")} tag {room.Name}: {tag}");
        if(removing)flags.RemoveAt(existing);else flags.Add(tag);
        room.Flags=string.Join(" : ",flags);
        WorldSyncActiveAuthoredVariantFromRoom(room);
        worldDirtyConnections=true;worldDirtyConnectionRooms.Add(room.Name);
        worldStatus=$"{room.Name}: {(removing?"removed":"added")} tag {tag}.";
    }

    private static void WorldFit(Vector2 canvasSize)
    {
        if(worldEditMode==WorldEditMode.Map){WorldMapFit(canvasSize);WorldStoreActiveViewportProfile();return;}
        var visible=worldRooms.Where(WorldRoomMatchesFilter).ToList();
        if(visible.Count==0&&worldEditMode!=WorldEditMode.Creatures)return;
        float minX=visible.Count>0?visible.Min(r=>WorldRoomVisualPos(r).X):worldOffscreenCreatureNodeEditorPos.X;
        float maxX=visible.Count>0?visible.Max(r=>WorldRoomVisualPos(r).X+WorldRoomVisualSize(r).X):worldOffscreenCreatureNodeEditorPos.X+100f;
        float minY=visible.Count>0?visible.Min(r=>WorldRoomVisualPos(r).Y):worldOffscreenCreatureNodeEditorPos.Y;
        float maxY=visible.Count>0?visible.Max(r=>WorldRoomVisualPos(r).Y+WorldRoomVisualSize(r).Y):worldOffscreenCreatureNodeEditorPos.Y+10f;
        if(worldEditMode==WorldEditMode.Creatures)
        {
            minX=Math.Min(minX,worldOffscreenCreatureNodeEditorPos.X-20f);maxX=Math.Max(maxX,worldOffscreenCreatureNodeEditorPos.X+120f);
            minY=Math.Min(minY,worldOffscreenCreatureNodeEditorPos.Y-35f);maxY=Math.Max(maxY,worldOffscreenCreatureNodeEditorPos.Y+30f);
        }
        if(!WorldFinite(minX)||!WorldFinite(maxX)||!WorldFinite(minY)||!WorldFinite(maxY)){WorldSanitizeRoomEditorPositions();return;}
        float bw=Math.Max(100,maxX-minX),bh=Math.Max(100,maxY-minY);
        if(!WorldFinite(bw)||!WorldFinite(bh)||bw<=0f||bh<=0f)return;
        float fitZoom=Math.Min((canvasSize.X-80)/bw,(canvasSize.Y-80)/bh);
        if(!WorldFinite(fitZoom))fitZoom=.16f;
        worldZoom=Math.Clamp(fitZoom,.16f,1.35f);
        worldPan=new Vector2((canvasSize.X-bw*worldZoom)*.5f-minX*worldZoom,(canvasSize.Y-bh*worldZoom)*.5f-minY*worldZoom);
        if(!WorldFinite(worldPan))worldPan=Vector2.Zero;
        WorldStoreActiveViewportProfile();
    }

    private static uint WorldFlagBorder(WorldRoom r)
    {
        if(r.Flags.Contains("GATE",StringComparison.OrdinalIgnoreCase))return 0xFF7CA7D8;
        if(r.Flags.Contains("SHELTER",StringComparison.OrdinalIgnoreCase))return 0xFF72B995;
        if(r.Flags.Contains("SWARM",StringComparison.OrdinalIgnoreCase))return 0xFFC6A56F;
        return 0xFF565B69;
    }

    private static void DrawWorldGrid(ImDrawListPtr dl,Vector2 min,Vector2 max)
    {
        float step=80f*worldZoom;if(step<18f)return;
        float ox=((worldPan.X%step)+step)%step,oy=((worldPan.Y%step)+step)%step;
        uint col=0x1CFFFFFF;
        for(float x=min.X+ox;x<max.X;x+=step)dl.AddLine(new Vector2(x,min.Y),new Vector2(x,max.Y),col,1);
        for(float y=min.Y+oy;y<max.Y;y+=step)dl.AddLine(new Vector2(min.X,y),new Vector2(max.X,y),col,1);
    }

    private static Vector2 WorldRoomCenter(WorldRoom r)=>WorldRoomVisualPos(r)+WorldRoomVisualSize(r)*.5f;

    private static Vector2 WorldExitPoint(WorldRoom r,int connectionIndex,Vector2 toward)
    {
        Vector2 sz=WorldRoomVisualSize(r);
        if(r!=null&&connectionIndex>=0&&connectionIndex<r.ExitNodeTiles.Count&&r.GeometryWidth>0&&r.GeometryHeight>0)
            return WorldExitShortcutPoint(r,connectionIndex);
        // Broken/unresolved room node: match Map Tab semantics by targeting the room body instead of
        // inventing an exit. Use the nearest rectangle edge so the connection stays visually compact.
        Vector2 c=WorldRoomCenter(r),d=toward-c;if(d.LengthSquared()<.0001f)return c;
        float hx=sz.X*.5f,hy=sz.Y*.5f,tx=MathF.Abs(d.X)>1e-5f?hx/MathF.Abs(d.X):float.MaxValue,ty=MathF.Abs(d.Y)>1e-5f?hy/MathF.Abs(d.Y):float.MaxValue,t=Math.Min(tx,ty);
        return c+d*t;
    }

    private static void DrawWorldConnectionLines(ImDrawListPtr dl,Vector2 canvasMin)
    {
        if(!worldShowConnections)return;
        var done=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var a in worldRooms)
        {
            if(!WorldRoomMatchesFilter(a))continue;
            string[] effective=WorldVisualConnections(a);
            for(int ai=0;ai<effective.Length;ai++)
            {
                string c=(effective[ai]??string.Empty).Trim();
                if(c.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||c.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase)||c.Length==0)continue;
                if(!worldRoomByName.TryGetValue(c,out var b)||!WorldRoomMatchesFilter(b))continue;
                int bi=WorldFindVisualReciprocalExit(a,ai,b);
                bool reciprocal=bi>=0;
                // Runtime-view topology uses the post-CONDITIONAL-LINK connection list. Rain World's
                // AbstractRoom.ExitIndex still resolves duplicate destinations to the first matching
                // destination exit, so keep the same first-match endpoint rule here.
                string epA=a.Name+"#"+ai.ToString(CultureInfo.InvariantCulture);
                string epB=b.Name+"#"+(reciprocal?bi.ToString(CultureInfo.InvariantCulture):"CENTER");
                string k=string.Compare(epA,epB,StringComparison.OrdinalIgnoreCase)<0?epA+"|"+epB:epB+"|"+epA;
                if(!done.Add(k))continue;
                float layerOpacity=worldEditMode==WorldEditMode.Layout?Math.Min(WorldLayoutRoomOpacity(a),WorldLayoutRoomOpacity(b)):1f;
                Vector2 aWorld=WorldExitPoint(a,ai,WorldRoomCenter(b));
                Vector2 bWorld=reciprocal?WorldExitPoint(b,bi,WorldRoomCenter(a)):WorldRoomCenter(b);
                if(!WorldFinite(aWorld)||!WorldFinite(bWorld)||!WorldFinite(worldPan)||!WorldFinite(worldZoom)||worldZoom<=0f)continue;
                Vector2 ac=canvasMin+worldPan+aWorld*worldZoom,bc=canvasMin+worldPan+bWorld*worldZoom;
                if(!WorldFinite(ac)||!WorldFinite(bc))continue;
                uint col=WorldLayoutColorAlpha(reciprocal?0xAA7697B5u:0xCC6F8FC8u,layerOpacity);float th=reciprocal?1.8f:1.25f;
                dl.AddLine(ac,bc,col,th);
                float rr=Math.Clamp(2.2f*worldZoom,1.25f,3.2f);dl.AddCircleFilled(ac,rr,col);if(reciprocal)dl.AddCircleFilled(bc,rr,col);
            }
        }
    }

    private static bool WorldConnectionMarkerEligible(int roomIndex,WorldRoom room,int exitIndex)
    {
        // Do not gate interaction on ExitShortcutTiles. A valid RoomExit node is enough to
        // enter connection-edit mode; WorldExitShortcutPoint prefers the real ShortcutEntrance
        // and falls back to the RoomExit tile only when source metadata cannot resolve it.
        if(room==null||exitIndex<0||exitIndex>=WorldExitCount(room))return false;
        return worldConnectionEditMode switch
        {
            WorldConnectionEditMode.RemoveConnection => roomIndex==worldConnectionSourceRoom&&WorldExitIsConnected(room,exitIndex),
            WorldConnectionEditMode.PickSourceShortcut => roomIndex==worldConnectionSourceRoom&&WorldExitIsFree(room,exitIndex),
            WorldConnectionEditMode.PickTargetShortcut => roomIndex!=worldConnectionSourceRoom&&worldConnectionSourceRoom>=0&&worldConnectionSourceRoom<worldRooms.Count&&WorldExitCanConnectTo(room,exitIndex,worldRooms[worldConnectionSourceRoom].Name),
            _=>false
        };
    }

    private static bool DrawWorldConnectionShortcutMarkers(int roomIndex,WorldRoom room,ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        bool regularMode=worldConnectionEditMode!=WorldConnectionEditMode.None;
        bool quickMode=worldQuickConnectionMode!=WorldQuickConnectionMode.None;
        bool conditionalExitMode=WorldConditionalExitPickActive();
        if(!regularMode&&!quickMode&&!conditionalExitMode)return false;
        bool anyHovered=false;
        Vector2 mouse=ImGui.GetIO().MousePos;
        bool mouseInCanvas=mouse.X>=canvasMin.X&&mouse.Y>=canvasMin.Y&&mouse.X<=canvasMax.X&&mouse.Y<=canvasMax.Y;
        for(int exitIndex=0,n=WorldExitCount(room);exitIndex<n;exitIndex++)
        {
            bool eligible=conditionalExitMode?WorldConditionalExitMarkerEligible(roomIndex,room,exitIndex):(regularMode?WorldConnectionMarkerEligible(roomIndex,room,exitIndex):WorldQuickConnectionMarkerEligible(roomIndex,room,exitIndex));
            if(!eligible)continue;
            Vector2 world=WorldExitShortcutPoint(room,exitIndex),screen=canvasMin+worldPan+world*worldZoom;
            float visualR=Math.Clamp(6.5f*worldZoom,5f,10f),hitR=Math.Max(10f,visualR+4f);
            bool removeMode=!conditionalExitMode&&(regularMode?worldConnectionEditMode==WorldConnectionEditMode.RemoveConnection:worldQuickConnectionMode==WorldQuickConnectionMode.Remove);
            bool quickSource=quickMode&&worldQuickConnectionMode==WorldQuickConnectionMode.Connect&&roomIndex==worldQuickConnectionSourceRoom&&exitIndex==worldQuickConnectionSourceExit;
            uint fill=conditionalExitMode?0xE154B7FFu:(removeMode?0xD9444AE8u:0xD94BCB83u);
            uint ring=quickSource?0xFFFFD86Bu:0xFFFFFFFFu;
            dl.AddCircleFilled(screen,visualR,fill);dl.AddCircle(screen,visualR+2f,ring,0,quickSource?3f:2f);

            // Do not create an ImGui item for every shortcut. On huge regions Ctrl/Shift could
            // instantiate hundreds/thousands of InvisibleButtons in one frame, causing a visible
            // hitch even after geometry I/O was cached. Canvas-space hit testing is equivalent here
            // and keeps modifier-mode cost proportional to a few arithmetic operations per exit.
            float dx=mouse.X-screen.X,dy=mouse.Y-screen.Y;
            bool hovered=mouseInCanvas&&dx*dx+dy*dy<=hitR*hitR;anyHovered|=hovered;
            if(hovered)
            {
                string state=WorldExitIsFree(room,exitIndex)?"free":WorldConnectionAt(room,exitIndex);
                string prefix=quickMode?(removeMode?"Ctrl disconnect":"Shift connect"):"Connection";
                if(conditionalExitMode)RexImGui.SetTooltip(WorldConditionalExitMarkerTooltip(room,exitIndex));
                else RexImGui.SetTooltip($"{prefix} | {room.Name} shortcut {exitIndex} | {state}");
                if(ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    if(conditionalExitMode)WorldHandleConditionalDestinationExitClick(roomIndex,exitIndex);
                    else if(quickMode)WorldHandleQuickConnectionShortcutClick(roomIndex,exitIndex);
                    else if(worldConnectionEditMode==WorldConnectionEditMode.RemoveConnection)WorldRemoveConnectionAt(roomIndex,exitIndex);
                    else if(worldConnectionEditMode==WorldConnectionEditMode.PickSourceShortcut)
                    {
                        worldConnectionSourceExit=exitIndex;worldConnectionEditMode=WorldConnectionEditMode.PickTargetShortcut;worldStatus=$"Connect {room.Name}[{exitIndex}]: choose any highlighted free shortcut in the map. Esc cancels.";
                    }
                    else if(worldConnectionEditMode==WorldConnectionEditMode.PickTargetShortcut)WorldConnectExits(worldConnectionSourceRoom,worldConnectionSourceExit,roomIndex,exitIndex);
                }
            }
        }
        return anyHovered;
    }

    private static void WorldOpenRenameRoom(int index)
    {
        if(index<0||index>=worldRooms.Count)return;
        worldRenameRoomIndex=index;
        worldRenameRoomName=worldRooms[index].Name??string.Empty;
        worldRenameRoomStatus=string.Empty;
        worldRenameRoomPopupPending=true;
    }

    private static string WorldValidateRoomRename(string raw,out string error)
    {
        error=string.Empty;
        string name=(raw??string.Empty).Trim();
        if(name.Length==0){error="Room name cannot be empty.";return string.Empty;}
        if(name.Length>96){error="Room name is too long.";return string.Empty;}
        if(!Regex.IsMatch(name,@"^[A-Za-z0-9_]+$")){error="Use only letters, numbers and underscore.";return string.Empty;}
        if(worldRenameRoomIndex>=0&&worldRenameRoomIndex<worldRooms.Count)
        {
            string old=worldRooms[worldRenameRoomIndex].Name??string.Empty;
            if(!old.Equals(name,StringComparison.OrdinalIgnoreCase)&&worldRoomByName.ContainsKey(name)){error="A room named "+name+" already exists.";return string.Empty;}
        }
        return name;
    }

    private static void WorldPatchWorldRoomNameEverywhere(string oldName,string newName)
    {
        string path=ProjectWorldSavePathOrCurrent();
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path)||string.IsNullOrWhiteSpace(oldName)||string.IsNullOrWhiteSpace(newName))return;
        try
        {
            string pattern=@"(?<![A-Za-z0-9_])"+Regex.Escape(oldName)+@"(?![A-Za-z0-9_])";
            string[] lines=File.ReadAllLines(path);bool changed=false;
            for(int i=0;i<lines.Length;i++)
            {
                string next=Regex.Replace(lines[i],pattern,newName,RegexOptions.IgnoreCase);
                if(!next.Equals(lines[i],StringComparison.Ordinal)){lines[i]=next;changed=true;}
            }
            if(changed){File.WriteAllLines(path,lines,new UTF8Encoding(false));if(currentProject!=null)ProjectSyncExistingRegionWorldPatch(currentProject,path);}
        }
        catch(Exception ex){Log("WORLD room rename source patch failed: "+ex);}
    }

    private static void WorldRenameRoomModel(WorldRoom room,string newName,bool? forceGateAfterRename=null)
    {
        if(room==null)return;
        string oldName=room.Name??string.Empty;
        if(oldName.Equals(newName,StringComparison.Ordinal))return;
        if(!oldName.Equals(newName,StringComparison.OrdinalIgnoreCase)&&worldRoomByName.ContainsKey(newName))throw new InvalidOperationException("A room named "+newName+" already exists in this world.");

        bool wasGate=WorldIsGate(room)||oldName.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase);
        bool isGateAfterRename=forceGateAfterRename??(wasGate||newName.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase));
        WorldPatchWorldRoomNameEverywhere(oldName,newName);
        WorldGatePatchMapName(oldName,newName);
        if(wasGate)WorldGatePatchLockName(oldName,newName);
        WorldGateRenameAssetFamily(room,oldName,newName);
        if(currentProject!=null)
        {
            string renamedSource=ProjectRenameLevelSource(oldName,newName,room.RoomTxtPath);
            if(!string.IsNullOrWhiteSpace(renamedSource))room.RoomTxtPath=renamedSource;
            ProjectPlaceRuntimeAssetFamilyForRoomKind(currentProject,newName,wasGate,isGateAfterRename);
            try
            {
                string runtimeDir=isGateAfterRename?ProjectCurrentGateFolder():currentProject.RoomFolder;
                var previewDirs=new[]{runtimeDir,Path.GetDirectoryName(room.RoomTxtPath)??string.Empty}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                room.PreviewPath=WorldFindRoomAsset(previewDirs,WorldAssetRoots(worldFilePath).ToArray(),newName,true);
            }catch{}
        }

        // Keep an already-open Level Editor document attached to the renamed room instead of
        // allowing the next Ctrl+S to recreate the old filename.
        try
        {
            if(core?.Document!=null&&!string.IsNullOrWhiteSpace(core.Document.FilePath))
            {
                string openStem=Path.GetFileNameWithoutExtension(core.Document.FilePath)??string.Empty;
                if(openStem.Equals(oldName,StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(room.RoomTxtPath))core.Document.FilePath=room.RoomTxtPath;
            }
        }catch{}

        worldRoomByName.Remove(oldName);room.Name=newName;worldRoomByName[newName]=room;
        if(isGateAfterRename)WorldEnsureGateFlag(room);else WorldRemoveGateFlag(room);
        if(currentProject!=null&&isGateAfterRename)ProjectReconcileGateIntegration(currentProject,"room-rename:"+newName);

        foreach(WorldRoom r in worldRooms)
        {
            bool hit=false;
            for(int i=0;i<r.Connections.Count;i++)if(r.Connections[i].Equals(oldName,StringComparison.OrdinalIgnoreCase)){r.Connections[i]=newName;hit=true;}
            if(hit){worldDirtyConnections=true;worldDirtyConnectionRooms.Add(r.Name);}
        }
        foreach(var e in worldConditionalLinks)
        {
            bool hit=false;
            if(e.RoomName.Equals(oldName,StringComparison.OrdinalIgnoreCase)){e.RoomName=newName;hit=true;}
            if(e.Target.Equals(oldName,StringComparison.OrdinalIgnoreCase)){e.Target=newName;hit=true;}
            if(e.Destination.Equals(oldName,StringComparison.OrdinalIgnoreCase)){e.Destination=newName;hit=true;}
            if(hit)worldDirtyConditionalLinks=true;
        }
        foreach(var s in worldExistingCreatureSpawns)if(s.Room.Equals(oldName,StringComparison.OrdinalIgnoreCase))s.Room=newName;
        foreach(var s in worldPendingCreatureAdds)if(s.Room.Equals(oldName,StringComparison.OrdinalIgnoreCase))s.Room=newName;
        foreach(var s in worldPendingCreatureRemovals)if(s.Room.Equals(oldName,StringComparison.OrdinalIgnoreCase))s.Room=newName;

        if(worldDirtyConnectionRooms.Remove(oldName))worldDirtyConnectionRooms.Add(newName);
        worldDirtyConnections=true;worldDirtyConnectionRooms.Add(newName);
        worldDeletedRooms.Remove(oldName);
        if(worldNewRoomHighlights.Remove(oldName))worldNewRoomHighlights.Add(newName);
        WorldDisposePreviewCache();WorldMapMarkPackedContentDirty();WorldMarkLayoutDirty();worldDirtyMap=true;worldDirtyMapImage=true;WorldMapRefreshConnectionsFromTopology();
        WorldCancelConnectionEdit();WorldCancelConditionalTargetPick("");
        worldStatus=$"Renamed room {oldName} -> {newName}. Connections, creatures, conditionals, map references and project room assets were updated.";
    }

    private static void WorldDrawRenameRoomPopup()
    {
        if(worldRenameRoomPopupPending){ImGui.OpenPopup("Rename Room##world_room_rename");worldRenameRoomPopupPending=false;}
        bool open=true;
        if(!RexImGui.BeginPopupModal("Rename Room##world_room_rename",ref open,ImGuiWindowFlags.AlwaysAutoResize))return;
        if(worldRenameRoomIndex<0||worldRenameRoomIndex>=worldRooms.Count)
        {
            ImGui.TextDisabled("Room no longer available.");
            if(RexImGui.Button("Close"))ImGui.CloseCurrentPopup();
            ImGui.EndPopup();return;
        }
        WorldRoom room=worldRooms[worldRenameRoomIndex];
        ImGui.TextDisabled("Current room");ImGui.SameLine();ImGui.TextUnformatted(room.Name);
        ImGui.SetNextItemWidth(360f);
        bool enter=RexImGui.InputText("New name",ref worldRenameRoomName,96,ImGuiInputTextFlags.EnterReturnsTrue);
        string candidate=WorldValidateRoomRename(worldRenameRoomName,out string error);
        if(!string.IsNullOrWhiteSpace(error))ImGui.TextColored(new Vector4(1f,.45f,.42f,1f),error);
        if(!string.IsNullOrWhiteSpace(worldRenameRoomStatus))ImGui.TextWrapped(worldRenameRoomStatus);
        RexImGui.Separator();bool canApply=error.Length==0&&!candidate.Equals(room.Name,StringComparison.Ordinal);
        if(!canApply)ImGui.BeginDisabled();
        if(RexImGui.Button("Rename",new Vector2(120,30))||enter&&canApply)
        {
            try
            {
                string oldName=room.Name;WorldPushRenameUndo($"Rename room {oldName} -> {candidate}",oldName,candidate);
                WorldRenameRoomModel(room,candidate);
                worldRenameRoomStatus=worldStatus;
                ImGui.CloseCurrentPopup();
            }
            catch(Exception ex){worldRenameRoomStatus="Rename failed: "+ex.Message;Log("WORLD room rename failed: "+ex);}
        }
        if(!canApply)ImGui.EndDisabled();
        ImGui.SameLine();if(RexImGui.Button("Cancel",new Vector2(100,30)))ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private static void WorldDeleteRoom(int index,bool hardDelete=false)
    {
        if(index<0||index>=worldRooms.Count)return;
        WorldRoom room=worldRooms[index];string name=room.Name;
        // Delete is a full room transaction: capture World + project-owned room data/files first so
        // Ctrl+Z can recreate everything even after the project autosave has already persisted it.
        WorldPushDeleteRoomUndo(name);

        worldDeletedRooms.Add(name);worldNewRoomHighlights.Remove(name);
        worldDirtyConnections=true;
        worldDirtyConnectionRooms.Remove(name);

        // Any live connection pointing at the removed room becomes DISCONNECTED. Slot count/order is
        // preserved; only the target disappears.
        foreach(var other in worldRooms)
        {
            if(ReferenceEquals(other,room))continue;bool changed=false;
            for(int i=0;i<other.Connections.Count;i++)
            {
                if(!other.Connections[i].Equals(name,StringComparison.OrdinalIgnoreCase))continue;
                other.Connections[i]="DISCONNECTED";changed=true;
            }
            if(changed)worldDirtyConnectionRooms.Add(other.Name);
        }

        int conditionalRemoved=worldConditionalLinks.RemoveAll(e=>
            e.RoomName.Equals(name,StringComparison.OrdinalIgnoreCase)||
            e.Target.Equals(name,StringComparison.OrdinalIgnoreCase)||
            e.Destination.Equals(name,StringComparison.OrdinalIgnoreCase));
        if(conditionalRemoved>0)worldDirtyConditionalLinks=true;

        // No hidden creature/lineage residue remains in memory. The pre-delete undo snapshot owns
        // the old lists and restores them verbatim on Ctrl+Z.
        var deletedLineageLines=worldExistingCreatureSpawns.Where(x=>x.Lineage&&x.Room.Equals(name,StringComparison.OrdinalIgnoreCase)).Select(x=>x.SourceLineIndex).ToHashSet();
        worldExistingCreatureSpawns.RemoveAll(x=>x.Room.Equals(name,StringComparison.OrdinalIgnoreCase));
        worldPendingCreatureAdds.RemoveAll(x=>x.Room.Equals(name,StringComparison.OrdinalIgnoreCase));
        worldPendingCreatureRemovals.RemoveAll(x=>x.Room.Equals(name,StringComparison.OrdinalIgnoreCase));
        worldPendingLineageEdits.RemoveAll(x=>deletedLineageLines.Contains(x.SourceLineIndex));
        WorldRefreshCreatureDirtyFlag();

        worldRooms.RemoveAt(index);worldRoomByName.Remove(name);
        WorldMapForgetDeletedRoom(name);
        if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
        {
            try
            {
                // Plain delete only forgets the room in the project manifest (its files stay
                // on disk; the staged row removal lands on Save World). Shift+Delete is the
                // hard delete: room files everywhere, rows in every region, project synced now.
                if(hardDelete)ProjectDeleteRoomEverywhere(currentProject,name,true);
                else{ProjectClearRoomManifestData(currentProject,name);ProjectWriteRe(currentProject);}
            }
            catch(Exception ex){Log($"PROJECT Delete Room cleanup failed {name}: {ex}");}
        }
        worldSelectedRoom=worldRooms.Count==0?-1:Math.Clamp(index,0,worldRooms.Count-1);
        WorldMarkLayoutDirty();worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPackedContentDirty();WorldMapRefreshConnectionsFromTopology();
        WorldCancelConnectionEdit();WorldCancelConditionalTargetPick("");
        worldStatus=currentProject!=null
            ? (hardDelete
                ? $"Deleted room {name} and its files everywhere. Ctrl+Z restores the complete room; Ctrl+R deletes it again."
                : $"Deleted room {name}. Shift+Delete removes its files everywhere. Ctrl+Z restores it; Ctrl+R deletes it again.")
            : $"Deleted room {name}. Ctrl+Z restores it; Ctrl+R redoes the delete. Save World removes it from the world file.";
    }

    private static void DrawWorldRoomCard(int index,WorldRoom room,ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        Vector2 visualPos=WorldRoomVisualPos(room);
        Vector2 logical=WorldRoomVisualSize(room);
        if(!WorldFinite(visualPos)||!WorldFinite(logical)||!WorldFinite(worldPan)||!WorldFinite(worldZoom)||worldZoom<=0f)return;
        Vector2 pos=canvasMin+worldPan+visualPos*worldZoom;
        Vector2 size=logical*worldZoom,end=pos+size;
        if(!WorldFinite(pos)||!WorldFinite(size)||!WorldFinite(end)||size.X<=0f||size.Y<=0f)return;
        if(end.X<canvasMin.X||end.Y<canvasMin.Y||pos.X>canvasMax.X||pos.Y>canvasMax.Y)return;
        if(worldPreviewMode==WorldRoomPreviewMode.Rendered)worldRenderedVisibleThisFrame.Add(room);
        bool selected=index==worldSelectedRoom;bool conditionalPickTarget=worldEditMode==WorldEditMode.Layout&&WorldConditionalRoomPickActive();float layoutOpacity=worldEditMode==WorldEditMode.Layout?WorldLayoutRoomOpacity(room):1f;
        bool quickConnectionEligible=WorldQuickConnectionRoomEligible(index,room);bool quickConnectionSource=worldQuickConnectionMode!=WorldQuickConnectionMode.None&&index==worldQuickConnectionSourceRoom;
        uint quickBorder=worldQuickConnectionMode==WorldQuickConnectionMode.Remove?0xFFEB5661u:0xFF55D896u;
        uint border=quickConnectionEligible?quickBorder:(conditionalPickTarget?0xFF62C99Au:WorldLayoutColorAlpha(selected?0xFF9DA4FFu:WorldFlagBorder(room),layoutOpacity));
        uint fill=quickConnectionEligible?WorldLayoutColorAlpha(worldQuickConnectionMode==WorldQuickConnectionMode.Remove?0x553D1B20u:0x55203D31u,layoutOpacity):WorldLayoutColorAlpha(selected?0x662F3444u:0x421D2129u,layoutOpacity);
        dl.AddRectFilled(pos,end,fill,2f);dl.AddRect(pos,end,border,2f,ImDrawFlags.None,quickConnectionSource?3.4f:(quickConnectionEligible?2.6f:(selected?2.2f:1f)));

        {
            // During the second post-load guard frame draw only CPU/topology card geometry. Creating
            // a new Veldrid/ImGui binding in the same transition window as project/world materialize
            // was able to terminate the process natively before the next runtime log sample.
            ImageGpu gpu=null;
            if(!worldPostLoadSafeDraw)
            {
                if(worldPreviewMode==WorldRoomPreviewMode.Geometry)
                {
                    worldGeometryVisibleThisFrame.Add(room);gpu=WorldGetGeometryPreview(room);
                }
                else
                {
                    gpu=WorldGetPreview(room,size);
                    // Rendered cards refine asynchronously. Until a Rendered texture is resident, keep the
                    // already-available Geometry card visible instead of blocking the UI or leaving a blank
                    // rectangle. This placeholder is replaced automatically by the next prepared card.
                    if(gpu==null){worldGeometryVisibleThisFrame.Add(room);gpu=WorldGetGeometryPreview(room);}
                }
            }
            if(gpu!=null)dl.AddImage(gpu.Binding,pos,end,new Vector2(0,0),new Vector2(1,1),WorldLayoutColorAlpha(0xFFFFFFFFu,layoutOpacity));
            else if(!worldPostLoadSafeDraw&&worldPreviewMode==WorldRoomPreviewMode.Geometry&&!string.IsNullOrWhiteSpace(room.GeometryError))
            {
                float fs=Math.Clamp(ImGui.GetFontSize()*worldZoom*.72f,7f,11f);
                string msg="NO GEOMETRY";
                Vector2 ts=ImGui.CalcTextSize(msg)*(fs/ImGui.GetFontSize());
                Vector2 tp=pos+(size-ts)*.5f;
                dl.AddText(ImGui.GetFont(),fs,tp,WorldLayoutColorAlpha(0xFF777F8Eu,layoutOpacity),msg);
            }
        }
        if(worldShowNames)
        {
            float fs=ImGui.GetFontSize()*Math.Clamp(worldZoom,.48f,.95f);string label=room.Name;
            Vector2 ts=ImGui.CalcTextSize(label)*(fs/ImGui.GetFontSize());Vector2 tp=new(pos.X+2f,pos.Y-Math.Max(11f,fs+1f));
            dl.AddRectFilled(tp-new Vector2(2,0),tp+new Vector2(ts.X+2,fs+2),WorldLayoutColorAlpha(0xB8171A20u,layoutOpacity),2f);
            dl.AddText(ImGui.GetFont(),fs,tp,WorldLayoutColorAlpha(0xFFF1F2F4u,layoutOpacity),label);
        }

        if(worldNewRoomHighlights.Contains(room.Name))
        {
            float highlightThickness=Math.Clamp(5.5f*worldZoom,4.5f,8f);
            Vector2 pad=new Vector2(Math.Clamp(2.5f*worldZoom,2f,4f));
            dl.AddRect(pos-pad,end+pad,ImGui.GetColorU32(new Vector4(.18f,1f,.28f,1f)),3f,ImDrawFlags.None,highlightThickness);
        }

        if(worldEditMode==WorldEditMode.Creatures)
        {
            WorldDrawCreatureDenOverlay(index,room,dl,canvasMin);
            return;
        }

        DrawWorldConnectionShortcutMarkers(index,room,dl,canvasMin,canvasMax);
        if(worldConnectionEditMode!=WorldConnectionEditMode.None||worldQuickConnectionMode!=WorldQuickConnectionMode.None||WorldConditionalExitPickActive())return;
        ImGui.SetCursorScreenPos(pos);ImGui.InvisibleButton("##worldroom_"+index,size);
        bool layerInteractive=worldEditMode!=WorldEditMode.Layout||WorldLayoutRoomInteractive(room)||WorldConditionalPickActive()||worldQuickConnectionMode!=WorldQuickConnectionMode.None;
        bool hovered=ImGui.IsItemHovered()&&layerInteractive&&!worldLayoutLayerOverlayHovered;
        if(hovered&&WorldConditionalRoomPickActive()&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)){WorldCompleteConditionalTargetPick(index);return;}
        if(!WorldConditionalPickActive()&&!worldConditionalSuppressContextThisFrame&&!worldLayoutLayerOverlayHovered&&layerInteractive&&RexImGui.BeginPopupContextItem("##worldroom_ctx_"+index))
        {
            worldSelectedRoom=index;
            WorldEnsureConnectionShortcutMetadata(room);
            if(RexImGui.BeginMenu("Connections"))
            {
                int exitCount=WorldExitCount(room);
                bool canRemoveConnection=false,canConnectTo=false;
                for(int i=0;i<exitCount&&(!canRemoveConnection||!canConnectTo);i++)
                {
                    if(!canRemoveConnection&&WorldExitIsConnected(room,i))canRemoveConnection=true;
                    if(!canConnectTo&&WorldExitIsFree(room,i))canConnectTo=true;
                }

                if(RexImGui.MenuItem("Remove connection",null,false,canRemoveConnection))WorldBeginRemoveConnection(index);
                if(RexImGui.MenuItem("Connect to",null,false,canConnectTo))WorldBeginConnect(index);
                ImGui.EndMenu();
            }
            if(RexImGui.MenuItem("Conditional"))WorldOpenConditionalLinksEditor(index);
            bool tagsBlockedByRoomFlag=WorldRoomHasNonTagFlag(room);
            if(RexImGui.BeginMenu("Tags",!tagsBlockedByRoomFlag))
            {
                foreach(string tag in WorldRoomAssignableTags)
                {
                    bool assigned=WorldRoomHasFlagToken(room,tag);
                    if(RexImGui.MenuItem(tag,null,assigned,true))WorldToggleRoomTag(room,tag);
                }
                var customTags=WorldRoomCustomTags(room);
                if(customTags.Count>0)
                {
                    ImGui.Separator();
                    foreach(string tag in customTags)
                        if(RexImGui.MenuItem(tag,null,true,true))WorldToggleRoomTag(room,tag);
                }
                ImGui.EndMenu();
            }
            bool roomIsGate=WorldIsGate(room);
            if(roomIsGate&&RexImGui.MenuItem("Gate Configuration"))WorldOpenGateConfiguration(index);
            if(WorldRoomIsSwarmRoom(room))RexImGui.MenuItem("Is a swarm room",null,true,false);
            if(currentProject!=null)
            {
                bool canOpen=ProjectCanOpenRoomSource(room)||WorldCanOpenSharedAuthoringRoom(room);
                if(RexImGui.MenuItem("Open in Level Editor",null,false,canOpen))
                {
                    if(ProjectCanOpenRoomSource(room))ProjectOpenRoomInLevelEditor(room);
                    else if(WorldCanOpenSharedAuthoringRoom(room))WorldOpenSharedAuthoringRoom(room);
                }
                if(!canOpen&&ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))RexImGui.SetTooltip("No authoring TXT for this room was found in the active .RE project or in Drizzle.Data Shared Source.");
            }
            else
            {
                bool canShared=WorldCanOpenSharedAuthoringRoom(room);
                if(RexImGui.MenuItem("Open in Level Editor",null,false,canShared))WorldOpenSharedAuthoringRoom(room);
                if(!canShared&&ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))RexImGui.SetTooltip("No authoring TXT for this room found in Drizzle.Data Shared Source.");
            }
            bool canRenderedLevel=WorldCanOpenRenderedPreviewInLevelEditor(room);
            if(RexImGui.MenuItem("Open Rendered Preview in Level Editor",null,false,canRenderedLevel))WorldOpenRenderedPreviewInLevelEditor(room);
            if(!canRenderedLevel&&ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))RexImGui.SetTooltip("No existing encoded rendered camera PNGs were found for this room.");
            if(RexImGui.MenuItem("Rename Room")){WorldOpenRenameRoom(index);ImGui.EndPopup();return;}
            if(RexImGui.MenuItem("Delete room")){WorldDeleteRoom(index,ImGui.GetIO().KeyShift);ImGui.EndPopup();return;}
            if(RexImGui.BeginMenu("Layer"))
            {
                for(int li=1;li<=worldLayoutLayerCount;li++)
                {
                    string lname=worldLayoutLayerNames.TryGetValue(li,out var ln)&&!string.IsNullOrWhiteSpace(ln)?ln:$"Layer {li}";
                    bool assigned=room.LayoutLayer==li;
                    if(RexImGui.MenuItem($"{li}: {lname}",null,assigned)&&!assigned)WorldAssignRoomLayoutLayer(room,li);
                }
                ImGui.EndMenu();
            }
            ImGui.EndPopup();
        }
        if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)){worldSelectedRoom=index;worldDraggingRoom=true;worldDraggingRoomIndex=index;worldDragUndoCaptured=false;}
        if(worldDraggingRoom&&worldDraggingRoomIndex==index&&ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Vector2 d=ImGui.GetIO().MouseDelta/Math.Max(.001f,worldZoom);if(d.LengthSquared()>0)
            {
                if(!worldDragUndoCaptured){WorldPushUndo($"Move {room.Name}");worldDragUndoCaptured=true;}
                room.EditorPos+=d;WorldMarkLayoutDirty();
            }
        }
        if(worldDraggingRoom&&worldDraggingRoomIndex==index&&ImGui.IsMouseReleased(ImGuiMouseButton.Left)){worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;}
        if(hovered&&ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            if(currentProject!=null&&ProjectCanOpenRoomSource(room))ProjectOpenRoomInLevelEditor(room);
            else if(WorldCanOpenSharedAuthoringRoom(room))WorldOpenSharedAuthoringRoom(room);
            else if(currentProject==null&&!room.GeometryRuntimeFormat&&!string.IsNullOrWhiteSpace(room.RoomTxtPath)&&File.Exists(room.RoomTxtPath))RequestUnsavedAction("Open room",()=>{WorldEndRenderedPreviewLevelMode();core.ImGuiOpenPath(room.RoomTxtPath);SetMainEditorTab(MainEditorTab.LevelEditor);});
        }
    }

    private static bool WorldRoomSearchMatches(WorldRoom r)
        => r!=null&&(string.IsNullOrWhiteSpace(worldSearch)||r.Name.Contains(worldSearch,StringComparison.OrdinalIgnoreCase)||r.Flags.Contains(worldSearch,StringComparison.OrdinalIgnoreCase));

    private static uint WorldInactiveConditionalRoomColor(WorldRoom room,float opacity)
    {
        if(room==null)return WorldLayoutColorAlpha(0xFF777F91u,opacity);
        foreach(var e in worldConditionalLinks)
        {
            if(e==null||!e.RoomName.Equals(room.Name,StringComparison.OrdinalIgnoreCase))continue;
            if(e.Kind is not (WorldConditionalLinkKind.ExclusiveRoom or WorldConditionalLinkKind.HideRoom))continue;
            string[] cats=WorldConditionalSlugcatTokens(e.Slugcats);
            if(cats.Length>0)return WorldConditionalSlugcatColor(cats[0],opacity);
        }
        return WorldLayoutColorAlpha(0xFF777F91u,opacity);
    }

    private static void WorldDrawInactiveConditionalRoomGhost(int index,WorldRoom room,ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        if(room==null||WorldRoomVisibleForVisualTimeline(room)||!WorldRoomSearchMatches(room))return;
        if(worldEditMode!=WorldEditMode.Layout)return;
        if(WorldConditionalExitPickActive()&&index==worldConditionalPickDestinationRoom)return;
        Vector2 center=canvasMin+worldPan+WorldRoomCenter(room)*worldZoom;
        if(center.X<canvasMin.X-24||center.Y<canvasMin.Y-24||center.X>canvasMax.X+24||center.Y>canvasMax.Y+24)return;
        bool selected=index==worldSelectedRoom;float r=selected?10f:7f;
        uint col=WorldInactiveConditionalRoomColor(room,selected?1f:.62f);
        uint bg=WorldLayoutColorAlpha(0xE5181B22u,selected?1f:.72f);
        dl.AddCircleFilled(center,r,bg,18);dl.AddCircle(center,r,col,18,selected?2.4f:1.7f);
        dl.AddLine(center-new Vector2(r*.48f,0),center+new Vector2(r*.48f,0),col,1.4f);
        dl.AddLine(center-new Vector2(0,r*.48f),center+new Vector2(0,r*.48f),col,1.4f);
        foreach(var e in worldConditionalLinks)
        {
            if(e==null||!e.RoomName.Equals(room.Name,StringComparison.OrdinalIgnoreCase)||e.Kind is not (WorldConditionalLinkKind.ExclusiveRoom or WorldConditionalLinkKind.HideRoom))continue;
            if(!WorldConditionalAppliesToVisualTimeline(e)&&index!=worldSelectedRoom)continue;
            WorldDrawConditionalOperationMark(dl,e.Kind,center,r,selected?1f:.7f);
            break;
        }
        if(selected)
        {
            float fs=Math.Clamp(ImGui.GetFontSize()*Math.Clamp(worldZoom,.48f,.82f),7f,11f);
            Vector2 tp=center+new Vector2(r+3,-fs*.5f);
            dl.AddText(ImGui.GetFont(),fs,tp,WorldLayoutColorAlpha(0xFFE3E5EAu,1f),room.Name);
        }
        ImGui.SetCursorScreenPos(center-new Vector2(r+3));ImGui.InvisibleButton("##worldghost_"+index,new Vector2((r+3)*2));
        bool hovered=ImGui.IsItemHovered()&&!worldLayoutLayerOverlayHovered;
        if(hovered)RexImGui.SetTooltip($"{room.Name}\nInactive in {WorldVisualTimelineDisplayName()} topology. Click to inspect; RMB edits its Conditional entries.");
        if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if(WorldConditionalRoomPickActive())WorldCompleteConditionalTargetPick(index);
            else worldSelectedRoom=index;
        }
        if(hovered&&!WorldConditionalPickActive()&&!worldConditionalSuppressContextThisFrame&&ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            worldSelectedRoom=index;WorldOpenConditionalLinksEditor(index);
        }
    }

    private static void DrawWorldCanvas()
    {
        Vector2 avail=ImGui.GetContentRegionAvail();if(avail.X<50||avail.Y<50)return;
        unchecked{worldUiFrameSerial++;if(worldUiFrameSerial==int.MinValue)worldUiFrameSerial=1;}
        worldPreviewLoadsThisFrame=0;
        worldRenderedQuickLoadsThisFrame=0;
        worldRenderedQuickLoadsCapThisFrame=1;
        worldRenderedDiskCacheLoadsThisFrame=0;
        worldRenderedVisibleThisFrame.Clear();
        worldGeometryVisibleThisFrame.Clear();
        RexImGui.BeginChild("##world_canvas",avail,true,ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
        Vector2 min=ImGui.GetWindowPos()+ImGui.GetWindowContentRegionMin(),max=ImGui.GetWindowPos()+ImGui.GetWindowContentRegionMax(),size=max-min;
        WorldUpdateLayoutLayerOverlayHover(min,max);
        if(worldFitPending){WorldFit(size);worldFitPending=false;}
        var dl=ImGui.GetWindowDrawList();
        if(worldEditMode==WorldEditMode.Map)dl.AddRectFilled(min,max,0xFF393634u); // #343639 map-edit background
        else{dl.AddRectFilled(min,max,0xFF171A20);DrawWorldGrid(dl,min,max);}

        bool hovered=ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        WorldUpdateQuickConnectionMode();
        worldConditionalSuppressContextThisFrame=false;
        if(worldQuickConnectionMode==WorldQuickConnectionMode.Connect&&worldQuickConnectionSourceRoom>=0&&(KeybindPressed(prefs.KeyWorldCancel)||ImGui.IsMouseClicked(ImGuiMouseButton.Right)))
        {
            worldQuickConnectionMode=WorldQuickConnectionMode.None;worldQuickConnectionSourceRoom=-1;worldQuickConnectionSourceExit=-1;
            worldStatus="Shift connect cancelled.";worldConditionalSuppressContextThisFrame=true;
        }
        if(worldConnectionEditMode!=WorldConnectionEditMode.None&&KeybindPressed(prefs.KeyWorldCancel))WorldCancelConnectionEdit("Connection edit cancelled.");
        if(WorldConditionalPickActive()&&(KeybindPressed(prefs.KeyWorldCancel)||ImGui.IsMouseClicked(ImGuiMouseButton.Right))){WorldCancelConditionalTargetPick();worldConditionalSuppressContextThisFrame=true;}
        if(hovered&&!worldLayoutLayerOverlayHovered&&worldConnectionEditMode!=WorldConnectionEditMode.None&&ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            Vector2 mouse=ImGui.GetIO().MousePos;bool overRoomCard=false;
            for(int i=0;i<worldRooms.Count;i++)
            {
                WorldRoom room=worldRooms[i];if(!WorldRoomMatchesFilter(room))continue;
                Vector2 roomPos=min+worldPan+WorldRoomVisualPos(room)*worldZoom;Vector2 roomEnd=roomPos+WorldRoomVisualSize(room)*worldZoom;
                if(mouse.X>=roomPos.X&&mouse.Y>=roomPos.Y&&mouse.X<=roomEnd.X&&mouse.Y<=roomEnd.Y){overRoomCard=true;break;}
            }
            if(!overRoomCard)WorldCancelConnectionEdit("Connection edit cancelled.");
        }
        if(hovered&&!worldDraggingRoom&&!worldLayoutLayerOverlayHovered)
        {
            bool navigating=!WorldConditionalPickActive()&&(ImGui.IsMouseDragging(ImGuiMouseButton.Middle,0)||(worldConnectionEditMode==WorldConnectionEditMode.None&&worldQuickConnectionMode==WorldQuickConnectionMode.None&&worldEditMode!=WorldEditMode.Creatures&&ImGui.IsMouseDragging(ImGuiMouseButton.Right,0)));
            if(navigating)
            {
                worldPan+=ImGui.GetIO().MouseDelta;
                worldViewportInputFrame=worldUiFrameSerial;
            }
            float wheel=ImGui.GetIO().MouseWheel;if(MathF.Abs(wheel)>.001f)
            {
                ImGuiIOPtr io=ImGui.GetIO();
                if(worldEditMode==WorldEditMode.Map&&worldMapRenderedPreview&&worldMapBrushMode&&KeybindDown(prefs.KeyWorldMapBrushSizeModifier))
                {
                    int oldSize=worldMapBrushSize;
                    worldMapBrushSize=Math.Clamp(worldMapBrushSize+(wheel>0f?1:-1),1,24);
                    if(worldMapBrushSize!=oldSize)worldStatus=$"Map brush size: {worldMapBrushSize}.";
                }
                else
                {
                    Vector2 mouse=io.MousePos;float oldZoom=Math.Max(.001f,worldZoom);
                    float maxZoom=worldEditMode==WorldEditMode.Map?WorldMapZoomLimit(size):2.4f;
                    float nz=Math.Clamp(worldZoom*MathF.Pow(1.12f,wheel),.12f,maxZoom);
                    if(worldEditMode==WorldEditMode.Map&&worldMapRenderedPreview)
                    {
                        // Rendered preview applies zoom around the canvas center (HUD snapshot space).
                        // Preserve the exact HUD point underneath the mouse instead of using the
                        // top-left authoring transform, otherwise every wheel step drifts toward center.
                        Vector2 localMouse=mouse-min,center=size*.5f;float ratio=nz/oldZoom;
                        Vector2 fromCenter=localMouse-center;
                        worldPan=fromCenter-(fromCenter-worldPan)*ratio;
                        worldZoom=nz;
                    }
                    else
                    {
                        // Canon/Dev/Layout use the regular top-left world transform.
                        Vector2 before=(mouse-min-worldPan)/oldZoom;worldZoom=nz;worldPan=mouse-min-before*worldZoom;
                    }
                    worldViewportInputFrame=worldUiFrameSerial;
                    }
            }
        }
        if(worldEditMode==WorldEditMode.Map)WorldMapDrawCanvas(dl,min,max);
        else
        {
            DrawWorldConnectionLines(dl,min);
            WorldDrawConditionalLinkVisuals(dl,min);
            bool connectionPickActive=worldConnectionEditMode!=WorldConnectionEditMode.None;
            bool quickConnectionPickActive=worldQuickConnectionMode!=WorldQuickConnectionMode.None;
            bool globalRoomPickActive=connectionPickActive||quickConnectionPickActive||WorldConditionalPickActive();
            for(int i=0;i<worldRooms.Count;i++)
            {
                bool activeRoom=WorldRoomMatchesFilter(worldRooms[i]);
                bool exactConditionalExitTarget=WorldConditionalExitPickActive()&&i==worldConditionalPickDestinationRoom;
                if(activeRoom||exactConditionalExitTarget)DrawWorldRoomCard(i,worldRooms[i],dl,min,max);
            }
            if(worldEditMode==WorldEditMode.Creatures){WorldDrawOffscreenCreatureNode(dl,min);WorldDrawDenCreatureMenuPopup();}
            else if(worldEditMode==WorldEditMode.Layout){WorldDrawRoomConditionalPopup();WorldDrawConditionalLinksPopup();WorldDrawGateConfigurationPopup();WorldDrawRenameRoomPopup();}
        }
        if(worldDraggingRoom&&ImGui.IsMouseReleased(ImGuiMouseButton.Left)){worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;}
        if(worldEditMode==WorldEditMode.Layout)WorldDrawLayoutLayerOverlay(min,max);
        ImGui.EndChild();
        // Visible cards had first priority this frame. Only now may the Rendered background loader
        // prepare one missing card, so region-wide preload can never multiply a frame hitch.
        if(worldEditMode!=WorldEditMode.Map&&worldPreviewMode==WorldRoomPreviewMode.Rendered)
        {
            // Only rooms that survived viewport culling are allowed into the Rendered working set.
            WorldQueueVisibleRenderedWarmup();
            WorldPumpRenderedWarmup();
            WorldPumpRenderedDiskCacheSaves();
            WorldTrimRuntimeRenderedGpuWorkingSet();
        }
        WorldTrimGeometryPreviewGpuWorkingSet();
        WorldTrimGeometryCpuWorkingSet();
    }

    private static void DrawWorldInspectorContent()
    {
        ImGui.TextUnformatted("WORLD");ImGui.SameLine();ImGui.TextDisabled(string.IsNullOrWhiteSpace(worldRegion)?"No region":worldRegion);
        RexImGui.Separator();
        if(worldSelectedRoom<0||worldSelectedRoom>=worldRooms.Count){ImGui.TextDisabled("Select a room to inspect it.");return;}
        var r=worldRooms[worldSelectedRoom];ImGui.TextUnformatted(r.Name);
        if(worldEditMode==WorldEditMode.Layout)ImGui.TextDisabled($"Organization layer: {r.LayoutLayer} | {WorldLayoutLayerName(Math.Clamp(r.LayoutLayer,1,worldLayoutLayerCount))}");
        if(!string.IsNullOrWhiteSpace(r.Flags)){ImGui.TextDisabled("Flags");ImGui.TextWrapped(r.Flags);}
        if(WorldIsGate(r))ImGui.TextColored(new Vector4(.45f,.78f,1f,1f),"Region Gate | RMB > Gate Configuration");
        ImGui.Spacing();ImGui.TextDisabled("Connections");
        string[] visualConnections=WorldVisualConnections(r);
        for(int i=0;i<r.Connections.Count;i++)
        {
            string raw=(r.Connections[i]??string.Empty).Trim();
            string c=i<visualConnections.Length?(visualConnections[i]??string.Empty).Trim():raw;
            bool changed=!c.Equals(raw,StringComparison.OrdinalIgnoreCase);
            string baseSuffix=changed?"  (base "+raw+")":string.Empty;
            bool disconnected=c.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase);
            if(disconnected)ImGui.TextDisabled($"{i}: DISCONNECTED{baseSuffix}");else
            {
                bool known=worldRoomByName.ContainsKey(c);ImGui.BulletText($"{i}: {c}{baseSuffix}");
                if(!known&&ImGui.IsItemHovered())RexImGui.SetTooltip("Destination is outside this loaded world file.");
            }
        }
        ImGui.Spacing();ImGui.TextDisabled("Room preview");
        if(worldEditMode==WorldEditMode.Layout&&worldPreviewMode==WorldRoomPreviewMode.Rendered)
        {
            ImageGpu hd=WorldGetSelectedRenderedHdPreview(r);
            if(hd!=null&&hd.Binding!=IntPtr.Zero&&hd.W>0&&hd.H>0)
            {
                float availW=Math.Max(80f,ImGui.GetContentRegionAvail().X);
                float maxH=Math.Clamp(ImGui.GetWindowHeight()*0.42f,160f,420f);
                float scale=Math.Min(availW/Math.Max(1f,hd.W),maxH/Math.Max(1f,hd.H));
                scale=Math.Max(.01f,scale);
                ImGui.Image(hd.Binding,new Vector2(Math.Max(1f,hd.W*scale),Math.Max(1f,hd.H*scale)));
                if(ImGui.IsItemHovered())RexImGui.SetTooltip($"{r.Name} | first runtime frame | {hd.W} x {hd.H}");
            }
            else if(string.IsNullOrWhiteSpace(worldSelectedRenderedHdError))ImGui.TextDisabled("Preparing selected room HD runtime frame...");
            else ImGui.TextDisabled("HD runtime preview: "+worldSelectedRenderedHdError);
            ImGui.Spacing();
        }
        if(r.GeometryWidth>0)
        {
            ImGui.TextUnformatted($"Geometry: {r.GeometryWidth} x {r.GeometryHeight} tiles");
            ImGui.TextDisabled($"Shortcut entrances {r.ShortcutEntrances} | dots {r.ShortcutDots}");
            ImGui.TextDisabled($"Room entrances {r.RoomEntrances} | dens {r.CreatureDens} | scav {r.ScavengerHoles}");
        }
        else if(!string.IsNullOrWhiteSpace(r.GeometryError))ImGui.TextDisabled("Geometry unavailable: "+r.GeometryError);
        if(!string.IsNullOrWhiteSpace(r.PreviewPath))
        {
            // RenderedInfo is internal cache/runtime diagnostics (tier, dimensions, camera/effect/object
            // counts and settings source). Keep collecting it for logs/debugging, but do not expose
            // that implementation detail in the normal World Editor inspector.
            if(!string.IsNullOrWhiteSpace(r.RenderedError))ImGui.TextDisabled("Rendered runtime preview: "+r.RenderedError);
        }
        // Inspector runs every ImGui frame while a room is selected. Keep availability checks
        // memory-only here; actual open actions already validate/materialize the source on click.
        // File.Exists on every selected-room frame was another avoidable filesystem sync point.
        bool canOpenInLevelEditor;
        if(currentProject!=null)
        {
            canOpenInLevelEditor=currentProject.EmbeddedLevelText.ContainsKey(r.Name)
                ||(currentProject.LevelSources.TryGetValue(r.Name,out string projectLevelSource)&&!string.IsNullOrWhiteSpace(projectLevelSource));
        }
        else
        {
            // Runtime world TXT files are valid for geometry/world preview, but they are not
            // authoring Level Editor documents. The click path performs the final existence check.
            canOpenInLevelEditor=!r.GeometryRuntimeFormat&&!string.IsNullOrWhiteSpace(r.RoomTxtPath);
        }
        if(!canOpenInLevelEditor)canOpenInLevelEditor=WorldCanOpenSharedAuthoringRoom(r);
        if(canOpenInLevelEditor)
        {
            ImGui.Spacing();
            if(RexImGui.Button("Open in Level Editor",new Vector2(-1,0)))
            {
                if(currentProject!=null&&ProjectCanOpenRoomSource(r))ProjectOpenRoomInLevelEditor(r);
                else if(WorldCanOpenSharedAuthoringRoom(r))WorldOpenSharedAuthoringRoom(r);
                else if(File.Exists(r.RoomTxtPath))RequestUnsavedAction("Open room",()=>{WorldEndRenderedPreviewLevelMode();core.ImGuiOpenPath(r.RoomTxtPath);SetMainEditorTab(MainEditorTab.LevelEditor);});
                else worldStatus=$"Room source is no longer available: {r.RoomTxtPath}";
            }
        }
        bool canRenderedLevel=WorldCanOpenRenderedPreviewInLevelEditor(r);
        if(canRenderedLevel)
        {
            ImGui.Spacing();
            if(RexImGui.Button("Open Rendered Preview in Level Editor",new Vector2(-1,0)))WorldOpenRenderedPreviewInLevelEditor(r);
        }
    }

    private static void WorldScheduleProjectManifestAutosave()
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World)return;
        worldProjectManifestAutosavePending=true;
        worldProjectManifestAutosaveDueUtc=DateTime.UtcNow.AddSeconds(WorldProjectManifestAutosaveDelaySeconds);
    }

    private static void WorldFlushProjectManifestAutosaveIfDue()
    {
        if(!worldProjectManifestAutosavePending||currentProject==null||currentProject.Kind!=RexProjectKind.World||worldProjectAutosaveBusy)return;
        if(DateTime.UtcNow<worldProjectManifestAutosaveDueUtc)return;
        // Never inject the potentially-large .RE rewrite into an active gesture. Every new action
        // pushes the debounce another 30 s, so normal editing remains fully interactive.
        if(worldDraggingRoom||ImGui.IsAnyItemActive()||ImGui.IsMouseDown(ImGuiMouseButton.Left)||ImGui.IsMouseDown(ImGuiMouseButton.Right)||ImGui.IsMouseDown(ImGuiMouseButton.Middle))
        {
            worldProjectManifestAutosaveDueUtc=DateTime.UtcNow.AddSeconds(WorldProjectManifestAutosaveDelaySeconds);
            return;
        }
        try{ProjectWriteReDeferredWorldAutosave(currentProject);}
        catch(Exception ex){worldStatus="Project manifest autosave failed: "+ex.Message;Log("WORLD deferred project manifest autosave failed: "+ex);worldProjectManifestAutosaveDueUtc=DateTime.UtcNow.AddSeconds(WorldProjectManifestAutosaveDelaySeconds);}
    }

    private static void WorldProjectAutosaveAtActionBoundary()
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World||worldProjectAutosaveBusy)return;
        // Map Edit Mode is explicitly Save Map driven. Never serialize map_XX.txt, map PNG or brush
        // sidecars merely because a map gesture ended. Map changes stay live + undoable until Save Map.
        bool authoredWorldDirty=worldDirtyConnections||worldDirtyCreatures||worldDirtyConditionalLinks||worldDeletedRooms.Count>0;
        bool nonMapDirty=authoredWorldDirty||worldDirtyLayout;
        bool historyResync=worldUndoProjectResyncPending;
        if(!nonMapDirty&&!historyResync)return;
        if(worldDraggingRoom||ImGui.IsAnyItemActive()||ImGui.IsMouseDown(ImGuiMouseButton.Left)||ImGui.IsMouseDown(ImGuiMouseButton.Right)||ImGui.IsMouseDown(ImGuiMouseButton.Middle))return;
        worldProjectAutosaveBusy=true;
        try
        {
            if(worldDirtyCreatures)WorldSaveCreatureChanges();
            if(worldDirtyConditionalLinks)WorldSaveConditionalLinks();
            if(worldDirtyConnections||worldDeletedRooms.Count>0)WorldSaveConnections();
            if(worldDirtyLayout)WorldSaveLayout(true);

            // Layout-only edits only touch the editor sidecar. Do not rescan/sync the complete world
            // project for a room-card move. Topology/creature/conditional edits still sync canonical
            // runtime files immediately. The huge .RE manifest itself is debounced below.
            if(authoredWorldDirty||historyResync)ProjectCaptureWorldFiles(false);
            if(nonMapDirty||historyResync)
            {
                worldUndoProjectResyncPending=false;
                WorldUndoRefreshBaselineAfterSave(true);
                WorldScheduleProjectManifestAutosave();
            }
        }
        catch(Exception ex){worldStatus="Project autosave failed: "+ex.Message;Log("WORLD project action autosave failed: "+ex);}
        finally{worldProjectAutosaveBusy=false;}
    }

    private static void WorldHandleReloadShortcut()
    {
        ImGuiIOPtr io=ImGui.GetIO();
        if(io.WantTextInput||ImGui.IsAnyItemActive()||!string.IsNullOrEmpty(keybindCaptureId))return;
        if(KeybindPressed(prefs.KeyWorldReload)&&!string.IsNullOrWhiteSpace(worldFilePath)){WorldLoad(worldFilePath);shortcutConsumedThisFrame=true;}
    }

    private static void DrawWorldEditor()
    {
        SetCrashPhase("WorldDraw:Begin");
        bool postLoadNeutral=worldPostLoadGuardFrames>=2;
        bool postLoadSafe=worldPostLoadGuardFrames==1;
        worldPostLoadSafeDraw=postLoadSafe;

        // The frame in which WorldLoad completed is deliberately UI-neutral. Do not create an undo
        // baseline, touch project autosave, prepare atlases or build preview GPU resources until one
        // complete submit/present has happened with the new World model resident.
        if(postLoadNeutral)
        {
            SetCrashPhase("WorldDraw:PostLoadBarrier");
            ImGui.TextDisabled("Preparing World Editor...");
            ImGui.TextUnformatted(string.IsNullOrWhiteSpace(worldRegion)?"WORLD":worldRegion);
            worldPostLoadGuardFrames=1;
            worldPostLoadSafeDraw=false;
            SetCrashPhase("WorldDraw:PostLoadBarrierEnd");
            return;
        }

        if(!postLoadSafe)WorldAutoUndoBeginFrame();
        else{worldAutoUndoCapturedThisFrame=false;worldAutoUndoSuppressThisFrame=true;}
        SetCrashPhase("WorldDraw:Toolbar");
        WorldHandleReloadShortcut();
        if(!postLoadSafe)WorldAutosaveLayoutIfDue();
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding,4f);
        if(RexImGui.Button("Open World"))ImGui.OpenPopup("Open World##world_quick_open");
        ImGui.SameLine();if(RexImGui.Button("Reload")&&!string.IsNullOrWhiteSpace(worldFilePath))WorldLoad(worldFilePath);
        ImGui.SameLine();if(RexImGui.Button("Locate Room Data..."))WorldLocateRoomData();
        ImGui.SameLine();if(RexImGui.Button("Fit"))worldFitPending=true;
        if(WorldCanSaveWorldToProject())
        {
            ImGui.SameLine();if(RexImGui.Button("Save to Project"))WorldSaveWorldToProject();
            if(ImGui.IsItemHovered())RexImGui.SetTooltip("Export this untouched official region's current modifications into the open project as a modify patch (modify/world/<REGION>/world_<region>.txt).");
        }
        ImGui.SameLine();
        if(worldEditMode==WorldEditMode.Map)
        {
            if(RexImGui.Button(worldDirtyMap?"Save Map *":"Save Map")&&worldRooms.Count>0)WorldSaveHudMap();
            if(worldMapRoomSelection.Count>0)
            {
                ImGui.SameLine();if(RexImGui.Button("Generate Map"))WorldMapGenerateSelectedRooms();
                if(ImGui.IsItemHovered())RexImGui.SetTooltip($"Auto-place the {worldMapRoomSelection.Count} selected room(s) the way Rain World's map does (aligning exits to neighbors). Positions only; Save Map persists.");
            }
            ImGui.SameLine();
            bool renderedPreview=worldMapRenderedPreview;
            if(RexImGui.Checkbox("Rendered preview##world_map_toolbar_rendered_preview",ref renderedPreview))WorldMapSetRenderedPreview(renderedPreview);
            if(worldMapRenderedPreview)
            {
                ImGui.SameLine();
                bool brushMode=worldMapBrushMode;
                if(RexImGui.Checkbox("Brush mode##world_map_toolbar_brush_mode",ref brushMode))
                {
                    worldMapBrushMode=brushMode;
                    if(!brushMode)WorldMapCancelPathBrush();
                }
            }
        }
        bool dirtyWorld=worldDirtyConnections||worldDirtyCreatures||worldDirtyConditionalLinks||worldDeletedRooms.Count>0;
        if(currentProject==null)
        {
            ImGui.SameLine();if(RexImGui.Button(dirtyWorld?"Save World *":"Save World")&&dirtyWorld)
            {
                if(worldDirtyCreatures)WorldSaveCreatureChanges();
                if(worldDirtyConditionalLinks)WorldSaveConditionalLinks();
                if(worldDirtyConnections||worldDeletedRooms.Count>0)WorldSaveConnections();
            }
        }
        ImGui.SameLine();DrawWorldTimelineSelector();
        ImGui.PopStyleVar();
        DrawWorldOpenPopup();

        bool con=worldShowConnections,names=worldShowNames;
        if(worldEditMode!=WorldEditMode.Map)
        {
            ImGui.SetNextItemWidth(112);
            string previewLabel=worldPreviewMode==WorldRoomPreviewMode.Geometry?"Geometry":"Rendered";
            if(RexImGui.BeginCombo("##world_preview",previewLabel))
            {
                if(RexImGui.Selectable("Geometry",worldPreviewMode==WorldRoomPreviewMode.Geometry)&&worldPreviewMode!=WorldRoomPreviewMode.Geometry)
                {WorldStoreActiveViewportProfile();worldPreviewMode=WorldRoomPreviewMode.Geometry;WorldRestoreActiveViewportProfile();WorldReleaseRuntimeRenderedResidentWorkingSet();}
                if(RexImGui.Selectable("Rendered",worldPreviewMode==WorldRoomPreviewMode.Rendered)&&worldPreviewMode!=WorldRoomPreviewMode.Rendered)
                {WorldStoreActiveViewportProfile();worldPreviewMode=WorldRoomPreviewMode.Rendered;WorldRestoreActiveViewportProfile();WorldBeginRenderedWarmup();}

                ImGui.EndCombo();
            }
            ImGui.SameLine();if(RexImGui.Checkbox("Connections",ref con))worldShowConnections=con;ImGui.SameLine();
            if(RexImGui.Checkbox("Names",ref names))worldShowNames=names;ImGui.SameLine();
            ImGui.SetNextItemWidth(180);RexImGui.InputTextWithHint("##world_search","Search rooms",ref worldSearch,128);
        }
        else
        {
            ImGui.TextDisabled("Literal HUD.Map | fully revealed");ImGui.SameLine();
            if(RexImGui.Checkbox("Connections",ref con))worldShowConnections=con;ImGui.SameLine();
            ImGui.SetNextItemWidth(180);RexImGui.InputTextWithHint("##world_search_map","Search rooms",ref worldSearch,128);
        }
        if(worldEditMode!=WorldEditMode.Map&&worldPreviewMode==WorldRoomPreviewMode.Geometry)
        {
            ImGui.SameLine();ImGui.TextDisabled("Wall");ImGui.SameLine();ImGui.TextColored(new Vector4(.93f,.77f,.32f,1),"Shortcut");
            ImGui.SameLine();ImGui.TextColored(new Vector4(.36f,.75f,.90f,1),"Entrance");
            ImGui.SameLine();ImGui.TextColored(new Vector4(.76f,.44f,.83f,1),"Den");
        }
        if(WorldRenderedWarmupActive&&!postLoadSafe)
        {
            ImGui.TextUnformatted(worldRenderedWarmupRoomName);
            ImGui.SameLine();ImGui.TextUnformatted($"{WorldRenderedWarmupDone} / {WorldRenderedWarmupTotal}");
            float fraction=WorldRenderedWarmupTotal<=0?1f:WorldRenderedWarmupDone/(float)WorldRenderedWarmupTotal;
            ImGui.ProgressBar(fraction,new Vector2(-1,4f),string.Empty);
        }
        RexImGui.Separator();

        SetCrashPhase("WorldDraw:Canvas");
        Vector2 avail=ImGui.GetContentRegionAvail();
        worldInspectorWidth=Math.Clamp(worldInspectorWidth,220f,Math.Max(220f,avail.X-260f));
        float worldCanvasW=Math.Max(180f,avail.X-worldInspectorWidth-EditorRightSplitterWidth-4f);
        RexImGui.BeginChild("##world_canvas_host",new Vector2(worldCanvasW,0),false);DrawWorldCanvas();ImGui.EndChild();
        SetCrashPhase("WorldDraw:RightPanel");
        ImGui.SameLine(0,2);
        DrawResizableRightPanelSplitter("##world_split",-1,ref worldInspectorWidth,avail.X,220f,260f);
        ImGui.SameLine(0,2);
        DrawWorldRightPanel(worldInspectorWidth);
        SetCrashPhase("WorldDraw:Shortcuts");
        WorldHandleModeAndMapShortcuts();
        if(!postLoadSafe)
        {
            WorldHandleUndoRedoShortcuts();
            SetCrashPhase("WorldDraw:UndoEnd");
            WorldAutoUndoEndFrame();
            SetCrashPhase("WorldDraw:Autosave");
            WorldProjectAutosaveAtActionBoundary();
            WorldFlushProjectManifestAutosaveIfDue();
        }
        else
        {
            // Establish the baseline only after this safe topology-only frame has survived submit.
            worldPostLoadGuardFrames=0;
            worldAutoUndoSuppressThisFrame=false;
        }
        worldPostLoadSafeDraw=false;
        SetCrashPhase("WorldDraw:End");
    }
}
