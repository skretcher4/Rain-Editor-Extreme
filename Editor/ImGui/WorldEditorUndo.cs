using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.515 - Map-mode undo/redo now snapshots brush-painted packed-map texels too. A complete
    // hard-brush/path stroke is one undo step; room Canon/Dev/layer/subregion/add-remove state remains
    // covered by the existing full room-roster snapshots.
    // 0.3.363 - Undo/redo captures Layout organization layers and real CONDITIONAL LINKS edits.
    // 0.3.362 - Undo/redo captures authored CRS room-line prefixes used by Layout Conditional editing.
    // 0.3.358 - Restoring a Map snapshot invalidates the whole HUD-map sprite preview, including position-only undo/redo.
    // 0.3.356 - Dedicated Map-mode canonical position/layer edits and dirty-map state are captured by undo/redo.
    // 0.3.355 - Map-layer state was removed from Layout undo/redo; it returns only in the dedicated Map edit mode.
    // 0.3.354 - Undo/redo preserves raw type/spawn-data used by normal <-> LINEAGE conversion.
    // 0.3.353 - Undo/redo also captures den timeline edits and the RVE-only custom-region-support flag.
    // 0.3.352 - Undo/redo also captures pending LINEAGE stage removals and progression-% edits.
    // 0.3.378 - Undo/redo captures the complete room roster so Delete room is reversible; Ctrl+R is redo.
    // 0.3.351 - Native World Editor undo/redo history. Ctrl+Z undo, Ctrl+Y / Ctrl+Shift+Z redo.
    private sealed class WorldUndoRoomState
    {
        public Vector2 EditorPos;
        public int LayoutLayer;
        public Vector2 MapEditorPos;
        public Vector2 CanonMapPos;
        public Vector2 DevMapPos;
        public bool HasMapPos;
        public bool HasDevMapPos;
        public int MapLayer;
        public int OriginalMapLayer;
        public string MapSubregion = string.Empty;
        public int MapRoomWidth;
        public int MapRoomHeight;
        public string[] Connections = Array.Empty<string>();
        public string WorldSourcePrefix = string.Empty;
    }

    private sealed class WorldUndoExternalFileState
    {
        public bool Exists;
        // Small text files stay inline. Large map/room payloads are spilled to the editor cache so
        // undo history can never pin hundreds of MB of byte[] on the managed heap.
        public byte[] Bytes=Array.Empty<byte>();
        public string SpillPath=string.Empty;
    }

    private sealed class WorldUndoSnapshot
    {
        public bool MapOnly;
        public string MapRoomName=string.Empty;
        public string SelectedTimeline=string.Empty;
        public bool MapBrushCaptured;
        public bool MapBrushDelta;
        public bool MapPaintAreasCaptured;
        // Fast path for ordinary Paint Area actions. Store only the single canvas being edited instead
        // of cloning/restoring every support canvas in the region on each Ctrl+Z/Ctrl+R.
        public bool MapPaintAreaDeltaCaptured;
        public string MapPaintAreaDeltaId=string.Empty;
        public bool MapPaintAreaDeltaExists;
        public bool MapPaintAreaDeltaCapturePixels=true;
        public WorldMapPaintAreaSnapshot MapPaintAreaDelta;
        public readonly Dictionary<string,WorldUndoRoomState> Rooms = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<WorldRoom> RoomRoster = new();
        public readonly HashSet<string> DeletedRooms = new(StringComparer.OrdinalIgnoreCase);
        public string SelectedRoomName=string.Empty;
        public bool DirtyLayout;
        public bool DirtyMap;
        public bool DirtyMapImage;
        public bool DirtyConnections;
        public readonly HashSet<string> DirtyConnectionRooms = new(StringComparer.OrdinalIgnoreCase);
        public bool DirtyConditionalLinks;
        public readonly List<WorldConditionalLinkEntry> ConditionalLinks = new();
        public int LayoutLayer;
        public int LayoutLayerCount;
        public readonly Dictionary<int,string> LayoutLayerNames = new();
        public readonly List<WorldCreatureSpawn> ExistingCreatureSpawns = new();
        public readonly List<WorldCreatureSpawn> PendingCreatureAdds = new();
        public readonly List<WorldCreatureSpawn> PendingCreatureRemovals = new();
        public readonly List<WorldLineageEdit> PendingLineageEdits = new();
        public int NextPendingLineageId=1;
        public bool DirtyCreatures;
        public bool CustomRegionSupportMod;
        public readonly Dictionary<string,WorldMapUndoPixels> MapBrushPixels = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<WorldMapPaintAreaSnapshot> MapPaintAreas = new();
        public string SelectedPaintAreaId=string.Empty;
        public readonly Dictionary<string,WorldUndoExternalFileState> ExternalFiles = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class WorldUndoEntry
    {
        public string Label = string.Empty;
        public WorldUndoSnapshot State;
        // Room/gate rename has immediate filesystem side effects. Keep the identity transition on
        // the history entry so Ctrl+Z/Ctrl+R can replay those file renames as well as the model snapshot.
        public string RenameFrom=string.Empty;
        public string RenameTo=string.Empty;
        // Delete Room also owns .RE payloads + project-owned room files. Keep one room-local project
        // snapshot on the history entry so undo restores the whole room, while redo removes it again.
        public string ProjectRoomDeleteName=string.Empty;
        public ProjectRoomDeleteUndoState ProjectRoomDeleteState;
        public Dictionary<string,WorldMapDraftRoom> ProjectRoomDeleteMapDrafts;
    }

    private static readonly List<WorldUndoEntry> worldUndoHistory = new();
    private static readonly List<WorldUndoEntry> worldRedoHistory = new();
    // A long history is still useful, but each World snapshot clones a fair amount of authored state.
    // 64 keeps practical undo depth while preventing history itself from becoming a second project copy.
    private const int WorldUndoHistoryLimit = 64;
    private const long WorldUndoInlineExternalFileLimit = 128L*1024L;
    private static readonly string worldUndoSpillRoot=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rain Editor Xtreme","Cache","world-undo",Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private static bool worldDragUndoCaptured;

    // Safety net for the entire World Editor. Explicit WorldPush* calls remain the preferred path,
    // but this observer catches any authored-state mutation whose button/tool forgot to register one.
    // Continuous widgets are grouped into one entry so typing/dragging never becomes one undo per frame.
    private static WorldUndoSnapshot worldAutoUndoBaseline;
    private static ulong worldAutoUndoBaselineFingerprint;
    private static bool worldAutoUndoCapturedThisFrame;
    private static bool worldAutoUndoSuppressThisFrame;
    private static bool worldAutoUndoContinuousGroup;
    private static bool worldUndoProjectResyncPending;

    private static WorldRoom WorldCloneRoomForUndo(WorldRoom r)
    {
        if(r==null)return null;
        var c=new WorldRoom
        {
            Name=r.Name,Flags=r.Flags,WorldSourcePrefix=r.WorldSourcePrefix,WorldSourceLineIndex=r.WorldSourceLineIndex,
            CanonMapPos=r.CanonMapPos,DevMapPos=r.DevMapPos,EditorPos=r.EditorPos,
            LayoutLayer=r.LayoutLayer,MapEditorPos=r.MapEditorPos,
            HasMapPos=r.HasMapPos,HasDevMapPos=r.HasDevMapPos,MapLayer=r.MapLayer,OriginalMapLayer=r.OriginalMapLayer,MapSubregion=r.MapSubregion,
            MapRoomWidth=r.MapRoomWidth,MapRoomHeight=r.MapRoomHeight,PreviewPath=r.PreviewPath,RoomTxtPath=r.RoomTxtPath,
            GeometryWidth=r.GeometryWidth,GeometryHeight=r.GeometryHeight,RuntimeRoomWidth=r.RuntimeRoomWidth,RuntimeRoomHeight=r.RuntimeRoomHeight,
            RuntimeBufferLeft=r.RuntimeBufferLeft,RuntimeBufferTop=r.RuntimeBufferTop,RuntimeBufferRight=r.RuntimeBufferRight,RuntimeBufferBottom=r.RuntimeBufferBottom,
            GeometryError=r.GeometryError,RenderedInfo=r.RenderedInfo,RenderedError=r.RenderedError,
            GeometryRuntimeFormat=r.GeometryRuntimeFormat,HasWater=r.HasWater,WaterLevel=r.WaterLevel,WaterInFront=r.WaterInFront,
            ShortcutEntrances=r.ShortcutEntrances,ShortcutDots=r.ShortcutDots,RoomEntrances=r.RoomEntrances,
            CreatureDens=r.CreatureDens,ScavengerHoles=r.ScavengerHoles
        };
        c.Connections.AddRange(r.Connections);c.ExitNodeTiles.AddRange(r.ExitNodeTiles);c.ExitShortcutTiles.AddRange(r.ExitShortcutTiles);
        foreach(var v in r.AuthoredVariants)
        {
            if(v==null)continue;
            c.AuthoredVariants.Add(WorldCreateAuthoredVariant(v.SourcePrefix,v.SourceLineIndex,v.Connections,v.Flags));
        }
        c.ActiveAuthoredVariant=r.ActiveAuthoredVariant;c.HasActiveWorldVariant=r.HasActiveWorldVariant;
        return c;
    }

    private static WorldCreatureSpawn WorldCloneCreatureSpawn(WorldCreatureSpawn s)
    {
        if(s==null)return null;
        return new WorldCreatureSpawn
        {
            Room=s.Room,DenNode=s.DenNode,Type=s.Type,RawType=s.RawType,SpawnData=s.SpawnData,Amount=s.Amount,EditableSimple=s.EditableSimple,
            Lineage=s.Lineage,SourcePrefix=s.SourcePrefix,Context=s.Context,SourceLineIndex=s.SourceLineIndex,
            LineageStageIndex=s.LineageStageIndex,LineageStageCount=s.LineageStageCount,LineageChance=s.LineageChance,
            LineageGroupId=s.LineageGroupId,PendingLineageStage=s.PendingLineageStage
        };
    }

    private static WorldLineageEdit WorldCloneLineageEdit(WorldLineageEdit e)
    {
        if(e==null)return null;
        return new WorldLineageEdit{SourceLineIndex=e.SourceLineIndex,StageIndex=e.StageIndex,Remove=e.Remove,ChanceChanged=e.ChanceChanged,Chance=e.Chance,
            PrefixChanged=e.PrefixChanged,SourcePrefix=e.SourcePrefix,SpawnDataChanged=e.SpawnDataChanged,SpawnData=e.SpawnData};
    }

    private static bool WorldUndoLabelNeedsBrushPixels(string label)
    {
        label??=string.Empty;
        return label.StartsWith("Map brush",StringComparison.OrdinalIgnoreCase)||
               label.StartsWith("Map bucket",StringComparison.OrdinalIgnoreCase);
    }

    private static bool WorldUndoLabelNeedsPaintAreas(string label)
    {
        label??=string.Empty;
        return label.IndexOf("paint area",StringComparison.OrdinalIgnoreCase)>=0||
               label.StartsWith("Paste map selection",StringComparison.OrdinalIgnoreCase)||
               WorldUndoLabelNeedsBrushPixels(label); // brush may target a selected paint area
    }

    private static IEnumerable<string> WorldUndoExternalFileCandidates()
    {
        var result=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path)
        {
            if(string.IsNullOrWhiteSpace(path))return;
            try{path=Path.GetFullPath(path);}catch{return;}
            if(seen.Add(path))result.Add(path);
        }
        try{Add(ProjectWorldSavePathOrCurrent());}catch{}
        Add(worldFilePath);
        try{Add(WorldCreatureDataFile());}catch{}
        try{Add(WorldLayoutPath());}catch{}
        Add(worldMapPath);
        try{foreach(string path in WorldGateLockCandidates())Add(path);}catch{}
        try
        {
            string root=ProjectFindModRootFromWorldPath(worldFilePath);
            if(!string.IsNullOrWhiteSpace(root))Add(Path.Combine(root,"modify","world","gates","locks.txt"));
        }
        catch{}
        return result;
    }

    private static void WorldUndoDisposeExternalState(WorldUndoExternalFileState state)
    {
        if(state==null)return;
        string spill=state.SpillPath;state.SpillPath=string.Empty;state.Bytes=Array.Empty<byte>();
        if(string.IsNullOrWhiteSpace(spill))return;
        try{if(File.Exists(spill))File.Delete(spill);}catch{}
    }

    private static void WorldUndoDisposeExternalFiles(WorldUndoSnapshot snap)
    {
        if(snap==null)return;
        foreach(var state in snap.ExternalFiles.Values)WorldUndoDisposeExternalState(state);
        snap.ExternalFiles.Clear();
    }

    private static void WorldUndoDisposeSnapshot(WorldUndoSnapshot snap)
    {
        if(snap==null)return;
        WorldUndoDisposeExternalFiles(snap);
    }

    private static void WorldUndoDisposeEntry(WorldUndoEntry entry)
    {
        if(entry==null)return;
        WorldUndoDisposeSnapshot(entry.State);
        entry.State=null;entry.ProjectRoomDeleteState=null;entry.ProjectRoomDeleteMapDrafts=null;
    }

    private static bool WorldUndoSnapshotReferencedInHistory(WorldUndoSnapshot snap)
    {
        if(snap==null)return false;
        if(worldUndoHistory.Any(e=>ReferenceEquals(e?.State,snap)))return true;
        if(worldRedoHistory.Any(e=>ReferenceEquals(e?.State,snap)))return true;
        return false;
    }

    private static void WorldUndoDisposeEntryList(List<WorldUndoEntry> list)
    {
        if(list==null)return;
        WorldUndoEntry[] doomed=list.ToArray();
        list.Clear();
        foreach(var entry in doomed)
        {
            if(entry?.State==null)continue;
            if(ReferenceEquals(entry.State,worldAutoUndoBaseline)||WorldUndoSnapshotReferencedInHistory(entry.State))continue;
            WorldUndoDisposeEntry(entry);
        }
    }

    private static WorldUndoExternalFileState WorldUndoCaptureExternalFile(string path)
    {
        bool exists=File.Exists(path);
        var state=new WorldUndoExternalFileState{Exists=exists};
        if(!exists)return state;
        long length=0;try{length=new FileInfo(path).Length;}catch{}
        if(length<=WorldUndoInlineExternalFileLimit)
        {
            state.Bytes=File.ReadAllBytes(path);
            return state;
        }
        Directory.CreateDirectory(worldUndoSpillRoot);
        string spill=Path.Combine(worldUndoSpillRoot,Guid.NewGuid().ToString("N")+".bin");
        File.Copy(path,spill,true);
        state.SpillPath=spill;
        return state;
    }

    private static void WorldUndoCaptureExternalFiles(WorldUndoSnapshot snap,IEnumerable<string> paths=null)
    {
        if(snap==null)return;
        IEnumerable<string> source=paths??WorldUndoExternalFileCandidates();
        foreach(string raw in source)
        {
            if(string.IsNullOrWhiteSpace(raw))continue;string path;try{path=Path.GetFullPath(raw);}catch{continue;}
            try
            {
                if(snap.ExternalFiles.TryGetValue(path,out var old))WorldUndoDisposeExternalState(old);
                snap.ExternalFiles[path]=WorldUndoCaptureExternalFile(path);
            }
            catch(Exception ex){Log("WORLD undo external snapshot skipped "+path+": "+ex.Message);}
        }
    }

    private static void WorldUndoRestoreExternalFiles(WorldUndoSnapshot snap)
    {
        if(snap==null||snap.ExternalFiles.Count==0)return;
        foreach(var kv in snap.ExternalFiles)
        {
            string path=kv.Key;WorldUndoExternalFileState state=kv.Value;if(state==null)continue;
            try
            {
                if(state.Exists)
                {
                    string dir=Path.GetDirectoryName(path)??string.Empty;if(dir.Length>0)Directory.CreateDirectory(dir);
                    if(!string.IsNullOrWhiteSpace(state.SpillPath)&&File.Exists(state.SpillPath))File.Copy(state.SpillPath,path,true);
                    else File.WriteAllBytes(path,state.Bytes??Array.Empty<byte>());
                }
                else if(File.Exists(path))File.Delete(path);
            }
            catch(Exception ex){Log("WORLD undo external restore failed "+path+": "+ex.Message);}
        }
    }

    private static WorldUndoSnapshot WorldCaptureUndoSnapshot(string label=null,bool mapOnly=false,string mapRoomName=null,bool captureHeavyMapState=true,bool captureExternalFiles=true)
    {
        var snap=new WorldUndoSnapshot
        {
            MapOnly=mapOnly,
            MapRoomName=mapRoomName??string.Empty,
            SelectedTimeline=string.IsNullOrWhiteSpace(worldSelectedTimeline)?"NULL":worldSelectedTimeline,
            DirtyLayout=worldDirtyLayout,
            DirtyMap=worldDirtyMap,
            DirtyMapImage=worldDirtyMapImage,
            DirtyConnections=worldDirtyConnections,
            DirtyConditionalLinks=worldDirtyConditionalLinks,
            LayoutLayer=worldLayoutLayer,
            LayoutLayerCount=worldLayoutLayerCount,
            DirtyCreatures=worldDirtyCreatures,
            CustomRegionSupportMod=true
        };
        snap.SelectedRoomName=worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count?worldRooms[worldSelectedRoom].Name:string.Empty;

        WorldUndoRoomState CaptureRoomState(WorldRoom room,bool includeWorldState)
            => new WorldUndoRoomState
            {
                EditorPos=room.EditorPos,
                LayoutLayer=room.LayoutLayer,
                MapEditorPos=room.MapEditorPos,
                CanonMapPos=room.CanonMapPos,
                DevMapPos=room.DevMapPos,
                HasMapPos=room.HasMapPos,
                HasDevMapPos=room.HasDevMapPos,
                MapLayer=room.MapLayer,
                OriginalMapLayer=room.OriginalMapLayer,
                MapSubregion=room.MapSubregion??string.Empty,
                MapRoomWidth=room.MapRoomWidth,
                MapRoomHeight=room.MapRoomHeight,
                Connections=includeWorldState?room.Connections.ToArray():Array.Empty<string>(),
                WorldSourcePrefix=includeWorldState?(room.WorldSourcePrefix??string.Empty):string.Empty
            };

        if(mapOnly)
        {
            // Ordinary Map operations affect at most one room. Smart Map Organization is the one
            // intentional bulk-map action: "*" captures only the lightweight map fields for every
            // room, never world topology/creatures/conditional state or room pixel payloads.
            if(string.Equals(mapRoomName,"*",StringComparison.Ordinal))
            {
                foreach(var mapRoom in worldRooms)if(mapRoom!=null)snap.Rooms[mapRoom.Name]=CaptureRoomState(mapRoom,false);
            }
            else if(!string.IsNullOrWhiteSpace(mapRoomName)&&worldRoomByName.TryGetValue(mapRoomName,out var mapRoom)&&mapRoom!=null)
                snap.Rooms[mapRoom.Name]=CaptureRoomState(mapRoom,false);
            snap.MapBrushCaptured=captureHeavyMapState&&WorldUndoLabelNeedsBrushPixels(label);
            snap.MapPaintAreasCaptured=captureHeavyMapState&&WorldUndoLabelNeedsPaintAreas(label);
            if(snap.MapBrushCaptured)
                foreach(var kv in WorldMapCaptureBrushUndoPixels())snap.MapBrushPixels[kv.Key]=kv.Value;
            if(snap.MapPaintAreasCaptured)
            {
                foreach(var area in WorldMapCapturePaintAreaUndoSnapshots())snap.MapPaintAreas.Add(area);
                if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)snap.SelectedPaintAreaId=worldMapPaintAreas[worldMapSelectedPaintArea].Id;
            }
            return snap;
        }

        snap.DeletedRooms.UnionWith(worldDeletedRooms);
        foreach(var room in worldRooms)
        {
            var clone=WorldCloneRoomForUndo(room);if(clone!=null)snap.RoomRoster.Add(clone);
            snap.Rooms[room.Name]=CaptureRoomState(room,true);
        }
        snap.DirtyConnectionRooms.UnionWith(worldDirtyConnectionRooms);
        foreach(var kv in worldLayoutLayerNames)snap.LayoutLayerNames[kv.Key]=kv.Value;
        foreach(var e in worldConditionalLinks){var c=WorldCloneConditionalLink(e);if(c!=null)snap.ConditionalLinks.Add(c);}
        foreach(var s2 in worldExistingCreatureSpawns){var c=WorldCloneCreatureSpawn(s2);if(c!=null)snap.ExistingCreatureSpawns.Add(c);}
        foreach(var s2 in worldPendingCreatureAdds){var c=WorldCloneCreatureSpawn(s2);if(c!=null)snap.PendingCreatureAdds.Add(c);}
        foreach(var s2 in worldPendingCreatureRemovals){var c=WorldCloneCreatureSpawn(s2);if(c!=null)snap.PendingCreatureRemovals.Add(c);}
        foreach(var e in worldPendingLineageEdits){var c=WorldCloneLineageEdit(e);if(c!=null)snap.PendingLineageEdits.Add(c);}
        snap.NextPendingLineageId=worldNextPendingLineageId;
        snap.MapBrushCaptured=captureHeavyMapState;
        snap.MapPaintAreasCaptured=captureHeavyMapState;
        if(captureHeavyMapState)
        {
            foreach(var kv in WorldMapCaptureBrushUndoPixels())snap.MapBrushPixels[kv.Key]=kv.Value;
            foreach(var area in WorldMapCapturePaintAreaUndoSnapshots())snap.MapPaintAreas.Add(area);
            if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)snap.SelectedPaintAreaId=worldMapPaintAreas[worldMapSelectedPaintArea].Id;
        }
        if(captureExternalFiles)WorldUndoCaptureExternalFiles(snap);
        return snap;
    }

    private static bool WorldUndoMapVisualStateDiffers(WorldUndoSnapshot snap)
    {
        if(snap==null)return false;
        if(snap.MapOnly)return true;
        if(snap.RoomRoster.Count!=worldRooms.Count)return true;
        var savedRoster=new Dictionary<string,WorldRoom>(StringComparer.OrdinalIgnoreCase);
        foreach(var savedRoom in snap.RoomRoster)
            if(savedRoom!=null&&!string.IsNullOrWhiteSpace(savedRoom.Name)&&!savedRoster.ContainsKey(savedRoom.Name))savedRoster[savedRoom.Name]=savedRoom;
        foreach(var room in worldRooms)
        {
            if(room==null||!snap.Rooms.TryGetValue(room.Name,out var rs)||!savedRoster.TryGetValue(room.Name,out var saved)||saved==null)return true;
            if(room.MapEditorPos!=rs.MapEditorPos||room.CanonMapPos!=rs.CanonMapPos||room.DevMapPos!=rs.DevMapPos||
               room.HasMapPos!=rs.HasMapPos||room.HasDevMapPos!=rs.HasDevMapPos||room.MapLayer!=rs.MapLayer||
               room.OriginalMapLayer!=rs.OriginalMapLayer||!string.Equals(room.MapSubregion??string.Empty,rs.MapSubregion??string.Empty,StringComparison.Ordinal)||
               room.MapRoomWidth!=rs.MapRoomWidth||room.MapRoomHeight!=rs.MapRoomHeight||
               room.HasActiveWorldVariant!=saved.HasActiveWorldVariant||!string.Equals(room.Flags??string.Empty,saved.Flags??string.Empty,StringComparison.Ordinal)||
               !string.Equals(room.WorldSourcePrefix??string.Empty,rs.WorldSourcePrefix??string.Empty,StringComparison.Ordinal))return true;
        }
        return snap.MapBrushCaptured||snap.MapPaintAreasCaptured;
    }

    private static bool WorldUndoTopologyStateDiffers(WorldUndoSnapshot snap)
    {
        if(snap==null||snap.MapOnly)return false;
        if(snap.RoomRoster.Count!=worldRooms.Count)return true;
        foreach(var room in worldRooms)
        {
            if(room==null||!snap.Rooms.TryGetValue(room.Name,out var rs))return true;
            string[] connections=rs.Connections??Array.Empty<string>();
            if(room.Connections.Count!=connections.Length)return true;
            for(int i=0;i<connections.Length;i++)if(!string.Equals(room.Connections[i]??string.Empty,connections[i]??string.Empty,StringComparison.OrdinalIgnoreCase))return true;
            if(!string.Equals(room.WorldSourcePrefix??string.Empty,rs.WorldSourcePrefix??string.Empty,StringComparison.Ordinal))return true;
        }
        return false;
    }

    private static void WorldRestoreUndoSnapshot(WorldUndoSnapshot snap,bool restoreExternalFiles=true)
    {
        if(snap==null)return;
        if(snap.MapOnly)
        {
            foreach(var kv in snap.Rooms)
            {
                if(!worldRoomByName.TryGetValue(kv.Key,out var room)||room==null)continue;var rs=kv.Value;
                room.MapEditorPos=rs.MapEditorPos;room.CanonMapPos=rs.CanonMapPos;room.DevMapPos=rs.DevMapPos;
                room.HasMapPos=rs.HasMapPos;room.HasDevMapPos=rs.HasDevMapPos;room.MapLayer=rs.MapLayer;room.OriginalMapLayer=rs.OriginalMapLayer;
                room.MapSubregion=rs.MapSubregion??string.Empty;room.MapRoomWidth=rs.MapRoomWidth;room.MapRoomHeight=rs.MapRoomHeight;
            }
            worldDirtyMap=snap.DirtyMap;worldDirtyMapImage=snap.DirtyMapImage;
            worldSelectedRoom=string.IsNullOrWhiteSpace(snap.SelectedRoomName)?-1:worldRooms.FindIndex(r=>r.Name.Equals(snap.SelectedRoomName,StringComparison.OrdinalIgnoreCase));
            if(snap.MapBrushCaptured)WorldMapRestoreBrushUndoPixels(snap.MapBrushPixels,snap.MapBrushDelta);
            if(snap.MapPaintAreasCaptured)
            {
                WorldMapRestorePaintAreaUndoSnapshots(snap.MapPaintAreas,snap.SelectedPaintAreaId);
                if(!string.IsNullOrWhiteSpace(snap.SelectedPaintAreaId))worldSelectedRoom=-1;
            }
            if(snap.MapPaintAreaDeltaCaptured)WorldMapRestorePaintAreaUndoDelta(snap);
            // Save Map no longer destroys history. If the current authored map was saved after this
            // entry was created, undo/redo must become dirty so the restored state can be saved again.
            if(worldMapAutosavePreservedUndo){worldDirtyMap=true;worldDirtyMapImage=true;}
            WorldMapCancelPathBrush();WorldMapMarkPackedContentDirty();
            if(worldMapRenderedPreview)WorldMapForceRenderedRefreshAfterUndoRedo();
            // Map room position/layer/add-remove does not alter world topology. Do NOT call
            // WorldMapRefreshConnectionsFromTopology here: that parses all connection rooms and was
            // another region-size Ctrl+Z hitch. Existing cached topology uses the restored room positions.
            worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;
            return;
        }
        // Most World undo entries (creatures, lineage, layout metadata, etc.) do not change a
        // single rendered-map pixel. Detect that before replacing the room roster so Ctrl+Z does not
        // invalidate/re-render the giant HUD map just because some unrelated World state changed.
        bool mapVisualChanged=WorldUndoMapVisualStateDiffers(snap);
        bool topologyChanged=WorldUndoTopologyStateDiffers(snap);
        worldRooms.Clear();worldRoomByName.Clear();
        foreach(var saved in snap.RoomRoster)
        {
            var room=WorldCloneRoomForUndo(saved);if(room==null)continue;worldRooms.Add(room);worldRoomByName[room.Name]=room;
        }
        worldDeletedRooms.Clear();worldDeletedRooms.UnionWith(snap.DeletedRooms);
        foreach(var room in worldRooms)
        {
            if(!snap.Rooms.TryGetValue(room.Name,out var rs))continue;
            room.EditorPos=rs.EditorPos;
            room.LayoutLayer=Math.Clamp(rs.LayoutLayer,1,Math.Max(1,snap.LayoutLayerCount));
            room.MapEditorPos=rs.MapEditorPos;room.CanonMapPos=rs.CanonMapPos;room.DevMapPos=rs.DevMapPos;room.HasMapPos=rs.HasMapPos;room.HasDevMapPos=rs.HasDevMapPos;
            room.MapSubregion=rs.MapSubregion??string.Empty;room.MapRoomWidth=rs.MapRoomWidth;room.MapRoomHeight=rs.MapRoomHeight;room.OriginalMapLayer=rs.OriginalMapLayer;
            if(room.MapLayer!=rs.MapLayer){room.MapLayer=rs.MapLayer;WorldMapInvalidateDisplay(room);}
            room.Connections.Clear();
            if(rs.Connections!=null)room.Connections.AddRange(rs.Connections);
            room.WorldSourcePrefix=rs.WorldSourcePrefix??string.Empty;
        }
        worldDirtyLayout=snap.DirtyLayout;
        worldDirtyMap=snap.DirtyMap;worldDirtyMapImage=snap.DirtyMapImage;
        worldDirtyConnections=snap.DirtyConnections;
        worldDirtyConnectionRooms.Clear();worldDirtyConnectionRooms.UnionWith(snap.DirtyConnectionRooms);
        worldDirtyConditionalLinks=snap.DirtyConditionalLinks;worldConditionalLinks.Clear();foreach(var e in snap.ConditionalLinks){var c=WorldCloneConditionalLink(e);if(c!=null)worldConditionalLinks.Add(c);}
        worldLayoutLayerCount=Math.Clamp(snap.LayoutLayerCount,1,99);worldLayoutLayer=Math.Clamp(snap.LayoutLayer,0,worldLayoutLayerCount);worldLayoutLayerNames.Clear();foreach(var kv in snap.LayoutLayerNames)worldLayoutLayerNames[kv.Key]=kv.Value;
        worldExistingCreatureSpawns.Clear();foreach(var s in snap.ExistingCreatureSpawns){var c=WorldCloneCreatureSpawn(s);if(c!=null)worldExistingCreatureSpawns.Add(c);}
        worldPendingCreatureAdds.Clear();foreach(var s in snap.PendingCreatureAdds){var c=WorldCloneCreatureSpawn(s);if(c!=null)worldPendingCreatureAdds.Add(c);}
        worldPendingCreatureRemovals.Clear();foreach(var s in snap.PendingCreatureRemovals){var c=WorldCloneCreatureSpawn(s);if(c!=null)worldPendingCreatureRemovals.Add(c);}
        worldPendingLineageEdits.Clear();foreach(var e in snap.PendingLineageEdits){var c=WorldCloneLineageEdit(e);if(c!=null)worldPendingLineageEdits.Add(c);}
        worldNextPendingLineageId=Math.Max(1,snap.NextPendingLineageId);
        worldDirtyCreatures=snap.DirtyCreatures;
        worldCustomRegionSupportMod=true;
        worldSelectedRoom=string.IsNullOrWhiteSpace(snap.SelectedRoomName)?(worldRooms.Count>0?0:-1):worldRooms.FindIndex(r=>r.Name.Equals(snap.SelectedRoomName,StringComparison.OrdinalIgnoreCase));
        if(worldSelectedRoom<0&&worldRooms.Count>0)worldSelectedRoom=0;
        if(worldMapInitialized)
        {
            if(snap.MapBrushCaptured)WorldMapRestoreBrushUndoPixels(snap.MapBrushPixels,snap.MapBrushDelta);
            if(snap.MapPaintAreasCaptured)WorldMapRestorePaintAreaUndoSnapshots(snap.MapPaintAreas,snap.SelectedPaintAreaId);
            if(snap.MapPaintAreasCaptured&&!string.IsNullOrWhiteSpace(snap.SelectedPaintAreaId))worldSelectedRoom=-1;
        }
        else
        {
            if(snap.MapBrushCaptured)worldMapBrushModifiedRooms.Clear();
            if(snap.MapPaintAreasCaptured)WorldMapRestorePaintAreaUndoSnapshots(snap.MapPaintAreas,snap.SelectedPaintAreaId);
            if(snap.MapPaintAreasCaptured&&!string.IsNullOrWhiteSpace(snap.SelectedPaintAreaId))worldSelectedRoom=-1;
        }
        WorldMapCancelPathBrush();
        if(mapVisualChanged)
        {
            WorldMapMarkPackedContentDirty();
            if(worldMapAutosavePreservedUndo)
            {
                // A saved map only needs to become dirty again when this undo actually restored map
                // visuals/placement. Creature/lineage/layout-only Ctrl+Z leaves the resident map alone.
                worldDirtyMap=true;worldDirtyMapImage=true;
            }
            if(worldEditMode==WorldEditMode.Map&&worldMapRenderedPreview)WorldMapForceRenderedRefreshAfterUndoRedo();
        }
        if(topologyChanged)WorldMapRefreshConnectionsFromTopology();
        WorldCancelConnectionEdit();WorldCancelConditionalTargetPick("");
        worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;
        if(restoreExternalFiles)WorldUndoRestoreExternalFiles(snap);
        if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)worldUndoProjectResyncPending=true;
    }

    private static void WorldAddUndoEntry(WorldUndoEntry entry,bool clearRedo=true)
    {
        if(entry==null||entry.State==null)return;
        worldUndoHistory.Add(entry);
        if(worldUndoHistory.Count>WorldUndoHistoryLimit)
        {
            WorldUndoEntry oldest=worldUndoHistory[0];worldUndoHistory.RemoveAt(0);
            if(oldest?.State!=null&&!ReferenceEquals(oldest.State,worldAutoUndoBaseline)&&!WorldUndoSnapshotReferencedInHistory(oldest.State))WorldUndoDisposeEntry(oldest);
        }
        if(clearRedo)WorldUndoDisposeEntryList(worldRedoHistory);
    }

    private static bool WorldUndoAnyContinuousActionActive()
    {
        bool active=worldDraggingRoom||worldMapBrushPainting||worldMapPaintAreaActiveHandle!=-1;
        // A few World actions are completed from dialogs/file pickers. Do not let an ImGui context
        // query turn history registration itself into a runtime failure if one of those callbacks fires
        // between frames.
        try{active|=ImGui.IsAnyItemActive();}catch{}
        return active;
    }

    private static void WorldMarkExplicitUndoCaptured()
    {
        worldAutoUndoCapturedThisFrame=true;
        if(WorldUndoAnyContinuousActionActive())worldAutoUndoContinuousGroup=true;
    }

    private static void WorldPushDeleteRoomUndo(string roomName,string customLabel=null)
    {
        if(string.IsNullOrWhiteSpace(roomName))return;
        string label=string.IsNullOrWhiteSpace(customLabel)?$"Delete room {roomName}":customLabel;
        // Delete is rare and destructive, so unlike ordinary edits it captures the relevant on-disk
        // files too. This keeps Ctrl+Z valid even after project action-boundary autosave has already
        // removed the world/map/lock rows and physical room family.
        WorldUndoSnapshot snap=WorldCaptureUndoSnapshot(label,false,null,true,false);
        if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
            WorldUndoCaptureExternalFiles(snap,ProjectRoomDeletionExternalFiles(currentProject,roomName));
        else WorldUndoCaptureExternalFiles(snap);
        WorldAddUndoEntry(new WorldUndoEntry
        {
            Label=label,State=snap,ProjectRoomDeleteName=roomName,
            ProjectRoomDeleteState=currentProject!=null?ProjectCaptureRoomDeleteUndoState(currentProject,roomName):null,
            ProjectRoomDeleteMapDrafts=WorldMapCaptureDeletedRoomDrafts(roomName)
        });
        WorldMarkExplicitUndoCaptured();
    }

    private static void WorldPushUndo(string label)
    {
        if(worldRooms.Count==0&&string.IsNullOrWhiteSpace(worldFilePath))return;
        // Generic World edits do not own the huge rendered-map pixel payload. Map painting/paint
        // areas already use WorldPushMapUndo/WorldPushMapBulkUndo, which capture exactly the heavy
        // data they need. Keeping it out here prevents every lineage/creature Ctrl+Z from cloning and
        // restoring the complete rendered map.
        WorldAddUndoEntry(new WorldUndoEntry{Label=label??"World edit",State=WorldCaptureUndoSnapshot(label,false,null,false)});
        WorldMarkExplicitUndoCaptured();
    }

    private static void WorldPushRenameUndo(string label,string oldName,string newName)
    {
        if(string.IsNullOrWhiteSpace(oldName)||string.IsNullOrWhiteSpace(newName)||oldName.Equals(newName,StringComparison.Ordinal))return;
        WorldAddUndoEntry(new WorldUndoEntry
        {
            Label=label??($"Rename {oldName} -> {newName}"),State=WorldCaptureUndoSnapshot(label,false,null,false),
            RenameFrom=oldName,RenameTo=newName
        });
        WorldMarkExplicitUndoCaptured();
    }

    private static void WorldPushMapUndo(string label,WorldRoom room=null)
    {
        if(worldRooms.Count==0)return;
        string roomName=room?.Name??string.Empty;
        WorldAddUndoEntry(new WorldUndoEntry{Label=label??"Map edit",State=WorldCaptureUndoSnapshot(label,true,roomName)});
        WorldMarkExplicitUndoCaptured();
    }

    private static void WorldPushMapBulkUndo(string label)
    {
        if(worldRooms.Count==0)return;
        WorldAddUndoEntry(new WorldUndoEntry{Label=label??"Bulk map edit",State=WorldCaptureUndoSnapshot(label,true,"*")});
        WorldMarkExplicitUndoCaptured();
    }

    private static void WorldReplayRenameForHistory(WorldUndoEntry entry,bool undo)
    {
        if(entry==null||string.IsNullOrWhiteSpace(entry.RenameFrom)||string.IsNullOrWhiteSpace(entry.RenameTo))return;
        string from=undo?entry.RenameTo:entry.RenameFrom,to=undo?entry.RenameFrom:entry.RenameTo;
        if(!worldRoomByName.TryGetValue(from,out var room)||room==null)return;
        bool? targetIsGate=null;
        try
        {
            WorldRoom desired=entry.State?.RoomRoster?.FirstOrDefault(x=>x!=null&&x.Name.Equals(to,StringComparison.OrdinalIgnoreCase));
            if(desired!=null)targetIsGate=WorldIsGate(desired);
        }
        catch{}
        try{WorldRenameRoomModel(room,to,targetIsGate);}
        catch(Exception ex){Log($"WORLD history rename replay failed {from} -> {to}: {ex}");}
    }

    private static void WorldEnsureHistoryTimeline(WorldUndoSnapshot state)
    {
        if(state==null||string.IsNullOrWhiteSpace(state.SelectedTimeline))return;
        string current=string.IsNullOrWhiteSpace(worldSelectedTimeline)?"NULL":worldSelectedTimeline;
        if(current.Equals(state.SelectedTimeline,StringComparison.OrdinalIgnoreCase))return;
        // History belongs to the campaign/timeline where the edit happened. Switch back to that
        // in-memory draft before capturing the opposite state, then apply the snapshot there.
        WorldSetSelectedTimeline(state.SelectedTimeline);
    }

    private static WorldUndoEntry WorldCaptureOppositeEntry(WorldUndoEntry source)
    {
        if(source==null)return null;
        IEnumerable<string> externalPaths=source.State?.ExternalFiles?.Keys;
        WorldUndoSnapshot state;
        if(source.State?.MapPaintAreaDeltaCaptured==true)
        {
            // Paint Area history is object-local. Capture the current version (or absence) of the
            // exact same area so redo stays O(area pixels), not O(all region paint areas).
            state=WorldCaptureUndoSnapshot(source.Label,source.State.MapOnly,source.State.MapRoomName,false,false);
            state.MapPaintAreaDeltaCaptured=true;state.MapPaintAreaDeltaId=source.State.MapPaintAreaDeltaId;state.MapPaintAreaDeltaCapturePixels=source.State.MapPaintAreaDeltaCapturePixels;
            WorldMapPaintArea area=worldMapPaintAreas.FirstOrDefault(a=>a!=null&&a.Id.Equals(state.MapPaintAreaDeltaId,StringComparison.OrdinalIgnoreCase));
            state.MapPaintAreaDeltaExists=area!=null;
            if(area!=null)state.MapPaintAreaDelta=WorldMapCapturePaintAreaUndoSnapshot(area,state.MapPaintAreaDeltaCapturePixels);
            state.SelectedPaintAreaId=WorldMapSelectedPaintAreaId();
        }
        else if(source.State?.MapBrushDelta==true)
        {
            // Brush history is a room-local delta. Capture only the exact room bitmaps touched by
            // that stroke/bucket; do not clone every previously painted room or every paint area.
            state=WorldCaptureUndoSnapshot(source.Label,source.State.MapOnly,source.State.MapRoomName,false,false);
            state.MapBrushCaptured=true;state.MapBrushDelta=true;
            foreach(var kv in WorldMapCaptureBrushUndoPixels(source.State.MapBrushPixels.Keys))state.MapBrushPixels[kv.Key]=kv.Value;
        }
        else
        {
            bool heavy=source.State?.MapBrushCaptured??true;
            state=WorldCaptureUndoSnapshot(source.Label,source.State?.MapOnly??false,source.State?.MapRoomName,heavy,false);
        }
        if(externalPaths!=null)WorldUndoCaptureExternalFiles(state,externalPaths.ToArray());
        return new WorldUndoEntry
        {
            Label=source.Label,State=state,RenameFrom=source.RenameFrom,RenameTo=source.RenameTo,
            ProjectRoomDeleteName=source.ProjectRoomDeleteName,
            ProjectRoomDeleteState=!string.IsNullOrWhiteSpace(source.ProjectRoomDeleteName)&&currentProject!=null
                ?ProjectCaptureRoomDeleteUndoState(currentProject,source.ProjectRoomDeleteName):null,
            ProjectRoomDeleteMapDrafts=!string.IsNullOrWhiteSpace(source.ProjectRoomDeleteName)
                ?WorldMapCaptureDeletedRoomDrafts(source.ProjectRoomDeleteName):null
        };
    }

    private static void WorldUndo()
    {
        if(worldUndoHistory.Count==0){worldStatus="Nothing to undo.";return;}
        // History restores authored content only. It must never change the editor presentation the
        // user is currently looking at. In particular, Ctrl+Z with Rendered Map active used to fall
        // back to the simple/geometry map after some timeline/map restores.
        WorldEditMode preservedEditMode=worldEditMode;
        WorldRoomPreviewMode preservedRoomPreviewMode=worldPreviewMode;
        bool preserveRenderedMap=preservedEditMode==WorldEditMode.Map&&worldMapRenderedPreview;
        int i=worldUndoHistory.Count-1;WorldUndoEntry entry=worldUndoHistory[i];worldUndoHistory.RemoveAt(i);
        WorldEnsureHistoryTimeline(entry.State);
        WorldUndoEntry opposite=WorldCaptureOppositeEntry(entry);if(opposite!=null){worldRedoHistory.Add(opposite);if(worldRedoHistory.Count>WorldUndoHistoryLimit){WorldUndoEntry oldest=worldRedoHistory[0];worldRedoHistory.RemoveAt(0);if(oldest?.State!=null&&!ReferenceEquals(oldest.State,worldAutoUndoBaseline)&&!WorldUndoSnapshotReferencedInHistory(oldest.State))WorldUndoDisposeEntry(oldest);}}
        worldAutoUndoSuppressThisFrame=true;
        WorldReplayRenameForHistory(entry,true);
        bool roomDeleteHistory=!string.IsNullOrWhiteSpace(entry.ProjectRoomDeleteName);
        if(roomDeleteHistory)
        {
            // A deleted room's files/payloads must exist before the World snapshot rebuilds topology/map
            // state. Restoring the room model first let map refresh touch a RoomTxtPath that was still gone.
            if(currentProject!=null)ProjectRestoreRoomDeleteUndoState(currentProject,entry.ProjectRoomDeleteState);
            WorldUndoRestoreExternalFiles(entry.State);
        }
        WorldRestoreUndoSnapshot(entry.State,!roomDeleteHistory);
        if(roomDeleteHistory)
            WorldMapRestoreDeletedRoomDrafts(entry.ProjectRoomDeleteName,entry.ProjectRoomDeleteMapDrafts);
        worldEditMode=preservedEditMode;worldPreviewMode=preservedRoomPreviewMode;
        if(preserveRenderedMap)WorldMapKeepRenderedPreviewAfterHistory();
        else if(preservedRoomPreviewMode==WorldRoomPreviewMode.Rendered&&worldEditMode!=WorldEditMode.Map)WorldBeginRenderedWarmup();
        WorldAutoUndoSyncBaseline();
        WorldUndoDisposeEntry(entry);
        worldStatus="Undo: "+entry.Label;
    }

    private static void WorldRedo()
    {
        if(worldRedoHistory.Count==0){worldStatus="Nothing to redo.";return;}
        WorldEditMode preservedEditMode=worldEditMode;
        WorldRoomPreviewMode preservedRoomPreviewMode=worldPreviewMode;
        bool preserveRenderedMap=preservedEditMode==WorldEditMode.Map&&worldMapRenderedPreview;
        int i=worldRedoHistory.Count-1;WorldUndoEntry entry=worldRedoHistory[i];worldRedoHistory.RemoveAt(i);
        WorldEnsureHistoryTimeline(entry.State);
        WorldUndoEntry opposite=WorldCaptureOppositeEntry(entry);if(opposite!=null){worldUndoHistory.Add(opposite);if(worldUndoHistory.Count>WorldUndoHistoryLimit){WorldUndoEntry oldest=worldUndoHistory[0];worldUndoHistory.RemoveAt(0);if(oldest?.State!=null&&!ReferenceEquals(oldest.State,worldAutoUndoBaseline)&&!WorldUndoSnapshotReferencedInHistory(oldest.State))WorldUndoDisposeEntry(oldest);}}
        worldAutoUndoSuppressThisFrame=true;
        WorldReplayRenameForHistory(entry,false);
        bool roomDeleteHistory=!string.IsNullOrWhiteSpace(entry.ProjectRoomDeleteName);
        if(roomDeleteHistory)
        {
            if(currentProject!=null)ProjectRestoreRoomDeleteUndoState(currentProject,entry.ProjectRoomDeleteState);
            WorldUndoRestoreExternalFiles(entry.State);
        }
        WorldRestoreUndoSnapshot(entry.State,!roomDeleteHistory);
        if(roomDeleteHistory)
            WorldMapRestoreDeletedRoomDrafts(entry.ProjectRoomDeleteName,entry.ProjectRoomDeleteMapDrafts);
        worldEditMode=preservedEditMode;worldPreviewMode=preservedRoomPreviewMode;
        if(preserveRenderedMap)WorldMapKeepRenderedPreviewAfterHistory();
        else if(preservedRoomPreviewMode==WorldRoomPreviewMode.Rendered&&worldEditMode!=WorldEditMode.Map)WorldBeginRenderedWarmup();
        WorldAutoUndoSyncBaseline();
        WorldUndoDisposeEntry(entry);
        worldStatus="Redo: "+entry.Label;
    }

    private static void WorldClearUndoHistory()
    {
        WorldUndoSnapshot baseline=worldAutoUndoBaseline;
        // Dispose each history-owned spill before dropping references. The baseline can also be the
        // state currently registered by the auto-undo safety net, so dispose it only once.
        var snapshots=new HashSet<WorldUndoSnapshot>();
        foreach(var e in worldUndoHistory)if(e?.State!=null)snapshots.Add(e.State);
        foreach(var e in worldRedoHistory)if(e?.State!=null)snapshots.Add(e.State);
        if(baseline!=null)snapshots.Add(baseline);
        foreach(var snap in snapshots)WorldUndoDisposeSnapshot(snap);
        worldUndoHistory.Clear();worldRedoHistory.Clear();worldDragUndoCaptured=false;worldMapAutosavePreservedUndo=false;
        worldAutoUndoBaseline=null;worldAutoUndoBaselineFingerprint=0;worldAutoUndoCapturedThisFrame=false;worldAutoUndoSuppressThisFrame=false;worldAutoUndoContinuousGroup=false;worldUndoProjectResyncPending=false;
        try{if(Directory.Exists(worldUndoSpillRoot))Directory.Delete(worldUndoSpillRoot,true);}catch{}
    }

    private static ulong WorldUndoHashString(ulong hash,string value)
    {
        const ulong prime=1099511628211UL;value??=string.Empty;
        for(int i=0;i<value.Length;i++){hash^=value[i];hash*=prime;}
        hash^=0xFF;return hash*prime;
    }

    private static ulong WorldUndoHashInt(ulong hash,int value)
    {
        unchecked
        {
            hash=WorldUndoHashString(hash,value.ToString(System.Globalization.CultureInfo.InvariantCulture));return hash;
        }
    }

    private static ulong WorldUndoHashFloat(ulong hash,float value)=>WorldUndoHashInt(hash,BitConverter.SingleToInt32Bits(value));
    private static ulong WorldUndoHashBool(ulong hash,bool value)=>WorldUndoHashInt(hash,value?1:0);
    private static ulong WorldUndoHashVector2(ulong hash,Vector2 value){hash=WorldUndoHashFloat(hash,value.X);return WorldUndoHashFloat(hash,value.Y);}

    private static ulong WorldUndoFingerprintCreature(ulong h,WorldCreatureSpawn s)
    {
        if(s==null)return WorldUndoHashString(h,"<null>");
        h=WorldUndoHashString(h,s.Room);h=WorldUndoHashInt(h,s.DenNode);h=WorldUndoHashString(h,s.Type);h=WorldUndoHashString(h,s.RawType);h=WorldUndoHashString(h,s.SpawnData);
        h=WorldUndoHashInt(h,s.Amount);h=WorldUndoHashBool(h,s.EditableSimple);h=WorldUndoHashBool(h,s.Lineage);h=WorldUndoHashString(h,s.SourcePrefix);
        h=WorldUndoHashInt(h,s.SourceLineIndex);h=WorldUndoHashInt(h,s.LineageStageIndex);h=WorldUndoHashInt(h,s.LineageStageCount);h=WorldUndoHashFloat(h,s.LineageChance);
        h=WorldUndoHashInt(h,s.LineageGroupId);h=WorldUndoHashBool(h,s.PendingLineageStage);return h;
    }

    private static ulong WorldComputeUndoFingerprint()
    {
        ulong h=1469598103934665603UL;
        h=WorldUndoHashInt(h,worldRooms.Count);
        foreach(var room in worldRooms)
        {
            if(room==null){h=WorldUndoHashString(h,"<null-room>");continue;}
            h=WorldUndoHashString(h,room.Name);h=WorldUndoHashString(h,room.Flags);h=WorldUndoHashString(h,room.WorldSourcePrefix);h=WorldUndoHashInt(h,room.WorldSourceLineIndex);h=WorldUndoHashString(h,room.RoomTxtPath);
            h=WorldUndoHashVector2(h,room.EditorPos);h=WorldUndoHashInt(h,room.LayoutLayer);h=WorldUndoHashVector2(h,room.MapEditorPos);h=WorldUndoHashVector2(h,room.CanonMapPos);h=WorldUndoHashVector2(h,room.DevMapPos);
            h=WorldUndoHashBool(h,room.HasMapPos);h=WorldUndoHashBool(h,room.HasDevMapPos);h=WorldUndoHashInt(h,room.MapLayer);h=WorldUndoHashInt(h,room.OriginalMapLayer);h=WorldUndoHashString(h,room.MapSubregion);
            h=WorldUndoHashInt(h,room.MapRoomWidth);h=WorldUndoHashInt(h,room.MapRoomHeight);h=WorldUndoHashInt(h,room.Connections.Count);foreach(string c in room.Connections)h=WorldUndoHashString(h,c);
            // 0.3.537 timeline resolver keeps every authored ROOMS variant behind one physical card.
            // Include that hidden authored state in the global safety-net fingerprint too, otherwise
            // a variant/prefix-only edit could escape Ctrl+Z even though the full snapshot preserves it.
            h=WorldUndoHashInt(h,room.ActiveAuthoredVariant);h=WorldUndoHashBool(h,room.HasActiveWorldVariant);h=WorldUndoHashInt(h,room.AuthoredVariants.Count);
            foreach(var v in room.AuthoredVariants)
            {
                if(v==null){h=WorldUndoHashString(h,"<null-variant>");continue;}
                h=WorldUndoHashString(h,v.SourcePrefix);h=WorldUndoHashInt(h,v.SourceLineIndex);h=WorldUndoHashString(h,v.Flags);h=WorldUndoHashInt(h,v.Connections.Count);foreach(string c in v.Connections)h=WorldUndoHashString(h,c);
            }
        }
        foreach(string name in worldDeletedRooms.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))h=WorldUndoHashString(h,name);
        h=WorldUndoHashInt(h,worldLayoutLayerCount);foreach(var kv in worldLayoutLayerNames.OrderBy(x=>x.Key)){h=WorldUndoHashInt(h,kv.Key);h=WorldUndoHashString(h,kv.Value);}
        h=WorldUndoHashInt(h,worldConditionalLinks.Count);foreach(var e in worldConditionalLinks){if(e==null)continue;h=WorldUndoHashInt(h,(int)e.Kind);h=WorldUndoHashString(h,e.Slugcats);h=WorldUndoHashString(h,e.RoomName);h=WorldUndoHashString(h,e.Target);h=WorldUndoHashString(h,e.Destination);h=WorldUndoHashString(h,e.SourcePrefix);}
        h=WorldUndoHashInt(h,worldExistingCreatureSpawns.Count);foreach(var c in worldExistingCreatureSpawns)h=WorldUndoFingerprintCreature(h,c);
        h=WorldUndoHashInt(h,worldPendingCreatureAdds.Count);foreach(var c in worldPendingCreatureAdds)h=WorldUndoFingerprintCreature(h,c);
        h=WorldUndoHashInt(h,worldPendingCreatureRemovals.Count);foreach(var c in worldPendingCreatureRemovals)h=WorldUndoFingerprintCreature(h,c);
        h=WorldUndoHashInt(h,worldPendingLineageEdits.Count);foreach(var e in worldPendingLineageEdits){if(e==null)continue;h=WorldUndoHashInt(h,e.SourceLineIndex);h=WorldUndoHashInt(h,e.StageIndex);h=WorldUndoHashBool(h,e.Remove);h=WorldUndoHashBool(h,e.ChanceChanged);h=WorldUndoHashFloat(h,e.Chance);h=WorldUndoHashBool(h,e.PrefixChanged);h=WorldUndoHashString(h,e.SourcePrefix);h=WorldUndoHashBool(h,e.SpawnDataChanged);h=WorldUndoHashString(h,e.SpawnData);}
        h=WorldUndoHashInt(h,worldNextPendingLineageId);
        h=WorldUndoHashInt(h,worldMapPaintAreas.Count);foreach(var area in worldMapPaintAreas){if(area==null)continue;h=WorldUndoHashString(h,area.Id);h=WorldUndoHashVector2(h,area.EditorCenter);h=WorldUndoHashInt(h,area.Width);h=WorldUndoHashInt(h,area.Height);h=WorldUndoHashInt(h,area.Layer);}
        return h;
    }

    private static string WorldAutoUndoLabel()
        => worldEditMode switch{WorldEditMode.Map=>"Map edit",WorldEditMode.Creatures=>"Creature edit",_=>"World Editor action"};

    private static void WorldAutoUndoSyncBaseline()
    {
        WorldUndoSnapshot old=worldAutoUndoBaseline;
        if(string.IsNullOrWhiteSpace(worldFilePath)&&worldRooms.Count==0)
        {
            worldAutoUndoBaseline=null;worldAutoUndoBaselineFingerprint=0;
            if(old!=null&&!WorldUndoSnapshotReferencedInHistory(old))WorldUndoDisposeSnapshot(old);
            return;
        }
        worldAutoUndoBaseline=WorldCaptureUndoSnapshot("World Editor baseline",false,null,false,true);
        worldAutoUndoBaselineFingerprint=WorldComputeUndoFingerprint();
        if(old!=null&&!ReferenceEquals(old,worldAutoUndoBaseline)&&!WorldUndoSnapshotReferencedInHistory(old))WorldUndoDisposeSnapshot(old);
    }

    private static bool WorldAutoUndoUserActionStarting()
    {
        // Do not clone the complete region merely because the World Editor became visible. Build the
        // generic safety-net baseline immediately before actual input instead. Explicit WorldPush*
        // actions (including Delete Room) already capture their own exact pre-action state.
        return ImGui.IsMouseClicked(ImGuiMouseButton.Left)||ImGui.IsMouseClicked(ImGuiMouseButton.Right)||ImGui.IsMouseClicked(ImGuiMouseButton.Middle);
    }

    private static void WorldAutoUndoBeginFrame()
    {
        worldAutoUndoCapturedThisFrame=false;worldAutoUndoSuppressThisFrame=false;
        if(worldAutoUndoBaseline==null&&(worldRooms.Count>0||!string.IsNullOrWhiteSpace(worldFilePath)))
        {
            if(!WorldAutoUndoUserActionStarting())return;
            WorldAutoUndoSyncBaseline();
        }
    }

    private static void WorldAutoUndoEndFrame()
    {
        if(worldAutoUndoSuppressThisFrame){worldAutoUndoSuppressThisFrame=false;return;}
        if(worldAutoUndoBaseline==null)return;

        ulong current=WorldComputeUndoFingerprint();
        bool active=WorldUndoAnyContinuousActionActive();
        bool changed=current!=worldAutoUndoBaselineFingerprint;

        if(changed&&!worldAutoUndoCapturedThisFrame&&!worldAutoUndoContinuousGroup)
        {
            // Generic safety-net path: whatever changed this frame did not have an explicit WorldPush*.
            // The baseline is the exact pre-action state.
            WorldAddUndoEntry(new WorldUndoEntry{Label=WorldAutoUndoLabel(),State=worldAutoUndoBaseline});
            worldAutoUndoCapturedThisFrame=true;
        }

        if(changed&&active)
        {
            // Keep the ORIGINAL pre-action baseline while a drag/text edit/slider remains active. This
            // makes the whole gesture one Ctrl+Z step and avoids cloning the region / reading project
            // files every frame. The baseline is refreshed once the gesture ends.
            worldAutoUndoContinuousGroup=true;
            return;
        }

        if(changed||worldAutoUndoContinuousGroup)WorldAutoUndoSyncBaseline();
        if(!active)worldAutoUndoContinuousGroup=false;
    }

    // Saves/autosaves are persistence boundaries, not history boundaries. Refresh only the current
    // observer baseline after they rewrite source files; older undo entries intentionally keep their
    // pre-action file snapshots so Ctrl+Z can reverse an already-autosaved edit.
    private static void WorldUndoRefreshBaselineAfterSave(bool force=false)
    {
        if(worldProjectAutosaveBusy&&!force)return;
        // Action-boundary save runs before any new input in the same frame. If authored memory still
        // matches the observer baseline, only the on-disk bytes changed: refresh those bytes in place
        // instead of cloning every room/variant/creature a second time.
        if(worldAutoUndoBaseline!=null)
        {
            ulong current=WorldComputeUndoFingerprint();
            if(current==worldAutoUndoBaselineFingerprint)
            {
                WorldUndoDisposeExternalFiles(worldAutoUndoBaseline);
                WorldUndoCaptureExternalFiles(worldAutoUndoBaseline);
                return;
            }
        }
        WorldAutoUndoSyncBaseline();
    }

    private static void WorldHandleModeAndMapShortcuts()
    {
        ImGuiIOPtr io=ImGui.GetIO();if(io.WantTextInput||!string.IsNullOrEmpty(keybindCaptureId)||prefs==null)return;
        if(KeybindPressed(prefs.KeyWorldModeLayout)){WorldSetEditMode(WorldEditMode.Layout);shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyWorldModeMap)){WorldSetEditMode(WorldEditMode.Map);shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyWorldModeCreatures)){WorldSetEditMode(WorldEditMode.Creatures);shortcutConsumedThisFrame=true;return;}
        if(worldEditMode!=WorldEditMode.Map)return;
        if(KeybindPressed(prefs.KeyWorldMapToggleView))
        {
            worldMapEditorView=worldMapEditorView==WorldMapEditorView.Canon?WorldMapEditorView.Dev:WorldMapEditorView.Canon;worldFitPending=true;worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldStatus=worldMapEditorView==WorldMapEditorView.Canon?"Map view: Canon.":"Map view: Dev.";shortcutConsumedThisFrame=true;return;
        }
        if(KeybindPressed(prefs.KeyWorldMapBrushMode))
        {
            if(!worldMapRenderedPreview)WorldMapSetRenderedPreview(true);worldMapBrushMode=!worldMapBrushMode;if(!worldMapBrushMode)WorldMapCancelPathBrush();worldStatus=worldMapBrushMode?"Map brush mode enabled.":"Map brush mode disabled.";shortcutConsumedThisFrame=true;return;
        }
        if(!worldMapBrushMode)return;
        if(KeybindPressed(prefs.KeyWorldMapMaterialPrevious)){WorldMapCycleBrushMaterial(-1);shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyWorldMapMaterialNext)){WorldMapCycleBrushMaterial(1);shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyWorldMapShapePrevious)){WorldMapCycleBrushShape(-1);shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyWorldMapShapeNext)){WorldMapCycleBrushShape(1);shortcutConsumedThisFrame=true;return;}
    }

    private static void WorldHandleUndoRedoShortcuts()
    {
        ImGuiIOPtr io=ImGui.GetIO();if(io.WantTextInput||!string.IsNullOrEmpty(keybindCaptureId)||prefs==null)return;
        if(KeybindPressed(prefs.KeyRedo)){WorldRedo();shortcutConsumedThisFrame=true;return;}
        if(KeybindPressed(prefs.KeyUndo)){WorldUndo();shortcutConsumedThisFrame=true;return;}
        if(worldEditMode==WorldEditMode.Map)
        {
            if(KeybindPressed(prefs.KeyCopy)){WorldMapCopySelection();shortcutConsumedThisFrame=true;return;}
            if(KeybindPressed(prefs.KeyPaste)){WorldMapPasteSelection();shortcutConsumedThisFrame=true;return;}
        }
    }
}
