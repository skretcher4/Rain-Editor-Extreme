using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Windows.Forms;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.374 - Project mode owns authoring-source metadata and automatic runtime export.
    // 0.3.373 - Native project system. .RE is deliberately plain text so one file can
    // describe the entire authoring workspace without replacing any Rain World file format.
    private enum RexProjectKind { World, Arena }

    private sealed class ProjectPayloadRef
    {
        public string SourceFile=string.Empty;
        public long ValueOffset;
        public int ValueLength;
    }

    private sealed class RexProject
    {
        public int FormatVersion=6;
        public string ProjectFile=string.Empty;
        public string Root=string.Empty;
        public RexProjectKind Kind=RexProjectKind.World;
        public string Name="My Rain World Mod";
        public string ModId="yourname.mymod";
        public string Version="0.1.0";
        public string Author="Your Name";
        public string TargetGameVersion="v1.11.8";
        public string Description=string.Empty;
        public string Tags="Regions";
        public string Requirements="crs";
        public string RequirementNames="Custom Regions Support";
        public string RegionDisplayName="My Region";
        public string Acronym="XX";
        public string ArenaName="MyArena";
        public bool CustomDecals;
        public bool CustomIllustrations;
        public bool CustomSfx;
        public bool CustomMusic;
        public bool CustomPalettes;
        public bool CustomText;
        public bool CustomGates;
        public string WorldFile=string.Empty;
        public string WorldBaseFile=string.Empty;
        public string WorldPatchFile=string.Empty;
        public string RoomFolder=string.Empty;
        public string GateFolder=string.Empty;
        public string ArenaFolder=string.Empty;
        public string AuthoringFolder=string.Empty;
        public string MapTxt=string.Empty;
        public string MapPng=string.Empty;
        public string MapImageTxt=string.Empty;
        public string PropertiesFile=string.Empty;
        public string DisplayNameFile=string.Empty;
        public string RegionsPatchFile=string.Empty;
        public string GateLocksFile=string.Empty;
        // Additional world_<REGION>.txt authoring copies added through Project > Add World.
        public readonly Dictionary<string,string> ProjectWorlds=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> LevelSources=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> LevelLightmaps=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> LevelSettings=new(StringComparer.OrdinalIgnoreCase);
        // 0.3.389: project room authoring data lives inside the .RE itself. Paths below are
        // only materialized cache files outside the mod folder, never project-owned source dirs.
        public readonly Dictionary<string,string> EmbeddedLevelText=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> EmbeddedLightPng=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> EmbeddedSettingsText=new(StringComparer.OrdinalIgnoreCase);
        // Large .RE payloads stay in the project file until the specific room/settings are needed.
        // This is lazy I/O from the canonical .RE itself, not a persistent open-cache.
        public readonly Dictionary<string,ProjectPayloadRef> LazyEmbeddedLevels=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,ProjectPayloadRef> LazyEmbeddedLights=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,ProjectPayloadRef> LazyEmbeddedSettings=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,ProjectPayloadRef> LazyEmbeddedCampaignSettings=new(StringComparer.OrdinalIgnoreCase);
        // 0.3.642: every project-owned non-room file also lives inside the .RE. The on-disk paths
        // are disposable session materializations only; they are never a second persistent project.
        public readonly Dictionary<string,ProjectPayloadRef> LazyEmbeddedProjectFiles=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> PendingEmbeddedProjectFiles=new(StringComparer.OrdinalIgnoreCase);
        // 2026-11-12: editor layout JSON per region lives in the .RE itself ([WorldLayouts]).
        // The session authoring workspace is disposable; without an .RE home the card placement
        // resets to auto-layout on every reopen.
        public readonly Dictionary<string,string> WorldLayouts=new(StringComparer.OrdinalIgnoreCase);
        // 2026-11-12: per-region RegionKit Echo Extender configuration (EEGhostSpot echo). The
        // .RE stores it as JSON under [Echoes]; the mod tree gets echoConv.txt/echoSettings.txt
        // materialized on every edit. No manual file authoring is required.
        public readonly Dictionary<string,ProjectEchoSettings> Echoes=new(StringComparer.OrdinalIgnoreCase);
        // User-added echo song names, shown in the project's song picker next to the vanilla echo songs
        // and the project's Music\Songs\*.ogg files. Persisted in the .RE under [EchoSongs].
        public readonly List<string> EchoSongs=new();
        // Folder imports stage source files here until the manifest write. This avoids keeping every
        // multi-megabyte room/light/settings payload decoded in RAM just to encode it again seconds
        // later. These are transient operation references, never a persistent project-open cache.
        public readonly Dictionary<string,string> PendingEmbeddedLevelFiles=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> PendingEmbeddedLightFiles=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> PendingEmbeddedSettingsFiles=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> PendingEmbeddedCampaignSettingsFiles=new(StringComparer.OrdinalIgnoreCase);
        // 0.3.500: Rain World campaign/timeline-specific RoomSettings are separate physical files:
        // ROOM_settings-<Timeline>.txt. Keep them distinct from the generic ROOM_settings.txt so
        // switching DevTools campaigns never overwrites the all-campaign room settings.
        public readonly Dictionary<string,string> LevelCampaignSettings=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,string> EmbeddedCampaignSettingsText=new(StringComparer.OrdinalIgnoreCase);
        // Persistent exact Preview Mode cache: bytes are embedded in .RE, local files are working copies only.
        public readonly Dictionary<string,ProjectPreviewCacheItem> PreviewCache=new(StringComparer.OrdinalIgnoreCase);
        public string LastLevel=string.Empty;
        public string LastWorld=string.Empty;
        public string LastEditorTab="LevelEditor";
        public string RainWorldRoot=string.Empty;
        public string CreatedUtc=string.Empty;
        public string LastSavedUtc=string.Empty;
    }

    // RegionKit Echo Extender settings for one region. Serialized into the .RE as base64 JSON
    // under [Echoes]; materialized into the mod tree as world/<acr>/echoConv.txt + echoSettings.txt
    // (or modify/world/<low>/ for official regions) by ProjectWriteEchoFiles.
    internal sealed class ProjectEchoSettings
    {
        public bool Enabled;
        public string Room=string.Empty;
        public string Song="NA_32 - Else1";
        public float Size=1f;
        public float Radius=4f;
        public float DefaultFlip;
        // -1 = dynamic (RegionKit default: depends on karma cap); 0..9 = absolute minimum karma.
        public int MinKarma=-1;
        public int MinKarmaCap;
        // 0 = regionkit default (Yes; Red->No, Saint->Saint), 1 = required, 2 = not required, 3 = saint's hunch only.
        public int Priming;
        // One entry per RexTimelineCatalog.BuiltIns, all true by default = spawn in every timeline.
        public bool[] TimelineSpawn;
        // English conversation (mirrors legacy [Echoes] Conversation). Other languages live in LanguageConversations.
        public string Conversation=string.Empty;
        // Per-language echo conversation variants, keyed by LocalizationTranslator short code (eng, por, ...).
        public readonly Dictionary<string,string> LanguageConversations=new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class ProjectPreviewCacheItem
    {
        public string Id=string.Empty,RoomName=string.Empty,SourceHash=string.Empty,FilePath=string.Empty;
        public int CameraIndex,CameraCount;
        public long LastUsedUtcTicks,RawBytes;
    }

    // Delete Room must remove project-owned room data too, while World Editor history still needs
    // enough authoring state to recreate that room on Ctrl+Z. Cache/render previews are disposable;
    // the state below intentionally stores only authoritative room payloads + manifest metadata.
    private sealed class ProjectRoomDeleteUndoState
    {
        public string RoomName=string.Empty;
        public bool HadLevel,HadLight,HadSettings;
        public string LevelText=string.Empty,LightPng=string.Empty,SettingsText=string.Empty;
        public readonly Dictionary<string,string> CampaignSettings=new(StringComparer.OrdinalIgnoreCase);
        public string LastLevel=string.Empty;
    }
    private static long ProjectPreviewCacheLimitBytes
    {
        get
        {
            int mb=prefs==null?2048:Math.Max(16,Math.Min(8192,prefs.PreviewCacheSizeMb));
            return (long)mb*1024L*1024L;
        }
    }
    private static readonly object projectManifestSync=new();

    private static RexProject currentProject;
    private static bool projectActivationInProgress;
    private static bool showProjectWizard;
    private static int projectWizardStep;
    private static RexProjectKind projectWizardKind=RexProjectKind.World;
    private static string projectWizardName="My Rain World Mod",projectWizardModId="yourname.mymod",projectWizardVersion="0.1.0",projectWizardAuthor="Your Name";
    private static string projectWizardTarget="v1.11.8",projectWizardDescription="",projectWizardTags="Regions",projectWizardRequirements="crs",projectWizardRequirementNames="Custom Regions Support";
    private static string projectWizardRegionName="My Region",projectWizardAcronym="XX",projectWizardArenaName="MyArena",projectWizardModsRoot=string.Empty;
    private static bool projectWizardDecals,projectWizardIllustrations,projectWizardSfx,projectWizardMusic,projectWizardPalettes,projectWizardText,projectWizardGates;
    private static string projectWizardStatus=string.Empty;
    private static bool projectJsonEditorOpenPending;
    private static string projectJsonName=string.Empty,projectJsonModId=string.Empty,projectJsonVersion=string.Empty,projectJsonAuthor=string.Empty,projectJsonTargetVersion=string.Empty,projectJsonDescription=string.Empty,projectJsonTags=string.Empty,projectJsonRequirements=string.Empty,projectJsonRequirementNames=string.Empty,projectJsonStatus=string.Empty;
    private static volatile bool projectOpenWorldAfterRenderPending;
    private static volatile bool projectOpenWorldAfterRenderCommitPending;
    // The process Exited callback stages project output off the UI thread. Require two complete UI
    // frames after that callback is fully done before WorldLoad starts, so deleted render-preview
    // files/textures and process resources can never overlap the World Editor transition.
    private static volatile int projectOpenWorldAfterRenderSettleFrames;
    private static volatile string projectOpenWorldAfterRenderRoomPath=string.Empty;
    private static volatile string projectOpenWorldAfterRenderWorldPath=string.Empty;
    private static volatile string projectOpenWorldAfterRenderStageRoot=string.Empty;
    private static volatile string projectOpenWorldAfterRenderRuntimeFolder=string.Empty;
    private static bool projectRenderNamePopupPending;
    private static string projectRenderRoomName=string.Empty,projectRenderRoomStatus=string.Empty;

    // DevTools campaign selector. Empty means Rain World's ordinary ROOM_settings.txt.
    // A non-empty value is an exact SlugcatStats.Timeline ExtEnum value (Rivulet, Red, etc.).
    private static string projectDevToolsCampaign=string.Empty;
    private static string projectDevToolsCampaignRoom=string.Empty;

    private static bool ProjectWorldEditorAvailable() => currentProject==null||currentProject.Kind!=RexProjectKind.Arena;

    internal static void ProjectRequestRenderNameUi()
    {
        if(currentProject==null)return;
        string n=core?.Document?.FilePath is string fp&&!string.IsNullOrWhiteSpace(fp)?Path.GetFileNameWithoutExtension(fp):string.Empty;
        if(string.IsNullOrWhiteSpace(n)&&currentProject.Kind==RexProjectKind.World&&!string.IsNullOrWhiteSpace(currentProject.Acronym))n=ProjectNormalizeAcronym(currentProject.Acronym)+"_ROOM";
        if(string.IsNullOrWhiteSpace(n))n="ROOM";
        projectRenderRoomName=n;projectRenderRoomStatus=string.Empty;projectRenderNamePopupPending=true;
    }

    private static void ProjectProcessPendingUiActions()
    {
        if(projectOpenWorldAfterRenderPending)
        {
            if(core!=null&&core.ImGuiOfficialRenderPostProcessing)
            {
                projectOpenWorldAfterRenderSettleFrames=0;
                return;
            }
            if(projectOpenWorldAfterRenderSettleFrames<2)
            {
                projectOpenWorldAfterRenderSettleFrames++;
                return;
            }
            projectOpenWorldAfterRenderPending=false;
            projectOpenWorldAfterRenderSettleFrames=0;
            if(currentProject==null||currentProject.Kind!=RexProjectKind.World)return;
            string stagedPath=projectOpenWorldAfterRenderRoomPath;
            string targetWorldPath=projectOpenWorldAfterRenderWorldPath;
            string roomName=string.IsNullOrWhiteSpace(stagedPath)?string.Empty:Path.GetFileNameWithoutExtension(stagedPath);
            try
            {
                ProjectEnsureCanonicalPaths(currentProject);
                string wf=!string.IsNullOrWhiteSpace(targetWorldPath)&&File.Exists(targetWorldPath)?targetWorldPath:ProjectCanonicalWorldPath(currentProject);
                string targetAcr=WorldAcronymFromWorldFile(wf),roomFolder=ProjectRoomReadRoot(currentProject,targetAcr);
                if(!string.IsNullOrWhiteSpace(roomFolder)&&Directory.Exists(roomFolder))worldManualRoomDataRoot=roomFolder;
                bool isGate=roomName.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase);
                Log($"PROJECT RENDER COPY prepare room={roomName} gate={isGate} source={stagedPath} world={wf} stage={projectOpenWorldAfterRenderStageRoot}");
                // Render return is a hard ownership boundary. Do not leave the Level Editor preview
                // worker or the Official Render preview texture alive while World Editor begins its
                // first GPU/resource generation; that overlap was the remaining intermittent native
                // crash path, especially on shelter replacements with large light/settings payloads.
                try{WorldEndRenderedPreviewLevelMode();}catch{}
                try{if(core!=null&&core.PreviewMode)core.SetPreviewModeEnabled(false);}catch{}
                try{DisposeOfficialRenderPreviewGpu();}catch{}
                showOfficialRenderWindow=false;
                SetMainEditorTab(MainEditorTab.WorldEditor);
                if(!isGate&&File.Exists(wf))WorldLoad(wf);
                // Gate render-copy deliberately keeps the currently loaded World Editor model intact.
                // The runtime gate belongs to the shared external world/gates tree; the counterpart
                // region must not be materialized/reconciled visually merely because the gate rendered.
                projectOpenWorldAfterRenderCommitPending=true;
                Log(isGate
                    ?$"PROJECT RENDER COPY gate deferred-visual room={roomName} currentRegion={worldRegion} currentWorld={worldFilePath} existingHere={worldRoomByName.ContainsKey(roomName)}"
                    :$"PROJECT RENDER COPY waiting post-load guard room={roomName} guardFrames={worldPostLoadGuardFrames} existing={worldRoomByName.ContainsKey(roomName)}");
            }
            catch(Exception ex)
            {
                Log($"PROJECT RENDER COPY prepare failed room={roomName} source={stagedPath} world={targetWorldPath} | {ex}");
                worldStatus="Render copy -> World Editor prepare failed: "+ex.Message;
                projectOpenWorldAfterRenderCommitPending=false;
            }
            return;
        }

        if(!projectOpenWorldAfterRenderCommitPending)return;
        // WorldLoad deliberately owns two safe frames. Do not mutate room/project state until both
        // have survived draw/submit; the old same-frame Add Room path could crash natively here.
        if(worldPostLoadGuardFrames>0)return;
        projectOpenWorldAfterRenderCommitPending=false;

        string renderedRoomPath=projectOpenWorldAfterRenderRoomPath;projectOpenWorldAfterRenderRoomPath=string.Empty;
        string targetWorldCommitPath=projectOpenWorldAfterRenderWorldPath;projectOpenWorldAfterRenderWorldPath=string.Empty;
        string stageRoot=projectOpenWorldAfterRenderStageRoot;projectOpenWorldAfterRenderStageRoot=string.Empty;
        string targetRuntimeFolder=projectOpenWorldAfterRenderRuntimeFolder;projectOpenWorldAfterRenderRuntimeFolder=string.Empty;
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World)return;
        string commitRoomName=string.IsNullOrWhiteSpace(renderedRoomPath)?string.Empty:Path.GetFileNameWithoutExtension(renderedRoomPath);
        long projectBytesBefore=0;try{if(File.Exists(currentProject.ProjectFile))projectBytesBefore=new FileInfo(currentProject.ProjectFile).Length;}catch{}
        int undoCountBefore=worldUndoHistory.Count;bool importCommitted=false;
        try
        {
            Log($"PROJECT RENDER COPY commit begin room={commitRoomName} source={renderedRoomPath} stage={stageRoot} world={targetWorldCommitPath} runtime={targetRuntimeFolder} reBytesBefore={projectBytesBefore}");
            if(string.IsNullOrWhiteSpace(renderedRoomPath)||!File.Exists(renderedRoomPath))throw new FileNotFoundException("Staged authoring room is missing.",renderedRoomPath);

            bool renderedGate=commitRoomName.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase);
            bool replaced=worldRoomByName.ContainsKey(commitRoomName);
            int runtimeCopied=0;
            string stagedRuntime=!string.IsNullOrWhiteSpace(stageRoot)?Path.Combine(stageRoot,"runtime"):string.Empty;

            if(renderedGate)
            {
                // A gate is one shared runtime room referenced by two region worlds. Do not run the
                // ordinary room replacement transaction here: it deletes world/gates temporarily and
                // ProjectRegisterLevelSource/ProjectCaptureWorldFiles then reconcile both region worlds
                // while the gate is half-replaced. Normal rooms do not have that re-entrant path.
                // Commit the shared runtime family first, then refresh only the already-loaded card.
                if(!string.IsNullOrWhiteSpace(targetRuntimeFolder)&&Directory.Exists(stagedRuntime))
                {
                    Directory.CreateDirectory(targetRuntimeFolder);
                    foreach(string file in Directory.EnumerateFiles(stagedRuntime,"*",SearchOption.TopDirectoryOnly))
                    {
                        string dst=Path.Combine(targetRuntimeFolder,Path.GetFileName(file));
                        ProjectAutoExportCopy(file,dst);runtimeCopied++;
                    }
                }
                Log($"PROJECT RENDER COPY gate runtime-copy room={commitRoomName} files={runtimeCopied} target={targetRuntimeFolder}");
                if(runtimeCopied<=0)throw new IOException("Gate render produced no runtime files to copy.");

                ProjectRegisterLevelSource(renderedRoomPath,false,false);
                string gateAuthoring=renderedRoomPath;
                if(ProjectTryGetRoomSource(commitRoomName,out string registeredGateSource)&&File.Exists(registeredGateSource))gateAuthoring=registeredGateSource;

                if(worldRoomByName.TryGetValue(commitRoomName,out WorldRoom loadedGate)&&loadedGate!=null)
                {
                    loadedGate.RoomTxtPath=gateAuthoring;
                    string authoringDir=Path.GetDirectoryName(gateAuthoring)??string.Empty;
                    string[] previewDirs=new[]{targetRuntimeFolder,authoringDir}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    loadedGate.PreviewPath=WorldFindRoomAsset(previewDirs,WorldAssetRoots(worldFilePath).ToArray(),commitRoomName,true);
                    WorldEnsureGateFlag(loadedGate);
                    WorldPrimeGeometryMetadata(loadedGate);
                    WorldInvalidateRuntimeRenderedRoom(commitRoomName);
                    worldSelectedRoom=worldRooms.IndexOf(loadedGate);worldFitPending=true;
                    Log($"PROJECT RENDER COPY gate visual-refresh room={commitRoomName} region={worldRegion} world={worldFilePath} txt={gateAuthoring} preview={loadedGate.PreviewPath}");
                }
                else
                {
                    // This is intentional. The gate is now present in the external mod data, but a
                    // region that is not currently open gets no synthetic WorldRoom/card. Loading that
                    // region later will discover the same shared gate from its own world file.
                    Log($"PROJECT RENDER COPY gate visual-deferred room={commitRoomName} region={worldRegion} world={worldFilePath}; no card created");
                }
                importCommitted=true;
            }
            else
            {
                if(!WorldImportRoomFromFile(renderedRoomPath,true,true,false,"render-copy"))throw new InvalidOperationException(worldStatus);
                importCommitted=true;
                Log($"PROJECT RENDER COPY import complete room={commitRoomName} replaced={replaced} rooms={worldRooms.Count} dirtyConnections={worldDirtyConnections}");

                if(!string.IsNullOrWhiteSpace(targetRuntimeFolder)&&Directory.Exists(stagedRuntime))
                {
                    Directory.CreateDirectory(targetRuntimeFolder);
                    foreach(string file in Directory.EnumerateFiles(stagedRuntime,"*",SearchOption.TopDirectoryOnly))
                    {
                        string dst=Path.Combine(targetRuntimeFolder,Path.GetFileName(file));
                        ProjectAutoExportCopy(file,dst);runtimeCopied++;
                    }
                }
                Log($"PROJECT RENDER COPY runtime-copy room={commitRoomName} files={runtimeCopied} target={targetRuntimeFolder}");

                if(worldDirtyConnections||worldDeletedRooms.Count>0)
                {
                    Log($"PROJECT RENDER COPY topology-save begin room={commitRoomName}");
                    if(!WorldSaveConnections())throw new IOException("World topology save failed after room import.");
                    Log($"PROJECT RENDER COPY topology-save end room={commitRoomName}");
                }
                ProjectCaptureWorldFiles(false);
            }
            ProjectPrepareAutoExportDestination(currentProject.ProjectFile);
            ProjectWriteReDeferredWorldAutosave(currentProject);
            long projectBytesAfter=0;try{if(File.Exists(currentProject.ProjectFile))projectBytesAfter=new FileInfo(currentProject.ProjectFile).Length;}catch{}
            Log($"PROJECT RENDER COPY committed room={commitRoomName} replaced={replaced} runtimeFiles={runtimeCopied} reBytesBefore={projectBytesBefore} reBytesAfter={projectBytesAfter} project={currentProject.ProjectFile}");
            if(!string.IsNullOrWhiteSpace(stageRoot))try{if(Directory.Exists(stageRoot))Directory.Delete(stageRoot,true);}catch(Exception cleanupEx){Log("PROJECT RENDER COPY stage cleanup failed: "+cleanupEx.Message);}

            // The replacement above swaps the WorldRoom object identity. Any Rendered warmup/refine
            // queue built by the preceding WorldLoad can still contain the old instance, including
            // paths that were just deleted/replaced. Rebuild those queues from the committed world
            // before GPU work resumes, then give the new room model two submit/present barriers just
            // like WorldLoad itself. This closes the remaining intermittent render->World native crash.
            if(worldPreviewMode==WorldRoomPreviewMode.Rendered)WorldBeginRenderedWarmup();
            worldPostLoadGuardFrames=Math.Max(worldPostLoadGuardFrames,2);
            worldPostLoadSafeDraw=false;
            SetMainEditorTab(MainEditorTab.WorldEditor);
        }
        catch(Exception ex)
        {
            Log($"PROJECT RENDER COPY failed room={commitRoomName} stage={stageRoot} source={renderedRoomPath} world={targetWorldCommitPath} runtime={targetRuntimeFolder} | {ex}");
            if(importCommitted&&!commitRoomName.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase)&&worldUndoHistory.Count>undoCountBefore)
            {
                try
                {
                    ProjectDeleteRoomOwnedFiles(currentProject,commitRoomName);
                    WorldUndo();worldRedoHistory.Clear();
                    ProjectCaptureWorldFiles(false);
                    try{ProjectWriteReDeferredWorldAutosave(currentProject);}catch(Exception reEx){Log("PROJECT RENDER COPY rollback .RE rewrite failed: "+reEx.Message);}
                    Log($"PROJECT RENDER COPY rollback complete room={commitRoomName} after commit-stage failure");
                }
                catch(Exception rollbackEx){Log($"PROJECT RENDER COPY rollback failed room={commitRoomName} | {rollbackEx}");}
            }
            worldStatus="Render copy -> World Editor failed: "+ex.Message;
            SetMainEditorTab(MainEditorTab.WorldEditor);
        }
    }

    private static string ProjectRecentFile
    {
        get
        {
            string d=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Settings");Directory.CreateDirectory(d);
            return Path.Combine(d,"recent-projects.txt");
        }
    }

    private static int ProjectRecentLimit=>Math.Clamp(prefs?.RecentProjectsLimit??10,1,50);

    private static List<string> ProjectRecentPaths()
    {
        try
        {
            if(!File.Exists(ProjectRecentFile))return new List<string>();
            return File.ReadAllLines(ProjectRecentFile)
                .Select(x=>x.Trim()).Where(x=>x.Length>0&&File.Exists(x)&&Path.GetExtension(x).Equals(".RE",StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(ProjectRecentLimit).ToList();
        }
        catch{return new List<string>();}
    }

    private static void ProjectTouchRecent(string path)
    {
        try
        {
            path=Path.GetFullPath(path);
            var list=ProjectRecentPaths();list.RemoveAll(x=>x.Equals(path,StringComparison.OrdinalIgnoreCase));list.Insert(0,path);
            Directory.CreateDirectory(Path.GetDirectoryName(ProjectRecentFile)??Path.GetTempPath());
            File.WriteAllLines(ProjectRecentFile,list.Take(ProjectRecentLimit));
        }
        catch{}
    }

    // The .RE manifest holds editor-only authoring state and must never live inside the mod
    // folder: a published/shared mod folder would expose the author's private project file.
    // The mod tree (p.Root) and its layout are unchanged; only the .RE file itself moves to
    // %LOCALAPPDATA%\REX\Projects\<sha256(root)>\<name>.RE. Root is stored in the manifest,
    // so loading from AppData still resolves every @project:/@source: path against p.Root.
    private static string ProjectAppDataProjectsFolder()
        =>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"REX","Projects");

    private static string ProjectAppDataFolderForRoot(string root)
    {
        string key=(root??string.Empty).Trim();
        try{if(key.Length>0)key=Path.GetFullPath(key);}catch{}
        key=key.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).ToLowerInvariant();
        using var sha=SHA256.Create();
        string hash=Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Substring(0,32).ToLowerInvariant();
        string dir=Path.Combine(ProjectAppDataProjectsFolder(),hash);Directory.CreateDirectory(dir);return dir;
    }

    private static string ProjectAppDataFilePath(string root,string fileName)
    {
        string stem=ProjectSafeSegment(Path.GetFileNameWithoutExtension(fileName??string.Empty),"Project");
        return Path.Combine(ProjectAppDataFolderForRoot(root),stem+".RE");
    }

    private static string ProjectCanonicalAppDataFile(RexProject p)
    {
        if(p==null)return string.Empty;
        string root=!string.IsNullOrWhiteSpace(p.Root)?p.Root:(Path.GetDirectoryName(p.ProjectFile??string.Empty)??string.Empty);
        string name=Path.GetFileName(p.ProjectFile??string.Empty);
        if(string.IsNullOrWhiteSpace(name)||!name.EndsWith(".RE",StringComparison.OrdinalIgnoreCase))
            name=(p.Kind==RexProjectKind.World&&!string.IsNullOrWhiteSpace(p.Acronym)?ProjectNormalizeAcronym(p.Acronym):ProjectSafeSegment(p.Name,"Project"))+".RE";
        return ProjectAppDataFilePath(root,name);
    }

    private static bool ProjectPathUnderAppDataProjects(string path)
    {
        try{return ProjectPathInside(ProjectAppDataProjectsFolder(),Path.GetFullPath(path));}catch{return false;}
    }

    private static void ProjectMigrateReToAppData(RexProject p)
    {
        try
        {
            if(p==null||string.IsNullOrWhiteSpace(p.ProjectFile)||!File.Exists(p.ProjectFile))return;
            string current=Path.GetFullPath(p.ProjectFile);
            if(ProjectPathUnderAppDataProjects(current))return;
            string target=ProjectCanonicalAppDataFile(p);
            if(string.IsNullOrWhiteSpace(target)||current.Equals(target,StringComparison.OrdinalIgnoreCase))return;
            Directory.CreateDirectory(Path.GetDirectoryName(target)??string.Empty);
            string tmp=target+".migrating";
            File.Copy(current,tmp,true);File.Move(tmp,target,true);
            void Retarget(Dictionary<string,ProjectPayloadRef> dict)
            {
                foreach(var kv in dict)if(kv.Value!=null&&string.Equals(kv.Value.SourceFile,current,StringComparison.OrdinalIgnoreCase))kv.Value.SourceFile=target;
            }
            Retarget(p.LazyEmbeddedLevels);Retarget(p.LazyEmbeddedLights);Retarget(p.LazyEmbeddedSettings);Retarget(p.LazyEmbeddedCampaignSettings);Retarget(p.LazyEmbeddedProjectFiles);
            p.ProjectFile=target;
            try{File.Delete(current);}catch{}
            Log("PROJECT .RE migrated out of mod folder to AppData: "+target);
        }
        catch(Exception ex){Log("PROJECT .RE AppData migration failed (keeping original): "+ex.Message);}
    }

    private static string ProjectDefaultModsRoot()
    {
        try
        {
            string rw=core?.ImGuiGetRainWorldRoot()??string.Empty;
            if(!string.IsNullOrWhiteSpace(rw))
            {
                string p=Path.Combine(rw,"RainWorld_Data","StreamingAssets","mods");
                if(Directory.Exists(p))return p;
                string sa=Path.Combine(rw,"RainWorld_Data","StreamingAssets");if(Directory.Exists(sa))return p;
            }
        }
        catch{}
        return string.Empty;
    }

    private static string ProjectSafeSegment(string value,string fallback)
    {
        string s=(value??string.Empty).Trim();if(s.Length==0)s=fallback;
        foreach(char c in Path.GetInvalidFileNameChars())s=s.Replace(c,'_');
        s=s.Trim(' ','.');return s.Length==0?fallback:s;
    }

    // 2026-11-12: Rain Editor Xtreme authors RegionKit's Echo Extender for custom regions.
    // Placed object: EEGhostSpot (room settings). Region files: world/<acr>/echoConv.txt +
    // echoSettings.txt, or modify/world/<low>/ for official game regions (same overlay rule the
    // game uses for world_<low>.txt). The .RE is the source of truth; these helpers materialize
    // the two files from it and back up any previous content before overwriting/removing.
    private static readonly string[] ProjectEchoTimelines={"Spear","Artificer","Inv","Red","Gourmand","White","Yellow","Rivulet","Saint","Watcher"};

    // LangShort = first 3 letters of the LanguageID ExtEnum value; the game reads echoConv_<ACR>.txt
    // from text/text_<lang>/ (English falls back to world/<acr>/echoConv.txt).
    internal static readonly (string Code,string Name)[] ProjectEchoLanguages={("eng","English"),("por","Portuguese"),("fre","French"),("ger","German"),("spa","Spanish"),("ita","Italian"),("rus","Russian"),("jap","Japanese"),("kor","Korean"),("chi","Chinese"),("tra","TraditionalChinese"),("tha","Thai")};

    // LangShort = first 3 letters of the LanguageID ExtEnum value, lowercased folder convention text_<code>.
    private static string ModuleTypeLanguageCode(string key)
    {
        if(string.IsNullOrWhiteSpace(key))return string.Empty;
        string s=key.Trim().ToLowerInvariant();
        return s.Length>=3?s[..3]:s;
    }

    private static Dictionary<string,string> ProjectEchoToDto(ProjectEchoSettings c)
        =>new(StringComparer.Ordinal)
        {
            ["Enabled"]=c.Enabled?"1":"0",
            ["Room"]=c.Room??string.Empty,
            ["Song"]=c.Song??string.Empty,
            ["Size"]=c.Size.ToString(CultureInfo.InvariantCulture),
            ["Radius"]=c.Radius.ToString(CultureInfo.InvariantCulture),
            ["DefaultFlip"]=c.DefaultFlip.ToString(CultureInfo.InvariantCulture),
            ["MinKarma"]=c.MinKarma.ToString(CultureInfo.InvariantCulture),
            ["MinKarmaCap"]=c.MinKarmaCap.ToString(CultureInfo.InvariantCulture),
            ["Priming"]=c.Priming.ToString(CultureInfo.InvariantCulture),
            ["TimelineSpawn"]=c.TimelineSpawn==null?string.Empty:string.Join(",",c.TimelineSpawn.Select(b=>b?"1":"0")),
            ["Conversation"]=c.Conversation??string.Empty,
            ["Languages"]=(c.LanguageConversations!=null&&c.LanguageConversations.Count>0)?JsonSerializer.Serialize(c.LanguageConversations):string.Empty,
        };

    private static string ProjectEchoToJson(ProjectEchoSettings c)
    {
        if(c==null)return "{}";
        var dto=ProjectEchoToDto(c);
        var json=new StringBuilder();
        json.Append('{');
        bool first=true;
        foreach(var kv in dto)
        {
            if(!first)json.Append(',');
            first=false;
            json.Append(JsonSerializer.Serialize(kv.Key));
            json.Append(':');
            json.Append(JsonSerializer.Serialize(kv.Value??string.Empty));
        }
        json.Append('}');
        return json.ToString();
    }

    private static ProjectEchoSettings ProjectEchoFromDto(string json,string source)
    {
        var cfg=new ProjectEchoSettings();
        try
        {
            using var doc=JsonDocument.Parse(json);
            var root=doc.RootElement;
            string S(string key,string def)=>root.TryGetProperty(key,out var el)&&el.ValueKind==JsonValueKind.String?(el.GetString()??def):def;
            bool B(string key,bool def){string v=S(key,def?"1":"0");if(v=="1")return true;if(v=="0")return false;return bool.TryParse(v,out var b)?b:def;}
            float F(string key,float def)=>float.TryParse(S(key,def.ToString(CultureInfo.InvariantCulture)),NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:def;
            int I(string key,int def)=>int.TryParse(S(key,def.ToString(CultureInfo.InvariantCulture)),NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:def;
            cfg.Enabled=B("Enabled",false);
            cfg.Room=S("Room",string.Empty);
            cfg.Song=S("Song","NA_32 - Else1");
            cfg.Size=Math.Clamp(F("Size",1f),0f,10f);
            cfg.Radius=Math.Clamp(F("Radius",4f),0f,100f);
            cfg.DefaultFlip=Math.Clamp(F("DefaultFlip",0f),-1f,1f);
            cfg.MinKarma=Math.Clamp(I("MinKarma",-1),-1,9);
            cfg.MinKarmaCap=Math.Clamp(I("MinKarmaCap",0),0,9);
            cfg.Priming=Math.Clamp(I("Priming",0),0,3);
            string timelines=S("TimelineSpawn",string.Empty);
            if(timelines.Length>0)
            {
                string[] parts=timelines.Split(',');
                if(parts.Length==ProjectEchoTimelines.Length)cfg.TimelineSpawn=parts.Select(p=>p=="1").ToArray();
            }
            cfg.Conversation=S("Conversation",string.Empty);
            string languages=S("Languages",string.Empty);
            if(languages.Length>0)
            {
                try
                {
                    var dict=JsonSerializer.Deserialize<Dictionary<string,string>>(languages);
                    if(dict!=null)foreach(var kv in dict)if(!string.IsNullOrWhiteSpace(kv.Value)){string lc=ModuleTypeLanguageCode(kv.Key);if(lc.Length>0)cfg.LanguageConversations[lc]=kv.Value;}
                }
                catch{ /* keep legacy Conversation above */ }
            }
        }
        catch(Exception ex){Log($"PROJECT echo parse failed ({source}): {ex.Message}");}
        return cfg;
    }

    private static void ProjectEchoFromJson(string acr,string json,Dictionary<string,ProjectEchoSettings> into)
    {
        acr=ProjectNormalizeAcronym(acr);if(acr.Length==0||into==null)return;
        into[acr]=ProjectEchoFromDto(json,"echoes."+acr);
    }

    private static ProjectEchoSettings ProjectEchoConfigFor(RexProject p,string acr)
    {
        string a=ProjectNormalizeAcronym(acr);
        if(string.IsNullOrWhiteSpace(a))a="DT";
        if(p==null)return new ProjectEchoSettings{Room=string.Empty};
        if(!p.Echoes.TryGetValue(a,out var cfg)||cfg==null){cfg=new ProjectEchoSettings();p.Echoes[a]=cfg;}
        return cfg;
    }

    private static List<string> ProjectEchoRegions(RexProject p)
    {
        var regions=new List<string>();if(p==null)return regions;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string primary=ProjectNormalizeAcronym(p.Acronym);
        if(primary.Length>0&&seen.Add(primary))regions.Add(primary);
        foreach(var kv in p.ProjectWorlds)
        {
            string a=ProjectNormalizeAcronym(kv.Key);
            if(a.Length>0&&seen.Add(a))regions.Add(a);
        }
        return regions;
    }

    // Custom songs declared by the project mod itself: every .ogg in <mod>/Music/Songs is usable
    // as a song name by the music system (Music/Songs/<name>.ogg is resolved by AssetManager).
    private static List<string> ProjectEchoProjectSongs(RexProject p)
    {
        var songs=new List<string>();
        try
        {
            string root=ProjectWritableRoot(p);
            string music=FindCaseInsensitiveDirectory(root,"music");
            string songsDir=music.Length==0?string.Empty:FindCaseInsensitiveDirectory(music,"songs");
            if(songsDir.Length>0)foreach(string file in Directory.EnumerateFiles(songsDir,"*.ogg",SearchOption.TopDirectoryOnly))songs.Add(Path.GetFileNameWithoutExtension(file));
        }
        catch{}
        return songs.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool ProjectEchoRoomMatchesRegion(string room,string acr)
    {
        if(string.IsNullOrWhiteSpace(room)||string.IsNullOrWhiteSpace(acr))return false;
        room=room.Trim();
        if(room.StartsWith(acr+"_",StringComparison.OrdinalIgnoreCase))return true;
        if(room.StartsWith(acr+"-",StringComparison.OrdinalIgnoreCase))return true;
        if(room.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase))
            foreach(string part in room.Split('_'))if(part.Equals(acr,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    private static readonly Dictionary<string,(long Stamp,string[] Rooms)> projectEchoIndexMapCache=new(StringComparer.OrdinalIgnoreCase);

    private static List<string> ProjectEchoRoomCandidates(RexProject p,string acr)
    {
        var rooms=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void ConsiderCase(string name)
        {
            if(string.IsNullOrWhiteSpace(name))return;
            name=name.Trim();int slash=name.LastIndexOfAny(new[]{'/','\\'});if(slash>=0)name=name[(slash+1)..];
            if(ProjectEchoRoomMatchesRegion(name,acr))rooms.Add(name);
        }
        try
        {
            string rw=core?.ImGuiGetRainWorldRoot()??string.Empty;
            string idx=Path.Combine(rw,"RainWorld_Data","StreamingAssets","mergedmods","world","indexmaps","roomindexmap2.txt");
            if(File.Exists(idx))
            {
                long stamp=File.GetLastWriteTimeUtc(idx).Ticks;
                if(!projectEchoIndexMapCache.TryGetValue(idx,out var cached)||cached.Stamp!=stamp)
                {
                    var all=new List<string>();
                    foreach(string line in File.ReadAllLines(idx)){int sp=line.IndexOf(' ');if(sp>0)all.Add(line[(sp+1)..].Trim());}
                    cached=(stamp,all.ToArray());projectEchoIndexMapCache[idx]=cached;
                }
                foreach(string room in cached.Rooms)ConsiderCase(room);
            }
        }
        catch{}
        try{foreach(string key in ProjectPayloadKeys(p.EmbeddedLevelText,p.LazyEmbeddedLevels,p.PendingEmbeddedLevelFiles))ConsiderCase(key);}catch{}
        try{foreach(string key in p.LevelSources.Keys)ConsiderCase(key);}catch{}
        try
        {
            string low=ProjectNormalizeAcronym(acr).ToLowerInvariant();
            string world=FindCaseInsensitiveDirectory(p.Root,"world");
            if(world.Length>0)
            {
                string direct=FindCaseInsensitiveDirectory(world,low+"-rooms");
                if(direct.Length>0)foreach(string file in Directory.EnumerateFiles(direct,"*.txt",SearchOption.TopDirectoryOnly)){string n=Path.GetFileNameWithoutExtension(file);if(n.IndexOf("_settings",StringComparison.OrdinalIgnoreCase)<0)ConsiderCase(n);}
                string gates=FindCaseInsensitiveDirectory(world,"gates");
                if(gates.Length>0)foreach(string file in Directory.EnumerateFiles(gates,"*.txt",SearchOption.TopDirectoryOnly)){string n=Path.GetFileNameWithoutExtension(file);if(n.IndexOf("_settings",StringComparison.OrdinalIgnoreCase)<0)ConsiderCase(n);}
            }
        }
        catch{}
        return rooms.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string ProjectEchoSettingsPath(RexProject p,string acr)
    {
        if(p==null)return string.Empty;
        string a=ProjectNormalizeAcronym(acr);if(a.Length==0)return string.Empty;
        if(ProjectIsOfficialGameRegionAcronym(a))return Path.Combine(ProjectWritableRoot(p),"modify","world",a.ToLowerInvariant(),"echoSettings.txt");
        string world=FindCaseInsensitiveDirectory(ProjectWritableRoot(p),"world");
        if(world.Length==0)world=Path.Combine(ProjectWritableRoot(p),"world");
        string region=FindCaseInsensitiveDirectory(world,a);
        return Path.Combine(region.Length>0?region:Path.Combine(world,a),"echoSettings.txt");
    }

    private static string ProjectEchoConversationPath(RexProject p,string acr)
    {
        string path=ProjectEchoSettingsPath(p,acr);
        return path.Length==0?string.Empty:Path.Combine(Path.GetDirectoryName(path)??string.Empty,"echoConv.txt");
    }

    private static string ProjectEchoBuildSettings(ProjectEchoSettings cfg)
    {
        var ci=CultureInfo.InvariantCulture;
        var sb=new StringBuilder();
        sb.AppendLine("# REX-echo");
        sb.AppendLine("room: "+(cfg.Room??string.Empty).Trim());
        sb.AppendLine("size: "+cfg.Size.ToString("0.###",ci));
        sb.AppendLine("radius: "+cfg.Radius.ToString("0.###",ci));
        sb.AppendLine("minkarma: "+cfg.MinKarma.ToString(ci));
        sb.AppendLine("minkarmacap: "+cfg.MinKarmaCap.ToString(ci));
        if(cfg.Priming==1)sb.AppendLine("priming: true");
        else if(cfg.Priming==2)sb.AppendLine("priming: false");
        else if(cfg.Priming==3)sb.AppendLine("priming: saint");
        sb.AppendLine("echosong: "+(cfg.Song??string.Empty).Trim());
        sb.AppendLine("defaultflip: "+cfg.DefaultFlip.ToString("0.###",ci));
        bool[] tl=cfg.TimelineSpawn;
        bool all=tl==null||tl.Length!=ProjectEchoTimelines.Length||tl.All(t=>t);
        if(!all)
        {
            bool any=false;
            for(int i=0;i<ProjectEchoTimelines.Length;i++)if(tl[i]){sb.AppendLine("("+ProjectEchoTimelines[i]+")SpawnOnDifficulty");any=true;}
            if(!any)sb.AppendLine("(none)SpawnOnDifficulty");
        }
        return sb.ToString();
    }

    private static bool ProjectEchoBackup(RexProject p,string acr,string path,string newContent)
    {
        try
        {
            if(!File.Exists(path))return true;
            string current=File.ReadAllText(path,Encoding.UTF8);
            if(string.Equals(current,newContent,StringComparison.Ordinal))return true;
            string dir=Path.Combine(ProjectWritableRoot(p),".rex-authoring","echo",ProjectNormalizeAcronym(acr).ToLowerInvariant());
            Directory.CreateDirectory(dir);
            string bak=Path.Combine(dir,Path.GetFileName(path)+"."+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+".bak");
            File.WriteAllText(bak,current,new UTF8Encoding(false));
            return true;
        }
        catch(Exception ex){Log("PROJECT echo backup failed "+path+": "+ex.Message);return false;}
    }

    // Echo Extender only exists while the RegionKit mod is a project requirement (it is enabled
    // unconditionally by the RegionKit plugin when installed). If the project does not depend on
    // RegionKit, the echo UI and the placed object stay hidden and no files are materialized.
    private static bool ProjectEchoRegionKitEnabled(RexProject p)
    {
        if(p==null)return false;
        string req=p.Requirements??string.Empty;
        foreach(string part in req.Split(new[]{',',';'},StringSplitOptions.RemoveEmptyEntries))
        {
            if(part.Trim().Equals("regionkit",StringComparison.OrdinalIgnoreCase))return true;
        }
        return false;
    }

    private static void ProjectWriteEchoFiles(RexProject p)
    {
        if(p==null||p.Kind!=RexProjectKind.World||string.IsNullOrWhiteSpace(p.Root))return;
        if(!ProjectEchoRegionKitEnabled(p))return;
        var regions=new List<string>();string primary=ProjectNormalizeAcronym(p.Acronym);if(primary.Length>0)regions.Add(primary);
        foreach(var kv in p.ProjectWorlds){string a=ProjectNormalizeAcronym(kv.Key);if(a.Length>0&&!regions.Contains(a,StringComparer.OrdinalIgnoreCase))regions.Add(a);}
        foreach(string acr in regions)
        {
            string settingsPath=ProjectEchoSettingsPath(p,acr),convPath=ProjectEchoConversationPath(p,acr);
            if(settingsPath.Length==0||convPath.Length==0)continue;
            bool enabled=p.Echoes.TryGetValue(acr,out var cfg)&&cfg!=null&&cfg.Enabled;
            string settings=enabled?ProjectEchoBuildSettings(cfg):string.Empty;
            try
            {
                if(enabled)
                {
                    if(string.IsNullOrWhiteSpace(cfg.Room)){Log($"PROJECT echo skipped {acr}: room is empty");continue;}
                    string dir=Path.GetDirectoryName(settingsPath)??string.Empty;Directory.CreateDirectory(dir);

                    // Conversation files: English (or the first non-empty language so the echo still works) in world/<acr>/echoConv.txt.
                    // Per-language text_<code>/echoConv_<ACR>.txt for the translated languages.
                    // Anything that should not exist is removed with a backup, so stale translations never linger.
                    string effectiveConv=ProjectEchoEffectiveConversation(cfg);
                    ProjectEchoWriteOrDelete(p,acr,convPath,effectiveConv);
                    foreach(string lang in ProjectEchoLanguageCodes())
                    {
                        string body=string.Empty;
                        if(cfg.LanguageConversations!=null&&cfg.LanguageConversations.TryGetValue(lang,out string stored)&&stored!=null)body=stored;
                        ProjectEchoWriteOrDelete(p,acr,ProjectEchoLanguageConversationPath(p,acr,lang),body);
                    }
                    if(!ProjectEchoBackup(p,acr,settingsPath,settings))continue;
                    File.WriteAllText(settingsPath,settings,new UTF8Encoding(false));
                    Log($"PROJECT echo written {acr} -> {settingsPath}");
                }
                else
                {
                    ProjectEchoBackupDelete(p,acr,settingsPath);
                    ProjectEchoBackupDelete(p,acr,convPath);
                    foreach(string lang in ProjectEchoLanguageCodes())ProjectEchoBackupDelete(p,acr,ProjectEchoLanguageConversationPath(p,acr,lang));
                }
            }
            catch(Exception ex){Log("PROJECT echo write failed "+acr+": "+ex.Message);}
        }
    }

    private static readonly string[] ProjectEchoLanguageCodesOrdered={"eng","por","fre","ger","spa","ita","rus","jap","kor","chi","tra","tha"};

    private static string[] ProjectEchoLanguageCodes()=>ProjectEchoLanguageCodesOrdered;

    // The legacy English echo path world/<acr>/echoConv.txt is what RegionKit always falls back to,
    // so when English is left blank we fill it with the first filled language in the fixed order
    // instead of leaving the echo with nothing to say.
    private static string ProjectEchoEffectiveConversation(ProjectEchoSettings cfg)
    {
        string eng=(cfg?.Conversation??string.Empty);
        if(!string.IsNullOrWhiteSpace(eng))return eng;
        if(cfg?.LanguageConversations!=null)
            foreach(string lang in ProjectEchoLanguageCodesOrdered)
                if(cfg.LanguageConversations.TryGetValue(lang,out string text)&&!string.IsNullOrWhiteSpace(text))return text;
        return eng;
    }

    private static string ProjectEchoLanguageConversationPath(RexProject p,string acr,string lang)
    {
        string root=ProjectWritableRoot(p);
        string text=FindCaseInsensitiveDirectory(root,"text");
        if(text.Length==0)text=Path.Combine(root,"text");
        string shortDir=FindCaseInsensitiveDirectory(text,"text_"+lang);
        string dir=shortDir.Length>0?shortDir:Path.Combine(text,"text_"+lang);
        return Path.Combine(dir,"echoConv_"+ProjectNormalizeAcronym(acr)+".txt");
    }

    private static bool ProjectEchoWriteOrDelete(RexProject p,string acr,string path,string content)
    {
        if(string.IsNullOrWhiteSpace(content))
        {
            ProjectEchoBackupDelete(p,acr,path);
            return true;
        }
        try
        {
            string dir=Path.GetDirectoryName(path)??string.Empty;Directory.CreateDirectory(dir);
            if(!ProjectEchoBackup(p,acr,path,content))return false;
            File.WriteAllText(path,content,new UTF8Encoding(false));
            return true;
        }
        catch(Exception ex){Log("PROJECT echo write failed "+path+": "+ex.Message);return false;}
    }

    private static void ProjectEchoBackupDelete(RexProject p,string acr,string path)
    {
        try
        {
            if(!File.Exists(path))return;
            string current=File.ReadAllText(path,Encoding.UTF8);
            string dir=Path.Combine(ProjectWritableRoot(p),".rex-authoring","echo",ProjectNormalizeAcronym(acr).ToLowerInvariant());
            Directory.CreateDirectory(dir);
            string bak=Path.Combine(dir,Path.GetFileName(path)+"."+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+".bak");
            File.WriteAllText(bak,current,new UTF8Encoding(false));
            File.Delete(path);
            Log($"PROJECT echo removed {path} (backup: {bak})");
        }
        catch(Exception ex){Log("PROJECT echo remove failed "+path+": "+ex.Message);}
    }

    private static bool projectEchoDirty;
    private static DateTime projectEchoDirtySinceUtc=DateTime.MinValue;

    private static void ProjectEchoStateChanged()
    {
        var p=currentProject;if(p==null)return;
        try{ProjectWriteEchoFiles(p);}catch(Exception ex){Log("PROJECT echo materialize failed: "+ex.Message);}
        projectEchoDirty=true;projectEchoDirtySinceUtc=DateTime.UtcNow;
    }

    private static void ProjectEchoFlush(bool force)
    {
        var p=currentProject;if(p==null||!projectEchoDirty)return;
        if(!force&&(DateTime.UtcNow-projectEchoDirtySinceUtc).TotalSeconds<1.5)return;
        projectEchoDirty=false;
        try{ProjectWriteEchoFiles(p);}catch{}
        try{ProjectWriteReDeferredWorldAutosave(p);}catch(Exception ex){Log("PROJECT echo .RE save failed: "+ex.Message);}
    }

    private static string ProjectNormalizeAcronym(string value)
    {
        string s=Regex.Replace((value??string.Empty).ToUpperInvariant(),@"[^A-Z0-9]",string.Empty);
        if(s.Length>8)s=s[..8];return s;
    }


    // 0.3.499: Rain World room identity is path/name based. A normal room named SU_A01 resolves to
    // World/SU-Rooms/SU_A01.*, while GATE_* resolves to World/Gates. In Project mode REX mirrors
    // an existing official region into a private authoring world and emits a modify/world/... patch
    // instead of writing a second/full world_SU.txt into the mod.
    private static bool ProjectIsOfficialGameRegionAcronym(string acronym)
    {
        string acr=ProjectNormalizeAcronym(acronym);if(acr.Length==0)return false;
        if(WorldKnownRegionDisplayNames.ContainsKey(acr))return true;
        try
        {
            string root=WorldInstalledWorldRoot();if(string.IsNullOrWhiteSpace(root))return false;
            string dir=FindCaseInsensitiveDirectory(root,acr);return !string.IsNullOrWhiteSpace(dir)&&File.Exists(FindCaseInsensitiveFile(dir,"world_"+acr+".txt"));
        }
        catch{return false;}
    }

    private static string ProjectRegionAcronymFromRoomName(string roomName,string fallback="")
    {
        string name=(roomName??string.Empty).Trim();if(name.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase))
        {
            string[] g=name.Split('_',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            string fb=ProjectNormalizeAcronym(fallback);
            if(g.Length>=3)
            {
                string a=ProjectNormalizeAcronym(g[1]),b=ProjectNormalizeAcronym(g[2]);
                if(fb.Equals(a,StringComparison.OrdinalIgnoreCase)||fb.Equals(b,StringComparison.OrdinalIgnoreCase))return fb;
                if(ProjectIsOfficialGameRegionAcronym(a))return a;if(ProjectIsOfficialGameRegionAcronym(b))return b;
            }
            return fb;
        }
        int us=name.IndexOf('_');string prefix=us>0?name[..us]:name;string acr=ProjectNormalizeAcronym(prefix);
        return acr.Length>0?acr:ProjectNormalizeAcronym(fallback);
    }

    // Official/base-game regions opened from a mod are edited through a disposable session view.
    // The .RE keeps the original mod world path as identity, while the view contains vanilla + every
    // project-owned direct/modify layer. Saves are emitted back into <mod>/modify/world/<region>.
    private static string ProjectSessionAuthoringWorldPath(RexProject p,string acronym)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant();
        return p==null||low.Length==0?string.Empty:Path.Combine(ProjectWorkingFolder(p),".rex-authoring","world",low,"world_"+low+".txt");
    }

    private static bool ProjectIsSessionWorldView(RexProject p,string path,out string acronym)
    {
        acronym=string.Empty;if(p==null||string.IsNullOrWhiteSpace(path))return false;
        try
        {
            string root=Path.Combine(ProjectWorkingFolder(p),".rex-authoring","world");
            if(!ProjectPathInside(root,path))return false;
            acronym=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(path));return acronym.Length>0;
        }
        catch{return false;}
    }

    // A .RE written in an earlier launch must never resurrect that launch's disposable session
    // workspace as a project world: opening the region would overlay the stale snapshot over the
    // current patch on every launch. Any RainEditorXtreme session authoring path that is not
    // under this launch's working folder is foreign and remaps to the durable mod-tree artifact
    // (the modify/world patch for official regions, the direct world file otherwise).
    private static bool ProjectIsSessionAuthoringPath(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return false;
        try
        {
            string full=Path.GetFullPath(path).Replace('/',Path.DirectorySeparatorChar);
            return full.IndexOf(Path.DirectorySeparatorChar+"RainEditorXtreme"+Path.DirectorySeparatorChar+"session-",StringComparison.OrdinalIgnoreCase)>=0
                &&full.IndexOf(Path.DirectorySeparatorChar+".rex-authoring"+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)>=0;
        }
        catch{return false;}
    }

    private static bool ProjectIsForeignSessionAuthoringPath(RexProject p,string path)
    {
        if(p==null||!ProjectIsSessionAuthoringPath(path))return false;
        try{return !ProjectPathInside(ProjectWorkingFolder(p),Path.GetFullPath(path));}catch{return true;}
    }

    private static string ProjectDurableWorldPathForSessionView(RexProject p,string acronym)
    {
        string acr=ProjectNormalizeAcronym(acronym);if(p==null||acr.Length==0)return string.Empty;
        if(ProjectIsOfficialGameRegionAcronym(acr))return ProjectWorldModifyPatchPath(p,acr);
        return Path.Combine(ProjectWritableRoot(p),"world",acr.ToLowerInvariant(),"world_"+acr.ToLowerInvariant()+".txt");
    }

    private static string ProjectFindOwnedDirectWorldFile(RexProject p,string acronym)
    {
        if(p==null)return string.Empty;string acr=ProjectNormalizeAcronym(acronym);if(acr.Length==0)return string.Empty;
        try
        {
            string world=FindCaseInsensitiveDirectory(p.Root,"world");if(string.IsNullOrWhiteSpace(world))return string.Empty;
            string region=FindCaseInsensitiveDirectory(world,acr);if(string.IsNullOrWhiteSpace(region))return string.Empty;
            string file=FindCaseInsensitiveFile(region,"world_"+acr+".txt");return File.Exists(file)?Path.GetFullPath(file):string.Empty;
        }
        catch{return string.Empty;}
    }

    private static string ProjectFindOwnedWorldPatchFile(RexProject p,string acronym)
    {
        if(p==null)return string.Empty;string acr=ProjectNormalizeAcronym(acronym);if(acr.Length==0)return string.Empty;
        string Probe(string root)
        {
            try
            {
                string modify=FindCaseInsensitiveDirectory(root,"modify");if(string.IsNullOrWhiteSpace(modify))return string.Empty;
                string world=FindCaseInsensitiveDirectory(modify,"world");if(string.IsNullOrWhiteSpace(world))return string.Empty;
                string region=FindCaseInsensitiveDirectory(world,acr);if(string.IsNullOrWhiteSpace(region))return string.Empty;
                string file=FindCaseInsensitiveFile(region,"world_"+acr+".txt");return File.Exists(file)?Path.GetFullPath(file):string.Empty;
            }
            catch{return string.Empty;}
        }
        string writable=Probe(ProjectWritableRoot(p));if(!string.IsNullOrWhiteSpace(writable))return writable;
        return Probe(p.Root);
    }

    private static string ProjectRecordedWorldSource(RexProject p,string acronym,string preferred="")
    {
        if(p==null)return string.Empty;string acr=ProjectNormalizeAcronym(acronym);if(acr.Length==0)return string.Empty;
        bool Match(string f)=>!string.IsNullOrWhiteSpace(f)&&File.Exists(f)&&ProjectNormalizeAcronym(WorldAcronymFromWorldFile(f)).Equals(acr,StringComparison.OrdinalIgnoreCase);
        try{if(Match(preferred))return Path.GetFullPath(preferred);}catch{}
        try{if(acr.Equals(ProjectNormalizeAcronym(p.Acronym),StringComparison.OrdinalIgnoreCase)&&Match(p.WorldFile))return Path.GetFullPath(p.WorldFile);}catch{}
        try{if(p.ProjectWorlds.TryGetValue(acr,out string mapped)&&Match(mapped))return Path.GetFullPath(mapped);}catch{}
        return ProjectFindExternalWorldFile(p,acr,preferred);
    }

    private static string ProjectWorldSourceForEditorPath(RexProject p,string editorPath)
    {
        if(p==null||string.IsNullOrWhiteSpace(editorPath))return editorPath??string.Empty;
        if(ProjectIsSessionWorldView(p,editorPath,out string acr))
        {
            string source=ProjectRecordedWorldSource(p,acr);if(!string.IsNullOrWhiteSpace(source))return source;
        }
        try{return Path.GetFullPath(editorPath);}catch{return editorPath;}
    }

    private static string ProjectWorldRowIdentity(string raw)
    {
        string code=raw??string.Empty;int ci=code.IndexOf("//",StringComparison.Ordinal);if(ci>=0)code=code[..ci];code=code.Trim();if(code.Length==0)return string.Empty;
        string prefix=string.Empty;try{prefix=WorldTakePreprocessorPrefix(ref code,out _);}catch{}
        int colon=code.IndexOf(':');if(colon<=0)return string.Empty;string name=code[..colon].Trim();
        return prefix.Trim().ToUpperInvariant()+"|"+name.ToUpperInvariant();
    }

    private static void ProjectAppendWorldSectionRows(List<string> target,IReadOnlyList<string> source,string startMarker,string endMarker,bool replaceRoomIdentity)
    {
        if(source==null||!ProjectFindWorldSection(source,startMarker,endMarker,out int ss,out int se))return;
        if(!ProjectFindWorldSection(target,startMarker,endMarker,out int ts,out int te))
        {
            if(target.Count>0&&target[^1].Length>0)target.Add(string.Empty);target.Add(startMarker);
            foreach(string raw in source.Skip(ss+1).Take(se-ss-1))if(!string.IsNullOrWhiteSpace(raw)&&!raw.TrimStart().StartsWith("//",StringComparison.Ordinal))target.Add(raw);
            target.Add(endMarker.StartsWith("END",StringComparison.OrdinalIgnoreCase)?endMarker:"END "+startMarker);return;
        }
        foreach(string raw in source.Skip(ss+1).Take(se-ss-1))
        {
            string trim=(raw??string.Empty).Trim();if(trim.Length==0||trim.StartsWith("//",StringComparison.Ordinal))continue;
            int found=-1;
            if(replaceRoomIdentity)
            {
                string id=ProjectWorldRowIdentity(raw);if(id.Length>0)for(int i=ts+1;i<te;i++)if(ProjectWorldRowIdentity(target[i]).Equals(id,StringComparison.OrdinalIgnoreCase)){found=i;break;}
            }
            else
            {
                for(int i=ts+1;i<te;i++)if(target[i].Trim().Equals(trim,StringComparison.Ordinal)){found=i;break;}
            }
            if(found>=0&&replaceRoomIdentity)target[found]=raw;
            else if(found<0){target.Insert(te,raw);te++;}
        }
    }

    private static void ProjectOverlayWorldFile(List<string> target,IReadOnlyList<string> overlay)
    {
        if(target==null||overlay==null)return;
        // Preserve project-owned top-level conditional directives (EXCLUSIVEROOM/HIDEROOM/etc.) too.
        int firstSection=overlay.Count;for(int i=0;i<overlay.Count;i++){string m=ProjectWorldMarker(overlay[i]);if(m=="CONDITIONALLINKS"||m=="ROOMS"||m=="CREATURES"||m=="BATMIGRATIONBLOCKAGES"){firstSection=i;break;}}
        int targetFirst=target.Count;for(int i=0;i<target.Count;i++){string m=ProjectWorldMarker(target[i]);if(m=="CONDITIONALLINKS"||m=="ROOMS"||m=="CREATURES"||m=="BATMIGRATIONBLOCKAGES"){targetFirst=i;break;}}
        foreach(string raw in overlay.Take(firstSection))
        {
            string t=(raw??string.Empty).Trim();if(t.Length==0||t.StartsWith("//",StringComparison.Ordinal)||t.StartsWith("[",StringComparison.Ordinal))continue;
            if(target.Any(x=>x.Trim().Equals(t,StringComparison.OrdinalIgnoreCase)))continue;target.Insert(targetFirst++,raw);
        }
        ProjectAppendWorldSectionRows(target,overlay,"CONDITIONALLINKS","ENDCONDITIONALLINKS",false);
        ProjectAppendWorldSectionRows(target,overlay,"ROOMS","ENDROOMS",true);
        ProjectAppendWorldSectionRows(target,overlay,"CREATURES","ENDCREATURES",false);
        ProjectAppendWorldSectionRows(target,overlay,"BATMIGRATIONBLOCKAGES","ENDBATMIGRATIONBLOCKAGES",false);
    }

    private static bool ProjectTryParseWorldRoomRow(string raw,out string prefix,out string name,out List<string> connections,out string flags)
    {
        prefix=name=flags=string.Empty;connections=new List<string>();string code=raw??string.Empty;int ci=code.IndexOf("//",StringComparison.Ordinal);if(ci>=0)code=code[..ci];code=code.Trim();if(code.Length==0)return false;
        try{prefix=WorldTakePreprocessorPrefix(ref code,out _);}catch{}
        string[] parts=code.Split(':');if(parts.Length<2)return false;name=parts[0].Trim();if(name.Length==0)return false;
        connections=parts[1].Split(',').Select(x=>x.Trim()).Where(x=>x.Length>0).ToList();if(parts.Length>=3)flags=string.Join(" : ",parts.Skip(2).Select(x=>x.Trim())).Trim();return true;
    }

    private static void ProjectMergeWorldRoomRow(List<string> target,string incoming)
    {
        if(!ProjectTryParseWorldRoomRow(incoming,out string inPrefix,out string inName,out var inConnections,out string inFlags))return;
        if(!ProjectFindWorldSection(target,"ROOMS","ENDROOMS",out int rs,out int re))return;string incomingId=ProjectWorldRowIdentity(incoming);int found=-1;
        for(int i=rs+1;i<re;i++)if(ProjectWorldRowIdentity(target[i]).Equals(incomingId,StringComparison.OrdinalIgnoreCase)){found=i;break;}
        if(found<0){target.Insert(re,incoming);return;}
        if(!ProjectTryParseWorldRoomRow(target[found],out string basePrefix,out string baseName,out var merged,out string baseFlags)){target[found]=incoming;return;}
        int desired=Math.Max(merged.Count,inConnections.Count);while(merged.Count<desired)merged.Add("DISCONNECTED");
        for(int i=0;i<inConnections.Count;i++)
        {
            string c=inConnections[i];if(c.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)||merged.Any(x=>x.Equals(c,StringComparison.OrdinalIgnoreCase)))continue;
            if(i<merged.Count&&merged[i].Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase)){merged[i]=c;continue;}
            int empty=merged.FindIndex(x=>x.Equals("DISCONNECTED",StringComparison.OrdinalIgnoreCase));if(empty>=0)merged[empty]=c;else merged.Add(c);
        }
        string prefix=string.IsNullOrWhiteSpace(inPrefix)?basePrefix:inPrefix,flags=string.IsNullOrWhiteSpace(inFlags)?baseFlags:inFlags;
        string row=prefix+baseName+" : "+string.Join(", ",merged);if(!string.IsNullOrWhiteSpace(flags))row+=" : "+flags;target[found]=row;
    }

    private static void ProjectApplyWorldMergeLines(List<string> target,IReadOnlyList<string> mergeLines)
    {
        if(target==null||mergeLines==null||mergeLines.Count==0)return;
        if(ProjectFindWorldSection(mergeLines,"ROOMS","ENDROOMS",out int rs,out int re))
            foreach(string row in mergeLines.Skip(rs+1).Take(re-rs-1))if(!string.IsNullOrWhiteSpace(ProjectWorldRowName(row)))ProjectMergeWorldRoomRow(target,row);
        ProjectAppendWorldSectionRows(target,mergeLines,"CONDITIONALLINKS","ENDCONDITIONALLINKS",false);
        ProjectAppendWorldSectionRows(target,mergeLines,"CREATURES","ENDCREATURES",false);
        ProjectAppendWorldSectionRows(target,mergeLines,"BATMIGRATIONBLOCKAGES","ENDBATMIGRATIONBLOCKAGES",false);
        int firstSection=mergeLines.Count;for(int i=0;i<mergeLines.Count;i++){string m=ProjectWorldMarker(mergeLines[i]);if(m=="CONDITIONALLINKS"||m=="ROOMS"||m=="CREATURES"||m=="BATMIGRATIONBLOCKAGES"){firstSection=i;break;}}
        int targetFirst=target.FindIndex(x=>{string m=ProjectWorldMarker(x);return m=="CONDITIONALLINKS"||m=="ROOMS"||m=="CREATURES"||m=="BATMIGRATIONBLOCKAGES";});if(targetFirst<0)targetFirst=target.Count;
        foreach(string raw in mergeLines.Take(firstSection))
        {
            string t=(raw??string.Empty).Trim();if(t.Length==0||t.StartsWith("//",StringComparison.Ordinal)||t.StartsWith("[REFERENCE]",StringComparison.OrdinalIgnoreCase))continue;
            if(target.Any(x=>x.Trim().Equals(t,StringComparison.OrdinalIgnoreCase)))continue;target.Insert(targetFirst++,raw);
        }
    }

    private static List<string> ProjectPatchPayloadLines(string payload)
    {
        string expanded=(payload??string.Empty).Replace("\\n","\n").Replace("\r",string.Empty);return expanded.Split('\n').ToList();
    }

    private static void ProjectApplyPatchReplacement(List<string> lines,string find,string findRegex,string findStart,string findEnd,int targetLine,bool lineMode,string payload,string type,int occurrence)
    {
        if(lines==null)return;bool MatchLine(string line)
        {
            if(targetLine>0)return false;
            if(find!=null)return lineMode?line.Contains(find,StringComparison.Ordinal):line.Contains(find,StringComparison.Ordinal);
            if(findRegex!=null){try{return Regex.IsMatch(line,findRegex);}catch{return false;}}
            if(findStart!=null)return line.StartsWith(findStart,StringComparison.Ordinal);
            if(findEnd!=null)return line.EndsWith(findEnd,StringComparison.Ordinal);return false;
        }
        if(lineMode||targetLine>0)
        {
            var matches=new List<int>();if(targetLine>0){int idx=targetLine-1;if(idx>=0&&idx<lines.Count)matches.Add(idx);}else for(int i=0;i<lines.Count;i++)if(MatchLine(lines[i]))matches.Add(i);
            if(occurrence>0){if(occurrence>matches.Count)return;matches=new List<int>{matches[occurrence-1]};}
            var replacement=ProjectPatchPayloadLines(payload);
            for(int mi=matches.Count-1;mi>=0;mi--)
            {
                int idx=matches[mi];if(type=="REPLACE"){lines.RemoveAt(idx);if(replacement.Count>0&&!(replacement.Count==1&&replacement[0].Length==0))lines.InsertRange(idx,replacement);}
                else if(type=="ADDBEFORE")lines.InsertRange(idx,replacement.Where(x=>x.Length>0));
                else if(type=="ADDAFTER")lines.InsertRange(idx+1,replacement.Where(x=>x.Length>0));
            }
            return;
        }
        int seen=0;
        for(int i=0;i<lines.Count;i++)
        {
            string line=lines[i];
            if(find!=null)
            {
                int at=0;while((at=line.IndexOf(find,at,StringComparison.Ordinal))>=0)
                {
                    seen++;if(occurrence==0||seen==occurrence)
                    {
                        string rep=type=="REPLACE"?payload:type=="ADDBEFORE"?payload+find:find+payload;
                        line=line[..at]+rep+line[(at+find.Length)..];at+=rep.Length;if(occurrence>0){lines[i]=line;return;}
                    }else at+=find.Length;
                }
                lines[i]=line;
            }
            else if(findRegex!=null)
            {
                try
                {
                    var matches=Regex.Matches(line,findRegex);if(matches.Count==0)continue;
                    if(occurrence==0)
                    {
                        string repl=type=="REPLACE"?payload:type=="ADDBEFORE"?payload+"$0":"$0"+payload;lines[i]=Regex.Replace(line,findRegex,repl);
                    }
                    else
                    {
                        foreach(Match m in matches){seen++;if(seen!=occurrence)continue;string rep=type=="REPLACE"?payload:type=="ADDBEFORE"?payload+m.Value:m.Value+payload;lines[i]=line[..m.Index]+rep+line[(m.Index+m.Length)..];return;}
                    }
                }catch{}
            }
        }
    }

    private static void ProjectApplyGenericModifyPatch(List<string> lines,IReadOnlyList<string> patchLines,bool mapMerge)
    {
        if(lines==null||patchLines==null)return;var merge=new List<string>();bool inMerge=false;
        foreach(string raw in patchLines)
        {
            string line=raw??string.Empty;if(inMerge){int end=line.IndexOf("[ENDMERGE]",StringComparison.OrdinalIgnoreCase);if(end>=0){merge.Add(line[..end]);inMerge=false;}else merge.Add(line);continue;}
            int start=line.IndexOf("[MERGE]",StringComparison.OrdinalIgnoreCase);if(start>=0){string tail=line[(start+7)..];int end=tail.IndexOf("[ENDMERGE]",StringComparison.OrdinalIgnoreCase);if(end>=0)merge.Add(tail[..end]);else{if(tail.Length>0)merge.Add(tail);inMerge=true;}}
        }
        if(merge.Count>0){if(mapMerge)ProjectApplyMapMergeLines(lines,merge);else ProjectApplyWorldMergeLines(lines,merge);}

        string find=null,findRegex=null,findStart=null,findEnd=null;int target=-1;bool lineMode=false;inMerge=false;
        foreach(string raw0 in patchLines)
        {
            string raw=raw0??string.Empty;if(inMerge){if(raw.Contains("[ENDMERGE]",StringComparison.OrdinalIgnoreCase))inMerge=false;continue;}if(raw.Contains("[MERGE]",StringComparison.OrdinalIgnoreCase)){if(!raw.Contains("[ENDMERGE]",StringComparison.OrdinalIgnoreCase))inMerge=true;continue;}
            string result;
            bool Take(string token,out string value){if(raw.StartsWith(token,StringComparison.OrdinalIgnoreCase)){value=raw[token.Length..];return true;}value=string.Empty;return false;}
            if(Take("[ADD]",out result)){lines.Add(result);continue;}
            var addMatch=Regex.Match(raw,@"^\[ADD_(\d+)\](.*)$",RegexOptions.IgnoreCase);if(addMatch.Success){int n=int.Parse(addMatch.Groups[1].Value,CultureInfo.InvariantCulture);lines.InsertRange(Math.Clamp(n,0,lines.Count),ProjectPatchPayloadLines(addMatch.Groups[2].Value));continue;}
            if(Take("[FINDLINE]",out result)){find=result;findRegex=findStart=findEnd=null;target=-1;lineMode=true;continue;}
            if(Take("[FIND]",out result)){find=result;findRegex=findStart=findEnd=null;target=-1;lineMode=false;continue;}
            if(Take("[FINDLINEREGEX]",out result)){findRegex=result;find=findStart=findEnd=null;target=-1;lineMode=true;continue;}
            if(Take("[FINDREGEX]",out result)){findRegex=result;find=findStart=findEnd=null;target=-1;lineMode=false;continue;}
            if(Take("[FINDLINESTART]",out result)){findStart=result;find=findRegex=findEnd=null;target=-1;lineMode=true;continue;}
            if(Take("[FINDLINEEND]",out result)){findEnd=result;find=findRegex=findStart=null;target=-1;lineMode=true;continue;}
            if(Take("[TARGETLINE]",out result)){if(!int.TryParse(result.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out target)||target<=0)target=-1;find=findRegex=findStart=findEnd=null;lineMode=true;continue;}
            string type=null,payload=null;int occurrence=0;
            foreach(string candidate in new[]{"REPLACE","ADDBEFORE","ADDAFTER"})
            {
                string exact="["+candidate+"]";if(raw.StartsWith(exact,StringComparison.OrdinalIgnoreCase)){type=candidate;payload=raw[exact.Length..];break;}
                var m=Regex.Match(raw,@"^\["+candidate+@"_(\d+)\](.*)$",RegexOptions.IgnoreCase);if(m.Success){type=candidate;occurrence=int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture);payload=m.Groups[2].Value.Replace("\\n",Environment.NewLine);break;}
            }
            if(type!=null&&(find!=null||findRegex!=null||findStart!=null||findEnd!=null||target>0))ProjectApplyPatchReplacement(lines,find,findRegex,findStart,findEnd,target,lineMode,payload??string.Empty,type,occurrence);
        }
    }

    private static string ProjectMapRoomName(string raw)
    {
        string line=(raw??string.Empty).Trim();if(line.StartsWith("[REFERENCE]",StringComparison.OrdinalIgnoreCase))line=line["[REFERENCE]".Length..].Trim();else if(line.StartsWith("R: ",StringComparison.OrdinalIgnoreCase))line=line[3..].Trim();
        int colon=line.IndexOf(':');return colon>0&&WorldTryParseMapEntry(line,out _)?line[..colon].Trim():string.Empty;
    }

    private static string ProjectMapRoomShiftCanon(string raw,float offsetX,float offsetY)
    {
        string line=(raw??string.Empty).Trim();if(line.StartsWith("[REFERENCE]",StringComparison.OrdinalIgnoreCase))line=line["[REFERENCE]".Length..].Trim();else if(line.StartsWith("R: ",StringComparison.OrdinalIgnoreCase))line=line[3..].Trim();
        int colon=line.IndexOf(':');if(colon<=0||!WorldTryParseMapEntry(line,out var entry))return line;
        string rest=line[(colon+1)..].Trim();string[] fields=rest.Split(new[]{"><"},StringSplitOptions.None);if(fields.Length<2)return line;
        fields[0]=(entry.CanonPos.X-offsetX).ToString("G9",CultureInfo.InvariantCulture);fields[1]=(entry.CanonPos.Y-offsetY).ToString("G9",CultureInfo.InvariantCulture);
        return line[..(colon+1)]+" "+string.Join("><",fields);
    }

    private static int ProjectFindMapRoomLine(List<string> target,string roomName)
    {
        if(target==null||string.IsNullOrWhiteSpace(roomName))return -1;for(int i=0;i<target.Count;i++)if(ProjectMapRoomName(target[i]).Equals(roomName,StringComparison.OrdinalIgnoreCase))return i;return -1;
    }

    // Mirrors Rain World's MapMerger coordinate rule closely enough for the editor-side composite:
    // every [REFERENCE]/R section is aligned to the current base map by canonical room position, then
    // its room rows are overlaid. Dev positions are intentionally left untouched, exactly like
    // MapRoomLine.RemoveOffset; Connection rows replace the same room-pair connection.
    private static void ProjectApplyMapMergeLines(List<string> target,IReadOnlyList<string> mergeLines)
    {
        if(target==null||mergeLines==null)return;var sections=new List<List<string>>();var current=new List<string>();
        foreach(string raw in mergeLines)
        {
            string t=(raw??string.Empty).Trim();bool reference=t.StartsWith("[REFERENCE]",StringComparison.OrdinalIgnoreCase)||t.StartsWith("R: ",StringComparison.OrdinalIgnoreCase);
            if(reference&&current.Count>0){sections.Add(current);current=new List<string>();}current.Add(raw??string.Empty);
        }
        if(current.Count>0)sections.Add(current);

        foreach(var section in sections)
        {
            var roomRows=new List<string>();string referenceRow=string.Empty;
            foreach(string raw in section)
            {
                string t=(raw??string.Empty).Trim();if(t.Length==0||t.StartsWith("//",StringComparison.Ordinal))continue;
                if(t.StartsWith("[REFERENCE]",StringComparison.OrdinalIgnoreCase)){referenceRow=t["[REFERENCE]".Length..].Trim();if(ProjectMapRoomName(referenceRow).Length>0)roomRows.Add(referenceRow);continue;}
                if(t.StartsWith("R: ",StringComparison.OrdinalIgnoreCase)){referenceRow=t[3..].Trim();if(ProjectMapRoomName(referenceRow).Length>0)roomRows.Add(referenceRow);continue;}
                if(t.StartsWith("[IMAGE]",StringComparison.OrdinalIgnoreCase)||t.StartsWith("I: ",StringComparison.OrdinalIgnoreCase))continue;
                if(ProjectMapRoomName(t).Length>0)roomRows.Add(t);
            }

            bool haveOffset=false;float offsetX=0,offsetY=0;
            if(!string.IsNullOrWhiteSpace(referenceRow)&&WorldTryParseMapEntry(referenceRow,out var referenceEntry))
            {
                string refName=ProjectMapRoomName(referenceRow);int idx=ProjectFindMapRoomLine(target,refName);
                if(idx>=0&&WorldTryParseMapEntry(target[idx].Trim(),out var baseEntry)){offsetX=referenceEntry.CanonPos.X-baseEntry.CanonPos.X;offsetY=referenceEntry.CanonPos.Y-baseEntry.CanonPos.Y;haveOffset=true;}
            }
            if(!haveOffset)
            {
                var offsets=new Dictionary<string,(float X,float Y,int Count)>(StringComparer.Ordinal);
                foreach(string row in roomRows)
                {
                    string name=ProjectMapRoomName(row);int idx=ProjectFindMapRoomLine(target,name);if(idx<0||!WorldTryParseMapEntry(row,out var incoming)||!WorldTryParseMapEntry(target[idx].Trim(),out var existing))continue;
                    float x=(float)Math.Round(incoming.CanonPos.X-existing.CanonPos.X,5),y=(float)Math.Round(incoming.CanonPos.Y-existing.CanonPos.Y,5);string key=x.ToString("G9",CultureInfo.InvariantCulture)+"|"+y.ToString("G9",CultureInfo.InvariantCulture);
                    if(offsets.TryGetValue(key,out var o))offsets[key]=(o.X,o.Y,o.Count+1);else offsets[key]=(x,y,1);
                }
                if(offsets.Count>0){var best=offsets.Values.OrderByDescending(x=>x.Count).First();offsetX=best.X;offsetY=best.Y;haveOffset=true;}
            }
            if(haveOffset)
            {
                foreach(string row in roomRows)
                {
                    string shifted=ProjectMapRoomShiftCanon(row,offsetX,offsetY),name=ProjectMapRoomName(shifted);if(name.Length==0)continue;int idx=ProjectFindMapRoomLine(target,name);if(idx>=0)target[idx]=shifted;else target.Add(shifted);
                }
            }
        }

        foreach(string raw in mergeLines)
        {
            string t=(raw??string.Empty).Trim();if(t.Length==0||t.StartsWith("//",StringComparison.Ordinal))continue;string key=ProjectMapConnectionKey(t);
            if(key.Length>0){int found=-1;for(int i=0;i<target.Count;i++)if(ProjectMapConnectionKey(target[i]).Equals(key,StringComparison.OrdinalIgnoreCase)){found=i;break;}if(found>=0)target[found]=raw;else target.Add(raw);continue;}
            if(t.StartsWith("Def_Mat:",StringComparison.OrdinalIgnoreCase)&&!target.Any(x=>x.Trim().Equals(t,StringComparison.Ordinal)))target.Add(raw);
        }
    }

    private static void ProjectOverlayMapFile(List<string> target,IReadOnlyList<string> overlay)
    {
        if(target==null||overlay==null)return;
        foreach(string raw in overlay)
        {
            string t=(raw??string.Empty).Trim();if(t.Length==0||t.StartsWith("//",StringComparison.Ordinal))continue;string room=ProjectMapRoomName(t);
            if(room.Length>0){int idx=ProjectFindMapRoomLine(target,room);if(idx>=0)target[idx]=raw;else target.Add(raw);continue;}
            string key=ProjectMapConnectionKey(t);if(key.Length>0){int found=-1;for(int i=0;i<target.Count;i++)if(ProjectMapConnectionKey(target[i]).Equals(key,StringComparison.OrdinalIgnoreCase)){found=i;break;}if(found>=0)target[found]=raw;else target.Add(raw);continue;}
            if(t.StartsWith("Def_Mat:",StringComparison.OrdinalIgnoreCase)&&!target.Any(x=>x.Trim().Equals(t,StringComparison.Ordinal)))target.Add(raw);
        }
    }

    private static List<string> ProjectPatchWithoutRexTail(IReadOnlyList<string> lines)
    {
        var src=lines?.ToList()??new List<string>();
        int marker=src.FindIndex(x=>
        {
            string t=(x??string.Empty).Trim();
            return t.StartsWith("// REX edits layered after the world patch",StringComparison.OrdinalIgnoreCase)
                ||t.StartsWith("// REX map edits layered after the map patch",StringComparison.OrdinalIgnoreCase);
        });
        if(marker>=0)return src.Take(marker).ToList();
        string first=src.Select(x=>(x??string.Empty).Trim()).FirstOrDefault(x=>x.Length>0)??string.Empty;
        if(first.StartsWith("// Generated by Rain Editor Xtreme",StringComparison.OrdinalIgnoreCase))return new List<string>();
        string last=src.Select(x=>(x??string.Empty).Trim()).LastOrDefault(x=>x.Length>0)??string.Empty;
        if(last.Equals("// REX generated patch",StringComparison.OrdinalIgnoreCase))return new List<string>();
        int exact=src.FindIndex(x=>(x??string.Empty).Trim().StartsWith("// REX exact diff",StringComparison.OrdinalIgnoreCase));
        if(exact==0)return new List<string>();
        if(exact>0)return src.Take(exact).ToList();
        return src;
    }

    private static void ProjectWriteImportedPatchBaseline(string backup,IReadOnlyList<string> imported)
    {
        if(string.IsNullOrWhiteSpace(backup))return;
        try
        {
            var lines=(imported??Array.Empty<string>()).ToList();
            while(lines.Count>0&&string.IsNullOrWhiteSpace(lines[^1]))lines.RemoveAt(lines.Count-1);
            if(lines.Any(x=>!string.IsNullOrWhiteSpace(x)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(backup)??string.Empty);
                File.WriteAllLines(backup,lines,new UTF8Encoding(false));
            }
            else if(File.Exists(backup))File.Delete(backup);
        }
        catch(Exception ex){Log("PROJECT imported-patch baseline failed: "+ex.Message);}
    }

    private static string ProjectEnsureOfficialRegionWorldView(RexProject p,string acronym,string preferredSource="")
    {
        if(p==null||p.Kind!=RexProjectKind.World)return preferredSource??string.Empty;string acr=ProjectNormalizeAcronym(acronym);if(!ProjectIsOfficialGameRegionAcronym(acr))return preferredSource??string.Empty;
        string author=ProjectSessionAuthoringWorldPath(p,acr),snapshot=ProjectBaseWorldSnapshotPath(p,acr);if(string.IsNullOrWhiteSpace(author)||string.IsNullOrWhiteSpace(snapshot))return preferredSource??string.Empty;
        if(ProjectIsForeignSessionAuthoringPath(p,preferredSource))preferredSource=string.Empty;
        string RestoreLayoutSidecar()
        {
            // The disposable session workspace re-materializes per launch; the editor layout
            // (card placements) must be restored from the .RE itself.
            try{if(p.WorldLayouts.TryGetValue(acr,out string layoutJson)&&!string.IsNullOrWhiteSpace(layoutJson)){string sidecar=author+".rve-world-layout.json";File.WriteAllText(sidecar,layoutJson,new UTF8Encoding(false));}}catch(Exception ex){Log("PROJECT official-region layout restore failed "+acr+": "+ex.Message);}
            return author;
        }
        try
        {
            string downpourPolicy=Path.Combine(Path.GetDirectoryName(author)??ProjectWorkingFolder(p),".downpour-base-v1");
            if(WorldDownpourRegionAcronyms.Contains(acr)&&!File.Exists(downpourPolicy))
            {
                // Invalidate authoring caches produced by the older vanilla-base policy exactly once.
                // Project/mod files are untouched; only disposable .rex-authoring material is rebuilt.
                if(File.Exists(author))File.Delete(author);if(File.Exists(snapshot))File.Delete(snapshot);
            }
            if(File.Exists(author)&&File.Exists(snapshot))return RestoreLayoutSidecar();
            string baseWorld=ProjectResolveBaseGameWorldForImport(acr);
            if(!File.Exists(baseWorld)&&!WorldDownpourRegionAcronyms.Contains(acr))baseWorld=ProjectResolveEffectiveGameWorld(p,acr,preferredSource);
            if(!File.Exists(baseWorld))return preferredSource??string.Empty;
            var baseline=File.ReadAllLines(baseWorld).ToList();var effective=File.ReadAllLines(baseWorld).ToList();
            var directLayers=new List<string>();var patchLayers=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddLayer(string path)
            {
                if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;string full=Path.GetFullPath(path);if(ProjectIsForeignSessionAuthoringPath(p,full))return;if(!seen.Add(full))return;if(ProjectLooksLikeWorldPatch(full))patchLayers.Add(full);else directLayers.Add(full);
            }
            AddLayer(ProjectFindOwnedDirectWorldFile(p,acr));AddLayer(preferredSource);AddLayer(ProjectFindOwnedWorldPatchFile(p,acr));
            // 2026-11-12 [global]: the baseline is the diff anchor for the generated modify/world patch.
            // Project-owned direct world files contain the author's work; overlaying them on the baseline
            // would erase exactly the edits the patch must carry, so the game ends up resetting the
            // region toward vanilla. The baseline only carries the imported Open World patch; authored
            // content goes exclusively into the effective (authoring) view.
            string importedBackup=ProjectImportedWorldPatchBackupPath(p,acr);foreach(string layer in patchLayers)
            {
                string[] fullPatch=File.ReadAllLines(layer);var imported=ProjectPatchWithoutRexTail(fullPatch);ProjectWriteImportedPatchBaseline(importedBackup,imported);
                if(imported.Count>0)ProjectApplyGenericModifyPatch(baseline,imported,false);
                ProjectApplyGenericModifyPatch(effective,fullPatch,false);
            }
            foreach(string layer in directLayers)
            {
                string[] rows=File.ReadAllLines(layer);ProjectOverlayWorldFile(effective,rows);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(author)??ProjectWorkingFolder(p));Directory.CreateDirectory(Path.GetDirectoryName(snapshot)??ProjectWorkingFolder(p));
            // Snapshot is the mod state before REX-authored tail operations. Author is the full current
            // state, including REX edits from a previous editor session. This makes every save regenerate
            // one cumulative REX tail instead of chaining the same generated patch forever.
            File.WriteAllLines(snapshot,baseline,new UTF8Encoding(false));File.WriteAllLines(author,effective,new UTF8Encoding(false));
            if(WorldDownpourRegionAcronyms.Contains(acr))File.WriteAllText(downpourPolicy,Path.GetFullPath(baseWorld),new UTF8Encoding(false));
            Log($"PROJECT official-region view {acr}: base={baseWorld} direct={directLayers.Count} patches={patchLayers.Count} -> {author}");return RestoreLayoutSidecar();
        }
        catch(Exception ex){Log("PROJECT official-region view failed "+acr+": "+ex.Message);return preferredSource??string.Empty;}
    }

    private static string ProjectWorldEditorPathForSource(RexProject p,string source)
    {
        if(p==null||p.Kind!=RexProjectKind.World||string.IsNullOrWhiteSpace(source)||!File.Exists(source))return source??string.Empty;
        string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(source));if(!ProjectIsOfficialGameRegionAcronym(acr))return Path.GetFullPath(source);
        return ProjectEnsureOfficialRegionWorldView(p,acr,source);
    }

    private static string ProjectAuthoringWorldPath(RexProject p,string acronym)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant();
        if(p!=null&&p.Kind==RexProjectKind.World)
        {
            string external=ProjectFindExternalWorldFile(p,acronym);if(!string.IsNullOrWhiteSpace(external))return external;
        }
        return low.Length==0?string.Empty:Path.Combine(ProjectWorkingFolder(p),".rex-authoring","world",low,"world_"+low+".txt");
    }
    private static string ProjectBaseWorldSnapshotPath(RexProject p,string acronym)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant();
        return low.Length==0?string.Empty:Path.Combine(ProjectWorkingFolder(p),".rex-authoring","base-world",low,"world_"+low+".txt");
    }
    private static string ProjectWorldModifyPatchPath(RexProject p,string acronym)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant();
        return low.Length==0?string.Empty:Path.Combine(ProjectWritableRoot(p),"modify","world",low,"world_"+low+".txt");
    }
    private static string ProjectRuntimeRoomFolder(RexProject p,string acronym)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant();
        return low.Length==0?string.Empty:Path.Combine(ProjectWritableRoot(p),"world",low+"-rooms");
    }

    // Read-side room tree is independent from the writable runtime/export tree. Workshop projects
    // keep their installed mod as a read-only source, so World Editor must continue resolving the
    // original <mod>/world/<REGION>-rooms folder even though authored writes are redirected to the
    // local REX workspace. The writable workspace is still discovered from the authored world path.
    private static string ProjectRoomReadRoot(RexProject p,string acronym)
    {
        if(p==null)return string.Empty;
        string acr=ProjectNormalizeAcronym(acronym);
        try
        {
            string sourceWorld=FindCaseInsensitiveDirectory(p.Root,"world");
            if(!string.IsNullOrWhiteSpace(sourceWorld))
            {
                string sourceRooms=FindCaseInsensitiveDirectory(sourceWorld,acr+"-rooms");
                if(!string.IsNullOrWhiteSpace(sourceRooms)&&Directory.Exists(sourceRooms))return sourceRooms;
            }
        }
        catch{}
        if(!string.IsNullOrWhiteSpace(p.RoomFolder)&&Directory.Exists(p.RoomFolder))return p.RoomFolder;
        string runtime=ProjectRuntimeRoomFolder(p,acr);
        return Directory.Exists(runtime)?runtime:string.Empty;
    }


    // Existing-region map authoring is private too. Never let Map mode save into
    // RainWorld_Data/StreamingAssets or mergedmods. The authored copy keeps the exact vanilla/modded
    // file as its base snapshot and emits Rain World's native map [MERGE] format into modify/world.
    private static string ProjectMapStem(string sourceMapPath,string acronym)
    {
        string stem=Path.GetFileNameWithoutExtension(sourceMapPath??string.Empty);
        if(string.IsNullOrWhiteSpace(stem)||!stem.StartsWith("map_",StringComparison.OrdinalIgnoreCase))stem="map_"+ProjectNormalizeAcronym(acronym).ToLowerInvariant();
        return ProjectSafeSegment(stem,"map_"+ProjectNormalizeAcronym(acronym).ToLowerInvariant());
    }
    private static string ProjectAuthoringMapPath(RexProject p,string acronym,string sourceMapPath)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant(),stem=ProjectMapStem(sourceMapPath,acronym);
        return low.Length==0?string.Empty:Path.Combine(ProjectWorkingFolder(p),".rex-authoring","map",low,stem+".txt");
    }
    private static string ProjectBaseMapSnapshotPath(RexProject p,string acronym,string sourceMapPath)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant(),stem=ProjectMapStem(sourceMapPath,acronym);
        return low.Length==0?string.Empty:Path.Combine(ProjectWorkingFolder(p),".rex-authoring","base-map",low,stem+".txt");
    }
    private static string ProjectBaseMapSnapshotPngPath(RexProject p,string acronym,string sourceMapPath)
    {
        string txt=ProjectBaseMapSnapshotPath(p,acronym,sourceMapPath);return string.IsNullOrWhiteSpace(txt)?string.Empty:Path.ChangeExtension(txt,".png");
    }

    private static Dictionary<string,string> ProjectMapRoomRows(IEnumerable<string> lines)
    {
        var rows=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(lines==null)return rows;
        foreach(string raw in lines)
        {
            string name=ProjectMapRoomName(raw);
            if(name.Length>0)rows[name]=raw;
        }
        return rows;
    }

    private static string ProjectLastGeneratedMapImagePath(string patchPath)
    {
        if(string.IsNullOrWhiteSpace(patchPath)||!File.Exists(patchPath))return string.Empty;
        try
        {
            string image=string.Empty;bool inRexTail=false;
            var all=File.ReadAllLines(patchPath).ToList();
            bool hasSeparator=all.Any(x=>(x??string.Empty).Trim().StartsWith("// REX map edits layered after the map patch",StringComparison.OrdinalIgnoreCase));
            string lastLine=all.Select(x=>(x??string.Empty).Trim()).LastOrDefault(x=>x.Length>0)??string.Empty;
            if(!hasSeparator&&(lastLine.Equals("// REX generated patch",StringComparison.OrdinalIgnoreCase)||all.Any(x=>(x??string.Empty).Trim().StartsWith("// REX exact diff",StringComparison.OrdinalIgnoreCase))))inRexTail=true;
            foreach(string raw in all)
            {
                string t=(raw??string.Empty).Trim();
                if(t.StartsWith("// Generated by Rain Editor Xtreme",StringComparison.OrdinalIgnoreCase)
                    ||t.StartsWith("// REX map edits layered after the map patch",StringComparison.OrdinalIgnoreCase))
                {
                    inRexTail=true;continue;
                }
                if(!inRexTail)continue;
                if(t.StartsWith("[IMAGE]",StringComparison.OrdinalIgnoreCase))image=t["[IMAGE]".Length..].Trim();
                else if(t.StartsWith("I: ",StringComparison.OrdinalIgnoreCase))image=t[3..].Trim();
            }
            if(image.Length==0)return string.Empty;if(!image.EndsWith(".png",StringComparison.OrdinalIgnoreCase))image+=".png";
            string path=Path.Combine(Path.GetDirectoryName(patchPath)??string.Empty,image);return File.Exists(path)?path:string.Empty;
        }
        catch{return string.Empty;}
    }

    private static string ProjectMapMergeImageStem(string authoringMap,string acronym)
    {
        // MapMerger image names are game assets. They must remain exactly map_<ACRONYM>[ -timeline ]
        // with no REX-specific suffix; any temporary identity belongs only under .rex-authoring.
        return ProjectMapStem(authoringMap,acronym).ToLowerInvariant();
    }

    private static string ProjectMapMergeImagePath(RexProject p,string acronym,string authoringMap)
    {
        string patch=ProjectMapModifyPatchPath(p,acronym,authoringMap);return string.IsNullOrWhiteSpace(patch)?string.Empty:Path.Combine(Path.GetDirectoryName(patch)??ProjectWritableRoot(p),ProjectMapMergeImageStem(authoringMap,acronym)+".png");
    }
    private static string ProjectMapModifyPatchPath(RexProject p,string acronym,string sourceMapPath)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant(),stem=ProjectMapStem(sourceMapPath,acronym);
        return low.Length==0?string.Empty:Path.Combine(ProjectWritableRoot(p),"modify","world",low,stem+".txt");
    }
    private static string ProjectImportedMapPatchBackupPath(RexProject p,string acronym,string sourceMapPath)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant(),stem=ProjectMapStem(sourceMapPath,acronym);
        return p==null||low.Length==0?string.Empty:Path.Combine(ProjectWorkingFolder(p),".rex-authoring","imported-map-patches",low,stem+".txt");
    }
    private static string ProjectImportedMapImageBackupPath(RexProject p,string acronym,string sourceMapPath)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant(),stem=ProjectMapStem(sourceMapPath,acronym);
        return p==null||low.Length==0?string.Empty:Path.Combine(ProjectWorkingFolder(p),".rex-authoring","imported-map-images",low,stem+".png");
    }

    private static string ProjectFindOwnedMapFile(RexProject p,string acronym,string timeline,bool modify)
    {
        if(p==null)return string.Empty;string acr=ProjectNormalizeAcronym(acronym);if(acr.Length==0)return string.Empty;
        string Probe(string root)
        {
            try
            {
                string baseDir=root;if(modify){string md=FindCaseInsensitiveDirectory(baseDir,"modify");if(string.IsNullOrWhiteSpace(md))return string.Empty;baseDir=md;}
                string world=FindCaseInsensitiveDirectory(baseDir,"world");if(string.IsNullOrWhiteSpace(world))return string.Empty;
                string region=FindCaseInsensitiveDirectory(world,acr);if(string.IsNullOrWhiteSpace(region))return string.Empty;
                string specific=WorldResolveMapConfigInRegionDirectory(region,acr,timeline,true);if(!string.IsNullOrWhiteSpace(specific))return specific;
                return WorldResolveMapConfigInRegionDirectory(region,acr,timeline,false);
            }
            catch{return string.Empty;}
        }
        string writable=Probe(ProjectWritableRoot(p));if(!string.IsNullOrWhiteSpace(writable))return writable;return Probe(p.Root);
    }

    private static string ProjectResolveBaseMapForRegion(string acronym,string timeline)
    {
        string baseWorld=ProjectResolveBaseGameWorldForImport(acronym);return File.Exists(baseWorld)?WorldResolveMapConfigPath(baseWorld,ProjectNormalizeAcronym(acronym),timeline):string.Empty;
    }

    private static string ProjectEnsureExistingRegionMapWorkspace(RexProject p,string acronym,string sourceMapPath,string timeline="")
    {
        if(p==null||p.Kind!=RexProjectKind.World||!ProjectIsOfficialGameRegionAcronym(acronym))return sourceMapPath??string.Empty;
        string acr=ProjectNormalizeAcronym(acronym);if(string.IsNullOrWhiteSpace(timeline)&&!string.IsNullOrWhiteSpace(sourceMapPath))
        {
            string stem=Path.GetFileNameWithoutExtension(sourceMapPath)??string.Empty;int dash=stem.IndexOf('-');if(dash>0&&dash+1<stem.Length)timeline=stem[(dash+1)..];
        }
        string direct=ProjectFindOwnedMapFile(p,acr,timeline,false),modify=ProjectFindOwnedMapFile(p,acr,timeline,true),baseMap=ProjectResolveBaseMapForRegion(acr,timeline);
        string seed=!string.IsNullOrWhiteSpace(modify)?modify:!string.IsNullOrWhiteSpace(direct)?direct:!string.IsNullOrWhiteSpace(sourceMapPath)?sourceMapPath:baseMap;
        if(string.IsNullOrWhiteSpace(seed))return sourceMapPath??string.Empty;
        string author=ProjectAuthoringMapPath(p,acr,seed),snapshot=ProjectBaseMapSnapshotPath(p,acr,seed);if(string.IsNullOrWhiteSpace(author))return sourceMapPath??string.Empty;
        try
        {
            string downpourPolicy=Path.Combine(Path.GetDirectoryName(author)??ProjectWorkingFolder(p),".downpour-base-v1");
            if(WorldDownpourRegionAcronyms.Contains(acr)&&!File.Exists(downpourPolicy))
            {
                if(File.Exists(author))File.Delete(author);if(File.Exists(snapshot))File.Delete(snapshot);
                string oldAuthorPng=Path.ChangeExtension(author,".png"),oldSnapshotPng=ProjectBaseMapSnapshotPngPath(p,acr,seed);
                if(File.Exists(oldAuthorPng))File.Delete(oldAuthorPng);if(File.Exists(oldSnapshotPng))File.Delete(oldSnapshotPng);
            }
            if(File.Exists(author)&&File.Exists(snapshot))return author;
            string baselineSource=File.Exists(baseMap)?baseMap:File.Exists(direct)?direct:File.Exists(sourceMapPath)?sourceMapPath:string.Empty;if(!File.Exists(baselineSource))return sourceMapPath??string.Empty;
            var baseline=File.ReadAllLines(baselineSource).ToList();var effective=File.ReadAllLines(baselineSource).ToList();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string modifyFull=string.Empty;try{if(File.Exists(modify))modifyFull=Path.GetFullPath(modify);}catch{}
            void ApplyNormalLayer(string path)
            {
                if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;string full=Path.GetFullPath(path);
                if((modifyFull.Length>0&&full.Equals(modifyFull,StringComparison.OrdinalIgnoreCase))||!seen.Add(full)||full.Equals(Path.GetFullPath(baselineSource),StringComparison.OrdinalIgnoreCase))return;
                string[] rows=File.ReadAllLines(full);bool patch=ProjectLooksLikeWorldPatch(full);
                if(patch){ProjectApplyGenericModifyPatch(baseline,rows,true);ProjectApplyGenericModifyPatch(effective,rows,true);}
                else{ProjectOverlayMapFile(baseline,rows);ProjectOverlayMapFile(effective,rows);}
            }
            ApplyNormalLayer(direct);ApplyNormalLayer(sourceMapPath);
            if(File.Exists(modify))
            {
                string[] fullPatch=File.ReadAllLines(modify);var imported=ProjectPatchWithoutRexTail(fullPatch);string backup=ProjectImportedMapPatchBackupPath(p,acr,seed);ProjectWriteImportedPatchBaseline(backup,imported);
                if(imported.Count>0)
                {
                    // Once REX starts writing the game-valid map_<ACRONYM>.png name it can collide
                    // with an image owned by the imported mod patch. Preserve that original image in
                    // the private authoring area so reverting REX map edits can restore it exactly.
                    string normalImage=ProjectMapMergeImagePath(p,acr,seed),generatedBefore=ProjectLastGeneratedMapImagePath(modify),imageBackup=ProjectImportedMapImageBackupPath(p,acr,seed);
                    bool normalWasGenerated=false;try{normalWasGenerated=File.Exists(generatedBefore)&&Path.GetFullPath(generatedBefore).Equals(Path.GetFullPath(normalImage),StringComparison.OrdinalIgnoreCase);}catch{}
                    if(File.Exists(normalImage)&&!normalWasGenerated&&!File.Exists(imageBackup))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(imageBackup)??ProjectWorkingFolder(p));File.Copy(normalImage,imageBackup,true);
                    }
                    ProjectApplyGenericModifyPatch(baseline,imported,true);
                }
                ProjectApplyGenericModifyPatch(effective,fullPatch,true);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(author)??ProjectWorkingFolder(p));Directory.CreateDirectory(Path.GetDirectoryName(snapshot)??ProjectWorkingFolder(p));
            // Keep an imported/mod baseline separate from the full effective state. On a later REX
            // session this regenerates one cumulative map tail instead of chaining old REX [MERGE]
            // blocks that all point at the same game-facing map_<ACRONYM>.png.
            File.WriteAllLines(snapshot,baseline,new UTF8Encoding(false));File.WriteAllLines(author,effective,new UTF8Encoding(false));

            string mergedSource=string.Empty;
            try
            {
                string normalized=(sourceMapPath??string.Empty).Replace('\\','/');
                if(normalized.IndexOf("/mergedmods/",StringComparison.OrdinalIgnoreCase)>=0)mergedSource=sourceMapPath;
            }
            catch{}
            bool SamePath(string a,string b)
            {
                if(string.IsNullOrWhiteSpace(a)||string.IsNullOrWhiteSpace(b))return false;try{return Path.GetFullPath(a).Equals(Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);}catch{return false;}
            }
            string FullPng(params string[] candidates)
            {
                foreach(string candidate in candidates)
                {
                    if(string.IsNullOrWhiteSpace(candidate))continue;string f=Path.ChangeExtension(candidate,".png");if(File.Exists(f))return f;
                }
                return string.Empty;
            }

            // A direct world/<region>/map file is a full replacement asset; a modify/world map PNG
            // may be only a MapMerger graft. A REX-generated tail is detected explicitly so its full
            // map_<ACRONYM>.png can be reopened without mistaking an unrelated imported graft for it.
            string generatedPng=ProjectLastGeneratedMapImagePath(modify);
            string normalSource=SamePath(sourceMapPath,modify)?string.Empty:sourceMapPath;
            string commonPng=FullPng(mergedSource,direct,normalSource,baseMap,modify);
            string authorPngSource=File.Exists(generatedPng)?generatedPng:commonPng;
            string snapshotPngSource=File.Exists(generatedPng)?FullPng(direct,normalSource,baseMap):commonPng;
            if(string.IsNullOrWhiteSpace(snapshotPngSource))snapshotPngSource=commonPng;
            string authorPng=Path.ChangeExtension(author,".png"),snapshotPng=ProjectBaseMapSnapshotPngPath(p,acr,seed);
            if(File.Exists(authorPngSource))File.Copy(authorPngSource,authorPng,true);
            if(File.Exists(snapshotPngSource)){Directory.CreateDirectory(Path.GetDirectoryName(snapshotPng)??ProjectWorkingFolder(p));File.Copy(snapshotPngSource,snapshotPng,true);}
            string meta=string.Empty;foreach(string candidate in new[]{mergedSource,direct,normalSource,baseMap}){if(string.IsNullOrWhiteSpace(candidate))continue;string f=ProjectMapImageMetaForMap(candidate);if(File.Exists(f)){meta=f;break;}}
            if(File.Exists(meta))File.Copy(meta,Path.Combine(Path.GetDirectoryName(author)??ProjectWorkingFolder(p),Path.GetFileName(meta)),true);
            if(WorldDownpourRegionAcronyms.Contains(acr))File.WriteAllText(downpourPolicy,Path.GetFullPath(baselineSource),new UTF8Encoding(false));
            Log($"PROJECT existing-region map view {acr} timeline={timeline} base={baseMap} direct={direct} modify={modify} -> {author}");return author;
        }
        catch(Exception ex){Log("PROJECT map workspace failed: "+ex.Message);return sourceMapPath??string.Empty;}
    }

    private static string ProjectResolveProjectMapForEditor(RexProject p,string editorWorldPath,string region,string timeline)
    {
        string sourceWorld=ProjectWorldSourceForEditorPath(p,editorWorldPath);string resolved=WorldResolveMapConfigPath(sourceWorld,region,timeline);
        if(p!=null&&p.Kind==RexProjectKind.World&&ProjectIsOfficialGameRegionAcronym(region))return ProjectEnsureExistingRegionMapWorkspace(p,region,resolved,timeline);
        return resolved;
    }

    private static string ProjectMapConnectionKey(string raw)
    {
        try
        {
            string line=raw??string.Empty;int ci=line.IndexOf("//",StringComparison.Ordinal);if(ci>=0)line=line[..ci];int colon=line.IndexOf(':');if(colon<=0||!line[..colon].Trim().Equals("Connection",StringComparison.OrdinalIgnoreCase))return string.Empty;
            string[] p=line[(colon+1)..].Split(',');if(p.Length<2)return string.Empty;string a=p[0].Trim(),b=p[1].Trim();
            return string.Compare(a,b,StringComparison.OrdinalIgnoreCase)<=0?a.ToUpperInvariant()+"|"+b.ToUpperInvariant():b.ToUpperInvariant()+"|"+a.ToUpperInvariant();
        }catch{return string.Empty;}
    }

    private static void ProjectSyncExistingRegionMapPatch(RexProject p,string authoringMap)
    {
        if(p==null||p.Kind!=RexProjectKind.World||string.IsNullOrWhiteSpace(authoringMap)||!File.Exists(authoringMap))return;
        string acr=ProjectNormalizeAcronym(worldRegion);if(acr.Length==0)acr=ProjectNormalizeAcronym(p.Acronym);
        if(!ProjectIsOfficialGameRegionAcronym(acr))return;
        try
        {
            string snapshot=ProjectBaseMapSnapshotPath(p,acr,authoringMap);if(!File.Exists(snapshot))return;
            string patch=ProjectMapModifyPatchPath(p,acr,authoringMap);var baseLines=File.ReadAllLines(snapshot);var authoredLines=File.ReadAllLines(authoringMap);
            var baseRooms=ProjectMapRoomRows(baseLines);var authoredRooms=ProjectMapRoomRows(authoredLines);
            var baseCon=baseLines.Select(x=>(Raw:x,Key:ProjectMapConnectionKey(x))).Where(x=>x.Key.Length>0).GroupBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First().Raw,StringComparer.OrdinalIgnoreCase);
            var authoredCon=authoredLines.Select(x=>(Raw:x,Key:ProjectMapConnectionKey(x))).Where(x=>x.Key.Length>0).GroupBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First().Raw,StringComparer.OrdinalIgnoreCase);

            bool roomChanged=authoredRooms.Count!=baseRooms.Count||authoredRooms.Any(kv=>!baseRooms.TryGetValue(kv.Key,out string b)||!b.Trim().Equals(kv.Value.Trim(),StringComparison.Ordinal));
            bool connectionChanged=authoredCon.Count!=baseCon.Count||authoredCon.Any(kv=>!baseCon.TryGetValue(kv.Key,out string b)||!b.Trim().Equals(kv.Value.Trim(),StringComparison.Ordinal));
            var exact=new List<string>();
            foreach(var kv in baseRooms)if(!authoredRooms.ContainsKey(kv.Key)){exact.Add("[FINDLINE]"+kv.Value.Trim());exact.Add("[REPLACE_1]");}
            foreach(var kv in baseCon)if(!authoredCon.ContainsKey(kv.Key)){exact.Add("[FINDLINE]"+kv.Value.Trim());exact.Add("[REPLACE_1]");}

            string authoredPng=Path.ChangeExtension(authoringMap,".png"),snapshotPng=ProjectBaseMapSnapshotPngPath(p,acr,authoringMap);
            bool imageChanged=File.Exists(authoredPng)&&(!File.Exists(snapshotPng)||!ProjectFileBytesEqual(authoredPng,snapshotPng));
            string mergeImage=ProjectMapMergeImagePath(p,acr,authoringMap),mergeImageStem=ProjectMapMergeImageStem(authoringMap,acr);
            string legacyRexImage=Path.Combine(Path.GetDirectoryName(mergeImage)??ProjectWritableRoot(p),mergeImageStem+"_rex.png");
            var outLines=new List<string>();

            bool wantMerge=roomChanged||connectionChanged||imageChanged;
            if(wantMerge&&authoredRooms.Count>0)
            {
                // MapMerger uses the merge section's room bounds to decide where its PNG begins. Since
                // REX saves a COMPLETE packed map image (not a tiny local graft), feed every authored
                // room row into this section so BottomLeftLocator resolves to the exact DevTools frame.
                // A moved reference room creates a non-zero MapMerger offset; pre-shift every room row
                // by that same delta so RemoveOffset() writes the user's authored coordinates back.
                string anchorName=authoredRooms.Keys.FirstOrDefault(k=>baseRooms.ContainsKey(k));
                if(!string.IsNullOrWhiteSpace(anchorName)&&WorldTryParseMapEntry(baseRooms[anchorName].Trim(),out var baseAnchor)&&WorldTryParseMapEntry(authoredRooms[anchorName].Trim(),out var authoredAnchor))
                {
                    float offsetX=authoredAnchor.CanonPos.X-baseAnchor.CanonPos.X,offsetY=authoredAnchor.CanonPos.Y-baseAnchor.CanonPos.Y;
                    outLines.Add("[MERGE]");outLines.Add("[REFERENCE]"+authoredRooms[anchorName].Trim());
                    if(File.Exists(authoredPng))outLines.Add("[IMAGE]"+mergeImageStem);
                    foreach(var kv in authoredRooms.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))outLines.Add(ProjectMapRoomShiftCanon(kv.Value,-offsetX,-offsetY));
                    foreach(var kv in authoredCon.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))outLines.Add(kv.Value);
                    outLines.Add("[ENDMERGE]");
                    if(File.Exists(authoredPng)){Directory.CreateDirectory(Path.GetDirectoryName(mergeImage)??ProjectWritableRoot(p));File.Copy(authoredPng,mergeImage,true);}
                }
                else wantMerge=false;
            }
            outLines.AddRange(exact);
            string importedPatch=ProjectImportedMapPatchBackupPath(p,acr,authoringMap),importedImage=ProjectImportedMapImageBackupPath(p,acr,authoringMap);
            bool hasImportedPatch=File.Exists(importedPatch),meaningful=outLines.Count>0;
            Directory.CreateDirectory(Path.GetDirectoryName(patch)??ProjectWritableRoot(p));
            if(!meaningful)
            {
                if(hasImportedPatch)
                {
                    File.Copy(importedPatch,patch,true);
                    if(File.Exists(importedImage))File.Copy(importedImage,mergeImage,true);
                    else if(File.Exists(mergeImage))File.Delete(mergeImage);
                }
                else
                {
                    if(File.Exists(patch))File.Delete(patch);
                    if(File.Exists(mergeImage))File.Delete(mergeImage);
                }
                if(!legacyRexImage.Equals(mergeImage,StringComparison.OrdinalIgnoreCase)&&File.Exists(legacyRexImage))File.Delete(legacyRexImage);
                return;
            }
            outLines.Add("// REX generated patch");
            if(hasImportedPatch)
            {
                var combined=new List<string>(File.ReadAllLines(importedPatch));if(combined.Count>0&&combined[^1].Length>0)combined.Add(string.Empty);
                combined.Add("// REX map edits layered after the map patch present when the project view opened.");combined.AddRange(outLines);outLines=combined;
            }
            File.WriteAllLines(patch,outLines,new UTF8Encoding(false));
            if(!legacyRexImage.Equals(mergeImage,StringComparison.OrdinalIgnoreCase)&&File.Exists(legacyRexImage))File.Delete(legacyRexImage);
        }
        catch(Exception ex){Log("PROJECT existing-region map patch sync failed: "+ex.Message);}
    }

    private static bool ProjectFileBytesEqual(string a,string b)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(a)||string.IsNullOrWhiteSpace(b)||!File.Exists(a)||!File.Exists(b))return false;
            var ia=new FileInfo(a);var ib=new FileInfo(b);if(ia.Length!=ib.Length)return false;
            using var sa=File.OpenRead(a);using var sb=File.OpenRead(b);return SHA256.HashData(sa).SequenceEqual(SHA256.HashData(sb));
        }
        catch{return false;}
    }

    private static string ProjectResolveEffectiveGameWorld(RexProject p,string acronym,string legacyProjectWorld="")
    {
        string acr=ProjectNormalizeAcronym(acronym);if(acr.Length==0)return string.Empty;string low=acr.ToLowerInvariant();
        try
        {
            string rw=!string.IsNullOrWhiteSpace(p?.RainWorldRoot)?p.RainWorldRoot:(core?.ImGuiGetRainWorldRoot()??string.Empty);
            string sa=string.IsNullOrWhiteSpace(rw)?string.Empty:Path.Combine(rw,"RainWorld_Data","StreamingAssets");
            if(Directory.Exists(sa))
            {
                // This is the closest external equivalent of AssetManager.ResolveFilePath: use the
                // already-merged active world when available. During migration ignore it if it is
                // byte-identical to REX's old direct override, otherwise we would snapshot our own bug.
                string merged=FindCaseInsensitiveDirectory(sa,"mergedmods");
                if(!string.IsNullOrWhiteSpace(merged))
                {
                    string mw=FindCaseInsensitiveDirectory(merged,"world"),rd=FindCaseInsensitiveDirectory(mw,acr);
                    string f=string.IsNullOrWhiteSpace(rd)?string.Empty:FindCaseInsensitiveFile(rd,"world_"+acr+".txt");
                    if(File.Exists(f)&&!ProjectFileBytesEqual(f,legacyProjectWorld))return Path.GetFullPath(f);
                }
                string world=FindCaseInsensitiveDirectory(sa,"world"),baseDir=FindCaseInsensitiveDirectory(world,acr);
                string baseFile=string.IsNullOrWhiteSpace(baseDir)?string.Empty:FindCaseInsensitiveFile(baseDir,"world_"+acr+".txt");
                if(File.Exists(baseFile)&&!ProjectFileBytesEqual(baseFile,legacyProjectWorld))return Path.GetFullPath(baseFile);
                string watcherDir=FindCaseInsensitiveDirectory(Path.Combine(sa,"mods","watcher","world"),acr);
                string watcherFile=string.IsNullOrWhiteSpace(watcherDir)?string.Empty:FindCaseInsensitiveFile(watcherDir,"world_"+acr+".txt");
                if(File.Exists(watcherFile)&&!ProjectFileBytesEqual(watcherFile,legacyProjectWorld))return Path.GetFullPath(watcherFile);
            }
        }
        catch{}
        try
        {
            string bundled=WorldBundledWorldRoot();if(!string.IsNullOrWhiteSpace(bundled))
            {
                string down=Path.Combine(bundled,"Downpour"),f=FindCaseInsensitiveFile(down,"world_"+low+".txt");
                if(File.Exists(f))return Path.GetFullPath(f);
                f=FindCaseInsensitiveFile(Path.Combine(bundled,"Watcher"),"world_"+low+".txt");
                if(File.Exists(f))return Path.GetFullPath(f);
                f=FindCaseInsensitiveFile(bundled,"world_"+low+".txt");if(File.Exists(f))return Path.GetFullPath(f);
            }
        }
        catch{}
        return string.Empty;
    }

    private static string ProjectWorldMarker(string raw)
    {
        string s=raw??string.Empty;int ci=s.IndexOf("//",StringComparison.Ordinal);if(ci>=0)s=s[..ci];
        return s.Trim().Replace(" ",string.Empty).Replace("\t",string.Empty).ToUpperInvariant();
    }

    private static bool ProjectFindWorldSection(IReadOnlyList<string> lines,string startMarker,string endMarker,out int start,out int end)
    {
        start=end=-1;if(lines==null)return false;
        for(int i=0;i<lines.Count;i++)
        {
            string m=ProjectWorldMarker(lines[i]);if(start<0&&m==startMarker){start=i;continue;}
            if(start>=0&&m==endMarker){end=i;return true;}
        }
        return false;
    }

    private static string ProjectWorldRowName(string raw)
    {
        string code=raw??string.Empty;int ci=code.IndexOf("//",StringComparison.Ordinal);if(ci>=0)code=code[..ci];code=code.Trim();
        if(code.Length==0)return string.Empty;try{WorldTakePreprocessorPrefix(ref code,out _);}catch{}
        int colon=code.IndexOf(':');return colon>0?code[..colon].Trim():string.Empty;
    }

    private static List<string> ProjectWorldSectionBody(IReadOnlyList<string> lines,string startMarker,string endMarker)
    {
        if(!ProjectFindWorldSection(lines,startMarker,endMarker,out int s,out int e))return new List<string>();
        return lines.Skip(s+1).Take(e-s-1).ToList();
    }

    private static void ProjectOverlayLegacyRoomRows(string baseWorld,string legacyWorld,string destination)
    {
        File.Copy(baseWorld,destination,true);if(!File.Exists(legacyWorld))return;
        try
        {
            var dst=File.ReadAllLines(destination).ToList();var old=File.ReadAllLines(legacyWorld).ToList();
            var oldRows=ProjectWorldSectionBody(old,"ROOMS","ENDROOMS").Where(x=>!string.IsNullOrWhiteSpace(ProjectWorldRowName(x))).ToList();
            if(oldRows.Count==0)return;
            if(!ProjectFindWorldSection(dst,"ROOMS","ENDROOMS",out int ds,out int de))return;
            foreach(string row in oldRows)
            {
                string name=ProjectWorldRowName(row);int found=-1;
                for(int i=ds+1;i<de;i++)if(ProjectWorldRowName(dst[i]).Equals(name,StringComparison.OrdinalIgnoreCase)){found=i;break;}
                if(found>=0)dst[found]=row;else{dst.Insert(de,row);de++;}
            }
            File.WriteAllLines(destination,dst,new UTF8Encoding(false));
        }
        catch(Exception ex){Log("PROJECT legacy world room overlay failed: "+ex.Message);}
    }

    private static void ProjectRemoveLegacyRegionAdd(RexProject p,string acronym)
    {
        try
        {
            string path=Path.Combine(ProjectWritableRoot(p),"modify","world","regions.txt");if(!File.Exists(path))return;string token="[ADD]"+ProjectNormalizeAcronym(acronym);
            var keep=File.ReadAllLines(path).Where(x=>!x.Trim().Equals(token,StringComparison.OrdinalIgnoreCase)).ToList();
            if(keep.Any(x=>!string.IsNullOrWhiteSpace(x)))File.WriteAllLines(path,keep,new UTF8Encoding(false));else File.Delete(path);
        }
        catch(Exception ex){Log("PROJECT stale regions.txt cleanup failed: "+ex.Message);}
    }

    private static string ProjectEnsureExistingRegionWorkspace(RexProject p,string acronym,bool primary)
    {
        if(p==null||p.Kind!=RexProjectKind.World)return string.Empty;string acr=ProjectNormalizeAcronym(acronym);if(acr.Length==0)return string.Empty;
        string external=ProjectRecordedWorldSource(p,acr,primary?p.WorldFile:string.Empty);
        if(!string.IsNullOrWhiteSpace(external)){if(primary)p.WorldFile=external;else p.ProjectWorlds[acr]=external;}
        if(!ProjectIsOfficialGameRegionAcronym(acr))return external;
        string author=ProjectEnsureOfficialRegionWorldView(p,acr,external);if(string.IsNullOrWhiteSpace(author))return external;
        if(primary)
        {
            p.WorldBaseFile=ProjectBaseWorldSnapshotPath(p,acr);p.WorldPatchFile=ProjectWorldModifyPatchPath(p,acr);p.RegionsPatchFile=Path.Combine(ProjectWritableRoot(p),"modify","world","regions.txt");ProjectRemoveLegacyRegionAdd(p,acr);
        }
        return author;
    }

    private static string ProjectCurrentOrPrimaryAuthoringWorld(RexProject p)
    {
        if(p==null||p.Kind!=RexProjectKind.World)return string.Empty;
        try
        {
            if(!string.IsNullOrWhiteSpace(worldFilePath)&&File.Exists(worldFilePath))
            {
                if(ProjectIsSessionWorldView(p,worldFilePath,out _))return Path.GetFullPath(worldFilePath);
                string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(worldFilePath));
                if(ProjectPathInside(p.Root,worldFilePath)&&ProjectIsOfficialGameRegionAcronym(acr))return ProjectEnsureExistingRegionWorkspace(p,acr,acr.Equals(ProjectNormalizeAcronym(p.Acronym),StringComparison.OrdinalIgnoreCase));
                if(ProjectPathInside(p.Root,worldFilePath))return Path.GetFullPath(worldFilePath);
            }
        }
        catch{}
        string canonical=ProjectCanonicalWorldPath(p);return ProjectWorldEditorPathForSource(p,canonical);
    }

    // 0.3.631: existing ROOMS rows are always exact replacements when changed. Rain World's
    // MergeWorldFiles fills DISCONNECTED slots opportunistically, so an additive merge can move a
    // connection to another door index. Pure insertion of an entirely new room may still use MERGE.
    // 0.3.502: use Rain World's semantic [MERGE] path for pure additions, but keep exact
    // FINDLINE/REPLACE operations for removals/replacements. MergeWorldFiles is intentionally
    // additive for existing room connections, so using it for a deletion would resurrect data the
    // author explicitly removed. The hybrid keeps mod compatibility without losing edit fidelity.
    private static void ProjectEmitWorldSectionHybridPatch(List<string> exactLines,Dictionary<string,List<string>> mergeSections,IReadOnlyList<string> baseLines,IReadOnlyList<string> authoredLines,string startMarker,string endMarker,string outputStartMarker,string outputEndMarker)
    {
        bool bp=ProjectFindWorldSection(baseLines,startMarker,endMarker,out int bs,out int be),ap=ProjectFindWorldSection(authoredLines,startMarker,endMarker,out int ass,out int ae);
        if(!ap)return;
        var authoredBody=authoredLines.Skip(ass+1).Take(ae-ass-1).Where(x=>!string.IsNullOrWhiteSpace(x)).ToList();
        if(!bp)
        {
            if(authoredBody.Count>0)mergeSections[outputStartMarker]=new List<string>(authoredBody);
            return;
        }
        var baseBody=baseLines.Skip(bs+1).Take(be-bs-1).Where(x=>!string.IsNullOrWhiteSpace(x)).ToList();
        if(baseBody.SequenceEqual(authoredBody,StringComparer.Ordinal))return;

        int n=baseBody.Count,m=authoredBody.Count;var lcs=new int[n+1,m+1];
        for(int i=n-1;i>=0;i--)for(int j=m-1;j>=0;j--)lcs[i,j]=baseBody[i].Equals(authoredBody[j],StringComparison.Ordinal)?1+lcs[i+1,j+1]:Math.Max(lcs[i+1,j],lcs[i,j+1]);
        exactLines.Add("// REX exact diff: "+outputStartMarker);
        int bi=0,ai=0;
        while(bi<n||ai<m)
        {
            if(bi<n&&ai<m&&baseBody[bi].Equals(authoredBody[ai],StringComparison.Ordinal)){bi++;ai++;continue;}
            int b0=bi,a0=ai;
            while(bi<n||ai<m)
            {
                if(bi<n&&ai<m&&baseBody[bi].Equals(authoredBody[ai],StringComparison.Ordinal))break;
                if(ai>=m){bi++;continue;}if(bi>=n){ai++;continue;}
                if(lcs[bi+1,ai]>=lcs[bi,ai+1])bi++;else ai++;
            }
            var dels=baseBody.Skip(b0).Take(bi-b0).ToList();var adds=authoredBody.Skip(a0).Take(ai-a0).ToList();
            // Pure insertion can use MergeWorldFiles only when it cannot touch an existing ROOMS
            // topology row. A new conditional/preprocessor variant with the same room name is NOT a
            // new room to ModManager: MergeWorldFiles would merge its connections by value and could
            // move them between door slots. Insert those variants exactly at their authored position.
            if(dels.Count==0&&adds.Count>0)
            {
                bool roomsSection=startMarker.Equals("ROOMS",StringComparison.OrdinalIgnoreCase);
                bool touchesExistingRoom=roomsSection&&adds.Any(row=>
                {
                    string name=ProjectWorldRowName(row);
                    return name.Length==0||baseBody.Any(baseRow=>ProjectWorldRowName(baseRow).Equals(name,StringComparison.OrdinalIgnoreCase));
                });
                if(!touchesExistingRoom)
                {
                    if(!mergeSections.TryGetValue(outputStartMarker,out var rows))mergeSections[outputStartMarker]=rows=new List<string>();
                    rows.AddRange(adds);continue;
                }
                string insertAnchor=bi<n?baseBody[bi]:baseLines[be];
                exactLines.Add("[FINDLINE]"+insertAnchor.Trim());
                exactLines.Add("[REPLACE_1]"+string.Join("\\n",adds.Concat(new[]{insertAnchor})));
                continue;
            }
            if(dels.Count==1&&adds.Count==1)
            {
                // Never MERGE a changed existing ROOMS row. ModManager.MergeWorldFiles does not
                // preserve the authored connection index: it may fill the first available
                // DISCONNECTED slot. Door index is runtime topology, so use an exact replacement.
                exactLines.Add("[FINDLINE]"+dels[0].Trim());exactLines.Add("[REPLACE_1]"+adds[0]);continue;
            }
            foreach(string row in dels)
            {
                string t=row.Trim();if(t.Length==0)continue;exactLines.Add("[FINDLINE]"+t);exactLines.Add("[REPLACE_1]");
            }
            if(adds.Count>0)
            {
                // A replacement chunk (delete + add) is not a safe semantic merge. Anchor the new
                // payload exactly so removals stay removed even though MergeWorldFiles is additive.
                string anchor=bi<n?baseBody[bi]:baseLines[be];string find=anchor.Trim();var payload=new List<string>(adds){anchor};
                exactLines.Add("[FINDLINE]"+find);exactLines.Add("[REPLACE_1]"+string.Join("\\n",payload));
            }
        }
        // Remove an empty diagnostic header when every actual delta became a semantic merge.
        if(exactLines.Count>0&&exactLines[^1].Equals("// REX exact diff: "+outputStartMarker,StringComparison.Ordinal))exactLines.RemoveAt(exactLines.Count-1);
    }

    private static void ProjectSyncExistingRegionWorldPatch(RexProject p,string authoringWorld="")
    {
        if(p==null||p.Kind!=RexProjectKind.World)return;
        try
        {
            string world=!string.IsNullOrWhiteSpace(authoringWorld)?authoringWorld:ProjectCurrentOrPrimaryAuthoringWorld(p);if(string.IsNullOrWhiteSpace(world)||!File.Exists(world))return;
            string directAcr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(world));
            if(ProjectPathInside(p.Root,world)&&ProjectIsOfficialGameRegionAcronym(directAcr))world=ProjectEnsureExistingRegionWorkspace(p,directAcr,directAcr.Equals(ProjectNormalizeAcronym(p.Acronym),StringComparison.OrdinalIgnoreCase));
            if(string.IsNullOrWhiteSpace(world)||!File.Exists(world))return;
            string acr=WorldAcronymFromWorldFile(world);if(!ProjectIsOfficialGameRegionAcronym(acr))return;
            string ensured=ProjectEnsureExistingRegionWorkspace(p,acr,acr.Equals(ProjectNormalizeAcronym(p.Acronym),StringComparison.OrdinalIgnoreCase));if(string.IsNullOrWhiteSpace(ensured))return;
            string snapshot=ProjectBaseWorldSnapshotPath(p,acr),patch=ProjectWorldModifyPatchPath(p,acr);if(!File.Exists(snapshot))return;
            var baseLines=File.ReadAllLines(snapshot);var authoredLines=File.ReadAllLines(world);
            var exactLines=new List<string>();var mergeSections=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
            ProjectEmitWorldSectionHybridPatch(exactLines,mergeSections,baseLines,authoredLines,"CONDITIONALLINKS","ENDCONDITIONALLINKS","CONDITIONAL LINKS","END CONDITIONAL LINKS");
            ProjectEmitWorldSectionHybridPatch(exactLines,mergeSections,baseLines,authoredLines,"ROOMS","ENDROOMS","ROOMS","END ROOMS");
            ProjectEmitWorldSectionHybridPatch(exactLines,mergeSections,baseLines,authoredLines,"CREATURES","ENDCREATURES","CREATURES","END CREATURES");
            ProjectEmitWorldSectionHybridPatch(exactLines,mergeSections,baseLines,authoredLines,"BATMIGRATIONBLOCKAGES","ENDBATMIGRATIONBLOCKAGES","BAT MIGRATION BLOCKAGES","END BAT MIGRATION BLOCKAGES");
            var outLines=new List<string>();
            if(mergeSections.Values.Any(v=>v.Count>0))
            {
                outLines.Add("[MERGE]");
                foreach(var sec in mergeSections)
                {
                    if(sec.Value.Count==0)continue;outLines.Add(sec.Key);outLines.AddRange(sec.Value);
                    string endMarker=sec.Key switch
                    {
                        "CONDITIONAL LINKS"=>"END CONDITIONAL LINKS","ROOMS"=>"END ROOMS","CREATURES"=>"END CREATURES","BAT MIGRATION BLOCKAGES"=>"END BAT MIGRATION BLOCKAGES",_=>"END "+sec.Key
                    };
                    outLines.Add(endMarker);
                }
                outLines.Add("[ENDMERGE]");
            }
            outLines.AddRange(exactLines);
            string importedPatch=ProjectImportedWorldPatchBackupPath(p,acr);
            bool hasImportedPatch=File.Exists(importedPatch),meaningful=outLines.Any();
            Directory.CreateDirectory(Path.GetDirectoryName(patch)??ProjectWritableRoot(p));
            if(!meaningful)
            {
                if(hasImportedPatch)File.Copy(importedPatch,patch,true);
                else if(File.Exists(patch))File.Delete(patch);
                return;
            }
            outLines.Add("// REX generated patch");
            if(hasImportedPatch)
            {
                var combined=new List<string>(File.ReadAllLines(importedPatch));
                if(combined.Count>0&&combined[^1].Length>0)combined.Add(string.Empty);
                combined.Add("// REX edits layered after the world patch imported by Open World.");
                combined.AddRange(outLines);outLines=combined;
            }
            File.WriteAllLines(patch,outLines,new UTF8Encoding(false));
            if(acr.Equals(ProjectNormalizeAcronym(p.Acronym),StringComparison.OrdinalIgnoreCase))p.WorldPatchFile=patch;
        }
        catch(Exception ex){Log("PROJECT existing-region patch sync failed: "+ex.Message);}
    }

    private static string ProjectWorldForRenderedRoom(RexProject p,string roomName,out string targetAcronym,string preferredAcronym="")
    {
        string fallback=string.IsNullOrWhiteSpace(preferredAcronym)?p?.Acronym??string.Empty:preferredAcronym;
        targetAcronym=ProjectRegionAcronymFromRoomName(roomName,fallback);
        if(ProjectIsOfficialGameRegionAcronym(targetAcronym))return ProjectEnsureExistingRegionWorkspace(p,targetAcronym,targetAcronym.Equals(ProjectNormalizeAcronym(p.Acronym),StringComparison.OrdinalIgnoreCase));
        return ProjectCanonicalWorldPath(p);
    }

    private static string ProjectRuntimeFolderForRenderedRoom(RexProject p,string roomName,string targetAcronym)
    {
        if(p==null)return string.Empty;if(p.Kind==RexProjectKind.Arena)return p.ArenaFolder;
        if((roomName??string.Empty).StartsWith("GATE_",StringComparison.OrdinalIgnoreCase))return ProjectCurrentGateFolder();
        if(ProjectIsOfficialGameRegionAcronym(targetAcronym))return ProjectRuntimeRoomFolder(p,targetAcronym);
        return p.RoomFolder;
    }

    private static string ProjectRelative(RexProject p,string path)
    {
        if(p==null||string.IsNullOrWhiteSpace(path))return string.Empty;
        try
        {
            string full=Path.GetFullPath(path);
            string projectRoot=ProjectWritableRoot(p);
            if(!string.IsNullOrWhiteSpace(projectRoot)&&ProjectPathInside(projectRoot,full))
                return "@project:"+Path.GetRelativePath(projectRoot,full).Replace('\\','/');
            if(!string.IsNullOrWhiteSpace(p.Root)&&ProjectPathInside(p.Root,full))
                return "@source:"+Path.GetRelativePath(p.Root,full).Replace('\\','/');
            return full;
        }
        catch{return path;}
    }

    private static string ProjectResolve(RexProject p,string value)
    {
        if(p==null||string.IsNullOrWhiteSpace(value))return string.Empty;
        try
        {
            if(value.StartsWith("@project:",StringComparison.OrdinalIgnoreCase))
                return Path.GetFullPath(Path.Combine(ProjectWritableRoot(p),value[9..].Replace('/',Path.DirectorySeparatorChar)));
            if(value.StartsWith("@source:",StringComparison.OrdinalIgnoreCase))
                return Path.GetFullPath(Path.Combine(p.Root,value[8..].Replace('/',Path.DirectorySeparatorChar)));
            return Path.IsPathRooted(value)?Path.GetFullPath(value):Path.GetFullPath(Path.Combine(p.Root,value.Replace('/',Path.DirectorySeparatorChar)));
        }
        catch{return value;}
    }

    private static bool ProjectIsSteamWorkshopPath(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return false;
        try
        {
            string full=Path.GetFullPath(path).Replace('/',Path.DirectorySeparatorChar);
            string marker=Path.DirectorySeparatorChar+"steamapps"+Path.DirectorySeparatorChar+"workshop"+Path.DirectorySeparatorChar+"content"+Path.DirectorySeparatorChar;
            return full.IndexOf(marker,StringComparison.OrdinalIgnoreCase)>=0;
        }
        catch{return false;}
    }

    private static bool ProjectIsSteamWorkshopManifest(string path)=>ProjectIsSteamWorkshopPath(path);

    private static string ProjectDetachedWorkshopManifestPath(string workshopManifest)
    {
        // 0.3.642: never create a hidden detached project. A project is exactly the .RE the user chose.
        return string.IsNullOrWhiteSpace(workshopManifest)?string.Empty:Path.GetFullPath(workshopManifest);
    }

    private static bool ProjectUsesWorkshopSource(RexProject p)
        =>p!=null&&ProjectIsSteamWorkshopPath(p.Root);

    private static string ProjectWorkshopWritableRoot(RexProject p)=>ProjectWorkingFolder(p);

    private static string ProjectWritableRoot(RexProject p)
    {
        // World projects are backed by the external mod tree. The .RE stores editor-only authoring
        // state/metadata, but world/map/runtime files are always read and written in p.Root. Arena
        // and non-world project scratch state can still use the disposable working folder.
        if(p==null)return string.Empty;
        if(p.Kind==RexProjectKind.World&&!string.IsNullOrWhiteSpace(p.Root))
        {
            try{return Path.GetFullPath(p.Root);}catch{return p.Root;}
        }
        return ProjectWorkingFolder(p);
    }

    private static bool ProjectPathInsideWorkshopSource(RexProject p,string path)
        =>p!=null&&p.Kind!=RexProjectKind.World&&ProjectUsesWorkshopSource(p)&&!string.IsNullOrWhiteSpace(path)&&ProjectPathInside(p.Root,path);

    // A .RE manifest (and its atomic .RE.tmp scratch file) is never a room TXT. Older project
    // states could persist one of these paths in Editor.LastLevel / LevelSources; opening it through
    // LevelDocument.Load makes the project manifest appear as bogus Geometry data. Treat those
    // references as invalid and fall back to the embedded room payload inside the .RE.
    private static bool ProjectIsManifestOrScratchLevelPath(RexProject p,string path)
    {
        if(p==null||string.IsNullOrWhiteSpace(path))return false;
        try
        {
            string full=Path.GetFullPath(path);
            string manifest=string.IsNullOrWhiteSpace(p.ProjectFile)?string.Empty:Path.GetFullPath(p.ProjectFile);
            if(manifest.Length>0&&(full.Equals(manifest,StringComparison.OrdinalIgnoreCase)||full.Equals(manifest+".tmp",StringComparison.OrdinalIgnoreCase)))return true;
            return full.EndsWith(".re.tmp",StringComparison.OrdinalIgnoreCase);
        }
        catch{return path.EndsWith(".re.tmp",StringComparison.OrdinalIgnoreCase);}
    }

    private static string ProjectEscape(string value)
    {
        string s=value??string.Empty;
        // Base64 room/light payloads contain none of our escape characters. Avoid three giant
        // Replace allocations for every embedded asset; only ordinary metadata that actually
        // contains a slash/newline enters the slow path.
        if(s.IndexOf('\\')<0&&s.IndexOf('\r')<0&&s.IndexOf('\n')<0)return s;
        return s.Replace("\\","\\\\").Replace("\r","\\r").Replace("\n","\\n");
    }

    private static string ProjectUnescape(string value)
    {
        string s=value??string.Empty;if(s.IndexOf('\\')<0)return s;
        var b=new StringBuilder(s.Length);
        for(int i=0;i<s.Length;i++)
        {
            if(s[i]!='\\'||i+1>=s.Length){b.Append(s[i]);continue;}
            char n=s[++i];
            if(n=='n')b.Append('\n');
            else if(n=='r')b.Append('\r');
            else if(n=='\\')b.Append('\\');
            else{b.Append('\\');b.Append(n);}
        }
        return b.ToString();
    }

    private static bool ProjectHasEmbeddedLevel(RexProject p,string roomName)
        => p!=null&&!string.IsNullOrWhiteSpace(roomName)&&(p.EmbeddedLevelText.ContainsKey(roomName)||p.LazyEmbeddedLevels.ContainsKey(roomName)||p.PendingEmbeddedLevelFiles.ContainsKey(roomName));
    private static bool ProjectHasEmbeddedLight(RexProject p,string roomName)
        => p!=null&&!string.IsNullOrWhiteSpace(roomName)&&(p.EmbeddedLightPng.ContainsKey(roomName)||p.LazyEmbeddedLights.ContainsKey(roomName)||p.PendingEmbeddedLightFiles.ContainsKey(roomName));
    private static bool ProjectHasEmbeddedSettings(RexProject p,string roomName)
        => p!=null&&!string.IsNullOrWhiteSpace(roomName)&&(p.EmbeddedSettingsText.ContainsKey(roomName)||p.LazyEmbeddedSettings.ContainsKey(roomName)||p.PendingEmbeddedSettingsFiles.ContainsKey(roomName));
    private static bool ProjectHasEmbeddedCampaignSettings(RexProject p,string key)
        => p!=null&&!string.IsNullOrWhiteSpace(key)&&(p.EmbeddedCampaignSettingsText.ContainsKey(key)||p.LazyEmbeddedCampaignSettings.ContainsKey(key)||p.PendingEmbeddedCampaignSettingsFiles.ContainsKey(key));

    private static IEnumerable<string> ProjectPayloadKeys(Dictionary<string,string> loaded,Dictionary<string,ProjectPayloadRef> lazy,Dictionary<string,string> pending)
        => loaded.Keys.Concat(lazy.Keys).Concat(pending.Keys).Distinct(StringComparer.OrdinalIgnoreCase);

    private static string ProjectReadPayloadValue(ProjectPayloadRef payload)
    {
        if(payload==null||payload.ValueLength<0||string.IsNullOrWhiteSpace(payload.SourceFile)||!File.Exists(payload.SourceFile))return string.Empty;
        try
        {
            byte[] bytes=new byte[payload.ValueLength];using var fs=new FileStream(payload.SourceFile,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1024*1024,FileOptions.RandomAccess);
            fs.Seek(payload.ValueOffset,SeekOrigin.Begin);int off=0;while(off<bytes.Length){int n=fs.Read(bytes,off,bytes.Length-off);if(n<=0)break;off+=n;}
            if(off!=bytes.Length)return string.Empty;return ProjectUnescape(Encoding.UTF8.GetString(bytes));
        }
        catch{return string.Empty;}
    }

    private static bool ProjectEnsureEmbeddedLevelLoaded(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return false;if(p.EmbeddedLevelText.ContainsKey(roomName))return true;
        if(p.PendingEmbeddedLevelFiles.TryGetValue(roomName,out string pending)&&File.Exists(pending)){try{p.EmbeddedLevelText[roomName]=File.ReadAllText(pending,Encoding.UTF8);p.PendingEmbeddedLevelFiles.Remove(roomName);return true;}catch{return false;}}
        if(!p.LazyEmbeddedLevels.TryGetValue(roomName,out var payload))return false;
        try{string b64=ProjectReadPayloadValue(payload);if(string.IsNullOrWhiteSpace(b64))return false;p.EmbeddedLevelText[roomName]=Encoding.UTF8.GetString(Convert.FromBase64String(b64));return true;}catch{return false;}
    }
    private static bool ProjectEnsureEmbeddedLightLoaded(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return false;if(p.EmbeddedLightPng.ContainsKey(roomName))return true;
        if(p.PendingEmbeddedLightFiles.TryGetValue(roomName,out string pending)&&File.Exists(pending)){try{p.EmbeddedLightPng[roomName]=Convert.ToBase64String(File.ReadAllBytes(pending));p.PendingEmbeddedLightFiles.Remove(roomName);return true;}catch{return false;}}
        if(!p.LazyEmbeddedLights.TryGetValue(roomName,out var payload))return false;string b64=ProjectReadPayloadValue(payload);if(string.IsNullOrWhiteSpace(b64))return false;p.EmbeddedLightPng[roomName]=b64;return true;
    }
    private static bool ProjectEnsureEmbeddedSettingsLoaded(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return false;if(p.EmbeddedSettingsText.ContainsKey(roomName))return true;
        if(p.PendingEmbeddedSettingsFiles.TryGetValue(roomName,out string pending)&&File.Exists(pending)){try{p.EmbeddedSettingsText[roomName]=File.ReadAllText(pending,Encoding.UTF8);p.PendingEmbeddedSettingsFiles.Remove(roomName);return true;}catch{return false;}}
        if(!p.LazyEmbeddedSettings.TryGetValue(roomName,out var payload))return false;
        try{string b64=ProjectReadPayloadValue(payload);if(string.IsNullOrWhiteSpace(b64))return false;p.EmbeddedSettingsText[roomName]=Encoding.UTF8.GetString(Convert.FromBase64String(b64));return true;}catch{return false;}
    }
    private static bool ProjectEnsureEmbeddedCampaignSettingsLoaded(RexProject p,string key)
    {
        if(p==null||string.IsNullOrWhiteSpace(key))return false;if(p.EmbeddedCampaignSettingsText.ContainsKey(key))return true;
        if(p.PendingEmbeddedCampaignSettingsFiles.TryGetValue(key,out string pending)&&File.Exists(pending)){try{p.EmbeddedCampaignSettingsText[key]=File.ReadAllText(pending,Encoding.UTF8);p.PendingEmbeddedCampaignSettingsFiles.Remove(key);return true;}catch{return false;}}
        if(!p.LazyEmbeddedCampaignSettings.TryGetValue(key,out var payload))return false;
        try{string b64=ProjectReadPayloadValue(payload);if(string.IsNullOrWhiteSpace(b64))return false;p.EmbeddedCampaignSettingsText[key]=Encoding.UTF8.GetString(Convert.FromBase64String(b64));return true;}catch{return false;}
    }

    private static bool ProjectPathInside(string root,string path)
    {
        if(string.IsNullOrWhiteSpace(root)||string.IsNullOrWhiteSpace(path))return false;
        try
        {
            string r=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
            string f=Path.GetFullPath(path);
            return f.StartsWith(r,StringComparison.OrdinalIgnoreCase);
        }
        catch{return false;}
    }

    private static string ProjectWorkingFolder(RexProject p)
    {
        string basis=p?.ProjectFile;
        if(string.IsNullOrWhiteSpace(basis))basis=p?.Root;
        if(string.IsNullOrWhiteSpace(basis))basis="untitled-project";
        string fullBasis;try{fullBasis=Path.GetFullPath(basis);}catch{fullBasis=basis;}
        byte[] hash=SHA256.HashData(Encoding.UTF8.GetBytes(fullBasis.ToUpperInvariant()));
        string id=Convert.ToHexString(hash.AsSpan(0,8)).ToLowerInvariant();
        string root=Path.Combine(Path.GetTempPath(),"RainEditorXtreme","session-"+Environment.ProcessId.ToString(CultureInfo.InvariantCulture),id);
        Directory.CreateDirectory(root);return root;
    }

    private static string ProjectRoomCachePath(RexProject p,string roomName)
    {
        string safe=ProjectSafeSegment(roomName,"ROOM");return Path.Combine(ProjectWorkingFolder(p),safe+".txt");
    }

    private static void ProjectResetSessionMaterialization(RexProject p)
    {
        if(p==null)return;
        try
        {
            if(currentProject!=null&&!string.IsNullOrWhiteSpace(currentProject.ProjectFile)&&!string.IsNullOrWhiteSpace(p.ProjectFile)&&
               Path.GetFullPath(currentProject.ProjectFile).Equals(Path.GetFullPath(p.ProjectFile),StringComparison.OrdinalIgnoreCase))return;
        }
        catch{}
        string root=ProjectWorkingFolder(p);try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}
        try{Directory.CreateDirectory(root);}catch{}
    }


    private static string ProjectEmbeddedFileKey(RexProject p,string path)
    {
        if(p==null||string.IsNullOrWhiteSpace(path))return string.Empty;
        try
        {
            string root=ProjectWritableRoot(p),full=Path.GetFullPath(path);
            if(string.IsNullOrWhiteSpace(root)||!ProjectPathInside(root,full))return string.Empty;
            return Path.GetRelativePath(root,full).Replace('\\','/').TrimStart('/');
        }
        catch{return string.Empty;}
    }

    private static bool ProjectIsSpecializedRoomPayloadFile(RexProject p,string path)
    {
        if(p==null||string.IsNullOrWhiteSpace(path))return false;
        string name;try{name=Path.GetFileName(path);}catch{return false;}
        string ext=Path.GetExtension(name),stem=Path.GetFileNameWithoutExtension(name);
        if(ext.Equals(".txt",StringComparison.OrdinalIgnoreCase)&&ProjectHasEmbeddedLevel(p,stem))return true;
        if(ext.Equals(".png",StringComparison.OrdinalIgnoreCase)&&ProjectHasEmbeddedLight(p,stem))return true;
        if(ext.Equals(".txt",StringComparison.OrdinalIgnoreCase))
        {
            int at=stem.IndexOf("_settings",StringComparison.OrdinalIgnoreCase);
            if(at>0)
            {
                string room=stem[..at],tail=stem[(at+9)..];
                if(tail.Length==0&&ProjectHasEmbeddedSettings(p,room))return true;
                if(tail.StartsWith("-",StringComparison.Ordinal)&&tail.Length>1&&ProjectHasEmbeddedCampaignSettings(p,ProjectCampaignSettingsKey(room,tail[1..])))return true;
            }
        }
        return false;
    }

    private static void ProjectCaptureSessionFiles(RexProject p)
    {
        if(p==null||p.Kind==RexProjectKind.World)return;
        string root=ProjectWritableRoot(p);if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))return;
        var present=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach(string file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))
            {
                string key=ProjectEmbeddedFileKey(p,file);if(string.IsNullOrWhiteSpace(key))continue;
                if(key.StartsWith("preview-cache/",StringComparison.OrdinalIgnoreCase)||key.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase))continue;
                if(ProjectIsSpecializedRoomPayloadFile(p,file))continue;
                present.Add(key);p.PendingEmbeddedProjectFiles[key]=Path.GetFullPath(file);p.LazyEmbeddedProjectFiles.Remove(key);
            }
        }
        catch(Exception ex){Log("PROJECT session embed scan failed: "+ex.Message);}
        foreach(string key in p.PendingEmbeddedProjectFiles.Keys.Where(x=>!present.Contains(x)).ToArray())p.PendingEmbeddedProjectFiles.Remove(key);
    }

    private static void ProjectMaterializeEmbeddedProjectFiles(RexProject p)
    {
        // Legacy single-file World projects may still contain a captured filesystem tree. Never
        // materialize it over the external mod: the external tree is authoritative.
        if(p==null||p.Kind==RexProjectKind.World)return;string root=ProjectWritableRoot(p);if(string.IsNullOrWhiteSpace(root))return;Directory.CreateDirectory(root);
        foreach(var kv in p.LazyEmbeddedProjectFiles.ToArray())
        {
            string key=kv.Key,dst;
            try{dst=Path.GetFullPath(Path.Combine(root,key.Replace('/',Path.DirectorySeparatorChar)));}catch{continue;}
            if(!ProjectPathInside(root,dst))continue;
            try
            {
                string b64=ProjectReadPayloadValue(kv.Value);if(string.IsNullOrWhiteSpace(b64))continue;
                byte[] bytes=Convert.FromBase64String(b64);Directory.CreateDirectory(Path.GetDirectoryName(dst)??root);File.WriteAllBytes(dst,bytes);
            }
            catch(Exception ex){Log("PROJECT embedded file materialize failed "+key+": "+ex.Message);}
        }
        foreach(var kv in p.PendingEmbeddedProjectFiles.ToArray())
        {
            try
            {
                string dst=Path.GetFullPath(Path.Combine(root,kv.Key.Replace('/',Path.DirectorySeparatorChar)));if(!ProjectPathInside(root,dst)||!File.Exists(kv.Value))continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dst)??root);if(!Path.GetFullPath(kv.Value).Equals(dst,StringComparison.OrdinalIgnoreCase))File.Copy(kv.Value,dst,true);
            }
            catch{}
        }
    }

    private static string ProjectCampaignSettingsKey(string roomName,string timeline)
        =>(roomName??string.Empty).Trim()+"~"+(timeline??string.Empty).Trim();

    private static bool ProjectTrySplitCampaignSettingsKey(string key,out string roomName,out string timeline)
    {
        roomName=timeline=string.Empty;if(string.IsNullOrWhiteSpace(key))return false;
        int split=key.IndexOf('~');if(split<=0||split>=key.Length-1)return false;
        roomName=key[..split];timeline=key[(split+1)..];return roomName.Length>0&&timeline.Length>0;
    }

    private static string ProjectRoomSettingsFileName(string roomName,string timeline)
        =>string.IsNullOrWhiteSpace(timeline)?roomName+"_settings.txt":roomName+"_settings-"+timeline+".txt";

    // DevTools campaign/timeline authoring is room-local, not project-local. World projects keep
    // their .RE authoring/runtime paths, while a loose room writes the exact Rain World
    // ROOM_settings[-Timeline].txt files beside the effective RoomSettings source (or, if the
    // room has no settings yet, beside the opened room TXT).
    private static string DevToolsCampaignCurrentRoomName()
    {
        if(core?.Document==null)return string.Empty;
        // Direct World Editor -> Rendered Preview may use a deliberately synthetic LevelDocument
        // whose FilePath is empty (for rooms that only have rendered camera PNGs/map metadata).
        // In that mode the World Editor room identity is authoritative; deriving the name from
        // Document.FilePath would make autosave silently skip ROOM_settings.txt or target a stale
        // project room. Always bind DevTools persistence to the actual previewed room instead.
        if(renderedPreviewLevelMode&&!string.IsNullOrWhiteSpace(renderedPreviewRoomName))return renderedPreviewRoomName.Trim();
        if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
        {
            string projectRoom=ProjectCurrentRoomNameForSave(currentProject);
            if(!string.IsNullOrWhiteSpace(projectRoom))return projectRoom.Trim();
        }
        try{return (Path.GetFileNameWithoutExtension(core.Document.FilePath??string.Empty)??string.Empty).Trim();}
        catch{return string.Empty;}
    }

    private static string DevToolsStandaloneSettingsDirectory(string roomName)
    {
        if(string.IsNullOrWhiteSpace(roomName)||core?.Document==null)return string.Empty;
        var candidates=new List<string>();
        void AddFileDirectory(string file)
        {
            if(string.IsNullOrWhiteSpace(file))return;
            try
            {
                string dir=Path.GetDirectoryName(Path.GetFullPath(file))??string.Empty;
                if(dir.Length>0&&Directory.Exists(dir)&&!candidates.Any(x=>x.Equals(dir,StringComparison.OrdinalIgnoreCase)))candidates.Add(dir);
            }
            catch{}
        }
        AddFileDirectory(devTools.SettingsPath);
        try{AddFileDirectory(core.ImGuiGetPreviewRuntimeSettings()?.SettingsPath??string.Empty);}catch{}
        AddFileDirectory(core.Document.FilePath??string.Empty);
        return candidates.FirstOrDefault()??string.Empty;
    }

    private static string DevToolsStandaloneSettingsPath(string roomName,string timeline)
    {
        string dir=DevToolsStandaloneSettingsDirectory(roomName);
        return string.IsNullOrWhiteSpace(dir)?string.Empty:Path.Combine(dir,ProjectRoomSettingsFileName(roomName,timeline));
    }

    private static string DevToolsResolveStandaloneSettingsSource(string roomName,string timeline)
    {
        string target=DevToolsStandaloneSettingsPath(roomName,timeline);
        if(!string.IsNullOrWhiteSpace(target)&&File.Exists(target))return Path.GetFullPath(target);
        return string.Empty;
    }

    private static string ProjectAuthoringSettingsPath(RexProject p,string roomName,string timeline)
    {
        string txt=ProjectRoomCachePath(p,roomName);string dir=Path.GetDirectoryName(txt)??ProjectWorkingFolder(p);
        return Path.Combine(dir,ProjectRoomSettingsFileName(roomName,timeline));
    }

    private static bool ProjectDecodeLazyBase64PayloadToFile(ProjectPayloadRef payload,string destination)
    {
        if(payload==null||payload.ValueLength<=0||string.IsNullOrWhiteSpace(payload.SourceFile)||!File.Exists(payload.SourceFile)||string.IsNullOrWhiteSpace(destination))return false;
        try
        {
            string destinationDir=Path.GetDirectoryName(destination);if(!string.IsNullOrWhiteSpace(destinationDir))Directory.CreateDirectory(destinationDir);
            using var src=new FileStream(payload.SourceFile,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1024*1024,FileOptions.SequentialScan);
            using var dst=new FileStream(destination,FileMode.Create,FileAccess.Write,FileShare.Read,1024*1024,FileOptions.SequentialScan);
            using var transform=new FromBase64Transform(FromBase64TransformMode.IgnoreWhiteSpaces);
            using var crypto=new CryptoStream(dst,transform,CryptoStreamMode.Write,true);
            src.Seek(payload.ValueOffset,SeekOrigin.Begin);
            byte[] buffer=new byte[768*1024];int remaining=payload.ValueLength;
            while(remaining>0)
            {
                int want=Math.Min(buffer.Length,remaining),got=0;
                while(got<want){int n=src.Read(buffer,got,want-got);if(n<=0)throw new EndOfStreamException("Embedded payload ended early.");got+=n;}
                crypto.Write(buffer,0,got);remaining-=got;
            }
            crypto.FlushFinalBlock();
            return true;
        }
        catch(Exception ex){Log("PROJECT lazy payload materialize failed: "+ex.Message);try{if(File.Exists(destination))File.Delete(destination);}catch{}return false;}
    }

    private static bool ProjectMaterializeTextPayload(Dictionary<string,string> loaded,Dictionary<string,string> pending,Dictionary<string,ProjectPayloadRef> lazy,string key,string destination)
    {
        if(loaded.TryGetValue(key,out string text))
        {
            try{string dir=Path.GetDirectoryName(destination);if(!string.IsNullOrWhiteSpace(dir))Directory.CreateDirectory(dir);File.WriteAllText(destination,text??string.Empty,new UTF8Encoding(false));return true;}catch{return false;}
        }
        if(pending.TryGetValue(key,out string source)&&File.Exists(source))
        {
            try{string dir=Path.GetDirectoryName(destination);if(!string.IsNullOrWhiteSpace(dir))Directory.CreateDirectory(dir);if(!Path.GetFullPath(source).Equals(Path.GetFullPath(destination),StringComparison.OrdinalIgnoreCase))File.Copy(source,destination,true);return true;}catch{return false;}
        }
        return lazy.TryGetValue(key,out var payload)&&ProjectDecodeLazyBase64PayloadToFile(payload,destination);
    }

    private static bool ProjectMaterializeBinaryPayload(Dictionary<string,string> loadedBase64,Dictionary<string,string> pending,Dictionary<string,ProjectPayloadRef> lazy,string key,string destination)
    {
        if(loadedBase64.TryGetValue(key,out string b64))
        {
            try{string dir=Path.GetDirectoryName(destination);if(!string.IsNullOrWhiteSpace(dir))Directory.CreateDirectory(dir);File.WriteAllBytes(destination,Convert.FromBase64String(b64??string.Empty));return true;}catch{return false;}
        }
        if(pending.TryGetValue(key,out string source)&&File.Exists(source))
        {
            try{string dir=Path.GetDirectoryName(destination);if(!string.IsNullOrWhiteSpace(dir))Directory.CreateDirectory(dir);if(!Path.GetFullPath(source).Equals(Path.GetFullPath(destination),StringComparison.OrdinalIgnoreCase))File.Copy(source,destination,true);return true;}catch{return false;}
        }
        return lazy.TryGetValue(key,out var payload)&&ProjectDecodeLazyBase64PayloadToFile(payload,destination);
    }

    private static string ProjectMaterializeEmbeddedCampaignSettings(RexProject p,string roomName,string timeline)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName)||string.IsNullOrWhiteSpace(timeline))return string.Empty;
        string key=ProjectCampaignSettingsKey(roomName,timeline);
        string st=ProjectAuthoringSettingsPath(p,roomName,timeline);
        if(!ProjectMaterializeTextPayload(p.EmbeddedCampaignSettingsText,p.PendingEmbeddedCampaignSettingsFiles,p.LazyEmbeddedCampaignSettings,key,st))return string.Empty;
        p.LevelCampaignSettings[key]=st;
        // A lazy .RE slice stays authoritative; do not retain a second decoded copy after materialization.
        if(p.LazyEmbeddedCampaignSettings.ContainsKey(key))p.EmbeddedCampaignSettingsText.Remove(key);
        return st;
    }

    private static string ProjectMaterializeEmbeddedSettings(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return string.Empty;
        string st=ProjectAuthoringSettingsPath(p,roomName,string.Empty);
        if(!ProjectMaterializeTextPayload(p.EmbeddedSettingsText,p.PendingEmbeddedSettingsFiles,p.LazyEmbeddedSettings,roomName,st))return string.Empty;
        p.LevelSettings[roomName]=st;
        if(p.LazyEmbeddedSettings.ContainsKey(roomName))p.EmbeddedSettingsText.Remove(roomName);
        return st;
    }

    private static string ProjectMaterializeEmbeddedRoom(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return string.Empty;
        string txt=ProjectRoomCachePath(p,roomName);Directory.CreateDirectory(Path.GetDirectoryName(txt)??ProjectWorkingFolder(p));
        if(!ProjectMaterializeTextPayload(p.EmbeddedLevelText,p.PendingEmbeddedLevelFiles,p.LazyEmbeddedLevels,roomName,txt))return string.Empty;
        if(p.LazyEmbeddedLevels.ContainsKey(roomName))p.EmbeddedLevelText.Remove(roomName);

        string lightPath=Path.ChangeExtension(txt,".png");
        if(ProjectHasEmbeddedLight(p,roomName)&&ProjectMaterializeBinaryPayload(p.EmbeddedLightPng,p.PendingEmbeddedLightFiles,p.LazyEmbeddedLights,roomName,lightPath))
        {
            p.LevelLightmaps[roomName]=lightPath;
            if(p.LazyEmbeddedLights.ContainsKey(roomName))p.EmbeddedLightPng.Remove(roomName);
        }
        if(ProjectHasEmbeddedSettings(p,roomName))
        {
            string st=Path.Combine(Path.GetDirectoryName(txt)??ProjectWorkingFolder(p),roomName+"_settings.txt");
            if(ProjectMaterializeTextPayload(p.EmbeddedSettingsText,p.PendingEmbeddedSettingsFiles,p.LazyEmbeddedSettings,roomName,st))
            {
                p.LevelSettings[roomName]=st;
                if(p.LazyEmbeddedSettings.ContainsKey(roomName))p.EmbeddedSettingsText.Remove(roomName);
            }
        }
        foreach(string key in ProjectPayloadKeys(p.EmbeddedCampaignSettingsText,p.LazyEmbeddedCampaignSettings,p.PendingEmbeddedCampaignSettingsFiles).ToArray())
        {
            if(!ProjectTrySplitCampaignSettingsKey(key,out string campaignRoom,out string timeline)||!campaignRoom.Equals(roomName,StringComparison.OrdinalIgnoreCase))continue;
            string st=Path.Combine(Path.GetDirectoryName(txt)??ProjectWorkingFolder(p),ProjectRoomSettingsFileName(roomName,timeline));
            if(!ProjectMaterializeTextPayload(p.EmbeddedCampaignSettingsText,p.PendingEmbeddedCampaignSettingsFiles,p.LazyEmbeddedCampaignSettings,key,st))continue;
            p.LevelCampaignSettings[key]=st;
            if(p.LazyEmbeddedCampaignSettings.ContainsKey(key))p.EmbeddedCampaignSettingsText.Remove(key);
        }
        p.LevelSources[roomName]=txt;return txt;
    }

    private static bool ProjectLooksLikeAuthoringRoomText(string text)
    {
        if(string.IsNullOrWhiteSpace(text))return false;
        return text.TrimStart().StartsWith("[",StringComparison.Ordinal);
    }

    private static void ProjectCaptureEmbeddedRoom(RexProject p,string roomName,string sourceTxt,bool saveManifest)
    {
        if(p==null||string.IsNullOrWhiteSpace(sourceTxt)||!File.Exists(sourceTxt))return;
        ProjectCaptureEmbeddedRoomCore(p,roomName,sourceTxt,File.ReadAllText(sourceTxt,Encoding.UTF8),saveManifest,true);
    }

    private static void ProjectStageEmbeddedRoomFiles(RexProject p,string roomName,string sourceTxt)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName)||string.IsNullOrWhiteSpace(sourceTxt)||!File.Exists(sourceTxt))return;
        string sourceDir=Path.GetDirectoryName(sourceTxt)??string.Empty;
        Dictionary<string,string> filesByName=null;
        Dictionary<string,List<string>> campaignByRoom=null;
        try
        {
            if(Directory.Exists(sourceDir))
            {
                filesByName=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                campaignByRoom=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach(string file in Directory.EnumerateFiles(sourceDir,"*",SearchOption.TopDirectoryOnly))
                {
                    string name=Path.GetFileName(file);if(name.Length==0)continue;
                    if(!filesByName.ContainsKey(name))filesByName[name]=Path.GetFullPath(file);
                    if(!Path.GetExtension(name).Equals(".txt",StringComparison.OrdinalIgnoreCase))continue;
                    string stem=Path.GetFileNameWithoutExtension(name),marker="_settings-";int at=stem.IndexOf(marker,StringComparison.OrdinalIgnoreCase);
                    if(at<=0||at+marker.Length>=stem.Length)continue;
                    string owner=stem[..at];if(owner.Length==0)continue;
                    if(!campaignByRoom.TryGetValue(owner,out var list))campaignByRoom[owner]=list=new List<string>();
                    list.Add(Path.GetFullPath(file));
                }
            }
        }
        catch{}
        ProjectStageEmbeddedRoomFilesIndexed(p,roomName,sourceTxt,filesByName,campaignByRoom);
    }

    private static void ProjectStageEmbeddedRoomFilesIndexed(RexProject p,string roomName,string sourceTxt,
        IReadOnlyDictionary<string,string> filesByName,IReadOnlyDictionary<string,List<string>> campaignByRoom,bool clearExistingCampaign=true)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName)||string.IsNullOrWhiteSpace(sourceTxt)||!File.Exists(sourceTxt))return;
        roomName=Path.GetFileNameWithoutExtension(roomName.Trim());if(roomName.Length==0)return;sourceTxt=Path.GetFullPath(sourceTxt);

        // Bulk folder import is immediately followed by one manifest write. Keep source-file refs
        // instead of loading every room into managed strings/byte arrays at once; the writer streams
        // them directly into Base64 and turns them into lazy .RE slices after the write completes.
        p.PendingEmbeddedLevelFiles[roomName]=sourceTxt;p.EmbeddedLevelText.Remove(roomName);p.LazyEmbeddedLevels.Remove(roomName);

        string light=string.Empty;
        if(filesByName!=null)filesByName.TryGetValue(roomName+".png",out light);
        if(string.IsNullOrWhiteSpace(light))
        {
            string candidate=Path.ChangeExtension(sourceTxt,".png");if(File.Exists(candidate))light=candidate;
        }
        if(!string.IsNullOrWhiteSpace(light)&&File.Exists(light)){light=Path.GetFullPath(light);p.PendingEmbeddedLightFiles[roomName]=light;p.EmbeddedLightPng.Remove(roomName);p.LazyEmbeddedLights.Remove(roomName);p.LevelLightmaps[roomName]=light;}
        else{p.PendingEmbeddedLightFiles.Remove(roomName);p.EmbeddedLightPng.Remove(roomName);p.LazyEmbeddedLights.Remove(roomName);p.LevelLightmaps.Remove(roomName);}

        string settings=string.Empty;
        if(filesByName!=null)filesByName.TryGetValue(roomName+"_settings.txt",out settings);
        if(string.IsNullOrWhiteSpace(settings))settings=ProjectFindSettingsSibling(sourceTxt);
        if(!string.IsNullOrWhiteSpace(settings)&&File.Exists(settings)){settings=Path.GetFullPath(settings);p.PendingEmbeddedSettingsFiles[roomName]=settings;p.EmbeddedSettingsText.Remove(roomName);p.LazyEmbeddedSettings.Remove(roomName);p.LevelSettings[roomName]=settings;}
        else{p.PendingEmbeddedSettingsFiles.Remove(roomName);p.EmbeddedSettingsText.Remove(roomName);p.LazyEmbeddedSettings.Remove(roomName);p.LevelSettings.Remove(roomName);}

        if(clearExistingCampaign)
        {
            string campaignPrefix=roomName+"~";
            foreach(string key in ProjectPayloadKeys(p.EmbeddedCampaignSettingsText,p.LazyEmbeddedCampaignSettings,p.PendingEmbeddedCampaignSettingsFiles)
                .Where(x=>x.StartsWith(campaignPrefix,StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                p.EmbeddedCampaignSettingsText.Remove(key);p.LazyEmbeddedCampaignSettings.Remove(key);p.PendingEmbeddedCampaignSettingsFiles.Remove(key);p.LevelCampaignSettings.Remove(key);
            }
        }
        if(campaignByRoom!=null&&campaignByRoom.TryGetValue(roomName,out var campaignFiles))
        {
            foreach(string file in campaignFiles)
            {
                string stem=Path.GetFileNameWithoutExtension(file),prefix=roomName+"_settings-";
                if(!stem.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||stem.Length<=prefix.Length)continue;
                string timeline=stem[prefix.Length..];if(string.IsNullOrWhiteSpace(timeline))continue;string key=ProjectCampaignSettingsKey(roomName,timeline);
                string full=Path.GetFullPath(file);p.PendingEmbeddedCampaignSettingsFiles[key]=full;p.LevelCampaignSettings[key]=full;
            }
        }
        p.LevelSources[roomName]=sourceTxt;p.LastLevel=sourceTxt;
    }

    private static void ProjectCaptureEmbeddedRoomCore(RexProject p,string roomName,string sourceTxt,string incomingText,bool saveManifest,bool materialize)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName)||string.IsNullOrWhiteSpace(sourceTxt)||incomingText==null)return;
        roomName=Path.GetFileNameWithoutExtension(roomName.Trim());if(roomName.Length==0)return;
        if(!ProjectLooksLikeAuthoringRoomText(incomingText)&&ProjectHasEmbeddedLevel(p,roomName)&&ProjectEnsureEmbeddedLevelLoaded(p,roomName)
            &&p.EmbeddedLevelText.TryGetValue(roomName,out string existingText)&&ProjectLooksLikeAuthoringRoomText(existingText))
        {
            Log($"PROJECT preserved embedded authoring source for {roomName}; ignored generated runtime TXT {sourceTxt}");
            return;
        }
        p.EmbeddedLevelText[roomName]=incomingText;p.LazyEmbeddedLevels.Remove(roomName);p.PendingEmbeddedLevelFiles.Remove(roomName);
        string light=Path.ChangeExtension(sourceTxt,".png");
        if(File.Exists(light)){p.EmbeddedLightPng[roomName]=Convert.ToBase64String(File.ReadAllBytes(light));p.LazyEmbeddedLights.Remove(roomName);p.PendingEmbeddedLightFiles.Remove(roomName);}else{p.EmbeddedLightPng.Remove(roomName);p.LazyEmbeddedLights.Remove(roomName);p.PendingEmbeddedLightFiles.Remove(roomName);}
        string settings=ProjectFindSettingsSibling(sourceTxt);
        if(File.Exists(settings)){p.EmbeddedSettingsText[roomName]=File.ReadAllText(settings,Encoding.UTF8);p.LazyEmbeddedSettings.Remove(roomName);p.PendingEmbeddedSettingsFiles.Remove(roomName);}else{p.EmbeddedSettingsText.Remove(roomName);p.LazyEmbeddedSettings.Remove(roomName);p.PendingEmbeddedSettingsFiles.Remove(roomName);}
        ProjectCaptureCampaignSettingsSiblings(p,roomName,sourceTxt);

        string target=ProjectRoomCachePath(p,roomName);
        bool sourceIsTarget=false;
        try{sourceIsTarget=Path.GetFullPath(sourceTxt).Equals(Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase);}catch{}
        string activeSource;
        if(sourceIsTarget)
        {
            activeSource=target;p.LevelSources[roomName]=target;
            if(File.Exists(light))p.LevelLightmaps[roomName]=light;else p.LevelLightmaps.Remove(roomName);
            if(File.Exists(settings))p.LevelSettings[roomName]=settings;else p.LevelSettings.Remove(roomName);
        }
        else if(materialize)activeSource=ProjectMaterializeEmbeddedRoom(p,roomName);
        else
        {
            // Bulk folder import already has a perfectly valid source file in hand. Keep using it for
            // this operation instead of immediately writing TXT + decoding the just-encoded PNG back
            // into .rex-authoring. The self-contained .RE still receives the embedded data below.
            activeSource=Path.GetFullPath(sourceTxt);p.LevelSources[roomName]=activeSource;
            if(File.Exists(light))p.LevelLightmaps[roomName]=light;else p.LevelLightmaps.Remove(roomName);
            if(File.Exists(settings))p.LevelSettings[roomName]=settings;else p.LevelSettings.Remove(roomName);
        }
        p.LastLevel=activeSource;
        if(saveManifest&&!projectActivationInProgress)ProjectWriteRe(p);
    }

    private static bool ProjectTryEmbeddedRoomNameForPath(RexProject p,string path,out string roomName)
    {
        roomName=string.Empty;if(p==null||string.IsNullOrWhiteSpace(path)||ProjectIsManifestOrScratchLevelPath(p,path))return false;
        foreach(var kv in p.LevelSources)if(ProjectHasEmbeddedLevel(p,kv.Key)&&string.Equals(kv.Value,path,StringComparison.OrdinalIgnoreCase)){roomName=kv.Key;return true;}
        return false;
    }

    private static string ProjectFindExternalWorldFile(RexProject p,string acronym,string preferred="")
    {
        if(p==null)return string.Empty;string acr=ProjectNormalizeAcronym(acronym);if(acr.Length==0)return string.Empty;
        bool Match(string f)=>!string.IsNullOrWhiteSpace(f)&&File.Exists(f)&&ProjectNormalizeAcronym(WorldAcronymFromWorldFile(f)).Equals(acr,StringComparison.OrdinalIgnoreCase);
        try{if(Match(preferred))return Path.GetFullPath(preferred);}catch{}
        try{if(Match(p.WorldFile))return Path.GetFullPath(p.WorldFile);}catch{}
        try{if(p.ProjectWorlds.TryGetValue(acr,out string mapped)&&Match(mapped))return Path.GetFullPath(mapped);}catch{}
        try
        {
            foreach(string f in ProjectDiscoverWorldFiles(p.Root))if(Match(f))return Path.GetFullPath(f);
        }
        catch{}
        return string.Empty;
    }

    private static void ProjectEnsureCanonicalPaths(RexProject p)
    {
        if(p==null)return;
        if(p.Kind==RexProjectKind.World)
        {
            string root=ProjectWritableRoot(p);if(string.IsNullOrWhiteSpace(root))return;Directory.CreateDirectory(root);
            p.AuthoringFolder=ProjectWorkingFolder(p);
            string acr=ProjectNormalizeAcronym(p.Acronym),low=acr.ToLowerInvariant();if(low.Length==0)return;
            string externalWorld=ProjectFindExternalWorldFile(p,acr,p.WorldFile);
            if(!string.IsNullOrWhiteSpace(externalWorld))p.WorldFile=externalWorld;
            string worldDir=File.Exists(p.WorldFile)?Path.GetDirectoryName(p.WorldFile)??Path.Combine(root,"world",low):Path.Combine(root,"world",low);
            if(string.IsNullOrWhiteSpace(p.WorldFile))p.WorldFile=Path.Combine(worldDir,"world_"+low+".txt");
            string worldRoot=FindCaseInsensitiveDirectory(root,"world");if(string.IsNullOrWhiteSpace(worldRoot))worldRoot=Path.Combine(root,"world");
            string roomDir=FindCaseInsensitiveDirectory(worldRoot,acr+"-rooms");if(string.IsNullOrWhiteSpace(roomDir))roomDir=Path.Combine(worldRoot,low+"-rooms");
            string gateDir=FindCaseInsensitiveDirectory(worldRoot,"gates");if(string.IsNullOrWhiteSpace(gateDir))gateDir=Path.Combine(worldRoot,"gates");
            p.RoomFolder=roomDir;p.GateFolder=gateDir;
            p.MapTxt=FindCaseInsensitiveFile(worldDir,"map_"+acr+".txt");if(string.IsNullOrWhiteSpace(p.MapTxt))p.MapTxt=Path.Combine(worldDir,"map_"+low+".txt");
            p.MapPng=FindCaseInsensitiveFile(worldDir,"map_"+acr+".png");if(string.IsNullOrWhiteSpace(p.MapPng))p.MapPng=Path.Combine(worldDir,"map_"+low+".png");
            p.MapImageTxt=FindCaseInsensitiveFile(worldDir,"map_image_"+acr+".txt");if(string.IsNullOrWhiteSpace(p.MapImageTxt))p.MapImageTxt=Path.Combine(worldDir,"map_image_"+low+".txt");
            p.PropertiesFile=FindCaseInsensitiveFile(worldDir,"properties.txt");if(string.IsNullOrWhiteSpace(p.PropertiesFile))p.PropertiesFile=Path.Combine(worldDir,"properties.txt");
            p.DisplayNameFile=FindCaseInsensitiveFile(worldDir,"displayname.txt");if(string.IsNullOrWhiteSpace(p.DisplayNameFile))p.DisplayNameFile=Path.Combine(worldDir,"displayname.txt");
            p.RegionsPatchFile=Path.Combine(root,"modify","world","regions.txt");
            p.GateLocksFile=Path.Combine(root,"modify","world","gates","locks.txt");
            p.WorldBaseFile=string.Empty;p.WorldPatchFile=string.Empty;
            foreach(var kv in p.ProjectWorlds.ToArray())
            {
                string wa=ProjectNormalizeAcronym(kv.Key);if(wa.Length==0)continue;string found=ProjectFindExternalWorldFile(p,wa,kv.Value);
                if(!string.IsNullOrWhiteSpace(found))p.ProjectWorlds[wa]=found;
                // Every tracked project world owns a <root>/world/<region>-rooms folder. Confirm it
                // exists whenever the project is materialized, not only when the region is first
                // written (an official-render or Save-to-Project can complete without creating it).
                try{Directory.CreateDirectory(Path.Combine(root,"world",wa.ToLowerInvariant()+"-rooms"));}catch{}
            }
            return;
        }
        string writeRoot=ProjectWritableRoot(p);if(string.IsNullOrWhiteSpace(writeRoot))return;Directory.CreateDirectory(writeRoot);
        p.AuthoringFolder=writeRoot;p.ArenaFolder=Path.Combine(writeRoot,"levels");
    }

    private static void ProjectWriteRe(RexProject p,bool captureEditorState=true)
    {
        lock(projectManifestSync)ProjectWriteReCore(p,captureEditorState,true);
        if(ReferenceEquals(p,currentProject))
        {
            worldProjectManifestAutosavePending=false;
            worldProjectManifestAutosaveDueUtc=DateTime.MinValue;
        }
    }

    private static void ProjectWriteReDeferredWorldAutosave(RexProject p)
    {
        // The preview cache is already managed separately from the world autosave payload. A World Editor autosave
        // only needs the cache INDEX for local recovery; re-Base64-encoding every cached PNG is the
        // multi-hundred-MiB stall that made ordinary world actions feel frozen. Explicit Save Project
        // remains the portable/full-cache boundary; ordinary autosave/switch/import state writes stay light.
        lock(projectManifestSync)ProjectWriteReCore(p,true,false);
        if(ReferenceEquals(p,currentProject))
        {
            worldProjectManifestAutosavePending=false;
            worldProjectManifestAutosaveDueUtc=DateTime.MinValue;
        }
    }

    private static long ProjectPreviewSerializedBytes(long rawBytes)=>rawBytes<=0?0:((rawBytes+2L)/3L)*4L;
    private static string ProjectPreviewCacheId(string roomName,int cameraIndex)
    {
        using var sha=SHA256.Create();
        byte[] b=sha.ComputeHash(Encoding.UTF8.GetBytes((roomName??string.Empty).Trim().ToUpperInvariant()+"|"+cameraIndex.ToString(CultureInfo.InvariantCulture)));
        return Convert.ToHexString(b.AsSpan(0,12));
    }
    private static string ProjectPreviewCacheFolder(RexProject p)=>Path.Combine(ProjectWorkingFolder(p),"preview-cache");
    private static void ProjectPrunePreviewCache(RexProject p)
    {
        if(p==null)return;
        foreach(var item in p.PreviewCache.Values){try{item.RawBytes=File.Exists(item.FilePath)?new FileInfo(item.FilePath).Length:0;}catch{item.RawBytes=0;}}
        long total=p.PreviewCache.Values.Sum(x=>ProjectPreviewSerializedBytes(x.RawBytes));
        // A cached preview is a room, not an isolated PNG. Evict complete rooms in LRU order so a
        // multi-camera room is never left half-cached merely because the 2 GiB budget was crossed.
        var rooms=p.PreviewCache.Values
            .GroupBy(x=>x.RoomName??string.Empty,StringComparer.OrdinalIgnoreCase)
            .Select(g=>new{Room=g.Key,LastUsed=g.Max(x=>x.LastUsedUtcTicks)})
            .OrderBy(x=>x.LastUsed).ToArray();
        foreach(var victimRoom in rooms)
        {
            if(total<=ProjectPreviewCacheLimitBytes)break;
            foreach(var victim in p.PreviewCache.Values.Where(x=>string.Equals(x.RoomName,victimRoom.Room,StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                total-=ProjectPreviewSerializedBytes(victim.RawBytes);p.PreviewCache.Remove(victim.Id);
                try{if(File.Exists(victim.FilePath))File.Delete(victim.FilePath);}catch{}
            }
        }
    }

    private static void ProjectWriteReCore(RexProject p,bool captureEditorState=true,bool embedPreviewCacheData=true)
    {
        if(p==null)throw new InvalidOperationException("No project is loaded.");
        ProjectEnsureCanonicalPaths(p);p.FormatVersion=Math.Max(p.FormatVersion,6);
        if(p.Kind==RexProjectKind.World&&ProjectIsOfficialGameRegionAcronym(p.Acronym))ProjectEnsureExistingRegionWorkspace(p,p.Acronym,true);
        if(p.Kind==RexProjectKind.World)ProjectSyncExistingRegionWorldPatch(p);
        ProjectCaptureSessionFiles(p);
        if(string.IsNullOrWhiteSpace(p.ProjectFile))throw new InvalidOperationException("Project has no .RE path.");
        if(string.IsNullOrWhiteSpace(p.Root))p.Root=Path.GetDirectoryName(p.ProjectFile)??string.Empty;
        // The .RE belongs in AppData, never in the mod folder; relocate the write target
        // (payload refs are committed against p.ProjectFile below) and drop the old copy
        // after a successful write.
        string relocatedFrom=string.Empty;
        try
        {
            string canonicalProjectFile=ProjectCanonicalAppDataFile(p);
            string currentProjectFile=Path.GetFullPath(p.ProjectFile);
            if(!string.IsNullOrWhiteSpace(canonicalProjectFile)&&!currentProjectFile.Equals(canonicalProjectFile,StringComparison.OrdinalIgnoreCase)&&!ProjectPathUnderAppDataProjects(currentProjectFile))
            {relocatedFrom=currentProjectFile;p.ProjectFile=canonicalProjectFile;}
        }
        catch{}
        string sourceProjectFile=Path.GetFullPath(p.ProjectFile);
        string targetProjectFile=sourceProjectFile;
        string liveLevel=core?.Document?.FilePath??string.Empty;
        if(captureEditorState&&!projectActivationInProgress&&!string.IsNullOrWhiteSpace(liveLevel))
        {
            string n=Path.GetFileNameWithoutExtension(liveLevel);
            if(p.LevelSources.TryGetValue(n,out string src)&&File.Exists(src))p.LastLevel=src;
            else if(!ProjectIsRuntimeDestination(p,liveLevel))p.LastLevel=liveLevel;
        }
        if(p.Kind==RexProjectKind.World){string active=ProjectCurrentOrPrimaryAuthoringWorld(p);if(!string.IsNullOrWhiteSpace(active))p.LastWorld=active;}
        else if(!string.IsNullOrWhiteSpace(worldFilePath))p.LastWorld=worldFilePath;
        if(captureEditorState)p.LastEditorTab=mainEditorTab.ToString();
        p.RainWorldRoot=core?.ImGuiGetRainWorldRoot()??p.RainWorldRoot;
        if(string.IsNullOrWhiteSpace(p.CreatedUtc))p.CreatedUtc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture);
        p.LastSavedUtc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture);ProjectPrunePreviewCache(p);
        Directory.CreateDirectory(Path.GetDirectoryName(targetProjectFile)??p.Root);string tmp=targetProjectFile+".tmp";
        var nextLazyLevels=new Dictionary<string,ProjectPayloadRef>(StringComparer.OrdinalIgnoreCase);
        var nextLazyLights=new Dictionary<string,ProjectPayloadRef>(StringComparer.OrdinalIgnoreCase);
        var nextLazySettings=new Dictionary<string,ProjectPayloadRef>(StringComparer.OrdinalIgnoreCase);
        var nextLazyCampaignSettings=new Dictionary<string,ProjectPayloadRef>(StringComparer.OrdinalIgnoreCase);
        var nextLazyProjectFiles=new Dictionary<string,ProjectPayloadRef>(StringComparer.OrdinalIgnoreCase);
        string currentProjectPayloadSource=sourceProjectFile;
        FileStream sharedProjectPayloadStream=File.Exists(currentProjectPayloadSource)
            ?new FileStream(currentProjectPayloadSource,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,4*1024*1024,FileOptions.RandomAccess):null;
        // Reuse the large encode/copy buffers for the whole transaction. Bulk imports can contain
        // hundreds of rooms/lightmaps; allocating ~2-3 MiB per payload caused needless Gen2/LOH GC
        // pressure right in the hottest part of the import.
        byte[] base64Input=new byte[786432+2],rawCopyBuffer=new byte[4*1024*1024];
        char[] base64Output=new char[((base64Input.Length+2)/3)*4];
        try
        {
        using(var w=new StreamWriter(tmp,false,new UTF8Encoding(false),4*1024*1024))
        {
            w.WriteLine("# Rain Editor Xtreme PROJECT (.RE)");w.WriteLine("# Project metadata/editor authoring lives in this .RE. World projects use the external mod tree as the authoritative game filesystem.");
            void Section(string name){w.WriteLine();w.Write('[');w.Write(name);w.WriteLine(']');}
            void A(string k,object v){w.Write(k);w.Write('=');w.WriteLine(ProjectEscape(Convert.ToString(v,CultureInfo.InvariantCulture)));}
            ProjectPayloadRef Base64File(string key,string filePath,bool textUtf8=false)
            {
                w.Write(key);w.Write('=');w.Flush();long valueOffset=w.BaseStream.Position;
                using var fs=new FileStream(filePath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1024*1024,FileOptions.SequentialScan);
                if(textUtf8&&fs.Length>=3)
                {
                    int b0=fs.ReadByte(),b1=fs.ReadByte(),b2=fs.ReadByte();
                    if(b0!=0xEF||b1!=0xBB||b2!=0xBF)fs.Position=0;
                }
                // 768 KiB is divisible by three, so all complete blocks can be emitted without
                // padding. Keep at most two carry bytes for short FileStream reads.
                int carry=0;
                while(true)
                {
                    int n=fs.Read(base64Input,carry,base64Input.Length-carry);if(n<=0)break;int total=carry+n,full=total-total%3;
                    if(full>0){int chars=Convert.ToBase64CharArray(base64Input,0,full,base64Output,0);w.Write(base64Output,0,chars);}
                    carry=total-full;if(carry>0)Buffer.BlockCopy(base64Input,full,base64Input,0,carry);
                }
                if(carry>0){int chars=Convert.ToBase64CharArray(base64Input,0,carry,base64Output,0);w.Write(base64Output,0,chars);}
                w.Flush();long valueEnd=w.BaseStream.Position;if(valueEnd-valueOffset>int.MaxValue)throw new IOException("Embedded payload too large: "+key);w.WriteLine();
                return new ProjectPayloadRef{SourceFile=targetProjectFile,ValueOffset=valueOffset,ValueLength=(int)(valueEnd-valueOffset)};
            }
            ProjectPayloadRef Base64String(string key,string value)
            {
                w.Write(key);w.Write('=');w.Flush();long valueOffset=w.BaseStream.Position;w.Write(value??string.Empty);w.Flush();long valueEnd=w.BaseStream.Position;
                if(valueEnd-valueOffset>int.MaxValue)throw new IOException("Embedded payload too large: "+key);w.WriteLine();
                return new ProjectPayloadRef{SourceFile=targetProjectFile,ValueOffset=valueOffset,ValueLength=(int)(valueEnd-valueOffset)};
            }
            ProjectPayloadRef RawPayload(string key,ProjectPayloadRef payload)
            {
                if(payload==null||payload.ValueLength<0||string.IsNullOrWhiteSpace(payload.SourceFile)||!File.Exists(payload.SourceFile))throw new FileNotFoundException("Embedded project payload source is unavailable: "+key,payload?.SourceFile);
                string sourceFile=payload.SourceFile;long sourceOffset=payload.ValueOffset;w.Write(key);w.Write('=');w.Flush();long newOffset=w.BaseStream.Position;
                FileStream src=null;bool ownsSource=false;
                try
                {
                    string sourceFull=Path.GetFullPath(sourceFile);
                    if(sharedProjectPayloadStream!=null&&sourceFull.Equals(currentProjectPayloadSource,StringComparison.OrdinalIgnoreCase))src=sharedProjectPayloadStream;
                    else{src=new FileStream(sourceFull,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,4*1024*1024,FileOptions.RandomAccess);ownsSource=true;}
                    src.Seek(sourceOffset,SeekOrigin.Begin);int remaining=payload.ValueLength;
                    while(remaining>0){int n=src.Read(rawCopyBuffer,0,Math.Min(rawCopyBuffer.Length,remaining));if(n<=0)throw new EndOfStreamException("Embedded project payload ended early: "+key);w.BaseStream.Write(rawCopyBuffer,0,n);remaining-=n;}
                }
                finally{if(ownsSource)src?.Dispose();}
                w.WriteLine();return new ProjectPayloadRef{SourceFile=targetProjectFile,ValueOffset=newOffset,ValueLength=payload.ValueLength};
            }
            void EmbeddedSection(string name,Dictionary<string,string> loaded,Dictionary<string,ProjectPayloadRef> lazy,Dictionary<string,string> pending,Dictionary<string,ProjectPayloadRef> nextLazy,bool loadedIsBase64)
            {
                Section(name);
                foreach(string key in ProjectPayloadKeys(loaded,lazy,pending).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray())
                {
                    if(loaded.TryGetValue(key,out string value))
                    {
                        string b64=loadedIsBase64?value:Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
                        nextLazy[key]=Base64String(key,b64);
                    }
                    else if(pending.TryGetValue(key,out string file))
                    {
                        if(!File.Exists(file))throw new FileNotFoundException("Staged embedded source is unavailable: "+key,file);
                        nextLazy[key]=Base64File(key,file,!loadedIsBase64);
                    }
                    else if(lazy.TryGetValue(key,out var payload))nextLazy[key]=RawPayload(key,payload);
                }
            }
            Section("Project");A("FormatVersion",p.FormatVersion);A("Kind",p.Kind);A("Name",p.Name);A("Root",p.Root);A("CreatedUtc",p.CreatedUtc);A("LastSavedUtc",p.LastSavedUtc);
            Section("ModInfo");A("Id",p.ModId);A("Version",p.Version);A("Author",p.Author);A("TargetGameVersion",p.TargetGameVersion);A("Description",p.Description);A("Tags",p.Tags);A("Requirements",p.Requirements);A("RequirementNames",p.RequirementNames);
            Section("Region");A("DisplayName",p.RegionDisplayName);A("Acronym",p.Acronym);Section("Arena");A("Name",p.ArenaName);
            Section("Features");A("CustomDecals",p.CustomDecals);A("CustomIllustrations",p.CustomIllustrations);A("CustomSfx",p.CustomSfx);A("CustomMusic",p.CustomMusic);A("CustomPalettes",p.CustomPalettes);A("CustomText",p.CustomText);A("CustomGates",p.CustomGates);
            Section("Paths");A("WorldFile",ProjectRelative(p,p.WorldFile));A("WorldBaseFile",ProjectRelative(p,p.WorldBaseFile));A("WorldPatchFile",ProjectRelative(p,p.WorldPatchFile));A("RoomFolder",ProjectRelative(p,p.RoomFolder));A("GateFolder",ProjectRelative(p,p.GateFolder));A("ArenaFolder",ProjectRelative(p,p.ArenaFolder));A("AuthoringFolder",string.Empty);A("RainWorldRoot",p.RainWorldRoot);
            Section("WorldFiles");A("MapTxt",ProjectRelative(p,p.MapTxt));A("MapPng",ProjectRelative(p,p.MapPng));A("MapImageTxt",ProjectRelative(p,p.MapImageTxt));A("Properties",ProjectRelative(p,p.PropertiesFile));A("DisplayName",ProjectRelative(p,p.DisplayNameFile));A("RegionsPatch",ProjectRelative(p,p.RegionsPatchFile));A("GateLocks",ProjectRelative(p,p.GateLocksFile));
            Section("ProjectWorlds");foreach(var kv in p.ProjectWorlds.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase)){string v=ProjectIsSessionAuthoringPath(kv.Value)?ProjectDurableWorldPathForSessionView(p,kv.Key):kv.Value;A(kv.Key,ProjectRelative(p,v));}
            Section("LevelSources");foreach(var kv in p.LevelSources.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))if(!ProjectHasEmbeddedLevel(p,kv.Key))A(kv.Key,ProjectRelative(p,kv.Value));
            Section("Lightmaps");foreach(var kv in p.LevelLightmaps.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))if(!ProjectHasEmbeddedLight(p,kv.Key))A(kv.Key,ProjectRelative(p,kv.Value));
            Section("RoomSettings");foreach(var kv in p.LevelSettings.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))if(!ProjectHasEmbeddedSettings(p,kv.Key))A(kv.Key,ProjectRelative(p,kv.Value));
            Section("CampaignRoomSettings");foreach(var kv in p.LevelCampaignSettings.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))if(!ProjectHasEmbeddedCampaignSettings(p,kv.Key))A(kv.Key,ProjectRelative(p,kv.Value));
            // v5 keeps all small open-time metadata before the giant embedded payloads. Combined
            // with the footer payload index below, cold project open no longer has to scan hundreds
            // of MiB of Base64 just to discover room offsets. This is project-file structure, not a cache.
            string lastLevelValue=ProjectTryEmbeddedRoomNameForPath(p,p.LastLevel,out string embeddedLast)?"@embedded:"+embeddedLast:ProjectRelative(p,p.LastLevel);
            Section("WorldLayouts");foreach(var kv in p.WorldLayouts.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))A(kv.Key,Convert.ToBase64String(Encoding.UTF8.GetBytes(kv.Value??string.Empty)));
            Section("Echoes");foreach(var kv in p.Echoes.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))A(kv.Key,Convert.ToBase64String(Encoding.UTF8.GetBytes(ProjectEchoToJson(kv.Value))));
            Section("EchoSongs");if(p.EchoSongs.Count>0)A("Songs",Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(p.EchoSongs))));
            Section("Editor");A("LastLevel",lastLevelValue);A("LastWorld",ProjectRelative(p,p.LastWorld));A("LastEditorTab",p.LastEditorTab);
            Section("PreviewCacheIndex");
            foreach(var item in p.PreviewCache.Values.OrderBy(x=>x.Id,StringComparer.OrdinalIgnoreCase))if(File.Exists(item.FilePath))
            {
                try{item.RawBytes=new FileInfo(item.FilePath).Length;}catch{continue;}
                string room64=Convert.ToBase64String(Encoding.UTF8.GetBytes(item.RoomName??string.Empty));
                A(item.Id,string.Join("|",room64,item.CameraIndex.ToString(CultureInfo.InvariantCulture),item.CameraCount.ToString(CultureInfo.InvariantCulture),item.SourceHash??string.Empty,item.LastUsedUtcTicks.ToString(CultureInfo.InvariantCulture),item.RawBytes.ToString(CultureInfo.InvariantCulture)));
            }
            EmbeddedSection("EmbeddedLevels",p.EmbeddedLevelText,p.LazyEmbeddedLevels,p.PendingEmbeddedLevelFiles,nextLazyLevels,false);
            EmbeddedSection("EmbeddedLights",p.EmbeddedLightPng,p.LazyEmbeddedLights,p.PendingEmbeddedLightFiles,nextLazyLights,true);
            EmbeddedSection("EmbeddedRoomSettings",p.EmbeddedSettingsText,p.LazyEmbeddedSettings,p.PendingEmbeddedSettingsFiles,nextLazySettings,false);
            EmbeddedSection("EmbeddedCampaignRoomSettings",p.EmbeddedCampaignSettingsText,p.LazyEmbeddedCampaignSettings,p.PendingEmbeddedCampaignSettingsFiles,nextLazyCampaignSettings,false);
            Section("EmbeddedProjectFiles");
            foreach(string key in (p.Kind==RexProjectKind.World?Array.Empty<string>():p.LazyEmbeddedProjectFiles.Keys.Concat(p.PendingEmbeddedProjectFiles.Keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray()))
            {
                string diskKey=Convert.ToHexString(Encoding.UTF8.GetBytes(key));
                if(p.PendingEmbeddedProjectFiles.TryGetValue(key,out string file)&&File.Exists(file))nextLazyProjectFiles[key]=Base64File(diskKey,file);
                else if(p.LazyEmbeddedProjectFiles.TryGetValue(key,out var payload))
                {
                    w.Write(diskKey);w.Write('=');w.Flush();long newOffset=w.BaseStream.Position;
                    string sourceFile=payload.SourceFile;long sourceOffset=payload.ValueOffset;FileStream src=null;bool owns=false;
                    try
                    {
                        string sourceFull=Path.GetFullPath(sourceFile);if(sharedProjectPayloadStream!=null&&sourceFull.Equals(currentProjectPayloadSource,StringComparison.OrdinalIgnoreCase))src=sharedProjectPayloadStream;
                        else{src=new FileStream(sourceFull,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,4*1024*1024,FileOptions.RandomAccess);owns=true;}
                        src.Seek(sourceOffset,SeekOrigin.Begin);int remaining=payload.ValueLength;while(remaining>0){int n=src.Read(rawCopyBuffer,0,Math.Min(rawCopyBuffer.Length,remaining));if(n<=0)throw new EndOfStreamException("Embedded project file ended early: "+key);w.BaseStream.Write(rawCopyBuffer,0,n);remaining-=n;}
                    }
                    finally{if(owns)src?.Dispose();}
                    w.WriteLine();nextLazyProjectFiles[key]=new ProjectPayloadRef{SourceFile=targetProjectFile,ValueOffset=newOffset,ValueLength=payload.ValueLength};
                }
            }
            Section("PreviewCacheData");
            if(embedPreviewCacheData)
                foreach(var item in p.PreviewCache.Values.OrderBy(x=>x.Id,StringComparer.OrdinalIgnoreCase))if(File.Exists(item.FilePath))Base64File(item.Id,item.FilePath);

            // Footer-addressed payload index. Opening v5 projects reads the small metadata prefix,
            // seeks straight here, and restores every lazy room/light/settings slice without walking
            // through the Base64 bodies. Explicit Save/normal writes also compact any older layout.
            w.WriteLine();w.Flush();long payloadIndexOffset=w.BaseStream.Position;w.WriteLine("[PayloadIndex]");
            void PayloadIndex(char type,Dictionary<string,ProjectPayloadRef> items)
            {
                foreach(var kv in items.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))
                {
                    string keyHex=Convert.ToHexString(Encoding.UTF8.GetBytes(kv.Key));
                    w.Write(type);w.Write('|');w.Write(keyHex);w.Write('|');w.Write(kv.Value.ValueOffset.ToString(CultureInfo.InvariantCulture));w.Write('|');w.WriteLine(kv.Value.ValueLength.ToString(CultureInfo.InvariantCulture));
                }
            }
            PayloadIndex('L',nextLazyLevels);PayloadIndex('P',nextLazyLights);PayloadIndex('S',nextLazySettings);PayloadIndex('C',nextLazyCampaignSettings);PayloadIndex('F',nextLazyProjectFiles);
            w.Write("# REX_PAYLOAD_INDEX_OFFSET=");w.WriteLine(payloadIndexOffset.ToString(CultureInfo.InvariantCulture));
        }
        }
        finally
        {
            // The old manifest can also be the backing store for lazy embedded payloads. It must be
            // fully closed before replacing the .RE on Windows; keeping our own read handle alive
            // through File.Move made otherwise writable projects fail with Access denied/sharing errors.
            sharedProjectPayloadStream?.Dispose();
        }
        File.Move(tmp,targetProjectFile,true);
        if(relocatedFrom.Length>0&&!relocatedFrom.Equals(targetProjectFile,StringComparison.OrdinalIgnoreCase))try{File.Delete(relocatedFrom);}catch{}
        void CommitPayloads(Dictionary<string,string> loaded,Dictionary<string,ProjectPayloadRef> lazy,Dictionary<string,string> pending,Dictionary<string,ProjectPayloadRef> next)
        {
            loaded.Clear();pending.Clear();lazy.Clear();foreach(var kv in next){kv.Value.SourceFile=p.ProjectFile;lazy[kv.Key]=kv.Value;}
        }
        CommitPayloads(p.EmbeddedLevelText,p.LazyEmbeddedLevels,p.PendingEmbeddedLevelFiles,nextLazyLevels);
        CommitPayloads(p.EmbeddedLightPng,p.LazyEmbeddedLights,p.PendingEmbeddedLightFiles,nextLazyLights);
        CommitPayloads(p.EmbeddedSettingsText,p.LazyEmbeddedSettings,p.PendingEmbeddedSettingsFiles,nextLazySettings);
        CommitPayloads(p.EmbeddedCampaignSettingsText,p.LazyEmbeddedCampaignSettings,p.PendingEmbeddedCampaignSettingsFiles,nextLazyCampaignSettings);
        p.PendingEmbeddedProjectFiles.Clear();p.LazyEmbeddedProjectFiles.Clear();foreach(var kv in nextLazyProjectFiles){kv.Value.SourceFile=p.ProjectFile;p.LazyEmbeddedProjectFiles[kv.Key]=kv.Value;}
        ProjectTouchRecent(p.ProjectFile);
    }

    private static bool ProjectTryReadPayloadIndexOffset(string path,out long indexOffset)
    {
        indexOffset=0;
        try
        {
            path=Path.GetFullPath(path);using var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,4096,FileOptions.RandomAccess);
            if(fs.Length<=0)return false;int tail=(int)Math.Min(1024,fs.Length);byte[] bytes=new byte[tail];fs.Seek(-tail,SeekOrigin.End);int got=0;while(got<tail){int n=fs.Read(bytes,got,tail-got);if(n<=0)break;got+=n;}
            string text=Encoding.UTF8.GetString(bytes,0,got),tag="# REX_PAYLOAD_INDEX_OFFSET=";int at=text.LastIndexOf(tag,StringComparison.Ordinal);if(at<0)return false;
            int start=at+tag.Length,end=start;while(end<text.Length&&char.IsDigit(text[end]))end++;
            if(end<=start||!long.TryParse(text[start..end],NumberStyles.Integer,CultureInfo.InvariantCulture,out indexOffset))return false;
            return indexOffset>0&&indexOffset<fs.Length;
        }
        catch{indexOffset=0;return false;}
    }

    private static Dictionary<string,string> ProjectReadKvIndexed(string path,RexProject payloadOwner,long indexOffset)
    {
        var d=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);string sec=string.Empty;path=Path.GetFullPath(path);
        using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,64*1024,FileOptions.SequentialScan))
        using(var r=new StreamReader(fs,Encoding.UTF8,true,64*1024,false))
        {
            string line;while((line=r.ReadLine())!=null)
            {
                string head=line.Trim();if(head.Length==0||head.StartsWith("#")||head.StartsWith(";"))continue;
                if(head.StartsWith("[")&&head.Contains(']'))
                {
                    int close=head.IndexOf(']');sec=head[1..close].Trim();
                    if(sec.Equals("EmbeddedLevels",StringComparison.OrdinalIgnoreCase)||sec.Equals("EmbeddedLights",StringComparison.OrdinalIgnoreCase)||
                       sec.Equals("EmbeddedRoomSettings",StringComparison.OrdinalIgnoreCase)||sec.Equals("EmbeddedCampaignRoomSettings",StringComparison.OrdinalIgnoreCase)||
                       sec.Equals("EmbeddedProjectFiles",StringComparison.OrdinalIgnoreCase)||sec.Equals("PreviewCacheData",StringComparison.OrdinalIgnoreCase)||sec.Equals("PayloadIndex",StringComparison.OrdinalIgnoreCase))break;
                    continue;
                }
                int eq=line.IndexOf('=');if(eq<=0)continue;string key=line[..eq].Trim();if(key.Length==0)continue;
                d[sec+"."+key]=ProjectUnescape(line[(eq+1)..].Trim());
            }
        }
        if(payloadOwner==null)return d;
        using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,64*1024,FileOptions.RandomAccess))
        {
            fs.Seek(indexOffset,SeekOrigin.Begin);using var r=new StreamReader(fs,Encoding.UTF8,false,64*1024,false);string line;bool inIndex=false;
            while((line=r.ReadLine())!=null)
            {
                string t=line.Trim();if(t.Length==0)continue;if(t.StartsWith("# REX_PAYLOAD_INDEX_OFFSET=",StringComparison.Ordinal))break;
                if(!inIndex){if(t.Equals("[PayloadIndex]",StringComparison.OrdinalIgnoreCase))inIndex=true;continue;}
                string[] q=t.Split('|');if(q.Length!=4||q[0].Length!=1||!long.TryParse(q[2],NumberStyles.Integer,CultureInfo.InvariantCulture,out long off)||
                    !int.TryParse(q[3],NumberStyles.Integer,CultureInfo.InvariantCulture,out int len)||off<0||len<0)continue;
                string key;try{key=Encoding.UTF8.GetString(Convert.FromHexString(q[1]));}catch{continue;}if(key.Length==0)continue;
                Dictionary<string,ProjectPayloadRef> target=q[0][0] switch{'L'=>payloadOwner.LazyEmbeddedLevels,'P'=>payloadOwner.LazyEmbeddedLights,'S'=>payloadOwner.LazyEmbeddedSettings,'C'=>payloadOwner.LazyEmbeddedCampaignSettings,'F'=>payloadOwner.LazyEmbeddedProjectFiles,_=>null};
                if(target!=null)target[key]=new ProjectPayloadRef{SourceFile=path,ValueOffset=off,ValueLength=len};
            }
        }
        return d;
    }

    private static Dictionary<string,string> ProjectReadKv(string path,RexProject payloadOwner=null)
    {
        path=Path.GetFullPath(path);if(ProjectTryReadPayloadIndexOffset(path,out long indexedOffset))return ProjectReadKvIndexed(path,payloadOwner,indexedOffset);
        var d=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);string sec=string.Empty;
        using var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1024*1024,FileOptions.SequentialScan);
        byte[] io=new byte[1024*1024],prefix=new byte[8192];long pos=0,lineStart=0;int prefixLen=0;byte previous=0;

        string ReadRange(long offset,int length)
        {
            if(length<=0)return string.Empty;byte[] bytes=new byte[length];using var rf=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,Math.Min(1024*1024,Math.Max(4096,length)),FileOptions.RandomAccess);
            rf.Seek(offset,SeekOrigin.Begin);int got=0;while(got<length){int n=rf.Read(bytes,got,length-got);if(n<=0)break;got+=n;}return got==length?Encoding.UTF8.GetString(bytes):string.Empty;
        }
        Dictionary<string,ProjectPayloadRef> PayloadMap(string section)
        {
            if(payloadOwner==null)return null;
            if(section.Equals("EmbeddedLevels",StringComparison.OrdinalIgnoreCase))return payloadOwner.LazyEmbeddedLevels;
            if(section.Equals("EmbeddedLights",StringComparison.OrdinalIgnoreCase))return payloadOwner.LazyEmbeddedLights;
            if(section.Equals("EmbeddedRoomSettings",StringComparison.OrdinalIgnoreCase))return payloadOwner.LazyEmbeddedSettings;
            if(section.Equals("EmbeddedCampaignRoomSettings",StringComparison.OrdinalIgnoreCase))return payloadOwner.LazyEmbeddedCampaignSettings;
            if(section.Equals("EmbeddedProjectFiles",StringComparison.OrdinalIgnoreCase))return payloadOwner.LazyEmbeddedProjectFiles;
            return null;
        }
        bool ProcessLine(long lineEnd)
        {
            long lineLength=Math.Max(0,lineEnd-lineStart);if(lineLength==0)return false;
            int visible=Math.Min(prefixLen,prefix.Length);string head=Encoding.UTF8.GetString(prefix,0,visible).Trim();if(head.Length==0||head.StartsWith("#")||head.StartsWith(";"))return false;
            if(head.StartsWith("[")&&head.Contains(']'))
            {
                int close=head.IndexOf(']');sec=head[1..close].Trim();return sec.Equals("PreviewCacheData",StringComparison.OrdinalIgnoreCase);
            }
            int eq=-1;for(int i=0;i<visible;i++)if(prefix[i]==(byte)'='){eq=i;break;}if(eq<=0)return false;
            string key=Encoding.UTF8.GetString(prefix,0,eq).Trim();if(key.Length==0)return false;long valueOffset=lineStart+eq+1,valueLength64=lineEnd-valueOffset;if(valueLength64<0||valueLength64>int.MaxValue)return false;int valueLength=(int)valueLength64;
            bool isPayloadSection=sec.Equals("EmbeddedLevels",StringComparison.OrdinalIgnoreCase)||sec.Equals("EmbeddedLights",StringComparison.OrdinalIgnoreCase)||sec.Equals("EmbeddedRoomSettings",StringComparison.OrdinalIgnoreCase)||sec.Equals("EmbeddedCampaignRoomSettings",StringComparison.OrdinalIgnoreCase)||sec.Equals("EmbeddedProjectFiles",StringComparison.OrdinalIgnoreCase);
            if(isPayloadSection)
            {
                var payloads=PayloadMap(sec);
                if(payloads!=null)
                {
                    string payloadKey=key;
                    if(sec.Equals("EmbeddedProjectFiles",StringComparison.OrdinalIgnoreCase))try{payloadKey=Encoding.UTF8.GetString(Convert.FromHexString(key));}catch{return false;}
                    payloads[payloadKey]=new ProjectPayloadRef{SourceFile=path,ValueOffset=valueOffset,ValueLength=valueLength};
                }
                return false;
            }
            string rawValue;
            if(lineLength<=visible)rawValue=Encoding.UTF8.GetString(prefix,eq+1,Math.Max(0,(int)lineLength-eq-1));
            else rawValue=ReadRange(valueOffset,valueLength);
            d[sec+"."+key]=ProjectUnescape(rawValue.Trim());return false;
        }

        int nread;bool stop=false;
        while(!stop&&(nread=fs.Read(io,0,io.Length))>0)
        {
            int cursor=0;
            while(cursor<nread&&!stop)
            {
                // Giant embedded Base64 values are single lines. Searching each 1 MiB block for
                // newline in bulk avoids a managed branch for every byte of a 500 MiB project.
                int newline=Array.IndexOf(io,(byte)'\n',cursor,nread-cursor);int endIndex=newline>=0?newline:nread;int segment=endIndex-cursor;
                if(segment>0&&prefixLen<prefix.Length)
                {
                    int copy=Math.Min(segment,prefix.Length-prefixLen);Buffer.BlockCopy(io,cursor,prefix,prefixLen,copy);prefixLen+=copy;
                }
                if(segment>0)previous=io[endIndex-1];pos+=segment;cursor=endIndex;
                if(newline>=0)
                {
                    long end=pos-(previous==(byte)'\r'?1:0);stop=ProcessLine(end);pos++;lineStart=pos;prefixLen=0;previous=(byte)'\n';cursor++;
                }
            }
        }
        if(!stop&&lineStart<pos)ProcessLine(pos-(previous==(byte)'\r'?1:0));
        return d;
    }

    private static bool ProjectReadBool(Dictionary<string,string> d,string k,bool def)=>d.TryGetValue(k,out var s)&&bool.TryParse(s,out var v)?v:def;
    private static string ProjectReadString(Dictionary<string,string> d,string k,string def)=>d.TryGetValue(k,out var s)?s:def;

    private static RexProject ProjectLoadFile(string path)
    {
        long loadStarted=Environment.TickCount64;path=Path.GetFullPath(path);long projectBytes=0;try{projectBytes=new FileInfo(path).Length;}catch{}
        var p=new RexProject{ProjectFile=path,Root=Path.GetDirectoryName(path)??string.Empty};var d=ProjectReadKv(path,p);
        string storedRoot=ProjectReadString(d,"Project.Root",string.Empty);
        if(!string.IsNullOrWhiteSpace(storedRoot))
        {
            try
            {
                string resolvedRoot=Path.IsPathRooted(storedRoot)?Path.GetFullPath(storedRoot):Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)??string.Empty,storedRoot.Replace('/',Path.DirectorySeparatorChar)));
                if(Directory.Exists(resolvedRoot))p.Root=resolvedRoot;
            }
            catch{}
        }
        // Legacy projects keep their .RE inside the mod folder; move it to AppData on open
        // (byte-identical copy, lazy payload refs retargeted) so it stops being exposed.
        ProjectMigrateReToAppData(p);
        ProjectResetSessionMaterialization(p);
        if(int.TryParse(ProjectReadString(d,"Project.FormatVersion","1"),out int fv))p.FormatVersion=fv;
        if(Enum.TryParse(ProjectReadString(d,"Project.Kind","World"),true,out RexProjectKind k))p.Kind=k;
        p.Name=ProjectReadString(d,"Project.Name",p.Name);p.ModId=ProjectReadString(d,"ModInfo.Id",p.ModId);p.Version=ProjectReadString(d,"ModInfo.Version",p.Version);p.Author=ProjectReadString(d,"ModInfo.Author",p.Author);
        p.TargetGameVersion=ProjectReadString(d,"ModInfo.TargetGameVersion",p.TargetGameVersion);p.Description=ProjectReadString(d,"ModInfo.Description",p.Description);p.Tags=ProjectReadString(d,"ModInfo.Tags",p.Tags);p.Requirements=ProjectReadString(d,"ModInfo.Requirements",p.Requirements);p.RequirementNames=ProjectReadString(d,"ModInfo.RequirementNames",p.RequirementNames);
        p.RegionDisplayName=ProjectReadString(d,"Region.DisplayName",p.RegionDisplayName);p.Acronym=ProjectNormalizeAcronym(ProjectReadString(d,"Region.Acronym",p.Acronym));p.ArenaName=ProjectReadString(d,"Arena.Name",p.ArenaName);
        p.CustomDecals=ProjectReadBool(d,"Features.CustomDecals",false);p.CustomIllustrations=ProjectReadBool(d,"Features.CustomIllustrations",false);p.CustomSfx=ProjectReadBool(d,"Features.CustomSfx",false);p.CustomMusic=ProjectReadBool(d,"Features.CustomMusic",false);p.CustomPalettes=ProjectReadBool(d,"Features.CustomPalettes",false);p.CustomText=ProjectReadBool(d,"Features.CustomText",false);p.CustomGates=ProjectReadBool(d,"Features.CustomGates",false);
        p.WorldFile=ProjectResolve(p,ProjectReadString(d,"Paths.WorldFile",string.Empty));p.WorldBaseFile=ProjectResolve(p,ProjectReadString(d,"Paths.WorldBaseFile",string.Empty));p.WorldPatchFile=ProjectResolve(p,ProjectReadString(d,"Paths.WorldPatchFile",string.Empty));p.RoomFolder=ProjectResolve(p,ProjectReadString(d,"Paths.RoomFolder",string.Empty));p.GateFolder=ProjectResolve(p,ProjectReadString(d,"Paths.GateFolder",string.Empty));p.ArenaFolder=ProjectResolve(p,ProjectReadString(d,"Paths.ArenaFolder",string.Empty));p.AuthoringFolder=ProjectResolve(p,ProjectReadString(d,"Paths.AuthoringFolder",string.Empty));
        p.MapTxt=ProjectResolve(p,ProjectReadString(d,"WorldFiles.MapTxt",string.Empty));p.MapPng=ProjectResolve(p,ProjectReadString(d,"WorldFiles.MapPng",string.Empty));p.MapImageTxt=ProjectResolve(p,ProjectReadString(d,"WorldFiles.MapImageTxt",string.Empty));p.PropertiesFile=ProjectResolve(p,ProjectReadString(d,"WorldFiles.Properties",string.Empty));p.DisplayNameFile=ProjectResolve(p,ProjectReadString(d,"WorldFiles.DisplayName",string.Empty));p.RegionsPatchFile=ProjectResolve(p,ProjectReadString(d,"WorldFiles.RegionsPatch",string.Empty));p.GateLocksFile=ProjectResolve(p,ProjectReadString(d,"WorldFiles.GateLocks",string.Empty));
        foreach(var kv in d)
        {
            if(kv.Key.StartsWith("ProjectWorlds.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["ProjectWorlds.".Length..];if(n.Length>0){string mapped=ProjectResolve(p,kv.Value);if(ProjectIsForeignSessionAuthoringPath(p,mapped))mapped=ProjectDurableWorldPathForSessionView(p,n);p.ProjectWorlds[n]=mapped;}}
            else if(kv.Key.StartsWith("LevelSources.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["LevelSources.".Length..];if(n.Length>0)p.LevelSources[n]=ProjectResolve(p,kv.Value);}
            else if(kv.Key.StartsWith("Lightmaps.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["Lightmaps.".Length..];if(n.Length>0)p.LevelLightmaps[n]=ProjectResolve(p,kv.Value);}
            else if(kv.Key.StartsWith("RoomSettings.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["RoomSettings.".Length..];if(n.Length>0)p.LevelSettings[n]=ProjectResolve(p,kv.Value);}
            else if(kv.Key.StartsWith("CampaignRoomSettings.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["CampaignRoomSettings.".Length..];if(n.Length>0)p.LevelCampaignSettings[n]=ProjectResolve(p,kv.Value);}
            else if(kv.Key.StartsWith("WorldLayouts.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["WorldLayouts.".Length..];try{if(n.Length>0)p.WorldLayouts[n]=Encoding.UTF8.GetString(Convert.FromBase64String(kv.Value));}catch{}}
            else if(kv.Key.StartsWith("Echoes.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["Echoes.".Length..];try{ProjectEchoFromJson(n,Encoding.UTF8.GetString(Convert.FromBase64String(kv.Value)),p.Echoes);}catch{}}
            else if(kv.Key.Equals("EchoSongs.Songs",StringComparison.OrdinalIgnoreCase)){try{var list=JsonSerializer.Deserialize<List<string>>(Encoding.UTF8.GetString(Convert.FromBase64String(kv.Value)));if(list!=null)foreach(string s in list)if(!string.IsNullOrWhiteSpace(s)&&!p.EchoSongs.Contains(s,StringComparer.OrdinalIgnoreCase))p.EchoSongs.Add(s.Trim());}catch{}}
            else if(kv.Key.StartsWith("EmbeddedLevels.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["EmbeddedLevels.".Length..];try{if(n.Length>0)p.EmbeddedLevelText[n]=Encoding.UTF8.GetString(Convert.FromBase64String(kv.Value));}catch{}}
            else if(kv.Key.StartsWith("EmbeddedLights.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["EmbeddedLights.".Length..];if(n.Length>0)p.EmbeddedLightPng[n]=kv.Value;}
            else if(kv.Key.StartsWith("EmbeddedRoomSettings.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["EmbeddedRoomSettings.".Length..];try{if(n.Length>0)p.EmbeddedSettingsText[n]=Encoding.UTF8.GetString(Convert.FromBase64String(kv.Value));}catch{}}
            else if(kv.Key.StartsWith("EmbeddedCampaignRoomSettings.",StringComparison.OrdinalIgnoreCase)){string n=kv.Key["EmbeddedCampaignRoomSettings.".Length..];try{if(n.Length>0)p.EmbeddedCampaignSettingsText[n]=Encoding.UTF8.GetString(Convert.FromBase64String(kv.Value));}catch{}}
        }
        string lastRaw=ProjectReadString(d,"Editor.LastLevel",string.Empty);p.LastWorld=ProjectResolve(p,ProjectReadString(d,"Editor.LastWorld",string.Empty));p.LastEditorTab=ProjectReadString(d,"Editor.LastEditorTab",p.LastEditorTab);p.RainWorldRoot=ProjectReadString(d,"Paths.RainWorldRoot",string.Empty);
        p.CreatedUtc=ProjectReadString(d,"Project.CreatedUtc",string.Empty);p.LastSavedUtc=ProjectReadString(d,"Project.LastSavedUtc",string.Empty);ProjectEnsureCanonicalPaths(p);
        // Recreate only a disposable session view from the single .RE. Saved project files always
        // overwrite source-tree snapshots copied during canonical-path setup.
        ProjectMaterializeEmbeddedProjectFiles(p);ProjectEnsureCanonicalPaths(p);

        // Repair manifests written by the broken backing-path path: the project manifest/scratch
        // itself must never survive as a room source. Keep the room key so an embedded payload with
        // the same name can still be selected as the reopen target.
        string repairedRoom=string.Empty;
        foreach(var bad in p.LevelSources.Where(x=>ProjectIsManifestOrScratchLevelPath(p,x.Value)).ToArray())
        {
            if(repairedRoom.Length==0&&ProjectHasEmbeddedLevel(p,bad.Key))repairedRoom=bad.Key;
            p.LevelSources.Remove(bad.Key);
        }
        foreach(string key in p.LevelLightmaps.Where(x=>ProjectIsManifestOrScratchLevelPath(p,x.Value)).Select(x=>x.Key).ToArray())p.LevelLightmaps.Remove(key);
        foreach(string key in p.LevelSettings.Where(x=>ProjectIsManifestOrScratchLevelPath(p,x.Value)).Select(x=>x.Key).ToArray())p.LevelSettings.Remove(key);
        foreach(string key in p.LevelCampaignSettings.Where(x=>ProjectIsManifestOrScratchLevelPath(p,x.Value)).Select(x=>x.Key).ToArray())p.LevelCampaignSettings.Remove(key);

        // Legacy path-based LevelSources stay path-based during cold open. Migrating every external
        // room here used to read and embed the whole region before the UI could appear. A room is
        // migrated only when it is actually edited/saved, so old projects remain compatible without
        // turning project activation into a bulk-import operation.
        if(lastRaw.StartsWith("@embedded:",StringComparison.OrdinalIgnoreCase))
        {
            string n=lastRaw[10..];p.LastLevel=ProjectRoomCachePath(p,n);
        }
        else
        {
            string resolvedLast=ProjectResolve(p,lastRaw);
            p.LastLevel=ProjectIsManifestOrScratchLevelPath(p,resolvedLast)?string.Empty:resolvedLast;
        }
        if(string.IsNullOrWhiteSpace(p.LastLevel))
        {
            string embedded=repairedRoom;
            if(string.IsNullOrWhiteSpace(embedded))embedded=ProjectPayloadKeys(p.EmbeddedLevelText,p.LazyEmbeddedLevels,p.PendingEmbeddedLevelFiles).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if(!string.IsNullOrWhiteSpace(embedded))p.LastLevel=ProjectRoomCachePath(p,embedded);
        }
        ProjectLoadPreviewCacheIndex(p,d);
        Log($"PROJECT cold load manifest={Path.GetFileName(path)} sizeMiB={projectBytes/1048576.0:F1} elapsedMs={Environment.TickCount64-loadStarted} lazyRooms={p.LazyEmbeddedLevels.Count} lazyLights={p.LazyEmbeddedLights.Count}");
        return p;
    }

    private static void ProjectLoadPreviewCacheIndex(RexProject p,Dictionary<string,string> d)
    {
        if(p==null||d==null)return;lock(projectManifestSync)
        {
            // Opening a project must never decode the potentially hundreds-of-MiB PreviewCacheData
            // payload. ProjectReadKv stops at that section. Restore only index entries whose local
            // working PNG already exists; missing cache frames are regenerated on demand.
            string folder=ProjectPreviewCacheFolder(p);
            foreach(var kv in d)
            {
                if(!kv.Key.StartsWith("PreviewCacheIndex.",StringComparison.OrdinalIgnoreCase))continue;
                string id=kv.Key["PreviewCacheIndex.".Length..],room=string.Empty;string[] q=kv.Value.Split('|');if(id.Length==0||q.Length<6)continue;
                try
                {
                    room=Encoding.UTF8.GetString(Convert.FromBase64String(q[0]));
                    if(!int.TryParse(q[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out int cam)||!int.TryParse(q[2],NumberStyles.Integer,CultureInfo.InvariantCulture,out int cc))continue;
                    long.TryParse(q[4],NumberStyles.Integer,CultureInfo.InvariantCulture,out long used);long.TryParse(q[5],NumberStyles.Integer,CultureInfo.InvariantCulture,out long bytes);
                    string fp=Path.Combine(folder,id+".png");if(!File.Exists(fp))continue;
                    try{bytes=new FileInfo(fp).Length;}catch{}
                    p.PreviewCache[id]=new ProjectPreviewCacheItem{Id=id,RoomName=room,CameraIndex=cam,CameraCount=cc,SourceHash=q[3],LastUsedUtcTicks=used,RawBytes=bytes,FilePath=fp};
                }catch{}
            }
            ProjectPrunePreviewCache(p);
        }
    }

    internal static string ProjectComputePreviewFingerprint(string sourceTxt,string settingsAnchor=null)
    {
        try
        {
            using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void AddFile(string fp)
            {
                byte[] marker=Encoding.UTF8.GetBytes("\nFILE:"+(Path.GetFileName(fp)??string.Empty)+"\n");
                sha.AppendData(marker);
                if(!string.IsNullOrWhiteSpace(fp)&&File.Exists(fp))
                {
                    using var fs=new FileStream(fp,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
                    byte[] buf=new byte[1024*1024];int n;
                    while((n=fs.Read(buf,0,buf.Length))>0)sha.AppendData(buf,0,n);
                }
            }
            AddFile(sourceTxt);AddFile(Path.ChangeExtension(sourceTxt,".png"));string a=string.IsNullOrWhiteSpace(settingsAnchor)?sourceTxt:settingsAnchor;string dir=Path.GetDirectoryName(a)??string.Empty,stem=Path.GetFileNameWithoutExtension(a)??string.Empty;AddFile(Path.Combine(dir,stem+"_settings.txt"));return Convert.ToHexString(sha.GetHashAndReset());
        }catch{return string.Empty;}
    }

    internal static bool ProjectTryGetPreviewCache(string roomName,string sourceTxt,int cameraCount,bool sourceDirty,out string[] cameraFiles,out bool exact)
    {
        if(prefs!=null&&!prefs.PreviewCacheEnabled){cameraFiles=Array.Empty<string>();exact=false;return false;}
        cameraFiles=new string[Math.Max(0,cameraCount)];exact=false;if(currentProject==null||cameraCount<=0)return false;lock(projectManifestSync)
        {
            string hash=sourceDirty?string.Empty:ProjectComputePreviewFingerprint(sourceTxt,sourceTxt);bool any=false,all=true;long now=DateTime.UtcNow.Ticks;
            for(int cam=0;cam<cameraCount;cam++){string id=ProjectPreviewCacheId(roomName,cam);if(currentProject.PreviewCache.TryGetValue(id,out var item)&&File.Exists(item.FilePath)){cameraFiles[cam]=item.FilePath;item.LastUsedUtcTicks=now;any=true;if(sourceDirty||item.CameraCount!=cameraCount||string.IsNullOrEmpty(hash)||!string.Equals(item.SourceHash,hash,StringComparison.OrdinalIgnoreCase))all=false;}else all=false;}
            exact=any&&all;return any;
        }
    }
    internal static void ProjectStorePreviewCacheFrame(string roomName,string sourceHash,int cameraIndex,int cameraCount,string pngPath)
    {
        if(prefs!=null&&!prefs.PreviewCacheEnabled)return;
        if(currentProject==null||string.IsNullOrWhiteSpace(roomName)||string.IsNullOrWhiteSpace(sourceHash)||!File.Exists(pngPath))return;lock(projectManifestSync)
        {string id=ProjectPreviewCacheId(roomName,cameraIndex),folder=ProjectPreviewCacheFolder(currentProject);Directory.CreateDirectory(folder);string dst=Path.Combine(folder,id+".png");File.Copy(pngPath,dst,true);long len=new FileInfo(dst).Length;currentProject.PreviewCache[id]=new ProjectPreviewCacheItem{Id=id,RoomName=roomName,CameraIndex=cameraIndex,CameraCount=cameraCount,SourceHash=sourceHash,LastUsedUtcTicks=DateTime.UtcNow.Ticks,RawBytes=len,FilePath=dst};ProjectPrunePreviewCache(currentProject);}
    }
    internal static void ProjectCommitPreviewCache(){if(currentProject==null)return;lock(projectManifestSync){ProjectPrunePreviewCache(currentProject);ProjectWriteReCore(currentProject,false);}}
    private static void ProjectDropPreviewCacheForRoom(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return;
        lock(projectManifestSync)
        {
            foreach(var item in p.PreviewCache.Values.Where(x=>string.Equals(x.RoomName,roomName,StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                p.PreviewCache.Remove(item.Id);
                try{if(File.Exists(item.FilePath))File.Delete(item.FilePath);}catch{}
            }
        }
    }

    private static string ProjectFirstExistingLevelSource(RexProject p)
    {
        if(p==null)return string.Empty;
        if(!string.IsNullOrWhiteSpace(p.LastLevel)&&!ProjectIsManifestOrScratchLevelPath(p,p.LastLevel)&&File.Exists(p.LastLevel))return p.LastLevel;
        if(!string.IsNullOrWhiteSpace(p.LastLevel))
        {
            string lastName=Path.GetFileNameWithoutExtension(p.LastLevel);
            if(!string.IsNullOrWhiteSpace(lastName)&&ProjectHasEmbeddedLevel(p,lastName))
            {
                string materialized=ProjectMaterializeEmbeddedRoom(p,lastName);if(File.Exists(materialized))return materialized;
            }
        }
        foreach(var kv in p.LevelSources.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))if(!ProjectIsManifestOrScratchLevelPath(p,kv.Value)&&File.Exists(kv.Value))return kv.Value;
        string first=ProjectPayloadKeys(p.EmbeddedLevelText,p.LazyEmbeddedLevels,p.PendingEmbeddedLevelFiles).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if(!string.IsNullOrWhiteSpace(first)){string materialized=ProjectMaterializeEmbeddedRoom(p,first);if(File.Exists(materialized))return materialized;}
        return string.Empty;
    }

    private static string ProjectCanonicalWorldPath(RexProject p)
    {
        if(p==null||p.Kind!=RexProjectKind.World)return string.Empty;
        ProjectEnsureCanonicalPaths(p);
        return !string.IsNullOrWhiteSpace(p.WorldFile)?Path.GetFullPath(p.WorldFile):string.Empty;
    }

    private static string ProjectWorldSavePathOrCurrent()
    {
        try
        {
            if(currentProject!=null&&currentProject.Kind==RexProjectKind.World&&!string.IsNullOrWhiteSpace(worldFilePath)&&File.Exists(worldFilePath))
            {
                if(ProjectIsSessionWorldView(currentProject,worldFilePath,out _))return Path.GetFullPath(worldFilePath);
                if(ProjectPathInside(currentProject.Root,worldFilePath))return Path.GetFullPath(worldFilePath);
            }
            string projectWorld=ProjectCanonicalWorldPath(currentProject);
            if(!string.IsNullOrWhiteSpace(projectWorld))return projectWorld;
        }
        catch{}
        return worldFilePath;
    }

    private static void ProjectPersistCurrentBeforeSwitch(RexProject incoming)
    {
        if(currentProject==null)return;
        try
        {
            bool same=incoming!=null&&!string.IsNullOrWhiteSpace(incoming.ProjectFile)&&string.Equals(Path.GetFullPath(currentProject.ProjectFile),Path.GetFullPath(incoming.ProjectFile),StringComparison.OrdinalIgnoreCase);
            if(!same)
            {
                // The 5-second writer must never make a fast project switch lose the last few
                // seconds of RoomSettings edits. Flush the currently selected campaign first.
                if(currentProject.Kind==RexProjectKind.World&&devTools.Initialized&&projectDevToolsAutosaveRevision!=devTools.Revision)
                {
                    string room=ProjectCurrentRoomNameForSave(currentProject);
                    if(!string.IsNullOrWhiteSpace(room)&&ProjectDevToolsImplicitSaveAllowed(room)&&ProjectWorldContainsRoomName(currentProject,room)&&ProjectSaveDevToolsSettingsForRoom(currentProject,room))
                        projectDevToolsAutosaveRevision=devTools.Revision;
                }
                ProjectWriteReDeferredWorldAutosave(currentProject);
            }
        }
        catch(Exception ex){Log("PROJECT persist before switch failed: "+ex.Message);}
    }

    private static void ProjectActivate(RexProject p,bool reopen=true)
    {
        long activationStamp=System.Diagnostics.Stopwatch.GetTimestamp();
        ProjectPersistCurrentBeforeSwitch(p);
        currentProject=p;ProjectTouchRecent(p.ProjectFile);
        projectDevToolsCampaign=string.Empty;projectDevToolsCampaignRoom=string.Empty;
        projectDevToolsAutosaveRevision=devTools.Revision;projectDevToolsAutosaveRoom=string.Empty;projectDevToolsAutosaveDocument=string.Empty;
        projectDevToolsAutosaveNextAt=ProjectDevToolsNow()+ProjectDevToolsAutosaveIntervalSeconds;
        devTools.Initialized=false;
        string savedTab=p.LastEditorTab;
        bool savedWorldTab=p.Kind==RexProjectKind.World&&savedTab.Equals(nameof(MainEditorTab.WorldEditor),StringComparison.OrdinalIgnoreCase);
        string savedLevel=reopen&&!savedWorldTab?ProjectFirstExistingLevelSource(p):string.Empty;
        projectActivationInProgress=true;
        try
        {
            ProjectEnsureCanonicalPaths(p);
            Log($"PROJECT external tree active root={ProjectWritableRoot(p)} | .RE={p.ProjectFile}");
            // Project activation is navigation, not a migration/reconcile pass. Modern editors open
            // the current external tree first and defer maintenance to the action that actually
            // changes that data. Gate/world reconcile still runs on Add Gate/config/capture/save.
            // Only invoke the legacy official-region workspace recovery if the recorded external
            // world is genuinely missing; an existing tree must never be recopied/reconciled here.
            if(p.Kind==RexProjectKind.World&&ProjectIsOfficialGameRegionAcronym(p.Acronym)
               &&(string.IsNullOrWhiteSpace(p.WorldFile)||!File.Exists(p.WorldFile)))
                ProjectEnsureExistingRegionWorkspace(p,p.Acronym,true);
            string wf=ProjectCanonicalWorldPath(p);
            if(p.Kind==RexProjectKind.World&&!string.IsNullOrWhiteSpace(savedTab)&&savedTab.Equals(nameof(MainEditorTab.WorldEditor),StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(p.LastWorld)&&File.Exists(p.LastWorld)&&ProjectPathInside(p.Root,p.LastWorld))wf=Path.GetFullPath(p.LastWorld);
            string wfSource=wf,wfEditor=p.Kind==RexProjectKind.World?ProjectWorldEditorPathForSource(p,wf):wf;
            if(p.Kind==RexProjectKind.World)
            {
                string wfAcr=WorldAcronymFromWorldFile(wfSource);string roomRoot=ProjectRoomReadRoot(p,wfAcr);
                if(!string.IsNullOrWhiteSpace(roomRoot)&&Directory.Exists(roomRoot))worldManualRoomDataRoot=roomRoot;
            }
            if(p.Kind==RexProjectKind.World&&File.Exists(wfEditor))
            {
                // LastWorld remains the real project/mod source. Official regions are displayed through
                // a disposable full-region session view, never persisted as the project's identity.
                p.LastWorld=wfSource;
                if(reopen&&savedWorldTab)WorldLoad(wfEditor);
                else
                {
                    // Opening a project back into Level Editor does not need to parse/resolve every
                    // World room first. Keep the canonical world identity but defer the expensive
                    // WorldLoad until the user actually enters World Editor. This is cold-path lazy
                    // work, not a cache and not a second-open shortcut.
                    WorldMapReset();WorldDisposePreviewCache();worldRooms.Clear();worldRoomByName.Clear();worldSelectedRoom=-1;
                    worldFilePath=Path.GetFullPath(wfEditor);string stem=Path.GetFileNameWithoutExtension(wfEditor);
                    worldRegion=stem.StartsWith("world_",StringComparison.OrdinalIgnoreCase)?stem[6..].ToUpperInvariant():stem.ToUpperInvariant();
                }
            }

            if(!reopen)
            {
                SetMainEditorTab(MainEditorTab.LevelEditor);
                return;
            }

            bool reopenWorld=p.Kind==RexProjectKind.World&&savedTab.Equals(nameof(MainEditorTab.WorldEditor),StringComparison.OrdinalIgnoreCase)&&File.Exists(wfEditor);
            if(reopenWorld)SetMainEditorTab(MainEditorTab.WorldEditor);
            else
            {
                SetMainEditorTab(MainEditorTab.LevelEditor);
                if(!string.IsNullOrWhiteSpace(savedLevel)&&File.Exists(savedLevel))core.ImGuiOpenPath(savedLevel);
            }
        }
        catch(Exception ex)
        {
            SetMainEditorTab(MainEditorTab.LevelEditor);
            Log("PROJECT activate: "+ex);
        }
        finally
        {
            // Opening is a read operation. The old path immediately rewrote the entire .RE here,
            // including re-Base64-encoding PreviewCacheData; a 500 MiB project effectively did a
            // full read + full write before becoming usable. Persist only when the user/editor
            // actually changes project state.
            projectActivationInProgress=false;
            double activationMs=(System.Diagnostics.Stopwatch.GetTimestamp()-activationStamp)*1000.0/System.Diagnostics.Stopwatch.Frequency;
            Log($"PROJECT activate end kind={p.Kind} acronym={p.Acronym} reopen={reopen} ms={activationMs:0.00}");
        }
    }

    private static void ProjectLoadDialog()
    {
        string initial=currentProject!=null?Path.GetDirectoryName(currentProject.ProjectFile)??string.Empty:Path.GetDirectoryName(core?.Document?.FilePath??string.Empty)??string.Empty;
        RexOpenFilePicker("Load Rain Editor Xtreme project",initial,new[]{".RE"},ProjectLoadPath);
    }

    private static void ProjectLoadPath(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return;
        RequestUnsavedAction("Load project",()=>ProjectLoadPathNow(path));
    }

    private static void ProjectLoadPathNow(string path)
    {
        try{WorldEndRenderedPreviewLevelMode();ProjectActivate(ProjectLoadFile(path));}
        catch(Exception ex){projectWizardStatus="Load Project failed: "+ex.Message;Log("PROJECT load failed: "+ex);}
    }

    private static void ProjectSave()
    {
        if(currentProject==null)
        {
            string fp=core?.Document?.FilePath??string.Empty;string initial=Path.GetDirectoryName(fp)??string.Empty;
            RexSaveFilePicker("Save Rain Editor Xtreme project",initial,"Project.RE",".RE",ProjectSaveNewAt);
            return;
        }
        try
        {
            // Explicit Save Project is an appropriate boundary for the expensive canonical map PNG.
            // Action-boundary autosave intentionally defers this work so huge regions stay interactive.
            if(currentProject.Kind==RexProjectKind.World&&worldDirtyMap)WorldSaveHudMap(false);
            if(core?.Document!=null&&mainEditorTab==MainEditorTab.LevelEditor)ProjectTrySaveCurrentLevelToRe(false);
            ProjectWriteRe(currentProject);projectWizardStatus="Project saved: "+currentProject.ProjectFile;
        }
        catch(Exception ex){projectWizardStatus="Save Project failed: "+ex.Message;Log("PROJECT save failed: "+ex);}
    }

    private static void ProjectSaveNewAt(string path)
    {
        try
        {
            currentProject=new RexProject{ProjectFile=path,Root=Path.GetDirectoryName(path)??string.Empty,Name=Path.GetFileNameWithoutExtension(path),LastLevel=core?.Document?.FilePath??string.Empty,LastWorld=worldFilePath};
            if(core?.Document!=null&&mainEditorTab==MainEditorTab.LevelEditor)ProjectTrySaveCurrentLevelToRe(false);
            ProjectWriteRe(currentProject);projectWizardStatus="Project saved: "+currentProject.ProjectFile;
        }
        catch(Exception ex){projectWizardStatus="Save Project failed: "+ex.Message;Log("PROJECT save failed: "+ex);}
    }

    private static string ProjectImportedWorldPatchBackupPath(RexProject p,string acronym)
    {
        string low=ProjectNormalizeAcronym(acronym).ToLowerInvariant();
        return p==null||low.Length==0?string.Empty:Path.Combine(ProjectWorkingFolder(p),".rex-authoring","imported-world-patches",low,"world_"+low+".txt");
    }

    private static bool ProjectLooksLikeWorldPatch(string path)
    {
        try
        {
            int checkedLines=0;
            foreach(string raw in File.ReadLines(path))
            {
                string line=(raw??string.Empty).Trim();if(line.Length==0||line.StartsWith("//",StringComparison.Ordinal))continue;
                if(line.StartsWith("[MERGE]",StringComparison.OrdinalIgnoreCase)||line.StartsWith("[ENDMERGE]",StringComparison.OrdinalIgnoreCase)||
                   line.StartsWith("[FIND",StringComparison.OrdinalIgnoreCase)||line.StartsWith("[TARGETLINE]",StringComparison.OrdinalIgnoreCase)||
                   line.StartsWith("[REPLACE",StringComparison.OrdinalIgnoreCase)||line.StartsWith("[ADD",StringComparison.OrdinalIgnoreCase)||
                   line.StartsWith("[ADDBEFORE",StringComparison.OrdinalIgnoreCase)||line.StartsWith("[ADDAFTER",StringComparison.OrdinalIgnoreCase))return true;
                if(++checkedLines>=64)break;
            }
        }
        catch{}
        return false;
    }

    private static string ProjectFindOwningModRootFromWorldPath(string path)
    {
        try
        {
            var start=new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))??string.Empty);
            for(DirectoryInfo d=start;d!=null;d=d.Parent)if(File.Exists(Path.Combine(d.FullName,"modinfo.json")))return d.FullName;
            for(DirectoryInfo d=start;d!=null;d=d.Parent)
            {
                if(d.Name.Equals(".rex-authoring",StringComparison.OrdinalIgnoreCase)&&d.Parent!=null)return d.Parent.FullName;
                if(d.Name.Equals("world",StringComparison.OrdinalIgnoreCase)&&d.Parent!=null)
                {
                    if(d.Parent.Name.Equals("modify",StringComparison.OrdinalIgnoreCase)&&d.Parent.Parent!=null)return d.Parent.Parent.FullName;
                    string candidate=d.Parent.FullName;
                    string rw=core?.ImGuiGetRainWorldRoot()??string.Empty;
                    if(!string.IsNullOrWhiteSpace(rw))
                    {
                        string streaming=Path.Combine(rw,"RainWorld_Data","StreamingAssets");
                        try{if(Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar).Equals(Path.GetFullPath(streaming).TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase))return string.Empty;}catch{}
                    }
                    return candidate;
                }
            }
        }
        catch{}
        return string.Empty;
    }

    private static string ProjectJsonStrings(JsonElement root,string name)
    {
        if(!root.TryGetProperty(name,out JsonElement e))return string.Empty;
        try
        {
            if(e.ValueKind==JsonValueKind.String)return e.GetString()??string.Empty;
            if(e.ValueKind==JsonValueKind.Array)return string.Join(",",e.EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString():x.ToString()).Where(x=>!string.IsNullOrWhiteSpace(x)));
            return e.ToString();
        }
        catch{return string.Empty;}
    }

    private static void ProjectReadExistingModInfo(RexProject p)
    {
        if(p==null)return;string file=Path.Combine(p.Root,"modinfo.json");if(!File.Exists(file))return;
        try
        {
            using JsonDocument doc=JsonDocument.Parse(File.ReadAllText(file));JsonElement r=doc.RootElement;
            string v;
            v=ProjectJsonStrings(r,"id");if(v.Length>0)p.ModId=v;
            v=ProjectJsonStrings(r,"name");if(v.Length>0)p.Name=v;
            v=ProjectJsonStrings(r,"version");if(v.Length>0)p.Version=v;
            v=ProjectJsonStrings(r,"authors");if(v.Length>0)p.Author=v.Replace(",",", ");
            v=ProjectJsonStrings(r,"target_game_version");if(v.Length>0)p.TargetGameVersion=v;
            v=ProjectJsonStrings(r,"description");if(v.Length>0)p.Description=v;
            v=ProjectJsonStrings(r,"tags");if(v.Length>0)p.Tags=v;
            v=ProjectJsonStrings(r,"requirements");if(v.Length>0)p.Requirements=v;
            v=ProjectJsonStrings(r,"requirements_names");if(v.Length>0)p.RequirementNames=v;
        }
        catch(Exception ex){Log("PROJECT Open World modinfo read skipped: "+ex.Message);}
    }

    private static string ProjectResolveBaseGameWorldForImport(string acronym)
    {
        string acr=ProjectNormalizeAcronym(acronym);if(acr.Length==0)return string.Empty;
        // For every region represented by Downpour, REX deliberately uses the bundled fully merged
        // Downpour world as the canonical authoring base. Never silently fall back to the pre-DLC
        // vanilla world for SU/HI/...: project additions must be composed against the same world the
        // Downpour game actually exposes.
        if(WorldDownpourRegionAcronyms.Contains(acr))
        {
            try
            {
                string bundled=WorldBundledWorldRoot();
                if(!string.IsNullOrWhiteSpace(bundled))
                {
                    string f=FindCaseInsensitiveFile(Path.Combine(bundled,"Downpour"),"world_"+acr.ToLowerInvariant()+".txt");
                    if(File.Exists(f))return Path.GetFullPath(f);
                }
            }
            catch{}
            return string.Empty;
        }
        try
        {
            string root=WorldInstalledWorldRoot(),dir=FindCaseInsensitiveDirectory(root,acr),f=string.IsNullOrWhiteSpace(dir)?string.Empty:FindCaseInsensitiveFile(dir,"world_"+acr+".txt");
            if(File.Exists(f))return Path.GetFullPath(f);
            string watcherRoot=Path.Combine(Path.GetDirectoryName(root)??string.Empty,"mods","watcher","world"),wdir=FindCaseInsensitiveDirectory(watcherRoot,acr),wf=string.IsNullOrWhiteSpace(wdir)?string.Empty:FindCaseInsensitiveFile(wdir,"world_"+acr+".txt");
            if(File.Exists(wf))return Path.GetFullPath(wf);
        }
        catch{}
        try
        {
            string bundled=WorldBundledWorldRoot();if(!string.IsNullOrWhiteSpace(bundled))
            {
                string f=FindCaseInsensitiveFile(Path.Combine(bundled,"Watcher"),"world_"+acr.ToLowerInvariant()+".txt");if(File.Exists(f))return Path.GetFullPath(f);
                f=FindCaseInsensitiveFile(bundled,"world_"+acr.ToLowerInvariant()+".txt");if(File.Exists(f))return Path.GetFullPath(f);
            }
        }
        catch{}
        return string.Empty;
    }

    private static string ProjectUniqueImportedRoot(string acronym,string displayName)
    {
        // Legacy helper retained for compatibility: never create a project directory.
        return ProjectDefaultModsRoot();
    }

    private static void ProjectCopyWorldSidecars(string sourceWorld,string targetWorld)
    {
        try
        {
            string src=Path.GetDirectoryName(sourceWorld)??string.Empty,dst=Path.GetDirectoryName(targetWorld)??string.Empty;if(!Directory.Exists(src)||string.IsNullOrWhiteSpace(dst))return;Directory.CreateDirectory(dst);
            string acr=WorldAcronymFromWorldFile(sourceWorld),low=acr.ToLowerInvariant();
            foreach(string f in Directory.EnumerateFiles(src,"*",SearchOption.TopDirectoryOnly))
            {
                string name=Path.GetFileName(f);if(name.Equals(Path.GetFileName(sourceWorld),StringComparison.OrdinalIgnoreCase))continue;
                bool keep=name.StartsWith("map_"+low,StringComparison.OrdinalIgnoreCase)||name.StartsWith("map_image_"+low,StringComparison.OrdinalIgnoreCase)||name.Equals("properties.txt",StringComparison.OrdinalIgnoreCase)||name.Equals("displayname.txt",StringComparison.OrdinalIgnoreCase);
                if(keep)File.Copy(f,Path.Combine(dst,name),true);
            }
        }
        catch(Exception ex){Log("PROJECT Open World sidecar copy skipped: "+ex.Message);}
    }

    private static string ProjectPrepareImportedWorld(RexProject p,string source,bool primary)
    {
        source=Path.GetFullPath(source);string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(source));if(acr.Length==0)return string.Empty;
        // Open World keeps the real external tree as project identity. For an official region the
        // editor additionally materializes a private Downpour-base+project view, but p.WorldFile/ProjectWorlds
        // always stay pointed at the location the user selected.
        if(p!=null&&p.Kind==RexProjectKind.World)
        {
            if(primary)p.WorldFile=source;else p.ProjectWorlds[acr]=source;
            if(ProjectIsOfficialGameRegionAcronym(acr))ProjectEnsureOfficialRegionWorldView(p,acr,source);
            return source;
        }
        bool official=ProjectIsOfficialGameRegionAcronym(acr),patch=ProjectLooksLikeWorldPatch(source);string author=source;
        if(official)
        {
            author=ProjectAuthoringWorldPath(p,acr);string snapshot=ProjectBaseWorldSnapshotPath(p,acr);Directory.CreateDirectory(Path.GetDirectoryName(author)??ProjectWritableRoot(p));Directory.CreateDirectory(Path.GetDirectoryName(snapshot)??ProjectWritableRoot(p));
            if(patch)
            {
                string imported=ProjectImportedWorldPatchBackupPath(p,acr);Directory.CreateDirectory(Path.GetDirectoryName(imported)??ProjectWritableRoot(p));if(!Path.GetFullPath(source).Equals(Path.GetFullPath(imported),StringComparison.OrdinalIgnoreCase))File.Copy(source,imported,true);
                string effective=ProjectResolveEffectiveGameWorld(p,acr,string.Empty),baseWorld=ProjectResolveBaseGameWorldForImport(acr);
                if(!File.Exists(effective))effective=baseWorld;
                if(!File.Exists(effective))throw new IOException("Could not resolve the effective game world for modified region "+acr+".");
                if(!File.Exists(snapshot))File.Copy(effective,snapshot,true);if(!File.Exists(author))File.Copy(effective,author,true);
            }
            else
            {
                string baseWorld=ProjectResolveBaseGameWorldForImport(acr);if(!File.Exists(snapshot))File.Copy(File.Exists(baseWorld)?baseWorld:source,snapshot,true);if(!File.Exists(author)||!Path.GetFullPath(author).Equals(source,StringComparison.OrdinalIgnoreCase))File.Copy(source,author,true);
                string directExpected=Path.Combine(ProjectWritableRoot(p),"world",acr.ToLowerInvariant(),"world_"+acr.ToLowerInvariant()+".txt");
                try
                {
                    if(File.Exists(source)&&Path.GetFullPath(source).Equals(Path.GetFullPath(directExpected),StringComparison.OrdinalIgnoreCase))
                    {
                        string backup=Path.Combine(ProjectWritableRoot(p),".rex-authoring","legacy-world-backup",Path.GetFileName(source));Directory.CreateDirectory(Path.GetDirectoryName(backup)??ProjectWritableRoot(p));if(!File.Exists(backup))File.Copy(source,backup,true);File.Delete(source);
                    }
                }
                catch(Exception ex){Log("PROJECT Open World official direct-world conversion skipped: "+ex.Message);}
            }
            if(primary){p.WorldFile=author;p.WorldBaseFile=snapshot;p.WorldPatchFile=ProjectWorldModifyPatchPath(p,acr);p.RegionsPatchFile=Path.Combine(ProjectWritableRoot(p),"modify","world","regions.txt");}
        }
        else
        {
            string low=acr.ToLowerInvariant(),dst=Path.Combine(ProjectWritableRoot(p),"world",low,"world_"+low+".txt");Directory.CreateDirectory(Path.GetDirectoryName(dst)??ProjectWritableRoot(p));
            if(!Path.GetFullPath(source).Equals(Path.GetFullPath(dst),StringComparison.OrdinalIgnoreCase))File.Copy(source,dst,true);ProjectCopyWorldSidecars(source,dst);author=dst;
        }
        if(primary)p.WorldFile=author;else p.ProjectWorlds[acr]=author;
        return author;
    }

    private static IEnumerable<string> ProjectDiscoverWorldFiles(string root)
    {
        var found=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))return found.Values;
        void AddTree(string dir,bool prefer)
        {
            if(!Directory.Exists(dir))return;
            try
            {
                foreach(string f in Directory.EnumerateFiles(dir,"world_*.txt",SearchOption.AllDirectories))
                {
                    string parent=Path.GetFileName(Path.GetDirectoryName(f)??string.Empty);if(parent.EndsWith("-rooms",StringComparison.OrdinalIgnoreCase)||parent.Equals("gates",StringComparison.OrdinalIgnoreCase))continue;
                    string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(f));if(acr.Length==0)continue;if(prefer||!found.ContainsKey(acr))found[acr]=Path.GetFullPath(f);
                }
            }
            catch{}
        }
        AddTree(Path.Combine(root,"modify","world"),false);AddTree(Path.Combine(root,"world"),true);return found.Values;
    }

    private static void ProjectScanImportedRoomSettings(RexProject p)
    {
        if(p==null)return;var dirs=new List<string>();try{if(Directory.Exists(Path.Combine(p.Root,"world")))dirs.AddRange(Directory.EnumerateDirectories(Path.Combine(p.Root,"world"),"*-rooms",SearchOption.TopDirectoryOnly));}catch{}
        if(Directory.Exists(Path.Combine(p.Root,"world","gates")))dirs.Add(Path.Combine(p.Root,"world","gates"));
        foreach(string dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach(string f in Directory.EnumerateFiles(dir,"*_settings*.txt",SearchOption.TopDirectoryOnly))
                {
                    string stem=Path.GetFileNameWithoutExtension(f);int si=stem.IndexOf("_settings",StringComparison.OrdinalIgnoreCase);if(si<=0)continue;string room=stem[..si],tail=stem[(si+9)..];
                    if(tail.StartsWith("-",StringComparison.Ordinal)&&tail.Length>1)p.LevelCampaignSettings[ProjectCampaignSettingsKey(room,tail[1..])]=f;else p.LevelSettings[room]=f;
                }
            }
            catch{}
        }
    }


    private static int ProjectStageRoomFolderIntoRe(RexProject p,string folder)
    {
        if(p==null||string.IsNullOrWhiteSpace(folder)||!Directory.Exists(folder))return 0;
        try
        {
            string[] all=Directory.EnumerateFiles(folder,"*",SearchOption.TopDirectoryOnly).ToArray();
            var filesByName=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var campaignByRoom=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);var candidates=new List<string>();
            foreach(string raw in all)
            {
                string file=Path.GetFullPath(raw),name=Path.GetFileName(file);if(name.Length==0)continue;if(!filesByName.ContainsKey(name))filesByName[name]=file;
                if(!Path.GetExtension(name).Equals(".txt",StringComparison.OrdinalIgnoreCase))continue;string stem=Path.GetFileNameWithoutExtension(name),marker="_settings-";int at=stem.IndexOf(marker,StringComparison.OrdinalIgnoreCase);
                if(at>0&&at+marker.Length<stem.Length){string owner=stem[..at];if(!campaignByRoom.TryGetValue(owner,out var list))campaignByRoom[owner]=list=new List<string>();list.Add(file);continue;}
                if(stem.EndsWith("_settings",StringComparison.OrdinalIgnoreCase))continue;candidates.Add(file);
            }
            int imported=0;
            foreach(string file in candidates)
            {
                if(!ProjectIsImportableRoomTxt(file,out string roomName))continue;ProjectStageEmbeddedRoomFilesIndexed(p,roomName,file,filesByName,campaignByRoom,true);imported++;
            }
            return imported;
        }
        catch(Exception ex){Log("PROJECT source-tree room stage failed "+folder+": "+ex.Message);return 0;}
    }

    private static int ProjectStageSourceTreeIntoRe(RexProject p)
    {
        if(p==null||string.IsNullOrWhiteSpace(p.Root)||!Directory.Exists(p.Root))return 0;int imported=0;
        try
        {
            string world=FindCaseInsensitiveDirectory(p.Root,"world");if(string.IsNullOrWhiteSpace(world)||!Directory.Exists(world))return 0;
            var acronyms=new HashSet<string>(StringComparer.OrdinalIgnoreCase);string primary=ProjectNormalizeAcronym(p.Acronym);if(primary.Length>0)acronyms.Add(primary);foreach(string key in p.ProjectWorlds.Keys){string a=ProjectNormalizeAcronym(key);if(a.Length>0)acronyms.Add(a);}
            foreach(string acr in acronyms)
            {
                string dir=FindCaseInsensitiveDirectory(world,acr+"-rooms");if(!string.IsNullOrWhiteSpace(dir)&&Directory.Exists(dir))imported+=ProjectStageRoomFolderIntoRe(p,dir);
            }
            string gates=FindCaseInsensitiveDirectory(world,"gates");if(!string.IsNullOrWhiteSpace(gates)&&Directory.Exists(gates))imported+=ProjectStageRoomFolderIntoRe(p,gates);
        }
        catch(Exception ex){Log("PROJECT source-tree stage failed: "+ex.Message);}
        return imported;
    }

    private static void ProjectConfigureImportedStructure(RexProject p,string mainWorld)
    {
        string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(mainWorld)),low=acr.ToLowerInvariant();p.Acronym=acr;p.RegionDisplayName=WorldReadDisplayNameBesideWorld(mainWorld,acr);p.Kind=RexProjectKind.World;
        p.RoomFolder=Path.Combine(p.Root,"world",low+"-rooms");p.GateFolder=Path.Combine(p.Root,"world","gates");p.ArenaFolder=Path.Combine(p.Root,"levels");
        string worldDir=Path.Combine(p.Root,"world",low);if(!Directory.Exists(worldDir))worldDir=Path.GetDirectoryName(mainWorld)??worldDir;
        p.MapTxt=FindCaseInsensitiveFile(worldDir,"map_"+acr+".txt");p.MapPng=FindCaseInsensitiveFile(worldDir,"map_"+acr+".png");p.MapImageTxt=FindCaseInsensitiveFile(worldDir,"map_image_"+acr+".txt");p.PropertiesFile=FindCaseInsensitiveFile(worldDir,"properties.txt");p.DisplayNameFile=FindCaseInsensitiveFile(worldDir,"displayname.txt");
        p.RegionsPatchFile=Path.Combine(ProjectWritableRoot(p),"modify","world","regions.txt");p.GateLocksFile=Path.Combine(p.Root,"modify","world","gates","locks.txt");
        p.CustomDecals=Directory.Exists(Path.Combine(p.Root,"decals"));p.CustomIllustrations=Directory.Exists(Path.Combine(p.Root,"illustrations"));p.CustomSfx=Directory.Exists(Path.Combine(p.Root,"soundeffects"))||Directory.Exists(Path.Combine(p.Root,"modify","soundeffects"));
        p.CustomMusic=Directory.Exists(Path.Combine(p.Root,"music"));p.CustomPalettes=Directory.Exists(Path.Combine(p.Root,"palettes"));p.CustomText=Directory.Exists(Path.Combine(p.Root,"text"))||Directory.Exists(Path.Combine(p.Root,"modify","text"));p.CustomGates=Directory.Exists(p.GateFolder)||Directory.Exists(Path.Combine(p.Root,"modify","world","gates"));
        ProjectScanImportedRoomSettings(p);
    }

    private static string ProjectFindExistingReForWorld(string root,string acronym)
    {
        try
        {
            // .RE files live in AppData now; check there first, then the legacy in-root location
            // (which ProjectLoadFile migrates out of the mod folder on open).
            string acrNorm=ProjectNormalizeAcronym(acronym);
            string appDir=ProjectAppDataFolderForRoot(root);
            string appExact=Path.Combine(appDir,acrNorm+".RE");if(File.Exists(appExact))return appExact;
            if(Directory.Exists(appDir))foreach(string f in Directory.EnumerateFiles(appDir,"*.RE",SearchOption.TopDirectoryOnly))
            {
                try{var d=ProjectReadKv(f);if(ProjectNormalizeAcronym(ProjectReadString(d,"Region.Acronym",string.Empty)).Equals(acrNorm,StringComparison.OrdinalIgnoreCase))return f;}catch{}
            }
            string exact=Path.Combine(root,acrNorm+".RE");if(File.Exists(exact))return exact;
            foreach(string f in Directory.EnumerateFiles(root,"*.RE",SearchOption.TopDirectoryOnly))
            {
                try{var d=ProjectReadKv(f);if(ProjectNormalizeAcronym(ProjectReadString(d,"Region.Acronym",string.Empty)).Equals(ProjectNormalizeAcronym(acronym),StringComparison.OrdinalIgnoreCase))return f;}catch{}
            }
        }
        catch{}
        return string.Empty;
    }

    private static void ProjectOpenWorldAsProjectDialog()
    {
        string initial=projectWizardModsRoot;try{string rw=WorldInstalledWorldRoot();if(string.IsNullOrWhiteSpace(initial)&&Directory.Exists(rw))initial=rw;}catch{}
        RexOpenFilePicker("Open Rain World world as project",initial,new[]{".txt"},path=>RequestUnsavedAction("Open world as project",()=>ProjectOpenWorldAsProjectNow(path)));
    }

    private static void ProjectOpenWorldAsProjectNow(string selectedPath)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(selectedPath)||!File.Exists(selectedPath))throw new FileNotFoundException("Selected world file does not exist.",selectedPath);string source=Path.GetFullPath(selectedPath),stem=Path.GetFileNameWithoutExtension(source)??string.Empty;
            if(!stem.StartsWith("world_",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose a world_<REGION>.txt file.");string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(source));if(acr.Length==0)throw new InvalidDataException("Could not determine the region acronym.");
            string sourceRoot=ProjectFindOwningModRootFromWorldPath(source),display=WorldReadDisplayNameBesideWorld(source,acr);bool existingStructure=!string.IsNullOrWhiteSpace(sourceRoot)&&Directory.Exists(sourceRoot);
            if(existingStructure)
            {
                string existingRe=ProjectFindExistingReForWorld(sourceRoot,acr);if(File.Exists(existingRe)){WorldEndRenderedPreviewLevelMode();var loadedProject=ProjectLoadFile(existingRe);ProjectActivate(loadedProject);showProjectWizard=false;projectWizardStatus="Opened existing project: "+loadedProject.ProjectFile;return;}
            }
            if(string.IsNullOrWhiteSpace(sourceRoot))
            {
                string worldDir=Path.GetDirectoryName(source)??string.Empty;DirectoryInfo parent=Directory.GetParent(worldDir);sourceRoot=parent?.Parent?.FullName??parent?.FullName??worldDir;
            }
            string projectDir=!ProjectIsSteamWorkshopPath(sourceRoot)&&Directory.Exists(sourceRoot)?sourceRoot:projectWizardModsRoot;
            if(string.IsNullOrWhiteSpace(projectDir)||ProjectIsSteamWorkshopPath(projectDir))projectDir=ProjectDefaultModsRoot();
            if(string.IsNullOrWhiteSpace(projectDir))projectDir=Path.GetDirectoryName(source)??Environment.CurrentDirectory;Directory.CreateDirectory(projectDir);
            string projectFile=ProjectAppDataFilePath(sourceRoot,acr+".RE");if(File.Exists(projectFile)){int n=2;string appFolder=Path.GetDirectoryName(projectFile)??projectDir;string baseName=Path.Combine(appFolder,acr);while(File.Exists(projectFile))projectFile=baseName+"_"+(n++).ToString(CultureInfo.InvariantCulture)+".RE";}
            var p=new RexProject{ProjectFile=projectFile,Root=sourceRoot,Kind=RexProjectKind.World,Acronym=acr,RegionDisplayName=display,Name=display.Length>0?display:"World "+acr,ModId="rex.openworld."+acr.ToLowerInvariant(),Version="0.1.0",Author="",TargetGameVersion="v1.11.8",Tags="Regions",Requirements="crs",RequirementNames="Custom Regions Support",RainWorldRoot=core?.ImGuiGetRainWorldRoot()??string.Empty,CreatedUtc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture)};
            if(File.Exists(Path.Combine(sourceRoot,"modinfo.json")))ProjectReadExistingModInfo(p);
            ProjectEnsureCanonicalPaths(p);
            string main=ProjectPrepareImportedWorld(p,source,true);ProjectConfigureImportedStructure(p,main);ProjectEnsureCanonicalPaths(p);
            foreach(string f in ProjectDiscoverWorldFiles(sourceRoot))
            {
                string fa=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(f));if(fa.Length==0||fa.Equals(acr,StringComparison.OrdinalIgnoreCase))continue;try{ProjectPrepareImportedWorld(p,f,false);}catch(Exception ex){Log("PROJECT Open World additional world skipped "+f+": "+ex.Message);}
            }
            int stagedRooms=0;
            p.LastWorld=p.WorldFile;p.LastEditorTab=nameof(MainEditorTab.WorldEditor);ProjectWriteRe(p,false);
            WorldEndRenderedPreviewLevelMode();ProjectActivate(p,true);showProjectWizard=false;projectWizardStatus="Opened world project: "+p.ProjectFile;worldStatus=projectWizardStatus;
            Log($"PROJECT Open World external-tree main={source} sourceRoot={sourceRoot} worlds={p.ProjectWorlds.Count+1} embeddedRooms={stagedRooms} project={p.ProjectFile}");
        }
        catch(Exception ex){projectWizardStatus="Open World failed: "+ex.Message;worldStatus=projectWizardStatus;Log("PROJECT Open World failed: "+ex);}
    }

    private static void ProjectOpenNewWizard()
    {
        projectWizardStep=0;projectWizardStatus=string.Empty;projectWizardKind=RexProjectKind.World;
        projectWizardName="My Rain World Mod";projectWizardModId="yourname.mymod";projectWizardVersion="0.1.0";projectWizardAuthor="Your Name";projectWizardTarget="v1.11.8";projectWizardDescription="";
        projectWizardTags="Regions";projectWizardRequirements="crs";projectWizardRequirementNames="Custom Regions Support";projectWizardRegionName="My Region";projectWizardAcronym="XX";projectWizardArenaName="MyArena";
        projectWizardDecals=projectWizardIllustrations=projectWizardSfx=projectWizardMusic=projectWizardPalettes=projectWizardText=projectWizardGates=false;
        projectWizardModsRoot=ProjectDefaultModsRoot();showProjectWizard=true;
    }

    private static void ProjectCreateDirectory(string p){if(!string.IsNullOrWhiteSpace(p))Directory.CreateDirectory(p);}

    private static void ProjectWriteModInfo(RexProject p)
    {
        var info=new Dictionary<string,object>
        {
            ["id"]=p.ModId,["name"]=p.Name,["version"]=p.Version,["authors"]=p.Author,["target_game_version"]=p.TargetGameVersion,
            ["description"]=p.Description,["tags"]=(p.Tags??string.Empty).Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries),["checksum_override_version"]=false
        };
        string[] req=(p.Requirements??string.Empty).Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);string[] reqNames=(p.RequirementNames??string.Empty).Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(req.Length>0){info["requirements"]=req;info["requirements_names"]=reqNames.Length==req.Length?reqNames:req;}
        File.WriteAllText(Path.Combine(ProjectWritableRoot(p),"modinfo.json"),JsonSerializer.Serialize(info,new JsonSerializerOptions{WriteIndented=true}),new UTF8Encoding(false));
    }

    private static RexProject ProjectCreateTemplate()
    {
        string destination=projectWizardModsRoot.Trim();if(string.IsNullOrWhiteSpace(destination))throw new InvalidOperationException("Choose where to save the .RE project.");
        string acr=ProjectNormalizeAcronym(projectWizardAcronym);if(projectWizardKind==RexProjectKind.World&&acr.Length<2)throw new InvalidOperationException("Region acronym needs at least 2 letters/numbers.");
        if(projectWizardKind==RexProjectKind.World)destination=Path.Combine(destination,acr);
        ProjectCreateDirectory(destination);
        string reName=projectWizardKind==RexProjectKind.World?acr+".RE":ProjectSafeSegment(projectWizardName,"Project")+".RE";string projectFile=ProjectAppDataFilePath(destination,reName);
        if(File.Exists(projectFile)||File.Exists(Path.Combine(destination,reName)))throw new IOException("Project file already exists: "+projectFile);
        var p=new RexProject
        {
            ProjectFile=projectFile,Root=destination,Kind=projectWizardKind,Name=projectWizardName.Trim(),ModId=projectWizardModId.Trim(),Version=projectWizardVersion.Trim(),Author=projectWizardAuthor.Trim(),TargetGameVersion=projectWizardTarget.Trim(),Description=projectWizardDescription,
            Tags=projectWizardTags.Trim(),Requirements=projectWizardRequirements.Trim(),RequirementNames=projectWizardRequirementNames.Trim(),RegionDisplayName=projectWizardRegionName.Trim(),Acronym=acr,ArenaName=projectWizardArenaName.Trim(),
            CustomDecals=projectWizardDecals,CustomIllustrations=projectWizardIllustrations,CustomSfx=projectWizardSfx,CustomMusic=projectWizardMusic,CustomPalettes=projectWizardPalettes,CustomText=projectWizardText,CustomGates=projectWizardKind==RexProjectKind.World&&projectWizardGates,
            RainWorldRoot=core?.ImGuiGetRainWorldRoot()??string.Empty,CreatedUtc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture)
        };
        if(string.IsNullOrWhiteSpace(p.Name))p.Name="Rain Editor Xtreme Project";if(string.IsNullOrWhiteSpace(p.ModId))p.ModId="yourname."+(acr.Length>0?acr.ToLowerInvariant():"rexproject");if(string.IsNullOrWhiteSpace(p.Version))p.Version="0.1.0";
        ProjectEnsureCanonicalPaths(p);ProjectWriteModInfo(p);
        if(p.Kind==RexProjectKind.World)
        {
            string low=acr.ToLowerInvariant();
            if(ProjectIsOfficialGameRegionAcronym(acr))
            {
                string workspace=ProjectEnsureExistingRegionWorkspace(p,acr,true);if(string.IsNullOrWhiteSpace(workspace)||!File.Exists(workspace))throw new IOException("Could not resolve Rain World's existing region "+acr+". Set the Rain World path or install the official region before creating this project.");
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(p.WorldFile)??ProjectWritableRoot(p));
                File.WriteAllText(p.WorldFile,"ROOMS\r\nEND ROOMS\r\n\r\nCREATURES\r\nEND CREATURES\r\n\r\nBAT MIGRATION BLOCKAGES\r\nEND BAT MIGRATION BLOCKAGES\r\n",new UTF8Encoding(false));
                File.WriteAllText(p.PropertiesFile,string.Empty,new UTF8Encoding(false));File.WriteAllText(p.DisplayNameFile,(string.IsNullOrWhiteSpace(p.RegionDisplayName)?p.Name:p.RegionDisplayName)+"\r\n",new UTF8Encoding(false));
                Directory.CreateDirectory(Path.GetDirectoryName(p.RegionsPatchFile)??ProjectWritableRoot(p));File.WriteAllText(p.RegionsPatchFile,"[ADD]"+acr+"\r\n",new UTF8Encoding(false));
            }
            if(p.CustomGates){Directory.CreateDirectory(p.GateFolder);Directory.CreateDirectory(Path.GetDirectoryName(p.GateLocksFile)??ProjectWritableRoot(p));}
            p.LastWorld=p.WorldFile;
        }
        p.LastLevel=string.Empty;p.LastEditorTab=nameof(MainEditorTab.LevelEditor);ProjectWriteRe(p,false);return p;
    }

    private static bool ProjectIsRuntimeDestination(RexProject p,string path)
    {
        if(p==null||string.IsNullOrWhiteSpace(path))return false;
        ProjectEnsureCanonicalPaths(p);
        return ProjectPathInside(p.RoomFolder,path)||ProjectPathInside(p.GateFolder,path)||ProjectPathInside(p.ArenaFolder,path);
    }

    private static string ProjectFindSettingsSibling(string txt)
    {
        if(string.IsNullOrWhiteSpace(txt))return string.Empty;
        try
        {
            string dir=Path.GetDirectoryName(txt)??string.Empty,stem=Path.GetFileNameWithoutExtension(txt);
            string exact=FindCaseInsensitiveFile(dir,stem+"_settings.txt");return File.Exists(exact)?exact:string.Empty;
        }
        catch{return string.Empty;}
    }

    private static void ProjectCaptureCampaignSettingsSiblings(RexProject p,string roomName,string sourceTxt)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName)||string.IsNullOrWhiteSpace(sourceTxt))return;
        try
        {
            string dir=Path.GetDirectoryName(sourceTxt)??string.Empty;if(!Directory.Exists(dir))return;
            string prefix=roomName+"_settings-";
            foreach(string file in Directory.EnumerateFiles(dir,"*.txt",SearchOption.TopDirectoryOnly))
            {
                string stem=Path.GetFileNameWithoutExtension(file);if(!stem.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||stem.Length<=prefix.Length)continue;
                string timeline=stem[prefix.Length..];if(string.IsNullOrWhiteSpace(timeline))continue;
                string key=ProjectCampaignSettingsKey(roomName,timeline);p.EmbeddedCampaignSettingsText[key]=File.ReadAllText(file,Encoding.UTF8);p.LazyEmbeddedCampaignSettings.Remove(key);p.PendingEmbeddedCampaignSettingsFiles.Remove(key);p.LevelCampaignSettings[key]=file;
            }
        }
        catch(Exception ex){Log("PROJECT campaign settings sibling capture failed: "+ex.Message);}
    }

    private static void ProjectRegisterLevelSource(string txtPath,bool save=true,bool reconcileGate=true)
    {
        if(currentProject==null||string.IsNullOrWhiteSpace(txtPath)||!File.Exists(txtPath)||ProjectIsManifestOrScratchLevelPath(currentProject,txtPath))return;
        try
        {
            txtPath=Path.GetFullPath(txtPath);string name=Path.GetFileNameWithoutExtension(txtPath);if(name.Length==0)return;ProjectEnsureCanonicalPaths(currentProject);
            // Runtime files under world/<region>-rooms, world/gates or levels are renderer output.
            // Once a project already owns an embedded authoring TXT for this room, never let that
            // generated runtime TXT overwrite the source stored in the .RE.
            if(ProjectIsRuntimeDestination(currentProject,txtPath)&&ProjectHasEmbeddedLevel(currentProject,name))
            {
                if(save&&!projectActivationInProgress)ProjectWriteRe(currentProject);
                return;
            }
            ProjectCaptureEmbeddedRoom(currentProject,name,txtPath,false);
            WorldInvalidateRuntimeRenderedRoom(name);
            if(reconcileGate&&name.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase))ProjectReconcileGateIntegration(currentProject,"register-level:"+name,false);
            if(save&&!projectActivationInProgress)ProjectWriteRe(currentProject);
        }
        catch(Exception ex){Log("PROJECT embed level source failed: "+ex.Message);}
    }

    private static string ProjectCurrentRoomNameForSave(RexProject p)
    {
        if(p==null||core?.Document==null)return string.Empty;
        string fp=core.Document.FilePath??string.Empty;
        if(ProjectTryEmbeddedRoomNameForPath(p,fp,out string embedded))return embedded;
        if(!string.IsNullOrWhiteSpace(fp))
        {
            foreach(var kv in p.LevelSources)if(string.Equals(kv.Value,fp,StringComparison.OrdinalIgnoreCase))return kv.Key;
            string stem=Path.GetFileNameWithoutExtension(fp);if(!string.IsNullOrWhiteSpace(stem))return stem;
        }
        if(!string.IsNullOrWhiteSpace(p.LastLevel)&&ProjectTryEmbeddedRoomNameForPath(p,p.LastLevel,out string lastEmbedded))return lastEmbedded;
        if(worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count&&!string.IsNullOrWhiteSpace(worldRooms[worldSelectedRoom].Name))return worldRooms[worldSelectedRoom].Name;
        string basis=p.Kind==RexProjectKind.World?ProjectNormalizeAcronym(p.Acronym)+"_ROOM":ProjectSafeSegment(p.Name,"ROOM");
        if(string.IsNullOrWhiteSpace(basis)||basis.Equals("_ROOM",StringComparison.Ordinal))basis="ROOM";
        string name=basis;int suffix=2;
        while(ProjectHasEmbeddedLevel(p,name)||p.LevelSources.ContainsKey(name))name=basis+"_"+(suffix++).ToString(CultureInfo.InvariantCulture);
        return name;
    }

    internal static bool ProjectTrySaveCurrentLevelToRe(bool saveManifest=true)
    {
        if(currentProject==null||core?.Document==null)return false;
        try
        {
            RexProject p=currentProject;ProjectEnsureCanonicalPaths(p);
            string roomName=ProjectCurrentRoomNameForSave(p);if(string.IsNullOrWhiteSpace(roomName))return false;
            string target=ProjectRoomCachePath(p,roomName);
            if(!core.ImGuiSaveProjectRoomTo(target))return false;
            ProjectCaptureEmbeddedRoom(p,roomName,target,false);
            p.LevelSources[roomName]=target;p.LastLevel=target;
            WorldInvalidateRuntimeRenderedRoom(roomName);
            if(saveManifest&&!projectActivationInProgress)ProjectWriteRe(p,false);
            return true;
        }
        catch(Exception ex){Log("PROJECT save current room to .RE failed: "+ex.Message);return false;}
    }

    internal static void ProjectNotifyLevelOpened(string txtPath)
    {
        if(currentProject!=null&&ProjectIsManifestOrScratchLevelPath(currentProject,txtPath))
        {
            Log("PROJECT rejected manifest/scratch path as room source: "+txtPath);
            return;
        }
        // Opening another room must also switch the integrated DevTools RoomSettings context.
        // Flush the old room first so a room change inside the 5-second window cannot lose edits.
        if(currentProject!=null&&currentProject.Kind==RexProjectKind.World&&devTools.Initialized&&projectDevToolsAutosaveRevision!=devTools.Revision)
        {
            string oldRoom=projectDevToolsAutosaveRoom;
            if(!string.IsNullOrWhiteSpace(oldRoom)&&ProjectDevToolsImplicitSaveAllowed(oldRoom)&&ProjectWorldContainsRoomName(currentProject,oldRoom)&&ProjectSaveDevToolsSettingsForRoom(currentProject,oldRoom))
                projectDevToolsAutosaveRevision=devTools.Revision;
        }

        // Opening an already-embedded project room is a navigation operation, not a save. The old
        // path re-read the whole TXT/light/settings, materialized them again and serialized the
        // complete .RE before the Level Editor could appear. Only genuinely external/new room
        // sources need the capture path here; Save still captures and persists normally.
        bool knownEmbedded=false;
        if(currentProject!=null&&!string.IsNullOrWhiteSpace(txtPath))
        {
            try
            {
                string full=Path.GetFullPath(txtPath);
                if(ProjectTryEmbeddedRoomNameForPath(currentProject,full,out string knownRoom)&&ProjectHasEmbeddedLevel(currentProject,knownRoom))
                {
                    currentProject.LevelSources[knownRoom]=full;currentProject.LastLevel=full;knownEmbedded=true;
                }
            }
            catch{}
        }
        // Opening an external TXT is navigation, not import. In particular, a vanilla/template
        // gate can be opened, edited and later rendered under a different room name. Capturing it
        // into the active .RE merely because it was opened both stalls Open TXT (full project
        // serialization) and leaves a stale source identity beside the eventual rendered room.
        // Explicit Save / Add Room / Official Render remain the points that intentionally capture
        // an external room into the project.
        if(!knownEmbedded&&currentProject!=null&&!string.IsNullOrWhiteSpace(txtPath))
            Log("PROJECT external room opened without import: "+txtPath);

        if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
        {
            projectDevToolsCampaign=string.Empty;projectDevToolsCampaignRoom=string.Empty;
            projectDevToolsAutosaveRoom=string.Empty;projectDevToolsAutosaveDocument=txtPath??string.Empty;
            projectDevToolsAutosaveRevision=devTools.Revision;projectDevToolsAutosaveNextAt=ProjectDevToolsNow()+ProjectDevToolsAutosaveIntervalSeconds;
            // EnsureDevToolsInitialized will resolve the new room's Global project/base settings
            // on the next DevTools frame instead of leaving the previous room's objects in memory.
            devTools.Initialized=false;
        }
    }
    internal static void ProjectNotifyLevelSaved(string txtPath)=>ProjectRegisterLevelSource(txtPath,true);

    internal static string ProjectCurrentFileForRender()=>currentProject?.ProjectFile??string.Empty;
    internal static bool ProjectHasActiveProjectForRender()=>currentProject!=null;
    internal static string ProjectPrepareRenderSnapshotPath(string roomName)
    {
        if(currentProject==null)throw new InvalidOperationException("No project is active.");
        roomName=Regex.Replace((roomName??string.Empty).Trim(),@"[^A-Za-z0-9_\-]","_");roomName=roomName.Trim('_','-');
        if(roomName.Length==0)throw new InvalidOperationException("Enter a room name.");
        ProjectEnsureCanonicalPaths(currentProject);return ProjectRoomCachePath(currentProject,roomName);
    }
    internal static void ProjectCaptureRenderSnapshot(string roomName,string sourceTxt,bool snapshotChanged=true)
    {
        if(currentProject==null)return;
        if(!string.IsNullOrWhiteSpace(roomName)&&!string.IsNullOrWhiteSpace(sourceTxt))
        {
            // Pre-render only needs to point the project at the exact on-disk snapshot. Do NOT
            // call ProjectCaptureEmbeddedRoom here: that immediately re-reads the multi-megabyte
            // TXT, reads the PNG and Base64-encodes the lightmap before Python can even start.
            // ProjectOnOfficialRenderFinished captures the same snapshot once on success, while
            // cancelled renders still leave this canonical project-cache file available for the
            // normal close/switch persistence path.
            currentProject.LevelSources[roomName]=sourceTxt;currentProject.LastLevel=sourceTxt;
        }
        // A render with the exact same room identity supersedes every cached preview for that room.
        // Drop the project Preview cache now (before the renderer starts) instead of letting a stale
        // same-name frame remain eligible until a later fingerprint check. World-card resident/disk
        // caches are invalidated by the same room-name boundary below.
        ProjectDropPreviewCacheForRoom(currentProject,roomName);
        WorldInvalidateRuntimeRenderedRoom(roomName);
        // Official Render only needs the exact snapshot TXT/PNG on disk. The .RE embed/manifest
        // commit belongs to the successful post-render path, not the render-start hot path.
    }

    // 0.3.501: DevTools RoomSettings inside a World project are autosaved on a fixed 5 second cadence.
    // Campaign changes still flush immediately before switching files so no timeline can inherit
    // another timeline's unsaved live state. Touch() may fire every frame while dragging, so the
    // timed writer waits for input to become idle before serializing.
    private static int projectDevToolsAutosaveRevision=-1;
    private static string projectDevToolsAutosaveRoom=string.Empty;
    private static string projectDevToolsAutosaveDocument=string.Empty;
    private static bool projectDevToolsAutosaveBusy;
    private const double ProjectDevToolsAutosaveIntervalSeconds=5.0;
    private static double projectDevToolsAutosaveNextAt;

    private static double ProjectDevToolsNow()
    {
        try{return ImGui.GetTime();}catch{return 0.0;}
    }

    private static void ProjectDevToolsAutosaveBaselineCurrentDocument()
    {
        projectDevToolsAutosaveRevision=devTools.Revision;
        projectDevToolsAutosaveDocument=core?.Document?.FilePath??string.Empty;
        projectDevToolsAutosaveRoom=DevToolsCampaignCurrentRoomName();
        projectDevToolsAutosaveNextAt=ProjectDevToolsNow()+ProjectDevToolsAutosaveIntervalSeconds;
    }

    private static bool ProjectDevToolsInteractionActive()
    {
        try
        {
            return ImGui.IsAnyItemActive()
                ||ImGui.IsMouseDown(ImGuiMouseButton.Left)
                ||ImGui.IsMouseDown(ImGuiMouseButton.Right)
                ||ImGui.IsMouseDown(ImGuiMouseButton.Middle);
        }
        catch{return false;}
    }

    private static string ProjectRuntimeSettingsFolder(RexProject p,string roomName)
    {
        if(p==null)return string.Empty;
        ProjectEnsureCanonicalPaths(p);
        if(roomName.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase))return ProjectCurrentGateFolder();
        string acr=ProjectRegionAcronymFromRoomName(roomName,p.Acronym);
        if(ProjectIsOfficialGameRegionAcronym(acr))return ProjectRuntimeRoomFolder(p,acr);
        return p.RoomFolder??string.Empty;
    }

    private static bool ProjectSaveDevToolsSettingsForRoom(RexProject p,string roomName)
    {
        if(p==null||p.Kind!=RexProjectKind.World||string.IsNullOrWhiteSpace(roomName))return false;
        try
        {
            ProjectEnsureCanonicalPaths(p);
            string timeline=projectDevToolsCampaignRoom.Equals(roomName,StringComparison.OrdinalIgnoreCase)?projectDevToolsCampaign:string.Empty;
            string settingsPath=ProjectAuthoringSettingsPath(p,roomName,timeline);Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)??ProjectWorkingFolder(p));

            // Serialize once from the live integrated DevTools state. Campaign-specific authoring
            // uses Rain World's exact RoomSettings.SpecificPath naming: ROOM_settings-Timeline.txt.
            if(!SaveDevToolsSettingsWithLayers(settingsPath))return false;
            string settingsText=File.ReadAllText(settingsPath,Encoding.UTF8);
            if(string.IsNullOrWhiteSpace(timeline))
            {
                p.EmbeddedSettingsText[roomName]=settingsText;p.LevelSettings[roomName]=settingsPath;
            }
            else
            {
                string key=ProjectCampaignSettingsKey(roomName,timeline);p.EmbeddedCampaignSettingsText[key]=settingsText;p.LevelCampaignSettings[key]=settingsPath;
            }

            // Keep the physical mod output hot as the user edits, without ever touching the
            // original Rain World install. WorldLoader/RoomSettings will choose the specific file
            // first for that Timeline and fall back to ROOM_settings.txt when it does not exist.
            string runtimeFolder=ProjectRuntimeSettingsFolder(p,roomName);
            if(!string.IsNullOrWhiteSpace(runtimeFolder))
            {
                Directory.CreateDirectory(runtimeFolder);
                string runtimeSettings=Path.Combine(runtimeFolder,ProjectRoomSettingsFileName(roomName,timeline));
                if(!string.Equals(Path.GetFullPath(runtimeSettings),Path.GetFullPath(settingsPath),StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(runtimeSettings,settingsText,new UTF8Encoding(false));
            }

            WorldInvalidateRuntimeRenderedRoom(roomName);
            if(!projectActivationInProgress)ProjectWriteRe(p,false);
            return true;
        }
        catch(Exception ex)
        {
            Log("PROJECT DevTools settings autosave failed: "+ex.Message);
            devTools.Status="Project DevTools autosave failed: "+ex.Message;
            return false;
        }
    }

    private static bool DevToolsSaveSettingsForCurrentRoom(string roomName)
    {
        // Never trust the synthetic document filename in direct Rendered Preview. This also makes
        // explicit File -> Save DevTools Settings and the 5 s autosave share exactly the same
        // ROOM_settings.txt target and, for .RE worlds, the same runtime-copy path used by the game.
        if(renderedPreviewLevelMode&&!string.IsNullOrWhiteSpace(renderedPreviewRoomName))roomName=renderedPreviewRoomName.Trim();
        if(string.IsNullOrWhiteSpace(roomName)||core?.Document==null)return false;
        bool worldProject=currentProject!=null&&currentProject.Kind==RexProjectKind.World&&ProjectWorldContainsRoomName(currentProject,roomName);
        if(worldProject)return ProjectSaveDevToolsSettingsForRoom(currentProject,roomName);
        try
        {
            string timeline=projectDevToolsCampaignRoom.Equals(roomName,StringComparison.OrdinalIgnoreCase)?projectDevToolsCampaign:string.Empty;
            string target=DevToolsStandaloneSettingsPath(roomName,timeline);
            if(string.IsNullOrWhiteSpace(target))return false;
            Directory.CreateDirectory(Path.GetDirectoryName(target)??string.Empty);
            if(!SaveDevToolsSettingsWithLayers(target))return false;
            WorldInvalidateRuntimeRenderedRoom(roomName);
            return true;
        }
        catch(Exception ex)
        {
            Log("DEVTOOLS standalone settings autosave failed: "+ex.Message);
            devTools.Status="DevTools autosave failed: "+ex.Message;
            return false;
        }
    }

    private static List<string> ProjectRainWorldRootsForSettings(RexProject p)
    {
        var result=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string candidate in new[]{p?.RainWorldRoot??string.Empty,core?.ImGuiGetRainWorldRoot()??string.Empty})
        {
            if(string.IsNullOrWhiteSpace(candidate))continue;
            try
            {
                string full=Path.GetFullPath(candidate);
                if(!Directory.Exists(Path.Combine(full,"RainWorld_Data","StreamingAssets")))continue;
                if(seen.Add(full))result.Add(full);
            }
            catch{}
        }
        return result;
    }

    [System.ThreadStatic]
    private static int ProjectFindLiveSettingsReentrancy;

    private static string ProjectFindLiveRoomSettingsSource(RexProject p,string roomName,string timeline)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return string.Empty;
        string wanted=ProjectRoomSettingsFileName(roomName,timeline);
        var dirs=new List<string>();
        void AddDir(string path)
        {
            if(string.IsNullOrWhiteSpace(path))return;
            try
            {
                string dir=Directory.Exists(path)?path:(Path.GetDirectoryName(path)??string.Empty);
                if(dir.Length>0&&Directory.Exists(dir)&&!dirs.Any(x=>x.Equals(dir,StringComparison.OrdinalIgnoreCase)))dirs.Add(dir);
            }
            catch{}
        }
        // The integrated preview already knows the exact global RoomSettings source for the
        // currently open room. Reuse that directory before falling back to a manual Rain World
        // tree search; this also fixes projects created from a room opened outside mergedmods.
        AddDir(devTools.SettingsPath);
        // The preview-runtime query re-enters settings resolution (documented mutual cycle);
        // never re-enter it from here - the resolver's own guard stops the other direction,
        // this stops a preview-runtime entry that arrives without that guard on the stack.
        if(ProjectFindLiveSettingsReentrancy==0)
        {
            ProjectFindLiveSettingsReentrancy++;
            try{AddDir(core?.ImGuiGetPreviewRuntimeSettings()?.SettingsPath??string.Empty);}catch{}
            finally{ProjectFindLiveSettingsReentrancy--;}
        }
        AddDir(core?.Document?.FilePath??string.Empty);
        if(p.LevelSources.TryGetValue(roomName,out string levelSource))AddDir(levelSource);
        AddDir(ProjectRoomCachePath(p,roomName));
        foreach(string dir in dirs)
        {
            string f=FindCaseInsensitiveFile(dir,wanted);if(File.Exists(f))return Path.GetFullPath(f);
        }
        return string.Empty;
    }

    private static string ProjectFindEffectiveRainWorldRoomSettings(RexProject p,string roomName,string timeline)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return string.Empty;
        string fileName=ProjectRoomSettingsFileName(roomName,timeline);
        string name=roomName.Trim(),acr=ProjectRegionAcronymFromRoomName(roomName,p.Acronym);
        bool gate=name.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase);
        bool official=ProjectIsOfficialGameRegionAcronym(acr);
        if(gate&&!official)
        {
            // An official gate (GATE_<official>_<official>) belongs to the bundled game data even
            // when the project's own region acronym is custom; custom gates never read game packs.
            try
            {
                string[] parts=name.Split('_',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
                if(parts.Length>=3&&(ProjectIsOfficialGameRegionAcronym(ProjectNormalizeAcronym(parts[1]))||ProjectIsOfficialGameRegionAcronym(ProjectNormalizeAcronym(parts[2]))))official=true;
            }
            catch{}
        }
        if(!official)return string.Empty;
        try
        {
            foreach(string rw in ProjectRainWorldRootsForSettings(p))
            {
                string sa=Path.Combine(rw,"RainWorld_Data","StreamingAssets");if(!Directory.Exists(sa))continue;
                var worldDirs=new List<string>();var gateDirs=new List<string>();var levelsDirs=new List<string>();
                void AddPack(string packRoot)
                {
                    if(string.IsNullOrWhiteSpace(packRoot)||!Directory.Exists(packRoot))return;
                    try
                    {
                        string world=FindCaseInsensitiveDirectory(packRoot,"world");if(!string.IsNullOrWhiteSpace(world)){worldDirs.Add(world);string gates=FindCaseInsensitiveDirectory(world,"gates");if(!string.IsNullOrWhiteSpace(gates))gateDirs.Add(gates);}
                        string levels=FindCaseInsensitiveDirectory(packRoot,"Levels");if(!string.IsNullOrWhiteSpace(levels))levelsDirs.Add(levels);
                    }
                    catch{}
                }
                // Merged output first (complete bundled view), then the vanilla streaming tree,
                // then every modpack installed inside StreamingAssets\mods (e.g. More Slugcats /
                // Downpour for DLC regions such as DM/DS/LM/MS). Detection is fully automatic and
                // install-agnostic; nothing here is specific to one machine or DLC layout.
                AddPack(FindCaseInsensitiveDirectory(sa,"mergedmods"));
                AddPack(sa);
                try
                {
                    string mods=FindCaseInsensitiveDirectory(sa,"mods");
                    if(!string.IsNullOrWhiteSpace(mods))foreach(string d in Directory.EnumerateDirectories(mods))AddPack(d);
                }
                catch{}
                if(gate)
                {
                    foreach(string gates in gateDirs)
                    {
                        string f=FindCaseInsensitiveFile(gates,fileName);if(File.Exists(f)&&!ProjectPathInside(p.Root,f))return Path.GetFullPath(f);
                        string shelters=FindCaseInsensitiveDirectory(gates,"gate_shelters");string f2=string.IsNullOrWhiteSpace(shelters)?string.Empty:FindCaseInsensitiveFile(shelters,fileName);if(File.Exists(f2)&&!ProjectPathInside(p.Root,f2))return Path.GetFullPath(f2);
                    }
                    continue;
                }
                foreach(string world in worldDirs)
                {
                    string roomDir=FindCaseInsensitiveDirectory(world,acr+"-Rooms");
                    string rf=string.IsNullOrWhiteSpace(roomDir)?string.Empty:FindCaseInsensitiveFile(roomDir,fileName);if(File.Exists(rf)&&!ProjectPathInside(p.Root,rf))return Path.GetFullPath(rf);
                }
                foreach(string levels in levelsDirs)
                {
                    string rf=FindCaseInsensitiveFile(levels,fileName);if(File.Exists(rf)&&!ProjectPathInside(p.Root,rf))return Path.GetFullPath(rf);
                }
            }
        }
        catch(Exception ex){Log("PROJECT resolve campaign RoomSettings failed: "+ex.Message);}
        return string.Empty;
    }

    // Reliability fix 2026-11-07 (stack overflow 0xC00000FD): this resolver and the integrated
    // preview settings query are mutually recursive:
    //   ProjectResolveProjectSettingsSource -> ProjectFindLiveRoomSettingsSource
    //   -> core.ImGuiGetPreviewRuntimeSettings -> ReadPreviewRoomSettings
    //   -> FindRoomSettingsPathForPreview -> ProjectResolvePreviewSettingsSource
    //   -> ProjectResolveProjectSettingsSource (same arguments).
    // When no RoomSettings file exists anywhere, every pass makes no progress and the loop
    // exhausts the stack during Add Room / rendered preview init on DevTools worlds. A
    // reentrant resolution now stops descending and returns empty; the outer call keeps all
    // of its own fallbacks (embedded, campaign, authoring cache, runtime folder, Rain World
    // tree), and the preview path falls back to its physical-tree search as before.
    // ThreadStatic: rendered-preview workers resolve settings concurrently with the UI thread;
    // a shared counter races (lost updates) and can leave the guard at 0 mid-cycle, letting the
    // documented mutual recursion run to a stack overflow (0xC00000FD) on region switch.
    [System.ThreadStatic]
    private static int ProjectResolveSettingsReentrancy;

    // REX occasionally writes 0-byte ROOM_settings.txt placeholders (e.g. when registering a
    // world). A file with no actual settings line carries nothing, so base-game rooms should
    // still fall through to the bundled DevTools settings instead of previewing an empty room.
    private static bool ProjectSettingsFileHasContent(string path)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return false;
            foreach(string raw in File.ReadLines(path))
            {
                string t=(raw??string.Empty).Trim();if(t.Length==0||t.StartsWith("//",StringComparison.Ordinal))continue;return true;
            }
        }
        catch{}
        return false;
    }

    private static string ProjectResolveProjectSettingsSource(RexProject p,string roomName,string timeline)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return string.Empty;
        if(ProjectResolveSettingsReentrancy>0)return string.Empty;
        ProjectResolveSettingsReentrancy++;
        try{return ProjectResolveProjectSettingsSourceCore(p,roomName,timeline);}
        finally{ProjectResolveSettingsReentrancy--;}
    }

    private static string ProjectResolveProjectSettingsSourceCore(RexProject p,string roomName,string timeline)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return string.Empty;
        // For World projects the physical mod tree is authoritative for game-facing RoomSettings.
        if(p.Kind==RexProjectKind.World)
        {
            string externalRuntimeFolder=ProjectRuntimeSettingsFolder(p,roomName);
            if(!string.IsNullOrWhiteSpace(externalRuntimeFolder))
            {
                string runtime=FindCaseInsensitiveFile(externalRuntimeFolder,ProjectRoomSettingsFileName(roomName,timeline));
                if(ProjectSettingsFileHasContent(runtime))return Path.GetFullPath(runtime);
            }
        }
        if(string.IsNullOrWhiteSpace(timeline))
        {
            if(ProjectHasEmbeddedSettings(p,roomName)){string embedded=ProjectMaterializeEmbeddedSettings(p,roomName);if(ProjectSettingsFileHasContent(embedded))return embedded;}
            if(p.LevelSettings.TryGetValue(roomName,out string mapped)&&ProjectSettingsFileHasContent(mapped))return mapped;
        }
        else
        {
            string key=ProjectCampaignSettingsKey(roomName,timeline);
            string embeddedCampaign=ProjectMaterializeEmbeddedCampaignSettings(p,roomName,timeline);if(ProjectSettingsFileHasContent(embeddedCampaign))return embeddedCampaign;
            if(p.LevelCampaignSettings.TryGetValue(key,out string mappedCampaign)&&ProjectSettingsFileHasContent(mappedCampaign))return mappedCampaign;
        }

        // A previous autosave may have produced the cache file before the .RE manifest was next
        // rewritten. Do not require the dictionary entry in order to rediscover that exact file.
        string authoring=ProjectAuthoringSettingsPath(p,roomName,timeline);if(ProjectSettingsFileHasContent(authoring))return Path.GetFullPath(authoring);

        string runtimeFolder=ProjectRuntimeSettingsFolder(p,roomName);if(!string.IsNullOrWhiteSpace(runtimeFolder))
        {
            string runtime=FindCaseInsensitiveFile(runtimeFolder,ProjectRoomSettingsFileName(roomName,timeline));if(ProjectSettingsFileHasContent(runtime))return runtime;
        }

        string live=ProjectFindLiveRoomSettingsSource(p,roomName,timeline);if(File.Exists(live))return live;
        return ProjectFindEffectiveRainWorldRoomSettings(p,roomName,timeline);
    }

    internal static string ProjectResolvePreviewSettingsSource(string roomStem,string sourceRoomPath)
    {
        if(currentProject==null||string.IsNullOrWhiteSpace(roomStem))return string.Empty;
        try
        {
            string roomName=string.Empty;
            if(ProjectTryEmbeddedRoomNameForPath(currentProject,sourceRoomPath,out string embedded))roomName=embedded;
            else if(!string.IsNullOrWhiteSpace(sourceRoomPath))
            {
                foreach(var kv in currentProject.LevelSources)if(string.Equals(kv.Value,sourceRoomPath,StringComparison.OrdinalIgnoreCase)){roomName=kv.Key;break;}
            }
            if(string.IsNullOrWhiteSpace(roomName))
            {
                if(currentProject.LevelSources.ContainsKey(roomStem)||ProjectHasEmbeddedLevel(currentProject,roomStem))roomName=roomStem;
                else
                {
                    string stem=Path.GetFileNameWithoutExtension(sourceRoomPath??string.Empty);
                    if(!string.IsNullOrWhiteSpace(stem)&&(currentProject.LevelSources.ContainsKey(stem)||ProjectHasEmbeddedLevel(currentProject,stem)))roomName=stem;
                }
            }
            if(string.IsNullOrWhiteSpace(roomName))return string.Empty;
            string resolved=ProjectResolveProjectSettingsSource(currentProject,roomName,ProjectDevToolsCampaignValue);
            return File.Exists(resolved)?resolved:string.Empty;
        }
        catch{return string.Empty;}
    }

    private static void ProjectLoadBlankCampaignSettings(RexProject p,string roomName,string timeline,string targetPath)
    {
        // Emulate the practical vanilla DevTools workflow used to author a truly separate
        // campaign file: with ROOM_settings.txt temporarily out of the way, the room starts from
        // its parent/default settings and has no room-local Effects/PlacedObjects/Sounds/Triggers.
        // Keep only the visible template choice from Global (when one is explicit) so the user
        // does not lose template context; do NOT copy Global room-local values or objects.
        string template="NONE";bool templateExplicit=false;string global=p!=null?ProjectResolveProjectSettingsSource(p,roomName,string.Empty):DevToolsResolveStandaloneSettingsSource(roomName,string.Empty);
        if(File.Exists(global)&&LoadDevToolsSettingsWithLayers(global)){template=devTools.TemplateName??"NONE";templateExplicit=devTools.RoomTemplateDirectiveExplicit;}
        devTools.Room=new IntegratedDevToolsState.DevRoomSettings();devTools.TemplateName=template;devTools.ResetRoomSettingsSerializationState(templateExplicit);
        devTools.Effects.Clear();devTools.Objects.Clear();devTools.Sounds.Clear();devTools.Triggers.Clear();devTools.UnknownLines.Clear();
        devTools.SettingsPath=targetPath;RebindDevToolsAfterHistoryRestore();devTools.Touch(false);
        devTools.Status=$"Campaign draft (autosave off): {Path.GetFileName(targetPath)}";
    }

    private static bool ProjectLoadDevToolsCampaign(string timeline,bool preserveExisting=false)
    {
        if(core?.Document==null)return false;
        string roomName=DevToolsCampaignCurrentRoomName();if(string.IsNullOrWhiteSpace(roomName))return false;
        timeline=(timeline??string.Empty).Trim();
        if(timeline.IndexOf('~')>=0||timeline.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return false;
        bool worldProject=currentProject!=null&&currentProject.Kind==RexProjectKind.World&&ProjectWorldContainsRoomName(currentProject,roomName);

        // The combo click itself keeps ImGui active, so flush an unsaved edit explicitly before
        // changing which physical settings file the live DevTools state represents. This applies
        // equally to a .RE world and to a loose room opened directly from Rain World/mod files.
        if(projectDevToolsAutosaveRevision!=devTools.Revision&&ProjectDevToolsImplicitSaveAllowed(roomName))
        {
            if(DevToolsSaveSettingsForCurrentRoom(roomName))projectDevToolsAutosaveRevision=devTools.Revision;
        }

        projectDevToolsCampaign=timeline;projectDevToolsCampaignRoom=roomName;
        string target=worldProject?ProjectAuthoringSettingsPath(currentProject,roomName,timeline):DevToolsStandaloneSettingsPath(roomName,timeline);
        if(string.IsNullOrWhiteSpace(target))return false;
        string source=worldProject?ProjectResolveProjectSettingsSource(currentProject,roomName,timeline):DevToolsResolveStandaloneSettingsSource(roomName,timeline);
        bool loaded=false;
        if(File.Exists(source))
        {
            loaded=LoadDevToolsSettingsWithLayers(source,null,preserveExisting);
            if(loaded)
            {
                // Projects keep imported vanilla/mergedmods sources read-only. Loose rooms already
                // resolve to their sibling target, but assigning it here gives both modes one save contract.
                devTools.SettingsPath=target;devTools.ResetUndoHistoryBaseline();
                devTools.Status=string.IsNullOrWhiteSpace(timeline)?$"Campaign: Global - {Path.GetFileName(source)}":preserveExisting?$"Campaign overlay: {timeline} - {Path.GetFileName(source)}":$"Campaign: {timeline} - {Path.GetFileName(source)}";
            }
        }
        else if(!string.IsNullOrWhiteSpace(timeline))
        {
            if(preserveExisting)
            {
                // Fast authoring path: a campaign without its own file inherits the live state that
                // survived the previous campaign. Autosave remains off until the user explicitly
                // creates this campaign file, matching the existing draft contract.
                devTools.SettingsPath=target;RebindDevToolsAfterHistoryRestore();devTools.Touch(false);devTools.ResetUndoHistoryBaseline();
                devTools.Status=$"Campaign overlay draft (autosave off): {Path.GetFileName(target)}";loaded=true;
            }
            else
            {
                ProjectLoadBlankCampaignSettings(worldProject?currentProject:null,roomName,timeline,target);loaded=true;
            }
        }
        else
        {
            // A missing global file is a genuinely clean room-local settings state until authored.
            devTools.Room=new IntegratedDevToolsState.DevRoomSettings();devTools.TemplateName="NONE";devTools.ResetRoomSettingsSerializationState();
            devTools.Effects.Clear();devTools.Objects.Clear();devTools.Sounds.Clear();devTools.Triggers.Clear();devTools.UnknownLines.Clear();
            devTools.SettingsPath=target;RebindDevToolsAfterHistoryRestore();devTools.Touch(false);
            devTools.Status="Campaign: Global - new ROOM_settings.txt";loaded=true;
        }
        RebindDevToolsAfterHistoryRestore();projectDevToolsAutosaveRoom=roomName;projectDevToolsAutosaveDocument=core.Document.FilePath??string.Empty;projectDevToolsAutosaveRevision=devTools.Revision;
        projectDevToolsAutosaveNextAt=ProjectDevToolsNow()+ProjectDevToolsAutosaveIntervalSeconds;
        return loaded;
    }

    private static string ProjectDevToolsTimelineForRoom(string roomName)
    {
        if(string.IsNullOrWhiteSpace(roomName))return string.Empty;
        return projectDevToolsCampaignRoom.Equals(roomName,StringComparison.OrdinalIgnoreCase)?(projectDevToolsCampaign??string.Empty).Trim():string.Empty;
    }

    private static bool ProjectDevToolsCampaignSpecificSettingsExists(string roomName,string timeline)
    {
        timeline=(timeline??string.Empty).Trim();
        if(string.IsNullOrWhiteSpace(roomName)||string.IsNullOrWhiteSpace(timeline))return true;
        try
        {
            bool worldProject=currentProject!=null&&currentProject.Kind==RexProjectKind.World&&ProjectWorldContainsRoomName(currentProject,roomName);
            string source=worldProject?ProjectResolveProjectSettingsSource(currentProject,roomName,timeline):DevToolsResolveStandaloneSettingsSource(roomName,timeline);
            return !string.IsNullOrWhiteSpace(source)&&File.Exists(source);
        }
        catch{return false;}
    }

    private static bool ProjectDevToolsImplicitSaveAllowed(string roomName)
    {
        string timeline=ProjectDevToolsTimelineForRoom(roomName);
        return string.IsNullOrWhiteSpace(timeline)||ProjectDevToolsCampaignSpecificSettingsExists(roomName,timeline);
    }

    private static bool ProjectDevToolsCampaignAvailable()
    {
        if(core?.Document==null)return false;
        string room=DevToolsCampaignCurrentRoomName();if(string.IsNullOrWhiteSpace(room))return false;
        if(currentProject!=null&&currentProject.Kind==RexProjectKind.World&&ProjectWorldContainsRoomName(currentProject,room))return true;
        return !string.IsNullOrWhiteSpace(DevToolsStandaloneSettingsDirectory(room));
    }

    private static string ProjectDevToolsCampaignValue
    {
        get
        {
            if(!ProjectDevToolsCampaignAvailable())return string.Empty;string room=DevToolsCampaignCurrentRoomName();
            if(!room.Equals(projectDevToolsCampaignRoom,StringComparison.OrdinalIgnoreCase)){projectDevToolsCampaign=string.Empty;projectDevToolsCampaignRoom=room;}
            return projectDevToolsCampaign;
        }
    }

    private static void ProjectDevToolsAutosaveAtActionBoundary()
    {
        double now=ProjectDevToolsNow();
        if(core?.Document==null||!devTools.Initialized)
        {
            projectDevToolsAutosaveRevision=devTools.Revision;
            projectDevToolsAutosaveRoom=string.Empty;
            projectDevToolsAutosaveDocument=core?.Document?.FilePath??string.Empty;
            projectDevToolsAutosaveNextAt=now+ProjectDevToolsAutosaveIntervalSeconds;
            return;
        }

        string documentPath=core.Document.FilePath??string.Empty;
        string roomName=DevToolsCampaignCurrentRoomName();
        if(!string.Equals(projectDevToolsAutosaveDocument,documentPath,StringComparison.OrdinalIgnoreCase))
        {
            projectDevToolsAutosaveDocument=documentPath;
            projectDevToolsAutosaveRoom=roomName??string.Empty;
            projectDevToolsCampaign=string.Empty;projectDevToolsCampaignRoom=roomName??string.Empty;
            projectDevToolsAutosaveRevision=devTools.Revision;
            projectDevToolsAutosaveNextAt=now+ProjectDevToolsAutosaveIntervalSeconds;
            return;
        }
        if(string.IsNullOrWhiteSpace(roomName)||!ProjectDevToolsCampaignAvailable())
        {
            projectDevToolsAutosaveRevision=devTools.Revision;
            projectDevToolsAutosaveRoom=roomName??string.Empty;
            projectDevToolsAutosaveNextAt=now+ProjectDevToolsAutosaveIntervalSeconds;
            return;
        }

        if(!string.Equals(projectDevToolsAutosaveRoom,roomName,StringComparison.OrdinalIgnoreCase))
        {
            projectDevToolsAutosaveRoom=roomName;
            projectDevToolsAutosaveRevision=devTools.Revision;
            projectDevToolsAutosaveNextAt=now+ProjectDevToolsAutosaveIntervalSeconds;
            return;
        }

        // Selecting a campaign with no specific ROOM_settings-Timeline.txt is a draft view.
        // Merely browsing/editing that draft must not litter the project/mod with empty campaign
        // files. Only the explicit Create button or File -> Save DevTools Settings TXT arms it.
        if(!ProjectDevToolsImplicitSaveAllowed(roomName))
        {
            projectDevToolsAutosaveRevision=devTools.Revision;
            projectDevToolsAutosaveNextAt=now+ProjectDevToolsAutosaveIntervalSeconds;
            return;
        }

        if(projectDevToolsAutosaveNextAt<=0)projectDevToolsAutosaveNextAt=now+ProjectDevToolsAutosaveIntervalSeconds;
        if(projectDevToolsAutosaveBusy)return;
        if(projectDevToolsAutosaveRevision==devTools.Revision)
        {
            if(now>=projectDevToolsAutosaveNextAt)projectDevToolsAutosaveNextAt=now+ProjectDevToolsAutosaveIntervalSeconds;
            return;
        }
        if(now<projectDevToolsAutosaveNextAt)return;
        if(ProjectDevToolsInteractionActive())return;

        projectDevToolsAutosaveBusy=true;
        try
        {
            if(DevToolsSaveSettingsForCurrentRoom(roomName))
            {
                projectDevToolsAutosaveRevision=devTools.Revision;
                string timeline=projectDevToolsCampaignRoom.Equals(roomName,StringComparison.OrdinalIgnoreCase)?projectDevToolsCampaign:string.Empty;
                devTools.Status=$"Autosaved DevTools settings (5s): {ProjectRoomSettingsFileName(roomName,timeline)}";
            }
        }
        finally
        {
            projectDevToolsAutosaveBusy=false;
            projectDevToolsAutosaveNextAt=now+ProjectDevToolsAutosaveIntervalSeconds;
        }
    }

    private static bool ProjectWorldContainsRoomName(RexProject p,string roomName)
    {
        if(p==null||p.Kind!=RexProjectKind.World||string.IsNullOrWhiteSpace(roomName))return false;
        if(worldRoomByName.ContainsKey(roomName))return true;
        try
        {
            string wf=ProjectCanonicalWorldPath(p);if(!File.Exists(wf))return false;
            bool inRooms=false;
            foreach(string raw in File.ReadLines(wf))
            {
                string line=(raw??string.Empty).Trim();string marker=line.Replace(" ",string.Empty).Replace("\t",string.Empty).ToUpperInvariant();
                if(marker=="ROOMS"){inRooms=true;continue;}if(marker=="ENDROOMS")break;if(!inRooms||line.Length==0||line.StartsWith("//",StringComparison.Ordinal))continue;
                int colon=line.IndexOf(':');string name=(colon>=0?line[..colon]:line).Trim();
                if(name.Equals(roomName,StringComparison.OrdinalIgnoreCase))return true;
            }
        }
        catch{}
        return false;
    }

    private static void ProjectPrepareAutoExportDestination(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return;
        string dir=Path.GetDirectoryName(path)??string.Empty;if(dir.Length>0)Directory.CreateDirectory(dir);
        if(!File.Exists(path))return;
        try
        {
            FileAttributes attr=File.GetAttributes(path);
            if((attr&FileAttributes.ReadOnly)!=0)File.SetAttributes(path,attr&~FileAttributes.ReadOnly);
        }
        catch{}
    }

    private static void ProjectAutoExportCopy(string source,string destination)
    {
        ProjectPrepareAutoExportDestination(destination);
        File.Copy(source,destination,true);
        if(destination.EndsWith(".png",StringComparison.OrdinalIgnoreCase))ProjectFixExportedRoomPngMargins(destination,source);
    }

    // Drizzle's finalImage starts white and the renderer only paints inside the room rect,
    // so exported camera PNGs carry pure-white margins outside the runtime room. Rain World
    // decodes those pixels through the level palette, producing giant white bars in game
    // (vanilla textures use the constant margin code (1,0,0) there). Rewriting only the
    // outside-rect pure-white pixels of runtime exports restores the vanilla margin code
    // without touching official-render PNGs or any painted room content.
    internal static void ProjectFixExportedRoomPngMargins(string destination,string sourcePng=null)
    {
        try
        {
            string dir=Path.GetDirectoryName(destination)??string.Empty;
            string file=Path.GetFileName(destination);
            int us=file.LastIndexOf('_');
            if(us<=0||!file.EndsWith(".png",StringComparison.OrdinalIgnoreCase))return;
            string stem=file.Substring(0,us);
            string suffix=file.Substring(us+1,file.Length-us-5);
            if(!int.TryParse(suffix,NumberStyles.Integer,CultureInfo.InvariantCulture,out int camIndex)||camIndex<1)return;
            // The commit copy loop may copy the PNG before its sibling TXT lands in the
            // destination folder; fall back to the TXT beside the source PNG (staged runtime).
            string txtPath=Path.Combine(dir,stem+".txt");
            if(!File.Exists(txtPath)&&!string.IsNullOrWhiteSpace(sourcePng))
            {
                string alt=Path.Combine(Path.GetDirectoryName(sourcePng)??string.Empty,stem+".txt");
                if(File.Exists(alt))txtPath=alt;
            }
            if(!File.Exists(txtPath))return;
            // Scoped per user: only official vanilla/Downpour/Watcher authoring rooms
            // (shared LevelEditorProjects tree) get the margin rewrite; mod maps untouched.
            bool officialRoom=txtPath.IndexOf("LevelEditorProjects",StringComparison.OrdinalIgnoreCase)>=0
                ||(!string.IsNullOrWhiteSpace(sourcePng)&&sourcePng.IndexOf("LevelEditorProjects",StringComparison.OrdinalIgnoreCase)>=0);
            if(!officialRoom)return;
            var head=new List<string>();
            using(var reader=new StreamReader(txtPath,Encoding.UTF8,true,65536))
            {
                string line;
                while(head.Count<4&&(line=reader.ReadLine())!=null)head.Add(line);
            }
            if(head.Count<4||head[0].TrimStart().StartsWith("[",StringComparison.Ordinal))return;
            string[] dims=head[1].Split('|')[0].Split('*');
            if(dims.Length<2||!int.TryParse(dims[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int w)||!int.TryParse(dims[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out int h)||w<=0||h<=0)return;
            string[] camSegs=head[3].Split('|');
            if(camIndex>camSegs.Length)return;
            string[] xy=camSegs[camIndex-1].Split(',');
            if(xy.Length<2||!float.TryParse(xy[0],NumberStyles.Float,CultureInfo.InvariantCulture,out float cx)||!float.TryParse(xy[1],NumberStyles.Float,CultureInfo.InvariantCulture,out float cy))return;
            int x0=(int)Math.Round(-cx),y0=(int)Math.Round(-cy),x1=x0+w*20,y1=y0+h*20;
            System.Drawing.Bitmap bmp;
            using(var imageStream=new FileStream(destination,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var tmpBmp=new System.Drawing.Bitmap(imageStream))bmp=new System.Drawing.Bitmap(tmpBmp);
            using(bmp)
            {
                if(bmp.Width!=1400||bmp.Height!=800)return;
                var rect=new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height);
                var data=bmp.LockBits(rect,System.Drawing.Imaging.ImageLockMode.ReadWrite,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    int stride=data.Stride;
                    if(stride<=0)return;
                    byte[] buf=new byte[stride*bmp.Height];
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0,buf,0,buf.Length);
                    bool changed=false;
                    for(int y=0;y<bmp.Height;y++)
                    {
                        bool yIn=y>=y0&&y<y1;
                        int row=y*stride;
                        for(int x=0;x<bmp.Width;x++)
                        {
                            if(yIn&&x>=x0&&x<x1)continue;
                            int o=row+x*4;
                            if(buf[o]==255&&buf[o+1]==255&&buf[o+2]==255&&buf[o+3]==255){buf[o]=0;buf[o+1]=0;buf[o+2]=1;buf[o+3]=255;changed=true;}
                        }
                    }
                    if(changed)
                    {
                        // A fresh Drizzle render still has its white camera margin here. At the
                        // outer edge of the painted region the projection leaves a 1-3px band of
                        // a wall/light colour (e.g. index 61) between the white margin and the air
                        // (index 1) inside. Once the white is rewritten above that band reads as a
                        // thin vertical line along the room edge, which vanilla textures do not
                        // have. Strip only the outermost thin run on the left/right camera margin
                        // so thick painted art is kept; gated on a fresh white-margin render so an
                        // already-fixed copy is never eroded a second time.
                        for(int y=0;y<bmp.Height;y++)
                        {
                            if(x0>0)ProjectEraseThinBoundaryRun(buf,stride,y,0,x0,1);
                            if(x1<bmp.Width)ProjectEraseThinBoundaryRun(buf,stride,y,bmp.Width-1,x1-1,-1);
                        }
                        System.Runtime.InteropServices.Marshal.Copy(buf,0,data.Scan0,buf.Length);
                        bmp.UnlockBits(data);
                        bmp.Save(destination,System.Drawing.Imaging.ImageFormat.Png);
                    }
                    else bmp.UnlockBits(data);
                }
                catch{try{bmp.UnlockBits(data);}catch{}}
            }
        }
        catch{}
    }

    // Erase the first non-air run met when walking a row from the camera-margin edge inward,
    // but only when that run is a thin sliver (the Drizzle edge band). Thick runs are real art
    // and are left untouched.
    private static void ProjectEraseThinBoundaryRun(byte[] buf,int stride,int y,int startX,int endX,int step)
    {
        int x=startX;
        while(x!=endX&&ProjectIsMarginAir(buf,y*stride+x*4))x+=step;
        if(x==endX)return;
        int first=x,count=0;
        while(x!=endX&&!ProjectIsMarginAir(buf,y*stride+x*4)){x+=step;count++;}
        if(count<=0||count>6)return;
        x=first;
        for(int i=0;i<count;i++){int o=y*stride+x*4;buf[o]=0;buf[o+1]=0;buf[o+2]=1;buf[o+3]=255;x+=step;}
    }

    private static bool ProjectIsMarginAir(byte[] buf,int o)
    {
        return buf[o]==0&&buf[o+1]==0&&buf[o+2]==1;
    }

    private static string ProjectStageWorldRenderImport(string sourceTxt,string outputDir,string roomName,out string stagedAuthoringPath,out int stagedRuntimeFiles)
    {
        stagedAuthoringPath=string.Empty;stagedRuntimeFiles=0;
        if(string.IsNullOrWhiteSpace(sourceTxt)||!File.Exists(sourceTxt))throw new FileNotFoundException("Render authoring source is missing.",sourceTxt);
        string root=Path.Combine(Path.GetTempPath(),"RainEditorXtreme","render-world-import",Guid.NewGuid().ToString("N"));
        string authoringDir=Path.Combine(root,"authoring"),runtimeDir=Path.Combine(root,"runtime");
        Directory.CreateDirectory(authoringDir);Directory.CreateDirectory(runtimeDir);
        try
        {
            stagedAuthoringPath=Path.Combine(authoringDir,roomName+".txt");
            File.Copy(sourceTxt,stagedAuthoringPath,true);
            string sourceDir=Path.GetDirectoryName(sourceTxt)??string.Empty;
            string light=Path.ChangeExtension(sourceTxt,".png");if(File.Exists(light))File.Copy(light,Path.Combine(authoringDir,Path.GetFileName(light)),true);
            string settings=ProjectFindSettingsSibling(sourceTxt);if(File.Exists(settings))File.Copy(settings,Path.Combine(authoringDir,Path.GetFileName(settings)),true);
            if(Directory.Exists(sourceDir))
            {
                string prefix=roomName+"_settings-";
                foreach(string sf in Directory.EnumerateFiles(sourceDir,"*.txt",SearchOption.TopDirectoryOnly))
                {
                    string stem=Path.GetFileNameWithoutExtension(sf);if(!stem.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
                    File.Copy(sf,Path.Combine(authoringDir,Path.GetFileName(sf)),true);
                }
            }

            string runtimeTxt=FindCaseInsensitiveFile(outputDir,roomName+".txt");
            if(File.Exists(runtimeTxt)){File.Copy(runtimeTxt,Path.Combine(runtimeDir,roomName+".txt"),true);stagedRuntimeFiles++;}
            if(Directory.Exists(outputDir))foreach(string f in Directory.EnumerateFiles(outputDir,roomName+"_*.png",SearchOption.TopDirectoryOnly))
            {File.Copy(f,Path.Combine(runtimeDir,Path.GetFileName(f)),true);stagedRuntimeFiles++;}
            if(File.Exists(settings)){File.Copy(settings,Path.Combine(runtimeDir,Path.GetFileName(settings)),true);stagedRuntimeFiles++;}
            if(Directory.Exists(sourceDir))
            {
                string prefix=roomName+"_settings-";
                foreach(string sf in Directory.EnumerateFiles(sourceDir,"*.txt",SearchOption.TopDirectoryOnly))
                {
                    string stem=Path.GetFileNameWithoutExtension(sf);if(!stem.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
                    File.Copy(sf,Path.Combine(runtimeDir,Path.GetFileName(sf)),true);stagedRuntimeFiles++;
                }
            }
            string text=File.ReadAllText(stagedAuthoringPath,Encoding.UTF8);
            Log($"PROJECT RENDER COPY staged room={roomName} root={root} authoring={stagedAuthoringPath} authoringFormat={(ProjectLooksLikeAuthoringRoomText(text)?"authoring":"runtime-or-unknown")} runtimeFiles={stagedRuntimeFiles}");
            return root;
        }
        catch
        {
            try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}
            throw;
        }
    }

    internal static string ProjectOnOfficialRenderFinished(string sourceTxt,string outputDir,string projectFileAtStart,out bool autoExportCompleted)
    {
        autoExportCompleted=false;
        if(currentProject==null)return " Project auto-export skipped: the project is no longer active.";
        if(!string.IsNullOrWhiteSpace(projectFileAtStart)&&!string.Equals(currentProject.ProjectFile,projectFileAtStart,StringComparison.OrdinalIgnoreCase))return " Project changed while rendering; automatic export was skipped.";
        string stage="initialize",stagePath=string.Empty;
        try
        {
            var p=currentProject;ProjectEnsureCanonicalPaths(p);string roomName=Path.GetFileNameWithoutExtension(sourceTxt??string.Empty);if(roomName.Length==0)return " Project auto-export skipped: rendered room name is empty.";
            bool renderedGate=roomName.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase);
            string preferredAcr=renderedGate?WorldGateNormalizeRegion(worldRegion):string.Empty;
            string targetWorld=string.Empty,targetAcr=ProjectRegionAcronymFromRoomName(roomName,string.IsNullOrWhiteSpace(preferredAcr)?p.Acronym:preferredAcr);
            if(p.Kind==RexProjectKind.World)targetWorld=ProjectWorldForRenderedRoom(p,roomName,out targetAcr,preferredAcr);
            string targetFolder=ProjectRuntimeFolderForRenderedRoom(p,roomName,targetAcr);
            if(string.IsNullOrWhiteSpace(targetFolder))return " Project auto-export skipped: runtime destination is empty.";

            if(p.Kind==RexProjectKind.World)
            {
                // Do not mutate the .RE or its current embedded room before World Editor gets a chance
                // to capture the old room for Ctrl+Z. Stage both the authoring source and Drizzle runtime
                // output outside the project, then commit them as one UI-thread replacement transaction.
                stage="stage World Editor render copy";stagePath=sourceTxt;
                string stageRoot=ProjectStageWorldRenderImport(sourceTxt,outputDir,roomName,out string stagedAuthoring,out int stagedRuntimeFiles);
                if(stagedRuntimeFiles<=0)
                {
                    try{if(Directory.Exists(stageRoot))Directory.Delete(stageRoot,true);}catch{}
                    return " Project auto-export incomplete: no runtime output files were found in '"+outputDir+"'.";
                }
                projectOpenWorldAfterRenderRoomPath=stagedAuthoring;
                projectOpenWorldAfterRenderWorldPath=targetWorld;
                projectOpenWorldAfterRenderStageRoot=stageRoot;
                projectOpenWorldAfterRenderRuntimeFolder=targetFolder;
                projectOpenWorldAfterRenderSettleFrames=0;
                projectOpenWorldAfterRenderPending=true;
                autoExportCompleted=true;
                string exportLabel=roomName.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase)?"world/gates":"world/"+targetAcr.ToLowerInvariant()+"-rooms";
                return $" Staged {roomName} for atomic World Editor import to {exportLabel} ({stagedRuntimeFiles} runtime file(s)).";
            }

            stage="create runtime folder";stagePath=targetFolder;Directory.CreateDirectory(targetFolder);
            stage="capture authoring room";stagePath=sourceTxt;ProjectCaptureEmbeddedRoom(p,roomName,sourceTxt,false);
            int copied=0;string runtimeTxt=FindCaseInsensitiveFile(outputDir,roomName+".txt");
            if(File.Exists(runtimeTxt))
            {
                string dst=Path.Combine(targetFolder,roomName+".txt");stage="copy runtime TXT";stagePath=dst;ProjectAutoExportCopy(runtimeTxt,dst);copied++;
            }
            if(Directory.Exists(outputDir))foreach(string f in Directory.EnumerateFiles(outputDir,roomName+"_*.png",SearchOption.TopDirectoryOnly))
            {
                string dst=Path.Combine(targetFolder,Path.GetFileName(f));stage="copy rendered PNG";stagePath=dst;ProjectAutoExportCopy(f,dst);copied++;
            }
            string settings=ProjectFindSettingsSibling(sourceTxt);if(File.Exists(settings))
            {
                string dst=Path.Combine(targetFolder,Path.GetFileName(settings));stage="copy room settings";stagePath=dst;ProjectAutoExportCopy(settings,dst);copied++;
            }
            string sourceDir=Path.GetDirectoryName(sourceTxt)??string.Empty;if(Directory.Exists(sourceDir))
            {
                string campaignPrefix=roomName+"_settings-";foreach(string sf in Directory.EnumerateFiles(sourceDir,"*.txt",SearchOption.TopDirectoryOnly))
                {
                    string stem=Path.GetFileNameWithoutExtension(sf);if(!stem.StartsWith(campaignPrefix,StringComparison.OrdinalIgnoreCase))continue;
                    string dst=Path.Combine(targetFolder,Path.GetFileName(sf));stage="copy campaign room settings";stagePath=dst;ProjectAutoExportCopy(sf,dst);copied++;
                }
            }
            stage="materialize embedded room";stagePath=ProjectWorkingFolder(p);string materialized=ProjectMaterializeEmbeddedRoom(p,roomName);if(!string.IsNullOrWhiteSpace(materialized))p.LastLevel=materialized;
            string manifestNote=string.Empty;
            try
            {
                stage="write project manifest";stagePath=p.ProjectFile;ProjectPrepareAutoExportDestination(p.ProjectFile);
                ProjectWriteReDeferredWorldAutosave(p);
            }
            catch(Exception manifestEx)
            {
                string manifestPath=p.ProjectFile??string.Empty;
                Log("PROJECT official render manifest update deferred | path: "+manifestPath+Environment.NewLine+manifestEx);
                try{string manifestTmp=manifestPath+".tmp";if(File.Exists(manifestTmp))File.Delete(manifestTmp);}catch{}
                manifestNote=" Project manifest update skipped (render/export succeeded): "+manifestEx.Message;
            }
            if(copied<=0)return " Project auto-export incomplete: no runtime output files were found in '"+outputDir+"'.";
            autoExportCompleted=true;
            return $" Auto-exported {roomName} to project levels ({copied} file(s))."+manifestNote;
        }
        catch(Exception ex)
        {
            string where=string.IsNullOrWhiteSpace(stagePath)?string.Empty:" | path: "+stagePath;
            Log("PROJECT official render auto-export failed stage="+stage+where+Environment.NewLine+ex);
            return " Project auto-export failed at "+stage+where+" | "+ex.Message;
        }
    }

    private static bool ProjectTryGetRoomSourceExisting(string roomName,out string path)
    {
        path=string.Empty;if(currentProject==null||string.IsNullOrWhiteSpace(roomName))return false;
        if(currentProject.LevelSources.TryGetValue(roomName,out path)&&!string.IsNullOrWhiteSpace(path)&&File.Exists(path))return true;
        if(ProjectHasEmbeddedLevel(currentProject,roomName))
        {
            string cached=ProjectRoomCachePath(currentProject,roomName);
            if(File.Exists(cached)){path=cached;currentProject.LevelSources[roomName]=cached;return true;}
        }
        path=string.Empty;return false;
    }

    private static bool ProjectTryGetRoomSource(string roomName,out string path)
    {
        path=string.Empty;if(currentProject==null||string.IsNullOrWhiteSpace(roomName))return false;
        // Hot path: project activation already materializes authoring rooms. Opening/reloading a
        // World Editor room must not rewrite the same multi-megabyte TXT/light/settings bundle.
        if(ProjectTryGetRoomSourceExisting(roomName,out path))return true;
        if(ProjectHasEmbeddedLevel(currentProject,roomName)){path=ProjectMaterializeEmbeddedRoom(currentProject,roomName);return File.Exists(path);}
        if(currentProject.LevelSources.TryGetValue(roomName,out path)&&File.Exists(path)){ProjectCaptureEmbeddedRoom(currentProject,roomName,path,true);path=ProjectMaterializeEmbeddedRoom(currentProject,roomName);return File.Exists(path);}
        path=string.Empty;return false;
    }

    private static bool ProjectCanOpenRoomSource(WorldRoom room)
    {
        if(currentProject==null||room==null||string.IsNullOrWhiteSpace(room.Name))return false;
        // UI availability is queried from World Editor context menus/double-click paths. Never
        // materialize embedded TXT or read/capture files just to decide whether a menu item is enabled.
        if(ProjectHasEmbeddedLevel(currentProject,room.Name))return true;
        return currentProject.LevelSources.TryGetValue(room.Name,out string src)&&!string.IsNullOrWhiteSpace(src);
    }

    private static void ProjectOpenRoomInLevelEditor(WorldRoom room)
    {
        if(currentProject==null||room==null)return;
        if(!ProjectTryGetRoomSource(room.Name,out string src)){worldStatus=$"Project has no embedded room TXT for {room.Name}. Open or render the room once so it can be stored in the .RE.";return;}
        // ImGuiOpenPath -> ProjectNotifyLevelOpened already updates the project context. Do not
        // capture/write the room a second time merely because it was opened.
        RequestUnsavedAction("Open room",()=>{WorldEndRenderedPreviewLevelMode();core.ImGuiOpenPath(src);SetMainEditorTab(MainEditorTab.LevelEditor);});
    }

    private static void ProjectRenameRuntimeAssetFamily(RexProject p,string folder,string oldName,string newName)
    {
        if(p==null||string.IsNullOrWhiteSpace(folder)||!Directory.Exists(folder)||string.IsNullOrWhiteSpace(oldName)||string.IsNullOrWhiteSpace(newName))return;
        try
        {
            foreach(string file in Directory.EnumerateFiles(folder,oldName+"*",SearchOption.TopDirectoryOnly).ToList())
            {
                string fn=Path.GetFileName(file);if(!fn.StartsWith(oldName,StringComparison.OrdinalIgnoreCase))continue;
                if(fn.Length>oldName.Length&&fn[oldName.Length]!='_'&&fn[oldName.Length]!='.')continue;
                string target=Path.Combine(folder,newName+fn[oldName.Length..]);
                if(Path.GetFullPath(file).Equals(Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase))continue;
                File.Move(file,target,true);
            }
        }
        catch(Exception ex){Log("PROJECT runtime room asset rename failed: "+ex.Message);}
    }

    private static bool ProjectRoomFamilyFileName(string fileName,string roomName)
    {
        if(string.IsNullOrWhiteSpace(fileName)||string.IsNullOrWhiteSpace(roomName)||!fileName.StartsWith(roomName,StringComparison.OrdinalIgnoreCase))return false;
        if(fileName.Length==roomName.Length)return true;
        char c=fileName[roomName.Length];return c=='_'||c=='.';
    }

    private static int ProjectMoveRuntimeAssetFamily(string sourceFolder,string targetFolder,string roomName)
    {
        if(string.IsNullOrWhiteSpace(sourceFolder)||string.IsNullOrWhiteSpace(targetFolder)||string.IsNullOrWhiteSpace(roomName))return 0;
        string source,target;
        try{source=Path.GetFullPath(sourceFolder);target=Path.GetFullPath(targetFolder);}catch{return 0;}
        if(source.Equals(target,StringComparison.OrdinalIgnoreCase)||!Directory.Exists(source))return 0;
        try
        {
            Directory.CreateDirectory(target);int moved=0;
            foreach(string file in Directory.EnumerateFiles(source,"*",SearchOption.TopDirectoryOnly).ToList())
            {
                string fn=Path.GetFileName(file);if(!ProjectRoomFamilyFileName(fn,roomName))continue;
                string destination=Path.Combine(target,fn);
                if(Path.GetFullPath(file).Equals(Path.GetFullPath(destination),StringComparison.OrdinalIgnoreCase))continue;
                File.Move(file,destination,true);moved++;
            }
            return moved;
        }
        catch(Exception ex){Log($"PROJECT runtime room family move failed {roomName}: {ex.Message}");return 0;}
    }

    private static void ProjectPlaceRuntimeAssetFamilyForRoomKind(RexProject p,string roomName,bool wasGate,bool isGate)
    {
        if(p==null||p.Kind!=RexProjectKind.World||string.IsNullOrWhiteSpace(roomName))return;
        ProjectEnsureCanonicalPaths(p);
        // Runtime room assets follow room identity in the EXTERNAL mod tree. A gate belongs in
        // world/gates; locks.txt is separate metadata and is never an asset destination.
        string source=isGate?p.RoomFolder:p.GateFolder;
        string target=isGate?p.GateFolder:p.RoomFolder;
        // Normal -> normal has no relocation. Gate -> gate still probes the normal room folder so a
        // previously misplaced gate family is repaired on the next rename. Gate -> normal is used by
        // rename history/explicit classification restoration.
        if(!isGate&&!wasGate)return;
        int moved=ProjectMoveRuntimeAssetFamily(source,target,roomName);
        if(moved>0)Log($"PROJECT runtime room family relocated room={roomName} kind={(isGate?"gate":"room")} files={moved} from={source} to={target}");
    }

    private static IEnumerable<string> ProjectRoomOwnedFileCandidates(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))yield break;
        ProjectEnsureCanonicalPaths(p);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirs=new List<string>{ProjectWorkingFolder(p),p.RoomFolder,p.GateFolder,p.ArenaFolder};
        // A room can live in several regions: its files may sit in any region's
        // <acr>-rooms folder under the writable root, not just the primary one.
        try
        {
            string worldRoot=Path.Combine(ProjectWritableRoot(p),"world");
            if(Directory.Exists(worldRoot))
            {
                foreach(string d in Directory.EnumerateDirectories(worldRoot,"*-rooms"))dirs.Add(d);
                string gates=FindCaseInsensitiveDirectory(worldRoot,"gates");if(gates.Length>0)dirs.Add(gates);
            }
        }
        catch{}
        foreach(string rawDir in dirs)
        {
            if(string.IsNullOrWhiteSpace(rawDir))continue;string dir;
            try{dir=Path.GetFullPath(rawDir);}catch{continue;}
            // Workshop/source trees are read-only. Only the local project workspace/cache is owned.
            if(ProjectPathInsideWorkshopSource(p,dir))continue;
            bool owned=ProjectPathInside(ProjectWritableRoot(p),dir)||ProjectPathInside(ProjectWorkingFolder(p),dir);
            if(!owned||!Directory.Exists(dir))continue;
            IEnumerable<string> files;try{files=Directory.EnumerateFiles(dir,"*",SearchOption.TopDirectoryOnly).ToArray();}catch{continue;}
            foreach(string file in files)
            {
                if(!ProjectRoomFamilyFileName(Path.GetFileName(file),roomName))continue;
                string full;try{full=Path.GetFullPath(file);}catch{continue;}if(seen.Add(full))yield return full;
            }
        }
    }

    private static IEnumerable<string> ProjectRoomKnownMapFiles(RexProject p)
    {
        if(p==null)yield break;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(List<string> dst,string path)
        {
            if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;
            try{path=Path.GetFullPath(path);}catch{return;}
            if(ProjectPathInsideWorkshopSource(p,path))return;
            if(seen.Add(path))dst.Add(path);
        }
        var result=new List<string>();Add(result,worldMapPath);Add(result,p.MapTxt);
        try
        {
            string authorRoot=Path.Combine(ProjectWorkingFolder(p),".rex-authoring","map");
            if(Directory.Exists(authorRoot))foreach(string f in Directory.EnumerateFiles(authorRoot,"map_*.txt",SearchOption.AllDirectories))Add(result,f);
        }catch{}
        try
        {
            string runtimeRoot=Path.Combine(ProjectWritableRoot(p),"world");
            if(Directory.Exists(runtimeRoot))foreach(string f in Directory.EnumerateFiles(runtimeRoot,"map_*.txt",SearchOption.AllDirectories))Add(result,f);
        }catch{}
        foreach(string f in result)yield return f;
    }

    private static string ProjectMapAcronymFromPath(string path)
    {
        try
        {
            string parent=Path.GetFileName(Path.GetDirectoryName(path)??string.Empty);
            if(parent.Length>0&&parent.Length<=8&&!parent.Equals("map",StringComparison.OrdinalIgnoreCase))
            {
                string p=ProjectNormalizeAcronym(parent);if(p.Length>0)return p;
            }
            string stem=Path.GetFileNameWithoutExtension(path)??string.Empty;
            if(stem.StartsWith("map_",StringComparison.OrdinalIgnoreCase))
            {
                string tail=stem[4..];int dash=tail.IndexOf('-');if(dash>0)tail=tail[..dash];
                string a=ProjectNormalizeAcronym(tail);if(a.Length>0)return a;
            }
        }catch{}
        return string.Empty;
    }

    private static string ProjectMapImageMetaForMap(string mapPath)
    {
        if(string.IsNullOrWhiteSpace(mapPath))return string.Empty;
        try
        {
            string dir=Path.GetDirectoryName(mapPath)??string.Empty,stem=Path.GetFileNameWithoutExtension(mapPath)??string.Empty;
            string suffix=stem.StartsWith("map_",StringComparison.OrdinalIgnoreCase)?stem[4..]:stem;
            string exact=FindCaseInsensitiveFile(dir,"map_image_"+suffix+".txt");
            return File.Exists(exact)?exact:Path.Combine(dir,"map_image_"+suffix+".txt");
        }catch{return string.Empty;}
    }

    private static IEnumerable<string> ProjectRoomDeletionExternalFiles(RexProject p,string roomName)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var result=new List<string>();
        void Add(string path)
        {
            if(string.IsNullOrWhiteSpace(path))return;try{path=Path.GetFullPath(path);}catch{return;}
            if(seen.Add(path))result.Add(path);
        }
        try{foreach(string x in WorldUndoExternalFileCandidates())Add(x);}catch{}
        if(p!=null)
        {
            try{foreach(string x in ProjectRoomOwnedFileCandidates(p,roomName))Add(x);}catch{}
            try
            {
                ProjectCollectAllExternalWorldFiles(p,out var undoFullWorlds,out var undoModifyWorlds);
                foreach(string wf in undoFullWorlds)
                {
                    Add(wf);string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(wf));
                    if(acr.Length>0){Add(ProjectWorldModifyPatchPath(p,acr));if(!ProjectIsOfficialGameRegionAcronym(acr))Add(Path.Combine(ProjectWritableRoot(p),"world",acr.ToLowerInvariant(),"world_"+acr.ToLowerInvariant()+".txt"));}
                }
                foreach(string wf in undoModifyWorlds)Add(wf);
            }catch{}
            try
            {
                foreach(string mf in ProjectRoomKnownMapFiles(p))
                {
                    Add(mf);Add(ProjectMapImageMetaForMap(mf));string acr=ProjectMapAcronymFromPath(mf);if(acr.Length>0)Add(ProjectMapModifyPatchPath(p,acr,mf));
                }
            }catch{}
            try{Add(p.GateLocksFile);Add(Path.Combine(ProjectWritableRoot(p),"modify","world","gates","locks.txt"));Add(Path.Combine(ProjectWritableRoot(p),"world","gates","locks.txt"));}catch{}
        }
        return result;
    }

    private static ProjectRoomDeleteUndoState ProjectCaptureRoomDeleteUndoState(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return null;roomName=Path.GetFileNameWithoutExtension(roomName.Trim());
        var state=new ProjectRoomDeleteUndoState{RoomName=roomName,LastLevel=p.LastLevel??string.Empty};
        try
        {
            if(ProjectEnsureEmbeddedLevelLoaded(p,roomName)&&p.EmbeddedLevelText.TryGetValue(roomName,out string level)){state.HadLevel=true;state.LevelText=level;}
            else if(p.LevelSources.TryGetValue(roomName,out string src)&&File.Exists(src)){state.HadLevel=true;state.LevelText=File.ReadAllText(src,Encoding.UTF8);}
            if(ProjectEnsureEmbeddedLightLoaded(p,roomName)&&p.EmbeddedLightPng.TryGetValue(roomName,out string light)){state.HadLight=true;state.LightPng=light;}
            else if(p.LevelLightmaps.TryGetValue(roomName,out string png)&&File.Exists(png)){state.HadLight=true;state.LightPng=Convert.ToBase64String(File.ReadAllBytes(png));}
            if(ProjectEnsureEmbeddedSettingsLoaded(p,roomName)&&p.EmbeddedSettingsText.TryGetValue(roomName,out string settings)){state.HadSettings=true;state.SettingsText=settings;}
            else if(p.LevelSettings.TryGetValue(roomName,out string st)&&File.Exists(st)){state.HadSettings=true;state.SettingsText=File.ReadAllText(st,Encoding.UTF8);}
            var campaignKeys=ProjectPayloadKeys(p.EmbeddedCampaignSettingsText,p.LazyEmbeddedCampaignSettings,p.PendingEmbeddedCampaignSettingsFiles)
                .Concat(p.LevelCampaignSettings.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(string key in campaignKeys)
            {
                if(!ProjectTrySplitCampaignSettingsKey(key,out string r,out _)||!r.Equals(roomName,StringComparison.OrdinalIgnoreCase))continue;
                if(ProjectEnsureEmbeddedCampaignSettingsLoaded(p,key)&&p.EmbeddedCampaignSettingsText.TryGetValue(key,out string value))state.CampaignSettings[key]=value;
                else if(p.LevelCampaignSettings.TryGetValue(key,out string path)&&File.Exists(path))state.CampaignSettings[key]=File.ReadAllText(path,Encoding.UTF8);
            }
        }catch(Exception ex){Log("PROJECT delete-room undo capture failed "+roomName+": "+ex.Message);}
        return state;
    }

    private static bool ProjectLastLevelBelongsToRoom(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(p.LastLevel)||string.IsNullOrWhiteSpace(roomName))return false;
        try{return Path.GetFileNameWithoutExtension(p.LastLevel).Equals(roomName,StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }

    private static void ProjectClearRoomManifestData(RexProject p,string roomName)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return;
        p.EmbeddedLevelText.Remove(roomName);p.LazyEmbeddedLevels.Remove(roomName);p.PendingEmbeddedLevelFiles.Remove(roomName);
        p.EmbeddedLightPng.Remove(roomName);p.LazyEmbeddedLights.Remove(roomName);p.PendingEmbeddedLightFiles.Remove(roomName);
        p.EmbeddedSettingsText.Remove(roomName);p.LazyEmbeddedSettings.Remove(roomName);p.PendingEmbeddedSettingsFiles.Remove(roomName);
        p.LevelSources.Remove(roomName);p.LevelLightmaps.Remove(roomName);p.LevelSettings.Remove(roomName);
        foreach(string key in ProjectPayloadKeys(p.EmbeddedCampaignSettingsText,p.LazyEmbeddedCampaignSettings,p.PendingEmbeddedCampaignSettingsFiles)
            .Concat(p.LevelCampaignSettings.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
        {
            if(!ProjectTrySplitCampaignSettingsKey(key,out string r,out _)||!r.Equals(roomName,StringComparison.OrdinalIgnoreCase))continue;
            p.EmbeddedCampaignSettingsText.Remove(key);p.LazyEmbeddedCampaignSettings.Remove(key);p.PendingEmbeddedCampaignSettingsFiles.Remove(key);p.LevelCampaignSettings.Remove(key);
        }
        if(ProjectLastLevelBelongsToRoom(p,roomName))p.LastLevel=string.Empty;
    }

    private static void ProjectDeleteRoomOwnedFiles(RexProject p,string roomName)
    {
        if(p==null)return;
        foreach(string file in ProjectRoomOwnedFileCandidates(p,roomName).ToArray())try{if(File.Exists(file))File.Delete(file);}catch(Exception ex){Log("PROJECT delete-room file failed "+file+": "+ex.Message);}
        ProjectDropPreviewCacheForRoom(p,roomName);
    }

    private static bool ProjectDeleteRoomRowsFromWorldFile(string path,string roomName)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path)||string.IsNullOrWhiteSpace(roomName))return false;
        var lines=File.ReadAllLines(path).ToList();bool inRooms=false,inCreatures=false,inConditional=false,changed=false;
        for(int i=lines.Count-1;i>=0;i--)
        {
            string raw=lines[i],body=raw;int commentAt=body.IndexOf("//",StringComparison.Ordinal);string comment=commentAt>=0?body[commentAt..]:string.Empty;if(commentAt>=0)body=body[..commentAt];
            string trimmed=body.Trim(),marker=trimmed.Replace(" ",string.Empty).Replace("\t",string.Empty).ToUpperInvariant();
            if(marker=="ENDROOMS"||marker=="ENDROOM"){inRooms=true;continue;}if(marker=="ROOMS"){inRooms=false;continue;}
            if(marker=="ENDCREATURES"){inCreatures=true;continue;}if(marker=="CREATURES"){inCreatures=false;continue;}
            if(marker=="ENDCONDITIONALLINKS"){inConditional=true;continue;}if(marker=="CONDITIONALLINKS"){inConditional=false;continue;}if(trimmed.Length==0)continue;
            if(inConditional&&WorldTryParseConditionalLinkLine(raw,i,out var conditional)&&conditional!=null
                &&(conditional.RoomName.Equals(roomName,StringComparison.OrdinalIgnoreCase)||conditional.Target.Equals(roomName,StringComparison.OrdinalIgnoreCase)||conditional.Destination.Equals(roomName,StringComparison.OrdinalIgnoreCase)))
            {lines.RemoveAt(i);changed=true;continue;}
            string stripped=trimmed;string prefix=WorldTakePreprocessorPrefix(ref stripped,out _);
            if(inRooms)
            {
                int c1=stripped.IndexOf(':');if(c1<=0)continue;string rowName=stripped[..c1].Trim();
                if(rowName.Equals(roomName,StringComparison.OrdinalIgnoreCase)){lines.RemoveAt(i);changed=true;continue;}
                int c2=stripped.IndexOf(':',c1+1);string connectionPart=c2>=0?stripped[(c1+1)..c2]:stripped[(c1+1)..];
                string[] con=connectionPart.Split(',');bool rowChanged=false;
                for(int k=0;k<con.Length;k++)if(con[k].Trim().Equals(roomName,StringComparison.OrdinalIgnoreCase)){con[k]=" DISCONNECTED";rowChanged=true;}
                if(rowChanged)
                {
                    string lead=body[..(body.Length-body.TrimStart().Length)];string tail=c2>=0?stripped[c2..]:string.Empty;
                    string rebuilt=lead+prefix+rowName+" : "+string.Join(", ",con.Select(x=>x.Trim()))+tail;
                    if(comment.Length>0)rebuilt+=" "+comment.TrimStart();lines[i]=rebuilt;changed=true;
                }
            }
            else if(inCreatures)
            {
                string creatureRoom=string.Empty;
                if(stripped.StartsWith("LINEAGE",StringComparison.OrdinalIgnoreCase)){string[] f=stripped.Split(new[]{" : "},StringSplitOptions.None);if(f.Length<2)f=stripped.Split(':');if(f.Length>=2)creatureRoom=f[1].Trim();}
                else{int sep=stripped.IndexOf(" : ",StringComparison.Ordinal);if(sep<0)sep=stripped.IndexOf(':');if(sep>0)creatureRoom=stripped[..sep].Trim();}
                if(creatureRoom.Equals(roomName,StringComparison.OrdinalIgnoreCase)){lines.RemoveAt(i);changed=true;}
            }
        }
        if(changed)File.WriteAllLines(path,lines,new UTF8Encoding(false));return changed;
    }

    private static bool ProjectDeleteRoomRowsFromMapFile(string path,string roomName)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path)||string.IsNullOrWhiteSpace(roomName))return false;
        var lines=File.ReadAllLines(path).ToList();bool changed=false;
        for(int i=lines.Count-1;i>=0;i--)
        {
            string raw=lines[i],body=raw;int ci=body.IndexOf("//",StringComparison.Ordinal);if(ci>=0)body=body[..ci];string t=body.Trim();if(t.Length==0)continue;
            int colon=t.IndexOf(':');if(colon<=0)continue;string head=t[..colon].Trim();
            if(head.Equals(roomName,StringComparison.OrdinalIgnoreCase)&&WorldTryParseMapEntry(t,out _)){lines.RemoveAt(i);changed=true;continue;}
            if(head.Equals("Connection",StringComparison.OrdinalIgnoreCase))
            {
                string[] p=t[(colon+1)..].Split(',');if(p.Length>=2&&(p[0].Trim().Equals(roomName,StringComparison.OrdinalIgnoreCase)||p[1].Trim().Equals(roomName,StringComparison.OrdinalIgnoreCase))){lines.RemoveAt(i);changed=true;}
            }
        }
        if(changed)File.WriteAllLines(path,lines,new UTF8Encoding(false));
        string meta=ProjectMapImageMetaForMap(path);if(File.Exists(meta))try
        {
            var m=File.ReadAllLines(meta).Where(line=>{int c=line.IndexOf(':');return c<=0||!line[..c].Trim().Equals(roomName,StringComparison.OrdinalIgnoreCase);}).ToArray();
            if(m.Length!=File.ReadAllLines(meta).Length){File.WriteAllLines(meta,m,new UTF8Encoding(false));changed=true;}
        }catch{}
        return changed;
    }

    private static void ProjectDeleteRoomGateLock(RexProject p,string roomName)
    {
        if(p==null||!WorldGateTryParseCanonicalName(roomName,out _,out _))return;
        var paths=new[]{p.GateLocksFile,Path.Combine(ProjectWritableRoot(p),"modify","world","gates","locks.txt"),Path.Combine(ProjectWritableRoot(p),"world","gates","locks.txt")}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach(string path in paths)try
        {
            if(!File.Exists(path)||ProjectPathInsideWorkshopSource(p,path))continue;var lines=File.ReadAllLines(path).ToList();int before=lines.Count;
            lines.RemoveAll(raw=>{string stripped=WorldGateStripModifyPrefix(raw);string[] parts=System.Text.RegularExpressions.Regex.Split(stripped,"\\s+:\\s+");return parts.Length>0&&parts[0].Trim().Equals(roomName,StringComparison.OrdinalIgnoreCase);});
            if(lines.Count!=before)File.WriteAllLines(path,lines,new UTF8Encoding(false));
        }catch(Exception ex){Log("PROJECT delete-room gate lock failed "+path+": "+ex.Message);}
    }

    // Every external world file a room deletion must reach: gate-known authoring
    // files plus every full world_*.txt under world/ (all regions, since a room
    // can be listed in several regions), and modify/world overlays separately.
    private static void ProjectCollectAllExternalWorldFiles(RexProject p,out List<string> fullFiles,out List<string> modifyFiles)
    {
        var fullList=new List<string>();var modifyList=new List<string>();
        fullFiles=fullList;modifyFiles=modifyList;
        if(p==null||p.Kind!=RexProjectKind.World)return;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddFull(string f)
        {
            if(string.IsNullOrWhiteSpace(f))return;
            string full;try{full=Path.GetFullPath(f);}catch{return;}
            if(ProjectPathInsideWorkshopSource(p,full))return;
            if(File.Exists(full)&&seen.Add(full))fullList.Add(full);
        }
        foreach(string f in ProjectGateKnownWorldFiles(p))AddFull(f);
        string root=ProjectWritableRoot(p);
        try
        {
            string worldRoot=Path.Combine(root,"world");
            if(Directory.Exists(worldRoot))foreach(string f in Directory.EnumerateFiles(worldRoot,"world_*.txt",SearchOption.AllDirectories))
            {
                string parent=Path.GetFileName(Path.GetDirectoryName(f)??string.Empty);
                if(parent.EndsWith("-rooms",StringComparison.OrdinalIgnoreCase)||parent.Equals("gates",StringComparison.OrdinalIgnoreCase))continue;
                AddFull(f);
            }
        }
        catch{}
        try
        {
            string modRoot=Path.Combine(root,"modify","world");
            if(Directory.Exists(modRoot))foreach(string f in Directory.EnumerateFiles(modRoot,"world_*.txt",SearchOption.AllDirectories))
            {
                string parent=Path.GetFileName(Path.GetDirectoryName(f)??string.Empty);
                if(parent.EndsWith("-rooms",StringComparison.OrdinalIgnoreCase)||parent.Equals("gates",StringComparison.OrdinalIgnoreCase))continue;
                string full;try{full=Path.GetFullPath(f);}catch{continue;}
                if(ProjectPathInsideWorkshopSource(p,full)||seen.Contains(full))continue;
                if(!modifyList.Contains(full))modifyList.Add(full);
            }
        }
        catch{}
    }

    private static void ProjectDeleteRoomFromAllWorldData(RexProject p,string roomName)
    {
        if(p==null||p.Kind!=RexProjectKind.World)return;
        ProjectCollectAllExternalWorldFiles(p,out var fullWorlds,out var modifyWorlds);
        foreach(string wf in fullWorlds)try
        {
            if(!ProjectDeleteRoomRowsFromWorldFile(wf,roomName))continue;string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(wf));
            ProjectSyncExistingRegionWorldPatch(p,wf);
            if(acr.Length>0&&!ProjectIsOfficialGameRegionAcronym(acr))
            {
                string dst=Path.Combine(ProjectWritableRoot(p),"world",acr.ToLowerInvariant(),"world_"+acr.ToLowerInvariant()+".txt");
                try{if(!Path.GetFullPath(wf).Equals(Path.GetFullPath(dst),StringComparison.OrdinalIgnoreCase)){Directory.CreateDirectory(Path.GetDirectoryName(dst)??ProjectWritableRoot(p));File.Copy(wf,dst,true);}}catch(Exception ex2){Log("PROJECT delete-room world copy failed "+dst+": "+ex2.Message);}
            }
        }catch(Exception ex){Log("PROJECT delete-room world cleanup failed "+wf+": "+ex.Message);}
        foreach(string wf in modifyWorlds)try{ProjectDeleteRoomRowsFromWorldFile(wf,roomName);}catch(Exception ex){Log("PROJECT delete-room modify world cleanup failed "+wf+": "+ex.Message);}
        foreach(string mf in ProjectRoomKnownMapFiles(p).ToArray())try
        {
            if(!ProjectDeleteRoomRowsFromMapFile(mf,roomName))continue;string acr=ProjectMapAcronymFromPath(mf);if(acr.Length==0)continue;
            string oldRegion=worldRegion;try{worldRegion=acr;ProjectSyncExistingRegionMapPatch(p,mf);}finally{worldRegion=oldRegion;}
        }catch(Exception ex){Log("PROJECT delete-room map cleanup failed "+mf+": "+ex.Message);}
        ProjectDeleteRoomGateLock(p,roomName);
    }

    private static void ProjectDeleteRoomEverywhere(RexProject p,string roomName,bool writeManifest=true)
    {
        if(p==null||string.IsNullOrWhiteSpace(roomName))return;roomName=Path.GetFileNameWithoutExtension(roomName.Trim());
        ProjectEnsureCanonicalPaths(p);ProjectClearRoomManifestData(p,roomName);ProjectDeleteRoomOwnedFiles(p,roomName);ProjectDeleteRoomFromAllWorldData(p,roomName);
        if(writeManifest&&!projectActivationInProgress)ProjectWriteRe(p);
    }

    private static void ProjectRestoreRoomDeleteUndoState(RexProject p,ProjectRoomDeleteUndoState state)
    {
        if(p==null||state==null||string.IsNullOrWhiteSpace(state.RoomName))return;string roomName=state.RoomName;
        ProjectClearRoomManifestData(p,roomName);
        if(state.HadLevel)p.EmbeddedLevelText[roomName]=state.LevelText??string.Empty;
        if(state.HadLight)p.EmbeddedLightPng[roomName]=state.LightPng??string.Empty;
        if(state.HadSettings)p.EmbeddedSettingsText[roomName]=state.SettingsText??string.Empty;
        foreach(var kv in state.CampaignSettings)p.EmbeddedCampaignSettingsText[kv.Key]=kv.Value??string.Empty;
        if(state.HadLevel)ProjectMaterializeEmbeddedRoom(p,roomName);
        p.LastLevel=state.LastLevel??string.Empty;
        // Do not rewrite the whole .RE while Ctrl+Z/Ctrl+R is halfway through restoring World state.
        // WorldRestoreUndoSnapshot marks the project for the normal action-boundary resync/autosave.
    }

    private static string ProjectRenameLevelSource(string oldName,string newName,string currentTxtPath)
    {
        if(currentProject==null||string.IsNullOrWhiteSpace(oldName)||string.IsNullOrWhiteSpace(newName))return currentTxtPath??string.Empty;
        ProjectDropPreviewCacheForRoom(currentProject,oldName);
        try
        {
            ProjectEnsureCanonicalPaths(currentProject);
            if(!ProjectHasEmbeddedLevel(currentProject,oldName)&&File.Exists(currentTxtPath))ProjectCaptureEmbeddedRoom(currentProject,oldName,currentTxtPath,false);
            if(currentProject.EmbeddedLevelText.Remove(oldName,out string text))currentProject.EmbeddedLevelText[newName]=text;
            if(currentProject.LazyEmbeddedLevels.Remove(oldName,out var lazyText))currentProject.LazyEmbeddedLevels[newName]=lazyText;
            if(currentProject.PendingEmbeddedLevelFiles.Remove(oldName,out string pendingText))currentProject.PendingEmbeddedLevelFiles[newName]=pendingText;
            if(currentProject.EmbeddedLightPng.Remove(oldName,out string light))currentProject.EmbeddedLightPng[newName]=light;
            if(currentProject.LazyEmbeddedLights.Remove(oldName,out var lazyLight))currentProject.LazyEmbeddedLights[newName]=lazyLight;
            if(currentProject.PendingEmbeddedLightFiles.Remove(oldName,out string pendingLight))currentProject.PendingEmbeddedLightFiles[newName]=pendingLight;
            if(currentProject.EmbeddedSettingsText.Remove(oldName,out string settings))currentProject.EmbeddedSettingsText[newName]=settings;
            if(currentProject.LazyEmbeddedSettings.Remove(oldName,out var lazySettings))currentProject.LazyEmbeddedSettings[newName]=lazySettings;
            if(currentProject.PendingEmbeddedSettingsFiles.Remove(oldName,out string pendingSettings))currentProject.PendingEmbeddedSettingsFiles[newName]=pendingSettings;
            foreach(string key in ProjectPayloadKeys(currentProject.EmbeddedCampaignSettingsText,currentProject.LazyEmbeddedCampaignSettings,currentProject.PendingEmbeddedCampaignSettingsFiles).ToArray())
            {
                if(!ProjectTrySplitCampaignSettingsKey(key,out string campaignRoom,out string timeline)||!campaignRoom.Equals(oldName,StringComparison.OrdinalIgnoreCase))continue;
                string newKey=ProjectCampaignSettingsKey(newName,timeline);
                if(currentProject.EmbeddedCampaignSettingsText.Remove(key,out string campaignText))currentProject.EmbeddedCampaignSettingsText[newKey]=campaignText;
                if(currentProject.LazyEmbeddedCampaignSettings.Remove(key,out var lazyCampaign))currentProject.LazyEmbeddedCampaignSettings[newKey]=lazyCampaign;
                if(currentProject.PendingEmbeddedCampaignSettingsFiles.Remove(key,out string pendingCampaign))currentProject.PendingEmbeddedCampaignSettingsFiles[newKey]=pendingCampaign;
            }
            foreach(var kv in currentProject.LevelCampaignSettings.ToArray())
            {
                if(!ProjectTrySplitCampaignSettingsKey(kv.Key,out string campaignRoom,out string timeline)||!campaignRoom.Equals(oldName,StringComparison.OrdinalIgnoreCase))continue;
                currentProject.LevelCampaignSettings.Remove(kv.Key);
            }
            string oldPath=currentProject.LevelSources.TryGetValue(oldName,out string mapped)?mapped:string.Empty;currentProject.LevelSources.Remove(oldName);currentProject.LevelLightmaps.Remove(oldName);currentProject.LevelSettings.Remove(oldName);
            // LevelSources normally points at the materialized authoring cache, but older .RE files
            // may still point directly at world/<acr>-rooms. Never delete that runtime family before
            // the rename pass or the project would lose oldName.txt instead of producing newName.txt.
            bool oldPathIsRuntime=ProjectIsRuntimeDestination(currentProject,oldPath);
            if(!oldPathIsRuntime)
            {
                try
                {
                    if(File.Exists(oldPath))File.Delete(oldPath);string oldPng=Path.ChangeExtension(oldPath,".png");if(File.Exists(oldPng))File.Delete(oldPng);
                    string oldSettings=Path.Combine(Path.GetDirectoryName(oldPath)??ProjectWorkingFolder(currentProject),oldName+"_settings.txt");if(File.Exists(oldSettings))File.Delete(oldSettings);
                    string oldDir=Path.GetDirectoryName(oldPath)??ProjectWorkingFolder(currentProject);if(Directory.Exists(oldDir))foreach(string f in Directory.EnumerateFiles(oldDir,oldName+"_settings-*.txt",SearchOption.TopDirectoryOnly).ToList())File.Delete(f);
                }catch{}
            }
            ProjectRenameRuntimeAssetFamily(currentProject,currentProject.RoomFolder,oldName,newName);
            ProjectRenameRuntimeAssetFamily(currentProject,currentProject.GateFolder,oldName,newName);
            ProjectRenameRuntimeAssetFamily(currentProject,currentProject.ArenaFolder,oldName,newName);
            string src=ProjectMaterializeEmbeddedRoom(currentProject,newName);if(!string.IsNullOrWhiteSpace(currentProject.LastLevel)&&currentProject.LastLevel.EndsWith(oldName+".txt",StringComparison.OrdinalIgnoreCase))currentProject.LastLevel=src;
            ProjectWriteRe(currentProject);
            return string.IsNullOrWhiteSpace(src)?currentTxtPath??string.Empty:src;
        }
        catch(Exception ex){Log("PROJECT source rename metadata failed: "+ex.Message);return currentTxtPath??string.Empty;}
    }

    private static void ProjectCaptureWorldFiles(bool save=true)
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World)return;
        string previousCrashPhase=crashPhase;
        try
        {
            SetCrashPhase("ProjectCaptureWorldFiles:EnsureCanonicalPaths");
            ProjectEnsureCanonicalPaths(currentProject);
            string canonical=ProjectCanonicalWorldPath(currentProject);
            SetCrashPhase("ProjectCaptureWorldFiles:ResolveActiveWorld");
            string active=ProjectCurrentOrPrimaryAuthoringWorld(currentProject);
            if(!string.IsNullOrWhiteSpace(active)&&File.Exists(active))currentProject.LastWorld=ProjectWorldSourceForEditorPath(currentProject,active);else if(!string.IsNullOrWhiteSpace(canonical))currentProject.LastWorld=canonical;
            SetCrashPhase("ProjectCaptureWorldFiles:GateReconcile");
            ProjectReconcileGateIntegration(currentProject,"capture-world",false);
            SetCrashPhase("ProjectCaptureWorldFiles:SyncWorldPatch");
            ProjectSyncExistingRegionWorldPatch(currentProject,active);
            if(!string.IsNullOrWhiteSpace(active)&&File.Exists(active))
            {
                string activeAcr=WorldAcronymFromWorldFile(active);
                if(!ProjectIsOfficialGameRegionAcronym(activeAcr)&&ProjectPathInside(Path.Combine(ProjectWritableRoot(currentProject),".rex-authoring","world"),active))
                {
                    string low=ProjectNormalizeAcronym(activeAcr).ToLowerInvariant();
                    if(low.Length>0)
                    {
                        string runtimeDir=Path.Combine(ProjectWritableRoot(currentProject),"world",low);Directory.CreateDirectory(runtimeDir);
                        SetCrashPhase("ProjectCaptureWorldFiles:CopyRuntimeWorld");
                        File.Copy(active,Path.Combine(runtimeDir,"world_"+low+".txt"),true);
                    }
                }
            }
            SetCrashPhase("ProjectCaptureWorldFiles:SyncMapPatch");
            if(!string.IsNullOrWhiteSpace(worldMapPath)&&File.Exists(worldMapPath))ProjectSyncExistingRegionMapPatch(currentProject,worldMapPath);
            if(!string.IsNullOrWhiteSpace(worldMapPath)&&ProjectPathInside(ProjectWritableRoot(currentProject),worldMapPath))currentProject.MapTxt=worldMapPath;
            if(!string.IsNullOrWhiteSpace(worldMapImagePath)&&ProjectPathInside(ProjectWritableRoot(currentProject),worldMapImagePath))currentProject.MapPng=worldMapImagePath;
            if(!string.IsNullOrWhiteSpace(worldMapImageMetaPath)&&ProjectPathInside(ProjectWritableRoot(currentProject),worldMapImageMetaPath))currentProject.MapImageTxt=worldMapImageMetaPath;
            SetCrashPhase("ProjectCaptureWorldFiles:ProjectWriteRe");
            if(save&&!projectActivationInProgress)ProjectWriteRe(currentProject);
        }
        catch(Exception ex){Log("PROJECT capture world files failed: "+CrashContext()+" | "+ex);}
        finally{SetCrashPhase(previousCrashPhase);}
    }

    private static bool ProjectHasActiveProject()=>currentProject!=null;

    private static void ProjectExit()
    {
        if(currentProject==null)return;
        ProjectPersistCurrentBeforeSwitch(null);
        currentProject=null;projectDevToolsCampaign=string.Empty;projectDevToolsCampaignRoom=string.Empty;
        projectDevToolsAutosaveRoom=string.Empty;projectDevToolsAutosaveDocument=string.Empty;
        worldFilePath=string.Empty;worldMapPath=string.Empty;worldMapImagePath=string.Empty;worldMapImageMetaPath=string.Empty;
        worldRooms.Clear();worldSelectedRoom=-1;worldStatus="No world loaded.";devTools.Initialized=false;
        WorldEndRenderedPreviewLevelMode();core?.ImGuiGoHomeNoConfirm();SetMainEditorTab(MainEditorTab.LevelEditor);
        Log("PROJECT exited; project/world/room selection cleared");
    }

    private static void ProjectAddWorldToProjectDialog()
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World)return;
        string initial=string.Empty;
        try
        {
            string active=ProjectCurrentOrPrimaryAuthoringWorld(currentProject);
            initial=Path.GetDirectoryName(active)??currentProject.RainWorldRoot??string.Empty;
        }
        catch{}
        RexOpenFilePicker("Add Rain World world file to project",initial,new[]{".txt"},path=>
            RequestUnsavedAction("Add world to project",()=>ProjectAddWorldToProject(path)));
    }

    private static void ProjectAddWorldToProject(string selectedPath)
    {
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World)return;
        try
        {
            if(string.IsNullOrWhiteSpace(selectedPath)||!File.Exists(selectedPath))throw new FileNotFoundException("Selected world file does not exist.",selectedPath);
            string source=Path.GetFullPath(selectedPath);
            string stem=Path.GetFileNameWithoutExtension(source)??string.Empty;
            if(!stem.StartsWith("world_",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a Rain World world_<REGION>.txt file.");

            string acr=ProjectNormalizeAcronym(WorldAcronymFromWorldFile(source));
            if(string.IsNullOrWhiteSpace(acr))throw new InvalidDataException("Could not determine the region acronym from the selected world file.");
            if(currentProject.Kind==RexProjectKind.World)
            {
                currentProject.ProjectWorlds[acr]=source;currentProject.LastWorld=source;currentProject.LastEditorTab=nameof(MainEditorTab.WorldEditor);ProjectWriteRe(currentProject,false);
                string editorWorld=ProjectWorldEditorPathForSource(currentProject,source);WorldEndRenderedPreviewLevelMode();WorldLoad(editorWorld);SetMainEditorTab(MainEditorTab.WorldEditor);
                projectWizardStatus=$"Added external world {acr} to project.";worldStatus=projectWizardStatus;Log($"PROJECT added external world acr={acr} source={source}");return;
            }
            string author=ProjectAuthoringWorldPath(currentProject,acr);
            string baseline=ProjectBaseWorldSnapshotPath(currentProject,acr);
            Directory.CreateDirectory(Path.GetDirectoryName(author)??ProjectWritableRoot(currentProject));
            Directory.CreateDirectory(Path.GetDirectoryName(baseline)??ProjectWritableRoot(currentProject));

            if(!Path.GetFullPath(author).Equals(source,StringComparison.OrdinalIgnoreCase))File.Copy(source,author,true);
            if(!File.Exists(baseline))File.Copy(source,baseline,true);

            // Keep region-local authored map metadata beside the imported authoring world when the
            // selected source provides it. WorldLoad can then resolve the same map without reaching
            // back into the original mod/Rain World folder.
            string sourceDir=Path.GetDirectoryName(source)??string.Empty;
            string authorDir=Path.GetDirectoryName(author)??string.Empty;
            if(Directory.Exists(sourceDir))
            {
                string low=acr.ToLowerInvariant();
                foreach(string file in Directory.EnumerateFiles(sourceDir,"*",SearchOption.TopDirectoryOnly))
                {
                    string name=Path.GetFileName(file);
                    bool copy=name.StartsWith("map_"+low,StringComparison.OrdinalIgnoreCase)||
                              name.StartsWith("map_image_"+low,StringComparison.OrdinalIgnoreCase)||
                              name.Equals("properties.txt",StringComparison.OrdinalIgnoreCase)||
                              name.Equals("displayname.txt",StringComparison.OrdinalIgnoreCase);
                    if(!copy)continue;
                    string dest=Path.Combine(authorDir,name);
                    if(!Path.GetFullPath(file).Equals(Path.GetFullPath(dest),StringComparison.OrdinalIgnoreCase))File.Copy(file,dest,true);
                }
            }

            if(ProjectIsOfficialGameRegionAcronym(acr))
                ProjectSyncExistingRegionWorldPatch(currentProject,author);
            else
            {
                // Custom imported worlds are real project-owned runtime files, not external links.
                string runtimeDir=Path.Combine(ProjectWritableRoot(currentProject),"world",acr.ToLowerInvariant());
                Directory.CreateDirectory(runtimeDir);
                File.Copy(author,Path.Combine(runtimeDir,"world_"+acr.ToLowerInvariant()+".txt"),true);
            }

            currentProject.ProjectWorlds[acr]=author;
            ProjectReconcileGateIntegration(currentProject,"add-world:"+acr,false);
            currentProject.LastWorld=author;currentProject.LastEditorTab=nameof(MainEditorTab.WorldEditor);ProjectWriteRe(currentProject,false);
            WorldEndRenderedPreviewLevelMode();WorldLoad(author);SetMainEditorTab(MainEditorTab.WorldEditor);
            projectWizardStatus=$"Added world {acr} to project.";worldStatus=projectWizardStatus;
            Log($"PROJECT added world acr={acr} source={source} author={author}");
        }
        catch(Exception ex){projectWizardStatus="Add world failed: "+ex.Message;worldStatus=projectWizardStatus;Log("PROJECT add world failed: "+ex);}
    }

    private static bool ProjectIsImportableRoomTxt(string path,out string roomName)
    {
        roomName=string.Empty;
        try
        {
            if(string.IsNullOrWhiteSpace(path)||!File.Exists(path)||!Path.GetExtension(path).Equals(".txt",StringComparison.OrdinalIgnoreCase))return false;
            string stem=Path.GetFileNameWithoutExtension(path).Trim();
            if(stem.Length==0||stem.StartsWith("world_",StringComparison.OrdinalIgnoreCase)||stem.StartsWith("map_",StringComparison.OrdinalIgnoreCase)
               ||stem.Equals("properties",StringComparison.OrdinalIgnoreCase)||stem.Equals("displayname",StringComparison.OrdinalIgnoreCase)
               ||stem.Equals("regions",StringComparison.OrdinalIgnoreCase)||stem.Equals("locks",StringComparison.OrdinalIgnoreCase)
               ||stem.Contains("_settings",StringComparison.OrdinalIgnoreCase))return false;
            // Classification only needs the first non-whitespace character. The old code read the
            // entire multi-megabyte room here and ProjectCaptureEmbeddedRoom read it all again.
            using(var r=new StreamReader(path,Encoding.UTF8,true,4096))
            {
                char[] probe=new char[4096];bool found=false;
                while(!found)
                {
                    int n=r.Read(probe,0,probe.Length);if(n<=0)return false;
                    for(int i=0;i<n;i++)if(!char.IsWhiteSpace(probe[i])){if(probe[i]!='[')return false;found=true;break;}
                }
            }
            roomName=stem;return true;
        }
        catch{return false;}
    }

    private static void ProjectAddRoomTxtFolder(string folder)
    {
        if(currentProject==null||string.IsNullOrWhiteSpace(folder)||!Directory.Exists(folder))return;
        try
        {
            long importStarted=Environment.TickCount64;folder=Path.GetFullPath(folder);ProjectEnsureCanonicalPaths(currentProject);
            long scanStarted=Environment.TickCount64;
            string[] allFiles=Directory.EnumerateFiles(folder,"*",SearchOption.TopDirectoryOnly).ToArray();
            var filesByName=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var campaignByRoom=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
            var roomCandidates=new List<string>();
            foreach(string raw in allFiles)
            {
                string file=Path.GetFullPath(raw),name=Path.GetFileName(file);if(name.Length==0)continue;
                if(!filesByName.ContainsKey(name))filesByName[name]=file;
                if(!Path.GetExtension(name).Equals(".txt",StringComparison.OrdinalIgnoreCase))continue;
                string stem=Path.GetFileNameWithoutExtension(name),marker="_settings-";int at=stem.IndexOf(marker,StringComparison.OrdinalIgnoreCase);
                if(at>0&&at+marker.Length<stem.Length)
                {
                    string owner=stem[..at];
                    if(!campaignByRoom.TryGetValue(owner,out var list))campaignByRoom[owner]=list=new List<string>();
                    list.Add(file);continue;
                }
                if(stem.EndsWith("_settings",StringComparison.OrdinalIgnoreCase))continue;
                roomCandidates.Add(file);
            }
            roomCandidates.Sort(StringComparer.OrdinalIgnoreCase);long scanMs=Environment.TickCount64-scanStarted;

            int imported=0,matched=0,skipped=0;var importedNames=new List<string>();var matchedRooms=new List<WorldRoom>();
            var importPairs=new List<(string File,string Room)>();
            foreach(string file in roomCandidates)
            {
                if(!ProjectIsImportableRoomTxt(file,out string roomName)){skipped++;continue;}
                importPairs.Add((file,roomName));
            }
            // Clear old campaign-specific settings for all rooms in one pass. Doing a full dictionary
            // scan once per room made large region imports quadratic even before any room bytes were written.
            var importRoomSet=new HashSet<string>(importPairs.Select(x=>x.Room),StringComparer.OrdinalIgnoreCase);
            foreach(string key in ProjectPayloadKeys(currentProject.EmbeddedCampaignSettingsText,currentProject.LazyEmbeddedCampaignSettings,currentProject.PendingEmbeddedCampaignSettingsFiles).ToArray())
            {
                if(!ProjectTrySplitCampaignSettingsKey(key,out string owner,out _)||!importRoomSet.Contains(owner))continue;
                currentProject.EmbeddedCampaignSettingsText.Remove(key);currentProject.LazyEmbeddedCampaignSettings.Remove(key);currentProject.PendingEmbeddedCampaignSettingsFiles.Remove(key);currentProject.LevelCampaignSettings.Remove(key);
            }
            long stageStarted=Environment.TickCount64;
            foreach(var pair in importPairs)
            {
                string file=pair.File,roomName=pair.Room;ProjectStageEmbeddedRoomFilesIndexed(currentProject,roomName,file,filesByName,campaignByRoom,false);
                imported++;importedNames.Add(roomName);WorldInvalidateRuntimeRenderedRoom(roomName);
                if(worldRoomByName.TryGetValue(roomName,out WorldRoom room)&&room!=null)
                {
                    room.RoomTxtPath=file;matchedRooms.Add(room);matched++;
                }
            }
            long stageMs=Environment.TickCount64-stageStarted;
            if(imported>0)
            {
                ProjectReconcileGateIntegration(currentProject,"room-folder-import",false);
                long writeStarted=Environment.TickCount64;ProjectWriteReDeferredWorldAutosave(currentProject);long writeMs=Environment.TickCount64-writeStarted;
                // Geometry/runtime-node metadata is UI-side follow-up work, not part of embedding the
                // files into the project. Do it after the one manifest commit so a slow/bad room can
                // never hold the whole import transaction hostage.
                long metadataStarted=Environment.TickCount64;
                foreach(WorldRoom room in matchedRooms)WorldPrimeGeometryMetadata(room);
                long metadataMs=Environment.TickCount64-metadataStarted;
                worldStatus=$"Imported {imported} room TXT(s) into project; {matched} matched current world room(s).";
                projectWizardStatus=worldStatus;
                Log($"PROJECT Add Room TXT folder={folder} imported={imported} matched={matched} skipped={skipped} totalFiles={allFiles.Length} scanMs={scanMs} stageMs={stageMs} writeMs={writeMs} metadataMs={metadataMs} elapsedMs={Environment.TickCount64-importStarted} names={string.Join(",",importedNames)}");
            }
            else
            {
                worldStatus="No Level Editor room TXT files were found in that folder.";projectWizardStatus=worldStatus;
            }
        }
        catch(Exception ex)
        {
            worldStatus="Add Room TXT failed: "+ex.Message;projectWizardStatus=worldStatus;Log("PROJECT Add Room TXT failed: "+ex);
        }
    }

    private static void ProjectAddRoomTxtFolderDialog()
    {
        if(currentProject==null)return;
        string initial=Directory.Exists(worldManualRoomDataRoot)?worldManualRoomDataRoot:(Directory.Exists(currentProject.Root)?currentProject.Root:string.Empty);
        RexFolderPicker("Add Room TXT folder",initial,ProjectAddRoomTxtFolder);
    }

    private static void DrawProjectTopMenu()
    {
        if(RexImGui.BeginMenu("Project"))
        {
            DrawProjectMenuItems();
            if(currentProject!=null&&currentProject.Kind==RexProjectKind.World)
            {
                RexImGui.Separator();
                if(RexImGui.MenuItem("Add World to Project..."))ProjectAddWorldToProjectDialog();
                if(RexImGui.MenuItem("Add Room TXT..."))ProjectAddRoomTxtFolderDialog();
            }
            ImGui.EndMenu();
        }
        DrawProjectJsonEditorPopup();
    }

    private static void DrawProjectMenuItems()
    {
        if(currentProject!=null)
        {
            if(RexImGui.MenuItem("Exit Project"))RequestUnsavedAction("Exit project",ProjectExit);
            if(RexImGui.MenuItem("Save Project",prefs.KeySaveProject))ProjectSave();
            if(RexImGui.MenuItem("Edit Json"))ProjectOpenJsonEditor();
        }
        else
        {
            if(RexImGui.MenuItem("New Project...",prefs.KeyNewProject))ProjectOpenNewWizard();
            if(RexImGui.MenuItem("Load Project...",prefs.KeyLoadProject))ProjectLoadDialog();
            if(RexImGui.MenuItem("Save Project",prefs.KeySaveProject,false,false)){}
        }
        var recent=ProjectRecentPaths();if(recent.Count>0&&RexImGui.BeginMenu("Recent Projects"))
        {
            foreach(string p in recent){string label=Path.GetFileNameWithoutExtension(p)+"##recent_"+p;if(RexImGui.MenuItem(label))ProjectLoadPath(p);if(ImGui.IsItemHovered())RexImGui.SetTooltip(p);}ImGui.EndMenu();
        }
        if(currentProject!=null){RexImGui.Separator();ImGui.TextDisabled("Project: "+currentProject.Name);}
    }

    private static void ProjectOpenJsonEditor()
    {
        if(currentProject==null)return;
        projectJsonName=currentProject.Name??string.Empty;projectJsonModId=currentProject.ModId??string.Empty;projectJsonVersion=currentProject.Version??string.Empty;projectJsonAuthor=currentProject.Author??string.Empty;projectJsonTargetVersion=currentProject.TargetGameVersion??string.Empty;projectJsonDescription=currentProject.Description??string.Empty;projectJsonTags=currentProject.Tags??string.Empty;projectJsonRequirements=currentProject.Requirements??string.Empty;projectJsonRequirementNames=currentProject.RequirementNames??string.Empty;projectJsonStatus=string.Empty;projectJsonEditorOpenPending=true;
    }

    private static void DrawProjectJsonEditorPopup()
    {
        if(projectJsonEditorOpenPending){ImGui.OpenPopup("Edit Project Json");projectJsonEditorOpenPending=false;}
        bool open=true;if(!RexImGui.BeginPopupModal("Edit Project Json",ref open,ImGuiWindowFlags.AlwaysAutoResize))return;
        if(currentProject==null){ImGui.TextDisabled("No active project.");if(RexImGui.Button("Close"))ImGui.CloseCurrentPopup();ImGui.EndPopup();return;}
        ImGui.SetNextItemWidth(360);RexImGui.InputText("Project name",ref projectJsonName,256);
        ImGui.SetNextItemWidth(360);RexImGui.InputText("Mod ID",ref projectJsonModId,256);
        ImGui.SetNextItemWidth(200);RexImGui.InputText("Version",ref projectJsonVersion,64);
        ImGui.SetNextItemWidth(260);RexImGui.InputText("Author",ref projectJsonAuthor,256);
        ImGui.SetNextItemWidth(260);RexImGui.InputText("Target game version",ref projectJsonTargetVersion,64);
        ImGui.SetNextItemWidth(420);RexImGui.InputText("Description",ref projectJsonDescription,1024);
        ImGui.SetNextItemWidth(420);RexImGui.InputText("Tags",ref projectJsonTags,512);
        ImGui.SetNextItemWidth(420);RexImGui.InputText("Requirements",ref projectJsonRequirements,512);
        ImGui.SetNextItemWidth(420);RexImGui.InputText("Requirement names",ref projectJsonRequirementNames,512);
        if(!string.IsNullOrWhiteSpace(projectJsonStatus)){ImGui.Spacing();ImGui.TextWrapped(projectJsonStatus);}ImGui.Spacing();
        if(RexImGui.Button("Save",new System.Numerics.Vector2(110,32)))
        {
            try
            {
                currentProject.Name=projectJsonName.Trim();currentProject.ModId=projectJsonModId.Trim();currentProject.Version=projectJsonVersion.Trim();currentProject.Author=projectJsonAuthor.Trim();currentProject.TargetGameVersion=projectJsonTargetVersion.Trim();currentProject.Description=projectJsonDescription.Trim();currentProject.Tags=projectJsonTags.Trim();currentProject.Requirements=projectJsonRequirements.Trim();currentProject.RequirementNames=projectJsonRequirementNames.Trim();
                ProjectWriteRe(currentProject);projectJsonStatus="Project JSON fields saved.";projectWizardStatus=projectJsonStatus;
            }
            catch(Exception ex){projectJsonStatus="Edit Json failed: "+ex.Message;Log("PROJECT edit json failed: "+ex);}
        }
        ImGui.SameLine();if(RexImGui.Button("Close",new System.Numerics.Vector2(110,32)))ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private static void DrawProjectHomeRecent()
    {
        var recent=ProjectRecentPaths();if(recent.Count==0)return;
        ImGui.Spacing();ImGui.Spacing();ImGui.Text("Recent Projects");RexImGui.Separator();
        int shown=0;foreach(string p in recent)
        {
            if(shown++>=ProjectRecentLimit)break;string label=Path.GetFileNameWithoutExtension(p);
            if(RexImGui.Selectable(label+"##home_recent_"+shown)){ProjectLoadPath(p);return;}
            ImGui.SameLine();ImGui.TextDisabled(Path.GetDirectoryName(p)??string.Empty);
        }
    }

    private static void DrawProjectWizard()
    {
        if(!showProjectWizard)return;
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(760,610),ImGuiCond.FirstUseEver);
        if(!ImGui.Begin("New Rain Editor Xtreme Project",ref showProjectWizard,ImGuiWindowFlags.NoCollapse)){ImGui.End();return;}
        string[] steps={"Project Type","Template Features","Mod / JSON","Region / Arena","Destination"};
        ImGui.TextDisabled($"Step {projectWizardStep+1}/{steps.Length}");ImGui.SameLine();ImGui.TextUnformatted(steps[Math.Clamp(projectWizardStep,0,steps.Length-1)]);RexImGui.Separator();
        RexImGui.BeginChild("##project_wizard_body",new System.Numerics.Vector2(0,-55),false);
        if(projectWizardStep==0)
        {
            ImGui.TextWrapped("Choose the project template, the choosen template will create a template for the specif mod you want to work in");ImGui.Spacing();
            if(RexImGui.Button("WORLD",new System.Numerics.Vector2(260,100))){projectWizardKind=RexProjectKind.World;projectWizardTags="Regions";projectWizardRequirements="crs";projectWizardRequirementNames="Custom Regions Support";}ImGui.SameLine();if(RexImGui.Button("ARENA",new System.Numerics.Vector2(260,100))){projectWizardKind=RexProjectKind.Arena;projectWizardTags="Arena";projectWizardRequirements="";projectWizardRequirementNames="";projectWizardGates=false;}
            if(RexImGui.Button("Open World",new System.Numerics.Vector2(260,28)))ProjectOpenWorldAsProjectDialog();
            ImGui.Spacing();ImGui.Text("Selected: "+projectWizardKind);if(!string.IsNullOrWhiteSpace(projectWizardStatus)){ImGui.Spacing();ImGui.TextWrapped(projectWizardStatus);}
        }
        else if(projectWizardStep==1)
        {
            ImGui.TextWrapped("Enable the asset types this .RE project will contain.");ImGui.Spacing();
            RexImGui.Checkbox("Custom Decals",ref projectWizardDecals);RexImGui.Checkbox("Custom Illustrations",ref projectWizardIllustrations);RexImGui.Checkbox("Custom SFX",ref projectWizardSfx);RexImGui.Checkbox("Custom Music (procedural + songs)",ref projectWizardMusic);RexImGui.Checkbox("Custom Palettes",ref projectWizardPalettes);RexImGui.Checkbox("Custom Text",ref projectWizardText);
            if(projectWizardKind!=RexProjectKind.Arena)RexImGui.Checkbox("Custom Gates",ref projectWizardGates);
        }
        else if(projectWizardStep==2)
        {
            ImGui.TextWrapped("set up your mod information");ImGui.Spacing();
            RexImGui.InputText("Mod name",ref projectWizardName,160);RexImGui.InputText("Mod ID",ref projectWizardModId,160);RexImGui.InputText("Version",ref projectWizardVersion,64);RexImGui.InputText("Author",ref projectWizardAuthor,128);RexImGui.InputText("Target game version",ref projectWizardTarget,64);ImGui.TextUnformatted("Description");RexImGui.InputTextMultiline("##project_description",ref projectWizardDescription,1024,new System.Numerics.Vector2(-1,75));RexImGui.InputText("Tags (comma-separated)",ref projectWizardTags,256);RexImGui.InputText("Requirements / IDs",ref projectWizardRequirements,256);RexImGui.InputText("Requirement names",ref projectWizardRequirementNames,256);
        }
        else if(projectWizardStep==3)
        {
            if(projectWizardKind!=RexProjectKind.Arena)
            {
                ImGui.Text("Region");RexImGui.Separator();RexImGui.InputText("Region display name",ref projectWizardRegionName,160);RexImGui.InputText("Region acronym",ref projectWizardAcronym,8);projectWizardAcronym=ProjectNormalizeAcronym(projectWizardAcronym);
            }
            if(projectWizardKind!=RexProjectKind.World)
            {
                ImGui.Spacing();ImGui.Text("Arena");RexImGui.Separator();RexImGui.InputText("Arena name",ref projectWizardArenaName,128);ImGui.TextDisabled("Arena project data is stored inside the .RE.");
            }
        }
        else if(projectWizardStep==4)
        {
            if(string.IsNullOrWhiteSpace(projectWizardModsRoot))projectWizardModsRoot=ProjectDefaultModsRoot();
            ImGui.Spacing();RexImGui.InputText("Mods / destination folder",ref projectWizardModsRoot,1024);ImGui.SameLine();if(RexImGui.Button("Browse...")){string initial=Directory.Exists(projectWizardModsRoot)?projectWizardModsRoot:string.Empty;RexFolderPicker("Choose mod destination folder",initial,path=>projectWizardModsRoot=path);}
            if(!string.IsNullOrWhiteSpace(projectWizardStatus)){ImGui.Spacing();ImGui.TextWrapped(projectWizardStatus);}
        }
        ImGui.EndChild();RexImGui.Separator();
        if(projectWizardStep>0&&RexImGui.Button("Back",new System.Numerics.Vector2(100,32)))projectWizardStep--;
        if(projectWizardStep>0)ImGui.SameLine();
        if(projectWizardStep<steps.Length-1)
        {
            if(RexImGui.Button("Next",new System.Numerics.Vector2(100,32)))projectWizardStep++;
        }
        else if(RexImGui.Button("Create Project",new System.Numerics.Vector2(150,32)))
        {
            RequestUnsavedAction("Create project",()=>
            {
                try{WorldEndRenderedPreviewLevelMode();var p=ProjectCreateTemplate();ProjectActivate(p,false);showProjectWizard=false;showNewLevel=true;projectWizardStatus="Created "+p.ProjectFile;}
                catch(Exception ex){projectWizardStatus="Create Project failed: "+ex.Message;Log("PROJECT create failed: "+ex);}
            });
        }
        ImGui.SameLine();if(RexImGui.Button("Cancel",new System.Numerics.Vector2(100,32)))showProjectWizard=false;
        ImGui.End();
    }

    private static void DrawProjectRenderNamePopup()
    {
        if(projectRenderNamePopupPending){ImGui.OpenPopup("Render project room");projectRenderNamePopupPending=false;}
        bool open=true;if(!RexImGui.BeginPopupModal("Render project room",ref open,ImGuiWindowFlags.AlwaysAutoResize))return;
        ImGui.TextUnformatted("Room name");ImGui.SetNextItemWidth(330f);RexImGui.InputText("##project_render_room_name",ref projectRenderRoomName,128);
        string clean=Regex.Replace((projectRenderRoomName??string.Empty).Trim(),@"[^A-Za-z0-9_\-]","_").Trim('_','-');
        if(!string.Equals(clean,projectRenderRoomName,StringComparison.Ordinal))ImGui.TextDisabled("Will be saved as: "+(clean.Length>0?clean:"<invalid>"));
        if(!string.IsNullOrWhiteSpace(projectRenderRoomStatus)){ImGui.Spacing();ImGui.TextWrapped(projectRenderRoomStatus);}
        RexImGui.Separator();bool canRender=clean.Length>0&&core?.Document!=null&&!core.ImGuiOfficialRenderRunning;
        if(!canRender)ImGui.BeginDisabled();
        if(RexImGui.Button("Render",new System.Numerics.Vector2(120,32)))
        {
            try{projectRenderRoomName=clean;core.ImGuiStartOfficialRenderProject(clean);showOfficialRenderWindow=true;ImGui.CloseCurrentPopup();}
            catch(Exception ex){projectRenderRoomStatus=ex.Message;Log("PROJECT render-name start failed: "+ex);}
        }
        if(!canRender)ImGui.EndDisabled();ImGui.SameLine();if(RexImGui.Button("Cancel",new System.Numerics.Vector2(100,32)))ImGui.CloseCurrentPopup();ImGui.EndPopup();
    }

    private static void DrawProjectWindows(){DrawProjectWizard();DrawProjectRenderNamePopup();}

    internal static string ProjectCurrentRoot()=>currentProject?.Root??string.Empty;
    internal static string ProjectCurrentGateFolder()
    {
        if(currentProject==null)return string.Empty;
        if(!string.IsNullOrWhiteSpace(currentProject.GateFolder))return currentProject.GateFolder;
        string p=Path.Combine(ProjectWritableRoot(currentProject),"world","gates");currentProject.GateFolder=p;return p;
    }

    internal static string ProjectFindModRootFromWorldPath(string path)
    {
        if(currentProject!=null&&!string.IsNullOrWhiteSpace(currentProject.Root))return currentProject.Root;
        try
        {
            DirectoryInfo d=new DirectoryInfo(Path.GetDirectoryName(path)??string.Empty);
            while(d!=null)
            {
                if(File.Exists(Path.Combine(d.FullName,"modinfo.json")))return d.FullName;
                if(d.Name.Equals("world",StringComparison.OrdinalIgnoreCase)&&d.Parent!=null)return d.Parent.FullName;
                d=d.Parent;
            }
        }
        catch{}
        return string.Empty;
    }
}

