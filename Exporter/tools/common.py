#!/usr/bin/env python3
from pathlib import Path
import hashlib, json, os, subprocess, sys, time
from contextlib import contextmanager


@contextmanager
def file_lock(path, poll=0.10, timeout=1800.0):
    """Cross-process 1-byte lock used by the shared exporter bootstrap/cache paths.

    On Windows this uses msvcrt.locking, so independent Studio render workers wait
    instead of racing the same git checkout/build directory.  Unix fallback exists
    only so the tools remain testable outside Windows.
    """
    p=Path(path); p.parent.mkdir(parents=True,exist_ok=True)
    f=open(p,'a+b')
    try:
        f.seek(0,os.SEEK_END)
        if f.tell()<1:
            f.write(b'0'); f.flush(); os.fsync(f.fileno())
        f.seek(0)
        start=time.time()
        if os.name=='nt':
            import msvcrt
            while True:
                try:
                    f.seek(0); msvcrt.locking(f.fileno(),msvcrt.LK_NBLCK,1); break
                except OSError:
                    if time.time()-start>timeout: raise TimeoutError('timeout waiting for lock '+str(p))
                    time.sleep(poll)
            try: yield f
            finally:
                f.seek(0)
                try: msvcrt.locking(f.fileno(),msvcrt.LK_UNLCK,1)
                except OSError: pass
        else:
            import fcntl
            while True:
                try:
                    fcntl.flock(f.fileno(),fcntl.LOCK_EX|fcntl.LOCK_NB); break
                except BlockingIOError:
                    if time.time()-start>timeout: raise TimeoutError('timeout waiting for lock '+str(p))
                    time.sleep(poll)
            try: yield f
            finally: fcntl.flock(f.fileno(),fcntl.LOCK_UN)
    finally:
        f.close()

def die(msg, code=2):
    print('ERRO:', msg, file=sys.stderr); raise SystemExit(code)

def sha256_file(path):
    h=hashlib.sha256()
    with open(path,'rb') as f:
        for b in iter(lambda:f.read(1024*1024), b''): h.update(b)
    return h.hexdigest()

def sha256_text(s): return hashlib.sha256(s.encode('utf-8')).hexdigest()
def write_json(path,obj):
    # Atomic same-directory replace keeps simultaneous render workers from ever
    # observing a half-written shared proof/cache JSON.
    p=Path(path); p.parent.mkdir(parents=True,exist_ok=True)
    tmp=p.with_name(p.name+f'.tmp-{os.getpid()}-{time.time_ns()}')
    tmp.write_text(json.dumps(obj,indent=2,ensure_ascii=False),encoding='utf-8')
    os.replace(tmp,p)

def read_json(path): return json.loads(Path(path).read_text(encoding='utf-8'))

def run(cmd,cwd=None,env=None,check=True,capture=True):
    print('>', ' '.join(map(str,cmd)))
    cp=subprocess.run(list(map(str,cmd)),cwd=str(cwd) if cwd else None,env=env,text=True,
        stdout=subprocess.PIPE if capture else None,stderr=subprocess.STDOUT if capture else None)
    if capture and cp.stdout: print(cp.stdout,end='' if cp.stdout.endswith('\n') else '\n')
    if check and cp.returncode!=0: die('comando falhou (%d): %s'%(cp.returncode,' '.join(map(str,cmd))))
    return cp

def git(root,*args,check=True): return run(['git','-C',str(root),*args],check=check).stdout.strip()

def lingo_files(lingo):
    out=[]
    for ext in ('*.lingo','*.ls'):
        out.extend(lingo.rglob(ext))
    return sorted(set(out),key=lambda p:p.as_posix().lower())

def find_lingo_file(lingo,stem,required=True):
    direct=[]
    for ext in ('.lingo','.ls'):
        q=Path(lingo)/(stem+ext)
        if q.exists(): direct.append(q)
    if not direct:
        direct=[p for p in lingo_files(Path(lingo)) if p.stem.lower()==stem.lower()]
    if len(direct)==1: return direct[0]
    if len(direct)>1: die('Lingo ambiguo para %s: %s'%(stem,', '.join(str(x) for x in direct)))
    if required: die('Nao achei script Lingo source: '+stem+' (.lingo/.ls)')
    return None

def find_lingo(drizzle):
    candidates=[Path(drizzle)/'LingoSource',Path(drizzle)/'Drizzle.Lingo.Runtime'/'LingoSource']
    for p in candidates:
        if p.exists() and (find_lingo_file(p,'levelRendering',False) or find_lingo_file(p,'renderStart',False)):
            return p
    die('Nao achei LingoSource real do Drizzle')

def utc_stamp(): return time.strftime('%Y-%m-%dT%H:%M:%SZ',time.gmtime())


def tracked_path_manifest(repo, rel):
    repo=Path(repo); rel=str(rel).replace('\\','/').strip('/')
    raw=run(['git','-C',str(repo),'ls-files','-s','-z','--',rel]).stdout
    rows=[]
    prefix=rel+'/'
    for rec in raw.split('\0'):
        if not rec: continue
        parts=rec.split('\t',1)
        if len(parts)!=2: die('git index manifest invalido em '+str(repo)+' para '+rel)
        meta,path=parts; mp=meta.split()
        if len(mp)!=3: die('git index meta invalido em '+str(repo)+': '+meta)
        pnorm=path.replace('\\','/')
        if pnorm==rel:
            sub='.'
        elif pnorm.startswith(prefix):
            sub=pnorm[len(prefix):]
        else:
            continue
        rows.append({'path':sub,'repo_path':pnorm,'mode':mp[0],'git_object':mp[1],'stage':int(mp[2])})
    return rows

def repo_index_identity(repo):
    repo=Path(repo)
    raw=run(['git','-C',str(repo),'ls-files','-s','-z']).stdout
    rows=[]
    for rec in raw.split('\0'):
        if not rec: continue
        parts=rec.split('\t',1)
        if len(parts)!=2: die('git index manifest invalido em '+str(repo))
        meta,path=parts; mp=meta.split()
        if len(mp)!=3: die('git index meta invalido em '+str(repo)+': '+meta)
        rows.append({'path':path.replace('\\','/'),'mode':mp[0],'git_object':mp[1],'stage':int(mp[2])})
    mh=hashlib.sha256(json.dumps(rows,sort_keys=True,separators=(',',':')).encode()).hexdigest()
    return {'head':git(repo,'rev-parse','HEAD').lower(),'tree':git(repo,'rev-parse','HEAD^{tree}').lower(),
            'tracked_manifest':rows,'tracked_manifest_sha256':mh,'tracked_file_count':len(rows)}
