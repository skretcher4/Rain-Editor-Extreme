using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NLua;

namespace Rain_Editor_Xtreme
{
    // Lightweight Rained-compatible scripting host.  It deliberately attaches to REX's existing
    // single-document editor rather than importing Rained's multi-document/tab architecture.
    internal sealed partial class MainForm
    {
        public void ImGuiExecuteRainedLuaScript(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            try
            {
                using Lua lua = new Lua();
                string scriptDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? Environment.CurrentDirectory;

                lua["__rex_open_level"] = (Action<string>)(p => { if (!string.IsNullOrWhiteSpace(p)) ImGuiOpenPath(Path.GetFullPath(p)); });
                lua["__rex_save_level"] = (Action<string>)(p => {
                    if (Document == null) return;
                    if (string.IsNullOrWhiteSpace(p)) ImGuiSave();
                    else ImGuiSaveAsPath(Path.GetFullPath(p));
                });
                lua["__rex_level_path"] = (Func<string>)(() => Document?.FilePath ?? string.Empty);
                lua["__rex_level_name"] = (Func<string>)(() => string.IsNullOrWhiteSpace(Document?.FilePath) ? "Untitled" : Path.GetFileNameWithoutExtension(Document.FilePath));
                lua["__rex_level_width"] = (Func<int>)(() => Document?.Width ?? 0);
                lua["__rex_level_height"] = (Func<int>)(() => Document?.Height ?? 0);
                lua["__rex_level_in_bounds"] = (Func<double,double,bool>)((x,y) => Document != null && x >= 0 && y >= 0 && x < Document.Width && y < Document.Height);
                lua["__rex_level_get_bool"] = (Func<string,bool>)(key => key switch {
                    "defaultMedium" => Document?.DefaultMedium ?? false,
                    "hasSunlight" => Document?.HasSunlight ?? false,
                    "hasWater" => Document?.HasWater ?? false,
                    "isWaterInFront" => Document?.WaterInFront ?? false,
                    _ => false });
                lua["__rex_level_get_int"] = (Func<string,int>)(key => key switch {
                    "waterLevel" => Document?.WaterLevel ?? 0, "tileSeed" => Document?.TileSeed ?? 0,
                    "borderLeft" => Document?.BufferLeft ?? 0, "borderTop" => Document?.BufferTop ?? 0,
                    "borderRight" => Document?.BufferRight ?? 0, "borderBottom" => Document?.BufferBottom ?? 0, _ => 0 });
                lua["__rex_level_set_bool"] = (Action<string,bool>)((key,value) => {
                    if(Document==null)return; switch(key){case "defaultMedium":Document.DefaultMedium=value;break;case "hasSunlight":Document.HasSunlight=value;break;case "hasWater":Document.HasWater=value;break;case "isWaterInFront":Document.WaterInFront=value;break;default:return;} MarkDirty();ForceCanvasBaseRefresh(true); });
                lua["__rex_level_set_int"] = (Action<string,double>)((key,value) => {
                    if(Document==null)return;int v=(int)Math.Round(value);switch(key){case "waterLevel":Document.WaterLevel=Math.Max(0,v);break;case "tileSeed":Document.TileSeed=Math.Clamp(v,0,400);break;case "borderLeft":Document.BufferLeft=Math.Max(0,v);break;case "borderTop":Document.BufferTop=Math.Max(0,v);break;case "borderRight":Document.BufferRight=Math.Max(0,v);break;case "borderBottom":Document.BufferBottom=Math.Max(0,v);break;default:return;}MarkDirty();ForceCanvasBaseRefresh(true); });
                lua["__rex_history_undo"] = (Action)(ImGuiUndo);
                lua["__rex_history_redo"] = (Action)(ImGuiRedo);
                lua["__rex_effect_add"] = (Action<string>)(name => { if (!string.IsNullOrWhiteSpace(name)) AddEffectFromCatalog(name); });
                lua["__rex_effect_count"] = (Func<int>)(() => Document?.Effects?.Count ?? 0);
                lua["__rex_prop_count"] = (Func<int>)(() => Document?.Props?.Count ?? 0);
                lua["__rex_camera_count"] = (Func<int>)(() => Document?.Cameras?.Count ?? 0);
                // Rained Lua API 4.4 database/file-system bridge.  Keep transport values simple
                // for NLua, then reconstruct ordinary Lua values in the bootstrap below.
                lua["__rex_tiles_has_tile"] = (Func<string,bool>)(name => TileDatabase?.GetTile(name ?? string.Empty) != null);
                lua["__rex_tiles_is_installed"] = (Func<string,bool>)(name => TileDatabase?.GetTile(name ?? string.Empty) != null);
                lua["__rex_tiles_catalog_text"] = (Func<string>)(() => TileDatabase == null ? string.Empty : string.Join("\n", TileDatabase.Categories.SelectMany(c => c.Tiles).Select(t => t.Name)));
                lua["__rex_tiles_categories_text"] = (Func<string>)(() => TileDatabase == null ? string.Empty : string.Join("\n", TileDatabase.Categories.Select(c => c.Name)));
                lua["__rex_tiles_category_exists"] = (Func<string,bool>)(category => TileDatabase != null && TileDatabase.Categories.Any(c => string.Equals(c.Name, category ?? string.Empty, StringComparison.OrdinalIgnoreCase)));
                lua["__rex_tiles_in_category_text"] = (Func<string,string>)(category => {
                    if (TileDatabase == null) return string.Empty;
                    REXTileCategoryLite cat = TileDatabase.Categories.FirstOrDefault(c => string.Equals(c.Name, category ?? string.Empty, StringComparison.OrdinalIgnoreCase));
                    return cat == null ? string.Empty : string.Join("\n", cat.Tiles.Select(t => t.Name));
                });
                lua["__rex_tile_info_str"] = (Func<string,string,string>)((name,key) => ImGuiLuaTileInfoString(name,key));
                lua["__rex_tile_info_int"] = (Func<string,string,int>)((name,key) => ImGuiLuaTileInfoInt(name,key));
                lua["__rex_tile_specs_text"] = (Func<string,bool,string>)((name,second) => ImGuiLuaTileSpecsText(name,second));
                lua["__rex_autotile_path"] = (Func<string,double,string,string,bool>)((spec,layer,segments,modifier) => ImGuiLuaAutotilePath(spec,(int)layer,segments,modifier));
                lua["__rex_tile_at"] = (Func<double,double,double,string>)((x,y,layer) => ImGuiLuaTileAt((int)x,(int)y,(int)layer));
                lua["__rex_tile_head"] = (Func<double,double,double,bool>)((x,y,layer) => ImGuiLuaHasTileHead((int)x,(int)y,(int)layer));
                lua["__rex_tile_place"] = (Func<string,double,double,double,string,bool>)((name,x,y,layer,modifier) => ImGuiLuaPlaceTile(name,(int)x,(int)y,(int)layer,modifier));
                lua["__rex_tile_place_status"] = (Func<string,double,double,double,string,string>)((name,x,y,layer,modifier) => ImGuiLuaPlaceTileStatus(name,(int)x,(int)y,(int)layer,modifier));
                lua["__rex_tile_delete"] = (Action<double,double,double,bool>)((x,y,layer,removeGeo) => ImGuiLuaDeleteTile((int)x,(int)y,(int)layer,removeGeo));

                lua["__rex_material_default_name"] = (Func<string>)(() => Document?.DefaultMaterial ?? string.Empty);
                lua["__rex_material_default_id"] = (Func<int>)(() => MaterialDatabase?.Find(Document?.DefaultMaterial ?? string.Empty)?.ID ?? -1);
                lua["__rex_material_set_name"] = (Func<string,bool>)(ImGuiLuaSetDefaultMaterialName);
                lua["__rex_material_set_id"] = (Func<double,bool>)(id => ImGuiLuaSetDefaultMaterialId((int)id));
                lua["__rex_material_has"] = (Func<string,bool>)(name => MaterialDatabase?.Find(name ?? string.Empty) != null);
                lua["__rex_material_catalog_text"] = (Func<string>)(() => MaterialDatabase == null ? string.Empty : string.Join("\n", MaterialDatabase.Categories.SelectMany(c => c.Materials).Select(m => m.Name)));
                lua["__rex_material_categories_text"] = (Func<string>)(() => MaterialDatabase == null ? string.Empty : string.Join("\n", MaterialDatabase.Categories.Select(c => c.Name)));
                lua["__rex_material_category_exists"] = (Func<string,bool>)(category => MaterialDatabase != null && MaterialDatabase.Categories.Any(c => string.Equals(c.Name, category ?? string.Empty, StringComparison.OrdinalIgnoreCase)));
                lua["__rex_materials_in_category_text"] = (Func<string,string>)(category => {
                    if (MaterialDatabase == null) return string.Empty;
                    REXMaterialCategoryLite cat = MaterialDatabase.Categories.FirstOrDefault(c => string.Equals(c.Name, category ?? string.Empty, StringComparison.OrdinalIgnoreCase));
                    return cat == null ? string.Empty : string.Join("\n", cat.Materials.Select(m => m.Name));
                });
                lua["__rex_material_id"] = (Func<string,int>)(name => MaterialDatabase?.Find(name ?? string.Empty)?.ID ?? -1);
                lua["__rex_material_name"] = (Func<double,string>)(id => ImGuiLuaMaterialName((int)id));

                lua["__rex_document_count"] = (Func<int>)(() => Document == null ? 0 : 1);
                lua["__rex_asset_dir"] = (Func<string>)(() => Path.Combine(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..")),"Assets"));
                lua["__rex_config_dir"] = (Func<string>)(() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Settings"));
                lua["__rex_data_dir"] = (Func<string>)(() => TileDatabase?.DataRoot ?? string.Empty);
                lua["__rex_getcwd"] = (Func<string>)(() => Environment.CurrentDirectory);
                lua["__rex_mkdir"] = (Action<string>)(p => { if (!string.IsNullOrWhiteSpace(p)) Directory.CreateDirectory(p); });
                lua["__rex_rmdir"] = (Action<string,bool>)((p,recursive) => { if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p)) Directory.Delete(p, recursive); });
                lua["__rex_list_text"] = (Func<string,string,string>)((p,filter) => ImGuiLuaDirectoryList(p,filter,0));
                lua["__rex_listfiles_text"] = (Func<string,string,string>)((p,filter) => ImGuiLuaDirectoryList(p,filter,1));
                lua["__rex_listdirs_text"] = (Func<string,string,string>)((p,filter) => ImGuiLuaDirectoryList(p,filter,2));
                lua["__rex_getname"] = (Func<string>)(ImGuiLuaOsName);
                lua["__rex_status"] = (Action<string>)(text => { if (statusLabel != null) statusLabel.Text = text ?? string.Empty; });

                lua.DoString("package.path = " + LuaQuote(Path.Combine(scriptDir, "?.lua").Replace('\\','/')) + " .. ';' .. package.path");
                lua.DoString(RainedLuaBootstrap);
                lua.DoFile(path);
                if (statusLabel != null) statusLabel.Text = "Executed Lua script: " + Path.GetFileName(path);
            }
            catch (Exception ex)
            {
                if (statusLabel != null) statusLabel.Text = "Lua script failed: " + ex.Message;
            }
        }

        private static string ImGuiLuaOsName()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return "windows";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return "darwin";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return "linux";
            return "unknown";
        }

        private static string ImGuiLuaDirectoryList(string path, string filter, int kind)
        {
            try
            {
                path = string.IsNullOrWhiteSpace(path) ? "." : path;
                filter = string.IsNullOrWhiteSpace(filter) ? "*" : filter;
                if (!Directory.Exists(path)) return string.Empty;
                IEnumerable<string> items = kind == 1 ? Directory.EnumerateFiles(path, filter) :
                    kind == 2 ? Directory.EnumerateDirectories(path, filter) : Directory.EnumerateFileSystemEntries(path, filter);
                // Materialize while the call is active so no Directory.Enumerate* resource survives
                // into the Lua iterator closure (same leak class fixed by Rained 2.5.1).
                return string.Join("\n", items.ToArray());
            }
            catch { return string.Empty; }
        }

        private string ImGuiLuaTileInfoString(string name, string key)
        {
            REXTileDefinition tile=TileDatabase?.GetTile(name??string.Empty);
            if(tile==null)return string.Empty;
            return (key??string.Empty) switch
            {
                "name" => tile.Name??string.Empty,
                "category" => tile.Category?.Name??string.Empty,
                _ => string.Empty
            };
        }

        private int ImGuiLuaTileInfoInt(string name, string key)
        {
            REXTileDefinition tile=TileDatabase?.GetTile(name??string.Empty);
            if(tile==null)return int.MinValue;
            return (key??string.Empty) switch
            {
                "width" => tile.Width,
                "height" => tile.Height,
                "bfTiles" => tile.BfTiles,
                "centerX" => tile.CenterX,
                "centerY" => tile.CenterY,
                _ => int.MinValue
            };
        }

        private string ImGuiLuaTileSpecsText(string name, bool second)
        {
            REXTileDefinition tile=TileDatabase?.GetTile(name??string.Empty);
            if(tile==null||second&&!tile.HasSecondLayer)return string.Empty;
            int[,] req=second?tile.Requirements2:tile.Requirements;
            if(req==null)return string.Empty;
            List<string> vals=new List<string>(Math.Max(0,tile.Width*tile.Height));
            for(int x=0;x<tile.Width;x++)for(int y=0;y<tile.Height;y++)
                vals.Add(req[x,y].ToString(System.Globalization.CultureInfo.InvariantCulture));
            return string.Join(",",vals);
        }

        private bool ImGuiLuaAutotilePath(string spec, int luaLayer, string segmentText, string modifier)
        {
            if(Document==null||TileDatabase==null||luaLayer<1||luaLayer>3)return false;
            string[] f=(spec??string.Empty).Split('\x1f');
            if(f.Length<17)return false;
            RexPathTable table=new RexPathTable
            {
                LD=f[0],LU=f[1],RD=f[2],RU=f[3],Vertical=f[4],Horizontal=f[5],
                TR=f[6],TU=f[7],TL=f[8],TD=f[9],X=f[10],
                CapRight=f[11],CapUp=f[12],CapLeft=f[13],CapDown=f[14],
                AllowJunctions=string.Equals(f[15],"true",StringComparison.OrdinalIgnoreCase),
                PlaceCaps=string.Equals(f[16],"true",StringComparison.OrdinalIgnoreCase)
            };
            string validation;
            if(!RexValidatePathTable(table,1,1,out validation))
            {
                if(statusLabel!=null)statusLabel.Text=validation;
                return false;
            }
            List<(int X,int Y,RexPathDirs Dirs)> segments=new List<(int,int,RexPathDirs)>();
            foreach(string raw in (segmentText??string.Empty).Split(';',StringSplitOptions.RemoveEmptyEntries))
            {
                string[] p=raw.Split(',');
                if(p.Length!=3||!int.TryParse(p[0],out int x)||!int.TryParse(p[1],out int y)||!int.TryParse(p[2],out int mask))continue;
                segments.Add((x,y,(RexPathDirs)(mask&15)));
            }
            if(segments.Count==0)return false;

            bool oldForce=tileForcePlacementHeld,oldGeometry=tileAutoSolidHeld;
            bool started=currentStroke==null;
            try
            {
                string mode=(modifier??string.Empty).Trim().ToLowerInvariant();
                tileForcePlacementHeld=mode=="force";
                tileAutoSolidHeld=mode=="geometry";
                if(started)BeginStroke();
                int layer=luaLayer-1;
                bool any=false;
                for(int i=0;i<segments.Count;i++)
                {
                    var seg=segments[i];
                    if(seg.X<0||seg.Y<0||seg.X>=Document.Width||seg.Y>=Document.Height)continue;
                    RexPathDirs dirs=seg.Dirs;
                    if(table.AllowJunctions)
                    {
                        RexPathDirs existing=DirsFromTileName(RexDirectHeadName(seg.X,seg.Y,layer),table);
                        if(existing!=RexPathDirs.None)
                        {
                            string merged=TileForDirs(table,existing|dirs);
                            if(!string.IsNullOrWhiteSpace(merged)&&RexReplacePathHead(merged,seg.X,seg.Y,layer))any=true;
                            continue;
                        }
                        if((dirs&RexPathDirs.Right)==0&&RexJoinNeighborHead(seg.X,seg.Y,layer,table,RexPathDirs.Right,1,0))dirs|=RexPathDirs.Right;
                        if((dirs&RexPathDirs.Up)==0&&RexJoinNeighborHead(seg.X,seg.Y,layer,table,RexPathDirs.Up,0,-1))dirs|=RexPathDirs.Up;
                        if((dirs&RexPathDirs.Left)==0&&RexJoinNeighborHead(seg.X,seg.Y,layer,table,RexPathDirs.Left,-1,0))dirs|=RexPathDirs.Left;
                        if((dirs&RexPathDirs.Down)==0&&RexJoinNeighborHead(seg.X,seg.Y,layer,table,RexPathDirs.Down,0,1))dirs|=RexPathDirs.Down;
                    }
                    string tileName=TileForDirs(table,dirs);
                    if(!string.IsNullOrWhiteSpace(tileName)&&RexSafePlacePathTile(tileName,seg.X,seg.Y,layer))any=true;
                }
                return any;
            }
            finally
            {
                if(started&&currentStroke!=null)EndStroke();
                tileForcePlacementHeld=oldForce;tileAutoSolidHeld=oldGeometry;
            }
        }

        private string ImGuiLuaTileAt(int x, int y, int luaLayer)
        {
            if (Document == null || Document.Tiles == null || luaLayer < 1 || luaLayer > 3 || x < 0 || y < 0 || x >= Document.Width || y >= Document.Height) return string.Empty;
            int layer = luaLayer - 1;
            TileMatrixCell c = Document.Tiles[layer, x, y];
            if (c == null || !c.HasTile) return string.Empty;
            if (c.IsHead) return c.TileName ?? string.Empty;
            if (c.RootLayer < 0 || c.RootLayer > 2 || c.RootX < 0 || c.RootY < 0 || c.RootX >= Document.Width || c.RootY >= Document.Height) return string.Empty;
            TileMatrixCell root = Document.Tiles[c.RootLayer, c.RootX, c.RootY];
            return root != null && root.IsHead ? root.TileName ?? string.Empty : string.Empty;
        }

        private bool ImGuiLuaHasTileHead(int x, int y, int luaLayer)
        {
            if (Document == null || Document.Tiles == null || luaLayer < 1 || luaLayer > 3 || x < 0 || y < 0 || x >= Document.Width || y >= Document.Height) return false;
            TileMatrixCell c = Document.Tiles[luaLayer - 1, x, y];
            return c != null && c.IsHead;
        }

        private string ImGuiLuaPlaceTileStatus(string name, int x, int y, int luaLayer, string modifier)
        {
            if (Document == null) return "out of bounds";
            if (luaLayer < 1 || luaLayer > 3) return "out of bounds";
            REXTileDefinition tile = TileDatabase?.GetTile(name ?? string.Empty);
            if (tile == null) return "unknown tile";
            bool oldForce=tileForcePlacementHeld, oldGeometry=tileAutoSolidHeld;
            REXTileDefinition oldSelected=SelectedTile;
            bool started=currentStroke==null;
            try
            {
                string mode=(modifier??string.Empty).Trim().ToLowerInvariant();
                tileForcePlacementHeld=mode=="force"; tileAutoSolidHeld=mode=="geometry"; SelectedTile=tile;
                string error;
                if(!ValidateTilePlacement(tile,x,y,luaLayer-1,out error))
                {
                    string e=(error??string.Empty).ToLowerInvariant();
                    if(e.Contains("overlap"))return "overlap";
                    if(e.Contains("geometry"))return "geometry";
                    if(e.Contains("bound"))return "out of bounds";
                    return "overlap";
                }
                if(started)BeginStroke();
                PlaceSelectedTile(x,y,luaLayer-1);
                TileMatrixCell head=Document.Tiles[luaLayer-1,x,y];
                return head!=null&&head.IsHead&&string.Equals(head.TileName,tile.Name,StringComparison.OrdinalIgnoreCase)?string.Empty:"overlap";
            }
            finally
            {
                if(started&&currentStroke!=null)EndStroke();
                SelectedTile=oldSelected; tileForcePlacementHeld=oldForce; tileAutoSolidHeld=oldGeometry;
            }
        }

        private bool ImGuiLuaPlaceTile(string name, int x, int y, int luaLayer, string modifier)
        {
            if (Document == null || TileDatabase == null || luaLayer < 1 || luaLayer > 3) return false;
            REXTileDefinition tile = TileDatabase.GetTile(name ?? string.Empty);
            if (tile == null) return false;
            bool oldForce = tileForcePlacementHeld, oldGeometry = tileAutoSolidHeld;
            REXTileDefinition oldSelected = SelectedTile;
            bool started = currentStroke == null;
            try
            {
                string mode = (modifier ?? string.Empty).Trim().ToLowerInvariant();
                tileForcePlacementHeld = mode == "force";
                tileAutoSolidHeld = mode == "geometry";
                SelectedTile = tile;
                string error;
                if (!ValidateTilePlacement(tile, x, y, luaLayer - 1, out error)) return false;
                if (started) BeginStroke();
                PlaceSelectedTile(x, y, luaLayer - 1);
                TileMatrixCell head = Document.Tiles[luaLayer - 1, x, y];
                return head != null && head.IsHead && string.Equals(head.TileName, tile.Name, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                if (started && currentStroke != null) EndStroke();
                SelectedTile = oldSelected;
                tileForcePlacementHeld = oldForce;
                tileAutoSolidHeld = oldGeometry;
            }
        }

        private void ImGuiLuaDeleteTile(int x, int y, int luaLayer, bool removeGeo)
        {
            if (Document == null || Document.Tiles == null || luaLayer < 1 || luaLayer > 3 || x < 0 || y < 0 || x >= Document.Width || y >= Document.Height) return;
            int layer = luaLayer - 1;
            TileMatrixCell hit = Document.Tiles[layer, x, y];
            if (hit == null || !hit.HasTile) return;
            int rootX = hit.IsHead ? x : hit.RootX, rootY = hit.IsHead ? y : hit.RootY, rootLayer = hit.IsHead ? layer : hit.RootLayer;
            REXTileDefinition tile = rootLayer >= 0 && rootLayer < 3 && rootX >= 0 && rootY >= 0 && rootX < Document.Width && rootY < Document.Height
                ? TileDatabase?.GetTile(Document.Tiles[rootLayer, rootX, rootY]?.TileName ?? string.Empty) : null;
            bool started = currentStroke == null;
            if (started) BeginStroke();
            try
            {
                RemoveTileAt(x, y, layer);
                if (removeGeo && tile != null)
                {
                    int left = rootX - tile.CenterX, top = rootY - tile.CenterY;
                    for (int tx = 0; tx < tile.Width; tx++) for (int ty = 0; ty < tile.Height; ty++)
                    {
                        int gx = left + tx, gy = top + ty;
                        if (gx < 0 || gy < 0 || gx >= Document.Width || gy >= Document.Height) continue;
                        if (tile.Requirements[tx, ty] >= 0) SetGeometryTerrainInCurrentStroke(rootLayer, gx, gy, 0);
                        if (rootLayer < 2 && tile.Requirements2[tx, ty] >= 0) SetGeometryTerrainInCurrentStroke(rootLayer + 1, gx, gy, 0);
                    }
                }
            }
            finally { if (started && currentStroke != null) EndStroke(); }
        }

        private bool ImGuiLuaSetDefaultMaterialName(string name)
        {
            REXMaterialDefinitionLite material = MaterialDatabase?.Find(name ?? string.Empty);
            if (Document == null || material == null) return false;
            Document.DefaultMaterial = material.Name; MarkDirty(); ForceCanvasBaseRefresh(true); return true;
        }

        private bool ImGuiLuaSetDefaultMaterialId(int id)
        {
            if (Document == null || MaterialDatabase == null) return false;
            foreach (REXMaterialCategoryLite category in MaterialDatabase.Categories)
                foreach (REXMaterialDefinitionLite material in category.Materials)
                    if (material.ID == id) { Document.DefaultMaterial = material.Name; MarkDirty(); ForceCanvasBaseRefresh(true); return true; }
            return false;
        }

        private string ImGuiLuaMaterialName(int id)
        {
            if (MaterialDatabase == null) return string.Empty;
            foreach (REXMaterialCategoryLite category in MaterialDatabase.Categories)
                foreach (REXMaterialDefinitionLite material in category.Materials)
                    if (material.ID == id) return material.Name ?? string.Empty;
            return string.Empty;
        }

        private static string LuaQuote(string text)
        {
            text ??= string.Empty;
            return "'" + text.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "\\r").Replace("\n", "\\n") + "'";
        }

        // Keep the public names and module layout that normal Rained utility scripts expect for
        // document/file/history access.  REX-only/unsupported calls simply are not invented.
        private const string RainedLuaBootstrap = @"
rained = rained or {}
rained.apiVersion = '4.4.0-rex'
rained.scriptParams = rained.scriptParams or {}
rained.getVersion = function() return 'v0.1.0' end
rained.getApiVersion = function() return 4,4,0 end
rained.isBatchMode = function() return false end
rained.getAssetDirectory = function() return __rex_asset_dir() end
rained.getConfigDirectory = function() return __rex_config_dir() end
rained.getDataDirectory = function() return __rex_data_dir() end
rained.getLevelWidth = function() return __rex_level_width() end
rained.getLevelHeight = function() return __rex_level_height() end
rained.isInBounds = function(x,y) return __rex_level_in_bounds(x,y) end
rained.getDocumentCount = function() return __rex_document_count() end
rained.getActiveDocument = function() if __rex_document_count() > 0 then return 1 end return nil end
rained.isDocumentOpen = function() return __rex_document_count() > 0 end
rained.getDocumentName = function(i) if i == 1 and __rex_document_count() > 0 then return __rex_level_name() end return nil end
rained.getDocumentInfo = function(i) if i == 1 and __rex_document_count() > 0 then return {name=__rex_level_name(),filePath=__rex_level_path()} end return nil end
rained.openLevel = function(path, noHistory) __rex_open_level(path); return nil end
rained.alert = function(text) __rex_status(tostring(text)) end
rained.level = rained.level or {}
rained.level.cellSize = 20
rained.level.isInBounds = function(x,y) return __rex_level_in_bounds(x,y) end
rained.level.screenToCell = function(x,y) return x/20,y/20 end
rained.level.cellToScreen = function(x,y) return x*20,y*20 end
rained.level.save = function(path, options)
    __rex_save_level(path or '')
    local callback=nil
    if type(options)=='function' then callback=options elseif type(options)=='table' then callback=options.callback end
    if callback then callback(__rex_level_path(), true) end
    return true
end
setmetatable(rained.level, {
  __index = function(_, key)
    if key == 'path' or key == 'filePath' then local p=__rex_level_path(); if p=='' then return nil end return p end
    if key == 'name' then return __rex_level_name() end
    if key == 'width' then return __rex_level_width() end
    if key == 'height' then return __rex_level_height() end
    if key == 'defaultMedium' or key == 'hasSunlight' or key == 'hasWater' or key == 'isWaterInFront' then return __rex_level_get_bool(key) end
    if key == 'waterLevel' or key == 'tileSeed' or key == 'borderLeft' or key == 'borderTop' or key == 'borderRight' or key == 'borderBottom' then return __rex_level_get_int(key) end
  end,
  __newindex = function(_, key, value)
    if key == 'defaultMedium' or key == 'hasSunlight' or key == 'hasWater' or key == 'isWaterInFront' then return __rex_level_set_bool(key, not not value) end
    if key == 'waterLevel' or key == 'tileSeed' or key == 'borderLeft' or key == 'borderTop' or key == 'borderRight' or key == 'borderBottom' then return __rex_level_set_int(key, tonumber(value) or 0) end
    rawset(rained.level,key,value)
  end
})
rained.history = rained.history or {}
rained.history.undo = function() return __rex_history_undo() end
rained.history.redo = function() return __rex_history_redo() end
rained.effects = rained.effects or {}
rained.effects.add = function(name) return __rex_effect_add(name) end
rained.effects.count = function() return __rex_effect_count() end
rained.props = rained.props or {}
rained.props.count = function() return __rex_prop_count() end
rained.cameras = rained.cameras or {}
rained.cameras.count = function() return __rex_camera_count() end
rained.materials = rained.materials or {}
rained.tiles = rained.tiles or {}
local function __rex_lines(text)
    local out = {}
    if text == nil or text == '' then return out end
    for line in string.gmatch(text, '([^\n]+)') do out[#out+1] = line end
    return out
end
local function __rex_iter(text)
    local items=__rex_lines(text); local i=0
    return function() i=i+1; return items[i] end
end
rained.tiles.hasTile = function(name) return __rex_tiles_has_tile(tostring(name or '')) end
rained.tiles.isInstalled = function(name) return __rex_tiles_is_installed(tostring(name or '')) end
rained.tiles.getTileCatalog = function() return __rex_lines(__rex_tiles_catalog_text()) end
rained.tiles.getTileCategories = function() return __rex_lines(__rex_tiles_categories_text()) end
rained.tiles.getTilesInCategory = function(category)
    category=tostring(category or '')
    if not __rex_tiles_category_exists(category) then return nil end
    return __rex_lines(__rex_tiles_in_category_text(category))
end
rained.tiles.getTileInfo = function(name)
    name=tostring(name or '')
    if not __rex_tiles_has_tile(name) then return nil end
    local function intfield(k) local v=__rex_tile_info_int(name,k); if v == -2147483648 then return nil end return v end
    local function specs(second)
        local text=__rex_tile_specs_text(name,second); if text=='' then return nil end
        local out={}; for v in string.gmatch(text,'[^,]+') do out[#out+1]=tonumber(v) end; return out
    end
    return {
      name=__rex_tile_info_str(name,'name'), category=__rex_tile_info_str(name,'category'),
      width=intfield('width'), height=intfield('height'), bfTiles=intfield('bfTiles'),
      centerX=intfield('centerX'), centerY=intfield('centerY'),
      specs=specs(false), specs2=specs(true)
    }
end
rained.tiles.autotilePath = function(tileTable,layer,segments,forceModifier,startIndex,endIndex)
    if type(tileTable)~='table' or type(segments)~='table' then error('invalid autotilePath arguments',2) end
    local keys={'ld','lu','rd','ru','vertical','horizontal','tr','tu','tl','td','x','capRight','capUp','capLeft','capDown'}
    local fields={}
    for i,k in ipairs(keys) do fields[i]=tostring(tileTable[k] or '') end
    fields[16]=tostring(not not tileTable.placeJunctions)
    fields[17]=tostring(not not tileTable.placeCaps)
    local first=math.max(1,math.floor(tonumber(startIndex) or 1))
    local last=math.min(#segments,math.floor(tonumber(endIndex) or #segments))
    local packed={}
    for i=first,last do
        local seg=segments[i]
        if type(seg)=='table' then
            local mask=(seg.right and 1 or 0)+(seg.up and 2 or 0)+(seg.left and 4 or 0)+(seg.down and 8 or 0)
            packed[#packed+1]=tostring(math.floor(tonumber(seg.x) or 0))..','..tostring(math.floor(tonumber(seg.y) or 0))..','..tostring(mask)
        end
    end
    return __rex_autotile_path(table.concat(fields,string.char(31)),layer,table.concat(packed,';'),forceModifier or '')
end
rained.tiles.getTileAt = function(x,y,layer) local v=__rex_tile_at(x,y,layer); if v=='' then return nil end return v end
rained.tiles.hasTileHead = function(x,y,layer) return __rex_tile_head(x,y,layer) end
rained.tiles.placeTile = function(name,x,y,layer,modifier)
    name=tostring(name or '')
    if layer == nil or layer < 1 or layer > 3 then error('invalid layer '..tostring(layer),2) end
    if modifier ~= nil and modifier ~= '' and modifier ~= 'force' and modifier ~= 'geometry' then
        error(""expected 'geometry' or 'force' for argument 5, got '""..tostring(modifier)..""'"",2)
    end
    if not __rex_tiles_has_tile(name) then error(""tile '""..name..""' is not recognized"",2) end
    local reason=__rex_tile_place_status(name,x,y,layer,modifier or '')
    if reason=='' then return true end
    return false,reason
end
rained.tiles.deleteTile = function(x,y,layer,removeGeo) return __rex_tile_delete(x,y,layer,not not removeGeo) end
rained.materials.getDefaultMaterial = function() return __rex_material_default_name() end
rained.materials.getDefaultMaterialId = function() return __rex_material_default_id() end
rained.materials.setDefaultMaterial = function(material)
    local ok
    if type(material)=='number' then ok=__rex_material_set_id(material) else ok=__rex_material_set_name(tostring(material or '')) end
    if not ok then error('unknown material '..tostring(material),2) end
end
rained.materials.isInstalled = function(name) return __rex_material_has(tostring(name or '')) end
rained.materials.getMaterialCatalog = function() return __rex_lines(__rex_material_catalog_text()) end
rained.materials.getMaterialCategories = function() return __rex_lines(__rex_material_categories_text()) end
rained.materials.getMaterialsInCategory = function(category)
    category=tostring(category or '')
    if not __rex_material_category_exists(category) then return nil end
    return __rex_lines(__rex_materials_in_category_text(category))
end
rained.materials.getMaterialId = function(name) local id=__rex_material_id(tostring(name or '')); if id<0 then return nil end return id end
rained.materials.getMaterialName = function(id) local v=__rex_material_name(id); if v=='' then return nil end return v end
rained.view = rained.view or {}
rained.gui = rained.gui or {}
os.getcwd = function() return __rex_getcwd() end
os.mkdir = function(path) return __rex_mkdir(path) end
os.rmdir = function(path,recursive) return __rex_rmdir(path,not not recursive) end
os.list = function(path,filter) return __rex_iter(__rex_list_text(path or '.',filter or '*')) end
os.listfiles = function(path,filter) return __rex_iter(__rex_listfiles_text(path or '.',filter or '*')) end
os.listdirs = function(path,filter) return __rex_iter(__rex_listdirs_text(path or '.',filter or '*')) end
os.getname = function() return __rex_getname() end
warn = function(...)
    local t={}; for i=1,select('#',...) do t[#t+1]=tostring(select(i,...)) end
    __rex_status('Lua warning: '..table.concat(t,'\t'))
end
";
    }
}
