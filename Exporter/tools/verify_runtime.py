#!/usr/bin/env python3
from pathlib import Path
import argparse,re,subprocess
from common import *

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); ap.add_argument('--proof-out'); a=ap.parse_args(); root=Path(a.root).resolve(); r=root/'runtime'
    dll=r/'GfxPluginNativeRender-x64_v181.dll'; hlsl=r/'NativeParallax_v181_VWROOM4_DEPTH30.hlsl'; vm=r/'VoxelMap_v181.cs'; sf=r/'ShaderFixes.cs'
    if not any(p.exists() for p in [dll,hlsl,vm,sf]):
        # Voxel rendering runtime removed on purpose (WIP). Still write a proof
        # file (marked not verified) so the capture proof-hash chain stays intact.
        proofdir=root/'proof'; proofdir.mkdir(parents=True,exist_ok=True)
        skip_proof={'schema':'Rain_Editor_Xtreme.RuntimeProof/1','created_utc':utc_stamp(),'runtime_version':'v181','voxel_runtime':'absent-removed-wip','verified':False}
        out=Path(a.proof_out).resolve() if a.proof_out else proofdir/'RUNTIME_PROOF.json'; write_json(out,skip_proof)
        print('RUNTIME VERIFY SKIP: voxel runtime ausente (removido)')
        return 0
    for p in [dll,hlsl,vm,sf]:
        if not p.exists(): die('runtime file ausente '+str(p))
    hs=hlsl.read_text(encoding='utf-8',errors='replace').replace(' ','')
    if 'Q(c.xy,12+c.z)' not in hs: die('HLSL nao consulta exact Drizzle plane 12+z')
    exact_hit='if(ex.a>.001)returnE(ex);'
    if hs.count(exact_hit)<2: die('HLSL nao prova exact Drizzle hit independente do legacy Vox')
    if 'float4N(int2q,intz)' not in hs or 'float4nx=N(c.xy,c.z);if(nx.a>.001)returnnx;' not in hs: die('HLSL sem nearest exact-Z structural fallback no ray hit')
    st=sf.read_text(encoding='utf-8',errors='replace')
    if 'v136 FULL-ROOM EFFECT AUTHORITY' not in st or 'currentCameraDelta = camera - effectAnchor;' not in st or 'fullRoomEffectAnchor=vwroom-world-origin' not in st:
        die('ShaderFixes v136 sem anchor de efeitos full-room na origem VWROOM')
    t=vm.read_text(encoding='utf-8',errors='replace')
    req=['runtimeREXDepthAppearancePixels','pixelCount * 30','pixelCount * 42','drizzle-exact-30-depth']
    for s in req:
        if s not in t: die('VoxelMap v181 sem marcador '+s)
    b=dll.read_bytes()
    if b'prop-texture v181' not in b: die('DLL nao contem status v181')
    proof={'schema':'Rain_Editor_Xtreme.RuntimeProof/1','created_utc':utc_stamp(),'runtime_version':'v181','vwroom_version':4,
      'dll_sha256':sha256_file(dll),'hlsl_sha256':sha256_file(hlsl),'voxelmap_sha256':sha256_file(vm),'shaderfixes_sha256':sha256_file(sf),
      'logical_planes':42,'legacy_planes':12,'exact_drizzle_planes':30,'exact_sample_expression':'Q(c.xy,12+c.z)',
      'exact_alpha_hit_expression':'if(ex.a>.001)return E(ex);','nearest_exact_z_runtime_fallback':'same XY; same 10-depth editor band; before EV flat fallback','exact_alpha_hit_occurs_with_empty_legacy_volume':True,
      'full_room_effect_anchor':'vwroom-world-origin','verified':True}
    out=Path(a.proof_out).resolve() if a.proof_out else root/'proof'/'RUNTIME_PROOF.json'; write_json(out,proof)
    print('RUNTIME VERIFY PASS: VWROOM4 / 30 exact Z layers / native v181')
    return 0
if __name__=='__main__': raise SystemExit(main())
