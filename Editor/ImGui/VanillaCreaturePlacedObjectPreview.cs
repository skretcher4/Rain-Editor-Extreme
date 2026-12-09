using System;
using System.Collections.Generic;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 source map for every entry in DevTools -> Objects -> Creatures.
// This intentionally describes the PlacedObject contract and Room.Loaded spawn semantics only.
// Unsupported entries are NOT given a fake realized-creature renderer; their TXT/Data/Representation
// remains fully editable and round-trippable until a source-faithful visual/runtime port exists.
internal static class VanillaCreaturePlacedObjectPreview
{
    internal sealed class Info
    {
        public string Type="";
        public string VanillaTarget="";
        public string Behavior="";
        public bool LiveVisualPreview;
    }

    public static readonly Dictionary<string,Info> ByType=new(StringComparer.OrdinalIgnoreCase)
    {
        ["TempleGuard"]=new(){Type="TempleGuard",VanillaTarget="CreatureTemplate.Type.TempleGuard",Behavior="Room creates an AbstractCreature TempleGuard at the placed position when placed-creature spawning is allowed.",LiveVisualPreview=true},
        ["Hazer"]=new(){Type="Hazer",VanillaTarget="CreatureTemplate.Type.Hazer",Behavior="Consumable placed creature. Room creates a Hazer AbstractCreature and preserves this PlacedObject as its origin/regeneration source.",LiveVisualPreview=true},
        ["DeadHazer"]=new(){Type="DeadHazer",VanillaTarget="CreatureTemplate.Type.Hazer (dead state)",Behavior="Uses the Hazer placed-creature path, then realizes it in the dead variant while retaining ConsumableObjectData regeneration fields.",LiveVisualPreview=true},
        ["JellyFish"]=new(){Type="JellyFish",VanillaTarget="AbstractObjectType.JellyFish",Behavior="This is a placed AbstractConsumable rather than a CreatureTemplate spawn. Its ConsumableObjectData controls regeneration.",LiveVisualPreview=true},
        ["VultureGrub"]=new(){Type="VultureGrub",VanillaTarget="CreatureTemplate.Type.VultureGrub",Behavior="Consumable placed creature. Room creates a VultureGrub AbstractCreature with this PlacedObject as its origin.",LiveVisualPreview=true},
        ["DeadVultureGrub"]=new(){Type="DeadVultureGrub",VanillaTarget="CreatureTemplate.Type.VultureGrub (dead state)",Behavior="Uses the VultureGrub placement contract but initializes the creature dead; regeneration still comes from ConsumableObjectData.",LiveVisualPreview=true},
        ["SandGrubHole"]=new(){Type="SandGrubHole",VanillaTarget="Watcher.SandGrubBurrow",Behavior="Room creates a SandGrubBurrow directly from this PlacedObject. It is a network/burrow anchor, not a standalone creature sprite."},
        ["SandGrubNetwork"]=new(){Type="SandGrubNetwork",VanillaTarget="Watcher.SandGrubNetwork",Behavior="Creates a SandGrubNetwork that discovers nearby SandGrubBurrows and uses Density, Spawn Chance and Adult Chance to populate SandGrub/BigSandGrub."},
        ["Rattler"]=new(){Type="Rattler",VanillaTarget="WatcherEnums.CreatureTemplateType.Rattler",Behavior="Room creates a placed Rattler AbstractCreature at this position when Watcher placed-creature spawning is allowed."},
        ["LocustCloud"]=new(){Type="LocustCloud",VanillaTarget="LocustSystem source",Behavior="A room containing an active LocustCloud creates the room-level LocustSystem. The resize handle supplies the authored cloud/source area."},
        ["BigJellyFish"]=new(){Type="BigJellyFish",VanillaTarget="DLCSharedEnums.CreatureTemplateType.BigJelly",Behavior="Creates BigJelly. Position becomes BigJellyState.HomePos and position + resize handle becomes DriftPos.",LiveVisualPreview=true},
        ["Stowaway"]=new(){Type="Stowaway",VanillaTarget="DLCSharedEnums.CreatureTemplateType.StowawayBug",Behavior="Creates StowawayBug. Position becomes HomePos and position + resize handle becomes the authored aimPos."},
        ["PlacedBoxWorm"]=new(){Type="PlacedBoxWorm",VanillaTarget="WatcherEnums.CreatureTemplateType.BoxWorm",Behavior="Creates one BoxWorm AbstractCreature at the placed position and assigns the PlacedObject origin/iteration."},
        ["PlacedFireSprite"]=new(){Type="PlacedFireSprite",VanillaTarget="WatcherEnums.CreatureTemplateType.FireSprite",Behavior="Creates one FireSprite AbstractCreature at the placed position and assigns the PlacedObject origin/iteration."},
        ["PlacedDrillCrab"]=new(){Type="PlacedDrillCrab",VanillaTarget="WatcherEnums.CreatureTemplateType.DrillCrab",Behavior="Creates one DrillCrab AbstractCreature at the placed position and assigns the PlacedObject origin/iteration."},
        ["PlacedRats"]=new(){Type="PlacedRats",VanillaTarget="WatcherEnums.CreatureTemplateType.Rat",Behavior="Creates 1-3 Rats around the placed position using the vanilla 20 px random radius and assigns their PlacedObject origin/iteration."},
        ["PlacedFrog"]=new(){Type="PlacedFrog",VanillaTarget="WatcherEnums.CreatureTemplateType.Frog",Behavior="Creates one Frog AbstractCreature at the placed position and assigns the PlacedObject origin/iteration."},
        ["PlacedLoach"]=new(){Type="PlacedLoach",VanillaTarget="WatcherEnums.CreatureTemplateType.Loach",Behavior="Creates one Loach AbstractCreature at the placed position and assigns the PlacedObject origin/iteration."},
        ["PlacedRotLoach"]=new(){Type="PlacedRotLoach",VanillaTarget="WatcherEnums.CreatureTemplateType.RotLoach",Behavior="Creates one RotLoach AbstractCreature at the placed position and assigns the PlacedObject origin/iteration."},
        ["PlacedBarnacles"]=new(){Type="PlacedBarnacles",VanillaTarget="WatcherEnums.CreatureTemplateType.Barnacle",Behavior="Creates 2-5 Barnacles around the placed position using the vanilla 40 px random radius and assigns their PlacedObject origin/iteration."},
        ["BigSkyWhaleSpawner"]=new(){Type="BigSkyWhaleSpawner",VanillaTarget="Watcher.BigSkyWhaleSpawner",Behavior="Room object that schedules SkyWhale path spawns using Min Delay, Max Delay and Direction. It is a spawner controller rather than a directly placed whale."},
        ["BigSkyWhaleTrigger"]=new(){Type="BigSkyWhaleTrigger",VanillaTarget="Watcher.BigSkyWhaleTrigger",Behavior="Resizable one-shot SkyWhale trigger. Its handle defines the trigger area; Direction and Wait Cycles are serialized in its custom Data."},
        ["TowerCrabSpawner"]=new(){Type="TowerCrabSpawner",VanillaTarget="Watcher.TowerCrabSpawner",Behavior="Room controller for TowerCrab spawning. Frequency, rain gating, depth layer range and movement mode are preserved exactly in its custom Data."},
    };

    public static bool TryGet(string type,out Info info)
    {
        if(ByType.TryGetValue(type??"",out var found)){info=found;return true;}
        info=new Info();return false;
    }
    public static bool IsCreaturePlacedObject(string type)=>type!=null&&ByType.ContainsKey(type);
}
