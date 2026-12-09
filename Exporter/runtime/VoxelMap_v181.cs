using System;
using System.Threading;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RWCustom;
using UnityEngine;

namespace RainRpg.VoxelWorld
{
    internal unsafe class VoxelMap
    {
        private readonly object syncRoot = new object();
        public VoxelWorld.VoxelMapData* Data;

        private bool[] subchunks;
        private byte[] lightCookieData;
        private bool loadingVoxels;
        private readonly AutoResetEvent voxelsLoadedEvent = new AutoResetEvent(false);

        private static CachedChunk[] chunkCache;
        private static Dictionary<IntVector3, int> chunkCacheIndices = new Dictionary<IntVector3, int>();
        private static int cacheAge;
        private static int totalGetVoxels;

        private int xVoxels;
        private int yVoxels;
        private int zVoxels;
        private int xSubchunks;
        private int ySubchunks;
        private int zSubchunks;
        private IntVector2 displayOffset;
        // Exact pixel-space origin of the runtime LevelTexture atlas in room/world coordinates.
        // Camera positions can be non-tile-aligned (for example -160,-70), so
        // DisplayOffset alone cannot represent runtime capture placement precisely.
        private IntVector2 worldOriginPixels;

        // When no authored voxel file exists, v9 builds the voxel volume directly
        // from Rain World's encoded RoomCamera.levelTexture instead of extruding
        // collision tiles through all 30 depth layers.
        private bool runtimeBakeMode;
        private bool levelTextureGeometry;
        private bool authoredOriginalFormat;
        private readonly Dictionary<int, byte[]> runtimeChunks = new Dictionary<int, byte[]>();
        // Geometry capture is persisted to the v32 voxel cache. Texture capture is
        // rebuilt every game session because the encoded room atlas is a Unity texture.
        private readonly HashSet<int> capturedCameraPositions = new HashSet<int>();
        private readonly HashSet<int> capturedTextureCameraPositions = new HashSet<int>();
        private Color32[] runtimeLevelTexturePixels;
        private Texture2D runtimeLevelTexture;
        // v110 native input is a packed plane-grid texture. Logical plane 0 keeps the binary
        // Solid gate for diagnostics, plane 1 is the untouched visible LevelTexture, and
        // logical planes 2..9 pack the real 30-layer voxel volume (4 byte-valued Z cells per RGBA
        // texel). The ten logical planes live in a 3x4 physical grid to stay below D3D11's
        // texture-dimension limits in both wide and tall scrolling rooms.
        private Color32[] runtimeStructuralSupportPixels;
        // v153 REVAMP: appearance support for occupied voxels that are not the exact
        // authored front pixel. This is NOT a background/backdrop. It is sampled only
        // after the DDA has hit a real occupied voxel, so removing the flat room can
        // never expose palette-only grey faces again.
        private Color32[] runtimeVoxelAppearancePixels;

        // v167: tank-only verified authoring source-layer-3 VOLUME support for HI_B07.
        // This is deliberately separate from the compatibility volume so camera captures
        // cannot clear each other's layer-3 body. Plane 11 stores appearance only; it is
        // NEVER rendered as an independent surface.
        private Color32[] runtimeEditorLayer3AppearancePixels;
        // v181 VWROOM4: exact post-render Drizzle appearance for every depth Z=0..29.
        // Stored flat as [z * (xVoxels*yVoxels) + pixel]. Alpha==0 means Drizzle
        // did not contribute a pixel at that exact depth; native then falls back to legacy data.
        private Color32[] runtimeREXDepthAppearancePixels;
        private readonly Dictionary<int, byte> runtimeEditorLayer3Body = new Dictionary<int, byte>();

        private const int HiB07MaskWidth = 106;
        private const int HiB07MaskHeight = 35;
        private static readonly byte[] HiB07EditorLayer3Mask = Convert.FromBase64String(
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHBwAAAAAAAAAAAAAAHBwAAAAAAAAAAAAAADAwQEAAAAAAICDAwAADgeHAwAAAAAADg4AADgcHA4AAAAAADg4AADgMHA4AAAAAMDh4ACAg8PB4AAAAAAAh4MDAA4OB4cDAAAAABwODhw4OBwcDgAAAOBwODhw4OAAcDgAAACAw+HgwIGDA8DhAAAAHA6HgwMHDg4AgAMAAHA4HAYGHDg4AAAOAADA4XA4OHDg4AAAGAAAAIfD4ODAgAEDAOAAAAAcDoeDAwcODgCAAwAAMDgcDg4cODgAAA4AAMDhcDg4cODgAAA4AAAAh8Ph4MCBgwMA4AAAABwOh4MDBw4OAIADAABwOBwODhw4OAAADgAAwOFwODhw4OAAADgAAACHw+HgwIGDAwAAAAAAAA6HgwMHDg4AAAAAAAA4HA4OHAAAAAAAAAAA4AA4AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");

        private Color32[] runtimeNativePackedPixels;
        private Texture2D runtimeNativePackedTexture;
        private int generation;
        private int projectionCameraPosition = -1;
        private int lastPackedVoxelCount;
        private bool externalExportFormat;
        private int externalExportVersion;

        public readonly Room room;

        public string FilePath { get; private set; }
        public bool UsesLevelTextureBake { get { return runtimeBakeMode && !externalExportFormat; } }
        public bool UsesLevelTextureGeometry { get { return levelTextureGeometry; } }
        public bool UsesAuthoredOriginalVoxels { get { return authoredOriginalFormat; } }
        public int Generation { get { return generation; } }
        public int ProjectionCameraPosition { get { return projectionCameraPosition; } }

        public int FindNearestProjectionCamera(Vector2 camPos)
        {
            if (room.cameraPositions == null || room.cameraPositions.Length == 0)
                return -1;

            int best = 0;
            float bestDistance = float.PositiveInfinity;
            for (int i = 0; i < room.cameraPositions.Length; i++)
            {
                float d = Vector2.SqrMagnitude(room.cameraPositions[i] - camPos);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }
            return best;
        }

        public void SetProjectionCameraPosition(int cameraPosition)
        {
            if (room.cameraPositions == null || room.cameraPositions.Length == 0)
                cameraPosition = -1;
            else
                cameraPosition = Mathf.Clamp(cameraPosition, 0, room.cameraPositions.Length - 1);

            if (projectionCameraPosition == cameraPosition)
                return;

            // v32: this value is only the currently selected SOURCE camera for
            // deciding whether the stitched LevelTexture atlas already contains
            // the current screen. It is no longer a geometry anchor and therefore
            // must not invalidate/rebuild every voxel chunk when CameraScroll crosses
            // the midpoint between two authored camera positions.
            projectionCameraPosition = cameraPosition;
            Plugin.Log.LogInfo(
                "VoxelWorld: v32 source camera=" + projectionCameraPosition +
                ", geometryAnchorCamera=0, generation=" + generation);
        }

        public Vector2 GetActiveProjectionAnchorLocal()
        {
            const float halfWidth = 700f;
            const float halfHeight = 400f;

            if (room.cameraPositions == null || room.cameraPositions.Length == 0)
                return new Vector2(xVoxels * 0.5f, yVoxels * 0.5f);

            // v32 keeps ONE stable world-space projection reference for the entire
            // room. v17 rebuilt all chunk vertices around camera 0, then camera 1,
            // then camera 2. That caused the visible left/right "snap" whenever the
            // nearest authored camera changed.
            Vector2 cameraPos = room.cameraPositions[0];
            float anchorX = cameraPos.x + halfWidth - worldOriginPixels.x;
            float anchorY = yVoxels - (cameraPos.y - worldOriginPixels.y) - halfHeight;
            return new Vector2(anchorX, anchorY);
        }

        public int CapturedCameraPositionCount { get { return capturedTextureCameraPositions.Count; } }
        public Texture2D LevelTextureAtlas { get { return runtimeLevelTexture; } }
        public bool HasLevelTextureAtlas { get { return runtimeLevelTexture != null; } }
        public Texture2D NativeLevelTextureAtlas { get { return runtimeNativePackedTexture != null ? runtimeNativePackedTexture : runtimeLevelTexture; } }
        public int NativeAtlasWorldWidth { get { return xVoxels; } }
        public int NativeAtlasWorldHeight { get { return yVoxels; } }

        // Returns the original encoded Rain World LevelTexture pixel in atlas-local
        // coordinates. v32 uses the atlas only as metadata when constructing side-wall
        // colours; the room artwork itself is never stretched onto the walls.
        public Color32 GetEncodedLevelPixelLocal(int mapLocalX, int mapLocalY)
        {
            if (runtimeLevelTexturePixels == null
                || mapLocalX < 0 || mapLocalY < 0
                || mapLocalX >= xVoxels || mapLocalY >= yVoxels)
                return new Color32(255, 255, 255, 255);

            return runtimeLevelTexturePixels[mapLocalX + mapLocalY * xVoxels];
        }

        public bool IsCameraPositionCaptured(int cameraPosition)
        {
            lock (syncRoot)
                return capturedTextureCameraPositions.Contains(cameraPosition);
        }

        public void GetVoxels(byte[] buffer, int chunkX, int chunkY, out int width, out int height, out int depth)
        {
            WaitForVoxels();
            CheckValid();

            if (runtimeBakeMode)
            {
                lock (syncRoot)
                {
                    GetChunkDimensions(chunkX, chunkY, out width, out height, out depth);
                    int rawSize = width * height * depth;
                    Array.Clear(buffer, 0, Math.Min(buffer.Length, rawSize));

                    byte[] raw;
                    int chunkIndex = chunkX + chunkY * XChunks;
                    if (runtimeChunks.TryGetValue(chunkIndex, out raw))
                        Buffer.BlockCopy(raw, 0, buffer, 0, Math.Min(raw.Length, buffer.Length));
                }
                return;
            }

            int chunkIdx = chunkX + chunkY * XChunks;
            DecompressChunk(
                Data->LZ4Chunks[chunkIdx], Data->LZ4ChunkLengths[chunkIdx],
                buffer,
                xVoxels, yVoxels,
                chunkX, chunkY,
                out width, out height, out depth);
        }

        public void GetVoxels(byte* buffer, int chunkX, int chunkY, out int width, out int height, out int depth)
        {
            WaitForVoxels();
            CheckValid();

            if (runtimeBakeMode)
            {
                byte[] managed = new byte[Preferences.chunkSize * Preferences.chunkSize * 30];
                GetVoxels(managed, chunkX, chunkY, out width, out height, out depth);
                int rawSize = width * height * depth;
                fixed (byte* src = managed)
                    VoxelWorld.VoxelMapMemcpy(buffer, src, (uint)rawSize);
                return;
            }

            int chunkIdx = chunkX + chunkY * XChunks;
            DecompressChunk(
                Data->LZ4Chunks[chunkIdx], Data->LZ4ChunkLengths[chunkIdx],
                buffer,
                xVoxels, yVoxels,
                chunkX, chunkY,
                out width, out height, out depth);
        }

        public byte[] GetVoxelsCached(int chunkX, int chunkY, out int width, out int height, out int depth)
        {
            totalGetVoxels++;

            if (chunkCache == null || chunkCache.Length != Preferences.maxCachedChunks)
            {
                chunkCache = new CachedChunk[Preferences.maxCachedChunks];
                chunkCacheIndices.Clear();
            }

            IntVector3 key = new IntVector3(chunkX, chunkY, room.abstractRoom.index);
            int index;
            if (!chunkCacheIndices.TryGetValue(key, out index))
            {
                index = 0;
                for (int i = 1; i < chunkCache.Length; i++)
                {
                    if (chunkCache[i].age < chunkCache[index].age)
                        index = i;
                }

                IntVector3 oldKey = chunkCache[index].pos;
                chunkCacheIndices.Remove(chunkCache[index].pos);
                chunkCacheIndices[key] = index;

                byte[] buffer = chunkCache[index].data ?? new byte[Preferences.chunkSize * Preferences.chunkSize * 30];
                GetVoxels(buffer, chunkX, chunkY, out width, out height, out depth);
                chunkCache[index] = new CachedChunk(key, buffer, width, height, depth);
            }
            else
            {
                width = chunkCache[index].width;
                height = chunkCache[index].height;
                depth = chunkCache[index].depth;
            }

            if (chunkCache[index].age != cacheAge || cacheAge == 0)
                chunkCache[index].age = ++cacheAge;

            return chunkCache[index].data;
        }

        public int XVoxels
        {
            get { WaitForVoxels(); return xVoxels; }
        }

        public int YVoxels
        {
            get { WaitForVoxels(); return yVoxels; }
        }

        public int ZVoxels
        {
            get { WaitForVoxels(); return zVoxels; }
        }

        public int XChunks { get { return (XVoxels + Preferences.chunkSize - 1) / Preferences.chunkSize; } }
        public int YChunks { get { return (YVoxels + Preferences.chunkSize - 1) / Preferences.chunkSize; } }

        public IntVector2 DisplayOffset
        {
            get { WaitForVoxels(); return displayOffset; }
        }

        public IntVector2 WorldOriginPixels
        {
            get { WaitForVoxels(); return worldOriginPixels; }
        }

        public bool HasVoxelMap
        {
            get
            {
                // v181: external VWROOMs must never become visible to Rendering while
                // their managed chunks/appearance planes are still being loaded.
                // Source authored volumes keep their historical loading behavior.
                if (externalExportFormat)
                    return !loadingVoxels && runtimeChunks.Count > 0;
                return loadingVoxels || (Data != null && (Data->LZ4Chunks != null || runtimeChunks.Count > 0));
            }
        }

        public bool[] Subchunks
        {
            get { WaitForVoxels(); return subchunks; }
        }

        public int XSubchunks
        {
            get { WaitForVoxels(); return xSubchunks; }
        }

        public int YSubchunks
        {
            get { WaitForVoxels(); return ySubchunks; }
        }

        public int ZSubchunks
        {
            get { WaitForVoxels(); return zSubchunks; }
        }

        public byte[] LightCookieData
        {
            get { WaitForVoxels(); return lightCookieData; }
        }

        public VoxelMap(Room room)
        {
            Debug.Log("Created voxel map: " + room.abstractRoom.name);

            this.room = room;
            string roomName = room.abstractRoom.name;

            // v181 SELF-WAIT-DEADLOCK-FIX-LOAD: do not allocate the legacy native VoxelMapData
            // for VWROOM2 exports. That pointer belongs to the old LZ4 _Voxels.vx1.gz path;
            // VWROOM2 already contains raw managed chunks and can be validated without any
            // unsafe/native writes. Legacy native allocation is deferred until/if we actually
            // select an source _Voxels.vx1.gz file.
            Data = null;

            // v176: externally exported rooms are authoritative. The exporter writes both
            // the 30-layer volume and the encoded appearance planes, so no RoomCamera PNG
            // capture/bake is performed in-game for these rooms.
            string externalPath = VoxelWorld.GetRoomFilePath(roomName, "_VoxelWorld.vwroom.gz");
            string authoredPath = VoxelWorld.GetRoomFilePath(roomName, "_Voxels.vx1.gz");

            if (File.Exists(externalPath))
            {
                FilePath = externalPath;
                externalExportFormat = true;
                authoredOriginalFormat = false;
                levelTextureGeometry = false;
                // v181 SELF-WAIT-DEADLOCK-FIX-LOAD: parse synchronously and 100% in managed
                // memory. No VoxelMapData pointer is allocated/touched for VWROOM2.
                runtimeBakeMode = true;
                loadingVoxels = true;
                Plugin.Log.LogInfo(
                    "VoxelWorld: v181 external load BEGIN room=" + roomName +
                    ", path=" + FilePath +
                    ", bytes=" + new FileInfo(FilePath).Length);
                try
                {
                    lock (syncRoot)
                    {
                        using (FileStream fs = File.OpenRead(FilePath))
                            LoadExternalExport(fs);
                    }
                    Plugin.Log.LogInfo(
                        "VoxelWorld: v181 external load READY room=" + roomName +
                        ", size=" + xVoxels + "x" + yVoxels + "x" + zVoxels +
                        ", chunks=" + runtimeChunks.Count +
                        ", loading=false");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError("VoxelWorld: v181 external load FAILED room=" + roomName + ": " + e);
                    runtimeChunks.Clear();
                    externalExportFormat = false;
                    runtimeBakeMode = false;
                    levelTextureGeometry = false;
                    loadingVoxels = false;
                }
                finally
                {
                    loadingVoxels = false;
                    voxelsLoadedEvent.Set();
                }
                return;
            }

            // Keep compatibility with genuine source authored volumes. They are already
            // external assets and likewise do not need the RainRpg in-game compatibility bake.
            if (File.Exists(authoredPath))
            {
                IntPtr namePtr = Marshal.StringToHGlobalUni(roomName);
                Data = VoxelWorld.VoxelMapAllocate(namePtr);
                Marshal.FreeHGlobal(namePtr);
                if (Data == null)
                    throw new InvalidOperationException("VoxelMapAllocate failed for source authored volume " + roomName);

                FilePath = authoredPath;
                externalExportFormat = false;
                authoredOriginalFormat = true;
                levelTextureGeometry = false;
                runtimeBakeMode = false;
                loadingVoxels = true;
                ThreadPool.QueueUserWorkItem(state =>
                {
                    lock (syncRoot)
                    {
                        CheckValid();
                        try
                        {
                            using (FileStream fs = File.OpenRead(FilePath))
                                LoadVoxels(fs, true);
                            VoxelWorld.LogThreaded("v181 loaded source authored voxel volume: " + FilePath);
                        }
                        catch (Exception e)
                        {
                            VoxelWorld.LogThreaded(new Exception("v181 failed to load source voxel volume!", e));
                            loadingVoxels = false;
                            if (Data != null)
                                Data->VoxelsLoaded = 1;
                        }
                    }
                    voxelsLoadedEvent.Set();
                }, null);
                return;
            }

            // External-only mode: do NOT generate a compatibility voxel map from the live
            // LevelTexture. Rooms without an exported file remain normal 2D Rain World rooms.
            FilePath = externalPath;
            externalExportFormat = false;
            authoredOriginalFormat = false;
            levelTextureGeometry = false;
            runtimeBakeMode = false;
            loadingVoxels = false;
            VoxelWorld.LogThreaded(
                "v181 no external export for " + roomName +
                "; voxel rendering disabled for this room. Expected: " + externalPath);
        }

        private void LoadExternalExport(Stream stream)
        {
            Plugin.Log.LogInfo("VoxelWorld: v181 VWROOM stage=OPEN-GZIP");
            using (GZipStream gz = new GZipStream(stream, CompressionMode.Decompress))
            using (BinaryReader br = new BinaryReader(gz))
            {
                byte[] magic = br.ReadBytes(8);
                if (magic.Length != 8
                    || magic[0] != (byte)'V' || magic[1] != (byte)'W'
                    || magic[2] != (byte)'R' || magic[3] != (byte)'O'
                    || magic[4] != (byte)'O' || magic[5] != (byte)'M'
                    || (magic[6] != (byte)'2' && magic[6] != (byte)'3' && magic[6] != (byte)'4') || magic[7] != 0)
                    throw new InvalidDataException("Not a VWROOM2/3/4 export");

                Plugin.Log.LogInfo("VoxelWorld: v181 VWROOM stage=MAGIC-OK magicVersion=" + (char)magic[6]);
                int version = br.ReadInt32();
                if (version != 2 && version != 3 && version != 4)
                    throw new InvalidDataException("Unsupported VWROOM version " + version);
                if ((version == 4 && magic[6] != (byte)'4')
                    || (version == 3 && magic[6] != (byte)'3')
                    || (version == 2 && magic[6] != (byte)'2'))
                    throw new InvalidDataException("VWROOM magic/version mismatch");
                externalExportVersion = version;

                xVoxels = br.ReadInt32();
                yVoxels = br.ReadInt32();
                zVoxels = br.ReadInt32();
                worldOriginPixels = new IntVector2(br.ReadInt32(), br.ReadInt32());
                displayOffset = new IntVector2(br.ReadInt16(), br.ReadInt16());
                int exportedChunkSize = br.ReadInt32();
                int chunkCount = br.ReadInt32();

                if (xVoxels <= 0 || yVoxels <= 0 || zVoxels != 30)
                    throw new InvalidDataException("Invalid VWROOM dimensions");
                // v181 native input is a 6x7 plane grid (42 logical planes). D3D11 FL11
                // commonly caps a 2D texture at 16384x16384; fail before Unity allocates it.
                if ((long)xVoxels * 6L > 16384L || (long)yVoxels * 7L > 16384L)
                    throw new InvalidDataException(
                        "VWROOM too large for native 6x7 atlas: " + xVoxels + "x" + yVoxels);
                if (exportedChunkSize != Preferences.chunkSize)
                    throw new InvalidDataException("VWROOM chunk size " + exportedChunkSize + " != mod chunk size " + Preferences.chunkSize);
                int expectedChunkCount =
                    ((xVoxels + Preferences.chunkSize - 1) / Preferences.chunkSize) *
                    ((yVoxels + Preferences.chunkSize - 1) / Preferences.chunkSize);
                if (chunkCount != expectedChunkCount)
                    throw new InvalidDataException("VWROOM chunk count " + chunkCount + " != expected " + expectedChunkCount);

                Plugin.Log.LogInfo(
                    "VoxelWorld: v181 VWROOM stage=HEADER-OK size=" + xVoxels + "x" + yVoxels + "x" + zVoxels +
                    ", chunkSize=" + exportedChunkSize + ", chunks=" + chunkCount);

                int scSize = Preferences.subchunkSize;
                xSubchunks = (xVoxels + scSize - 1) / scSize;
                ySubchunks = (yVoxels + scSize - 1) / scSize;
                zSubchunks = (zVoxels + scSize - 1) / scSize;
                subchunks = new bool[xSubchunks * ySubchunks * zSubchunks];

                int pixelCount = checked(xVoxels * yVoxels);
                runtimeLevelTexturePixels = new Color32[pixelCount];
                runtimeStructuralSupportPixels = new Color32[pixelCount];
                runtimeVoxelAppearancePixels = new Color32[pixelCount];
                runtimeEditorLayer3AppearancePixels = new Color32[pixelCount];
                runtimeREXDepthAppearancePixels = version >= 4 ? new Color32[checked(pixelCount * 30)] : null;
                Color32 white = new Color32(255, 255, 255, 255);
                for (int i = 0; i < pixelCount; i++)
                {
                    runtimeLevelTexturePixels[i] = white;
                    runtimeStructuralSupportPixels[i] = white;
                    runtimeVoxelAppearancePixels[i] = white;
                    runtimeEditorLayer3AppearancePixels[i] = white;
                }

                Plugin.Log.LogInfo(
                    "VoxelWorld: v181 VWROOM stage=ARRAYS-OK pixels=" + pixelCount +
                    ", subchunks=" + subchunks.Length);

                runtimeChunks.Clear();
                int xChunks = (xVoxels + Preferences.chunkSize - 1) / Preferences.chunkSize;
                for (int n = 0; n < chunkCount; n++)
                {
                    int chunkIndex = br.ReadInt32();
                    int chunkW = br.ReadUInt16();
                    int chunkH = br.ReadUInt16();
                    int expectedW = Math.Min(Preferences.chunkSize, xVoxels - (chunkIndex % xChunks) * Preferences.chunkSize);
                    int expectedH = Math.Min(Preferences.chunkSize, yVoxels - (chunkIndex / xChunks) * Preferences.chunkSize);
                    if (chunkIndex < 0 || chunkIndex >= chunkCount || chunkW != expectedW || chunkH != expectedH)
                        throw new InvalidDataException("Bad VWROOM chunk " + chunkIndex);
                    if (runtimeChunks.ContainsKey(chunkIndex))
                        throw new InvalidDataException("Duplicate VWROOM chunk " + chunkIndex);

                    int volumeLength = br.ReadInt32();
                    int expectedVolumeLength = checked(chunkW * chunkH * 30);
                    if (volumeLength != expectedVolumeLength)
                        throw new InvalidDataException("Bad volume length in chunk " + chunkIndex);
                    byte[] raw = br.ReadBytes(volumeLength);
                    if (raw.Length != volumeLength)
                        throw new EndOfStreamException();
                    runtimeChunks[chunkIndex] = raw;

                    CopyExternalRgbaChunk(br, runtimeLevelTexturePixels, chunkIndex, chunkW, chunkH, xChunks);
                    if (version >= 4)
                    {
                        // VWROOM4 stores the exact Drizzle post-render depth-layer image contribution for
                        // every Z. No prop/tile/material category is reconstructed here.
                        for (int z = 0; z < 30; z++)
                            CopyExternalRgbaChunkAtDepth(br, runtimeREXDepthAppearancePixels, z, pixelCount,
                                chunkIndex, chunkW, chunkH, xChunks);
                    }
                    else
                    {
                        // VWROOM3 stores one hidden-geometry appearance plane per editor layer:
                        // plane0=L1 (Z0-9), plane10=L2 (Z10-19), plane11=L3 (Z20-29).
                        // VWROOM2 stored structural-mask + one generic appearance plane.
                        CopyExternalRgbaChunk(br, runtimeStructuralSupportPixels, chunkIndex, chunkW, chunkH, xChunks);
                        CopyExternalRgbaChunk(br, runtimeVoxelAppearancePixels, chunkIndex, chunkW, chunkH, xChunks);
                        if (version >= 3)
                            CopyExternalRgbaChunk(br, runtimeEditorLayer3AppearancePixels, chunkIndex, chunkW, chunkH, xChunks);
                    }

                    if (n == 0 || ((n + 1) % 16) == 0 || n + 1 == chunkCount)
                        Plugin.Log.LogInfo(
                            "VoxelWorld: v181 VWROOM stage=CHUNKS read=" + (n + 1) + "/" + chunkCount +
                            ", last=" + chunkIndex + " " + chunkW + "x" + chunkH);
                }

                if (version == 2)
                {
                    // Make old VWROOM2 files compatible with the v181 layer-selecting shader.
                    // Their single generic appearance is copied to all three layer slots.
                    Array.Copy(runtimeVoxelAppearancePixels, runtimeStructuralSupportPixels, runtimeVoxelAppearancePixels.Length);
                    Array.Copy(runtimeVoxelAppearancePixels, runtimeEditorLayer3AppearancePixels, runtimeVoxelAppearancePixels.Length);
                }

                Plugin.Log.LogInfo("VoxelWorld: v181 VWROOM stage=CHUNKS-OK appearanceMode=" +
                    (version == 4 ? "drizzle-exact-30-depth" : (version == 3 ? "three-editor-layers" : "v2-generic-compat")) + ", rebuilding-subchunks");
                for (int chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
                {
                    if (runtimeChunks.ContainsKey(chunkIndex))
                        RebuildSubchunksForRuntimeChunk(chunkIndex);

                    if (chunkIndex == 0 || ((chunkIndex + 1) % 16) == 0 || chunkIndex + 1 == chunkCount)
                        Plugin.Log.LogInfo(
                            "VoxelWorld: v181 VWROOM stage=SUBCHUNKS rebuilt=" + (chunkIndex + 1) + "/" + chunkCount);
                }

                Plugin.Log.LogInfo("VoxelWorld: v181 VWROOM stage=SUBCHUNKS-OK");
                loadingVoxels = false;

                VoxelWorld.LogThreaded(
                    "v181 VWROOM ready size=" + xVoxels + "x" + yVoxels + "x" + zVoxels +
                    ", origin=" + worldOriginPixels.x + "," + worldOriginPixels.y +
                    ", chunks=" + runtimeChunks.Count +
                    ", vwroomVersion=" + externalExportVersion +
                    ", externalOnly=true, inGameBake=false");
            }
        }

        private void CopyExternalRgbaChunk(BinaryReader br, Color32[] target, int chunkIndex, int chunkW, int chunkH, int xChunks)
        {
            int rgbaLength = br.ReadInt32();
            int expected = checked(chunkW * chunkH * 4);
            if (rgbaLength != expected)
                throw new InvalidDataException("Bad RGBA plane length in chunk " + chunkIndex);
            byte[] rgba = br.ReadBytes(rgbaLength);
            if (rgba.Length != rgbaLength)
                throw new EndOfStreamException();

            int chunkX = chunkIndex % xChunks;
            int chunkY = chunkIndex / xChunks;
            int originX = chunkX * Preferences.chunkSize;
            int originY = chunkY * Preferences.chunkSize;
            int src = 0;
            for (int y = 0; y < chunkH; y++)
            {
                int dst = originX + (originY + y) * xVoxels;
                for (int x = 0; x < chunkW; x++)
                {
                    target[dst + x] = new Color32(rgba[src], rgba[src + 1], rgba[src + 2], rgba[src + 3]);
                    src += 4;
                }
            }
        }

        private void CopyExternalRgbaChunkAtDepth(BinaryReader br, Color32[] target, int depth, int pixelCount,
            int chunkIndex, int chunkW, int chunkH, int xChunks)
        {
            if (target == null || depth < 0 || depth >= 30)
                throw new InvalidDataException("VWROOM4 depth target unavailable: " + depth);

            int rgbaLength = br.ReadInt32();
            int expected = checked(chunkW * chunkH * 4);
            if (rgbaLength != expected)
                throw new InvalidDataException("Bad VWROOM4 depth RGBA length in chunk " + chunkIndex + " z=" + depth);
            byte[] rgba = br.ReadBytes(rgbaLength);
            if (rgba.Length != rgbaLength)
                throw new EndOfStreamException();

            int chunkX = chunkIndex % xChunks;
            int chunkY = chunkIndex / xChunks;
            int originX = chunkX * Preferences.chunkSize;
            int originY = chunkY * Preferences.chunkSize;
            int depthBase = checked(depth * pixelCount);
            int src = 0;
            for (int y = 0; y < chunkH; y++)
            {
                int dst = depthBase + originX + (originY + y) * xVoxels;
                for (int x = 0; x < chunkW; x++)
                {
                    target[dst + x] = new Color32(rgba[src], rgba[src + 1], rgba[src + 2], rgba[src + 3]);
                    src += 4;
                }
            }
        }

        private void WaitForVoxels()
        {
            if (!loadingVoxels)
                return;

            voxelsLoadedEvent.WaitOne();
        }

        private void LoadVoxels(Stream stream, bool originalFormat)
        {
            VoxelWorld.LogThreaded("LoadVoxels started");
            CheckValid();

            bool[] outSubchunks = null;
            try
            {
                VoxelWorld.LogThreaded("Creating GZipStream");
                using (GZipStream gz = new GZipStream(stream, CompressionMode.Decompress))
                using (BinaryReader br = new BinaryReader(gz))
                {
                    VoxelWorld.LogThreaded("Reading header");
                    int width = xVoxels = br.ReadUInt16();
                    int height = yVoxels = br.ReadUInt16();
                    int depth = zVoxels = br.ReadUInt16();

                    int xChunks = (width + Preferences.chunkSize - 1) / Preferences.chunkSize;
                    int yChunks = (height + Preferences.chunkSize - 1) / Preferences.chunkSize;

                    VoxelWorld.LogThreaded("Loading " + width + "x" + height + "x" + depth + " voxel map...");

                    displayOffset = new IntVector2(
                        br.ReadInt16(),
                        br.ReadInt16()
                    );

                    if (originalFormat)
                    {
                        // This is the exact source file layout: after DisplayOffset the
                        // chunk stream starts immediately. Source places the voxel volume
                        // in room space using DisplayOffset * 20 pixels.
                        worldOriginPixels = new IntVector2(displayOffset.x * 20, displayOffset.y * 20);
                    }
                    else
                    {
                        // RainRpg compatibility caches additionally store an exact pixel-space
                        // world origin because 1.11.8 authored cameras need not be tile aligned.
                        worldOriginPixels = new IntVector2(br.ReadInt32(), br.ReadInt32());
                    }

                    int scSize = Preferences.subchunkSize;

                    int scsWidth = xSubchunks = (width + scSize - 1) / scSize;
                    int scsHeight = ySubchunks = (height + scSize - 1) / scSize;
                    int scsDepth = zSubchunks = (depth + scSize - 1) / scSize;

                    int countChunks = xChunks * yChunks;
                    Data->CountLZ4Chunks = countChunks;
                    Data->XVoxels = xVoxels;
                    Data->YVoxels = yVoxels;
                    VoxelWorld.VoxelMapInit(Data);

                    outSubchunks = new bool[scsWidth * scsHeight * scsDepth];

                    byte[] rawChunk = new byte[Preferences.chunkSize * Preferences.chunkSize * 30];
                    for (int chunkI = 0; chunkI < countChunks; chunkI++)
                    {
                        if (chunkI % 10 == 0)
                            VoxelWorld.LogThreaded("Loading chunk " + chunkI + " / " + countChunks);
                        int chunkX = chunkI % xChunks;
                        int chunkY = chunkI / xChunks;

                        try
                        {
                            int len = br.Read7BitEncodedInt();
                            VoxelWorld.VoxelMapAllocChunk(Data, chunkI, len);
                            byte[] readBuf = new byte[len];
                            br.Read(readBuf, 0, len);

                            fixed (byte* src = readBuf)
                            {
                                VoxelWorld.VoxelMapMemcpy(Data->LZ4Chunks[chunkI], src, (uint)len);
                            }

                            int chunkW, chunkH, chunkD;
                            DecompressChunk(
                                Data->LZ4Chunks[chunkI], Data->LZ4ChunkLengths[chunkI],
                                rawChunk,
                                width, height,
                                chunkX, chunkY,
                                out chunkW, out chunkH, out chunkD);

                            // v110: keep a managed copy of the real 30-layer chunk even when
                            // geometry came from cache. The native packed-volume atlas is built
                            // from these bytes after the live LevelTexture is captured.
                            int runtimeRawLength = chunkW * chunkH * chunkD;
                            byte[] runtimeRaw = new byte[runtimeRawLength];
                            Buffer.BlockCopy(rawChunk, 0, runtimeRaw, 0, runtimeRawLength);
                            runtimeChunks[chunkI] = runtimeRaw;

                            int originX = chunkX * Preferences.chunkSize;
                            int originY = chunkY * Preferences.chunkSize;
                            int i = 0;
                            for (int z = 0; z < chunkD; z++)
                            {
                                int scZOffset = z / scSize * scsWidth * scsHeight;
                                for (int y = 0; y < chunkH; y++)
                                {
                                    int scYOffset = (y + originY) / scSize * scsWidth;
                                    for (int x = 0; x < chunkW; x++)
                                    {
                                        if (rawChunk[i++] != 0)
                                            outSubchunks[(x + originX) / scSize + scYOffset + scZOffset] = true;
                                    }
                                }
                            }
                        }
                        catch (Exception e)
                        {
                            VoxelWorld.LogThreaded("Error loading chunk " + chunkI + ": " + e);
                        }
                    }

                    try
                    {
                        int imgLen = br.Read7BitEncodedInt();
                        if (imgLen > 0)
                        {
                            byte[] imgData = new byte[imgLen];
                            br.Read(imgData, 0, imgLen);
                            lightCookieData = imgData;
                        }
                    }
                    catch (Exception e)
                    {
                        VoxelWorld.LogThreaded("Couldn't find light image: " + e);
                    }

                    int full = 0;
                    int empty = 0;
                    for (int i = 0; i < outSubchunks.Length; i++)
                    {
                        if (outSubchunks[i]) full++;
                        else empty++;
                    }
                    VoxelWorld.LogThreaded("Loaded: " + full + " full subchunks, " + empty + " empty subchunks");

                    VoxelWorld.LogThreaded("Successfully loaded voxel map: " + room.abstractRoom.name);
                }
            }
            catch (System.IO.IsolatedStorage.IsolatedStorageException) { }
            catch (Exception e)
            {
                VoxelWorld.LogThreaded(new Exception("Failed to get voxel map!", e));
                Unload();
                subchunks = null;
                xVoxels = 0;
                yVoxels = 0;
                zVoxels = 0;
                xSubchunks = 0;
                ySubchunks = 0;
                zSubchunks = 0;
            }

            if (loadingVoxels)
            {
                loadingVoxels = false;
                subchunks = outSubchunks;

                if (Data != null)
                    Data->VoxelsLoaded = 1;
                VoxelWorld.LogThreaded("LoadVoxels completed");
            }
        }

        private static void DecompressChunk(
            byte* lz4Data, int lz4DataLength,
            byte* buffer,
            int width, int height,
            int chunkX, int chunkY,
            out int outWidth, out int outHeight, out int outDepth)
        {
            outWidth = Math.Min(width - chunkX * Preferences.chunkSize, Preferences.chunkSize);
            outHeight = Math.Min(height - chunkY * Preferences.chunkSize, Preferences.chunkSize);
            outDepth = 30;

            VoxelWorld.LZ4Decompress(lz4Data, buffer, lz4DataLength, outWidth * outHeight * outDepth);
        }

        private static void DecompressChunk(
            byte* lz4Data, int lz4DataLength,
            byte[] buffer,
            int width, int height,
            int chunkX, int chunkY,
            out int outWidth, out int outHeight, out int outDepth)
        {
            fixed (byte* bufPtr = buffer)
            {
                DecompressChunk(lz4Data, lz4DataLength, bufPtr, width, height, chunkX, chunkY, out outWidth, out outHeight, out outDepth);
            }
        }

        private void GetChunkDimensions(int chunkX, int chunkY, out int width, out int height, out int depth)
        {
            width = Math.Min(xVoxels - chunkX * Preferences.chunkSize, Preferences.chunkSize);
            height = Math.Min(yVoxels - chunkY * Preferences.chunkSize, Preferences.chunkSize);
            depth = 30;
            if (width < 0) width = 0;
            if (height < 0) height = 0;
        }

        private byte[] GetOrCreateRuntimeChunk(int chunkX, int chunkY)
        {
            int width, height, depth;
            GetChunkDimensions(chunkX, chunkY, out width, out height, out depth);
            int chunkIndex = chunkX + chunkY * XChunks;

            byte[] raw;
            if (!runtimeChunks.TryGetValue(chunkIndex, out raw))
            {
                raw = new byte[width * height * depth];
                runtimeChunks[chunkIndex] = raw;
            }
            return raw;
        }

        /// <summary>
        /// Decodes one of Rain World's raw level textures into the real 30-layer
        /// voxel volume. The red channel stores palette + depth, green stores
        /// effect/flags and blue stores effect intensity.
        /// </summary>

        private bool IsOfficialEditorLayer3Tile(int tileX, int tileY)
        {
            if (room == null || room.abstractRoom == null
                || !string.Equals(room.abstractRoom.name, "HI_B07", StringComparison.OrdinalIgnoreCase))
                return false;
            if (tileX < 0 || tileY < 0 || tileX >= HiB07MaskWidth || tileY >= HiB07MaskHeight)
                return false;
            int bit = tileX + tileY * HiB07MaskWidth;
            return (HiB07EditorLayer3Mask[bit >> 3] & (1 << (bit & 7))) != 0;
        }

        private bool IsLayer3OwnerCamera(int tileX, int tileY, int cameraPosition)
        {
            if (room == null || room.cameraPositions == null || room.cameraPositions.Length == 0)
                return true;
            float wx = tileX * 20f + 10f;
            float wy = tileY * 20f + 10f;
            int best = 0;
            float bestDistance = float.PositiveInfinity;
            for (int i = 0; i < room.cameraPositions.Length; i++)
            {
                Vector2 center = room.cameraPositions[i] + new Vector2(700f, 400f);
                float dx = wx - center.x;
                float dy = wy - center.y;
                float dist = dx * dx + dy * dy;
                if (dist < bestDistance)
                {
                    bestDistance = dist;
                    best = i;
                }
            }
            return cameraPosition == best;
        }

        private int EditorLayer3BodyKey(int x, int y, int z)
        {
            return x + y * xVoxels + z * xVoxels * yVoxels;
        }

        private void AddEditorLayer3BodyColumn(
            int worldX, int worldY, int surfaceDepth, byte surfaceVoxel, Color32 encoded,
            int cameraPosition, int absoluteWorldX, int absoluteWorldY,
            bool structuralPixel, out int addedVoxels)
        {
            addedVoxels = 0;
            if (structuralPixel || (encoded.g & 8) != 0)
                return;

            int tileX = Mathf.FloorToInt(absoluteWorldX / 20f);
            int tileY = Mathf.FloorToInt(absoluteWorldY / 20f);
            if (!IsOfficialEditorLayer3Tile(tileX, tileY)
                || !IsLayer3OwnerCamera(tileX, tileY, cameraPosition))
                return;

            if (surfaceDepth < 0 || surfaceDepth >= 30 || (surfaceVoxel & 0x3) == 0)
                return;

            int atlasIndex = worldX + worldY * xVoxels;
            // Keep the exact owner-camera artwork for hidden sides. This is metadata only.
            runtimeEditorLayer3AppearancePixels[atlasIndex] = encoded;

            // A short body behind the exact authored front. We never move X/Y and never
            // extend toward the camera, so the v153 front depth and silhouette remain intact.
            int bodyEnd = Mathf.Min(30, surfaceDepth + 8);
            for (int z = surfaceDepth + 1; z < bodyEnd; z++)
            {
                int key = EditorLayer3BodyKey(worldX, worldY, z);
                if (!runtimeEditorLayer3Body.ContainsKey(key))
                {
                    runtimeEditorLayer3Body.Add(key, surfaceVoxel);
                    addedVoxels++;
                }
            }
        }

        public bool BakeLevelTexture(Color32[] pixels, int textureWidth, int textureHeight, Vector2 cameraOrigin, int cameraPosition)
        {
            if (!levelTextureGeometry || pixels == null || textureWidth <= 0 || textureHeight <= 0)
                return false;
            if (pixels.Length < textureWidth * textureHeight)
                return false;

            lock (syncRoot)
            {
                if (capturedTextureCameraPositions.Contains(cameraPosition))
                    return false;

                int originX = Mathf.RoundToInt(cameraOrigin.x) - worldOriginPixels.x;
                int originY = Mathf.RoundToInt(cameraOrigin.y) - worldOriginPixels.y;
                int usableHeight = textureHeight > 1 ? textureHeight - 1 : textureHeight; // top row is LevelColor metadata

                EnsureRuntimeLevelTextureAtlas();

                HashSet<int> changedChunks = runtimeBakeMode ? new HashSet<int>() : null;
                int decodedPixels = 0;
                int exactSurfaceVoxels = 0;
                int rejectedHighRed = 0;
                int emptyPixels = 0;
                int minDepth = 30;
                int maxDepth = -1;
                int minSurfaceDepth = 30;
                int maxSurfaceDepth = -1;
                int editorLayer3BodyColumns = 0;
                int editorLayer3BodyVoxels = 0;

                // v72: visible surface and hidden solid volume are separate data. The
                // visible atlas stays byte-for-byte Rain World. A second support plane is
                // reconstructed from collision-backed terrain and dense same-depth pixels
                // connected to it, matching the original VoxelWorld concept of occupied
                // voxels behind a visible surface without extruding unrelated props.
                Color32[] structuralSupportPlane;
                int structuralSeedPixels;
                int structuralFilledPixels;
                int structuralPropagatedPixels;
                int explicitFlatPixels;
                int gameplayContactPixels;
                BuildStructuralSupportPlane(
                    pixels, textureWidth, usableHeight, originX, originY,
                    out structuralSupportPlane,
                    out structuralSeedPixels, out structuralFilledPixels,
                    out structuralPropagatedPixels, out explicitFlatPixels,
                    out gameplayContactPixels);

                // v110 ORIGINAL-PORT compatibility rule:
                //   * exact LevelTexture pixels remain independent one-cell depth SURFACES;
                //   * collision Solid creates the hidden 3D body;
                //   * hidden body material/depth is learned from protected structural samples
                //     and NEVER from the prop/decal pixel currently occupying this XY.
                // This mirrors the source separation between authored surface appearance and
                // the already-authored _Voxels volume much more closely than surface+8 copies.
                sbyte[] structuralTileDepth;
                byte[] structuralTileVoxel;
                int profiledSolidTiles;
                int propagatedSolidProfiles;
                int unresolvedSolidProfiles;
                BuildCompatibilitySolidProfiles(
                    pixels, textureWidth, usableHeight, originX, originY,
                    out structuralTileDepth, out structuralTileVoxel,
                    out profiledSolidTiles, out propagatedSolidProfiles, out unresolvedSolidProfiles);

                // v153 REVAMP: build a texture-bearing support plane for the hidden 3D
                // body. v139/v152 used EncV() for these faces, which only carries palette
                // + effect bits and is exactly why exposed side/interior voxels became flat
                // grey after the original room sheet was removed. This plane is never
                // rendered on a ray miss; it only provides authored appearance to a voxel hit.
                Color32[] voxelAppearancePlane;
                int appearanceSeedPixels;
                int appearanceFilledPixels;
                int appearanceFallbackPixels;
                BuildVoxelAppearancePlane(
                    pixels, textureWidth, usableHeight, originX, originY,
                    structuralSupportPlane, structuralTileDepth, structuralTileVoxel,
                    out voxelAppearancePlane, out appearanceSeedPixels,
                    out appearanceFilledPixels, out appearanceFallbackPixels);

                for (int py = 0; py < usableHeight; py++)
                {
                    int worldY = originY + py;
                    if (worldY < 0 || worldY >= yVoxels) continue;

                    for (int px = 0; px < textureWidth; px++)
                    {
                        int worldX = originX + px;
                        if (worldX < 0 || worldX >= xVoxels) continue;

                        int captureIndex = px + py * textureWidth;
                        Color32 encoded = pixels[captureIndex];
                        int atlasIndex = worldX + worldY * xVoxels;
                        // Visible plane remains exact; hidden support is stored separately.
                        runtimeLevelTexturePixels[atlasIndex] = encoded;
                        runtimeStructuralSupportPixels[atlasIndex] = structuralSupportPlane[captureIndex];
                        runtimeVoxelAppearancePixels[atlasIndex] = voxelAppearancePlane[captureIndex];

                        // v136: props are VISUAL-ONLY. The old v167 HI_B07 special case
                        // extruded Tank Segment / Tank Top Segment by +8 Z, which incorrectly
                        // turned those editor-layer-3 props into real voxel bodies. Do not add
                        // any prop-specific body here. Their exact projected Drizzle appearance
                        // remains in the per-Z exact-depth planes and is ray-tested by the native
                        // shader even when Vox(c)==0, preserving depth/parallax without occupancy.

                        // When a valid v12 geometry cache was loaded, only rebuild the
                        // encoded texture atlas. Geometry does not need to be decoded again.
                        if (!runtimeBakeMode)
                            continue;

                        int chunkX = worldX / Preferences.chunkSize;
                        int chunkY = worldY / Preferences.chunkSize;
                        int chunkIndex = chunkX + chunkY * XChunks;
                        byte[] raw = GetOrCreateRuntimeChunk(chunkX, chunkY);

                        int chunkW, chunkH, chunkD;
                        GetChunkDimensions(chunkX, chunkY, out chunkW, out chunkH, out chunkD);
                        int localX = worldX - chunkX * Preferences.chunkSize;
                        int localY = worldY - chunkY * Preferences.chunkSize;
                        int plane = chunkW * chunkH;
                        int column = localX + localY * chunkW;

                        // Camera textures overlap. Clear the column before replacing it
                        // so an empty pixel from the current screen cannot leave stale geometry.
                        for (int z = 0; z < chunkD; z++)
                            raw[column + z * plane] = 0;

                        // v110 ORIGINAL-PORT: volume and visible surface are different data.
                        // Plane 1 keeps `encoded` byte-for-byte as a zero-thickness depth surface.
                        // The 30-layer volume below is generated from collision-backed structural
                        // material only. A prop can therefore move in depth without donating its
                        // artwork/material to the wall behind it.
                        Color32 solidMask = structuralSupportPlane[captureIndex];
                        if (solidMask.a >= 254)
                        {
                            int absoluteWorldX = worldOriginPixels.x + worldX;
                            int absoluteWorldY = worldOriginPixels.y + worldY;
                            int tileX = Mathf.FloorToInt(absoluteWorldX / 20f);
                            int tileY = Mathf.FloorToInt(absoluteWorldY / 20f);
                            int roomTilesX = room.abstractRoom.size.x;
                            int tile = (tileX >= 0 && tileY >= 0
                                && tileX < roomTilesX && tileY < room.abstractRoom.size.y)
                                ? tileX + tileY * roomTilesX : -1;

                            int bodyDepth = tile >= 0 ? (int)structuralTileDepth[tile] : -1;
                            byte bodyVoxel = tile >= 0 ? structuralTileVoxel[tile] : (byte)0;

                            if (bodyDepth >= 0 && (bodyVoxel & 0x3) != 0)
                            {
                                // Preserve small authored relief on the actual terrain face, but
                                // do not let an unrelated prop at a wildly different encoded depth
                                // reshape the collision body. Green-bit explicit-flat pixels never
                                // influence the hidden body at all.
                                int exactDepth;
                                byte ignoredVoxel;
                                PixelDecodeResult exactDecode = TryDecodeLevelPixel(encoded, out exactDepth, out ignoredVoxel);
                                int columnDepth = bodyDepth;
                                if (exactDecode == PixelDecodeResult.Solid
                                    && (encoded.g & 8) == 0
                                    && Mathf.Abs(exactDepth - bodyDepth) <= 2)
                                    columnDepth = exactDepth;

                                columnDepth = Mathf.Clamp(columnDepth, 0, chunkD - 1);
                                int backDepth = Mathf.Min(chunkD, columnDepth + 8);
                                for (int z = columnDepth; z < backDepth; z++)
                                    raw[column + z * plane] = bodyVoxel;

                                decodedPixels++;
                                if (columnDepth < minDepth) minDepth = columnDepth;
                                if (columnDepth > maxDepth) maxDepth = columnDepth;
                            }
                            else
                            {
                                emptyPixels++;
                            }
                        }
                        else
                        {
                            emptyPixels++;
                        }

                        // v153 REVAMP: every normally encoded authored pixel is a real
                        // occupied Z cell. The exact LevelTexture remains metadata/appearance
                        // only; it is no longer allowed to act as an independent flat sheet.
                        int surfaceDepth;
                        byte surfaceVoxel;
                        PixelDecodeResult surfaceDecode = TryDecodeLevelPixel(encoded, out surfaceDepth, out surfaceVoxel);
                        if (surfaceDecode == PixelDecodeResult.Solid
                            && surfaceDepth >= 0 && surfaceDepth < chunkD
                            && (surfaceVoxel & 0x3) != 0
                            && solidMask.a >= 254)
                        {
                            // v136: only collision-backed structural terrain may occupy the
                            // voxel volume. Props/effects remain exact-depth visual surfaces only.
                            raw[column + surfaceDepth * plane] = surfaceVoxel;
                            exactSurfaceVoxels++;
                            if (surfaceDepth < minSurfaceDepth) minSurfaceDepth = surfaceDepth;
                            if (surfaceDepth > maxSurfaceDepth) maxSurfaceDepth = surfaceDepth;
                        }
                        else if (surfaceDecode == PixelDecodeResult.InvalidHighRed)
                        {
                            rejectedHighRed++;
                        }

                        changedChunks.Add(chunkIndex);
                    }
                }

                UploadRuntimeLevelTextureAtlas();
                capturedTextureCameraPositions.Add(cameraPosition);

                if (runtimeBakeMode)
                {
                    foreach (int chunkIndex in changedChunks)
                        RebuildSubchunksForRuntimeChunk(chunkIndex);

                    capturedCameraPositions.Add(cameraPosition);
                    generation++;
                    ClearChunkCache();
                }

                Plugin.Log.LogInfo(
                    "VoxelWorld: v167 TANK-ONLY-L3-VOLUME baked LevelTexture camera=" + cameraPosition +
                    ", atlasOriginWorld=" + worldOriginPixels.x + "," + worldOriginPixels.y +
                    ", cameraOriginLocal=" + originX + "," + originY +
                    ", texture=" + textureWidth + "x" + textureHeight +
                    ", decodedPixels=" + decodedPixels +
                    ", exactSurfaceVoxels=" + exactSurfaceVoxels +
                    ", exactSurfaceDepthRange=" + (maxSurfaceDepth < 0 ? "<empty>" : minSurfaceDepth + ".." + maxSurfaceDepth) +
                    ", editorLayer3BodyColumns=" + editorLayer3BodyColumns +
                    ", editorLayer3BodyVoxels=" + editorLayer3BodyVoxels +
                    ", editorLayer3BodyTotal=" + runtimeEditorLayer3Body.Count +
                    ", appearanceSeeds=" + appearanceSeedPixels +
                    ", appearanceFilled=" + appearanceFilledPixels +
                    ", appearanceFallback=" + appearanceFallbackPixels +
                    ", rejectedRed181to253=" + rejectedHighRed +
                    ", emptyPixels=" + emptyPixels +
                    ", structuralSeedPixels=" + structuralSeedPixels +
                    ", structuralFilledPixels=" + structuralFilledPixels +
                    ", structuralPropagatedPixels=" + structuralPropagatedPixels +
                    ", gameplayContactPixels=" + gameplayContactPixels +
                    ", explicitFlatPixels=" + explicitFlatPixels +
                    ", profiledSolidTiles=" + profiledSolidTiles +
                    ", propagatedSolidProfiles=" + propagatedSolidProfiles +
                    ", unresolvedSolidProfiles=" + unresolvedSolidProfiles +
                    ", depthRange=" + (maxDepth < 0 ? "<empty>" : minDepth + ".." + maxDepth) +
                    ", changedChunks=" + (changedChunks == null ? 0 : changedChunks.Count) +
                    ", textureProgress=" + capturedTextureCameraPositions.Count + "/" + room.cameraPositions.Length +
                    ", geometryProgress=" + capturedCameraPositions.Count + "/" + room.cameraPositions.Length);

                if (runtimeBakeMode && capturedCameraPositions.Count >= room.cameraPositions.Length)
                    SaveRuntimeBake();

                return true;
            }
        }

        /// <summary>
        /// Learns one hidden-body depth/material profile per collision Solid tile.
        ///
        /// IMPORTANT: this profile is NEVER used as the visible front. The exact
        /// LevelTexture remains a separate one-cell surface in the native renderer.
        /// The profile exists only so the collision body has real occupied cells behind
        /// that surface without copying a prop/decal texture through Z.
        /// </summary>
        private void BuildCompatibilitySolidProfiles(
            Color32[] pixels, int textureWidth, int usableHeight, int originX, int originY,
            out sbyte[] tileDepth, out byte[] tileVoxel,
            out int profiledTiles, out int propagatedTiles, out int unresolvedTiles)
        {
            int roomTilesX = room.abstractRoom.size.x;
            int roomTilesY = room.abstractRoom.size.y;
            int roomTileCount = Mathf.Max(1, roomTilesX * roomTilesY);
            int count = textureWidth * usableHeight;

            tileDepth = new sbyte[roomTileCount];
            tileVoxel = new byte[roomTileCount];
            for (int i = 0; i < tileDepth.Length; i++) tileDepth[i] = -1;

            sbyte[] decodedDepth = new sbyte[count];
            byte[] decodedVoxel = new byte[count];
            int[] pixelTile = new int[count];
            byte[] trustWeight = new byte[count];
            for (int i = 0; i < count; i++)
            {
                decodedDepth[i] = -1;
                pixelTile[i] = -1;
            }

            // First choose a structural DEPTH. Protected interior samples are weighted
            // strongly; exposed edge artwork is only a fallback. This is deliberately
            // tile-local and never propagates through LevelTexture-connected components.
            int[] depthHistogram = new int[roomTileCount * 30];
            for (int py = 0; py < usableHeight; py++)
            {
                int mapY = originY + py;
                int absoluteWorldY = worldOriginPixels.y + mapY;
                for (int px = 0; px < textureWidth; px++)
                {
                    int mapX = originX + px;
                    int absoluteWorldX = worldOriginPixels.x + mapX;
                    if (mapX < 0 || mapX >= xVoxels || mapY < 0 || mapY >= yVoxels)
                        continue;

                    int tileX = Mathf.FloorToInt(absoluteWorldX / 20f);
                    int tileY = Mathf.FloorToInt(absoluteWorldY / 20f);
                    if (tileX < 0 || tileY < 0 || tileX >= roomTilesX || tileY >= roomTilesY)
                        continue;
                    if (room.GetTile(tileX, tileY).Terrain != Room.Tile.TerrainType.Solid)
                        continue;

                    int index = px + py * textureWidth;
                    int tile = tileX + tileY * roomTilesX;
                    pixelTile[index] = tile;

                    Color32 encoded = pixels[index];
                    if ((encoded.g & 8) != 0)
                        continue;

                    int depth;
                    byte voxel;
                    if (TryDecodeLevelPixel(encoded, out depth, out voxel) != PixelDecodeResult.Solid
                        || (voxel & 0x3) == 0)
                        continue;

                    int localX = absoluteWorldX - tileX * 20;
                    int localY = absoluteWorldY - tileY * 20;
                    bool interior = IsPhysicalTerrainInteriorSample(
                        tileX, tileY, localX, localY, Room.Tile.TerrainType.Solid);
                    bool edge = IsPhysicalTerrainEdgeBand(
                        tileX, tileY, localX, localY, Room.Tile.TerrainType.Solid);
                    int weight = interior ? 8 : (edge ? 2 : 1);

                    depth = Mathf.Clamp(depth, 0, 29);
                    decodedDepth[index] = (sbyte)depth;
                    decodedVoxel[index] = voxel;
                    trustWeight[index] = (byte)weight;
                    depthHistogram[tile * 30 + depth] += weight;
                }
            }

            profiledTiles = 0;
            for (int tile = 0; tile < roomTileCount; tile++)
            {
                int tx = tile % roomTilesX;
                int ty = tile / roomTilesX;
                if (room.GetTile(tx, ty).Terrain != Room.Tile.TerrainType.Solid)
                    continue;

                int bestDepth = -1;
                int bestCount = 0;
                int baseDepth = tile * 30;
                for (int d = 0; d < 30; d++)
                {
                    int n = depthHistogram[baseDepth + d];
                    if (n > bestCount)
                    {
                        bestCount = n;
                        bestDepth = d;
                    }
                }
                if (bestDepth >= 0)
                    tileDepth[tile] = (sbyte)bestDepth;
            }

            // Then select a material only from pixels belonging to the chosen depth family.
            // A prop can share the tile and even a palette, but it cannot donate material
            // unless it also dominates the protected structural depth family.
            int[] voxelHistogram = new int[roomTileCount * 256];
            for (int i = 0; i < count; i++)
            {
                int tile = pixelTile[i];
                if (tile < 0 || decodedDepth[i] < 0 || tileDepth[tile] < 0)
                    continue;
                if (Mathf.Abs((int)decodedDepth[i] - (int)tileDepth[tile]) > 1)
                    continue;
                byte voxel = decodedVoxel[i];
                if ((voxel & 0x3) == 0)
                    continue;
                voxelHistogram[tile * 256 + voxel] += Mathf.Max(1, (int)trustWeight[i]);
            }

            for (int tile = 0; tile < roomTileCount; tile++)
            {
                if (tileDepth[tile] < 0)
                    continue;
                int bestVoxel = 0;
                int bestCount = 0;
                int baseVoxel = tile * 256;
                for (int v = 1; v < 256; v++)
                {
                    if ((v & 0x3) == 0) continue;
                    int n = voxelHistogram[baseVoxel + v];
                    if (n > bestCount)
                    {
                        bestCount = n;
                        bestVoxel = v;
                    }
                }
                if (bestVoxel != 0)
                {
                    tileVoxel[tile] = (byte)bestVoxel;
                    profiledTiles++;
                }
                else
                {
                    tileDepth[tile] = -1;
                }
            }

            // If a completely covered/blank Solid tile has no readable structural sample,
            // borrow the nearest profile through the collision graph. This only fills HIDDEN
            // body cells; it never changes the visible LevelTexture or creates a surface.
            Queue<int> queue = new Queue<int>();
            bool[] queued = new bool[roomTileCount];
            for (int tile = 0; tile < roomTileCount; tile++)
            {
                if (tileDepth[tile] >= 0 && (tileVoxel[tile] & 0x3) != 0)
                {
                    queue.Enqueue(tile);
                    queued[tile] = true;
                }
            }

            propagatedTiles = 0;
            int[] dx = new int[] { -1, 1, 0, 0 };
            int[] dy = new int[] { 0, 0, -1, 1 };
            while (queue.Count > 0)
            {
                int src = queue.Dequeue();
                int sx = src % roomTilesX;
                int sy = src / roomTilesX;
                for (int n = 0; n < 4; n++)
                {
                    int nx = sx + dx[n];
                    int ny = sy + dy[n];
                    if (nx < 0 || ny < 0 || nx >= roomTilesX || ny >= roomTilesY)
                        continue;
                    if (room.GetTile(nx, ny).Terrain != Room.Tile.TerrainType.Solid)
                        continue;
                    int dst = nx + ny * roomTilesX;
                    if (queued[dst])
                        continue;
                    tileDepth[dst] = tileDepth[src];
                    tileVoxel[dst] = tileVoxel[src];
                    queued[dst] = true;
                    queue.Enqueue(dst);
                    propagatedTiles++;
                }
            }

            unresolvedTiles = 0;
            for (int tile = 0; tile < roomTileCount; tile++)
            {
                int tx = tile % roomTilesX;
                int ty = tile / roomTilesX;
                if (room.GetTile(tx, ty).Terrain == Room.Tile.TerrainType.Solid
                    && (tileDepth[tile] < 0 || (tileVoxel[tile] & 0x3) == 0))
                    unresolvedTiles++;
            }

            Plugin.Log.LogInfo(
                "VoxelWorld: v110 hidden-body structural profiles=" + profiledTiles +
                ", propagatedThroughSolid=" + propagatedTiles +
                ", unresolvedSolid=" + unresolvedTiles +
                ", visibleSurfaceUntouched=true");
        }

        private void BuildStructuralSupportPlane(
            Color32[] pixels, int textureWidth, int usableHeight, int originX, int originY,
            out Color32[] supportPlane,
            out int seedPixels, out int filledPixels,
            out int propagatedPixels, out int explicitFlatPixels,
            out int gameplayContactPixels)
        {
            int count = textureWidth * usableHeight;
            supportPlane = new Color32[count];
            seedPixels = 0;
            filledPixels = 0;
            propagatedPixels = 0;
            explicitFlatPixels = 0;
            gameplayContactPixels = 0;

            int roomTilesX = room.abstractRoom.size.x;
            int roomTilesY = room.abstractRoom.size.y;

            // v110 compatibility fallback: this plane is ONLY a binary collision gate.
            //
            // It deliberately contains no LevelTexture material and no copied depth.
            // Native renders the exact original LevelTexture pixel at the projected
            // coordinate, exactly like the clean "everything has voxel" experiment,
            // but is allowed to do so only when this XY belongs to TerrainType.Solid.
            //
            // This means:
            //   - no 20x20 material fill
            //   - no profile/nearest-pixel stretch
            //   - no flood/inpaint
            //   - props/background outside Solid can never enter the 3D ray
            //   - every accepted voxel keeps its own authored color/depth/effects
            for (int py = 0; py < usableHeight; py++)
            {
                int mapY = originY + py;
                int absoluteWorldY = worldOriginPixels.y + mapY;
                for (int px = 0; px < textureWidth; px++)
                {
                    int mapX = originX + px;
                    int absoluteWorldX = worldOriginPixels.x + mapX;
                    if (mapX < 0 || mapX >= xVoxels || mapY < 0 || mapY >= yVoxels)
                        continue;

                    int tileX = Mathf.FloorToInt(absoluteWorldX / 20f);
                    int tileY = Mathf.FloorToInt(absoluteWorldY / 20f);
                    if (tileX < 0 || tileY < 0 || tileX >= roomTilesX || tileY >= roomTilesY)
                        continue;

                    if (room.GetTile(tileX, tileY).Terrain != Room.Tile.TerrainType.Solid)
                        continue;

                    int index = px + py * textureWidth;

                    // Alpha is the only field native cares about in this plane.
                    // RGB intentionally carries no material/depth information.
                    supportPlane[index] = new Color32(0, 0, 0, 255);
                    seedPixels++;

                    Color32 encoded = pixels[index];
                    if ((encoded.g & 8) != 0)
                        explicitFlatPixels++;

                    int localX = absoluteWorldX - tileX * 20;
                    int localY = absoluteWorldY - tileY * 20;
                    bool exposed =
                        (!IsSolidVoxelTile(tileX - 1, tileY) && localX <= 7)
                        || (!IsSolidVoxelTile(tileX + 1, tileY) && localX >= 12)
                        || (!IsSolidVoxelTile(tileX, tileY - 1) && localY <= 7)
                        || (!IsSolidVoxelTile(tileX, tileY + 1) && localY >= 12);
                    if (exposed)
                        gameplayContactPixels++;
                }
            }

            // These counters specifically mean manufactured 2D support/material.
            // v110 compatibility fallback manufactures none.
            filledPixels = 0;
            propagatedPixels = 0;

            Plugin.Log.LogInfo(
                "VoxelWorld: v110 compatibility solid gate solidMask=" + seedPixels +
                ", explicitFlatInsideSolid=" + explicitFlatPixels +
                ", exposedSolidMask=" + gameplayContactPixels +
                ", copiedMaterial=0, artificialFill=0, propagated=0");
        }


        /// <summary>
        /// v153 REVAMP: supplies authored-looking material to hidden/side voxel hits.
        ///
        /// This is intentionally NOT a backdrop. Non-solid pixels stay encoded-white and
        /// the native shader samples this plane only after Vox(c) confirms a real occupied
        /// cell. Within each collision-solid tile, trustworthy LevelTexture pixels seed a
        /// small multi-source flood so covered/occluded pixels inherit the nearest local
        /// authored material instead of falling back to EncV's palette-only grey.
        /// </summary>
        private void BuildVoxelAppearancePlane(
            Color32[] pixels, int textureWidth, int usableHeight, int originX, int originY,
            Color32[] structuralSupportPlane, sbyte[] structuralTileDepth, byte[] structuralTileVoxel,
            out Color32[] appearancePlane, out int seedPixels, out int filledPixels,
            out int fallbackPixels)
        {
            int count = textureWidth * usableHeight;
            appearancePlane = new Color32[count];
            Color32 encodedSky = new Color32(255, 255, 255, 255);
            for (int i = 0; i < count; i++) appearancePlane[i] = encodedSky;

            int[] pixelTile = new int[count];
            int[] source = new int[count];
            for (int i = 0; i < count; i++)
            {
                pixelTile[i] = -1;
                source[i] = -1;
            }

            int roomTilesX = room.abstractRoom.size.x;
            int roomTilesY = room.abstractRoom.size.y;
            Queue<int> queue = new Queue<int>();
            seedPixels = 0;
            filledPixels = 0;
            fallbackPixels = 0;

            // Seed only from structural-looking pixels. Colored props are deliberately
            // excluded so a foreground pipe/vine cannot paint the hidden wall behind it.
            for (int py = 0; py < usableHeight; py++)
            {
                int mapY = originY + py;
                int absoluteWorldY = worldOriginPixels.y + mapY;
                for (int px = 0; px < textureWidth; px++)
                {
                    int index = px + py * textureWidth;
                    if (structuralSupportPlane[index].a < 254)
                        continue;

                    int mapX = originX + px;
                    int absoluteWorldX = worldOriginPixels.x + mapX;
                    int tileX = Mathf.FloorToInt(absoluteWorldX / 20f);
                    int tileY = Mathf.FloorToInt(absoluteWorldY / 20f);
                    if (tileX < 0 || tileY < 0 || tileX >= roomTilesX || tileY >= roomTilesY)
                        continue;

                    int tile = tileX + tileY * roomTilesX;
                    pixelTile[index] = tile;

                    int depth;
                    byte voxel;
                    Color32 encoded = pixels[index];
                    if ((encoded.g & 8) != 0)
                        continue;
                    if (TryDecodeLevelPixel(encoded, out depth, out voxel) != PixelDecodeResult.Solid
                        || (voxel & 0x3) == 0)
                        continue;

                    int targetDepth = structuralTileDepth != null && tile < structuralTileDepth.Length
                        ? (int)structuralTileDepth[tile] : -1;
                    if (targetDepth >= 0 && Mathf.Abs(depth - targetDepth) > 2)
                        continue;

                    source[index] = index;
                    appearancePlane[index] = encoded;
                    queue.Enqueue(index);
                    seedPixels++;
                }
            }

            // Nearest-seed propagation is constauthoring_core to the same 20x20 collision tile.
            // This keeps local wall/beam texture coherent and prevents a neighbouring prop
            // or sky region from bleeding across a structural edge.
            int[] dx = new int[] { -1, 1, 0, 0 };
            int[] dy = new int[] { 0, 0, -1, 1 };
            while (queue.Count > 0)
            {
                int index = queue.Dequeue();
                int x = index % textureWidth;
                int y = index / textureWidth;
                int tile = pixelTile[index];
                for (int n = 0; n < 4; n++)
                {
                    int nx = x + dx[n];
                    int ny = y + dy[n];
                    if (nx < 0 || ny < 0 || nx >= textureWidth || ny >= usableHeight)
                        continue;
                    int next = nx + ny * textureWidth;
                    if (source[next] >= 0 || pixelTile[next] != tile)
                        continue;
                    source[next] = source[index];
                    appearancePlane[next] = pixels[source[index]];
                    queue.Enqueue(next);
                    filledPixels++;
                }
            }

            // A fully covered solid tile may have no trustworthy visible sample. In that
            // rare case synthesize the same encoded material family learned for its hidden
            // body. This is still better than raw EncV because the shader can retarget its
            // encoded depth to the actual hit Z consistently.
            for (int i = 0; i < count; i++)
            {
                int tile = pixelTile[i];
                if (tile < 0 || source[i] >= 0)
                    continue;

                int depth = structuralTileDepth != null && tile < structuralTileDepth.Length
                    ? (int)structuralTileDepth[tile] : -1;
                byte voxel = structuralTileVoxel != null && tile < structuralTileVoxel.Length
                    ? structuralTileVoxel[tile] : (byte)0;
                if (depth >= 0 && (voxel & 0x3) != 0)
                {
                    appearancePlane[i] = EncodeVoxelAppearance(voxel, depth);
                    fallbackPixels++;
                }
            }

            Plugin.Log.LogInfo(
                "VoxelWorld: v153 hidden-face appearance seeds=" + seedPixels +
                ", nearestFilled=" + filledPixels +
                ", synthesizedFallback=" + fallbackPixels +
                ", sampledOnlyAfterVoxelHit=true");
        }

        private static Color32 EncodeVoxelAppearance(byte voxel, int depth)
        {
            int palette = voxel & 0x3;
            int effect = (voxel >> 2) & 0x3;
            int intensity = (voxel >> 4) & 0xF;
            if (palette <= 0)
                return new Color32(255, 255, 255, 255);

            depth = Mathf.Clamp(depth, 0, 29);
            int red = (palette - 1) * 30 + depth + 1;
            int green = effect;
            int blue = intensity * 17;
            return new Color32((byte)red, (byte)green, (byte)blue, 255);
        }


        private bool IsSolidVoxelTile(int tileX, int tileY)
        {
            if (room == null || room.abstractRoom == null)
                return false;
            if (tileX < 0 || tileY < 0
                || tileX >= room.abstractRoom.size.x || tileY >= room.abstractRoom.size.y)
                return false;
            return room.GetTile(tileX, tileY).Terrain == Room.Tile.TerrainType.Solid;
        }


        private bool IsPhysicalTerrainInteriorSample(
            int tileX, int tileY, int localX, int localY, Room.Tile.TerrainType terrain)
        {
            // Stay away from exposed silhouettes. Those are exactly where props,
            // trim, vines, cloth, pipes, etc. tend to overwrite the base wall art.
            if (terrain == Room.Tile.TerrainType.Floor)
                return localX >= 4 && localX <= 15 && localY >= 3 && localY <= 10;

            if (terrain == Room.Tile.TerrainType.Slope)
                return localX >= 7 && localX <= 12 && localY >= 7 && localY <= 12;

            if (terrain != Room.Tile.TerrainType.Solid)
                return false;

            bool aboveSolid = IsStructuralTerrainTile(tileX, tileY + 1);
            bool belowSolid = IsStructuralTerrainTile(tileX, tileY - 1);
            bool leftSolid = IsStructuralTerrainTile(tileX - 1, tileY);
            bool rightSolid = IsStructuralTerrainTile(tileX + 1, tileY);

            int minX = leftSolid ? 4 : 8;
            int maxX = rightSolid ? 15 : 11;
            int minY = belowSolid ? 4 : 8;
            int maxY = aboveSolid ? 15 : 11;

            // A one-tile pillar can be exposed from opposite sides. Keep a small
            // central core instead of producing an impossible range.
            if (minX > maxX) { minX = 8; maxX = 11; }
            if (minY > maxY) { minY = 8; maxY = 11; }

            return localX >= minX && localX <= maxX
                && localY >= minY && localY <= maxY;
        }

        private bool IsPhysicalTerrainEdgeBand(
            int tileX, int tileY, int localX, int localY, Room.Tile.TerrainType terrain)
        {
            if (terrain == Room.Tile.TerrainType.Floor)
                return localY >= 12;

            if (terrain == Room.Tile.TerrainType.Slope)
                return true;

            if (terrain != Room.Tile.TerrainType.Solid)
                return false;

            bool aboveSolid = IsStructuralTerrainTile(tileX, tileY + 1);
            bool belowSolid = IsStructuralTerrainTile(tileX, tileY - 1);
            bool leftSolid = IsStructuralTerrainTile(tileX - 1, tileY);
            bool rightSolid = IsStructuralTerrainTile(tileX + 1, tileY);

            // 8-pixel surface band: enough area for the voxel ray to stay watertight at
            // oblique angles, but it cannot travel arbitrarily deep into connected artwork.
            return (!aboveSolid && localY >= 12)
                || (!belowSolid && localY <= 7)
                || (!leftSolid && localX <= 7)
                || (!rightSolid && localX >= 12);
        }


        private bool IsStructuralTerrainTile(int tileX, int tileY)
        {
            if (room == null || room.abstractRoom == null)
                return false;
            if (tileX < 0 || tileY < 0
                || tileX >= room.abstractRoom.size.x || tileY >= room.abstractRoom.size.y)
                return false;

            Room.Tile.TerrainType terrain = room.GetTile(tileX, tileY).Terrain;
            return terrain == Room.Tile.TerrainType.Solid
                || terrain == Room.Tile.TerrainType.Floor
                || terrain == Room.Tile.TerrainType.Slope;
        }


        private enum PixelDecodeResult
        {
            Empty,
            Solid,
            InvalidHighRed
        }

        private static PixelDecodeResult TryDecodeLevelPixel(Color32 color, out int depth, out byte voxel)
        {
            depth = 0;
            voxel = 0;

            int red = color.r;
            int green = color.g;
            int blue = color.b;

            if (color.a == 0 || red == 0 || red == 255)
                return PixelDecodeResult.Empty;

            // Rain World's encoded terrain red channel has only six valid bands:
            // 1..30, 31..60, 61..90 and their lit variants 91..120,
            // 121..150, 151..180. v10 incorrectly treated 181..253 as terrain.
            if (red < 1 || red > 180)
                return PixelDecodeResult.InvalidHighRed;

            if (red > 90)
                red -= 90;

            int palette = ((red - 1) / 30) + 1;
            depth = (red - 1) % 30;

            if (green >= 16) green -= 16; // not-floor-dark flag
            if (green >= 8) green -= 8;   // colored-prop flag

            int effect = (green >= 1 && green <= 3) ? green : 0;
            int intensity = effect == 0 ? 0 : Mathf.Clamp(Mathf.RoundToInt(blue / 255f * 15f), 0, 15);

            voxel = (byte)(palette | (effect << 2) | (intensity << 4));
            return PixelDecodeResult.Solid;
        }

        // v110: authored source volumes do not need a LevelTexture capture at all.
        // Rendering calls this from Unity's main thread after the async .vx1 load has
        // completed, which packs the exact 30-layer voxel bytes for the native DDA renderer.
        public Texture2D EnsureNativeVolumeTexture()
        {
            WaitForVoxels();
            if ((!externalExportFormat && Data == null) || (runtimeChunks.Count == 0 && runtimeBakeMode))
                return runtimeNativePackedTexture;

            lock (syncRoot)
            {
                if (runtimeNativePackedTexture == null)
                {
                    EnsureRuntimeLevelTextureAtlas();
                    UploadRuntimeLevelTextureAtlas();
                    Plugin.Log.LogInfo(
                        "VoxelWorld: v181 native volume prepared; source=" +
                        (externalExportFormat ? "external-vwroom" :
                            (authoredOriginalFormat ? "source-_Voxels.vx1.gz" : "compatibility-bake")) +
                        ", size=" + xVoxels + "x" + yVoxels + "x30" +
                        ", packedVoxels=" + lastPackedVoxelCount);
                }
                return runtimeNativePackedTexture;
            }
        }

        private void EnsureRuntimeLevelTextureAtlas()
        {
            int pixelCount = xVoxels * yVoxels;
            if (runtimeLevelTexturePixels == null || runtimeLevelTexturePixels.Length != pixelCount)
            {
                runtimeLevelTexturePixels = new Color32[pixelCount];
                Color32 encodedSky = new Color32(255, 255, 255, 255);
                for (int i = 0; i < runtimeLevelTexturePixels.Length; i++)
                    runtimeLevelTexturePixels[i] = encodedSky;
            }

            if (runtimeStructuralSupportPixels == null || runtimeStructuralSupportPixels.Length != pixelCount)
                runtimeStructuralSupportPixels = new Color32[pixelCount];
            if (runtimeVoxelAppearancePixels == null || runtimeVoxelAppearancePixels.Length != pixelCount)
            {
                runtimeVoxelAppearancePixels = new Color32[pixelCount];
                Color32 encodedSky = new Color32(255, 255, 255, 255);
                for (int i = 0; i < runtimeVoxelAppearancePixels.Length; i++)
                    runtimeVoxelAppearancePixels[i] = encodedSky;
            }
            if (runtimeEditorLayer3AppearancePixels == null || runtimeEditorLayer3AppearancePixels.Length != pixelCount)
            {
                runtimeEditorLayer3AppearancePixels = new Color32[pixelCount];
                Color32 encodedSky = new Color32(255, 255, 255, 255);
                for (int i = 0; i < runtimeEditorLayer3AppearancePixels.Length; i++)
                    runtimeEditorLayer3AppearancePixels[i] = encodedSky;
            }
            if (runtimeNativePackedPixels == null || runtimeNativePackedPixels.Length != pixelCount * 42)
                runtimeNativePackedPixels = new Color32[pixelCount * 42];

            if (runtimeLevelTexture == null
                || runtimeLevelTexture.width != xVoxels
                || runtimeLevelTexture.height != yVoxels)
            {
                if (runtimeLevelTexture != null)
                    UnityEngine.Object.Destroy(runtimeLevelTexture);

                runtimeLevelTexture = new Texture2D(
                    Mathf.Max(1, xVoxels),
                    Mathf.Max(1, yVoxels),
                    TextureFormat.RGBA32,
                    false,
                    true);
                runtimeLevelTexture.name = "VoxelWorld Compatibility Encoded Room Atlas v110";
                runtimeLevelTexture.filterMode = FilterMode.Point;
                runtimeLevelTexture.wrapMode = TextureWrapMode.Clamp;
                runtimeLevelTexture.anisoLevel = 0;
            }

            if (runtimeNativePackedTexture == null
                || runtimeNativePackedTexture.width != xVoxels * 6
                || runtimeNativePackedTexture.height != yVoxels * 7)
            {
                if (runtimeNativePackedTexture != null)
                    UnityEngine.Object.Destroy(runtimeNativePackedTexture);

                runtimeNativePackedTexture = new Texture2D(
                    Mathf.Max(6, xVoxels * 6),
                    Mathf.Max(7, yVoxels * 7),
                    TextureFormat.RGBA32,
                    false,
                    true);
                runtimeNativePackedTexture.name = "VoxelWorld Native Source-Volume Atlas v110";
                runtimeNativePackedTexture.filterMode = FilterMode.Point;
                runtimeNativePackedTexture.wrapMode = TextureWrapMode.Clamp;
                runtimeNativePackedTexture.anisoLevel = 0;
            }
        }

        private void UploadRuntimeLevelTextureAtlas()
        {
            if (runtimeLevelTexture == null || runtimeLevelTexturePixels == null)
                return;

            runtimeLevelTexture.SetPixels32(runtimeLevelTexturePixels);
            runtimeLevelTexture.Apply(false, false);

            if (runtimeNativePackedTexture == null
                || runtimeStructuralSupportPixels == null
                || runtimeNativePackedPixels == null)
                return;

            int pixelCount = xVoxels * yVoxels;
            int packedWidth = xVoxels * 6;

            // v181 VWROOM4: 6x7 physical grid, 42 logical planes. Legacy planes 0..11
            // keep their previous meaning for VWROOM2/3 compatibility. Planes 12..41 are
            // the exact post-render Drizzle appearances for Z0..Z29, one full RGBA plane
            // per depth. The native raymarch samples plane 12+z before every legacy fallback.
            Array.Clear(runtimeNativePackedPixels, 0, runtimeNativePackedPixels.Length);

            int filteredFallbackCandidates = 0;
            int filteredFallbackPropRejected = 0;

            for (int y = 0; y < yVoxels; y++)
            {
                int srcRow = y * xVoxels;
                for (int x = 0; x < xVoxels; x++)
                {
                    int src = srcRow + x;
                    runtimeNativePackedPixels[PackedPlaneIndex(x, y, 0, packedWidth)] = runtimeStructuralSupportPixels[src];
                    runtimeNativePackedPixels[PackedPlaneIndex(x, y, 1, packedWidth)] = runtimeLevelTexturePixels[src];
                    runtimeNativePackedPixels[PackedPlaneIndex(x, y, 10, packedWidth)] = runtimeVoxelAppearancePixels[src];
                    runtimeNativePackedPixels[PackedPlaneIndex(x, y, 11, packedWidth)] = runtimeEditorLayer3AppearancePixels[src];

                    // v175 diagnostic: count authored depth-sheet candidates. The native DDA
                    // may intersect these plane-1 surfaces even outside collision Solid, but
                    // real packed voxels always win and green-bit-8 / special-front values are
                    // rejected from the empty-cell authored fallback.
                    Color32 authoredFallback = runtimeLevelTexturePixels[src];
                    if (authoredFallback.a != 0
                        && authoredFallback.r >= 1 && authoredFallback.r <= 180)
                    {
                        if ((authoredFallback.g & 8) == 0) filteredFallbackCandidates++;
                        else filteredFallbackPropRejected++;
                    }
                }
            }

            if (runtimeREXDepthAppearancePixels != null
                && runtimeREXDepthAppearancePixels.Length == checked(pixelCount * 30))
            {
                for (int z = 0; z < 30; z++)
                {
                    int sourceBase = z * pixelCount;
                    int logicalPlane = 12 + z;
                    for (int y = 0; y < yVoxels; y++)
                    {
                        int sourceRow = sourceBase + y * xVoxels;
                        for (int x = 0; x < xVoxels; x++)
                            runtimeNativePackedPixels[PackedPlaneIndex(x, y, logicalPlane, packedWidth)] =
                                runtimeREXDepthAppearancePixels[sourceRow + x];
                    }
                }
            }

            // v175 DEPTH-SHEET-FALLBACK: no fixed 2D underlay and no dilation/flood/inpaint.
            // Plane 1 remains the untouched authored LevelTexture. During DDA, an empty voxel
            // cell can still be hit when plane 1 encodes exactly that Z depth, turning the
            // authored image into depth-aware 3D sheets that move with the camera. True misses
            // return encoded white/background; real voxels remain authoritative.

            int packedVoxels = 0;
            foreach (KeyValuePair<int, byte[]> pair in runtimeChunks)
            {
                int chunkIndex = pair.Key;
                byte[] raw = pair.Value;
                if (raw == null) continue;

                int chunkX = chunkIndex % XChunks;
                int chunkY = chunkIndex / XChunks;
                int chunkW, chunkH, chunkD;
                GetChunkDimensions(chunkX, chunkY, out chunkW, out chunkH, out chunkD);
                int planeSize = chunkW * chunkH;
                if (planeSize <= 0) continue;

                int originX = chunkX * Preferences.chunkSize;
                int originY = chunkY * Preferences.chunkSize;
                int maxZ = Math.Min(30, chunkD);

                for (int z = 0; z < maxZ; z++)
                {
                    int srcZ = z * planeSize;
                    int packedPlane = 2 + (z >> 2);
                    int channel = z & 3;

                    for (int y = 0; y < chunkH; y++)
                    {
                        int worldY = originY + y;
                        if (worldY < 0 || worldY >= yVoxels) continue;
                        int srcRow = srcZ + y * chunkW;

                        for (int x = 0; x < chunkW; x++)
                        {
                            int worldX = originX + x;
                            if (worldX < 0 || worldX >= xVoxels) continue;
                            int src = srcRow + x;
                            if (src < 0 || src >= raw.Length) continue;
                            byte voxel = raw[src];
                            if (voxel == 0) continue;

                            int dst = PackedPlaneIndex(worldX, worldY, packedPlane, packedWidth);
                            Color32 q = runtimeNativePackedPixels[dst];
                            if (channel == 0) q.r = voxel;
                            else if (channel == 1) q.g = voxel;
                            else if (channel == 2) q.b = voxel;
                            else q.a = voxel;
                            runtimeNativePackedPixels[dst] = q;
                            packedVoxels++;
                        }
                    }
                }
            }

            int editorLayer3Packed = 0;
            int editorLayer3PackConflicts = 0;
            foreach (KeyValuePair<int, byte> pair in runtimeEditorLayer3Body)
            {
                int key = pair.Key;
                int z = key / (xVoxels * yVoxels);
                int rem = key - z * xVoxels * yVoxels;
                int y = rem / xVoxels;
                int x = rem - y * xVoxels;
                if (x < 0 || y < 0 || z < 0 || x >= xVoxels || y >= yVoxels || z >= 30)
                    continue;

                int packedPlane = 2 + (z >> 2);
                int channel = z & 3;
                int dst = PackedPlaneIndex(x, y, packedPlane, packedWidth);
                Color32 q = runtimeNativePackedPixels[dst];
                byte existing = channel == 0 ? q.r : (channel == 1 ? q.g : (channel == 2 ? q.b : q.a));
                if (existing != 0)
                {
                    editorLayer3PackConflicts++;
                    continue;
                }

                byte voxel = pair.Value;
                if (channel == 0) q.r = voxel;
                else if (channel == 1) q.g = voxel;
                else if (channel == 2) q.b = voxel;
                else q.a = voxel;
                runtimeNativePackedPixels[dst] = q;
                packedVoxels++;
                editorLayer3Packed++;
            }

            lastPackedVoxelCount = packedVoxels;
            runtimeNativePackedTexture.SetPixels32(runtimeNativePackedPixels);
            runtimeNativePackedTexture.Apply(false, false);

            Plugin.Log.LogInfo(
                "VoxelWorld: v181 SELF-WAIT-DEADLOCK-FIX packed 30-layer volume voxels=" + packedVoxels +
                ", chunks=" + runtimeChunks.Count +
                ", nativeTexture=" + runtimeNativePackedTexture.width + "x" + runtimeNativePackedTexture.height +
                ", editorLayer3Packed=" + editorLayer3Packed +
                ", editorLayer3PackConflicts=" + editorLayer3PackConflicts +
                ", authoredDepthPixelsEligible=" + filteredFallbackCandidates +
                ", coloredPropPixelsRejected=" + filteredFallbackPropRejected +
                ", gameplayCollisionUntouched=true, authoredFrontUntouched=true, noDilation=true, fixedUnderlay=false, depthSheetFallback=true, outsideSolidAllowed=true, realVoxelsPriority=true, coloredPropFilter=true, specialFrontFilter=true" +
                ", grid=6x7, logicalPlanes=legacy12+drizzleExactZ0..Z29");
        }

        private int PackedPlaneIndex(int x, int y, int logicalPlane, int packedWidth)
        {
            int planeX = logicalPlane % 6;
            int planeY = logicalPlane / 6;
            int packedX = planeX * xVoxels + x;
            int packedY = planeY * yVoxels + y;
            return packedX + packedY * packedWidth;
        }

        private void RebuildSubchunksForRuntimeChunk(int chunkIndex)
        {
            // v181 SELF-WAIT-DEADLOCK-FIX: this helper is called while an external
            // VWROOM is still loading. Do NOT use XChunks/XVoxels/YVoxels here:
            // those public properties call WaitForVoxels(), which would make the
            // loading thread wait on itself forever. Use the already-validated
            // backing fields directly during the internal rebuild.
            int runtimeXChunks = (xVoxels + Preferences.chunkSize - 1) / Preferences.chunkSize;
            int chunkX = chunkIndex % runtimeXChunks;
            int chunkY = chunkIndex / runtimeXChunks;
            int chunkW, chunkH, chunkD;
            GetChunkDimensions(chunkX, chunkY, out chunkW, out chunkH, out chunkD);

            int scSize = Preferences.subchunkSize;
            int startScX = chunkX * Preferences.chunkSize / scSize;
            int startScY = chunkY * Preferences.chunkSize / scSize;
            int countScX = (chunkW + scSize - 1) / scSize;
            int countScY = (chunkH + scSize - 1) / scSize;

            for (int sz = 0; sz < zSubchunks; sz++)
            {
                for (int sy = 0; sy < countScY; sy++)
                {
                    int globalY = startScY + sy;
                    if (globalY < 0 || globalY >= ySubchunks) continue;
                    for (int sx = 0; sx < countScX; sx++)
                    {
                        int globalX = startScX + sx;
                        if (globalX < 0 || globalX >= xSubchunks) continue;
                        subchunks[globalX + globalY * xSubchunks + sz * xSubchunks * ySubchunks] = false;
                    }
                }
            }

            byte[] raw;
            if (!runtimeChunks.TryGetValue(chunkIndex, out raw))
                return;

            int plane = chunkW * chunkH;
            for (int z = 0; z < chunkD; z++)
            {
                int globalScZ = z / scSize;
                for (int y = 0; y < chunkH; y++)
                {
                    int globalScY = (chunkY * Preferences.chunkSize + y) / scSize;
                    for (int x = 0; x < chunkW; x++)
                    {
                        if (raw[x + y * chunkW + z * plane] == 0) continue;
                        int globalScX = (chunkX * Preferences.chunkSize + x) / scSize;
                        subchunks[globalScX + globalScY * xSubchunks + globalScZ * xSubchunks * ySubchunks] = true;
                    }
                }
            }
        }

        private static void ClearChunkCache()
        {
            chunkCache = null;
            chunkCacheIndices.Clear();
            cacheAge = 0;
        }

        private void SaveRuntimeBake()
        {
            try
            {
                string directory = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                string temporaryPath = FilePath + ".tmp";
                using (FileStream fs = File.Create(temporaryPath))
                using (GZipStream gz = new GZipStream(fs, CompressionMode.Compress))
                using (BinaryWriter bw = new BinaryWriter(gz))
                {
                    bw.Write((ushort)xVoxels);
                    bw.Write((ushort)yVoxels);
                    bw.Write((ushort)zVoxels);
                    bw.Write((short)displayOffset.x);
                    bw.Write((short)displayOffset.y);
                    bw.Write(worldOriginPixels.x);
                    bw.Write(worldOriginPixels.y);

                    int countChunks = XChunks * YChunks;
                    for (int chunkIndex = 0; chunkIndex < countChunks; chunkIndex++)
                    {
                        int chunkX = chunkIndex % XChunks;
                        int chunkY = chunkIndex / XChunks;
                        int chunkW, chunkH, chunkD;
                        GetChunkDimensions(chunkX, chunkY, out chunkW, out chunkH, out chunkD);
                        int rawSize = chunkW * chunkH * chunkD;

                        byte[] raw;
                        if (!runtimeChunks.TryGetValue(chunkIndex, out raw))
                            raw = new byte[rawSize];

                        int bound = VoxelWorld.LZ4CompressBound(rawSize);
                        byte[] compressed = new byte[bound];
                        int compressedLength;
                        fixed (byte* src = raw)
                        fixed (byte* dst = compressed)
                            compressedLength = VoxelWorld.LZ4Compress(src, dst, rawSize, bound);

                        if (compressedLength <= 0)
                            throw new Exception("LZ4 compression failed for runtime chunk " + chunkX + "," + chunkY);

                        Write7BitEncodedInt(bw, compressedLength);
                        bw.Write(compressed, 0, compressedLength);
                    }

                    Write7BitEncodedInt(bw, 0);
                }

                if (File.Exists(FilePath))
                    File.Delete(FilePath);
                File.Move(temporaryPath, FilePath);
                Plugin.Log.LogInfo("VoxelWorld: complete LevelTexture voxel map saved to " + FilePath);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("VoxelWorld: failed to save LevelTexture voxel bake: " + e);
            }
        }

        private void ComputeRuntimeAtlasBounds(out int originX, out int originY, out int width, out int height)
        {
            const int captureWidth = 1400;
            const int captureHeight = 800;

            if (room.cameraPositions != null && room.cameraPositions.Length > 0)
            {
                // v48: use the authored camera positions directly. The voxel RT is
                // 1400x800 just like the original mod; Futile's 1366x768 presentation
                // crop must not be baked into room/world coordinates.
                float minX = room.cameraPositions[0].x;
                float minY = room.cameraPositions[0].y;
                float maxX = minX + captureWidth;
                float maxY = minY + captureHeight;

                for (int i = 1; i < room.cameraPositions.Length; i++)
                {
                    Vector2 pos = room.cameraPositions[i];
                    minX = Mathf.Min(minX, pos.x);
                    minY = Mathf.Min(minY, pos.y);
                    maxX = Mathf.Max(maxX, pos.x + captureWidth);
                    maxY = Mathf.Max(maxY, pos.y + captureHeight);
                }

                originX = Mathf.FloorToInt(minX);
                originY = Mathf.FloorToInt(minY);
                int maxXi = Mathf.CeilToInt(maxX);
                int maxYi = Mathf.CeilToInt(maxY);
                width = Mathf.Max(1, maxXi - originX);
                height = Mathf.Max(1, maxYi - originY);
            }
            else
            {
                originX = 0;
                originY = 0;
                width = Mathf.Max(1, room.abstractRoom.size.x * 20);
                height = Mathf.Max(1, room.abstractRoom.size.y * 20);
            }

            Plugin.Log.LogInfo(
                "VoxelWorld: v110 runtime atlas bounds world=" + originX + "," + originY +
                " size=" + width + "x" + height +
                " cameras=" + (room.cameraPositions == null ? 0 : room.cameraPositions.Length));
        }

        /// <summary>
        /// Returns the optical center, in atlas-local pixel coordinates, of the
        /// authored Rain World camera position nearest to a point in the room.
        /// The fallback mesh uses this as its zero-parallax anchor: at that camera
        /// position, vertices at different Z project back onto the same authored
        /// LevelTexture pixel instead of tearing the room apart.
        /// </summary>
        public Vector2 GetNearestProjectionAnchorLocal(float mapLocalX, float mapLocalY)
        {
            if (projectionCameraPosition >= 0)
                return GetActiveProjectionAnchorLocal();

            const float halfWidth = 700f;
            const float halfHeight = 400f;

            if (room.cameraPositions == null || room.cameraPositions.Length == 0)
                return new Vector2(xVoxels * 0.5f, yVoxels * 0.5f);

            Vector2 best = Vector2.zero;
            float bestDistance = float.PositiveInfinity;
            for (int i = 0; i < room.cameraPositions.Length; i++)
            {
                Vector2 cameraPos = room.cameraPositions[i];
                float anchorX = cameraPos.x + halfWidth - worldOriginPixels.x;

                // Fallback chunks are vertically flipped when attached to Futile.
                // Express the camera optical center in the same atlas-local Y space
                // used by the mesh before that flip.
                float anchorY = yVoxels - (cameraPos.y - worldOriginPixels.y) - halfHeight;

                float dx = mapLocalX - anchorX;
                float dy = mapLocalY - anchorY;
                float distance = dx * dx + dy * dy;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = new Vector2(anchorX, anchorY);
                }
            }

            return best;
        }

        private void CreateEmptyVoxelMap()
        {
            // Rain World uses the legacy .NET Framework compiler (C# 5 era).
            // Do not use C# 7 inline out-variable declarations here.
            int atlasOriginX;
            int atlasOriginY;
            int atlasWidth;
            int atlasHeight;
            ComputeRuntimeAtlasBounds(out atlasOriginX, out atlasOriginY, out atlasWidth, out atlasHeight);
            worldOriginPixels = new IntVector2(atlasOriginX, atlasOriginY);
            xVoxels = atlasWidth;
            yVoxels = atlasHeight;
            zVoxels = 30;
            displayOffset = new IntVector2(0, 0);

            int xChunks = (xVoxels + Preferences.chunkSize - 1) / Preferences.chunkSize;
            int yChunks = (yVoxels + Preferences.chunkSize - 1) / Preferences.chunkSize;
            int countChunks = xChunks * yChunks;
            Data->CountLZ4Chunks = countChunks;
            Data->XVoxels = xVoxels;
            Data->YVoxels = yVoxels;
            VoxelWorld.VoxelMapInit(Data);

            int scSize = Preferences.subchunkSize;
            xSubchunks = (xVoxels + scSize - 1) / scSize;
            ySubchunks = (yVoxels + scSize - 1) / scSize;
            zSubchunks = (zVoxels + scSize - 1) / scSize;

            byte[] raw = new byte[Preferences.chunkSize * Preferences.chunkSize * 30];
            for (int chunkI = 0; chunkI < countChunks; chunkI++)
            {
                int chunkX = chunkI % xChunks;
                int chunkY = chunkI / xChunks;
                int chunkW = Math.Min(Preferences.chunkSize, xVoxels - chunkX * Preferences.chunkSize);
                int chunkH = Math.Min(Preferences.chunkSize, yVoxels - chunkY * Preferences.chunkSize);
                int rawSize = chunkW * chunkH * 30;

                int bound = VoxelWorld.LZ4CompressBound(rawSize);
                byte[] comp = new byte[bound];
                int compLen = 0;
                unsafe
                {
                    fixed (byte* src = raw)
                    fixed (byte* dst = comp)
                    {
                        compLen = VoxelWorld.LZ4Compress(src, dst, rawSize, bound);
                    }
                }
                VoxelWorld.VoxelMapAllocChunk(Data, chunkI, compLen);
                fixed (byte* src = comp)
                {
                    VoxelWorld.VoxelMapMemcpy(Data->LZ4Chunks[chunkI], src, (uint)compLen);
                }
            }

            subchunks = new bool[xSubchunks * ySubchunks * zSubchunks];
            loadingVoxels = false;
            if (Data != null)
                Data->VoxelsLoaded = 1;
            VoxelWorld.LogThreaded("Created empty voxel map for " + room.abstractRoom.name);
        }

        private void GenerateLegacyCollisionVoxels(Stream outStream)
        {
            worldOriginPixels = new IntVector2(0, 0);
            int tileWidth = room.abstractRoom.size.x;
            int tileHeight = room.abstractRoom.size.y;
            const int TILE = 20;

            int width = xVoxels = tileWidth * TILE;
            int height = yVoxels = tileHeight * TILE;
            int depth = zVoxels = 30;
            displayOffset = new IntVector2(0, 0);

            int xChunks = (width + Preferences.chunkSize - 1) / Preferences.chunkSize;
            int yChunks = (height + Preferences.chunkSize - 1) / Preferences.chunkSize;
            int countChunks = xChunks * yChunks;
            Data->CountLZ4Chunks = countChunks;
            Data->XVoxels = xVoxels;
            Data->YVoxels = yVoxels;
            VoxelWorld.VoxelMapInit(Data);

            int scSize = Preferences.subchunkSize;
            int scsWidth = xSubchunks = (width + scSize - 1) / scSize;
            int scsHeight = ySubchunks = (height + scSize - 1) / scSize;
            int scsDepth = zSubchunks = (depth + scSize - 1) / scSize;

            VoxelWorld.LogThreaded("Generating " + width + "x" + height + "x" + depth + " voxel map...");

            var tileTerrain = new byte[tileWidth * tileHeight];
            for (int ty = 0; ty < tileHeight; ty++)
            {
                for (int tx = 0; tx < tileWidth; tx++)
                {
                    var terrain = room.GetTile(tx, ty).Terrain;
                    if (terrain == Room.Tile.TerrainType.Solid) tileTerrain[tx + ty * tileWidth] = 1;
                    else if (terrain == Room.Tile.TerrainType.Floor) tileTerrain[tx + ty * tileWidth] = 2;
                    else if (terrain == Room.Tile.TerrainType.Slope) tileTerrain[tx + ty * tileWidth] = 3;
                    else tileTerrain[tx + ty * tileWidth] = 0;
                }
            }
            VoxelWorld.LogThreaded("Tile terrain precalculated");

            using (GZipStream gz = new GZipStream(outStream, CompressionMode.Compress, true))
            using (BinaryWriter bw = new BinaryWriter(gz))
            {
                bw.Write((ushort)width);
                bw.Write((ushort)height);
                bw.Write((ushort)depth);
                bw.Write((short)displayOffset.x);
                bw.Write((short)displayOffset.y);

                byte[] raw = new byte[Preferences.chunkSize * Preferences.chunkSize * 30];
                for (int chunkI = 0; chunkI < countChunks; chunkI++)
                {
                    if (chunkI % 10 == 0)
                        VoxelWorld.LogThreaded("Generating chunk " + chunkI + " / " + countChunks);
                    int chunkX = chunkI % xChunks;
                    int chunkY = chunkI / xChunks;
                    int chunkW = Math.Min(Preferences.chunkSize, width - chunkX * Preferences.chunkSize);
                    int chunkH = Math.Min(Preferences.chunkSize, height - chunkY * Preferences.chunkSize);
                    int rawSize = chunkW * chunkH * 30;

                    int i = 0;
                    for (int z = 0; z < 30; z++)
                    {
                        for (int y = 0; y < chunkH; y++)
                        {
                            int worldY = chunkY * Preferences.chunkSize + y;
                            int tileY = worldY / 20;
                            for (int x = 0; x < chunkW; x++)
                            {
                                int worldX = chunkX * Preferences.chunkSize + x;
                                int tileX = worldX / 20;
                                byte val = 0;
                                if (tileX >= 0 && tileX < tileWidth && tileY >= 0 && tileY < tileHeight)
                                    val = tileTerrain[tileX + tileY * tileWidth];
                                raw[i++] = val;
                            }
                        }
                    }

                    int bound = VoxelWorld.LZ4CompressBound(rawSize);
                    byte[] comp = new byte[bound];
                    int compLen = 0;
                    unsafe
                    {
                        fixed (byte* src = raw)
                        fixed (byte* dst = comp)
                        {
                            compLen = VoxelWorld.LZ4Compress(src, dst, rawSize, bound);
                        }
                    }
                    if (compLen <= 0 || compLen > bound)
                        throw new Exception("LZ4 compression failed for chunk " + chunkX + "," + chunkY);
                    Write7BitEncodedInt(bw, compLen);
                    bw.Write(comp, 0, compLen);
                }
                Write7BitEncodedInt(bw, 0);
            }
            VoxelWorld.LogThreaded("Generated " + width + "x" + height + "x" + depth + " voxel map for " + room.abstractRoom.name);
        }

        private static void Write7BitEncodedInt(BinaryWriter bw, int value)
        {
            uint v = (uint)value;
            while (v >= 0x80)
            {
                bw.Write((byte)(v | 0x80));
                v >>= 7;
            }
            bw.Write((byte)v);
        }

        public int GetDepth(int x, int y)
        {
            if (levelTextureGeometry)
            {
                x -= worldOriginPixels.x;
                y -= worldOriginPixels.y;
            }
            x = Mathf.Clamp(x, 0, XVoxels - 1);
            y = Mathf.Clamp(y, 0, YVoxels - 1);

            int chunkX = x / Preferences.chunkSize;
            int chunkY = y / Preferences.chunkSize;

            int w, h, d;
            byte[] data = GetVoxelsCached(chunkX, chunkY, out w, out h, out d);
            x = Mathf.Clamp(x % Preferences.chunkSize, 0, Mathf.Max(0, w - 1));
            y = Mathf.Clamp(y % Preferences.chunkSize, 0, Mathf.Max(0, h - 1));

            int z = 0;
            while (z < d && data[x + y * w + z * w * h] == 0)
                z++;
            return z;
        }

        public bool IsSolid(int x, int y, int z)
        {
            return GetPaletteColor(GetVoxel(x, y, z)) > 0;
        }

        public static int GetPaletteColor(byte voxel) { return voxel & 0x3; }
        public static int GetEffectColor(byte voxel) { return (voxel >> 2) & 0x3; }
        public static float GetEffectIntensity(byte voxel) { return ((voxel >> 4) & 0xF) / (float)0xF; }

        public byte GetVoxel(int x, int y, int z)
        {
            if (Diag.Timer != null) Diag.Timer.StartTimer(Diag.FrameTimer.Task.VoxelRead);

            if (levelTextureGeometry)
            {
                x -= worldOriginPixels.x;
                y -= worldOriginPixels.y;
            }
            x = Mathf.Clamp(x, 0, XVoxels - 1);
            y = Mathf.Clamp(y, 0, YVoxels - 1);
            z = Mathf.Clamp(z, 0, ZVoxels - 1);

            int chunkX = x / Preferences.chunkSize;
            int chunkY = y / Preferences.chunkSize;

            int w, h, d;
            byte[] data = GetVoxelsCached(chunkX, chunkY, out w, out h, out d);
            x = Mathf.Clamp(x % Preferences.chunkSize, 0, Mathf.Max(0, w - 1));
            y = Mathf.Clamp(y % Preferences.chunkSize, 0, Mathf.Max(0, h - 1));
            z = Mathf.Clamp(z, 0, Mathf.Max(0, d - 1));

            if (Diag.Timer != null) Diag.Timer.StopTimer();

            return data[x + y * w + z * w * h];
        }

        public void Update()
        {
        }

        public void Unload()
        {
            lock (syncRoot)
            {
                if (runtimeLevelTexture != null)
                {
                    UnityEngine.Object.Destroy(runtimeLevelTexture);
                    runtimeLevelTexture = null;
                }
                if (runtimeNativePackedTexture != null)
                {
                    UnityEngine.Object.Destroy(runtimeNativePackedTexture);
                    runtimeNativePackedTexture = null;
                }
                runtimeLevelTexturePixels = null;
                runtimeStructuralSupportPixels = null;
                runtimeVoxelAppearancePixels = null;
                runtimeEditorLayer3AppearancePixels = null;
                runtimeREXDepthAppearancePixels = null;
                runtimeEditorLayer3Body.Clear();
                runtimeChunks.Clear();
                runtimeNativePackedPixels = null;
                lastPackedVoxelCount = 0;
                externalExportFormat = false;
                runtimeBakeMode = false;

                if (Data == null)
                    return;

                VoxelWorld.VoxelMapFree(Data);
                Data = null;
            }
        }

        public void CheckValid()
        {
            // VWROOM2 is intentionally independent from legacy VoxelMapData/LZ4 state.
            if (externalExportFormat)
            {
                if (runtimeChunks == null)
                    throw new ObjectDisposedException("VoxelMap external runtime chunks");
                return;
            }
            if (Data == null)
                throw new ObjectDisposedException("VoxelMap");
        }

        private struct CachedChunk
        {
            public IntVector3 pos;
            public int age;
            public byte[] data;
            public int width;
            public int height;
            public int depth;

            public CachedChunk(IntVector3 pos, byte[] data, int width, int height, int depth)
            {
                this.pos = pos;
                age = 0;
                this.data = data;
                this.width = width;
                this.height = height;
                this.depth = depth;
            }
        }
    }
}
