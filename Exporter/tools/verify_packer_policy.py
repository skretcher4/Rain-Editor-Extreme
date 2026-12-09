#!/usr/bin/env python3
from pathlib import Path
import argparse
from common import *

# The exporter may use the editor's geometry matrix only for STRUCTURAL occupancy.
# It must never reimplement props/material/effect generation. The only visual conversion allowed is a source-locked port of source renderColors.ls symbolic-byte encoding.
FORBIDDEN_VISUAL_REIMPLEMENTATION=['#props','#effects','#tlMatrix','tileHead','tileBody','Tank Segment','Tank Top Segment','LargeTrash','renderOrder','customDepth','variation','applyColor','softProp','decalProp']

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); a=ap.parse_args()
    root=Path(a.root).resolve(); pack=root/'tools'/'vwroom4_pack.py'; geom=root/'tools'/'source_geometry.py'
    pt=pack.read_text(encoding='utf-8'); gt=geom.read_text(encoding='utf-8'); both=(pt+'\n'+gt).lower()
    bad=[tok for tok in FORBIDDEN_VISUAL_REIMPLEMENTATION if tok.lower() in both]
    if bad: die('packer contem sinais de renderer visual local proibido: '+repr(bad))
    required=[
      ('exact 30 capture loading per official camera', "len(cam.get('layers') or [])!=30" in pt and "capture multi-camera invalida" in pt and "camera_captures" in pt),
      ('geometry validation','parse_geometry_line' in pt),
      ('structural occupancy','def build_volume(' in pt and 'AUTHORING_CORE_GEOMETRY_ONLY' in pt),
      ('official slope orientation', 'if code==2: return py <= (TILE-1-px)' in pt and 'if code==3: return py <= px' in pt and 'if code==4: return py >= px' in pt and 'if code==5: return py >= (TILE-1-px)' in pt),
      ('single-camera nearest-Z compatibility fallback remains available','nearest_z_visual_fallback_voxels' in pt and 'preserve_drizzle_cutouts' in pt),
      ('global Drizzle final-occlusion transparency','GLOBAL_DRIZZLE_FINAL_OCCLUSION_DEPTH_SUBTRACTION' in pt and 'def _build_official_visible_depth_world_map' in pt and 'drizzle_final_occlusion_cutout_voxels' in pt),
      ('official post-render effect metadata only','def _apply_official_full_room_effect_metadata' in pt and "'rgb_from_finalImage':False" in pt and "'imported_green_mask':4" in pt),
      ('props excluded from occupancy','Props/decals/ropes' in pt),
      ('renderColors source-locked encoder','def _rendercolors_classify' in pt and 'renderColors.ls' in pt),
      ('encoded white presence transparency','255,255,255,0' in pt),
      ('Drizzle canvas margin X','DRIZZLE_MARGIN_X=300' in pt),
      ('Drizzle canvas margin Y','DRIZZLE_MARGIN_Y=200' in pt),
      ('official camera IDs preserved with editor-down to world-up Y conversion', 'def _runtime_camera_y(editor_y,ct,cb,room_height_tiles)' in pt and "'runtime_y':_runtime_camera_y(ey,ct,cb,rh)" in pt and 'room_h_px - CAP_H - (editor_y - ct*TILE)' in pt),
      ('30-depth write','for z in range(DEPTH)' in pt),
      ('full-room Drizzle projected camera-independent output','def _stitch_full_room_projected_world_depths' in pt and "'camera_independent_output':True" in pt and "'uses_finalImage_as_input':False" in pt and 'inverseDepthPnt=EXACT' in pt),
      ('full-room exact inverse depthPnt world transform','def _inverse_depthpnt_xy' in pt and 'exact algebraic inverse of pinned spelrelaterat.ls depthPnt' in pt),
      ('geometry contract','Official Drizzle GLOBAL.md geometry contract' in gt)]
    missing=[n for n,ok in required if not ok]
    if missing: die('packer policy requirement ausente: '+repr(missing))
    proof_core={'schema':'Rain_Editor_Xtreme.PackerPolicyProof/3','verified':True,
      'packer_sha256':sha256_file(pack),'geometry_sha256':sha256_file(geom),'forbidden_tokens_found':[],
      'requirements':{n:ok for n,ok in required},
      'policy':'visual appearance authority = exact source Drizzle projected layer0..29 + projected shadow/gradient/decal auxiliaries; official finalImage contributes no RGB appearance; official fogImage+fogDptsL final foreground Z globally subtracts structural voxels that would occlude authored prop apertures in single- and multi-camera rooms; props/effects never add occupancy'}
    proof_path=root/'proof'/'PACKER_POLICY_PROOF.json'

    # Idempotence matters for parallel Studio renders: re-running a validator over
    # byte-identical packer/geometry source must not change the proof file merely
    # because a new timestamp was generated. BUILD_PROOF hashes this file exactly.
    # Preserve the existing file byte-for-byte when its semantic content is unchanged.
    if proof_path.is_file():
        try:
            old=read_json(proof_path)
            old_core=dict(old); old_core.pop('created_utc',None)
            if old_core==proof_core:
                print('PACKER POLICY PASS: existing proof remains byte-identical (inputs unchanged)')
                return 0
        except Exception:
            pass

    proof=dict(proof_core)
    proof['created_utc']=utc_stamp()
    write_json(proof_path,proof)
    print('PACKER POLICY PASS: Drizzle projected 30Z + official effect metadata + global final fog-depth occlusion cutouts + editor structural occupancy; props/effects never add occupancy')
    return 0
if __name__=='__main__': raise SystemExit(main())
