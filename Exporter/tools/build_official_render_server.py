#!/usr/bin/env python3
"""Build the dedicated persistent Official Render server from the proven Drizzle source.

0.3.675 keeps the proven status/profiler-only daemon core and applies one conservative
Effects-loop optimization on the same small source anchor that already worked in v7. The effect
script, image buffers, RNG and render order are untouched. The binary stays versioned so an older
healthy daemon remains available if the replacement cannot be prepared or started.
"""
from pathlib import Path
import argparse, os, shutil, subprocess, sys, time, json
from build_preview_server import ignore_source_copy, git_head

VERSION='0.3.675-official-daemon-v10'
BIN_DIR='bin-v10'
SANDBOX='official-render-build-sandbox-v10-poll8-idle10'
PROFILE='safe:status-profiler-poll8-idle10'


def ignore_server_copy(path, names):
    return {n for n in names if n.lower() in ('bin','obj','bin-v7','bin-v8','bin-v9','bin-v10')}


def patch_official_status_fastpath(drizzle: Path):
    """Proven daemon-only status fast path + per-effect transition profiling.

    Keep the exact small anchors proven by v7. The only new behavior is that the daemon polls
    RenderStartFrame on effect transitions and every 8 subsequent effect frames instead of every
    frame. It does not alter image buffers, effect scripts, render order, RNG or pixel operations.
    """
    core = drizzle/'Drizzle.Logic'/'Rendering'/'LevelRenderer.RenderCore.cs'
    txt = core.read_text(encoding='utf-8-sig')

    class_anchor = 'public sealed partial class LevelRenderer\n{\n'
    class_repl = (
        'public sealed partial class LevelRenderer\n{\n'
        '    // REX Official daemon: transition-only effect profiling; never alters effect execution.\n'
        '    public event System.Action<int, int>? RexEffectChanged;\n'
        '    private int _rexLastEffectIndex = int.MinValue;\n'
        '    private int _rexEffectPollCounter;\n'
    )
    if txt.count(class_anchor) != 1:
        raise RuntimeError('Official RenderCore class anchor missing/ambiguous')
    txt = txt.replace(class_anchor, class_repl, 1)

    effects_status = (
        '            var effectsList = (LingoList)Movie.gEEprops.effects;\n'
        '            var effectNames = effectsList.List.Select(e => (string)((dynamic)e!).nm).ToArray();\n'
        '            var totalCount = effectsList.List.Count;\n'
        '            var curr = (int)Movie.r;\n'
        '            var vert = (int)Movie.vertRepeater;\n'
        '            RenderStartFrame(new RenderStageStatusEffects(totalCount, curr, vert, effectNames));'
    )
    effects_repl = (
        '            var curr = (int)Movie.r;\n'
        '            var vert = (int)Movie.vertRepeater;\n'
        '            if (curr != _rexLastEffectIndex)\n'
        '            {\n'
        '                _rexLastEffectIndex = curr;\n'
        '                _rexEffectPollCounter = 0;\n'
        '                RexEffectChanged?.Invoke(curr, vert);\n'
        '                RenderStartFrame(RexRenderEffectsStatus);\n'
        '            }\n'
        '            else if ((++_rexEffectPollCounter & 7) == 0)\n'
        '            {\n'
        '                RenderStartFrame(RexRenderEffectsStatus);\n'
        '            }'
    )
    if txt.count(effects_status) != 1:
        raise RuntimeError('Official RenderEffects detailed-status anchor missing/ambiguous')
    txt = txt.replace(effects_status, effects_repl, 1)

    light_status = (
        '            var curr = (int)Movie.c;\n'
        '            RenderStartFrame(new RenderStageStatusLight(curr));'
    )
    if txt.count(light_status) != 1:
        raise RuntimeError('Official RenderLight detailed-status anchor missing/ambiguous')
    txt = txt.replace(light_status,
        '            // Official daemon needs stage transitions only; cancellation remains per frame.\n'
        '            RenderStartFrame(RexRenderLightStatus);', 1)
    core.write_text(txt, encoding='utf-8')

    renderer = drizzle/'Drizzle.Logic'/'Rendering'/'LevelRenderer.cs'
    r = renderer.read_text(encoding='utf-8-sig')
    field_anchor = '    private bool _previewRequested;\n'
    field_repl = (
        '    private bool _previewRequested;\n'
        '    // REX Official daemon: immutable stage tokens remove per-frame progress allocations.\n'
        '    private static readonly RenderStageStatus RexRenderEffectsStatus = new(RenderStage.RenderEffects);\n'
        '    private static readonly RenderStageStatus RexRenderLightStatus = new(RenderStage.RenderLight);\n'
        '    private RenderStage? _rexLastPublishedStage;\n'
        '    private bool _rexLastPublishedPaused;\n'
        '    private bool _rexHasPublishedStatus;\n'
    )
    if r.count(field_anchor) != 1:
        raise RuntimeError('Official LevelRenderer status field anchor missing/ambiguous')
    r = r.replace(field_anchor, field_repl, 1)

    status_anchor = (
        '    private void SendUpdateStatus(RenderStageStatus stageStatus)\n'
        '    {\n'
        '        StatusChanged?.Invoke(new RenderStatus(_cameraIndex, _countCamerasDone, _isPaused, stageStatus));\n'
        '    }'
    )
    status_repl = (
        '    private void SendUpdateStatus(RenderStageStatus stageStatus)\n'
        '    {\n'
        '        if (_rexHasPublishedStatus && _rexLastPublishedStage == stageStatus.Stage &&\n'
        '            _rexLastPublishedPaused == _isPaused)\n'
        '            return;\n'
        '        _rexHasPublishedStatus = true;\n'
        '        _rexLastPublishedStage = stageStatus.Stage;\n'
        '        _rexLastPublishedPaused = _isPaused;\n'
        '        StatusChanged?.Invoke(new RenderStatus(_cameraIndex, _countCamerasDone, _isPaused, stageStatus));\n'
        '    }'
    )
    if r.count(status_anchor) != 1:
        raise RuntimeError('Official LevelRenderer SendUpdateStatus anchor missing/ambiguous')
    r = r.replace(status_anchor, status_repl, 1)
    renderer.write_text(r, encoding='utf-8')


def prepare_sandbox(root: Path, source: Path):
    sandbox=root/'cache'/SANDBOX
    temp=sandbox.with_name(sandbox.name+'.tmp-'+str(os.getpid())+'-'+str(time.time_ns()))
    if temp.exists(): shutil.rmtree(temp,ignore_errors=True)
    temp.mkdir(parents=True,exist_ok=True)
    shutil.copytree(root/'official_render_server',temp/'official_render_server',ignore=ignore_server_copy,copy_function=shutil.copy2)
    drizzle=temp/'upstream'/'rained'/'src'/'Drizzle'
    drizzle.parent.mkdir(parents=True,exist_ok=True)
    shutil.copytree(source,drizzle,ignore=ignore_source_copy,copy_function=shutil.copy2)
    patch_official_status_fastpath(drizzle)

    runtime_data=drizzle/'Drizzle.Lingo.Runtime'/'Data'
    required=['LingoNumber.cs','LingoPoint.cs','LingoRect.cs','LingoSymbol.cs','LingoColor.cs']
    missing=[n for n in required if not (runtime_data/n).is_file()]
    if missing: raise RuntimeError('Drizzle.Lingo.Runtime/Data compiler sources missing: '+', '.join(missing))
    translated=drizzle/'Drizzle.Ported'/'Translated'
    if not translated.is_dir() or not next(translated.glob('*.cs'),None):
        raise RuntimeError('Drizzle.Ported/Translated missing; run the normal exporter/Drizzle build once first.')
    (temp/'.rex_official_daemon_sandbox.json').write_text(json.dumps({
        'schema':'REX.OfficialRenderBuildSandbox/3','source_head':git_head(source),'created_unix':int(time.time()),
        'profile':PROFILE,
    },indent=2)+'\n',encoding='utf-8')

    if sandbox.exists():
        shutil.rmtree(sandbox,ignore_errors=True)
        if sandbox.exists():
            raise RuntimeError('Official daemon sandbox is locked and could not be replaced: '+str(sandbox))
    temp.rename(sandbox)
    return sandbox


def run_build(sandbox: Path, log: Path):
    project=sandbox/'official_render_server'/'REX.OfficialRenderServer.csproj'; out=sandbox/'out'
    if out.exists(): shutil.rmtree(out,ignore_errors=True)
    env=os.environ.copy(); env['DOTNET_CLI_USE_MSBUILD_SERVER']='0'; env['MSBUILDDISABLENODEREUSE']='1'; env['UseSharedCompilation']='false'
    cmd=['dotnet','build',str(project),'-c','Release','-o',str(out),'-p:UseSharedCompilation=false','-nodeReuse:false','-p:BuildInParallel=true']
    cp=subprocess.run(cmd,cwd=str(sandbox),stdout=subprocess.PIPE,stderr=subprocess.STDOUT,text=True,errors='replace',env=env)
    text=cp.stdout or ''
    try:
        with log.open('a',encoding='utf-8',errors='replace') as f:
            f.write('\n===== SAFE POLL8 DAEMON =====\n'+text+'\n')
    except Exception: pass
    return cp,out,text


def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); a=ap.parse_args()
    root=Path(a.root).resolve(); source=root/'source'/'authoring-core'/'src'/'Drizzle'
    final_out=root/'official_render_server'/BIN_DIR; log=root/'official_render_server'/'official_render_server_build.log'
    if not source.is_dir():
        print('ERROR: Drizzle source missing; build exporter first',file=sys.stderr); return 2
    try:
        log.write_text('REX Official Render Server '+VERSION+'\nSource HEAD: '+git_head(source)+'\nProfile: '+PROFILE+'\n',encoding='utf-8',errors='replace')
    except Exception: pass

    try:
        sandbox=prepare_sandbox(root,source)
    except Exception as ex:
        msg='ERROR preparing Official Render daemon sandbox: '+str(ex); print(msg,file=sys.stderr)
        try:
            with log.open('a',encoding='utf-8') as f: f.write(msg+'\n')
        except Exception: pass
        return 4

    cp,out,text=run_build(sandbox,log)
    dll=out/'REX.OfficialRenderServer.dll'
    if cp.returncode!=0 or not dll.is_file():
        print(text,file=sys.stderr); print('OFFICIAL RENDER SERVER BUILD LOG:',log,file=sys.stderr)
        return cp.returncode if cp.returncode else 5

    temp=final_out.with_name(final_out.name+'.tmp-'+str(os.getpid())+'-'+str(time.time_ns()))
    if temp.exists(): shutil.rmtree(temp,ignore_errors=True)
    shutil.copytree(out,temp)
    (temp/'REX.OfficialRenderServer.version').write_text(VERSION+'\n',encoding='utf-8')
    (temp/'REX.OfficialRenderServer.profile').write_text(PROFILE+'\n',encoding='utf-8')

    # This version has its own bin directory. Older running daemons keep their own DLLs and cannot
    # lock this deployment. Re-running the exact same build is only expected when no current v9
    # daemon is in use (normal BuildEditorImGui skips it once current).
    if final_out.exists():
        shutil.rmtree(final_out,ignore_errors=True)
        if final_out.exists():
            print('ERROR: current v10 Official Render server bin is locked: '+str(final_out),file=sys.stderr)
            return 6
    temp.rename(final_out)
    print('OFFICIAL RENDER SERVER BUILD PASS:',final_out/'REX.OfficialRenderServer.dll','profile='+PROFILE,flush=True)
    return 0

if __name__=='__main__': raise SystemExit(main())
