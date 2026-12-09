using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ImGuiNET;
using Rain_Editor_Xtreme;
using Rectangle = System.Drawing.Rectangle;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.612 - Keep the 0.3.611 gate-only MapPage-compatible bake, but restore the rendered-map
    // endpoint transform used by Rain World's HUD map. DevInterface saves integer node tile positions,
    // while HUD.Map.RoomToMapPos treats those as continuous room coordinates; packed rendered-map Y
    // is therefore h-y, not h-1-y. The 0.3.611 texel-center correction shifted every authored gate.
    // 0.3.611 - Gate Connection baking now mirrors DevInterface.MapPage: reciprocal runtime slot ->
    // Room.LocalCoordinateOfNode/ShortcutLeadingToNode entrance. Missing cached shortcut metadata is
    // recovered from the shortcut graph without ever falling back to the internal RoomExit node.
    // 0.3.610 - 0.3.608/609 general connection resolver changes were fully rolled back to the
    // last stable 0.3.607 map path. Gate-only topology is appended in an isolated post-pass: normal
    // shortcut endpoints, viewport/camera conversion and Rendered/Canon coordinates are untouched.
    // 0.3.604 - Rendered Map navigation is GPU-only while the viewport is moving; CPU shader rebakes
    // are deferred until the camera settles. Exact packed->HUD point projection is cached, and the
    // CPU fallback uses radial/sine LUTs plus a bounded render budget so large maps stay interactive.
    // 0.3.529 - Huge-region editing no longer touches a full-size GDI+ packed bitmap for local edits;
    // dirty rectangles are rebuilt in small scratch bitmaps and copied directly into the packed int[] cache.
    // Map action autosave also avoids full-region PNG synchronization and redundant paint-area snapshots.
    // 0.3.525 - Rendered Map undo reaches World history even when an InvisibleButton is active, and
    // huge-region refreshes reuse a persistent packed-map cache with dirty-rectangle recomposition.
    // 0.3.520 - Rendered-map authoring uses an open workspace: paint areas are no longer clamped to
    // room-derived packed bounds. Vanilla-safe positive-side texture growth is automatic, while
    // negative-side coordinates remain preserved in the authoring sidecar instead of snapping back.
    // 0.3.519 - Rendered Map authoring stays interactive: rooms can be selected/moved directly in
    // the HUD preview, and editor-only paint areas provide movable/resizable support canvases for
    // filling gaps without ever compositing above real room texels. Paint areas persist in a map-sidecar.
    // 0.3.518 - Undo/redo now hard-invalidates the rendered HUD snapshot at the map-canvas safe point,
    // so restored Canon/layer/brush state is visible immediately instead of leaving stale GPU pixels.
    // 0.3.517 - Map brush respects vanilla packed-material channels (Water/Dry), adds a fast
    // flood-fill bucket, throttles expensive live HUD rerenders during strokes, and projects
    // connection endpoints through World.LoadMapConfig lower-left normalization + HUD.Map.RoomToMapPos.
    // 0.3.564 - Rendered Map navigation keeps a resident supersampled GPU LOD window: zoom/pan
    // stay GPU-only until coverage or pixel density requires an immediate exact shader rebase. Full
    // rebases render into the persistent pixel buffer and upload directly, avoiding Bitmap/copy churn.
    // 0.3.557 - Navigation uses an immediate GPU transform and a one-frame quiet rebase instead of
    // a 120-180ms timer; zoom-out stays canonical while zoom-in regains crisp shader detail immediately.
    // 0.3.510 - Rendered preview navigation is now sampled in the shader instead of scaling a
    // cached whole-map screenshot. Remote rooms are re-rendered at full viewport density after
    // zoom/pan settles, with a capped 2x internal supersample for clean large-region inspection.
    // 0.3.505 - Map authoring now has an explicit Rendered preview toggle. OFF keeps the map editor
    // clean and editable; ON uses the HUD.Map path. The editor canvas uses the requested #343639
    // neutral background so encoded/white map graphics remain readable.
    // 0.3.504 - HUD-map packing now uses actual room TXT dimensions (AbstractRoom.size), exactly like HUD.Map.
    // Stale map row/image-meta sizes force an isolated repack so the player marker stays on the drawn room.
    // 0.3.503 - Map connections use the real RoomExit shortcut endpoints in Canon/Dev and HUD views.
    // Dirty HUD-map layers are recomposited from isolated room texels so overlapping vanilla rooms
    // reveal/erase correctly instead of carrying fragments of neighboring rooms when dragged.
    // 0.3.363 - Live dirty preview now patches only moved/re-layered rooms over the exact authored PNG.
    // Untouched rooms remain byte-for-byte from the original map image instead of being globally re-cropped/repacked.
    // 0.3.362 - Dirty Map preview now repacks into the authored PNG canvas instead of recomputing
    // the packing origin/extent on every mouse delta. This keeps every untouched room, connection,
    // hit target and HUD projection stable while one room is dragged. Save Map still performs the
    // canonical MapRenderOutput-style full bounds rebuild.
    // 0.3.361 - Map-mode interaction is depth-selective: only rooms on the currently focused HUD layer can hover/select/drag.
    // 0.3.359 - Timeline switching no longer requires saving the HUD map. Unsaved map position/layer edits are kept as per-map in-memory drafts and restored when returning to that timeline.
    // 0.3.358 - Map mode now renders the HUD map as three whole-map sprites, like HUD.Map.
    // No World Editor room cards/geometry are used as the visible map. Room hitboxes are editor-only and invisible
    // until hovered/selected. This also defers GPU texture replacement to the next canvas draw, preventing
    // Veldrid.ImGui stale-binding crashes when changing the focused map layer from the right panel.
    // 0.3.357 - Compile hotfix: corrected local-function expression-body syntax in static HUD map shader preview.
    // 0.3.356 - Rain World HUD Map edit mode. Canonical map positions/layers live here, not in Layout.
    // The source room texels are cropped from the authored map_XX.png using DevInterface.MapRenderOutput's
    // exact packing math (MiniMap CanonView scale=3, 10px padding, three vertical layer slices).
    private enum WorldMapEditorView { Canon, Dev }
    private enum WorldMapOverlayMode { Normal, Layers, Subregions }
    private enum WorldMapBrushShape { Circle, Square, Path, Bucket }
    private enum WorldMapBrushMaterial { Air, Floor, Solid, Water, Dry }

    private sealed class WorldMapConnection
    {
        public string RoomA=string.Empty,RoomB=string.Empty;
        public Vector2 PosA,PosB;
        public int DirA,DirB;
    }

    private sealed class WorldMapRoomTexture : IDisposable
    {
        public Bitmap Encoded;
        public bool FromOriginalPng;
        public void Dispose(){try{Encoded?.Dispose();}catch{}Encoded=null;}
    }

    private sealed class WorldMapPaintArea : IDisposable
    {
        public string Id=Guid.NewGuid().ToString("N");
        public Vector2 EditorCenter;
        public int Width=32;
        public int Height=20;
        public int Layer;
        public Bitmap Encoded;
        public void Dispose(){try{Encoded?.Dispose();}catch{}Encoded=null;}
    }

    private sealed class WorldMapPaintAreaDto
    {
        public string Id { get; set; }=string.Empty;
        public float CenterX { get; set; }
        public float CenterY { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int Layer { get; set; }
        public int[] Pixels { get; set; }=Array.Empty<int>();
    }

    private sealed class WorldMapPaintAreaFile
    {
        public int Version { get; set; }=1;
        public List<WorldMapPaintAreaDto> Areas { get; set; }=new();
    }

    private sealed class WorldMapPaintAreaSnapshot
    {
        public string Id=string.Empty;
        public Vector2 EditorCenter;
        public int Width;
        public int Height;
        public int Layer;
        public WorldMapUndoPixels Pixels;
    }

    private sealed class WorldMapUndoPixels
    {
        public int Width;
        public int Height;
        public int[] Pixels=Array.Empty<int>();
    }

    private sealed class WorldMapClipboardPayload
    {
        public Vector2 EditorCenter;
        public int Width;
        public int Height;
        public int Layer;
        public WorldMapUndoPixels Pixels;
        public string Label=string.Empty;
    }

    private static WorldMapClipboardPayload worldMapClipboard;
    // Project action-boundary saves persist the map to disk without invalidating the live undo
    // baseline. Undo/redo then marks the map dirty again so the project autosave writes the restored
    // state back out instead of leaving disk one action ahead of the editor.
    private static bool worldMapAutosavePreservedUndo;
    // Project autosave no longer recompresses the complete map PNG at every action boundary. Track a
    // cheap edit revision so the project can persist TXT/sidecars once per completed action while
    // leaving the expensive canonical PNG pending for explicit Save Map / Save Project.
    private static int worldMapEditRevision;
    private static int worldMapAutosavedRevision;
    private static readonly HashSet<string> worldMapProjectAutosaveDirtyRoomPixels=new(StringComparer.OrdinalIgnoreCase);
    private static bool worldMapPaintAreasAutosaveDirty;

    // Brush undo is captured as a per-stroke delta. The old path snapshotted every room ever painted
    // and every paint area twice (once for undo, once for redo), which made Ctrl+Z scale with total
    // painted map size instead of the last gesture.
    private static WorldUndoSnapshot worldMapBrushStrokeUndoSnapshot;
    private static readonly Dictionary<string,WorldMapUndoPixels> worldMapBrushStrokeBeforePixels=new(StringComparer.OrdinalIgnoreCase);
    private static string worldMapBrushStrokeUndoLabel=string.Empty;

    private static void WorldMapMarkProjectAutosaveEdit()
    {
        unchecked{worldMapEditRevision++;if(worldMapEditRevision==int.MinValue){worldMapEditRevision=1;worldMapAutosavedRevision=0;}}
    }

    private static WorldMapUndoPixels WorldMapCaptureBitmapPixels(Bitmap bitmap)
    {
        if(bitmap==null||bitmap.Width<=0||bitmap.Height<=0)return null;
        int w=bitmap.Width,h=bitmap.Height;int[] pixels=new int[w*h];
        BitmapData data=bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try
        {
            if(data.Stride==w*4)Marshal.Copy(data.Scan0,pixels,0,pixels.Length);
            else for(int y=0;y<h;y++)Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),pixels,y*w,w);
        }
        finally{bitmap.UnlockBits(data);}
        return new WorldMapUndoPixels{Width=w,Height=h,Pixels=pixels};
    }

    private static Dictionary<string,WorldMapUndoPixels> WorldMapCaptureBrushUndoPixels()
        => WorldMapCaptureBrushUndoPixels(worldMapBrushModifiedRooms);

    private static Dictionary<string,WorldMapUndoPixels> WorldMapCaptureBrushUndoPixels(IEnumerable<string> roomNames)
    {
        var result=new Dictionary<string,WorldMapUndoPixels>(StringComparer.OrdinalIgnoreCase);
        if(roomNames==null)return result;
        foreach(string roomName in roomNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(string.IsNullOrWhiteSpace(roomName)||!worldMapRoomTextures.TryGetValue(roomName,out var tex)||tex?.Encoded==null)continue;
            WorldMapUndoPixels snap=WorldMapCaptureBitmapPixels(tex.Encoded);
            if(snap!=null)result[roomName]=snap;
        }
        return result;
    }

    private static void WorldMapRestoreBrushUndoPixels(IReadOnlyDictionary<string,WorldMapUndoPixels> snapshots,bool delta=false)
    {
        if(delta)
        {
            if(snapshots==null)return;
            foreach(var kv in snapshots)
            {
                if(kv.Value==null||kv.Value.Pixels==null||!worldRoomByName.TryGetValue(kv.Key,out var room)||room==null)continue;
                WorldMapEnsureEditableRoomTexture(room);
                if(!worldMapRoomTextures.TryGetValue(kv.Key,out var tex)||tex?.Encoded==null)continue;
                if(tex.Encoded.Width!=kv.Value.Width||tex.Encoded.Height!=kv.Value.Height)
                {
                    try{tex.Encoded.Dispose();}catch{}
                    tex.Encoded=new Bitmap(Math.Max(1,kv.Value.Width),Math.Max(1,kv.Value.Height),PixelFormat.Format32bppArgb);
                }
                WorldMapWriteBitmapPixels(tex.Encoded,kv.Value);
                tex.FromOriginalPng=false;worldMapBrushModifiedRooms.Add(kv.Key);
                worldMapRenderedDirtyRoomPixels.Add(kv.Key);worldMapProjectAutosaveDirtyRoomPixels.Add(kv.Key);
            }
            WorldMapMarkPackedContentDirty();return;
        }
        // Rebuild the authored/base room texels first. Rooms missing from the snapshot therefore
        // naturally revert to their pre-brush state without storing the entire region in every undo.
        var dirtyNames=new HashSet<string>(worldMapBrushModifiedRooms,StringComparer.OrdinalIgnoreCase);
        if(snapshots!=null)foreach(var key in snapshots.Keys)dirtyNames.Add(key);
        WorldMapCaptureSourceRoomTextures();
        worldMapBrushModifiedRooms.Clear();
        if(snapshots!=null)
        {
            foreach(var kv in snapshots)
            {
                if(kv.Value==null||kv.Value.Pixels==null||!worldRoomByName.TryGetValue(kv.Key,out var room)||room==null)continue;
                WorldMapEnsureEditableRoomTexture(room);
                if(!worldMapRoomTextures.TryGetValue(kv.Key,out var tex)||tex?.Encoded==null)continue;
                if(tex.Encoded.Width!=kv.Value.Width||tex.Encoded.Height!=kv.Value.Height)
                {
                    try{tex.Encoded.Dispose();}catch{}
                    tex.Encoded=new Bitmap(Math.Max(1,kv.Value.Width),Math.Max(1,kv.Value.Height),PixelFormat.Format32bppArgb);
                }
                BitmapData data=tex.Encoded.LockBits(new Rectangle(0,0,kv.Value.Width,kv.Value.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                try
                {
                    if(data.Stride==kv.Value.Width*4)Marshal.Copy(kv.Value.Pixels,0,data.Scan0,kv.Value.Pixels.Length);
                    else for(int y=0;y<kv.Value.Height;y++)Marshal.Copy(kv.Value.Pixels,y*kv.Value.Width,IntPtr.Add(data.Scan0,y*data.Stride),kv.Value.Width);
                }
                finally{tex.Encoded.UnlockBits(data);}
                tex.FromOriginalPng=false;worldMapBrushModifiedRooms.Add(kv.Key);
            }
        }
        foreach(string name in dirtyNames){worldMapRenderedDirtyRoomPixels.Add(name);worldMapProjectAutosaveDirtyRoomPixels.Add(name);}
        WorldMapMarkPackedContentDirty();
    }

    private static Bitmap WorldMapCreateBlankPaintAreaBitmap(int width,int height)
    {
        width=Math.Max(2,width);height=Math.Max(2,height);
        var bitmap=new Bitmap(width,height,PixelFormat.Format32bppArgb);
        using(Graphics g=Graphics.FromImage(bitmap))g.Clear(Color.FromArgb(255,0,255,0));
        return bitmap;
    }

    private static void WorldMapWriteBitmapPixels(Bitmap bitmap,WorldMapUndoPixels snapshot)
    {
        if(bitmap==null||snapshot==null||snapshot.Pixels==null||snapshot.Width<=0||snapshot.Height<=0)return;
        BitmapData data=bitmap.LockBits(new Rectangle(0,0,snapshot.Width,snapshot.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
        try
        {
            if(data.Stride==snapshot.Width*4)Marshal.Copy(snapshot.Pixels,0,data.Scan0,snapshot.Pixels.Length);
            else for(int y=0;y<snapshot.Height;y++)Marshal.Copy(snapshot.Pixels,y*snapshot.Width,IntPtr.Add(data.Scan0,y*data.Stride),snapshot.Width);
        }
        finally{bitmap.UnlockBits(data);}
    }

    private static WorldMapPaintAreaSnapshot WorldMapCapturePaintAreaUndoSnapshot(WorldMapPaintArea area,bool capturePixels=true)
    {
        if(area==null)return null;
        WorldMapEnsurePaintAreaBitmap(area);
        return new WorldMapPaintAreaSnapshot
        {
            Id=area.Id??string.Empty,EditorCenter=area.EditorCenter,Width=area.Width,Height=area.Height,Layer=area.Layer,
            Pixels=capturePixels?WorldMapCaptureBitmapPixels(area.Encoded):null
        };
    }

    private static List<WorldMapPaintAreaSnapshot> WorldMapCapturePaintAreaUndoSnapshots()
    {
        var result=new List<WorldMapPaintAreaSnapshot>(worldMapPaintAreas.Count);
        foreach(var area in worldMapPaintAreas)
        {
            WorldMapPaintAreaSnapshot snap=WorldMapCapturePaintAreaUndoSnapshot(area);
            if(snap!=null)result.Add(snap);
        }
        return result;
    }

    private static string WorldMapSelectedPaintAreaId()
        =>worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count?worldMapPaintAreas[worldMapSelectedPaintArea]?.Id??string.Empty:string.Empty;

    private static void WorldPushPaintAreaUndo(string label,string areaId,bool exists,bool capturePixels=true)
    {
        if(string.IsNullOrWhiteSpace(areaId))return;
        WorldUndoSnapshot snap=WorldCaptureUndoSnapshot(label,true,string.Empty,false,false);
        snap.MapPaintAreaDeltaCaptured=true;snap.MapPaintAreaDeltaId=areaId;snap.MapPaintAreaDeltaExists=exists;snap.MapPaintAreaDeltaCapturePixels=capturePixels;
        snap.SelectedPaintAreaId=WorldMapSelectedPaintAreaId();
        if(exists)
        {
            WorldMapPaintArea area=worldMapPaintAreas.FirstOrDefault(a=>a!=null&&a.Id.Equals(areaId,StringComparison.OrdinalIgnoreCase));
            snap.MapPaintAreaDelta=WorldMapCapturePaintAreaUndoSnapshot(area,capturePixels);
            if(snap.MapPaintAreaDelta==null)return;
        }
        WorldAddUndoEntry(new WorldUndoEntry{Label=label??"Map paint area",State=snap});
        WorldMarkExplicitUndoCaptured();
    }

    private static void WorldPushPaintAreaUndo(string label,WorldMapPaintArea area,bool capturePixels=true)
    {
        if(area==null)return;
        WorldPushPaintAreaUndo(label,area.Id,true,capturePixels);
    }

    private static void WorldMapRestorePaintAreaUndoDelta(WorldUndoSnapshot snap)
    {
        if(snap==null||!snap.MapPaintAreaDeltaCaptured||string.IsNullOrWhiteSpace(snap.MapPaintAreaDeltaId))return;
        string id=snap.MapPaintAreaDeltaId;
        int index=worldMapPaintAreas.FindIndex(a=>a!=null&&a.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
        if(!snap.MapPaintAreaDeltaExists)
        {
            if(index>=0)
            {
                WorldMapPaintArea old=worldMapPaintAreas[index];worldMapPaintAreas.RemoveAt(index);
                try{old?.Dispose();}catch{}
            }
        }
        else if(snap.MapPaintAreaDelta!=null)
        {
            WorldMapPaintAreaSnapshot state=snap.MapPaintAreaDelta;
            int w=Math.Max(2,state.Width),h=Math.Max(2,state.Height);
            WorldMapPaintArea area=index>=0?worldMapPaintAreas[index]:null;
            if(area==null)
            {
                area=new WorldMapPaintArea{Id=id,Encoded=WorldMapCreateBlankPaintAreaBitmap(w,h)};
                worldMapPaintAreas.Add(area);
            }
            area.EditorCenter=state.EditorCenter;area.Width=w;area.Height=h;area.Layer=Math.Clamp(state.Layer,0,2);
            if(area.Encoded==null||area.Encoded.Width!=w||area.Encoded.Height!=h)
            {
                try{area.Encoded?.Dispose();}catch{}
                area.Encoded=WorldMapCreateBlankPaintAreaBitmap(w,h);
            }
            if(state.Pixels!=null&&state.Pixels.Width==w&&state.Pixels.Height==h)WorldMapWriteBitmapPixels(area.Encoded,state.Pixels);
        }

        worldMapSelectedPaintArea=string.IsNullOrWhiteSpace(snap.SelectedPaintAreaId)?-1:worldMapPaintAreas.FindIndex(a=>a!=null&&a.Id.Equals(snap.SelectedPaintAreaId,StringComparison.OrdinalIgnoreCase));
        if(worldMapSelectedPaintArea>=0)worldSelectedRoom=-1;
        worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaDragUndoCaptured=false;worldMapPaintAreaHasLastPackedPoint=false;
        worldMapRenderedDirtyPaintAreaPixels.Add(id);worldMapPaintAreasAutosaveDirty=true;WorldMapMarkPackedContentDirty();
    }

    private static void WorldMapRestorePaintAreaUndoSnapshots(IReadOnlyList<WorldMapPaintAreaSnapshot> snapshots,string selectedId)
    {
        var dirtyIds=new HashSet<string>(worldMapPaintAreas.Where(a=>a!=null&&!string.IsNullOrWhiteSpace(a.Id)).Select(a=>a.Id),StringComparer.OrdinalIgnoreCase);
        foreach(var area in worldMapPaintAreas)try{area?.Dispose();}catch{}
        worldMapPaintAreas.Clear();worldMapSelectedPaintArea=-1;worldMapRoomSelection.Clear();worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaDragUndoCaptured=false;worldMapPaintAreaHasLastPackedPoint=false;
        if(snapshots!=null)
        {
            foreach(var snap in snapshots)
            {
                if(snap==null)continue;
                int w=Math.Max(2,snap.Width),h=Math.Max(2,snap.Height);
                var area=new WorldMapPaintArea{Id=string.IsNullOrWhiteSpace(snap.Id)?Guid.NewGuid().ToString("N"):snap.Id,EditorCenter=snap.EditorCenter,Width=w,Height=h,Layer=Math.Clamp(snap.Layer,0,2),Encoded=WorldMapCreateBlankPaintAreaBitmap(w,h)};
                if(snap.Pixels!=null&&snap.Pixels.Width==w&&snap.Pixels.Height==h)WorldMapWriteBitmapPixels(area.Encoded,snap.Pixels);
                worldMapPaintAreas.Add(area);dirtyIds.Add(area.Id);
            }
        }
        if(!string.IsNullOrWhiteSpace(selectedId))worldMapSelectedPaintArea=worldMapPaintAreas.FindIndex(a=>a.Id.Equals(selectedId,StringComparison.OrdinalIgnoreCase));
        foreach(string id in dirtyIds)worldMapRenderedDirtyPaintAreaPixels.Add(id);
        worldMapPaintAreasAutosaveDirty=true;WorldMapMarkPackedContentDirty();
    }

    private static string WorldMapProjectBrushAutosaveDirectory()
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World||string.IsNullOrWhiteSpace(worldMapPath))return string.Empty;
        string stem=Path.GetFileNameWithoutExtension(worldMapPath);if(string.IsNullOrWhiteSpace(stem))return string.Empty;
        return Path.Combine(ProjectWorkingFolder(currentProject),"map-autosave",stem+"_brush");
    }

    private static string WorldMapProjectBrushAutosavePath(string roomName)
    {
        string dir=WorldMapProjectBrushAutosaveDirectory();if(string.IsNullOrWhiteSpace(dir)||string.IsNullOrWhiteSpace(roomName))return string.Empty;
        // Rain World room names are filesystem-safe in normal regions; still strip separators so an
        // authored/custom name cannot escape the autosave folder.
        string safe=roomName.Replace('\\','_').Replace('/','_').Replace(':','_');
        return Path.Combine(dir,safe+".png");
    }

    private static bool WorldMapSaveProjectBrushAutosavePatches()
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World)return true;
        if(worldMapProjectAutosaveDirtyRoomPixels.Count==0)return true;
        try
        {
            string dir=WorldMapProjectBrushAutosaveDirectory();if(string.IsNullOrWhiteSpace(dir))return true;Directory.CreateDirectory(dir);
            foreach(string roomName in worldMapProjectAutosaveDirtyRoomPixels.ToArray())
            {
                if(!worldMapRoomTextures.TryGetValue(roomName,out var tex)||tex?.Encoded==null)continue;
                string path=WorldMapProjectBrushAutosavePath(roomName);if(string.IsNullOrWhiteSpace(path))continue;
                // Only the changed room-local bitmap is compressed. Cost is proportional to the edit,
                // not to a gigantic region PNG, and it preserves brush work across project reopen/crash.
                tex.Encoded.Save(path,ImageFormat.Png);
            }
            worldMapProjectAutosaveDirtyRoomPixels.Clear();return true;
        }
        catch(Exception ex){Log("WORLD MAP brush autosave patch failed: "+ex.Message);return false;}
    }

    private static void WorldMapLoadProjectBrushAutosavePatches()
    {
        string dir=WorldMapProjectBrushAutosaveDirectory();if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir))return;
        try
        {
            foreach(string path in Directory.EnumerateFiles(dir,"*.png",SearchOption.TopDirectoryOnly))
            {
                string roomName=Path.GetFileNameWithoutExtension(path);if(string.IsNullOrWhiteSpace(roomName)||!worldRoomByName.TryGetValue(roomName,out var room)||room==null)continue;
                using var raw=new Bitmap(path);var copy=new Bitmap(raw.Width,raw.Height,PixelFormat.Format32bppArgb);using(Graphics g=Graphics.FromImage(copy)){g.CompositingMode=CompositingMode.SourceCopy;g.DrawImageUnscaled(raw,0,0);}
                if(worldMapRoomTextures.TryGetValue(roomName,out var old)&&old!=null){try{old.Encoded?.Dispose();}catch{}old.Encoded=copy;old.FromOriginalPng=false;}
                else worldMapRoomTextures[roomName]=new WorldMapRoomTexture{Encoded=copy,FromOriginalPng=false};
                worldMapBrushModifiedRooms.Add(roomName);
            }
        }
        catch(Exception ex){Log("WORLD MAP brush autosave patch load failed: "+ex.Message);}
    }

    private static void WorldMapClearProjectBrushAutosavePatches()
    {
        worldMapProjectAutosaveDirtyRoomPixels.Clear();string dir=WorldMapProjectBrushAutosaveDirectory();if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir))return;
        try{Directory.Delete(dir,true);string parent=Path.GetDirectoryName(dir)??string.Empty;if(Directory.Exists(parent)&&!Directory.EnumerateFileSystemEntries(parent).Any())Directory.Delete(parent,false);}catch{}
    }

    private static bool WorldMapAutosaveProjectState()
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World||!worldDirtyMap)return true;
        WorldMapEnsureInitialized();
        if(!WorldMapRewriteTxt())return false;
        // Paint-area JSON contains raw pixel arrays. Re-serializing every area after an unrelated room
        // move made autosave scale with total paint-area pixels, so only touch it when an area changed.
        if(worldMapPaintAreasAutosaveDirty&&!WorldMapSavePaintAreas())return false;
        if(!WorldMapSaveProjectBrushAutosavePatches())return false;
        // Do not call WorldMapStoreCurrentDraft here: that captures every paint-area bitmap again. The
        // live editor state is already authoritative; timeline switching explicitly stores its draft.
        // Keep worldDirtyMap/worldDirtyMapImage set because the canonical PNG is still pending.
        worldMapAutosavePreservedUndo=true;worldMapAutosavedRevision=worldMapEditRevision;return true;
    }

    private static string WorldMapPaintAreaSidecarPath()
    {
        if(string.IsNullOrWhiteSpace(worldMapPath))return string.Empty;
        string dir=Path.GetDirectoryName(worldMapPath)??string.Empty;
        string stem=Path.GetFileNameWithoutExtension(worldMapPath);
        return Path.Combine(dir,stem+".rexpaint.json");
    }

    private static void WorldMapLoadPaintAreas()
    {
        foreach(var area in worldMapPaintAreas)try{area?.Dispose();}catch{}
        worldMapPaintAreas.Clear();worldMapSelectedPaintArea=-1;worldMapRoomSelection.Clear();
        string path=WorldMapPaintAreaSidecarPath();if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;
        try
        {
            var file=JsonSerializer.Deserialize<WorldMapPaintAreaFile>(File.ReadAllText(path));
            if(file?.Areas==null)return;
            foreach(var dto in file.Areas)
            {
                if(dto==null)continue;int w=Math.Clamp(dto.Width,2,4096),h=Math.Clamp(dto.Height,2,4096);
                var area=new WorldMapPaintArea{Id=string.IsNullOrWhiteSpace(dto.Id)?Guid.NewGuid().ToString("N"):dto.Id,EditorCenter=new Vector2(dto.CenterX,dto.CenterY),Width=w,Height=h,Layer=Math.Clamp(dto.Layer,0,2),Encoded=WorldMapCreateBlankPaintAreaBitmap(w,h)};
                if(dto.Pixels!=null&&dto.Pixels.Length==w*h)WorldMapWriteBitmapPixels(area.Encoded,new WorldMapUndoPixels{Width=w,Height=h,Pixels=dto.Pixels});
                worldMapPaintAreas.Add(area);
            }
        }
        catch(Exception ex){Log("WORLD MAP paint-area load failed: "+ex.Message);}
        worldMapPaintAreasAutosaveDirty=false;
    }

    private static bool WorldMapSavePaintAreas()
    {
        string path=WorldMapPaintAreaSidecarPath();if(string.IsNullOrWhiteSpace(path))return worldMapPaintAreas.Count==0;
        try
        {
            if(worldMapPaintAreas.Count==0){if(File.Exists(path))File.Delete(path);worldMapPaintAreasAutosaveDirty=false;return true;}
            string dir=Path.GetDirectoryName(path)??string.Empty;if(!string.IsNullOrWhiteSpace(dir))Directory.CreateDirectory(dir);
            var file=new WorldMapPaintAreaFile();
            foreach(var area in worldMapPaintAreas)
            {
                if(area==null)continue;var snap=WorldMapCaptureBitmapPixels(area.Encoded);
                file.Areas.Add(new WorldMapPaintAreaDto{Id=area.Id,CenterX=area.EditorCenter.X,CenterY=area.EditorCenter.Y,Width=area.Width,Height=area.Height,Layer=Math.Clamp(area.Layer,0,2),Pixels=snap?.Pixels??Array.Empty<int>()});
            }
            File.WriteAllText(path,JsonSerializer.Serialize(file,new JsonSerializerOptions{WriteIndented=true}),new UTF8Encoding(false));worldMapPaintAreasAutosaveDirty=false;return true;
        }
        catch(Exception ex){worldStatus="Save Map paint areas failed: "+ex.Message;Log("WORLD MAP paint-area save failed: "+ex);return false;}
    }

    private sealed class WorldMapPackedLayout
    {
        public float MinX,MinY,MaxX,MaxY;
        public int Width,LayerHeight,Height;
    }

    private sealed class WorldMapRenderedCachePlacement
    {
        public Rectangle Rect;
        public int Layer;
    }

    private sealed class WorldMapDraftRoom
    {
        public Vector2 CanonEditorPos;
        public Vector2 DevPos;
        public bool HasDevPos;
        public int Layer;
        public string Subregion=string.Empty;
        public bool HasMapPos;
        public int RoomWidth;
        public int RoomHeight;
    }

    private sealed class WorldMapTimelineDraft
    {
        public readonly Dictionary<string,WorldMapDraftRoom> Rooms=new(StringComparer.OrdinalIgnoreCase);
        public readonly List<WorldMapPaintAreaSnapshot> PaintAreas=new();
        public string SelectedPaintAreaId=string.Empty;
        public bool Dirty;
        public bool ImageDirty;
    }

    private static readonly Dictionary<string,WorldMapRoomTexture> worldMapRoomTextures=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,Rectangle> worldMapOriginalRoomRects=new(StringComparer.OrdinalIgnoreCase);
    // Rooms whose authored map metadata/image size disagrees with the actual room TXT size. HUD.Map
    // never uses the trailing width/height fields from map_XX.txt for player positioning; it uses
    // AbstractRoom.size from the room TXT. Such rooms must therefore be repacked from runtime geometry.
    private static readonly HashSet<string> worldMapRuntimeSizeMismatchRooms=new(StringComparer.OrdinalIgnoreCase);
    // Drafts are keyed by the actual resolved map txt path. Timelines that intentionally fall back
    // to the same generic map therefore share the same unsaved draft, matching the file they edit.
    private static readonly Dictionary<string,WorldMapTimelineDraft> worldMapTimelineDrafts=new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<WorldMapConnection> worldMapConnections=new();
    private static readonly bool[] worldMapVisibleLayers={true,true,true};
    private static readonly bool[] worldMapAerialLayers={false,false,false};
    private static string worldMapImagePath=string.Empty;
    private static string worldMapImageMetaPath=string.Empty;
    private static string worldMapName=string.Empty;
    private static bool worldMapInitialized;
    private static bool worldDirtyMap;
    private static bool worldDirtyMapImage;
    private static bool worldMapRenderedPreview;
    // Last live map canvas rect. Rendered and Canon/Dev use different coordinate spaces, so toggling
    // between them must translate the viewport rather than blindly reusing the same numeric pan/zoom.
    private static Vector2 worldMapLastCanvasMin=Vector2.Zero;
    private static Vector2 worldMapLastCanvasMax=Vector2.Zero;
    private static bool worldMapLastCanvasValid;
    private static WorldMapEditorView worldMapEditorView=WorldMapEditorView.Canon;
    private static WorldMapOverlayMode worldMapOverlayMode=WorldMapOverlayMode.Normal;
    private static int worldMapFocusLayer=0;
    private static Vector3 worldMapWaterColor=new(.05f,.05f,.8f);
    private static bool worldMapBrushMode;
    private static WorldMapBrushShape worldMapBrushShape=WorldMapBrushShape.Circle;
    private static WorldMapBrushMaterial worldMapBrushMaterial=WorldMapBrushMaterial.Air;
    private static int worldMapBrushSize=4;
    private static readonly List<Vector2> worldMapBrushPathPoints=new();
    private static readonly HashSet<string> worldMapBrushModifiedRooms=new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<WorldMapPaintArea> worldMapPaintAreas=new();
    private static int worldMapSelectedPaintArea=-1;
    private static readonly HashSet<int> worldMapRoomSelection=new(); // map edit mode multi-selection (Ctrl+click)
    private static int worldMapPaintAreaActiveHandle=-1; // -1 none, -2 body, 0 TL, 1 TR, 2 BR, 3 BL
    private static bool worldMapPaintAreaDragUndoCaptured;
    private static bool worldMapPaintAreaHasLastPackedPoint;
    private static Vector2 worldMapPaintAreaLastPackedPoint;
    private static bool worldMapPaintAreaInteractionConsumedThisFrame;
    private static bool worldMapRenderedRoomDragHasLastPackedPoint;
    private static Vector2 worldMapRenderedRoomDragLastPackedPoint;
    private static bool worldMapBrushStrokeUndoCaptured;
    private static bool worldMapBrushPainting;
    private static bool worldMapBrushHasLastPackedPoint;
    private static Vector2 worldMapBrushLastPackedPoint;

    // HUD.Map draws three full-screen sprites that all sample the same packed map texture.
    // We keep one GPU image per authored layer slice, never one image per room.
    private static readonly ImageGpu[] worldMapLayerDisplays=new ImageGpu[3];
    // Final HUD.Map shader snapshot used by Rendered preview. It is rendered above canvas resolution
    // and bakes the current editor zoom/pan into the shader sampling itself. That matters on huge maps:
    // zooming to a distant room must resample map_XX.png at full viewport quality, not magnify a
    // low-resolution whole-region screenshot. Normal frames are still a single ImGui image.
    private static ImageGpu worldMapRenderedDisplay;
    private static int worldMapRenderedDisplayW;
    private static int worldMapRenderedDisplayH;
    private static int worldMapRenderedCanvasW;
    private static int worldMapRenderedCanvasH;
    private static float worldMapRenderedBakedZoom=1f;
    private static Vector2 worldMapRenderedBakedPan=Vector2.Zero;
    // Rendered preview has two resolutions: the small cached output bitmap (canvas pixels) and a
    // virtual Rain World screen used by Map.shader. Large vanilla regions need the latter to be much
    // larger than the editor window or the real shader only samples the central HUD viewport.
    private static int worldMapRenderedVirtualW;
    private static int worldMapRenderedVirtualH;
    private static bool worldMapRenderedDisplayDirty=true;
    // Content edits can now update only the affected projected screen rectangles. Global HUD style,
    // focus/visibility, navigation transforms, or packed-layout replacement still request one full refresh.
    private static bool worldMapRenderedFullDisplayDirty=true;
    private static int[] worldMapRenderedDisplayPixels=Array.Empty<int>();
    private static readonly List<(int Layer,Rectangle Rect)> worldMapRenderedPendingDisplayPatches=new();
    private static bool worldMapRenderedUndoRefreshPending;
    // The Map/MapAerial compatibility shader is still evaluated on CPU when a true rebake is needed.
    // Keep that expensive pass to two workers: on the target 14600KF this prevents one preview frame
    // from occupying virtually every logical processor while the UI/GPU remain responsive.
    private static readonly System.Threading.Tasks.ParallelOptions worldMapRenderedParallelOptions=new(){MaxDegreeOfParallelism=2};
    private const int WorldMapRenderedNavigationGraceFrames=6;
    private static bool WorldMapRenderedNavigationHot()
    {
        if(worldViewportInputFrame==int.MinValue)return false;
        int age=worldUiFrameSerial-worldViewportInputFrame;
        return age>=0&&age<=WorldMapRenderedNavigationGraceFrames;
    }

    private readonly struct WorldMapProjectionKey : IEquatable<WorldMapProjectionKey>
    {
        public readonly int PX,PY,Layer,MapW,MapH,ScreenW,ScreenH,Focus,Aerial;
        public WorldMapProjectionKey(Vector2 p,int layer,WorldMapPackedLayout layout,Vector2 screen,bool aerial)
        {
            PX=BitConverter.SingleToInt32Bits(p.X);PY=BitConverter.SingleToInt32Bits(p.Y);Layer=layer;
            MapW=layout?.Width??0;MapH=layout?.LayerHeight??0;ScreenW=Math.Max(1,(int)MathF.Round(screen.X));ScreenH=Math.Max(1,(int)MathF.Round(screen.Y));
            Focus=worldMapFocusLayer;Aerial=aerial?1:0;
        }
        public bool Equals(WorldMapProjectionKey o)=>PX==o.PX&&PY==o.PY&&Layer==o.Layer&&MapW==o.MapW&&MapH==o.MapH&&ScreenW==o.ScreenW&&ScreenH==o.ScreenH&&Focus==o.Focus&&Aerial==o.Aerial;
        public override bool Equals(object obj)=>obj is WorldMapProjectionKey o&&Equals(o);
        public override int GetHashCode(){var h=new HashCode();h.Add(PX);h.Add(PY);h.Add(Layer);h.Add(MapW);h.Add(MapH);h.Add(ScreenW);h.Add(ScreenH);h.Add(Focus);h.Add(Aerial);return h.ToHashCode();}
    }
    private static readonly Dictionary<WorldMapProjectionKey,Vector2> worldMapProjectionCache=new();

    private const int WorldMapRadialLutSize=4096;
    private const int WorldMapSineLutSize=8192;
    private static readonly float[] worldMapNormalRadialLut=WorldMapBuildRadialLut(false);
    private static readonly float[] worldMapAerialRadialLut=WorldMapBuildRadialLut(true);
    private static readonly float[] worldMapSineLut=WorldMapBuildSineLut();
    // 0.3.525 - CPU-side packed-map cache for huge regions. Rendered-preview edits patch only the
    // affected room/paint-area rectangles instead of rebuilding/copying/scanning the whole map PNG.
    private static Bitmap worldMapRenderedPackedCache;
    private static WorldMapPackedLayout worldMapRenderedPackedLayout;
    private static int[] worldMapRenderedPackedPixels=Array.Empty<int>();
    private static float[] worldMapRenderedFog=Array.Empty<float>();
    private static int worldMapRenderedFogW,worldMapRenderedFogH;
    private static bool worldMapRenderedPackedDirty=true;
    private static readonly Dictionary<string,WorldMapRenderedCachePlacement> worldMapRenderedCachedRooms=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,WorldMapRenderedCachePlacement> worldMapRenderedCachedPaintAreas=new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> worldMapRenderedDirtyRoomPixels=new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> worldMapRenderedDirtyPaintAreaPixels=new(StringComparer.OrdinalIgnoreCase);
    private static WorldMapPackedLayout worldMapPreviewLayout;
    // Stable authored packing canvas used only by the live editor preview. Before 0.3.362, the first
    // dirty mouse delta recomputed MinX/MinY/Width/Height from the moved rooms. Because the HUD map
    // projection is centered on that packed canvas, changing those values shifted/scaled every room
    // at once and made the entire preview appear to break.
    private static WorldMapPackedLayout worldMapAuthoredPreviewLayout;
    // Repair flag for authored packed maps whose texture frame no longer addresses room texels in
    // the same normalized coordinate system as World.LoadMapConfig / HUD.Map.RoomToMapPos. Old REX
    // builds could use a visible-room-only origin even when another active AbstractRoom changed the
    // runtime lower-left, separating the bitmap from entrances/player markers.
    private static bool worldMapAuthoredOriginMismatch;
    private static Vector2 worldMapAuthoredOriginDelta=Vector2.Zero;
    private static bool worldMapLayerDisplaysDirty=true;
    private const float WorldMapHudScale=4f; // HUD.Map.MapScale
    // Final editor-view calibration only. The packed PNG/map_image coordinates stay canonical.
    // DT calibration (0.3.540): rendered view is 1 display pixel left and 1 display pixel down.
    private static readonly Vector2 WorldMapRenderedViewPixelBias=new(-1f,1f);


    private static WorldMapDraftRoom WorldMapCloneDraftRoom(WorldMapDraftRoom src)
    {
        if(src==null)return null;
        return new WorldMapDraftRoom
        {
            CanonEditorPos=src.CanonEditorPos,DevPos=src.DevPos,HasDevPos=src.HasDevPos,Layer=src.Layer,
            Subregion=src.Subregion??string.Empty,HasMapPos=src.HasMapPos,RoomWidth=src.RoomWidth,RoomHeight=src.RoomHeight
        };
    }

    private static Dictionary<string,WorldMapDraftRoom> WorldMapCaptureDeletedRoomDrafts(string roomName)
    {
        var result=new Dictionary<string,WorldMapDraftRoom>(StringComparer.OrdinalIgnoreCase);
        if(string.IsNullOrWhiteSpace(roomName))return result;
        foreach(var kv in worldMapTimelineDrafts)
            if(kv.Value?.Rooms.TryGetValue(roomName,out var room)==true&&room!=null)result[kv.Key]=WorldMapCloneDraftRoom(room);
        return result;
    }

    private static void WorldMapRestoreDeletedRoomDrafts(string roomName,IReadOnlyDictionary<string,WorldMapDraftRoom> saved)
    {
        if(string.IsNullOrWhiteSpace(roomName))return;
        foreach(var draft in worldMapTimelineDrafts.Values)draft?.Rooms.Remove(roomName);
        if(saved==null)return;
        foreach(var kv in saved)
        {
            if(kv.Value==null)continue;
            if(!worldMapTimelineDrafts.TryGetValue(kv.Key,out var draft)||draft==null)continue;
            draft.Rooms[roomName]=WorldMapCloneDraftRoom(kv.Value);
        }
    }

    private static void WorldMapForgetDeletedRoom(string roomName)
    {
        if(string.IsNullOrWhiteSpace(roomName))return;
        if(worldMapRoomTextures.Remove(roomName,out var tex)&&tex!=null)try{tex.Dispose();}catch{}
        worldMapOriginalRoomRects.Remove(roomName);worldMapRuntimeSizeMismatchRooms.Remove(roomName);
        worldMapBrushModifiedRooms.Remove(roomName);worldMapProjectAutosaveDirtyRoomPixels.Remove(roomName);
        worldMapRenderedCachedRooms.Remove(roomName);worldMapRenderedDirtyRoomPixels.Remove(roomName);
        foreach(var draft in worldMapTimelineDrafts.Values)draft?.Rooms.Remove(roomName);
        worldMapConnections.RemoveAll(c=>c!=null&&(string.Equals(c.RoomA,roomName,StringComparison.OrdinalIgnoreCase)||string.Equals(c.RoomB,roomName,StringComparison.OrdinalIgnoreCase)));
        worldMapProjectionCache.Clear();WorldMapMarkPackedContentDirty();
    }

    private static int WorldMapRoomWidth(WorldRoom room)
    {
        if(room==null)return 1;
        // AbstractRoom.size and MapObject.RoomRepresentation use the realized room after #extraTiles
        // is cropped. GeometryWidth remains the full source canvas for ordinary World Editor cards.
        if(room.RuntimeRoomWidth>0)return Math.Max(1,room.RuntimeRoomWidth);
        if(room.GeometryRuntimeFormat&&room.GeometryWidth>0)return Math.Max(1,room.GeometryWidth);
        if(room.MapRoomWidth>0)return Math.Max(1,room.MapRoomWidth);
        if(room.GeometryWidth>0)return Math.Max(1,room.GeometryWidth);
        return 1;
    }
    private static int WorldMapRoomHeight(WorldRoom room)
    {
        if(room==null)return 1;
        if(room.RuntimeRoomHeight>0)return Math.Max(1,room.RuntimeRoomHeight);
        if(room.GeometryRuntimeFormat&&room.GeometryHeight>0)return Math.Max(1,room.GeometryHeight);
        if(room.MapRoomHeight>0)return Math.Max(1,room.MapRoomHeight);
        if(room.GeometryHeight>0)return Math.Max(1,room.GeometryHeight);
        return 1;
    }

    private static int WorldMapSyncRuntimeRoomSizes()
    {
        int mismatches=0;
        foreach(var room in worldRooms)
        {
            if(!WorldMapRoomExistsInRuntime(room)||!room.HasMapPos)continue;
            int runtimeW=WorldMapRoomWidth(room),runtimeH=WorldMapRoomHeight(room);
            if(runtimeW<=0||runtimeH<=0)continue;
            bool mismatch=room.MapRoomWidth!=runtimeW||room.MapRoomHeight!=runtimeH;
            if(!mismatch)continue;
            mismatches++;worldMapRuntimeSizeMismatchRooms.Add(room.Name);
            string sourceKind=room.GeometryRuntimeFormat?"runtime TXT":"cropped authoring room";
            Log($"WORLD MAP room-size mismatch {room.Name}: authored map {room.MapRoomWidth}x{room.MapRoomHeight}, {sourceKind} {runtimeW}x{runtimeH}; runtime size wins.");
            room.MapRoomWidth=runtimeW;room.MapRoomHeight=runtimeH;
        }
        return mismatches;
    }

    private static Vector2 WorldMapRoomLogicalSize(WorldRoom room)
        => new(WorldMapRoomWidth(room)*3f,WorldMapRoomHeight(room)*3f);
    private static Vector2 WorldMapRoomTopLeft(WorldRoom room)
        => room.MapEditorPos-WorldMapRoomLogicalSize(room)*.5f;

    private static void WorldMapReset()
    {
        WorldMapReleaseRenderedPackedCacheNow();
        foreach(var tex in worldMapRoomTextures.Values)try{tex?.Dispose();}catch{}
        foreach(var area in worldMapPaintAreas)try{area?.Dispose();}catch{}
        worldMapPaintAreas.Clear();worldMapSelectedPaintArea=-1;worldMapRoomSelection.Clear();worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaDragUndoCaptured=false;worldMapPaintAreaHasLastPackedPoint=false;worldMapPaintAreaInteractionConsumedThisFrame=false;worldMapRenderedRoomDragHasLastPackedPoint=false;worldMapRenderedRoomDragLastPackedPoint=Vector2.Zero;
        worldMapRoomTextures.Clear();worldMapOriginalRoomRects.Clear();worldMapRuntimeSizeMismatchRooms.Clear();worldMapTimelineDrafts.Clear();worldMapConnections.Clear();worldMapInitialized=false;worldDirtyMap=false;worldDirtyMapImage=false;
        worldMapImagePath=worldMapImageMetaPath=string.Empty;worldMapName=string.Empty;
        worldMapVisibleLayers[0]=worldMapVisibleLayers[1]=worldMapVisibleLayers[2]=true;
        worldMapAerialLayers[0]=worldMapAerialLayers[1]=worldMapAerialLayers[2]=false;
        worldMapFocusLayer=0;worldMapRenderedPreview=false;worldMapRenderedViewPan=Vector2.Zero;worldMapRenderedViewZoom=1f;worldMapRenderedViewViewportInitialized=false;worldMapEditorView=WorldMapEditorView.Canon;worldMapOverlayMode=WorldMapOverlayMode.Normal;worldMapWaterColor=new Vector3(.05f,.05f,.8f);
        worldMapBrushMode=false;worldMapBrushShape=WorldMapBrushShape.Circle;worldMapBrushMaterial=WorldMapBrushMaterial.Air;worldMapBrushSize=4;worldMapBrushPathPoints.Clear();worldMapBrushModifiedRooms.Clear();worldMapProjectAutosaveDirtyRoomPixels.Clear();worldMapPaintAreasAutosaveDirty=false;worldMapEditRevision=0;worldMapAutosavedRevision=0;worldMapBrushStrokeUndoCaptured=false;worldMapBrushStrokeUndoSnapshot=null;worldMapBrushStrokeBeforePixels.Clear();worldMapBrushStrokeUndoLabel=string.Empty;worldMapBrushPainting=false;worldMapBrushHasLastPackedPoint=false;worldMapBrushLastPackedPoint=Vector2.Zero;
        worldMapPreviewLayout=null;worldMapAuthoredPreviewLayout=null;worldMapAuthoredOriginMismatch=false;worldMapAuthoredOriginDelta=Vector2.Zero;worldMapLayerDisplaysDirty=true;worldMapRenderedDisplayDirty=true;worldMapRenderedFullDisplayDirty=true;worldMapRenderedDisplayPixels=Array.Empty<int>();worldMapRenderedPendingDisplayPatches.Clear();worldMapRenderedUndoRefreshPending=false;
        worldMapProjectionCache.Clear();
    }

    private static string WorldMapResolvePropertiesPath(string worldPath,string timeline=null)
    {
        string dir=Path.GetDirectoryName(worldPath)??string.Empty;bool concrete=!string.IsNullOrWhiteSpace(timeline)&&!timeline.Equals("NULL",StringComparison.OrdinalIgnoreCase);
        if(concrete){string specific=FindCaseInsensitiveFile(dir,$"properties-{timeline}.txt");if(!string.IsNullOrWhiteSpace(specific))return specific;}
        return FindCaseInsensitiveFile(dir,"properties.txt");
    }

    private static string WorldMapResolveAuthoredNameInDirectory(string dir,string region,string timeline=null)
    {
        string name=(region??string.Empty).Trim();
        try
        {
            bool concrete=!string.IsNullOrWhiteSpace(timeline)&&!timeline.Equals("NULL",StringComparison.OrdinalIgnoreCase);
            string properties=string.Empty;
            if(concrete)properties=FindCaseInsensitiveFile(dir,$"properties-{timeline}.txt");
            if(string.IsNullOrWhiteSpace(properties))properties=FindCaseInsensitiveFile(dir,"properties.txt");
            if(!string.IsNullOrWhiteSpace(properties)&&File.Exists(properties))
            {
                foreach(string raw in File.ReadLines(properties))
                {
                    string line=raw;int comment=line.IndexOf("//",StringComparison.Ordinal);if(comment>=0)line=line[..comment];int colon=line.IndexOf(':');if(colon<=0)continue;
                    if(line[..colon].Trim().Equals("mapName",StringComparison.OrdinalIgnoreCase))
                    { string v=line[(colon+1)..].Trim();if(v.Length>0){name=v;break;} }
                }
            }
        }
        catch{}
        return name;
    }

    private static string WorldMapResolveAuthoredName(string worldPath,string region,string timeline=null)
        => WorldMapResolveAuthoredNameInDirectory(Path.GetDirectoryName(worldPath)??string.Empty,region,timeline);

    private static string WorldResolveMapConfigInRegionDirectory(string dir,string region,string timeline,bool specificOnly)
    {
        if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir))return string.Empty;
        string mapName=WorldMapResolveAuthoredNameInDirectory(dir,region,timeline);if(mapName.Length==0)mapName=region;
        bool concrete=!string.IsNullOrWhiteSpace(timeline)&&!timeline.Equals("NULL",StringComparison.OrdinalIgnoreCase);
        if(concrete)
        {
            string specific=FindCaseInsensitiveFile(dir,$"map_{mapName}-{timeline}.txt");if(!string.IsNullOrWhiteSpace(specific))return specific;
            if(!mapName.Equals(region,StringComparison.OrdinalIgnoreCase))
            { specific=FindCaseInsensitiveFile(dir,$"map_{region}-{timeline}.txt");if(!string.IsNullOrWhiteSpace(specific))return specific; }
        }
        if(specificOnly)return string.Empty;
        string generic=FindCaseInsensitiveFile(dir,$"map_{mapName}.txt");if(!string.IsNullOrWhiteSpace(generic))return generic;
        if(!mapName.Equals(region,StringComparison.OrdinalIgnoreCase))
        { generic=FindCaseInsensitiveFile(dir,$"map_{region}.txt");if(!string.IsNullOrWhiteSpace(generic))return generic; }
        return string.Empty;
    }

    private static IEnumerable<string> WorldExternalMapRegionDirectories(string worldPath,string region)
    {
        var result=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddRegionRoot(string root)
        {
            try
            {
                if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))return;
                string world=FindCaseInsensitiveDirectory(root,"World");if(string.IsNullOrWhiteSpace(world))return;
                string regionDir=FindCaseInsensitiveDirectory(world,region);if(string.IsNullOrWhiteSpace(regionDir)||!Directory.Exists(regionDir))return;
                string full=Path.GetFullPath(regionDir);if(seen.Add(full))result.Add(full);
            }
            catch{}
        }
        foreach(string sa in WorldStreamingAssetsRoots(worldPath))
        {
            // AssetManager.ResolveFilePath sees the merged output before base StreamingAssets. This is
            // the important Downpour distinction: vanilla map files live in World/, while MSC timeline
            // overrides commonly live in mergedmods/World/. Prefer the resolved merged tree first.
            string merged=FindCaseInsensitiveDirectory(sa,"mergedmods");if(!string.IsNullOrWhiteSpace(merged))AddRegionRoot(merged);
        }
        foreach(string sa in WorldStreamingAssetsRoots(worldPath))
        {
            // Fallback for an install where mergedmods has not been generated yet: inspect installed
            // mod asset roots before the base game. A timeline-specific file still wins over any generic.
            string mods=FindCaseInsensitiveDirectory(sa,"mods");
            if(!string.IsNullOrWhiteSpace(mods)&&Directory.Exists(mods))
            {
                try{foreach(string mod in Directory.EnumerateDirectories(mods))AddRegionRoot(mod);}catch{}
            }
        }
        foreach(string sa in WorldStreamingAssetsRoots(worldPath))AddRegionRoot(sa);
        return result;
    }

    private static string WorldBundledOfficialMapDirectory()
    {
        try
        {
            string root=WorldBundledWorldRoot();
            if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))return string.Empty;
            // The user-supplied official map set is bundled beside the canonical Downpour worlds.
            // It contains both generic map_<region>.txt and the real campaign variants
            // (Artificer/Rivulet/Saint/Spear/Gourmand/Inv where Rain World ships one).
            string downpour=Path.Combine(root,"Downpour");
            return Directory.Exists(downpour)?downpour:root;
        }
        catch{return string.Empty;}
    }

    private static bool WorldPathIsBaseStreamingAssetsWorld(string worldPath)
    {
        try
        {
            string sa=WorldFindAncestorStreamingAssets(worldPath);if(string.IsNullOrWhiteSpace(sa))return false;
            string norm=Path.GetFullPath(worldPath).Replace('\\','/').ToLowerInvariant();
            if(norm.Contains("/mergedmods/")||norm.Contains("/mods/"))return false;
            string baseWorld=(Path.GetFullPath(Path.Combine(sa,"World")).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar).Replace('\\','/').ToLowerInvariant();
            return norm.StartsWith(baseWorld,StringComparison.OrdinalIgnoreCase);
        }
        catch{return false;}
    }

    private static string WorldResolveMapConfigPath(string worldPath,string region,string timeline)
    {
        if(string.IsNullOrWhiteSpace(worldPath))return string.Empty;
        string directDir=Path.GetDirectoryName(worldPath)??string.Empty;
        bool baseInstallWorld=WorldPathIsBaseStreamingAssetsWorld(worldPath);

        // A timeline-specific file beside the selected world always wins. For a detached/project/mod
        // world, its generic map is authoritative too. The one exception is base StreamingAssets/World:
        // AssetManager can override that generic map with a campaign-specific mergedmods file.
        string directSpecific=WorldResolveMapConfigInRegionDirectory(directDir,region,timeline,true);
        if(!string.IsNullOrWhiteSpace(directSpecific))return directSpecific;
        if(!baseInstallWorld)
        {
            string directGeneric=WorldResolveMapConfigInRegionDirectory(directDir,region,timeline,false);
            if(!string.IsNullOrWhiteSpace(directGeneric))return directGeneric;
        }

        var dirs=WorldExternalMapRegionDirectories(worldPath,region).ToList();
        // Never let a base generic map mask a Downpour campaign-specific map in mergedmods/mods.
        foreach(string dir in dirs)
        {
            string specific=WorldResolveMapConfigInRegionDirectory(dir,region,timeline,true);
            if(!string.IsNullOrWhiteSpace(specific))return specific;
        }
        foreach(string dir in dirs)
        {
            string generic=WorldResolveMapConfigInRegionDirectory(dir,region,timeline,false);
            if(!string.IsNullOrWhiteSpace(generic))return generic;
        }

        // Final fail-safe for official/base worlds and detached copies: REX ships the exact Rain World
        // map configs supplied with this build. Never place this ahead of a project/mod/merged map:
        // authored modifications must remain authoritative. This fallback only prevents an official
        // Downpour world from degenerating into auto-layout when the local install lookup is absent.
        string bundled=WorldBundledOfficialMapDirectory();
        if(!string.IsNullOrWhiteSpace(bundled))
        {
            string specific=WorldResolveMapConfigInRegionDirectory(bundled,region,timeline,true);
            if(!string.IsNullOrWhiteSpace(specific))return specific;
            string generic=WorldResolveMapConfigInRegionDirectory(bundled,region,timeline,false);
            if(!string.IsNullOrWhiteSpace(generic))return generic;
        }
        return string.Empty;
    }

    private static int WorldApplyVisualTimelineDevLayout(bool moveEditorRooms)
    {
        string timeline=WorldVisualTimeline();
        string path=currentProject!=null&&currentProject.Kind==RexProjectKind.World
            ?ProjectResolveProjectMapForEditor(currentProject,worldFilePath,worldRegion,timeline)
            :WorldResolveMapConfigPath(worldFilePath,worldRegion,timeline);
        worldMapPath=path;
        var map=WorldReadMapPositions(path);
        WorldUpdateOffscreenCreatureNodeFromMap(map);
        if(map.Count==0)return 0; // no resolved game layout: do not destroy the current/custom metadata
        int applied=0;
        foreach(var room in worldRooms)
        {
            // Map metadata belongs to the selected campaign. Clear it so a room omitted from this
            // campaign cannot keep HasMapPos/devPos from the previous timeline.
            room.HasMapPos=false;room.HasDevMapPos=false;room.CanonMapPos=Vector2.Zero;room.DevMapPos=Vector2.Zero;
            room.MapEditorPos=Vector2.Zero;room.MapLayer=0;room.OriginalMapLayer=0;room.MapSubregion=string.Empty;room.MapRoomWidth=0;room.MapRoomHeight=0;
            if(!map.TryGetValue(room.Name,out var mp))continue;
            room.CanonMapPos=mp.CanonPos;room.DevMapPos=mp.DevPos;room.HasDevMapPos=mp.HasDevPos;room.MapLayer=mp.Layer;room.OriginalMapLayer=mp.Layer;
            room.MapSubregion=mp.Subregion;room.MapRoomWidth=mp.RoomWidth;room.MapRoomHeight=mp.RoomHeight;room.MapEditorPos=new Vector2(mp.CanonPos.X,-mp.CanonPos.Y);room.HasMapPos=true;
            if(moveEditorRooms)
            {
                Vector2 p=mp.HasDevPos?mp.DevPos:mp.CanonPos;
                room.EditorPos=new Vector2(p.X,-p.Y);
            }
            applied++;
        }
        return applied;
    }

    private static void WorldMapApplyAuthoredConfig(string path)
    {
        // A timeline-specific map can legitimately omit rooms that exist in another campaign's map.
        // Clear all map-owned fields first so Canon/Dev/subregion data never leaks across campaigns.
        foreach(var room in worldRooms)
        {
            room.HasMapPos=false;room.HasDevMapPos=false;room.CanonMapPos=Vector2.Zero;room.DevMapPos=Vector2.Zero;
            room.MapEditorPos=Vector2.Zero;room.MapLayer=0;room.OriginalMapLayer=0;
            room.MapSubregion=string.Empty;room.MapRoomWidth=0;room.MapRoomHeight=0;
        }
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path)){WorldUpdateOffscreenCreatureNodeFromMap(null);return;}var entries=WorldReadMapPositions(path);
        WorldUpdateOffscreenCreatureNodeFromMap(entries);
        foreach(var room in worldRooms)
        {
            if(!entries.TryGetValue(room.Name,out var mp))continue;
            room.CanonMapPos=mp.CanonPos;room.DevMapPos=mp.DevPos;room.HasDevMapPos=mp.HasDevPos;
            room.MapEditorPos=new Vector2(mp.CanonPos.X,-mp.CanonPos.Y);room.MapLayer=mp.Layer;room.OriginalMapLayer=mp.Layer;
            room.MapSubregion=mp.Subregion;room.MapRoomWidth=mp.RoomWidth;room.MapRoomHeight=mp.RoomHeight;room.HasMapPos=true;
        }
    }

    private static string WorldMapCurrentDraftKey()
    {
        if(!string.IsNullOrWhiteSpace(worldMapPath))
        {
            try{return Path.GetFullPath(worldMapPath);}catch{return worldMapPath;}
        }
        string timeline=string.IsNullOrWhiteSpace(worldSelectedTimeline)?"NULL":worldSelectedTimeline;
        return "timeline:"+timeline;
    }

    private static void WorldMapStoreCurrentDraft()
    {
        if(!worldMapInitialized)return;
        string key=WorldMapCurrentDraftKey();
        var draft=new WorldMapTimelineDraft{Dirty=worldDirtyMap,ImageDirty=worldDirtyMapImage};
        foreach(var room in worldRooms)
        {
            draft.Rooms[room.Name]=new WorldMapDraftRoom
            {
                CanonEditorPos=room.MapEditorPos,DevPos=room.DevMapPos,HasDevPos=room.HasDevMapPos,Layer=Math.Clamp(room.MapLayer,0,2),
                Subregion=room.MapSubregion??string.Empty,HasMapPos=room.HasMapPos,RoomWidth=room.MapRoomWidth,RoomHeight=room.MapRoomHeight
            };
        }
        foreach(var area in WorldMapCapturePaintAreaUndoSnapshots())draft.PaintAreas.Add(area);
        if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)draft.SelectedPaintAreaId=worldMapPaintAreas[worldMapSelectedPaintArea].Id;
        worldMapTimelineDrafts[key]=draft;
    }

    private static void WorldMapRestoreCurrentDraft()
    {
        if(!worldMapInitialized)return;
        string key=WorldMapCurrentDraftKey();
        if(!worldMapTimelineDrafts.TryGetValue(key,out var draft)||draft==null)return;
        foreach(var room in worldRooms)
        {
            if(!draft.Rooms.TryGetValue(room.Name,out var rs)||rs==null)continue;
            room.HasMapPos=rs.HasMapPos;room.MapEditorPos=rs.CanonEditorPos;room.DevMapPos=rs.DevPos;room.HasDevMapPos=rs.HasDevPos;
            room.MapLayer=Math.Clamp(rs.Layer,0,2);room.MapSubregion=rs.Subregion??string.Empty;room.MapRoomWidth=rs.RoomWidth;room.MapRoomHeight=rs.RoomHeight;
        }
        WorldMapRestorePaintAreaUndoSnapshots(draft.PaintAreas,draft.SelectedPaintAreaId);
        worldDirtyMap=draft.Dirty;worldDirtyMapImage=draft.ImageDirty;
        WorldMapMarkPackedContentDirty();
    }

    private static void WorldMapUnloadTimelineResources()
    {
        WorldSmartMapFlushLearningCache(true);WorldSmartMapCancel();
        WorldMapReleaseRenderedPackedCacheNow();
        foreach(var tex in worldMapRoomTextures.Values)try{tex?.Dispose();}catch{}
        foreach(var area in worldMapPaintAreas)try{area?.Dispose();}catch{}
        worldMapPaintAreas.Clear();worldMapSelectedPaintArea=-1;worldMapRoomSelection.Clear();worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaDragUndoCaptured=false;worldMapPaintAreaHasLastPackedPoint=false;worldMapRenderedRoomDragHasLastPackedPoint=false;
        worldMapRoomTextures.Clear();worldMapRuntimeSizeMismatchRooms.Clear();worldMapConnections.Clear();worldMapPaintAreasAutosaveDirty=false;worldMapInitialized=false;worldDirtyMap=false;worldDirtyMapImage=false;
        worldMapPath=string.Empty;worldMapImagePath=worldMapImageMetaPath=string.Empty;worldMapName=string.Empty;
        worldMapPreviewLayout=null;worldMapAuthoredPreviewLayout=null;worldMapAuthoredOriginMismatch=false;worldMapAuthoredOriginDelta=Vector2.Zero;WorldMapMarkLayerDisplaysDirty();
    }

    private static bool WorldSetSelectedTimeline(string timeline)
    {
        string next=string.IsNullOrWhiteSpace(timeline)?"NULL":timeline.Trim();
        string current=string.IsNullOrWhiteSpace(worldSelectedTimeline)?"NULL":worldSelectedTimeline;
        if(next.Equals(current,StringComparison.OrdinalIgnoreCase))return false;
        // ROOMS can contain multiple rows with the same room name under different timeline clauses.
        // Switching while one of those rows has unsaved connection/prefix edits would make the active
        // authored row ambiguous. Keep that edit explicit instead of silently writing the wrong variant.
        if(worldDirtyConnections)
        {
            worldStatus="Save World before switching timeline: the active ROOMS variant has unsaved connection/condition-prefix edits.";
            return false;
        }
        WorldMapStoreCurrentDraft();
        worldSelectedTimeline=next;
        WorldApplyAllActiveAuthoredVariants();
        WorldMapRefreshConnectionsFromTopology();
        WorldMapTimelineSelectionChanged();
        return true;
    }

    private static void WorldVisualTimelineSelectionChanged()
    {
        // Rendered room cards are campaign-aware too. A resident GPU card used to survive timeline
        // switches even though its ROOM_settings-<Timeline>.txt/Effects/PlacedObjects authority had
        // changed. Drop the static runtime memo/cache synchronously so the next visible card is
        // captured from the newly selected Rain World timeline instead of showing stale DevTools.
        WorldDisposeRuntimeRenderedCache();
        // AirPocket/settings previews are campaign-aware. Invalidate them synchronously on a timeline
        // switch so the hot-path cache can never show the previous campaign while avoiding per-frame I/O.
        WorldInvalidateVisualSettingsCaches();
        // WorldLoader changes topology with the selected timeline; DevInterface.MapPage independently
        // loads map_<region>-<Timeline>.txt and uses fields 3/4 as room devPos. Mirror that exact split:
        // REX keeps its world/connection logic, but reorganizes untouched canonical layouts from the
        // game's campaign map config whenever the timeline changes.
        // Room cards now follow the single active WorldLoader topology; inactive variants remain in
        // the authoring model but are not drawn over the active campaign.

        bool hasEditorSidecar=!string.IsNullOrWhiteSpace(WorldLayoutPath())&&File.Exists(WorldLayoutPath());
        bool moveEditorRooms=WorldIsBundledCanonicalWorldPath(worldFilePath)||(!worldDirtyLayout&&!hasEditorSidecar);
        int applied=WorldApplyVisualTimelineDevLayout(moveEditorRooms);
        if(moveEditorRooms&&applied>0)
            worldStatus=$"{WorldVisualTimelineDisplayName()} layout: {applied} rooms from {Path.GetFileName(worldMapPath)}.";
        else if(moveEditorRooms&&applied==0)
            worldStatus=$"{WorldVisualTimelineDisplayName()} layout: Rain World map config not found; keeping current room positions.";
        string mapSource=string.IsNullOrWhiteSpace(worldMapPath)?"none":(WorldIsBundledCanonicalWorldPath(worldMapPath)?"bundled-official":(WorldPathIsBaseStreamingAssetsWorld(worldMapPath)?"base-install":(worldMapPath.Replace('\\','/').IndexOf("/mergedmods/",StringComparison.OrdinalIgnoreCase)>=0?"mergedmods":(worldMapPath.Replace('\\','/').IndexOf("/mods/",StringComparison.OrdinalIgnoreCase)>=0?"mod":"authored"))));
        Log($"WORLD timeline layout timeline={WorldVisualTimeline()} move={moveEditorRooms} applied={applied} source={mapSource} map={worldMapPath}");
        // Timeline is a content/topology switch, not a camera command. Keep the user's current
        // World Editor viewport; Fit remains explicit through the toolbar button.
    }

    private static void WorldMapTimelineSelectionChanged()
    {
        // Invalidate even when the user is currently in Layout/Creatures so entering Map later cannot
        // show the previous campaign's HUD map. GPU bindings are still replaced lazily next map frame.
        WorldMapUnloadTimelineResources();
        WorldVisualTimelineSelectionChanged();
        if(worldEditMode==WorldEditMode.Map)WorldMapEnsureInitialized();
        // Timeline switching is a view/context change, not a reason to destroy the user's history.
        worldAutoUndoSuppressThisFrame=true;WorldAutoUndoSyncBaseline();
    }

    private static string WorldMapResolveImagePath()
    {
        if(string.IsNullOrWhiteSpace(worldMapPath))return string.Empty;
        string dir=Path.GetDirectoryName(worldMapPath)??string.Empty;
        string png=FindCaseInsensitiveFile(dir,Path.GetFileNameWithoutExtension(worldMapPath)+".png");
        return png;
    }

    private static string WorldMapResolveImageMetaPath(string imagePath)
    {
        if(string.IsNullOrWhiteSpace(imagePath))return string.Empty;
        string dir=Path.GetDirectoryName(imagePath)??string.Empty;
        string stem=Path.GetFileNameWithoutExtension(imagePath);
        if(stem.StartsWith("map_",StringComparison.OrdinalIgnoreCase))stem="map_image_"+stem[4..];
        string candidate=FindCaseInsensitiveFile(dir,stem+".txt");return string.IsNullOrWhiteSpace(candidate)?Path.Combine(dir,stem+".txt"):candidate;
    }

    private static void WorldMapReadRegionVisualProperties()
    {
        worldMapAerialLayers[0]=worldMapAerialLayers[1]=worldMapAerialLayers[2]=false;
        // HUD.Map.STANDARDELEMENTLIST is indexed by sprite, while sprite 0/1/2 sample map layer 2/1/0.
        // CC/SI hard-code sprite indexes 1 and 2 => authored map layers 1 and 0 use MapAerial.
        if(worldRegion.Equals("CC",StringComparison.OrdinalIgnoreCase)||worldRegion.Equals("SI",StringComparison.OrdinalIgnoreCase))
        { worldMapAerialLayers[1]=true;worldMapAerialLayers[0]=true; }
        worldMapWaterColor=new Vector3(.05f,.05f,.8f);
        try
        {
            string properties=WorldMapResolvePropertiesPath(worldFilePath,worldSelectedTimeline);
            if(string.IsNullOrEmpty(properties)&&!string.IsNullOrWhiteSpace(worldMapPath))
            {
                string mapDir=Path.GetDirectoryName(worldMapPath)??string.Empty;
                bool concrete=!string.IsNullOrWhiteSpace(worldSelectedTimeline)&&!worldSelectedTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase);
                if(concrete)properties=FindCaseInsensitiveFile(mapDir,$"properties-{worldSelectedTimeline}.txt");
                if(string.IsNullOrEmpty(properties))properties=FindCaseInsensitiveFile(mapDir,"properties.txt");
            }
            if(string.IsNullOrEmpty(properties))return;
            foreach(string raw in File.ReadLines(properties))
            {
                string line=raw;int comment=line.IndexOf("//",StringComparison.Ordinal);if(comment>=0)line=line[..comment];line=line.Trim();if(line.Length==0)continue;
                int colon=line.IndexOf(':');if(colon<=0)continue;string key=line[..colon].Trim(),value=line[(colon+1)..].Trim();
                if(key.Equals("mapSkyLayers",StringComparison.OrdinalIgnoreCase))
                {
                    worldMapAerialLayers[0]=worldMapAerialLayers[1]=worldMapAerialLayers[2]=false;
                    foreach(string q in value.Split(','))
                    {
                        if(!int.TryParse(q.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int spriteIndex)||spriteIndex<0||spriteIndex>2)continue;
                        int authoredLayer=2-spriteIndex;
                        worldMapAerialLayers[authoredLayer]=true;
                    }
                }
                else if(key.Equals("waterColorOverride",StringComparison.OrdinalIgnoreCase))
                {
                    string[] p=value.Split(',');
                    if(p.Length>=3&&float.TryParse(p[0].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float r)&&float.TryParse(p[1].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float g)&&float.TryParse(p[2].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float b))
                        worldMapWaterColor=new Vector3(Math.Clamp(r,0,1),Math.Clamp(g,0,1),Math.Clamp(b,0,1));
                }
            }
        }
        catch(Exception ex){Log("WORLD MAP properties parse failed: "+ex.Message);}
    }

    private static string WorldMapConnectionPairKey(string a,string b)
        => string.Compare(a,b,StringComparison.OrdinalIgnoreCase)<=0?(a+"|"+b):(b+"|"+a);

    private static bool WorldMapTopologyHasPair(string a,string b)
    {
        if(string.IsNullOrWhiteSpace(a)||string.IsNullOrWhiteSpace(b)||!worldRoomByName.TryGetValue(a,out var ra)||!worldRoomByName.TryGetValue(b,out var rb))return false;
        bool AB=ra.Connections.Any(x=>(x??string.Empty).Trim().Equals(b,StringComparison.OrdinalIgnoreCase));
        bool BA=rb.Connections.Any(x=>(x??string.Empty).Trim().Equals(a,StringComparison.OrdinalIgnoreCase));
        return AB||BA;
    }

    private static bool WorldMapGateVisualTopologyHasPair(string a,string b)
    {
        if(string.IsNullOrWhiteSpace(a)||string.IsNullOrWhiteSpace(b)||!worldRoomByName.TryGetValue(a,out var ra)||!worldRoomByName.TryGetValue(b,out var rb))return false;
        if(!WorldIsGate(ra)&&!WorldIsGate(rb))return false;
        string[] ca=WorldVisualConnections(ra),cb=WorldVisualConnections(rb);
        bool ab=ca.Any(x=>(x??string.Empty).Trim().Equals(b,StringComparison.OrdinalIgnoreCase));
        bool ba=cb.Any(x=>(x??string.Empty).Trim().Equals(a,StringComparison.OrdinalIgnoreCase));
        return ab||ba;
    }

    private static Vector2 WorldMapRuntimeExitTile(WorldRoom room,int exitIndex)
    {
        if(room==null||exitIndex<0)return new Vector2(float.NaN,float.NaN);
        WorldEnsureConnectionShortcutMetadata(room);Vector2 tile=WorldExitShortcutTile(room,exitIndex);
        if(float.IsNaN(tile.X)||float.IsNaN(tile.Y))return tile;
        // Runtime map Connection rows always use Room.LocalCoordinateOfNode(...).Tile with Y=0 at
        // the bottom. Source/Lingo rooms in REX are stored top-down, while runtime room TXT is not.
        if(!room.GeometryRuntimeFormat)
        {
            int h=WorldMapRoomHeight(room);
            tile.X-=room.RuntimeBufferLeft;
            tile.Y=(h-1)-(tile.Y-room.RuntimeBufferTop);
            if(tile.X<0||tile.Y<0||tile.X>=WorldMapRoomWidth(room)||tile.Y>=h)return new Vector2(float.NaN,float.NaN);
        }
        return tile;
    }

    private static int WorldMapExitDirection(WorldRoom room,int exitIndex,int fallback=0)
    {
        if(room==null||exitIndex<0)return Math.Clamp(fallback,0,3);
        try
        {
            WorldEnsureConnectionShortcutMetadata(room);Vector2 tile=WorldExitShortcutTile(room,exitIndex);
            if(float.IsNaN(tile.X)||float.IsNaN(tile.Y)||string.IsNullOrWhiteSpace(room.RoomTxtPath)||(room.GeometryCache==null&&!File.Exists(room.RoomTxtPath)))return Math.Clamp(fallback,0,3);
            ParsedGeometry pg=WorldLoadRoomGeometry(room);int tx=(int)MathF.Round(tile.X),ty=(int)MathF.Round(tile.Y);
            int[,] runtimeDirs={{-1,0},{0,-1},{1,0},{0,1}}; // RWCustom.Custom.fourDirections
            for(int dir=0;dir<4;dir++)
            {
                int dx=runtimeDirs[dir,0],runtimeDy=runtimeDirs[dir,1],dy=room.GeometryRuntimeFormat?runtimeDy:-runtimeDy;
                int x=tx+dx,y=ty+dy;bool solid=true;
                if(x>=0&&y>=0&&x<pg.Width&&y<pg.Height){GeoCell c=pg.Cells[0,x,y];solid=c!=null&&c.Terrain==1;}
                if(!solid)return dir;
            }
        }
        catch(Exception ex){Log($"WORLD MAP direction resolve {room?.Name}[{exitIndex}]: {ex.Message}");}
        return Math.Clamp(fallback,0,3);
    }

    private static WorldMapConnection WorldMapOrientAuthoredConnection(WorldMapConnection c,WorldRoom a,WorldRoom b)
    {
        if(c==null||a==null||b==null)return null;
        bool forward=(c.RoomA??string.Empty).Equals(a.Name,StringComparison.OrdinalIgnoreCase)&&(c.RoomB??string.Empty).Equals(b.Name,StringComparison.OrdinalIgnoreCase);
        bool reverse=(c.RoomB??string.Empty).Equals(a.Name,StringComparison.OrdinalIgnoreCase)&&(c.RoomA??string.Empty).Equals(b.Name,StringComparison.OrdinalIgnoreCase);
        if(!forward&&!reverse)return null;
        return new WorldMapConnection
        {
            RoomA=a.Name,RoomB=b.Name,
            PosA=forward?c.PosA:c.PosB,PosB=forward?c.PosB:c.PosA,
            DirA=forward?c.DirA:c.DirB,DirB=forward?c.DirB:c.DirA
        };
    }

    private static bool WorldMapAuthoredConnectionTileIsEntrance(WorldRoom room,Vector2 runtimeTile)
    {
        if(room==null||float.IsNaN(runtimeTile.X)||float.IsNaN(runtimeTile.Y)||float.IsInfinity(runtimeTile.X)||float.IsInfinity(runtimeTile.Y))return false;
        try
        {
            ParsedGeometry pg=WorldLoadRoomGeometry(room);
            if(pg==null||pg.Width<=0||pg.Height<=0)return false;
            int tx=(int)MathF.Round(runtimeTile.X),runtimeY=(int)MathF.Round(runtimeTile.Y);
            if(Math.Abs(runtimeTile.X-tx)>.01f||Math.Abs(runtimeTile.Y-runtimeY)>.01f)return false;
            int sx=tx,ty=runtimeY;
            if(!room.GeometryRuntimeFormat)
            {
                sx=tx+room.RuntimeBufferLeft;
                ty=room.RuntimeBufferTop+(WorldMapRoomHeight(room)-1-runtimeY);
            }
            if(sx<0||ty<0||sx>=pg.Width||ty>=pg.Height)return false;
            GeoCell c=pg.Cells[0,sx,ty];
            return c!=null&&c.Terrain==7; // REX GeoType ShortcutEntrance
        }
        catch{return false;}
    }

    private static bool WorldMapHasConnectionPair(IEnumerable<WorldMapConnection> rows,string a,string b)
    {
        if(rows==null)return false;string pair=WorldMapConnectionPairKey(a,b);
        foreach(var row in rows)if(row!=null&&WorldMapConnectionPairKey(row.RoomA,row.RoomB).Equals(pair,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    private static WorldMapConnection WorldMapFindAuthoredGateConnection(IReadOnlyList<WorldMapConnection> authored,string a,string b)
    {
        if(authored==null||!worldRoomByName.TryGetValue(a,out var ra)||!worldRoomByName.TryGetValue(b,out var rb))return null;
        foreach(var row in authored)
        {
            WorldMapConnection oriented=WorldMapOrientAuthoredConnection(row,ra,rb);
            if(oriented!=null)return oriented;
        }
        return null;
    }

    private static Vector2 WorldMapRecoverExactShortcutEntranceSourceTile(WorldRoom room,int exitIndex)
    {
        if(room==null||exitIndex<0||string.IsNullOrWhiteSpace(room.RoomTxtPath)||!File.Exists(room.RoomTxtPath))return new Vector2(float.NaN,float.NaN);
        try
        {
            // Do not trust a previously-finalized "metadata ready" flag here. MapPage gets these
            // coordinates from the realized Room, so a Save/Open-World path must be able to rebuild
            // the same shortcut data from the current room TXT on demand.
            ParsedGeometry pg=WorldLoadRoomGeometry(room);
            WorldRefreshExitShortcutMetadata(room,pg);
            if(exitIndex<room.ExitShortcutTiles.Count)
            {
                Vector2 exact=room.ExitShortcutTiles[exitIndex];
                if(float.IsFinite(exact.X)&&float.IsFinite(exact.Y))return exact;
            }
            if(exitIndex>=room.ExitNodeTiles.Count)return new Vector2(float.NaN,float.NaN);

            // ShortcutMapper normally discovers startCoord by walking from every ShortcutEntrance.
            // If that cache could not resolve one edge, recover the SAME physical startCoord from
            // the RoomExit terminal. Only ordinary shortcut-path cells may be crossed; another
            // RoomExit/den/transport node is a hard terminal. Therefore a unique reached Entrance
            // is not a nearest/edge guess -- it is the only entrance in this shortcut component.
            int minX=room.GeometryRuntimeFormat?0:room.RuntimeBufferLeft;
            int minY=room.GeometryRuntimeFormat?0:room.RuntimeBufferTop;
            int maxX=room.GeometryRuntimeFormat?pg.Width:Math.Min(pg.Width,minX+Math.Max(1,room.RuntimeRoomWidth));
            int maxY=room.GeometryRuntimeFormat?pg.Height:Math.Min(pg.Height,minY+Math.Max(1,room.RuntimeRoomHeight));
            bool Inside(int x,int y)=>x>=minX&&y>=minY&&x<maxX&&y<maxY;

            Vector2 rawNode=room.ExitNodeTiles[exitIndex];int sx=(int)MathF.Round(rawNode.X),sy=(int)MathF.Round(rawNode.Y);
            if(!Inside(sx,sy))return new Vector2(float.NaN,float.NaN);
            var queue=new Queue<(int X,int Y)>();var seen=new HashSet<(int X,int Y)>();var entrances=new List<Vector2>();
            queue.Enqueue((sx,sy));seen.Add((sx,sy));
            int[,] dirs={{-1,0},{0,-1},{1,0},{0,1}};
            while(queue.Count>0&&seen.Count<=4096)
            {
                var q=queue.Dequeue();
                for(int d=0;d<4;d++)
                {
                    int nx=q.X+dirs[d,0],ny=q.Y+dirs[d,1];if(!Inside(nx,ny)||!seen.Add((nx,ny)))continue;
                    GeoCell c=pg.Cells[0,nx,ny];if(c==null)continue;
                    if(c.Terrain==7)
                    {
                        entrances.Add(new Vector2(nx,ny));
                        continue;
                    }
                    // shortCut==1 is the tunnel body. Codes 2/3/4/5 are terminal nodes and must
                    // not let this search leak into a neighboring shortcut component.
                    if(WorldShortcutCode(c)==1)queue.Enqueue((nx,ny));
                }
            }
            if(entrances.Count!=1)return new Vector2(float.NaN,float.NaN);
            Vector2 recovered=entrances[0];
            while(room.ExitShortcutTiles.Count<=exitIndex)room.ExitShortcutTiles.Add(new Vector2(float.NaN,float.NaN));
            room.ExitShortcutTiles[exitIndex]=recovered;
            Log($"WORLD MAP recovered exact gate shortcut {room.Name}[{exitIndex}] -> {recovered}");
            return recovered;
        }
        catch(Exception ex){Log($"WORLD MAP exact gate shortcut recovery {room?.Name}[{exitIndex}]: {ex.Message}");return new Vector2(float.NaN,float.NaN);}
    }

    private static Vector2 WorldMapExactRuntimeExitTile(WorldRoom room,int exitIndex)
    {
        if(room==null||exitIndex<0)return new Vector2(float.NaN,float.NaN);
        WorldEnsureConnectionShortcutMetadata(room);
        Vector2 source=new(float.NaN,float.NaN);
        if(exitIndex<room.ExitShortcutTiles.Count)
        {
            Vector2 cached=room.ExitShortcutTiles[exitIndex];
            if(float.IsFinite(cached.X)&&float.IsFinite(cached.Y))source=cached;
        }
        if(!float.IsFinite(source.X)||!float.IsFinite(source.Y))source=WorldMapRecoverExactShortcutEntranceSourceTile(room,exitIndex);
        if(!float.IsFinite(source.X)||!float.IsFinite(source.Y))return new Vector2(float.NaN,float.NaN);

        Vector2 runtime=source;
        if(!room.GeometryRuntimeFormat)
        {
            int h=WorldMapRoomHeight(room);
            runtime.X-=room.RuntimeBufferLeft;
            runtime.Y=(h-1)-(runtime.Y-room.RuntimeBufferTop);
        }
        if(runtime.X<0||runtime.Y<0||runtime.X>=WorldMapRoomWidth(room)||runtime.Y>=WorldMapRoomHeight(room))return new Vector2(float.NaN,float.NaN);
        // LocalCoordinateOfNode for an Exit ultimately returns ShortcutData.startCoord, which is
        // necessarily a TerrainType.ShortcutEntrance. Reject anything else instead of using the
        // old ExitNode fallback that produced visibly offset dots/curves.
        return WorldMapAuthoredConnectionTileIsEntrance(room,runtime)?runtime:new Vector2(float.NaN,float.NaN);
    }

    private static int WorldMapExitDirectionAtRuntimeTile(WorldRoom room,Vector2 runtimeTile,int fallback=0)
    {
        if(room==null||!float.IsFinite(runtimeTile.X)||!float.IsFinite(runtimeTile.Y))return Math.Clamp(fallback,0,3);
        try
        {
            ParsedGeometry pg=WorldLoadRoomGeometry(room);int tx=(int)MathF.Round(runtimeTile.X),runtimeY=(int)MathF.Round(runtimeTile.Y);
            int sx=tx,sy=runtimeY;
            if(!room.GeometryRuntimeFormat)
            {
                sx=tx+room.RuntimeBufferLeft;
                sy=room.RuntimeBufferTop+(WorldMapRoomHeight(room)-1-runtimeY);
            }
            int[,] runtimeDirs={{-1,0},{0,-1},{1,0},{0,1}}; // RWCustom.Custom.fourDirections
            for(int dir=0;dir<4;dir++)
            {
                int dx=runtimeDirs[dir,0],dyRuntime=runtimeDirs[dir,1],dySource=room.GeometryRuntimeFormat?dyRuntime:-dyRuntime;
                int x=sx+dx,y=sy+dySource;bool solid=true;
                if(x>=0&&y>=0&&x<pg.Width&&y<pg.Height){GeoCell c=pg.Cells[0,x,y];solid=c!=null&&c.Terrain==1;}
                if(!solid)return dir;
            }
        }
        catch(Exception ex){Log($"WORLD MAP exact gate direction {room?.Name}: {ex.Message}");}
        return Math.Clamp(fallback,0,3);
    }

    private static void WorldMapAppendGateOnlyConnections(List<WorldMapConnection> result,IReadOnlyList<WorldMapConnection> authoredFallback)
    {
        if(result==null)return;
        foreach(WorldRoom a in worldRooms)
        {
            if(a==null)continue;string[] aVisual=WorldVisualConnections(a);
            for(int ai=0;ai<aVisual.Length;ai++)
            {
                string target=(aVisual[ai]??string.Empty).Trim();
                if(target.Length==0||target.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||target.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase)||!worldRoomByName.TryGetValue(target,out var b)||b==null)continue;
                if(!WorldIsGate(a)&&!WorldIsGate(b))continue;
                if(WorldMapHasConnectionPair(result,a.Name,b.Name))continue;

                // MapPage.SaveMapConfig requires destination.ExitIndex(source) to exist. Do exactly
                // that for gates too; never substitute a free/nearest exit just to make a line.
                int bi=WorldFindVisualReciprocalExit(a,ai,b);if(bi<0)continue;

                // MapPage does not render Connection: coordinates as immutable authoring data. When it
                // saves the map it rebuilds nodePositions from the CURRENT realized room through
                // Room.LocalCoordinateOfNode(index).Tile. Gate room geometry can change while an old
                // map_XX.txt still contains coordinates from a previous bake. Some authored gate rows can
                // even point outside the currently displayed room after the room geometry changes.
                // Therefore live gate geometry is authoritative whenever it can be resolved. The old
                // Connection: row is only a fallback for a room whose geometry is unavailable.
                WorldMapConnection authored=WorldMapFindAuthoredGateConnection(authoredFallback,a.Name,b.Name);

                // IMPORTANT: validate and repair each endpoint independently. An old map row can have
                // only ONE stale side (for example a gate coordinate outside the room after the gate
                // geometry changed) while the opposite endpoint is still the exact MapPage bake for
                // the current room. Rebaking both ends together moves a perfectly valid main gate
                // shortcut just because the other side was stale. Preserve every authored endpoint
                // that is still a real ShortcutEntrance in the CURRENT geometry; only reconstruct the
                // missing/invalid endpoint through Room.LocalCoordinateOfNode-compatible shortcut data.
                bool authoredAValid=authored!=null&&WorldMapAuthoredConnectionTileIsEntrance(a,authored.PosA);
                bool authoredBValid=authored!=null&&WorldMapAuthoredConnectionTileIsEntrance(b,authored.PosB);
                Vector2 pa=authoredAValid?authored.PosA:WorldMapExactRuntimeExitTile(a,ai);
                Vector2 pb=authoredBValid?authored.PosB:WorldMapExactRuntimeExitTile(b,bi);
                bool aValid=float.IsFinite(pa.X)&&float.IsFinite(pa.Y);
                bool bValid=float.IsFinite(pb.X)&&float.IsFinite(pb.Y);
                if(!aValid||!bValid)
                {
                    // Geometry may be unavailable for an external/legacy room. In that case retain the
                    // old MapPage row rather than inventing an endpoint. When current geometry exists
                    // but proves an endpoint stale, never put that known-bad coordinate back.
                    if(authored!=null&&
                       (aValid||authoredAValid)&&
                       (bValid||authoredBValid))
                    {
                        if(!aValid)pa=authored.PosA;
                        if(!bValid)pb=authored.PosB;
                    }
                    else continue;
                }

                int oldDa=authored==null?0:authored.DirA,oldDb=authored==null?0:authored.DirB;
                int dirA=authoredAValid?oldDa:WorldMapExitDirectionAtRuntimeTile(a,pa,oldDa);
                int dirB=authoredBValid?oldDb:WorldMapExitDirectionAtRuntimeTile(b,pb,oldDb);
                if(authored!=null&&(!authoredAValid||!authoredBValid))
                    Log($"WORLD MAP repaired gate endpoint {a.Name}<->{b.Name}: A={(authoredAValid?"kept":authored.PosA+" -> "+pa)} B={(authoredBValid?"kept":authored.PosB+" -> "+pb)}");
                result.Add(new WorldMapConnection
                {
                    RoomA=a.Name,RoomB=b.Name,PosA=pa,PosB=pb,DirA=dirA,DirB=dirB
                });
            }
        }
    }

    private static List<WorldMapConnection> WorldMapBuildTopologyConnections(IReadOnlyList<WorldMapConnection> authoredFallback=null)
    {
        var result=new List<WorldMapConnection>();var done=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fallbackByPair=new Dictionary<string,WorldMapConnection>(StringComparer.OrdinalIgnoreCase);
        if(authoredFallback!=null)foreach(var c in authoredFallback)if(c!=null&&!fallbackByPair.ContainsKey(WorldMapConnectionPairKey(c.RoomA,c.RoomB)))fallbackByPair[WorldMapConnectionPairKey(c.RoomA,c.RoomB)]=c;
        for(int ri=0;ri<worldRooms.Count;ri++)
        {
            WorldRoom a=worldRooms[ri];if(a==null)continue;
            string[] aVisual=WorldVisualConnections(a);
            for(int ai=0;ai<aVisual.Length;ai++)
            {
                string targetName=(aVisual[ai]??string.Empty).Trim();
                if(targetName.Length==0||targetName.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||targetName.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase)||!worldRoomByName.TryGetValue(targetName,out var b)||b==null)continue;
                // Gates are intentionally excluded from the legacy/general resolver. They are baked
                // once, below, through the MapPage-compatible gate path so an older cached
                // ExitShortcutTiles value cannot win merely because it happens to be a valid entrance.
                if(WorldIsGate(a)||WorldIsGate(b))continue;
                string key=WorldMapConnectionPairKey(a.Name,b.Name);if(!done.Add(key))continue;
                int bi=WorldFindReciprocalExit(a,ai,b);
                if(bi<0)
                {
                    // DevInterface.MapPage.SaveMapConfig skips non-reciprocal connections because the
                    // destination has no ExitIndex back to the source. Keep that exact behavior.
                    continue;
                }

                fallbackByPair.TryGetValue(key,out var old);
                WorldMapConnection authored=WorldMapOrientAuthoredConnection(old,a,b);

                // A Connection: row is exactly what MapPage saved from RoomRepresentation.nodePositions.
                // Keep it as the fallback, but resolve the live connection slot with the corrected
                // ShortcutMapper-equivalent path as well. This is important for projects that were
                // already saved by an older broken REX build: an authored row can itself contain the
                // wrong (but otherwise valid) ShortcutEntrance. A successful live resolve repairs it.
                WorldEnsureConnectionShortcutMetadata(a);WorldEnsureConnectionShortcutMetadata(b);
                Vector2 pa=WorldMapRuntimeExitTile(a,ai),pb=WorldMapRuntimeExitTile(b,bi);
                bool freshValid=!float.IsNaN(pa.X)&&!float.IsNaN(pa.Y)&&!float.IsNaN(pb.X)&&!float.IsNaN(pb.Y)&&
                    WorldMapAuthoredConnectionTileIsEntrance(a,pa)&&WorldMapAuthoredConnectionTileIsEntrance(b,pb);
                if(!freshValid)
                {
                    // Geometry unavailable/unsupported: preserving the authored row is safer than
                    // deleting a connection that Rain World already knows how to draw.
                    if(authored!=null)result.Add(authored);
                    continue;
                }
                int oldDa=authored==null?0:authored.DirA,oldDb=authored==null?0:authored.DirB;
                if(authored!=null&&(Vector2.Distance(authored.PosA,pa)>.01f||Vector2.Distance(authored.PosB,pb)>.01f))
                    Log($"WORLD MAP repaired Connection entrance {a.Name}<->{b.Name}: {authored.PosA}/{authored.PosB} -> {pa}/{pb}");
                result.Add(new WorldMapConnection{RoomA=a.Name,RoomB=b.Name,PosA=pa,PosB=pb,DirA=WorldMapExitDirection(a,ai,oldDa),DirB=WorldMapExitDirection(b,bi,oldDb)});
            }
        }
        // Gate support is deliberately isolated from the normal resolver above. The established
        // reciprocal shortcut path stays byte-for-byte equivalent to 0.3.607 for every normal edge.
        WorldMapAppendGateOnlyConnections(result,authoredFallback);

        // MapPage chooses a timeline-specific map file before editing it. REX does the same, but its
        // in-memory World Editor topology can still omit a room/edge because of an inactive authored
        // variant or Conditional Links. Never let that secondary topology view destroy Connection rows
        // which are explicitly present in the resolved map file. Active/current pairs are still owned
        // by the live topology above, so deleting a real active connection continues to remove it.
        if(authoredFallback!=null)
        {
            var resultPairs=new HashSet<string>(result.Where(c=>c!=null).Select(c=>WorldMapConnectionPairKey(c.RoomA,c.RoomB)),StringComparer.OrdinalIgnoreCase);
            foreach(var authored in authoredFallback)
            {
                if(authored==null)continue;string key=WorldMapConnectionPairKey(authored.RoomA,authored.RoomB);if(resultPairs.Contains(key))continue;
                if(!worldRoomByName.TryGetValue(authored.RoomA,out var a)||!worldRoomByName.TryGetValue(authored.RoomB,out var b)||a==null||b==null||!a.HasMapPos||!b.HasMapPos)continue;
                bool aActive=WorldRoomVisibleForVisualTimeline(a),bActive=WorldRoomVisibleForVisualTimeline(b);
                if(aActive&&bActive)continue;
                result.Add(authored);resultPairs.Add(key);
            }
        }
        return result;
    }

    private static void WorldMapReadConnections()
    {
        worldMapConnections.Clear();var authored=new List<WorldMapConnection>();
        if(!string.IsNullOrWhiteSpace(worldMapPath)&&File.Exists(worldMapPath))
        {
            try
            {
                foreach(string raw in File.ReadLines(worldMapPath))
                {
                    string line=raw;int comment=line.IndexOf("//",StringComparison.Ordinal);if(comment>=0)line=line[..comment];line=line.Trim();
                    int colon=line.IndexOf(':');if(colon<=0||!line[..colon].Trim().Equals("Connection",StringComparison.OrdinalIgnoreCase))continue;
                    string[] p=line[(colon+1)..].Split(',');if(p.Length<8)continue;
                    if(!float.TryParse(p[2].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float ax)||!float.TryParse(p[3].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float ay)||
                       !float.TryParse(p[4].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float bx)||!float.TryParse(p[5].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float by)||
                       !int.TryParse(p[6].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int da)||!int.TryParse(p[7].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int db))continue;
                    string a=p[0].Trim(),b=p[1].Trim();
                    // Preserve every Connection row from the resolved map config. The current World
                    // topology is only one timeline view; filtering here used to erase valid map rows
                    // belonging to rooms that are authored in the same map but inactive right now.
                    authored.Add(new WorldMapConnection{RoomA=a,RoomB=b,PosA=new Vector2(ax,ay),PosB=new Vector2(bx,by),DirA=Math.Clamp(da,0,3),DirB=Math.Clamp(db,0,3)});
                }
            }
            catch(Exception ex){Log("WORLD MAP connection parse failed: "+ex.Message);}
        }
        // Resolve connection slots with ShortcutMapper semantics. Authored DevTools rows are kept as
        // a safe fallback when room geometry is unavailable, and stale rows are repaired in memory.
        worldMapConnections.AddRange(WorldMapBuildTopologyConnections(authored));
        if(worldMapConnections.Count==0)worldMapConnections.AddRange(authored);
    }

    private static bool WorldMapSourceBounds(out float minX,out float minY,out float maxX,out float maxY,out int layerHeight)
    {
        // DevInterface.MapRenderOutput.CreateMapTexture bounds every RoomPanel in canonical view.
        // A normal room's MiniMap.size is AbstractRoom.size*3; OffScreenDen has no room texture, so
        // its MiniMap keeps the constructor's 1x1 size but STILL participates in the PNG bounds.
        minX=minY=float.MaxValue;maxX=maxY=float.MinValue;layerHeight=0;bool any=false;
        foreach(WorldRoom room in worldRooms)
        {
            if(!WorldMapRoomRenderedInHud(room))continue;float w=WorldMapRoomWidth(room)*3f,h=WorldMapRoomHeight(room)*3f;
            minX=Math.Min(minX,room.CanonMapPos.X-w*.5f);maxX=Math.Max(maxX,room.CanonMapPos.X+w*.5f);
            minY=Math.Min(minY,room.CanonMapPos.Y-h*.5f);maxY=Math.Max(maxY,room.CanonMapPos.Y+h*.5f);any=true;
        }
        if(worldOffscreenCreatureNodeHasCanonPos)
        {
            Vector2 p=worldOffscreenCreatureNodeCanonPos;
            minX=Math.Min(minX,p.X-.5f);maxX=Math.Max(maxX,p.X+.5f);
            minY=Math.Min(minY,p.Y-.5f);maxY=Math.Max(maxY,p.Y+.5f);any=true;
        }
        if(!any){minX=minY=maxX=maxY=0;return false;}
        layerHeight=(int)((maxY-minY)/3f)+20;return layerHeight>0;
    }

    private static Rectangle WorldMapOriginalRoomRectangle(WorldRoom room,Bitmap source,float minX,float minY,int layerHeight)
    {
        int w=WorldMapRoomWidth(room),h=WorldMapRoomHeight(room);
        int ux=(int)((room.CanonMapPos.X-minX-w*1.5f)/3f)+10;
        int uy=(int)((room.CanonMapPos.Y-minY-h*1.5f)/3f)+Math.Clamp(room.MapLayer,0,2)*layerHeight+10;
        int py=source.Height-(uy+h); // Unity Texture2D y=0 is bottom; System.Drawing y=0 is top.
        return new Rectangle(ux,py,w,h);
    }


    private static Dictionary<string,Rectangle> WorldMapReadImageMeta(Bitmap source)
    {
        var result=new Dictionary<string,Rectangle>(StringComparer.OrdinalIgnoreCase);
        if(source==null||string.IsNullOrWhiteSpace(worldMapImageMetaPath)||!File.Exists(worldMapImageMetaPath))return result;
        try
        {
            foreach(string raw in File.ReadLines(worldMapImageMetaPath))
            {
                string line=raw;int comment=line.IndexOf("//",StringComparison.Ordinal);if(comment>=0)line=line[..comment];
                int colon=line.IndexOf(':');if(colon<=0)continue;string room=line[..colon].Trim();string[] p=line[(colon+1)..].Split(',');if(p.Length<4)continue;
                if(!float.TryParse(p[0].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float x)||
                   !float.TryParse(p[1].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float y)||
                   !float.TryParse(p[2].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float w)||
                   !float.TryParse(p[3].Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float h))continue;
                int ix=(int)x,iy=(int)y,iw=Math.Max(1,(int)w),ih=Math.Max(1,(int)h);
                result[room]=new Rectangle(ix,source.Height-(iy+ih),iw,ih);
            }
        }
        catch(Exception ex){Log("WORLD MAP image-meta parse failed: "+ex.Message);}
        return result;
    }

    private static Bitmap WorldMapBuildFallbackEncodedRoom(WorldRoom room)
    {
        int w=WorldMapRoomWidth(room),h=WorldMapRoomHeight(room);var bmp=new Bitmap(w,h,PixelFormat.Format32bppArgb);
        int bitmapW=bmp.Width,bitmapH=bmp.Height;int[] packed=new int[bitmapW*bitmapH];Array.Fill(packed,unchecked((int)0xFF00FF00));
        try
        {
            if(string.IsNullOrWhiteSpace(room.RoomTxtPath)||(room.GeometryCache==null&&!File.Exists(room.RoomTxtPath)))
            {
                WorldMapWriteBitmapPixels(bmp,new WorldMapUndoPixels{Width=bitmapW,Height=bitmapH,Pixels=packed});return bmp;
            }
            ParsedGeometry pg=WorldLoadRoomGeometry(room);
            w=Math.Min(w,Math.Max(1,room.RuntimeRoomWidth));h=Math.Min(h,Math.Max(1,room.RuntimeRoomHeight));
            // MiniMap water is tile state, not a separate overlay. Start with the room's authored
            // global Water Level and then apply every AirPocket exactly in placed-object order, as
            // Room.ModifyTileWaterLevels() does before DevInterface builds the room map texture.
            bool[] waterMask=WorldBuildRoomWaterMask(room,w,h);
            for(int runtimeY=0;runtimeY<h;runtimeY++)for(int runtimeX=0;runtimeX<w;runtimeX++)
            {
                int sx=runtimeX,sy=runtimeY;
                if(!room.GeometryRuntimeFormat)
                {
                    sx=runtimeX+room.RuntimeBufferLeft;
                    sy=room.RuntimeBufferTop+(h-1-runtimeY);
                }
                if(sx<0||sy<0||sx>=pg.Width||sy>=pg.Height)continue;
                GeoCell c=pg.Cells[0,sx,sy];if(c==null)continue;
                bool water=waterMask[runtimeY*w+runtimeX];
                int red;
                if(c.Terrain==1)red=0;
                else if(c.Terrain is 2 or 3 or 4 or 5 or 6||WorldCellHas(c,1)||WorldCellHas(c,2))red=153;
                else red=255;
                if(c.Terrain==7)red=255;
                int py=h-1-runtimeY;
                if(runtimeX>=0&&runtimeX<bitmapW&&py>=0&&py<bitmapH)packed[py*bitmapW+runtimeX]=unchecked((int)(0xFF000000u|((uint)red<<16)|(uint)(water&&red>0?255:0)));
            }
        }
        catch(Exception ex){Log($"WORLD MAP fallback encode {room.Name}: {ex.Message}");}
        WorldMapWriteBitmapPixels(bmp,new WorldMapUndoPixels{Width=bitmapW,Height=bitmapH,Pixels=packed});
        return bmp;
    }

    private static void WorldMapApplyAirPocketWaterOverrides(WorldRoom room,Bitmap encoded)
    {
        if(room==null||encoded==null)return;
        int width=Math.Min(encoded.Width,Math.Max(1,WorldMapRoomWidth(room)));
        int height=Math.Min(encoded.Height,Math.Max(1,WorldMapRoomHeight(room)));
        if(width<=0||height<=0)return;
        List<WorldAirPocketMapVisual> pockets=WorldReadRoomAirPockets(room);if(pockets.Count==0)return;

        // GetPixel/SetPixel is extremely slow in GDI+ and made AirPocket-compatible map capture scale
        // terribly on large regions. Work on one packed ARGB buffer and upload it back once. Outside
        // AirPocket rectangles every pixel remains byte-for-byte identical to the source crop.
        WorldMapUndoPixels snap=WorldMapCaptureBitmapPixels(encoded);if(snap==null||snap.Pixels==null)return;
        int stride=snap.Width;bool changed=false;
        foreach(WorldAirPocketMapVisual pocket in pockets)
        {
            Vector2 a=Vector2.Min(pocket.Pos,pocket.Pos+pocket.Handle),b=Vector2.Max(pocket.Pos,pocket.Pos+pocket.Handle);
            int minX=Math.Max(WorldRainTilePosition(a.X),0),maxX=Math.Min(WorldRainTilePosition(b.X),width-1);
            int minY=Math.Max(WorldRainTilePosition(a.Y),0),maxY=Math.Min(WorldRainTilePosition(b.Y),height-1);
            if(minX>maxX||minY>maxY)continue;
            int surfaceY=WorldRainTilePosition(a.Y+pocket.WaterLevel);
            for(int runtimeY=minY;runtimeY<=maxY;runtimeY++)
            {
                int py=height-1-runtimeY,row=py*stride;
                for(int runtimeX=minX;runtimeX<=maxX;runtimeX++)
                {
                    int idx=row+runtimeX,argb=snap.Pixels[idx];
                    int r=(argb>>16)&255,g=(argb>>8)&255,bv=argb&255;
                    if(r==0&&g==255&&bv==0)continue;
                    int blue=r>0&&runtimeY<=surfaceY?255:0;
                    if(bv==blue)continue;
                    snap.Pixels[idx]=(argb&unchecked((int)0xFFFFFF00))|blue;changed=true;
                }
            }
        }
        if(changed)WorldMapWriteBitmapPixels(encoded,snap);
    }

    private static void WorldMapRestoreOverlapFromFallback(Bitmap encoded,Bitmap fallback,Rectangle roomRect,Rectangle overlap)
    {
        if(encoded==null||fallback==null||overlap.Width<=0||overlap.Height<=0)return;
        Rectangle local=new(overlap.X-roomRect.X,overlap.Y-roomRect.Y,overlap.Width,overlap.Height);
        local=Rectangle.Intersect(local,new Rectangle(0,0,Math.Min(encoded.Width,fallback.Width),Math.Min(encoded.Height,fallback.Height)));
        if(local.Width<=0||local.Height<=0)return;
        for(int y=local.Top;y<local.Bottom;y++)for(int x=local.Left;x<local.Right;x++)encoded.SetPixel(x,y,fallback.GetPixel(x,y));
    }

    private static void WorldMapCaptureSourceRoomTextures()
    {
        foreach(var old in worldMapRoomTextures.Values)try{old?.Dispose();}catch{}
        worldMapRoomTextures.Clear();worldMapOriginalRoomRects.Clear();
        Bitmap source=null;float minX=0,minY=0,maxX=0,maxY=0;int layerHeight=0;
        try
        {
            if(!string.IsNullOrWhiteSpace(worldMapImagePath)&&File.Exists(worldMapImagePath))source=new Bitmap(worldMapImagePath);
            var imageMeta=WorldMapReadImageMeta(source);
            bool haveBounds=source!=null&&WorldMapSourceBounds(out minX,out minY,out maxX,out maxY,out layerHeight);
            if(haveBounds&&source!=null)
            {
                int expectedW=Math.Max(1,(int)((maxX-minX)/3f)+20),expectedH=Math.Max(1,layerHeight*3);
                if(source.Width!=expectedW||source.Height!=expectedH)haveBounds=false;
            }

            // First resolve every authored rectangle. The packed PNG is a final composite, so a
            // direct crop can contain pixels from a later room that overlaps this one. Knowing all
            // rectangles first lets us repair only those contaminated overlap areas.
            if(source!=null)
            {
                foreach(WorldRoom room in worldRooms)
                {
                    if(!WorldMapRoomRenderedInHud(room))continue;Rectangle r;
                    bool fromMeta=imageMeta.TryGetValue(room.Name,out r);
                    int expectedW=WorldMapRoomWidth(room),expectedH=WorldMapRoomHeight(room);
                    if(fromMeta&&(r.Width!=expectedW||r.Height!=expectedH))
                    {
                        // map_image_XX.txt is DevInterface metadata only. If it describes a different
                        // size than AbstractRoom.size, cropping that PNG would move the visible room
                        // away from HUD.Map.RoomToMapPos (and therefore away from the player marker).
                        worldMapRuntimeSizeMismatchRooms.Add(room.Name);
                        Log($"WORLD MAP image-meta size mismatch {room.Name}: meta {r.Width}x{r.Height}, runtime {expectedW}x{expectedH}; ignoring stale crop.");
                        r=Rectangle.Empty;
                    }
                    else if(!fromMeta)r=haveBounds?WorldMapOriginalRoomRectangle(room,source,minX,minY,layerHeight):Rectangle.Empty;
                    Rectangle safe=Rectangle.Intersect(new Rectangle(0,0,source.Width,source.Height),r);
                    if(!worldMapRuntimeSizeMismatchRooms.Contains(room.Name)&&safe.Width==r.Width&&safe.Height==r.Height&&r.Width==expectedW&&r.Height==expectedH)worldMapOriginalRoomRects[room.Name]=r;
                }
            }

            for(int i=0;i<worldRooms.Count;i++)
            {
                WorldRoom room=worldRooms[i];if(!WorldMapRoomRenderedInHud(room))continue;Bitmap encoded=null;bool original=false;
                using Bitmap fallback=WorldMapBuildFallbackEncodedRoom(room);
                if(source!=null&&worldMapOriginalRoomRects.TryGetValue(room.Name,out Rectangle r))
                {
                    encoded=source.Clone(r,PixelFormat.Format32bppArgb);original=true;
                    // MapRenderOutput paints rooms in world order. Only later rooms on the same HUD
                    // layer can contaminate this room's crop. Replace exactly those pixels with the
                    // isolated per-room encoding; the rest remains byte-for-byte from the vanilla PNG.
                    for(int j=i+1;j<worldRooms.Count;j++)
                    {
                        WorldRoom later=worldRooms[j];
                        if(!WorldMapRoomRenderedInHud(later)||Math.Clamp(later.OriginalMapLayer,0,2)!=Math.Clamp(room.OriginalMapLayer,0,2))continue;
                        if(!worldMapOriginalRoomRects.TryGetValue(later.Name,out Rectangle lr))continue;
                        Rectangle overlap=Rectangle.Intersect(r,lr);if(overlap.Width<=0||overlap.Height<=0)continue;
                        WorldMapRestoreOverlapFromFallback(encoded,fallback,r,overlap);
                    }
                }
                if(encoded==null)encoded=fallback.Clone(new Rectangle(0,0,fallback.Width,fallback.Height),PixelFormat.Format32bppArgb);
                else if(original)WorldMapApplyAirPocketWaterOverrides(room,encoded);
                worldMapRoomTextures[room.Name]=new WorldMapRoomTexture{Encoded=encoded,FromOriginalPng=original};
            }
        }
        catch(Exception ex){Log("WORLD MAP source PNG capture failed: "+ex);}
        finally{try{source?.Dispose();}catch{}}
    }

    private static float WorldMapOutOfFocus(int layer)
    {
        float d=MathF.Abs(Math.Clamp(layer,0,2)-worldMapFocusLayer);
        return Math.Clamp((d-.45f)/(.9f-.45f),0f,1f);
    }

    private static float WorldMapSpriteAlpha(int layer,bool compensateForLayersInFront=false)
    {
        // HUD.Map.Alpha(layer, timeStacker, compensateForLayersInFront) at fade=1 and settled depth.
        layer=Math.Clamp(layer,0,2);
        float d=MathF.Abs(layer-worldMapFocusLayer);
        float t=Math.Clamp((d-.45f)/(.9f-.45f),0f,1f);
        float alpha=1f+(layer==2?.5f-1f:.35f-1f)*t;
        if(compensateForLayersInFront)
        {
            if(layer==1)alpha*=.3f+.7f*WorldMapOutOfFocus(0);
            else if(layer==2)alpha*=.3f+.7f*MathF.Min(WorldMapOutOfFocus(0),WorldMapOutOfFocus(1));
        }
        return alpha;
    }

    private static float WorldMapAlphaOfDefaultMaterial(int layer)
        => .7f*WorldMapSpriteAlpha(layer)*(1f-WorldMapOutOfFocus(layer));

    private static float WorldMapSpriteNormalization()
    {
        // Copied from HUD.Map.Draw: prevents stacked default material from over-darkening the map.
        float product=1f;
        for(int layer=2;layer>=0;layer--)product*=1f-WorldMapAlphaOfDefaultMaterial(layer);
        float v=1f-product;
        // Mathf.InverseLerp(1.2f, .7f, v), including reversed endpoints.
        return Math.Clamp((v-1.2f)/(.7f-1.2f),0f,1f);
    }

    private static float WorldMapEffectiveSpriteAlpha(int layer)
        => WorldMapSpriteAlpha(layer)*WorldMapSpriteNormalization();

    private static float WorldMapLayerProjectionScale(int layer)
    {
        // RoomToMapPos / Map.shader use the same 3.25..4.75 depth scale around HUD.Map.MapScale=4.
        float p=(2-Math.Clamp(layer,0,2))/3f+worldMapFocusLayer/6f;
        return (3.25f+(4.75f-3.25f)*p)/WorldMapHudScale;
    }

    private static int WorldMapStaticShaderArgb(int rawArgb,bool aerial,int layer,int mapX)
    {
        // Fully revealed, static _RAIN=0 equivalent of Map.shader / MapAerial.shader.
        int b=rawArgb&255,g=(rawArgb>>8)&255,r=(rawArgb>>16)&255;
        float rf=r/255f,bf=b/255f;
        float outOfFocus=WorldMapOutOfFocus(layer),spriteAlpha=WorldMapEffectiveSpriteAlpha(layer);
        static int B(float v)=>Math.Clamp((int)MathF.Round(v*255f),0,255);
        int a,outR,outG,outB;
        if(g>127)
        {
            // HUD.Map's sprite covers the full screen. Draw this sentinel-background branch as a
            // full-canvas layer instead of baking a rectangular background into the map texture.
            return 0;
        }
        else if(r>=77&&r<=179&&g==0)
        { a=B(spriteAlpha);outR=outG=outB=255; }
        else if(r<77)
        { a=B(.7f*spriteAlpha*(1f-outOfFocus));outR=outG=outB=0; }
        else
        {
            float waterThreshold=rf*(.5f+.4f*MathF.Sin(mapX*.25f));
            if(bf>waterThreshold)
            {
                a=B(spriteAlpha*(.5f+(.1f-.5f)*outOfFocus));
                outR=B(worldMapWaterColor.X);outG=B(worldMapWaterColor.Y);outB=B(worldMapWaterColor.Z);
            }
            else{a=B(.4f*spriteAlpha*(1f-outOfFocus));outR=outG=outB=64;}
        }
        return (a<<24)|(outR<<16)|(outG<<8)|outB;
    }

    private static uint WorldMapBackgroundColor(int layer)
    {
        float o=WorldMapOutOfFocus(layer),a=WorldMapEffectiveSpriteAlpha(layer);bool aerial=worldMapAerialLayers[Math.Clamp(layer,0,2)];
        Vector4 c=aerial?new Vector4(.25f,.25f,.25f,.4f*a*(1f-o)):new Vector4(0,0,0,.7f*a*(1f-o));
        return ImGui.ColorConvertFloat4ToU32(c);
    }


    // Exact static (_RAIN = 0) CPU port of Futile/Map + Futile/MapAerial from the Rain World
    // shader sources supplied with 0.3.505. The map itself uses bilinear/clamped sampling, just as
    // AssetManager.SafeWWWLoadTexture(... crispPixels:false) does in HUD.Map. A fully revealed
    // discover/reveal texture is reconstructed with HUD.Map.DiscoverResolution = 7.
    private static readonly Vector3 WorldMapRainWorldMapColor=new(.38133332f,.32f,.48f); // HSL2RGB(.730555534,.2,.4)

    private static Vector4 WorldMapArgbToFloat4(int argb)
        => new(((argb>>16)&255)/255f,((argb>>8)&255)/255f,(argb&255)/255f,((uint)argb>>24)/255f);

    private static int WorldMapFloat4ToArgb(Vector4 c)
    {
        static int B(float v)=>Math.Clamp((int)MathF.Round(Math.Clamp(v,0f,1f)*255f),0,255);
        return (B(c.W)<<24)|(B(c.X)<<16)|(B(c.Y)<<8)|B(c.Z);
    }

    private static Vector4 WorldMapSamplePackedBilinear(int[] pixels,int width,int height,float u,float v)
    {
        if(pixels==null||pixels.Length==0||width<=0||height<=0)return Vector4.Zero;
        u=Math.Clamp(u,0f,1f);v=Math.Clamp(v,0f,1f);
        float fx=u*width-.5f,fy=v*height-.5f; // Unity bilinear texel-centre convention
        int x0=(int)MathF.Floor(fx),y0=(int)MathF.Floor(fy);float tx=fx-x0,ty=fy-y0;
        int x1=x0+1,y1=y0+1;x0=Math.Clamp(x0,0,width-1);x1=Math.Clamp(x1,0,width-1);y0=Math.Clamp(y0,0,height-1);y1=Math.Clamp(y1,0,height-1);
        // Texture2D UV origin is bottom-left; System.Drawing bitmap rows are top-left. Interpolate
        // packed channels directly instead of allocating/converting four Vector4 values per sample.
        int c00=pixels[(height-1-y0)*width+x0],c10=pixels[(height-1-y0)*width+x1],c01=pixels[(height-1-y1)*width+x0],c11=pixels[(height-1-y1)*width+x1];
        static float Ch(int c,int shift)=>(c>>shift)&255;
        float r0=Ch(c00,16)+(Ch(c10,16)-Ch(c00,16))*tx,r1=Ch(c01,16)+(Ch(c11,16)-Ch(c01,16))*tx;
        float g0=Ch(c00,8)+(Ch(c10,8)-Ch(c00,8))*tx,g1=Ch(c01,8)+(Ch(c11,8)-Ch(c01,8))*tx;
        float b0=Ch(c00,0)+(Ch(c10,0)-Ch(c00,0))*tx,b1=Ch(c01,0)+(Ch(c11,0)-Ch(c01,0))*tx;
        float a0=Ch(c00,24)+(Ch(c10,24)-Ch(c00,24))*tx,a1=Ch(c01,24)+(Ch(c11,24)-Ch(c01,24))*tx;
        const float inv=1f/255f;return new Vector4((r0+(r1-r0)*ty)*inv,(g0+(g1-g0)*ty)*inv,(b0+(b1-b0)*ty)*inv,(a0+(a1-a0)*ty)*inv);
    }

    private static int WorldMapPackedUnityPixel(int[] pixels,int width,int height,int x,int yBottom)
    {
        x=Math.Clamp(x,0,width-1);yBottom=Math.Clamp(yBottom,0,height-1);
        return pixels[(height-1-yBottom)*width+x];
    }

    private static float[] WorldMapBuildFullyRevealedFog(int[] packed,int width,int height,out int fogW,out int fogH)
    {
        const int discoverResolution=7;
        fogW=Math.Max(1,(int)(width/(float)discoverResolution));fogH=Math.Max(1,(int)(height/(float)discoverResolution));
        float[] fog=new float[fogW*fogH];
        static bool Sentinel(int argb)=>((argb>>16)&255)==0&&((argb>>8)&255)==255&&(argb&255)==0;
        // HUD.Map with setup.revealMap: a discover pixel is hidden only when both diagonal map
        // samples are the pure green MapRenderOutput sentinel. RevealAllDiscovered then copies it.
        for(int y=0;y<fogH;y++)for(int x=0;x<fogW;x++)
        {
            int p1=WorldMapPackedUnityPixel(packed,width,height,x*discoverResolution,y*discoverResolution);
            int p2=WorldMapPackedUnityPixel(packed,width,height,(x+1)*discoverResolution,(y+1)*discoverResolution);
            fog[y*fogW+x]=(Sentinel(p1)&&Sentinel(p2))?0f:1f;
        }
        return fog;
    }

    private static void WorldMapPatchFullyRevealedFog(Rectangle packedRect)
    {
        if(worldMapRenderedPackedLayout==null||worldMapRenderedPackedPixels==null||worldMapRenderedPackedPixels.Length==0||worldMapRenderedFog==null||worldMapRenderedFog.Length==0)return;
        const int discoverResolution=7;
        int width=worldMapRenderedPackedLayout.Width,height=worldMapRenderedPackedLayout.Height;
        if(width<=0||height<=0||worldMapRenderedFogW<=0||worldMapRenderedFogH<=0)return;
        packedRect=Rectangle.Intersect(packedRect,new Rectangle(0,0,width,height));if(packedRect.Width<=0||packedRect.Height<=0)return;
        static bool Sentinel(int argb)=>((argb>>16)&255)==0&&((argb>>8)&255)==255&&(argb&255)==0;

        // A discover cell samples x*7 and (x+1)*7, so one neighbouring cell on the low side may
        // depend on a changed packed texel. Bitmap Y is top-down while the fog grid is bottom-up.
        int fx0=Math.Max(0,packedRect.Left/discoverResolution-1);
        int fx1=Math.Min(worldMapRenderedFogW-1,(packedRect.Right-1)/discoverResolution+1);
        int bottomMin=Math.Max(0,height-packedRect.Bottom),bottomMax=Math.Max(0,height-1-packedRect.Top);
        int fy0=Math.Max(0,bottomMin/discoverResolution-1);
        int fy1=Math.Min(worldMapRenderedFogH-1,bottomMax/discoverResolution+1);
        for(int fy=fy0;fy<=fy1;fy++)for(int fx=fx0;fx<=fx1;fx++)
        {
            int p1=WorldMapPackedUnityPixel(worldMapRenderedPackedPixels,width,height,fx*discoverResolution,fy*discoverResolution);
            int p2=WorldMapPackedUnityPixel(worldMapRenderedPackedPixels,width,height,(fx+1)*discoverResolution,(fy+1)*discoverResolution);
            worldMapRenderedFog[fy*worldMapRenderedFogW+fx]=(Sentinel(p1)&&Sentinel(p2))?0f:1f;
        }
    }

    private static float WorldMapSampleFogBilinear(float[] fog,int width,int height,float u,float v)
    {
        if(fog==null||fog.Length==0)return 1f;
        u=Math.Clamp(u,0f,1f);v=Math.Clamp(v,0f,1f);
        float fx=u*width-.5f,fy=v*height-.5f;int x0=(int)MathF.Floor(fx),y0=(int)MathF.Floor(fy);float tx=fx-x0,ty=fy-y0;
        int x1=x0+1,y1=y0+1;x0=Math.Clamp(x0,0,width-1);x1=Math.Clamp(x1,0,width-1);y0=Math.Clamp(y0,0,height-1);y1=Math.Clamp(y1,0,height-1);
        float a=fog[y0*width+x0]+(fog[y0*width+x1]-fog[y0*width+x0])*tx;
        float b=fog[y1*width+x0]+(fog[y1*width+x1]-fog[y1*width+x0])*tx;
        return a+(b-a)*ty;
    }

    private static float[] WorldMapBuildRadialLut(bool aerial)
    {
        var t=new float[WorldMapRadialLutSize+1];
        for(int i=0;i<=WorldMapRadialLutSize;i++)
        {
            float d=i/(float)WorldMapRadialLutSize;
            t[i]=aerial?(1f-d)*MathF.Pow(d,4f+2f*d)*2f:.275f*MathF.Pow(d,3.14f);
        }
        return t;
    }

    private static float WorldMapRadialMagnitude(float d,bool aerial)
    {
        d=Math.Clamp(d,0f,1f);float f=d*WorldMapRadialLutSize;int i=Math.Min(WorldMapRadialLutSize-1,(int)f);float q=f-i;
        float[] t=aerial?worldMapAerialRadialLut:worldMapNormalRadialLut;return t[i]+(t[i+1]-t[i])*q;
    }

    private static float[] WorldMapBuildSineLut()
    {
        var t=new float[WorldMapSineLutSize+1];for(int i=0;i<=WorldMapSineLutSize;i++)t[i]=MathF.Sin(i/(float)WorldMapSineLutSize*MathF.PI*2f);return t;
    }

    private static float WorldMapFastSin(float phase)
    {
        const float invTau=1f/(MathF.PI*2f);float turns=phase*invTau;turns-=MathF.Floor(turns);float f=turns*WorldMapSineLutSize;int i=Math.Min(WorldMapSineLutSize-1,(int)f);float q=f-i;return worldMapSineLut[i]+(worldMapSineLut[i+1]-worldMapSineLut[i])*q;
    }

    private static int WorldMapBlendOverArgb(int dst,Vector4 src)
    {
        float sa=Math.Clamp(src.W,0f,1f),ia=1f-sa;
        int dr=(dst>>16)&255,dg=(dst>>8)&255,db=dst&255;
        int r=Math.Clamp((int)MathF.Round(src.X*255f*sa+dr*ia),0,255),g=Math.Clamp((int)MathF.Round(src.Y*255f*sa+dg*ia),0,255),b=Math.Clamp((int)MathF.Round(src.Z*255f*sa+db*ia),0,255);
        return unchecked((int)0xFF000000)|(r<<16)|(g<<8)|b;
    }

    private static Vector2 WorldMapShaderDisplacement(float uvX,float uvY,int mapW,int mapH,bool aerial)
    {
        // Literal Map.shader / MapAerial.shader screen-space sampling warp. _mapSize is one HUD
        // layer (mapTexture.width, mapTexture.height/3), not the full three-slice texture.
        Vector2 delta=new(uvX-.5f,uvY-.5f);float len=delta.Length();
        if(len<=.0000001f)return Vector2.Zero;
        float dst=Math.Clamp(len,0f,1f);delta/=len;
        float magnitude=WorldMapRadialMagnitude(dst,aerial);
        Vector2 displace=delta*magnitude;displace.Y*=.5f/3f;
        displace.X/=Math.Max(.000001f,mapW/500f);
        displace.Y/=Math.Max(.000001f,mapH/500f);
        return displace;
    }

    private readonly struct WorldMapPreparedShaderLayer
    {
        public readonly int Layer;
        public readonly bool Aerial;
        public readonly float H,DepthScale,Low,High,OutFocus,SpriteAlpha;
        public WorldMapPreparedShaderLayer(int layer,bool aerial,float normalization)
        {
            Layer=Math.Clamp(layer,0,2);Aerial=aerial;H=Layer*.5f;
            float clrY=(2-Layer)/3f+worldMapFocusLayer/6f;
            DepthScale=3.25f+(4.75f-3.25f)*clrY;
            Low=(2f*H)/3f;High=(1f+2f*H)/3f;
            OutFocus=WorldMapOutOfFocus(Layer);
            SpriteAlpha=WorldMapSpriteAlpha(Layer)*normalization;
        }
    }

    private static Vector4 WorldMapRunRainWorldMapShaderPrepared(int[] packed,int packedW,int packedH,float[] fog,int fogW,int fogH,in WorldMapPreparedShaderLayer state,float uvX,float uvY,int screenW,int screenH,Vector2 displace)
    {
        int mapW=Math.Max(1,packedW),mapH=Math.Max(1,packedH/3);
        float grabX=.5f+(uvX-.5f)*(screenW/(float)mapW)/state.DepthScale-displace.X;
        float grabY=.5f/3f+(2f*state.H)/3f+((uvY-.5f)*(screenH/(float)mapH)/state.DepthScale)/3f-displace.Y;
        if(!float.IsFinite(grabX)||!float.IsFinite(grabY)||grabX<0f||grabX>1f||grabY<state.Low||grabY>state.High)return Vector4.Zero;

        Vector4 grab=WorldMapSamplePackedBilinear(packed,packedW,packedH,grabX,grabY);
        float fogSample=WorldMapSampleFogBilinear(fog,fogW,fogH,grabX,grabY);
        if(grab.Y>.5f||fogSample<.5f)
            return state.Aerial?new Vector4(.25f,.25f,.25f,.4f*state.SpriteAlpha*(1f-state.OutFocus)):new Vector4(0f,0f,0f,.7f*state.SpriteAlpha*(1f-state.OutFocus));

        float lght=grab.X;
        if(lght>=.3f&&lght<=.7f&&grab.Y==0f)return new Vector4(1f,1f,1f,state.SpriteAlpha);
        if(lght<.3f)
        {
            if(state.Aerial&&fogSample<.54f)return new Vector4(WorldMapRainWorldMapColor,state.SpriteAlpha);
            return new Vector4(0f,0f,0f,.7f*state.SpriteAlpha*(1f-state.OutFocus));
        }
        float waterThreshold=grab.X*(.5f+.4f*WorldMapFastSin(grabX*mapW*.25f));
        if(grab.Z>waterThreshold)return new Vector4(worldMapWaterColor,state.SpriteAlpha*(.5f+(.1f-.5f)*state.OutFocus));
        if(state.Aerial)return new Vector4(.25f,.25f,.25f,.4f*state.SpriteAlpha*(1f-state.OutFocus));
        if(fogSample<.54f)return new Vector4(WorldMapRainWorldMapColor,state.SpriteAlpha);
        return new Vector4(.25f,.25f,.25f,.4f*state.SpriteAlpha*(1f-state.OutFocus));
    }

    private static Vector4 WorldMapRunRainWorldMapShader(int[] packed,int packedW,int packedH,float[] fog,int fogW,int fogH,int layer,bool aerial,float uvX,float uvY,int screenW,int screenH)
    {
        int mapW=Math.Max(1,packedW),mapH=Math.Max(1,packedH/3);

        float h=layer*.5f; // shader clr.z: layer 0/1/2 => 0/.5/1
        float clrY=(2-Math.Clamp(layer,0,2))/3f+worldMapFocusLayer/6f;
        float depthScale=3.25f+(4.75f-3.25f)*clrY;
        Vector2 displace=WorldMapShaderDisplacement(uvX,uvY,mapW,mapH,aerial);
        float grabX=.5f+(uvX-.5f)*(screenW/(float)mapW)/depthScale-displace.X;
        float grabY=.5f/3f+(2f*h)/3f+((uvY-.5f)*(screenH/(float)mapH)/depthScale)/3f-displace.Y;
        float low=(2f*h)/3f,high=(1f+2f*h)/3f;

        // The real HUD normally shows a viewport smaller than the map texture.  REX's Rendered
        // overview intentionally uses a much larger virtual screen so an entire huge region fits.
        // Sampling that synthetic viewport outside the map and then clamping the UV replicated the
        // outermost texel across thousands of screen pixels.  DT exposes this badly because several
        // very large/edge-touching rooms make the border non-green: the result is the giant diagonal
        // white/black streaks seen in the editor.  Outside a layer slice is editor background, not an
        // infinitely stretched edge texel.  This changes preview sampling ONLY; packed map positions,
        // map_XX.png dimensions and Save Map coordinates stay untouched.
        if(!float.IsFinite(grabX)||!float.IsFinite(grabY)||grabX<0f||grabX>1f||grabY<low||grabY>high)return Vector4.Zero;

        Vector4 grab=WorldMapSamplePackedBilinear(packed,packedW,packedH,grabX,grabY);
        float fogSample=WorldMapSampleFogBilinear(fog,fogW,fogH,grabX,grabY);
        float outFocus=WorldMapOutOfFocus(layer),spriteAlpha=WorldMapEffectiveSpriteAlpha(layer);
        if(grab.Y>.5f||fogSample<.5f)
            return aerial?new Vector4(.25f,.25f,.25f,.4f*spriteAlpha*(1f-outFocus)):new Vector4(0f,0f,0f,.7f*spriteAlpha*(1f-outFocus));

        float lght=grab.X;
        if(lght>=.3f&&lght<=.7f&&grab.Y==0f)return new Vector4(1f,1f,1f,spriteAlpha);
        if(lght<.3f)
        {
            if(aerial&&fogSample<.54f)return new Vector4(WorldMapRainWorldMapColor,spriteAlpha);
            return new Vector4(0f,0f,0f,.7f*spriteAlpha*(1f-outFocus));
        }
        // _RAIN = 0 snapshot. ProcessManager animates _RAIN in-game; freezing it here makes the
        // authoring preview deterministic while preserving the exact shader state at t=0.
        float waterThreshold=grab.X*(.5f+.4f*WorldMapFastSin(grabX*mapW*.25f));
        if(grab.Z>waterThreshold)return new Vector4(worldMapWaterColor,spriteAlpha*(.5f+(.1f-.5f)*outFocus));
        if(aerial)return new Vector4(.25f,.25f,.25f,.4f*spriteAlpha*(1f-outFocus));
        if(fogSample<.54f)return new Vector4(WorldMapRainWorldMapColor,spriteAlpha);
        return new Vector4(.25f,.25f,.25f,.4f*spriteAlpha*(1f-outFocus));
    }

    private static Vector4 WorldMapBlendOver(Vector4 dst,Vector4 src)
    {
        float sa=Math.Clamp(src.W,0f,1f),ia=1f-sa;
        // The preview target starts opaque (#343639), so standard SrcAlpha/OneMinusSrcAlpha stays opaque.
        return new Vector4(src.X*sa+dst.X*ia,src.Y*sa+dst.Y*ia,src.Z*sa+dst.Z*ia,1f);
    }

    private static Vector2 WorldMapComputeRenderedVirtualScreen(WorldMapPackedLayout layout,Vector2 outputSize)
    {
        if(layout==null)return Vector2.Max(Vector2.One,outputSize);
        // Map.shader samples around _mapPan using (_screenSize/_mapSize)/depth. A real 1920x1080
        // HUD is intentionally a viewport, so a large region cannot all fit at once. Rendered preview
        // is an editor overview: keep the exact shader but give it a virtual screen large enough to
        // sample the complete packed layer, then downsample that virtual screen to the ImGui canvas.
        float maxDepth=3.25f;
        bool any=false;
        for(int layer=0;layer<3;layer++)if(worldMapVisibleLayers[layer])
        {
            any=true;maxDepth=Math.Max(maxDepth,WorldMapLayerProjectionScale(layer)*WorldMapHudScale);
        }
        if(!any)maxDepth=4.75f;

        // At a screen corner the supplied Map/MapAerial shaders can displace inward by about
        // 32.75 map pixels on X and 16.4 on Y after their aspect compensation. Give that exact
        // shader room plus a tiny safety margin so edge rooms are not clipped by the warp.
        float minW=Math.Max(1f,layout.Width)*maxDepth+70f*maxDepth;
        float minH=Math.Max(1f,layout.LayerHeight)*maxDepth+40f*maxDepth;

        // Preserve the editor canvas aspect ratio. We only expand the virtual screen; never squeeze
        // either axis, so the full map remains visible without non-uniform stretching.
        float outW=Math.Max(1f,outputSize.X),outH=Math.Max(1f,outputSize.Y),aspect=outW/outH;
        if(minW/Math.Max(1f,minH)<aspect)minW=minH*aspect;else minH=minW/aspect;
        return new Vector2(MathF.Ceiling(minW),MathF.Ceiling(minH));
    }

    private static float WorldMapRenderedSupersample(Vector2 canvasSize)
    {
        // The CPU shader is a compatibility fallback, not the interactive navigation path. Keep its
        // cost bounded to roughly one screen's worth of pixels and let the GPU scale the resident
        // texture. On very large panels a modest downsample is far cheaper than multi-million-pixel
        // CPU Map.shader passes and is visually hidden once the camera settles/rebases.
        float w=Math.Max(1f,canvasSize.X),h=Math.Max(1f,canvasSize.Y);
        const float wanted=1f,maxPixels=1800000f,maxSide=2048f,minScale=.70f;
        float pixelCap=MathF.Sqrt(maxPixels/Math.Max(1f,w*h));
        float sideCap=Math.Min(maxSide/w,maxSide/h);
        float scale=Math.Clamp(Math.Min(wanted,Math.Min(pixelCap,sideCap)),minScale,wanted);
        // Eighth-step quantization prevents tiny splitter/window changes from churning texture sizes.
        return Math.Clamp(MathF.Floor(scale*8f)/8f,minScale,wanted);
    }

    private static Bitmap WorldMapRenderRainWorldHudBitmap(int[] src,int packedW,int packedH,float[] fog,int fogW,int fogH,WorldMapPackedLayout layout,int outputW,int outputH,int virtualScreenW,int virtualScreenH,float viewZoom,Vector2 viewPan,int canvasW,int canvasH,out int[] renderedPixels)
    {
        outputW=Math.Max(1,outputW);outputH=Math.Max(1,outputH);
        virtualScreenW=Math.Max(1,virtualScreenW);virtualScreenH=Math.Max(1,virtualScreenH);
        canvasW=Math.Max(1,canvasW);canvasH=Math.Max(1,canvasH);
        packedW=Math.Max(1,packedW);packedH=Math.Max(1,packedH);
        viewZoom=Math.Max(.001f,viewZoom);
        float invZoom=1f/viewZoom,panNormX=viewPan.X/canvasW,panNormY=viewPan.Y/canvasH;
        int[] dst=new int[outputW*outputH];
        Vector4 baseColor=new(52f/255f,54f/255f,57f/255f,1f);float aerialBlack=WorldMapAerialBackgroundAlpha();
        if(aerialBlack>0f)baseColor=WorldMapBlendOver(baseColor,new Vector4(0,0,0,aerialBlack));
        int baseArgb=WorldMapFloat4ToArgb(baseColor);Array.Fill(dst,baseArgb);

        // Same container order as HUD.Map: mapSprites[0..2] == authored layers 2..0.
        for(int layer=2;layer>=0;layer--)
        {
            if(!worldMapVisibleLayers[layer])continue;bool aerial=worldMapAerialLayers[layer];
            System.Threading.Tasks.Parallel.For(0,outputH,worldMapRenderedParallelOptions,yTop=>
            {
                // Render the currently inspected editor viewport directly. qTop is the pixel's final
                // canvas coordinate; inverse editor zoom/pan maps it back into the full-map HUD snapshot.
                // This is mathematically the inverse of WorldMapHudPointToCanvas, but happens BEFORE
                // Map/MapAerial sampling, so distant rooms regain full pixel density when centered/zoomed.
                float qTop=(yTop+.5f)/outputH;
                float baseTop=.5f+(qTop-.5f-panNormY)*invZoom;
                if(baseTop<0f||baseTop>1f)return;
                float uvY=1f-baseTop;int row=yTop*outputW;
                for(int x=0;x<outputW;x++)
                {
                    float qX=(x+.5f)/outputW;
                    float uvX=.5f+(qX-.5f-panNormX)*invZoom;
                    if(uvX<0f||uvX>1f)continue;
                    Vector4 fg=WorldMapRunRainWorldMapShader(src,packedW,packedH,fog,fogW,fogH,layer,aerial,uvX,uvY,virtualScreenW,virtualScreenH);
                    if(fg.W<=0f)continue;dst[row+x]=WorldMapBlendOverArgb(dst[row+x],fg);
                }
            });
        }

        Bitmap result=new(outputW,outputH,PixelFormat.Format32bppArgb);BitmapData dd=result.LockBits(new Rectangle(0,0,outputW,outputH),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
        try
        {
            if(dd.Stride==outputW*4)Marshal.Copy(dst,0,dd.Scan0,dst.Length);
            else for(int y=0;y<outputH;y++)Marshal.Copy(dst,y*outputW,IntPtr.Add(dd.Scan0,y*dd.Stride),outputW);
        }
        finally{result.UnlockBits(dd);}
        renderedPixels=dst;
        return result;
    }

    private static void WorldMapRenderRainWorldHudRectInPlace(int[] dst,Rectangle updateRect,int[] src,int packedW,int packedH,float[] fog,int fogW,int fogH,int outputW,int outputH,int virtualScreenW,int virtualScreenH,float viewZoom,Vector2 viewPan,int canvasW,int canvasH)
    {
        if(dst==null||dst.Length!=outputW*outputH||src==null||src.Length==0)return;
        updateRect=Rectangle.Intersect(updateRect,new Rectangle(0,0,outputW,outputH));if(updateRect.Width<=0||updateRect.Height<=0)return;
        virtualScreenW=Math.Max(1,virtualScreenW);virtualScreenH=Math.Max(1,virtualScreenH);canvasW=Math.Max(1,canvasW);canvasH=Math.Max(1,canvasH);packedW=Math.Max(1,packedW);packedH=Math.Max(1,packedH);
        viewZoom=Math.Max(.001f,viewZoom);float invZoom=1f/viewZoom,panNormX=viewPan.X/canvasW,panNormY=viewPan.Y/canvasH;
        Vector4 baseColor=new(52f/255f,54f/255f,57f/255f,1f);float aerialBlack=WorldMapAerialBackgroundAlpha();
        if(aerialBlack>0f)baseColor=WorldMapBlendOver(baseColor,new Vector4(0,0,0,aerialBlack));int baseArgb=WorldMapFloat4ToArgb(baseColor);

        // HUD alpha/focus and the expensive normalization are frame constants, not pixel values.
        // Prepare them once instead of recursively recomputing all three layers millions of times.
        float normalization=WorldMapSpriteNormalization();
        WorldMapPreparedShaderLayer layer0=new(0,worldMapAerialLayers[0],normalization);
        WorldMapPreparedShaderLayer layer1=new(1,worldMapAerialLayers[1],normalization);
        WorldMapPreparedShaderLayer layer2=new(2,worldMapAerialLayers[2],normalization);
        bool needNormal=false,needAerial=false;
        for(int layer=0;layer<3;layer++)if(worldMapVisibleLayers[layer])
        {
            if(worldMapAerialLayers[layer])needAerial=true;else needNormal=true;
        }
        int mapW=Math.Max(1,packedW),mapH=Math.Max(1,packedH/3);

        System.Threading.Tasks.Parallel.For(updateRect.Top,updateRect.Bottom,worldMapRenderedParallelOptions,yTop=>
        {
            float qTop=(yTop+.5f)/outputH;float baseTop=.5f+(qTop-.5f-panNormY)*invZoom;int row=yTop*outputW;
            for(int x=updateRect.Left;x<updateRect.Right;x++)
            {
                int color=baseArgb;
                if(baseTop>=0f&&baseTop<=1f)
                {
                    float uvY=1f-baseTop;float qX=(x+.5f)/outputW;float uvX=.5f+(qX-.5f-panNormX)*invZoom;
                    if(uvX>=0f&&uvX<=1f)
                    {
                        // Map.shader displacement depends on screen UV + map size + aerial mode only;
                        // all layers of the same kind share it for this pixel. Compute each variant once.
                        Vector2 normalDisplace=needNormal?WorldMapShaderDisplacement(uvX,uvY,mapW,mapH,false):Vector2.Zero;
                        Vector2 aerialDisplace=needAerial?WorldMapShaderDisplacement(uvX,uvY,mapW,mapH,true):Vector2.Zero;
                        for(int layer=2;layer>=0;layer--)
                        {
                            if(!worldMapVisibleLayers[layer])continue;
                            WorldMapPreparedShaderLayer state=layer==2?layer2:(layer==1?layer1:layer0);
                            Vector2 displace=state.Aerial?aerialDisplace:normalDisplace;
                            Vector4 fg=WorldMapRunRainWorldMapShaderPrepared(src,packedW,packedH,fog,fogW,fogH,in state,uvX,uvY,virtualScreenW,virtualScreenH,displace);
                            if(fg.W<=0f)continue;color=WorldMapBlendOverArgb(color,fg);
                        }
                    }
                }
                dst[row+x]=color;
            }
        });
    }


    private static Rectangle WorldMapPackedPatchToRenderedRect((int Layer,Rectangle Rect) patch,int renderW,int renderH,int canvasW,int canvasH)
    {
        if(worldMapPreviewLayout==null||canvasW<=0||canvasH<=0||renderW<=0||renderH<=0)return Rectangle.Empty;
        Rectangle pr=patch.Rect;int layer=Math.Clamp(patch.Layer,0,2);
        float bz=MathF.Max(.001f,worldMapRenderedBakedZoom);Vector2 bp=worldMapRenderedBakedPan;
        Vector2 c0=WorldMapPackedPointToCanvasForView(new Vector2(pr.Left,pr.Top),layer,Vector2.Zero,new Vector2(canvasW,canvasH),bz,bp);
        Vector2 c1=WorldMapPackedPointToCanvasForView(new Vector2(pr.Right,pr.Top),layer,Vector2.Zero,new Vector2(canvasW,canvasH),bz,bp);
        Vector2 c2=WorldMapPackedPointToCanvasForView(new Vector2(pr.Right,pr.Bottom),layer,Vector2.Zero,new Vector2(canvasW,canvasH),bz,bp);
        Vector2 c3=WorldMapPackedPointToCanvasForView(new Vector2(pr.Left,pr.Bottom),layer,Vector2.Zero,new Vector2(canvasW,canvasH),bz,bp);
        Vector2 mn=Vector2.Min(Vector2.Min(c0,c1),Vector2.Min(c2,c3)),mx=Vector2.Max(Vector2.Max(c0,c1),Vector2.Max(c2,c3));
        float sx=renderW/(float)canvasW,sy=renderH/(float)canvasH;
        // Bilinear map/fog sampling can affect a few neighbouring output pixels; keep a generous
        // screen-space guard while still remaining tiny compared with a full huge-region redraw.
        int pad=Math.Max(3,(int)MathF.Ceiling(4f*Math.Max(sx,sy)));
        int l=(int)MathF.Floor(mn.X*sx)-pad,t=(int)MathF.Floor(mn.Y*sy)-pad;
        int r=(int)MathF.Ceiling(mx.X*sx)+pad,b=(int)MathF.Ceiling(mx.Y*sy)+pad;
        return Rectangle.Intersect(Rectangle.FromLTRB(l,t,r,b),new Rectangle(0,0,renderW,renderH));
    }

    private static List<Rectangle> WorldMapMergeRenderedScreenRects(IEnumerable<Rectangle> rects,int renderW,int renderH)
    {
        var result=new List<Rectangle>();Rectangle bounds=new(0,0,renderW,renderH);
        foreach(Rectangle source in rects)
        {
            Rectangle rect=Rectangle.Intersect(source,bounds);if(rect.Width<=0||rect.Height<=0)continue;bool merged=false;
            for(int i=0;i<result.Count;i++)
            {
                Rectangle e=result[i];e.Inflate(8,8);if(!e.IntersectsWith(rect))continue;result[i]=Rectangle.Union(result[i],rect);merged=true;break;
            }
            if(!merged)result.Add(rect);
        }
        for(int i=0;i<result.Count;i++)for(int j=result.Count-1;j>i;j--)
        {
            Rectangle e=result[i];e.Inflate(8,8);if(!e.IntersectsWith(result[j]))continue;result[i]=Rectangle.Union(result[i],result[j]);result.RemoveAt(j);
        }
        return result;
    }

    private static void WorldMapUploadRenderedDisplayRect(Rectangle rect)
    {
        if(worldMapRenderedDisplay?.Texture==null||worldMapRenderedDisplayPixels==null||worldMapRenderedDisplayPixels.Length!=worldMapRenderedDisplayW*worldMapRenderedDisplayH)return;
        rect=Rectangle.Intersect(rect,new Rectangle(0,0,worldMapRenderedDisplayW,worldMapRenderedDisplayH));if(rect.Width<=0||rect.Height<=0)return;
        int[] patch=new int[rect.Width*rect.Height];
        for(int y=0;y<rect.Height;y++)Array.Copy(worldMapRenderedDisplayPixels,(rect.Y+y)*worldMapRenderedDisplayW+rect.X,patch,y*rect.Width,rect.Width);
        GCHandle pin=GCHandle.Alloc(patch,GCHandleType.Pinned);
        try{gd.UpdateTexture(worldMapRenderedDisplay.Texture,pin.AddrOfPinnedObject(),(uint)(patch.Length*4),(uint)rect.X,(uint)rect.Y,0,(uint)rect.Width,(uint)rect.Height,1,0,0);}
        finally{pin.Free();}
    }

    private static void WorldMapUploadRenderedDisplayWhole(int[] pixels,int width,int height)
    {
        if(pixels==null||pixels.Length!=width*height||width<=0||height<=0)return;
        bool reuse=worldMapRenderedDisplay!=null&&worldMapRenderedDisplay.Texture!=null&&worldMapRenderedDisplay.W==width&&worldMapRenderedDisplay.H==height;
        if(!reuse)
        {
            WorldMapReleaseRenderedDisplayNow();
            Veldrid.Texture texture=null;
            try
            {
                texture=gd.ResourceFactory.CreateTexture(Veldrid.TextureDescription.Texture2D((uint)width,(uint)height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,Veldrid.TextureUsage.Sampled));
                worldMapRenderedDisplay=new ImageGpu{Texture=texture,Binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,texture),W=width,H=height};
            }
            catch
            {
                try{texture?.Dispose();}catch{}
                worldMapRenderedDisplay=null;
                return;
            }
        }
        GCHandle pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
        try{gd.UpdateTexture(worldMapRenderedDisplay.Texture,pin.AddrOfPinnedObject(),(uint)(pixels.Length*4),0,0,0,(uint)width,(uint)height,1,0,0);}
        finally{pin.Free();}
    }

    private static bool WorldMapRenderedCanvasReuseUsable(int canvasW,int canvasH)
    {
        if(worldMapRenderedDisplay==null||worldMapRenderedCanvasW<=0||worldMapRenderedCanvasH<=0)return false;
        float sx=canvasW/(float)worldMapRenderedCanvasW,sy=canvasH/(float)worldMapRenderedCanvasH;
        // Reuse the resident texture through ordinary splitter/window resize noise. The final ImGui
        // image scaling is a GPU operation, so there is no reason to run Map.shader again for every
        // one-pixel panel change. Rebuild only after a meaningful size/aspect change.
        if(sx<.80f||sx>1.25f||sy<.80f||sy>1.25f)return false;
        float oldAspect=worldMapRenderedCanvasW/(float)Math.Max(1,worldMapRenderedCanvasH);
        float newAspect=canvasW/(float)Math.Max(1,canvasH);
        float aspectRatio=Math.Max(oldAspect/Math.Max(.0001f,newAspect),newAspect/Math.Max(.0001f,oldAspect));
        return aspectRatio<=1.10f;
    }

    private static Vector2 WorldMapRenderedBakedPanForCanvas(int canvasW,int canvasH)
    {
        if(worldMapRenderedCanvasW<=0||worldMapRenderedCanvasH<=0)return worldMapRenderedBakedPan;
        return new Vector2(
            worldMapRenderedBakedPan.X*canvasW/worldMapRenderedCanvasW,
            worldMapRenderedBakedPan.Y*canvasH/worldMapRenderedCanvasH);
    }

    private static bool WorldMapRenderedResidentTransformUsable(int canvasW,int canvasH,float maxStretch)
    {
        if(worldMapRenderedDisplay==null||worldMapRenderedBakedZoom<=0f)return false;
        // Zooming below the authored 1:1 overview intentionally shrinks the canonical snapshot.
        // Do not rebuild a wider synthetic map just to fill the newly exposed editor background.
        Vector2 bakedPanForCanvas=WorldMapRenderedBakedPanForCanvas(canvasW,canvasH);
        if(worldZoom<1f)
            return MathF.Abs(worldMapRenderedBakedZoom-1f)<.0005f&&Vector2.DistanceSquared(bakedPanForCanvas,Vector2.Zero)<.25f;

        float ratio=worldZoom/MathF.Max(.001f,worldMapRenderedBakedZoom);
        if(!float.IsFinite(ratio)||ratio<.9995f||ratio>maxStretch+.0005f)return false;
        Vector2 relativePan=worldPan-bakedPanForCanvas*ratio;
        if(!float.IsFinite(relativePan.X)||!float.IsFinite(relativePan.Y))return false;

        // A magnified resident snapshot contains the complete current viewport as long as its
        // transformed quad still covers the canvas. Pan can therefore stay GPU-only too, until it
        // actually approaches an edge of the resident sample.
        Vector2 size=new(Math.Max(1,canvasW),Math.Max(1,canvasH)),center=size*.5f;
        Vector2 p0=center+(Vector2.Zero-center)*ratio+relativePan+WorldMapRenderedViewPixelBias;
        Vector2 p1=center+(size-center)*ratio+relativePan+WorldMapRenderedViewPixelBias;
        const float guard=1.5f;
        return p0.X<=guard&&p0.Y<=guard&&p1.X>=size.X-guard&&p1.Y>=size.Y-guard;
    }

    private static void WorldMapReleaseRenderedDisplayNow()
    {
        ImageGpu gpu=worldMapRenderedDisplay;
        worldMapRenderedDisplay=null;worldMapRenderedDisplayW=worldMapRenderedDisplayH=0;
        worldMapRenderedCanvasW=worldMapRenderedCanvasH=0;
        worldMapRenderedBakedZoom=1f;worldMapRenderedBakedPan=Vector2.Zero;
        worldMapRenderedVirtualW=worldMapRenderedVirtualH=0;
        worldMapRenderedDisplayPixels=Array.Empty<int>();
        worldMapRenderedPendingDisplayPatches.Clear();
        if(gpu==null)return;
        try{renderer.RemoveImGuiBinding(gpu.Texture);}catch{}
        try{gpu.Texture?.Dispose();}catch{}
    }

    private static void WorldMapEnsureRenderedDisplay(Vector2 canvasSize)
    {
        int requestedCanvasW=Math.Max(1,(int)MathF.Round(canvasSize.X)),requestedCanvasH=Math.Max(1,(int)MathF.Round(canvasSize.Y));
        bool haveResident=worldMapRenderedDisplay!=null&&worldMapPreviewLayout!=null&&worldMapRenderedDisplayW>0&&worldMapRenderedDisplayH>0&&
            worldMapRenderedDisplayPixels.Length==worldMapRenderedDisplayW*worldMapRenderedDisplayH;
        bool sizeReuse=haveResident&&WorldMapRenderedCanvasReuseUsable(requestedCanvasW,requestedCanvasH);

        // Interactive-map rule: while the camera is actively panning/zooming, NEVER execute the CPU
        // Map.shader path. The existing GPU texture is transformed immediately by ImGui; a new exact
        // resident frame is produced only after input has been quiet for a few frames. This removes
        // the synchronous re-shade that previously happened on almost every pan pixel at zoom 1.
        if(haveResident&&WorldMapRenderedNavigationHot())return;

        // Use the density that actually exists in the resident texture when possible. Canvas resizing
        // is then only an ImGui/GPU scale operation; tiny size changes no longer allocate/re-shade a
        // brand-new CPU bitmap every frame.
        float residentSs=haveResident&&worldMapRenderedCanvasW>0&&worldMapRenderedCanvasH>0
            ?Math.Min(worldMapRenderedDisplayW/(float)worldMapRenderedCanvasW,worldMapRenderedDisplayH/(float)worldMapRenderedCanvasH)
            :WorldMapRenderedSupersample(new Vector2(requestedCanvasW,requestedCanvasH));
        float maxResidentStretch=Math.Clamp(Math.Max(1.25f,residentSs),1.25f,1.75f);
        bool residentTransformUsable=sizeReuse&&WorldMapRenderedResidentTransformUsable(requestedCanvasW,requestedCanvasH,maxResidentStretch);
        if(!worldMapRenderedDisplayDirty&&residentTransformUsable)return;

        // Paint-area movement/resizing is intentionally a frozen-base interaction. Its final old/new
        // packed rectangles are discovered and patched once on mouse release.
        if(worldMapPaintAreaActiveHandle!=-1&&worldMapRenderedDisplayDirty&&haveResident)return;

        if(!WorldMapEnsureRenderedPackedCache()||worldMapRenderedPackedLayout==null||worldMapRenderedPackedPixels.Length==0)return;
        WorldMapPackedLayout layout=worldMapRenderedPackedLayout;worldMapPreviewLayout=WorldMapCloneLayout(layout);

        // If the resident view still covers the requested canvas, keep its original bake coordinate
        // system even for dirty-content patches. That lets patch projection hit the existing texture
        // exactly while the GPU stretches the final image to the current panel size.
        bool reuseBake=residentTransformUsable;
        int canvasW=reuseBake?worldMapRenderedCanvasW:requestedCanvasW;
        int canvasH=reuseBake?worldMapRenderedCanvasH:requestedCanvasH;
        float ss=reuseBake?residentSs:WorldMapRenderedSupersample(new Vector2(canvasW,canvasH));
        int renderW=reuseBake?worldMapRenderedDisplayW:Math.Max(1,(int)MathF.Round(canvasW*ss));
        int renderH=reuseBake?worldMapRenderedDisplayH:Math.Max(1,(int)MathF.Round(canvasH*ss));
        Vector2 virtualSize=reuseBake&&worldMapRenderedVirtualW>0&&worldMapRenderedVirtualH>0
            ?new Vector2(worldMapRenderedVirtualW,worldMapRenderedVirtualH)
            :WorldMapComputeRenderedVirtualScreen(layout,new Vector2(canvasW,canvasH));
        int virtualW=Math.Max(1,(int)virtualSize.X),virtualH=Math.Max(1,(int)virtualSize.Y);

        bool exactCache=worldMapRenderedDisplay!=null&&worldMapRenderedDisplayPixels.Length==renderW*renderH&&
            worldMapRenderedDisplayW==renderW&&worldMapRenderedDisplayH==renderH;
        float requestedBakeZoom=worldMapRenderedBakedZoom;
        Vector2 requestedBakePan=worldMapRenderedBakedPan;
        if(!reuseBake)
        {
            if(worldZoom<1f)
            {
                requestedBakeZoom=1f;requestedBakePan=Vector2.Zero;
            }
            else
            {
                // Rebase into the middle of the available resident LOD range rather than exactly at
                // the current zoom, leaving headroom for several wheel steps before another CPU pass.
                float targetRatio=MathF.Sqrt(maxResidentStretch);
                requestedBakeZoom=Math.Max(1f,worldZoom/targetRatio);
                float actualRatio=worldZoom/MathF.Max(.001f,requestedBakeZoom);
                requestedBakePan=requestedBakeZoom<=1.0005f?Vector2.Zero:worldPan/MathF.Max(.001f,actualRatio);
            }
        }

        bool mustFull=worldMapRenderedFullDisplayDirty||!exactCache||!reuseBake;
        if(!mustFull&&worldMapRenderedDisplayDirty)
        {
            var projected=WorldMapMergeRenderedScreenRects(
                worldMapRenderedPendingDisplayPatches.Select(p=>WorldMapPackedPatchToRenderedRect(p,renderW,renderH,canvasW,canvasH)),
                renderW,renderH);
            long dirtyPixels=0;foreach(Rectangle r in projected)dirtyPixels+=(long)r.Width*r.Height;
            long fullPixels=(long)renderW*renderH;

            if(projected.Count>0&&dirtyPixels<fullPixels*3/5)
            {
                foreach(Rectangle r in projected)
                {
                    WorldMapRenderRainWorldHudRectInPlace(
                        worldMapRenderedDisplayPixels,r,worldMapRenderedPackedPixels,layout.Width,layout.Height,
                        worldMapRenderedFog,worldMapRenderedFogW,worldMapRenderedFogH,renderW,renderH,virtualW,virtualH,
                        worldMapRenderedBakedZoom,worldMapRenderedBakedPan,canvasW,canvasH);
                    WorldMapUploadRenderedDisplayRect(r);
                }
                worldMapRenderedPendingDisplayPatches.Clear();worldMapRenderedDisplayDirty=false;
                return;
            }
            if(projected.Count==0)
            {
                worldMapRenderedPendingDisplayPatches.Clear();worldMapRenderedDisplayDirty=false;
                return;
            }
        }

        int pixelCount=checked(renderW*renderH);
        int[] renderedPixels=worldMapRenderedDisplayPixels;
        if(renderedPixels==null||renderedPixels.Length!=pixelCount)renderedPixels=new int[pixelCount];
        WorldMapRenderRainWorldHudRectInPlace(
            renderedPixels,new Rectangle(0,0,renderW,renderH),worldMapRenderedPackedPixels,layout.Width,layout.Height,
            worldMapRenderedFog,worldMapRenderedFogW,worldMapRenderedFogH,renderW,renderH,virtualW,virtualH,
            requestedBakeZoom,requestedBakePan,canvasW,canvasH);
        WorldMapUploadRenderedDisplayWhole(renderedPixels,renderW,renderH);
        if(worldMapRenderedDisplay==null)return;
        worldMapRenderedDisplayPixels=renderedPixels;worldMapRenderedDisplayW=renderW;worldMapRenderedDisplayH=renderH;
        worldMapRenderedCanvasW=canvasW;worldMapRenderedCanvasH=canvasH;
        worldMapRenderedBakedZoom=requestedBakeZoom;worldMapRenderedBakedPan=requestedBakePan;
        if(worldMapRenderedVirtualW!=virtualW||worldMapRenderedVirtualH!=virtualH)worldMapProjectionCache.Clear();
        worldMapRenderedVirtualW=virtualW;worldMapRenderedVirtualH=virtualH;
        worldMapRenderedPendingDisplayPatches.Clear();worldMapRenderedFullDisplayDirty=false;worldMapRenderedDisplayDirty=false;
    }


    private static WorldMapPackedLayout WorldMapCloneLayout(WorldMapPackedLayout src)
    {
        if(src==null)return null;
        return new WorldMapPackedLayout
        {
            MinX=src.MinX,MinY=src.MinY,MaxX=src.MaxX,MaxY=src.MaxY,
            Width=src.Width,LayerHeight=src.LayerHeight,Height=src.Height
        };
    }

    // A WorldRoom in REX is the union of every authored timeline variant. Rain World's
    // WorldLoader does not create an AbstractRoom for a room whose authored row was removed by
    // PreprocessLine() for the selected timeline. Keep runtime normalization and HUD packing away
    // from those union-only rooms or map_XX.png will contain ghosts the game can never address.
    private static bool WorldMapRoomExistsInRuntime(WorldRoom room)
        => room!=null&&room.HasActiveWorldVariant;

    // Keep authoring membership separate from Rain World's rendered-map membership. The resolved
    // map file is authoritative for what REX must preserve/edit, but DevInterface.MapRenderOutput
    // explicitly skips World.DisabledMapRooms (HIDEROOM / non-matching EXCLUSIVEROOM) when it
    // computes the packed PNG frame and when it draws room texels. Mixing those two rosters lets a
    // room from another timeline pull MinX/MinY and shifts every visible room in Rendered Preview.
    private static bool WorldMapRoomAuthoredInSelectedMap(WorldRoom room)
        => room!=null&&room.HasMapPos;

    private static bool WorldMapRoomRenderedInHud(WorldRoom room)
        => WorldMapRoomAuthoredInSelectedMap(room)&&WorldRoomVisibleForVisualTimeline(room);

    private static Vector2 WorldMapRuntimeLowerLeft()
    {
        // Literal World.LoadMapConfig normalization. GenerateOffScreenDen happens first, but then the
        // OffScreenDen_<region> row in map_XX.txt overwrites that AbstractRoom.mapPos just like every
        // other room. Treating it as permanently (0,0) was the source of the large in-game HUD offset.
        // Runtime OffScreenDen.size remains 0x0; real rooms omitted from the map keep mapPos=(0,0)
        // and still contribute their actual AbstractRoom.size.
        float minX=worldOffscreenCreatureNodeHasCanonPos?worldOffscreenCreatureNodeCanonPos.X:0f;
        float minY=worldOffscreenCreatureNodeHasCanonPos?worldOffscreenCreatureNodeCanonPos.Y:0f;
        foreach(var room in worldRooms)
        {
            if(!WorldMapRoomExistsInRuntime(room))continue;
            int w=WorldMapRoomWidth(room);
            int h=WorldMapRoomHeight(room);
            Vector2 p=room.HasMapPos?new Vector2(room.MapEditorPos.X,-room.MapEditorPos.Y):Vector2.Zero;
            minX=Math.Min(minX,p.X-w*1.5f);
            minY=Math.Min(minY,p.Y-h*1.5f);
        }
        return new Vector2(minX,minY);
    }

    private static bool WorldMapTryComputeLegacyMappedLayout(out WorldMapPackedLayout layout)
    {
        // DevInterface.MapRenderOutput-style bounds used by older REX builds: mapped/rendered rooms
        // alone define both the texture origin and extent. Kept only to recognize/crop an existing
        // authored PNG without shifting it before the user explicitly saves the repaired map.
        layout=null;var rooms=worldRooms.Where(r=>r!=null&&r.HasMapPos).ToList();if(rooms.Count==0)return false;
        float minX=float.MaxValue,minY=float.MaxValue,maxX=float.MinValue,maxY=float.MinValue;
        foreach(var room in rooms)
        {
            int w=WorldMapRoomWidth(room),h=WorldMapRoomHeight(room);Vector2 p=new(room.MapEditorPos.X,-room.MapEditorPos.Y);
            minX=Math.Min(minX,p.X-w*1.5f);maxX=Math.Max(maxX,p.X+w*1.5f);
            minY=Math.Min(minY,p.Y-h*1.5f);maxY=Math.Max(maxY,p.Y+h*1.5f);
        }
        int layerHeight=Math.Max(1,(int)((maxY-minY)/3f)+20),width=Math.Max(1,(int)((maxX-minX)/3f)+20);
        layout=new WorldMapPackedLayout{MinX=minX,MinY=minY,MaxX=maxX,MaxY=maxY,Width=width,LayerHeight=layerHeight,Height=layerHeight*3};return true;
    }

    private static bool WorldMapTryComputeDevToolsExportLayout(out WorldMapPackedLayout layout)
    {
        // Literal DevInterface.MapRenderOutput.CreateMapTexture bounds. Every visible mapped
        // RoomPanel contributes MiniMap.size (= room texture size * 3 in Canon View); OffScreenDen
        // has no texture and therefore keeps the MiniMap constructor's 1x1 box. Nothing else is
        // allowed to enlarge the packed PNG because HUD.Map scales the entire texture by its size.
        layout=null;var rooms=worldRooms.Where(WorldMapRoomRenderedInHud).ToList();if(rooms.Count==0)return false;
        float minX=float.MaxValue,minY=float.MaxValue,maxX=float.MinValue,maxY=float.MinValue;
        foreach(var room in rooms)
        {
            int w=WorldMapRoomWidth(room),h=WorldMapRoomHeight(room);Vector2 pos=new(room.MapEditorPos.X,-room.MapEditorPos.Y);
            minX=Math.Min(minX,pos.X-w*1.5f);maxX=Math.Max(maxX,pos.X+w*1.5f);
            minY=Math.Min(minY,pos.Y-h*1.5f);maxY=Math.Max(maxY,pos.Y+h*1.5f);
        }
        if(worldOffscreenCreatureNodeHasCanonPos)
        {
            Vector2 pos=worldOffscreenCreatureNodeCanonPos;
            minX=Math.Min(minX,pos.X-.5f);maxX=Math.Max(maxX,pos.X+.5f);
            minY=Math.Min(minY,pos.Y-.5f);maxY=Math.Max(maxY,pos.Y+.5f);
        }
        int layerHeight=Math.Max(1,(int)((maxY-minY)/3f)+20),width=Math.Max(1,(int)((maxX-minX)/3f)+20);
        layout=new WorldMapPackedLayout{MinX=minX,MinY=minY,MaxX=maxX,MaxY=maxY,Width=width,LayerHeight=layerHeight,Height=layerHeight*3};return true;
    }

    private static bool WorldMapTryComputeBrokenSyntheticOriginLayout(out WorldMapPackedLayout layout)
    {
        // Compatibility fingerprint for the short-lived REX HUD-origin fix that incorrectly kept
        // OffScreenDen at (0,0) after map_XX.txt had already authored a real canonical position.
        // Never use this for rendering/saving; it only recognizes PNGs produced by that bad build.
        layout=null;var mapped=worldRooms.Where(r=>r!=null&&r.HasMapPos).ToList();if(mapped.Count==0)return false;
        float minX=0f,minY=0f;
        foreach(var room in worldRooms)
        {
            if(room==null)continue;
            int w=WorldMapRoomWidth(room);
            int h=WorldMapRoomHeight(room);
            Vector2 pos=room.HasMapPos?new Vector2(room.MapEditorPos.X,-room.MapEditorPos.Y):Vector2.Zero;
            minX=Math.Min(minX,pos.X-w*1.5f);minY=Math.Min(minY,pos.Y-h*1.5f);
        }
        float maxX=float.MinValue,maxY=float.MinValue;
        foreach(var room in mapped)
        {
            int w=WorldMapRoomWidth(room),h=WorldMapRoomHeight(room);Vector2 pos=new(room.MapEditorPos.X,-room.MapEditorPos.Y);
            maxX=Math.Max(maxX,pos.X+w*1.5f);maxY=Math.Max(maxY,pos.Y+h*1.5f);
        }
        maxX=Math.Max(maxX,minX);maxY=Math.Max(maxY,minY);
        int layerHeight=Math.Max(1,(int)((maxY-minY)/3f)+20),width=Math.Max(1,(int)((maxX-minX)/3f)+20);
        layout=new WorldMapPackedLayout{MinX=minX,MinY=minY,MaxX=maxX,MaxY=maxY,Width=width,LayerHeight=layerHeight,Height=layerHeight*3};return true;
    }

    private static bool WorldMapSamePackingFrame(WorldMapPackedLayout a,WorldMapPackedLayout b)
        =>a!=null&&b!=null&&Math.Abs(a.MinX-b.MinX)<.01f&&Math.Abs(a.MinY-b.MinY)<.01f&&a.Width==b.Width&&a.Height==b.Height;

    private static int WorldMapImageMetaOriginScore(Bitmap source,Dictionary<string,Rectangle> imageMeta,WorldMapPackedLayout layout)
    {
        if(source==null||imageMeta==null||layout==null)return 0;int score=0;
        foreach(var room in worldRooms)
        {
            if(!WorldMapRoomRenderedInHud(room)||!imageMeta.TryGetValue(room.Name,out Rectangle actual))continue;
            int rw=WorldMapRoomWidth(room),rh=WorldMapRoomHeight(room);Vector2 p=new(room.MapEditorPos.X,-room.MapEditorPos.Y);
            int expectedX=(int)((p.X-layout.MinX-rw*1.5f)/3f)+10;
            int expectedUnityY=(int)((p.Y-layout.MinY-rh*1.5f)/3f)+Math.Clamp(room.MapLayer,0,2)*layout.LayerHeight+10;
            int actualUnityY=source.Height-(actual.Y+actual.Height);
            if(Math.Abs(expectedX-actual.X)<=1&&Math.Abs(expectedUnityY-actualUnityY)<=1)score++;
        }
        return score;
    }

    private static bool WorldMapAuthoredVisibilityMismatch(Dictionary<string,Rectangle> imageMeta)
    {
        if(imageMeta==null||imageMeta.Count==0)return false;
        foreach(var pair in imageMeta)
        {
            // map_image_XX.txt is room-only metadata. A row with no AbstractRoom in the selected
            // runtime topology is necessarily stale/foreign for this timeline.
            if(!worldRoomByName.TryGetValue(pair.Key,out var room)||room==null)return true;
            // Old REX builds wrote map_image rows (and PNG texels) for union/timeline-hidden rooms.
            // Vanilla MapRenderOutput never renders those rooms for the current World.
            if(room.HasMapPos&&!WorldMapRoomRenderedInHud(room))return true;
        }
        foreach(var room in worldRooms)
            if(WorldMapRoomRenderedInHud(room)&&!imageMeta.ContainsKey(room.Name))return true;
        return false;
    }

    private static void WorldMapCaptureAuthoredPreviewLayout()
    {
        worldMapAuthoredPreviewLayout=null;worldMapAuthoredOriginMismatch=false;worldMapAuthoredOriginDelta=Vector2.Zero;
        if(!WorldMapTryComputeCurrentLayout(out var exactLayout)||exactLayout==null)return;
        WorldMapExpandLayoutForPaintAreas(exactLayout);
        WorldMapPackedLayout preview=WorldMapCloneLayout(exactLayout);
        try
        {
            if(!string.IsNullOrWhiteSpace(worldMapImagePath)&&File.Exists(worldMapImagePath))
            {
                using var authored=new Bitmap(worldMapImagePath);
                if(authored.Width>0&&authored.Height>=3&&authored.Height%3==0)
                {
                    var meta=WorldMapReadImageMeta(authored);
                    int exactScore=WorldMapImageMetaOriginScore(authored,meta,exactLayout);
                    bool exactDims=authored.Width==exactLayout.Width&&authored.Height==exactLayout.Height;
                    WorldMapPackedLayout detectedOld=null;string detectedName=string.Empty;int detectedScore=-1;

                    void ConsiderOld(WorldMapPackedLayout candidate,string name)
                    {
                        if(candidate==null||WorldMapSamePackingFrame(candidate,exactLayout))return;
                        int score=WorldMapImageMetaOriginScore(authored,meta,candidate);
                        bool dims=authored.Width==candidate.Width&&authored.Height==candidate.Height;
                        bool better=(score>exactScore&&score>0)||(exactScore==0&&!exactDims&&dims);
                        if(better&&(detectedOld==null||score>detectedScore))
                        { detectedOld=candidate;detectedName=name;detectedScore=score; }
                    }

                    // 0.3.537 temporarily used World.LoadMapConfig's runtime lower-left as the
                    // packed PNG origin. Recognize that frame so an existing 0.3.537 image is
                    // rebuilt instead of being preserved as if it were an official DevTools map.
                    if(WorldMapTryComputeRuntimeAlignedLayout(out var runtimeAlignedLayout))ConsiderOld(runtimeAlignedLayout,"REX-0.3.537-runtime-origin");
                    if(WorldMapTryComputeLegacyMappedLayout(out var legacyLayout))ConsiderOld(legacyLayout,"mapped-room-only");
                    if(WorldMapTryComputeBrokenSyntheticOriginLayout(out var brokenLayout))ConsiderOld(brokenLayout,"synthetic-OffScreenDen-zero");

                    // Do not preserve a coordinate frame whose room texels disagree with the exact
                    // DevTools exporter frame. Rebuild isolated room texels immediately; Save Map writes
                    // the same room-panel bounds, scale=3 and three-layer packing as MapRenderOutput.
                    bool visibilityMismatch=WorldMapAuthoredVisibilityMismatch(meta);
                    bool authoredFrameMismatch=!exactDims||(meta.Count>0&&exactScore==0);
                    if(detectedOld!=null||authoredFrameMismatch||visibilityMismatch)
                    {
                        worldMapAuthoredOriginMismatch=true;
                        if(detectedOld!=null)
                            worldMapAuthoredOriginDelta=new Vector2(exactLayout.MinX-detectedOld.MinX,exactLayout.MinY-detectedOld.MinY);
                        Vector2 runtimeMin=WorldMapRuntimeLowerLeft();
                        string mismatchKind=visibilityMismatch?"timeline/disabled-room texels":(detectedOld==null?"unknown/stale":detectedName);
                        Log($"WORLD MAP packing mismatch: authored={mismatchKind} targetPacking=({exactLayout.MinX:0.###},{exactLayout.MinY:0.###}) runtimeLowerLeft=({runtimeMin.X:0.###},{runtimeMin.Y:0.###}); live preview rebuilt exact, Save Map will repack.");
                    }
                    else
                    {
                        // Byte-faithful untouched preview is safe only when the authored PNG already
                        // has the exact DevInterface output dimensions and room placement.
                        preview.Width=authored.Width;preview.LayerHeight=authored.Height/3;preview.Height=authored.Height;
                    }
                }
            }
        }
        catch(Exception ex){Log("WORLD MAP authored preview canvas read failed: "+ex.Message);}
        worldMapAuthoredPreviewLayout=preview;
    }

    private static bool WorldMapTryComputeRuntimeAlignedLayout(out WorldMapPackedLayout layout)
    {
        // The packed bitmap and HUD.Map.RoomToMapPos must share one coordinate frame. At runtime,
        // World.LoadMapConfig first loads the authored canonical room positions and then subtracts
        // lowerLeft from EVERY AbstractRoom. RoomToMapPos therefore addresses a room texel as:
        //   (rawCanon - runtimeLowerLeft - roomSize*1.5) / 3 + 10 + localTile.
        // The PNG must put that same localTile at the same packed coordinate. DevTools normally gets
        // this for free because a complete MapPage has matching RoomPanel bounds, but REX can edit
        // incomplete/conditional worlds where an active AbstractRoom is not rendered in the PNG. In
        // those cases the visible-room minimum and runtime lowerLeft differ, and using the former
        // shifts every bitmap room away from entrances/player markers in-game.
        layout=null;
        var rooms=worldRooms.Where(WorldMapRoomRenderedInHud).ToList();
        if(rooms.Count==0)return false;

        Vector2 runtimeMin=WorldMapRuntimeLowerLeft();
        // Vanilla MapRenderOutput gives the texture-less OffScreenDen panel a default 1x1 MiniMap,
        // while World.LoadMapConfig normalizes its AbstractRoom as size 0. That creates at most a
        // half-world-unit exporter bias on an axis. Preserve that exact vanilla half-unit when the
        // OffScreenDen itself is the limiting panel; any larger shift from an active real room still
        // comes from runtimeLowerLeft and therefore wins. This reproduces 33/34 official map PNGs
        // byte-coordinate-exactly (the remaining UW-Rivulet row is a single historical 1px rounding).
        float packingMinX=runtimeMin.X,packingMinY=runtimeMin.Y;
        if(worldOffscreenCreatureNodeHasCanonPos)
        {
            packingMinX=Math.Min(packingMinX,worldOffscreenCreatureNodeCanonPos.X-.5f);
            packingMinY=Math.Min(packingMinY,worldOffscreenCreatureNodeCanonPos.Y-.5f);
        }
        float maxX=packingMinX,maxY=packingMinY;
        foreach(var room in rooms)
        {
            int w=WorldMapRoomWidth(room),h=WorldMapRoomHeight(room);
            Vector2 pos=new(room.MapEditorPos.X,-room.MapEditorPos.Y);
            maxX=Math.Max(maxX,pos.X+w*1.5f);
            maxY=Math.Max(maxY,pos.Y+h*1.5f);
        }
        // MapRenderOutput includes the texture-less OffScreenDen RoomPanel as its default 1x1
        // MiniMap when computing the far edge. Runtime normalization, however, uses size=0 for that
        // AbstractRoom. Keep its +0.5 extent only on the maximum side; the minimum MUST remain the
        // runtime lowerLeft or the bitmap and RoomToMapPos no longer address the same texel.
        if(worldOffscreenCreatureNodeHasCanonPos)
        {
            maxX=Math.Max(maxX,worldOffscreenCreatureNodeCanonPos.X+.5f);
            maxY=Math.Max(maxY,worldOffscreenCreatureNodeCanonPos.Y+.5f);
        }
        maxX=Math.Max(maxX,packingMinX);maxY=Math.Max(maxY,packingMinY);
        int layerHeight=Math.Max(1,(int)((maxY-packingMinY)/3f)+20);
        int width=Math.Max(1,(int)((maxX-packingMinX)/3f)+20);
        layout=new WorldMapPackedLayout
        {
            MinX=packingMinX,MinY=packingMinY,MaxX=maxX,MaxY=maxY,
            Width=width,LayerHeight=layerHeight,Height=layerHeight*3
        };
        return true;
    }

    private static void WorldMapLogPackingFrameDiagnostics()
    {
        if(!WorldMapTryComputeDevToolsExportLayout(out var devTools)||devTools==null)return;
        Vector2 runtimeMin=WorldMapRuntimeLowerLeft();
        float dx=runtimeMin.X-devTools.MinX,dy=runtimeMin.Y-devTools.MinY;

        // Name only rooms that exist in the selected runtime topology, are absent from the actual
        // DevTools render, and extend the runtime lower-left beyond the exporter frame. Those are
        // exactly the rooms that made the old 0.3.537 frame diverge more on large regions.
        var pullers=new List<string>();
        foreach(var room in worldRooms)
        {
            if(room==null||!WorldMapRoomExistsInRuntime(room)||WorldMapRoomRenderedInHud(room))continue;
            int w=WorldMapRoomWidth(room),h=WorldMapRoomHeight(room);
            Vector2 pos=room.HasMapPos?new Vector2(room.MapEditorPos.X,-room.MapEditorPos.Y):Vector2.Zero;
            float left=pos.X-w*1.5f,bottom=pos.Y-h*1.5f;
            if(left<devTools.MinX-.51f||bottom<devTools.MinY-.51f)
                pullers.Add($"{room.Name}[L={left:0.##},B={bottom:0.##}{(room.HasMapPos?string.Empty:",unmapped")}]");
        }
        string roomText=pullers.Count==0?"none":string.Join(", ",pullers.Take(12));
        if(pullers.Count>12)roomText+=$", ... +{pullers.Count-12}";
        Log($"WORLD MAP packing frame | DevTools min=({devTools.MinX:0.###},{devTools.MinY:0.###}) size={devTools.Width}x{devTools.Height} layerH={devTools.LayerHeight} | runtime lowerLeft=({runtimeMin.X:0.###},{runtimeMin.Y:0.###}) delta=({dx:0.###},{dy:0.###}) | runtime-only lower-bound rooms: {roomText}");
    }

    private static bool WorldMapTryComputeCurrentLayout(out WorldMapPackedLayout layout)
    {
        // map_XX.png is authored by DevInterface.MapRenderOutput, not by World.LoadMapConfig's
        // runtime lower-left normalization. Keep the exporter frame authoritative here: the room
        // positions, per-layer height and final PNG dimensions must be exactly the ones produced
        // from the visible RoomPanel bounds. Runtime normalization is still used separately for
        // HUD markers/player positions; letting it redefine the PNG frame stretches huge regions
        // whenever a hidden/conditional AbstractRoom sits outside the rendered map.
        return WorldMapTryComputeDevToolsExportLayout(out layout);
    }

    private static Rectangle WorldMapRoomCurrentPackedRect(WorldRoom room,WorldMapPackedLayout layout)
    {
        int rw=WorldMapRoomWidth(room),rh=WorldMapRoomHeight(room);Vector2 p=new(room.MapEditorPos.X,-room.MapEditorPos.Y);
        int ux=(int)((p.X-layout.MinX-rw*1.5f)/3f)+10;
        int uy=(int)((p.Y-layout.MinY-rh*1.5f)/3f)+Math.Clamp(room.MapLayer,0,2)*layout.LayerHeight+10;
        return new Rectangle(ux,layout.Height-(uy+rh),rw,rh);
    }

    private static RectangleF WorldMapRoomSliceRect(WorldRoom room,WorldMapPackedLayout layout)
    {
        // Use the exact same integer/truncation placement as WorldMapRoomCurrentPackedRect.
        // Floating the room rectangle here can put an entrance/selection edge almost one pixel away
        // from the texel that was actually written to map_XX.png.
        int rw=WorldMapRoomWidth(room),rh=WorldMapRoomHeight(room);Vector2 p=new(room.MapEditorPos.X,-room.MapEditorPos.Y);
        int ux=(int)((p.X-layout.MinX-rw*1.5f)/3f)+10;
        int uy=(int)((p.Y-layout.MinY-rh*1.5f)/3f)+10;
        int py=layout.LayerHeight-(uy+rh);
        return new RectangleF(ux,py,rw,rh);
    }

    private static Rectangle WorldMapPaintAreaPackedRect(WorldMapPaintArea area,WorldMapPackedLayout layout)
    {
        if(area==null||layout==null)return Rectangle.Empty;int w=Math.Max(2,area.Width),h=Math.Max(2,area.Height);Vector2 p=new(area.EditorCenter.X,-area.EditorCenter.Y);
        int ux=(int)((p.X-layout.MinX-w*1.5f)/3f)+10;
        int uy=(int)((p.Y-layout.MinY-h*1.5f)/3f)+Math.Clamp(area.Layer,0,2)*layout.LayerHeight+10;
        return new Rectangle(ux,layout.Height-(uy+h),w,h);
    }

    private static RectangleF WorldMapPaintAreaSliceRect(WorldMapPaintArea area,WorldMapPackedLayout layout)
    {
        if(area==null||layout==null)return RectangleF.Empty;int w=Math.Max(2,area.Width),h=Math.Max(2,area.Height);Vector2 p=new(area.EditorCenter.X,-area.EditorCenter.Y);
        float ux=(p.X-layout.MinX-w*1.5f)/3f+10f;
        float uy=(p.Y-layout.MinY-h*1.5f)/3f+10f;
        float py=layout.LayerHeight-(uy+h);
        return new RectangleF(ux,py,w,h);
    }

    private static void WorldMapExpandLayoutForPaintAreas(WorldMapPackedLayout layout)
    {
        // Intentionally no-op. DevInterface.MapRenderOutput computes map_XX.png bounds from its
        // RoomPanels (plus OffScreenDen's default 1x1 MiniMap); MapRenderDefaultMaterial does not
        // enlarge the output texture. Keep REX paint support clipped to the canonical HUD frame so
        // custom editor-only support geometry cannot redefine map packing coordinates.
    }

    private static void WorldMapEnsurePaintAreaBitmap(WorldMapPaintArea area)
    {
        if(area==null)return;int w=Math.Max(2,area.Width),h=Math.Max(2,area.Height);area.Width=w;area.Height=h;
        if(area.Encoded!=null&&area.Encoded.Width==w&&area.Encoded.Height==h)return;
        Bitmap old=area.Encoded;area.Encoded=WorldMapCreateBlankPaintAreaBitmap(w,h);
        if(old!=null)
        {
            using(Graphics g=Graphics.FromImage(area.Encoded)){g.CompositingMode=CompositingMode.SourceCopy;g.DrawImageUnscaled(old,0,0);}
            try{old.Dispose();}catch{}
        }
    }

    private static bool WorldMapRoomDiffersFromAuthored(WorldRoom room)
    {
        if(room==null||!room.HasMapPos)return false;
        Vector2 authored=new(room.CanonMapPos.X,-room.CanonMapPos.Y);
        return Vector2.DistanceSquared(room.MapEditorPos,authored)>.0001f||Math.Clamp(room.MapLayer,0,2)!=Math.Clamp(room.OriginalMapLayer,0,2);
    }

    private static Bitmap WorldMapBuildAuthoredPatchPreview(WorldMapPackedLayout layout,out int packedRooms,out int fallbackRooms)
    {
        packedRooms=0;fallbackRooms=0;
        if(layout==null||string.IsNullOrWhiteSpace(worldMapImagePath)||!File.Exists(worldMapImagePath))return null;
        try
        {
            using var authored=new Bitmap(worldMapImagePath);
            if(authored.Width<=0||authored.Height<3||authored.Height%3!=0)return null;
            var output=authored.Clone(new Rectangle(0,0,authored.Width,authored.Height),PixelFormat.Format32bppArgb);
            layout.Width=authored.Width;layout.LayerHeight=authored.Height/3;layout.Height=authored.Height;
            var changed=worldRooms.Where(r=>WorldMapRoomRenderedInHud(r)&&WorldMapRoomDiffersFromAuthored(r)).ToList();
            if(changed.Count==0){packedRooms=worldRooms.Count(WorldMapRoomRenderedInHud);fallbackRooms=worldMapRoomTextures.Values.Count(t=>!t.FromOriginalPng);return output;}

            // A final map PNG contains already-composited room rectangles. Clearing only the moved
            // room's old rectangle destroys whatever vanilla room was underneath it; cropping the
            // moved room can also carry pixels from a room that used to overlap it. Rebuild the whole
            // affected layer slice from isolated room textures each frame. Other layers stay exactly
            // as authored, so the preview remains cheap and byte-faithful where nothing changed.
            var dirtyLayers=new HashSet<int>();
            foreach(var room in changed)
            {
                dirtyLayers.Add(Math.Clamp(room.OriginalMapLayer,0,2));
                dirtyLayers.Add(Math.Clamp(room.MapLayer,0,2));
            }
            using(Graphics g=Graphics.FromImage(output))
            {
                g.CompositingMode=CompositingMode.SourceCopy;g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
                using var clearBrush=new SolidBrush(Color.FromArgb(255,0,255,0));
                foreach(int layer in dirtyLayers)
                {
                    int top=layout.Height-(layer+1)*layout.LayerHeight;
                    g.FillRectangle(clearBrush,new Rectangle(0,top,layout.Width,layout.LayerHeight));
                    foreach(var room in worldRooms)
                    {
                        if(!WorldMapRoomRenderedInHud(room)||Math.Clamp(room.MapLayer,0,2)!=layer)continue;
                        if(!worldMapRoomTextures.TryGetValue(room.Name,out var tex)||tex?.Encoded==null)
                        { worldMapRoomTextures[room.Name]=tex=new WorldMapRoomTexture{Encoded=WorldMapBuildFallbackEncodedRoom(room),FromOriginalPng=false}; }
                        if(!tex.FromOriginalPng)fallbackRooms++;
                        Rectangle dst=WorldMapRoomCurrentPackedRect(room,layout);g.DrawImageUnscaled(tex.Encoded,dst.X,dst.Y);
                    }
                }
            }
            packedRooms=worldRooms.Count(WorldMapRoomRenderedInHud);return output;
        }
        catch(Exception ex){Log("WORLD MAP authored layer recomposite preview failed: "+ex.Message);return null;}
    }

    private static Bitmap WorldMapBuildPackedBitmapCurrent(bool preserveAuthoredPreviewCanvas,out WorldMapPackedLayout layout,out int packedRooms,out int fallbackRooms)
    {
        packedRooms=fallbackRooms=0;if(!WorldMapTryComputeCurrentLayout(out var currentLayout)) { layout=null;return null; }
        layout=preserveAuthoredPreviewCanvas&&worldMapAuthoredPreviewLayout!=null
            ? WorldMapCloneLayout(worldMapAuthoredPreviewLayout)
            : currentLayout;
        WorldMapExpandLayoutForPaintAreas(layout);
        // Live editor preview always starts from the exact authored PNG when one exists. Dirty edits
        // rebuild only affected layer slices when canonical position/layer changed; untouched layers never
        // go through recomposition. Save Map still uses the full canonical rebuild below.
        if(preserveAuthoredPreviewCanvas&&!worldMapAuthoredOriginMismatch&&worldMapPaintAreas.Count==0&&worldMapRuntimeSizeMismatchRooms.Count==0&&!string.IsNullOrWhiteSpace(worldMapImagePath)&&File.Exists(worldMapImagePath))
        {
            Bitmap patched=WorldMapBuildAuthoredPatchPreview(layout,out packedRooms,out fallbackRooms);
            if(patched!=null)return patched;
        }
        var output=new Bitmap(layout.Width,layout.Height,PixelFormat.Format32bppArgb);
        using(Graphics g=Graphics.FromImage(output))
        {
            g.CompositingMode=CompositingMode.SourceCopy;g.Clear(Color.FromArgb(255,0,255,0));
            g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
            // Paint areas are authored support geometry: always composite them first so real rooms
            // remain authoritative and can never be painted over by a support area.
            foreach(var area in worldMapPaintAreas)
            {
                if(area==null)continue;WorldMapEnsurePaintAreaBitmap(area);Rectangle ar=WorldMapPaintAreaPackedRect(area,layout);
                if(area.Encoded!=null)g.DrawImageUnscaled(area.Encoded,ar.X,ar.Y);
            }
            foreach(var room in worldRooms.Where(WorldMapRoomRenderedInHud))
            {
                if(!worldMapRoomTextures.TryGetValue(room.Name,out var tex)||tex?.Encoded==null)
                { worldMapRoomTextures[room.Name]=tex=new WorldMapRoomTexture{Encoded=WorldMapBuildFallbackEncodedRoom(room),FromOriginalPng=false};fallbackRooms++; }
                else if(!tex.FromOriginalPng)fallbackRooms++;
                Rectangle r=WorldMapRoomCurrentPackedRect(room,layout);g.DrawImageUnscaled(tex.Encoded,r.X,r.Y);packedRooms++;
            }
        }
        return output;
    }


    private static void WorldMapReleaseRenderedPackedCacheNow()
    {
        try{worldMapRenderedPackedCache?.Dispose();}catch{}
        worldMapRenderedPackedCache=null;worldMapRenderedPackedLayout=null;
        worldMapRenderedPackedPixels=Array.Empty<int>();worldMapRenderedFog=Array.Empty<float>();
        worldMapRenderedFogW=worldMapRenderedFogH=0;worldMapRenderedPackedDirty=true;
        worldMapRenderedCachedRooms.Clear();worldMapRenderedCachedPaintAreas.Clear();
        worldMapRenderedDirtyRoomPixels.Clear();worldMapRenderedDirtyPaintAreaPixels.Clear();
        worldMapRenderedPendingDisplayPatches.Clear();worldMapRenderedFullDisplayDirty=true;worldMapRenderedDisplayDirty=true;
    }

    private static void WorldMapMarkPackedContentDirty()
    {
        WorldMapMarkProjectAutosaveEdit();
        worldMapRenderedPackedDirty=true;
        // Canon/Dev layer displays still need their packed source refreshed, but a Rendered-preview
        // content edit is NOT a global HUD-style invalidation. WorldMapPatchRenderedPackedCache will
        // record the exact packed rectangles and WorldMapEnsureRenderedDisplay will project only those
        // rectangles into the existing GPU texture.
        worldMapLayerDisplaysDirty=true;
        worldMapRenderedDisplayDirty=true;
    }

    private static void WorldMapMarkRoomPixelsDirty(WorldRoom room)
    {
        if(room!=null&&!string.IsNullOrWhiteSpace(room.Name)){worldMapRenderedDirtyRoomPixels.Add(room.Name);worldMapProjectAutosaveDirtyRoomPixels.Add(room.Name);}
        WorldMapMarkPackedContentDirty();
    }

    private static void WorldMapMarkPaintAreaPixelsDirty(WorldMapPaintArea area)
    {
        worldMapPaintAreasAutosaveDirty=true;
        if(area!=null&&!string.IsNullOrWhiteSpace(area.Id))worldMapRenderedDirtyPaintAreaPixels.Add(area.Id);
        WorldMapMarkPackedContentDirty();
    }

    private static WorldMapPackedLayout WorldMapCreateRenderedCacheLayout()
    {
        if(!WorldMapTryComputeCurrentLayout(out var layout)||layout==null)return null;
        // The canonical layout is exact, which means a boundary room moving even one pixel outward
        // would otherwise force a full huge-region rebuild. Give the editor cache a modest guard band
        // on every side; Save Map still computes the exact canonical bounds with no padding.
        const float reserveWorld=192f; // 64 packed-map pixels per side
        layout.MinX-=reserveWorld;layout.MaxX+=reserveWorld;layout.MinY-=reserveWorld;layout.MaxY+=reserveWorld;
        layout.Width=Math.Max(1,(int)MathF.Ceiling((layout.MaxX-layout.MinX)/3f)+20);
        layout.LayerHeight=Math.Max(1,(int)MathF.Ceiling((layout.MaxY-layout.MinY)/3f)+20);layout.Height=layout.LayerHeight*3;
        WorldMapExpandRenderedCacheLayoutForContent(layout);
        return layout;
    }

    private static bool WorldMapExpandRenderedCacheLayoutForContent(WorldMapPackedLayout layout)
    {
        if(layout==null)return false;
        float minX=layout.MinX,minY=layout.MinY,maxX=layout.MaxX,maxY=layout.MaxY;
        bool changed=false;const float padWorld=384f; // when growth is unavoidable, reserve 128 packed pixels so it does not rebuild again immediately
        void Include(Vector2 editorCenter,int w,int h)
        {
            Vector2 p=new(editorCenter.X,-editorCenter.Y);
            float l=p.X-w*1.5f,r=p.X+w*1.5f,b=p.Y-h*1.5f,t=p.Y+h*1.5f;
            if(l<minX){minX=l-padWorld;changed=true;}if(r>maxX){maxX=r+padWorld;changed=true;}
            if(b<minY){minY=b-padWorld;changed=true;}if(t>maxY){maxY=t+padWorld;changed=true;}
        }
        foreach(var room in worldRooms)if(WorldMapRoomRenderedInHud(room))Include(room.MapEditorPos,WorldMapRoomWidth(room),WorldMapRoomHeight(room));
        foreach(var area in worldMapPaintAreas)if(area!=null)Include(area.EditorCenter,Math.Max(2,area.Width),Math.Max(2,area.Height));
        if(!changed)return false;
        layout.MinX=minX;layout.MinY=minY;layout.MaxX=maxX;layout.MaxY=maxY;
        layout.Width=Math.Max(layout.Width,(int)MathF.Ceiling((maxX-minX)/3f)+20);
        layout.LayerHeight=Math.Max(layout.LayerHeight,(int)MathF.Ceiling((maxY-minY)/3f)+20);
        layout.Height=layout.LayerHeight*3;return true;
    }

    private static Bitmap WorldMapBuildPackedBitmapForLayout(WorldMapPackedLayout layout)
    {
        if(layout==null||layout.Width<=0||layout.Height<=0)return null;
        var output=new Bitmap(layout.Width,layout.Height,PixelFormat.Format32bppArgb);
        using(Graphics g=Graphics.FromImage(output))
        {
            g.CompositingMode=CompositingMode.SourceCopy;g.Clear(Color.FromArgb(255,0,255,0));
            g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
            foreach(var area in worldMapPaintAreas)
            {
                if(area==null)continue;WorldMapEnsurePaintAreaBitmap(area);
                Rectangle ar=WorldMapPaintAreaPackedRect(area,layout);
                if(area.Encoded!=null)g.DrawImageUnscaled(area.Encoded,ar.X,ar.Y);
            }
            foreach(var room in worldRooms)
            {
                if(!WorldMapRoomRenderedInHud(room))continue;
                if(!worldMapRoomTextures.TryGetValue(room.Name,out var tex)||tex?.Encoded==null)
                    worldMapRoomTextures[room.Name]=tex=new WorldMapRoomTexture{Encoded=WorldMapBuildFallbackEncodedRoom(room),FromOriginalPng=false};
                Rectangle rr=WorldMapRoomCurrentPackedRect(room,layout);g.DrawImageUnscaled(tex.Encoded,rr.X,rr.Y);
            }
        }
        return output;
    }

    private static void WorldMapCaptureRenderedCachePlacements(WorldMapPackedLayout layout)
    {
        worldMapRenderedCachedRooms.Clear();worldMapRenderedCachedPaintAreas.Clear();
        if(layout==null)return;
        foreach(var room in worldRooms)
        {
            if(!WorldMapRoomRenderedInHud(room)||string.IsNullOrWhiteSpace(room.Name))continue;
            worldMapRenderedCachedRooms[room.Name]=new WorldMapRenderedCachePlacement{Rect=WorldMapRoomCurrentPackedRect(room,layout),Layer=Math.Clamp(room.MapLayer,0,2)};
        }
        foreach(var area in worldMapPaintAreas)
        {
            if(area==null||string.IsNullOrWhiteSpace(area.Id))continue;
            worldMapRenderedCachedPaintAreas[area.Id]=new WorldMapRenderedCachePlacement{Rect=WorldMapPaintAreaPackedRect(area,layout),Layer=Math.Clamp(area.Layer,0,2)};
        }
    }

    private static void WorldMapReadPackedBitmapAll(Bitmap bitmap,out int[] pixels)
    {
        pixels=Array.Empty<int>();if(bitmap==null||bitmap.Width<=0||bitmap.Height<=0)return;
        int w=bitmap.Width,h=bitmap.Height;pixels=new int[w*h];
        BitmapData data=bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try
        {
            if(data.Stride==w*4)Marshal.Copy(data.Scan0,pixels,0,pixels.Length);
            else for(int y=0;y<h;y++)Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),pixels,y*w,w);
        }
        finally{bitmap.UnlockBits(data);}
    }

    private static void WorldMapCopyPackedBitmapRect(Bitmap bitmap,Rectangle rect,int[] pixels)
    {
        if(bitmap==null||pixels==null||pixels.Length!=bitmap.Width*bitmap.Height)return;
        rect=Rectangle.Intersect(rect,new Rectangle(0,0,bitmap.Width,bitmap.Height));if(rect.Width<=0||rect.Height<=0)return;
        BitmapData data=bitmap.LockBits(rect,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try
        {
            int[] row=new int[rect.Width];
            for(int y=0;y<rect.Height;y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,rect.Width);
                Array.Copy(row,0,pixels,(rect.Y+y)*bitmap.Width+rect.X,rect.Width);
            }
        }
        finally{bitmap.UnlockBits(data);}
    }

    private static List<(int Layer,Rectangle Rect)> WorldMapMergeRenderedPatchRects(List<(int Layer,Rectangle Rect)> input,WorldMapPackedLayout layout)
    {
        var result=new List<(int Layer,Rectangle Rect)>();if(layout==null)return result;
        Rectangle bounds=new(0,0,layout.Width,layout.Height);
        foreach(var item in input)
        {
            Rectangle rect=Rectangle.Intersect(item.Rect,bounds);if(rect.Width<=0||rect.Height<=0)continue;
            int layer=Math.Clamp(item.Layer,0,2);bool merged=false;
            for(int i=0;i<result.Count;i++)
            {
                if(result[i].Layer!=layer)continue;
                Rectangle a=result[i].Rect,b=rect;Rectangle expanded=a;expanded.Inflate(2,2);
                if(!expanded.IntersectsWith(b))continue;
                result[i]=(layer,Rectangle.Union(a,b));merged=true;break;
            }
            if(!merged)result.Add((layer,rect));
        }
        // One extra pass catches chains created by the first union pass.
        for(int i=0;i<result.Count;i++)for(int j=result.Count-1;j>i;j--)
        {
            if(result[i].Layer!=result[j].Layer)continue;
            Rectangle expanded=result[i].Rect;expanded.Inflate(2,2);
            if(!expanded.IntersectsWith(result[j].Rect))continue;
            result[i]=(result[i].Layer,Rectangle.Union(result[i].Rect,result[j].Rect));result.RemoveAt(j);
        }
        return result;
    }

    private static bool WorldMapRebuildRenderedPackedCache(WorldMapPackedLayout requestedLayout=null)
    {
        WorldMapPackedLayout layout=requestedLayout??WorldMapCreateRenderedCacheLayout();if(layout==null)return false;
        using Bitmap next=WorldMapBuildPackedBitmapForLayout(layout);if(next==null)return false;
        try{worldMapRenderedPackedCache?.Dispose();}catch{}
        worldMapRenderedPackedCache=null;worldMapRenderedPackedLayout=WorldMapCloneLayout(layout);
        WorldMapReadPackedBitmapAll(next,out worldMapRenderedPackedPixels);
        worldMapRenderedFog=WorldMapBuildFullyRevealedFog(worldMapRenderedPackedPixels,next.Width,next.Height,out worldMapRenderedFogW,out worldMapRenderedFogH);
        WorldMapCaptureRenderedCachePlacements(worldMapRenderedPackedLayout);
        worldMapRenderedDirtyRoomPixels.Clear();worldMapRenderedDirtyPaintAreaPixels.Clear();
        worldMapRenderedPendingDisplayPatches.Clear();worldMapRenderedFullDisplayDirty=true;worldMapRenderedDisplayDirty=true;
        worldMapRenderedPackedDirty=false;worldMapPreviewLayout=WorldMapCloneLayout(worldMapRenderedPackedLayout);return true;
    }

    private static bool WorldMapPatchRenderedPackedCache()
    {
        if(worldMapRenderedPackedLayout==null||worldMapRenderedPackedPixels==null||worldMapRenderedPackedPixels.Length!=worldMapRenderedPackedLayout.Width*worldMapRenderedPackedLayout.Height)return WorldMapRebuildRenderedPackedCache();
        var expanded=WorldMapCloneLayout(worldMapRenderedPackedLayout);
        if(WorldMapExpandRenderedCacheLayoutForContent(expanded))return WorldMapRebuildRenderedPackedCache(expanded);

        var patches=new List<(int Layer,Rectangle Rect)>();
        var currentRooms=new Dictionary<string,WorldMapRenderedCachePlacement>(StringComparer.OrdinalIgnoreCase);
        foreach(var room in worldRooms)
        {
            if(!WorldMapRoomRenderedInHud(room)||string.IsNullOrWhiteSpace(room.Name))continue;
            var cur=new WorldMapRenderedCachePlacement{Rect=WorldMapRoomCurrentPackedRect(room,worldMapRenderedPackedLayout),Layer=Math.Clamp(room.MapLayer,0,2)};
            currentRooms[room.Name]=cur;
            if(!worldMapRenderedCachedRooms.TryGetValue(room.Name,out var old)||old.Layer!=cur.Layer||old.Rect!=cur.Rect)
            {
                if(old!=null)patches.Add((old.Layer,old.Rect));patches.Add((cur.Layer,cur.Rect));
            }
            else if(worldMapRenderedDirtyRoomPixels.Contains(room.Name))patches.Add((cur.Layer,cur.Rect));
        }
        foreach(var kv in worldMapRenderedCachedRooms)if(!currentRooms.ContainsKey(kv.Key))patches.Add((kv.Value.Layer,kv.Value.Rect));

        var currentAreas=new Dictionary<string,WorldMapRenderedCachePlacement>(StringComparer.OrdinalIgnoreCase);
        foreach(var area in worldMapPaintAreas)
        {
            if(area==null||string.IsNullOrWhiteSpace(area.Id))continue;
            var cur=new WorldMapRenderedCachePlacement{Rect=WorldMapPaintAreaPackedRect(area,worldMapRenderedPackedLayout),Layer=Math.Clamp(area.Layer,0,2)};
            currentAreas[area.Id]=cur;
            if(!worldMapRenderedCachedPaintAreas.TryGetValue(area.Id,out var old)||old.Layer!=cur.Layer||old.Rect!=cur.Rect)
            {
                if(old!=null)patches.Add((old.Layer,old.Rect));patches.Add((cur.Layer,cur.Rect));
            }
            else if(worldMapRenderedDirtyPaintAreaPixels.Contains(area.Id))patches.Add((cur.Layer,cur.Rect));
        }
        foreach(var kv in worldMapRenderedCachedPaintAreas)if(!currentAreas.ContainsKey(kv.Key))patches.Add((kv.Value.Layer,kv.Value.Rect));

        var merged=WorldMapMergeRenderedPatchRects(patches,worldMapRenderedPackedLayout);
        if(merged.Count>0)
        {
            // Never open Graphics on the full packed map during editing. GDI+ can stall simply creating
            // a drawing surface over a huge region bitmap. Rebuild each dirty rectangle in a tiny
            // scratch bitmap, then copy only those rows into the packed int[] cache.
            foreach(var patch in merged)
            {
                Rectangle pr=patch.Rect;if(pr.Width<=0||pr.Height<=0)continue;
                using var scratch=new Bitmap(pr.Width,pr.Height,PixelFormat.Format32bppArgb);
                using(Graphics g=Graphics.FromImage(scratch))
                {
                    g.CompositingMode=CompositingMode.SourceCopy;g.Clear(Color.FromArgb(255,0,255,0));
                    g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
                    foreach(var area in worldMapPaintAreas)
                    {
                        if(area==null||Math.Clamp(area.Layer,0,2)!=patch.Layer)continue;WorldMapEnsurePaintAreaBitmap(area);
                        Rectangle ar=WorldMapPaintAreaPackedRect(area,worldMapRenderedPackedLayout);if(!ar.IntersectsWith(pr))continue;
                        if(area.Encoded!=null)g.DrawImageUnscaled(area.Encoded,ar.X-pr.X,ar.Y-pr.Y);
                    }
                    foreach(var room in worldRooms)
                    {
                        if(!WorldMapRoomRenderedInHud(room)||Math.Clamp(room.MapLayer,0,2)!=patch.Layer)continue;
                        Rectangle rr=WorldMapRoomCurrentPackedRect(room,worldMapRenderedPackedLayout);if(!rr.IntersectsWith(pr))continue;
                        if(!worldMapRoomTextures.TryGetValue(room.Name,out var tex)||tex?.Encoded==null)
                            worldMapRoomTextures[room.Name]=tex=new WorldMapRoomTexture{Encoded=WorldMapBuildFallbackEncodedRoom(room),FromOriginalPng=false};
                        g.DrawImageUnscaled(tex.Encoded,rr.X-pr.X,rr.Y-pr.Y);
                    }
                }
                BitmapData data=scratch.LockBits(new Rectangle(0,0,pr.Width,pr.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                try
                {
                    int[] row=new int[pr.Width];
                    for(int y=0;y<pr.Height;y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,pr.Width);
                        Array.Copy(row,0,worldMapRenderedPackedPixels,(pr.Y+y)*worldMapRenderedPackedLayout.Width+pr.X,pr.Width);
                    }
                }
                finally{scratch.UnlockBits(data);}
                WorldMapPatchFullyRevealedFog(pr);
                worldMapRenderedPendingDisplayPatches.Add((patch.Layer,pr));
            }
        }

        worldMapRenderedCachedRooms.Clear();foreach(var kv in currentRooms)worldMapRenderedCachedRooms[kv.Key]=kv.Value;
        worldMapRenderedCachedPaintAreas.Clear();foreach(var kv in currentAreas)worldMapRenderedCachedPaintAreas[kv.Key]=kv.Value;
        worldMapRenderedDirtyRoomPixels.Clear();worldMapRenderedDirtyPaintAreaPixels.Clear();
        worldMapRenderedPackedDirty=false;worldMapPreviewLayout=WorldMapCloneLayout(worldMapRenderedPackedLayout);return true;
    }

    private static bool WorldMapEnsureRenderedPackedCache()
    {
        if(worldMapRenderedPackedLayout==null||worldMapRenderedPackedPixels==null||worldMapRenderedPackedPixels.Length!=worldMapRenderedPackedLayout.Width*worldMapRenderedPackedLayout.Height)return WorldMapRebuildRenderedPackedCache();
        if(worldMapRenderedPackedDirty)return WorldMapPatchRenderedPackedCache();
        worldMapPreviewLayout=WorldMapCloneLayout(worldMapRenderedPackedLayout);return true;
    }

    private static Bitmap WorldMapColorizeLayer(Bitmap packed,WorldMapPackedLayout layout,int layer)
    {
        layer=Math.Clamp(layer,0,2);int w=layout.Width,h=layout.LayerHeight;var result=new Bitmap(w,h,PixelFormat.Format32bppArgb);
        Rectangle srcRect=new(0,0,packed.Width,packed.Height),dstRect=new(0,0,w,h);
        BitmapData sd=packed.LockBits(srcRect,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        BitmapData dd=result.LockBits(dstRect,ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
        try
        {
            int[] src=new int[packed.Width*packed.Height],dst=new int[w*h];
            if(sd.Stride==packed.Width*4)Marshal.Copy(sd.Scan0,src,0,src.Length);
            else
            {
                for(int y=0;y<packed.Height;y++)Marshal.Copy(IntPtr.Add(sd.Scan0,y*sd.Stride),src,y*packed.Width,packed.Width);
            }
            int sliceTop=layout.Height-(layer+1)*h;bool aerial=worldMapAerialLayers[layer];
            for(int y=0;y<h;y++)
            {
                int si=(sliceTop+y)*w,di=y*w;
                for(int x=0;x<w;x++)dst[di+x]=WorldMapStaticShaderArgb(src[si+x],aerial,layer,x);
            }
            if(dd.Stride==w*4)Marshal.Copy(dst,0,dd.Scan0,dst.Length);
            else for(int y=0;y<h;y++)Marshal.Copy(dst,y*w,IntPtr.Add(dd.Scan0,y*dd.Stride),w);
        }
        finally{packed.UnlockBits(sd);result.UnlockBits(dd);}
        return result;
    }

    private static void WorldMapReleaseLayerDisplaysNow()
    {
        // Only call this at the beginning of WorldMapDrawCanvas, before this frame queues AddImage calls.
        // Doing it from the right panel after AddImage is exactly what caused the id=178 stale binding crash.
        for(int i=0;i<worldMapLayerDisplays.Length;i++)
        {
            ImageGpu gpu=worldMapLayerDisplays[i];if(gpu==null)continue;
            try{renderer.RemoveImGuiBinding(gpu.Texture);}catch{}
            try{gpu.Texture?.Dispose();}catch{}
            worldMapLayerDisplays[i]=null;
        }
    }

    private static void WorldMapRetireLayerDisplays()
    {
        // This path can run after the map canvas already submitted AddImage calls. Defer destruction
        // through the same post-frame retirement list used by room previews instead of invalidating a
        // binding still referenced by the current ImGui draw list.
        for(int i=0;i<worldMapLayerDisplays.Length;i++)
        {
            ImageGpu gpu=worldMapLayerDisplays[i];worldMapLayerDisplays[i]=null;
            if(gpu!=null)worldRetiredPreviewGpu.Add(gpu);
        }
        worldMapLayerDisplaysDirty=true;worldMapPreviewLayout=null;
    }


    private static void WorldMapMarkLayerDisplaysDirty(){worldMapLayerDisplaysDirty=true;worldMapRenderedDisplayDirty=true;worldMapRenderedFullDisplayDirty=true;worldMapProjectionCache.Clear();}

    private static void WorldMapKeepRenderedPreviewAfterHistory()
    {
        // Undo/redo is content history, not view history. Reassert the rendered-map presentation
        // without translating the camera or routing through the Canon/Dev toggle path. This is
        // deliberately unconditional because a timeline restore can release all resident map GPU
        // resources while leaving the user's Rendered Map choice conceptually active.
        worldMapRenderedPreview=true;
        WorldMapEnsureInitialized();
        worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;
        worldMapRenderedUndoRefreshPending=true;
        worldMapRenderedDisplayDirty=true;
        if(worldMapRenderedDisplay==null)worldMapRenderedFullDisplayDirty=true;
        worldMapProjectionCache.Clear();
    }

    private static void WorldMapForceRenderedRefreshAfterUndoRedo()
    {
        // Undo/redo already records changed room texels, paint areas and old/new placements in the
        // packed-cache dirty tracker. Keep the existing GPU snapshot alive so the next canvas frame
        // can patch only those projected rectangles instead of throwing away a huge-region preview.
        worldMapRenderedUndoRefreshPending=true;
        worldMapRenderedDisplayDirty=true;
        // Do not dirty Canon/Dev/Geometry layer displays here. Rendered undo patches its own resident
        // cache; invalidating the other mode was the path that made Ctrl+Z appear to fall back to
        // Geometry and could leave the rendered preview waiting on an unrelated rebuild.
        worldMapBrushPainting=false;
        
    }

    private static void WorldMapEnsureLayerDisplays()
    {
        if(!worldMapLayerDisplaysDirty&&worldMapPreviewLayout!=null&&worldMapLayerDisplays.All(g=>g!=null))return;
        // Deferred replacement: previous frame is already finished when this function runs.
        WorldMapReleaseLayerDisplaysNow();worldMapPreviewLayout=null;
        using Bitmap packed=WorldMapBuildPackedBitmapCurrent(true,out var layout,out _,out _);if(packed==null||layout==null)return;
        worldMapPreviewLayout=layout;
        for(int layer=0;layer<3;layer++)
        {
            using Bitmap display=WorldMapColorizeLayer(packed,layout,layer);
            worldMapLayerDisplays[layer]=UploadBitmapPersistent(display);
        }
        worldMapLayerDisplaysDirty=false;
    }

    private static void WorldMapInvalidateAllDisplays()=>WorldMapMarkPackedContentDirty();
    private static void WorldMapInvalidateDisplay(WorldRoom room)=>WorldMapMarkPackedContentDirty();

    private static void WorldMapEnsureInitialized()
    {
        if(worldMapInitialized)return;worldMapInitialized=true;
        string effective=currentProject!=null&&currentProject.Kind==RexProjectKind.World
            ?ProjectResolveProjectMapForEditor(currentProject,worldFilePath,worldRegion,worldSelectedTimeline)
            :WorldResolveMapConfigPath(worldFilePath,worldRegion,worldSelectedTimeline);
        if(string.IsNullOrWhiteSpace(effective)&&currentProject!=null&&currentProject.Kind==RexProjectKind.World&&!ProjectIsOfficialGameRegionAcronym(worldRegion))
        {
            ProjectEnsureCanonicalPaths(currentProject);effective=currentProject.MapTxt;
            try{if(!string.IsNullOrWhiteSpace(effective)){Directory.CreateDirectory(Path.GetDirectoryName(effective)??currentProject.Root);if(!File.Exists(effective))File.WriteAllText(effective,string.Empty,new UTF8Encoding(false));}}catch(Exception ex){Log("WORLD MAP blank project map create failed: "+ex.Message);}
        }
        if(!string.IsNullOrWhiteSpace(effective)){worldMapPath=effective;WorldMapApplyAuthoredConfig(worldMapPath);}
        worldMapName=!string.IsNullOrWhiteSpace(effective)
            ? WorldMapResolveAuthoredNameInDirectory(Path.GetDirectoryName(effective)??string.Empty,worldRegion,worldSelectedTimeline)
            : WorldMapResolveAuthoredName(worldFilePath,worldRegion,worldSelectedTimeline);
        foreach(WorldRoom room in worldRooms)if(room.HasMapPos)room.MapEditorPos=new Vector2(room.CanonMapPos.X,-room.CanonMapPos.Y);
        worldMapImagePath=WorldMapResolveImagePath();worldMapImageMetaPath=WorldMapResolveImageMetaPath(worldMapImagePath);
        WorldMapSyncRuntimeRoomSizes();
        WorldMapReadRegionVisualProperties();WorldMapReadConnections();WorldMapCaptureSourceRoomTextures();WorldMapLoadProjectBrushAutosavePatches();WorldMapLoadPaintAreas();WorldMapCaptureAuthoredPreviewLayout();WorldMapLogPackingFrameDiagnostics();WorldMapRestoreCurrentDraft();
        // A timeline draft can carry the old informational width/height too; reassert room TXT size
        // after restoring it. Any mismatch means the PNG must be regenerated, not merely the TXT.
        WorldMapSyncRuntimeRoomSizes();
        if(worldMapRuntimeSizeMismatchRooms.Count>0){worldDirtyMap=true;worldDirtyMapImage=true;worldMapAuthoredPreviewLayout=null;}
        if(worldMapAuthoredOriginMismatch){worldDirtyMap=true;worldDirtyMapImage=true;}
        WorldMapMarkLayerDisplaysDirty();
        int original=worldMapRoomTextures.Values.Count(t=>t.FromOriginalPng),mapped=worldRooms.Count(WorldMapRoomRenderedInHud);
        worldStatus=string.IsNullOrWhiteSpace(worldMapPath)?"Map mode: map_XX.txt not found.":$"Map mode: {mapped} mapped rooms | source texels {original}/{mapped} from {Path.GetFileName(worldMapImagePath)}.";
        if(worldMapRuntimeSizeMismatchRooms.Count>0)worldStatus+=$" Runtime size repair pending for {worldMapRuntimeSizeMismatchRooms.Count} room(s); Save Map to realign HUD/player positions.";
        if(worldMapAuthoredOriginMismatch)worldStatus+=" HUD packed-map size/frame repair pending; Save Map to restore the exact DevTools PNG dimensions and in-game room scale.";
    }

    private static float WorldMapLayerAlpha(int layer)
    {
        layer=Math.Clamp(layer,0,2);return worldMapVisibleLayers[layer]?WorldMapSpriteAlpha(layer):0f;
    }

    // Project one packed-map pixel through the actual Map/MapAerial shader. The shader is written
    // screen->texture, so packed->screen needs a small fixed-point inverse of its radial displacement.
    // This path is for image-space hitboxes/brush overlays; connection endpoints use RoomToMapPos below.
    private static Vector2 WorldMapHudProjectSlicePoint(Vector2 p,int layer,WorldMapPackedLayout layout,Vector2 screenSize)
    {
        if(layout==null)return Vector2.Zero;
        layer=Math.Clamp(layer,0,2);bool aerial=worldMapAerialLayers[layer];
        var cacheKey=new WorldMapProjectionKey(p,layer,layout,screenSize,aerial);
        if(worldMapProjectionCache.TryGetValue(cacheKey,out Vector2 cached))return cached;
        float sw=Math.Max(1f,screenSize.X),sh=Math.Max(1f,screenSize.Y);
        int mapW=Math.Max(1,layout.Width),mapH=Math.Max(1,layout.LayerHeight);
        float targetGrabX=p.X/mapW;
        float targetGrabY=(layer+(mapH-p.Y)/mapH)/3f; // slice top-down -> full packed UV bottom-up
        float clrY=(2-layer)/3f+worldMapFocusLayer/6f;
        float depthScale=3.25f+(4.75f-3.25f)*clrY;
        float sliceCenter=layer/3f+1f/6f;

        Vector2 Grab(float u,float v)
        {
            Vector2 d=WorldMapShaderDisplacement(u,v,mapW,mapH,aerial);
            return new Vector2(
                .5f+(u-.5f)*(sw/mapW)/depthScale-d.X,
                sliceCenter+((v-.5f)*(sh/mapH)/depthScale)/3f-d.Y);
        }

        // Start from the no-warp inverse, then Newton-solve the exact shader equation. Fixed-point
        // iteration can miss by many pixels on MapAerial near the screen edge; Newton stays subpixel.
        float startUvX=.5f+(targetGrabX-.5f)*mapW*depthScale/sw;
        float startUvY=.5f+(targetGrabY-sliceCenter)*3f*mapH*depthScale/sh;
        float uvX=startUvX,uvY=startUvY;
        const float eps=.0001f;
        for(int i=0;i<8;i++)
        {
            if(!float.IsFinite(uvX)||!float.IsFinite(uvY)){uvX=startUvX;uvY=startUvY;break;}
            Vector2 f=Grab(uvX,uvY)-new Vector2(targetGrabX,targetGrabY);
            if(!float.IsFinite(f.X)||!float.IsFinite(f.Y)){uvX=startUvX;uvY=startUvY;break;}
            if(f.LengthSquared()<1e-14f)break;
            Vector2 xu=Grab(uvX+eps,uvY),yv=Grab(uvX,uvY+eps),baseGrab=f+new Vector2(targetGrabX,targetGrabY);
            float a=(xu.X-baseGrab.X)/eps,c=(xu.Y-baseGrab.Y)/eps;
            float b=(yv.X-baseGrab.X)/eps,d=(yv.Y-baseGrab.Y)/eps;
            float det=a*d-b*c;if(!float.IsFinite(det)||MathF.Abs(det)<1e-9f)break;
            float du=(d*f.X-b*f.Y)/det,dv=(-c*f.X+a*f.Y)/det;
            if(!float.IsFinite(du)||!float.IsFinite(dv)||MathF.Abs(du)>1f||MathF.Abs(dv)>1f){uvX=startUvX;uvY=startUvY;break;}
            uvX=Math.Clamp(uvX-du,-.25f,1.25f);uvY=Math.Clamp(uvY-dv,-.25f,1.25f);
        }
        if(!float.IsFinite(uvX)||!float.IsFinite(uvY)){uvX=startUvX;uvY=startUvY;}
        Vector2 result=new(uvX*sw,uvY*sh);
        if(worldMapProjectionCache.Count>65536)worldMapProjectionCache.Clear();
        worldMapProjectionCache[cacheKey]=result;return result;
    }

    private static Vector2 WorldMapHudPointToCanvasForView(Vector2 hudPoint,Vector2 canvasMin,Vector2 canvasMax,float viewZoom,Vector2 viewPan)
    {
        Vector2 size=Vector2.Max(Vector2.One,canvasMax-canvasMin);
        Vector2 virtualSize=(worldMapRenderedPreview&&worldMapRenderedVirtualW>0&&worldMapRenderedVirtualH>0)
            ?new Vector2(worldMapRenderedVirtualW,worldMapRenderedVirtualH):size;
        // Futile is bottom-up; ImGui is top-down. The cached bitmap is a downsample of the virtual
        // HUD screen. Keep the editor inspection transform explicit so dirty-rect projection can use
        // the transform actually baked into the GPU texture, even when zoom-out itself is UI-only.
        Vector2 local=new(hudPoint.X/virtualSize.X*size.X,(1f-hudPoint.Y/virtualSize.Y)*size.Y);
        Vector2 center=size*.5f;
        local=center+(local-center)*MathF.Max(.001f,viewZoom)+viewPan;
        return canvasMin+local+WorldMapRenderedViewPixelBias;
    }

    private static Vector2 WorldMapHudPointToCanvas(Vector2 hudPoint,Vector2 canvasMin,Vector2 canvasMax)
        =>WorldMapHudPointToCanvasForView(hudPoint,canvasMin,canvasMax,worldZoom,worldPan);

    private static Vector2 WorldMapSliceToScreenForView(Vector2 p,int layer,WorldMapPackedLayout layout,Vector2 canvasMin,Vector2 canvasMax,float viewZoom,Vector2 viewPan)
    {
        Vector2 size=Vector2.Max(Vector2.One,canvasMax-canvasMin);
        Vector2 projectionSize=(worldMapRenderedPreview&&worldMapRenderedVirtualW>0&&worldMapRenderedVirtualH>0)
            ?new Vector2(worldMapRenderedVirtualW,worldMapRenderedVirtualH):size;
        return WorldMapHudPointToCanvasForView(WorldMapHudProjectSlicePoint(p,layer,layout,projectionSize),canvasMin,canvasMax,viewZoom,viewPan);
    }

    private static Vector2 WorldMapSliceToScreen(Vector2 p,int layer,WorldMapPackedLayout layout,Vector2 canvasMin,Vector2 canvasMax)
        =>WorldMapSliceToScreenForView(p,layer,layout,canvasMin,canvasMax,worldZoom,worldPan);

    private static Vector2 WorldMapConnectionEndpoint(WorldRoom room,Vector2 tile,WorldMapPackedLayout layout)
    {
        RectangleF r=WorldMapRoomSliceRect(room,layout);float h=WorldMapRoomHeight(room);
        // IMPORTANT: map_XX Connection coordinates are the integer tile coordinates written by
        // DevInterface.MapPage, but HUD.Map does NOT place the connector on a bitmap texel center.
        // RoomToMapPos feeds tile*20 directly through (pos - roomSize*20/2)/20, i.e. a continuous
        // room-space coordinate. When that bottom-up Y is expressed in our top-down packed slice,
        // the exact HUD equivalent is h-y. Using h-1-y moves every already-authored gate one tile.
        return new Vector2(r.X+tile.X,r.Y+(h-tile.Y));
    }

    private static Vector2 WorldMapApplyRoomToMapRadial(Vector2 mapPos,float projection,Vector2 mapSize,Vector2 screenSize)
    {
        // HUD.Map.RoomToMapPos lines 1202-1211. Mathf.InverseLerp clamps to 0..1. This correction
        // is deliberately different from Map.shader's inverse sampling warp; Rain World uses both.
        float sw=Math.Max(1f,screenSize.X),sh=Math.Max(1f,screenSize.Y);
        Vector2 a=new(Math.Clamp(mapPos.X/sw,0f,1f),Math.Clamp(mapPos.Y/sh,0f,1f));
        Vector2 delta=a-new Vector2(.5f,.5f);float len=delta.Length();
        if(len<=.0000001f)return mapPos;
        float f=Math.Clamp(len,0f,1f);Vector2 radial=delta/len*(1.32f*MathF.Pow(f,4.81f));
        radial.Y*=.5f;
        radial.X/=Math.Max(.000001f,mapSize.X/500f);
        radial.Y/=Math.Max(.000001f,mapSize.Y/500f);
        radial.X*=mapSize.X*projection*WorldMapHudScale;
        radial.Y*=mapSize.Y*projection*WorldMapHudScale;
        return mapPos+radial;
    }

    private static Vector2 WorldMapRoomToHudPosExact(WorldRoom room,Vector2 tile,WorldMapPackedLayout layout,Vector2 screenSize)
    {
        if(room==null||layout==null)return Vector2.Zero;
        float sw=Math.Max(1f,screenSize.X),sh=Math.Max(1f,screenSize.Y);Vector2 screenCenter=new(sw*.5f,sh*.5f);
        Vector2 mapSize=new(Math.Max(1,layout.Width),Math.Max(1,layout.LayerHeight));Vector2 panPos=mapSize*.5f;
        Vector2 canon=new(room.MapEditorPos.X,-room.MapEditorPos.Y);
        // mapData.PositionOfRoom is World.LoadMapConfig-normalized. Never use packed PNG MinX/MinY
        // here: DevInterface exporter bounds are a separate frame (notably for OffScreenDen).
        Vector2 runtimeMapPos=canon-WorldMapRuntimeLowerLeft();
        Vector2 roomPixels=new(WorldMapRoomWidth(room)*20f,WorldMapRoomHeight(room)*20f);
        Vector2 inRoomPixels=tile*20f;
        Vector2 mapPos=(runtimeMapPos/3f+new Vector2(10f,10f)+(inRoomPixels-roomPixels*.5f)/20f-panPos)*WorldMapHudScale+screenCenter;
        float projection=WorldMapLayerProjectionScale(room.MapLayer);
        mapPos=screenCenter+(mapPos-screenCenter)*projection;
        return WorldMapApplyRoomToMapRadial(mapPos,projection,mapSize,screenSize);
    }

    private static Vector2 WorldMapConnectionToScreenExact(WorldRoom room,Vector2 tile,WorldMapPackedLayout layout,Vector2 canvasMin,Vector2 canvasMax)
    {
        // The editor must never project entrances through an independent approximation of
        // HUD.Map.RoomToMapPos while the room image goes through Map/MapAerial.shader. Convert the
        // entrance to the exact packed texel first, then use the SAME packed->shader->canvas path as
        // the bitmap itself. This guarantees selection outlines, dots and curves stay on the room.
        if(room==null||layout==null)return canvasMin;
        Vector2 packed=WorldMapConnectionEndpoint(room,tile,layout);
        return WorldMapSliceToScreen(packed,Math.Clamp(room.MapLayer,0,2),layout,canvasMin,canvasMax);
    }

    private static Vector2 WorldMapConnectionTexturePosExact(WorldRoom room,Vector2 tile)
    {
        if(room==null||worldMapPreviewLayout==null)return Vector2.Zero;
        return WorldMapConnectionEndpoint(room,tile,worldMapPreviewLayout);
    }

    private static Vector2 WorldMapDirectionScreen(int dir)=>Math.Clamp(dir,0,3) switch
    {
        0=>new Vector2(-1,0),1=>new Vector2(0,1),2=>new Vector2(1,0),_=>new Vector2(0,-1)
    };

    private static Vector2 WorldMapBezier(Vector2 a,Vector2 ca,Vector2 b,Vector2 cb,float t)
    {
        float u=1f-t;return u*u*u*a+3f*u*u*t*ca+3f*u*t*t*cb+t*t*t*b;
    }

    private static float WorldMapAerialBackgroundAlpha()
    {
        float a=0f;
        for(int layer=0;layer<3;layer++)
            if(worldMapVisibleLayers[layer]&&worldMapAerialLayers[layer])a=Math.Max(a,1f-WorldMapOutOfFocus(layer));
        // HUD.Map: backgroundBlack.alpha = a1 * .5 * fade; fully revealed/static preview has fade=1.
        return a*.5f;
    }

    private static void WorldMapDrawHudLayers(ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        if(worldMapRenderedDisplay==null)return;
        Vector2 size=Vector2.Max(Vector2.One,canvasMax-canvasMin),center=size*.5f;
        // Camera navigation never rebakes the map snapshot. Pan/zoom always transforms the canonical
        // resident GPU texture immediately; only authored content/canvas-size changes invalidate it.
        float bakedZoom=Math.Max(.001f,worldMapRenderedBakedZoom),ratio=worldZoom/bakedZoom;
        Vector2 bakedPanForCanvas=WorldMapRenderedBakedPanForCanvas((int)MathF.Round(size.X),(int)MathF.Round(size.Y));
        Vector2 relativePan=worldPan-bakedPanForCanvas*ratio;
        if(!float.IsFinite(ratio)||!float.IsFinite(relativePan.X)||!float.IsFinite(relativePan.Y))return;
        Vector2 p0=canvasMin+center+(Vector2.Zero-center)*ratio+relativePan+WorldMapRenderedViewPixelBias;
        Vector2 p1=canvasMin+center+(size-center)*ratio+relativePan+WorldMapRenderedViewPixelBias;
        if(!float.IsFinite(p0.X)||!float.IsFinite(p0.Y)||!float.IsFinite(p1.X)||!float.IsFinite(p1.Y))return;
        // Explicitly clip the display-only transform to the map viewport. This is intentionally only
        // presentation state; it cannot affect packed PNG coordinates or Save Map output.
        dl.PushClipRect(canvasMin,canvasMax,true);
        dl.AddImage(worldMapRenderedDisplay.Binding,p0,p1,Vector2.Zero,Vector2.One,0xFFFFFFFFu);
        dl.PopClipRect();
    }

    private static bool WorldMapClipLineToCanvas(ref Vector2 a,ref Vector2 b,Vector2 canvasMin,Vector2 canvasMax,float pad=8f)
    {
        if(!float.IsFinite(a.X)||!float.IsFinite(a.Y)||!float.IsFinite(b.X)||!float.IsFinite(b.Y))return false;
        Vector2 mn=canvasMin-new Vector2(pad),mx=canvasMax+new Vector2(pad),d=b-a;float t0=0f,t1=1f;
        bool Clip(float p,float q)
        {
            if(MathF.Abs(p)<1e-6f)return q>=0f;
            float r=q/p;
            if(p<0f){if(r>t1)return false;if(r>t0)t0=r;}
            else{if(r<t0)return false;if(r<t1)t1=r;}
            return true;
        }
        if(!Clip(-d.X,a.X-mn.X)||!Clip(d.X,mx.X-a.X)||!Clip(-d.Y,a.Y-mn.Y)||!Clip(d.Y,mx.Y-a.Y))return false;
        Vector2 oa=a;a=oa+d*t0;b=oa+d*t1;return true;
    }

    private static void WorldMapDrawConnections(ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        if(!worldShowConnections||worldMapPreviewLayout==null)return;WorldMapPackedLayout layout=worldMapPreviewLayout;
        foreach(var con in worldMapConnections)
        {
            if(con==null||!worldRoomByName.TryGetValue(con.RoomA,out var a)||!worldRoomByName.TryGetValue(con.RoomB,out var b)||!WorldMapRoomRenderedInHud(a)||!WorldMapRoomRenderedInHud(b))continue;
            float aa=worldMapVisibleLayers[Math.Clamp(a.MapLayer,0,2)]?WorldMapSpriteAlpha(a.MapLayer,true):0f;
            float ab=worldMapVisibleLayers[Math.Clamp(b.MapLayer,0,2)]?WorldMapSpriteAlpha(b.MapLayer,true):0f;if(aa<=0&&ab<=0)continue;
            Vector2 pa=WorldMapConnectionToScreenExact(a,con.PosA,layout,canvasMin,canvasMax);
            Vector2 pb=WorldMapConnectionToScreenExact(b,con.PosB,layout,canvasMin,canvasMax);
            if(!float.IsFinite(pa.X)||!float.IsFinite(pa.Y)||!float.IsFinite(pb.X)||!float.IsFinite(pb.Y))continue;
            if(WorldMapRenderedNavigationHot())
            {
                Vector2 clippedA=pa,clippedB=pb;if(WorldMapClipLineToCanvas(ref clippedA,ref clippedB,canvasMin,canvasMax))
                {
                    float alpha=Math.Clamp(Math.Max(aa,ab)*.72f,0f,1f);uint col=ImGui.ColorConvertFloat4ToU32(new Vector4(1,1,1,alpha));dl.AddLine(clippedA,clippedB,col,1.5f);
                }
                continue;
            }
            Vector2 canvasSize=Vector2.Max(Vector2.One,canvasMax-canvasMin),canvasCenter=(canvasMin+canvasMax)*.5f;
            float guard=Math.Max(canvasSize.X,canvasSize.Y)*6f;
            if(MathF.Abs(pa.X-canvasCenter.X)>guard||MathF.Abs(pa.Y-canvasCenter.Y)>guard||MathF.Abs(pb.X-canvasCenter.X)>guard||MathF.Abs(pb.Y-canvasCenter.Y)>guard)continue;
            float distance=Vector2.Distance(pa,pb),d=distance>300?((distance+300f)*.5f):distance;
            Vector2 da=WorldMapDirectionScreen(con.DirA),db=WorldMapDirectionScreen(con.DirB);
            bool opposed=Math.Abs(da.X+db.X)<.01f||Math.Abs(da.Y+db.Y)<.01f;
            float handle=Math.Min(opposed?d/3f:d/1.5f,Math.Max(canvasSize.X,canvasSize.Y)*2f);
            Vector2 ca=pa-da*handle,cb=pb-db*handle;
            // OnMapConnection.InitiateSprites uses distance in unprojected map-texture space / 2,
            // clamps to 2..100, then adds four segments for a cross-layer connection.
            Vector2 srcA=WorldMapConnectionTexturePosExact(a,con.PosA),srcB=WorldMapConnectionTexturePosExact(b,con.PosB);
            int segments=Math.Clamp((int)(Vector2.Distance(srcA,srcB)/2f),2,100);
            if(Math.Clamp(a.MapLayer,0,2)!=Math.Clamp(b.MapLayer,0,2))segments+=4;
            // MapShortcut.shader at _RAIN=0: cc = uv.y * (segments/2), discard when frac(cc)<.25.
            // TriangleMesh.MakeLongMesh maps uv.y k/(2*segments-1) to Bezier t=(k+1)/(2*segments),
            // so draw the exact visible 75% intervals in that same parameterization.
            float period=2f/segments,gap=.5f/segments;
            // Positions already include map zoom. Keep connector stroke in screen pixels so high map
            // zoom does not multiply thickness a second time (9.6x used to create ~19px lines).
            float thickness=2f;
            for(float u0=0f;u0<1f;u0+=period)
            {
                float va=Math.Min(1f,u0+gap),vb=Math.Min(1f,u0+period);if(vb<=va)continue;
                float ta=Math.Clamp((va*(2f*segments-1f)+1f)/(2f*segments),0f,1f);
                float tb=Math.Clamp((vb*(2f*segments-1f)+1f)/(2f*segments),0f,1f);if(tb<=ta)continue;
                int sub=Math.Max(2,(int)MathF.Ceiling((tb-ta)*segments*3f));Vector2 prev=WorldMapBezier(pa,ca,pb,cb,ta);
                for(int j=1;j<=sub;j++)
                {
                    float t=ta+(tb-ta)*(j/(float)sub);Vector2 cur=WorldMapBezier(pa,ca,pb,cb,t);
                    float alpha=Math.Clamp(aa+(ab-aa)*t,0f,1f);uint col=ImGui.ColorConvertFloat4ToU32(new Vector4(1,1,1,alpha));
                    Vector2 drawA=prev,drawB=cur;
                    if(WorldMapClipLineToCanvas(ref drawA,ref drawB,canvasMin,canvasMax))dl.AddLine(drawA,drawB,col,thickness);
                    prev=cur;
                }
            }
            // Entrance markers are screen-space UI, not world geometry; keep them readable at every zoom.
            float rr=2.4f;
            uint caDot=ImGui.ColorConvertFloat4ToU32(new Vector4(1,1,1,Math.Clamp(aa,0f,1f)));
            uint cbDot=ImGui.ColorConvertFloat4ToU32(new Vector4(1,1,1,Math.Clamp(ab,0f,1f)));
            dl.AddCircleFilled(pa,rr,caDot);dl.AddCircleFilled(pb,rr,cbDot);
        }
    }

    private static Vector2 WorldMapSimpleRoomSize(WorldRoom room)
    {
        float scale=worldMapEditorView==WorldMapEditorView.Dev?2f:3f;
        return new Vector2(WorldMapRoomWidth(room)*scale,WorldMapRoomHeight(room)*scale);
    }

    private static Vector2 WorldMapSimpleRoomTopLeft(WorldRoom room)
    {
        if(worldMapEditorView==WorldMapEditorView.Dev)
        {
            Vector2 dev=room.HasDevMapPos?room.DevMapPos:room.CanonMapPos;
            // RoomPanel.devPos is the DevInterface panel origin, not the canonical room center.
            return new Vector2(dev.X,-dev.Y);
        }
        return room.MapEditorPos-WorldMapSimpleRoomSize(room)*.5f;
    }

    private static Vector2 WorldMapSimpleRoomCenter(WorldRoom room)
    {
        Vector2 tl=WorldMapSimpleRoomTopLeft(room);return tl+WorldMapSimpleRoomSize(room)*.5f;
    }

    private static Vector4 WorldMapOverlayVector(WorldRoom room)
    {
        if(worldMapOverlayMode==WorldMapOverlayMode.Layers)
        {
            return Math.Clamp(room?.MapLayer??0,0,2) switch
            {
                0=>new Vector4(.30f,.52f,.95f,.46f),
                1=>new Vector4(.48f,.82f,.38f,.46f),
                _=>new Vector4(.92f,.48f,.30f,.46f)
            };
        }
        if(worldMapOverlayMode==WorldMapOverlayMode.Subregions)
        {
            string key=string.IsNullOrWhiteSpace(room?.MapSubregion)?"(main)":room.MapSubregion;uint h=2166136261u;
            foreach(char c in key){h^=char.ToUpperInvariant(c);h*=16777619u;}
            float r=.28f+((h&255)/255f)*.55f,g=.28f+(((h>>8)&255)/255f)*.55f,b=.28f+(((h>>16)&255)/255f)*.55f;
            return new Vector4(r,g,b,.48f);
        }
        return new Vector4(.18f,.20f,.25f,.42f);
    }

    private static uint WorldMapOverlayColor(WorldRoom room)=>ImGui.ColorConvertFloat4ToU32(WorldMapOverlayVector(room));

    private static Vector2 WorldMapSimpleConnectionEndpoint(WorldRoom room,Vector2 tile)
    {
        float scale=worldMapEditorView==WorldMapEditorView.Dev?2f:3f;
        Vector2 tl=WorldMapSimpleRoomTopLeft(room);float h=WorldMapRoomHeight(room);
        // map_XX Connection positions are Room.LocalCoordinateOfNode(node).Tile: X from the left,
        // Y from the runtime bottom. ImGui is top-down, so invert only Y and keep the exact tile point.
        return tl+new Vector2(tile.X*scale,(h-1f-tile.Y)*scale);
    }

    private static void WorldMapDrawSimpleConnections(ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        if(!worldShowConnections)return;
        foreach(var con in worldMapConnections)
        {
            if(con==null||!worldRoomByName.TryGetValue(con.RoomA,out var a)||!worldRoomByName.TryGetValue(con.RoomB,out var b)||!WorldMapRoomAuthoredInSelectedMap(a)||!WorldMapRoomAuthoredInSelectedMap(b))continue;
            if(!worldMapVisibleLayers[Math.Clamp(a.MapLayer,0,2)]||!worldMapVisibleLayers[Math.Clamp(b.MapLayer,0,2)])continue;
            Vector2 pa=canvasMin+worldPan+WorldMapSimpleConnectionEndpoint(a,con.PosA)*worldZoom;
            Vector2 pb=canvasMin+worldPan+WorldMapSimpleConnectionEndpoint(b,con.PosB)*worldZoom;
            Vector2 da=WorldMapDirectionScreen(con.DirA),db=WorldMapDirectionScreen(con.DirB);
            float dist=Vector2.Distance(pa,pb),d=dist>300f?(dist+300f)*.5f:dist;
            bool opposed=Math.Abs(da.X+db.X)<.01f||Math.Abs(da.Y+db.Y)<.01f;float handle=(opposed?d/3f:d/1.5f);
            Vector2 ca=pa-da*handle,cb=pb-db*handle;
            // Huge Canon/Dev maps used to tessellate every connection in the region, including curves
            // thousands of pixels outside the viewport. Cull by the Bezier control hull before doing
            // any segment work; a cubic Bezier is fully contained by that hull.
            Vector2 curveMin=Vector2.Min(Vector2.Min(pa,pb),Vector2.Min(ca,cb));
            Vector2 curveMax=Vector2.Max(Vector2.Max(pa,pb),Vector2.Max(ca,cb));
            const float cullMargin=24f;
            if(curveMax.X<canvasMin.X-cullMargin||curveMax.Y<canvasMin.Y-cullMargin||curveMin.X>canvasMax.X+cullMargin||curveMin.Y>canvasMax.Y+cullMargin)continue;
            int segments=Math.Clamp((int)(dist/18f),8,48);Vector2 prev=pa;uint col=0xC8B8C8D8u;
            for(int i=1;i<=segments;i++)
            {
                Vector2 cur=WorldMapBezier(pa,ca,pb,cb,i/(float)segments);dl.AddLine(prev,cur,col,1.5f);prev=cur;
            }
            float rr=2.6f;dl.AddCircleFilled(pa,rr,0xE8DDE9F4u);dl.AddCircleFilled(pb,rr,0xE8DDE9F4u);
        }
    }

    private static void WorldMapDrawSimpleRoomTarget(int index,WorldRoom room,ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        // Canon/Dev is the non-destructive authoring roster: keep every row from the resolved map
        // available here even when Rain World would hide it for the current timeline. Rendered Preview
        // below uses WorldMapRoomRenderedInHud and therefore matches the game's DisabledMapRooms pass.
        if(!WorldMapRoomAuthoredInSelectedMap(room)||!worldMapVisibleLayers[Math.Clamp(room.MapLayer,0,2)])return;
        Vector2 logicalPos=WorldMapSimpleRoomTopLeft(room),logicalSize=WorldMapSimpleRoomSize(room);
        Vector2 pos=canvasMin+worldPan+logicalPos*worldZoom,size=logicalSize*worldZoom,end=pos+size;if(size.X<2||size.Y<2)return;
        if(end.X<canvasMin.X||end.Y<canvasMin.Y||pos.X>canvasMax.X||pos.Y>canvasMax.Y)return;
        bool selected=index==worldSelectedRoom||worldMapRoomSelection.Contains(index);uint fill=WorldMapOverlayColor(room);uint edge=selected?0xFFFFB347u:0xFF78808Fu;
        dl.AddRectFilled(pos,end,fill,2f);
        if(worldMapOverlayMode==WorldMapOverlayMode.Normal)
        {
            // Canon/Dev uses the same bounded geometry-preview cache as Layout. Mark visible map
            // rooms before requesting the texture so the end-of-frame RAM trim does not retire the
            // texture that this canvas just used.
            worldGeometryVisibleThisFrame.Add(room);
            ImageGpu gpu=WorldGetGeometryPreview(room);if(gpu!=null)dl.AddImage(gpu.Binding,pos,end,new Vector2(0,0),new Vector2(1,1),0xBFFFFFFFu);
        }
        dl.AddRect(pos,end,edge,2f,ImDrawFlags.None,selected?2.2f:1f);
        if(worldShowNames&&worldZoom>.28f)
        {
            float fs=Math.Clamp(ImGui.GetFontSize()*Math.Clamp(worldZoom,.55f,1f),8f,ImGui.GetFontSize());
            dl.AddText(ImGui.GetFont(),fs,pos+new Vector2(3,2),0xFFF0F0F0u,room.Name);
        }
        ImGui.SetCursorScreenPos(pos);ImGui.InvisibleButton("##worldmap_simple_room_"+index,size);bool hovered=ImGui.IsItemHovered();
        if(hovered)dl.AddRect(pos,end,0xFFE6E6E6u,2f,ImDrawFlags.None,1.5f);
        if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            bool toggleSelection=ImGui.GetIO().KeyCtrl;
            if(toggleSelection)
            {
                if(!worldMapRoomSelection.Add(index))worldMapRoomSelection.Remove(index);
                worldSelectedRoom=index;worldMapSelectedPaintArea=-1;worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaHasLastPackedPoint=false;worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;
            }
            else
            {
                worldMapRoomSelection.Clear();worldMapRoomSelection.Add(index);
                worldSelectedRoom=index;worldMapSelectedPaintArea=-1;worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaHasLastPackedPoint=false;
                if(worldMapEditorView==WorldMapEditorView.Canon&&KeybindDown(prefs.KeyWorldMapLayerModifier))WorldMapSetRoomLayer(room,(room.MapLayer+1)%3,$"Cycle map layer {room.Name}");
                else{worldDraggingRoom=true;worldDraggingRoomIndex=index;worldDragUndoCaptured=false;if(worldMapEditorView==WorldMapEditorView.Canon)WorldSmartMapBeginManualRoomMove(room);}
            }
        }
        if(worldDraggingRoom&&worldDraggingRoomIndex==index&&ImGui.IsMouseDown(ImGuiMouseButton.Left)&&!(worldMapEditorView==WorldMapEditorView.Canon&&KeybindDown(prefs.KeyWorldMapLayerModifier)))
        {
            Vector2 d=ImGui.GetIO().MouseDelta/Math.Max(.001f,worldZoom);if(d.LengthSquared()>0)
            {
                if(!worldDragUndoCaptured){WorldPushMapUndo($"Move {(worldMapEditorView==WorldMapEditorView.Dev?"Dev":"Canon")} map room {room.Name}",room);worldDragUndoCaptured=true;}
                if(worldMapEditorView==WorldMapEditorView.Dev)
                {
                    Vector2 edit=new Vector2(room.DevMapPos.X,-room.DevMapPos.Y)+d;room.DevMapPos=new Vector2(edit.X,-edit.Y);room.HasDevMapPos=true;worldDirtyMap=true;WorldMapMarkProjectAutosaveEdit();
                }
                else
                {
                    room.MapEditorPos+=d;worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPackedContentDirty();
                }
            }
        }
        if(worldDraggingRoom&&worldDraggingRoomIndex==index&&ImGui.IsMouseReleased(ImGuiMouseButton.Left)){if(worldMapEditorView==WorldMapEditorView.Canon)WorldSmartMapCommitManualRoomMove(room);worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;}
        if(hovered&&ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)&&!string.IsNullOrWhiteSpace(room.RoomTxtPath)&&File.Exists(room.RoomTxtPath))
            RequestUnsavedAction("Open room",()=>{WorldEndRenderedPreviewLevelMode();core.ImGuiOpenPath(room.RoomTxtPath);SetMainEditorTab(MainEditorTab.LevelEditor);});
    }

    private static Vector2 WorldMapExitOutwardVector(WorldRoom room,Vector2 exitTile)
    {
        int w=Math.Max(1,WorldMapRoomWidth(room)),h=Math.Max(1,WorldMapRoomHeight(room));
        float left=exitTile.X,right=w-exitTile.X,top=exitTile.Y,bottom=h-exitTile.Y;
        float m=MathF.Min(MathF.Min(left,right),MathF.Min(top,bottom));
        if(m==left)return new Vector2(-1,0);if(m==top)return new Vector2(0,-1);if(m==right)return new Vector2(1,0);return new Vector2(0,1);
    }

    private static Vector2 WorldMapRoomRect(WorldRoom room)=>new Vector2(Math.Max(1,WorldMapRoomWidth(room)),Math.Max(1,WorldMapRoomHeight(room)));

    private static bool WorldMapRoomsOverlap(WorldRoom a,Vector2 pa,WorldRoom b,Vector2 pb,float margin)
    {
        Vector2 sa=WorldMapRoomRect(a),sb=WorldMapRoomRect(b);
        if(MathF.Abs(pa.X-pb.X)>=(sa.X+sb.X)*.5f+margin)return false;
        if(MathF.Abs(pa.Y-pb.Y)>=(sa.Y+sb.Y)*.5f+margin)return false;
        return true;
    }

    // 2026-11-12: Generate Map — replicate the DevTools placeholder grid: every room that is
    // not on the map yet gets placed left-to-right, wrapping at x=1200, starting at (100,500)
    // with y decreasing by 50 per row (the way the in-game DevTools arranges unmapped rooms).
    // Offscreen den rooms start at (100,650) like the game. Positions only; Save Map persists.
    private static void WorldMapGenerateSelectedRooms()
    {
        if(worldMapRoomSelection.Count==0){worldStatus="Generate Map: select rooms with Ctrl+click first.";return;}
        if(worldRooms==null||worldRooms.Count==0){worldStatus="Generate Map: no rooms loaded.";return;}
        WorldPushMapBulkUndo("Generate unmapped rooms grid");
        float x=100f,y=500f;int placed=0;
        foreach(var room in worldRooms)
        {
            if(room==null||room.HasMapPos)continue;
            string name=room.Name??string.Empty;
            if(name.StartsWith("OFFSCREEN",StringComparison.OrdinalIgnoreCase)){x=100f;y=650f;}
            room.HasMapPos=true;room.MapEditorPos=new Vector2(x,y);room.CanonMapPos=new Vector2(x,-y);room.DevMapPos=new Vector2(x,-y);room.HasDevMapPos=true;
            room.MapRoomWidth=Math.Max(1,WorldMapRoomWidth(room));room.MapRoomHeight=Math.Max(1,WorldMapRoomHeight(room));room.MapLayer=Math.Clamp(worldMapFocusLayer,0,2);room.OriginalMapLayer=room.MapLayer;
            placed++;x+=110f;if(x>1200f){x=100f;y-=50f;}
        }
        if(placed==0){worldStatus="Generate Map: every room is already on the map.";return;}
        worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPackedContentDirty();worldFitPending=true;
        worldStatus=$"Generate Map: placed {placed} unmapped room(s) in the DevTools grid layout. Save Map to persist.";
    }

    private static void WorldMapAddRoomToMap(WorldRoom room)
    {
        if(room==null||room.HasMapPos)return;WorldPushMapUndo("Add "+room.Name+" to map",room);
        Vector2 center=Vector2.Zero;int count=0;foreach(var r in worldRooms)if(r.HasMapPos){center+=r.MapEditorPos;count++;}if(count>0)center/=count;
        room.HasMapPos=true;room.MapEditorPos=center;room.CanonMapPos=new Vector2(center.X,-center.Y);room.DevMapPos=new Vector2(center.X,-center.Y);room.HasDevMapPos=true;
        room.MapLayer=Math.Clamp(worldMapFocusLayer,0,2);room.OriginalMapLayer=room.MapLayer;room.MapRoomWidth=WorldMapRoomWidth(room);room.MapRoomHeight=WorldMapRoomHeight(room);
        worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPackedContentDirty();worldStatus=room.Name+": added to map. Drag it into place, then Save Map.";
    }

    private static void WorldMapRemoveRoomFromMap(WorldRoom room)
    {
        if(room==null||!room.HasMapPos)return;WorldPushMapUndo("Remove "+room.Name+" from map",room);room.HasMapPos=false;worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPackedContentDirty();worldStatus=room.Name+": removed from map only (world room is untouched).";
    }

    private static void WorldMapSetRoomLayer(WorldRoom room,int layer,string label=null)
    {
        if(room==null)return;layer=Math.Clamp(layer,0,2);if(room.MapLayer==layer)return;
        WorldPushMapUndo(label??$"Map layer {room.Name} -> {layer+1}",room);room.MapLayer=layer;worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPackedContentDirty();WorldSmartMapRecordLayerChoice(room);worldStatus=$"{room.Name}: HUD map layer {layer+1}.";
        // Selection/hover belongs to the focused HUD depth only. Moving the selected room to another
        // authored layer must not leave a globally-selected target floating over an inactive depth.
        if(worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count&&ReferenceEquals(worldRooms[worldSelectedRoom],room)&&room.MapLayer!=worldMapFocusLayer)
        {
            worldSelectedRoom=-1;worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;
        }
    }

    private static void WorldMapClampPaintAreaToCanvas(WorldMapPaintArea area)
    {
        // 0.3.520: Rendered-map authoring is an open workspace. Paint areas are intentionally NOT
        // clamped to the current room-derived packed-map bounds. The sidecar keeps their free authoring
        // coordinates, and the packed map grows automatically on the vanilla-safe +X/+Y sides when
        // an area needs more texture space. This helper remains as a no-op so older call sites stay simple.
    }

    private static void WorldMapCopySelection()
    {
        WorldMapClipboardPayload next=null;
        if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)
        {
            var area=worldMapPaintAreas[worldMapSelectedPaintArea];
            if(area!=null)
            {
                WorldMapEnsurePaintAreaBitmap(area);
                var pixels=WorldMapCaptureBitmapPixels(area.Encoded);
                if(pixels!=null)next=new WorldMapClipboardPayload{EditorCenter=area.EditorCenter,Width=area.Width,Height=area.Height,Layer=Math.Clamp(area.Layer,0,2),Pixels=pixels,Label="paint area"};
            }
        }
        else if(worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count)
        {
            var room=worldRooms[worldSelectedRoom];
            if(room!=null&&room.HasMapPos)
            {
                WorldMapEnsureEditableRoomTexture(room);
                if(worldMapRoomTextures.TryGetValue(room.Name,out var tex)&&tex?.Encoded!=null)
                {
                    var pixels=WorldMapCaptureBitmapPixels(tex.Encoded);
                    if(pixels!=null)next=new WorldMapClipboardPayload{EditorCenter=room.MapEditorPos,Width=pixels.Width,Height=pixels.Height,Layer=Math.Clamp(room.MapLayer,0,2),Pixels=pixels,Label=room.Name};
                }
            }
        }
        if(next==null){worldStatus="Map copy: select a room or paint area first.";return;}
        worldMapClipboard=next;
        worldStatus=$"Copied map selection: {next.Label}. Ctrl+V pastes it as a paint area.";
    }

    private static void WorldMapPasteSelection()
    {
        var src=worldMapClipboard;
        if(src?.Pixels==null||src.Pixels.Pixels==null||src.Width<=0||src.Height<=0)
        {
            worldStatus="Map paste: nothing copied yet. Select a room/paint area and press Ctrl+C first.";
            return;
        }
        string newAreaId=Guid.NewGuid().ToString("N");
        WorldPushPaintAreaUndo("Paste map selection",newAreaId,false,true);
        int w=Math.Max(2,src.Width),h=Math.Max(2,src.Height);
        var area=new WorldMapPaintArea
        {
            Id=newAreaId,
            EditorCenter=src.EditorCenter+new Vector2(18f,18f),
            Width=w,Height=h,Layer=Math.Clamp(src.Layer,0,2),
            Encoded=WorldMapCreateBlankPaintAreaBitmap(w,h)
        };
        if(src.Pixels.Width==w&&src.Pixels.Height==h)WorldMapWriteBitmapPixels(area.Encoded,src.Pixels);
        worldMapPaintAreas.Add(area);
        worldMapSelectedPaintArea=worldMapPaintAreas.Count-1;worldSelectedRoom=-1;worldMapFocusLayer=area.Layer;
        worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaHasLastPackedPoint=false;worldMapPaintAreaDragUndoCaptured=false;
        worldDirtyMap=true;worldDirtyMapImage=true;worldMapPaintAreasAutosaveDirty=true;worldMapRenderedDirtyPaintAreaPixels.Add(area.Id);WorldMapMarkPackedContentDirty();
        worldStatus=$"Pasted {src.Label} as paint area.";
    }

    private static void WorldMapAddPaintArea()
    {
        string newAreaId=Guid.NewGuid().ToString("N");
        WorldPushPaintAreaUndo("Add map paint area",newAreaId,false,false);
        Vector2 center=Vector2.Zero;int count=0;
        if(worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count&&worldRooms[worldSelectedRoom].HasMapPos)
            center=worldRooms[worldSelectedRoom].MapEditorPos;
        else
        {
            foreach(var room in worldRooms)if(room.HasMapPos){center+=room.MapEditorPos;count++;}
            if(count>0)center/=count;
        }
        var area=new WorldMapPaintArea{Id=newAreaId,EditorCenter=center,Width=32,Height=20,Layer=Math.Clamp(worldMapFocusLayer,0,2),Encoded=WorldMapCreateBlankPaintAreaBitmap(32,20)};
        worldMapPaintAreas.Add(area);worldMapSelectedPaintArea=worldMapPaintAreas.Count-1;worldSelectedRoom=-1;WorldMapClampPaintAreaToCanvas(area);
        worldDirtyMap=true;worldDirtyMapImage=true;worldMapPaintAreasAutosaveDirty=true;WorldMapMarkPackedContentDirty();worldStatus="Paint area added. Drag it or use the four corner gizmos to resize it.";
    }

    private static void WorldMapDeleteSelectedPaintArea()
    {
        if(worldMapSelectedPaintArea<0||worldMapSelectedPaintArea>=worldMapPaintAreas.Count)return;
        var area=worldMapPaintAreas[worldMapSelectedPaintArea];WorldPushPaintAreaUndo("Delete map paint area",area);
        worldMapPaintAreas.RemoveAt(worldMapSelectedPaintArea);try{area?.Dispose();}catch{}
        worldMapSelectedPaintArea=-1;worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaDragUndoCaptured=false;
        worldDirtyMap=true;worldDirtyMapImage=true;worldMapPaintAreasAutosaveDirty=true;WorldMapMarkPackedContentDirty();worldStatus="Paint area removed.";
    }

    private static void WorldMapResizePaintAreaTexture(WorldMapPaintArea area,int newWidth,int newHeight,int movedLeft,int movedTop)
    {
        if(area==null)return;newWidth=Math.Max(2,newWidth);newHeight=Math.Max(2,newHeight);WorldMapEnsurePaintAreaBitmap(area);
        Bitmap old=area.Encoded;var next=WorldMapCreateBlankPaintAreaBitmap(newWidth,newHeight);
        if(old!=null)
        {
            using(Graphics g=Graphics.FromImage(next))
            {
                g.CompositingMode=CompositingMode.SourceCopy;g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
                g.DrawImageUnscaled(old,-movedLeft,-movedTop);
            }
            try{old.Dispose();}catch{}
        }
        area.Encoded=next;area.Width=newWidth;area.Height=newHeight;
    }

    private static bool WorldMapPackedPixelCoveredByRoom(int packedX,int packedY,int layer)
    {
        if(worldMapPreviewLayout==null)return false;layer=Math.Clamp(layer,0,2);
        foreach(var room in worldRooms)
        {
            if(!WorldMapRoomRenderedInHud(room)||Math.Clamp(room.MapLayer,0,2)!=layer)continue;
            Rectangle rr=WorldMapRoomCurrentPackedRect(room,worldMapPreviewLayout);
            if(packedX>=rr.Left&&packedY>=rr.Top&&packedX<rr.Right&&packedY<rr.Bottom)return true;
        }
        return false;
    }

    private static int WorldMapPaintAreaTransformArgb(int currentArgb,WorldMapBrushMaterial material)
    {
        int a=(currentArgb>>24)&255,r=(currentArgb>>16)&255,g=(currentArgb>>8)&255,b=currentArgb&255;if(a==0)a=255;
        bool sentinel=r==0&&g==255&&b==0;
        if(!sentinel)return WorldMapBrushTransformArgb(currentArgb,material);
        return material switch
        {
            WorldMapBrushMaterial.Solid => (a<<24),
            WorldMapBrushMaterial.Floor => (a<<24)|(153<<16),
            WorldMapBrushMaterial.Water => (a<<24)|(255<<16)|255,
            WorldMapBrushMaterial.Dry => currentArgb,
            _ => (a<<24)|(255<<16),
        };
    }

    private static bool WorldMapApplyBrushToSelectedPaintArea(Vector2 packedPoint)
    {
        if(worldMapPreviewLayout==null||worldMapSelectedPaintArea<0||worldMapSelectedPaintArea>=worldMapPaintAreas.Count)return false;
        var area=worldMapPaintAreas[worldMapSelectedPaintArea];if(area==null||Math.Clamp(area.Layer,0,2)!=Math.Clamp(worldMapFocusLayer,0,2))return false;
        WorldMapEnsurePaintAreaBitmap(area);Rectangle rect=WorldMapPaintAreaPackedRect(area,worldMapPreviewLayout);int radius=Math.Max(1,worldMapBrushSize);
        int minX=Math.Max(rect.Left,(int)MathF.Floor(packedPoint.X-radius)),minY=Math.Max(rect.Top,(int)MathF.Floor(packedPoint.Y-radius));
        int maxX=Math.Min(rect.Right-1,(int)MathF.Ceiling(packedPoint.X+radius)),maxY=Math.Min(rect.Bottom-1,(int)MathF.Ceiling(packedPoint.Y+radius));
        if(minX>maxX||minY>maxY)return false;
        Rectangle localRect=new(minX-rect.X,minY-rect.Y,maxX-minX+1,maxY-minY+1);bool changed=false;bool[] blocked=new bool[localRect.Width*localRect.Height];
        Rectangle packedBrushRect=new(rect.X+localRect.X,rect.Y+localRect.Y,localRect.Width,localRect.Height);
        foreach(var room in worldRooms)
        {
            if(!WorldMapRoomRenderedInHud(room)||Math.Clamp(room.MapLayer,0,2)!=Math.Clamp(area.Layer,0,2))continue;Rectangle rr=Rectangle.Intersect(packedBrushRect,WorldMapRoomCurrentPackedRect(room,worldMapPreviewLayout));if(rr.Width<=0||rr.Height<=0)continue;
            for(int by=rr.Top;by<rr.Bottom;by++)for(int bx=rr.Left;bx<rr.Right;bx++)blocked[(by-packedBrushRect.Y)*localRect.Width+(bx-packedBrushRect.X)]=true;
        }
        BitmapData data=area.Encoded.LockBits(localRect,ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
        try
        {
            int[] row=new int[localRect.Width];
            for(int ly=0;ly<localRect.Height;ly++)
            {
                IntPtr rowPtr=IntPtr.Add(data.Scan0,ly*data.Stride);Marshal.Copy(rowPtr,row,0,row.Length);bool rowChanged=false;int py=rect.Y+localRect.Y+ly;
                for(int lx=0;lx<localRect.Width;lx++)
                {
                    int px=rect.X+localRect.X+lx;if(blocked[ly*localRect.Width+lx])continue;
                    float dx=px-packedPoint.X,dy=py-packedPoint.Y;bool inside=worldMapBrushShape==WorldMapBrushShape.Square?MathF.Abs(dx)<=radius&&MathF.Abs(dy)<=radius:dx*dx+dy*dy<=radius*radius;
                    if(!inside)continue;int next=WorldMapPaintAreaTransformArgb(row[lx],worldMapBrushMaterial);if(next==row[lx])continue;row[lx]=next;rowChanged=true;changed=true;
                }
                if(rowChanged)Marshal.Copy(row,0,rowPtr,row.Length);
            }
        }
        finally{area.Encoded.UnlockBits(data);}
        if(changed){worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPaintAreaPixelsDirty(area);}
        return changed;
    }

    private static bool WorldMapApplyBucketToSelectedPaintArea(Vector2 packedPoint,out int filledPixels)
    {
        filledPixels=0;if(worldMapPreviewLayout==null||worldMapSelectedPaintArea<0||worldMapSelectedPaintArea>=worldMapPaintAreas.Count)return false;
        var area=worldMapPaintAreas[worldMapSelectedPaintArea];if(area==null||Math.Clamp(area.Layer,0,2)!=Math.Clamp(worldMapFocusLayer,0,2))return false;
        WorldMapEnsurePaintAreaBitmap(area);Rectangle rect=WorldMapPaintAreaPackedRect(area,worldMapPreviewLayout);int px=(int)MathF.Round(packedPoint.X),py=(int)MathF.Round(packedPoint.Y);
        if(px<rect.Left||py<rect.Top||px>=rect.Right||py>=rect.Bottom||WorldMapPackedPixelCoveredByRoom(px,py,area.Layer))return false;
        int seedX=px-rect.X,seedY=py-rect.Y,w=area.Encoded.Width,h=area.Encoded.Height;int[] pixels=new int[w*h];bool changed=false;
        BitmapData data=area.Encoded.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
        try
        {
            if(data.Stride==w*4)Marshal.Copy(data.Scan0,pixels,0,pixels.Length);else for(int y=0;y<h;y++)Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),pixels,y*w,w);
            int seed=seedY*w+seedX,current=pixels[seed],next=WorldMapPaintAreaTransformArgb(current,worldMapBrushMaterial);if(next==current)return false;
            // Precompute room coverage once. Flood fill can touch thousands of texels; checking every
            // neighbor against every room would make large regions unnecessarily expensive.
            bool[] blocked=new bool[pixels.Length];
            foreach(var room in worldRooms)
            {
                if(!WorldMapRoomRenderedInHud(room)||Math.Clamp(room.MapLayer,0,2)!=Math.Clamp(area.Layer,0,2))continue;Rectangle rr=Rectangle.Intersect(rect,WorldMapRoomCurrentPackedRect(room,worldMapPreviewLayout));if(rr.Width<=0||rr.Height<=0)continue;
                for(int by=rr.Top;by<rr.Bottom;by++)for(int bx=rr.Left;bx<rr.Right;bx++)blocked[(by-rect.Y)*w+(bx-rect.X)]=true;
            }
            int[] queue=new int[pixels.Length];int head=0,tail=0,count=1;pixels[seed]=next;queue[tail++]=seed;
            bool CanFill(int x,int y,int idx)=>x>=0&&y>=0&&x<w&&y<h&&pixels[idx]==current&&!blocked[idx];
            while(head<tail)
            {
                int idx=queue[head++],x=idx%w,y=idx/w;
                if(x>0&&CanFill(x-1,y,idx-1)){pixels[idx-1]=next;queue[tail++]=idx-1;count++;}
                if(x+1<w&&CanFill(x+1,y,idx+1)){pixels[idx+1]=next;queue[tail++]=idx+1;count++;}
                if(y>0&&CanFill(x,y-1,idx-w)){pixels[idx-w]=next;queue[tail++]=idx-w;count++;}
                if(y+1<h&&CanFill(x,y+1,idx+w)){pixels[idx+w]=next;queue[tail++]=idx+w;count++;}
            }
            filledPixels=count;if(data.Stride==w*4)Marshal.Copy(pixels,0,data.Scan0,pixels.Length);else for(int y=0;y<h;y++)Marshal.Copy(pixels,y*w,IntPtr.Add(data.Scan0,y*data.Stride),w);changed=true;
        }
        finally{area.Encoded.UnlockBits(data);}
        if(changed){worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPaintAreaPixelsDirty(area);}
        return changed;
    }

    private static void WorldMapDrawPaintAreaTargets(ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        if(!worldMapRenderedPreview||worldMapPreviewLayout==null)return;worldMapPaintAreaInteractionConsumedThisFrame=false;
        int layer=Math.Clamp(worldMapFocusLayer,0,2);Vector2 ioMouse=ImGui.GetIO().MousePos;
        for(int i=0;i<worldMapPaintAreas.Count;i++)
        {
            var area=worldMapPaintAreas[i];if(area==null||Math.Clamp(area.Layer,0,2)!=layer)continue;Rectangle pr=WorldMapPaintAreaPackedRect(area,worldMapPreviewLayout);
            Vector2[] c={WorldMapPackedPointToCanvas(new Vector2(pr.Left,pr.Top),layer,canvasMin,canvasMax),WorldMapPackedPointToCanvas(new Vector2(pr.Right,pr.Top),layer,canvasMin,canvasMax),WorldMapPackedPointToCanvas(new Vector2(pr.Right,pr.Bottom),layer,canvasMin,canvasMax),WorldMapPackedPointToCanvas(new Vector2(pr.Left,pr.Bottom),layer,canvasMin,canvasMax)};
            bool selected=i==worldMapSelectedPaintArea;uint edge=selected?0xFF80D8FFu:0x8878A8C0u;dl.AddQuad(c[0],c[1],c[2],c[3],edge,selected?2f:1f);
            Vector2 bmin=c[0],bmax=c[0];for(int k=1;k<4;k++){bmin=Vector2.Min(bmin,c[k]);bmax=Vector2.Max(bmax,c[k]);}
            bool bodyInteractive=!worldMapBrushMode||!selected;
            if(bodyInteractive&&bmax.X-bmin.X>2&&bmax.Y-bmin.Y>2)
            {
                ImGui.SetCursorScreenPos(bmin);ImGui.InvisibleButton("##world_map_paint_area_body_"+i,bmax-bmin);bool hovered=ImGui.IsItemHovered();
                if(hovered&&!selected)dl.AddQuad(c[0],c[1],c[2],c[3],0xCCB8E8FFu,1.4f);
                if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    worldMapSelectedPaintArea=i;worldSelectedRoom=-1;worldMapFocusLayer=Math.Clamp(area.Layer,0,2);worldMapPaintAreaInteractionConsumedThisFrame=true;
                    if(!worldMapBrushMode&&WorldMapTryGetPackedPointFromCanvas(ioMouse,canvasMin,canvasMax,area.Layer,out var start)){worldMapPaintAreaActiveHandle=-2;worldMapPaintAreaLastPackedPoint=start;worldMapPaintAreaHasLastPackedPoint=true;worldMapPaintAreaDragUndoCaptured=false;}
                }
            }
            if(selected)
            {
                for(int h=0;h<4;h++)
                {
                    Vector2 hp=c[h];dl.AddRectFilled(hp-new Vector2(4,4),hp+new Vector2(4,4),0xFFB8F0FFu,1f);ImGui.SetCursorScreenPos(hp-new Vector2(7,7));ImGui.InvisibleButton($"##world_map_paint_area_handle_{i}_{h}",new Vector2(14,14));
                    if(ImGui.IsItemHovered())dl.AddRect(hp-new Vector2(6,6),hp+new Vector2(6,6),0xFFFFFFFFu,1f,ImDrawFlags.None,1.5f);
                    if(ImGui.IsItemHovered()&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&WorldMapTryGetPackedPointFromCanvas(ioMouse,canvasMin,canvasMax,area.Layer,out var start))
                    {worldMapPaintAreaActiveHandle=h;worldMapPaintAreaLastPackedPoint=start;worldMapPaintAreaHasLastPackedPoint=true;worldMapPaintAreaDragUndoCaptured=false;worldMapPaintAreaInteractionConsumedThisFrame=true;}
                }
            }
        }
        if(worldMapSelectedPaintArea<0||worldMapSelectedPaintArea>=worldMapPaintAreas.Count)return;var selectedArea=worldMapPaintAreas[worldMapSelectedPaintArea];
        if(worldMapPaintAreaActiveHandle!=-1&&ImGui.IsMouseDown(ImGuiMouseButton.Left)&&WorldMapTryGetPackedPointFromCanvas(ioMouse,canvasMin,canvasMax,selectedArea.Layer,out var current)&&worldMapPaintAreaHasLastPackedPoint)
        {
            Vector2 delta=current-worldMapPaintAreaLastPackedPoint;int dx=(int)MathF.Round(delta.X),dy=(int)MathF.Round(delta.Y);
            if(dx!=0||dy!=0)
            {
                if(!worldMapPaintAreaDragUndoCaptured){bool resize=worldMapPaintAreaActiveHandle!=-2;WorldPushPaintAreaUndo(resize?"Resize map paint area":"Move map paint area",selectedArea,resize);worldMapPaintAreaDragUndoCaptured=true;}
                if(worldMapPaintAreaActiveHandle==-2)selectedArea.EditorCenter+=new Vector2(dx*3f,dy*3f);
                else
                {
                    int oldW=selectedArea.Width,oldH=selectedArea.Height,left=0,top=0,right=oldW,bottom=oldH;int handle=worldMapPaintAreaActiveHandle;
                    if(handle is 0 or 3)left+=dx;else right+=dx;if(handle is 0 or 1)top+=dy;else bottom+=dy;
                    if(right-left<2){if(handle is 0 or 3)left=right-2;else right=left+2;}if(bottom-top<2){if(handle is 0 or 1)top=bottom-2;else bottom=top+2;}
                    int newW=right-left,newH=bottom-top;selectedArea.EditorCenter+=new Vector2((left+right-oldW)*1.5f,(top+bottom-oldH)*1.5f);WorldMapResizePaintAreaTexture(selectedArea,newW,newH,left,top);
                }
                WorldMapClampPaintAreaToCanvas(selectedArea);worldMapPaintAreaLastPackedPoint=current;worldDirtyMap=true;worldDirtyMapImage=true;worldMapPaintAreasAutosaveDirty=true;WorldMapMarkPackedContentDirty();worldMapPaintAreaInteractionConsumedThisFrame=true;
            }
        }
        if(worldMapPaintAreaActiveHandle!=-1&&ImGui.IsMouseReleased(ImGuiMouseButton.Left)){worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaHasLastPackedPoint=false;worldMapPaintAreaDragUndoCaptured=false;worldMapRenderedDisplayDirty=true;}
    }

    private static void WorldMapDrawRoomEditTarget(int index,WorldRoom room,ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        if(!WorldMapRoomRenderedInHud(room)||worldMapPreviewLayout==null)return;
        int roomLayer=Math.Clamp(room.MapLayer,0,2);if(roomLayer!=worldMapFocusLayer||!worldMapVisibleLayers[roomLayer])return;
        int rw=WorldMapRoomWidth(room),rh=WorldMapRoomHeight(room);Vector2[] c={WorldMapConnectionToScreenExact(room,new Vector2(0,0),worldMapPreviewLayout,canvasMin,canvasMax),WorldMapConnectionToScreenExact(room,new Vector2(rw,0),worldMapPreviewLayout,canvasMin,canvasMax),WorldMapConnectionToScreenExact(room,new Vector2(rw,rh),worldMapPreviewLayout,canvasMin,canvasMax),WorldMapConnectionToScreenExact(room,new Vector2(0,rh),worldMapPreviewLayout,canvasMin,canvasMax)};
        Vector2 pos=c[0],end=c[0];for(int k=1;k<4;k++){pos=Vector2.Min(pos,c[k]);end=Vector2.Max(end,c[k]);}Vector2 size=end-pos;if(size.X<2||size.Y<2)return;
        if(end.X<canvasMin.X||end.Y<canvasMin.Y||pos.X>canvasMax.X||pos.Y>canvasMax.Y)return;
        ImGui.SetCursorScreenPos(pos);ImGui.InvisibleButton("##worldmap_room_hit_"+index,size);bool hovered=ImGui.IsItemHovered();bool selected=index==worldSelectedRoom||worldMapRoomSelection.Contains(index);
        if(hovered||selected){uint edge=worldMapRoomSelection.Contains(index)?0xFFFFB347u:(hovered?0xFFE6E6E6u:0xFF9DA4FFu);dl.AddQuad(c[0],c[1],c[2],c[3],edge,hovered?1.5f:1f);}
        if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            bool toggleSelection=ImGui.GetIO().KeyCtrl;
            if(toggleSelection)
            {
                if(!worldMapRoomSelection.Add(index))worldMapRoomSelection.Remove(index);
                worldSelectedRoom=index;worldMapSelectedPaintArea=-1;worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaHasLastPackedPoint=false;worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;
            }
            else
            {
                worldMapRoomSelection.Clear();worldMapRoomSelection.Add(index);
                worldSelectedRoom=index;worldMapSelectedPaintArea=-1;worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaHasLastPackedPoint=false;
                if(KeybindDown(prefs.KeyWorldMapLayerModifier))WorldMapSetRoomLayer(room,(room.MapLayer+1)%3,$"Cycle HUD map layer {room.Name}");
                else
                {
                    worldDraggingRoom=true;worldDraggingRoomIndex=index;worldDragUndoCaptured=false;WorldSmartMapBeginManualRoomMove(room);worldMapRenderedRoomDragHasLastPackedPoint=WorldMapTryGetPackedPointFromCanvas(ImGui.GetIO().MousePos,canvasMin,canvasMax,roomLayer,out worldMapRenderedRoomDragLastPackedPoint);
                }
            }
        }
        if(worldDraggingRoom&&worldDraggingRoomIndex==index&&ImGui.IsMouseDown(ImGuiMouseButton.Left)&&!KeybindDown(prefs.KeyWorldMapLayerModifier))
        {
            if(WorldMapTryGetPackedPointFromCanvas(ImGui.GetIO().MousePos,canvasMin,canvasMax,roomLayer,out var currentPacked))
            {
                if(worldMapRenderedRoomDragHasLastPackedPoint)
                {
                    Vector2 delta=currentPacked-worldMapRenderedRoomDragLastPackedPoint;
                    if(delta.LengthSquared()>.0001f)
                    {
                        if(!worldDragUndoCaptured){WorldPushMapUndo($"Move HUD map room {room.Name}",room);worldDragUndoCaptured=true;}
                        // Move editor-space room data live, but keep the packed/rendered PNG frozen
                        // until mouse release so changing packed bounds cannot flicker during drag.
                        room.MapEditorPos+=delta*3f;worldDirtyMap=true;worldDirtyMapImage=true;
                    }
                }
                worldMapRenderedRoomDragLastPackedPoint=currentPacked;worldMapRenderedRoomDragHasLastPackedPoint=true;
            }
        }
        if(worldDraggingRoom&&worldDraggingRoomIndex==index&&ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            WorldSmartMapCommitManualRoomMove(room);worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;worldMapRenderedRoomDragHasLastPackedPoint=false;
            WorldMapMarkPackedContentDirty();
        }
        if(hovered&&ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)&&!string.IsNullOrWhiteSpace(room.RoomTxtPath)&&File.Exists(room.RoomTxtPath))RequestUnsavedAction("Open room",()=>{WorldEndRenderedPreviewLevelMode();core.ImGuiOpenPath(room.RoomTxtPath);SetMainEditorTab(MainEditorTab.LevelEditor);});
    }

    private static void WorldMapFit(Vector2 canvasSize)
    {
        WorldMapEnsureInitialized();
        if(worldMapRenderedPreview)
        {
            // The canvas itself is the virtual Rain World screen. Fit means a 1:1 HUD projection;
            // subsequent wheel/middle-drag are only an editor inspection transform around that result.
            worldZoom=1f;worldPan=Vector2.Zero;return;
        }
        var rooms=worldRooms.Where(r=>WorldMapRoomAuthoredInSelectedMap(r)&&worldMapVisibleLayers[Math.Clamp(r.MapLayer,0,2)]).ToList();if(rooms.Count==0)return;
        Vector2 min=new(float.MaxValue,float.MaxValue),max=new(float.MinValue,float.MinValue);
        foreach(var room in rooms){Vector2 p=WorldMapSimpleRoomTopLeft(room),sz=WorldMapSimpleRoomSize(room);min=Vector2.Min(min,p);max=Vector2.Max(max,p+sz);}
        Vector2 span=Vector2.Max(new Vector2(1,1),max-min);worldZoom=Math.Clamp(Math.Min((canvasSize.X-80)/span.X,(canvasSize.Y-80)/span.Y),.12f,3.5f);
        Vector2 centerLogical=(min+max)*.5f;worldPan=canvasSize*.5f-centerLogical*worldZoom;
    }

    private static float WorldMapZoomLimit(Vector2 canvasSize)
    {
        // Keep the same practical inspection range no matter how enormous the complete region is.
        // A fixed 9.6x ceiling becomes effectively "far away" when a huge packed map is first
        // compressed into one canvas. Scale the ceiling by that complete-map compression ratio.
        float baseLimit=9.6f;
        float cw=Math.Max(1f,canvasSize.X),ch=Math.Max(1f,canvasSize.Y);
        try
        {
            // Never build/refresh the packed-map cache from the mouse-wheel hot path. Use only a
            // layout that is already resident; the renderer will establish it when content actually
            // needs rendering. This keeps every wheel tick allocation/I/O free.
            WorldMapPackedLayout residentLayout=worldMapRenderedPackedLayout??worldMapPreviewLayout;
            if(worldMapRenderedPreview&&residentLayout!=null)
            {
                Vector2 virtualSize=WorldMapComputeRenderedVirtualScreen(residentLayout,new Vector2(cw,ch));
                float compression=Math.Max(virtualSize.X/cw,virtualSize.Y/ch);
                return Math.Clamp(baseLimit*Math.Max(1f,compression),baseLimit,128f);
            }

            var rooms=worldRooms.Where(r=>WorldMapRoomAuthoredInSelectedMap(r)&&worldMapVisibleLayers[Math.Clamp(r.MapLayer,0,2)]).ToList();
            if(rooms.Count>0)
            {
                Vector2 min=new(float.MaxValue,float.MaxValue),max=new(float.MinValue,float.MinValue);
                foreach(var room in rooms){Vector2 rp=WorldMapSimpleRoomTopLeft(room),rs=WorldMapSimpleRoomSize(room);min=Vector2.Min(min,rp);max=Vector2.Max(max,rp+rs);}
                Vector2 span=Vector2.Max(Vector2.One,max-min);
                float compression=Math.Max(span.X/cw,span.Y/ch);
                return Math.Clamp(baseLimit*Math.Max(1f,compression),baseLimit,128f);
            }
        }
        catch{}
        return baseLimit;
    }

    private static void WorldMapDrawCanvas(ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        WorldMapEnsureInitialized();
        Vector2 liveCanvasSize=canvasMax-canvasMin;
        if(liveCanvasSize.X>=2f&&liveCanvasSize.Y>=2f)
        {
            worldMapLastCanvasMin=canvasMin;
            worldMapLastCanvasMax=canvasMax;
            worldMapLastCanvasValid=true;
        }
        // Undo/redo is now a normal dirty-rectangle content refresh. Room roster/layout changes still
        // promote themselves to a full render inside WorldMapEnsureRenderedPackedCache when required.
        if(worldMapRenderedUndoRefreshPending)
        {
            // Rendered undo/redo owns its resident cache. Do not invalidate Canon/Dev/Geometry here:
            // doing that made the UI appear to fall back to Geometry and forced an unrelated rebuild.
            worldMapRenderedDisplayDirty=true;
            worldMapRenderedUndoRefreshPending=false;
        }
        if(!worldMapRenderedPreview&&worldMapRenderedDisplayDirty&&worldMapRenderedDisplay!=null)WorldMapReleaseRenderedDisplayNow();
        if(worldMapRenderedPreview)
        {
            WorldMapEnsureRenderedDisplay(canvasMax-canvasMin);if(worldMapPreviewLayout==null||worldMapRenderedDisplay==null)return;
            WorldMapDrawHudLayers(dl,canvasMin,canvasMax);WorldMapDrawConnections(dl,canvasMin,canvasMax);
            WorldMapDrawPaintAreaTargets(dl,canvasMin,canvasMax);
            if(!worldMapBrushMode)for(int i=0;i<worldRooms.Count;i++)WorldMapDrawRoomEditTarget(i,worldRooms[i],dl,canvasMin,canvasMax);
            WorldMapHandleBrushInteraction(dl,canvasMin,canvasMax);
            return;
        }
        for(int i=0;i<worldRooms.Count;i++)WorldMapDrawSimpleRoomTarget(i,worldRooms[i],dl,canvasMin,canvasMax);
        // Draw connectors last in Canon/Dev so their endpoints remain visible on the actual entrance tiles.
        WorldMapDrawSimpleConnections(dl,canvasMin,canvasMax);
    }

    private static int WorldMapBrushTransformArgb(int currentArgb,WorldMapBrushMaterial material)
    {
        int a=(currentArgb>>24)&255,r=(currentArgb>>16)&255,g=(currentArgb>>8)&255,b=currentArgb&255;
        if(a==0)a=255;
        // Pure green is MapRenderOutput's sentinel background and is never an editable room material.
        if(r==0&&g==255&&b==0)return currentArgb;
        return material switch
        {
            // Solid owns the pixel completely; submerged solid stays black in MapRenderOutput.
            WorldMapBrushMaterial.Solid => (a<<24),
            // Floor/beam is an orthogonal red classification. Preserve water underneath it.
            WorldMapBrushMaterial.Floor => (a<<24)|(153<<16)|(b>0?255:0),
            // Water is not a replacement material in vanilla. It only sets the blue channel on
            // traversable/floor pixels, preserving Air/Floor and never painting over Solid.
            WorldMapBrushMaterial.Water => r==0?currentArgb:((a<<24)|(r<<16)|255),
            // Dry removes only the water channel and leaves Air/Floor/Solid classification intact.
            WorldMapBrushMaterial.Dry => (a<<24)|(r<<16),
            // Air replaces the red classification but preserves whether this pixel is submerged.
            _ => (a<<24)|(255<<16)|(b>0?255:0),
        };
    }

    private static string WorldMapBrushMaterialDescription(WorldMapBrushMaterial material)
        => material switch
        {
            WorldMapBrushMaterial.Solid => "Solid (black; removes water on that texel)",
            WorldMapBrushMaterial.Floor => "Floor / beam (red 0.6; preserves water underneath)",
            WorldMapBrushMaterial.Water => "Water (adds only the blue channel; never replaces Solid/Floor/Air)",
            WorldMapBrushMaterial.Dry => "Dry (removes only water; preserves Solid/Floor/Air)",
            _ => "Air (red 1.0; preserves water underneath if present)",
        };

    private static bool WorldMapTryGetPackedPointFromCanvas(Vector2 mouse,Vector2 canvasMin,Vector2 canvasMax,int layer,out Vector2 packedPoint)
    {
        packedPoint=Vector2.Zero;
        if(!worldMapRenderedPreview||worldMapPreviewLayout==null)return false;
        Vector2 size=canvasMax-canvasMin;
        if(size.X<2f||size.Y<2f)return false;
        // Undo the same display-only bias before converting mouse coordinates back to packed texels.
        Vector2 local=mouse-canvasMin-WorldMapRenderedViewPixelBias;
        if(local.X<0||local.Y<0||local.X>size.X||local.Y>size.Y)return false;

        Vector2 center=size*.5f;
        Vector2 baseLocal=center+(local-center-worldPan)/MathF.Max(.001f,worldZoom);
        float qX=baseLocal.X/MathF.Max(1f,size.X);
        float qTop=baseLocal.Y/MathF.Max(1f,size.Y);

        // qX/qTop may intentionally fall outside 0..1 after the user pans beyond the packed texture.
        // Keep those coordinates instead of rejecting them: paint areas live in a free authoring plane,
        // not inside a hard image rectangle.
        float uvX=qX,uvY=1f-qTop;
        int mapW=Math.Max(1,worldMapPreviewLayout.Width),mapH=Math.Max(1,worldMapPreviewLayout.LayerHeight);

        float h=layer*.5f;
        float clrY=(2-Math.Clamp(layer,0,2))/3f+worldMapFocusLayer/6f;
        float depthScale=3.25f+(4.75f-3.25f)*clrY;
        int virtualW=Math.Max(1,worldMapRenderedVirtualW>0?worldMapRenderedVirtualW:(int)MathF.Round(size.X));
        int virtualH=Math.Max(1,worldMapRenderedVirtualH>0?worldMapRenderedVirtualH:(int)MathF.Round(size.Y));
        Vector2 displace=WorldMapShaderDisplacement(uvX,uvY,mapW,mapH,worldMapAerialLayers[Math.Clamp(layer,0,2)]);
        float grabX=.5f+(uvX-.5f)*(virtualW/(float)mapW)/depthScale-displace.X;
        float grabY=.5f/3f+(2f*h)/3f+((uvY-.5f)*(virtualH/(float)mapH)/depthScale)/3f-displace.Y;
        // Do not clamp to the packed texture here. The shader itself still samples the real map with
        // normal texture bounds, but editor gizmos/paint areas need coordinates beyond those bounds.
        packedPoint.X=grabX*worldMapPreviewLayout.Width-.5f;
        packedPoint.Y=(1f-grabY)*worldMapPreviewLayout.Height-.5f;
        return true;
    }

    private static Vector2 WorldMapPackedPointToCanvasForView(Vector2 packedPoint,int layer,Vector2 canvasMin,Vector2 canvasMax,float viewZoom,Vector2 viewPan)
    {
        if(worldMapPreviewLayout==null)return canvasMin;
        float sliceTop=worldMapPreviewLayout.Height-(layer+1)*worldMapPreviewLayout.LayerHeight;
        Vector2 slicePoint=new(packedPoint.X,packedPoint.Y-sliceTop);
        return WorldMapSliceToScreenForView(slicePoint,layer,worldMapPreviewLayout,canvasMin,canvasMax,viewZoom,viewPan);
    }

    private static Vector2 WorldMapPackedPointToCanvas(Vector2 packedPoint,int layer,Vector2 canvasMin,Vector2 canvasMax)
        =>WorldMapPackedPointToCanvasForView(packedPoint,layer,canvasMin,canvasMax,worldZoom,worldPan);

    private static void WorldMapEnsureEditableRoomTexture(WorldRoom room)
    {
        if(room==null)return;
        if(!worldMapRoomTextures.TryGetValue(room.Name,out var tex)||tex?.Encoded==null)
            worldMapRoomTextures[room.Name]=tex=new WorldMapRoomTexture{Encoded=WorldMapBuildFallbackEncodedRoom(room),FromOriginalPng=false};
        if(tex.Encoded==null)
            tex.Encoded=WorldMapBuildFallbackEncodedRoom(room);
    }

    private static bool WorldMapTryFindTopBrushRoom(Vector2 packedPoint,out WorldRoom room,out Rectangle roomRect,out int localX,out int localY)
    {
        room=null;roomRect=Rectangle.Empty;localX=localY=0;
        if(worldMapPreviewLayout==null)return false;
        int layer=Math.Clamp(worldMapFocusLayer,0,2);
        int px=(int)MathF.Round(packedPoint.X),py=(int)MathF.Round(packedPoint.Y);
        // WorldMapBuildPackedBitmapCurrent composites rooms in list order, so the last matching room
        // is the visible/topmost room at an overlap and is the one a paint bucket should target.
        for(int i=worldRooms.Count-1;i>=0;i--)
        {
            var candidate=worldRooms[i];if(candidate==null||!candidate.HasMapPos||Math.Clamp(candidate.MapLayer,0,2)!=layer)continue;
            Rectangle r=WorldMapRoomCurrentPackedRect(candidate,worldMapPreviewLayout);
            if(px<r.Left||py<r.Top||px>=r.Right||py>=r.Bottom)continue;
            int lx=px-r.X,ly=py-r.Y;
            WorldMapEnsureEditableRoomTexture(candidate);
            if(!worldMapRoomTextures.TryGetValue(candidate.Name,out var tex)||tex?.Encoded==null||lx<0||ly<0||lx>=tex.Encoded.Width||ly>=tex.Encoded.Height)continue;
            room=candidate;roomRect=r;localX=lx;localY=ly;return true;
        }
        return false;
    }

    private static void WorldMapCaptureBrushStrokeRoomBaseline(WorldRoom room)
    {
        if(room==null||worldMapBrushStrokeUndoSnapshot==null||worldMapSelectedPaintArea>=0)return;
        if(worldMapBrushStrokeBeforePixels.ContainsKey(room.Name))return;
        WorldMapEnsureEditableRoomTexture(room);
        if(!worldMapRoomTextures.TryGetValue(room.Name,out var tex)||tex?.Encoded==null)return;
        WorldMapUndoPixels snap=WorldMapCaptureBitmapPixels(tex.Encoded);
        if(snap!=null)worldMapBrushStrokeBeforePixels[room.Name]=snap;
    }

    private static void WorldMapCommitBrushDeltaUndo()
    {
        if(worldMapBrushStrokeUndoSnapshot!=null&&worldMapBrushStrokeBeforePixels.Count>0)
        {
            worldMapBrushStrokeUndoSnapshot.MapBrushCaptured=true;
            worldMapBrushStrokeUndoSnapshot.MapBrushDelta=true;
            foreach(var kv in worldMapBrushStrokeBeforePixels)worldMapBrushStrokeUndoSnapshot.MapBrushPixels[kv.Key]=kv.Value;
            WorldAddUndoEntry(new WorldUndoEntry{Label=string.IsNullOrWhiteSpace(worldMapBrushStrokeUndoLabel)?"Map brush":worldMapBrushStrokeUndoLabel,State=worldMapBrushStrokeUndoSnapshot});
            WorldMarkExplicitUndoCaptured();
        }
        worldMapBrushStrokeUndoSnapshot=null;worldMapBrushStrokeBeforePixels.Clear();worldMapBrushStrokeUndoLabel=string.Empty;
    }

    private static bool WorldMapApplyBucket(Vector2 packedPoint,out int filledPixels)
    {
        filledPixels=0;
        if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)return WorldMapApplyBucketToSelectedPaintArea(packedPoint,out filledPixels);
        if(!WorldMapTryFindTopBrushRoom(packedPoint,out var room,out _,out int seedX,out int seedY))return false;
        var tex=worldMapRoomTextures[room.Name];int w=tex.Encoded.Width,h=tex.Encoded.Height;
        if(w<=0||h<=0)return false;
        WorldMapCaptureBrushStrokeRoomBaseline(room);
        int[] pixels=new int[w*h];BitmapData data=tex.Encoded.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
        bool changed=false;
        try
        {
            if(data.Stride==w*4)Marshal.Copy(data.Scan0,pixels,0,pixels.Length);
            else for(int y=0;y<h;y++)Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),pixels,y*w,w);
            int seed=seedY*w+seedX,current=pixels[seed],next=WorldMapBrushTransformArgb(current,worldMapBrushMaterial);
            if(next==current)return false;

            int[] queue=new int[pixels.Length];int head=0,tail=0,count=1;
            pixels[seed]=next;queue[tail++]=seed;
            while(head<tail)
            {
                int idx=queue[head++],x=idx%w,y=idx/w;
                if(x>0&&pixels[idx-1]==current){pixels[idx-1]=next;queue[tail++]=idx-1;count++;}
                if(x+1<w&&pixels[idx+1]==current){pixels[idx+1]=next;queue[tail++]=idx+1;count++;}
                if(y>0&&pixels[idx-w]==current){pixels[idx-w]=next;queue[tail++]=idx-w;count++;}
                if(y+1<h&&pixels[idx+w]==current){pixels[idx+w]=next;queue[tail++]=idx+w;count++;}
            }
            filledPixels=count;
            if(data.Stride==w*4)Marshal.Copy(pixels,0,data.Scan0,pixels.Length);
            else for(int y=0;y<h;y++)Marshal.Copy(pixels,y*w,IntPtr.Add(data.Scan0,y*data.Stride),w);
            changed=true;
        }
        finally{tex.Encoded.UnlockBits(data);}
        if(changed)
        {
            tex.FromOriginalPng=false;worldMapBrushModifiedRooms.Add(room.Name);
            worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkRoomPixelsDirty(room);
        }
        return changed;
    }

    private static bool WorldMapApplyBrushToPackedPoint(Vector2 packedPoint)
    {
        if(worldMapPreviewLayout==null)return false;
        if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)return WorldMapApplyBrushToSelectedPaintArea(packedPoint);
        int layer=Math.Clamp(worldMapFocusLayer,0,2);
        int radius=Math.Max(1,worldMapBrushSize);
        bool changed=false;
        foreach(var room in worldRooms)
        {
            if(!WorldMapRoomRenderedInHud(room)||Math.Clamp(room.MapLayer,0,2)!=layer)continue;
            Rectangle rect=WorldMapRoomCurrentPackedRect(room,worldMapPreviewLayout);
            int minX=Math.Max(rect.Left,(int)MathF.Floor(packedPoint.X-radius));
            int minY=Math.Max(rect.Top,(int)MathF.Floor(packedPoint.Y-radius));
            int maxX=Math.Min(rect.Right-1,(int)MathF.Ceiling(packedPoint.X+radius));
            int maxY=Math.Min(rect.Bottom-1,(int)MathF.Ceiling(packedPoint.Y+radius));
            if(minX>maxX||minY>maxY)continue;
            WorldMapEnsureEditableRoomTexture(room);
            WorldMapCaptureBrushStrokeRoomBaseline(room);
            var tex=worldMapRoomTextures[room.Name];
            Rectangle localRect=new(minX-rect.X,minY-rect.Y,maxX-minX+1,maxY-minY+1);
            localRect=Rectangle.Intersect(localRect,new Rectangle(0,0,tex.Encoded.Width,tex.Encoded.Height));
            if(localRect.Width<=0||localRect.Height<=0)continue;

            BitmapData data=tex.Encoded.LockBits(localRect,ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
            bool roomChanged=false;
            try
            {
                int[] row=new int[localRect.Width];
                for(int ly=0;ly<localRect.Height;ly++)
                {
                    IntPtr rowPtr=IntPtr.Add(data.Scan0,ly*data.Stride);Marshal.Copy(rowPtr,row,0,row.Length);
                    bool rowChanged=false;
                    int py=rect.Y+localRect.Y+ly;
                    for(int lx=0;lx<localRect.Width;lx++)
                    {
                        int px=rect.X+localRect.X+lx;
                        float dx=px-packedPoint.X,dy=py-packedPoint.Y;
                        bool inside=worldMapBrushShape switch
                        {
                            WorldMapBrushShape.Square => MathF.Abs(dx)<=radius&&MathF.Abs(dy)<=radius,
                            _ => dx*dx+dy*dy<=radius*radius,
                        };
                        if(!inside)continue;
                        int next=WorldMapBrushTransformArgb(row[lx],worldMapBrushMaterial);
                        if(next==row[lx])continue;
                        row[lx]=next;rowChanged=true;roomChanged=true;
                    }
                    if(rowChanged)Marshal.Copy(row,0,rowPtr,row.Length);
                }
            }
            finally{tex.Encoded.UnlockBits(data);}
            if(roomChanged)
            {
                tex.FromOriginalPng=false;worldMapBrushModifiedRooms.Add(room.Name);worldMapRenderedDirtyRoomPixels.Add(room.Name);worldMapProjectAutosaveDirtyRoomPixels.Add(room.Name);changed=true;
            }
        }
        if(changed)
        {
            worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPackedContentDirty();
        }
        return changed;
    }

    private static bool WorldMapApplyBrushSegment(Vector2 a,Vector2 b)
    {
        float dx=b.X-a.X,dy=b.Y-a.Y;
        int steps=Math.Max(1,(int)MathF.Ceiling(MathF.Max(MathF.Abs(dx),MathF.Abs(dy))*2f));
        bool changed=false;
        for(int i=0;i<=steps;i++)
        {
            float t=steps<=0?0f:i/(float)steps;
            changed=WorldMapApplyBrushToPackedPoint(Vector2.Lerp(a,b,t))||changed;
        }
        return changed;
    }

    private static void WorldMapBeginBrushStroke(string label)
    {
        if(worldMapBrushStrokeUndoCaptured)return;
        worldMapBrushStrokeUndoCaptured=true;
        if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)
        {
            // Paint only the selected support canvas: capture that one bitmap/object instead of
            // cloning every paint area in the region for each Ctrl+Z history entry.
            WorldPushPaintAreaUndo(label,worldMapPaintAreas[worldMapSelectedPaintArea]);
            return;
        }
        worldMapBrushStrokeUndoLabel=label??"Map brush";
        worldMapBrushStrokeBeforePixels.Clear();
        worldMapBrushStrokeUndoSnapshot=WorldCaptureUndoSnapshot(worldMapBrushStrokeUndoLabel,true,string.Empty,false,false);
    }

    private static void WorldMapEndBrushStroke()
    {
        if(worldMapSelectedPaintArea<0)WorldMapCommitBrushDeltaUndo();
        worldMapBrushStrokeUndoCaptured=false;
        worldMapBrushPainting=false;
        worldMapBrushHasLastPackedPoint=false;
        
        worldMapRenderedDisplayDirty=true;
    }

    private static void WorldMapCommitPathBrush()
    {
        if(worldMapBrushPathPoints.Count==0)return;
        WorldMapBeginBrushStroke($"Map brush path ({worldMapBrushMaterial})");
        bool changed=false;
        if(worldMapBrushPathPoints.Count==1)changed=WorldMapApplyBrushToPackedPoint(worldMapBrushPathPoints[0]);
        else for(int i=1;i<worldMapBrushPathPoints.Count;i++)changed=WorldMapApplyBrushSegment(worldMapBrushPathPoints[i-1],worldMapBrushPathPoints[i])||changed;
        worldMapBrushPathPoints.Clear();
        WorldMapEndBrushStroke();
        if(changed)worldStatus=$"Map brush: {worldMapBrushMaterial} path applied on layer {worldMapFocusLayer+1}.";
    }

    private static void WorldMapCancelPathBrush(string status="")
    {
        worldMapBrushPathPoints.Clear();
        worldMapBrushPainting=false;
        worldMapBrushHasLastPackedPoint=false;
        worldMapBrushStrokeUndoCaptured=false;
        worldMapBrushStrokeUndoSnapshot=null;worldMapBrushStrokeBeforePixels.Clear();worldMapBrushStrokeUndoLabel=string.Empty;
        
        if(!string.IsNullOrWhiteSpace(status))worldStatus=status;
    }

    private sealed class WorldMapBrushHit
    {
        public WorldRoom Room=null!;
        public Rectangle RoomRect;
        public int PackedX;
        public int PackedY;
    }

    private static List<WorldMapBrushHit> WorldMapCollectBrushHits(Vector2 packedPoint)
    {
        var hits=new List<WorldMapBrushHit>();
        if(worldMapPreviewLayout==null)return hits;
        int layer=Math.Clamp(worldMapFocusLayer,0,2);
        int radius=Math.Max(1,worldMapBrushSize);
        if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)
        {
            var area=worldMapPaintAreas[worldMapSelectedPaintArea];if(area==null||Math.Clamp(area.Layer,0,2)!=layer)return hits;WorldMapEnsurePaintAreaBitmap(area);Rectangle rect=WorldMapPaintAreaPackedRect(area,worldMapPreviewLayout);
            int minX=Math.Max(rect.Left,(int)MathF.Floor(packedPoint.X-radius)),minY=Math.Max(rect.Top,(int)MathF.Floor(packedPoint.Y-radius));
            int maxX=Math.Min(rect.Right-1,(int)MathF.Ceiling(packedPoint.X+radius)),maxY=Math.Min(rect.Bottom-1,(int)MathF.Ceiling(packedPoint.Y+radius));if(minX>maxX||minY>maxY)return hits;
            Rectangle localRect=new(minX-rect.X,minY-rect.Y,maxX-minX+1,maxY-minY+1);bool[] blocked=new bool[localRect.Width*localRect.Height];Rectangle packedBrushRect=new(rect.X+localRect.X,rect.Y+localRect.Y,localRect.Width,localRect.Height);
            foreach(var room in worldRooms)
            {
                if(!WorldMapRoomRenderedInHud(room)||Math.Clamp(room.MapLayer,0,2)!=layer)continue;Rectangle rr=Rectangle.Intersect(packedBrushRect,WorldMapRoomCurrentPackedRect(room,worldMapPreviewLayout));if(rr.Width<=0||rr.Height<=0)continue;
                for(int by=rr.Top;by<rr.Bottom;by++)for(int bx=rr.Left;bx<rr.Right;bx++)blocked[(by-packedBrushRect.Y)*localRect.Width+(bx-packedBrushRect.X)]=true;
            }
            BitmapData data=area.Encoded.LockBits(localRect,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                int[] row=new int[localRect.Width];for(int ly=0;ly<localRect.Height;ly++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0,ly*data.Stride),row,0,row.Length);int py=rect.Y+localRect.Y+ly;for(int lx=0;lx<localRect.Width;lx++)
                    {
                        int px=rect.X+localRect.X+lx;if(blocked[ly*localRect.Width+lx])continue;float dx=px-packedPoint.X,dy=py-packedPoint.Y;
                        bool inside=worldMapBrushShape==WorldMapBrushShape.Square?MathF.Abs(dx)<=radius&&MathF.Abs(dy)<=radius:dx*dx+dy*dy<=radius*radius;
                        if(!inside||WorldMapPaintAreaTransformArgb(row[lx],worldMapBrushMaterial)==row[lx])continue;hits.Add(new WorldMapBrushHit{Room=null,RoomRect=rect,PackedX=px,PackedY=py});
                    }
                }
            }
            finally{area.Encoded.UnlockBits(data);}
            return hits;
        }
        foreach(var room in worldRooms)
        {
            if(!WorldMapRoomRenderedInHud(room)||Math.Clamp(room.MapLayer,0,2)!=layer)continue;
            Rectangle rect=WorldMapRoomCurrentPackedRect(room,worldMapPreviewLayout);
            int minX=Math.Max(rect.Left,(int)MathF.Floor(packedPoint.X-radius));
            int minY=Math.Max(rect.Top,(int)MathF.Floor(packedPoint.Y-radius));
            int maxX=Math.Min(rect.Right-1,(int)MathF.Ceiling(packedPoint.X+radius));
            int maxY=Math.Min(rect.Bottom-1,(int)MathF.Ceiling(packedPoint.Y+radius));
            if(minX>maxX||minY>maxY)continue;
            WorldMapEnsureEditableRoomTexture(room);var tex=worldMapRoomTextures[room.Name];
            Rectangle localRect=new(minX-rect.X,minY-rect.Y,maxX-minX+1,maxY-minY+1);
            localRect=Rectangle.Intersect(localRect,new Rectangle(0,0,tex.Encoded.Width,tex.Encoded.Height));
            if(localRect.Width<=0||localRect.Height<=0)continue;
            BitmapData data=tex.Encoded.LockBits(localRect,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                int[] row=new int[localRect.Width];
                for(int ly=0;ly<localRect.Height;ly++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0,ly*data.Stride),row,0,row.Length);
                    int py=rect.Y+localRect.Y+ly;
                    for(int lx=0;lx<localRect.Width;lx++)
                    {
                        int px=rect.X+localRect.X+lx;float dx=px-packedPoint.X,dy=py-packedPoint.Y;
                        bool inside=worldMapBrushShape switch
                        {
                            WorldMapBrushShape.Square => MathF.Abs(dx)<=radius&&MathF.Abs(dy)<=radius,
                            _ => dx*dx+dy*dy<=radius*radius,
                        };
                        if(!inside||WorldMapBrushTransformArgb(row[lx],worldMapBrushMaterial)==row[lx])continue;
                        hits.Add(new WorldMapBrushHit{Room=room,RoomRect=rect,PackedX=px,PackedY=py});
                    }
                }
            }
            finally{tex.Encoded.UnlockBits(data);}
        }
        return hits;
    }

    private static void WorldMapDrawBrushHitPreview(ImDrawListPtr dl,List<WorldMapBrushHit> hits,Vector2 canvasMin,Vector2 canvasMax)
    {
        if(hits==null||hits.Count==0)return;
        uint fill=ImGui.ColorConvertFloat4ToU32(new Vector4(0.45f,0.82f,1f,0.24f));
        uint outline=ImGui.ColorConvertFloat4ToU32(new Vector4(0.78f,0.93f,1f,0.7f));
        int layer=Math.Clamp(worldMapFocusLayer,0,2);
        foreach(var hit in hits)
        {
            Vector2 p0=WorldMapPackedPointToCanvas(new Vector2(hit.PackedX,hit.PackedY),layer,canvasMin,canvasMax);
            Vector2 p1=WorldMapPackedPointToCanvas(new Vector2(hit.PackedX+1f,hit.PackedY),layer,canvasMin,canvasMax);
            Vector2 p2=WorldMapPackedPointToCanvas(new Vector2(hit.PackedX+1f,hit.PackedY+1f),layer,canvasMin,canvasMax);
            Vector2 p3=WorldMapPackedPointToCanvas(new Vector2(hit.PackedX,hit.PackedY+1f),layer,canvasMin,canvasMax);
            dl.AddQuadFilled(p0,p1,p2,p3,fill);
            dl.AddQuad(p0,p1,p2,p3,outline,1f);
        }
    }

    private static void WorldMapDrawBrushOverlay(ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        if(!worldMapBrushMode||!worldMapRenderedPreview)return;
        Vector2 mouse=ImGui.GetIO().MousePos;
        bool havePacked=WorldMapTryGetPackedPointFromCanvas(mouse,canvasMin,canvasMax,worldMapFocusLayer,out var packed);
        if(havePacked&&worldMapBrushShape is WorldMapBrushShape.Circle or WorldMapBrushShape.Square)
        {
            var hits=WorldMapCollectBrushHits(packed);
            WorldMapDrawBrushHitPreview(dl,hits,canvasMin,canvasMax);
        }
        else if(havePacked&&worldMapBrushShape==WorldMapBrushShape.Bucket)
        {
            bool seedOk=false;int px=0,py=0;
            if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)
            {
                var area=worldMapPaintAreas[worldMapSelectedPaintArea];Rectangle ar=WorldMapPaintAreaPackedRect(area,worldMapPreviewLayout);px=(int)MathF.Round(packed.X);py=(int)MathF.Round(packed.Y);
                seedOk=area!=null&&Math.Clamp(area.Layer,0,2)==Math.Clamp(worldMapFocusLayer,0,2)&&px>=ar.Left&&py>=ar.Top&&px<ar.Right&&py<ar.Bottom&&!WorldMapPackedPixelCoveredByRoom(px,py,area.Layer);
            }
            else if(WorldMapTryFindTopBrushRoom(packed,out _,out var bucketRect,out int bucketX,out int bucketY)){px=bucketRect.X+bucketX;py=bucketRect.Y+bucketY;seedOk=true;}
            if(seedOk)
            {
                uint seedColor=ImGui.ColorConvertFloat4ToU32(new Vector4(.95f,.82f,.35f,.8f));
                Vector2 p0=WorldMapPackedPointToCanvas(new Vector2(px,py),worldMapFocusLayer,canvasMin,canvasMax);
                Vector2 p1=WorldMapPackedPointToCanvas(new Vector2(px+1,py),worldMapFocusLayer,canvasMin,canvasMax);
                Vector2 p2=WorldMapPackedPointToCanvas(new Vector2(px+1,py+1),worldMapFocusLayer,canvasMin,canvasMax);
                Vector2 p3=WorldMapPackedPointToCanvas(new Vector2(px,py+1),worldMapFocusLayer,canvasMin,canvasMax);
                dl.AddQuadFilled(p0,p1,p2,p3,seedColor);dl.AddQuad(p0,p1,p2,p3,0xFFFFFFFFu,1.2f);
            }
        }

        uint cross=ImGui.ColorConvertFloat4ToU32(new Vector4(0.95f,0.98f,1f,0.95f));
        dl.AddLine(mouse+new Vector2(-6f,0f),mouse+new Vector2(6f,0f),cross,1.2f);
        dl.AddLine(mouse+new Vector2(0f,-6f),mouse+new Vector2(0f,6f),cross,1.2f);
        dl.AddCircle(mouse,2.25f,cross,16,1.2f);

        if(worldMapBrushShape==WorldMapBrushShape.Path&&worldMapBrushPathPoints.Count>0)
        {
            uint lineColor=ImGui.ColorConvertFloat4ToU32(new Vector4(0.65f,0.82f,1f,0.95f));
            for(int i=0;i<worldMapBrushPathPoints.Count;i++)
            {
                Vector2 p=WorldMapPackedPointToCanvas(worldMapBrushPathPoints[i],worldMapFocusLayer,canvasMin,canvasMax);
                dl.AddCircleFilled(p,3.2f,lineColor,18);
                if(i>0)
                {
                    Vector2 prev=WorldMapPackedPointToCanvas(worldMapBrushPathPoints[i-1],worldMapFocusLayer,canvasMin,canvasMax);
                    dl.AddLine(prev,p,lineColor,1.4f);
                }
            }
            if(havePacked)
            {
                Vector2 last=WorldMapPackedPointToCanvas(worldMapBrushPathPoints[^1],worldMapFocusLayer,canvasMin,canvasMax);
                dl.AddLine(last,mouse,lineColor,1.1f);
            }
        }
    }

    private static void WorldMapHandleBrushInteraction(ImDrawListPtr dl,Vector2 canvasMin,Vector2 canvasMax)
    {
        if(!worldMapBrushMode||!worldMapRenderedPreview||worldMapPreviewLayout==null)return;
        var io=ImGui.GetIO();
        bool hovered=ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        if(KeybindPressed(prefs.KeyWorldCancel))WorldMapCancelPathBrush("Map brush path cancelled.");
        if(worldMapPaintAreaActiveHandle!=-1||worldMapPaintAreaInteractionConsumedThisFrame){WorldMapDrawBrushOverlay(dl,canvasMin,canvasMax);return;}
        if(worldMapBrushShape==WorldMapBrushShape.Bucket)
        {
            if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&WorldMapTryGetPackedPointFromCanvas(io.MousePos,canvasMin,canvasMax,worldMapFocusLayer,out var seed))
            {
                WorldMapBeginBrushStroke($"Map bucket {worldMapBrushMaterial}");
                bool bucketChanged=WorldMapApplyBucket(seed,out int filled);
                WorldMapEndBrushStroke();
                if(bucketChanged)worldStatus=$"Map bucket: {worldMapBrushMaterial} filled {filled} texel(s) on layer {worldMapFocusLayer+1}.";
                else worldStatus=$"Map bucket: nothing changed ({worldMapBrushMaterial}).";
            }
            WorldMapDrawBrushOverlay(dl,canvasMin,canvasMax);
            return;
        }
        if(worldMapBrushShape==WorldMapBrushShape.Path)
        {
            if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&WorldMapTryGetPackedPointFromCanvas(io.MousePos,canvasMin,canvasMax,worldMapFocusLayer,out var point))
            {
                worldMapBrushPathPoints.Add(point);
                worldStatus=$"Map brush path: {worldMapBrushPathPoints.Count} point(s). Enter/double-click/right-click to apply.";
            }
            if(worldMapBrushPathPoints.Count>0&&((hovered&&ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))||KeybindPressed(prefs.KeyWorldMapFinishPath)||(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Right))))
                WorldMapCommitPathBrush();
            WorldMapDrawBrushOverlay(dl,canvasMin,canvasMax);
            return;
        }

        if(hovered&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&WorldMapTryGetPackedPointFromCanvas(io.MousePos,canvasMin,canvasMax,worldMapFocusLayer,out var start))
        {
            WorldMapBeginBrushStroke($"Map brush {worldMapBrushMaterial}");
            worldMapBrushPainting=true;worldMapBrushHasLastPackedPoint=true;worldMapBrushLastPackedPoint=start;
            bool changed=WorldMapApplyBrushToPackedPoint(start);
            if(changed)worldStatus=$"Map brush: {worldMapBrushMaterial} on layer {worldMapFocusLayer+1}.";
        }
        if(worldMapBrushPainting&&ImGui.IsMouseDown(ImGuiMouseButton.Left)&&WorldMapTryGetPackedPointFromCanvas(io.MousePos,canvasMin,canvasMax,worldMapFocusLayer,out var current))
        {
            if(worldMapBrushHasLastPackedPoint)WorldMapApplyBrushSegment(worldMapBrushLastPackedPoint,current);
            else WorldMapApplyBrushToPackedPoint(current);
            worldMapBrushLastPackedPoint=current;worldMapBrushHasLastPackedPoint=true;
        }
        if(worldMapBrushPainting&&ImGui.IsMouseReleased(ImGuiMouseButton.Left))WorldMapEndBrushStroke();
        WorldMapDrawBrushOverlay(dl,canvasMin,canvasMax);
    }

    private static Vector2 WorldMapViewportRenderedVirtualSize(Vector2 canvasSize)
    {
        int cw=Math.Max(1,(int)MathF.Round(canvasSize.X)),ch=Math.Max(1,(int)MathF.Round(canvasSize.Y));
        if(worldMapRenderedDisplay!=null&&worldMapRenderedVirtualW>0&&worldMapRenderedVirtualH>0&&WorldMapRenderedCanvasReuseUsable(cw,ch))
            return new Vector2(worldMapRenderedVirtualW,worldMapRenderedVirtualH);
        WorldMapPackedLayout layout=worldMapPreviewLayout??worldMapRenderedPackedLayout;
        return layout==null?Vector2.Max(Vector2.One,canvasSize):WorldMapComputeRenderedVirtualScreen(layout,canvasSize);
    }

    private static Vector2 WorldMapRenderedBaseLocalForSlicePoint(Vector2 slicePoint,int layer,Vector2 canvasSize)
    {
        WorldMapPackedLayout layout=worldMapPreviewLayout??worldMapRenderedPackedLayout;
        if(layout==null)return canvasSize*.5f;
        Vector2 virtualSize=WorldMapViewportRenderedVirtualSize(canvasSize);
        Vector2 hud=WorldMapHudProjectSlicePoint(slicePoint,Math.Clamp(layer,0,2),layout,virtualSize);
        return new Vector2(
            hud.X/MathF.Max(1f,virtualSize.X)*canvasSize.X,
            (1f-hud.Y/MathF.Max(1f,virtualSize.Y))*canvasSize.Y);
    }

    private static Vector2 WorldMapRenderedBaseLocalForRoom(WorldRoom room,Vector2 canvasSize)
    {
        WorldMapPackedLayout layout=worldMapPreviewLayout??worldMapRenderedPackedLayout;
        if(room==null||layout==null)return canvasSize*.5f;
        RectangleF r=WorldMapRoomSliceRect(room,layout);
        return WorldMapRenderedBaseLocalForSlicePoint(new Vector2(r.X+r.Width*.5f,r.Y+r.Height*.5f),room.MapLayer,canvasSize);
    }

    private static float WorldMapRenderedBaseRoomWidth(WorldRoom room,Vector2 canvasSize)
    {
        WorldMapPackedLayout layout=worldMapPreviewLayout??worldMapRenderedPackedLayout;
        if(room==null||layout==null)return 1f;
        RectangleF r=WorldMapRoomSliceRect(room,layout);
        float cy=r.Y+r.Height*.5f;
        Vector2 a=WorldMapRenderedBaseLocalForSlicePoint(new Vector2(r.Left,cy),room.MapLayer,canvasSize);
        Vector2 b=WorldMapRenderedBaseLocalForSlicePoint(new Vector2(r.Right,cy),room.MapLayer,canvasSize);
        float width=Vector2.Distance(a,b);
        return float.IsFinite(width)&&width>.001f?width:1f;
    }

    private static Vector2 WorldMapViewportRoomScreenCenter(WorldRoom room,bool rendered,Vector2 canvasMin,Vector2 canvasSize,float zoom,Vector2 pan)
    {
        if(rendered)
        {
            Vector2 center=canvasSize*.5f,baseLocal=WorldMapRenderedBaseLocalForRoom(room,canvasSize);
            return canvasMin+center+(baseLocal-center)*zoom+pan+WorldMapRenderedViewPixelBias;
        }
        return canvasMin+pan+WorldMapSimpleRoomCenter(room)*zoom;
    }

    private static WorldRoom WorldMapViewportAnchorRoom(bool rendered,Vector2 canvasMin,Vector2 canvasSize)
    {
        if(worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count)
        {
            WorldRoom selected=worldRooms[worldSelectedRoom];
            bool selectedAvailable=rendered?WorldMapRoomRenderedInHud(selected):WorldMapRoomAuthoredInSelectedMap(selected);
            if(selectedAvailable&&worldMapVisibleLayers[Math.Clamp(selected.MapLayer,0,2)])
            {
                Vector2 selectedScreen=WorldMapViewportRoomScreenCenter(selected,rendered,canvasMin,canvasSize,worldZoom,worldPan);
                Vector2 canvasMax=canvasMin+canvasSize;
                if(selectedScreen.X>=canvasMin.X&&selectedScreen.Y>=canvasMin.Y&&selectedScreen.X<=canvasMax.X&&selectedScreen.Y<=canvasMax.Y)return selected;
            }
        }
        Vector2 screenCenter=canvasMin+canvasSize*.5f;
        WorldRoom best=null;float bestD=float.MaxValue;
        foreach(WorldRoom room in worldRooms)
        {
            bool available=rendered?WorldMapRoomRenderedInHud(room):WorldMapRoomAuthoredInSelectedMap(room);
            if(!available||!worldMapVisibleLayers[Math.Clamp(room.MapLayer,0,2)])continue;
            Vector2 p=WorldMapViewportRoomScreenCenter(room,rendered,canvasMin,canvasSize,worldZoom,worldPan);
            float d=Vector2.DistanceSquared(p,screenCenter);
            if(d<bestD){bestD=d;best=room;}
        }
        return best;
    }

    private static void WorldMapTranslateViewportForRenderedToggle(bool sourceRendered,bool targetRendered)
    {
        if(sourceRendered==targetRendered||!worldMapLastCanvasValid)return;
        Vector2 canvasMin=worldMapLastCanvasMin,canvasSize=worldMapLastCanvasMax-worldMapLastCanvasMin;
        if(canvasSize.X<2f||canvasSize.Y<2f)return;
        WorldMapPackedLayout layout=worldMapPreviewLayout??worldMapRenderedPackedLayout;
        if(layout==null)return;
        WorldRoom anchor=WorldMapViewportAnchorRoom(sourceRendered,canvasMin,canvasSize);
        if(anchor==null)return;

        Vector2 anchorScreen=WorldMapViewportRoomScreenCenter(anchor,sourceRendered,canvasMin,canvasSize,worldZoom,worldPan);
        float sourceBaseWidth=sourceRendered?WorldMapRenderedBaseRoomWidth(anchor,canvasSize):Math.Max(.001f,WorldMapSimpleRoomSize(anchor).X);
        float targetBaseWidth=targetRendered?WorldMapRenderedBaseRoomWidth(anchor,canvasSize):Math.Max(.001f,WorldMapSimpleRoomSize(anchor).X);
        float screenWidth=sourceBaseWidth*MathF.Max(.001f,worldZoom);
        float nextZoom=screenWidth/MathF.Max(.001f,targetBaseWidth);
        float maxZoom=WorldMapZoomLimit(canvasSize);
        nextZoom=Math.Clamp(nextZoom,.12f,Math.Max(.12f,maxZoom));

        if(targetRendered)
        {
            Vector2 center=canvasSize*.5f,baseLocal=WorldMapRenderedBaseLocalForRoom(anchor,canvasSize);
            worldPan=anchorScreen-canvasMin-WorldMapRenderedViewPixelBias-center-(baseLocal-center)*nextZoom;
        }
        else
        {
            Vector2 logical=WorldMapSimpleRoomCenter(anchor);
            worldPan=anchorScreen-canvasMin-logical*nextZoom;
        }
        worldZoom=nextZoom;
    }

    private static void WorldMapRetireRenderedDisplay()
    {
        ImageGpu gpu=worldMapRenderedDisplay;
        worldMapRenderedDisplay=null;worldMapRenderedDisplayW=worldMapRenderedDisplayH=0;
        worldMapRenderedCanvasW=worldMapRenderedCanvasH=0;
        worldMapRenderedBakedZoom=1f;worldMapRenderedBakedPan=Vector2.Zero;
        worldMapRenderedVirtualW=worldMapRenderedVirtualH=0;
        worldMapRenderedDisplayPixels=Array.Empty<int>();
        worldMapRenderedPendingDisplayPatches.Clear();
        if(gpu!=null)worldRetiredPreviewGpu.Add(gpu);
    }

    private static void WorldMapReleaseHiddenRenderedMemory()
    {
        // Safe outside WorldMapDrawCanvas: retire the GPU binding after the submitted frame instead
        // of destroying it immediately. The packed CPU copy can be rebuilt lazily from authored room
        // textures if the user comes back to Rendered Map.
        WorldMapRetireRenderedDisplay();
        WorldMapRetireLayerDisplays();
        WorldMapReleaseRenderedPackedCacheNow();
        worldMapPreviewLayout=null;
        worldMapProjectionCache.Clear();
        worldMapRenderedDisplayDirty=true;worldMapRenderedFullDisplayDirty=true;
    }

    private static void WorldMapSetRenderedPreview(bool rendered)
    {
        if(rendered==worldMapRenderedPreview)return;
        bool sourceRendered=worldMapRenderedPreview;

        // Canon/Dev and Rendered Map own independent camera state. Store the camera we are leaving
        // before switching the mode; returning to either surface restores its exact zoom/pan instead
        // of translating and overwriting the other surface's viewport.
        WorldStoreActiveViewportProfile();
        worldMapRenderedPreview=rendered;
        if(rendered&&!worldMapRenderedViewViewportInitialized)
        {
            // First visit only: seed Rendered from the currently visible map location so the user
            // does not jump to an arbitrary origin. Every later toggle is a pure camera restore.
            WorldMapTranslateViewportForRenderedToggle(sourceRendered,rendered);
            WorldStoreActiveViewportProfile();
        }
        else WorldRestoreActiveViewportProfile();

        if(!rendered)
        {
            worldMapBrushMode=false;worldMapPaintAreaActiveHandle=-1;worldMapPaintAreaHasLastPackedPoint=false;
            WorldMapCancelPathBrush();
            WorldMapReleaseHiddenRenderedMemory();
        }
        else WorldMapRetireLayerDisplays();
        worldDraggingRoom=false;
        worldDraggingRoomIndex=-1;
        worldDragUndoCaptured=false;
        if(rendered)WorldMapMarkLayerDisplaysDirty();
    }

    private static void WorldMapCycleBrushMaterial(int direction)
    {
        WorldMapBrushMaterial[] values=Enum.GetValues<WorldMapBrushMaterial>();
        int index=Array.IndexOf(values,worldMapBrushMaterial);
        if(index<0)index=0;
        index=(index+(direction<0?-1:1)+values.Length)%values.Length;
        worldMapBrushMaterial=values[index];
        worldStatus=$"Map brush material: {worldMapBrushMaterial}.";
    }

    private static void WorldMapCycleBrushShape(int direction)
    {
        WorldMapBrushShape[] values=Enum.GetValues<WorldMapBrushShape>();
        int index=Array.IndexOf(values,worldMapBrushShape);
        if(index<0)index=0;
        index=(index+(direction<0?-1:1)+values.Length)%values.Length;
        WorldMapBrushShape next=values[index];
        if(next!=worldMapBrushShape){worldMapBrushShape=next;WorldMapCancelPathBrush();}
        worldStatus=$"Map brush shape: {worldMapBrushShape}.";
    }

    private static void WorldMapDrawRightPanelContent()
    {
        WorldMapEnsureInitialized();ImGui.TextUnformatted("MAP EDITOR");ImGui.SameLine();ImGui.TextDisabled(worldRegion);RexImGui.Separator();
        bool rendered=worldMapRenderedPreview;
        if(RexImGui.Checkbox("Rendered preview##world_map_rendered_preview",ref rendered))WorldMapSetRenderedPreview(rendered);
        // 0.3.504: Smart Map (learned/Visual AI) is discarded by design review; map generation lives in the toolbar Generate Map button (map edit mode, Ctrl+click selection).

        if(worldMapRenderedPreview)
        {
            ImGui.Spacing();
            bool brush=worldMapBrushMode;
            if(RexImGui.Checkbox("Brush mode##world_map_brush_mode",ref brush))
            {
                worldMapBrushMode=brush;
                if(!brush)WorldMapCancelPathBrush();
            }
            if(RexImGui.Button("Add paint area##world_map_add_paint_area",new Vector2(-1,0)))WorldMapAddPaintArea();
            if(worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)
            {
                var selectedArea=worldMapPaintAreas[worldMapSelectedPaintArea];
                ImGui.TextDisabled($"Paint area {worldMapSelectedPaintArea+1}: {selectedArea.Width} x {selectedArea.Height} | Layer {selectedArea.Layer+1}");
                if(RexImGui.Button("Delete selected paint area##world_map_delete_paint_area",new Vector2(-1,0)))WorldMapDeleteSelectedPaintArea();
            }
            if(worldMapBrushMode)
            {
                ImGui.TextDisabled("Brush shape");
                foreach(WorldMapBrushShape shape in Enum.GetValues<WorldMapBrushShape>())
                {
                    bool active=worldMapBrushShape==shape;if(active)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(.30f,.34f,.48f,1));
                    if(RexImGui.Button(shape+"##mapbrushshape",new Vector2(72,0))&&worldMapBrushShape!=shape){worldMapBrushShape=shape;WorldMapCancelPathBrush();}
                    if(active)ImGui.PopStyleColor();if(shape!=WorldMapBrushShape.Bucket)ImGui.SameLine();
                }
                ImGui.TextDisabled("Brush material");
                ImGui.SetNextItemWidth(-1);
                string materialLabel=worldMapBrushMaterial.ToString();
                if(RexImGui.BeginCombo("##world_map_brush_material",materialLabel))
                {
                    foreach(WorldMapBrushMaterial material in Enum.GetValues<WorldMapBrushMaterial>())
                    {
                        bool selected=worldMapBrushMaterial==material;
                        if(RexImGui.Selectable(material+"##world_map_brush_material_item",selected))worldMapBrushMaterial=material;
                    }
                    ImGui.EndCombo();
                }
                ImGui.TextWrapped(WorldMapBrushMaterialDescription(worldMapBrushMaterial));
                if(worldMapBrushShape!=WorldMapBrushShape.Bucket)
                {
                    int brushSize=worldMapBrushSize;
                    if(ImGui.SliderInt("Brush size##world_map_brush_size",ref brushSize,1,24))worldMapBrushSize=Math.Clamp(brushSize,1,24);
                }
                if(worldMapBrushShape==WorldMapBrushShape.Path)ImGui.TextWrapped("Path brush: click to place points. Double-click, Enter or right click to apply. Esc cancels the path.");
                else if(worldMapBrushShape==WorldMapBrushShape.Bucket)ImGui.TextWrapped("Paint bucket: click a texel to flood-fill the connected region of the same encoded material on the focused HUD depth.");
                else ImGui.TextWrapped("Hard brush. Hold left mouse to paint on the focused HUD depth.");
            }
        }

        ImGui.Spacing();ImGui.TextDisabled("Authoring coordinates");
        foreach(WorldMapEditorView v in new[]{WorldMapEditorView.Canon,WorldMapEditorView.Dev})
        {
            bool active=worldMapEditorView==v;if(active)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(.35f,.38f,.58f,1));
            if(RexImGui.Button(v==WorldMapEditorView.Canon?"Canon##mapview":"Dev##mapview",new Vector2(82,0))&&worldMapEditorView!=v)
            { worldMapEditorView=v;worldDraggingRoom=false;worldDraggingRoomIndex=-1; }
            if(active)ImGui.PopStyleColor();if(v==WorldMapEditorView.Canon)ImGui.SameLine();
        }
        ImGui.Spacing();ImGui.TextDisabled("Visible layers");
        for(int i=0;i<3;i++)
        {
            bool v=worldMapVisibleLayers[i];if(RexImGui.Checkbox($"{i+1}##world_map_visible_{i}",ref v)){worldMapVisibleLayers[i]=v;WorldMapMarkLayerDisplaysDirty();}
            if(i<2)ImGui.SameLine();
        }
        ImGui.Spacing();ImGui.TextDisabled(worldMapRenderedPreview?"Focused HUD depth":"Default/new room layer");
        for(int i=0;i<3;i++)
        {
            bool active=worldMapFocusLayer==i;if(active)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(.35f,.38f,.58f,1));
            if(RexImGui.Button($"Layer {i+1}##world_map_focus_{i}",new Vector2(68,0))&&worldMapFocusLayer!=i){worldMapFocusLayer=i;WorldMapMarkLayerDisplaysDirty();}
            if(active)ImGui.PopStyleColor();if(i<2)ImGui.SameLine();
        }

        if(!worldMapRenderedPreview)
        {
            ImGui.Spacing();ImGui.TextDisabled("Overlay");
            foreach(WorldMapOverlayMode o in Enum.GetValues<WorldMapOverlayMode>())
            {
                bool active=worldMapOverlayMode==o;if(active)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(.30f,.34f,.48f,1));
                if(RexImGui.Button(o+"##mapoverlay",new Vector2(82,0)))worldMapOverlayMode=o;
                if(active)ImGui.PopStyleColor();if(o!=WorldMapOverlayMode.Subregions)ImGui.SameLine();
            }
        }

        if(worldMapRenderedPreview&&worldMapSelectedPaintArea>=0&&worldMapSelectedPaintArea<worldMapPaintAreas.Count)
        {
            var area=worldMapPaintAreas[worldMapSelectedPaintArea];ImGui.Spacing();RexImGui.Separator();ImGui.TextUnformatted("PAINT AREA");
            ImGui.TextDisabled($"Size: {area.Width} x {area.Height} packed texels");ImGui.TextDisabled("Move: drag area | Resize: four corner gizmos");
            ImGui.TextDisabled(worldMapBrushMode?"Brush target: selected paint area only. Real rooms stay on top.":"Enable Brush mode to paint inside this selected area.");
            ImGui.TextDisabled("Area layer");
            for(int i=0;i<3;i++)
            {
                bool active=area.Layer==i;if(active)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(.35f,.38f,.58f,1));
                if(RexImGui.Button($"{i+1}##world_map_paint_area_layer_{i}",new Vector2(46,0))&&area.Layer!=i)
                {WorldPushPaintAreaUndo("Paint area layer",area,false);area.Layer=i;worldMapFocusLayer=i;worldDirtyMap=true;worldDirtyMapImage=true;worldMapPaintAreasAutosaveDirty=true;WorldMapMarkPackedContentDirty();}
                if(active)ImGui.PopStyleColor();if(i<2)ImGui.SameLine();
            }
            return;
        }

        var unmapped=worldRooms.Where(r=>!r.HasMapPos).OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ToList();
        if(unmapped.Count>0)
        {
            ImGui.Spacing();ImGui.SetNextItemWidth(-1);
            if(RexImGui.BeginCombo("Add room to map##map_add_room","Select room..."))
            {
                foreach(var r in unmapped)if(RexImGui.Selectable(r.Name+"##mapadd_"+r.Name)){WorldMapAddRoomToMap(r);worldSelectedRoom=worldRooms.IndexOf(r);worldMapRenderedPreview=false;worldMapEditorView=WorldMapEditorView.Canon;worldFitPending=true;}
                ImGui.EndCombo();
            }
        }

        RexImGui.Separator();
        if(worldSelectedRoom<0||worldSelectedRoom>=worldRooms.Count){ImGui.TextDisabled("Select a mapped room to edit its map data.");return;}
        WorldRoom room=worldRooms[worldSelectedRoom];ImGui.TextUnformatted(room.Name);
        if(!room.HasMapPos)
        {
            ImGui.TextDisabled("No row for this room in map_XX.txt yet.");if(RexImGui.Button("Add selected room to map",new Vector2(-1,0)))WorldMapAddRoomToMap(room);return;
        }
        Vector2 canon=new(room.MapEditorPos.X,-room.MapEditorPos.Y);Vector2 dev=room.HasDevMapPos?room.DevMapPos:room.CanonMapPos;
        ImGui.TextUnformatted($"Canon: {canon.X:0.###}, {canon.Y:0.###}");ImGui.TextUnformatted($"Dev: {dev.X:0.###}, {dev.Y:0.###}");
        ImGui.TextDisabled($"Size: {WorldMapRoomWidth(room)} x {WorldMapRoomHeight(room)} tiles");
        ImGui.Spacing();ImGui.TextDisabled("Rain World subregion");
        ImGui.TextDisabled("In-game area name for this room.");
        string sub=room.MapSubregion??string.Empty;ImGui.SetNextItemWidth(-1);
        bool subChanged=RexImGui.InputTextWithHint("##map_subregion","e.g. Outskirts (empty = main area)",ref sub,128);
        if(ImGui.IsItemActivated())WorldPushMapUndo("Map subregion "+room.Name,room);
        if(subChanged&&!sub.Equals(room.MapSubregion??string.Empty,StringComparison.Ordinal))
        { room.MapSubregion=sub;worldDirtyMap=true;worldStatus=room.Name+": subregion updated. Save Map to persist."; }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Rooms with the same name belong to the same Rain World subregion. Leave empty for the region's main/unnamed area.");
        ImGui.Spacing();ImGui.TextDisabled("Room map layer");
        for(int i=0;i<3;i++)
        {
            bool active=room.MapLayer==i;if(active)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(.35f,.38f,.58f,1));
            if(RexImGui.Button($"{i+1}##world_map_room_layer_{i}",new Vector2(46,0)))WorldMapSetRoomLayer(room,i);
            if(active)ImGui.PopStyleColor();if(i<2)ImGui.SameLine();
        }
        if(RexImGui.Button("Canon -> Dev",new Vector2(112,0)))
        { WorldPushMapUndo("Copy Canon to Dev "+room.Name,room);room.DevMapPos=canon;room.HasDevMapPos=true;worldDirtyMap=true;WorldMapMarkProjectAutosaveEdit();worldStatus=room.Name+": Dev position copied from Canon."; }
        ImGui.SameLine();if(RexImGui.Button("Dev -> Canon",new Vector2(112,0)))
        { WorldPushMapUndo("Copy Dev to Canon "+room.Name,room);room.MapEditorPos=new Vector2(dev.X,-dev.Y);worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPackedContentDirty();WorldSmartMapRecordManualPlacement(room);worldStatus=room.Name+": Canon position copied from Dev."; }
        if(RexImGui.Button("Remove from map",new Vector2(-1,0)))WorldMapRemoveRoomFromMap(room);

    }

    private static string WorldMapSerializeRoomRow(WorldRoom room,string comment="")
    {
        Vector2 canon=new(room.MapEditorPos.X,-room.MapEditorPos.Y);Vector2 dev=room.HasDevMapPos?room.DevMapPos:canon;
        string row=room.Name+": "+string.Join("><",
            canon.X.ToString("0.######",CultureInfo.InvariantCulture),canon.Y.ToString("0.######",CultureInfo.InvariantCulture),
            dev.X.ToString("0.######",CultureInfo.InvariantCulture),dev.Y.ToString("0.######",CultureInfo.InvariantCulture),
            Math.Clamp(room.MapLayer,0,2).ToString(CultureInfo.InvariantCulture),room.MapSubregion??string.Empty,
            WorldMapRoomWidth(room).ToString(CultureInfo.InvariantCulture),WorldMapRoomHeight(room).ToString(CultureInfo.InvariantCulture));
        return string.IsNullOrWhiteSpace(comment)?row:row+" "+comment.Trim();
    }

    private static string WorldMapSerializeConnection(WorldMapConnection c)
    {
        if(c==null)return string.Empty;
        static string F(float v)=>MathF.Round(v).ToString("0",CultureInfo.InvariantCulture);
        return "Connection: "+string.Join(",",
            c.RoomA??string.Empty,c.RoomB??string.Empty,
            F(c.PosA.X),F(c.PosA.Y),F(c.PosB.X),F(c.PosB.Y),
            Math.Clamp(c.DirA,0,3).ToString(CultureInfo.InvariantCulture),
            Math.Clamp(c.DirB,0,3).ToString(CultureInfo.InvariantCulture));
    }

    private static void WorldMapRefreshConnectionsFromTopology()
    {
        // Keep map-mode lines synchronized when a connection is edited in Layout mode after Map was
        // already initialized. This is intentionally event-driven; resolving shortcut geometry every
        // frame would make large regions needlessly expensive.
        if(!worldMapInitialized)return;
        WorldMapReadConnections();
    }

    private static bool WorldMapRewriteTxt()
    {
        if(string.IsNullOrWhiteSpace(worldMapPath)||!File.Exists(worldMapPath)){worldStatus="Save Map failed: map_XX.txt not found.";return false;}
        try
        {
            // Re-resolve live RoomExit slots with ShortcutMapper semantics so Save Map can repair
            // Connection rows written by older broken REX builds; authored rows remain the fallback.
            var savedConnections=WorldMapBuildTopologyConnections(worldMapConnections);
            string[] lines=File.ReadAllLines(worldMapPath);var output=new List<string>(lines.Length+16);var emitted=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int changed=0,removedConnectionRows=0;
            foreach(string raw in lines)
            {
                string body=raw;int ci=body.IndexOf("//",StringComparison.Ordinal);string comment=ci>=0?body[ci..]:string.Empty;if(ci>=0)body=body[..ci];
                int colon=body.IndexOf(':');string name=colon>0?body[..colon].Trim():string.Empty;
                if(colon>0&&name.Equals("Connection",StringComparison.OrdinalIgnoreCase))
                {
                    removedConnectionRows++;continue;
                }
                if(colon>0&&WorldTryParseMapEntry(body,out _))
                {
                    if(worldDeletedRooms.Contains(name)){changed++;continue;}
                    if(worldRoomByName.TryGetValue(name,out var room))
                    {
                        if(!room.HasMapPos){changed++;continue;}
                        string rebuilt=WorldMapSerializeRoomRow(room,comment);output.Add(rebuilt);emitted.Add(room.Name);if(!rebuilt.Equals(raw,StringComparison.Ordinal))changed++;continue;
                    }
                }
                output.Add(raw);
            }
            var missing=worldRooms.Where(r=>r.HasMapPos&&!emitted.Contains(r.Name)).OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ToList();
            if(missing.Count>0)
            {
                int insert=output.FindIndex(x=>x.TrimStart().StartsWith("Def_Mat:",StringComparison.OrdinalIgnoreCase)||x.TrimStart().StartsWith("SpawnMigrationStream:",StringComparison.OrdinalIgnoreCase));if(insert<0)insert=output.Count;
                foreach(var room in missing){output.Insert(insert++,WorldMapSerializeRoomRow(room));changed++;}
            }

            // Vanilla ordering is rooms -> Def_Mat -> Connection -> migration streams. Preserve every
            // unrelated/custom line, but put regenerated connections immediately before migration
            // stream records (or at EOF when none exist).
            int connectionInsert=output.FindIndex(x=>x.TrimStart().StartsWith("SpawnMigrationStream:",StringComparison.OrdinalIgnoreCase));
            if(connectionInsert<0)connectionInsert=output.Count;
            foreach(var c in savedConnections)
            {
                if(c==null||!worldRoomByName.TryGetValue(c.RoomA,out var a)||!worldRoomByName.TryGetValue(c.RoomB,out var b)||!WorldMapRoomAuthoredInSelectedMap(a)||!WorldMapRoomAuthoredInSelectedMap(b))continue;
                output.Insert(connectionInsert++,WorldMapSerializeConnection(c));
            }
            changed+=Math.Max(removedConnectionRows,savedConnections.Count);
            File.WriteAllLines(worldMapPath,output,new UTF8Encoding(false));
            worldMapConnections.Clear();worldMapConnections.AddRange(savedConnections);
            Log($"WORLD MAP txt saved {worldMapPath} rows={changed} mapped={worldRooms.Count(r=>r.HasMapPos)} connections={savedConnections.Count}");return true;
        }
        catch(Exception ex){worldStatus="Save Map txt failed: "+ex.Message;Log("WORLD MAP txt save failed: "+ex);return false;}
    }

    private static bool WorldMapBuildPackedPng(out int packedRooms,out int fallbackRooms,out WorldMapPackedLayout savedLayout)
    {
        savedLayout=null;packedRooms=fallbackRooms=0;if(string.IsNullOrWhiteSpace(worldMapPath))return false;
        string target=string.IsNullOrWhiteSpace(worldMapImagePath)?Path.ChangeExtension(worldMapPath,".png"):worldMapImagePath;
        try
        {
            using Bitmap output=WorldMapBuildPackedBitmapCurrent(false,out var layout,out packedRooms,out fallbackRooms);if(output==null||layout==null)return false;
            output.Save(target,ImageFormat.Png);savedLayout=WorldMapCloneLayout(layout);worldMapImagePath=target;worldMapImageMetaPath=WorldMapResolveImageMetaPath(target);
            var meta=new List<string>();
            foreach(var room in worldRooms.Where(WorldMapRoomRenderedInHud))
            {
                Rectangle r=WorldMapRoomCurrentPackedRect(room,layout);int unityY=layout.Height-(r.Y+r.Height);
                meta.Add($"{room.Name}: {r.X.ToString(CultureInfo.InvariantCulture)},{unityY.ToString(CultureInfo.InvariantCulture)},{r.Width.ToString(CultureInfo.InvariantCulture)},{r.Height.ToString(CultureInfo.InvariantCulture)}");
            }
            File.WriteAllLines(worldMapImageMetaPath,meta);return true;
        }
        catch(Exception ex){worldStatus="Save Map PNG failed: "+ex.Message;Log("WORLD MAP PNG save failed: "+ex);return false;}
    }

    private static void WorldSaveHudMap(bool clearUndoHistory=false)
    {
        WorldSmartMapFlushLearningCache(true);
        WorldMapEnsureInitialized();
        // Timeline-safe save: on a campaign timeline that has no map file yet, clone the resolved map
        // as map_<region>-<timeline>.txt (same as the game does at load) and save into that file.
        // Previously saving on a non-default timeline overwrote the shared map_XX.txt.
        string saveTimeline=WorldVisualTimeline();
        bool specificTimeline=!string.IsNullOrWhiteSpace(saveTimeline)&&!saveTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase)&&!saveTimeline.Equals("White",StringComparison.OrdinalIgnoreCase);
        if(specificTimeline&&!string.IsNullOrWhiteSpace(worldMapPath))
        {
            string dir=Path.GetDirectoryName(worldMapPath)??string.Empty,stem=Path.GetFileNameWithoutExtension(worldMapPath);
            string suffix="-"+saveTimeline;
            if(!stem.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))
            {
                string clone=Path.Combine(dir,stem+suffix+".txt");
                try
                {
                    if(!File.Exists(clone))File.Copy(worldMapPath,clone,true);
                    worldMapPath=clone;
                    worldMapImagePath=WorldMapResolveImagePath();worldMapImageMetaPath=WorldMapResolveImageMetaPath(worldMapImagePath);
                }
                catch(Exception ex)
                {
                    worldStatus="Save Map failed: could not create "+Path.GetFileName(clone)+": "+ex.Message;Log("WORLD MAP timeline clone failed: "+ex);
                    return;
                }
            }
        }
        bool repairPending=worldMapAuthoredOriginMismatch||worldMapRuntimeSizeMismatchRooms.Count>0;
        if(!worldDirtyMap&&!repairPending){worldStatus="Map has no unsaved edits.";return;}
        bool needPng=worldDirtyMapImage||repairPending;
        if(!WorldMapRewriteTxt())return;
        bool png=true;int packed=0,fallback=0;WorldMapPackedLayout savedLayout=null;
        if(needPng)png=WorldMapBuildPackedPng(out packed,out fallback,out savedLayout);
        if(needPng&&!png)
        {
            // TXT did save, but the in-game image is now stale. Keep the map dirty so Save Map can
            // be retried instead of silently accepting a half-written project.
            worldDirtyMap=true;worldDirtyMapImage=true;worldStatus="Map TXT saved, but packed PNG rebuild failed. Map remains unsaved/dirty; fix the error and Save Map again.";
            if(currentProject!=null)ProjectCaptureWorldFiles(true);return;
        }
        if(!WorldMapSavePaintAreas())
        {
            worldDirtyMap=true;worldDirtyMapImage=true;if(currentProject!=null)ProjectCaptureWorldFiles(true);return;
        }
        foreach(var room in worldRooms)if(room.HasMapPos){room.CanonMapPos=new Vector2(room.MapEditorPos.X,-room.MapEditorPos.Y);room.OriginalMapLayer=room.MapLayer;if(!room.HasDevMapPos){room.DevMapPos=room.CanonMapPos;room.HasDevMapPos=true;}}
        if(needPng&&savedLayout!=null)
        {
            worldMapAuthoredPreviewLayout=WorldMapCloneLayout(savedLayout);
            worldMapAuthoredOriginMismatch=false;worldMapAuthoredOriginDelta=Vector2.Zero;
            WorldMapClearProjectBrushAutosavePatches();
            // Explicit Save Map establishes a new authored baseline and clears history. Project
            // autosave must NOT do that: old undo snapshots still refer to the pre-action isolated
            // room texels, so keep those textures/modified-room markers alive until history is reset.
            if(clearUndoHistory)
            {
                // A saved PNG with paint areas is a final composite. Re-cropping room textures from it
                // would bake support-area pixels into room-local texels and make them move with rooms later.
                if(worldMapPaintAreas.Count==0)WorldMapCaptureSourceRoomTextures();
                worldMapBrushModifiedRooms.Clear();
            }
        }
        worldDirtyMap=false;worldDirtyMapImage=false;worldMapAutosavedRevision=worldMapEditRevision;worldMapRuntimeSizeMismatchRooms.Clear();WorldMapMarkLayerDisplaysDirty();WorldMapStoreCurrentDraft();
        if(clearUndoHistory){worldMapAutosavePreservedUndo=false;WorldClearUndoHistory();}
        else worldMapAutosavePreservedUndo=true;
        string undoSuffix=clearUndoHistory?" Undo history reset.":"";
        worldStatus=needPng?$"Saved map TXT + packed PNG ({packed} rooms, {fallback} geometry-fallback texture(s)).{undoSuffix}":$"Saved map TXT (Dev position/subregion only; packed PNG unchanged).{undoSuffix}";
        // Save Map is an explicit persistence boundary even though it no longer destroys undo. Keep
        // the project copy in sync exactly as before; history lifetime and project capture are separate.
        if(currentProject!=null){ProjectSyncExistingRegionMapPatch(currentProject,worldMapPath);ProjectCaptureWorldFiles(true);}
        WorldUndoRefreshBaselineAfterSave();
    }
}
