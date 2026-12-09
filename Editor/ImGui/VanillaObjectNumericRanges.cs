using System;
using System.Collections.Generic;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Numeric limits copied from Rain World 1.11.8 DevInterface slider NubDragged/Refresh implementations.
// Values here are DATA-space limits: exactly what the vanilla slider can write into PlacedObject.Data.
internal static class VanillaObjectNumericRanges
{
    internal readonly record struct Range(float Min,float Max,bool Integer=false,string Format="%.3f");
    private static readonly Dictionary<string,Range> Exact=new(StringComparer.OrdinalIgnoreCase)
    {
        // Common normalized DevInterface sliders.
        ["AdjustableFan.speed"]=new(0,1), ["AdjustableFan.scale"]=new(0,1), ["AdjustableFan.depth"]=new(0,1),
        ["CellDistortion.intensity"]=new(0,1), ["CellDistortion.scale"]=new(0,1), ["CellDistortion.chromaticIntensity"]=new(0,1), ["CellDistortion.timeMult"]=new(0,1),
        ["CosmeticRipple.intensity"]=new(0,1), ["CosmeticRipple.fallOff"]=new(0,1), ["CosmeticRipple.depthMix"]=new(0,1), ["CosmeticRipple.squish"]=new(0,1),
        ["CustomDecal.fromDepth"]=new(0,1), ["CustomDecal.noise"]=new(0,1), ["CustomDecal.toDepth"]=new(0,1),
        ["DeepProcessing.fromDepth"]=new(0,1), ["DeepProcessing.toDepth"]=new(0,1), ["DeepProcessing.intensity"]=new(0,1),
        ["EnergySwirl.depth"]=new(0,1), ["Geyser.timing"]=new(0,1), ["FluxWaterfall.flow"]=new(0,1), ["FluxDrain.flow"]=new(0,1), ["FluxWaterfall.preDelay"]=new(-3,3), ["FluxDrain.preDelay"]=new(-3,3), ["FluxWaterfall.postDelay"]=new(-3,3), ["FluxDrain.postDelay"]=new(-3,3), ["GooDrips.frequency"]=new(0,1),
        ["HarmfulSteam.duration"]=new(0,1), ["HarmfulSteam.frequency"]=new(0,1), ["HarmfulSteam.lifetime"]=new(0,1),
        ["HugeTurbine.speed"]=new(0,1), ["HugeTurbine.depth"]=new(0,1), ["InsectGroup.density"]=new(0,1),
        ["LightBeam.alpha"]=new(0,1), ["LightBeam.colorA"]=new(0,1), ["LightBeam.colorB"]=new(0,1), ["LightBeam.blinkRate"]=new(0,1),
        ["LightSource.strength"]=new(0,1), ["LightSource.blinkRate"]=new(0,1),
        ["LightningMachine.intensity"]=new(0,1), ["LightningMachine.chance"]=new(0,1), ["LightningMachine.lifeTime"]=new(0,1), ["LightningMachine.width"]=new(0,1), ["LightningMachine.lightningParam"]=new(0,1), ["LightningMachine.lightningType"]=new(0,1), ["LightningMachine.volume"]=new(0,1),
        ["LocalBlizzard.intensity"]=new(0,1), ["LocalBlizzard.scale"]=new(0,1), ["LocalBlizzard.angle"]=new(0,1),
        ["MultiplayerItem.chance"]=new(0,1),
        ["SnowSource.intensity"]=new(0,1), ["SnowSource.noisiness"]=new(0,1),
        ["TowerCrabSpawner.frequency"]=new(0,1), ["TowerCrabSpawner.minLayer"]=new(0,1), ["TowerCrabSpawner.maxLayer"]=new(0,1),
        ["SandGrubNetwork.density"]=new(0,1), ["SandGrubNetwork.chance"]=new(0,1), ["SandGrubNetwork.adultChance"]=new(0,1),
        ["RippleTree.sproutThreshold"]=new(0,1), ["RippleTree.sproutEnd"]=new(0,1), ["RippleLevelFilter.minimumRippleLevel"]=new(0,5), ["RippleLevelFilter.maximumRippleLevel"]=new(0,5), ["RippleEggFilter.threshold"]=new(0,1), ["DynamicWarpTarget.rippleLevelRequirement"]=new(0,999),

        // Discrete vanilla sliders.
        ["BigSkyWhaleSpawner.minDelay"]=new(0,2400,true,"0"), ["BigSkyWhaleSpawner.maxDelay"]=new(0,2400,true,"0"), ["BigSkyWhaleSpawner.direction"]=new(-1,1,true,"0"),
        ["BigSkyWhaleTrigger.waitCycles"]=new(-1,10,true,"0"), ["BigSkyWhaleTrigger.direction"]=new(-1,1,true,"0"),
        ["LightFixture.randomSeed"]=new(0,100,true,"0"),
        ["SkyWhalePathfinding.index"]=new(0,5,true,"0"),
        ["ScavengerOutpost.direction"]=new(0,1,false,"0"), ["ScavengerOutpost.skullSeed"]=new(0,100,true,"0"), ["ScavengerOutpost.pearlsSeed"]=new(0,100,true,"0"),
        ["ReliableIggyDirection.cyclesToShow"]=new(0,9,true,"0"),

        // ConsumableRepresentation min/max regeneration sliders are exactly 0..50 cycles.
        ["*.minRegen"]=new(0,50,true,"0"), ["*.maxRegen"]=new(0,50,true,"0"),

        // FairyParticleRepresentation exact transforms.
        ["FairyParticleSettings.scaleMin"]=new(1,25), ["FairyParticleSettings.scaleMax"]=new(1,25),
        ["FairyParticleSettings.dirMin"]=new(0,360), ["FairyParticleSettings.dirMax"]=new(0,360), ["FairyParticleSettings.dirDevMin"]=new(0,360), ["FairyParticleSettings.dirDevMax"]=new(0,360),
        ["FairyParticleSettings.colorHmin"]=new(0,1), ["FairyParticleSettings.colorSmin"]=new(0,1), ["FairyParticleSettings.colorLmin"]=new(0,1), ["FairyParticleSettings.colorHmax"]=new(0,1), ["FairyParticleSettings.colorSmax"]=new(0,1), ["FairyParticleSettings.colorLmax"]=new(0,1),
        ["FairyParticleSettings.alphaTrans"]=new(0,1), ["FairyParticleSettings.numKeyframes"]=new(1,10,true,"0"),
        ["FairyParticleSettings.interpDistMin"]=new(0,1000), ["FairyParticleSettings.interpDistMax"]=new(0,1000), ["FairyParticleSettings.interpDurMin"]=new(0,500), ["FairyParticleSettings.interpDurMax"]=new(0,500), ["FairyParticleSettings.interpTrans"]=new(0,1),
        ["FairyParticleSettings.pulseMin"]=new(0,50), ["FairyParticleSettings.pulseMax"]=new(0,50), ["FairyParticleSettings.pulseRate"]=new(0,1), ["FairyParticleSettings.glowRad"]=new(0,200), ["FairyParticleSettings.glowStrength"]=new(0,1), ["FairyParticleSettings.rotationRate"]=new(0,20),

        // Watcher panels.
        ["FloatingDebris.numberOfFloaters"]=new(0,100,true,"0"), ["FloatingDebris.depthNear"]=new(0,30,true,"0"), ["FloatingDebris.depthFar"]=new(0,30,true,"0"), ["FloatingDebris.scaleMinimum"]=new(0,3), ["FloatingDebris.scaleMaximum"]=new(0,3), ["FloatingDebris.movement"]=new(0,1),
        ["FlameJet.intensity"]=new(0,1), ["FlameJet.width"]=new(0,1), ["FlameJet.temperature"]=new(0,1), ["FlameJet.intensityAnimSpeed"]=new(0,1), ["FlameJet.intensityAnimOffset"]=new(0,1), ["FlameJet.temperatureAnimSpeed"]=new(0,1), ["FlameJet.temperatureAnimOffset"]=new(0,1), ["FlameJet.intensityMin"]=new(0,1), ["FlameJet.intensityMax"]=new(0,1), ["FlameJet.temperatureMin"]=new(0,1), ["FlameJet.temperatureMax"]=new(0,1), ["FlameJet.fireVolumeMax"]=new(0,1), ["FlameJet.smokeVolumeMax"]=new(0,1),

        // Passive corruption CustomRot panel.
        ["PassiveCorruption.darknessChance"]=new(0,1), ["PassiveCorruption.darknessScale"]=new(0,2), ["PassiveCorruption.density"]=new(0,3), ["PassiveCorruption.eyeChance"]=new(0,1), ["PassiveCorruption.legChance"]=new(0,1), ["PassiveCorruption.maxColor"]=new(0,1), ["PassiveCorruption.maxEyeSize"]=new(0,1), ["PassiveCorruption.maxSize"]=new(0,30), ["PassiveCorruption.minColor"]=new(0,1), ["PassiveCorruption.minEyeSize"]=new(0,1), ["PassiveCorruption.minSize"]=new(0,30), ["PassiveCorruption.slowdown"]=new(0,1),

        // Ripple/WarpPoint EffectSettings are 4-bit packed 0..15 values in the source shaders.
        ["WarpPoint.vignette"]=new(0,15,true,"0"), ["WarpPoint.darkness"]=new(0,15,true,"0"), ["WarpPoint.spiralGap"]=new(0,15,true,"0"), ["WarpPoint.swirlIntensity"]=new(0,15,true,"0"), ["WarpPoint.lensingIntensity"]=new(0,15,true,"0"), ["WarpPoint.noiseIntensity"]=new(0,15,true,"0"), ["WarpPoint.spiralTwist"]=new(0,15,true,"0"), ["WarpPoint.agitationSpeed"]=new(0,15,true,"0"), ["WarpPoint.spaghettification"]=new(0,15,true,"0"), ["WarpPoint.triggerDuration"]=new(0,600,true,"0"), ["WarpPoint.activeDuration"]=new(0,600,true,"0"), ["WarpPoint.cycleExpiry"]=new(0,50,true,"0"), ["WarpPoint.uses"]=new(0,99,true,"0"),

        // Additional Watcher/MSC panels verified from their NubDragged implementations.
        ["OEsphere.depth"]=new(0,30,true,"0"), ["OEsphere.lIntensity"]=new(0,1),
        ["AetherRainbow.grain"]=new(0,1), ["AetherRainbow.depth"]=new(0,1), ["AetherRainbow.opacity"]=new(0,1), ["AetherRainbow.fade"]=new(0,1), ["AetherRainbow.specterOffset"]=new(0,1), ["AetherRainbow.specterScale"]=new(0,1), ["AetherRainbow.width"]=new(0,1), ["AetherRainbow.chance"]=new(0,1),
        ["WallLight.value"]=new(0,1), ["WallLight.saturation"]=new(0,1), ["WallLight.hue"]=new(0,1),
        ["UrbanLife.intensity"]=new(0,1), ["UrbanLife.nLayers"]=new(0,1), ["UrbanLifePath.density"]=new(0,1),
        ["KarmaFlowerPatch.glowStrength"]=new(0,1), ["KarmaFlowerPatch.glowRadius"]=new(0,1),

        // SSLightRodRepresentation exact transforms.
        ["SSLightRod.depth"]=new(0,1), ["SSLightRod.rotation"]=new(0,315), ["SSLightRod.length"]=new(40,800), ["SSLightRod.brightness"]=new(0,1),
    };

    public static bool TryGet(string type,string field,out Range range)
    {
        if(Exact.TryGetValue((type??"")+"."+(field??""),out range)) return true;
        if(Exact.TryGetValue("*."+(field??""),out range)) return true;
        range=default; return false;
    }
}
