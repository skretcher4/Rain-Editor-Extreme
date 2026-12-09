using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Rain_Editor_Xtreme
{

    internal sealed class TileMatrixCell
    {
        public string MaterialName = string.Empty;
        public bool IsHead;
        public string TileName = string.Empty;
        public int RootX = -1;
        public int RootY = -1;
        public int RootLayer = -1;
        public int Group = 0;
        public int Sub = 0;
        public string ChainRaw = string.Empty;

        public bool HasTile
        {
            get { return IsHead || RootX >= 0; }
        }

        public TileMatrixCell Clone()
        {
            TileMatrixCell c = new TileMatrixCell();
            c.MaterialName = MaterialName;
            c.IsHead = IsHead;
            c.TileName = TileName;
            c.RootX = RootX;
            c.RootY = RootY;
            c.RootLayer = RootLayer;
            c.Group = Group;
            c.Sub = Sub;
            c.ChainRaw = ChainRaw;
            return c;
        }

        public void ClearTile()
        {
            IsHead = false;
            TileName = string.Empty;
            RootX = -1;
            RootY = -1;
            RootLayer = -1;
            Group = 0;
            Sub = 0;
            ChainRaw = string.Empty;
        }
    }

    internal static class REXTileMatrix
    {
        public static TileMatrixCell[,,] CreateEmpty(int width, int height)
        {
            // Sparse by design: an empty/default editor tlMatrix cell has no state that
            // needs an object.  Keeping those slots null avoids allocating width*height*3
            // TileMatrixCell instances for an empty/new room and makes huge rooms much
            // cheaper to load.  Every editor mutation path already materializes a cell
            // on demand, and Serialize() writes null back as #tp: "default".
            return new TileMatrixCell[3, width, height];
        }

        public static string ReadDefaultMaterial(string line)
        {
            if (string.IsNullOrEmpty(line)) return "Concrete";
            int key = line.IndexOf("#defaultMaterial", StringComparison.OrdinalIgnoreCase);
            if (key < 0) return "Concrete";
            int quote = line.IndexOf('"', key);
            if (quote < 0) return "Concrete";
            int end = FindStringEnd(line, quote + 1);
            if (end < 0) return "Concrete";
            return UnescapeSimple(line.Substring(quote + 1, end - quote - 1));
        }

        public static TileMatrixCell[,,] Parse(string line, int width, int height, out string defaultMaterial)
        {
            TileMatrixCell[,,] cells = new TileMatrixCell[3, width, height];
            defaultMaterial = ReadDefaultMaterial(line);
            if (string.IsNullOrEmpty(line)) return cells;

            int expected = width * height * 3;
            int[] starts = new int[expected];
            int found = 0;
            int search = 0;

            // First pass is intentionally tiny: locate each serialized cell once. The old
            // parser then rescanned every cell to find its matching closing bracket. Since
            // tlMatrix cells never contain another [#tp cell, the next start is already a
            // safe parse boundary and avoids a second character-by-character scan.
            while (found < expected)
            {
                int pos = line.IndexOf("[#tp", search, StringComparison.OrdinalIgnoreCase);
                if (pos < 0) break;
                starts[found++] = pos;
                search = pos + 4;
            }
            if (found == 0) return cells;

            int workers = Math.Max(1, Math.Min(4, Environment.ProcessorCount));
            ParallelOptions options = new ParallelOptions();
            options.MaxDegreeOfParallelism = workers;
            Parallel.For(0, found, options, delegate(int index)
            {
                int blockStart = starts[index];
                int blockEnd = index + 1 < found ? starts[index + 1] - 1 : line.Length - 1;
                TileMatrixCell c = ParseCellFast(line, blockStart, blockEnd);
                if (c == null) return;
                int cellIndex = index / 3;
                int layer = index % 3;
                int x = cellIndex / height;
                int y = cellIndex % height;
                if (x >= 0 && x < width && y >= 0 && y < height) cells[layer, x, y] = c;
            });
            return cells;
        }

        private static int FindCellBlockEnd(string line, int start)
        {
            int depth = 0;
            bool inString = false;
            bool escaped = false;
            int i;
            for (i = start; i < line.Length; i++)
            {
                char ch = line[i];
                if (inString)
                {
                    if (escaped) escaped = false;
                    else if (ch == '\\') escaped = true;
                    else if (ch == '"') inString = false;
                    continue;
                }
                if (ch == '"') { inString = true; continue; }
                if (ch == '[') depth++;
                else if (ch == ']')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static TileMatrixCell ParseCellFast(string line, int start, int end)
        {
            int tpKey = line.IndexOf("#tp", start, end - start + 1, StringComparison.OrdinalIgnoreCase);
            if (tpKey < 0) return null;
            int tpQuote = line.IndexOf('"', tpKey);
            if (tpQuote < 0 || tpQuote > end) return null;
            int tpEnd = FindStringEnd(line, tpQuote + 1);
            if (tpEnd < 0 || tpEnd > end) return null;

            // Fast path for the overwhelmingly common case, with no Substring/object
            // allocation at all.
            if (TokenEquals(line, tpQuote + 1, tpEnd, "default")) return null;

            bool isMaterial = TokenEquals(line, tpQuote + 1, tpEnd, "material");
            bool isBody = TokenEquals(line, tpQuote + 1, tpEnd, "tileBody");
            bool isHead = TokenEquals(line, tpQuote + 1, tpEnd, "tileHead");
            if (!isMaterial && !isBody && !isHead) return null;

            // Only tileHead needs the exact closing bracket because optional chain data is
            // preserved byte-for-byte. Defaults/materials/bodies can use the next-cell
            // boundary and avoid the expensive bracket scan.
            if (isHead)
            {
                int exactEnd = FindCellBlockEnd(line, start);
                if (exactEnd >= start) end = exactEnd;
            }

            int dataKey = line.IndexOf("#Data", tpEnd, end - tpEnd + 1, StringComparison.OrdinalIgnoreCase);
            if (dataKey < 0) return null;
            TileMatrixCell c = new TileMatrixCell();

            if (isMaterial)
            {
                int q = line.IndexOf('"', dataKey);
                if (q >= 0 && q <= end)
                {
                    int qe = FindStringEnd(line, q + 1);
                    if (qe >= 0 && qe <= end)
                        c.MaterialName = UnescapeSimple(line.Substring(q + 1, qe - q - 1));
                }
            }
            else if (isBody)
            {
                int point = line.IndexOf("point", dataKey, end - dataKey + 1, StringComparison.OrdinalIgnoreCase);
                if (point >= 0)
                {
                    int pos = line.IndexOf('(', point);
                    if (pos >= 0 && pos <= end)
                    {
                        pos++;
                        int rx; int ry; int rl;
                        if (TryReadInt(line, ref pos, end, out rx) && ConsumeComma(line, ref pos, end) &&
                            TryReadInt(line, ref pos, end, out ry))
                        {
                            int close = line.IndexOf(')', pos);
                            if (close >= 0 && close <= end)
                            {
                                pos = close + 1;
                                if (ConsumeComma(line, ref pos, end) && TryReadInt(line, ref pos, end, out rl))
                                {
                                    c.RootX = rx - 1;
                                    c.RootY = ry - 1;
                                    c.RootLayer = rl - 1;
                                }
                            }
                        }
                    }
                }
            }
            else if (isHead)
            {
                int point = line.IndexOf("point", dataKey, end - dataKey + 1, StringComparison.OrdinalIgnoreCase);
                if (point >= 0)
                {
                    int pos = line.IndexOf('(', point);
                    if (pos >= 0 && pos <= end)
                    {
                        pos++;
                        int group; int sub;
                        if (TryReadInt(line, ref pos, end, out group) && ConsumeComma(line, ref pos, end) &&
                            TryReadInt(line, ref pos, end, out sub))
                        {
                            int close = line.IndexOf(')', pos);
                            if (close >= 0 && close <= end)
                            {
                                int q = line.IndexOf('"', close + 1);
                                if (q >= 0 && q <= end)
                                {
                                    int qe = FindStringEnd(line, q + 1);
                                    if (qe >= 0 && qe <= end)
                                    {
                                        c.IsHead = true;
                                        c.TileName = UnescapeSimple(line.Substring(q + 1, qe - q - 1));
                                        c.Group = group;
                                        c.Sub = sub;

                                        int tailStart = qe + 1;
                                        while (tailStart <= end && char.IsWhiteSpace(line[tailStart])) tailStart++;
                                        if (tailStart <= end && line[tailStart] == ',')
                                        {
                                            tailStart++;
                                            while (tailStart <= end && char.IsWhiteSpace(line[tailStart])) tailStart++;
                                            int tailEnd = end - 1;
                                            while (tailEnd >= tailStart && (line[tailEnd] == ']' || char.IsWhiteSpace(line[tailEnd]))) tailEnd--;
                                            if (tailEnd >= tailStart)
                                                c.ChainRaw = line.Substring(tailStart, tailEnd - tailStart + 1).Trim();
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            return c;
        }

        private static bool TokenEquals(string line, int start, int endExclusive, string expected)
        {
            int len = endExclusive - start;
            if (len != expected.Length) return false;
            for (int i = 0; i < len; i++)
            {
                char a = line[start + i];
                char b = expected[i];
                if (a == b) continue;
                if (char.ToUpperInvariant(a) != char.ToUpperInvariant(b)) return false;
            }
            return true;
        }

        private static int FindStringEnd(string line, int start)
        {
            bool escaped = false;
            int i;
            for (i = start; i < line.Length; i++)
            {
                char ch = line[i];
                if (escaped) { escaped = false; continue; }
                if (ch == '\\') { escaped = true; continue; }
                if (ch == '"') return i;
            }
            return -1;
        }

        private static string UnescapeSimple(string value)
        {
            if (string.IsNullOrEmpty(value) || value.IndexOf('\\') < 0) return value ?? string.Empty;
            System.Text.StringBuilder sb = new System.Text.StringBuilder(value.Length);
            bool escaped = false;
            int i;
            for (i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (escaped) { sb.Append(ch); escaped = false; }
                else if (ch == '\\') escaped = true;
                else sb.Append(ch);
            }
            if (escaped) sb.Append('\\');
            return sb.ToString();
        }

        private static bool TryReadInt(string line, ref int pos, int end, out int value)
        {
            value = 0;
            while (pos <= end && char.IsWhiteSpace(line[pos])) pos++;
            int sign = 1;
            if (pos <= end && line[pos] == '-') { sign = -1; pos++; }
            if (pos > end || line[pos] < '0' || line[pos] > '9') return false;
            int v = 0;
            while (pos <= end && line[pos] >= '0' && line[pos] <= '9')
            {
                v = v * 10 + (line[pos] - '0');
                pos++;
            }
            value = v * sign;
            return true;
        }

        private static bool ConsumeComma(string line, ref int pos, int end)
        {
            while (pos <= end && char.IsWhiteSpace(line[pos])) pos++;
            if (pos <= end && line[pos] == ',') { pos++; return true; }
            return false;
        }

        public static string Serialize(TileMatrixCell[,,] cells, int width, int height, int workLayer, string defaultMaterial, REXTileDatabaseLite db)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder(Math.Max(1024, width * height * 72));
            sb.Append("[#lastKeys: [], #Keys: [], #workLayer: ").Append(workLayer + 1).Append(", #lstMsPs: point(0, 0), #tlMatrix: [");
            int x; int y; int l;
            for (x = 0; x < width; x++)
            {
                if (x > 0) sb.Append(", ");
                sb.Append('[');
                for (y = 0; y < height; y++)
                {
                    if (y > 0) sb.Append(", ");
                    sb.Append('[');
                    for (l = 0; l < 3; l++)
                    {
                        if (l > 0) sb.Append(", ");
                        TileMatrixCell c = cells == null ? null : cells[l, x, y];
                        if (c == null) c = new TileMatrixCell();
                        if (c.IsHead)
                        {
                            int group = c.Group;
                            int sub = c.Sub;
                            REXTileDefinition def = db == null ? null : db.GetTile(c.TileName);
                            if (def != null)
                            {
                                group = def.CategoryIndex + 2 + db.MaterialCategoryCount;
                                sub = def.SubIndex;
                            }
                            sb.Append("[#tp: \"tileHead\", #Data: [point(").Append(group).Append(", ").Append(sub).Append("), \"").Append(Escape(c.TileName)).Append("\"");
                            if (!string.IsNullOrEmpty(c.ChainRaw)) sb.Append(", ").Append(c.ChainRaw);
                            sb.Append("]]" );
                        }
                        else if (c.RootX >= 0)
                        {
                            sb.Append("[#tp: \"tileBody\", #Data: [point(").Append(c.RootX + 1).Append(", ").Append(c.RootY + 1).Append("), ").Append(c.RootLayer + 1).Append("]]" );
                        }
                        else if (!string.IsNullOrEmpty(c.MaterialName))
                        {
                            sb.Append("[#tp: \"material\", #Data: \"").Append(Escape(c.MaterialName)).Append("\"]");
                        }
                        else
                        {
                            sb.Append("[#tp: \"default\", #Data: 0]");
                        }
                    }
                    sb.Append(']');
                }
                sb.Append(']');
            }
            sb.Append("], #defaultMaterial: \"").Append(Escape(string.IsNullOrEmpty(defaultMaterial) ? "Concrete" : defaultMaterial)).Append("\", #toolType: \"material\", #toolData: \"Big Metal\", #tmPos: point(1, 1), #tmSavPosL: [], #specialEdit: 0]");
            return sb.ToString();
        }

        private static string Escape(string s)
        {
            return (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static int SafeInt(string s, int fallback)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }

    internal sealed class REXTileCategoryLite
    {
        public string Name;
        public int Index;
        public Color Color;
        public readonly List<REXTileDefinition> Tiles = new List<REXTileDefinition>();
    }

    internal sealed class REXTileDefinition
    {
        public string Name;
        public string Type;
        public REXTileCategoryLite Category;
        public int CategoryIndex;
        public int SubIndex;
        public int Width;
        public int Height;
        public int CenterX;
        public int CenterY;
        public int BfTiles;
        public int VariationCount;
        public int[,] Requirements;
        public int[,] Requirements2;
        public bool HasSecondLayer;
        // Rained TileRenderer metadata. Tile Graphics ON renders the real 20px
        // graphic sublayers; OFF uses the 16px-per-cell editor preview below.
        public int LayerCount;
        public int[] LayerDepths;
        public int LayerDepth;
        public int ImageRowCount;
        public int ImageYOffset;
        public string[] Tags;

        public bool HasTag(string tag)
        {
            if (Tags == null) return false;
            int i;
            for (i = 0; i < Tags.Length; i++)
                if (string.Equals(Tags[i], tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    internal sealed class REXTileDatabaseLite
    {
        public readonly List<REXTileCategoryLite> Categories = new List<REXTileCategoryLite>();
        private readonly Dictionary<string, REXTileDefinition> byName = new Dictionary<string, REXTileDefinition>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Image> previewCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> missingPreview = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> pendingPreview = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Image> renderGraphicCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> renderGraphicLastAccess = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        // Dedicated Props > Tiles preview cache. This is deliberately separate from both the
        // actual Tiles edit-mode 16px mask and the Tile Graphics render cache: Rained routes
        // tiles-as-props through PropPreview/PropShader, not TilePreview/TileShader.
        private readonly Dictionary<string, Image> tileAsPropPreviewCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> tileAsPropPreviewLastAccess = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> missingTileAsPropPreview = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> pendingTileAsPropPreview = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> missingRenderGraphic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> pendingRenderGraphic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> renderSourceAvailability = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        // Rained's tile catalog tooltip uses one reusable framebuffer. Mirror that behavior on the
        // CPU side instead of caching a rendered tooltip for every tile the user ever hovers.
        private Image hoverPreviewCache;
        private string hoverPreviewKey = string.Empty;
        private string pendingHoverPreviewKey = string.Empty;
        private readonly object previewLock = new object();
        private readonly SemaphoreSlim previewWorkers = new SemaphoreSlim(2, 2);
        private bool thumbnailCacheEnabled;
        private long thumbnailCacheBudgetBytes = 4L * 1024L * 1024L;
        private long heavyGraphicLastCleanupTick;
        private const long HeavyGraphicIdleMs = 15000;
        private const long HeavyGraphicBudgetBytes = 8L * 1024L * 1024L;

        public string DataRoot = string.Empty;
        public string InitPath = string.Empty;
        public int MaterialCategoryCount = 3;
        public int MaxTileWidth = 1;
        public int MaxTileHeight = 1;
        public string LastError = string.Empty;

        public int TileCount
        {
            get { return byName.Count; }
        }

        public bool HasGraphicsRoot
        {
            get { return !string.IsNullOrEmpty(DataRoot) && Directory.Exists(Path.Combine(DataRoot, "Graphics")); }
        }

        public static REXTileDatabaseLite LoadAuto(string editorRoot)
        {
            REXTileDatabaseLite db = new REXTileDatabaseLite();
            // Heavy authoring assets belong to Editor\Data, not LOCALAPPDATA. This also makes
            // Tiles, Props, Effects and the Exporter share one Drizzle.Data checkout.
            string shared = Path.Combine(editorRoot ?? string.Empty, "Data", "Shared Source", "Drizzle.Data");
            string bundled = Path.Combine(editorRoot ?? string.Empty, "Assets", "EditorData");
            string sharedInit = Path.Combine(shared, "Graphics", "Init.txt");
            string bundledInit = Path.Combine(bundled, "Graphics", "Init.txt");

            // Prefer the exporter's full Drizzle.Data cache when it exists because it
            // already contains every local PNG. The editor package also carries the
            // canonical community Graphics/Init.txt, so the tile catalog NEVER depends
            // on the user manually choosing a folder.
            if (File.Exists(sharedInit))
                db.LoadFrom(shared, sharedInit);
            else if (File.Exists(bundledInit))
                db.LoadFrom(bundled, bundledInit);
            else
                db.LastError = "Bundled Graphics/Init.txt is missing from Editor/Assets/EditorData.";
            return db;
        }

        public bool LoadDataRoot(string root)
        {
            if (string.IsNullOrEmpty(root)) return false;
            string init = Path.Combine(root, "Graphics", "Init.txt");
            if (!File.Exists(init)) return false;
            LoadFrom(root, init);
            return true;
        }

        private void LoadFrom(string dataRoot, string initPath)
        {
            Categories.Clear();
            byName.Clear();
            MaxTileWidth = 1;
            MaxTileHeight = 1;
            ClearPreviewCache();
            DataRoot = dataRoot ?? string.Empty;
            InitPath = initPath ?? string.Empty;
            LastError = string.Empty;
            MaterialCategoryCount = CountMaterialCategories(DataRoot);

            try
            {
                ProcessInitFile(initPath);

                // editor also reads Drought Needed Init.txt from its cast data. If the
                // local Drizzle.Data cache exposes it anywhere, include it too.
                if (!string.IsNullOrEmpty(DataRoot) && Directory.Exists(DataRoot))
                {
                    string[] drought = new string[0];
                    try { drought = Directory.GetFiles(DataRoot, "Drought Needed Init.txt", SearchOption.AllDirectories); }
                    catch { }
                    if (drought.Length > 0 && !PathsEqual(drought[0], initPath))
                        ProcessInitFile(drought[0]);
                }

                // Remove empty categories and recache category/sub indices exactly the
                // way editor does after loading the database.
                int i;
                for (i = Categories.Count - 1; i >= 0; i--)
                    if (Categories[i].Tiles.Count == 0) Categories.RemoveAt(i);
                for (i = 0; i < Categories.Count; i++)
                {
                    Categories[i].Index = i;
                    int j;
                    for (j = 0; j < Categories[i].Tiles.Count; j++)
                    {
                        Categories[i].Tiles[j].CategoryIndex = i;
                        Categories[i].Tiles[j].SubIndex = j + 1;
                    }
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        private void ProcessInitFile(string path)
        {
            REXTileCategoryLite current = null;
            string[] lines = File.ReadAllLines(path);
            int i;
            for (i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (line[0] == '-')
                {
                    string name;
                    Color color;
                    if (TryParseCategory(line, out name, out color))
                    {
                        current = new REXTileCategoryLite();
                        current.Name = name;
                        current.Color = color;
                        current.Index = Categories.Count;
                        Categories.Add(current);
                    }
                    continue;
                }
                if (current == null) continue;

                REXTileDefinition tile;
                if (TryParseTile(line, current, out tile))
                {
                    // Like editor/stringToTile.TryAdd: first name wins.
                    if (!byName.ContainsKey(tile.Name))
                    {
                        current.Tiles.Add(tile);
                        byName.Add(tile.Name, tile);
                    }
                }
            }
        }

        private static bool TryParseCategory(string line, out string name, out Color color)
        {
            name = string.Empty;
            color = Color.FromArgb(120, 120, 120);
            Match m = Regex.Match(line, "^-\\s*\\[\\s*\"([^\"]+)\"\\s*,\\s*color\\s*\\(\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*\\)", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            name = m.Groups[1].Value;
            int r = SafeInt(m.Groups[2].Value, 120);
            int g = SafeInt(m.Groups[3].Value, 120);
            int b = SafeInt(m.Groups[4].Value, 120);
            color = Color.FromArgb(ClampByte(r), ClampByte(g), ClampByte(b));
            return true;
        }

        private static bool TryParseTile(string line, REXTileCategoryLite category, out REXTileDefinition tile)
        {
            tile = null;
            string name = GetQuotedProperty(line, "nm");
            string type = GetQuotedProperty(line, "tp");
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(type)) return false;

            Match size = Regex.Match(line, "#sz\\s*:\\s*point\\(\\s*(-?\\d+)\\s*,\\s*(-?\\d+)\\s*\\)", RegexOptions.IgnoreCase);
            if (!size.Success) return false;
            int width = Math.Max(1, SafeInt(size.Groups[1].Value, 1));
            int height = Math.Max(1, SafeInt(size.Groups[2].Value, 1));

            List<int> specs = GetIntListProperty(line, "specs");
            List<int> specs2 = GetIntListProperty(line, "specs2");
            List<int> repeatL = GetIntListProperty(line, "repeatL");
            int bfTiles = GetIntProperty(line, "bfTiles", 0);
            int rnd = GetIntProperty(line, "rnd", 1);
            string[] tags = GetStringListProperty(line, "tags");

            if (specs == null || specs.Count < width * height) return false;
            if (specs2 != null && specs2.Count < width * height) specs2 = null;

            tile = new REXTileDefinition();
            tile.Name = name;
            tile.Type = type;
            tile.Category = category;
            tile.CategoryIndex = category.Index;
            tile.SubIndex = category.Tiles.Count + 1;
            tile.Width = width;
            tile.Height = height;
            tile.CenterX = (int)Math.Ceiling(width / 2.0) - 1;
            tile.CenterY = (int)Math.Ceiling(height / 2.0) - 1;
            tile.BfTiles = bfTiles;
            tile.VariationCount = Math.Max(1, rnd);
            tile.Tags = tags;
            tile.Requirements = new int[width, height];
            tile.Requirements2 = new int[width, height];
            tile.HasSecondLayer = specs2 != null;
            tile.LayerDepth = specs2 != null ? 20 : 10;
            tile.LayerCount = 1;
            tile.LayerDepths = new int[] { 0 };

            int x;
            int y;
            int k = 0;
            for (x = 0; x < width; x++)
            {
                for (y = 0; y < height; y++)
                {
                    tile.Requirements[x, y] = specs[k];
                    tile.Requirements2[x, y] = specs2 == null ? -1 : specs2[k];
                    k++;
                }
            }

            tile.ImageRowCount = height + bfTiles * 2;
            tile.ImageYOffset = 1;
            string lower = type.ToLowerInvariant();
            if (lower == "voxelstruct" || lower == "voxelstructrandomdisplacehorizontal" || lower == "voxelstructrandomdisplacevertical" || lower == "voxelstructseamlesshorizontal" || lower == "voxelstructseamlessvertical")
            {
                int layers = repeatL == null || repeatL.Count == 0 ? 1 : repeatL.Count;
                tile.LayerCount = layers;
                tile.LayerDepths = new int[layers];
                int accumulatedDepth = 0;
                for (int layerIndex = 0; layerIndex < layers; layerIndex++)
                {
                    tile.LayerDepths[layerIndex] = accumulatedDepth;
                    if (repeatL != null && layerIndex < repeatL.Count) accumulatedDepth += repeatL[layerIndex];
                }
                tile.ImageRowCount *= layers;
            }
            else if (lower == "box")
            {
                tile.LayerCount = 1;
                tile.LayerDepths = new int[] { 0 };
                tile.ImageRowCount = height * width + height + bfTiles * 2;
                tile.ImageYOffset = 0;
            }
            return true;
        }

        public REXTileDefinition GetTile(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            REXTileDefinition t;
            return byName.TryGetValue(name, out t) ? t : null;
        }

        public IEnumerable<REXTileDefinition> Search(string search, int categoryIndex)
        {
            string q = (search ?? string.Empty).Trim();
            int c;
            for (c = 0; c < Categories.Count; c++)
            {
                if (categoryIndex >= 0 && c != categoryIndex) continue;
                int i;
                for (i = 0; i < Categories[c].Tiles.Count; i++)
                {
                    REXTileDefinition t = Categories[c].Tiles[i];
                    if (q.Length == 0 || t.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        yield return t;
                }
            }
        }

        public void ConfigureThumbnailCache(bool enabled, int sizeMb)
        {
            lock (previewLock)
            {
                thumbnailCacheEnabled = enabled;
                long mb = Math.Max(16, Math.Min(8192, sizeMb));
                // Disabled means on-demand only: retain a tiny working set so the canvas does not
                // decode the same hovered tile every frame. Enabled uses the user-selected budget.
                thumbnailCacheBudgetBytes = (enabled ? mb : 4L) * 1024L * 1024L;
                TrimPreviewCacheLocked(null);
            }
        }

        private static long PreviewBytes(Image image)
        {
            return image == null ? 0L : Math.Max(1L, (long)image.Width * (long)image.Height * 4L);
        }

        // Rained keeps full tile/prop textures only as a short-lived working set and disposes
        // textures that have not been touched for 30 seconds. Do the same for REX's much heavier
        // CPU Image equivalents; the tiny 16px preview masks keep their separate user cache budget.
        private void CleanupHeavyGraphicCachesLocked(long now, string keepKey)
        {
            if (heavyGraphicLastCleanupTick != 0 && now - heavyGraphicLastCleanupTick < 1000) return;
            heavyGraphicLastCleanupTick = now;

            foreach (string key in new List<string>(renderGraphicCache.Keys))
            {
                if (!string.IsNullOrEmpty(keepKey) && string.Equals(key, keepKey, StringComparison.OrdinalIgnoreCase)) continue;
                long last;
                if (!renderGraphicLastAccess.TryGetValue(key, out last) || now - last < HeavyGraphicIdleMs) continue;
                Image image;
                if (renderGraphicCache.TryGetValue(key, out image))
                {
                    try { image.Dispose(); } catch { }
                }
                renderGraphicCache.Remove(key);
                renderGraphicLastAccess.Remove(key);
            }
            foreach (string key in new List<string>(tileAsPropPreviewCache.Keys))
            {
                if (!string.IsNullOrEmpty(keepKey) && string.Equals(key, keepKey, StringComparison.OrdinalIgnoreCase)) continue;
                long last;
                if (!tileAsPropPreviewLastAccess.TryGetValue(key, out last) || now - last < HeavyGraphicIdleMs) continue;
                Image image;
                if (tileAsPropPreviewCache.TryGetValue(key, out image))
                {
                    try { image.Dispose(); } catch { }
                }
                tileAsPropPreviewCache.Remove(key);
                tileAsPropPreviewLastAccess.Remove(key);
            }

            // Idle expiry alone still allows a fast catalog sweep to hold hundreds of full-size PNG
            // composites at once. Keep the combined heavy working set bounded as well.
            long total = 0;
            foreach (Image image in renderGraphicCache.Values) total += PreviewBytes(image);
            foreach (Image image in tileAsPropPreviewCache.Values) total += PreviewBytes(image);
            if (total <= HeavyGraphicBudgetBytes) return;

            List<KeyValuePair<string, long>> candidates = new List<KeyValuePair<string, long>>();
            foreach (KeyValuePair<string, long> kv in renderGraphicLastAccess)
                if (string.IsNullOrEmpty(keepKey) || !string.Equals(kv.Key, keepKey, StringComparison.OrdinalIgnoreCase))
                    candidates.Add(new KeyValuePair<string, long>("R|" + kv.Key, kv.Value));
            foreach (KeyValuePair<string, long> kv in tileAsPropPreviewLastAccess)
                if (string.IsNullOrEmpty(keepKey) || !string.Equals(kv.Key, keepKey, StringComparison.OrdinalIgnoreCase))
                    candidates.Add(new KeyValuePair<string, long>("P|" + kv.Key, kv.Value));
            candidates.Sort(delegate(KeyValuePair<string, long> a, KeyValuePair<string, long> b) { return a.Value.CompareTo(b.Value); });

            for (int i = 0; i < candidates.Count && total > HeavyGraphicBudgetBytes; i++)
            {
                string tagged = candidates[i].Key;
                if (tagged.Length < 3) continue;
                string key = tagged.Substring(2);
                Image image = null;
                if (tagged[0] == 'R')
                {
                    if (!renderGraphicCache.TryGetValue(key, out image)) continue;
                    renderGraphicCache.Remove(key);
                    renderGraphicLastAccess.Remove(key);
                }
                else
                {
                    if (!tileAsPropPreviewCache.TryGetValue(key, out image)) continue;
                    tileAsPropPreviewCache.Remove(key);
                    tileAsPropPreviewLastAccess.Remove(key);
                }
                total -= PreviewBytes(image);
                try { image.Dispose(); } catch { }
            }
        }

        private void TrimPreviewCacheLocked(string keepKey)
        {
            long total = 0;
            foreach (Image image in previewCache.Values) total += PreviewBytes(image);
            if (total <= thumbnailCacheBudgetBytes) return;
            foreach (string key in new List<string>(previewCache.Keys))
            {
                if (total <= thumbnailCacheBudgetBytes) break;
                if (!string.IsNullOrEmpty(keepKey) && string.Equals(key, keepKey, StringComparison.OrdinalIgnoreCase)) continue;
                Image image;
                if (!previewCache.TryGetValue(key, out image)) continue;
                total -= PreviewBytes(image);
                previewCache.Remove(key);
                try { image.Dispose(); } catch { }
            }
        }

        public Image GetCachedPreview(REXTileDefinition tile)
        {
            if (tile == null) return null;
            lock (previewLock)
            {
                Image cached;
                return previewCache.TryGetValue(tile.Name, out cached) ? cached : null;
            }
        }

        // Canvas rendering must never synchronously decode PNGs. Large decorated rooms can
        // contain dozens of unique tile graphics; doing Bitmap IO + pixel conversion while
        // painting a frame is exactly what caused multi-second stalls and FPS collapse.
        public void RequestPreviewAsync(REXTileDefinition tile, Action completed)
        {
            if (tile == null) return;
            lock (previewLock)
            {
                if (previewCache.ContainsKey(tile.Name) || missingPreview.Contains(tile.Name) || pendingPreview.Contains(tile.Name)) return;
                pendingPreview.Add(tile.Name);
            }
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                previewWorkers.Wait();
                try { LoadPreviewCore(tile); }
                finally
                {
                    previewWorkers.Release();
                    lock (previewLock) pendingPreview.Remove(tile.Name);
                }
                if (completed != null)
                {
                    try { completed(); } catch { }
                }
            });
        }

        public Image GetPreview(REXTileDefinition tile)
        {
            if (tile == null) return null;
            Image cached = GetCachedPreview(tile);
            if (cached != null) return cached;
            return LoadPreviewCore(tile);
        }

        private Image LoadPreviewCore(REXTileDefinition tile)
        {
            if (tile == null) return null;
            lock (previewLock)
            {
                Image cached;
                if (previewCache.TryGetValue(tile.Name, out cached)) return cached;
                if (missingPreview.Contains(tile.Name)) return null;
            }
            if (string.IsNullOrEmpty(DataRoot))
            {
                lock (previewLock) missingPreview.Add(tile.Name);
                return null;
            }

            string path = FindGraphicsFile(tile.Name + ".png");
            if (string.IsNullOrEmpty(path))
            {
                lock (previewLock) missingPreview.Add(tile.Name);
                return null;
            }

            try
            {
                // IMPORTANT: keep the exact, proven preview extraction path used before
                // the streaming optimization. The expensive pixel work is safe here because
                // LoadPreviewCore is normally executed by RequestPreviewAsync on a worker.
                // Do not persist processed masks to disk: a bad/stale generated mask must
                // never become the authoritative texture on later launches.
                using (Bitmap raw = new Bitmap(path))
                using (Bitmap cropped = CropWhiteBorder(raw))
                {
                    // Rained's AssetGraphicsProvider calls CropImage first (Director-compatible
                    // white-border crop), then indexes the 16x16-per-cell preview at this offset.
                    int y = tile.ImageRowCount * 20 + tile.ImageYOffset;
                    int wantedW = Math.Max(1, tile.Width * 16);
                    int wantedH = Math.Max(1, tile.Height * 16);
                    Bitmap result = new Bitmap(wantedW, wantedH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(result))
                    {
                        g.Clear(Color.Transparent);
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        if (y < cropped.Height)
                        {
                            int srcW = Math.Min(wantedW, cropped.Width);
                            int srcH = Math.Min(wantedH, cropped.Height - y);
                            if (srcW > 0 && srcH > 0)
                                g.DrawImage(cropped, new Rectangle(0, 0, srcW, srcH), new Rectangle(0, y, srcW, srcH), GraphicsUnit.Pixel);
                        }
                    }

                    // Same mask conversion as the pre-streaming implementation:
                    // source white -> transparent, every non-white pixel -> opaque white.
                    int opaqueCount = 0;
                    int px;
                    int py;
                    for (px = 0; px < result.Width; px++)
                    {
                        for (py = 0; py < result.Height; py++)
                        {
                            Color c = result.GetPixel(px, py);
                            if (c.A == 0 || (c.R == 255 && c.G == 255 && c.B == 255))
                                result.SetPixel(px, py, Color.Transparent);
                            else
                            {
                                result.SetPixel(px, py, Color.White);
                                opaqueCount++;
                            }
                        }
                    }

                    // Never poison the cache with an invalid/empty generated texture.
                    // The canvas can keep its normal fallback and another launch can retry.
                    if (opaqueCount == 0)
                    {
                        result.Dispose();
                        lock (previewLock) missingPreview.Add(tile.Name);
                        return null;
                    }

                    lock (previewLock)
                    {
                        Image existing;
                        if (previewCache.TryGetValue(tile.Name, out existing))
                        {
                            result.Dispose();
                            return existing;
                        }
                        previewCache[tile.Name] = result;
                        TrimPreviewCacheLocked(tile.Name);
                    }
                    return result;
                }
            }
            catch
            {
                lock (previewLock) missingPreview.Add(tile.Name);
                return null;
            }
        }

        private static string RenderGraphicKey(REXTileDefinition tile, int variation)
        {
            if (tile == null) return string.Empty;
            int vars = Math.Max(1, tile.VariationCount);
            variation = Math.Max(0, Math.Min(vars - 1, variation));
            return tile.Name + "#v" + variation.ToString(CultureInfo.InvariantCulture);
        }

        public bool HasRenderGraphicSource(REXTileDefinition tile)
        {
            if (tile == null) return false;
            lock (previewLock)
            {
                bool known;
                if (renderSourceAvailability.TryGetValue(tile.Name, out known)) return known;
            }
            bool available = !string.IsNullOrEmpty(FindGraphicsFile(tile.Name + ".png"));
            lock (previewLock) renderSourceAvailability[tile.Name] = available;
            return available;
        }

        public Image GetCachedRenderGraphic(REXTileDefinition tile) { return GetCachedRenderGraphic(tile, 0); }
        public Image GetRenderGraphic(REXTileDefinition tile, int variation)
        {
            if (tile == null) return null;
            Image cached = GetCachedRenderGraphic(tile, variation);
            return cached ?? LoadRenderGraphicCore(tile, variation);
        }
        public Image GetCachedRenderGraphic(REXTileDefinition tile, int variation)
        {
            if (tile == null) return null;
            string key = RenderGraphicKey(tile, variation);
            lock (previewLock)
            {
                long now = Environment.TickCount64;
                CleanupHeavyGraphicCachesLocked(now, key);
                Image cached;
                if (!renderGraphicCache.TryGetValue(key, out cached)) return null;
                renderGraphicLastAccess[key] = now;
                return cached;
            }
        }

        public Image GetCachedTileAsPropPreview(REXTileDefinition tile) { return GetCachedTileAsPropPreview(tile, 0); }
        public Image GetCachedTileAsPropPreview(REXTileDefinition tile, int variation)
        {
            if (tile == null) return null;
            string key = RenderGraphicKey(tile, variation);
            lock (previewLock)
            {
                long now = Environment.TickCount64;
                CleanupHeavyGraphicCachesLocked(now, key);
                Image cached;
                if (!tileAsPropPreviewCache.TryGetValue(key, out cached)) return null;
                tileAsPropPreviewLastAccess[key] = now;
                return cached;
            }
        }

        public Image GetTileAsPropPreview(REXTileDefinition tile, int variation)
        {
            if (tile == null) return null;
            Image cached = GetCachedTileAsPropPreview(tile, variation);
            return cached ?? LoadTileAsPropPreviewCore(tile, variation);
        }

        public void RequestTileAsPropPreviewAsync(REXTileDefinition tile, int variation, Action completed)
        {
            if (tile == null) return;
            string key = RenderGraphicKey(tile, variation);
            lock (previewLock)
            {
                if (tileAsPropPreviewCache.ContainsKey(key) || missingTileAsPropPreview.Contains(key) || pendingTileAsPropPreview.Contains(key)) return;
                pendingTileAsPropPreview.Add(key);
            }
            int requestedVariation = Math.Max(0, Math.Min(Math.Max(1, tile.VariationCount) - 1, variation));
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                previewWorkers.Wait();
                try { LoadTileAsPropPreviewCore(tile, requestedVariation); }
                finally
                {
                    previewWorkers.Release();
                    lock (previewLock) pendingTileAsPropPreview.Remove(key);
                }
                if (completed != null)
                {
                    try { completed(); } catch { }
                }
            });
        }

        private Image LoadTileAsPropPreviewCore(REXTileDefinition tile, int variation)
        {
            if (tile == null) return null;
            string key = RenderGraphicKey(tile, variation);
            lock (previewLock)
            {
                Image cached;
                if (tileAsPropPreviewCache.TryGetValue(key, out cached))
                {
                    tileAsPropPreviewLastAccess[key] = Environment.TickCount64;
                    return cached;
                }
                if (missingTileAsPropPreview.Contains(key)) return null;
            }

            string path = FindGraphicsFile(tile.Name + ".png");
            if (string.IsNullOrEmpty(path))
            {
                lock (previewLock) missingTileAsPropPreview.Add(key);
                return null;
            }

            try
            {
                using (Bitmap rawSource = new Bitmap(path))
                using (Bitmap raw32 = To32BppSourceCopy(rawSource))
                using (Bitmap cropped = CropTileAsPropDirectorBorder(raw32))
                {
                    // Tiles used as Props must follow Rained/Director source addressing, not the normal
                    // Tile Editor preview path. Preserve the PNG pixels before cropping: DrawImageUnscaled
                    // alpha-composited transparent-white border pixels into transparent black, which made
                    // the crop think the invisible border was real content and shifted the atlas inside
                    // an otherwise-correct prop quad. The dedicated crop also ignores fully transparent
                    // pixels, so invisible PNG padding can never move a Tile-as-Prop again.
                    Bitmap result = BuildRainedTileAsPropPreview(cropped, tile, variation);
                    if (result == null)
                    {
                        lock (previewLock) missingTileAsPropPreview.Add(key);
                        return null;
                    }
                    lock (previewLock)
                    {
                        Image existing;
                        if (tileAsPropPreviewCache.TryGetValue(key, out existing))
                        {
                            result.Dispose();
                            return existing;
                        }
                        tileAsPropPreviewCache[key] = result;
                        tileAsPropPreviewLastAccess[key] = Environment.TickCount64;
                    }
                    return result;
                }
            }
            catch
            {
                lock (previewLock) missingTileAsPropPreview.Add(key);
                return null;
            }
        }

        // CPU equivalent of Rained PropPreview + prop_fade shader for Prop Editor > Tiles.
        // The raw tile RGB is preserved; white is transparent; deeper prop layers fade toward
        // white by layerIndex/16. This is intentionally NOT the category-coloured Tile shader.
        private static Bitmap BuildRainedTileAsPropPreview(Bitmap raw, REXTileDefinition tile, int variation)
        {
            if (raw == null || tile == null) return null;
            int bf = Math.Max(0, tile.BfTiles);
            int outW = Math.Max(1, (tile.Width + bf * 2) * 20);
            int outH = Math.Max(1, (tile.Height + bf * 2) * 20);
            int vars = Math.Max(1, tile.VariationCount);
            variation = Math.Max(0, Math.Min(vars - 1, variation));
            int srcXBase = outW * variation;
            int layerCount = Math.Max(1, tile.LayerCount);

            Rectangle rawRect = new Rectangle(0, 0, raw.Width, raw.Height);
            System.Drawing.Imaging.BitmapData rawData = raw.LockBits(rawRect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int[] src = new int[raw.Width * raw.Height];
            try { Marshal.Copy(rawData.Scan0, src, 0, src.Length); }
            finally { raw.UnlockBits(rawData); }
            int[] dst = new int[outW * outH];

            for (int layer = layerCount - 1; layer >= 0; layer--)
            {
                int srcYBase = outH * layer + 1; // PropInit.GetPreviewRectangle() oy=1 for Standard/VariedStandard.
                float whiteFade = Math.Max(0f, Math.Min(1f, layer / 16f));
                for (int py = 0; py < outH; py++)
                {
                    int sy = srcYBase + py;
                    if (sy < 0 || sy >= raw.Height) continue;
                    int srcRow = sy * raw.Width;
                    int dstRow = py * outW;
                    for (int px = 0; px < outW; px++)
                    {
                        int sx = srcXBase + px;
                        if (sx < 0 || sx >= raw.Width) continue;
                        int argb = src[srcRow + sx];
                        int sa = (int)((uint)argb >> 24);
                        if (sa == 0) continue;
                        int sr0 = (argb >> 16) & 255, sg0 = (argb >> 8) & 255, sb0 = argb & 255;
                        // prop_fade: length(texel.rgb - vec3(1)) < .05 => transparent.
                        if (ColorDistanceSq(sr0, sg0, sb0, 255, 255, 255) < 163) continue;
                        int sr = ClampByte((int)Math.Round(sr0 + (255 - sr0) * whiteFade));
                        int sg = ClampByte((int)Math.Round(sg0 + (255 - sg0) * whiteFade));
                        int sb = ClampByte((int)Math.Round(sb0 + (255 - sb0) * whiteFade));
                        // prop_fade outputs vertex alpha (255 here) for every non-transparent source pixel.
                        dst[dstRow + px] = CompositeArgb(dst[dstRow + px], 255, sr, sg, sb);
                    }
                }
            }

            bool any = false;
            for (int i = 0; i < dst.Length; i++) if (((uint)dst[i] >> 24) != 0) { any = true; break; }
            if (!any) return null;
            Bitmap output = new Bitmap(outW, outH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            Rectangle outRect = new Rectangle(0, 0, outW, outH);
            System.Drawing.Imaging.BitmapData outData = output.LockBits(outRect, System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try { Marshal.Copy(dst, 0, outData.Scan0, dst.Length); }
            finally { output.UnlockBits(outData); }
            return output;
        }

        public Image GetCachedHoverPreview(REXTileDefinition tile)
        {
            if (tile == null) return null;
            string key = RenderGraphicKey(tile, 0);
            lock (previewLock)
            {
                return string.Equals(hoverPreviewKey, key, StringComparison.OrdinalIgnoreCase) ? hoverPreviewCache : null;
            }
        }

        public Image GetHoverPreview(REXTileDefinition tile)
        {
            if (tile == null) return null;
            string key = RenderGraphicKey(tile, 0);
            lock (previewLock)
            {
                if (string.Equals(hoverPreviewKey, key, StringComparison.OrdinalIgnoreCase) && hoverPreviewCache != null)
                    return hoverPreviewCache;
                if (missingRenderGraphic.Contains(key)) return null;
            }

            // Rained renders the hover card immediately into one reusable framebuffer. Do the same
            // conceptually here instead of showing the old 16px thumbnail while a worker catches up.
            Image built = BuildHoverPreviewCore(tile);
            lock (previewLock)
            {
                if (string.Equals(hoverPreviewKey, key, StringComparison.OrdinalIgnoreCase) && hoverPreviewCache != null)
                {
                    try { built?.Dispose(); } catch { }
                    return hoverPreviewCache;
                }
                try { hoverPreviewCache?.Dispose(); } catch { }
                hoverPreviewCache = built;
                hoverPreviewKey = built == null ? string.Empty : key;
                pendingHoverPreviewKey = string.Empty;
                return hoverPreviewCache;
            }
        }

        public void RequestHoverPreviewAsync(REXTileDefinition tile, Action completed)
        {
            if (tile == null) return;
            string key = RenderGraphicKey(tile, 0);
            lock (previewLock)
            {
                if (string.Equals(hoverPreviewKey, key, StringComparison.OrdinalIgnoreCase) && hoverPreviewCache != null) return;
                if (missingRenderGraphic.Contains(key)) return;
                if (string.Equals(pendingHoverPreviewKey, key, StringComparison.OrdinalIgnoreCase)) return;
                pendingHoverPreviewKey = key;
            }
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                Image result = null;
                previewWorkers.Wait();
                try { result = BuildHoverPreviewCore(tile); }
                finally { previewWorkers.Release(); }

                lock (previewLock)
                {
                    // Only the most recently requested hover owns the single reusable preview slot.
                    if (string.Equals(pendingHoverPreviewKey, key, StringComparison.OrdinalIgnoreCase))
                    {
                        try { hoverPreviewCache?.Dispose(); } catch { }
                        hoverPreviewCache = result;
                        hoverPreviewKey = result == null ? string.Empty : key;
                        pendingHoverPreviewKey = string.Empty;
                        result = null;
                    }
                }
                try { result?.Dispose(); } catch { }
                if (completed != null)
                {
                    try { completed(); } catch { }
                }
            });
        }

        private Image BuildHoverPreviewCore(REXTileDefinition tile)
        {
            string path = FindGraphicsFile(tile.Name + ".png");
            if (string.IsNullOrEmpty(path))
            {
                lock (previewLock) missingRenderGraphic.Add(RenderGraphicKey(tile, 0));
                return null;
            }
            try
            {
                using (Bitmap rawSource = new Bitmap(path))
                using (Bitmap raw32 = To32BppSourceCopy(rawSource))
                using (Bitmap graphic = BuildRainedTileGraphic(raw32, tile, 0, true))
                {
                    if (graphic == null) return null;
                    return ComposeRainedHoverPreview(graphic, tile);
                }
            }
            catch { return null; }
        }

        private static Bitmap ComposeRainedHoverPreview(Bitmap graphic, REXTileDefinition tile)
        {
            int bf = Math.Max(0, tile.BfTiles);
            int graphicW = Math.Max(1, (tile.Width + bf * 2) * 20);
            int graphicH = Math.Max(1, (tile.Height + bf * 2) * 20);
            Bitmap output = new Bitmap(graphicW + 2, graphicH * 2 + 5, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(output))
            {
                g.Clear(Color.Transparent);
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g.DrawImageUnscaled(graphic, 1, 1);

                using (Pen inner = new Pen(Color.FromArgb(200, 255, 255, 255), 1f))
                using (Pen outer = new Pen(Color.FromArgb(150, 255, 255, 255), 1f))
                {
                    g.DrawRectangle(inner, 1 + bf * 20, 1 + bf * 20, Math.Max(1, tile.Width * 20), Math.Max(1, tile.Height * 20));
                    g.DrawRectangle(outer, 1, 1, Math.Max(1, graphicW), Math.Max(1, graphicH));
                }

                int specOriginX = 1 + bf * 20;
                int specOriginY = 1 + graphicH + 3 + bf * 20;
                // Rained defaults: tileSpec1=#99FF5B, tileSpec2=#61A338.
                if (tile.HasSecondLayer && tile.Requirements2 != null)
                    DrawTooltipSpecs(g, tile.Requirements2, tile.Width, tile.Height, specOriginX + 2, specOriginY + 2, Color.FromArgb(255, 0x61, 0xA3, 0x38));
                if (tile.Requirements != null)
                    DrawTooltipSpecs(g, tile.Requirements, tile.Width, tile.Height, specOriginX, specOriginY, Color.FromArgb(255, 0x99, 0xFF, 0x5B));
            }
            return output;
        }

        private static void DrawTooltipSpecs(Graphics g, int[,] specs, int width, int height, int ox, int oy, Color color)
        {
            using (Pen pen = new Pen(color, 1f))
            using (Pen shortcutPen = new Pen(Color.Red, 1f))
            {
                for (int x = 0; x < width; x++)
                {
                    for (int y = 0; y < height; y++)
                    {
                        int spec = specs[x, y];
                        if (spec < 0) continue;
                        int px = ox + x * 20, py = oy + y * 20;
                        if (spec == 0)
                        {
                            // Rained DrawGeometryOutline: Air is an inset cross.
                            g.DrawLine(pen, px + 5, py + 5, px + 15, py + 15);
                            g.DrawLine(pen, px + 15, py + 5, px + 5, py + 15);
                        }
                        else if (spec == 6)
                        {
                            // Platform occupies the upper 10 px of a 20 px spec cell.
                            g.DrawRectangle(pen, px, py, 20, 10);
                        }
                        else if (spec >= 2 && spec <= 5)
                        {
                            // REX terrain ids 2..5 are the same four geometry triangles consumed by
                            // Rained's GeoType slope cases; draw their exact cell outline here.
                            Point[] pts;
                            if (spec == 2) pts = new Point[] { new Point(px + 20, py + 20), new Point(px + 20, py), new Point(px, py) };
                            else if (spec == 3) pts = new Point[] { new Point(px, py + 20), new Point(px + 20, py + 20), new Point(px + 20, py) };
                            else if (spec == 4) pts = new Point[] { new Point(px + 20, py), new Point(px, py), new Point(px, py + 20) };
                            else pts = new Point[] { new Point(px + 20, py + 20), new Point(px, py), new Point(px, py + 20) };
                            g.DrawPolygon(pen, pts);
                        }
                        else if (spec == 7)
                        {
                            // Rained intentionally renders ShortcutEntrance requirements in red.
                            g.DrawRectangle(shortcutPen, px, py, 20, 20);
                        }
                        else
                        {
                            // Solid, glass and unknown positive geometry ids use a full-cell outline.
                            g.DrawRectangle(pen, px, py, 20, 20);
                        }
                    }
                }
            }
        }

        public void RequestRenderGraphicAsync(REXTileDefinition tile, Action completed) { RequestRenderGraphicAsync(tile, 0, completed); }
        public void RequestRenderGraphicAsync(REXTileDefinition tile, int variation, Action completed)
        {
            if (tile == null) return;
            string key = RenderGraphicKey(tile, variation);
            lock (previewLock)
            {
                if (renderGraphicCache.ContainsKey(key) || missingRenderGraphic.Contains(key) || pendingRenderGraphic.Contains(key)) return;
                pendingRenderGraphic.Add(key);
            }
            int requestedVariation = Math.Max(0, Math.Min(Math.Max(1, tile.VariationCount) - 1, variation));
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                previewWorkers.Wait();
                try { LoadRenderGraphicCore(tile, requestedVariation); }
                finally
                {
                    previewWorkers.Release();
                    lock (previewLock) pendingRenderGraphic.Remove(key);
                }
                if (completed != null)
                {
                    try { completed(); } catch { }
                }
            });
        }

        private Image LoadRenderGraphicCore(REXTileDefinition tile, int variation)
        {
            if (tile == null) return null;
            string key = RenderGraphicKey(tile, variation);
            lock (previewLock)
            {
                Image cached;
                if (renderGraphicCache.TryGetValue(key, out cached))
                {
                    renderGraphicLastAccess[key] = Environment.TickCount64;
                    return cached;
                }
                if (missingRenderGraphic.Contains(key)) return null;
            }
            string path = FindGraphicsFile(tile.Name + ".png");
            if (string.IsNullOrEmpty(path))
            {
                lock (previewLock) missingRenderGraphic.Add(key);
                return null;
            }

            try
            {
                using (Bitmap rawSource = new Bitmap(path))
                using (Bitmap raw32 = To32BppSourceCopy(rawSource))
                {
                    // Rained samples the original graphics sheet at exact Init.txt coordinates.
                    // Never crop transparent/white borders here: doing so changes the texture origin
                    // independently per tile and visibly disconnects large autotile corners/straights.
                    Bitmap result = BuildRainedTileGraphic(raw32, tile, variation);
                    if (result == null)
                    {
                        lock (previewLock) missingRenderGraphic.Add(key);
                        return null;
                    }
                    lock (previewLock)
                    {
                        Image existing;
                        if (renderGraphicCache.TryGetValue(key, out existing))
                        {
                            result.Dispose();
                            return existing;
                        }
                        renderGraphicCache[key] = result;
                        renderGraphicLastAccess[key] = Environment.TickCount64;
                    }
                    return result;
                }
            }
            catch
            {
                lock (previewLock) missingRenderGraphic.Add(key);
                return null;
            }
        }

        // CPU equivalent of Rained glshaders/tile.frag.glsl. Rained first applies the
        // per-sublayer category/depth tint as vertex color, classifies blue/red/green source
        // pixels as light/shade/normal, and then multiplies the resulting RGB by that same
        // vertex tint. Source alpha is only an on/off discard test; every surviving pixel is
        // opaque before the editor layer alpha is applied by DrawTileRenderGraphic.
        private static Bitmap BuildRainedTileGraphic(Bitmap raw, REXTileDefinition tile, int variation, bool tooltipLayerFade = false)
        {
            if (raw == null || tile == null) return null;
            int bf = Math.Max(0, tile.BfTiles);
            int outW = Math.Max(1, (tile.Width + bf * 2) * 20);
            int outH = Math.Max(1, (tile.Height + bf * 2) * 20);
            int vars = Math.Max(1, tile.VariationCount);
            variation = Math.Max(0, Math.Min(vars - 1, variation));
            int srcXBase = outW * variation;
            Rectangle rawRect = new Rectangle(0, 0, raw.Width, raw.Height);
            System.Drawing.Imaging.BitmapData rawData = raw.LockBits(rawRect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int[] src = new int[raw.Width * raw.Height];
            try { Marshal.Copy(rawData.Scan0, src, 0, src.Length); }
            finally { raw.UnlockBits(rawData); }
            int[] dst = new int[outW * outH];
            Color category = tile.Category == null ? Color.White : tile.Category.Color;
            string lower = (tile.Type ?? string.Empty).ToLowerInvariant();
            int layerCount = lower == "box" ? 1 : Math.Max(1, tile.LayerCount);

            for (int layer = layerCount - 1; layer >= 0; layer--)
            {
                int srcY = lower == "box"
                    ? tile.ImageYOffset + tile.Height * 20 * tile.Width
                    : outH * layer + tile.ImageYOffset;

                float depthFraction = 0f;
                if (tooltipLayerFade)
                    depthFraction = layerCount > 0 ? layer / (float)layerCount : 0f;
                else if (tile.LayerDepth > 0 && tile.LayerDepths != null && layer < tile.LayerDepths.Length)
                    depthFraction = tile.LayerDepths[layer] / (float)tile.LayerDepth;
                float depthTint = 1f - depthFraction * 0.5f;
                int vr = ClampByte((int)Math.Round(category.R * depthTint));
                int vg = ClampByte((int)Math.Round(category.G * depthTint));
                int vb = ClampByte((int)Math.Round(category.B * depthTint));

                for (int py = 0; py < outH; py++)
                {
                    int sy = srcY + py;
                    if (sy < 0 || sy >= raw.Height) continue;
                    int srcRow = sy * raw.Width;
                    int dstRow = py * outW;
                    for (int px = 0; px < outW; px++)
                    {
                        int sx = srcXBase + px;
                        if (sx < 0 || sx >= raw.Width) continue;
                        int argb = src[srcRow + sx];
                        int sa = (int)((uint)argb >> 24);
                        if (sa == 0) continue;
                        int sr0 = (argb >> 16) & 255;
                        int sg0 = (argb >> 8) & 255;
                        int sb0 = argb & 255;

                        // Exact normalized GLSL thresholds: white < .05, blue/red/green < .30.
                        if (ColorDistanceSq(sr0, sg0, sb0, 255, 255, 255) < 163) continue;

                        int fr, fg, fb;
                        if (ColorDistanceSq(sr0, sg0, sb0, 0, 0, 255) < 5853)
                        {
                            fr = vr; fg = vg; fb = vb;
                        }
                        else if (ColorDistanceSq(sr0, sg0, sb0, 255, 0, 0) < 5853)
                        {
                            fr = ClampByte((int)Math.Round(vr * 0.4));
                            fg = ClampByte((int)Math.Round(vg * 0.4));
                            fb = ClampByte((int)Math.Round(vb * 0.4));
                        }
                        else if (ColorDistanceSq(sr0, sg0, sb0, 0, 255, 0) < 5853)
                        {
                            fr = ClampByte((int)Math.Round(vr * 0.8));
                            fg = ClampByte((int)Math.Round(vg * 0.8));
                            fb = ClampByte((int)Math.Round(vb * 0.8));
                        }
                        else
                        {
                            fr = sr0; fg = sg0; fb = sb0;
                        }

                        // tile.frag.glsl ends with: vec4(finalColor,1) * v_color0 * u_color.
                        // u_color is white in this path, so the category/depth vertex tint is applied
                        // once more here. This second multiplication was missing in the old REX path.
                        int rr = (fr * vr + 127) / 255;
                        int rg = (fg * vg + 127) / 255;
                        int rb = (fb * vb + 127) / 255;
                        dst[dstRow + px] = unchecked((int)0xFF000000) | (rr << 16) | (rg << 8) | rb;
                    }
                }
            }

            bool any = false;
            for (int i = 0; i < dst.Length; i++) if (((uint)dst[i] >> 24) != 0) { any = true; break; }
            if (!any) return null;
            Bitmap output = new Bitmap(outW, outH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            Rectangle outRect = new Rectangle(0, 0, outW, outH);
            System.Drawing.Imaging.BitmapData outData = output.LockBits(outRect, System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try { Marshal.Copy(dst, 0, outData.Scan0, dst.Length); }
            finally { output.UnlockBits(outData); }
            return output;
        }

        private static int ColorDistanceSq(int r, int g, int b, int tr, int tg, int tb)
        {
            int dr = r - tr, dg = g - tg, db = b - tb;
            return dr * dr + dg * dg + db * db;
        }

        private static int CompositeArgb(int dstArgb, int sa, int sr, int sg, int sb)
        {
            if (sa >= 255 || ((uint)dstArgb >> 24) == 0) return (sa << 24) | (sr << 16) | (sg << 8) | sb;
            int da = (int)((uint)dstArgb >> 24);
            int dr = (dstArgb >> 16) & 255, dg = (dstArgb >> 8) & 255, db = dstArgb & 255;
            int inv = 255 - sa;
            int outA = sa + (da * inv + 127) / 255;
            if (outA <= 0) return 0;
            int premulR = sr * sa + (dr * da * inv + 127) / 255;
            int premulG = sg * sa + (dg * da * inv + 127) / 255;
            int premulB = sb * sa + (db * da * inv + 127) / 255;
            int orr = ClampByte((premulR + outA / 2) / outA);
            int org = ClampByte((premulG + outA / 2) / outA);
            int orb = ClampByte((premulB + outA / 2) / outA);
            return (outA << 24) | (orr << 16) | (org << 8) | orb;
        }

        private static string GetPersistentPreviewPath(REXTileDefinition tile)
        {
            string name = tile == null ? "tile" : (tile.Name ?? "tile");
            foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
            if (name.Length > 80) name = name.Substring(0, 80);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string file = name + "_" + tile.Width + "x" + tile.Height + "_r" + tile.ImageRowCount + "_y" + tile.ImageYOffset + ".png";
            return Path.Combine(local, "REX", "Cache", "tile-mask-cache-v1", file);
        }

        // Tile render graphics need the original RGB/alpha relationship intact before Director's
        // border crop. GDI's default SourceOver conversion can turn transparent-white padding into
        // transparent black and therefore change the crop origin, shifting multi-cell graphics.
        private static Bitmap To32BppSourceCopy(Bitmap source)
        {
            Rectangle full = new Rectangle(0, 0, source.Width, source.Height);
            try
            {
                if (source.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppArgb)
                    return source.Clone(full, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            }
            catch { }
            Bitmap dst = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g.DrawImage(source, full, full, GraphicsUnit.Pixel);
            }
            return dst;
        }

        private static Bitmap CropTileAsPropDirectorBorder(Bitmap source)
        {
            Rectangle full = new Rectangle(0, 0, source.Width, source.Height);
            System.Drawing.Imaging.BitmapData data = source.LockBits(full, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int[] pixels = new int[source.Width * source.Height];
            try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
            finally { source.UnlockBits(data); }
            int minX = source.Width, minY = source.Height, maxX = -1, maxY = -1;
            for (int y = 0; y < source.Height; y++)
            {
                int row = y * source.Width;
                for (int x = 0; x < source.Width; x++)
                {
                    int argb = pixels[row + x];
                    int a = (int)((uint)argb >> 24);
                    int rgb = argb & 0x00FFFFFF;
                    // Rained's Director emulation uses non-white RGB as content. For PNGs with alpha,
                    // invisible padding has no visual content and must never anchor the prop texture.
                    if (a != 0 && rgb != 0x00FFFFFF)
                    {
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
                }
            }
            if (maxX < minX || maxY < minY) return new Bitmap(source);
            return source.Clone(Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }

        private static Bitmap To32Bpp(Bitmap source)
        {
            Bitmap dst = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dst)) g.DrawImageUnscaled(source, 0, 0);
            return dst;
        }

        private static Bitmap CropWhiteBorderFast(Bitmap source)
        {
            Rectangle full = new Rectangle(0, 0, source.Width, source.Height);
            System.Drawing.Imaging.BitmapData data = source.LockBits(full, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int[] pixels = new int[source.Width * source.Height];
            try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
            finally { source.UnlockBits(data); }
            int minX = source.Width, minY = source.Height, maxX = -1, maxY = -1;
            for (int y = 0; y < source.Height; y++)
            {
                int row = y * source.Width;
                for (int x = 0; x < source.Width; x++)
                {
                    int argb = pixels[row + x];
                    int rgb = argb & 0x00FFFFFF;
                    // Rained/Director CropImage treats every non-white RGB pixel as content,
                    // regardless of alpha. Offsets in Init.txt are relative to that crop.
                    if (rgb != 0x00FFFFFF)
                    {
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
                }
            }
            if (maxX < minX || maxY < minY) return new Bitmap(source);
            return source.Clone(Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }

        private static void MakeOpaqueWhiteMaskFast(Bitmap image)
        {
            Rectangle full = new Rectangle(0, 0, image.Width, image.Height);
            System.Drawing.Imaging.BitmapData data = image.LockBits(full, System.Drawing.Imaging.ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int[] pixels = new int[image.Width * image.Height];
            try
            {
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                for (int i = 0; i < pixels.Length; i++)
                {
                    int argb = pixels[i];
                    int a = (int)((uint)argb >> 24);
                    int rgb = argb & 0x00FFFFFF;
                    pixels[i] = (a == 0 || rgb == 0x00FFFFFF) ? 0 : unchecked((int)0xFFFFFFFF);
                }
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            }
            finally { image.UnlockBits(data); }
        }

        private string FindGraphicsFile(string fileName)
        {
            if (!string.IsNullOrEmpty(DataRoot))
            {
                string direct = Path.Combine(DataRoot, "Graphics", fileName);
                if (File.Exists(direct)) return direct;
                // Case-insensitive fallback for local full Drizzle.Data installs.
                try
                {
                    string graphics = Path.Combine(DataRoot, "Graphics");
                    if (Directory.Exists(graphics))
                    {
                        string[] files = Directory.GetFiles(graphics, "*.png", SearchOption.TopDirectoryOnly);
                        int i;
                        for (i = 0; i < files.Length; i++)
                            if (string.Equals(Path.GetFileName(files[i]), fileName, StringComparison.OrdinalIgnoreCase)) return files[i];
                    }
                }
                catch { }
            }

            // No full Drizzle.Data cache? Keep previews automatic instead of making the
            // user locate a folder. Download ONLY the preview PNGs that are actually
            // requested by the current category/search and cache them persistently.
            string downloaded = TryDownloadCommunityGraphic(fileName);
            if (!string.IsNullOrEmpty(downloaded)) return downloaded;

            if (!string.IsNullOrEmpty(DataRoot))
            {
                try
                {
                    string[] deep = Directory.GetFiles(DataRoot, fileName, SearchOption.AllDirectories);
                    if (deep.Length > 0) return deep[0];
                }
                catch { }
            }
            return string.Empty;
        }

        private string TryDownloadCommunityGraphic(string fileName)
        {
            try
            {
                // Downloaded authoring artwork can be large, so keep it with Editor\Data rather
                // than silently growing LOCALAPPDATA. This is only a fallback when Drizzle.Data
                // does not already contain the requested PNG.
                string editorRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
                string cache = Path.Combine(editorRoot, "Data", "TilePreviewCache", "Graphics");
                Directory.CreateDirectory(cache);
                string dst = Path.Combine(cache, fileName);
                if (File.Exists(dst)) return dst;

                string encoded = Uri.EscapeDataString(Path.GetFileNameWithoutExtension(fileName)) + Path.GetExtension(fileName);
                string url = "https://raw.githubusercontent.com/SlimeCubed/Drizzle.Data/community/Graphics/" + encoded;
                // .NET Framework installations do not all opt into TLS 1.2 by default.
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
                using (WebClient wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "Rain_Editor_Xtreme/0.1.59");
                    wc.DownloadFile(url, dst);
                }
                if (File.Exists(dst)) return dst;
            }
            catch
            {
                // The caller will use the editor's missing-preview fallback. A later launch
                // can retry after network access becomes available.
            }
            return string.Empty;
        }

        private static Bitmap CropWhiteBorder(Bitmap source)
        {
            int minX = source.Width;
            int minY = source.Height;
            int maxX = -1;
            int maxY = -1;
            int x;
            int y;
            for (y = 0; y < source.Height; y++)
            {
                for (x = 0; x < source.Width; x++)
                {
                    Color c = source.GetPixel(x, y);
                    // Match Rained's CropImage exactly: alpha is ignored while locating the
                    // non-white content rectangle.
                    if (c.R != 255 || c.G != 255 || c.B != 255)
                    {
                        if (x < minX) minX = x;
                        if (y < minY) minY = y;
                        if (x > maxX) maxX = x;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            if (maxX < minX || maxY < minY) return new Bitmap(source);
            Rectangle r = Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
            return source.Clone(r, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }

        public void ClearPreviewCache()
        {
            lock (previewLock)
            {
                foreach (Image img in previewCache.Values)
                {
                    try { img.Dispose(); } catch { }
                }
                foreach (Image img in renderGraphicCache.Values)
                {
                    try { img.Dispose(); } catch { }
                }
                foreach (Image img in tileAsPropPreviewCache.Values)
                {
                    try { img.Dispose(); } catch { }
                }
                try { hoverPreviewCache?.Dispose(); } catch { }
                hoverPreviewCache = null;
                hoverPreviewKey = string.Empty;
                pendingHoverPreviewKey = string.Empty;
                previewCache.Clear();
                renderGraphicCache.Clear();
                renderGraphicLastAccess.Clear();
                tileAsPropPreviewCache.Clear();
                tileAsPropPreviewLastAccess.Clear();
                heavyGraphicLastCleanupTick = 0;
                missingTileAsPropPreview.Clear();
                pendingTileAsPropPreview.Clear();
                missingPreview.Clear();
                missingRenderGraphic.Clear();
                pendingPreview.Clear();
                pendingRenderGraphic.Clear();
                renderSourceAvailability.Clear();
            }
        }

        private static int CountMaterialCategories(string root)
        {
            int count = 3; // the editor's base categories: Materials, LB Materials, Community Materials.
            if (string.IsNullOrEmpty(root)) return count;
            string path = Path.Combine(root, "Materials", "Init.txt");
            return File.Exists(path) ? CountMaterialCategoriesFromFile(path) : count;
        }

        private static int CountMaterialCategoriesFromFile(string path)
        {
            int count = 3;
            try
            {
                string[] lines = File.ReadAllLines(path);
                int i;
                for (i = 0; i < lines.Length; i++)
                    if (lines[i].TrimStart().StartsWith("-")) count++;
            }
            catch { }
            return count;
        }

        private static string GetQuotedProperty(string line, string key)
        {
            Match m = Regex.Match(line, "#" + Regex.Escape(key) + "\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : string.Empty;
        }

        private static int GetIntProperty(string line, string key, int fallback)
        {
            Match m = Regex.Match(line, "#" + Regex.Escape(key) + "\\s*:\\s*(-?\\d+)", RegexOptions.IgnoreCase);
            return m.Success ? SafeInt(m.Groups[1].Value, fallback) : fallback;
        }

        private static List<int> GetIntListProperty(string line, string key)
        {
            Match m = Regex.Match(line, "#" + Regex.Escape(key) + "\\s*:\\s*\\[([^\\]]*)\\]", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            List<int> result = new List<int>();
            MatchCollection nums = Regex.Matches(m.Groups[1].Value, "-?\\d+");
            int i;
            for (i = 0; i < nums.Count; i++) result.Add(SafeInt(nums[i].Value, 0));
            return result;
        }

        private static string[] GetStringListProperty(string line, string key)
        {
            Match m = Regex.Match(line, "#" + Regex.Escape(key) + "\\s*:\\s*\\[([^\\]]*)\\]", RegexOptions.IgnoreCase);
            if (!m.Success) return new string[0];
            MatchCollection strings = Regex.Matches(m.Groups[1].Value, "\"([^\"]*)\"");
            string[] result = new string[strings.Count];
            int i;
            for (i = 0; i < strings.Count; i++) result[i] = strings[i].Groups[1].Value;
            return result;
        }

        private static int SafeInt(string value, int fallback)
        {
            int v;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        private static int ClampByte(int v)
        {
            if (v < 0) return 0;
            if (v > 255) return 255;
            return v;
        }

        private static bool PathsEqual(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }
    }

    internal sealed class REXMaterialDefinitionLite
    {
        public int ID;
        public string Name;
        public Color Color;
        public REXMaterialCategoryLite Category;
    }

    internal sealed class REXMaterialCategoryLite
    {
        public string Name;
        public readonly List<REXMaterialDefinitionLite> Materials = new List<REXMaterialDefinitionLite>();
    }

    internal sealed class REXMaterialDatabaseLite
    {
        public readonly List<REXMaterialCategoryLite> Categories = new List<REXMaterialCategoryLite>();
        // Material cells are queried for every visible tile while the canvas is painted.  The
        // old implementation linearly walked every category/material for each cell, turning a
        // material-heavy room into O(visibleCells * materialCount) string comparisons.  Keep the
        // canonical ordered category lists for UI/serialization, but mirror them in an ordinal-
        // ignore-case index for the renderer and picker hot paths.
        private readonly Dictionary<string, REXMaterialDefinitionLite> byName = new Dictionary<string, REXMaterialDefinitionLite>(StringComparer.OrdinalIgnoreCase);
        private int nextId = 1;

        public static REXMaterialDatabaseLite Load(string dataRoot)
        {
            REXMaterialDatabaseLite db = new REXMaterialDatabaseLite();
            db.LoadBuiltIns();
            if (!string.IsNullOrEmpty(dataRoot))
                db.LoadCustom(Path.Combine(dataRoot, "Materials", "Init.txt"));
            return db;
        }

        private void AddCategory(string name)
        {
            REXMaterialCategoryLite c = new REXMaterialCategoryLite();
            c.Name = name;
            Categories.Add(c);
        }

        private void AddMaterial(string name, int r, int g, int b)
        {
            if (Categories.Count == 0) AddCategory("Materials");
            REXMaterialDefinitionLite m = new REXMaterialDefinitionLite();
            m.ID = nextId++;
            m.Name = name;
            m.Color = Color.FromArgb(255, ClampByte(r), ClampByte(g), ClampByte(b));
            m.Category = Categories[Categories.Count - 1];
            m.Category.Materials.Add(m);
            // Match the previous Find() semantics: the first definition with a given name wins.
            if (!byName.ContainsKey(m.Name)) byName.Add(m.Name, m);
        }

        // Same built-in category order and names as editor MaterialDatabase.cs.
        private void LoadBuiltIns()
        {
            AddCategory("Materials");
            AddMaterial("Standard",148,148,148); AddMaterial("Concrete",148,255,255); AddMaterial("RainStone",0,0,255);
            AddMaterial("Bricks",206,148,99); AddMaterial("BigMetal",255,0,0); AddMaterial("Tiny Signs",255,206,255);
            AddMaterial("Scaffolding",57,57,41); AddMaterial("Dense Pipes",0,0,148); AddMaterial("SuperStructure",165,181,255);
            AddMaterial("SuperStructure2",189,165,0); AddMaterial("Tiled Stone",99,0,255); AddMaterial("Chaotic Stone",255,0,255);
            AddMaterial("Small Pipes",255,255,0); AddMaterial("Trash",90,255,0); AddMaterial("Invisible",206,206,206);
            AddMaterial("LargeTrash",173,24,255); AddMaterial("3DBricks",255,148,0); AddMaterial("Random Machines",74,115,82);
            AddMaterial("Dirt",123,74,49); AddMaterial("Ceramic Tile",57,57,99); AddMaterial("Temple Stone",0,123,181);
            AddMaterial("Circuits",0,148,0); AddMaterial("Ridge",206,8,57);

            AddCategory("LB Materials");
            AddMaterial("Steel",220,170,195); AddMaterial("4Mosaic",227,76,13); AddMaterial("Color A Ceramic",120,0,90);
            AddMaterial("Color B Ceramic",0,175,175); AddMaterial("Random Pipes",80,0,140); AddMaterial("Rocks",185,200,0);
            AddMaterial("Rough Rock",155,170,0); AddMaterial("Random Metal",180,10,10); AddMaterial("Cliff",75,75,75);
            AddMaterial("Non-Slip Metal",180,80,80); AddMaterial("Stained Glass",180,80,180); AddMaterial("Sandy Dirt",180,180,80);
            AddMaterial("MegaTrash",135,10,255); AddMaterial("Shallow Dense Pipes",13,23,110); AddMaterial("Sheet Metal",145,135,125);
            AddMaterial("Chaotic Stone 2",90,90,90); AddMaterial("Asphalt",115,115,115);

            AddCategory("Community Materials");
            AddMaterial("Shallow Circuits",15,200,155); AddMaterial("Random Machines 2",116,116,80); AddMaterial("Small Machines",80,116,116);
            AddMaterial("Random Metals",255,0,80); AddMaterial("ElectricMetal",255,0,100); AddMaterial("Grate",190,50,190);
            AddMaterial("CageGrate",50,190,190); AddMaterial("BulkMetal",50,19,190); AddMaterial("MassiveBulkMetal",255,19,19);
            AddMaterial("Dune Sand",255,255,100); AddMaterial("Chaotic Greeble",100,100,100);
        }

        private void LoadCustom(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                string[] lines = File.ReadAllLines(path);
                int i;
                for (i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0) continue;
                    if (line[0] == '-')
                    {
                        string name = line.Substring(1).Trim();
                        if (name.StartsWith("[") && name.EndsWith("]")) name = name.Substring(1, name.Length - 2).Trim().Trim('"');
                        if (name.Length > 0) AddCategory(name);
                        continue;
                    }
                    Match nm = Regex.Match(line, "#nm\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                    Match col = Regex.Match(line, "#color\\s*:\\s*color\\s*\\(\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*\\)", RegexOptions.IgnoreCase);
                    if (nm.Success && col.Success)
                        AddMaterial(nm.Groups[1].Value, SafeInt(col.Groups[1].Value, 128), SafeInt(col.Groups[2].Value, 128), SafeInt(col.Groups[3].Value, 128));
                }
            }
            catch { }
        }

        public REXMaterialDefinitionLite Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            REXMaterialDefinitionLite material;
            return byName.TryGetValue(name, out material) ? material : null;
        }

        private static int ClampByte(int v)
        {
            if (v < 0) return 0;
            if (v > 255) return 255;
            return v;
        }

        private static int SafeInt(string value, int fallback)
        {
            int v;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }

    internal sealed class REXAutotileDefinitionLite
    {
        public string Name = string.Empty;
        public string Category = string.Empty;
        public string Type = "path";
        public string Builtin = string.Empty;
        public readonly Dictionary<string,string> Values = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);

        public string Get(string key)
        {
            if(string.IsNullOrWhiteSpace(key))return string.Empty;
            return Values.TryGetValue(key,out string value)?value??string.Empty:string.Empty;
        }

        public bool GetBool(string key,bool fallback)
        {
            string value=Get(key);if(string.IsNullOrWhiteSpace(value))return fallback;
            if(bool.TryParse(value,out bool b))return b;
            if(int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int i))return i!=0;
            return string.Equals(value,"yes",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"on",StringComparison.OrdinalIgnoreCase)?true:
                string.Equals(value,"no",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"off",StringComparison.OrdinalIgnoreCase)?false:fallback;
        }
    }

    internal sealed class REXAutotileCategoryLite
    {
        public string Name;
        public readonly List<REXAutotileDefinitionLite> Items = new List<REXAutotileDefinitionLite>();
    }

    internal sealed class REXAutotileCatalogLite
    {
        public readonly List<REXAutotileCategoryLite> Categories = new List<REXAutotileCategoryLite>();
        public string SourcePath = string.Empty;

        public static REXAutotileCatalogLite LoadAuto(string editorRoot)
        {
            REXAutotileCatalogLite c = new REXAutotileCatalogLite();
            c.EnsureCategory("Misc");
            string app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            // Keep compatibility with an older source application-data directory without exposing
            // that historical product name in this source tree.
            string legacySourceDir = new string(new char[] { (char)114, (char)97, (char)105, (char)110, (char)101, (char)100 });
            string[] candidates = new string[]
            {
                Path.Combine(editorRoot ?? string.Empty, "Assets", "EditorData", "autotiles.txt"),
                Path.Combine(app, "REX", "autotiles.txt"),
                Path.Combine(app, "authoring_core", "autotiles.txt"),
                Path.Combine(app, legacySourceDir, "autotiles.txt"),
                Path.Combine(local, "REX", "Settings", "autotiles.txt"),
                // Legacy read-only probes; MigrateLegacyRexState moves any local REX copy above.
                Path.Combine(local, "REX", "autotiles.txt"),
                Path.Combine(local, "authoring_core", "autotiles.txt"),
                Path.Combine(local, legacySourceDir, "autotiles.txt")
            };
            int i;
            for (i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i]))
                {
                    c.SourcePath = candidates[i];
                    c.Parse(candidates[i]);
                    break;
                }
            }
            c.AddBuiltinAutotiles();
            return c;
        }

        private REXAutotileCategoryLite EnsureCategory(string name)
        {
            int i;
            for (i = 0; i < Categories.Count; i++) if (string.Equals(Categories[i].Name, name, StringComparison.OrdinalIgnoreCase)) return Categories[i];
            REXAutotileCategoryLite c = new REXAutotileCategoryLite(); c.Name = name; Categories.Add(c); return c;
        }

        private void Parse(string path)
        {
            try
            {
                string[] lines = File.ReadAllLines(path);
                REXAutotileDefinitionLite current = null;
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = (lines[i] ?? string.Empty).Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    if (line[0] == '[' && line[line.Length - 1] == ']')
                    {
                        string head = line.Substring(1, line.Length - 2);
                        int sep = head.IndexOf(':');
                        string name = (sep < 0 ? head : head.Substring(0, sep)).Trim();
                        string group = (sep < 0 ? "Misc" : head.Substring(sep + 1)).Trim();
                        if (name.Length == 0) { current = null; continue; }
                        current = new REXAutotileDefinitionLite { Name = name, Category = group, Type = "path" };
                        EnsureCategory(group).Items.Add(current);
                        continue;
                    }
                    if (current == null) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();
                    current.Values[key] = value;
                    // These are first-class autotile fields, not merely UI values. Older REX
                    // accepted the keys but never applied them, so external rect definitions
                    // silently stayed path-type and could never reach the rectangle placer.
                    if (string.Equals(key, "type", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value)) current.Type = value;
                    else if (string.Equals(key, "builtin", StringComparison.OrdinalIgnoreCase)) current.Builtin = value ?? string.Empty;
                }
                AddBuiltinAutotiles();
            }
            catch { AddBuiltinAutotiles(); }
        }

        private void AddBuiltinAutotiles()
        {
            AddBuiltin("Cross Beam A", "Cross Beams", "rect", "crossbeam-a");
            AddBuiltin("Cross Beam B", "Cross Beams", "rect", "crossbeam-b");
            AddBuiltin("Cross Beam Intersection", "Cross Beams", "rect", "crossbeam-x");
            AddBuiltin("Alt Grate box", "Pattern Boxes", "rect", "pattern-altgrate");
            AddBuiltin("SH grate box", "Pattern Boxes", "rect", "pattern-sugrate");
            AddBuiltin("SH pattern box", "Pattern Boxes", "rect", "pattern-supattern");
            AddBuiltin("Fence", "Misc", "rect", "fence");
            AddBuiltin("Ventbox", "Misc", "rect", "ventbox");
            AddBuiltin("Wall Wires", "Misc", "path", "wall-wires");
        }

        private void AddBuiltin(string name, string category, string type, string builtin)
        {
            REXAutotileCategoryLite cat = EnsureCategory(category);
            for (int i = 0; i < cat.Items.Count; i++)
                if (string.Equals(cat.Items[i].Name, name, StringComparison.OrdinalIgnoreCase)) return;
            REXAutotileDefinitionLite d = new REXAutotileDefinitionLite { Name = name, Category = category, Type = type, Builtin = builtin };
            if (builtin.StartsWith("crossbeam", StringComparison.OrdinalIgnoreCase)) { d.Values["distant"]="false"; d.Values["secure"]="false"; }
            else if (builtin.StartsWith("pattern-", StringComparison.OrdinalIgnoreCase)) d.Values["border"]="true";
            else if (string.Equals(builtin,"fence",StringComparison.OrdinalIgnoreCase))
            { d.Values["altWire"]="false"; d.Values["poleMode"]="false"; d.Values["poleSpacing"]="8"; d.Values["numPoles"]="5"; d.Values["wireHeight"]="1"; }
            else if (string.Equals(builtin,"wall-wires",StringComparison.OrdinalIgnoreCase))
            { d.Values["cap"]="false"; d.Values["junctions"]="true"; d.Values["square"]="false"; d.Values["altChance"]="4"; }
            cat.Items.Add(d);
        }
    }

}
