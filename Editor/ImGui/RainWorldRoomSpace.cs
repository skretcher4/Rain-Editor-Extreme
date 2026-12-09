using System;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static class RainWorldRoomSpace
{
    // editor edits the full source canvas including #extraTiles. Rain World's
    // realized Room (and PlacedObject.pos in *_settings.txt) uses the cropped
    // runtime room. Keep this conversion in one place so editor/source space and
    // runtime/world space are never mixed again.
    internal static float RuntimeWidthTiles(LevelDocument doc)
        => doc == null ? 0f : MathF.Max(0f, doc.Width - doc.BufferLeft - doc.BufferRight);

    internal static float RuntimeHeightTiles(LevelDocument doc)
        => doc == null ? 0f : MathF.Max(0f, doc.Height - doc.BufferTop - doc.BufferBottom);


    internal static int RuntimeWidth(LevelDocument doc)
        => doc == null ? 0 : Math.Max(0, doc.Width - doc.BufferLeft - doc.BufferRight);

    internal static int RuntimeHeight(LevelDocument doc)
        => doc == null ? 0 : Math.Max(0, doc.Height - doc.BufferTop - doc.BufferBottom);

    internal static bool RuntimeTileInBounds(LevelDocument doc, int tx, int wy)
        => doc != null && tx >= 0 && wy >= 0 && tx < RuntimeWidth(doc) && wy < RuntimeHeight(doc);

    internal static bool TryRuntimeCell(LevelDocument doc, int tx, int wy, out GeoCell cell)
    {
        cell = null;
        if (doc?.Cells == null || !RuntimeTileInBounds(doc, tx, wy)) return false;
        int ex = tx + doc.BufferLeft;
        int ey = doc.BufferTop + (RuntimeHeight(doc) - 1 - wy);
        if (ex < 0 || ex >= doc.Width || ey < 0 || ey >= doc.Height) return false;
        cell = doc.Cells[0, ex, ey];
        return cell != null;
    }

    internal static int RuntimeTerrainAt(LevelDocument doc, int tx, int wy)
        => TryRuntimeCell(doc, tx, wy, out GeoCell cell) ? cell.Terrain : 0;

    internal static System.Collections.Generic.List<int> RuntimeFeaturesAt(LevelDocument doc, int tx, int wy)
        => TryRuntimeCell(doc, tx, wy, out GeoCell cell) ? cell.Features : null;

    internal static Vector2 RuntimeWorldToEditorPixel(LevelDocument doc, Vector2 world)
    {
        if (doc == null) return world;
        float x = doc.BufferLeft * 20f + world.X;
        float y = doc.BufferTop * 20f + RuntimeHeightTiles(doc) * 20f - world.Y;
        return new Vector2(x, y);
    }

    internal static Vector2 EditorPixelToRuntimeWorld(LevelDocument doc, Vector2 editorPixel)
    {
        if (doc == null) return editorPixel;
        float x = editorPixel.X - doc.BufferLeft * 20f;
        float y = RuntimeHeightTiles(doc) * 20f - (editorPixel.Y - doc.BufferTop * 20f);
        return new Vector2(x, y);
    }

    // Exact same conversion already proven in Exporter/tools/vwroom4_pack.py:
    // runtime_x = editor_x - cropLeft*20
    // runtime_y = roomHeight*20 - 800 - (editor_y - cropTop*20)
    internal static Vector2 RuntimeCameraOrigin(LevelDocument doc, int cameraIndex)
    {
        if (doc == null || doc.Cameras == null || cameraIndex < 0 || cameraIndex >= doc.Cameras.Count)
            return Vector2.Zero;
        CameraData cam = doc.Cameras[cameraIndex];
        float x = cam.X * 20f - doc.BufferLeft * 20f;
        float y = RuntimeHeightTiles(doc) * 20f - 800f - (cam.Y * 20f - doc.BufferTop * 20f);
        return new Vector2(x, y);
    }
}
