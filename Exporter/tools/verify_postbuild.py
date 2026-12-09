#!/usr/bin/env python3
from pathlib import Path
import argparse,hashlib,json
from common import *


def status_path(line):
    s=line.replace('\\','/').strip(); parts=s.split(maxsplit=1); return parts[1] if len(parts)>1 else parts[0]


def console_output_proof(drizzle):
    base=drizzle/'Drizzle.ConsoleApp'/'bin'
    dlls=[]
    if base.exists():
        for p in base.rglob('Drizzle.ConsoleApp.dll'):
            rel=p.relative_to(base)
            if p.is_file() and 'ref' not in [x.lower() for x in rel.parts]:
                dlls.append(p)
    dlls=sorted(set(dlls),key=lambda p:p.as_posix().lower())
    if len(dlls)!=1:
        die('Esperava exatamente 1 Drizzle.ConsoleApp.dll apos build limpo; achei '+str(len(dlls))+': '+repr([str(x) for x in dlls]))
    entry=dlls[0]; outdir=entry.parent; files=[]
    for p in sorted(outdir.rglob('*'),key=lambda x:x.as_posix().lower()):
        if not p.is_file(): continue
        files.append({'path':p.relative_to(drizzle).as_posix(),'bytes':p.stat().st_size,'sha256':sha256_file(p)})
    if not files: die('ConsoleApp output dir vazio')
    mh=hashlib.sha256(json.dumps(files,sort_keys=True,separators=(',',':')).encode()).hexdigest()
    return entry.relative_to(drizzle).as_posix(),sha256_file(entry),files,mh


def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); a=ap.parse_args()
    root=Path(a.root).resolve(); drizzle=root/'source'/'authoring-core'/'src'/'Drizzle'
    inv=read_json(root/'proof'/'renderer_inventory.json'); ins=read_json(root/'proof'/'instrumentation_proof.json')
    if git(drizzle,'rev-parse','HEAD')!=inv['drizzle_head'] or git(drizzle,'rev-parse','HEAD^{tree}')!=inv['drizzle_tree']:
        die('Drizzle HEAD/tree mudou durante build')
    targets=set(ins.get('target_files') or [ins['target_file']]); allowed=[]; bad=[]
    for line in git(drizzle,'status','--porcelain=v1').splitlines():
        if not line.strip(): continue
        path=status_path(line)
        if path in targets or path.startswith('Drizzle.Ported/'): allowed.append({'status':line[:2],'path':path})
        else: bad.append(line)
    if bad: die('Transpiler/build alterou source fora do hook + Drizzle.Ported: '+repr(bad[:30]))
    if not targets.issubset({x['path'] for x in allowed}): die('um dos capture-I/O targets sumiu post-build: '+repr(sorted(targets-{x['path'] for x in allowed})))
    generated=[]
    for x in allowed:
        p=drizzle/x['path']
        if x['path'].startswith('Drizzle.Ported/') and p.is_file(): generated.append({'path':x['path'],'sha256':sha256_file(p),'bytes':p.stat().st_size,'status':x['status']})
    entry,entry_sha,outfiles,outsha=console_output_proof(drizzle)
    proof={'schema':'Rain_Editor_Xtreme.PostBuildProof/5','created_utc':utc_stamp(),'verified':True,
      'drizzle_head':inv['drizzle_head'],'drizzle_tree':inv['drizzle_tree'],'tracked_manifest_sha256':inv['tracked_manifest_sha256'],'semantic_stage':ins['semantic_stage'],'hook_stage':ins['hook_stage'],
      'hook_target_file':ins['target_file'],'capture_io_target_files':sorted(targets),'allowed_worktree_changes':allowed,'generated_ported_files':generated,'other_renderer_changes':[],
      'consoleapp_entrypoint':entry,'consoleapp_entrypoint_sha256':entry_sha,
      'consoleapp_output_file_count':len(outfiles),'consoleapp_output_manifest':outfiles,'consoleapp_output_manifest_sha256':outsha}
    write_json(root/'proof'/'POSTBUILD_PROOF.json',proof)
    print('POSTBUILD PASS:',len(generated),'Drizzle.Ported files; ConsoleApp output',len(outfiles),'files hash-frozen; full Drizzle tree authority preserved; no other renderer-source change')
    return 0
if __name__=='__main__': raise SystemExit(main())
