using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using ImGuiNET;
using Veldrid;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.360 - RMB den creature list follows the selected World timeline; other timeline-only spawns stay hidden.
    // 0.3.359 - Timeline selector switches immediately; unsaved HUD-map edits are handled as in-memory drafts by Map mode.
    private enum WorldEditMode { Layout, Map, Creatures }

    private sealed class WorldDenSpot
    {
        public int AbstractNode;
        public Vector2 Tile;
        public bool GarbageHole;
    }

    private sealed class WorldCreatureSpawn
    {
        public string Room = string.Empty;
        public int DenNode;
        public string Type = string.Empty;
        // Preserve Rain World source spelling + optional spawn-data when moving between simple and LINEAGE formats.
        public string RawType = string.Empty;
        public string SpawnData = string.Empty;
        public int Amount = 1;
        public bool EditableSimple = true;
        public bool Lineage;
        // Exact raw preprocessing prefix, e.g. "(Saint)" or "{PostBathScene}". Empty = global.
        public string SourcePrefix = string.Empty;
        public string Context = string.Empty;
        // LINEAGE source identity + source-faithful progression chance.
        public int SourceLineIndex = -1;
        public int LineageStageIndex = -1;
        public int LineageStageCount;
        public float LineageChance;
        // Pending lineages use a stable in-memory group id so multiple stages serialize as one LINEAGE row.
        public int LineageGroupId;
        // True only for a stage appended to an already-authored LINEAGE row before Save World.
        public bool PendingLineageStage;
    }

    private sealed class WorldLineageEdit
    {
        public int SourceLineIndex = -1;
        public int StageIndex = -1;
        public bool Remove;
        public bool ChanceChanged;
        public float Chance;
        // A timeline preprocessor belongs to the whole LINEAGE line in Rain World's original world format.
        public bool PrefixChanged;
        public string SourcePrefix = string.Empty;
        // Spawn-data belongs to an individual LINEAGE stage (e.g. {Night}, {Mean:1.0}).
        // Keep it as a staged source edit so changing one stage never rebuilds/normalizes
        // unrelated stages in the authored row.
        public bool SpawnDataChanged;
        public string SpawnData = string.Empty;
    }

    private const string WorldOffscreenRoom = "OFFSCREEN";
    private const int WorldOffscreenDenNode = 0;

    // Assembly 1.11.8 authoritative CreatureTemplate.Type registrations:
    // CreatureTemplate.Type + DLCSharedEnums + MoreSlugcatsEnums + WatcherEnums.
    // StandardGroundCreature/LizardTemplate are abstract templates, not real world spawns.
    // JellyFish is an AbstractPhysicalObject, not CreatureTemplate.Type, so it is intentionally absent.
    private static readonly string[] WorldCreatureTypes =
    {
        "Slugcat","PinkLizard","GreenLizard","BlueLizard","YellowLizard","WhiteLizard","RedLizard","BlackLizard","Salamander","CyanLizard",
        "Fly","Leech","SeaLeech","Snail","Vulture","GarbageWorm","LanternMouse","CicadaA","CicadaB","Spider","JetFish","BigEel","Deer","TubeWorm",
        "DaddyLongLegs","BrotherLongLegs","TentaclePlant","PoleMimic","MirosBird","TempleGuard","Centipede","RedCentipede","Centiwing","SmallCentipede",
        "Scavenger","Overseer","VultureGrub","EggBug","BigSpider","SpitterSpider","SmallNeedleWorm","BigNeedleWorm","DropBug","KingVulture","Hazer",
        "MirosVulture","SpitLizard","EelLizard","MotherSpider","TerrorLongLegs","AquaCenti","StowawayBug","ScavengerElite","Inspector","Yeek","BigJelly","JungleLeech","ZoopLizard",
        "HunterDaddy","FireBug","SlugNPC","ScavengerKing","TrainLizard",
        "DrillCrab","TowerCrab","Barnacle","SandGrub","BigSandGrub","BigMoth","SmallMoth","BoxWorm","FireSprite","Rattler","SkyWhale","ScavengerTemplar",
        "ScavengerDisciple","Loach","RotLoach","BlizzardLizard","BasiliskLizard","IndigoLizard","PeachLizard","Rat","Frog","Tardigrade","GrappleSnake",
        "Millipede","Angler","RippleSpider","MothGrub"
    };

    private static readonly Dictionary<string,List<WorldDenSpot>> worldCreatureDenSpots = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<WorldCreatureSpawn> worldExistingCreatureSpawns = new();
    private static readonly List<WorldCreatureSpawn> worldPendingCreatureAdds = new();
    private static readonly List<WorldCreatureSpawn> worldPendingCreatureRemovals = new();
    private static readonly List<WorldLineageEdit> worldPendingLineageEdits = new();
    private static WorldEditMode worldEditMode = WorldEditMode.Layout;
    private static string worldSelectedCreatureType = "GreenLizard";
    private static string worldSelectedTimeline = "NULL";
    private static bool worldTimelineAddOpen;
    private static string worldTimelineAddBuffer = string.Empty;
    private static string worldTimelineAddError = string.Empty;
    private static bool worldDirtyCreatures;
    // Creature icons use a private atlas cache. The shared creatureAtlasCache is cleared by
    // Map/Rendered mode switches and by the memory-pressure purge, which made the palette lose
    // icons depending on which mode was visited last. These bindings are never touched by them.
    private static RainWorldFutileAtlasCache worldCreatureIconAtlas;
    private static readonly Dictionary<Texture,IntPtr> worldCreatureIconBindings=new(ReferenceEqualityComparer<Texture>.Instance);
    private static string worldCreatureIconRoot=string.Empty;
    private static bool worldCreatureIconsPrepared;
    private static long worldCreatureIconsRetryAt;
    private static string worldCreatureDataPath = string.Empty;
    private static string worldDenMenuRoom = string.Empty;
    private static int worldDenMenuNode = -1;
    private static int worldDenMenuSelectedIndex;
    private static string worldDenTimelineCustomBuffer = string.Empty;
    private static string worldDenTimelineCustomError = string.Empty;
    private static string worldCreatureSearch = string.Empty;
    private static readonly List<string> worldManualCreatureTypes = new();
    private static string worldCustomCreatureBuffer = string.Empty;
    private static string worldCustomCreatureError = string.Empty;
    private static string worldDenLineageStageSearch = string.Empty;
    private static string worldDenSpawnDataBuffer = string.Empty; // custom tag entry
    private static string worldDenSpawnDataSelectionKey = string.Empty;
    // Dear ImGui popups are scoped to the window/ID stack that opens them. The OFFSCREEN button
    // lives in the right panel while the den popup is drawn in the canvas, so defer OpenPopup until
    // WorldDrawDenCreatureMenuPopup runs inside the canvas. Physical den RMB uses the same path.
    private static bool worldDenMenuOpenPending;
    // DevInterface.MapPage creates OffScreenDen_<region> as a real RoomPanel and then loads its
    // authored devPos from map_<region>[-timeline].txt. REX mirrors that exact position as a
    // selectable Creatures-mode node instead of inventing a fixed corner.
    private static Vector2 worldOffscreenCreatureNodeEditorPos = Vector2.Zero;
    // Canonical (Y-up) MapPage position of OffScreenDen_<region>. This is separate from the
    // DevTools/devPos node position above: World.LoadMapConfig uses canonPos for runtime HUD
    // normalization, while the Creatures-mode node intentionally follows devPos.
    private static Vector2 worldOffscreenCreatureNodeCanonPos = Vector2.Zero;
    private static bool worldOffscreenCreatureNodeHasCanonPos;
    private static bool worldOffscreenCreatureNodeHasAuthoredPos;
    private static string worldOffscreenCreatureNodeMapKey = string.Empty;
    private static bool worldOffscreenCreatureNodeSelected;
    private static int worldNextPendingLineageId = 1;

    private static string WorldCreatureDisplayName(string type)
    {
        var info=RainWorldCreatureCatalog.Get(type);
        if(info!=null&&!string.IsNullOrWhiteSpace(info.DisplayName))
        {
            if(type.Equals("SlugNPC",StringComparison.OrdinalIgnoreCase))return "Slug NPC";
            return info.DisplayName;
        }
        if(string.IsNullOrWhiteSpace(type))return "Unknown";
        var chars=new List<char>(type.Length+8);
        for(int i=0;i<type.Length;i++)
        {
            char c=type[i];
            if(i>0&&char.IsUpper(c)&&(char.IsLower(type[i-1])||(i+1<type.Length&&char.IsLower(type[i+1]))))chars.Add(' ');
            chars.Add(c);
        }
        return new string(chars.ToArray());
    }

    // CreatureSymbol.SpriteNameOfCreature + MoreSlugcatsCreatures + WatcherCreatures, intData=0.
    // Some Watcher creatures intentionally return Futile_White in the game (no dedicated kill icon).
    private static string WorldCreatureIconName(string type) => type switch
    {
        "Slugcat" or "HunterDaddy" or "SlugNPC" => "Kill_Slugcat",
        "GreenLizard" => "Kill_Green_Lizard",
        "PinkLizard" or "BlueLizard" or "CyanLizard" or "RedLizard" or "TrainLizard" => "Kill_Standard_Lizard",
        "WhiteLizard" or "ZoopLizard" => "Kill_White_Lizard",
        "BlackLizard" => "Kill_Black_Lizard",
        "YellowLizard" => "Kill_Yellow_Lizard",
        "Salamander" or "EelLizard" => "Kill_Salamander",
        "Scavenger" => "Kill_Scavenger",
        "Vulture" => "Kill_Vulture",
        "KingVulture" => "Kill_KingVulture",
        "CicadaA" or "CicadaB" => "Kill_Cicada",
        "Snail" => "Kill_Snail",
        "Centiwing" or "AquaCenti" => "Kill_Centiwing",
        "SmallCentipede" or "Centipede" => "Kill_Centipede1",
        "RedCentipede" => "Kill_Centipede3",
        "BrotherLongLegs" or "DaddyLongLegs" or "TerrorLongLegs" => "Kill_Daddy",
        "LanternMouse" => "Kill_Mouse",
        "GarbageWorm" => "Kill_Garbageworm",
        "Fly" => "Kill_Bat",
        "Leech" or "SeaLeech" or "JungleLeech" => "Kill_Leech",
        "Spider" => "Kill_SmallSpider",
        "JetFish" => "Kill_Jetfish",
        "BigEel" => "Kill_BigEel",
        "Deer" => "Kill_RainDeer",
        "TubeWorm" => "Kill_Tubeworm",
        "TentaclePlant" => "Kill_TentaclePlant",
        "PoleMimic" => "Kill_PoleMimic",
        "MirosBird" or "MirosVulture" => "Kill_MirosBird",
        "Overseer" => "Kill_Overseer",
        "VultureGrub" => "Kill_VultureGrub",
        "EggBug" => "Kill_EggBug",
        "BigSpider" or "SpitterSpider" or "MotherSpider" => "Kill_BigSpider",
        "BigNeedleWorm" => "Kill_NeedleWorm",
        "SmallNeedleWorm" => "Kill_SmallNeedleWorm",
        "DropBug" => "Kill_DropBug",
        "Hazer" => "Kill_Hazer",
        "StowawayBug" => "Kill_Stowaway",
        "ScavengerElite" => "Kill_ScavengerElite",
        "SpitLizard" => "Kill_Spit_Lizard",
        "Inspector" => "Kill_Inspector",
        "Yeek" => "Kill_Yeek",
        "BigJelly" => "Kill_BigJellyFish",
        "FireBug" => "Kill_FireBug",
        "ScavengerKing" => "Kill_ScavengerKing",
        "Barnacle" => "Kill_Barnacle",
        "DrillCrab" or "TowerCrab" => "Kill_DrillCrab",
        "SandGrub" => "Kill_SandGrub",
        "BigSandGrub" => "Kill_BigSandGrub",
        "BigMoth" => "Kill_BigMoth",
        "SmallMoth" => "Kill_SmallMoth",
        "BoxWorm" => "Kill_BoxWorm",
        "FireSprite" => "Kill_FireSprite",
        "SkyWhale" => "Kill_SkyWhale",
        "ScavengerTemplar" => "Kill_ScavengerTemplar",
        "ScavengerDisciple" => "Kill_ScavengerDisciple",
        "BlizzardLizard" => "Kill_BlizzardLizard",
        "BasiliskLizard" => "Kill_Basilisk",
        "IndigoLizard" => "Kill_IndigoLizard",
        "PeachLizard" => "Kill_PeachLizard",
        "Rat" => "Kill_Rat",
        "Frog" => "Kill_Frog",
        "Loach" => "Kill_Loach",
        "RotLoach" => "Kill_RotLoach",
        "Rattler" => "Kill_Rattler",
        "Tardigrade" => "Kill_Tardigrade",
        "Angler" => "Kill_Angler",
        "MothGrub" => "Kill_MothGrub",
        // Assembly returns Futile_White for these/no dedicated CreatureSymbol sprite.
        "TempleGuard" or "GrappleSnake" or "Millipede" or "RippleSpider" => "Futile_White",
        _ => "Futile_White"
    };

    private static bool WorldTryCreatureIcon(string type,out IntPtr binding,out RainWorldFutileAtlasCache.Element element)
    {
        binding=IntPtr.Zero;element=null;
        if(renderer==null||core==null||gd==null)return false;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        if(worldCreatureIconAtlas==null||!string.Equals(root,worldCreatureIconRoot,StringComparison.OrdinalIgnoreCase))
        {
            foreach(var kv in worldCreatureIconBindings){try{renderer.RemoveImGuiBinding(kv.Key);}catch{}}
            worldCreatureIconBindings.Clear();
            try{worldCreatureIconAtlas?.Dispose();}catch{}
            worldCreatureIconAtlas=new RainWorldFutileAtlasCache(gd);
            worldCreatureIconRoot=root;
            worldCreatureIconAtlas.SetRoot(root);
            worldCreatureIconsPrepared=false;
        }
        string icon=WorldCreatureIconName(type);
        if(!worldCreatureIconAtlas.TryGet(icon,out var e)||e?.Texture==null)
        {
            // Vanilla/Watcher atlases can become resolvable after another edit mode has run its
            // scans. Ask for a retry instead of remembering this as a permanent miss.
            if(Environment.TickCount64>=worldCreatureIconsRetryAt)worldCreatureIconsRetryAt=Environment.TickCount64+1500;
            return false;
        }
        if(!worldCreatureIconBindings.TryGetValue(e.Texture,out binding))
        {binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,e.Texture);worldCreatureIconBindings[e.Texture]=binding;}
        element=e;return binding!=IntPtr.Zero;
    }

    private static void WorldPrepareCreatureIcons()
    {
        if(renderer==null||core==null||gd==null)return;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        if(worldCreatureIconAtlas==null||!string.Equals(root,worldCreatureIconRoot,StringComparison.OrdinalIgnoreCase))
        {
            worldCreatureIconsPrepared=false;worldCreatureIconsRetryAt=0;
            return; // WorldTryCreatureIcon rebuilds the private atlas on its next lookup.
        }
        if(worldCreatureIconsPrepared&&Environment.TickCount64<worldCreatureIconsRetryAt)return;
        try
        {
            string[] names=WorldCreatureTypes.Select(WorldCreatureIconName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            worldCreatureIconAtlas.ForgetMisses(names);
            worldCreatureIconAtlas.PrepareMany(names);
            worldCreatureIconsPrepared=true;
            worldCreatureIconsRetryAt=Environment.TickCount64+3000;
        }
        catch(Exception ex){Log("WORLD creature icon preload failed: "+ex.Message);}
    }

    // Kept for the global transient GPU purge: it can no longer drop the private icon cache,
    // but a forced retry here makes sure a half-resolved palette completes promptly.
    public static void WorldResetCreatureIcons(){worldCreatureIconsPrepared=false;worldCreatureIconsRetryAt=0;}

    private static int WorldRuntimeGarbageNodeIndex(WorldRoom room)
    {
        try
        {
            if(room==null||!room.GeometryRuntimeFormat||string.IsNullOrWhiteSpace(room.RoomTxtPath)||!File.Exists(room.RoomTxtPath))return -1;
            // Only the runtime node table is needed here. The last room line can contain a huge
            // packed geometry payload, so never File.ReadAllLines() just to inspect line 5/9.
            var head=new List<string>(10);
            using(var reader=new StreamReader(room.RoomTxtPath,Encoding.UTF8,true,32768))
                for(int i=0;i<10&&!reader.EndOfStream;i++)head.Add(reader.ReadLine()??string.Empty);
            string[] lines=head.ToArray();
            string conn=lines.Length==8?(lines.Length>5?lines[5]:string.Empty):(lines.Length>9?lines[9]:string.Empty);
            if(string.IsNullOrWhiteSpace(conn))return -1;
            string[] p=conn.Split('|');if(p.Length<4||!int.TryParse(p[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out int count))return -1;
            for(int i=0;i<count&&i+3<p.Length;i++)
            {
                string[] n=p[i+3].Split(',');
                if(n.Length>0&&int.TryParse(n[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int nodeType)&&nodeType==7)return i; // AbstractRoomNode.Type.GarbageHoles
            }
        }
        catch{}
        return -1;
    }

    private static void WorldRefreshCreatureDenMetadata(WorldRoom room,ParsedGeometry pg)
    {
        if(room==null||pg==null)return;
        var spots=new List<WorldDenSpot>();
        int exitCount=0;
        for(int y=pg.Height-1;y>=0;y--)for(int x=0;x<pg.Width;x++)if(WorldCellHas(pg.Cells[0,x,y],6))exitCount++;
        int denOrdinal=0;
        // ShortcutMapper nodesIndex order: all shortCut==2 exits, then all shortCut==3 creature holes,
        // each group scanned Y top->bottom (height-1..0), X left->right.
        for(int y=pg.Height-1;y>=0;y--)for(int x=0;x<pg.Width;x++)
        {
            if(!WorldCellHas(pg.Cells[0,x,y],7))continue;
            spots.Add(new WorldDenSpot{AbstractNode=exitCount+denOrdinal,Tile=new Vector2(x,y),GarbageHole=false});denOrdinal++;
        }
        int garbageNode=WorldRuntimeGarbageNodeIndex(room);
        if(garbageNode>=0)
        {
            for(int y=0;y<pg.Height;y++)for(int x=0;x<pg.Width;x++)if(WorldCellHas(pg.Cells[0,x,y],13))
                spots.Add(new WorldDenSpot{AbstractNode=garbageNode,Tile=new Vector2(x,y),GarbageHole=true});
        }
        // WorldLoad primes independent rooms in parallel; publish only the finished per-room list.
        lock(worldCreatureDenSpots)worldCreatureDenSpots[room.Name]=spots;
    }

    private static IEnumerable<string> WorldSplitSpawnerEntries(string s)
    {
        if(string.IsNullOrWhiteSpace(s))yield break;
        int start=0,brace=0;
        for(int i=0;i<=s.Length;i++)
        {
            if(i<s.Length){if(s[i]=='{')brace++;else if(s[i]=='}'&&brace>0)brace--;}
            if(i==s.Length||(s[i]==','&&brace==0))
            {string q=s[start..i].Trim();if(q.Length>0)yield return q;start=i+1;}
        }
    }

    private static string WorldCanonicalCreatureType(string raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return string.Empty;
        string s=raw.Trim();string exact=WorldCreatureTypes.FirstOrDefault(x=>x.Equals(s,StringComparison.OrdinalIgnoreCase));if(exact!=null)return exact;
        string norm=new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        exact=WorldCreatureTypes.FirstOrDefault(x=>new string(x.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray())==norm);if(exact!=null)return exact;
        string k=s.ToLowerInvariant().Replace("_"," ").Trim();
        return k switch
        {
            "green"=>"GreenLizard","pink"=>"PinkLizard","blue"=>"BlueLizard","yellow"=>"YellowLizard","white"=>"WhiteLizard","red"=>"RedLizard","black"=>"BlackLizard","cyan"=>"CyanLizard",
            "lev" or "leviathan" or "big eel"=>"BigEel","big spider"=>"BigSpider","spitter spider"=>"SpitterSpider","daddy" or "daddy long legs"=>"DaddyLongLegs","bro" or "bro long legs"=>"BrotherLongLegs",
            "garbage worm" or "worm"=>"GarbageWorm","lantern mouse" or "mouse"=>"LanternMouse","jet fish"=>"JetFish","pole mimic" or "mimic"=>"PoleMimic","miros" or "miros bird"=>"MirosBird",
            "red centi" or "red centipede"=>"RedCentipede","sea leech"=>"SeaLeech","small needle"=>"SmallNeedleWorm","big needle" or "needle" or "needle worm"=>"BigNeedleWorm","tube" or "tube worm"=>"TubeWorm",
            "drop wig" or "drop bug"=>"DropBug","egg bug"=>"EggBug","king vulture"=>"KingVulture","tentacle" or "tentacle plant"=>"TentaclePlant","cicada a"=>"CicadaA","cicada b"=>"CicadaB",
            "caramel" or "caramel lizard"=>"SpitLizard","eel" or "eel lizard"=>"EelLizard","strawberry" or "strawberry lizard"=>"ZoopLizard","elite" or "elite scavenger" or "elitescavenger"=>"ScavengerElite","mother spider"=>"MotherSpider","miros vulture"=>"MirosVulture",
            "mother" or "mother long legs" or "terror" or "terror long legs"=>"TerrorLongLegs","aquapede" or "aqua centi" or "aqua centipede"=>"AquaCenti","big jelly" or "large jellyfish"=>"BigJelly","jungle leech"=>"JungleLeech","stowaway" or "stowaway bug"=>"StowawayBug",
            "hunter" or "hunter daddy"=>"HunterDaddy","fire bug" or "hell bug"=>"FireBug","slug npc" or "slugcat npc"=>"SlugNPC","train"=>"TrainLizard",
            "angler fish"=>"Angler","basilisk" or "basilisk lizard"=>"BasiliskLizard","behemoth" or "bigrot" or "rbehemoth" or "rot behemoth"=>"RotLoach","blizard" or "blizzard" or "blizzard lizard"=>"BlizzardLizard",
            "disciple" or "disciple scavenger" or "scavenger disciple"=>"ScavengerDisciple","skink" or "indigo" or "indigo lizard"=>"IndigoLizard","milli"=>"Millipede","peach" or "peach lizard"=>"PeachLizard",
            "templar" or "templar scavenger" or "scavenger templar"=>"ScavengerTemplar","seapig"=>"Tardigrade",
            _=>s
        };
    }

    // DevInterface.RelationshipPage's Offscreen category is exactly CreatureTemplate.hibernateOffScreen.
    // CreatureTemplate inherits this field from its ancestor; StaticWorld explicitly overrides SmallMoth
    // back to false after inheriting BigMoth. Frog is also explicitly false (and has no template ancestor).
    // Keep existing custom OFFSCREEN rows source-faithfully, but require a known effective true value for
    // every new add/move so ordinary den creatures cannot be authored into the virtual den by accident.
    // Overseer is kept as the vanilla exception because official world_OE authors it in OFFSCREEN and
    // WorldLoader itself creates Overseers in world.offScreenDen.
    private static bool WorldCreatureCanUseOffscreen(string type)
    {
        string current=WorldCanonicalCreatureType(type);
        if(string.IsNullOrWhiteSpace(current))return false;
        // Overseer is the one vanilla/Downpour authored exception: world_OE places explicit
        // OFFSCREEN Overseer spawners and WorldLoader also creates guide/ambient Overseers in
        // world.offScreenDen even though the template itself does not set hibernateOffScreen.
        if(current.Equals("Overseer",StringComparison.OrdinalIgnoreCase))return true;
        var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while(!string.IsNullOrWhiteSpace(current)&&visited.Add(current))
        {
            if(current.Equals("SmallMoth",StringComparison.OrdinalIgnoreCase)||current.Equals("Frog",StringComparison.OrdinalIgnoreCase))return false;
            var info=RainWorldCreatureCatalog.Get(current);
            if(info==null)return false;
            if(info.HibernateOffScreen)return true;
            current=info.Ancestor;
        }
        return false;
    }

    private static string WorldCreatureOffscreenBlockedReason(string type)
    {
        // Keep the UI user-facing. The exact CreatureTemplate/hibernateOffScreen validation
        // remains internal, but the old debug explanation is intentionally not surfaced.
        return string.IsNullOrWhiteSpace(type) ? "Select a creature first." : "Cannot place this creature in OFFSCREEN.";
    }

    private static bool WorldCreatureSpawnCanUseOffscreen(WorldCreatureSpawn selected)
    {
        if(selected==null)return false;
        // Never strand an existing authored/modded OFFSCREEN spawn: it remains editable and can be moved out.
        if(WorldIsOffscreenLocation(selected.Room))return true;
        if(!selected.Lineage)return WorldCreatureCanUseOffscreen(selected.Type);
        var stages=WorldLineageStages(selected)
            .Where(stage=>stage!=null&&!WorldRawCreatureType(stage).Equals("NONE",StringComparison.OrdinalIgnoreCase))
            .ToList();
        return stages.Count>0&&stages.All(stage=>WorldCreatureCanUseOffscreen(stage.Type));
    }

    private static void WorldUpdateOffscreenCreatureNodeFromMap(IReadOnlyDictionary<string,WorldMapEntry> map)
    {
        worldOffscreenCreatureNodeEditorPos=Vector2.Zero;
        worldOffscreenCreatureNodeCanonPos=Vector2.Zero;
        worldOffscreenCreatureNodeHasCanonPos=false;
        worldOffscreenCreatureNodeHasAuthoredPos=false;
        worldOffscreenCreatureNodeMapKey=string.Empty;
        if(map==null||map.Count==0)return;
        string exact="OffScreenDen_"+(worldRegion??string.Empty);
        WorldMapEntry entry=null;string key=exact;
        if(!map.TryGetValue(exact,out entry))
        {
            var fallback=map.FirstOrDefault(kv=>kv.Key.StartsWith("OffScreenDen_",StringComparison.OrdinalIgnoreCase));
            if(!string.IsNullOrWhiteSpace(fallback.Key)){key=fallback.Key;entry=fallback.Value;}
        }
        if(entry==null)return;
        worldOffscreenCreatureNodeCanonPos=entry.CanonPos;
        worldOffscreenCreatureNodeHasCanonPos=true;
        Vector2 dev=entry.HasDevPos?entry.DevPos:entry.CanonPos;
        // Rain World's DevInterface is Y-up; the REX World canvas is Y-down, same conversion used
        // for every physical room's authored devPos. This is the exact RoomPanel anchor.
        worldOffscreenCreatureNodeEditorPos=new Vector2(dev.X,-dev.Y);
        worldOffscreenCreatureNodeHasAuthoredPos=true;
        worldOffscreenCreatureNodeMapKey=key;
    }

    private static string WorldTakePreprocessorPrefix(ref string code,out string context)
    {
        var raw=new System.Text.StringBuilder();var notes=new List<string>();code=(code??string.Empty).Trim();
        while(code.Length>1&&(code[0]=='('||code[0]=='{'))
        {
            char close=code[0]=='('?')':'}';int at=code.IndexOf(close,1);if(at<0)break;
            string body=code.Substring(1,at-1).Trim();string token=code[..(at+1)];raw.Append(token);
            notes.Add(code[0]=='('?"Timeline: "+body:"Condition: "+body);code=code[(at+1)..].TrimStart();
        }
        context=string.Join(" | ",notes);return raw.ToString();
    }


    private static string WorldTimelinePrefixForSelection()
        => string.IsNullOrWhiteSpace(worldSelectedTimeline)||worldSelectedTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase)
            ? string.Empty : "("+worldSelectedTimeline+")";

    private static string WorldTimelineClauseFromPrefix(string sourcePrefix)
    {
        string p=sourcePrefix??string.Empty;
        if(p.Length<3||p[0]!='(')return string.Empty;
        int close=p.IndexOf(')',1);
        return close>1?p.Substring(1,close-1).Trim():string.Empty;
    }

    private static string WorldCompatiblePrefixWithTimeline(string sourcePrefix,string timelineClause)
    {
        // Rain World 1.11.8 PreprocessLine accepts the original ordering:
        // optional (Timeline[,Timeline...]) first, then optional {CustomCondition}.
        // Preserve the authored custom-condition token byte-for-byte and never emit RVE-only syntax.
        string p=(sourcePrefix??string.Empty).Trim();
        string condition=string.Empty;
        int openBrace=p.IndexOf('{');
        if(openBrace>=0)
        {
            int closeBrace=p.IndexOf('}',openBrace+1);
            if(closeBrace>openBrace)condition=p.Substring(openBrace,closeBrace-openBrace+1);
        }
        string clause=(timelineClause??string.Empty).Trim();
        return (clause.Length>0?"("+clause+")":string.Empty)+condition;
    }

    private static string WorldPrefixContext(string sourcePrefix)
    {
        string code=(sourcePrefix??string.Empty)+"ROOM";
        WorldTakePreprocessorPrefix(ref code,out string context);
        return string.IsNullOrWhiteSpace(context)?"Global":context;
    }

    private static string WorldTimelineDisplayFromPrefix(string sourcePrefix)
    {
        string clause=WorldTimelineClauseFromPrefix(sourcePrefix);
        if(clause.Length==0)return "General";
        bool exclude=clause.StartsWith("X-",StringComparison.Ordinal);
        string body=exclude?clause[2..]:clause;
        var labels=new List<string>();
        foreach(string raw in body.Split(','))
        {
            string token=raw.Trim();if(token.Length==0)continue;
            labels.Add(RexTimelineCatalog.DisplayName(WorldNormalizeTimelineToken(token)));
        }
        string joined=labels.Count>0?string.Join(", ",labels):body;
        return exclude?"Exclude: "+joined:joined;
    }

    private static WorldLineageEdit WorldFindLineagePrefixEdit(int sourceLine)
        => worldPendingLineageEdits.LastOrDefault(e=>e.SourceLineIndex==sourceLine&&e.PrefixChanged);

    private static string WorldEffectiveSourcePrefix(WorldCreatureSpawn spawn)
    {
        if(spawn==null)return string.Empty;
        if(spawn.Lineage)
        {
            WorldLineageEdit edit=WorldFindLineagePrefixEdit(spawn.SourceLineIndex);
            if(edit!=null&&edit.PrefixChanged)return edit.SourcePrefix??string.Empty;
        }
        return spawn.SourcePrefix??string.Empty;
    }

    private static bool WorldIsOffscreenLocation(string room)
        => !string.IsNullOrWhiteSpace(room)&&room.Equals(WorldOffscreenRoom,StringComparison.OrdinalIgnoreCase);

    private static bool WorldCreatureLocationExists(string room)
        => WorldIsOffscreenLocation(room)||(!string.IsNullOrWhiteSpace(room)&&worldRoomByName.ContainsKey(room));

    private static string WorldCreatureLocationLabel(string room,int den)
        => WorldIsOffscreenLocation(room)?"OFFSCREEN (virtual den)":$"{room} | Den {den}";

    private static string WorldLegacyTimelineFromPlayerNumber(int playerId) => playerId switch
    {
        // Exact BackwardsCompatibilityRemix.ParsePlayerNumber() -> SlugcatStats.SlugcatToTimeline()
        // for the built-in ExtEnum registration order used by Rain World 1.11.8.
        0 => "White",       // White / Survivor
        1 => "Yellow",      // Yellow / Monk
        2 => "Red",         // Red / Hunter
        3 => "White",       // Night falls back to White timeline
        4 => "Rivulet",
        5 => "Artificer",
        6 => "Saint",
        7 => "Spear",
        8 => "Gourmand",
        9 => "White",       // Slugpup falls back to White timeline
        10 => "Inv",        // Sofanthiel
        11 => "Watcher",
        _ => string.Empty
    };

    private static string WorldNormalizeTimelineToken(string raw)
    {
        string s=(raw??string.Empty).Trim();
        if(s.Equals("Survivor",StringComparison.OrdinalIgnoreCase))return "White";
        if(s.Equals("Monk",StringComparison.OrdinalIgnoreCase))return "Yellow";
        if(s.Equals("Hunter",StringComparison.OrdinalIgnoreCase))return "Red";
        if(s.Equals("Spearmaster",StringComparison.OrdinalIgnoreCase))return "Spear";
        if(s.Equals("Sofanthiel",StringComparison.OrdinalIgnoreCase))return "Inv";
        if(s.Equals("Enot",StringComparison.OrdinalIgnoreCase))return "Inv";
        return s;
    }

    // The World Editor timeline has two jobs that intentionally do NOT share the same None semantics.
    // Creature editing keeps the long-standing overview behavior (None = show every authored spawn
    // layer), while the visual world must still resolve to a concrete Rain World story timeline.
    // Rain World's generic/Survivor world is White, so None is White ONLY for room visibility,
    // conditional links, rendered topology and reference-map organization.
    private static string WorldVisualTimeline()
    {
        string raw=string.IsNullOrWhiteSpace(worldSelectedTimeline)||worldSelectedTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase)
            ? "White" : worldSelectedTimeline;
        string normalized=WorldNormalizeTimelineToken(raw);
        return string.IsNullOrWhiteSpace(normalized)?"White":normalized;
    }

    private static string WorldVisualTimelineDisplayName()
        => RexTimelineCatalog.DisplayName(WorldVisualTimeline());

    private static bool WorldHasExplicitVisualTimeline()
        => !string.IsNullOrWhiteSpace(worldSelectedTimeline)&&!worldSelectedTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase);

    private static bool WorldTimelineSourceVisibleForVisual(string sourcePrefix,string timeline)
    {
        // Mirror WorldLoader.PreprocessLine()/TimelineMatch for the timeline clause.  A line without
        // a (...) clause is global.  Custom {...} save-state conditions are preserved by the editor
        // but cannot be resolved without a live RainWorldGame, so they do not alter timeline routing.
        string prefix=sourcePrefix??string.Empty;int open=prefix.IndexOf('(');
        if(open<0)return true;
        int close=prefix.IndexOf(')',open+1);if(close<=open)return true;
        return WorldTimelineClauseMatches(prefix.Substring(open+1,close-open-1),timeline);
    }

    private static bool WorldTimelineSourceVisibleForVisual(string sourcePrefix)
        => WorldTimelineSourceVisibleForVisual(sourcePrefix,WorldVisualTimeline());

    private static bool WorldTimelineClauseMatches(string text,string timeline)
    {
        if(string.IsNullOrWhiteSpace(text)||string.IsNullOrWhiteSpace(timeline)||timeline.Equals("NULL",StringComparison.OrdinalIgnoreCase))return false;
        timeline=WorldNormalizeTimelineToken(timeline);
        string clause=text.Trim();bool exclude=false;
        if(clause.StartsWith("X-",StringComparison.Ordinal)){exclude=true;clause=clause[2..];}
        bool match=false;
        foreach(string raw in clause.Split(','))
        {
            string token=WorldNormalizeTimelineToken(raw);if(token.Length==0)continue;
            if(int.TryParse(token,NumberStyles.Any,CultureInfo.InvariantCulture,out int playerId))
            {
                string legacy=WorldLegacyTimelineFromPlayerNumber(playerId);
                if(legacy.Length>0&&legacy.Equals(timeline,StringComparison.OrdinalIgnoreCase)){match=true;break;}
            }
            else if(token.Equals(timeline,StringComparison.OrdinalIgnoreCase)){match=true;break;}
        }
        // WorldLoader.Preprocessing.TimelineMatch: inclusion list returns true on a match;
        // X- exclusion list returns true when the selected timeline is NOT in the list.
        return match!=exclude;
    }

    private static bool WorldTimelineSourceVisible(string sourcePrefix)
    {
        string prefix=sourcePrefix??string.Empty;int open=prefix.IndexOf('(');
        if(open<0)
        {
            // No timeline preprocessor => global. Custom {...} conditions remain possible because
            // their save-state condition cannot be resolved by a timeline-only selector.
            return true;
        }
        int close=prefix.IndexOf(')',open+1);if(close<=open)return true;
        // World Editor overview semantics: None is the unfiltered/all-campaign view so every configured
        // spawn remains visible on the den. Selecting a concrete timeline narrows to that campaign.
        if(string.IsNullOrWhiteSpace(worldSelectedTimeline)||worldSelectedTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase))return true;
        return WorldTimelineClauseMatches(prefix.Substring(open+1,close-open-1),worldSelectedTimeline);
    }

    private static void DrawWorldTimelineSelector()
    {
        ImGui.TextDisabled("Timeline");ImGui.SameLine();ImGui.SetNextItemWidth(126f);
        string preview=string.IsNullOrWhiteSpace(worldSelectedTimeline)||worldSelectedTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase)
            ? "None" : RexTimelineCatalog.DisplayName(worldSelectedTimeline);
        if(RexImGui.BeginCombo("##world_timeline",preview))
        {
            bool none=worldSelectedTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase);
            if(RexImGui.Selectable("None",none)&&WorldSetSelectedTimeline("NULL"))
            {
                worldStatus=worldEditMode==WorldEditMode.Map?"Timeline: generic HUD map config | visual world: Survivor.":"Timeline: all configured spawn layers (new adds remain global) | visual world: Survivor.";
            }
            if(none)ImGui.SetItemDefaultFocus();
            foreach(string value in RexTimelineCatalog.Entries(worldSelectedTimeline))
            {
                bool selected=value.Equals(worldSelectedTimeline,StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Selectable(RexTimelineCatalog.DisplayName(value),selected)&&WorldSetSelectedTimeline(value))
                {
                    worldStatus=worldEditMode==WorldEditMode.Map?"HUD map timeline: "+RexTimelineCatalog.DisplayName(value)+" | visual world updated.":"Timeline: "+RexTimelineCatalog.DisplayName(value)+" | visual world updated.";
                }
                if(selected)ImGui.SetItemDefaultFocus();
            }
            RexImGui.Separator();
            if(RexImGui.Selectable("+  Add mod campaign...",false))
            {
                worldTimelineAddOpen=true;worldTimelineAddBuffer=string.Empty;worldTimelineAddError=string.Empty;
            }
            ImGui.EndCombo();
        }
        if(worldTimelineAddOpen)
        {
            ImGui.OpenPopup("Add Mod Campaign##world_timeline_popup");worldTimelineAddOpen=false;
        }
        bool popupOpen=true;
        if(RexImGui.BeginPopupModal("Add Mod Campaign##world_timeline_popup",ref popupOpen,ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted("Exact campaign / timeline name");
            ImGui.SetNextItemWidth(260f);RexImGui.InputText("##world_timeline_exact",ref worldTimelineAddBuffer,128);
            if(RexImGui.Button("Save##world_timeline_save"))
            {
                if(RexTimelineCatalog.AddCustom(worldTimelineAddBuffer,out string saved,out string error))
                {
                    if(WorldSetSelectedTimeline(saved))
                    {
                        worldTimelineAddBuffer=string.Empty;worldTimelineAddError=string.Empty;
                        worldStatus="Saved custom timeline: "+saved;ImGui.CloseCurrentPopup();
                    }
                }
                else worldTimelineAddError=error;
            }
            ImGui.SameLine();
            if(RexImGui.Button("Cancel##world_timeline_cancel")){worldTimelineAddBuffer=string.Empty;worldTimelineAddError=string.Empty;ImGui.CloseCurrentPopup();}
            if(!string.IsNullOrWhiteSpace(worldTimelineAddError))ImGui.TextDisabled(worldTimelineAddError);
            ImGui.EndPopup();
        }
    }

    private static bool WorldTryParseSimpleSpawnEntry(string entry,out int den,out string rawType,out string canonicalType,out int amount,out string spawnData)
    {
        den=-1;rawType=canonicalType=spawnData=string.Empty;amount=1;if(string.IsNullOrWhiteSpace(entry))return false;
        string[] p=entry.Split('-');if(p.Length<2||!int.TryParse(p[0].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out den))return false;
        rawType=p[1].Trim();canonicalType=WorldCanonicalCreatureType(rawType);bool attr=false;var data=new List<string>();
        for(int i=2;i<p.Length;i++)
        {
            string q=p[i];if(q.StartsWith("{",StringComparison.Ordinal))attr=true;
            if(attr)data.Add(q);else if(int.TryParse(q,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n))amount=Math.Max(1,n);
            if(q.Contains('}'))attr=false;
        }
        if(data.Count>0)spawnData=string.Join("-",data);return den>=0&&!string.IsNullOrWhiteSpace(canonicalType);
    }

    private static string WorldBuildSimpleSpawnEntry(int den,string rawType,int amount,string spawnData)
        => den.ToString(CultureInfo.InvariantCulture)+"-"+rawType+(amount>1?"-"+amount.ToString(CultureInfo.InvariantCulture):string.Empty)+(string.IsNullOrWhiteSpace(spawnData)?string.Empty:"-"+spawnData);

    private static bool WorldTryParseLineageStage(string entry,out string rawType,out string canonicalType,out float chance,out string spawnData)
    {
        rawType=canonicalType=spawnData=string.Empty;chance=0f;if(string.IsNullOrWhiteSpace(entry))return false;
        string[] p=entry.Split('-');if(p.Length==0)return false;rawType=p[0].Trim();
        canonicalType=rawType.Equals("NONE",StringComparison.OrdinalIgnoreCase)?"NONE":WorldCanonicalCreatureType(rawType);
        bool attr=false;var data=new List<string>();
        for(int i=1;i<p.Length;i++)
        {
            string q=p[i];if(q.StartsWith("{",StringComparison.Ordinal))attr=true;
            if(attr)data.Add(q);
            else if(float.TryParse(q,NumberStyles.Any,CultureInfo.InvariantCulture,out float f))chance=f;
            if(q.Contains('}'))attr=false;
        }
        if(data.Count>0)spawnData=string.Join("-",data);
        return !string.IsNullOrWhiteSpace(canonicalType);
    }

    private static string WorldBuildLineageStage(string rawType,float chance,string spawnData)
        => rawType+(string.IsNullOrWhiteSpace(spawnData)?string.Empty:"-"+spawnData)+"-"+Math.Clamp(chance,0f,1f).ToString("0.######",CultureInfo.InvariantCulture);

    private static WorldLineageEdit WorldFindLineageEdit(int sourceLine,int stage)
        => worldPendingLineageEdits.LastOrDefault(e=>e.SourceLineIndex==sourceLine&&e.StageIndex==stage);

    private static float WorldEffectiveLineageChance(WorldCreatureSpawn spawn)
    {
        if(spawn==null||!spawn.Lineage)return 0f;
        WorldLineageEdit edit=WorldFindLineageEdit(spawn.SourceLineIndex,spawn.LineageStageIndex);
        return edit!=null&&edit.ChanceChanged?edit.Chance:spawn.LineageChance;
    }

    private static string WorldEffectiveSpawnData(WorldCreatureSpawn spawn)
    {
        if(spawn==null)return string.Empty;
        if(spawn.Lineage&&spawn.SourceLineIndex>=0&&!spawn.PendingLineageStage)
        {
            WorldLineageEdit edit=WorldFindLineageEdit(spawn.SourceLineIndex,spawn.LineageStageIndex);
            if(edit!=null&&edit.SpawnDataChanged)return edit.SpawnData??string.Empty;
        }
        return spawn.SpawnData??string.Empty;
    }

    private static bool WorldLineageStageRemoved(WorldCreatureSpawn spawn)
    {
        if(spawn==null||!spawn.Lineage)return false;
        WorldLineageEdit edit=WorldFindLineageEdit(spawn.SourceLineIndex,spawn.LineageStageIndex);
        return edit!=null&&edit.Remove;
    }

    private static string WorldResolveEffectiveCreatureWorldPath(string requestedPath,string region)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(requestedPath))return string.Empty;
            string full=Path.GetFullPath(requestedPath);
            string norm=full.Replace('\\','/').ToLowerInvariant();
            if(norm.Contains("/mergedmods/")||norm.Contains("/mods/"))return full;
            var roots=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddRoot(string s){if(string.IsNullOrWhiteSpace(s)||!Directory.Exists(s))return;string f=Path.GetFullPath(s);if(seen.Add(f))roots.Add(f);}
            // Only redirect an installed/base-game world file to mergedmods. A detached mod/workspace
            // world must remain its own editable source rather than silently borrowing another install.
            string requestedSa=WorldFindAncestorStreamingAssets(full);
            AddRoot(requestedSa);
            foreach(string sa in roots)
            {
                string merged=Path.Combine(sa,"mergedmods","world",region.ToLowerInvariant(),$"world_{region.ToLowerInvariant()}.txt");
                if(File.Exists(merged))return Path.GetFullPath(merged);
            }
            return full;
        }
        catch{return requestedPath;}
    }

    private static string WorldCreatureDataFile()
    {
        // A world opened directly in the World Editor is an AUTHORING file.  Never silently switch
        // creature reads/writes to StreamingAssets/mergedmods just because the opened file happens
        // to live under the base-game World tree.  That made direct/non-project edits look as if a
        // newly added den spawn was deleted: the UI edited one world, then reloaded CREATURES from
        // a different merged file.  Projects already have their own explicit save target.
        if(currentProject==null&&!string.IsNullOrWhiteSpace(worldFilePath)&&File.Exists(worldFilePath))return worldFilePath;
        if(!string.IsNullOrWhiteSpace(worldCreatureDataPath)&&File.Exists(worldCreatureDataPath))return worldCreatureDataPath;
        return worldFilePath;
    }

    private static void WorldLoadCreatureSpawns()
    {
        worldExistingCreatureSpawns.Clear();worldPendingCreatureAdds.Clear();worldPendingCreatureRemovals.Clear();worldPendingLineageEdits.Clear();worldDirtyCreatures=false;worldNextPendingLineageId=1;
        string creatureFile=WorldCreatureDataFile();
        if(string.IsNullOrWhiteSpace(creatureFile)||!File.Exists(creatureFile))return;
        try
        {
            bool inside=false;string[] fileLines=File.ReadAllLines(creatureFile);
            for(int lineIndex=0;lineIndex<fileLines.Length;lineIndex++)
            {
                string code=fileLines[lineIndex];int ci=code.IndexOf("//",StringComparison.Ordinal);if(ci>=0)code=code[..ci];code=code.Trim();
                string marker=code.Replace(" ","").Replace("\t","").ToUpperInvariant();
                if(marker=="CREATURES"){inside=true;continue;}if(marker=="ENDCREATURES"){inside=false;continue;}if(!inside||code.Length==0)continue;

                string sourcePrefix=WorldTakePreprocessorPrefix(ref code,out string context);if(code.Length==0)continue;
                if(code.StartsWith("LINEAGE",StringComparison.OrdinalIgnoreCase))
                {
                    string[] f=code.Split(new[]{" : "},StringSplitOptions.None);if(f.Length<4)continue;
                    string room=f[1].Trim();if(!WorldCreatureLocationExists(room)||!int.TryParse(f[2].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int den))continue;
                    var stages=WorldSplitSpawnerEntries(f[3]).ToList();bool night=f.Length>4;
                    for(int stageIndex=0;stageIndex<stages.Count;stageIndex++)
                    {
                        if(!WorldTryParseLineageStage(stages[stageIndex],out string rawType,out string type,out float chance,out string spawnData))continue;
                        string note=$"Stage {stageIndex+1} of lineage"+(night?" | Night":"")+(string.IsNullOrWhiteSpace(context)?string.Empty:" | "+context);
                        worldExistingCreatureSpawns.Add(new WorldCreatureSpawn
                        {
                            Room=room,DenNode=den,Type=type,RawType=rawType,SpawnData=spawnData,Amount=1,EditableSimple=false,Lineage=true,SourcePrefix=sourcePrefix,Context=note,
                            SourceLineIndex=lineIndex,LineageStageIndex=stageIndex,LineageStageCount=stages.Count,LineageChance=chance
                        });
                    }
                    continue;
                }

                int sep=code.IndexOf(" : ",StringComparison.Ordinal);if(sep<=0)continue;string roomName=code[..sep].Trim();if(!WorldCreatureLocationExists(roomName))continue;
                string rhs=code[(sep+3)..].Trim();
                foreach(string entry in WorldSplitSpawnerEntries(rhs))
                {
                    if(!WorldTryParseSimpleSpawnEntry(entry,out int den,out string rawType,out string type,out int amount,out string spawnData))continue;
                    worldExistingCreatureSpawns.Add(new WorldCreatureSpawn{Room=roomName,DenNode=den,Type=type,RawType=rawType,SpawnData=spawnData,Amount=amount,EditableSimple=true,Lineage=false,SourcePrefix=sourcePrefix,Context=string.IsNullOrWhiteSpace(context)?"Global":context,SourceLineIndex=lineIndex});
                }
            }
        }
        catch(Exception ex){Log("WORLD creature parse failed: "+ex.Message);}
    }


    private static IEnumerable<WorldCreatureSpawn> WorldSpawnsAt(string room,int node,bool filterTimeline=true)
    {
        // Consume removals across duplicate simple-source entries instead of subtracting the same removal from every duplicate.
        var remainingRemovals=worldPendingCreatureRemovals.Where(r=>r.Room.Equals(room,StringComparison.OrdinalIgnoreCase)&&r.DenNode==node&&r.Amount>0)
            .Select(r=>new WorldCreatureSpawn{Room=r.Room,DenNode=r.DenNode,Type=r.Type,RawType=r.RawType,SpawnData=r.SpawnData,Amount=r.Amount,SourcePrefix=r.SourcePrefix}).ToList();
        foreach(var s in worldExistingCreatureSpawns.Where(s=>s.Room.Equals(room,StringComparison.OrdinalIgnoreCase)&&s.DenNode==node))
        {
            if(s.Lineage&&WorldLineageStageRemoved(s))continue;
            string effectivePrefix=WorldEffectiveSourcePrefix(s);
            if(filterTimeline&&!WorldTimelineSourceVisible(effectivePrefix))continue;
            int amount=s.Amount;
            if(s.EditableSimple)
            {
                foreach(var rem in remainingRemovals.Where(r=>r.Amount>0&&r.Type.Equals(s.Type,StringComparison.OrdinalIgnoreCase)&&
                    WorldRawCreatureType(r).Equals(WorldRawCreatureType(s),StringComparison.OrdinalIgnoreCase)&&
                    string.Equals(r.SpawnData??string.Empty,s.SpawnData??string.Empty,StringComparison.Ordinal)&&r.SourcePrefix.Equals(s.SourcePrefix,StringComparison.Ordinal)))
                {
                    int cut=Math.Min(amount,rem.Amount);amount-=cut;rem.Amount-=cut;if(amount<=0)break;
                }
            }
            if(amount>0)yield return new WorldCreatureSpawn
            {
                Room=s.Room,DenNode=s.DenNode,Type=s.Type,RawType=s.RawType,SpawnData=WorldEffectiveSpawnData(s),Amount=amount,EditableSimple=s.EditableSimple,Lineage=s.Lineage,SourcePrefix=effectivePrefix,
                Context=s.Lineage?WorldPrefixContext(effectivePrefix):s.Context,
                SourceLineIndex=s.SourceLineIndex,LineageStageIndex=s.LineageStageIndex,LineageStageCount=s.LineageStageCount,
                LineageChance=s.Lineage?WorldEffectiveLineageChance(s):0f,LineageGroupId=s.LineageGroupId,PendingLineageStage=s.PendingLineageStage
            };
        }
        foreach(var s in worldPendingCreatureAdds.Where(s=>s.Room.Equals(room,StringComparison.OrdinalIgnoreCase)&&s.DenNode==node&&s.Amount>0))
        {
            if(!filterTimeline||WorldTimelineSourceVisible(s.SourcePrefix))yield return s;
        }
    }

    // RMB den inspector intentionally expands simple xN spawners to one row per creature.
    // The compact xN grouping belongs only to the map overlay/hover preview.
    private static List<WorldCreatureSpawn> WorldSpawnsAtExpanded(string room,int node,bool filterTimeline=true)
    {
        var result=new List<WorldCreatureSpawn>();
        foreach(WorldCreatureSpawn spawn in WorldSpawnsAt(room,node,filterTimeline))
        {
            if(spawn==null)continue;
            // Terminal NONE is required in serialized LINEAGE data but is not an authored
            // creature stage. Keep it out of the den inspector entirely so a 0% editable stage
            // can never be mistaken for/redirected onto a disabled terminal row.
            if(spawn.Lineage&&WorldRawCreatureType(spawn).Equals("NONE",StringComparison.OrdinalIgnoreCase))continue;
            if(spawn.Lineage||spawn.Amount<=1)
            {
                result.Add(spawn);
                continue;
            }
            int count=Math.Max(1,spawn.Amount);
            for(int i=0;i<count;i++)
            {
                result.Add(new WorldCreatureSpawn
                {
                    Room=spawn.Room,DenNode=spawn.DenNode,Type=spawn.Type,RawType=spawn.RawType,SpawnData=spawn.SpawnData,Amount=1,
                    EditableSimple=spawn.EditableSimple,Lineage=false,SourcePrefix=spawn.SourcePrefix,Context=spawn.Context,
                    SourceLineIndex=spawn.SourceLineIndex,LineageStageIndex=spawn.LineageStageIndex,LineageStageCount=spawn.LineageStageCount,
                    LineageChance=spawn.LineageChance,LineageGroupId=spawn.LineageGroupId,PendingLineageStage=spawn.PendingLineageStage
                });
            }
        }
        return result;
    }

    private static bool WorldRelationshipRegionLoaded()
        =>!string.IsNullOrWhiteSpace(worldFilePath)&&worldRoomByName.Count>0;

    private static IEnumerable<string> WorldRelationshipCurrentRegionCreatureTypes()
    {
        // Independent of project state: these lists are populated whenever World Editor loads a
        // world file directly or through a project. Resolve each authored den through WorldSpawnsAt
        // so pending additions/removals and lineage edits are reflected before Save World.
        var keys=worldExistingCreatureSpawns.Where(s=>s!=null).Select(s=>(s.Room,s.DenNode))
            .Concat(worldPendingCreatureAdds.Where(s=>s!=null&&s.Amount>0).Select(s=>(s.Room,s.DenNode)))
            .Concat(worldPendingCreatureRemovals.Where(s=>s!=null&&s.Amount>0).Select(s=>(s.Room,s.DenNode)))
            .Distinct().ToList();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var key in keys)
        {
            foreach(var spawn in WorldSpawnsAt(key.Room,key.DenNode,false))
            {
                string type=spawn?.Type??string.Empty;
                if(string.IsNullOrWhiteSpace(type)||type.Equals("NONE",StringComparison.OrdinalIgnoreCase))continue;
                if(RainWorldCreatureCatalog.Get(type)!=null&&seen.Add(type))yield return type;
            }
        }
    }

    private static void WorldRefreshCreatureDirtyFlag() => worldDirtyCreatures=
        worldPendingCreatureAdds.Any(s=>s.Amount>0)||worldPendingCreatureRemovals.Any(s=>s.Amount>0)||worldPendingLineageEdits.Any(e=>e.Remove||e.ChanceChanged||e.PrefixChanged||e.SpawnDataChanged);

    private static string WorldRawCreatureType(WorldCreatureSpawn s)
        => s!=null&&!string.IsNullOrWhiteSpace(s.RawType)?s.RawType:s?.Type??string.Empty;

    private static bool WorldSameSimpleIdentity(WorldCreatureSpawn a,WorldCreatureSpawn b,bool includeLocation=true)
    {
        if(a==null||b==null||a.Lineage||b.Lineage)return false;
        if(includeLocation&&(!a.Room.Equals(b.Room,StringComparison.OrdinalIgnoreCase)||a.DenNode!=b.DenNode))return false;
        return a.Type.Equals(b.Type,StringComparison.OrdinalIgnoreCase)&&
            WorldRawCreatureType(a).Equals(WorldRawCreatureType(b),StringComparison.OrdinalIgnoreCase)&&
            string.Equals(WorldEffectiveSourcePrefix(a),WorldEffectiveSourcePrefix(b),StringComparison.Ordinal)&&
            string.Equals(WorldEffectiveSpawnData(a),WorldEffectiveSpawnData(b),StringComparison.Ordinal);
    }

    private static string WorldNormalizeSpawnDataInput(string raw)
    {
        string s=(raw??string.Empty).Trim();if(s.Length==0)return string.Empty;
        // Rain World's world format stores spawn data as one {...} token. Accept friendly input
        // without braces, but preserve already-authored/custom content exactly inside them.
        if(s.StartsWith("{",StringComparison.Ordinal)&&s.EndsWith("}",StringComparison.Ordinal))return s;
        return "{"+s.Trim('{','}')+"}";
    }

    private static List<string> WorldSpawnDataTags(string raw)
    {
        string s=(raw??string.Empty).Trim();
        if(s.StartsWith("{",StringComparison.Ordinal)&&s.EndsWith("}",StringComparison.Ordinal)&&s.Length>=2)s=s[1..^1];
        if(string.IsNullOrWhiteSpace(s))return new List<string>();
        return s.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Where(x=>!string.IsNullOrWhiteSpace(x)).ToList();
    }

    private static string WorldBuildSpawnDataTags(IEnumerable<string> tags)
    {
        if(tags==null)return string.Empty;
        List<string> clean=tags.Select(x=>(x??string.Empty).Trim().Trim('{','}')).Where(x=>x.Length>0).ToList();
        return clean.Count==0?string.Empty:"{"+string.Join(",",clean)+"}";
    }

    private static WorldCreatureSpawn WorldApplySpawnDataInspectorEdit(WorldCreatureSpawn selected,string desired)
    {
        if(selected==null)return null;
        desired=WorldNormalizeSpawnDataInput(desired);
        string selectedType=selected.Type;bool wasLineage=selected.Lineage;
        string selectedPrefix=WorldEffectiveSourcePrefix(selected);int selectedStage=selected.LineageStageIndex;
        WorldSetCreatureSpawnData(selected,desired);worldDenSpawnDataSelectionKey=string.Empty;
        List<WorldCreatureSpawn> refreshed=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
        int idx=refreshed.FindLastIndex(x=>x.Lineage==wasLineage&&x.Type.Equals(selectedType,StringComparison.OrdinalIgnoreCase)&&
            WorldEffectiveSourcePrefix(x).Equals(selectedPrefix,StringComparison.Ordinal)&&WorldEffectiveSpawnData(x).Equals(desired,StringComparison.Ordinal)&&
            (!wasLineage||x.LineageStageIndex==selectedStage));
        if(idx>=0)worldDenMenuSelectedIndex=idx;
        if(refreshed.Count==0)return null;
        worldDenMenuSelectedIndex=Math.Clamp(worldDenMenuSelectedIndex,0,refreshed.Count-1);
        return refreshed[worldDenMenuSelectedIndex];
    }

    private static int WorldSimpleSpawnQuantity(WorldCreatureSpawn selected)
    {
        if(selected==null||selected.Lineage)return 1;
        return Math.Max(0,WorldSpawnsAt(selected.Room,selected.DenNode,false)
            .Where(s=>!s.Lineage&&WorldSameSimpleIdentity(s,selected,true)).Sum(s=>Math.Max(0,s.Amount)));
    }

    private static void WorldAdjustSimpleQuantityNoUndo(WorldCreatureSpawn source,int delta)
    {
        if(source==null||source.Lineage||delta==0)return;
        string prefix=WorldEffectiveSourcePrefix(source);string data=WorldEffectiveSpawnData(source);string rawType=WorldRawCreatureType(source);
        bool Match(WorldCreatureSpawn s)=>s!=null&&!s.Lineage&&s.Room.Equals(source.Room,StringComparison.OrdinalIgnoreCase)&&s.DenNode==source.DenNode&&
            s.Type.Equals(source.Type,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(s).Equals(rawType,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(s.SourcePrefix??string.Empty,prefix,StringComparison.Ordinal)&&string.Equals(s.SpawnData??string.Empty,data,StringComparison.Ordinal);

        if(delta>0)
        {
            int left=delta;
            // Adding back first cancels exact pending removals from the same authored identity.
            foreach(WorldCreatureSpawn rem in worldPendingCreatureRemovals.Where(Match).ToList())
            {
                int restore=Math.Min(left,Math.Max(0,rem.Amount));rem.Amount-=restore;left-=restore;
                if(rem.Amount<=0)worldPendingCreatureRemovals.Remove(rem);if(left<=0)break;
            }
            if(left>0)
            {
                var template=new WorldCreatureSpawn{Room=source.Room,DenNode=source.DenNode,Type=source.Type,RawType=rawType,SpawnData=data,Amount=left,
                    EditableSimple=true,Lineage=false,SourcePrefix=prefix,Context="Unsaved creature properties | "+WorldPrefixContext(prefix),SourceLineIndex=-1};
                WorldCreatureSpawn pending=worldPendingCreatureAdds.FirstOrDefault(s=>s.Amount>0&&WorldSamePendingSpawn(s,template,false));
                if(pending!=null)pending.Amount+=left;else worldPendingCreatureAdds.Add(template);
            }
        }
        else
        {
            int left=-delta;
            // Remove unsaved additions first, then stage source-faithful removals against disk rows.
            foreach(WorldCreatureSpawn pending in worldPendingCreatureAdds.Where(s=>s.Amount>0&&Match(s)).ToList())
            {
                int cut=Math.Min(left,pending.Amount);pending.Amount-=cut;left-=cut;
                if(pending.Amount<=0)worldPendingCreatureAdds.Remove(pending);if(left<=0)break;
            }
            if(left>0)
            {
                WorldCreatureSpawn rem=worldPendingCreatureRemovals.FirstOrDefault(Match);
                if(rem!=null)rem.Amount+=left;
                else worldPendingCreatureRemovals.Add(new WorldCreatureSpawn{Room=source.Room,DenNode=source.DenNode,Type=source.Type,RawType=rawType,SpawnData=data,
                    Amount=left,EditableSimple=true,Lineage=false,SourcePrefix=prefix,Context=source.Context,SourceLineIndex=source.SourceLineIndex});
            }
        }
        WorldRefreshCreatureDirtyFlag();
    }


    private static int WorldAllocatePendingLineageId() => worldNextPendingLineageId++;

    private static bool WorldSameLineageRow(WorldCreatureSpawn a,WorldCreatureSpawn b)
    {
        if(a==null||b==null||!a.Lineage||!b.Lineage)return false;
        if(a.SourceLineIndex>=0||b.SourceLineIndex>=0)
            return a.SourceLineIndex>=0&&b.SourceLineIndex>=0&&a.SourceLineIndex==b.SourceLineIndex;
        return a.LineageGroupId>0&&a.LineageGroupId==b.LineageGroupId;
    }

    private static List<WorldCreatureSpawn> WorldLineageStages(WorldCreatureSpawn selected)
    {
        if(selected==null||!selected.Lineage)return new List<WorldCreatureSpawn>();
        // REX keeps a terminal NONE stage as the editable-lineage sentinel. Keep that sentinel
        // visually last even while an unsaved stage is being inserted into an authored lineage.
        // The saved LINEAGE row is normalized back to contiguous vanilla stage indices.
        return WorldSpawnsAt(selected.Room,selected.DenNode,true)
            .Where(s=>s.Lineage&&WorldSameLineageRow(s,selected))
            .OrderBy(s=>WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase)?1:0)
            .ThenBy(s=>s.LineageStageIndex).ToList();
    }

    private static void WorldNormalizePendingLineageGroup(int groupId)
    {
        if(groupId<=0)return;
        var stages=worldPendingCreatureAdds.Where(s=>s.Lineage&&s.LineageGroupId==groupId&&s.Amount>0)
            .OrderBy(s=>WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase)?1:0)
            .ThenBy(s=>s.LineageStageIndex).ToList();
        for(int i=0;i<stages.Count;i++)
        {
            stages[i].LineageStageIndex=i;
            stages[i].LineageStageCount=stages.Count;
        }
        if(stages.Count>0)stages[^1].LineageChance=0f;
    }

    private static WorldCreatureSpawn WorldAddLineageStage(WorldCreatureSpawn selected,string rawType)
    {
        if(selected==null||!selected.Lineage)return null;
        string canonical=rawType.Equals("NONE",StringComparison.OrdinalIgnoreCase)?"NONE":WorldCanonicalCreatureType(rawType);
        if(WorldIsOffscreenLocation(selected.Room)&&!canonical.Equals("NONE",StringComparison.OrdinalIgnoreCase)&&!WorldCreatureCanUseOffscreen(canonical))
        {
            worldStatus=WorldCreatureOffscreenBlockedReason(canonical);
            return null;
        }
        string prefix=WorldEffectiveSourcePrefix(selected);
        WorldPushUndo($"Add lineage stage to {selected.Room} den {selected.DenNode}");

        if(selected.SourceLineIndex>=0)
        {
            var current=WorldLineageStages(selected);
            // Existing authored rows can already contain our terminal NONE sentinel. NONE must
            // stay the terminal 0% entry; a new creature stage is logically inserted before it.
            // Pending stages may use a higher physical index than authored entries (edits keep
            // authored indices stable), while WorldLineageStages/serialization normalize the
            // visible/saved order with NONE last.
            WorldCreatureSpawn existingTerminal=current.LastOrDefault(s=>WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase));
            WorldCreatureSpawn prior=current.Where(s=>!WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase))
                .OrderBy(s=>s.LineageStageIndex).LastOrDefault();
            // Only a legacy authored row WITHOUT an explicit terminal sentinel needs its old
            // final 0% converted to a normal transition default. If NONE already exists, 0% on
            // the preceding creature is intentional user data and must remain editable/preserved.
            if(existingTerminal==null&&prior!=null&&prior.LineageChance<=0f)WorldSetLineageChanceNoUndo(prior,1f);
            int nextIndex=current.Count==0?Math.Max(0,selected.LineageStageCount):current.Max(s=>s.LineageStageIndex)+1;
            int newCount=Math.Max(current.Count+1,nextIndex+1);
            var add=new WorldCreatureSpawn
            {
                Room=selected.Room,DenNode=selected.DenNode,Type=canonical,RawType=rawType,SpawnData=string.Empty,Amount=1,EditableSimple=false,Lineage=true,
                SourcePrefix=prefix,Context="Unsaved lineage stage | "+WorldPrefixContext(prefix),SourceLineIndex=selected.SourceLineIndex,
                LineageStageIndex=nextIndex,LineageStageCount=newCount,LineageChance=0f,PendingLineageStage=true
            };
            worldPendingCreatureAdds.Add(add);
            foreach(var s in current)s.LineageStageCount=Math.Max(s.LineageStageCount,newCount);
            if(existingTerminal!=null)existingTerminal.LineageChance=0f;
            WorldRefreshCreatureDirtyFlag();
            int visualStage=WorldLineageStages(add).Where(s=>!WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase)).ToList().FindIndex(s=>ReferenceEquals(s,add))+1;
            if(visualStage<=0)visualStage=nextIndex+1;
            worldStatus=$"Added Stage {visualStage} ({WorldCreatureDisplayName(canonical)}) to lineage in {selected.Room} den {selected.DenNode}.";
            return add;
        }

        int groupId=selected.LineageGroupId;
        if(groupId<=0){groupId=WorldAllocatePendingLineageId();selected.LineageGroupId=groupId;}
        var stages=worldPendingCreatureAdds.Where(s=>s.Lineage&&s.LineageGroupId==groupId&&s.Amount>0)
            .OrderBy(s=>WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase)?1:0)
            .ThenBy(s=>s.LineageStageIndex).ToList();
        WorldCreatureSpawn terminal=stages.LastOrDefault(s=>WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase));
        WorldCreatureSpawn previous=stages.LastOrDefault(s=>!ReferenceEquals(s,terminal));
        if(terminal==null&&previous!=null&&previous.LineageChance<=0f)previous.LineageChance=1f;
        int insertIndex=terminal!=null?terminal.LineageStageIndex:stages.Count;
        if(terminal!=null)
        {
            foreach(WorldCreatureSpawn stage in stages)
                if(stage.LineageStageIndex>=insertIndex)stage.LineageStageIndex++;
        }
        var pending=new WorldCreatureSpawn
        {
            Room=selected.Room,DenNode=selected.DenNode,Type=canonical,RawType=rawType,SpawnData=string.Empty,Amount=1,EditableSimple=false,Lineage=true,
            SourcePrefix=prefix,Context="Unsaved LINEAGE | "+WorldPrefixContext(prefix),SourceLineIndex=-1,LineageGroupId=groupId,
            LineageStageIndex=insertIndex,LineageStageCount=stages.Count+1,LineageChance=0f
        };
        worldPendingCreatureAdds.Add(pending);
        WorldNormalizePendingLineageGroup(groupId);
        WorldRefreshCreatureDirtyFlag();
        worldStatus=$"Added Stage {pending.LineageStageIndex+1} ({WorldCreatureDisplayName(canonical)}) to lineage in {selected.Room} den {selected.DenNode}.";
        return pending;
    }

    private static void WorldSetLineageChanceNoUndo(WorldCreatureSpawn target,float chance)
    {
        if(target==null||!target.Lineage)return;
        if(target.SourceLineIndex<0||target.PendingLineageStage)
        {
            WorldCreatureSpawn pending=worldPendingCreatureAdds.FirstOrDefault(s=>ReferenceEquals(s,target));
            if(pending==null&&target.LineageGroupId>0)
                pending=worldPendingCreatureAdds.FirstOrDefault(s=>s.Lineage&&s.LineageGroupId==target.LineageGroupId&&s.LineageStageIndex==target.LineageStageIndex);
            if(pending!=null)pending.LineageChance=Math.Clamp(chance,0f,1f);
            else target.LineageChance=Math.Clamp(chance,0f,1f);
            WorldRefreshCreatureDirtyFlag();
            return;
        }
        WorldLineageEdit edit=WorldFindLineageEdit(target.SourceLineIndex,target.LineageStageIndex);
        if(edit==null){edit=new WorldLineageEdit{SourceLineIndex=target.SourceLineIndex,StageIndex=target.LineageStageIndex};worldPendingLineageEdits.Add(edit);}
        edit.ChanceChanged=true;edit.Chance=Math.Clamp(chance,0f,1f);
        WorldRefreshCreatureDirtyFlag();
    }

    private static bool WorldSamePendingSpawn(WorldCreatureSpawn a,WorldCreatureSpawn b,bool lineage)
    {
        if(a==null||b==null||a.Lineage!=lineage||b.Lineage!=lineage)return false;
        return a.Room.Equals(b.Room,StringComparison.OrdinalIgnoreCase)&&a.DenNode==b.DenNode&&
            a.Type.Equals(b.Type,StringComparison.OrdinalIgnoreCase)&&a.SourcePrefix.Equals(b.SourcePrefix,StringComparison.Ordinal)&&
            WorldRawCreatureType(a).Equals(WorldRawCreatureType(b),StringComparison.OrdinalIgnoreCase)&&
            string.Equals(a.SpawnData??string.Empty,b.SpawnData??string.Empty,StringComparison.Ordinal);
    }

    private static void WorldAddPendingSimple(WorldCreatureSpawn source,int amount=1)
    {
        if(source==null||amount<=0)return;
        var template=new WorldCreatureSpawn
        {
            Room=source.Room,DenNode=source.DenNode,Type=source.Type,RawType=WorldRawCreatureType(source),SpawnData=source.SpawnData??string.Empty,
            Amount=amount,EditableSimple=true,Lineage=false,SourcePrefix=WorldEffectiveSourcePrefix(source),
            Context="Unsaved lineage conversion | "+WorldPrefixContext(WorldEffectiveSourcePrefix(source)),SourceLineIndex=-1
        };
        WorldCreatureSpawn existing=worldPendingCreatureAdds.FirstOrDefault(s=>s.Amount>0&&WorldSamePendingSpawn(s,template,false));
        if(existing!=null)existing.Amount+=amount;else worldPendingCreatureAdds.Add(template);
    }

    private static WorldCreatureSpawn WorldAddPendingSingleStageLineage(WorldCreatureSpawn source)
    {
        if(source==null)return null;
        string prefix=WorldEffectiveSourcePrefix(source);
        int groupId=WorldAllocatePendingLineageId();
        // A vanilla lineage's LAST progression chance is always 0 and therefore is not an
        // editable transition. Creating only one stage made the UI immediately select that
        // terminal stage and lock Progression at 0%. Keep an explicit terminal NONE sentinel so
        // Stage 1 is editable from 0% immediately; later creature stages are inserted before NONE.
        var add=new WorldCreatureSpawn
        {
            Room=source.Room,DenNode=source.DenNode,Type=source.Type,RawType=WorldRawCreatureType(source),SpawnData=source.SpawnData??string.Empty,
            Amount=1,EditableSimple=false,Lineage=true,SourcePrefix=prefix,Context="Unsaved LINEAGE | "+WorldPrefixContext(prefix),
            SourceLineIndex=-1,LineageStageIndex=0,LineageStageCount=2,LineageChance=0f,LineageGroupId=groupId
        };
        var terminal=new WorldCreatureSpawn
        {
            Room=source.Room,DenNode=source.DenNode,Type="NONE",RawType="NONE",SpawnData=string.Empty,
            Amount=1,EditableSimple=false,Lineage=true,SourcePrefix=prefix,Context="Unsaved LINEAGE terminal | "+WorldPrefixContext(prefix),
            SourceLineIndex=-1,LineageStageIndex=1,LineageStageCount=2,LineageChance=0f,LineageGroupId=groupId
        };
        worldPendingCreatureAdds.Add(add);
        worldPendingCreatureAdds.Add(terminal);
        return add;
    }

    private static void WorldEnsureTerminalNoneStageNoUndo(WorldCreatureSpawn selected)
    {
        if(selected==null||!selected.Lineage)return;
        var stages=WorldLineageStages(selected);
        if(stages.Any(s=>WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase)))return;
        string prefix=WorldEffectiveSourcePrefix(selected);
        if(selected.SourceLineIndex>=0)
        {
            int nextIndex=stages.Count==0?Math.Max(0,selected.LineageStageCount):stages.Max(s=>s.LineageStageIndex)+1;
            worldPendingCreatureAdds.Add(new WorldCreatureSpawn
            {
                Room=selected.Room,DenNode=selected.DenNode,Type="NONE",RawType="NONE",SpawnData=string.Empty,Amount=1,EditableSimple=false,Lineage=true,
                SourcePrefix=prefix,Context="Unsaved lineage terminal | "+WorldPrefixContext(prefix),SourceLineIndex=selected.SourceLineIndex,
                LineageStageIndex=nextIndex,LineageStageCount=nextIndex+1,LineageChance=0f,PendingLineageStage=true
            });
            foreach(WorldCreatureSpawn stage in stages)stage.LineageStageCount=Math.Max(stage.LineageStageCount,nextIndex+1);
        }
        else
        {
            int groupId=selected.LineageGroupId;
            if(groupId<=0){groupId=WorldAllocatePendingLineageId();selected.LineageGroupId=groupId;}
            var pendingStages=worldPendingCreatureAdds.Where(s=>s.Lineage&&s.LineageGroupId==groupId&&s.Amount>0).ToList();
            worldPendingCreatureAdds.Add(new WorldCreatureSpawn
            {
                Room=selected.Room,DenNode=selected.DenNode,Type="NONE",RawType="NONE",SpawnData=string.Empty,Amount=1,EditableSimple=false,Lineage=true,
                SourcePrefix=prefix,Context="Unsaved lineage terminal | "+WorldPrefixContext(prefix),SourceLineIndex=-1,LineageGroupId=groupId,
                LineageStageIndex=pendingStages.Count,LineageStageCount=pendingStages.Count+1,LineageChance=0f
            });
            WorldNormalizePendingLineageGroup(groupId);
        }
        WorldRefreshCreatureDirtyFlag();
    }

    private static void WorldStageSimpleRemovalNoUndo(WorldCreatureSpawn target,int amount=1)
    {
        if(target==null||amount<=0)return;
        if(target.SourceLineIndex<0)
        {
            WorldCreatureSpawn pending=worldPendingCreatureAdds.LastOrDefault(s=>!s.Lineage&&s.Amount>0&&
                s.Room.Equals(target.Room,StringComparison.OrdinalIgnoreCase)&&s.DenNode==target.DenNode&&
                s.Type.Equals(target.Type,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(s).Equals(WorldRawCreatureType(target),StringComparison.OrdinalIgnoreCase)&&
                string.Equals(s.SpawnData??string.Empty,WorldEffectiveSpawnData(target),StringComparison.Ordinal)&&s.SourcePrefix.Equals(WorldEffectiveSourcePrefix(target),StringComparison.Ordinal));
            if(pending!=null){pending.Amount-=Math.Min(amount,pending.Amount);if(pending.Amount<=0)worldPendingCreatureAdds.Remove(pending);}
            return;
        }
        WorldCreatureSpawn rem=worldPendingCreatureRemovals.FirstOrDefault(r=>
            r.Room.Equals(target.Room,StringComparison.OrdinalIgnoreCase)&&r.DenNode==target.DenNode&&
            r.Type.Equals(target.Type,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(r).Equals(WorldRawCreatureType(target),StringComparison.OrdinalIgnoreCase)&&
            string.Equals(r.SpawnData??string.Empty,WorldEffectiveSpawnData(target),StringComparison.Ordinal)&&r.SourcePrefix.Equals(WorldEffectiveSourcePrefix(target),StringComparison.Ordinal));
        if(rem!=null)rem.Amount+=amount;
        else worldPendingCreatureRemovals.Add(new WorldCreatureSpawn
        {
            Room=target.Room,DenNode=target.DenNode,Type=target.Type,RawType=target.RawType,SpawnData=WorldEffectiveSpawnData(target),Amount=amount,EditableSimple=true,
            SourcePrefix=WorldEffectiveSourcePrefix(target),Context=target.Context,SourceLineIndex=target.SourceLineIndex
        });
    }

    private static void WorldStageLineageRemovalNoUndo(WorldCreatureSpawn target)
    {
        if(target==null||!target.Lineage)return;
        if(target.SourceLineIndex<0||target.PendingLineageStage)
        {
            WorldCreatureSpawn pending=worldPendingCreatureAdds.LastOrDefault(s=>s.Lineage&&s.Amount>0&&
                ((target.LineageGroupId>0&&s.LineageGroupId==target.LineageGroupId&&s.LineageStageIndex==target.LineageStageIndex)||
                 (target.PendingLineageStage&&s.PendingLineageStage&&s.SourceLineIndex==target.SourceLineIndex&&s.LineageStageIndex==target.LineageStageIndex)));
            if(pending!=null)
            {
                int groupId=pending.LineageGroupId;int sourceLine=pending.SourceLineIndex;bool appended=pending.PendingLineageStage;
                worldPendingCreatureAdds.Remove(pending);
                if(groupId>0)WorldNormalizePendingLineageGroup(groupId);
                if(appended&&sourceLine>=0)
                {
                    var remainingAppended=worldPendingCreatureAdds.Where(s=>s.Lineage&&s.PendingLineageStage&&s.SourceLineIndex==sourceLine&&s.Amount>0)
                        .OrderBy(s=>s.LineageStageIndex).ToList();
                    if(remainingAppended.Count>0)remainingAppended[^1].LineageChance=0f;
                    else
                    {
                        WorldCreatureSpawn lastExisting=WorldSpawnsAt(target.Room,target.DenNode,true)
                            .Where(s=>s.Lineage&&!s.PendingLineageStage&&s.SourceLineIndex==sourceLine)
                            .OrderBy(s=>s.LineageStageIndex).LastOrDefault();
                        if(lastExisting!=null)WorldSetLineageChanceNoUndo(lastExisting,0f);
                    }
                }
            }
            return;
        }
        WorldLineageEdit edit=WorldFindLineageEdit(target.SourceLineIndex,target.LineageStageIndex);
        if(edit==null){edit=new WorldLineageEdit{SourceLineIndex=target.SourceLineIndex,StageIndex=target.LineageStageIndex};worldPendingLineageEdits.Add(edit);}
        edit.Remove=true;
    }

    private static void WorldSetCreatureLineage(WorldCreatureSpawn target,bool makeLineage)
    {
        if(target==null||target.Lineage==makeLineage)return;
        string label=WorldCreatureDisplayName(target.Type);
        WorldPushUndo($"{(makeLineage?"Convert to":"Remove from")} lineage: {label} in {target.Room} den {target.DenNode}");
        if(makeLineage)
        {
            // Vanilla LINEAGE has no amount field. If this UI row is xN, convert exactly one instance;
            // the remaining N-1 stay authored as the original simple spawner.
            WorldStageSimpleRemovalNoUndo(target,1);
            WorldAddPendingSingleStageLineage(target);
            worldStatus=$"Converted one {label} in {target.Room} den {target.DenNode} to LINEAGE. Stage 1 chance can now be edited from 0%.";
        }
        else
        {
            // Moving a lineage stage back to a simple spawner preserves its raw type, spawn-data and timeline prefix.
            WorldStageLineageRemovalNoUndo(target);
            WorldAddPendingSimple(target,1);
            worldStatus=$"Converted lineage stage {label} in {target.Room} den {target.DenNode} to a normal vanilla spawner.";
        }
        WorldRefreshCreatureDirtyFlag();
    }

    private static void WorldAddSelectedCreatureAtLocation(string roomName,int denNode,string locationLabel)
    {
        if(string.IsNullOrWhiteSpace(roomName)||string.IsNullOrWhiteSpace(worldSelectedCreatureType))return;
        if(WorldIsOffscreenLocation(roomName)&&!WorldCreatureCanUseOffscreen(worldSelectedCreatureType))
        {
            worldStatus=WorldCreatureOffscreenBlockedReason(worldSelectedCreatureType);
            return;
        }
        string sourcePrefix=WorldTimelinePrefixForSelection();
        string context=sourcePrefix.Length==0?"Unsaved add | General":"Unsaved add | Timeline: "+RexTimelineCatalog.DisplayName(worldSelectedTimeline);
        WorldPushUndo($"Add {WorldCreatureDisplayName(worldSelectedCreatureType)} to {locationLabel}");
        // Adding back a spawn in the currently selected timeline first cancels a matching pending removal.
        var undoRemoval=worldPendingCreatureRemovals.FirstOrDefault(r=>r.Room.Equals(roomName,StringComparison.OrdinalIgnoreCase)&&r.DenNode==denNode&&
            r.Type.Equals(worldSelectedCreatureType,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(r).Equals(worldSelectedCreatureType,StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(r.SpawnData)&&r.SourcePrefix.Equals(sourcePrefix,StringComparison.Ordinal)&&r.Amount>0);
        if(undoRemoval!=null){undoRemoval.Amount--;if(undoRemoval.Amount<=0)worldPendingCreatureRemovals.Remove(undoRemoval);}
        else
        {
            var existing=worldPendingCreatureAdds.FirstOrDefault(s=>!s.Lineage&&s.Room.Equals(roomName,StringComparison.OrdinalIgnoreCase)&&s.DenNode==denNode&&
                s.Type.Equals(worldSelectedCreatureType,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(s).Equals(worldSelectedCreatureType,StringComparison.OrdinalIgnoreCase)&&
                string.IsNullOrEmpty(s.SpawnData)&&s.SourcePrefix.Equals(sourcePrefix,StringComparison.Ordinal));
            if(existing!=null)existing.Amount++;else worldPendingCreatureAdds.Add(new WorldCreatureSpawn{Room=roomName,DenNode=denNode,Type=worldSelectedCreatureType,RawType=worldSelectedCreatureType,SpawnData=string.Empty,Amount=1,EditableSimple=true,SourcePrefix=sourcePrefix,Context=context});
        }
        WorldRefreshCreatureDirtyFlag();worldStatus=$"Added {WorldCreatureDisplayName(worldSelectedCreatureType)} to {locationLabel} ({(sourcePrefix.Length==0?"General":RexTimelineCatalog.DisplayName(worldSelectedTimeline))}).";
    }

    private static void WorldAddCreatureAtDen(WorldRoom room,WorldDenSpot spot)
    {
        if(room==null||spot==null||string.IsNullOrWhiteSpace(worldSelectedCreatureType))return;
        bool garbageCreature=worldSelectedCreatureType.Equals("GarbageWorm",StringComparison.OrdinalIgnoreCase);if(spot.GarbageHole!=garbageCreature)return;
        WorldAddSelectedCreatureAtLocation(room.Name,spot.AbstractNode,$"{room.Name} den {spot.AbstractNode}");
    }

    private static void WorldAddCreatureOffscreen()
    {
        if(string.IsNullOrWhiteSpace(worldSelectedCreatureType))return;
        if(!WorldCreatureCanUseOffscreen(worldSelectedCreatureType))
        {
            worldStatus=WorldCreatureOffscreenBlockedReason(worldSelectedCreatureType);
            return;
        }
        WorldAddSelectedCreatureAtLocation(WorldOffscreenRoom,WorldOffscreenDenNode,"OFFSCREEN");
    }

    private static void WorldRemoveCreatureSpawn(WorldCreatureSpawn target)
    {
        if(target==null)return;
        string label=WorldCreatureDisplayName(target.Type);
        if(target.Lineage)
        {
            WorldPushUndo($"Remove lineage {label} from {target.Room} den {target.DenNode}");
            WorldStageLineageRemovalNoUndo(target);
            WorldRefreshCreatureDirtyFlag();
            worldStatus=target.SourceLineIndex<0
                ?$"Removed unsaved lineage {label} from {target.Room} den {target.DenNode}."
                :$"Removed Stage {target.LineageStageIndex+1} ({label}) from lineage in {target.Room} den {target.DenNode}.";
            return;
        }

        if(target.SourceLineIndex<0)
        {
            WorldCreatureSpawn pending=worldPendingCreatureAdds.LastOrDefault(s=>!s.Lineage&&s.Room.Equals(target.Room,StringComparison.OrdinalIgnoreCase)&&s.DenNode==target.DenNode&&s.Amount>0&&
                s.Type.Equals(target.Type,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(s).Equals(WorldRawCreatureType(target),StringComparison.OrdinalIgnoreCase)&&
                string.Equals(s.SpawnData??string.Empty,WorldEffectiveSpawnData(target),StringComparison.Ordinal)&&s.SourcePrefix.Equals(WorldEffectiveSourcePrefix(target),StringComparison.Ordinal));
            if(pending==null){worldStatus="That pending creature is no longer present.";return;}
            WorldPushUndo($"Remove {label} from {target.Room} den {target.DenNode}");
            pending.Amount--;if(pending.Amount<=0)worldPendingCreatureAdds.Remove(pending);
            WorldRefreshCreatureDirtyFlag();worldStatus=$"Removed {label} from {target.Room} den {target.DenNode}.";return;
        }

        WorldPushUndo($"Remove {label} from {target.Room} den {target.DenNode}");
        var rem=worldPendingCreatureRemovals.FirstOrDefault(r=>r.Room.Equals(target.Room,StringComparison.OrdinalIgnoreCase)&&r.DenNode==target.DenNode&&
            r.Type.Equals(target.Type,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(r).Equals(WorldRawCreatureType(target),StringComparison.OrdinalIgnoreCase)&&
            string.Equals(r.SpawnData??string.Empty,WorldEffectiveSpawnData(target),StringComparison.Ordinal)&&r.SourcePrefix.Equals(WorldEffectiveSourcePrefix(target),StringComparison.Ordinal));
        if(rem!=null)rem.Amount++;
        else worldPendingCreatureRemovals.Add(new WorldCreatureSpawn{Room=target.Room,DenNode=target.DenNode,Type=target.Type,RawType=target.RawType,SpawnData=WorldEffectiveSpawnData(target),Amount=1,EditableSimple=true,SourcePrefix=WorldEffectiveSourcePrefix(target),Context=target.Context,SourceLineIndex=target.SourceLineIndex});
        WorldRefreshCreatureDirtyFlag();worldStatus=$"Removed {label} from {target.Room} den {target.DenNode}.";
    }

    private static void WorldRemoveEntireLineage(WorldCreatureSpawn target)
    {
        if(target==null||!target.Lineage)return;
        string location=WorldCreatureLocationLabel(target.Room,target.DenNode);
        WorldPushUndo($"Remove entire lineage from {location}");

        if(target.SourceLineIndex>=0)
        {
            int sourceLine=target.SourceLineIndex;
            foreach(WorldCreatureSpawn stage in worldExistingCreatureSpawns.Where(s=>s.Lineage&&s.SourceLineIndex==sourceLine).ToList())
            {
                WorldLineageEdit edit=WorldFindLineageEdit(sourceLine,stage.LineageStageIndex);
                if(edit==null){edit=new WorldLineageEdit{SourceLineIndex=sourceLine,StageIndex=stage.LineageStageIndex};worldPendingLineageEdits.Add(edit);}
                edit.Remove=true;
            }
            worldPendingCreatureAdds.RemoveAll(s=>s.Lineage&&s.PendingLineageStage&&s.SourceLineIndex==sourceLine);
        }
        else if(target.LineageGroupId>0)
        {
            int groupId=target.LineageGroupId;
            worldPendingCreatureAdds.RemoveAll(s=>s.Lineage&&s.LineageGroupId==groupId);
        }
        else
        {
            WorldStageLineageRemovalNoUndo(target);
        }

        WorldRefreshCreatureDirtyFlag();
        worldStatus=$"Removed entire lineage from {location}.";
    }

    private static void WorldSetLineageChance(WorldCreatureSpawn target,float chance)
    {
        WorldSetLineageChanceNoUndo(target,chance);
    }

    private static void WorldSetCreatureTimeline(WorldCreatureSpawn target,string timelineClause)
    {
        if(target==null)return;
        string oldPrefix=WorldEffectiveSourcePrefix(target);
        string newPrefix=WorldCompatiblePrefixWithTimeline(oldPrefix,timelineClause);
        if(oldPrefix.Equals(newPrefix,StringComparison.Ordinal))return;

        string label=WorldCreatureDisplayName(target.Type);
        WorldPushUndo($"Change timeline for {label} in {target.Room} den {target.DenNode}");

        if(target.Lineage&&target.SourceLineIndex<0)
        {
            // A pending lineage is one row: timeline applies to every stage in that row.
            if(target.LineageGroupId>0)
            {
                foreach(var stage in worldPendingCreatureAdds.Where(s=>s.Lineage&&s.LineageGroupId==target.LineageGroupId))
                {stage.SourcePrefix=newPrefix;stage.Context="Unsaved LINEAGE | "+WorldPrefixContext(newPrefix);}
            }
            else{target.SourcePrefix=newPrefix;target.Context="Unsaved LINEAGE | "+WorldPrefixContext(newPrefix);}
        }
        else if(target.Lineage)
        {
            // Original Rain World format places the preprocessor before the whole LINEAGE row,
            // therefore changing one displayed lineage stage changes the timeline for that lineage row.
            WorldLineageEdit edit=WorldFindLineagePrefixEdit(target.SourceLineIndex);
            if(edit==null)
            {
                edit=new WorldLineageEdit{SourceLineIndex=target.SourceLineIndex,StageIndex=-1};
                worldPendingLineageEdits.Add(edit);
            }
            edit.PrefixChanged=true;edit.SourcePrefix=newPrefix;
        }
        else if(target.SourceLineIndex<0)
        {
            WorldCreatureSpawn pending=worldPendingCreatureAdds.LastOrDefault(s=>!s.Lineage&&
                s.Room.Equals(target.Room,StringComparison.OrdinalIgnoreCase)&&s.DenNode==target.DenNode&&s.Amount>0&&
                s.Type.Equals(target.Type,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(s).Equals(WorldRawCreatureType(target),StringComparison.OrdinalIgnoreCase)&&
                string.Equals(s.SpawnData??string.Empty,WorldEffectiveSpawnData(target),StringComparison.Ordinal)&&s.SourcePrefix.Equals(oldPrefix,StringComparison.Ordinal));
            if(pending!=null)
            {
                // The RMB inspector expands xN to individual creatures. Move only the selected
                // displayed instance instead of silently moving the complete pending stack.
                int amount=Math.Clamp(Math.Max(1,target.Amount),1,pending.Amount);
                WorldCreatureSpawn merge=worldPendingCreatureAdds.FirstOrDefault(s=>!s.Lineage&&!ReferenceEquals(s,pending)&&
                    s.Room.Equals(pending.Room,StringComparison.OrdinalIgnoreCase)&&s.DenNode==pending.DenNode&&s.Amount>0&&
                    s.Type.Equals(pending.Type,StringComparison.OrdinalIgnoreCase)&&s.SourcePrefix.Equals(newPrefix,StringComparison.Ordinal)&&
                    WorldRawCreatureType(s).Equals(WorldRawCreatureType(pending),StringComparison.OrdinalIgnoreCase)&&
                    string.Equals(s.SpawnData??string.Empty,pending.SpawnData??string.Empty,StringComparison.Ordinal));
                if(merge!=null)merge.Amount+=amount;
                else worldPendingCreatureAdds.Add(new WorldCreatureSpawn
                {
                    Room=pending.Room,DenNode=pending.DenNode,Type=pending.Type,RawType=pending.RawType,SpawnData=pending.SpawnData,Amount=amount,
                    EditableSimple=true,Lineage=false,SourcePrefix=newPrefix,Context="Unsaved add | "+WorldPrefixContext(newPrefix),SourceLineIndex=-1
                });
                pending.Amount-=amount;if(pending.Amount<=0)worldPendingCreatureAdds.Remove(pending);
            }
        }
        else
        {
            // A preprocessor applies to the complete source row in the vanilla world format.
            // Move only this effective spawn entry by expressing it as a source-faithful removal
            // from the old row plus an add to a row with the new vanilla prefix.
            int amount=Math.Max(1,target.Amount);
            WorldCreatureSpawn rem=worldPendingCreatureRemovals.FirstOrDefault(r=>
                r.Room.Equals(target.Room,StringComparison.OrdinalIgnoreCase)&&r.DenNode==target.DenNode&&
                r.Type.Equals(target.Type,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(r).Equals(WorldRawCreatureType(target),StringComparison.OrdinalIgnoreCase)&&
                string.Equals(r.SpawnData??string.Empty,WorldEffectiveSpawnData(target),StringComparison.Ordinal)&&r.SourcePrefix.Equals(oldPrefix,StringComparison.Ordinal));
            if(rem!=null)rem.Amount+=amount;
            else worldPendingCreatureRemovals.Add(new WorldCreatureSpawn
            {
                Room=target.Room,DenNode=target.DenNode,Type=target.Type,RawType=target.RawType,SpawnData=WorldEffectiveSpawnData(target),Amount=amount,EditableSimple=true,
                SourcePrefix=oldPrefix,Context=target.Context,SourceLineIndex=target.SourceLineIndex
            });

            WorldCreatureSpawn add=worldPendingCreatureAdds.FirstOrDefault(a=>!a.Lineage&&
                a.Room.Equals(target.Room,StringComparison.OrdinalIgnoreCase)&&a.DenNode==target.DenNode&&
                a.Type.Equals(target.Type,StringComparison.OrdinalIgnoreCase)&&a.SourcePrefix.Equals(newPrefix,StringComparison.Ordinal)&&
                WorldRawCreatureType(a).Equals(WorldRawCreatureType(target),StringComparison.OrdinalIgnoreCase)&&
                string.Equals(a.SpawnData??string.Empty,WorldEffectiveSpawnData(target),StringComparison.Ordinal));
            if(add!=null)add.Amount+=amount;
            else worldPendingCreatureAdds.Add(new WorldCreatureSpawn
            {
                Room=target.Room,DenNode=target.DenNode,Type=target.Type,RawType=target.RawType,SpawnData=WorldEffectiveSpawnData(target),Amount=amount,EditableSimple=true,
                SourcePrefix=newPrefix,Context="Unsaved timeline edit | "+WorldPrefixContext(newPrefix)
            });
        }

        WorldRefreshCreatureDirtyFlag();
        worldStatus=$"{label} timeline: {WorldTimelineDisplayFromPrefix(newPrefix)}.";
    }

    private static void WorldAppendCreatureTimeline(WorldCreatureSpawn target,string rawTimeline)
    {
        if(target==null)return;
        string token=(rawTimeline??string.Empty).Trim();if(token.Length==0)return;
        token=WorldNormalizeTimelineToken(token);
        string clause=WorldTimelineClauseFromPrefix(WorldEffectiveSourcePrefix(target));
        bool exclude=clause.StartsWith("X-",StringComparison.Ordinal);
        string body=exclude?clause[2..]:clause;
        var tokens=body.Split(',').Select(x=>x.Trim()).Where(x=>x.Length>0).ToList();
        if(tokens.Any(x=>WorldNormalizeTimelineToken(x).Equals(token,StringComparison.OrdinalIgnoreCase)))return;
        tokens.Add(token);
        WorldSetCreatureTimeline(target,(exclude?"X-":string.Empty)+string.Join(",",tokens));
    }

    private static void WorldSetCreatureSpawnData(WorldCreatureSpawn target,string rawData)
    {
        if(target==null)return;
        string next=WorldNormalizeSpawnDataInput(rawData);string current=WorldEffectiveSpawnData(target);
        if(string.Equals(next,current,StringComparison.Ordinal))return;
        string label=WorldCreatureDisplayName(target.Type);
        WorldPushUndo($"Change spawn data for {label} in {WorldCreatureLocationLabel(target.Room,target.DenNode)}");

        if(!target.Lineage)
        {
            WorldAdjustSimpleQuantityNoUndo(target,-1);
            var replacement=new WorldCreatureSpawn
            {
                Room=target.Room,DenNode=target.DenNode,Type=target.Type,RawType=WorldRawCreatureType(target),SpawnData=next,Amount=1,
                EditableSimple=true,Lineage=false,SourcePrefix=WorldEffectiveSourcePrefix(target),Context=target.Context,SourceLineIndex=-1
            };
            WorldAdjustSimpleQuantityNoUndo(replacement,1);
        }
        else if(target.SourceLineIndex<0||target.PendingLineageStage)
        {
            WorldCreatureSpawn pending=worldPendingCreatureAdds.FirstOrDefault(s=>ReferenceEquals(s,target));
            if(pending==null&&target.PendingLineageStage)
                pending=worldPendingCreatureAdds.FirstOrDefault(s=>s.Lineage&&s.PendingLineageStage&&s.SourceLineIndex==target.SourceLineIndex&&s.LineageStageIndex==target.LineageStageIndex);
            if(pending==null&&target.LineageGroupId>0)
                pending=worldPendingCreatureAdds.FirstOrDefault(s=>s.Lineage&&s.LineageGroupId==target.LineageGroupId&&s.LineageStageIndex==target.LineageStageIndex);
            if(pending!=null)pending.SpawnData=next;else target.SpawnData=next;
        }
        else
        {
            WorldLineageEdit edit=WorldFindLineageEdit(target.SourceLineIndex,target.LineageStageIndex);
            if(edit==null){edit=new WorldLineageEdit{SourceLineIndex=target.SourceLineIndex,StageIndex=target.LineageStageIndex};worldPendingLineageEdits.Add(edit);}
            edit.SpawnDataChanged=true;edit.SpawnData=next;
        }
        WorldRefreshCreatureDirtyFlag();worldStatus=$"{label} spawn data: {(next.Length==0?"none":next)}.";
    }

    private static string WorldCreatureSelectionKey(WorldCreatureSpawn s)
    {
        if(s==null)return string.Empty;
        return string.Join("|",s.Room,s.DenNode.ToString(CultureInfo.InvariantCulture),s.Lineage?"L":"S",s.Type,WorldRawCreatureType(s),
            s.SourceLineIndex.ToString(CultureInfo.InvariantCulture),s.LineageStageIndex.ToString(CultureInfo.InvariantCulture),s.LineageGroupId.ToString(CultureInfo.InvariantCulture),
            WorldEffectiveSourcePrefix(s),WorldEffectiveSpawnData(s));
    }

    private static IEnumerable<(string Room,int Node,string Label)> WorldCreatureHomeChoices(WorldCreatureSpawn selected)
    {
        if(WorldCreatureSpawnCanUseOffscreen(selected))
            yield return (WorldOffscreenRoom,WorldOffscreenDenNode,"OFFSCREEN (virtual den)");
        bool garbage=selected!=null&&selected.Type.Equals("GarbageWorm",StringComparison.OrdinalIgnoreCase);
        foreach(WorldRoom room in worldRooms)
        {
            if(room==null||!worldCreatureDenSpots.TryGetValue(room.Name,out var spots))continue;
            foreach(WorldDenSpot spot in spots.Where(s=>s!=null&&s.GarbageHole==garbage).OrderBy(s=>s.AbstractNode))
                yield return (room.Name,spot.AbstractNode,$"{room.Name} | {(spot.GarbageHole?"Garbage Hole":"Den")} {spot.AbstractNode}");
        }
    }

    private static void WorldMoveCreatureHome(WorldCreatureSpawn target,string newRoom,int newDen)
    {
        if(target==null||string.IsNullOrWhiteSpace(newRoom))return;
        if(target.Room.Equals(newRoom,StringComparison.OrdinalIgnoreCase)&&target.DenNode==newDen)return;
        if(WorldIsOffscreenLocation(newRoom)&&!WorldCreatureSpawnCanUseOffscreen(target))
        {
            worldStatus=target.Lineage
                ?"Cannot move this LINEAGE to OFFSCREEN."
                :WorldCreatureOffscreenBlockedReason(target.Type);
            return;
        }
        string label=WorldCreatureDisplayName(target.Type);string oldLabel=WorldCreatureLocationLabel(target.Room,target.DenNode);string newLabel=WorldCreatureLocationLabel(newRoom,newDen);
        WorldPushUndo($"Move {label}: {oldLabel} -> {newLabel}");

        if(!target.Lineage)
        {
            WorldAdjustSimpleQuantityNoUndo(target,-1);
            var moved=new WorldCreatureSpawn
            {
                Room=newRoom,DenNode=newDen,Type=target.Type,RawType=WorldRawCreatureType(target),SpawnData=WorldEffectiveSpawnData(target),Amount=1,
                EditableSimple=true,Lineage=false,SourcePrefix=WorldEffectiveSourcePrefix(target),Context=target.Context,SourceLineIndex=-1
            };
            WorldAdjustSimpleQuantityNoUndo(moved,1);
        }
        else if(target.SourceLineIndex<0)
        {
            if(target.LineageGroupId>0)
            {
                foreach(WorldCreatureSpawn stage in worldPendingCreatureAdds.Where(s=>s.Lineage&&s.LineageGroupId==target.LineageGroupId&&s.Amount>0))
                {stage.Room=newRoom;stage.DenNode=newDen;}
            }
            else{target.Room=newRoom;target.DenNode=newDen;}
        }
        else
        {
            // Room/den is authored once for the complete LINEAGE row. Re-home the complete row,
            // preserving stage order, chances, timeline prefix and arbitrary spawn-data exactly.
            int sourceLine=target.SourceLineIndex;string prefix=WorldEffectiveSourcePrefix(target);
            var stages=WorldLineageStages(target).OrderBy(s=>s.LineageStageIndex).ToList();
            var copies=stages.Select(s=>new WorldCreatureSpawn
            {
                Room=newRoom,DenNode=newDen,Type=s.Type,RawType=WorldRawCreatureType(s),SpawnData=WorldEffectiveSpawnData(s),Amount=1,
                EditableSimple=false,Lineage=true,SourcePrefix=prefix,Context="Unsaved moved LINEAGE | "+WorldPrefixContext(prefix),SourceLineIndex=-1,
                LineageStageIndex=s.LineageStageIndex,LineageStageCount=stages.Count,LineageChance=WorldEffectiveLineageChance(s)
            }).ToList();

            foreach(WorldCreatureSpawn stage in worldExistingCreatureSpawns.Where(s=>s.Lineage&&s.SourceLineIndex==sourceLine).ToList())
            {
                WorldLineageEdit edit=WorldFindLineageEdit(sourceLine,stage.LineageStageIndex);
                if(edit==null){edit=new WorldLineageEdit{SourceLineIndex=sourceLine,StageIndex=stage.LineageStageIndex};worldPendingLineageEdits.Add(edit);}
                edit.Remove=true;
            }
            worldPendingCreatureAdds.RemoveAll(s=>s.Lineage&&s.PendingLineageStage&&s.SourceLineIndex==sourceLine);

            int groupId=WorldAllocatePendingLineageId();
            for(int i=0;i<copies.Count;i++)
            {
                copies[i].LineageGroupId=groupId;copies[i].LineageStageIndex=i;copies[i].LineageStageCount=copies.Count;copies[i].PendingLineageStage=false;
                worldPendingCreatureAdds.Add(copies[i]);
            }
            WorldNormalizePendingLineageGroup(groupId);
        }
        WorldRefreshCreatureDirtyFlag();worldStatus=$"Moved {label} from {oldLabel} to {newLabel}.";
    }

    private static void WorldOpenDenCreatureMenu(WorldRoom room,WorldDenSpot spot)
    {
        if(room==null||spot==null)return;
        worldDenMenuRoom=room.Name;worldDenMenuNode=spot.AbstractNode;worldDenMenuSelectedIndex=0;worldDenSpawnDataSelectionKey=string.Empty;
        worldOffscreenCreatureNodeSelected=false;worldDenMenuOpenPending=true;
    }

    private static void WorldOpenDenCreatureMenu(string room,int node)
    {
        if(string.IsNullOrWhiteSpace(room))return;
        worldDenMenuRoom=room;worldDenMenuNode=node;worldDenMenuSelectedIndex=0;worldDenSpawnDataSelectionKey=string.Empty;
        worldOffscreenCreatureNodeSelected=WorldIsOffscreenLocation(room);worldDenMenuOpenPending=true;
    }

    private static void WorldDrawDenCreatureMenuPopup()
    {
        if(worldDenMenuOpenPending)
        {
            ImGui.OpenPopup("Den creatures##world_den_creature_menu");
            worldDenMenuOpenPending=false;
        }
        // Keep the den inspector width deterministic every frame. This popup contains several
        // full-width (-1) widgets; leaving a regular popup to auto-fit those widgets creates a
        // positive feedback loop (popup grows -> available width grows -> full-width item grows ->
        // popup grows again). OFFSCREEN made this especially visible because the inspector stays
        // open persistently. Height is still content-driven, but capped to the usable viewport.
        ImGuiViewportPtr denPopupViewport=ImGui.GetMainViewport();
        float denPopupMaxHeight=Math.Max(260f,Math.Min(720f,denPopupViewport.WorkSize.Y-64f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(390f,0f),new Vector2(390f,denPopupMaxHeight));
        ImGui.SetNextWindowSize(new Vector2(390f,0f),ImGuiCond.Always);
        if(!RexImGui.BeginPopup("Den creatures##world_den_creature_menu"))return;
        ImGui.TextUnformatted(WorldIsOffscreenLocation(worldDenMenuRoom)
            ?"OFFSCREEN | Virtual den"
            :$"{worldDenMenuRoom} | Den {worldDenMenuNode}");
        RexImGui.Separator();

        // Den Properties parity: a den can receive the currently selected palette creature
        // directly from this inspector, even when the den is empty. OFFSCREEN follows Rain World's
        // CreatureTemplate.hibernateOffScreen gate; physical garbage holes remain GarbageWorm-only.
        bool menuOffscreen=WorldIsOffscreenLocation(worldDenMenuRoom);
        bool menuCanAdd=!string.IsNullOrWhiteSpace(worldSelectedCreatureType);
        if(menuCanAdd&&menuOffscreen)menuCanAdd=WorldCreatureCanUseOffscreen(worldSelectedCreatureType);
        else if(menuCanAdd)
        {
            bool wantGarbage=worldSelectedCreatureType.Equals("GarbageWorm",StringComparison.OrdinalIgnoreCase);
            menuCanAdd=worldCreatureDenSpots.TryGetValue(worldDenMenuRoom,out var menuSpots)&&
                menuSpots.Any(s=>s!=null&&s.AbstractNode==worldDenMenuNode&&s.GarbageHole==wantGarbage);
        }
        if(!menuCanAdd)ImGui.BeginDisabled();
        string addHereLabel=string.IsNullOrWhiteSpace(worldSelectedCreatureType)
            ?"Add selected creature here"
            :$"Add {WorldCreatureDisplayName(worldSelectedCreatureType)} here";
        if(RexImGui.Button(addHereLabel+"##world_den_add_selected",new Vector2(-1f,25f)))
        {
            if(menuOffscreen)WorldAddCreatureOffscreen();
            else WorldAddSelectedCreatureAtLocation(worldDenMenuRoom,worldDenMenuNode,$"{worldDenMenuRoom} den {worldDenMenuNode}");
        }
        if(!menuCanAdd)ImGui.EndDisabled();
        if(menuOffscreen&&ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))RexImGui.SetTooltip(menuCanAdd
            ?"Adds the selected creature to OFFSCREEN."
            :WorldCreatureOffscreenBlockedReason(worldSelectedCreatureType));
        RexImGui.Separator();

        // Match the World Editor timeline view: General/global spawns remain visible, while
        // timeline-gated spawns from other campaigns are hidden from this den list.
        // Selecting Timeline=None keeps the existing all-campaign overview behavior.
        var spawns=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
        if(spawns.Count==0)
        {
            ImGui.TextDisabled(WorldIsOffscreenLocation(worldDenMenuRoom)?"No OFFSCREEN creatures.":"No creatures in this den.");
            ImGui.EndPopup();return;
        }

        worldDenMenuSelectedIndex=Math.Clamp(worldDenMenuSelectedIndex,0,spawns.Count-1);
        ImGui.TextDisabled("Creatures");
        for(int i=0;i<spawns.Count;i++)
        {
            WorldCreatureSpawn spawn=spawns[i];
            string suffix=spawn.Amount>1?$" x{spawn.Amount}":string.Empty;
            int displayStage=0;
            if(spawn.Lineage)
            {
                var stageRows=spawns.Where(s=>s.Lineage&&WorldSameLineageRow(s,spawn)).OrderBy(s=>s.LineageStageIndex).ToList();
                displayStage=Math.Max(1,stageRows.FindIndex(s=>s.LineageStageIndex==spawn.LineageStageIndex&&
                    s.Type.Equals(spawn.Type,StringComparison.OrdinalIgnoreCase))+1);
            }
            string lineage=spawn.Lineage?$"  [Stage {displayStage}]":string.Empty;
            // Default Selectable behavior closes a popup. This popup is a persistent den inspector,
            // so selecting another creature must switch selection without dismissing the menu.
            if(RexImGui.Selectable($"{WorldCreatureDisplayName(spawn.Type)}{suffix}{lineage}##den_spawn_{i}",
                i==worldDenMenuSelectedIndex,ImGuiSelectableFlags.DontClosePopups))
                worldDenMenuSelectedIndex=i;
        }

        spawns=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
        if(spawns.Count==0){ImGui.EndPopup();return;}
        worldDenMenuSelectedIndex=Math.Clamp(worldDenMenuSelectedIndex,0,spawns.Count-1);
        WorldCreatureSpawn selected=spawns[worldDenMenuSelectedIndex];
        // The terminal NONE entry is a vanilla serialization sentinel, not a user-editable
        // lineage stage. Never leave the inspector focused on it: that was the path that made
        // a newly-defined 0% lineage look permanently disabled.
        if(selected.Lineage&&WorldRawCreatureType(selected).Equals("NONE",StringComparison.OrdinalIgnoreCase))
        {
            int editableIndex=spawns.FindIndex(s=>s.Lineage&&WorldSameLineageRow(s,selected)&&
                !WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase));
            if(editableIndex>=0){worldDenMenuSelectedIndex=editableIndex;selected=spawns[editableIndex];}
        }
        RexImGui.Separator();ImGui.TextDisabled("Parameters");

        // Creature Properties parity with the standalone World Editor: every spawn can be re-homed
        // between physical dens and Rain World's virtual OFFSCREEN den. LINEAGE home belongs to the
        // complete row, so moving any stage moves the complete lineage without flattening it.
        string homePreview=WorldIsOffscreenLocation(selected.Room)?"OFFSCREEN":$"{selected.Room} | Den {selected.DenNode}";
        ImGui.SetNextItemWidth(-1f);
        if(RexImGui.BeginCombo("Home / den##world_den_home",homePreview))
        {
            foreach(var home in WorldCreatureHomeChoices(selected))
            {
                bool current=selected.Room.Equals(home.Room,StringComparison.OrdinalIgnoreCase)&&selected.DenNode==home.Node;
                if(RexImGui.Selectable(home.Label,current))
                {
                    bool wasLineage=selected.Lineage;string selectedType=selected.Type;string selectedRaw=WorldRawCreatureType(selected);
                    string selectedPrefix=WorldEffectiveSourcePrefix(selected);string selectedData=WorldEffectiveSpawnData(selected);int selectedStage=selected.LineageStageIndex;
                    WorldMoveCreatureHome(selected,home.Room,home.Node);
                    worldDenMenuRoom=home.Room;worldDenMenuNode=home.Node;worldDenSpawnDataSelectionKey=string.Empty;
                    spawns=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
                    int movedIndex=spawns.FindLastIndex(s=>s.Lineage==wasLineage&&s.Type.Equals(selectedType,StringComparison.OrdinalIgnoreCase)&&
                        WorldRawCreatureType(s).Equals(selectedRaw,StringComparison.OrdinalIgnoreCase)&&WorldEffectiveSourcePrefix(s).Equals(selectedPrefix,StringComparison.Ordinal)&&
                        WorldEffectiveSpawnData(s).Equals(selectedData,StringComparison.Ordinal)&&(!wasLineage||s.LineageStageIndex==selectedStage));
                    worldDenMenuSelectedIndex=movedIndex>=0?movedIndex:Math.Clamp(worldDenMenuSelectedIndex,0,Math.Max(0,spawns.Count-1));
                    if(spawns.Count>0)selected=spawns[worldDenMenuSelectedIndex];
                }
                if(current)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }

        if(!selected.Lineage)
        {
            if(RexImGui.Button("Define lineage",new Vector2(-1f,26f)))
            {
                string convertedType=selected.Type;string convertedPrefix=WorldEffectiveSourcePrefix(selected);
                WorldSetCreatureLineage(selected,true);
                spawns=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
                int convertedIndex=spawns.FindLastIndex(s=>s.Lineage&&s.Type.Equals(convertedType,StringComparison.OrdinalIgnoreCase)&&
                    WorldEffectiveSourcePrefix(s).Equals(convertedPrefix,StringComparison.Ordinal));
                if(convertedIndex>=0)worldDenMenuSelectedIndex=convertedIndex;
                selected=spawns[Math.Clamp(worldDenMenuSelectedIndex,0,spawns.Count-1)];
            }
            if(ImGui.IsItemHovered())RexImGui.SetTooltip(selected.Amount>1
                ?"Defines a LINEAGE from one creature in this stack. The remaining amount stays as a normal spawn."
                :"Defines a LINEAGE starting with this creature.");
        }
        else
        {
            // Keep the required terminal NONE sentinel internal. Rained/Rain World authors
            // edit creature stages; exposing NONE as a normal row only creates a fake locked 0%.
            var lineageStages=WorldLineageStages(selected)
                .Where(s=>!WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase)).ToList();
            ImGui.TextDisabled("Lineage stages");
            for(int stageListIndex=0;stageListIndex<lineageStages.Count;stageListIndex++)
            {
                WorldCreatureSpawn stage=lineageStages[stageListIndex];
                bool stageSelected=WorldSameLineageRow(stage,selected)&&stage.LineageStageIndex==selected.LineageStageIndex&&
                    stage.Type.Equals(selected.Type,StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Selectable($"Stage {stageListIndex+1}: {WorldCreatureDisplayName(stage.Type)}##lineage_stage_{stageListIndex}",
                    stageSelected,ImGuiSelectableFlags.DontClosePopups))
                {
                    int idx=spawns.FindIndex(s=>s.Lineage&&WorldSameLineageRow(s,stage)&&s.LineageStageIndex==stage.LineageStageIndex&&
                        s.Type.Equals(stage.Type,StringComparison.OrdinalIgnoreCase));
                    if(idx>=0){worldDenMenuSelectedIndex=idx;selected=spawns[idx];}
                }
            }

            if(RexImGui.Button("Add stage",new Vector2(-1f,24f)))
            {
                worldDenLineageStageSearch=string.Empty;
                ImGui.OpenPopup("Add lineage stage##world_den_lineage_stage_add");
            }
            if(RexImGui.BeginPopup("Add lineage stage##world_den_lineage_stage_add"))
            {
                ImGui.SetNextItemWidth(250f);
                RexImGui.InputTextWithHint("##world_lineage_stage_search","Search creatures",ref worldDenLineageStageSearch,128);
                RexImGui.BeginChild("##world_lineage_stage_list",new Vector2(270f,230f),true);
                IEnumerable<string> stageTypes=WorldCreaturePaletteTypes();
                foreach(string type in stageTypes)
                {
                    if(WorldIsOffscreenLocation(selected.Room)&&!WorldCreatureCanUseOffscreen(type))continue;
                    if(!string.IsNullOrWhiteSpace(worldDenLineageStageSearch)&&
                       type.IndexOf(worldDenLineageStageSearch,StringComparison.OrdinalIgnoreCase)<0&&
                       WorldCreatureDisplayName(type).IndexOf(worldDenLineageStageSearch,StringComparison.OrdinalIgnoreCase)<0)continue;
                    if(RexImGui.Selectable(WorldCreatureDisplayName(type),false))
                    {
                        WorldCreatureSpawn added=WorldAddLineageStage(selected,type);
                        ImGui.CloseCurrentPopup();
                        spawns=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
                        if(added!=null)
                        {
                            int idx=spawns.FindLastIndex(s=>s.Lineage&&
                                ((added.SourceLineIndex>=0&&s.SourceLineIndex==added.SourceLineIndex&&s.LineageStageIndex==added.LineageStageIndex)||
                                 (added.SourceLineIndex<0&&s.LineageGroupId==added.LineageGroupId&&s.LineageStageIndex==added.LineageStageIndex)));
                            if(idx>=0)worldDenMenuSelectedIndex=idx;
                        }
                    }
                }
                ImGui.EndChild();
                ImGui.EndPopup();
            }
        }

        if(!selected.Lineage)
        {
            int currentQuantity=WorldSimpleSpawnQuantity(selected);int quantity=Math.Max(1,currentQuantity);
            ImGui.SetNextItemWidth(150f);
            bool quantityChanged=RexImGui.InputInt("Quantity##world_den_quantity",ref quantity,1,10);
            if(ImGui.IsItemActivated())WorldPushUndo($"Change {WorldCreatureDisplayName(selected.Type)} quantity in {WorldCreatureLocationLabel(selected.Room,selected.DenNode)}");
            if(quantityChanged)
            {
                quantity=Math.Clamp(quantity,1,999);int delta=quantity-currentQuantity;
                if(delta!=0)
                {
                    WorldAdjustSimpleQuantityNoUndo(selected,delta);
                    worldStatus=$"{WorldCreatureDisplayName(selected.Type)} quantity in {WorldCreatureLocationLabel(selected.Room,selected.DenNode)}: {quantity}.";
                }
            }
        }
        else ImGui.TextDisabled("Quantity: 1 per lineage stage");

        // Spawn data is one Rain World {...} token whose comma-separated entries behave like
        // small tags/parameters. Present those entries directly instead of forcing raw text editing.
        string spawnDataKey=WorldCreatureSelectionKey(selected);
        if(!spawnDataKey.Equals(worldDenSpawnDataSelectionKey,StringComparison.Ordinal))
        {
            worldDenSpawnDataSelectionKey=spawnDataKey;worldDenSpawnDataBuffer=string.Empty;
        }
        List<string> spawnTags=WorldSpawnDataTags(WorldEffectiveSpawnData(selected));
        ImGui.TextDisabled("Tags");
        int removeTag=-1;
        for(int tagIndex=0;tagIndex<spawnTags.Count;tagIndex++)
        {
            ImGui.PushID("world_spawn_tag_"+tagIndex);
            ImGui.TextUnformatted(spawnTags[tagIndex]);
            ImGui.SameLine();
            if(RexImGui.SmallButton("x"))removeTag=tagIndex;
            ImGui.PopID();
        }
        if(spawnTags.Count==0)ImGui.TextDisabled("None");
        if(removeTag>=0&&removeTag<spawnTags.Count)
        {
            spawnTags.RemoveAt(removeTag);
            selected=WorldApplySpawnDataInspectorEdit(selected,WorldBuildSpawnDataTags(spawnTags));
            spawns=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
            if(selected==null&&spawns.Count>0)selected=spawns[Math.Clamp(worldDenMenuSelectedIndex,0,spawns.Count-1)];
            spawnTags=selected==null?new List<string>():WorldSpawnDataTags(WorldEffectiveSpawnData(selected));
        }

        string pendingTag=null;
        ImGui.SetNextItemWidth(180f);
        if(RexImGui.BeginCombo("##world_den_tag_add","Add tag..."))
        {
            string[] commonTags={"PreCycle","Night","Winter","Ignorecycle","AlternateForm","Voidsea"};
            foreach(string tag in commonTags)
            {
                bool exists=spawnTags.Any(x=>x.Equals(tag,StringComparison.OrdinalIgnoreCase));
                if(exists)ImGui.BeginDisabled();
                if(RexImGui.Selectable(tag,false))pendingTag=tag;
                if(exists)ImGui.EndDisabled();
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(155f);
        RexImGui.InputTextWithHint("##world_den_tag_custom","Custom tag",ref worldDenSpawnDataBuffer,128);
        ImGui.SameLine();
        if(RexImGui.Button("+##world_den_tag_custom_add",new Vector2(28f,0f)))pendingTag=(worldDenSpawnDataBuffer??string.Empty).Trim();
        if(!string.IsNullOrWhiteSpace(pendingTag))
        {
            string clean=pendingTag.Trim().Trim('{','}');
            if(clean.Length>0&&!spawnTags.Any(x=>x.Equals(clean,StringComparison.OrdinalIgnoreCase)))
            {
                spawnTags.Add(clean);
                selected=WorldApplySpawnDataInspectorEdit(selected,WorldBuildSpawnDataTags(spawnTags));
                spawns=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
                if(selected==null&&spawns.Count>0)selected=spawns[Math.Clamp(worldDenMenuSelectedIndex,0,spawns.Count-1)];
            }
            worldDenSpawnDataBuffer=string.Empty;
        }

        string effectivePrefix=WorldEffectiveSourcePrefix(selected);
        string timelineClause=WorldTimelineClauseFromPrefix(effectivePrefix);
        string timelinePreview=WorldTimelineDisplayFromPrefix(effectivePrefix);
        ImGui.SetNextItemWidth(210f);
        if(RexImGui.BeginCombo("Timeline##world_den_timeline",timelinePreview))
        {
            bool general=timelineClause.Length==0;
            if(RexImGui.Selectable("General",general))
            {
                WorldSetCreatureTimeline(selected,string.Empty);
            }
            if(general)ImGui.SetItemDefaultFocus();

            var timelineEntries=new List<string>(RexTimelineCatalog.Entries(string.Empty));
            string rawBody=timelineClause.StartsWith("X-",StringComparison.Ordinal)?timelineClause[2..]:timelineClause;
            foreach(string raw in rawBody.Split(','))
            {
                string token=raw.Trim();
                if(token.Length>0&&!timelineEntries.Any(x=>x.Equals(token,StringComparison.OrdinalIgnoreCase)))timelineEntries.Add(token);
            }
            foreach(string value in timelineEntries)
            {
                bool current=!timelineClause.StartsWith("X-",StringComparison.Ordinal)&&
                    timelineClause.Split(',').Any(x=>WorldNormalizeTimelineToken(x).Equals(WorldNormalizeTimelineToken(value),StringComparison.OrdinalIgnoreCase));
                if(RexImGui.Selectable(RexTimelineCatalog.DisplayName(value),current))
                    WorldSetCreatureTimeline(selected,value);
                if(current)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if(RexImGui.Button("+##world_den_timeline_plus",new Vector2(30f,0f)))
        {
            worldDenTimelineCustomBuffer=string.Empty;worldDenTimelineCustomError=string.Empty;
            ImGui.OpenPopup("Add timeline##world_den_timeline_add");
        }

        if(RexImGui.BeginPopup("Add timeline##world_den_timeline_add"))
        {
            ImGui.TextDisabled("Append timeline");
            string currentClause=WorldTimelineClauseFromPrefix(WorldEffectiveSourcePrefix(selected));
            string currentBody=currentClause.StartsWith("X-",StringComparison.Ordinal)?currentClause[2..]:currentClause;
            var currentTokens=currentBody.Split(',').Select(x=>WorldNormalizeTimelineToken(x)).Where(x=>x.Length>0).ToList();
            foreach(string value in RexTimelineCatalog.Entries(string.Empty))
            {
                bool exists=currentTokens.Any(x=>x.Equals(WorldNormalizeTimelineToken(value),StringComparison.OrdinalIgnoreCase));
                if(exists)ImGui.BeginDisabled();
                if(RexImGui.Selectable(RexTimelineCatalog.DisplayName(value),false))
                {
                    WorldAppendCreatureTimeline(selected,value);
                    ImGui.CloseCurrentPopup();
                }
                if(exists)ImGui.EndDisabled();
            }
            RexImGui.Separator();
            ImGui.TextDisabled("Custom timeline ExtEnum");
            ImGui.SetNextItemWidth(215f);
            RexImGui.InputText("##world_den_custom_timeline",ref worldDenTimelineCustomBuffer,128);
            ImGui.SameLine();
            if(RexImGui.Button("Add##world_den_custom_timeline_add"))
            {
                if(RexTimelineCatalog.AddCustom(worldDenTimelineCustomBuffer,out string saved,out string error))
                {
                    WorldAppendCreatureTimeline(selected,saved);
                    worldDenTimelineCustomBuffer=string.Empty;worldDenTimelineCustomError=string.Empty;
                    ImGui.CloseCurrentPopup();
                }
                else worldDenTimelineCustomError=error;
            }
            if(!string.IsNullOrWhiteSpace(worldDenTimelineCustomError))ImGui.TextDisabled(worldDenTimelineCustomError);
            ImGui.EndPopup();
        }

        // Rain World's X- preprocessor is an exclusion list. The old REX inspector could display
        // authored X- rows but could not create/edit that mode, which made slugcat-dependent
        // creature properties incomplete compared with the standalone World Editor.
        string latestClause=WorldTimelineClauseFromPrefix(WorldEffectiveSourcePrefix(selected));
        bool excludedTimelineList=latestClause.StartsWith("X-",StringComparison.Ordinal);
        bool hasTimelineList=latestClause.Length>0;
        if(!hasTimelineList)ImGui.BeginDisabled();
        bool excludedToggle=excludedTimelineList;
        if(RexImGui.Checkbox("Exclude listed timelines (X-)##world_den_timeline_exclude",ref excludedToggle))
        {
            string body=excludedTimelineList?latestClause[2..]:latestClause;
            WorldSetCreatureTimeline(selected,(excludedToggle?"X-":string.Empty)+body);
        }
        if(!hasTimelineList)ImGui.EndDisabled();

        if(selected.Lineage)
        {
            ImGui.TextDisabled("Timeline applies to the complete lineage.");
            var currentLineageStages=WorldLineageStages(selected);
            WorldCreatureSpawn visualFinal=currentLineageStages.LastOrDefault();
            bool finalStage=visualFinal!=null&&WorldSameLineageRow(visualFinal,selected)&&
                visualFinal.LineageStageIndex==selected.LineageStageIndex&&
                WorldRawCreatureType(visualFinal).Equals(WorldRawCreatureType(selected),StringComparison.OrdinalIgnoreCase);
            bool terminalNone=WorldRawCreatureType(selected).Equals("NONE",StringComparison.OrdinalIgnoreCase);
            // Old one-stage authored lineages may not have our internal NONE sentinel yet. Their
            // 0% value must still be editable; create the sentinel only when the user changes it.
            bool needsTerminal=finalStage&&!terminalNone;
            float pct=terminalNone?0f:Math.Clamp(selected.LineageChance*100f,0f,100f);
            ImGui.SetNextItemWidth(170f);
            bool changed=false;
            if(!terminalNone)
                changed=RexImGui.SliderFloat("Chance %",ref pct,0f,100f,"%.1f%%");
            else
                ImGui.TextDisabled("Chance %: terminal");
            if(!terminalNone&&ImGui.IsItemActivated())WorldPushUndo($"Change lineage chance for {WorldCreatureDisplayName(selected.Type)} in {selected.Room} den {selected.DenNode}");
            if(!terminalNone&&changed)
            {
                if(needsTerminal)WorldEnsureTerminalNoneStageNoUndo(selected);
                WorldSetLineageChance(selected,pct/100f);
                worldStatus=$"Stage {selected.LineageStageIndex+1} chance: {pct:0.#}%";
            }
        }
        else ImGui.TextDisabled("Chance %: --");

        if(selected.Amount>1)ImGui.TextDisabled($"Amount: {selected.Amount}");
        string context=WorldPrefixContext(WorldEffectiveSourcePrefix(selected));
        if(!string.IsNullOrWhiteSpace(context))ImGui.TextDisabled(context);

        ImGui.Spacing();
        if(selected.Lineage&&RexImGui.Button("Remove entire lineage",new Vector2(-1f,26f)))
        {
            WorldRemoveEntireLineage(selected);
            var afterLineage=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
            if(afterLineage.Count==0){ImGui.CloseCurrentPopup();worldDenMenuSelectedIndex=0;}
            else worldDenMenuSelectedIndex=Math.Clamp(worldDenMenuSelectedIndex,0,afterLineage.Count-1);
        }
        if(selected.Lineage&&ImGui.IsItemHovered())RexImGui.SetTooltip("Removes the complete LINEAGE row, including every stage. Ctrl+Z restores it.");
        if(RexImGui.Button(selected.Lineage?"Remove stage":"Remove creature",new Vector2(-1f,28f)))
        {
            WorldRemoveCreatureSpawn(selected);
            var after=WorldSpawnsAtExpanded(worldDenMenuRoom,worldDenMenuNode,true);
            if(after.Count==0){ImGui.CloseCurrentPopup();worldDenMenuSelectedIndex=0;}
            else worldDenMenuSelectedIndex=Math.Clamp(worldDenMenuSelectedIndex,0,after.Count-1);
        }
        ImGui.EndPopup();
    }

    private static void WorldApplyLineageEdits(List<string> lines,ref int start,ref int end)
    {
        var sourceLines=worldPendingLineageEdits.Where(e=>e.SourceLineIndex>=0&&(e.Remove||e.ChanceChanged||e.PrefixChanged||e.SpawnDataChanged)).Select(e=>e.SourceLineIndex)
            .Concat(worldPendingCreatureAdds.Where(s=>s.Lineage&&s.PendingLineageStage&&s.SourceLineIndex>=0&&s.Amount>0).Select(s=>s.SourceLineIndex))
            .Distinct().OrderByDescending(i=>i).ToList();
        if(sourceLines.Count==0)return;

        foreach(int sourceLine in sourceLines)
        {
            int i=sourceLine;if(i<=start||i>=end||i<0||i>=lines.Count)continue;
            var edits=worldPendingLineageEdits.Where(e=>e.SourceLineIndex==sourceLine&&(e.Remove||e.ChanceChanged||e.PrefixChanged||e.SpawnDataChanged)).ToList();
            var additions=worldPendingCreatureAdds.Where(s=>s.Lineage&&s.PendingLineageStage&&s.SourceLineIndex==sourceLine&&s.Amount>0)
                .OrderBy(s=>s.LineageStageIndex).ToList();

            string raw=lines[i];int ci=raw.IndexOf("//",StringComparison.Ordinal);string comment=ci>=0?raw[ci..]:string.Empty;string code=(ci>=0?raw[..ci]:raw).Trim();
            string stripped=code;string prefix=WorldTakePreprocessorPrefix(ref stripped,out _);
            if(!stripped.StartsWith("LINEAGE",StringComparison.OrdinalIgnoreCase))continue;
            string[] f=stripped.Split(new[]{" : "},StringSplitOptions.None);if(f.Length<4)continue;
            var entries=WorldSplitSpawnerEntries(f[3]).ToList();bool changed=false;

            WorldLineageEdit prefixEdit=edits.LastOrDefault(e=>e.PrefixChanged);
            if(prefixEdit!=null&&prefixEdit.PrefixChanged)
            {
                prefix=prefixEdit.SourcePrefix??string.Empty;
                changed=true;
            }

            foreach(WorldLineageEdit edit in edits)
            {
                if(edit.StageIndex<0||edit.StageIndex>=entries.Count)continue;
                if(edit.Remove){entries[edit.StageIndex]=null;changed=true;continue;}
                if((edit.ChanceChanged||edit.SpawnDataChanged)&&WorldTryParseLineageStage(entries[edit.StageIndex],out string rawType,out _,out float oldChance,out string spawnData))
                {
                    float nextChance=edit.ChanceChanged?edit.Chance:oldChance;
                    string nextData=edit.SpawnDataChanged?(edit.SpawnData??string.Empty):spawnData;
                    entries[edit.StageIndex]=WorldBuildLineageStage(rawType,nextChance,nextData);changed=true;
                }
            }

            bool removedStage=edits.Any(e=>e.Remove);
            entries=entries.Where(e=>e!=null).ToList();

            if(additions.Count>0)
            {
                // Preserve a terminal NONE sentinel at the end. New creature stages belong BEFORE
                // it; this is what makes a 0% first-stage progression editable without violating
                // Rain World's rule that the actual final stage has a 0 chance.
                string terminalEntry=null;
                if(entries.Count>0&&WorldTryParseLineageStage(entries[^1],out string terminalRaw,out _,out _,out string terminalSpawnData)&&terminalRaw.Equals("NONE",StringComparison.OrdinalIgnoreCase))
                {
                    terminalEntry=WorldBuildLineageStage(terminalRaw,0f,terminalSpawnData);
                    entries.RemoveAt(entries.Count-1);
                }
                // If this row already has (or is about to receive) terminal NONE, the preceding
                // stage's 0% is real authored progression and must not be silently rewritten.
                // Only old rows whose final CREATURE itself was terminal need a default chance
                // when a new non-terminal creature stage is appended.
                bool hasTerminalNone=terminalEntry!=null||additions.Any(a=>WorldRawCreatureType(a).Equals("NONE",StringComparison.OrdinalIgnoreCase));
                if(!hasTerminalNone&&entries.Count>0&&WorldTryParseLineageStage(entries[^1],out string priorRaw,out _,out float priorChance,out string priorSpawnData)&&priorChance<=0f)
                    entries[^1]=WorldBuildLineageStage(priorRaw,1f,priorSpawnData);
                foreach(WorldCreatureSpawn add in additions.OrderBy(a=>WorldRawCreatureType(a).Equals("NONE",StringComparison.OrdinalIgnoreCase)?1:0).ThenBy(a=>a.LineageStageIndex))
                {
                    string addedRaw=WorldRawCreatureType(add);
                    if(addedRaw.Equals("NONE",StringComparison.OrdinalIgnoreCase))terminalEntry=WorldBuildLineageStage(addedRaw,0f,add.SpawnData);
                    else entries.Add(WorldBuildLineageStage(addedRaw,add.LineageChance,add.SpawnData));
                }
                if(terminalEntry!=null)entries.Add(terminalEntry);
                changed=true;
            }

            if(entries.Count==0){lines.RemoveAt(i);end--;continue;}
            if(entries.Count==1&&WorldTryParseLineageStage(entries[0],out string onlyRaw,out _,out _,out _)&&onlyRaw.Equals("NONE",StringComparison.OrdinalIgnoreCase))
            {
                // NONE is only an internal terminal sentinel; never serialize a lineage that has
                // no actual creature stages left. Removing the final creature removes the row.
                lines.RemoveAt(i);end--;continue;
            }
            if((removedStage||additions.Count>0)&&WorldTryParseLineageStage(entries[^1],out string lastRaw,out _,out _,out string lastSpawnData))
                entries[^1]=WorldBuildLineageStage(lastRaw,0f,lastSpawnData);

            if(!changed)continue;
            f[3]=string.Join(", ",entries);
            lines[i]=prefix+string.Join(" : ",f)+(comment.Length>0?" "+comment:string.Empty);
        }
    }

    private static void WorldApplyCreatureRemovals(List<string> lines,ref int start,ref int end)
    {
        if(worldPendingCreatureRemovals.Count==0)return;
        var remaining=worldPendingCreatureRemovals.Select(r=>new WorldCreatureSpawn{Room=r.Room,DenNode=r.DenNode,Type=r.Type,RawType=r.RawType,SpawnData=r.SpawnData,Amount=r.Amount,SourcePrefix=r.SourcePrefix,EditableSimple=true}).ToList();
        for(int i=start+1;i<end;i++)
        {
            string raw=lines[i];int ci=raw.IndexOf("//",StringComparison.Ordinal);string comment=ci>=0?raw[ci..]:string.Empty;string code=(ci>=0?raw[..ci]:raw).Trim();
            if(code.Length==0)continue;string stripped=code;string prefix=WorldTakePreprocessorPrefix(ref stripped,out _);if(stripped.StartsWith("LINEAGE",StringComparison.OrdinalIgnoreCase))continue;
            int sep=stripped.IndexOf(" : ",StringComparison.Ordinal);if(sep<=0)continue;string room=stripped[..sep].Trim();string rhs=stripped[(sep+3)..].Trim();var outEntries=new List<string>();bool changed=false;
            foreach(string entry in WorldSplitSpawnerEntries(rhs))
            {
                if(!WorldTryParseSimpleSpawnEntry(entry,out int den,out string rawType,out string type,out int amount,out string spawnData)){outEntries.Add(entry);continue;}
                var rem=remaining.FirstOrDefault(r=>r.Amount>0&&r.Room.Equals(room,StringComparison.OrdinalIgnoreCase)&&r.DenNode==den&&
                    r.Type.Equals(type,StringComparison.OrdinalIgnoreCase)&&WorldRawCreatureType(r).Equals(rawType,StringComparison.OrdinalIgnoreCase)&&
                    string.Equals(r.SpawnData??string.Empty,spawnData??string.Empty,StringComparison.Ordinal)&&r.SourcePrefix.Equals(prefix,StringComparison.Ordinal));
                if(rem!=null)
                {
                    int cut=Math.Min(amount,rem.Amount);amount-=cut;rem.Amount-=cut;changed|=cut>0;
                }
                if(amount>0)outEntries.Add(changed?WorldBuildSimpleSpawnEntry(den,rawType,amount,spawnData):entry);
            }
            if(!changed)continue;
            if(outEntries.Count==0){lines.RemoveAt(i);i--;end--;continue;}
            lines[i]=prefix+room+" : "+string.Join(", ",outEntries)+(comment.Length>0?" "+comment:string.Empty);
        }
    }

    private static string WorldCreatureSimplePersistenceKey(WorldCreatureSpawn spawn)
    {
        if(spawn==null)return string.Empty;
        return (spawn.Room??string.Empty).Trim().ToUpperInvariant()+"\u001f"+spawn.DenNode.ToString(CultureInfo.InvariantCulture)+"\u001f"+
            (spawn.Type??string.Empty).Trim().ToUpperInvariant()+"\u001f"+WorldRawCreatureType(spawn).Trim().ToUpperInvariant()+"\u001f"+
            (WorldEffectiveSpawnData(spawn)??string.Empty)+"\u001f"+(WorldEffectiveSourcePrefix(spawn)??string.Empty);
    }

    private static int WorldCreatureEffectiveSimpleQuantity(WorldCreatureSpawn prototype)
    {
        if(prototype==null||prototype.Lineage)return 0;
        string key=WorldCreatureSimplePersistenceKey(prototype);int total=0;
        foreach(WorldCreatureSpawn spawn in WorldSpawnsAt(prototype.Room,prototype.DenNode,false))
            if(spawn!=null&&!spawn.Lineage&&WorldCreatureSimplePersistenceKey(spawn).Equals(key,StringComparison.Ordinal))
                total+=Math.Max(0,spawn.Amount);
        return total;
    }

    private static void WorldRestoreMissingSavedCreatureAdds(IEnumerable<(WorldCreatureSpawn Spawn,int Expected)> expectedAdds)
    {
        if(expectedAdds==null)return;
        foreach(var item in expectedAdds)
        {
            WorldCreatureSpawn prototype=item.Spawn;if(prototype==null||prototype.Lineage)continue;
            int actual=WorldCreatureEffectiveSimpleQuantity(prototype),missing=Math.Max(0,item.Expected-actual);if(missing<=0)continue;
            string key=WorldCreatureSimplePersistenceKey(prototype);
            WorldCreatureSpawn pending=worldPendingCreatureAdds.FirstOrDefault(x=>x!=null&&!x.Lineage&&x.Amount>0&&WorldCreatureSimplePersistenceKey(x).Equals(key,StringComparison.Ordinal));
            if(pending!=null)pending.Amount+=missing;
            else worldPendingCreatureAdds.Add(new WorldCreatureSpawn
            {
                Room=prototype.Room,DenNode=prototype.DenNode,Type=prototype.Type,RawType=prototype.RawType,SpawnData=prototype.SpawnData,Amount=missing,
                EditableSimple=true,Lineage=false,SourcePrefix=prototype.SourcePrefix,Context="Unsaved add restored after persistence verification",SourceLineIndex=-1
            });
        }
        WorldRefreshCreatureDirtyFlag();
    }

    private static void WorldSaveCreatureChanges()
    {
        string creatureFile=currentProject!=null&&currentProject.Kind==RexProjectKind.World?ProjectWorldSavePathOrCurrent():WorldCreatureDataFile();
        if(!worldDirtyCreatures||(!worldPendingCreatureAdds.Any(s=>s.Amount>0)&&!worldPendingCreatureRemovals.Any(s=>s.Amount>0)&&!worldPendingLineageEdits.Any(e=>e.Remove||e.ChanceChanged||e.PrefixChanged||e.SpawnDataChanged))||string.IsNullOrWhiteSpace(creatureFile)||!File.Exists(creatureFile))return;
        try
        {
            // Snapshot the exact effective quantities BEFORE serialization.  A successful Save World
            // must reload at least these quantities.  If a malformed/custom world causes the parser
            // to miss a freshly written row, restore the missing delta as pending instead of making
            // the creature vanish from the editor.
            var expectedSimpleAdds=worldPendingCreatureAdds.Where(s=>s!=null&&!s.Lineage&&s.Amount>0)
                .GroupBy(WorldCreatureSimplePersistenceKey,StringComparer.Ordinal)
                .Select(g=>{WorldCreatureSpawn p=g.First();return (Spawn:WorldCloneCreatureSpawn(p),Expected:WorldCreatureEffectiveSimpleQuantity(p));}).ToList();
            int added=worldPendingCreatureAdds.Sum(s=>Math.Max(0,s.Amount)),removed=worldPendingCreatureRemovals.Sum(s=>Math.Max(0,s.Amount));
            int lineageEdits=worldPendingLineageEdits.Count(e=>e.Remove||e.ChanceChanged||e.PrefixChanged||e.SpawnDataChanged);
            var lines=File.ReadAllLines(creatureFile).ToList();int start=-1,end=-1;
            for(int i=0;i<lines.Count;i++)
            {
                string code=lines[i];int ci=code.IndexOf("//",StringComparison.Ordinal);if(ci>=0)code=code[..ci];string marker=code.Trim().Replace(" ","").Replace("\t","").ToUpperInvariant();
                if(marker=="CREATURES")start=i;else if(marker=="ENDCREATURES"&&start>=0){end=i;break;}
            }
            if(start<0||end<0)
            {
                int insert=lines.Count;for(int i=0;i<lines.Count;i++){string m=lines[i].Trim().Replace(" ","").ToUpperInvariant();if(m=="ENDROOMS"){insert=i+1;break;}}
                lines.Insert(insert,"CREATURES");lines.Insert(insert+1,"END CREATURES");start=insert;end=insert+1;
            }

            // LINEAGE edits use source line/stage identity from the loaded world file. Apply them
            // first (descending source lines) so later simple-spawner edits cannot shift their indices.
            WorldApplyLineageEdits(lines,ref start,ref end);
            WorldApplyCreatureRemovals(lines,ref start,ref end);

            foreach(var group in worldPendingCreatureAdds.Where(s=>s.Amount>0&&!s.Lineage).GroupBy(s=>new { Prefix=s.SourcePrefix??string.Empty, RoomKey=(s.Room??string.Empty).ToUpperInvariant() }))
            {
                var first=group.First();string roomName=first.Room;string sourcePrefix=group.Key.Prefix;
                string payload=string.Join(", ",group.OrderBy(s=>s.DenNode).ThenBy(s=>s.Type,StringComparer.OrdinalIgnoreCase)
                    .Select(s=>WorldBuildSimpleSpawnEntry(s.DenNode,WorldRawCreatureType(s),s.Amount,s.SpawnData)));
                int lineIndex=-1;
                for(int i=start+1;i<end;i++)
                {
                    string code=lines[i];int ci=code.IndexOf("//",StringComparison.Ordinal);if(ci>=0)code=code[..ci];code=code.Trim();string stripped=code;string prefix=WorldTakePreprocessorPrefix(ref stripped,out _);
                    if(stripped.StartsWith("LINEAGE",StringComparison.OrdinalIgnoreCase)||!prefix.Equals(sourcePrefix,StringComparison.Ordinal))continue;
                    int colon=stripped.IndexOf(':');if(colon<=0)continue;if(stripped[..colon].Trim().Equals(roomName,StringComparison.OrdinalIgnoreCase)){lineIndex=i;break;}
                }
                if(lineIndex>=0)
                {
                    string raw=lines[lineIndex];int ci=raw.IndexOf("//",StringComparison.Ordinal);string comment=ci>=0?raw[ci..]:string.Empty;string code=ci>=0?raw[..ci]:raw;
                    code=code.TrimEnd();string sep=code.TrimEnd().EndsWith(":",StringComparison.Ordinal)?" ":", ";lines[lineIndex]=code+sep+payload+(comment.Length>0?" "+comment:string.Empty);
                }
                else{lines.Insert(end,sourcePrefix+$"{roomName} : {payload}");end++;}
            }

            // New lineages are grouped in-memory so every Stage belongs to one canonical LINEAGE row.
            foreach(var lineageGroup in worldPendingCreatureAdds.Where(s=>s.Amount>0&&s.Lineage&&!s.PendingLineageStage&&s.SourceLineIndex<0&&s.LineageGroupId>0)
                .GroupBy(s=>s.LineageGroupId))
            {
                var stages=lineageGroup.OrderBy(s=>s.LineageStageIndex).ToList();
                if(stages.Count==0||!stages.Any(s=>!WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase)))continue;
                stages[^1].LineageChance=0f;
                string payload=string.Join(", ",stages.Select(s=>WorldBuildLineageStage(WorldRawCreatureType(s),s.LineageChance,s.SpawnData)));
                WorldCreatureSpawn first=stages[0];string prefix=first.SourcePrefix??string.Empty;
                lines.Insert(end,prefix+$"LINEAGE : {first.Room} : {first.DenNode.ToString(CultureInfo.InvariantCulture)} : {payload}");
                end++;
            }
            // Compatibility fallback for any old pending one-stage object that predates grouped lineage editing.
            foreach(WorldCreatureSpawn lineageAdd in worldPendingCreatureAdds.Where(s=>s.Amount>0&&s.Lineage&&!s.PendingLineageStage&&s.SourceLineIndex<0&&s.LineageGroupId<=0))
            {
                string stage=WorldBuildLineageStage(WorldRawCreatureType(lineageAdd),0f,lineageAdd.SpawnData);
                string prefix=lineageAdd.SourcePrefix??string.Empty;
                lines.Insert(end,prefix+$"LINEAGE : {lineageAdd.Room} : {lineageAdd.DenNode.ToString(CultureInfo.InvariantCulture)} : {stage}");
                end++;
            }
            File.WriteAllLines(creatureFile,lines);if(currentProject!=null)ProjectSyncExistingRegionWorldPatch(currentProject,creatureFile);
            WorldLoadCreatureSpawns();
            int persistenceMiss=expectedSimpleAdds.Sum(x=>Math.Max(0,x.Expected-WorldCreatureEffectiveSimpleQuantity(x.Spawn)));
            WorldRestoreMissingSavedCreatureAdds(expectedSimpleAdds);
            worldStatus=persistenceMiss>0
                ?$"Creature file saved, but {persistenceMiss} add(s) did not round-trip; kept pending instead of deleting them."
                :$"Saved creature edits to {Path.GetFileName(creatureFile)}: +{added}, -{removed}, lineage {lineageEdits}.";
            WorldUndoRefreshBaselineAfterSave();
        }
        catch(Exception ex){worldStatus="Creature save failed: "+ex.Message;Log("WORLD creature save failed: "+ex);}
    }

    private static void WorldSetEditMode(WorldEditMode mode)
    {
        if(mode==worldEditMode)return;
        WorldStoreActiveViewportProfile();
        if(worldEditMode==WorldEditMode.Layout&&mode!=WorldEditMode.Layout)WorldReleaseSelectedRenderedHd();
        if(worldEditMode==WorldEditMode.Map&&mode!=WorldEditMode.Map)WorldSmartMapFlushLearningCache(true);
        // Room Rendered cards and the Rendered Map are mutually exclusive working sets. Do not keep
        // the previous surface resident just because its UI is hidden.
        if(mode==WorldEditMode.Map)WorldReleaseRuntimeRenderedResidentWorkingSet();
        else if(worldEditMode==WorldEditMode.Map)WorldMapReleaseHiddenRenderedMemory();
        worldEditMode=mode;worldDraggingRoom=false;worldDraggingRoomIndex=-1;WorldCancelConnectionEdit();WorldCancelConditionalTargetPick("");
        WorldRestoreActiveViewportProfile();
        if(mode==WorldEditMode.Creatures)WorldPrepareCreatureIcons();
        else
        {
            worldOffscreenCreatureNodeSelected=false;worldDenMenuOpenPending=false;
            if(mode==WorldEditMode.Map)
            {
                WorldMapEnsureInitialized();
                // Map owns a separate viewport and always enters fitted to the complete HUD map.
                worldFitPending=true;
            }
        }
    }


    private static Vector4 WorldCreatureBaseColor(string type) => type switch
    {
        // Mirrors CreatureSymbol.ColorOfCreature + MoreSlugcatsCreatures.ColorOfCreature + WatcherCreatures.ColorOfCreature.
        // Values are copied from the Assembly so World Editor buttons/overlays match the game's creature symbols.
        "Slugcat" or "SlugNPC" => new Vector4(1f,1f,1f,1f),
        "HunterDaddy" => new Vector4(0.84f,0.44f,0.44f,1f),
        "GreenLizard" => new Vector4(0.4627451f,0.8117647f,0.3372549f,1f),
        "PinkLizard" => new Vector4(0.9372549f,0.4666667f,0.7294118f,1f),
        "BlueLizard" => new Vector4(0.1058824f,0.63529414f,0.8784314f,1f),
        "WhiteLizard" => new Vector4(0.96f,0.96f,0.96f,1f),
        "RedLizard" => new Vector4(0.9019608f,0.05490196f,0.05490196f,1f),
        "BlackLizard" => new Vector4(0.36862746f,0.36862746f,0.43529412f,1f),
        "YellowLizard" => new Vector4(1f,0.6f,0f,1f),
        "CyanLizard" => new Vector4(0f,0.9098039f,0.9019608f,1f),
        "Salamander" => new Vector4(0.93333334f,0.78039217f,0.89411765f,1f),
        "ZoopLizard" => new Vector4(0.95f,0.73f,0.73f,1f),
        "SpitLizard" => new Vector4(0.86f,0.57f,0.25f,1f),
        "EelLizard" => new Vector4(0.02f,0.78039217f,0.2f,1f),
        "TrainLizard" => new Vector4(0.3f,0f,1f,1f),
        "BlizzardLizard" => new Vector4(0.76f,0.89f,1.00f,1f),
        "BasiliskLizard" => new Vector4(0.67f,0.90f,0.42f,1f),
        "IndigoLizard" => new Vector4(0.37f,0.33f,0.89f,1f),
        "PeachLizard" => new Vector4(1.00f,0.74f,0.58f,1f),
        "Fly" => new Vector4(0.72f,0.72f,0.72f,1f),
        "Leech" => new Vector4(0.68235296f,0.15686275f,0.11764706f,1f),
        "SeaLeech" => new Vector4(0.05f,0.3f,0.7f,1f),
        "JungleLeech" => new Vector4(0.1f,0.7f,0.1f,1f),
        "Snail" => new Vector4(0.72f,0.72f,0.72f,1f),
        "Vulture" or "KingVulture" => new Vector4(0.83137256f,0.7921569f,0.43529412f,1f),
        "MirosVulture" => new Vector4(0.9019608f,0.05490196f,0.05490196f,1f),
        "GarbageWorm" => new Vector4(0.72f,0.72f,0.72f,1f),
        "LanternMouse" => new Vector4(0.72f,0.72f,0.72f,1f),
        "CicadaA" => new Vector4(1f,1f,1f,1f),
        "CicadaB" => new Vector4(0.36862746f,0.36862746f,0.43529412f,1f),
        "Spider" => new Vector4(0.72f,0.72f,0.72f,1f),
        "BigSpider" => new Vector4(0.72f,0.72f,0.72f,1f),
        "MotherSpider" => new Vector4(0.1f,0.7f,0.1f,1f),
        "SpitterSpider" => new Vector4(0.68235296f,0.15686275f,0.11764706f,1f),
        "JetFish" => new Vector4(0.72f,0.72f,0.72f,1f),
        "BigEel" => new Vector4(0.72f,0.72f,0.72f,1f),
        "Deer" => new Vector4(0.72f,0.72f,0.72f,1f),
        "TubeWorm" => new Vector4(0.05f,0.3f,0.7f,1f),
        "DaddyLongLegs" => new Vector4(0f,0f,1f,1f),
        "BrotherLongLegs" => new Vector4(0.45490196f,0.5254902f,0.30588236f,1f),
        "TerrorLongLegs" => new Vector4(0.3f,0f,1f,1f),
        "TentaclePlant" => new Vector4(0.72f,0.72f,0.72f,1f),
        "PoleMimic" => new Vector4(0.72f,0.72f,0.72f,1f),
        "MirosBird" => new Vector4(0.72f,0.72f,0.72f,1f),
        "TempleGuard" => new Vector4(0.72f,0.72f,0.72f,1f),
        "Centipede" or "SmallCentipede" => new Vector4(1f,0.6f,0f,1f),
        "RedCentipede" => new Vector4(0.9019608f,0.05490196f,0.05490196f,1f),
        "Centiwing" => new Vector4(0.05490196f,0.69803923f,0.23529412f,1f),
        "AquaCenti" => new Vector4(0f,0f,1f,1f),
        "Scavenger" => new Vector4(0.72f,0.72f,0.72f,1f),
        "ScavengerElite" => new Vector4(0.72f,0.72f,0.72f,1f),
        "ScavengerKing" => new Vector4(0.72f,0.72f,0.72f,1f),
        "ScavengerTemplar" or "ScavengerDisciple" => new Vector4(1f,0.8f,0.3f,1f),
        "Overseer" => new Vector4(0f,0.9098039f,0.9019608f,1f),
        "VultureGrub" => new Vector4(0.83137256f,0.7921569f,0.43529412f,1f),
        "EggBug" => new Vector4(0f,1f,0.47058824f,1f),
        "SmallNeedleWorm" or "BigNeedleWorm" => new Vector4(1f,0.59607846f,0.59607846f,1f),
        "DropBug" => new Vector4(0.72f,0.72f,0.72f,1f),
        "Hazer" => new Vector4(0.21176471f,0.7921569f,0.3882353f,1f),
        "Inspector" => new Vector4(0.44705883f,0.9019608f,0.76862746f,1f),
        "Yeek" => new Vector4(0.9f,0.9f,0.9f,1f),
        "BigJelly" => new Vector4(1f,0.85f,0.7f,1f),
        "FireBug" => new Vector4(1f,0.47058824f,0.47058824f,1f),
        "DrillCrab" => new Vector4(0.72f,0.72f,0.72f,1f),
        "TowerCrab" => new Vector4(0.32f,0.22f,0.18f,1f),
        "Barnacle" => new Vector4(0.72f,0.72f,0.72f,1f),
        "SandGrub" => new Vector4(0.72f,0.72f,0.72f,1f),
        "BigSandGrub" => new Vector4(0.72f,0.72f,0.72f,1f),
        "BigMoth" => new Vector4(1f,1f,1f,1f),
        "SmallMoth" => new Vector4(0.72f,0.72f,0.72f,1f),
        "BoxWorm" => new Vector4(0f,0.9098039f,0.9019608f,1f),
        "FireSprite" => new Vector4(0f,0.9098039f,0.9019608f,1f),
        "Rattler" => new Vector4(0.3f,0f,1f,1f),
        "SkyWhale" => new Vector4(1f,1f,1f,1f),
        "Loach" => new Vector4(0.72f,0.72f,0.72f,1f),
        "RotLoach" => new Vector4(0.3f,0f,1f,1f),
        "Rat" => new Vector4(0.6784314f,0.26666668f,0.21176471f,1f),
        "Frog" => new Vector4(0.6784314f,0.26666668f,0.21176471f,1f),
        "Tardigrade" => new Vector4(0f,0.9098039f,0.9019608f,1f),
        "GrappleSnake" => new Vector4(0.72f,0.72f,0.72f,1f),
        "Millipede" => new Vector4(1f,1f,0f,1f),
        "Angler" => new Vector4(0.72f,0.72f,0.72f,1f),
        "MothGrub" => new Vector4(1f,0.7f,0.55f,1f),
        _ => new Vector4(0.72f,0.72f,0.72f,1f)
    };

    private static uint WorldMulColor(uint packed, Vector4 mul)
    {
        float a=((packed>>24)&0xFF)/255f;
        float b=((packed>>16)&0xFF)/255f;
        float g=((packed>>8)&0xFF)/255f;
        float r=(packed&0xFF)/255f;
        var c=new Vector4(r*mul.X,g*mul.Y,b*mul.Z,a*mul.W);
        return ImGui.ColorConvertFloat4ToU32(c);
    }

    private static bool WorldCreatureImageButton(string id,string type,Vector2 size,bool selected,string tooltip)
    {
        if(selected){ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(.35f,.38f,.58f,1));ImGui.PushStyleColor(ImGuiCol.ButtonHovered,new Vector4(.46f,.49f,.72f,1));}
        bool clicked=RexImGui.Button(id,size);
        Vector2 p0=ImGui.GetItemRectMin(),p1=ImGui.GetItemRectMax();
        if(WorldTryCreatureIcon(type,out IntPtr binding,out var e))
        {
            float pad=Math.Clamp(MathF.Min(size.X,size.Y)*.11f,2f,5f);
            float iw=Math.Max(1f,e.RectW),ih=Math.Max(1f,e.RectH),fit=MathF.Min(Math.Max(1f,size.X-pad*2f)/iw,Math.Max(1f,size.Y-pad*2f)/ih);
            Vector2 drawSize=new(iw*fit,ih*fit),center=(p0+p1)*.5f,a=center-drawSize*.5f,b=center+drawSize*.5f;
            uint tint=ImGui.ColorConvertFloat4ToU32(WorldCreatureBaseColor(type));
            ImGui.GetWindowDrawList().AddImage(binding,a,b,new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V0),tint);
        }
        else ImGui.GetWindowDrawList().AddText(p0+new Vector2(5,4),0xFFB9BEC8u,"?");
        if(selected)ImGui.PopStyleColor(2);
        if(ImGui.IsItemHovered()){RexImGui.BeginTooltip();ImGui.TextUnformatted(tooltip);ImGui.EndTooltip();}
        return clicked;
    }

    private static IEnumerable<string> WorldCreaturePaletteTypes()
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string type in WorldCreatureTypes)if(!string.IsNullOrWhiteSpace(type)&&seen.Add(type))yield return type;
        // Modded ExtEnum creature types already present in the loaded world stay editable even
        // when REX has no built-in icon/catalog entry for them.
        foreach(string type in worldExistingCreatureSpawns.Concat(worldPendingCreatureAdds).Select(s=>s?.Type??string.Empty))
            if(type.Length>0&&!type.Equals("NONE",StringComparison.OrdinalIgnoreCase)&&seen.Add(type))yield return type;
        foreach(string type in worldManualCreatureTypes)
            if(!string.IsNullOrWhiteSpace(type)&&seen.Add(type))yield return type;
    }

    private static bool WorldRoomIsSwarmRoom(WorldRoom room)
    {
        if(room==null||string.IsNullOrWhiteSpace(room.Flags))return false;
        // SWARMROOM is a room tag in the ROOMS section of world_XX.txt. It is not a Fly
        // creature spawn entry: the tag enables Batfly hives in that room. Match the tag
        // exactly so unrelated flags containing the word "swarm" cannot produce a false positive.
        return room.Flags.Split(':',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Any(tag=>tag.Equals("SWARMROOM",StringComparison.OrdinalIgnoreCase));
    }

    private static void DrawWorldCreaturePaletteContent()
    {
        WorldPrepareCreatureIcons();
        ImGui.TextUnformatted("CREATURES");ImGui.SameLine();ImGui.TextDisabled(WorldCreatureDisplayName(worldSelectedCreatureType));
        RexImGui.Separator();
        ImGui.SetNextItemWidth(-1);RexImGui.InputTextWithHint("##world_creature_search","Search creatures",ref worldCreatureSearch,128);
        float button=38f,gap=4f;float width=Math.Max(80f,ImGui.GetContentRegionAvail().X);int cols=Math.Max(1,(int)((width+gap)/(button+gap)));int col=0;
        foreach(string type in WorldCreaturePaletteTypes())
        {
            if(!string.IsNullOrWhiteSpace(worldCreatureSearch)&&type.IndexOf(worldCreatureSearch,StringComparison.OrdinalIgnoreCase)<0&&WorldCreatureDisplayName(type).IndexOf(worldCreatureSearch,StringComparison.OrdinalIgnoreCase)<0)continue;
            bool sel=type.Equals(worldSelectedCreatureType,StringComparison.OrdinalIgnoreCase);
            if(WorldCreatureImageButton("##world_creature_"+type,type,new Vector2(button,button),sel,WorldCreatureDisplayName(type)))worldSelectedCreatureType=type;
            col++;if(col<cols)ImGui.SameLine();else col=0;
        }
        if(col!=0)ImGui.NewLine();
        if(RexImGui.Button("+ Custom creature type...",new Vector2(-1f,24f)))
        {
            worldCustomCreatureBuffer=string.Empty;worldCustomCreatureError=string.Empty;
            ImGui.OpenPopup("Custom creature type##world_custom_creature");
        }
        if(RexImGui.BeginPopup("Custom creature type##world_custom_creature"))
        {
            ImGui.TextDisabled("Exact CreatureTemplate.Type / mod ExtEnum");
            ImGui.SetNextItemWidth(250f);RexImGui.InputText("##world_custom_creature_name",ref worldCustomCreatureBuffer,128);
            if(RexImGui.Button("Use creature##world_custom_creature_use",new Vector2(250f,24f)))
            {
                string raw=(worldCustomCreatureBuffer??string.Empty).Trim();
                if(raw.Length==0)worldCustomCreatureError="Creature type cannot be empty.";
                else
                {
                    string type=WorldCanonicalCreatureType(raw);if(string.IsNullOrWhiteSpace(type))type=raw;
                    if(!worldManualCreatureTypes.Any(x=>x.Equals(type,StringComparison.OrdinalIgnoreCase)))worldManualCreatureTypes.Add(type);
                    worldSelectedCreatureType=type;worldCustomCreatureError=string.Empty;ImGui.CloseCurrentPopup();
                }
            }
            if(!string.IsNullOrWhiteSpace(worldCustomCreatureError))ImGui.TextDisabled(worldCustomCreatureError);
            ImGui.EndPopup();
        }
        ImGui.Spacing();RexImGui.Separator();

        // OFFSCREEN is Rain World's virtual OffScreenDen_<region>. The canvas draws the same node at
        // its authored DevTools devPos; this panel remains a fast path to the exact same inspector.
        ImGui.TextDisabled("OFFSCREEN DEN");
        var offscreenSpawns=WorldSpawnsAt(WorldOffscreenRoom,WorldOffscreenDenNode,true).ToList();
        int offscreenCount=offscreenSpawns.Where(s=>!s.Lineage).Sum(s=>Math.Max(1,s.Amount))+
            offscreenSpawns.Count(s=>s.Lineage&&!WorldRawCreatureType(s).Equals("NONE",StringComparison.OrdinalIgnoreCase));
        bool selectedCanOffscreen=!string.IsNullOrWhiteSpace(worldSelectedCreatureType)&&WorldCreatureCanUseOffscreen(worldSelectedCreatureType);
        if(!selectedCanOffscreen)ImGui.BeginDisabled();
        if(RexImGui.Button("Add selected to OFFSCREEN",new Vector2(-1f,26f)))WorldAddCreatureOffscreen();
        if(!selectedCanOffscreen)ImGui.EndDisabled();
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))RexImGui.SetTooltip(selectedCanOffscreen
            ?"Adds the selected creature to OFFSCREEN."
            :WorldCreatureOffscreenBlockedReason(worldSelectedCreatureType));
        if(RexImGui.Button($"Edit OFFSCREEN creatures ({offscreenCount})##world_offscreen_edit",new Vector2(-1f,26f)))
            WorldOpenDenCreatureMenu(WorldOffscreenRoom,WorldOffscreenDenNode);
        if(offscreenSpawns.Count>0)
        {
            var offscreenGroups=WorldCreatureOverlayGroups(offscreenSpawns);
            foreach(var group in offscreenGroups.Take(8))
            {
                string amount=group.Amount>1?$" x{group.Amount}":string.Empty;
                string lineage=group.Primary.Lineage?$" | chance {WorldEffectiveLineageChance(group.Primary)*100f:0.#}%":string.Empty;
                ImGui.TextDisabled($"- {WorldCreatureDisplayName(group.Primary.Type)}{amount}{lineage}");
            }
            if(offscreenGroups.Count>8)ImGui.TextDisabled("  ...");
        }
        RexImGui.Separator();
        if(worldSelectedCreatureType.Equals("GarbageWorm",StringComparison.OrdinalIgnoreCase))ImGui.TextDisabled("Placement: Garbage Holes.");else ImGui.TextDisabled("Placement: Creature Dens.");
        ImGui.TextDisabled("LMB highlighted physical den: add one.");ImGui.TextDisabled("RMB physical den/hole: open den creature menu.");
        ImGui.TextDisabled("OFFSCREEN node: click it on the canvas to edit its creatures.");
        ImGui.TextDisabled("Creature properties: home/offscreen, quantity, tags, timeline and LINEAGE.");
    }

    private static void DrawWorldRightPanel(float width)
    {
        RexImGui.BeginChild("##world_right_panel",new Vector2(width,0),true);
        ImGui.TextDisabled("EDIT MODE");RexImGui.Separator();
        string[] modes={"Layout","Map","Creatures"};int mode=(int)worldEditMode;
        if(RexImGui.BeginCombo("##world_edit_mode",modes[Math.Clamp(mode,0,modes.Length-1)]))
        {
            for(int i=0;i<modes.Length;i++)
            {
                bool selected=i==mode;if(RexImGui.Selectable(modes[i],selected)){WorldSetEditMode((WorldEditMode)i);mode=i;}if(selected)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        RexImGui.Separator();
        if(worldEditMode==WorldEditMode.Creatures)DrawWorldCreaturePaletteContent();
        else if(worldEditMode==WorldEditMode.Map)WorldMapDrawRightPanelContent();
        else DrawWorldInspectorContent();
        ImGui.EndChild();
    }

    private static void WorldDrawCreatureIcon(ImDrawListPtr dl,string type,Vector2 center,float size,uint tint=0xFFFFFFFFu)
    {
        if(!float.IsFinite(center.X)||!float.IsFinite(center.Y)||!float.IsFinite(size)||size<=0f)return;
        if(!WorldTryCreatureIcon(type,out IntPtr binding,out var e)||binding==IntPtr.Zero||e==null)return;
        float iw=Math.Max(1f,e.RectW),ih=Math.Max(1f,e.RectH);
        if(!float.IsFinite(iw)||!float.IsFinite(ih)||iw<=0f||ih<=0f)return;
        float fit=size/Math.Max(iw,ih);if(!float.IsFinite(fit)||fit<=0f)return;
        Vector2 h=new(iw*fit*.5f,ih*fit*.5f);
        // Creature symbols are deliberately clipped to their requested screen-space box. Besides
        // matching the compact World Editor overlay, this prevents malformed/late atlas metadata
        // from ever producing a giant ImDrawList quad that corrupts the rest of the canvas.
        float clip=Math.Max(2f,size*.72f);Vector2 clipHalf=new(clip,clip);
        uint finalTint=WorldMulColor(tint,WorldCreatureBaseColor(type));
        dl.PushClipRect(center-clipHalf,center+clipHalf,true);
        dl.AddImage(binding,center-h,center+h,new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V0),finalTint);
        dl.PopClipRect();
    }

    private static List<(WorldCreatureSpawn Primary,int Amount,List<WorldCreatureSpawn> Members)> WorldCreatureOverlayGroups(IEnumerable<WorldCreatureSpawn> source)
    {
        var groups=new List<(WorldCreatureSpawn Primary,int Amount,List<WorldCreatureSpawn> Members)>();
        var lookup=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(WorldCreatureSpawn spawn in source??Enumerable.Empty<WorldCreatureSpawn>())
        {
            if(spawn==null)continue;
            // Keep lineage and ordinary spawners visually distinct. For LINEAGE, progression
            // percentage is part of the visual identity too; collapsing two different chances into
            // one badge would make the percentage label lie.
            string chanceKey=spawn.Lineage?WorldEffectiveLineageChance(spawn).ToString("0.######",CultureInfo.InvariantCulture):string.Empty;
            string key=(spawn.Type??string.Empty)+"\u001f"+(spawn.Lineage?"L":"S")+"\u001f"+chanceKey;
            if(!lookup.TryGetValue(key,out int index))
            {
                lookup[key]=groups.Count;
                groups.Add((spawn,Math.Max(1,spawn.Amount),new List<WorldCreatureSpawn>{spawn}));
            }
            else
            {
                var g=groups[index];
                g.Amount+=Math.Max(1,spawn.Amount);g.Members.Add(spawn);groups[index]=g;
            }
        }
        return groups;
    }

    private static bool WorldCreatureTimelineBadgesVisible()
        => string.IsNullOrWhiteSpace(worldSelectedTimeline)||worldSelectedTimeline.Equals("NULL",StringComparison.OrdinalIgnoreCase);

    private static List<(string Timeline,bool Excluded)> WorldCreatureTimelineBadges(IEnumerable<WorldCreatureSpawn> members)
    {
        var result=new List<(string Timeline,bool Excluded)>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(!WorldCreatureTimelineBadgesVisible())return result;
        foreach(WorldCreatureSpawn spawn in members??Enumerable.Empty<WorldCreatureSpawn>())
        {
            string clause=WorldTimelineClauseFromPrefix(WorldEffectiveSourcePrefix(spawn));if(clause.Length==0)continue;
            bool excluded=clause.StartsWith("X-",StringComparison.Ordinal);string body=excluded?clause[2..]:clause;
            foreach(string raw in body.Split(','))
            {
                string timeline=WorldNormalizeTimelineToken(raw);if(timeline.Length==0)continue;
                if(int.TryParse(timeline,NumberStyles.Integer,CultureInfo.InvariantCulture,out int legacyPlayer))
                {
                    string legacy=WorldLegacyTimelineFromPlayerNumber(legacyPlayer);if(legacy.Length>0)timeline=legacy;
                }
                string key=(excluded?"X|":"I|")+timeline;if(!seen.Add(key))continue;
                result.Add((timeline,excluded));
            }
        }
        return result;
    }

    private static void WorldDrawOffscreenCreatureNode(ImDrawListPtr dl,Vector2 canvasMin)
    {
        if(worldEditMode!=WorldEditMode.Creatures)return;
        Vector2 anchor=canvasMin+worldPan+worldOffscreenCreatureNodeEditorPos*worldZoom;
        // MapPage.RoomPanel is 100x10 world/dev units. Keep that authored anchor/extent, but give the
        // ImGui hit target a minimum screen size so the zero-size virtual room remains usable zoomed out.
        Vector2 exactSize=new(100f*worldZoom,10f*worldZoom);
        Vector2 drawSize=new(Math.Max(82f,exactSize.X),Math.Max(24f,exactSize.Y));
        Vector2 min=anchor,max=anchor+drawSize;
        bool selectedCanOffscreen=!string.IsNullOrWhiteSpace(worldSelectedCreatureType)&&WorldCreatureCanUseOffscreen(worldSelectedCreatureType);
        uint fill=worldOffscreenCreatureNodeSelected?0xC0485262u:0xA0333944u;
        uint edge=worldOffscreenCreatureNodeSelected?0xFFE6D98Au:(selectedCanOffscreen?0xFF87F0A0u:0xFF7D8490u);
        dl.AddRectFilled(min,max,fill,4f);dl.AddRect(min,max,edge,4f,0,worldOffscreenCreatureNodeSelected?2.4f:1.5f);
        // Exact DevTools RoomPanel anchor marker. This point is not an invented creature position.
        dl.AddCircleFilled(anchor,4.5f,0xFFE6D98Au);dl.AddCircle(anchor,7f,0xFFE6D98Au,0,1.4f);
        string label=string.IsNullOrWhiteSpace(worldRegion)?"OffScreenDen":"OffScreenDen_"+worldRegion;
        float fs=Math.Clamp(ImGui.GetFontSize()*.78f,9f,12f);
        dl.AddText(ImGui.GetFont(),fs,min+new Vector2(9f,4f),0xFFF1F3F7u,label);

        var spawns=WorldSpawnsAt(WorldOffscreenRoom,WorldOffscreenDenNode,true).ToList();
        var groups=WorldCreatureOverlayGroups(spawns);
        if(groups.Count>0)
        {
            float icon=18f;float gap=20f;int shown=Math.Min(5,groups.Count);
            Vector2 iconBase=new(min.X+10f,min.Y-11f);
            for(int i=0;i<shown;i++)
            {
                var g=groups[i];Vector2 pos=iconBase+new Vector2(i*gap,0f);
                if(!g.Primary.Type.Equals("NONE",StringComparison.OrdinalIgnoreCase))WorldDrawCreatureIcon(dl,g.Primary.Type,pos,icon,g.Primary.Lineage?0xFFD6B7FFu:0xFFFFFFFFu);
            }
            if(groups.Count>shown)dl.AddText(new Vector2(iconBase.X+shown*gap-3f,iconBase.Y-6f),0xFFFFFFFFu,$"+{groups.Count-shown}");
        }
        int count=spawns.Where(x=>!x.Lineage).Sum(x=>Math.Max(1,x.Amount))+spawns.Count(x=>x.Lineage&&!WorldRawCreatureType(x).Equals("NONE",StringComparison.OrdinalIgnoreCase));
        string countText=count.ToString(CultureInfo.InvariantCulture);Vector2 countSz=ImGui.CalcTextSize(countText);
        Vector2 badge=max-new Vector2(8f,8f);dl.AddCircleFilled(badge,9f,0xE02A303Au);dl.AddText(badge-countSz*.5f,0xFFFFFFFFu,countText);

        ImGui.SetCursorScreenPos(min);ImGui.InvisibleButton("##world_offscreen_den_node",drawSize);
        if(ImGui.IsItemHovered())
        {
            RexImGui.BeginTooltip();
            ImGui.TextUnformatted(label+" | Den node 0");
            if(groups.Count==0)ImGui.TextDisabled("No configured OFFSCREEN creature spawns.");
            foreach(var g in groups.Take(8))
            {
                string amount=g.Amount>1?$" x{g.Amount}":string.Empty;
                ImGui.TextUnformatted(WorldCreatureDisplayName(g.Primary.Type)+amount+(g.Primary.Lineage?" | LINEAGE":string.Empty));
            }
            // Keep this tooltip about the node contents only. Placement validation still runs when
            // the user actually adds a creature, but the old hibernateOffScreen/devPos diagnostics
            // were implementation/debug text and made the map tooltip noisy.
            ImGui.EndTooltip();
        }
        if(ImGui.IsItemClicked(ImGuiMouseButton.Left)||ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            worldOffscreenCreatureNodeSelected=true;
            WorldOpenDenCreatureMenu(WorldOffscreenRoom,WorldOffscreenDenNode);
        }
    }

    private static void WorldDrawCreatureDenOverlay(int roomIndex,WorldRoom room,ImDrawListPtr dl,Vector2 canvasMin)
    {
        if(worldEditMode!=WorldEditMode.Creatures||room==null)return;
        if(!worldCreatureDenSpots.TryGetValue(room.Name,out var spots)||spots.Count==0)return;
        bool wantGarbage=worldSelectedCreatureType.Equals("GarbageWorm",StringComparison.OrdinalIgnoreCase);
        Vector2 cardPos=canvasMin+worldPan+room.EditorPos*worldZoom;int serial=0;
        foreach(var spot in spots)
        {
            bool validTarget=spot.GarbageHole==wantGarbage;
            float drawY=room.GeometryRuntimeFormat?(room.GeometryHeight-1-spot.Tile.Y):spot.Tile.Y;
            Vector2 local=new((spot.Tile.X+.5f)*WorldDevTileScale,(drawY+.5f)*WorldDevTileScale);Vector2 center=cardPos+local*worldZoom;
            float r=Math.Clamp(5.5f+worldZoom*2f,5.5f,9f);
            uint fill,edge;
            if(validTarget){fill=spot.GarbageHole?0x706FC6FFu:0x7078E38Fu;edge=spot.GarbageHole?0xFFD69355u:0xFF87F0A0u;}
            else{fill=0x322E333Au;edge=0x996A707Cu;}
            dl.AddCircleFilled(center,r,fill);dl.AddCircle(center,r,edge,0,validTarget?2f:1f);

            var spawns=WorldSpawnsAt(room.Name,spot.AbstractNode).ToList();
            var overlayGroups=WorldCreatureOverlayGroups(spawns);
            if(overlayGroups.Count>0)
            {
                // Compact overview: repeated creatures share one icon and get a 2x/3x/4x count.
                // Creature symbols + their labels are intentionally 1.75x the old overlay size.
                // Timeline slugcat badges are intentionally not drawn here: they caused broken atlas
                // quads on some installs. Timeline details remain available in the den tooltip/RMB.
                const float overlayScale=1.75f;
                float oldIcon=Math.Clamp(9f+worldZoom*3f,9f,13f);
                float icon=oldIcon*overlayScale,cellH=icon+5.25f;
                float startY=center.Y-r-4f-icon*.5f;
                for(int i=0;i<overlayGroups.Count;i++)
                {
                    var group=overlayGroups[i];var spawn=group.Primary;
                    Vector2 ip=new(center.X,startY-i*cellH);
                    // Spawn order/timeline metadata must never recolor a normal creature symbol.
                    // Rain World's CreatureSymbol.ColorOfCreature is type-derived; timeline details
                    // remain available in the den inspector/tooltip instead of being encoded as tint.
                    uint tint=0xFFFFFFFFu;
                    if(!spawn.Type.Equals("NONE",StringComparison.OrdinalIgnoreCase))WorldDrawCreatureIcon(dl,spawn.Type,ip,icon,tint);
                    else
                    {
                        float noneFs=Math.Clamp(ImGui.GetFontSize()*.58f,7f,9f)*overlayScale;
                        dl.AddText(ImGui.GetFont(),noneFs,ip-new Vector2(icon*.48f,icon*.45f),0xFFFFFFFFu,"NONE");
                    }

                    if(group.Amount>1)
                    {
                        string mult=group.Amount.ToString(CultureInfo.InvariantCulture)+"x";
                        float fs=Math.Clamp(ImGui.GetFontSize()*.62f,7f,10f)*overlayScale;
                        Vector2 ts=ImGui.CalcTextSize(mult)*fs/Math.Max(1f,ImGui.GetFontSize());
                        dl.AddText(ImGui.GetFont(),fs,ip+new Vector2(-icon*.62f-ts.X,-icon*.58f),0xFFFFFFFFu,mult);
                    }

                    float rightX=ip.X+icon*.64f;
                    if(spawn.Lineage)
                    {
                        float pct=Math.Clamp(WorldEffectiveLineageChance(spawn)*100f,0f,100f);
                        string pctText=pct.ToString(pct>=10f?"0.#":"0.##",CultureInfo.InvariantCulture)+"%";
                        float fs=Math.Clamp(ImGui.GetFontSize()*.62f,7f,10f)*overlayScale;
                        dl.AddText(ImGui.GetFont(),fs,new Vector2(rightX+4f,ip.Y-fs*.5f),0xFFD6B7FFu,pctText);
                    }
                }
            }

            Vector2 hit=new(Math.Max(15f,r*2.5f),Math.Max(15f,r*2.5f));ImGui.SetCursorScreenPos(center-hit*.5f);ImGui.InvisibleButton($"##world_den_{roomIndex}_{spot.AbstractNode}_{serial++}",hit);
            if(ImGui.IsItemHovered())
            {
                RexImGui.BeginTooltip();ImGui.TextUnformatted($"{room.Name} | {(spot.GarbageHole?"Garbage Hole":"Den")} {spot.AbstractNode}");
                if(overlayGroups.Count==0)ImGui.TextDisabled("No configured creature spawns.");
                foreach(var group in overlayGroups)
                {
                    string suffix=group.Amount>1?$" {group.Amount}x":string.Empty;ImGui.TextUnformatted(WorldCreatureDisplayName(group.Primary.Type)+suffix);
                    if(group.Primary.Lineage)ImGui.TextDisabled($"  Lineage | chance {WorldEffectiveLineageChance(group.Primary)*100f:0.#}%");
                    if(WorldCreatureTimelineBadgesVisible())
                    {
                        var badges=WorldCreatureTimelineBadges(group.Members);
                        if(badges.Count>0)
                        {
                            string timelines=string.Join(", ",badges.Select(b=>(b.Excluded?"except ":string.Empty)+RexTimelineCatalog.DisplayName(b.Timeline)));
                            ImGui.TextDisabled("  Timeline: "+timelines);
                        }
                    }
                }
                if(validTarget)ImGui.TextDisabled("LMB: add selected creature");ImGui.TextDisabled("RMB: open all creatures in this den");ImGui.EndTooltip();
            }
            if(validTarget&&ImGui.IsItemClicked(ImGuiMouseButton.Left))WorldAddCreatureAtDen(room,spot);
            if(ImGui.IsItemClicked(ImGuiMouseButton.Right))WorldOpenDenCreatureMenu(room,spot);
        }
    }

}
