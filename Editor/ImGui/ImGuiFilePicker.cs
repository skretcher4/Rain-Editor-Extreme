using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    private enum RexFilePickerMode { OpenFile, SaveFile, Folder }

    // Exact semantic order of Rained's official assets/filebrowser-icons.png atlas.
    // The atlas itself is fetched unchanged from pkhead/rained during BuildEditorImGui.bat;
    // REX never synthesizes/recreates these icons.
    private enum RexFilePickerIcon
    {
        Back, Forward, Up, Close, Refresh,
        Folder, File, Slugcat, TextCursor, Lua,
        Pin, PinOutline
    }

    private static bool rexFilePickerPendingOpen;
    private static RexFilePickerMode rexFilePickerMode;
    private static string rexFilePickerTitle="File Browser";
    private static string rexFilePickerDirectory=string.Empty;
    private static string rexFilePickerFileName=string.Empty;
    private static string rexFilePickerStatus=string.Empty;
    private static string rexFilePickerOverwriteArmedPath=string.Empty;
    private static string[] rexFilePickerExtensions=Array.Empty<string>();
    private static Action<string> rexFilePickerAccept;

    // Rained-style browser state. Directory enumeration is snapshot-based: large Rain World
    // project/mod folders are only touched when navigation/filter visibility actually changes,
    // rather than once per rendered frame.
    private static string rexFilePickerListingDirectory=string.Empty;
    private static string rexFilePickerListingFilter=string.Empty;
    private static string[] rexFilePickerListedDirectories=Array.Empty<string>();
    private static string[] rexFilePickerListedFiles=Array.Empty<string>();
    private static readonly Dictionary<string,RexFilePickerIcon> rexFilePickerFileIcons=new Dictionary<string,RexFilePickerIcon>(StringComparer.OrdinalIgnoreCase);
    private static string[] rexFilePickerDrives=Array.Empty<string>();
    private static bool rexFilePickerListingDirty=true;
    private static string rexFilePickerSearch=string.Empty;
    private static int rexFilePickerExtensionFilter;
    private static bool rexFilePickerShowHidden;
    private static string rexFilePickerSelectedDirectory=string.Empty;

    // Address-bar editing is kept separate from the live directory. The previous picker replaced
    // the active directory while the user was still typing, which caused needless rescans and
    // made correcting a path unpleasant.
    private static bool rexFilePickerPathEdit;
    private static bool rexFilePickerFocusPathEdit;
    private static bool rexFilePickerFocusSearch;
    private static string rexFilePickerPathEditBuffer=string.Empty;

    // Browser-like navigation, matching the way Rained treats its file browser as a small browser
    // rather than a one-off native dialog.
    private static readonly List<string> rexFilePickerHistory=new List<string>();
    private static int rexFilePickerHistoryIndex=-1;

    private static readonly List<string> rexFilePickerPins=new List<string>();
    private static bool rexFilePickerPinsLoaded;
    private static string rexFilePickerNewFolderName=string.Empty;
    private static bool rexFilePickerRequestNewFolderPopup;
    private static string RexFilePickerPinsPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Settings","file-picker-pins.txt");

    // Right-side location shortcuts. Rain World can exist in more than one Steam library, so the
    // first ambiguous click asks which install should become the browser default. Middle-clicking
    // Mods/Workshop always reopens that chooser. The choice belongs to the file browser only; it
    // does not silently replace the editor/runtime Rain World path.
    private enum RexFilePickerRainWorldLocation { Mods, Workshop }
    private const string RexFilePickerRainWorldSteamAppId="312520";
    private static string rexFilePickerPreferredRainWorldRoot=string.Empty;
    private static bool rexFilePickerPreferredRainWorldRootLoaded;
    private static readonly List<string> rexFilePickerRainWorldChoices=new List<string>();
    private static bool rexFilePickerRainWorldChooserPending;
    private static RexFilePickerRainWorldLocation rexFilePickerRainWorldChooserTarget;
    private static string RexFilePickerRainWorldRootPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Settings","file-picker-rainworld-root.txt");

    private static bool RexFilePickerIsRainWorldRoot(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return false;
        try
        {
            string root=Path.GetFullPath(path);
            return Directory.Exists(Path.Combine(root,"RainWorld_Data","StreamingAssets"));
        }
        catch{return false;}
    }

    private static void RexFilePickerLoadPreferredRainWorldRoot()
    {
        if(rexFilePickerPreferredRainWorldRootLoaded)return;
        rexFilePickerPreferredRainWorldRootLoaded=true;
        try
        {
            if(!File.Exists(RexFilePickerRainWorldRootPath))return;
            string p=(File.ReadAllText(RexFilePickerRainWorldRootPath)??string.Empty).Trim();
            if(RexFilePickerIsRainWorldRoot(p))rexFilePickerPreferredRainWorldRoot=Path.GetFullPath(p);
        }
        catch{}
    }

    private static void RexFilePickerSavePreferredRainWorldRoot(string path)
    {
        try
        {
            string p=Path.GetFullPath(path??string.Empty);
            if(!RexFilePickerIsRainWorldRoot(p))return;
            rexFilePickerPreferredRainWorldRoot=p;
            rexFilePickerPreferredRainWorldRootLoaded=true;
            string d=Path.GetDirectoryName(RexFilePickerRainWorldRootPath)??string.Empty;
            if(d.Length>0)Directory.CreateDirectory(d);
            File.WriteAllText(RexFilePickerRainWorldRootPath,p);
        }
        catch{}
    }

    private static List<string> RexFilePickerDetectRainWorldRoots()
    {
        RexFilePickerLoadPreferredRainWorldRoot();
        var roots=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string candidate)
        {
            try
            {
                if(!RexFilePickerIsRainWorldRoot(candidate))return;
                string full=Path.GetFullPath(candidate);
                if(seen.Add(full))roots.Add(full);
            }
            catch{}
        }
        Add(rexFilePickerPreferredRainWorldRoot);
        Add(core?.ImGuiGetRainWorldRoot()??string.Empty);
        Add(currentProject?.RainWorldRoot??string.Empty);
        foreach(string key in new[]{"RAIN_WORLD_PATH","RAINWORLD_PATH","RainWorldDir","RAINWORLD_DIR"})Add(Environment.GetEnvironmentVariable(key)??string.Empty);
        try
        {
            string sa=WorldFindAncestorStreamingAssets(core?.Document?.FilePath??string.Empty);
            if(!string.IsNullOrWhiteSpace(sa))Add(Directory.GetParent(Directory.GetParent(sa)?.FullName??string.Empty)?.FullName??string.Empty);
        }
        catch{}
        try
        {
            string sa=WorldFindAncestorStreamingAssets(worldFilePath??string.Empty);
            if(!string.IsNullOrWhiteSpace(sa))Add(Directory.GetParent(Directory.GetParent(sa)?.FullName??string.Empty)?.FullName??string.Empty);
        }
        catch{}
        foreach(string library in WorldSteamLibraryRoots())
        {
            Add(Path.Combine(library,"steamapps","common","Rain World"));
        }
        // Also cover a conventional SteamLibrary that has not yet been written to libraryfolders.vdf.
        try
        {
            foreach(DriveInfo drive in DriveInfo.GetDrives())
            {
                if(!drive.IsReady)continue;
                Add(Path.Combine(drive.RootDirectory.FullName,"SteamLibrary","steamapps","common","Rain World"));
            }
        }
        catch{}
        string pf86=string.Empty,pf=string.Empty;
        try{pf86=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);}catch{}
        try{pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);}catch{}
        Add(Path.Combine(pf86,"Steam","steamapps","common","Rain World"));
        Add(Path.Combine(pf,"Steam","steamapps","common","Rain World"));

        int Rank(string path)
        {
            if(!string.IsNullOrWhiteSpace(rexFilePickerPreferredRainWorldRoot)&&path.Equals(rexFilePickerPreferredRainWorldRoot,StringComparison.OrdinalIgnoreCase))return 0;
            if(path.IndexOf(Path.DirectorySeparatorChar+"SteamLibrary"+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)>=0)return 1;
            if((!string.IsNullOrWhiteSpace(pf86)&&path.StartsWith(pf86,StringComparison.OrdinalIgnoreCase))||(!string.IsNullOrWhiteSpace(pf)&&path.StartsWith(pf,StringComparison.OrdinalIgnoreCase)))return 2;
            return 3;
        }
        return roots.OrderBy(Rank).ThenBy(x=>x,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string RexFilePickerWorkshopFolderForRainWorld(string rainWorldRoot)
    {
        if(!RexFilePickerIsRainWorldRoot(rainWorldRoot))return string.Empty;
        try
        {
            string full=Path.GetFullPath(rainWorldRoot);
            foreach(string library in WorldSteamLibraryRoots())
            {
                string game=Path.GetFullPath(Path.Combine(library,"steamapps","common","Rain World"));
                if(game.Equals(full,StringComparison.OrdinalIgnoreCase))return Path.Combine(Path.GetFullPath(library),"steamapps","workshop","content",RexFilePickerRainWorldSteamAppId);
            }
            DirectoryInfo gameDir=new DirectoryInfo(full),common=gameDir.Parent,steamapps=common?.Parent;
            if(common!=null&&steamapps!=null&&common.Name.Equals("common",StringComparison.OrdinalIgnoreCase)&&steamapps.Name.Equals("steamapps",StringComparison.OrdinalIgnoreCase))
                return Path.Combine(steamapps.FullName,"workshop","content",RexFilePickerRainWorldSteamAppId);
        }
        catch{}
        return string.Empty;
    }

    private static string RexFilePickerRainWorldTargetPath(string rainWorldRoot,RexFilePickerRainWorldLocation location)
    {
        if(location==RexFilePickerRainWorldLocation.Mods)
            return Path.Combine(rainWorldRoot,"RainWorld_Data","StreamingAssets","mods");
        return RexFilePickerWorkshopFolderForRainWorld(rainWorldRoot);
    }

    private static void RexFilePickerNavigateRainWorldLocation(string rainWorldRoot,RexFilePickerRainWorldLocation location)
    {
        string target=RexFilePickerRainWorldTargetPath(rainWorldRoot,location);
        if(string.IsNullOrWhiteSpace(target))
        {
            rexFilePickerStatus=location==RexFilePickerRainWorldLocation.Workshop?"Could not resolve this Rain World install's Steam Workshop folder.":"Could not resolve the Rain World mods folder.";
            return;
        }
        if(!Directory.Exists(target))
        {
            rexFilePickerStatus=(location==RexFilePickerRainWorldLocation.Workshop?"Workshop mods folder not found: ":"Mods folder not found: ")+target;
            return;
        }
        RexFilePickerSavePreferredRainWorldRoot(rainWorldRoot);
        RexFilePickerSetDirectory(target);
    }

    private static void RexFilePickerOpenRainWorldLocation(RexFilePickerRainWorldLocation location,bool forceChooser)
    {
        List<string> choices=RexFilePickerDetectRainWorldRoots();
        if(choices.Count==0)
        {
            rexFilePickerStatus="No Rain World install was detected in Steam libraries or the configured game path.";
            return;
        }
        RexFilePickerLoadPreferredRainWorldRoot();
        string preferred=choices.FirstOrDefault(x=>x.Equals(rexFilePickerPreferredRainWorldRoot,StringComparison.OrdinalIgnoreCase))??string.Empty;
        if(!forceChooser&&choices.Count==1)
        {
            RexFilePickerNavigateRainWorldLocation(choices[0],location);
            return;
        }
        if(!forceChooser&&!string.IsNullOrWhiteSpace(preferred))
        {
            RexFilePickerNavigateRainWorldLocation(preferred,location);
            return;
        }
        rexFilePickerRainWorldChoices.Clear();
        rexFilePickerRainWorldChoices.AddRange(choices);
        rexFilePickerRainWorldChooserTarget=location;
        rexFilePickerRainWorldChooserPending=true;
    }

    private static void RexFilePickerDrawRainWorldChooser()
    {
        if(rexFilePickerRainWorldChooserPending)
        {
            rexFilePickerRainWorldChooserPending=false;
            ImGui.OpenPopup("Choose Rain World install##rex_picker_rw_install");
        }
        ImGui.SetNextWindowSize(new Vector2(720,260),ImGuiCond.Appearing);
        if(!ImGui.BeginPopup("Choose Rain World install##rex_picker_rw_install"))return;
        ImGui.TextUnformatted("Choose the Rain World install to use as the default:");
        ImGui.Spacing();
        RexFilePickerLoadPreferredRainWorldRoot();
        for(int i=0;i<rexFilePickerRainWorldChoices.Count;i++)
        {
            string root=rexFilePickerRainWorldChoices[i];
            bool selected=root.Equals(rexFilePickerPreferredRainWorldRoot,StringComparison.OrdinalIgnoreCase);
            if(RexImGui.Selectable(root+"##rex_picker_rw_choice_"+i,selected))
            {
                RexFilePickerSavePreferredRainWorldRoot(root);
                RexFilePickerNavigateRainWorldLocation(root,rexFilePickerRainWorldChooserTarget);
                ImGui.CloseCurrentPopup();
            }
            if(ImGui.IsItemHovered())RexImGui.SetTooltip(root);
        }
        ImGui.Spacing();
        if(RexImGui.Button("Cancel##rex_picker_rw_cancel",new Vector2(100,0)))ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private static bool RexFilePickerLocationButton(string label,string id,bool enabled=true)
    {
        if(!enabled)ImGui.BeginDisabled();
        bool clicked=RexImGui.Button(label+"##"+id,new Vector2(-1,0));
        bool middle=enabled&&ImGui.IsItemHovered()&&ImGui.IsMouseClicked(ImGuiMouseButton.Middle);
        if(ImGui.IsItemHovered())RexImGui.SetTooltip("Left click: open   Middle click: choose a different Rain World install");
        if(!enabled)ImGui.EndDisabled();
        return clicked||middle;
    }

    private static void RexFilePickerDrawRightLocations(float width)
    {
        RexImGui.BeginChild("##rex_picker_right_locations",new Vector2(width,0),true);
        if(RexFilePickerLocationButton("Mods Folder","rex_picker_mods_folder"))
        {
            bool force=ImGui.IsMouseClicked(ImGuiMouseButton.Middle);
            RexFilePickerOpenRainWorldLocation(RexFilePickerRainWorldLocation.Mods,force);
        }
        if(RexFilePickerLocationButton("Workshop Mods Folder","rex_picker_workshop_folder"))
        {
            bool force=ImGui.IsMouseClicked(ImGuiMouseButton.Middle);
            RexFilePickerOpenRainWorldLocation(RexFilePickerRainWorldLocation.Workshop,force);
        }
        bool hasProject=currentProject!=null&&!string.IsNullOrWhiteSpace(currentProject.Root)&&Directory.Exists(currentProject.Root);
        if(!hasProject)ImGui.BeginDisabled();
        if(RexImGui.Button("Project Folder##rex_picker_project_folder",new Vector2(-1,0))&&hasProject)RexFilePickerSetDirectory(currentProject.Root);
        if(!hasProject)ImGui.EndDisabled();
        if(ImGui.IsItemHovered())RexImGui.SetTooltip(hasProject?currentProject.Root:"No project is currently open.");

        string vanillaProjects=Path.Combine(SharedDrizzleDataRoot(),"LevelEditorProjects");
        bool hasVanillaProjects=Directory.Exists(vanillaProjects);
        if(!hasVanillaProjects)ImGui.BeginDisabled();
        if(RexImGui.Button("All Vanilla Level Folder##rex_picker_vanilla_levels",new Vector2(-1,0))&&hasVanillaProjects)RexFilePickerSetDirectory(vanillaProjects);
        if(!hasVanillaProjects)ImGui.EndDisabled();
        if(ImGui.IsItemHovered())RexImGui.SetTooltip(hasVanillaProjects?vanillaProjects:"Drizzle.Data/LevelEditorProjects is not installed yet.");
        ImGui.EndChild();
    }

    private static void RexFilePickerLoadPins()
    {
        if(rexFilePickerPinsLoaded)return;
        rexFilePickerPinsLoaded=true;
        rexFilePickerPins.Clear();
        try
        {
            if(File.Exists(RexFilePickerPinsPath))
            {
                foreach(string raw in File.ReadAllLines(RexFilePickerPinsPath))
                {
                    string s=(raw??string.Empty).Trim();
                    if(s.Length>0&&Directory.Exists(s)&&!rexFilePickerPins.Contains(s,StringComparer.OrdinalIgnoreCase))rexFilePickerPins.Add(Path.GetFullPath(s));
                }
            }
        }
        catch{}
    }

    private static void RexFilePickerSavePins()
    {
        try
        {
            string d=Path.GetDirectoryName(RexFilePickerPinsPath)??string.Empty;
            if(d.Length>0)Directory.CreateDirectory(d);
            File.WriteAllLines(RexFilePickerPinsPath,rexFilePickerPins);
        }
        catch{}
    }

    private static bool RexFilePickerIsPinned(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return false;
        RexFilePickerLoadPins();
        return rexFilePickerPins.Any(x=>x.Equals(path,StringComparison.OrdinalIgnoreCase));
    }

    private static bool RexFilePickerCurrentPinned()=>RexFilePickerIsPinned(rexFilePickerDirectory);

    private static void RexFilePickerTogglePin(string path=null)
    {
        RexFilePickerLoadPins();
        string p=string.IsNullOrWhiteSpace(path)?rexFilePickerDirectory:path;
        try{p=Path.GetFullPath(p??string.Empty);}catch{return;}
        int i=rexFilePickerPins.FindIndex(x=>x.Equals(p,StringComparison.OrdinalIgnoreCase));
        if(i>=0)rexFilePickerPins.RemoveAt(i);
        else if(Directory.Exists(p))rexFilePickerPins.Add(p);
        RexFilePickerSavePins();
    }

    private static void RexFilePickerInvalidateListing()=>rexFilePickerListingDirty=true;

    private static void RexFilePickerRefreshDrives()
    {
        try
        {
            rexFilePickerDrives=DriveInfo.GetDrives().Where(d=>d.IsReady).Select(d=>d.RootDirectory.FullName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch{rexFilePickerDrives=Array.Empty<string>();}
    }

    private const int RexFilePickerOfficialIconPixels=13;
    private const int RexFilePickerOfficialIconCount=12;
    private static ImageGpu rexFilePickerOfficialIconsGpu;
    private static bool rexFilePickerOfficialIconsTried;

    private static float RexFilePickerPixelIconSize()=>Math.Max(13f,MathF.Round(ImGui.GetTextLineHeight()*.88f));

    private static bool RexFilePickerEnsureOfficialIcons()
    {
        if(rexFilePickerOfficialIconsGpu!=null)return true;
        if(rexFilePickerOfficialIconsTried)return false;
        rexFilePickerOfficialIconsTried=true;
        string[] candidates=
        {
            Path.Combine(AppContext.BaseDirectory,"Assets","Rained","filebrowser-icons.png"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","ImGui","Assets","Rained","filebrowser-icons.png"))
        };
        foreach(string path in candidates)
        {
            try
            {
                if(!File.Exists(path))continue;
                using var bmp=new System.Drawing.Bitmap(path);
                if(bmp.Width!=RexFilePickerOfficialIconPixels*RexFilePickerOfficialIconCount||bmp.Height!=RexFilePickerOfficialIconPixels)continue;
                rexFilePickerOfficialIconsGpu=UploadBitmapPersistent(bmp);
                return rexFilePickerOfficialIconsGpu!=null;
            }
            catch{}
        }
        return false;
    }

    private static bool RexFilePickerDrawOfficialIcon(ImDrawListPtr dl,RexFilePickerIcon icon,Vector2 min,Vector2 max,uint color)
    {
        if(!RexFilePickerEnsureOfficialIcons())return false;
        int index=(int)icon;
        float inv=1f/RexFilePickerOfficialIconCount;
        Vector2 uv0=new Vector2(index*inv,0f);
        Vector2 uv1=new Vector2((index+1)*inv,1f);
        dl.AddImage(rexFilePickerOfficialIconsGpu.Binding,min,max,uv0,uv1,color);
        return true;
    }

    private static string RexFilePickerFallbackText(RexFilePickerIcon icon)=>icon switch
    {
        RexFilePickerIcon.Back=>"<",
        RexFilePickerIcon.Forward=>">",
        RexFilePickerIcon.Up=>"^",
        RexFilePickerIcon.Close=>"x",
        RexFilePickerIcon.Refresh=>"R",
        RexFilePickerIcon.Folder=>"DIR",
        RexFilePickerIcon.File=>"FILE",
        RexFilePickerIcon.Slugcat=>"RW",
        RexFilePickerIcon.TextCursor=>"|",
        RexFilePickerIcon.Lua=>"LUA",
        RexFilePickerIcon.Pin=>"PIN",
        RexFilePickerIcon.PinOutline=>"PIN",
        _=>string.Empty
    };

    private static bool RexFilePickerIconButton(string id,RexFilePickerIcon icon,string tooltip)
    {
        float side=Math.Max(25f,ImGui.GetFrameHeight());
        bool official=RexFilePickerEnsureOfficialIcons();
        bool clicked=official
            ? RexImGui.Button("##"+id,new Vector2(side,side))
            : RexImGui.Button(RexFilePickerFallbackText(icon)+"##"+id,new Vector2(side,side));
        if(official)
        {
            Vector2 min=ImGui.GetItemRectMin(),max=ImGui.GetItemRectMax();
            float iconSize=RexFilePickerPixelIconSize();
            Vector2 center=(min+max)*.5f;
            Vector2 half=new Vector2(iconSize*.5f);
            RexFilePickerDrawOfficialIcon(ImGui.GetWindowDrawList(),icon,center-half,center+half,ImGui.GetColorU32(ImGuiCol.Text));
        }
        if(ImGui.IsItemHovered()&&!string.IsNullOrWhiteSpace(tooltip))RexImGui.SetTooltip(tooltip);
        return clicked;
    }

    private static void RexFilePickerInlineIcon(RexFilePickerIcon icon)
    {
        float lineH=ImGui.GetTextLineHeight();
        float iconSize=RexFilePickerPixelIconSize();
        bool official=RexFilePickerEnsureOfficialIcons();
        if(official)
        {
            Vector2 p=ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(iconSize+2f,lineH));
            Vector2 center=p+new Vector2((iconSize+2f)*.5f,lineH*.5f);
            Vector2 half=new Vector2(iconSize*.5f);
            RexFilePickerDrawOfficialIcon(ImGui.GetWindowDrawList(),icon,center-half,center+half,ImGui.GetColorU32(ImGuiCol.Text));
            ImGui.SameLine(0,4f);
        }
        else
        {
            ImGui.TextDisabled(RexFilePickerFallbackText(icon));
            ImGui.SameLine(0,4f);
        }
    }

    private static RexFilePickerIcon RexFilePickerClassifyFileIcon(string path)
    {
        string ext=(Path.GetExtension(path)??string.Empty).ToLowerInvariant();
        if(ext==".rwlz")return RexFilePickerIcon.Slugcat;
        if(ext==".lua")return RexFilePickerIcon.Lua;
        if(ext==".txt")
        {
            try
            {
                byte[] b=new byte[4];
                using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,16,FileOptions.SequentialScan);
                int n=stream.Read(b,0,4);
                if(n==4&&b[0]=='['&&b[1]=='['&&b[2]=='['&&b[3]=='[')return RexFilePickerIcon.Slugcat;
            }
            catch{}
        }
        return RexFilePickerIcon.File;
    }

    private static bool RexFilePickerIsHidden(string path)
    {
        try
        {
            FileAttributes a=File.GetAttributes(path);
            return (a&FileAttributes.Hidden)!=0||(a&FileAttributes.System)!=0;
        }
        catch{return false;}
    }

    private static string RexFilePickerActiveExtension()
    {
        if(rexFilePickerExtensions==null||rexFilePickerExtensions.Length==0)return string.Empty;
        if(rexFilePickerExtensions.Length==1)return rexFilePickerExtensions[0];
        int i=rexFilePickerExtensionFilter;
        return i>0&&i<=rexFilePickerExtensions.Length?rexFilePickerExtensions[i-1]:string.Empty;
    }

    private static bool RexFilePickerFileAllowed(string path)
    {
        if(rexFilePickerExtensions==null||rexFilePickerExtensions.Length==0||rexFilePickerExtensions.Any(x=>x=="*"))return true;
        string ext=Path.GetExtension(path)??string.Empty;
        string active=RexFilePickerActiveExtension();
        if(!string.IsNullOrWhiteSpace(active))return ext.Equals(active,StringComparison.OrdinalIgnoreCase);
        return rexFilePickerExtensions.Any(x=>ext.Equals(x,StringComparison.OrdinalIgnoreCase));
    }

    private static void RexFilePickerRefreshListing()
    {
        string dir=rexFilePickerDirectory??string.Empty;
        string filter=(rexFilePickerMode==RexFilePickerMode.Folder?"<folder>":string.Join("|",rexFilePickerExtensions??Array.Empty<string>()))+"|"+rexFilePickerExtensionFilter+"|hidden="+rexFilePickerShowHidden;
        if(!rexFilePickerListingDirty&&dir.Equals(rexFilePickerListingDirectory,StringComparison.OrdinalIgnoreCase)&&filter.Equals(rexFilePickerListingFilter,StringComparison.Ordinal))return;
        rexFilePickerListingDirty=false;
        rexFilePickerListingDirectory=dir;
        rexFilePickerListingFilter=filter;
        rexFilePickerListedDirectories=Array.Empty<string>();
        rexFilePickerListedFiles=Array.Empty<string>();
        rexFilePickerFileIcons.Clear();
        try
        {
            if(!Directory.Exists(dir))return;
            rexFilePickerListedDirectories=Directory.EnumerateDirectories(dir)
                .Where(x=>rexFilePickerShowHidden||!RexFilePickerIsHidden(x))
                .OrderBy(x=>Path.GetFileName(x),StringComparer.OrdinalIgnoreCase).ToArray();
            if(rexFilePickerMode!=RexFilePickerMode.Folder)
            {
                rexFilePickerListedFiles=Directory.EnumerateFiles(dir)
                    .Where(x=>(rexFilePickerShowHidden||!RexFilePickerIsHidden(x))&&RexFilePickerFileAllowed(x))
                    .OrderBy(x=>Path.GetFileName(x),StringComparer.OrdinalIgnoreCase).ToArray();
                foreach(string file in rexFilePickerListedFiles)rexFilePickerFileIcons[file]=RexFilePickerClassifyFileIcon(file);
            }
        }
        catch(Exception ex){rexFilePickerStatus=ex.Message;}
    }

    private static string RexFilePickerInitialDirectory(string requested)
    {
        try
        {
            if(!string.IsNullOrWhiteSpace(requested))
            {
                string p=Path.GetFullPath(requested);
                if(File.Exists(p))p=Path.GetDirectoryName(p)??string.Empty;
                if(Directory.Exists(p))return p;
            }
        }
        catch{}
        try
        {
            string doc=core?.Document?.FilePath??string.Empty;
            string d=Path.GetDirectoryName(doc)??string.Empty;
            if(Directory.Exists(d))return Path.GetFullPath(d);
        }
        catch{}
        try{if(Directory.Exists(Environment.CurrentDirectory))return Path.GetFullPath(Environment.CurrentDirectory);}catch{}
        try{return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);}catch{return string.Empty;}
    }

    private static string[] RexNormalizePickerExtensions(IEnumerable<string> extensions)
    {
        if(extensions==null)return Array.Empty<string>();
        return extensions.Select(x=>(x??string.Empty).Trim()).Where(x=>x.Length>0)
            .Select(x=>x=="*"?"*":x.StartsWith(".",StringComparison.Ordinal)?x:"."+x)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void RexFilePickerResetNavigation(string initialDirectory)
    {
        rexFilePickerDirectory=RexFilePickerInitialDirectory(initialDirectory);
        rexFilePickerPathEditBuffer=rexFilePickerDirectory;
        rexFilePickerPathEdit=false;
        rexFilePickerFocusPathEdit=false;
        rexFilePickerFocusSearch=false;
        rexFilePickerSearch=string.Empty;
        rexFilePickerSelectedDirectory=rexFilePickerDirectory;
        rexFilePickerHistory.Clear();
        rexFilePickerHistoryIndex=-1;
        if(Directory.Exists(rexFilePickerDirectory))
        {
            rexFilePickerHistory.Add(rexFilePickerDirectory);
            rexFilePickerHistoryIndex=0;
        }
        RexFilePickerInvalidateListing();
        RexFilePickerRefreshDrives();
    }

    private static void RexOpenFilePicker(string title,string initialDirectory,IEnumerable<string> extensions,Action<string> accept)
    {
        rexFilePickerMode=RexFilePickerMode.OpenFile;
        rexFilePickerTitle=string.IsNullOrWhiteSpace(title)?"Open File":title;
        rexFilePickerFileName=string.Empty;
        rexFilePickerStatus=string.Empty;
        rexFilePickerOverwriteArmedPath=string.Empty;
        rexFilePickerExtensions=RexNormalizePickerExtensions(extensions);
        rexFilePickerExtensionFilter=0;
        rexFilePickerAccept=accept;
        RexFilePickerResetNavigation(initialDirectory);
        rexFilePickerPendingOpen=true;
    }

    private static void RexSaveFilePicker(string title,string initialDirectory,string defaultFileName,string extension,Action<string> accept)
    {
        RexSaveFilePicker(title,initialDirectory,defaultFileName,string.IsNullOrWhiteSpace(extension)?Array.Empty<string>():new[]{extension},accept);
    }

    private static void RexSaveFilePicker(string title,string initialDirectory,string defaultFileName,IEnumerable<string> extensions,Action<string> accept)
    {
        rexFilePickerMode=RexFilePickerMode.SaveFile;
        rexFilePickerTitle=string.IsNullOrWhiteSpace(title)?"Save File":title;
        rexFilePickerFileName=defaultFileName??string.Empty;
        rexFilePickerStatus=string.Empty;
        rexFilePickerOverwriteArmedPath=string.Empty;
        rexFilePickerExtensions=RexNormalizePickerExtensions(extensions);
        rexFilePickerExtensionFilter=0;
        rexFilePickerAccept=accept;
        RexFilePickerResetNavigation(initialDirectory);
        rexFilePickerPendingOpen=true;
    }

    private static void RexFolderPicker(string title,string initialDirectory,Action<string> accept)
    {
        rexFilePickerMode=RexFilePickerMode.Folder;
        rexFilePickerTitle=string.IsNullOrWhiteSpace(title)?"Select Folder":title;
        rexFilePickerFileName=string.Empty;
        rexFilePickerStatus=string.Empty;
        rexFilePickerOverwriteArmedPath=string.Empty;
        rexFilePickerExtensions=Array.Empty<string>();
        rexFilePickerExtensionFilter=0;
        rexFilePickerAccept=accept;
        RexFilePickerResetNavigation(initialDirectory);
        rexFilePickerPendingOpen=true;
    }

    private static void RexFilePickerSetDirectory(string path,bool addToHistory=true)
    {
        try
        {
            string p=Path.GetFullPath(path??string.Empty);
            if(!Directory.Exists(p)){rexFilePickerStatus="Folder not found: "+p;return;}
            if(p.Equals(rexFilePickerDirectory,StringComparison.OrdinalIgnoreCase))
            {
                rexFilePickerPathEditBuffer=p;
                rexFilePickerPathEdit=false;
                return;
            }
            rexFilePickerDirectory=p;
            rexFilePickerPathEditBuffer=p;
            rexFilePickerPathEdit=false;
            rexFilePickerStatus=string.Empty;
            rexFilePickerOverwriteArmedPath=string.Empty;
            rexFilePickerSearch=string.Empty;
            rexFilePickerSelectedDirectory=p;
            if(rexFilePickerMode==RexFilePickerMode.OpenFile)rexFilePickerFileName=string.Empty;
            if(addToHistory)
            {
                if(rexFilePickerHistoryIndex+1<rexFilePickerHistory.Count)rexFilePickerHistory.RemoveRange(rexFilePickerHistoryIndex+1,rexFilePickerHistory.Count-rexFilePickerHistoryIndex-1);
                if(rexFilePickerHistory.Count==0||!rexFilePickerHistory[rexFilePickerHistory.Count-1].Equals(p,StringComparison.OrdinalIgnoreCase))rexFilePickerHistory.Add(p);
                rexFilePickerHistoryIndex=rexFilePickerHistory.Count-1;
            }
            RexFilePickerInvalidateListing();
        }
        catch(Exception ex){rexFilePickerStatus=ex.Message;}
    }

    private static void RexFilePickerNavigateHistory(int delta)
    {
        int ni=rexFilePickerHistoryIndex+delta;
        if(ni<0||ni>=rexFilePickerHistory.Count)return;
        string p=rexFilePickerHistory[ni];
        if(!Directory.Exists(p))return;
        rexFilePickerHistoryIndex=ni;
        RexFilePickerSetDirectory(p,false);
    }

    private static void RexFilePickerGoUp()
    {
        try
        {
            DirectoryInfo p=Directory.GetParent(rexFilePickerDirectory);
            if(p!=null)RexFilePickerSetDirectory(p.FullName);
        }
        catch{}
    }

    private static void RexFilePickerComplete(string path)
    {
        Action<string> accept=rexFilePickerAccept;
        rexFilePickerAccept=null;
        rexFilePickerPendingOpen=false;
        rexFilePickerOverwriteArmedPath=string.Empty;
        ImGui.CloseCurrentPopup();
        try{accept?.Invoke(path);}catch(Exception ex){Log("ImGui file picker action failed: "+ex);}
    }

    private static void RexFilePickerCancel()
    {
        rexFilePickerAccept=null;
        rexFilePickerOverwriteArmedPath=string.Empty;
        ImGui.CloseCurrentPopup();
    }

    private static void RexFilePickerTryAccept()
    {
        try
        {
            if(rexFilePickerMode==RexFilePickerMode.Folder)
            {
                string chosen=Directory.Exists(rexFilePickerSelectedDirectory)?rexFilePickerSelectedDirectory:rexFilePickerDirectory;
                if(!Directory.Exists(chosen)){rexFilePickerStatus="Select an existing folder.";return;}
                RexFilePickerComplete(Path.GetFullPath(chosen));
                return;
            }

            string name=(rexFilePickerFileName??string.Empty).Trim();
            if(name.Length==0){rexFilePickerStatus="Choose a file.";return;}
            string path=Path.IsPathRooted(name)?Path.GetFullPath(name):Path.GetFullPath(Path.Combine(rexFilePickerDirectory,name));
            if(rexFilePickerMode==RexFilePickerMode.OpenFile)
            {
                if(!File.Exists(path)){rexFilePickerStatus="File not found: "+path;return;}
                if(!RexFilePickerFileAllowed(path)){rexFilePickerStatus="That file type is not allowed here.";return;}
                RexFilePickerComplete(path);
                return;
            }

            if(string.IsNullOrWhiteSpace(Path.GetExtension(path)))
            {
                string active=RexFilePickerActiveExtension();
                if(string.IsNullOrWhiteSpace(active)&&rexFilePickerExtensions.Length>0)active=rexFilePickerExtensions.FirstOrDefault(x=>x!="*")??string.Empty;
                if(!string.IsNullOrWhiteSpace(active))path+=active;
            }
            if(!RexFilePickerFileAllowed(path)){rexFilePickerStatus="That file type is not allowed here.";return;}
            string parent=Path.GetDirectoryName(path)??string.Empty;
            if(parent.Length==0||!Directory.Exists(parent)){rexFilePickerStatus="Destination folder does not exist.";return;}
            if(File.Exists(path)&&!path.Equals(rexFilePickerOverwriteArmedPath,StringComparison.OrdinalIgnoreCase))
            {
                rexFilePickerOverwriteArmedPath=path;
                rexFilePickerStatus="File already exists. Click Save again to overwrite.";
                return;
            }
            RexFilePickerComplete(path);
        }
        catch(Exception ex){rexFilePickerStatus=ex.Message;}
    }

    private static bool RexFilePickerMatchesSearch(string path)
    {
        string q=(rexFilePickerSearch??string.Empty).Trim();
        return q.Length==0||(Path.GetFileName(path)??string.Empty).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0;
    }

    private static string RexFilePickerDisplayName(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return string.Empty;
        try
        {
            string trimmed=path.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            string name=Path.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name)?path:name;
        }
        catch{return path;}
    }

    private static IEnumerable<(string Label,string Path)> RexFilePickerQuickLocations()
    {
        string home=string.Empty,desktop=string.Empty,docs=string.Empty,downloads=string.Empty;
        try{home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);}catch{}
        try{desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);}catch{}
        try{docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);}catch{}
        try{if(!string.IsNullOrWhiteSpace(home))downloads=Path.Combine(home,"Downloads");}catch{}
        if(Directory.Exists(home))yield return ("Home",home);
        if(Directory.Exists(desktop)&&!desktop.Equals(home,StringComparison.OrdinalIgnoreCase))yield return ("Desktop",desktop);
        if(Directory.Exists(docs)&&!docs.Equals(home,StringComparison.OrdinalIgnoreCase))yield return ("Documents",docs);
        if(Directory.Exists(downloads))yield return ("Downloads",downloads);
    }

    private static void RexFilePickerSidebarLocation(string label,string path,string id)
    {
        bool selected=path.Equals(rexFilePickerDirectory,StringComparison.OrdinalIgnoreCase);
        if(RexImGui.Selectable(label+"##"+id,selected))RexFilePickerSetDirectory(path);
        if(ImGui.IsItemHovered())RexImGui.SetTooltip(path);
    }

    private static void RexFilePickerDrawSidebar(float width)
    {
        RexImGui.BeginChild("##rex_picker_sidebar",new Vector2(width,0),true);
        ImGui.TextDisabled("Quick access");
        foreach(var q in RexFilePickerQuickLocations())RexFilePickerSidebarLocation(q.Label,q.Path,"rex_quick_"+q.Label);

        RexFilePickerLoadPins();
        string[] visiblePins=rexFilePickerPins.Where(Directory.Exists).ToArray();
        if(visiblePins.Length>0)
        {
            ImGui.Spacing();
            ImGui.TextDisabled("Pins");
            foreach(string pin in visiblePins)
            {
                string label=RexFilePickerDisplayName(pin);
                RexFilePickerSidebarLocation(label,pin,"rex_pin_"+pin);
                if(RexImGui.BeginPopupContextItem("##rex_pin_ctx_"+pin))
                {
                    if(RexImGui.MenuItem("Remove pin")){RexFilePickerTogglePin(pin);ImGui.CloseCurrentPopup();}
                    ImGui.EndPopup();
                }
            }
        }

        ImGui.Spacing();
        ImGui.TextDisabled("Drives");
        foreach(string drive in rexFilePickerDrives)RexFilePickerSidebarLocation(drive,drive,"rex_drive_"+drive);
        ImGui.EndChild();
    }

    private static List<(string Label,string Path)> RexFilePickerBreadcrumbs()
    {
        List<(string Label,string Path)> parts=new List<(string Label,string Path)>();
        try
        {
            string full=Path.GetFullPath(rexFilePickerDirectory??string.Empty);
            string root=Path.GetPathRoot(full)??string.Empty;
            if(root.Length>0)parts.Add((root,root));
            string rest=full.Substring(Math.Min(root.Length,full.Length)).Trim(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            string cur=root;
            if(rest.Length>0)
            {
                foreach(string p in rest.Split(new[]{Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar},StringSplitOptions.RemoveEmptyEntries))
                {
                    cur=string.IsNullOrWhiteSpace(cur)?p:Path.Combine(cur,p);
                    parts.Add((p,cur));
                }
            }
        }
        catch{}
        return parts;
    }

    private static void RexFilePickerDrawAddressBar()
    {
        if(rexFilePickerPathEdit)
        {
            if(RexFilePickerIconButton("rex_picker_path_close",RexFilePickerIcon.Close,"Close text input"))
            {
                rexFilePickerPathEdit=false;
                return;
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
            if(rexFilePickerFocusPathEdit){ImGui.SetKeyboardFocusHere();rexFilePickerFocusPathEdit=false;}
            bool entered=RexImGui.InputText("##rex_picker_path_edit",ref rexFilePickerPathEditBuffer,2048,ImGuiInputTextFlags.EnterReturnsTrue|ImGuiInputTextFlags.AutoSelectAll);
            if(entered)RexFilePickerSetDirectory(rexFilePickerPathEditBuffer);
            return;
        }

        if(RexFilePickerIconButton("rex_picker_path_type",RexFilePickerIcon.TextCursor,"Open text input"))
        {
            rexFilePickerPathEdit=true;
            rexFilePickerPathEditBuffer=rexFilePickerDirectory;
            rexFilePickerFocusPathEdit=true;
            return;
        }
        ImGui.SameLine();
        float breadcrumbWidth=Math.Max(40f,ImGui.GetContentRegionAvail().X);
        RexImGui.BeginChild("##rex_picker_breadcrumbs",new Vector2(0,Math.Max(25f,ImGui.GetFrameHeight())),true,ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
        List<(string Label,string Path)> parts=RexFilePickerBreadcrumbs();
        if(parts.Count>0)
        {
            float pad=ImGui.GetStyle().FramePadding.X*2f;
            float spacing=ImGui.GetStyle().ItemSpacing.X;
            float sepWidth=ImGui.CalcTextSize(">").X+spacing*2f;
            float ellipsisWidth=ImGui.CalcTextSize("...").X+pad+spacing;
            int first=parts.Count-1;
            float used=ImGui.CalcTextSize(parts[first].Label).X+pad;
            while(first>0)
            {
                float next=ImGui.CalcTextSize(parts[first-1].Label).X+pad+sepWidth;
                if(used+next+ellipsisWidth>breadcrumbWidth)break;
                used+=next;first--;
            }
            if(first>0)
            {
                if(RexImGui.SmallButton("...##rex_crumb_more"))
                {
                    rexFilePickerPathEdit=true;rexFilePickerPathEditBuffer=rexFilePickerDirectory;rexFilePickerFocusPathEdit=true;
                }
                ImGui.SameLine();ImGui.TextDisabled(">");ImGui.SameLine();
            }
            for(int i=first;i<parts.Count;i++)
            {
                if(i>first){ImGui.SameLine();ImGui.TextDisabled(">");ImGui.SameLine();}
                var part=parts[i];
                if(RexImGui.SmallButton(part.Label+"##rex_crumb_"+i))RexFilePickerSetDirectory(part.Path);
            }
        }
        else ImGui.TextDisabled(rexFilePickerDirectory);
        ImGui.EndChild();
        if(ImGui.IsItemHovered()&&ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            rexFilePickerPathEdit=true;
            rexFilePickerPathEditBuffer=rexFilePickerDirectory;
            rexFilePickerFocusPathEdit=true;
        }
    }

    private static void RexFilePickerDrawFilterCombo()
    {
        if(rexFilePickerExtensions==null||rexFilePickerExtensions.Length==0)
        {
            ImGui.TextDisabled("All files");
            return;
        }
        if(rexFilePickerExtensions.Length==1)
        {
            ImGui.TextDisabled(rexFilePickerExtensions[0]=="*"?"All files":"*"+rexFilePickerExtensions[0]);
            return;
        }
        string preview=rexFilePickerExtensionFilter==0?"All supported ("+string.Join(", ",rexFilePickerExtensions.Select(x=>x=="*"?"*":"*"+x))+")":"*"+rexFilePickerExtensions[Math.Clamp(rexFilePickerExtensionFilter-1,0,rexFilePickerExtensions.Length-1)];
        ImGui.SetNextItemWidth(230f);
        if(RexImGui.BeginCombo("##rex_picker_filter",preview))
        {
            bool all=rexFilePickerExtensionFilter==0;
            if(RexImGui.Selectable("All supported",all)){rexFilePickerExtensionFilter=0;RexFilePickerInvalidateListing();rexFilePickerOverwriteArmedPath=string.Empty;}
            if(all)ImGui.SetItemDefaultFocus();
            for(int i=0;i<rexFilePickerExtensions.Length;i++)
            {
                bool selected=rexFilePickerExtensionFilter==i+1;
                string e=rexFilePickerExtensions[i];
                if(RexImGui.Selectable(e=="*"?"All files":"*"+e,selected))
                {
                    rexFilePickerExtensionFilter=i+1;
                    RexFilePickerInvalidateListing();
                    rexFilePickerOverwriteArmedPath=string.Empty;
                    if(rexFilePickerMode==RexFilePickerMode.SaveFile&&!string.IsNullOrWhiteSpace(rexFilePickerFileName)&&e!="*")
                    {
                        string oldExt=Path.GetExtension(rexFilePickerFileName)??string.Empty;
                        if(string.IsNullOrWhiteSpace(oldExt)||rexFilePickerExtensions.Any(x=>x.Equals(oldExt,StringComparison.OrdinalIgnoreCase)))
                            rexFilePickerFileName=Path.GetFileNameWithoutExtension(rexFilePickerFileName)+e;
                    }
                }
            }
            ImGui.EndCombo();
        }
    }

    private static void RexFilePickerCreateFolderPopup()
    {
        if(rexFilePickerRequestNewFolderPopup)
        {
            rexFilePickerRequestNewFolderPopup=false;
            rexFilePickerNewFolderName="New Folder";
            ImGui.OpenPopup("New folder##rex_picker_new_folder");
        }
        if(ImGui.BeginPopup("New folder##rex_picker_new_folder"))
        {
            ImGui.TextUnformatted("Create folder in:");
            ImGui.TextWrapped(rexFilePickerDirectory);
            ImGui.SetNextItemWidth(320f);
            bool enter=RexImGui.InputText("Name##rex_picker_new_folder_name",ref rexFilePickerNewFolderName,256,ImGuiInputTextFlags.EnterReturnsTrue|ImGuiInputTextFlags.AutoSelectAll);
            bool create=enter||RexImGui.Button("Create",new Vector2(90,0));
            ImGui.SameLine();
            if(RexImGui.Button("Cancel",new Vector2(90,0)))ImGui.CloseCurrentPopup();
            if(create)
            {
                try
                {
                    string name=(rexFilePickerNewFolderName??string.Empty).Trim();
                    if(name.Length==0)rexFilePickerStatus="Enter a folder name.";
                    else
                    {
                        string p=Path.GetFullPath(Path.Combine(rexFilePickerDirectory,name));
                        string parent=Path.GetDirectoryName(p)??string.Empty;
                        if(!parent.Equals(Path.GetFullPath(rexFilePickerDirectory),StringComparison.OrdinalIgnoreCase))rexFilePickerStatus="Folder name must stay inside the current folder.";
                        else if(Directory.Exists(p))rexFilePickerStatus="That folder already exists.";
                        else
                        {
                            Directory.CreateDirectory(p);
                            rexFilePickerStatus=string.Empty;
                            rexFilePickerSelectedDirectory=p;
                            RexFilePickerInvalidateListing();
                            ImGui.CloseCurrentPopup();
                        }
                    }
                }
                catch(Exception ex){rexFilePickerStatus=ex.Message;}
            }
            ImGui.EndPopup();
        }
    }

    private static void RexFilePickerDrawListing()
    {
        RexFilePickerRefreshListing();
        int visibleDirs=0,visibleFiles=0;
        foreach(string d in rexFilePickerListedDirectories)if(RexFilePickerMatchesSearch(d))visibleDirs++;
        if(rexFilePickerMode!=RexFilePickerMode.Folder)foreach(string f in rexFilePickerListedFiles)if(RexFilePickerMatchesSearch(f))visibleFiles++;

        RexImGui.BeginChild("##rex_picker_list",new Vector2(0,0),true);
        try
        {
            DirectoryInfo parent=null;
            try{parent=Directory.GetParent(rexFilePickerDirectory);}catch{}
            if(parent!=null)
            {
                RexFilePickerInlineIcon(RexFilePickerIcon.Up);
                if(RexImGui.Selectable("Parent folder##rex_picker_parent",false,ImGuiSelectableFlags.AllowDoubleClick)){}
                if(ImGui.IsItemHovered()&&ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))RexFilePickerSetDirectory(parent.FullName);
            }

            foreach(string dir in rexFilePickerListedDirectories)
            {
                if(!RexFilePickerMatchesSearch(dir))continue;
                string name=RexFilePickerDisplayName(dir);
                bool selected=dir.Equals(rexFilePickerSelectedDirectory,StringComparison.OrdinalIgnoreCase);
                RexFilePickerInlineIcon(RexFilePickerIcon.Folder);
                bool clicked=RexImGui.Selectable(name+Path.DirectorySeparatorChar+"##rex_dir_"+dir,selected,ImGuiSelectableFlags.AllowDoubleClick);
                bool doubleClicked=ImGui.IsItemHovered()&&ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
                if(clicked)rexFilePickerSelectedDirectory=dir;
                if(doubleClicked){RexFilePickerSetDirectory(dir);break;}
                if(RexImGui.BeginPopupContextItem("##rex_dir_ctx_"+dir))
                {
                    bool pinned=RexFilePickerIsPinned(dir);
                    if(RexImGui.MenuItem(pinned?"Unpin folder":"Pin folder")){RexFilePickerTogglePin(dir);ImGui.CloseCurrentPopup();}
                    ImGui.EndPopup();
                }
            }

            if(rexFilePickerMode!=RexFilePickerMode.Folder)
            {
                foreach(string file in rexFilePickerListedFiles)
                {
                    if(!RexFilePickerMatchesSearch(file))continue;
                    string name=Path.GetFileName(file);
                    bool selected=name.Equals(rexFilePickerFileName,StringComparison.OrdinalIgnoreCase);
                    RexFilePickerInlineIcon(rexFilePickerFileIcons.TryGetValue(file,out RexFilePickerIcon fileIcon)?fileIcon:RexFilePickerIcon.File);
                    bool clicked=RexImGui.Selectable(name+"##rex_file_"+file,selected,ImGuiSelectableFlags.AllowDoubleClick);
                    bool doubleClicked=ImGui.IsItemHovered()&&ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
                    if(clicked||doubleClicked)
                    {
                        rexFilePickerFileName=name;
                        rexFilePickerStatus=string.Empty;
                        rexFilePickerOverwriteArmedPath=string.Empty;
                        if(rexFilePickerMode==RexFilePickerMode.OpenFile&&doubleClicked){RexFilePickerTryAccept();break;}
                    }
                }
            }
            if(visibleDirs==0&&visibleFiles==0)ImGui.TextDisabled(string.IsNullOrWhiteSpace(rexFilePickerSearch)?"This folder is empty.":"No matching files or folders.");
        }
        catch(Exception ex){ImGui.TextDisabled(ex.Message);}
        ImGui.EndChild();
    }

    private static void RexFilePickerKeyboardNavigation()
    {
        ImGuiIOPtr io=ImGui.GetIO();
        if(io.KeyCtrl&&ImGui.IsKeyPressed(ImGuiKey.L,false))
        {
            rexFilePickerPathEdit=true;
            rexFilePickerPathEditBuffer=rexFilePickerDirectory;
            rexFilePickerFocusPathEdit=true;
        }
        if(io.KeyCtrl&&ImGui.IsKeyPressed(ImGuiKey.F,false))rexFilePickerFocusSearch=true;
        if(io.KeyAlt&&ImGui.IsKeyPressed(ImGuiKey.LeftArrow,false))RexFilePickerNavigateHistory(-1);
        if(io.KeyAlt&&ImGui.IsKeyPressed(ImGuiKey.RightArrow,false))RexFilePickerNavigateHistory(1);
        if(!ImGui.IsAnyItemActive()&&ImGui.IsKeyPressed(ImGuiKey.Backspace,false))RexFilePickerGoUp();
        if(!ImGui.IsAnyItemActive()&&ImGui.IsKeyPressed(ImGuiKey.F5,false)){RexFilePickerInvalidateListing();RexFilePickerRefreshDrives();}
    }

    private static void DrawImGuiFilePicker()
    {
        if(rexFilePickerPendingOpen){ImGui.OpenPopup("##rex_imgui_file_picker");rexFilePickerPendingOpen=false;}
        bool open=true;
        ImGui.SetNextWindowSize(new Vector2(900,620),ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(new Vector2(640,420),new Vector2(1600,1100));
        if(!RexImGui.BeginPopupModal("##rex_imgui_file_picker",ref open,ImGuiWindowFlags.NoCollapse|ImGuiWindowFlags.NoSavedSettings))
        {
            if(!open)rexFilePickerAccept=null;
            return;
        }

        RexFilePickerKeyboardNavigation();
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false)){RexFilePickerCancel();ImGui.EndPopup();return;}

        ImGui.TextUnformatted(rexFilePickerTitle);
        RexImGui.Separator();

        float bodyWidth=ImGui.GetContentRegionAvail().X;
        float sidebarW=Math.Clamp(bodyWidth*.19f,145f,195f);
        float rightLocationsW=Math.Clamp(bodyWidth*.20f,175f,220f);
        float bodySpacing=ImGui.GetStyle().ItemSpacing.X;
        float mainW=Math.Max(260f,bodyWidth-sidebarW-rightLocationsW-bodySpacing*2f);
        float footerH=rexFilePickerMode==RexFilePickerMode.Folder?118f:154f;
        RexImGui.BeginChild("##rex_picker_body",new Vector2(0,-footerH),false);
        RexFilePickerDrawSidebar(sidebarW);
        ImGui.SameLine();
        RexImGui.BeginChild("##rex_picker_main",new Vector2(mainW,0),false);

        bool canBack=rexFilePickerHistoryIndex>0;
        bool canForward=rexFilePickerHistoryIndex>=0&&rexFilePickerHistoryIndex+1<rexFilePickerHistory.Count;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(1f,ImGui.GetStyle().ItemSpacing.Y));
        if(!canBack)ImGui.BeginDisabled();
        if(RexFilePickerIconButton("rex_picker_back",RexFilePickerIcon.Back,"Back"))RexFilePickerNavigateHistory(-1);
        if(!canBack)ImGui.EndDisabled();
        ImGui.SameLine();
        if(!canForward)ImGui.BeginDisabled();
        if(RexFilePickerIconButton("rex_picker_forward",RexFilePickerIcon.Forward,"Forward"))RexFilePickerNavigateHistory(1);
        if(!canForward)ImGui.EndDisabled();
        ImGui.PopStyleVar();
        ImGui.SameLine();
        if(RexFilePickerIconButton("rex_picker_up",RexFilePickerIcon.Up,"Go to parent directory"))RexFilePickerGoUp();
        ImGui.SameLine();
        if(RexFilePickerIconButton("rex_picker_refresh",RexFilePickerIcon.Refresh,"Refresh")){RexFilePickerInvalidateListing();RexFilePickerRefreshDrives();}
        ImGui.SameLine();
        bool currentPinned=RexFilePickerCurrentPinned();
        if(RexFilePickerIconButton("rex_picker_pin",currentPinned?RexFilePickerIcon.Pin:RexFilePickerIcon.PinOutline,currentPinned?"Unpin":"Pin"))RexFilePickerTogglePin();
        ImGui.SameLine();
        if(RexFilePickerIconButton("rex_picker_new_folder_button",RexFilePickerIcon.Folder,"Create folder"))rexFilePickerRequestNewFolderPopup=true;
        ImGui.SameLine();
        RexFilePickerDrawAddressBar();

        ImGui.SetNextItemWidth(Math.Max(180f,ImGui.GetContentRegionAvail().X-250f));
        if(rexFilePickerFocusSearch){ImGui.SetKeyboardFocusHere();rexFilePickerFocusSearch=false;}
        RexImGui.InputTextWithHint("##rex_picker_search","Search this folder",ref rexFilePickerSearch,512);
        if(rexFilePickerMode!=RexFilePickerMode.Folder)
        {
            ImGui.SameLine();
            RexFilePickerDrawFilterCombo();
        }
        else
        {
            ImGui.SameLine();
            bool oldHidden=rexFilePickerShowHidden;
            ImGui.Checkbox("Show hidden##rex_picker_hidden",ref rexFilePickerShowHidden);
            if(oldHidden!=rexFilePickerShowHidden)RexFilePickerInvalidateListing();
        }
        if(rexFilePickerMode!=RexFilePickerMode.Folder)
        {
            ImGui.SameLine();
            bool oldHidden=rexFilePickerShowHidden;
            ImGui.Checkbox("Hidden##rex_picker_hidden",ref rexFilePickerShowHidden);
            if(oldHidden!=rexFilePickerShowHidden)RexFilePickerInvalidateListing();
        }

        RexFilePickerDrawListing();
        ImGui.EndChild();
        ImGui.SameLine();
        RexFilePickerDrawRightLocations(rightLocationsW);
        ImGui.EndChild();

        RexFilePickerCreateFolderPopup();
        RexFilePickerDrawRainWorldChooser();

        if(rexFilePickerMode!=RexFilePickerMode.Folder)
        {
            ImGui.TextUnformatted("File name");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
            bool enter=RexImGui.InputText("##rex_picker_filename",ref rexFilePickerFileName,1024,ImGuiInputTextFlags.EnterReturnsTrue);
            if(ImGui.IsItemDeactivatedAfterEdit())rexFilePickerOverwriteArmedPath=string.Empty;
            if(enter)RexFilePickerTryAccept();
        }
        else
        {
            string selected=Directory.Exists(rexFilePickerSelectedDirectory)?rexFilePickerSelectedDirectory:rexFilePickerDirectory;
            ImGui.TextUnformatted("Folder");
            ImGui.SameLine();
            ImGui.TextDisabled(selected);
        }

        if(!string.IsNullOrWhiteSpace(rexFilePickerStatus))ImGui.TextWrapped(rexFilePickerStatus);
        else
        {
            int folderCount=rexFilePickerListedDirectories.Count(RexFilePickerMatchesSearch);
            int fileCount=rexFilePickerMode==RexFilePickerMode.Folder?0:rexFilePickerListedFiles.Count(RexFilePickerMatchesSearch);
            string info=rexFilePickerMode==RexFilePickerMode.Folder?folderCount+" folder"+(folderCount==1?"":"s"):folderCount+" folder"+(folderCount==1?"":"s")+", "+fileCount+" file"+(fileCount==1?"":"s");
            ImGui.TextDisabled(info+"   Ctrl+L: path   Ctrl+F: search   Alt+Left/Right: history   Backspace: up");
        }

        float buttonW=100f;
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(),ImGui.GetWindowContentRegionMax().X-buttonW*2-ImGui.GetStyle().ItemSpacing.X));
        if(RexImGui.Button(rexFilePickerMode==RexFilePickerMode.OpenFile?"Open":rexFilePickerMode==RexFilePickerMode.SaveFile?"Save":"Select",new Vector2(buttonW,0)))RexFilePickerTryAccept();
        ImGui.SameLine();
        if(RexImGui.Button("Cancel",new Vector2(buttonW,0)))RexFilePickerCancel();
        if(!open)RexFilePickerCancel();
        ImGui.EndPopup();
    }

    private static void OpenLevelFilePicker()
    {
        string initial=Path.GetDirectoryName(core?.Document?.FilePath??string.Empty)??string.Empty;
        RexOpenFilePicker("Open Rain World level",initial,new[]{".txt",".rwlz"},path=>RequestUnsavedAction("Open room",()=>{renderedPreviewLevelMode=false;renderedPreviewRoomName=string.Empty;core?.ImGuiOpenPath(path);}));
    }

    private static void SaveLevelAsPicker()
    {
        if(core?.Document==null)return;
        string current=core.Document.FilePath??string.Empty;
        string defaultName=string.IsNullOrWhiteSpace(current)?"room.txt":Path.GetFileName(current);
        RexSaveFilePicker("Save Rain World level",Path.GetDirectoryName(current)??string.Empty,defaultName,new[]{".txt",".rwlz"},path=>{
            if(string.IsNullOrWhiteSpace(Path.GetExtension(path)))path+=".txt";
            core.ImGuiSaveAsPath(path);
        });
    }

    internal static void RequestOpenLevelFilePicker()=>OpenLevelFilePicker();
    internal static void RequestSaveLevelAsPicker()=>SaveLevelAsPicker();
}
