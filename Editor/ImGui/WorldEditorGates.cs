using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.635 - Gate discovery is strict GATE_A_B only; auto-cleans bogus GATE_A_B_settings rooms/locks/project entries written by 0.3.634.
    // 0.3.634 - Project gate reconciliation detects GATE_A_B from every project entry path and repairs both region worlds, flags, lock metadata and project feature state.
    // 0.3.631 - Region-local gate rows are normalized from the current world itself; unresolved foreign targets cannot leak into a gate row.
    // 0.3.630 - Gate connection rows are region-local; exact counterpart leaks are repaired without prefix guessing.
    // 0.3.623 - Runtime ShortcutData.destNode is authoritative on BOTH ends of a connection.
    // 0.3.622 - Gate Layout connection markers use the generated runtime room's ShortcutData.destNode
    // slot map; proven opposite-region slots are protected from local Connect-to edits.
    // 0.3.373 - Gates are explicit World Editor entities. Rain World still receives the normal
    // ROOMS row + GATE flag; Rain Editor Xtreme adds authoring knowledge and safe project-side lock editing.
    private static int worldGateConfigRoomIndex=-1;
    private static bool worldGateConfigPending;
    private static string worldGateRegionA=string.Empty,worldGateRegionB=string.Empty;
    private static string worldGateRequirementA="1",worldGateRequirementB="1";
    private static bool worldGateVisualKarma;
    private static string worldGateConfigStatus=string.Empty;

    private static bool WorldIsGate(WorldRoom room)
    {
        if(room==null)return false;
        // ROOM_settings.txt is auxiliary RoomSettings data, never a world room. 0.3.634 accepted
        // any GATE_* prefix and could subsequently stamp these accidental rows with : GATE.
        if(WorldGateIsAuxiliarySettingsName(room.Name))return false;
        if(WorldGateTryParseCanonicalName(room.Name,out _,out _))return true;
        return (room.Flags??string.Empty).Split(':',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Any(x=>x.Equals("GATE",StringComparison.OrdinalIgnoreCase));
    }

    private static void WorldEnsureGateFlag(WorldRoom room)
    {
        if(room==null)return;
        var tags=(room.Flags??string.Empty).Split(':',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).ToList();
        if(!tags.Any(x=>x.Equals("GATE",StringComparison.OrdinalIgnoreCase)))tags.Insert(0,"GATE");
        room.Flags=string.Join(" : ",tags);
    }

    private static void WorldRemoveGateFlag(WorldRoom room)
    {
        if(room==null)return;
        var tags=(room.Flags??string.Empty).Split(':',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Where(x=>!x.Equals("GATE",StringComparison.OrdinalIgnoreCase)).ToList();
        room.Flags=string.Join(" : ",tags);
    }

    private static string WorldGateNormalizeRegion(string s)
    {
        s=Regex.Replace((s??string.Empty).ToUpperInvariant(),@"[^A-Z0-9]",string.Empty);if(s.Length>8)s=s[..8];return s;
    }

    private static bool WorldGateTryParseCanonicalName(string name,out string a,out string b)
    {
        a=b=string.Empty;string stem=Path.GetFileNameWithoutExtension((name??string.Empty).Trim());
        string[] p=stem.Split('_',StringSplitOptions.RemoveEmptyEntries);
        // Canonical Rain World gate room names are exactly GATE_<regionA>_<regionB>. Never accept
        // GATE_A_B_settings, GATE_A_B_settings-Timeline, lightmaps or any other sidecar stem.
        if(p.Length!=3||!p[0].Equals("GATE",StringComparison.OrdinalIgnoreCase))return false;
        a=WorldGateNormalizeRegion(p[1]);b=WorldGateNormalizeRegion(p[2]);
        if(a.Length<2||b.Length<2||a.Equals(b,StringComparison.OrdinalIgnoreCase)){a=b=string.Empty;return false;}
        return true;
    }

    private static bool WorldGateIsAuxiliarySettingsName(string name)
    {
        string stem=Path.GetFileNameWithoutExtension((name??string.Empty).Trim());if(stem.Length==0)return false;
        int at=stem.IndexOf("_settings",StringComparison.OrdinalIgnoreCase);if(at<=0)return false;
        string suffix=stem[at..];if(!suffix.Equals("_settings",StringComparison.OrdinalIgnoreCase)&&!suffix.StartsWith("_settings-",StringComparison.OrdinalIgnoreCase))return false;
        return WorldGateTryParseCanonicalName(stem[..at],out _,out _);
    }

    private static void WorldGateParseName(string name,out string a,out string b)
    {
        if(!WorldGateTryParseCanonicalName(name,out a,out b))a=b=string.Empty;
    }


    // RoomExit connection slots are runtime identities, not visual/editor identities. ShortcutMapper
    // maps each physical ShortcutEntrance to ShortcutData.destNode and ShortcutHandler indexes
    // AbstractRoom.connections[destNode]. 0.3.622 applied that rule only to gates; that still allowed
    // the NORMAL room on the other side of a gate to author a different slot than Rain World loads.
    // Keep authoring geometry for editing, but use the generated/runtime TXT as the slot authority for
    // every room whenever one can be resolved through Rain World's own room-file search layout.
    private static bool WorldLooksLikeRuntimeRoomTxt(string path)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return false;
            using var sr=new StreamReader(path,Encoding.UTF8,true,4096);
            string line;
            while((line=sr.ReadLine())!=null)
            {
                line=line.TrimStart();if(line.Length==0)continue;
                // REX/Rained authoring sources begin with [#...]. Rendered Rain World room TXT does not.
                return !line.StartsWith("[",StringComparison.Ordinal);
            }
        }
        catch{}
        return false;
    }

    private static string WorldFindRuntimeConnectionRoomTxt(WorldRoom room)
    {
        if(room==null||string.IsNullOrWhiteSpace(room.Name))return string.Empty;
        var candidates=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddFile(string f)
        {
            if(string.IsNullOrWhiteSpace(f))return;
            try{if(File.Exists(f)){f=Path.GetFullPath(f);if(seen.Add(f))candidates.Add(f);}}catch{}
        }
        void AddDir(string dir)
        {
            if(string.IsNullOrWhiteSpace(dir))return;
            try{AddFile(FindCaseInsensitiveFile(dir,room.Name+".txt"));}catch{}
        }
        void AddRoot(string root,string region)
        {
            if(string.IsNullOrWhiteSpace(root))return;
            try
            {
                // Match WorldLoader.FindRoomFile: <REGION>-Rooms, Gates, gate_shelters, Levels.
                if(!string.IsNullOrWhiteSpace(region))AddFile(WorldResolveRelativeCaseInsensitive(root,Path.Combine("World",region+"-Rooms",room.Name+".txt")));
                AddFile(WorldResolveRelativeCaseInsensitive(root,Path.Combine("World","Gates",room.Name+".txt")));
                AddFile(WorldResolveRelativeCaseInsensitive(root,Path.Combine("World","Gates","gate_shelters",room.Name+".txt")));
                AddFile(WorldResolveRelativeCaseInsensitive(root,Path.Combine("Levels",room.Name+".txt")));
            }
            catch{}
        }

        bool gate=WorldIsGate(room);
        string region=NormalizeRegionFromRoom(room.Name);
        if(gate)
        {
            // GATE_CC_DT is loaded from World/Gates, not from a guessed GATE-Rooms directory.
            string a,b;WorldGateParseName(room.Name,out a,out b);
            string active=WorldGateNormalizeRegion(worldRegion);
            if(active.Equals(a,StringComparison.OrdinalIgnoreCase)||active.Equals(b,StringComparison.OrdinalIgnoreCase))region=active;
        }

        // The active project/mod is always higher priority than an installed vanilla/merged fallback.
        try
        {
            if(currentProject!=null)
            {
                ProjectEnsureCanonicalPaths(currentProject);
                if(gate)AddDir(ProjectCurrentGateFolder());
                else
                {
                    string acr=ProjectRegionAcronymFromRoomName(room.Name,string.IsNullOrWhiteSpace(worldRegion)?currentProject.Acronym:worldRegion);
                    AddDir(ProjectRuntimeRoomFolder(currentProject,acr));
                    AddDir(currentProject.RoomFolder);
                }
            }
        }
        catch{}
        try
        {
            string root=ProjectFindModRootFromWorldPath(worldFilePath);
            if(!string.IsNullOrWhiteSpace(root))
            {
                if(gate)
                {
                    AddDir(Path.Combine(root,"world","gates"));
                    AddDir(Path.Combine(root,"modify","world","gates"));
                }
                else
                {
                    AddDir(Path.Combine(root,"world",region+"-rooms"));
                    AddDir(Path.Combine(root,"modify","world",region+"-rooms"));
                    AddDir(Path.Combine(root,"levels"));
                }
            }
        }
        catch{}

        // A selected standalone/mod world often sits at <root>/world/XX/world_XX.txt. Probe its
        // sibling runtime folders before broad installed asset roots so another mod cannot steal the slot map.
        try
        {
            string regionDir=Path.GetDirectoryName(worldFilePath)??string.Empty;
            DirectoryInfo d=string.IsNullOrWhiteSpace(regionDir)?null:new DirectoryInfo(regionDir);
            if(d?.Parent!=null&&d.Parent.Name.Equals("world",StringComparison.OrdinalIgnoreCase))
            {
                if(gate)AddDir(Path.Combine(d.Parent.FullName,"gates"));
                else AddDir(Path.Combine(d.Parent.FullName,region+"-rooms"));
                if(d.Parent.Parent!=null)AddDir(Path.Combine(d.Parent.Parent.FullName,"levels"));
            }
        }
        catch{}

        // Last fallback: all roots already discovered by the World Editor. Keep their existing order;
        // it puts the selected workspace/StreamingAssets roots ahead of unrelated shallow fallbacks.
        try{foreach(string root in WorldAssetRoots(worldFilePath))AddRoot(root,region);}catch{}

        foreach(string f in candidates)if(WorldLooksLikeRuntimeRoomTxt(f))return f;
        return string.Empty;
    }

    private static bool WorldTryApplyRuntimeConnectionMetadata(WorldRoom room)
    {
        if(room==null||room.GeometryRuntimeFormat)return false;
        string runtimePath=WorldFindRuntimeConnectionRoomTxt(room);if(string.IsNullOrWhiteSpace(runtimePath))return false;
        try
        {
            var runtimeRoom=new WorldRoom{Name=room.Name,RoomTxtPath=runtimePath};
            ParsedGeometry runtimeGeometry=WorldLoadRoomGeometry(runtimeRoom);
            if(!runtimeRoom.GeometryRuntimeFormat)return false;
            runtimeRoom.GeometryWidth=runtimeGeometry.Width;runtimeRoom.GeometryHeight=runtimeGeometry.Height;
            WorldRefreshExitShortcutMetadata(runtimeRoom,runtimeGeometry);
            if(runtimeRoom.ExitNodeTiles.Count==0)return false;

            int rw=Math.Max(1,runtimeRoom.RuntimeRoomWidth>0?runtimeRoom.RuntimeRoomWidth:runtimeGeometry.Width);
            int rh=Math.Max(1,runtimeRoom.RuntimeRoomHeight>0?runtimeRoom.RuntimeRoomHeight:runtimeGeometry.Height);
            if(room.RuntimeRoomWidth>0&&room.RuntimeRoomHeight>0&&(room.RuntimeRoomWidth!=rw||room.RuntimeRoomHeight!=rh))
            {
                Log($"WORLD runtime slot map skipped {room.Name}: runtime={rw}x{rh} sourceCrop={room.RuntimeRoomWidth}x{room.RuntimeRoomHeight} path={runtimePath}");
                return false;
            }

            var nodes=new List<Vector2>(runtimeRoom.ExitNodeTiles.Count);
            var entrances=new List<Vector2>(runtimeRoom.ExitShortcutTiles.Count);
            Vector2 ToSource(Vector2 t)
            {
                if(float.IsNaN(t.X)||float.IsNaN(t.Y))return t;
                return new Vector2(room.RuntimeBufferLeft+t.X,room.RuntimeBufferTop+(rh-1f-t.Y));
            }
            foreach(Vector2 t in runtimeRoom.ExitNodeTiles)nodes.Add(ToSource(t));
            foreach(Vector2 t in runtimeRoom.ExitShortcutTiles)entrances.Add(ToSource(t));
            bool InSource(Vector2 t)=>float.IsNaN(t.X)||float.IsNaN(t.Y)||(t.X>=0&&t.Y>=0&&t.X<room.GeometryWidth&&t.Y<room.GeometryHeight);
            if(nodes.Any(t=>!InSource(t))||entrances.Any(t=>!InSource(t)))
            {
                Log($"WORLD runtime slot map skipped {room.Name}: converted node outside authoring canvas path={runtimePath}");
                return false;
            }

            room.ExitNodeTiles.Clear();room.ExitNodeTiles.AddRange(nodes);
            room.ExitShortcutTiles.Clear();room.ExitShortcutTiles.AddRange(entrances);
            Log($"WORLD runtime slot map {room.Name}: exits={nodes.Count} runtime={runtimePath} (ShortcutData.destNode authority)");
            return true;
        }
        catch(Exception ex){Log($"WORLD runtime slot map failed {room.Name}: {ex.Message}");return false;}
    }

    // A region gate is represented by the same physical room in both region world files. A slot
    // which is DISCONNECTED in the current world but connected in the opposite region belongs to
    // that opposite side of the gate. Protect only slots proven foreign; unknown custom slots stay
    // editable instead of being guessed from GATE_A_B name order (official gates use both orders).
    private static readonly Dictionary<string,HashSet<int>> worldGateForeignSlotCache=new(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> WorldGateCounterpartWorldCandidates(string region)
    {
        var result=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path)
        {
            if(string.IsNullOrWhiteSpace(path))return;
            try{path=Path.GetFullPath(path);if(File.Exists(path)&&seen.Add(path))result.Add(path);}catch{}
        }
        if(currentProject!=null)
        {
            // The counterpart may be the project's primary world or an added world. Older code
            // only checked ProjectWorlds (the added-world dictionary), so ownership detection could
            // work DT->CC but fail CC->DT when DT was the project's primary region.
            try
            {
                string primary=ProjectCanonicalWorldPath(currentProject);
                if(!string.IsNullOrWhiteSpace(primary)&&WorldAcronymFromWorldFile(primary).Equals(region,StringComparison.OrdinalIgnoreCase))Add(primary);
            }
            catch{}
            if(currentProject.ProjectWorlds.TryGetValue(region,out string projectWorld))Add(projectWorld);
            try
            {
                if(!string.IsNullOrWhiteSpace(currentProject.Root))
                {
                    Add(ProjectAuthoringWorldPath(currentProject,region));
                    Add(Path.Combine(currentProject.Root,"world",region,"world_"+region+".txt"));
                }
            }
            catch{}
        }
        try
        {
            string root=ProjectFindModRootFromWorldPath(worldFilePath);
            if(!string.IsNullOrWhiteSpace(root))Add(Path.Combine(root,"world",region,"world_"+region+".txt"));
        }
        catch{}
        // Only fall back to canonical installed/bundled counterpart data when the currently
        // opened world is itself canonical. A mod can legitimately reuse an official GATE_* name
        // with different geometry/slots; base-game ownership would then be false evidence.
        bool canonicalContext=WorldIsBundledCanonicalWorldPath(worldFilePath);
        try
        {
            string installed=WorldInstalledWorldRoot();
            if(!string.IsNullOrWhiteSpace(installed)&&!string.IsNullOrWhiteSpace(worldFilePath))
            {
                string ir=Path.GetFullPath(installed).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
                string wf=Path.GetFullPath(worldFilePath);if(wf.StartsWith(ir,StringComparison.OrdinalIgnoreCase))canonicalContext=true;
            }
            if(canonicalContext&&!string.IsNullOrWhiteSpace(installed))Add(Path.Combine(installed,region,"world_"+region+".txt"));
        }
        catch{}
        if(canonicalContext)try
        {
            string bundled=WorldBundledWorldRoot();
            if(!string.IsNullOrWhiteSpace(bundled))
            {
                Add(Path.Combine(bundled,"Downpour","world_"+region+".txt"));
                Add(Path.Combine(bundled,"world_"+region+".txt"));
            }
        }
        catch{}
        return result;
    }

    private static bool WorldGateTryReadActiveConnections(string path,string gateName,out List<string> connections)
    {
        connections=null;
        try
        {
            bool inRooms=false;
            foreach(string raw0 in File.ReadLines(path))
            {
                string line=raw0??string.Empty;int comment=line.IndexOf("//",StringComparison.Ordinal);if(comment>=0)line=line[..comment];line=line.Trim();if(line.Length==0)continue;
                string marker=line.Replace(" ","").Replace("\t","").ToUpperInvariant();
                if(marker=="ROOMS"){inRooms=true;continue;}if(marker=="ENDROOMS"||marker=="ENDROOM"){inRooms=false;continue;}if(!inRooms)continue;
                string core=line;string prefix=WorldTakePreprocessorPrefix(ref core,out _);if(!WorldTimelineSourceVisibleForVisual(prefix))continue;
                string[] parts=core.Split(':');if(parts.Length<2||!parts[0].Trim().Equals(gateName,StringComparison.OrdinalIgnoreCase))continue;
                connections=parts[1].Split(',').Select(x=>x.Trim()).ToList();return true;
            }
        }
        catch{}
        return false;
    }

    private static bool WorldGateTryGetCounterpartConnections(WorldRoom room,out string currentRegion,out string otherRegion,out string sourcePath,out List<string> connections)
    {
        currentRegion=WorldGateNormalizeRegion(worldRegion);otherRegion=string.Empty;sourcePath=string.Empty;connections=null;
        if(room==null||!WorldIsGate(room))return false;
        WorldGateParseName(room.Name,out string a,out string b);
        if(currentRegion.Length==0||(!currentRegion.Equals(a,StringComparison.OrdinalIgnoreCase)&&!currentRegion.Equals(b,StringComparison.OrdinalIgnoreCase)))return false;
        otherRegion=currentRegion.Equals(a,StringComparison.OrdinalIgnoreCase)?b:a;if(otherRegion.Length==0)return false;
        foreach(string wf in WorldGateCounterpartWorldCandidates(otherRegion))
        {
            if(!WorldGateTryReadActiveConnections(wf,room.Name,out List<string> opposite))continue;
            sourcePath=wf;connections=opposite;return true;
        }
        return false;
    }

    // A gate row is resolved by WorldLoader only against rooms present in the CURRENT world file.
    // Any non-DISCONNECTED target that is absent from this world therefore resolves to -1 at runtime.
    // Older REX builds could carry a connection from another opened region into the current gate
    // (for example CC_L01 inside World_DT). Normalize that directly from the current world model so
    // correctness never depends on locating a counterpart World_XX.txt on disk. This is equivalent to
    // Rain World's own result (-1), but preserves the authored door slot explicitly as DISCONNECTED.
    private static int WorldGateRepairNonLocalConnections(WorldRoom room,bool markDirty)
    {
        if(room==null||!WorldIsGate(room))return 0;
        int changed=0;
        for(int i=0;i<room.Connections.Count;i++)
        {
            string target=(room.Connections[i]??string.Empty).Trim();
            if(target.Length==0||target.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||target.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase))continue;
            if(worldRoomByName.ContainsKey(target))continue;
            room.Connections[i]="DISCONNECTED";changed++;
            Log($"WORLD gate non-local target repaired {room.Name}[{i}] {target} -> DISCONNECTED current={worldRegion}");
        }
        if(changed>0)
        {
            WorldSyncActiveAuthoredVariantFromRoom(room);
            if(markDirty){worldDirtyConnections=true;worldDirtyConnectionRooms.Add(room.Name);}
        }
        return changed;
    }

    // A GATE_A_B is authored independently in world_A and world_B. The same physical room therefore
    // has two region-local connection arrays; a target authored in the counterpart world must never
    // leak into the current world's row. Older REX builds could copy the counterpart target into the
    // same slot (for example CC_L01 into World_DT). Only repair a slot when the proof is exact: the
    // current target equals the counterpart world's target for that same slot AND that target is not
    // a room in the current world. This stays global/custom-region safe and avoids prefix guessing.
    private static int WorldGateRepairLeakedCounterpartConnections(WorldRoom room,bool markDirty)
    {
        if(room==null||!WorldIsGate(room))return 0;
        if(!WorldGateTryGetCounterpartConnections(room,out string current,out string other,out string source,out List<string> opposite)||opposite==null)return 0;
        int changed=0,limit=Math.Min(room.Connections.Count,opposite.Count);
        for(int i=0;i<limit;i++)
        {
            string mine=(room.Connections[i]??string.Empty).Trim();
            string theirs=(opposite[i]??string.Empty).Trim();
            if(mine.Length==0||mine.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||mine.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase))continue;
            if(theirs.Length==0||theirs.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||theirs.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase))continue;
            if(!mine.Equals(theirs,StringComparison.OrdinalIgnoreCase))continue;
            if(worldRoomByName.ContainsKey(mine))continue;
            room.Connections[i]="DISCONNECTED";changed++;
            Log($"WORLD gate cross-world leak repaired {room.Name}[{i}] {mine} -> DISCONNECTED current={current} counterpart={other} source={source}");
        }
        if(changed>0)
        {
            WorldSyncActiveAuthoredVariantFromRoom(room);
            if(markDirty){worldDirtyConnections=true;worldDirtyConnectionRooms.Add(room.Name);}
        }
        return changed;
    }

    private static HashSet<int> WorldGateForeignSlots(WorldRoom room)
    {
        var none=new HashSet<int>();if(room==null||!WorldIsGate(room))return none;
        if(!WorldGateTryGetCounterpartConnections(room,out string current,out string other,out string source,out List<string> opposite)||opposite==null)return none;
        string key=(worldFilePath??string.Empty)+"|"+WorldVisualTimeline()+"|"+current+"|"+room.Name;
        if(worldGateForeignSlotCache.TryGetValue(key,out var cached))return cached;
        var result=new HashSet<int>();
        for(int i=0;i<opposite.Count;i++)
        {
            string c=(opposite[i]??string.Empty).Trim();
            if(c.Length>0&&!c.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)&&!c.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase))result.Add(i);
        }
        Log($"WORLD gate opposite slot ownership {room.Name}: current={current} other={other} foreign=[{string.Join(",",result.OrderBy(x=>x))}] source={source}");
        worldGateForeignSlotCache[key]=result;return result;
    }

    private static bool WorldGateExitIsKnownForeign(WorldRoom room,int exitIndex)
    {
        if(room==null||exitIndex<0||!WorldIsGate(room))return false;
        string current=exitIndex<room.Connections.Count?(room.Connections[exitIndex]??string.Empty).Trim():string.Empty;
        // Never reinterpret an already-authored current-world connection as foreign. This guard is
        // for choosing a FREE slot; removing/fixing an existing row must remain possible.
        if(current.Length>0&&!current.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase))return false;
        return WorldGateForeignSlots(room).Contains(exitIndex);
    }

    private static IEnumerable<string> WorldGateLockCandidates()
    {
        string root=ProjectFindModRootFromWorldPath(worldFilePath);if(string.IsNullOrWhiteSpace(root))yield break;
        yield return Path.Combine(root,"modify","world","gates","locks.txt");
        yield return Path.Combine(root,"world","gates","locks.txt");
    }

    private static string WorldGateStripModifyPrefix(string raw)
    {
        string s=(raw??string.Empty).Trim();
        foreach(string prefix in new[]{"[ADD]","[MERGE]","[REPLACE]"})if(s.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)){s=s[prefix.Length..].TrimStart();break;}
        return s;
    }

    private static void WorldGateReadRequirements(string gateName,out string toRegionA,out string toRegionB)
    {
        // Rain World stores gate locks by the side you are currently standing on, while the editor
        // exposes them by destination because that is what authors expect to configure. For
        // GATE_A_B, the first raw locks.txt value is the requirement used when entering B, and the
        // second raw value is the requirement used when entering A. HUD.Map.KarmaOfGate follows the
        // same convention when it chooses the current-region side of the pair.
        toRegionA=toRegionB="1";
        foreach(string path in WorldGateLockCandidates())
        {
            try
            {
                if(!File.Exists(path))continue;
                foreach(string raw in File.ReadAllLines(path))
                {
                    string line=WorldGateStripModifyPrefix(raw);if(line.StartsWith("#")||line.StartsWith("//"))continue;
                    string[] parts=Regex.Split(line,"\\s+:\\s+");
                    if(parts.Length>=3&&parts[0].Trim().Equals(gateName,StringComparison.OrdinalIgnoreCase))
                    {
                        string rawSideA=parts[1].Trim(),rawSideB=parts[2].Trim();
                        toRegionA=rawSideB;
                        toRegionB=rawSideA;
                        return;
                    }
                }
            }
            catch{}
        }
    }

    private static bool WorldGateWriteRequirements(string gateName,string toRegionA,string toRegionB,out string detail)
    {
        detail=string.Empty;string root=ProjectFindModRootFromWorldPath(worldFilePath);
        if(string.IsNullOrWhiteSpace(root)){detail="No mod/project root was found, so locks.txt was not changed.";return false;}
        try
        {
            string dir=Path.Combine(root,"modify","world","gates");Directory.CreateDirectory(dir);string path=Path.Combine(dir,"locks.txt");
            // Destination semantics -> Rain World's raw side order:
            //   raw slot 1 = requirement to enter Region B
            //   raw slot 2 = requirement to enter Region A
            var lines=File.Exists(path)?File.ReadAllLines(path).ToList():new List<string>();string canonical="[ADD]"+gateName+" : "+toRegionB.Trim()+" : "+toRegionA.Trim();bool replaced=false;
            for(int i=0;i<lines.Count;i++)
            {
                string stripped=WorldGateStripModifyPrefix(lines[i]);string[] parts=Regex.Split(stripped,"\\s+:\\s+");
                if(parts.Length>=1&&parts[0].Trim().Equals(gateName,StringComparison.OrdinalIgnoreCase))
                {
                    string tags=parts.Length>3?" : "+string.Join(" : ",parts.Skip(3).Select(x=>x.Trim()).Where(x=>x.Length>0)):string.Empty;
                    lines[i]=canonical+tags;replaced=true;break;
                }
            }
            if(!replaced)lines.Add(canonical);File.WriteAllLines(path,lines,new UTF8Encoding(false));
            if(currentProject!=null){currentProject.GateLocksFile=path;try{ProjectWriteRe(currentProject);}catch{}}
            detail="Destination lock requirements saved to modify/world/gates/locks.txt.";return true;
        }
        catch(Exception ex){detail="locks.txt write failed: "+ex.Message;return false;}
    }

    // Project-level gate integration is intentionally independent from the Gate Configuration popup.
    // A gate may enter a project through folder import, a renamed room, an existing .RE, Open World,
    // runtime rendering, or Add Gate TXT. Every one of those paths must converge to the same Rain World
    // structure instead of relying on one UI workflow to have been used first.
    private static IEnumerable<string> ProjectGateKnownWorldFiles(RexProject p)
    {
        if(p==null||p.Kind!=RexProjectKind.World)yield break;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(List<string> dst,string path)
        {
            if(string.IsNullOrWhiteSpace(path))return;
            try
            {
                path=Path.GetFullPath(path);
                if(ProjectPathInsideWorkshopSource(p,path)){Log($"PROJECT Workshop source world kept read-only: {path}");return;}
                if(File.Exists(path)&&seen.Add(path))dst.Add(path);
            }
            catch{}
        }
        var files=new List<string>();
        Add(files,p.WorldFile);
        foreach(string path in p.ProjectWorlds.Values)Add(files,path);
        try
        {
            string root=Path.Combine(ProjectWritableRoot(p),".rex-authoring","world");
            if(Directory.Exists(root))foreach(string f in Directory.EnumerateFiles(root,"world_*.txt",SearchOption.AllDirectories))Add(files,f);
        }
        catch{}
        foreach(string f in files)yield return f;
    }

    private static IEnumerable<string> ProjectGateNamesInWorld(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))yield break;
        bool inRooms=false;
        foreach(string raw0 in File.ReadLines(path))
        {
            string raw=raw0??string.Empty,code=raw;int comment=code.IndexOf("//",StringComparison.Ordinal);if(comment>=0)code=code[..comment];code=code.Trim();if(code.Length==0)continue;
            string marker=code.Replace(" ",string.Empty).Replace("\t",string.Empty).ToUpperInvariant();
            if(marker=="ROOMS"){inRooms=true;continue;}if(marker=="ENDROOMS"||marker=="ENDROOM"){inRooms=false;continue;}if(!inRooms)continue;
            string stripped=code;WorldTakePreprocessorPrefix(ref stripped,out _);int colon=stripped.IndexOf(':');if(colon<=0)continue;
            string name=stripped[..colon].Trim();if(WorldGateTryParseCanonicalName(name,out _,out _))yield return name;
        }
    }

    private static HashSet<string> ProjectCollectGateNames(RexProject p)
    {
        var gates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);if(p==null||p.Kind!=RexProjectKind.World)return gates;
        void Add(string name){name=Path.GetFileNameWithoutExtension((name??string.Empty).Trim());if(WorldGateTryParseCanonicalName(name,out _,out _))gates.Add(name);}
        // Explicit project-owned room data is the strongest signal. This catches Add Gate, folder
        // import, room rename and old .RE projects without scanning hundreds of room payloads.
        foreach(string n in p.LevelSources.Keys)Add(n);
        foreach(string n in ProjectPayloadKeys(p.EmbeddedLevelText,p.LazyEmbeddedLevels,p.PendingEmbeddedLevelFiles))Add(n);
        try{if(Directory.Exists(p.GateFolder))foreach(string f in Directory.EnumerateFiles(p.GateFolder,"GATE_*.txt",SearchOption.TopDirectoryOnly))Add(Path.GetFileNameWithoutExtension(f));}catch{}

        // World rows are also an input path, but an official authoring world contains many untouched
        // vanilla gates. Reconcile only gates whose row differs from the immutable base snapshot;
        // otherwise simply opening DT/SU/etc. would falsely turn every vanilla gate into project data.
        foreach(string wf in ProjectGateKnownWorldFiles(p))try
        {
            string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(wf));
            if(!ProjectIsOfficialGameRegionAcronym(acr)){foreach(string n in ProjectGateNamesInWorld(wf))Add(n);continue;}
            string snapshot=ProjectBaseWorldSnapshotPath(p,acr);if(!File.Exists(snapshot))continue;
            var baseRows=ProjectWorldSectionBody(File.ReadAllLines(snapshot),"ROOMS","ENDROOMS")
                .Where(row=>ProjectWorldRowName(row).StartsWith("GATE_",StringComparison.OrdinalIgnoreCase))
                .GroupBy(row=>ProjectWorldRowName(row),StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g=>g.Key,g=>g.Select(row=>row.Trim()).ToList(),StringComparer.OrdinalIgnoreCase);
            var currentRows=ProjectWorldSectionBody(File.ReadAllLines(wf),"ROOMS","ENDROOMS")
                .Where(row=>ProjectWorldRowName(row).StartsWith("GATE_",StringComparison.OrdinalIgnoreCase))
                .GroupBy(row=>ProjectWorldRowName(row),StringComparer.OrdinalIgnoreCase);
            foreach(var group in currentRows)
            {
                var rows=group.Select(row=>row.Trim()).ToList();
                if(!baseRows.TryGetValue(group.Key,out List<string> original)||!original.SequenceEqual(rows,StringComparer.Ordinal))Add(group.Key);
            }
        }catch{}
        return gates;
    }

    private static string ProjectGateEnsureRegionWorld(RexProject p,string region)
    {
        if(p==null||p.Kind!=RexProjectKind.World)return string.Empty;string acr=ProjectNormalizeAcronym(region);if(acr.Length==0)return string.Empty;
        bool primary=acr.Equals(ProjectNormalizeAcronym(p.Acronym),StringComparison.OrdinalIgnoreCase);
        try
        {
            if(primary)
            {
                if(ProjectIsOfficialGameRegionAcronym(acr))return ProjectEnsureExistingRegionWorkspace(p,acr,true);
                string main=ProjectCanonicalWorldPath(p);if(File.Exists(main))return main;
            }
            string mappedSource=string.Empty;
            if(p.ProjectWorlds.TryGetValue(acr,out string mapped)&&File.Exists(mapped))
            {
                if(!ProjectPathInsideWorkshopSource(p,mapped))return Path.GetFullPath(mapped);
                mappedSource=Path.GetFullPath(mapped);
            }
            string author=ProjectAuthoringWorldPath(p,acr);if(File.Exists(author)){if(!primary)p.ProjectWorlds[acr]=author;return author;}
            if(!string.IsNullOrWhiteSpace(mappedSource)&&File.Exists(mappedSource))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(author)??ProjectWritableRoot(p));File.Copy(mappedSource,author,true);
                if(primary)p.WorldFile=author;else p.ProjectWorlds[acr]=author;
                Log($"PROJECT Workshop world snapshotted read-only source={mappedSource} local={author}");
                return author;
            }
            if(ProjectIsOfficialGameRegionAcronym(acr))
            {
                author=ProjectEnsureExistingRegionWorkspace(p,acr,primary);
                if(File.Exists(author)){if(!primary)p.ProjectWorlds[acr]=author;return author;}
            }
            // A custom region may already be owned by this project but have lost its ProjectWorlds
            // entry in an old manifest. Recover that project-owned file; do not invent a new region.
            string low=acr.ToLowerInvariant(),runtime=Path.Combine(p.Root,"world",low,"world_"+low+".txt");
            if(File.Exists(runtime))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(author)??ProjectWritableRoot(p));File.Copy(runtime,author,true);
                if(primary)p.WorldFile=author;else p.ProjectWorlds[acr]=author;
                return author;
            }
            // Last safe recovery is a real world already resolvable by Rain World (for example an
            // installed dependency/custom region). Snapshot it into this project's authoring area.
            string external=ProjectResolveEffectiveGameWorld(p,acr,string.Empty);
            if(File.Exists(external))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(author)??ProjectWritableRoot(p));File.Copy(external,author,true);
                if(!primary)p.ProjectWorlds[acr]=author;else p.WorldFile=author;
                return author;
            }
        }
        catch(Exception ex){Log($"PROJECT gate region workspace recovery failed region={acr}: {ex.Message}");}
        return string.Empty;
    }

    private static int ProjectGateConnectionCountFromWorld(string path,string gateName)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return 0;int best=0;bool inRooms=false;
        try
        {
            foreach(string raw0 in File.ReadLines(path))
            {
                string code=raw0??string.Empty;int comment=code.IndexOf("//",StringComparison.Ordinal);if(comment>=0)code=code[..comment];code=code.Trim();if(code.Length==0)continue;
                string marker=code.Replace(" ",string.Empty).Replace("\t",string.Empty).ToUpperInvariant();if(marker=="ROOMS"){inRooms=true;continue;}if(marker=="ENDROOMS"||marker=="ENDROOM"){inRooms=false;continue;}if(!inRooms)continue;
                string stripped=code;WorldTakePreprocessorPrefix(ref stripped,out _);string[] parts=stripped.Split(':');if(parts.Length<2||!parts[0].Trim().Equals(gateName,StringComparison.OrdinalIgnoreCase))continue;
                best=Math.Max(best,parts[1].Split(',').Count(x=>!string.IsNullOrWhiteSpace(x)));
            }
        }
        catch{}
        return best;
    }

    private static int ProjectGateInferExitCount(RexProject p,string gateName,IEnumerable<string> regionWorlds)
    {
        int exits=0;
        try{if(!projectActivationInProgress&&worldRoomByName.TryGetValue(gateName,out WorldRoom loaded)&&loaded!=null)exits=Math.Max(exits,Math.Max(loaded.Connections.Count,WorldExitCount(loaded)));}catch{}
        foreach(string wf in regionWorlds??Array.Empty<string>())exits=Math.Max(exits,ProjectGateConnectionCountFromWorld(wf,gateName));
        if(exits>0)return Math.Max(2,exits);
        try
        {
            string source=string.Empty;
            if(p.LevelSources.TryGetValue(gateName,out string mapped)&&File.Exists(mapped))source=mapped;
            if(string.IsNullOrWhiteSpace(source)&&ProjectHasEmbeddedLevel(p,gateName))source=ProjectMaterializeEmbeddedRoom(p,gateName);
            if(File.Exists(source))
            {
                var probe=new WorldRoom{Name=gateName,RoomTxtPath=source};WorldPrimeGeometryMetadata(probe);
                exits=Math.Max(probe.ExitNodeTiles.Count,probe.ExitShortcutTiles.Count);
            }
        }
        catch(Exception ex){Log($"PROJECT gate exit-count probe failed {gateName}: {ex.Message}");}
        return Math.Max(2,exits);
    }

    private static bool ProjectGateEnsureWorldRow(string worldPath,string region,string gateName,int requestedSlots,out int repairedTargets)
    {
        repairedTargets=0;if(string.IsNullOrWhiteSpace(worldPath)||!File.Exists(worldPath))return false;
        try
        {
            var lines=File.ReadAllLines(worldPath).ToList();bool inRooms=false;int roomsStart=-1,roomsEnd=-1;var localRooms=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<lines.Count;i++)
            {
                string code=lines[i]??string.Empty;int comment=code.IndexOf("//",StringComparison.Ordinal);if(comment>=0)code=code[..comment];code=code.Trim();if(code.Length==0)continue;
                string marker=code.Replace(" ",string.Empty).Replace("\t",string.Empty).ToUpperInvariant();
                if(marker=="ROOMS"){inRooms=true;if(roomsStart<0)roomsStart=i;continue;}if(marker=="ENDROOMS"||marker=="ENDROOM"){if(inRooms&&roomsEnd<0)roomsEnd=i;inRooms=false;continue;}if(!inRooms)continue;
                string stripped=code;WorldTakePreprocessorPrefix(ref stripped,out _);int colon=stripped.IndexOf(':');if(colon>0)localRooms.Add(stripped[..colon].Trim());
            }
            bool found=false,changed=false;inRooms=false;
            for(int i=0;i<lines.Count;i++)
            {
                string raw=lines[i]??string.Empty,body=raw;int comment=body.IndexOf("//",StringComparison.Ordinal);string tail=comment>=0?body[comment..]:string.Empty;if(comment>=0)body=body[..comment];
                string marker=body.Trim().Replace(" ",string.Empty).Replace("\t",string.Empty).ToUpperInvariant();if(marker=="ROOMS"){inRooms=true;continue;}if(marker=="ENDROOMS"||marker=="ENDROOM"){inRooms=false;continue;}if(!inRooms)continue;
                string bodyNoLead=body.TrimStart();string leading=body[..(body.Length-bodyNoLead.Length)];string core=bodyNoLead;string prefix=WorldTakePreprocessorPrefix(ref core,out _);string[] parts=core.Split(':');
                if(parts.Length<2||!parts[0].Trim().Equals(gateName,StringComparison.OrdinalIgnoreCase))continue;found=true;
                var conns=parts[1].Split(',').Select(x=>x.Trim()).Where(x=>x.Length>0).ToList();while(conns.Count<requestedSlots)conns.Add("DISCONNECTED");
                for(int c=0;c<conns.Count;c++)
                {
                    string target=conns[c];if(target.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||target.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase))continue;
                    if(localRooms.Contains(target))continue;conns[c]="DISCONNECTED";repairedTargets++;changed=true;
                }
                var flags=parts.Skip(2).SelectMany(x=>x.Split(':')).Select(x=>x.Trim()).Where(x=>x.Length>0).ToList();
                if(!flags.Any(x=>x.Equals("GATE",StringComparison.OrdinalIgnoreCase))){flags.Insert(0,"GATE");changed=true;}
                string rebuilt=leading+prefix+gateName+" : "+string.Join(", ",conns)+" : "+string.Join(" : ",flags)+tail;
                if(!rebuilt.Equals(raw,StringComparison.Ordinal)){lines[i]=rebuilt;changed=true;}
            }
            if(!found)
            {
                if(roomsStart<0)
                {
                    int creatureAt=lines.FindIndex(x=>ProjectWorldMarker(x)=="CREATURES");int at=creatureAt>=0?creatureAt:lines.Count;
                    lines.InsertRange(at,new[]{"ROOMS","END ROOMS",string.Empty});roomsStart=at;roomsEnd=at+1;
                }
                else if(roomsEnd<0){roomsEnd=roomsStart+1;lines.Insert(roomsEnd,"END ROOMS");}
                var conns=Enumerable.Repeat("DISCONNECTED",Math.Max(2,requestedSlots));lines.Insert(roomsEnd,gateName+" : "+string.Join(", ",conns)+" : GATE");changed=true;
            }
            if(changed)
            {
                File.WriteAllLines(worldPath,lines,new UTF8Encoding(false));
                Log($"PROJECT gate world reconciled gate={gateName} region={region} slots={Math.Max(2,requestedSlots)} repairedForeign={repairedTargets} file={worldPath}");
            }
            return changed;
        }
        catch(Exception ex){Log($"PROJECT gate world reconcile failed gate={gateName} region={region} file={worldPath}: {ex.Message}");return false;}
    }

    private static bool ProjectGateExistsInWorldFile(string path,string gateName)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return false;
        try{return ProjectGateNamesInWorld(path).Any(x=>x.Equals(gateName,StringComparison.OrdinalIgnoreCase));}catch{return false;}
    }

    private static bool ProjectGateIsNewToBase(RexProject p,string gateName,string regionA,string regionB)
    {
        if(p==null)return true;
        foreach(string region in new[]{regionA,regionB})
        {
            string acr=ProjectNormalizeAcronym(region);if(acr.Length==0)continue;
            string snapshot=ProjectBaseWorldSnapshotPath(p,acr);
            if(File.Exists(snapshot)){if(ProjectGateExistsInWorldFile(snapshot,gateName))return false;continue;}
            if(!ProjectIsOfficialGameRegionAcronym(acr))continue;
            string external=ProjectResolveEffectiveGameWorld(p,acr,string.Empty);
            if(File.Exists(external)&&ProjectGateExistsInWorldFile(external,gateName))return false;
        }
        return true;
    }

    private static bool ProjectGateEnsureLockRow(RexProject p,string gateName,bool createIfMissing)
    {
        if(p==null||string.IsNullOrWhiteSpace(gateName))return false;
        try
        {
            string path=p.GateLocksFile;if(string.IsNullOrWhiteSpace(path)||ProjectPathInsideWorkshopSource(p,path))path=Path.Combine(ProjectWritableRoot(p),"modify","world","gates","locks.txt");p.GateLocksFile=path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)??ProjectWritableRoot(p));var lines=File.Exists(path)?File.ReadAllLines(path).ToList():new List<string>();var matches=new List<int>();string sideA="1",sideB="1",tags=string.Empty;
            for(int i=0;i<lines.Count;i++)
            {
                string stripped=WorldGateStripModifyPrefix(lines[i]);if(stripped.StartsWith("#")||stripped.StartsWith("//"))continue;string[] parts=Regex.Split(stripped,"\\s+:\\s+");
                if(parts.Length==0||!parts[0].Trim().Equals(gateName,StringComparison.OrdinalIgnoreCase))continue;matches.Add(i);
                if(parts.Length>=3){sideA=parts[1].Trim();sideB=parts[2].Trim();if(parts.Length>3)tags=" : "+string.Join(" : ",parts.Skip(3).Select(x=>x.Trim()).Where(x=>x.Length>0));}
            }
            string canonical="[ADD]"+gateName+" : "+(sideA.Length>0?sideA:"1")+" : "+(sideB.Length>0?sideB:"1")+tags;bool changed=false;
            if(matches.Count==0){if(!createIfMissing)return false;lines.Add(canonical);changed=true;}
            else
            {
                int first=matches[0];if(!lines[first].Trim().Equals(canonical,StringComparison.Ordinal)){lines[first]=canonical;changed=true;}
                for(int m=matches.Count-1;m>=1;m--){lines.RemoveAt(matches[m]);changed=true;}
            }
            if(changed){File.WriteAllLines(path,lines,new UTF8Encoding(false));Log($"PROJECT gate lock reconciled {gateName} file={path}");}
            return changed;
        }
        catch(Exception ex){Log($"PROJECT gate lock reconcile failed {gateName}: {ex.Message}");return false;}
    }

    private static void ProjectGateFlushRegionWorld(RexProject p,string region,string worldPath)
    {
        if(p==null||string.IsNullOrWhiteSpace(worldPath)||!File.Exists(worldPath))return;string acr=ProjectNormalizeAcronym(region);
        try
        {
            if(ProjectIsOfficialGameRegionAcronym(acr)){ProjectSyncExistingRegionWorldPatch(p,worldPath);return;}
            if(ProjectPathInside(Path.Combine(ProjectWritableRoot(p),".rex-authoring","world"),worldPath))
            {
                string low=acr.ToLowerInvariant(),runtimeDir=Path.Combine(ProjectWritableRoot(p),"world",low);Directory.CreateDirectory(runtimeDir);File.Copy(worldPath,Path.Combine(runtimeDir,"world_"+low+".txt"),true);
            }
        }
        catch(Exception ex){Log($"PROJECT gate runtime world sync failed region={acr}: {ex.Message}");}
    }

    private static int ProjectCleanupBogusGateAuxiliaryRooms(RexProject p)
    {
        if(p==null||p.Kind!=RexProjectKind.World)return 0;int changes=0;
        bool Aux(string key)=>WorldGateIsAuxiliarySettingsName(key);

        // 0.3.634 could promote ROOM_settings sidecars into the room payload dictionaries. Remove only
        // those false room identities; the real settings payload keyed by GATE_A_B is preserved.
        foreach(string key in p.LevelSources.Keys.Where(Aux).ToArray()){p.LevelSources.Remove(key);changes++;}
        foreach(string key in p.EmbeddedLevelText.Keys.Where(Aux).ToArray()){p.EmbeddedLevelText.Remove(key);changes++;}
        foreach(string key in p.LazyEmbeddedLevels.Keys.Where(Aux).ToArray()){p.LazyEmbeddedLevels.Remove(key);changes++;}
        foreach(string key in p.PendingEmbeddedLevelFiles.Keys.Where(Aux).ToArray()){p.PendingEmbeddedLevelFiles.Remove(key);changes++;}
        foreach(string key in p.LevelLightmaps.Keys.Where(Aux).ToArray())p.LevelLightmaps.Remove(key);
        foreach(string key in p.EmbeddedLightPng.Keys.Where(Aux).ToArray())p.EmbeddedLightPng.Remove(key);
        foreach(string key in p.LazyEmbeddedLights.Keys.Where(Aux).ToArray())p.LazyEmbeddedLights.Remove(key);
        foreach(string key in p.PendingEmbeddedLightFiles.Keys.Where(Aux).ToArray())p.PendingEmbeddedLightFiles.Remove(key);
        foreach(string key in p.LevelSettings.Keys.Where(Aux).ToArray())p.LevelSettings.Remove(key);
        foreach(string key in p.EmbeddedSettingsText.Keys.Where(Aux).ToArray())p.EmbeddedSettingsText.Remove(key);
        foreach(string key in p.LazyEmbeddedSettings.Keys.Where(Aux).ToArray())p.LazyEmbeddedSettings.Remove(key);
        foreach(string key in p.PendingEmbeddedSettingsFiles.Keys.Where(Aux).ToArray())p.PendingEmbeddedSettingsFiles.Remove(key);
        foreach(string key in p.LevelCampaignSettings.Keys.ToArray())if(ProjectTrySplitCampaignSettingsKey(key,out string owner,out _)&&Aux(owner))p.LevelCampaignSettings.Remove(key);
        foreach(string key in p.EmbeddedCampaignSettingsText.Keys.ToArray())if(ProjectTrySplitCampaignSettingsKey(key,out string owner,out _)&&Aux(owner))p.EmbeddedCampaignSettingsText.Remove(key);
        foreach(string key in p.LazyEmbeddedCampaignSettings.Keys.ToArray())if(ProjectTrySplitCampaignSettingsKey(key,out string owner,out _)&&Aux(owner))p.LazyEmbeddedCampaignSettings.Remove(key);
        foreach(string key in p.PendingEmbeddedCampaignSettingsFiles.Keys.ToArray())if(ProjectTrySplitCampaignSettingsKey(key,out string owner,out _)&&Aux(owner))p.PendingEmbeddedCampaignSettingsFiles.Remove(key);
        try{if(Aux(Path.GetFileNameWithoutExtension(p.LastLevel??string.Empty)))p.LastLevel=string.Empty;}catch{}

        // Remove rows that 0.3.634 already injected into authoring world files. Physical *_settings.txt
        // files are intentionally untouched: they remain valid RoomSettings sources for the real gate.
        foreach(string wf in ProjectGateKnownWorldFiles(p).ToArray())try
        {
            var lines=File.ReadAllLines(wf).ToList();bool inRooms=false,changed=false;
            for(int i=0;i<lines.Count;)
            {
                string code=lines[i]??string.Empty;int comment=code.IndexOf("//",StringComparison.Ordinal);if(comment>=0)code=code[..comment];code=code.Trim();
                string marker=code.Replace(" ",string.Empty).Replace("\t",string.Empty).ToUpperInvariant();
                if(marker=="ROOMS"){inRooms=true;i++;continue;}if(marker=="ENDROOMS"||marker=="ENDROOM"){inRooms=false;i++;continue;}
                if(inRooms)
                {
                    string stripped=code;WorldTakePreprocessorPrefix(ref stripped,out _);int colon=stripped.IndexOf(':');
                    if(colon>0&&Aux(stripped[..colon].Trim())){Log($"PROJECT gate cleanup removed bogus settings room row {stripped[..colon].Trim()} from {wf}");lines.RemoveAt(i);changed=true;changes++;continue;}
                }
                i++;
            }
            if(changed){File.WriteAllLines(wf,lines,new UTF8Encoding(false));string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(wf));ProjectGateFlushRegionWorld(p,acr,wf);}
        }catch(Exception ex){Log($"PROJECT gate cleanup world failed file={wf}: {ex.Message}");}

        // Remove bogus lock rows produced for the same false room identities.
        try
        {
            string locks=p.GateLocksFile;if(string.IsNullOrWhiteSpace(locks)||ProjectPathInsideWorkshopSource(p,locks))locks=Path.Combine(ProjectWritableRoot(p),"modify","world","gates","locks.txt");
            if(File.Exists(locks))
            {
                var lines=File.ReadAllLines(locks).ToList();bool changed=false;
                for(int i=lines.Count-1;i>=0;i--)
                {
                    string stripped=WorldGateStripModifyPrefix(lines[i]);if(stripped.StartsWith("#")||stripped.StartsWith("//"))continue;int colon=stripped.IndexOf(':');string name=(colon>=0?stripped[..colon]:stripped).Trim();
                    if(Aux(name)){Log($"PROJECT gate cleanup removed bogus settings lock {name}");lines.RemoveAt(i);changed=true;changes++;}
                }
                if(changed)File.WriteAllLines(locks,lines,new UTF8Encoding(false));
            }
        }catch(Exception ex){Log($"PROJECT gate cleanup locks failed: {ex.Message}");}

        // If cleanup is invoked while a world is already open, remove the false cards immediately.
        for(int i=worldRooms.Count-1;i>=0;i--)if(Aux(worldRooms[i]?.Name))
        {
            string name=worldRooms[i].Name;worldRoomByName.Remove(name);worldRooms.RemoveAt(i);changes++;Log($"PROJECT gate cleanup removed bogus settings card {name}");
        }
        if(worldSelectedRoom>=worldRooms.Count)worldSelectedRoom=worldRooms.Count-1;
        return changes;
    }

    private static int ProjectReconcileGateIntegration(RexProject p,string reason,bool scheduleManifest=true)
    {
        if(p==null||p.Kind!=RexProjectKind.World)return 0;ProjectEnsureCanonicalPaths(p);int changes=ProjectCleanupBogusGateAuxiliaryRooms(p);var gates=ProjectCollectGateNames(p);
        if(gates.Count==0)
        {
            if(changes>0){Log($"PROJECT gate cleanup reason={reason} changes={changes}");if(scheduleManifest&&ReferenceEquals(p,currentProject)&&!projectActivationInProgress)WorldScheduleProjectManifestAutosave();}
            return changes;
        }
        bool featureChanged=false;
        if(!p.CustomGates){p.CustomGates=true;featureChanged=true;changes++;}
        string gateDir=p.GateFolder;if(string.IsNullOrWhiteSpace(gateDir)||ProjectPathInsideWorkshopSource(p,gateDir))gateDir=Path.Combine(ProjectWritableRoot(p),"world","gates");p.GateFolder=gateDir;
        try{Directory.CreateDirectory(gateDir);Directory.CreateDirectory(Path.Combine(ProjectWritableRoot(p),"modify","world","gates"));}catch{}
        if(string.IsNullOrWhiteSpace(p.GateLocksFile)||ProjectPathInsideWorkshopSource(p,p.GateLocksFile))p.GateLocksFile=Path.Combine(ProjectWritableRoot(p),"modify","world","gates","locks.txt");

        foreach(string gateName in gates.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
        {
            WorldGateParseName(gateName,out string a,out string b);if(a.Length<2||b.Length<2||a.Equals(b,StringComparison.OrdinalIgnoreCase))continue;
            int projectWorldCountBefore=p.ProjectWorlds.Count;string primaryWorldBefore=p.WorldFile??string.Empty;
            string mapABefore=p.ProjectWorlds.TryGetValue(a,out string beforeA)?beforeA:string.Empty,mapBBefore=p.ProjectWorlds.TryGetValue(b,out string beforeB)?beforeB:string.Empty;
            string worldA=ProjectGateEnsureRegionWorld(p,a),worldB=ProjectGateEnsureRegionWorld(p,b);
            if(p.ProjectWorlds.Count!=projectWorldCountBefore)changes+=Math.Abs(p.ProjectWorlds.Count-projectWorldCountBefore);
            if(!string.Equals(primaryWorldBefore,p.WorldFile??string.Empty,StringComparison.OrdinalIgnoreCase))changes++;
            string mapAAfter=p.ProjectWorlds.TryGetValue(a,out string afterA)?afterA:string.Empty,mapBAfter=p.ProjectWorlds.TryGetValue(b,out string afterB)?afterB:string.Empty;
            if(!string.Equals(mapABefore,mapAAfter,StringComparison.OrdinalIgnoreCase)&&mapABefore.Length>0&&mapAAfter.Length>0)changes++;
            if(!string.Equals(mapBBefore,mapBAfter,StringComparison.OrdinalIgnoreCase)&&mapBBefore.Length>0&&mapBAfter.Length>0)changes++;
            var worlds=new[]{worldA,worldB}.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            int exits=ProjectGateInferExitCount(p,gateName,worlds);
            if(!projectActivationInProgress&&worldRoomByName.TryGetValue(gateName,out WorldRoom liveGate)&&liveGate!=null)
            {
                string before=liveGate.Flags??string.Empty;int beforeConnections=liveGate.Connections.Count;WorldEnsureGateFlag(liveGate);while(liveGate.Connections.Count<exits)liveGate.Connections.Add("DISCONNECTED");
                if(!string.Equals(before,liveGate.Flags,StringComparison.Ordinal)||beforeConnections!=liveGate.Connections.Count){WorldSyncActiveAuthoredVariantFromRoom(liveGate);worldDirtyConnections=true;worldDirtyConnectionRooms.Add(gateName);}
                string active=WorldGateNormalizeRegion(worldRegion);if(active.Equals(a,StringComparison.OrdinalIgnoreCase)||active.Equals(b,StringComparison.OrdinalIgnoreCase))WorldGateRepairNonLocalConnections(liveGate,true);
            }
            if(File.Exists(worldA)){if(ProjectGateEnsureWorldRow(worldA,a,gateName,exits,out int repairedA)){changes++;ProjectGateFlushRegionWorld(p,a,worldA);}if(repairedA>0)Log($"PROJECT gate {gateName} removed {repairedA} non-{a} target(s)");}
            else Log($"PROJECT gate reconcile missing region world gate={gateName} region={a}");
            if(File.Exists(worldB)){if(ProjectGateEnsureWorldRow(worldB,b,gateName,exits,out int repairedB)){changes++;ProjectGateFlushRegionWorld(p,b,worldB);}if(repairedB>0)Log($"PROJECT gate {gateName} removed {repairedB} non-{b} target(s)");}
            else Log($"PROJECT gate reconcile missing region world gate={gateName} region={b}");
            bool newGate=ProjectGateIsNewToBase(p,gateName,a,b);
            if(ProjectGateEnsureLockRow(p,gateName,newGate))changes++;
        }
        worldGateForeignSlotCache.Clear();
        if(changes>0||featureChanged)
        {
            Log($"PROJECT gate reconcile reason={reason} gates={gates.Count} changes={changes} customGates={p.CustomGates}");
            if(scheduleManifest&&ReferenceEquals(p,currentProject)&&!projectActivationInProgress)WorldScheduleProjectManifestAutosave();
        }
        return changes;
    }

    private static string WorldGateImportAssetFamily(string roomTxt,string stem)
    {
        // 0.3.374 project mode keeps the editor authoring TXT/lightmap separate from
        // world/gates. The official Drizzle render is the only thing that populates the
        // runtime gate folder, preventing a 9-line source TXT from being mistaken for a
        // Rain World runtime room. Non-project behavior remains unchanged.
        string projectRoot=ProjectCurrentRoot();if(string.IsNullOrWhiteSpace(projectRoot))return roomTxt;
        try
        {
            string gateDir=ProjectCurrentGateFolder();Directory.CreateDirectory(gateDir);
            ProjectRegisterLevelSource(roomTxt,true);
            if(currentProject!=null){currentProject.CustomGates=true;currentProject.GateFolder=gateDir;}
            return roomTxt;
        }
        catch(Exception ex){Log("WORLD gate source registration failed: "+ex);return roomTxt;}
    }

    private static void WorldAddGateFromFile(string selectedPath)
    {
        if(!WorldResolveSelectedRoomFile(selectedPath,out string roomName,out string roomTxt,out string error)){worldStatus="Add Gate failed: "+error;return;}
        string selectedRoomDir=Path.GetDirectoryName(roomTxt)??string.Empty;
        if(currentProject!=null)
        {
            if(ProjectTryGetRoomSource(roomName,out string projectSource)&&File.Exists(projectSource))roomTxt=projectSource;
            else
            {
                ProjectRegisterLevelSource(roomTxt,true);
                if(ProjectTryGetRoomSource(roomName,out projectSource)&&File.Exists(projectSource))roomTxt=projectSource;
            }
        }
        if(string.IsNullOrWhiteSpace(worldFilePath)||!File.Exists(worldFilePath))
        {
            if(currentProject!=null&&!string.IsNullOrWhiteSpace(currentProject.WorldFile)&&File.Exists(currentProject.WorldFile))WorldLoad(currentProject.WorldFile);
            if(string.IsNullOrWhiteSpace(worldFilePath)||!File.Exists(worldFilePath)){worldStatus="Add Gate needs an open World. Load/create the region project first.";return;}
        }
        roomTxt=WorldGateImportAssetFamily(roomTxt,roomName);string roomDir=Path.GetDirectoryName(roomTxt)??string.Empty;
        string[] previewDirs=new[]{selectedRoomDir,roomDir}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(worldRoomByName.TryGetValue(roomName,out WorldRoom existing))
        {
            WorldPushUndo($"Refresh gate {roomName}");
            existing.RoomTxtPath=roomTxt;existing.PreviewPath=WorldFindRoomAsset(previewDirs,WorldAssetRoots(worldFilePath).ToArray(),roomName,true);WorldEnsureGateFlag(existing);WorldPrimeGeometryMetadata(existing);
            worldSelectedRoom=worldRooms.IndexOf(existing);worldDirtyConnections=true;worldDirtyConnectionRooms.Add(existing.Name);worldFitPending=true;
            if(currentProject!=null)ProjectReconcileGateIntegration(currentProject,"add-gate-refresh:"+roomName);
            worldStatus=$"{roomName} already existed; marked/refreshed as GATE.";return;
        }
        var room=new WorldRoom{Name=roomName,RoomTxtPath=roomTxt,WorldSourceLineIndex=-1,WorldSourcePrefix=string.Empty,Flags="GATE",LayoutLayer=worldLayoutLayer>0?Math.Clamp(worldLayoutLayer,1,worldLayoutLayerCount):1};
        room.PreviewPath=WorldFindRoomAsset(previewDirs,WorldAssetRoots(worldFilePath).ToArray(),roomName,true);WorldPrimeGeometryMetadata(room);
        int exits=Math.Max(room.ExitNodeTiles.Count,room.ExitShortcutTiles.Count);for(int i=0;i<exits;i++)room.Connections.Add("DISCONNECTED");while(room.Connections.Count<2)room.Connections.Add("DISCONNECTED");
        room.AuthoredVariants.Add(WorldCreateAuthoredVariant(string.Empty,-1,room.Connections,room.Flags));WorldApplyActiveAuthoredVariant(room);
        room.EditorPos=WorldSuggestedAddedRoomPosition(room);WorldPushUndo($"Add gate {room.Name}");worldRooms.Add(room);worldRoomByName[room.Name]=room;worldSelectedRoom=worldRooms.Count-1;worldSearch=string.Empty;
        worldDirtyConnections=true;worldDirtyConnectionRooms.Add(room.Name);WorldMarkLayoutDirty();worldFitPending=true;WorldCancelConnectionEdit();WorldCancelConditionalTargetPick("");
        if(currentProject!=null)ProjectReconcileGateIntegration(currentProject,"add-gate:"+room.Name);
        worldStatus=$"Added gate {room.Name} with {room.Connections.Count} exit slot(s). Project gate integration checked both region worlds, GATE flag and lock metadata.";Log($"WORLD Add Gate name={room.Name} txt={room.RoomTxtPath} exits={exits}");
    }

    private static void WorldAddGateDialog()
    {
        string initial=currentProject!=null?ProjectCurrentGateFolder():string.Empty;if(string.IsNullOrWhiteSpace(initial))initial=Path.GetDirectoryName(worldFilePath)??string.Empty;
        RexOpenFilePicker("Add Rain World gate TXT",initial,new[]{".txt"},WorldAddGateFromFile);
    }

    private static void WorldOpenGateConfiguration(int roomIndex)
    {
        if(roomIndex<0||roomIndex>=worldRooms.Count||!WorldIsGate(worldRooms[roomIndex]))return;worldGateConfigRoomIndex=roomIndex;WorldRoom room=worldRooms[roomIndex];
        WorldGateParseName(room.Name,out worldGateRegionA,out worldGateRegionB);
        if(string.IsNullOrWhiteSpace(worldGateRegionA))worldGateRegionA=WorldGateNormalizeRegion(worldRegion);
        if(string.IsNullOrWhiteSpace(worldGateRegionB))worldGateRegionB="XX";
        WorldGateReadRequirements(room.Name,out worldGateRequirementA,out worldGateRequirementB);worldGateConfigStatus=string.Empty;worldGateConfigPending=true;
    }

    private static void WorldGatePatchLockName(string oldName,string newName)
    {
        if(string.IsNullOrWhiteSpace(oldName)||string.IsNullOrWhiteSpace(newName)||oldName.Equals(newName,StringComparison.OrdinalIgnoreCase))return;
        foreach(string path in WorldGateLockCandidates())
        {
            try
            {
                if(!File.Exists(path))continue;var lines=File.ReadAllLines(path).ToList();bool changed=false;
                for(int i=0;i<lines.Count;i++)
                {
                    string raw=lines[i],stripped=WorldGateStripModifyPrefix(raw);string[] parts=Regex.Split(stripped,"\\s+:\\s+");
                    if(parts.Length<1||!parts[0].Trim().Equals(oldName,StringComparison.OrdinalIgnoreCase))continue;
                    int at=raw.IndexOf(oldName,StringComparison.OrdinalIgnoreCase);if(at<0)continue;lines[i]=raw[..at]+newName+raw[(at+oldName.Length)..];changed=true;
                }
                if(changed)File.WriteAllLines(path,lines,new UTF8Encoding(false));
            }
            catch(Exception ex){Log("WORLD gate lock rename failed: "+ex);}
        }
    }

    private static void WorldGatePatchMapName(string oldName,string newName)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(worldMapPath)||!File.Exists(worldMapPath))return;var lines=File.ReadAllLines(worldMapPath);bool changed=false;
            string tokenPattern=@"(?<![A-Za-z0-9_])"+Regex.Escape(oldName)+@"(?![A-Za-z0-9_])";
            for(int i=0;i<lines.Length;i++)
            {
                string replaced=Regex.Replace(lines[i],tokenPattern,newName,RegexOptions.IgnoreCase);
                if(!replaced.Equals(lines[i],StringComparison.Ordinal)){lines[i]=replaced;changed=true;}
            }
            if(changed)File.WriteAllLines(worldMapPath,lines,new UTF8Encoding(false));
        }
        catch(Exception ex){Log("WORLD gate map rename failed: "+ex);}
    }

    private static void WorldGateRenameAssetFamily(WorldRoom room,string oldName,string newName)
    {
        if(room==null||oldName.Equals(newName,StringComparison.OrdinalIgnoreCase))return;
        try
        {
            string dir=Path.GetDirectoryName(room.RoomTxtPath)??string.Empty;if(!Directory.Exists(dir))return;
            var files=Directory.EnumerateFiles(dir,oldName+"*",SearchOption.TopDirectoryOnly).ToList();
            foreach(string f in files)
            {
                string fn=Path.GetFileName(f);if(!fn.StartsWith(oldName,StringComparison.OrdinalIgnoreCase))continue;string target=Path.Combine(dir,newName+fn[oldName.Length..]);if(File.Exists(target)&&!Path.GetFullPath(target).Equals(Path.GetFullPath(f),StringComparison.OrdinalIgnoreCase))continue;File.Move(f,target,true);
            }
            string txt=Path.Combine(dir,newName+".txt");if(File.Exists(txt))room.RoomTxtPath=txt;room.PreviewPath=WorldFindRoomAsset(new[]{dir},WorldAssetRoots(worldFilePath).ToArray(),newName,true);
        }
        catch(Exception ex){Log("WORLD gate asset rename failed: "+ex);}
    }

    private static void WorldGatePatchSourceRowName(WorldRoom room,string oldName,string newName)
    {
        if(room==null||room.WorldSourceLineIndex<0||string.IsNullOrWhiteSpace(worldFilePath)||!File.Exists(worldFilePath))return;
        try
        {
            var lines=File.ReadAllLines(worldFilePath).ToList();int i=room.WorldSourceLineIndex;if(i<0||i>=lines.Count)return;string raw=lines[i];int pos=raw.IndexOf(oldName,StringComparison.OrdinalIgnoreCase);
            if(pos>=0){lines[i]=raw[..pos]+newName+raw[(pos+oldName.Length)..];File.WriteAllLines(worldFilePath,lines,new UTF8Encoding(false));}
        }
        catch(Exception ex){Log("WORLD gate source row rename failed: "+ex);}
    }

    private static void WorldGateRenameModel(WorldRoom room,string newName)
    {
        // Gate renaming is the same room-identity operation plus gate flag/lock semantics. Reuse
        // the general room rename path so creatures, conditionals, project metadata and map refs
        // stay in sync instead of maintaining a second, incomplete rename implementation.
        WorldRenameRoomModel(room,newName);
        WorldEnsureGateFlag(room);
    }

    private static void WorldGateRenameFromEditedRegions()
    {
        if(worldGateConfigRoomIndex<0||worldGateConfigRoomIndex>=worldRooms.Count)return;
        string a=WorldGateNormalizeRegion(worldGateRegionA),b=WorldGateNormalizeRegion(worldGateRegionB);
        if(a.Length<2||b.Length<2||a.Equals(b,StringComparison.OrdinalIgnoreCase))return;
        WorldRoom room=worldRooms[worldGateConfigRoomIndex];string newName="GATE_"+a+"_"+b;
        if(room.Name.Equals(newName,StringComparison.OrdinalIgnoreCase))return;
        try
        {
            string oldName=room.Name;WorldPushRenameUndo($"Rename gate {oldName} -> {newName}",oldName,newName);
            WorldGateRenameModel(room,newName);
            worldGateConfigStatus="Gate room renamed to "+newName+" from the configured region acronyms.";
            worldStatus=worldGateConfigStatus;
        }
        catch(Exception ex)
        {
            worldGateConfigStatus="Gate rename failed: "+ex.Message;
            Log("WORLD gate live rename failed: "+ex);
        }
    }

    private static void WorldApplyGateConfiguration()
    {
        if(worldGateConfigRoomIndex<0||worldGateConfigRoomIndex>=worldRooms.Count)return;WorldRoom room=worldRooms[worldGateConfigRoomIndex];
        string a=WorldGateNormalizeRegion(worldGateRegionA),b=WorldGateNormalizeRegion(worldGateRegionB);if(a.Length<2||b.Length<2){worldGateConfigStatus="Both region acronyms need at least 2 letters/numbers.";return;}if(a.Equals(b,StringComparison.OrdinalIgnoreCase)){worldGateConfigStatus="A gate needs two different region acronyms.";return;}
        string name="GATE_"+a+"_"+b;try{string oldName=room.Name;if(!oldName.Equals(name,StringComparison.Ordinal))WorldPushRenameUndo($"Configure gate {oldName} -> {name}",oldName,name);else WorldPushUndo($"Configure gate {oldName}");WorldGateRenameModel(room,name);WorldEnsureGateFlag(room);while(room.Connections.Count<2)room.Connections.Add("DISCONNECTED");
            worldDirtyConnections=true;worldDirtyConnectionRooms.Add(room.Name);
            string detail;WorldGateWriteRequirements(room.Name,string.IsNullOrWhiteSpace(worldGateRequirementA)?"1":worldGateRequirementA,string.IsNullOrWhiteSpace(worldGateRequirementB)?"1":worldGateRequirementB,out detail);
            WorldMapRefreshConnectionsFromTopology();WorldMapMarkPackedContentDirty();
            if(currentProject!=null){currentProject.CustomGates=true;currentProject.GateFolder=ProjectCurrentGateFolder();ProjectReconcileGateIntegration(currentProject,"gate-config:"+room.Name,false);try{ProjectWriteRe(currentProject);}catch{}}
            worldGateConfigStatus="Configured "+room.Name+". "+detail+" Both region worlds, GATE flag and project gate metadata were reconciled; authored connections were preserved.";worldStatus=worldGateConfigStatus;
        }
        catch(Exception ex){worldGateConfigStatus="Gate Configuration failed: "+ex.Message;Log("WORLD gate config failed: "+ex);}
    }

    private static bool WorldGateKarmaIconButton(string id,int value,bool selected)
    {
        Vector2 size=new(38f,38f);Vector2 min=ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton(id,size);bool clicked=ImGui.IsItemClicked(),hovered=ImGui.IsItemHovered();Vector2 max=min+size;var dl=ImGui.GetWindowDrawList();
        if(IsRainWorldExperimentalTheme())RexImGui.DecorateLastButton(id,min,max,selected);
        else
        {
            uint bg=ImGui.ColorConvertFloat4ToU32(selected?new Vector4(.24f,.42f,.62f,1f):hovered?new Vector4(.22f,.23f,.26f,1f):new Vector4(.13f,.14f,.16f,1f));
            uint border=ImGui.ColorConvertFloat4ToU32(selected?new Vector4(.45f,.75f,1f,1f):new Vector4(.34f,.35f,.38f,1f));dl.AddRectFilled(min,max,bg,5f);dl.AddRect(min,max,border,5f,ImDrawFlags.None,selected?2f:1f);
        }
        bool drew=false;
        try
        {
            if(creatureAtlasCache!=null&&renderer!=null&&core!=null)
            {
                string root=core.ImGuiGetRainWorldRoot()??string.Empty;
                if(!string.Equals(root,creatureAtlasRoot,StringComparison.OrdinalIgnoreCase)){DisposeCreatureAtlasBindings(false);creatureAtlasRoot=root;creatureAtlasCache.SetRoot(root);}
                float pad=4f;Vector2 a=min+new Vector2(pad,pad),b=max-new Vector2(pad,pad);

                // Rain World's original Illustrations/bigkarma.png is a 10-frame vertical strip.
                // Its frame order is: Karma 10, 6, 7, 8, 9, 1, 2, 3, 4, 5.
                // The texture UV orientation presents those five frames in reverse, so requirements 1..5 map to frames 9..5.
                // Prefer that exact game art instead of fabricating the symbol or depending on a
                // particular packed-Futile atlas layout/name. The supplied Rain World illustration
                // is bundled in Assets/runtime/Illustrations and the atlas cache also checks the
                // user's installed game first.
                if(creatureAtlasCache.TryGet("bigkarma",out var karmaStrip)&&karmaStrip?.Texture!=null)
                {
                    if(!creatureAtlasBindings.TryGetValue(karmaStrip.Texture,out IntPtr binding)){binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,karmaStrip.Texture);creatureAtlasBindings[karmaStrip.Texture]=binding;}
                    int frame=Math.Clamp(10-value,5,9);const float frames=10f;
                    float vTop=1f-frame/frames,vBottom=1f-(frame+1)/frames;
                    dl.AddImage(binding,a,b,new Vector2(0f,vTop),new Vector2(1f,vBottom),0xFFFFFFFF);drew=true;
                }
                else
                {
                    // Compatibility fallback for installs where the UI Futile atlas is available
                    // but bigkarma.png is not. Standard five-karma symbols use cap index 4.
                    string[] names={
                        "smallKarma"+(value-1).ToString()+"-4",
                        "karma"+(value-1).ToString()+"-4",
                        "smallKarma"+(value-1).ToString()+"-"+(value-1).ToString(),
                        "karma"+(value-1).ToString()+"-"+(value-1).ToString()};
                    foreach(string icon in names)
                    {
                        if(!creatureAtlasCache.TryGet(icon,out var e)||e?.Texture==null)continue;
                        if(!creatureAtlasBindings.TryGetValue(e.Texture,out IntPtr binding)){binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,e.Texture);creatureAtlasBindings[e.Texture]=binding;}
                        dl.AddImage(binding,a,b,new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V0),0xFFFFFFFF);drew=true;break;
                    }
                }
            }
        }
        catch{}
        if(!drew)
        {
            string t=value.ToString();Vector2 ts=ImGui.CalcTextSize(t);dl.AddText(min+(size-ts)*.5f,0xFFFFFFFF,t);
        }
        if(hovered)RexImGui.SetTooltip("Karma "+value.ToString());return clicked;
    }

    private static void WorldGateDrawKarmaRow(string idPrefix,string label,ref string requirement)
    {
        float labelX=ImGui.GetCursorPosX();ImGui.AlignTextToFramePadding();ImGui.TextUnformatted(label);ImGui.SameLine(labelX+78f);int current=int.TryParse(requirement,out int parsed)?parsed:-1;
        for(int k=1;k<=5;k++)
        {
            if(k>1)ImGui.SameLine(0,5f);if(WorldGateKarmaIconButton("##"+idPrefix+"_karma_"+k,k,current==k))requirement=k.ToString();
        }
    }

    private static void WorldDrawGateConfigurationPopup()
    {
        if(worldGateConfigPending){ImGui.OpenPopup("Gate Configuration");worldGateConfigPending=false;}
        bool open=true;if(!RexImGui.BeginPopupModal("Gate Configuration",ref open,ImGuiWindowFlags.AlwaysAutoResize))return;
        if(worldGateConfigRoomIndex<0||worldGateConfigRoomIndex>=worldRooms.Count||!WorldIsGate(worldRooms[worldGateConfigRoomIndex])){ImGui.TextDisabled("Gate is no longer available.");if(RexImGui.Button("Close"))ImGui.CloseCurrentPopup();ImGui.EndPopup();return;}
        WorldRoom room=worldRooms[worldGateConfigRoomIndex];ImGui.TextUnformatted(room.Name);ImGui.SameLine();ImGui.TextDisabled("GATE only");RexImGui.Separator();
        ImGui.TextWrapped("The two sides generate GATE_<Region A>_<Region B>. Rain World uses those acronyms to pick the opposite world when the gate is crossed.");ImGui.Spacing();
        RexImGui.InputText("Region A / side 1",ref worldGateRegionA,8);worldGateRegionA=WorldGateNormalizeRegion(worldGateRegionA);if(ImGui.IsItemDeactivatedAfterEdit())WorldGateRenameFromEditedRegions();
        RexImGui.InputText("Region B / side 2",ref worldGateRegionB,8);worldGateRegionB=WorldGateNormalizeRegion(worldGateRegionB);if(ImGui.IsItemDeactivatedAfterEdit())WorldGateRenameFromEditedRegions();
        string previewA=WorldGateNormalizeRegion(worldGateRegionA),previewB=WorldGateNormalizeRegion(worldGateRegionB);ImGui.TextDisabled("Gate name: GATE_"+previewA+"_"+previewB);
        ImGui.Spacing();ImGui.Text("Gate requirements");ImGui.SameLine();RexImGui.Checkbox("Visual karma",ref worldGateVisualKarma);ImGui.TextDisabled("The value is for the region you are ENTERING, not the region you are leaving.");RexImGui.Separator();
        if(worldGateVisualKarma)
        {
            WorldGateDrawKarmaRow("A","To "+(previewA.Length>0?previewA:"Region A"),ref worldGateRequirementA);WorldGateDrawKarmaRow("B","To "+(previewB.Length>0?previewB:"Region B"),ref worldGateRequirementB);
            if(!int.TryParse(worldGateRequirementA,out int ka)||ka<1||ka>5||!int.TryParse(worldGateRequirementB,out int kb)||kb<1||kb>5)ImGui.TextDisabled("A non-vanilla text requirement is preserved until you choose a karma icon.");
        }
        else
        {
            RexImGui.InputText("To Region A requirement",ref worldGateRequirementA,32);RexImGui.InputText("To Region B requirement",ref worldGateRequirementB,32);ImGui.TextDisabled("Vanilla: 1..5. Text values are preserved for mods such as ExtendedGates.");
        }
        ImGui.Spacing();string currentRegion=WorldGateNormalizeRegion(worldRegion);ImGui.TextDisabled("Current world: "+(string.IsNullOrWhiteSpace(currentRegion)?"<none>":currentRegion));
        ImGui.TextDisabled("Gate shortcut connections use the rendered runtime destNode slots. Slots proven to belong to the opposite region are protected from local Connect to/Shift edits.");
        if(!string.IsNullOrWhiteSpace(worldGateConfigStatus)){ImGui.Spacing();ImGui.TextWrapped(worldGateConfigStatus);}
        RexImGui.Separator();if(RexImGui.Button("Apply",new Vector2(120,32)))WorldApplyGateConfiguration();ImGui.SameLine();if(RexImGui.Button("Close",new Vector2(100,32)))ImGui.CloseCurrentPopup();ImGui.EndPopup();
    }
}
