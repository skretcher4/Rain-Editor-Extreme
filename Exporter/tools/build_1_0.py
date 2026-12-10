#!/usr/bin/env python3
from pathlib import Path
import argparse,hashlib,json,shutil,os
from concurrent.futures import ThreadPoolExecutor
from common import *

def rve_step(current, total, detail):
    print(f'[REX_STEP] Building exporter|{int(current)}|{max(1,int(total))}|{detail}', flush=True)

def tracked_worktree(repo):
    names=[n for n in run(['git','-C',str(repo),'ls-files','-z']).stdout.split('\0') if n]
    def one(n):
        p=repo/n
        return {'path':n,'bytes':p.stat().st_size,'sha256':sha256_file(p)} if p.is_file() else None
    workers=max(2,min(32,os.cpu_count() or 4))
    with ThreadPoolExecutor(max_workers=workers) as ex:
        return [x for x in ex.map(one,names) if x is not None]

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); ap.add_argument('--fresh',action='store_true'); a=ap.parse_args()
    root=Path(a.root).resolve(); py=sys.executable; tools=root/'tools'; args=[py,tools/'bootstrap_authoring_core.py','--root',root]; cpu=max(2,min(32,os.cpu_count() or 4)); print('MULTICORE BUILD WORKERS:',cpu,flush=True)
    total_steps=13
    rve_step(0,total_steps,'Starting fresh exporter build')
    if a.fresh: args.append('--force-clean')
    rve_step(1,total_steps,'Preparing renderer toolchain')
    run(args,capture=False)
    # Self-test/packer fixtures require NumPy; install fast deps before any
    # numpy-dependent step (fresh machines have no user-site numpy yet).
    run([py,tools/'ensure_fast_deps.py'],capture=False)
    rve_step(2,total_steps,'Scanning Drizzle renderer')
    run([py,tools/'scan_renderer.py','--root',root],capture=False)
    rve_step(3,total_steps,'Installing capture instrumentation')
    run([py,tools/'instrument_capture.py','--root',root],capture=False)
    rve_step(4,total_steps,'Parallel verification: instrumentation + packer policy')
    def _verify(cmd): return run(cmd,capture=False)
    with ThreadPoolExecutor(max_workers=2) as ex:
        fs=[ex.submit(_verify,[py,tools/'verify_instrumentation.py','--root',root]),
            ex.submit(_verify,[py,tools/'verify_packer_policy.py','--root',root])]
        for f in fs: f.result()
    rve_step(5,total_steps,'Parallel verification complete')
    drizzle=root/'source'/'authoring-core'/'src'/'Drizzle'

    # Cross-version .NET build cache. The cache key is based only on the exact
    # pinned Drizzle tree + the two instrumented source files + installed SDK.
    # Packer/runtime-only exporter revisions therefore reuse the same proven
    # Drizzle.Ported + ConsoleApp binary instead of recompiling for every ZIP.
    inv=read_json(root/'proof'/'renderer_inventory.json')
    ins=read_json(root/'proof'/'instrumentation_proof.json')
    rve_step(6,total_steps,'Checking .NET SDK and build cache')
    sdk=run(['dotnet','--version']).stdout.strip()
    keyh=hashlib.sha256()
    keyh.update(inv['drizzle_head'].encode()); keyh.update(inv['drizzle_tree'].encode())
    keyh.update(inv['tracked_manifest_sha256'].encode()); keyh.update(sdk.encode())
    for rel in sorted(ins.get('target_files') or [ins['target_file']]):
        keyh.update(rel.encode()); keyh.update(sha256_file(drizzle/rel).encode())
    cache_key=keyh.hexdigest()
    local=os.environ.get('LOCALAPPDATA') or os.environ.get('XDG_CACHE_HOME') or str(Path.home()/'.cache')
    cache=Path(local)/'REX'/'Cache'/'dotnet-cache-v1'/cache_key
    ported_cache=cache/'Drizzle.Ported'; console_cache=cache/'ConsoleApp-net8'
    ported=drizzle/'Drizzle.Ported'; console_out=drizzle/'Drizzle.ConsoleApp'/'bin'/'Release'/'net8.0'

    def restore_cache():
        if not (ported_cache.is_dir() and console_cache.is_dir() and (console_cache/'Drizzle.ConsoleApp.dll').is_file()):
            return False
        if ported.exists(): shutil.rmtree(ported)
        if console_out.exists(): shutil.rmtree(console_out)
        shutil.copytree(ported_cache,ported)
        console_out.parent.mkdir(parents=True,exist_ok=True)
        shutil.copytree(console_cache,console_out)
        print('DOTNET CACHE HIT:',cache_key[:16],'- transpiler/build pulados')
        return True

    cache_hit=restore_cache()
    if cache_hit:
        rve_step(8,total_steps,'Restored cached Drizzle build')
    if not cache_hit:
        print('DOTNET CACHE MISS:',cache_key[:16],'- compilando uma vez e salvando cache global')
        rve_step(7,total_steps,'Transpiling Drizzle C# sources')
        # Do not delete bin/obj and do not use --no-incremental. Re-running BUILD
        # in the same exporter directory now benefits from MSBuild incremental state.
        # One-time setup must not leave MSBuild/Roslyn dotnet hosts resident after Preview starts.
        dotnet_env=os.environ.copy(); dotnet_env['DOTNET_CLI_USE_MSBUILD_SERVER']='0'; dotnet_env['MSBUILDDISABLENODEREUSE']='1'; dotnet_env['UseSharedCompilation']='false'
        run(['dotnet','run','--project','Drizzle.Transpiler','--configuration','Release','-p:UseSharedCompilation=false','-p:MSBuildNodeReuse=false'],cwd=drizzle,capture=False,env=dotnet_env)
        rve_step(8,total_steps,'Building Drizzle ConsoleApp')
        run(['dotnet','build','Drizzle.ConsoleApp','--configuration','Release','--maxcpucount:'+str(cpu),'--disable-build-servers','-p:BuildInParallel=true','-p:UseSharedCompilation=false','-nodeReuse:false'],cwd=drizzle,capture=False,env=dotnet_env)
        if not ported.is_dir() or not (console_out/'Drizzle.ConsoleApp.dll').is_file():
            die('dotnet build terminou sem Drizzle.Ported/ConsoleApp esperado')
        tmp=cache.with_name(cache.name+'.tmp')
        if tmp.exists(): shutil.rmtree(tmp)
        (tmp).mkdir(parents=True,exist_ok=True)
        shutil.copytree(ported,tmp/'Drizzle.Ported')
        shutil.copytree(console_out,tmp/'ConsoleApp-net8')
        if cache.exists(): shutil.rmtree(cache)
        cache.parent.mkdir(parents=True,exist_ok=True)
        tmp.replace(cache)
        print('DOTNET CACHE STORE:',cache_key[:16])
    # Preview toolchain setup must not leave SDK/compiler hosts resident behind the editor.
    try:
        shutdown_env=os.environ.copy(); shutdown_env['DOTNET_CLI_USE_MSBUILD_SERVER']='0'; shutdown_env['MSBUILDDISABLENODEREUSE']='1'; shutdown_env['UseSharedCompilation']='false'
        run(['dotnet','build-server','shutdown'],capture=False,env=shutdown_env)
    except Exception:
        pass
    # 1.0.41: native runtime payload recovery. Some extractions/security tools can
    # remove the .dll while leaving the archive otherwise intact. Keep an exact
    # byte-for-byte .bin payload and restore the expected runtime DLL before
    # runtime verification. This does not rebuild or modify the native binary.
    rve_step(9,total_steps,'Verifying native runtime payload')
    runtime_dll = root/'runtime'/'GfxPluginNativeRender-x64_v181.dll'
    runtime_payload = root/'runtime_payload'/'GfxPluginNativeRender-x64_v181.bin'
    if not runtime_dll.is_file() and not runtime_payload.is_file():
        # Voxel rendering runtime removed on purpose (WIP): room rendering does not need it.
        print('RUNTIME SKIP: voxel runtime ausente (removido), seguindo sem ele')
    else:
        if not runtime_dll.is_file():
            runtime_dll.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(runtime_payload, runtime_dll)
            print('RUNTIME DLL RESTORE PASS:', runtime_dll)
        if not runtime_payload.is_file():
            die('runtime payload de recuperacao ausente: '+str(runtime_payload))
        if sha256_file(runtime_dll) != sha256_file(runtime_payload):
            die('runtime DLL difere do payload de recuperacao; abortando em vez de usar binario incerto')
    rve_step(10,total_steps,'Proving renderer stage order')
    run([py,tools/'prove_stage_order.py','--root',root],capture=False)
    rve_step(11,total_steps,'Verifying post-build output')
    run([py,tools/'verify_postbuild.py','--root',root],capture=False)
    up=read_json(root/'proof'/'SOURCE_PROOF.json'); inv=read_json(root/'proof'/'renderer_inventory.json'); ins=read_json(root/'proof'/'instrumentation_proof.json'); postp=read_json(root/'proof'/'POSTBUILD_PROOF.json'); stagep=read_json(root/'proof'/'STAGE_ORDER_PROOF.json')
    post=tracked_worktree(drizzle); post_hash=hashlib.sha256(json.dumps(post,sort_keys=True,separators=(',',':')).encode()).hexdigest()
    build={'schema':'Rain_Editor_Xtreme.BuildProof/5','created_utc':utc_stamp(),'build_ok':True,
      'authoring_core_head':up['authoring_core_head'],'authoring_core_tree':up['authoring_core_tree'],'drizzle_head':up['drizzle_head'],'drizzle_tree':up['drizzle_tree'],'official_authoring_core_origin':up['authoring_core_origin'],'official_drizzle_origin':up['drizzle_origin'],
      'renderer_tree_verified':True,'drizzle_tracked_manifest_sha256':inv['tracked_manifest_sha256'],
      'authoring_core_tracked_manifest_sha256':inv['authoring_core_tracked_manifest_sha256'],
      'renderer_inventory_sha256':sha256_file(root/'proof'/'renderer_inventory.json'),'stage_order_proof_sha256':sha256_file(root/'proof'/'STAGE_ORDER_PROOF.json'),'stage_order_verified':stagep.get('build_verified') is True,'instrumentation_proof_sha256':sha256_file(root/'proof'/'instrumentation_proof.json'),
      'packer_policy_proof_sha256':sha256_file(root/'proof'/'PACKER_POLICY_PROOF.json'),
      'postbuild_proof_sha256':sha256_file(root/'proof'/'POSTBUILD_PROOF.json'),'source_tracked_manifest_sha256':inv['tracked_manifest_sha256'],'recursive_submodules_verified':True,
      'instrumentation_target_file':ins['target_file'],'instrumentation_target_files':ins.get('target_files',[ins['target_file']]),'instrumentation_hook_stage':ins['hook_stage'],
      'transpiler_ran':not cache_hit,'consoleapp_built':not cache_hit,'dotnet_cache_hit':cache_hit,'dotnet_cache_key':cache_key,'dotnet_sdk':sdk,
      'consoleapp_entrypoint':postp['consoleapp_entrypoint'],'consoleapp_entrypoint_sha256':postp['consoleapp_entrypoint_sha256'],
      'consoleapp_output_manifest_sha256':postp['consoleapp_output_manifest_sha256'],
      'post_build_tracked_files':post,'post_build_tracked_file_count':len(post),
      'post_build_worktree_manifest_sha256':post_hash,'post_build_git_status':git(drizzle,'status','--porcelain=v1').splitlines(),
      'source_modification_policy':'manual patch only capture-I/O in exactly three files: finalize entry exports true pre-mutation layer0..29 + auxiliaries and projected evidence, finished.exitFrame exports final/fog authority outputs, and LingoImage exportfile(path) delegates directly to unchanged source SaveAsPng(Stream); official transpiler may regenerate Drizzle.Ported; no renderer algorithm changes allowed',
      'stage_order_policy':'Director-frame-aware two-phase proof: BUILD proves exact pinned required stage set + safe finished entry; EXPORT proves actual scheduler reachability by one isolated successful 30/30 finished-entry capture'}
    write_json(root/'proof'/'BUILD_PROOF.json',build)
    rve_step(12,total_steps,'Verifying runtime and running self-test')
    run([py,tools/'verify_runtime.py','--root',root],capture=False)
    run([py,tools/'selftest_1_0.py','--root',root],capture=False)
    rve_step(13,total_steps,'Build complete')
    print('\nBUILD 1.0 PASS - pinned Drizzle full tree + recursive submodules, full-source proof, transpiler, headless renderer, runtime proof')
    return 0
if __name__=='__main__': raise SystemExit(main())
