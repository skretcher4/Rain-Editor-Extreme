#!/usr/bin/env python3
"""RVE official Rain World/Drizzle render.

This intentionally bypasses Preview Mode and the VoxelWorld capture/packer path.
Normal Render Level prefers a dedicated warm Drizzle host that keeps only the pristine
Zygote alive; every request still performs a fresh RunLoadLevel -> LevelRenderer.DoRender
and writes the normal camera PNGs into Drizzle/Data/Levels. If that host is unavailable,
the pinned Drizzle ConsoleApp stock `render` verb remains the exact fallback.
"""
from pathlib import Path
import argparse, os, re, shutil, subprocess, sys, time, tempfile, hashlib, threading, zlib, struct, json, socket, select, base64
from concurrent.futures import ThreadPoolExecutor
from common import *
from run_capture import (cleanup_exporter_temp_pngs, prepare_runtime_data_environment,
                         cleanup_runtime_data_environment, _resolve_missing_data_file,
                         _remove_runtime_tree, _is_junction, _copy_tree_without_git)

_SCRIPT_PERF_STARTED = time.perf_counter()

class RenderProfiler:
    """Low-overhead phase profiler for Level Editor -> Render Level.

    Phase events are persisted immediately because there are only a few dozen. Drizzle stdout is
    timestamped in memory and flushed as one block after the child exits, so profiling does not
    turn line-by-line disk I/O into part of the render cost being measured.
    """
    def __init__(self, root: Path, room: str):
        self.start = _SCRIPT_PERF_STARTED
        self.last = self.start
        self.lock = threading.Lock()
        self.run_id = '%s-%d-%d' % (time.strftime('%Y%m%d-%H%M%S'), os.getpid(), time.time_ns() % 1000000)
        self.path = Path(root).parent/'Editor'/'Logs'/'official_render_performance.log'
        self.path.parent.mkdir(parents=True, exist_ok=True)
        self.child_lines = []
        version = '?'
        try: version = (Path(root).parent/'Editor'/'VERSION.txt').read_text(encoding='utf-8').strip()
        except Exception: pass
        self._append('\n=== OFFICIAL RENDER PROFILE run=%s version=%s room=%s ===\n' % (self.run_id, version, room))

    @staticmethod
    def _safe(value):
        return str(value or '').replace('\r',' ').replace('\n',' ').replace('|','/').strip()

    def _append(self, text):
        try:
            with self.path.open('a', encoding='utf-8', errors='replace') as f: f.write(text)
        except Exception:
            pass

    def emit(self, phase, detail='', duration_ms=None):
        now = time.perf_counter()
        with self.lock:
            total_ms = (now-self.start)*1000.0
            step_ms = (now-self.last)*1000.0
            self.last = now
            d = self._safe(detail)
            dur = '' if duration_ms is None else '|durationMs=%.3f' % float(duration_ms)
            payload = 'phase=%s|totalMs=%.3f|stepMs=%.3f%s%s' % (self._safe(phase), total_ms, step_ms, dur, ('|'+d) if d else '')
            print('RVE_RENDER_PERF|'+payload, flush=True)
            self._append('[%s] PYTHON %s\n' % (time.strftime('%Y-%m-%d %H:%M:%S'), payload))

    def child_line(self, process_started, line):
        now = time.perf_counter()
        text = self._safe(line)
        if not text: return
        with self.lock:
            self.child_lines.append((now-process_started, text[:1000]))

    def flush_child_lines(self):
        with self.lock:
            rows = list(self.child_lines)
            self.child_lines.clear()
        if not rows: return
        out = ['--- DRIZZLE STDOUT TIMELINE run=%s ---\n' % self.run_id]
        out += ['[+%.3fs] %s\n' % (elapsed, text) for elapsed,text in rows]
        out.append('--- END DRIZZLE STDOUT TIMELINE ---\n')
        self._append(''.join(out))


OFFICIAL_DAEMON_VERSION='0.3.675-official-daemon-v10'
OFFICIAL_DAEMON_COMPATIBLE_FALLBACKS=('0.3.675-official-daemon-v9','0.3.675-official-daemon-v7')
OFFICIAL_DAEMON_SCHEMA='REX.OfficialRenderDaemon/2'


def _official_daemon_proof_tag(bp, version=OFFICIAL_DAEMON_VERSION):
    payload={
        'version':str(version),
        'authoring_core_head':str(bp.get('authoring_core_head') or ''),
        'entry_sha256':str(bp.get('consoleapp_entrypoint_sha256') or ''),
        'entry':str(bp.get('consoleapp_entrypoint') or ''),
    }
    return hashlib.sha256(json.dumps(payload,sort_keys=True,separators=(',',':')).encode('utf-8')).hexdigest()


def _official_daemon_state(root):
    path=Path(root)/'cache'/'official-render-daemon.state'
    try:
        data=json.loads(path.read_text(encoding='utf-8'))
        if data.get('schema')!=OFFICIAL_DAEMON_SCHEMA: return None
        return data
    except Exception:
        return None


def _official_daemon_profile(root, state=None):
    try:
        version=str((state or {}).get('version') or OFFICIAL_DAEMON_VERSION)
        if version==OFFICIAL_DAEMON_VERSION:
            bin_dir='bin-v10'
        elif version=='0.3.675-official-daemon-v9':
            bin_dir='bin-v9'
        else:
            bin_dir='bin-v7'
        p=Path(root)/'official_render_server'/bin_dir/'REX.OfficialRenderServer.profile'
        value=p.read_text(encoding='utf-8',errors='replace').strip()
        return value or 'unknown'
    except Exception:
        return 'unknown'


def _official_daemon_ping(state, bp, timeout=0.7):
    if not state: return False
    version=str(state.get('version') or '')
    if version!=OFFICIAL_DAEMON_VERSION and version not in OFFICIAL_DAEMON_COMPATIBLE_FALLBACKS: return False
    wanted_proof=_official_daemon_proof_tag(bp,version)
    if str(state.get('proof') or '')!=wanted_proof: return False
    token=str(state.get('token') or '')
    if not token: return False
    try:
        with socket.create_connection(('127.0.0.1',int(state['port'])),timeout=timeout) as s:
            s.settimeout(timeout)
            s.sendall(('PING\t'+token+'\n').encode('utf-8'))
            data=b''
            while b'\n' not in data:
                chunk=s.recv(4096)
                if not chunk: break
                data+=chunk
            ans=data.split(b'\n',1)[0].decode('utf-8','replace').strip()
            return ans=='PONG\t'+version+'\t'+wanted_proof
    except Exception:
        return False

def _kick_official_daemon_warmup(root):
    """Best-effort daemon-only self-heal when editor-side warmup was missed.

    The current Official Render already owns official-render.lock, so recovery must never queue
    behind that same lock. --daemon-only validates the immutable hot workspace and restarts only
    the daemon under its own lock. The caller may then wait briefly for state publication and use
    the recovered daemon for this same render.
    """
    try:
        script=Path(root)/'tools'/'prepare_official_render_hot.py'
        if not script.is_file(): return False
        log_path=Path(root)/'cache'/'official-render-warmup.log'
        log_path.parent.mkdir(parents=True,exist_ok=True)
        log=open(log_path,'ab',buffering=0)
        cmd=[sys.executable,str(script),'--root',str(Path(root).resolve()),'--daemon-only']
        kwargs=dict(cwd=str(Path(root).resolve()),stdin=subprocess.DEVNULL,stdout=log,stderr=log,close_fds=False)
        if os.name=='nt':
            kwargs['creationflags']=getattr(subprocess,'CREATE_NEW_PROCESS_GROUP',0)|getattr(subprocess,'DETACHED_PROCESS',0)
        else:
            kwargs['start_new_session']=True
        subprocess.Popen(cmd,**kwargs)
        try: log.close()
        except Exception: pass
        return True
    except Exception:
        return False


def _wait_for_official_daemon(root, bp, wanted_data, timeout=3.0):
    """Wait a short bounded interval for daemon-only recovery to publish a healthy state."""
    started=time.perf_counter()
    last_reason='state-missing'
    while (time.perf_counter()-started) < max(0.0,float(timeout)):
        candidate=_official_daemon_state(root)
        if candidate:
            try:
                state_data=Path(str(candidate.get('dataRoot') or '')).resolve()
                if state_data != Path(wanted_data).resolve():
                    last_reason='data-root-mismatch'
                elif _official_daemon_ping(candidate,bp,timeout=0.35):
                    return candidate,(time.perf_counter()-started)*1000.0,'ready'
                else:
                    last_reason='ping-failed'
            except Exception:
                last_reason='state-invalid'
        time.sleep(0.04)
    return None,(time.perf_counter()-started)*1000.0,last_reason


def _official_daemon_cancel(state, request_id):
    if not state: return
    token=str(state.get('token') or '')
    if not token: return
    try:
        with socket.create_connection(('127.0.0.1',int(state['port'])),timeout=0.5) as s:
            s.settimeout(0.5)
            s.sendall(('CANCEL\t'+token+'\t'+request_id+'\n').encode('utf-8'))
    except Exception:
        pass


def _run_official_daemon(state, txt, camera_total, perf, emit_progress, cancel_requested, live_preview, log):
    """Run one exact full-room request through the already-warm optimized Drizzle host.

    Returns (rc, used_daemon). Once OFFICIAL_START is received we never silently fall back to
    a second renderer: that would race the same Data/Levels outputs.
    """
    token=str(state.get('token') or '')
    request_id=perf.run_id
    sock=None
    started=False
    process_start_perf=time.perf_counter()
    cancel_sent=False
    buf=b''
    try:
        sock=socket.create_connection(('127.0.0.1',int(state['port'])),timeout=1.0)
        sock.setblocking(False)
        line='RENDER\t%s\t%s\t%d\t%s\n' % (
            token,request_id,int(camera_total),
            base64.b64encode(str(Path(txt).resolve()).encode('utf-8')).decode('ascii'))
        sock.sendall(line.encode('utf-8'))
        perf.emit('drizzle.daemon-dispatch','pid=%s port=%s' % (str(state.get('pid','?')),str(state.get('port','?'))))
        emit_progress(0.10,'Starting warm official Drizzle renderer')

        while True:
            if cancel_requested() and not cancel_sent:
                cancel_sent=True
                _official_daemon_cancel(state,request_id)
                print('RVE_RENDER_PROGRESS|0.0000|Cancelling warm Drizzle safely...', flush=True)

            ready,_,_=select.select([sock],[],[],0.08)
            if not ready:
                continue
            chunk=sock.recv(65536)
            if not chunk:
                if started:
                    raise RuntimeError('Official render daemon connection closed during render')
                return None,False
            buf+=chunk
            while b'\n' in buf:
                raw,buf=buf.split(b'\n',1)
                msg=raw.decode('utf-8','replace').strip()
                if not msg: continue
                now=time.perf_counter()
                perf.child_line(process_start_perf,msg)
                log.write('[daemon +%.3fs] %s\n' % (now-process_start_perf,msg)); log.flush()
                parts=msg.split('\t')
                kind=parts[0]
                if kind=='OFFICIAL_START' and len(parts)>=2 and parts[1]==request_id:
                    started=True
                    perf.emit('drizzle.daemon-start','afterDispatchMs=%.3f' % ((now-process_start_perf)*1000.0))
                    continue
                if kind=='OFFICIAL_LOAD' and len(parts)>=4 and parts[1]==request_id:
                    cam=int(parts[2]); ms=float(parts[3])
                    perf.emit('drizzle.camera.load','camera=%d/%d ms=%.3f' % (cam+1,camera_total,ms),ms)
                    continue
                if kind=='OFFICIAL_STAGE' and len(parts)>=5 and parts[1]==request_id:
                    cam=int(parts[2]); stage=parts[3]; ms=float(parts[4])
                    perf.emit('drizzle.stage','camera=%d/%d stage=%s ms=%.3f' % (cam+1,camera_total,stage,ms),ms)
                    # coarse progress only; exact stage timings are the authority.
                    emit_progress(min(0.91,0.10+0.80*((cam+0.5)/float(max(1,camera_total)))),
                                  'Rendering camera %d/%d · %s' % (cam+1,camera_total,stage))
                    continue
                if kind=='OFFICIAL_EFFECT' and len(parts)>=7 and parts[1]==request_id:
                    cam=int(parts[2]); raw_index=int(parts[3]); vert=int(parts[4]); ms=float(parts[5])
                    try: effect_name=base64.b64decode(parts[6]).decode('utf-8','replace')
                    except Exception: effect_name=''
                    try: pxl_calls=int(parts[7]) if len(parts)>=9 else -1
                    except Exception: pxl_calls=-1
                    try: pxl_pixels=int(parts[8]) if len(parts)>=9 else -1
                    except Exception: pxl_pixels=-1
                    safe_name=effect_name.replace('|','/').replace('\r',' ').replace('\n',' ')
                    perf.emit('drizzle.effect','camera=%d/%d index=%d vert=%d name=%s ms=%.3f pxlCalls=%d pxlPixels=%d' %
                              (cam+1,camera_total,raw_index,vert,safe_name,ms,pxl_calls,pxl_pixels),ms)
                    continue
                if kind=='OFFICIAL_FRAME' and len(parts)>=4 and parts[1]==request_id:
                    cam=int(parts[2])
                    src=Path(base64.b64decode(parts[3]).decode('utf-8','replace'))
                    if src.is_file():
                        tmp=live_preview.with_suffix('.tmp.png')
                        shutil.copyfile(src,tmp); os.replace(tmp,live_preview)
                        print('RVE_RENDER_PREVIEW|'+str(live_preview), flush=True)
                        perf.emit('drizzle.camera.official-output','camera=%d/%d bytes=%d' %
                                  (cam+1,camera_total,src.stat().st_size))
                        emit_progress(0.10+0.82*min(1.0,(cam+1)/float(camera_total)),
                                      'Rendering camera %d/%d · final' % (cam+1,camera_total))
                    continue
                if kind=='OFFICIAL_CANCELLED' and len(parts)>=2 and parts[1]==request_id:
                    perf.emit('drizzle.daemon-cancelled','runtimeMs=%.3f' % ((time.perf_counter()-process_start_perf)*1000.0))
                    perf.flush_child_lines()
                    return 130,True
                if kind=='OFFICIAL_ERROR' and len(parts)>=3 and parts[1]==request_id:
                    detail=base64.b64decode(parts[2]).decode('utf-8','replace')
                    perf.flush_child_lines()
                    raise RuntimeError('Official render daemon failed: '+detail)
                if kind=='OFFICIAL_DONE' and len(parts)>=5 and parts[1]==request_id:
                    runtime_ms=float(parts[2])
                    txt_exists=parts[4]=='1'
                    perf.emit('drizzle.daemon-done','runtimeMs=%.3f renderedTxt=%d' % (runtime_ms,int(txt_exists)),runtime_ms)
                    perf.flush_child_lines()
                    return 0,True
    except (ConnectionRefusedError,TimeoutError,OSError) as ex:
        if started:
            raise
        perf.emit('drizzle.daemon-unavailable',type(ex).__name__+': '+str(ex))
        return None,False
    finally:
        try:
            if sock is not None: sock.close()
        except Exception: pass


def _split_level_lines(raw_text: str):
    lines = raw_text.replace('\r\n', '\n').replace('\r', '\n').split('\n')
    while lines and lines[-1] == '':
        lines.pop()
    return lines


def _png_size(path: Path):
    data = path.read_bytes()[:24]
    if len(data) < 24 or data[:8] != b'\x89PNG\r\n\x1a\n' or data[12:16] != b'IHDR':
        return None
    import struct
    return struct.unpack('>II', data[16:24])


def _validate_authoring_core_light_contract(txt: Path, light: Path):
    raw_bytes = txt.read_bytes()
    raw = raw_bytes.decode('utf-8-sig', errors='replace')
    lines = _split_level_lines(raw)
    errors = []
    warnings = []
    if len(lines) < 9:
        errors.append('TXT precisa ter pelo menos 9 registros Rain World authoring; recebeu %d' % len(lines))
        return lines, errors, warnings, {}

    # the editor's vanilla serializer emits a canonical Light Editor property list. Drizzle loads
    # that entire record as gLightEProps, so Official Render verifies the saved authoring contract
    # rather than silently rewriting it.
    l3 = lines[3]
    checks = [
        (r'#pos\s*:\s*point\(\s*0\s*,\s*0\s*\)', '#pos: point(0,0)'),
        (r'#rot\s*:\s*0(?:\.0+)?(?=\s*[,\]])', '#rot: 0'),
        (r'#sz\s*:\s*point\(\s*50\s*,\s*70\s*\)', '#sz: point(50,70)'),
        (r'#col\s*:\s*1(?=\s*[,\]])', '#col: 1'),
        (r'#lastTm\s*:\s*0(?=\s*[,\]])', '#lastTm: 0'),
        (r'#lightAngle\s*:\s*[-+0-9.eE]+', '#lightAngle'),
        (r'#flatness\s*:\s*[-+0-9.eE]+', '#flatness'),
        (r'#lightRect\s*:\s*rect\(\s*1000\s*,\s*1000\s*,\s*-1000\s*,\s*-1000\s*\)', '#lightRect canonical'),
        (r'#paintShape\s*:\s*"pxl"', '#paintShape: "pxl"'),
    ]
    for pat, label in checks:
        if not re.search(pat, l3, flags=re.I):
            errors.append('gLightEProps nao esta no formato canonico do editor: faltando/errado ' + label)

    l4 = lines[4]
    m_type = re.search(r'#lightType\s*:\s*"([^"]*)"', l4, flags=re.I)
    if not m_type:
        errors.append('gLEVEL sem #lightType')
    elif m_type.group(1).strip().lower() != 'static':
        errors.append('#lightType salvo como %r; editor vanilla serializa "Static"' % m_type.group(1))

    l5 = lines[5]
    m_light = re.search(r'#light\s*:\s*(-?\d+)', l5, flags=re.I)
    if not m_light:
        errors.append('gLOprops sem #light')
    m_size = re.search(r'#size\s*:\s*point\(\s*(\d+)\s*,\s*(\d+)\s*\)', l5, flags=re.I)
    if not m_size:
        errors.append('gLOprops sem #size: point(w,h)')

    # Exact file-level compatibility. authoring/RWLE room records are CR-delimited; the RVE .NET
    # Framework writer used to add a UTF-8 BOM, which is unnecessary and made our output differ.
    if raw_bytes.startswith(b'\xef\xbb\xbf'):
        errors.append('TXT ainda possui UTF-8 BOM; salve novamente no RVE 0.3.28+')
    if b'\n' in raw_bytes:
        errors.append('TXT possui LF/CRLF; esperado CR-only como o serializer Rain World authoring usado pelo RVE')

    png_size = _png_size(light)
    if png_size is None:
        errors.append('Lightmap companheiro nao e um PNG valido')
    elif m_size:
        rw, rh = int(m_size.group(1)), int(m_size.group(2))
        expected = (rw * 20 + 300, rh * 20 + 300)
        if png_size != expected:
            errors.append('Lightmap %dx%d; para #size point(%d,%d), editor renderer toolchain espera %dx%d' %
                          (png_size[0], png_size[1], rw, rh, expected[0], expected[1]))

    meta = {
        'light': int(m_light.group(1)) if m_light else None,
        'lightType': m_type.group(1) if m_type else None,
        'png_size': png_size,
    }
    return lines, errors, warnings, meta



class RenderCancelled(Exception):
    pass


def _terminate_process_tree(proc):
    """Stop the Drizzle child tree while keeping this Python owner alive for cleanup."""
    if proc is None or proc.poll() is not None:
        return
    if os.name == 'nt':
        try:
            subprocess.run(['taskkill','/PID',str(proc.pid),'/T','/F'],
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                           check=False, text=True)
        except Exception:
            pass
    else:
        try: proc.terminate()
        except Exception: pass
        try:
            proc.wait(timeout=1.0)
            return
        except Exception:
            pass
    if proc.poll() is None:
        try: proc.kill()
        except Exception: pass


def _looks_like_rex_runtime_data(data: Path):
    """Conservative legacy-recovery signature for REX-created Drizzle/Data roots."""
    data = Path(data)
    if not data.is_dir() or not (data/'Levels').is_dir():
        return False
    for rel in ('Cast','Graphics','Effects','Props','Materials'):
        q = data/rel
        try:
            if q.is_symlink() or _is_junction(q):
                return True
        except Exception:
            pass
    return False


def _cleanup_stale_official_workspaces(root: Path):
    """Remove only abandoned workspaces created by this official-render path.

    The caller holds the cross-process official-render lock, so another active official
    render cannot own one of these markers. Normal Studio/export workspaces are untouched.
    """
    base = root/'render-workspaces'
    if not base.is_dir():
        return 0
    removed = 0
    for ws in list(base.iterdir()):
        try:
            if ws.is_dir() and (ws/'.rex_official_render_workspace').is_file():
                _remove_runtime_tree(ws)
                removed += 1
        except Exception:
            pass
    if removed:
        print('OFFICIAL RENDER RECOVERY: removed %d abandoned private workspace(s)' % removed, flush=True)
    return removed

def _recompress_png(path: Path, level=9):
    """Recompress only IDAT bytes; preserves PNG filtering/pixels/chunks exactly."""
    path=Path(path)
    raw=path.read_bytes()
    if not raw.startswith(b'\x89PNG\r\n\x1a\n'): return False
    pos=8; chunks=[]; idat=[]
    while pos+12<=len(raw):
        n=struct.unpack('>I',raw[pos:pos+4])[0]; typ=raw[pos+4:pos+8]; data=raw[pos+8:pos+8+n]; pos+=12+n
        if typ==b'IDAT': idat.append(data)
        else: chunks.append((typ,data))
        if typ==b'IEND': break
    if not idat: return False
    filtered=zlib.decompress(b''.join(idat)); packed=zlib.compress(filtered,max(0,min(9,int(level))))
    out=bytearray(b'\x89PNG\r\n\x1a\n'); inserted=False
    for typ,data in chunks:
        if not inserted and typ==b'IEND':
            crc=zlib.crc32(b'IDAT'); crc=zlib.crc32(packed,crc)&0xffffffff
            out += struct.pack('>I',len(packed))+b'IDAT'+packed+struct.pack('>I',crc); inserted=True
        crc=zlib.crc32(typ); crc=zlib.crc32(data,crc)&0xffffffff
        out += struct.pack('>I',len(data))+typ+data+struct.pack('>I',crc)
    tmp=path.with_suffix(path.suffix+'.recompress.tmp'); tmp.write_bytes(out); os.replace(tmp,path); return True


def _copy_with_sha256(src: Path, dst: Path):
    """Copy one render input while hashing the same bytes, avoiding a second full-file read."""
    src=Path(src); dst=Path(dst); h=hashlib.sha256()
    dst.parent.mkdir(parents=True,exist_ok=True)
    with src.open('rb') as r, dst.open('wb') as w:
        while True:
            chunk=r.read(1024*1024)
            if not chunk: break
            w.write(chunk); h.update(chunk)
    try: shutil.copystat(src,dst)
    except OSError: pass
    return h.hexdigest()


def _official_cache_dir(txt: Path, light: Path, camera_total: int, compressed: bool):
    local=os.environ.get('LOCALAPPDATA') or os.environ.get('XDG_CACHE_HOME') or str(Path.home()/'.cache')
    h=hashlib.sha256(); h.update(b'REXOfficialRenderCache/2\0'); h.update(txt.read_bytes()); h.update(b'\0LIGHT\0'); h.update(light.read_bytes())
    h.update(('\0cams=%d\0compress=%d' % (camera_total,1 if compressed else 0)).encode())
    return Path(local)/'REX'/'Cache'/'render-cache-v1'/'official'/h.hexdigest()


def _restore_official_cache(cache: Path, outdir: Path):
    manifest=cache/'CACHE_OK'
    if not manifest.is_file(): return []
    files=[]
    for src in sorted(cache.iterdir()):
        if not src.is_file() or src.name=='CACHE_OK': continue
        dst=outdir/src.name; shutil.copy2(src,dst); files.append(dst)
    return [p for p in files if re.search(r'_\d+\.png$',p.name,re.I)]


def _store_official_cache(cache: Path, official_out, rendered_txt_out=None):
    tmp=cache.with_name(cache.name+'.tmp-%d-%d'%(os.getpid(),time.time_ns()))
    if tmp.exists(): shutil.rmtree(tmp)
    tmp.mkdir(parents=True,exist_ok=False)
    for p in official_out:
        if Path(p).is_file(): shutil.copy2(p,tmp/Path(p).name)
    if rendered_txt_out is not None and Path(rendered_txt_out).is_file(): shutil.copy2(rendered_txt_out,tmp/Path(rendered_txt_out).name)
    (tmp/'CACHE_OK').write_text('ok\n',encoding='ascii')
    cache.parent.mkdir(parents=True,exist_ok=True)
    if cache.exists(): shutil.rmtree(cache)
    tmp.replace(cache)

def prepare_official_hot_workspace(root: Path, shared_drizzle: Path, bp: dict, shared_data_cache=True):
    """Build/reuse a persistent private Drizzle workspace for Level Editor -> Render Level.

    Official renders are serialized by official-render.lock, so recreating the immutable ConsoleApp
    mirror and Data root for every click is pure startup overhead. Keep one private workspace across
    renders, invalidate it only when the proven Drizzle build changes, and clean only per-room outputs.
    The actual renderer is still the exact pinned Drizzle.ConsoleApp `render` verb.
    """
    root=Path(root); shared_drizzle=Path(shared_drizzle)
    hot=root/'cache'/'official-render-hot-v1'
    marker=hot/'.rex_official_hot_workspace.json'
    rel=Path(bp['consoleapp_entrypoint'])
    wanted={
        'schema':'RVE.OfficialHotWorkspace/2',
        'entry':rel.as_posix(),
        'entry_sha256':str(bp.get('consoleapp_entrypoint_sha256') or ''),
        'authoring_core_head':str(bp.get('authoring_core_head') or ''),
        'shared_data_cache':bool(shared_data_cache),
    }

    def valid_workspace():
        if not hot.is_dir() or not marker.is_file(): return False
        try:
            old=json.loads(marker.read_text(encoding='utf-8'))
            if old!=wanted: return False
            entry=hot/rel
            if not entry.is_file(): return False
            expected=wanted['entry_sha256']
            if expected and sha256_file(entry)!=expected: return False
            data=hot/'Data'
            return (data/'Levels').is_dir() and (data/'Graphics'/'Init.txt').is_file() and (data/'Cast').is_dir()
        except Exception:
            return False

    if valid_workspace():
        cleanup_exporter_temp_pngs(hot)
        return hot,hot/rel,True

    tmp=hot.with_name(hot.name+'.tmp-%d-%d'%(os.getpid(),time.time_ns()))
    if tmp.exists() or tmp.is_symlink(): _remove_runtime_tree(tmp)
    tmp.mkdir(parents=True,exist_ok=False)
    try:
        shared_entry=shared_drizzle/rel
        if not shared_entry.is_file(): die('ConsoleApp entrypoint compartilhado ausente: '+str(shared_entry))
        src_out=shared_entry.parent
        dst_out=(tmp/rel).parent
        _copy_tree_without_git(src_out,dst_out)
        worker_entry=tmp/rel
        expected=wanted['entry_sha256']
        if not worker_entry.is_file() or (expected and sha256_file(worker_entry)!=expected):
            die('ConsoleApp espelhado do hot workspace nao bate com BUILD_PROOF')
        prepare_runtime_data_environment(root,tmp,shared_cache=bool(shared_data_cache))
        marker_tmp=tmp/'.rex_official_hot_workspace.json'
        marker_tmp.write_text(json.dumps(wanted,sort_keys=True,separators=(',',':')),encoding='utf-8')
        if hot.exists() or hot.is_symlink(): _remove_runtime_tree(hot)
        tmp.replace(hot)
    except Exception:
        try:
            if tmp.exists() or tmp.is_symlink(): _remove_runtime_tree(tmp)
        except Exception: pass
        raise
    cleanup_exporter_temp_pngs(hot)
    return hot,hot/rel,False

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('txt')
    ap.add_argument('--root', default=str(Path(__file__).resolve().parents[1]))
    ap.add_argument('--outdir', required=True)
    ap.add_argument('--cameras', type=int, default=1)
    ap.add_argument('--cancel-file', default='')
    ap.add_argument('--use-render-cache', type=int, default=1)
    ap.add_argument('--png-compression', type=int, default=0)
    ap.add_argument('--reuse-build', type=int, default=1)
    ap.add_argument('--shared-data-cache', type=int, default=1)
    ap.add_argument('--debug-renders', type=int, default=0)
    a = ap.parse_args()

    root = Path(a.root).resolve()
    txt = Path(a.txt).resolve()
    outdir = Path(a.outdir).resolve()
    camera_total = max(1, int(a.cameras or 1))
    cancel_file = Path(a.cancel_file).resolve() if str(a.cancel_file or '').strip() else None
    perf = RenderProfiler(root, txt.stem)
    perf.emit('python.start','cameras=%d cache=%d compress=%d reuseBuild=%d sharedData=%d debug=%d' %
              (camera_total,int(bool(a.use_render_cache)),int(bool(a.png_compression)),int(bool(a.reuse_build)),int(bool(a.shared_data_cache)),int(bool(a.debug_renders))))

    def cancel_requested():
        return cancel_file is not None and cancel_file.exists()

    def check_cancel(stage):
        if cancel_requested():
            print('RVE_RENDER_CANCELLED|' + str(stage).replace('\n',' '), flush=True)
            raise RenderCancelled(stage)

    def emit_progress(value, status):
        value = max(0.0, min(1.0, float(value)))
        print('RVE_RENDER_PROGRESS|%.4f|%s' % (value, str(status).replace('\n', ' ')), flush=True)

    emit_progress(0.02, 'Validating saved level')
    phase_started=time.perf_counter()
    if not txt.is_file():
        die('Level TXT nao existe: ' + str(txt))
    light = txt.with_suffix('.png')
    if not light.is_file():
        die('Lightmap PNG nao existe ao lado do TXT: ' + str(light))
    perf.emit('input.presence','txtBytes=%d lightBytes=%d' % (txt.stat().st_size,light.stat().st_size), (time.perf_counter()-phase_started)*1000.0)

    if not bool(a.reuse_build):
        emit_progress(0.03, 'Rebuilding pinned Drizzle toolchain')
        build_script=root/'tools'/'build_1_0.py'
        phase_started=time.perf_counter()
        rc=subprocess.run([sys.executable,str(build_script),'--root',str(root),'--fresh'],cwd=str(root)).returncode
        perf.emit('toolchain.rebuild','exit=%d' % rc,(time.perf_counter()-phase_started)*1000.0)
        if rc!=0: die('Fresh Drizzle build failed (exit %d)' % rc)
    else:
        perf.emit('toolchain.reuse','enabled=1')

    phase_started=time.perf_counter()
    proof = root/'proof'/'BUILD_PROOF.json'
    if not proof.is_file():
        die('BUILD_PROOF ausente. Rode BUILD_1.0.bat uma vez para preparar o Drizzle oficial.')
    bp = read_json(proof)
    shared_drizzle = root/'source'/'authoring-core'/'src'/'Drizzle'
    shared_entry = shared_drizzle/bp['consoleapp_entrypoint']
    if not shared_entry.is_file():
        die('Drizzle.ConsoleApp ausente: ' + str(shared_entry))
    perf.emit('toolchain.proof-resolve','entry='+str(shared_entry),(time.perf_counter()-phase_started)*1000.0)

    phase_started=time.perf_counter()
    outdir.mkdir(parents=True, exist_ok=True)
    log_path = outdir/'official_render.log'
    level_name = txt.stem
    data_env = None
    drizzle = None
    entry = None
    persistent_hot_runtime = False
    render_lock_cm = None
    child_proc = None
    live_stop = None
    live_thread = None
    perf.emit('output.prepare','dir='+str(outdir),(time.perf_counter()-phase_started)*1000.0)

    # Audit copies of the exact editor files. Official Render is deliberately *not* a repair
    # path: if RVE wrote a TXT/PNG pair Drizzle cannot consume like the authoring pipeline, fail here and expose it.
    if bool(a.debug_renders):
        phase_started=time.perf_counter()
        shutil.copy2(txt, outdir/'source_level.txt')
        shutil.copy2(light, outdir/'source_lightmap.png')
        perf.emit('debug.source-audit-copy','enabled=1',(time.perf_counter()-phase_started)*1000.0)
    else:
        perf.emit('debug.source-audit-copy','enabled=0')

    phase_started=time.perf_counter()
    lines, contract_errors, contract_warnings, contract_meta = _validate_authoring_core_light_contract(txt, light)
    perf.emit('input.light-contract','errors=%d warnings=%d' % (len(contract_errors),len(contract_warnings)),(time.perf_counter()-phase_started)*1000.0)
    if contract_errors:
        report = outdir/'LIGHT_CONTRACT_ERROR.txt'
        report.write_text('editor light contract validation FAILED\n' +
                          '\n'.join('ERROR: '+x for x in contract_errors) + '\n', encoding='utf-8')
        die('RVE salvou um input de Light diferente do contrato editor renderer toolchain. Veja ' + str(report))

    light_line = lines[3] if len(lines) > 3 else ''
    ang = re.search(r'#lightAngle\s*:\s*([-+0-9.eE]+)', light_line, flags=re.I)
    flat = re.search(r'#flatness\s*:\s*([-+0-9.eE]+)', light_line, flags=re.I)

    # Render Level is normally launched with --use-render-cache 0. Do not hash the complete TXT +
    # lightmap for a cache key that will never be read. Keep the old cache behavior only when the
    # caller explicitly enables it.
    official_cache = None
    phase_started=time.perf_counter()
    if bool(a.use_render_cache):
        official_cache = _official_cache_dir(txt, light, camera_total, bool(a.png_compression))
    perf.emit('cache.key','enabled=%d' % int(bool(a.use_render_cache)),(time.perf_counter()-phase_started)*1000.0)
    if official_cache is not None and not bool(a.debug_renders):
        phase_started=time.perf_counter()
        cached = _restore_official_cache(official_cache, outdir)
        perf.emit('cache.restore','hit=%d files=%d' % (1 if cached else 0,len(cached)),(time.perf_counter()-phase_started)*1000.0)
        if cached:
            emit_progress(1.0, 'Official render cache hit')
            try:
                last=cached[-1]; tmp=outdir/'live_preview.tmp.png'; shutil.copyfile(last,tmp); os.replace(tmp,outdir/'live_preview.png')
                print('RVE_RENDER_PREVIEW|' + str(outdir/'live_preview.png'), flush=True)
            except Exception: pass
            print('OFFICIAL_RENDER_CACHE_HIT', official_cache, len(cached), flush=True)
            print('OFFICIAL_RENDER_DONE', outdir, len(cached), flush=True)
            return 0

    # Input copying/hashing and Drizzle workspace/Data preparation are independent. Prepare them
    # concurrently so Start Render is gated by the slower branch rather than their sum. The final
    # pair is still byte-for-byte private and the actual Drizzle render remains a clean full render.
    render_tmp = None
    render_txt = None
    render_light = None
    light_sha = None
    input_pool = ThreadPoolExecutor(max_workers=2, thread_name_prefix='rex-official-input')
    def prepare_input_pair():
        started=time.perf_counter(); marks={}
        t=time.perf_counter(); tmp=Path(tempfile.mkdtemp(prefix='RVE_OfficialLight_')); marks['tempdirMs']=(time.perf_counter()-t)*1000.0
        rt=tmp/txt.name; rl=tmp/light.name
        t=time.perf_counter(); shutil.copy2(txt,rt); marks['txtCopyMs']=(time.perf_counter()-t)*1000.0
        t=time.perf_counter(); sha=_copy_with_sha256(light,rl); marks['lightCopyShaMs']=(time.perf_counter()-t)*1000.0
        marks['totalMs']=(time.perf_counter()-started)*1000.0
        return tmp,rt,rl,sha,marks
    input_future=input_pool.submit(prepare_input_pair)
    prep_started=time.perf_counter()
    perf.emit('startup.parallel-begin','inputCopy=1 workspaceData=1')

    try:
        check_cancel('before renderer preparation')
        # 0.3.495: Official Render no longer mutates the pinned shared Drizzle checkout.
        # Take one cross-process lock, heal only legacy unowned shared Data left by old
        # hard-killed renders, then render inside the same private workspace model already
        # used by the stable Geometry/Tiles exporter path. A cancelled render therefore
        # cannot poison the next render even if a force-kill is ultimately required.
        render_lock_cm = file_lock(root/'cache'/'official-render.lock', timeout=10.0)
        phase_started=time.perf_counter()
        render_lock_cm.__enter__()
        perf.emit('startup.lock-acquire','path='+str(root/'cache'/'official-render.lock'),(time.perf_counter()-phase_started)*1000.0)
        legacy_data = shared_drizzle/'Data'
        preview_marker = shared_drizzle/'.rve_preview_server_data'
        phase_started=time.perf_counter(); did_recovery=False
        if (legacy_data.exists() or legacy_data.is_symlink()) and not preview_marker.exists() and _looks_like_rex_runtime_data(legacy_data):
            print('OFFICIAL RENDER RECOVERY: reclaiming stale REX-owned shared Drizzle/Data from pre-0.3.495 cancellation', flush=True)
            cleanup_runtime_data_environment(shared_drizzle); did_recovery=True
        perf.emit('startup.legacy-recovery','ran=%d' % int(did_recovery),(time.perf_counter()-phase_started)*1000.0)
        phase_started=time.perf_counter()
        cleanup_exporter_temp_pngs(shared_drizzle)
        perf.emit('startup.shared-temp-cleanup','root='+str(shared_drizzle),(time.perf_counter()-phase_started)*1000.0)
        # Stale-workspace janitorial cleanup is intentionally off the startup critical path.
        # Workspaces are unique and isolated, so old abandoned roots can be reclaimed after this run.
        phase_started=time.perf_counter()
        drizzle, entry, hot_reused = prepare_official_hot_workspace(root, shared_drizzle, bp, shared_data_cache=bool(a.shared_data_cache))
        persistent_hot_runtime = True
        perf.emit('startup.hot-workspace','workspace=%s reused=%d' % (str(drizzle),int(hot_reused)),(time.perf_counter()-phase_started)*1000.0)
        check_cancel('after hot runtime preparation')
        emit_progress(0.06, 'Official Drizzle runtime ready')
        # The hot workspace owns a persistent, already-proven Data root. Do not rebuild it per render.
        data_env = {'persistent_hot':True,'resolved_missing':[]}
        perf.emit('startup.runtime-data','sharedCache=%d hot=1 reused=%d' % (int(bool(a.shared_data_cache)),int(hot_reused)),0.0)
        phase_started=time.perf_counter()
        levels = drizzle/'Data'/'Levels'
        levels.mkdir(parents=True, exist_ok=True)
        perf.emit('startup.levels-dir','path='+str(levels),(time.perf_counter()-phase_started)*1000.0)

        # Resolve any existing level dependency expected by the pinned data root, same
        # resolver used by the normal exporter/preview setup. This does not touch the
        # source level being rendered.
        target = levels/(level_name + '_1.png')
        phase_started=time.perf_counter(); rec=None
        if not target.exists():
            rec = _resolve_missing_data_file(target, root, drizzle, data_env)
            if rec:
                print('OFFICIAL DATA RESOLVE:', rec['target'], '<-', rec['source'], flush=True)
        perf.emit('startup.dependency-resolve','resolved=%d targetExists=%d' % (1 if rec else 0,1 if target.exists() else 0),(time.perf_counter()-phase_started)*1000.0)

        workspace_prep_elapsed=time.perf_counter()-prep_started
        phase_started=time.perf_counter()
        render_tmp,render_txt,render_light,light_sha,input_marks=input_future.result()
        wait_ms=(time.perf_counter()-phase_started)*1000.0
        input_pool.shutdown(wait=False); input_pool=None
        perf.emit('startup.input-pair','tempdirMs=%.3f txtCopyMs=%.3f lightCopyShaMs=%.3f totalMs=%.3f waitMs=%.3f' %
                  (input_marks['tempdirMs'],input_marks['txtCopyMs'],input_marks['lightCopyShaMs'],input_marks['totalMs'],wait_ms),input_marks['totalMs'])
        if bool(a.debug_renders):
            phase_started=time.perf_counter()
            shutil.copy2(render_txt, outdir/'render_input_level.txt')
            shutil.copy2(render_light, outdir/'render_input_lightmap.png')
            perf.emit('startup.debug-render-input-copy','enabled=1',(time.perf_counter()-phase_started)*1000.0)
        print('OFFICIAL START PREP: total=%.3fs input=%.3fs workspaceData=%.3fs (overlapped)' %
              (time.perf_counter()-prep_started,input_marks['totalMs']/1000.0,workspace_prep_elapsed), flush=True)
        perf.emit('startup.ready-for-output-cleanup','parallelTotalMs=%.3f workspaceDataMs=%.3f' %
                  ((time.perf_counter()-prep_started)*1000.0,workspace_prep_elapsed*1000.0))

        # Remove only previous official outputs for this room from the temporary runtime.
        phase_started=time.perf_counter(); removed_previous=0
        for p in levels.glob(level_name + '_*.png'):
            if re.fullmatch(re.escape(level_name) + r'_\d+\.png', p.name, re.IGNORECASE):
                try: p.unlink(); removed_previous+=1
                except OSError: pass
        rendered_txt = levels/(level_name + '.txt')
        try: rendered_txt.unlink(missing_ok=True)
        except OSError: pass
        perf.emit('startup.previous-output-cleanup','removed=%d' % removed_previous,(time.perf_counter()-phase_started)*1000.0)

        phase_started=time.perf_counter()
        env = os.environ.copy()
        # Official Render Level always runs the real Drizzle LevelRenderer.  The checkout is
        # instrumented only so REX can expose diagnostics/live progress; exporting those
        # hundreds of auxiliary PNGs is not part of Rain World's official output and used to
        # add several seconds after the real render work.  Normal renders therefore keep only
        # the already-rendered finalImage bridge.  Debug renders deliberately retain the full
        # capture set for diagnostics.
        for key in list(env):
            if key.startswith('RVE_PREVIEW_') or key.startswith('RVE_CAPTURE_') or key.startswith('RVE_VOXEL_'):
                env.pop(key, None)
        final_only_capture = not bool(a.debug_renders)
        if final_only_capture:
            env['RVE_PREVIEW_FINAL_ONLY'] = '1'
        # Official Render is disposable too. Never leave a resident server-GC/diagnostics host
        # after the render process exits.
        env['DOTNET_gcServer']='0'; env['COMPlus_gcServer']='0'
        env['DOTNET_GCConserveMemory']='9'; env['COMPlus_GCConserveMemory']='9'
        env['DOTNET_GCRetainVM']='0'; env['COMPlus_GCRetainVM']='0'
        env['DOTNET_EnableDiagnostics']='0'; env['COMPlus_EnableDiagnostics']='0'

        cmd = ['dotnet', str(entry), 'render', str(render_txt)]
        perf.emit('startup.process-env','envCount=%d finalOnlyCapture=%d' % (len(env),int(final_only_capture)),(time.perf_counter()-phase_started)*1000.0)
        print('OFFICIAL DRIZZLE RENDER', flush=True)
        print('SOURCE INPUT:', txt, flush=True)
        print('RENDER INPUT:', render_txt, flush=True)
        print('LIGHTMAP:', render_light, flush=True)
        print('LIGHT CONTRACT: exact saved TXT+PNG; no render-time repair; #light=%s #lightType=%s' % (contract_meta.get('light'), contract_meta.get('lightType')), flush=True)
        print('LIGHT PARAMS: angle=%s flatness=%s' % (ang.group(1) if ang else '?', flat.group(1) if flat else '?'), flush=True)
        print('LIGHT SHA256:', light_sha, flush=True)
        print('OUTPUT:', outdir, flush=True)
        print('COMMAND:', ' '.join(cmd), flush=True)
        started = time.time()
        check_cancel('before Drizzle process start')
        emit_progress(0.10, 'Starting official Drizzle renderer')
        live_stop = threading.Event()
        live_seen = {}
        milestone_seen = set()
        process_clock = {'started': None}
        live_preview = outdir/'live_preview.png'
        perf.emit('drizzle.pre-spawn','command=dotnet render')

        def live_preview_worker():
            # The capture pipeline writes several technical buffers per depth (shadow masks,
            # gradients, decal masks, light buffers...). Showing those buffers directly as the
            # main preview causes violent full-frame flashing because they are not visual render
            # frames. Build one stable image instead: accumulate the camera-local projected depth
            # contribution into the same canvas in renderer order, then replace it once with the
            # official final camera. Auxiliary captures remain untouched for exporter/proof use.
            try:
                from PIL import Image, ImageChops
            except Exception:
                Image = None
                ImageChops = None

            current_cam = None
            next_depth = 0
            accumulator = None
            published_final = set()
            last_publish = None
            stop_idle_loops = 0
            worker_started=time.perf_counter(); worker_busy_ms=0.0; worker_loops=0; worker_files_scanned=0

            def publish_image(img, key):
                nonlocal last_publish
                if img is None or key == last_publish:
                    return False
                tmp = live_preview.with_suffix('.tmp.png')
                try:
                    # Low compression keeps the progressive preview cheap; the official camera PNG
                    # remains the authoritative output and is copied separately below.
                    img.save(tmp, format='PNG', compress_level=1)
                    if not _png_size(tmp):
                        return False
                    os.replace(tmp, live_preview)
                    last_publish = key
                    print('RVE_RENDER_PREVIEW|' + str(live_preview), flush=True)
                    return True
                finally:
                    try: tmp.unlink(missing_ok=True)
                    except OSError: pass

            def publish_file(src, key):
                nonlocal last_publish
                if src is None or not src.is_file() or key == last_publish:
                    return False
                tmp = live_preview.with_suffix('.tmp.png')
                try:
                    shutil.copyfile(src, tmp)
                    if not _png_size(tmp):
                        return False
                    os.replace(tmp, live_preview)
                    last_publish = key
                    print('RVE_RENDER_PREVIEW|' + str(live_preview), flush=True)
                    return True
                finally:
                    try: tmp.unlink(missing_ok=True)
                    except OSError: pass

            def load_rgba(src):
                if Image is None:
                    return None
                try:
                    # Copy before closing the file so a renderer write cannot invalidate the image.
                    with Image.open(src) as im:
                        im.load()
                        return im.convert('RGBA').copy()
                except Exception:
                    return None

            def merge_projected(acc, src):
                frame = load_rgba(src)
                if frame is None:
                    return acc
                if acc is None or acc.size != frame.size:
                    acc = Image.new('RGBA', frame.size, (255,255,255,255))
                # Projected captures are initialized to opaque white before the depth contribution
                # is copied in. Paste only pixels that differ from that neutral background, so each
                # depth extends the previous preview instead of replacing the whole screen.
                white = Image.new('RGB', frame.size, (255,255,255))
                diff = ImageChops.difference(frame.convert('RGB'), white)
                mask = diff.convert('L').point(lambda v: 255 if v > 2 else 0)
                acc.paste(frame, (0,0), mask)
                return acc

            while True:
                loop_started=time.perf_counter(); worker_loops+=1
                did_work = False
                try:
                    projected = {}
                    finals = {}
                    for fp in drizzle.glob('vw_cam*.png'):
                        worker_files_scanned+=1
                        if not fp.is_file():
                            continue
                        try:
                            st = fp.stat()
                            if st.st_size <= 32:
                                continue
                        except OSError:
                            continue
                        mraw = re.match(r'vw_cam(\d+)_layer0\.png$', fp.name, re.I)
                        if mraw:
                            ci=int(mraw.group(1)); key=('raw',ci)
                            if key not in milestone_seen:
                                milestone_seen.add(key); perf.emit('drizzle.camera.raw-prefinalize','camera=%d/%d bytes=%d' % (ci+1,camera_total,st.st_size))
                        m = re.match(r'vw_cam(\d+)_proj(\d+)\.png$', fp.name, re.I)
                        if m:
                            ci=int(m.group(1)); depth=int(m.group(2)); projected[(ci, depth)] = fp
                            if depth==0:
                                key=('projected',ci)
                                if key not in milestone_seen:
                                    milestone_seen.add(key); perf.emit('drizzle.camera.projected-begin','camera=%d/%d' % (ci+1,camera_total))
                            continue
                        m = re.match(r'vw_cam(\d+)_official_final\.png$', fp.name, re.I)
                        if m:
                            ci=int(m.group(1)); finals[ci] = fp
                            key=('final',ci)
                            if key not in milestone_seen:
                                milestone_seen.add(key); perf.emit('drizzle.camera.finished-final','camera=%d/%d bytes=%d' % (ci+1,camera_total,st.st_size))

                    # Stock camera PNGs are written to Data/Levels after the internal finished/final
                    # capture. Their first appearance brackets the actual official output stage.
                    for ci in range(camera_total):
                        op=levels/(level_name+'_'+str(ci+1)+'.png'); key=('official',ci)
                        if key in milestone_seen: continue
                        try:
                            if op.is_file() and op.stat().st_size>32:
                                milestone_seen.add(key); perf.emit('drizzle.camera.official-output','camera=%d/%d bytes=%d' % (ci+1,camera_total,op.stat().st_size))
                        except OSError: pass

                    camera_ids = sorted({ci for ci,_ in projected.keys()} | set(finals.keys()))
                    if current_cam is None and camera_ids:
                        current_cam = camera_ids[0]
                        next_depth = 0
                        accumulator = None

                    if current_cam is not None:
                        # Advance exactly in depth order. Even if the renderer writes several PNGs
                        # between polls, this preserves the visual build-up instead of jumping to the
                        # newest technical buffer.
                        src = projected.get((current_cam, next_depth))
                        if src is not None and Image is not None:
                            merged = merge_projected(accumulator, src)
                            if merged is not None:
                                accumulator = merged
                                if publish_image(accumulator, ('proj', current_cam, next_depth)):
                                    did_work = True
                                cam_display = min(camera_total, current_cam + 1)
                                progress = max(0.10, min(0.91, 0.10 + 0.82 * ((current_cam + min(1.0, (next_depth + 1) / 30.0)) / float(camera_total))))
                                emit_progress(progress, 'Rendering camera %d/%d · depth %d/30' % (cam_display, camera_total, next_depth + 1))
                                next_depth += 1
                        elif Image is None:
                            # Pillow is optional for this script. Without it, keep the old safe
                            # final-camera-only behavior rather than ever showing raw technical maps.
                            fin = finals.get(current_cam)
                            if fin is not None and current_cam not in published_final:
                                if publish_file(fin, ('final', current_cam)):
                                    did_work = True
                                published_final.add(current_cam)
                        elif next_depth >= 30 or (live_stop.is_set() and finals.get(current_cam) is not None):
                            fin = finals.get(current_cam)
                            if fin is not None and current_cam not in published_final:
                                if publish_file(fin, ('final', current_cam)):
                                    did_work = True
                                published_final.add(current_cam)
                                cam_display = min(camera_total, current_cam + 1)
                                done = len(published_final)
                                progress = 0.10 + 0.82 * min(1.0, done / float(camera_total))
                                emit_progress(progress, 'Rendering camera %d/%d · final' % (cam_display, camera_total))
                                future = [ci for ci in camera_ids if ci > current_cam]
                                if future:
                                    current_cam = future[0]
                                    next_depth = 0
                                    accumulator = None

                except Exception:
                    # Partially-written PNGs are normal while the renderer advances. Keep the last
                    # valid accumulated frame and retry; never replace it with a broken/blank image.
                    pass

                worker_busy_ms+=(time.perf_counter()-loop_started)*1000.0
                if live_stop.is_set():
                    if did_work:
                        stop_idle_loops = 0
                    else:
                        stop_idle_loops += 1
                    # Give the worker a short drain window for the last projected/final PNG that may
                    # have been atomically completed at process exit, but do not delay completion.
                    if stop_idle_loops >= 3:
                        break
                    live_stop.wait(0.02)
                else:
                    live_stop.wait(0.07)
            perf.emit('live-preview.worker-summary','loops=%d filesScanned=%d busyMs=%.3f wallMs=%.3f publishedFinal=%d' %
                      (worker_loops,worker_files_scanned,worker_busy_ms,(time.perf_counter()-worker_started)*1000.0,len(published_final)),worker_busy_ms)

        cancelled_by_user = threading.Event()
        rc = None
        used_daemon = False
        daemon_state = None
        # Persistent Official Render transport is intentionally disabled. A render owns one
        # ConsoleApp process and the OS reclaims its entire heap when that process exits.
        daemon_reason = 'disabled-nonpersistent'

        with log_path.open('w', encoding='utf-8', errors='replace') as log:
            log.write('RVE OFFICIAL DRIZZLE RENDER\n')
            log.write('SOURCE INPUT: ' + str(txt) + '\n')
            log.write('RENDER INPUT: ' + str(render_txt) + '\n')
            log.write('LIGHTMAP: ' + str(render_light) + '\n')
            log.write('LIGHT CONTRACT: exact saved TXT+PNG; no render-time repair; #light=%s #lightType=%s\n' % (contract_meta.get('light'), contract_meta.get('lightType')))
            log.write('LIGHT PARAMS: angle=%s flatness=%s\n' % (ang.group(1) if ang else '?', flat.group(1) if flat else '?'))
            log.write('LIGHT SHA256: ' + light_sha + '\n')

            if daemon_state is not None:
                log.write('COMMAND: warm official daemon pid=%s port=%s\n\n' %
                          (str(daemon_state.get('pid','?')), str(daemon_state.get('port','?'))))
                log.flush()
                daemon_profile=_official_daemon_profile(root,daemon_state)
                perf.emit('drizzle.transport','mode=daemon pid=%s port=%s profile=%s' %
                          (str(daemon_state.get('pid','?')), str(daemon_state.get('port','?')), daemon_profile))
                daemon_started=time.perf_counter()
                daemon_rc, used_daemon = _run_official_daemon(
                    daemon_state, render_txt, camera_total, perf, emit_progress,
                    cancel_requested, live_preview, log)
                if used_daemon:
                    rc = int(daemon_rc if daemon_rc is not None else 1)
                    perf.emit('drizzle.process-exit','mode=daemon exit=%d runtimeMs=%.3f' %
                              (rc,(time.perf_counter()-daemon_started)*1000.0))
                    if rc == 130:
                        cancelled_by_user.set()

            if not used_daemon:
                # No warm host is available yet (first launch/build mismatch/etc.). Keep the
                # proven one-shot ConsoleApp path as an exact fallback rather than blocking the
                # user's render while a background warmup is being created.
                perf.emit('drizzle.transport','mode=process daemonReason='+daemon_reason)
                log.write('COMMAND: ' + ' '.join(cmd) + '\n')
                log.write('TRANSPORT: one-shot fallback daemonReason=' + daemon_reason + '\n\n')
                log.flush()

                phase_started=time.perf_counter()
                live_thread = threading.Thread(target=live_preview_worker, name='rve-official-live-preview', daemon=True)
                live_thread.start()
                perf.emit('live-preview.thread-start','pollMs=70',(time.perf_counter()-phase_started)*1000.0)

                process_start_perf=time.perf_counter(); process_clock['started']=process_start_perf
                proc = subprocess.Popen(cmd, cwd=str(drizzle), env=env,
                                        stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                        text=True, bufsize=1, errors='replace')
                perf.emit('drizzle.process-spawn','pid=%d' % proc.pid,(time.perf_counter()-process_start_perf)*1000.0)
                child_proc = proc
                cancel_watch_stop = threading.Event()

                def cancel_watch_worker():
                    while not cancel_watch_stop.wait(0.05):
                        if cancel_requested():
                            cancelled_by_user.set()
                            print('RVE_RENDER_PROGRESS|0.0000|Cancelling Drizzle safely...', flush=True)
                            _terminate_process_tree(proc)
                            return
                        if proc.poll() is not None:
                            return

                cancel_thread = threading.Thread(target=cancel_watch_worker, name='rex-official-cancel-watch', daemon=True)
                cancel_thread.start()
                assert proc.stdout is not None
                first_stdout=True
                for line in proc.stdout:
                    now=time.perf_counter()
                    if first_stdout:
                        first_stdout=False; perf.emit('drizzle.first-stdout','afterSpawnMs=%.3f' % ((now-process_start_perf)*1000.0))
                    perf.child_line(process_start_perf,line)
                    sys.stdout.write(line); sys.stdout.flush()
                    log.write('[+%.3fs] %s' % (now-process_start_perf,line)); log.flush()
                wait_started=time.perf_counter()
                rc = proc.wait()
                perf.emit('drizzle.process-exit','mode=process exit=%d runtimeMs=%.3f waitAfterStdoutMs=%.3f' %
                          (rc,(time.perf_counter()-process_start_perf)*1000.0,(time.perf_counter()-wait_started)*1000.0))
                perf.flush_child_lines()
                cancel_watch_stop.set()
                try: cancel_thread.join(timeout=0.5)
                except Exception: pass
                live_stop.set()
                join_started=time.perf_counter()
                try: live_thread.join(timeout=1.0)
                except Exception: pass
                perf.emit('live-preview.thread-drain','alive=%d' % int(live_thread.is_alive()),(time.perf_counter()-join_started)*1000.0)
                child_proc = None

            log.write('\nEXIT: %d\n' % int(rc if rc is not None else 1))
            if cancelled_by_user.is_set() or cancel_requested():
                log.write('CANCELLED BY USER\n')
            log.write('ELAPSED: %.3fs\n' % (time.time()-started))

        child_proc = None
        if cancelled_by_user.is_set() or cancel_requested():
            print('RVE_RENDER_CANCELLED|Official Drizzle render cancelled cleanly', flush=True)
            return 130
        if rc != 0:
            die('Drizzle oficial falhou (exit %d). Veja %s' % (rc, log_path))

        phase_started=time.perf_counter()
        official = []
        for p in sorted(levels.glob(level_name + '_*.png')):
            if re.fullmatch(re.escape(level_name) + r'_\d+\.png', p.name, re.IGNORECASE):
                official.append(p)
        perf.emit('final.scan-official','files=%d' % len(official),(time.perf_counter()-phase_started)*1000.0)
        if not official:
            die('Drizzle terminou sem gerar camera PNG oficial em ' + str(levels))

        emit_progress(0.94, 'Finalizing official camera PNGs')
        official_out=[]
        copy_ms=0.0; compress_ms=0.0; copied_bytes=0
        for p in official:
            t=time.perf_counter(); dst=outdir/p.name; shutil.copy2(p,dst); copy_ms+=(time.perf_counter()-t)*1000.0
            try: copied_bytes+=dst.stat().st_size
            except OSError: pass
            if bool(a.png_compression):
                try:
                    t=time.perf_counter(); _recompress_png(dst,9); compress_ms+=(time.perf_counter()-t)*1000.0
                except Exception as ex: print('PNG COMPRESSION WARNING:',ex,flush=True)
            official_out.append(dst)
        perf.emit('final.camera-copy','files=%d bytes=%d copyMs=%.3f compressMs=%.3f compression=%d' %
                  (len(official_out),copied_bytes,copy_ms,compress_ms,int(bool(a.png_compression))),copy_ms+compress_ms)
        phase_started=time.perf_counter()
        try:
            last = official[-1]
            tmp = live_preview.with_suffix('.tmp.png')
            shutil.copyfile(last, tmp)
            os.replace(tmp, live_preview)
            print('RVE_RENDER_PREVIEW|' + str(live_preview), flush=True)
        except Exception:
            pass
        perf.emit('final.preview-publish','path='+str(live_preview),(time.perf_counter()-phase_started)*1000.0)
        phase_started=time.perf_counter(); rendered_txt_copied=0
        if rendered_txt.is_file():
            shutil.copy2(rendered_txt, outdir/rendered_txt.name); rendered_txt_copied=1
        perf.emit('final.rendered-txt-copy','copied=%d' % rendered_txt_copied,(time.perf_counter()-phase_started)*1000.0)

        if bool(a.debug_renders):
            debug_diag_started=time.perf_counter()
            # Keep the renderer-internal light proof that our capture-only Drizzle
            # instrumentation already emits at FINISHED entry. These files are normally
            # deleted by cleanup_exporter_temp_pngs(), which made the previous official
            # render unable to tell whether Light failed before or after RenderColors.
            # No renderer math is changed here: this is copy-only diagnostics.
            diag_dir = outdir/'light_diagnostics'
            diag_dir.mkdir(parents=True, exist_ok=True)
            diag_files = []
            wanted = []
            wanted.extend(sorted(drizzle.glob('vw_cam*_official_shadow.png')))
            wanted.extend(sorted(drizzle.glob('vw_cam*_official_final.png')))
            wanted.extend(sorted(drizzle.glob('vw_cam*_light_input.png')))
            wanted.extend(sorted(drizzle.glob('vw_cam*_light_active.png')))
            # layerNsh is the direct result of renderLight for each depth plane. Keep all
            # 30 when available so one can distinguish an empty shadowImage from a
            # projection/finalize problem without another render.
            wanted.extend(sorted(drizzle.glob('vw_cam*_sh*.png')))
            seen = set()
            for src in wanted:
                key = src.name.lower()
                if key in seen or not src.is_file():
                    continue
                seen.add(key)
                dst = diag_dir/src.name
                shutil.copy2(src, dst)
                diag_files.append(dst)

            proof_lines = [
                'RVE OFFICIAL LIGHT PIPELINE PROOF',
                'These are COPY-ONLY captures from the same Drizzle render; renderer math is untouched.',
                'Input lightmap SHA256: ' + light_sha,
                'Input flags: #light=%s; #lightType=%s' % (contract_meta.get('light'), contract_meta.get('lightType')),
                'Input params: angle=%s flatness=%s' % (ang.group(1) if ang else '?', flat.group(1) if flat else '?'),
                'Diagnostic files: %d' % len(diag_files),
            ]
            for dp in diag_files:
                try:
                    proof_lines.append('%s  sha256=%s  bytes=%d' % (dp.name, hashlib.sha256(dp.read_bytes()).hexdigest(), dp.stat().st_size))
                except Exception as ex:
                    proof_lines.append('%s  ERROR=%s' % (dp.name, ex))
            (diag_dir/'LIGHT_RENDER_PROOF.txt').write_text('\n'.join(proof_lines)+'\n', encoding='utf-8')
            perf.emit('final.debug-diagnostics','files=%d' % len(diag_files),(time.perf_counter()-debug_diag_started)*1000.0)
        else:
            perf.emit('final.debug-diagnostics','enabled=0')

        phase_started=time.perf_counter()
        manifest = outdir/'OFFICIAL_RENDER_OUTPUT.txt'
        debug_line = ('Light diagnostics: light_diagnostics/LIGHT_RENDER_PROOF.txt\n'
                      if bool(a.debug_renders) else
                      'Light diagnostics: disabled by Rendering / Export preferences\n')
        manifest.write_text(
            'Official Drizzle render (Preview Mode/VoxelWorld bypassed)\n'
            'Source TXT: %s\nSource lightmap: %s\nRender copy: exact byte-for-byte pair; NO light flags repaired\nLight SHA256: %s\nCameras: %d\nFiles:\n%s\n%s' %
            (txt, light, light_sha, len(official), '\n'.join('  '+p.name for p in official), debug_line),
            encoding='utf-8')
        perf.emit('final.manifest-write','path='+str(manifest),(time.perf_counter()-phase_started)*1000.0)
        if bool(a.use_render_cache) and official_cache is not None:
            phase_started=time.perf_counter()
            try:
                _store_official_cache(official_cache, official_out, outdir/rendered_txt.name if rendered_txt.is_file() else None)
                perf.emit('final.cache-store','stored=1',(time.perf_counter()-phase_started)*1000.0)
            except Exception as ex:
                perf.emit('final.cache-store','stored=0 error='+str(ex),(time.perf_counter()-phase_started)*1000.0)
                print('OFFICIAL CACHE STORE WARNING:',ex,flush=True)
        else:
            perf.emit('final.cache-store','enabled=0')
        # Count instrumentation output without reading image contents. This reveals whether capture-I/O
        # is writing hundreds of temporary technical PNGs during an otherwise ordinary Render Level.
        phase_started=time.perf_counter(); tech_count=0; tech_bytes=0
        try:
            for fp in drizzle.glob('vw_cam*.png'):
                if fp.is_file():
                    tech_count+=1
                    try: tech_bytes+=fp.stat().st_size
                    except OSError: pass
        except Exception: pass
        perf.emit('final.instrumentation-footprint','files=%d bytes=%d' % (tech_count,tech_bytes),(time.perf_counter()-phase_started)*1000.0)
        emit_progress(1.0, 'Official Drizzle render finished')
        perf.emit('python.success','officialFiles=%d' % len(official))
        print('OFFICIAL_RENDER_DONE', outdir, len(official), flush=True)
        return 0
    except RenderCancelled:
        print('RVE_RENDER_CANCELLED|Official Drizzle render cancelled before/around process start', flush=True)
        return 130
    finally:
        # Keep the Python owner alive long enough to unwind the renderer. This is the part
        # pre-0.3.495 skipped when C# killed the process tree, leaving Drizzle/Data behind.
        cleanup_total=time.perf_counter()
        try:
            if live_stop is not None: live_stop.set()
        except Exception: pass
        try:
            t=time.perf_counter()
            if child_proc is not None and child_proc.poll() is None: _terminate_process_tree(child_proc)
            perf.emit('cleanup.child-process','active=%d' % int(child_proc is not None),(time.perf_counter()-t)*1000.0)
        except Exception: pass
        try:
            t=time.perf_counter()
            if live_thread is not None and live_thread.is_alive(): live_thread.join(timeout=0.5)
            perf.emit('cleanup.live-thread','alive=%d' % int(live_thread is not None and live_thread.is_alive()),(time.perf_counter()-t)*1000.0)
        except Exception: pass
        if drizzle is not None:
            if data_env is not None and not persistent_hot_runtime:
                try:
                    t=time.perf_counter(); cleanup_runtime_data_environment(drizzle)
                    perf.emit('cleanup.runtime-data','workspace='+str(drizzle),(time.perf_counter()-t)*1000.0)
                except Exception: pass
            elif persistent_hot_runtime:
                perf.emit('cleanup.runtime-data','workspace='+str(drizzle)+' persistent=1 kept=1',0.0)
            try:
                t=time.perf_counter(); cleanup_exporter_temp_pngs(drizzle)
                perf.emit('cleanup.temp-pngs','workspace='+str(drizzle),(time.perf_counter()-t)*1000.0)
            except Exception: pass
            if not persistent_hot_runtime:
                try:
                    t=time.perf_counter(); _remove_runtime_tree(drizzle)
                    perf.emit('cleanup.workspace-remove','workspace='+str(drizzle),(time.perf_counter()-t)*1000.0)
                except Exception: pass
            else:
                perf.emit('cleanup.workspace-remove','workspace='+str(drizzle)+' persistent=1 kept=1',0.0)
        try:
            if input_pool is not None:
                t=time.perf_counter(); input_pool.shutdown(wait=False, cancel_futures=True)
                perf.emit('cleanup.input-pool','cancelled=1',(time.perf_counter()-t)*1000.0)
        except Exception: pass
        try:
            if render_tmp is not None:
                t=time.perf_counter(); shutil.rmtree(render_tmp, ignore_errors=True)
                perf.emit('cleanup.input-temp','path='+str(render_tmp),(time.perf_counter()-t)*1000.0)
        except Exception: pass
        # Reclaim abandoned official workspaces after the render/cancel has left the critical path.
        try:
            t=time.perf_counter(); stale_removed=_cleanup_stale_official_workspaces(root)
            perf.emit('cleanup.stale-workspaces','removed=%d' % stale_removed,(time.perf_counter()-t)*1000.0)
        except Exception: pass
        if cancel_file is not None:
            try:
                t=time.perf_counter(); cancel_file.unlink(missing_ok=True)
                perf.emit('cleanup.cancel-file','path='+str(cancel_file),(time.perf_counter()-t)*1000.0)
            except Exception: pass
        if render_lock_cm is not None:
            try:
                t=time.perf_counter(); render_lock_cm.__exit__(None, None, None)
                perf.emit('cleanup.lock-release','released=1',(time.perf_counter()-t)*1000.0)
            except Exception: pass
        try: perf.emit('cleanup.total','done=1',(time.perf_counter()-cleanup_total)*1000.0)
        except Exception: pass


if __name__ == '__main__':
    raise SystemExit(main())
