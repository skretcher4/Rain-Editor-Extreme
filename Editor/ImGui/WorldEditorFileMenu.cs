using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.366 - File > Add Room... can add an individual Rain World room to the current world,
    // or bootstrap a scratch world from the first room so a region can be authored from zero.
    // 0.3.365 - World Editor gets its first top menu next to Tabs. "Save World File to..."
    // exports the current authored world using Rain World's canonical world_<REGION>.txt name and
    // carries the region HUD-map files with it. editor-only sidecars are deliberately not exported.
    private static void DrawWorldFileMenu()
    {
        if(!RexImGui.BeginMenu("File"))return;
        if(RexImGui.MenuItem("Add Room..."))WorldAddRoomDialog();
        if(RexImGui.MenuItem("Add Gate TXT..."))WorldAddGateDialog();
        RexImGui.Separator();
        bool canSave=worldRooms.Count>0&&!string.IsNullOrWhiteSpace(worldFilePath)&&File.Exists(worldFilePath);
        if(RexImGui.MenuItem("Save World File to...",null,false,canSave))WorldSaveWorldFileToDialog();
        RexImGui.Separator();
        if(RexImGui.MenuItem("Preferences..."))showPreferences=true;
        ImGui.EndMenu();
    }

    private static bool WorldResolveSelectedRoomFile(string selectedPath,out string roomName,out string roomTxt,out string error)
    {
        roomName=roomTxt=error=string.Empty;
        try
        {
            if(string.IsNullOrWhiteSpace(selectedPath)||!File.Exists(selectedPath)){error="Selected room file does not exist.";return false;}
            string full=Path.GetFullPath(selectedPath);string stem=Path.GetFileNameWithoutExtension(full);
            if(stem.EndsWith("_settings",StringComparison.OrdinalIgnoreCase))
            {
                stem=stem[..^9];
                string geometry=FindCaseInsensitiveFile(Path.GetDirectoryName(full)??string.Empty,stem+".txt");
                if(string.IsNullOrWhiteSpace(geometry)||!File.Exists(geometry)){error=$"{Path.GetFileName(full)} is a room settings file, but {stem}.txt was not found beside it.";return false;}
                full=Path.GetFullPath(geometry);
            }
            if(stem.StartsWith("world_",StringComparison.OrdinalIgnoreCase)||stem.StartsWith("map_",StringComparison.OrdinalIgnoreCase)||stem.StartsWith("properties",StringComparison.OrdinalIgnoreCase))
            { error="Choose an individual room geometry TXT, not a world/map/properties file.";return false; }
            roomName=stem.Trim();roomTxt=full;
            if(roomName.Length==0){error="Could not determine the room name from the selected file.";return false;}
            return true;
        }
        catch(Exception ex){error=ex.Message;return false;}
    }

    private static string WorldCreateScratchWorld(string roomName,string roomDirectory)
    {
        string region=NormalizeRegionFromRoom(roomName);if(string.IsNullOrWhiteSpace(region))region="REGION";
        string scratchDir=Path.Combine(Path.GetTempPath(),"Rain_Editor_Xtreme","WorldScratch",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(scratchDir);
        string path=Path.Combine(scratchDir,$"world_{region.ToUpperInvariant()}.txt");
        File.WriteAllLines(path,new[]{"ROOMS","END ROOMS","","CREATURES","END CREATURES"});
        worldManualRoomDataRoot=roomDirectory??string.Empty;
        WorldLoad(path);
        return path;
    }

    private static Vector2 WorldSuggestedAddedRoomPosition(WorldRoom room)
    {
        if(worldRooms.Count==0)return Vector2.Zero;
        if(worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count)
        {
            WorldRoom selected=worldRooms[worldSelectedRoom];
            return selected.EditorPos+new Vector2(WorldRoomLogicalSize(selected).X+24f,0f);
        }
        float maxY=worldRooms.Max(r=>r.EditorPos.Y+WorldRoomLogicalSize(r).Y);
        return new Vector2(0f,maxY+28f);
    }

    private static void WorldAddRoomFromFile(string selectedPath)
    {
        WorldImportRoomFromFile(selectedPath,false,true,true,"file-menu");
    }

    private static void WorldApplyReplacementRoomMetadata(WorldRoom room,WorldRoom oldRoom,int newExitCount)
    {
        if(room==null||oldRoom==null)return;
        room.Flags=oldRoom.Flags;room.WorldSourcePrefix=oldRoom.WorldSourcePrefix;room.WorldSourceLineIndex=oldRoom.WorldSourceLineIndex;
        room.EditorPos=oldRoom.EditorPos;room.LayoutLayer=oldRoom.LayoutLayer;room.MapEditorPos=oldRoom.MapEditorPos;
        room.CanonMapPos=oldRoom.CanonMapPos;room.DevMapPos=oldRoom.DevMapPos;room.HasMapPos=oldRoom.HasMapPos;room.HasDevMapPos=oldRoom.HasDevMapPos;
        room.MapLayer=oldRoom.MapLayer;room.OriginalMapLayer=oldRoom.OriginalMapLayer;room.MapSubregion=oldRoom.MapSubregion;
        room.Connections.Clear();
        for(int i=0;i<newExitCount;i++)room.Connections.Add(i<oldRoom.Connections.Count?oldRoom.Connections[i]:"DISCONNECTED");
        room.AuthoredVariants.Clear();
        foreach(var v in oldRoom.AuthoredVariants)
        {
            if(v==null)continue;var con=new List<string>(newExitCount);
            for(int i=0;i<newExitCount;i++)con.Add(i<v.Connections.Count?v.Connections[i]:"DISCONNECTED");
            room.AuthoredVariants.Add(WorldCreateAuthoredVariant(v.SourcePrefix,v.SourceLineIndex,con,v.Flags));
        }
        if(room.AuthoredVariants.Count==0)room.AuthoredVariants.Add(WorldCreateAuthoredVariant(room.WorldSourcePrefix,room.WorldSourceLineIndex,room.Connections,room.Flags));
        room.ActiveAuthoredVariant=Math.Clamp(oldRoom.ActiveAuthoredVariant,0,room.AuthoredVariants.Count-1);
        room.HasActiveWorldVariant=oldRoom.HasActiveWorldVariant;
        WorldApplyActiveAuthoredVariant(room);
    }

    private static bool WorldImportRoomFromFile(string selectedPath,bool replaceExisting,bool pushUndo,bool saveProjectManifest,string operationTag)
    {
        if(!WorldResolveSelectedRoomFile(selectedPath,out string roomName,out string roomTxt,out string error))
        { worldStatus="Add Room failed: "+error;Log($"WORLD ROOM IMPORT rejected op={operationTag} path={selectedPath} error={error}");return false; }
        if(operationTag.Equals("render-copy",StringComparison.OrdinalIgnoreCase)&&currentProject!=null)
        {
            try
            {
                string stagedText=File.ReadAllText(roomTxt,System.Text.Encoding.UTF8);
                if(!ProjectLooksLikeAuthoringRoomText(stagedText))
                {
                    worldStatus=$"Render copy refused for {roomName}: staged source is runtime/invalid instead of authoring TXT.";
                    Log($"WORLD ROOM IMPORT refused runtime-as-authoring op={operationTag} name={roomName} path={roomTxt}");
                    return false;
                }
            }
            catch(Exception ex)
            {
                worldStatus=$"Render copy could not validate staged authoring TXT for {roomName}: {ex.Message}";
                Log($"WORLD ROOM IMPORT authoring validation failed op={operationTag} name={roomName} path={roomTxt} | {ex}");
                return false;
            }
        }

        WorldRoom replacementState=null;int replacementIndex=-1;bool replacementUndoPushed=false;
        bool dirtyConnectionsBefore=worldDirtyConnections;bool dirtyRoomBefore=worldDirtyConnectionRooms.Contains(roomName);
        try
        {
            WorldRoom replaceTarget=null;
            bool hasExistingForReplace=replaceExisting&&worldRoomByName.TryGetValue(roomName,out replaceTarget);
            if(replaceExisting&&pushUndo)
            {
                WorldPushDeleteRoomUndo(roomName,hasExistingForReplace?$"Replace room {roomName}":$"Import rendered room {roomName}");
                replacementUndoPushed=true;
            }
            if(hasExistingForReplace)
            {
                replacementIndex=worldRooms.IndexOf(replaceTarget);replacementState=WorldCloneRoomForUndo(replaceTarget);
                Log($"WORLD ROOM REPLACE begin op={operationTag} name={roomName} index={replacementIndex} oldTxt={replaceTarget.RoomTxtPath} newTxt={roomTxt} oldExits={replaceTarget.Connections.Count}");

                // Replace only the room payload/object. World topology, map placement, gate flags and
                // conditional/creature references belong to the room identity and are transplanted to
                // the freshly imported object below. Deleting those rows here creates a needless broken
                // intermediate world and was one source of .RE/world divergence during render-copy.
                if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
                {
                    ProjectClearRoomManifestData(currentProject,roomName);
                    ProjectDeleteRoomOwnedFiles(currentProject,roomName);
                }
                if(replacementIndex>=0&&replacementIndex<worldRooms.Count)worldRooms.RemoveAt(replacementIndex);
                else worldRooms.Remove(replaceTarget);
                worldRoomByName.Remove(roomName);worldDeletedRooms.Remove(roomName);
                WorldInvalidateRuntimeRenderedRoom(roomName);
                if(worldSelectedRoom>=worldRooms.Count)worldSelectedRoom=worldRooms.Count-1;
                Log($"WORLD ROOM REPLACE old-instance removed op={operationTag} name={roomName} remainingRooms={worldRooms.Count}");
            }

            string selectedRoomDir=Path.GetDirectoryName(roomTxt)??string.Empty;
            if(currentProject!=null)
            {
                // Manual Add Room may reuse an already-embedded source. A forced replacement must
                // consume the new staged/source file instead, otherwise the just-deleted payload can
                // be resurrected and the render copy never actually replaces the room.
                string projectSource=string.Empty;
                if(!replaceExisting&&ProjectTryGetRoomSource(roomName,out projectSource)&&File.Exists(projectSource))roomTxt=projectSource;
                else
                {
                    ProjectRegisterLevelSource(roomTxt,saveProjectManifest);
                    if(ProjectTryGetRoomSource(roomName,out projectSource)&&File.Exists(projectSource))roomTxt=projectSource;
                    // 2026-11-12 [global]: never copy the authoring source TXT straight into the
                    // runtime room folders (world/<region>-rooms). The game cannot parse authoring
                    // sources; only the official render exports valid runtime files there.
                }
            }
            string roomDir=Path.GetDirectoryName(roomTxt)??string.Empty;
            string[] previewDirs=new[]{selectedRoomDir,roomDir}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(worldRooms.Count==0&&(string.IsNullOrWhiteSpace(worldFilePath)||!File.Exists(worldFilePath)))
            {
                try{WorldCreateScratchWorld(roomName,roomDir);}
                catch(Exception ex){throw new IOException("creating scratch world: "+ex.Message,ex);}
            }
            if(!replaceExisting&&worldRoomByName.TryGetValue(roomName,out WorldRoom existing))
            {
                if(pushUndo)WorldPushUndo($"Refresh room data {roomName}");
                existing.RoomTxtPath=roomTxt;
                var roots=WorldAssetRoots(worldFilePath).ToArray();
                existing.PreviewPath=WorldFindRoomAsset(previewDirs,roots,roomName,true);
                WorldPrimeGeometryMetadata(existing);
                worldSelectedRoom=worldRooms.IndexOf(existing);worldSearch=string.Empty;worldFitPending=true;
                worldStatus=$"{roomName} is already in this world; refreshed its room data from {Path.GetFileName(roomTxt)}.";
                Log($"WORLD ROOM IMPORT refreshed op={operationTag} name={roomName} txt={roomTxt}");
                return true;
            }

            var room=new WorldRoom
            {
                Name=roomName,RoomTxtPath=roomTxt,WorldSourceLineIndex=-1,WorldSourcePrefix=string.Empty,
                LayoutLayer=worldLayoutLayer>0?Math.Clamp(worldLayoutLayer,1,worldLayoutLayerCount):1
            };
            var assetRoots=WorldAssetRoots(worldFilePath).ToArray();
            room.PreviewPath=WorldFindRoomAsset(previewDirs,assetRoots,roomName,true);
            WorldPrimeGeometryMetadata(room);
            int exits=Math.Max(room.ExitNodeTiles.Count,room.ExitShortcutTiles.Count);
            if(replacementState!=null)WorldApplyReplacementRoomMetadata(room,replacementState,exits);
            else
            {
                for(int i=0;i<exits;i++)room.Connections.Add("DISCONNECTED");
                room.AuthoredVariants.Add(WorldCreateAuthoredVariant(string.Empty,-1,room.Connections,room.Flags));WorldApplyActiveAuthoredVariant(room);
                room.EditorPos=WorldSuggestedAddedRoomPosition(room);
                if(pushUndo&&!replaceExisting)WorldPushUndo($"Add room {room.Name}");
            }

            if(replacementState!=null&&replacementIndex>=0&&replacementIndex<=worldRooms.Count)worldRooms.Insert(replacementIndex,room);
            else worldRooms.Add(room);
            worldRoomByName[room.Name]=room;worldSelectedRoom=worldRooms.IndexOf(room);worldSearch=string.Empty;worldFitPending=true;

            if(replacementState==null)
            {
                worldNewRoomHighlights.Add(room.Name);
                worldDirtyConnections=true;worldDirtyConnectionRooms.Add(room.Name);WorldMarkLayoutDirty();
            }
            else
            {
                bool exitShapeChanged=replacementState.Connections.Count!=exits;
                worldDirtyConnections=dirtyConnectionsBefore||exitShapeChanged;
                if(dirtyRoomBefore||exitShapeChanged)worldDirtyConnectionRooms.Add(room.Name);else worldDirtyConnectionRooms.Remove(room.Name);
                if(exitShapeChanged)Log($"WORLD ROOM REPLACE exit-count changed op={operationTag} name={roomName} old={replacementState.Connections.Count} new={exits}; preserved matching slots and filled new slots DISCONNECTED");
            }
            WorldCancelConnectionEdit();WorldCancelConditionalTargetPick("");WorldInvalidateRuntimeRenderedRoom(roomName);
            string region=NormalizeRegionFromRoom(room.Name);string mismatch=!string.IsNullOrWhiteSpace(worldRegion)&&!string.IsNullOrWhiteSpace(region)&&!region.Equals(worldRegion,StringComparison.OrdinalIgnoreCase)?$" Warning: room prefix is {region}, current world is {worldRegion}.":"";
            worldStatus=replacementState!=null
                ?$"Replaced {room.Name} from {Path.GetFileName(selectedPath)} using a fresh room import. Ctrl+Z restores the previous room; Ctrl+R reapplies the replacement.{mismatch}"
                :currentProject!=null
                    ?$"Added {room.Name} with {exits} exit slot(s), initially DISCONNECTED. Project autosaves the ROOMS row after the action. Run Official Render to export runtime files (TXT + camera PNGs) into the mod folder.{mismatch}"
                    :$"Added {room.Name} with {exits} exit slot(s), initially DISCONNECTED. Save World / Save World File to writes the ROOMS row.{mismatch}";
            Log($"WORLD ROOM IMPORT committed op={operationTag} name={room.Name} txt={room.RoomTxtPath} exits={exits} replaced={replacementState!=null} world={worldFilePath}");
            return true;
        }
        catch(Exception ex)
        {
            Log($"WORLD ROOM IMPORT failed op={operationTag} name={roomName} path={selectedPath} replace={replacementState!=null} | {ex}");
            if(replacementUndoPushed)
            {
                try
                {
                    if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)ProjectDeleteRoomOwnedFiles(currentProject,roomName);
                    WorldUndo();worldRedoHistory.Clear();
                    Log($"WORLD ROOM REPLACE rollback complete op={operationTag} name={roomName}");
                }
                catch(Exception rollbackEx){Log($"WORLD ROOM REPLACE rollback failed op={operationTag} name={roomName} | {rollbackEx}");}
            }
            worldStatus="Add/replace room failed: "+ex.Message;return false;
        }
    }

    private static void WorldAddRoomDialog()
    {
        string initial=!string.IsNullOrWhiteSpace(worldManualRoomDataRoot)&&Directory.Exists(worldManualRoomDataRoot)?worldManualRoomDataRoot:Path.GetDirectoryName(core?.Document?.FilePath??string.Empty)??string.Empty;
        RexOpenFilePicker("Add individual Rain World room",initial,new[]{".txt"},WorldAddRoomFromFile);
    }

    private static string WorldCanonicalExportRegion()
    {
        string region=(worldRegion??string.Empty).Trim();
        if(string.IsNullOrWhiteSpace(region)&&worldRooms.Count>0)region=NormalizeRegionFromRoom(worldRooms[0].Name);
        region=Regex.Replace(region,@"[^A-Za-z0-9_]",string.Empty);
        if(string.IsNullOrWhiteSpace(region))region="REGION";
        return region.ToUpperInvariant();
    }

    private static string WorldExportMarker(string raw)
    {
        string line=raw??string.Empty;int ci=line.IndexOf("//",StringComparison.Ordinal);if(ci>=0)line=line[..ci];
        return line.Trim().Replace(" ",string.Empty).Replace("\t",string.Empty).ToUpperInvariant();
    }

    private static bool WorldTryFindSection(List<string> lines,string startMarker,string endMarker,out int start,out int end)
    {
        start=end=-1;if(lines==null)return false;
        for(int i=0;i<lines.Count;i++)
        {
            string m=WorldExportMarker(lines[i]);
            if(start<0&&m==startMarker){start=i;continue;}
            if(start>=0&&m==endMarker){end=i;return true;}
        }
        return false;
    }

    private static List<string> WorldBuildExportWorldLines()
    {
        var output=File.ReadAllLines(worldFilePath).ToList();
        // When editing an installed/base world, Creatures can intentionally come from mergedmods.
        // Export the effective CREATURES block into the chosen standalone world file so the file the
        // user saves is what the World Editor is actually showing, rather than silently losing den edits.
        string creatureFile=WorldCreatureDataFile();
        if(string.IsNullOrWhiteSpace(creatureFile)||!File.Exists(creatureFile)||
           Path.GetFullPath(creatureFile).Equals(Path.GetFullPath(worldFilePath),StringComparison.OrdinalIgnoreCase))return output;
        try
        {
            var source=File.ReadAllLines(creatureFile).ToList();
            if(!WorldTryFindSection(source,"CREATURES","ENDCREATURES",out int ss,out int se))return output;
            var block=source.GetRange(ss,se-ss+1);
            if(WorldTryFindSection(output,"CREATURES","ENDCREATURES",out int ds,out int de))
            {
                output.RemoveRange(ds,de-ds+1);output.InsertRange(ds,block);
            }
            else
            {
                int insert=output.FindIndex(x=>WorldExportMarker(x)=="ENDROOMS");
                insert=insert>=0?insert+1:output.Count;
                if(insert>0&&insert<=output.Count&&output[insert-1].Length>0)block.Insert(0,string.Empty);
                output.InsertRange(insert,block);
            }
        }
        catch(Exception ex){Log("WORLD export effective CREATURES merge skipped: "+ex.Message);}
        return output;
    }

    private static bool WorldFlushGameFileEditsForExport()
    {
        if(worldDirtyConnections&&!WorldSaveConnections())return false;
        if(worldDirtyConditionalLinks&&!WorldSaveConditionalLinks())return false;
        if(worldDirtyCreatures)
        {
            WorldSaveCreatureChanges();
            if(worldDirtyCreatures){worldStatus="Save World File to failed: creature edits could not be saved.";return false;}
        }
        if(worldDirtyMap)
        {
            WorldSaveHudMap();
            if(worldDirtyMap){worldStatus="Save World File to failed: map edits could not be saved.";return false;}
        }
        // Layout/layer organization is editor-only. Save its sidecar for the current project so the
        // editor state is not left dirty, but do not copy that sidecar into the Rain World export.
        if(worldDirtyLayout)WorldSaveLayout();
        return true;
    }

    private static IEnumerable<string> WorldRegionMapFilesForExport(string sourceDir)
    {
        if(string.IsNullOrWhiteSpace(sourceDir)||!Directory.Exists(sourceDir))yield break;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string f in Directory.EnumerateFiles(sourceDir))
        {
            string name=Path.GetFileName(f);
            bool mapTxtOrPng=(name.StartsWith("map_",StringComparison.OrdinalIgnoreCase)&&
                              (name.EndsWith(".txt",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".png",StringComparison.OrdinalIgnoreCase)));
            bool properties=name.StartsWith("properties",StringComparison.OrdinalIgnoreCase)&&name.EndsWith(".txt",StringComparison.OrdinalIgnoreCase);
            if((mapTxtOrPng||properties)&&seen.Add(Path.GetFullPath(f)))yield return f;
        }
        // Ensure lazily-created/current map outputs are included even if a custom path/name escaped
        // the normal enumeration for some modded setup.
        foreach(string f in new[]{worldMapPath,worldMapImagePath,worldMapImageMetaPath})
            if(!string.IsNullOrWhiteSpace(f)&&File.Exists(f)&&seen.Add(Path.GetFullPath(f)))yield return f;
    }

    private static void WorldSaveWorldFileToDialog()
    {
        if(worldRooms.Count==0||string.IsNullOrWhiteSpace(worldFilePath)||!File.Exists(worldFilePath))return;
        RexFolderPicker("Choose Rain World region export folder",Path.GetDirectoryName(worldFilePath)??string.Empty,WorldSaveWorldFilesToDirectory);
    }

    private static void WorldSaveWorldFilesToDirectory(string selectedPath)
    {
        if(string.IsNullOrWhiteSpace(selectedPath))return;
        try
        {
            if(!WorldFlushGameFileEditsForExport())return;
            string destinationDir=Path.GetFullPath(selectedPath);Directory.CreateDirectory(destinationDir);
            string region=WorldCanonicalExportRegion();
            string destinationWorld=Path.Combine(destinationDir,$"world_{region}.txt");
            File.WriteAllLines(destinationWorld,WorldBuildExportWorldLines());

            int mapFiles=0;string sourceDir=Path.GetDirectoryName(worldFilePath)??string.Empty;
            foreach(string src in WorldRegionMapFilesForExport(sourceDir))
            {
                string dst=Path.Combine(destinationDir,Path.GetFileName(src));
                mapFiles++;
                if(Path.GetFullPath(src).Equals(Path.GetFullPath(dst),StringComparison.OrdinalIgnoreCase))continue;
                File.Copy(src,dst,true);
            }
            worldStatus=$"Saved Rain World region files to {destinationDir}: {Path.GetFileName(destinationWorld)} + {mapFiles} map/properties file(s).";
            Log($"WORLD export save-to dir={destinationDir} world={Path.GetFileName(destinationWorld)} mapFiles={mapFiles}");
        }
        catch(Exception ex){worldStatus="Save World File to failed: "+ex.Message;Log("WORLD Save World File to failed: "+ex);}
    }

}
