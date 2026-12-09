using System;
using System.Collections.Generic;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Verified against Rain World 1.11.8 DevInterface.ObjectsPage.CreateObjRep() and the
// corresponding Representation constructors. This describes editor geometry only;
// it does not infer spatial behavior from serialized field names.
internal static class VanillaObjectGizmoManifest
{
    internal enum PrimaryVisual { None, Line, Ring, GridRect }

    // Objects passed to ResizeableObjectRepresentation(..., showRing:true) by ObjectsPage.
    private static readonly HashSet<string> ResizeRing = new(StringComparer.OrdinalIgnoreCase)
    {
        "CoralCircuit","CoralStem","CoralStemWithNeurons","Corruption","CorruptionDarkness","StuckDaddy",
        "WallMycelia","ProjectedStars","PassiveCorruption","CentipedeAttractor","DandelionPatch","NoSpearStickZone","TradeOutpost",
        "Filter","CompetitiveFilter","PrinceFilter","ScavengerOutpost",
        "ScavengerTreasury","CosmeticSlimeMold","CosmeticSlimeMold2","PlayerPushback","NoLeviathanStrandingZone",
        "NeuronSpawner","NoCurrentZone","BrainMold","LocustCloud","WarpFilter","PrinceBulb","SKLightningRod",
        // Specialized Decoration subclasses whose constructors explicitly pass showRing:true.
        "InsectGroup","GooDrips","LobeTree",
        "MSArteryPush","BigJellyFish","RotFlyPaper","Stowaway","KarmaShrine",
        // TerrainRubbleRepresentation explicitly calls ResizeableObjectRepresentation(..., true).
        "TerrainRubble",
        // ReliableDirectionRep explicitly calls ResizeableObjectRepresentation(..., true).
        "ReliableIggyDirection"
    };

    // Specialized representations that explicitly render a VectorCircle in vanilla.
    private static readonly HashSet<string> ExplicitRing = new(StringComparer.OrdinalIgnoreCase)
    {
        "LightSource","SnowSource","LocalBlizzard","CellDistortion","EnergySwirl","OEsphere",
        "CosmeticRipple","DaemonEye","DaemonCrown","KarmaFlowerPatch"
    };

    private static readonly HashSet<string> GridRect = new(StringComparer.OrdinalIgnoreCase)
    { "ZapCoil","SuperStructureFuses","ARKillRect" };

    // Representation classes inheriting QuadObjectRepresentation in this build.
    private static readonly HashSet<string> Quad = new(StringComparer.OrdinalIgnoreCase)
    {
        "SpotLight","SuperJumpInstruction","NoRippleSproutZone","LightBeam","CustomDecal","DeepProcessing",
        "BlackSpot","Wind"
    };

    internal static PrimaryVisual Primary(string type, string representation, bool hasPrimary)
    {
        if(GridRect.Contains(type) || representation.Equals("GridRectObjectRepresentation",StringComparison.OrdinalIgnoreCase))
            return PrimaryVisual.GridRect;
        if(ExplicitRing.Contains(type) || ResizeRing.Contains(type)) return PrimaryVisual.Ring;
        if(!hasPrimary) return PrimaryVisual.None;
        // In vanilla a ResizableObjectRepresentation with showRing:false, SteamPipe, HarmfulSteam,
        // WaterCutoff, AirPocket, SkyWhalePathfinding etc. still expose a handle/line, but no circle.
        return PrimaryVisual.Line;
    }

    internal static bool IsQuad(string type, string representation)
        => Quad.Contains(type) || representation.Equals("QuadObjectRepresentation",StringComparison.OrdinalIgnoreCase);

    // These serialized Vector2s are actual DevUI handles in their specialized Representation.
    // Keeping this exact avoids treating arbitrary data vectors as draggable editor nodes.
    internal static bool IsSpecialVectorHandle(string type,string prefix)
    {
        if(prefix.StartsWith("handles[",StringComparison.OrdinalIgnoreCase)) return true;
        if(prefix.Contains("Point",StringComparison.OrdinalIgnoreCase) || prefix.Contains("Handle",StringComparison.OrdinalIgnoreCase)) return true;
        if(prefix.Contains("direction",StringComparison.OrdinalIgnoreCase)) return true;
        return type switch
        {
            "LobeTree" => prefix.Equals("rootOffset",StringComparison.OrdinalIgnoreCase),
            "FlameJet" => prefix.Equals("target",StringComparison.OrdinalIgnoreCase),
            "TerrainHandle" => prefix.Equals("leftOffset",StringComparison.OrdinalIgnoreCase) || prefix.Equals("rightOffset",StringComparison.OrdinalIgnoreCase),
            "AetherRainbow" => prefix.Equals("start",StringComparison.OrdinalIgnoreCase) || prefix.Equals("arch",StringComparison.OrdinalIgnoreCase) || prefix.Equals("end",StringComparison.OrdinalIgnoreCase),
            "WallLight" => prefix.Equals("up",StringComparison.OrdinalIgnoreCase) || prefix.Equals("right",StringComparison.OrdinalIgnoreCase) || prefix.Equals("one",StringComparison.OrdinalIgnoreCase),
            "UrbanLife" => prefix.Equals("upLeft",StringComparison.OrdinalIgnoreCase) || prefix.Equals("downRight",StringComparison.OrdinalIgnoreCase) || prefix.Equals("direction",StringComparison.OrdinalIgnoreCase),
            "UrbanLifePath" => prefix.Equals("pointA",StringComparison.OrdinalIgnoreCase) || prefix.Equals("pointB",StringComparison.OrdinalIgnoreCase),
            "UrbanCandles" => prefix.Equals("brushHandlePos",StringComparison.OrdinalIgnoreCase),
            // Do NOT infer a DevUI handle from a field merely named pos. Watcher data classes
            // mirror PlacedObject.pos in their serialized payload; ObjectsPage does not create
            // a second draggable node for it.
            _ => false
        };
    }

    // Short hover labels for the draggable DevUI nodes. Specialized names are copied from
    // the titles passed to TitledHandle/AxisHandle in Rain World 1.11.8. Generic handles
    // fall back to their actual representation role rather than exposing serialized token names.
    internal static string HoverLabel(string type,string representation,string handleName,bool primary=false,int handleIndex=-1)
    {
        if(primary)
        {
            if(GridRect.Contains(type) || representation.Equals("GridRectObjectRepresentation",StringComparison.OrdinalIgnoreCase)) return "Bounds";
            if(ExplicitRing.Contains(type) || ResizeRing.Contains(type)) return "Radius";
            return type switch
            {
                "UrbanCandles" => "Radius",
                "WaterCurrent" => "Direction / Length",
                "WaterCutoff" => "End",
                "AirPocket" => "Size",
                "Pomegranate" => "Direction",
                "HarmfulSteam" => "Radius",
                "SkyWhalePathfindingNode" => "Radius",
                _ => "Handle"
            };
        }

        string n=handleName??"";
        if(type.Equals("AetherRainbow",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("start",StringComparison.OrdinalIgnoreCase)) return "Start Point";
            if(n.Equals("arch",StringComparison.OrdinalIgnoreCase)) return "Arch Point";
            if(n.Equals("end",StringComparison.OrdinalIgnoreCase)) return "End Point";
            if(n.Contains("Depth@",StringComparison.OrdinalIgnoreCase)) return "Depth Offset";
            if(n.Contains("Width@",StringComparison.OrdinalIgnoreCase)) return "Width Offset";
        }
        if(type.Equals("WallLight",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("up",StringComparison.OrdinalIgnoreCase)) return "WallLight up";
            if(n.Equals("right",StringComparison.OrdinalIgnoreCase)) return "WallLight right";
            if(n.Equals("one",StringComparison.OrdinalIgnoreCase)) return "WallLight right up";
        }
        if(type.Equals("UrbanLife",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("upLeft",StringComparison.OrdinalIgnoreCase)) return "UrbanLife up left";
            if(n.Equals("downRight",StringComparison.OrdinalIgnoreCase)) return "UrbanLife down right";
            if(n.Equals("direction",StringComparison.OrdinalIgnoreCase)) return "UrbanLife direction";
            if(n.Equals("scale",StringComparison.OrdinalIgnoreCase)) return "Scale";
        }
        if(type.Equals("UrbanLifePath",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("pointA",StringComparison.OrdinalIgnoreCase)) return "UrbanLifePath Point A";
            if(n.Equals("pointB",StringComparison.OrdinalIgnoreCase)) return "UrbanLifePath Point B";
            if(n.Equals("scale",StringComparison.OrdinalIgnoreCase)) return "Scale";
        }
        if(type.Equals("UrbanCandles",StringComparison.OrdinalIgnoreCase) && n.Equals("brushHandlePos",StringComparison.OrdinalIgnoreCase)) return "Urban Candle Brush";
        if(type.Equals("UrbanCandleHolder",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("height",StringComparison.OrdinalIgnoreCase)) return "Height";
            if(n.Equals("depth",StringComparison.OrdinalIgnoreCase)) return "Depth";
            if(n.Equals("scale",StringComparison.OrdinalIgnoreCase)) return "Scale";
            if(n.Equals("tilt",StringComparison.OrdinalIgnoreCase)) return "Tilt";
            if(n.Equals("candleWidth",StringComparison.OrdinalIgnoreCase)) return "Candle Width";
            if(n.Equals("seed",StringComparison.OrdinalIgnoreCase)) return "Seed";
        }
        if(type.Equals("FloatingDebris",StringComparison.OrdinalIgnoreCase))
        {
            int c=n.LastIndexOf(':'); string k=c>0?n[..c]:n;
            if(k.Equals("cp",StringComparison.OrdinalIgnoreCase)) return "Control Point";
            if(k.Equals("scatter",StringComparison.OrdinalIgnoreCase)) return "Scatter";
            if(k.Equals("depth",StringComparison.OrdinalIgnoreCase)) return "Depth Offset";
            if(k.Equals("scale",StringComparison.OrdinalIgnoreCase)) return "Scale Offset";
            if(k.StartsWith("extra",StringComparison.OrdinalIgnoreCase) && int.TryParse(k.AsSpan(5),out int ex)) return $"Extra Offset {ex+1}";
        }
        if(type.Equals("TerrainGrassPatch",StringComparison.OrdinalIgnoreCase))
        {
            return n switch
            {
                "range" => "Range", "fallOff" => "FallOff", "width" => "Width",
                "depthOffset" => "Depth Offset", "depthRange" => "Depth Range",
                "amount" => "Amount", "minHeight" => "Min Height", "maxHeight" => "Max Height",
                _ => Humanize(n)
            };
        }
        if(type.Equals("WaterCurrent",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("width",StringComparison.OrdinalIgnoreCase)) return "Width";
            if(n.Equals("velocity",StringComparison.OrdinalIgnoreCase)) return "Velocity";
        }
        if((type.Equals("FluxWaterfall",StringComparison.OrdinalIgnoreCase)||type.Equals("FluxDrain",StringComparison.OrdinalIgnoreCase)) && n.Equals("width",StringComparison.OrdinalIgnoreCase)) return "Width";
        if(type.Equals("AirPocket",StringComparison.OrdinalIgnoreCase) && n.Equals("waterLevel",StringComparison.OrdinalIgnoreCase)) return "Water Level";
        if(type.Equals("KarmaFlowerPatch",StringComparison.OrdinalIgnoreCase) && n.Equals("tilt",StringComparison.OrdinalIgnoreCase)) return "Tilt";
        if(type.Equals("LobeTree",StringComparison.OrdinalIgnoreCase) && n.Equals("rootOffset",StringComparison.OrdinalIgnoreCase)) return "Root Offset";
        if(type.Equals("FlameJet",StringComparison.OrdinalIgnoreCase) && n.Equals("target",StringComparison.OrdinalIgnoreCase)) return "Target";
        if(type.Equals("TerrainHandle",StringComparison.OrdinalIgnoreCase))
        {
            if(n.Equals("leftOffset",StringComparison.OrdinalIgnoreCase)) return "Left Curve";
            if(n.Equals("rightOffset",StringComparison.OrdinalIgnoreCase)) return "Right Curve";
            if(n.Equals("backHeight",StringComparison.OrdinalIgnoreCase)) return "Back Height";
        }
        if(n.StartsWith("handles[",StringComparison.OrdinalIgnoreCase)) return handleIndex>=0?$"Corner {handleIndex+1}":"Corner";
        if(n.Contains("direction",StringComparison.OrdinalIgnoreCase)) return "Direction";
        return Humanize(n);
    }

    private static string Humanize(string value)
    {
        if(string.IsNullOrWhiteSpace(value))return "Handle";
        int at=value.IndexOf('@');if(at>=0)value=value[..at];
        int colon=value.LastIndexOf(':');if(colon>0)value=value[..colon];
        var chars=new List<char>(value.Length+8);
        for(int i=0;i<value.Length;i++)
        {
            char c=value[i];
            if(i>0&&char.IsUpper(c)&&char.IsLower(value[i-1]))chars.Add(' ');
            chars.Add(i==0?char.ToUpperInvariant(c):c);
        }
        return new string(chars.ToArray()).Replace("Pos"," Position",StringComparison.Ordinal).Trim();
    }

}
