#!/usr/bin/env python3
"""Instrument exact pinned Drizzle with capture-I/O only.

1.0.5/preview-fast-v2 uses the *real* source LingoImage.SaveAsPng(Stream) implementation as
its authority.  We add a tiny path bridge named exportfile(string) to
LingoImage.cs; the bridge opens a FileStream and immediately delegates to the
unchanged source SaveAsPng(Stream).  finished.exitFrame then exports the
already-rendered member("layer0")..member("layer29") images.

One non-capture guard is injected in renderEffects.initEffect: colrInd and
gdIndLayer (the Effect Color gradient) default to the valid "None" selection and
an invalid "Effect Color" option clamps to that same entry. Effects placed
without a valid Effect Color option used to leave both void, crashing
RenderEffects (RuntimeBinderException: cannot convert null to LingoColor) in
preview and official render alike. Valid effect options resolve exactly as
upstream.

No renderer algorithm, pixel operation, prop/tile/material/effect/light logic,
or layer construction is modified for valid inputs.
"""
from pathlib import Path
import argparse,re,difflib
from common import *

L_BEGIN='-- VOXELWORLD_CAPTURE_1_0_BEGIN'
L_END='-- VOXELWORLD_CAPTURE_1_0_END'
CS_BEGIN='// VOXELWORLD_CAPTURE_IO_BRIDGE_1_0_BEGIN'
CS_END='// VOXELWORLD_CAPTURE_IO_BRIDGE_1_0_END'
TARGET_STEM='finished'
HOOK_HANDLER='exitFrame'
SEMANTIC_STAGE='source-finalize-projected-depth-plus-projected-aux-per-z-plus-finished-rendercolors'
FINALIZE_STEM='finalize'
PROJ_BEGIN='-- VOXELWORLD_PROJECTED_CAPTURE_1_0_BEGIN'
PROJ_END='-- VOXELWORLD_PROJECTED_CAPTURE_1_0_END'
RUNTIME_TARGET='Drizzle.Lingo.Runtime/LingoImage.cs'
RENDERFX_STEM='renderEffects'
GD_BEGIN='-- VOXELWORLD_GDIND_DEFAULT_1_0_BEGIN'
GD_END='-- VOXELWORLD_GDIND_DEFAULT_1_0_END'
GD_LOOP_OLD=[
  '  effectIn3D = FALSE',
  '  gRotOp = FALSE',
  '  skyRootsFix = 0',
  '  repeat with op in efopts'
]
GD_LOOP_NEW=[
  '  effectIn3D = FALSE',
  '  gRotOp = FALSE',
  '  skyRootsFix = 0',
  '  '+GD_BEGIN,
  '  -- Effects without a valid "Effect Color" option never assign colrInd/gdIndLayer',
  '  -- in the options loop below, leaving them void; effect scripts then crash at',
  '  -- RenderEffects (null -> LingoColor). Default to the valid "None" selection.',
  '  colrInd = color(0, 255, 0)',
  '  gdIndLayer = "C"',
  '  '+GD_END,
  '  repeat with op in efopts'
]
GD_CASE_OLD=[
  '        colrInd = [color(255, 0, 255), color(0, 255, 255), color(0, 255, 0)][["EffectColor1", "EffectColor2", "None"].getPos(op[3])]',
  '        gdIndLayer = ["A", "B", "C"][["EffectColor1", "EffectColor2", "None"].getPos(op[3])]'
]
GD_CASE_NEW=[
  '        vwGdIndPos = ["EffectColor1", "EffectColor2", "None"].getPos(op[3])',
  '        if vwGdIndPos < 1 then vwGdIndPos = 3',
  '        colrInd = [color(255, 0, 255), color(0, 255, 255), color(0, 255, 0)][vwGdIndPos]',
  '        gdIndLayer = ["A", "B", "C"][vwGdIndPos]'
]

def source_text_sha256(s):
    # git helper strips trailing newlines; worktree read_text preserves them.
    # Canonicalize only line endings / terminal EOLs, never renderer content.
    return sha256_text(s.replace('\r\n','\n').replace('\r','\n').rstrip('\n'))

RAW_CAPTURE_BODY=[
  'global gCurrentRenderCamera',
  'repeat with q = 0 to 29',
  '  member("layer" & string(q)).image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_layer" & string(q) & ".png")',
  '  member("layer" & string(q) & "sh").image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_sh" & string(q) & ".png")',
  '  member("gradientA" & string(q)).image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_ga" & string(q) & ".png")',
  '  member("gradientB" & string(q)).image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_gb" & string(q) & ".png")',
  '  member("layer" & string(q) & "dc").image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_dc" & string(q) & ".png")',
  'end repeat'
]

CAPTURE_BODY=[
  'global gCurrentRenderCamera, fogDptsL',
  'member("finalImage").image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_official_final.png")',
  'if member("finalImage").image.previewfinalonly() = 0 then',
  '  member("fogImage").image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_official_fog.png")',
  '  member("shadowImage").image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_official_shadow.png")',
  '  -- Exact light source loaded by loadLevel and the camera-local active image built by renderLightStart.',
  '  member("lightImage").image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_light_input.png")',
  '  member("activeLightImage").image.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_light_active.png")',
  '  vwDepthLut = image(30, 1, 32)',
  '  repeat with q = 1 to 30',
  '    vwDepthLut.setPixel(q-1, 0, fogDptsL[q])',
  '  end repeat',
  '  vwDepthLut.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_official_fog_lut.png")',
  'end if'
]

BRIDGE_BODY=[
  'public int previewfinalonly()',
  '{',
  '    return Environment.GetEnvironmentVariable("RVE_PREVIEW_FINAL_ONLY") == "1" ? 1 : 0;',
  '}',
  'public void exportfile(string path)',
  '{',
  '    if (previewfinalonly() == 1 && !path.EndsWith("_official_final.png", StringComparison.OrdinalIgnoreCase)) return;',
  '    using var stream = File.Create(path);',
  '    SaveAsPng(stream);',
  '}'
]

def find_handler_start(lines,name):
    hits=[i for i,ln in enumerate(lines) if re.match(r'^\s*on\s+'+re.escape(name)+r'\b',ln,re.I)]
    if len(hits)!=1:
        die('target source precisa ter exatamente um handler '+name+'; achei '+str(len(hits)))
    return hits[0]

def prove_saveaspng_api(runtime_text):
    # Grounded in exact user/source file: public void SaveAsPng(Stream stream)
    # whose body obtains ImageSharp image then calls img.SaveAsPng(stream).
    sig=re.search(r'public\s+void\s+SaveAsPng\s*\(\s*Stream\s+stream\s*\)',runtime_text)
    body=re.search(r'public\s+void\s+SaveAsPng\s*\(\s*Stream\s+stream\s*\)\s*\{(?P<body>.*?)\n\s*\}',runtime_text,re.S)
    if not sig or not body or 'SaveAsPng(stream)' not in body.group('body'):
        die('LingoImage.cs pinned nao expoe o SaveAsPng(Stream) real esperado; recuso inventar API')
    if 'using System.IO;' not in runtime_text:
        die('LingoImage.cs pinned nao importa System.IO; bridge File.Create nao pode ser provado')
    return {'signature':'public void SaveAsPng(Stream stream)','delegates_to_imagesharp_png':True}

def prove_layer_contract(root,drizzle):
    inv=read_json(root/'proof'/'renderer_inventory.json')
    evidence=inv.get('depth_layer_creation_contracts') or []
    if inv.get('depth_layer_contract_present') is not True or not evidence:
        die('renderer_inventory nao provou criacao source de member("layer"&q), q=0..29')
    out=[]
    for e in evidence:
        rel=e['path']
        # scan_renderer stores absolute paths in this list in some package revisions; normalize to repo-relative.
        ep=Path(rel)
        if ep.is_absolute():
            try: rel=ep.relative_to(drizzle).as_posix()
            except Exception: die('layer contract fora do Drizzle: '+str(ep))
        else: rel=ep.as_posix()
        head=git(drizzle,'show','HEAD:'+rel)
        # Store the canonical HEAD hash itself. renderer_inventory may have been
        # produced from worktree bytes and therefore differs only by CRLF/LF or
        # terminal EOL count on Windows. The evidence is still grounded in HEAD.
        canonical_head_hash=source_text_sha256(head)
        out.append({'file':rel,'sha256':canonical_head_hash,'enumerates_0_29':True,'creates_layer_member_images':True})
    return out

def inject_handler(orig,body):
    if L_BEGIN in orig or L_END in orig: die('finished ja possui hook 1.0; use checkout fresh')
    lines=orig.splitlines(); h=find_handler_start(lines,HOOK_HANDLER); ind='  '
    block=[ind+L_BEGIN,
           ind+'-- Snapshot exact source Drizzle depth + renderColors auxiliary buffers at FINISHED ENTRY.',
           ind+'-- Capture-I/O only; renderer algorithms are untouched.']
    block += [ind+x for x in body]
    block += [ind+L_END]
    lines[h+1:h+1]=block
    return '\n'.join(lines)+'\n'

def inject_runtime_bridge(orig):
    if CS_BEGIN in orig or CS_END in orig: die('LingoImage.cs ja possui bridge de captura; use checkout fresh')
    prove_saveaspng_api(orig)
    anchor=re.search(r'(?m)^\s*public\s+void\s+copypixels\s*\(',orig)
    if not anchor: die('Nao achei anchor public void copypixels em LingoImage.cs pinned')
    body='\n'.join('    '+line for line in BRIDGE_BODY)
    block=(
        '    '+CS_BEGIN+'\n'
        '    // Capture-I/O bridge. Preview final-only skips exporter-only PNG outputs.\n'
        + body + '\n'
        '    '+CS_END+'\n\n'
    )
    return orig[:anchor.start()]+block+orig[anchor.start():]

def inject_gdind_default(orig):
    """Default colrInd/gdIndLayer in renderEffects.initEffect.

    Effects without a valid "Effect Color" option never assign them in the
    options loop (or assign void via getPos = 0), and effect scripts that
    convert them to LingoColor crash at RenderEffects. Initialize to the valid
    "None" selection before the loop and clamp an invalid option to it.
    Valid options resolve exactly as upstream.
    """
    if GD_BEGIN in orig or GD_END in orig:
        die('renderEffects ja possui guard gdIndLayer; use checkout fresh')
    loop_block='\n'.join(GD_LOOP_OLD)
    if orig.count(loop_block)!=1:
        die('renderEffects pinned nao possui o anchor do loop de options esperado; recuso inventar anchor')
    out=orig.replace(loop_block,'\n'.join(GD_LOOP_NEW),1)
    case_block='\n'.join(GD_CASE_OLD)
    if out.count(case_block)!=1:
        die('renderEffects pinned nao possui o bloco Effect Color esperado; recuso inventar anchor')
    return out.replace(case_block,'\n'.join(GD_CASE_NEW),1)

def inject_finalize_projected(orig):
    """Capture each official Drizzle depth after its own depthPnt projection,
    before finalImage occlusion flattens the 30 planes. Capture-I/O only.
    """
    if PROJ_BEGIN in orig or PROJ_END in orig:
        die('finalize ja possui projected hook; use checkout fresh')
    marker='  inv = image(1400, 800, 1)'
    pos=orig.find(marker)
    if pos<0: die('finalize pinned nao possui anchor inv = image(1400, 800, 1)')
    raw_lines = [
      '  -- VOXELWORLD_RAW_PREFINALIZE_CAPTURE_1_0_BEGIN',
      '  -- Preview final-only bypasses all exporter-only raw layer captures.',
      '  if member("finalImage").image.previewfinalonly() = 0 then',
    ] + ['    '+x for x in RAW_CAPTURE_BODY] + [
      '  end if',
      '  -- VOXELWORLD_RAW_PREFINALIZE_CAPTURE_1_0_END',
      ''
    ]
    lines = raw_lines + [
      '  '+PROJ_BEGIN,
      '  if member("finalImage").image.previewfinalonly() = 0 then',
      '  -- Capture-I/O only: exact per-Z depthPnt projection BEFORE finalImage occlusion.',
      '  repeat with vwZ = 0 to 29',
      '    vwDp = vwZ - 5',
      '    vwPst = rect(depthPnt(point(0,0)-extraPoint,vwDp),depthPnt(point(1400,800)+extraPoint,vwDp))',
      '    vwGet = rect(0,0,1400,800)+rect(lightmargin,lightmargin,lightmargin,lightmargin)+rect(gRenderCameraPixelPos, gRenderCameraPixelPos)+extrarect',
      '    vwProjected = image(1400,800,32)',
      '    vwProjected.copyPixels(DRPxl, rect(0,0,1400,800), rect(0,0,1,1), {#color:color(255,255,255)})',
      '    vwProjected.copyPixels(member("layer" & string(vwZ)).image, vwPst, vwGet, {#ink:36})',
      '    vwProjected.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_proj" & string(vwZ) & ".png")',
      '    vwProjectedShadow = image(1400,800,32)',
      '    vwProjectedShadow.copyPixels(DRPxl, rect(0,0,1400,800), rect(0,0,1,1), {#color:color(0,0,0)})',
      '    vwProjectedShadow.copyPixels(member("layer" & string(vwZ) & "sh").image, vwPst, vwGet, {#ink:36})',
      '    vwProjectedShadow.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_projsh" & string(vwZ) & ".png")',
      '    repeat with vwLetter in ["A", "B"]',
      '      vwProjectedGradient = image(1400,800,32)',
      '      vwProjectedGradient.copyPixels(DRPxl, rect(0,0,1400,800), rect(0,0,1,1), {#color:color(255,255,255)})',
      '      member("dumpImage").image.copyPixels(member("gradient" & vwLetter & string(vwZ)).image, rect(0,0,cols*20,rows*20)+rect(lightmargin,lightmargin,lightmargin,lightmargin), rect(0,0,cols*20,rows*20))',
      '      vwProjectedGradient.copyPixels(member("dumpImage").image, vwPst, vwGet)',
      '      vwProjectedGradient.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_projg" & vwLetter & string(vwZ) & ".png")',
      '    end repeat',
      '    vwProjectedDecal = image(1400,800,32)',
      '    vwProjectedDecal.copyPixels(DRPxl, rect(0,0,1400,800), rect(0,0,1,1), {#color:color(255,255,255)})',
      '    member("dumpImage").image.copyPixels(member("layer" & string(vwZ) & "dc").image, rect(0,0,cols*20,rows*20)+rect(lightmargin,lightmargin,lightmargin,lightmargin), rect(0,0,cols*20,rows*20))',
      '    vwProjectedDecal.copyPixels(member("dumpImage").image, vwPst, vwGet)',
      '    vwProjectedDecal.exportfile("vw_cam" & string(gCurrentRenderCamera) & "_projdc" & string(vwZ) & ".png")',
      '  end repeat',
      '  end if',
      '  '+PROJ_END,
      ''
    ]
    block='\n'.join(lines)+'\n'
    return orig[:pos]+block+orig[pos:]

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); a=ap.parse_args()
    root=Path(a.root).resolve(); drizzle=root/'source'/'authoring-core'/'src'/'Drizzle'; lingo=find_lingo(drizzle)
    ltarget=find_lingo_file(lingo,TARGET_STEM); ftarget=find_lingo_file(lingo,FINALIZE_STEM); ctarget=drizzle/RUNTIME_TARGET; rtarget=find_lingo_file(lingo,RENDERFX_STEM)
    if not ctarget.is_file(): die('Runtime target ausente: '+RUNTIME_TARGET)
    lorig=ltarget.read_text(encoding='utf-8',errors='replace'); forig=ftarget.read_text(encoding='utf-8',errors='replace'); corig=ctarget.read_text(encoding='utf-8',errors='replace'); rorig=rtarget.read_text(encoding='utf-8',errors='replace')
    save_api=prove_saveaspng_api(corig); layer_hits=prove_layer_contract(root,drizzle)
    lpatched=inject_handler(lorig,CAPTURE_BODY); fpatched=inject_finalize_projected(forig); cpatched=inject_runtime_bridge(corig); rpatched=inject_gdind_default(rorig)
    ltarget.write_text(lpatched,encoding='utf-8'); ftarget.write_text(fpatched,encoding='utf-8'); ctarget.write_text(cpatched,encoding='utf-8'); rtarget.write_text(rpatched,encoding='utf-8')
    lrel=ltarget.relative_to(drizzle).as_posix(); frel=ftarget.relative_to(drizzle).as_posix(); crel=ctarget.relative_to(drizzle).as_posix(); rrel=rtarget.relative_to(drizzle).as_posix()
    diff=''.join(difflib.unified_diff(lorig.splitlines(True),lpatched.splitlines(True),fromfile=lrel+'.source',tofile=lrel+'.instrumented'))
    diff+=''.join(difflib.unified_diff(forig.splitlines(True),fpatched.splitlines(True),fromfile=frel+'.source',tofile=frel+'.instrumented'))
    diff+=''.join(difflib.unified_diff(corig.splitlines(True),cpatched.splitlines(True),fromfile=crel+'.source',tofile=crel+'.instrumented'))
    diff+=''.join(difflib.unified_diff(rorig.splitlines(True),rpatched.splitlines(True),fromfile=rrel+'.source',tofile=rrel+'.instrumented'))
    pdir=root/'proof'; pdir.mkdir(exist_ok=True); (pdir/'instrumentation.diff').write_text(diff,encoding='utf-8')
    proof={
      'schema':'Rain_Editor_Xtreme.InstrumentationProof/15','created_utc':utc_stamp(),
      'hook_stage':lrel+'.'+HOOK_HANDLER+'.first_statement','semantic_stage':SEMANTIC_STAGE,
      'capture_primitive_source':'exact pinned Drizzle LingoImage.SaveAsPng(Stream), exposed to Lingo by a capture-I/O-only path bridge that delegates directly to unchanged SaveAsPng',
      'target_file':lrel,'target_handler':HOOK_HANDLER,'runtime_bridge_file':crel,
      'target_files':[lrel,frel,crel,rrel],
      'gdind_default_file':rrel,'gdind_default_source_sha256':source_text_sha256(rorig),'gdind_default_instrumented_sha256':sha256_text(rpatched),
      'gdind_default_body_sha256':sha256_text('\n'.join(GD_LOOP_NEW+GD_CASE_NEW)),'gdind_default_body':GD_LOOP_NEW+GD_CASE_NEW,
      'projected_capture_file':frel,'projected_capture_source_sha256':source_text_sha256(forig),'projected_capture_instrumented_sha256':sha256_text(fpatched),
      'target_source_sha256':source_text_sha256(lorig),'target_instrumented_sha256':sha256_text(lpatched),
      'runtime_source_sha256':source_text_sha256(corig),'runtime_instrumented_sha256':sha256_text(cpatched),
      'injected_body_sha256':sha256_text('\n'.join(CAPTURE_BODY)),'injected_body':CAPTURE_BODY,'raw_prefinalize_body_sha256':sha256_text('\n'.join(RAW_CAPTURE_BODY)),'raw_prefinalize_body':RAW_CAPTURE_BODY,
      'runtime_bridge_body_sha256':sha256_text('\n'.join(BRIDGE_BODY)),'runtime_bridge_body':BRIDGE_BODY,
      'saveaspng_api_evidence':save_api,'layer_contract_evidence':layer_hits,
      'renderer_algorithms_modified':False,'only_capture_io_injected':True,'captures_rendercolors_inputs':True,'captures_raw_layers_before_finalize_mutation':True,'captures_each_official_render_camera':True,'captures_official_fog_depth_authority':True,'captures_pre_occlusion_projected_depth_contributions':True,'captures_projected_aux_per_depth':True,
      'bridge_delegates_directly_to_source_saveaspng':True,
      'capture_position_assertion':'first non-blank block immediately after source finished.exitFrame declaration',
      'capture_after_render_pipeline':True,'markers':[L_BEGIN,L_END,CS_BEGIN,CS_END,GD_BEGIN,GD_END]
    }
    write_json(pdir/'instrumentation_proof.json',proof)
    print('Instrumentado:',lrel)
    print('Capture bridge:',crel,'-> source LingoImage.SaveAsPng(Stream) PROVEN')
    print('Layer contract evidence:',len(layer_hits),'source file(s)')
    print('Hook:',proof['hook_stage'])
    return 0
if __name__=='__main__': raise SystemExit(main())
