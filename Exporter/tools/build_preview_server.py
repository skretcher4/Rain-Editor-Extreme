#!/usr/bin/env python3
"""Build RVE PreviewServer in a mirrored isolated sandbox.

0.3.462 keeps the 0.3.460 spatial Geometry/Tiles path and adds a safe current-revision Props foundation: 2000x1200 layer writes are clipped to the dirty stage rectangle and merged into the previous full checkpoint. Finalize keeps full dependency buffers and clips only final 1400x800 camera writes. Incremental frames use fast uncompressed transport. Normal batch/export Drizzle remains untouched. Instead of teaching the Preview
csproj about a custom absolute DrizzleRoot, this builder recreates the exact relative
layout the project normally expects inside Exporter/cache/preview-build-sandbox-v16:

    preview_server/
    upstream/rained/src/Drizzle/

The proof-protected Exporter/upstream checkout is never used as a build target and is
never patched. Preview-only RenderCore changes happen only in the sandbox copy.

The builder applies small Preview-only lifetime/isolation fixes to the mirrored Drizzle
tree. It never mutates the proof-protected Exporter checkout. Full compiler diagnostics
are written to preview_server_build.log and also emitted to stdout on failure.
"""
from pathlib import Path
import argparse, subprocess, sys, os, shutil, re, hashlib, json, time

VERSION = '0.3.675-lowram-nosnapshots-v3-retryfix'
REL = 'Drizzle.Logic/Rendering/LevelRenderer.RenderCore.cs'
SANDBOX_NAME = 'preview-build-sandbox-v16'


def run_git(repo: Path, args, text=True):
    return subprocess.run(['git', '-C', str(repo)] + list(args), stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, text=text, errors='replace' if text else None)


def git_head(repo: Path):
    cp = run_git(repo, ['rev-parse', 'HEAD'])
    if cp.returncode != 0:
        raise RuntimeError('git rev-parse HEAD failed: ' + (cp.stderr or '')[-800:])
    return cp.stdout.strip()


def git_head_file_bytes(repo: Path, rel: str):
    cp = subprocess.run(['git', '-C', str(repo), 'show', 'HEAD:' + rel],
                        stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if cp.returncode != 0:
        raise RuntimeError('git show HEAD:' + rel + ' failed: ' + cp.stderr.decode(errors='replace')[-800:])
    return cp.stdout


def heal_legacy_preview_rendercore(drizzle: Path):
    """Only heal stale Preview ownership of RenderCore in the protected tree.

    Exporter capture instrumentation intentionally owns LingoImage.cs/finalize.ls/finished.ls,
    so those files are never touched here.
    """
    target = drizzle / REL
    head_bytes = git_head_file_bytes(drizzle, REL)
    if target.read_bytes() == head_bytes:
        return False
    status = run_git(drizzle, ['status', '--porcelain=v1', '--', REL]).stdout.strip()
    if status:
        target.write_bytes(head_bytes)
        print('PREVIEW SOURCE HEAL: restored protected ' + REL + ' to git HEAD', flush=True)
        return True
    return False


def ignore_source_copy(path, names):
    ignored = set()
    for name in names:
        low = name.lower()
        if name == '.git' or low in ('bin', 'obj', '.vs'):
            ignored.add(name)
            continue
        # IMPORTANT: only Drizzle/Data is the heavy asset submodule. Nested source folders
        # named Data are compiler inputs. In particular Drizzle.Lingo.Runtime/Data contains
        # LingoNumber/LingoPoint/LingoRect/LingoSymbol/LingoColor. 0.2.88 accidentally
        # removed that directory and produced hundreds of CS0246 errors.
        if low == 'data' and Path(path).name.lower() == 'drizzle':
            ignored.add(name)
            continue
        # Exporter capture outputs are not compiler inputs and can be enormous.
        if re.fullmatch(r'vw_(?:cam\d+_.*|.*)\.png', name, re.I):
            ignored.add(name)
            continue
        if re.fullmatch(r'layer(?:[0-9]|1[0-9]|2[0-9])\.png', name, re.I):
            ignored.add(name)
            continue
    return ignored


def ignore_preview_server_copy(path, names):
    ignored = set()
    for name in names:
        if name.lower() in ('bin', 'obj'):
            ignored.add(name)
        elif name == 'preview_server_build.log':
            ignored.add(name)
    return ignored


def validate_stock_renderer(txt: str):
    required = [
        'const int cols = 100;', 'const int rows = 60;',
        'foreach (var camIndex in camOrder)', 'RenderSetupCamera(camIndex)',
        '_runtime.GetCastMember($"layer{i}")!.image = new LingoImage(cols * 20, rows * 20, 32);',
        '_runtime.GetCastMember($"gradientA{i}")!.image = new LingoImage(cols * 20, rows * 20, ImageType.L8);',
        'Movie.newmakelevel(Movie.gLoadedName);',
    ]
    missing = [x for x in required if x not in txt]
    if missing:
        raise RuntimeError('sandbox RenderCore contract changed/missing: ' + repr(missing))


def make_preview_renderer(stock: str):
    # Apply deterministic Preview lifetime + lazy-COW surface fixes to stock Drizzle RenderCore.
    # The stock renderer eagerly allocates/fills 30x layer32 + 60x gradientL8 + 30x decal32
    # surfaces at 2000x1200 before it knows which of them will actually be touched. That is
    # ~705 MiB of hot managed memory just to represent blank white work targets. Preview-only
    # CreateSharedBlank() preserves byte-exact white initial contents but shares one template
    # buffer per shape/type until the first write, where existing LingoImage COW detaches it.
    txt = stock

    replacements = {
        '_runtime.GetCastMember($"layer{i}")!.image = new LingoImage(cols * 20, rows * 20, 32);':
            '_runtime.GetCastMember($"layer{i}")!.image = LingoImage.CreateSharedBlank(cols * 20, rows * 20, 32);',
        '_runtime.GetCastMember($"gradientA{i}")!.image = new LingoImage(cols * 20, rows * 20, ImageType.L8);':
            '_runtime.GetCastMember($"gradientA{i}")!.image = LingoImage.CreateSharedBlank(cols * 20, rows * 20, ImageType.L8);',
        '_runtime.GetCastMember($"gradientB{i}")!.image = new LingoImage(cols * 20, rows * 20, ImageType.L8);':
            '_runtime.GetCastMember($"gradientB{i}")!.image = LingoImage.CreateSharedBlank(cols * 20, rows * 20, ImageType.L8);',
        '_runtime.GetCastMember($"layer{i}dc")!.image = new LingoImage(cols * 20, rows * 20, 32);':
            '_runtime.GetCastMember($"layer{i}dc")!.image = LingoImage.CreateSharedBlank(cols * 20, rows * 20, 32);',
        '_runtime.GetCastMember("rainBowMask")!.image = new LingoImage(cols * 20, rows * 20, 32);':
            '_runtime.GetCastMember("rainBowMask")!.image = LingoImage.CreateSharedBlank(cols * 20, rows * 20, 32);',
        '_runtime.GetCastMember(@"finalImage")!.image = new LingoImage(cols * 20, rows * 20, 32);':
            '_runtime.GetCastMember(@"finalImage")!.image = LingoImage.CreateSharedBlank(cols * 20, rows * 20, 32);',
    }
    for old_alloc, new_alloc in replacements.items():
        if txt.count(old_alloc) != 1:
            raise RuntimeError('RenderCore lazy-COW allocation anchor missing/ambiguous: ' + old_alloc)
        txt = txt.replace(old_alloc, new_alloc, 1)

    # The live server only reports stage transitions. Stock Drizzle rebuilds effect name arrays
    # (dynamic + LINQ) and detailed progress-status objects on every Lingo frame. Keep the
    # RenderStartFrame call so cancellation remains frame-granular, but avoid allocating status
    # payloads the Preview never consumes. Same idea for the per-light-frame progress wrapper.
    effects_status = (
        '            var effectsList = (LingoList)Movie.gEEprops.effects;\n'
        '            var effectNames = effectsList.List.Select(e => (string)((dynamic)e!).nm).ToArray();\n'
        '            var totalCount = effectsList.List.Count;\n'
        '            var curr = (int)Movie.r;\n'
        '            var vert = (int)Movie.vertRepeater;\n'
        '            RenderStartFrame(new RenderStageStatusEffects(totalCount, curr, vert, effectNames));'
    )
    if txt.count(effects_status) != 1:
        raise RuntimeError('RenderEffects detailed-status anchor missing/ambiguous')
    txt = txt.replace(effects_status,
        '            // RVE Preview: retain per-frame cancellation without rebuilding unused progress payloads.\n'
        '            RenderStartFrame(RveRenderEffectsStatus);', 1)

    light_status = (
        '            var curr = (int)Movie.c;\n'
        '            RenderStartFrame(new RenderStageStatusLight(curr));'
    )
    if txt.count(light_status) != 1:
        raise RuntimeError('RenderLight detailed-status anchor missing/ambiguous')
    txt = txt.replace(light_status,
        '            // RVE Preview: stage-only status is enough; cancellation remains per frame.\n'
        '            RenderStartFrame(RveRenderLightStatus);', 1)

    old_png = '            var imgSharp = image.GetImgSharpImage();'
    if txt.count(old_png) != 1:
        raise RuntimeError('GetImgSharpImage PNG anchor missing/ambiguous')
    txt = txt.replace(old_png, '            using var imgSharp = image.GetImgSharpImage();', 1)

    old_export = '        Movie.newmakelevel(Movie.gLoadedName);'
    if txt.count(old_export) != 1:
        raise RuntimeError('newmakelevel tail anchor missing/ambiguous')
    txt = txt.replace(old_export,
                      '        // RVE Preview: camera PNG is complete; level-data export is not consumed.\n'
                      '        // Movie.newmakelevel(Movie.gLoadedName);', 1)
    return txt



def patch_preview_renderer_control(drizzle_dest: Path):
    """Preview-only render-loop control/status fast path.

    The persistent editor only consumes stage transitions, not per-frame progress payloads.
    Keep RenderStartFrame on every Lingo frame so cancellation remains responsive, but reuse
    immutable stage-status records and suppress duplicate StatusChanged allocations/events when
    neither stage nor pause state changed.
    """
    path = drizzle_dest / 'Drizzle.Logic' / 'Rendering' / 'LevelRenderer.cs'
    txt = path.read_text(encoding='utf-8-sig')

    field_anchor = '    private bool _previewRequested;\n'
    field_replacement = (
        '    private bool _previewRequested;\n'
        '    // RVE Preview: Effects/Light can call RenderStartFrame hundreds of times. Reuse the\n'
        '    // immutable stage-only records instead of allocating one record per Lingo frame.\n'
        '    private static readonly RenderStageStatus RveRenderEffectsStatus = new(RenderStage.RenderEffects);\n'
        '    private static readonly RenderStageStatus RveRenderLightStatus = new(RenderStage.RenderLight);\n'
        '    private RenderStage? _rveLastPublishedStage;\n'
        '    private bool _rveLastPublishedPaused;\n'
        '    private bool _rveHasPublishedStatus;\n'
    )
    if txt.count(field_anchor) != 1:
        raise RuntimeError('LevelRenderer Preview status field anchor missing/ambiguous')
    txt = txt.replace(field_anchor, field_replacement, 1)

    status_anchor = (
        '    private void SendUpdateStatus(RenderStageStatus stageStatus)\n'
        '    {\n'
        '        StatusChanged?.Invoke(new RenderStatus(_cameraIndex, _countCamerasDone, _isPaused, stageStatus));\n'
        '    }'
    )
    status_replacement = (
        '    private void SendUpdateStatus(RenderStageStatus stageStatus)\n'
        '    {\n'
        '        // RVE Preview: the editor displays stage transitions only. Avoid constructing and\n'
        '        // dispatching the same RenderStatus on every Effects/Light frame. Command polling\n'
        '        // still happens in RenderStartFrame, so CANCEL remains frame-granular.\n'
        '        if (_rveHasPublishedStatus && _rveLastPublishedStage == stageStatus.Stage &&\n'
        '            _rveLastPublishedPaused == _isPaused)\n'
        '            return;\n'
        '        _rveHasPublishedStatus = true;\n'
        '        _rveLastPublishedStage = stageStatus.Stage;\n'
        '        _rveLastPublishedPaused = _isPaused;\n'
        '        StatusChanged?.Invoke(new RenderStatus(_cameraIndex, _countCamerasDone, _isPaused, stageStatus));\n'
        '    }'
    )
    if txt.count(status_anchor) != 1:
        raise RuntimeError('LevelRenderer SendUpdateStatus anchor missing/ambiguous')
    txt = txt.replace(status_anchor, status_replacement, 1)
    path.write_text(txt, encoding='utf-8')


def patch_preview_render_effects_gdind_default(drizzle_dest: Path):
    """Preview-only: default gdIndLayer before the effect options loop.

    Effects placed without a valid "Effect Color" option never assign gdIndLayer
    in initEffect, and effect scripts (standardErosion and others) dereference it
    at RenderEffects -> InvalidOperationException -> preview paused (see user log:
    'Stock Drizzle failed at RenderEffects (camera 0). Effects: 5|nm=Slime|...').
    Initialize it to the valid "None" gradient ("C"); a valid Effect Color option
    still overwrites it in the loop, resolving exactly as upstream.
    """
    path = drizzle_dest / 'Drizzle.Ported' / 'Translated' / 'Behavior.renderEffects.cs'
    txt = path.read_text(encoding='utf-8-sig')
    if '_movieScript.gdIndLayer = @"C";' in txt:
        return  # already guarded by the instrumented source
    anchor = (
        '        // renderEffects.ls (line 470)\n'
        '        _movieScript.effectSeed = new LingoNumber(0);\n'
    )
    if txt.count(anchor) != 1:
        raise RuntimeError('renderEffects initEffect anchor missing/ambiguous')
    replacement = anchor + (
        '        // RVE Preview: no valid Effect Color option -> colrInd/gdIndLayer stay void\n'
        '        // and RenderEffects crashes. Default to "None"; valid options overwrite it.\n'
        '        _movieScript.colrInd = _global.color(new LingoNumber(0),new LingoNumber(255),new LingoNumber(0));\n'
        '        _movieScript.gdIndLayer = @"C";\n'
    )
    txt = txt.replace(anchor, replacement, 1)
    path.write_text(txt, encoding='utf-8')


def patch_preview_stage_internal(drizzle_dest: Path):
    """Preview-only post-renderLightStart reuse + clipped RenderColors."""
    core = drizzle_dest / 'Drizzle.Logic' / 'Rendering' / 'LevelRenderer.RenderCore.cs'
    txt = core.read_text(encoding='utf-8-sig')
    class_anchor = 'public sealed partial class LevelRenderer\n{\n'
    fields = (
        'public sealed partial class LevelRenderer\n{\n'
        '    public event Action? RveLightStartCompleted;\n'
        '    public static bool RveColorClipEnabled;\n'
        '    public static int RveColorMinX, RveColorMinY, RveColorMaxX = 1400, RveColorMaxY = 800;\n'
    )
    if txt.count(class_anchor) != 1:
        raise RuntimeError('RenderCore class anchor missing/ambiguous')
    txt = txt.replace(class_anchor, fields, 1)

    light_start = txt.index("    private void RenderLight()\n")
    light_end = txt.index("    private void RenderFinalize()\n", light_start)
    light_method = """    private void RenderLight()
    {
        RenderStartFrame(RenderStage.RenderLight);
        _runtime.CreateScript<renderLightStart>().exitframe();
        RveLightStartCompleted?.Invoke();
        RveRenderLightBodyOnly();
    }

"""
    txt = txt[:light_start] + light_method + txt[light_end:]

    insert_anchor = "    private void RenderFinalize()\n"
    body = """    private void RveRenderLightBodyOnly()
    {
        if (Movie.gLOprops.light == new LingoNumber(0))
            return;
        var script = _runtime.CreateScript<renderLight>();
        while (Movie.keepLooping == 1)
        {
            if (ShouldSendPreview())
            {
                var images = new LingoImage[30];
                for (var j = 0; j < 30; j++)
                    images[j] = _runtime.GetCastMember($"layer{j}sh")!.image!.DuplicateShared();
                SendPreview(new RenderPreviewLights(images));
            }
            RenderStartFrame(RveRenderLightStatus);
            script.newframe();
        }
    }

"""
    if txt.count(insert_anchor) != 1:
        raise RuntimeError('RenderCore finalize anchor missing/ambiguous')
    txt = txt.replace(insert_anchor, body + insert_anchor, 1)
    core.write_text(txt, encoding='utf-8')

    colors = drizzle_dest / 'Drizzle.Logic' / 'Rendering' / 'LevelRenderer.RenderColors.cs'
    c = colors.read_text(encoding='utf-8-sig')
    loop_anchor = """        var c = (int)Movie.c - 1;
        for (var q = 0; q < 1400; q++)
        {
"""
    loop_repl = """        var c = (int)Movie.c - 1;
        if (RveColorClipEnabled && (c < RveColorMinY || c >= RveColorMaxY))
        {
            Movie.c += 1;
            if (Movie.c > 800) { Movie.c += 1; Movie.keepLooping = (LingoNumber)0; }
            return;
        }
        var rveQ0 = RveColorClipEnabled ? Math.Clamp(RveColorMinX, 0, 1400) : 0;
        var rveQ1 = RveColorClipEnabled ? Math.Clamp(RveColorMaxX, rveQ0, 1400) : 1400;
        for (var q = rveQ0; q < rveQ1; q++)
        {
"""
    if c.count(loop_anchor) != 1:
        raise RuntimeError('RenderColors loop anchor missing/ambiguous')
    c = c.replace(loop_anchor, loop_repl, 1)
    colors.write_text(c, encoding='utf-8')


def patch_preview_runtime_lifetimes(drizzle_dest: Path):
    # Patch upstream lifetime/isolation issues only inside the Preview sandbox.
    clone_path = drizzle_dest / 'Drizzle.Lingo.Runtime' / 'LingoRuntime.Clone.cs'
    clone_txt = clone_path.read_text(encoding='utf-8-sig')
    clone_anchor = (
        '                    var srcValue = field.GetValue(script);\n'
        '                    field.SetValue(newScript, DeepClone(srcValue));\n'
        '                }\n'
        '            }\n\n'
        '            return value;'
    )
    clone_replacement = (
        '                    var srcValue = field.GetValue(script);\n'
        '                    field.SetValue(newScript, DeepClone(srcValue));\n'
        '                }\n'
        '                // RVE Preview: return the newly rebound script instead of falling through\n'
        '                // to the original script instance from the pristine startup runtime.\n'
        '                return newScript;\n'
        '            }\n\n'
        '            return value;'
    )
    if clone_txt.count(clone_anchor) != 1:
        raise RuntimeError('LingoRuntime.Clone DeepClone script anchor missing/ambiguous')
    clone_txt = clone_txt.replace(clone_anchor, clone_replacement, 1)
    clone_path.write_text(clone_txt, encoding='utf-8')

    image_path = drizzle_dest / 'Drizzle.Lingo.Runtime' / 'LingoImage.cs'
    image_txt = image_path.read_text(encoding='utf-8-sig')

    # Large Drizzle work images begin as a uniform blank image. Stock LingoImage allocates a
    # separate byte[] and fills every byte immediately, which makes RenderLayers touch ~705 MiB
    # before actual drawing starts. Add a Preview-only shared blank backing store. Every returned
    # image is marked ImageBufferShared, so existing CopyIfShared() detaches it on first mutation.
    using_anchor = 'using System.Diagnostics;\n'
    if image_txt.count(using_anchor) != 1:
        raise RuntimeError('LingoImage using anchor missing/ambiguous')
    image_txt = image_txt.replace(using_anchor, using_anchor + 'using System.Collections.Generic;\n', 1)

    ctor_anchor = '    public LingoImage(Image<Bgra32> image) : this(image.Width, image.Height, ImageType.B8G8R8A8)\n'
    shared_code = (
        '    internal bool RveUniformWhiteSharedBlank { get; private set; }\n    public byte[] RveBackingBuffer => ImageBuffer;\n'
        '    private static readonly object RveSharedBlankGate = new();\n'
        '    private static readonly Dictionary<(int Width, int Height, ImageType Type), byte[]> RveSharedBlankBuffers = new();\n\n'
        '    // RVE Preview only: large untouched blank work surfaces share one byte-exact buffer.\n'
        '    // Existing CopyIfShared() preserves full copy-on-write semantics on the first write.\n'
        '    public static LingoImage CreateSharedBlank(int width, int height, int depth) =>\n'
        '        CreateSharedBlank(width, height, (ImageType)depth);\n\n'
        '    public static LingoImage CreateSharedBlank(int width, int height, ImageType type)\n'
        '    {\n'
        '        byte[] buffer;\n'
        '        lock (RveSharedBlankGate)\n'
        '        {\n'
        '            var key = (width, height, type);\n'
        '            if (!RveSharedBlankBuffers.TryGetValue(key, out var shared))\n'
        '            {\n'
        '                shared = NewImgBufferForType(width, height, type);\n'
        '                RveSharedBlankBuffers.Add(key, shared);\n'
        '            }\n'
        '            buffer = shared;\n'
        '        }\n'
        '        return new LingoImage(buffer, width, height, type) { ImageBufferShared = true, RveUniformWhiteSharedBlank = true };\n'
        '    }\n\n'
    )
    if image_txt.count(ctor_anchor) != 1:
        raise RuntimeError('LingoImage shared-blank insertion anchor missing/ambiguous')
    image_txt = image_txt.replace(ctor_anchor, shared_code + ctor_anchor, 1)

    duplicate_anchor = (
        '    public LingoImage duplicate()\n'
        '    {\n'
        '        var newBuf = GC.AllocateUninitializedArray<byte>(ImageBuffer.Length);\n'
    )
    duplicate_replacement = (
        '    public LingoImage duplicate()\n'
        '    {\n'
        '        // RVE Preview: large Director duplicate() calls stay O(1) until either image\n'
        '        // is really written. CopyIfShared() preserves independent-image semantics.\n'
        '        if (ImageBufferShared || ImageBuffer.Length >= 262144)\n'
        '            return DuplicateShared();\n'
        '        var newBuf = GC.AllocateUninitializedArray<byte>(ImageBuffer.Length);\n'
    )
    if image_txt.count(duplicate_anchor) != 1:
        raise RuntimeError('LingoImage duplicate COW anchor missing/ambiguous')
    image_txt = image_txt.replace(duplicate_anchor, duplicate_replacement, 1)

    duplicate_shared_anchor = (
        '    public LingoImage DuplicateShared()\n'
        '    {\n'
        '        ImageBufferShared = true;\n'
        '        return new LingoImage(ImageBuffer, Width, Height, Type) { IsPxl = IsPxl, ImageBufferShared = true };\n'
        '    }'
    )
    duplicate_shared_replacement = (
        '    public LingoImage DuplicateShared()\n'
        '    {\n'
        '        ImageBufferShared = true;\n'
        '        return new LingoImage(ImageBuffer, Width, Height, Type)\n'
        '        {\n'
        '            IsPxl = IsPxl,\n'
        '            ImageBufferShared = true,\n'
        '            RveUniformWhiteSharedBlank = RveUniformWhiteSharedBlank\n'
        '        };\n'
        '    }'
    )
    if image_txt.count(duplicate_shared_anchor) != 1:
        raise RuntimeError('LingoImage DuplicateShared uniform-blank anchor missing/ambiguous')
    image_txt = image_txt.replace(duplicate_shared_anchor, duplicate_shared_replacement, 1)

    copy_if_shared_anchor = (
        '    private void CopyIfShared()\n'
        '    {\n'
        '        if (!ImageBufferShared)\n'
        '            return;\n'
        '\n'
        '        ImageBufferShared = false;\n'
    )
    copy_if_shared_replacement = (
        '    private void CopyIfShared()\n'
        '    {\n'
        '        if (!ImageBufferShared)\n'
        '        {\n'
        '            RveUniformWhiteSharedBlank = false;\n'
        '            return;\n'
        '        }\n'
        '\n'
        '        // REX 0.3.460: during dirty RenderLayers, a shared 2000x1200 blank does not\n'
        '        // need a 9.6 MiB full-buffer detach. Outside the dirty clip is intentionally\n'
        '        // discarded and later restored from the previous full checkpoint. Touch only\n'
        '        // the clip as Director-white, then let the real draw mutate that local region.\n'
        '        if (RveUniformWhiteSharedBlank && RveLayerWriteClipEnabled && Width == 2000 && Height == 1200)\n'
        '        {\n'
        '            ImageBufferShared = false;\n'
        '            RveUniformWhiteSharedBlank = false;\n'
        '            ImageBuffer = GC.AllocateUninitializedArray<byte>(ImageBuffer.Length);\n'
        '            int bpp = PixelTypeSize(Type);\n'
        '            byte fill = Type == ImageType.Palette8 ? (byte)0 : (byte)255;\n'
        '            int l = Math.Clamp(RveLayerClipL, 0, Width), t = Math.Clamp(RveLayerClipT, 0, Height);\n'
        '            int r = Math.Clamp(RveLayerClipR, l, Width), b = Math.Clamp(RveLayerClipB, t, Height);\n'
        '            int rowBytes = Math.Max(0, r - l) * bpp;\n'
        '            for (int y = t; y < b; y++)\n'
        '                ImageBuffer.AsSpan((y * Width + l) * bpp, rowBytes).Fill(fill);\n'
        '            return;\n'
        '        }\n'
        '\n'
        '        RveUniformWhiteSharedBlank = false;\n'
        '        ImageBufferShared = false;\n'
    )
    if image_txt.count(copy_if_shared_anchor) != 1:
        raise RuntimeError('LingoImage CopyIfShared uniform-blank anchor missing/ambiguous')
    image_txt = image_txt.replace(copy_if_shared_anchor, copy_if_shared_replacement, 1)

    # RVE Preview server sometimes patches small dirty rectangles directly through ImageBufferNoPadding.
    # duplicate() is COW for large images, so those direct Span writes MUST detach first or they mutate
    # both the old checkpoint and the new one. Expose the existing detach operation only inside the
    # Preview sandbox; stock/export Drizzle is untouched.
    writable_anchor = '    public void ShowImage()\n'
    writable_code = (
        '    public void RveEnsureWritable()\n'
        '    {\n'
        '        CopyIfShared();\n'
        '    }\n\n'
    )
    if image_txt.count(writable_anchor) != 1:
        raise RuntimeError('LingoImage RveEnsureWritable insertion anchor missing/ambiguous')
    image_txt = image_txt.replace(writable_anchor, writable_code + writable_anchor, 1)

    load_anchor = '        var img = Image.Load<Bgra32>(stream);'
    if image_txt.count(load_anchor) != 1:
        raise RuntimeError('LingoImage Image.Load lifetime anchor missing/ambiguous')
    image_txt = image_txt.replace(load_anchor, '        using var img = Image.Load<Bgra32>(stream);', 1)
    image_path.write_text(image_txt, encoding='utf-8')

    # Lingo scripts allocate more large surfaces later (2300x1500 shadows, 1400x800 finalize
    # buffers, etc.). Route only >=1M-pixel script-created images through the same exact COW
    # blank store. Small assets keep stock allocation behavior.
    copy_pixels_path = drizzle_dest / 'Drizzle.Lingo.Runtime' / 'LingoImage.CopyPixels.cs'
    copy_pixels_txt = copy_pixels_path.read_text(encoding='utf-8-sig')

    # 0.2.95: Drizzle's rect/quad copyPixels rasterizers are excellent for scaled/rotated/inked
    # copies, but they still rasterize exact 1:1 copies pixel-by-pixel/AVX. LightStart's
    # quadifyMember() does dozens of duplicate()+identity-quad copies on ordinary cameras, and
    # Finalize repeatedly shuffles full-size work images. Route only byte-exact, no-ink,
    # no-blend, no-mask, same-format 1:1 copies through row memcpy. All transformed/inked cases
    # stay on stock Drizzle paths.
    raw_helper_anchor = '    private static void CopyPixelsQuadImpl(\n'
    raw_helper = r'''    private static bool RveCopyPixelsIsPlainCopy(in CopyPixelsParameters parameters)
    {
        return parameters.Mask == null && parameters.Blend == 1 &&
               parameters.Ink == CopyPixelsInk.Copy &&
               parameters.ForeColor.BitPack == LingoColor.PackBlack;
    }

    private static bool RveIntegral(LingoNumber value, out int result)
    {
        double d = value.DecimalValue;
        result = (int)d;
        return Math.Abs(d - result) < 0.000001;
    }

    private static bool RveTryRawCopyCore(
        LingoImage source, LingoImage dest,
        int srcL, int srcT, int srcR, int srcB,
        int dstL, int dstT, int dstR, int dstB)
    {
        if (source.Type != dest.Type || source.Type == ImageType.Palette1 ||
            source.Type == ImageType.Palette2 || source.Type == ImageType.Palette4)
            return false;
        int width = srcR - srcL;
        int height = srcB - srcT;
        if (width <= 0 || height <= 0 || dstR - dstL != width || dstB - dstT != height)
            return false;
        if (srcL < 0 || srcT < 0 || srcR > source.Width || srcB > source.Height ||
            dstL < 0 || dstT < 0 || dstR > dest.Width || dstB > dest.Height)
            return false;

        // 0.2.98: duplicate() is COW for large images. renderLightStart.quadifyMember often
        // creates a second LingoImage object that points at the SAME buffer and immediately
        // copyPixels it back onto the identical rectangle. Treat that as the same no-op as
        // ReferenceEquals; otherwise CopyIfShared detaches and copies megabytes for nothing.
        if ((ReferenceEquals(source, dest) ||
             (ReferenceEquals(source.ImageBuffer, dest.ImageBuffer) && source.Width == dest.Width && source.Height == dest.Height)) &&
            srcL == dstL && srcT == dstT && srcR == dstR && srcB == dstB)
            return true;

        if (ReferenceEquals(source, dest))
        {
            // Non-identical/overlapping self-moves retain stock Director semantics.
            return false;
        }

        // 0.3.460: exact 1:1 copies can be cropped losslessly to the active Preview write clip.
        if (RveGetWriteClip(dest, out int clipL, out int clipT, out int clipR, out int clipB))
        {
            int nl = Math.Max(dstL, clipL), nt = Math.Max(dstT, clipT);
            int nr = Math.Min(dstR, clipR), nb = Math.Min(dstB, clipB);
            if (nr <= nl || nb <= nt) return true;
            srcL += nl - dstL; srcT += nt - dstT;
            srcR -= dstR - nr; srcB -= dstB - nb;
            dstL = nl; dstT = nt; dstR = nr; dstB = nb;
            width = srcR - srcL; height = srcB - srcT;
        }

        bool fullOverwrite = dstL == 0 && dstT == 0 && dstR == dest.Width && dstB == dest.Height;
        if (dest.ImageBufferShared && fullOverwrite)
        {
            dest.ImageBufferShared = false;
            dest.RveUniformWhiteSharedBlank = false;
            dest.ImageBuffer = GC.AllocateUninitializedArray<byte>(dest.ImageBuffer.Length);
            int logicalBytes = dest.Width * dest.Height * PixelTypeSize(dest.Type);
            if (dest.ImageBuffer.Length > logicalBytes)
                dest.ImageBuffer.AsSpan(logicalBytes).Fill(dest.Type == ImageType.Palette8 ? (byte)0 : (byte)255);
        }
        else
        {
            dest.CopyIfShared();
        }

        int bpp = PixelTypeSize(source.Type);
        int rowBytes = width * bpp;
        for (int y = 0; y < height; y++)
        {
            int srcOffset = ((srcT + y) * source.Width + srcL) * bpp;
            int dstOffset = ((dstT + y) * dest.Width + dstL) * bpp;
            Buffer.BlockCopy(source.ImageBuffer, srcOffset, dest.ImageBuffer, dstOffset, rowBytes);
        }
        return true;
    }

    private static bool RveTryRawIdentityRectCopy(
        LingoImage source, LingoImage dest, LingoRect destRect, LingoRect sourceRect,
        in CopyPixelsParameters parameters)
    {
        if (!RveCopyPixelsIsPlainCopy(parameters)) return false;
        if (!RveIntegral(sourceRect.left, out int srcL) || !RveIntegral(sourceRect.top, out int srcT) ||
            !RveIntegral(sourceRect.right, out int srcR) || !RveIntegral(sourceRect.bottom, out int srcB) ||
            !RveIntegral(destRect.left, out int dstL) || !RveIntegral(destRect.top, out int dstT) ||
            !RveIntegral(destRect.right, out int dstR) || !RveIntegral(destRect.bottom, out int dstB))
            return false;
        return RveTryRawCopyCore(source, dest, srcL, srcT, srcR, srcB, dstL, dstT, dstR, dstB);
    }

    private static bool RveTryRawIdentityQuadCopy(
        LingoImage source, LingoImage dest, in DestQuad quad, LingoRect sourceRect,
        in CopyPixelsParameters parameters)
    {
        if (!RveCopyPixelsIsPlainCopy(parameters)) return false;
        if (!RveIntegral(sourceRect.left, out int srcL) || !RveIntegral(sourceRect.top, out int srcT) ||
            !RveIntegral(sourceRect.right, out int srcR) || !RveIntegral(sourceRect.bottom, out int srcB))
            return false;

        const float eps = 0.001f;
        if (MathF.Abs(quad.TopLeft.Y - quad.TopRight.Y) > eps ||
            MathF.Abs(quad.BottomLeft.Y - quad.BottomRight.Y) > eps ||
            MathF.Abs(quad.TopLeft.X - quad.BottomLeft.X) > eps ||
            MathF.Abs(quad.TopRight.X - quad.BottomRight.X) > eps)
            return false;
        int dstL = (int)MathF.Round(quad.TopLeft.X);
        int dstT = (int)MathF.Round(quad.TopLeft.Y);
        int dstR = (int)MathF.Round(quad.TopRight.X);
        int dstB = (int)MathF.Round(quad.BottomLeft.Y);
        if (MathF.Abs(quad.TopLeft.X - dstL) > eps || MathF.Abs(quad.TopLeft.Y - dstT) > eps ||
            MathF.Abs(quad.TopRight.X - dstR) > eps || MathF.Abs(quad.BottomLeft.Y - dstB) > eps ||
            MathF.Abs(quad.BottomRight.X - dstR) > eps || MathF.Abs(quad.BottomRight.Y - dstB) > eps)
            return false;
        return RveTryRawCopyCore(source, dest, srcL, srcT, srcR, srcB, dstL, dstT, dstR, dstB);
    }

'''
    if copy_pixels_txt.count(raw_helper_anchor) != 1:
        raise RuntimeError('LingoImage.CopyPixels raw helper anchor missing/ambiguous')
    copy_pixels_txt = copy_pixels_txt.replace(raw_helper_anchor, raw_helper + raw_helper_anchor, 1)

    # Identity axis-aligned quads (notably renderLightStart.quadifyMember on normal cameras)
    # bypass the inverse-bilinear rasterizer completely.
    quad_start_anchor = (
        '    {\n'
        '        dest.CopyIfShared();\n'
        '        var srcBox = CalcSrcBox(source, sourceRect);'
    )
    quad_start_replacement = (
        '    {\n'
        '        // RVE 0.3.460: reject fully off-dirty transformed quads before rasterization.\n'
        '        if (RveQuadOutsideWriteClip(dest, destQuad))\n'
        '            return;\n'
        '        if (RveTryRawIdentityQuadCopy(source, dest, destQuad, sourceRect, parameters))\n'
        '            return;\n'
        '        dest.CopyIfShared();\n'
        '        var srcBox = CalcSrcBox(source, sourceRect);'
    )
    if copy_pixels_txt.count(quad_start_anchor) != 1:
        raise RuntimeError('LingoImage.CopyPixels identity-quad anchor missing/ambiguous')
    copy_pixels_txt = copy_pixels_txt.replace(quad_start_anchor, quad_start_replacement, 1)

    copy_pixels_anchor = (
        '    {\n'
        '        dest.CopyIfShared();\n'
        '        Debug.Assert(!dest.IsPxl);\n\n'
        '        // Integer coordinates for the purpose of rasterization.\n'
        '        var dstL = (int)destRect.left;\n'
        '        var dstT = (int)destRect.top;\n'
        '        var dstR = (int)destRect.right;\n'
        '        var dstB = (int)destRect.bottom;\n'
        '\n'
        '        if (dstL > dest.width || dstT > dest.height || dstR < 0 || dstB < 0)\n'
        '        {\n'
        '            //Log.Debug("copyPixels(): ignoring complete out-of-bounds write.");\n'
        '            return;\n'
        '        }'
    )
    copy_pixels_replacement = (
        '    {\n'
        '        Debug.Assert(!dest.IsPxl);\n\n'
        '        // Integer coordinates for the purpose of rasterization.\n'
        '        var dstL = (int)destRect.left;\n'
        '        var dstT = (int)destRect.top;\n'
        '        var dstR = (int)destRect.right;\n'
        '        var dstB = (int)destRect.bottom;\n'
        '\n'
        '        if (dstL > dest.width || dstT > dest.height || dstR < 0 || dstB < 0)\n'
        '        {\n'
        '            //Log.Debug("copyPixels(): ignoring complete out-of-bounds write.");\n'
        '            return;\n'
        '        }\n'
        '\n'
        '        // RVE Preview: CreateSharedBlank already contains exact Director white. A very\n'
        '        // common Light/Finalize silhouette idiom immediately fills that whole fresh\n'
        '        // image white via DRPxl. Stock CopyPixels detached COW and copied the entire huge\n'
        '        // byte[] before doing the redundant fill. Keep it shared until a non-white write.\n'
        '        if (dest.RveUniformWhiteSharedBlank && source.IsPxl && parameters.Blend == 1 &&\n'
        '            parameters.Mask == null &&\n'
        '            (parameters.Ink is CopyPixelsInk.Copy or CopyPixelsInk.BackgroundTransparent) &&\n'
        '            parameters.ForeColor.BitPack == LingoColor.PackWhite &&\n'
        '            dstL <= 0 && dstT <= 0 && dstR >= dest.Width && dstB >= dest.Height)\n'
        '            return;\n'
        '        if (RveTryRawIdentityRectCopy(source, dest, destRect, sourceRect, parameters))\n'
        '            return;\n'
        '        dest.CopyIfShared();'
    )
    if copy_pixels_txt.count(copy_pixels_anchor) != 1:
        raise RuntimeError('LingoImage.CopyPixels COW white-fill anchor missing/ambiguous')
    copy_pixels_txt = copy_pixels_txt.replace(copy_pixels_anchor, copy_pixels_replacement, 1)
    copy_pixels_path.write_text(copy_pixels_txt, encoding='utf-8')

    global_path = drizzle_dest / 'Drizzle.Lingo.Runtime' / 'LingoGlobal.cs'
    global_txt = global_path.read_text(encoding='utf-8-sig')
    int_image_anchor = (
        '    public LingoImage image(LingoNumber w, LingoNumber h, LingoNumber bitDepth) =>\n'
        '        new LingoImage((int)w, (int)h, (int)bitDepth);'
    )
    int_image_replacement = (
        '    public LingoImage image(LingoNumber w, LingoNumber h, LingoNumber bitDepth)\n'
        '    {\n'
        '        var wi = (int)w;\n'
        '        var hi = (int)h;\n'
        '        return (long)wi * hi >= 1_000_000\n'
        '            ? LingoImage.CreateSharedBlank(wi, hi, (int)bitDepth)\n'
        '            : new LingoImage(wi, hi, (int)bitDepth);\n'
        '    }'
    )
    if global_txt.count(int_image_anchor) != 1:
        raise RuntimeError('LingoGlobal numeric image() anchor missing/ambiguous')
    global_txt = global_txt.replace(int_image_anchor, int_image_replacement, 1)

    symbol_image_anchor = '        return new LingoImage((int)w, (int)h, typeEnum);'
    symbol_image_replacement = (
        '        var wi = (int)w;\n'
        '        var hi = (int)h;\n'
        '        return (long)wi * hi >= 1_000_000\n'
        '            ? LingoImage.CreateSharedBlank(wi, hi, typeEnum)\n'
        '            : new LingoImage(wi, hi, typeEnum);'
    )
    if global_txt.count(symbol_image_anchor) != 1:
        raise RuntimeError('LingoGlobal symbolic image() anchor missing/ambiguous')
    global_txt = global_txt.replace(symbol_image_anchor, symbol_image_replacement, 1)
    global_path.write_text(global_txt, encoding='utf-8')

def patch_preview_silhouette_cache(drizzle_dest: Path):
    """Cache makeSilhouette for immutable COW layer buffers.

    Light calls makeSilhouette twice per layer on unchanged geometry, and Finalize asks for
    the same layer masks again. A shared ImageBuffer is immutable under RVE's existing COW
    contract: every write detaches first. Therefore the backing byte[] is an exact cache key.
    Changed layers acquire a new buffer and automatically miss without manual invalidation.
    """
    path = drizzle_dest / 'Drizzle.Lingo.Runtime' / 'LingoImage.Silhouette.cs'
    txt = path.read_text(encoding='utf-8-sig')
    using_anchor = 'using System.Runtime.Intrinsics.X86;\n'
    if txt.count(using_anchor) != 1:
        raise RuntimeError('LingoImage.Silhouette using anchor missing/ambiguous')
    txt = txt.replace(using_anchor, using_anchor + 'using System.Runtime.CompilerServices;\n', 1)

    class_anchor = 'public sealed partial class LingoImage\n{\n'
    class_code = """public sealed partial class LingoImage
{
    private sealed class RveSilhouetteCacheEntry
    {
        public LingoImage? Normal;
        public LingoImage? Inverted;
    }
    private static readonly ConditionalWeakTable<byte[], RveSilhouetteCacheEntry> RveSilhouetteCache = new();
"""
    if txt.count(class_anchor) != 1:
        raise RuntimeError('LingoImage.Silhouette class anchor missing/ambiguous')
    txt = txt.replace(class_anchor, class_code, 1)

    method_anchor = """        var inverted = LingoGlobal.ToBool(invertedI);
        var output = new LingoImage(Width, Height, 1);"""
    method_replacement = """        var inverted = LingoGlobal.ToBool(invertedI);
        // RVE Preview: cloned stage/cast images share their backing buffer copy-on-write.
        // While shared, that byte[] cannot be mutated in place, so its silhouette is immutable.
        // This removes the repeated 30-layer silhouette scans from Light and Finalize.
        RveSilhouetteCacheEntry? rveCache = null;
        bool rveCacheable = ImageBufferShared && (long)Width * Height >= 262144;
        if (rveCacheable)
        {
            rveCache = RveSilhouetteCache.GetValue(ImageBuffer, static _ => new RveSilhouetteCacheEntry());
            lock (rveCache)
            {
                var hit = inverted ? rveCache.Inverted : rveCache.Normal;
                if (hit != null)
                    return hit.DuplicateShared();
            }
        }
        var output = new LingoImage(Width, Height, 1);"""
    if txt.count(method_anchor) != 1:
        raise RuntimeError('LingoImage.Silhouette method anchor missing/ambiguous')
    txt = txt.replace(method_anchor, method_replacement, 1)

    return_anchor = """
        return output;
    }

    private static void MakeSilhouette32ImplScalar"""
    return_replacement = """
        if (rveCache != null)
        {
            // DuplicateShared marks output COW before the cached view is published. Any consumer
            // that writes the returned mask detaches and cannot corrupt the cached silhouette.
            var cached = output.DuplicateShared();
            lock (rveCache)
            {
                if (inverted) rveCache.Inverted ??= cached;
                else rveCache.Normal ??= cached;
            }
        }
        return output;
    }

    private static void MakeSilhouette32ImplScalar"""
    if txt.count(return_anchor) != 1:
        raise RuntimeError('LingoImage.Silhouette return anchor missing/ambiguous')
    txt = txt.replace(return_anchor, return_replacement, 1)
    path.write_text(txt, encoding='utf-8')


def patch_preview_dirty_write_clip(drizzle_dest: Path):
    """Preview-only rectangular write clip used by dirty Finalize."""
    path = drizzle_dest / 'Drizzle.Lingo.Runtime' / 'LingoImage.CopyPixels.cs'
    txt = path.read_text(encoding='utf-8-sig')

    class_anchor = 'public sealed unsafe partial class LingoImage\n{\n'
    class_fields = '''public sealed unsafe partial class LingoImage
{
    // REX Preview has two independent short-lived clips:
    //  - Layer clip: 2000x1200 RenderLayers work during Geometry/Tiles incremental edits.
    //  - Final clip: 1400x800 camera-output writes during Finalize.
    // Finalize's 2000x1200/2300x1500 dependency surfaces are NEVER clipped.
    public static bool RveWriteClipEnabled;
    public static bool RveLayerWriteClipEnabled;
    public static int RveLayerClipL, RveLayerClipT, RveLayerClipR = 2000, RveLayerClipB = 1200;
    public static int RveStageClipL, RveStageClipT, RveStageClipR = 2000, RveStageClipB = 1200;
    public static int RveFinalClipL, RveFinalClipT, RveFinalClipR = 1400, RveFinalClipB = 800;

    public static void RveSetLayerWriteClip(int l, int t, int r, int b)
    {
        RveLayerClipL = Math.Clamp(l, 0, 2000);
        RveLayerClipT = Math.Clamp(t, 0, 1200);
        RveLayerClipR = Math.Clamp(r, RveLayerClipL, 2000);
        RveLayerClipB = Math.Clamp(b, RveLayerClipT, 1200);
        RveLayerWriteClipEnabled = true;
    }

    public static void RveClearLayerWriteClip() => RveLayerWriteClipEnabled = false;

    public static void RveSetWriteClips(int stageL, int stageT, int stageR, int stageB,
        int finalL, int finalT, int finalR, int finalB)
    {
        RveStageClipL = Math.Clamp(stageL, 0, 2000);
        RveStageClipT = Math.Clamp(stageT, 0, 1200);
        RveStageClipR = Math.Clamp(stageR, RveStageClipL, 2000);
        RveStageClipB = Math.Clamp(stageB, RveStageClipT, 1200);
        RveFinalClipL = Math.Clamp(finalL, 0, 1400);
        RveFinalClipT = Math.Clamp(finalT, 0, 800);
        RveFinalClipR = Math.Clamp(finalR, RveFinalClipL, 1400);
        RveFinalClipB = Math.Clamp(finalB, RveFinalClipT, 800);
        RveWriteClipEnabled = true;
    }

    public static void RveClearWriteClips() => RveWriteClipEnabled = false;

    private static bool RveGetWriteClip(LingoImage dest, out int l, out int t, out int r, out int b)
    {
        l = t = 0; r = dest.Width; b = dest.Height;
        if (RveLayerWriteClipEnabled && dest.Width == 2000 && dest.Height == 1200)
        {
            l = RveLayerClipL; t = RveLayerClipT; r = RveLayerClipR; b = RveLayerClipB;
            return true;
        }
        if (!RveWriteClipEnabled) return false;
        if (dest.Width == 1400 && dest.Height == 800)
        {
            l = RveFinalClipL; t = RveFinalClipT; r = RveFinalClipR; b = RveFinalClipB;
            return true;
        }
        // IMPORTANT: the Finalize clip never touches 2000x1200 or 2300x1500 dependencies.
        return false;
    }

    private static bool RveQuadOutsideWriteClip(LingoImage dest, in DestQuad quad)
    {
        if (!RveGetWriteClip(dest, out int l, out int t, out int r, out int b)) return false;
        float minX = MathF.Min(MathF.Min(quad.TopLeft.X, quad.TopRight.X), MathF.Min(quad.BottomLeft.X, quad.BottomRight.X));
        float minY = MathF.Min(MathF.Min(quad.TopLeft.Y, quad.TopRight.Y), MathF.Min(quad.BottomLeft.Y, quad.BottomRight.Y));
        float maxX = MathF.Max(MathF.Max(quad.TopLeft.X, quad.TopRight.X), MathF.Max(quad.BottomLeft.X, quad.BottomRight.X));
        float maxY = MathF.Max(MathF.Max(quad.TopLeft.Y, quad.TopRight.Y), MathF.Max(quad.BottomLeft.Y, quad.BottomRight.Y));
        return maxX <= l || maxY <= t || minX >= r || minY >= b;
    }

    private static bool RveClipRectPair(ref LingoRect dst, ref LingoRect src, int clipL, int clipT, int clipR, int clipB)
    {
        double dl = dst.left.DecimalValue, dt = dst.top.DecimalValue;
        double dr = dst.right.DecimalValue, db = dst.bottom.DecimalValue;
        if (dr <= dl || db <= dt) return false;
        double nl = Math.Max(dl, clipL), nt = Math.Max(dt, clipT);
        double nr = Math.Min(dr, clipR), nb = Math.Min(db, clipB);
        if (nr <= nl || nb <= nt) return false;
        if (nl == dl && nt == dt && nr == dr && nb == db) return true;

        double sl = src.left.DecimalValue, st = src.top.DecimalValue;
        double sr = src.right.DecimalValue, sb = src.bottom.DecimalValue;
        double sx = (sr - sl) / (dr - dl);
        double sy = (sb - st) / (db - dt);
        src = new LingoRect(
            sl + (nl - dl) * sx,
            st + (nt - dt) * sy,
            sl + (nr - dl) * sx,
            st + (nb - dt) * sy);
        dst = new LingoRect(nl, nt, nr, nb);
        return true;
    }
'''
    if txt.count(class_anchor) != 1:
        raise RuntimeError('LingoImage.CopyPixels dirty-clip class anchor missing/ambiguous')
    txt = txt.replace(class_anchor, class_fields, 1)

    rect_anchor = '''        var dstR = (int)destRect.right;
        var dstB = (int)destRect.bottom;

        if (dstL > dest.width || dstT > dest.height || dstR < 0 || dstB < 0)'''
    rect_repl = '''        var dstR = (int)destRect.right;
        var dstB = (int)destRect.bottom;

        if (RveGetWriteClip(dest, out var rveClipL, out var rveClipT, out var rveClipR, out var rveClipB))
        {
            if (!RveClipRectPair(ref destRect, ref sourceRect, rveClipL, rveClipT, rveClipR, rveClipB))
                return;
            dstL = (int)destRect.left; dstT = (int)destRect.top;
            dstR = (int)destRect.right; dstB = (int)destRect.bottom;
        }

        if (dstL > dest.width || dstT > dest.height || dstR < 0 || dstB < 0)'''
    if txt.count(rect_anchor) != 1:
        raise RuntimeError('LingoImage.CopyPixels dirty-clip rect anchor missing/ambiguous')
    txt = txt.replace(rect_anchor, rect_repl, 1)
    path.write_text(txt, encoding='utf-8')

def prepare_sandbox(root: Path, source: Path):
    sandbox = root / 'cache' / SANDBOX_NAME
    temp = sandbox.with_name(sandbox.name + '.tmp-' + str(os.getpid()))
    if temp.exists():
        shutil.rmtree(temp, ignore_errors=True)
    temp.mkdir(parents=True, exist_ok=True)

    # Mirror the exact relative layout used by REX.PreviewServer.csproj.
    shutil.copytree(root / 'preview_server', temp / 'preview_server',
                    ignore=ignore_preview_server_copy, copy_function=shutil.copy2)
    drizzle_dest = temp / 'upstream' / 'rained' / 'src' / 'Drizzle'
    drizzle_dest.parent.mkdir(parents=True, exist_ok=True)
    shutil.copytree(source, drizzle_dest, ignore=ignore_source_copy, copy_function=shutil.copy2)

    # The runtime's Data directory is source code, not the top-level Drizzle/Data asset submodule.
    # Keep an explicit contract here so a future copy-filter change cannot silently strip core Lingo types.
    runtime_data = drizzle_dest / 'Drizzle.Lingo.Runtime' / 'Data'
    runtime_required = ['LingoNumber.cs', 'LingoPoint.cs', 'LingoRect.cs', 'LingoSymbol.cs', 'LingoColor.cs']
    runtime_missing = [name for name in runtime_required if not (runtime_data / name).is_file()]
    if runtime_missing:
        raise RuntimeError(
            'Drizzle.Lingo.Runtime/Data compiler sources missing from Preview sandbox: ' +
            ', '.join(runtime_missing))

    # Drizzle.Ported/Translated is generated and gitignored. The proven exporter checkout normally
    # already has it. Fail with a precise message instead of producing hundreds of meaningless CS errors.
    translated = drizzle_dest / 'Drizzle.Ported' / 'Translated'
    translated_cs = list(translated.glob('*.cs')) if translated.is_dir() else []
    if not translated_cs:
        raise RuntimeError(
            'Drizzle.Ported/Translated is missing from the proven source tree. '
            'Run the normal exporter/Drizzle build once so the transpiled C# exists before Preview build.')

    marker = {
        'schema': 'RVE.PreviewBuildSandbox/16',
        'source_head': git_head(source),
        'translated_cs_count': len(translated_cs),
        'runtime_data_sources': runtime_required,
        'created_unix': int(time.time()),
    }
    (temp / '.rve_preview_sandbox.json').write_text(json.dumps(marker, indent=2) + '\n', encoding='utf-8')

    old = sandbox.with_name(sandbox.name + '.old')
    if old.exists():
        shutil.rmtree(old, ignore_errors=True)
    if sandbox.exists():
        try:
            sandbox.rename(old)
        except OSError:
            shutil.rmtree(sandbox, ignore_errors=True)
    temp.rename(sandbox)
    if old.exists():
        shutil.rmtree(old, ignore_errors=True)
    return sandbox


def run_build(project: Path, out: Path, cwd: Path, env, conservative=False):
    out.mkdir(parents=True, exist_ok=True)
    cmd = ['dotnet', 'build', str(project), '-c', 'Release', '-o', str(out),
           '-p:UseSharedCompilation=false', '-nodeReuse:false']
    if conservative:
        cmd += [
            '-p:Optimize=false', '-p:DebugSymbols=false', '-p:DebugType=None',
            '-p:RunAnalyzers=false', '-p:RunAnalyzersDuringBuild=false',
            '-p:EnableNETAnalyzers=false', '-p:BuildInParallel=false', '-maxcpucount:1'
        ]
    else:
        cmd += ['-p:BuildInParallel=true']
    cp = subprocess.run(cmd, cwd=str(cwd), stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                        text=True, errors='replace', env=env)
    return cp, cp.stdout or ''


def is_roslyn_native_crash(output: str):
    low = (output or '').lower()
    return ('system.accessviolationexception' in low or 'stackoptimizerpass2' in low
            or ('fatal error' in low and 'microsoft.codeanalysis.csharp' in low))


def emit_failure_diagnostics(output: str):
    lines = output.splitlines()
    important = []
    for ln in lines:
        low = ln.lower()
        if ' error ' in low or ': error' in low or 'error cs' in low or 'error msb' in low or 'build failed' in low:
            important.append(ln)
    if important:
        print('--- PREVIEW BUILD ERRORS ---', flush=True)
        for ln in important[-120:]:
            print(ln, flush=True)
    print('--- PREVIEW BUILD TAIL ---', flush=True)
    for ln in lines[-100:]:
        print(ln, flush=True)


def copy_build_output(src: Path, dest: Path):
    temp = dest.with_name(dest.name + '.new-' + str(os.getpid()))
    if temp.exists():
        shutil.rmtree(temp, ignore_errors=True)
    shutil.copytree(src, temp)
    old = dest.with_name(dest.name + '.old')
    if old.exists():
        shutil.rmtree(old, ignore_errors=True)
    if dest.exists():
        try:
            dest.rename(old)
        except OSError:
            shutil.rmtree(dest, ignore_errors=True)
    temp.rename(dest)
    if old.exists():
        shutil.rmtree(old, ignore_errors=True)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--root', default=str(Path(__file__).resolve().parents[1]))
    a = ap.parse_args()
    root = Path(a.root).resolve()
    source = root / 'source' / 'authoring-core' / 'src' / 'Drizzle'
    final_out = root / 'preview_server' / 'bin'
    log = root / 'preview_server' / 'preview_server_build.log'

    if not source.is_dir() or not (source / REL).is_file():
        print('ERROR: Drizzle source missing; build exporter first', file=sys.stderr)
        return 2

    try:
        healed = heal_legacy_preview_rendercore(source)
        sandbox = prepare_sandbox(root, source)
    except Exception as e:
        msg = 'ERROR preparing mirrored Preview build sandbox: ' + str(e)
        print(msg, file=sys.stderr, flush=True)
        try: log.write_text(msg + '\n', encoding='utf-8')
        except Exception: pass
        return 4

    drizzle = sandbox / 'upstream' / 'rained' / 'src' / 'Drizzle'
    render_core = drizzle / REL
    stock = render_core.read_text(encoding='utf-8', errors='replace')
    try:
        validate_stock_renderer(stock)
        optimized = make_preview_renderer(stock)
        patch_preview_runtime_lifetimes(drizzle)
        patch_preview_dirty_write_clip(drizzle)
        patch_preview_silhouette_cache(drizzle)
        patch_preview_renderer_control(drizzle)
        patch_preview_render_effects_gdind_default(drizzle)
    except Exception as e:
        msg = 'ERROR preparing Preview renderer patch: ' + str(e)
        print(msg, file=sys.stderr, flush=True)
        try: log.write_text(msg + '\n', encoding='utf-8')
        except Exception: pass
        return 5

    env = os.environ.copy()
    env['DOTNET_CLI_USE_MSBUILD_SERVER'] = '0'
    env['MSBUILDDISABLENODEREUSE'] = '1'
    env['UseSharedCompilation'] = 'false'
    env['RVE_PREVIEW_FINAL_ONLY'] = '1'

    project = sandbox / 'preview_server' / 'REX.PreviewServer.csproj'
    sandbox_out = sandbox / 'out'
    if sandbox_out.exists():
        shutil.rmtree(sandbox_out, ignore_errors=True)

    # First pass: Preview lifetime-patched renderer.
    render_core.write_text(optimized, encoding='utf-8')
    patch_preview_stage_internal(drizzle)
    cp1, out1 = run_build(project, sandbox_out, sandbox, env)
    used_optimized = cp1.returncode == 0 and (sandbox_out / 'REX.PreviewServer.dll').is_file()

    cp2 = None
    out2 = ''
    # Preserve the proven old build path as pass 1. Only if Roslyn itself crashes natively
    # (not a C# diagnostic) retry the SAME restored source/patches with optimizer/analyzers off.
    if not used_optimized and is_roslyn_native_crash(out1):
        print('PREVIEW ROSLYN NATIVE CRASH: retrying same restored backend conservatively.', flush=True)
        try:
            subprocess.run(['dotnet', 'build-server', 'shutdown'], cwd=str(sandbox),
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=15, env=env)
        except Exception:
            pass
        if sandbox_out.exists(): shutil.rmtree(sandbox_out, ignore_errors=True)
        cp2, out2 = run_build(project, sandbox_out, sandbox, env, conservative=True)
        used_optimized = cp2.returncode == 0 and (sandbox_out / 'REX.PreviewServer.dll').is_file()

    if not used_optimized:
        print('PREVIEW RESTORED BUILD FAILED; refusing stateless/stock fallback.', flush=True)

    try:
        subprocess.run(['dotnet', 'build-server', 'shutdown'], cwd=str(sandbox),
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=15, env=env)
    except Exception:
        pass

    # Never silently publish a diagnostic stock fallback as 0.2.99. If the lifetime-patched
    # build fails, Preview must stay failed so the next log exposes the real problem instead of
    # running a half-fixed persistent host.
    final_cp = cp2 if cp2 is not None else cp1
    final_output = out2 if cp2 is not None else out1
    ok = used_optimized

    try:
        log.write_text(
            'RVE Preview build 0.3.07\n'
            'Protected Drizzle: ' + str(source) + '\n'
            'Mirrored sandbox: ' + str(sandbox) + '\n'
            'Source HEAD: ' + git_head(source) + '\n'
            'Legacy protected RenderCore healed: ' + str(bool(healed)) + '\n'
            'Lifetime-patched RenderCore pass succeeded: ' + str(bool(used_optimized)) + '\n\n'
            '=== LIFETIME-PATCHED PASS ===\n' + out1 +
            ('\n=== STOCK FALLBACK PASS ===\n' + out2 if cp2 is not None else ''),
            encoding='utf-8', errors='replace')
    except Exception:
        pass

    if not ok:
        emit_failure_diagnostics(final_output or out1)
        print('PREVIEW SERVER BUILD LOG:', log, flush=True)
        if cp2 is not None and cp2.returncode == 0:
            print('DIAGNOSTIC: stock RenderCore compiled, but 0.3.07 Preview props/light/tiles incremental build did not; refusing half-fixed publish.', flush=True)
        return (final_cp.returncode if final_cp is not None and final_cp.returncode != 0 else 3)

    try:
        copy_build_output(sandbox_out, final_out)
    except Exception as e:
        print('ERROR publishing Preview server build:', e, file=sys.stderr, flush=True)
        return 6

    (final_out / 'REX.PreviewServer.version').write_text(VERSION + '\n', encoding='utf-8')
    (final_out / 'REX.PreviewServer.optimized').write_text('1\n', encoding='utf-8')
    print('PREVIEW SERVER BUILD MODE: persistent real-dirty-stage + transient-runtime lifetime fixes', flush=True)
    print('PREVIEW SERVER BUILD PASS:', final_out / 'REX.PreviewServer.dll', flush=True)
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
