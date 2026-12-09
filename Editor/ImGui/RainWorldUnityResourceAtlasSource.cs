using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World does not require its main Futile atlases to exist as loose files.
// FAtlas first checks the resolved disk path and then falls back to Unity Resources.Load.
// This reader mirrors that second half for the standalone RVE editor by resolving
// Assets/Resources/Atlases/* through globalgamemanagers -> ResourceManager -> resources.assets.
internal static class RainWorldUnityResourceAtlasSource
{
    internal sealed class Atlas : IDisposable
    {
        public string ResourcePath = "";
        public string MetadataJson = "";
        public Bitmap Bitmap;
        // Perf 2026-10-24: when true this Atlas borrows a bitmap owned by the per-session packed
        // atlas cache; Dispose becomes a no-op so the World capture loop's finally cannot free it.
        public bool Shared;
        public void Dispose(){if(Shared)return;try{Bitmap?.Dispose();}catch{}}
    }

    private sealed class CachedAtlas
    {
        public string Path="";
        public string Json="";
        public Bitmap Bitmap;
    }

    private sealed class ResourceEntry
    {
        public string Path = "";
        public AssetTypeValueField Pointer;
    }

    // Perf 2026-10-24: TryLoadAtlasesContaining used to rebuild the full AssetsTools pipeline
    // (LoadClassPackage + LoadAssetsFile(globalgamemanagers) + container walk + TextAsset reads +
    // texture decodes) on EVERY room whose wanted names were not loose-resolvable, measured as
    // part of the 130+ ms per-room prepare cost. Cache per install root: the atlas container rows,
    // each atlas JSON's frame names, and lazily decoded bitmaps. Names not covered by the cache
    // re-run the original player-data scan once; names indexed into NO atlas row mark as definitively
    // missing for this session (the serialized container is static) and are never re-walked.
    private static string cacheRoot="";
    private static readonly Dictionary<string,CachedAtlas> cacheByPath=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,string> cacheNameToPath=new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> cacheNameMissing=new(StringComparer.OrdinalIgnoreCase);
    private static bool cacheFullyEnumerated;

    internal static bool TryLoadAtlasesContaining(string rainWorldRoot,IEnumerable<string> wanted,out List<Atlas> atlases,out string detail)
    {
        atlases=new List<Atlas>();
        detail="";
        if(!string.Equals(cacheRoot,rainWorldRoot??"",StringComparison.OrdinalIgnoreCase))
        {
            foreach(var ca in cacheByPath.Values)try{ca.Bitmap?.Dispose();}catch{}
            cacheByPath.Clear();cacheNameToPath.Clear();cacheNameMissing.Clear();cacheFullyEnumerated=false;
            cacheRoot=rainWorldRoot??"";
        }
        var wantedSet=new HashSet<string>((wanted??Array.Empty<string>()).Where(s=>!string.IsNullOrWhiteSpace(s)),StringComparer.OrdinalIgnoreCase);
        if(wantedSet.Count==0){detail="no requested Futile elements";return true;}
        // Zero-AssetsTools fast path: everything requested is already indexed and decoded.
        var handled=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string n in wantedSet)
        {
            if(!cacheNameToPath.TryGetValue(n,out string cachedPath))continue;
            if(!cacheByPath.TryGetValue(cachedPath,out var ca)||ca.Bitmap==null)continue;
            handled.Add(n);
            if(!atlases.Any(a=>a.ResourcePath.Equals(ca.Path,StringComparison.OrdinalIgnoreCase)))
                atlases.Add(new Atlas{ResourcePath=ca.Path,MetadataJson=ca.Json,Bitmap=ca.Bitmap,Shared=true});
        }
        var remaining=wantedSet.Where(n=>
            !handled.Contains(n)&&
            !(cacheFullyEnumerated&&cacheNameMissing.Contains(n))).ToArray();
        if(remaining.Length==0)
        {
            detail=$"packed Futile atlas cache resolved {handled.Count} name(s); no player-data scan needed";
            if(wantedSet.Count==handled.Count)RuntimeObjectLog.WriteOnce("UNITY-ATLAS-CACHE","*","FutileAtlas","UnityResources",detail);
            return atlases.Count>0;
        }
        if(OriginalAtlasScan(rainWorldRoot,remaining,atlases,out string scanDetail))
        {
            detail=scanDetail;
            return true;
        }
        detail=scanDetail;return false;
    }

    internal static bool OriginalAtlasScan(string rainWorldRoot,string[] wantedArray,List<Atlas> atlases,out string detail)
    {
        detail="";
        var wantedSet=new HashSet<string>(wantedArray??Array.Empty<string>(),StringComparer.OrdinalIgnoreCase);
        string dataDir=Path.Combine(rainWorldRoot??"","RainWorld_Data");
        string ggmPath=Path.Combine(dataDir,"globalgamemanagers");
        if(!File.Exists(ggmPath)){detail="globalgamemanagers not found at "+ggmPath;return false;}
        string tpk=FindClassDataTpk();
        if(string.IsNullOrEmpty(tpk)){detail="classdata.tpk missing next to Rain Editor Xtreme runtime; rebuild with BuildEditorImGui.bat so the AssetsTools.NET type database is installed";return false;}

        var manager=new AssetsManager();
        try
        {
            manager.LoadClassPackage(tpk);
            var ggm=manager.LoadAssetsFile(ggmPath,true);
            manager.LoadClassDatabaseFromPackage(ggm.file.Metadata.UnityVersion);
            var infos=ggm.file.GetAssetsOfType(AssetClassID.ResourceManager);
            if(infos==null||infos.Count==0){detail="ResourceManager asset not found in globalgamemanagers";return false;}
            var root=manager.GetBaseField(ggm,infos[0]);
            var container=root["m_Container.Array"];
            if(container==null||container.IsDummy){detail="ResourceManager.m_Container missing";return false;}

            // Do not key these by path. Unity resource containers can contain more than one
            // typed asset at the same Resources.Load path; keeping the PPtrs separately lets us
            // select TextAsset vs Texture2D exactly like Resources.Load(path, typeof(...)).
            var entries=new List<ResourceEntry>();
            foreach(var row in container.Children)
            {
                try
                {
                    string p=NormalizeResourcePath(row[0].AsString);
                    if(p.Length==0||!p.Contains("/resources/atlases/",StringComparison.OrdinalIgnoreCase))continue;
                    entries.Add(new ResourceEntry{Path=p,Pointer=row[1]});
                }
                catch{}
            }

            foreach(var meta in entries)
            {
                string json;
                try
                {
                    var ext=manager.GetExtAsset(ggm,meta.Pointer);
                    if(ext.info==null||(AssetClassID)ext.info.TypeId!=AssetClassID.TextAsset||ext.baseField==null)continue;
                    json=ReadTextAssetPayload(ext.baseField);
                }
                catch{continue;}
                if(string.IsNullOrWhiteSpace(json)||json.IndexOf("\"frames\"",StringComparison.OrdinalIgnoreCase)<0)continue;
                // Perf 2026-10-24: every atlas row's frame names enter the session cache index. The
                // container rows are static for this installation, so after one full pass a name
                // present in NO row is definitively absent and never re-walked.
                RegisterCacheNames(meta.Path,json);
                if(!wantedSet.Any(n=>json.IndexOf(n,StringComparison.OrdinalIgnoreCase)>=0))continue;
                if(cacheByPath.TryGetValue(meta.Path,out var prevCa)&&prevCa.Bitmap!=null)continue;

                string metaBase=ResourceBase(meta.Path,".txt");
                foreach(var image in entries.Where(e=>SameAtlasResource(metaBase,e.Path)))
                {
                    try
                    {
                        var texExt=manager.GetExtAsset(ggm,image.Pointer);
                        if(texExt.info==null||(AssetClassID)texExt.info.TypeId!=AssetClassID.Texture2D||texExt.baseField==null)continue;
                        TextureFile tf=TextureFile.ReadTextureFile(texExt.baseField);
                        byte[] encoded=tf.FillPictureData(texExt.file);
                        if(encoded==null||encoded.Length==0)continue;
                        using var ms=new MemoryStream();
                        if(!tf.DecodeTextureImage(encoded,ms,ImageExportType.Png))continue;
                        ms.Position=0;
                        using var tmp=new Bitmap(ms);
                        var decoded=new Bitmap(tmp);
                        CacheBitmap(meta.Path,decoded);
                        atlases.Add(new Atlas{ResourcePath=meta.Path,MetadataJson=json,Bitmap=decoded,Shared=true});
                        break;
                    }
                    catch(Exception ex)
                    {
                        RuntimeObjectLog.WriteOnce("UNITY-ATLAS-DECODE-ERROR",image.Path,"FutileAtlas","UnityResources",ex.GetType().Name+": "+ex.Message);
                    }
                }
            }
            // The container rows are static for this installation: after this full pass, names not
            // present in any row never need the player-data scan again this session.
            cacheFullyEnumerated=true;
            MarkMissingNames(wantedSet);
            int resourceManagerCount=atlases.Count;
            // Secondary source-equivalent path: Resources.Load ultimately reads serialized
            // resources.assets. If the ResourceManager PPtr lookup is unavailable/ambiguous on
            // a particular Unity build, scan that serialized file directly by TextAsset payload
            // and Texture2D m_Name. This is still the installed Rain World atlas, not a substitute.
            TryScanSerializedAtlasFiles(manager,dataDir,wantedSet,atlases);
            detail=$"packed Futile atlas scan loaded {atlases.Count} matching atlas(es): ResourceManager={resourceManagerCount}, directSerialized={atlases.Count-resourceManagerCount}";
            // Serialized results join the session cache the same way (caller-visible Atlas copies are
            // shared, so the capture loop never disposes the cached bitmap).
            foreach(var a in atlases.Skip(resourceManagerCount))
            {
                if(string.IsNullOrEmpty(a.MetadataJson))continue;
                RegisterCacheNames(a.ResourcePath,a.MetadataJson);
                CacheBitmap(a.ResourcePath,a.Bitmap);
            }
            return atlases.Count>0;
        }
        catch(Exception ex)
        {
            detail=ex.GetType().Name+": "+ex.Message;
            return false;
        }
        finally
        {
            // The caches only hold Json strings and decoded bitmaps, so dropping the manager just
            // frees the temporary parsed AssetsTools structures.
            try{manager.UnloadAll();}catch{}
        }
    }

    private static void RegisterCacheNames(string path,string json)
    {
        if(string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(json))return;
        if(!cacheByPath.TryGetValue(path,out var ca))
        {
            ca=new CachedAtlas{Path=path,Json=json};cacheByPath[path]=ca;
        }
        if(!string.IsNullOrEmpty(ca.Json))return;
        ca.Json=json;
        try
        {
            using var doc=JsonDocument.Parse(json);
            if(!doc.RootElement.TryGetProperty("frames",out JsonElement frames)||frames.ValueKind!=JsonValueKind.Object)return;
            foreach(var prop in frames.EnumerateObject())
            {
                string n=NormalizeResourcePath(prop.Name);
                if(!string.IsNullOrEmpty(n)&&!cacheNameToPath.ContainsKey(n))cacheNameToPath[n]=path;
            }
        }
        catch{}
    }

    private static void CacheBitmap(string path,Bitmap bmp)
    {
        if(string.IsNullOrWhiteSpace(path)||bmp==null)return;
        if(!cacheByPath.TryGetValue(path,out var ca))
        {
            ca=new CachedAtlas{Path=path};cacheByPath[path]=ca;
        }
        try{ca.Bitmap?.Dispose();}catch{}
        ca.Bitmap=bmp;
    }

    private static void MarkMissingNames(HashSet<string> wantedSet)
    {
        if(wantedSet==null)return;
        foreach(string n in wantedSet)
            if(!cacheNameToPath.ContainsKey(n))cacheNameMissing.Add(n);
    }

    internal static bool TryLoadTexture2DByName(string rainWorldRoot,string textureName,out Bitmap bitmap,out string detail)
    {
        bitmap=null;detail="";
        if(string.IsNullOrWhiteSpace(textureName)){detail="empty texture name";return false;}
        string dataDir=Path.Combine(rainWorldRoot??"","RainWorld_Data");
        string resources=Path.Combine(dataDir,"resources.assets");
        string tpk=FindClassDataTpk();
        if(string.IsNullOrEmpty(tpk)){detail="classdata.tpk missing";return false;}

        // RainWorld.cs loads the projector strip with Resources.Load("Atlases/glyphs"). The normal
        // serialized source is resources.assets. Some Unity player layouts move Resources payloads
        // through sharedassets*.assets, so scan those only as a source-equivalent fallback; never
        // substitute a generated/placeholder glyph texture.
        var candidates=new List<string>();
        if(File.Exists(resources))candidates.Add(resources);
        try
        {
            foreach(string file in Directory.EnumerateFiles(dataDir,"sharedassets*.assets",SearchOption.TopDirectoryOnly).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
                if(!candidates.Contains(file,StringComparer.OrdinalIgnoreCase))candidates.Add(file);
        }
        catch{}
        if(candidates.Count==0){detail="no Unity serialized asset files found under "+dataDir;return false;}

        var misses=new List<string>();
        foreach(string filePath in candidates)
        {
            var manager=new AssetsManager();
            try
            {
                manager.LoadClassPackage(tpk);
                var inst=manager.LoadAssetsFile(filePath,true);
                manager.LoadClassDatabaseFromPackage(inst.file.Metadata.UnityVersion);
                foreach(var info in inst.file.GetAssetsOfType(AssetClassID.Texture2D))
                {
                    var bf=manager.GetBaseField(inst,info);
                    string name="";try{name=bf["m_Name"].AsString??"";}catch{}
                    if(!name.Equals(textureName,StringComparison.OrdinalIgnoreCase))continue;
                    TextureFile tf=TextureFile.ReadTextureFile(bf);
                    byte[] encoded=tf.FillPictureData(inst);
                    if(encoded==null||encoded.Length==0){misses.Add(Path.GetFileName(filePath)+": empty payload");continue;}
                    using var ms=new MemoryStream();
                    if(!tf.DecodeTextureImage(encoded,ms,ImageExportType.Png)){misses.Add(Path.GetFileName(filePath)+": decode failed");continue;}
                    ms.Position=0;using var tmp=new Bitmap(ms);bitmap=new Bitmap(tmp);
                    detail=$"decoded {Path.GetFileName(filePath)} Texture2D {name} {bitmap.Width}x{bitmap.Height}";
                    RuntimeObjectLog.WriteOnce("UNITY-RESOURCE-TEXTURE",textureName,Path.GetFileName(filePath),"Resources.Load",detail);
                    return true;
                }
                misses.Add(Path.GetFileName(filePath)+": not found");
            }
            catch(Exception ex)
            {
                misses.Add(Path.GetFileName(filePath)+": "+ex.GetType().Name+" "+ex.Message);
            }
            finally{try{manager.UnloadAll();}catch{}}
        }
        detail="Texture2D not found: "+textureName+"; "+string.Join(" | ",misses);
        return false;
    }



    private static void TryScanSerializedAtlasFiles(AssetsManager manager,string dataDir,HashSet<string> wantedSet,List<Atlas> atlases)
    {
        if(manager==null||string.IsNullOrWhiteSpace(dataDir)||wantedSet==null||wantedSet.Count==0)return;
        var candidates=new List<string>();
        string resources=Path.Combine(dataDir,"resources.assets");
        if(File.Exists(resources))candidates.Add(resources);
        try
        {
            foreach(string f in Directory.EnumerateFiles(dataDir,"sharedassets*.assets",SearchOption.TopDirectoryOnly))
                if(!candidates.Contains(f,StringComparer.OrdinalIgnoreCase))candidates.Add(f);
        }
        catch{}

        var already=new HashSet<string>(atlases.Select(a=>a.ResourcePath??""),StringComparer.OrdinalIgnoreCase);
        foreach(string filePath in candidates)
        {
            try
            {
                var inst=manager.LoadAssetsFile(filePath,true);
                manager.LoadClassDatabaseFromPackage(inst.file.Metadata.UnityVersion);
                var metas=new List<(string name,string json)>();
                foreach(var info in inst.file.GetAssetsOfType(AssetClassID.TextAsset))
                {
                    try
                    {
                        var bf=manager.GetBaseField(inst,info);
                        string json=ReadTextAssetPayload(bf);
                        if(!LooksLikeAtlasJson(json)||!wantedSet.Any(n=>json.IndexOf(n,StringComparison.OrdinalIgnoreCase)>=0))continue;
                        string name="";try{name=bf["m_Name"].AsString??"";}catch{}
                        if(string.IsNullOrWhiteSpace(name))continue;
                        metas.Add((name,json));
                    }
                    catch{}
                }
                if(metas.Count==0)continue;

                var textures=new Dictionary<string,AssetTypeValueField>(StringComparer.OrdinalIgnoreCase);
                foreach(var info in inst.file.GetAssetsOfType(AssetClassID.Texture2D))
                {
                    try
                    {
                        var bf=manager.GetBaseField(inst,info);
                        string name=bf["m_Name"].AsString??"";
                        if(!string.IsNullOrWhiteSpace(name)&&metas.Any(m=>m.name.Equals(name,StringComparison.OrdinalIgnoreCase)))textures[name]=bf;
                    }
                    catch{}
                }

                foreach(var meta in metas)
                {
                    string key=Path.GetFileName(filePath)+":"+meta.name;
                    if(already.Contains(key)||!textures.TryGetValue(meta.name,out var texBase))continue;
                    try
                    {
                        TextureFile tf=TextureFile.ReadTextureFile(texBase);
                        byte[] encoded=tf.FillPictureData(inst);
                        if(encoded==null||encoded.Length==0)continue;
                        using var ms=new MemoryStream();
                        if(!tf.DecodeTextureImage(encoded,ms,ImageExportType.Png))continue;
                        ms.Position=0;using var tmp=new Bitmap(ms);
                        atlases.Add(new Atlas{ResourcePath=key,MetadataJson=meta.json,Bitmap=new Bitmap(tmp)});
                        already.Add(key);
                        RuntimeObjectLog.WriteOnce("UNITY-ATLAS-DIRECT",meta.name,Path.GetFileName(filePath),"FutileAtlas","direct serialized Resources fallback decoded installed Rain World TextAsset + Texture2D");
                    }
                    catch(Exception ex)
                    {
                        RuntimeObjectLog.WriteOnce("UNITY-ATLAS-DIRECT-ERROR",meta.name,Path.GetFileName(filePath),"FutileAtlas",ex.GetType().Name+": "+ex.Message);
                    }
                }
            }
            catch(Exception ex)
            {
                RuntimeObjectLog.WriteOnce("UNITY-ATLAS-FILE-ERROR",Path.GetFileName(filePath),"FutileAtlas","UnityResources",ex.GetType().Name+": "+ex.Message);
            }
        }
    }


    // TextAsset.m_Script is not safe to assume to be an AssetValueType.String.
    // In real Unity serialized files it can be stored as a byte/typeless payload; reading it
    // through AsString can return replacement characters or an empty value. Rain World's
    // FAtlas ultimately needs the raw UTF-8 JSON bytes, so prefer a valid string when one is
    // actually present and otherwise decode the serialized field payload itself.
    private static string ReadTextAssetPayload(AssetTypeValueField baseField)
    {
        if(baseField==null)return "";
        AssetTypeValueField script;
        try{script=baseField["m_Script"];}catch{return "";}
        if(script==null||script.IsDummy)return "";

        try
        {
            string direct=script.AsString;
            if(LooksLikeAtlasJson(direct))return direct;
        }
        catch{}

        try
        {
            // Serialize the WHOLE TextAsset base field, not the child m_Script field.
            // AssetsTools.NET explicitly guarantees WriteToByteArray() for base fields; scanning
            // those serialized bytes also survives a mismatched m_Script value type because the
            // original UTF-8 TexturePacker JSON is still present verbatim inside the asset bytes.
            byte[] serialized=baseField.WriteToByteArray();
            if(serialized!=null&&serialized.Length>0)
            {
                string decoded=Encoding.UTF8.GetString(serialized);
                string json=ExtractJsonObject(decoded);
                if(LooksLikeAtlasJson(json))return json;
            }
        }
        catch(Exception ex)
        {
            string assetName="<TextAsset>";try{assetName=baseField["m_Name"].AsString??assetName;}catch{}
            RuntimeObjectLog.WriteOnce("UNITY-ATLAS-TEXT-ERROR",assetName,"FutileAtlas","UnityResources",ex.GetType().Name+": "+ex.Message);
        }
        return "";
    }

    private static bool LooksLikeAtlasJson(string s)
        => !string.IsNullOrWhiteSpace(s) && s.IndexOf("\"frames\"",StringComparison.OrdinalIgnoreCase)>=0 && s.IndexOf('{')>=0;

    private static string ExtractJsonObject(string s)
    {
        if(string.IsNullOrEmpty(s))return "";
        int frames=s.IndexOf("\"frames\"",StringComparison.OrdinalIgnoreCase);
        if(frames<0)return "";
        int start=s.LastIndexOf('{',frames);
        if(start<0)start=s.IndexOf('{');
        int end=s.LastIndexOf('}');
        if(start<0||end<=start)return "";
        return s.Substring(start,end-start+1);
    }

    private static bool SameAtlasResource(string metadataBase,string candidate)
    {
        if(string.IsNullOrEmpty(metadataBase)||string.IsNullOrEmpty(candidate))return false;
        string candidateBase=ResourceBase(candidate,".png");
        // Handles both source-style paths (.../rainworld.txt + .../rainworld.png)
        // and containers that expose both typed resources at one extensionless path.
        return metadataBase.Equals(candidateBase,StringComparison.OrdinalIgnoreCase);
    }

    private static string ResourceBase(string p,string knownExtension)
    {
        p=NormalizeResourcePath(p);
        if(p.EndsWith(knownExtension,StringComparison.OrdinalIgnoreCase))return p.Substring(0,p.Length-knownExtension.Length);
        return p;
    }

    private static string FindClassDataTpk()
    {
        string[] p={
            Path.Combine(AppContext.BaseDirectory,"Assets","runtime","classdata.tpk"),
            Path.Combine(AppContext.BaseDirectory,"classdata.tpk"),
            Path.Combine(AppContext.BaseDirectory,"runtime","classdata.tpk")};
        return p.FirstOrDefault(File.Exists)??"";
    }

    private static string NormalizeResourcePath(string p)=>(p??"").Replace('\\','/').Trim().ToLowerInvariant();
}
