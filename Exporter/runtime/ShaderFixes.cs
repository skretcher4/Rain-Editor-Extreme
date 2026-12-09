using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using UnityEngine;
using RWCustom;

namespace RainRpg.VoxelWorld
{
    /// <summary>
    /// v136: preserve every v132 RoomSpace/water fix while unifying LevelColor/LevelHeat
    /// procedural coordinates. CameraScroll, levelGraphic position, native DDA, voxel geometry
    /// and the real global _spriteRect remain untouched.
    ///
    /// v132 proved the light/cloud correction and v133 proved the v122 oil correction, but
    /// choosing a different translated _NoiseTex for the same LevelColor renderer made those
    /// two fixes mutually exclusive: clouds sample _NoiseTex at 0.5x UV while grime samples it
    /// at 2x UV. v135 instead moves the LevelColor procedural UV once and inverse-shifts ONLY
    /// its visible _MainTex copy in the same OnPostRender frame. Therefore the visible terrain
    /// stays in place while every procedural _NoiseTex branch gets its own native frequency
    /// automatically (0.5x clouds, 2x grime, heat branches, etc.).
    ///
    /// LevelColor/LevelHeat receive the untouched original _NoiseTex locally, so the global
    /// v122 proxy remains available to unrelated shaders without double compensation. The
    /// synchronized post-render path sets compensated _MainTex and matching _MainTex_ST
    /// together. Because _MainTex_ST also changes the fragment i.uv used by screenPos, v135
    /// applies the exact inverse translation to a renderer-local _spriteRect. This preserves
    /// the original GrabTexture/screen coordinates (Slugcat/foreground) while leaving the real
    /// global _spriteRect, CameraScroll and levelGraphic transforms untouched.
    /// </summary>
    internal static class ShaderFixes
    {
        private enum LayerMode
        {
            LevelUv,
            RoomSpace,
            NoiseShift,
            OriginalNoise,
            CloudNoise
        }

        private sealed class LayerTarget
        {
            public Renderer renderer;
            public Material material;
            public readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        }

        private sealed class LayerFamily
        {
            public readonly string name;
            public readonly LayerMode mode;
            public readonly Vector2 noiseScale;
            public readonly bool usesNoise2;
            public readonly List<LayerTarget> targets = new List<LayerTarget>();

            private Texture currentNoiseSource;
            private RenderTexture noiseRepeat;
            private RenderTexture noiseShifted;
            private Vector2 lastNoiseShift = new Vector2(float.NaN, float.NaN);
            private bool loggedActive;

            public LayerFamily(string name, LayerMode mode)
                : this(name, mode, Vector2.one, false)
            {
            }

            public LayerFamily(string name, LayerMode mode, Vector2 noiseScale, bool usesNoise2)
            {
                this.name = name;
                this.mode = mode;
                this.noiseScale = noiseScale;
                this.usesNoise2 = usesNoise2;
            }

            public bool Matches(string shaderName)
            {
                return !string.IsNullOrEmpty(shaderName)
                    && string.Equals(shaderName, name, StringComparison.OrdinalIgnoreCase);
            }

            public void Attach(Renderer renderer, Material material)
            {
                if (renderer == null || material == null)
                    return;

                for (int i = 0; i < targets.Count; i++)
                    if (targets[i].renderer == renderer)
                        return;

                LayerTarget target = new LayerTarget();
                target.renderer = renderer;
                target.material = material;
                targets.Add(target);

                bool hasSpriteRect = false;
                bool hasNoise = false;
                bool hasCamPos = false;
                bool hasScreenOffset = false;
                try { hasSpriteRect = material.HasProperty("_spriteRect"); } catch { }
                try { hasNoise = material.HasProperty("_NoiseTex"); } catch { }
                try { hasCamPos = material.HasProperty("_camPos"); } catch { }
                try { hasScreenOffset = material.HasProperty("_screenOffset"); } catch { }

                Plugin.Log.LogInfo(
                    "VoxelWorld: v136 attached effect layer " + name +
                    ", mode=" + mode +
                    ", renderer=" + renderer.GetType().Name +
                    ", unityShader=" + (material.shader == null ? "<null>" : material.shader.name) +
                    ", props[spriteRect=" + hasSpriteRect +
                    ",noise=" + hasNoise +
                    ",camPos=" + hasCamPos +
                    ",screenOffset=" + hasScreenOffset + "].");
            }

            public int Update(
                VoxelMap map,
                Vector2 cameraDelta,
                Vector4 roomSpriteRect,
                Texture originalNoise,
                Texture originalNoise2,
                Texture compensatedLevel,
                Vector2 levelUvShift,
                float levelWidth,
                float levelHeight)
            {
                if (targets.Count == 0)
                    return 0;

                Texture shiftedForFamily = null;
                if (mode == LayerMode.NoiseShift)
                {
                    Texture source = usesNoise2 ? originalNoise2 : originalNoise;
                    shiftedForFamily = UpdateNoise(source, cameraDelta, levelWidth, levelHeight);
                }
                else if (mode == LayerMode.CloudNoise)
                {
                    // v136: cloud light and grime/oil share _NoiseTex but sample it at
                    // different frequencies. A single translated texture cannot satisfy both.
                    // If the room is using Grime, preserve the proven v122 global oil proxy
                    // verbatim. Only use the renderer-local half-frequency cloud proxy when
                    // Grime is inactive. This leaves i.uv/_MainTex/screenPos untouched.
                    float cloudsSpeed = 0f;
                    float grime = 0f;
                    try { cloudsSpeed = Shader.GetGlobalFloat("_cloudsSpeed"); } catch { }
                    try { grime = Shader.GetGlobalFloat("_Grime"); } catch { }
                    if (Mathf.Abs(cloudsSpeed) > 0.000001f && grime <= 0.000001f)
                        shiftedForFamily = UpdateNoise(originalNoise, cameraDelta, levelWidth, levelHeight);
                }

                int active = 0;
                for (int i = targets.Count - 1; i >= 0; i--)
                {
                    LayerTarget target = targets[i];
                    if (target == null || target.renderer == null || target.material == null)
                    {
                        targets.RemoveAt(i);
                        continue;
                    }

                    try
                    {
                        MaterialPropertyBlock block = target.block;
                        target.renderer.GetPropertyBlock(block);

                        if (mode == LayerMode.LevelUv)
                        {
                            // v136: LevelUv is applied from OnVoxelLevelRendered(), after the
                            // voxel RT and its inverse-shifted copy are complete. Doing it here
                            // let Futile draw with an ST from one moment and texture contents
                            // from another, which produced the visible camera/actor lag.
                            continue;
                        }
                        else if (mode == LayerMode.RoomSpace)
                        {
                            block.SetVector("_spriteRect", roomSpriteRect);

                            if (map != null && map.LevelTextureAtlas != null)
                            {
                                Texture2D levelAtlas = map.LevelTextureAtlas;
                                block.SetTexture("_LevelTex", levelAtlas);
                                block.SetVector("_LevelTex_TexelSize", new Vector4(
                                    1f / Mathf.Max(1f, levelAtlas.width),
                                    1f / Mathf.Max(1f, levelAtlas.height),
                                    levelAtlas.width,
                                    levelAtlas.height));
                            }

                            // Once textCoord comes from the full-room rect, the shader's own
                            // multipliers (1.2 water, 0.6/1.2 fog, etc.) automatically produce
                            // the right motion. Feeding shifted noise here would double it.
                            if (originalNoise != null)
                                block.SetTexture("_NoiseTex", originalNoise);
                            if (usesNoise2 && originalNoise2 != null)
                                block.SetTexture("_NoiseTex2", originalNoise2);
                        }
                        else if (mode == LayerMode.NoiseShift)
                        {
                            if (shiftedForFamily != null)
                            {
                                if (usesNoise2)
                                    block.SetTexture("_NoiseTex2", shiftedForFamily);
                                else
                                    block.SetTexture("_NoiseTex", shiftedForFamily);
                            }
                        }
                        else if (mode == LayerMode.OriginalNoise)
                        {
                            if (usesNoise2)
                            {
                                if (originalNoise2 != null)
                                    block.SetTexture("_NoiseTex2", originalNoise2);
                            }
                            else if (originalNoise != null)
                                block.SetTexture("_NoiseTex", originalNoise);
                        }
                        else if (mode == LayerMode.CloudNoise)
                        {
                            // If Grime/oil is active, bind the CURRENT global _NoiseTex.
                            // UpdateEffects has already set that global to the exact v122
                            // 2x oil proxy. Otherwise use the v132/v135 cloud-frequency proxy.
                            float grime = 0f;
                            try { grime = Shader.GetGlobalFloat("_Grime"); } catch { }

                            Texture levelNoise = (grime > 0.000001f)
                                ? Shader.GetGlobalTexture("_NoiseTex")
                                : shiftedForFamily;
                            if (levelNoise == null)
                                levelNoise = Shader.GetGlobalTexture("_NoiseTex");
                            if (levelNoise != null)
                                block.SetTexture("_NoiseTex", levelNoise);
                        }

                        target.renderer.SetPropertyBlock(block);
                        active++;
                    }
                    catch { }
                }

                if (active > 0 && !loggedActive)
                {
                    loggedActive = true;
                    Plugin.Log.LogInfo(
                        "VoxelWorld: v136 effect ACTIVE " + name +
                        ", mode=" + mode +
                        ", renderers=" + active + ".");
                }

                return active;
            }

            public int ApplyLevelUv(Texture compensatedLevel, Vector2 levelUvShift, Texture originalNoise)
            {
                if (mode != LayerMode.LevelUv || compensatedLevel == null || targets.Count == 0)
                    return 0;

                int active = 0;
                for (int i = targets.Count - 1; i >= 0; i--)
                {
                    LayerTarget target = targets[i];
                    if (target == null || target.renderer == null || target.material == null)
                    {
                        targets.RemoveAt(i);
                        continue;
                    }

                    try
                    {
                        MaterialPropertyBlock block = target.block;
                        target.renderer.GetPropertyBlock(block);

                        Vector4 baseST = new Vector4(1f, 1f, 0f, 0f);
                        try
                        {
                            if (target.material.HasProperty("_MainTex_ST"))
                                baseST = target.material.GetVector("_MainTex_ST");
                        }
                        catch { }

                        block.SetTexture("_MainTex", compensatedLevel);
                        block.SetVector("_MainTex_ST", new Vector4(
                            baseST.x,
                            baseST.y,
                            baseST.z + levelUvShift.x,
                            baseST.w + levelUvShift.y));

                        // v135 screen-space guard. _MainTex_ST shifts the fragment i.uv, and
                        // LevelColor also feeds that same i.uv into:
                        //   screenPos = lerp(_spriteRect.xy, _spriteRect.zw, i.uv)
                        // which is later used for _GrabTexture / foreground masking.  If the UV
                        // moves by d, translating both ends of _spriteRect by -span*d makes the
                        // lerp mathematically identical to vanilla:
                        //   lerp(a - span*d, b - span*d, u + d) == lerp(a, b, u).
                        // This is renderer-local ONLY; the real global _spriteRect remains owned
                        // by Rain World / CameraScroll and is never changed here.
                        Vector4 globalSpriteRect = Shader.GetGlobalVector("_spriteRect");
                        float spriteSpanX = globalSpriteRect.z - globalSpriteRect.x;
                        float spriteSpanY = globalSpriteRect.w - globalSpriteRect.y;
                        float spriteCompX = spriteSpanX * levelUvShift.x;
                        float spriteCompY = spriteSpanY * levelUvShift.y;
                        block.SetVector("_spriteRect", new Vector4(
                            globalSpriteRect.x - spriteCompX,
                            globalSpriteRect.y - spriteCompY,
                            globalSpriteRect.z - spriteCompX,
                            globalSpriteRect.w - spriteCompY));

                        // LevelColor/LevelHeat use untouched noise because shifting i.uv once is the
                        // mathematically correct common coordinate transform: the shader's
                        // 0.5x cloud sample receives 0.5x camera motion and its 2x grime
                        // sample receives 2x motion automatically. The global v122 proxy
                        // remains for other shaders and is not applied a second time here.
                        if (originalNoise != null)
                            block.SetTexture("_NoiseTex", originalNoise);

                        target.renderer.SetPropertyBlock(block);
                        active++;
                    }
                    catch { }
                }

                if (active > 0 && !loggedActive)
                {
                    loggedActive = true;
                    Plugin.Log.LogInfo(
                        "VoxelWorld: v136 effect ACTIVE " + name +
                        ", mode=" + mode +
                        ", renderers=" + active +
                        ", synchronizedPostRender=true.");
                }

                return active;
            }

            private Texture UpdateNoise(Texture source, Vector2 cameraDelta, float levelWidth, float levelHeight)
            {
                if (source == null || source.width <= 0 || source.height <= 0)
                    return null;

                if (currentNoiseSource != source || noiseRepeat == null || noiseShifted == null
                    || noiseRepeat.width != source.width || noiseRepeat.height != source.height)
                {
                    DestroyNoiseTargets();
                    currentNoiseSource = source;
                    noiseRepeat = CreateTarget(source.width, source.height, source.filterMode,
                        "VoxelWorld v136 " + name + " repeat", TextureWrapMode.Repeat);
                    noiseShifted = CreateTarget(source.width, source.height, source.filterMode,
                        "VoxelWorld v136 " + name + " shifted", TextureWrapMode.Repeat);
                    if (noiseRepeat == null || noiseShifted == null)
                        return null;
                    Graphics.Blit(source, noiseRepeat);
                    lastNoiseShift = new Vector2(float.NaN, float.NaN);
                }

                // Exactly the v122 mechanism, but per actual effect renderer.
                // Use the fixed 1400x800 level-image coordinate system because these
                // shader UVs are authored against the camera texture, not room atlas size.
                Vector2 shift = new Vector2(
                    (cameraDelta.x / Mathf.Max(1f, levelWidth)) * noiseScale.x,
                    (cameraDelta.y / Mathf.Max(1f, levelHeight)) * noiseScale.y);

                if (float.IsNaN(lastNoiseShift.x)
                    || Mathf.Abs(shift.x - lastNoiseShift.x) > 0.000001f
                    || Mathf.Abs(shift.y - lastNoiseShift.y) > 0.000001f)
                {
                    Graphics.Blit(noiseRepeat, noiseShifted, Vector2.one, shift);
                    lastNoiseShift = shift;
                }
                return noiseShifted;
            }

            public void Restore()
            {
                Vector4 globalSpriteRect = Shader.GetGlobalVector("_spriteRect");
                Texture globalLevel = Shader.GetGlobalTexture("_LevelTex");
                Texture globalNoise = Shader.GetGlobalTexture("_NoiseTex");
                Texture globalNoise2 = Shader.GetGlobalTexture("_NoiseTex2");

                for (int i = targets.Count - 1; i >= 0; i--)
                {
                    LayerTarget target = targets[i];
                    if (target == null || target.renderer == null || target.material == null)
                        continue;

                    try
                    {
                        MaterialPropertyBlock block = target.block;
                        target.renderer.GetPropertyBlock(block);

                        if (mode == LayerMode.LevelUv)
                        {
                            Texture main = null;
                            Vector4 mainST = new Vector4(1f, 1f, 0f, 0f);
                            try { main = target.material.GetTexture("_MainTex"); } catch { }
                            try
                            {
                                if (target.material.HasProperty("_MainTex_ST"))
                                    mainST = target.material.GetVector("_MainTex_ST");
                            }
                            catch { }
                            if (main != null) block.SetTexture("_MainTex", main);
                            block.SetVector("_MainTex_ST", mainST);
                            // v136: remove the renderer-local screen-space counter-shift too.
                            block.SetVector("_spriteRect", globalSpriteRect);
                            if (globalNoise != null) block.SetTexture("_NoiseTex", globalNoise);
                        }
                        else if (mode == LayerMode.RoomSpace)
                        {
                            block.SetVector("_spriteRect", globalSpriteRect);
                            if (globalLevel != null) block.SetTexture("_LevelTex", globalLevel);
                            if (globalNoise != null) block.SetTexture("_NoiseTex", globalNoise);
                            if (usesNoise2 && globalNoise2 != null) block.SetTexture("_NoiseTex2", globalNoise2);
                        }
                        else
                        {
                            if (usesNoise2)
                            {
                                if (globalNoise2 != null) block.SetTexture("_NoiseTex2", globalNoise2);
                            }
                            else if (globalNoise != null)
                                block.SetTexture("_NoiseTex", globalNoise);
                        }

                        target.renderer.SetPropertyBlock(block);
                    }
                    catch { }
                }

                targets.Clear();
                loggedActive = false;
                lastNoiseShift = new Vector2(float.NaN, float.NaN);
            }

            private void DestroyNoiseTargets()
            {
                DestroyTarget(ref noiseRepeat);
                DestroyTarget(ref noiseShifted);
                currentNoiseSource = null;
                lastNoiseShift = new Vector2(float.NaN, float.NaN);
            }
        }

        private sealed class GlobalTextureProxy
        {
            public readonly string name;
            public readonly Vector2 scale;
            public readonly bool repeat;
            public readonly bool dynamic;

            public Texture original;
            private RenderTexture sourceCopy;
            private RenderTexture shifted;
            private Vector2 lastShift = new Vector2(float.NaN, float.NaN);

            public GlobalTextureProxy(string name, Vector2 scale, bool repeat, bool dynamic)
            {
                this.name = name;
                this.scale = scale;
                this.repeat = repeat;
                this.dynamic = dynamic;
            }

            public bool Update(Vector2 cameraDelta, float levelWidth, float levelHeight)
            {
                Texture candidate = Shader.GetGlobalTexture(name);
                if (candidate != null && candidate != sourceCopy && candidate != shifted && candidate != original)
                {
                    original = candidate;
                    DestroyTarget(ref sourceCopy);
                    DestroyTarget(ref shifted);
                    lastShift = new Vector2(float.NaN, float.NaN);
                }

                if (original == null || original.width <= 0 || original.height <= 0)
                    return false;

                if (sourceCopy == null || shifted == null
                    || sourceCopy.width != original.width || sourceCopy.height != original.height)
                {
                    DestroyTarget(ref sourceCopy);
                    DestroyTarget(ref shifted);
                    TextureWrapMode wrap = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                    sourceCopy = CreateTarget(original.width, original.height, original.filterMode,
                        "VoxelWorld v136 " + name + " source", wrap);
                    shifted = CreateTarget(original.width, original.height, original.filterMode,
                        "VoxelWorld v136 " + name + " shifted", wrap);
                    if (sourceCopy == null || shifted == null)
                        return false;
                    Graphics.Blit(original, sourceCopy);
                    lastShift = new Vector2(float.NaN, float.NaN);
                }

                if (dynamic)
                    Graphics.Blit(original, sourceCopy);

                Vector2 shift = new Vector2(
                    (cameraDelta.x / Mathf.Max(1f, levelWidth)) * scale.x,
                    (cameraDelta.y / Mathf.Max(1f, levelHeight)) * scale.y);

                if (dynamic || float.IsNaN(lastShift.x)
                    || Mathf.Abs(shift.x - lastShift.x) > 0.000001f
                    || Mathf.Abs(shift.y - lastShift.y) > 0.000001f)
                {
                    Graphics.Blit(sourceCopy, shifted, Vector2.one, shift);
                    lastShift = shift;
                }

                Shader.SetGlobalTexture(name, shifted);
                return true;
            }

            public void Restore()
            {
                if (original != null && Shader.GetGlobalTexture(name) == shifted)
                    Shader.SetGlobalTexture(name, original);
                lastShift = new Vector2(float.NaN, float.NaN);
            }
        }

        private static bool applied;
        private static Room anchorRoom;
        private static Vector2 anchorCamera;
        private static Vector2 currentCameraDelta;
        private static Vector2 currentLevelUvShift;
        private static int diagCounter;
        private static int layerScanCounter;

        private static Texture originalNoise;
        private static Texture originalNoise2;
        private static RenderTexture oilRepeat;
        private static RenderTexture oilShifted;
        private static Vector2 oilLastShift = new Vector2(float.NaN, float.NaN);

        // Inverse-shifted visible level image used by LevelColor/LevelHeat.
        private static RenderTexture levelRepeat;
        private static RenderTexture levelCompensated;
        private static Texture currentLevelSource;
        private static bool levelCompensatedReady;

        private static bool reflectionReady;
        private static FieldInfo futileStageField;
        private static FieldInfo stageRendererField;
        private static FieldInfo rendererAllLayersField;
        private static int lastLayerCount;
        private static int lastTargetLayerCount;

        private static readonly LayerFamily[] families = new LayerFamily[]
        {
            // v136: current LevelColor/LevelHeat only. CloudNoise changes ONLY the local
            // _NoiseTex source and never shifts i.uv/_MainTex/screenPos. 0.5 is the cloud
            // light-mask sampling frequency; when _Grime > 0 this family instead inherits
            // the exact global v122 oil proxy.
            new LayerFamily("LevelColor", LayerMode.LevelUv),
            new LayerFamily("LevelHeat", LayerMode.LevelUv),

            new LayerFamily("DeepWater", LayerMode.RoomSpace),
            new LayerFamily("UnderWaterLight", LayerMode.RoomSpace),
            new LayerFamily("Fog", LayerMode.RoomSpace),
            new LayerFamily("Decal", LayerMode.RoomSpace, Vector2.one, true),
            new LayerFamily("DeepProcessing", LayerMode.RoomSpace),

            // v130 proved this path for the moving surface-line pattern. Keep it unchanged.
            new LayerFamily("WaterSurface", LayerMode.NoiseShift, new Vector2(1f, 1f), false),
            new LayerFamily("WaterSlush", LayerMode.NoiseShift, new Vector2(1f, 1f), false),

            // v130 NoiseShift and v131 OriginalNoise both failed for these while their
            // renderers were definitely detected.  Their remaining movement is therefore
            // coordinate-space, not source-texture identity: use the same renderer-local
            // full-room _spriteRect path that already works for DeepWater/Decal/Fog.
            new LayerFamily("WaterFall", LayerMode.RoomSpace, Vector2.one, false),
            new LayerFamily("WaterFallInverted", LayerMode.RoomSpace, Vector2.one, false),
            new LayerFamily("WaterLight", LayerMode.RoomSpace, Vector2.one, false)
        };

        // Non-_NoiseTex globals used by miscellaneous environmental passes. _NoiseTex is
        // special because many different shader branches use different frequencies; v127
        // handles that through UV/property-block paths above instead of one wrong global shift.
        private static readonly GlobalTextureProxy[] globals = new GlobalTextureProxy[]
        {
            new GlobalTextureProxy("_NoiseTex2",        Vector2.one, true,  false),
            // _CloudsTex intentionally untouched in v136: do not add a camera translation
            // to a global illumination texture whose own shader coordinates may already move.
            new GlobalTextureProxy("_UniNoise",         Vector2.one, true,  false),
            new GlobalTextureProxy("_EnergySwirl",     Vector2.one, true,  false),
            new GlobalTextureProxy("_WindTex",         Vector2.one, true,  false),
            new GlobalTextureProxy("_SnowTex",         Vector2.one, true,  false),
            new GlobalTextureProxy("_DustFlowTex",     Vector2.one, true,  false),
            // _SunlightTex intentionally untouched for the same reason as _CloudsTex.
            new GlobalTextureProxy("_Lightmap",        Vector2.one, false, true),
            new GlobalTextureProxy("_WindTexRendered", Vector2.one, false, true)
        };

        public static void Apply()
        {
            if (applied || !Preferences.Enabled) return;

            RainWorld rw = UnityEngine.Object.FindObjectOfType<RainWorld>();
            if (rw == null || rw.Shaders == null) return;

            applied = true;
            InitReflection();

            On.RoomCamera.DrawUpdate += (orig, self, timeStacker, timeSpeed) =>
            {
                orig(self, timeStacker, timeSpeed);
                UpdateEffects(self, timeStacker);
            };

            InstallWaterScrollFix();

            Plugin.Log.LogInfo(
                "VoxelWorld: v136 SCREEN-SAFE UNIFIED LEVEL-UV installed; " +
                "v132 RoomSpace water fixes retained; LevelColor/LevelHeat use synchronized UV + inverse MainTex " +
                "plus renderer-local _spriteRect counter-shift so GrabTexture/screenPos stays vanilla; " +
                "original local _NoiseTex keeps cloud-light and grime at their native frequencies; " +
                "CameraScroll/levelGraphic/global _spriteRect/native geometry untouched.");
        }

        private static bool IsNativeVoxelRoom(RoomCamera cam)
        {
            if (cam == null || cam.room == null || cam.levelGraphic == null)
                return false;
            VoxelMap map = VoxelWorld.GetVoxelMap(cam.room);
            return map != null && map.HasVoxelMap && NativeLibraryLoader.GetNativeParallaxStatus() == 1;
        }

        private static RenderTexture CreateTarget(
            int width, int height, FilterMode filter, string name, TextureWrapMode wrap)
        {
            if (width <= 0 || height <= 0)
                return null;
            RenderTexture rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
            rt.name = name;
            rt.hideFlags = HideFlags.HideAndDontSave;
            rt.wrapMode = wrap;
            rt.filterMode = filter;
            rt.useMipMap = false;
            rt.autoGenerateMips = false;
            rt.Create();
            return rt;
        }

        private static void DestroyTarget(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            UnityEngine.Object.Destroy(rt);
            rt = null;
        }

        private static void EnsureSources()
        {
            Texture n = Shader.GetGlobalTexture("_NoiseTex");
            if (n != null && n != oilRepeat && n != oilShifted && n != originalNoise)
            {
                originalNoise = n;
                RecreateOilFallback();
            }

            Texture n2 = Shader.GetGlobalTexture("_NoiseTex2");
            bool n2IsProxy = false;
            for (int i = 0; i < globals.Length; i++)
                if (globals[i].name == "_NoiseTex2" && globals[i].original != null && n2 != globals[i].original)
                    n2IsProxy = true;
            if (n2 != null && !n2IsProxy)
                originalNoise2 = n2;
        }

        private static void RecreateOilFallback()
        {
            DestroyTarget(ref oilRepeat);
            DestroyTarget(ref oilShifted);
            if (originalNoise == null || originalNoise.width <= 0 || originalNoise.height <= 0)
                return;

            oilRepeat = CreateTarget(originalNoise.width, originalNoise.height, originalNoise.filterMode,
                "VoxelWorld v136 v122 oil source", TextureWrapMode.Repeat);
            oilShifted = CreateTarget(originalNoise.width, originalNoise.height, originalNoise.filterMode,
                "VoxelWorld v136 v122 oil shifted", TextureWrapMode.Repeat);
            if (oilRepeat != null && oilShifted != null)
                Graphics.Blit(originalNoise, oilRepeat);
            oilLastShift = new Vector2(float.NaN, float.NaN);
        }

        private static Texture UpdateOilFallback(Vector2 cameraDelta, float levelWidth, float levelHeight)
        {
            if (originalNoise == null)
                return null;
            if (oilRepeat == null || oilShifted == null)
                RecreateOilFallback();
            if (oilRepeat == null || oilShifted == null)
                return null;

            Vector2 shift = new Vector2(
                (cameraDelta.x / Mathf.Max(1f, levelWidth)) * 2f,
                (cameraDelta.y / Mathf.Max(1f, levelHeight)) * 2f);
            if (float.IsNaN(oilLastShift.x)
                || Mathf.Abs(shift.x - oilLastShift.x) > 0.000001f
                || Mathf.Abs(shift.y - oilLastShift.y) > 0.000001f)
            {
                Graphics.Blit(oilRepeat, oilShifted, Vector2.one, shift);
                oilLastShift = shift;
            }
            return oilShifted;
        }

        private static void InitReflection()
        {
            if (reflectionReady) return;
            reflectionReady = true;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                futileStageField = typeof(Futile).GetField("stage", flags);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("VoxelWorld: v136 Futile reflection init failed: " + e.Message);
            }
        }

        private static FieldInfo FindField(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.Public | BindingFlags.NonPublic;
            Type current = type;
            while (current != null)
            {
                FieldInfo f = current.GetField(name, flags);
                if (f != null) return f;
                current = current.BaseType;
            }
            return null;
        }

        private static string GetFShaderName(object fShader)
        {
            if (fShader == null) return null;
            try
            {
                FieldInfo f = FindField(fShader.GetType(), "name");
                return f == null ? null : f.GetValue(fShader) as string;
            }
            catch { return null; }
        }

        private static bool ScanLayers()
        {
            InitReflection();
            try
            {
                if (futileStageField == null) return false;
                object stage = futileStageField.GetValue(null);
                if (stage == null) return false;

                if (stageRendererField == null)
                    stageRendererField = FindField(stage.GetType(), "_renderer");
                if (stageRendererField == null) return false;
                object stageRenderer = stageRendererField.GetValue(stage);
                if (stageRenderer == null) return false;

                if (rendererAllLayersField == null)
                    rendererAllLayersField = FindField(stageRenderer.GetType(), "_allLayers");
                if (rendererAllLayersField == null) return false;
                IEnumerable layers = rendererAllLayersField.GetValue(stageRenderer) as IEnumerable;
                if (layers == null) return false;

                int all = 0;
                int targeted = 0;
                foreach (object layer in layers)
                {
                    if (layer == null) continue;
                    all++;

                    FieldInfo shaderField = FindField(layer.GetType(), "_shader");
                    FieldInfo materialField = FindField(layer.GetType(), "_material");
                    FieldInfo rendererField = FindField(layer.GetType(), "_meshRenderer");
                    if (shaderField == null || materialField == null || rendererField == null)
                        continue;

                    object fShader = shaderField.GetValue(layer);
                    Material material = materialField.GetValue(layer) as Material;
                    Renderer meshRenderer = rendererField.GetValue(layer) as Renderer;
                    if (fShader == null || material == null || meshRenderer == null)
                        continue;

                    string shaderName = GetFShaderName(fShader);
                    bool hit = false;
                    for (int i = 0; i < families.Length; i++)
                    {
                        // v136: LevelColor/LevelHeat must be attached ONLY through the
                        // current RoomCamera.levelGraphic._renderLayer. _allLayers can
                        // retain another LevelColor batch.
                        if (families[i].mode == LayerMode.LevelUv
                            || families[i].mode == LayerMode.CloudNoise) continue;
                        if (!families[i].Matches(shaderName)) continue;
                        families[i].Attach(meshRenderer, material);
                        hit = true;
                    }
                    if (hit) targeted++;
                }

                lastLayerCount = all;
                lastTargetLayerCount = targeted;
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("VoxelWorld: v136 Futile layer scan failed: " + e.Message);
                return false;
            }
        }

        private static bool AttachCurrentLevelLayer(RoomCamera cam)
        {
            if (cam == null || cam.levelGraphic == null)
                return false;

            try
            {
                object levelNode = cam.levelGraphic;
                FieldInfo renderLayerField = FindField(levelNode.GetType(), "_renderLayer");
                if (renderLayerField == null)
                    return false;

                object layer = renderLayerField.GetValue(levelNode);
                if (layer == null)
                    return false;

                FieldInfo shaderField = FindField(layer.GetType(), "_shader");
                FieldInfo materialField = FindField(layer.GetType(), "_material");
                FieldInfo rendererField = FindField(layer.GetType(), "_meshRenderer");
                if (shaderField == null || materialField == null || rendererField == null)
                    return false;

                object fShader = shaderField.GetValue(layer);
                Material material = materialField.GetValue(layer) as Material;
                Renderer meshRenderer = rendererField.GetValue(layer) as Renderer;
                string shaderName = GetFShaderName(fShader);
                if (material == null || meshRenderer == null || string.IsNullOrEmpty(shaderName))
                    return false;

                bool attached = false;
                for (int i = 0; i < families.Length; i++)
                {
                    if (families[i].mode != LayerMode.LevelUv
                        && families[i].mode != LayerMode.CloudNoise)
                        continue;

                    if (families[i].Matches(shaderName))
                    {
                        families[i].Attach(meshRenderer, material);
                        attached = true;
                    }
                    else if (families[i].targets.Count > 0)
                    {
                        // LevelColor can swap to LevelHeat. Do not leave the previous
                        // full-screen level batch carrying a stale compensated texture.
                        families[i].Restore();
                    }
                }

                return attached;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("VoxelWorld: v136 current level render-layer attach failed: " + e.Message);
                return false;
            }
        }

        private static Vector4 BuildRoomSpriteRect(RoomCamera cam, VoxelMap map, Vector2 camera)
        {
            IntVector2 origin = map.WorldOriginPixels;
            float sw = Mathf.Max(1f, cam.sSize.x);
            float sh = Mathf.Max(1f, cam.sSize.y);
            float x = (origin.x - camera.x - 0.5f) / sw;
            float y = (origin.y - camera.y + 0.5f) / sh;
            float z = (origin.x - camera.x - 0.5f + map.NativeAtlasWorldWidth) / sw;
            float w = (origin.y - camera.y + 0.5f + map.NativeAtlasWorldHeight) / sh;
            return new Vector4(x, y, z, w);
        }

        private static void UpdateEffects(RoomCamera cam, float timeStacker)
        {
            if (!IsNativeVoxelRoom(cam))
            {
                RestoreAll();
                return;
            }

            EnsureSources();
            VoxelMap map = VoxelWorld.GetVoxelMap(cam.room);
            if (map == null) return;

            Vector2 camera = CameraScroll.GetDrawCameraPosition(cam, timeStacker);
            if (anchorRoom != cam.room)
            {
                RestoreFamiliesOnly();
                anchorRoom = cam.room;
                anchorCamera = camera;
                layerScanCounter = 0;
                levelCompensatedReady = false;
                currentLevelSource = null;
            }

            // v136 FULL-ROOM EFFECT AUTHORITY: phase procedural/room-space effects
            // from the canonical VWROOM world origin, not from whichever authored
            // camera happened to be active when the player entered the room.
            // Single-camera rooms normally have origin==camera and retain the old 0 shift.
            IntVector2 effectOrigin = map.WorldOriginPixels;
            Vector2 effectAnchor = new Vector2(effectOrigin.x, effectOrigin.y);
            currentCameraDelta = camera - effectAnchor;
            anchorCamera = effectAnchor;
            float levelWidth = Mathf.Max(1f, cam.levelGraphic.width);
            float levelHeight = Mathf.Max(1f, cam.levelGraphic.height);
            currentLevelUvShift = new Vector2(currentCameraDelta.x / levelWidth, currentCameraDelta.y / levelHeight);

            layerScanCounter--;
            if (layerScanCounter <= 0)
            {
                layerScanCounter = 20;
                ScanLayers();
                AttachCurrentLevelLayer(cam);
            }

            int levelUvTargets = CountModeTargets(LayerMode.LevelUv);
            Texture oilFallback = UpdateOilFallback(currentCameraDelta, levelWidth, levelHeight);

            // Preserve the exact v122 oil/grime proxy globally for unrelated shaders.
            // LevelColor/LevelHeat override _NoiseTex locally with originalNoise because their
            // synchronized LevelUv shift already moves every procedural sample at its own
            // native frequency; using the global proxy there would double-compensate grime.
            if (oilFallback != null)
                Shader.SetGlobalTexture("_NoiseTex", oilFallback);

            int globalsActive = 0;
            int globalMask = 0;
            for (int i = 0; i < globals.Length; i++)
            {
                if (globals[i].Update(currentCameraDelta, levelWidth, levelHeight))
                {
                    globalsActive++;
                    if (i < 31) globalMask |= (1 << i);
                }
                if (globals[i].name == "_NoiseTex2" && globals[i].original != null)
                    originalNoise2 = globals[i].original;
            }

            Vector4 roomSpriteRect = BuildRoomSpriteRect(cam, map, camera);
            int activeRenderers = 0;
            int activeFamilies = 0;
            for (int i = 0; i < families.Length; i++)
            {
                if (families[i].mode == LayerMode.LevelUv)
                    continue;

                int n = families[i].Update(
                    map,
                    currentCameraDelta,
                    roomSpriteRect,
                    originalNoise,
                    originalNoise2,
                    null,
                    Vector2.zero,
                    levelWidth,
                    levelHeight);
                activeRenderers += n;
                if (n > 0) activeFamilies++;
            }

            if (levelUvTargets > 0 && levelCompensatedReady)
            {
                activeRenderers += levelUvTargets;
                activeFamilies++;
            }

            diagCounter++;
            if (diagCounter >= 120)
            {
                diagCounter = 0;
                Plugin.Log.LogInfo(
                    "VoxelWorld: v136 EFFECT-UV cam=" + camera.x + "," + camera.y +
                    ", delta=" + currentCameraDelta.x + "," + currentCameraDelta.y +
                    ", uvShift=" + currentLevelUvShift.x + "," + currentLevelUvShift.y +
                    ", levelCompensated=" + levelCompensatedReady +
                    ", layers=" + lastLayerCount +
                    ", targeted=" + lastTargetLayerCount +
                    ", activeFamilies=" + activeFamilies + "/" + families.Length +
                    ", activeRenderers=" + activeRenderers +
                    ", globals=" + globalsActive + "/" + globals.Length +
                    ", globalNames=" + DescribeGlobalMask(globalMask) +
                    ", levelColorUvShiftApplied=" + (levelUvTargets > 0 && levelCompensatedReady) +
                    ", levelColorProceduralUvUnified=true" +
                    ", levelColorScreenRectCounterShift=true" +
                    ", levelColorNoiseMode=original-local" +
                    ", grime=" + Shader.GetGlobalFloat("_Grime") +
                    ", waterfallRoomSpace=true" +
                    ", waterLightRoomSpace=true" +
                    ", cloudsSpeed=" + Shader.GetGlobalFloat("_cloudsSpeed") +
                    ", cloudsSunlightGlobalShiftApplied=false" +
                    ", globalSpriteRectUntouched=true" +
                    ", fullRoomEffectAnchor=vwroom-world-origin");
            }
        }

        private static int CountModeTargets(LayerMode mode)
        {
            int count = 0;
            for (int i = 0; i < families.Length; i++)
                if (families[i].mode == mode)
                    count += families[i].targets.Count;
            return count;
        }

        private static string DescribeGlobalMask(int mask)
        {
            if (mask == 0) return "<none>";
            string result = string.Empty;
            for (int i = 0; i < globals.Length && i < 31; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                if (result.Length > 0) result += ",";
                result += globals[i].name;
            }
            return result.Length == 0 ? "<none>" : result;
        }

        /// <summary>
        /// Called by Rendering.VoxelCamera.OnPostRender AFTER the native D3D11 raymarch
        /// and LevelColor metadata row have been written into the current 1400x800 RT.
        /// This timing is essential: LevelColor/LevelHeat need the current frame, not the
        /// previous frame, when we build the inverse-shifted visible image.
        /// </summary>
        internal static void OnVoxelLevelRendered(Texture source)
        {
            // v136: this hook is active only for LevelColor/LevelHeat. Rendering.cs itself remains
            // byte-for-byte identical; the synchronized copy/property-block work stays here.
            // The matching local _spriteRect counter-shift is applied together with _MainTex_ST.
            if (CountModeTargets(LayerMode.LevelUv) == 0)
                return;

            if (!Preferences.Enabled || anchorRoom == null || source == null
                || source.width <= 0 || source.height <= 0)
                return;

            if (currentLevelSource != source || levelRepeat == null || levelCompensated == null
                || levelRepeat.width != source.width || levelRepeat.height != source.height)
            {
                DestroyTarget(ref levelRepeat);
                DestroyTarget(ref levelCompensated);
                currentLevelSource = source;
                levelRepeat = CreateTarget(source.width, source.height, source.filterMode,
                    "VoxelWorld v136 level repeat", TextureWrapMode.Repeat);
                levelCompensated = CreateTarget(source.width, source.height, source.filterMode,
                    "VoxelWorld v136 level UV compensated", TextureWrapMode.Repeat);
                levelCompensatedReady = false;
            }

            if (levelRepeat == null || levelCompensated == null)
                return;

            // C(u) = Level(u - shift). LevelColor receives i.uv' = i.uv + shift,
            // therefore C(i.uv') == Level(i.uv). The room image does not move, but every
            // procedural calculation using i.uv' now follows the continuous camera.
            Graphics.Blit(source, levelRepeat);
            Graphics.Blit(levelRepeat, levelCompensated, Vector2.one,
                new Vector2(-currentLevelUvShift.x, -currentLevelUvShift.y));

            // The top scanline is LevelColor metadata, not visible room pixels.
            // Never leave it wrapped/interpolated by the compensation blit.
            try
            {
                int copyWidth = Mathf.Min(source.width, levelCompensated.width);
                Graphics.CopyTexture(
                    source, 0, 0, 0, source.height - 1, copyWidth, 1,
                    levelCompensated, 0, 0, 0, levelCompensated.height - 1);
            }
            catch { }

            levelCompensatedReady = true;

            // Critical v135 timing fix: set BOTH the compensated texture and matching
            // _MainTex_ST now, in the voxel camera's OnPostRender, immediately before
            // Futile's main camera consumes the level. v127 set ST earlier in DrawUpdate,
            // which could pair one frame's ST with another frame's texture contents.
            for (int i = 0; i < families.Length; i++)
            {
                if (families[i].mode == LayerMode.LevelUv)
                    families[i].ApplyLevelUv(levelCompensated, currentLevelUvShift, originalNoise);
            }
        }

        private static void RestoreFamiliesOnly()
        {
            for (int i = 0; i < families.Length; i++)
                families[i].Restore();
            lastLayerCount = 0;
            lastTargetLayerCount = 0;
        }

        private static void RestoreAll()
        {
            // Restore globals first so layer property blocks can point back at vanilla values.
            if (originalNoise != null && (Shader.GetGlobalTexture("_NoiseTex") == oilShifted
                || Shader.GetGlobalTexture("_NoiseTex") == originalNoise))
                Shader.SetGlobalTexture("_NoiseTex", originalNoise);

            for (int i = 0; i < globals.Length; i++)
                globals[i].Restore();
            RestoreFamiliesOnly();

            anchorRoom = null;
            layerScanCounter = 0;
            currentCameraDelta = Vector2.zero;
            currentLevelUvShift = Vector2.zero;
            levelCompensatedReady = false;
            currentLevelSource = null;
            oilLastShift = new Vector2(float.NaN, float.NaN);
        }

        // Keep the known continuous-camera water geometry correction as a separate path.
        private static void InstallWaterScrollFix()
        {
            try
            {
                IL.Water.DrawSprites += Water_DrawSprites_IL;
                Plugin.Log.LogInfo("VoxelWorld: v136 Water.DrawSprites continuous-camera IL hook installed.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("VoxelWorld: v136 Water.DrawSprites IL hook unavailable: " + e.Message);
            }
        }

        private static void Water_DrawSprites_IL(ILContext il)
        {
            try
            {
                ILCursor cursor = new ILCursor(il);
                cursor.GotoNext(MoveType.After,
                    delegate(Instruction x) { return x.MatchLdcR4(-10f); });
                cursor.Emit(OpCodes.Ldarg, 2);
                cursor.Emit(OpCodes.Ldarg, 4);
                cursor.EmitDelegate<Func<float, RoomCamera, Vector2, float>>(AdjustWaterLowerEdgeY);

                cursor.GotoNext(MoveType.After,
                    delegate(Instruction x) { return x.MatchLdcR4(22f); },
                    delegate(Instruction x) { return x.MatchMul(); });
                cursor.Emit(OpCodes.Ldarg, 2);
                cursor.Emit(OpCodes.Ldarg, 4);
                cursor.EmitDelegate<Func<float, RoomCamera, Vector2, float>>(AdjustWaterLowerEdgeY);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("VoxelWorld: v136 Water.DrawSprites IL pattern failed: " + e.Message);
            }
        }

        private static float AdjustWaterLowerEdgeY(float localY, RoomCamera roomCamera, Vector2 cameraPos)
        {
            if (!IsNativeVoxelRoom(roomCamera) || roomCamera.room == null
                || roomCamera.room.cameraPositions == null || roomCamera.room.cameraPositions.Length == 0)
                return localY;

            float minY = roomCamera.room.cameraPositions[0].y;
            for (int i = 1; i < roomCamera.room.cameraPositions.Length; i++)
                minY = Mathf.Min(minY, roomCamera.room.cameraPositions[i].y);
            return localY + minY - cameraPos.y;
        }
    }
}
