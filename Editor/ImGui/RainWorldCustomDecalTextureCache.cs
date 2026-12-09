using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Direct loader for Rain World's CustomDecal images. CustomDecal.LoadFile() resolves
// Decals/<imageName>.png and loads the whole PNG as its own Futile atlas. These are NOT
// TexturePacker elements, so they deliberately use a separate cache from RainWorldFutileAtlasCache.
internal sealed class RainWorldCustomDecalTextureCache : IDisposable
{
    internal sealed class Entry : IDisposable
    {
        public string Name="";
        public string Path="";
        public int Width,Height;
        public Texture Texture;
        public TextureView View;
        public void Dispose(){try{View?.Dispose();}catch{}try{Texture?.Dispose();}catch{}}
    }

    private readonly GraphicsDevice gd;
    private readonly ResourceFactory f;
    private readonly Dictionary<string,Entry> entries=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> misses=new(StringComparer.OrdinalIgnoreCase);
    private string rainWorldRoot="";

    public RainWorldCustomDecalTextureCache(GraphicsDevice gd){this.gd=gd;f=gd.ResourceFactory;}

    public void SetRoot(string root)
    {
        root??="";
        if(string.Equals(rainWorldRoot,root,StringComparison.OrdinalIgnoreCase))return;
        Clear();rainWorldRoot=root;
    }

    public void PrepareMany(IEnumerable<string> names)
    {
        if(names==null)return;
        foreach(string n in names.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            TryPrepare(n,out _);
    }

    public bool TryGetLoaded(string name,out Entry e)=>entries.TryGetValue(Norm(name),out e);

    public bool TryPrepare(string name,out Entry e)
    {
        name=Norm(name);
        if(entries.TryGetValue(name,out e))return true;
        if(string.IsNullOrWhiteSpace(name)||misses.Contains(name)){e=null;return false;}
        string path=FindPng(name);
        if(path==null)
        {
            misses.Add(name);e=null;
            RuntimeObjectLog.WriteOnce("DECAL-MISSING",name,"CustomDecal.LoadFile","Decals/<imageName>.png","PNG not found in RainWorld_Data/StreamingAssets/decals or bundled Editor/Assets/decals");
            return false;
        }
        try
        {
            using var src=new Bitmap(path);
            using var bmp=src.PixelFormat==System.Drawing.Imaging.PixelFormat.Format32bppArgb?new Bitmap(src):Convert32(src);
            Texture tex=f.CreateTexture(TextureDescription.Texture2D((uint)bmp.Width,(uint)bmp.Height,1,1,Veldrid.PixelFormat.B8_G8_R8_A8_UNorm,TextureUsage.Sampled));
            Upload(tex,bmp);
            TextureView view=f.CreateTextureView(tex);
            e=new Entry{Name=name,Path=path,Width=bmp.Width,Height=bmp.Height,Texture=tex,View=view};
            entries[name]=e;
            RuntimeObjectLog.WriteOnceInterpolated("DECAL-TEXTURE-LOADED",name,"CustomDecal.LoadFile",System.IO.Path.GetFileName(path),$"{bmp.Width}x{bmp.Height} exact PNG loaded as standalone Futile atlas texture");
            return true;
        }
        catch(Exception ex)
        {
            misses.Add(name);e=null;
            RuntimeObjectLog.WriteOnce("DECAL-TEXTURE-ERROR",name,"CustomDecal.LoadFile",System.IO.Path.GetFileName(path),ex.GetType().Name+": "+ex.Message);
            return false;
        }
    }

    public bool TryGetImageSize(string name,out int w,out int h)
    {
        if(TryPrepare(name,out var e)){w=e.Width;h=e.Height;return true;}
        w=h=0;return false;
    }

    private string FindPng(string name)
    {
        var dirs=new List<string>();
        if(!string.IsNullOrWhiteSpace(rainWorldRoot))
        {
            dirs.Add(System.IO.Path.Combine(rainWorldRoot,"RainWorld_Data","StreamingAssets","decals"));
            dirs.Add(System.IO.Path.Combine(rainWorldRoot,"RainWorld_Data","StreamingAssets","Decals"));
            dirs.Add(System.IO.Path.Combine(rainWorldRoot,"Decals")); // old/mod layouts
        }
        string baseDir=AppContext.BaseDirectory;
        dirs.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir,"..","Assets","decals")));
        dirs.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir,"Assets","decals")));
        dirs.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir,"..","..","Editor","Assets","decals")));
        foreach(string d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if(!Directory.Exists(d))continue;
                string direct=System.IO.Path.Combine(d,name+".png");if(File.Exists(direct))return direct;
                // AssetManager on Windows is effectively case-insensitive, but keep mod/custom files working
                // even when the editor is run from a case-sensitive filesystem.
                string match=Directory.EnumerateFiles(d,"*.png",SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(p=>System.IO.Path.GetFileNameWithoutExtension(p).Equals(name,StringComparison.OrdinalIgnoreCase));
                if(match!=null)return match;
            }
            catch{}
        }
        return null;
    }

    private static string Norm(string n)=>System.IO.Path.GetFileNameWithoutExtension((n??"").Trim()).ToLowerInvariant();
    private static Bitmap Convert32(Bitmap src){var b=new Bitmap(src.Width,src.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);using var g=Graphics.FromImage(b);g.DrawImageUnscaled(src,0,0);return b;}
    private void Upload(Texture tex,Bitmap bmp)
    {
        var rect=new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height);
        var d=bmp.LockBits(rect,ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes=bmp.Width*4;byte[] row=new byte[rowBytes];byte[] all=new byte[rowBytes*bmp.Height];
            for(int y=0;y<bmp.Height;y++)
            {
                IntPtr p=d.Scan0+d.Stride*y;Marshal.Copy(p,row,0,rowBytes);
                Buffer.BlockCopy(row,0,all,(bmp.Height-1-y)*rowBytes,rowBytes); // Unity/Futile logical y=0 bottom
            }
            gd.UpdateTexture(tex,all,0,0,0,(uint)bmp.Width,(uint)bmp.Height,1,0,0);
        }
        finally{bmp.UnlockBits(d);}
    }

    public void ClearResident()=>Clear();
    private void Clear(){foreach(var e in entries.Values)e.Dispose();entries.Clear();misses.Clear();}
    public void Dispose()=>Clear();
}
