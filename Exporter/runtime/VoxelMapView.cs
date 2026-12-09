using System;
using System.Collections.Generic;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace RainRpg.VoxelWorld
{
    internal class VoxelMapView : UpdatableAndDeletable, IDrawable
    {
        private float ShouldLoadDistance { get { return VoxelChunk.size * Preferences.preloadDistanceFactor; } }
        private float MustLoadDistance { get { return VoxelChunk.size * Preferences.forceLoadDistanceFactor; } }
        private static readonly List<VoxelChunk> shouldLoad = new List<VoxelChunk>();
        private static readonly List<VoxelChunk> mustLoad = new List<VoxelChunk>();

        public int ChunksChanged { get; private set; }
        private readonly VoxelMap map;
        private readonly VoxelChunk[,] chunks;
        private int forceLoadTimer;
        private Texture2D voxelLightCookie;
        private bool hasRenderableChunk;
        private bool renderReadyLogged;
        private bool emptyMeshWarningLogged;
        private int drawFrames;
        private bool texturedFallbackLogged;
        private bool nativeMeshSuppressionLogged;

        public VoxelMapView(VoxelMap map)
        {
            Debug.Log("Created voxel map view: " + map.room.abstractRoom.name);
            this.map = map;

            int width = (map.XVoxels + VoxelChunk.size - 1) / VoxelChunk.size;
            int height = (map.YVoxels + VoxelChunk.size - 1) / VoxelChunk.size;
            chunks = new VoxelChunk[width, height];
            // chunks created lazily in GetChunk()

            byte[] lightCookieData = map.LightCookieData;
            if (lightCookieData != null)
            {
                Texture2D tex = new Texture2D(1, 1, TextureFormat.DXT5, false);
                tex.anisoLevel = 0;
                tex.filterMode = FilterMode.Point;
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.LoadImage(lightCookieData);
                tex.Apply(false, true);

                voxelLightCookie = tex;
                VoxelWorld.LogThreaded("Has " + tex.width + "x" + tex.height + " light cookie");
            }
            else
            {
                voxelLightCookie = null;
                VoxelWorld.LogThreaded("No light cookie");
            }
        }

        internal static bool HasRenderableGeometry(Room room)
        {
            if (room == null || room.drawableObjects == null) return false;

            for (int i = 0; i < room.drawableObjects.Count; i++)
            {
                VoxelMapView view = room.drawableObjects[i] as VoxelMapView;
                if (view == null) continue;

                // v32 can safely switch the room graphic as soon as the encoded atlas
                // exists, because the authoritative front is copied directly from the
                // live LevelTexture. Structural side meshes may load a frame later.
                if (VoxelShaderLoader.UsingFallbackRenderer && view.map.HasLevelTextureAtlas)
                    return true;

                if (view.hasRenderableChunk && view.map.HasLevelTextureAtlas)
                    return true;
            }

            return false;
        }

        private VoxelChunk GetChunk(int x, int y)
        {
            if (chunks[x, y] == null)
                chunks[x, y] = new VoxelChunk(map, x, y);
            return chunks[x, y];
        }

        public void ForceLoad()
        {
            forceLoadTimer = Math.Max(forceLoadTimer, 10);
        }

        public void AddToContainer(RoomCamera.SpriteLeaser sLeaser, RoomCamera rCam, FContainer newContainer)
        {
            if (newContainer == null) newContainer = rCam.ReturnFContainer("Foreground");

            if (voxelLightCookie != null)
            {
                newContainer.AddChild(sLeaser.containers[1]);
                sLeaser.containers[1].MoveInFrontOfOtherNode(rCam.levelGraphic);
            }
            newContainer.AddChild(sLeaser.containers[0]);
            sLeaser.containers[0].MoveInFrontOfOtherNode(rCam.levelGraphic);
        }

        public void ApplyPalette(RoomCamera.SpriteLeaser sLeaser, RoomCamera rCam, RoomPalette palette)
        {
        }

        public void DrawSprites(RoomCamera.SpriteLeaser sLeaser, RoomCamera rCam, float timeStacker, Vector2 camPos)
        {
            ChunksChanged = 0;
            drawFrames++;

            // RoomCamera can pass a draw position assembled from its own local state.
            // v32 deliberately ignores any stale/discrete value here and uses the same
            // interpolated + transient-offset position as Rendering.OnPreRender.
            camPos = CameraScroll.GetDrawCameraPosition(rCam, timeStacker);

            // Build the real voxel volume from Rain World's encoded level image.
            // This runs before chunk visibility/loading so newly baked chunks can
            // invalidate and rebuild their meshes during the same draw cycle.
            LevelTextureVoxelBaker.TryCapture(map, rCam);

            // v16 could choose a different authored camera anchor for neighbouring
            // rectangles. In a scrolling room that split the picture into pieces that
            // jumped toward unrelated screens. v32 uses ONE authored anchor for the
            // whole mesh and changes it only when CameraScroll crosses camera regions.
            // v71: native rendering uses one stitched world atlas. Authored camera
            // indices must NOT behave like screen transitions while scrolling through a
            // large room. Keep projection camera 0 stable for the mesh/fallback bookkeeping
            // whenever the native camera-relative renderer is active.
            if (VoxelShaderLoader.UsingFallbackRenderer)
            {
                if (NativeLibraryLoader.GetNativeParallaxStatus() == 1)
                    map.SetProjectionCameraPosition(0);
                else
                    map.SetProjectionCameraPosition(map.FindNearestProjectionCamera(camPos));
            }

            if (voxelLightCookie != null)
            {
                Vector2 size = new Vector2(voxelLightCookie.width, voxelLightCookie.height);
                FLightCookieSprite cookie = (FLightCookieSprite)sLeaser.containers[1].GetChildAt(0);
                cookie.SetPosition(
                    map.WorldOriginPixels.ToVector2() +
                    new Vector2(map.XVoxels, map.YVoxels) / 2f -
                    camPos -
                    new Vector2(rCam.room.lightAngle.x, -rCam.room.lightAngle.y) * 30f);
                cookie.scaleX = size.x;
                cookie.scaleY = size.y;
            }

            FContainer container = sLeaser.containers[0];
            int width = chunks.GetLength(0);
            int height = chunks.GetLength(1);

            VoxelChunk.TextureQuality shouldLoadQuality = Preferences.onlyLowQuality ? VoxelChunk.TextureQuality.Low : VoxelChunk.TextureQuality.High;
            VoxelChunk.TextureQuality mustLoadQuality = (Preferences.allowLowQuality || Preferences.onlyLowQuality) ? VoxelChunk.TextureQuality.Low : VoxelChunk.TextureQuality.High;

            if (forceLoadTimer > 0)
                mustLoadQuality = shouldLoadQuality;

            for (int chunkY = 0; chunkY < height; chunkY++)
            {
                for (int chunkX = 0; chunkX < width; chunkX++)
                {
                    VoxelChunk chunk = GetChunk(chunkX, chunkY);
                    FVoxelChunkNode node = (FVoxelChunkNode)container.GetChildAt(chunkX + chunkY * width);

                    bool fallback = VoxelShaderLoader.UsingFallbackRenderer;
                    float worldX = map.WorldOriginPixels.x + VoxelChunk.size * chunkX;
                    float worldY;
                    float scaleY;

                    if (fallback)
                    {
                        // The atlas now has an exact pixel-space world origin. Keep the
                        // existing Futile Y flip, but flip around the atlas' true top edge.
                        worldY = map.WorldOriginPixels.y + map.YVoxels - VoxelChunk.size * chunkY;
                        scaleY = -VoxelChunk.size;
                    }
                    else
                    {
                        worldY = map.WorldOriginPixels.y + VoxelChunk.size * chunkY;
                        scaleY = VoxelChunk.size;
                    }

                    Vector2 pos = new Vector2(worldX, worldY) - camPos;
                    node.SetPosition(pos);
                    node.scaleX = VoxelChunk.size;
                    node.scaleY = scaleY;

                    if (fallback)
                    {
                        // Project the game's encoded LevelTexture in screen space.
                        // FVoxelChunkNode bakes the final normalized coordinates into
                        // every mesh vertex because Sprites/Default ignores _MainTex_ST.
                        // v12 uses one exact camera-bounds encoded atlas. Mesh UVs are baked
                        // once in absolute room coordinates, so no per-frame
                        // WorldToViewportPoint loop or mesh.uv upload is required.
                        node.SetFallbackProjection(
                            map.LevelTextureAtlas != null ? (Texture)map.LevelTextureAtlas : Texture2D.whiteTexture,
                            Vector2.zero,
                            Vector2.one);

                        if (!texturedFallbackLogged && map.LevelTextureAtlas != null)
                        {
                            texturedFallbackLogged = true;
                            Plugin.Log.LogInfo(
                                "VoxelWorld: textured fallback v32 active; atlas=" +
                                map.LevelTextureAtlas.width + "x" + map.LevelTextureAtlas.height +
                                ", originWorld=" + map.WorldOriginPixels.x + "," + map.WorldOriginPixels.y +
                                ", detailMode=flat-authored-front, sidewalls=tile-edge-depth-delta-only" +
                                ", projectionCamera=" + map.ProjectionCameraPosition +
                                ", perFrameUvUploads=false");
                        }
                    }

                    float minX = Mathf.Min(pos.x, pos.x + VoxelChunk.size);
                    float maxX = Mathf.Max(pos.x, pos.x + VoxelChunk.size);
                    float minY = Mathf.Min(pos.y, pos.y + scaleY);
                    float maxY = Mathf.Max(pos.y, pos.y + scaleY);
                    float offscreenDistance = Mathf.Max(
                        Mathf.Max(minX - Futile.screen.pixelWidth, -maxX),
                        Mathf.Max(minY - Futile.screen.pixelHeight, -maxY)
                    );

                    if (offscreenDistance < ShouldLoadDistance)
                    {
                        chunk.Viewed();

                        if (chunk.Quality < shouldLoadQuality)
                            shouldLoad.Add(chunk);

                        if (chunk.Quality < mustLoadQuality && offscreenDistance < MustLoadDistance)
                            mustLoad.Add(chunk);
                    }
                }
            }

            if (shouldLoad.Count > 0)
            {
                Vector2 focalPoint;
                if (rCam.followAbstractCreature != null && rCam.followAbstractCreature.realizedCreature != null)
                    focalPoint = rCam.followAbstractCreature.realizedCreature.mainBodyChunk.pos;
                else
                    focalPoint = camPos + new Vector2(Futile.screen.pixelWidth / 2f, Futile.screen.pixelHeight / 2f);

                // Sort shouldLoad by distance to focal point (no LINQ)
                for (int i = 0; i < shouldLoad.Count; i++)
                {
                    for (int j = i + 1; j < shouldLoad.Count; j++)
                    {
                        float distI = Vector2.SqrMagnitude(shouldLoad[i].WorldCenter - focalPoint);
                        float distJ = Vector2.SqrMagnitude(shouldLoad[j].WorldCenter - focalPoint);
                        if (distJ < distI)
                        {
                            VoxelChunk temp = shouldLoad[i];
                            shouldLoad[i] = shouldLoad[j];
                            shouldLoad[j] = temp;
                        }
                    }
                }

                int loadCount = Mathf.Min(shouldLoad.Count, Preferences.loadPerFrameLimit);
                for (int i = 0; i < loadCount; i++)
                {
                    shouldLoad[i].Quality = shouldLoadQuality;
                    ChunksChanged++;
                }

                for (int i = 0; i < mustLoad.Count; i++)
                {
                    VoxelChunk loadChunkLQ = mustLoad[i];
                    bool found = false;
                    for (int j = 0; j < loadCount; j++)
                    {
                        if (shouldLoad[j] == loadChunkLQ) { found = true; break; }
                    }
                    if (found) continue;
                    loadChunkLQ.Quality = mustLoadQuality;
                    ChunksChanged++;
                }
            }

            for (int chunkY = 0; chunkY < height; chunkY++)
            {
                for (int chunkX = 0; chunkX < width; chunkX++)
                {
                    VoxelChunk chunk = GetChunk(chunkX, chunkY);
                    FVoxelChunkNode node = (FVoxelChunkNode)container.GetChildAt(chunkX + chunkY * width);

                    if (chunk.IsViewed && chunk.Quality > VoxelChunk.TextureQuality.Unloaded)
                    {
                        node.Texture = chunk.Texture;
                        node.VoxelBounds = chunk.VoxelBounds;
                        node.Mesh = chunk.Mesh;

                        // v142 FULL-ROOM NATIVE AUTHORITY:
                        // When the D3D11 raymarcher is active, these Unity/Futile chunk
                        // meshes are only a loading/geometry fallback.  Leaving them visible
                        // draws the flat-authored-front mesh on top of the native full-room
                        // result, which is exactly why large rooms showed the same smooth
                        // tiles even though the Drizzle depth atlas contained their detail.
                        bool nativeD3D11Active = NativeLibraryLoader.GetNativeParallaxStatus() == 1;
                        bool multiCameraRoom = map != null && map.room != null &&
                            map.room.cameraPositions != null && map.room.cameraPositions.Length > 1;
                        bool fullRoomNativeAuthority = nativeD3D11Active && multiCameraRoom;
                        node.isVisible = !fullRoomNativeAuthority;
                        node.gameObject.SetActive(!fullRoomNativeAuthority);

                        if (fullRoomNativeAuthority && !nativeMeshSuppressionLogged)
                        {
                            nativeMeshSuppressionLogged = true;
                            Plugin.Log.LogInfo(
                                "VoxelWorld: v146 MULTI-CAMERA FULL-ROOM native authority; flat FVoxelChunkNode fallback hidden, room=" +
                                map.room.abstractRoom.name + ", cameras=" + map.room.cameraPositions.Length);
                        }

                        if (chunk.Mesh != null && chunk.Mesh.vertexCount > 0)
                        {
                            hasRenderableChunk = true;
                            if (!renderReadyLogged)
                            {
                                renderReadyLogged = true;
                                Plugin.Log.LogInfo(
                                    "VoxelWorld: first renderable voxel mesh ready; room=" +
                                    map.room.abstractRoom.name +
                                    ", chunk=" + chunk.X + "," + chunk.Y +
                                    ", vertices=" + chunk.Mesh.vertexCount);
                            }
                        }
                    }
                    else
                    {
                        node.isVisible = false;
                        node.gameObject.SetActive(false);
                    }
                }
            }

            mustLoad.Clear();
            shouldLoad.Clear();

            if (!hasRenderableChunk && !emptyMeshWarningLogged && drawFrames >= 120)
            {
                emptyMeshWarningLogged = true;
                Plugin.Log.LogWarning(
                    "VoxelWorld: no renderable voxel mesh after 120 draw frames; room=" +
                    map.room.abstractRoom.name +
                    ". The normal LevelTexture will remain visible instead of a black frame.");
            }

            if (slatedForDeletetion || room != rCam.room)
                sLeaser.CleanSpritesAndRemove();
        }

        public override void Update(bool eu)
        {
            base.Update(eu);

            if (slatedForDeletetion)
            {
                for (int i = 0; i < chunks.GetLength(0); i++)
                    for (int j = 0; j < chunks.GetLength(1); j++)
                        GetChunk(i, j).Quality = VoxelChunk.TextureQuality.Unloaded;
            }
            else
            {
                for (int i = 0; i < chunks.GetLength(0); i++)
                    for (int j = 0; j < chunks.GetLength(1); j++)
                        GetChunk(i, j).Update();
            }

            if (forceLoadTimer > 0)
                forceLoadTimer--;
        }

        public void InitiateSprites(RoomCamera.SpriteLeaser sLeaser, RoomCamera rCam)
        {
            FContainer voxelContainer = new FContainer();
            FContainer cookieContainer = new FContainer();

            sLeaser.sprites = new FSprite[0];
            sLeaser.containers = new FContainer[] { voxelContainer, cookieContainer };

            if (voxelLightCookie != null)
            {
                Debug.Log("Added cookie!");
                cookieContainer.AddChild(new FLightCookieSprite(voxelLightCookie));
            }

            int width = chunks.GetLength(0);
            int height = chunks.GetLength(1);
            for (int chunkY = 0; chunkY < height; chunkY++)
            {
                for (int chunkX = 0; chunkX < width; chunkX++)
                {
                    voxelContainer.AddChild(new FVoxelChunkNode(rCam.room.game.rainWorld));
                }
            }

            AddToContainer(sLeaser, rCam, null);
        }

        ~VoxelMapView()
        {
            if (voxelLightCookie != null)
            {
                TextureManager.EnqueueDeletion(voxelLightCookie);
            }
        }

        internal class VoxelChunk
        {
            public static int size = Preferences.chunkSize;
            public static int depth = Preferences.chunkDepth;

            public VoxelMap Map { get; private set; }
            public int X { get; private set; }
            public int Y { get; private set; }
            public Texture3D Texture { get; set; }
            public Bounds VoxelBounds { get; set; }
            public Mesh Mesh { get; private set; }

            private TextureQuality quality;
            public TextureQuality Quality
            {
                get { return quality; }
                set
                {
                    if (value != quality)
                    {
                        quality = value;
                        if (value == TextureQuality.Unloaded)
                        {
                            DestroyTexture();
                            DestroyMesh();
                        }
                        else
                        {
                            CreateTexture(value);
                            CreateMesh();
                        }
                    }
                }
            }

            private float lastViewed;
            private bool meshLogWritten;
            private int meshGeneration = -1;

            public VoxelChunk(VoxelMap map, int x, int y)
            {
                Map = map;
                X = x;
                Y = y;
            }

            public void Viewed()
            {
                if (meshGeneration != Map.Generation && Quality != TextureQuality.Unloaded)
                {
                    Quality = TextureQuality.Unloaded;
                    meshLogWritten = false;
                }
                lastViewed = Time.unscaledTime;
            }

            public bool IsViewed { get { return Time.unscaledTime <= lastViewed + 0.1f; } }

            public Vector2 WorldCenter
            {
                get { return Map.WorldOriginPixels.ToVector2() + new Vector2((X + 0.5f) * size, (Y + 0.5f) * size); }
            }

            private void CreateTexture(TextureQuality quality)
            {
                DestroyTexture();
                if (VoxelShaderLoader.UsingFallbackRenderer)
                    return;
                VoxelWorld.DoVoxelChunkUpload(this);
            }

            private static readonly QuadDirs[] quadDirs = new QuadDirs[]
            {
                new QuadDirs(new IntVector3(0, 0, -1), new IntVector3(0, 1, 0), new IntVector3(1, 0, 0)),
                new QuadDirs(new IntVector3(1, 0, 0), new IntVector3(0, 1, 0), new IntVector3(0, 0, 1)),
                new QuadDirs(new IntVector3(0, 0, 1), new IntVector3(0, 1, 0), new IntVector3(-1, 0, 0)),
                new QuadDirs(new IntVector3(-1, 0, 0), new IntVector3(0, 1, 0), new IntVector3(0, 0, -1)),
                new QuadDirs(new IntVector3(0, 1, 0), new IntVector3(0, 0, 1), new IntVector3(1, 0, 0)),
                new QuadDirs(new IntVector3(0, -1, 0), new IntVector3(0, 0, -1), new IntVector3(1, 0, 0)),
            };
            private static bool[] visitedSubchunks;
            private static readonly List<int> inds = new List<int>();
            private static readonly List<Vector3> verts = new List<Vector3>();
            private static readonly Dictionary<Vector3, int> vertInds = new Dictionary<Vector3, int>();

            public void CreateMesh()
            {
                if (Diag.Timer != null) Diag.Timer.StartTimer(Diag.FrameTimer.Task.Mesh);

                DestroyMesh();

                if (Map.UsesLevelTextureGeometry && VoxelShaderLoader.UsingFallbackRenderer)
                {
                    CreateLevelTextureSurfaceMesh();
                    meshGeneration = Map.Generation;
                    if (Diag.Timer != null) Diag.Timer.StopTimer();
                    return;
                }

                int w = size / Preferences.subchunkSize;
                int h = size / Preferences.subchunkSize;
                int d = depth / Preferences.subchunkSize;
                int ox = X * w;
                int oy = Y * h;
                int scsW = Map.XSubchunks;
                int scsH = Map.YSubchunks;
                int scsD = Map.ZSubchunks;
                bool[] subchunks = Map.Subchunks;

                if (subchunks == null)
                {
                    if (Diag.Timer != null) Diag.Timer.StopTimer();
                    return; // Voxel data not loaded yet
                }

                if (visitedSubchunks == null || visitedSubchunks.Length != w * h * d)
                    visitedSubchunks = new bool[w * h * d];

                verts.Clear();
                inds.Clear();
                vertInds.Clear();

                for (int qi = 0; qi < quadDirs.Length; qi++)
                {
                    QuadDirs qd = quadDirs[qi];
                    IntVector3 normal = qd.normal;
                    IntVector3 up = qd.up;
                    IntVector3 right = qd.right;

                    IntVector3 pos = new IntVector3();
                    for (pos.z = 0; pos.z < d; pos.z++)
                    {
                        int vscZOffset = pos.z * w * h;
                        for (pos.y = 0; pos.y < h; pos.y++)
                        {
                            int vscYOffset = pos.y * w;
                            for (pos.x = 0; pos.x < w; pos.x++)
                            {
                                if (!IsSolid(pos, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                    || IsSolid(pos + normal, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                    || visitedSubchunks[pos.x + vscYOffset + vscZOffset]) continue;

                                IntVector3 bottomLeft = pos - up;
                                IntVector3 topRight = pos + up;

                                int faceWidth = 1;
                                int faceHeight = 1;

                                while (IsSolid(bottomLeft, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                    && !IsSolid(bottomLeft + normal, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                    && !visitedSubchunks[bottomLeft.x + bottomLeft.y * w + bottomLeft.z * w * h])
                                {
                                    faceHeight++;
                                    bottomLeft -= up;
                                }
                                bottomLeft += up;

                                while (IsSolid(topRight, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                    && !IsSolid(topRight + normal, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                    && !visitedSubchunks[bottomLeft.x + topRight.y * w + topRight.z * w * h])
                                {
                                    faceHeight++;
                                    topRight += up;
                                }
                                topRight -= up;

                                bool lineSolid = true;
                                while (lineSolid)
                                {
                                    bottomLeft -= right;
                                    faceWidth++;
                                    for (int upOffset = 0; upOffset < faceHeight; upOffset++)
                                    {
                                        IntVector3 scanPos = bottomLeft + up * upOffset;
                                        if (!IsSolid(scanPos, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                            || IsSolid(scanPos + normal, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                            || visitedSubchunks[scanPos.x + scanPos.y * w + scanPos.z * w * h])
                                        {
                                            lineSolid = false;
                                            break;
                                        }
                                    }
                                }
                                bottomLeft += right;
                                faceWidth--;

                                lineSolid = true;
                                while (lineSolid)
                                {
                                    topRight += right;
                                    faceWidth++;
                                    for (int upOffset = 0; upOffset < faceHeight; upOffset++)
                                    {
                                        IntVector3 scanPos = topRight - up * upOffset;
                                        if (!IsSolid(scanPos, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                            || IsSolid(scanPos + normal, w, h, d, ox, oy, scsW, scsH, scsD, subchunks)
                                            || visitedSubchunks[scanPos.x + scanPos.y * w + scanPos.z * w * h])
                                        {
                                            lineSolid = false;
                                            break;
                                        }
                                    }
                                }
                                topRight -= right;
                                faceWidth--;

                                for (int upOffset = 0; upOffset < faceHeight; upOffset++)
                                {
                                    for (int rightOffset = 0; rightOffset < faceWidth; rightOffset++)
                                    {
                                        IntVector3 scanPos = bottomLeft + up * upOffset + right * rightOffset;
                                        visitedSubchunks[scanPos.x + scanPos.y * w + scanPos.z * w * h] = true;
                                    }
                                }

                                Vector3 center = new Vector3(bottomLeft.x + 0.5f, bottomLeft.y + 0.5f, bottomLeft.z + 0.5f);
                                Vector3 normalV = new Vector3(normal.x, normal.y, normal.z);
                                Vector3 upV = new Vector3(up.x * faceHeight, up.y * faceHeight, up.z * faceHeight);
                                Vector3 rightV = new Vector3(right.x * faceWidth, right.y * faceWidth, right.z * faceWidth);
                                Vector3 halfNormal = normalV * 0.5f;
                                Vector3 halfUp = new Vector3(up.x * 0.5f, up.y * 0.5f, up.z * 0.5f);
                                Vector3 halfRight = new Vector3(right.x * 0.5f, right.y * 0.5f, right.z * 0.5f);

                                AddQuad(center + halfNormal - halfUp - halfRight, upV, rightV, w, h, d);
                            }
                        }
                    }

                    Array.Clear(visitedSubchunks, 0, visitedSubchunks.Length);
                }

                Color[] colors = new Color[verts.Count];
                Vector2[] uvs = new Vector2[verts.Count];
                for (int i = colors.Length - 1; i >= 0; i--)
                {
                    Vector3 vert = verts[i];
                    if (VoxelShaderLoader.CustomChunkShaderReady)
                        colors[i] = new Color(Mathf.Clamp01(vert.x), Mathf.Clamp01(vert.y), Mathf.Clamp01(vert.z));
                    else
                        colors[i] = Color.white;

                    // Initial local UVs. FVoxelChunkNode replaces them with final
                    // normalized LevelTexture coordinates once the chunk is positioned.
                    uvs[i] = new Vector2(vert.x, vert.y);
                }

                Mesh mesh = new Mesh();
                mesh.name = "Voxel Chunk Mesh (" + X + ", " + Y + ")";
                mesh.vertices = verts.ToArray();
                mesh.colors = colors;
                mesh.uv = uvs;

                if (VoxelShaderLoader.CustomChunkShaderReady)
                {
                    mesh.SetIndices(inds.ToArray(), MeshTopology.Quads, 0);
                }
                else
                {
                    // Quads are not reliable with every Unity 2020 graphics backend
                    // and built-in sprite shaders. Convert every generated quad to
                    // two ordinary triangles for the mesh fallback.
                    int quadCount = inds.Count / 4;
                    int[] triangles = new int[quadCount * 6];
                    for (int quad = 0; quad < quadCount; quad++)
                    {
                        int src = quad * 4;
                        int dst = quad * 6;
                        int a = inds[src];
                        int b = inds[src + 1];
                        int c = inds[src + 2];
                        int dIndex = inds[src + 3];

                        triangles[dst] = a;
                        triangles[dst + 1] = b;
                        triangles[dst + 2] = c;
                        triangles[dst + 3] = a;
                        triangles[dst + 4] = c;
                        triangles[dst + 5] = dIndex;
                    }
                    mesh.SetIndices(triangles, MeshTopology.Triangles, 0);
                    mesh.RecalculateNormals();
                }

                mesh.RecalculateBounds();

                if (!meshLogWritten)
                {
                    meshLogWritten = true;
                    int solidSubchunks = 0;
                    for (int localZ = 0; localZ < d; localZ++)
                    {
                        for (int localY = 0; localY < h; localY++)
                        {
                            for (int localX = 0; localX < w; localX++)
                            {
                                if (IsSolid(new IntVector3(localX, localY, localZ),
                                    w, h, d, ox, oy, scsW, scsH, scsD, subchunks))
                                    solidSubchunks++;
                            }
                        }
                    }

                    Plugin.Log.LogInfo(
                        "VoxelWorld: generated mesh chunk=" + X + "," + Y +
                        ", solidSubchunks=" + solidSubchunks +
                        ", vertices=" + mesh.vertexCount +
                        ", indices=" + mesh.GetIndexCount(0) +
                        ", topology=" + (VoxelShaderLoader.CustomChunkShaderReady ? "quads" : "triangles"));
                }

                verts.Clear();
                inds.Clear();
                vertInds.Clear();

                Mesh = mesh;
                meshGeneration = Map.Generation;

                if (Diag.Timer != null) Diag.Timer.StopTimer();
            }


            /// <summary>
            /// Builds an exact 2.5D surface from the depth encoded in each pixel of
            /// Rain World's LevelTexture. Unlike the old subchunk boxes, this mesh
            /// cannot extend past painted pixels merely because one 8x8 block was
            /// occupied.
            /// </summary>
            private void CreateLevelTextureSurfaceMesh()
            {
                // v32 side walls are based on ROOM TILE EDGES, not every encoded
                // LevelTexture pixel. The v18/v19 per-pixel depth-delta test produced
                // hundreds/thousands of tiny walls inside one solid tile whenever the
                // authored artwork had depth noise. Those tiny walls are the remaining
                // shredded/inconsistent strips visible around the room.
                int chunkW = Mathf.Max(0, Mathf.Min(size, Map.XVoxels - X * size));
                int chunkH = Mathf.Max(0, Mathf.Min(size, Map.YVoxels - Y * size));
                int chunkD = Map.ZVoxels;

                List<Vector3> exactVerts = new List<Vector3>();
                List<Vector2> exactUvs = new List<Vector2>();
                List<Color32> exactColors = new List<Color32>();
                List<int> frontTriangles = new List<int>();
                List<int> sideTriangles = new List<int>();

                // v32 deliberately does NOT turn decorative LevelTexture depth bands
                // into independent 3D front sheets. LevelTexture only contains the
                // visible pixel, not hidden artwork behind it, so moving those sheets
                // tears the room into strips. Rendering keeps the exact live LevelTexture
                // flat; this mesh contains only newly exposed structural side walls.

                int structuralWalls = 0;
                Vector2 projectionAnchor = Map.GetActiveProjectionAnchorLocal();

                // Only expose walls on actual tile-to-air structural boundaries.
                // Internal boundaries between two solid/floor/slope tiles are continuous
                // terrain and must not turn decorative pixel-depth variation into geometry.
                const int sideWallDepthThreshold = 2;
                const int maxSideWallDepthSpan = 10;

                int mapChunkX0 = X * size;
                int mapChunkY0 = Y * size;
                int mapChunkX1 = mapChunkX0 + chunkW;
                int mapChunkY1 = mapChunkY0 + chunkH;
                int worldChunkX0 = Map.WorldOriginPixels.x + mapChunkX0;
                int worldChunkY0 = Map.WorldOriginPixels.y + mapChunkY0;
                int worldChunkX1 = Map.WorldOriginPixels.x + mapChunkX1;
                int worldChunkY1 = Map.WorldOriginPixels.y + mapChunkY1;

                // Vertical tile boundaries (walls facing left/right).
                int firstWorldBoundaryX = Mathf.CeilToInt(worldChunkX0 / 20f) * 20;
                for (int worldBoundaryX = firstWorldBoundaryX;
                    worldBoundaryX < worldChunkX1;
                    worldBoundaryX += 20)
                {
                    int leftTileX = Mathf.FloorToInt((worldBoundaryX - 1) / 20f);
                    int rightTileX = Mathf.FloorToInt(worldBoundaryX / 20f);
                    int firstTileY = Mathf.FloorToInt(worldChunkY0 / 20f);
                    int lastTileY = Mathf.FloorToInt((worldChunkY1 - 1) / 20f);

                    for (int tileY = firstTileY; tileY <= lastTileY; tileY++)
                    {
                        bool leftStructural = IsStructuralTile(leftTileX, tileY);
                        bool rightStructural = IsStructuralTile(rightTileX, tileY);
                        if (leftStructural == rightStructural)
                            continue;

                        int segWorldY0 = Mathf.Max(worldChunkY0, tileY * 20);
                        int segWorldY1 = Mathf.Min(worldChunkY1, (tileY + 1) * 20);
                        if (segWorldY1 <= segWorldY0)
                            continue;

                        int mapBoundaryX = worldBoundaryX - Map.WorldOriginPixels.x;
                        int mapY0 = segWorldY0 - Map.WorldOriginPixels.y;
                        int mapY1 = segWorldY1 - Map.WorldOriginPixels.y;
                        int structuralSampleX = mapBoundaryX + (leftStructural ? -1 : 0);
                        int neighbourSampleX = mapBoundaryX + (leftStructural ? 0 : -1);

                        int structuralDepth = SampleVerticalEdgeDepth(structuralSampleX, mapY0, mapY1);
                        int neighbourDepth = SampleVerticalEdgeDepth(neighbourSampleX, mapY0, mapY1);

                        // A visible side wall exists only when the structural tile is
                        // actually in front of the adjacent authored image. If artwork on
                        // the non-structural side is closer, drawing a wall would punch a
                        // random grey strip through valid room detail.
                        if (structuralDepth >= neighbourDepth)
                            continue;

                        int farDepth = Mathf.Min(chunkD,
                            Mathf.Min(neighbourDepth, structuralDepth + maxSideWallDepthSpan));
                        if (farDepth - structuralDepth < sideWallDepthThreshold)
                            continue;

                        int localBoundaryX = mapBoundaryX - mapChunkX0;
                        int localY0 = mapY0 - mapChunkY0;
                        int localY1 = mapY1 - mapChunkY0;
                        int ownerMapY = Mathf.Clamp((mapY0 + mapY1 - 1) / 2, 0, Map.YVoxels - 1);
                        int ownerMapX = Mathf.Clamp(structuralSampleX, 0, Map.XVoxels - 1);

                        Color32 nearColor = EncodeSideWallColor(ownerMapX, ownerMapY, structuralDepth);
                        Color32 farColor = EncodeSideWallColor(ownerMapX, ownerMapY, Mathf.Max(structuralDepth, farDepth - 1));

                        AddSideQuad(
                            exactVerts, exactUvs, exactColors, sideTriangles,
                            CompensatedPoint(localBoundaryX, localY0, structuralDepth, projectionAnchor),
                            CompensatedPoint(localBoundaryX, localY1, structuralDepth, projectionAnchor),
                            CompensatedPoint(localBoundaryX, localY1, farDepth, projectionAnchor),
                            CompensatedPoint(localBoundaryX, localY0, farDepth, projectionAnchor),
                            nearColor, nearColor, farColor, farColor);
                        structuralWalls++;
                    }
                }

                // Horizontal tile boundaries (walls facing up/down).
                int firstWorldBoundaryY = Mathf.CeilToInt(worldChunkY0 / 20f) * 20;
                for (int worldBoundaryY = firstWorldBoundaryY;
                    worldBoundaryY < worldChunkY1;
                    worldBoundaryY += 20)
                {
                    int bottomTileY = Mathf.FloorToInt((worldBoundaryY - 1) / 20f);
                    int topTileY = Mathf.FloorToInt(worldBoundaryY / 20f);
                    int firstTileX = Mathf.FloorToInt(worldChunkX0 / 20f);
                    int lastTileX = Mathf.FloorToInt((worldChunkX1 - 1) / 20f);

                    for (int tileX = firstTileX; tileX <= lastTileX; tileX++)
                    {
                        bool bottomStructural = IsStructuralTile(tileX, bottomTileY);
                        bool topStructural = IsStructuralTile(tileX, topTileY);
                        if (bottomStructural == topStructural)
                            continue;

                        int segWorldX0 = Mathf.Max(worldChunkX0, tileX * 20);
                        int segWorldX1 = Mathf.Min(worldChunkX1, (tileX + 1) * 20);
                        if (segWorldX1 <= segWorldX0)
                            continue;

                        int mapBoundaryY = worldBoundaryY - Map.WorldOriginPixels.y;
                        int mapX0 = segWorldX0 - Map.WorldOriginPixels.x;
                        int mapX1 = segWorldX1 - Map.WorldOriginPixels.x;
                        int structuralSampleY = mapBoundaryY + (bottomStructural ? -1 : 0);
                        int neighbourSampleY = mapBoundaryY + (bottomStructural ? 0 : -1);

                        int structuralDepth = SampleHorizontalEdgeDepth(structuralSampleY, mapX0, mapX1);
                        int neighbourDepth = SampleHorizontalEdgeDepth(neighbourSampleY, mapX0, mapX1);
                        if (structuralDepth >= neighbourDepth)
                            continue;

                        int farDepth = Mathf.Min(chunkD,
                            Mathf.Min(neighbourDepth, structuralDepth + maxSideWallDepthSpan));
                        if (farDepth - structuralDepth < sideWallDepthThreshold)
                            continue;

                        int localBoundaryY = mapBoundaryY - mapChunkY0;
                        int localX0 = mapX0 - mapChunkX0;
                        int localX1 = mapX1 - mapChunkX0;
                        int ownerMapX = Mathf.Clamp((mapX0 + mapX1 - 1) / 2, 0, Map.XVoxels - 1);
                        int ownerMapY = Mathf.Clamp(structuralSampleY, 0, Map.YVoxels - 1);

                        Color32 nearColor = EncodeSideWallColor(ownerMapX, ownerMapY, structuralDepth);
                        Color32 farColor = EncodeSideWallColor(ownerMapX, ownerMapY, Mathf.Max(structuralDepth, farDepth - 1));

                        AddSideQuad(
                            exactVerts, exactUvs, exactColors, sideTriangles,
                            CompensatedPoint(localX1, localBoundaryY, structuralDepth, projectionAnchor),
                            CompensatedPoint(localX0, localBoundaryY, structuralDepth, projectionAnchor),
                            CompensatedPoint(localX0, localBoundaryY, farDepth, projectionAnchor),
                            CompensatedPoint(localX1, localBoundaryY, farDepth, projectionAnchor),
                            nearColor, nearColor, farColor, farColor);
                        structuralWalls++;
                    }
                }

                Mesh exactMesh = new Mesh();
                exactMesh.name = "LevelTexture Tile-Edge Structural Sides v32 (" + X + ", " + Y + ")";
                if (exactVerts.Count > 65000)
                    exactMesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;

                exactMesh.vertices = exactVerts.ToArray();
                exactMesh.uv = exactUvs.ToArray();
                exactMesh.colors32 = exactColors.ToArray();
                exactMesh.subMeshCount = 2;
                exactMesh.SetTriangles(frontTriangles.ToArray(), 0);
                exactMesh.SetTriangles(sideTriangles.ToArray(), 1);
                exactMesh.RecalculateBounds();
                Mesh = exactMesh;
                exactMesh.UploadMeshData(true);

                if (!meshLogWritten)
                {
                    meshLogWritten = true;
                    Plugin.Log.LogInfo(
                        "VoxelWorld: exact LevelTexture v32 mesh chunk=" + X + "," + Y +
                        ", vertices=" + exactMesh.vertexCount +
                        ", frontTriangles=" + (frontTriangles.Count / 3) +
                        ", sideTriangles=" + (sideTriangles.Count / 3) +
                        ", structuralWalls=" + structuralWalls +
                        ", detailMode=flat-authored-front" +
                        ", sidewalls=tile-edge-depth-delta-only" +
                        ", sideWallDepthThreshold=2, maxDepthSpan=10, stableGeometryAnchorCamera=0, perspectiveCompensation=true, readable=false");
                }
            }

            private Vector2 AtlasUV(float mapLocalX, float mapLocalY)
            {
                return new Vector2(
                    Mathf.Clamp01(mapLocalX / Mathf.Max(1f, Map.XVoxels)),
                    Mathf.Clamp01(mapLocalY / Mathf.Max(1f, Map.YVoxels)));
            }

            private bool IsStructuralTile(int tileX, int tileY)
            {
                if (tileX < 0 || tileY < 0
                    || tileX >= Map.room.abstractRoom.size.x
                    || tileY >= Map.room.abstractRoom.size.y)
                    return false;

                Room.Tile.TerrainType terrain = Map.room.GetTile(tileX, tileY).Terrain;
                return terrain == Room.Tile.TerrainType.Solid
                    || terrain == Room.Tile.TerrainType.Floor
                    || terrain == Room.Tile.TerrainType.Slope;
            }

            private static int Median3(int a, int b, int c)
            {
                if (a > b) { int t = a; a = b; b = t; }
                if (b > c) { int t = b; b = c; c = t; }
                if (a > b) { int t = a; a = b; b = t; }
                return b;
            }

            private int SampleVerticalEdgeDepth(int mapX, int mapY0, int mapY1)
            {
                if (mapY1 <= mapY0)
                    return Map.ZVoxels;
                int span = mapY1 - mapY0;
                int yA = mapY0 + Mathf.Clamp(span / 4, 0, span - 1);
                int yB = mapY0 + Mathf.Clamp(span / 2, 0, span - 1);
                int yC = mapY0 + Mathf.Clamp((span * 3) / 4, 0, span - 1);
                return Median3(
                    GetWorldSurfaceDepth(mapX, yA),
                    GetWorldSurfaceDepth(mapX, yB),
                    GetWorldSurfaceDepth(mapX, yC));
            }

            private int SampleHorizontalEdgeDepth(int mapY, int mapX0, int mapX1)
            {
                if (mapX1 <= mapX0)
                    return Map.ZVoxels;
                int span = mapX1 - mapX0;
                int xA = mapX0 + Mathf.Clamp(span / 4, 0, span - 1);
                int xB = mapX0 + Mathf.Clamp(span / 2, 0, span - 1);
                int xC = mapX0 + Mathf.Clamp((span * 3) / 4, 0, span - 1);
                return Median3(
                    GetWorldSurfaceDepth(xA, mapY),
                    GetWorldSurfaceDepth(xB, mapY),
                    GetWorldSurfaceDepth(xC, mapY));
            }

            private bool IsStructuralPixel(int mapLocalX, int mapLocalY)
            {
                int worldX = Map.WorldOriginPixels.x + mapLocalX;
                int worldY = Map.WorldOriginPixels.y + mapLocalY;
                int tileX = Mathf.FloorToInt(worldX / 20f);
                int tileY = Mathf.FloorToInt(worldY / 20f);

                if (tileX < 0 || tileY < 0
                    || tileX >= Map.room.abstractRoom.size.x
                    || tileY >= Map.room.abstractRoom.size.y)
                    return false;

                Room.Tile.TerrainType terrain = Map.room.GetTile(tileX, tileY).Terrain;
                return terrain == Room.Tile.TerrainType.Solid
                    || terrain == Room.Tile.TerrainType.Floor
                    || terrain == Room.Tile.TerrainType.Slope;
            }

            private static void AddFrontQuad(
                List<Vector3> vertices,
                List<Vector2> uvs,
                List<Color32> colors,
                List<int> triangles,
                Vector3 a,
                Vector3 b,
                Vector3 c,
                Vector3 d,
                Vector2 uvA,
                Vector2 uvB,
                Vector2 uvC,
                Vector2 uvD)
            {
                int first = vertices.Count;
                vertices.Add(a);
                vertices.Add(b);
                vertices.Add(c);
                vertices.Add(d);
                uvs.Add(uvA);
                uvs.Add(uvB);
                uvs.Add(uvC);
                uvs.Add(uvD);
                Color32 white = new Color32(255, 255, 255, 255);
                colors.Add(white);
                colors.Add(white);
                colors.Add(white);
                colors.Add(white);

                triangles.Add(first);
                triangles.Add(first + 1);
                triangles.Add(first + 2);
                triangles.Add(first);
                triangles.Add(first + 2);
                triangles.Add(first + 3);
            }

            private static void AddSideQuad(
                List<Vector3> vertices,
                List<Vector2> uvs,
                List<Color32> colors,
                List<int> triangles,
                Vector3 a,
                Vector3 b,
                Vector3 c,
                Vector3 d,
                Color32 colorA,
                Color32 colorB,
                Color32 colorC,
                Color32 colorD)
            {
                int first = vertices.Count;
                vertices.Add(a);
                vertices.Add(b);
                vertices.Add(c);
                vertices.Add(d);
                uvs.Add(Vector2.zero);
                uvs.Add(Vector2.zero);
                uvs.Add(Vector2.zero);
                uvs.Add(Vector2.zero);
                colors.Add(colorA);
                colors.Add(colorB);
                colors.Add(colorC);
                colors.Add(colorD);

                triangles.Add(first);
                triangles.Add(first + 1);
                triangles.Add(first + 2);
                triangles.Add(first);
                triangles.Add(first + 2);
                triangles.Add(first + 3);
            }

            private int GetWorldSurfaceDepth(int worldX, int worldY)
            {
                if (worldX < 0 || worldY < 0 || worldX >= Map.XVoxels || worldY >= Map.YVoxels)
                    return 30;
                return Mathf.Clamp(
                    Map.GetDepth(worldX + Map.WorldOriginPixels.x, worldY + Map.WorldOriginPixels.y),
                    0,
                    30);
            }

            private static int GetBoundaryDepth(int[] depths, int width, int height, int x, int y)
            {
                if (x < 0 || y < 0 || x >= width || y >= height)
                    return 30;
                return depths[x + y * width];
            }

            private Vector3 CompensatedPoint(float x, float y, float z, Vector2 projectionAnchor)
            {
                // Pre-expand X/Y around the active authored camera's optical center.
                // At that camera position the structural wall collapses onto its 2D
                // boundary; CameraScroll reveals depth when moving away. v32 uses one
                // anchor for the whole mesh, avoiding per-piece camera-anchor jumps.
                float baseDistance = Mathf.Max(1f,
                    Mathf.Abs(Preferences.cameraDepth)
                    - Preferences.terrainThickness * Preferences.playLayerDepth);
                float zWorld = (z / depth) * Preferences.terrainThickness;
                float perspectiveFactor = (baseDistance + zWorld) / baseDistance;

                float mapX = X * size + x;
                float mapY = Y * size + y;
                float compensatedMapX = projectionAnchor.x + (mapX - projectionAnchor.x) * perspectiveFactor;
                float compensatedMapY = projectionAnchor.y + (mapY - projectionAnchor.y) * perspectiveFactor;

                return new Vector3(
                    (compensatedMapX - X * size) / size,
                    (compensatedMapY - Y * size) / size,
                    z / depth);
            }

            private Color32 EncodeSideWallColor(int mapLocalX, int mapLocalY, int z)
            {
                int depthIndex = Mathf.Clamp(z, 0, 29);
                Color32 source = Map.GetEncodedLevelPixelLocal(mapLocalX, mapLocalY);

                int sourceRed = source.r;
                bool litVariant = sourceRed > 90 && sourceRed <= 180;
                if (litVariant)
                    sourceRed -= 90;

                int paletteBand = -1;
                if (sourceRed >= 1 && sourceRed <= 90)
                    paletteBand = (sourceRed - 1) / 30;

                if (paletteBand < 0 || paletteBand > 2)
                {
                    byte voxel = GetWallVoxel(mapLocalX, mapLocalY, depthIndex);
                    int palette = VoxelMap.GetPaletteColor(voxel);
                    paletteBand = Mathf.Clamp(palette - 1, 0, 2);
                    litVariant = false;
                }

                int encodedRed = 1 + paletteBand * 30 + depthIndex + (litVariant ? 90 : 0);

                // Keep Rain World's authored green/blue metadata when available.
                // These channels contain effect flags/intensity; unlike the artwork
                // RGB itself they are meaningful on a newly exposed side surface.
                byte green = source.g;
                byte blue = source.b;
                if (source.r == 0 || source.r == 255 || source.a == 0)
                {
                    byte voxel = GetWallVoxel(mapLocalX, mapLocalY, depthIndex);
                    int effect = VoxelMap.GetEffectColor(voxel);
                    green = (byte)Mathf.Clamp(effect, 0, 3);
                    blue = (byte)Mathf.Clamp(
                        Mathf.RoundToInt(VoxelMap.GetEffectIntensity(voxel) * 255f),
                        0,
                        255);
                }

                return new Color32((byte)Mathf.Clamp(encodedRed, 1, 180), green, blue, 255);
            }

            private byte GetWallVoxel(int mapLocalX, int mapLocalY, int z)
            {
                if (mapLocalX < 0 || mapLocalY < 0
                    || mapLocalX >= Map.XVoxels || mapLocalY >= Map.YVoxels)
                    return 0;

                return Map.GetVoxel(
                    mapLocalX + Map.WorldOriginPixels.x,
                    mapLocalY + Map.WorldOriginPixels.y,
                    Mathf.Clamp(z, 0, 29));
            }

            private static void AddEncodedQuad(
                List<Vector3> vertices,
                List<int> triangles,
                List<Color32> colors,
                Vector3 a,
                Vector3 b,
                Vector3 c,
                Vector3 d,
                Color32 colorA,
                Color32 colorB,
                Color32 colorC,
                Color32 colorD)
            {
                int first = vertices.Count;
                vertices.Add(a);
                vertices.Add(b);
                vertices.Add(c);
                vertices.Add(d);
                colors.Add(colorA);
                colors.Add(colorB);
                colors.Add(colorC);
                colors.Add(colorD);

                triangles.Add(first);
                triangles.Add(first + 1);
                triangles.Add(first + 2);
                triangles.Add(first);
                triangles.Add(first + 2);
                triangles.Add(first + 3);
            }

            private Color GetFallbackVertexColor(Vector3 normalizedVertex)
            {
                int localX = Mathf.Clamp(Mathf.FloorToInt(normalizedVertex.x * size - 0.001f), 0, size - 1);
                int localY = Mathf.Clamp(Mathf.FloorToInt(normalizedVertex.y * size - 0.001f), 0, size - 1);
                int localZ = Mathf.Clamp(Mathf.FloorToInt(normalizedVertex.z * depth - 0.001f), 0, depth - 1);

                int worldX = Map.WorldOriginPixels.x + X * size + localX;
                int worldY = Map.WorldOriginPixels.y + Y * size + localY;
                byte voxel = FindNearestSolidVoxel(worldX, worldY, localZ);

                int palette = VoxelMap.GetPaletteColor(voxel);
                Color color;
                switch (palette)
                {
                    case 1: color = new Color(0.56f, 0.60f, 0.66f, 1f); break;
                    case 2: color = new Color(0.72f, 0.77f, 0.84f, 1f); break;
                    case 3: color = new Color(0.40f, 0.46f, 0.55f, 1f); break;
                    default: color = new Color(0.25f, 0.28f, 0.33f, 1f); break;
                }

                int effect = VoxelMap.GetEffectColor(voxel);
                float effectStrength = VoxelMap.GetEffectIntensity(voxel) * 0.45f;
                if (effectStrength > 0f)
                {
                    Color effectColor = effect == 1 ? new Color(0.95f, 0.25f, 0.85f, 1f) :
                        effect == 2 ? new Color(0.20f, 0.90f, 0.95f, 1f) :
                        new Color(0.85f, 0.85f, 0.35f, 1f);
                    color = Color.Lerp(color, effectColor, effectStrength);
                }

                // z=0 is the foreground in the voxel data. Keep every channel
                // above zero so Futile cannot treat the surface as pseudo-transparent.
                float depthShade = Mathf.Lerp(0.52f, 1f, 1f - localZ / (float)Mathf.Max(1, depth - 1));
                color.r = Mathf.Max(0.02f, color.r * depthShade);
                color.g = Mathf.Max(0.02f, color.g * depthShade);
                color.b = Mathf.Max(0.02f, color.b * depthShade);
                color.a = 1f;
                return color;
            }

            private byte FindNearestSolidVoxel(int x, int y, int z)
            {
                byte voxel = Map.GetVoxel(x, y, z);
                if (VoxelMap.GetPaletteColor(voxel) > 0) return voxel;

                int step = Mathf.Max(1, Preferences.subchunkSize / 2);
                int[] offsets = { -step, 0, step };
                for (int zi = 0; zi < offsets.Length; zi++)
                {
                    for (int yi = 0; yi < offsets.Length; yi++)
                    {
                        for (int xi = 0; xi < offsets.Length; xi++)
                        {
                            if (offsets[xi] == 0 && offsets[yi] == 0 && offsets[zi] == 0) continue;
                            voxel = Map.GetVoxel(x + offsets[xi], y + offsets[yi], z + offsets[zi]);
                            if (VoxelMap.GetPaletteColor(voxel) > 0) return voxel;
                        }
                    }
                }
                return 0;
            }

            private static bool IsSolid(IntVector3 pos, int w, int h, int d, int ox, int oy, int scsW, int scsH, int scsD, bool[] subchunks)
            {
                int x = pos.x;
                int y = pos.y;
                int z = pos.z;
                if (x < 0 || y < 0 || z < 0
                    || x >= w || y >= h || z >= d || z >= scsD) return false;
                x += ox;
                y += oy;
                if (x < 0 || y < 0
                    || x >= scsW || y >= scsH) return false;
                return subchunks[x + y * scsW + z * scsW * scsH];
            }

            private static void AddVert(Vector3 vert, int w, int h, int d)
            {
                vert.x /= w;
                vert.y /= h;
                vert.z /= d;
                int i;
                if (!vertInds.TryGetValue(vert, out i))
                {
                    i = verts.Count;
                    verts.Add(vert);
                    vertInds[vert] = i;
                }
                inds.Add(i);
            }

            private static void AddQuad(Vector3 pos, Vector3 up, Vector3 right, int w, int h, int d)
            {
                AddVert(pos, w, h, d);
                AddVert(pos + up, w, h, d);
                AddVert(pos + up + right, w, h, d);
                AddVert(pos + right, w, h, d);
            }

            private void DestroyMesh()
            {
                if (Mesh == null) return;
                TextureManager.EnqueueDeletion(Mesh);
            }

            public void Update()
            {
                if (Time.unscaledTime > lastViewed + Preferences.unloadDelay)
                    Quality = TextureQuality.Unloaded;
            }

            private void DestroyTexture()
            {
                if (Texture == null) return;
                TextureManager.EnqueueDeletion(Texture);
                Texture = null;
            }

            public enum TextureQuality
            {
                Unloaded,
                Low,
                High
            }

            ~VoxelChunk()
            {
                Quality = TextureQuality.Unloaded;
            }
        }

        private class QuadDirs
        {
            public IntVector3 normal;
            public IntVector3 up;
            public IntVector3 right;

            public QuadDirs(IntVector3 normal, IntVector3 up, IntVector3 right)
            {
                this.normal = normal;
                this.up = up;
                this.right = right;
            }
        }
    }
}
