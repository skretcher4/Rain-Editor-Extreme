using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Globalization;
using System.Linq;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static class VanillaDevToolsCatalog
{
    public static readonly Dictionary<string,string[]> Effects=new(StringComparer.OrdinalIgnoreCase) {
        // Exact RoomSettingsPage.DevEffectGetCategoryFromEffectType() groups / serialized ExtEnum values.
        ["Gameplay"]=new[]{"ZeroG","BrokenZeroG","SSSwarmers","SSMusic","ElectricDeath","BorderPushBack","DayNight","RoomWrap","SKLightning","DustWave","EchoPresenceOverride"},
        ["Lighting"]=new[]{"SunBlock","SuperStructureProjector","ProjectedScanLines","SkyBloom","LightBurn","SkyAndLightBloom","Fog","Bloom","Darkness","Brightness","Contrast","Desaturation","Hue","DarkenLights","WaterLights"},
        ["WaterAndFlooding"]=new[]{"LightRain","HeavyRain","HeavyRainFlux","BulletRain","BulletRainFlux","WaterFlux","LethalWater","SilenceWater","WaterViscosity","WaterDepth","InvertedWater","DirtyWater","FastFloodDrain","FastFloodPullDown","LavaSurface","GeyserFrequency","Toxic Brine Water"},
        ["Decorations"]=new[]{"SkyDandelions","Lightning","BkgOnlyLightning","ExtraLoudThunder","GreenSparks","VoidMelt","ZeroGSpecks","CorruptionSpores","AboveCloudsView","RoofTopView","VoidSpawn","FairyParticles","Coldness","HeatWave","Dustpuffs","ModifyEffectColorA","ModifyEffectColorB","SandPuffs","PinkSky","Salt Flakes","WindDirection","SKLightningHue","Outer Rim View","Inner Outer Rim View","Ancient Urban View","Sentient Rot Spores","Advertisements","Ripple Settings"},
        ["Insects"]=new[]{"RockFlea","Flies","FireFlies","TinyDragonFly","RedSwarmer","Ant","Beetle","WaterGlowworm","Wasp","Moth"},
        ["Unsorted"]=new[]{"VoidSea","LocustSwarmConfig","FakeGate","PixelShift","Sentient Rot Infection","SurfaceSandstorm","FlowerWind","BrokenPalette"},
    };
    public static readonly Dictionary<string,string[]> Objects=new(StringComparer.OrdinalIgnoreCase) {
        ["Decoration"]=new[]{"LightSource","LightFixture","SpotLight","LightBeam","CustomDecal","Rainbow","RainbowNoFade","FairyParticleSettings","DandelionPatch","LanternOnStick","InsectGroup","BrokenShelterWaterLevel","SnowSource","LocalBlizzard","DayNightSettings","LightningMachine","SteamPipe","WallSteamer","BlinkingFlower","CellDistortion","EnergySwirl","AdjustableFan","PomegranateVine","HugeTurbine","PlateTree","FloatingDebris","GooDrips","LobeTree","RotPlateTree","BrainMold","FlameJet","WindDirection","OEsphere","AetherRainbow","WallLight","SKLightningRod","UrbanLife","UrbanLifePath","UrbanCandles","UrbanCandleHolder","KarmaFlowerPatch"},
        ["Creatures"]=new[]{"TempleGuard","Hazer","DeadHazer","JellyFish","VultureGrub","DeadVultureGrub","SandGrubHole","SandGrubNetwork","Rattler","LocustCloud","BigJellyFish","Stowaway","PlacedBoxWorm","PlacedFireSprite","PlacedDrillCrab","PlacedRats","PlacedFrog","PlacedLoach","PlacedRotLoach","PlacedBarnacles","BigSkyWhaleSpawner","BigSkyWhaleTrigger","TowerCrabSpawner"},
        ["Gameplay"]=new[]{"Filter","CompetitiveFilter","PrinceFilter","NoSpearStickZone","PlayerPushback","CentipedeAttractor","VoidSpawnEgg","ScavengerOutpost","TradeOutpost","ScavengerTreasury","ExitSymbolShelter","ExitSymbolAncientShelter","ExitSymbolHidden","NoLeviathanStrandingZone","NeuronSpawner","DeathFallFocus","Vine","HarmfulSteam","WindRect","ARKillRect","ShelterSpawnPoint","GhostSpot","EEGhostSpot","SkyWhalePathfinding","MudPit","MSArteryPush","KarmaShrine","WeaverSpot","PrinceBulb","SpinToy","BallToy","SoftToy","WeirdToy","ARZapperOmni","ARZapperVertical","ARZapperHorizontal","DaemonClaw","DaemonEye","DaemonCrown","PearlReader"},
        ["Consumable"]=new[]{"ReliableSpear","DataPearl","UniqueDataPearl","DangleFruit","WaterNut","FlareBomb","PuffBall","GraffitiBomb","KarmaFlower","Mushroom","SlimeMold","CosmeticSlimeMold","CosmeticSlimeMold2","FlyLure","FirecrackerPlant","SporePlant","NeedleEgg","BubbleGrass","HangingPearls","Lantern","VultureMask","SeedCob","DeadSeedCob","Pomegranate","MultiplayerItem","DandelionPeach","RotFlyPaper","GooieDuck","LillyPuck","GlowWeed","RottenDangleFruit","RottenSeedCob"},
        ["CoralBrain"]=new[]{"CoralStem","CoralStemWithNeurons","CoralNeuron","CoralCircuit","WallMycelia","ProjectedStars","SuperStructureFuses","DeepProcessing","GravityDisruptor","ZapCoil","SSLightRod","Corruption","CorruptionTube","CorruptionDarkness","StuckDaddy","PassiveCorruption"},
        ["Ripple"]=new[]{"WarpPoint","DynamicWarpTarget","CosmeticRipple","RippleLevelFilter","RippleEggFilter","WarpFilter","RippleSpawnEgg","RippleTree","RippleStalk","RippleEggDestination","NoRippleSproutZone","SpinningTopSpot","HideVoidSpawn","SpawnMigrationStream"},
        ["Tutorial"]=new[]{"SuperJumpInstruction","ProjectedImagePosition","ScavTradeInstruction","ReliableIggyDirection","DeadTokenStalk","BlueToken","GoldToken","GreenToken","WhiteToken","RedToken","DevToken"},
        ["Terrain"]=new[]{"TerrainHandle","TerrainRubble","TerrainSunOffset","BlackSpot","LocalTerrain","SuperSlope","CurvedSlope","TerrainGrassPatch"},
        ["Water"]=new[]{"FluxWaterfall","WaterCycleBottom","WaterCycleTop","FluxDrain","Geyser","WaterCurrent","NoCurrentZone","WaterCutoff","AirPocket"},
        ["Unsorted"]=new[]{"Germinator","MoonCloak","HRGuard"},
    };

    // Gameplay effect semantics audited against Rain World 1.11.8 Room.Loaded()/runtime classes.
    // These notes intentionally state activation requirements so Preview does not imply a visual
    // when vanilla would be inert in the same room/state.
    public static readonly Dictionary<string,string> GameplayEffectTooltips=new(StringComparer.OrdinalIgnoreCase)
    {
        ["ZeroG"]="Runtime: AntiGravity. Amount below 100% is remapped to 0..85% anti-gravity; 100% gives true zero gravity. No standalone visual is created by this effect.",
        ["BrokenZeroG"]="Cycles between Zerog being active and inactive",
        ["SSSwarmers"]="Visual + gameplay. Room.Loaded creates CoralNeuronSystem, then SSOracleSwarmers when Amount > 0. Count = accessible Fly AI tiles * 5% * Amount. Requires a valid room AI/accessibility map.",
        ["SSMusic"]="Audio/gameplay only. SSMusicTrigger requests the SS song only while the room is being viewed/occupied AND room gravity is exactly 0. Amount controls requested song volume.",
        ["ElectricDeath"]="Visual + lethal gameplay. Vanilla ElectricDeath is cycle-driven: at zero Intensity it draws nothing. In Preview, Rain enables the end-cycle state and Rain Intensity represents its progress. Active runtime uses the source ElectricDeath depth/noise field, 8 LightFlash sprites, near-wall SparkFlash events and green Spark emission; Amount scales Intensity.",
        ["BorderPushBack"]="Pushes the player out of the room border",
        ["DayNight"]="Visual/runtime timing. RoomCamera performs day/night palette blending. DayNightSettings optionally supplies dusk/night palettes. Night Light / EndOfCycle objects also read this effect.",
        ["RoomWrap"]="Gameplay/room topology only (MSC/DLCShared). Enables horizontal room wrapping for player/water logic and disables DeathFallGraphic. It has no standalone visual.",
        ["SKLightning"]="Visual + lethal gameplay (Watcher). Amount enables the storm; extra values are lethal and cosmetic frequency controls. Cosmetic strikes can appear anywhere onscreen; lethal strikes require a valid strike position from AI/terrain/beam checks. SKLightningRod also requires this effect.",
        ["DustWave"]="Visual + room-state effect (DLCShared). Amount selects one of DustFlowRenderer's six source directions (top/bottom/left/right/two-sided). The effect sets room.dustStorm; visible strength is DustStormProgress x RoomSettings.RainIntensity. In Preview, enable Rain and use Rain Intensity to scrub that storm progress."
    };

    public static readonly Dictionary<string,string> LightingEffectTooltips=new(StringComparer.OrdinalIgnoreCase)
    {
        ["SunBlock"]="Will block the sun so theres just shadows (dependency for some objects/Effects)",
        ["SuperStructureProjector"]="Needs sunblock Effect",
        ["ProjectedScanLines"]="Needs sunblock Effect",
        ["SkyBloom"]="RoomCamera Bloom-container SkyBloom shader. Five diagonal rings, coef .62, blur radius .0018xscreen falloffxAmount; only exact palette sky RGB (palette 0,7) contributes. Highest-priority normal bloom effect.",
        ["LightBurn"]="Doesnt do anything if the room by default doesnt has sun light",
        ["SkyAndLightBloom"]="RoomCamera Bloom-container LightAndSkyBloom shader. Six diagonal rings combine exact palette-sky bloom (coef .62) with encoded Lit/CreatureMask bloom (coef .9, threshold lerp .7->.35 by screen falloffxAmount). AboveCloudsView can zero it during vanilla day/night transition.",
        ["Fog"]="RoomCamera Foreground/Fog shader. Uses encoded LevelTex depth, palette rows 2/7, RoomCamera _waterLevel, animated NoiseTex driven by _RAIN, and the GLOBAL _GrabTexture left by LevelColor (Fog itself has no GrabPass). Important: even a dry normal room gets _waterLevel from InverseLerp(screenHeight,0,0-cameraY); only gate/shelter hard-set 0. RoomCamera only selects Fog when higher-priority SkyBloom, SkyAndLightBloom and LightBurn/Lightning are absent.",
        ["Bloom"]="Visual post-process. RoomCamera uses the Bloom fullscreen GrabPass shader when Amount > 0 and no higher-priority fullscreen effect is selected.",
        ["Darkness"]="RoomCamera sets _darkness=1-Amount in Futile/LevelColor. Source order is Darkness -> Contrast -> Desaturation -> Hue -> Brightness immediately before LevelColor returns its fragment. The preview applies that block to RAW LevelColor RGBA before alpha-compositing it over Shadows/Background, so later objects/water/UI and the pre-Level mask are not darkened.",
        ["Brightness"]="Visual color adjustment. RoomCamera adds Amount as global brightness in LevelColor.",
        ["Contrast"]="Visual color adjustment. RoomCamera sets contrast to 1 + Amount*2 in LevelColor.",
        ["Desaturation"]="Visual color adjustment. RoomCamera sets saturation to 1-Amount in LevelColor.",
        ["Hue"]="Visual color adjustment. RoomCamera rotates hue by Amount*360 degrees in LevelColor.",
        ["DarkenLights"]="Lighting modifier only. Room.Update stores Amount in darkenLightsFactor; light systems read it. It has no standalone sprite. The preview applies it to LightSource/LightBeam runtime alpha.",
        ["WaterLights"]="Container/lighting modifier only. With Amount > 0, LightSource, LightBeam and ZapCoil route their light sprites to the Water container instead of their normal light/foreground container. It creates no standalone visual by itself."
    };

    // Decoration catalog annotations derived from the Rain World 1.11.8 runtime paths.
    // Keep this intentionally sparse: most Decoration objects are standalone and should not
    // show a tooltip. Only effect dependencies/interactions that materially change behavior
    // belong here.
    public static readonly Dictionary<string,string> DecorationObjectTooltips=new(StringComparer.OrdinalIgnoreCase)
    {
        ["LightSource"]="Optional Effect: DayNight\nNight Light mode uses DayNight timing.",
        ["LightBeam"]="Optional Effect: DayNight\nNight Light mode uses DayNight timing.\nAffected by Effect: WaterLights",
        ["SpotLight"]="Needs Effect: SunBlock",
        ["DandelionPatch"]="Needs Effect: SkyDandelions",
        ["FairyParticleSettings"]="Needs Effect: FairyParticles\nCan edit Effect: FairyParticles",
        ["DayNightSettings"]="Needs Effect: DayNight\nCan edit Effect: DayNight",
        ["WindDirection"]="Overrides Effect: WindDirection\nPlaced object direction takes priority over the room effect.",
        ["PlateTree"]="Affected by Effect: Sentient Rot Infection\nAt sufficient infection, a normal PlateTree can turn into the Rot variant.",
        ["WallLight"]="Optional Effect: DayNight\nEndOfCycle mode uses DayNight timing.",
        ["SKLightningRod"]="Needs Effect: SKLightning\nAffected by Effect: SKLightningHue",
        ["KarmaFlowerPatch"]="Affected by Effect: FlowerWind",
        ["Filter"]="A filter that enable/disable the objects in range for specific campaigns",
        ["NoSpearStickZone"]="The range of this object will make spears just fall as soon as it touch the range",
        ["CentipedeAttractor"]="Centipedes will go to the range of this object (detecting a creature will make this object no longer be active)",
        ["PlayerPushback"]="Will push the player outside the range of this object",
        ["ExitSymbolShelter"]="Place this on a shortcut to force the shortcut specific symbol (shelter)",
        ["ExitSymbolAncientShelter"]="Place this on a shortcut to force the shortcut specific symbol (ancient shelter)",
        ["ExitSymbolHidden"]="Place this on a shortcut to force the shortcut to be hidden",
        ["DeathFallFocus"]="This will make a black gradient to the bottom of the camera you place it\nNeeds at least 2 or more cameras on the room",
        ["ShelterSpawnPoint"]="Place it somewhere on a shelter to set the spawn there",
        ["GhostSpot"]="Will make the echo effect as soon as the player enters the room (may happen just 1 time)",
        ["WindRect"]="Will push the player on the specified range you configure",
        ["MSArteryPush"]="Pushes the player out of the specified range\nNeeds Effect: ZeroG",
        ["SkyWhalePathfinding"]="The sky whales from the Watcher DLC will follow the specified path\nNeeds at least 2 SkyWhalePathfinding objects to preview a path",
        ["PrinceFilter"]="Enables/disables objects by the prince bloom stage, not in the stage: objects are deactivated: its on the stage: objects will appear",
        ["BigSkyWhaleTrigger"]="Place it and move the handle to set the position the whale will start going to",
        ["LocustCloud"]="Use 2 or more to set a specific path",
        ["ProjectedStars"]="Needs Effect: SunBlock",
        ["TerrainHandle"]="use 2 or more to set a terrain smoothly",
        ["SuperSlope"]="Its just hitboxes",
        ["CurvedSlope"]="Its just hitboxes",
        ["WaterCycleBottom"]="Place this on the bottom to set the lowest level of a water cycle",
        ["WaterCycleTop"]="Place this on the top to set the highest level of a water cycle",
        ["WaterCutoff"]="Needs water on the room",
        ["AirPocket"]="needs water on the room"
    };

    // Representation families copied from DevInterface.ObjectsPage.CreateObjRep(). These let the
    // editor create/drag the same gizmo topology without hard-coding every object implementation.
    public static readonly HashSet<string> ResizableObjects=new(StringComparer.OrdinalIgnoreCase)
    {
        "CoralCircuit","CoralStem","CoralStemWithNeurons","Corruption","CorruptionDarkness","StuckDaddy","WallMycelia","ProjectedStars","CentipedeAttractor","DandelionPatch","NoSpearStickZone","TradeOutpost","Filter","CompetitiveFilter","PrinceFilter","ScavengerOutpost","ScavengerTreasury","CosmeticSlimeMold","CosmeticSlimeMold2","PlayerPushback","NoLeviathanStrandingZone","NeuronSpawner","NoCurrentZone","BrainMold","LocustCloud","WarpFilter","RippleLevelFilter","RippleEggFilter","RippleEggDestination","HideVoidSpawn","RippleTree","RippleStalk","CoralNeuron","CorruptionTube","LanternOnStick","ScavTradeInstruction","DeadTokenStalk","Vine","TerrainSunOffset","PomegranateVine","WindDirection"
    };
    public static readonly HashSet<string> GridRectObjects=new(StringComparer.OrdinalIgnoreCase){"ZapCoil","SuperStructureFuses","ARKillRect"};
    public static readonly HashSet<string> QuadObjects=new(StringComparer.OrdinalIgnoreCase){"SpotLight","SuperJumpInstruction","NoRippleSproutZone","DeepProcessing","CustomDecal","LightBeam","BlackSpot","WindRect"};

    public static readonly Dictionary<string,string> DecorationEffectTooltips=new(StringComparer.OrdinalIgnoreCase)
    {
        ["CorruptionSpores"]="Needs ZeroG effect",
        ["ZeroGSpecks"]="Needs ZeroG effect"
    };

    public static readonly Dictionary<string,string> WaterEffectTooltips=new(StringComparer.OrdinalIgnoreCase)
    {
        ["LightRain"]="GlobalRain passive rain. Amount sets GlobalRain.Intensity = Amount x 0.24 when HeavyRain is inactive. RoomRain then eases toward it by 20% per 40 Hz tick and applies RoomSettings.RainIntensity as the local cap.",
        ["HeavyRain"]="GlobalRain passive heavy rain. Effective heavy amount sets Intensity = (1 + Amount x 4) x 0.24, RumbleSound = Amount x 0.2 and ScreenShake = Amount. HeavyRainFlux modulates this amount; HeavyRainFlux alone creates no heavy rain.",
        ["HeavyRainFlux"]="Modulates HeavyRain only. Exact 40 Hz cycle: 60-tick ramp up, 1200xAmount ticks fully on, 60-tick ramp down, 1200xAmount ticks off. With HeavyRain=0 this effect is inert.",
        ["BulletRain"]="Sets GlobalRain.bulletRainDensity. RoomRain owns a BulletDrip pool with target count = TileWidth x density x RoomSettings.RainIntensity, adding/removing only one BulletDrip per update. BulletRain does not raise ordinary rain intensity.",
        ["BulletRainFlux"]="Modulates BulletRain only with the same 60 / 1200xAmount / 60 / 1200xAmount cycle as HeavyRainFlux. With BulletRain=0 it is inert.",
        ["WaterFlux"]="Rain Editor Xtreme groups Rain World's eight WaterFlux RoomEffects into one panel, but save/export expands it back to WaterFluxFrequency/MinLevel/MaxLevel/MinDelay/MaxDelay/Speed/Offset/Rumble so _settings.txt remains vanilla-compatible. Max Level > 0 creates Room.WaterFluxController. Frequency is read by Rain World 1.11.8 but is not used by WaterFluxController source logic. Speed <= 0 is treated as 1.",
        ["LethalWater"]="Water.cs sets WaterIsLethal when Amount > 0. Creature.Update checks average BodyChunk Submersion: >0.1 starts lethal contact; >0.2 applies lava damage/death, bounce velocities 35/20/15/5, Smolder/ExplosionSmoke and white Spark bursts. Overseer/lava-immune creatures are exempt.",
        ["SilenceWater"]="Audio-only in Water.Update: when Amount > 0, the calm water loop volume is exactly 1 - Amount. Toxic-brine ambient flow is created at 0.9 x (1 - Amount). The preview preserves these runtime values; the preview renderer has no RoomCamera audio output.",
        ["WaterViscosity"]="Water.Update reads Amount every tick. It damps submerged BodyChunk X/Y velocity with the source 0.75/0.225 and 0.075/0.10/0.15 coefficients, and multiplies surface displacement/splash motion by powers of (1 - viscosity).",
        ["WaterDepth"]="RoomCamera writes _waterDepth = Amount whenever this effect exists. Without the effect vanilla uses 0 for water-in-front, 1/31 for ordinary behind-terrain water, or 2/31 in gates. The preview sends Amount directly to WaterSurface/DeepWater when authored.",
        ["InvertedWater"]="Presence-gated DLC effect; Amount is ignored. Room sets waterInverted=true when the entry exists, but Room.AddWater forcibly clears inversion when defaultWaterLevel > 0. PointSubmerged and water rendering then use the ceiling-side surface.",
        ["DirtyWater"]="Amount > 0 enables Rain World's global Gutter shader keyword. DeepWater then uses the exact four animated NoiseTex samples, creature mask, noisemix and garbage-mask equations instead of ordinary grab reveal.",
        ["FastFloodDrain"]="PrecycleModule/world-global effect. On first room realization only, GlobalRain.drainWorldFastDrainCounter += (int)(Amount x 4800). It does not directly move this room's normal RoomRain.flood surface.",
        ["FastFloodPullDown"]="PrecycleModule/world-global effect. Encodes Y as int(InverseLerp(.5,1,Amount)x1000) + int(InverseLerp(.49999,0,Amount)x-1000); if drainWorldFlood is active and y+1 is flooded, DrainWorldFloodInit is moved to y. It is not ordinary local flood height.",
        ["LavaSurface"]="Presence-gated; Amount is ignored. Water.InitiateSprites switches MainSurface and AirPocket surfaces from WaterSurface.shader to WaterSlush.shader, while Room.NowViewed enables the HR keyword. The HR branch is the animated red magma/noise mask with WaterSurface terrain/grab clipping.",
        ["GeyserFrequency"]="Geyser.TimeUntilEruption uses period = 2 seconds / Amount when this effect exists (fallback 0.2 when absent), phase-shifted by each GeyserData.timing. It changes eruption/steam timing, not water level.",
        ["Toxic Brine Water"]="Watcher Water effect. Amount > 0 sets WaterIsBrine, spawns four WaterColor1 surface Spark fizz particles per Water.Update, adds brine ambient flow, creates WaterSurfaceLightSpawner lights with brightness=Amount, and instantly kills/dissolves creatures submerged >0.2 with BrineDissolve splashes/drips."
    };

    public static readonly string[] SoundTypes={"Omnidirectional","Directional","Spot"};
    public static readonly string[] TriggerTypes={"Spot","SeeCreature","PreRegionBump","RegionBump"};
}

internal static class RexTimelineCatalog
{
    // Exact registered SlugcatStats.Timeline values from Rain World 1.11.8. The DevTools source
    // feeds ExtEnum<SlugcatStats.Timeline>.values.entries into SelectDecalPanel in this order.
    private static readonly string[] BuiltIns={"Spear","Artificer","Inv","Red","Gourmand","White","Yellow","Rivulet","Saint","Watcher"};
    private static readonly List<string> custom=new();
    private static bool loaded;

    public static string StoragePath
    {
        get
        {
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local,"REX","Settings","editor-custom-timelines.txt");
        }
    }

    private static void EnsureLoaded()
    {
        if(loaded)return;loaded=true;custom.Clear();
        try
        {
            if(!File.Exists(StoragePath))return;
            foreach(string raw in File.ReadAllLines(StoragePath))
            {
                string v=(raw??"").Trim();
                if(v.Length==0||v.StartsWith("#",StringComparison.Ordinal)||v.Equals("NULL",StringComparison.OrdinalIgnoreCase))continue;
                if(BuiltIns.Any(x=>x.Equals(v,StringComparison.OrdinalIgnoreCase)))continue;
                if(!custom.Any(x=>x.Equals(v,StringComparison.OrdinalIgnoreCase)))custom.Add(v);
            }
        }
        catch { }
    }

    public static string DisplayName(string raw)
    {
        if(string.IsNullOrWhiteSpace(raw)||raw.Equals("NULL",StringComparison.OrdinalIgnoreCase))return "NULL";
        if(raw.Equals("Red",StringComparison.OrdinalIgnoreCase))return "Hunter";
        if(raw.Equals("Yellow",StringComparison.OrdinalIgnoreCase))return "Monk";
        if(raw.Equals("White",StringComparison.OrdinalIgnoreCase))return "Survivor";
        if(raw.Equals("Spear",StringComparison.OrdinalIgnoreCase))return "Spearmaster";
        return raw;
    }

    public static string[] Entries(string currentRaw)
    {
        EnsureLoaded();var r=new List<string>(BuiltIns);
        // A room imported from a mod can already contain an ExtEnum timeline that was never added
        // to RVE's persistent list. Keep it selectable/current without silently persisting it.
        string cur=(currentRaw??"").Trim();
        if(cur.Length>0&&!cur.Equals("NULL",StringComparison.OrdinalIgnoreCase)&&!r.Any(x=>x.Equals(cur,StringComparison.OrdinalIgnoreCase))&&!custom.Any(x=>x.Equals(cur,StringComparison.OrdinalIgnoreCase)))r.Add(cur);
        foreach(string x in custom)if(!r.Any(y=>y.Equals(x,StringComparison.OrdinalIgnoreCase)))r.Add(x);
        return r.ToArray();
    }

    public static bool AddCustom(string raw,out string saved,out string error)
    {
        EnsureLoaded();saved=(raw??"").Trim();error="";
        string candidate=saved;
        if(candidate.Length==0){error="Enter the exact campaign/timeline name.";return false;}
        if(candidate.Equals("NULL",StringComparison.OrdinalIgnoreCase)){error="NULL is reserved for an undefined timeline.";return false;}
        if(candidate.IndexOf('~')>=0||candidate.IndexOf('\r')>=0||candidate.IndexOf('\n')>=0||candidate.IndexOfAny(Path.GetInvalidFileNameChars())>=0){error="Timeline names cannot contain '~', file-name separators, invalid file-name characters, or line breaks.";return false;}
        string builtin=BuiltIns.FirstOrDefault(x=>x.Equals(candidate,StringComparison.OrdinalIgnoreCase));
        if(builtin!=null){saved=builtin;return true;}
        string existing=custom.FirstOrDefault(x=>x.Equals(candidate,StringComparison.OrdinalIgnoreCase));
        if(existing!=null){saved=existing;return true;}
        saved=candidate;
        custom.Add(saved);
        try
        {
            string dir=Path.GetDirectoryName(StoragePath);if(!string.IsNullOrEmpty(dir))Directory.CreateDirectory(dir);
            string tmp=StoragePath+".tmp";
            File.WriteAllLines(tmp,new[]{"# Rain Editor Xtreme custom Rain World timeline/campaign ExtEnum values"}.Concat(custom));
            if(File.Exists(StoragePath))File.Delete(StoragePath);
            File.Move(tmp,StoragePath);
        }
        catch(Exception ex){custom.Remove(saved);error="Could not save custom timeline: "+ex.Message;return false;}
        return true;
    }
}

internal sealed class IntegratedDevToolsState
{
    // Canonical ambient filenames from Rain World/Downpour/Watcher ambient roots.
    // The editor preview source may use a different extension for some files; RoomSettings must
    // serialize the exact filename that SoundLoader.RequestAmbientAudioClip() can resolve.
    private static readonly string[] RainWorldCanonicalAmbientSamples = new[]
    {
        "AM_ENV-CityTone.ogg",
        "AM_ENV-CricketsWnd.ogg",
        "AM_ENV-Forest.ogg",
        "AM_ENV-LightWind.ogg",
        "AM_ENV-LushNight.ogg",
        "AM_ENV-NatWind.ogg",
        "AM_ENV-Outside.ogg",
        "AM_ENV-Pasture.ogg",
        "AM_ENV-SubTerr.ogg",
        "AM_ENV-WallHum.ogg",
        "AM_ENV-WindGrass.ogg",
        "AM_ENV-WinterHum.ogg",
        "AM_ENV-WinterTrees.ogg",
        "AM_ENV-Woods.ogg",
        "AM_IND-12thFloor.ogg",
        "AM_IND-50hz.ogg",
        "AM_IND-Arc.ogg",
        "AM_IND-DeepHum.ogg",
        "AM_IND-ElectricHum01.ogg",
        "AM_IND-ElectricHum02.ogg",
        "AM_IND-ElectricHum03.ogg",
        "AM_IND-Fabrik01.ogg",
        "AM_IND-Fabrik02.ogg",
        "AM_IND-Factory01.ogg",
        "AM_IND-Factory02.ogg",
        "AM_IND-Factory03.ogg",
        "AM_IND-Factory04.ogg",
        "AM_IND-Midsex01.ogg",
        "AM_IND-Midsex02.ogg",
        "AM_IND-Midsex03.ogg",
        "AM_IND-Shock01.ogg",
        "AM_IND-Shock02.ogg",
        "AM_IND-Shock03.ogg",
        "AM_IND-SuperStructure.ogg",
        "AM_IND-Utility01.ogg",
        "AM_IND-Utility02.ogg",
        "AM_IND-Utility03.ogg",
        "AM_IND-Utility04.ogg",
        "AM_IND-Warehouse01.ogg",
        "AM_IND-Warehouse02.ogg",
        "AM_IND-Warehouse03.ogg",
        "AM_IND-Welder.ogg",
        "AM_NAT-ForestRain.ogg",
        "AM_RAIN-MehThunder.ogg",
        "AM_RAIN-QuietThunder.ogg",
        "AM_RAIN-RollingThunder.ogg",
        "AM_RAIN-Rumbles.ogg",
        "AM_SFX-RandomGods.ogg",
        "AM_SUB-BlankState.ogg",
        "AM_SUB-CaveTone.ogg",
        "AM_SUB-MysticCave1.ogg",
        "AM_SUB-MysticCave2.ogg",
        "AM_WAT-Lakeside.ogg",
        "AM_WAT-Sea01.ogg",
        "AM_WAT-Sea02.ogg",
        "AM_WAT-Sea03.ogg",
        "AM_WAT-Shoreline.ogg",
        "AM_WIN-HowlingWnd.ogg",
        "AM_WIN-MedWind.ogg",
        "AM_WIN-NiceWnd.ogg",
        "AM_WIN-StrongWnd2.ogg",
        "AM_WIN-SubWnd.ogg",
        "AM_WIN-WndTone.ogg",
        "AM_WIN_Hilltop.ogg",
        "Basic Mech.ogg",
        "Basic Mech.wav",
        "Deep Weird Wind.wav",
        "locustCloudFar.ogg",
        "locustCloudNear.ogg",
        "Mech Active.wav",
        "Mech Basic.wav",
        "Mech Multiactive Highpass.wav",
        "MSC-ElectricPulse.ogg",
        "MSC-FlangePad.ogg",
        "MSC-HeavyCreaking.ogg",
        "MSC-LowGroans.ogg",
        "MSC-MetalVariety.ogg",
        "MSC-RitualMetal.ogg",
        "MSC-ShadowAlley.ogg",
        "MSC-ShadowGully.ogg",
        "MSC-StructureStrain.ogg",
        "MSC-Subtundra.ogg",
        "MSC-UnrelentingBreakage.ogg",
        "MSC-WetConduits.ogg",
        "Noise Wind.wav",
        "OM.wav",
        "RWTW_AmbChirp.ogg",
        "RWTW_AmbDrips_01.ogg",
        "RWTW_AmbDrips_02.ogg",
        "RWTW_AmbDrips_03.ogg",
        "RWTW_AmbDrips_04.ogg",
        "RWTW_AmbEmpty.ogg",
        "RWTW_AmbFan.ogg",
        "RWTW_AmbFloor.ogg",
        "RWTW_AmbFlowDrip.ogg",
        "RWTW_AmbFlowGentle.ogg",
        "RWTW_AmbFlowLight.ogg",
        "RWTW_AmbFlowLight2.ogg",
        "RWTW_AmbFlowMed.ogg",
        "RWTW_AmbIndustrial.ogg",
        "RWTW_AmbInterior.ogg",
        "RWTW_AmbLot.ogg",
        "RWTW_AmbSeaside.ogg",
        "RWTW_AmbSubBubble.ogg",
        "RWTW_AmbWarehouse.ogg",
        "RWTW_Amb_AiryWind_01.ogg",
        "RWTW_Amb_AiryWind_02.ogg",
        "RWTW_Amb_AUcafe.ogg",
        "RWTW_Amb_AUgrate.ogg",
        "RWTW_Amb_AUstreet.ogg",
        "RWTW_Amb_DesertWind_01.ogg",
        "RWTW_Amb_DesertWind_02.ogg",
        "RWTW_Amb_DesertWind_03.ogg",
        "RWTW_Amb_StrangeWind.ogg",
        "RWTW_AR_BarkingDevice.ogg",
        "RWTW_AR_BuzzyMachine.ogg",
        "RWTW_AR_Chimes.ogg",
        "RWTW_AR_CityWithNoBuildings.ogg",
        "RWTW_AR_ClinkMachine.ogg",
        "RWTW_AR_Device.ogg",
        "RWTW_AR_DripWorks.ogg",
        "RWTW_AR_DriveMachine.ogg",
        "RWTW_AR_ErrorBop.ogg",
        "RWTW_AR_Flag.ogg",
        "RWTW_AR_GearWorks.ogg",
        "RWTW_AR_Heater.ogg",
        "RWTW_AR_Morana.ogg",
        "RWTW_AR_Pumps.ogg",
        "RWTW_AR_RearDen.ogg",
        "RWTW_AR_SqueakyMachine.ogg",
        "RWTW_AR_StaticRadio.ogg",
        "RWTW_AR_SteamRelease.ogg",
        "RWTW_AR_SynthHell.ogg",
        "RWTW_AR_Thump.ogg",
        "RWTW_AR_WhistlePipe.ogg",
        "RWTW_AR_WindyCliff.ogg",
        "RWTW_DaemonSpace_01.ogg",
        "RWTW_DaemonSpace_02.ogg",
        "RWTW_DaemonSpace_03.ogg",
        "RWTW_DeepRumble_01.ogg",
        "RWTW_DeepRumble_02.ogg",
        "RWTW_DeepRumble_03.ogg",
        "RWTW_DustStorm_Deep.ogg",
        "RWTW_DustStorm_Gusting.ogg",
        "RWTW_DustStorm_High.ogg",
        "RWTW_ElderRippleAmbiance.ogg",
        "RWTW_FG_DripMachine.ogg",
        "RWTW_FG_FilterSystem.ogg",
        "RWTW_HeavyRain_LOOP.ogg",
        "RWTW_LightRain_LOOP.ogg",
        "RWTW_MedRain_LOOP.ogg",
        "RWTW_PlateTree_A1.ogg",
        "RWTW_PlateTree_A2.ogg",
        "RWTW_PlateTree_B1.ogg",
        "RWTW_PlateTree_B2.ogg",
        "RWTW_RainRumble_LOOP.ogg",
        "RWTW_RippleSpace_01.ogg",
        "RWTW_RippleSpace_02.ogg",
        "RWTW_RippleSpace_03.ogg",
        "RWTW_RippleSpace_04.ogg",
        "RWTW_RotAmb_Deep.ogg",
        "RWTW_RotAmb_Goo.ogg",
        "RWTW_RotAmb_Low.ogg",
        "RWTW_RotAmb_Med.ogg",
        "RWTW_RotAmb_Swarm.ogg",
        "RWTW_RotAmb_UnfortEvo.ogg",
        "RWTW_RotAmb_VanillaRot.ogg",
        "RWTW_Sigil.ogg",
        "RWTW_SK_RainHeavy.wav",
        "RWTW_SpinningTop_LOOP.ogg",
        "RWTW_TropicalRain_LOOP.ogg",
        "SO_ENV-StrongWnd.ogg",
        "SO_IND-Boiler.ogg",
        "SO_IND-Carwash.ogg",
        "SO_IND-Deep50hz.ogg",
        "SO_IND-FactoryM.ogg",
        "SO_IND-FlourLight.ogg",
        "SO_IND-Fridge.ogg",
        "SO_IND-Generator.ogg",
        "SO_IND-HeatDuct.ogg",
        "SO_IND-Humm.ogg",
        "SO_IND-HVAC.ogg",
        "SO_IND-MechHum01.ogg",
        "SO_IND-MechHum02.ogg",
        "SO_IND-MechHum03.ogg",
        "SO_IND-NoiseMech.ogg",
        "SO_IND-Survey.ogg",
        "SO_IND-Turbine.ogg",
        "SO_IND-WeirdVent.ogg",
        "SO_IND-WinFan.ogg",
        "SO_NAT-Burning.ogg",
        "SO_NAT-Fire.ogg",
        "SO_NAT-LilDrips.ogg",
        "SO_NAT-Stove.ogg",
        "SO_NAT-WindTunnel.ogg",
        "SO_SFX-AlienScythe.ogg",
        "SO_SFX-AlphaWaves.ogg",
        "SO_SFX-BlackWidow2.ogg",
        "SO_SFX-Celia.ogg",
        "SO_SFX-ColdNight.ogg",
        "SO_SFX-Corrosion.ogg",
        "SO_SFX-Data1.ogg",
        "SO_SFX-Data2.ogg",
        "SO_SFX-Data3.ogg",
        "SO_SFX-Data4.ogg",
        "SO_SFX-Data5.ogg",
        "SO_SFX-DataStream.ogg",
        "SO_SFX-DataTones.ogg",
        "SO_SFX-DataTrans.ogg",
        "SO_SFX-DataTrans2.ogg",
        "SO_SFX-DeepLake.ogg",
        "SO_SFX-DeepStoneBass.ogg",
        "SO_SFX-Doomsday.ogg",
        "SO_SFX-Drowning.ogg",
        "SO_SFX-Escape.ogg",
        "SO_SFX-GlassGhost.ogg",
        "SO_SFX-Gutleut.ogg",
        "SO_SFX-Heartbeat1.ogg",
        "SO_SFX-Heartbeat2.ogg",
        "SO_SFX-Kepler.ogg",
        "SO_SFX-LakeBottom.ogg",
        "SO_SFX-Morse.ogg",
        "SO_SFX-Pi.ogg",
        "SO_SFX-Pulse.ogg",
        "SO_SFX-PulseWav.ogg",
        "SO_SFX-RinseNFall.ogg",
        "SO_SFX-UnderWaterSub.ogg",
        "SO_SFX-WaitPad.ogg",
        "SO_WAT-DripTap.ogg",
        "SO_WAT-LightFlow.ogg",
        "SO_WAT-LilDrips.ogg",
        "SO_WAT-MoreDrips.ogg",
        "SO_WAT-OpenFlow.ogg",
        "SO_WAT-Pour.ogg",
        "SO_WAT-ProperDrips.ogg",
        "SO_WAT-RainishDrips.ogg",
        "SO_WAT-RunningWater.ogg",
        "SO_WAT-Splashes.ogg",
        "SO_WAT-TapWater.ogg",
        "SO_WAT-TubWater.ogg",
        "waterGurgleLOOP1.wav",
        "waterGurgleLOOP2.wav",
        "waterGurgleLOOP3.wav",
        "Weird Deep Hole.wav",
        "Z01.ogg",
        "Z02.ogg",
        "Z03.ogg",
        "Z04.ogg",
        "Z05.ogg",
        "Z06.ogg",
        "Z07.ogg",
        "Z08.ogg",
        "Z09.ogg",
        "Z10.ogg",
        "Z11.ogg",
        "Z12.ogg",
        "Z13.ogg",
        "Z14.ogg",
        "Z15.ogg",
        "Z16.ogg",
    };
    private static readonly Dictionary<string,string> RainWorldCanonicalAmbientByName =
        RainWorldCanonicalAmbientSamples.ToDictionary(x=>x,x=>x,StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,string[]> RainWorldCanonicalAmbientByStem =
        RainWorldCanonicalAmbientSamples.GroupBy(Path.GetFileNameWithoutExtension,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.OrdinalIgnoreCase);

    internal static string CanonicalAmbientSampleName(string sample)
    {
        if(string.IsNullOrWhiteSpace(sample))return sample??string.Empty;
        string raw=sample.Trim();
        string file=Path.GetFileName(raw);
        if(RainWorldCanonicalAmbientByName.TryGetValue(file,out string exact))return exact;
        string stem=Path.GetFileNameWithoutExtension(file);
        if(string.IsNullOrWhiteSpace(stem)||!RainWorldCanonicalAmbientByStem.TryGetValue(stem,out string[] matches)||matches.Length==0)return raw;
        if(matches.Length==1)return matches[0];
        string ext=Path.GetExtension(file);
        foreach(string candidate in matches)if(Path.GetExtension(candidate).Equals(ext,StringComparison.OrdinalIgnoreCase))return candidate;
        return raw;
    }

    internal static bool IsKnownRainWorldAmbientSample(string sample)
    {
        if(string.IsNullOrWhiteSpace(sample))return false;
        string file=Path.GetFileName(sample.Trim());
        if(RainWorldCanonicalAmbientByName.ContainsKey(file))return true;
        string stem=Path.GetFileNameWithoutExtension(file);
        return !string.IsNullOrWhiteSpace(stem)&&RainWorldCanonicalAmbientByStem.ContainsKey(stem);
    }
    public int Page; // 0 Room Settings, 1 Objects, 2 Sound, 3 Trigger, 4 Relationships
    public int RoomTab; // Room Settings / Effects / Palette / Terrain
    public string EffectGroup="Gameplay";
    public string ObjectGroup="Gameplay";
    public string Search="";
    public readonly List<EffectInstance> Effects=new();
    public readonly List<ObjectInstance> Objects=new();
    public readonly List<SoundInstance> Sounds=new();
    public readonly List<TriggerInstance> Triggers=new();
    public DevRoomSettings Room=new();
    public bool Initialized;
    public string Status="DevTools ready";
    private ObjectInstance timelineAddObject;
    private int timelineAddField=-1;
    private string timelineAddBuffer="";
    private string timelineAddError="";

    public sealed class DevRoomSettings
    {
        public string DangerType="Rain"; public float RainIntensity=1, RumbleIntensity=1, CeilingDrips=.5f;
        public float WaveSpeed=.75f,WaveLength=.5f,WaveAmplitude,SecondWaveLength=.16666667f,SecondWaveAmplitude;
        public float Clouds,Grime=.5f,RandomObjsDens,RandomObjsSpearChance,WaterReflectionAlpha=1;
        public float BkgDroneVolume=.3f,BkgDroneNoThreatVolume=1f;
        public bool WetTerrain=true,RoomSpecificScript;
        public int Palette,EffectColorA,EffectColorB,FadePalette=-1; public float FadeAmount; public float[] FadeAmounts=Array.Empty<float>();
        // DefaultRoomSettings.ancestor exact Watcher terrain defaults (Rain World 1.11.8).
        // The standalone editor has no RoomSettings parent chain, so initialize to the resolved ancestor values.
        public float TerrainLight=.5f,TerrainStainAmount=0f,TerrainStainBrightness=.5f,TerrainStainHeight=0f,TerrainWaves=0f,TerrainEdgeRadius=60f,TerrainGooHeight=1f,TerrainGrain=.35f,TerrainDepth=-5f,TerrainSkyFade=0f; public string TerrainPalette="NO PALETTE",TerrainFadePalette="NO PALETTE";
        // RoomSettings.TerrainFadePalette stores one fade per camera/screen after the palette name.
        public float[] TerrainFadeAmounts=Array.Empty<float>();
    }
    public sealed class RegionKitFadePaletteState
    {
        public int Palette;
        public float[] FadeAmounts=Array.Empty<float>();
    }

    public sealed class EffectInstance
    {
        public string Type=""; public float Amount=.5f; public float[] ExtraAmounts=Array.Empty<float>(); public Vector2 PanelPos=new(80,80); public bool Open=true; public string Raw="";
        // Watcher.RippleEffectSettings is a RoomEffect subclass with a completely different
        // serialization layout. Keep its fields explicitly instead of corrupting them through
        // the generic amount/panel parser.
        public string RippleDestTimeline=null,RippleDestRegion=null,RippleDestRoom=null;
        public float RippleTrailAmount;
        public int[] RippleScreenMap=Array.Empty<int>();
        public int RipplePalette;
        public float RipplePaletteAmount;
    }
    public sealed class ObjectInstance
    {
        public string Type="";
        public Vector2 Pos=new(683,384);
        public Vector2 Handle=new(0,100);
        public Vector2[] Handles=Array.Empty<Vector2>();
        public string[] HandleNames=Array.Empty<string>();
        public int[] HandleTokenX=Array.Empty<int>(),HandleTokenY=Array.Empty<int>();
        public int PrimaryTokenX=-1,PrimaryTokenY=-1;
        public bool HasPrimaryHandle;
        public float Radius=100;
        // PlacedObject parameter panels are opt-in. Loading/opening a room must not explode
        // every object's DevTools window onto the screen; selecting the object still opens it.
        public bool Open=false;
        public string RawData="";
        public string Raw="";
        public string DataClass="";
        public string Representation="";
        // Parsed vanilla fields for representations whose Data layout is known generically.
        public Vector2 PanelPos=new(86.60254f,50f);
        public float ParamA=1f,ParamB=0f,ParamC=0f;
        public string EnumValue="";
        // Some vanilla DevTools panels contain session-only controls which are deliberately not
        // serialized by PlacedObject.Data (UrbanCandlePlacer is the main Decoration example).
        public Dictionary<string,float> TransientFloats=new(StringComparer.OrdinalIgnoreCase);
        // Editor-only metadata. Never enters Rain World settings serialization, but keeping it on
        // the live object lets DevTools undo/redo restore layer membership after object lists are cloned.
        public int EditorLayer=1;
    }
    public sealed class SoundInstance
    {
        public string Type="Omnidirectional"; public string Sample=""; public Vector2 Pos=new(683,384); public Vector2 PanelPos=new(80,80); public Vector2 Direction=new(0,-1); public Vector2 RadHandle=new(-35.35534f,-35.35534f); public float Volume=.5f,Pitch=1,Range=50,DopplerFac=0,Taper=.1f; public bool Open=true; public string Raw="";
        // Editor-only stable identity. History restores clone SoundInstance objects, but the live audio
        // preview must keep the same voice/output for an unchanged authored sound instead of tearing
        // every device voice down and reopening it on Ctrl+Z/Ctrl+R. Never serialize this to templates.
        [System.Text.Json.Serialization.JsonIgnore] public long EditorHistoryId;
    }
    private static long nextSoundHistoryId=1;
    internal static long EnsureSoundHistoryId(SoundInstance s)
    {
        if(s==null)return 0;
        if(s.EditorHistoryId<=0)s.EditorHistoryId=nextSoundHistoryId++;
        return s.EditorHistoryId;
    }
    public sealed class TriggerInstance
    {
        public string Type="Spot";
        public Vector2 Pos=new(683,384);
        public Vector2 PanelPos=new(80,80);
        // SpotTrigger.radHandlePosition is serialized as a vector, not a scalar radius. Keep
        // the real handle so imported rooms round-trip its orientation exactly.
        public Vector2 RadiusHandle=new(-35.35534f,-35.35534f);
        public float Radius=50f;
        public bool Open=true;
        public string Raw="";
        public Dictionary<string,string> Fields=new(StringComparer.OrdinalIgnoreCase);
    }

    public string SettingsPath="";
    public string TemplateName="NONE";
    public readonly List<string> UnknownLines=new();
    // RegionKit MorePalette records live outside DevRoomSettings because vanilla does not know
    // those keys. Templates preserve these as optional mod palette state (including raw lines).
    public readonly List<RegionKitFadePaletteState> RegionKitMorePalettes=new();
    private readonly List<string> regionKitMorePaletteRawLines=new();
    public bool RegionKitMorePalettesLiveOverride { get; private set; }
    public int Revision;

    // Rain World RoomSettings keeps track of which scalar values are room-local overrides and
    // which values are inherited from the region template. REX used to flatten every effective
    // value on save and also turned an omitted Template line into "Template: NONE", which changes
    // the parent from the region's first template to DefaultRoomSettings.ancestor.
    private readonly HashSet<string> roomAuthoredKeys=new(StringComparer.OrdinalIgnoreCase);
    private DevRoomSettings roomSaveBaseline=new();
    private string roomSaveBaselineTemplate="NONE";
    private bool roomTemplateDirectiveExplicit;

    public bool RoomTemplateDirectiveExplicit=>roomTemplateDirectiveExplicit;
    public void ResetRoomSettingsSerializationState(bool templateDirectiveExplicit=false)
    {
        roomAuthoredKeys.Clear();
        roomTemplateDirectiveExplicit=templateDirectiveExplicit;
        roomSaveBaseline=CloneHistoryRoom(Room);
        roomSaveBaselineTemplate=TemplateName??"NONE";
    }

    // DevTools owns authored RoomSettings/Effect/PlacedObject/Sound/Trigger state separately from
    // LevelDocument's geometry history. Keep a dedicated deep-snapshot history so Ctrl+Z/Ctrl+R
    // in DevTools never accidentally undoes a tile/geometry operation instead.
    private const int UndoLimit=64;
    private readonly List<HistorySnapshot> undoHistory=new();
    private readonly List<HistorySnapshot> redoHistory=new();
    private HistorySnapshot historyCurrent;
    private bool historyContinuousDirty;

    private sealed class HistorySnapshot
    {
        public DevRoomSettings Room;
        public List<EffectInstance> Effects;
        public List<ObjectInstance> Objects;
        public List<SoundInstance> Sounds;
        public List<TriggerInstance> Triggers;
        public List<HistoryRelationship> Relationships;
        public string TemplateName,SettingsPath;
        public string[] UnknownLines;
        public List<RegionKitFadePaletteState> RegionKitMorePalettes;
        public string[] RegionKitMorePaletteRawLines;
        public bool RegionKitMorePalettesLiveOverride;
    }
    private sealed class HistoryRelationship
    {
        public string From,To;
        public CreatureRelationshipValue Value;
    }

    private static DevRoomSettings CloneHistoryRoom(DevRoomSettings r)
    {
        r??=new DevRoomSettings();
        return new DevRoomSettings
        {
            DangerType=r.DangerType,RainIntensity=r.RainIntensity,RumbleIntensity=r.RumbleIntensity,CeilingDrips=r.CeilingDrips,
            WaveSpeed=r.WaveSpeed,WaveLength=r.WaveLength,WaveAmplitude=r.WaveAmplitude,SecondWaveLength=r.SecondWaveLength,SecondWaveAmplitude=r.SecondWaveAmplitude,
            Clouds=r.Clouds,Grime=r.Grime,RandomObjsDens=r.RandomObjsDens,RandomObjsSpearChance=r.RandomObjsSpearChance,WaterReflectionAlpha=r.WaterReflectionAlpha,
            BkgDroneVolume=r.BkgDroneVolume,BkgDroneNoThreatVolume=r.BkgDroneNoThreatVolume,WetTerrain=r.WetTerrain,RoomSpecificScript=r.RoomSpecificScript,
            Palette=r.Palette,EffectColorA=r.EffectColorA,EffectColorB=r.EffectColorB,FadePalette=r.FadePalette,FadeAmount=r.FadeAmount,FadeAmounts=r.FadeAmounts?.ToArray()??Array.Empty<float>(),
            TerrainLight=r.TerrainLight,TerrainStainAmount=r.TerrainStainAmount,TerrainStainBrightness=r.TerrainStainBrightness,TerrainStainHeight=r.TerrainStainHeight,
            TerrainWaves=r.TerrainWaves,TerrainEdgeRadius=r.TerrainEdgeRadius,TerrainGooHeight=r.TerrainGooHeight,TerrainGrain=r.TerrainGrain,TerrainDepth=r.TerrainDepth,
            TerrainSkyFade=r.TerrainSkyFade,TerrainPalette=r.TerrainPalette,TerrainFadePalette=r.TerrainFadePalette,
            TerrainFadeAmounts=r.TerrainFadeAmounts?.ToArray()??Array.Empty<float>()
        };
    }
    private static RegionKitFadePaletteState CloneRegionKitFade(RegionKitFadePaletteState x)=>x==null?null:new RegionKitFadePaletteState
    {
        Palette=x.Palette,FadeAmounts=x.FadeAmounts?.ToArray()??Array.Empty<float>()
    };
    private static EffectInstance CloneHistoryEffect(EffectInstance e)=>new EffectInstance
    {
        Type=e?.Type??"",Amount=e?.Amount??0f,ExtraAmounts=e?.ExtraAmounts?.ToArray()??Array.Empty<float>(),PanelPos=e?.PanelPos??new Vector2(80,80),Open=e?.Open??true,Raw=e?.Raw??"",
        RippleDestTimeline=e?.RippleDestTimeline,RippleDestRegion=e?.RippleDestRegion,RippleDestRoom=e?.RippleDestRoom,RippleTrailAmount=e?.RippleTrailAmount??0f,
        RippleScreenMap=e?.RippleScreenMap?.ToArray()??Array.Empty<int>(),RipplePalette=e?.RipplePalette??0,RipplePaletteAmount=e?.RipplePaletteAmount??0f
    };
    private static ObjectInstance CloneHistoryObject(ObjectInstance o)=>new ObjectInstance
    {
        Type=o?.Type??"",Pos=o?.Pos??new Vector2(683,384),Handle=o?.Handle??new Vector2(0,100),Handles=o?.Handles?.ToArray()??Array.Empty<Vector2>(),
        HandleNames=o?.HandleNames?.ToArray()??Array.Empty<string>(),HandleTokenX=o?.HandleTokenX?.ToArray()??Array.Empty<int>(),HandleTokenY=o?.HandleTokenY?.ToArray()??Array.Empty<int>(),
        PrimaryTokenX=o?.PrimaryTokenX??-1,PrimaryTokenY=o?.PrimaryTokenY??-1,HasPrimaryHandle=o?.HasPrimaryHandle??false,Radius=o?.Radius??100f,Open=o?.Open??false,
        RawData=o?.RawData??"",Raw=o?.Raw??"",DataClass=o?.DataClass??"",Representation=o?.Representation??"",PanelPos=o?.PanelPos??new Vector2(86.60254f,50f),
        ParamA=o?.ParamA??1f,ParamB=o?.ParamB??0f,ParamC=o?.ParamC??0f,EnumValue=o?.EnumValue??"",EditorLayer=Math.Clamp(o?.EditorLayer??1,1,99),
        TransientFloats=o?.TransientFloats==null?new Dictionary<string,float>(StringComparer.OrdinalIgnoreCase):new Dictionary<string,float>(o.TransientFloats,StringComparer.OrdinalIgnoreCase)
    };
    private static SoundInstance CloneHistorySound(SoundInstance x)
    {
        long historyId=EnsureSoundHistoryId(x);
        return new SoundInstance
        {
            Type=x?.Type??"Omnidirectional",Sample=x?.Sample??"",Pos=x?.Pos??new Vector2(683,384),PanelPos=x?.PanelPos??new Vector2(80,80),Direction=x?.Direction??new Vector2(0,-1),
            RadHandle=x?.RadHandle??new Vector2(-35.35534f,-35.35534f),Volume=x?.Volume??.5f,Pitch=x?.Pitch??1f,Range=x?.Range??50f,DopplerFac=x?.DopplerFac??0f,Taper=x?.Taper??.1f,Open=x?.Open??true,Raw=x?.Raw??"",EditorHistoryId=historyId
        };
    }
    private static TriggerInstance CloneHistoryTrigger(TriggerInstance x)=>new TriggerInstance
    {
        Type=x?.Type??"Spot",Pos=x?.Pos??new Vector2(683,384),PanelPos=x?.PanelPos??new Vector2(80,80),RadiusHandle=x?.RadiusHandle??new Vector2(-35.35534f,-35.35534f),
        Radius=x?.Radius??50f,Open=x?.Open??true,Raw=x?.Raw??"",Fields=x?.Fields==null?new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase):new Dictionary<string,string>(x.Fields,StringComparer.OrdinalIgnoreCase)
    };
    private HistorySnapshot CaptureHistorySnapshot()=>new HistorySnapshot
    {
        Room=CloneHistoryRoom(Room),Effects=Effects.Select(CloneHistoryEffect).ToList(),Objects=Objects.Select(CloneHistoryObject).ToList(),
        Sounds=Sounds.Select(CloneHistorySound).ToList(),Triggers=Triggers.Select(CloneHistoryTrigger).ToList(),
        Relationships=DevRelationshipOverrides.Entries().Select(x=>new HistoryRelationship{From=x.From,To=x.To,Value=x.Value}).ToList(),
        TemplateName=TemplateName,SettingsPath=SettingsPath,UnknownLines=UnknownLines.ToArray(),
        RegionKitMorePalettes=RegionKitMorePalettes.Select(CloneRegionKitFade).ToList(),RegionKitMorePaletteRawLines=regionKitMorePaletteRawLines.ToArray(),RegionKitMorePalettesLiveOverride=RegionKitMorePalettesLiveOverride
    };
    private void RestoreHistorySnapshot(HistorySnapshot h)
    {
        if(h==null)return;
        Room=CloneHistoryRoom(h.Room);
        Effects.Clear();Effects.AddRange(h.Effects?.Select(CloneHistoryEffect)??Enumerable.Empty<EffectInstance>());
        Objects.Clear();Objects.AddRange(h.Objects?.Select(CloneHistoryObject)??Enumerable.Empty<ObjectInstance>());
        Sounds.Clear();Sounds.AddRange(h.Sounds?.Select(CloneHistorySound)??Enumerable.Empty<SoundInstance>());
        Triggers.Clear();Triggers.AddRange(h.Triggers?.Select(CloneHistoryTrigger)??Enumerable.Empty<TriggerInstance>());
        DevRelationshipOverrides.Clear();if(h.Relationships!=null)foreach(var r in h.Relationships)if(r!=null)DevRelationshipOverrides.Set(r.From,r.To,r.Value);
        TemplateName=h.TemplateName??"NONE";SettingsPath=h.SettingsPath??"";UnknownLines.Clear();if(h.UnknownLines!=null)UnknownLines.AddRange(h.UnknownLines);
        RegionKitMorePalettes.Clear();if(h.RegionKitMorePalettes!=null)RegionKitMorePalettes.AddRange(h.RegionKitMorePalettes.Select(CloneRegionKitFade));
        regionKitMorePaletteRawLines.Clear();if(h.RegionKitMorePaletteRawLines!=null)regionKitMorePaletteRawLines.AddRange(h.RegionKitMorePaletteRawLines);RegionKitMorePalettesLiveOverride=h.RegionKitMorePalettesLiveOverride;
        foreach(var o in Objects)DecodeObjectDataStatic(o);
    }
    private static bool HistoryStringEquals(string a,string b)=>string.Equals(a??string.Empty,b??string.Empty,StringComparison.Ordinal);
    private static bool HistoryArrayEquals<T>(T[] a,T[] b)
    {
        a??=Array.Empty<T>();b??=Array.Empty<T>();return a.SequenceEqual(b);
    }
    private static bool HistoryRoomEquals(DevRoomSettings a,DevRoomSettings b)
    {
        if(ReferenceEquals(a,b))return true;if(a==null||b==null)return false;
        return HistoryStringEquals(a.DangerType,b.DangerType)&&a.RainIntensity==b.RainIntensity&&a.RumbleIntensity==b.RumbleIntensity&&a.CeilingDrips==b.CeilingDrips&&
               a.WaveSpeed==b.WaveSpeed&&a.WaveLength==b.WaveLength&&a.WaveAmplitude==b.WaveAmplitude&&a.SecondWaveLength==b.SecondWaveLength&&a.SecondWaveAmplitude==b.SecondWaveAmplitude&&
               a.Clouds==b.Clouds&&a.Grime==b.Grime&&a.RandomObjsDens==b.RandomObjsDens&&a.RandomObjsSpearChance==b.RandomObjsSpearChance&&a.WaterReflectionAlpha==b.WaterReflectionAlpha&&
               a.BkgDroneVolume==b.BkgDroneVolume&&a.BkgDroneNoThreatVolume==b.BkgDroneNoThreatVolume&&a.WetTerrain==b.WetTerrain&&a.RoomSpecificScript==b.RoomSpecificScript&&
               a.Palette==b.Palette&&a.EffectColorA==b.EffectColorA&&a.EffectColorB==b.EffectColorB&&a.FadePalette==b.FadePalette&&a.FadeAmount==b.FadeAmount&&HistoryArrayEquals(a.FadeAmounts,b.FadeAmounts)&&
               a.TerrainLight==b.TerrainLight&&a.TerrainStainAmount==b.TerrainStainAmount&&a.TerrainStainBrightness==b.TerrainStainBrightness&&a.TerrainStainHeight==b.TerrainStainHeight&&
               a.TerrainWaves==b.TerrainWaves&&a.TerrainEdgeRadius==b.TerrainEdgeRadius&&a.TerrainGooHeight==b.TerrainGooHeight&&a.TerrainGrain==b.TerrainGrain&&a.TerrainDepth==b.TerrainDepth&&
               a.TerrainSkyFade==b.TerrainSkyFade&&a.TerrainPalette==b.TerrainPalette&&a.TerrainFadePalette==b.TerrainFadePalette&&HistoryArrayEquals(a.TerrainFadeAmounts,b.TerrainFadeAmounts);
    }
    private static bool HistoryEffectEquals(EffectInstance a,EffectInstance b)
    {
        if(ReferenceEquals(a,b))return true;if(a==null||b==null)return false;
        return HistoryStringEquals(a.Type,b.Type)&&a.Amount==b.Amount&&HistoryArrayEquals(a.ExtraAmounts,b.ExtraAmounts)&&a.PanelPos==b.PanelPos&&a.Open==b.Open&&HistoryStringEquals(a.Raw,b.Raw)&&
               HistoryStringEquals(a.RippleDestTimeline,b.RippleDestTimeline)&&HistoryStringEquals(a.RippleDestRegion,b.RippleDestRegion)&&HistoryStringEquals(a.RippleDestRoom,b.RippleDestRoom)&&
               a.RippleTrailAmount==b.RippleTrailAmount&&HistoryArrayEquals(a.RippleScreenMap,b.RippleScreenMap)&&a.RipplePalette==b.RipplePalette&&a.RipplePaletteAmount==b.RipplePaletteAmount;
    }
    private static bool HistoryFloatDictionaryEquals(Dictionary<string,float> a,Dictionary<string,float> b)
    {
        if(ReferenceEquals(a,b))return true;if(a==null||b==null)return (a?.Count??0)==(b?.Count??0);if(a.Count!=b.Count)return false;
        foreach(var kv in a)if(!b.TryGetValue(kv.Key,out var v)||v!=kv.Value)return false;return true;
    }
    private static bool HistoryStringDictionaryEquals(Dictionary<string,string> a,Dictionary<string,string> b)
    {
        if(ReferenceEquals(a,b))return true;if(a==null||b==null)return (a?.Count??0)==(b?.Count??0);if(a.Count!=b.Count)return false;
        foreach(var kv in a)if(!b.TryGetValue(kv.Key,out var v)||!HistoryStringEquals(kv.Value,v))return false;return true;
    }
    private static bool HistoryObjectEquals(ObjectInstance a,ObjectInstance b)
    {
        if(ReferenceEquals(a,b))return true;if(a==null||b==null)return false;
        return HistoryStringEquals(a.Type,b.Type)&&a.Pos==b.Pos&&a.Handle==b.Handle&&HistoryArrayEquals(a.Handles,b.Handles)&&HistoryArrayEquals(a.HandleNames,b.HandleNames)&&
               HistoryArrayEquals(a.HandleTokenX,b.HandleTokenX)&&HistoryArrayEquals(a.HandleTokenY,b.HandleTokenY)&&a.PrimaryTokenX==b.PrimaryTokenX&&a.PrimaryTokenY==b.PrimaryTokenY&&
               a.HasPrimaryHandle==b.HasPrimaryHandle&&a.Radius==b.Radius&&a.Open==b.Open&&HistoryStringEquals(a.RawData,b.RawData)&&HistoryStringEquals(a.Raw,b.Raw)&&
               HistoryStringEquals(a.DataClass,b.DataClass)&&HistoryStringEquals(a.Representation,b.Representation)&&a.PanelPos==b.PanelPos&&a.ParamA==b.ParamA&&a.ParamB==b.ParamB&&a.ParamC==b.ParamC&&
               HistoryStringEquals(a.EnumValue,b.EnumValue)&&a.EditorLayer==b.EditorLayer&&HistoryFloatDictionaryEquals(a.TransientFloats,b.TransientFloats);
    }
    private static bool HistorySoundEquals(SoundInstance a,SoundInstance b)
    {
        if(ReferenceEquals(a,b))return true;if(a==null||b==null)return false;
        // EditorHistoryId is intentionally ignored: it is transport/runtime identity, not authored state.
        return HistoryStringEquals(a.Type,b.Type)&&HistoryStringEquals(a.Sample,b.Sample)&&a.Pos==b.Pos&&a.PanelPos==b.PanelPos&&a.Direction==b.Direction&&a.RadHandle==b.RadHandle&&
               a.Volume==b.Volume&&a.Pitch==b.Pitch&&a.Range==b.Range&&a.DopplerFac==b.DopplerFac&&a.Taper==b.Taper&&a.Open==b.Open&&HistoryStringEquals(a.Raw,b.Raw);
    }
    private static bool HistoryTriggerEquals(TriggerInstance a,TriggerInstance b)
    {
        if(ReferenceEquals(a,b))return true;if(a==null||b==null)return false;
        return HistoryStringEquals(a.Type,b.Type)&&a.Pos==b.Pos&&a.PanelPos==b.PanelPos&&a.RadiusHandle==b.RadiusHandle&&a.Radius==b.Radius&&a.Open==b.Open&&HistoryStringEquals(a.Raw,b.Raw)&&HistoryStringDictionaryEquals(a.Fields,b.Fields);
    }
    private static bool HistoryRegionKitEquals(RegionKitFadePaletteState a,RegionKitFadePaletteState b)
    {
        if(ReferenceEquals(a,b))return true;if(a==null||b==null)return false;return a.Palette==b.Palette&&HistoryArrayEquals(a.FadeAmounts,b.FadeAmounts);
    }
    private static bool HistoryRelationshipEquals(List<HistoryRelationship> a,List<HistoryRelationship> b)
    {
        a??=new List<HistoryRelationship>();b??=new List<HistoryRelationship>();if(a.Count!=b.Count)return false;
        foreach(var x in a)
        {
            if(x==null){if(!b.Any(y=>y==null))return false;continue;}
            bool found=false;
            foreach(var y in b)if(y!=null&&HistoryStringEquals(x.From,y.From)&&HistoryStringEquals(x.To,y.To)&&EqualityComparer<CreatureRelationshipValue>.Default.Equals(x.Value,y.Value)){found=true;break;}
            if(!found)return false;
        }
        return true;
    }
    private static bool HistorySnapshotsEqual(HistorySnapshot a,HistorySnapshot b)
    {
        if(ReferenceEquals(a,b))return true;if(a==null||b==null)return false;
        if(!HistoryRoomEquals(a.Room,b.Room)||!HistoryStringEquals(a.TemplateName,b.TemplateName)||!HistoryStringEquals(a.SettingsPath,b.SettingsPath)||
           !HistoryArrayEquals(a.UnknownLines,b.UnknownLines)||!HistoryArrayEquals(a.RegionKitMorePaletteRawLines,b.RegionKitMorePaletteRawLines)||a.RegionKitMorePalettesLiveOverride!=b.RegionKitMorePalettesLiveOverride)return false;
        if((a.Effects?.Count??0)!=(b.Effects?.Count??0)||(a.Objects?.Count??0)!=(b.Objects?.Count??0)||(a.Sounds?.Count??0)!=(b.Sounds?.Count??0)||(a.Triggers?.Count??0)!=(b.Triggers?.Count??0)||(a.RegionKitMorePalettes?.Count??0)!=(b.RegionKitMorePalettes?.Count??0))return false;
        for(int i=0;i<(a.Effects?.Count??0);i++)if(!HistoryEffectEquals(a.Effects[i],b.Effects[i]))return false;
        for(int i=0;i<(a.Objects?.Count??0);i++)if(!HistoryObjectEquals(a.Objects[i],b.Objects[i]))return false;
        for(int i=0;i<(a.Sounds?.Count??0);i++)if(!HistorySoundEquals(a.Sounds[i],b.Sounds[i]))return false;
        for(int i=0;i<(a.Triggers?.Count??0);i++)if(!HistoryTriggerEquals(a.Triggers[i],b.Triggers[i]))return false;
        for(int i=0;i<(a.RegionKitMorePalettes?.Count??0);i++)if(!HistoryRegionKitEquals(a.RegionKitMorePalettes[i],b.RegionKitMorePalettes[i]))return false;
        return HistoryRelationshipEquals(a.Relationships,b.Relationships);
    }
    private void PushUndo(HistorySnapshot h)
    {
        if(h==null)return;if(undoHistory.Count>0&&HistorySnapshotsEqual(undoHistory[^1],h))return;undoHistory.Add(h);if(undoHistory.Count>UndoLimit)undoHistory.RemoveAt(0);
    }
    private void PushRedo(HistorySnapshot h)
    {
        if(h==null)return;if(redoHistory.Count>0&&HistorySnapshotsEqual(redoHistory[^1],h))return;redoHistory.Add(h);if(redoHistory.Count>UndoLimit)redoHistory.RemoveAt(0);
    }
    private static bool HistoryInteractionActive()
    {
        try{return ImGuiNET.ImGui.IsAnyItemActive()||ImGuiNET.ImGui.IsMouseDown(ImGuiNET.ImGuiMouseButton.Left);}catch{return false;}
    }
    private void RecordHistoryMutation()
    {
        if(historyCurrent==null){historyCurrent=CaptureHistorySnapshot();return;}
        bool continuous=HistoryInteractionActive();
        if(continuous)
        {
            if(!historyContinuousDirty){PushUndo(historyCurrent);redoHistory.Clear();historyContinuousDirty=true;}
            return;
        }
        var current=CaptureHistorySnapshot();
        if(historyContinuousDirty)
        {
            // Some widgets report their final value on mouse release. It belongs to the same gesture.
            // If the gesture ended where it started, remove the now-useless no-op undo entry.
            if(undoHistory.Count>0&&HistorySnapshotsEqual(undoHistory[^1],current))undoHistory.RemoveAt(undoHistory.Count-1);
            historyCurrent=current;historyContinuousDirty=false;return;
        }
        // A few DevTools operations legitimately call Touch more than once for one semantic action.
        // Never turn identical post-action states into extra Ctrl+Z presses.
        if(HistorySnapshotsEqual(historyCurrent,current)){historyCurrent=current;return;}
        PushUndo(historyCurrent);redoHistory.Clear();historyCurrent=current;
    }
    public void FinalizeUndoGroupIfIdle()
    {
        if(historyContinuousDirty&&!HistoryInteractionActive())
        {
            var current=CaptureHistorySnapshot();
            if(undoHistory.Count>0&&HistorySnapshotsEqual(undoHistory[^1],current))undoHistory.RemoveAt(undoHistory.Count-1);
            historyCurrent=current;historyContinuousDirty=false;
        }
    }
    private void FlushUndoGroup()
    {
        if(historyContinuousDirty)
        {
            var current=CaptureHistorySnapshot();
            if(undoHistory.Count>0&&HistorySnapshotsEqual(undoHistory[^1],current))undoHistory.RemoveAt(undoHistory.Count-1);
            historyCurrent=current;historyContinuousDirty=false;
        }
        else if(historyCurrent==null)historyCurrent=CaptureHistorySnapshot();
    }
    public void ResetUndoHistoryBaseline()
    {
        undoHistory.Clear();redoHistory.Clear();historyContinuousDirty=false;historyCurrent=CaptureHistorySnapshot();
    }
    public bool CanUndo=>undoHistory.Count>0;
    public bool CanRedo=>redoHistory.Count>0;
    public bool Undo()
    {
        FlushUndoGroup();if(undoHistory.Count==0)return false;
        while(undoHistory.Count>0)
        {
            var target=undoHistory[^1];undoHistory.RemoveAt(undoHistory.Count-1);
            if(HistorySnapshotsEqual(historyCurrent,target))continue;
            PushRedo(historyCurrent);RestoreHistorySnapshot(target);historyCurrent=target;
            Revision++;IntegratedDevToolsRuntime.Sync(this);Status="DevTools undo";return true;
        }
        return false;
    }
    public bool Redo()
    {
        FlushUndoGroup();if(redoHistory.Count==0)return false;
        while(redoHistory.Count>0)
        {
            var target=redoHistory[^1];redoHistory.RemoveAt(redoHistory.Count-1);
            if(HistorySnapshotsEqual(historyCurrent,target))continue;
            PushUndo(historyCurrent);RestoreHistorySnapshot(target);historyCurrent=target;
            Revision++;IntegratedDevToolsRuntime.Sync(this);Status="DevTools redo";return true;
        }
        return false;
    }

    public void Touch(bool recordUndo=true)
    {
        Revision++;IntegratedDevToolsRuntime.Sync(this);
        if(recordUndo)RecordHistoryMutation();else ResetUndoHistoryBaseline();
    }

    public void MarkRegionKitMorePalettesEdited()=>RegionKitMorePalettesLiveOverride=true;

    public void PreserveRegionKitMorePaletteStateForDisable()
    {
        var ci=CultureInfo.InvariantCulture;regionKitMorePaletteRawLines.Clear();
        for(int mi=0;mi<RegionKitMorePalettes.Count;mi++)
        {
            var more=RegionKitMorePalettes[mi];if(more==null)break;
            string line="MorePalette"+mi.ToString(ci)+": "+more.Palette.ToString(ci);
            if(more.FadeAmounts!=null&&more.FadeAmounts.Length>0)line+=", "+string.Join(", ",more.FadeAmounts.Select(v=>v.ToString(ci)));
            regionKitMorePaletteRawLines.Add(line);
        }
    }

    public bool LoadSettingsTxt(string path,bool resetHistory=true,DevRoomSettings resolvedBase=null,bool preserveExisting=false)
    {
        try
        {
            // RoomSettings.Load starts from Reset()/the room parent, not from whichever room or
            // timeline happened to be open in DevTools before it. The standalone state must do
            // the same or a sparse campaign-specific file would accidentally inherit scalar
            // values / TemplateName from the previously selected campaign.
            // The file stores room-local overrides, while the UI shows effective values after
            // template inheritance. Start from the caller-provided resolved room state when we
            // have it, then overlay only the keys authored by this settings file.
            if(!preserveExisting)
            {
                Room=resolvedBase!=null?CloneHistoryRoom(resolvedBase):new DevRoomSettings();TemplateName="NONE";
                roomAuthoredKeys.Clear();roomTemplateDirectiveExplicit=false;
                Effects.Clear();Objects.Clear();Sounds.Clear();Triggers.Clear();UnknownLines.Clear();RegionKitMorePalettes.Clear();regionKitMorePaletteRawLines.Clear();RegionKitMorePalettesLiveOverride=false;
            }
            // preserveExisting is the editor-only campaign overlay workflow. The current live
            // campaign remains the base, then every authored value from the destination campaign
            // is applied on top. Objects/effects/sounds/triggers are additive with exact-record
            // dedupe, so anything the user already deleted stays deleted unless the destination
            // campaign explicitly contains that record again.
            string[] lines=File.ReadAllLines(path);
            SettingsPath=path; var ci=CultureInfo.InvariantCulture;
            foreach(string rawLine in lines)
            {
                if(string.IsNullOrWhiteSpace(rawLine))continue;
                int k=rawLine.IndexOf(": ",StringComparison.Ordinal); if(k<0){UnknownLines.Add(rawLine);continue;}
                string key=rawLine[..k], val=rawLine[(k+2)..];
                bool f(string x,out float v)=>float.TryParse(x,NumberStyles.Any,ci,out v);
                bool i(string x,out int v)=>int.TryParse(x,NumberStyles.Any,ci,out v);
                switch(key)
                {
                    case "Template":TemplateName=val;roomTemplateDirectiveExplicit=true;break;
                    case "DangerType":roomAuthoredKeys.Add(key);Room.DangerType=val;break;
                    case "CeilingDrips":roomAuthoredKeys.Add("CeilingDrips");if(f(val,out var cd))Room.CeilingDrips=cd;break; case "RainIntensity":roomAuthoredKeys.Add("RainIntensity");if(f(val,out var ri))Room.RainIntensity=ri;break;
                    case "RumbleIntensity":roomAuthoredKeys.Add("RumbleIntensity");if(f(val,out var ru))Room.RumbleIntensity=ru;break; case "WaveSpeed":roomAuthoredKeys.Add("WaveSpeed");if(f(val,out var ws))Room.WaveSpeed=ws;break;
                    case "WaveLength":roomAuthoredKeys.Add("WaveLength");if(f(val,out var wl))Room.WaveLength=wl;break; case "WaveAmplitude":roomAuthoredKeys.Add("WaveAmplitude");if(f(val,out var wa))Room.WaveAmplitude=wa;break;
                    case "SecondWaveLength":roomAuthoredKeys.Add("SecondWaveLength");if(f(val,out var swl))Room.SecondWaveLength=swl;break; case "SecondWaveAmplitude":roomAuthoredKeys.Add("SecondWaveAmplitude");if(f(val,out var swa))Room.SecondWaveAmplitude=swa;break;
                    case "Clouds":roomAuthoredKeys.Add("Clouds");if(f(val,out var cl))Room.Clouds=cl;break; case "Grime":roomAuthoredKeys.Add("Grime");if(f(val,out var gr))Room.Grime=gr;break;
                    case "RandomItemDensity":roomAuthoredKeys.Add("RandomItemDensity");if(f(val,out var rid))Room.RandomObjsDens=rid;break; case "RandomItemSpearChance":roomAuthoredKeys.Add("RandomItemSpearChance");if(f(val,out var ris))Room.RandomObjsSpearChance=ris;break;
                    case "WaterReflectionAlpha":roomAuthoredKeys.Add("WaterReflectionAlpha");if(f(val,out var wr))Room.WaterReflectionAlpha=wr;break; case "BkgDroneVolume":roomAuthoredKeys.Add("BkgDroneVolume");if(f(val,out var bd))Room.BkgDroneVolume=bd;break; case "BkgDroneNoThreatVolume":roomAuthoredKeys.Add("BkgDroneNoThreatVolume");if(f(val,out var bdn))Room.BkgDroneNoThreatVolume=bdn;break; case "Palette":roomAuthoredKeys.Add("Palette");if(i(val,out var pa))Room.Palette=pa;break;
                    case "EffectColorA":roomAuthoredKeys.Add("EffectColorA");if(i(val,out var ea))Room.EffectColorA=ea;break; case "EffectColorB":roomAuthoredKeys.Add("EffectColorB");if(i(val,out var eb))Room.EffectColorB=eb;break;
                    case "TerrainLight":roomAuthoredKeys.Add("TerrainLight");if(f(val,out var tl))Room.TerrainLight=tl;break; case "TerrainStainAmount":roomAuthoredKeys.Add("TerrainStainAmount");if(f(val,out var tsa))Room.TerrainStainAmount=tsa;break;
                    case "TerrainStainBrightness":roomAuthoredKeys.Add("TerrainStainBrightness");if(f(val,out var tsb))Room.TerrainStainBrightness=tsb;break; case "TerrainStainHeight":roomAuthoredKeys.Add("TerrainStainHeight");if(f(val,out var tsh))Room.TerrainStainHeight=tsh;break;
                    case "TerrainWaves":roomAuthoredKeys.Add("TerrainWaves");if(f(val,out var tw))Room.TerrainWaves=tw;break; case "TerrainEdgeRadius":roomAuthoredKeys.Add("TerrainEdgeRadius");if(f(val,out var ter))Room.TerrainEdgeRadius=ter;break;
                    case "TerrainGooHeight":roomAuthoredKeys.Add("TerrainGooHeight");if(f(val,out var tgh))Room.TerrainGooHeight=tgh;break; case "TerrainGrain":roomAuthoredKeys.Add("TerrainGrain");if(f(val,out var tg))Room.TerrainGrain=tg;break;
                    case "TerrainDepth":roomAuthoredKeys.Add("TerrainDepth");if(f(val,out var td))Room.TerrainDepth=td;break; case "TerrainSkyFade":roomAuthoredKeys.Add("TerrainSkyFade");if(f(val,out var tsf))Room.TerrainSkyFade=tsf;break;
                    case "TerrainPalette":roomAuthoredKeys.Add("TerrainPalette");Room.TerrainPalette=val;break; case "RoomSpecificScriptActive":roomAuthoredKeys.Add("RoomSpecificScriptActive");Room.RoomSpecificScript=true;break; case "WetTerrain":roomAuthoredKeys.Add("WetTerrain");Room.WetTerrain=false;break;
                    case "FadePalette":roomAuthoredKeys.Add("FadePalette");ParseFade(val,false);break; case "TerrainFadePalette":roomAuthoredKeys.Add("TerrainFadePalette");ParseFade(val,true);break;
                    case "Effects":foreach(string rec in SplitRecords(val))if(!string.IsNullOrWhiteSpace(rec))Effects.Add(ParseEffect(rec));break;
                    case "PlacedObjects":foreach(string rec in SplitRecords(val))if(!string.IsNullOrWhiteSpace(rec))Objects.Add(ParseObject(rec));break;
                    case "AmbientSounds":foreach(string rec in SplitRecords(val))if(!string.IsNullOrWhiteSpace(rec))Sounds.Add(ParseSound(rec));break;
                    case "Triggers":foreach(string rec in SplitRecords(val))if(!string.IsNullOrWhiteSpace(rec))Triggers.Add(ParseTrigger(rec));break;
                    default:
                    {
                        const string morePalettePrefix="MorePalette";
                        if(key.StartsWith(morePalettePrefix,StringComparison.OrdinalIgnoreCase)&&key.Length>morePalettePrefix.Length&&int.TryParse(key.Substring(morePalettePrefix.Length),NumberStyles.Integer,ci,out int moreIndex)&&moreIndex>=0)
                        {
                            // Preserve the exact source line regardless of the preference state. Turning
                            // RegionKit support off must never erase mod-authored room data on save.
                            regionKitMorePaletteRawLines.Add(rawLine);
                            string[] parts=val.Split(',');
                            if(parts.Length>0&&int.TryParse(parts[0].Trim(),NumberStyles.Integer,ci,out int morePalette))
                            {
                                while(RegionKitMorePalettes.Count<=moreIndex)RegionKitMorePalettes.Add(null);
                                float[] amounts=new float[Math.Max(0,parts.Length-1)];
                                for(int mi=1;mi<parts.Length;mi++)amounts[mi-1]=float.TryParse(parts[mi].Trim(),NumberStyles.Any,ci,out float mv)?Math.Clamp(mv,0f,1f):0f;
                                RegionKitMorePalettes[moreIndex]=new RegionKitFadePaletteState{Palette=morePalette,FadeAmounts=amounts};
                            }
                        }
                        else UnknownLines.Add(rawLine);
                        break;
                    }
                }
            }
            if(preserveExisting)
            {
                // Destination campaign data is applied over the surviving live state. Keep exact
                // duplicates out so rapidly stepping through timelines does not multiply records.
                void Dedup<T>(List<T> list,Func<T,string> key)
                {
                    var seen=new HashSet<string>(StringComparer.Ordinal);
                    for(int di=0;di<list.Count;)
                    {
                        if(seen.Add(key(list[di])??string.Empty)){di++;continue;}
                        list.RemoveAt(di);
                    }
                }
                Dedup(Effects,SerializeEffect);Dedup(Objects,SerializeObject);Dedup(Sounds,SerializeSound);Dedup(Triggers,SerializeTrigger);
                if(UnknownLines.Count>1)
                {
                    var seenUnknown=new HashSet<string>(StringComparer.Ordinal);
                    for(int ui=0;ui<UnknownLines.Count;)
                    {
                        if(seenUnknown.Add(UnknownLines[ui]??string.Empty)){ui++;continue;}
                        UnknownLines.RemoveAt(ui);
                    }
                }
            }
            CollapseWaterFluxEffects();
            roomSaveBaseline=CloneHistoryRoom(Room);roomSaveBaselineTemplate=TemplateName??"NONE";
            Status=$"Loaded DevTools settings{(preserveExisting?" overlay":"")}: {Path.GetFileName(path)} - {Effects.Count} effects, {Objects.Count} objects, {Sounds.Count} sounds, {Triggers.Count} triggers";
            Revision++;IntegratedDevToolsRuntime.Sync(this);if(resetHistory)ResetUndoHistoryBaseline();return true;
        }
        catch(Exception ex){Status="DevTools settings load failed: "+ex.Message;return false;}
    }

    public bool SaveSettingsTxt(string path=null)
    {
        try
        {
            path??=SettingsPath;if(string.IsNullOrWhiteSpace(path))throw new InvalidOperationException("No settings TXT path selected");
            var ci=CultureInfo.InvariantCulture;string F(float v)=>v.ToString(ci);var L=new List<string>();
            // Commit authored DevTools data before serialization. Vanilla representations write
            // handle-derived fields back every Refresh(); WeaverSpot in particular normalizes its
            // direction handle to the fixed 460px body length even if the user never drags again.
            foreach(var obj in Objects)CommitObjectData(obj);

            bool FEq(float a,float b)=>MathF.Abs(a-b)<=0.000001f;
            bool Changed(string key)
            {
                DevRoomSettings b=roomSaveBaseline??new DevRoomSettings();
                return key switch
                {
                    "DangerType"=>!string.Equals(Room.DangerType,b.DangerType,StringComparison.Ordinal),
                    "CeilingDrips"=>!FEq(Room.CeilingDrips,b.CeilingDrips),
                    "RainIntensity"=>!FEq(Room.RainIntensity,b.RainIntensity),
                    "RumbleIntensity"=>!FEq(Room.RumbleIntensity,b.RumbleIntensity),
                    "WaveSpeed"=>!FEq(Room.WaveSpeed,b.WaveSpeed),
                    "WaveLength"=>!FEq(Room.WaveLength,b.WaveLength),
                    "WaveAmplitude"=>!FEq(Room.WaveAmplitude,b.WaveAmplitude),
                    "SecondWaveLength"=>!FEq(Room.SecondWaveLength,b.SecondWaveLength),
                    "SecondWaveAmplitude"=>!FEq(Room.SecondWaveAmplitude,b.SecondWaveAmplitude),
                    "Clouds"=>!FEq(Room.Clouds,b.Clouds),
                    "Grime"=>!FEq(Room.Grime,b.Grime),
                    "RandomItemDensity"=>!FEq(Room.RandomObjsDens,b.RandomObjsDens),
                    "RandomItemSpearChance"=>!FEq(Room.RandomObjsSpearChance,b.RandomObjsSpearChance),
                    "WaterReflectionAlpha"=>!FEq(Room.WaterReflectionAlpha,b.WaterReflectionAlpha),
                    "BkgDroneVolume"=>!FEq(Room.BkgDroneVolume,b.BkgDroneVolume),
                    "BkgDroneNoThreatVolume"=>!FEq(Room.BkgDroneNoThreatVolume,b.BkgDroneNoThreatVolume),
                    "Palette"=>Room.Palette!=b.Palette,
                    "EffectColorA"=>Room.EffectColorA!=b.EffectColorA,
                    "EffectColorB"=>Room.EffectColorB!=b.EffectColorB,
                    "TerrainLight"=>!FEq(Room.TerrainLight,b.TerrainLight),
                    "TerrainStainAmount"=>!FEq(Room.TerrainStainAmount,b.TerrainStainAmount),
                    "TerrainStainBrightness"=>!FEq(Room.TerrainStainBrightness,b.TerrainStainBrightness),
                    "TerrainStainHeight"=>!FEq(Room.TerrainStainHeight,b.TerrainStainHeight),
                    "TerrainWaves"=>!FEq(Room.TerrainWaves,b.TerrainWaves),
                    "TerrainEdgeRadius"=>!FEq(Room.TerrainEdgeRadius,b.TerrainEdgeRadius),
                    "TerrainGooHeight"=>!FEq(Room.TerrainGooHeight,b.TerrainGooHeight),
                    "TerrainGrain"=>!FEq(Room.TerrainGrain,b.TerrainGrain),
                    "TerrainDepth"=>!FEq(Room.TerrainDepth,b.TerrainDepth),
                    "TerrainSkyFade"=>!FEq(Room.TerrainSkyFade,b.TerrainSkyFade),
                    "TerrainPalette"=>!string.Equals(Room.TerrainPalette,b.TerrainPalette,StringComparison.Ordinal),
                    _=>false
                };
            }
            bool Put(string key)=>roomAuthoredKeys.Contains(key)||Changed(key);
            void Add(string key,string value){if(Put(key))L.Add(key+": "+value);}

            // Preserve the source parent literally. Vanilla omits Template for the first region
            // template, but an explicit Template:NONE is meaningful and MUST stay explicit.
            // Never guess that an existing Template directive was editor noise.
            bool templateChanged=!string.Equals(TemplateName??"NONE",roomSaveBaselineTemplate??"NONE",StringComparison.OrdinalIgnoreCase);
            if(roomTemplateDirectiveExplicit||templateChanged)
            {
                string tn=string.IsNullOrWhiteSpace(TemplateName)?"NONE":TemplateName.Trim();
                L.Add("Template: "+tn);
            }

            Add("DangerType",Room.DangerType);
            Add("CeilingDrips",F(Room.CeilingDrips));Add("RainIntensity",F(Room.RainIntensity));Add("RumbleIntensity",F(Room.RumbleIntensity));
            Add("WaveSpeed",F(Room.WaveSpeed));Add("WaveLength",F(Room.WaveLength));Add("WaveAmplitude",F(Room.WaveAmplitude));Add("SecondWaveLength",F(Room.SecondWaveLength));Add("SecondWaveAmplitude",F(Room.SecondWaveAmplitude));
            Add("Clouds",F(Room.Clouds));Add("Grime",F(Room.Grime));Add("RandomItemDensity",F(Room.RandomObjsDens));Add("RandomItemSpearChance",F(Room.RandomObjsSpearChance));Add("WaterReflectionAlpha",F(Room.WaterReflectionAlpha));Add("BkgDroneVolume",F(Room.BkgDroneVolume));Add("BkgDroneNoThreatVolume",F(Room.BkgDroneNoThreatVolume));
            Add("Palette",Room.Palette.ToString(ci));Add("EffectColorA",Room.EffectColorA.ToString(ci));Add("EffectColorB",Room.EffectColorB.ToString(ci));
            Add("TerrainLight",F(Room.TerrainLight));Add("TerrainStainAmount",F(Room.TerrainStainAmount));Add("TerrainStainBrightness",F(Room.TerrainStainBrightness));Add("TerrainStainHeight",F(Room.TerrainStainHeight));Add("TerrainWaves",F(Room.TerrainWaves));Add("TerrainEdgeRadius",F(Room.TerrainEdgeRadius));Add("TerrainGooHeight",F(Room.TerrainGooHeight));Add("TerrainGrain",F(Room.TerrainGrain));Add("TerrainDepth",F(Room.TerrainDepth));Add("TerrainSkyFade",F(Room.TerrainSkyFade));Add("TerrainPalette",Room.TerrainPalette);
            if(!string.IsNullOrWhiteSpace(Room.TerrainFadePalette)&&!Room.TerrainFadePalette.Equals("NO PALETTE",StringComparison.OrdinalIgnoreCase))L.Add("TerrainFadePalette: "+Room.TerrainFadePalette+(Room.TerrainFadeAmounts?.Length>0?", "+string.Join(", ",Room.TerrainFadeAmounts.Select(F)):""));
            if(Effects.Count>0)L.Add("Effects: "+string.Join(", ",ExpandEffectsForSerialization().Select(SerializeEffect))+", ");
            if(Objects.Count>0)L.Add("PlacedObjects: "+string.Join(", ",Objects.Select(SerializeObject))+", ");
            if(Sounds.Count>0)L.Add("AmbientSounds: "+string.Join(", ",Sounds.Select(SerializeSound))+", ");
            if(Triggers.Count>0)L.Add("Triggers: "+string.Join(", ",Triggers.Select(SerializeTrigger))+", ");
            if(Room.FadePalette>=0){var fades=Room.FadeAmounts??Array.Empty<float>();L.Add("FadePalette: "+Room.FadePalette.ToString(ci)+(fades.Length>0?", "+string.Join(", ",fades.Select(F)):", "+F(Room.FadeAmount)));}
            if(Room.RoomSpecificScript)L.Add("RoomSpecificScriptActive: ON");if(!Room.WetTerrain)L.Add("WetTerrain: OFF");
            List<string> regionKitLines;
            if(RexModSupport.RegionKitEnabled)
            {
                regionKitLines=new List<string>();
                // RegionKit's own GetAllFades()/save path is contiguous from MorePalette0. Stop at
                // the first missing slot instead of inventing semantics for sparse external data.
                for(int mi=0;mi<RegionKitMorePalettes.Count;mi++)
                {
                    var more=RegionKitMorePalettes[mi];if(more==null)break;
                    var amounts=more.FadeAmounts??Array.Empty<float>();
                    regionKitLines.Add("MorePalette"+mi.ToString(ci)+": "+more.Palette.ToString(ci)+(amounts.Length>0?", "+string.Join(", ",amounts.Select(F)):string.Empty));
                }
            }
            else regionKitLines=new List<string>(regionKitMorePaletteRawLines);
            L.AddRange(regionKitLines);
            L.AddRange(UnknownLines);
            File.WriteAllLines(path,L);SettingsPath=path;
            if(RexModSupport.RegionKitEnabled){regionKitMorePaletteRawLines.Clear();regionKitMorePaletteRawLines.AddRange(regionKitLines);}
            roomAuthoredKeys.Clear();
            foreach(string line in L)
            {
                int colon=line.IndexOf(':');if(colon<=0)continue;
                string key=line[..colon];
                if(!key.Equals("Template",StringComparison.OrdinalIgnoreCase)&&
                   !key.Equals("Effects",StringComparison.OrdinalIgnoreCase)&&
                   !key.Equals("PlacedObjects",StringComparison.OrdinalIgnoreCase)&&
                   !key.Equals("AmbientSounds",StringComparison.OrdinalIgnoreCase)&&
                   !key.Equals("Triggers",StringComparison.OrdinalIgnoreCase)&&
                   !key.StartsWith("MorePalette",StringComparison.OrdinalIgnoreCase))
                    roomAuthoredKeys.Add(key);
            }
            roomTemplateDirectiveExplicit=L.Any(x=>x.StartsWith("Template: ",StringComparison.OrdinalIgnoreCase));
            roomSaveBaseline=CloneHistoryRoom(Room);roomSaveBaselineTemplate=TemplateName??"NONE";
            Status="Saved DevTools settings: "+path;return true;
        }
        catch(Exception ex){Status="DevTools settings save failed: "+ex.Message;return false;}
    }

    private static readonly string[] WaterFluxVanillaTypes=
    {
        "WaterFluxFrequency","WaterFluxMinLevel","WaterFluxMaxLevel","WaterFluxMinDelay",
        "WaterFluxMaxDelay","WaterFluxSpeed","WaterFluxOffset","WaterFluxRumble"
    };

    // RVE UI convenience only: Rain World itself stores these as eight independent one-slider
    // RoomEffect records. Collapse on load and expand on save so disk format stays vanilla.
    private void CollapseWaterFluxEffects()
    {
        var found=new EffectInstance[WaterFluxVanillaTypes.Length];
        Vector2 panel=new(80,80);bool any=false;
        for(int i=0;i<WaterFluxVanillaTypes.Length;i++)
        {
            found[i]=Effects.FirstOrDefault(e=>e.Type.Equals(WaterFluxVanillaTypes[i],StringComparison.OrdinalIgnoreCase));
            if(found[i]!=null){any=true;panel=found[i].PanelPos;}
        }
        var legacyMeta=Effects.FirstOrDefault(e=>e.Type.Equals("WaterFlux",StringComparison.OrdinalIgnoreCase));
        if(legacyMeta!=null){any=true;panel=legacyMeta.PanelPos;}
        if(!any)return;
        float[] values=new float[WaterFluxVanillaTypes.Length];
        if(legacyMeta!=null)
        {
            values[0]=legacyMeta.Amount;
            for(int i=1;i<values.Length;i++)values[i]=legacyMeta.ExtraAmounts!=null&&i-1<legacyMeta.ExtraAmounts.Length?legacyMeta.ExtraAmounts[i-1]:0f;
        }
        for(int i=0;i<found.Length;i++)if(found[i]!=null)values[i]=found[i].Amount;
        Effects.RemoveAll(e=>e.Type.Equals("WaterFlux",StringComparison.OrdinalIgnoreCase)||WaterFluxVanillaTypes.Any(t=>e.Type.Equals(t,StringComparison.OrdinalIgnoreCase)));
        Effects.Add(new EffectInstance{Type="WaterFlux",Amount=values[0],ExtraAmounts=values.Skip(1).ToArray(),PanelPos=panel,Open=true});
    }

    private IEnumerable<EffectInstance> ExpandEffectsForSerialization()
    {
        foreach(var e in Effects)
        {
            if(!e.Type.Equals("WaterFlux",StringComparison.OrdinalIgnoreCase)){yield return e;continue;}
            for(int i=0;i<WaterFluxVanillaTypes.Length;i++)
            {
                float v=i==0?e.Amount:(e.ExtraAmounts!=null&&i-1<e.ExtraAmounts.Length?e.ExtraAmounts[i-1]:0f);
                yield return new EffectInstance{Type=WaterFluxVanillaTypes[i],Amount=v,PanelPos=e.PanelPos,ExtraAmounts=Array.Empty<float>(),Open=false};
            }
        }
    }

    private void ParseFade(string val,bool terrain){var a=val.Split(',').Select(x=>x.Trim()).ToArray();if(a.Length==0)return;if(terrain){Room.TerrainFadePalette=a[0];Room.TerrainFadeAmounts=a.Skip(1).Select(x=>float.TryParse(x,NumberStyles.Any,CultureInfo.InvariantCulture,out var f)?f:0f).ToArray();}else{if(int.TryParse(a[0],out var p))Room.FadePalette=p;Room.FadeAmounts=a.Skip(1).Select(x=>float.TryParse(x,NumberStyles.Any,CultureInfo.InvariantCulture,out var f)?Math.Clamp(f,0f,1f):0f).ToArray();Room.FadeAmount=Room.FadeAmounts.Length>0?Room.FadeAmounts[0]:0f;}}
    private static IEnumerable<string> SplitRecords(string val)=>val.Split(new[]{", "},StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim().TrimEnd(','));
    private static string CanonicalEffectType(string type)
    {
        if(string.IsNullOrWhiteSpace(type))return type??"";
        return type.Trim() switch
        {
            "Salt Flakes"=>"SaltFlakes",
            "Outer Rim View"=>"OuterRimView",
            "Inner Outer Rim View"=>"InnerOuterRimView",
            "Ancient Urban View"=>"AncientUrbanView",
            "Sentient Rot Spores"=>"SentientRotParticles",
            "Ripple Settings"=>"RippleSettings",
            _=>type.Trim()
        };
    }
    private static string DisplayEffectType(string type)
    {
        if(string.IsNullOrWhiteSpace(type))return type??"";
        return type.Trim() switch
        {
            "SaltFlakes"=>"Salt Flakes",
            "OuterRimView"=>"Outer Rim View",
            "InnerOuterRimView"=>"Inner Outer Rim View",
            "AncientUrbanView"=>"Ancient Urban View",
            "SentientRotParticles"=>"Sentient Rot Spores",
            "RippleSettings"=>"Ripple Settings",
            _=>type.Trim()
        };
    }
    private static bool IsRippleSettingsType(string type)=>CanonicalEffectType(type).Equals("RippleSettings",StringComparison.OrdinalIgnoreCase);
    private static EffectInstance ParseEffect(string rec)
    {
        var parts=rec.Split('-');var e=new EffectInstance{Raw=rec};if(parts.Length==0)return e;
        e.Type=DisplayEffectType(parts[0]);
        if(IsRippleSettingsType(e.Type))
        {
            // Watcher.RippleEffectSettings.FromString: type, amount, panelX, panelY,
            // timeline, region, room, trailAmount, screenMap, palette, paletteAmount.
            float F(int i,float d=0f)=>parts.Length>i&&float.TryParse(parts[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
            int I(int i,int d=0)=>parts.Length>i&&int.TryParse(parts[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
            string N(int i)=>parts.Length>i&&!parts[i].Equals("NULL",StringComparison.OrdinalIgnoreCase)?parts[i]:null;
            e.Amount=F(1);e.PanelPos=new Vector2(F(2,80),F(3,80));e.RippleDestTimeline=N(4);e.RippleDestRegion=N(5);e.RippleDestRoom=N(6);e.RippleTrailAmount=F(7);
            if(parts.Length>8&&!string.IsNullOrWhiteSpace(parts[8]))e.RippleScreenMap=parts[8].Split('.',StringSplitOptions.RemoveEmptyEntries).Select(x=>int.TryParse(x,NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:0).ToArray();
            e.RipplePalette=I(9);e.RipplePaletteAmount=F(10);return e;
        }
        if(parts.Length>1){var nums=parts[1].Split(',');if(nums.Length>0)float.TryParse(nums[0],NumberStyles.Any,CultureInfo.InvariantCulture,out e.Amount);if(nums.Length>1)e.ExtraAmounts=nums.Skip(1).Select(x=>float.TryParse(x,NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:0).ToArray();}
        if(parts.Length>3){float.TryParse(parts[^2],NumberStyles.Any,CultureInfo.InvariantCulture,out e.PanelPos.X);float.TryParse(parts[^1],NumberStyles.Any,CultureInfo.InvariantCulture,out e.PanelPos.Y);}return e;
    }
    private static string SerializeEffect(EffectInstance e)
    {
        string type=CanonicalEffectType(e.Type);
        string F(float v)=>v.ToString(CultureInfo.InvariantCulture);
        if(IsRippleSettingsType(type))
        {
            string N(string v)=>string.IsNullOrWhiteSpace(v)?"NULL":v;
            string map=e.RippleScreenMap==null?"":string.Join(".",e.RippleScreenMap);
            return $"{type}-{F(e.Amount)}-{F(e.PanelPos.X)}-{F(e.PanelPos.Y)}-{N(e.RippleDestTimeline)}-{N(e.RippleDestRegion)}-{N(e.RippleDestRoom)}-{F(e.RippleTrailAmount)}-{map}-{e.RipplePalette.ToString(CultureInfo.InvariantCulture)}-{F(e.RipplePaletteAmount)}";
        }
        string amounts=F(e.Amount)+(e.ExtraAmounts?.Length>0?","+string.Join(",",e.ExtraAmounts.Select(F)):"");return $"{type}-{amounts}-{F(e.PanelPos.X)}-{F(e.PanelPos.Y)}";
    }
    // Rain World stores PlacedObject.pos in _settings.txt directly in room/world coordinates.
    // PlacedObjectRepresentation only subtracts/adds RoomCamera.pos while drawing/dragging the
    // DevUI handle on screen; that camera transform is NOT part of PlacedObject.ToString()/FromString().
    // RVE's ObjectInstance.Pos is already room/world space, so the settings boundary must be identity.
    private static ObjectInstance ParseObject(string rec)
    {
        var p=rec.Split(new[]{"><"},StringSplitOptions.None);var o=new ObjectInstance{Raw=rec};
        if(p.Length>0)o.Type=p[0];
        if(p.Length>2)
        {
            float.TryParse(p[1],NumberStyles.Any,CultureInfo.InvariantCulture,out o.Pos.X);
            float.TryParse(p[2],NumberStyles.Any,CultureInfo.InvariantCulture,out o.Pos.Y);
        }
        if(p.Length>3)o.RawData=string.Join("><",p.Skip(3));
        DecodeObjectDataStatic(o);return o;
    }

    public void InitializeNewObject(ObjectInstance o)
    {
        if(o==null)return;
        var def=VanillaPlacedObjectManifest.Get(o.Type);
        o.DataClass=def.DataClass;o.Representation=def.Representation;
        if(def.Fields.Length>0)
        {
            int max=def.Fields.Max(f=>f.Index);
            string[] tok=new string[max+1];
            foreach(var f in def.Fields)tok[f.Index]=f.DefaultValue??"";
            for(int i=0;i<tok.Length;i++)tok[i]??="";
            // PlacedObject representations with their own Data.pos (TerrainGrassPatch and several Watcher
            // decorations) synchronize it from PlacedObject.pos in Refresh(). Do the same on creation so
            // the very first runtime frame cannot see the Data ctor's stale 0,0.
            int pxi=Array.FindIndex(def.Fields,f=>f.Name.Equals("pos.x",StringComparison.OrdinalIgnoreCase));
            int pyi=Array.FindIndex(def.Fields,f=>f.Name.Equals("pos.y",StringComparison.OrdinalIgnoreCase));
            if(pxi>=0&&pyi>=0){tok[pxi]=o.Pos.X.ToString(CultureInfo.InvariantCulture);tok[pyi]=o.Pos.Y.ToString(CultureInfo.InvariantCulture);}
            if(o.Type.Equals("WarpPoint",StringComparison.OrdinalIgnoreCase)){int ui=Array.FindIndex(def.Fields,f=>f.Name.Equals("uuidPair",StringComparison.OrdinalIgnoreCase));if(ui>=0)tok[ui]=Guid.NewGuid().ToString();}
            // PlacedObject.ScavengerOutpostData constructor seeds these three values with a fresh
            // System.Random. The generated manifest can only carry static defaults, so reproduce
            // the constructor here when the object is actually created.
            if(o.Type.Equals("ScavengerOutpost",StringComparison.OrdinalIgnoreCase))
            {
                var random=new Random();
                int di=Array.FindIndex(def.Fields,f=>f.Name.Equals("direction",StringComparison.OrdinalIgnoreCase));
                int si=Array.FindIndex(def.Fields,f=>f.Name.Equals("skullSeed",StringComparison.OrdinalIgnoreCase));
                int pi=Array.FindIndex(def.Fields,f=>f.Name.Equals("pearlsSeed",StringComparison.OrdinalIgnoreCase));
                if(di>=0)tok[di]=((float)random.NextDouble()).ToString(CultureInfo.InvariantCulture);
                if(si>=0)tok[si]=random.Next(0,101).ToString(CultureInfo.InvariantCulture);
                if(pi>=0)tok[pi]=random.Next(0,101).ToString(CultureInfo.InvariantCulture);
            }
            o.RawData=string.Join("~",tok);
            DecodeObjectDataStatic(o);
            Touch();
            return;
        }

        // LocalTerrainData ctor creates a real default BezierSpline even though the generated
        // manifest has no flat fields. Preserve that exact PlacedObject.Data default string.
        if(o.Type.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase))
            o.RawData="100~100^0~0^100~100^-100~";
        else if(o.Type.Equals("SpawnMigrationStream",StringComparison.OrdinalIgnoreCase))
            o.RawData="100^0~0^100~100^100~~70~100~120~RippleSpawn";
        // Exact base families from PlacedObject.GenerateEmptyData / ObjectsPage.CreateObjRep.
        // Objects without serialized Data intentionally keep an empty Data string.
        else if(VanillaDevToolsCatalog.QuadObjects.Contains(o.Type))
            o.RawData="0~40~40~40~40~0";
        else if(VanillaDevToolsCatalog.ResizableObjects.Contains(o.Type))
            o.RawData="0~100";
        else if(VanillaDevToolsCatalog.GridRectObjects.Contains(o.Type))
            o.RawData="40~40";
        DecodeObjectDataStatic(o);Touch();
    }

    public void DecodeObjectData(ObjectInstance o){DecodeObjectDataStatic(o);}

    private static void DecodeObjectDataStatic(ObjectInstance o)
    {
        if(o==null)return;
        o.HasPrimaryHandle=false;o.PrimaryTokenX=o.PrimaryTokenY=-1;
        o.Handles=Array.Empty<Vector2>();o.HandleNames=Array.Empty<string>();
        o.HandleTokenX=Array.Empty<int>();o.HandleTokenY=Array.Empty<int>();

        var def=VanillaPlacedObjectManifest.Get(o.Type);
        o.DataClass=def.DataClass;o.Representation=def.Representation;
        string[] tok=(o.RawData??"").Split('~');
        bool F(int i,out float v){v=0;return i>=0&&i<tok.Length&&float.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out v);}

        // Build vector pairs directly from Data.FromString() token assignments generated from
        // Assembly-CSharp. This covers inherited Resizable/Quad/GridRect data and special
        // representations such as LightningMachine start/end points without type-by-type code.
        var byName=def.Fields.ToDictionary(f=>f.Name,f=>f,StringComparer.OrdinalIgnoreCase);
        var handles=new List<Vector2>();var names=new List<string>();var xs=new List<int>();var ys=new List<int>();
        foreach(var fx in def.Fields)
        {
            if(!fx.Name.EndsWith(".x",StringComparison.OrdinalIgnoreCase))continue;
            string prefix=fx.Name[..^2];
            if(!byName.TryGetValue(prefix+".y",out var fy))continue;
            if(!F(fx.Index,out var x)||!F(fy.Index,out var y))continue;

            if(prefix.Equals("panelPos",StringComparison.OrdinalIgnoreCase))
            {
                o.PanelPos=new Vector2(x,y);continue;
            }

            if(prefix.Equals("handlePos",StringComparison.OrdinalIgnoreCase))
            {
                o.Handle=new Vector2(x,y);o.Radius=o.Handle.Length();o.HasPrimaryHandle=true;
                o.PrimaryTokenX=fx.Index;o.PrimaryTokenY=fy.Index;continue;
            }

            // Futile/DevUI area/control vectors are stored relative to pObj.pos. They get a draggable
            // circle exactly like the original PositionedDevUINode handles.
            if(VanillaObjectGizmoManifest.IsSpecialVectorHandle(o.Type,prefix))
            {
                Vector2 hp=new Vector2(x,y);
                // UrbanCandlePlacer's brush Handle is a child of ObjectsPage, not of the placed-object
                // representation. Its serialized brushHandlePos is therefore room/world absolute.
                // Store it relative internally so the shared viewport transform still lands on the exact point.
                if(o.Type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase)&&prefix.Equals("brushHandlePos",StringComparison.OrdinalIgnoreCase))hp-=o.Pos;
                handles.Add(hp);names.Add(prefix);xs.Add(fx.Index);ys.Add(fy.Index);
            }
        }
        // Specialized DevUI handles whose position is derived from scalar Data rather than a serialized Vector2.
        // TokenY == -2 marks a derived scalar handle; CommitObjectData applies the exact inverse transform.
        void AddDerived(string name,Vector2 pos,int token){handles.Add(pos);names.Add(name);xs.Add(token);ys.Add(-2);}
        int FieldIndex(string name)=>def.Fields.FirstOrDefault(f=>f.Name.Equals(name,StringComparison.OrdinalIgnoreCase))?.Index??-1;
        float Scalar(string name,float fallback=0f){int fi=FieldIndex(name);return F(fi,out var v)?v:fallback;}
        if(o.Type.Equals("TerrainHandle",StringComparison.OrdinalIgnoreCase))
            AddDerived("backHeight",new Vector2(0,Scalar("backHeight",20f)),FieldIndex("backHeight"));
        else if(o.Type.Equals("SuperSlope",StringComparison.OrdinalIgnoreCase))
            AddDerived("bottom",new Vector2(0,-Scalar("bottom",20f)),FieldIndex("bottom"));
        else if(o.Type.Equals("WaterCurrent",StringComparison.OrdinalIgnoreCase) && o.HasPrimaryHandle)
        {
            Vector2 dir=o.Handle.LengthSquared()>0.0001f?Vector2.Normalize(o.Handle):Vector2.UnitY;
            Vector2 perp=new Vector2(-dir.Y,dir.X);
            AddDerived("width",perp*(Scalar("width",100f)*0.5f),FieldIndex("width"));
            AddDerived("velocity",o.Handle*0.5f+dir*Scalar("velocity",20f),FieldIndex("velocity"));
        }
        else if(o.Type.Equals("FluxWaterfall",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("FluxDrain",StringComparison.OrdinalIgnoreCase))
            AddDerived("width",new Vector2(Math.Max(1f,Scalar("width",3f))*20f,0f),FieldIndex("width"));
        else if(o.Type.Equals("AirPocket",StringComparison.OrdinalIgnoreCase))
            AddDerived("waterLevel",new Vector2(0f,Scalar("waterLevel",80f)),FieldIndex("waterLevel"));
        else if(o.Type.Equals("KarmaFlowerPatch",StringComparison.OrdinalIgnoreCase) && o.HasPrimaryHandle)
            AddDerived("tilt",o.Handle*Scalar("tilt",0.5f),FieldIndex("tilt"));
        else if(o.Type.Equals("MudPit",StringComparison.OrdinalIgnoreCase))
            // DevInterface.MudPitRepresentation: horizontal SliderHandle at origin, Value == Data.decalSize.
            AddDerived("decalSize",new Vector2(Scalar("decalSize",15f),0f),FieldIndex("decalSize"));
        else if(o.Type.Equals("UrbanLife",StringComparison.OrdinalIgnoreCase))
        {
            int di=names.FindIndex(n=>n.Equals("direction",StringComparison.OrdinalIgnoreCase));
            Vector2 parent=di>=0?handles[di]:Vector2.Zero;
            AddDerived("scale",parent+new Vector2(Scalar("scale",10f),-30f),FieldIndex("scale"));
        }
        else if(o.Type.Equals("UrbanLifePath",StringComparison.OrdinalIgnoreCase))
            AddDerived("scale",new Vector2(Scalar("scale",0f),-30f),FieldIndex("scale"));
        else if(o.Type.Equals("UrbanCandleHolder",StringComparison.OrdinalIgnoreCase))
        {
            AddDerived("height",new Vector2(0,Scalar("height",1f)*100f),FieldIndex("height"));
            AddDerived("depth",new Vector2((1f-Scalar("depth",.5f))*100f,-15f),FieldIndex("depth"));
            AddDerived("scale",new Vector2(Scalar("scale",1f)*100f,-30f),FieldIndex("scale"));
            AddDerived("tilt",new Vector2(Scalar("tilt",.3f)*100f,-45f),FieldIndex("tilt"));
            AddDerived("candleWidth",new Vector2(Scalar("candleWidth",1f)*100f,-60f),FieldIndex("candleWidth"));
            AddDerived("seed",new Vector2(Scalar("seed",1f)/111111f*100f,-75f),FieldIndex("seed"));
        }
        else if(o.Type.Equals("SpawnMigrationStream",StringComparison.OrdinalIgnoreCase))
        {
            // SplineObjectData save order: posB~handleA~handleB~midpoints~width~capacity~rate~type.
            string[] st=(o.RawData??"").Split('~');
            Vector2 SV(int i,Vector2 d){if(i<0||i>=st.Length)return d;var q=st[i].Split('^');return q.Length>=2&&float.TryParse(q[0],NumberStyles.Any,CultureInfo.InvariantCulture,out var x)&&float.TryParse(q[1],NumberStyles.Any,CultureInfo.InvariantCulture,out var y)?new Vector2(x,y):d;}
            handles.Add(SV(0,new(100,0)));names.Add("splinePosB");xs.Add(0);ys.Add(-4);
            handles.Add(SV(1,new(0,100)));names.Add("splineHandleA");xs.Add(1);ys.Add(-4);
            handles.Add(SV(2,new(100,100)));names.Add("splineHandleB");xs.Add(2);ys.Add(-4);
            if(st.Length>3&&!string.IsNullOrWhiteSpace(st[3])){int mi=0;foreach(var m in st[3].Split('|')){var q=m.Split('^');if(q.Length<5)continue;float G(int n,float d=0)=>float.TryParse(q[n],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;Vector2 mp=new(G(0),G(1));float midAngle=(G(2)+90f)*MathF.PI/180f;Vector2 d1=new(MathF.Cos(midAngle),MathF.Sin(midAngle));Vector2 d2=-d1;handles.Add(mp);names.Add($"splineMid:{mi}");xs.Add(mi);ys.Add(-4);handles.Add(mp+d1*G(3,20));names.Add($"splineMid1:{mi}");xs.Add(mi);ys.Add(-4);handles.Add(mp+d2*G(4,20));names.Add($"splineMid2:{mi}");xs.Add(mi);ys.Add(-4);mi++;}}
        }
        else if(o.Type.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase))
        {
            // PlacedObject.LocalTerrainData -> SplineObjectData save order:
            // bottom~posB~handleA~handleB~midPosX^midPosY^angle^len1^len2|...
            string[] st=(o.RawData??"").Split('~');
            float SF(int i,float d=0f)=>i>=0&&i<st.Length&&float.TryParse(st[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
            Vector2 SV(int i,Vector2 d){if(i<0||i>=st.Length)return d;var q=st[i].Split('^');return q.Length>=2&&float.TryParse(q[0],NumberStyles.Any,CultureInfo.InvariantCulture,out var x)&&float.TryParse(q[1],NumberStyles.Any,CultureInfo.InvariantCulture,out var y)?new Vector2(x,y):d;}
            void SHandle(string name,Vector2 pos){handles.Add(pos);names.Add(name);xs.Add(-1);ys.Add(-4);}
            SHandle("splinePosB",SV(1,new Vector2(100,0)));
            SHandle("splineHandleA",SV(2,new Vector2(0,100)));
            SHandle("splineHandleB",SV(3,new Vector2(100,-100)));
            if(st.Length>4&&!string.IsNullOrWhiteSpace(st[4]))
            {
                int mi=0;foreach(string m in st[4].Split('|'))
                {
                    var q=m.Split('^');if(q.Length<5)continue;
                    float P(int j,float d=0)=>float.TryParse(q[j],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
                    Vector2 mp=new(P(0),P(1));float ang=P(2),l1=Math.Max(0,P(3)),l2=Math.Max(0,P(4));float rr=ang*MathF.PI/180f;
                    Vector2 dir1=new(MathF.Sin(rr+MathF.PI/2),MathF.Cos(rr+MathF.PI/2));
                    Vector2 dir2=new(MathF.Sin(rr-MathF.PI/2),MathF.Cos(rr-MathF.PI/2));
                    SHandle($"splineMid:{mi}",mp);SHandle($"splineMid1:{mi}",mp+dir1*l1);SHandle($"splineMid2:{mi}",mp+dir2*l2);mi++;
                }
            }
            SHandle("splineBottom",new Vector2(0,-Math.Max(0,SF(0,100))));
        }
        else if(o.Type.Equals("TerrainGrassPatch",StringComparison.OrdinalIgnoreCase))
        {
            AddDerived("range",new Vector2(Scalar("range",100f),-30f),FieldIndex("range"));
            AddDerived("fallOff",new Vector2(Scalar("fallOff",1f)*200f,-60f),FieldIndex("fallOff"));
            AddDerived("width",new Vector2(Scalar("width",1f)*50f,-90f),FieldIndex("width"));
            AddDerived("depthOffset",new Vector2((Scalar("depthOffset",.566f)-.5f)*200f,-120f),FieldIndex("depthOffset"));
            // AxisHandle.Update() clamps these every frame in vanilla. depthRange defaults to 1, so its
            // authored 200px start value is immediately clamped to the 100px max before interaction.
            AddDerived("depthRange",new Vector2(Math.Clamp(Scalar("depthRange",1f)*200f,0f,100f),-150f),FieldIndex("depthRange"));
            // data.amount / 4 is integer division in the decompiled constructor (50 -> 12, not 12.5).
            AddDerived("amount",new Vector2(-30f,(int)Scalar("amount",50f)/4),FieldIndex("amount"));
            AddDerived("minHeight",new Vector2(30f,Scalar("minHeight",5f)),FieldIndex("minHeight"));
            AddDerived("maxHeight",new Vector2(60f,Scalar("maxHeight",30f)),FieldIndex("maxHeight"));
        }
        else if(o.Type.Equals("FloatingDebris",StringComparison.OrdinalIgnoreCase))
        {
            // FloatingDebrisRepresentation creates one control-point Handle plus seven child
            // AxisHandles for every serialized point. The data stores those values as packed
            // | / v-delimited lists, so generic Vector2 reflection cannot discover them.
            List<float> fx=FDList(tok.Length>8?tok[8]:"",-50f),fy=FDList(tok.Length>9?tok[9]:"",50f),
                        scatter=FDList(tok.Length>10?tok[10]:"",.5f),depth=FDList(tok.Length>11?tok[11]:"",0f),scale=FDList(tok.Length>12?tok[12]:"",0f);
            int n=Math.Max(1,new[]{fx.Count,fy.Count,scatter.Count,depth.Count,scale.Count}.Max());
            void Pad(List<float> l,float d){while(l.Count<n)l.Add(l.Count>0?l[^1]:d);}
            Pad(fx,-50f);Pad(fy,50f);Pad(scatter,.5f);Pad(depth,0f);Pad(scale,0f);
            List<Vector4> extra=FDVec4List(tok.Length>15?tok[15]:"",n);
            void AH(string name,Vector2 pos){handles.Add(pos);names.Add(name);xs.Add(-1);ys.Add(-3);}
            for(int i=0;i<n;i++)
            {
                Vector2 cp=new(fx[i],fy[i]);AH($"cp:{i}",cp);
                AH($"scatter:{i}",cp+new Vector2(0,scatter[i]*100f));
                AH($"depth:{i}",cp+new Vector2(depth[i]*100f,-30f));
                AH($"scale:{i}",cp+new Vector2(scale[i]*100f,-60f));
                AH($"extra0:{i}",cp+new Vector2(extra[i].X*100f,-90f));
                AH($"extra1:{i}",cp+new Vector2(extra[i].Y*100f,-120f));
                AH($"extra2:{i}",cp+new Vector2(extra[i].Z*100f,-150f));
                AH($"extra3:{i}",cp+new Vector2(extra[i].W*100f,-180f));
            }
        }
        else if(o.Type.Equals("AetherRainbow",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 HV(string n){int z=names.FindIndex(q=>q.Equals(n,StringComparison.OrdinalIgnoreCase));return z>=0?handles[z]:Vector2.Zero;}
            void AD(string name,string parent,string field,float y){AddDerived(name,HV(parent)+new Vector2(Scalar(field,0f)*100f,y),FieldIndex(field));}
            AD("startDepth@start","start","startDepth",-30f); AD("startWidth@start","start","startWidth",-60f);
            AD("archDepth@arch","arch","archDepth",-30f); AD("archWidth@arch","arch","archWidth",-60f);
            AD("endDepth@end","end","endDepth",-30f); AD("endWidth@end","end","endWidth",-60f);
        }

        o.Handles=handles.ToArray();o.HandleNames=names.ToArray();o.HandleTokenX=xs.ToArray();o.HandleTokenY=ys.ToArray();

        // Compatibility fields used by existing runtime ports. Their source remains RawData.
        string Get(string name)
        {
            var f=def.Fields.FirstOrDefault(q=>q.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
            return f!=null&&f.Index<tok.Length?tok[f.Index]:"";
        }
        o.EnumValue=Get("shape");
        if(float.TryParse(Get("intensity"),NumberStyles.Any,CultureInfo.InvariantCulture,out var a))o.ParamA=a;
        if(float.TryParse(Get("noisiness"),NumberStyles.Any,CultureInfo.InvariantCulture,out var b))o.ParamB=b;
    }

    private static string[] cachedBundledDecals;

    private static string[] GetBundledDecalNames()
    {
        if(cachedBundledDecals!=null)return cachedBundledDecals;
        try
        {
            string baseDir=AppContext.BaseDirectory;
            string[] roots={
                Path.GetFullPath(Path.Combine(baseDir,"..","Assets","decals")),
                Path.GetFullPath(Path.Combine(baseDir,"Assets","decals")),
                Path.GetFullPath(Path.Combine(baseDir,"..","..","Editor","Assets","decals"))
            };
            string root=roots.FirstOrDefault(Directory.Exists);
            cachedBundledDecals=root==null?Array.Empty<string>():Directory.GetFiles(root,"*.png",SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileNameWithoutExtension).Where(n=>!string.IsNullOrWhiteSpace(n))
                .OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch{cachedBundledDecals=Array.Empty<string>();}
        return cachedBundledDecals;
    }

    private static bool TryGetBundledDecalSize(string name,out int w,out int h)
    {
        w=h=0;if(string.IsNullOrWhiteSpace(name))return false;
        try
        {
            string baseDir=AppContext.BaseDirectory;
            string[] roots={
                Path.GetFullPath(Path.Combine(baseDir,"..","Assets","decals")),
                Path.GetFullPath(Path.Combine(baseDir,"Assets","decals")),
                Path.GetFullPath(Path.Combine(baseDir,"..","..","Editor","Assets","decals"))
            };
            foreach(string root in roots)
            {
                if(!Directory.Exists(root))continue;
                string p=Path.Combine(root,name+".png");
                if(!File.Exists(p))p=Directory.EnumerateFiles(root,"*.png",SearchOption.TopDirectoryOnly).FirstOrDefault(x=>Path.GetFileNameWithoutExtension(x).Equals(name,StringComparison.OrdinalIgnoreCase));
                if(string.IsNullOrEmpty(p)||!File.Exists(p))continue;
                using var img=System.Drawing.Image.FromFile(p);w=img.Width;h=img.Height;return true;
            }
        }
        catch{}
        return false;
    }

    private static bool DrawRainbowParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=4)tok.Add("");
        string[] raw=(tok[4]??"").Split(',');float[] fades={1f,1f,1f,1f,.5f,.15f};
        for(int i=0;i<Math.Min(6,raw.Length);i++)if(float.TryParse(raw[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v))fades[i]=Math.Clamp(v,0f,1f);
        string[] labels={"Fade 0","Fade 1","Fade 2","Fade 3","Thickness","Per cycle chance"};bool changed=false;
        for(int i=0;i<6;i++)
        {
            int pct=(int)MathF.Round(fades[i]*100f);
            if(RexImGui.SliderInt(labels[i],ref pct,0,100,"%d%%")){fades[i]=pct/100f;changed=true;}
        }
        if(changed){tok[4]=string.Join(",",fades.Select(v=>v.ToString(CultureInfo.InvariantCulture)));o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}
        return changed;
    }

    private static string customDecalSearch="";

    private static bool DrawCustomDecalParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=19)tok.Add("");
        float PF(int i,float d=0f)=>i<tok.Count&&float.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
        string FF(float v)=>v.ToString(CultureInfo.InvariantCulture);
        bool changed=false;

        string image=tok[11]??"";string[] decals=GetBundledDecalNames();
        float comboW=Math.Clamp(ImGuiNET.ImGui.GetContentRegionAvail().X,220f,320f);
        ImGuiNET.ImGui.SetNextItemWidth(comboW);
        // BeginCombo normally grows to its longest child. With hundreds of decal names this made
        // the popup span most of the screen. Constrain the popup to the parameter-window scale.
        ImGuiNET.ImGui.SetNextWindowSizeConstraints(new Vector2(comboW,140f),new Vector2(comboW,420f));
        if(RexImGui.BeginCombo("Decal",string.IsNullOrWhiteSpace(image)?"<none>":image))
        {
            ImGuiNET.ImGui.SetNextItemWidth(Math.Max(120f,comboW-18f));
            RexImGui.InputText("Search##custom_decal_search",ref customDecalSearch,128);
            RexImGui.Separator();
            if(decals.Length==0)ImGuiNET.ImGui.TextDisabled("No bundled decals found");
            foreach(string name in decals)
            {
                if(!string.IsNullOrWhiteSpace(customDecalSearch)&&name.IndexOf(customDecalSearch,StringComparison.OrdinalIgnoreCase)<0)continue;
                bool selected=name.Equals(image,StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Selectable(name,selected)){image=name.ToLowerInvariant();tok[11]=image;changed=true;}
                Program.DrawCustomDecalHoverPreview(name);
                if(selected)ImGuiNET.ImGui.SetItemDefaultFocus();
            }
            ImGuiNET.ImGui.EndCombo();
        }
        // CustomDecalRepresentation.Update() vanilla shortcuts: L fits the quad to the loaded
        // texture's native size, K grows all three handles by 1.025, J shrinks by 0.975.
        if(RexImGui.Button("Fit quad to image (L)"))
        {
            if(TryGetBundledDecalSize(image,out int iw,out int ih))
            {
                tok[0]="0";tok[1]=FF(ih);tok[2]=FF(iw);tok[3]=FF(ih);tok[4]=FF(iw);tok[5]="0";changed=true;
            }
        }
        ImGuiNET.ImGui.SameLine();
        if(RexImGui.Button("Grow 2.5% (K)"))
        {
            for(int i=0;i<6;i++)tok[i]=FF(PF(i)*1.025f);changed=true;
        }
        ImGuiNET.ImGui.SameLine();
        if(RexImGui.Button("Shrink 2.5% (J)"))
        {
            for(int i=0;i<6;i++)tok[i]=FF(PF(i)*.975f);changed=true;
        }

        float from=Math.Clamp(PF(8),0f,1f),to=Math.Clamp(PF(9,1f),0f,1f),noise=Math.Clamp(PF(10),0f,1f);
        int fromDepth=(int)(from*30f),toDepth=(int)(to*30f),noisePct=(int)(noise*100f);
        if(RexImGui.SliderInt("From Depth",ref fromDepth,0,30,"%d")){fromDepth=Math.Min(fromDepth,toDepth);tok[8]=FF(fromDepth/30f);changed=true;}
        if(RexImGui.SliderInt("To Depth",ref toDepth,0,30,"%d")){toDepth=Math.Max(toDepth,fromDepth);tok[9]=FF(toDepth/30f);changed=true;}
        if(RexImGui.SliderInt("Noise",ref noisePct,0,100,"%d%%")){tok[10]=FF(noisePct/100f);changed=true;}

        int[] aIdx={12,14,16,18},eIdx={13,15,17,19};
        float[] av=aIdx.Select(i=>Math.Clamp(PF(i,.5f),0f,1f)).ToArray();float[] ev=eIdx.Select(i=>Math.Clamp(PF(i),0f,1f)).ToArray();
        bool aMixed=av.Skip(1).Any(v=>MathF.Abs(v-av[0])>0.00001f),eMixed=ev.Skip(1).Any(v=>MathF.Abs(v-ev[0])>0.00001f);
        int aGlobal=(int)(av[0]*100f),eGlobal=(int)(ev[0]*100f);
        if(RexImGui.SliderInt(aMixed?"Alpha (N/A)":"Alpha",ref aGlobal,0,100,"%d%%")){for(int i=0;i<4;i++)tok[aIdx[i]]=FF(aGlobal/100f);changed=true;}
        for(int i=0;i<4;i++){int pct=(int)(av[i]*100f);if(RexImGui.SliderInt($"Alpha {i}",ref pct,0,100,"%d%%")){tok[aIdx[i]]=FF(pct/100f);changed=true;}}
        if(RexImGui.SliderInt(eMixed?"Erosion (N/A)":"Erosion",ref eGlobal,0,100,"%d%%")){for(int i=0;i<4;i++)tok[eIdx[i]]=FF(eGlobal/100f);changed=true;}
        for(int i=0;i<4;i++){int pct=(int)(ev[i]*100f);if(RexImGui.SliderInt($"Erosion {i}",ref pct,0,100,"%d%%")){tok[eIdx[i]]=FF(pct/100f);changed=true;}}

        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}
        return changed;
    }

    private static float ParamControlWidth()
    {
        float avail=Math.Max(1f,ImGuiNET.ImGui.GetContentRegionAvail().X);
        return Math.Clamp(avail*.55f,150f,220f);
    }

    private static bool SliderNumberText(string label,ref float value,float min,float max,string text)
    {
        ImGuiNET.ImGui.SetNextItemWidth(ParamControlWidth());
        bool changed=RexImGui.SliderFloat(label,ref value,min,max," ");
        ImGuiNET.ImGui.SameLine();ImGuiNET.ImGui.TextUnformatted(text);
        return changed;
    }
    private static string NumberText(float v)=>v.ToString("0.###",CultureInfo.InvariantCulture);

    private static bool DrawUrbanCandlesParametersExact(ObjectInstance o)
    {
        float Get(string k,float d){if(!o.TransientFloats.TryGetValue(k,out var v)){v=d;o.TransientFloats[k]=v;}return v;}
        bool SetSlider(string label,string key,float min,float max,float def,string fmt="%.2f")
        {float v=Get(key,def);if(SliderNumberText(label,ref v,min,max,NumberText(v))){o.TransientFloats[key]=v;return true;}return false;}
        bool changed=false;
        changed|=SetSlider("Rotation Variation","rotationVariation",0f,90f,0f,"%.1f");
        changed|=SetSlider("Rotation","rotation",-90f,90f,0f,"%.1f");
        changed|=SetSlider("Width Max","widthMax",0f,10f,.8f);
        changed|=SetSlider("Width Min","widthMin",0f,10f,.4f);
        changed|=SetSlider("Height Max","heightMax",0f,10f,6f);
        changed|=SetSlider("Height Min","heightMin",0f,10f,1f);
        int depthMax=(int)Get("depthMax",30f),depthMin=(int)Get("depthMin",0f),maxCandles=(int)Get("maxCandles",10f);
        if(RexImGui.SliderInt("Depth Max",ref depthMax,0,30,"%d")){o.TransientFloats["depthMax"]=depthMax;changed=true;}
        if(RexImGui.SliderInt("Depth Min",ref depthMin,0,30,"%d")){o.TransientFloats["depthMin"]=depthMin;changed=true;}
        if(RexImGui.SliderInt("Max Per Spawn",ref maxCandles,0,20,"%d")){o.TransientFloats["maxCandles"]=maxCandles;changed=true;}
        RexImGui.Separator();
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=6)tok.Add("");int count=0;int.TryParse(tok[6],NumberStyles.Any,CultureInfo.InvariantCulture,out count);
        ImGuiNET.ImGui.Text($"Placed candles: {count}");
        if(RexImGui.Button("Remove All Candles")&&count>0){tok=tok.Take(7).ToList();tok[6]="0";o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);changed=true;}
        ImGuiNET.ImGui.SameLine();ImGuiNET.ImGui.BeginDisabled();RexImGui.Button("Spawn Candles");ImGuiNET.ImGui.SameLine();RexImGui.Button("Remove Candles");ImGuiNET.ImGui.EndDisabled();
        return changed;
    }

    private static List<float> FDList(string token,float fallback=0f)
    {
        var r=new List<float>();foreach(string e in (token??"").Split('|',StringSplitOptions.RemoveEmptyEntries))if(float.TryParse(e,NumberStyles.Any,CultureInfo.InvariantCulture,out var v))r.Add(v);
        if(r.Count==0)r.Add(fallback);return r;
    }
    private static List<Vector4> FDVec4List(string token,int count)
    {
        var r=new List<Vector4>();foreach(string e in (token??"").Split('|',StringSplitOptions.RemoveEmptyEntries))
        {var a=e.Split('v');if(a.Length>=4&&float.TryParse(a[0],NumberStyles.Any,CultureInfo.InvariantCulture,out var x)&&float.TryParse(a[1],NumberStyles.Any,CultureInfo.InvariantCulture,out var y)&&float.TryParse(a[2],NumberStyles.Any,CultureInfo.InvariantCulture,out var z)&&float.TryParse(a[3],NumberStyles.Any,CultureInfo.InvariantCulture,out var w))r.Add(new Vector4(x,y,z,w));}
        while(r.Count<count)r.Add(Vector4.Zero);if(r.Count>count)r.RemoveRange(count,r.Count-count);return r;
    }
    private static string FDJoin(IEnumerable<float> values)=>string.Join("|",values.Select(v=>v.ToString(CultureInfo.InvariantCulture)));
    private static string FDJoin4(IEnumerable<Vector4> values)=>string.Join("|",values.Select(v=>$"{v.X.ToString(CultureInfo.InvariantCulture)}v{v.Y.ToString(CultureInfo.InvariantCulture)}v{v.Z.ToString(CultureInfo.InvariantCulture)}v{v.W.ToString(CultureInfo.InvariantCulture)}"));

    private static bool DrawFloatingDebrisParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=16)tok.Add("");bool changed=false;
        List<float> xs=FDList(tok[8],-50),ys=FDList(tok[9],50),scatter=FDList(tok[10],.5f),depth=FDList(tok[11]),scale=FDList(tok[12]);int n=Math.Max(1,new[]{xs.Count,ys.Count,scatter.Count,depth.Count,scale.Count}.Max());
        void Pad(List<float> l,float d=0){while(l.Count<n)l.Add(l.Count>0?l[^1]:d);if(l.Count>n)l.RemoveRange(n,l.Count-n);}Pad(xs,-50);Pad(ys,50);Pad(scatter,.5f);Pad(depth);Pad(scale);var extra=FDVec4List(tok[15],n);
        void SaveLists(){tok[8]=FDJoin(xs);tok[9]=FDJoin(ys);tok[10]=FDJoin(scatter);tok[11]=FDJoin(depth);tok[12]=FDJoin(scale);tok[15]=FDJoin4(extra);}
        if(RexImGui.Button("New Seed")){tok[2]=Random.Shared.Next(0,int.MaxValue).ToString(CultureInfo.InvariantCulture);changed=true;}
        string typ=tok[13];string[] debrisTypes={"Test Squares","Rock","Aurora","Aurora Foreground","Gilded Wind","Stardust","Ripple","Ripple Watcher","Wavy Ripple","Wavy Ripple Watcher","Ripple Flow","Ripple Flow Watcher","Rot Islands","Big Tube"};
        if(RexImGui.BeginCombo("Select Type",typ)){foreach(string dt in debrisTypes){bool sel=dt.Equals(typ,StringComparison.OrdinalIgnoreCase);if(RexImGui.Selectable(dt,sel)){typ=dt;tok[13]=dt;changed=true;}if(sel)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}
        if(RexImGui.Button("Add left")){xs.Insert(0,xs[0]-50);ys.Insert(0,ys[0]);scatter.Insert(0,.25f);depth.Insert(0,0);scale.Insert(0,0);extra.Insert(0,Vector4.Zero);n++;SaveLists();changed=true;}ImGuiNET.ImGui.SameLine();
        if(RexImGui.Button("Add right")){xs.Add(xs[^1]+50);ys.Add(ys[^1]);scatter.Add(.25f);depth.Add(0);scale.Add(0);extra.Add(Vector4.Zero);n++;SaveLists();changed=true;}
        if(RexImGui.Button("Remove left")&&n>1){xs.RemoveAt(0);ys.RemoveAt(0);scatter.RemoveAt(0);depth.RemoveAt(0);scale.RemoveAt(0);extra.RemoveAt(0);n--;SaveLists();changed=true;}ImGuiNET.ImGui.SameLine();
        if(RexImGui.Button("Remove right")&&n>1){int k=n-1;xs.RemoveAt(k);ys.RemoveAt(k);scatter.RemoveAt(k);depth.RemoveAt(k);scale.RemoveAt(k);extra.RemoveAt(k);n--;SaveLists();changed=true;}
        int amount=int.TryParse(tok[7],NumberStyles.Any,CultureInfo.InvariantCulture,out var ai)?ai:6,near=int.TryParse(tok[3],NumberStyles.Any,CultureInfo.InvariantCulture,out var ni)?ni:0,far=int.TryParse(tok[4],NumberStyles.Any,CultureInfo.InvariantCulture,out var fi)?fi:30;
        float smin=float.TryParse(tok[5],NumberStyles.Any,CultureInfo.InvariantCulture,out var smn)?smn:.25f,smax=float.TryParse(tok[6],NumberStyles.Any,CultureInfo.InvariantCulture,out var smx)?smx:.5f,mov=float.TryParse(tok[14],NumberStyles.Any,CultureInfo.InvariantCulture,out var mv)?mv:.5f;
        if(SliderNumberText("Movement Amount",ref mov,0,1,NumberText(mov))){tok[14]=mov.ToString(CultureInfo.InvariantCulture);changed=true;}
        if(SliderNumberText("Scale Max",ref smax,0,3,NumberText(smax))){smax=Math.Max(smax,smin);tok[6]=smax.ToString(CultureInfo.InvariantCulture);changed=true;}
        if(SliderNumberText("Scale Min",ref smin,0,3,NumberText(smin))){smin=Math.Min(smin,smax);tok[5]=smin.ToString(CultureInfo.InvariantCulture);changed=true;}
        if(RexImGui.SliderInt("Amount",ref amount,0,100,"%d%%")){tok[7]=amount.ToString(CultureInfo.InvariantCulture);changed=true;}
        if(RexImGui.SliderInt("Depth, Near",ref near,0,30,"%d")){near=Math.Min(near,far);tok[3]=near.ToString(CultureInfo.InvariantCulture);changed=true;}
        if(RexImGui.SliderInt("Depth, Far",ref far,0,30,"%d")){far=Math.Max(far,near);tok[4]=far.ToString(CultureInfo.InvariantCulture);changed=true;}
        if(changed){SaveLists();o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}return changed;
    }

    private static bool DrawFlameJetParametersExact(ObjectInstance o)
    {
        var def=VanillaPlacedObjectManifest.Get(o.Type);
        var tok=(o.RawData??"").Split('~').ToList(); while(tok.Count<=23)tok.Add("");
        float G(int i,float d=0f)=>float.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
        bool B(int i,bool d=false)=>bool.TryParse(tok[i],out var v)?v:d;
        void SF(int i,float v)=>tok[i]=v.ToString(CultureInfo.InvariantCulture);
        bool changed=false;
        int leth=Math.Clamp(int.TryParse(tok[21],out var lv)?lv:2,0,2); string[] lethNames={"Cosmetic","Exhaustion","Lethal"};
        if(RexImGui.BeginCombo("Interaction",lethNames[leth])){for(int i=0;i<3;i++){bool sel=i==leth;if(RexImGui.Selectable(lethNames[i],sel)){tok[21]=i.ToString(CultureInfo.InvariantCulture);changed=true;}if(sel)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}
        bool link=B(19); if(RexImGui.Checkbox("Temp = Intensity",ref link)){tok[19]=link?"True":"False";changed=true;}
        string[] active={"Always","DuringCycle","EndOfCycle"}; int ai=Array.FindIndex(active,x=>x.Equals(tok[14],StringComparison.OrdinalIgnoreCase)); if(ai<0)ai=0;
        if(RexImGui.BeginCombo("Active",active[ai])){for(int i=0;i<active.Length;i++){bool sel=i==ai;if(RexImGui.Selectable(active[i],sel)){tok[14]=active[i];changed=true;}if(sel)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}
        string[] anim={"None","Sine","Perlin"};
        bool AnimCombo(string label,int idx){int a=Array.FindIndex(anim,x=>x.Equals(tok[idx],StringComparison.OrdinalIgnoreCase));if(a<0)a=0;bool c=false;if(RexImGui.BeginCombo(label,anim[a])){for(int i=0;i<anim.Length;i++){bool sel=i==a;if(RexImGui.Selectable(anim[i],sel)){tok[idx]=anim[i];c=true;}if(sel)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}return c;}
        bool Slider(string label,int idx){float v=Math.Clamp(G(idx),0f,1f);bool c=SliderNumberText(label,ref v,0,1,NumberText(v));if(c)SF(idx,v);return c;}
        if(!link){ if(AnimCombo("Temperature animation",13))changed=true; if(Slider("Temperature",7))changed=true; if(!tok[13].Equals("None",StringComparison.OrdinalIgnoreCase)){if(Slider("Temperature Min",17))changed=true;if(Slider("Temperature Max",18))changed=true;if(Slider("Temperature Anim Speed",10))changed=true;if(Slider("Temperature Anim Offset",11))changed=true;} }
        if(AnimCombo("Intensity animation",12))changed=true;
        if(Slider("Intensity",6))changed=true; if(Slider("Jet Width",20))changed=true;
        if(!tok[12].Equals("None",StringComparison.OrdinalIgnoreCase)){if(Slider("Intensity Min",15))changed=true;if(Slider("Intensity Max",16))changed=true;if(Slider("Intensity Anim Speed",8))changed=true;if(Slider("Intensity Anim Offset",9))changed=true;}
        bool showSound=o.TransientFloats.TryGetValue("FlameJet.ShowSound",out var sv)&&sv>0.5f;
        if(RexImGui.Button(showSound?"Hide Sound":"Show Sound")){showSound=!showSound;o.TransientFloats["FlameJet.ShowSound"]=showSound?1f:0f;}
        if(showSound){if(Slider("Fire Volume",22))changed=true;if(Slider("Smoke Volume",23))changed=true;}
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}
        return changed;
    }

    private static bool DrawWallLightParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=18)tok.Add("");
        bool changed=false; float Fv(int i,float d=0)=>float.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
        bool usePal=tok[13].Equals("True",StringComparison.OrdinalIgnoreCase)||tok[13]=="1"; if(RexImGui.Checkbox("Use palette color",ref usePal)){tok[13]=usePal?"True":"False";changed=true;}
        if(usePal){string[] opts={"BlackColor","WaterColor1","WaterColor2","WaterSurfaceColor1","WaterSurfaceColor2","WaterShineColor","FogColor","ShortCutSymbol","SkyColor"};int sel=Array.FindIndex(opts,x=>x.Equals(tok[14],StringComparison.OrdinalIgnoreCase));if(sel<0)sel=8;if(RexImGui.BeginCombo("Palette color",opts[sel])){for(int i=0;i<opts.Length;i++){bool ss=i==sel;if(RexImGui.Selectable(opts[i],ss)){tok[14]=opts[i];changed=true;}if(ss)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}}
        float value=Math.Clamp(Fv(12,1),0,1);if(SliderNumberText("Intensity",ref value,0,1,NumberText(value))){tok[12]=value.ToString(CultureInfo.InvariantCulture);changed=true;}
        if(!usePal){float sat=Math.Clamp(Fv(11,.5f),0,1),hue=Math.Clamp(Fv(10),0,1);if(SliderNumberText("Saturation",ref sat,0,1,NumberText(sat))){tok[11]=sat.ToString(CultureInfo.InvariantCulture);changed=true;}if(SliderNumberText("Hue",ref hue,0,1,NumberText(hue))){tok[10]=hue.ToString(CultureInfo.InvariantCulture);changed=true;}}
        bool flat=tok[16].Equals("True",StringComparison.OrdinalIgnoreCase)||tok[16]=="1";if(RexImGui.Checkbox("Flat",ref flat)){tok[16]=flat?"True":"False";changed=true;}
        string[] active={"Always","With Sun","During Night"};int ai=Array.FindIndex(active,x=>x.Equals(tok[17],StringComparison.OrdinalIgnoreCase));if(ai<0)ai=0;if(RexImGui.BeginCombo("Active",active[ai])){for(int i=0;i<active.Length;i++){bool ss=i==ai;if(RexImGui.Selectable(active[i],ss)){tok[17]=active[i];changed=true;}if(ss)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}
        string[] shadow={"Hard","Soft","Soft static"};int si=Array.FindIndex(shadow,x=>x.Equals(tok[18],StringComparison.OrdinalIgnoreCase));if(si<0)si=1;if(RexImGui.BeginCombo("Shadow",shadow[si])){for(int i=0;i<shadow.Length;i++){bool ss=i==si;if(RexImGui.Selectable(shadow[i],ss)){tok[18]=shadow[i];changed=true;}if(ss)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}return changed;
    }


    private static bool DrawLocalBlizzardParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=6)tok.Add("");bool changed=false;
        float F(int i,float d=0)=>float.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
        int intensity=(int)(Math.Clamp(F(4,1),0,1)*100f),scale=(int)(Math.Clamp(F(5,.5f),0,1)*100f),angle=(int)MathF.Round(Math.Clamp(F(6),0,1)*360f);
        if(RexImGui.SliderInt("Angle",ref angle,0,360,"%d deg")){tok[6]=(angle/360f).ToString(CultureInfo.InvariantCulture);changed=true;}
        if(RexImGui.SliderInt("Scale",ref scale,0,100,"%d%%")){tok[5]=(scale/100f).ToString(CultureInfo.InvariantCulture);changed=true;}
        if(RexImGui.SliderInt("Intensity",ref intensity,0,100,"%d%%")){tok[4]=(intensity/100f).ToString(CultureInfo.InvariantCulture);changed=true;}
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}return changed;
    }

    private static bool DrawCellDistortionParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=7)tok.Add("");bool changed=false;
        float F(int i,float d=0)=>float.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
        (string label,int idx)[] a={("Intensity",4),("Scale",5),("Chromatic",6),("Speed",7)};
        foreach(var q in a){int pct=(int)(Math.Clamp(F(q.idx),0,1)*100f);if(RexImGui.SliderInt(q.label,ref pct,0,100,"%d%%")){tok[q.idx]=(pct/100f).ToString(CultureInfo.InvariantCulture);changed=true;}}
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}return changed;
    }

    private static bool DrawEnergySwirlParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=5)tok.Add("");bool changed=false;
        string[] colors={"Environment","White","EffectColor1","EffectColor2"};int ci=Array.FindIndex(colors,x=>x.Equals(tok[0],StringComparison.OrdinalIgnoreCase));if(ci<0)ci=2;
        if(RexImGui.BeginCombo("Color",colors[ci])){for(int i=0;i<colors.Length;i++){bool sel=i==ci;if(RexImGui.Selectable(colors[i],sel)){tok[0]=colors[i];changed=true;}if(sel)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}
        float d=float.TryParse(tok[5],NumberStyles.Any,CultureInfo.InvariantCulture,out var dv)?Math.Clamp(dv,0,1):0;int depth=(int)(d*30f);
        if(RexImGui.SliderInt("Depth",ref depth,0,30,"%d")){tok[5]=(depth/30f).ToString(CultureInfo.InvariantCulture);changed=true;}
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}return changed;
    }

    private static bool DrawInsectGroupParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=5)tok.Add("");bool changed=false;
        string[] types={"StandardFly","FireFly","TinyDragonFly","RockFlea","GrassHopper","RedSwarmer","Ant","Beetle","WaterGlowworm","Wasp","Moth"};int ti=Array.FindIndex(types,x=>x.Equals(tok[4],StringComparison.OrdinalIgnoreCase));if(ti<0)ti=3;
        if(RexImGui.BeginCombo("Type",types[ti]+"s")){for(int i=0;i<types.Length;i++){bool sel=i==ti;if(RexImGui.Selectable(types[i]+"s",sel)){tok[4]=types[i];changed=true;}if(sel)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}
        float den=float.TryParse(tok[5],NumberStyles.Any,CultureInfo.InvariantCulture,out var dd)?Math.Clamp(dd,0,1):.5f;int pct=(int)(den*100f);
        if(RexImGui.SliderInt("Density",ref pct,0,100,"%d%%")){tok[5]=(pct/100f).ToString(CultureInfo.InvariantCulture);changed=true;}
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}return changed;
    }

    private static bool DrawLightningMachineParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=20)tok.Add("");bool changed=false;
        float F(int i,float d=0)=>float.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
        bool B(int i)=>tok[i]=="1"||tok[i].Equals("True",StringComparison.OrdinalIgnoreCase);
        void SetB(int i,bool v){tok[i]=v?"1":"0";changed=true;}
        bool radial=B(10),permanent=B(9),random=B(19),light=B(20);
        if(RexImGui.Button(radial?"Radial":"Linear"))SetB(10,!radial);ImGuiNET.ImGui.SameLine();if(RexImGui.Button(permanent?"Permanent":"Momentary"))SetB(9,!permanent);
        string[] impacts={"No impact","On ground","On target","Both ends"};int impact=int.TryParse(tok[16],out var ip)?Math.Clamp(ip,0,3):0;
        if(RexImGui.BeginCombo("Impact",impacts[impact])){for(int i=0;i<4;i++){bool sel=i==impact;if(RexImGui.Selectable(impacts[i],sel)){tok[16]=i.ToString(CultureInfo.InvariantCulture);changed=true;}if(sel)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}
        string[] sounds={"Spark","ZapCoilSpark"};int snd=int.TryParse(tok[18],out var sp)?Math.Clamp(sp,0,1):0;
        if(RexImGui.BeginCombo("Sound",sounds[snd])){for(int i=0;i<2;i++){bool sel=i==snd;if(RexImGui.Selectable(sounds[i],sel)){tok[18]=i.ToString(CultureInfo.InvariantCulture);changed=true;}if(sel)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}
        if(RexImGui.Checkbox("Random",ref random))SetB(19,random);ImGuiNET.ImGui.SameLine();if(RexImGui.Checkbox("Lights",ref light))SetB(20,light);
        (string label,int idx,bool percent)[] sl={
            (random?"Chance":"Rate",8,true),("Intensity",12,true),("Lifetime",13,true),("Width",11,true),("Morph",14,false),("Hue",15,false),("Volume",17,true)
        };
        foreach(var q in sl){float v=Math.Clamp(F(q.idx),0,1);if(q.percent){int pct=(int)(v*100f);if(RexImGui.SliderInt(q.label,ref pct,0,100,"%d%%")){tok[q.idx]=(pct/100f).ToString(CultureInfo.InvariantCulture);changed=true;}}else if(RexImGui.SliderFloat(q.label,ref v,0,1,"%.3f")){tok[q.idx]=v.ToString(CultureInfo.InvariantCulture);changed=true;}}
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}return changed;
    }

    private static bool DrawDayNightParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();while(tok.Count<=3)tok.Add("");bool changed=false;
        int dusk=int.TryParse(tok[2],NumberStyles.Any,CultureInfo.InvariantCulture,out var d)?Math.Max(0,d):23;int night=int.TryParse(tok[3],NumberStyles.Any,CultureInfo.InvariantCulture,out var n)?Math.Max(0,n):10;
        if(RexImGui.InputInt("Night Palette",ref night)){night=Math.Max(0,night);tok[3]=night.ToString(CultureInfo.InvariantCulture);changed=true;}
        if(RexImGui.InputInt("Dusk Palette",ref dusk)){dusk=Math.Max(0,dusk);tok[2]=dusk.ToString(CultureInfo.InvariantCulture);changed=true;}
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}return changed;
    }

    private static readonly string[] RippleSpawnTypesExact={"VoidSpawn","RippleSpawn","RippleAmoeba","RippleJelly","RippleNoodle","ElderRipple"};
    private static bool IsRippleCustomPanelType(string t)=>t!=null&&(t.Equals("SpawnMigrationStream",StringComparison.OrdinalIgnoreCase)||t.Equals("DynamicWarpTarget",StringComparison.OrdinalIgnoreCase)||t.Equals("RippleTree",StringComparison.OrdinalIgnoreCase)||t.Equals("RippleStalk",StringComparison.OrdinalIgnoreCase)||t.Equals("HideVoidSpawn",StringComparison.OrdinalIgnoreCase)||t.Equals("RippleLevelFilter",StringComparison.OrdinalIgnoreCase)||t.Equals("RippleEggFilter",StringComparison.OrdinalIgnoreCase)||t.Equals("RippleEggDestination",StringComparison.OrdinalIgnoreCase));

    // Watcher 1.11.8 exact custom control panels. These representations do not map cleanly to the
    // generic flat-field panel: SpawnMigrationStream is a SplineObjectData, DynamicWarpTarget uses
    // a discrete 11-position slider, and RippleTree cosmetics live in unrecognized "key|value" attrs.
    private bool DrawRippleParametersExact(ObjectInstance o)
    {
        var tok=(o.RawData??"").Split('~').ToList();bool changed=false;string F(float v)=>v.ToString(CultureInfo.InvariantCulture);
        void Ensure(int n){while(tok.Count<n)tok.Add("");}
        float PF(int i,float d=0){return i<tok.Count&&float.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;}
        int PI(int i,int d=0){return i<tok.Count&&int.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;}
        bool PB(int i,bool d=false){if(i>=tok.Count)return d;return tok[i].Equals("true",StringComparison.OrdinalIgnoreCase)||tok[i]=="1"?true:tok[i].Equals("false",StringComparison.OrdinalIgnoreCase)||tok[i]=="0"?false:d;}
        bool SpawnTypeCombo(string label,int idx,string def){Ensure(idx+1);string cur=string.IsNullOrWhiteSpace(tok[idx])?def:tok[idx];int sel=Array.FindIndex(RippleSpawnTypesExact,x=>x.Equals(cur,StringComparison.OrdinalIgnoreCase));if(sel<0)sel=0;bool c=false;if(RexImGui.BeginCombo(label,RippleSpawnTypesExact[sel])){for(int i=0;i<RippleSpawnTypesExact.Length;i++){bool on=i==sel;if(RexImGui.Selectable(RippleSpawnTypesExact[i],on)){tok[idx]=RippleSpawnTypesExact[i];c=true;}if(on)ImGuiNET.ImGui.SetItemDefaultFocus();}ImGuiNET.ImGui.EndCombo();}return c;}

        if(o.Type.Equals("SpawnMigrationStream",StringComparison.OrdinalIgnoreCase))
        {
            Ensure(8);changed|=SpawnTypeCombo("Spawn Type",7,"RippleSpawn");float width=Math.Clamp(PF(4,70),1,200);int capacity=Math.Clamp(PI(5,100),1,400),rate=Math.Clamp(PI(6,120),5,400);
            if(RexImGui.SliderFloat("Width",ref width,1,200,"%.0f")){tok[4]=F(width);changed=true;}
            if(RexImGui.SliderInt("Max Amount",ref capacity,1,400,"%d")){tok[5]=capacity.ToString(CultureInfo.InvariantCulture);changed=true;}
            if(RexImGui.SliderInt("Rate",ref rate,5,400,"%d")){tok[6]=rate.ToString(CultureInfo.InvariantCulture);changed=true;}
        }
        else if(o.Type.Equals("DynamicWarpTarget",StringComparison.OrdinalIgnoreCase))
        {
            Ensure(5);float req=PF(2,0);bool special=MathF.Abs(req-999f)<.001f;int slot=special?11:Math.Clamp((int)MathF.Round(req*2f),0,10);
            string slotText=special?"Special":(slot/2f).ToString("0.0",CultureInfo.InvariantCulture);
            ImGuiNET.ImGui.TextUnformatted("Ripple Tier Required: "+slotText);
            if(RexImGui.SliderInt("##RippleTierRequired",ref slot,0,11,"")){tok[2]=slot==11?"999":F(slot/2f);changed=true;}
            bool dead=PB(3),bad=PB(4);if(RexImGui.Checkbox("Dead End",ref dead)){tok[3]=dead?"true":"false";changed=true;}if(RexImGui.Checkbox("Bad Warp",ref bad)){tok[4]=bad?"true":"false";changed=true;}
        }
        else if(o.Type.Equals("HideVoidSpawn",StringComparison.OrdinalIgnoreCase))
        {Ensure(3);changed|=SpawnTypeCombo("Spawn Type",2,"VoidSpawn");}
        else if(o.Type.Equals("RippleLevelFilter",StringComparison.OrdinalIgnoreCase))
        {
            Ensure(6);float mn=Math.Clamp(PF(4,0),0,5),mx=Math.Clamp(PF(5,0),0,5);
            if(RexImGui.SliderFloat("MIN Ripple Level",ref mn,0,5,"%.1f")){mn=MathF.Round(mn*10f)/10f;tok[4]=F(mn);changed=true;}
            if(RexImGui.SliderFloat("MAX Ripple Level",ref mx,0,5,"%.1f")){mx=MathF.Round(mx*10f)/10f;tok[5]=F(mx);changed=true;}
        }
        else if(o.Type.Equals("RippleEggFilter",StringComparison.OrdinalIgnoreCase))
        {Ensure(5);int pct=Math.Clamp((int)MathF.Floor(PF(4,0)*100f),0,100);if(RexImGui.SliderInt("Threshold",ref pct,0,100,"%d%%")){tok[4]=F(pct/100f);changed=true;}}
        else if(o.Type.Equals("RippleEggDestination",StringComparison.OrdinalIgnoreCase))
        {
            Ensure(6);string room=tok[4]??"";if(RexImGui.InputText("Destination Room",ref room,128)){tok[4]=room;changed=true;}bool always=PB(5);if(RexImGui.Checkbox(always?"Always":"Conditional",ref always)){tok[5]=always?"1":"0";changed=true;}
        }
        else if(o.Type.Equals("RippleTree",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("RippleStalk",StringComparison.OrdinalIgnoreCase))
        {
            bool tree=o.Type.Equals("RippleTree",StringComparison.OrdinalIgnoreCase);int baseCount=tree?5:3;Ensure(baseCount);int faceIndex=tree?4:2;bool left=(tok[faceIndex]??"").Equals("left",StringComparison.OrdinalIgnoreCase);
            if(RexImGui.Checkbox("Face Left",ref left)){tok[faceIndex]=left?"left":"right";changed=true;}
            if(tree){float start=Math.Clamp(PF(2,0),0,1),end=Math.Clamp(PF(3,.5f),0,1);int sp=(int)MathF.Floor(start*100),ep=(int)MathF.Floor(end*100);if(RexImGui.SliderInt("Sprout Start",ref sp,0,100,"%d%%")){tok[2]=F(sp/100f);changed=true;}if(RexImGui.SliderInt("Sprout End",ref ep,0,100,"%d%%")){tok[3]=F(ep/100f);changed=true;}float test=o.TransientFloats.TryGetValue("testRippleAmount",out var q)?q:1f;if(RexImGui.SliderFloat("Test Ripple Amount (Info)",ref test,0,1,"%.3f")){o.TransientFloats["testRippleAmount"]=test;changed=true;}}
            RexImGui.Separator();ImGuiNET.ImGui.TextUnformatted("Cosmetics");
            string[] keys={"spiralCoils","spiralAmount","droopy","depth","sinWidth","sinDist","sinOffset"};float[] maxs={10,1,1,30,20,100,100};string[] labels={"Coils","Spiral Amount","Droopy","Depth","Wave Width","Wave Length","Wave Offset"};
            var unknown=new List<string>();var vals=new Dictionary<string,float>(StringComparer.OrdinalIgnoreCase);for(int i=baseCount;i<tok.Count;i++){string a=tok[i]??"";int bar=a.IndexOf('|');if(bar>0&&float.TryParse(a[(bar+1)..],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)&&keys.Any(k=>k.Equals(a[..bar],StringComparison.OrdinalIgnoreCase)))vals[a[..bar]]=v;else if(!string.IsNullOrEmpty(a))unknown.Add(a);}
            for(int k=0;k<keys.Length;k++)
            {
                bool inherit=!vals.ContainsKey(keys[k]);bool oldInherit=inherit;if(RexImGui.Checkbox("Inherit##"+keys[k],ref inherit)){if(inherit)vals.Remove(keys[k]);else vals[keys[k]]=0;changed=true;}
                ImGuiNET.ImGui.SameLine();float v=vals.TryGetValue(keys[k],out var vv)?Math.Clamp(vv,0,maxs[k]):0;ImGuiNET.ImGui.BeginDisabled(inherit);if(RexImGui.SliderFloat(labels[k]+"##"+keys[k],ref v,0,maxs[k],maxs[k]<=1?"%.3f":"%.1f")){vals[keys[k]]=v;changed=true;}ImGuiNET.ImGui.EndDisabled();
            }
            if(changed){var rebuilt=tok.Take(baseCount).ToList();rebuilt.AddRange(unknown);foreach(string k in keys)if(vals.TryGetValue(k,out var v))rebuilt.Add(k+"|"+F(v));tok=rebuilt;}
        }
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);Touch();}
        return changed;
    }

    private bool DrawTimelineSelector(ObjectInstance o,List<string> tok,int fieldIndex,string label)
    {
        while(tok.Count<=fieldIndex)tok.Add("NULL");
        string raw=string.IsNullOrWhiteSpace(tok[fieldIndex])?"NULL":tok[fieldIndex];
        bool changed=false;
        string preview=RexTimelineCatalog.DisplayName(raw);
        if(RexImGui.BeginCombo(label,preview))
        {
            bool nullSelected=raw.Equals("NULL",StringComparison.OrdinalIgnoreCase);
            if(RexImGui.Selectable("NULL",nullSelected))
            {
                tok[fieldIndex]="NULL";changed=true;ResetDestinationAfterTimelineChange(o,tok,fieldIndex);
            }
            if(nullSelected)ImGuiNET.ImGui.SetItemDefaultFocus();
            foreach(string value in RexTimelineCatalog.Entries(raw))
            {
                bool selected=value.Equals(raw,StringComparison.OrdinalIgnoreCase);
                string display=RexTimelineCatalog.DisplayName(value);
                if(RexImGui.Selectable(display,selected))
                {
                    tok[fieldIndex]=value;changed=true;ResetDestinationAfterTimelineChange(o,tok,fieldIndex);
                }
                if(selected)ImGuiNET.ImGui.SetItemDefaultFocus();
            }
            RexImGui.Separator();
            if(RexImGui.Selectable("+  Add mod campaign...",false))
            {
                timelineAddObject=o;timelineAddField=fieldIndex;timelineAddBuffer="";timelineAddError="";
            }
            ImGuiNET.ImGui.EndCombo();
        }

        if(ReferenceEquals(timelineAddObject,o)&&timelineAddField==fieldIndex)
        {
            ImGuiNET.ImGui.Indent();
            ImGuiNET.ImGui.TextUnformatted("Exact campaign / timeline name");
            string input=timelineAddBuffer;
            if(RexImGui.InputText("##TimelineExactName"+fieldIndex,ref input,128))timelineAddBuffer=input;
            if(RexImGui.Button("Save##TimelineSave"+fieldIndex))
            {
                if(RexTimelineCatalog.AddCustom(timelineAddBuffer,out string saved,out string error))
                {
                    tok[fieldIndex]=saved;changed=true;ResetDestinationAfterTimelineChange(o,tok,fieldIndex);
                    Status="Saved custom timeline: "+saved;
                    timelineAddObject=null;timelineAddField=-1;timelineAddBuffer="";timelineAddError="";
                }
                else timelineAddError=error;
            }
            ImGuiNET.ImGui.SameLine();
            if(RexImGui.Button("Cancel##TimelineCancel"+fieldIndex))
            {
                timelineAddObject=null;timelineAddField=-1;timelineAddBuffer="";timelineAddError="";
            }
            if(!string.IsNullOrEmpty(timelineAddError))ImGuiNET.ImGui.TextDisabled(timelineAddError);
            ImGuiNET.ImGui.Unindent();
        }
        return changed;
    }

    private static void ResetDestinationAfterTimelineChange(ObjectInstance o,List<string> tok,int fieldIndex)
    {
        // Vanilla Watcher panels clear destination region/room/position whenever DEST timeline changes.
        // Source Timeline is an RVE-exposed serialized field and must not clear the destination.
        if(o==null)return;
        if(o.Type.Equals("WarpPoint",StringComparison.OrdinalIgnoreCase)&&fieldIndex==3)
        {
            while(tok.Count<=7)tok.Add("");tok[4]="NULL";tok[5]="NULL";tok[6]="NULL";tok[7]="NULL";
        }
        else if(o.Type.Equals("SpinningTopSpot",StringComparison.OrdinalIgnoreCase)&&fieldIndex==2)
        {
            while(tok.Count<=6)tok.Add("");tok[3]="NULL";tok[4]="NULL";tok[5]="NULL";tok[6]="NULL";
        }
    }

    private bool DrawGameplayParametersExact(ObjectInstance o)
    {
        if(o==null)return false;
        string t=o.Type??"";
        bool supported=t.Equals("Filter",StringComparison.OrdinalIgnoreCase)||t.Equals("CompetitiveFilter",StringComparison.OrdinalIgnoreCase)||t.Equals("PrinceFilter",StringComparison.OrdinalIgnoreCase)||t.Equals("ScavengerOutpost",StringComparison.OrdinalIgnoreCase)||t.Equals("VoidSpawnEgg",StringComparison.OrdinalIgnoreCase);
        if(!supported)return false;
        var tok=(o.RawData??"").Split('~').ToList();
        int need=t.Equals("Filter",StringComparison.OrdinalIgnoreCase)||t.Equals("CompetitiveFilter",StringComparison.OrdinalIgnoreCase)?5:t.Equals("PrinceFilter",StringComparison.OrdinalIgnoreCase)||t.Equals("ScavengerOutpost",StringComparison.OrdinalIgnoreCase)?7:5;
        while(tok.Count<need)tok.Add("");
        bool changed=false;
        static float PF(string v,float d=0)=>float.TryParse(v,NumberStyles.Any,CultureInfo.InvariantCulture,out var n)?n:d;
        static int PI(string v,int d=0)=>int.TryParse(v,NumberStyles.Any,CultureInfo.InvariantCulture,out var n)?n:d;
        static string FF(float v)=>v.ToString(CultureInfo.InvariantCulture);

        if(t.Equals("Filter",StringComparison.OrdinalIgnoreCase))
        {
            // FilterData.ToString serializes the EXCLUDED slugcats, not the enabled ones.
            // Hidden/unplayable entries are intentionally absent, matching SlugcatStats.HiddenOrUnplayableSlugcat.
            string[] cats={"White","Yellow","Red","Gourmand","Artificer","Rivulet","Spear","Saint","Watcher"};
            string rawAvailability=tok[4]??"";
            HashSet<string> excluded;
            // FilterData.FromString has a legacy digit-string path. ParsePlayerAvailability clears
            // the list and maps bits 0/1/2/3 to White/Yellow/Red/Night; all newer playable slugcats
            // therefore remain unavailable. Once edited, FilterData.ToString writes modern exclusions.
            bool legacyAvailability=rawAvailability.Length>0&&rawAvailability.All(char.IsDigit);
            if(legacyAvailability)
            {
                var available=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if(rawAvailability.Length>0&&rawAvailability[0]=='1')available.Add("White");
                if(rawAvailability.Length>1&&rawAvailability[1]=='1')available.Add("Yellow");
                if(rawAvailability.Length>2&&rawAvailability[2]=='1')available.Add("Red");
                excluded=new HashSet<string>(cats.Where(x=>!available.Contains(x)),StringComparer.OrdinalIgnoreCase);
            }
            else excluded=new HashSet<string>(rawAvailability.Split('|',StringSplitOptions.RemoveEmptyEntries),StringComparer.OrdinalIgnoreCase);
            ImGuiNET.ImGui.TextUnformatted("Placable Filter");
            for(int i=0;i<cats.Length;i++)
            {
                bool enabled=!excluded.Contains(cats[i]);
                string text=enabled?(cats[i].Length>=2?cats[i][..2]:cats[i]):"--";
                if(RexImGui.Button(text+"##FilterPlayer"+i,new Vector2(24,22)))
                {
                    if(enabled)excluded.Add(cats[i]);else excluded.Remove(cats[i]);changed=true;
                }
                if(ImGuiNET.ImGui.IsItemHovered())RexImGui.SetTooltip(RexTimelineCatalog.DisplayName(cats[i])+(enabled?" (enabled)":" (excluded)"));
                if((i+1)%9!=0)ImGuiNET.ImGui.SameLine();
            }
            if(changed)
            {
                // Preserve unknown/modded exclusions from modern authored data. Legacy digit
                // strings intentionally convert to FilterData.ToString's current exclusion format.
                var ordered=new List<string>();
                if(!legacyAvailability)foreach(string q in rawAvailability.Split('|',StringSplitOptions.RemoveEmptyEntries))if(excluded.Contains(q)&&!ordered.Contains(q,StringComparer.OrdinalIgnoreCase))ordered.Add(q);
                foreach(string q in cats)if(excluded.Contains(q)&&!ordered.Contains(q,StringComparer.OrdinalIgnoreCase))ordered.Add(q);
                tok[4]=string.Join("|",ordered);
            }
        }
        else if(t.Equals("CompetitiveFilter",StringComparison.OrdinalIgnoreCase))
        {
            ImGuiNET.ImGui.TextUnformatted("CompFilter");
            string name=string.IsNullOrEmpty(tok[4])?"NONE":tok[4];
            // Vanilla fills a SelectPanel from CompetitiveGameSession.spawnFilters. Standalone RVE has no
            // arena session, so retain the exact serialized name while exposing it as text instead of inventing groups.
            if(RexImGui.InputText("Spawn Filter",ref name,256)){tok[4]=string.IsNullOrWhiteSpace(name)?"NONE":name;changed=true;}
            ImGuiNET.ImGui.TextDisabled("Runtime activation requires a CompetitiveGameSession spawn-filter roll.");
        }
        else if(t.Equals("PrinceFilter",StringComparison.OrdinalIgnoreCase))
        {
            int stage=Math.Clamp(PI(tok[4]),0,3);bool ge=tok[5]=="1";bool post=tok[6]=="1";
            string[] stageText={"Not Bloomed","Slightly Bloomed","Almost Bloomed","Fully Bloomed"};
            ImGuiNET.ImGui.TextUnformatted("Placable Prince Filter");
            ImGuiNET.ImGui.SetNextItemWidth(ParamControlWidth());
            if(RexImGui.SliderInt("Stage",ref stage,0,3," ")){tok[4]=stage.ToString(CultureInfo.InvariantCulture);changed=true;}
            ImGuiNET.ImGui.SameLine();ImGuiNET.ImGui.TextUnformatted(stageText[stage]);
            if(RexImGui.Button((ge?"Greater or Equal":"Less or Equal")+"##PrinceMode")){ge=!ge;tok[5]=ge?"1":"0";changed=true;}
            ImGuiNET.ImGui.SameLine();
            if(RexImGui.Button((post?"Postgame Only":"Any Time")+"##PrincePost")){post=!post;tok[6]=post?"1":"0";changed=true;}
        }
        else if(t.Equals("ScavengerOutpost",StringComparison.OrdinalIgnoreCase))
        {
            float dir=Math.Clamp(PF(tok[4]),0f,1f);float shown=-100f+dir*200f;int skull=Math.Clamp(PI(tok[5]),0,100),pearls=Math.Clamp(PI(tok[6]),0,100);
            ImGuiNET.ImGui.TextUnformatted("Scavenger Outpost");
            // Vanilla slider stores a continuous 0..1 nub and only truncates its NumberText to
            // Mathf.Lerp(-100,100,nub). Keep the continuous value; %.0f is display-only.
            if(RexImGui.SliderFloat("Direction",ref shown,-100f,100f,"%.0f")){tok[4]=FF(Math.Clamp((shown+100f)/200f,0f,1f));changed=true;}
            if(RexImGui.SliderInt("Skull Seed",ref skull,0,100,"%d")){tok[5]=skull.ToString(CultureInfo.InvariantCulture);changed=true;}
            if(RexImGui.SliderInt("Pearls Seed",ref pearls,0,100,"%d")){tok[6]=pearls.ToString(CultureInfo.InvariantCulture);changed=true;}
        }
        else if(t.Equals("VoidSpawnEgg",StringComparison.OrdinalIgnoreCase))
        {
            int mn=Math.Clamp(PI(tok[2],2),0,50),mx=Math.Clamp(PI(tok[3],3),0,50),exit=Math.Max(0,PI(tok[4]));
            // ConsumableSlider.Refresh() makes BOTH nubs sit at 0 and shows N/A whenever
            // minRegen==0. maxRegen is still serialized and can be changed by dragging.
            int minUi=mn==0?0:mn;string fmt=mn==0?"N/A":"%d";
            if(RexImGui.SliderInt("Min Cycles",ref minUi,0,50,fmt)){mn=Math.Min(minUi,mx);tok[2]=mn.ToString(CultureInfo.InvariantCulture);changed=true;}
            int maxUi=mn==0?0:mx;fmt=mn==0?"N/A":"%d";
            if(RexImGui.SliderInt("Max Cycles",ref maxUi,0,50,fmt)){mx=Math.Max(maxUi,mn);tok[3]=mx.ToString(CultureInfo.InvariantCulture);changed=true;}
            // The vanilla button wraps at abstractRoom.connections.Length and draws a red line to
            // ShortcutLeadingToNode(exit). RVE has no abstract-world connection/node graph, so keep
            // the exact serialized node index editable without inventing a fake connection count.
            if(RexImGui.Button("Exit: "+exit+"##VoidSpawnExit")){exit++;tok[4]=exit.ToString(CultureInfo.InvariantCulture);changed=true;}
        }
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);Touch();}
        return true;
    }

    public bool DrawObjectParameters(ObjectInstance o)
    {
        if(o==null)return false;
        if(o.Type.Equals("Filter",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CompetitiveFilter",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("PrinceFilter",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("ScavengerOutpost",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("VoidSpawnEgg",StringComparison.OrdinalIgnoreCase))return DrawGameplayParametersExact(o);
        if(IsRippleCustomPanelType(o.Type))return DrawRippleParametersExact(o);
        if(o.Type.Equals("Rainbow",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("RainbowNoFade",StringComparison.OrdinalIgnoreCase))return DrawRainbowParametersExact(o);
        if(o.Type.Equals("CustomDecal",StringComparison.OrdinalIgnoreCase))return DrawCustomDecalParametersExact(o);
        if(o.Type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase))return DrawUrbanCandlesParametersExact(o);
        if(o.Type.Equals("FloatingDebris",StringComparison.OrdinalIgnoreCase))return DrawFloatingDebrisParametersExact(o);
        if(o.Type.Equals("FlameJet",StringComparison.OrdinalIgnoreCase))return DrawFlameJetParametersExact(o);
        if(o.Type.Equals("WallLight",StringComparison.OrdinalIgnoreCase))return DrawWallLightParametersExact(o);
        if(o.Type.Equals("DayNightSettings",StringComparison.OrdinalIgnoreCase))return DrawDayNightParametersExact(o);
        if(o.Type.Equals("LocalBlizzard",StringComparison.OrdinalIgnoreCase))return DrawLocalBlizzardParametersExact(o);
        if(o.Type.Equals("CellDistortion",StringComparison.OrdinalIgnoreCase))return DrawCellDistortionParametersExact(o);
        if(o.Type.Equals("EnergySwirl",StringComparison.OrdinalIgnoreCase))return DrawEnergySwirlParametersExact(o);
        if(o.Type.Equals("InsectGroup",StringComparison.OrdinalIgnoreCase))return DrawInsectGroupParametersExact(o);
        if(o.Type.Equals("LightningMachine",StringComparison.OrdinalIgnoreCase))return DrawLightningMachineParametersExact(o);
        if(o.Type.Equals("CosmeticRipple",StringComparison.OrdinalIgnoreCase))return DrawCosmeticRippleParametersExact(o);
        var def=VanillaPlacedObjectManifest.Get(o.Type);
        // The vanilla mini-window is defined by the Representation's Panel/ControlPanel,
        // NOT by every serialized token in PlacedObject.Data. Spatial vectors such as
        // handlePos, handles[], panelPos and direction handles belong to gizmos and must
        // not leak into the parameter panel.
        string[] vanillaPanelFields=VanillaObjectPanelManifest.GetFields(o.Type);
        if(vanillaPanelFields.Length==0)
        {
            ImGuiNET.ImGui.TextDisabled("This vanilla Representation has no editable parameter panel.");
            return false;
        }
        if(def.Fields.Length==0)
        {
            ImGuiNET.ImGui.TextDisabled("Vanilla panel exists, but this Data layout is not mapped yet.");
            return false;
        }

        int max=def.Fields.Max(f=>f.Index);
        var tok=(o.RawData??"").Split('~').ToList();
        while(tok.Count<=max)tok.Add("");
        bool changed=false;

        // Preserve the exact parameter order verified from the 1.11.8 Representation panel.
        foreach(string fieldName in vanillaPanelFields)
        {
            var f=def.Fields.FirstOrDefault(q=>q.Name.Equals(fieldName,StringComparison.OrdinalIgnoreCase));
            if(f==null||f.Index<0||f.Index>=tok.Count)continue;
            string label=Pretty(f.Name);
            if(o.Type.Equals("SandGrubNetwork",StringComparison.OrdinalIgnoreCase))
            {
                if(f.Name.Equals("adultChance",StringComparison.OrdinalIgnoreCase))label="Adult Chance";
                else if(f.Name.Equals("density",StringComparison.OrdinalIgnoreCase))label="Density";
                else if(f.Name.Equals("chance",StringComparison.OrdinalIgnoreCase))label="Spawn Chance";
                else if(f.Name.Equals("minRegen",StringComparison.OrdinalIgnoreCase))label="Min Cycles";
                else if(f.Name.Equals("maxRegen",StringComparison.OrdinalIgnoreCase))label="Max Cycles";
            }
            string val=tok[f.Index];
            if(string.IsNullOrEmpty(val) && !string.IsNullOrEmpty(f.DefaultValue))val=tok[f.Index]=f.DefaultValue;
            if(f.Kind=="float")
            {
                float v=ParseFloat(val);
                // Vanilla keeps these as normalized floats but displays/edits a discrete integer
                // derived from them in NumberText. Preserve storage while matching the DevTools UI.
                if(o.Type.Equals("LocalBlizzard",StringComparison.OrdinalIgnoreCase)&&f.Name.Equals("angle",StringComparison.OrdinalIgnoreCase))
                {
                    int deg=(int)(Math.Clamp(v,0f,1f)*360f);if(RexImGui.SliderInt(label,ref deg,0,360,"%d")){tok[f.Index]=F(deg/360f);changed=true;}continue;
                }
                if(o.Type.Equals("UrbanLife",StringComparison.OrdinalIgnoreCase)&&f.Name.Equals("nLayers",StringComparison.OrdinalIgnoreCase))
                {
                    int layers=(int)(Math.Clamp(v,0f,1f)*100f);if(RexImGui.SliderInt(label,ref layers,0,100,"%d")){tok[f.Index]=F(layers/100f);changed=true;}continue;
                }
                if(o.Type.Equals("EnergySwirl",StringComparison.OrdinalIgnoreCase)&&f.Name.Equals("depth",StringComparison.OrdinalIgnoreCase))
                {
                    int depth=(int)(Math.Clamp(v,0f,1f)*30f);if(RexImGui.SliderInt(label,ref depth,0,30,"%d")){tok[f.Index]=F(depth/30f);changed=true;}continue;
                }
                if(o.Type.Equals("AetherRainbow",StringComparison.OrdinalIgnoreCase)&&f.Name.Equals("specterOffset",StringComparison.OrdinalIgnoreCase))
                {
                    // Vanilla stores the slider nub as 0..1, but NumberText displays nub-0.5.
                    float shown=Math.Clamp(v,0f,1f)-0.5f;
                    if(SliderNumberText(label,ref shown,-0.5f,0.5f,NumberText(shown))){tok[f.Index]=F(Math.Clamp(shown+0.5f,0f,1f));changed=true;}continue;
                }
                if(o.Type.Equals("AdjustableFan",StringComparison.OrdinalIgnoreCase))
                {
                    if(f.Name.Equals("speed",StringComparison.OrdinalIgnoreCase)){int shown=(int)MathF.Round(-100f+Math.Clamp(v,0,1)*200f);if(RexImGui.SliderInt(label,ref shown,-100,100,"%d")){tok[f.Index]=F((shown+100f)/200f);changed=true;}continue;}
                    if(f.Name.Equals("scale",StringComparison.OrdinalIgnoreCase)||f.Name.Equals("depth",StringComparison.OrdinalIgnoreCase)){int shown=(int)MathF.Round(Math.Clamp(v,0,1)*100f);if(RexImGui.SliderInt(label,ref shown,0,100,"%d")){tok[f.Index]=F(shown/100f);changed=true;}continue;}
                }
                if(o.Type.Equals("HugeTurbine",StringComparison.OrdinalIgnoreCase))
                {
                    if(f.Name.Equals("speed",StringComparison.OrdinalIgnoreCase)){int shown=(int)MathF.Round(-100f+Math.Clamp(v,0,1)*200f);if(RexImGui.SliderInt(label,ref shown,-100,100,"%d")){tok[f.Index]=F((shown+100f)/200f);changed=true;}continue;}
                    if(f.Name.Equals("depth",StringComparison.OrdinalIgnoreCase)){int shown=(int)MathF.Round(Math.Clamp(v,0,1)*30f);if(RexImGui.SliderInt(label,ref shown,0,30,"%d")){tok[f.Index]=F(shown/30f);changed=true;}continue;}
                }
                if(VanillaObjectNumericRanges.TryGet(o.Type,f.Name,out var r))
                {
                    v=Math.Clamp(v,r.Min,r.Max);
                    bool pct=VanillaObjectValueDisplay.IsPercent(o.Type,f.Name);
                    bool sliderChanged;
                    if(pct && r.Min==0f && r.Max==1f)
                    {
                        // Vanilla keeps the data as 0..1, but its NumberText is an integer percent.
                        int percent=(int)MathF.Round(v*100f);
                        sliderChanged=RexImGui.SliderInt(label,ref percent,0,100,"%d%%");
                        if(sliderChanged)v=percent/100f;
                    }
                    else if(r.Integer)
                    {
                        int iv=(int)MathF.Round(v),lo=(int)MathF.Round(r.Min),hi=(int)MathF.Round(r.Max);
                        sliderChanged=RexImGui.SliderInt(label,ref iv,lo,hi,"%d");
                        if(sliderChanged)v=iv;
                    }
                    else
                    {
                        // Vanilla Slider.NumberText is independent from the stored float.  The old
                        // RVE path fed .NET-style format strings (for example "0.###") to ImGui's
                        // printf formatter, which made many values look frozen/rounded.  Keep the
                        // same raw value/range and only correct the visible NumberText.
                        string display=VanillaObjectValueDisplay.Text(o.Type,f.Name,v);
                        ImGuiNET.ImGui.SetNextItemWidth(ParamControlWidth());
                        sliderChanged=RexImGui.SliderFloat(label,ref v,r.Min,r.Max," ");
                        ImGuiNET.ImGui.SameLine();ImGuiNET.ImGui.TextUnformatted(display);
                    }
                    if(sliderChanged)
                    {
                        // TowerCrabSpawner's two layer sliders are coupled in vanilla.
                        if(o.Type.Equals("TowerCrabSpawner",StringComparison.OrdinalIgnoreCase)&&f.Name.Equals("minLayer",StringComparison.OrdinalIgnoreCase))
                        {
                            var other=def.Fields.FirstOrDefault(q=>q.Name.Equals("maxLayer",StringComparison.OrdinalIgnoreCase));
                            if(other!=null&&other.Index<tok.Count){float ov=ParseFloat(tok[other.Index]);if(v>ov)tok[other.Index]=F(v);}
                        }
                        else if(o.Type.Equals("TowerCrabSpawner",StringComparison.OrdinalIgnoreCase)&&f.Name.Equals("maxLayer",StringComparison.OrdinalIgnoreCase))
                        {
                            var other=def.Fields.FirstOrDefault(q=>q.Name.Equals("minLayer",StringComparison.OrdinalIgnoreCase));
                            if(other!=null&&other.Index<tok.Count){float ov=ParseFloat(tok[other.Index]);if(v<ov)tok[other.Index]=F(v);}
                        }
                        tok[f.Index]=F(v);changed=true;
                    }
                }
                else
                {
                    // Vanilla numeric fields without a bounded Slider (for example IntegerControl-style
                    // palette selectors) are intentionally not given an invented range.
                    if(RexImGui.InputFloat(label,ref v)){tok[f.Index]=F(v);changed=true;}
                }
            }
            else if(f.Kind=="int")
            {
                int v=0;int.TryParse(val,NumberStyles.Any,CultureInfo.InvariantCulture,out v);
                if(VanillaObjectNumericRanges.TryGet(o.Type,f.Name,out var r))
                {
                    int lo=(int)MathF.Round(r.Min),hi=(int)MathF.Round(r.Max);v=Math.Clamp(v,lo,hi);
                    // ConsumableRepresentation shows BOTH cycle sliders as "N/A" whenever minRegen
                    // is zero, while keeping the nub at zero and still allowing it to be dragged.
                    string intFormat="%d";
                    if((f.Name.Equals("minRegen",StringComparison.OrdinalIgnoreCase)||f.Name.Equals("maxRegen",StringComparison.OrdinalIgnoreCase)))
                    {
                        var minField=def.Fields.FirstOrDefault(q=>q.Name.Equals("minRegen",StringComparison.OrdinalIgnoreCase));
                        if(minField!=null&&minField.Index<tok.Count&&int.TryParse(tok[minField.Index],NumberStyles.Any,CultureInfo.InvariantCulture,out var minCycles)&&minCycles==0)intFormat="N/A";
                    }
                    if(RexImGui.SliderInt(label,ref v,lo,hi,intFormat))
                    {
                        // Preserve the coupling in ConsumableRepresentation: min can never exceed max,
                        // and max can never go below min.
                        if(f.Name.Equals("minRegen",StringComparison.OrdinalIgnoreCase))
                        {
                            var other=def.Fields.FirstOrDefault(q=>q.Name.Equals("maxRegen",StringComparison.OrdinalIgnoreCase));
                            if(other!=null&&other.Index<tok.Count&&int.TryParse(tok[other.Index],NumberStyles.Any,CultureInfo.InvariantCulture,out var mx))v=Math.Min(v,mx);
                        }
                        else if(f.Name.Equals("maxRegen",StringComparison.OrdinalIgnoreCase))
                        {
                            var other=def.Fields.FirstOrDefault(q=>q.Name.Equals("minRegen",StringComparison.OrdinalIgnoreCase));
                            if(other!=null&&other.Index<tok.Count&&int.TryParse(tok[other.Index],NumberStyles.Any,CultureInfo.InvariantCulture,out var mn))v=Math.Max(v,mn);
                        }
                        tok[f.Index]=v.ToString(CultureInfo.InvariantCulture);changed=true;
                    }
                }
                else
                {
                    if(RexImGui.InputInt(label,ref v)){tok[f.Index]=v.ToString(CultureInfo.InvariantCulture);changed=true;}
                }
            }
            else if(f.Kind=="bool")
            {
                bool v=val.Equals(f.TrueValue,StringComparison.OrdinalIgnoreCase)||val=="1"||val.Equals("true",StringComparison.OrdinalIgnoreCase)||val.Equals("Y",StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Checkbox(label,ref v)){tok[f.Index]=v?f.TrueValue:f.FalseValue;changed=true;}
            }
            else if(f.Kind=="string"&&(f.Name.Equals("sourceTimeline",StringComparison.OrdinalIgnoreCase)||f.Name.Equals("destTimeline",StringComparison.OrdinalIgnoreCase)))
            {
                if(DrawTimelineSelector(o,tok,f.Index,label))changed=true;
            }
            else if(f.Kind=="enum"&&f.Options.Length>0)
            {
                int sel=Array.FindIndex(f.Options,q=>q.Equals(val,StringComparison.OrdinalIgnoreCase));
                if(sel<0)sel=0;
                string preview=sel<f.Options.Length?f.Options[sel]:val;
                if(RexImGui.BeginCombo(label,preview))
                {
                    for(int j=0;j<f.Options.Length;j++)
                    {
                        bool selected=j==sel;
                        if(RexImGui.Selectable(f.Options[j],selected)){tok[f.Index]=f.Options[j];changed=true;}
                        if(selected)ImGuiNET.ImGui.SetItemDefaultFocus();
                    }
                    ImGuiNET.ImGui.EndCombo();
                }
            }
            else
            {
                string v=val;if(RexImGui.InputText(label,ref v,1024)){tok[f.Index]=v;changed=true;}
            }
        }
        if(changed){o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);}
        return changed;

        static float ParseFloat(string v)=>float.TryParse(v,NumberStyles.Any,CultureInfo.InvariantCulture,out var n)?n:0f;
        static string F(float v)=>v.ToString(CultureInfo.InvariantCulture);
        static string Pretty(string v)
        {
            if(string.IsNullOrWhiteSpace(v))return "Value";
            string s=v.Replace("["," ").Replace("]","").Replace("."," ");
            var b=new System.Text.StringBuilder();
            for(int i=0;i<s.Length;i++){char c=s[i];if(i>0&&char.IsUpper(c)&&char.IsLower(s[i-1]))b.Append(' ');b.Append(c);}
            return b.ToString().Trim();
        }
    }

    private bool DrawCosmeticRippleParametersExact(ObjectInstance o)
    {
        // Rain World 1.11.8 Watcher.CosmeticRippleRepresentation.CosmeticRipplePanel.
        // The vanilla panel exposes exactly four normalized continuous sliders followed by
        // three toggles.  NumberText is only presentation: (int)(nubPos * 100); the stored
        // float remains the full 0..1 nub value (it is NOT quantized to integer percent).
        // CosmeticRippleData.ToString() serializes bools via bool.ToString(), therefore
        // canonical data must be "True"/"False".  Writing "1"/"0" makes
        // CosmeticRippleData.FromString() call bool.Parse("1"), which throws in Rain World.
        var tok=(o.RawData??"").Split('~').ToList();
        string[] defaults={"0","0","-100","0",F(o.Pos.X),F(o.Pos.Y),F(o.Handle.Length()),"0.5","1","False","0.5","False","0","False","-1","0","False"};
        while(tok.Count<17)tok.Add(defaults[tok.Count]);
        bool changed=false;
        float P(int i,float d){return float.TryParse(tok[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?Math.Clamp(v,0f,1f):d;}
        bool B(int i){string v=tok[i];return v.Equals("True",StringComparison.OrdinalIgnoreCase)||v=="1"||v.Equals("Y",StringComparison.OrdinalIgnoreCase);}
        bool Slider(string label,int index,float fallback)
        {
            float v=P(index,fallback);
            ImGuiNET.ImGui.SetNextItemWidth(ParamControlWidth());
            bool c=RexImGui.SliderFloat(label,ref v,0f,1f," ");
            ImGuiNET.ImGui.SameLine();
            ImGuiNET.ImGui.TextUnformatted(((int)(v*100f)).ToString(CultureInfo.InvariantCulture));
            if(c){tok[index]=F(Math.Clamp(v,0f,1f));changed=true;}
            return c;
        }
        Slider("Squish",12,0f);
        Slider("Depth mix",10,0.5f);
        Slider("FallOff",7,0.5f);
        Slider("Intensity",8,1f);
        bool inv=B(9);if(RexImGui.Checkbox("Is inverted",ref inv)){tok[9]=inv?"True":"False";changed=true;}
        ImGuiNET.ImGui.SameLine();
        bool sq=B(11);if(RexImGui.Checkbox("Shape: square",ref sq)){tok[11]=sq?"True":"False";changed=true;}
        bool trail=B(13);if(RexImGui.Checkbox("Leaves trail",ref trail)){tok[13]=trail?"True":"False";changed=true;}
        if(changed)
        {
            // CosmeticRippleRepresentation.Refresh keeps these authored/spatial fields synced.
            tok[4]=F(o.Pos.X);tok[5]=F(o.Pos.Y);tok[6]=F(o.Handle.Length());
            // Normalize every serialized bool to the exact bool.ToString() form used by vanilla.
            tok[9]=B(9)?"True":"False";tok[11]=B(11)?"True":"False";tok[13]=B(13)?"True":"False";tok[16]=B(16)?"True":"False";
            o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);
        }
        return changed;
        static string F(float v)=>v.ToString(CultureInfo.InvariantCulture);
    }

    public void CommitObjectData(ObjectInstance o,int changedHandle=-99)
    {
        if(o==null)return;
        var def=VanillaPlacedObjectManifest.Get(o.Type);
        bool terrainSpline=o.Type.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase);
        if(def.Fields.Length==0&&!terrainSpline){Touch();return;}
        int max=def.Fields.Length==0?-1:def.Fields.Max(f=>f.Index);
        var tok=(o.RawData??"").Split('~').ToList();
        while(tok.Count<=max)tok.Add("");
        string F(float v)=>v.ToString(CultureInfo.InvariantCulture);

        // Watcher DevTools representations keep Data.pos synchronized with PlacedObject.pos
        // every frame (AetherRainbow/FlameJet/WallLight/UrbanLife/UrbanLifePath/etc.).
        // RVE moves ObjectInstance.Pos independently, so mirror that vanilla contract here
        // before re-decoding RawData; otherwise stale serialized 0,0 makes runtime preview
        // objects jump to the lower-left/corner instead of following their gizmo.
        int posXIndex=-1,posYIndex=-1;
        foreach(var f in def.Fields)
        {
            if(f.Name.Equals("pos.x",StringComparison.OrdinalIgnoreCase))posXIndex=f.Index;
            else if(f.Name.Equals("pos.y",StringComparison.OrdinalIgnoreCase))posYIndex=f.Index;
        }
        if(o.Type.Equals("FluxWaterfall",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("FluxDrain",StringComparison.OrdinalIgnoreCase))
            o.Pos=new Vector2(MathF.Round(o.Pos.X/20f)*20f,MathF.Round(o.Pos.Y/20f)*20f); // WaterFlowRepresentation.Refresh
        if(posXIndex>=0&&posYIndex>=0)
        {
            while(tok.Count<=Math.Max(posXIndex,posYIndex))tok.Add("");
            tok[posXIndex]=F(o.Pos.X);
            tok[posYIndex]=F(o.Pos.Y);
        }

        // DevInterface.WeaverSpotRepresentation.Refresh normalizes its direction handle to the
        // fixed 460px body length every frame and writes that normalized vector back to Data.
        if(o.Type.Equals("WeaverSpot",StringComparison.OrdinalIgnoreCase)&&o.HasPrimaryHandle)
        {
            if(o.Handle.LengthSquared()<.000001f)o.Handle=new Vector2(0,460);
            else o.Handle=Vector2.Normalize(o.Handle)*460f;
        }
        if(o.HasPrimaryHandle&&o.PrimaryTokenX>=0&&o.PrimaryTokenY>=0)
        {
            tok[o.PrimaryTokenX]=F(o.Handle.X);tok[o.PrimaryTokenY]=F(o.Handle.Y);o.Radius=o.Handle.Length();
        }
        // Watcher.CosmeticRippleRepresentation.Refresh: Data.scale is always the handle magnitude.
        if(o.Type.Equals("CosmeticRipple",StringComparison.OrdinalIgnoreCase))
        {
            while(tok.Count<=6)tok.Add("");tok[6]=F(o.Handle.Length());
        }
        if(o.Type.Equals("FloatingDebris",StringComparison.OrdinalIgnoreCase)&&changedHandle>0&&changedHandle-1<o.HandleNames.Length)
        {
            while(tok.Count<=16)tok.Add("");
            List<float> fx=FDList(tok[8],-50f),fy=FDList(tok[9],50f),scatter=FDList(tok[10],.5f),depth=FDList(tok[11]),scale=FDList(tok[12]);
            int n=Math.Max(1,new[]{fx.Count,fy.Count,scatter.Count,depth.Count,scale.Count}.Max());
            void Pad(List<float> l,float d){while(l.Count<n)l.Add(l.Count>0?l[^1]:d);if(l.Count>n)l.RemoveRange(n,l.Count-n);}
            Pad(fx,-50f);Pad(fy,50f);Pad(scatter,.5f);Pad(depth,0);Pad(scale,0);List<Vector4> extra=FDVec4List(tok[15],n);
            int hi=changedHandle-1;string hn=o.HandleNames[hi];int colon=hn.LastIndexOf(':');
            if(colon>0&&int.TryParse(hn[(colon+1)..],NumberStyles.Any,CultureInfo.InvariantCulture,out int pi)&&pi>=0&&pi<n)
            {
                string kind=hn[..colon];Vector2 hp=o.Handles[hi];
                int cpi=Array.FindIndex(o.HandleNames,q=>q.Equals($"cp:{pi}",StringComparison.OrdinalIgnoreCase));Vector2 cp=cpi>=0?o.Handles[cpi]:new Vector2(fx[pi],fy[pi]);
                if(kind.Equals("cp",StringComparison.OrdinalIgnoreCase)){fx[pi]=hp.X;fy[pi]=hp.Y;}
                else if(kind.Equals("scatter",StringComparison.OrdinalIgnoreCase))scatter[pi]=(hp.Y-cp.Y)*.01f;
                else if(kind.Equals("depth",StringComparison.OrdinalIgnoreCase))depth[pi]=(hp.X-cp.X)*.01f;
                else if(kind.Equals("scale",StringComparison.OrdinalIgnoreCase))scale[pi]=(hp.X-cp.X)*.01f;
                else
                {
                    float v=(hp.X-cp.X)*.01f;Vector4 e=extra[pi];
                    if(kind=="extra0")e.X=v;else if(kind=="extra1")e.Y=v;else if(kind=="extra2")e.Z=v;else if(kind=="extra3")e.W=v;extra[pi]=e;
                }
                tok[8]=FDJoin(fx);tok[9]=FDJoin(fy);tok[10]=FDJoin(scatter);tok[11]=FDJoin(depth);tok[12]=FDJoin(scale);tok[15]=FDJoin4(extra);
            }
        }
        if(o.Type.Equals("SpawnMigrationStream",StringComparison.OrdinalIgnoreCase)&&changedHandle>0&&changedHandle-1<o.HandleNames.Length)
        {
            string[] st=(o.RawData??"").Split('~');var sl=st.ToList();while(sl.Count<8)sl.Add("");
            int H(string name)=>Array.FindIndex(o.HandleNames,n=>n.Equals(name,StringComparison.OrdinalIgnoreCase));string V(Vector2 v)=>F(v.X)+"^"+F(v.Y);
            int pb=H("splinePosB"),ha=H("splineHandleA"),hb=H("splineHandleB");if(pb>=0)sl[0]=V(o.Handles[pb]);if(ha>=0)sl[1]=V(o.Handles[ha]);if(hb>=0)sl[2]=V(o.Handles[hb]);
            var mids=new List<string>();for(int mi=0;;mi++){int m=H($"splineMid:{mi}");if(m<0)break;int m1=H($"splineMid1:{mi}"),m2=H($"splineMid2:{mi}");Vector2 mp=o.Handles[m];Vector2 d1=m1>=0?o.Handles[m1]-mp:Vector2.UnitX*20,d2=m2>=0?o.Handles[m2]-mp:-Vector2.UnitX*20;float l1=d1.Length(),l2=d2.Length();Vector2 basis=d1.LengthSquared()>.000001f?Vector2.Normalize(d1):(d2.LengthSquared()>.000001f?-Vector2.Normalize(d2):Vector2.UnitX);float ang=MathF.Atan2(basis.X,basis.Y)*180f/MathF.PI-90f;mids.Add($"{F(mp.X)}^{F(mp.Y)}^{F(ang)}^{F(l1)}^{F(l2)}");}
            sl[3]=string.Join("|",mids);o.RawData=string.Join("~",sl);tok=sl;
        }
        if((o.Type.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase))&&changedHandle>0&&changedHandle-1<o.HandleNames.Length)
        {
            string[] st=(o.RawData??"").Split('~');var sl=st.ToList();while(sl.Count<5)sl.Add("");
            int H(string name)=>Array.FindIndex(o.HandleNames,n=>n.Equals(name,StringComparison.OrdinalIgnoreCase));
            string V(Vector2 v)=>F(v.X)+"^"+F(v.Y);
            int pb=H("splinePosB"),ha=H("splineHandleA"),hb=H("splineHandleB"),bo=H("splineBottom");
            if(pb>=0)sl[1]=V(o.Handles[pb]);if(ha>=0)sl[2]=V(o.Handles[ha]);if(hb>=0)sl[3]=V(o.Handles[hb]);if(bo>=0)sl[0]=F(Math.Max(0,-o.Handles[bo].Y));
            var mids=new List<string>();
            for(int mi=0;;mi++)
            {
                int m=H($"splineMid:{mi}");if(m<0)break;int m1=H($"splineMid1:{mi}"),m2=H($"splineMid2:{mi}");Vector2 mp=o.Handles[m];Vector2 d1=m1>=0?o.Handles[m1]-mp:Vector2.UnitX*20, d2=m2>=0?o.Handles[m2]-mp:-Vector2.UnitX*20;
                float l1=d1.Length(),l2=d2.Length();Vector2 basis=d1.LengthSquared()>.000001f?Vector2.Normalize(d1):(d2.LengthSquared()>.000001f?-Vector2.Normalize(d2):Vector2.UnitX);
                // dir1 = DegToVec(angle+90). VecToDeg(v)=atan2(x,y), therefore angle=VecToDeg(dir1)-90.
                float ang=MathF.Atan2(basis.X,basis.Y)*180f/MathF.PI-90f;
                mids.Add($"{F(mp.X)}^{F(mp.Y)}^{F(ang)}^{F(l1)}^{F(l2)}");
            }
            sl[4]=string.Join("|",mids);o.RawData=string.Join("~",sl);tok=sl;
        }
        for(int i=0;i<o.Handles.Length&&i<o.HandleTokenX.Length&&i<o.HandleTokenY.Length;i++)
        {
            int tx=o.HandleTokenX[i],ty=o.HandleTokenY[i];
            if(ty==-3)continue; // packed FloatingDebris child/control-point handle; handled above
            if(ty==-4)continue; // BezierSpline control; handled above
            if(ty==-2 && tx>=0)
            {
                // Derived scalar handles are only written when that exact gizmo is dragged.
                // Moving the object or its primary handle must preserve the existing scalar value.
                if(changedHandle!=-99 && changedHandle!=i+1) continue;
                string hn=i<o.HandleNames.Length?o.HandleNames[i]:"";
                float scalar;
                if(o.Type.Equals("TerrainHandle",StringComparison.OrdinalIgnoreCase)&&hn.Equals("backHeight",StringComparison.OrdinalIgnoreCase)) scalar=o.Handles[i].Y;
                else if(o.Type.Equals("SuperSlope",StringComparison.OrdinalIgnoreCase)&&hn.Equals("bottom",StringComparison.OrdinalIgnoreCase)) scalar=Math.Max(10f,-o.Handles[i].Y);
                else if(o.Type.Equals("WaterCurrent",StringComparison.OrdinalIgnoreCase)&&o.HasPrimaryHandle)
                {
                    Vector2 dir=o.Handle.LengthSquared()>0.0001f?Vector2.Normalize(o.Handle):Vector2.UnitY;
                    if(hn.Equals("width",StringComparison.OrdinalIgnoreCase)) scalar=MathF.Abs(Vector2.Dot(o.Handles[i],new Vector2(-dir.Y,dir.X)))*2f;
                    else scalar=Vector2.Dot(o.Handles[i]-o.Handle*0.5f,dir);
                }
                else if((o.Type.Equals("FluxWaterfall",StringComparison.OrdinalIgnoreCase)||o.Type.Equals("FluxDrain",StringComparison.OrdinalIgnoreCase))&&hn.Equals("width",StringComparison.OrdinalIgnoreCase))
                    scalar=Math.Max(1f,MathF.Round(o.Handles[i].X/20f));
                else if(o.Type.Equals("AirPocket",StringComparison.OrdinalIgnoreCase)&&hn.Equals("waterLevel",StringComparison.OrdinalIgnoreCase))
                    scalar=o.Handles[i].Y;
                else if(o.Type.Equals("KarmaFlowerPatch",StringComparison.OrdinalIgnoreCase)&&hn.Equals("tilt",StringComparison.OrdinalIgnoreCase))
                    scalar=o.Handle.LengthSquared()>0.0001f?Vector2.Dot(o.Handles[i],o.Handle)/o.Handle.LengthSquared():0f;
                else if(o.Type.Equals("MudPit",StringComparison.OrdinalIgnoreCase)&&hn.Equals("decalSize",StringComparison.OrdinalIgnoreCase))
                    // SliderHandle is horizontal and its signed X offset is the exact serialized Value.
                    scalar=o.Handles[i].X;
                else if(o.Type.Equals("UrbanLife",StringComparison.OrdinalIgnoreCase)&&hn.Equals("scale",StringComparison.OrdinalIgnoreCase))
                {
                    int di=Array.FindIndex(o.HandleNames,n=>n.Equals("direction",StringComparison.OrdinalIgnoreCase));
                    Vector2 parent=di>=0?o.Handles[di]:Vector2.Zero; scalar=o.Handles[i].X-parent.X;
                }
                else if(o.Type.Equals("UrbanLifePath",StringComparison.OrdinalIgnoreCase)&&hn.Equals("scale",StringComparison.OrdinalIgnoreCase)) scalar=o.Handles[i].X;
                else if(o.Type.Equals("UrbanCandleHolder",StringComparison.OrdinalIgnoreCase))
                {
                    scalar=hn.Equals("height",StringComparison.OrdinalIgnoreCase)?MathF.Abs(o.Handles[i].Y)/100f:
                           hn.Equals("depth",StringComparison.OrdinalIgnoreCase)?1f-MathF.Abs(o.Handles[i].X)/100f:
                           hn.Equals("seed",StringComparison.OrdinalIgnoreCase)?MathF.Round(MathF.Abs(o.Handles[i].X)/100f*111111f):MathF.Abs(o.Handles[i].X)/100f;
                }
                else if(o.Type.Equals("TerrainGrassPatch",StringComparison.OrdinalIgnoreCase))
                {
                    scalar=hn.Equals("fallOff",StringComparison.OrdinalIgnoreCase)?o.Handles[i].X/200f:
                           hn.Equals("width",StringComparison.OrdinalIgnoreCase)?o.Handles[i].X/50f:
                           hn.Equals("depthOffset",StringComparison.OrdinalIgnoreCase)?o.Handles[i].X/200f+.5f:
                           hn.Equals("depthRange",StringComparison.OrdinalIgnoreCase)?o.Handles[i].X*.01f:
                           hn.Equals("amount",StringComparison.OrdinalIgnoreCase)?MathF.Floor(o.Handles[i].Y)*4f:
                           hn.Equals("minHeight",StringComparison.OrdinalIgnoreCase)||hn.Equals("maxHeight",StringComparison.OrdinalIgnoreCase)?o.Handles[i].Y:MathF.Abs(o.Handles[i].X);
                }
                else if(o.Type.Equals("AetherRainbow",StringComparison.OrdinalIgnoreCase)&&hn.Contains('@'))
                {
                    string parentName=hn[(hn.IndexOf('@')+1)..];int pi=Array.FindIndex(o.HandleNames,n=>n.Equals(parentName,StringComparison.OrdinalIgnoreCase));
                    Vector2 parent=pi>=0?o.Handles[pi]:Vector2.Zero;scalar=(o.Handles[i].X-parent.X)/100f;
                }
                else scalar=o.Handles[i].X;
                tok[tx]=F(scalar);
                continue;
            }
            if(o.Type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase)&&i<o.HandleNames.Length&&o.HandleNames[i].Equals("brushHandlePos",StringComparison.OrdinalIgnoreCase))
            {
                Vector2 world=o.Pos+o.Handles[i];if(tx>=0)tok[tx]=F(world.X);if(ty>=0)tok[ty]=F(world.Y);continue;
            }
            if(tx>=0)tok[tx]=F(o.Handles[i].X);
            if(ty>=0)tok[ty]=F(o.Handles[i].Y);
        }
        var px=def.Fields.FirstOrDefault(q=>q.Name.Equals("panelPos.x",StringComparison.OrdinalIgnoreCase));
        var py=def.Fields.FirstOrDefault(q=>q.Name.Equals("panelPos.y",StringComparison.OrdinalIgnoreCase));
        if(px!=null&&py!=null){tok[px.Index]=F(o.PanelPos.X);tok[py.Index]=F(o.PanelPos.Y);}
        o.RawData=string.Join("~",tok);DecodeObjectDataStatic(o);Touch();
    }

    private static string SerializeObject(ObjectInstance o)
    {
        return $"{o.Type}><{o.Pos.X.ToString(CultureInfo.InvariantCulture)}><{o.Pos.Y.ToString(CultureInfo.InvariantCulture)}><{o.RawData??""}";
    }
    private static SoundInstance ParseSound(string rec){var p=rec.Split(new[]{"><"},StringSplitOptions.None);var s=new SoundInstance{Raw=rec};if(p.Length==0)return s;s.Type=p[0]=="OMNI"?"Omnidirectional":p[0]=="DIR"?"Directional":"Spot";if(p.Length>1)s.Sample=CanonicalAmbientSampleName(p[1]);float G(int n,float d=0)=>p.Length>n&&float.TryParse(p[n],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;if(s.Type=="Omnidirectional"){s.PanelPos=new(G(2),G(3));s.Volume=G(4,.5f);s.Pitch=G(5,1);}else if(s.Type=="Directional"){s.PanelPos=new(G(2),G(3));s.Volume=G(4,.5f);s.Pitch=G(5,1);float deg=G(6);float rad=deg*MathF.PI/180f;s.Direction=new(MathF.Sin(rad),MathF.Cos(rad));s.DopplerFac=G(7,0);}else{s.PanelPos=new(G(2),G(3));s.Volume=G(4,.5f);s.Pitch=G(5,1);s.Pos=new Vector2(G(6),G(7));s.RadHandle=new(G(8),G(9));s.Range=s.RadHandle.Length();s.DopplerFac=G(10,0);s.Taper=G(11,.1f);}return s;}
    private static string SerializeSound(SoundInstance s){string F(float v)=>v.ToString(CultureInfo.InvariantCulture);string sample=CanonicalAmbientSampleName(Path.GetFileName(s.Sample??string.Empty));if(s.Type=="Omnidirectional")return $"OMNI><{sample}><{F(s.PanelPos.X)}><{F(s.PanelPos.Y)}><{F(s.Volume)}><{F(s.Pitch)}";if(s.Type=="Directional"){float deg=MathF.Atan2(s.Direction.X,s.Direction.Y)*180f/MathF.PI;return $"DIR><{sample}><{F(s.PanelPos.X)}><{F(s.PanelPos.Y)}><{F(s.Volume)}><{F(s.Pitch)}><{F(deg)}><{F(s.DopplerFac)}";}return $"SPOT><{sample}><{F(s.PanelPos.X)}><{F(s.PanelPos.Y)}><{F(s.Volume)}><{F(s.Pitch)}><{F(s.Pos.X)}><{F(s.Pos.Y)}><{F(s.RadHandle.X)}><{F(s.RadHandle.Y)}><{F(s.DopplerFac)}><{F(s.Taper)}";}
    private static TriggerInstance ParseTrigger(string rec)
    {
        var chunks=rec.Split(new[]{"<tA>"},StringSplitOptions.None);var t=new TriggerInstance{Raw=rec};if(chunks.Length>0)t.Type=chunks[0];
        foreach(var c in chunks.Skip(1)){var kv=c.Split(new[]{"<tB>"},StringSplitOptions.None);if(kv.Length>=2)t.Fields[kv[0]]=string.Join("<tB>",kv.Skip(1));}
        bool V2(string key,out Vector2 v){v=Vector2.Zero;if(!t.Fields.TryGetValue(key,out var raw))return false;var a=raw.Split(new[]{"<tB>"},StringSplitOptions.None);return a.Length>=2&&float.TryParse(a[0],NumberStyles.Any,CultureInfo.InvariantCulture,out v.X)&&float.TryParse(a[1],NumberStyles.Any,CultureInfo.InvariantCulture,out v.Y);}
        if(V2("panPos",out var pan))t.PanelPos=pan;
        if(t.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
        {
            if(V2("pos",out var pos))t.Pos=pos;
            if(V2("handlePos",out var handle)){t.RadiusHandle=handle;t.Radius=handle.Length();}
        }
        return t;
    }
    private static string SerializeTrigger(TriggerInstance t)
    {
        string F(float v)=>v.ToString(CultureInfo.InvariantCulture);var f=new Dictionary<string,string>(t.Fields,StringComparer.OrdinalIgnoreCase);
        f["panPos"]=$"{F(t.PanelPos.X)}<tB>{F(t.PanelPos.Y)}";
        if(t.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
        {
            f["pos"]=$"{F(t.Pos.X)}<tB>{F(t.Pos.Y)}";
            Vector2 h=t.RadiusHandle;if(h.LengthSquared()<.000001f)h=new Vector2(-35.35534f,-35.35534f);
            t.Radius=h.Length();f["handlePos"]=$"{F(h.X)}<tB>{F(h.Y)}";
        }
        var order=new[]{"event","multiUse","toCycle","fromCycle","delay","panPos","fireChance","entrance","karma","slugcats","pos","handlePos"};
        return t.Type+string.Concat(order.Where(f.ContainsKey).Select(k=>$"<tA>{k}<tB>{f[k]}"))+string.Concat(f.Where(kv=>!order.Contains(kv.Key)).Select(kv=>$"<tA>{kv.Key}<tB>{kv.Value}"));
    }

    [Flags]
    public enum TemplateSection
    {
        None=0,
        RoomGeneral=1<<0,
        Effects=1<<1,
        Palette=1<<2,
        Terrain=1<<3,
        Objects=1<<4,
        Sounds=1<<5,
        Triggers=1<<6,
        ModSettings=1<<7,
        RoomSettings=RoomGeneral|Effects|Palette|Terrain,
        All=RoomSettings|Objects|Sounds|Triggers|ModSettings
    }

    public string TemplateDir=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","DevTools","Templates");
    public string[] Templates()
    {
        try
        {
            Directory.CreateDirectory(TemplateDir);
            string[] names=Array.ConvertAll(Directory.GetFiles(TemplateDir,"*.json"),Path.GetFileNameWithoutExtension);
            Array.Sort(names,StringComparer.OrdinalIgnoreCase);
            return names;
        }
        catch{return Array.Empty<string>();}
    }
    public TemplateSection TemplateApplySections(string name)
    {
        try
        {
            name=Sanitize(name);if(string.IsNullOrWhiteSpace(name))return TemplateSection.All;
            string path=Path.Combine(TemplateDir,name+".json");if(!File.Exists(path))return TemplateSection.All;
            var dto=JsonSerializer.Deserialize<TemplateDto>(File.ReadAllText(path),new JsonSerializerOptions{IncludeFields=true});
            TemplateSection sections=(dto?.ApplySections??TemplateSection.All)&TemplateSection.All;
            return sections==TemplateSection.None?TemplateSection.All:sections;
        }
        catch{return TemplateSection.All;}
    }
    public void SetTemplateApplySections(string name,TemplateSection sections)
    {
        try
        {
            name=Sanitize(name);if(string.IsNullOrWhiteSpace(name))return;
            string path=Path.Combine(TemplateDir,name+".json");if(!File.Exists(path))return;
            var options=new JsonSerializerOptions{WriteIndented=true,IncludeFields=true};
            var dto=JsonSerializer.Deserialize<TemplateDto>(File.ReadAllText(path),options);if(dto==null)return;
            sections&=TemplateSection.All;if(sections==TemplateSection.None)return;
            dto.ApplySections=sections;
            File.WriteAllText(path,JsonSerializer.Serialize(dto,options));
        }
        catch(Exception ex){Status="Template configuration failed: "+ex.Message;}
    }
    public void SaveTemplate(string name)
    {
        try
        {
            Directory.CreateDirectory(TemplateDir);name=Sanitize(name);if(string.IsNullOrWhiteSpace(name))name="template";
            TemplateSection apply=TemplateApplySections(name);
            // Snapshot mod-authored data, not just vanilla DevRoomSettings. Do not serialize
            // live mutable collections into the template or an old source-room reference.
            var rawMore=regionKitMorePaletteRawLines.ToList();
            if(RegionKitMorePalettesLiveOverride||rawMore.Count==0)
            {
                rawMore=BuildRegionKitMorePaletteLines(RegionKitMorePalettes);
            }
            var dto=new TemplateDto{
                Room=CloneHistoryRoom(Room),
                Effects=Effects.Select(CloneHistoryEffect).ToList(),
                Objects=Objects.Select(CloneHistoryObject).ToList(),
                Sounds=Sounds.Select(CloneHistorySound).ToList(),
                Triggers=Triggers.Select(CloneHistoryTrigger).ToList(),
                RegionKitMorePalettes=RegionKitMorePalettes.Select(CloneRegionKitFade).ToList(),
                RegionKitMorePaletteRawLines=rawMore,
                ModSettingsLines=UnknownLines.ToList(),
                ApplySections=apply
            };
            File.WriteAllText(Path.Combine(TemplateDir,name+".json"),JsonSerializer.Serialize(dto,new JsonSerializerOptions{WriteIndented=true,IncludeFields=true}));
            Status="Saved template: "+name;
        }
        catch(Exception ex){Status="Template save failed: "+ex.Message;}
    }
    public void DeleteTemplate(string name)
    {
        try
        {
            name=Sanitize(name);if(string.IsNullOrWhiteSpace(name))return;
            string path=Path.Combine(TemplateDir,name+".json");
            if(File.Exists(path))File.Delete(path);
            Status="Deleted template: "+name;
        }
        catch(Exception ex){Status="Template delete failed: "+ex.Message;}
    }
    private static List<string> BuildRegionKitMorePaletteLines(IEnumerable<RegionKitFadePaletteState> palettes)
    {
        var result=new List<string>();
        var ci=CultureInfo.InvariantCulture;
        int i=0;
        foreach(var more in palettes??Enumerable.Empty<RegionKitFadePaletteState>())
        {
            // RegionKit's MorePalette indices are contiguous. An absent slot ends the list.
            if(more==null)break;
            string line="MorePalette"+i.ToString(ci)+": "+more.Palette.ToString(ci);
            if(more.FadeAmounts?.Length>0)
                line+=", "+string.Join(", ",more.FadeAmounts.Select(x=>x.ToString(ci)));
            result.Add(line);i++;
        }
        return result;
    }
    private static string ModSettingsKey(string line)
    {
        int at=(line??string.Empty).IndexOf(':');
        return at>0?line.Substring(0,at).Trim():null;
    }
    private void ApplyTemplateModSettings(List<string> lines,bool keepExisting)
    {
        // UnknownLines includes mod-specific settings that the vanilla parser does not own.
        // Replace a named key atomically; leave unrelated authored mod keys untouched on merge.
        if(!keepExisting)UnknownLines.Clear();
        if(lines==null)return; // legacy templates have no mod payload
        foreach(string raw in lines.Where(x=>x!=null))
        {
            string key=ModSettingsKey(raw);
            if(key!=null)
                UnknownLines.RemoveAll(x=>string.Equals(ModSettingsKey(x),key,StringComparison.OrdinalIgnoreCase));
            else UnknownLines.RemoveAll(x=>string.Equals(x,raw,StringComparison.Ordinal));
            UnknownLines.Add(raw);
        }
    }
    private static void ApplyTemplateRoomSections(DevRoomSettings dst,DevRoomSettings src,TemplateSection sections)
    {
        if(dst==null||src==null)return;
        if((sections&TemplateSection.RoomGeneral)!=0)
        {
            dst.DangerType=src.DangerType;dst.RainIntensity=src.RainIntensity;dst.RumbleIntensity=src.RumbleIntensity;dst.CeilingDrips=src.CeilingDrips;
            dst.WaveSpeed=src.WaveSpeed;dst.WaveLength=src.WaveLength;dst.WaveAmplitude=src.WaveAmplitude;dst.SecondWaveLength=src.SecondWaveLength;dst.SecondWaveAmplitude=src.SecondWaveAmplitude;
            dst.Clouds=src.Clouds;dst.Grime=src.Grime;dst.RandomObjsDens=src.RandomObjsDens;dst.RandomObjsSpearChance=src.RandomObjsSpearChance;dst.WaterReflectionAlpha=src.WaterReflectionAlpha;
            dst.BkgDroneVolume=src.BkgDroneVolume;dst.BkgDroneNoThreatVolume=src.BkgDroneNoThreatVolume;dst.WetTerrain=src.WetTerrain;dst.RoomSpecificScript=src.RoomSpecificScript;
        }
        if((sections&TemplateSection.Palette)!=0)
        {
            dst.Palette=src.Palette;dst.EffectColorA=src.EffectColorA;dst.EffectColorB=src.EffectColorB;dst.FadePalette=src.FadePalette;dst.FadeAmount=src.FadeAmount;
            dst.FadeAmounts=src.FadeAmounts?.ToArray()??Array.Empty<float>();
        }
        if((sections&TemplateSection.Terrain)!=0)
        {
            dst.TerrainLight=src.TerrainLight;dst.TerrainStainAmount=src.TerrainStainAmount;dst.TerrainStainBrightness=src.TerrainStainBrightness;dst.TerrainStainHeight=src.TerrainStainHeight;
            dst.TerrainWaves=src.TerrainWaves;dst.TerrainEdgeRadius=src.TerrainEdgeRadius;dst.TerrainGooHeight=src.TerrainGooHeight;dst.TerrainGrain=src.TerrainGrain;dst.TerrainDepth=src.TerrainDepth;dst.TerrainSkyFade=src.TerrainSkyFade;
            dst.TerrainPalette=src.TerrainPalette;dst.TerrainFadePalette=src.TerrainFadePalette;dst.TerrainFadeAmounts=src.TerrainFadeAmounts?.ToArray()??Array.Empty<float>();
        }
    }
    public void LoadTemplate(string name,bool keepExisting=false,TemplateSection sections=TemplateSection.All)
    {
        try
        {
            sections&=TemplateSection.All;if(sections==TemplateSection.None)return;
            var dto=JsonSerializer.Deserialize<TemplateDto>(File.ReadAllText(Path.Combine(TemplateDir,name+".json")),new JsonSerializerOptions{IncludeFields=true});
            if(dto==null)return;
            if(dto.Room!=null)ApplyTemplateRoomSections(Room,dto.Room,sections);
            if((sections&TemplateSection.Palette)!=0&&
               (dto.RegionKitMorePalettes!=null||dto.RegionKitMorePaletteRawLines!=null))
            {
                // Older template JSON had neither field: leave destination mod fades intact.
                // For newly saved templates, an empty list intentionally clears extra fades.
                RegionKitMorePalettes.Clear();
                if(dto.RegionKitMorePalettes!=null)
                    RegionKitMorePalettes.AddRange(dto.RegionKitMorePalettes.Select(CloneRegionKitFade));
                regionKitMorePaletteRawLines.Clear();
                if(dto.RegionKitMorePaletteRawLines!=null)
                    regionKitMorePaletteRawLines.AddRange(dto.RegionKitMorePaletteRawLines.Where(x=>x!=null));
                else
                    regionKitMorePaletteRawLines.AddRange(BuildRegionKitMorePaletteLines(RegionKitMorePalettes));
                // RegionKit disabled: keep raw lines for lossless pass-through on room save.
                // Enabled: mark applied palette as the new local state for serialization.
                RegionKitMorePalettesLiveOverride=RexModSupport.RegionKitEnabled;
            }
            if((sections&TemplateSection.ModSettings)!=0 && dto.ModSettingsLines!=null)
                ApplyTemplateModSettings(dto.ModSettingsLines,keepExisting);
            if((sections&TemplateSection.Effects)!=0)
            {
                if(!keepExisting)Effects.Clear();
                if(dto.Effects!=null)Effects.AddRange(dto.Effects);
                CollapseWaterFluxEffects();
            }
            if((sections&TemplateSection.Objects)!=0)
            {
                if(!keepExisting)Objects.Clear();
                if(dto.Objects!=null)
                {
                    int start=Objects.Count;Objects.AddRange(dto.Objects);
                    for(int i=start;i<Objects.Count;i++){Objects[i].Open=false;DecodeObjectDataStatic(Objects[i]);}
                }
            }
            if((sections&TemplateSection.Sounds)!=0)
            {
                if(!keepExisting)Sounds.Clear();
                if(dto.Sounds!=null)Sounds.AddRange(dto.Sounds);
            }
            if((sections&TemplateSection.Triggers)!=0)
            {
                if(!keepExisting)Triggers.Clear();
                if(dto.Triggers!=null)Triggers.AddRange(dto.Triggers);
            }
            Status="Loaded template: "+name+(keepExisting?" (kept selected existing contents)":"");Touch();
        }
        catch(Exception ex){Status="Template load failed: "+ex.Message;}
    }
    private static string Sanitize(string s){foreach(char c in Path.GetInvalidFileNameChars())s=s.Replace(c,'_');return s.Trim();}
    public sealed class TemplateDto
    {
        public DevRoomSettings Room{get;set;}
        public List<EffectInstance> Effects{get;set;}
        public List<ObjectInstance> Objects{get;set;}
        public List<SoundInstance> Sounds{get;set;}
        public List<TriggerInstance> Triggers{get;set;}
        // Null means legacy template: do not modify existing mod state.
        // Empty means intentionally saved with no extra mod data.
        public List<RegionKitFadePaletteState> RegionKitMorePalettes{get;set;}
        public List<string> RegionKitMorePaletteRawLines{get;set;}
        public List<string> ModSettingsLines{get;set;}
        public TemplateSection ApplySections{get;set;}=TemplateSection.All;
    }

}


internal static class IntegratedDevToolsRuntime
{
    private static IntegratedDevToolsState state;
    // Static World Editor room cards need the Preview Runtime semantics of a room without replacing
    // the editor's live DevTools state. The old capture path called Sync(snapshot) / Sync(old) for
    // every room, which made a viewport load behave like a real DevTools room switch and left the
    // runtime indexes temporarily owning that snapshot. Keep a thread-local render-only override
    // instead: runtime adapters see the card's state while the authoring frontend remains untouched.
    [ThreadStatic] private static IntegratedDevToolsState renderStateOverride;
    private static IntegratedDevToolsState ActiveState=>renderStateOverride??state;
    public static IntegratedDevToolsState State=>ActiveState;

    private sealed class RenderStateScope : IDisposable
    {
        private IntegratedDevToolsState previous;
        private bool disposed;
        public RenderStateScope(IntegratedDevToolsState next){previous=renderStateOverride;renderStateOverride=next;}
        public void Dispose()
        {
            if(disposed)return;disposed=true;renderStateOverride=previous;previous=null;
            // The shared lookup index may have been built against the temporary snapshot. Drop only
            // lookup references; the live DevTools state itself was never replaced and will lazily
            // rebuild its index on the next normal runtime lookup.
            indexedState=null;indexedRevision=int.MinValue;indexedEffectCount=indexedObjectCount=-1;
            effectsByName.Clear();effectsByNameLast.Clear();effectsByLooseName.Clear();firstObjectByType.Clear();objectsByType.Clear();
        }
    }

    public static IDisposable PushRenderState(IntegratedDevToolsState s)=>new RenderStateScope(s);

    // Runtime Preview asks for the same effects dozens/hundreds of times per frame (and once per
    // visible camera).  FirstOrDefault + NormalizeEffectName on every lookup was a surprisingly
    // large CPU/GC multiplier in effect-heavy multi-camera rooms.  Keep references to the live
    // instances in indexes; slider edits still update immediately because values are read from the
    // same objects.  Rebuild whenever list membership/revision changes, and validate a cached entry
    // before returning it so an in-place type rename can never leave a stale mapping.
    private static IntegratedDevToolsState indexedState;
    private static int indexedRevision=int.MinValue,indexedEffectCount=-1,indexedObjectCount=-1;
    private static readonly Dictionary<string,IntegratedDevToolsState.EffectInstance> effectsByName=new(StringComparer.OrdinalIgnoreCase);
    // PreviewRuntimeSettingsBridge historically scanned the full authored effect list and therefore
    // used the LAST duplicate of each setting effect. Keep a parallel last-wins index so the hot-path
    // optimization does not change that edge-case ordering semantic.
    private static readonly Dictionary<string,IntegratedDevToolsState.EffectInstance> effectsByNameLast=new(StringComparer.OrdinalIgnoreCase);
    // Literal effect names are queried from dozens of runtime adapters every frame. Cache the
    // normalization result for both authored names and static query strings so GetEffect/Amount
    // perform no Replace()/Trim() allocations in the hot path.
    private static readonly Dictionary<string,string> normalizedEffectKeys=new(StringComparer.Ordinal);
    // Decoration/Watcher source ports historically compare effect names after removing every
    // non-alphanumeric character. Preserve that exact matching rule in a second index so those
    // very hot lookups do not rescan the complete authored Effects list every frame.
    private static readonly Dictionary<string,IntegratedDevToolsState.EffectInstance> effectsByLooseName=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,string> looseEffectQueryKeys=new(StringComparer.Ordinal);
    private static readonly Dictionary<string,IntegratedDevToolsState.ObjectInstance> firstObjectByType=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,List<IntegratedDevToolsState.ObjectInstance>> objectsByType=new(StringComparer.OrdinalIgnoreCase);
    private static readonly IntegratedDevToolsState.ObjectInstance[] noObjects=Array.Empty<IntegratedDevToolsState.ObjectInstance>();

    public static void Sync(IntegratedDevToolsState s){state=s;if(!ReferenceEquals(indexedState,s))indexedRevision=int.MinValue;}

    private static void EnsureRuntimeIndexes(bool force=false)
    {
        var s=ActiveState;
        if(s==null){indexedState=null;indexedRevision=int.MinValue;indexedEffectCount=indexedObjectCount=-1;effectsByName.Clear();effectsByNameLast.Clear();effectsByLooseName.Clear();firstObjectByType.Clear();objectsByType.Clear();return;}
        if(!force&&ReferenceEquals(indexedState,s)&&indexedRevision==s.Revision&&indexedEffectCount==s.Effects.Count&&indexedObjectCount==s.Objects.Count)return;
        effectsByName.Clear();effectsByNameLast.Clear();effectsByLooseName.Clear();
        for(int i=0;i<s.Effects.Count;i++)
        {
            var e=s.Effects[i];if(e==null)continue;
            string key=NormalizeEffectName(e.Type);if(key.Length>0){if(!effectsByName.ContainsKey(key))effectsByName.Add(key,e);effectsByNameLast[key]=e;}
            string loose=NormalizeEffectLoose(e.Type);if(loose.Length>0&&!effectsByLooseName.ContainsKey(loose))effectsByLooseName.Add(loose,e);
        }
        firstObjectByType.Clear();objectsByType.Clear();
        for(int i=0;i<s.Objects.Count;i++)
        {
            var o=s.Objects[i];if(o==null||string.IsNullOrWhiteSpace(o.Type))continue;
            if(!firstObjectByType.ContainsKey(o.Type))firstObjectByType.Add(o.Type,o);
            if(!objectsByType.TryGetValue(o.Type,out var list)){list=new List<IntegratedDevToolsState.ObjectInstance>();objectsByType.Add(o.Type,list);}
            list.Add(o);
        }
        indexedState=s;indexedRevision=s.Revision;indexedEffectCount=s.Effects.Count;indexedObjectCount=s.Objects.Count;
    }

    private static IntegratedDevToolsState.EffectInstance GetEffectNormalized(string normalized)
    {
        if(ActiveState==null||string.IsNullOrEmpty(normalized))return null;
        EnsureRuntimeIndexes();
        string key=WaterFluxSliderIndex(normalized)>=0?"WaterFlux":normalized;
        if(effectsByName.TryGetValue(key,out var e))
        {
            if(e!=null&&NormalizeEffectName(e.Type).Equals(key,StringComparison.OrdinalIgnoreCase))return e;
            EnsureRuntimeIndexes(true);
            if(effectsByName.TryGetValue(key,out e))return e;
        }
        return null;
    }

    public static IntegratedDevToolsState.EffectInstance GetEffect(string type)
    {
        if(ActiveState==null||string.IsNullOrWhiteSpace(type))return null;
        return GetEffectNormalized(NormalizeEffectName(type));
    }

    private static string NormalizeEffectLoose(string s)
    {
        if(string.IsNullOrEmpty(s))return string.Empty;
        if(looseEffectQueryKeys.TryGetValue(s,out var cached))return cached;
        char[] chars=new char[s.Length];int n=0;
        for(int i=0;i<s.Length;i++)if(char.IsLetterOrDigit(s[i]))chars[n++]=s[i];
        string key=n==0?string.Empty:new string(chars,0,n);
        // Query strings are overwhelmingly static effect names; this eliminates even the small
        // normalization allocation from the per-effect/per-camera render route.
        looseEffectQueryKeys[s]=key;
        return key;
    }

    public static IntegratedDevToolsState.EffectInstance GetEffectLoose(string type)
    {
        if(ActiveState==null||string.IsNullOrWhiteSpace(type))return null;
        EnsureRuntimeIndexes();
        string key=NormalizeEffectLoose(type);
        if(effectsByLooseName.TryGetValue(key,out var e))
        {
            if(e!=null&&NormalizeEffectLoose(e.Type).Equals(key,StringComparison.OrdinalIgnoreCase))return e;
            EnsureRuntimeIndexes(true);
            if(effectsByLooseName.TryGetValue(key,out e))return e;
        }
        return null;
    }

    public static IntegratedDevToolsState.ObjectInstance GetFirstObject(string type)
    {
        if(ActiveState==null||string.IsNullOrWhiteSpace(type))return null;
        EnsureRuntimeIndexes();
        if(firstObjectByType.TryGetValue(type,out var o)&&o!=null&&o.Type.Equals(type,StringComparison.OrdinalIgnoreCase))return o;
        EnsureRuntimeIndexes(true);
        return firstObjectByType.TryGetValue(type,out o)?o:null;
    }

    public static IReadOnlyList<IntegratedDevToolsState.ObjectInstance> GetObjects(string type)
    {
        if(ActiveState==null||string.IsNullOrWhiteSpace(type))return noObjects;
        EnsureRuntimeIndexes();
        if(objectsByType.TryGetValue(type,out var list))return list;
        return noObjects;
    }

    public static bool HasObject(string type)=>GetFirstObject(type)!=null;
    public static float Amount(string type,int slider=0)
    {
        string n=NormalizeEffectName(type);
        int wf=WaterFluxSliderIndex(n);
        var e=GetEffectNormalized(n);if(e==null)return 0f;
        if(wf>=0)
        {
            if(wf==0)return e.Amount;
            return e.ExtraAmounts!=null&&wf-1<e.ExtraAmounts.Length?e.ExtraAmounts[wf-1]:0f;
        }
        if(slider<=0)return e.Amount;
        return e.ExtraAmounts!=null&&slider-1<e.ExtraAmounts.Length?e.ExtraAmounts[slider-1]:0f;
    }
    private static int WaterFluxSliderIndex(string normalized)
    {
        return normalized switch
        {
            "WaterFluxFrequency"=>0,
            "WaterFluxMinLevel"=>1,
            "WaterFluxMaxLevel"=>2,
            "WaterFluxMinDelay"=>3,
            "WaterFluxMaxDelay"=>4,
            "WaterFluxSpeed"=>5,
            "WaterFluxOffset"=>6,
            "WaterFluxRumble"=>7,
            _=>-1
        };
    }
    public static string EffectSignature()
    {
        var s=ActiveState;if(s==null||s.Effects.Count==0)return "";
        return string.Join("|",s.Effects.OrderBy(e=>e.Type,StringComparer.OrdinalIgnoreCase).Select(e=>e.Type+":"+e.Amount.ToString("R",CultureInfo.InvariantCulture)+":"+string.Join(",",(e.ExtraAmounts??Array.Empty<float>()).Select(v=>v.ToString("R",CultureInfo.InvariantCulture)))));
    }
    public static string NormalizeEffectName(string s)
    {
        if(string.IsNullOrWhiteSpace(s))return "";
        if(normalizedEffectKeys.TryGetValue(s,out var cached))return cached;
        // Existing semantics only remove spaces/underscores and trim. Keep that exact rule.
        string key=s.Replace(" ","").Replace("_","").Trim();
        normalizedEffectKeys[s]=key;
        return key;
    }

    public static MainForm.PreviewRuntimeSettingsBridge Apply(MainForm.PreviewRuntimeSettingsBridge b,int cameraIndex=-1)
    {
        var s=ActiveState;if(s==null||b==null)return b;var r=s.Room;
        b.DangerType=r.DangerType;b.RainIntensity=r.RainIntensity;b.RumbleIntensity=r.RumbleIntensity;b.CeilingDrips=r.CeilingDrips;
        b.WaveSpeed=r.WaveSpeed;b.WaveLength=r.WaveLength;b.WaveAmplitude=r.WaveAmplitude;b.SecondWaveLength=r.SecondWaveLength;b.SecondWaveAmplitude=r.SecondWaveAmplitude;
        b.Clouds=r.Clouds;b.Grime=r.Grime;b.WetTerrain=r.WetTerrain;b.Palette=r.Palette;b.EffectColorA=r.EffectColorA;b.EffectColorB=r.EffectColorB;b.FadePalette=r.FadePalette;var fades=r.FadeAmounts;if(fades!=null&&fades.Length>0){int fi=cameraIndex>=0&&cameraIndex<fades.Length?cameraIndex:0;b.FadeAmount=Math.Clamp(fades[fi],0f,1f);}else b.FadeAmount=Math.Clamp(r.FadeAmount,0f,1f);
        if(RexModSupport.RegionKitEnabled)
        {
            // Non-empty live state is authoritative (important for embedded project settings). An
            // explicit live edit is also authoritative when the user just removed the final fade.
            if(s.RegionKitMorePalettes.Count>0||s.RegionKitMorePalettesLiveOverride)
            {
                var palettes=new List<int>();var amounts=new List<float>();
                for(int mi=0;mi<s.RegionKitMorePalettes.Count;mi++)
                {
                    var more=s.RegionKitMorePalettes[mi];if(more==null)break;
                    palettes.Add(more.Palette);var mf=more.FadeAmounts;int fi=mf!=null&&mf.Length>0?(cameraIndex>=0&&cameraIndex<mf.Length?cameraIndex:0):-1;amounts.Add(fi>=0?Math.Clamp(mf[fi],0f,1f):0f);
                }
                b.MoreFadePalettes=palettes.ToArray();b.MoreFadeAmounts=amounts.ToArray();
            }
        }
        else{b.MoreFadePalettes=Array.Empty<int>();b.MoreFadeAmounts=Array.Empty<float>();}
        // PlacedObject.DayNightData.Apply(Room) writes directly into RainCycle. Do the same for
        // Preview Runtime so the Cycle Time control uses the authored dusk/night palettes live.
        var dn=GetFirstObject("DayNightSettings");
        if(dn!=null)
        {
            var def=VanillaPlacedObjectManifest.Get("DayNightSettings");
            string[] tok=(dn.RawData??"").Split('~');
            if(tok.Length>2&&int.TryParse(tok[2],NumberStyles.Any,CultureInfo.InvariantCulture,out var dusk))b.DuskPalette=Math.Max(0,dusk);
            if(tok.Length>3&&int.TryParse(tok[3],NumberStyles.Any,CultureInfo.InvariantCulture,out var night))b.NightPalette=Math.Max(0,night);
        }
        // These are the only RoomEffects that feed PreviewRuntimeSettingsBridge. Membership is
        // already indexed by revision above, so do O(1) lookups instead of scanning and allocating
        // normalized strings for every authored effect once per visible camera per frame.
        EnsureRuntimeIndexes();
        if(effectsByNameLast.TryGetValue("Darkness",out var fxDarkness))b.Darkness=fxDarkness.Amount;
        if(effectsByNameLast.TryGetValue("Brightness",out var fxBrightness))b.Brightness=fxBrightness.Amount;
        if(effectsByNameLast.TryGetValue("Contrast",out var fxContrast))b.Contrast=fxContrast.Amount;
        if(effectsByNameLast.TryGetValue("Desaturation",out var fxDesaturation))b.Desaturation=fxDesaturation.Amount;
        if(effectsByNameLast.TryGetValue("Hue",out var fxHue))b.Hue=fxHue.Amount;
        if(effectsByNameLast.TryGetValue("DayNight",out var fxDayNight))b.DayNight=fxDayNight.Amount;
        if(effectsByNameLast.TryGetValue("DarkenLights",out var fxDarkenLights))b.DarkenLights=fxDarkenLights.Amount;
        if(effectsByNameLast.TryGetValue("WaterViscosity",out var fxWaterViscosity))b.WaterViscosity=fxWaterViscosity.Amount;
        if(effectsByNameLast.TryGetValue("WaterDepth",out var fxWaterDepth))b.WaterDepth=fxWaterDepth.Amount;
        return b;
    }
}
