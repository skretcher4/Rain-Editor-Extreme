using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.364 - RMB on an Existing conditional row removes exactly that entry (Undo/Redo-aware).
    // 0.3.363 - Authoring for Rain World's real CONDITIONAL LINKS block.
    // Syntax/semantics mirror WorldLoader.LoadConditionalLinks(): EXCLUSIVEROOM, HIDEROOM,
    // REPLACEROOM, connection replacement/disconnect, and numeric DISCONNECTED replacement.
    private enum WorldConditionalLinkKind
    {
        ExclusiveRoom,
        HideRoom,
        ReplaceRoom,
        ReplaceConnection,
        DisconnectConnection,
        ConnectDisconnectedExit
    }

    private enum WorldConditionalPickMode
    {
        None,
        ReplaceRoomTarget,
        ReplaceConnectionTarget,
        ConnectDisconnectedTarget,
        ConnectDisconnectedDestinationExit,
        ReplaceRoomDestinationExit,
        ReplaceConnectionDestinationExit
    }

    private sealed class WorldConditionalLinkEntry
    {
        public WorldConditionalLinkKind Kind;
        public string Slugcats=string.Empty;
        public string RoomName=string.Empty;
        public string Target=string.Empty;
        public string Destination=string.Empty;
        public string SourcePrefix=string.Empty;
        public int SourceLineIndex=-1;
        // Derived hot-path state. A conditional entry is evaluated several times while drawing the
        // same World frame (visibility, lanes, destination mapping, badges). Cache that exact result.
        public int VisualAppliesFrame=-1;
        public bool VisualAppliesFrameCache;
    }

    private sealed class WorldConditionalPendingRoute
    {
        public int SourceRoomIndex=-1;
        public int SourceExit=-1;
        public int DestinationExit=-1;
        public int DisconnectedOrdinal;
    }

    private static readonly List<WorldConditionalLinkEntry> worldConditionalLinks=new();
    private static readonly List<string> worldConditionalLinkPassthrough=new();
    // Slugcat lists are tiny but were Split/Trim/Distinct allocated on every condition evaluation.
    // Cache by authored text; entries never mutate the returned arrays.
    private static readonly Dictionary<string,string[]> worldConditionalSlugcatTokenCache=new(StringComparer.Ordinal);
    private static bool worldDirtyConditionalLinks;
    private static int worldConditionalLinksRoomIndex=-1;
    private static bool worldConditionalLinksPopupPending;
    private static int worldConditionalEditingEntry=-1;
    private static WorldConditionalLinkKind worldConditionalDraftKind=WorldConditionalLinkKind.ReplaceRoom;
    private static string worldConditionalDraftSlugcat="White";
    private static string worldConditionalDraftTarget=string.Empty;
    private static int worldConditionalDraftDisconnectedOrdinal=1;
    private static WorldConditionalPickMode worldConditionalPickMode;
    private static int worldConditionalPickSourceRoom=-1;
    private static int worldConditionalPickEditingEntry=-1;
    private static WorldConditionalLinkKind worldConditionalPickKind;
    private static string worldConditionalPickSlugcat=string.Empty;
    private static string worldConditionalPickTarget=string.Empty;
    private static int worldConditionalPickDisconnectedOrdinal=1;
    private static int worldConditionalPickDestinationRoom=-1;
    private static readonly List<WorldConditionalPendingRoute> worldConditionalPendingRoutes=new();
    private static int worldConditionalPendingRouteCursor;
    private static bool worldConditionalSuppressContextThisFrame;

    private static WorldConditionalLinkEntry WorldCloneConditionalLink(WorldConditionalLinkEntry e)
    {
        if(e==null)return null;
        return new WorldConditionalLinkEntry{Kind=e.Kind,Slugcats=e.Slugcats,RoomName=e.RoomName,Target=e.Target,Destination=e.Destination,SourcePrefix=e.SourcePrefix,SourceLineIndex=e.SourceLineIndex};
    }

    private static void WorldResetConditionalLinks()
    {
        worldConditionalLinks.Clear();worldConditionalLinkPassthrough.Clear();worldConditionalSlugcatTokenCache.Clear();worldDirtyConditionalLinks=false;
        worldConditionalLinksRoomIndex=-1;worldConditionalLinksPopupPending=false;worldConditionalEditingEntry=-1;
        worldConditionalPickMode=WorldConditionalPickMode.None;worldConditionalPickSourceRoom=-1;worldConditionalPickEditingEntry=-1;
        worldConditionalPickDestinationRoom=-1;worldConditionalPendingRoutes.Clear();worldConditionalPendingRouteCursor=0;
    }

    private static string WorldConditionalKindLabel(WorldConditionalLinkKind kind)=>kind switch
    {
        WorldConditionalLinkKind.ExclusiveRoom=>"Exclusive Room",
        WorldConditionalLinkKind.HideRoom=>"Hide Room",
        WorldConditionalLinkKind.ReplaceRoom=>"Replace Room",
        WorldConditionalLinkKind.ReplaceConnection=>"Redirect Connection",
        WorldConditionalLinkKind.DisconnectConnection=>"Disconnect Connection",
        WorldConditionalLinkKind.ConnectDisconnectedExit=>"Connect Disconnected Exit",
        _=>kind.ToString()
    };

    private static string WorldConditionalMarker(string raw)
    {
        string s=raw??string.Empty;int c=s.IndexOf("//",StringComparison.Ordinal);if(c>=0)s=s[..c];
        return s.Trim().Replace(" ","").Replace("\t","").ToUpperInvariant();
    }

    private static bool WorldTryParseConditionalLinkLine(string raw,int lineIndex,out WorldConditionalLinkEntry entry)
    {
        entry=null;
        string line=raw??string.Empty;int comment=line.IndexOf("//",StringComparison.Ordinal);if(comment>=0)line=line[..comment];line=line.Trim();
        if(line.Length==0)return false;
        string sourcePrefix=WorldTakePreprocessorPrefix(ref line,out _);
        string[] p=line.Split(new[]{" : "},StringSplitOptions.None);
        if(p.Length<3)
        {
            // Accept hand-authored spacing too, while Save writes canonical spaced delimiters.
            p=line.Split(':').Select(x=>x.Trim()).ToArray();
        }
        if(p.Length<3)return false;
        string slug=p[0].Trim();if(slug.Length==0)return false;
        string op=p[1].Trim();
        if(op.Equals("EXCLUSIVEROOM",StringComparison.OrdinalIgnoreCase)&&p.Length>=3)
        {
            entry=new WorldConditionalLinkEntry{Kind=WorldConditionalLinkKind.ExclusiveRoom,Slugcats=slug,RoomName=p[2].Trim(),SourcePrefix=sourcePrefix,SourceLineIndex=lineIndex};return entry.RoomName.Length>0;
        }
        if(op.Equals("HIDEROOM",StringComparison.OrdinalIgnoreCase)&&p.Length>=3)
        {
            entry=new WorldConditionalLinkEntry{Kind=WorldConditionalLinkKind.HideRoom,Slugcats=slug,RoomName=p[2].Trim(),SourcePrefix=sourcePrefix,SourceLineIndex=lineIndex};return entry.RoomName.Length>0;
        }
        if(op.Equals("REPLACEROOM",StringComparison.OrdinalIgnoreCase)&&p.Length>=4)
        {
            entry=new WorldConditionalLinkEntry{Kind=WorldConditionalLinkKind.ReplaceRoom,Slugcats=slug,RoomName=p[2].Trim(),Destination=p[3].Trim(),SourcePrefix=sourcePrefix,SourceLineIndex=lineIndex};return entry.RoomName.Length>0&&entry.Destination.Length>0;
        }
        if(p.Length>=4)
        {
            string room=op,target=p[2].Trim(),dest=p[3].Trim();if(room.Length==0||target.Length==0||dest.Length==0)return false;
            if(int.TryParse(target,NumberStyles.Integer,CultureInfo.InvariantCulture,out int ordinal))
            {
                entry=new WorldConditionalLinkEntry{Kind=WorldConditionalLinkKind.ConnectDisconnectedExit,Slugcats=slug,RoomName=room,Target=Math.Max(1,ordinal).ToString(CultureInfo.InvariantCulture),Destination=dest,SourcePrefix=sourcePrefix,SourceLineIndex=lineIndex};return true;
            }
            entry=new WorldConditionalLinkEntry
            {
                Kind=dest.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)?WorldConditionalLinkKind.DisconnectConnection:WorldConditionalLinkKind.ReplaceConnection,
                Slugcats=slug,RoomName=room,Target=target,Destination=dest,SourcePrefix=sourcePrefix,SourceLineIndex=lineIndex
            };
            return true;
        }
        return false;
    }

    private static void WorldLoadConditionalLinks(string[] lines)
    {
        worldConditionalLinks.Clear();worldConditionalLinkPassthrough.Clear();worldConditionalSlugcatTokenCache.Clear();worldDirtyConditionalLinks=false;
        if(lines==null)return;bool inside=false;
        for(int i=0;i<lines.Length;i++)
        {
            string raw=lines[i]??string.Empty;string marker=WorldConditionalMarker(raw);
            if(marker=="CONDITIONALLINKS"){inside=true;continue;}
            if(marker=="ENDCONDITIONALLINKS"){inside=false;continue;}
            if(!inside)continue;
            if(WorldTryParseConditionalLinkLine(raw,i,out var e))worldConditionalLinks.Add(e);
            else if(!string.IsNullOrWhiteSpace(raw))worldConditionalLinkPassthrough.Add(raw);
        }
    }

    private static string WorldSerializeConditionalLink(WorldConditionalLinkEntry e)
    {
        string slug=(e?.Slugcats??string.Empty).Trim();if(slug.Length==0)slug="White";
        string prefix=e?.SourcePrefix??string.Empty;
        string body=e.Kind switch
        {
            WorldConditionalLinkKind.ExclusiveRoom=>$"{slug} : EXCLUSIVEROOM : {e.RoomName}",
            WorldConditionalLinkKind.HideRoom=>$"{slug} : HIDEROOM : {e.RoomName}",
            WorldConditionalLinkKind.ReplaceRoom=>$"{slug} : REPLACEROOM : {e.RoomName} : {e.Destination}",
            WorldConditionalLinkKind.DisconnectConnection=>$"{slug} : {e.RoomName} : {e.Target} : DISCONNECTED",
            WorldConditionalLinkKind.ConnectDisconnectedExit=>$"{slug} : {e.RoomName} : {e.Target} : {e.Destination}",
            _=>$"{slug} : {e.RoomName} : {e.Target} : {e.Destination}"
        };
        return prefix+body;
    }

    private static void WorldOpenConditionalLinksEditor(int roomIndex)
    {
        if(roomIndex<0||roomIndex>=worldRooms.Count)return;
        worldConditionalLinksRoomIndex=roomIndex;worldConditionalEditingEntry=-1;
        worldConditionalDraftKind=WorldConditionalLinkKind.ReplaceRoom;
        worldConditionalDraftSlugcat=!string.IsNullOrWhiteSpace(worldSelectedTimeline)&&!worldSelectedTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase)?worldSelectedTimeline:"White";
        worldConditionalDraftTarget=string.Empty;worldConditionalDraftDisconnectedOrdinal=1;
        worldConditionalLinksPopupPending=true;
    }

    private static void WorldLoadConditionalDraftFromEntry(int index)
    {
        if(index<0||index>=worldConditionalLinks.Count)return;var e=worldConditionalLinks[index];
        worldConditionalEditingEntry=index;worldConditionalDraftKind=e.Kind;worldConditionalDraftSlugcat=e.Slugcats;
        worldConditionalDraftTarget=e.Target;
        if(e.Kind==WorldConditionalLinkKind.ConnectDisconnectedExit&&int.TryParse(e.Target,NumberStyles.Integer,CultureInfo.InvariantCulture,out int ordinal))worldConditionalDraftDisconnectedOrdinal=Math.Max(1,ordinal);
    }

    private static void WorldDrawConditionalSlugcatCombo()
    {
        ImGui.TextDisabled("Select Slugcat");ImGui.SameLine();ImGui.SetNextItemWidth(154f);
        string raw=(worldConditionalDraftSlugcat??string.Empty).Trim();
        string preview=raw.Contains(',')?raw:RexTimelineCatalog.DisplayName(raw);
        if(string.IsNullOrWhiteSpace(preview))preview="Survivor";
        if(RexImGui.BeginCombo("##world_conditional_slugcat",preview))
        {
            foreach(string value in RexTimelineCatalog.Entries(raw))
            {
                bool selected=value.Equals(raw,StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Selectable(RexTimelineCatalog.DisplayName(value),selected))worldConditionalDraftSlugcat=value;
                if(selected)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
    }

    private static IEnumerable<(string Name,int ExitIndex)> WorldConditionalConnectedTargets(WorldRoom room)
    {
        if(room==null)yield break;
        for(int i=0;i<room.Connections.Count;i++)
        {
            string c=(room.Connections[i]??string.Empty).Trim();
            if(c.Length==0||c.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||c.Equals("OFFSCREEN",StringComparison.OrdinalIgnoreCase))continue;
            yield return (c,i);
        }
    }

    private static List<(int Ordinal,int ExitIndex)> WorldConditionalDisconnectedExits(WorldRoom room)
    {
        var r=new List<(int,int)>();if(room==null)return r;int ordinal=0;
        for(int i=0;i<room.Connections.Count;i++)if((room.Connections[i]??string.Empty).Trim().Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)){ordinal++;r.Add((ordinal,i));}
        return r;
    }

    private static void WorldConditionalCommitDirect(WorldRoom room)
    {
        if(room==null)return;string slug=(worldConditionalDraftSlugcat??string.Empty).Trim();if(slug.Length==0){worldStatus="Select a Slugcat first.";return;}
        var e=new WorldConditionalLinkEntry{Kind=worldConditionalDraftKind,Slugcats=slug,RoomName=room.Name};
        if(e.Kind==WorldConditionalLinkKind.DisconnectConnection)
        {
            e.Target=worldConditionalDraftTarget;if(string.IsNullOrWhiteSpace(e.Target)){worldStatus="Choose the connection to disconnect.";return;}e.Destination="DISCONNECTED";
        }
        else if(e.Kind==WorldConditionalLinkKind.ConnectDisconnectedExit)
        {worldStatus="Use Connect and click a destination room.";return;}
        else if(e.Kind is WorldConditionalLinkKind.ReplaceRoom or WorldConditionalLinkKind.ReplaceConnection)
        {worldStatus="Use Replace and click a destination room.";return;}
        WorldPushUndo($"Conditional {WorldConditionalKindLabel(e.Kind)} {room.Name}");
        if(worldConditionalEditingEntry>=0&&worldConditionalEditingEntry<worldConditionalLinks.Count)worldConditionalLinks[worldConditionalEditingEntry]=e;else worldConditionalLinks.Add(e);
        worldConditionalEditingEntry=-1;worldDirtyConditionalLinks=true;
        worldStatus=$"Added {WorldConditionalKindLabel(e.Kind)} for {RexTimelineCatalog.DisplayName(slug)} on {room.Name}.";
    }

    private static void WorldBeginConditionalTargetPick(WorldRoom room,WorldConditionalPickMode mode)
    {
        if(room==null)return;string slug=(worldConditionalDraftSlugcat??string.Empty).Trim();if(slug.Length==0){worldStatus="Select a Slugcat first.";return;}
        if(mode==WorldConditionalPickMode.ReplaceConnectionTarget&&string.IsNullOrWhiteSpace(worldConditionalDraftTarget)){worldStatus="Choose the connection to replace first.";return;}
        var disconnected=WorldConditionalDisconnectedExits(room);
        if(mode==WorldConditionalPickMode.ConnectDisconnectedTarget&&!disconnected.Any(x=>x.Ordinal==worldConditionalDraftDisconnectedOrdinal)){worldStatus="Choose a valid DISCONNECTED exit first.";return;}
        worldConditionalPickMode=mode;worldConditionalPickSourceRoom=worldConditionalLinksRoomIndex;worldConditionalPickEditingEntry=worldConditionalEditingEntry;
        worldConditionalPickKind=worldConditionalDraftKind;worldConditionalPickSlugcat=slug;worldConditionalPickTarget=worldConditionalDraftTarget;worldConditionalPickDisconnectedOrdinal=worldConditionalDraftDisconnectedOrdinal;
        worldConditionalPickDestinationRoom=-1;worldConditionalPendingRoutes.Clear();worldConditionalPendingRouteCursor=0;
        ImGui.CloseCurrentPopup();
        string verb=mode==WorldConditionalPickMode.ConnectDisconnectedTarget?"connect to":mode==WorldConditionalPickMode.ReplaceConnectionTarget?"redirect to":"replace with";
        worldStatus=$"Conditional {WorldConditionalKindLabel(worldConditionalPickKind)}: click the room to {verb}. RMB cancels.";
    }

    private static bool WorldConditionalPickActive()=>worldConditionalPickMode!=WorldConditionalPickMode.None;
    private static bool WorldConditionalRoomPickActive()=>worldConditionalPickMode is WorldConditionalPickMode.ReplaceRoomTarget or WorldConditionalPickMode.ReplaceConnectionTarget or WorldConditionalPickMode.ConnectDisconnectedTarget;
    internal static bool WorldConditionalExitPickActive()=>worldConditionalPickMode is WorldConditionalPickMode.ReplaceRoomDestinationExit or WorldConditionalPickMode.ReplaceConnectionDestinationExit or WorldConditionalPickMode.ConnectDisconnectedDestinationExit;

    private static void WorldCancelConditionalTargetPick(string status="Conditional target selection cancelled.")
    {
        if(worldConditionalPickMode==WorldConditionalPickMode.None)return;
        worldConditionalPickMode=WorldConditionalPickMode.None;worldConditionalPickSourceRoom=-1;worldConditionalPickEditingEntry=-1;worldConditionalPickDestinationRoom=-1;
        worldConditionalPendingRoutes.Clear();worldConditionalPendingRouteCursor=0;worldStatus=status;
    }

    private static IEnumerable<(WorldRoom Source,int SourceIndex,int SourceExit)> WorldConditionalIncomingRoutesAll(WorldRoom target)
    {
        if(target==null)yield break;
        for(int si=0;si<worldRooms.Count;si++)
        {
            WorldRoom source=worldRooms[si];if(source==null||ReferenceEquals(source,target))continue;
            for(int exit=0;exit<source.Connections.Count;exit++)
                if((source.Connections[exit]??string.Empty).Trim().Equals(target.Name,StringComparison.OrdinalIgnoreCase))yield return (source,si,exit);
        }
    }

    private static int WorldConditionalDisconnectedOrdinalForExit(WorldRoom room,int exitIndex)
    {
        if(room==null||exitIndex<0||exitIndex>=room.Connections.Count)return 0;int ordinal=0;
        for(int i=0;i<=exitIndex;i++)
        {
            bool disconnected=(room.Connections[i]??string.Empty).Trim().Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase);
            if(disconnected)ordinal++;
            if(i==exitIndex)return disconnected?ordinal:0;
        }
        return 0;
    }

    private static string WorldConditionalEntranceLabel(WorldRoom room,int exitIndex)
    {
        if(room==null)return "<missing>";
        string target=WorldConnectionAt(room,exitIndex);if(string.IsNullOrWhiteSpace(target))target="DISCONNECTED";
        Vector2 tile=WorldExitShortcutTile(room,exitIndex);
        string tileText=float.IsNaN(tile.X)?string.Empty:$" @ ({(int)tile.X},{(int)tile.Y})";
        return $"{room.Name} entrance [exit {exitIndex}]{tileText} -> {target}";
    }

    private static bool WorldConditionalDestinationExitCompatible(WorldRoom destination,int exitIndex,WorldRoom incoming)
    {
        if(destination==null||incoming==null||exitIndex<0||exitIndex>=WorldExitCount(destination))return false;
        if(worldConditionalPendingRoutes.Take(worldConditionalPendingRouteCursor).Any(r=>r.DestinationExit==exitIndex))return false;
        string c=WorldConnectionAt(destination,exitIndex);
        return c.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||c.Equals(incoming.Name,StringComparison.OrdinalIgnoreCase);
    }

    private static bool WorldConditionalExitMarkerEligible(int roomIndex,WorldRoom room,int exitIndex)
    {
        if(!WorldConditionalExitPickActive()||roomIndex!=worldConditionalPickDestinationRoom||room==null)return false;
        // CONNECT DISCONNECTED EXIT is a two-ended shortcut connection. After choosing the target room,
        // require the user to choose the exact DISCONNECTED shortcut on that room as well.
        if(worldConditionalPickMode==WorldConditionalPickMode.ConnectDisconnectedDestinationExit)
            return WorldConditionalDisconnectedOrdinalForExit(room,exitIndex)>0;
        if(worldConditionalPendingRouteCursor<0||worldConditionalPendingRouteCursor>=worldConditionalPendingRoutes.Count)return false;
        var route=worldConditionalPendingRoutes[worldConditionalPendingRouteCursor];if(route.SourceRoomIndex<0||route.SourceRoomIndex>=worldRooms.Count)return false;
        return WorldConditionalDestinationExitCompatible(room,exitIndex,worldRooms[route.SourceRoomIndex]);
    }

    private static string WorldConditionalExitMarkerTooltip(WorldRoom destination,int exitIndex)
    {
        if(!WorldConditionalExitPickActive())return "new entrance/exit";
        if(worldConditionalPickMode==WorldConditionalPickMode.ConnectDisconnectedDestinationExit)
        {
            int ordinal=WorldConditionalDisconnectedOrdinalForExit(destination,exitIndex);
            return destination==null?"DISCONNECTED exit":$"{destination.Name} DISCONNECTED #{ordinal} [exit {exitIndex}]";
        }
        return destination==null?"new entrance/exit":$"{destination.Name} new entrance/exit";
    }

    private static void WorldConditionalUpdateEntrancePickStatus()
    {
        if(!WorldConditionalExitPickActive()||worldConditionalPickDestinationRoom<0||worldConditionalPickDestinationRoom>=worldRooms.Count)return;
        if(worldConditionalPickMode==WorldConditionalPickMode.ConnectDisconnectedDestinationExit)
        {
            WorldRoom src=worldConditionalPickSourceRoom>=0&&worldConditionalPickSourceRoom<worldRooms.Count?worldRooms[worldConditionalPickSourceRoom]:null;
            WorldRoom targetRoom=worldRooms[worldConditionalPickDestinationRoom];
            worldStatus=$"Connect Disconnected Exit: {src?.Name} -> {targetRoom.Name}. Click the exact highlighted DISCONNECTED shortcut on {targetRoom.Name}. RMB cancels.";
            return;
        }
        if(worldConditionalPendingRouteCursor>=worldConditionalPendingRoutes.Count)return;
        var route=worldConditionalPendingRoutes[worldConditionalPendingRouteCursor];if(route.SourceRoomIndex<0||route.SourceRoomIndex>=worldRooms.Count)return;
        WorldRoom source=worldRooms[route.SourceRoomIndex],dest=worldRooms[worldConditionalPickDestinationRoom];
        int count=worldConditionalPendingRoutes.Count;int step=worldConditionalPendingRouteCursor+1;
        worldStatus=$"{WorldConditionalKindLabel(worldConditionalPickKind)} entrance {step}/{count}: {source.Name} -> {dest.Name}. Click a highlighted destination entrance. RMB cancels.";
    }

    // A REPLACEROOM/redirect condition is valid on its own. Entrance mapping is extra editor metadata
    // used only when there is a real compatible shortcut to target. Never invent one, but also never
    // block the primary condition just because a destination room currently has no free/reciprocal exit.
    private static bool WorldConditionalAdvancePastUnmappableRoutes()
    {
        if(!WorldConditionalExitPickActive()||worldConditionalPickDestinationRoom<0||worldConditionalPickDestinationRoom>=worldRooms.Count)return false;
        WorldRoom dest=worldRooms[worldConditionalPickDestinationRoom];
        while(worldConditionalPendingRouteCursor<worldConditionalPendingRoutes.Count)
        {
            var route=worldConditionalPendingRoutes[worldConditionalPendingRouteCursor];
            if(route.SourceRoomIndex>=0&&route.SourceRoomIndex<worldRooms.Count)
            {
                WorldRoom source=worldRooms[route.SourceRoomIndex];
                bool any=Enumerable.Range(0,WorldExitCount(dest)).Any(i=>WorldConditionalDestinationExitCompatible(dest,i,source));
                if(any)return true;
            }
            // Explicitly leave this route unmapped. Do not allocate a DISCONNECTED slot and do not
            // create a reciprocal conditional entry for it.
            route.DestinationExit=-1;route.DisconnectedOrdinal=0;worldConditionalPendingRouteCursor++;
        }
        return false;
    }

    private static bool WorldConditionalAutoRouteNeededByOtherPrimary(WorldConditionalLinkEntry route,WorldConditionalLinkEntry skip)
    {
        if(route==null||route.Kind!=WorldConditionalLinkKind.ConnectDisconnectedExit)return false;
        foreach(var p in worldConditionalLinks)
        {
            if(p==null||ReferenceEquals(p,skip)||!p.Slugcats.Equals(route.Slugcats,StringComparison.OrdinalIgnoreCase))continue;
            if(p.Kind==WorldConditionalLinkKind.ReplaceConnection&&p.Destination.Equals(route.RoomName,StringComparison.OrdinalIgnoreCase)&&p.RoomName.Equals(route.Destination,StringComparison.OrdinalIgnoreCase))return true;
            if(p.Kind==WorldConditionalLinkKind.ReplaceRoom&&p.Destination.Equals(route.RoomName,StringComparison.OrdinalIgnoreCase))
            {
                if(WorldConditionalIncomingRoutesAll(worldRoomByName.TryGetValue(p.RoomName,out var orig)?orig:null).Any(x=>x.Source.Name.Equals(route.Destination,StringComparison.OrdinalIgnoreCase)))return true;
            }
        }
        return false;
    }

    private static void WorldConditionalRemoveOldReciprocalRoutes(WorldConditionalLinkEntry primary)
    {
        if(primary==null||primary.Kind is not (WorldConditionalLinkKind.ReplaceRoom or WorldConditionalLinkKind.ReplaceConnection)||string.IsNullOrWhiteSpace(primary.Destination))return;
        var incomingNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(primary.Kind==WorldConditionalLinkKind.ReplaceConnection)incomingNames.Add(primary.RoomName);
        else if(worldRoomByName.TryGetValue(primary.RoomName,out var original))foreach(var x in WorldConditionalIncomingRoutesAll(original))incomingNames.Add(x.Source.Name);
        for(int i=worldConditionalLinks.Count-1;i>=0;i--)
        {
            var r=worldConditionalLinks[i];if(r==null||ReferenceEquals(r,primary)||r.Kind!=WorldConditionalLinkKind.ConnectDisconnectedExit)continue;
            if(!r.Slugcats.Equals(primary.Slugcats,StringComparison.OrdinalIgnoreCase)||!r.RoomName.Equals(primary.Destination,StringComparison.OrdinalIgnoreCase)||!incomingNames.Contains(r.Destination))continue;
            if(!WorldConditionalAutoRouteNeededByOtherPrimary(r,primary))worldConditionalLinks.RemoveAt(i);
        }
    }

    private static void WorldConditionalCommitPickedRoutes()
    {
        if(worldConditionalPickSourceRoom<0||worldConditionalPickSourceRoom>=worldRooms.Count||worldConditionalPickDestinationRoom<0||worldConditionalPickDestinationRoom>=worldRooms.Count)return;
        WorldRoom src=worldRooms[worldConditionalPickSourceRoom],dst=worldRooms[worldConditionalPickDestinationRoom];
        var primary=new WorldConditionalLinkEntry{Kind=worldConditionalPickKind,Slugcats=worldConditionalPickSlugcat,RoomName=src.Name,Destination=dst.Name};
        if(primary.Kind==WorldConditionalLinkKind.ReplaceConnection)primary.Target=worldConditionalPickTarget;
        WorldConditionalLinkEntry old=null;
        if(worldConditionalPickEditingEntry>=0&&worldConditionalPickEditingEntry<worldConditionalLinks.Count)old=worldConditionalLinks[worldConditionalPickEditingEntry];
        WorldPushUndo($"Conditional {WorldConditionalKindLabel(primary.Kind)} {src.Name}");
        if(old!=null)WorldConditionalRemoveOldReciprocalRoutes(old);
        int editIndex=old==null?-1:worldConditionalLinks.IndexOf(old);
        if(editIndex>=0)worldConditionalLinks[editIndex]=primary;else worldConditionalLinks.Add(primary);

        foreach(var route in worldConditionalPendingRoutes)
        {
            if(route.SourceRoomIndex<0||route.SourceRoomIndex>=worldRooms.Count||route.DisconnectedOrdinal<=0)continue;
            string incoming=worldRooms[route.SourceRoomIndex].Name;
            var reciprocal=new WorldConditionalLinkEntry{Kind=WorldConditionalLinkKind.ConnectDisconnectedExit,Slugcats=primary.Slugcats,RoomName=dst.Name,Target=route.DisconnectedOrdinal.ToString(CultureInfo.InvariantCulture),Destination=incoming};
            bool exists=worldConditionalLinks.Any(x=>x.Kind==reciprocal.Kind&&x.Slugcats.Equals(reciprocal.Slugcats,StringComparison.OrdinalIgnoreCase)&&x.RoomName.Equals(reciprocal.RoomName,StringComparison.OrdinalIgnoreCase)&&x.Target.Equals(reciprocal.Target,StringComparison.OrdinalIgnoreCase)&&x.Destination.Equals(reciprocal.Destination,StringComparison.OrdinalIgnoreCase));
            if(!exists)worldConditionalLinks.Add(reciprocal);
        }
        worldDirtyConditionalLinks=true;worldSelectedRoom=worldConditionalPickDestinationRoom;
        int mapped=worldConditionalPendingRoutes.Count(r=>r.DestinationExit>=0);
        int unresolved=worldConditionalPendingRoutes.Count-mapped;
        string status=$"{WorldConditionalKindLabel(primary.Kind)}: {src.Name} -> {dst.Name} ({primary.Slugcats}); mapped {mapped} entrance{(mapped==1?"":"s")}"+(unresolved>0?$", {unresolved} left unmapped (no compatible shortcut).":".");
        worldConditionalPickMode=WorldConditionalPickMode.None;worldConditionalPickSourceRoom=-1;worldConditionalPickEditingEntry=-1;worldConditionalPickDestinationRoom=-1;worldConditionalPendingRoutes.Clear();worldConditionalPendingRouteCursor=0;worldStatus=status;
    }

    internal static void WorldHandleConditionalDestinationExitClick(int roomIndex,int exitIndex)
    {
        if(roomIndex<0||roomIndex>=worldRooms.Count||!WorldConditionalExitMarkerEligible(roomIndex,worldRooms[roomIndex],exitIndex))return;
        if(worldConditionalPickMode==WorldConditionalPickMode.ConnectDisconnectedDestinationExit)
        {
            WorldCommitConditionalDisconnectedPair(roomIndex,exitIndex);
            return;
        }
        var route=worldConditionalPendingRoutes[worldConditionalPendingRouteCursor];WorldRoom dest=worldRooms[roomIndex];
        route.DestinationExit=exitIndex;route.DisconnectedOrdinal=WorldConditionalDisconnectedOrdinalForExit(dest,exitIndex);
        worldConditionalPendingRouteCursor++;
        if(!WorldConditionalAdvancePastUnmappableRoutes()){WorldConditionalCommitPickedRoutes();return;}
        WorldConditionalUpdateEntrancePickStatus();
    }

    private static void WorldBeginConditionalDisconnectedDestinationPick(WorldRoom src,WorldRoom dst)
    {
        WorldEnsureConnectionShortcutMetadata(dst);
        if(WorldConditionalDisconnectedExits(dst).Count==0)
        {
            // Stay in room-pick mode so the user can immediately click a different room.
            worldStatus=$"{dst.Name} has no DISCONNECTED shortcut. Click another destination room. RMB cancels.";
            return;
        }
        worldConditionalPickDestinationRoom=worldRooms.IndexOf(dst);
        worldConditionalPendingRoutes.Clear();worldConditionalPendingRouteCursor=0;
        worldConditionalPickMode=WorldConditionalPickMode.ConnectDisconnectedDestinationExit;
        WorldConditionalUpdateEntrancePickStatus();
    }

    private static void WorldCommitConditionalDisconnectedPair(int targetRoomIndex,int targetExitIndex)
    {
        if(worldConditionalPickSourceRoom<0||worldConditionalPickSourceRoom>=worldRooms.Count||targetRoomIndex<0||targetRoomIndex>=worldRooms.Count)return;
        WorldRoom src=worldRooms[worldConditionalPickSourceRoom],dst=worldRooms[targetRoomIndex];
        int srcOrdinal=Math.Max(1,worldConditionalPickDisconnectedOrdinal);
        int dstOrdinal=WorldConditionalDisconnectedOrdinalForExit(dst,targetExitIndex);
        if(dstOrdinal<=0){worldStatus="Choose a DISCONNECTED shortcut on the destination room.";return;}

        var primary=new WorldConditionalLinkEntry
        {
            Kind=WorldConditionalLinkKind.ConnectDisconnectedExit,Slugcats=worldConditionalPickSlugcat,RoomName=src.Name,
            Target=srcOrdinal.ToString(CultureInfo.InvariantCulture),Destination=dst.Name
        };
        var reciprocal=new WorldConditionalLinkEntry
        {
            Kind=WorldConditionalLinkKind.ConnectDisconnectedExit,Slugcats=worldConditionalPickSlugcat,RoomName=dst.Name,
            Target=dstOrdinal.ToString(CultureInfo.InvariantCulture),Destination=src.Name
        };

        WorldPushUndo($"Conditional Connect Disconnected Exit {src.Name}");
        if(worldConditionalPickEditingEntry>=0&&worldConditionalPickEditingEntry<worldConditionalLinks.Count)
        {
            var old=worldConditionalLinks[worldConditionalPickEditingEntry];
            // If the old connection had one unambiguous reciprocal numeric route, remove that editor-created pair too.
            var reciprocalCandidates=worldConditionalLinks
                .Select((x,i)=>(Entry:x,Index:i))
                .Where(x=>x.Index!=worldConditionalPickEditingEntry&&x.Entry!=null&&x.Entry.Kind==WorldConditionalLinkKind.ConnectDisconnectedExit
                    &&x.Entry.Slugcats.Equals(old.Slugcats,StringComparison.OrdinalIgnoreCase)
                    &&x.Entry.RoomName.Equals(old.Destination,StringComparison.OrdinalIgnoreCase)
                    &&x.Entry.Destination.Equals(old.RoomName,StringComparison.OrdinalIgnoreCase))
                .Select(x=>x.Index).ToList();
            if(reciprocalCandidates.Count==1)
            {
                int remove=reciprocalCandidates[0];worldConditionalLinks.RemoveAt(remove);
                if(remove<worldConditionalPickEditingEntry)worldConditionalPickEditingEntry--;
            }
            worldConditionalLinks[worldConditionalPickEditingEntry]=primary;
        }
        else worldConditionalLinks.Add(primary);

        bool reciprocalExists=worldConditionalLinks.Any(x=>x!=null&&x.Kind==WorldConditionalLinkKind.ConnectDisconnectedExit
            &&x.Slugcats.Equals(reciprocal.Slugcats,StringComparison.OrdinalIgnoreCase)
            &&x.RoomName.Equals(reciprocal.RoomName,StringComparison.OrdinalIgnoreCase)
            &&x.Target.Equals(reciprocal.Target,StringComparison.OrdinalIgnoreCase)
            &&x.Destination.Equals(reciprocal.Destination,StringComparison.OrdinalIgnoreCase));
        if(!reciprocalExists)worldConditionalLinks.Add(reciprocal);

        worldDirtyConditionalLinks=true;worldSelectedRoom=targetRoomIndex;
        worldConditionalPickMode=WorldConditionalPickMode.None;worldConditionalPickSourceRoom=-1;worldConditionalPickEditingEntry=-1;worldConditionalPickDestinationRoom=-1;
        worldConditionalPendingRoutes.Clear();worldConditionalPendingRouteCursor=0;
        worldStatus=$"Connect Disconnected Exit: {src.Name} DISCONNECTED #{srcOrdinal} <-> {dst.Name} DISCONNECTED #{dstOrdinal} ({primary.Slugcats}).";
    }

    private static void WorldBeginConditionalEntranceMapping(WorldRoom src,WorldRoom dst)
    {
        worldConditionalPickDestinationRoom=worldRooms.IndexOf(dst);worldConditionalPendingRoutes.Clear();worldConditionalPendingRouteCursor=0;
        WorldEnsureConnectionShortcutMetadata(dst);
        if(worldConditionalPickKind==WorldConditionalLinkKind.ReplaceConnection)
        {
            int sourceIndex=worldRooms.IndexOf(src),sourceExit=WorldConditionalFirstTargetExit(src,worldConditionalPickTarget);
            worldConditionalPendingRoutes.Add(new WorldConditionalPendingRoute{SourceRoomIndex=sourceIndex,SourceExit=sourceExit});
            worldConditionalPickMode=WorldConditionalPickMode.ReplaceConnectionDestinationExit;
        }
        else
        {
            foreach(var x in WorldConditionalIncomingRoutesAll(src))
            {
                WorldEnsureConnectionShortcutMetadata(x.Source);
                worldConditionalPendingRoutes.Add(new WorldConditionalPendingRoute{SourceRoomIndex=x.SourceIndex,SourceExit=x.SourceExit});
            }
            worldConditionalPickMode=WorldConditionalPickMode.ReplaceRoomDestinationExit;
        }
        if(worldConditionalPendingRoutes.Count==0){WorldConditionalCommitPickedRoutes();return;}
        if(!WorldConditionalAdvancePastUnmappableRoutes()){WorldConditionalCommitPickedRoutes();return;}
        WorldConditionalUpdateEntrancePickStatus();
    }

    private static void WorldCompleteConditionalTargetPick(int targetRoomIndex)
    {
        if(!WorldConditionalRoomPickActive()||worldConditionalPickSourceRoom<0||worldConditionalPickSourceRoom>=worldRooms.Count||targetRoomIndex<0||targetRoomIndex>=worldRooms.Count)return;
        WorldRoom src=worldRooms[worldConditionalPickSourceRoom],dst=worldRooms[targetRoomIndex];
        if(ReferenceEquals(src,dst)){worldStatus="Choose another room. RMB cancels.";return;}
        if(worldConditionalPickMode is WorldConditionalPickMode.ReplaceRoomTarget or WorldConditionalPickMode.ReplaceConnectionTarget)
        {
            WorldBeginConditionalEntranceMapping(src,dst);return;
        }
        if(worldConditionalPickMode==WorldConditionalPickMode.ConnectDisconnectedTarget)
        {
            WorldBeginConditionalDisconnectedDestinationPick(src,dst);return;
        }
    }

    private static void WorldRemoveConditionalLink(int index)
    {
        if(index<0||index>=worldConditionalLinks.Count)return;var e=worldConditionalLinks[index];
        WorldPushUndo($"Remove conditional {e.RoomName}");worldConditionalLinks.RemoveAt(index);
        if(e.Kind is WorldConditionalLinkKind.ReplaceRoom or WorldConditionalLinkKind.ReplaceConnection)WorldConditionalRemoveOldReciprocalRoutes(e);
        worldDirtyConditionalLinks=true;
        if(worldConditionalEditingEntry==index)worldConditionalEditingEntry=-1;else if(worldConditionalEditingEntry>index)worldConditionalEditingEntry--;
        worldStatus=$"Removed {WorldConditionalKindLabel(e.Kind)} for {e.RoomName}.";
    }

    private static void WorldDrawConditionalLinksPopup()
    {
        if(worldConditionalLinksPopupPending){ImGui.OpenPopup("Conditional##world_conditional_links");worldConditionalLinksPopupPending=false;}
        if(!RexImGui.BeginPopup("Conditional##world_conditional_links"))return;
        if(worldConditionalLinksRoomIndex<0||worldConditionalLinksRoomIndex>=worldRooms.Count){ImGui.TextDisabled("Room no longer available.");ImGui.EndPopup();return;}
        WorldRoom room=worldRooms[worldConditionalLinksRoomIndex];
        ImGui.TextUnformatted("Conditional");ImGui.SameLine();ImGui.TextDisabled(room.Name);RexImGui.Separator();

        ImGui.TextDisabled("Type");ImGui.SameLine();ImGui.SetNextItemWidth(228f);
        string typePreview=WorldConditionalKindLabel(worldConditionalDraftKind);
        if(RexImGui.BeginCombo("##world_conditional_type",typePreview))
        {
            foreach(WorldConditionalLinkKind k in Enum.GetValues(typeof(WorldConditionalLinkKind)))
            {
                bool sel=k==worldConditionalDraftKind;
                if(RexImGui.Selectable(WorldConditionalKindLabel(k),sel)){worldConditionalDraftKind=k;worldConditionalEditingEntry=-1;worldConditionalDraftTarget=string.Empty;worldConditionalDraftDisconnectedOrdinal=1;}
                if(sel)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        WorldDrawConditionalSlugcatCombo();

        if(worldConditionalDraftKind is WorldConditionalLinkKind.ReplaceConnection or WorldConditionalLinkKind.DisconnectConnection)
        {
            var conns=WorldConditionalConnectedTargets(room).ToList();
            if(string.IsNullOrWhiteSpace(worldConditionalDraftTarget)&&conns.Count>0)worldConditionalDraftTarget=conns[0].Name;
            ImGui.TextDisabled("Connection");ImGui.SameLine();ImGui.SetNextItemWidth(180f);
            string cp=string.IsNullOrWhiteSpace(worldConditionalDraftTarget)?"<none>":worldConditionalDraftTarget;
            if(RexImGui.BeginCombo("##world_conditional_connection",cp))
            {
                foreach(var c in conns){bool sel=c.Name.Equals(worldConditionalDraftTarget,StringComparison.OrdinalIgnoreCase);if(RexImGui.Selectable($"{c.Name}  [exit {c.ExitIndex}]",sel))worldConditionalDraftTarget=c.Name;if(sel)ImGui.SetItemDefaultFocus();}
                ImGui.EndCombo();
            }
            if(conns.Count==0)ImGui.TextDisabled("This room has no connected exits to conditionally replace/disconnect.");
        }
        else if(worldConditionalDraftKind==WorldConditionalLinkKind.ConnectDisconnectedExit)
        {
            var free=WorldConditionalDisconnectedExits(room);
            if(free.Count>0&&!free.Any(x=>x.Ordinal==worldConditionalDraftDisconnectedOrdinal))worldConditionalDraftDisconnectedOrdinal=free[0].Ordinal;
            ImGui.TextDisabled("Disconnected exit");ImGui.SameLine();ImGui.SetNextItemWidth(180f);
            string fp=free.Count==0?"<none>":$"#{worldConditionalDraftDisconnectedOrdinal}";
            if(RexImGui.BeginCombo("##world_conditional_disconnected",fp))
            {
                foreach(var x in free){bool sel=x.Ordinal==worldConditionalDraftDisconnectedOrdinal;if(RexImGui.Selectable($"#{x.Ordinal}  [exit {x.ExitIndex}]",sel))worldConditionalDraftDisconnectedOrdinal=x.Ordinal;if(sel)ImGui.SetItemDefaultFocus();}
                ImGui.EndCombo();
            }
            if(free.Count==0)ImGui.TextDisabled("This room has no DISCONNECTED exits.");
        }

        ImGui.Spacing();
        if(worldConditionalDraftKind==WorldConditionalLinkKind.ReplaceRoom)
        {
            if(RexImGui.Button("Replace",new Vector2(112,0)))WorldBeginConditionalTargetPick(room,WorldConditionalPickMode.ReplaceRoomTarget);
            ImGui.SameLine();ImGui.TextDisabled("pick replacement room, then map its entrances");
        }
        else if(worldConditionalDraftKind==WorldConditionalLinkKind.ReplaceConnection)
        {
            if(RexImGui.Button("Redirect",new Vector2(112,0)))WorldBeginConditionalTargetPick(room,WorldConditionalPickMode.ReplaceConnectionTarget);
            ImGui.SameLine();ImGui.TextDisabled("pick destination room, then its exact entrance");
        }
        else if(worldConditionalDraftKind==WorldConditionalLinkKind.ConnectDisconnectedExit)
        {
            if(RexImGui.Button("Connect",new Vector2(112,0)))WorldBeginConditionalTargetPick(room,WorldConditionalPickMode.ConnectDisconnectedTarget);
            ImGui.SameLine();ImGui.TextDisabled("then click destination room");
        }
        else
        {
            if(RexImGui.Button(worldConditionalEditingEntry>=0?"Update":"Add",new Vector2(112,0)))WorldConditionalCommitDirect(room);
        }

        var existing=worldConditionalLinks.Select((e,i)=>(Entry:e,Index:i)).Where(x=>x.Entry.RoomName.Equals(room.Name,StringComparison.OrdinalIgnoreCase)).ToList();
        if(existing.Count>0)
        {
            RexImGui.Separator();ImGui.TextDisabled("Existing");
            foreach(var x in existing)
            {
                var e=x.Entry;ImGui.PushID(x.Index);
                string slug=e.Slugcats.Contains(',')?e.Slugcats:RexTimelineCatalog.DisplayName(e.Slugcats);
                string extra=e.Kind switch
                {
                    WorldConditionalLinkKind.ReplaceRoom=>$" -> {e.Destination}",
                    WorldConditionalLinkKind.ReplaceConnection=>$" {e.Target} -> {e.Destination}",
                    WorldConditionalLinkKind.DisconnectConnection=>$" {e.Target} -> DISCONNECTED",
                    WorldConditionalLinkKind.ConnectDisconnectedExit=>$" DISCONNECTED #{e.Target} -> {e.Destination}",
                    _=>string.Empty
                };
                bool selectedRow=RexImGui.Selectable($"{slug} | {WorldConditionalKindLabel(e.Kind)}{extra}",worldConditionalEditingEntry==x.Index);
                bool removeByRightClick=ImGui.IsItemClicked(ImGuiMouseButton.Right);
                if(removeByRightClick){WorldRemoveConditionalLink(x.Index);ImGui.PopID();break;}
                if(selectedRow)WorldLoadConditionalDraftFromEntry(x.Index);
                ImGui.SameLine();if(RexImGui.SmallButton("X")){WorldRemoveConditionalLink(x.Index);ImGui.PopID();break;}
                ImGui.PopID();
            }
        }
        RexImGui.Separator();if(RexImGui.Button("Close"))ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private static bool WorldSaveConditionalLinks()
    {
        if(!worldDirtyConditionalLinks)return true;
        string savePath=ProjectWorldSavePathOrCurrent();
        if(string.IsNullOrWhiteSpace(savePath)||!File.Exists(savePath)){worldStatus="Conditional save failed: project world file not found.";return false;}
        try
        {
            var lines=File.ReadAllLines(savePath).ToList();int start=-1,end=-1;
            for(int i=0;i<lines.Count;i++)
            {
                string marker=WorldConditionalMarker(lines[i]);
                if(marker=="CONDITIONALLINKS"&&start<0){start=i;continue;}
                if(start>=0&&marker=="ENDCONDITIONALLINKS"){end=i;break;}
            }
            var body=new List<string>();foreach(var e in worldConditionalLinks)body.Add(WorldSerializeConditionalLink(e));foreach(string raw in worldConditionalLinkPassthrough)body.Add(raw);
            if(start>=0&&end>start)
            {
                lines.RemoveRange(start+1,end-start-1);lines.InsertRange(start+1,body);
            }
            else
            {
                int rooms=lines.FindIndex(x=>WorldConditionalMarker(x)=="ROOMS");
                if(rooms<0)rooms=0;
                var block=new List<string>{"CONDITIONAL LINKS"};block.AddRange(body);block.Add("END CONDITIONAL LINKS");block.Add(string.Empty);
                lines.InsertRange(rooms,block);
            }
            File.WriteAllLines(savePath,lines,new System.Text.UTF8Encoding(false));if(currentProject!=null)ProjectSyncExistingRegionWorldPatch(currentProject,savePath);worldDirtyConditionalLinks=false;
            worldStatus=$"Saved {worldConditionalLinks.Count} CONDITIONAL LINKS entr{(worldConditionalLinks.Count==1?"y":"ies")} to {Path.GetFileName(savePath)}.";WorldUndoRefreshBaselineAfterSave();
            Log($"WORLD conditional links saved file={savePath} entries={worldConditionalLinks.Count}");return true;
        }
        catch(Exception ex){worldStatus="Conditional save failed: "+ex.Message;Log("WORLD conditional save failed: "+ex);return false;}
    }

    // 0.3.371 - compile hotfix: avoid C# out-variable scope collision in EXCLUSIVEROOM renderer.
    // 0.3.370 - EXCLUSIVEROOM uses a green parallel conditional lane with slugcat icon(s).
    // Connection conditionals are drawn from the exact source RoomExit/ShortcutEntrance that the
    // authored world row uses. The vanilla line remains untouched underneath; conditional routes are
    // an additional campaign-coloured line with a slugcat badge at its midpoint.
    private static string[] WorldConditionalSlugcatTokens(string raw)
    {
        string key=raw??string.Empty;
        if(worldConditionalSlugcatTokenCache.TryGetValue(key,out string[] cached))return cached;
        var values=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string part in key.Split(','))
        {
            string value=part.Trim();
            if(value.Length>0&&seen.Add(value))values.Add(value);
        }
        string[] result=values.Count>0?values.ToArray():new[]{"White"};
        worldConditionalSlugcatTokenCache[key]=result;
        return result;
    }

    // Exact WorldLoader.LoadConditionalLinks timeline matching, with REX aliases normalized back to
    // the SlugcatStats.Timeline ExtEnum values used by the game. This is visual-only: creature
    // filtering keeps its existing None=all behavior.
    private static bool WorldConditionalTimelineMatches(string raw,string timeline)
    {
        string wanted=WorldNormalizeTimelineToken(timeline);
        if(string.IsNullOrWhiteSpace(wanted))wanted="White";
        foreach(string tokenRaw in WorldConditionalSlugcatTokens(raw))
        {
            string token=WorldNormalizeTimelineToken(tokenRaw);
            if(token.Equals(wanted,StringComparison.OrdinalIgnoreCase))return true;
        }
        return false;
    }

    private static bool WorldConditionalSourceActive(WorldConditionalLinkEntry e)
        => e!=null&&WorldTimelineSourceVisibleForVisual(e.SourcePrefix);

    private static bool WorldConditionalAppliesToVisualTimeline(WorldConditionalLinkEntry e)
    {
        if(e==null)return false;
        if(e.VisualAppliesFrame==worldUiFrameSerial)return e.VisualAppliesFrameCache;
        bool value=WorldConditionalSourceActive(e)&&WorldConditionalTimelineMatches(e.Slugcats,WorldVisualTimeline());
        e.VisualAppliesFrame=worldUiFrameSerial;e.VisualAppliesFrameCache=value;return value;
    }

    // Match WorldLoader exactly: PreprocessLine() runs first, then all surviving EXCLUSIVEROOM rows
    // for the same room are merged into one character list before LoadConditionalLinks evaluates it.
    // HIDEROOM is independent and disables when any surviving entry matches the selected timeline.
    private static bool WorldRoomVisibleForVisualTimeline(WorldRoom room)
    {
        if(room==null||!room.HasActiveWorldVariant)return false;
        string timeline=WorldVisualTimeline();
        bool explicitTimeline=WorldHasExplicitVisualTimeline();
        bool hasExclusive=false,exclusiveMatches=false;

        // This runs once per room per UI frame through WorldRoomMatchesFilter. Avoid LINQ/ToList/Any
        // allocation chains here: large regions were allocating temporary collections every frame.
        // One pass preserves the exact union semantics of EXCLUSIVEROOM and HIDEROOM.
        foreach(WorldConditionalLinkEntry e in worldConditionalLinks)
        {
            if(e==null||!e.RoomName.Equals(room.Name,StringComparison.OrdinalIgnoreCase)||!WorldConditionalSourceActive(e))continue;
            if(e.Kind==WorldConditionalLinkKind.ExclusiveRoom)
            {
                if(!explicitTimeline)continue;
                hasExclusive=true;
                if(!exclusiveMatches&&WorldConditionalTimelineMatches(e.Slugcats,timeline))exclusiveMatches=true;
            }
            else if(e.Kind==WorldConditionalLinkKind.HideRoom&&WorldConditionalTimelineMatches(e.Slugcats,timeline))return false;
        }
        if(explicitTimeline&&hasExclusive&&!exclusiveMatches)return false;
        return true;
    }

    private static bool WorldConditionalTouchesSelectedRoom(WorldConditionalLinkEntry e)
    {
        if(e==null||worldSelectedRoom<0||worldSelectedRoom>=worldRooms.Count)return false;
        string selected=worldRooms[worldSelectedRoom].Name??string.Empty;
        return e.RoomName.Equals(selected,StringComparison.OrdinalIgnoreCase)||
               e.Target.Equals(selected,StringComparison.OrdinalIgnoreCase)||
               e.Destination.Equals(selected,StringComparison.OrdinalIgnoreCase);
    }

    private static float WorldConditionalTimelineEmphasis(WorldConditionalLinkEntry e)
    {
        if(e==null)return 1f;
        return WorldConditionalAppliesToVisualTimeline(e)?1f:.34f;
    }

    // Build the connection list exactly like WorldLoader.CreatingAbstractRooms does after
    // LoadConditionalLinks. String targets replace the first matching current connection
    // immediately; numeric targets select the Nth DISCONNECTED slot and are committed after the
    // conditional scan. Nothing here mutates the authored WorldRoom.Connections list.
    private static string[] WorldVisualConnections(WorldRoom room)
    {
        if(room==null)return Array.Empty<string>();
        if(room.VisualConnectionsFrame==worldUiFrameSerial&&room.VisualConnectionsFrameCache!=null)return room.VisualConnectionsFrameCache;
        string[] result=new string[room.Connections.Count];
        for(int i=0;i<result.Length;i++)result[i]=(room.Connections[i]??string.Empty).Trim();
        var deferred=new List<(int Index,string Destination)>();
        foreach(WorldConditionalLinkEntry e in worldConditionalLinks)
        {
            if(e==null||!WorldConditionalAppliesToVisualTimeline(e)||!e.RoomName.Equals(room.Name,StringComparison.OrdinalIgnoreCase))continue;
            if(e.Kind is WorldConditionalLinkKind.ReplaceConnection or WorldConditionalLinkKind.DisconnectConnection)
            {
                for(int i=0;i<result.Length;i++)
                {
                    if(!result[i].Equals((e.Target??string.Empty).Trim(),StringComparison.OrdinalIgnoreCase))continue;
                    result[i]=(e.Destination??string.Empty).Trim();break;
                }
            }
            else if(e.Kind==WorldConditionalLinkKind.ConnectDisconnectedExit)
            {
                if(!int.TryParse(e.Target,NumberStyles.Integer,CultureInfo.InvariantCulture,out int ordinal)||ordinal<1)continue;
                int n=0;
                for(int i=0;i<result.Length;i++)
                {
                    if(!result[i].Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase))continue;
                    n++;if(n==ordinal){deferred.Add((i,(e.Destination??string.Empty).Trim()));break;}
                }
            }
        }
        foreach(var q in deferred)if(q.Index>=0&&q.Index<result.Length)result[q.Index]=q.Destination;
        room.VisualConnectionsFrame=worldUiFrameSerial;room.VisualConnectionsFrameCache=result;
        return result;
    }

    private static string WorldVisualConnectionAt(WorldRoom room,int exitIndex)
    {
        string[] c=WorldVisualConnections(room);
        return exitIndex>=0&&exitIndex<c.Length?c[exitIndex]:string.Empty;
    }

    private static int WorldFindVisualReciprocalExit(WorldRoom source,int sourceExit,WorldRoom target)
    {
        if(source==null||target==null||sourceExit<0)return -1;
        string[] targetConnections=WorldVisualConnections(target);
        for(int i=0;i<targetConnections.Length;i++)
            if(targetConnections[i].Equals(source.Name,StringComparison.OrdinalIgnoreCase))return i;
        return -1;
    }

    private static Vector4 WorldConditionalSlugcatColor4(string raw)
    {
        // PlayerGraphics.DefaultSlugcatColor from Rain World 1.11.8. Conditional links are timeline
        // names, so aliases map to the matching playable SlugcatStats.Name colours. Unknown mod
        // timelines deliberately fall back to white instead of inventing a colour.
        string s=(raw??string.Empty).Trim();
        if(s.Equals("White",StringComparison.OrdinalIgnoreCase)||s.Equals("Survivor",StringComparison.OrdinalIgnoreCase))return new Vector4(1f,1f,1f,1f);
        if(s.Equals("Yellow",StringComparison.OrdinalIgnoreCase)||s.Equals("Monk",StringComparison.OrdinalIgnoreCase))return new Vector4(1f,1f,.4509804f,1f);
        if(s.Equals("Red",StringComparison.OrdinalIgnoreCase)||s.Equals("Hunter",StringComparison.OrdinalIgnoreCase))return new Vector4(1f,.4509804f,.4509804f,1f);
        if(s.Equals("Rivulet",StringComparison.OrdinalIgnoreCase))return new Vector4(.56863f,.8f,.94118f,1f);
        if(s.Equals("Artificer",StringComparison.OrdinalIgnoreCase))return new Vector4(.43922f,.13725f,.23529f,1f);
        if(s.Equals("Saint",StringComparison.OrdinalIgnoreCase))return new Vector4(.66667f,.9451f,.33725f,1f);
        if(s.Equals("Spear",StringComparison.OrdinalIgnoreCase)||s.Equals("Spearmaster",StringComparison.OrdinalIgnoreCase))return new Vector4(.31f,.18f,.41f,1f);
        if(s.Equals("Gourmand",StringComparison.OrdinalIgnoreCase))return new Vector4(.94118f,.75686f,.59216f,1f);
        if(s.Equals("Inv",StringComparison.OrdinalIgnoreCase)||s.Equals("Sofanthiel",StringComparison.OrdinalIgnoreCase))return new Vector4(.09f,.14f,.31f,1f);
        if(s.Equals("Watcher",StringComparison.OrdinalIgnoreCase)||s.Equals("Night",StringComparison.OrdinalIgnoreCase))return new Vector4(.092f,.1388f,.308f,1f);
        return new Vector4(1f,1f,1f,1f);
    }

    private static uint WorldConditionalSlugcatColor(string raw,float opacity=1f)
    {
        Vector4 c=WorldConditionalSlugcatColor4(raw);c.W=Math.Clamp(opacity,0f,1f);return ImGui.ColorConvertFloat4ToU32(c);
    }

    private static void WorldPrepareConditionalSlugcatIcon()
    {
        try{creatureAtlasCache?.PrepareMany(new[]{"Kill_Slugcat"});}catch{}
    }

    private static void WorldDrawConditionalSlugcatIcon(ImDrawListPtr dl,string slugcat,Vector2 center,float radius,float opacity)
    {
        if(!float.IsFinite(center.X)||!float.IsFinite(center.Y)||!float.IsFinite(radius)||radius<=0f)return;
        uint bg=WorldLayoutColorAlpha(0xE51A1D24u,opacity),edge=WorldConditionalSlugcatColor(slugcat,opacity);
        dl.AddCircleFilled(center,radius,bg,20);dl.AddCircle(center,radius,edge,20,2f);

        // Use the same guarded creature-symbol path as the den overlay. It clips Kill_Slugcat to
        // a finite badge-sized rectangle, so a bad atlas frame can never explode into a full-screen
        // ImDrawList quad (the corruption previously seen when Timeline=None showed many badges).
        IntPtr binding=IntPtr.Zero;RainWorldFutileAtlasCache.Element e=null;
        bool hasIcon=!worldPostLoadSafeDraw&&WorldTryCreatureIcon("Slugcat",out binding,out e)&&binding!=IntPtr.Zero&&e!=null;
        if(hasIcon)
        {
            float iw=Math.Max(1f,e.RectW),ih=Math.Max(1f,e.RectH),fit=(radius*1.45f)/Math.Max(iw,ih);
            if(float.IsFinite(iw)&&float.IsFinite(ih)&&float.IsFinite(fit)&&fit>0f)
            {
                Vector2 h=new(iw*fit*.5f,ih*fit*.5f);Vector2 clipHalf=new(radius*.86f);
                dl.PushClipRect(center-clipHalf,center+clipHalf,true);
                dl.AddImage(binding,center-h,center+h,new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V0),edge);
                dl.PopClipRect();
                return;
            }
        }

        string t=RexTimelineCatalog.DisplayName(slugcat);if(t.Length>0)t=t[..1].ToUpperInvariant();
        if(t.Length==0)return;float fs=Math.Clamp(radius*1.15f,7f,16f);Vector2 ts=ImGui.CalcTextSize(t)*fs/Math.Max(1f,ImGui.GetFontSize());
        dl.AddText(ImGui.GetFont(),fs,center-ts*.5f,edge,t);
    }

    private static void WorldDrawConditionalOperationMark(ImDrawListPtr dl,WorldConditionalLinkKind kind,Vector2 center,float radius,float opacity)
    {
        Vector2 p=center+new Vector2(radius*.76f,-radius*.76f);float r=Math.Max(4f,radius*.48f);
        uint dark=WorldLayoutColorAlpha(0xF0181A20u,opacity),red=WorldLayoutColorAlpha(0xFF3030FFu,opacity),green=WorldLayoutColorAlpha(0xFF55DD73u,opacity),white=WorldLayoutColorAlpha(0xFFFFFFFFu,opacity);
        dl.AddCircleFilled(p,r,dark,16);dl.AddCircle(p,r,white,16,1f);
        float d=r*.58f;
        if(kind is WorldConditionalLinkKind.HideRoom or WorldConditionalLinkKind.DisconnectConnection)
        {
            dl.AddLine(p-new Vector2(d,d),p+new Vector2(d,d),red,2.3f);dl.AddLine(p+new Vector2(-d,d),p+new Vector2(d,-d),red,2.3f);
        }
        else if(kind==WorldConditionalLinkKind.ExclusiveRoom)
        {
            dl.AddLine(p+new Vector2(-d*.8f,0),p+new Vector2(-d*.15f,d*.65f),green,2.2f);dl.AddLine(p+new Vector2(-d*.15f,d*.65f),p+new Vector2(d,-d*.55f),green,2.2f);
        }
        else if(kind==WorldConditionalLinkKind.ConnectDisconnectedExit)
        {
            dl.AddLine(p-new Vector2(d,0),p+new Vector2(d,0),green,2.2f);dl.AddLine(p-new Vector2(0,d),p+new Vector2(0,d),green,2.2f);
        }
        else if(kind==WorldConditionalLinkKind.ReplaceConnection)
        {
            dl.AddLine(p-new Vector2(d*.8f,0),p+new Vector2(d*.55f,0),white,2f);dl.AddLine(p+new Vector2(d*.1f,-d*.5f),p+new Vector2(d*.65f,0),white,2f);dl.AddLine(p+new Vector2(d*.1f,d*.5f),p+new Vector2(d*.65f,0),white,2f);
        }
        else if(kind==WorldConditionalLinkKind.ReplaceRoom)
        {
            const string t="R";Vector2 ts=ImGui.CalcTextSize(t);dl.AddText(p-ts*.5f,white,t);
        }
    }

    private static string WorldConditionalTooltip(WorldConditionalLinkEntry e,string slugcat)
    {
        string who=RexTimelineCatalog.DisplayName(slugcat);
        return e.Kind switch
        {
            WorldConditionalLinkKind.ExclusiveRoom=>$"{who} | Exclusive Room | {e.RoomName} only exists for the listed slugcat timeline(s)",
            WorldConditionalLinkKind.HideRoom=>$"{who} | Hide Room | {e.RoomName} is disabled/hidden",
            WorldConditionalLinkKind.ReplaceRoom=>$"{who} | Replace Room | {e.RoomName} loads {e.Destination}",
            WorldConditionalLinkKind.ReplaceConnection=>$"{who} | Redirect | {e.RoomName}: {e.Target} -> {e.Destination}",
            WorldConditionalLinkKind.DisconnectConnection=>$"{who} | Disconnect | {e.RoomName}: {e.Target} -> DISCONNECTED",
            WorldConditionalLinkKind.ConnectDisconnectedExit=>$"{who} | Connect DISCONNECTED #{e.Target} | {e.RoomName} -> {e.Destination}",
            _=>$"{who} | {WorldConditionalKindLabel(e.Kind)}"
        };
    }

    private static void WorldDrawConditionalBadgeCluster(ImDrawListPtr dl,WorldConditionalLinkEntry e,Vector2 midpoint,Vector2 lineA,Vector2 lineB,float opacity)
    {
        string[] cats=WorldConditionalSlugcatTokens(e.Slugcats);Vector2 d=lineB-lineA;Vector2 n=d.LengthSquared()>.001f?Vector2.Normalize(new Vector2(-d.Y,d.X)):Vector2.UnitY;
        float radius=Math.Clamp(7f+worldZoom*1.5f,7f,10f),spacing=radius*1.75f;
        for(int i=0;i<cats.Length;i++)
        {
            float off=(i-(cats.Length-1)*.5f)*spacing;Vector2 c=midpoint+n*off;
            WorldDrawConditionalSlugcatIcon(dl,cats[i],c,radius,opacity);WorldDrawConditionalOperationMark(dl,e.Kind,c,radius,opacity);
            if(ImGui.IsMouseHoveringRect(c-new Vector2(radius+6),c+new Vector2(radius+6)))RexImGui.SetTooltip(WorldConditionalTooltip(e,cats[i]));
        }
    }

    private static bool WorldClipConditionalLineToCanvas(ref Vector2 a,ref Vector2 b,float pad=48f)
    {
        if(!float.IsFinite(a.X)||!float.IsFinite(a.Y)||!float.IsFinite(b.X)||!float.IsFinite(b.Y))return false;
        Vector2 mn=ImGui.GetWindowPos()+ImGui.GetWindowContentRegionMin()-new Vector2(pad);
        Vector2 mx=ImGui.GetWindowPos()+ImGui.GetWindowContentRegionMax()+new Vector2(pad);
        Vector2 d=b-a;float t0=0f,t1=1f;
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

    private static void WorldDrawConditionalAltLine(ImDrawListPtr dl,WorldConditionalLinkEntry e,Vector2 a,Vector2 b,float opacity)
    {
        string[] cats=WorldConditionalSlugcatTokens(e.Slugcats);if(cats.Length==0)return;
        if(!WorldClipConditionalLineToCanvas(ref a,ref b))return;
        uint shadow=WorldLayoutColorAlpha(0xD0000000u,opacity);dl.AddLine(a,b,shadow,5.2f);
        for(int i=0;i<cats.Length;i++)
        {
            float t0=i/(float)cats.Length,t1=(i+1)/(float)cats.Length;Vector2 p0=Vector2.Lerp(a,b,t0),p1=Vector2.Lerp(a,b,t1);
            dl.AddLine(p0,p1,WorldConditionalSlugcatColor(cats[i],opacity),2.8f);
        }
        Vector2 mid=(a+b)*.5f;WorldDrawConditionalBadgeCluster(dl,e,mid,a,b,opacity);
    }

    private static int WorldConditionalFirstTargetExit(WorldRoom room,string target)
    {
        if(room==null||string.IsNullOrWhiteSpace(target))return -1;
        for(int i=0;i<room.Connections.Count;i++)if((room.Connections[i]??string.Empty).Trim().Equals(target.Trim(),StringComparison.OrdinalIgnoreCase))return i;
        return -1;
    }

    private static int WorldConditionalDisconnectedExitIndex(WorldRoom room,int ordinal)
    {
        if(room==null||ordinal<1)return -1;int n=0;
        for(int i=0;i<room.Connections.Count;i++)if((room.Connections[i]??string.Empty).Trim().Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)){n++;if(n==ordinal)return i;}
        return -1;
    }

    private static IEnumerable<(WorldRoom Source,int SourceExit,WorldRoom Target,int TargetExit)> WorldConditionalIncomingEdges(WorldRoom target)
    {
        if(target==null)yield break;
        foreach(WorldRoom source in worldRooms)
        {
            if(source==null||ReferenceEquals(source,target)||!WorldRoomMatchesFilter(source))continue;
            for(int i=0;i<source.Connections.Count;i++)
            {
                if(!(source.Connections[i]??string.Empty).Trim().Equals(target.Name,StringComparison.OrdinalIgnoreCase))continue;
                yield return (source,i,target,WorldFindReciprocalExit(source,i,target));
            }
        }
    }

    private static bool WorldConditionalBaseEdgeScreen(WorldRoom source,int sourceExit,WorldRoom target,int targetExit,Vector2 canvasMin,out Vector2 a,out Vector2 b)
    {
        a=b=Vector2.Zero;if(source==null||target==null)return false;
        Vector2 aw=WorldExitPoint(source,sourceExit,WorldRoomCenter(target));
        Vector2 bw=targetExit>=0?WorldExitPoint(target,targetExit,WorldRoomCenter(source)):WorldExitPoint(target,-1,WorldRoomCenter(source));
        a=canvasMin+worldPan+aw*worldZoom;b=canvasMin+worldPan+bw*worldZoom;return true;
    }

    private static float WorldConditionalOpacity(params WorldRoom[] rooms)
    {
        float o=1f;foreach(WorldRoom r in rooms)if(r!=null)o=Math.Min(o,WorldLayoutRoomOpacity(r));return o;
    }

    private static float WorldConditionalEntryOpacity(WorldConditionalLinkEntry e,params WorldRoom[] rooms)
        => WorldConditionalOpacity(rooms)*WorldConditionalTimelineEmphasis(e);

    private static void WorldConditionalParallelLane(Vector2 a,Vector2 b,float signedOffset,out Vector2 ao,out Vector2 bo)
    {
        Vector2 d=b-a;Vector2 n=d.LengthSquared()>.001f?Vector2.Normalize(new Vector2(-d.Y,d.X)):Vector2.UnitY;
        Vector2 off=n*signedOffset;ao=a+off;bo=b+off;
    }

    private static void WorldDrawRoomWideConditionalMarkers(ImDrawListPtr dl,WorldConditionalLinkEntry e,WorldRoom room,Vector2 canvasMin)
    {
        // Room-wide conditions still belong to the room, but the editor visualizes them on the
        // incoming authored connection(s).  Use a parallel slugcat-coloured lane rather than only
        // a badge so HIDEROOM/EXCLUSIVEROOM never look like a missing condition.
        var incoming=WorldConditionalIncomingEdges(room).ToList();
        float side=e.Kind==WorldConditionalLinkKind.HideRoom?-1f:1f;
        float offset=Math.Clamp(4.5f+worldZoom*.45f,4.5f,7f)*side;
        if(incoming.Count>0)
        {
            foreach(var edge in incoming)
            {
                if(!WorldConditionalBaseEdgeScreen(edge.Source,edge.SourceExit,edge.Target,edge.TargetExit,canvasMin,out Vector2 a,out Vector2 b))continue;
                WorldConditionalParallelLane(a,b,offset,out Vector2 ao,out Vector2 bo);
                WorldDrawConditionalAltLine(dl,e,ao,bo,WorldConditionalEntryOpacity(e,edge.Source,room));
            }
            return;
        }
        // One-way/custom worlds can have no incoming edge. Draw a short coloured ownership lane
        // through the room rather than making the condition disappear.
        Vector2 c=canvasMin+worldPan+WorldRoomCenter(room)*worldZoom;
        WorldDrawConditionalAltLine(dl,e,c-new Vector2(26,0),c+new Vector2(26,0),WorldConditionalEntryOpacity(e,room));
    }

    private static void WorldDrawConditionalSlugcatIconsOnly(ImDrawListPtr dl,WorldConditionalLinkEntry e,Vector2 midpoint,Vector2 lineA,Vector2 lineB,float opacity)
    {
        string[] cats=WorldConditionalSlugcatTokens(e.Slugcats);
        if(cats.Length==0)return;
        Vector2 d=lineB-lineA;
        Vector2 n=d.LengthSquared()>.001f?Vector2.Normalize(new Vector2(-d.Y,d.X)):Vector2.UnitY;
        float radius=Math.Clamp(7f+worldZoom*1.5f,7f,10f),spacing=radius*1.75f;
        for(int i=0;i<cats.Length;i++)
        {
            float off=(i-(cats.Length-1)*.5f)*spacing;
            Vector2 c=midpoint+n*off;
            WorldDrawConditionalSlugcatIcon(dl,cats[i],c,radius,opacity);
            if(ImGui.IsMouseHoveringRect(c-new Vector2(radius+6),c+new Vector2(radius+6)))RexImGui.SetTooltip(WorldConditionalTooltip(e,cats[i]));
        }
    }

    private static void WorldDrawExclusiveRoomIcons(ImDrawListPtr dl,WorldRoom room,Vector2 canvasMin)
    {
        if(room==null)return;
        bool explicitTimeline=WorldHasExplicitVisualTimeline();
        string timeline=explicitTimeline?WorldVisualTimeline():string.Empty;
        List<(string Cat,WorldConditionalLinkEntry Entry)> pairs=null;
        HashSet<string> seen=null;

        // Called for every visible room. Keep the overwhelmingly common no-EXCLUSIVEROOM path
        // allocation-free and scan the conditional list only once. Lists are created lazily only
        // after the first actual matching entry is found.
        foreach(WorldConditionalLinkEntry entry in worldConditionalLinks)
        {
            if(entry==null||entry.Kind!=WorldConditionalLinkKind.ExclusiveRoom||
               !entry.RoomName.Equals(room.Name,StringComparison.OrdinalIgnoreCase))continue;
            if(explicitTimeline&&(!WorldConditionalSourceActive(entry)||!WorldConditionalTimelineMatches(entry.Slugcats,timeline)))continue;
            foreach(string cat in WorldConditionalSlugcatTokens(entry.Slugcats))
            {
                string normalized=WorldNormalizeTimelineToken(cat);if(string.IsNullOrWhiteSpace(normalized))normalized=cat;
                seen??=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if(!seen.Add(normalized))continue;
                pairs??=new List<(string Cat,WorldConditionalLinkEntry Entry)>();
                pairs.Add((normalized,entry));
            }
        }
        if(pairs==null||pairs.Count==0)return;

        Vector2 pos=canvasMin+worldPan+WorldRoomVisualPos(room)*worldZoom;
        Vector2 size=WorldRoomVisualSize(room)*worldZoom;
        float fs=ImGui.GetFontSize()*Math.Clamp(worldZoom,.48f,.95f);
        float radius=Math.Clamp(7f+worldZoom*1.5f,7f,10f),spacing=radius*2.15f;
        float labelTop=pos.Y-Math.Max(11f,fs+1f);
        Vector2 center=new(pos.X+size.X*.5f,labelTop-radius-3f);
        for(int i=0;i<pairs.Count;i++)
        {
            Vector2 c=center+new Vector2((i-(pairs.Count-1)*.5f)*spacing,0);
            WorldDrawConditionalSlugcatIcon(dl,pairs[i].Cat,c,radius,1f);
            if(ImGui.IsMouseHoveringRect(c-new Vector2(radius+4),c+new Vector2(radius+4)))
                RexImGui.SetTooltip(WorldConditionalTooltip(pairs[i].Entry,pairs[i].Cat));
        }
    }

    private static int WorldConditionalMappedDestinationExit(WorldConditionalLinkEntry primary,WorldRoom destination,WorldRoom incoming)
    {
        if(primary==null||destination==null||incoming==null)return -1;
        for(int i=0;i<destination.Connections.Count;i++)if((destination.Connections[i]??string.Empty).Trim().Equals(incoming.Name,StringComparison.OrdinalIgnoreCase))return i;
        foreach(var route in worldConditionalLinks)
        {
            if(route==null||route.Kind!=WorldConditionalLinkKind.ConnectDisconnectedExit||!WorldConditionalAppliesToVisualTimeline(route))continue;
            if(!route.Slugcats.Equals(primary.Slugcats,StringComparison.OrdinalIgnoreCase)||!route.RoomName.Equals(destination.Name,StringComparison.OrdinalIgnoreCase)||!route.Destination.Equals(incoming.Name,StringComparison.OrdinalIgnoreCase))continue;
            if(int.TryParse(route.Target,NumberStyles.Integer,CultureInfo.InvariantCulture,out int ordinal))return WorldConditionalDisconnectedExitIndex(destination,ordinal);
        }
        return -1;
    }

    private static void WorldDrawReplaceRoomConditional(ImDrawListPtr dl,WorldConditionalLinkEntry e,WorldRoom original,Vector2 canvasMin)
    {
        if(!worldRoomByName.TryGetValue(e.Destination??string.Empty,out WorldRoom replacement)||replacement==null||!WorldRoomMatchesFilter(replacement))
        {
            Vector2 c=canvasMin+worldPan+WorldRoomCenter(original)*worldZoom;WorldDrawConditionalBadgeCluster(dl,e,c,c-new Vector2(20,0),c+new Vector2(20,0),WorldConditionalEntryOpacity(e,original));return;
        }
        var incoming=WorldConditionalIncomingEdges(original).ToList();
        bool drewMapped=false;
        foreach(var edge in incoming)
        {
            Vector2 aw=WorldExitPoint(edge.Source,edge.SourceExit,WorldRoomCenter(original));
            int mappedExit=WorldConditionalMappedDestinationExit(e,replacement,edge.Source);
            // New normal connections to the replaced room must NOT inherit a guessed conditional
            // destination. Only an actual reciprocal or an authored DISCONNECTED mapping gets a route.
            if(mappedExit<0)continue;
            Vector2 bw=WorldExitPoint(replacement,mappedExit,aw);
            Vector2 a=canvasMin+worldPan+aw*worldZoom,b=canvasMin+worldPan+bw*worldZoom;
            WorldDrawConditionalAltLine(dl,e,a,b,WorldConditionalEntryOpacity(e,edge.Source,original,replacement));drewMapped=true;
        }
        if(!drewMapped)
        {
            // The REPLACEROOM condition itself still exists even when none of its entrances can be
            // mapped yet. Show one room-to-room conditional line instead of making the condition vanish
            // or pretending that a newly connected source already owns a shortcut on the replacement.
            Vector2 ow=WorldRoomCenter(original),rw=WorldExitPoint(replacement,-1,ow);
            Vector2 a=canvasMin+worldPan+ow*worldZoom,b=canvasMin+worldPan+rw*worldZoom;
            WorldDrawConditionalAltLine(dl,e,a,b,WorldConditionalEntryOpacity(e,original,replacement));
        }
    }

    private static void WorldDrawConnectionConditional(ImDrawListPtr dl,WorldConditionalLinkEntry e,WorldRoom source,Vector2 canvasMin)
    {
        int exit=-1;
        if(e.Kind==WorldConditionalLinkKind.ConnectDisconnectedExit)
        {
            if(int.TryParse(e.Target,NumberStyles.Integer,CultureInfo.InvariantCulture,out int ordinal))exit=WorldConditionalDisconnectedExitIndex(source,ordinal);
        }
        else exit=WorldConditionalFirstTargetExit(source,e.Target);

        Vector2 sourceWorld=exit>=0?WorldExitPoint(source,exit,WorldRoomCenter(source)):WorldRoomCenter(source);
        Vector2 a=canvasMin+worldPan+sourceWorld*worldZoom;

        if(e.Kind==WorldConditionalLinkKind.DisconnectConnection)
        {
            if(worldRoomByName.TryGetValue(e.Target??string.Empty,out WorldRoom oldTarget)&&oldTarget!=null&&WorldRoomMatchesFilter(oldTarget))
            {
                int bi=exit>=0?WorldFindReciprocalExit(source,exit,oldTarget):-1;
                Vector2 bw=bi>=0?WorldExitPoint(oldTarget,bi,WorldRoomCenter(source)):WorldExitPoint(oldTarget,-1,sourceWorld);
                Vector2 b=canvasMin+worldPan+bw*worldZoom;
                WorldConditionalParallelLane(a,b,-Math.Clamp(4.5f+worldZoom*.45f,4.5f,7f),out Vector2 ao,out Vector2 bo);
                WorldDrawConditionalAltLine(dl,e,ao,bo,WorldConditionalEntryOpacity(e,source,oldTarget));
            }
            else
            {
                // Broken/external target: keep a visible coloured stub anchored to the authored room.
                WorldDrawConditionalAltLine(dl,e,a-new Vector2(22,0),a+new Vector2(22,0),WorldConditionalEntryOpacity(e,source));
            }
            return;
        }

        if(!worldRoomByName.TryGetValue(e.Destination??string.Empty,out WorldRoom destination)||destination==null||!WorldRoomMatchesFilter(destination))
        {
            WorldDrawConditionalAltLine(dl,e,a-new Vector2(22,0),a+new Vector2(22,0),WorldConditionalEntryOpacity(e,source));
            return;
        }

        int mappedExit=WorldConditionalMappedDestinationExit(e,destination,source);
        // If the exact destination shortcut cannot be resolved, the editor still draws the authored
        // condition to the nearest room edge. This is a visualization fallback only; serialization
        // remains untouched and we do not invent a new connection/shortcut.
        Vector2 destWorld=mappedExit>=0?WorldExitPoint(destination,mappedExit,sourceWorld):WorldExitPoint(destination,-1,sourceWorld);
        Vector2 bScreen=canvasMin+worldPan+destWorld*worldZoom;
        WorldDrawConditionalAltLine(dl,e,a,bScreen,WorldConditionalEntryOpacity(e,source,destination));
    }

    private static void WorldDrawConditionalLinkVisuals(ImDrawListPtr dl,Vector2 canvasMin)
    {
        if(worldEditMode==WorldEditMode.Map||worldConditionalLinks.Count==0)return;
        if(!worldPostLoadSafeDraw)WorldPrepareConditionalSlugcatIcon();

        // EXCLUSIVEROOM is room metadata, not a route. Show compact campaign icons immediately
        // above the room name instead of drawing a fake connection/lane across the canvas.
        foreach(WorldRoom room in worldRooms)
        {
            if(room==null||!WorldRoomMatchesFilter(room))continue;
            // WorldDrawExclusiveRoomIcons already performs the exact filtering and returns immediately
            // when no exclusive entry exists. Avoid a second full conditional-list scan per room.
            WorldDrawExclusiveRoomIcons(dl,room,canvasMin);
        }

        if(!worldShowConnections)return;
        foreach(WorldConditionalLinkEntry e in worldConditionalLinks)
        {
            if(e==null||e.Kind==WorldConditionalLinkKind.ExclusiveRoom||string.IsNullOrWhiteSpace(e.RoomName)||!worldRoomByName.TryGetValue(e.RoomName,out WorldRoom source)||source==null)continue;
            bool activeTimeline=WorldConditionalAppliesToVisualTimeline(e);
            bool selectedContext=WorldConditionalTouchesSelectedRoom(e);
            // Global canvas stays on one coherent story topology.  Conditions from other campaigns
            // are shown only while inspecting a room they touch, which preserves authoring access
            // without drawing every mutually-exclusive route across the whole region at once.
            if(!activeTimeline&&!selectedContext)continue;
            bool sourceActive=WorldRoomMatchesFilter(source);
            // Never draw routes/markers from a room that is not part of the active WorldLoader
            // topology. Other-timeline conditions remain editable from their timeline, but do not
            // leak geometry into this campaign's canvas.
            if(!sourceActive)continue;
            switch(e.Kind)
            {
                case WorldConditionalLinkKind.HideRoom:
                    WorldDrawRoomWideConditionalMarkers(dl,e,source,canvasMin);break;
                case WorldConditionalLinkKind.ReplaceRoom:
                    WorldDrawReplaceRoomConditional(dl,e,source,canvasMin);break;
                case WorldConditionalLinkKind.ReplaceConnection:
                case WorldConditionalLinkKind.DisconnectConnection:
                case WorldConditionalLinkKind.ConnectDisconnectedExit:
                    WorldDrawConnectionConditional(dl,e,source,canvasMin);break;
            }
        }
    }

}
