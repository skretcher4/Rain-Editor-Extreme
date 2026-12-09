using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ImGuiNET;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.532 - Smart Map Visual AI. The solver now builds a sparse virtual map_XX.png from each
    // room's real solid/floor/air geometry, evaluates connection corridors against those pixels,
    // learns exact vanilla pair placement + acronym/number patterns from the bundled official maps,
    // and runs a deliberately expensive candidate-search/annealing stage after the graph solve.
    // Manual authoring remains a strong project-local prior; the heavy solve stays off the UI thread.

    private sealed class WorldSmartMapRoomInput
    {
        public string Name=string.Empty;
        public string Category=string.Empty;
        public string Subregion=string.Empty;
        public Vector2 Position;
        public bool HasMapPos;
        public int Layer;
        public int Width;
        public int Height;
        public bool RegionNamed;
        public bool HasGeometry;
        // Top-down room tile mask used by the virtual PNG solver: 0=air/open, 1=floor/beam, 2=solid.
        public byte[] Geometry=Array.Empty<byte>();
        public float SolidRatio;
        public Vector2 VisualMass;
        public string NameStem=string.Empty;
        public int NameNumber=-1;
        public string ShapeKey=string.Empty;
        public float[] ShapeDescriptor=Array.Empty<float>();
    }

    private sealed class WorldSmartMapEdgeInput
    {
        public int A;
        public int B;
        public Vector2 TileA;
        public Vector2 TileB;
        public int DirA;
        public int DirB;
        public string PairKey=string.Empty;
        public string Signature=string.Empty;
        public Vector2 OpenDirA;
        public Vector2 OpenDirB;
        public float ClearanceA;
        public float ClearanceB;
    }

    private sealed class WorldSmartMapInput
    {
        public string Region=string.Empty;
        public string MapKey=string.Empty;
        public string TrainingDirectory=string.Empty;
        public string LearningPath=string.Empty;
        public string ProjectLearningDirectory=string.Empty;
        public WorldSmartMapRoomInput[] Rooms=Array.Empty<WorldSmartMapRoomInput>();
        public WorldSmartMapEdgeInput[] Edges=Array.Empty<WorldSmartMapEdgeInput>();
    }

    private sealed class WorldSmartMapResult
    {
        public string Region=string.Empty;
        public string MapKey=string.Empty;
        public string[] RoomNames=Array.Empty<string>();
        public Vector2[] Positions=Array.Empty<Vector2>();
        public bool Refinement;
        public int[] Layers=Array.Empty<int>();
        public int TrainingMaps;
        public int TrainingEdges;
        public int Components;
        public int OverlapsBefore;
        public int OverlapsAfter;
        public float MedianEdgeErrorBefore;
        public float MedianEdgeErrorAfter;
        public string Summary=string.Empty;
    }

    private sealed class WorldSmartMapTrainRoom
    {
        public Vector2 Center;
        public int Width;
        public int Height;
        public string Category=string.Empty;
        public int Layer;
        public string NameStem=string.Empty;
        public int NameNumber=-1;
        public string ShapeKey=string.Empty;
        public float[] ShapeDescriptor=Array.Empty<float>();
    }

    private sealed class WorldSmartMapShapeExample
    {
        public int DirA;
        public int DirB;
        public float[] A=Array.Empty<float>();
        public float[] B=Array.Empty<float>();
        public Vector2 Gap;
    }

    private sealed class WorldSmartMapTrainingProfile
    {
        public readonly Dictionary<int,Vector2> DirectionGap=new();
        public readonly Dictionary<string,Vector2> SignatureGap=new(StringComparer.OrdinalIgnoreCase);
        // Exact vanilla room-pair placement is the strongest prior when names match official rooms.
        public readonly Dictionary<string,Vector2> ExactPairGap=new(StringComparer.OrdinalIgnoreCase);
        // Soft relation learned from acronym/number families (A01->A02, B03->B04, etc.).
        public readonly Dictionary<string,Vector2> NameGap=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,Vector2> ShapeGap=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,int> ExactRoomLayer=new(StringComparer.OrdinalIgnoreCase);
        // Detailed 3x3 solid/floor + edge-openness visual examples. Used as a nearest-neighbour
        // fallback for custom rooms whose names/shapes do not exactly exist in vanilla maps.
        public readonly List<WorldSmartMapShapeExample> ShapeExamples=new();
        public int MapCount;
        public int EdgeCount;
        public int NameRelationCount;
    }

    private sealed class WorldSmartMapVectorStat
    {
        public int Count { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
    }

    private sealed class WorldSmartMapRoomMemory
    {
        public int ManualMoves { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public int Layer { get; set; }
        public float LastSmartX { get; set; }
        public float LastSmartY { get; set; }
        public bool HasLastSmart { get; set; }
    }

    private sealed class WorldSmartMapLearningFile
    {
        public int Version { get; set; }=2;
        public int ManualMoves { get; set; }
        public int SmartRuns { get; set; }
        public Dictionary<string,WorldSmartMapVectorStat> PairGaps { get; set; }=new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string,WorldSmartMapVectorStat> SignatureGaps { get; set; }=new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string,WorldSmartMapVectorStat> NameGaps { get; set; }=new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string,WorldSmartMapRoomMemory> Rooms { get; set; }=new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly object worldSmartMapStateLock=new();
    private static readonly object worldSmartMapLearningLock=new();
    private static Task<WorldSmartMapResult> worldSmartMapTask;
    private static CancellationTokenSource worldSmartMapCancellation;
    private static int worldSmartMapProgressPermille;
    private static string worldSmartMapProgressStatus=string.Empty;
    private static string worldSmartMapLastStatus=string.Empty;
    private static string worldSmartMapLastCachePath=string.Empty;
    private static WorldSmartMapLearningFile worldSmartMapLearning;
    private static bool worldSmartMapLearningDirty;
    private static DateTime worldSmartMapLearningFlushAfterUtc=DateTime.MaxValue;
    private static bool worldSmartMapManualDragActive;
    private static string worldSmartMapManualDragRoom=string.Empty;
    private static Vector2 worldSmartMapManualDragStart;
    private static int worldSmartMapManualDragStartLayer;
    private static WorldSmartMapTrainingProfile worldSmartMapTrainingCache;
    private static string worldSmartMapTrainingCacheDirectory=string.Empty;

    private static string WorldSmartMapMapKey()
    {
        string p=!string.IsNullOrWhiteSpace(worldMapPath)?worldMapPath:worldFilePath;
        try{return string.IsNullOrWhiteSpace(p)?worldRegion:Path.GetFullPath(p);}catch{return p??worldRegion;}
    }

    private static string WorldSmartMapLearningPath()
    {
        try
        {
            string region=string.IsNullOrWhiteSpace(worldRegion)?"REGION":worldRegion.Trim().ToUpperInvariant();
            string safe=Regex.Replace(region,"[^A-Z0-9_-]+","_");
            if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
            {
                string dir=Path.Combine(ProjectWorkingFolder(currentProject),"smart-map");Directory.CreateDirectory(dir);
                return Path.Combine(dir,safe+".json");
            }
            string basis=WorldSmartMapMapKey();
            byte[] hash=SHA256.HashData(Encoding.UTF8.GetBytes(basis??string.Empty));
            string id=Convert.ToHexString(hash.AsSpan(0,8)).ToLowerInvariant();
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Cache","smart-map-cache");
            Directory.CreateDirectory(root);return Path.Combine(root,safe+"_"+id+".json");
        }
        catch{return string.Empty;}
    }

    private static WorldSmartMapLearningFile WorldSmartMapLoadLearningFile(string path)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return new WorldSmartMapLearningFile();
            var data=JsonSerializer.Deserialize<WorldSmartMapLearningFile>(File.ReadAllText(path));
            if(data==null)return new WorldSmartMapLearningFile();
            data.PairGaps??=new Dictionary<string,WorldSmartMapVectorStat>(StringComparer.OrdinalIgnoreCase);
            data.SignatureGaps??=new Dictionary<string,WorldSmartMapVectorStat>(StringComparer.OrdinalIgnoreCase);
            data.NameGaps??=new Dictionary<string,WorldSmartMapVectorStat>(StringComparer.OrdinalIgnoreCase);
            data.Rooms??=new Dictionary<string,WorldSmartMapRoomMemory>(StringComparer.OrdinalIgnoreCase);
            return data;
        }
        catch{return new WorldSmartMapLearningFile();}
    }

    private static void WorldSmartMapMergeStat(Dictionary<string,WorldSmartMapVectorStat> destination,string key,WorldSmartMapVectorStat source)
    {
        if(destination==null||source==null||source.Count<=0||string.IsNullOrWhiteSpace(key))return;
        if(!destination.TryGetValue(key,out var dest)||dest==null){destination[key]=new WorldSmartMapVectorStat{Count=source.Count,X=source.X,Y=source.Y};return;}
        int a=Math.Max(0,dest.Count),b=Math.Max(0,source.Count),sum=Math.Min(100000,a+b);if(a+b<=0)return;
        dest.X=(dest.X*a+source.X*b)/(a+b);dest.Y=(dest.Y*a+source.Y*b)/(a+b);dest.Count=sum;
    }

    private static WorldSmartMapLearningFile WorldSmartMapLoadSolverLearning(WorldSmartMapInput input,WorldSmartMapLearningFile local)
    {
        // A World project learns style across all of its regions, while room anchors/refinement remain
        // region-local. This lets spacing/direction decisions improve from the user's work on the whole project.
        if(input==null||string.IsNullOrWhiteSpace(input.ProjectLearningDirectory)||!Directory.Exists(input.ProjectLearningDirectory))return local??new WorldSmartMapLearningFile();
        var merged=new WorldSmartMapLearningFile();
        try
        {
            foreach(string file in Directory.EnumerateFiles(input.ProjectLearningDirectory,"*.json",SearchOption.TopDirectoryOnly))
            {
                var src=WorldSmartMapLoadLearningFile(file);merged.ManualMoves=Math.Min(int.MaxValue-1,merged.ManualMoves+Math.Max(0,src.ManualMoves));merged.SmartRuns=Math.Min(int.MaxValue-1,merged.SmartRuns+Math.Max(0,src.SmartRuns));
                if(src.PairGaps!=null)foreach(var kv in src.PairGaps)WorldSmartMapMergeStat(merged.PairGaps,kv.Key,kv.Value);
                if(src.SignatureGaps!=null)foreach(var kv in src.SignatureGaps)WorldSmartMapMergeStat(merged.SignatureGaps,kv.Key,kv.Value);
                if(src.NameGaps!=null)foreach(var kv in src.NameGaps)WorldSmartMapMergeStat(merged.NameGaps,kv.Key,kv.Value);
            }
        }
        catch(Exception ex){Log("SMART MAP project learning load failed: "+ex.Message);}
        // Exact local observations should always be present even if enumeration failed midway.
        if(local?.PairGaps!=null)foreach(var kv in local.PairGaps)if(!merged.PairGaps.ContainsKey(kv.Key))WorldSmartMapMergeStat(merged.PairGaps,kv.Key,kv.Value);
        if(local?.SignatureGaps!=null)foreach(var kv in local.SignatureGaps)if(!merged.SignatureGaps.ContainsKey(kv.Key))WorldSmartMapMergeStat(merged.SignatureGaps,kv.Key,kv.Value);
        if(local?.NameGaps!=null)foreach(var kv in local.NameGaps)if(!merged.NameGaps.ContainsKey(kv.Key))WorldSmartMapMergeStat(merged.NameGaps,kv.Key,kv.Value);
        return merged;
    }

    private static WorldSmartMapLearningFile WorldSmartMapGetLearning()
    {
        string path=WorldSmartMapLearningPath();
        lock(worldSmartMapLearningLock)
        {
            if(worldSmartMapLearning==null||!path.Equals(worldSmartMapLastCachePath,StringComparison.OrdinalIgnoreCase))
            {
                worldSmartMapLearning=WorldSmartMapLoadLearningFile(path);worldSmartMapLastCachePath=path;worldSmartMapLearningDirty=false;
            }
            return worldSmartMapLearning;
        }
    }

    private static void WorldSmartMapMarkLearningDirty()
    {
        lock(worldSmartMapLearningLock)
        {
            worldSmartMapLearningDirty=true;worldSmartMapLearningFlushAfterUtc=DateTime.UtcNow.AddSeconds(1.25);
        }
    }

    private static void WorldSmartMapFlushLearningCache(bool force=false)
    {
        string path;WorldSmartMapLearningFile data;
        lock(worldSmartMapLearningLock)
        {
            if(!worldSmartMapLearningDirty)return;
            if(!force&&DateTime.UtcNow<worldSmartMapLearningFlushAfterUtc)return;
            path=worldSmartMapLastCachePath;data=worldSmartMapLearning;
            worldSmartMapLearningDirty=false;
        }
        if(data==null||string.IsNullOrWhiteSpace(path))return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)??string.Empty);
            File.WriteAllText(path,JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=false}),new UTF8Encoding(false));
        }
        catch(Exception ex){Log("SMART MAP learning cache save failed: "+ex.Message);lock(worldSmartMapLearningLock)worldSmartMapLearningDirty=true;}
    }

    private static string WorldSmartMapCategory(string name)
    {
        string u=(name??string.Empty).Trim().ToUpperInvariant();
        if(u.StartsWith("GATE_",StringComparison.Ordinal))return "GATE";
        if(u.Contains("OFFSCREEN",StringComparison.Ordinal))return "OFFSCREEN";
        int underscore=u.IndexOf('_');string tail=underscore>=0&&underscore+1<u.Length?u[(underscore+1)..]:u;
        if(Regex.IsMatch(tail,"^S[0-9]"))return "SHELTER";
        if(tail.StartsWith("CAVE",StringComparison.Ordinal))return "CAVE";
        if(tail.StartsWith("PUMP",StringComparison.Ordinal)||tail.StartsWith("PMP",StringComparison.Ordinal))return "PUMP";
        if(tail.StartsWith("INTRO",StringComparison.Ordinal))return "INTRO";
        Match numbered=Regex.Match(tail,"^([A-Z])[0-9]");if(numbered.Success)return numbered.Groups[1].Value;
        Match word=Regex.Match(tail,"^([A-Z]+)");if(word.Success)return word.Groups[1].Value.Length>6?word.Groups[1].Value[..6]:word.Groups[1].Value;
        return "OTHER";
    }

    private static bool WorldSmartMapRoomMatchesRegion(string name,string region)
    {
        string n=(name??string.Empty).Trim().ToUpperInvariant(),r=(region??string.Empty).Trim().ToUpperInvariant();if(r.Length==0)return true;
        if(n.StartsWith(r+"_",StringComparison.Ordinal)||n.Equals("OFFSCREENDEN_"+r,StringComparison.Ordinal)||n.Equals("OFFSCREEN DEN_"+r,StringComparison.Ordinal))return true;
        if(n.StartsWith("GATE_",StringComparison.Ordinal))return n.Split('_',StringSplitOptions.RemoveEmptyEntries).Skip(1).Any(x=>x.Equals(r,StringComparison.Ordinal));
        return false;
    }

    private static string WorldSmartMapPairKey(string a,string b)=>(a??string.Empty).Trim().ToUpperInvariant()+">"+(b??string.Empty).Trim().ToUpperInvariant();
    private static string WorldSmartMapSignature(int da,int db,string ca,string cb)=>$"{Math.Clamp(da,0,3)}:{Math.Clamp(db,0,3)}|{ca}>{cb}";

    private static void WorldSmartMapParseName(string name,out string stem,out int number)
    {
        string u=(name??string.Empty).Trim().ToUpperInvariant();number=-1;stem=string.Empty;
        int first=u.IndexOf('_');string tail=first>=0&&first+1<u.Length?u[(first+1)..]:u;
        if(tail.StartsWith("GATE_",StringComparison.Ordinal))tail=tail[5..];
        Match m=Regex.Match(tail,@"^([A-Z]+)[_-]?([0-9]+)$");
        if(!m.Success)m=Regex.Match(tail,@"^([A-Z]+)([0-9]+).*$");
        if(m.Success)
        {
            stem=m.Groups[1].Value;int.TryParse(m.Groups[2].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out number);return;
        }
        Match alpha=Regex.Match(tail,@"^([A-Z]+)");if(alpha.Success)stem=alpha.Groups[1].Value;
    }

    private static string WorldSmartMapNameRelationKey(WorldSmartMapRoomInput a,WorldSmartMapRoomInput b)
    {
        if(a==null||b==null||a.NameNumber<0||b.NameNumber<0||string.IsNullOrWhiteSpace(a.NameStem)||!a.NameStem.Equals(b.NameStem,StringComparison.OrdinalIgnoreCase))return string.Empty;
        int d=b.NameNumber-a.NameNumber;if(d==0||Math.Abs(d)>6)return string.Empty;return $"SEQ:{a.NameStem}:{d:+0;-0}";
    }

    private static string WorldSmartMapNameRelationKey(string a,string b)
    {
        WorldSmartMapParseName(a,out string sa,out int na);WorldSmartMapParseName(b,out string sb,out int nb);
        if(na<0||nb<0||string.IsNullOrWhiteSpace(sa)||!sa.Equals(sb,StringComparison.OrdinalIgnoreCase))return string.Empty;int d=nb-na;
        if(d==0||Math.Abs(d)>6)return string.Empty;return $"SEQ:{sa}:{d:+0;-0}";
    }

    private static Vector2 WorldSmartMapDirectionVector(int dir)
        => Math.Clamp(dir,0,3) switch{0=>new Vector2(-1,0),1=>new Vector2(0,1),2=>new Vector2(1,0),_=>new Vector2(0,-1)};

    private static string WorldSmartMapShapeKey(int width,int height,float solidRatio,Vector2 mass)
    {
        float aspect=width/(float)Math.Max(1,height);string a=aspect>1.8f?"W2":(aspect>1.18f?"W1":(aspect<.55f?"H2":(aspect<.85f?"H1":"SQ")));
        int sb=Math.Clamp((int)MathF.Floor(Math.Clamp(solidRatio,0f,.999f)*5f),0,4);float nx=mass.X/Math.Max(3f,width*1.5f),ny=mass.Y/Math.Max(3f,height*1.5f);
        int mx=nx>.13f?1:(nx<-.13f?-1:0),my=ny>.13f?1:(ny<-.13f?-1:0);return $"{a}:S{sb}:M{mx},{my}";
    }

    private static float[] WorldSmartMapShapeDescriptor(byte[] mask,int width,int height)
    {
        // 24-D visual fingerprint: 3x3 solid density, 3x3 floor density, openness on
        // left/right/top/bottom borders, overall solid density and log-aspect ratio.
        var d=new float[24];if(mask==null||mask.Length<Math.Max(1,width*height)||width<=0||height<=0)return d;
        int[] cellCount=new int[9],solid=new int[9],floor=new int[9];int totalSolid=0;
        for(int y=0;y<height;y++)for(int x=0;x<width;x++)
        {
            int cellY=Math.Min(2,y*3/Math.Max(1,height)),cellX=Math.Min(2,x*3/Math.Max(1,width)),ci=cellY*3+cellX;byte m=mask[y*width+x];cellCount[ci]++;
            if(m==2){solid[ci]++;totalSolid++;}else if(m==1)floor[ci]++;
        }
        for(int i=0;i<9;i++){float inv=1f/Math.Max(1,cellCount[i]);d[i]=solid[i]*inv;d[9+i]=floor[i]*inv;}
        int left=0,right=0,top=0,bottom=0;for(int y=0;y<height;y++){if(mask[y*width]!=2)left++;if(mask[y*width+width-1]!=2)right++;}
        for(int x=0;x<width;x++){if(mask[x]!=2)top++;if(mask[(height-1)*width+x]!=2)bottom++;}
        d[18]=left/(float)Math.Max(1,height);d[19]=right/(float)Math.Max(1,height);d[20]=top/(float)Math.Max(1,width);d[21]=bottom/(float)Math.Max(1,width);
        d[22]=totalSolid/(float)Math.Max(1,width*height);d[23]=Math.Clamp(MathF.Log(Math.Max(.15f,width/(float)Math.Max(1,height))),-2f,2f)*.25f+.5f;return d;
    }

    private static float WorldSmartMapShapeDescriptorDistance(float[] a,float[] b)
    {
        if(a==null||b==null||a.Length==0||a.Length!=b.Length)return float.MaxValue;float sum=0;
        for(int i=0;i<a.Length;i++){float w=i<18?1f:(i<22?1.7f:1.25f);float v=a[i]-b[i];sum+=v*v*w;}return sum;
    }

    private static string WorldSmartMapShapeSignature(int da,int db,string a,string b)=>$"{Math.Clamp(da,0,3)}:{Math.Clamp(db,0,3)}|{a}>{b}";

    private static int WorldSmartMapMaskIndex(WorldSmartMapRoomInput room,int x,int y)
        => room==null||x<0||y<0||x>=room.Width||y>=room.Height?-1:y*room.Width+x;

    private static byte WorldSmartMapMaskAt(WorldSmartMapRoomInput room,int x,int y)
    {
        int i=WorldSmartMapMaskIndex(room,x,y);return i<0||room.Geometry==null||i>=room.Geometry.Length?(byte)0:room.Geometry[i];
    }

    private static byte WorldSmartMapMaskAtPoint(WorldSmartMapRoomInput room,Vector2 center,Vector2 point,out bool inside)
    {
        Vector2 topLeft=center-new Vector2(room.Width*1.5f,room.Height*1.5f);
        int x=(int)MathF.Floor((point.X-topLeft.X)/3f),y=(int)MathF.Floor((point.Y-topLeft.Y)/3f);
        inside=x>=0&&y>=0&&x<room.Width&&y<room.Height;if(!inside)return 0;return WorldSmartMapMaskAt(room,x,y);
    }

    private static float WorldSmartMapExitClearance(WorldSmartMapRoomInput room,Vector2 runtimeTile,int dir)
    {
        if(room==null||!room.HasGeometry||float.IsNaN(runtimeTile.X)||float.IsNaN(runtimeTile.Y))return 2f;
        int x=(int)MathF.Round(runtimeTile.X),y=room.Height-1-(int)MathF.Round(runtimeTile.Y);Vector2 dv=WorldSmartMapDirectionVector(dir);
        int dx=(int)dv.X,dy=(int)dv.Y;float score=0;
        for(int step=1;step<=12;step++)
        {
            int sx=x+dx*step,sy=y+dy*step;if(sx<0||sy<0||sx>=room.Width||sy>=room.Height){score+=2.5f;break;}
            byte m=WorldSmartMapMaskAt(room,sx,sy);if(m==2)break;score += m == 1 ? .55f : 1f;
            int px=-dy,py=dx;for(int side=-1;side<=1;side+=2){int qx=sx+px*side,qy=sy+py*side;if(qx>=0&&qy>=0&&qx<room.Width&&qy<room.Height&&WorldSmartMapMaskAt(room,qx,qy)!=2)score+=.15f;}
        }
        return Math.Clamp(score,0f,16f);
    }

    private static void WorldSmartMapFillGeometry(WorldRoom source,WorldSmartMapRoomInput room)
    {
        if(source==null||room==null)return;WorldSmartMapParseName(room.Name,out room.NameStem,out room.NameNumber);
        try
        {
            if(string.IsNullOrWhiteSpace(source.RoomTxtPath)||!File.Exists(source.RoomTxtPath))return;
            ParsedGeometry pg=WorldLoadRoomGeometry(source);int w=Math.Max(1,pg.Width),h=Math.Max(1,pg.Height);room.Width=w;room.Height=h;room.Geometry=new byte[w*h];
            Vector2 mass=Vector2.Zero;float weight=0;int solid=0;
            for(int yt=0;yt<h;yt++)for(int x=0;x<w;x++)
            {
                int sy=source.GeometryRuntimeFormat?(h-1-yt):yt;GeoCell c=pg.Cells[0,x,sy];byte m=0;
                if(c!=null)
                {
                    if(c.Terrain==1)m=2;
                    else if(c.Terrain is 2 or 3 or 4 or 5 or 6||WorldCellHas(c,1)||WorldCellHas(c,2))m=1;
                    if(c.Terrain==7)m=0;
                }
                room.Geometry[yt*w+x]=m;float ww = m == 2 ? 1f : (m == 1 ? .45f : .08f);
                mass+=new Vector2((x+.5f)*3f-w*1.5f,(yt+.5f)*3f-h*1.5f)*ww;weight+=ww;if(m==2)solid++;
            }
            room.HasGeometry=true;room.SolidRatio=solid/(float)Math.Max(1,w*h);room.VisualMass=weight>0?mass/weight:Vector2.Zero;room.ShapeKey=WorldSmartMapShapeKey(w,h,room.SolidRatio,room.VisualMass);room.ShapeDescriptor=WorldSmartMapShapeDescriptor(room.Geometry,w,h);
        }
        catch(Exception ex){Log($"SMART MAP geometry {room.Name}: {ex.Message}");}
    }

    private static Vector2 WorldSmartMapLocalEndpoint(int width,int height,Vector2 tile)
    {
        float w=Math.Max(1,width),h=Math.Max(1,height);
        return new Vector2(tile.X*3f-w*1.5f,(h-1f-tile.Y)*3f-h*1.5f);
    }

    private static void WorldSmartMapUpdateStat(Dictionary<string,WorldSmartMapVectorStat> dict,string key,Vector2 value)
    {
        if(dict==null||string.IsNullOrWhiteSpace(key))return;
        if(!dict.TryGetValue(key,out var stat)||stat==null){stat=new WorldSmartMapVectorStat();dict[key]=stat;}
        int next=Math.Min(10000,Math.Max(0,stat.Count)+1);float old=Math.Max(0,stat.Count);
        stat.X=(stat.X*old+value.X)/Math.Max(1,next);stat.Y=(stat.Y*old+value.Y)/Math.Max(1,next);stat.Count=next;
    }

    private static void WorldSmartMapBeginManualRoomMove(WorldRoom room)
    {
        if(room==null||worldMapEditorView!=WorldMapEditorView.Canon)return;
        worldSmartMapManualDragActive=true;worldSmartMapManualDragRoom=room.Name;worldSmartMapManualDragStart=room.MapEditorPos;worldSmartMapManualDragStartLayer=room.MapLayer;
    }

    private static void WorldSmartMapCommitManualRoomMove(WorldRoom room)
    {
        if(!worldSmartMapManualDragActive)return;
        string name=worldSmartMapManualDragRoom;Vector2 start=worldSmartMapManualDragStart;int oldLayer=worldSmartMapManualDragStartLayer;
        worldSmartMapManualDragActive=false;worldSmartMapManualDragRoom=string.Empty;
        if(room==null||!room.Name.Equals(name,StringComparison.OrdinalIgnoreCase))return;
        if(Vector2.DistanceSquared(start,room.MapEditorPos)<.25f&&oldLayer==room.MapLayer)return;
        WorldSmartMapRecordManualPlacement(room);
    }

    private static void WorldSmartMapRecordLayerChoice(WorldRoom room)
    {
        if(room==null||!room.HasMapPos)return;WorldSmartMapLearningFile learning=WorldSmartMapGetLearning();
        lock(worldSmartMapLearningLock)
        {
            learning.ManualMoves=Math.Min(int.MaxValue-1,learning.ManualMoves+1);
            if(!learning.Rooms.TryGetValue(room.Name,out var rm)||rm==null){rm=new WorldSmartMapRoomMemory();learning.Rooms[room.Name]=rm;}
            rm.ManualMoves=Math.Min(int.MaxValue-1,rm.ManualMoves+1);rm.X=room.MapEditorPos.X;rm.Y=room.MapEditorPos.Y;rm.Layer=Math.Clamp(room.MapLayer,0,2);
        }
        WorldSmartMapMarkLearningDirty();
    }

    private static void WorldSmartMapRecordManualPlacement(WorldRoom room)
    {
        if(room==null||!room.HasMapPos)return;
        WorldSmartMapLearningFile learning=WorldSmartMapGetLearning();
        lock(worldSmartMapLearningLock)
        {
            learning.ManualMoves=Math.Min(int.MaxValue-1,learning.ManualMoves+1);
            if(!learning.Rooms.TryGetValue(room.Name,out var rm)||rm==null){rm=new WorldSmartMapRoomMemory();learning.Rooms[room.Name]=rm;}
            rm.ManualMoves=Math.Min(int.MaxValue-1,rm.ManualMoves+1);rm.X=room.MapEditorPos.X;rm.Y=room.MapEditorPos.Y;rm.Layer=Math.Clamp(room.MapLayer,0,2);
            foreach(var con in worldMapConnections)
            {
                if(con==null||!worldRoomByName.TryGetValue(con.RoomA,out var a)||!worldRoomByName.TryGetValue(con.RoomB,out var b)||a==null||b==null||!a.HasMapPos||!b.HasMapPos)continue;
                if(!ReferenceEquals(a,room)&&!ReferenceEquals(b,room))continue;
                Vector2 ea=a.MapEditorPos+WorldSmartMapLocalEndpoint(WorldMapRoomWidth(a),WorldMapRoomHeight(a),con.PosA);
                Vector2 eb=b.MapEditorPos+WorldSmartMapLocalEndpoint(WorldMapRoomWidth(b),WorldMapRoomHeight(b),con.PosB);
                Vector2 gap=eb-ea;
                string pair=WorldSmartMapPairKey(a.Name,b.Name);
                string sig=WorldSmartMapSignature(con.DirA,con.DirB,WorldSmartMapCategory(a.Name),WorldSmartMapCategory(b.Name));
                WorldSmartMapUpdateStat(learning.PairGaps,pair,gap);WorldSmartMapUpdateStat(learning.SignatureGaps,sig,gap);
            }
            // Learn the user's acronym/number organization too. This is intentionally soft in the
            // solver, but it lets patterns such as A01/A02/A03 carry across regions in one project.
            foreach(var other in worldRooms)
            {
                if(other==null||ReferenceEquals(other,room)||!other.HasMapPos)continue;string nk=WorldSmartMapNameRelationKey(room.Name,other.Name);if(string.IsNullOrWhiteSpace(nk))continue;
                WorldSmartMapUpdateStat(learning.NameGaps,nk,other.MapEditorPos-room.MapEditorPos);
            }
        }
        WorldSmartMapMarkLearningDirty();
    }

    private static Vector2 WorldSmartMapMedian(List<Vector2> samples)
    {
        if(samples==null||samples.Count==0)return Vector2.Zero;
        float[] xs=new float[samples.Count],ys=new float[samples.Count];for(int i=0;i<samples.Count;i++){xs[i]=samples[i].X;ys[i]=samples[i].Y;}
        Array.Sort(xs);Array.Sort(ys);int m=xs.Length/2;
        float x=xs.Length%2==1?xs[m]:(xs[m-1]+xs[m])*.5f;float y=ys.Length%2==1?ys[m]:(ys[m-1]+ys[m])*.5f;
        return new Vector2(x,y);
    }

    private static WorldSmartMapTrainingProfile WorldSmartMapBuildTrainingProfile(string directory,CancellationToken token,Action<int,string> progress)
    {
        lock(worldSmartMapStateLock)
        {
            if(worldSmartMapTrainingCache!=null&&directory.Equals(worldSmartMapTrainingCacheDirectory,StringComparison.OrdinalIgnoreCase))return worldSmartMapTrainingCache;
        }
        var dirSamples=new Dictionary<int,List<Vector2>>();
        var sigSamples=new Dictionary<string,List<Vector2>>(StringComparer.OrdinalIgnoreCase);
        var exactPairSamples=new Dictionary<string,List<Vector2>>(StringComparer.OrdinalIgnoreCase);
        var nameSamples=new Dictionary<string,List<Vector2>>(StringComparer.OrdinalIgnoreCase);
        var shapeSamples=new Dictionary<string,List<Vector2>>(StringComparer.OrdinalIgnoreCase);
        var layerVotes=new Dictionary<string,int[]>(StringComparer.OrdinalIgnoreCase);
        var profile=new WorldSmartMapTrainingProfile();
        string[] files=Array.Empty<string>();
        try{if(!string.IsNullOrWhiteSpace(directory)&&Directory.Exists(directory))files=Directory.EnumerateFiles(directory,"map_*.txt",SearchOption.TopDirectoryOnly).Where(f=>!Path.GetFileName(f).StartsWith("map_image_",StringComparison.OrdinalIgnoreCase)).OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToArray();}catch{}
        for(int fi=0;fi<files.Length;fi++)
        {
            token.ThrowIfCancellationRequested();string file=files[fi];
            var rooms=new Dictionary<string,WorldSmartMapTrainRoom>(StringComparer.OrdinalIgnoreCase);var connectionRows=new List<string>();
            try
            {
                foreach(string raw in File.ReadLines(file))
                {
                    string line=raw;int comment=line.IndexOf("//",StringComparison.Ordinal);if(comment>=0)line=line[..comment];line=line.Trim();if(line.Length==0)continue;
                    if(line.StartsWith("Connection:",StringComparison.OrdinalIgnoreCase)){connectionRows.Add(line);continue;}
                    int colon=line.IndexOf(':');if(colon<=0)continue;string name=line[..colon].Trim();string[] q=line[(colon+1)..].Trim().Split("><");if(q.Length<8)continue;
                    if(!float.TryParse(q[0],NumberStyles.Float,CultureInfo.InvariantCulture,out float cx)||!float.TryParse(q[1],NumberStyles.Float,CultureInfo.InvariantCulture,out float cy)||
                       !int.TryParse(q[4],NumberStyles.Integer,CultureInfo.InvariantCulture,out int layer)||!int.TryParse(q[6],NumberStyles.Integer,CultureInfo.InvariantCulture,out int w)||!int.TryParse(q[7],NumberStyles.Integer,CultureInfo.InvariantCulture,out int h))continue;
                    WorldSmartMapParseName(name,out string stem,out int number);
                    rooms[name]=new WorldSmartMapTrainRoom{Center=new Vector2(cx,-cy),Width=Math.Max(1,w),Height=Math.Max(1,h),Category=WorldSmartMapCategory(name),Layer=Math.Clamp(layer,0,2),NameStem=stem,NameNumber=number};
                    if(!layerVotes.TryGetValue(name,out var votes)){votes=new int[3];layerVotes[name]=votes;}votes[Math.Clamp(layer,0,2)]++;
                }
                // Learn the actual encoded room silhouettes from the official map PNG paired with
                // map_image_*.txt. This gives custom rooms a vanilla visual-shape prior even when
                // their names do not exist in the base game.
                try
                {
                    string baseName=Path.GetFileNameWithoutExtension(file);string suffix=baseName.StartsWith("map_",StringComparison.OrdinalIgnoreCase)?baseName[4..]:baseName;
                    string png=Path.Combine(Path.GetDirectoryName(file)??string.Empty,baseName+".png");string meta=Path.Combine(Path.GetDirectoryName(file)??string.Empty,"map_image_"+suffix+".txt");
                    if(File.Exists(png)&&File.Exists(meta))
                    {
                        using Bitmap image=new Bitmap(png);var rects=new Dictionary<string,Rectangle>(StringComparer.OrdinalIgnoreCase);
                        foreach(string rawMeta in File.ReadLines(meta))
                        {
                            int colon=rawMeta.IndexOf(':');if(colon<=0)continue;string rn=rawMeta[..colon].Trim();string[] mp=rawMeta[(colon+1)..].Split(',');if(mp.Length<4)continue;
                            if(!int.TryParse(mp[0].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int x)||!int.TryParse(mp[1].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int y)||!int.TryParse(mp[2].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int w)||!int.TryParse(mp[3].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int h))continue;
                            rects[rn]=new Rectangle(x,image.Height-(y+h),Math.Max(1,w),Math.Max(1,h));
                        }
                        foreach(var kv in rooms)
                        {
                            if(!rects.TryGetValue(kv.Key,out Rectangle rr))continue;rr=Rectangle.Intersect(rr,new Rectangle(0,0,image.Width,image.Height));if(rr.Width<=0||rr.Height<=0)continue;
                            int solid=0,total=0;Vector2 mass=Vector2.Zero;float weight=0;byte[] visualMask=new byte[rr.Width*rr.Height];
                            for(int yy=0;yy<rr.Height;yy++)for(int xx=0;xx<rr.Width;xx++)
                            {
                                Color c=image.GetPixel(rr.X+xx,rr.Y+yy);byte m=c.R<70?(byte)2:(c.R<225?(byte)1:(byte)0);visualMask[yy*rr.Width+xx]=m;if(m==2)solid++;total++;float ww = m == 2 ? 1f : (m == 1 ? .45f : .08f);mass+=new Vector2((xx+.5f)*3f-rr.Width*1.5f,(yy+.5f)*3f-rr.Height*1.5f)*ww;weight+=ww;
                            }
                            float sr=solid/(float)Math.Max(1,total);Vector2 vm=weight>0?mass/weight:Vector2.Zero;kv.Value.ShapeKey=WorldSmartMapShapeKey(rr.Width,rr.Height,sr,vm);kv.Value.ShapeDescriptor=WorldSmartMapShapeDescriptor(visualMask,rr.Width,rr.Height);
                        }
                    }
                }
                catch(Exception ex){Log("SMART MAP visual training "+Path.GetFileName(file)+": "+ex.Message);}

                foreach(string line in connectionRows)
                {
                    string[] q=line[(line.IndexOf(':')+1)..].Split(',');if(q.Length<8)continue;string a=q[0].Trim(),b=q[1].Trim();
                    if(!rooms.TryGetValue(a,out var ra)||!rooms.TryGetValue(b,out var rb))continue;
                    if(!float.TryParse(q[2],NumberStyles.Float,CultureInfo.InvariantCulture,out float ax)||!float.TryParse(q[3],NumberStyles.Float,CultureInfo.InvariantCulture,out float ay)||
                       !float.TryParse(q[4],NumberStyles.Float,CultureInfo.InvariantCulture,out float bx)||!float.TryParse(q[5],NumberStyles.Float,CultureInfo.InvariantCulture,out float by)||
                       !int.TryParse(q[6],NumberStyles.Integer,CultureInfo.InvariantCulture,out int da)||!int.TryParse(q[7],NumberStyles.Integer,CultureInfo.InvariantCulture,out int db))continue;
                    da=Math.Clamp(da,0,3);db=Math.Clamp(db,0,3);
                    Vector2 ea=ra.Center+WorldSmartMapLocalEndpoint(ra.Width,ra.Height,new Vector2(ax,ay));
                    Vector2 eb=rb.Center+WorldSmartMapLocalEndpoint(rb.Width,rb.Height,new Vector2(bx,by));Vector2 gap=eb-ea;
                    int dk=da*4+db;if(!dirSamples.TryGetValue(dk,out var ds)){ds=new List<Vector2>();dirSamples[dk]=ds;}ds.Add(gap);
                    string sig=WorldSmartMapSignature(da,db,ra.Category,rb.Category);if(!sigSamples.TryGetValue(sig,out var ss)){ss=new List<Vector2>();sigSamples[sig]=ss;}ss.Add(gap);
                    if(!string.IsNullOrWhiteSpace(ra.ShapeKey)&&!string.IsNullOrWhiteSpace(rb.ShapeKey)){string sk=WorldSmartMapShapeSignature(da,db,ra.ShapeKey,rb.ShapeKey);if(!shapeSamples.TryGetValue(sk,out var shs)){shs=new List<Vector2>();shapeSamples[sk]=shs;}shs.Add(gap);string rsk=WorldSmartMapShapeSignature(db,da,rb.ShapeKey,ra.ShapeKey);if(!shapeSamples.TryGetValue(rsk,out var rshs)){rshs=new List<Vector2>();shapeSamples[rsk]=rshs;}rshs.Add(-gap);}
                    if(ra.ShapeDescriptor.Length>0&&rb.ShapeDescriptor.Length>0)
                    {
                        profile.ShapeExamples.Add(new WorldSmartMapShapeExample{DirA=da,DirB=db,A=ra.ShapeDescriptor,B=rb.ShapeDescriptor,Gap=gap});
                        profile.ShapeExamples.Add(new WorldSmartMapShapeExample{DirA=db,DirB=da,A=rb.ShapeDescriptor,B=ra.ShapeDescriptor,Gap=-gap});
                    }
                    string pair=WorldSmartMapPairKey(a,b);if(!exactPairSamples.TryGetValue(pair,out var ps)){ps=new List<Vector2>();exactPairSamples[pair]=ps;}ps.Add(gap);
                    string reversePair=WorldSmartMapPairKey(b,a);if(!exactPairSamples.TryGetValue(reversePair,out var rps)){rps=new List<Vector2>();exactPairSamples[reversePair]=rps;}rps.Add(-gap);
                    profile.EdgeCount++;
                }

                // Study author naming itself, not only connected edges. Vanilla authors frequently
                // keep numbered room families locally coherent even when the graph path zig-zags.
                var family=rooms.Values.Where(r=>r.NameNumber>=0&&!string.IsNullOrWhiteSpace(r.NameStem)).GroupBy(r=>r.NameStem,StringComparer.OrdinalIgnoreCase);
                foreach(var group in family)
                {
                    var arr=group.OrderBy(r=>r.NameNumber).ToArray();
                    for(int i=0;i<arr.Length;i++)for(int j=i+1;j<arr.Length;j++)
                    {
                        int d=arr[j].NameNumber-arr[i].NameNumber;if(d<=0||d>6)break;string key=$"SEQ:{arr[i].NameStem}:{d:+0;-0}";
                        Vector2 ngap=arr[j].Center-arr[i].Center;if(!nameSamples.TryGetValue(key,out var ns)){ns=new List<Vector2>();nameSamples[key]=ns;}ns.Add(ngap);
                        string reverse=$"SEQ:{arr[i].NameStem}:{-d:+0;-0}";if(!nameSamples.TryGetValue(reverse,out var rs)){rs=new List<Vector2>();nameSamples[reverse]=rs;}rs.Add(-ngap);profile.NameRelationCount++;
                    }
                }
                profile.MapCount++;
            }
            catch(Exception ex){Log("SMART MAP training parse "+Path.GetFileName(file)+": "+ex.Message);}
            progress?.Invoke(20+(int)(150f*(fi+1)/Math.Max(1,files.Length)),$"Studying official Rain World maps: {fi+1}/{Math.Max(1,files.Length)}");
        }
        foreach(var kv in dirSamples)profile.DirectionGap[kv.Key]=WorldSmartMapMedian(kv.Value);
        foreach(var kv in sigSamples)if(kv.Value.Count>=4)profile.SignatureGap[kv.Key]=WorldSmartMapMedian(kv.Value);
        foreach(var kv in exactPairSamples)profile.ExactPairGap[kv.Key]=WorldSmartMapMedian(kv.Value);
        foreach(var kv in nameSamples)if(kv.Value.Count>=3)profile.NameGap[kv.Key]=WorldSmartMapMedian(kv.Value);
        foreach(var kv in shapeSamples)if(kv.Value.Count>=3)profile.ShapeGap[kv.Key]=WorldSmartMapMedian(kv.Value);
        foreach(var kv in layerVotes){int best=0;for(int i=1;i<3;i++)if(kv.Value[i]>kv.Value[best])best=i;profile.ExactRoomLayer[kv.Key]=best;}
        lock(worldSmartMapStateLock){worldSmartMapTrainingCache=profile;worldSmartMapTrainingCacheDirectory=directory;}
        return profile;
    }

    private static Vector2 WorldSmartMapFallbackGap(int da,int db)
    {
        // Robust medians from the bundled official maps, in MapEditor (Y-down) coordinates.
        return (Math.Clamp(da,0,3)*4+Math.Clamp(db,0,3)) switch
        {
            0=>new Vector2(2,73),1=>new Vector2(31,52),2=>new Vector2(52,0),3=>new Vector2(54,-19),
            4=>new Vector2(-78,-30),5=>new Vector2(87,19),6=>new Vector2(43,-39),7=>new Vector2(0,-57),
            8=>new Vector2(-58,0),9=>new Vector2(-40,42),10=>new Vector2(2,-62),11=>new Vector2(-44,-37),
            12=>new Vector2(-43,47),13=>new Vector2(0,52),14=>new Vector2(44,26),_=>new Vector2(21,0)
        };
    }

    private static Vector2 WorldSmartMapStatVector(WorldSmartMapVectorStat s)=>s==null?Vector2.Zero:new Vector2(s.X,s.Y);

    private static bool WorldSmartMapTryNearestShapeGap(WorldSmartMapRoomInput a,WorldSmartMapRoomInput b,int da,int db,WorldSmartMapTrainingProfile training,out Vector2 gap,out float confidence)
    {
        gap=Vector2.Zero;confidence=0;if(training==null||training.ShapeExamples.Count==0||a?.ShapeDescriptor==null||b?.ShapeDescriptor==null||a.ShapeDescriptor.Length==0||b.ShapeDescriptor.Length==0)return false;
        Span<float> bestDist=stackalloc float[5];Span<Vector2> bestGap=stackalloc Vector2[5];for(int i=0;i<bestDist.Length;i++)bestDist[i]=float.MaxValue;
        foreach(var ex in training.ShapeExamples)
        {
            if(ex.DirA!=Math.Clamp(da,0,3)||ex.DirB!=Math.Clamp(db,0,3))continue;float d=WorldSmartMapShapeDescriptorDistance(a.ShapeDescriptor,ex.A)+WorldSmartMapShapeDescriptorDistance(b.ShapeDescriptor,ex.B);
            if(d>=bestDist[^1])continue;int slot=bestDist.Length-1;while(slot>0&&d<bestDist[slot-1]){bestDist[slot]=bestDist[slot-1];bestGap[slot]=bestGap[slot-1];slot--;}bestDist[slot]=d;bestGap[slot]=ex.Gap;
        }
        if(float.IsInfinity(bestDist[0])||bestDist[0]==float.MaxValue)return false;Vector2 sum=Vector2.Zero;float weight=0;int used=0;
        for(int i=0;i<bestDist.Length&&bestDist[i]<float.MaxValue;i++){float w=1f/(.18f+bestDist[i]);sum+=bestGap[i]*w;weight+=w;used++;}
        if(used==0||weight<=0)return false;gap=sum/weight;confidence=Math.Clamp(MathF.Exp(-bestDist[0]*.42f),.08f,.82f);return true;
    }

    private static Vector2 WorldSmartMapDesiredDelta(WorldSmartMapInput input,WorldSmartMapEdgeInput edge,WorldSmartMapTrainingProfile training,WorldSmartMapLearningFile learning)
    {
        int dk=Math.Clamp(edge.DirA,0,3)*4+Math.Clamp(edge.DirB,0,3);Vector2 gap;
        // If both names exist in an official map, reproduce that exact entrance-to-entrance relation
        // before falling back to generic direction/category style. This is the "recognize the room" prior.
        Vector2 exact=default;bool exactKnown=training!=null&&training.ExactPairGap.TryGetValue(edge.PairKey,out exact);
        if(exactKnown)gap=exact;
        else
        {
            if(training!=null&&!string.IsNullOrWhiteSpace(input.Rooms[edge.A].ShapeKey)&&!string.IsNullOrWhiteSpace(input.Rooms[edge.B].ShapeKey)&&training.ShapeGap.TryGetValue(WorldSmartMapShapeSignature(edge.DirA,edge.DirB,input.Rooms[edge.A].ShapeKey,input.Rooms[edge.B].ShapeKey),out var shapeGap))gap=shapeGap;
            else if(training!=null&&training.SignatureGap.TryGetValue(edge.Signature,out var sg))gap=sg;
            else if(training!=null&&training.DirectionGap.TryGetValue(dk,out var dg))gap=dg;
            else gap=WorldSmartMapFallbackGap(edge.DirA,edge.DirB);
            // Nearest-neighbour visual retrieval is intentionally a blend, not an override: a custom
            // L/U/corridor-shaped room can borrow vanilla placement style while topology still wins.
            if(WorldSmartMapTryNearestShapeGap(input.Rooms[edge.A],input.Rooms[edge.B],edge.DirA,edge.DirB,training,out var visualGap,out float visualConfidence))gap=Vector2.Lerp(gap,visualGap,visualConfidence*.72f);
        }
        if(learning?.SignatureGaps!=null&&learning.SignatureGaps.TryGetValue(edge.Signature,out var learnedSig)&&learnedSig!=null&&learnedSig.Count>0)
        {
            float w=Math.Clamp(learnedSig.Count/20f,0f,.42f);gap=Vector2.Lerp(gap,WorldSmartMapStatVector(learnedSig),w);
        }
        if(learning?.PairGaps!=null&&learning.PairGaps.TryGetValue(edge.PairKey,out var learnedPair)&&learnedPair!=null&&learnedPair.Count>0)
        {
            float w=Math.Clamp(.55f+learnedPair.Count*.04f,.55f,.88f);gap=Vector2.Lerp(gap,WorldSmartMapStatVector(learnedPair),w);
        }
        var a=input.Rooms[edge.A];var b=input.Rooms[edge.B];
        Vector2 la=WorldSmartMapLocalEndpoint(a.Width,a.Height,edge.TileA),lb=WorldSmartMapLocalEndpoint(b.Width,b.Height,edge.TileB);
        return gap-lb+la;
    }

    private static Vector2 WorldSmartMapBezier(Vector2 a,Vector2 b,Vector2 c,Vector2 d,float t)
    {
        float u=1f-t,uu=u*u,tt=t*t;return a*(uu*u)+b*(3f*uu*t)+c*(3f*u*tt)+d*(tt*t);
    }

    private static float WorldSmartMapGeometryOverlapPenalty(WorldSmartMapInput input,Vector2[] pos,int a,int b,int[] layers)
    {
        var ra=input.Rooms[a];var rb=input.Rooms[b];float layerScale=(layers==null||layers[a]==layers[b])?1f:.08f;
        Vector2 amin=pos[a]-new Vector2(ra.Width*1.5f,ra.Height*1.5f),amax=pos[a]+new Vector2(ra.Width*1.5f,ra.Height*1.5f);
        Vector2 bmin=pos[b]-new Vector2(rb.Width*1.5f,rb.Height*1.5f),bmax=pos[b]+new Vector2(rb.Width*1.5f,rb.Height*1.5f);
        float l=MathF.Max(amin.X,bmin.X),r=MathF.Min(amax.X,bmax.X),t=MathF.Max(amin.Y,bmin.Y),bt=MathF.Min(amax.Y,bmax.Y);if(r<=l||bt<=t)return 0;
        // No geometry available: preserve the old rectangle avoidance as a conservative fallback.
        if(!ra.HasGeometry||!rb.HasGeometry)return ((r-l)*(bt-t)/9f)*.055f*layerScale;
        float area=(r-l)*(bt-t);float step=area>180000f?9f:(area>60000f?6f:3f);float penalty=0;int samples=0;
        for(float y=t+step*.5f;y<bt;y+=step)for(float x=l+step*.5f;x<r;x+=step)
        {
            Vector2 q=new(x,y);byte ma=WorldSmartMapMaskAtPoint(ra,pos[a],q,out bool ia),mb=WorldSmartMapMaskAtPoint(rb,pos[b],q,out bool ib);if(!ia||!ib)continue;samples++;
            if(ma==2&&mb==2)penalty+=12f;else if(ma==2||mb==2)penalty+=(ma==1||mb==1)?7f:2.2f;else if(ma==1&&mb==1)penalty+=3.2f;else if(ma==1||mb==1)penalty+=.75f;else penalty+=.08f;
        }
        // A small geometric-overlap floor keeps two completely-open rectangles from occupying the
        // exact same map space, while still allowing human-like interlocking around cavities.
        return (penalty+MathF.Min(12f,MathF.Sqrt(MathF.Max(0,area))*.035f))*layerScale*MathF.Max(1f,9f/(step*step));
    }

    private static float WorldSmartMapConnectionPathPenalty(WorldSmartMapInput input,Vector2[] pos,int edgeIndex,int[] layers)
    {
        var e=input.Edges[edgeIndex];var a=input.Rooms[e.A];var b=input.Rooms[e.B];
        Vector2 pa=pos[e.A]+WorldSmartMapLocalEndpoint(a.Width,a.Height,e.TileA),pb=pos[e.B]+WorldSmartMapLocalEndpoint(b.Width,b.Height,e.TileB);float dist=Vector2.Distance(pa,pb);
        Vector2 da=e.OpenDirA.LengthSquared()>.01f?Vector2.Normalize(e.OpenDirA):WorldSmartMapDirectionVector(e.DirA),db=e.OpenDirB.LengthSquared()>.01f?Vector2.Normalize(e.OpenDirB):WorldSmartMapDirectionVector(e.DirB);
        float ha=Math.Clamp(20f+dist*.20f+e.ClearanceA*2.2f,22f,150f),hb=Math.Clamp(20f+dist*.20f+e.ClearanceB*2.2f,22f,150f);
        Vector2 ca=pa+da*ha,cb=pb+db*hb;float penalty=0;Vector2 prev=pa;
        // Broad phase against the whole virtual PNG: only rooms whose raster bounds touch the Bezier
        // control hull can possibly obstruct this connection. The expensive per-sample mask lookup
        // then runs on a tiny local list instead of every room in a huge region.
        float minX=MathF.Min(MathF.Min(pa.X,pb.X),MathF.Min(ca.X,cb.X))-6f,maxX=MathF.Max(MathF.Max(pa.X,pb.X),MathF.Max(ca.X,cb.X))+6f;
        float minY=MathF.Min(MathF.Min(pa.Y,pb.Y),MathF.Min(ca.Y,cb.Y))-6f,maxY=MathF.Max(MathF.Max(pa.Y,pb.Y),MathF.Max(ca.Y,cb.Y))+6f;var blockers=new List<int>();
        for(int ri=0;ri<input.Rooms.Length;ri++){var rr=input.Rooms[ri];Vector2 half=new(rr.Width*1.5f,rr.Height*1.5f);Vector2 rp=pos[ri];if(rp.X+half.X<minX||rp.X-half.X>maxX||rp.Y+half.Y<minY||rp.Y-half.Y>maxY)continue;blockers.Add(ri);}
        const int samples=22;
        for(int si=1;si<samples;si++)
        {
            float tt=si/(float)samples;Vector2 q=WorldSmartMapBezier(pa,ca,cb,pb,tt);penalty+=Vector2.Distance(prev,q)*.0025f;prev=q;
            foreach(int ri in blockers)
            {
                if((ri==e.A&&tt<.18f)||(ri==e.B&&tt>.82f))continue;byte mask=WorldSmartMapMaskAtPoint(input.Rooms[ri],pos[ri],q,out bool inside);if(!inside)continue;
                float layerScale=(layers==null||layers[ri]==layers[e.A]||layers[ri]==layers[e.B])?1f:.18f;
                if(ri==e.A||ri==e.B)penalty+=(mask==2?18f:(mask==1?7f:1.7f))*layerScale;
                else penalty+=(mask==2?14f:(mask==1?6f:1.25f))*layerScale;
            }
        }
        // Long routes are valid, but all else equal the human maps prefer a clean local connection.
        penalty+=MathF.Max(0f,dist-420f)*.012f;return penalty;
    }

    private static float WorldSmartMapOrient(Vector2 a,Vector2 b,Vector2 c)=>(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
    private static bool WorldSmartMapSegmentsCross(Vector2 a,Vector2 b,Vector2 c,Vector2 d)
    {
        float o1=WorldSmartMapOrient(a,b,c),o2=WorldSmartMapOrient(a,b,d),o3=WorldSmartMapOrient(c,d,a),o4=WorldSmartMapOrient(c,d,b);return o1*o2<-.01f&&o3*o4<-.01f;
    }

    private static float WorldSmartMapLocalVisualScore(WorldSmartMapInput input,Vector2[] pos,int roomIndex,Vector2 candidate,Vector2[] targets,WorldSmartMapTrainingProfile training,WorldSmartMapLearningFile learning,bool[] manualAnchors,Vector2[] anchors,bool refine,int[] layers,List<int>[] incident)
    {
        Vector2 old=pos[roomIndex];pos[roomIndex]=candidate;float score=0;
        try
        {
            for(int j=0;j<input.Rooms.Length;j++)if(j!=roomIndex)score+=WorldSmartMapGeometryOverlapPenalty(input,pos,roomIndex,j,layers);
            foreach(int ei in incident[roomIndex])
            {
                var e=input.Edges[ei];Vector2 actual=pos[e.B]-pos[e.A],err=actual-targets[ei];score+=err.LengthSquared()*.0032f;score+=WorldSmartMapConnectionPathPenalty(input,pos,ei,layers)*2.1f;
                // A connection should actually leave in the direction of the room's opening, not wrap
                // around behind the room because the graph spring happened to find a short vector.
                int other=e.A==roomIndex?e.B:e.A;Vector2 endpointHere=pos[roomIndex]+WorldSmartMapLocalEndpoint(input.Rooms[roomIndex].Width,input.Rooms[roomIndex].Height,e.A==roomIndex?e.TileA:e.TileB);
                Vector2 endpointOther=pos[other]+WorldSmartMapLocalEndpoint(input.Rooms[other].Width,input.Rooms[other].Height,e.A==roomIndex?e.TileB:e.TileA);Vector2 v=endpointOther-endpointHere;
                Vector2 outDir=e.A==roomIndex?e.OpenDirA:e.OpenDirB;if(outDir.LengthSquared()>.01f&&v.LengthSquared()>.01f){float dot=Vector2.Dot(Vector2.Normalize(v),Vector2.Normalize(outDir));if(dot<.15f)score+=(.15f-dot)*95f;}
                // Penalize visible crossings against unrelated connections using endpoint segments as
                // a cheap broad phase; the raster curve test above handles room obstruction.
                Vector2 p0=pos[e.A]+WorldSmartMapLocalEndpoint(input.Rooms[e.A].Width,input.Rooms[e.A].Height,e.TileA),p1=pos[e.B]+WorldSmartMapLocalEndpoint(input.Rooms[e.B].Width,input.Rooms[e.B].Height,e.TileB);
                for(int oj=0;oj<input.Edges.Length;oj++)
                {
                    if(oj==ei)continue;var o=input.Edges[oj];if(o.A==e.A||o.A==e.B||o.B==e.A||o.B==e.B)continue;
                    Vector2 q0=pos[o.A]+WorldSmartMapLocalEndpoint(input.Rooms[o.A].Width,input.Rooms[o.A].Height,o.TileA),q1=pos[o.B]+WorldSmartMapLocalEndpoint(input.Rooms[o.B].Width,input.Rooms[o.B].Height,o.TileB);if(WorldSmartMapSegmentsCross(p0,p1,q0,q1))score+=24f;
                }
            }
            // Acronym/number inference is a soft prior. It never beats geometry or actual topology,
            // but it breaks ties the same way a human recognizes A01/A02/A03 as a family.
            for(int j=0;j<input.Rooms.Length;j++)if(j!=roomIndex)
            {
                string key=WorldSmartMapNameRelationKey(input.Rooms[roomIndex],input.Rooms[j]);if(string.IsNullOrWhiteSpace(key))continue;Vector2 desired;bool have=false;
                if(learning?.NameGaps!=null&&learning.NameGaps.TryGetValue(key,out var ls)&&ls!=null&&ls.Count>0){desired=WorldSmartMapStatVector(ls);have=true;}
                else if(training!=null&&training.NameGap.TryGetValue(key,out var ng)){desired=ng;have=true;}else desired=Vector2.Zero;
                if(have){Vector2 er=(pos[j]-pos[roomIndex])-desired;score+=er.LengthSquared()*.00018f;}
            }
            if(refine&&anchors!=null&&roomIndex<anchors.Length&&input.Rooms[roomIndex].HasMapPos)
            {
                float d=Vector2.Distance(candidate,anchors[roomIndex]);float strength=manualAnchors!=null&&manualAnchors[roomIndex]?1.6f:.22f;score+=d*d*.012f*strength;
            }
            // Keep enormous islands from forming when several candidates are otherwise equivalent.
            Vector2 neighborCenter=Vector2.Zero;int nc=0;foreach(int ei in incident[roomIndex]){var e=input.Edges[ei];int j=e.A==roomIndex?e.B:e.A;neighborCenter+=pos[j];nc++;}if(nc>0)score+=Vector2.DistanceSquared(candidate,neighborCenter/nc)*.00008f;
            return score;
        }
        finally{pos[roomIndex]=old;}
    }

    private static void WorldSmartMapOptimizeLayers(WorldSmartMapInput input,Vector2[] pos,int[] layers,bool[] manualAnchors,bool refine,WorldSmartMapTrainingProfile training,CancellationToken token,Action<int,string> progress)
    {
        if(refine||input.Rooms.Length<2)return;int n=input.Rooms.Length;var incident=new List<int>[n];for(int i=0;i<n;i++)incident[i]=new();for(int ei=0;ei<input.Edges.Length;ei++){incident[input.Edges[ei].A].Add(ei);incident[input.Edges[ei].B].Add(ei);}
        for(int pass=0;pass<3;pass++)
        {
            token.ThrowIfCancellationRequested();bool changed=false;
            for(int i=0;i<n;i++)
            {
                if(manualAnchors[i]||training.ExactRoomLayer.ContainsKey(input.Rooms[i].Name))continue;int oldLayer=layers[i],bestLayer=oldLayer;float best= float.MaxValue;
                for(int layer=0;layer<3;layer++)
                {
                    int previous=layers[i];layers[i]=layer;float score=layer==oldLayer?0f:3.5f;
                    for(int j=0;j<n;j++)if(j!=i&&layers[j]==layer)score+=WorldSmartMapGeometryOverlapPenalty(input,pos,i,j,layers)*1.25f;
                    foreach(int ei in incident[i]){var e=input.Edges[ei];int j=e.A==i?e.B:e.A;score+=Math.Abs(layer-layers[j])*7.5f;}
                    if(!string.IsNullOrWhiteSpace(input.Rooms[i].Subregion))for(int j=0;j<n;j++)if(j!=i&&input.Rooms[j].Subregion.Equals(input.Rooms[i].Subregion,StringComparison.OrdinalIgnoreCase)&&layers[j]!=layer)score+=.35f;
                    layers[i]=previous;if(score<best){best=score;bestLayer=layer;}
                }
                if(bestLayer!=oldLayer)
                {
                    layers[i]=oldLayer;float oldScore=0;for(int j=0;j<n;j++)if(j!=i&&layers[j]==oldLayer)oldScore+=WorldSmartMapGeometryOverlapPenalty(input,pos,i,j,layers)*1.25f;
                    foreach(int ei in incident[i]){var e=input.Edges[ei];int j=e.A==i?e.B:e.A;oldScore+=Math.Abs(oldLayer-layers[j])*7.5f;}
                    if(best+8f<oldScore){layers[i]=bestLayer;input.Rooms[i].Layer=bestLayer;changed=true;}
                }
            }
            progress?.Invoke(785+pass*4,$"Depth-layer reasoning: pass {pass+1}/3");if(!changed)break;
        }
    }

    private static void WorldSmartMapVisualReasoning(WorldSmartMapInput input,Vector2[] pos,Vector2[] targets,WorldSmartMapTrainingProfile training,WorldSmartMapLearningFile learning,bool[] manualAnchors,Vector2[] anchors,bool refine,int[] layers,CancellationToken token,Action<int,string> progress)
    {
        int n=input.Rooms.Length;if(n==0)return;var incident=new List<int>[n];for(int i=0;i<n;i++)incident[i]=new();for(int ei=0;ei<input.Edges.Length;ei++){incident[input.Edges[ei].A].Add(ei);incident[input.Edges[ei].B].Add(ei);}
        int seed=17;foreach(char c in input.Region??string.Empty)seed=unchecked(seed*31+c);var rng=new Random(seed);
        int passes=refine?5:9;int[] order=Enumerable.Range(0,n).OrderByDescending(i=>incident[i].Count).ThenBy(i=>input.Rooms[i].Name,StringComparer.OrdinalIgnoreCase).ToArray();
        for(int pass=0;pass<passes;pass++)
        {
            token.ThrowIfCancellationRequested();float radius=refine?(manualAnchors.Any(x=>x)?MathF.Max(5f,20f-pass*2.5f):MathF.Max(8f,34f-pass*4f)):MathF.Max(18f,115f-pass*11f);
            for(int oi=0;oi<order.Length;oi++)
            {
                token.ThrowIfCancellationRequested();int i=order[oi];Vector2 start=pos[i];var candidates=new List<Vector2>(48){start};Vector2 predSum=Vector2.Zero;int predCount=0;
                foreach(int ei in incident[i])
                {
                    var e=input.Edges[ei];Vector2 pred=e.A==i?pos[e.B]-targets[ei]:pos[e.A]+targets[ei];predSum+=pred;predCount++;candidates.Add(refine?Vector2.Lerp(start,pred,manualAnchors[i] ? .12f : .32f):pred);
                }
                if(predCount>1)candidates.Add(refine?Vector2.Lerp(start,predSum/predCount,.28f):predSum/predCount);
                // Name-family predicted candidates learned from vanilla maps and the user's project.
                for(int j=0;j<n;j++)if(j!=i)
                {
                    string key=WorldSmartMapNameRelationKey(input.Rooms[i],input.Rooms[j]);if(string.IsNullOrWhiteSpace(key))continue;Vector2 desired;bool have=false;
                    if(learning?.NameGaps!=null&&learning.NameGaps.TryGetValue(key,out var ls)&&ls!=null&&ls.Count>0){desired=WorldSmartMapStatVector(ls);have=true;}else if(training.NameGap.TryGetValue(key,out var ng)){desired=ng;have=true;}else desired=Vector2.Zero;
                    if(have)candidates.Add(refine?Vector2.Lerp(start,pos[j]-desired,.20f):pos[j]-desired);
                }
                float localRadius=refine&&manualAnchors[i]?MathF.Min(radius,12f):radius;for(int d=0;d<12;d++){float ang=MathF.PI*2f*d/12f;Vector2 v=new(MathF.Cos(ang),MathF.Sin(ang));candidates.Add(start+v*localRadius);candidates.Add(start+v*(localRadius*.48f));}
                for(int r=0;r<8;r++){float ang=(float)rng.NextDouble()*MathF.PI*2f,rr=(.25f+(float)rng.NextDouble()*.9f)*localRadius;candidates.Add(start+new Vector2(MathF.Cos(ang),MathF.Sin(ang))*rr);}
                float bestScore=WorldSmartMapLocalVisualScore(input,pos,i,start,targets,training,learning,manualAnchors,anchors,refine,layers,incident);Vector2 best=start;
                foreach(Vector2 raw in candidates)
                {
                    Vector2 c=raw;if(refine&&input.Rooms[i].HasMapPos){float max=manualAnchors[i]?26f:110f;Vector2 delta=c-anchors[i];if(delta.LengthSquared()>max*max)c=anchors[i]+Vector2.Normalize(delta)*max;}
                    float sc=WorldSmartMapLocalVisualScore(input,pos,i,c,targets,training,learning,manualAnchors,anchors,refine,layers,incident);if(sc<bestScore-.001f){bestScore=sc;best=c;}
                }
                pos[i]=best;
            }
            progress?.Invoke(800+(int)(85f*(pass+1)/passes),$"Visual PNG reasoning: candidate pass {pass+1}/{passes}");
        }

        // Deterministic simulated annealing. The old solver got stuck in compact local minima; this
        // deliberately spends CPU exploring alternatives and occasionally accepts a worse move.
        int steps=Math.Clamp(n*(refine?14:34),450,7000);for(int step=0;step<steps;step++)
        {
            token.ThrowIfCancellationRequested();int i=rng.Next(n);float u=step/(float)Math.Max(1,steps-1),temperature=55f*(1f-u)+1.5f;float radius=(refine?(manualAnchors[i]?9f:32f):95f)*(1f-.78f*u);
            Vector2 old=pos[i];float oldScore=WorldSmartMapLocalVisualScore(input,pos,i,old,targets,training,learning,manualAnchors,anchors,refine,layers,incident);float ang=(float)rng.NextDouble()*MathF.PI*2f,rr=(float)Math.Sqrt(rng.NextDouble())*radius;Vector2 proposal=old+new Vector2(MathF.Cos(ang),MathF.Sin(ang))*rr;
            if(refine&&input.Rooms[i].HasMapPos){float max=manualAnchors[i]?28f:120f;Vector2 delta=proposal-anchors[i];if(delta.LengthSquared()>max*max)proposal=anchors[i]+Vector2.Normalize(delta)*max;}
            float nextScore=WorldSmartMapLocalVisualScore(input,pos,i,proposal,targets,training,learning,manualAnchors,anchors,refine,layers,incident);float diff=nextScore-oldScore;bool accept=diff<=0||rng.NextDouble()<Math.Exp(-diff/Math.Max(.001f,temperature));if(accept)pos[i]=proposal;
            if(step%50==0)progress?.Invoke(888+(int)(105f*(step+1)/steps),$"Visual annealing: {step+1}/{steps} hypotheses");
        }
    }

    private static int WorldSmartMapCountOverlaps(WorldSmartMapInput input,Vector2[] pos)
    {
        int count=0;for(int i=0;i<input.Rooms.Length;i++)for(int j=i+1;j<input.Rooms.Length;j++)
        {
            if(input.Rooms[i].Layer!=input.Rooms[j].Layer)continue;
            float hx=(input.Rooms[i].Width+input.Rooms[j].Width)*1.5f+9f,hy=(input.Rooms[i].Height+input.Rooms[j].Height)*1.5f+9f;
            if(Math.Abs(pos[j].X-pos[i].X)<hx&&Math.Abs(pos[j].Y-pos[i].Y)<hy)count++;
        }
        return count;
    }

    private static float WorldSmartMapMedianEdgeError(WorldSmartMapInput input,Vector2[] pos,Vector2[] targets)
    {
        if(input.Edges.Length==0)return 0;float[] errors=new float[input.Edges.Length];
        for(int i=0;i<input.Edges.Length;i++){var e=input.Edges[i];errors[i]=Vector2.Distance(pos[e.B]-pos[e.A],targets[i]);}
        Array.Sort(errors);int m=errors.Length/2;return errors.Length%2==1?errors[m]:(errors[m-1]+errors[m])*.5f;
    }

    private static bool WorldSmartMapLooksAuthored(WorldSmartMapInput input,WorldSmartMapLearningFile learning,Vector2[] current)
    {
        int mapped=input.Rooms.Count(r=>r.HasMapPos);if(input.Rooms.Length==0||mapped<2)return false;
        if(((learning?.ManualMoves??0)>=2||(learning?.SmartRuns??0)>0)&&mapped>=Math.Max(2,(int)MathF.Ceiling(input.Rooms.Length*.35f)))return true;
        if(mapped<input.Rooms.Length*.72f)return false;
        int overlap=0;for(int i=0;i<input.Rooms.Length;i++)if(input.Rooms[i].HasMapPos)for(int j=i+1;j<input.Rooms.Length;j++)if(input.Rooms[j].HasMapPos&&input.Rooms[i].Layer==input.Rooms[j].Layer)
        {float hx=(input.Rooms[i].Width+input.Rooms[j].Width)*1.5f+9f,hy=(input.Rooms[i].Height+input.Rooms[j].Height)*1.5f+9f;if(Math.Abs(current[j].X-current[i].X)<hx&&Math.Abs(current[j].Y-current[i].Y)<hy)overlap++;}
        if(overlap>Math.Max(3,mapped/5))return false;
        Vector2 min=new(float.MaxValue,float.MaxValue),max=new(float.MinValue,float.MinValue);int used=0;
        for(int i=0;i<input.Rooms.Length;i++)if(input.Rooms[i].HasMapPos){min=Vector2.Min(min,current[i]);max=Vector2.Max(max,current[i]);used++;}
        if(used<2)return false;Vector2 span=max-min;return span.X>120f||span.Y>120f;
    }

    private static void WorldSmartMapResolveOverlaps(WorldSmartMapInput input,Vector2[] pos,bool[] manualAnchors,float strength)
    {
        if(input.Rooms.Length<2)return;
        const float cell=420f;var grid=new Dictionary<(int,int),List<int>>();
        for(int i=0;i<input.Rooms.Length;i++)
        {
            int gx=(int)MathF.Floor(pos[i].X/cell),gy=(int)MathF.Floor(pos[i].Y/cell);var key=(gx,gy);if(!grid.TryGetValue(key,out var list)){list=new List<int>();grid[key]=list;}list.Add(i);
        }
        var visited=new HashSet<long>();
        foreach(var kv in grid)
        {
            int cx=kv.Key.Item1,cy=kv.Key.Item2;
            foreach(int i in kv.Value)for(int ox=-1;ox<=1;ox++)for(int oy=-1;oy<=1;oy++)if(grid.TryGetValue((cx+ox,cy+oy),out var other))foreach(int j in other)
            {
                if(j<=i||input.Rooms[i].Layer!=input.Rooms[j].Layer)continue;long key=((long)i<<32)|(uint)j;if(!visited.Add(key))continue;
                float hx=(input.Rooms[i].Width+input.Rooms[j].Width)*1.5f+16f,hy=(input.Rooms[i].Height+input.Rooms[j].Height)*1.5f+16f;
                float dx=pos[j].X-pos[i].X,dy=pos[j].Y-pos[i].Y,px=hx-Math.Abs(dx),py=hy-Math.Abs(dy);if(px<=0||py<=0)continue;
                Vector2 push;if(px<py){float sign=dx>=0?1f:-1f;push=new Vector2(sign*px*strength,0);}else{float sign=dy>=0?1f:-1f;push=new Vector2(0,sign*py*strength);}
                float mi=(manualAnchors!=null&&manualAnchors[i]) ? .18f : 1f;float mj=(manualAnchors!=null&&manualAnchors[j]) ? .18f : 1f;float sum=Math.Max(.001f,mi+mj);
                pos[i]-=push*(mi/sum);pos[j]+=push*(mj/sum);
            }
        }
    }

    private static int WorldSmartMapBuildInitialLayout(WorldSmartMapInput input,Vector2[] pos,Vector2[] targets,bool[] placed,Action<int,string> progress,CancellationToken token)
    {
        int n=input.Rooms.Length;var adjacency=new List<(int Neighbor,int Edge,bool Forward)>[n];for(int i=0;i<n;i++)adjacency[i]=new();
        for(int ei=0;ei<input.Edges.Length;ei++){var e=input.Edges[ei];adjacency[e.A].Add((e.B,ei,true));adjacency[e.B].Add((e.A,ei,false));}
        var remaining=new HashSet<int>(Enumerable.Range(0,n));int components=0;float componentCursor=0;
        while(remaining.Count>0)
        {
            token.ThrowIfCancellationRequested();components++;
            int root=remaining.OrderByDescending(i=>input.Rooms[i].RegionNamed?1:0).ThenByDescending(i=>adjacency[i].Count).ThenBy(i=>input.Rooms[i].Category=="OFFSCREEN"?1:0).First();
            var queue=new Queue<int>();var component=new List<int>();queue.Enqueue(root);remaining.Remove(root);placed[root]=true;pos[root]=new Vector2(componentCursor,0);
            while(queue.Count>0)
            {
                int i=queue.Dequeue();component.Add(i);
                foreach(var link in adjacency[i])
                {
                    int j=link.Neighbor;if(!remaining.Contains(j))continue;
                    var predictions=new List<Vector2>();
                    foreach(var back in adjacency[j])if(placed[back.Neighbor])
                    {
                        var ee=input.Edges[back.Edge];Vector2 t=targets[back.Edge];predictions.Add(back.Forward?pos[back.Neighbor]-t:pos[back.Neighbor]+t);
                    }
                    if(predictions.Count==0)
                    {
                        Vector2 t=targets[link.Edge];pos[j]=link.Forward?pos[i]+t:pos[i]-t;
                    }
                    else{Vector2 sum=Vector2.Zero;foreach(var p in predictions)sum+=p;pos[j]=sum/predictions.Count;}
                    placed[j]=true;remaining.Remove(j);queue.Enqueue(j);
                }
            }
            if(component.Count>0)
            {
                Vector2 min=new(float.MaxValue,float.MaxValue),max=new(float.MinValue,float.MinValue);
                foreach(int i in component)
                {
                    Vector2 half=new(input.Rooms[i].Width*1.5f,input.Rooms[i].Height*1.5f);min=Vector2.Min(min,pos[i]-half);max=Vector2.Max(max,pos[i]+half);
                }
                Vector2 shift=new(componentCursor-min.X,-(min.Y+max.Y)*.5f);foreach(int i in component)pos[i]+=shift;componentCursor+=(max.X-min.X)+260f;
            }
            progress?.Invoke(240+Math.Min(110,(int)(110f*(n-remaining.Count)/Math.Max(1,n))),$"Building connected components: {n-remaining.Count}/{n} rooms");
        }
        return components;
    }

    private static WorldSmartMapResult WorldSmartMapSolve(WorldSmartMapInput input,CancellationToken token,Action<int,string> progress)
    {
        progress?.Invoke(5,"Preparing Smart Map Visual AI...");
        WorldSmartMapTrainingProfile training=WorldSmartMapBuildTrainingProfile(input.TrainingDirectory,token,progress);
        token.ThrowIfCancellationRequested();progress?.Invoke(180,$"Learned {training.MapCount} official maps / {training.EdgeCount} connections / {training.NameRelationCount} name relations");
        WorldSmartMapLearningFile localLearning=WorldSmartMapLoadLearningFile(input.LearningPath);
        WorldSmartMapLearningFile styleLearning=WorldSmartMapLoadSolverLearning(input,localLearning);
        int n=input.Rooms.Length;Vector2[] current=new Vector2[n];for(int i=0;i<n;i++)current[i]=input.Rooms[i].Position;
        Vector2[] targets=new Vector2[input.Edges.Length];for(int i=0;i<input.Edges.Length;i++)targets[i]=WorldSmartMapDesiredDelta(input,input.Edges[i],training,styleLearning);
        bool refine=WorldSmartMapLooksAuthored(input,localLearning,current);progress?.Invoke(215,refine?"Existing authored organization detected: visual refinement mode":"Unorganized/new map detected: full visual organization mode");
        bool[] manualAnchors=new bool[n];for(int i=0;i<n;i++)manualAnchors[i]=localLearning.Rooms!=null&&localLearning.Rooms.TryGetValue(input.Rooms[i].Name,out var mem)&&mem!=null&&mem.ManualMoves>0;
        int[] solvedLayers=new int[n];for(int i=0;i<n;i++)
        {
            solvedLayers[i]=Math.Clamp(input.Rooms[i].Layer,0,2);
            // Exact official names can recover the vanilla depth layer in full-organization mode.
            // Never override a layer the user has manually taught the project cache.
            if(!refine&&!manualAnchors[i]&&training.ExactRoomLayer.TryGetValue(input.Rooms[i].Name,out int officialLayer))solvedLayers[i]=Math.Clamp(officialLayer,0,2);
            input.Rooms[i].Layer=solvedLayers[i];
        }
        progress?.Invoke(230,$"Rasterized {input.Rooms.Count(r=>r.HasGeometry)}/{n} room geometries (solid/floor/air)");

        Vector2[] pos=new Vector2[n];bool[] placed=new bool[n];int components;
        if(refine)
        {
            for(int i=0;i<n;i++){pos[i]=input.Rooms[i].HasMapPos?input.Rooms[i].Position:Vector2.Zero;placed[i]=input.Rooms[i].HasMapPos;}
            var adjacency=new List<(int Neighbor,int Edge,bool Forward)>[n];for(int i=0;i<n;i++)adjacency[i]=new();for(int ei=0;ei<input.Edges.Length;ei++){var e=input.Edges[ei];adjacency[e.A].Add((e.B,ei,true));adjacency[e.B].Add((e.A,ei,false));}
            bool changed=true;int passes=0;while(changed&&passes++<n){changed=false;for(int i=0;i<n;i++)if(!placed[i])
            {
                var preds=new List<Vector2>();foreach(var link in adjacency[i])if(placed[link.Neighbor]){Vector2 t=targets[link.Edge];preds.Add(link.Forward?pos[link.Neighbor]-t:pos[link.Neighbor]+t);}if(preds.Count==0)continue;
                Vector2 sum=Vector2.Zero;foreach(var q in preds)sum+=q;pos[i]=sum/preds.Count;placed[i]=true;changed=true;
            }}
            float cursor=0;for(int i=0;i<n;i++)if(!placed[i]){pos[i]=new Vector2(cursor,420);cursor+=input.Rooms[i].Width*3f+80;placed[i]=true;}
            components=WorldSmartMapCountComponents(input);
        }
        else components=WorldSmartMapBuildInitialLayout(input,pos,targets,placed,progress,token);
        int overlapsBefore=WorldSmartMapCountOverlaps(input,current);float errorBefore=WorldSmartMapMedianEdgeError(input,current,targets);
        Vector2[] anchor=(Vector2[])pos.Clone();

        // Stage 1: topology solve. This gets the graph into the right basin cheaply before the much
        // more expensive geometry/pixel evaluator starts trying many alternative placements.
        const int iterations=260;
        for(int iter=0;iter<iterations;iter++)
        {
            token.ThrowIfCancellationRequested();float tt=iter/(float)Math.Max(1,iterations-1);float spring=refine?(.027f-.013f*tt):(.078f-.040f*tt);
            for(int ei=0;ei<input.Edges.Length;ei++)
            {
                var e=input.Edges[ei];Vector2 err=(pos[e.B]-pos[e.A])-targets[ei];float limit=180f;if(err.LengthSquared()>limit*limit)err=Vector2.Normalize(err)*limit;
                float ma=manualAnchors[e.A] ? .16f : 1f,mb=manualAnchors[e.B] ? .16f : 1f,sum=Math.Max(.001f,ma+mb);pos[e.A]+=err*spring*(ma/sum);pos[e.B]-=err*spring*(mb/sum);
            }
            if(iter%2==0)WorldSmartMapResolveOverlaps(input,pos,manualAnchors,refine ? .36f : .55f);
            if(refine)
            {
                for(int i=0;i<n;i++)
                {
                    if(!input.Rooms[i].HasMapPos)continue;float pull=manualAnchors[i] ? .050f : .010f;pos[i]=Vector2.Lerp(pos[i],anchor[i],pull);
                    Vector2 delta=pos[i]-anchor[i];float limit=manualAnchors[i]?34f:120f;if(delta.LengthSquared()>limit*limit)pos[i]=anchor[i]+Vector2.Normalize(delta)*limit;
                }
            }
            if(iter%5==0)WorldSmartMapSubregionCompact(input,pos,manualAnchors,refine ? .005f : .009f);
            if(iter%7==0)WorldSmartMapGatePeriphery(input,pos,manualAnchors,refine ? .003f : .006f);
            if(iter%5==0)progress?.Invoke(340+(int)(360f*(iter+1)/iterations),$"Topology pre-solve: {iter+1}/{iterations}");
        }

        progress?.Invoke(710,"Coarse cleanup before pixel reasoning...");
        for(int pass=0;pass<10;pass++){token.ThrowIfCancellationRequested();WorldSmartMapResolveOverlaps(input,pos,manualAnchors,refine ? .42f : .68f);WorldSmartMapEdgePolish(input,pos,targets,manualAnchors,refine);progress?.Invoke(710+pass*8,$"Coarse cleanup {pass+1}/10");}
        if(refine)for(int i=0;i<n;i++)if(input.Rooms[i].HasMapPos){Vector2 delta=pos[i]-anchor[i];float limit=manualAnchors[i]?40f:130f;if(delta.LengthSquared()>limit*limit)pos[i]=anchor[i]+Vector2.Normalize(delta)*limit;}
        WorldSmartMapPackDisconnectedComponents(input,pos,refine);
        WorldSmartMapOptimizeLayers(input,pos,solvedLayers,manualAnchors,refine,training,token,progress);

        // Stage 2: the actual "mini AI". It reasons against a sparse virtual PNG made from the room
        // geometry and tests connection curves/room interlocking instead of rectangle-only spacing.
        WorldSmartMapVisualReasoning(input,pos,targets,training,styleLearning,manualAnchors,anchor,refine,solvedLayers,token,progress);

        if(refine)
        {
            Vector2 oldCenter=WorldSmartMapMappedCenter(input,current),newCenter=WorldSmartMapMappedCenter(input,pos);Vector2 delta=oldCenter-newCenter;for(int i=0;i<n;i++)pos[i]+=delta;
        }
        int overlapsAfter=WorldSmartMapCountOverlaps(input,pos);float errorAfter=WorldSmartMapMedianEdgeError(input,pos,targets);
        progress?.Invoke(998,"Finalizing Smart Map Visual AI result...");
        return new WorldSmartMapResult
        {
            Region=input.Region,MapKey=input.MapKey,RoomNames=input.Rooms.Select(r=>r.Name).ToArray(),Positions=pos,Layers=solvedLayers,Refinement=refine,TrainingMaps=training.MapCount,TrainingEdges=training.EdgeCount,
            Components=components,OverlapsBefore=overlapsBefore,OverlapsAfter=overlapsAfter,MedianEdgeErrorBefore=errorBefore,MedianEdgeErrorAfter=errorAfter,
            Summary=$"{(refine?"Visually refined":"Visually organized")} {n} rooms / {input.Edges.Length} connections. Geometry-aware PNG search + acronym inference; rectangle overlaps {overlapsBefore}->{overlapsAfter}; entrance error {errorBefore:0.#}->{errorAfter:0.#}."
        };
    }

    private static int WorldSmartMapCountComponents(WorldSmartMapInput input)
    {
        int n=input.Rooms.Length;if(n==0)return 0;var adj=new List<int>[n];for(int i=0;i<n;i++)adj[i]=new();foreach(var e in input.Edges){adj[e.A].Add(e.B);adj[e.B].Add(e.A);}bool[] seen=new bool[n];int count=0;
        for(int i=0;i<n;i++)if(!seen[i]){count++;var q=new Queue<int>();q.Enqueue(i);seen[i]=true;while(q.Count>0){int x=q.Dequeue();foreach(int y in adj[x])if(!seen[y]){seen[y]=true;q.Enqueue(y);}}}return count;
    }

    private static void WorldSmartMapSubregionCompact(WorldSmartMapInput input,Vector2[] pos,bool[] manualAnchors,float strength)
    {
        var sums=new Dictionary<string,(Vector2 Sum,int Count)>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<input.Rooms.Length;i++){string s=input.Rooms[i].Subregion??string.Empty;if(string.IsNullOrWhiteSpace(s))continue;if(!sums.TryGetValue(s,out var v))v=(Vector2.Zero,0);v.Sum+=pos[i];v.Count++;sums[s]=v;}
        for(int i=0;i<input.Rooms.Length;i++){string s=input.Rooms[i].Subregion??string.Empty;if(string.IsNullOrWhiteSpace(s)||!sums.TryGetValue(s,out var v)||v.Count<2)continue;float m=manualAnchors[i] ? .15f : 1f;pos[i]=Vector2.Lerp(pos[i],v.Sum/v.Count,strength*m);}
    }

    private static void WorldSmartMapGatePeriphery(WorldSmartMapInput input,Vector2[] pos,bool[] manualAnchors,float strength)
    {
        if(input.Rooms.Length<2)return;Vector2 center=Vector2.Zero;int count=0;for(int i=0;i<input.Rooms.Length;i++)if(input.Rooms[i].Category!="OFFSCREEN"){center+=pos[i];count++;}if(count==0)return;center/=count;
        for(int i=0;i<input.Rooms.Length;i++)if(input.Rooms[i].Category=="GATE")
        {
            Vector2 d=pos[i]-center;if(d.LengthSquared()<1f)d=new Vector2(i%2==0?1:-1,0);d=Vector2.Normalize(d);float m=manualAnchors[i] ? .1f : 1f;pos[i]+=d*strength*80f*m;
        }
    }

    private static void WorldSmartMapEdgePolish(WorldSmartMapInput input,Vector2[] pos,Vector2[] targets,bool[] manualAnchors,bool refine)
    {
        float strength=refine ? .018f : .035f;for(int ei=0;ei<input.Edges.Length;ei++)
        {
            var e=input.Edges[ei];Vector2 err=(pos[e.B]-pos[e.A])-targets[ei];if(err.LengthSquared()>160f*160f)err=Vector2.Normalize(err)*160f;
            float ma=manualAnchors[e.A] ? .12f : 1f,mb=manualAnchors[e.B] ? .12f : 1f,sum=Math.Max(.001f,ma+mb);pos[e.A]+=err*strength*(ma/sum);pos[e.B]-=err*strength*(mb/sum);
        }
    }

    private static Vector2 WorldSmartMapMappedCenter(WorldSmartMapInput input,Vector2[] pos)
    {
        Vector2 sum=Vector2.Zero;int count=0;for(int i=0;i<input.Rooms.Length;i++)if(input.Rooms[i].HasMapPos){sum+=pos[i];count++;}return count>0?sum/count:Vector2.Zero;
    }

    private static void WorldSmartMapPackDisconnectedComponents(WorldSmartMapInput input,Vector2[] pos,bool refine)
    {
        if(refine||input.Rooms.Length<2)return;int n=input.Rooms.Length;var adj=new List<int>[n];for(int i=0;i<n;i++)adj[i]=new();foreach(var e in input.Edges){adj[e.A].Add(e.B);adj[e.B].Add(e.A);}
        bool[] seen=new bool[n];var comps=new List<List<int>>();for(int i=0;i<n;i++)if(!seen[i]){var c=new List<int>();var q=new Queue<int>();q.Enqueue(i);seen[i]=true;while(q.Count>0){int x=q.Dequeue();c.Add(x);foreach(int y in adj[x])if(!seen[y]){seen[y]=true;q.Enqueue(y);}}comps.Add(c);}
        if(comps.Count<=1)return;comps= comps.OrderByDescending(c=>c.Count).ToList();float cursor=0;
        foreach(var c in comps)
        {
            Vector2 min=new(float.MaxValue,float.MaxValue),max=new(float.MinValue,float.MinValue);foreach(int i in c){Vector2 h=new(input.Rooms[i].Width*1.5f,input.Rooms[i].Height*1.5f);min=Vector2.Min(min,pos[i]-h);max=Vector2.Max(max,pos[i]+h);}Vector2 shift=new(cursor-min.X,-(min.Y+max.Y)*.5f);foreach(int i in c)pos[i]+=shift;cursor+=(max.X-min.X)+260f;
        }
    }

    private static WorldSmartMapInput WorldSmartMapCreateInput()
    {
        string learningPath=WorldSmartMapLearningPath();
        string projectLearningDirectory=(currentProject!=null&&currentProject.Kind==RexProjectKind.World)?(Path.GetDirectoryName(learningPath)??string.Empty):string.Empty;
        var input=new WorldSmartMapInput{Region=worldRegion??string.Empty,MapKey=WorldSmartMapMapKey(),TrainingDirectory=WorldBundledOfficialMapDirectory(),LearningPath=learningPath,ProjectLearningDirectory=projectLearningDirectory};
        var index=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);var rooms=new List<WorldSmartMapRoomInput>();
        for(int i=0;i<worldRooms.Count;i++)
        {
            WorldRoom r=worldRooms[i];if(r==null)continue;int idx=rooms.Count;index[r.Name]=idx;
            var ri=new WorldSmartMapRoomInput{Name=r.Name,Category=WorldSmartMapCategory(r.Name),Subregion=r.MapSubregion??string.Empty,Position=r.MapEditorPos,HasMapPos=r.HasMapPos,Layer=Math.Clamp(r.MapLayer,0,2),Width=Math.Max(1,WorldMapRoomWidth(r)),Height=Math.Max(1,WorldMapRoomHeight(r)),RegionNamed=WorldSmartMapRoomMatchesRegion(r.Name,worldRegion)};
            WorldSmartMapFillGeometry(r,ri);rooms.Add(ri);
        }
        var edges=new List<WorldSmartMapEdgeInput>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var c in worldMapConnections)
        {
            if(c==null||!index.TryGetValue(c.RoomA,out int a)||!index.TryGetValue(c.RoomB,out int b)||a==b)continue;string unordered=a<b?$"{a}:{b}":$"{b}:{a}";if(!seen.Add(unordered))continue;
            var ra=rooms[a];var rb=rooms[b];int da=Math.Clamp(c.DirA,0,3),db=Math.Clamp(c.DirB,0,3);edges.Add(new WorldSmartMapEdgeInput{A=a,B=b,TileA=c.PosA,TileB=c.PosB,DirA=da,DirB=db,PairKey=WorldSmartMapPairKey(ra.Name,rb.Name),Signature=WorldSmartMapSignature(da,db,ra.Category,rb.Category),OpenDirA=WorldSmartMapDirectionVector(da),OpenDirB=WorldSmartMapDirectionVector(db),ClearanceA=WorldSmartMapExitClearance(ra,c.PosA,da),ClearanceB=WorldSmartMapExitClearance(rb,c.PosB,db)});
        }
        input.Rooms=rooms.ToArray();input.Edges=edges.ToArray();return input;
    }

    private static void WorldSmartMapSetProgress(int permille,string status)
    {
        lock(worldSmartMapStateLock){worldSmartMapProgressPermille=Math.Clamp(permille,0,1000);worldSmartMapProgressStatus=status??string.Empty;}
    }

    private static void WorldSmartMapStart()
    {
        if(worldSmartMapTask!=null&&!worldSmartMapTask.IsCompleted)return;WorldMapEnsureInitialized();
        if(worldRooms.Count==0){worldSmartMapLastStatus="Smart Map: no rooms loaded.";return;}
        WorldSmartMapFlushLearningCache(true);WorldSmartMapInput input=WorldSmartMapCreateInput();
        if(input.Rooms.Length==0){worldSmartMapLastStatus="Smart Map: no rooms available.";return;}
        worldSmartMapCancellation?.Dispose();worldSmartMapCancellation=new CancellationTokenSource();CancellationToken token=worldSmartMapCancellation.Token;
        WorldSmartMapSetProgress(1,"Starting Smart Map Visual AI...");worldSmartMapLastStatus=string.Empty;
        worldSmartMapTask=Task.Run(()=>WorldSmartMapSolve(input,token,(p,s)=>WorldSmartMapSetProgress(p,s)),token);
    }

    private static void WorldSmartMapCancel()
    {
        try{worldSmartMapCancellation?.Cancel();}catch{}WorldSmartMapSetProgress(worldSmartMapProgressPermille,"Cancelling Smart Map Visual AI...");
    }

    private static void WorldSmartMapApplyResult(WorldSmartMapResult result)
    {
        if(result==null)return;
        if(!result.Region.Equals(worldRegion??string.Empty,StringComparison.OrdinalIgnoreCase)||!result.MapKey.Equals(WorldSmartMapMapKey(),StringComparison.OrdinalIgnoreCase)){worldSmartMapLastStatus="Smart Map result discarded because the active region/map changed.";return;}
        if(result.RoomNames.Length!=result.Positions.Length){worldSmartMapLastStatus="Smart Map result was incomplete and was not applied.";return;}
        WorldPushMapBulkUndo("Smart map visual organization");int applied=0;
        for(int i=0;i<result.RoomNames.Length;i++)
        {
            if(!worldRoomByName.TryGetValue(result.RoomNames[i],out var room)||room==null)continue;Vector2 p=result.Positions[i];if(float.IsNaN(p.X)||float.IsNaN(p.Y)||float.IsInfinity(p.X)||float.IsInfinity(p.Y))continue;
            room.HasMapPos=true;room.MapEditorPos=p;if(room.MapRoomWidth<=0)room.MapRoomWidth=WorldMapRoomWidth(room);if(room.MapRoomHeight<=0)room.MapRoomHeight=WorldMapRoomHeight(room);
            if(result.Layers!=null&&i<result.Layers.Length)room.MapLayer=Math.Clamp(result.Layers[i],0,2);
            if(!room.HasDevMapPos){room.DevMapPos=new Vector2(p.X,-p.Y);room.HasDevMapPos=true;}applied++;
        }
        worldMapEditorView=WorldMapEditorView.Canon;worldDirtyMap=true;worldDirtyMapImage=true;WorldMapMarkPackedContentDirty();worldFitPending=true;worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;
        WorldSmartMapLearningFile learning=WorldSmartMapGetLearning();lock(worldSmartMapLearningLock)
        {
            learning.SmartRuns=Math.Min(int.MaxValue-1,learning.SmartRuns+1);
            for(int i=0;i<result.RoomNames.Length;i++)if(worldRoomByName.TryGetValue(result.RoomNames[i],out var room)&&room!=null)
            {
                if(!learning.Rooms.TryGetValue(room.Name,out var rm)||rm==null){rm=new WorldSmartMapRoomMemory();learning.Rooms[room.Name]=rm;}rm.LastSmartX=room.MapEditorPos.X;rm.LastSmartY=room.MapEditorPos.Y;rm.HasLastSmart=true;if(rm.ManualMoves==0)rm.Layer=Math.Clamp(room.MapLayer,0,2);
            }
        }
        WorldSmartMapMarkLearningDirty();worldSmartMapLastStatus=$"Smart Map: {result.Summary} Trained from {result.TrainingMaps} official maps / {result.TrainingEdges} connections. Save Map when satisfied.";worldStatus=worldSmartMapLastStatus;
    }

    private static void WorldSmartMapPump()
    {
        WorldSmartMapFlushLearningCache(false);Task<WorldSmartMapResult> task=worldSmartMapTask;if(task==null||!task.IsCompleted)return;worldSmartMapTask=null;
        try
        {
            if(task.IsCanceled){worldSmartMapLastStatus="Smart Map cancelled.";WorldSmartMapSetProgress(0,string.Empty);return;}
            if(task.IsFaulted){string msg=task.Exception?.GetBaseException().Message??"unknown error";worldSmartMapLastStatus="Smart Map failed: "+msg;Log("SMART MAP failed: "+task.Exception);WorldSmartMapSetProgress(0,string.Empty);return;}
            WorldSmartMapResult result=task.Result;WorldSmartMapSetProgress(1000,"Applying Smart Map result...");WorldSmartMapApplyResult(result);WorldSmartMapSetProgress(0,string.Empty);
        }
        catch(Exception ex){worldSmartMapLastStatus="Smart Map failed: "+ex.Message;Log("SMART MAP apply failed: "+ex);WorldSmartMapSetProgress(0,string.Empty);}
    }

    private static void WorldSmartMapDrawUi()
    {
        WorldSmartMapPump();bool running=worldSmartMapTask!=null&&!worldSmartMapTask.IsCompleted;
        ImGui.Spacing();ImGui.TextDisabled("Smart organization - Visual AI");
        if(running)
        {
            int p;string s;lock(worldSmartMapStateLock){p=worldSmartMapProgressPermille;s=worldSmartMapProgressStatus;}
            float progress=Math.Clamp(p/1000f,0f,1f);ImGui.ProgressBar(progress,new Vector2(-1,0),$"{Math.Clamp((int)MathF.Round(progress*100f),0,100)}%");if(!string.IsNullOrWhiteSpace(s))ImGui.TextWrapped(s);
            if(RexImGui.Button("Cancel##world_smart_map_cancel",new Vector2(-1,0)))WorldSmartMapCancel();
        }
        else
        {
            if(RexImGui.Button("Smart map organization (Visual AI)##world_smart_map_start",new Vector2(-1,0)))WorldSmartMapStart();
            if(!string.IsNullOrWhiteSpace(worldSmartMapLastStatus))ImGui.TextWrapped(worldSmartMapLastStatus);
        }
    }
}
