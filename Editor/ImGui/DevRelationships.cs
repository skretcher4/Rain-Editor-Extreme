using System;
using System.Collections.Generic;
using System.Linq;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 DevInterface.RelationshipPage port for the standalone editor.
// Overrides are intentionally session-only, like RelationshipPage.changedRelationships.
internal static class DevRelationshipOverrides
{
    private static readonly Dictionary<(string From,string To),CreatureRelationshipValue> Changed=new();
    public static int Count=>Changed.Count;
    private static (string From,string To) K(string a,string b)=>((a??"").ToLowerInvariant(),(b??"").ToLowerInvariant());
    public static bool TryGetDirect(string from,string to,out CreatureRelationshipValue value)=>Changed.TryGetValue(K(from,to),out value);
    public static void Set(string from,string to,CreatureRelationshipValue value){if(!string.IsNullOrWhiteSpace(from)&&!string.IsNullOrWhiteSpace(to))Changed[K(from,to)]=value;}
    public static void Reset(string from,string to)=>Changed.Remove(K(from,to));
    public static void Clear()=>Changed.Clear();
    // RelationshipPage.GetEffectiveRelationship: direct override, then changed relation inherited from crit1 ancestor, then vanilla relationship.
    public static bool TryGetEffectiveOverride(string from,string to,out CreatureRelationshipValue value)
    {
        value=default;
        if(Changed.Count==0)return false; // Also prevents re-entry while RainWorldCreatureCatalog static ctor is establishing base relationships.
        if(TryGetDirect(from,to,out value))return true;
        string ancestor=RainWorldCreatureCatalog.Get(from)?.Ancestor;
        return !string.IsNullOrWhiteSpace(ancestor)&&TryGetDirect(ancestor,to,out value);
    }
    // RelationshipPage.TryGetChangedRelationship(..., inherit:true): recurse either side for UI origin/color diagnostics.
    public static bool TryGetInheritedEither(string from,string to,out CreatureRelationshipValue value)
    {
        value=default;if(Changed.Count==0)return false;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);CreatureRelationshipValue found=default;
        bool Walk(string a,string b)
        {
            if(string.IsNullOrWhiteSpace(a)||string.IsNullOrWhiteSpace(b)||!seen.Add(a+">"+b))return false;
            if(TryGetDirect(a,b,out found))return true;
            var aa=RainWorldCreatureCatalog.Get(a)?.Ancestor; if(!string.IsNullOrWhiteSpace(aa)&&Walk(aa,b))return true;
            var ba=RainWorldCreatureCatalog.Get(b)?.Ancestor; if(!string.IsNullOrWhiteSpace(ba)&&Walk(a,ba))return true;
            return false;
        }
        bool ok=Walk(from,to);value=found;return ok;
    }
    public static IEnumerable<(string From,string To,CreatureRelationshipValue Value)> Entries()
        =>Changed.Select(kv=>(kv.Key.From,kv.Key.To,kv.Value));
}

internal sealed class DevRelationshipPageState
{
    public string SelectedCreature="Slugcat";
    public string Category="CurrentRegion";
    public string Order="RegisterOrder";
    public string Search="";
}

internal static class DevRelationshipPageModel
{
    public static readonly string[] Categories={"CurrentRegion","Lizards","Offscreen","ApexPredators","Predators","Prey","Food","Hazards","Misc","Neutral","Air","Water","Desert","Dark","Artificial"};
    public static readonly string[] Orders={"Alphabetical","FoodChain","Environment","RegisterOrder","MyRelationToYou","YourRelationToMe"};
    public static readonly CreatureRelationshipKind[] RelationOrder={CreatureRelationshipKind.Eats,CreatureRelationshipKind.Attacks,CreatureRelationshipKind.Antagonizes,CreatureRelationshipKind.AgressiveRival,CreatureRelationshipKind.PlaysWith,CreatureRelationshipKind.Pack,CreatureRelationshipKind.StayOutOfWay,CreatureRelationshipKind.Uncomfortable,CreatureRelationshipKind.Afraid,CreatureRelationshipKind.Ignores,CreatureRelationshipKind.DoesntTrack,CreatureRelationshipKind.SocialDependent};

    private static bool IsTop(string type,params string[] ancestors)
    {
        var t=RainWorldCreatureCatalog.Get(type);var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while(t!=null&&seen.Add(t.Type))
        {
            if(ancestors.Any(a=>t.Type.Equals(a,StringComparison.OrdinalIgnoreCase)))return true;
            if(string.IsNullOrWhiteSpace(t.Ancestor))break;t=RainWorldCreatureCatalog.Get(t.Ancestor);
        }
        return false;
    }
    private static bool IsLizard(string type)=>type.Equals("LizardTemplate",StringComparison.OrdinalIgnoreCase)||RainWorldCreatureCatalog.Get(type)?.Family.Equals("Lizard",StringComparison.OrdinalIgnoreCase)==true||IsTop(type,"LizardTemplate");

    public static string FoodCategory(string type)
    {
        if(IsTop(type,"Vulture","BigEel","MirosBird","DaddyLongLegs","Loach","Angler","DrillCrab")&&!type.Equals("Inspector",StringComparison.OrdinalIgnoreCase)
            || type.Equals("RedLizard",StringComparison.OrdinalIgnoreCase)||type.Equals("RedCentipede",StringComparison.OrdinalIgnoreCase)||type.Equals("TrainLizard",StringComparison.OrdinalIgnoreCase)||type.Equals("MirosVulture",StringComparison.OrdinalIgnoreCase)||type.Equals("BigMoth",StringComparison.OrdinalIgnoreCase))return "ApexPredators";
        if((IsLizard(type)&&!type.Equals("RedLizard",StringComparison.OrdinalIgnoreCase)&&!type.Equals("TrainLizard",StringComparison.OrdinalIgnoreCase))||IsTop(type,"BigSpider","DropBug")||type.Equals("LizardTemplate",StringComparison.OrdinalIgnoreCase)||type.Equals("Centipede",StringComparison.OrdinalIgnoreCase)||type.Equals("Centiwing",StringComparison.OrdinalIgnoreCase)||type.Equals("AquaCenti",StringComparison.OrdinalIgnoreCase)||type.Equals("BigSandGrub",StringComparison.OrdinalIgnoreCase))return "Predators";
        if(IsTop(type,"Slugcat","LanternMouse","CicadaA","Scavenger","JetFish")||new[]{"BigNeedleWorm","EggBug","Yeek","FireBug","SlugNPC","SmallMoth"}.Contains(type,StringComparer.OrdinalIgnoreCase))return "Prey";
        if(IsTop(type,"Fly","VultureGrub")||new[]{"SmallCentipede","SmallNeedleWorm","SandGrub","Rat","Tardigrade"}.Contains(type,StringComparer.OrdinalIgnoreCase))return "Food";
        if(IsTop(type,"Leech","TentaclePlant","GarbageWorm","Spider","Snail")||new[]{"BigJelly","StowawayBug","Barnacle","Frog","Rattler"}.Contains(type,StringComparer.OrdinalIgnoreCase))return "Hazards";
        return "Misc";
    }
    public static string EnvironmentCategory(string type)
    {
        var t=RainWorldCreatureCatalog.Get(type);if(t==null)return "Neutral";
        if(IsTop(type,"Spider","BigSpider","LanternMouse","MirosBird")||type.Equals("BlackLizard",StringComparison.OrdinalIgnoreCase)||type.Equals("MirosVulture",StringComparison.OrdinalIgnoreCase))return "Dark";
        if(IsTop(type,"Overseer","TempleGuard","BoxWorm","FireSprite","RippleSpider")||type.Equals("Inspector",StringComparison.OrdinalIgnoreCase))return "Artificial";
        if(IsTop(type,"DrillCrab","SandGrub")||type.Equals("IndigoLizard",StringComparison.OrdinalIgnoreCase))return "Desert";
        bool wet=t.WaterRelationship.Equals("Amphibious",StringComparison.OrdinalIgnoreCase)||t.WaterRelationship.Equals("WaterOnly",StringComparison.OrdinalIgnoreCase);
        if(wet&&!IsTop(type,"DaddyLongLegs","Slugcat","Overseer"))return "Water";
        return t.CanFly?"Air":"Neutral";
    }
    // RelationshipPage.IsCreatureInCategory(Offscreen) is exactly CreatureTemplate.hibernateOffScreen.
    private static bool IsOffscreen(string type)=>RainWorldCreatureCatalog.Get(type)?.HibernateOffScreen==true;

    public static List<RainWorldCreatureTemplateInfo> Filter(string category,IEnumerable<string> currentRoomTypes)
    {
        var current=new HashSet<string>(currentRoomTypes??Array.Empty<string>(),StringComparer.OrdinalIgnoreCase){"Slugcat"};
        IEnumerable<RainWorldCreatureTemplateInfo> q=RainWorldCreatureCatalog.All;
        if(category.Equals("CurrentRegion",StringComparison.OrdinalIgnoreCase))q=q.Where(t=>current.Contains(t.Type));
        else if(category.Equals("Lizards",StringComparison.OrdinalIgnoreCase))q=q.Where(t=>IsLizard(t.Type));
        else if(category.Equals("Offscreen",StringComparison.OrdinalIgnoreCase))q=q.Where(t=>IsOffscreen(t.Type));
        else if(new[]{"ApexPredators","Predators","Prey","Food","Hazards","Misc"}.Contains(category,StringComparer.OrdinalIgnoreCase))q=q.Where(t=>FoodCategory(t.Type).Equals(category,StringComparison.OrdinalIgnoreCase));
        else q=q.Where(t=>EnvironmentCategory(t.Type).Equals(category,StringComparison.OrdinalIgnoreCase));
        return q.ToList();
    }
    public static IEnumerable<RainWorldCreatureTemplateInfo> Order(IEnumerable<RainWorldCreatureTemplateInfo> input,string order,string selected)
    {
        var q=input??Enumerable.Empty<RainWorldCreatureTemplateInfo>();
        if(order.Equals("Alphabetical",StringComparison.OrdinalIgnoreCase))return q.OrderBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase);
        if(order.Equals("FoodChain",StringComparison.OrdinalIgnoreCase))return q.OrderBy(x=>Array.IndexOf(new[]{"ApexPredators","Predators","Prey","Food","Hazards","Misc"},FoodCategory(x.Type))).ThenBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase);
        if(order.Equals("Environment",StringComparison.OrdinalIgnoreCase))return q.OrderBy(x=>Array.IndexOf(new[]{"Neutral","Air","Water","Desert","Dark","Artificial"},EnvironmentCategory(x.Type))).ThenBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase);
        if(order.Equals("MyRelationToYou",StringComparison.OrdinalIgnoreCase))return q.OrderBy(x=>Array.IndexOf(RelationOrder,RainWorldCreatureCatalog.GetRelationship(selected,x.Type).Kind)).ThenByDescending(x=>RainWorldCreatureCatalog.GetRelationship(selected,x.Type).Intensity);
        if(order.Equals("YourRelationToMe",StringComparison.OrdinalIgnoreCase))return q.OrderBy(x=>Array.IndexOf(RelationOrder,RainWorldCreatureCatalog.GetRelationship(x.Type,selected).Kind)).ThenByDescending(x=>RainWorldCreatureCatalog.GetRelationship(x.Type,selected).Intensity);
        var index=RainWorldCreatureCatalog.All.Select((v,i)=>(v.Type,i)).ToDictionary(x=>x.Type,x=>x.i,StringComparer.OrdinalIgnoreCase);
        return q.OrderBy(x=>index.TryGetValue(x.Type,out int i)?i:int.MaxValue);
    }
}
