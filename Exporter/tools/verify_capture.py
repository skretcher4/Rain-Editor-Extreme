#!/usr/bin/env python3
from pathlib import Path
import argparse,hashlib
from common import *
from png_info import png_info
SEM='source-finalize-projected-depth-plus-projected-aux-per-z-plus-finished-rendercolors'

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('capture'); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); a=ap.parse_args()
    root=Path(a.root).resolve(); c=Path(a.capture).resolve(); m=read_json(c/'capture_manifest.json'); ins=read_json(root/'proof'/'instrumentation_proof.json')
    if not m.get('pipeline_verified') or m.get('semantic_stage')!=SEM or m.get('hook')!=ins.get('hook_stage'): die('capture manifest stage/hook invalido')
    if m.get('single_process_capture') is not True or not isinstance(m.get('console_attempt'),dict) or m['console_attempt'].get('single_process_capture') is not True:
        die('capture nao prova 30/30 layers da mesma execucao isolada')
    if m.get('director_scheduler_runtime_verified') is not True or m.get('layer_count_per_camera')!=30 or not isinstance(m.get('camera_count'),int) or m.get('camera_count')<1:
        die('capture nao prova alcance runtime do scheduler ate finished-entry para todas cameras x 30/30')
    if not m.get('no_runtime_png_used') or not m.get('no_runtime_txt_used') or not m.get('no_renderer_reimplementation') or not m.get('exact_full_drizzle_tree_verified'): die('fallback proibido habilitado ou full Drizzle tree nao provado')
    up=read_json(root/'proof'/'SOURCE_PROOF.json'); bp=read_json(root/'proof'/'BUILD_PROOF.json')
    if m['authoring_core_head']!=up['authoring_core_head'] or m['drizzle_head']!=up['drizzle_head']: die('manifest HEAD != proof HEAD')
    if m.get('drizzle_tree')!=up.get('drizzle_tree'): die('manifest Drizzle tree != source proof')
    if m.get('renderer_inventory_sha256')!=sha256_file(root/'proof'/'renderer_inventory.json'): die('renderer inventory hash mismatch')
    if m.get('stage_order_proof_sha256')!=sha256_file(root/'proof'/'STAGE_ORDER_PROOF.json'): die('stage order proof hash mismatch')
    sp=read_json(root/'proof'/'STAGE_ORDER_PROOF.json')
    if sp.get('build_verified') is not True or sp.get('director_scheduler_runtime_proof_required') is not True: die('stage safety proof de BUILD invalida')
    if m.get('build_worktree_manifest_sha256')!=bp['post_build_worktree_manifest_sha256']: die('build worktree hash mismatch')
    if m.get('drizzle_tracked_manifest_sha256')!=bp.get('drizzle_tracked_manifest_sha256'): die('capture Drizzle full-tree manifest != BUILD_PROOF')
    if m.get('consoleapp_entrypoint')!=bp.get('consoleapp_entrypoint') or m.get('consoleapp_entrypoint_sha256')!=bp.get('consoleapp_entrypoint_sha256') or m.get('consoleapp_output_manifest_sha256')!=bp.get('consoleapp_output_manifest_sha256'):
        die('capture nao esta ligada ao ConsoleApp binario exato da BUILD_PROOF')
    pfiles=['SOURCE_PROOF.json','renderer_inventory.json','STAGE_ORDER_PROOF.json','instrumentation_proof.json','PACKER_POLICY_PROOF.json','POSTBUILD_PROOF.json','BUILD_PROOF.json','RUNTIME_PROOF.json']
    ph=hashlib.sha256()
    for n in pfiles: ph.update((root/'proof'/n).read_bytes())
    if m.get('proof_sha256')!=ph.hexdigest(): die('proof_sha256 mismatch')
    cams=m.get('camera_captures') or []
    if m.get('schema')!='Rain_Editor_Xtreme.CaptureManifest/6' or m.get('camera_count')!=len(cams) or not cams:
        die('capture multi-camera schema/count invalido')
    seen=[]
    for ci,cam in enumerate(cams):
        if cam.get('camera_index')!=ci or cam.get('drizzle_camera_index')!=ci+1: die('camera index/order invalido')
        files=cam.get('layers') or []; infos=cam.get('layer_info') or []; srcs=cam.get('source_layer_files') or []
        if len(files)!=30 or len(infos)!=30 or len(srcs)!=30: die(f'camera {ci} nao tem 30/30 layers')
        hashes=[]
        for z,f in enumerate(files):
            pth=c/f
            if not pth.exists(): die('layer ausente '+str(pth))
            w,h,bd,ct,inter=png_info(pth)
            if (w,h)!=(2000,1200) or bd!=8 or inter!=0 or ct not in (4,6): die(f'camera {ci} layer{z} nao preserva RGBA')
            hsh=sha256_file(pth); hashes.append(hsh)
            if infos[z].get('z')!=z or infos[z].get('sha256')!=hsh: die(f'camera {ci} layer_info mismatch z={z}')
        if len(set(hashes))==1: die(f'camera {ci}: 30 layers byte-identical')
        aux=cam.get('rendercolors_aux') or {}
        for kind in ('shadow','gradient_a','gradient_b','decal'):
            arr=aux.get(kind) or []
            if len(arr)!=30: die(f'camera {ci} aux {kind} !=30')
            for z,row in enumerate(arr):
                pth=c/row['file']; expected=(2300,1500) if kind=='shadow' else (2000,1200)
                if not pth.exists() or sha256_file(pth)!=row.get('sha256'): die(f'camera {ci} aux {kind} hash z={z}')
                w,h,_,_,_=png_info(pth)
                if (w,h)!=expected: die(f'camera {ci} aux {kind} size z={z}')
        of=cam.get('official_final') or {}; fp=c/of.get('file','')
        if not fp.exists() or sha256_file(fp)!=of.get('sha256'): die(f'camera {ci} official_final ausente/hash')
        fw,fh,_,_,_=png_info(fp)
        if (fw,fh)!=(1400,800): die(f'camera {ci} official_final !=1400x800')
        fog=cam.get('official_fog') or {}; fogp=c/fog.get('file','')
        if not fogp.exists() or sha256_file(fogp)!=fog.get('sha256'): die(f'camera {ci} official_fog ausente/hash')
        fogw,fogh,_,_,_=png_info(fogp)
        if (fogw,fogh)!=(1400,800): die(f'camera {ci} official_fog !=1400x800')
        lut=cam.get('official_fog_lut') or {}; lutp=c/lut.get('file','')
        if not lutp.exists() or sha256_file(lutp)!=lut.get('sha256'): die(f'camera {ci} official_fog_lut ausente/hash')
        lw,lh,_,_,_=png_info(lutp)
        if (lw,lh)!=(30,1): die(f'camera {ci} official_fog_lut !=30x1')
        osh=cam.get('official_shadow') or {}; oshp=c/osh.get('file','')
        if not oshp.exists() or sha256_file(oshp)!=osh.get('sha256'): die(f'camera {ci} official_shadow ausente/hash')
        sw,sh,_,_,_=png_info(oshp)
        if (sw,sh)!=(1400,800): die(f'camera {ci} official_shadow !=1400x800')
        proj=cam.get('projected_depths') or []
        if len(proj)!=30: die(f'camera {ci} projected_depths !=30')
        for z,row in enumerate(proj):
            pp=c/row.get('file','')
            if row.get('z')!=z or not pp.exists() or sha256_file(pp)!=row.get('sha256'): die(f'camera {ci} projected z={z} ausente/hash')
            pw,ph,_,_,_=png_info(pp)
            if (pw,ph)!=(1400,800): die(f'camera {ci} projected z={z} !=1400x800')
        paux=cam.get('projected_aux') or {}
        for kind in ('shadow','gradient_a','gradient_b','decal'):
            arr=paux.get(kind) or []
            if len(arr)!=30: die(f'camera {ci} projected_aux {kind} !=30')
            for z,row in enumerate(arr):
                pp=c/row.get('file','')
                if row.get('z')!=z or not pp.exists() or sha256_file(pp)!=row.get('sha256'): die(f'camera {ci} projected_aux {kind} z={z} ausente/hash')
                pw,ph,_,_,_=png_info(pp)
                if (pw,ph)!=(1400,800): die(f'camera {ci} projected_aux {kind} z={z} !=1400x800')
        seen.append((cam.get('runtime_x'),cam.get('runtime_y')))
    if len(set(seen))!=len(seen): die('cameras com runtime origin duplicada')
    print(f'CAPTURE PASS: {len(cams)} official Drizzle camera(s) x 30/30 layers + aux + finalImage + fog LUT + 30 pre-occlusion projected depths + projected shadow/gradient/decal per Z; exact full Drizzle tree + official build proof')
    return 0
if __name__=='__main__': raise SystemExit(main())
