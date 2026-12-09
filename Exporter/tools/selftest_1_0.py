#!/usr/bin/env python3
from pathlib import Path
import argparse,gzip,struct,subprocess,sys,tempfile
from common import *
from image_lossless import canonical_png
from png_info import png_info
from instrument_capture import inject_handler,inject_runtime_bridge,CAPTURE_BODY,L_BEGIN,L_END,CS_BEGIN,CS_END
from prove_stage_order import explicit_edges,reverse_edges,reachable,one_path,layer_writer
import vwroom4_pack as vw
from source_geometry import parse_geometry_line,crop_and_analyze

def make_bmp32(path,w,h):
    row=w*4; pix=bytearray(row*h); vals=[(0,0,255,0),(0,255,0,255),(255,0,0,128),(255,255,255,255)]; k=0
    for y in range(h):
        for x in range(w):
            b,g,r,a=vals[k%len(vals)]; k+=1; off=y*row+x*4; pix[off:off+4]=bytes((b,g,r,a))
    off=54; size=off+len(pix); hdr=b'BM'+struct.pack('<IHHI',size,0,0,off)+struct.pack('<IIIHHIIIIII',40,w,h,1,32,0,len(pix),0,0,0,0); Path(path).write_bytes(hdr+pix)

def read_contract(path):
    raw=gzip.decompress(Path(path).read_bytes()); p=8
    if raw[:8]!=b'VWROOM4\0': die('VWROOM4 magic invalido')
    ver=struct.unpack_from('<i',raw,p)[0]; p+=4; W,H,D=struct.unpack_from('<iii',raw,p); p+=12; p+=8+4; chsize,nchunks=struct.unpack_from('<ii',raw,p); p+=8; planes=0; occupancy=0
    for _ in range(nchunks):
        ci,cw,ch=struct.unpack_from('<iHH',raw,p); p+=8
        for kind in range(32):
            n=struct.unpack_from('<i',raw,p)[0]; p+=4; payload=raw[p:p+n]; p+=n
            if kind==0: occupancy+=sum(1 for b in payload if b)
            if kind>=2: planes+=1
    if p!=len(raw): die('VWROOM4 trailing/truncated')
    return {'version':ver,'w':W,'h':H,'d':D,'chunk_size':chsize,'chunks':nchunks,'exact_plane_payloads':planes,'legacy_occupancy_nonzero':occupancy}

def make_source(path):
    sw,sh=72,43; g=[[[[0,[]],[0,[]],[0,[]]] for _y in range(sh)] for _x in range(sw)]
    g[12][3][0]=[1,[]]; g[13][3][0]=[2,[1]]; g[14][3][1]=[9,[]]; g[15][3][2]=[7,[4]]
    lines=[repr(g),'[#foo: 1]','[#bar: 2]','', '', '[#size: point(72, 43), #extraTiles: [12, 3, 12, 5]]','[#cameras: [point(20, 30)]]','','[#props: []]']
    Path(path).write_text('\n'.join(lines)+'\n',encoding='utf-8')

def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--root',default=str(Path(__file__).resolve().parents[1])); a=ap.parse_args(); root=Path(a.root).resolve(); results={}
    tmp=root/'proof_template'/'_SELFTEST_RUNTIME_TMP.json'; cp=subprocess.run([sys.executable,str(root/'tools'/'verify_runtime.py'),'--root',str(root),'--proof-out',str(tmp)],text=True,capture_output=True)
    if cp.returncode: die('runtime selftest: '+(cp.stdout or '')+(cp.stderr or ''))
    results['runtime_verify']=True
    try: tmp.unlink()
    except FileNotFoundError: pass
    with tempfile.TemporaryDirectory(prefix='authoring_core_voxel_1_0_') as td:
        td=Path(td); src=td/'ROOM.txt'; make_source(src); parsed=vw.parse_source(src)
        if (parsed['room_width_tiles'],parsed['room_height_tiles'])!=(48,35) or (parsed['cameras'][0]['runtime_x'],parsed['cameras'][0]['runtime_y'])!=(-220,-70): die('authoring camera/crop selftest '+repr(parsed))
        # Multi-camera authority: preserve Drizzle/authoring logical camera order 1,2,3.
        # CameraScroll uses those authored world positions continuously; do not reverse them.
        g3=[[[[0,[]],[0,[]],[0,[]]] for _y in range(120)] for _x in range(72)]
        lines3=[repr(g3),'[#foo: 1]','[#bar: 2]','', '', '[#size: point(72, 120), #extraTiles: [12, 3, 12, 5]]','[#cameras: [point(20, 30), point(20, 830), point(20, 1630)]]','','[#props: []]']
        p3=td/'vertical3.txt'; p3.write_text('\n'.join(lines3))
        parsed3=vw.parse_source(p3)
        ys=[c['runtime_y'] for c in parsed3['cameras']]
        if ys != [1470,670,-130]: die('vertical camera axis/order selftest '+repr(ys))
        g=parse_geometry_line(src); ga=crop_and_analyze(g,parsed['crop'])
        if ga['terrain_counts'].get('1')!=1 or ga['terrain_counts'].get('2')!=1 or ga['terrain_counts'].get('9')!=1 or ga['terrain_counts'].get('7')!=1: die('geometry inventory selftest '+repr(ga))
        results['authoring_core_source_validation']={'camera_crop':parsed,'geometry':ga}
        # Official Drizzle GLOBAL.md filled-side slope contract. This caught the old
        # horizontal mirror bug where 2<->3 and 4<->5 were swapped.
        if not vw._slope_pixel(2,0,0) or vw._slope_pixel(2,19,19): die('slope code2 bottom-left orientation')
        if not vw._slope_pixel(3,19,0) or vw._slope_pixel(3,0,19): die('slope code3 bottom-right orientation')
        if not vw._slope_pixel(4,0,19) or vw._slope_pixel(4,19,0): die('slope code4 top-left orientation')
        if not vw._slope_pixel(5,19,19) or vw._slope_pixel(5,0,0): die('slope code5 top-right orientation')
        results['official_slope_orientation']={'2':'bottom-left','3':'bottom-right','4':'top-left','5':'top-right'}
        # 1.0.37 FULL ROOM coverage fixture based on the same geometry class as HI_B07:
        # 124x43 source tiles, two authored Drizzle windows. The output is NOT the
        # two 1400x800 final cameras; raw 100x60 working windows must cover one
        # continuous 2480x860 source canvas with zero holes.
        b07cams=[{'editor_x':20,'editor_y':30,'serialized_editor_x':20.0,'serialized_editor_y':30.0},
                 {'editor_x':1041,'editor_y':21,'serialized_editor_x':1041.3281,'serialized_editor_y':21.0417}]
        rects=[]
        for ccam in b07cams:
            tx,ty=vw._drizzle_raw_window_origin(ccam); rects.append((tx*20,ty*20,tx*20+2000,ty*20+1200))
        fsw,fsh=124*20,43*20; fcov=bytearray(fsw*fsh)
        for x0,y0,xe,ye in rects:
            xa=max(0,x0); xb=min(fsw,xe); ya=max(0,y0); yb=min(fsh,ye)
            for yy in range(ya,yb): fcov[yy*fsw+xa:yy*fsw+xb]=b'\1'*(xb-xa)
        if fcov.count(0)!=0 or rects!=[(-300,-180,1700,1020),(720,-200,2720,1000)]:
            die('FULL ROOM raw-window coverage selftest '+repr((rects,fcov.count(0))))
        results['full_room_camera_independent_coverage']={'source_canvas':[fsw,fsh],'raw_window_rects':rects,'missing_pixels':0,'final_camera_viewport_stitch':False}
        bmp=td/'x.bmp'; png=td/'x.png'; make_bmp32(bmp,2,2); mode=canonical_png(bmp,png); info=png_info(png)
        if info[0:2]!=(2,2) or info[3]!=6: die('alpha canonicalizer selftest')
        results['lossless_alpha_capture']={'mode':mode,'png_info':list(info)}
        orig='global c\non exitFrame(me)\n  finishedOriginalThing()\nend\n'; exp='on dumpStuff(me)\n  _movie.go(9)\n  repeat with q = 0 to 29\n    member("layer" & string(q)).image.exportfile("layer" & string(q) & ".png")\n  end repeat\n  _player.quit()\nend\n'
        body=CAPTURE_BODY; patched=inject_handler(orig,body)
        if patched.count(L_BEGIN)!=1 or patched.count(L_END)!=1 or patched.index(L_BEGIN)>patched.index('finishedOriginalThing'): die('instrument hook selftest')
        if '_movie.go' in patched or '_player.quit' in patched: die('instrument hook copiou controle/navegacao do exportAllBitmaps')
        runtime='using System.IO;\npublic sealed partial class LingoImage\n{\n    public void SaveAsPng(Stream stream)\n    {\n        using var img = GetImgSharpImage();\n        img.SaveAsPng(stream);\n    }\n\n    public void copypixels() {}\n}\n'; rp=inject_runtime_bridge(runtime)
        if rp.count(CS_BEGIN)!=1 or rp.count(CS_END)!=1 or 'File.Create(path)' not in rp or 'SaveAsPng(stream)' not in rp: die('runtime SaveAsPng bridge selftest')
        results['capture_instrumenter']={'handler':'deterministic-exportfile-loop','first_statement_finished_entry':True,'runtime_bridge':'File.Create -> source SaveAsPng(Stream)','pixel_transform':False}
        # Fail-closed stage-order analyzer selftest: explicit full chain through finalize into finished; no writer after it.
        sd=td/'lingo'; sd.mkdir()
        stage_names=['renderStart','renderLayers','levelRendering','renderPropsStart','renderProps','renderEffectsStart','renderEffects','renderLightStart','renderLight','renderColors','finalize','finished']
        for i,name in enumerate(stage_names):
            nxt=stage_names[i+1] if i+1<len(stage_names) else None
            body=['on exitFrame(me)']
            if name in ('levelRendering','renderProps','renderEffects','renderLight','renderColors'):
                body += ['  img = member("layer" & string(0)).image','  img.copyPixels(img, img.rect, img.rect)']
            if nxt: body += ['  go to frame "'+nxt+'"']
            body += ['end']
            (sd/(name+'.lingo')).write_text('\n'.join(body)+'\n',encoding='utf-8')
        scripts={x.lower():sd/(x+'.lingo') for x in stage_names}
        edges,ee=explicit_edges(scripts,None)
        anc=reachable(reverse_edges(edges),'finished'); desc=reachable(edges,'finished')
        req=[x.lower() for x in stage_names[:-1]]
        if any(x not in anc for x in req): die('stage-order analyzer selftest nao provou predecessores')
        writers={k for k,v in scripts.items() if layer_writer(v)}
        if any(x in writers for x in desc): die('stage-order analyzer selftest encontrou writer pos-finalize inesperado')
        if one_path(edges,'renderstart','finished') is None: die('stage-order analyzer selftest sem path ate finished')
        results['stage_order_analyzer']={'explicit_edges':sum(len(v) for v in edges.values()),'required_predecessors':len(req),'post_finished_writers':[]}
        # Negative proof test: a finished handler that mutates layer pixels MUST be detected.
        bad_finished=sd/'finished_bad.lingo'; bad_finished.write_text('on exitFrame(me)\n  img = member("layer" & string(0)).image\n  img.copyPixels(img, img.rect, img.rect)\nend\n',encoding='utf-8')
        if not layer_writer(bad_finished): die('stage-order negative selftest deixou finished mutante passar')
        results['stage_order_negative_mutation_rejected']=True
        # Missing visual Z inside a structural band must borrow nearest exact Z at the
        # same XY instead of becoming generic voxel value 1 (the visually smooth tile).
        mini_g=[[[[0,[]],[0,[]],[0,[]]] for _y in range(1)] for _x in range(1)]
        mini_g[0][0][0]=[1,[]]
        md=[bytearray(20*20*4) for _ in range(30)]
        q=(10*20+10)*4
        md[4][q:q+4]=bytes((35,0,0,255))
        mv,ms=vw.build_volume(20,20,0,0,mini_g,[0,0,0,0],md)
        # Center pixel should no longer fall back to 1 throughout the 0..9 band.
        center=10*20+10
        vals=[mv[z*400+center] for z in range(10)]
        if any(v==1 for v in vals) or ms.get('nearest_z_visual_fallback_voxels',0)<=0: die('nearest-Z structural appearance fallback '+repr(vals))
        results['nearest_z_structural_appearance_fallback']={'center_band_values':vals,'fills':ms['nearest_z_visual_fallback_voxels']}
        if md[5][q+3] == 0 or ms.get('nearest_z_exact_texture_fills',0)<=0:
            die('nearest-Z exact structural texture fill ausente')
        results['nearest_z_exact_structural_texture_fill']={'rgba_z5':list(md[5][q:q+4]),'fills':ms['nearest_z_exact_texture_fills']}
        # 1.0.48 multi-camera projected transparency: a Solid tile pixel that is
        # absent from ALL exact Drizzle depths in its 10-Z editor band is an
        # authoritative visual aperture, not permission to synthesize opaque body.
        cutd=[bytearray(20*20*4) for _ in range(30)]
        cq=(10*20+10)*4; cutd[3][cq:cq+4]=bytes((4,0,0,255))
        cv,cs=vw.build_volume(20,20,0,0,mini_g,[0,0,0,0],cutd,preserve_drizzle_cutouts=True)
        if cs.get('drizzle_transparent_cutout_pixels',[0])[0]!=399:
            die('Drizzle transparency cutout count '+repr(cs))
        if cs.get('nearest_z_exact_texture_fills',-1)!=0 or cs.get('nearest_z_visual_fallback_voxels',-1)!=0:
            die('projected cutout mode resurrected nearest-Z fill '+repr(cs))
        cidx=10*20+10
        if any(cv[z*400+cidx]==0 for z in range(10)):
            die('authored visible structural pixel was carved')
        hole=0
        if any(cv[z*400+hole]!=0 for z in range(10)):
            die('transparent structural aperture remained opaque')
        results['drizzle_projected_transparency_cutout']={'cut_pixels':399,'cut_voxels':3990,'nearest_z_fill':0}
        # Prop/visual directionality fixture: z-1 and z+1 carry the same semantic
        # Drizzle material shifted by one pixel; empty middle Z must be conservatively
        # bridged without creating occupancy or extending beyond the authored endpoints.
        bw,bh=5,3
        bd=[bytearray(bw*bh*4) for _ in range(30)]
        def bp(z,x,y,r):
            i=(y*bw+x)*4; bd[z][i:i+4]=bytes((r,0,0,255))
        bp(9,1,1,10); bp(11,2,1,12)
        bs=vw.bridge_projected_visual_gaps(bd,bw,bh)
        if bs.get('fills',0)<=0:
            die('prop visual Z continuity bridge nao preencheu crack sintetico')
        if bd[10][(1*bw+1)*4+3]==0 and bd[10][(1*bw+2)*4+3]==0:
            die('prop visual Z continuity bridge sem middle slice')
        if bd[8][(1*bw+1)*4+3]!=0 or bd[12][(1*bw+2)*4+3]!=0:
            die('prop visual bridge estendeu alem dos endpoints')
        results['prop_visual_directional_continuity']={'fills':bs['fills'],'radius_xy':bs['radius_xy'],'z_gap':bs['z_gap']}
        W,H=130,129; depth=[]
        for z in range(30):
            q=bytearray(W*H*4); i=(((z*13)%H)*W+((z*17)%W))*4; q[i:i+4]=bytes((z+1,80,160,255)); depth.append(q)
        # Contract-only zero-volume fixture: structural build_volume now requires authoring geometry.
        # This fixture intentionally exercises VWROOM4 serialization with no occupancy.
        volume=bytearray(W*H*30)
        if any(volume): die('zero-volume VWROOM4 fixture deveria ser vazio')
        a1=td/'a.vwroom.gz'; a2=td/'b.vwroom.gz'; sha1,_,_=vw.write_vwroom(a1,0,0,W,H,depth,volume,bytearray(W*H*4)); sha2,_,_=vw.write_vwroom(a2,0,0,W,H,depth,volume,bytearray(W*H*4)); c=read_contract(a1)
        if sha1!=sha2 or c['version']!=4 or c['d']!=30 or c['chunks']!=4 or c['exact_plane_payloads']!=120 or c['legacy_occupancy_nonzero']!=0: die('VWROOM4 contract '+repr(c))
        results['vwroom4_contract']={**c,'deterministic':True,'sha256':sha1,'authority':'30 exact RGBA depth slices; zero local legacy occupancy'}
        raw=bytearray((255,0,0,255, 255,255,255,255)); sh=bytearray(8); ga=bytearray(8); gb=bytearray(8); dc=bytearray((255,255,255,255)*2); enc=vw._encode_drizzle_slice(raw,sh,ga,gb,dc,0)
        if tuple(enc[:4])!=(1,0,0,255) or enc[7]!=0: die('renderColors depth encoder selftest '+repr(list(enc)))
        results['rendercolors_depth_encoder']={'red_palette_z0':[1,0,0,255],'white_empty_alpha':0}
    write_json(root/'proof_template'/'SELFTEST_PROOF.json',{'schema':'Rain_Editor_Xtreme.SelfTestProof/4','created_utc':utc_stamp(),'pass':True,'results':results})
    print('SELFTEST 1.0 PASS: v181 + authoring matrix/crop/camera + alpha + dynamic capture hook + stage-order proof analyzer + 30-depth VWROOM4 contract')
    return 0
if __name__=='__main__': raise SystemExit(main())
