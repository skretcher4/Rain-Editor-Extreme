using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Rain_Editor_Xtreme
{
    // Ports of the non-tab Rained authoring features requested for REX.  This file deliberately
    // extends the existing single-document MainForm; it does not introduce Rained's browser-like tabs.
    internal sealed partial class MainForm
    {
        private REXAutotileDefinitionLite SelectedAutotileDefinition
        {
            get
            {
                if (AutotileCatalog == null || string.IsNullOrWhiteSpace(selectedAutotileName)) return null;
                foreach (REXAutotileCategoryLite cat in AutotileCatalog.Categories)
                    foreach (REXAutotileDefinitionLite item in cat.Items)
                        if (string.Equals(item.Name, selectedAutotileName, StringComparison.OrdinalIgnoreCase)) return item;
                return null;
            }
        }

        public bool SelectedAutotileIsRect => string.Equals(SelectedAutotileDefinition?.Type, "rect", StringComparison.OrdinalIgnoreCase);
        public string ImGuiSelectedAutotileName => SelectedAutotileDefinition?.Name ?? string.Empty;
        public string ImGuiSelectedAutotileBuiltin => SelectedAutotileDefinition?.Builtin ?? string.Empty;
        public bool ImGuiGetAutotileBool(string key, bool fallback)
        {
            REXAutotileDefinitionLite d = SelectedAutotileDefinition; return d == null ? fallback : d.GetBool(key, fallback);
        }
        public void ImGuiSetAutotileBool(string key, bool value)
        {
            REXAutotileDefinitionLite d = SelectedAutotileDefinition; if (d != null) d.Values[key] = value ? "true" : "false";
        }
        public int ImGuiGetAutotileInt(string key, int fallback)
        {
            REXAutotileDefinitionLite d = SelectedAutotileDefinition; if (d == null) return fallback;
            int v; return int.TryParse(d.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
        public void ImGuiSetAutotileInt(string key, int value)
        {
            REXAutotileDefinitionLite d = SelectedAutotileDefinition; if (d != null) d.Values[key] = value.ToString(CultureInfo.InvariantCulture);
        }
        public bool ImGuiAutotileHasValue(string key)
        {
            REXAutotileDefinitionLite d = SelectedAutotileDefinition;
            return d != null && !string.IsNullOrWhiteSpace(key) && d.Values.ContainsKey(key);
        }

        // Match Rained's requiredTiles gate: an autotile whose component tiles are not
        // installed must not present itself as usable.  This is especially important for
        // community/autoload autotiles (for example Alt Grate) whose Lua script can exist
        // even when the matching graphics pack is not installed.
        private bool ImGuiAutotileAvailable(REXAutotileDefinitionLite d, out string reason)
        {
            reason = string.Empty;
            if (d == null || TileDatabase == null) { reason = "Tile database unavailable"; return false; }
            List<string> required = new List<string>();
            Action<string> add = name => { if (!string.IsNullOrWhiteSpace(name) && !required.Contains(name, StringComparer.OrdinalIgnoreCase)) required.Add(name); };
            string builtin=(d.Builtin??string.Empty).Trim().ToLowerInvariant();
            if (builtin == "crossbeam-a" || builtin == "crossbeam-b" || builtin == "crossbeam-x")
            {
                foreach(string n in new[]{"Cross Beam A","Cross Beam B","Cross Beam A Distant","Cross Beam B Distant","Cross Beam Intersection",
                    "Cross Beam Secured NW","Cross Beam Secured NE","Cross Beam Secured SE","Cross Beam Secured SW",
                    "Cross Beam Secured NW Distant","Cross Beam Secured NE Distant","Cross Beam Secured SE Distant","Cross Beam Secured SW Distant"}) add(n);
            }
            else if (builtin == "pattern-altgrate" || builtin == "pattern-sugrate" || builtin == "pattern-supattern")
            {
                string prefix=builtin=="pattern-altgrate"?"AltGrate":builtin=="pattern-sugrate"?"SUGrate":"SUPattern";
                foreach(string suffix in new[]{"A","B1","B2","B3","B4","C1","C2","E1","E2","F1","F2","F3","F4","G1","G2","I","J1","J2","J3","J4"}) add(prefix+suffix);
                foreach(string n in new[]{"Block Corner NW","Block Corner NE","Block Corner SE","Block Corner SW","Block Edge N","Block Edge E","Block Edge S","Block Edge W"}) add(n);
            }
            else if (builtin == "ventbox")
            {
                foreach(string n in new[]{"Ventbox","Ventbox N","Ventbox E","Ventbox S","Ventbox W","Ventbox NW","Ventbox NE","Ventbox SE","Ventbox SW"}) add(n);
            }
            else if (builtin == "fence")
            {
                foreach(string n in new[]{"fence","fenceExtended","fence with pole","fence top end","fence with pole top end","barbed wire","barbed wire pole","barbed wire 2","barbed wire pole 2"}) add(n);
            }
            else if (builtin == "wall-wires")
            {
                foreach(string n in new[]{"WallWires Horizontal A","WallWires Horizontal B","WallWires Vertical A","WallWires Vertical B",
                    "WallWires NE","WallWires SE","WallWires SW","WallWires NW","WallWires Square NE","WallWires Square SE","WallWires Square SW","WallWires Square NW",
                    "WallWires X Section","WallWires T Section N","WallWires T Section E","WallWires T Section S","WallWires T Section W",
                    "WallWires End N","WallWires End E","WallWires End S","WallWires End W"}) add(n);
            }
            else
            {
                foreach(string key in new[]{"ld","lu","rd","ru","vertical","horizontal"}) add(d.Get(key));
                if(d.GetBool("allowJunctions",false)) foreach(string key in new[]{"tr","tu","tl","td","x"}) add(d.Get(key));
                if(d.GetBool("placeCaps",false)) foreach(string key in new[]{"capRight","capUp","capLeft","capDown"}) add(d.Get(key));
            }
            List<string> missing=new List<string>();
            foreach(string name in required) if(TileDatabase.GetTile(name)==null) missing.Add(name);
            if(missing.Count==0)return true;
            reason="Missing required tile"+(missing.Count==1?": ":"s: ")+string.Join(", ",missing.Take(4))+(missing.Count>4?" ...":"");
            return false;
        }

        private sealed class RexPathTable
        {
            public string LD, LU, RD, RU, Vertical, Horizontal, TR, TU, TL, TD, X, CapRight, CapUp, CapLeft, CapDown;
            public bool AllowJunctions, PlaceCaps;
        }
        [Flags] private enum RexPathDirs { None=0, Right=1, Up=2, Left=4, Down=8 }

        private void PlaceSelectedAutotilePathLegacy(IReadOnlyList<Point> input)
        {
            REXAutotileDefinitionLite d = SelectedAutotileDefinition;
            if (d == null || Document == null || TileDatabase == null || input == null || input.Count == 0) return;
            Document.EnsureTilesLoaded();
            List<Point> points = BuildAutotileManhattanPath(input);
            if (points.Count == 0) return;

            RexPathTable table;
            bool wallWires = string.Equals(d.Builtin, "wall-wires", StringComparison.OrdinalIgnoreCase);
            if (wallWires)
            {
                bool square = d.GetBool("square", false);
                table = new RexPathTable {
                    LD=square?"WallWires Square SW":"WallWires SW", LU=square?"WallWires Square NW":"WallWires NW",
                    RD=square?"WallWires Square SE":"WallWires SE", RU=square?"WallWires Square NE":"WallWires NE",
                    Vertical="WallWires Vertical A", Horizontal="WallWires Horizontal A",
                    TR="WallWires T Section E", TU="WallWires T Section N", TL="WallWires T Section W", TD="WallWires T Section S", X="WallWires X Section",
                    CapRight="WallWires End E", CapUp="WallWires End N", CapLeft="WallWires End W", CapDown="WallWires End S",
                    AllowJunctions=d.GetBool("junctions",true), PlaceCaps=d.GetBool("cap",false)
                };
            }
            else
            {
                table = new RexPathTable {
                    LD=d.Get("ld"), LU=d.Get("lu"), RD=d.Get("rd"), RU=d.Get("ru"), Vertical=d.Get("vertical"), Horizontal=d.Get("horizontal"),
                    TR=d.Get("tr"), TU=d.Get("tu"), TL=d.Get("tl"), TD=d.Get("td"), X=d.Get("x"),
                    CapRight=d.Get("capRight"), CapUp=d.Get("capUp"), CapLeft=d.Get("capLeft"), CapDown=d.Get("capDown"),
                    AllowJunctions=d.GetBool("allowJunctions", d.GetBool("placeJunctions", false)), PlaceCaps=d.GetBool("placeCaps", false)
                };
            }
            if (string.IsNullOrWhiteSpace(table.LD) || string.IsNullOrWhiteSpace(table.LU) || string.IsNullOrWhiteSpace(table.RD) || string.IsNullOrWhiteSpace(table.RU) ||
                string.IsNullOrWhiteSpace(table.Vertical) || string.IsNullOrWhiteSpace(table.Horizontal))
            { statusLabel.Text = "Autotile is missing its path tile table"; return; }

            int pathWidth=Math.Clamp(ImGuiGetAutotileInt("width",1),1,16);
            List<List<Point>> lanes=pathWidth<=1?new List<List<Point>>{points}:BuildParallelAutotileLanes(points,pathWidth);
            HashSet<Point> allLanePoints=new HashSet<Point>(lanes.Where(x=>x!=null).SelectMany(x=>x));
            Dictionary<Point,RexPathDirs> existingAt=new Dictionary<Point,RexPathDirs>();
            if(table.AllowJunctions)foreach(Point pt in allLanePoints)existingAt[pt]=DirsFromExistingAt(pt.X,pt.Y,WorkLayer,table);
            HashSet<Point> placedPoints=new HashSet<Point>();
            foreach(List<Point> lane in lanes)
            {
                if(lane==null||lane.Count==0)continue;HashSet<Point> set=new HashSet<Point>(lane);
                foreach (Point pt in lane)
                {
                    if (pt.X < 0 || pt.Y < 0 || pt.X >= Document.Width || pt.Y >= Document.Height) continue;
                    RexPathDirs dirs = DirsFromSet(set, pt);
                    if (table.AllowJunctions)
                    {
                        if(existingAt.TryGetValue(pt,out RexPathDirs oldDirs))dirs|=oldDirs;
                        // Width lanes are authored as parallel paths. Only merge into neighbours
                        // outside the new footprint; otherwise adjacent lanes would become T/X junctions.
                        if(!allLanePoints.Contains(new Point(pt.X+1,pt.Y)))dirs=JoinExistingNeighbor(pt,WorkLayer,table,RexPathDirs.Right,1,0,dirs);
                        if(!allLanePoints.Contains(new Point(pt.X,pt.Y-1)))dirs=JoinExistingNeighbor(pt,WorkLayer,table,RexPathDirs.Up,0,-1,dirs);
                        if(!allLanePoints.Contains(new Point(pt.X-1,pt.Y)))dirs=JoinExistingNeighbor(pt,WorkLayer,table,RexPathDirs.Left,-1,0,dirs);
                        if(!allLanePoints.Contains(new Point(pt.X,pt.Y+1)))dirs=JoinExistingNeighbor(pt,WorkLayer,table,RexPathDirs.Down,0,1,dirs);
                    }
                    string tile = TileForDirs(table, dirs);
                    if (!string.IsNullOrWhiteSpace(tile)){ReplaceAutotileTile(tile, pt.X, pt.Y, WorkLayer);placedPoints.Add(pt);}
                }
            }

            if (wallWires&&placedPoints.Count>0)
            {
                int altChance = Math.Clamp(ImGuiGetAutotileInt("altChance",4),1,20);
                Point seedPoint=placedPoints.First();Random rng = new Random(unchecked(Document.TileSeed * 397 ^ placedPoints.Count * 31 ^ seedPoint.X * 17 ^ seedPoint.Y));
                foreach (Point pt in placedPoints)
                {
                    if (rng.Next(altChance) != 0) continue;
                    string name = TileHeadNameAt(pt.X, pt.Y, WorkLayer);
                    if (string.Equals(name,"WallWires Horizontal A",StringComparison.OrdinalIgnoreCase)) ReplaceAutotileTile("WallWires Horizontal B",pt.X,pt.Y,WorkLayer);
                    else if (string.Equals(name,"WallWires Vertical A",StringComparison.OrdinalIgnoreCase)) ReplaceAutotileTile("WallWires Vertical B",pt.X,pt.Y,WorkLayer);
                }
            }
            statusLabel.Text = "Autotile: " + d.Name;
        }

        private static List<Point> BuildAutotileManhattanPath(IReadOnlyList<Point> input)
        {
            List<Point> output = new List<Point>();
            if (input == null || input.Count == 0) return output;
            Point cur = input[0]; output.Add(cur);
            for (int i=1;i<input.Count;i++)
            {
                Point target=input[i];
                while(cur.X!=target.X){cur=new Point(cur.X+Math.Sign(target.X-cur.X),cur.Y);if(output.Count<2||output[output.Count-2]!=cur)output.Add(cur);else output.RemoveAt(output.Count-1);}
                while(cur.Y!=target.Y){cur=new Point(cur.X,cur.Y+Math.Sign(target.Y-cur.Y));if(output.Count<2||output[output.Count-2]!=cur)output.Add(cur);else output.RemoveAt(output.Count-1);}
            }
            return output.Distinct().ToList();
        }
        private static List<Point> AutotilePathVertices(List<Point> path)
        {
            List<Point> v=new List<Point>();if(path==null||path.Count==0)return v;v.Add(path[0]);if(path.Count==1)return v;
            int pdx=Math.Sign(path[1].X-path[0].X),pdy=Math.Sign(path[1].Y-path[0].Y);
            for(int i=2;i<path.Count;i++){int dx=Math.Sign(path[i].X-path[i-1].X),dy=Math.Sign(path[i].Y-path[i-1].Y);if(dx!=pdx||dy!=pdy){v.Add(path[i-1]);pdx=dx;pdy=dy;}}
            if(v[v.Count-1]!=path[path.Count-1])v.Add(path[path.Count-1]);return v;
        }
        private static Point AutotileSegmentNormal(Point a,Point b)
        {
            int dx=Math.Sign(b.X-a.X),dy=Math.Sign(b.Y-a.Y);return new Point(-dy,dx);
        }
        private static List<List<Point>> BuildParallelAutotileLanes(List<Point> center,int width)
        {
            List<List<Point>> result=new List<List<Point>>();List<Point> verts=AutotilePathVertices(center);if(verts.Count<2){result.Add(center);return result;}
            int start=-(width/2);
            for(int li=0;li<width;li++)
            {
                int off=start+li;List<Point> shifted=new List<Point>();
                for(int i=0;i<verts.Count;i++)
                {
                    Point n;
                    if(i==0)n=AutotileSegmentNormal(verts[0],verts[1]);
                    else if(i==verts.Count-1)n=AutotileSegmentNormal(verts[i-1],verts[i]);
                    else
                    {
                        Point a=AutotileSegmentNormal(verts[i-1],verts[i]),b=AutotileSegmentNormal(verts[i],verts[i+1]);
                        n=a==b?a:new Point(a.X+b.X,a.Y+b.Y);
                    }
                    shifted.Add(new Point(verts[i].X+n.X*off,verts[i].Y+n.Y*off));
                }
                result.Add(BuildAutotileManhattanPath(shifted));
            }
            return result;
        }
        private static RexPathDirs DirsFromSet(HashSet<Point> set, Point p)
        {
            RexPathDirs d=RexPathDirs.None;
            if(set.Contains(new Point(p.X+1,p.Y)))d|=RexPathDirs.Right;
            if(set.Contains(new Point(p.X,p.Y-1)))d|=RexPathDirs.Up;
            if(set.Contains(new Point(p.X-1,p.Y)))d|=RexPathDirs.Left;
            if(set.Contains(new Point(p.X,p.Y+1)))d|=RexPathDirs.Down;
            return d;
        }
        private RexPathDirs DirsFromExistingAt(int x,int y,int layer,RexPathTable t)
        {
            return DirsFromTileName(TileHeadNameAt(x,y,layer),t);
        }
        private RexPathDirs JoinExistingNeighbor(Point p,int layer,RexPathTable table,RexPathDirs direction,int dx,int dy,RexPathDirs dirs)
        {
            if ((dirs & direction) != 0) return dirs;
            int nx=p.X+dx,ny=p.Y+dy;if(nx<0||ny<0||nx>=Document.Width||ny>=Document.Height)return dirs;
            string old=TileHeadNameAt(nx,ny,layer);RexPathDirs nd=DirsFromTileName(old,table);if(nd==RexPathDirs.None)return dirs;
            RexPathDirs opposite=direction==RexPathDirs.Right?RexPathDirs.Left:direction==RexPathDirs.Left?RexPathDirs.Right:direction==RexPathDirs.Up?RexPathDirs.Down:RexPathDirs.Up;
            nd|=opposite;string replacement=TileForDirs(table,nd);if(string.IsNullOrWhiteSpace(replacement))return dirs;
            ReplaceAutotileTile(replacement,nx,ny,layer);return dirs|direction;
        }
        private static RexPathDirs DirsFromTileName(string n,RexPathTable t)
        {
            if(string.IsNullOrWhiteSpace(n))return RexPathDirs.None;
            bool Eq(string x)=>!string.IsNullOrWhiteSpace(x)&&string.Equals(n,x,StringComparison.OrdinalIgnoreCase);
            if(Eq(t.LD))return RexPathDirs.Left|RexPathDirs.Down;if(Eq(t.LU))return RexPathDirs.Left|RexPathDirs.Up;if(Eq(t.RD))return RexPathDirs.Right|RexPathDirs.Down;if(Eq(t.RU))return RexPathDirs.Right|RexPathDirs.Up;
            if(Eq(t.Horizontal))return RexPathDirs.Left|RexPathDirs.Right;if(Eq(t.Vertical))return RexPathDirs.Up|RexPathDirs.Down;
            if(Eq(t.TR))return RexPathDirs.Up|RexPathDirs.Left|RexPathDirs.Down;if(Eq(t.TU))return RexPathDirs.Right|RexPathDirs.Left|RexPathDirs.Down;if(Eq(t.TL))return RexPathDirs.Right|RexPathDirs.Up|RexPathDirs.Down;if(Eq(t.TD))return RexPathDirs.Right|RexPathDirs.Up|RexPathDirs.Left;if(Eq(t.X))return RexPathDirs.Right|RexPathDirs.Up|RexPathDirs.Left|RexPathDirs.Down;
            if(Eq(t.CapRight))return RexPathDirs.Left;if(Eq(t.CapUp))return RexPathDirs.Down;if(Eq(t.CapLeft))return RexPathDirs.Right;if(Eq(t.CapDown))return RexPathDirs.Up;return RexPathDirs.None;
        }
        private static string TileForDirs(RexPathTable t,RexPathDirs d)
        {
            bool r=(d&RexPathDirs.Right)!=0,u=(d&RexPathDirs.Up)!=0,l=(d&RexPathDirs.Left)!=0,dn=(d&RexPathDirs.Down)!=0;int count=(r?1:0)+(u?1:0)+(l?1:0)+(dn?1:0);
            if(count==4)return t.X;
            if(count==3){if(l&&r)return u?t.TD:t.TU;if(u&&dn)return r?t.TL:t.TR;}
            if(l&&dn)return t.LD;if(l&&u)return t.LU;if(r&&dn)return t.RD;if(r&&u)return t.RU;
            if(t.PlaceCaps&&count==1){if(r)return t.CapLeft;if(u)return t.CapDown;if(l)return t.CapRight;if(dn)return t.CapUp;}
            if(u||dn)return t.Vertical;if(l||r)return t.Horizontal;return null;
        }
        private string TileHeadNameAt(int x,int y,int layer)
        {
            if(Document?.Tiles==null||x<0||y<0||x>=Document.Width||y>=Document.Height||layer<0||layer>2)return string.Empty;
            TileMatrixCell c=Document.Tiles[layer,x,y];if(c==null)return string.Empty;
            if(c.IsHead)return c.TileName??string.Empty;
            if(c.RootX>=0&&c.RootY>=0&&c.RootLayer>=0&&c.RootLayer<3&&c.RootX<Document.Width&&c.RootY<Document.Height)
            {TileMatrixCell h=Document.Tiles[c.RootLayer,c.RootX,c.RootY];if(h!=null&&h.IsHead)return h.TileName??string.Empty;}
            return string.Empty;
        }
        private bool ReplaceAutotileTile(string name,int x,int y,int layer)
        {
            REXTileDefinition tile=TileDatabase?.GetTile(name);
            if(tile==null){statusLabel.Text="Missing autotile tile: "+name;return false;}
            string error;
            if(!ValidateTilePlacement(tile,x,y,layer,out error)){statusLabel.Text=error;return false;}
            REXTileDefinition old=SelectedTile;
            SelectedTile=tile;
            try
            {
                PlaceSelectedTile(x,y,layer);
                TileMatrixCell head=Document.Tiles[layer,x,y];
                return head!=null&&head.IsHead&&string.Equals(head.TileName,tile.Name,StringComparison.OrdinalIgnoreCase);
            }
            finally{SelectedTile=old;}
        }
        private bool ReplaceAutotileTileWithModifier(string name,int x,int y,int layer,string modifier)
        {
            bool oldForce=tileForcePlacementHeld,oldGeometry=tileAutoSolidHeld;
            try
            {
                string mode=(modifier??string.Empty).Trim().ToLowerInvariant();
                tileForcePlacementHeld=mode=="force";
                tileAutoSolidHeld=mode=="geometry";
                return ReplaceAutotileTile(name,x,y,layer);
            }
            finally
            {
                tileForcePlacementHeld=oldForce;
                tileAutoSolidHeld=oldGeometry;
            }
        }

        public void PlaceSelectedAutotileRect(Point a, Point b)
        {
            REXAutotileDefinitionLite d=SelectedAutotileDefinition;if(d==null||Document==null||TileDatabase==null)return;
            string unavailableReason;if(!ImGuiAutotileAvailable(d,out unavailableReason)){statusLabel.Text=unavailableReason;return;}
            Document.EnsureTilesLoaded();
            int endX=b.X,endY=b.Y;
            // Rained constrains from the drag origin and preserves the drag quadrant. Using
            // already-normalized min/max here would move the anchor when dragging up/left.
            if(d.Builtin.StartsWith("crossbeam",StringComparison.OrdinalIgnoreCase) || d.GetBool("constrainToSquare",false))
            {
                int dx=b.X-a.X,dy=b.Y-a.Y;int side=Math.Max(Math.Abs(dx),Math.Abs(dy));
                endX=a.X+side*(dx>=0?1:-1);endY=a.Y+side*(dy>=0?1:-1);
            }
            int left=Math.Min(a.X,endX),right=Math.Max(a.X,endX),top=Math.Min(a.Y,endY),bottom=Math.Max(a.Y,endY);
            switch(d.Builtin)
            {
                case "crossbeam-a": PlaceCrossBeam(false,left,top,right,bottom,d); break;
                case "crossbeam-b": PlaceCrossBeam(true,left,top,right,bottom,d); break;
                case "crossbeam-x": PlaceCrossBeamIntersection(left,top,right,bottom,d); break;
                case "pattern-altgrate": PlacePatternBox("AltGrate",left,top,right,bottom,d.GetBool("border",true)); break;
                case "pattern-sugrate": PlacePatternBox("SUGrate",left,top,right,bottom,d.GetBool("border",true)); break;
                case "pattern-supattern": PlacePatternBox("SUPattern",left,top,right,bottom,d.GetBool("border",true)); break;
                case "fence": PlaceFence(left,top,right,bottom,d); break;
                case "ventbox": PlaceVentbox(left,top,right,bottom); break;
                default: statusLabel.Text="Autotile rectangle is not implemented: "+d.Name; return;
            }
            statusLabel.Text="Autotile: "+d.Name;
        }
        private void PlaceCrossBeam(bool positive,int left,int top,int right,int bottom,REXAutotileDefinitionLite d)
        {
            if(right-left!=bottom-top)return;bool distant=d.GetBool("distant",false),secure=d.GetBool("secure",false);
            string main=(positive?"Cross Beam B":"Cross Beam A")+(distant?" Distant":"");
            string endA,endB;
            if(!secure)endA=endB=main;else if(!positive){endA="Cross Beam Secured NW"+(distant?" Distant":"");endB="Cross Beam Secured SE"+(distant?" Distant":"");}
            else{endA="Cross Beam Secured NE"+(distant?" Distant":"");endB="Cross Beam Secured SW"+(distant?" Distant":"");}
            if(!positive){ReplaceAutotileTile(endA,left,top,WorkLayer);ReplaceAutotileTile(endB,right,bottom,WorkLayer);for(int i=1;i<right-left;i++)ReplaceAutotileTile(main,left+i,top+i,WorkLayer);}
            else{ReplaceAutotileTile(endA,right,top,WorkLayer);ReplaceAutotileTile(endB,left,bottom,WorkLayer);for(int i=1;i<right-left;i++)ReplaceAutotileTile(main,right-i,top+i,WorkLayer);}
        }
        private void PlaceCrossBeamIntersection(int left,int top,int right,int bottom,REXAutotileDefinitionLite d)
        {
            int w=right-left+1,h=bottom-top+1;if(w<=1||h<=1||w%2==0||h%2==0){statusLabel.Text="Cross Beam Intersection requires an odd square";return;}
            bool distant=d.GetBool("distant",false),secure=d.GetBool("secure",false);string suf=distant?" Distant":"";string a="Cross Beam A"+suf,b="Cross Beam B"+suf;
            ReplaceAutotileTile(secure?"Cross Beam Secured NW"+suf:a,left,top,WorkLayer);ReplaceAutotileTile(secure?"Cross Beam Secured NE"+suf:b,right,top,WorkLayer);ReplaceAutotileTile(secure?"Cross Beam Secured SE"+suf:a,right,bottom,WorkLayer);ReplaceAutotileTile(secure?"Cross Beam Secured SW"+suf:b,left,bottom,WorkLayer);
            // Rained always places the intersection center with Force Geometry, independent
            // of the user's current force-placement modifier.
            ReplaceAutotileTileWithModifier("Cross Beam Intersection",(left+right)/2,(top+bottom)/2,WorkLayer,"geometry");
            for(int i=1;i<w/2;i++){ReplaceAutotileTile(a,left+i,top+i,WorkLayer);ReplaceAutotileTile(a,right-i,bottom-i,WorkLayer);ReplaceAutotileTile(b,right-i,top+i,WorkLayer);ReplaceAutotileTile(b,left+i,bottom-i,WorkLayer);}
        }
        private sealed class PatternDef { public string[] Tiles; public string Upper,Lower; public int Tall,Freq; public PatternDef(string[] tiles,string u,string l,int tall,int freq){Tiles=tiles;Upper=u;Lower=l;Tall=tall;Freq=freq;} }
        private static readonly PatternDef[] PatternDefs={
            new(new[]{"A"},"dense","dense",1,5),new(new[]{"B1"},"espaced","dense",1,5),new(new[]{"B2"},"dense","espaced",1,5),new(new[]{"B3"},"ospaced","dense",1,5),new(new[]{"B4"},"dense","ospaced",1,5),new(new[]{"C1"},"espaced","espaced",1,5),new(new[]{"C2"},"ospaced","ospaced",1,5),new(new[]{"E1"},"ospaced","espaced",1,5),new(new[]{"E2"},"espaced","ospaced",1,5),new(new[]{"F1"},"dense","dense",2,1),new(new[]{"F2"},"dense","dense",2,1),new(new[]{"F1","F2"},"dense","dense",2,5),new(new[]{"F3"},"dense","dense",2,5),new(new[]{"F4"},"dense","dense",2,5),new(new[]{"G1","G2"},"dense","ospaced",2,5),new(new[]{"I"},"espaced","dense",1,4),new(new[]{"J1"},"ospaced","ospaced",2,1),new(new[]{"J2"},"ospaced","ospaced",2,1),new(new[]{"J1","J2"},"ospaced","ospaced",2,2),new(new[]{"J3"},"espaced","espaced",2,1),new(new[]{"J4"},"espaced","espaced",2,1),new(new[]{"J3","J4"},"espaced","espaced",2,2),new(new[]{"B1","I"},"espaced","dense",1,2)};
        private void PlacePatternBox(string prefix,int left,int top,int right,int bottom,bool border)
        {
            if(border){ReplaceAutotileTile("Block Corner NW",left,top,WorkLayer);ReplaceAutotileTile("Block Corner NE",right,top,WorkLayer);ReplaceAutotileTile("Block Corner SE",right,bottom,WorkLayer);ReplaceAutotileTile("Block Corner SW",left,bottom,WorkLayer);for(int x=left+1;x<right;x++){ReplaceAutotileTile("Block Edge N",x,top,WorkLayer);ReplaceAutotileTile("Block Edge S",x,bottom,WorkLayer);}for(int y=top+1;y<bottom;y++){ReplaceAutotileTile("Block Edge W",left,y,WorkLayer);ReplaceAutotileTile("Block Edge E",right,y,WorkLayer);}}
            else{left--;top--;right++;bottom++;}
            Random rng=new Random(unchecked(Document.TileSeed*7919+left*31+top*17+right*13+bottom));int py=top+1;PatternDef current=PatternDefs[rng.Next(PatternDefs.Length)];
            while(py<bottom){List<PatternDef> possible=new();foreach(PatternDef q in PatternDefs)if(q.Upper==current.Lower&&py+q.Tall<bottom+1)for(int f=0;f<q.Freq;f++)possible.Add(q);if(possible.Count==0)break;current=possible[rng.Next(possible.Count)];int ti=rng.Next(current.Tiles.Length);for(int x=left+1;x<right;x++){ti=(ti+1)%current.Tiles.Length;ReplaceAutotileTile(prefix+current.Tiles[ti],x,py,WorkLayer);}py+=current.Tall;}
        }
        private void PlaceVentbox(int left,int top,int right,int bottom)
        {
            if(right-left+1<4||bottom-top+1<4){statusLabel.Text="The box is too small!";return;}ReplaceAutotileTile("Ventbox NW",left,top,WorkLayer);ReplaceAutotileTile("Ventbox NE",right-1,top,WorkLayer);ReplaceAutotileTile("Ventbox SW",left,bottom-1,WorkLayer);ReplaceAutotileTile("Ventbox SE",right-1,bottom-1,WorkLayer);for(int x=left+2;x<=right-2;x++){ReplaceAutotileTile("Ventbox N",x,top,WorkLayer);ReplaceAutotileTile("Ventbox S",x,bottom-1,WorkLayer);}for(int y=top+2;y<=bottom-2;y++){ReplaceAutotileTile("Ventbox W",left,y,WorkLayer);ReplaceAutotileTile("Ventbox E",right-1,y,WorkLayer);}for(int x=left+2;x<=right-2;x++)for(int y=top+2;y<=bottom-2;y++)ReplaceAutotileTile("Ventbox",x,y,WorkLayer);
        }
        private void PlaceFence(int left,int top,int right,int bottom,REXAutotileDefinitionLite d)
        {
            int wireHeight=Math.Max(0,ImGuiGetAutotileInt("wireHeight",1)),fenceTop=top+wireHeight,boxWidth=right-left+1;bool alt=d.GetBool("altWire",false),poleMode=d.GetBool("poleMode",false);
            int spacing,fit,offset;
            if(poleMode)
            {
                int count=Math.Max(1,ImGuiGetAutotileInt("numPoles",5));
                spacing=(int)Math.Ceiling(boxWidth/(double)count);
                fit=(count-1)*spacing+1;
                offset=(int)Math.Floor((boxWidth-fit)/2d);
            }
            else
            {
                spacing=Math.Max(1,ImGuiGetAutotileInt("poleSpacing",8));
                fit=((int)Math.Ceiling(boxWidth/(double)spacing)-1)*spacing+1;
                offset=(int)Math.Floor((boxWidth-fit)/2d);
            }
            HashSet<int> cols=new();for(int x=left+Math.Max(0,offset);x<=right;x+=Math.Max(1,spacing))cols.Add(x);
            for(int x=left;x<=right;x++){bool pole=cols.Contains(x);for(int y=top;y<fenceTop;y++){string tile=pole?"barbed wire pole":"barbed wire";if(alt&&(y-top)%2==0)tile=pole?"barbed wire pole 2":"barbed wire 2";ReplaceAutotileTile(tile,x,y,WorkLayer);}ReplaceAutotileTile(pole?"fence with pole top end":"fence top end",x,fenceTop,WorkLayer);for(int y=fenceTop;y<=bottom;y++)ReplaceAutotileTile(pole?"fence with pole":"fence",x,y,WorkLayer);}
        }

        // Effect prefab format mirrors Rained's camelCase {version, items:[{name,data}]} schema.
        private sealed class RexEffectPrefabFile { public string Version {get;set;}="1.0.0"; public RexEffectPrefabItem[] Items {get;set;}=Array.Empty<RexEffectPrefabItem>(); }
        private sealed class RexEffectPrefabItem { public string Name {get;set;}=""; public Dictionary<string,object> Data {get;set;}=new(); }
        private static readonly JsonSerializerOptions EffectPrefabJsonOptions = new JsonSerializerOptions { PropertyNamingPolicy=JsonNamingPolicy.CamelCase, WriteIndented=true };
        public string EffectPrefabDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Effect Prefabs");
        public string[] ImGuiListEffectPrefabs()
        {
            try{Directory.CreateDirectory(EffectPrefabDirectory);return Directory.GetFiles(EffectPrefabDirectory,"*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();}catch{return Array.Empty<string>();}
        }
        public void ImGuiSaveEffectsAsPrefab(string name)
        {
            ImGuiSaveEffectsAsPrefab(name, null);
        }
        public void ImGuiSaveEffectsAsPrefab(string name, IReadOnlyCollection<int> selectedIndices)
        {
            if(Document?.Effects==null||Document.Effects.Count==0)return;
            name=SanitizePrefabName(name);if(name.Length==0)name="Effects";Directory.CreateDirectory(EffectPrefabDirectory);
            IEnumerable<RexEffectData> source=Document.Effects;
            if(selectedIndices!=null)
            {
                HashSet<int> set=new HashSet<int>(selectedIndices.Where(i=>i>=0&&i<Document.Effects.Count));
                if(set.Count==0){statusLabel.Text="Select at least one effect for the prefab";return;}
                source=set.OrderBy(i=>i).Select(i=>Document.Effects[i]);
            }
            RexEffectPrefabFile pf=new RexEffectPrefabFile{Items=source.Select(EffectToPrefabItem).ToArray()};
            File.WriteAllText(Path.Combine(EffectPrefabDirectory,name+".json"),JsonSerializer.Serialize(pf,EffectPrefabJsonOptions));
            statusLabel.Text="Saved effect prefab: "+name;
        }
        private static string SanitizePrefabName(string s){foreach(char c in Path.GetInvalidFileNameChars())s=(s??"").Replace(c,'_');return (s??"").Trim();}
        private RexEffectPrefabItem EffectToPrefabItem(RexEffectData fx)
        {
            RexEffectPrefabItem item=new RexEffectPrefabItem{Name=fx.Name??string.Empty};
            foreach(RexEffectOption o in fx.Options)
            {
                if(o==null||string.IsNullOrWhiteSpace(o.Name)||string.Equals(o.Name,"Delete/Move",StringComparison.OrdinalIgnoreCase)||string.Equals(o.Name,"Seed",StringComparison.OrdinalIgnoreCase))continue;
                string key=o.Name;
                if(o.IsNumeric){item.Data[key]=o.IntValue;continue;}
                string value=o.StringValue??string.Empty;
                if(string.Equals(key,"3D",StringComparison.OrdinalIgnoreCase)||string.Equals(key,"Affect Gradients And Decals",StringComparison.OrdinalIgnoreCase)||string.Equals(key,"Require In-Bounds",StringComparison.OrdinalIgnoreCase))
                {
                    item.Data[key]=RexEffectChoiceToBool(value);
                }
                else if(string.Equals(key,"Layers",StringComparison.OrdinalIgnoreCase))
                {
                    item.Data[key]=RexEffectLayerToPrefab(value);
                }
                else if(string.Equals(key,"Color",StringComparison.OrdinalIgnoreCase))
                {
                    if(string.Equals(value,"Color1",StringComparison.OrdinalIgnoreCase))item.Data[key]=0;
                    else if(string.Equals(value,"Color2",StringComparison.OrdinalIgnoreCase))item.Data[key]=1;
                    else item.Data[key]="X";
                }
                else item.Data[key]=value;
            }
            return item;
        }
        private static bool RexEffectChoiceToBool(string value)
        {
            return string.Equals(value,"On",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"Yes",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"True",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"1",StringComparison.OrdinalIgnoreCase);
        }
        private static string RexEffectLayerToPrefab(string value)
        {
            if(string.Equals(value,"All",StringComparison.OrdinalIgnoreCase))return "all";
            if(string.Equals(value,"1",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"1:st",StringComparison.OrdinalIgnoreCase))return "1";
            if(string.Equals(value,"2",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"2:nd",StringComparison.OrdinalIgnoreCase))return "2";
            if(string.Equals(value,"3",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"3:rd",StringComparison.OrdinalIgnoreCase))return "3";
            if(string.Equals(value,"1:st and 2:nd",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"1+2",StringComparison.OrdinalIgnoreCase))return "1+2";
            if(string.Equals(value,"2:nd and 3:rd",StringComparison.OrdinalIgnoreCase)||string.Equals(value,"2+3",StringComparison.OrdinalIgnoreCase))return "2+3";
            return value;
        }
        public void ImGuiApplyEffectPrefab(string name)
        {
            try
            {
                if(Document==null)return;
                string path=Path.Combine(EffectPrefabDirectory,SanitizePrefabName(name)+".json");
                RexEffectPrefabFile pf=JsonSerializer.Deserialize<RexEffectPrefabFile>(File.ReadAllText(path),EffectPrefabJsonOptions);if(pf?.Items==null)return;
                if(Document.Effects==null)Document.Effects=new List<RexEffectData>();
                List<RexEffectData> before=CloneEffects(Document.Effects);int selBefore=selectedEffectIndex;int added=0;
                foreach(RexEffectPrefabItem item in pf.Items)
                {
                    RexEffectData fx=CreateEffectForPrefab(item.Name);if(fx==null)continue;
                    ApplyPrefabData(fx,item.Data);Document.Effects.Add(fx);selectedEffectIndex=Document.Effects.Count-1;added++;
                }
                if(added>0)PushEffectListChange(before,selBefore);
                statusLabel.Text=added>0?"Loaded effect prefab: "+name:"Effect prefab had no known effects";
            }catch(Exception ex){statusLabel.Text="Effect prefab failed: "+ex.Message;}
        }
        private RexEffectData CreateEffectForPrefab(string name)
        {
            if(effectCatalog==null||Document==null)return null;
            RexEffectCatalogEntry def=effectCatalog.Find(name);
            if(def==null)return null;
            return effectCatalog.CreateEffect(def.Name,Document.Width,Document.Height);
        }
        private static void ApplyPrefabData(RexEffectData fx,Dictionary<string,object> data)
        {
            if(fx==null||data==null)return;
            foreach(RexEffectOption o in fx.Options)
            {
                if(o==null||string.IsNullOrWhiteSpace(o.Name)||string.Equals(o.Name,"Seed",StringComparison.OrdinalIgnoreCase)||!data.TryGetValue(o.Name,out object raw)||raw==null)continue;
                JsonElement je=raw is JsonElement e?e:default;
                if(o.IsNumeric)
                {
                    int v;
                    if(raw is int iv)v=iv;
                    else if(raw is long lv)v=(int)Math.Clamp(lv,int.MinValue,int.MaxValue);
                    else if(je.ValueKind==JsonValueKind.Number&&je.TryGetInt32(out v)){}
                    else if(!int.TryParse(raw.ToString(),NumberStyles.Integer,CultureInfo.InvariantCulture,out v))continue;
                    o.IntValue=v;continue;
                }
                string value;
                if(string.Equals(o.Name,"3D",StringComparison.OrdinalIgnoreCase)||string.Equals(o.Name,"Affect Gradients And Decals",StringComparison.OrdinalIgnoreCase)||string.Equals(o.Name,"Require In-Bounds",StringComparison.OrdinalIgnoreCase))
                {
                    bool b=false;
                    if(raw is bool bv)b=bv;
                    else if(je.ValueKind==JsonValueKind.True||je.ValueKind==JsonValueKind.False)b=je.GetBoolean();
                    else bool.TryParse(raw.ToString(),out b);
                    value=RexBoolToEffectChoice(o,b);
                }
                else if(string.Equals(o.Name,"Layers",StringComparison.OrdinalIgnoreCase))
                {
                    string layer=raw as string??(je.ValueKind==JsonValueKind.String?je.GetString():raw.ToString())??string.Empty;
                    value=layer.ToLowerInvariant() switch{"all"=>"All","1"=>"1","2"=>"2","3"=>"3","1+2"=>"1:st and 2:nd","2+3"=>"2:nd and 3:rd",_=>layer};
                }
                else if(string.Equals(o.Name,"Color",StringComparison.OrdinalIgnoreCase))
                {
                    if(raw is int ii)
                    {
                        value=ii<=0?"Color1":ii==1?"Color2":"Dead";
                    }
                    else if(je.ValueKind==JsonValueKind.Number && je.TryGetInt32(out int ci))
                    {
                        value=ci<=0?"Color1":ci==1?"Color2":"Dead";
                    }
                    else
                    {
                        string c=raw as string??(je.ValueKind==JsonValueKind.String?je.GetString():raw.ToString())??string.Empty;
                        value=(string.Equals(c,"X",StringComparison.OrdinalIgnoreCase)||string.Equals(c,"Dead",StringComparison.OrdinalIgnoreCase))?"Dead":c;
                    }
                }
                else value=raw as string??(je.ValueKind==JsonValueKind.String?je.GetString():raw.ToString())??string.Empty;
                if(o.Choices.Count>0)
                {
                    string canonical=o.Choices.FirstOrDefault(x=>string.Equals(x,value,StringComparison.OrdinalIgnoreCase));
                    if(canonical==null)continue;value=canonical;
                }
                o.StringValue=value;
            }
        }
        private static string RexBoolToEffectChoice(RexEffectOption o,bool value)
        {
            if(o?.Choices!=null)
            {
                string yes=o.Choices.FirstOrDefault(x=>string.Equals(x,value?"On":"Off",StringComparison.OrdinalIgnoreCase));if(yes!=null)return yes;
                yes=o.Choices.FirstOrDefault(x=>string.Equals(x,value?"Yes":"No",StringComparison.OrdinalIgnoreCase));if(yes!=null)return yes;
                yes=o.Choices.FirstOrDefault(x=>string.Equals(x,value?"True":"False",StringComparison.OrdinalIgnoreCase));if(yes!=null)return yes;
            }
            return value?"On":"Off";
        }

        // CPU implementation of Rained's four-corner lightmap warp. The UI supplies the four
        // destination corners in lightmap pixel space; committing it is one undo record.
        public unsafe bool ApplyLightmapWarp(PointF[] quad)
        {
            if(Document==null||quad==null||quad.Length!=4)return false;
            Document.EnsureLightMapLoaded();if(Document.LightMapBitmap==null)return false;
            Bitmap srcBmp=new Bitmap(Document.LightMapBitmap.Width,Document.LightMapBitmap.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using(Graphics sg=Graphics.FromImage(srcBmp))sg.DrawImageUnscaled(Document.LightMapBitmap,0,0);
            Bitmap dst=new Bitmap(srcBmp.Width,srcBmp.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            Rectangle all=new Rectangle(0,0,dst.Width,dst.Height);
            System.Drawing.Imaging.BitmapData srcData=null,dstData=null;
            try
            {
                srcData=srcBmp.LockBits(all,System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                dstData=dst.LockBits(all,System.Drawing.Imaging.ImageLockMode.WriteOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                IntPtr sp0=srcData.Scan0,dp0=dstData.Scan0;
                int ss=srcData.Stride,ds=dstData.Stride,sw=srcBmp.Width,sh=srcBmp.Height;
                System.Threading.Tasks.Parallel.For(0,sh,y=>
                {
                    byte* sp=(byte*)sp0.ToPointer();
                    byte* dp=(byte*)dp0.ToPointer();
                    byte* drow=ds>=0?dp+y*ds:dp+(sh-1-y)*(-ds);
                    for(int x=0;x<sw;x++)
                    {
                        byte* px=drow+x*4;px[0]=255;px[1]=255;px[2]=255;px[3]=255;
                        if(!InverseBilinear(new PointF(x+.5f,y+.5f),quad,out float u,out float v)||u<=0f||v<=0f||u>=1f||v>=1f)continue;
                        // Rained's warp shader samples texture(u_texture0, uv), which is linearly filtered.
                        // Convert normalized edge UVs to texel-center coordinates; identity maps exactly x->x/y->y.
                        float sxf=u*sw-.5f,syf=v*sh-.5f;
                        int sx0=(int)Math.Floor(sxf),sy0=(int)Math.Floor(syf);float fx=sxf-sx0,fy=syf-sy0;
                        int sx1=sx0+1,sy1=sy0+1;
                        sx0=Math.Clamp(sx0,0,sw-1);sx1=Math.Clamp(sx1,0,sw-1);sy0=Math.Clamp(sy0,0,sh-1);sy1=Math.Clamp(sy1,0,sh-1);
                        byte* row0=ss>=0?sp+sy0*ss:sp+(sh-1-sy0)*(-ss);
                        byte* row1=ss>=0?sp+sy1*ss:sp+(sh-1-sy1)*(-ss);
                        byte* p00=row0+sx0*4;byte* p10=row0+sx1*4;byte* p01=row1+sx0*4;byte* p11=row1+sx1*4;
                        for(int c=0;c<4;c++)
                        {
                            float a0=p00[c]+(p10[c]-p00[c])*fx,a1=p01[c]+(p11[c]-p01[c])*fx;
                            px[c]=(byte)Math.Clamp((int)Math.Round(a0+(a1-a0)*fy),0,255);
                        }
                    }
                });
            }
            finally
            {
                if(srcData!=null)srcBmp.UnlockBits(srcData);if(dstData!=null)dst.UnlockBits(dstData);
            }
            try
            {
                Bitmap before=new Bitmap(Document.LightMapBitmap);
                lock(Document.LightBitmapSyncRoot)
                {
                    Document.LightMapBitmap.Dispose();Document.LightMapBitmap=new Bitmap(dst);Document.UpdateLightOverlay(all);
                }
                PushEditUndo(new EditCommand{LightChange=new LightUndoData{Rect=all,Before=before,After=new Bitmap(dst),HasBitmap=true}});
                Document.MarkLightMapDirty();MarkDirty();ForceCanvasBaseRefresh(true);return true;
            }
            finally{srcBmp.Dispose();dst.Dispose();}
        }
        private static bool InverseBilinear(PointF p,PointF[] q,out float u,out float v)
        {
            // Newton solve P(u,v)=q0*(1-u)*(1-v)+q1*u*(1-v)+q2*u*v+q3*(1-u)*v.
            u=.5f;v=.5f;for(int i=0;i<8;i++){float px=q[0].X*(1-u)*(1-v)+q[1].X*u*(1-v)+q[2].X*u*v+q[3].X*(1-u)*v;float py=q[0].Y*(1-u)*(1-v)+q[1].Y*u*(1-v)+q[2].Y*u*v+q[3].Y*(1-u)*v;float ex=px-p.X,ey=py-p.Y;float dux=(q[1].X-q[0].X)*(1-v)+(q[2].X-q[3].X)*v,duy=(q[1].Y-q[0].Y)*(1-v)+(q[2].Y-q[3].Y)*v;float dvx=(q[3].X-q[0].X)*(1-u)+(q[2].X-q[1].X)*u,dvy=(q[3].Y-q[0].Y)*(1-u)+(q[2].Y-q[1].Y)*u;float det=dux*dvy-duy*dvx;if(Math.Abs(det)<1e-6f)return false;float a=(ex*dvy-ey*dvx)/det,b=(dux*ey-duy*ex)/det;u-=a;v-=b;if(Math.Abs(a)+Math.Abs(b)<.001f)break;}return true;
        }
    }
}
