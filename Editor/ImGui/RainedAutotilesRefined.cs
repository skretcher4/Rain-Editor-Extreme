using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

namespace Rain_Editor_Xtreme
{
    internal sealed class RexAutotilePreviewItem
    {
        public int X;
        public int Y;
        public string TileName = string.Empty;
        public bool Valid;
    }

    // Functional Rained-style path autotile builder. Kept separate from the older compatibility
    // helpers so the REX single-document architecture stays intact while path authoring follows
    // Rained's builder -> segments -> StandardTilePath flow.
    internal sealed partial class MainForm
    {
        private sealed class RexRefinedSegment
        {
            public int X;
            public int Y;
            public int Index;
            public RexPathDirs Dirs;
        }

        public void PlaceSelectedAutotilePath(IReadOnlyList<Point> input)
        {
            REXAutotileDefinitionLite d=SelectedAutotileDefinition;
            if(d==null||Document==null||TileDatabase==null||input==null||input.Count==0)return;
            string unavailableReason;if(!ImGuiAutotileAvailable(d,out unavailableReason)){statusLabel.Text=unavailableReason;return;}
            Document.EnsureTilesLoaded();

            RexPathTable table=RexBuildSelectedPathTable(d);
            if(table==null)return;
            int thickness=Math.Max(1,ImGuiGetAutotileInt("thickness",1));
            int length=Math.Max(1,ImGuiGetAutotileInt("length",1));
            string validation;
            if(!RexValidatePathTable(table,thickness,length,out validation)){statusLabel.Text=validation;return;}

            List<Point> path=RexBuildInputPath(input,thickness,length,table.AllowJunctions);
            if(path.Count<2){statusLabel.Text="Autotile path is too short";return;}
            List<RexRefinedSegment> segs=table.AllowJunctions?RexBuildComplexSegments(path,thickness):RexBuildLinearSegments(path,thickness,length);
            if(segs.Count==0){statusLabel.Text="Autotile path produced no valid segments";return;}
            segs.Sort(delegate(RexRefinedSegment a,RexRefinedSegment b){return a.Index.CompareTo(b.Index);});

            int placed=0,skipped=0;
            List<Point> roots=new List<Point>();
            for(int i=0;i<segs.Count;i++)
            {
                RexRefinedSegment seg=segs[i];
                if(seg.X<0||seg.Y<0||seg.X>=Document.Width||seg.Y>=Document.Height){skipped++;continue;}
                RexPathDirs dirs=seg.Dirs;
                if(table.AllowJunctions)
                {
                    // Rained junction merge only treats a direct tile head as an existing path tile.
                    string here=RexDirectHeadName(seg.X,seg.Y,WorkLayer);
                    RexPathDirs existing=DirsFromTileName(here,table);
                    if(existing!=RexPathDirs.None)
                    {
                        string merged=TileForDirs(table,existing|dirs);
                        if(!string.IsNullOrWhiteSpace(merged)&&RexReplacePathHead(merged,seg.X,seg.Y,WorkLayer))
                        {placed++;roots.Add(new Point(seg.X,seg.Y));continue;}
                    }
                    if((dirs&RexPathDirs.Right)==0&&RexJoinNeighborHead(seg.X,seg.Y,WorkLayer,table,RexPathDirs.Right,1,0))dirs|=RexPathDirs.Right;
                    if((dirs&RexPathDirs.Up)==0&&RexJoinNeighborHead(seg.X,seg.Y,WorkLayer,table,RexPathDirs.Up,0,-1))dirs|=RexPathDirs.Up;
                    if((dirs&RexPathDirs.Left)==0&&RexJoinNeighborHead(seg.X,seg.Y,WorkLayer,table,RexPathDirs.Left,-1,0))dirs|=RexPathDirs.Left;
                    if((dirs&RexPathDirs.Down)==0&&RexJoinNeighborHead(seg.X,seg.Y,WorkLayer,table,RexPathDirs.Down,0,1))dirs|=RexPathDirs.Down;
                }
                string tileName=TileForDirs(table,dirs);
                if(string.IsNullOrWhiteSpace(tileName)||!RexSafePlacePathTile(tileName,seg.X,seg.Y,WorkLayer)){skipped++;continue;}
                placed++;roots.Add(new Point(seg.X,seg.Y));
            }

            if(string.Equals(d.Builtin,"wall-wires",StringComparison.OrdinalIgnoreCase)&&roots.Count>0)
            {
                int altChance=Math.Clamp(ImGuiGetAutotileInt("altChance",4),1,20);
                Point seed=roots[0];
                Random rng=new Random(unchecked(Document.TileSeed*397+roots.Count*31+seed.X*17+seed.Y));
                for(int i=0;i<roots.Count;i++)
                {
                    if(rng.Next(altChance)!=0)continue;
                    Point q=roots[i];string n=RexDirectHeadName(q.X,q.Y,WorkLayer);
                    if(string.Equals(n,"WallWires Horizontal A",StringComparison.OrdinalIgnoreCase))RexReplacePathHead("WallWires Horizontal B",q.X,q.Y,WorkLayer);
                    else if(string.Equals(n,"WallWires Vertical A",StringComparison.OrdinalIgnoreCase))RexReplacePathHead("WallWires Vertical B",q.X,q.Y,WorkLayer);
                }
            }
            statusLabel.Text=skipped>0?"Autotile: "+d.Name+" ("+placed.ToString(CultureInfo.InvariantCulture)+" placed, "+skipped.ToString(CultureInfo.InvariantCulture)+" skipped)":"Autotile: "+d.Name;
        }

        public List<RexAutotilePreviewItem> ImGuiBuildSelectedAutotilePathPreview(IReadOnlyList<Point> input)
        {
            List<RexAutotilePreviewItem> result = new List<RexAutotilePreviewItem>();
            REXAutotileDefinitionLite d = SelectedAutotileDefinition;
            if (d == null || Document == null || TileDatabase == null || input == null || input.Count == 0) return result;
            string unavailableReason;if(!ImGuiAutotileAvailable(d,out unavailableReason))return result;
            Document.EnsureTilesLoaded();
            RexPathTable table = RexBuildSelectedPathTable(d);
            if (table == null) return result;
            int thickness = Math.Max(1, ImGuiGetAutotileInt("thickness", 1));
            int length = Math.Max(1, ImGuiGetAutotileInt("length", 1));
            string validation;
            if (!RexValidatePathTable(table, thickness, length, out validation)) return result;
            List<Point> path = RexBuildInputPath(input, thickness, length, table.AllowJunctions);
            if (path.Count < 2) return result;
            List<RexRefinedSegment> segs = table.AllowJunctions ? RexBuildComplexSegments(path, thickness) : RexBuildLinearSegments(path, thickness, length);
            segs.Sort(delegate(RexRefinedSegment a, RexRefinedSegment b) { return a.Index.CompareTo(b.Index); });

            Dictionary<string, RexAutotilePreviewItem> byCell = new Dictionary<string, RexAutotilePreviewItem>(StringComparer.Ordinal);
            Action<int,int,string,bool> put = delegate(int x, int y, string tileName, bool valid)
            {
                if (string.IsNullOrWhiteSpace(tileName)) return;
                string key = x.ToString(CultureInfo.InvariantCulture) + ":" + y.ToString(CultureInfo.InvariantCulture);
                byCell[key] = new RexAutotilePreviewItem { X=x, Y=y, TileName=tileName, Valid=valid };
            };

            for (int i = 0; i < segs.Count; i++)
            {
                RexRefinedSegment seg = segs[i];
                if (seg.X < 0 || seg.Y < 0 || seg.X >= Document.Width || seg.Y >= Document.Height) continue;
                RexPathDirs dirs = seg.Dirs;
                if (table.AllowJunctions)
                {
                    string here = RexDirectHeadName(seg.X, seg.Y, WorkLayer);
                    RexPathDirs existing = DirsFromTileName(here, table);
                    if (existing != RexPathDirs.None)
                    {
                        string merged = TileForDirs(table, existing | dirs);
                        REXTileDefinition mt = TileDatabase.GetTile(merged);
                        put(seg.X, seg.Y, merged, mt != null);
                        continue;
                    }
                    RexPreviewJoinNeighbor(seg.X, seg.Y, WorkLayer, table, RexPathDirs.Right, 1, 0, ref dirs, put);
                    RexPreviewJoinNeighbor(seg.X, seg.Y, WorkLayer, table, RexPathDirs.Up, 0, -1, ref dirs, put);
                    RexPreviewJoinNeighbor(seg.X, seg.Y, WorkLayer, table, RexPathDirs.Left, -1, 0, ref dirs, put);
                    RexPreviewJoinNeighbor(seg.X, seg.Y, WorkLayer, table, RexPathDirs.Down, 0, 1, ref dirs, put);
                }
                string tileName = TileForDirs(table, dirs);
                REXTileDefinition tile = TileDatabase.GetTile(tileName);
                bool valid = false;
                if (tile != null)
                {
                    string error;
                    valid = ValidateTilePlacement(tile, seg.X, seg.Y, WorkLayer, out error);
                }
                put(seg.X, seg.Y, tileName, valid);
            }
            result.AddRange(byCell.Values);
            return result;
        }

        private void RexPreviewJoinNeighbor(int x, int y, int layer, RexPathTable table, RexPathDirs direction, int dx, int dy,
            ref RexPathDirs dirs, Action<int,int,string,bool> put)
        {
            if ((dirs & direction) != 0) return;
            int nx = x + dx, ny = y + dy;
            if (nx < 0 || ny < 0 || nx >= Document.Width || ny >= Document.Height) return;
            RexPathDirs old = DirsFromTileName(RexDirectHeadName(nx, ny, layer), table);
            if (old == RexPathDirs.None) return;
            RexPathDirs opposite = direction == RexPathDirs.Right ? RexPathDirs.Left : direction == RexPathDirs.Left ? RexPathDirs.Right :
                direction == RexPathDirs.Up ? RexPathDirs.Down : RexPathDirs.Up;
            string replacement = TileForDirs(table, old | opposite);
            if (string.IsNullOrWhiteSpace(replacement) || TileDatabase.GetTile(replacement) == null) return;
            put(nx, ny, replacement, true);
            dirs |= direction;
        }

        public Rectangle ImGuiGetSelectedAutotileRectPreview(Point a, Point b)
        {
            REXAutotileDefinitionLite d = SelectedAutotileDefinition;
            if (d == null) return Rectangle.Empty;
            int endX=b.X,endY=b.Y;
            if (d.Builtin.StartsWith("crossbeam", StringComparison.OrdinalIgnoreCase) || d.GetBool("constrainToSquare", false))
            {
                int dx=b.X-a.X,dy=b.Y-a.Y,side=Math.Max(Math.Abs(dx),Math.Abs(dy));
                endX=a.X+side*(dx>=0?1:-1); endY=a.Y+side*(dy>=0?1:-1);
            }
            int left=Math.Min(a.X,endX),right=Math.Max(a.X,endX),top=Math.Min(a.Y,endY),bottom=Math.Max(a.Y,endY);
            return Rectangle.FromLTRB(left,top,right+1,bottom+1);
        }

        private RexPathTable RexBuildSelectedPathTable(REXAutotileDefinitionLite d)
        {
            if(string.Equals(d.Builtin,"wall-wires",StringComparison.OrdinalIgnoreCase))
            {
                bool square=d.GetBool("square",false);
                return new RexPathTable{
                    LD=square?"WallWires Square SW":"WallWires SW",LU=square?"WallWires Square NW":"WallWires NW",
                    RD=square?"WallWires Square SE":"WallWires SE",RU=square?"WallWires Square NE":"WallWires NE",
                    Vertical="WallWires Vertical A",Horizontal="WallWires Horizontal A",TR="WallWires T Section E",TU="WallWires T Section N",
                    TL="WallWires T Section W",TD="WallWires T Section S",X="WallWires X Section",CapRight="WallWires End E",CapUp="WallWires End N",
                    CapLeft="WallWires End W",CapDown="WallWires End S",AllowJunctions=d.GetBool("junctions",true),PlaceCaps=d.GetBool("cap",false)};
            }
            RexPathTable t=new RexPathTable{
                LD=d.Get("ld"),LU=d.Get("lu"),RD=d.Get("rd"),RU=d.Get("ru"),Vertical=d.Get("vertical"),Horizontal=d.Get("horizontal"),
                TR=d.Get("tr"),TU=d.Get("tu"),TL=d.Get("tl"),TD=d.Get("td"),X=d.Get("x"),CapRight=d.Get("capRight"),CapUp=d.Get("capUp"),
                CapLeft=d.Get("capLeft"),CapDown=d.Get("capDown"),AllowJunctions=d.GetBool("allowJunctions",d.GetBool("placeJunctions",false)),PlaceCaps=d.GetBool("placeCaps",false)};
            if(string.IsNullOrWhiteSpace(t.LD)||string.IsNullOrWhiteSpace(t.LU)||string.IsNullOrWhiteSpace(t.RD)||string.IsNullOrWhiteSpace(t.RU)||string.IsNullOrWhiteSpace(t.Vertical)||string.IsNullOrWhiteSpace(t.Horizontal))
            {statusLabel.Text="Autotile is missing its path tile table";return null;}
            return t;
        }

        private bool RexValidatePathTable(RexPathTable t,int thickness,int length,out string error)
        {
            error=string.Empty;
            if(!RexCheckPathTile(t.LD,thickness,thickness,"turn",out error)||!RexCheckPathTile(t.LU,thickness,thickness,"turn",out error)||
               !RexCheckPathTile(t.RD,thickness,thickness,"turn",out error)||!RexCheckPathTile(t.RU,thickness,thickness,"turn",out error)||
               !RexCheckPathTile(t.Horizontal,length,thickness,"horizontal",out error)||!RexCheckPathTile(t.Vertical,thickness,length,"vertical",out error))return false;
            if(t.AllowJunctions&&(!RexCheckPathTile(t.TR,thickness,thickness,"T-junction",out error)||!RexCheckPathTile(t.TU,thickness,thickness,"T-junction",out error)||
               !RexCheckPathTile(t.TL,thickness,thickness,"T-junction",out error)||!RexCheckPathTile(t.TD,thickness,thickness,"T-junction",out error)||!RexCheckPathTile(t.X,thickness,thickness,"X-junction",out error)))return false;
            if(t.PlaceCaps&&(!RexCheckPathTile(t.CapRight,length,thickness,"right cap",out error)||!RexCheckPathTile(t.CapLeft,length,thickness,"left cap",out error)||
               !RexCheckPathTile(t.CapUp,thickness,length,"up cap",out error)||!RexCheckPathTile(t.CapDown,thickness,length,"down cap",out error)))return false;
            return true;
        }

        private bool RexCheckPathTile(string name,int w,int h,string role,out string error)
        {
            error=string.Empty;
            if(string.IsNullOrWhiteSpace(name)){error="Autotile is missing its "+role+" tile";return false;}
            REXTileDefinition tile=TileDatabase.GetTile(name);
            if(tile==null){error="Missing autotile tile: "+name;return false;}
            if(tile.Width!=w||tile.Height!=h){error="Autotile tile '"+name+"' has wrong size for "+role+" (expected "+w.ToString(CultureInfo.InvariantCulture)+"x"+h.ToString(CultureInfo.InvariantCulture)+")";return false;}
            return true;
        }

        private static List<Point> RexBuildInputPath(IReadOnlyList<Point> input,int thickness,int length,bool intersections)
        {
            List<Point> path=new List<Point>();if(input==null||input.Count==0)return path;path.Add(input[0]);
            for(int s=1;s<input.Count;s++)
            {
                Point target=input[s];if(target==path[path.Count-1])continue;Point last=path[path.Count-1];
                int dx=Math.Sign(target.X-last.X),dy=Math.Sign(target.Y-last.Y);bool xFirst;
                if(path.Count>=2){Point a=path[path.Count-2],b=path[path.Count-1];xFirst=Math.Abs(b.X-a.X)==1;}else xFirst=Math.Abs(target.X-last.X)>Math.Abs(target.Y-last.Y);
                bool stop=false;
                if(xFirst)
                {
                    if(dx!=0){int y=path[path.Count-1].Y;for(int x=path[path.Count-1].X+dx;x!=target.X+dx;x+=dx)if(!RexProcessPathPoint(path,new Point(x,y),thickness,length,intersections)){stop=true;break;}}
                    if(!stop&&dy!=0)for(int y=path[path.Count-1].Y+dy;y!=target.Y+dy;y+=dy)if(!RexProcessPathPoint(path,new Point(target.X,y),thickness,length,intersections))break;
                }
                else
                {
                    if(dy!=0){int x=path[path.Count-1].X;for(int y=path[path.Count-1].Y+dy;y!=target.Y+dy;y+=dy)if(!RexProcessPathPoint(path,new Point(x,y),thickness,length,intersections)){stop=true;break;}}
                    if(!stop&&dx!=0)for(int x=path[path.Count-1].X+dx;x!=target.X+dx;x+=dx)if(!RexProcessPathPoint(path,new Point(x,target.Y),thickness,length,intersections))break;
                }
            }
            return path;
        }

        private static bool RexProcessPathPoint(List<Point> path,Point pos,int thickness,int length,bool intersections)
        {
            if(path.Count>=2&&path[path.Count-2]==pos){path.RemoveAt(path.Count-1);return true;}
            if(!intersections&&path.Contains(pos))return false;if(!RexCanAppendPath(path,pos,thickness,length))return false;path.Add(pos);return true;
        }

        private static bool RexCanAppendPath(List<Point> path,Point pos,int thickness,int length)
        {
            Point last=path[path.Count-1];int dx=pos.X-last.X,dy=pos.Y-last.Y;if(Math.Abs(dx)+Math.Abs(dy)!=1)return false;
            bool noTurn=path.Count<=thickness/2;if(path.Count>2&&length>1&&path.Count%length!=1)noTurn=true;
            if(path.Count>=thickness)for(int i=path.Count-thickness;i<path.Count-1;i++){RexPathDirs d=RexSequentialDirs(path,i);bool h=(d&(RexPathDirs.Left|RexPathDirs.Right))!=0,v=(d&(RexPathDirs.Up|RexPathDirs.Down))!=0;if(h&&v){noTurn=true;break;}}
            if(path.Count>=2){Point other=path[path.Count-2];if(noTurn&&(last.X-other.X!=dx||last.Y-other.Y!=dy))return false;}return true;
        }

        private static RexPathDirs RexSequentialDirs(List<Point> path,int i)
        {
            Point last=path[path.Count-1],cur=path[i],next=path[0];if(i>0)last=path[i-1];if(i<path.Count-1)next=path[i+1];RexPathDirs d=RexPathDirs.None;
            if((cur.Y==last.Y&&cur.X-1==last.X)||(cur.Y==next.Y&&cur.X-1==next.X))d|=RexPathDirs.Left;
            if((cur.Y==last.Y&&cur.X+1==last.X)||(cur.Y==next.Y&&cur.X+1==next.X))d|=RexPathDirs.Right;
            if((cur.X==last.X&&cur.Y-1==last.Y)||(cur.X==next.X&&cur.Y-1==next.Y))d|=RexPathDirs.Up;
            if((cur.X==last.X&&cur.Y+1==last.Y)||(cur.X==next.X&&cur.Y+1==next.Y))d|=RexPathDirs.Down;return d;
        }

        private static List<RexRefinedSegment> RexBuildLinearSegments(List<Point> path,int thickness,int length)
        {
            List<RexRefinedSegment> r=new List<RexRefinedSegment>();if(path.Count<2)return r;RexPathDirs[] dirs=new RexPathDirs[path.Count];for(int i=0;i<path.Count;i++)dirs[i]=RexSequentialDirs(path,i);
            int first=thickness%2==0?1:0;if(first>=path.Count)return r;int lineStart=first;double grid=thickness%2==0?0.0:0.5,offset=thickness%2==0?-0.5:0.0;
            for(int i=0;i<=path.Count;i++)
            {
                int lineEnd=-1;if(i<path.Count){RexPathDirs d=dirs[i];bool h=(d&(RexPathDirs.Left|RexPathDirs.Right))!=0,v=(d&(RexPathDirs.Up|RexPathDirs.Down))!=0;if(h&&v){RexAddSeg(r,path[i].X+grid,path[i].Y+grid,d,i);lineEnd=i-thickness/2;if(thickness%2==0)lineEnd++;i+=thickness/2;}}else lineEnd=path.Count;
                if(lineEnd>=0&&lineStart<path.Count)
                {
                    int dx,dy;if(lineStart==path.Count-1){dx=path[lineStart].X-path[lineStart-1].X;dy=path[lineStart].Y-path[lineStart-1].Y;}else{dx=path[lineStart+1].X-path[lineStart].X;dy=path[lineStart+1].Y-path[lineStart].Y;}dx=Math.Sign(dx);dy=Math.Sign(dy);
                    if(Math.Abs(dx)+Math.Abs(dy)==1){RexPathDirs straight=dx!=0?RexPathDirs.Left|RexPathDirs.Right:RexPathDirs.Up|RexPathDirs.Down;for(int j=lineStart;j<lineEnd;j+=length){RexPathDirs sd=j==first?dirs[0]:(j+length>=path.Count?dirs[path.Count-1]:straight);RexAddSeg(r,path[j].X+grid+dx*offset,path[j].Y+grid+dy*offset,sd,j);}}
                    lineStart=i+1;
                }
            }return r;
        }

        private static List<RexRefinedSegment> RexBuildComplexSegments(List<Point> path,int thickness)
        {
            List<RexRefinedSegment> r=new List<RexRefinedSegment>();double grid=thickness%2==0?0.0:0.5;Dictionary<Point,RexPathDirs> map=new Dictionary<Point,RexPathDirs>();for(int i=0;i<path.Count;i++)map[path[i]]=RexPathDirs.None;
            List<Point> keys=new List<Point>(map.Keys);for(int i=0;i<keys.Count;i++){Point p=keys[i];RexPathDirs d=RexPathDirs.None;if(map.ContainsKey(new Point(p.X+1,p.Y)))d|=RexPathDirs.Right;if(map.ContainsKey(new Point(p.X,p.Y-1)))d|=RexPathDirs.Up;if(map.ContainsKey(new Point(p.X-1,p.Y)))d|=RexPathDirs.Left;if(map.ContainsKey(new Point(p.X,p.Y+1)))d|=RexPathDirs.Down;map[p]=d;}
            bool found;do{found=false;keys=new List<Point>(map.Keys);for(int i=0;i<keys.Count;i++){Point p=keys[i];RexPathDirs d=map[p];bool h=(d&(RexPathDirs.Left|RexPathDirs.Right))!=0,v=(d&(RexPathDirs.Up|RexPathDirs.Down))!=0;if(h&&v){RexAddSeg(r,p.X+grid,p.Y+grid,d,path.IndexOf(p));map.Remove(p);found=true;break;}}}while(found);
            foreach(KeyValuePair<Point,RexPathDirs> kv in map)RexAddSeg(r,kv.Key.X+grid,kv.Key.Y+grid,kv.Value,path.IndexOf(kv.Key));return r;
        }

        private static void RexAddSeg(List<RexRefinedSegment> r,double cx,double cy,RexPathDirs d,int index)
        {r.Add(new RexRefinedSegment{X=(int)Math.Ceiling(cx)-1,Y=(int)Math.Ceiling(cy)-1,Dirs=d,Index=index});}

        private string RexDirectHeadName(int x,int y,int layer)
        {if(Document==null||Document.Tiles==null||x<0||y<0||x>=Document.Width||y>=Document.Height||layer<0||layer>2)return string.Empty;TileMatrixCell c=Document.Tiles[layer,x,y];return c!=null&&c.IsHead?c.TileName??string.Empty:string.Empty;}

        private bool RexJoinNeighborHead(int x,int y,int layer,RexPathTable table,RexPathDirs direction,int dx,int dy)
        {
            int nx=x+dx,ny=y+dy;if(nx<0||ny<0||nx>=Document.Width||ny>=Document.Height)return false;RexPathDirs old=DirsFromTileName(RexDirectHeadName(nx,ny,layer),table);if(old==RexPathDirs.None)return false;
            RexPathDirs opposite=direction==RexPathDirs.Right?RexPathDirs.Left:direction==RexPathDirs.Left?RexPathDirs.Right:direction==RexPathDirs.Up?RexPathDirs.Down:RexPathDirs.Up;string repl=TileForDirs(table,old|opposite);return !string.IsNullOrWhiteSpace(repl)&&RexReplacePathHead(repl,nx,ny,layer);
        }

        private bool RexReplacePathHead(string name,int x,int y,int layer)
        {
            REXTileDefinition tile=TileDatabase.GetTile(name);if(tile==null){statusLabel.Text="Missing autotile tile: "+name;return false;}TileMatrixCell c=Document.Tiles[layer,x,y];if(c==null||!c.IsHead)return false;
            TileMatrixCell e=RecordTileCellBefore(layer,x,y);e.TileName=tile.Name;e.Group=tile.CategoryIndex+2+(TileDatabase==null?3:TileDatabase.MaterialCategoryCount);e.Sub=tile.SubIndex;e.ChainRaw=tile.HasTag("Chain Holder")?"\"NONE\"":string.Empty;UpdateTileCellAfter(layer,x,y);
            int left=x-tile.CenterX,top=y-tile.CenterY;ForceCanvasBaseRefreshRegion(left,top,left+tile.Width-1,top+tile.Height-1,2);if(PreviewMode)InvalidateGamePreviewLayerRegion("TILES",left,top,left+tile.Width-1,top+tile.Height-1);return true;
        }

        private bool RexSafePlacePathTile(string name,int x,int y,int layer)
        {
            REXTileDefinition tile=TileDatabase.GetTile(name);if(tile==null){statusLabel.Text="Missing autotile tile: "+name;return false;}string error;if(!ValidateTilePlacement(tile,x,y,layer,out error)){statusLabel.Text=error;return false;}
            REXTileDefinition old=SelectedTile;SelectedTile=tile;try{PlaceSelectedTile(x,y,layer);TileMatrixCell h=Document.Tiles[layer,x,y];return h!=null&&h.IsHead&&string.Equals(h.TileName,tile.Name,StringComparison.OrdinalIgnoreCase);}finally{SelectedTile=old;}
        }
    }
}
