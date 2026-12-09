using System;
using System.Collections.Generic;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Display semantics copied from each vanilla DevInterface Representation.Refresh()/NumberText.
// Storage remains in Rain World's original data space (normally 0..1 for percentage sliders).
internal static class VanillaObjectValueDisplay
{
    private static readonly HashSet<string> Percent = new(StringComparer.OrdinalIgnoreCase)
    {
        "SnowSource.intensity","SnowSource.noisiness",
        "LocalBlizzard.intensity","LocalBlizzard.scale",
        "CellDistortion.intensity","CellDistortion.scale","CellDistortion.chromaticIntensity","CellDistortion.timeMult",
        "LightningMachine.intensity","LightningMachine.chance","LightningMachine.lifeTime","LightningMachine.width","LightningMachine.volume",
        "OEsphere.lIntensity",
        "KarmaFlowerPatch.glowStrength","KarmaFlowerPatch.glowRadius","AetherRainbow.chance",
        "CustomDecal.noise",
        "DeepProcessing.intensity",
        "GooDrips.frequency","InsectGroup.density","MultiplayerItem.chance",
        "SandGrubNetwork.density","SandGrubNetwork.chance","SandGrubNetwork.adultChance",
        "LightBeam.alpha","LightBeam.colorA","LightBeam.colorB","LightBeam.blinkRate",
        "LightSource.strength","LightSource.blinkRate",
        "RippleTree.sproutThreshold","RippleTree.sproutEnd",
        "SSLightRod.brightness",
        "FairyParticleSettings.colorHmin","FairyParticleSettings.colorSmin","FairyParticleSettings.colorLmin",
        "FairyParticleSettings.colorHmax","FairyParticleSettings.colorSmax","FairyParticleSettings.colorLmax",
        "FairyParticleSettings.alphaTrans","FairyParticleSettings.interpTrans","FairyParticleSettings.pulseRate","FairyParticleSettings.glowStrength"
    };

    public static bool IsPercent(string type,string field) => Percent.Contains((type??"")+"."+(field??""));

    public static string Text(string type,string field,float value)
    {
        string key=(type??"")+"."+(field??"");
        var ci=System.Globalization.CultureInfo.InvariantCulture;
        if(Percent.Contains(key))
        {
            int pct=key is "GooDrips.frequency" or "KarmaFlowerPatch.glowStrength" or "KarmaFlowerPatch.glowRadius"
                ? (int)MathF.Round(value*100f) : (int)(value*100f);
            return pct.ToString(ci)+"%";
        }
        return key switch
        {
            "DeepProcessing.fromDepth" or "DeepProcessing.toDepth" => ((int)(value*30f)).ToString(ci),
            "SSLightRod.depth" => ((int)(value*30f)).ToString(ci),
            "TowerCrabSpawner.frequency" => (value*100f).ToString("0",ci),
            "TowerCrabSpawner.minLayer" or "TowerCrabSpawner.maxLayer" => (value*30f).ToString("0",ci),
            "HarmfulSteam.duration" or "HarmfulSteam.frequency" => ((int)(value*10f)).ToString(ci),
            "HarmfulSteam.lifetime" => ((int)value).ToString(ci),
            "AetherRainbow.specterOffset" => (value-.5f).ToString("0.###",ci),
            "UrbanLife.nLayers" => ((int)(value*100f)).ToString(ci),
            "Geyser.timing" => value.ToString("0.00",ci),
            "FluxWaterfall.flow" or "FluxDrain.flow" => value.ToString("0.00",ci),
            "FluxWaterfall.preDelay" or "FluxDrain.preDelay" or "FluxWaterfall.postDelay" or "FluxDrain.postDelay" => value.ToString("0.0",ci),
            _ => value.ToString("0.###",ci)
        };
    }
}

