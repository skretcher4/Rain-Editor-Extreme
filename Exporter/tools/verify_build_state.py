#!/usr/bin/env python3
from pathlib import Path
import argparse,hashlib,json,re,os,shutil,subprocess
from common import *

def git_index_manifest_hash(repo):
    # This manifest can be hundreds of KB. Capture it silently instead of routing it
    # through common.run(), otherwise every simultaneous room worker floods its log
    # with the complete git index just to compute a hash.
    cp=subprocess.run(['git','-C',str(repo),'ls-files','-s','-z'],
        text=True,stdout=subprocess.PIPE,stderr=subprocess.STDOUT)
    if cp.returncode!=0:
        die('git ls-files falhou em '+str(repo))
    raw=cp.stdout or ''
    rows=[]
    for rec in raw.split('\0'):
        if not rec: continue
        parts=rec.split('\t',1)
        if len(parts)!=2: die('git index manifest invalido em '+str(repo))
        meta,path=parts; mp=meta.split()
        if len(mp)!=3: die('git index meta invalido em '+str(repo)+': '+meta)
        rows.append({'path':path,'mode':mp[0],'git_object':mp[1],'stage':int(mp[2])})
    return hashlib.sha256(json.dumps(rows,sort_keys=True,separators=(',',':')).encode()).hexdigest()

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); a=ap.parse_args()
    root=Path(a.root).resolve(); bp=read_json(root/'proof'/'BUILD_PROOF.json'); drizzle=root/'source'/'authoring-core'/'src'/'Drizzle'; repo=root/'source'/'authoring-core'
    if git(repo,'rev-parse','HEAD')!=bp['authoring_core_head'] or git(repo,'rev-parse','HEAD^{tree}')!=bp.get('authoring_core_tree'): die('authoring-core HEAD/tree mudou depois da BUILD_PROOF')
    if git(drizzle,'rev-parse','HEAD')!=bp['drizzle_head'] or git(drizzle,'rev-parse','HEAD^{tree}')!=bp.get('drizzle_tree'): die('Drizzle HEAD/tree mudou depois da BUILD_PROOF')
    if git_index_manifest_hash(repo)!=bp.get('authoring_core_tracked_manifest_sha256'): die('editor index manifest mudou depois da BUILD_PROOF')
    if git_index_manifest_hash(drizzle)!=bp.get('source_tracked_manifest_sha256'): die('Drizzle index manifest mudou depois da BUILD_PROOF')
    for fname,key in [('renderer_inventory.json','renderer_inventory_sha256'),('STAGE_ORDER_PROOF.json','stage_order_proof_sha256'),('instrumentation_proof.json','instrumentation_proof_sha256'),('PACKER_POLICY_PROOF.json','packer_policy_proof_sha256'),('POSTBUILD_PROOF.json','postbuild_proof_sha256')]:
        fp=root/'proof'/fname
        if not fp.exists() or sha256_file(fp)!=bp.get(key):
            die(fname+' mudou depois da BUILD_PROOF')
    sp=read_json(root/'proof'/'STAGE_ORDER_PROOF.json')
    if sp.get('build_verified') is not True or bp.get('stage_order_verified') is not True: die('stage safety proof de BUILD nao esta verificado')
    pp=read_json(root/'proof'/'PACKER_POLICY_PROOF.json')
    if sha256_file(root/'tools'/'vwroom4_pack.py')!=pp.get('packer_sha256'):
        die('vwroom4_pack.py mudou depois da PACKER_POLICY_PROOF')
    if sha256_file(root/'tools'/'source_geometry.py')!=pp.get('geometry_sha256'):
        die('source_geometry.py mudou depois da PACKER_POLICY_PROOF')
    # 0.2.68 compatibility cleanup: Preview 0.2.66/0.2.67 kept a persistent
    # Drizzle/Data tree inside the proof-protected checkout.  Remove ONLY a tree carrying
    # our explicit preview ownership marker.  New Preview versions use LOCALAPPDATA instead.
    legacy_preview_marker=drizzle/'.rve_preview_server_data'
    legacy_preview_data=drizzle/'Data'
    if legacy_preview_marker.exists():
        try:
            if legacy_preview_data.exists() or legacy_preview_data.is_symlink():
                if legacy_preview_data.is_symlink(): legacy_preview_data.unlink()
                else: shutil.rmtree(legacy_preview_data)
            legacy_preview_marker.unlink()
            print('LEGACY PREVIEW DATA CLEAN PASS: proof-protected Drizzle checkout restored')
        except OSError as e:
            die('nao consegui remover Data legado pertencente ao Preview: '+str(e))
    status_now=git(drizzle,'status','--porcelain=v1').splitlines()
    # Instrumentation exports temporary capture PNGs into the Drizzle worktree.
    # They are untracked generated artifacts, not source/build-state changes.
    # Ignore only those exact exporter-owned names; all tracked changes and any
    # other untracked files still invalidate the build proof.
    def _is_exporter_temp_status(line):
        if not line.startswith('?? '):
            return False
        rel=line[3:].replace('\\','/')
        # Only root-level exporter-owned names are exempt. Legacy 1.0.19 used
        # layer0.png..layer29.png; current multi-camera uses vw_cam*_*.png.
        if '/' in rel:
            return False
        name=rel
        if re.fullmatch(r'layer(?:[0-9]|1[0-9]|2[0-9])\.png',name,re.I):
            return True
        return bool(re.fullmatch(r'vw_(?:cam\d+_.*|.*)\.png',name,re.I))
    status_now=[line for line in status_now if not _is_exporter_temp_status(line)]
    status_proof=[line for line in bp.get('post_build_git_status',[]) if not _is_exporter_temp_status(line)]
    if status_now!=status_proof:
        die('git status do Drizzle mudou depois da BUILD_PROOF')
    postp=read_json(root/'proof'/'POSTBUILD_PROOF.json')
    entry=drizzle/postp.get('consoleapp_entrypoint','')
    if not entry.is_file() or sha256_file(entry)!=postp.get('consoleapp_entrypoint_sha256') or sha256_file(entry)!=bp.get('consoleapp_entrypoint_sha256'):
        die('Drizzle.ConsoleApp entrypoint mudou depois da prova')
    outcur=[]
    for item in postp.get('consoleapp_output_manifest',[]):
        p=drizzle/item['path']
        if not p.is_file() or p.stat().st_size!=item['bytes'] or sha256_file(p)!=item['sha256']:
            die('ConsoleApp output mudou depois da prova: '+item['path'])
        outcur.append({'path':item['path'],'bytes':p.stat().st_size,'sha256':item['sha256']})
    outmh=hashlib.sha256(json.dumps(outcur,sort_keys=True,separators=(',',':')).encode()).hexdigest()
    if outmh!=postp.get('consoleapp_output_manifest_sha256') or outmh!=bp.get('consoleapp_output_manifest_sha256'):
        die('ConsoleApp output manifest mudou depois da prova')
    for item in postp.get('generated_ported_files',[]):
        p=drizzle/item['path']
        if not p.exists() or not p.is_file(): die('Drizzle.Ported gerado ausente: '+item['path'])
        if p.stat().st_size!=item['bytes'] or sha256_file(p)!=item['sha256']:
            die('Drizzle.Ported gerado mudou depois da prova: '+item['path'])
    cur=[]
    for item in bp['post_build_tracked_files']:
        p=drizzle/item['path']
        if not p.exists() or not p.is_file(): die('tracked build file ausente: '+item['path'])
        h=sha256_file(p)
        if h!=item['sha256']: die('Drizzle build state alterado depois da prova: '+item['path'])
        cur.append({'path':item['path'],'bytes':p.stat().st_size,'sha256':h})
    mh=hashlib.sha256(json.dumps(cur,sort_keys=True,separators=(',',':')).encode()).hexdigest()
    if mh!=bp['post_build_worktree_manifest_sha256']: die('post-build manifest hash mudou')
    print('BUILD STATE PASS:',len(cur),'tracked files + exact full Drizzle tree + exact ConsoleApp binary/output + git status + generated Drizzle.Ported byte-identical to BUILD_PROOF')
    return 0
if __name__=='__main__': raise SystemExit(main())
