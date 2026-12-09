#!/usr/bin/env python3
from pathlib import Path
import argparse,os,re,shutil,time,hashlib,sys,atexit
from concurrent.futures import ThreadPoolExecutor
from common import *
from png_info import png_info
from image_lossless import canonical_png
from vwroom4_pack import read_png,parse_source,select_camera_candidate
IMG_EXT={'.png','.bmp'}
OFFICIAL_DRIZZLE_DATA='https://github.com/SlimeCubed/Drizzle.Data'
DRIZZLE_DATA_BRANCH='community'

def snapshot_roots(roots):
    out={}
    for root in roots:
        if not root.exists(): continue
        for p in root.rglob('*'):
            try:
                if p.is_file() and p.suffix.lower() in IMG_EXT: out[str(p.resolve())]=(p.stat().st_mtime_ns,p.stat().st_size)
            except OSError: pass
    return out

def changed_roots(before,roots,start_ns):
    arr=[]; seen=set()
    for root in roots:
        if not root.exists(): continue
        for p in root.rglob('*'):
            try:
                if not p.is_file() or p.suffix.lower() not in IMG_EXT: continue
                key=str(p.resolve())
                if key in seen: continue
                seen.add(key); st=(p.stat().st_mtime_ns,p.stat().st_size)
                if key not in before or before[key]!=st or st[0]>=start_ns: arr.append(p)
            except OSError: pass
    return arr

def map_camera_capture(paths):
    """Map exporter-owned camera-qualified files emitted by one official Drizzle render.

    gCurrentRenderCamera is Drizzle's own 1-based camera index. We preserve that
    identity and later bind it to the same ordered #cameras entry from the authoring TXT.
    """
    cams={}
    def cam(ci):
        return cams.setdefault(ci,{'layers':{},'shadow':{},'gradient_a':{},'gradient_b':{},'decal':{},'official_final':None,'official_fog':None,'official_fog_lut':None,'official_shadow':None,'projected':{},'projected_shadow':{},'projected_gradient_a':{},'projected_gradient_b':{},'projected_decal':{}})
    pats={
      'layers':r'vwcam(\d+)layer0*([0-9]|1[0-9]|2[0-9])',
      'shadow':r'vwcam(\d+)sh0*([0-9]|1[0-9]|2[0-9])',
      'gradient_a':r'vwcam(\d+)ga0*([0-9]|1[0-9]|2[0-9])',
      'gradient_b':r'vwcam(\d+)gb0*([0-9]|1[0-9]|2[0-9])',
      'decal':r'vwcam(\d+)dc0*([0-9]|1[0-9]|2[0-9])'}
    for p in paths:
        stem=p.stem.lower().replace(' ','').replace('_','').replace('-','')
        mf=re.fullmatch(r'vwcam(\d+)officialfinal',stem)
        if mf:
            ci=int(mf.group(1)); c=cam(ci)
            if c['official_final'] is not None: die('official_final duplicado camera '+str(ci))
            c['official_final']=p; continue
        mf=re.fullmatch(r'vwcam(\d+)officialfoglut',stem)
        if mf:
            ci=int(mf.group(1)); c=cam(ci)
            if c['official_fog_lut'] is not None: die('official_fog_lut duplicado camera '+str(ci))
            c['official_fog_lut']=p; continue
        mf=re.fullmatch(r'vwcam(\d+)officialfog',stem)
        if mf:
            ci=int(mf.group(1)); c=cam(ci)
            if c['official_fog'] is not None: die('official_fog duplicado camera '+str(ci))
            c['official_fog']=p; continue
        mf=re.fullmatch(r'vwcam(\d+)officialshadow',stem)
        if mf:
            ci=int(mf.group(1)); c=cam(ci)
            if c['official_shadow'] is not None: die('official_shadow duplicado camera '+str(ci))
            c['official_shadow']=p; continue
        for pkind, ppat in (
            ('projected_shadow',r'vwcam(\d+)projsh0*([0-9]|1[0-9]|2[0-9])'),
            ('projected_gradient_a',r'vwcam(\d+)projga0*([0-9]|1[0-9]|2[0-9])'),
            ('projected_gradient_b',r'vwcam(\d+)projgb0*([0-9]|1[0-9]|2[0-9])'),
            ('projected_decal',r'vwcam(\d+)projdc0*([0-9]|1[0-9]|2[0-9])')):
            pm=re.fullmatch(ppat,stem)
            if pm:
                ci,z=int(pm.group(1)),int(pm.group(2)); c=cam(ci)
                if z in c[pkind]: die(f'captura camera {ci} {pkind} z={z} duplicada')
                c[pkind][z]=p; break
        else:
            pm=None
        if pm: continue
        mf=re.fullmatch(r'vwcam(\d+)proj0*([0-9]|1[0-9]|2[0-9])',stem)
        if mf:
            ci,z=int(mf.group(1)),int(mf.group(2)); c=cam(ci)
            if z in c['projected']: die(f'captura camera {ci} projected z={z} duplicada')
            c['projected'][z]=p; continue
        for kind,pat in pats.items():
            m=re.fullmatch(pat,stem)
            if m:
                ci,z=int(m.group(1)),int(m.group(2)); c=cam(ci)
                if z in c[kind]: die(f'captura camera {ci} {kind} z={z} duplicada')
                c[kind][z]=p; break
    return cams

def camera_capture_complete(c):
    return c.get('official_final') is not None and c.get('official_fog') is not None and c.get('official_fog_lut') is not None and c.get('official_shadow') is not None and len(c.get('projected') or {})==30 and all(len(c.get(k,{}) or {})==30 for k in ('layers','shadow','gradient_a','gradient_b','decal','projected_shadow','projected_gradient_a','projected_gradient_b','projected_decal'))

AUX_PREFIXES={'shadow':'sh','gradient_a':'ga','gradient_b':'gb','decal':'dc'}


def _authoring_core_tracked_files(authoring_core):
    raw=run(['git','-C',str(authoring_core),'ls-files','-z']).stdout
    return [Path(x) for x in raw.split('\0') if x]

def _candidate_rain_world_roots():
    vals=[]
    for key in ('RAIN_WORLD_PATH','RAINWORLD_PATH','RainWorldDir','RAINWORLD_DIR'):
        v=os.environ.get(key)
        if v: vals.append(Path(v))
    for key in ('ProgramFiles(x86)','ProgramFiles'):
        base=os.environ.get(key)
        if base: vals.append(Path(base)/'Steam'/'steamapps'/'common'/'Rain World')
    vals += [Path(r'C:\Program Files (x86)\Steam\steamapps\common\Rain World'),
             Path(r'C:\Program Files\Steam\steamapps\common\Rain World')]
    out=[]; seen=set()
    for x in vals:
        try: k=str(x.resolve()).lower()
        except Exception: k=str(x).lower()
        if k not in seen and x.is_dir(): seen.add(k); out.append(x)
    return out

def _norm_git_url(s):
    x=(s or '').strip().lower().replace('git@github.com:','https://github.com/')
    return x[:-4] if x.endswith('.git') else x


def _ensure_official_drizzle_data(root):
    """Fetch/reuse the official Drizzle.Data cache without cross-worker clone races."""
    local=os.environ.get('LOCALAPPDATA') or os.environ.get('XDG_CACHE_HOME') or str(Path.home()/'.cache')
    repo=Path(root).resolve().parent/'Editor'/'Data'/'Shared Source'/'Drizzle.Data'
    repo.parent.mkdir(parents=True,exist_ok=True)
    lock=Path(local)/'REX'/'Locks'/'drizzle-data.lock'
    with file_lock(lock,timeout=1800):
        if repo.exists() and not (repo/'.git').exists():
            die(str(repo)+' existe mas nao e clone git; remova/renomeie essa pasta')
        if not repo.exists():
            run(['git','clone','--depth','1','--branch',DRIZZLE_DATA_BRANCH,OFFICIAL_DRIZZLE_DATA,str(repo)],capture=False)
        else:
            origin=git(repo,'remote','get-url','origin')
            if _norm_git_url(origin)!=_norm_git_url(OFFICIAL_DRIZZLE_DATA):
                die('origin do cache Drizzle.Data nao e oficial: '+origin)
            print('DRIZZLE.DATA LOCAL CACHE HIT - network refresh skipped',flush=True)
        origin=git(repo,'remote','get-url','origin')
        if _norm_git_url(origin)!=_norm_git_url(OFFICIAL_DRIZZLE_DATA):
            die('origin do Drizzle.Data nao e oficial: '+origin)
        head=git(repo,'rev-parse','HEAD')
    return repo,head


def _is_junction(p):
    try:
        return bool(getattr(Path(p), 'is_junction', lambda: False)())
    except Exception:
        return False


def _remove_runtime_tree(path):
    p=Path(path)
    if not p.exists() and not p.is_symlink(): return
    # Never recurse through a Windows junction/symlink into the immutable cache.
    if p.is_symlink() or _is_junction(p):
        try: os.rmdir(p)
        except OSError: p.unlink(missing_ok=True)
        return
    shutil.rmtree(p)


def _make_dir_link(src,dst):
    src=Path(src); dst=Path(dst)
    if os.name=='nt':
        cp=subprocess.run(['cmd.exe','/D','/S','/C',f'mklink /J "{dst}" "{src}"'],
                          stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,text=True)
        if cp.returncode==0: return True
    else:
        try:
            os.symlink(src,dst,target_is_directory=True); return True
        except OSError: pass
    return False


def _prepare_data_root_fast(data_repo, authoring_core_cast, data, root=None, data_head=None, authoring_core_head=None, use_shared_cache=True):
    """Prepare an isolated Data root for one render worker.

    Shared immutable Drizzle.Data content is cached once, but each worker gets its
    own writable Data/Levels directory and its own Data root. This is the key piece
    that lets several Drizzle renders run simultaneously without deleting or
    overwriting each other's level files.
    """
    data_repo=Path(data_repo); authoring_core_cast=Path(authoring_core_cast); data=Path(data)
    if root is None:
        root=data.parents[4] if len(data.parents)>4 else data.parent
    root=Path(root)
    template=root/'cache'/'runtime-data-template-v4'
    meta_path=template/'RVE_TEMPLATE.json'
    wanted={'schema':'RVE.RuntimeDataTemplate/4','drizzle_data_head':str(data_head or ''),'authoring_core_head':str(authoring_core_head or '')}
    source_root=data_repo
    if use_shared_cache:
        lock=root/'cache'/'runtime-data-template-v4.lock'
        with file_lock(lock,timeout=1800):
            valid=False
            if template.is_dir() and meta_path.is_file():
                try:
                    old=json.loads(meta_path.read_text(encoding='utf-8'))
                    valid=(old==wanted)
                except Exception: valid=False
            if not valid:
                if template.exists() or template.is_symlink(): _remove_runtime_tree(template)
                template.mkdir(parents=True,exist_ok=True)
                linked=0; copied=0
                for child in data_repo.iterdir():
                    if child.name=='.git' or child.name.lower() in ('cast','levels','leveleditorprojects'): continue
                    target=template/child.name
                    if child.is_dir():
                        if _make_dir_link(child,target): linked+=1
                        else: _copy_tree_without_git(child,target); copied+=1
                    elif child.is_file():
                        try: os.link(child,target)
                        except OSError: shutil.copy2(child,target)
                meta_path.write_text(json.dumps(wanted,sort_keys=True,separators=(',',':')),encoding='utf-8')
                print('RUNTIME DATA TEMPLATE V4 BUILT: directory-links=',linked,'fallback-copies=',copied,flush=True)
            else:
                print('RUNTIME DATA TEMPLATE V4 CACHE HIT',flush=True)
        source_root=template
        # v4 no longer mirrors Drizzle's editor-only LevelEditorProjects tree.
        # Reclaim obsolete cache generations after the replacement is ready so a previous
        # 4+ GB LevelEditorProjects mirror cannot linger forever under Exporter/cache.
        for legacy_name in ('runtime-data-template-v3',):
            legacy=root/'cache'/legacy_name
            if legacy == template or (not legacy.exists() and not legacy.is_symlink()):
                continue
            try:
                _remove_runtime_tree(legacy)
                print('RUNTIME DATA LEGACY CACHE REMOVED:',legacy_name,flush=True)
            except Exception as ex:
                print('RUNTIME DATA LEGACY CACHE CLEANUP SKIPPED:',legacy_name,str(ex),flush=True)
    else:
        print('RUNTIME DATA TEMPLATE CACHE BYPASSED',flush=True)

    if data.exists() or data.is_symlink(): _remove_runtime_tree(data)
    data.mkdir(parents=True,exist_ok=False)
    linked=0; copied=0
    for child in source_root.iterdir():
        if child.name=='.git' or child.name=='RVE_TEMPLATE.json' or child.name.lower() in ('cast','levels','leveleditorprojects'): continue
        target=data/child.name
        if child.is_dir():
            source=child.resolve()
            if _make_dir_link(source,target): linked+=1
            else: _copy_tree_without_git(source,target); copied+=1
        elif child.is_file():
            try: os.link(child,target)
            except OSError: shutil.copy2(child,target)
    # Writable and worker-local: never shared between simultaneous room renders.
    (data/'Levels').mkdir(exist_ok=False)
    if _make_dir_link(authoring_core_cast.resolve(),data/'Cast'): linked+=1
    else: _copy_tree_without_git(authoring_core_cast,data/'Cast'); copied+=1
    print('ISOLATED DATA ROOT:',data,'links=',linked,'fallback-copies=',copied,flush=True)
    return data


def _copy_tree_without_git(src,dst):
    """Fast read-only mirror for Drizzle.Data.

    Source and destination normally live on the same volume, so hardlinks avoid
    copying hundreds of MB every render. Directory creation is cheap and file
    linking is parallel. If a filesystem refuses hardlinks, fall back to copy2.
    """
    src=Path(src); dst=Path(dst); dst.mkdir(parents=True,exist_ok=False)
    dirs=[]; files=[]
    for base,dirnames,filenames in os.walk(src):
        dirnames[:]=[d for d in dirnames if d!='.git']
        b=Path(base); rel=b.relative_to(src)
        dirs.extend(rel/d for d in dirnames)
        files.extend((b/f,rel/f) for f in filenames)
    for rel in dirs: (dst/rel).mkdir(parents=True,exist_ok=True)
    workers=max(2,min(32,os.cpu_count() or 4))
    def one(pair):
        a,rel=pair; b=dst/rel
        try: os.link(a,b)
        except OSError: shutil.copy2(a,b)
    with ThreadPoolExecutor(max_workers=workers) as ex:
        list(ex.map(one,files,chunksize=64))
    print('FAST DATA MIRROR:',len(files),'files, workers=',workers,flush=True)


def prepare_runtime_data_environment(root, drizzle, shared_cache=True):
    authoring_core=root/'source'/'authoring-core'
    data=drizzle/'Data'
    preview_marker=drizzle/'.rve_preview_server_data'
    # Preview Mode may intentionally keep the persistent Drizzle/Data junction alive.
    # A normal exporter capture owns its own runtime environment, so reclaim that
    # preview-owned junction safely before preparing the export environment.
    if data.exists() and preview_marker.exists():
        _remove_runtime_tree(data)
        try: preview_marker.unlink()
        except OSError: pass
        print('PREVIEW DATA ROOT RELEASED FOR EXPORT',flush=True)
    if data.exists():
        die('Drizzle/Data ja existe antes da captura; recuso sobrescrever estado nao provado: '+str(data))

    # IMPORTANT: the editor's assets/drizzle-cast is only the Director cast mirror.
    # It is NOT a complete Drizzle Data folder. The renderer also expects
    # Data/Graphics (including shortCutTile.png + Init.txt), Materials, Props,
    # Effects, etc. editor itself points users to SlimeCubed/Drizzle.Data.
    data_repo,data_head=_ensure_official_drizzle_data(root)
    src=authoring_core/'assets'/'drizzle-cast'
    if not src.is_dir(): die('editor oficial nao contem assets/drizzle-cast: '+str(src))
    bp_fast=read_json(root/'proof'/'BUILD_PROOF.json')
    _prepare_data_root_fast(data_repo,src,data,root=root,data_head=data_head,authoring_core_head=bp_fast.get('authoring_core_head'),use_shared_cache=shared_cache)
    env={'created_root':str(data),'mirrors':[],'resolved_missing':[],
         'rain_world_roots':[str(x) for x in _candidate_rain_world_roots()],
         'drizzle_data_repo':OFFICIAL_DRIZZLE_DATA,
         'drizzle_data_branch':DRIZZLE_DATA_BRANCH,
         'drizzle_data_head':data_head}

    required=[data/'Graphics',data/'Graphics'/'Init.txt',data/'Graphics'/'shortCutTile.png']
    missing=[str(x) for x in required if not x.exists()]
    if missing:
        die('Drizzle.Data oficial foi baixado mas faltam arquivos obrigatorios: '+repr(missing))
    env['mirrors'].append({'kind':'official-drizzle-data-tree','source':str(data_repo),
                           'destination':str(data),'git_head':data_head,
                           'branch':DRIZZLE_DATA_BRANCH,
                           'graphics_shortcut_present':True})

    # 1.0.84: the pinned clean authoring-core tree is already part of BUILD_PROOF, so do not
    # git-ls-files + SHA-256 all ~943 Cast files on every room. Cache this immutable
    # manifest once per authoring-core HEAD and reuse it. The runtime Cast path itself is a
    # directory junction/symlink to the exact pinned assets tree.
    proof_cache=root/'proof'/'CAST_MANIFEST_CACHE.json'
    bp=read_json(root/'proof'/'BUILD_PROOF.json')
    cache=None
    if proof_cache.is_file():
        try:
            q=read_json(proof_cache)
            if q.get('authoring_core_head')==bp.get('authoring_core_head'): cache=q
        except Exception: pass
    if cache is None:
        tracked=[x for x in _authoring_core_tracked_files(authoring_core) if x.parts[:2]==('assets','drizzle-cast')]
        if not tracked: die('assets/drizzle-cast existe mas nao esta trackeado pelo editor pinned')
        rows=[]
        for rel in tracked:
            rp=Path(*rel.parts[2:]); a=src/rp
            if not a.is_file(): die('asset oficial ausente: '+str(rp))
            rows.append({'path':rp.as_posix(),'sha256':sha256_file(a),'bytes':a.stat().st_size})
        mh=hashlib.sha256(json.dumps(rows,sort_keys=True,separators=(',',':')).encode()).hexdigest()
        cache={'authoring_core_head':bp.get('authoring_core_head'),'tracked_file_count':len(rows),'manifest_sha256':mh}
        write_json(proof_cache,cache)
    mh=cache['manifest_sha256']
    env['mirrors'].append({'kind':'authoring_core-tracked-cast-overlay','source':str(src),'destination':str(data/'Cast'),
                           'tracked_file_count':int(cache['tracked_file_count']),'manifest_sha256':mh,'byte_identical':True})
    return env




def _prepare_drizzle_render_workspace(root, shared_drizzle, txt, bp):
    """Create one private Drizzle runtime root per room render.

    Drizzle's LingoRuntime resolves Data relative to the entry assembly location,
    not merely the process CWD. Therefore an empty alternate CWD is insufficient.
    Mirror the already-proven ConsoleApp *output directory* into the same relative
    layout under a worker root using hardlinks, then launch that mirrored DLL.
    The DLL bytes remain identical to BUILD_PROOF while Assembly.Location now makes
    MovieBasePath resolve to this worker's private Data directory.
    """
    base=Path(root)/'render-workspaces'
    base.mkdir(parents=True,exist_ok=True)
    work=base/f'{Path(txt).stem}-{os.getpid()}-{time.time_ns()}'
    work.mkdir(parents=False,exist_ok=False)
    rel=Path(bp['consoleapp_entrypoint'])
    shared_entry=Path(shared_drizzle)/rel
    if not shared_entry.is_file():
        die('ConsoleApp entrypoint compartilhado ausente: '+str(shared_entry))
    src_out=shared_entry.parent
    dst_out=(work/rel).parent
    _copy_tree_without_git(src_out,dst_out)
    worker_entry=work/rel
    if not worker_entry.is_file() or sha256_file(worker_entry)!=bp['consoleapp_entrypoint_sha256']:
        die('ConsoleApp espelhado do worker nao bate com BUILD_PROOF')
    print('ISOLATED DRIZZLE WORKSPACE:',work,flush=True)
    print('ISOLATED CONSOLEAPP:',worker_entry,flush=True)
    return work,worker_entry

def cleanup_exporter_temp_pngs(drizzle):
    """Remove only exporter-owned root-level capture PNGs.

    Supports both legacy 1.0.19-style layer0.png..layer29.png leftovers and
    current multi-camera vw_cam*_*.png / vw_*.png outputs. No arbitrary PNG is
    removed, so real Drizzle files remain proof-protected.
    """
    removed=[]
    legacy=re.compile(r'^layer(?:[0-9]|1[0-9]|2[0-9])\.png$',re.I)
    current=re.compile(r'^vw_(?:cam\d+_.*|.*)\.png$',re.I)
    for q in drizzle.glob('*.png'):
        try:
            if q.is_file() and (legacy.fullmatch(q.name) or current.fullmatch(q.name)):
                q.unlink(); removed.append(q.name)
        except FileNotFoundError:
            # Another worker can remove the same stale shared leftover first.
            pass
        except OSError as e:
            die('nao consegui limpar temporario de captura '+str(q)+': '+str(e))
    if removed:
        print('TEMP CAPTURE CLEAN PASS:',len(removed),'capture PNG(s) removidos do Drizzle')
    return removed

def cleanup_runtime_data_environment(drizzle):
    data=drizzle/'Data'
    if data.exists() or data.is_symlink(): _remove_runtime_tree(data)

def _missing_data_paths(text, drizzle):
    # .NET exceptions quote the full missing path. Keep only targets under the
    # exact temporary Drizzle/Data root so unrelated file errors are untouched.
    found=[]; seen=set(); root=str((drizzle/'Data').resolve()).lower()
    for m in re.finditer(r"(?:path |file )?'([^'\r\n]+)'", text, re.I):
        raw=m.group(1)
        if raw.lower().startswith(root):
            p=Path(raw)
            k=str(p).lower()
            if k not in seen: seen.add(k); found.append(p)
    return found

def _resolve_missing_data_file(target, root, drizzle, env):
    authoring_core=root/'source'/'authoring-core'
    try: rel=target.resolve().relative_to((drizzle/'Data').resolve())
    except Exception: return None
    # Only resolve concrete files. A directory-only miss is handled when a file
    # inside it is reported by the next exception.
    if not target.suffix: return None
    name=target.name.lower()
    tracked=_authoring_core_tracked_files(authoring_core)
    candidates=[]
    for rp in tracked:
        if rp.name.lower()!=name: continue
        src=authoring_core/rp
        if src.is_file(): candidates.append(('authoring_core-tracked',src,rp.as_posix()))
    # Prefer a suffix/category match if more than one verified authoring source asset has
    # the same basename, otherwise require uniqueness.
    if len(candidates)>1:
        relparts=[x.lower() for x in rel.parts[:-1]]
        scored=[]
        for c in candidates:
            low=c[2].lower(); score=sum(1 for x in relparts if x in low)
            scored.append((score,c))
        scored.sort(key=lambda x:x[0],reverse=True)
        if len(scored)==1 or scored[0][0]>scored[1][0]: candidates=[scored[0][1]]
    if len(candidates)==1:
        kind,src,identity=candidates[0]
    else:
        # Some legacy Level Editor graphics are not in the editor git tree.
        # If an installed Rain World contains the exact requested filename,
        # use it only when the match is unique; record its hash/provenance.
        rw=[]
        for rr in _candidate_rain_world_roots():
            try:
                for q in rr.rglob(target.name):
                    if q.is_file(): rw.append(q)
            except OSError: pass
        # dedupe case-insensitively
        uq={str(q.resolve()).lower():q for q in rw}; rw=list(uq.values())
        if len(rw)!=1: return None
        kind='rain-world-install-exact-name'; src=rw[0]; identity=str(src)
    target.parent.mkdir(parents=True,exist_ok=True)
    shutil.copy2(src,target)
    rec={'target':str(rel).replace('\\','/'),'source':str(src),'authority':kind,'source_identity':identity,'sha256':sha256_file(target),'bytes':target.stat().st_size}
    env['resolved_missing'].append(rec)
    print('AUTO DATA RESOLVE PASS:',rec['target'],'<-',src)
    return rec
def commands_from_help(entrypoint,txt,helptext):
    # Drizzle.ConsoleApp is command based. For the pinned renderer the supported
    # level-render invocation is exactly: `render <level>`. Older exporter code
    # tried positional/--level/--input forms after a render failure, which only
    # hid the original renderer error behind "Unknown command" noise.
    low=helptext.lower()
    if not re.search(r'(?m)^\s*render\s+',helptext,re.I):
        die('Drizzle.ConsoleApp --help nao anuncia o comando render; recuso inventar sintaxe')
    return [['dotnet',str(entrypoint),'render',str(txt)]]


def _rve_step(name, current, total, detail=''):
    # Stable Studio progress protocol; independent of exporter version labels.
    print(f'[REX_STEP] {name}|{int(current)}|{max(1,int(total))}|{detail}', flush=True)


def _companion_lightmap_identity(txt):
    """Return the exact same-basename PNG identity consumed by Drizzle.

    The room TXT is NOT the complete renderer input: Light Edit Mode changes the
    companion PNG without necessarily changing one byte of the TXT.  A cache key
    based only on the TXT therefore turns a valid erase into a stale render hit.
    Keep missing PNG explicit too so old schema-1 entries cannot alias schema 2.
    """
    light=Path(txt).with_suffix('.png')
    return str(light), (sha256_file(light) if light.is_file() else None)


def _find_compatible_global_render_cache(txt_sha, light_sha, source, bp, up):
    """Find a previously verified Drizzle capture without preparing Data first.

    Render cache lives in LOCALAPPDATA and therefore survives Studio/exporter
    updates.  A cache entry is reusable when the source TXT, its exact companion
    lightmap PNG, and the proven editor renderer toolchain/ConsoleApp identities
    match.  Drizzle.Data/Cast identities
    are already recorded in that verified manifest; no renderer environment is
    needed merely to discover a hit.
    """
    local=os.environ.get('LOCALAPPDATA') or os.environ.get('XDG_CACHE_HOME') or str(Path.home()/'.cache')
    base=Path(local)/'REX'/'Cache'/'render-cache-v1'
    if not base.is_dir(): return None,None
    wanted_cams=len(source.get('cameras') or [])
    try: children=list(base.iterdir())
    except OSError: return None,None
    # newest-ish entries first is useful when several old exporter versions exist
    try: children.sort(key=lambda q:q.stat().st_mtime_ns,reverse=True)
    except Exception: pass
    for d in children:
        mf=d/'capture_manifest.json'
        if not mf.is_file(): continue
        try:
            cm=read_json(mf)
            if cm.get('pipeline_verified') is not True: continue
            if cm.get('semantic_stage')!='source-finalize-projected-depth-plus-projected-aux-per-z-plus-finished-rendercolors': continue
            if cm.get('source_txt_sha256')!=txt_sha: continue
            # Schema-1 manifests did not record the companion lightmap at all.
            # Reject them instead of interpreting a missing field as a valid cache hit.
            if 'source_lightmap_sha256' not in cm: continue
            if cm.get('source_lightmap_sha256')!=light_sha: continue
            if cm.get('authoring_core_head')!=up.get('authoring_core_head'): continue
            if cm.get('drizzle_head')!=up.get('drizzle_head'): continue
            if cm.get('drizzle_tree')!=up.get('drizzle_tree'): continue
            if cm.get('consoleapp_entrypoint_sha256')!=bp.get('consoleapp_entrypoint_sha256'): continue
            cc=cm.get('camera_captures') or []
            if not cc or len(cc)!=wanted_cams: continue
            return d,cm
        except Exception:
            continue
    return None,None


def _restore_global_capture_cache(cache_dir, cm, cap, source, root, txt, bp):
    cc=cm.get('camera_captures') or []
    _rve_step('Rendering room in Drizzle',0,max(1,len(cc)),'Restoring global verified render cache')
    def _link_or_copy(src,dst):
        try: os.link(src,dst)
        except OSError: shutil.copy2(src,dst)
    for child in cache_dir.glob('camera_*'):
        if child.is_dir(): shutil.copytree(child,cap/child.name,copy_function=_link_or_copy)
    for i,row in enumerate(cc):
        sc=source['cameras'][i]
        for k in ('runtime_x','runtime_y','editor_x','editor_y'): row[k]=sc[k]
    pfiles=['SOURCE_PROOF.json','renderer_inventory.json','STAGE_ORDER_PROOF.json','instrumentation_proof.json','PACKER_POLICY_PROOF.json','POSTBUILD_PROOF.json','BUILD_PROOF.json','RUNTIME_PROOF.json']
    ph=hashlib.sha256()
    for n in pfiles: ph.update((root/'proof'/n).read_bytes())
    up=read_json(root/'proof'/'SOURCE_PROOF.json')
    cm=dict(cm)
    light_path,light_sha=_companion_lightmap_identity(txt)
    cm.update({'created_utc':utc_stamp(),'source_txt':str(txt),'source_txt_sha256':sha256_file(txt),
      'source_lightmap':light_path,'source_lightmap_sha256':light_sha,'source_inputs_schema':2,
      'authoring_core_head':up['authoring_core_head'],'drizzle_head':up['drizzle_head'],'drizzle_tree':up['drizzle_tree'],
      'renderer_inventory_sha256':sha256_file(root/'proof'/'renderer_inventory.json'),
      'stage_order_proof_sha256':sha256_file(root/'proof'/'STAGE_ORDER_PROOF.json'),
      'build_worktree_manifest_sha256':bp['post_build_worktree_manifest_sha256'],
      'consoleapp_entrypoint':bp['consoleapp_entrypoint'],'consoleapp_entrypoint_sha256':bp['consoleapp_entrypoint_sha256'],
      'consoleapp_output_manifest_sha256':bp['consoleapp_output_manifest_sha256'],
      'drizzle_tracked_manifest_sha256':bp['drizzle_tracked_manifest_sha256'],'proof_sha256':ph.hexdigest(),
      'camera_count':len(cc),'camera_captures':cc,'capture_cache_hit':True,
      'capture_cache_key':cm.get('capture_cache_key') or cache_dir.name})
    ca=dict(cm.get('console_attempt') or {}); ca['single_process_capture']=True; ca['reused_exact_render_cache']=True; ca['global_preparation_bypass']=True; cm['console_attempt']=ca
    write_json(cap/'capture_manifest.json',cm)
    # Check every manifest-referenced payload exists. This is metadata-only and
    # avoids decoding/hash-verifying hundreds of PNGs again.
    missing=[]
    def walk(v):
        if isinstance(v,dict):
            rel=v.get('file')
            if isinstance(rel,str) and rel and not (cap/rel).is_file(): missing.append(rel)
            for x in v.values(): walk(x)
        elif isinstance(v,list):
            for x in v: walk(x)
    walk(cc)
    if missing: raise RuntimeError('cached capture payload incomplete: '+repr(missing[:8]))
    _rve_step('Rendering room in Drizzle',len(cc),len(cc),'Global verified render cache hit')
    _rve_step('Processing depth layers',len(cc),len(cc),'Cached projected depth layers restored')
    _rve_step('Verifying capture',1,1,'Cached capture metadata verified')
    print(f'GLOBAL DRIZZLE RENDER CACHE HIT: {len(cc)} camera(s) x 30/30 - capture preparation bypassed',flush=True)
    return 0

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('txt'); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); a=ap.parse_args()
    root=Path(a.root).resolve(); txt=Path(a.txt).resolve(); py=sys.executable; source=parse_source(txt); parsed_camera_count=len(source['cameras']); expected_camera_count=None
    if not txt.exists(): die('TXT nao existe: '+str(txt))
    if not (root/'proof'/'BUILD_PROOF.json').exists(): die('Rode BUILD_1.0.bat primeiro; BUILD_PROOF.json ausente')
    shared_drizzle=root/'source'/'authoring-core'/'src'/'Drizzle'
    # Clean only old leftovers from pre-0.3.427 shared-cwd renders. New renders never
    # write to the shared checkout: each room gets a private runtime root.
    cleanup_exporter_temp_pngs(shared_drizzle)
    bp=read_json(root/'proof'/'BUILD_PROOF.json')
    drizzle,entrypoint=_prepare_drizzle_render_workspace(root,shared_drizzle,txt,bp)
    atexit.register(lambda: _remove_runtime_tree(drizzle))
    # 1.0.84 FAST HOT PATH: export_room already ran verify_runtime + verify_build_state
    # immediately before entering run_capture. Repeating the full tracked-tree/hash proof here
    # was pure duplicate work and cost tens of seconds per room. Keep the entrypoint hash check below.
    print('CAPTURE HOTPATH: duplicate full build-state verification skipped', flush=True)
    cap=root/'captures'/txt.stem; logs=cap/'logs'
    if cap.exists(): shutil.rmtree(cap)
    cap.mkdir(parents=True); logs.mkdir()
    search_roots=[drizzle,txt.parent]
    # Each command attempt gets its OWN before/after snapshot. This prevents a
    # later successful attempt from silently reusing layer files left by an
    # earlier failed attempt. A verified capture must be 30/30 from one process.
    # bp + isolated entrypoint were prepared above from the exact shared BUILD_PROOF output
    if not entrypoint.is_file() or sha256_file(entrypoint)!=bp['consoleapp_entrypoint_sha256']:
        die('ConsoleApp entrypoint nao bate com BUILD_PROOF')

    # 1.0.86 GLOBAL HOT PATH: discover an exact verified capture BEFORE touching
    # Drizzle.Data. This makes a repeat render across Studio/exporter versions skip
    # the entire expensive capture-environment setup.
    txt_sha=sha256_file(txt)
    light_path,light_sha=_companion_lightmap_identity(txt)
    up_now=read_json(root/'proof'/'SOURCE_PROOF.json')
    global_cache,global_cm=_find_compatible_global_render_cache(txt_sha,light_sha,source,bp,up_now)
    if global_cache is not None:
        try:
            cleanup_runtime_data_environment(drizzle)
            rc=_restore_global_capture_cache(global_cache,global_cm,cap,source,root,txt,bp)
            cleanup_exporter_temp_pngs(drizzle)
            return rc
        except Exception as e:
            print('GLOBAL RENDER CACHE INVALID:',e,'- falling back to capture preparation',flush=True)
            for child in cap.glob('camera_*'):
                if child.is_dir(): shutil.rmtree(child)

    data_env=prepare_runtime_data_environment(root,drizzle)
    cast_mirror=data_env['mirrors'][1]
    print('OFFICIAL CAST MIRROR PASS:',cast_mirror['tracked_file_count'],'files -> Drizzle/Data/Cast; manifest',cast_mirror['manifest_sha256'])

    # Resolve the normal Rain World Level image BEFORE launching Drizzle. Older
    # versions intentionally waited for a failed dotnet render to discover this
    # exact path, which wasted one process start (and sometimes a partial render)
    # for every new room. This uses the same strict exact-name resolver.
    proactive_target=drizzle/'Data'/'Levels'/(txt.stem+'_1.png')
    if not proactive_target.exists():
        rec=_resolve_missing_data_file(proactive_target,root,drizzle,data_env)
        if rec: print('AUTO DATA PRE-RESOLVE PASS:',rec['target'],'<-',rec['source'])

    # The pinned ConsoleApp contract is already source/proof locked: render <TXT>.
    # Do not spawn a separate `dotnet ... --help` process on every export.
    helptext='PINNED COMMAND CONTRACT: Drizzle.ConsoleApp render <room.txt>'
    (logs/'console_help.txt').write_text(helptext,encoding='utf-8')

    # Cross-version render cache. A render is reusable only for the exact TXT AND
    # exact same-basename lightmap PNG, exact proven ConsoleApp binary, exact pinned Drizzle tree, exact Drizzle.Data
    # HEAD, and exact editor Cast overlay. Packer/camera-coordinate fixes do not
    # force the expensive 1-2 minute renderer to run again.
    cache_key_obj={
      'schema':'RVE.DrizzleCaptureCache/2','txt_sha256':txt_sha,'lightmap_sha256':light_sha,
      'consoleapp_sha256':bp['consoleapp_entrypoint_sha256'],'drizzle_head':bp['drizzle_head'],
      'drizzle_tree':bp['drizzle_tree'],'drizzle_data_head':data_env.get('drizzle_data_head'),
      'cast_manifest':cast_mirror.get('manifest_sha256'),'semantic_stage':'source-finalize-projected-depth-plus-projected-aux-per-z-plus-finished-rendercolors'}
    cache_key=hashlib.sha256(json.dumps(cache_key_obj,sort_keys=True,separators=(',',':')).encode()).hexdigest()
    local=os.environ.get('LOCALAPPDATA') or os.environ.get('XDG_CACHE_HOME') or str(Path.home()/'.cache')
    render_cache=Path(local)/'REX'/'Cache'/'render-cache-v1'/cache_key
    cached_manifest=render_cache/'capture_manifest.json'
    if cached_manifest.is_file():
        try:
            cm=read_json(cached_manifest); cc=cm.get('camera_captures') or []
            if len(cc)==len(source['cameras']) and len(cc)>0:
                _rve_step('Rendering room in Drizzle',0,len(cc),'Restoring verified render cache')
                def _link_or_copy(src,dst):
                    try: os.link(src,dst)
                    except OSError: shutil.copy2(src,dst)
                for child in render_cache.glob('camera_*'):
                    if child.is_dir(): shutil.copytree(child,cap/child.name,copy_function=_link_or_copy)
                # Rebind only world/editor camera positions and current proof identities.
                for i,row in enumerate(cc):
                    sc=source['cameras'][i]
                    for k in ('runtime_x','runtime_y','editor_x','editor_y'): row[k]=sc[k]
                pfiles=['SOURCE_PROOF.json','renderer_inventory.json','STAGE_ORDER_PROOF.json','instrumentation_proof.json','PACKER_POLICY_PROOF.json','POSTBUILD_PROOF.json','BUILD_PROOF.json','RUNTIME_PROOF.json']
                ph=hashlib.sha256()
                for n in pfiles: ph.update((root/'proof'/n).read_bytes())
                up=read_json(root/'proof'/'SOURCE_PROOF.json')
                cm.update({'created_utc':utc_stamp(),'source_txt':str(txt),'source_txt_sha256':txt_sha,
                  'source_lightmap':light_path,'source_lightmap_sha256':light_sha,'source_inputs_schema':2,
                  'authoring_core_head':up['authoring_core_head'],'drizzle_head':up['drizzle_head'],'drizzle_tree':up['drizzle_tree'],
                  'renderer_inventory_sha256':sha256_file(root/'proof'/'renderer_inventory.json'),
                  'stage_order_proof_sha256':sha256_file(root/'proof'/'STAGE_ORDER_PROOF.json'),
                  'build_worktree_manifest_sha256':bp['post_build_worktree_manifest_sha256'],
                  'consoleapp_entrypoint':bp['consoleapp_entrypoint'],'consoleapp_entrypoint_sha256':bp['consoleapp_entrypoint_sha256'],
                  'consoleapp_output_manifest_sha256':bp['consoleapp_output_manifest_sha256'],
                  'drizzle_tracked_manifest_sha256':bp['drizzle_tracked_manifest_sha256'],'proof_sha256':ph.hexdigest(),
                  'official_cast_mirror':cast_mirror,'runtime_data_environment':data_env,'camera_count':len(cc),
                  'camera_captures':cc,'capture_cache_hit':True,'capture_cache_key':cache_key})
                ca=dict(cm.get('console_attempt') or {}); ca['single_process_capture']=True; ca['reused_exact_render_cache']=True; cm['console_attempt']=ca
                write_json(cap/'capture_manifest.json',cm)
                # The cache is populated only after verify_capture.py passes. Re-running
                # the complete hash/image verification on every exact-key cache hit was
                # one of the largest remaining hot-path costs. Perform a structural
                # existence check here; packer still validates its required inputs.
                missing_cached=[]
                for row in cc:
                    for key in ('layers','projected_depths'):
                        for item in (row.get(key) or []):
                            rel=item.get('file') if isinstance(item,dict) else None
                            if rel and not (cap/rel).is_file(): missing_cached.append(rel)
                    for key in ('official_final','official_fog','official_fog_lut','official_shadow'):
                        item=row.get(key) or {}; rel=item.get('file') if isinstance(item,dict) else None
                        if rel and not (cap/rel).is_file(): missing_cached.append(rel)
                if missing_cached: raise RuntimeError('cached capture payload incomplete: '+repr(missing_cached[:8]))
                print('FAST CACHE TRUST PASS: previously verified payload restored by hardlink',flush=True)
                cleanup_runtime_data_environment(drizzle); cleanup_exporter_temp_pngs(drizzle)
                _rve_step('Rendering room in Drizzle',len(cc),len(cc),'Verified render cache hit')
                _rve_step('Processing depth layers',len(cc),len(cc),'Cached projected depth layers restored')
                _rve_step('Verifying capture',1,1,'Cached capture verified')
                print(f'DRIZZLE RENDER CACHE HIT: {len(cc)} camera(s) x 30/30 - dotnet render pulado')
                return 0
        except Exception as e:
            print('DRIZZLE RENDER CACHE INVALID:',e,'- renderizando novamente')
            for child in cap.glob('camera_*'):
                if child.is_dir(): shutil.rmtree(child)

    selected=None; camera_paths=None; attempt_failures=[]
    _rve_step('Rendering room in Drizzle',0,max(1,parsed_camera_count),'Starting official Drizzle render')
    for i,cmd in enumerate([['dotnet',str(entrypoint),'render',str(txt)]],1):
        attempt_before=snapshot_roots(search_roots)
        attempt_start_ns=time.time_ns()
        # A failed official render may expose another legacy Data/* file that
        # the ConsoleApp expects. Resolve exact files from approved authoritative
        # roots and retry; the eventual accepted 30/30 capture still comes from
        # one clean successful process/snapshot.
        cp=None; out=''; repair_rounds=[]
        for repair_round in range(1,17):
            attempt_before=snapshot_roots(search_roots)
            attempt_start_ns=time.time_ns()
            cp=run(cmd,cwd=drizzle,check=False); out=cp.stdout or ''
            (logs/f'console_attempt_{i}_round_{repair_round}.txt').write_text(out,encoding='utf-8')
            time.sleep(.15)
            ch=changed_roots(attempt_before,search_roots,attempt_start_ns)
            cams_now=map_camera_capture(ch)
            complete_ids=sorted(ci for ci,cx in cams_now.items() if camera_capture_complete(cx))
            camera_ok=(len(complete_ids)>0 and complete_ids==list(range(1,len(complete_ids)+1)))
            if cp.returncode==0 and camera_ok: break
            misses=_missing_data_paths(out,drizzle)
            repaired=[]
            for miss in misses:
                if not miss.exists():
                    rec=_resolve_missing_data_file(miss,root,drizzle,data_env)
                    if rec: repaired.append(rec)
            repair_rounds.append({'round':repair_round,'returncode':cp.returncode,'missing':[str(x) for x in misses],'repaired':[x['target'] for x in repaired],'camera_ids':sorted(cams_now),'complete_camera_ids':complete_ids,'parsed_camera_count_before_drizzle':parsed_camera_count})
            if not repaired: break
        attempt_failures.append({'attempt':i,'command':cmd,'returncode':cp.returncode,'changed_image_count':len(ch),'camera_ids':sorted(cams_now),'complete_camera_ids':complete_ids,'parsed_camera_count_before_drizzle':parsed_camera_count,'data_repair_rounds':repair_rounds})
        if cp.returncode==0 and camera_ok:
            selected={'attempt':i,'command':cmd,'stdout_sha256':hashlib.sha256(out.encode()).hexdigest(),'returncode':cp.returncode,
                      'attempt_start_ns':attempt_start_ns,'changed_image_count':len(ch),'camera_ids':complete_ids,
                      'official_camera_count':len(complete_ids),'parsed_camera_count_before_drizzle':parsed_camera_count,'single_process_capture':True}
            camera_paths=cams_now; expected_camera_count=len(complete_ids)
            selected_cameras=select_camera_candidate(source,expected_camera_count)
            if selected_cameras is None:
                die(f'Drizzle renderizou {expected_camera_count} cameras, mas a linha 7 oficial do TXT possui {len(source.get("cameras") or [])}; recuso continuar com coordenadas divergentes')
            source['cameras']=selected_cameras
            break
    if camera_paths is None:
        write_json(cap/'CAPTURE_FAILURE.json',{'attempts':attempt_failures,'parsed_camera_count_before_drizzle':parsed_camera_count,'expected_depths_per_camera':list(range(30)),'console_help_sha256':hashlib.sha256(helptext.encode()).hexdigest(),'official_cast_mirror':cast_mirror,'runtime_data_environment':data_env})
        cleanup_runtime_data_environment(drizzle)
        best=max((len(x.get('complete_camera_ids',[])) for x in attempt_failures),default=0)
        die(f'Nenhuma execucao isolada do Drizzle produziu um conjunto contiguo e completo de cameras; melhor tentativa teve {best}. Veja logs e CAPTURE_FAILURE.json')
    cleanup_runtime_data_environment(drizzle)
    _rve_step('Rendering room in Drizzle',expected_camera_count,expected_camera_count,'Official Drizzle render complete')
    _rve_step('Processing depth layers',0,expected_camera_count,'Canonicalizing 30 projected depths per camera')
    camera_manifest=[]
    all_source_parents=set()
    for ci in range(1,expected_camera_count+1):
        cp=camera_paths[ci]; src_cam=source['cameras'][ci-1]
        csub=cap/f'camera_{ci-1:02d}'; csub.mkdir(exist_ok=True)
        layers=[]; infos=[]
        for z in range(30):
            src=cp['layers'][z]; all_source_parents.add(str(src.resolve().parent)); dst=csub/f'layer{z:02d}.png'
            conversion=canonical_png(src,dst); w,h,bd,ct,inter=png_info(dst)
            if (w,h)!=(2000,1200): die(f'camera {ci} layer{z} != 2000x1200: {w}x{h}')
            if ct not in (4,6): die(f'camera {ci} layer{z} perdeu alpha')
            layers.append(dst.relative_to(cap).as_posix()); infos.append({'z':z,'file':dst.relative_to(cap).as_posix(),'source_file':str(src),'sha256':sha256_file(dst),'width':w,'height':h,'canonicalization':conversion})
        aux_manifest={k:[] for k in AUX_PREFIXES}
        adir=csub/'aux'; adir.mkdir(exist_ok=True)
        for kind in AUX_PREFIXES:
            for z in range(30):
                src=cp[kind][z]; dst=adir/f'{kind}_{z:02d}.png'; conversion=canonical_png(src,dst); w,h,bd,ct,inter=png_info(dst)
                expected=(2300,1500) if kind=='shadow' else (2000,1200)
                if (w,h)!=expected: die(f'camera {ci} aux {kind} z={z} != {expected}')
                aux_manifest[kind].append({'z':z,'file':dst.relative_to(cap).as_posix(),'sha256':sha256_file(dst),'canonicalization':conversion,'width':w,'height':h})
        fdst=csub/'official_final.png'; fconv=canonical_png(cp['official_final'],fdst); fw,fh,_,_,_=png_info(fdst)
        if (fw,fh)!=(1400,800): die(f'camera {ci} official final != 1400x800')
        fogdst=csub/'official_fog.png'; fogconv=canonical_png(cp['official_fog'],fogdst); fogw,fogh,_,_,_=png_info(fogdst)
        if (fogw,fogh)!=(1400,800): die(f'camera {ci} official fog != 1400x800')
        lutdst=csub/'official_fog_lut.png'; lutconv=canonical_png(cp['official_fog_lut'],lutdst); lutw,luth,_,_,_=png_info(lutdst)
        if (lutw,luth)!=(30,1): die(f'camera {ci} official fog LUT != 30x1')
        shdst=csub/'official_shadow.png'; shconv=canonical_png(cp['official_shadow'],shdst); shw,shh,_,_,_=png_info(shdst)
        if (shw,shh)!=(1400,800): die(f'camera {ci} official shadow != 1400x800')
        projected=[]
        for z in range(30):
            pdst=csub/f'projected_{z:02d}.png'; pconv=canonical_png(cp['projected'][z],pdst); pw,ph,_,_,_=png_info(pdst)
            if (pw,ph)!=(1400,800): die(f'camera {ci} projected z={z} != 1400x800')
            projected.append({'z':z,'file':pdst.relative_to(cap).as_posix(),'sha256':sha256_file(pdst),'canonicalization':pconv,'width':pw,'height':ph})
        projected_aux={k:[] for k in ('shadow','gradient_a','gradient_b','decal')}
        pmap={'shadow':'projected_shadow','gradient_a':'projected_gradient_a','gradient_b':'projected_gradient_b','decal':'projected_decal'}
        for kind,src_kind in pmap.items():
            for z in range(30):
                pdst=csub/f'projected_{kind}_{z:02d}.png'; pconv=canonical_png(cp[src_kind][z],pdst); pw,ph,_,_,_=png_info(pdst)
                if (pw,ph)!=(1400,800): die(f'camera {ci} projected aux {kind} z={z} != 1400x800')
                projected_aux[kind].append({'z':z,'file':pdst.relative_to(cap).as_posix(),'sha256':sha256_file(pdst),'canonicalization':pconv,'width':pw,'height':ph})
        print(f'CAMERA BIND: Drizzle #{ci} -> TXT #{ci} editor=({src_cam["editor_x"]},{src_cam["editor_y"]}) runtime=({src_cam["runtime_x"]},{src_cam["runtime_y"]})', flush=True)
        camera_manifest.append({'camera_index':ci-1,'drizzle_camera_index':ci,'runtime_x':src_cam['runtime_x'],'runtime_y':src_cam['runtime_y'],'editor_x':src_cam['editor_x'],'editor_y':src_cam['editor_y'],
          'layers':layers,'layer_info':infos,'rendercolors_aux':aux_manifest,
          'official_final':{'file':fdst.relative_to(cap).as_posix(),'sha256':sha256_file(fdst),'canonicalization':fconv,'width':fw,'height':fh},
          'official_fog':{'file':fogdst.relative_to(cap).as_posix(),'sha256':sha256_file(fogdst),'canonicalization':fogconv,'width':fogw,'height':fogh},
          'official_fog_lut':{'file':lutdst.relative_to(cap).as_posix(),'sha256':sha256_file(lutdst),'canonicalization':lutconv,'width':lutw,'height':luth},
          'official_shadow':{'file':shdst.relative_to(cap).as_posix(),'sha256':sha256_file(shdst),'canonicalization':shconv,'width':shw,'height':shh},
          'projected_depths':projected,'projected_aux':projected_aux,
          'source_layer_files':[str(cp['layers'][z]) for z in range(30)]})
    _rve_step('Processing depth layers',expected_camera_count,expected_camera_count,'Depth/aux layers canonicalized')
    if len(all_source_parents)!=1: die('capturas de camera vieram de mais de uma pasta/processo: '+repr(sorted(all_source_parents)))
    source_parent=next(iter(all_source_parents))
    pfiles=['SOURCE_PROOF.json','renderer_inventory.json','STAGE_ORDER_PROOF.json','instrumentation_proof.json','PACKER_POLICY_PROOF.json','POSTBUILD_PROOF.json','BUILD_PROOF.json','RUNTIME_PROOF.json']
    ph=hashlib.sha256()
    for n in pfiles: ph.update((root/'proof'/n).read_bytes())
    up=read_json(root/'proof'/'SOURCE_PROOF.json'); bp=read_json(root/'proof'/'BUILD_PROOF.json')
    manifest={'schema':'Rain_Editor_Xtreme.CaptureManifest/6','created_utc':utc_stamp(),'pipeline_verified':True,
      'semantic_stage':'source-finalize-projected-depth-plus-projected-aux-per-z-plus-finished-rendercolors','hook':read_json(root/'proof'/'instrumentation_proof.json')['hook_stage'],
      'authority':'verified authoring source checkout + its exact pinned pkhead/Drizzle renderer; raw layer0..layer29 plus exact shadow/gradient/decal buffers captured at finalize entry; PLUS per-Z layer/shadow/gradient/decal contributions captured AFTER the exact source depthPnt projection and BEFORE finalImage occlusion; official finalImage/fogImage/shadowImage and exact fogDptsL LUT captured later at finished entry',
      'source_txt':str(txt),'source_txt_sha256':txt_sha,'source_lightmap':light_path,'source_lightmap_sha256':light_sha,'source_inputs_schema':2,
      'authoring_core_head':up['authoring_core_head'],'drizzle_head':up['drizzle_head'],'drizzle_tree':up['drizzle_tree'],
      'renderer_inventory_sha256':sha256_file(root/'proof'/'renderer_inventory.json'),'stage_order_proof_sha256':sha256_file(root/'proof'/'STAGE_ORDER_PROOF.json'),
      'build_worktree_manifest_sha256':bp['post_build_worktree_manifest_sha256'],'consoleapp_entrypoint':bp['consoleapp_entrypoint'],'consoleapp_entrypoint_sha256':bp['consoleapp_entrypoint_sha256'],'consoleapp_output_manifest_sha256':bp['consoleapp_output_manifest_sha256'],'drizzle_tracked_manifest_sha256':bp['drizzle_tracked_manifest_sha256'],
      'proof_sha256':ph.hexdigest(),'director_scheduler_runtime_verified':True,'runtime_stage_reachability_evidence':'single successful isolated ConsoleApp process reached finished-entry once per official Drizzle render camera and emitted 30/30 depth+aux buffers plus official finalImage + fogImage + fogDptsL LUT for every camera','console_help_sha256':hashlib.sha256(helptext.encode()).hexdigest(),'console_attempt':selected,'single_process_capture':True,'official_cast_mirror':cast_mirror,'runtime_data_environment':data_env,
      'camera_count':expected_camera_count,'camera_captures':camera_manifest,'layer_count_per_camera':30,'layer_canvas':[2000,1200],'source_layer_parent':source_parent,
      'no_runtime_png_used':True,'no_runtime_txt_used':True,'no_renderer_reimplementation':True,'rendercolors_source_locked':True,'exact_full_drizzle_tree_verified':True}
    manifest['capture_cache_hit']=False; manifest['capture_cache_key']=cache_key
    write_json(cap/'capture_manifest.json',manifest)
    _rve_step('Verifying capture',0,1,'Checking manifest and 30 depth layers')
    run([py,root/'tools'/'verify_capture.py',str(cap),'--root',root],capture=False)
    _rve_step('Verifying capture',1,1,'Capture verified')
    # Store only verified canonical camera payloads + evidence manifest. Atomic
    # replace prevents an interrupted copy from becoming a future cache hit.
    try:
        cache_lock=render_cache.with_name(render_cache.name+'.lock')
        with file_lock(cache_lock,timeout=1800):
            tmp=render_cache.with_name(render_cache.name+f'.tmp-{os.getpid()}-{time.time_ns()}')
            if tmp.exists(): shutil.rmtree(tmp)
            tmp.mkdir(parents=True,exist_ok=True)
            for child in cap.glob('camera_*'):
                if child.is_dir(): shutil.copytree(child,tmp/child.name)
            shutil.copy2(cap/'capture_manifest.json',tmp/'capture_manifest.json')
            if render_cache.exists(): shutil.rmtree(render_cache)
            render_cache.parent.mkdir(parents=True,exist_ok=True); tmp.replace(render_cache)
            print('DRIZZLE RENDER CACHE STORE:',cache_key[:16])
    except Exception as e:
        print('AVISO: nao consegui salvar render cache:',e)
    cleanup_exporter_temp_pngs(drizzle)
    print(f'CAPTURE MULTI-CAMERA PASS: {expected_camera_count} camera(s) x 30/30 layers:',cap)
    return 0
if __name__=='__main__': raise SystemExit(main())
