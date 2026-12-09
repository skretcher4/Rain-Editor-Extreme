#!/usr/bin/env python3
"""RVE live Preview Mode fast path.

Uses the exact pinned/instrumented Drizzle renderer, but unlike run_capture.py it:
- requests only official finalImage output via RVE_PREVIEW_FINAL_ONLY;
- can capture ALL authored cameras in one Drizzle invocation;
- skips 30-layer canonicalization, projected aux capture verification and packer work.

Batch/export continues through run_capture.py; its verified cache also keys the companion lightmap PNG.
"""
from pathlib import Path
import argparse, os, shutil, subprocess, sys, time, threading
from common import *
from run_capture import (cleanup_exporter_temp_pngs, prepare_runtime_data_environment,
                         cleanup_runtime_data_environment, _resolve_missing_data_file,
                         _prepare_drizzle_render_workspace, _remove_runtime_tree)



# REX Preview RAM governor (Windows only).
#
# IMPORTANT: this deliberately does NOT cap the .NET GC heap or alter Drizzle allocation
# semantics. Drizzle is allowed to commit whatever virtual/private memory a render needs; the
# governor only limits how much of that address space may remain resident in physical RAM.
# This keeps the exact stock renderer while preventing a single Preview worker from sitting at
# ~2 GiB working set in Task Manager. Pages can be faulted back in on demand.
def _rex_win_open_process(pid):
    if os.name != 'nt':
        return None
    try:
        import ctypes
        k32=ctypes.WinDLL('kernel32', use_last_error=True)
        # PROCESS_SET_QUOTA | PROCESS_QUERY_INFORMATION | PROCESS_VM_READ
        h=k32.OpenProcess(0x0100 | 0x0400 | 0x0010, False, int(pid))
        return (k32, h) if h else None
    except Exception:
        return None

def _rex_win_close_process(ph):
    if not ph: return
    try: ph[0].CloseHandle(ph[1])
    except Exception: pass

def _rex_win_set_ws_cap(ph, max_mb=384):
    if not ph: return False
    try:
        import ctypes
        k32,h=ph
        fn=getattr(k32,'SetProcessWorkingSetSizeEx',None)
        if fn is None: return False
        fn.argtypes=[ctypes.c_void_p, ctypes.c_size_t, ctypes.c_size_t, ctypes.c_uint]
        fn.restype=ctypes.c_int
        # Keep only a hard maximum. A tiny minimum avoids pinning useless pages.
        QUOTA_LIMITS_HARDWS_MAX_ENABLE=0x4
        return bool(fn(h, 16*1024*1024, int(max_mb)*1024*1024, QUOTA_LIMITS_HARDWS_MAX_ENABLE))
    except Exception:
        return False

def _rex_win_empty_ws(ph):
    if not ph: return False
    try:
        import ctypes
        psapi=ctypes.WinDLL('psapi', use_last_error=True)
        psapi.EmptyWorkingSet.argtypes=[ctypes.c_void_p]
        psapi.EmptyWorkingSet.restype=ctypes.c_int
        return bool(psapi.EmptyWorkingSet(ph[1]))
    except Exception:
        return False

def _rex_win_rss_mb(ph):
    if not ph: return 0.0
    try:
        import ctypes
        from ctypes import wintypes
        class PMC(ctypes.Structure):
            _fields_=[('cb',wintypes.DWORD),('PageFaultCount',wintypes.DWORD),
                      ('PeakWorkingSetSize',ctypes.c_size_t),('WorkingSetSize',ctypes.c_size_t),
                      ('QuotaPeakPagedPoolUsage',ctypes.c_size_t),('QuotaPagedPoolUsage',ctypes.c_size_t),
                      ('QuotaPeakNonPagedPoolUsage',ctypes.c_size_t),('QuotaNonPagedPoolUsage',ctypes.c_size_t),
                      ('PagefileUsage',ctypes.c_size_t),('PeakPagefileUsage',ctypes.c_size_t)]
        pmc=PMC(); pmc.cb=ctypes.sizeof(PMC)
        psapi=ctypes.WinDLL('psapi', use_last_error=True)
        if not psapi.GetProcessMemoryInfo(ph[1],ctypes.byref(pmc),pmc.cb): return 0.0
        return float(pmc.WorkingSetSize)/(1024.0*1024.0)
    except Exception:
        return 0.0

def _rex_preview_ram_governor(proc, log_handle, stop_event):
    if os.name != 'nt' or proc is None:
        return
    ph=_rex_win_open_process(proc.pid)
    if not ph:
        return
    # 384 MiB is intentionally a resident-RAM limit, NOT a commit/heap limit. It cannot turn
    # valid Drizzle allocations into OOM; worst case is additional page faults / slower render.
    cap_mb=max(192, min(1024, int(os.environ.get('REX_PREVIEW_WORKING_SET_MB','384') or '384')))
    cap_ok=_rex_win_set_ws_cap(ph,cap_mb)
    try:
        if log_handle:
            log_handle.write(f'REX_PREVIEW_RAM_GOVERNOR pid={proc.pid} workingSetCapMB={cap_mb} hardMax={1 if cap_ok else 0}\n')
            log_handle.flush()
    except Exception: pass
    last_trim=0.0
    try:
        while not stop_event.is_set():
            try:
                if proc.poll() is not None: break
            except Exception:
                break
            now=time.monotonic()
            rss=_rex_win_rss_mb(ph)
            # Hard WS limits are advisory on some Windows builds. If the resident set escapes
            # above the target, force a trim. Do not do this continuously below the cap.
            if rss > cap_mb + 32 and now-last_trim >= 0.10:
                _rex_win_empty_ws(ph)
                last_trim=now
            stop_event.wait(0.05)
    finally:
        # The worker is about to die anyway, but a final trim makes cancellation visibly return
        # RAM immediately even before taskkill/wait completes.
        _rex_win_empty_ws(ph)
        _rex_win_close_process(ph)

def kill_tree(p):
    """Kill the disposable Drizzle worker and synchronously wait until its RAM is gone.

    Preview is intentionally process-per-revision now.  Returning from this function while dotnet
    is still alive defeats that contract, so Windows gets taskkill /T /F plus an explicit wait.
    """
    if p is None: return
    try:
        if p.poll() is not None:
            try: p.wait(timeout=.25)
            except Exception: pass
            return
    except Exception:
        return
    try:
        if os.name == 'nt':
            subprocess.run(['taskkill','/PID',str(p.pid),'/T','/F'], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=8)
            try: p.wait(timeout=5)
            except Exception:
                try: p.kill()
                except Exception: pass
                try: p.wait(timeout=2)
                except Exception: pass
        else:
            p.terminate()
            try: p.wait(timeout=2)
            except Exception:
                try: p.kill()
                except Exception: pass
                try: p.wait(timeout=2)
                except Exception: pass
    except Exception:
        try: p.kill()
        except Exception: pass
        try: p.wait(timeout=2)
        except Exception: pass

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('txt')
    ap.add_argument('--root', default=str(Path(__file__).resolve().parents[1]))
    ap.add_argument('--out')
    ap.add_argument('--outdir')
    ap.add_argument('--cameras', type=int, default=1)
    ap.add_argument('--timeout', type=float, default=180.0)
    a=ap.parse_args()
    root=Path(a.root).resolve(); txt=Path(a.txt).resolve()
    camera_count=max(1,int(a.cameras or 1))
    if not a.out and not a.outdir: die('Use --out or --outdir')
    out=Path(a.out).resolve() if a.out else None
    outdir=Path(a.outdir).resolve() if a.outdir else None
    if not txt.is_file(): die('Preview TXT nao existe: '+str(txt))
    proof=root/'proof'/'BUILD_PROOF.json'
    if not proof.is_file(): die('BUILD_PROOF ausente')
    bp=read_json(proof)
    shared_drizzle=root/'source'/'authoring-core'/'src'/'Drizzle'
    shared_entry=shared_drizzle/bp['consoleapp_entrypoint']
    if not shared_entry.is_file(): die('Drizzle.ConsoleApp ausente: '+str(shared_entry))

    # IMPORTANT: Drizzle's runtime resolves Data from the entry assembly layout, not merely cwd.
    # A private cwd with the DLL still living in the shared checkout is therefore not truly isolated
    # and can behave differently once several cameras are authored. Reuse the exporter's proven
    # workspace isolation: mirror the exact BUILD_PROOF ConsoleApp output into a private runtime root,
    # execute THAT mirrored DLL, and create Data beside the layout the assembly expects.
    runtime_drizzle,entry=_prepare_drizzle_render_workspace(root,shared_drizzle,txt,bp)
    print('PREVIEW_ISOLATED_DRIZZLE',runtime_drizzle,flush=True)
    print('PREVIEW_ISOLATED_ENTRY',entry,flush=True)

    # Clean only stale leftovers from old shared-cwd Preview versions. New Preview revisions never
    # write mutable Data or finalImage files into the shared checkout.
    try: cleanup_exporter_temp_pngs(shared_drizzle)
    except Exception: pass
    data_env=None; proc=None; dotnet_log_handle=None; ram_stop=None; ram_thread=None
    final_names=[f'vw_cam{i+1}_official_final.png' for i in range(camera_count)]
    finals=[None]*camera_count

    def discover_final(ci):
        q=finals[ci]
        if q is not None and q.is_file(): return q
        name=final_names[ci]
        direct=runtime_drizzle/name
        if direct.is_file():
            finals[ci]=direct; return direct
        # The official exporter deliberately scans the whole isolated workspace because different
        # pinned Drizzle builds can emit capture PNGs beside cwd OR beside the mirrored assembly.
        # Never look outside this private worker root, so stale files cannot satisfy a camera.
        try:
            hits=[x for x in runtime_drizzle.rglob(name) if x.is_file()]
        except OSError:
            hits=[]
        if hits:
            hits.sort(key=lambda x:x.stat().st_mtime_ns,reverse=True)
            finals[ci]=hits[0]; return hits[0]
        return None
    try:
        data_env=prepare_runtime_data_environment(root,runtime_drizzle)
        target=runtime_drizzle/'Data'/'Levels'/(txt.stem+'_1.png')
        if not target.exists():
            rec=_resolve_missing_data_file(target,root,runtime_drizzle,data_env)
            if rec: print('PREVIEW DATA RESOLVE:',rec['target'],'<-',rec['source'],flush=True)
        # Private workspace starts clean; there are no previous revision finalImage files to remove.
        if out is not None:
            out.parent.mkdir(parents=True,exist_ok=True)
            try: out.unlink(missing_ok=True)
            except Exception: pass
        if outdir is not None:
            outdir.mkdir(parents=True,exist_ok=True)

        env=os.environ.copy(); env['RVE_PREVIEW_FINAL_ONLY']='1'
        # Do not alter .NET GC policy here. Drizzle temporarily needs several large LingoImage
        # buffers alive together while RenderLayers runs; forcing workstation/conserve/hard-limit
        # settings can make a valid room fail before finalImage exists. RAM isolation is provided
        # by the process boundary instead: one normal Drizzle process per settled revision, then
        # kill_tree() synchronously tears it down before PREVIEW_ALL_READY is announced.
        print(f'PREVIEW FAST: exact Drizzle; disposable worker; cameras={camera_count}',flush=True)
        log_path=(outdir if outdir is not None else out.parent)/'preview_dotnet.log'
        log_path.parent.mkdir(parents=True,exist_ok=True)
        dotnet_log_handle=open(log_path,'w',encoding='utf-8',errors='replace')
        print('PREVIEW_DOTNET_LOG',log_path,flush=True)
        creationflags=0
        if os.name=='nt':
            creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0)|getattr(subprocess,'CREATE_NEW_PROCESS_GROUP',0)
        proc=subprocess.Popen(['dotnet',str(entry),'render',str(txt)], cwd=str(runtime_drizzle), env=env,
                              stdout=dotnet_log_handle, stderr=subprocess.STDOUT, text=True, creationflags=creationflags)
        print('PREVIEW_DOTNET_PID',proc.pid,flush=True)
        ram_stop=threading.Event()
        ram_thread=threading.Thread(target=_rex_preview_ram_governor, args=(proc,dotnet_log_handle,ram_stop),
                                    name='rex-preview-ram-governor', daemon=True)
        ram_thread.start()
        start=time.monotonic()
        # 180 s was fine for a single camera, but the Windows working-set governor intentionally
        # trades RAM for page faults. Multi-camera rooms must not be classified as hung just because
        # the same exact render now takes longer. Scale only the watchdog, never the render itself.
        effective_timeout=max(float(a.timeout), 180.0 + max(0,camera_count-1)*90.0)
        print(f'PREVIEW_TIMEOUT seconds={effective_timeout:.0f} cameras={camera_count}',flush=True)
        last_size=[-1]*camera_count; stable=[0]*camera_count; copied=[False]*camera_count
        while True:
            for ci in range(camera_count):
                if copied[ci]: continue
                final=discover_final(ci)
                if final is None or not final.is_file(): continue
                try: size=final.stat().st_size
                except OSError: size=0
                if size>1024 and size==last_size[ci]: stable[ci]+=1
                else: stable[ci]=0; last_size[ci]=size
                if stable[ci]>=2:
                    if outdir is not None:
                        dst=outdir/f'camera_{ci:02d}'/'official_final.png'; dst.parent.mkdir(parents=True,exist_ok=True)
                    else:
                        dst=out
                    # Legacy --out means camera 0 only.
                    if outdir is not None or ci==0:
                        shutil.copy2(final,dst)
                        print(f'PREVIEW_CAMERA_READY {ci} {dst}',flush=True)
                    copied[ci]=True
            if all(copied):
                # Do not announce READY until the dotnet process tree is actually dead.  This is
                # the hard RAM-reset boundary between Preview revisions.
                if ram_stop is not None: ram_stop.set()
                if ram_thread is not None:
                    try: ram_thread.join(timeout=1.0)
                    except Exception: pass
                ram_thread=None; ram_stop=None
                kill_tree(proc); proc=None
                print(f'PREVIEW_ALL_READY {camera_count}',flush=True)
                return 0
            rc=proc.poll()
            if rc is not None:
                # One final pass in case process exited just after writing the last file.
                for ci in range(camera_count):
                    if copied[ci]: continue
                    final=discover_final(ci)
                    if final is None or not final.is_file() or final.stat().st_size<=1024: continue
                    if outdir is not None:
                        dst=outdir/f'camera_{ci:02d}'/'official_final.png'; dst.parent.mkdir(parents=True,exist_ok=True)
                    else: dst=out
                    if outdir is not None or ci==0: shutil.copy2(final,dst)
                    copied[ci]=True
                if all(copied): return 0
                missing=[str(i) for i,v in enumerate(copied) if not v]
                try:
                    dotnet_log_handle.flush()
                    tail=' | '.join(log_path.read_text(encoding='utf-8',errors='replace').splitlines()[-8:])
                except Exception: tail=''
                die('Drizzle preview terminou sem finalImage camera(s): '+','.join(missing)+f' (exit {rc})'+((' | '+tail) if tail else ''))
            if time.monotonic()-start>effective_timeout:
                missing=[str(i) for i,v in enumerate(copied) if not v]
                die('Timeout aguardando finalImage camera(s): '+','.join(missing))
            time.sleep(.025)
    finally:
        if ram_stop is not None: ram_stop.set()
        if ram_thread is not None:
            try: ram_thread.join(timeout=1.0)
            except Exception: pass
        kill_tree(proc)
        try:
            if dotnet_log_handle is not None: dotnet_log_handle.close()
        except Exception: pass
        if data_env is not None:
            try: cleanup_runtime_data_environment(runtime_drizzle)
            except Exception: pass
        try: cleanup_exporter_temp_pngs(runtime_drizzle)
        except Exception: pass
        # The mirrored ConsoleApp workspace is disposable. It is the same isolation boundary used by
        # the proven exporter path, so deleting it cannot touch the shared authoring-core checkout.
        for _ in range(8):
            try:
                if runtime_drizzle.exists() or runtime_drizzle.is_symlink(): _remove_runtime_tree(runtime_drizzle)
                break
            except Exception:
                time.sleep(.05)

if __name__=='__main__': raise SystemExit(main())
