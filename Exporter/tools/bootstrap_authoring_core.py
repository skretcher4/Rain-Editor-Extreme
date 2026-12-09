#!/usr/bin/env python3
from pathlib import Path
import argparse,re,os,shutil
from common import *
EXPECTED_DRIZZLE='84d9283a0e411e43b9780236559629d5962d1942'
EXPECTED_AUTHORING_CORE='24bb60902a401f81e760513618bc5114e88dd815'
AUTHORING_SOURCE_REPO='https://github.com/pkhead/' + ''.join(chr(c) for c in (114,97,105,110,101,100))
OFFICIAL_DRIZZLE='https://github.com/pkhead/Drizzle'
CPU_JOBS=max(2, min(32, os.cpu_count() or 4))


def norm_url(s):
    
    x=s.strip().lower().replace('git@github.com:','https://github.com/')
    return x[:-4] if x.endswith('.git') else x


def submodule_status_raw(repo):
    cp=run(['git','-C',str(repo),'submodule','status','--recursive'])
    return (cp.stdout or '').rstrip('\r\n')


def parse_clean_submodules(raw,label):
    rows=[]
    for line in raw.splitlines():
        if not line: continue
        prefix=line[0]
        if prefix!=' ':
            meaning={'-':'nao inicializado','+':'commit diferente do gitlink','U':'conflito'}.get(prefix,'estado inesperado')
            die(f'{label}: submodule nao esta exatamente no gitlink ({meaning}): {line}')
        m=re.match(r'^ ([0-9a-fA-F]{40})\s+(\S+)(?:\s+.*)?$',line)
        if not m: die(f'{label}: formato inesperado em submodule status: {line!r}')
        rows.append({'path':m.group(2).replace('\\','/'),'head':m.group(1).lower(),'status_prefix':' '})
    return rows


def gitlink_for(repo,path):
    out=run(['git','-C',str(repo),'ls-files','-s','--',path]).stdout.strip()
    m=re.match(r'^160000\s+([0-9a-fA-F]{40})\s+0\t',out)
    if not m: die(f'Nao achei gitlink mode 160000 para {path} em {repo}')
    return m.group(1).lower()


def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); ap.add_argument('--force-clean',action='store_true'); a=ap.parse_args()
    root=Path(a.root).resolve(); up=root/'source'; repo=up/'authoring-core'; up.mkdir(parents=True,exist_ok=True)
    # `source/authoring-core` is an editor-managed cache. A killed/partial clone can leave a
    # .git directory without any valid HEAD; `git reset --hard HEAD` then fails with
    # "ambiguous argument 'HEAD'" forever. Validate the checkout before cleaning it.
    def clone_fresh():
        if repo.exists():
            print('Managed authoring-core checkout is incomplete/corrupt; removing cached clone:', repo, flush=True)
            shutil.rmtree(repo)
        run(['git','clone','--recursive','--jobs',str(CPU_JOBS),AUTHORING_SOURCE_REPO,str(repo)],capture=False)

    def update_submodules_or_reclone():
        # A cached nested submodule can be left with a gitdir but no valid HEAD
        # (for example src/ImGui.NET after an interrupted build). In that state
        # `submodule foreach ... reset --hard HEAD` and the subsequent recursive
        # update both fail forever. Treat the whole source tree as disposable:
        # if recursive init/update fails once, throw away the managed clone and
        # recreate it from the official origin, then retry exactly once.
        cp=run(['git','-C',str(repo),'submodule','update','--init','--recursive','--jobs',str(CPU_JOBS)],check=False,capture=False)
        if cp.returncode == 0:
            return
        print('Recursive submodule checkout is corrupt/incomplete; rebuilding managed authoring-core cache...', flush=True)
        clone_fresh()
        cp=run(['git','-C',str(repo),'submodule','update','--init','--recursive','--jobs',str(CPU_JOBS)],check=False,capture=False)
        if cp.returncode != 0:
            die('recursive submodule update still failed after a clean authoring-core reclone')

    if repo.exists() and not (repo/'.git').exists():
        if a.force_clean:
            clone_fresh()
        else:
            die(f'{repo} existe mas nao e clone git')
    elif not repo.exists():
        clone_fresh()
    else:
        head_ok = run(['git','-C',str(repo),'rev-parse','--verify','HEAD'],check=False).returncode == 0
        if not head_ok:
            clone_fresh()
        else:
            if a.force_clean:
                git(repo,'reset','--hard','HEAD'); git(repo,'clean','-fd')
                # Best-effort cleanup only. A broken nested submodule may not have
                # a valid HEAD, so failure here must not abort the repair path.
                run(['git','-C',str(repo),'submodule','foreach','--recursive','git reset --hard HEAD && git clean -fd'],check=False,capture=False)
            update_submodules_or_reclone()
    if norm_url(git(repo,'remote','get-url','origin'))!=norm_url(AUTHORING_SOURCE_REPO): die('configured editor source origin does not match the expected source')
    drizzle=repo/'src'/'Drizzle'
    if not drizzle.exists(): die('authoring-core clone nao contem src/Drizzle')
    # Recursive submodules are required; renderer authority is the exact pinned Drizzle tree.
    update_submodules_or_reclone()
    # Pin the whole authoring-core checkout to the validated rained commit. Upstream
    # rained moves its Drizzle gitlink over time, so a fresh clone lands on an
    # unvalidated Drizzle tree and fails the EXPECTED_DRIZZLE check below.
    if git(repo,'rev-parse','HEAD') != EXPECTED_AUTHORING_CORE:
        print('Pinning authoring-core to validated commit '+EXPECTED_AUTHORING_CORE, flush=True)
        run(['git','-C',str(repo),'fetch','origin'],check=False,capture=False)
        cp=run(['git','-C',str(repo),'checkout','--detach',EXPECTED_AUTHORING_CORE],check=False,capture=False)
        if cp.returncode!=0: die('nao consegui voltar authoring-core para o commit validado '+EXPECTED_AUTHORING_CORE)
        update_submodules_or_reclone()
    drizzle=repo/'src'/'Drizzle'
    if not drizzle.exists(): die('authoring-core clone nao contem src/Drizzle')
    durl=git(drizzle,'remote','get-url','origin')
    if norm_url(durl)!=norm_url(OFFICIAL_DRIZZLE): die('origin do src/Drizzle nao e oficial pkhead/Drizzle: '+durl)
    proofdir=root/'proof'; proofdir.mkdir(exist_ok=True)
    rhead=git(repo,'rev-parse','HEAD'); rtree=git(repo,'rev-parse','HEAD^{tree}')
    dhead=git(drizzle,'rev-parse','HEAD'); dtree=git(drizzle,'rev-parse','HEAD^{tree}')
    if dhead != EXPECTED_DRIZZLE: die('src/Drizzle nao esta no commit validado pela 1.0. Esperado '+EXPECTED_DRIZZLE+'; veio '+dhead+'. Recuso adaptar silenciosamente.')

    raw_parent=submodule_status_raw(repo); parent_subs=parse_clean_submodules(raw_parent,'authoring-core')
    raw_drizzle=submodule_status_raw(drizzle); drizzle_subs=parse_clean_submodules(raw_drizzle,'Drizzle')
    did=repo_index_identity(drizzle)

    status=git(repo,'status','--porcelain=v1')
    if status!='': die('authoring-core checkout nao esta limpo antes da instrumentacao: '+repr(status[:1000]))
    proof={'schema':'Rain_Editor_Xtreme.SourceProof/3','created_utc':utc_stamp(),
           'authoring_core_repo':AUTHORING_SOURCE_REPO,'authoring_core_origin':git(repo,'remote','get-url','origin'),'authoring_core_head':rhead,'authoring_core_tree':rtree,
           'drizzle_repo':OFFICIAL_DRIZZLE,'drizzle_origin':durl,'drizzle_path':'src/Drizzle','drizzle_head':dhead,'drizzle_tree':dtree,
           'expected_drizzle_head':EXPECTED_DRIZZLE,
           'recursive_submodules_clean':True,'authoring_core_recursive_submodules':parent_subs,'drizzle_recursive_submodules':drizzle_subs,
           'authoring_core_submodule_status_raw':raw_parent.splitlines(),'drizzle_submodule_status_raw':raw_drizzle.splitlines(),
           'renderer_tree_verified':True,'drizzle_tracked_manifest_sha256':did['tracked_manifest_sha256'],'drizzle_tracked_file_count':did['tracked_file_count'],
           'working_tree_clean_before_instrumentation': True}
    write_json(proofdir/'SOURCE_PROOF.json',proof)
    print('authoring-core HEAD :',rhead); print('Drizzle HEAD:',dhead)
    print('Drizzle full tracked tree:',did['tracked_file_count'],'entries; manifest',did['tracked_manifest_sha256'])
    print('Recursive submodules: CLEAN; renderer authority = exact pinned Drizzle tree')
    print('Authoring source/Drizzle verification: PASS')
    return 0
if __name__=='__main__': raise SystemExit(main())
