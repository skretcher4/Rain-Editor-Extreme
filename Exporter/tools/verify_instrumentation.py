#!/usr/bin/env python3
from pathlib import Path
import argparse,re
from common import *
L_BEGIN='-- VOXELWORLD_CAPTURE_1_0_BEGIN'; L_END='-- VOXELWORLD_CAPTURE_1_0_END'
CS_BEGIN='// VOXELWORLD_CAPTURE_IO_BRIDGE_1_0_BEGIN'; CS_END='// VOXELWORLD_CAPTURE_IO_BRIDGE_1_0_END'
SEM='source-finalize-projected-depth-plus-projected-aux-per-z-plus-finished-rendercolors'

def source_text_sha256(s):
    # Same canonical representation used by instrument_capture.py.
    # This fixes false mismatches from git().strip() vs worktree terminal EOLs.
    return sha256_text(s.replace('\r\n','\n').replace('\r','\n').rstrip('\n'))

def status_path(line):
    s=line.replace('\\','/').strip(); parts=s.split(maxsplit=1); return parts[1] if len(parts)>1 else parts[0]

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); a=ap.parse_args()
    root=Path(a.root).resolve(); drizzle=root/'source'/'authoring-core'/'src'/'Drizzle'; p=read_json(root/'proof'/'instrumentation_proof.json')
    if p.get('schema')!='Rain_Editor_Xtreme.InstrumentationProof/15': die('instrumentation schema antiga/invalida')
    if p.get('semantic_stage')!=SEM: die('instrumentation semantic mismatch')
    ltarget=drizzle/p['target_file']; ftarget=drizzle/p['projected_capture_file']; ctarget=drizzle/p['runtime_bridge_file']
    lt=ltarget.read_text(encoding='utf-8',errors='replace'); ft=ftarget.read_text(encoding='utf-8',errors='replace'); ct=ctarget.read_text(encoding='utf-8',errors='replace')
    expected_hook=p['target_file']+'.'+p['target_handler']+'.first_statement'
    if p.get('hook_stage')!=expected_hook: die('hook_stage nao deriva do target real')
    if ltarget.stem.lower()!='finished': die('capture target nao e finished source')
    if lt.count(L_BEGIN)!=1 or lt.count(L_END)!=1 or sha256_text(lt)!=p['target_instrumented_sha256']: die('finished hook/hash invalido')
    if ft.count('-- VOXELWORLD_PROJECTED_CAPTURE_1_0_BEGIN')!=1 or ft.count('-- VOXELWORLD_PROJECTED_CAPTURE_1_0_END')!=1 or sha256_text(ft)!=p['projected_capture_instrumented_sha256']: die('finalize projected hook/hash invalido')
    if ct.count(CS_BEGIN)!=1 or ct.count(CS_END)!=1 or sha256_text(ct)!=p['runtime_instrumented_sha256']: die('runtime bridge/hash invalido')
    gd_begin='-- VOXELWORLD_GDIND_DEFAULT_1_0_BEGIN'; gd_end='-- VOXELWORLD_GDIND_DEFAULT_1_0_END'
    rtarget=drizzle/p['gdind_default_file']; rt=rtarget.read_text(encoding='utf-8',errors='replace')
    if rt.count(gd_begin)!=1 or rt.count(gd_end)!=1 or sha256_text(rt)!=p['gdind_default_instrumented_sha256']: die('renderEffects gdind default/hash invalido')
    gd_body='\n'.join(p.get('gdind_default_body') or [])
    if sha256_text(gd_body)!=p.get('gdind_default_body_sha256'): die('hash do gdind default body invalido')
    for token in ('colrInd = color(0, 255, 0)','gdIndLayer = "C"','vwGdIndPos'):
        if token not in gd_body: die('gdind default body incompleto: '+token)
    # Ground both patched files back to exact HEAD originals.
    lorig=git(drizzle,'show','HEAD:'+p['target_file']); forig=git(drizzle,'show','HEAD:'+p['projected_capture_file']); corig=git(drizzle,'show','HEAD:'+p['runtime_bridge_file']); rorig=git(drizzle,'show','HEAD:'+p['gdind_default_file'])
    if p['target_source_sha256'] != source_text_sha256(lorig): die('source finished HEAD/hash mudou')
    if p['projected_capture_source_sha256'] != source_text_sha256(forig): die('source finalize HEAD/hash mudou')
    if p['runtime_source_sha256'] != source_text_sha256(corig): die('source LingoImage HEAD/hash mudou')
    if p['gdind_default_source_sha256'] != source_text_sha256(rorig): die('source renderEffects HEAD/hash mudou')
    if not re.search(r'public\s+void\s+SaveAsPng\s*\(\s*Stream\s+stream\s*\)',corig): die('source SaveAsPng(Stream) nao existe')
    # Hook must be first real block in finished.exitFrame.
    lines=lt.splitlines(); hs=[i for i,x in enumerate(lines) if re.match(r'^\s*on\s+'+re.escape(p['target_handler'])+r'\b',x,re.I)]
    if len(hs)!=1: die('target handler ausente/ambiguo')
    first=next((i for i in range(hs[0]+1,len(lines)) if lines[i].strip()),None)
    if first is None or L_BEGIN not in lines[first]: die('capture nao e primeiro bloco do handler')
    injected='\n'.join(p.get('injected_body') or [])
    raw='\n'.join(p.get('raw_prefinalize_body') or [])
    if sha256_text(injected)!=p.get('injected_body_sha256'): die('hash do capture body invalido')
    if sha256_text(raw)!=p.get('raw_prefinalize_body_sha256'): die('hash do raw pre-finalize body invalido')
    if not re.search(r'repeat\s+with\s+q\s*=\s*0\s+to\s+29',raw,re.I): die('raw pre-finalize nao enumera 0..29')
    if not re.search(r'member\s*\(\s*"layer"\s*&\s*string\s*\(q\)\s*\)\.image\.exportfile',raw,re.I): die('raw pre-finalize nao exporta member layer via bridge')
    if 'gCurrentRenderCamera' not in raw or 'gCurrentRenderCamera' not in injected: die('capture nao identifica camera oficial atual')
    for token in ('vw_cam','_sh','_ga','_gb','_dc'):
        if token not in raw: die('raw pre-finalize auxiliar ausente: '+token)
    for token in ('vw_cam','_official_final','_official_fog','_official_fog_lut','_official_shadow','_light_input','_light_active'):
        if token not in injected: die('finished authority capture ausente: '+token)
    forbidden=[r'copyPixels',r'\.fill\b',r'_movie\.go',r'_player\.quit',r'goto\s+frame']
    if any(re.search(x,injected+'\n'+raw,re.I) for x in forbidden): die('capture body contem mutacao/navegacao proibida')
    stripped=re.sub(r'vwDepthLut\.setPixel\([^\n]+','',injected,flags=re.I)
    if re.search(r'setPixel',stripped,re.I): die('capture body toca pixels fora do LUT local de profundidade')
    bridge='\n'.join(p.get('runtime_bridge_body') or [])
    if sha256_text(bridge)!=p.get('runtime_bridge_body_sha256'): die('hash do runtime bridge invalido')
    if not re.search(r'File\.Create\s*\(\s*path\s*\)',bridge) or not re.search(r'SaveAsPng\s*\(\s*stream\s*\)',bridge): die('bridge nao delega File.Create -> SaveAsPng(stream)')
    for banned in ('GetImgSharpImage','ImageBuffer','copypixels','getpixel','setpixel','duplicate'):
        if banned in bridge: die('bridge tenta tocar/transformar pixels: '+banned)
    if not p.get('layer_contract_evidence'): die('sem prova source do contrato layer0..29')
    # Evidence hashes are source hashes, so validate against HEAD content rather than patched worktree when applicable.
    for e in p['layer_contract_evidence']:
        try: headtxt=git(drizzle,'show','HEAD:'+e['file'])
        except Exception: die('evidencia source ausente: '+e['file'])
        if e['sha256'] != source_text_sha256(headtxt):
            die('evidencia source mudou: '+e['file'])
    changes=[x for x in git(drizzle,'status','--porcelain=v1').splitlines() if x.strip()]
    allowed=set(p.get('target_files') or [])
    manual=[status_path(x) for x in changes if status_path(x) in allowed]
    bad=[x for x in changes if status_path(x) not in allowed]
    if bad or set(manual)!=allowed: die('Mudancas manuais fora/excluindo os dois hooks permitidos: bad='+repr(bad[:20])+' manual='+repr(manual))
    diff=(root/'proof'/'instrumentation.diff').read_text(encoding='utf-8',errors='replace')
    for marker in (L_BEGIN,L_END,'-- VOXELWORLD_PROJECTED_CAPTURE_1_0_BEGIN','-- VOXELWORLD_PROJECTED_CAPTURE_1_0_END','-- VOXELWORLD_RAW_PREFINALIZE_CAPTURE_1_0_BEGIN','-- VOXELWORLD_RAW_PREFINALIZE_CAPTURE_1_0_END',CS_BEGIN,CS_END,gd_begin,gd_end):
        if marker not in diff: die('instrumentation.diff incompleto: '+marker)
    if p.get('renderer_algorithms_modified') is not False or p.get('only_capture_io_injected') is not True or p.get('bridge_delegates_directly_to_source_saveaspng') is not True: die('policy de instrumentacao invalida')
    print('Instrumentation PASS:',p['hook_stage'],'+ LingoImage SaveAsPng path bridge; true pre-finalize 30-layer raw + pre-occlusion projected planes + final renderColors/fog capture-I/O only; renderer algorithms untouched')
    return 0
if __name__=='__main__': raise SystemExit(main())
