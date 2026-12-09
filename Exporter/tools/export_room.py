#!/usr/bin/env python3
from pathlib import Path
import argparse,sys,re,subprocess,os
from concurrent.futures import ThreadPoolExecutor
from common import *

class _Tee:
    def __init__(self, *streams):
        self.streams = streams
    def write(self, data):
        for stream in self.streams:
            stream.write(data)
            stream.flush()
        return len(data)
    def flush(self):
        for stream in self.streams:
            stream.flush()



def _rve_step(name, current, total, detail=''):
    # Stable Studio progress protocol. Keep stage names compatible with Rain_Editor_Xtreme_Studio.cpp.
    print(f'[REX_STEP] {name}|{int(current)}|{max(1,int(total))}|{detail}', flush=True)

def _run_logged(cmd, cwd=None, env=None):
    print('>', ' '.join(map(str, cmd)))
    cp = subprocess.Popen(
        list(map(str, cmd)),
        cwd=str(cwd) if cwd else None,
        env=env,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        bufsize=1,
    )
    assert cp.stdout is not None
    for line in cp.stdout:
        print(line, end='')
    rc = cp.wait()
    if rc != 0:
        die('comando falhou (%d): %s' % (rc, ' '.join(map(str, cmd))))
    return rc


def main():
    ap=argparse.ArgumentParser(); ap.add_argument('txt'); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); ap.add_argument('--out'); a=ap.parse_args()
    root=Path(a.root).resolve(); txt=Path(a.txt).resolve(); py=sys.executable
    out=Path(a.out).resolve() if a.out else txt.with_name(txt.stem+'_VoxelWorld.vwroom.gz')
    log_path=txt.with_name(txt.stem+'_VoxelWorld_export.log')
    log_path.parent.mkdir(parents=True,exist_ok=True)
    original_stdout, original_stderr = sys.stdout, sys.stderr
    with log_path.open('w', encoding='utf-8', newline='') as log_file:
        sys.stdout = _Tee(original_stdout, log_file)
        sys.stderr = _Tee(original_stderr, log_file)
        try:
            print('Rain Editor Xtreme 1.0.81 MULTICORE FAST PIPELINE')
            print('CPU WORKERS:',max(2,min(32,os.cpu_count() or 4)))
            print('INPUT:', txt)
            print('OUTPUT:', out)
            print('LOG:', log_path)
            if not (root/'proof'/'BUILD_PROOF.json').exists(): die('Exporter 1.0 ainda nao foi BUILDADO. Rode BUILD_1.0.bat uma vez.')
            # 1.0.21: repeated-export cleanup MUST happen before the first build-state verify.
            # Older capture hooks emitted layer0.png..layer29.png; current multi-camera
            # hooks emit vw_cam*_*.png / vw_*.png. Remove only these exact exporter-owned
            # root-level temporary names so a room exported immediately after another
            # cannot poison the next verification.
            drizzle=root/'source'/'authoring-core'/'src'/'Drizzle'
            removed=[]
            legacy=re.compile(r'^layer(?:[0-9]|1[0-9]|2[0-9])\.png$',re.I)
            current=re.compile(r'^vw_(?:cam\d+_.*|.*)\.png$',re.I)
            for q in drizzle.glob('*.png'):
                try:
                    if q.is_file() and (legacy.fullmatch(q.name) or current.fullmatch(q.name)):
                        q.unlink(); removed.append(q.name)
                except FileNotFoundError:
                    # Another simultaneous room worker may have removed the same stale file.
                    pass
            if removed:
                print('PRE-VERIFY TEMP CLEAN PASS:',len(removed),'capture PNG(s) antigos removidos')
            _rve_step('Verifying exporter',1,2,'Parallel runtime + build-state verification')
            with ThreadPoolExecutor(max_workers=2) as ex:
                fs=[ex.submit(_run_logged,[py,root/'tools'/'verify_runtime.py','--root',root]),
                    ex.submit(_run_logged,[py,root/'tools'/'verify_build_state.py','--root',root])]
                for f in fs: f.result()
            _rve_step('Verifying exporter',2,2,'Parallel verification complete')
            _rve_step('Preparing Drizzle render',1,1,'Preparing capture pipeline')
            _run_logged([py,root/'tools'/'run_capture.py',str(txt),'--root',root])
            cap=root/'captures'/txt.stem
            _rve_step('Game-style pre-render',1,1,'Capture ready for voxel packing')
            _rve_step('Packing voxel room',0,3,'Loading verified capture')
            _run_logged([py,root/'tools'/'vwroom4_pack.py',str(txt),str(cap),str(out)])
            _rve_step('Finalizing output',1,1,'Output and report complete')
            print('\nEXPORT 1.0.81 PASS:',out); print('PROVA:',cap/'capture_manifest.json'); print('RELATORIO:',str(out)+'.report.json'); print('LOG:',log_path)
            return 0

        finally:
            sys.stdout = original_stdout
            sys.stderr = original_stderr
if __name__=='__main__': raise SystemExit(main())
