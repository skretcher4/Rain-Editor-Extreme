using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using RWCustom;

namespace RainRpg.VoxelWorld
{
    public partial class VoxelWorld
    {
        internal static readonly Dictionary<Room, VoxelMap> voxelData = new Dictionary<Room, VoxelMap>();
        internal static readonly List<string> threadedLogs = new List<string>();
        internal static readonly List<Exception> threadedExceptions = new List<Exception>();

        private static bool enabled;
        private static readonly bool hooksActive = true;

        public static void Enable()
        {
            if (enabled) return;
            enabled = true;

            Plugin.Log.LogInfo("VoxelWorld: Enable step 1 (loader init)");
            try
            {
                NativeLibraryLoader.Initialize();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("VoxelWorld: loader init threw: " + e);
            }

            Plugin.Log.LogInfo("VoxelWorld: Enable step 2 (native init)");
            try
            {
                StartRenderThread();
                Plugin.Log.LogInfo("VoxelWorld: native init OK");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("VoxelWorld native init failed: " + e);
            }

            if (!hooksActive) return;

            Plugin.Log.LogInfo("VoxelWorld: Enable step 3 (hooks)");
            On.RainWorldGame.ShutDownProcess += RainWorldGame_ShutDownProcess;
            On.AbstractRoom.Abstractize += AbstractRoom_Abstractize;
            On.Room.NowViewed += Room_NowViewed;
            On.Room.Update += Room_Update;
            On.Room.Loaded += Room_Loaded;
            On.RainWorld.Start += RainWorld_Start;
            On.RainWorld.ProcessManagerInitializsation += RainWorld_ProcessManagerInitializsation;
            On.RainWorld.OnModsInit += RainWorld_OnModsInit;

            Plugin.Log.LogInfo("VoxelWorld: Enable step 4 (subsystems)");
            Rendering.Enable();
            CameraScroll.Enable();
            Diag.Enable();
            Plugin.Log.LogInfo("VoxelWorld: hooks enabled");
            Plugin.Log.LogInfo("VoxelWorld: v181 VWROOM4-AUTHORING_CORE30 active; base=v180, externalOnly=true, synchronousExternalLoad=true, partialStateBlocked=true, inGameBakeDisabled=true, vwroomVersion=4, exactDrizzleDepthSheets=30, atlasGrid=6x7, legacyV2V3Compat=true, movementMathUnchanged=true");
        }

        public static void Disable()
        {
            if (!enabled) return;
            enabled = false;

            ShutdownRenderThread();

            On.RainWorldGame.ShutDownProcess -= RainWorldGame_ShutDownProcess;
            On.AbstractRoom.Abstractize -= AbstractRoom_Abstractize;
            On.Room.NowViewed -= Room_NowViewed;
            On.Room.Update -= Room_Update;
            On.Room.Loaded -= Room_Loaded;
            On.RainWorld.Start -= RainWorld_Start;
            On.RainWorld.ProcessManagerInitializsation -= RainWorld_ProcessManagerInitializsation;
            On.RainWorld.OnModsInit -= RainWorld_OnModsInit;
        }

        public static void Update()
        {
            if (!enabled || !hooksActive) return;
            try
            {
                IssueInitEventOnFirstUpdate();
                ShaderFixes.Apply();
                FlushLogs();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("VoxelWorld: Update threw: " + e);
            }
        }

        private static void FlushLogs()
        {
            lock (threadedLogs)
            {
                for (int i = 0; i < threadedLogs.Count; i++)
                {
                    Debug.Log("Threaded: " + threadedLogs[i]);
                }
                threadedLogs.Clear();
            }
            lock (threadedExceptions)
            {
                for (int i = 0; i < threadedExceptions.Count; i++)
                {
                    Debug.LogException(threadedExceptions[i]);
                }
                threadedExceptions.Clear();
            }

            unsafe
            {
                char* renderLog;
                while ((renderLog = (char*)LogFetch()) != null)
                {
                    string logStr = new string(renderLog);
                    Debug.Log("Native: " + logStr);
                }
            }
        }

        public static string GetRoomFilePath(string name, string suffix)
        {
            string rootFolder = Custom.RootFolderDirectory();
            string region = name.Split(new string[] { "_" }, StringSplitOptions.None)[0];
            // Custom.RootFolderDirectory() is not guaranteed to end in a separator.
            // Path.Combine avoids the old "StreamingAssetsVoxels" cache path bug.
            return Path.Combine(rootFolder, "Voxels", region, name + suffix);
        }

        public static void LogThreaded(string msg)
        {
            lock (threadedLogs)
                threadedLogs.Add(msg);
        }

        public static void LogThreaded(Exception exception)
        {
            lock (threadedExceptions)
                threadedExceptions.Add(exception);
        }

        internal static VoxelMap GetVoxelMap(Room room)
        {
            VoxelMap map;
            if (room != null && voxelData.TryGetValue(room, out map))
                return map;
            return null;
        }

        private static void RainWorldGame_ShutDownProcess(On.RainWorldGame.orig_ShutDownProcess orig, RainWorldGame self)
        {
            orig(self);
            foreach (KeyValuePair<Room, VoxelMap> pair in voxelData)
            {
                pair.Value.Unload();
            }
            voxelData.Clear();
        }

        private static void AbstractRoom_Abstractize(On.AbstractRoom.orig_Abstractize orig, AbstractRoom self)
        {
            VoxelMap voxelMap;
            if (voxelData.TryGetValue(self.realizedRoom, out voxelMap))
            {
                voxelMap.Unload();
                voxelData.Remove(self.realizedRoom);
            }
            orig(self);
        }

        private static void Room_NowViewed(On.Room.orig_NowViewed orig, Room self)
        {
            VoxelMap map;
            if (voxelData.TryGetValue(self, out map) && map != null && map.HasVoxelMap)
            {
                bool hasView = false;
                for (int i = 0; i < self.drawableObjects.Count; i++)
                {
                    if (self.drawableObjects[i] is VoxelMapView) { hasView = true; break; }
                }
                if (!hasView)
                    self.AddObject(new VoxelMapView(map));
            }

            orig(self);
        }

        private static void Room_Update(On.Room.orig_Update orig, Room self)
        {
            orig(self);
            VoxelMap voxelMap;
            if (voxelData.TryGetValue(self, out voxelMap))
                voxelMap.Update();
        }

        private static void Room_Loaded(On.Room.orig_Loaded orig, Room self)
        {
            orig(self);
            if (self.game == null || self.abstractRoom == null)
                return;

            // v176 external-only gate: do not even create VoxelWorld state for an ordinary
            // room. This guarantees that a room without a pre-exported VWROOM remains the
            // original Rain World 2D renderer and never receives an empty VoxelMapView.
            string roomName = self.abstractRoom.name;
            string externalPath = GetRoomFilePath(roomName, "_VoxelWorld.vwroom.gz");
            string sourcePath = GetRoomFilePath(roomName, "_Voxels.vx1.gz");
            if (!File.Exists(externalPath) && !File.Exists(sourcePath))
                return;

            try
            {
                Plugin.Log.LogInfo(
                    "VoxelWorld: v181 Room_Loaded external gate room=" + roomName +
                    ", vwroom=" + File.Exists(externalPath) +
                    ", source=" + File.Exists(sourcePath));

                VoxelMap voxelMap = new VoxelMap(self);
                // External VWROOM loading is synchronous in v181. Only publish a valid
                // external map to Rendering after the entire file has been parsed.
                if (File.Exists(externalPath) && !voxelMap.HasVoxelMap)
                {
                    Plugin.Log.LogError(
                        "VoxelWorld: v181 external map did not become ready; leaving room 2D: " + roomName);
                    voxelMap.Unload();
                    return;
                }
                voxelData[self] = voxelMap;
                Plugin.Log.LogInfo("VoxelWorld: v181 Room_Loaded map published -> " + roomName);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(
                    "VoxelWorld: v181 Room_Loaded failed; leaving room vanilla 2D: " + roomName + " | " + e);
            }
        }

        private static bool optionsRegistered;

        private static void RainWorld_OnModsInit(On.RainWorld.orig_OnModsInit orig, RainWorld self)
        {
            orig(self);
            if (optionsRegistered) return;
            optionsRegistered = true;

            try
            {
                RainRpgOptions options = new RainRpgOptions();
                MachineConnector.SetRegisteredOI("trofez_rainrpg", options);
                Preferences.SyncFromOptions(options);
                Plugin.Log.LogInfo("VoxelWorld: options registered");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("VoxelWorld options registration failed: " + e);
            }
        }

        private static void RainWorld_Start(On.RainWorld.orig_Start orig, RainWorld self)
        {
            orig(self);

            Plugin.Log.LogInfo("VoxelWorld: RW.Start hook: fetching atlas");
            try
            {
                CustomAtlases.FetchAtlas("VoxelWorldSprites");
                Plugin.Log.LogInfo("VoxelWorld: RW.Start hook: atlas OK");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("VoxelWorld: RW.Start hook: atlas FAILED: " + e + " | inner: " + e.InnerException);
            }
        }

        private static void RainWorld_ProcessManagerInitializsation(On.RainWorld.orig_ProcessManagerInitializsation orig, RainWorld self)
        {
            orig(self);

            try
            {
                Plugin.Log.LogInfo("VoxelWorld: PMI hook: loading validated voxel shaders");
                VoxelShaderLoader.Register(self);
                Plugin.Log.LogInfo("VoxelWorld: shaders registered OK");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("VoxelWorld: PMI hook FAILED: " + e + " | inner: " + e.InnerException);
            }
        }
    }
}
