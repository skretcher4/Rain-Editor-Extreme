using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using UnityEngine.Rendering;
using RWCustom;

namespace RainRpg.VoxelWorld
{
    internal static class Rendering
    {
        private static VoxelCamera rtCam;
        private static RenderTexture rt;
        private static bool renderingVoxels;
        private static bool fullShadow;
        private static RoomPos renderingCamPos;
        private static Vector2 renderingLogicalSize = new Vector2(1366f, 768f);
        private const int levelTexWidth = 1400;
        private const int levelTexHeight = 800;

        private static Func<IntVector2?> getSharpenerRes;
        private static FieldInfo paletteTextureField;
        private static readonly Dictionary<RoomCamera, FShader> originalLevelShaders = new Dictionary<RoomCamera, FShader>();
        private static bool loggedRendererMode;
        private static bool loggedWaitingForGeometry;
        private static bool loggedWaitingForAtlas;
        private static bool loggedCameraConfig;
        private static Texture fallbackLevelTexture;
        private static Texture renderingSourceLevelTexture;
        private static bool loggedMetadataCopyFailure;
        private static VoxelMap fallbackVoxelMap;
        private static Room fallbackRoom;
        private static bool loggedFallbackBackground;

        internal static void NotifyRoomChange(RoomCamera cam, Room newRoom)
        {
            // Do not let the static fallback RenderTexture/source survive a room change.
            // The next RoomCamera.DrawUpdate will only enable voxel fallback again after
            // the NEW room's authored LevelTexture has actually been captured.
            fallbackRoom = newRoom;
            fallbackLevelTexture = null;
            renderingSourceLevelTexture = null;
            loggedMetadataCopyFailure = false;
            fallbackVoxelMap = null;
            renderingVoxels = false;
            loggedFallbackBackground = false;
            loggedWaitingForGeometry = false;
            loggedWaitingForAtlas = false;
            loggedRendererMode = false;

            // Immediately put the vanilla Rain World LevelTexture back on screen.
            // Otherwise the previous room's shared VoxelLevelTexture RenderTexture can
            // remain visible for several frames while the new room image is loading.
            if (cam != null && cam.levelGraphic != null)
            {
                FSprite level = (FSprite)cam.levelGraphic;
                if (level.element != null && level.element.name == "VoxelLevelTexture")
                    level.SetElementByName("LevelTexture");
            }

            Plugin.Log.LogInfo("VoxelWorld: v37 room render state reset -> " +
                (newRoom == null || newRoom.abstractRoom == null ? "<null>" : newRoom.abstractRoom.name));
        }

        private static Texture2D GetPaletteTexture(RoomCamera cam)
        {
            if (paletteTextureField == null)
                paletteTextureField = typeof(RoomCamera).GetField("paletteTexture", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (paletteTextureField == null) return null;
            return (Texture2D)paletteTextureField.GetValue(cam);
        }

        internal static bool TryProjectVoxelWorldToLevelUv(Vector3 worldPoint, out Vector2 uv)
        {
            uv = Vector2.zero;
            return rtCam != null && rtCam.TryProjectWorldToLevelUv(worldPoint, out uv);
        }

        public static void Enable()
        {
            On.Futile.Init += Futile_Init;
            On.RoomCamera.DrawUpdate += RoomCamera_DrawUpdate;
            On.ShortcutGraphics.GenerateSprites += ShortcutGraphics_GenerateSprites;
            On.RoomCamera.DepthAtCoordinate += RoomCamera_DepthAtCoordinate;
            On.RoomCamera.PixelColorAtCoordinate += RoomCamera_PixelColorAtCoordinate;

            On.RainWorld.Start += (orig, self) =>
            {
                orig(self);
                try
                {
                    FindSharpener();
                }
                catch { }
            };
        }

        private static void FindSharpener()
        {
            Type modType = Type.GetType("Sharpener.SharpenerMod, Sharpener");
            if (modType == null) return;

            UnityEngine.Object inst = UnityEngine.Object.FindObjectOfType(modType);
            if (inst == null) return;

            FieldInfo _realRes = modType.GetField("_realRes", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            MethodInfo Mode = modType.GetProperty("Mode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .GetGetMethod(true);

            DynamicMethod get_realRes_DM = new DynamicMethod("voxelworld_get_realRes", typeof(IntVector2?), new Type[] { modType }, modType);
            ILGenerator ilg = get_realRes_DM.GetILGenerator();

            Label label = ilg.DefineLabel();
            ilg.Emit(OpCodes.Ldarg_0);
            ilg.Emit(OpCodes.Call, Mode);
            ilg.Emit(OpCodes.Ldc_I4_2);
            ilg.Emit(OpCodes.Beq_S, label);
            LocalBuilder loc = ilg.DeclareLocal(typeof(IntVector2?));
            ilg.Emit(OpCodes.Ldloca_S, loc);
            ilg.Emit(OpCodes.Initobj, typeof(IntVector2?));
            ilg.Emit(OpCodes.Ldloc_S, loc);
            ilg.Emit(OpCodes.Ret);
            ilg.MarkLabel(label);
            ilg.Emit(OpCodes.Ldarg_0);
            ilg.Emit(OpCodes.Ldfld, _realRes);
            ilg.Emit(OpCodes.Newobj, typeof(IntVector2?).GetConstructor(new Type[] { typeof(IntVector2) }));
            ilg.Emit(OpCodes.Ret);

            getSharpenerRes = (Func<IntVector2?>)get_realRes_DM.CreateDelegate(typeof(Func<IntVector2?>), inst);
        }

        private static Color RoomCamera_PixelColorAtCoordinate(On.RoomCamera.orig_PixelColorAtCoordinate orig, RoomCamera self, Vector2 coord)
        {
            VoxelMap map = VoxelWorld.GetVoxelMap(self.room);
            if (map != null && map.HasVoxelMap)
            {
                int x = (int)coord.x;
                int y = (int)coord.y;
                int z = map.GetDepth(x, y);

                byte voxel = map.GetVoxel(x, y, z);
                int paletteIndex = VoxelMap.GetPaletteColor(voxel);

                Texture2D palTex = GetPaletteTexture(self);
                if (z >= 30 || paletteIndex == 0)
                    return palTex.GetPixel(0, 7);

                float shadow = 1f;

                paletteIndex--;
                Color color = Color.Lerp(palTex.GetPixel(z, paletteIndex + 3), palTex.GetPixel(z, paletteIndex), shadow);
                return Color.Lerp(color, palTex.GetPixel(1, 7), z * (1f - palTex.GetPixel(9, 7).r) / 30f);
            }
            else
                return orig(self, coord);
        }

        private static float RoomCamera_DepthAtCoordinate(On.RoomCamera.orig_DepthAtCoordinate orig, RoomCamera self, Vector2 coord)
        {
            VoxelMap map = VoxelWorld.GetVoxelMap(self.room);
            if (map != null && map.HasVoxelMap)
            {
                return map.GetDepth((int)coord.x, (int)coord.y);
            }
            else
                return orig(self, coord);
        }

        private static readonly Dictionary<int, string> shortcutDotSprites = new Dictionary<int, string>()
        {
            { 0xF, "ShortcutDotURDL" },
            { 0x7, "ShortcutDotURD" },
            { 0x3, "ShortcutDotUR" },
            { 0x5, "ShortcutDotUD" },
            { 0x1, "ShortcutDotUD" }
        };

        private static void ShortcutGraphics_GenerateSprites(On.ShortcutGraphics.orig_GenerateSprites orig, ShortcutGraphics self)
        {
            orig(self);
        }

        private static void RoomCamera_DrawUpdate(On.RoomCamera.orig_DrawUpdate orig, RoomCamera self, float timeStacker, float timeSpeed)
        {
            if (Preferences.uncapFramerates)
            {
                Application.targetFrameRate = -1;
                QualitySettings.vSyncCount = 0;
            }

            orig(self, timeStacker, timeSpeed);
            VoxelMap vm = VoxelWorld.GetVoxelMap(self.room);
            FSprite lg = (FSprite)self.levelGraphic;
            // v45: keep the current authored LevelTexture itself. Its last scanline
            // contains LevelColor metadata and must survive the native raymarch.
            renderingSourceLevelTexture = self.levelTexture;

            if (fallbackRoom != self.room)
            {
                fallbackRoom = self.room;
                fallbackLevelTexture = null;
                fallbackVoxelMap = null;
                renderingVoxels = false;
                loggedFallbackBackground = false;
                loggedWaitingForGeometry = false;
                loggedWaitingForAtlas = false;
                loggedRendererMode = false;

                // Force the real Rain World image back on during the transition.
                if (lg.element != null && lg.element.name == "VoxelLevelTexture")
                    lg.SetElementByName("LevelTexture");
            }

            FShader originalShader;
            if (!originalLevelShaders.TryGetValue(self, out originalShader) || originalShader == null)
            {
                originalShader = lg.shader;
                originalLevelShaders[self] = originalShader;
            }

            bool voxelDataReady = vm != null && vm.HasVoxelMap;

            // v110 ORIGINAL-PORT: the source renderer consumed the voxel volume itself;
            // it did not wait for a 2D LevelTexture front. Prepare the packed 30-layer
            // volume on the main thread and treat it as renderable geometry directly.
            Texture2D nativeVolume = null;
            if (voxelDataReady && NativeLibraryLoader.SupportsNativeParallax)
            {
                try { nativeVolume = vm.EnsureNativeVolumeTexture(); }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("VoxelWorld: v110 native volume prepare failed: " + e.Message);
                }
            }
            bool voxelGeometryReady = voxelDataReady &&
                (nativeVolume != null || VoxelMapView.HasRenderableGeometry(self.room));
            bool fallbackAtlasReady = true;
            if (VoxelShaderLoader.UsingFallbackRenderer
                && vm != null
                && vm.UsesLevelTextureBake
                && self.room != null
                && self.room.cameraPositions != null
                && self.room.cameraPositions.Length > 0)
            {
                // v32 also waits for 1/1 in single-camera rooms. Previously those rooms
                // switched to the voxel RT immediately, before their new LevelTexture was
                // captured, so they displayed the last frame/atlas from the previous room.
                // v72: never render a partially populated large-room atlas. Previously
                // native mode started at 1/N and the missing authored screens appeared as
                // black/garbled regions until RoomCamera performed a legacy screen switch.
                // LevelTextureVoxelBaker now preloads every camera PNG directly, so require N/N.
                fallbackAtlasReady =
                    vm.CapturedCameraPositionCount >= self.room.cameraPositions.Length;
            }
            bool voxelMapReady = voxelDataReady && voxelGeometryReady && fallbackAtlasReady;

            // Keep the untouched encoded Rain World level texture available to the
            // fallback camera. The mesh fallback only draws solid voxel surfaces;
            // without copying this texture first, every non-solid/background pixel
            // becomes the camera clear colour and the room turns into large grey holes.
            if (voxelMapReady)
            {
                // Native v110 always receives the VoxelMap itself. The flat LevelTexture
                // is retained only as an emergency mesh-fallback source if native D3D11
                // is unavailable; it is NEVER part of the normal native output.
                fallbackVoxelMap = vm;
                fallbackLevelTexture = VoxelShaderLoader.UsingFallbackRenderer ? self.levelTexture : null;
            }
            else
            {
                fallbackLevelTexture = null;
                fallbackVoxelMap = null;
            }

            if (voxelDataReady && !voxelGeometryReady && !loggedWaitingForGeometry)
            {
                loggedWaitingForGeometry = true;
                Plugin.Log.LogInfo("VoxelWorld: voxel data loaded; keeping LevelTexture until a non-empty voxel mesh exists.");
            }
            if (voxelDataReady && voxelGeometryReady && !fallbackAtlasReady && !loggedWaitingForAtlas)
            {
                loggedWaitingForAtlas = true;
                Plugin.Log.LogInfo(
                    "VoxelWorld: v72 waiting for COMPLETE preloaded stitched atlas before enabling native renderer; captured=" +
                    vm.CapturedCameraPositionCount + "/" + self.room.cameraPositions.Length);
            }

            if (lg.element.name == "LevelTexture")
            {
                if (voxelMapReady)
                    lg.SetElementByName("VoxelLevelTexture");
            }
            else if (lg.element.name == "VoxelLevelTexture")
            {
                if (!voxelMapReady)
                    lg.SetElementByName("LevelTexture");
            }

            bool nowRenderingVoxels = lg.element.name == "VoxelLevelTexture";
            // v42: the native RenderTexture contains Rain World's ENCODED LevelTexture
            // bytes, not final display RGB. It MUST be displayed through LevelColor.
            // Keeping whatever shader happened to be on levelGraphic was unsafe: in the
            // Unity-2020 fallback path that can be Basic, which displays the encoded data
            // directly and makes most voxel terrain look grey. Force the game's own
            // working LevelColor FShader whenever the voxel RT is active.
            FShader levelColorShader = null;
            if (self.game != null && self.game.rainWorld != null && self.game.rainWorld.Shaders != null)
                self.game.rainWorld.Shaders.TryGetValue("LevelColor", out levelColorShader);

            if (nowRenderingVoxels && levelColorShader != null)
                lg.shader = levelColorShader;
            else if (originalShader != null)
                lg.shader = originalShader;

            if (Preferences.viewRawImage)
                lg.shader = self.game.rainWorld.Shaders["Basic"];

            if (nowRenderingVoxels && !loggedRendererMode)
            {
                loggedRendererMode = true;
                string rendererMode;
                if (NativeLibraryLoader.GetNativeParallaxStatus() == 1)
                    rendererMode = "native-d3d11-raymarch";
                else
                    rendererMode = VoxelShaderLoader.UsingFallbackRenderer ? "mesh-fallback" : "raymarch";
                Plugin.Log.LogInfo("VoxelWorld: room render active; mode=" +
                    rendererMode + ", room=" + (self.room == null ? "<null>" : self.room.abstractRoom.name));
                Plugin.Log.LogInfo("VoxelWorld: v72 levelGraphic shader=" +
                    (lg.shader == null ? "<null>" : lg.shader.name) +
                    ", forcedLevelColor=" + (levelColorShader != null));
            }
            if (!nowRenderingVoxels && renderingVoxels)
            {
                Shader.SetGlobalTexture("_LevelTex", self.levelTexture);
            }
            renderingVoxels = nowRenderingVoxels;
            renderingCamPos = new RoomPos(self.room, CameraScroll.GetDrawCameraPosition(self, timeStacker));
            renderingLogicalSize = self.sSize;
            fullShadow = VoxelShaderLoader.CustomDepthShaderReady && vm != null && vm.LightCookieData == null;

            if (nowRenderingVoxels)
            {
                rtCam.lightAngle.x = Mathf.Atan2(self.room.lightAngle.x, Preferences.chunkSize / 15f) * Mathf.Rad2Deg;
                rtCam.lightAngle.y = Mathf.Atan2(self.room.lightAngle.y, Preferences.chunkSize / 15f) * Mathf.Rad2Deg;

                // v110: deliberately do NOT touch _camPos, _spriteRect, levelGraphic.x/y,
                // self.pos or self.lastPos here. Source VoxelWorld made CameraScroll the
                // sole owner of those values. CameraScroll v84 already contains the 1.11.8
                // loc1/Y=19 compatibility work, so a second renderer-side camera transform
                // only recreates the frozen/misaligned prop problem.
            }
        }

        private static void Futile_Init(On.Futile.orig_Init orig, Futile self, FutileParams futileParams)
        {
            orig(self, futileParams);

            rt = new RenderTexture(levelTexWidth, levelTexHeight, 16, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            rt.anisoLevel = 0;
            rt.wrapMode = TextureWrapMode.Clamp;
            rt.filterMode = FilterMode.Point;
            rt.useMipMap = false;
            rt.autoGenerateMips = false;
            rt.Create();
            Futile.atlasManager.LoadAtlasFromTexture("VoxelLevelTexture", rt, false);

            GameObject go = new GameObject("Voxel Camera", typeof(Camera), typeof(VoxelCamera));
            go.transform.parent = self.camera.transform;
            rtCam = go.GetComponent<VoxelCamera>();
        }

        private class VoxelCamera : MonoBehaviour
        {
            public Vector3 lightAngle = new Vector3(0f, 0f, 180f);
            private Camera cam;
            private Camera lightCam;
            private Camera srcCam;
            private Shader voxelDepth;
            private RenderTexture shadowMap;
            private RoomPos shadowPos;
            private Matrix4x4 lastShadowProj;
            private bool nativeParallaxReady;
            private bool nativeParallaxLogged;
            private bool nativeParallaxFailureLogged;
            private bool nativeFrameQueued;
            private int nativeFrameSlot;

            private Camera Cam { get { if (cam == null) cam = GetComponent<Camera>(); return cam; } }
            private Camera SrcCam { get { if (srcCam == null) srcCam = transform.parent.GetComponent<Camera>(); return srcCam; } }

            public void Start()
            {
                gameObject.AddComponent<RenderTimer>().Task = Diag.FrameTimer.Task.Voxels;

                if (NativeLibraryLoader.SupportsNativeParallax)
                {
                    int nativeStatus = NativeLibraryLoader.PrepareNativeParallax();
                    nativeParallaxReady = nativeStatus == 1;
                    Plugin.Log.LogInfo(
                        "VoxelWorld: v32 native D3D11 prepare status=" + nativeStatus +
                        ", message=" + NativeLibraryLoader.GetNativeParallaxMessage());
                }
                else
                {
                    nativeParallaxReady = false;
                    Plugin.Log.LogWarning(
                        "VoxelWorld: v32 native D3D11 proxy exports not found; keeping mesh fallback.");
                }

                GameObject go = new GameObject("Sunlight Shadowmapper");
                lightCam = go.AddComponent<Camera>();
                lightCam.enabled = false;
                lightCam.gameObject.AddComponent<RenderTimer>().Task = Diag.FrameTimer.Task.Shadows;

                if (VoxelShaderLoader.CustomDepthShaderReady)
                {
                    RainWorld rainWorld = FindObjectOfType<RainWorld>();
                    voxelDepth = rainWorld == null ? null : rainWorld.Shaders["VoxelDepth"].shader;
                    shadowMap = new RenderTexture(Preferences.shadowMapSize, Preferences.shadowMapSize, 32, RenderTextureFormat.RFloat);
                    shadowMap.filterMode = FilterMode.Trilinear;
                    shadowMap.anisoLevel = 0;
                    lightCam.targetTexture = shadowMap;
                    lightCam.backgroundColor = Color.clear;
                }
                else
                {
                    voxelDepth = null;
                    shadowMap = null;
                    Plugin.Log.LogInfo("VoxelWorld: shadow camera disabled (no valid VoxelDepth shader).");
                }
            }

            public void OnDestroy()
            {
                if (lightCam != null) Destroy(lightCam.gameObject);
                if (shadowMap != null) Destroy(shadowMap);
            }

            public void LateUpdate()
            {
                UpdateCamera();
                UpdateLightCamera();
            }

            public bool TryProjectWorldToLevelUv(Vector3 worldPoint, out Vector2 uv)
            {
                uv = Vector2.zero;
                Camera voxelCamera = Cam;
                if (voxelCamera == null) return false;

                Vector3 viewport = voxelCamera.WorldToViewportPoint(worldPoint);
                if (viewport.z <= 0f || float.IsNaN(viewport.x) || float.IsNaN(viewport.y))
                    return false;

                // WorldToViewportPoint already contains the voxel camera's exact
                // perspective, rotation and parent transform. RoomCamera.levelTexture
                // uses the same normalized screen convention, so no per-chunk offset
                // or manual X/Y mirror is needed here.
                uv = new Vector2(viewport.x, viewport.y);
                return true;
            }

            public void UpdateCamera()
            {
                float distance = Mathf.Max(1f, Mathf.Abs(Preferences.cameraDepth));

                // Futile's camera looks toward +Z. The voxel camera is its child,
                // so it must sit behind the stage at a negative local Z. The old
                // code then used that negative Z as the Atan2 denominator, which
                // produced a >180 degree field of view and made the mesh invisible.
                Cam.transform.localPosition = new Vector3(0f, 0f, -distance);
                Cam.transform.localRotation = Quaternion.Euler(0f, 0f, 180f);
                Cam.orthographic = false;

                int targetHeight = rt != null && rt.height > 0 ? rt.height : levelTexHeight;
                int targetWidth = rt != null && rt.width > 0 ? rt.width : levelTexWidth;
                Cam.fieldOfView = Mathf.Clamp(
                    2f * Mathf.Rad2Deg * Mathf.Atan((targetHeight * 0.5f) / distance),
                    1f,
                    179f);
                Cam.aspect = targetWidth / (float)Mathf.Max(1, targetHeight);
                Cam.nearClipPlane = Mathf.Max(0.01f, distance * 0.05f);
                Cam.farClipPlane = Mathf.Max(Cam.nearClipPlane + 1f, distance * 5f);
                Cam.depth = SrcCam.depth - 1f;
                Cam.allowHDR = false;
                Cam.allowMSAA = false;
                Cam.useOcclusionCulling = false;
                Cam.targetTexture = rt;
                Cam.enabled = renderingVoxels;

                // Never let the normal Futile camera draw the 3D voxel meshes.
                SrcCam.cullingMask &= ~(1 << Preferences.voxelSpriteLayer | 1 << Preferences.lightCookieLayer);

                if (!loggedCameraConfig)
                {
                    loggedCameraConfig = true;
                    Plugin.Log.LogInfo(
                        "VoxelWorld: voxel camera configured; localZ=" + Cam.transform.localPosition.z +
                        ", fov=" + Cam.fieldOfView +
                        ", aspect=" + Cam.aspect +
                        ", target=" + targetWidth + "x" + targetHeight);
                }
            }

            public void UpdateLightCamera()
            {
                if (!VoxelShaderLoader.CustomDepthShaderReady || voxelDepth == null || shadowMap == null)
                {
                    if (lightCam != null) lightCam.enabled = false;
                    return;
                }

                bool dirty = ((renderingCamPos.Distance(shadowPos) > 20f) || Input.GetKey(KeyCode.Alpha6) || Input.GetKeyUp(KeyCode.Alpha6)) && renderingVoxels;

                if (Preferences.viewShadowMap)
                {
                    if (Input.GetKey(KeyCode.Alpha6))
                    {
                        lightCam.depth = 1000000f;
                        lightCam.targetTexture = null;
                    }
                    else
                        lightCam.targetTexture = shadowMap;
                }

                Quaternion angle = Quaternion.Euler(lightAngle);
                lightCam.transform.localRotation = angle;
                lightCam.orthographic = false;

                float cubeSize = Mathf.Max(levelTexWidth, levelTexHeight) * Preferences.shadowMapScale;

                lightCam.nearClipPlane = Preferences.sunDistance - cubeSize / 2f;
                lightCam.farClipPlane = Preferences.sunDistance + cubeSize / 2f;
                lightCam.fieldOfView = 2f * Mathf.Rad2Deg * Mathf.Atan2(cubeSize / 2f, lightCam.nearClipPlane);

                lightCam.SetReplacementShader(voxelDepth, "RenderType");
                lightCam.depth = -1000f;

                if (lightCam.projectionMatrix != lastShadowProj)
                    dirty = true;

                lightCam.enabled = dirty;
                if (dirty)
                {
                    shadowPos = renderingCamPos;
                }

                lightCam.transform.position = Cam.transform.parent.position - angle * Vector3.forward * Preferences.sunDistance;
                lightCam.transform.position += (Vector3)(shadowPos.pos - renderingCamPos.pos);

                lightCam.backgroundColor = fullShadow ? Color.black : Color.clear;
                if (fullShadow)
                    lightCam.cullingMask = 0;
                else
                    lightCam.cullingMask = 1 << Preferences.voxelSpriteLayer | 1 << Preferences.lightCookieLayer;

                Matrix4x4 toCam = lightCam.worldToCameraMatrix;
                toCam[2, 3] += Preferences.lightPenetration;
                lastShadowProj = lightCam.projectionMatrix;
                Shader.SetGlobalMatrix("_VoxelShadowVP", lightCam.projectionMatrix * toCam);
                Shader.SetGlobalTexture("_VoxelShadowTex", shadowMap);
            }

            private bool TryGetNativeAtlas(out Texture2D atlas, out IntVector2 origin)
            {
                atlas = null;
                origin = new IntVector2(0, 0);
                if (!renderingVoxels || fallbackVoxelMap == null)
                    return false;

                // A compatibility volume being generated from camera PNGs is incomplete
                // until every authored screen has been baked. A real source _Voxels file
                // has no such dependency and may render immediately.
                if (fallbackVoxelMap.UsesLevelTextureBake
                    && (fallbackRoom == null
                        || fallbackRoom.cameraPositions == null
                        || fallbackVoxelMap.CapturedCameraPositionCount < fallbackRoom.cameraPositions.Length))
                    return false;

                atlas = fallbackVoxelMap.EnsureNativeVolumeTexture();
                if (atlas == null)
                    return false;

                origin = fallbackVoxelMap.WorldOriginPixels;
                return true;
            }

            public void OnPreRender()
            {
                nativeFrameQueued = false;
                if (!renderingVoxels || rt == null || !rt.IsCreated())
                    return;

                Texture2D nativeAtlas;
                IntVector2 nativeOrigin;
                if (TryGetNativeAtlas(out nativeAtlas, out nativeOrigin)
                    && NativeLibraryLoader.SupportsNativeParallax)
                {
                    int nativeStatus = NativeLibraryLoader.GetNativeParallaxStatus();
                    if (nativeStatus == 0)
                        nativeStatus = NativeLibraryLoader.PrepareNativeParallax();
                    nativeParallaxReady = nativeStatus == 1;

                    if (nativeParallaxReady)
                    {
                        nativeFrameSlot = Time.frameCount % 3;
                        NativeLibraryLoader.SetNativeParallaxFrame(
                            nativeFrameSlot,
                            nativeAtlas.GetNativeTexturePtr(),
                            rt.GetNativeTexturePtr(),
                            fallbackVoxelMap.NativeAtlasWorldWidth,
                            fallbackVoxelMap.NativeAtlasWorldHeight,
                            renderingCamPos.pos.x,
                            renderingCamPos.pos.y,
                            nativeOrigin.x,
                            nativeOrigin.y,
                            rt.width,
                            rt.height,
                            Mathf.Max(1f, renderingLogicalSize.x),
                            Mathf.Max(1f, renderingLogicalSize.y),
                            Mathf.Max(1f, Mathf.Abs(Preferences.cameraDepth)),
                            Mathf.Max(0f, Preferences.terrainThickness),
                            Preferences.playLayerDepth);
                        nativeFrameQueued = true;

                        if (!nativeParallaxLogged)
                        {
                            nativeParallaxLogged = true;
                            Plugin.Log.LogInfo(
                                "VoxelWorld: v110 ORIGINAL-PORT DDA authoritative-volume; " +
                                "atlasTexture=" + nativeAtlas.width + "x" + nativeAtlas.height +
                                ", worldAtlas=" + fallbackVoxelMap.NativeAtlasWorldWidth + "x" + fallbackVoxelMap.NativeAtlasWorldHeight +
                                ", originWorld=" + nativeOrigin.x + "," + nativeOrigin.y +
                                ", cameraDepth=" + Preferences.cameraDepth +
                                ", terrainThickness=" + Preferences.terrainThickness +
                                ", playLayerDepth=" + Preferences.playLayerDepth +
                                ", logicalScreen=" + renderingLogicalSize.x + "x" + renderingLogicalSize.y +
                                ", frontSource=exact-z-surfaces+true-volume+appearance-plane10, authoredFallback=plane1-depth-sheets-outside-solid, nativeMiss=encoded-white, fixedUnderlay=false, CameraScrollOwner=true");
                        }
                        return;
                    }

                    if (!nativeParallaxFailureLogged)
                    {
                        nativeParallaxFailureLogged = true;
                        Plugin.Log.LogWarning(
                            "VoxelWorld: v37 native D3D11 renderer unavailable after prepare; status=" +
                            nativeStatus + ", message=" + NativeLibraryLoader.GetNativeParallaxMessage() +
                            ". Keeping the v26/v32 flat mesh fallback.");
                    }
                }

                if (!VoxelShaderLoader.UsingFallbackRenderer || fallbackLevelTexture == null)
                    return;

                RenderTexture previous = RenderTexture.active;
                bool previousSrgbWrite = GL.sRGBWrite;
                try
                {
                    GL.sRGBWrite = false;
                    // v32 diagnostic-safe fallback: do NOT crop the stitched room atlas.
                    // The atlas path is what produced the stray/ghost texture fragments when
                    // native rendering failed. Keep the current authored LevelTexture exact
                    // until the native renderer is confirmed active.
                    Graphics.Blit(fallbackLevelTexture, rt);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError("VoxelWorld: failed to copy original LevelTexture into v32 fallback RT: " + e);
                }
                finally
                {
                    GL.sRGBWrite = previousSrgbWrite;
                    RenderTexture.active = previous;
                }

                if (!loggedFallbackBackground)
                {
                    loggedFallbackBackground = true;
                    Plugin.Log.LogInfo(
                        "VoxelWorld: v32 RT uses one flat authored front FALLBACK; " +
                        "source=current-authored-LevelTexture-only, no-stitched-atlas=true, " +
                        "detailMode=flat-authored-front, sidewalls=tile-edge-depth-delta-only.");
                }
            }

            public void OnPostRender()
            {
                if (!nativeFrameQueued)
                    return;

                // v32: use a CommandBuffer so SetRenderTarget and the native callback
                // are guaranteed to execute in order on Unity's render thread.
                IntPtr renderEvent = NativeLibraryLoader.GetNativeParallaxRenderEventFunc();
                if (renderEvent != IntPtr.Zero)
                {
                    CommandBuffer cb = new CommandBuffer();
                    try
                    {
                        cb.name = "VoxelWorld v32 native raymarch";
                        cb.SetRenderTarget(rt);
                        cb.IssuePluginEvent(renderEvent, 100 + nativeFrameSlot);
                        Graphics.ExecuteCommandBuffer(cb);

                        // Rain World reserves the TOP row of LevelTexture for LevelColor
                        // metadata. The stitched room atlas intentionally omits that row,
                        // so the native full-screen pass used to overwrite it with terrain/sky.
                        // That made LevelColor lose the room palette and produced the grey
                        // voxel image even when every visible encoded pixel was otherwise exact.
                        Texture meta = renderingSourceLevelTexture;
                        if (meta != null && meta.width > 0 && meta.height > 0 && rt.width > 0 && rt.height > 0)
                        {
                            int copyWidth = Mathf.Min(meta.width, rt.width);
                            try
                            {
                                Graphics.CopyTexture(
                                    meta, 0, 0, 0, meta.height - 1, copyWidth, 1,
                                    rt, 0, 0, 0, rt.height - 1);
                            }
                            catch (Exception ex)
                            {
                                if (!loggedMetadataCopyFailure)
                                {
                                    loggedMetadataCopyFailure = true;
                                    Plugin.Log.LogWarning(
                                        "VoxelWorld: v45 LevelColor metadata-row copy failed: " + ex.Message);
                                }
                            }
                        }
                    }
                    finally
                    {
                        cb.Release();
                    }
                }
                // v129: the native RT is now complete for THIS frame. Build the
                // LevelColor/LevelHeat UV-compensation source before Futile's main
                // camera consumes VoxelLevelTexture. This does not modify the native RT.
                try
                {
                    ShaderFixes.OnVoxelLevelRendered(rt);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("VoxelWorld: v129 effect UV post-render copy failed: " + e.Message);
                }

                nativeFrameQueued = false;
            }

            public void OnPreCull()
            {
                int height = 768;
                if (getSharpenerRes != null)
                {
                    IntVector2? res = getSharpenerRes();
                    if (res.HasValue) height = res.Value.y;
                }
                height = (height > 0 ? height : 768) * levelTexHeight / 768;

                if (rt.height != height)
                {
                    rt.Release();
                    rt.height = height;
                    rt.width = height * levelTexWidth / levelTexHeight;
                    rt.Create();
                    Debug.Log("Updated voxel level texture: " + rt.width + "x" + rt.height);
                }
                else if (!rt.IsCreated())
                {
                    rt.Create();
                }

                Cam.targetTexture = rt;
                Cam.aspect = rt.width / (float)Mathf.Max(1, rt.height);

                Texture2D nativeAtlasForCull;
                IntVector2 nativeOriginForCull;
                bool nativeActive = nativeParallaxReady
                    && TryGetNativeAtlas(out nativeAtlasForCull, out nativeOriginForCull)
                    && NativeLibraryLoader.GetNativeParallaxStatus() == 1;

                bool preserveOriginalLevel = !nativeActive
                    && VoxelShaderLoader.UsingFallbackRenderer
                    && renderingVoxels
                    && fallbackLevelTexture != null;

                // Native v32 clears the encoded RT to white and draws the whole 30-layer
                // surface itself after the camera. No Unity voxel meshes should render on
                // top of it. The old path still preserves the flat authored front.
                Cam.clearFlags = preserveOriginalLevel ? CameraClearFlags.Depth : CameraClearFlags.SolidColor;
                Cam.backgroundColor = Color.white;
                Cam.cullingMask = nativeActive ? 0 : (1 << Preferences.voxelSpriteLayer);
                SrcCam.cullingMask &= ~(1 << Preferences.voxelSpriteLayer | 1 << Preferences.lightCookieLayer);

                Shader.SetGlobalTexture("_LevelTex", rt);
            }
        }

        private class RenderTimer : MonoBehaviour
        {
            public Diag.FrameTimer.Task Task { get; set; }

            public void OnPreRender()
            {
                if (Diag.Timer != null) Diag.Timer.StartTimer(Task);
            }

            public void OnPostRender()
            {
                if (Diag.Timer != null) Diag.Timer.StopTimer();
            }
        }

        private struct RoomPos
        {
            public int room;
            public Vector2 pos;

            public RoomPos(Room room, Vector2 pos)
            {
                this.room = room != null && room.abstractRoom != null ? room.abstractRoom.index : -1;
                this.pos = pos;
            }

            public float Distance(RoomPos other)
            {
                if (room == -1 || other.room == -1) return float.PositiveInfinity;
                return room == other.room ? Vector2.Distance(pos, other.pos) : float.PositiveInfinity;
            }

            public override bool Equals(object obj)
            {
                if (!(obj is RoomPos)) return false;
                RoomPos other = (RoomPos)obj;
                return room == other.room && pos == other.pos;
            }

            public override int GetHashCode()
            {
                int hashCode = -1039860717;
                hashCode = hashCode * -1521134295 + room.GetHashCode();
                hashCode = hashCode * -1521134295 + pos.GetHashCode();
                return hashCode;
            }

            public static bool operator ==(RoomPos left, RoomPos right)
            {
                return left.Equals(right);
            }

            public static bool operator !=(RoomPos left, RoomPos right)
            {
                return !(left == right);
            }
        }
    }
}
