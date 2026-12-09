using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Loads the same TexturePacker/Futile atlas data Rain World uses.  This deliberately reads
// the user's Rain World install at runtime instead of shipping hand-redrawn replacements.
internal sealed class RainWorldFutileAtlasCache : IDisposable
{
    internal sealed class Element
    {
        public string Name = "";
        public Texture Texture;
        public TextureView View;
        // Shader-driven direct Resources atlases (notably maze/corruption) keep an exact full-texture
        // view here. Ordinary TexturePacker elements remain trimmed in View and leave ShaderView null.
        public TextureView ShaderView;
        public float U0,V0,U1,V1;
        public float SourceW,SourceH;
        public float RectX,RectY,RectW,RectH;
    }

    private sealed class AtlasGpu : IDisposable
    {
        public Texture Texture;
        public TextureView View;
        public readonly Dictionary<string,Element> Elements=new(StringComparer.OrdinalIgnoreCase);
        public void Dispose(){try{View?.Dispose();}catch{}try{Texture?.Dispose();}catch{}}
    }

    private readonly GraphicsDevice gd;
    private readonly ResourceFactory f;
    private readonly Dictionary<string,Element> byName=new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AtlasGpu> atlases=new();
    private readonly HashSet<string> misses=new(StringComparer.OrdinalIgnoreCase);
    private string root="";
    private string streaming="";
    // Bumped on every Clear()/SetRoot() so consumers can detect that all resident elements
    // (and their GPU bindings) were dropped and must be prepared again.
    private int residentGeneration;
    public int ResidentGeneration => residentGeneration;

    public RainWorldFutileAtlasCache(GraphicsDevice gd){this.gd=gd;f=gd.ResourceFactory;}

    public void SetRoot(string rainWorldRoot)
    {
        rainWorldRoot??="";
        if(string.Equals(root,rainWorldRoot,StringComparison.OrdinalIgnoreCase))return;
        Clear();root=rainWorldRoot;
        streaming=string.IsNullOrWhiteSpace(root)?"":Path.Combine(root,"RainWorld_Data","StreamingAssets");
    }


    // Batch-preload atlas elements requested by the current room. This opens a TexturePacker PNG
    // only once even when PlateTree asks for RootBall0..5 together. 0.3.78 still decoded the full
    // atlas once PER ELEMENT before cropping, causing large transient GDI allocations.
    public void PrepareMany(IEnumerable<string> names)
    {
        if(names==null)return;
        var remaining=new HashSet<string>(names.Where(n=>!string.IsNullOrWhiteSpace(n)&&!byName.ContainsKey(n)&&!misses.Contains(n)),StringComparer.OrdinalIgnoreCase);
        if(remaining.Count==0)return;
        // RainWorld.LoadResources() does NOT load these through TexturePacker metadata. It calls
        // Resources.Load("Atlases/<name>") and Futile.LoadAtlasFromTexture(), so resolve the exact
        // serialized Texture2D before attempting ordinary atlas JSON lookup. This is required by
        // CoralCircuit (maze) and DaddyCorruption/CorruptionDarkness (corruption).
        TryLoadDirectUnityTextures(remaining);
        // OverseerImage.HoloImage.LoadFile() is NOT a Futile TexturePacker lookup. It resolves
        // StreamingAssets/Projections/<name>.png and calls LoadAtlasFromTexture(name). Keep this
        // ahead of ordinary atlas discovery so ADS_PROJ / MOONAI_PROJ use the exact projection
        // sheet rather than an unrelated same-named atlas element if a mod happens to define one.
        TryLoadProjectionMany(remaining);
        if(!string.IsNullOrWhiteSpace(streaming)&&Directory.Exists(streaming))
        {
            try
            {
                // Perf 2026-10-24: this used to re-enumerate all of StreamingAssets recursively AND
                // re-ReadAllText every candidate *.txt for EVERY room (measured 130+ ms per room in
                // the World Rendered capture). The file list and a name->file frame index are now
                // built once per streaming root; a call only opens the specific metadata files that
                // actually contain one of its requested names. Resolution results are unchanged.
                IndexLooseMetadata(MetadataFilesFor(streaming),remaining);
            }
            catch(Exception ex){RuntimeObjectLog.WriteOnce("ATLAS-BATCH-ERROR","*","FutileAtlas","PrepareMany",ex.GetType().Name+": "+ex.Message);}
        }
        // Vanilla FAtlas does NOT require these atlases to be loose StreamingAssets files.
        // When the disk path is absent Rain World calls Resources.Load, so mirror that here.
        // This is what unlocks every non-Pixel FairyParticle SpriteType and the shared
        // SkyDandelion frame used by FairyParticles + DandelionPatch/SkyDandelions.
        TryLoadPackedUnityMany(remaining);
        // Ghost.LoadElement() and a few other Rain World systems create a Futile atlas directly
        // from Illustrations/<name>.png when no atlas with that name exists. Mirror that fallback
        // here, including RVE-bundled user-supplied Illustration assets copied to the output dir.
        TryLoadIllustrationMany(remaining);
        foreach(string n in remaining.ToArray())
        {
            misses.Add(n);
            RuntimeObjectLog.WriteOnce("ATLAS-MISSING",n,"FutileAtlas","PrepareMany","element missing from loose Futile atlases AND Rain World packed Unity Resources");
        }
    }

    private void TryLoadProjectionMany(HashSet<string> remaining)
    {
        if(remaining==null||remaining.Count==0)return;
        // HoloImage only calls LoadFile for these projection atlases. Restrict this special
        // path to *_PROJ names so an ordinary Futile element can never be shadowed accidentally.
        foreach(string name in remaining.Where(n=>n!=null&&n.IndexOf("_PROJ",StringComparison.OrdinalIgnoreCase)>=0).ToArray())
        {
            try
            {
                var candidates=new List<string>();
                void Add(string x){if(!string.IsNullOrWhiteSpace(x)&&!candidates.Contains(x,StringComparer.OrdinalIgnoreCase))candidates.Add(x);}
                string exact=(name??"")+".png",low=(name??"").ToLowerInvariant()+".png";
                if(!string.IsNullOrWhiteSpace(root))
                {
                    // AssetManager.ResolveFilePath first exposes mod overlays, then vanilla
                    // StreamingAssets. Include the common mergedmods layout used by Remix loaders.
                    Add(Path.Combine(root,"mergedmods","projections",low));
                    Add(Path.Combine(root,"mergedmods","Projections",exact));
                    Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","Projections",exact));
                    Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","Projections",low));
                    Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","projections",low));
                    Add(Path.Combine(root,"Projections",exact));
                    Add(Path.Combine(root,"Projections",low));
                }
                Add(Path.Combine(AppContext.BaseDirectory,"Assets","runtime","Projections",exact));
                Add(Path.Combine(AppContext.BaseDirectory,"Assets","runtime","Projections",low));
                string path=candidates.FirstOrDefault(File.Exists);
                // Linux/container audits are case-sensitive while Windows Rain World is not.
                // Probe only the small Projections directories, never recursively scan the install.
                if(string.IsNullOrWhiteSpace(path))
                {
                    foreach(string dir in candidates.Select(Path.GetDirectoryName).Where(d=>!string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if(!Directory.Exists(dir))continue;
                        string hit=null;try{hit=Directory.EnumerateFiles(dir,"*.png",SearchOption.TopDirectoryOnly).FirstOrDefault(x=>Path.GetFileNameWithoutExtension(x).Equals(name,StringComparison.OrdinalIgnoreCase));}catch{}
                        if(!string.IsNullOrWhiteSpace(hit)){path=hit;break;}
                    }
                }
                if(string.IsNullOrWhiteSpace(path))continue;
                using var src=new Bitmap(path);using var bmp=src.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?new Bitmap(src):Convert32(src);
                Texture tex=f.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
                UploadBitmap(tex,bmp);TextureView view=f.CreateTextureView(tex);var gpu=new AtlasGpu{Texture=tex,View=view};atlases.Add(gpu);
                var el=new Element{Name=name,Texture=tex,View=view,U0=0,U1=1,V0=0,V1=1,SourceW=bmp.Width,SourceH=bmp.Height,RectX=0,RectY=0,RectW=bmp.Width,RectH=bmp.Height};
                gpu.Elements[name]=el;byName[name]=el;remaining.Remove(name);misses.Remove(name);
                RuntimeObjectLog.WriteOnceInterpolated("ATLAS-PROJECTION-LOADED",name,"Projections/"+name+".png","OverseerImage.HoloImage.LoadFile",$"LoadAtlasFromTexture mirror: {path}; {bmp.Width}x{bmp.Height}");
            }
            catch(Exception ex){RuntimeObjectLog.WriteOnce("ATLAS-PROJECTION-ERROR",name,"Projections","OverseerImage.HoloImage.LoadFile",ex.GetType().Name+": "+ex.Message);}
        }
    }

    private void TryLoadIllustrationMany(HashSet<string> remaining)
    {
        if(remaining==null||remaining.Count==0)return;
        foreach(string name in remaining.ToArray())
        {
            try
            {
                var candidates=new List<string>();
                void Add(string x){if(!string.IsNullOrWhiteSpace(x)&&!candidates.Contains(x,StringComparer.OrdinalIgnoreCase))candidates.Add(x);}
                string low=(name??"").ToLowerInvariant()+".png",exact=(name??"")+".png";
                if(!string.IsNullOrWhiteSpace(root))
                {
                    Add(Path.Combine(root,"mergedmods","illustrations",low));
                    Add(Path.Combine(root,"Illustrations",exact));
                    Add(Path.Combine(root,"Illustrations",low));
                    Add(Path.Combine(root,"illustrations",low));
                    Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","Illustrations",exact));
                    Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","Illustrations",low));
                    Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","illustrations",low));
                    // Watcher.PearlContent.Image.GetOrLoadFAtlasElement() falls back to
                    // AssetManager.ResolveFilePath("pearlslides/<name>.png") and then
                    // LoadAtlasFromTexture(name). Mirror that source path before reporting a miss.
                    Add(Path.Combine(root,"mergedmods","pearlslides",low));
                    Add(Path.Combine(root,"pearlslides",exact));
                    Add(Path.Combine(root,"pearlslides",low));
                    Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","pearlslides",exact));
                    Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","pearlslides",low));
                }
                Add(Path.Combine(AppContext.BaseDirectory,"Assets","runtime","Illustrations",exact));
                Add(Path.Combine(AppContext.BaseDirectory,"Assets","runtime","Illustrations",low));
                string path=candidates.FirstOrDefault(File.Exists);if(string.IsNullOrWhiteSpace(path))continue;
                using var src=new Bitmap(path);using var bmp=src.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?new Bitmap(src):Convert32(src);
                Texture tex=f.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
                UploadBitmap(tex,bmp);TextureView view=f.CreateTextureView(tex);var gpu=new AtlasGpu{Texture=tex,View=view};atlases.Add(gpu);
                var el=new Element{Name=name,Texture=tex,View=view,U0=0,U1=1,V0=0,V1=1,SourceW=bmp.Width,SourceH=bmp.Height,RectX=0,RectY=0,RectW=bmp.Width,RectH=bmp.Height};
                gpu.Elements[name]=el;byName[name]=el;remaining.Remove(name);misses.Remove(name);
                RuntimeObjectLog.WriteOnceInterpolated("ATLAS-ILLUSTRATION-LOADED",name,"Illustrations","FutileAtlas",$"LoadAtlasFromTexture mirror: {path}; {bmp.Width}x{bmp.Height}");
            }
            catch(Exception ex){RuntimeObjectLog.WriteOnce("ATLAS-ILLUSTRATION-ERROR",name,"Illustrations","FutileAtlas",ex.GetType().Name+": "+ex.Message);}
        }
    }

    private void TryLoadAtlasMany(string txt,string[] wanted,HashSet<string> remaining)
    {
        string png=Path.ChangeExtension(txt,".png");if(!File.Exists(png))return;
        using JsonDocument doc=JsonDocument.Parse(File.ReadAllText(txt));
        if(!doc.RootElement.TryGetProperty("frames",out JsonElement frames)||frames.ValueKind!=JsonValueKind.Object)return;
        var found=new List<(string name,JsonElement frame)>();
        foreach(var prop in frames.EnumerateObject())
        {
            string n=NormalizeName(prop.Name);
            if(wanted.Any(w=>n.Equals(w,StringComparison.OrdinalIgnoreCase)))found.Add((n,prop.Value.Clone()));
        }
        if(found.Count==0)return;
        // One decode for all requested elements in this atlas.
        using var atlasBmp=new Bitmap(png);
        foreach(var item in found)
        {
            try
            {
                JsonElement x=item.frame;
                if(!x.TryGetProperty("frame",out JsonElement fr)||!x.TryGetProperty("sourceSize",out JsonElement ss)||!x.TryGetProperty("spriteSourceSize",out JsonElement sr))continue;
                bool rotated=x.TryGetProperty("rotated",out JsonElement rot)&&rot.ValueKind==JsonValueKind.True;
                int fx=(int)MathF.Round(GetNum(fr,"x")),fy=(int)MathF.Round(GetNum(fr,"y"));
                int fw=Math.Max(1,(int)MathF.Round(GetNum(fr,"w"))),fh=Math.Max(1,(int)MathF.Round(GetNum(fr,"h")));
                if(fx<0||fy<0||fx+fw>atlasBmp.Width||fy+fh>atlasBmp.Height){RuntimeObjectLog.WriteOnceInterpolated("ATLAS-FRAME-OOB",item.name,Path.GetFileName(txt),"FutileAtlas",$"frame={fx},{fy},{fw},{fh} atlas={atlasBmp.Width}x{atlasBmp.Height}");continue;}
                using var crop0=atlasBmp.Clone(new System.Drawing.Rectangle(fx,fy,fw,fh),atlasBmp.PixelFormat);
                // TexturePacker stores rotated frames 90 degrees clockwise. Futile consumes the
                // metadata rotation internally; because RVE crops each element to a standalone
                // texture, undo that storage rotation here so every SpriteType can use normal UVs.
                if(rotated)crop0.RotateFlip(RotateFlipType.Rotate270FlipNone);
                using var crop=crop0.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?new Bitmap(crop0):Convert32(crop0);
                var alpha=MeasureAlpha(crop);
                RuntimeObjectLog.WriteOnceInterpolated("ATLAS-ELEMENT-PIXELS",item.name,Path.GetFileName(txt),"FutileAtlas",$"source=loose; crop={crop.Width}x{crop.Height}; nonzeroAlpha={alpha.nonzero}/{alpha.total}; maxAlpha={alpha.max}");
                Texture tex=f.CreateTexture(TextureDescription.Texture2D((uint)crop.Width,(uint)crop.Height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
                UploadBitmap(tex,crop);TextureView view=f.CreateTextureView(tex);var gpu=new AtlasGpu{Texture=tex,View=view};atlases.Add(gpu);
                var el=new Element{Name=item.name,Texture=tex,View=view,U0=0f,U1=1f,V0=0f,V1=1f,SourceW=GetNum(ss,"w"),SourceH=GetNum(ss,"h"),RectX=GetNum(sr,"x"),RectY=GetNum(sr,"y"),RectW=GetNum(sr,"w"),RectH=GetNum(sr,"h")};
                gpu.Elements[item.name]=el;byName[item.name]=el;remaining.Remove(item.name);
                RuntimeObjectLog.WriteOnceInterpolated("ATLAS-ELEMENT-LOADED",item.name,Path.GetFileName(txt),"FutileAtlas",$"batch cropped {fw}x{fh} from one shared {Path.GetFileName(png)} decode; rotated={rotated}");
            }
            catch(Exception ex){RuntimeObjectLog.WriteOnce("ATLAS-ELEMENT-ERROR",item.name,Path.GetFileName(txt),"FutileAtlas",ex.GetType().Name+": "+ex.Message);}
        }
    }

    private void TryLoadPackedUnityMany(HashSet<string> remaining)
    {
        if(remaining==null||remaining.Count==0||string.IsNullOrWhiteSpace(root))return;
        if(!RainWorldUnityResourceAtlasSource.TryLoadAtlasesContaining(root,remaining,out var packed,out string detail))
        {
            RuntimeObjectLog.WriteOnce("UNITY-ATLAS-SCAN-MISS","*","FutileAtlas","UnityResources",detail);
            foreach(var a in packed)try{a.Dispose();}catch{}
            return;
        }
        RuntimeObjectLog.WriteOnce("UNITY-ATLAS-SCAN","*","FutileAtlas","UnityResources",detail);
        try
        {
            foreach(var a in packed)
            {
                if(remaining.Count==0)break;
                TryLoadAtlasBitmapMany(a.ResourcePath,a.MetadataJson,a.Bitmap,remaining.ToArray(),remaining,"Unity Resources");
            }
        }
        finally{foreach(var a in packed)try{a.Dispose();}catch{}}
    }

    private void TryLoadAtlasBitmapMany(string sourceName,string raw,Bitmap atlasBmp,string[] wanted,HashSet<string> remaining,string sourceKind)
    {
        if(atlasBmp==null||wanted==null||wanted.Length==0)return;
        using JsonDocument doc=JsonDocument.Parse(raw);
        if(!doc.RootElement.TryGetProperty("frames",out JsonElement frames)||frames.ValueKind!=JsonValueKind.Object)return;
        var found=new List<(string name,JsonElement frame)>();
        foreach(var prop in frames.EnumerateObject())
        {
            string n=NormalizeName(prop.Name);
            if(wanted.Any(w=>n.Equals(w,StringComparison.OrdinalIgnoreCase)))found.Add((n,prop.Value.Clone()));
        }
        foreach(var item in found)
        {
            try
            {
                JsonElement x=item.frame;
                if(!x.TryGetProperty("frame",out JsonElement fr)||!x.TryGetProperty("sourceSize",out JsonElement ss)||!x.TryGetProperty("spriteSourceSize",out JsonElement sr))continue;
                bool rotated=x.TryGetProperty("rotated",out JsonElement rot)&&rot.ValueKind==JsonValueKind.True;
                int fx=(int)MathF.Round(GetNum(fr,"x")),fy=(int)MathF.Round(GetNum(fr,"y"));
                int fw=Math.Max(1,(int)MathF.Round(GetNum(fr,"w"))),fh=Math.Max(1,(int)MathF.Round(GetNum(fr,"h")));
                if(fx<0||fy<0||fx+fw>atlasBmp.Width||fy+fh>atlasBmp.Height){RuntimeObjectLog.WriteOnceInterpolated("ATLAS-FRAME-OOB",item.name,sourceName,"FutileAtlas",$"frame={fx},{fy},{fw},{fh} atlas={atlasBmp.Width}x{atlasBmp.Height}");continue;}
                using var crop0=atlasBmp.Clone(new System.Drawing.Rectangle(fx,fy,fw,fh),atlasBmp.PixelFormat);
                if(rotated)crop0.RotateFlip(RotateFlipType.Rotate270FlipNone);
                using var crop=crop0.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?new Bitmap(crop0):Convert32(crop0);
                var alpha=MeasureAlpha(crop);
                RuntimeObjectLog.WriteOnceInterpolated("ATLAS-ELEMENT-PIXELS",item.name,sourceName,"FutileAtlas",$"source={sourceKind}; crop={crop.Width}x{crop.Height}; nonzeroAlpha={alpha.nonzero}/{alpha.total}; maxAlpha={alpha.max}");
                Texture tex=f.CreateTexture(TextureDescription.Texture2D((uint)crop.Width,(uint)crop.Height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
                UploadBitmap(tex,crop);TextureView view=f.CreateTextureView(tex);var gpu=new AtlasGpu{Texture=tex,View=view};atlases.Add(gpu);
                var el=new Element{Name=item.name,Texture=tex,View=view,U0=0f,U1=1f,V0=0f,V1=1f,SourceW=GetNum(ss,"w"),SourceH=GetNum(ss,"h"),RectX=GetNum(sr,"x"),RectY=GetNum(sr,"y"),RectW=GetNum(sr,"w"),RectH=GetNum(sr,"h")};
                gpu.Elements[item.name]=el;byName[item.name]=el;remaining.Remove(item.name);misses.Remove(item.name);
                RuntimeObjectLog.WriteOnceInterpolated("ATLAS-ELEMENT-LOADED",item.name,sourceName,"FutileAtlas",$"cropped exact {fw}x{fh} frame from {sourceKind}; rotated={rotated}");
            }
            catch(Exception ex){RuntimeObjectLog.WriteOnce("ATLAS-ELEMENT-ERROR",item.name,sourceName,"FutileAtlas",ex.GetType().Name+": "+ex.Message);}
        }
    }

    // A failed lookup is normally remembered so we don't re-scan the whole install every frame.
    // DLC/mod atlas availability can change at runtime, so icon consumers must be able to retry.
    public void ForgetMisses(IEnumerable<string> names)
    {
        if(names==null)return;
        foreach(string n in names)if(!string.IsNullOrWhiteSpace(n))misses.Remove(n);
    }

    public bool TryGetLoaded(string name,out Element e)
    {
        if(string.IsNullOrWhiteSpace(name)){e=null;return false;}
        return byName.TryGetValue(name,out e);
    }

    public bool TryGet(string name,out Element e)
    {
        if(byName.TryGetValue(name,out e))return true;
        if(misses.Contains(name)){e=null;return false;}
        var directOne=new HashSet<string>(StringComparer.OrdinalIgnoreCase){name};TryLoadDirectUnityTextures(directOne);
        if(byName.TryGetValue(name,out e))return true;
        TryLoadProjectionMany(directOne);
        if(byName.TryGetValue(name,out e))return true;
        if(!string.IsNullOrWhiteSpace(streaming)&&Directory.Exists(streaming))
        {
            try
            {
                // Perf 2026-10-24: same single-build metadata index as PrepareMany. Consult the exact
                // name->file mapping first; only files never indexed before are read from scratch.
                var files=MetadataFilesFor(streaming);
                string idxTxt;
                if(metadataNameToFile.TryGetValue(name,out idxTxt)&&TryLoadAtlas(idxTxt,name)&&byName.TryGetValue(name,out e))return true;
                foreach(string txt in files)
                {
                    if(scannedMetadataFiles.Contains(txt))continue;
                    string raw;
                    try{raw=File.ReadAllText(txt);}catch{continue;}
                    if(!IndexFramesOf(txt,raw))continue;
                    if(metadataNameToFile.TryGetValue(name,out idxTxt)&&
                       string.Equals(idxTxt,txt,StringComparison.OrdinalIgnoreCase)&&
                       TryLoadAtlas(txt,name)&&byName.TryGetValue(name,out e))return true;
                    if(byName.TryGetValue(name,out e))return true;
                }
            }
            catch(Exception ex){RuntimeObjectLog.WriteOnce("ATLAS-ERROR",name,"FutileAtlas","Runtime",ex.GetType().Name+": "+ex.Message);}
        }
        var one=new HashSet<string>(StringComparer.OrdinalIgnoreCase){name};
        TryLoadPackedUnityMany(one);
        if(byName.TryGetValue(name,out e))return true;
        TryLoadIllustrationMany(one);
        if(byName.TryGetValue(name,out e))return true;
        misses.Add(name);e=null;
        RuntimeObjectLog.WriteOnce("ATLAS-MISSING",name,"FutileAtlas","Runtime","element missing from loose Futile atlases AND Rain World packed Unity Resources");
        return false;
    }

    private static IEnumerable<string> EnumerateAtlasMetadata(string sa)
    {
        string[] preferred={
            Path.Combine(sa,"Atlases"),
            Path.Combine(sa,"Assets","Futile","Resources","Atlases"),
            Path.Combine(sa,"Futile","Resources","Atlases")};
        var yielded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string d in preferred)
        {
            if(!Directory.Exists(d))continue;
            IEnumerable<string> files;try{files=Directory.EnumerateFiles(d,"*.txt",SearchOption.AllDirectories);}catch{continue;}
            foreach(string p in files)if(yielded.Add(p))yield return p;
        }
        // Some installations/mods put Futile atlases elsewhere in StreamingAssets. Do NOT
        // scan every room/world .txt: that made selecting an atlas-backed object look like a
        // crash. Only consider paths that are actually atlas/resource candidates.
        IEnumerable<string> rest;try{rest=Directory.EnumerateFiles(sa,"*.txt",SearchOption.AllDirectories);}catch{yield break;}
        foreach(string p in rest)
        {
            string low=p.Replace('\\','/').ToLowerInvariant();
            if(low.Contains("/atlas")||low.Contains("/futile/")||Path.GetFileNameWithoutExtension(p).Contains("atlas",StringComparison.OrdinalIgnoreCase))
                if(yielded.Add(p))yield return p;
        }
    }

    // Perf 2026-10-24: metadata scan/index state. The previous behavior walked the full recursive
    // StreamingAssets listing and re-read every *.txt on every PrepareMany call. The list is
    // materialized once per streaming root and every metadata file registers its exact frame names
    // in metadataNameToFile ONCE, so later rooms resolve atlas names O(1) and only open the files
    // that actually own requested names.
    private string cachedMetadataStreaming="";
    private List<string> cachedMetadataFiles;
    private readonly HashSet<string> scannedMetadataFiles=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string> metadataNameToFile=new(StringComparer.OrdinalIgnoreCase);

    private List<string> MetadataFilesFor(string sa)
    {
        string key=sa??string.Empty;
        if(cachedMetadataFiles==null||!string.Equals(cachedMetadataStreaming,key,StringComparison.OrdinalIgnoreCase))
        {
            var files=new List<string>();
            try{foreach(string p in EnumerateAtlasMetadata(key))files.Add(p);}catch{}
            cachedMetadataFiles=files;cachedMetadataStreaming=key;
            scannedMetadataFiles.Clear();
            var listed=new HashSet<string>(files,StringComparer.OrdinalIgnoreCase);
            foreach(string k in metadataNameToFile.Keys.ToList())
                if(!listed.Contains(metadataNameToFile[k],StringComparer.OrdinalIgnoreCase))metadataNameToFile.Remove(k);
        }
        return cachedMetadataFiles;
    }

    private void IndexLooseMetadata(List<string> files,HashSet<string> remaining)
    {
        if(files==null||remaining==null)return;
        foreach(string txt in files)
        {
            if(remaining.Count==0)break;
            if(!scannedMetadataFiles.Add(txt))continue;
            string raw;try{raw=File.ReadAllText(txt);}catch{continue;}
            if(!IndexFramesOf(txt,raw))continue;
            var candidates=remaining.Where(n=>metadataNameToFile.TryGetValue(n,out string hit)&&
                string.Equals(hit,txt,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(candidates.Length>0)TryLoadAtlasMany(txt,candidates,remaining);
        }
    }

    // Registers every TexturePacker frame of one metadata file in the shared index. Returns false
    // when the file is unreadable or is not Futile atlas metadata (no "frames" object).
    private bool IndexFramesOf(string txt,string raw)
    {
        if(string.IsNullOrEmpty(raw)||raw.IndexOf("\"frames\"",StringComparison.OrdinalIgnoreCase)<0)return false;
        try
        {
            using JsonDocument doc=JsonDocument.Parse(raw);
            if(!doc.RootElement.TryGetProperty("frames",out JsonElement frames)||frames.ValueKind!=JsonValueKind.Object)return false;
            foreach(var prop in frames.EnumerateObject())
            {
                string n=NormalizeName(prop.Name);
                if(!string.IsNullOrEmpty(n))metadataNameToFile[n]=txt;
            }
        }
        catch{return false;}
        return true;
    }

    private bool TryLoadAtlas(string txt,string wanted)
    {
        string png=Path.ChangeExtension(txt,".png");
        if(!File.Exists(png))return false;
        using JsonDocument doc=JsonDocument.Parse(File.ReadAllText(txt));
        if(!doc.RootElement.TryGetProperty("frames",out JsonElement frames)||frames.ValueKind!=JsonValueKind.Object)return false;

        JsonProperty wantedProp=default;
        bool contains=false;
        foreach(var p in frames.EnumerateObject())
        {
            if(NormalizeName(p.Name).Equals(wanted,StringComparison.OrdinalIgnoreCase))
            {
                wantedProp=p;contains=true;break;
            }
        }
        if(!contains)return false;

        JsonElement x=wantedProp.Value;
        if(!x.TryGetProperty("frame",out JsonElement fr)||!x.TryGetProperty("sourceSize",out JsonElement ss)||!x.TryGetProperty("spriteSourceSize",out JsonElement sr))return false;
        bool rotated=x.TryGetProperty("rotated",out JsonElement rot)&&rot.ValueKind==JsonValueKind.True;

        int fx=(int)MathF.Round(GetNum(fr,"x"));
        int fy=(int)MathF.Round(GetNum(fr,"y"));
        int fw=Math.Max(1,(int)MathF.Round(GetNum(fr,"w")));
        int fh=Math.Max(1,(int)MathF.Round(GetNum(fr,"h")));

        // IMPORTANT: upload ONLY the requested Futile frame, not the entire atlas.
        // Rain World's main atlases can be very large; 0.3.76/0.3.77 uploaded the whole
        // atlas to D3D11 just to draw DangleFruit/deerEyeB, which could hard-crash the
        // editor/driver. A cropped frame preserves exact pixels while keeping GPU memory tiny.
        using var atlasBmp=new Bitmap(png);
        if(fx<0||fy<0||fx+fw>atlasBmp.Width||fy+fh>atlasBmp.Height)
        {
            RuntimeObjectLog.WriteOnceInterpolated("ATLAS-FRAME-OOB",wanted,Path.GetFileName(txt),"FutileAtlas",$"frame={fx},{fy},{fw},{fh} atlas={atlasBmp.Width}x{atlasBmp.Height}");
            return false;
        }
        using var crop0=atlasBmp.Clone(new System.Drawing.Rectangle(fx,fy,fw,fh),atlasBmp.PixelFormat);
        if(rotated)crop0.RotateFlip(RotateFlipType.Rotate270FlipNone);
        using var crop=crop0.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb ? new Bitmap(crop0) : Convert32(crop0);

        Texture tex=f.CreateTexture(TextureDescription.Texture2D((uint)crop.Width,(uint)crop.Height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
        UploadBitmap(tex,crop);
        TextureView view=f.CreateTextureView(tex);
        var gpu=new AtlasGpu{Texture=tex,View=view};atlases.Add(gpu);

        string n=NormalizeName(wantedProp.Name);
        var el=new Element
        {
            Name=n,Texture=tex,View=view,
            U0=0f,U1=1f,V0=0f,V1=1f,
            SourceW=GetNum(ss,"w"),SourceH=GetNum(ss,"h"),
            RectX=GetNum(sr,"x"),RectY=GetNum(sr,"y"),RectW=GetNum(sr,"w"),RectH=GetNum(sr,"h")
        };
        gpu.Elements[n]=el;byName[n]=el;
        RuntimeObjectLog.WriteOnceInterpolated("ATLAS-ELEMENT-LOADED",wanted,Path.GetFileName(txt),"FutileAtlas",$"cropped {fw}x{fh} from {Path.GetFileName(png)}; rotated={rotated}; exact frame pixels, no full-atlas GPU upload");
        return true;
    }

    private static readonly HashSet<string> DirectUnityAtlasTextures=new(StringComparer.OrdinalIgnoreCase)
    {"LightMask0","maze","glyphs","corruption","sootmark","sootmark2"};

    private void TryLoadDirectUnityTextures(HashSet<string> remaining)
    {
        if(remaining==null||remaining.Count==0||string.IsNullOrWhiteSpace(root))return;
        foreach(string wanted in remaining.Where(n=>DirectUnityAtlasTextures.Contains(n)).ToArray())
        {
            if(byName.ContainsKey(wanted)){remaining.Remove(wanted);continue;}
            if(!RainWorldUnityResourceAtlasSource.TryLoadTexture2DByName(root,wanted,out Bitmap raw,out string detail)||raw==null)continue;
            using(raw)
            {
                try
                {
                    using var bmp=raw.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?new Bitmap(raw):Convert32(raw);
                    Texture tex=f.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
                    UploadBitmap(tex,bmp);TextureView view=f.CreateTextureView(tex);var gpu=new AtlasGpu{Texture=tex,View=view};atlases.Add(gpu);
                    var el=new Element{Name=wanted,Texture=tex,View=view,ShaderView=view,U0=0f,U1=1f,V0=0f,V1=1f,SourceW=bmp.Width,SourceH=bmp.Height,RectX=0,RectY=0,RectW=bmp.Width,RectH=bmp.Height};
                    gpu.Elements[wanted]=el;byName[wanted]=el;remaining.Remove(wanted);misses.Remove(wanted);
                    RuntimeObjectLog.WriteOnce("ATLAS-DIRECT-RESOURCE",wanted,"Resources/Atlases/"+wanted,"FutileAtlas",detail+"; exact LoadAtlasFromTexture equivalent");
                }
                catch(Exception ex){RuntimeObjectLog.WriteOnce("ATLAS-DIRECT-RESOURCE-ERROR",wanted,"Resources/Atlases/"+wanted,"FutileAtlas",ex.GetType().Name+": "+ex.Message);}
            }
        }
    }

    private static string NormalizeName(string s)
    {
        string n=Path.GetFileName(s.Replace('\\','/'));
        int dot=n.LastIndexOf('.');if(dot>0)n=n.Substring(0,dot);return n;
    }
    private static float GetNum(JsonElement e,string p)=>e.TryGetProperty(p,out JsonElement x)&&x.TryGetSingle(out float v)?v:0f;
    private static Bitmap Convert32(Bitmap src){var b=new Bitmap(src.Width,src.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);using var g=Graphics.FromImage(b);g.DrawImageUnscaled(src,0,0);return b;}
    private static (int nonzero,int total,byte max) MeasureAlpha(Bitmap bmp)
    {
        if(bmp==null||bmp.Width<=0||bmp.Height<=0)return (0,0,0);
        Bitmap work=bmp;bool dispose=false;
        if(work.PixelFormat!=System.Drawing.Imaging.PixelFormat.Format32bppArgb){work=Convert32(bmp);dispose=true;}
        try
        {
            var bd=work.LockBits(new System.Drawing.Rectangle(0,0,work.Width,work.Height),ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int nonzero=0,total=work.Width*work.Height;byte max=0;int stride=Math.Abs(bd.Stride);byte[] row=new byte[stride];
                for(int y=0;y<work.Height;y++)
                {
                    IntPtr ptr=IntPtr.Add(bd.Scan0,y*bd.Stride);
                    Marshal.Copy(ptr,row,0,stride);
                    for(int x=0;x<work.Width;x++){byte a=row[x*4+3];if(a>0)nonzero++;if(a>max)max=a;}
                }
                return (nonzero,total,max);
            }
            finally{work.UnlockBits(bd);}
        }
        finally{if(dispose)work.Dispose();}
    }

    private void UploadBitmap(Texture tex,Bitmap bmp)
    {
        var rect=new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height);var d=bmp.LockBits(rect,ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int stride=Math.Abs(d.Stride);byte[] row=new byte[bmp.Width*4];byte[] all=new byte[bmp.Width*bmp.Height*4];
            for(int y=0;y<bmp.Height;y++){IntPtr p=d.Scan0+d.Stride*y;Marshal.Copy(p,row,0,row.Length);Buffer.BlockCopy(row,0,all,(bmp.Height-1-y)*row.Length,row.Length);} // Unity/Futile UV bottom-up
            gd.UpdateTexture(tex,all,0,0,0,(uint)bmp.Width,(uint)bmp.Height,1,0,0);
        }
        finally{bmp.UnlockBits(d);}
    }
    public void ClearResident()=>Clear();
    private void Clear()
    {
        residentGeneration++;
        foreach(var a in atlases)a.Dispose();
        atlases.Clear();byName.Clear();misses.Clear();
        // Perf 2026-10-24: the metadata list/index are root-derived; drop them together.
        cachedMetadataStreaming="";cachedMetadataFiles=null;
        scannedMetadataFiles.Clear();metadataNameToFile.Clear();
    }
    public void Dispose()=>Clear();
}
