using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Rain_Editor_Xtreme;

// REX 0.3.690 (fix bundle 2026-10-24): every World Editor Rendered source is decoded by GDI+,
// which is native code. A truncated/corrupt camera PNG, half-written cached BMP or unusual
// palette file used to reach System.Drawing.Bitmap and could abort the whole process with an
// AccessViolation inside GDI+ - no managed exception, no managed log, instant process death.
// This guard validates the encoded pixel data in pure managed code BEFORE GDI+ ever sees the
// file. Rejected files return null and the callers degrade gracefully (placeholder/error text)
// instead of crashing.
internal static class RexImageGuard
{
    private const int MaxImageFileBytes = 256 * 1024 * 1024;  // cameras/palettes are far below this
    private const int MaxImageDimension = 16384;              // D3D11/ImGui practical bound

    // Load a 32bpp ARGB bitmap only after validation proves the encoded data is complete and
    // decodable. Returns null (with reason) instead of invoking GDI+ on rejected content.
    // allowJpeg is call-compatibility only: PNG/BMP/JPEG/GIF are all structurally validated
    // regardless of it (built-in CreatureHover assets are GIF89a files named .png).
    public static System.Drawing.Bitmap TryLoadBitmap32(string path, bool allowJpeg, out string rejectReason)
    {
        rejectReason = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            { rejectReason = "file missing"; return null; }
            var f = new FileInfo(path);
            if (f.Length <= 16) { rejectReason = "file too small"; return null; }
            if (f.Length > MaxImageFileBytes) { rejectReason = "file too large (" + f.Length + " bytes)"; return null; }

            if (!ValidateFile(path, allowJpeg, out _, out _, out rejectReason)) return null;
            using var src = new System.Drawing.Bitmap(path);
            if (src.Width <= 0 || src.Height <= 0 || src.Width > MaxImageDimension || src.Height > MaxImageDimension)
            { rejectReason = $"decoder produced invalid dimensions {src.Width}x{src.Height}"; return null; }
            return src.Clone(new System.Drawing.Rectangle(0, 0, src.Width, src.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }
        catch (Exception ex)
        {
            rejectReason = "decode failed: " + ex.Message;
            return null;
        }
    }

    // Validate an image in managed code (exact data-length check) without using GDI+.
    // Accepts every container GDI+ historically parsed in this codebase: PNG, BMP, JPEG and
    // GIF (several built-in CreatureHover assets are GIF89a files named .png). The protection
    // comes from structural validation, not from rejecting formats. allowJpeg is kept for call
    // compatibility and no longer gates anything.
    public static bool ValidateFile(string path, bool allowJpeg, out int width, out int height, out string rejectReason)
    {
        width = height = 0; rejectReason = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { rejectReason = "file missing"; return false; }
            var f = new FileInfo(path);
            if (f.Length <= 16) { rejectReason = "file too small"; return false; }
            if (f.Length > MaxImageFileBytes) { rejectReason = "file too large"; return false; }

            byte[] head = new byte[24];
            using (var fs = File.OpenRead(path))
                if (ReadExactly(fs, head, 0, head.Length) < head.Length) { rejectReason = "file truncated in header"; return false; }

            if (IsPngSignature(head))
                { bool ok = ValidatePng(path, out width, out height, out rejectReason); if (!ok) { width = height = 0; } return ok; }
            if (head[0] == (byte)'B' && head[1] == (byte)'M')
                { bool ok = ValidateBmp(path, out width, out height, out rejectReason); if (!ok) { width = height = 0; } return ok; }
            if (head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
                { bool ok = ValidateJpeg(path, out width, out height, out rejectReason); if (!ok) { width = height = 0; } return ok; }
            if (head[0] == (byte)'G' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'8')
                { bool ok = ValidateGif(path, out width, out height, out rejectReason); if (!ok) { width = height = 0; } return ok; }
            rejectReason = "unsupported image container (not PNG/BMP/JPEG/GIF) - kept away from GDI+";
            return false;
        }
        catch (Exception ex)
        {
            rejectReason = "header read failed: " + ex.Message;
            width = height = 0; return false;
        }
    }

    private static bool IsPngSignature(byte[] h)
    {
        return h[0] == 137 && h[1] == 80 && h[2] == 78 && h[3] == 71 && h[4] == 13 && h[5] == 10 && h[6] == 26 && h[7] == 10;
    }

    // Fully decompress every IDAT chunk and compare against the exact raw scanline size known
    // from IHDR. A truncated camera PNG can never reach GDI+ through this path.
    private static bool ValidatePng(string path, out int width, out int height, out string rejectReason)
    {
        width = height = 0; rejectReason = string.Empty;
        byte[] data = File.ReadAllBytes(path);
        if (data.Length < 24) { rejectReason = "png file truncated"; return false; }

        int widthU = (data[16] << 24) | (data[17] << 16) | (data[18] << 8) | data[19];
        int heightU = (data[20] << 24) | (data[21] << 16) | (data[22] << 8) | data[23];
        int bitDepth = data[24];
        int colorType = data[25];
        int interlace = data[28];
        if (widthU <= 0 || heightU <= 0) { rejectReason = "png IHDR dimensions invalid"; return false; }
        if (widthU > MaxImageDimension || heightU > MaxImageDimension) { rejectReason = $"png dimensions {widthU}x{heightU} exceed safe bound"; return false; }

        // Walk the chunk list (IHDR .. IEND) collecting IDAT data.
        var idat = new List<byte[]>(); long idatTotal = 0;
        int pos = 8; long end = data.Length; bool sawIend = false;
        while (pos + 8 <= end)
        {
            long dlen = ((long)data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];
            if (dlen < 0 || pos + 12 + dlen > end) { rejectReason = "png chunk truncated"; return false; }
            var type = Encoding.ASCII.GetString(data, pos + 4, 4);
            if (type.Equals("IHDR", StringComparison.Ordinal))
            {
                if (dlen != 13) { rejectReason = "png IHDR length invalid"; return false; }
            }
            else if (type.Equals("IDAT", StringComparison.Ordinal))
            {
                var chunk = new byte[dlen];
                Array.Copy(data, pos + 8, chunk, 0, dlen);
                idat.Add(chunk); idatTotal += dlen;
            }
            else if (type.Equals("IEND", StringComparison.Ordinal))
            {
                sawIend = true; break;
            }
            pos += 12 + (int)dlen;
        }
        if (!sawIend) { rejectReason = "png missing IEND (truncated)"; return false; }
        if (idatTotal < 2) { rejectReason = "png has no pixel data"; return false; }

        // Known exact raw-size check for the non-interlaced 8/16-bit colour types of real
        // Rain World camera/palette assets. Unknown encodings (palette, interlaced) only get
        // the chunk/deflate-terminated checks above, which already stop truncated data.
        if (interlace == 0 && (colorType == 0 || colorType == 2 || colorType == 4 || colorType == 6))
        {
            int channels = colorType == 0 ? 1 : colorType == 2 ? 3 : colorType == 4 ? 2 : 4;
            int bytesPerSample = bitDepth == 16 ? 2 : bitDepth == 8 ? 1 : 0;
            if (bytesPerSample != 0)
            {
                long rowRaw = 1L + (long)widthU * channels * bytesPerSample;
                long expectedRaw = rowRaw * heightU;
                if (rowRaw > int.MaxValue || expectedRaw > int.MaxValue) { rejectReason = "png raw data exceeds 2GB"; return false; }
                long actual = InflateIdatCount(idat);
                if (actual != expectedRaw)
                {
                    rejectReason = $"png pixel stream incomplete (inflated {actual}, expected {expectedRaw})";
                    return false;
                }
            }
        }
        else if (interlace == 0)
        {
            // Palette or exotic depths: still require a complete, error-terminated deflate stream.
            try { InflateIdatCount(idat); }
            catch (Exception ex) { rejectReason = "png pixel stream truncated: " + ex.Message; return false; }
        }
        width = widthU; height = heightU;
        return true;
    }

    private static long InflateIdatCount(List<byte[]> idat)
    {
        using var idatStream = new MemoryStream(Concatenate(idat));
        var zlibHeader = new byte[2];
        if (ReadExactly(idatStream, zlibHeader, 0, 2) < 2) return -1;
        using var deflate = new DeflateStream(idatStream, CompressionMode.Decompress);
        byte[] buffer = new byte[256 * 1024];
        long total = 0;
        int read = 0;
        do
        {
            try { read = deflate.Read(buffer, 0, buffer.Length); }
            catch (Exception ex) { throw new InvalidOperationException(ex.Message); }
            total += read;
        } while (read > 0);
        return total;
    }

    private static byte[] Concatenate(List<byte[]> chunks)
    {
        long total = 0;
        foreach (var c in chunks) total += c.Length;
        var outp = new byte[total];
        int off = 0;
        foreach (var c in chunks) { Array.Copy(c, 0, outp, off, c.Length); off += c.Length; }
        return outp;
    }

    // BMP guard for the on-disk hot cache: BITMAPFILEHEADER + BITMAPINFOHEADER sizes plus the
    // exact worst-case pixel byte count must exist inside the file.
    private static bool ValidateBmp(string path, out int width, out int height, out string rejectReason)
    {
        width = height = 0; rejectReason = string.Empty;
        byte[] b = File.ReadAllBytes(path);
        if (b.Length < 54) { rejectReason = "bmp file truncated"; return false; }
        long fileSize = ReadUint32LE(b, 2);
        long offBits = ReadUint32LE(b, 10);
        if (offBits < 14 || offBits > b.Length) { rejectReason = "bmp pixel-data offset invalid"; return false; }
        int dibSize = (int)ReadUint32LE(b, 14);

        int widthS, heightS, bitCount;
        int compression;
        long sizeImage;
        if (dibSize >= 40)
        {
            widthS = (int)ReadInt32LE(b, 18);
            heightS = (int)ReadInt32LE(b, 22);
            bitCount = (int)ReadUint16LE(b, 28);
            compression = (int)ReadUint32LE(b, 30);
            sizeImage = ReadInt32LE(b, 34);
        }
        else if (dibSize == 12)
        {
            widthS = (int)ReadUint16LE(b, 18);
            // BITMAPCOREHEADER stores unsigned height; top-down cores are historically undefined.
            heightS = (int)ReadUint16LE(b, 20);
            bitCount = (int)ReadUint16LE(b, 24);
            compression = 0;
            sizeImage = 0;
        }
        else { rejectReason = "bmp DIB header size unsupported"; return false; }

        int h = Math.Abs(heightS);
        if (widthS <= 0 || h <= 0) { rejectReason = "bmp dimensions invalid"; return false; }
        if (widthS > MaxImageDimension || h > MaxImageDimension) { rejectReason = $"bmp dimensions {widthS}x{h} exceed safe bound"; return false; }

        // Bottom-up positive height and top-down negative height are both decoded by GDI+;
        // the mirrored orientation is a convention, not a structural defect.

        bool rgb = compression == 0;          // BI_RGB
        bool bitFields = compression == 3;    // BI_BITFIELDS
        bool alphaFields = compression == 6;  // BI_ALPHABITFIELDS
        bool rle = compression == 1 || compression == 2;
        if (!rgb && !bitFields && !alphaFields && !rle) { rejectReason = "bmp compression " + compression + " not decodable"; return false; }
        if (bitCount != 1 && bitCount != 4 && bitCount != 8 && bitCount != 16 && bitCount != 24 && bitCount != 32)
        { rejectReason = "bmp bit depth " + bitCount + " invalid"; return false; }

        long required;
        if (rgb || bitFields || alphaFields)
        {
            long rowBytes = ((long)widthS * bitCount + 31) / 32 * 4;
            required = (long)h * rowBytes;
        }
        else
        {
            required = sizeImage;
            if (required <= 0) { rejectReason = "bmp compressed size unknown"; return false; }
        }
        if (required > b.Length - offBits) { rejectReason = $"bmp pixel data incomplete (needs {required}, file holds {b.Length - offBits})"; return false; }
        if (fileSize > 0 && fileSize > b.Length) { rejectReason = "bmp declared size exceeds file size"; return false; }

        width = widthS; height = h;
        return true;
    }

    // JPEG guard: walk marker segments from SOI until the first scan (SOS), require at least one
    // frame header (SOF) and a final EOI marker. Truncated scan data (the classic instant-death
    // case for native decoders) has no EOI and is rejected.
    private static bool ValidateJpeg(string path, out int width, out int height, out string rejectReason)
    {
        width = height = 0; rejectReason = string.Empty;
        byte[] b = File.ReadAllBytes(path);
        int len = b.Length;
        if (len > 4 && b[len - 2] == 0xFF && b[len - 1] == 0xD9) ;
        else { rejectReason = "jpeg missing EOI (truncated)"; return false; }

        int pos = 2;              // after FFD8
        bool sawSof = false, sawSos = false;
        while (pos + 1 < len)
        {
            if (b[pos] != 0xFF) { rejectReason = "jpeg marker desync at " + pos; return false; }
            int m = b[pos + 1];
            if (m == 0xFF) { pos++; continue; } // fill bytes
            if (m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { pos += 2; continue; } // no-payload markers
            if (m == 0xD9) { break; } // EOI reached before any SOS: no scan data, reject below
            if (pos + 4 > len) { rejectReason = "jpeg segment header truncated"; return false; }
            int segLen = (b[pos + 2] << 8) | b[pos + 3];
            if (segLen < 2 || pos + 2 + segLen > len) { rejectReason = "jpeg segment truncated at " + pos; return false; }
            if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
            {
                sawSof = true;
                if (segLen >= 7)
                {
                    height = (b[pos + 5] << 8) | b[pos + 6];
                    width = (b[pos + 7] << 8) | b[pos + 8];
                    if (width <= 0 || height <= 0 || width > MaxImageDimension || height > MaxImageDimension)
                        { rejectReason = $"jpeg dimensions {width}x{height} invalid or exceed safe bound"; return false; }
                }
            }
            if (m == 0xDA) // SOS: everything after is entropy-coded data; validation ends here.
                { sawSos = true; pos += 2 + segLen; break; }
            pos += 2 + segLen;
        }
        if (!sawSof) { rejectReason = "jpeg has no frame header (SOF)"; return false; }
        if (!sawSos) { rejectReason = "jpeg has no scan header (SOS)"; return false; }
        if (width == 0) { rejectReason = "jpeg dimensions unreadable"; return false; }
        return true;
    }

    // GIF guard (GIF87a/89a incl. animated): walk the block chain - logical screen, optional
    // tables, extension sub-blocks, image descriptors with LZW sub-blocks - and require the
    // 0x3B trailer. A truncated GIF ends the block walk at EOF and is rejected.
    private static bool ValidateGif(string path, out int width, out int height, out string rejectReason)
    {
        width = height = 0; rejectReason = string.Empty;
        byte[] b = File.ReadAllBytes(path);
        int len = b.Length;
        if (len < 13) { rejectReason = "gif file truncated"; return false; }
        if (b[0] != 'G' || b[1] != 'I' || b[2] != 'F' || b[3] != '8' || b[5] != 'a'
            || (b[4] != '7' && b[4] != '9')) { rejectReason = "gif version signature invalid"; return false; }

        width = b[6] | (b[7] << 8);
        height = b[8] | (b[9] << 8);
        if (width <= 0 || height <= 0 || width > MaxImageDimension || height > MaxImageDimension)
            { rejectReason = $"gif dimensions {width}x{height} invalid or exceed safe bound"; return false; }

        int packed = b[10];
        int pos = 13;
        if ((packed & 0x80) != 0)
        {
            int gct = 3 * (2 << (packed & 0x07));
            if (pos + gct > len) { rejectReason = "gif truncated in global color table"; return false; }
            pos += gct;
        }

        bool sawTrailer = false;
        while (pos < len)
        {
            int intro = b[pos];
            if (intro == 0x3B) { sawTrailer = true; pos = len; break; }
            if (intro == 0x21)
            {
                if (pos + 2 > len) { rejectReason = "gif extension truncated"; return false; }
                int label = b[pos + 1]; pos += 2;
                if (label == 0xFF) // application extension carries an 11-byte block first
                {
                    if (pos >= len || pos + 1 + b[pos] > len) { rejectReason = "gif app extension truncated"; return false; }
                    pos += 1 + b[pos];
                }
                while (true)
                {
                    if (pos >= len) { rejectReason = "gif truncated in extension sub-blocks"; return false; }
                    int n = b[pos]; pos++;
                    if (n == 0) break;
                    if (pos + n > len) { rejectReason = "gif truncated in extension data"; return false; }
                    pos += n;
                }
                continue;
            }
            if (intro == 0x2C)
            {
                if (pos + 10 > len) { rejectReason = "gif image descriptor truncated"; return false; }
                int ipacked = b[pos + 9];
                pos += 10;
                if ((ipacked & 0x80) != 0)
                {
                    int lct = 3 * (2 << (ipacked & 0x07));
                    if (pos + lct > len) { rejectReason = "gif truncated in local color table"; return false; }
                    pos += lct;
                }
                if (pos >= len) { rejectReason = "gif truncated before LZW data"; return false; }
                pos++; // LZW minimum code size
                while (true)
                {
                    if (pos >= len) { rejectReason = "gif truncated in image sub-blocks"; return false; }
                    int n = b[pos]; pos++;
                    if (n == 0) break;
                    if (pos + n > len) { rejectReason = "gif truncated in image data"; return false; }
                    pos += n;
                }
                continue;
            }
            rejectReason = "gif unknown block 0x" + intro.ToString("X2") + " at " + pos;
            return false;
        }
        if (!sawTrailer) { rejectReason = "gif missing trailer (truncated)"; return false; }
        return true;
    }

    private static int ReadInt32LE(byte[] b, int off)
        => b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24);
    private static long ReadUint32LE(byte[] b, int off)
        => b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | ((long)b[off + 3] << 24);
    private static int ReadUint16LE(byte[] b, int off) => b[off] | (b[off + 1] << 8);

    private static int ReadExactly(Stream stream, byte[] buffer, int offset, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = stream.Read(buffer, offset + read, count - read);
            if (n <= 0) break;
            read += n;
        }
        return read;
    }
}
