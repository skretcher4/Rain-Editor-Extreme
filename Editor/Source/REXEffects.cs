using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Rain_Editor_Xtreme
{
    internal sealed class RexEffectOption
    {
        public string Name = string.Empty;
        public readonly List<string> Choices = new List<string>();
        public string StringValue = string.Empty;
        public int IntValue;
        public bool IsNumeric;

        public RexEffectOption Clone()
        {
            RexEffectOption o = new RexEffectOption();
            o.Name = Name;
            o.Choices.AddRange(Choices);
            o.StringValue = StringValue;
            o.IntValue = IntValue;
            o.IsNumeric = IsNumeric;
            return o;
        }
    }

    internal sealed class RexEffectData
    {
        public string Name = string.Empty;
        public string Type = "nn";
        public bool CrossScreen;
        public float[,] Matrix;
        public readonly List<RexEffectOption> Options = new List<RexEffectOption>();
        public int Repeats;
        public float AffectOpenAreas;
        public bool Binary;
        public bool Single;
        public string CatalogGroup = string.Empty;

        public RexEffectData Clone()
        {
            RexEffectData e = new RexEffectData();
            e.Name = Name;
            e.Type = Type;
            e.CrossScreen = CrossScreen;
            e.Repeats = Repeats;
            e.AffectOpenAreas = AffectOpenAreas;
            e.Binary = Binary;
            e.Single = Single;
            e.CatalogGroup = CatalogGroup;
            if (Matrix != null) e.Matrix = (float[,])Matrix.Clone();
            for (int i = 0; i < Options.Count; i++) e.Options.Add(Options[i].Clone());
            return e;
        }

        public RexEffectOption FindOption(string name)
        {
            for (int i = 0; i < Options.Count; i++)
                if (string.Equals(Options[i].Name, name, StringComparison.OrdinalIgnoreCase)) return Options[i];
            return null;
        }
    }

    internal sealed class RexEffectCatalogEntry
    {
        public string Group = string.Empty;
        public string Name = string.Empty;
        public bool Binary;
        public bool Single;
        public bool CrossScreen;
        public string Type = "nn";
        public int Repeats;
        public float AffectOpenAreas;
        public float FillWith;
        public bool UseLayers;
        public bool UsePlantColor;
        public bool Use3D;
        public bool RequireInBounds;
        // Vanilla RWLE effects must use the exact option schema created by effectsEditor.newEffect.
        // Heuristics are retained only for unknown/custom effects.
        public bool OfficialExact;
        public readonly List<RexEffectOption> TemplateOptions = new List<RexEffectOption>();
    }

    internal sealed class RexEffectCatalog
    {
        public readonly List<string> Groups = new List<string>();
        public readonly List<List<RexEffectCatalogEntry>> Entries = new List<List<RexEffectCatalogEntry>>();
        private readonly Dictionary<string, RexEffectCatalogEntry> byName = new Dictionary<string, RexEffectCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly object LoadCacheSync = new object();
        private static string LoadCacheKey = string.Empty;
        private static long LoadCacheEffectsStamp;
        private static long LoadCacheCustomStamp;
        private static RexEffectCatalog LoadCacheCatalog;

        public static RexEffectCatalog Load(string dataRoot, string editorRoot)
        {
            string path = string.Empty;
            if (!string.IsNullOrEmpty(dataRoot))
            {
                string p = Path.Combine(dataRoot, "effectsInit.txt");
                if (File.Exists(p)) path = p;
            }
            if (string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(editorRoot))
            {
                string p = Path.Combine(editorRoot, "Assets", "EditorData", "effectsInit.txt");
                if (File.Exists(p)) path = p;
            }

            string customPath = string.IsNullOrEmpty(dataRoot) ? string.Empty : Path.Combine(dataRoot, "Effects", "Init.txt");
            long effectsStamp = 0, customStamp = 0;
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) effectsStamp = File.GetLastWriteTimeUtc(path).Ticks; } catch { }
            try { if (!string.IsNullOrEmpty(customPath) && File.Exists(customPath)) customStamp = File.GetLastWriteTimeUtc(customPath).Ticks; } catch { }
            string cacheKey = (path ?? string.Empty) + "|" + (customPath ?? string.Empty);
            lock (LoadCacheSync)
            {
                if (LoadCacheCatalog != null && cacheKey == LoadCacheKey && effectsStamp == LoadCacheEffectsStamp && customStamp == LoadCacheCustomStamp)
                    return LoadCacheCatalog;
            }

            RexEffectCatalog c = new RexEffectCatalog();
            string[] lines;
            try { lines = !string.IsNullOrEmpty(path) ? File.ReadAllLines(path) : FallbackEffectsInit.Split(new char[] {'\r','\n'}, StringSplitOptions.RemoveEmptyEntries); }
            catch { lines = FallbackEffectsInit.Split(new char[] {'\r','\n'}, StringSplitOptions.RemoveEmptyEntries); }

            string current = "Effects";
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("Rain World Community Editor", StringComparison.OrdinalIgnoreCase)) continue;
                if (line[0] == '-')
                {
                    current = line.Substring(1).Trim();
                    if (current.Length == 0) current = "Effects";
                    current = NormalizeContinuationGroup(current, c.Groups.Count > 0 ? c.Groups[c.Groups.Count - 1] : string.Empty);
                    continue;
                }
                c.Add(current, CreateDefinition(current, line));
            }
            c.LoadCustomDefinitions(dataRoot);
            lock (LoadCacheSync)
            {
                LoadCacheKey = cacheKey;LoadCacheEffectsStamp = effectsStamp;LoadCacheCustomStamp = customStamp;LoadCacheCatalog = c;
            }
            return c;
        }

        private static string NormalizeContinuationGroup(string name, string previous)
        {
            string n = name.Trim();
            int end = n.Length - 1;
            while (end >= 0 && char.IsDigit(n[end])) end--;
            string baseName = n.Substring(0, end + 1).TrimEnd();
            if (baseName.Length > 0 && previous.Length > 0 && string.Equals(baseName, previous, StringComparison.OrdinalIgnoreCase)) return previous;
            return n;
        }

        private void Add(string group, RexEffectCatalogEntry entry)
        {
            int gi = -1;
            for (int i = 0; i < Groups.Count; i++) if (string.Equals(Groups[i], group, StringComparison.OrdinalIgnoreCase)) { gi = i; break; }
            if (gi < 0) { gi = Groups.Count; Groups.Add(group); Entries.Add(new List<RexEffectCatalogEntry>()); }
            entry.Group = group;
            Entries[gi].Add(entry);
            byName[entry.Name] = entry;
        }

        public RexEffectCatalogEntry Find(string name)
        {
            RexEffectCatalogEntry e;
            return byName.TryGetValue(name ?? string.Empty, out e) ? e : null;
        }

        private static RexEffectCatalogEntry CreateDefinition(string group, string name)
        {
            RexEffectCatalogEntry e = new RexEffectCatalogEntry();
            e.Group = group;
            e.Name = name;

            // Fallback inference is intentionally only for unknown/modded effects. The original REX
            // implementation used these group-name heuristics for vanilla too; that produced invalid
            // gEEprops records (Root Grass was crossScreen + Require In-Bounds and had no Color).
            string g = group.ToLowerInvariant();
            string n = name.ToLowerInvariant();
            e.Single = g.Contains("individual");
            e.Binary = e.Single;
            e.CrossScreen = g.Contains("plant") || g.Contains("grow") || g.Contains("root");
            e.UseLayers = g.Contains("plant") || g.Contains("artificial") || g.Contains("restoration") || e.Single;
            e.UsePlantColor = n.Contains("colored") || g.Contains("lb plant") || g.Contains("nautillo") || g.Contains("intrepid");
            e.RequireInBounds = g.Contains("plant") && !e.Single;
            if (g.Contains("erosion"))
            {
                e.Type = "standardErosion";
                e.Repeats = 100;
                e.AffectOpenAreas = 0.5f;
            }
            if (string.Equals(name, "BlackGoo", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "Super BlackGoo", StringComparison.OrdinalIgnoreCase)) e.FillWith = 100f;

            ApplyOfficialVanillaDefinition(e);
            return e;
        }

        private static bool NameIs(string value, params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
                if (string.Equals(value, names[i], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void ResetForOfficial(RexEffectCatalogEntry e)
        {
            e.OfficialExact = true;
            e.Binary = false;
            e.Single = false;
            e.CrossScreen = false;
            e.Type = "nn";
            e.Repeats = 0;
            e.AffectOpenAreas = 0f;
            e.FillWith = 0f;
            e.UseLayers = false;
            e.UsePlantColor = false;
            e.Use3D = false;
            e.RequireInBounds = false;
            e.TemplateOptions.Clear();
        }

        private static void AddTemplateChoice(RexEffectCatalogEntry e, string name, string[] choices, string value)
        {
            e.TemplateOptions.Add(MakeChoice(name, choices, value));
        }

        // Port of the vanilla cases in RWLE/Drizzle effectsEditor.newEffect. Keep this table exact:
        // option ORDER is significant to a few legacy render scripts (standard plants use Layers as
        // option #2), so do not turn this back into category heuristics.
        private static void ApplyOfficialVanillaDefinition(RexEffectCatalogEntry e)
        {
            string name = e.Name ?? string.Empty;
            bool known = NameIs(name,
                "Slime", "SlimeX3", "DecalsOnlySlime", "Melt", "Rust", "Barnacles",
                "Erode", "Super Erode", "Roughen", "Super Melt", "Destructive Melt",
                "Rubble", "Fungi Flowers", "Lighthouse Flowers", "Fern", "Giant Mushroom",
                "Sprawlbush", "sprawlBush", "featherFern", "Fungus Tree",
                "Root Grass", "Growers", "Cacti", "Rain Moss", "Seed Pods", "Grass",
                "Arm Growers", "Horse Tails", "Circuit Plants", "Feather Plants",
                "Rollers", "Thorn Growers", "Garbage Spirals", "Wires", "Chains",
                "BlackGoo", "Hang Roots", "Thick Roots", "Shadow Plants",
                "Restore As Scaffolding", "Restore As Pipes", "Ceramic Chaos",
                "DaddyCorruption", "Slag", "DarkSlime");
            if (!known) return;

            ResetForOfficial(e);

            if (NameIs(name, "Slime"))
            {
                e.Type = "standardErosion"; e.Repeats = 130; e.AffectOpenAreas = 0.5f;
                AddTemplateChoice(e, "3D", new string[] { "Off", "On" }, "Off");
            }
            else if (NameIs(name, "SlimeX3"))
            {
                e.Type = "standardErosion"; e.Repeats = 390; e.AffectOpenAreas = 0.5f;
                AddTemplateChoice(e, "3D", new string[] { "Off", "On" }, "Off");
            }
            else if (NameIs(name, "DecalsOnlySlime"))
            {
                e.Type = "standardErosion"; e.Repeats = 130; e.AffectOpenAreas = 0.5f;
            }
            else if (NameIs(name, "Melt"))
            {
                e.Type = "standardErosion"; e.Repeats = 60; e.AffectOpenAreas = 0.5f;
            }
            else if (NameIs(name, "Rust"))
            {
                e.Type = "standardErosion"; e.Repeats = 60; e.AffectOpenAreas = 0.2f;
                AddTemplateChoice(e, "3D", new string[] { "Off", "On" }, "Off");
            }
            else if (NameIs(name, "Barnacles"))
            {
                e.Type = "standardErosion"; e.Repeats = 60; e.AffectOpenAreas = 0.3f;
                AddTemplateChoice(e, "3D", new string[] { "Off", "On" }, "Off");
            }
            else if (NameIs(name, "Erode"))
            {
                e.Type = "standardErosion"; e.Repeats = 80; e.AffectOpenAreas = 0.5f;
            }
            else if (NameIs(name, "Super Erode"))
            {
                e.Type = "standardErosion"; e.Repeats = 60; e.AffectOpenAreas = 0.5f;
            }
            else if (NameIs(name, "Roughen"))
            {
                e.Type = "standardErosion"; e.Repeats = 30; e.AffectOpenAreas = 0.05f;
            }
            else if (NameIs(name, "Super Melt", "Destructive Melt"))
            {
                e.Type = "standardErosion"; e.Repeats = 50; e.AffectOpenAreas = 0.5f;
                AddTemplateChoice(e, "3D", new string[] { "Off", "On" }, "Off");
            }
            else if (NameIs(name, "Rubble"))
            {
                AddTemplateChoice(e, "Layers", FullLayerChoices, "All");
            }
            else if (NameIs(name, "Fungi Flowers", "Lighthouse Flowers"))
            {
                e.Binary = true; e.Single = true;
                AddTemplateChoice(e, "Layers", ThreeLayerChoices, "1");
            }
            else if (NameIs(name, "Fern", "Giant Mushroom", "Sprawlbush", "sprawlBush", "featherFern", "Fungus Tree"))
            {
                e.Binary = true; e.Single = true;
                AddTemplateChoice(e, "Layers", ThreeLayerChoices, "1");
                AddTemplateChoice(e, "Color", PlantColorChoices, "Color2");
            }
            else if (NameIs(name, "Root Grass", "Growers", "Cacti", "Rain Moss", "Seed Pods", "Grass", "Arm Growers", "Horse Tails", "Circuit Plants", "Feather Plants"))
            {
                AddTemplateChoice(e, "Layers", FullLayerChoices, "All");
                AddTemplateChoice(e, "Color", PlantColorChoices, "Color2");
                e.CrossScreen = NameIs(name, "Growers", "Arm Growers");
            }
            else if (NameIs(name, "Rollers", "Thorn Growers", "Garbage Spirals"))
            {
                AddTemplateChoice(e, "Layers", FullLayerChoices, "All");
                AddTemplateChoice(e, "Color", PlantColorChoices, "Color2");
                e.CrossScreen = true;
            }
            else if (NameIs(name, "Wires"))
            {
                AddTemplateChoice(e, "Layers", FullLayerChoices, "All");
                AddTemplateChoice(e, "Fatness", new string[] { "1px", "2px", "3px", "random" }, "2px");
                // Original Lingo assigns local `crossScreen = 1` here rather than ef.crossScreen;
                // the actual exported effect instance therefore remains false.
            }
            else if (NameIs(name, "Chains"))
            {
                AddTemplateChoice(e, "Layers", FullLayerChoices, "All");
                AddTemplateChoice(e, "Size", new string[] { "Small", "FAT" }, "Small");
                e.CrossScreen = true;
            }
            else if (NameIs(name, "BlackGoo"))
            {
                e.FillWith = 100f;
                e.Binary = true;
            }
            else if (NameIs(name, "Hang Roots", "Thick Roots", "Shadow Plants"))
            {
                AddTemplateChoice(e, "Layers", FullLayerChoices, "All");
                e.CrossScreen = true;
            }
            else if (NameIs(name, "Restore As Scaffolding", "Restore As Pipes"))
            {
                e.Binary = true; e.Single = true;
                AddTemplateChoice(e, "Layers", FullLayerChoices, "All");
            }
            else if (NameIs(name, "Ceramic Chaos"))
            {
                AddTemplateChoice(e, "Colored", new string[] { "None", "White" }, "White");
            }
            // DaddyCorruption, Slag and DarkSlime intentionally have no extra newEffect options.
        }

        private static readonly string[] FullLayerChoices = new string[] { "All", "1", "2", "3", "1:st and 2:nd", "2:nd and 3:rd" };
        private static readonly string[] ThreeLayerChoices = new string[] { "1", "2", "3" };
        private static readonly string[] PlantColorChoices = new string[] { "Color1", "Color2", "Dead" };
        private static readonly object SeedGate = new object();
        private static readonly Random SeedRandom = new Random();

        private static int NewOfficialSeed()
        {
            lock (SeedGate) return SeedRandom.Next(1, 501);
        }

        private static string CanonicalChoice(RexEffectOption template, RexEffectOption old)
        {
            if (old == null) return template.StringValue;
            for (int i = 0; i < template.Choices.Count; i++)
                if (string.Equals(template.Choices[i], old.StringValue, StringComparison.OrdinalIgnoreCase)) return template.Choices[i];
            return template.StringValue;
        }

        private static void NormalizeFromDefinition(RexEffectData effect, RexEffectCatalogEntry def)
        {
            if (effect == null || def == null || !def.OfficialExact) return;
            var oldByName = new Dictionary<string, RexEffectOption>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < effect.Options.Count; i++)
                if (!string.IsNullOrEmpty(effect.Options[i].Name) && !oldByName.ContainsKey(effect.Options[i].Name)) oldByName.Add(effect.Options[i].Name, effect.Options[i]);

            effect.Type = def.Type;
            effect.CrossScreen = def.CrossScreen;
            effect.Repeats = def.Repeats;
            effect.AffectOpenAreas = def.AffectOpenAreas;
            effect.Binary = def.Binary;
            effect.Single = def.Single;
            if (!string.IsNullOrEmpty(def.Group)) effect.CatalogGroup = def.Group;

            effect.Options.Clear();
            effect.Options.Add(MakeChoice("Delete/Move", new string[] { "Delete", "Move Back", "Move Forth" }, string.Empty));
            for (int i = 0; i < def.TemplateOptions.Count; i++)
            {
                RexEffectOption t = def.TemplateOptions[i].Clone();
                RexEffectOption old;
                if (oldByName.TryGetValue(t.Name, out old))
                {
                    if (t.Choices.Count > 0) t.StringValue = CanonicalChoice(t, old);
                    else if (t.IsNumeric && old.IsNumeric) t.IntValue = old.IntValue;
                }
                effect.Options.Add(t);
            }

            int seedValue = 0;
            RexEffectOption oldSeed;
            if (oldByName.TryGetValue("Seed", out oldSeed) && oldSeed.IsNumeric) seedValue = oldSeed.IntValue;
            if (seedValue < 1 || seedValue > 500) seedValue = NewOfficialSeed();
            RexEffectOption seed = new RexEffectOption(); seed.Name = "Seed"; seed.IsNumeric = true; seed.IntValue = seedValue;
            effect.Options.Add(seed);
        }

        public bool NormalizeEffect(RexEffectData effect)
        {
            if (effect == null) return false;
            RexEffectCatalogEntry def = Find(effect.Name);
            if (def == null || !def.OfficialExact) return false;
            NormalizeFromDefinition(effect, def);
            return true;
        }

        public static bool NormalizeOfficialEffect(RexEffectData effect)
        {
            if (effect == null || string.IsNullOrEmpty(effect.Name)) return false;
            RexEffectCatalogEntry def = CreateDefinition(effect.CatalogGroup ?? string.Empty, effect.Name);
            if (!def.OfficialExact) return false;
            NormalizeFromDefinition(effect, def);
            return true;
        }

        private void LoadCustomDefinitions(string dataRoot)
        {
            if (string.IsNullOrEmpty(dataRoot)) return;
            string path = Path.Combine(dataRoot, "Effects", "Init.txt");
            if (!File.Exists(path)) return;
            string group = "Custom";
            try
            {
                foreach (string raw in File.ReadLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0) continue;
                    if (line[0] == '-') { group = line.Substring(1).Trim(); continue; }
                    string name = RexEffectsText.FindQuotedProperty(line, "nm");
                    string type = RexEffectsText.FindQuotedProperty(line, "tp");
                    if (string.IsNullOrEmpty(name)) continue;
                    RexEffectCatalogEntry e = Find(name);
                    if (e == null) { e = CreateDefinition(group, name); Add(group, e); }
                    // Never let a mod/custom Init.txt overwrite the stock RWLE schema for a stock name.
                    if (e.OfficialExact) continue;
                    string lower = (type ?? string.Empty).ToLowerInvariant();
                    bool individual = lower == "individual" || lower == "individualhanger" || lower == "individualclinger";
                    bool plant = lower == "grower" || lower == "hanger" || lower == "clinger" || lower == "standardclinger" || lower == "individualhanger" || lower == "individualclinger";
                    bool wall = lower == "wall";
                    e.Single = individual; e.Binary = individual; e.UseLayers = true; e.CrossScreen = plant; e.RequireInBounds = plant;
                    e.UsePlantColor = RexEffectsText.FindIntProperty(line, "pickColor", 0) == 1;
                    e.Use3D = wall && RexEffectsText.FindIntProperty(line, "can3D", 0) == 2;
                }
            }
            catch { }
        }

        public RexEffectData CreateEffect(string name, int width, int height)
        {
            RexEffectCatalogEntry def = Find(name);
            if (def == null) def = CreateDefinition("Effects", name);
            RexEffectData e = new RexEffectData();
            e.Name = def.Name;
            e.CatalogGroup = def.Group;
            e.Type = def.Type;
            e.CrossScreen = def.CrossScreen;
            e.Repeats = def.Repeats;
            e.AffectOpenAreas = def.AffectOpenAreas;
            e.Binary = def.Binary;
            e.Single = def.Single;
            e.Matrix = new float[Math.Max(1,width), Math.Max(1,height)];
            if (def.FillWith != 0f)
                for (int x = 0; x < width; x++) for (int y = 0; y < height; y++) e.Matrix[x,y] = def.FillWith;
            e.Options.Add(MakeChoice("Delete/Move", new string[] { "Delete", "Move Back", "Move Forth" }, string.Empty));
            if (def.OfficialExact)
            {
                for (int i = 0; i < def.TemplateOptions.Count; i++) e.Options.Add(def.TemplateOptions[i].Clone());
            }
            else
            {
                if (def.UseLayers) e.Options.Add(MakeChoice("Layers", FullLayerChoices, def.Single ? "1" : "All"));
                if (def.Use3D) e.Options.Add(MakeChoice("3D", new string[] { "Off", "On" }, "Off"));
                if (def.UsePlantColor) e.Options.Add(MakeChoice("Color", PlantColorChoices, "Color2"));
                if (def.RequireInBounds) e.Options.Add(MakeChoice("Require In-Bounds", new string[] { "Yes", "No" }, "No"));
            }
            RexEffectOption seed = new RexEffectOption(); seed.Name = "Seed"; seed.IsNumeric = true; seed.IntValue = NewOfficialSeed(); e.Options.Add(seed);
            return e;
        }

        private static RexEffectOption MakeChoice(string name, string[] choices, string value)
        {
            RexEffectOption o = new RexEffectOption(); o.Name = name; o.StringValue = value; o.Choices.AddRange(choices); return o;
        }

        private const string FallbackEffectsInit = @"Rain World Community Editor; v5.0.0; Editor effects initialisation file
-Natural
Slime
Melt
Rust
Barnacles
Rubble
DecalsOnlySlime
-Erosion
Roughen
SlimeX3
Super Melt
Destructive Melt
Erode
Super Erode
DaddyCorruption
-Artificial
Wires
Chains
-Plants
Root Grass
Seed Pods
Growers
Cacti
Rain Moss
Hang Roots
Grass
-Plants2
Arm Growers
Horse Tails
Circuit Plants
Feather Plants
Thorn Growers
Rollers
Garbage Spirals
-Plants3
Thick Roots
Shadow Plants
-Plants (Individual)
Fungi Flowers
Lighthouse Flowers
Fern
Giant Mushroom
Sprawlbush
featherFern
Fungus Tree
-Paint Effects
BlackGoo
DarkSlime
-Restoration
Restore As Scaffolding
Ceramic Chaos
-Watcher DLC
Fez Tree
Meat Blobs
Brain Growers
Upside Down Brain Growers
-LB Plants
Colored Hang Roots
Colored Thick Roots
Colored Shadow Plants
Colored Lighthouse Flowers
Colored Fungi Flowers
Root Plants
-LB Plants 2
Foliage
Mistletoe
High Fern
High Grass
Little Flowers
Wastewater Mold
-LB Plants 3
Spinets
Small Springs
Mini Growers
Clovers
Reeds
Lavenders
Dense Mold
-LB Erosion
Ultra Super Erode
Impacts
-LB Paint Effects
Super BlackGoo
Stained Glass Properties
-LB Natural
Colored Barnacles
Colored Rubble
Fat Slime
Sand
-LB Artificial
Assorted Trash
Colored Wires
Colored Chains
Ring Chains
-Dakras Plants
Left Facing Kelp
Right Facing Kelp
Mixed Facing Kelp
Bubble Grower
Moss Wall
Club Moss
Dandelions
-Leo Plants
Ivy
-Nautillo Plants
Fuzzy Growers
Leaf Growers
Meat Growers
Hyacinths
Seed Grass
Orb Plants
Storm Plants
-Nautillo Plants 2
Coral Growers
Horror Growers
-Tronsx Plants
Thunder Growers
-Intrepid Plants
Ice Growers
Grass Growers
Fancy Growers
-LudoCrypt Plants
Mushroom Stubs
-Alduris Effects
Mosaic Plants
Lollipop Mold
Cobwebs
Fingers
Sprawlroots
Fungus Roots
-April Plants
Grape Roots
Og Grass
Hand Growers
Head Lamp
Ceiling Lamp
Spindles";
    }

    internal static class RexEffectsText
    {
        public static List<RexEffectData> ParseLine(string line, int width, int height, RexEffectCatalog catalog)
        {
            List<RexEffectData> result = new List<RexEffectData>();
            if (string.IsNullOrEmpty(line)) return result;
            string effects = ExtractPropertyValue(line, "effects");
            if (string.IsNullOrEmpty(effects) || effects[0] != '[') return result;
            string inner = effects.Substring(1, Math.Max(0, effects.Length - 2));
            List<string> items = SplitTopLevel(inner);
            for (int i = 0; i < items.Count; i++)
            {
                string s = items[i].Trim();
                if (s.Length == 0 || s[0] != '[') continue;
                RexEffectData e = ParseEffect(s, width, height, catalog);
                if (e != null) result.Add(e);
            }
            return result;
        }

        private static RexEffectData ParseEffect(string s, int width, int height, RexEffectCatalog catalog)
        {
            RexEffectData e = new RexEffectData();
            e.Name = FindQuotedProperty(s, "nm");
            if (string.IsNullOrEmpty(e.Name)) return null;
            string tp = FindQuotedProperty(s, "tp");
            e.Type = string.IsNullOrEmpty(tp) ? "nn" : tp;
            e.CrossScreen = FindIntProperty(s, "crossScreen", 0) != 0;
            e.Repeats = FindIntProperty(s, "repeats", 0);
            e.AffectOpenAreas = FindFloatProperty(s, "affectOpenAreas", 0f);
            RexEffectCatalogEntry def = catalog == null ? null : catalog.Find(e.Name);
            if (def != null) { e.Binary = def.Binary; e.Single = def.Single; e.CatalogGroup = def.Group; }
            e.Matrix = ParseMatrix(ExtractPropertyValue(s, "mtrx"), width, height);
            ParseOptions(ExtractPropertyValue(s, "Options"), e.Options);
            // Repair REX-authored legacy records before Drizzle ever sees them. This is deliberately
            // limited to exact known vanilla names; custom/LB/Watcher effects are preserved verbatim.
            if (catalog != null) catalog.NormalizeEffect(e);
            else RexEffectCatalog.NormalizeOfficialEffect(e);
            return e;
        }

        private static float[,] ParseMatrix(string raw, int width, int height)
        {
            float[,] m = new float[Math.Max(1,width), Math.Max(1,height)];
            if (string.IsNullOrEmpty(raw) || raw[0] != '[') return m;
            string inner = raw.Substring(1, Math.Max(0, raw.Length - 2));
            List<string> cols = SplitTopLevel(inner);
            for (int x = 0; x < cols.Count && x < width; x++)
            {
                string c = cols[x].Trim();
                if (c.Length < 2 || c[0] != '[') continue;
                List<string> vals = SplitTopLevel(c.Substring(1, c.Length - 2));
                for (int y = 0; y < vals.Count && y < height; y++)
                {
                    float v; if (float.TryParse(vals[y], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) m[x,y] = Math.Max(0f, Math.Min(100f, v));
                }
            }
            return m;
        }

        private static void ParseOptions(string raw, List<RexEffectOption> output)
        {
            if (string.IsNullOrEmpty(raw) || raw[0] != '[') return;
            string inner = raw.Substring(1, Math.Max(0, raw.Length - 2));
            List<string> opts = SplitTopLevel(inner);
            for (int i = 0; i < opts.Count; i++)
            {
                string item = opts[i].Trim();
                if (item.Length < 2 || item[0] != '[') continue;
                List<string> parts = SplitTopLevel(item.Substring(1, item.Length - 2));
                if (parts.Count < 3) continue;
                RexEffectOption o = new RexEffectOption();
                o.Name = Unquote(parts[0].Trim());
                string list = parts[1].Trim();
                if (list.Length >= 2 && list[0] == '[')
                {
                    List<string> choices = SplitTopLevel(list.Substring(1, list.Length - 2));
                    for (int k = 0; k < choices.Count; k++) if (choices[k].Trim().Length > 0) o.Choices.Add(Unquote(choices[k].Trim()));
                }
                string value = parts[2].Trim();
                if (o.Choices.Count == 0 && value.Length > 0 && value[0] != '"')
                {
                    o.IsNumeric = true; int iv; if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) o.IntValue = iv;
                }
                else o.StringValue = Unquote(value);
                output.Add(o);
            }
        }

        public static string SerializeLine(List<RexEffectData> effects, int width, int height)
        {
            StringBuilder sb = new StringBuilder(Math.Max(512, width * height * Math.Max(1, effects == null ? 0 : effects.Count) * 5));
            sb.Append("[#lastKeys: [], #Keys: [], #lstMsPs: point(0, 0), #effects: [");
            if (effects != null)
            {
                for (int i = 0; i < effects.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    AppendEffect(sb, effects[i], width, height);
                }
            }
            int on = effects != null && effects.Count > 0 ? 1 : 0;
            sb.Append("], #emPos: point(1, 1), #editEffect: ").Append(on).Append(", #selectEditEffect: ").Append(on).Append(", #mode: \"createNew\", #brushSize: 5]");
            return sb.ToString();
        }

        private static void AppendEffect(StringBuilder sb, RexEffectData e, int width, int height)
        {
            // Last line of defense for documents that stayed open across a catalog refresh: never
            // serialize malformed known-vanilla option layouts into the preview snapshot.
            bool officialExact = RexEffectCatalog.NormalizeOfficialEffect(e);
            sb.Append("[#nm: \"").Append(Escape(e.Name)).Append("\", #tp: \"").Append(Escape(string.IsNullOrEmpty(e.Type) ? "nn" : e.Type)).Append("\", #crossScreen: ").Append(e.CrossScreen ? 1 : 0).Append(", #mtrx: [");
            for (int x = 0; x < width; x++)
            {
                if (x > 0) sb.Append(", "); sb.Append('[');
                for (int y = 0; y < height; y++)
                {
                    if (y > 0) sb.Append(", ");
                    float v = e.Matrix == null || x >= e.Matrix.GetLength(0) || y >= e.Matrix.GetLength(1) ? 0f : e.Matrix[x,y];
                    sb.Append(v.ToString("0.0000", CultureInfo.InvariantCulture));
                }
                sb.Append(']');
            }
            sb.Append("], #Options: [");
            bool wrote = false;
            for (int i = 0; i < e.Options.Count; i++)
            {
                RexEffectOption o = e.Options[i];
                if (wrote) sb.Append(", "); wrote = true;
                sb.Append("[\"").Append(Escape(o.Name)).Append("\", [");
                for (int j = 0; j < o.Choices.Count; j++) { if (j > 0) sb.Append(", "); sb.Append('"').Append(Escape(o.Choices[j])).Append('"'); }
                sb.Append("], ");
                if (o.IsNumeric) sb.Append(o.IntValue.ToString(CultureInfo.InvariantCulture));
                else sb.Append('"').Append(Escape(o.StringValue)).Append('"');
                sb.Append(']');
            }
            if (!wrote)
            {
                sb.Append("[\"Delete/Move\", [\"Delete\", \"Move Back\", \"Move Forth\"], \"\"], [\"Seed\", [], 1]");
            }
            sb.Append(']');
            // Vanilla newEffect only adds erosion properties to standardErosion effects. Keep unknown
            // custom records backward-compatible with REX's older serializer, but write stock effects
            // exactly like RWLE.
            if (!officialExact || string.Equals(e.Type, "standardErosion", StringComparison.OrdinalIgnoreCase))
                sb.Append(", #repeats: ").Append(e.Repeats.ToString(CultureInfo.InvariantCulture)).Append(", #affectOpenAreas: ").Append(e.AffectOpenAreas.ToString("0.####", CultureInfo.InvariantCulture));
            sb.Append(']');
        }

        public static string FindQuotedProperty(string text, string key)
        {
            string v = ExtractPropertyValue(text, key); return Unquote(v == null ? string.Empty : v.Trim());
        }
        public static int FindIntProperty(string text, string key, int fallback)
        {
            string v = ExtractPropertyValue(text, key); int n; return int.TryParse((v ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : fallback;
        }
        public static float FindFloatProperty(string text, string key, float fallback)
        {
            string v = ExtractPropertyValue(text, key); float n; return float.TryParse((v ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? n : fallback;
        }

        public static string ExtractPropertyValue(string text, string key)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            int p = text.IndexOf("#" + key, StringComparison.OrdinalIgnoreCase);
            if (p < 0) p = text.IndexOf("#" + key.ToLowerInvariant(), StringComparison.OrdinalIgnoreCase);
            if (p < 0) return string.Empty;
            int colon = text.IndexOf(':', p + key.Length + 1); if (colon < 0) return string.Empty;
            int i = colon + 1; while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) return string.Empty;
            char ch = text[i];
            if (ch == '[' || ch == '(')
            {
                int end = FindMatching(text, i, ch, ch == '[' ? ']' : ')'); if (end < 0) return text.Substring(i); return text.Substring(i, end - i + 1);
            }
            if (ch == '"')
            {
                int end = FindStringEnd(text, i + 1); if (end < 0) return text.Substring(i); return text.Substring(i, end - i + 1);
            }
            int j = i; while (j < text.Length && text[j] != ',' && text[j] != ']') j++; return text.Substring(i, j - i).Trim();
        }

        public static List<string> SplitTopLevel(string text)
        {
            List<string> r = new List<string>(); if (string.IsNullOrEmpty(text)) return r;
            int start = 0, square = 0, paren = 0; bool quote = false, esc = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote)
                {
                    if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') quote = false;
                    continue;
                }
                if (c == '"') { quote = true; continue; }
                if (c == '[') square++; else if (c == ']') square--; else if (c == '(') paren++; else if (c == ')') paren--;
                else if (c == ',' && square == 0 && paren == 0) { r.Add(text.Substring(start, i - start).Trim()); start = i + 1; }
            }
            if (start <= text.Length) r.Add(text.Substring(start).Trim()); return r;
        }

        private static int FindMatching(string text, int start, char open, char close)
        {
            int depth = 0; bool quote = false, esc = false;
            for (int i = start; i < text.Length; i++)
            {
                char c = text[i];
                if (quote) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') quote = false; continue; }
                if (c == '"') { quote = true; continue; }
                if (c == open) depth++; else if (c == close) { depth--; if (depth == 0) return i; }
            }
            return -1;
        }
        private static int FindStringEnd(string text, int start)
        {
            bool esc = false; for (int i = start; i < text.Length; i++) { char c = text[i]; if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') return i; } return -1;
        }
        private static string Unquote(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty; s = s.Trim(); if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"') s = s.Substring(1, s.Length - 2); return s.Replace("\\\"", "\"").Replace("\\\\", "\\");
        }
        private static string Escape(string s) { return (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\""); }
    }

    internal sealed class RexEffectUndoData
    {
        public int EffectIndex = -1;
        public float[,] MatrixBefore;
        public float[,] MatrixAfter;
        public List<RexEffectData> ListBefore;
        public List<RexEffectData> ListAfter;
        public int SelectedBefore = -1;
        public int SelectedAfter = -1;
        public bool IsListChange { get { return ListBefore != null && ListAfter != null; } }
    }
}
