using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// CPU-side D3DCompile cache used by Preview Runtime. Shader source/entry/profile fully define the
// bytecode, so caching here changes no render logic; it only removes repeated compiler work on
// every editor launch. The persistent cache is deliberately outside the project/package so it can
// be reused across REX sessions and is automatically invalidated by the SHA-256 source key.
internal static class RexD3DShaderCache
{
    private static readonly ConcurrentDictionary<string,Lazy<byte[]>> Memory=new(StringComparer.Ordinal);
    private static readonly string CacheDir=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "REX","Cache","ShaderCache","d3d11-v1");

    internal static byte[] GetOrCompile(string scope,string source,string entry,string profile,Func<byte[]> compile)
    {
        if(compile==null)throw new ArgumentNullException(nameof(compile));
        string key=BuildKey(scope,source,entry,profile);
        return Memory.GetOrAdd(key,_=>new Lazy<byte[]>(()=>LoadOrCompile(key,compile),LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private static string BuildKey(string scope,string source,string entry,string profile)
    {
        string identity=(scope??string.Empty)+"\0"+(entry??string.Empty)+"\0"+(profile??string.Empty)+"\0"+(source??string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
    }

    private static bool LooksLikeDxbc(byte[] b)
        => b!=null&&b.Length>32&&b[0]==(byte)'D'&&b[1]==(byte)'X'&&b[2]==(byte)'B'&&b[3]==(byte)'C';

    private static byte[] LoadOrCompile(string key,Func<byte[]> compile)
    {
        string path=Path.Combine(CacheDir,key+".dxbc");
        try
        {
            if(File.Exists(path))
            {
                byte[] cached=File.ReadAllBytes(path);
                if(LooksLikeDxbc(cached))return cached;
                try{File.Delete(path);}catch{}
            }
        }
        catch{}

        byte[] compiled=compile();
        if(!LooksLikeDxbc(compiled))return compiled;
        try
        {
            Directory.CreateDirectory(CacheDir);
            string tmp=path+"."+Environment.ProcessId.ToString()+"."+Thread.CurrentThread.ManagedThreadId.ToString()+".tmp";
            File.WriteAllBytes(tmp,compiled);
            File.Move(tmp,path,true);
        }
        catch{}
        return compiled;
    }
}
