using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Rain_Editor_Xtreme
{
    internal enum RexPropRenderTime { PreEffects = 0, PostEffects = 1 }

    internal sealed class RexPropDefinition
    {
        public string Name = string.Empty;
        public string Group = string.Empty;
        public Color GroupColor = Color.White;
        public string Type = "standard";
        public int CategoryIndex;
        public int ItemIndex;
        public float Width = 1f;
        public float Height = 1f;
        public bool SizeKnown;
        public int Depth;
        public int LayerCount = 1;
        public int[] LayerDepths = new int[] { 0 };
        public int VariationCount = 1;
        public bool RandomVariation;
        public bool RandomFlipX;
        public bool RandomFlipY;
        public bool RandomRotation;
        public bool CustomDepthAvailable;
        public bool CustomColorAvailable;
        public bool Colorize;
        public bool CanSetThickness;
        public bool IsRope;
        public bool IsLong;
        public bool IsFezTree;
        public bool IsMosaicPlant;
        public bool IsTile;
        public bool SupportsRotational;
        // editor previews/render metadata from Props/Init.txt. Preview appearance is type-aware.
        public string ColorTreatment = "unspecified";
        public int Bevel;
        public bool ProcedurallyShaded;
        public bool HasSoftRenderInfo;
        public float SoftContourExp = 1f;
        public float SoftHighlightBorder = .666f;
        public float SoftShadowBorder = .333f;
        public Color RopePreviewColor = Color.FromArgb(255, 180, 180, 220);
        public int RopePreviewEvery = 1;
        public REXTileDefinition Tile;
        public string[] Tags = new string[0];
        public string[] Notes = new string[0];

        public bool HasTag(string tag)
        {
            int i;
            for (i = 0; i < Tags.Length; i++)
                if (string.Equals(Tags[i], tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    internal sealed class RexPropData
    {
        public string Name = string.Empty;
        public RexPropDefinition Definition;
        public int CategoryIndex;
        public int ItemIndex;
        public PointF[] Quad = new PointF[4];
        public int DepthOffset;
        public int RenderOrder;
        public int Seed;
        public RexPropRenderTime RenderTime;
        public int CustomDepth;
        public int CustomColor;
        public int Variation;
        public bool ApplyColor;
        public readonly List<PointF> RopePoints = new List<PointF>();
        public int RopeRelease;
        public float RopeThickness = 2f;
        // Rained 2.5 rope-authoring helpers. The resulting authored shape is still saved via #points.
        public bool RopeZeroG;
        public bool RopeBezierMode;
        public bool RopeBezierInitialized;
        public PointF RopeBezierControlA;
        public PointF RopeBezierControlB;
        public float LeafDensity = 1f;
        public int EffectColor;
        public PointF TrunkPosition;
        public float TrunkAngle;
        public string MosaicEffectColor = "Color2";
        public string MosaicColorIntensity = "Medium";
        public bool MosaicHasFlowers;
        public string MosaicFlowerColor = "Color1";
        // RVE runtime-animation metadata. Drizzle/vanilla can ignore these custom settings;
        // a future runtime mod can consume them without changing the prop transform itself.
        public bool Rotational;
        public float RotationSpin = 90f;
        public float SpinAfter;
        public float StopAfter;
        public bool PreviewSpin;
        public long PreviewSpinStartTicks;
        public string RawEntry = string.Empty;

        public RexPropData Clone()
        {
            RexPropData p = new RexPropData();
            p.Name = Name; p.Definition = Definition; p.CategoryIndex = CategoryIndex; p.ItemIndex = ItemIndex;
            p.Quad = new PointF[4]; Array.Copy(Quad, p.Quad, 4);
            p.DepthOffset = DepthOffset; p.RenderOrder = RenderOrder; p.Seed = Seed; p.RenderTime = RenderTime;
            p.CustomDepth = CustomDepth; p.CustomColor = CustomColor; p.Variation = Variation; p.ApplyColor = ApplyColor;
            p.RopePoints.AddRange(RopePoints); p.RopeRelease = RopeRelease; p.RopeThickness = RopeThickness;
            p.RopeZeroG=RopeZeroG;p.RopeBezierMode=RopeBezierMode;p.RopeBezierInitialized=RopeBezierInitialized;p.RopeBezierControlA=RopeBezierControlA;p.RopeBezierControlB=RopeBezierControlB;
            p.LeafDensity = LeafDensity; p.EffectColor = EffectColor; p.TrunkPosition = TrunkPosition; p.TrunkAngle = TrunkAngle;
            p.MosaicEffectColor = MosaicEffectColor; p.MosaicColorIntensity = MosaicColorIntensity; p.MosaicHasFlowers = MosaicHasFlowers; p.MosaicFlowerColor = MosaicFlowerColor;
            p.Rotational = Rotational; p.RotationSpin = RotationSpin; p.SpinAfter = SpinAfter; p.StopAfter = StopAfter; p.PreviewSpin = PreviewSpin; p.PreviewSpinStartTicks = PreviewSpinStartTicks;
            p.RawEntry = RawEntry;
            return p;
        }

        public PointF Center
        {
            get
            {
                float x = 0f, y = 0f; int i;
                for (i = 0; i < 4; i++) { x += Quad[i].X; y += Quad[i].Y; }
                return new PointF(x * .25f, y * .25f);
            }
        }

        public void Translate(float dx, float dy)
        {
            int i; for (i = 0; i < 4; i++) Quad[i] = new PointF(Quad[i].X + dx, Quad[i].Y + dy);
            for (i = 0; i < RopePoints.Count; i++) RopePoints[i] = new PointF(RopePoints[i].X + dx, RopePoints[i].Y + dy);
            if(RopeBezierInitialized){RopeBezierControlA=new PointF(RopeBezierControlA.X+dx,RopeBezierControlA.Y+dy);RopeBezierControlB=new PointF(RopeBezierControlB.X+dx,RopeBezierControlB.Y+dy);}
            TrunkPosition = new PointF(TrunkPosition.X + dx, TrunkPosition.Y + dy);
        }

        public void Rotate(float degrees)
        {
            PointF c = Center; double a = degrees * Math.PI / 180.0; float cs = (float)Math.Cos(a), sn = (float)Math.Sin(a); int i;
            for (i = 0; i < 4; i++)
            {
                float x = Quad[i].X - c.X, y = Quad[i].Y - c.Y;
                Quad[i] = new PointF(c.X + x * cs - y * sn, c.Y + x * sn + y * cs);
            }
            for(i=0;i<RopePoints.Count;i++){float x=RopePoints[i].X-c.X,y=RopePoints[i].Y-c.Y;RopePoints[i]=new PointF(c.X+x*cs-y*sn,c.Y+x*sn+y*cs);}
            if(RopeBezierInitialized)
            {
                float bx=RopeBezierControlA.X-c.X,by=RopeBezierControlA.Y-c.Y;RopeBezierControlA=new PointF(c.X+bx*cs-by*sn,c.Y+bx*sn+by*cs);
                bx=RopeBezierControlB.X-c.X;by=RopeBezierControlB.Y-c.Y;RopeBezierControlB=new PointF(c.X+bx*cs-by*sn,c.Y+bx*sn+by*cs);
            }
            TrunkAngle += degrees;
        }

        public void Scale(float sx, float sy)
        {
            PointF c = Center; int i;
            for (i = 0; i < 4; i++) Quad[i] = new PointF(c.X + (Quad[i].X - c.X) * sx, c.Y + (Quad[i].Y - c.Y) * sy);
            for(i=0;i<RopePoints.Count;i++)RopePoints[i]=new PointF(c.X+(RopePoints[i].X-c.X)*sx,c.Y+(RopePoints[i].Y-c.Y)*sy);
            if(RopeBezierInitialized){RopeBezierControlA=new PointF(c.X+(RopeBezierControlA.X-c.X)*sx,c.Y+(RopeBezierControlA.Y-c.Y)*sy);RopeBezierControlB=new PointF(c.X+(RopeBezierControlB.X-c.X)*sx,c.Y+(RopeBezierControlB.Y-c.Y)*sy);}
        }

        public void FlipX() { Scale(-1f, 1f); }
        public void FlipY() { Scale(1f, -1f); }
    }

    internal sealed class RexPropCatalogGroup
    {
        public string Name = string.Empty;
        public Color Color = Color.White;
        public readonly List<RexPropDefinition> Props = new List<RexPropDefinition>();
    }

    internal sealed class RexPropCatalog
    {
        public readonly List<RexPropCatalogGroup> Groups = new List<RexPropCatalogGroup>();
        public readonly List<RexPropCatalogGroup> TileGroups = new List<RexPropCatalogGroup>();
        public readonly List<string> ColorNames = new List<string>();
        private readonly Dictionary<string, RexPropDefinition> byName = new Dictionary<string, RexPropDefinition>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Image> previewCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> previewPending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // editor has a dedicated catalog-hover PropPreview; keep it separate from
        // the in-room prop renderer cache because their depth fade is different.
        private readonly Dictionary<string, Image> hoverPreviewCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> hoverPreviewPending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object previewLock = new object();
        private bool thumbnailCacheEnabled;
        private long thumbnailCacheBudgetBytes = 4L * 1024L * 1024L;
        public string DataRoot = string.Empty;
        public string LastError = string.Empty;
        private int regularSerializedCategoryCount;
        private int tileSerializedPageCount;

        public static RexPropCatalog Load(string dataRoot, string editorRoot, REXTileDatabaseLite tileDb)
        {
            RexPropCatalog db = new RexPropCatalog(); db.DataRoot = dataRoot ?? string.Empty;
            string init = string.Empty;
            if (!string.IsNullOrEmpty(dataRoot))
            {
                string p = Path.Combine(dataRoot, "Props", "Init.txt"); if (File.Exists(p)) init = p;
            }
            if (string.IsNullOrEmpty(init))
            {
                string p = Path.Combine(editorRoot ?? string.Empty, "Assets", "EditorData", "Props", "Init.txt"); if (File.Exists(p)) init = p;
            }
            try { if (!string.IsNullOrEmpty(init)) db.LoadInit(init); else db.LastError = "Props/Init.txt not found"; }
            catch (Exception ex) { db.LastError = ex.Message; }
            db.LoadPropColorNames(dataRoot, editorRoot);
            db.PrepareRegularCategoryIndices();
            db.AddTilesAsProps(tileDb);
            db.AddREXExtraRopes();
            db.Reindex();
            return db;
        }

        private void LoadPropColorNames(string dataRoot, string editorRoot)
        {
            ColorNames.Clear(); ColorNames.Add("None");
            string path = string.Empty;
            if (!string.IsNullOrEmpty(dataRoot))
            {
                string p = Path.Combine(dataRoot, "Props", "propColors.txt"); if (File.Exists(p)) path = p;
            }
            if (string.IsNullOrEmpty(path))
            {
                string p = Path.Combine(editorRoot ?? string.Empty, "Assets", "EditorData", "Props", "propColors.txt"); if (File.Exists(p)) path = p;
            }
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                foreach (string raw in File.ReadLines(path))
                {
                    Match m = Regex.Match(raw, "\"([^\"]+)\"");
                    if (m.Success) ColorNames.Add(m.Groups[1].Value);
                }
            }
            catch { }
        }

        private void LoadInit(string path)
        {
            RexPropCatalogGroup current = null;
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Trim(); if (line.Length == 0) continue;
                if (line[0] == '-')
                {
                    current = new RexPropCatalogGroup();
                    current.Name = ReadCategoryName(line); current.Color = ReadCategoryColor(line); Groups.Add(current); continue;
                }
                if (current == null) continue;
                RexPropDefinition d = ParseDefinition(line, current.Name, current.Color);
                if (d != null && !byName.ContainsKey(d.Name)) { current.Props.Add(d); byName[d.Name] = d; }
            }
        }

        private static string ReadCategoryName(string line)
        {
            Match m = Regex.Match(line, "\\[\\s*\"([^\"]+)\""); return m.Success ? m.Groups[1].Value : "Props";
        }
        private static Color ReadCategoryColor(string line)
        {
            Match m = Regex.Match(line, "color\\(\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*\\)", RegexOptions.IgnoreCase);
            if (!m.Success) return Color.FromArgb(180,255,255);
            return Color.FromArgb(Clamp(ByteInt(m.Groups[1].Value),0,255),Clamp(ByteInt(m.Groups[2].Value),0,255),Clamp(ByteInt(m.Groups[3].Value),0,255));
        }
        private static int ByteInt(string s) { int v; return int.TryParse(s, out v) ? v : 255; }
        private static int Clamp(int v,int a,int b){return v<a?a:(v>b?b:v);}

        private static bool SupportsRotationalProp(string name, string group)
        {
            string n=(name??string.Empty).Trim().ToLowerInvariant();
            string g=(group??string.Empty).Trim().ToLowerInvariant();
            if(g=="cogs and gears") return true;
            if(n.Length==0) return false;
            // Parts that mention a rotating device but are themselves static supports/housings.
            string[] deny={"holder","cage","platform","housing","frame","border","box","base","mount","support","empty"};
            for(int i=0;i<deny.Length;i++) if(n.Contains(deny[i])) return false;
            string[] allow={"cog","gear","wheel","fan","fanblade","rotor","turbine","propeller","pulley","sprocket","spinner","windmill"};
            for(int i=0;i<allow.Length;i++) if(n.Contains(allow[i])) return true;
            return false;
        }

        private static RexPropDefinition ParseDefinition(string line, string group, Color color)
        {
            string name = FindQuoted(line,"nm"), type = FindQuoted(line,"tp");
            if (string.IsNullOrEmpty(name)) return null;
            if (string.IsNullOrEmpty(type)) type = "standard";
            RexPropDefinition d = new RexPropDefinition(); d.Name=name; d.Group=group; d.GroupColor=color; d.Type=type; d.SupportsRotational=SupportsRotationalProp(name,group);
            Match sz=Regex.Match(line,"#?sz\\s*:\\s*point\\(\\s*([-+0-9.]+)\\s*,\\s*([-+0-9.]+)\\s*\\)",RegexOptions.IgnoreCase);
            Match px=Regex.Match(line,"#?pxlSize\\s*:\\s*point\\(\\s*([-+0-9.]+)\\s*,\\s*([-+0-9.]+)\\s*\\)",RegexOptions.IgnoreCase);
            float f1,f2;
            if(sz.Success && float.TryParse(sz.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out f1) && float.TryParse(sz.Groups[2].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out f2)){d.Width=Math.Max(.25f,f1);d.Height=Math.Max(.25f,f2);d.SizeKnown=true;}
            else if(px.Success && float.TryParse(px.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out f1) && float.TryParse(px.Groups[2].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out f2)){d.Width=Math.Max(.25f,f1/20f);d.Height=Math.Max(.25f,f2/20f);d.SizeKnown=true;}
            d.Depth=FindInt(line,"depth",0); d.VariationCount=Math.Max(1,FindInt(line,"vars",1)); d.RandomVariation=FindInt(line,"random",0)!=0;
            int[] repeatL = FindIntList(line, "repeatL");
            if (repeatL.Length > 0)
            {
                d.LayerCount = repeatL.Length;
                d.LayerDepths = new int[d.LayerCount];
                int accum = 0;
                for (int li = 0; li < repeatL.Length; li++) { d.LayerDepths[li] = accum; accum += repeatL[li]; }
                d.Depth = accum;
            }
            else { d.LayerCount = 1; d.LayerDepths = new int[] { 0 }; }
            d.Tags=FindStringList(line,"tags"); d.Notes=FindStringList(line,"notes");
            d.ColorTreatment=FindQuoted(line,"colorTreatment");
            if(string.IsNullOrEmpty(d.ColorTreatment))d.ColorTreatment="unspecified";
            d.Bevel=FindInt(line,"bevel",0);
            float softContour,softHi,softSh;
            bool hasContour=TryFindFloat(line,"contourExp",out softContour);
            bool hasHi=TryFindFloat(line,"highLightBorder",out softHi);
            bool hasSh=TryFindFloat(line,"shadowBorder",out softSh);
            if(hasContour&&hasHi&&hasSh){d.HasSoftRenderInfo=true;d.SoftContourExp=softContour;d.SoftHighlightBorder=softHi;d.SoftShadowBorder=softSh;}
            string tl=type.ToLowerInvariant(); d.IsRope=tl=="rope"||tl=="customrope"; d.IsLong=tl=="long"||tl=="customlong"; d.IsFezTree=tl=="feztree"; d.IsMosaicPlant=tl=="mosaicplant";
            d.ProcedurallyShaded=d.IsRope||d.IsLong||tl=="simpledecal"||tl=="varieddecal"||tl=="antimatter"||((tl=="soft"||tl=="variedsoft"||tl=="coloredsoft")&&FindInt(line,"selfShade",0)!=0)||string.Equals(d.ColorTreatment,"bevel",StringComparison.OrdinalIgnoreCase);
            if(d.IsRope){Color ropeCol;if(TryFindColor(line,"previewColor",out ropeCol))d.RopePreviewColor=ropeCol;d.RopePreviewEvery=Math.Max(1,FindInt(line,"previewEvery",1));}
            d.CustomDepthAvailable=tl=="varieddecal"||tl=="variedsoft"||tl=="simpledecal"||tl=="soft"||tl=="antimatter"||tl=="coloredsoft"||d.IsFezTree;
            d.CustomColorAvailable=Contains(d.Tags,"customColor")||Contains(d.Tags,"customColorRainBow");
            d.Colorize=Contains(d.Tags,"colorize")||FindInt(line,"colorize",0)!=0; d.CanSetThickness=Contains(d.Tags,"wire");
            d.RandomFlipX=Contains(d.Tags,"randomFlipX");d.RandomFlipY=Contains(d.Tags,"randomFlipY");d.RandomRotation=Contains(d.Tags,"randomRotat");
            // editor leaves Rope/Long size unknown here. PropInit.GetPropSize resolves the
            // real preview dimensions lazily from Props/<Name>.png or exact drizzle-cast.
            // RVE editor placement defaults: Rope/Long families are authored as a 10x5 tile
            // working box. Keep this independent from the hover/asset pixel dimensions.
            if(d.IsRope||d.IsLong){d.Width=10f;d.Height=5f;d.SizeKnown=true;}
            return d;
        }
        private static bool Contains(string[] a,string s){int i;for(i=0;i<a.Length;i++)if(string.Equals(a[i],s,StringComparison.OrdinalIgnoreCase))return true;return false;}
        private static string FindQuoted(string line,string key){Match m=Regex.Match(line,"#?"+Regex.Escape(key)+"\\s*:\\s*\"([^\"]*)\"",RegexOptions.IgnoreCase);return m.Success?m.Groups[1].Value:string.Empty;}
        private static int FindInt(string line,string key,int fallback){Match m=Regex.Match(line,"#?"+Regex.Escape(key)+"\\s*:\\s*(-?\\d+)",RegexOptions.IgnoreCase);int v;return m.Success&&int.TryParse(m.Groups[1].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out v)?v:fallback;}

        private static bool TryFindFloat(string line,string key,out float value){value=0f;Match m=Regex.Match(line,"#?"+Regex.Escape(key)+"\\s*:\\s*([-+0-9.eE]+)",RegexOptions.IgnoreCase);return m.Success&&float.TryParse(m.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out value);}
        private static bool TryFindColor(string line,string key,out Color color){Match m=Regex.Match(line,"#?"+Regex.Escape(key)+"\\s*:\\s*color\\(\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*\\)",RegexOptions.IgnoreCase);if(m.Success){color=Color.FromArgb(255,Clamp(ByteInt(m.Groups[1].Value),0,255),Clamp(ByteInt(m.Groups[2].Value),0,255),Clamp(ByteInt(m.Groups[3].Value),0,255));return true;}color=Color.White;return false;}
        private static int[] FindIntList(string line,string key)
        {
            Match m=Regex.Match(line,"#?"+Regex.Escape(key)+"\\s*:\\s*\\[([^\\]]*)\\]",RegexOptions.IgnoreCase);
            if(!m.Success)return new int[0];
            MatchCollection nums=Regex.Matches(m.Groups[1].Value,"-?\\d+");
            int[] r=new int[nums.Count]; for(int i=0;i<nums.Count;i++){int v;int.TryParse(nums[i].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out v);r[i]=v;} return r;
        }
        private static string[] FindStringList(string line,string key)
        {
            Match m=Regex.Match(line,"#?"+Regex.Escape(key)+"\\s*:\\s*\\[([^\\]]*)\\]",RegexOptions.IgnoreCase);if(!m.Success)return new string[0];
            MatchCollection q=Regex.Matches(m.Groups[1].Value,"\"([^\"]*)\"");string[] r=new string[q.Count];int i;for(i=0;i<q.Count;i++)r[i]=q[i].Groups[1].Value;return r;
        }

        private void PrepareRegularCategoryIndices()
        {
            for (int i = Groups.Count - 1; i >= 0; i--) if (Groups[i].Props.Count == 0) Groups.RemoveAt(i);
            regularSerializedCategoryCount = Groups.Count;
            for (int g = 0; g < Groups.Count; g++)
                for (int i = 0; i < Groups[g].Props.Count; i++)
                {
                    Groups[g].Props[i].CategoryIndex = g;
                    Groups[g].Props[i].ItemIndex = i;
                }
        }

        private void AddREXExtraRopes()
        {
            // This follows the extra-prop database layout. These entries do not live in
            // Props/Init.txt but are appended by editor after the normal + Tiles-as-Props pages,
            // so keep their serialized category/item indices in that same order.
            AddExtraPropGroup("Rope type props", new string[]
            {
                "Wire|rope|0|wire",
                "Tube|rope|4|",
                "ThickWire|rope|3|",
                "RidgedTube|rope|4|",
                "Fuel Hose|rope|5|",
                "Broken Fuel Hose|rope|6|",
                "Large Chain|rope|9|",
                "Large Chain 2|rope|9|",
                "Bike Chain|rope|9|",
                "Zero-G Tube|rope|4|colorize",
                "Zero-G Wire|rope|0|wire",
                "Fat Hose|rope|6|",
                "Wire Bunch|rope|9|",
                "Wire Bunch 2|rope|9|"
            });
            AddExtraPropGroup("Community Rope Props", new string[]
            {
                "Big Big Pipe|rope|6|",
                "Ring Chain|rope|6|",
                "Christmas Wire|rope|0|",
                "Ornate Wire|rope|0|",
                "Small Chain|rope|0|",
                "Fat Chain|rope|0|",
                "Big Chain|rope|9|",
                "Chunky Chain|rope|9|",
                "Big Bike Chain|rope|9|",
                "Huge Bike Chain|rope|9|",
                "Small Vents|rope|6|",
                "Reinforced Duct|rope|9|"
            });
            AddExtraPropGroup("Long props", new string[]
            {
                "Cabinet Clamp|long|0|",
                "Drill Suspender|long|5|",
                "Thick Chain|long|0|",
                "Drill|long|10|",
                "Piston|long|4|"
            });
            AddExtraPropGroup("Community Long Props", new string[]
            {
                "Stretched Pipe|long|0|",
                "Twisted Thread|long|0|",
                "Stretched Wire|long|0|",
                "Long Barbed Wire|long|0|",
                "Moss Drop|long|3|",
                "Moss Drop A|long|3|effectColorA",
                "Moss Drop B|long|3|effectColorB",
                "Moss Hang|long|3|",
                "Moss Hang A|long|3|effectColorA",
                "Moss Hang B|long|3|effectColorB"
            });
            AddExtraPropGroup("Procedural Plants", new string[] { "Fez Tree|fezTree|10|" });
            AddExtraPropGroup("Community Procedural Plants", new string[] { "Mosaic Plant|mosaicPlant|2|" });
        }

        private void AddExtraPropGroup(string groupName, string[] specs)
        {
            RexPropCatalogGroup g = new RexPropCatalogGroup();
            g.Name = groupName; g.Color = Color.Lime;
            int serializedCat = regularSerializedCategoryCount + tileSerializedPageCount + CountExtraGroupsAlreadyAdded();
            for (int i = 0; i < specs.Length; i++)
            {
                string[] p = specs[i].Split('|');
                string name = p.Length > 0 ? p[0] : string.Empty;
                string type = p.Length > 1 ? p[1] : "standard";
                int depth = 0; if (p.Length > 2) int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out depth);
                string tag = p.Length > 3 ? p[3] : string.Empty;
                if (string.IsNullOrEmpty(name) || byName.ContainsKey(name)) continue;

                RexPropDefinition d = new RexPropDefinition();
                d.Name = name; d.Group = groupName; d.GroupColor = g.Color; d.Type = type; d.SupportsRotational=SupportsRotationalProp(name,groupName);
                d.CategoryIndex = serializedCat; d.ItemIndex = g.Props.Count; d.Depth = depth;
                d.IsRope = string.Equals(type, "rope", StringComparison.OrdinalIgnoreCase);
                d.IsLong = string.Equals(type, "long", StringComparison.OrdinalIgnoreCase);
                d.IsFezTree = string.Equals(type, "fezTree", StringComparison.OrdinalIgnoreCase);
                d.IsMosaicPlant = string.Equals(type, "mosaicPlant", StringComparison.OrdinalIgnoreCase);
                d.CustomDepthAvailable = d.IsFezTree;

                // Editor placement defaults requested for these procedural/special families.
                // These are WORKING QUAD sizes, not dimensions inferred from hover screenshots.
                if (d.IsRope || d.IsLong)
                {
                    d.Width = 10f; d.Height = 5f; d.SizeKnown = true;
                }
                else if (d.IsMosaicPlant)
                {
                    d.Width = 8f; d.Height = 8f; d.SizeKnown = true;
                }
                else
                {
                    d.Width = 1f; d.Height = 1f; d.SizeKnown = false;
                }
                if (!string.IsNullOrEmpty(tag)) d.Tags = new string[] { tag };
                d.CanSetThickness = string.Equals(tag, "wire", StringComparison.OrdinalIgnoreCase);
                d.Colorize = string.Equals(tag, "colorize", StringComparison.OrdinalIgnoreCase);
                ApplyREXExtraPreviewMetadata(d);
                g.Props.Add(d); byName[d.Name] = d;
            }
            if (g.Props.Count > 0) Groups.Add(g);
        }

        private static void ApplyREXExtraPreviewMetadata(RexPropDefinition d)
        {
            if(d==null)return;
            string n=d.Name??string.Empty;
            if(string.Equals(n,"Wire",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,255,0,0);d.RopePreviewEvery=4;}
            else if(string.Equals(n,"Tube",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,0,0,255);d.RopePreviewEvery=2;}
            else if(string.Equals(n,"ThickWire",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,255,255,0);d.RopePreviewEvery=2;}
            else if(string.Equals(n,"RidgedTube",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,255,0,255);d.RopePreviewEvery=2;}
            else if(string.Equals(n,"Fuel Hose",StringComparison.OrdinalIgnoreCase)||string.Equals(n,"Broken Fuel Hose",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,255,150,0);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Large Chain",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,0,255,0);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Large Chain 2",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,20,205,0);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Bike Chain",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,100,100,100);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Zero-G Tube",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,0,255,0);d.RopePreviewEvery=2;}
            else if(string.Equals(n,"Zero-G Wire",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,255,0,0);d.RopePreviewEvery=2;}
            else if(string.Equals(n,"Fat Hose",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,0,100,150);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Wire Bunch",StringComparison.OrdinalIgnoreCase)||string.Equals(n,"Wire Bunch 2",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,255,100,150);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Big Big Pipe",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,50,150,210);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Ring Chain",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,100,200,0);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Christmas Wire",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,200,0,200);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Ornate Wire",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,0,200,200);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Small Chain",StringComparison.OrdinalIgnoreCase)||string.Equals(n,"Fat Chain",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,255,0,150);d.RopePreviewEvery=2;}
            else if(string.Equals(n,"Big Chain",StringComparison.OrdinalIgnoreCase)||string.Equals(n,"Chunky Chain",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,0,255,40);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Big Bike Chain",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,100,150,100);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Huge Bike Chain",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,100,200,100);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Small Vents",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,30,70,190);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Reinforced Duct",StringComparison.OrdinalIgnoreCase)){d.RopePreviewColor=Color.FromArgb(255,120,10,190);d.RopePreviewEvery=1;}
            else if(string.Equals(n,"Fez Tree",StringComparison.OrdinalIgnoreCase))d.RopePreviewColor=Color.FromArgb(255,255,0,0);
            else if(string.Equals(n,"Mosaic Plant",StringComparison.OrdinalIgnoreCase))d.RopePreviewColor=Color.FromArgb(255,0,113,53);
        }

        private int CountExtraGroupsAlreadyAdded()
        {
            // Groups already contains the regular categories plus any extra groups appended so far.
            return Math.Max(0, Groups.Count - regularSerializedCategoryCount);
        }

        private void AddTilesAsProps(REXTileDatabaseLite tileDb)
        {
            if(tileDb==null)return;int c;int page=0,pageItem=0;tileSerializedPageCount=1;
            for(c=0;c<tileDb.Categories.Count;c++)
            {
                REXTileCategoryLite tc=tileDb.Categories[c];RexPropCatalogGroup g=new RexPropCatalogGroup();g.Name=tc.Name;g.Color=tc.Color;
                int i;for(i=0;i<tc.Tiles.Count;i++)
                {
                    REXTileDefinition t=tc.Tiles[i];if(t.HasTag("notProp"))continue;
                    if(pageItem>=21){page++;pageItem=0;tileSerializedPageCount=page+1;}
                    RexPropDefinition d=new RexPropDefinition();d.Name=t.Name;d.Group=g.Name;d.GroupColor=g.Color;d.Type=t.VariationCount>1?"variedStandard":"standard";d.Width=Math.Max(1,t.Width+t.BfTiles*2);d.Height=Math.Max(1,t.Height+t.BfTiles*2);d.SizeKnown=true;d.Depth=Math.Max(0,t.LayerDepth);d.LayerCount=Math.Max(1,t.LayerCount);d.LayerDepths=new int[d.LayerCount];for(int li=0;li<d.LayerCount;li++)d.LayerDepths[li]=(t.LayerDepths!=null&&li<t.LayerDepths.Length)?t.LayerDepths[li]:li;d.VariationCount=Math.Max(1,t.VariationCount);d.RandomVariation=d.VariationCount>1;d.IsTile=true;d.Tile=t;d.SupportsRotational=SupportsRotationalProp(d.Name,d.Group);d.CategoryIndex=regularSerializedCategoryCount+page;d.ItemIndex=pageItem++;g.Props.Add(d);
                    if(!byName.ContainsKey(d.Name))byName[d.Name]=d;
                }
                if(g.Props.Count>0)TileGroups.Add(g);
            }
            if(pageItem==0&&page>0)tileSerializedPageCount=page;
        }

        private void Reindex()
        {
            // CategoryIndex/ItemIndex are Rain World serialized indices. They are assigned
            // when each database section is built, matching the editor's unified Categories list.
        }
        public bool HasPreviewSource(RexPropDefinition d, REXTileDatabaseLite tiles)
        {
            if (d == null) return false;
            if (d.IsTile && d.Tile != null) return tiles != null && tiles.HasRenderGraphicSource(d.Tile);
            if (!string.IsNullOrEmpty(FindPropFile(d.Name + ".png"))) return true;
            if (!string.IsNullOrEmpty(FindSpecialPropPreviewFile(d.Name))) return true;
            // These families have a deterministic procedural room-body fallback even without a PNG.
            return d.IsLong || d.IsRope || d.IsFezTree || d.IsMosaicPlant;
        }

        public void ClearPreviewCache()
        {
            lock(previewLock)
            {
                foreach(Image image in previewCache.Values)try{image?.Dispose();}catch{}
                foreach(Image image in hoverPreviewCache.Values)try{image?.Dispose();}catch{}
                previewCache.Clear();hoverPreviewCache.Clear();
                // Pending background loads are allowed to finish; they will be bounded again by the
                // normal tiny cache budget. Clearing the pending sets here would permit duplicate
                // loaders for the same image and create a worse transient RAM spike.
            }
        }

        public void ConfigureThumbnailCache(bool enabled,int sizeMb)
        {
            lock(previewLock)
            {
                thumbnailCacheEnabled=enabled;
                long mb=Math.Max(16,Math.Min(8192,sizeMb));
                thumbnailCacheBudgetBytes=(enabled?mb:4L)*1024L*1024L;
                TrimPreviewCachesLocked(null);
            }
        }
        private static long PreviewBytes(Image image){return image==null?0L:Math.Max(1L,(long)image.Width*(long)image.Height*4L);}
        private void TrimPreviewCachesLocked(string keepKey)
        {
            long total=0;foreach(Image image in previewCache.Values)total+=PreviewBytes(image);foreach(Image image in hoverPreviewCache.Values)total+=PreviewBytes(image);
            if(total<=thumbnailCacheBudgetBytes)return;
            foreach(string key in new List<string>(hoverPreviewCache.Keys))
            {
                if(total<=thumbnailCacheBudgetBytes)break;if(!string.IsNullOrEmpty(keepKey)&&string.Equals(key,keepKey,StringComparison.OrdinalIgnoreCase))continue;
                Image image;if(!hoverPreviewCache.TryGetValue(key,out image))continue;total-=PreviewBytes(image);hoverPreviewCache.Remove(key);try{image.Dispose();}catch{}
            }
            foreach(string key in new List<string>(previewCache.Keys))
            {
                if(total<=thumbnailCacheBudgetBytes)break;if(!string.IsNullOrEmpty(keepKey)&&string.Equals(key,keepKey,StringComparison.OrdinalIgnoreCase))continue;
                Image image;if(!previewCache.TryGetValue(key,out image))continue;total-=PreviewBytes(image);previewCache.Remove(key);try{image.Dispose();}catch{}
            }
        }

        public RexPropDefinition Find(string name){RexPropDefinition d;return byName.TryGetValue(name??string.Empty,out d)?d:null;}
        public RexPropDefinition FindSerialized(int categoryIndex,int itemIndex)
        {
            foreach(RexPropDefinition d in byName.Values)
                if(d!=null&&d.CategoryIndex==categoryIndex&&d.ItemIndex==itemIndex)return d;
            return null;
        }

        private static string PreviewKey(RexPropDefinition d, int variation, int depthWithinBand)
        {
            // The in-room PropRenderer preview is depth-sensitive in Rained. Cache the ten
            // possible offsets inside a 10-sublayer band independently; catalog hover previews
            // remain in hoverPreviewCache and keep their depth/16 PropPreview shading.
            depthWithinBand = Math.Max(0, Math.Min(9, depthWithinBand));
            return (d == null ? string.Empty : d.Name) + "#" + Math.Max(0, variation).ToString(CultureInfo.InvariantCulture) + "@" + depthWithinBand.ToString(CultureInfo.InvariantCulture);
        }
        public Image GetCachedPreview(RexPropDefinition d) { return GetCachedPreview(d, 0, 0); }
        public Image GetCachedPreview(RexPropDefinition d, int variation) { return GetCachedPreview(d, variation, 0); }
        public Image GetCachedPreview(RexPropDefinition d, int variation, int depthWithinBand)
        {
            if(d==null)return null;if(d.IsTile&&d.Tile!=null)return null;
            string key=PreviewKey(d,variation,depthWithinBand);lock(previewLock){Image i;return previewCache.TryGetValue(key,out i)?i:null;}
        }
        public void RequestPreviewAsync(RexPropDefinition d,REXTileDatabaseLite tiles,Action complete) { RequestPreviewAsync(d,tiles,0,0,complete); }
        public void RequestPreviewAsync(RexPropDefinition d,REXTileDatabaseLite tiles,int variation,Action complete) { RequestPreviewAsync(d,tiles,variation,0,complete); }
        public void RequestPreviewAsync(RexPropDefinition d,REXTileDatabaseLite tiles,int variation,int depthWithinBand,Action complete)
        {
            if(d==null)return;if(d.IsTile&&d.Tile!=null){if(tiles!=null)tiles.RequestPreviewAsync(d.Tile,complete);return;}
            variation=Math.Max(0,Math.Min(Math.Max(1,d.VariationCount)-1,variation));depthWithinBand=Math.Max(0,Math.Min(9,depthWithinBand));string key=PreviewKey(d,variation,depthWithinBand);
            lock(previewLock){if(previewCache.ContainsKey(key)||previewPending.Contains(key))return;previewPending.Add(key);}
            int requestedVariation=variation,requestedDepthWithinBand=depthWithinBand;
            ThreadPool.QueueUserWorkItem(delegate(object state){Image img=null;try{img=LoadPreviewCore(d,requestedVariation,requestedDepthWithinBand);}catch{}lock(previewLock){previewPending.Remove(key);if(img!=null&&!previewCache.ContainsKey(key)){previewCache[key]=img;TrimPreviewCachesLocked(key);}else if(img!=null)img.Dispose();}if(complete!=null)try{complete();}catch{}});
        }
        public Image GetCachedHoverPreview(RexPropDefinition d)
        {
            if(d==null||d.IsTile)return null;
            lock(previewLock){Image i;return hoverPreviewCache.TryGetValue(d.Name,out i)?i:null;}
        }
        public void RequestHoverPreviewAsync(RexPropDefinition d,REXTileDatabaseLite tiles,Action complete)
        {
            if(d==null)return;
            if(d.IsTile&&d.Tile!=null){if(tiles!=null)tiles.RequestPreviewAsync(d.Tile,complete);return;}
            string key=d.Name??string.Empty;
            lock(previewLock){if(hoverPreviewCache.ContainsKey(key)||hoverPreviewPending.Contains(key))return;hoverPreviewPending.Add(key);}
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                Image img=null;try{img=LoadHoverPreviewCore(d);}catch{}
                lock(previewLock){hoverPreviewPending.Remove(key);if(img!=null&&!hoverPreviewCache.ContainsKey(key)){hoverPreviewCache[key]=img;TrimPreviewCachesLocked(key);}else if(img!=null)img.Dispose();}
                if(complete!=null)try{complete();}catch{}
            });
        }

        // CPU implementation of the catalog prop-preview pipeline +
        // AssetGraphicsProvider.GetPropTexture + PropInit.GetPreviewRectangle.
        // No custom atlas inference, no custom crop rules, no rescaling-to-fit.
        private Image LoadHoverPreviewCore(RexPropDefinition d)
        {
            // Hover and placed props share the exact same artwork source. Depth/shading differences
            // are applied by the caller, never by swapping in a UI-only reference card.
            return LoadExactREXPropPreview(d, 0, -1);
        }

        private static Image LoadBundledSpecialHoverReference(RexPropDefinition d)
        {
            if (d == null) return null;
            string file = null;
            if (string.Equals(d.Name, "Mosaic Plant", StringComparison.OrdinalIgnoreCase)) file = "Mosaic Plant.png";
            else if (string.Equals(d.Name, "Moss Hang B", StringComparison.OrdinalIgnoreCase)) file = "Moss Hang B.png";
            else if (string.Equals(d.Name, "Moss Hang A", StringComparison.OrdinalIgnoreCase)) file = "Moss Hang A.png";
            else if (string.Equals(d.Name, "Moss Hang", StringComparison.OrdinalIgnoreCase)) file = "Moss Hang.png";
            else if (string.Equals(d.Name, "Moss Drop B", StringComparison.OrdinalIgnoreCase)) file = "Moss Drop B.png";
            else if (string.Equals(d.Name, "Moss Drop A", StringComparison.OrdinalIgnoreCase)) file = "Moss Drop A.png";
            else if (string.Equals(d.Name, "Moss Drop", StringComparison.OrdinalIgnoreCase)) file = "Moss Drop.png";
            else if (string.Equals(d.Name, "Long Barbed Wire", StringComparison.OrdinalIgnoreCase)) file = "Long Barbed Wire.png";
            else if (string.Equals(d.Name, "Stretched Wire", StringComparison.OrdinalIgnoreCase)) file = "Stretched Wire.png";
            else if (string.Equals(d.Name, "Twisted Thread", StringComparison.OrdinalIgnoreCase)) file = "Twisted Thread.png";
            else if (string.Equals(d.Name, "Big Big Pipe", StringComparison.OrdinalIgnoreCase)) file = "Big Big Pipe.png";
            else if (string.Equals(d.Name, "Ring Chain", StringComparison.OrdinalIgnoreCase)) file = "Ring Chain.png";
            else if (string.Equals(d.Name, "Christmas Wire", StringComparison.OrdinalIgnoreCase)) file = "Christmas Wire.png";
            else if (string.Equals(d.Name, "Ornate Wire", StringComparison.OrdinalIgnoreCase)) file = "Ornate Wire.png";
            else if (string.Equals(d.Name, "Small Chain", StringComparison.OrdinalIgnoreCase)) file = "Small Chain.png";
            else if (string.Equals(d.Name, "Fat Chain", StringComparison.OrdinalIgnoreCase)) file = "Fat Chain.png";
            else if (string.Equals(d.Name, "Big Chain", StringComparison.OrdinalIgnoreCase)) file = "Big Chain.png";
            else if (string.Equals(d.Name, "Chunky Chain", StringComparison.OrdinalIgnoreCase)) file = "Chunky Chain.png";
            else if (string.Equals(d.Name, "Big Bike Chain", StringComparison.OrdinalIgnoreCase)) file = "Big Bike Chain.png";
            else if (string.Equals(d.Name, "Huge Bike Chain", StringComparison.OrdinalIgnoreCase)) file = "Huge Bike Chain.png";
            else if (string.Equals(d.Name, "Small Vents", StringComparison.OrdinalIgnoreCase)) file = "Small Vents.png";
            else if (string.Equals(d.Name, "Reinforced Duct", StringComparison.OrdinalIgnoreCase)) file = "Reinforced Duct.png";
            if (string.IsNullOrEmpty(file)) return null;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] paths = new string[]
            {
                Path.Combine(baseDir, "Assets", "special-prop-previews", file),
                Path.Combine(baseDir, "..", "Assets", "special-prop-previews", file)
            };
            for (int i = 0; i < paths.Length; i++)
            {
                try
                {
                    string full = Path.GetFullPath(paths[i]);
                    if (!File.Exists(full)) continue;
                    using (Bitmap src = new Bitmap(full))
                    {
                        Bitmap copy = new Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        using (Graphics g = Graphics.FromImage(copy)) g.DrawImageUnscaled(src, 0, 0);
                        return copy;
                    }
                }
                catch { }
            }
            return null;
        }

        private Image LoadExactREXPropPreview(RexPropDefinition d, int variation, int roomDepthWithinBand)
        {
            if (d == null) return null;

            // In-room preview must use the prop artwork/body, NEVER the catalog hover card.
            // Rope/Long procedural guides are drawn later on top of this image by Rain_Editor_Xtreme.
            string path = FindPropFile(d.Name + ".png");
            bool specialFallback = false;
            if (string.IsNullOrEmpty(path))
            {
                path = FindSpecialPropPreviewFile(d.Name);
                specialFallback = !string.IsNullOrEmpty(path);
            }
            if (string.IsNullOrEmpty(path))
            {
                if (d.IsLong) return BuildLongFamilyRoomBody(d);
                if (d.IsRope) return BuildRopeFamilyRoomBody(d);
                return null;
            }

            // editor AssetGraphicsProvider.GetPropTexture() loads the image and calls
            // CropImage() before PropPreview asks PropInit.GetPreviewRectangle().
            using (Bitmap original = new Bitmap(path))
            using (Bitmap raw = CropWhiteBorder(original))
            {
                if (specialFallback)
                {
                    // Renderer cast members are already one concrete sprite, not a repeatL atlas.
                    // Do NOT let opening a special preview overwrite an explicit editor placement
                    // default such as Rope/Long 10x5 or Mosaic Plant 8x8.
                    if (!d.SizeKnown)
                    {
                        d.Width = Math.Max(1, raw.Width) / 20f;
                        d.Height = Math.Max(1, raw.Height) / 20f;
                        d.SizeKnown = true;
                    }
                    // drizzle-cast members are often stored as vertical segments. The editor
                    // representation of Rope/Long props is horizontal, so orient them before
                    // mapping into the 10x5 placement quad.
                    using (Bitmap oriented = RotateWideIfNeeded(raw))
                    {
                        Bitmap one = new Bitmap(oriented.Width, oriented.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        using (Graphics gg = Graphics.FromImage(one)) { gg.Clear(Color.Transparent); gg.DrawImageUnscaled(oriented, 0, 0); }
                        return one;
                    }
                }
                if (!d.SizeKnown)
                {
                    d.Width = Math.Max(1, raw.Width) / 20f;
                    d.Height = Math.Max(1, raw.Height) / 20f;
                    d.SizeKnown = true;
                }

                int pw = Math.Max(1, (int)Math.Round(d.Width * 20f));
                int ph = Math.Max(1, (int)Math.Round(d.Height * 20f));
                int layers = Math.Max(1, d.LayerCount);
                int vars = Math.Max(1, d.VariationCount);
                variation = Math.Max(0, Math.Min(vars - 1, variation));
                bool standard = string.Equals(d.Type, "standard", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(d.Type, "variedStandard", StringComparison.OrdinalIgnoreCase);
                int oy = standard ? 1 : 0;

                Bitmap result = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (Graphics rg = Graphics.FromImage(result))
                {
                    rg.Clear(Color.Transparent);
                    rg.CompositingMode = CompositingMode.SourceOver;
                    rg.InterpolationMode = InterpolationMode.NearestNeighbor;
                    rg.PixelOffsetMode = PixelOffsetMode.Half;

                    // editor propPreview: back layer -> front layer.
                    for (int depth = layers - 1; depth >= 0; depth--)
                    {
                        int sx = pw * variation;
                        int sy = ph * depth + oy;
                        // Catalog PropPreview uses depth/16. In-room PropRenderer instead
                        // fades by the prop's offset inside its current 10-depth band, with a
                        // decal baseline of 0.364. roomDepthWithinBand < 0 selects catalog mode.
                        float whiteFade;
                        if (roomDepthWithinBand < 0)
                        {
                            whiteFade = Math.Max(0f, Math.Min(1f, depth / 16f));
                        }
                        else
                        {
                            string typeLower=(d.Type??string.Empty).ToLowerInvariant();
                            float startFade=(typeLower=="simpledecal"||typeLower=="varieddecal")?0.364f:0f;
                            float localDepth=Math.Max(0,Math.Min(9,roomDepthWithinBand));
                            whiteFade=Math.Max(0f,Math.Min(1f,(1f-startFade)*((localDepth+depth/2f)/10f)+startFade));
                        }

                        using (Bitmap layer = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                        {
                            using (Graphics lg = Graphics.FromImage(layer))
                            {
                                lg.Clear(Color.Transparent);
                                lg.InterpolationMode = InterpolationMode.NearestNeighbor;
                                lg.PixelOffsetMode = PixelOffsetMode.Half;

                                int ix0 = Math.Max(0, sx);
                                int iy0 = Math.Max(0, sy);
                                int ix1 = Math.Min(raw.Width, sx + pw);
                                int iy1 = Math.Min(raw.Height, sy + ph);
                                if (ix1 > ix0 && iy1 > iy0)
                                {
                                    int sw = ix1 - ix0, sh = iy1 - iy0;
                                    int dx = ix0 - sx, dy = iy0 - sy;
                                    lg.DrawImage(raw,
                                        new Rectangle(dx, dy, sw, sh),
                                        new Rectangle(ix0, iy0, sw, sh),
                                        GraphicsUnit.Pixel);
                                }
                            }
                            ApplyREXHoverPropShader(layer, whiteFade);
                            rg.DrawImageUnscaled(layer, 0, 0);
                        }
                    }
                }
                return result;
            }
        }


        private static void ApplyREXHoverPropShader(Bitmap bmp,float whiteFade)
        {
            // Literal CPU equivalent of editor/glshaders/prop_fade.frag.glsl used by
            // EditorGui.AssetPreviews.PropPreview. Important: the shader PRESERVES the
            // source RGB. It does not recolor the prop to gray/orange; each sublayer is
            // only mixed toward white by v_color0.g (whiteFade). v_color0.r is used as
            // output alpha and PropPreview always supplies 255 there.
            whiteFade=Math.Max(0f,Math.Min(1f,whiteFade));
            Rectangle rect=new Rectangle(0,0,bmp.Width,bmp.Height);
            System.Drawing.Imaging.BitmapData bd=bmp.LockBits(rect,System.Drawing.Imaging.ImageLockMode.ReadWrite,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int stride=Math.Abs(bd.Stride),bytes=stride*bd.Height;byte[] px=new byte[bytes];System.Runtime.InteropServices.Marshal.Copy(bd.Scan0,px,0,bytes);
                for(int y=0;y<bd.Height;y++){int row=y*stride;for(int x=0;x<bd.Width;x++)
                {
                    int i=row+x*4;float b=px[i]/255f,g=px[i+1]/255f,r=px[i+2]/255f,a=px[i+3]/255f;
                    // GLSL: length(texelColor.rgb - vec3(1.0)) < 0.05 || alpha == 0
                    float dr=r-1f,dg=g-1f,db=b-1f;
                    if(a<=0f || (float)Math.Sqrt(dr*dr+dg*dg+db*db)<0.05f){px[i+3]=0;continue;}
                    // GLSL: color = mix(texelColor.rgb, vec3(1.0), v_color0.y)
                    r=r+(1f-r)*whiteFade;
                    g=g+(1f-g)*whiteFade;
                    b=b+(1f-b)*whiteFade;
                    px[i+2]=(byte)Math.Max(0,Math.Min(255,(int)Math.Round(r*255f)));
                    px[i+1]=(byte)Math.Max(0,Math.Min(255,(int)Math.Round(g*255f)));
                    px[i]=(byte)Math.Max(0,Math.Min(255,(int)Math.Round(b*255f)));
                    // PropPreview drawColor.r == 255, and prop_fade uses v_color0.x as alpha.
                    px[i+3]=255;
                }}
                System.Runtime.InteropServices.Marshal.Copy(px,0,bd.Scan0,bytes);
            }finally{bmp.UnlockBits(bd);}
        }

        // AssetGraphicsProvider.CropImage equivalent: Adobe Director/authoring crops
        // bordering pure-white pixels before using prop dimensions/preview rectangles.
        private static Bitmap CropWhiteBorder(Bitmap source)
        {
            // Literal AssetGraphicsProvider.CropImage semantics: inspect the decoded source
            // pixels directly. Do NOT composite it onto a transparent bitmap first, because
            // that can turn transparent-white PNG border pixels into transparent-black and
            // changes the crop bounds compared with authoring/Raylib.
            int minX=-1,minY=-1,maxX=-1,maxY=-1;
            for(int y=0;y<source.Height&&minY<0;y++)
                for(int x=0;x<source.Width;x++)
                {
                    Color c=source.GetPixel(x,y);
                    if(c.R!=255||c.G!=255||c.B!=255){minY=y;break;}
                }
            for(int x=0;x<source.Width&&minX<0;x++)
                for(int y=0;y<source.Height;y++)
                {
                    Color c=source.GetPixel(x,y);
                    if(c.R!=255||c.G!=255||c.B!=255){minX=x;break;}
                }
            for(int y=source.Height-1;y>=0&&maxY<0;y--)
                for(int x=source.Width-1;x>=0;x--)
                {
                    Color c=source.GetPixel(x,y);
                    if(c.R!=255||c.G!=255||c.B!=255){maxY=y;break;}
                }
            for(int x=source.Width-1;x>=0&&maxX<0;x--)
                for(int y=source.Height-1;y>=0;y--)
                {
                    Color c=source.GetPixel(x,y);
                    if(c.R!=255||c.G!=255||c.B!=255){maxX=x;break;}
                }
            if(minX<0||minY<0||maxX<minX||maxY<minY)
                return new Bitmap(source);
            int w=maxX-minX+1,h=maxY-minY+1;
            if(w==source.Width&&h==source.Height)
                return new Bitmap(source);
            return source.Clone(new Rectangle(minX,minY,w,h),System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }

        private static Image BuildREXMissingPropPlaceholder(RexPropDefinition d)
        {
            // The prop preview uses the bundled placeholder texture when GetPropTexture returns null.
            // Keep a neutral checker instead of borrowing a renderer-only procedural sprite.
            int w=Math.Max(20,(int)Math.Round(Math.Max(1f,d.Width)*20f));
            int h=Math.Max(20,(int)Math.Round(Math.Max(1f,d.Height)*20f));
            Bitmap b=new Bitmap(w,h,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using(Graphics g=Graphics.FromImage(b))
            {
                g.Clear(Color.Transparent);
                int cell=Math.Max(4,Math.Min(12,Math.Min(w,h)/4));
                using(Brush a=new SolidBrush(Color.FromArgb(210,70,70,70)))
                using(Brush c=new SolidBrush(Color.FromArgb(210,120,120,120)))
                {
                    for(int y=0;y<h;y+=cell)for(int x=0;x<w;x+=cell)g.FillRectangle((((x/cell)+(y/cell))&1)==0?a:c,x,y,Math.Min(cell,w-x),Math.Min(cell,h-y));
                }
                using(Pen pen=new Pen(Color.FromArgb(220,200,200,200),1f)){g.DrawRectangle(pen,0,0,w-1,h-1);g.DrawLine(pen,0,0,w-1,h-1);g.DrawLine(pen,w-1,0,0,h-1);}
            }
            return b;
        }

        private static bool IsCommunitySpecialGroup(RexPropDefinition d)
        {
            if (d == null) return false;
            string g = d.Group ?? string.Empty;
            return string.Equals(g, "Community Rope Props", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(g, "Community Long Props", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(g, "Community Procedural Plants", StringComparison.OrdinalIgnoreCase);
        }

        // Community groups must visually follow the already-working special Prop families.
        // The important part is that this is ONE family renderer selected by the same IsRope /
        // IsLong / IsMosaicPlant flags that the rest of our editor already uses -- not a new
        // renderer keyed by individual Community prop names.
        private Image BuildCommunityPreviewLikeWorkingSpecialGroups(RexPropDefinition d)
        {
            if (d == null) return null;
            if (d.IsRope) return BuildRopeFamilyCatalogPreview(d);
            if (d.IsLong) return BuildLongFamilyCatalogPreview(d);
            if (d.IsMosaicPlant) return BuildProceduralPlantFamilyCatalogPreview(d);
            return null;
        }

        private static void DrawSpecialPreviewFrame(Graphics g, int w, int h)
        {
            // The special previews already used by the editor have a thin bounds/X guide around
            // the actual generated content. Keep that same visual language for Community props.
            using (Pen frame = new Pen(Color.FromArgb(170, 150, 150, 150), 1f))
            {
                g.DrawRectangle(frame, 0, 0, Math.Max(0, w - 1), Math.Max(0, h - 1));
                g.DrawLine(frame, 1, 1, Math.Max(1, w - 2), Math.Max(1, h - 2));
                g.DrawLine(frame, Math.Max(1, w - 2), 1, 1, Math.Max(1, h - 2));
            }
        }

        private static Color PreviewInk(Color c)
        {
            // The working Rope-type thumbnails read as a dark silhouette/guide rather than the
            // loud renderer-encoding colors. Keep the metadata hue, but darken it enough to match.
            int r = Math.Max(18, c.R / 3), g = Math.Max(18, c.G / 3), b = Math.Max(18, c.B / 3);
            return Color.FromArgb(255, r, g, b);
        }

        private static void DrawSpecialPreviewName(Graphics g, int w, int h, string name)
        {
            // Match the already-working special Prop cards: the bounds/X guide stays behind and
            // the PROP NAME is drawn on top of the generated Rope/Long/Procedural content.
            // This is deliberately part of the preview bitmap so Community groups do not depend
            // on whatever text happens to be visible behind the ImGui tooltip.
            string text = (name ?? string.Empty).Trim();
            if (text.Length == 0) return;
            text = text.ToUpperInvariant();
            float px = text.Length > 20 ? 13f : (text.Length > 14 ? 16f : 20f);
            using (Font font = new Font(SystemFonts.DefaultFont.FontFamily, px, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Brush brush = new SolidBrush(Color.FromArgb(245, 0, 0, 0)))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                RectangleF box = new RectangleF(4f, 2f, Math.Max(1f, w - 8f), Math.Max(1f, h - 4f));
                g.DrawString(text, font, brush, box, sf);
            }
        }

        private Image BuildRopeFamilyCatalogPreview(RexPropDefinition d)
        {
            const int w = 200, h = 100;
            Bitmap result = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                DrawSpecialPreviewFrame(g, w, h);

                // If this Community rope has a real renderer segment bundled with our project,
                // use it as the body, but present it horizontally inside the SAME special frame.
                string cast = FindSpecialPropPreviewFile(d.Name);
                if (!string.IsNullOrEmpty(cast) && File.Exists(cast))
                {
                    using (Bitmap original = new Bitmap(cast))
                    using (Bitmap cropped = CropWhiteBorder(original))
                    using (Bitmap ink = TintSpecialCast(cropped, PreviewInk(d.RopePreviewColor)))
                    using (Bitmap oriented = RotateWideIfNeeded(ink))
                    {
                        Rectangle dest = FitCentered(oriented.Width, oriented.Height, 10, 24, w - 20, h - 48);
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(oriented, dest, 0, 0, oriented.Width, oriented.Height, GraphicsUnit.Pixel);
                    }
                    DrawSpecialPreviewName(g, w, h, d.Name);
                    return result;
                }

                Color inkColor = PreviewInk(d.RopePreviewColor);
                float y = h * .52f;
                float thickness = 3f;
                string n = d.Name ?? string.Empty;
                if (n.IndexOf("Big", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Duct", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Pipe", StringComparison.OrdinalIgnoreCase) >= 0) thickness = 5f;
                else if (n.IndexOf("Chain", StringComparison.OrdinalIgnoreCase) >= 0) thickness = 4f;
                using (Pen shadow = new Pen(Color.FromArgb(210, 15, 15, 15), thickness + 2f))
                using (Pen line = new Pen(inkColor, thickness))
                using (Brush cap = new SolidBrush(Color.FromArgb(255, 20, 20, 20)))
                {
                    g.DrawLine(shadow, 9f, y, w - 9f, y);
                    g.DrawLine(line, 9f, y, w - 9f, y);
                    g.FillRectangle(cap, 7f, y - 3f, 4f, 6f);
                    g.FillRectangle(cap, w - 11f, y - 3f, 4f, 6f);
                }
                int every = Math.Max(1, d.RopePreviewEvery);
                if (every > 1)
                {
                    using (Brush dot = new SolidBrush(inkColor))
                        for (int x = 18, i = 0; x < w - 18; x += 12, i++) if ((i % every) == 0) g.FillEllipse(dot, x - 2, y - 2, 4, 4);
                }
                DrawSpecialPreviewName(g, w, h, d.Name);
            }
            return result;
        }

        private Image BuildLongFamilyCatalogPreview(RexPropDefinition d)
        {
            const int w = 200, h = 100;
            Bitmap result = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                DrawSpecialPreviewFrame(g, w, h);

                string cast = FindSpecialPropPreviewFile(d.Name);
                if (!string.IsNullOrEmpty(cast) && File.Exists(cast))
                {
                    using (Bitmap original = new Bitmap(cast))
                    using (Bitmap cropped = CropWhiteBorder(original))
                    using (Bitmap ink = TintSpecialCast(cropped, Color.FromArgb(255, 55, 55, 60)))
                    using (Bitmap oriented = RotateWideIfNeeded(ink))
                    {
                        Rectangle dest = FitCentered(oriented.Width, oriented.Height, 10, 18, w - 20, h - 36);
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(oriented, dest, 0, 0, oriented.Width, oriented.Height, GraphicsUnit.Pixel);
                    }
                    DrawSpecialPreviewName(g, w, h, d.Name);
                    return result;
                }

                float y = h * .50f;
                using (Pen dark = new Pen(Color.FromArgb(255, 30, 30, 34), 7f))
                using (Pen light = new Pen(Color.FromArgb(255, 95, 95, 105), 3f))
                {
                    g.DrawLine(dark, 10f, y, w - 10f, y);
                    g.DrawLine(light, 10f, y, w - 10f, y);
                }
                if ((d.Name ?? string.Empty).StartsWith("Moss ", StringComparison.OrdinalIgnoreCase))
                {
                    using (Brush leaf = new SolidBrush(Color.FromArgb(225, 72, 120, 70)))
                        for (int i = 0; i < 12; i++)
                        {
                            float x = 18 + i * 14f;
                            float drop = 8f + (i % 3) * 5f;
                            g.FillEllipse(leaf, x - 4f, y + 2f, 8f, drop);
                        }
                }
                DrawSpecialPreviewName(g, w, h, d.Name);
            }
            return result;
        }

        private static Image BuildProceduralPlantFamilyCatalogPreview(RexPropDefinition d)
        {
            const int w = 160, h = 160;
            Bitmap result = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                DrawSpecialPreviewFrame(g, w, h);

                Color baseColor = d.RopePreviewColor;
                if (baseColor.A == 0) baseColor = Color.FromArgb(255, 80, 145, 95);
                Color dark = Color.FromArgb(235, Math.Max(20, baseColor.R / 2), Math.Max(20, baseColor.G / 2), Math.Max(20, baseColor.B / 2));
                Color light = Color.FromArgb(225, Math.Min(255, baseColor.R + 80), Math.Min(255, baseColor.G + 80), Math.Min(255, baseColor.B + 80));
                using (Pen trunk = new Pen(dark, 4f))
                using (Brush leafA = new SolidBrush(Color.FromArgb(225, baseColor)))
                using (Brush leafB = new SolidBrush(light))
                {
                    g.DrawBezier(trunk, 80, 148, 70, 112, 91, 67, 79, 16);
                    // Dense deterministic canopy, deliberately matching the full/bushy silhouette
                    // of the already-correct Procedural Plants preview rather than the old four-leaf fake.
                    int seed = 0;
                    string name = d.Name ?? string.Empty;
                    for (int i = 0; i < name.Length; i++) seed = unchecked(seed * 31 + name[i]);
                    Random rnd = new Random(seed);
                    for (int i = 0; i < 54; i++)
                    {
                        double a = rnd.NextDouble() * Math.PI * 2.0;
                        double rad = Math.Sqrt(rnd.NextDouble());
                        float cx = 80f + (float)(Math.Cos(a) * rad * 56.0);
                        float cy = 77f + (float)(Math.Sin(a) * rad * 58.0);
                        float ew = 11f + (float)rnd.NextDouble() * 14f;
                        float eh = 8f + (float)rnd.NextDouble() * 13f;
                        g.FillEllipse((i & 3) == 0 ? leafB : leafA, cx - ew * .5f, cy - eh * .5f, ew, eh);
                    }
                }
                DrawSpecialPreviewName(g, w, h, d.Name);
            }
            return result;
        }


        // In-room fallback artwork for procedural Rope/Long entries that have no standalone PNG.
        // This intentionally contains NO catalog frame/X/name: the procedural guide line is drawn
        // separately by the editor on top of the prop body.
        private static Image BuildRopeFamilyRoomBody(RexPropDefinition d)
        {
            const int w = 200, h = 100;
            Bitmap result = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color c = d == null ? Color.FromArgb(255, 130, 130, 145) : d.RopePreviewColor;
                if (c.A == 0) c = Color.FromArgb(255, 130, 130, 145);
                Color body = Color.FromArgb(205, c.R, c.G, c.B);
                float y = h * .5f;
                float thick = 7f;
                string n = d == null ? string.Empty : (d.Name ?? string.Empty);
                if (n.IndexOf("Wire", StringComparison.OrdinalIgnoreCase) >= 0) thick = 3f;
                else if (n.IndexOf("Chain", StringComparison.OrdinalIgnoreCase) >= 0) thick = 6f;
                else if (n.IndexOf("Pipe", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Hose", StringComparison.OrdinalIgnoreCase) >= 0) thick = 10f;
                using (Pen pen = new Pen(body, thick))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, 8f, y, w - 8f, y);
                }
            }
            return result;
        }

        private static Image BuildLongFamilyRoomBody(RexPropDefinition d)
        {
            const int w = 200, h = 100;
            Bitmap result = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                string n = d == null ? string.Empty : (d.Name ?? string.Empty);
                bool isA = n.EndsWith(" A", StringComparison.OrdinalIgnoreCase);
                bool isB = n.EndsWith(" B", StringComparison.OrdinalIgnoreCase);
                Color hi = isA ? Color.FromArgb(225, 240, 0, 240) : (isB ? Color.FromArgb(225, 35, 220, 220) : Color.FromArgb(220, 85, 85, 85));
                Color lo = Color.FromArgb(220, 35, 35, 38);
                PointF[] poly;
                if (n.StartsWith("Moss Drop", StringComparison.OrdinalIgnoreCase))
                    poly = new PointF[] { new PointF(8, 50), new PointF(192, 14), new PointF(192, 86) };
                else if (n.StartsWith("Moss Hang", StringComparison.OrdinalIgnoreCase))
                    poly = new PointF[] { new PointF(8, 50), new PointF(100, 10), new PointF(192, 50), new PointF(100, 90) };
                else
                    poly = new PointF[] { new PointF(8, 43), new PointF(192, 43), new PointF(192, 57), new PointF(8, 57) };
                using (LinearGradientBrush br = new LinearGradientBrush(new PointF(0, 0), new PointF(w, 0), lo, hi))
                    g.FillPolygon(br, poly);
            }
            return result;
        }

        private static Bitmap TintSpecialCast(Bitmap source, Color ink)
        {
            Bitmap b = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            for (int y = 0; y < source.Height; y++)
                for (int x = 0; x < source.Width; x++)
                {
                    Color c = source.GetPixel(x, y);
                    if (c.A == 0 || (c.R > 247 && c.G > 247 && c.B > 247)) { b.SetPixel(x, y, Color.Transparent); continue; }
                    int darkness = Math.Max(35, 255 - (c.R + c.G + c.B) / 3);
                    int a = Math.Max(80, Math.Min(255, c.A * darkness / 128));
                    b.SetPixel(x, y, Color.FromArgb(a, ink.R, ink.G, ink.B));
                }
            return b;
        }

        private static Bitmap RotateWideIfNeeded(Bitmap source)
        {
            Bitmap b = new Bitmap(source);
            if (b.Height > b.Width * 1.25f) b.RotateFlip(RotateFlipType.Rotate90FlipNone);
            return b;
        }

        private static Rectangle FitCentered(int sw, int sh, int x, int y, int w, int h)
        {
            if (sw <= 0 || sh <= 0) return new Rectangle(x, y, Math.Max(1, w), Math.Max(1, h));
            float scale = Math.Min(w / (float)sw, h / (float)sh);
            int dw = Math.Max(1, (int)Math.Round(sw * scale));
            int dh = Math.Max(1, (int)Math.Round(sh * scale));
            return new Rectangle(x + (w - dw) / 2, y + (h - dh) / 2, dw, dh);
        }

        // Real special-prop asset aliases restored from our own working 0.2.32 path.
        private string FindSpecialPropPreviewFile(string propName)
        {
            string[] members = null;
            if (string.Equals(propName, "Big Big Pipe", StringComparison.OrdinalIgnoreCase)) members = new string[] { "bigBigPipeGraf.png" };
            else if (string.Equals(propName, "Stretched Pipe", StringComparison.OrdinalIgnoreCase)) members = new string[] { "stretchedPipeGraf.png" };
            else if (string.Equals(propName, "Twisted Thread", StringComparison.OrdinalIgnoreCase)) members = new string[] { "twistedThreadGraf.png" };
            else if (string.Equals(propName, "Stretched Wire", StringComparison.OrdinalIgnoreCase)) members = new string[] { "stretchedWireGraf.png" };
            else if (string.Equals(propName, "Ring Chain", StringComparison.OrdinalIgnoreCase)) members = new string[] { "ringChainGraf.png", "ringChainSegment.png" };
            else if (string.Equals(propName, "Sawblade", StringComparison.OrdinalIgnoreCase) || string.Equals(propName, "Saw Blade", StringComparison.OrdinalIgnoreCase)) members = new string[] { "sawbladeGraf.png" };
            if (members == null) return string.Empty;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] dirs = new string[] { Path.Combine(baseDir, "Assets", "drizzle-cast"), Path.Combine(baseDir, "..", "Assets", "drizzle-cast") };
            for (int mi = 0; mi < members.Length; mi++)
                for (int di = 0; di < dirs.Length; di++)
                {
                    if (!Directory.Exists(dirs[di])) continue;
                    foreach (string fp in Directory.GetFiles(dirs[di], "*.png", SearchOption.TopDirectoryOnly))
                    {
                        string fn = Path.GetFileName(fp);
                        int a = fn.IndexOf('_'); int b = a < 0 ? -1 : fn.IndexOf('_', a + 1);
                        string member = b >= 0 && b + 1 < fn.Length ? fn.Substring(b + 1) : fn;
                        if (string.Equals(member, members[mi], StringComparison.OrdinalIgnoreCase)) return fp;
                    }
                }
            return string.Empty;
        }

        public Image GetPreview(RexPropDefinition d,REXTileDatabaseLite tiles) { return GetPreview(d,tiles,0,0); }
        public Image GetPreview(RexPropDefinition d,REXTileDatabaseLite tiles,int variation) { return GetPreview(d,tiles,variation,0); }
        public Image GetPreview(RexPropDefinition d,REXTileDatabaseLite tiles,int variation,int depthWithinBand)
        {
            if(d==null)return null;if(d.IsTile&&d.Tile!=null)return tiles==null?null:tiles.GetTileAsPropPreview(d.Tile,variation);
            variation=Math.Max(0,Math.Min(Math.Max(1,d.VariationCount)-1,variation));depthWithinBand=Math.Max(0,Math.Min(9,depthWithinBand));Image c=GetCachedPreview(d,variation,depthWithinBand);if(c!=null)return c;
            Image img=LoadPreviewCore(d,variation,depthWithinBand);string key=PreviewKey(d,variation,depthWithinBand);if(img!=null)lock(previewLock){Image old;if(previewCache.TryGetValue(key,out old)){img.Dispose();return old;}previewCache[key]=img;TrimPreviewCachesLocked(key);}return img;
        }
        private Image LoadPreviewCore(RexPropDefinition d,int variation,int depthWithinBand)
        {
            if(d==null)return null;

            // Exact special reference art has no authored repeatL atlas to split into layers.
            // Keep it as one sprite; normal props below use Rained's actual in-room depth fade.
            Image exactSpecialPreview = LoadBundledSpecialHoverReference(d);
            if (exactSpecialPreview != null) return exactSpecialPreview;

            return LoadExactREXPropPreview(d,variation,depthWithinBand);
        }

        private string FindPropFile(string file)
        {
            if(!string.IsNullOrEmpty(DataRoot))
            {
                string p=Path.Combine(DataRoot,"Props",file);if(File.Exists(p))return p;
                try{string dir=Path.Combine(DataRoot,"Props");if(Directory.Exists(dir)){string[] f=Directory.GetFiles(dir,"*.png",SearchOption.AllDirectories);int i;for(i=0;i<f.Length;i++)if(string.Equals(Path.GetFileName(f[i]),file,StringComparison.OrdinalIgnoreCase))return f[i];}}catch{}
            }
            // editor also scans its bundled assets/drizzle-cast directory. Entries are named
            // Library_ID_memberName; the lookup key is the member name after the second underscore.
            // This is required by several legacy/special prop graphics.
            try
            {
                string baseDir=AppDomain.CurrentDomain.BaseDirectory;
                string[] castDirs=new string[]{Path.Combine(baseDir,"Assets","drizzle-cast"),Path.Combine(baseDir,"..","Assets","drizzle-cast")};
                for(int cd=0;cd<castDirs.Length;cd++)if(Directory.Exists(castDirs[cd]))
                {
                    string wanted=Path.GetFileName(file);
                    foreach(string fp in Directory.GetFiles(castDirs[cd],"*",SearchOption.TopDirectoryOnly))
                    {
                        string fn=Path.GetFileName(fp);int a=fn.IndexOf('_');int b=a<0?-1:fn.IndexOf('_',a+1);string member=b>=0&&b+1<fn.Length?fn.Substring(b+1):fn;
                        if(string.Equals(member,wanted,StringComparison.OrdinalIgnoreCase))return fp;
                    }
                }
            }catch{}
            return string.Empty;
        }
    }


    internal sealed class RexPropUndoData
    {
        public List<RexPropData> Before;
        public List<RexPropData> After;
        public int SelectedBefore = -1;
        public int SelectedAfter = -1;
    }

    internal static class RexPropsText
    {
        public static List<RexPropData> ParseLine(string line,RexPropCatalog catalog)
        {
            List<RexPropData> result=new List<RexPropData>();if(string.IsNullOrEmpty(line))return result;
            int key=line.IndexOf("#props",StringComparison.OrdinalIgnoreCase);if(key<0)return result;int list=line.IndexOf('[',key);if(list<0)return result;int end=FindMatch(line,list,'[',']');if(end<0)return result;
            List<string> entries=TopLevelEntries(line,list+1,end);int i;for(i=0;i<entries.Count;i++){RexPropData p=ParseEntry(entries[i],catalog);if(p!=null)result.Add(p);}return result;
        }

        private static RexPropData ParseEntry(string s,RexPropCatalog catalog)
        {
            List<string> parts=SplitTopLevel(s.Trim().TrimStart('[').TrimEnd(']'));if(parts.Count<5)return null;
            int depth=SafeInt(parts[0],0);string name=Unquote(parts[1]);
            Match cat=Regex.Match(parts[2],"point\\(\\s*(-?\\d+)\\s*,\\s*(-?\\d+)\\s*\\)",RegexOptions.IgnoreCase);
            int serializedCategory=cat.Success?SafeInt(cat.Groups[1].Value,1)-1:-1;
            int serializedItem=cat.Success?SafeInt(cat.Groups[2].Value,1)-1:-1;
            RexPropDefinition def=catalog==null?null:catalog.Find(name);
            if(def==null&&catalog!=null&&serializedCategory>=0&&serializedItem>=0)def=catalog.FindSerialized(serializedCategory,serializedItem);
            bool unknownDefinition=def==null;
            if(def==null){def=new RexPropDefinition();def.Name=name;def.Group="Unknown";def.Width=2;def.Height=2;}
            RexPropData p=new RexPropData();p.Name=name;p.Definition=def;p.DepthOffset=-depth;p.RawEntry=s;
            if(cat.Success){p.CategoryIndex=serializedCategory;p.ItemIndex=serializedItem;}else{p.CategoryIndex=def.CategoryIndex;p.ItemIndex=def.ItemIndex;}
            MatchCollection pts=Regex.Matches(parts[3],"point\\(\\s*([-+0-9.eE]+)\\s*,\\s*([-+0-9.eE]+)\\s*\\)",RegexOptions.IgnoreCase);int i;for(i=0;i<Math.Min(4,pts.Count);i++)p.Quad[i]=new PointF(SafeFloat(pts[i].Groups[1].Value,0)/16f,SafeFloat(pts[i].Groups[2].Value,0)/16f);
            if(pts.Count<4)SetDefaultQuad(p,0,0,def.Width,def.Height);
            string more=parts[4];string settings=FindPropertyBlock(more,"settings");
            p.RenderOrder=FindInt(settings,"renderorder",0);p.Seed=FindInt(settings,"seed",0);p.RenderTime=FindInt(settings,"renderTime",0)==1?RexPropRenderTime.PostEffects:RexPropRenderTime.PreEffects;p.CustomDepth=FindInt(settings,"customDepth",0);p.CustomColor=FindInt(settings,"color",0);p.Variation=Math.Max(0,FindInt(settings,"variation",1)-1);p.ApplyColor=FindInt(settings,"applyColor",0)!=0;p.RopeRelease=Math.Max(0,Math.Min(2,FindInt(settings,"release",0)));p.RopeThickness=FindFloat(settings,"thickness",2f);p.LeafDensity=FindFloat(settings,"leafDensity",1f);p.EffectColor=FindInt(settings,"effectColor",0);p.MosaicEffectColor=FindQuoted(settings,"effectColor","Color2");p.MosaicColorIntensity=FindQuoted(settings,"colorIntensity","Medium");p.MosaicHasFlowers=FindInt(settings,"hasFlowers",0)!=0;p.MosaicFlowerColor=FindQuoted(settings,"flowerColor","Color1");p.Rotational=FindInt(settings,"rveRotational",0)!=0;p.RotationSpin=FindFloat(settings,"rveRotationSpin",90f);p.SpinAfter=Math.Max(0f,Math.Min(100f,FindFloat(settings,"rveSpinAfter",0f)));p.StopAfter=Math.Max(0f,Math.Min(100f,FindFloat(settings,"rveStopAfter",0f)));p.PreviewSpin=FindInt(settings,"rvePreviewSpin",0)!=0;if(def==null||!def.SupportsRotational){p.Rotational=false;p.PreviewSpin=false;}if(p.PreviewSpin)p.PreviewSpinStartTicks=DateTime.UtcNow.Ticks;
            string rope=FindPropertyBlock(more,"points");if(!string.IsNullOrEmpty(rope)){MatchCollection rp=Regex.Matches(rope,"point\\(\\s*([-+0-9.eE]+)\\s*,\\s*([-+0-9.eE]+)\\s*\\)",RegexOptions.IgnoreCase);for(i=0;i<rp.Count;i++)p.RopePoints.Add(new PointF(SafeFloat(rp[i].Groups[1].Value,0)/20f,SafeFloat(rp[i].Groups[2].Value,0)/20f));}
            // 0.3.463: an unknown/legacy rope can still be identified by its serialized rope-only
            // properties. Stock Drizzle dispatches by PropInit type, so dropping #points merely
            // because our catalog missed the name creates a valid-looking TXT that crashes renderRope.
            if(unknownDefinition&&(!string.IsNullOrEmpty(rope)||Regex.IsMatch(settings,"#(?:release|thickness)\\s*:",RegexOptions.IgnoreCase)))
            {
                def.IsRope=true;def.Type="rope";def.CanSetThickness=Regex.IsMatch(settings,"#thickness\\s*:",RegexOptions.IgnoreCase);
                def.Width=10f;def.Height=5f;def.SizeKnown=true;
            }
            if(def.IsRope){EnsureRopePoints(p);p.RopeZeroG=(p.Name??string.Empty).IndexOf("Zero-G",StringComparison.OrdinalIgnoreCase)>=0;}
            string tree=FindPropertyBlock(more,"treeParameters");if(!string.IsNullOrEmpty(tree)){Match tm=Regex.Match(tree,"#trunkPos\\s*:\\s*point\\(\\s*([-+0-9.eE]+)\\s*,\\s*([-+0-9.eE]+)\\s*\\)",RegexOptions.IgnoreCase);if(tm.Success)p.TrunkPosition=new PointF(SafeFloat(tm.Groups[1].Value,0)/20f,SafeFloat(tm.Groups[2].Value,0)/20f);p.TrunkAngle=FindFloat(tree,"trunkAngle",0f);}
            return p;
        }

        public static RexPropData Create(RexPropDefinition d,float cx,float cy,int seed)
        {
            RexPropData p=new RexPropData();p.Name=d.Name;p.Definition=d;p.CategoryIndex=d.CategoryIndex;p.ItemIndex=d.ItemIndex;p.DepthOffset=0;p.RenderOrder=0;p.Seed=seed;p.CustomDepth=Math.Max(0,d.Depth);p.Variation=d.RandomVariation&&d.VariationCount>1?Math.Abs(seed)%d.VariationCount:0;p.ApplyColor=d.Colorize;p.RopeThickness=2f;SetDefaultQuad(p,cx,cy,d.Width,d.Height);
            if(d.IsRope){p.RopePoints.Add(new PointF(cx-d.Width*.5f,cy));p.RopePoints.Add(new PointF(cx+d.Width*.5f,cy));p.RopeZeroG=(d.Name??string.Empty).IndexOf("Zero-G",StringComparison.OrdinalIgnoreCase)>=0;}
            if(d.IsFezTree)p.TrunkPosition=new PointF(cx,cy+d.Height*.5f);
            return p;
        }
        private static void SetDefaultQuad(RexPropData p,float cx,float cy,float w,float h){float hw=w*.5f,hh=h*.5f;p.Quad[0]=new PointF(cx-hw,cy-hh);p.Quad[1]=new PointF(cx+hw,cy-hh);p.Quad[2]=new PointF(cx+hw,cy+hh);p.Quad[3]=new PointF(cx-hw,cy+hh);}

        // Stock renderProps.renderRope immediately reads points[1] and points[2].
        // Keep the authoring contract valid even for legacy/corrupt REX entries.
        private static void EnsureRopePoints(RexPropData p)
        {
            if(p==null||p.Definition==null||!p.Definition.IsRope)return;
            PointF left=new PointF((p.Quad[0].X+p.Quad[3].X)*.5f,(p.Quad[0].Y+p.Quad[3].Y)*.5f);
            PointF right=new PointF((p.Quad[1].X+p.Quad[2].X)*.5f,(p.Quad[1].Y+p.Quad[2].Y)*.5f);
            if(p.RopePoints.Count==0)
            {
                p.RopePoints.Add(left);
                p.RopePoints.Add(right);
                return;
            }
            if(p.RopePoints.Count==1)
            {
                PointF first=p.RopePoints[0];
                float dl=(first.X-left.X)*(first.X-left.X)+(first.Y-left.Y)*(first.Y-left.Y);
                float dr=(first.X-right.X)*(first.X-right.X)+(first.Y-right.Y)*(first.Y-right.Y);
                PointF second=dl<=dr?right:left;
                if(Math.Abs(second.X-first.X)<0.0001f&&Math.Abs(second.Y-first.Y)<0.0001f)
                    second=new PointF(first.X+0.05f,first.Y);
                p.RopePoints.Add(second);
            }
        }

        public static string SerializeLine(List<RexPropData> props,int workLayer)
        {
            StringBuilder b=new StringBuilder();b.Append("[#props: [");int i;for(i=0;i<props.Count;i++){if(i>0)b.Append(", ");AppendProp(b,props[i]);}
            b.Append("], #lastKeys: [#w: 0, #a: 0, #s: 0, #d: 0, #L: 0, #n: 0, #m1: 0, #m2: 0, #c: 0, #z: 0], #Keys: [#w: 0, #a: 0, #s: 0, #d: 0, #L: 0, #n: 0, #m1: 0, #m2: 0, #c: 0, #z: 0], #workLayer: ").Append(workLayer+1).Append(", #lstMsPs: point(0, 0), #pmPos: point(1, 1), #pmSavPosL: [], #propRotation: 0, #propStretchX: 1, #propStretchY: 1, #propFlipX: 1, #propFlipY: 1, #depth: 0, #color: 0]");return b.ToString();
        }
        private static void AppendProp(StringBuilder b,RexPropData p)
        {
            if(p!=null&&p.Definition!=null&&p.Definition.IsRope)EnsureRopePoints(p);
            RexPropDefinition d=p.Definition??new RexPropDefinition();b.Append('[').Append((-p.DepthOffset).ToString(CultureInfo.InvariantCulture)).Append(", \"").Append(Escape(p.Name)).Append("\", point(").Append((p.CategoryIndex+1).ToString(CultureInfo.InvariantCulture)).Append(", ").Append((p.ItemIndex+1).ToString(CultureInfo.InvariantCulture)).Append("), [");int i;for(i=0;i<4;i++){if(i>0)b.Append(", ");b.Append("point(").Append((p.Quad[i].X*16f).ToString("0.0000",CultureInfo.InvariantCulture)).Append(", ").Append((p.Quad[i].Y*16f).ToString("0.0000",CultureInfo.InvariantCulture)).Append(')');}
            b.Append("], [#settings: [#renderorder: ").Append(p.RenderOrder).Append(", #seed: ").Append(p.Seed).Append(", #renderTime: ").Append(p.RenderTime==RexPropRenderTime.PostEffects?1:0);
            if(d.CustomDepthAvailable)b.Append(", #customDepth: ").Append(p.CustomDepth);if(d.CustomColorAvailable)b.Append(", #color: ").Append(p.CustomColor);if(d.VariationCount>1)b.Append(", #variation: ").Append(p.Variation+1);if(d.Colorize)b.Append(", #applyColor: ").Append(p.ApplyColor?1:0);
            if(d.IsFezTree)b.Append(", #leafDensity: ").Append(p.LeafDensity.ToString("0.0000",CultureInfo.InvariantCulture)).Append(", #effectColor: ").Append(p.EffectColor);
            if(d.IsMosaicPlant)b.Append(", #effectColor: \"").Append(Escape(p.MosaicEffectColor)).Append("\", #colorIntensity: \"").Append(Escape(p.MosaicColorIntensity)).Append("\", #hasFlowers: ").Append(p.MosaicHasFlowers?1:0).Append(", #flowerColor: \"").Append(Escape(p.MosaicFlowerColor)).Append('"');
            if(d.IsRope){b.Append(", #release: ").Append(p.RopeRelease);if(d.CanSetThickness)b.Append(", #thickness: ").Append(p.RopeThickness.ToString("0.0000",CultureInfo.InvariantCulture));}
            if(p.Rotational || p.PreviewSpin){b.Append(", #rveRotational: ").Append(p.Rotational?1:0).Append(", #rveRotationSpin: ").Append(p.RotationSpin.ToString("0.0000",CultureInfo.InvariantCulture)).Append(", #rveSpinAfter: ").Append(p.SpinAfter.ToString("0.0000",CultureInfo.InvariantCulture)).Append(", #rveStopAfter: ").Append(p.StopAfter.ToString("0.0000",CultureInfo.InvariantCulture)).Append(", #rvePreviewSpin: ").Append(p.PreviewSpin?1:0);}
            b.Append(']');
            if(d.IsRope){b.Append(", #points: [");for(i=0;i<p.RopePoints.Count;i++){if(i>0)b.Append(", ");b.Append("point(").Append((p.RopePoints[i].X*20f).ToString("0.0000",CultureInfo.InvariantCulture)).Append(", ").Append((p.RopePoints[i].Y*20f).ToString("0.0000",CultureInfo.InvariantCulture)).Append(')');}b.Append(']');}
            if(d.IsFezTree){b.Append(", #treeParameters: [#trunkPos: point(").Append((p.TrunkPosition.X*20f).ToString("0.0000",CultureInfo.InvariantCulture)).Append(", ").Append((p.TrunkPosition.Y*20f).ToString("0.0000",CultureInfo.InvariantCulture)).Append("), #trunkAngle: ").Append(p.TrunkAngle.ToString("0.0000",CultureInfo.InvariantCulture)).Append(']');}
            b.Append("]]" );
        }

        private static List<string> TopLevelEntries(string s,int start,int end){List<string> r=new List<string>();int i=start;while(i<end){while(i<end&&(char.IsWhiteSpace(s[i])||s[i]==','))i++;if(i>=end)break;if(s[i]!='['){i++;continue;}int e=FindMatch(s,i,'[',']');if(e<0||e>end)break;r.Add(s.Substring(i,e-i+1));i=e+1;}return r;}
        private static List<string> SplitTopLevel(string s){List<string> r=new List<string>();int depthB=0,depthP=0,start=0;bool str=false,esc=false;int i;for(i=0;i<s.Length;i++){char c=s[i];if(str){if(esc)esc=false;else if(c=='\\')esc=true;else if(c=='"')str=false;continue;}if(c=='"'){str=true;continue;}if(c=='[')depthB++;else if(c==']')depthB--;else if(c=='(')depthP++;else if(c==')')depthP--;else if(c==','&&depthB==0&&depthP==0){r.Add(s.Substring(start,i-start).Trim());start=i+1;}}r.Add(s.Substring(start).Trim());return r;}
        private static int FindMatch(string s,int start,char open,char close){int d=0;bool str=false,esc=false;int i;for(i=start;i<s.Length;i++){char c=s[i];if(str){if(esc)esc=false;else if(c=='\\')esc=true;else if(c=='"')str=false;continue;}if(c=='"'){str=true;continue;}if(c==open)d++;else if(c==close){d--;if(d==0)return i;}}return -1;}
        private static string FindPropertyBlock(string s,string key){int k=s.IndexOf("#"+key,StringComparison.OrdinalIgnoreCase);if(k<0)return string.Empty;int colon=s.IndexOf(':',k);if(colon<0)return string.Empty;int open=s.IndexOf('[',colon);if(open<0)return string.Empty;int close=FindMatch(s,open,'[',']');return close<0?string.Empty:s.Substring(open,close-open+1);}
        private static int FindInt(string s,string key,int f){Match m=Regex.Match(s,"#"+Regex.Escape(key)+"\\s*:\\s*(-?\\d+)",RegexOptions.IgnoreCase);return m.Success?SafeInt(m.Groups[1].Value,f):f;}
        private static float FindFloat(string s,string key,float f){Match m=Regex.Match(s,"#"+Regex.Escape(key)+"\\s*:\\s*([-+0-9.eE]+)",RegexOptions.IgnoreCase);return m.Success?SafeFloat(m.Groups[1].Value,f):f;}
        private static string FindQuoted(string s,string key,string f){Match m=Regex.Match(s,"#"+Regex.Escape(key)+"\\s*:\\s*\"([^\"]*)\"",RegexOptions.IgnoreCase);return m.Success?m.Groups[1].Value:f;}
        private static int SafeInt(string s,int f){int v;return int.TryParse(s,NumberStyles.Integer,CultureInfo.InvariantCulture,out v)?v:f;}private static float SafeFloat(string s,float f){float v;return float.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out v)?v:f;}
        private static string Unquote(string s){s=s.Trim();if(s.Length>=2&&s[0]=='"'&&s[s.Length-1]=='"')return s.Substring(1,s.Length-2).Replace("\\\"","\"").Replace("\\\\","\\");return s;}
        private static string Escape(string s){return(s??string.Empty).Replace("\\","\\\\").Replace("\"","\\\"");}
    }
}
