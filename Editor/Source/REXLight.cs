using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Rain_Editor_Xtreme
{
    internal sealed class LightUndoPatch
    {
        public Rectangle Rect;
        public Bitmap Before;
    }

    internal sealed class LightUndoData
    {
        public Rectangle Rect;
        public Bitmap Before;
        public Bitmap After;
        public List<LightUndoPatch> BeforePatches;
        public bool HasBitmap;
        public bool HasParameters;
        public float AngleBefore;
        public float AngleAfter;
        public float DistanceBefore;
        public float DistanceAfter;
    }

    internal sealed class RexLightBrush : IDisposable
    {
        public string Name;
        public Bitmap MaskBitmap;
        public Bitmap Icon;

        public void Dispose()
        {
            if (MaskBitmap != null) MaskBitmap.Dispose();
            if (Icon != null) Icon.Dispose();
        }
    }

    internal sealed class RexLightBrushLibrary : IDisposable
    {
        public readonly List<RexLightBrush> Brushes = new List<RexLightBrush>();
        public string LogText = string.Empty;

        public static RexLightBrushLibrary Load()
        {
            RexLightBrushLibrary db = new RexLightBrushLibrary();
            List<string> log = new List<string>();
            try
            {
                string root = FindBundledLightDirectory();
                log.Add("Bundled light directory: " + (root ?? "<missing>"));
                if (!string.IsNullOrEmpty(root))
                {
                    string init = Path.Combine(root, "init.txt");
                    if (File.Exists(init))
                    {
                        string[] lines = File.ReadAllLines(init);
                        int i;
                        for (i = 0; i < lines.Length; i++)
                        {
                            string name = lines[i].Trim();
                            if (name.Length == 0 || name.StartsWith("#")) continue;
                            TryAddBrush(db, Path.Combine(root, name), log);
                        }
                    }
                }

                string dataLights = FindDrizzleLightsDirectory();
                log.Add("Drizzle Lights directory: " + (dataLights ?? "<missing>"));
                if (!string.IsNullOrEmpty(dataLights) && Directory.Exists(dataLights))
                {
                    string[] extra = Directory.GetFiles(dataLights);
                    Array.Sort(extra, StringComparer.OrdinalIgnoreCase);
                    int i;
                    for (i = 0; i < extra.Length; i++)
                    {
                        string ext = Path.GetExtension(extra[i]);
                        if (!string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ext, ".bmp", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (HasBrushNamed(db, Path.GetFileName(extra[i]))) continue;
                        TryAddBrush(db, extra[i], log);
                    }
                }
            }
            catch (Exception ex)
            {
                log.Add("ERROR: " + ex.ToString());
            }
            log.Add("Loaded brushes: " + db.Brushes.Count.ToString(CultureInfo.InvariantCulture));
            db.LogText = string.Join(Environment.NewLine, log.ToArray());
            WriteLog(db.LogText);
            return db;
        }

        private static string FindBundledLightDirectory()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates = new string[]
            {
                Path.GetFullPath(Path.Combine(baseDir, "..", "Assets", "light")),
                Path.Combine(baseDir, "Assets", "light"),
                Path.Combine(Environment.CurrentDirectory, "Editor", "Assets", "light"),
                Path.Combine(Environment.CurrentDirectory, "Assets", "light")
            };
            int i;
            for (i = 0; i < candidates.Length; i++)
                if (Directory.Exists(candidates[i])) return candidates[i];
            return null;
        }

        private static string FindDrizzleLightsDirectory()
        {
            try
            {
                string editorRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
                string p = Path.Combine(editorRoot, "Data", "Shared Source", "Drizzle.Data", "Lights");
                if (Directory.Exists(p)) return p;
            }
            catch { }
            return null;
        }

        private static bool HasBrushNamed(RexLightBrushLibrary db, string name)
        {
            int i;
            for (i = 0; i < db.Brushes.Count; i++)
                if (string.Equals(db.Brushes[i].Name, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void TryAddBrush(RexLightBrushLibrary db, string path, List<string> log)
        {
            try
            {
                if (!File.Exists(path))
                {
                    log.Add("Missing brush: " + path);
                    return;
                }
                RexLightBrush brush = LoadBrush(path);
                if (brush != null)
                {
                    db.Brushes.Add(brush);
                    log.Add("OK " + brush.Name);
                }
            }
            catch (Exception ex)
            {
                log.Add("Failed " + path + " :: " + ex.Message);
            }
        }

        private static RexLightBrush LoadBrush(string path)
        {
            using (Bitmap sourceFileRaw = new Bitmap(path))
            using (Bitmap sourceFile = new Bitmap(sourceFileRaw.Width, sourceFileRaw.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(sourceFile))
                {
                    g.Clear(Color.White);
                    g.DrawImageUnscaled(sourceFileRaw, 0, 0);
                }

                Rectangle crop = FindDarkBoundsFast(sourceFile);
                if (crop.Width <= 0 || crop.Height <= 0)
                    crop = new Rectangle(0, 0, Math.Max(1, sourceFile.Width), Math.Max(1, sourceFile.Height));

                Bitmap mask = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppArgb);
                BitmapData srcData = sourceFile.LockBits(crop, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int count = crop.Width * crop.Height;
                    int[] src = new int[count];
                    int[] maskOut = new int[count];
                    int y;
                    for (y = 0; y < crop.Height; y++)
                    {
                        IntPtr row = new IntPtr(srcData.Scan0.ToInt64() + y * srcData.Stride);
                        Marshal.Copy(row, src, y * crop.Width, crop.Width);
                    }
                    int i;
                    for (i = 0; i < count; i++)
                    {
                        int v = src[i];
                        int b = v & 255;
                        int g = (v >> 8) & 255;
                        int r = (v >> 16) & 255;
                        int lum = (r + g + b) / 3;
                        if (lum < 128) maskOut[i] = unchecked((int)0xFFFFFFFF);
                    }
                    WriteBitmapPixels(mask, maskOut);
                }
                finally
                {
                    sourceFile.UnlockBits(srcData);
                }

                Bitmap icon = CreateIcon(sourceFile, crop, 58, 58);
                RexLightBrush brush = new RexLightBrush();
                brush.Name = Path.GetFileName(path);
                brush.MaskBitmap = mask;
                brush.Icon = icon;
                return brush;
            }
        }

        private static void WriteBitmapPixels(Bitmap bmp, int[] pixels)
        {
            Rectangle rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int y;
                for (y = 0; y < bmp.Height; y++)
                {
                    IntPtr row = new IntPtr(data.Scan0.ToInt64() + y * data.Stride);
                    Marshal.Copy(pixels, y * bmp.Width, row, bmp.Width);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private static Rectangle FindDarkBoundsFast(Bitmap img)
        {
            Rectangle rect = new Rectangle(0, 0, img.Width, img.Height);
            BitmapData data = img.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int minX = img.Width;
                int minY = img.Height;
                int maxX = -1;
                int maxY = -1;
                int[] row = new int[img.Width];
                int y;
                for (y = 0; y < img.Height; y++)
                {
                    IntPtr ptr = new IntPtr(data.Scan0.ToInt64() + y * data.Stride);
                    Marshal.Copy(ptr, row, 0, img.Width);
                    int x;
                    for (x = 0; x < img.Width; x++)
                    {
                        int v = row[x];
                        int b = v & 255;
                        int g = (v >> 8) & 255;
                        int r = (v >> 16) & 255;
                        if (r < 250 || g < 250 || b < 250)
                        {
                            if (x < minX) minX = x;
                            if (y < minY) minY = y;
                            if (x > maxX) maxX = x;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
                if (maxX < minX || maxY < minY) return Rectangle.Empty;
                return Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
            }
            finally
            {
                img.UnlockBits(data);
            }
        }

        private static Bitmap CreateIcon(Bitmap source, Rectangle crop, int w, int h)
        {
            Bitmap icon = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(icon))
            {
                g.Clear(Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float scale = Math.Min((w - 6f) / crop.Width, (h - 6f) / crop.Height);
                float dw = crop.Width * scale;
                float dh = crop.Height * scale;
                RectangleF dst = new RectangleF((w - dw) * 0.5f, (h - dh) * 0.5f, dw, dh);
                g.DrawImage(source, dst, crop, GraphicsUnit.Pixel);
            }
            return icon;
        }

        private static void WriteLog(string text)
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "REX", "Logs");
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
                File.WriteAllText(Path.Combine(logDir, "light_load.log"), text);
            }
            catch { }
        }

        public void Dispose()
        {
            int i;
            for (i = 0; i < Brushes.Count; i++) Brushes[i].Dispose();
            Brushes.Clear();
        }
    }

    internal static class RexLightBitmapOps
    {
        public static Bitmap CreateLightMap(int roomWidthTiles, int roomHeightTiles, bool shadowed)
        {
            int w = roomWidthTiles * 20 + 300;
            int h = roomHeightTiles * 20 + 300;
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
                g.Clear(shadowed ? Color.Black : Color.White);
            return bmp;
        }

        public static void SaveCanonicalLightMap(Bitmap source, string path)
        {
            if (source == null) throw new ArgumentNullException("source");
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("Lightmap path is empty.", "path");

            Rectangle rect = new Rectangle(0, 0, source.Width, source.Height);
            Bitmap gray = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            BitmapData srcData = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData dstData = gray.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int[] row = new int[Math.Max(1, source.Width)];
                for (int y = 0; y < source.Height; y++)
                {
                    IntPtr sp = new IntPtr(srcData.Scan0.ToInt64() + y * srcData.Stride);
                    IntPtr dp = new IntPtr(dstData.Scan0.ToInt64() + y * dstData.Stride);
                    Marshal.Copy(sp, row, 0, source.Width);
                    for (int x = 0; x < source.Width; x++)
                    {
                        int v = row[x];
                        int b = v & 255;
                        int g = (v >> 8) & 255;
                        int r = (v >> 16) & 255;
                        int lum = (r + g + b) / 3;
                        row[x] = unchecked((int)(0xFF000000u | (uint)(lum << 16) | (uint)(lum << 8) | (uint)lum));
                    }
                    Marshal.Copy(row, 0, dp, source.Width);
                }
            }
            finally
            {
                source.UnlockBits(srcData);
                gray.UnlockBits(dstData);
            }

            try
            {
                // authoring/RWLE keeps the canonical canvas from being auto-cropped by placing
                // black sentinels in opposite corners before saving the companion image.
                if (gray.Width > 0 && gray.Height > 0)
                {
                    gray.SetPixel(0, 0, Color.Black);
                    gray.SetPixel(gray.Width - 1, gray.Height - 1, Color.Black);
                }
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                gray.Save(path, ImageFormat.Png);
            }
            finally
            {
                gray.Dispose();
            }
        }

        public static Bitmap LoadLightMap(string path, int roomWidthTiles, int roomHeightTiles, bool shadowed)
        {
            int w = roomWidthTiles * 20 + 300;
            int h = roomHeightTiles * 20 + 300;
            Bitmap dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                bool hasSource = !string.IsNullOrEmpty(path) && File.Exists(path);

                // IMPORTANT: match editor lightMap(levelWidth, levelHeight, image) exactly.
                // Director/authoring first crops bordering pure-white pixels, then centers that
                // cropped image on a CANONICAL WHITE canvas (room*20 + 300).
                // The old RVE code used a black canvas for every existing PNG, which permanently
                // turned vanilla lightmaps into mostly-black images after the first load/save and
                // made renderLight consume a different light plane than the canonical authoring result.
                g.Clear(hasSource ? Color.White : (shadowed ? Color.Black : Color.White));
                if (hasSource)
                {
                    using (Bitmap raw = new Bitmap(path))
                    using (Bitmap src = CropWhiteBorderLikeREX(raw))
                    {
                        int x = (w - src.Width) / 2;
                        int y = (h - src.Height) / 2;
                        g.DrawImageUnscaled(src, x, y);
                    }
                }
            }
            return dst;
        }

        private static Bitmap CropWhiteBorderLikeREX(Bitmap source)
        {
            // Exact semantic used by the source asset crop contract: bordering pixels
            // are considered empty only when RGB is pure white; alpha does not matter.
            int minX = source.Width, minY = source.Height, maxX = -1, maxY = -1;
            for (int y = 0; y < source.Height; y++)
            {
                for (int x = 0; x < source.Width; x++)
                {
                    Color c = source.GetPixel(x, y);
                    if (c.R == 255 && c.G == 255 && c.B == 255) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            if (maxX < minX || maxY < minY) return new Bitmap(source);
            if (minX == 0 && minY == 0 && maxX == source.Width - 1 && maxY == source.Height - 1)
                return new Bitmap(source);
            Rectangle r = Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
            return source.Clone(r, PixelFormat.Format32bppArgb);
        }

        public static void BuildLightOverlays(Bitmap lightMap, out Bitmap redOverlay, out Bitmap shadowOverlay)
        {
            redOverlay = null;
            shadowOverlay = null;
            if (lightMap == null) return;
            redOverlay = new Bitmap(lightMap.Width, lightMap.Height, PixelFormat.Format32bppArgb);
            shadowOverlay = new Bitmap(lightMap.Width, lightMap.Height, PixelFormat.Format32bppArgb);
            UpdateLightOverlays(lightMap, redOverlay, shadowOverlay, new Rectangle(0, 0, lightMap.Width, lightMap.Height));
        }

        public static Bitmap BuildRedOverlay(Bitmap lightMap)
        {
            if (lightMap == null) return null;
            Bitmap overlay = new Bitmap(lightMap.Width, lightMap.Height, PixelFormat.Format32bppArgb);
            UpdateRedOverlay(lightMap, overlay, new Rectangle(0, 0, lightMap.Width, lightMap.Height));
            return overlay;
        }

        public static Bitmap BuildShadowOverlay(Bitmap lightMap)
        {
            if (lightMap == null) return null;
            Bitmap overlay = new Bitmap(lightMap.Width, lightMap.Height, PixelFormat.Format32bppArgb);
            UpdateShadowOverlay(lightMap, overlay, new Rectangle(0, 0, lightMap.Width, lightMap.Height));
            return overlay;
        }

        public static void UpdateRedOverlay(Bitmap lightMap, Bitmap overlay, Rectangle rect)
        {
            UpdateOverlayCore(lightMap, overlay, rect, true);
        }

        public static void UpdateShadowOverlay(Bitmap lightMap, Bitmap overlay, Rectangle rect)
        {
            UpdateOverlayCore(lightMap, overlay, rect, false);
        }

        public static void UpdateLightOverlays(Bitmap lightMap, Bitmap redOverlay, Bitmap shadowOverlay, Rectangle rect)
        {
            if (lightMap == null) return;
            rect.Intersect(new Rectangle(0, 0, lightMap.Width, lightMap.Height));
            if (rect.Width <= 0 || rect.Height <= 0) return;
            if (redOverlay == null && shadowOverlay == null) return;
            if (redOverlay == null) { UpdateOverlayCore(lightMap, shadowOverlay, rect, false); return; }
            if (shadowOverlay == null) { UpdateOverlayCore(lightMap, redOverlay, rect, true); return; }

            BitmapData s = lightMap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData rd = redOverlay.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            BitmapData sd = shadowOverlay.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int[] src = new int[rect.Width];
                int[] red = new int[rect.Width];
                int[] shadow = new int[rect.Width];
                int y;
                for (y = 0; y < rect.Height; y++)
                {
                    IntPtr sp = new IntPtr(s.Scan0.ToInt64() + y * s.Stride);
                    IntPtr rp = new IntPtr(rd.Scan0.ToInt64() + y * rd.Stride);
                    IntPtr hp = new IntPtr(sd.Scan0.ToInt64() + y * sd.Stride);
                    Marshal.Copy(sp, src, 0, rect.Width);
                    int x;
                    for (x = 0; x < rect.Width; x++)
                    {
                        int v = src[x];
                        int b = v & 255;
                        int g = (v >> 8) & 255;
                        int r = (v >> 16) & 255;
                        int lum = (r + g + b) / 3;
                        int inv = 255 - lum;
                        red[x] = ((inv * 110 / 255) << 24) | (255 << 16);
                        shadow[x] = (inv * 80 / 255) << 24;
                    }
                    Marshal.Copy(red, 0, rp, rect.Width);
                    Marshal.Copy(shadow, 0, hp, rect.Width);
                }
            }
            finally
            {
                lightMap.UnlockBits(s);
                redOverlay.UnlockBits(rd);
                shadowOverlay.UnlockBits(sd);
            }
        }

        private static void UpdateOverlayCore(Bitmap lightMap, Bitmap overlay, Rectangle rect, bool red)
        {
            if (lightMap == null || overlay == null) return;
            rect.Intersect(new Rectangle(0, 0, lightMap.Width, lightMap.Height));
            if (rect.Width <= 0 || rect.Height <= 0) return;

            BitmapData s = lightMap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData d = overlay.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int[] src = new int[rect.Width];
                int[] dst = new int[rect.Width];
                int maxAlpha = red ? 110 : 80;
                int rgb = red ? (255 << 16) : 0;
                int y;
                for (y = 0; y < rect.Height; y++)
                {
                    IntPtr sp = new IntPtr(s.Scan0.ToInt64() + y * s.Stride);
                    IntPtr dp = new IntPtr(d.Scan0.ToInt64() + y * d.Stride);
                    Marshal.Copy(sp, src, 0, rect.Width);
                    int x;
                    for (x = 0; x < rect.Width; x++)
                    {
                        int v = src[x];
                        int b = v & 255;
                        int g = (v >> 8) & 255;
                        int r = (v >> 16) & 255;
                        int lum = (r + g + b) / 3;
                        int a = (255 - lum) * maxAlpha / 255;
                        dst[x] = (a << 24) | rgb;
                    }
                    Marshal.Copy(dst, 0, dp, rect.Width);
                }
            }
            finally
            {
                lightMap.UnlockBits(s);
                overlay.UnlockBits(d);
            }
        }

        public static Bitmap BuildTransformedStamp(RexLightBrush brush, float width, float height, float rotationDeg, bool erase)
        {
            if (brush == null || brush.MaskBitmap == null) return null;
            width = Math.Max(1f, width);
            height = Math.Max(1f, height);
            float rad = rotationDeg * (float)Math.PI / 180f;
            float c = Math.Abs((float)Math.Cos(rad));
            float s = Math.Abs((float)Math.Sin(rad));
            int boundW = Math.Max(1, (int)Math.Ceiling(width * c + height * s) + 4);
            int boundH = Math.Max(1, (int)Math.Ceiling(width * s + height * c) + 4);
            Bitmap dst = new Bitmap(boundW, boundH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TranslateTransform(boundW * 0.5f, boundH * 0.5f);
                g.RotateTransform(rotationDeg);
                RectangleF target = new RectangleF(-width * 0.5f, -height * 0.5f, width, height);
                if (erase)
                {
                    g.DrawImage(brush.MaskBitmap, target, new RectangleF(0, 0, brush.MaskBitmap.Width, brush.MaskBitmap.Height), GraphicsUnit.Pixel);
                }
                else
                {
                    using (ImageAttributes attr = CreateTintAttributes(Color.Black))
                        g.DrawImage(brush.MaskBitmap, Rectangle.Round(target), 0, 0, brush.MaskBitmap.Width, brush.MaskBitmap.Height, GraphicsUnit.Pixel, attr);
                }
            }
            return dst;
        }

        public static Rectangle StampPrepared(Graphics g, Bitmap lightMap, Bitmap stamp, float centerX, float centerY)
        {
            if (g == null || lightMap == null || stamp == null) return Rectangle.Empty;
            int x = (int)Math.Round(centerX - stamp.Width * 0.5f);
            int y = (int)Math.Round(centerY - stamp.Height * 0.5f);
            Rectangle dirty = new Rectangle(x, y, stamp.Width, stamp.Height);
            dirty.Intersect(new Rectangle(0, 0, lightMap.Width, lightMap.Height));
            if (dirty.Width <= 0 || dirty.Height <= 0) return Rectangle.Empty;
            g.DrawImageUnscaled(stamp, x, y);
            return dirty;
        }

        // Erasing Light is semantically different from drawing another translucent image:
        // it must restore the committed authoring lightmap toward canonical WHITE.  The old
        // prepared-stamp path relied on a second GDI+ SourceOver pass. That looks correct for
        // painting black, but it can leave already-dark destination pixels effectively stale
        // after cached/rotated erase stamps. Do the alpha blend explicitly so every renderer
        // (edit view, runtime terrain light texture, Preview and normal Drizzle render) sees the
        // same destructive white restore in LightMapBitmap.
        public static Rectangle ErasePreparedToWhite(Bitmap lightMap, Bitmap stamp, float centerX, float centerY)
        {
            List<PointF> one = new List<PointF>(1);
            one.Add(new PointF(centerX, centerY));
            return ErasePreparedToWhiteBatch(lightMap, stamp, one);
        }

        public static Rectangle ErasePreparedToWhiteBatch(Bitmap lightMap, Bitmap stamp, IList<PointF> centers)
        {
            if (lightMap == null || stamp == null || centers == null || centers.Count == 0) return Rectangle.Empty;
            Rectangle mapBounds = new Rectangle(0, 0, lightMap.Width, lightMap.Height);
            Rectangle dirty = Rectangle.Empty;
            bool hasDirty = false;
            int[] stampXs = new int[centers.Count];
            int[] stampYs = new int[centers.Count];
            for (int i = 0; i < centers.Count; i++)
            {
                int sx = (int)Math.Round(centers[i].X - stamp.Width * 0.5f);
                int sy = (int)Math.Round(centers[i].Y - stamp.Height * 0.5f);
                stampXs[i] = sx;
                stampYs[i] = sy;
                Rectangle r = new Rectangle(sx, sy, stamp.Width, stamp.Height);
                r.Intersect(mapBounds);
                if (r.Width <= 0 || r.Height <= 0) continue;
                dirty = hasDirty ? Rectangle.Union(dirty, r) : r;
                hasDirty = true;
            }
            if (!hasDirty) return Rectangle.Empty;

            Rectangle stampRect = new Rectangle(0, 0, stamp.Width, stamp.Height);
            BitmapData srcData = stamp.LockBits(stampRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData dstData = lightMap.LockBits(dirty, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int[] src = new int[stamp.Width * stamp.Height];
                int[] row = new int[Math.Max(stamp.Width, dirty.Width)];
                for (int y = 0; y < stamp.Height; y++)
                {
                    IntPtr sp = new IntPtr(srcData.Scan0.ToInt64() + y * srcData.Stride);
                    Marshal.Copy(sp, row, 0, stamp.Width);
                    Array.Copy(row, 0, src, y * stamp.Width, stamp.Width);
                }

                int[] dst = new int[dirty.Width * dirty.Height];
                for (int y = 0; y < dirty.Height; y++)
                {
                    IntPtr dp = new IntPtr(dstData.Scan0.ToInt64() + y * dstData.Stride);
                    Marshal.Copy(dp, row, 0, dirty.Width);
                    Array.Copy(row, 0, dst, y * dirty.Width, dirty.Width);
                }

                for (int ci = 0; ci < centers.Count; ci++)
                {
                    int baseX = stampXs[ci] - dirty.X;
                    int baseY = stampYs[ci] - dirty.Y;
                    int minSx = Math.Max(0, -baseX);
                    int minSy = Math.Max(0, -baseY);
                    int maxSx = Math.Min(stamp.Width, dirty.Width - baseX);
                    int maxSy = Math.Min(stamp.Height, dirty.Height - baseY);
                    if (minSx >= maxSx || minSy >= maxSy) continue;
                    for (int sy = minSy; sy < maxSy; sy++)
                    {
                        int srcRow = sy * stamp.Width;
                        int dstRow = (baseY + sy) * dirty.Width + baseX;
                        for (int sx = minSx; sx < maxSx; sx++)
                        {
                            int a = (src[srcRow + sx] >> 24) & 255;
                            if (a <= 0) continue;
                            int di = dstRow + sx;
                            if (a >= 255)
                            {
                                dst[di] = unchecked((int)0xFFFFFFFFu);
                                continue;
                            }
                            int v = dst[di];
                            int b = v & 255;
                            int g = (v >> 8) & 255;
                            int r = (v >> 16) & 255;
                            b += ((255 - b) * a + 127) / 255;
                            g += ((255 - g) * a + 127) / 255;
                            r += ((255 - r) * a + 127) / 255;
                            dst[di] = unchecked((int)(0xFF000000u | (uint)(r << 16) | (uint)(g << 8) | (uint)b));
                        }
                    }
                }

                for (int y = 0; y < dirty.Height; y++)
                {
                    Array.Copy(dst, y * dirty.Width, row, 0, dirty.Width);
                    IntPtr dp = new IntPtr(dstData.Scan0.ToInt64() + y * dstData.Stride);
                    Marshal.Copy(row, 0, dp, dirty.Width);
                }
            }
            finally
            {
                stamp.UnlockBits(srcData);
                lightMap.UnlockBits(dstData);
            }
            return dirty;
        }

        public static Rectangle GetStampBounds(Bitmap lightMap, float centerX, float centerY, float width, float height, float rotationDeg)
        {
            if (lightMap == null) return Rectangle.Empty;
            width = Math.Max(1f, width);
            height = Math.Max(1f, height);
            float rad = rotationDeg * (float)Math.PI / 180f;
            float c = Math.Abs((float)Math.Cos(rad));
            float s = Math.Abs((float)Math.Sin(rad));
            int boundW = (int)Math.Ceiling(width * c + height * s) + 6;
            int boundH = (int)Math.Ceiling(width * s + height * c) + 6;
            Rectangle dirty = new Rectangle((int)Math.Floor(centerX - boundW * 0.5f), (int)Math.Floor(centerY - boundH * 0.5f), boundW, boundH);
            dirty.Intersect(new Rectangle(0, 0, lightMap.Width, lightMap.Height));
            return dirty;
        }

        public static Rectangle Stamp(Bitmap lightMap, RexLightBrush brush, float centerX, float centerY, float width, float height, float rotationDeg, bool erase)
        {
            if (lightMap == null || brush == null) return Rectangle.Empty;
            width = Math.Max(1f, width);
            height = Math.Max(1f, height);
            Bitmap tex = brush.MaskBitmap;
            Rectangle dirty = GetStampBounds(lightMap, centerX, centerY, width, height, rotationDeg);

            using (Graphics g = Graphics.FromImage(lightMap))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.CompositingMode = CompositingMode.SourceOver;
                GraphicsState st = g.Save();
                g.TranslateTransform(centerX, centerY);
                g.RotateTransform(rotationDeg);
                RectangleF dst = new RectangleF(-width * 0.5f, -height * 0.5f, width, height);
                Rectangle dstI = Rectangle.Round(dst);
                if (erase)
                {
                    g.DrawImage(tex, dstI, 0, 0, tex.Width, tex.Height, GraphicsUnit.Pixel);
                }
                else
                {
                    using (ImageAttributes attr = CreateTintAttributes(Color.Black))
                        g.DrawImage(tex, dstI, 0, 0, tex.Width, tex.Height, GraphicsUnit.Pixel, attr);
                }
                g.Restore(st);
            }
            return dirty;
        }

        public static Bitmap CreateTintedCopy(Bitmap source, Color color)
        {
            if (source == null) return null;
            Bitmap dst = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(dst))
            using (ImageAttributes attr = CreateTintAttributes(color))
            {
                g.Clear(Color.Transparent);
                g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attr);
            }
            return dst;
        }

        public static ImageAttributes CreateTintAttributes(Color color)
        {
            float rf = color.R / 255f;
            float gf = color.G / 255f;
            float bf = color.B / 255f;
            float af = color.A / 255f;
            ColorMatrix matrix = new ColorMatrix(new float[][]
            {
                new float[] { rf, 0f, 0f, 0f, 0f },
                new float[] { 0f, gf, 0f, 0f, 0f },
                new float[] { 0f, 0f, bf, 0f, 0f },
                new float[] { 0f, 0f, 0f, af, 0f },
                new float[] { 0f, 0f, 0f, 0f, 1f }
            });
            ImageAttributes attr = new ImageAttributes();
            attr.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
            return attr;
        }

        public static Bitmap CropClone(Bitmap src, Rectangle rect)
        {
            if (src == null) return null;
            rect.Intersect(new Rectangle(0, 0, src.Width, src.Height));
            if (rect.Width <= 0 || rect.Height <= 0) return null;
            return src.Clone(rect, PixelFormat.Format32bppArgb);
        }

        public static void Paste(Bitmap dst, Bitmap src, Rectangle rect)
        {
            if (dst == null || src == null) return;
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImageUnscaled(src, rect.X, rect.Y);
            }
        }
    }

    internal sealed class LightRingControl : Control
    {
        private readonly MainForm host;
        private bool dragging;

        public LightRingControl(MainForm owner)
        {
            host = owner;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(35, 36, 39);
            Size = new Size(220, 160);
            Cursor = Cursors.Cross;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float maxR = Math.Min(70f, Math.Min(ClientSize.Width * 0.42f, ClientSize.Height * 0.42f));
            float minR = 8f;
            float dist = host.GetLightDistanceValue();
            float radius = (dist - 1f) / 9f * (maxR - minR) + minR;
            float centerRadius = (5f - 1f) / 9f * (maxR - minR) + minR;
            PointF center = new PointF(ClientSize.Width * 0.5f, ClientSize.Height * 0.5f);
            using (Pen p = new Pen(Color.Gainsboro, 1.5f))
            {
                e.Graphics.DrawEllipse(p, center.X - centerRadius, center.Y - centerRadius, centerRadius * 2f, centerRadius * 2f);
                e.Graphics.DrawEllipse(p, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
            }
            float corrected = (host.GetLightAngleDegrees() + 90f) * (float)Math.PI / 180f;
            PointF dot = new PointF(center.X + (float)Math.Cos(corrected) * radius, center.Y + (float)Math.Sin(corrected) * radius);
            using (Brush b = new SolidBrush(Color.White))
                e.Graphics.FillEllipse(b, dot.X - 6f, dot.Y - 6f, 12f, 12f);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            Capture = true;
            host.BeginLightParameterUndo();
            ApplyMouse(e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) ApplyMouse(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!dragging || e.Button != MouseButtons.Left) return;
            ApplyMouse(e.Location);
            dragging = false;
            Capture = false;
            host.CommitLightParameterUndo();
        }

        private void ApplyMouse(Point p)
        {
            float maxR = Math.Min(70f, Math.Min(ClientSize.Width * 0.42f, ClientSize.Height * 0.42f));
            float minR = 8f;
            float cx = ClientSize.Width * 0.5f;
            float cy = ClientSize.Height * 0.5f;
            float dx = p.X - cx;
            float dy = p.Y - cy;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            float angle = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI - 90.0);
            while (angle < 0f) angle += 360f;
            while (angle >= 360f) angle -= 360f;
            float dist = (len - minR) / Math.Max(1f, maxR - minR) * 9f + 1f;
            if (dist < 1f) dist = 1f;
            if (dist > 10f) dist = 10f;
            host.SetLightAngleDistanceFromRing(angle, dist);
            Invalidate();
        }
    }
}
