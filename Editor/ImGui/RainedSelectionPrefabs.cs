using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Rain_Editor_Xtreme
{
    // Rained 2.5-style single-document prefabs.  Prefabs deliberately feed the existing
    // REX selection/document model; they do not create a second document or browser tab.
    internal sealed partial class MainForm
    {
        private sealed class RexSelectionPrefab
        {
            public int Version = 1;
            public string Kind = string.Empty;
            public List<RexGeometryPrefabCell> Geometry = new();
            public List<RexTilePrefabCell> Tiles = new();
            public string PropsLine = string.Empty;
            public List<RexPropPrefabEditorState> PropEditorState = new();
        }
        private sealed class RexGeometryPrefabCell
        {
            public int Layer, X, Y, Terrain;
            public int[] Features = Array.Empty<int>();
        }
        private sealed class RexTilePrefabCell
        {
            public int Layer, X, Y;
            public string MaterialName = string.Empty;
            public bool IsHead;
            public string TileName = string.Empty;
            public int RootX = -1, RootY = -1, RootLayer = -1, Group, Sub;
            public string ChainRaw = string.Empty;
        }
        private sealed class RexPropPrefabEditorState
        {
            public bool RopeZeroG;
            public bool RopeBezierMode;
            public bool RopeBezierInitialized;
            public float ControlAX, ControlAY, ControlBX, ControlBY;
        }

        private static readonly JsonSerializerOptions RexPrefabJsonOptions = new JsonSerializerOptions
        {
            IncludeFields = true,
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private static string RexPrefabRoot(string kind)
        {
            string safe = string.Equals(kind,"geometry",StringComparison.OrdinalIgnoreCase) ? "Geometry" :
                          string.Equals(kind,"tiles",StringComparison.OrdinalIgnoreCase) ? "Tiles" : "Props";
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "REX", "Prefabs", safe);
        }
        private static string RexSafePrefabName(string name)
        {
            string n=(name??string.Empty).Trim();if(n.Length==0)n="Prefab";
            foreach(char c in Path.GetInvalidFileNameChars())n=n.Replace(c,'_');
            return n.Length>80?n.Substring(0,80):n;
        }
        public string[] ImGuiListSelectionPrefabs(string kind)
        {
            try
            {
                string root=RexPrefabRoot(kind);if(!Directory.Exists(root))return Array.Empty<string>();
                return Directory.GetFiles(root,"*.rexprefab.json",SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileNameWithoutExtension)
                    .Select(x=>x!=null&&x.EndsWith(".rexprefab",StringComparison.OrdinalIgnoreCase)?x.Substring(0,x.Length-10):x)
                    .Where(x=>!string.IsNullOrWhiteSpace(x)).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch{return Array.Empty<string>();}
        }
        private static string RexPrefabPath(string kind,string name)
        {
            string root=RexPrefabRoot(kind);Directory.CreateDirectory(root);
            return Path.Combine(root,RexSafePrefabName(name)+".rexprefab.json");
        }
        private static RexSelectionPrefab RexReadPrefab(string kind,string name)
        {
            string path=RexPrefabPath(kind,name);if(!File.Exists(path))return null;
            try{return JsonSerializer.Deserialize<RexSelectionPrefab>(File.ReadAllText(path),RexPrefabJsonOptions);}catch{return null;}
        }
        public bool ImGuiDeleteSelectionPrefab(string kind,string name)
        {
            try{string p=RexPrefabPath(kind,name);if(File.Exists(p))File.Delete(p);return true;}catch{return false;}
        }

        public bool ImGuiSaveSelectionPrefab(string kind,string name)
        {
            if(Document==null)return false;
            RexSelectionPrefab data=new RexSelectionPrefab{Kind=kind??string.Empty};
            if(string.Equals(kind,"geometry",StringComparison.OrdinalIgnoreCase))
            {
                List<(int layer,Point p)> picked=new();
                for(int l=0;l<3;l++)foreach(Point p in selectedGeometryCells[l])
                    if(p.X>=0&&p.Y>=0&&p.X<Document.Width&&p.Y<Document.Height)picked.Add((l,p));
                if(picked.Count==0){statusLabel.Text="Select geometry cells before saving a prefab";return false;}
                int minX=picked.Min(q=>q.p.X),minY=picked.Min(q=>q.p.Y);
                foreach(var q in picked)
                {
                    GeoCell c=Document.Cells[q.layer,q.p.X,q.p.Y]??new GeoCell();
                    data.Geometry.Add(new RexGeometryPrefabCell{Layer=q.layer,X=q.p.X-minX,Y=q.p.Y-minY,Terrain=c.Terrain,Features=c.Features?.ToArray()??Array.Empty<int>()});
                }
            }
            else if(string.Equals(kind,"tiles",StringComparison.OrdinalIgnoreCase))
            {
                Document.EnsureTilesLoaded();
                HashSet<(int layer,int x,int y)> picked=new();
                for(int l=0;l<3;l++)foreach(Point p in selectedTileCells[l])
                {
                    if(p.X<0||p.Y<0||p.X>=Document.Width||p.Y>=Document.Height)continue;
                    picked.Add((l,p.X,p.Y));
                    TileMatrixCell hit=Document.Tiles[l,p.X,p.Y];
                    if(hit!=null&&hit.HasTile)
                    {
                        int rx=hit.IsHead?p.X:hit.RootX,ry=hit.IsHead?p.Y:hit.RootY,rl=hit.IsHead?l:hit.RootLayer;
                        if(rl<0||rl>2||rx<0||ry<0||rx>=Document.Width||ry>=Document.Height)
                        { statusLabel.Text="Cannot save prefab: selection contains a detached tile body";return false; }
                        RexCollectExistingTileEntity(l,p.X,p.Y,picked);
                    }
                }
                if(picked.Count==0){statusLabel.Text="Select tile/material cells before saving a prefab";return false;}
                int minX=picked.Min(q=>q.x),minY=picked.Min(q=>q.y);
                foreach(var q in picked.OrderBy(q=>q.layer).ThenBy(q=>q.y).ThenBy(q=>q.x))
                {
                    TileMatrixCell c=Document.Tiles[q.layer,q.x,q.y]??new TileMatrixCell();
                    data.Tiles.Add(new RexTilePrefabCell{Layer=q.layer,X=q.x-minX,Y=q.y-minY,MaterialName=c.MaterialName??string.Empty,IsHead=c.IsHead,TileName=c.TileName??string.Empty,
                        RootX=c.RootX<0?-1:c.RootX-minX,RootY=c.RootY<0?-1:c.RootY-minY,RootLayer=c.RootLayer,Group=c.Group,Sub=c.Sub,ChainRaw=c.ChainRaw??string.Empty});
                }
            }
            else if(string.Equals(kind,"props",StringComparison.OrdinalIgnoreCase))
            {
                List<RexPropData> picked=new();
                if(Document.Props!=null)foreach(int i in selectedPropIndices.OrderBy(x=>x))if(i>=0&&i<Document.Props.Count)picked.Add(Document.Props[i].Clone());
                if(picked.Count==0&&GetSelectedProp()!=null)picked.Add(GetSelectedProp().Clone());
                if(picked.Count==0){statusLabel.Text="Select one or more props before saving a prefab";return false;}
                float minX=float.MaxValue,minY=float.MaxValue;
                foreach(RexPropData p in picked)
                {
                    if(p.Quad!=null)foreach(PointF q in p.Quad){minX=Math.Min(minX,q.X);minY=Math.Min(minY,q.Y);}
                    if(p.RopePoints!=null)foreach(PointF q in p.RopePoints){minX=Math.Min(minX,q.X);minY=Math.Min(minY,q.Y);}
                }
                if(float.IsInfinity(minX)||minX==float.MaxValue){minX=0;minY=0;}
                foreach(RexPropData p in picked)
                {
                    p.Translate(-minX,-minY);
                    data.PropEditorState.Add(new RexPropPrefabEditorState
                    {
                        RopeZeroG=p.RopeZeroG,RopeBezierMode=p.RopeBezierMode,RopeBezierInitialized=p.RopeBezierInitialized,
                        ControlAX=p.RopeBezierControlA.X,ControlAY=p.RopeBezierControlA.Y,ControlBX=p.RopeBezierControlB.X,ControlBY=p.RopeBezierControlB.Y
                    });
                }
                data.PropsLine=RexPropsText.SerializeLine(picked,0);
            }
            else return false;
            try
            {
                File.WriteAllText(RexPrefabPath(kind,name),JsonSerializer.Serialize(data,RexPrefabJsonOptions));
                statusLabel.Text="Saved "+kind+" prefab: "+RexSafePrefabName(name);return true;
            }
            catch(Exception ex){statusLabel.Text="Prefab save failed: "+ex.Message;return false;}
        }

        private bool RexPrefabMouseAnchor(out float fx,out float fy)
        {
            fx=fy=0;if(canvas!=null&&canvas.ImGuiTryGetMouseTile(out fx,out fy))return true;
            // Clicking a prefab happens in the inspector, so use the last valid canvas hover
            // before falling back to room center. This mirrors tool placement much better.
            if(canvas!=null&&canvas.ImGuiTryGetLastMouseTile(out fx,out fy))return true;
            if(Document!=null){fx=Document.Width*.5f;fy=Document.Height*.5f;return true;}return false;
        }
        private void RexCollectExistingTileEntity(int layer,int x,int y,HashSet<(int layer,int x,int y)> cells)
        {
            if(Document?.Tiles==null||layer<0||layer>2||x<0||y<0||x>=Document.Width||y>=Document.Height)return;
            TileMatrixCell hit=Document.Tiles[layer,x,y];if(hit==null||!hit.HasTile){cells.Add((layer,x,y));return;}
            int rx=hit.IsHead?x:hit.RootX,ry=hit.IsHead?y:hit.RootY,rl=hit.IsHead?layer:hit.RootLayer;
            TileMatrixCell root=rl>=0&&rl<3&&rx>=0&&ry>=0&&rx<Document.Width&&ry<Document.Height?Document.Tiles[rl,rx,ry]:null;
            REXTileDefinition def=root!=null&&root.IsHead&&TileDatabase!=null?TileDatabase.GetTile(root.TileName??string.Empty):null;
            if(def!=null)
            {
                int left=rx-def.CenterX,top=ry-def.CenterY;
                for(int l=0;l<3;l++)for(int xx=Math.Max(0,left);xx<=Math.Min(Document.Width-1,left+def.Width-1);xx++)
                    for(int yy=Math.Max(0,top);yy<=Math.Min(Document.Height-1,top+def.Height-1);yy++)
                    {
                        TileMatrixCell c=Document.Tiles[l,xx,yy];if(c==null)continue;
                        if((l==rl&&xx==rx&&yy==ry&&c.IsHead)||(c.RootLayer==rl&&c.RootX==rx&&c.RootY==ry))cells.Add((l,xx,yy));
                    }
            }
            else
            {
                // Corrupt/custom fallback: only then pay for the full-room scan.
                for(int l=0;l<3;l++)for(int xx=0;xx<Document.Width;xx++)for(int yy=0;yy<Document.Height;yy++)
                {
                    TileMatrixCell c=Document.Tiles[l,xx,yy];if(c==null)continue;
                    if((l==rl&&xx==rx&&yy==ry&&c.IsHead)||(c.RootLayer==rl&&c.RootX==rx&&c.RootY==ry))cells.Add((l,xx,yy));
                }
            }
            cells.Add((layer,x,y));
        }

        public bool ImGuiApplySelectionPrefab(string kind,string name)
        {
            if(Document==null)return false;RexSelectionPrefab data=RexReadPrefab(kind,name);if(data==null){statusLabel.Text="Could not load prefab: "+name;return false;}
            float afx,afy;if(!RexPrefabMouseAnchor(out afx,out afy))return false;int ax=(int)Math.Floor(afx),ay=(int)Math.Floor(afy);
            if(string.Equals(kind,"geometry",StringComparison.OrdinalIgnoreCase))
            {
                List<RexGeometryPrefabCell> cells=data.Geometry??new List<RexGeometryPrefabCell>();
                if(cells.Count==0)return false;
                foreach(RexGeometryPrefabCell s in cells)
                {
                    int x=ax+s.X,y=ay+s.Y;
                    if(x<0||y<0||x>=Document.Width||y>=Document.Height)
                    { statusLabel.Text="Prefab does not fit inside the room";return false; }
                }
                EditCommand cmd=new EditCommand();for(int l=0;l<3;l++)selectedGeometryCells[l].Clear();
                foreach(RexGeometryPrefabCell s in cells)
                {
                    int x=ax+s.X,y=ay+s.Y,l=Math.Clamp(s.Layer,0,2);
                    GeoCell before=Document.Cells[l,x,y]?.Clone()??new GeoCell();GeoCell after=new GeoCell{Terrain=s.Terrain,Features=new List<int>(s.Features??Array.Empty<int>())};after.NormalizeShortcutEntranceMarker();
                    Document.Cells[l,x,y]=after;cmd.Changes.Add(new CellChange{Layer=l,X=x,Y=y,Before=before,After=after.Clone()});selectedGeometryCells[l].Add(new Point(x,y));
                }
                if(cmd.Changes.Count==0)return false;PushEditUndo(cmd);MarkDirty();ForceCanvasBaseRefresh(true);statusLabel.Text="Placed geometry prefab: "+name;return true;
            }
            if(string.Equals(kind,"tiles",StringComparison.OrdinalIgnoreCase))
            {
                Document.EnsureTilesLoaded();List<RexTilePrefabCell> prefabCells=data.Tiles??new List<RexTilePrefabCell>();if(prefabCells.Count==0)return false;
                foreach(RexTilePrefabCell s in prefabCells)
                {
                    int x=ax+s.X,y=ay+s.Y;
                    if(x<0||y<0||x>=Document.Width||y>=Document.Height)
                    { statusLabel.Text="Prefab does not fit inside the room";return false; }
                    if(s.RootX>=0)
                    {
                        int rx=ax+s.RootX,ry=ay+s.RootY;
                        if(s.RootLayer<0||s.RootLayer>2||rx<0||ry<0||rx>=Document.Width||ry>=Document.Height)
                        { statusLabel.Text="Prefab contains an invalid tile root reference";return false; }
                    }
                }
                HashSet<(int layer,int x,int y)> affected=new();
                foreach(RexTilePrefabCell s in prefabCells)
                {int x=ax+s.X,y=ay+s.Y,l=Math.Clamp(s.Layer,0,2);RexCollectExistingTileEntity(l,x,y,affected);affected.Add((l,x,y));}
                Dictionary<(int layer,int x,int y),TileMatrixCell> before=affected.ToDictionary(k=>k,k=>Document.Tiles[k.layer,k.x,k.y]?.Clone());
                // Clear only tile state from complete pre-existing entities. A cell can carry
                // material independently of a tile, so replacing the whole cell would silently
                // erase that material when an old multi-cell tile is displaced by a prefab.
                foreach(var k in affected)
                {
                    TileMatrixCell oldCell=Document.Tiles[k.layer,k.x,k.y];
                    if(oldCell?.HasTile!=true)continue;
                    TileMatrixCell cleared=oldCell.Clone();
                    cleared.ClearTile();
                    Document.Tiles[k.layer,k.x,k.y]=TileCellIsEmpty(cleared)?null:cleared;
                }
                for(int l=0;l<3;l++)selectedTileCells[l].Clear();
                foreach(RexTilePrefabCell s in prefabCells)
                {
                    int x=ax+s.X,y=ay+s.Y,l=Math.Clamp(s.Layer,0,2);
                    TileMatrixCell c=new TileMatrixCell{MaterialName=s.MaterialName??string.Empty,IsHead=s.IsHead,TileName=s.TileName??string.Empty,RootX=s.RootX<0?-1:ax+s.RootX,RootY=s.RootY<0?-1:ay+s.RootY,RootLayer=s.RootLayer,Group=s.Group,Sub=s.Sub,ChainRaw=s.ChainRaw??string.Empty};
                    Document.Tiles[l,x,y]=TileCellIsEmpty(c)?null:c;selectedTileCells[l].Add(new Point(x,y));affected.Add((l,x,y));
                }
                EditCommand cmd=new EditCommand();foreach(var k in affected)
                {
                    before.TryGetValue(k,out TileMatrixCell b);TileMatrixCell a=Document.Tiles[k.layer,k.x,k.y]?.Clone();if(!SameTileCellValue(b,a))cmd.Changes.Add(new CellChange{Layer=k.layer,X=k.x,Y=k.y,TileBefore=b??new TileMatrixCell(),TileAfter=a??new TileMatrixCell()});
                }
                if(cmd.Changes.Count==0)return false;PushEditUndo(cmd);Document.TilesDirty=true;MarkDirty();if(canvas!=null)canvas.ImGuiInvalidateTileRenderIndex();ForceCanvasBaseRefresh(true);statusLabel.Text="Placed tile prefab: "+name;return true;
            }
            if(string.Equals(kind,"props",StringComparison.OrdinalIgnoreCase))
            {
                if(string.IsNullOrWhiteSpace(data.PropsLine)||propCatalog==null)return false;List<RexPropData> add=RexPropsText.ParseLine(data.PropsLine,propCatalog);if(add==null||add.Count==0)return false;
                Document.Props??=new List<RexPropData>();List<RexPropData> before=CloneProps(Document.Props);int selectedBefore=selectedPropIndex;selectedPropIndices.Clear();
                for(int i=0;i<add.Count;i++)
                {
                    RexPropData p=add[i];
                    if(data.PropEditorState!=null&&i<data.PropEditorState.Count&&p.Definition!=null&&p.Definition.IsRope)
                    {
                        RexPropPrefabEditorState st=data.PropEditorState[i];p.RopeZeroG=st.RopeZeroG;p.RopeBezierMode=st.RopeBezierMode;p.RopeBezierInitialized=st.RopeBezierInitialized;
                        p.RopeBezierControlA=new PointF(st.ControlAX,st.ControlAY);p.RopeBezierControlB=new PointF(st.ControlBX,st.ControlBY);
                    }
                    p.Translate(afx,afy);Document.Props.Add(p);selectedPropIndices.Add(Document.Props.Count-1);
                }
                selectedPropIndex=Document.Props.Count-1;
                PushPropChange(before,selectedBefore);if(canvas!=null)canvas.ImGuiInvalidatePropRenderCache();statusLabel.Text="Placed prop prefab: "+name;return true;
            }
            return false;
        }
    }
}
