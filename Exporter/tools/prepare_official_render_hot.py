#!/usr/bin/env python3
"""Prewarm the persistent private Drizzle workspace and official Render Level daemon."""
from pathlib import Path
import argparse, time, os, sys, json, socket, subprocess, secrets, hashlib
from common import read_json, file_lock, sha256_file
from render_official import prepare_official_hot_workspace

SERVER_VERSION='0.3.675-official-daemon-v10'
COMPATIBLE_FALLBACK_VERSIONS=('0.3.675-official-daemon-v9','0.3.675-official-daemon-v7')
SERVER_BIN_DIR='bin-v10'
STATE_SCHEMA='REX.OfficialRenderDaemon/2'


def proof_tag(bp, version=SERVER_VERSION):
    payload={
        'version':str(version),
        'authoring_core_head':str(bp.get('authoring_core_head') or ''),
        'entry_sha256':str(bp.get('consoleapp_entrypoint_sha256') or ''),
        'entry':str(bp.get('consoleapp_entrypoint') or ''),
    }
    return hashlib.sha256(json.dumps(payload,sort_keys=True,separators=(',',':')).encode('utf-8')).hexdigest()


def load_state(path):
    try:
        data=json.loads(Path(path).read_text(encoding='utf-8'))
        if data.get('schema')!=STATE_SCHEMA: return None
        return data
    except Exception:
        return None


def request(state, line, timeout=1.5):
    with socket.create_connection(('127.0.0.1',int(state['port'])),timeout=timeout) as s:
        s.settimeout(timeout)
        s.sendall((line+'\n').encode('utf-8'))
        buf=b''
        while b'\n' not in buf:
            chunk=s.recv(8192)
            if not chunk: break
            buf+=chunk
        return buf.split(b'\n',1)[0].decode('utf-8','replace').strip()


def ping(state, wanted_proof):
    if not state: return False
    if str(state.get('version') or '')!=SERVER_VERSION: return False
    if str(state.get('proof') or '')!=wanted_proof: return False
    token=str(state.get('token') or '')
    if not token: return False
    try:
        ans=request(state,'PING\t'+token,1.0)
        return ans=='PONG\t'+SERVER_VERSION+'\t'+wanted_proof
    except Exception:
        return False


def ping_compatible(state, bp):
    if not state: return False
    version=str(state.get('version') or '')
    if version != SERVER_VERSION and version not in COMPATIBLE_FALLBACK_VERSIONS: return False
    wanted=proof_tag(bp,version)
    if str(state.get('proof') or '')!=wanted: return False
    token=str(state.get('token') or '')
    if not token: return False
    try:
        ans=request(state,'PING\t'+token,1.0)
        return ans=='PONG\t'+version+'\t'+wanted
    except Exception:
        return False


def shutdown(state):
    if not state: return
    token=str(state.get('token') or '')
    if not token: return
    try: request(state,'SHUTDOWN\t'+token,0.8)
    except Exception: pass


def ensure_server_build(root):
    dll=root/'official_render_server'/SERVER_BIN_DIR/'REX.OfficialRenderServer.dll'
    ver=root/'official_render_server'/SERVER_BIN_DIR/'REX.OfficialRenderServer.version'
    current=False
    try:
        current=dll.is_file() and ver.is_file() and ver.read_text(encoding='utf-8').strip()==SERVER_VERSION
    except Exception:
        current=False
    if current:
        return dll,True
    script=root/'tools'/'build_official_render_server.py'
    if not script.is_file():
        raise RuntimeError('Official render server build script missing: '+str(script))
    cp=subprocess.run([sys.executable,str(script),'--root',str(root)],cwd=str(root))
    if cp.returncode!=0 or not dll.is_file():
        raise RuntimeError('Official render daemon build failed (exit %d)'%cp.returncode)
    return dll,False




def hot_workspace_ready(root, bp, shared_data_cache=True):
    hot=Path(root)/'cache'/'official-render-hot-v1'
    marker=hot/'.rex_official_hot_workspace.json'
    rel=Path(bp['consoleapp_entrypoint'])
    wanted={
        'schema':'RVE.OfficialHotWorkspace/2',
        'entry':rel.as_posix(),
        'entry_sha256':str(bp.get('consoleapp_entrypoint_sha256') or ''),
        'authoring_core_head':str(bp.get('authoring_core_head') or ''),
        'shared_data_cache':bool(shared_data_cache),
    }
    try:
        if not hot.is_dir() or not marker.is_file(): return None
        old=json.loads(marker.read_text(encoding='utf-8'))
        if old!=wanted: return None
        entry=hot/rel
        if not entry.is_file(): return None
        expected=wanted['entry_sha256']
        if expected and sha256_file(entry)!=expected: return None
        data=hot/'Data'
        if not (data/'Levels').is_dir() or not (data/'Graphics'/'Init.txt').is_file() or not (data/'Cast').is_dir():
            return None
        return hot
    except Exception:
        return None

def _publish_state_atomic(path, state):
    path=Path(path)
    tmp=path.with_name(path.name+'.tmp-publish-'+str(os.getpid())+'-'+str(time.time_ns()))
    tmp.write_text(json.dumps(state,separators=(',',':')),encoding='utf-8')
    os.replace(tmp,path)


def start_daemon(root, hot, bp, allow_fallback=True):
    """Ensure a healthy daemon without killing the previous one before the replacement is proven.

    0.3.675 lifecycle contract:
      1) validate/build the new versioned binary first;
      2) start it against a candidate state file;
      3) require state publication + authenticated PING;
      4) only then publish it as the active daemon and retire the previous process.

    If build/start/PING fails, the previous daemon is left untouched.
    """
    state_path=root/'cache'/'official-render-daemon.state'
    wanted=proof_tag(bp)
    raw_old=None
    try: raw_old=json.loads(state_path.read_text(encoding='utf-8'))
    except Exception: raw_old=None
    old=load_state(state_path)
    if ping(old,wanted):
        return old,True
    compatible_old = old if ping_compatible(old,bp) else None

    # IMPORTANT: never retire the old daemon before the replacement binary is known-good enough
    # to exist. If v9 preparation/build fails, keep serving the proven v7 daemon instead of
    # converting a healthy daemon into a one-shot process fallback.
    try:
        dll,_=ensure_server_build(root)
    except Exception:
        if allow_fallback and compatible_old is not None:
            return compatible_old,True
        raise
    data_root=Path(hot)/'Data'
    if not (data_root/'Cast').is_dir() or not (data_root/'Graphics'/'Init.txt').is_file():
        raise RuntimeError('Official daemon Data root incomplete: '+str(data_root))

    token=secrets.token_hex(24)
    log_path=root/'cache'/'official-render-daemon.log'
    log_path.parent.mkdir(parents=True,exist_ok=True)
    log=open(log_path,'ab',buffering=0)
    candidate_path=root/'cache'/('official-render-daemon.candidate-'+str(os.getpid())+'-'+secrets.token_hex(6)+'.state')
    try: candidate_path.unlink(missing_ok=True)
    except Exception: pass
    cmd=['dotnet',str(dll),str(data_root),str(candidate_path),token,wanted]
    kwargs=dict(cwd=str(root),stdin=subprocess.DEVNULL,stdout=log,stderr=log,close_fds=False)
    if os.name=='nt':
        kwargs['creationflags']=getattr(subprocess,'CREATE_NEW_PROCESS_GROUP',0)|getattr(subprocess,'DETACHED_PROCESS',0)
    else:
        kwargs['start_new_session']=True
    proc=subprocess.Popen(cmd,**kwargs)
    try: log.close()
    except Exception: pass

    deadline=time.time()+20.0
    candidate=None
    try:
        while time.time()<deadline:
            if proc.poll() is not None:
                raise RuntimeError('Official render daemon candidate exited during warmup (%d)'%proc.returncode)
            candidate=load_state(candidate_path)
            if ping(candidate,wanted):
                # Publish the already-pinged replacement first. The old daemon's shutdown cleanup
                # checks its own PID, so it cannot delete this newer state file.
                _publish_state_atomic(state_path,candidate)
                if raw_old and int(raw_old.get('pid') or -1) != int(candidate.get('pid') or -2):
                    shutdown(raw_old)
                return candidate,False
            time.sleep(0.05)
        raise RuntimeError('Official render daemon candidate did not become ready in time')
    except Exception:
        try:
            if proc.poll() is None: proc.terminate()
        except Exception: pass
        if allow_fallback and compatible_old is not None:
            return compatible_old,True
        raise
    finally:
        try: candidate_path.unlink(missing_ok=True)
        except Exception: pass

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('--root', default=str(Path(__file__).resolve().parents[1]))
    ap.add_argument('--shared-data-cache', type=int, default=1)
    ap.add_argument('--daemon-only', action='store_true')
    ap.add_argument('--require-ready', action='store_true')
    ap.add_argument('--shutdown', action='store_true')
    a=ap.parse_args()
    root=Path(a.root).resolve()
    if a.shutdown:
        state=load_state(root/'cache'/'official-render-daemon.state')
        if state:
            shutdown(state)
            print('OFFICIAL DAEMON SHUTDOWN requested pid=%s' % str(state.get('pid','?')), flush=True)
        else:
            print('OFFICIAL DAEMON SHUTDOWN no-state', flush=True)
        return 0
    proof=root/'proof'/'BUILD_PROOF.json'
    if not proof.is_file():
        print('SKIP BUILD_PROOF missing', flush=True)
        return 7 if a.require_ready else 0
    bp=read_json(proof)
    shared=root/'source'/'authoring-core'/'src'/'Drizzle'
    if not shared.is_dir():
        print('SKIP Drizzle source missing', flush=True)
        return 8 if a.require_ready else 0
    started=time.perf_counter()
    if a.daemon_only:
        # Recovery path used while an Official Render already owns official-render.lock.
        # The hot workspace is immutable/proven and can safely host a freshly restarted daemon
        # without reacquiring the render lock. Never rebuild the workspace here.
        hot=hot_workspace_ready(root,bp,bool(a.shared_data_cache))
        if hot is None:
            print('SKIP daemon-only hot workspace not ready', flush=True)
            return 4
        entry=hot/Path(bp['consoleapp_entrypoint'])
        reused=True
    else:
        # Normal background warmup may prepare/recreate the hot workspace under the render lock.
        with file_lock(root/'cache'/'official-render.lock', timeout=30.0):
            hot,entry,reused=prepare_official_hot_workspace(root,shared,bp,bool(a.shared_data_cache))
    with file_lock(root/'cache'/'official-render-daemon.lock', timeout=30.0):
        state,daemon_reused=start_daemon(root,hot,bp,allow_fallback=not bool(a.require_ready))
    print('OFFICIAL HOT READY reused=%d daemonReused=%d ms=%.3f workspace=%s entry=%s daemonPid=%s port=%s' %
          (int(reused),int(daemon_reused),(time.perf_counter()-started)*1000.0,hot,entry,
           str(state.get('pid','?')),str(state.get('port','?'))), flush=True)
    return 0

if __name__=='__main__':
    raise SystemExit(main())
