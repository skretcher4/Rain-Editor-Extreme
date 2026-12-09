using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static class RuntimePerformanceLog
{
    private static readonly object Gate=new();
    private static long windowStart=Stopwatch.GetTimestamp();
    private static int frames;
    private static double imguiUpdateMs,atmosphereMs,creatureMs,runtimeMs,uiMs,presentMs,sleepMs;
    private static double prepMs,settingsMs,waterMs,submitMs;
    private static string PathName=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Logs","runtime_performance.log");

    internal static double ElapsedMs(long stamp)=>(Stopwatch.GetTimestamp()-stamp)*1000.0/Stopwatch.Frequency;

    internal static void StartSession(int fpsLimit,bool vsync)
    {
        try
        {
            string dir=Path.GetDirectoryName(PathName)!;Directory.CreateDirectory(dir);
            if(File.Exists(PathName)&&new FileInfo(PathName).Length>0)File.Copy(PathName,Path.Combine(dir,"runtime_performance.previous.log"),true);
            File.WriteAllText(PathName,$"Rain Editor Xtreme runtime performance log\r\nStarted {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}\r\nConfigured FPS limit: {fpsLimit} (0 = Unlimited)\r\nVSync: {(vsync?"ON":"OFF")}\r\n");
        }
        catch{}
    }

    internal static void RecordFrame(double a,double b,double c,double d,double e,double f,double g,
        RainWorldRuntimeRenderer rr,RuntimeAtmosphereLayer atmosphere,MainForm core,int fpsLimit)
    {
        lock(Gate)
        {
            frames++;imguiUpdateMs+=a;atmosphereMs+=b;creatureMs+=c;runtimeMs+=d;uiMs+=e;presentMs+=f;sleepMs+=g;
            if(rr!=null){prepMs+=rr.LastPrepareAssetsMs;settingsMs+=rr.LastSettingsReadMs;waterMs+=rr.LastWaterRecordMs;submitMs+=rr.LastSubmitMs;}
            double seconds=(Stopwatch.GetTimestamp()-windowStart)/(double)Stopwatch.Frequency;
            if(seconds<1.0)return;
            double div=Math.Max(1,frames),fps=frames/Math.Max(.001,seconds);
            int cams=Math.Max(1,core?.Document?.Cameras?.Count??0);int objs=IntegratedDevToolsRuntime.State?.Objects?.Count??0;
            long heap=GC.GetTotalMemory(false)/(1024*1024);
            double ai=imguiUpdateMs/div,aa=atmosphereMs/div,ac=creatureMs/div,ar=runtimeMs/div,au=uiMs/div,ap=presentMs/div,asl=sleepMs/div;double frameMs=1000.0/Math.Max(.001,fps),other=Math.Max(0,frameMs-(ai+aa+ac+ar+au+ap+asl));
            string line=string.Format(CultureInfo.InvariantCulture,
                "[{0:HH:mm:ss.fff}] fps={1:0.0} frameMs={2:0.00} cap={3} active={4} water={5}/{6} cams={7} camsRendered={25} camsSkipped={26} objects={8} heapMB={9} avg_ms imgui={10:0.00} atmosphere={11:0.00} creatures={12:0.00} runtime={13:0.00} ui={14:0.00} present={15:0.00} sleep={16:0.00} other={17:0.00} runtime_detail prepareAssets={18:0.00} settings={19:0.00} waterRecord={20:0.00} submit={21:0.00} flood={22:0.00} floodSpeed={23:0.0000} floodRainHit={24}\r\n",
                DateTime.Now,fps,frameMs,fpsLimit,core?.PreviewMode==true,atmosphere?.WaterRuntimeActive==true,atmosphere?.WaterPhysics==true,cams,objs,heap,
                ai,aa,ac,ar,au,ap,asl,other,prepMs/div,settingsMs/div,waterMs/div,submitMs/div,atmosphere?.GlobalFlood??0f,atmosphere?.GlobalFloodSpeed??0f,atmosphere?.FloodRainHit==true,rr?.LastRenderedCameraCount??0,rr?.LastSkippedCameraCount??0);
            try{Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);File.AppendAllText(PathName,line);}catch{}
            frames=0;imguiUpdateMs=atmosphereMs=creatureMs=runtimeMs=uiMs=presentMs=sleepMs=prepMs=settingsMs=waterMs=submitMs=0;windowStart=Stopwatch.GetTimestamp();
        }
    }
}
