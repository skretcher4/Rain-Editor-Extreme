#!/usr/bin/env python3
import gzip,hashlib,json,re,struct,sys,zlib,time,math,os
from concurrent.futures import ThreadPoolExecutor

try:
    import numpy as np
except Exception:
    np=None
try:
    from PIL import Image
except Exception:
    Image=None
from pathlib import Path
from source_geometry import parse_geometry_line,crop_and_analyze,GeometryError
from image_lossless import write_rgba_png
CHUNK=128; DEPTH=30; CAP_W=1400; CAP_H=800; TILE=20; DRIZZLE_MARGIN_X=300; DRIZZLE_MARGIN_Y=200
CPU_WORKERS=max(2,min(32,os.cpu_count() or 4))

def die(msg): print('ERRO:',msg,file=sys.stderr); raise SystemExit(2)

def _read_png_stdlib(path):
    data=Path(path).read_bytes()
    if data[:8]!=b'\x89PNG\r\n\x1a\n': die(f'PNG invalido: {path}')
    p=8; idat=[]; w=h=ct=bd=inter=None
    while p<len(data):
        n=struct.unpack('>I',data[p:p+4])[0]; typ=data[p+4:p+8]; chunk=data[p+8:p+8+n]; p+=12+n
        if typ==b'IHDR': w,h,bd,ct,comp,filt,inter=struct.unpack('>IIBBBBB',chunk)
        elif typ==b'IDAT': idat.append(chunk)
        elif typ==b'IEND': break
    if bd!=8 or inter!=0: die(f'PNG precisa 8-bit nao-interlaced: {path}')
    channels={0:1,2:3,4:2,6:4}.get(ct)
    if not channels: die(f'PNG color type {ct} nao suportado: {path}')
    raw=zlib.decompress(b''.join(idat)); stride=w*channels; out=bytearray(w*h*channels); src=0; prev=bytearray(stride)
    for y in range(h):
        ft=raw[src]; src+=1; row=bytearray(raw[src:src+stride]); src+=stride; bpp=channels
        if ft==0: pass
        elif ft==1:
            for x in range(bpp,stride): row[x]=(row[x]+row[x-bpp])&255
        elif ft==2:
            for x in range(stride): row[x]=(row[x]+prev[x])&255
        elif ft==3:
            for x in range(stride):
                a=row[x-bpp] if x>=bpp else 0; b=prev[x]
                row[x]=(row[x]+((a+b)//2))&255
        elif ft==4:
            for x in range(stride):
                a=row[x-bpp] if x>=bpp else 0; b=prev[x]; c=prev[x-bpp] if x>=bpp else 0
                pp=a+b-c; pa=abs(pp-a); pb=abs(pp-b); pc=abs(pp-c); pr=a if pa<=pb and pa<=pc else (b if pb<=pc else c)
                row[x]=(row[x]+pr)&255
        else: die(f'Filtro PNG desconhecido {ft}: {path}')
        out[y*stride:(y+1)*stride]=row; prev=row
    rgba=bytearray(w*h*4)
    for i in range(w*h):
        if ct==6: rgba[i*4:i*4+4]=out[i*4:i*4+4]
        elif ct==2: rgba[i*4:i*4+4]=bytes((out[i*3],out[i*3+1],out[i*3+2],255))
        elif ct==0: v=out[i]; rgba[i*4:i*4+4]=bytes((v,v,v,255))
        elif ct==4: v,a=out[i*2:i*2+2]; rgba[i*4:i*4+4]=bytes((v,v,v,a))
    return w,h,rgba

def read_png(path):
    """Fast PNG loader when Pillow is available; exact stdlib fallback otherwise."""
    if Image is not None:
        with Image.open(path) as im:
            im=im.convert('RGBA')
            w,h=im.size
            return w,h,bytearray(im.tobytes())
    return _read_png_stdlib(path)

def _extract_balanced_list_after_key(text,key):
    """Extract one balanced Lingo list following #key: from a single property-list line."""
    m=re.search(re.escape(key)+r'\s*:\s*',text,re.I)
    if not m: return None
    start=text.find('[',m.end())
    if start<0: return None
    depth=0; quote=None; esc=False
    for i in range(start,len(text)):
        ch=text[i]
        if quote is not None:
            if esc: esc=False
            elif ch=='\\': esc=True
            elif ch==quote: quote=None
            continue
        if ch in ('"',"'"):
            quote=ch; continue
        if ch=='[': depth+=1
        elif ch==']':
            depth-=1
            if depth==0: return text[start:i+1]
            if depth<0: break
    die(f'Lista {key} sem fechamento balanceado na linha oficial')

_LINGO_NUMBER_RE=r'[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?'

def _runtime_camera_y(editor_y,ct,cb,room_height_tiles):
    # Drizzle/authoring camera points live in editor/image space (Y grows DOWN).
    # Rain World room.cameraPositions / VoxelWorld world space grows UP.
    # Convert the coordinate axis, but DO NOT reverse the camera list or camera IDs.
    # This keeps logical camera 1 bound to Drizzle camera 1 while placing it at
    # the correct world-space screen origin. For one-screen rooms this reduces to
    # the previously proven camera Y (e.g. HI_S05 -> -70).
    room_h_px = room_height_tiles * TILE
    return room_h_px - CAP_H - (editor_y - ct*TILE)

def _camera_list_from_official_line(camera_line,cl,ct,cb,rh):
    """Parse cameras exactly where editor renderer toolchain do: vanilla level line 7.

    Verified authoring source VanillaFileFormat.LoadRaw parses levelData[6] as a Lingo
    PropertyList and reads its `cameras` LinearList. Drizzle loadLevel.ls likewise
    assigns gCameraProps = value(l2.line[7]). Do not scan arbitrary #cameras keys.
    """
    camlist=_extract_balanced_list_after_key(camera_line,'#cameras')
    if camlist is None: return []
    rx=re.compile(r'point\(\s*('+_LINGO_NUMBER_RE+r')\s*,\s*('+_LINGO_NUMBER_RE+r')\s*\)',re.I)
    cams=[]
    for xs,ys in rx.findall(camlist):
        # editor serializes cam.Position * 20f, therefore valid files may contain
        # decimal Lingo numbers even when the resulting pixel origin is integral.
        exf=float(xs); eyf=float(ys)
        ex=int(round(exf)); ey=int(round(eyf))
        cams.append({'runtime_x':ex-cl*TILE,'runtime_y':_runtime_camera_y(ey,ct,cb,rh),
                     'editor_x':ex,'editor_y':ey,
                     'serialized_editor_x':exf,'serialized_editor_y':eyf})
    return cams

def select_camera_candidate(source,count):
    cams=source.get('cameras') or []
    return cams if len(cams)==count else None

def parse_source(txt):
    text=Path(txt).read_text(encoding='utf-8-sig',errors='replace')
    # Python splitlines understands CR-only files. That matters because official
    # editor intentionally serializes vanilla levels with "\\r" separators.
    lines=text.splitlines()
    if len(lines)<6: die('TXT nao parece fonte editor: menos de 6 linhas vanilla')

    # Match verified authoring source LoadRaw: levelData[5] is the level-properties line.
    settings=lines[5]
    m=re.search(r'#size\s*:\s*point\(\s*(-?\d+)\s*,\s*(-?\d+)\s*\).*?#extraTiles\s*:\s*\[\s*(-?\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*\]',settings,re.I|re.S)
    if not m: die('Nao consegui ler #size/#extraTiles da linha 6 oficial do editor')
    sw,sh,cl,ct,cr,cb=map(int,m.groups()); rw=sw-cl-cr; rh=sh-ct-cb
    if rw<=0 or rh<=0: die(f'crop editor invalido: source={sw}x{sh} extras={cl,ct,cr,cb}')

    if len(lines)>=7:
        cams=_camera_list_from_official_line(lines[6],cl,ct,cb,rh)
    else:
        cams=[]

    if not cams:
        # Exact Drizzle loadLevel.ls fallback when line 7 is absent/void:
        # point(size.x*10,size.y*10) - point(35*20,20*20)
        ex=sw*10-35*TILE; ey=sh*10-20*TILE
        cams=[{'runtime_x':ex-cl*TILE,'runtime_y':_runtime_camera_y(ey,ct,cb,rh),
               'editor_x':ex,'editor_y':ey,
               'serialized_editor_x':float(ex),'serialized_editor_y':float(ey)}]
        camera_source='drizzle-line7-void-fallback'
    else:
        camera_source='official-vanilla-line7'

    return {'source_width_tiles':sw,'source_height_tiles':sh,'crop':[cl,ct,cr,cb],
            'room_width_tiles':rw,'room_height_tiles':rh,'cameras':cams,
            'camera_candidates':[cams],'camera_source':camera_source}

def load_capture(cdir):
    c=Path(cdir); mp=c/'capture_manifest.json'
    if not mp.exists(): die('capture_manifest.json ausente')
    m=json.loads(mp.read_text(encoding='utf-8'))
    if m.get('pipeline_verified') is not True: die('pipeline_verified != true')
    if m.get('semantic_stage')!='source-finalize-projected-depth-plus-projected-aux-per-z-plus-finished-rendercolors': die('capture stage invalido')
    cams=m.get('camera_captures') or []
    if m.get('schema')!='Rain_Editor_Xtreme.CaptureManifest/6' or not cams or m.get('camera_count')!=len(cams): die('capture multi-camera invalida')
    for ci,cam in enumerate(cams):
        if len(cam.get('layers') or [])!=30: die(f'camera {ci} sem 30 layers')
        of=(cam.get('official_final') or {}).get('file')
        fog=(cam.get('official_fog') or {}).get('file')
        lut=(cam.get('official_fog_lut') or {}).get('file')
        osh=(cam.get('official_shadow') or {}).get('file')
        proj=cam.get('projected_depths') or []
        if not of or not (c/of).exists(): die(f'camera {ci} sem official_final')
        if not fog or not (c/fog).exists(): die(f'camera {ci} sem official_fog')
        if not lut or not (c/lut).exists(): die(f'camera {ci} sem official_fog_lut')
        if not osh or not (c/osh).exists(): die(f'camera {ci} sem official_shadow')
        if len(proj)!=30 or any(int(x.get('z',-1))!=z or not (c/x.get('file','')).exists() for z,x in enumerate(proj)): die(f'camera {ci} sem 30 projected depths')
        paux=cam.get('projected_aux') or {}
        for kind in ('shadow','gradient_a','gradient_b','decal'):
            arr=paux.get(kind) or []
            if len(arr)!=30 or any(int(x.get('z',-1))!=z or not (c/x.get('file','')).exists() for z,x in enumerate(arr)):
                die(f'camera {ci} sem 30 projected aux {kind}')
    return c,m,cams


def _stitch_rgba(cdir,relfile,source,ox,oy,W,H,extra_margin=0):
    iw,ih,p=read_png(cdir/relfile)
    expected=(2000+extra_margin*2,1200+extra_margin*2)
    if (iw,ih)!=expected: die(f'Drizzle buffer {relfile} != {expected[0]}x{expected[1]}')
    dst=bytearray(W*H*4)
    for ci,cam in enumerate(source['cameras']):
        # Drizzle shadow buffers are deliberately 150 px larger on every side.
        # renderLightStart.ls creates layerNsh as (2000+300)x(1200+300), and
        # finalize.ls addresses it using the same +150 lightmargin. Therefore the
        # camera crop is identical to the normal layer crop after adding this margin.
        sx0=extra_margin+DRIZZLE_MARGIN_X+cam['editor_x']; sy0=extra_margin+DRIZZLE_MARGIN_Y+cam['editor_y']; dx=cam['runtime_x']-ox; dy=cam['runtime_y']-oy
        if sx0<0 or sy0<0 or sx0+CAP_W>iw or sy0+CAP_H>ih: die(f'camera crop fora do canvas Drizzle: editor=({sx0},{sy0}), canvas={iw}x{ih}')
        for iy in range(CAP_H):
            ay=dy+(CAP_H-1-iy)
            if ay<0 or ay>=H: continue
            si=((sy0+iy)*iw+sx0)*4; di=(ay*W+dx)*4
            if ci==0: dst[di:di+CAP_W*4]=p[si:si+CAP_W*4]
            else:
                for ix in range(CAP_W):
                    sp=si+ix*4; dp=di+ix*4
                    if p[sp+3]: dst[dp:dp+4]=p[sp:sp+4]
    return dst

# Exact symbolic-color -> LevelTexture byte mapping ported from pinned
# pkhead/Drizzle LingoSource/renderColors.ls. We apply it per depth slice before
# VoxelWorld projection so Z remains recoverable instead of flattening 30 layers.
def _rendercolors_classify(r,g,b):
    pal=2; eff=0; dark=0
    cases={
      (255,0,0):(1,0,0),(0,255,0):(2,0,0),(0,0,255):(3,0,0),
      (255,0,255):(2,1,0),(0,255,255):(2,2,0),
      (255,150,255):(3,1,0),(150,255,255):(3,2,0),
      (150,0,0):(1,0,1),(0,150,0):(2,0,1),(0,0,150):(3,0,1),
      (150,0,150):(1,1,0),(0,150,150):(1,2,0)}
    if (r,g,b) in cases: pal,eff,dark=cases[(r,g,b)]
    if g==255 and b==150: pal,eff=1,3
    return pal,eff,dark

def _encode_drizzle_slice_py(raw,shadow,ga,gb,dc,z):
    out=bytearray(len(raw)); decal_colors={}; next_decal=1
    for i in range(0,len(raw),4):
        r,g,b,a=raw[i],raw[i+1],raw[i+2],raw[i+3]
        if a==0 or (r==255 and g==255 and b==255):
            out[i:i+4]=bytes((255,255,255,0)); continue
        if 7<g<11:
            out[i:i+4]=bytes((r,g,b,255)); continue
        if (r,g,b)==(0,11,0):
            out[i:i+4]=bytes((10,0,0,255)); continue
        pal,eff,dark=_rendercolors_classify(r,g,b)
        rr=((pal-1)*30)+(z+1)
        if shadow[i]!=0 or shadow[i+1]!=0 or shadow[i+2]!=0: rr+=90
        green=eff+(dark*16); blue=0
        if eff==3: blue=r
        elif eff==1: blue=255-ga[i]
        elif eff==2: blue=255-gb[i]
        else:
            dr,dg,db,da=dc[i],dc[i+1],dc[i+2],dc[i+3]
            if da and (dr,dg,db)!=(255,255,255):
                key=(dr,dg,db)
                idx=decal_colors.get(key)
                if idx is None and next_decal<255:
                    idx=next_decal; decal_colors[key]=idx; next_decal+=1
                if idx:
                    green+=8; blue=256-idx
        out[i:i+4]=bytes((max(0,min(255,rr)),green&255,blue&255,255))
    return out

def _encode_drizzle_slice(raw,shadow,ga,gb,dc,z):
    """Vectorized port of the same pinned renderColors mapping; no semantic changes."""
    if np is None:
        return _encode_drizzle_slice_py(raw,shadow,ga,gb,dc,z)
    r=np.frombuffer(raw,dtype=np.uint8).reshape(-1,4)
    sh=np.frombuffer(shadow,dtype=np.uint8).reshape(-1,4)
    a=np.frombuffer(ga,dtype=np.uint8).reshape(-1,4)
    b=np.frombuffer(gb,dtype=np.uint8).reshape(-1,4)
    d=np.frombuffer(dc,dtype=np.uint8).reshape(-1,4)
    out=np.empty_like(r); out[:,0:3]=255; out[:,3]=0
    rgb=r[:,:3]
    valid=(r[:,3]!=0) & ~np.all(rgb==255,axis=1)
    special=valid & (r[:,1]>7) & (r[:,1]<11)
    out[special,:3]=rgb[special]; out[special,3]=255
    marker=valid & (r[:,0]==0) & (r[:,1]==11) & (r[:,2]==0)
    out[marker]=np.array([10,0,0,255],dtype=np.uint8)
    work=valid & ~special & ~marker
    pal=np.full(r.shape[0],2,dtype=np.int16)
    eff=np.zeros(r.shape[0],dtype=np.int16)
    dark=np.zeros(r.shape[0],dtype=np.int16)
    cases=[
      ((255,0,0),(1,0,0)),((0,255,0),(2,0,0)),((0,0,255),(3,0,0)),
      ((255,0,255),(2,1,0)),((0,255,255),(2,2,0)),
      ((255,150,255),(3,1,0)),((150,255,255),(3,2,0)),
      ((150,0,0),(1,0,1)),((0,150,0),(2,0,1)),((0,0,150),(3,0,1)),
      ((150,0,150),(1,1,0)),((0,150,150),(1,2,0))]
    for col,(pv,ev,dv) in cases:
        m=work & np.all(rgb==col,axis=1); pal[m]=pv; eff[m]=ev; dark[m]=dv
    m=work & (r[:,1]==255) & (r[:,2]==150); pal[m]=1; eff[m]=3
    rr=((pal-1)*30)+(z+1)
    rr += (np.any(sh[:,:3]!=0,axis=1)*90).astype(np.int16)
    green=eff+(dark*16); blue=np.zeros(r.shape[0],dtype=np.int16)
    m=work & (eff==3); blue[m]=r[m,0]
    m=work & (eff==1); blue[m]=255-a[m,0]
    m=work & (eff==2); blue[m]=255-b[m,0]
    # Decal IDs depend on first-seen RGB order, so keep only this sparse path serial.
    mdec=work & (eff==0) & (d[:,3]!=0) & ~np.all(d[:,:3]==255,axis=1)
    decal_colors={}; next_decal=1
    for idx in np.flatnonzero(mdec):
        key=(int(d[idx,0]),int(d[idx,1]),int(d[idx,2]))
        did=decal_colors.get(key)
        if did is None and next_decal<255:
            did=next_decal; decal_colors[key]=did; next_decal+=1
        if did:
            green[idx]+=8; blue[idx]=256-did
    idx=np.flatnonzero(work)
    out[idx,0]=np.clip(rr[idx],0,255).astype(np.uint8)
    out[idx,1]=(green[idx]&255).astype(np.uint8)
    out[idx,2]=(blue[idx]&255).astype(np.uint8)
    out[idx,3]=255
    return bytearray(out.tobytes())

def _decoded_final_depth(red):
    """Decode the exact Drizzle/Rain World depth index from a renderColors red byte.

    Official renderColors writes:
      red = (palette-1)*30 + fgDepth
      red += 90 when shadow/light flag is set
    where fgDepth is 1..30. Therefore the exact Z is recoverable without
    reimplementing Drizzle's tile/finalize projection.
    """
    r=int(red)
    if r < 1 or r > 180:
        return -1
    if r > 90:
        r -= 90
    return (r-1) % 30


def _official_fog_depth_map(cdir, cap, ci):
    """Return exact fg depth Z for every official finalImage pixel.

    This is the same authority Drizzle renderColors uses: fogDptsL.getPos(
    DRFogImage.getPixel(...)). Capturing fogImage + the exact 30-entry fogDptsL
    removes the lossy red-byte reverse inference, including special pixels that
    renderColors intentionally leaves unencoded (green 8..10 / shortcut markers).
    """
    fogrel=(cap.get('official_fog') or {}).get('file')
    lutrel=(cap.get('official_fog_lut') or {}).get('file')
    fw,fh,fog=read_png(cdir/fogrel); lw,lh,lut=read_png(cdir/lutrel)
    if (fw,fh)!=(CAP_W,CAP_H): die(f'camera {ci} official_fog !=1400x800')
    if (lw,lh)!=(30,1): die(f'camera {ci} official_fog_lut !=30x1')
    # Lingo getPos is 1-based and returns the first exact color match. Preserve it.
    lookup={}
    for z in range(DEPTH):
        p=z*4; key=(lut[p],lut[p+1],lut[p+2])
        if key not in lookup: lookup[key]=z
    zmap=[-1]*(CAP_W*CAP_H); misses=0
    for q in range(CAP_W*CAP_H):
        p=q*4; key=(fog[p],fog[p+1],fog[p+2])
        z=lookup.get(key,-1); zmap[q]=z
        if z<0: misses+=1
    return zmap,misses,lookup


def _single_camera_fast_depths_np(cdir, source, meta):
    """Vectorized exact single-camera path.

    Single-camera has no overlap ownership problem, so the old nested Python
    1400*800*30 world-copy loops were unnecessary. Encode each projected Z in
    parallel, flip Y with NumPy, then apply finalImage/fog depth in vectorized masks.
    Also return the final visible-Z map so cutout does not decode fog a second time.
    """
    if np is None: return None
    caps=meta.get('camera_captures') or []
    if len(caps)!=1: return None
    cap=caps[0]
    cam={k:int(cap[k]) for k in ('runtime_x','runtime_y','editor_x','editor_y')}
    ox,oy=cam['runtime_x'],cam['runtime_y']; W,H=CAP_W,CAP_H
    shrel=(cap.get('official_shadow') or {}).get('file')
    sw,sh,shadow=read_png(cdir/shrel)
    if (sw,sh)!=(W,H): die('camera 0 official_shadow !=1400x800')
    zeros=bytearray(W*H*4); nodc=bytearray(W*H*4)
    rows=list(cap.get('projected_depths') or [])
    workers=max(2,min(12,os.cpu_count() or 4,DEPTH))
    def one(z):
        row=rows[z]; iw,ih,raw=read_png(cdir/row['file'])
        if (iw,ih)!=(W,H): die(f'camera 0 projected z={z} !=1400x800')
        enc=_encode_drizzle_slice(raw,shadow,zeros,zeros,nodc,z)
        a=np.frombuffer(enc,dtype=np.uint8).reshape(H,W,4)[::-1].copy()
        return z,a,int(np.count_nonzero(a[...,3]))
    depth_arr=[None]*DEPTH; proj_counts=[0]*DEPTH
    with ThreadPoolExecutor(max_workers=workers) as ex:
        for z,a,c in ex.map(one,range(DEPTH)):
            depth_arr[z]=a; proj_counts[z]=c

    # Final color + fog depth are read once and reused as the global visible-Z map.
    fw,fh,final=read_png(cdir/(cap.get('official_final') or {}).get('file'))
    gw,gh,fog=read_png(cdir/(cap.get('official_fog') or {}).get('file'))
    lw,lh,lut=read_png(cdir/(cap.get('official_fog_lut') or {}).get('file'))
    if (fw,fh)!=(W,H) or (gw,gh)!=(W,H) or (lw,lh)!=(DEPTH,1): die('single-camera final/fog/LUT dimensions invalid')
    fa=np.frombuffer(final,dtype=np.uint8).reshape(H,W,4)
    ga=np.frombuffer(fog,dtype=np.uint8).reshape(H,W,4)
    la=np.frombuffer(lut,dtype=np.uint8).reshape(DEPTH,4)
    fkey=(ga[...,0].astype(np.uint32)<<16)|(ga[...,1].astype(np.uint32)<<8)|ga[...,2].astype(np.uint32)
    zmap=np.full((H,W),-1,dtype=np.int16)
    seen=set()
    for z in range(DEPTH):
        key=(int(la[z,0])<<16)|(int(la[z,1])<<8)|int(la[z,2])
        if key in seen: continue
        seen.add(key); zmap[fkey==key]=z
    valid=(fa[...,3]!=0)&~((fa[...,0]==255)&(fa[...,1]==255)&(fa[...,2]==255))
    miss=valid&(zmap<0)
    red_fallbacks=int(np.count_nonzero(miss))
    if red_fallbacks:
        rr=fa[...,0].astype(np.int16); base=np.where(rr>90,rr-90,rr)
        rz=np.where((base>=1)&(base<=90),(base-1)%30,-1).astype(np.int16)
        zmap[miss]=rz[miss]
    zworld=zmap[::-1].copy(); fworld=fa[::-1].copy(); validworld=valid[::-1]
    pc=[0]*DEPTH
    for z in range(DEPTH):
        mask=validworld&(zworld==z)
        n=int(np.count_nonzero(mask)); pc[z]=n
        if n:
            depth_arr[z][mask]=fworld[mask]
            depth_arr[z][mask,3]=255
    depth=[bytearray(a.tobytes()) for a in depth_arr]
    counts=[int(np.count_nonzero(a[...,3])) for a in depth_arr]
    known=int(np.count_nonzero(zworld>=0))
    vis_stats={'known_pixels':known,'per_camera':[{'camera_index':0,'valid_final_depth_samples':int(np.count_nonzero(valid)),'mapped_samples':known,'fog_lut_misses':red_fallbacks}],
               'multi_camera_inverse_depthPnt':False,'rgb_from_finalImage':False,
               'authority':'official Drizzle final foreground occlusion depth = fogImage + fogDptsL; finalImage used only to reject white/empty pixels; RGB never copied'}
    stats={'camera_count':1,'atlas_origin':[ox,oy],'atlas_size':[W,H],'per_depth_pixels':counts,
           'per_camera':[{'camera_index':0,'runtime_origin':[ox,oy],'pixels_per_depth':pc,'official_fog_lut_unmatched_pixels':red_fallbacks,'red_depth_fallback_pixels':red_fallbacks}],
           'overlap_policy':'single camera direct','depth_authority':'visible owner Z = exact Drizzle fogImage + fogDptsL; hidden coverage = exact projected per-Z layers',
           'projected_pre_occlusion':[{'camera_index':0,'pixels_per_depth':proj_counts,'source':'exact source finalize.depthPnt projected layer before finalImage occlusion'}]}
    return ox,oy,W,H,depth,stats,zworld.reshape(-1),vis_stats


def _stitch_official_final_depths(cdir, source, meta):
    """Stitch every official Drizzle camera into one world-space VWROOM atlas.

    Camera origins come only from the authoring TXT #cameras contract parsed by
    parse_source. No CameraScroll offsets are baked here: runtime CameraScroll
    remains free to move continuously in the same Rain World world coordinates.
    """
    caps=meta.get('camera_captures') or []
    cams=[]
    for i,cc in enumerate(caps):
        if cc.get('camera_index')!=i: die('camera capture order mismatch')
        try:
            cams.append({k:int(cc[k]) for k in ('runtime_x','runtime_y','editor_x','editor_y')})
        except Exception:
            die(f'camera {i} sem posicao oficial no capture manifest')
    if not cams: die('capture manifest sem cameras')
    # Cross-check against a TXT #cameras candidate only when one matches the exact
    # camera count proven by Drizzle. The capture manifest remains the single binding
    # authority so capture and pack cannot choose different serialized occurrences.
    sc=select_camera_candidate(source,len(cams))
    if sc is not None:
        for i,(a,b) in enumerate(zip(cams,sc)):
            for k in ('runtime_x','runtime_y','editor_x','editor_y'):
                if int(a[k])!=int(b[k]): die(f'camera {i} {k} capture != source TXT selected candidate')
    ox=min(int(c['runtime_x']) for c in cams); oy=min(int(c['runtime_y']) for c in cams)
    ex=max(int(c['runtime_x'])+CAP_W for c in cams); ey=max(int(c['runtime_y'])+CAP_H for c in cams)
    W=ex-ox; H=ey-oy
    if W<=0 or H<=0: die('atlas multi-camera invalido')
    depth=[bytearray(W*H*4) for _ in range(DEPTH)]
    # Owner map resolves official camera overlap deterministically by nearest camera center.
    owner=[1<<60]*(W*H); counts=[0]*DEPTH; percam=[]
    projected_stats=[]
    # 1.0.31: preserve EVERY official depth contribution before finalImage occlusion.
    # The renderer itself performed depthPnt projection; Python only converts the
    # symbolic Drizzle colors to the same LevelTexture byte contract. This prevents
    # hidden curved props/tile detail from falling back to tile-sized structural faces.
    for ci,(cap,cam) in enumerate(zip(caps,cams)):
        dx=int(cam['runtime_x'])-ox; dy=int(cam['runtime_y'])-oy
        ccx=int(cam['runtime_x'])+CAP_W//2; ccy=int(cam['runtime_y'])+CAP_H//2
        shrel=(cap.get('official_shadow') or {}).get('file'); sw,sh,shadow=read_png(cdir/shrel)
        if (sw,sh)!=(CAP_W,CAP_H): die(f'camera {ci} official_shadow !=1400x800')
        zeros=bytearray(CAP_W*CAP_H*4); nodc=bytearray(CAP_W*CAP_H*4)
        proj_counts=[0]*DEPTH
        for z,row in enumerate(cap.get('projected_depths') or []):
            iw,ih,raw=read_png(cdir/row['file'])
            if (iw,ih)!=(CAP_W,CAP_H): die(f'camera {ci} projected z={z} !=1400x800')
            enc=_encode_drizzle_slice(raw,shadow,zeros,zeros,nodc,z)
            for sy in range(CAP_H):
                ay=dy+(CAP_H-1-sy); wy=oy+ay
                if ay<0 or ay>=H: continue
                for x in range(CAP_W):
                    sp=(sy*CAP_W+x)*4; a=enc[sp+3]
                    if a==0: continue
                    ax=dx+x
                    if ax<0 or ax>=W: continue
                    wx=ox+ax; q=ay*W+ax; score=(wx-ccx)*(wx-ccx)+(wy-ccy)*(wy-ccy)
                    if score>owner[q]: continue
                    if score<owner[q]:
                        pp=q*4
                        for zz in range(DEPTH):
                            if depth[zz][pp+3]: depth[zz][pp:pp+4]=b'\x00\x00\x00\x00'
                        owner[q]=score
                    pp=q*4; depth[z][pp:pp+4]=enc[sp:sp+4]; proj_counts[z]+=1
        projected_stats.append({'camera_index':ci,'pixels_per_depth':proj_counts,'source':'exact source finalize.depthPnt projected layer before finalImage occlusion'})

    # Exact visible finalImage now overrides the matching Z color, while hidden
    # projected Z contributions remain available for parallax/ray exposure.
    for ci,(cap,cam) in enumerate(zip(caps,cams)):
        rel=(cap.get('official_final') or {}).get('file'); iw,ih,p=read_png(cdir/rel)
        if (iw,ih)!=(CAP_W,CAP_H): die(f'camera {ci} finalImage !=1400x800')
        zmap,fog_misses,_lut=_official_fog_depth_map(cdir,cap,ci)
        dx=int(cam['runtime_x'])-ox; dy=int(cam['runtime_y'])-oy
        ccx=int(cam['runtime_x'])+CAP_W//2; ccy=int(cam['runtime_y'])+CAP_H//2
        pc=[0]*DEPTH; red_fallbacks=0
        for sy in range(CAP_H):
            ay=dy+(CAP_H-1-sy); wy=oy+ay
            if ay<0 or ay>=H: continue
            for x in range(CAP_W):
                sp=(sy*CAP_W+x)*4; r,g,b,a=p[sp],p[sp+1],p[sp+2],p[sp+3]
                if a==0 or (r==255 and g==255 and b==255): continue
                ax=dx+x
                if ax<0 or ax>=W: continue
                # Use Drizzle's own foreground-depth authority. Red-byte decoding is
                # only a defensive fallback for an impossible LUT miss; never default to Z0.
                z=zmap[sy*CAP_W+x]
                if z<0:
                    z=_decoded_final_depth(r); red_fallbacks+=1
                if z<0: continue
                wx=ox+ax; q=ay*W+ax; score=(wx-ccx)*(wx-ccx)+(wy-ccy)*(wy-ccy)
                if score>owner[q]: continue
                # If a nearer camera owns this world pixel, clear any previous Z pixel.
                if score<owner[q]:
                    for zz in range(DEPTH):
                        pp=q*4
                        if depth[zz][pp+3]: depth[zz][pp:pp+4]=b'\x00\x00\x00\x00'
                    owner[q]=score
                pp=q*4; depth[z][pp:pp+4]=bytes((r,g,b,255)); pc[z]+=1
        percam.append({'camera_index':ci,'runtime_origin':[cam['runtime_x'],cam['runtime_y']],'pixels_per_depth':pc,'official_fog_lut_unmatched_pixels':fog_misses,'red_depth_fallback_pixels':red_fallbacks})
    # Recount after overlap ownership resolution.
    for z in range(DEPTH): counts[z]=sum(1 for a in depth[z][3::4] if a)
    stats={'camera_count':len(cams),'atlas_origin':[ox,oy],'atlas_size':[W,H],'per_depth_pixels':counts,'per_camera':percam,'overlap_policy':'nearest official authoring camera center in world XY','depth_authority':'visible owner Z = exact Drizzle fogImage + fogDptsL; hidden coverage = exact source finalize.depthPnt projected per-Z layers before finalImage occlusion','projected_pre_occlusion':projected_stats }
    print('OFFICIAL MULTI-CAMERA FOG-DEPTH DEMUX:',len(cams),'camera(s) -> atlas',W,'x',H,'origin',ox,oy,flush=True)
    return ox,oy,W,H,depth,stats


def _build_full_room_camera_independent_surface(depth, full_W, full_H):
    """Build VWROOM surface fallback ONLY from the already stitched full-room 30Z atlas.

    1.0.44 contract: absolutely no official_final / fog camera viewport pixels are
    allowed into the final surface plane. That path reintroduced the exact camera
    seams FULL ROOM was designed to eliminate. For each XY, choose the front-most
    valid encoded Drizzle pixel already present in the camera-independent 30Z world
    atlas. The pixel is copied byte-for-byte, so its encoded red depth remains its
    original Z authority. This plane is fallback metadata only and creates no
    occupancy.
    """
    if len(depth) != DEPTH:
        die('FULL ROOM camera-independent surface: depth count invalido')
    dst=bytearray(full_W*full_H*4)
    valid_per_z=[0]*DEPTH
    unique=0
    # Z0 is the front-most logical Drizzle slice in the existing runtime contract.
    # Exact 30Z remains primary; this just supplies a camera-independent plane-1
    # fallback for native misses.
    for q in range(full_W*full_H):
        p=q*4
        for z in range(DEPTH):
            d=depth[z]
            r,g,b,a=d[p],d[p+1],d[p+2],d[p+3]
            if a==0 or r==0 or r==255 or r<1 or r>180:
                continue
            dst[p:p+4]=d[p:p+4]
            valid_per_z[z]+=1
            unique+=1
            break
    return dst,{
        'unique_pixels':unique,
        'per_selected_z':valid_per_z,
        'camera_finalimage_samples':0,
        'camera_owner_policy':'DISABLED',
        'authority':'camera-independent stitched full-room Drizzle 30Z only; front-most valid exact-Z per XY; fallback plane only; no occupancy'
    }

def _drizzle_raw_window_origin(cam):
    """Exact pinned LevelRenderer.RenderCore.cs RenderSetupCamera tile origin.

    Raw layer0..29 buffers are 100x60 tiles and are drawn in this local frame.
    Recovering this origin lets us undo the authored-camera translation BEFORE
    finalImage/depthPnt and place pixels once in full room/source coordinates.
    """
    ex=float(cam.get('serialized_editor_x',cam['editor_x']))
    ey=float(cam.get('serialized_editor_y',cam['editor_y']))
    # Pinned Drizzle: (camera/20 - .49999).integer, then += (-15,-10).
    # Authored camera coordinates are non-negative editor/source coordinates;
    # int() therefore matches Lingo integer truncation for this contract.
    return int(ex/20.0 - 0.49999)-15, int(ey/20.0 - 0.49999)-10


def _crop_shadow_to_raw(shadow):
    """2300x1500 layerNsh -> center 2000x1200 matching raw layer coordinates."""
    if len(shadow)!=(2300*1500*4): die('shadow raw size inesperado')
    out=bytearray(2000*1200*4)
    row=2000*4
    for y in range(1200):
        si=((y+150)*2300+150)*4; di=y*row
        out[di:di+row]=shadow[si:si+row]
    return out


def _stitch_full_room_world_depths(cdir, source, meta):
    """1.0.38 camera-independent FULL ROOM visual atlas.

    Important distinction: Drizzle still executes its official camera render passes
    because the pinned renderer allocates 100x60 working buffers.  Those passes are
    used ONLY as overlapping sampling windows.  We consume the PRE-FINALIZE raw
    layer/gradient/decal/shadow buffers, undo gRenderCameraTilePos, and compose one
    source-room canvas.  finalImage, depthPnt projection, camera viewport crops and
    camera overlap seams are not inputs to the final VWROOM visual atlas.
    """
    caps=meta.get('camera_captures') or []
    if not caps: die('FULL ROOM: capture sem janelas Drizzle')
    sw=int(source['source_width_tiles'])*TILE; sh=int(source['source_height_tiles'])*TILE
    if sw<=0 or sh<=0: die('FULL ROOM: source size invalido')
    depth=[bytearray(sw*sh*4) for _ in range(DEPTH)]
    # One ownership score per source pixel. Camera windows overlap heavily; choose
    # the sample whose RAW 2000x1200 center is nearest, not whose 1400x800 final
    # viewport is nearest. This removes final-camera cut lines entirely.
    # 1.0.45: ownership is PER DEPTH, never shared across all 30 Z.
    # A camera/window that wins one Z must never erase a prop/tile contribution
    # living at another Z on the same XY. Store only the winning camera index per
    # Z/XY; previous score is recomputed from that camera center when needed.
    owner_z=[bytearray([255])*(sw*sh) for _ in range(DEPTH)]
    windows=[]
    # Parse source camera candidate only to recover exact serialized floats when
    # available. It is NOT used to size or crop the output room.
    src_cams=select_camera_candidate(source,len(caps)) or source.get('cameras') or []
    if len(src_cams)!=len(caps):
        # capture manifest remains enough for integer editor positions.
        src_cams=[]
    for ci,cap in enumerate(caps):
        cam=dict(cap)
        if src_cams:
            cam.update(src_cams[ci])
        tx,ty=_drizzle_raw_window_origin(cam); x0=tx*TILE; y0=ty*TILE
        windows.append({'camera_index':ci,'source_origin':[x0,y0],'tile_origin':[tx,ty],
                        'source_rect':[x0,y0,x0+2000,y0+1200]})
    # Coverage is a hard contract: every source-room pixel must be inside at least
    # one raw Drizzle window. If authored cameras leave a hole, fail closed rather
    # than silently reintroducing a camera seam/fallback.
    covered=bytearray(sw*sh)
    for w in windows:
        x0,y0,xe,ye=w['source_rect']
        xa=max(0,x0); xb=min(sw,xe); ya=max(0,y0); yb=min(sh,ye)
        if xa>=xb or ya>=yb: continue
        for y in range(ya,yb): covered[y*sw+xa:y*sw+xb]=b'\x01'*(xb-xa)
    missing=covered.count(0)
    if missing:
        die(f'FULL ROOM coverage incompleta: {missing} source pixels fora das janelas raw Drizzle; recuso voltar a finalImage/camera stitching')

    perwin=[]
    for ci,(cap,w) in enumerate(zip(caps,windows)):
        x0,y0=w['source_origin']; cx=x0+1000; cy=y0+600
        counts=[0]*DEPTH
        aux=cap.get('rendercolors_aux') or {}
        def _load_encode_z(z):
            lr=(cap.get('layers') or [])[z]
            rw,rh,raw=read_png(cdir/lr)
            if (rw,rh)!=(2000,1200): die(f'FULL ROOM window {ci} layer {z} !=2000x1200')
            def auxrow(kind):
                arr=aux.get(kind) or []
                if len(arr)!=DEPTH: die(f'FULL ROOM window {ci} aux {kind} !=30')
                aw,ah,buf=read_png(cdir/arr[z]['file']); return aw,ah,buf
            aw,ah,shadow=auxrow('shadow')
            if (aw,ah)!=(2300,1500): die('FULL ROOM shadow !=2300x1500')
            shadow=_crop_shadow_to_raw(shadow)
            gaw,gah,ga=auxrow('gradient_a'); gbw,gbh,gb=auxrow('gradient_b'); dcw,dch,dc=auxrow('decal')
            if (gaw,gah)!=(2000,1200) or (gbw,gbh)!=(2000,1200) or (dcw,dch)!=(2000,1200):
                die('FULL ROOM aux raw canvas mismatch')
            return z,_encode_drizzle_slice(raw,shadow,ga,gb,dc,z)
        # PNG decode + renderColors encode are independent per Z and release the GIL
        # heavily through Pillow/zlib/numpy. Load/encode all 30 depths concurrently.
        with ThreadPoolExecutor(max_workers=CPU_WORKERS) as ex:
            encoded=list(ex.map(_load_encode_z,range(DEPTH)))
        for z,enc in encoded:
            # Ownership is independent per exact Z. Composition remains deterministic.
            for ly in range(1200):
                sy=y0+ly
                if sy<0 or sy>=sh: continue
                rowbase=ly*2000
                for lx in range(2000):
                    sx=x0+lx
                    if sx<0 or sx>=sw: continue
                    sp=(rowbase+lx)*4
                    if enc[sp+3]==0: continue
                    q=sy*sw+sx
                    score=(sx-cx)*(sx-cx)+(sy-cy)*(sy-cy)
                    prev_ci=owner_z[z][q]
                    if prev_ci!=255:
                        pcx=windows[prev_ci]['source_origin'][0]+1000
                        pcy=windows[prev_ci]['source_origin'][1]+600
                        prev_score=(sx-pcx)*(sx-pcx)+(sy-pcy)*(sy-pcy)
                        if score>prev_score: continue
                    pp=q*4
                    depth[z][pp:pp+4]=enc[sp:sp+4]
                    owner_z[z][q]=ci
                    counts[z]+=1
        perwin.append({'window_index':ci,'source_origin':w['source_origin'],'pixels_per_depth':counts})

    # Convert source top-down canvas to Rain World world coordinates. Preserve
    # ALL editor extra tiles so scrolling beyond room bounds has real pixels too.
    cl,ct,cr,cb=source['crop']
    world_origin_x=-int(cl)*TILE
    world_origin_y=-int(cb)*TILE
    def _flip_count(z):
        src=depth[z]; dst=bytearray(sw*sh*4); rowbytes=sw*4
        for sy in range(sh):
            dy=sh-1-sy
            dst[dy*rowbytes:(dy+1)*rowbytes]=src[sy*rowbytes:(sy+1)*rowbytes]
        return z,dst,sum(1 for a in dst[3::4] if a)
    with ThreadPoolExecutor(max_workers=CPU_WORKERS) as ex:
        flipped=list(ex.map(_flip_count,range(DEPTH)))
    flipped.sort(key=lambda x:x[0]); out=[x[1] for x in flipped]; counts=[x[2] for x in flipped]
    stats={'mode':'FULL_ROOM_WORLD_SPACE_V2_PREFINALIZE_RAW','camera_independent_output':True,
           'uses_finalImage':False,'uses_depthPnt_projected_camera_planes':False,
           'source_canvas':[sw,sh],'atlas_origin':[world_origin_x,world_origin_y],
           'atlas_size':[sw,sh],'raw_drizzle_windows':windows,'per_window':perwin,
           'coverage_missing_pixels':missing,'per_depth_pixels':counts,
           'authority':'true pre-finalize raw Drizzle layer/gradient/decal/shadow buffers captured before finalize mutation, de-camera translated into one complete source-room atlas; authored camera final viewports are never stitched; overlap ownership is exact-Z-local and can never erase another depth'}
    print('FULL ROOM WORLD-SPACE PASS:',sw,'x',sh,'origin',world_origin_x,world_origin_y,
          'rawWindows=',len(windows),'cameraViewportStitch=OFF',flush=True)
    return world_origin_x,world_origin_y,sw,sh,out,stats



def _depthpnt_scale(z):
    """Exact pinned Drizzle spelrelaterat.ls depthPnt denominator.

    Drizzle: (p-center) / ((10 + dpt*0.025)*0.1) + center,
    with dpt=z-5 in ordinary room rendering.  Therefore inverseDepthPnt
    multiplies the projected displacement by this exact scale.
    """
    return (10.0 + (float(z)-5.0)*0.025)*0.1


def _inverse_depthpnt_xy(px,py,z):
    sc=_depthpnt_scale(z); cx=700.0; cy=800.0/3.0
    return cx+(float(px)-cx)*sc, cy+(float(py)-cy)*sc


def _effective_multicamera_origins(caps, phase_corr=None, apply_horizontal_phase=True):
    """1.0.68: symmetric minor-axis lock for full-room camera composition.

    Horizontal rooms already lock tiny authored Y drift.  True vertical rooms now
    apply the exact symmetric rule to X: if authored X span <= 40 px, all camera
    captures use minX while their Y remains continuous.
    """
    authored=[(float(c['runtime_x']),float(c['runtime_y'])) for c in caps]
    if not authored:
        return [], {'vertical_scroll':False,'authored_x_span':0.0,'authored_y_span':0.0,'minor_axis_lock':'none','locked_x_value':None,'locked_y_value':None}
    minx=min(x for x,_ in authored); maxx=max(x for x,_ in authored)
    miny=min(y for _,y in authored); maxy=max(y for _,y in authored)
    xspan=maxx-minx; yspan=maxy-miny; vertical=yspan>40.0
    phase_corr=phase_corr or [0]*len(authored)
    if vertical:
        lock_x=xspan<=40.0
        eff=[(minx if lock_x else x, y+phase_corr[i]) for i,(x,y) in enumerate(authored)]
        lock='x=minX' if lock_x else 'none'
    else:
        # 1.0.76: mirror the vertical-room minor-axis policy. Horizontal rooms
        # scroll on X, so small authored Y drift belongs to the capture layout, not
        # to the continuous gameplay viewport. Lock the minor axis to minY exactly
        # like vertical rooms lock minor X. This restores the pre-offset behavior.
        lock_y=yspan<=40.0
        eff=[]
        for i,(x,y) in enumerate(authored):
            base_y=(miny if lock_y else y)
            # 1.0.76: after the symmetric minor-axis lock, preserve only a
            # measured residual capture raster phase. This is NOT an authored
            # camera offset and does not change the 800px atlas bounds.
            hp=float(caps[i].get('_horizontal_capture_phase_y',0.0)) if apply_horizontal_phase else 0.0
            eff.append((x, base_y+hp))
        lock='y=minY+measuredCapturePhase' if (lock_y and apply_horizontal_phase and any(abs(float(c.get('_horizontal_capture_phase_y',0.0)))>1e-6 for c in caps)) else ('y=minY' if lock_y else 'none')
    return eff, {'vertical_scroll':vertical,'authored_x_span':xspan,'authored_y_span':yspan,'minor_axis_lock':lock,
                 'locked_x_value':(minx if vertical and xspan<=40.0 else None),'locked_y_value':(miny if (not vertical and yspan<=40.0) else None)}



def _estimate_vertical_camera_phase(cdir,caps,authored):
    """Estimate only residual integer Y phase between authored vertical cameras.

    Uses projected Z=5 because Drizzle depthPnt scale is exactly 1.0 there, so any
    remaining +/- pixel disagreement in the overlap is capture/stitch phase, not
    parallax.  Returns per-camera cumulative integer Y corrections.
    """
    if np is None or len(caps)<2:
        return [0]*len(caps), []
    order=sorted(range(len(caps)), key=lambda i:(authored[i][1],authored[i][0]))
    corr=[0]*len(caps); diagnostics=[]
    zref=5
    def load(ci):
        rows=caps[ci].get('projected_depths') or []
        if len(rows)<=zref: return None
        w,h,raw=read_png(cdir/rows[zref]['file'])
        if (w,h)!=(CAP_W,CAP_H): return None
        a=np.frombuffer(raw,dtype=np.uint8).reshape(CAP_H,CAP_W,4)
        return a
    cache={}
    for oi in range(1,len(order)):
        ia,ib=order[oi-1],order[oi]
        ax,ay=authored[ia]; bx,by=authored[ib]
        # Only adjacent vertical screens. Horizontal/mixed pairs are untouched.
        if abs(by-ay)<=40.0: continue
        A=cache.setdefault(ia,load(ia)); B=cache.setdefault(ib,load(ib))
        if A is None or B is None: continue
        baseA=int(round(ay))+corr[ia]; baseB=int(round(by))+corr[ib]
        best=None; candrows=[]
        for delta in (-2,-1,0,1,2):
            testB=baseB+delta
            left=max(int(round(ax)),int(round(bx))); right=min(int(round(ax))+CAP_W,int(round(bx))+CAP_W)
            bottom=max(baseA,testB); top=min(baseA+CAP_H,testB+CAP_H)
            if right-left<64 or top-bottom<4: continue
            # sample world pixels in overlap, map back to top-down source rows.
            wx=np.arange(left,right,dtype=np.int32)
            wy=np.arange(bottom,top,dtype=np.int32)
            # Limit cost but preserve whole overlap shape.
            if wx.size>700: wx=wx[::2]
            X,Y=np.meshgrid(wx,wy)
            axx=X-int(round(ax)); ayy=(CAP_H-1)-(Y-baseA)
            bxx=X-int(round(bx)); byy=(CAP_H-1)-(Y-testB)
            good=(axx>=0)&(axx<CAP_W)&(ayy>=0)&(ayy<CAP_H)&(bxx>=0)&(bxx<CAP_W)&(byy>=0)&(byy<CAP_H)
            if not np.any(good): continue
            pa=A[ayy[good],axx[good]]; pb=B[byy[good],bxx[good]]
            ma=pa[:,3]>0; mb=pb[:,3]>0
            union=ma|mb
            if np.count_nonzero(union)<128: continue
            xor=np.count_nonzero(ma^mb)/float(np.count_nonzero(union))
            both=ma&mb
            if np.count_nonzero(both)>64:
                rgb=np.mean(np.abs(pa[both,:3].astype(np.int16)-pb[both,:3].astype(np.int16)))/255.0
            else: rgb=1.0
            score=xor*4.0+rgb
            candrows.append((delta,score,float(xor),float(rgb),int(np.count_nonzero(union))))
            if best is None or score<best[1]: best=(delta,score)
        chosen=0 if best is None else int(best[0])
        # Require a real improvement over zero before moving an authored camera.
        zero=next((r for r in candrows if r[0]==0),None)
        chosenrow=next((r for r in candrows if r[0]==chosen),None)
        if zero is None or chosenrow is None or chosen==0 or chosenrow[1] >= zero[1]*0.985:
            chosen=0
        corr[ib]=corr[ia]+chosen
        diagnostics.append({'pair':[ia,ib],'authored_dy':by-ay,'candidate_scores':candrows,'chosen_delta':chosen,'cumulative_upper':corr[ib]})
    return corr,diagnostics

def _estimate_horizontal_capture_y_phase(cdir,caps,authored):
    """1.0.76: measure residual *raster* Y phase between horizontal captures.

    Horizontal rooms lock the authored minor-axis Y to one gameplay viewport.
    However, two independently rendered 1400x800 captures can still disagree by
    one/few raster rows in their real X overlap.  At projected Z=5 Drizzle's
    depthPnt scale is exactly 1.0, so we can measure that residual directly,
    without introducing a magic room/display offset.

    Returned values are per-camera Y composition phases in pixels.  They are
    applied to projected capture content only; atlas bounds remain the locked
    800px horizontal viewport.
    """
    if np is None or len(caps)<2:
        return [0]*len(caps), []
    order=sorted(range(len(caps)), key=lambda i:(authored[i][0],authored[i][1]))
    corr=[0]*len(caps); diagnostics=[]; zref=5
    def load(ci):
        rows=caps[ci].get('projected_depths') or []
        if len(rows)<=zref: return None
        w,h,raw=read_png(cdir/rows[zref]['file'])
        if (w,h)!=(CAP_W,CAP_H): return None
        return np.frombuffer(raw,dtype=np.uint8).reshape(CAP_H,CAP_W,4)
    cache={}
    for oi in range(1,len(order)):
        ia,ib=order[oi-1],order[oi]
        ax,ay=authored[ia]; bx,by=authored[ib]
        # Horizontal adjacent cameras only, with a real overlap to prove phase.
        if abs(bx-ax)<=40.0 or abs(bx-ax)<abs(by-ay): continue
        left=max(int(round(ax)),int(round(bx)))
        right=min(int(round(ax))+CAP_W,int(round(bx))+CAP_W)
        if right-left < 64: continue
        A=cache.setdefault(ia,load(ia)); B=cache.setdefault(ib,load(ib))
        if A is None or B is None: continue
        xa=np.arange(left,right,dtype=np.int32)-int(round(ax))
        xb=np.arange(left,right,dtype=np.int32)-int(round(bx))
        if xa.size>500:
            xa=xa[::2]; xb=xb[::2]
        # Sample most rows but skip fragile extreme borders.
        ra=np.arange(8,CAP_H-8,2,dtype=np.int32)
        best=None; candidates=[]
        inherited=int(corr[ia])
        # Residual should be tiny, but search wide enough to diagnose old 9px drift.
        for delta in range(-16,17):
            rb=ra + delta
            valid=(rb>=0)&(rb<CAP_H)
            if not np.any(valid): continue
            raa=ra[valid]; rbb=rb[valid]
            PA=A[raa[:,None],xa[None,:]]
            PB=B[rbb[:,None],xb[None,:]]
            ma=PA[...,3]>0; mb=PB[...,3]>0
            union=ma|mb; n=int(np.count_nonzero(union))
            if n<512: continue
            xor=float(np.count_nonzero(ma^mb))/float(n)
            both=ma&mb
            nb=int(np.count_nonzero(both))
            if nb>256:
                rgb=float(np.mean(np.abs(PA[...,:3][both].astype(np.int16)-PB[...,:3][both].astype(np.int16)))/255.0)
            else: rgb=1.0
            score=xor*4.0+rgb
            candidates.append((delta,score,xor,rgb,n))
            if best is None or score<best[1]: best=(delta,score)
        chosen=0 if best is None else int(best[0])
        zero=next((r for r in candidates if r[0]==0),None)
        chosenrow=next((r for r in candidates if r[0]==chosen),None)
        # Do not move a camera unless overlap evidence beats zero clearly.
        if zero is None or chosenrow is None or chosen==0 or chosenrow[1] >= zero[1]*0.985:
            chosen=0
        corr[ib]=inherited+chosen
        diagnostics.append({'pair':[ia,ib],'authored_dy':by-ay,'real_x_overlap':right-left,
                            'candidate_scores':candidates,'chosen_delta':chosen,
                            'cumulative_right_camera_y_phase':corr[ib]})
    return corr,diagnostics

def _stitch_full_room_projected_world_depths(cdir, source, meta):
    """1.0.59 camera-rectangle full-room reconstruction.

    Use the same spatial model as continuous-camera mods: first derive one global
    rectangle from the camera positions, then place every Drizzle camera into that
    rectangle.  The 30 exact projected Z sheets remain the visual authority.

    1.0.76 correction: use the same symmetric minor-axis policy as vertical rooms.
    Horizontal rooms lock small authored Y drift to minY; vertical rooms lock small
    authored X drift to minX. Major-axis camera placement remains continuous.

    No finalImage stitching, no pre-finalize raw appearance, no overscan, no seam
    painting.  Projected pixels are inverse-depthPnt mapped directly into the single
    effective camera rectangle.
    """
    caps=meta.get('camera_captures') or []
    if len(caps)<2: die('CAMERA RECT FULL ROOM requer >=2 cameras')
    if np is None: die('CAMERA RECT FULL ROOM requer numpy (ensure_fast_deps instala automaticamente)')

    authored=[]
    for ci,cap in enumerate(caps):
        try: authored.append((float(cap['runtime_x']),float(cap['runtime_y'])))
        except Exception: die(f'camera {ci} sem runtime origin')
    min_auth_y=min(y for _,y in authored); max_auth_y=max(y for _,y in authored)
    authored_y_span=max_auth_y-min_auth_y
    vertical_scroll=authored_y_span>40.0
    phase_corr,phase_diag=(_estimate_vertical_camera_phase(cdir,caps,authored) if vertical_scroll else ([0]*len(caps),[]))
    horizontal_phase,horizontal_phase_diag=(_estimate_horizontal_capture_y_phase(cdir,caps,authored) if not vertical_scroll else ([0]*len(caps),[]))
    for ci,ph in enumerate(horizontal_phase):
        caps[ci]['_horizontal_capture_phase_y']=int(ph)
    # Bounds use only the symmetric authored minor-axis lock. Measured horizontal
    # raster phase aligns capture CONTENT but must never inflate the 800px atlas.
    base_effective,_base_axis_policy=_effective_multicamera_origins(caps,phase_corr,apply_horizontal_phase=False)
    effective,axis_policy=_effective_multicamera_origins(caps,phase_corr,apply_horizontal_phase=True)

    import math
    ox=int(math.floor(min(x for x,_ in base_effective)))
    oy=int(math.floor(min(y for _,y in base_effective)))
    right=int(math.ceil(max(x+CAP_W for x,_ in base_effective)))
    top=int(math.ceil(max(y+CAP_H for _,y in base_effective)))
    W=right-ox; H=top-oy
    if W<=0 or H<=0: die('CAMERA RECT FULL ROOM bounds invalidos')

    out=[bytearray(W*H*4) for _ in range(DEPTH)]
    owner=[np.full(W*H,-32768,dtype=np.int16) for _ in range(DEPTH)]
    percam=[]; roundtrip_max=0.0; total_written=[0]*DEPTH

    for z in range(DEPTH):
        sc=_depthpnt_scale(z); cx=700.0; cy=800.0/3.0
        for x,y in ((0.0,0.0),(700.0,800.0/3.0),(1399.0,799.0),(123.25,654.75)):
            dx=cx+(x-cx)/sc; dy=cy+(y-cy)/sc
            rx,ry=_inverse_depthpnt_xy(dx,dy,z)
            roundtrip_max=max(roundtrip_max,abs(rx-x),abs(ry-y))
    if roundtrip_max>1e-6: die(f'depthPnt inverse roundtrip falhou: {roundtrip_max}')

    # 1.0.83 FAST HOT PATH: every exact Z owns a distinct output/owner array, so
    # all 30 depths of one camera can be decoded, renderColors-encoded, inverse-
    # projected and merged concurrently with no cross-Z races. Cameras remain
    # sequential so authored overlap ownership semantics are unchanged.
    z_workers=max(2,min(12,CPU_WORKERS,DEPTH))
    print('FULL ROOM Z WORKERS:',z_workers,flush=True)
    for ci,cap in enumerate(caps):
        authored_x,authored_y=authored[ci]
        camx,camy=effective[ci]
        paux=cap.get('projected_aux') or {}
        rows=cap.get('projected_depths') or []
        if len(rows)!=DEPTH: die(f'camera {ci} projected depth count !=30')

        def _process_projected_z(z):
            row=rows[z]
            iw,ih,raw=read_png(cdir/row['file'])
            if (iw,ih)!=(CAP_W,CAP_H): die(f'camera {ci} projected z={z} !=1400x800')
            auxbuf={}
            for kind in ('shadow','gradient_a','gradient_b','decal'):
                arrk=(paux.get(kind) or [])
                if len(arrk)!=DEPTH: die(f'camera {ci} projected aux {kind} !=30')
                ar=arrk[z]; aw,ah,ab=read_png(cdir/ar['file'])
                if (aw,ah)!=(CAP_W,CAP_H): die(f'camera {ci} projected aux {kind} z={z} !=1400x800')
                auxbuf[kind]=ab
            enc=_encode_drizzle_slice(raw,auxbuf['shadow'],auxbuf['gradient_a'],auxbuf['gradient_b'],auxbuf['decal'],z)
            arr=np.frombuffer(enc,dtype=np.uint8).reshape(CAP_H,CAP_W,4)
            yy,xx=np.nonzero(arr[:,:,3])
            if xx.size:
                sc=_depthpnt_scale(z); cx=700.0; cy=800.0/3.0
                ux=cx+(xx.astype(np.float64)-cx)*sc
                uy_top=cy+(yy.astype(np.float64)-cy)*sc
                uy_bottom=(CAP_H-1)-uy_top
                fx=(camx+ux)-float(ox); fy=(camy+uy_bottom)-float(oy)
                x0=np.floor(fx).astype(np.int32); y0=np.floor(fy).astype(np.int32)
                fracx=fx-x0; fracy=fy-y0
                srcflat=arr[yy,xx]
                margin=np.minimum.reduce((xx,CAP_W-1-xx,yy,CAP_H-1-yy)).astype(np.int16)
                own=owner[z]
                dst=np.frombuffer(out[z],dtype=np.uint8).reshape(-1,4)
                for ddx,ddy,wgt in ((0,0,(1-fracx)*(1-fracy)),(1,0,fracx*(1-fracy)),(0,1,(1-fracx)*fracy),(1,1,fracx*fracy)):
                    dx=x0+ddx; dy=y0+ddy
                    good=(wgt>0.05)&(dx>=0)&(dx<W)&(dy>=0)&(dy<H)
                    if not np.any(good): continue
                    q=(dy[good].astype(np.int64)*W+dx[good].astype(np.int64))
                    m=margin[good]; pix=srcflat[good]
                    order=np.lexsort((m,q)); qs=q[order]; ms=m[order]; ps=pix[order]
                    last=np.r_[qs[1:]!=qs[:-1],True]
                    qs=qs[last]; ms=ms[last]; ps=ps[last]
                    take=ms>=own[qs]
                    if not np.any(take): continue
                    qs=qs[take]; ms=ms[take]; ps=ps[take]
                    dst[qs]=ps; own[qs]=ms

                hphase=int(round(horizontal_phase[ci])) if (not vertical_scroll) else 0
                if hphase>0:
                    _bx,_by=base_effective[ci]
                    fy_guard=(_by+uy_bottom)-float(oy)
                    gy0=np.floor(fy_guard).astype(np.int32)
                    gfx=(camx+ux)-float(ox)
                    gx0=np.floor(gfx).astype(np.int32)
                    gfracx=gfx-gx0; gfracy=fy_guard-gy0
                    for gdx,gdy,gw in ((0,0,(1-gfracx)*(1-gfracy)),(1,0,gfracx*(1-gfracy)),(0,1,(1-gfracx)*gfracy),(1,1,gfracx*gfracy)):
                        gx=gx0+gdx; gy=gy0+gdy
                        ggood=(gw>0.05)&(gx>=0)&(gx<W)&(gy>=0)&(gy<min(H,hphase))
                        if not np.any(ggood): continue
                        gq=(gy[ggood].astype(np.int64)*W+gx[ggood].astype(np.int64))
                        gp=srcflat[ggood]
                        gord=np.argsort(gq,kind='stable'); gq=gq[gord]; gp=gp[gord]
                        glast=np.r_[gq[1:]!=gq[:-1],True]; gq=gq[glast]; gp=gp[glast]
                        holes=own[gq]<0
                        if not np.any(holes): continue
                        gq=gq[holes]; gp=gp[holes]
                        dst[gq]=gp; own[gq]=0
            return z,int(np.count_nonzero(owner[z]>=0))

        with ThreadPoolExecutor(max_workers=z_workers) as ex:
            results=list(ex.map(_process_projected_z,range(DEPTH)))
        pc=[0]*DEPTH
        for z,count in results: pc[z]=count
        percam.append({'camera_index':ci,
                       'authored_runtime_origin':[authored_x,authored_y],
                       'effective_runtime_origin':[camx,camy],
                       'canonical_pixels_after_camera':pc})

    for z in range(DEPTH):
        total_written[z]=int(np.count_nonzero(np.frombuffer(out[z],dtype=np.uint8).reshape(-1,4)[:,3]))
    stats={'mode':'FULL_ROOM_CAMERA_RECT_RUNTIME_PATH_V1_HORIZONTAL_BOTTOM_EDGE_GUARD_PARALLEL_Z','camera_independent_output':True,
           'uses_prefinalize_raw_as_final_appearance':False,'uses_finalImage_as_input':False,'vertical_phase_corrections':phase_corr,'vertical_phase_diagnostics':phase_diag,'horizontal_capture_y_phase':horizontal_phase,'horizontal_capture_y_phase_diagnostics':horizontal_phase_diag,
           'uses_exact_source_depthPnt_projected_planes':True,'uses_projected_aux_per_z':True,
           'inverse_depthPnt':'exact algebraic inverse of pinned spelrelaterat.ls depthPnt; dpt=z-5; center=(700,800/3)',
           'inverse_roundtrip_max_error':roundtrip_max,'atlas_origin':[ox,oy],'atlas_size':[W,H],
           'camera_rectangle':'min effective camera position .. max effective camera position + 1400x800',
           'authored_y_span':authored_y_span,'vertical_scroll':vertical_scroll,'authored_x_span':axis_policy['authored_x_span'],
           'minor_axis_lock':axis_policy['minor_axis_lock'],'vertical_x_lock_value':axis_policy['locked_x_value'],
           'horizontal_y_lock_applied':(not vertical_scroll and axis_policy['locked_y_value'] is not None),'horizontal_y_lock_value':axis_policy['locked_y_value'],
           'per_camera':percam,'per_depth_pixels':total_written,
           'camera_overlap_policy':'per-Z only; furthest from official projected viewport edge wins; never clears another Z',
           'authority':'official Drizzle finalize.depthPnt projected per-Z layer+shadow+gradientA+gradientB+decal; exact inverse depthPnt into one continuous camera rectangle with symmetric minor-axis lock; no raw/finalImage stitching'}
    print('FULL ROOM CAMERA-RECT 1.0.83 PARALLEL-Z PASS:',W,'x',H,'origin',ox,oy,
          'cameras=',len(caps),'authoredXSpan=',axis_policy['authored_x_span'],'authoredYSpan=',authored_y_span,'vertical=',vertical_scroll,
          'minorAxisLock=',axis_policy['minor_axis_lock'],'lockedY=',axis_policy['locked_y_value'],
          'horizontalCaptureYPhase=',horizontal_phase,'rawAppearance=OFF finalImageStitch=OFF seamRepair=NARROW inverseDepthPnt=EXACT',flush=True)
    return ox,oy,W,H,out,stats

def _apply_official_full_room_effect_metadata(cdir, source, meta, ox, oy, W, H, depth):
    """1.0.48: restore Drizzle renderColors post-finalize effect metadata.

    The 1.0.46 projected full-room path correctly reconstructs appearance from
    per-Z projected layers, but renderColors adds the grime/rainbow flag (green
    bit 2, value 4) only after finalImage/fog analysis.  Oil/grime/related
    LevelColor branches depend on that flag.  Import ONLY this metadata bit from
    the official camera finalImage, assign it to the exact fog-authoritative Z,
    inverse-project that sample back to canonical room world XY, and merge it
    into an already-authored exact-Z pixel.  RGB/depth/alpha appearance is never
    copied from finalImage, so camera viewports cannot become visual authority.
    """
    if np is None:
        return {'applied':0,'candidate_samples':0,'policy':'numpy unavailable; metadata merge skipped'}
    caps=meta.get('camera_captures') or []
    effective,_axis_policy=_effective_multicamera_origins(caps) if len(caps)>1 else ([(float(c['runtime_x']),float(c['runtime_y'])) for c in caps],{})
    owner=[np.full(W*H,-32768,dtype=np.int16) for _ in range(DEPTH)]
    applied=0; candidates=0; percam=[]
    dsts=[np.frombuffer(d,dtype=np.uint8).reshape(-1,4) for d in depth]
    for ci,cap in enumerate(caps):
        try: camx,camy=effective[ci]
        except Exception: continue
        frel=(cap.get('official_final') or {}).get('file')
        if not frel: continue
        fw,fh,final=read_png(cdir/frel)
        if (fw,fh)!=(CAP_W,CAP_H): continue
        zmap,misses,_=_official_fog_depth_map(cdir,cap,ci)
        fin=np.frombuffer(final,dtype=np.uint8).reshape(CAP_H,CAP_W,4)
        zm=np.asarray(zmap,dtype=np.int16).reshape(CAP_H,CAP_W)
        # renderColors' grime/rainbow marker is +4 in green.  Preserve all other
        # per-Z metadata from the projected encoder; never import camera RGB.
        mask=(fin[:,:,3]!=0) & ((fin[:,:,1].astype(np.int16)&4)!=0) & (zm>=0) & (zm<DEPTH)
        yy,xx=np.nonzero(mask)
        candidates += int(xx.size)
        cam_applied=0
        if xx.size:
            zs=zm[yy,xx].astype(np.int16)
            # Exact inverse depthPnt differs per Z; process 30 small groups.
            for z in range(DEPTH):
                sel=(zs==z)
                if not np.any(sel): continue
                sx=xx[sel]; sy=yy[sel]
                sc=_depthpnt_scale(z); cx=700.0; cy=800.0/3.0
                ux=cx+(sx.astype(np.float64)-cx)*sc
                uy_top=cy+(sy.astype(np.float64)-cy)*sc
                uy_bottom=(CAP_H-1)-uy_top
                fx=(camx+ux)-float(ox); fy=(camy+uy_bottom)-float(oy)
                dx=np.rint(fx).astype(np.int32); dy=np.rint(fy).astype(np.int32)
                good=(dx>=0)&(dx<W)&(dy>=0)&(dy<H)
                if not np.any(good): continue
                dx=dx[good]; dy=dy[good]; sx2=sx[good]; sy2=sy[good]
                q=(dy.astype(np.int64)*W+dx.astype(np.int64))
                margin=np.minimum.reduce((sx2,CAP_W-1-sx2,sy2,CAP_H-1-sy2)).astype(np.int16)
                # best official viewport sample for each canonical world pixel/Z
                order=np.lexsort((margin,q)); qs=q[order]; ms=margin[order]
                last=np.r_[qs[1:]!=qs[:-1],True]; qs=qs[last]; ms=ms[last]
                own=owner[z]; take=ms>=own[qs]
                if not np.any(take): continue
                qs=qs[take]; ms=ms[take]
                dst=dsts[z]
                authored=dst[qs,3]!=0
                if not np.any(authored): continue
                qs=qs[authored]; ms=ms[authored]
                before=(dst[qs,1]&4)!=0
                dst[qs,1] = (dst[qs,1] | np.uint8(4)).astype(np.uint8)
                own[qs]=ms
                n=int(np.count_nonzero(~before)); applied+=n; cam_applied+=n
        percam.append({'camera_index':ci,'candidates':int(np.count_nonzero(mask)),'applied_new_bits':cam_applied})
    return {'applied':applied,'candidate_samples':candidates,'per_camera':percam,
            'imported_green_mask':4,'rgb_from_finalImage':False,'depth_from_finalImage':False,
            'authority':'official Drizzle renderColors grime/rainbow metadata only; fogDptsL exact Z + inverseDepthPnt world mapping; merges only onto existing projected exact-Z pixels'}



def _build_official_visible_depth_world_map(cdir, source, meta, ox, oy, W, H, multi_camera):
    """1.0.49 Drizzle-final occlusion authority for visual cutouts.

    finalImage itself is NOT used as appearance.  Drizzle's fogImage+fogDptsL
    tells us the exact foreground Z that survived all prop/tile masking at each
    final viewport pixel.  Map that Z back to the VWROOM coordinate system:
      * single camera legacy: direct 1400x800 viewport mapping
      * multi camera overhaul: inverse depthPnt per exact visible Z
    The returned int8 map stores -1 for unknown and 0..29 for the first
    Drizzle-visible Z.  build_volume may only SUBTRACT structural voxels that
    are in front of this authoritative Z; it never adds prop occupancy.
    """
    if np is None:
        return None, {'known_pixels':0,'policy':'numpy unavailable'}
    caps=meta.get('camera_captures') or []
    effective,_axis_policy=_effective_multicamera_origins(caps) if len(caps)>1 else ([(float(c['runtime_x']),float(c['runtime_y'])) for c in caps],{})
    vis=np.full(W*H,-1,dtype=np.int8)
    own=np.full(W*H,-32768,dtype=np.int16)
    percam=[]
    for ci,cap in enumerate(caps):
        try: camx,camy=effective[ci]
        except Exception: continue
        frel=(cap.get('official_final') or {}).get('file')
        if not frel: continue
        fw,fh,final=read_png(cdir/frel)
        if (fw,fh)!=(CAP_W,CAP_H): continue
        zmap,misses,_=_official_fog_depth_map(cdir,cap,ci)
        fin=np.frombuffer(final,dtype=np.uint8).reshape(CAP_H,CAP_W,4)
        zm=np.asarray(zmap,dtype=np.int16).reshape(CAP_H,CAP_W)
        # White is Drizzle empty/background and has no exact Z.  The important
        # authored cutouts in solid props expose a farther valid layer, which is
        # represented by a larger exact fg Z here.
        valid=(fin[:,:,3]!=0) & ~((fin[:,:,0]==255)&(fin[:,:,1]==255)&(fin[:,:,2]==255)) & (zm>=0)&(zm<DEPTH)
        yy,xx=np.nonzero(valid); wrote=0
        if xx.size:
            zs=zm[yy,xx].astype(np.int16)
            for z in range(DEPTH):
                sel=(zs==z)
                if not np.any(sel): continue
                sx=xx[sel]; sy=yy[sel]
                if multi_camera:
                    sc=_depthpnt_scale(z); cx=700.0; cy=800.0/3.0
                    ux=cx+(sx.astype(np.float64)-cx)*sc
                    uy_top=cy+(sy.astype(np.float64)-cy)*sc
                    uy_bottom=(CAP_H-1)-uy_top
                    fx=(camx+ux)-float(ox); fy=(camy+uy_bottom)-float(oy)
                    dx=np.rint(fx).astype(np.int32); dy=np.rint(fy).astype(np.int32)
                else:
                    dx=np.rint((camx-float(ox))+sx.astype(np.float64)).astype(np.int32)
                    dy=np.rint((camy-float(oy))+(CAP_H-1-sy).astype(np.float64)).astype(np.int32)
                good=(dx>=0)&(dx<W)&(dy>=0)&(dy<H)
                if not np.any(good): continue
                dx=dx[good]; dy=dy[good]; sx2=sx[good]; sy2=sy[good]
                q=(dy.astype(np.int64)*W+dx.astype(np.int64))
                margin=np.minimum.reduce((sx2,CAP_W-1-sx2,sy2,CAP_H-1-sy2)).astype(np.int16)
                order=np.lexsort((margin,q)); qs=q[order]; ms=margin[order]
                last=np.r_[qs[1:]!=qs[:-1],True]; qs=qs[last]; ms=ms[last]
                take=ms>=own[qs]
                if not np.any(take): continue
                qs=qs[take]; ms=ms[take]
                vis[qs]=np.int8(z); own[qs]=ms; wrote+=int(qs.size)
        percam.append({'camera_index':ci,'valid_final_depth_samples':int(xx.size),'mapped_samples':wrote,'fog_lut_misses':misses})
    known=int(np.count_nonzero(vis>=0))
    return vis, {'known_pixels':known,'per_camera':percam,'multi_camera_inverse_depthPnt':bool(multi_camera),
                 'rgb_from_finalImage':False,'authority':'official Drizzle final foreground occlusion depth = fogImage + fogDptsL; finalImage used only to reject white/empty pixels; RGB never copied'}

def stitch_depths(cdir,files,source,meta):
    # 1.0.45 split policy:
    # - exactly one authored camera: preserve the proven pre-full-room renderer path
    #   and its original 1400x800 camera alignment. Do NOT run the full-room
    #   de-camera atlas machinery on ordinary single-screen rooms.
    # - two or more authored cameras: use the camera-independent full-room raw
    #   world-space atlas. Camera viewports remain sampling windows only.
    cam_count=len(meta.get('camera_captures') or [])
    if cam_count==1:
        fast=_single_camera_fast_depths_np(cdir,source,meta)
        if fast is not None:
            ox,oy,W,H,depth,stats,fast_vis,fast_vis_stats=fast
            meta['_fast_single_visible_depth_map']=fast_vis
            meta['_fast_single_visible_depth_stats']=fast_vis_stats
            print('SINGLE CAMERA NUMPY FAST PATH:',W,'x',H,'origin',ox,oy,'workers=',max(2,min(12,os.cpu_count() or 4,DEPTH)),flush=True)
        else:
            ox,oy,W,H,depth,stats=_stitch_official_final_depths(cdir,source,meta)
        stats['mode']='SINGLE_CAMERA_LEGACY_PROJECTED'
        stats['camera_independent_output']=False
        print('SINGLE CAMERA LEGACY PASS:',W,'x',H,'origin',ox,oy,'fullRoom=OFF',flush=True)
    elif cam_count>1:
        ox,oy,W,H,depth,stats=_stitch_full_room_projected_world_depths(cdir,source,meta)
        effect_stats=_apply_official_full_room_effect_metadata(cdir,source,meta,ox,oy,W,H,depth)
        stats['official_post_render_effect_metadata']=effect_stats
        print('FULL ROOM DRIZZLE EFFECT METADATA PASS:',effect_stats,flush=True)
    else:
        die('capture sem cameras')
    if cam_count==1 and meta.get('_fast_single_visible_depth_map') is not None:
        vis_map=meta.pop('_fast_single_visible_depth_map'); vis_stats=meta.pop('_fast_single_visible_depth_stats')
        print('DRIZZLE FINAL OCCLUSION DEPTH CACHE REUSE: single-camera fog map reused',flush=True)
    else:
        vis_map,vis_stats=_build_official_visible_depth_world_map(cdir,source,meta,ox,oy,W,H,multi_camera=(cam_count>1))
    meta['_official_visible_depth_map']=vis_map
    meta['_official_visible_depth_stats']=vis_stats
    print('DRIZZLE FINAL OCCLUSION DEPTH PASS:',vis_stats,flush=True)
    meta['_official_final_demux_stats']=stats
    meta['_pack_mode']=stats.get('mode')
    return ox,oy,W,H,depth




def _retarget_encoded_rgba_to_z(px, z):
    """Retarget an already renderColors-compatible pixel to another exact Z.

    Keeps palette/shadow/effect/intensity bytes intact; only the encoded depth
    component in red is changed. Special non-depth markers are rejected.
    """
    r,g,b,a=map(int,px)
    if a==0 or r<1 or r>180:
        return None
    lit=90 if r>90 else 0
    rr=r-90 if lit else r
    pal=(rr-1)//30
    if pal<0 or pal>2:
        return None
    nr=pal*30+int(z)+1+lit
    if nr<1 or nr>180:
        return None
    return (nr,g,b,255)

def _visual_semantic_class_np(arr):
    """Class used only to prove that two neighboring Z pixels belong to
    compatible Drizzle renderColors material/effect semantics.
    """
    rr=arr[...,0].astype(np.int16)
    base=np.where(rr>90,rr-90,rr)
    pal=(base-1)//30
    return pal*256+arr[...,1].astype(np.int16)

def _nearest_3x3_candidate_np(src, valid):
    """Return a conservative nearest 3x3 visual candidate without wrapping."""
    h,w=valid.shape
    out=np.zeros_like(src)
    got=np.zeros((h,w),dtype=bool)
    # Center first, then axial, then diagonal.  Never wraps at image edges.
    for dx,dy in ((0,0),(-1,0),(1,0),(0,-1),(0,1),(-1,-1),(1,-1),(-1,1),(1,1)):
        ys=slice(max(0,-dy), min(h,h-dy)); yd=slice(max(0,dy), min(h,h+dy))
        xs=slice(max(0,-dx), min(w,w-dx)); xd=slice(max(0,dx), min(w,w+dx))
        sv=valid[ys,xs]; dg=got[yd,xd]
        take=(~dg)&sv
        if not take.any():
            continue
        dst=out[yd,xd]; ss=src[ys,xs]
        dst[take]=ss[take]; dg[take]=True
    return out,got

def bridge_projected_visual_gaps(depth,W,H):
    """Conservatively close INTERNAL 1-Z cracks in Drizzle projected visuals.

    Standard/variedStandard props are authored by Drizzle as repeated slices across
    consecutive layer depths. depthPnt projection can move a curved silhouette by a
    pixel between adjacent Z planes. A discrete voxel ray may then slip through a
    one-pixel/one-Z lattice crack from one view direction but not the opposite one.

    Fill only an EMPTY middle Z when BOTH z-1 and z+1 prove compatible visual
    material within one pixel. This cannot extend a prop beyond its first/last Z and
    never creates occupancy; it only makes the already-authored visual stack
    directionally conservative. Exact pixels always win.
    """
    if np is None:
        # Scalar fallback: same-XY proof only. Windows builds normally use numpy.
        fills=0
        for z in range(1,DEPTH-1):
            cur,pr,nx=depth[z],depth[z-1],depth[z+1]
            for p in range(0,len(cur),4):
                if cur[p+3]: continue
                a=(pr[p],pr[p+1],pr[p+2],pr[p+3]); b=(nx[p],nx[p+1],nx[p+2],nx[p+3])
                ra,ga,_,aa=a; rb,gb,_,ab=b
                if aa==0 or ab==0 or not (1<=ra<=180 and 1<=rb<=180): continue
                ba=ra-90 if ra>90 else ra; bb=rb-90 if rb>90 else rb
                if (ba-1)//30 != (bb-1)//30 or ga!=gb: continue
                q=_retarget_encoded_rgba_to_z(a,z)
                if q is not None: cur[p:p+4]=bytes(q); fills+=1
        return {'fills':fills,'radius_xy':0,'z_gap':1,'policy':'internal-only; both adjacent Z required; no occupancy'}
    arr=[np.frombuffer(d,dtype=np.uint8).reshape(H,W,4) for d in depth]
    fills=0
    for z in range(1,DEPTH-1):
        cur,pr,nx=arr[z],arr[z-1],arr[z+1]
        empty=cur[...,3]==0
        pv=(pr[...,3]!=0)&(pr[...,0]>=1)&(pr[...,0]<=180)
        nv=(nx[...,3]!=0)&(nx[...,0]>=1)&(nx[...,0]<=180)
        pc,pg=_nearest_3x3_candidate_np(pr,pv); nc,ng=_nearest_3x3_candidate_np(nx,nv)
        compat=empty&pg&ng&(_visual_semantic_class_np(pc)==_visual_semantic_class_np(nc))
        if not compat.any(): continue
        rr=pc[...,0].astype(np.int16); lit=np.where(rr>90,90,0); base=np.where(rr>90,rr-90,rr)
        pal=(base-1)//30; nr=(pal*30+z+1+lit).astype(np.int16)
        compat &= (nr>=1)&(nr<=180)
        n=int(compat.sum())
        if not n: continue
        cur[...,0][compat]=nr[compat].astype(np.uint8)
        cur[...,1][compat]=pc[...,1][compat]
        cur[...,2][compat]=pc[...,2][compat]
        cur[...,3][compat]=255
        fills+=n
    return {'fills':fills,'radius_xy':1,'z_gap':1,'policy':'internal-only; both adjacent Z required; matching palette/effect class; exact pixels never overwritten; no occupancy'}

def _encoded_pixel_to_voxel(r,g,b,a):
    if a==0 or r==0 or r==255 or r<1 or r>180:
        return 1
    rr=r-90 if r>90 else r
    palette=((rr-1)//30)+1
    gg=g
    if gg>=16: gg-=16
    if gg>=8: gg-=8
    effect=gg if 1<=gg<=3 else 0
    intensity=0 if effect==0 else max(0,min(15,round(b/255*15)))
    return (palette | (effect<<2) | (intensity<<4)) & 255

def _slope_pixel(code,px,py):
    # px/py are BOTTOM-LEFT local tile coordinates. Drizzle GLOBAL.md defines
    # 2=bottom-left, 3=bottom-right, 4=top-left, 5=top-right (FILLED side).
    # Important: the old exporter had 2<->3 and 4<->5 mirrored horizontally.
    # Drizzle levelRendering.ls confirms this by whitening the opposite triangular
    # half for each geometry code before writing the structural tile layer.
    if code==2: return py <= (TILE-1-px)           # filled bottom-left
    if code==3: return py <= px                    # filled bottom-right
    if code==4: return py >= px                    # filled top-left
    if code==5: return py >= (TILE-1-px)           # filled top-right
    return False

def build_volume(W,H,ox,oy,geometry,crop,depth,preserve_drizzle_cutouts=False,official_visible_depth=None):
    cl,ct,cr,cb=map(int,crop); sw=len(geometry); sh=len(geometry[0]); rw=sw-cl-cr; rh=sh-ct-cb
    stats={'body_voxels':0,'solid_pixels':0,'slope_pixels':0,'floor_pixels':0,'per_editor_layer':[0,0,0],'nearest_z_visual_fallback_voxels':0,'nearest_z_exact_texture_fills':0,'drizzle_transparent_cutout_pixels':[0,0,0],'drizzle_transparent_cutout_voxels':0}
    # Props/decals/ropes never enter occupancy; only authoring structural geometry does.
    # Build one 2D structural mask per editor layer. This is mathematically the same
    # occupancy policy as 1.0.15, but avoids ~13M Python put() calls on HI_S05.
    masks=[bytearray(W*H) for _ in range(3)]
    terr_masks=[{1:bytearray(W*H),2:bytearray(W*H),3:bytearray(W*H),4:bytearray(W*H),5:bytearray(W*H),6:bytearray(W*H)} for _ in range(3)]
    for rx in range(rw):
        for ry_top in range(rh):
            world_x=rx*TILE; world_y=(rh-1-ry_top)*TILE; ax0=world_x-ox; ay0=world_y-oy
            for layer in range(3):
                terrain,_features=geometry[cl+rx][ct+ry_top][layer]
                if terrain not in (1,2,3,4,5,6): continue
                mask=masks[layer]; tm=terr_masks[layer][terrain]
                for py in range(TILE):
                    ay=ay0+py
                    if ay<0 or ay>=H: continue
                    for px in range(TILE):
                        inside=terrain==1 or (terrain in (2,3,4,5) and _slope_pixel(terrain,px,py))
                        if terrain==6: inside=(py==TILE-1)
                        if not inside: continue
                        ax=ax0+px
                        if 0<=ax<W:
                            q=ay*W+ax; mask[q]=1; tm[q]=1

    # 1.0.49 GLOBAL Drizzle final-occlusion cutout authority.  This fixes
    # authored prop apertures where geometry remains Solid but the final Drizzle
    # render exposes a farther Z through the prop.  Do NOT infer transparency
    # from alpha alone.  fogImage+fogDptsL gives the exact first visible Z.
    # We preserve the 2D structural masks here and subtract per-Z later, so a
    # cutout can reveal a deeper portion of the SAME editor band as well as a
    # farther layer.  Works for single-camera legacy and multi-camera full-room.
    vis_arr=None
    if official_visible_depth is not None and np is not None:
        vis_arr=np.asarray(official_visible_depth,dtype=np.int16).reshape(-1)
        if vis_arr.size != W*H: die('official visible depth map tamanho invalido')
        stats['drizzle_final_occlusion_known_pixels']=int(np.count_nonzero(vis_arr>=0))
    else:
        stats['drizzle_final_occlusion_known_pixels']=0

    # Keep the old all-10-Z-empty proof only as a conservative secondary cutout
    # for multi-camera pixels that have no final foreground depth sample.  It is
    # not the primary transparency detector anymore.
    if preserve_drizzle_cutouts:
        for layer in range(3):
            mask=masks[layer]
            if np is not None:
                present=np.zeros(W*H,dtype=bool)
                for z in range(layer*10,layer*10+10):
                    present |= (np.frombuffer(depth[z],dtype=np.uint8).reshape(-1,4)[:,3]!=0)
                m=np.frombuffer(mask,dtype=np.uint8)
                unknown=(vis_arr is None) | (vis_arr<0) if vis_arr is not None else np.ones(W*H,dtype=bool)
                cutmask=(m!=0)&(~present)&unknown
                cut=int(cutmask.sum())
                if cut:
                    m[cutmask]=0
                    for t in (1,2,3,4,5,6): np.frombuffer(terr_masks[layer][t],dtype=np.uint8)[cutmask]=0
            else:
                cut=0
            stats['drizzle_transparent_cutout_pixels'][layer]=cut
            stats['drizzle_transparent_cutout_voxels']+=cut*10

    if np is None:
        volume=bytearray(W*H*DEPTH)
        def put_from_mask(layer,z):
            base=z*W*H; dep=depth[z]; mask=masks[layer]; band0=layer*10
            for q,v in enumerate(mask):
                if not v: continue
                p=q*4; val=_encoded_pixel_to_voxel(dep[p],dep[p+1],dep[p+2],dep[p+3])
                # _encoded_pixel_to_voxel returns 1 for empty/unencoded pixels. Search
                # nearest Z only when the source pixel is actually absent/invalid.
                r,g,b,a=dep[p],dep[p+1],dep[p+2],dep[p+3]
                valid=(a!=0 and r!=0 and r!=255 and 1<=r<=180)
                if not valid and not preserve_drizzle_cutouts:
                    for dist in range(1,10):
                        found=False
                        for nz in (z-dist,z+dist):
                            if nz<band0 or nz>=band0+10: continue
                            nd=depth[nz]; nr,ng,nb,na=nd[p],nd[p+1],nd[p+2],nd[p+3]
                            if na!=0 and nr!=0 and nr!=255 and 1<=nr<=180:
                                val=_encoded_pixel_to_voxel(nr,ng,nb,na); found=True
                                exact=_retarget_encoded_rgba_to_z((nr,ng,nb,na),z)
                                if exact is not None:
                                    dep[p:p+4]=bytes(exact)
                                    stats.setdefault('nearest_z_exact_texture_fills',0); stats['nearest_z_exact_texture_fills']+=1
                                stats.setdefault('nearest_z_visual_fallback_voxels',0); stats['nearest_z_visual_fallback_voxels']+=1
                                break
                        if found: break
                volume[base+q]=val
        for layer in range(3):
            count=sum(masks[layer]); stats['per_editor_layer'][layer]=count*10; stats['body_voxels']+=count*10
            for terrain in (1,): stats['solid_pixels']+=sum(terr_masks[layer][terrain])*10
            for terrain in (2,3,4,5): stats['slope_pixels']+=sum(terr_masks[layer][terrain])*10
            stats['floor_pixels']+=sum(terr_masks[layer][6])*10
            for z in range(layer*10,layer*10+10): put_from_mask(layer,z)
    else:
        plane=W*H; vol=np.zeros((DEPTH,plane),dtype=np.uint8)
        for layer in range(3):
            mask=np.frombuffer(masks[layer],dtype=np.uint8).astype(bool); count=int(mask.sum())
            stats['per_editor_layer'][layer]=count*10; stats['body_voxels']+=count*10
            stats['solid_pixels']+=int(np.frombuffer(terr_masks[layer][1],dtype=np.uint8).sum())*10
            stats['slope_pixels']+=sum(int(np.frombuffer(terr_masks[layer][t],dtype=np.uint8).sum()) for t in (2,3,4,5))*10
            stats['floor_pixels']+=int(np.frombuffer(terr_masks[layer][6],dtype=np.uint8).sum())*10
            idx=np.flatnonzero(mask)
            if idx.size==0: continue
            # Encode the whole 10-deep editor-layer band first. Some Drizzle tiles
            # (notably ramp/curved voxelStruct variants) intentionally leave a depth
            # slice empty while neighboring depths carry the same structural surface.
            # Previously those holes became voxel value 1 -> visually smooth/plain tile.
            # Fill ONLY missing structural voxel appearance from the nearest valid Z at
            # the same XY in the same editor-layer band; occupancy itself stays authoring geometry.
            band0=layer*10
            voxband=np.ones((10,idx.size),dtype=np.uint8)
            validband=np.zeros((10,idx.size),dtype=bool)
            for bz,z in enumerate(range(band0,band0+10)):
                pix=np.frombuffer(depth[z],dtype=np.uint8).reshape(-1,4)[idx]
                rr=pix[:,0].astype(np.int16); gg=pix[:,1].astype(np.int16); bb=pix[:,2].astype(np.int16); aa=pix[:,3]
                valid=(aa!=0)&(rr!=0)&(rr!=255)&(rr>=1)&(rr<=180)
                r2=np.where(rr>90,rr-90,rr)
                palette=((r2-1)//30)+1
                g2=gg.copy(); g2=np.where(g2>=16,g2-16,g2); g2=np.where(g2>=8,g2-8,g2)
                effect=np.where((g2>=1)&(g2<=3),g2,0)
                intensity=np.where(effect==0,0,np.clip(np.rint(bb/255.0*15),0,15)).astype(np.int16)
                enc=(palette | (effect<<2) | (intensity<<4)) & 255
                voxband[bz,valid]=enc[valid].astype(np.uint8)
                validband[bz]=valid
            # GLOBAL final-occlusion carve: if Drizzle says the first surviving
            # visible surface is deeper than this structural Z, this voxel would
            # incorrectly occlude an authored transparent aperture.
            if vis_arr is not None:
                vz=vis_arr[idx]
                for bz,z in enumerate(range(band0,band0+10)):
                    carve=(vz>=0)&(z < vz)
                    if carve.any():
                        voxband[bz,carve]=0
                        validband[bz,carve]=False
                        stats.setdefault('drizzle_final_occlusion_cutout_voxels',0)
                        stats['drizzle_final_occlusion_cutout_voxels']+=int(carve.sum())
            fallback_fills=0
            for bz in range(10):
                missing=~validband[bz]
                if vis_arr is not None:
                    vz=vis_arr[idx]
                    missing &= ~((vz>=0)&((band0+bz) < vz))
                if preserve_drizzle_cutouts:
                    # 1.0.69 FAR-BACKGROUND EXACT-ALPHA CUTOUT:
                    # In the multi-camera path voxband starts filled with value 1.
                    # Merely skipping nearest-Z fallback therefore did NOT preserve
                    # transparent exact-Z holes: the default value 1 still became a
                    # visible voxel and plugged apertures in deeper props (pipes,
                    # grates, etc.).  The foreground band (Z 0..9) already has the
                    # proven final-occlusion authority, so leave it untouched.
                    # For editor background bands 1/2 (Z 10..29), an absent exact
                    # Drizzle RGBA sample means no VISUAL voxel at that exact Z.
                    # This only subtracts visual volume; editor gameplay collision
                    # and structural masks are not modified.
                    if layer >= 1 and missing.any():
                        cut_count=int(missing.sum())
                        voxband[bz,missing]=0
                        stats.setdefault('far_background_exact_alpha_cutout_voxels',0)
                        stats['far_background_exact_alpha_cutout_voxels']+=cut_count
                    continue
                if not missing.any(): continue
                for dist in range(1,10):
                    if not missing.any(): break
                    for nz in (bz-dist,bz+dist):
                        if nz<0 or nz>=10: continue
                        take=missing & validband[nz]
                        if take.any():
                            voxband[bz,take]=voxband[nz,take]
                            # Do not leave the runtime to synthesize a flat EV() color.
                            # Copy the nearest exact Drizzle appearance into the missing
                            # structural Z and retarget only its encoded red depth byte.
                            dstpix=np.frombuffer(depth[band0+bz],dtype=np.uint8).reshape(-1,4)[idx]
                            srcpix=np.frombuffer(depth[band0+nz],dtype=np.uint8).reshape(-1,4)[idx]
                            sr=srcpix[:,0].astype(np.int16); lit=np.where(sr>90,90,0); base=np.where(sr>90,sr-90,sr)
                            pal=(base-1)//30; nr=(pal*30+(band0+bz)+1+lit).astype(np.int16)
                            safe=take&(nr>=1)&(nr<=180)
                            if safe.any():
                                dstpix[safe,0]=nr[safe].astype(np.uint8); dstpix[safe,1:3]=srcpix[safe,1:3]; dstpix[safe,3]=255
                                # Advanced indexing above is a copy; write back selected absolute pixels.
                                absidx=idx[safe]
                                full=np.frombuffer(depth[band0+bz],dtype=np.uint8).reshape(-1,4)
                                full[absidx,0]=nr[safe].astype(np.uint8); full[absidx,1:3]=srcpix[safe,1:3]; full[absidx,3]=255
                                stats.setdefault('nearest_z_exact_texture_fills',0); stats['nearest_z_exact_texture_fills']+=int(safe.sum())
                            fallback_fills+=int(take.sum())
                            missing[take]=False
            stats.setdefault('nearest_z_visual_fallback_voxels',0)
            stats['nearest_z_visual_fallback_voxels']+=fallback_fills
            for bz,z in enumerate(range(band0,band0+10)):
                vol[z,idx]=voxband[bz]
        volume=bytearray(vol.tobytes())
        stats['body_voxels']=int(np.count_nonzero(vol))
    stats['policy']='AUTHORING_CORE_GEOMETRY_ONLY + GLOBAL_DRIZZLE_FINAL_OCCLUSION_DEPTH_SUBTRACTION + FAR_BACKGROUND_EXACT_ALPHA_CUTOUT; official fogImage+fogDptsL final foreground Z remains authority for the front; in multi-camera editor background bands Z10..29, absent exact Drizzle alpha now writes visual voxel 0 instead of legacy default voxel 1, preserving prop/pipe apertures at their real Z; finalImage RGB is never copied; gameplay collision and structural masks untouched'
    return volume,stats

def chunk_volume(src,W,H,cx,cy,cw,ch):
    plane=W*H; cp=cw*ch; out=bytearray(cp*DEPTH)
    for z in range(DEPTH):
        for yy in range(ch):
            s=z*plane+(cy*CHUNK+yy)*W+cx*CHUNK; d=z*cp+yy*cw; out[d:d+cw]=src[s:s+cw]
    return bytes(out)

def chunk_rgba(src,W,H,cx,cy,cw,ch):
    out=bytearray(cw*ch*4)
    for yy in range(ch):
        s=((cy*CHUNK+yy)*W+cx*CHUNK)*4; d=yy*cw*4; out[d:d+cw*4]=src[s:s+cw*4]
    return bytes(out)

def write_vwroom(path,ox,oy,W,H,depth,volume,surface):
    xc=(W+CHUNK-1)//CHUNK; yc=(H+CHUNK-1)//CHUNK
    if surface is None or len(surface)!=W*H*4: die('surface fallback tamanho invalido')
    rawlen=0; out_path=Path(path)
    with out_path.open('wb') as base:
        with gzip.GzipFile(filename='',mode='wb',fileobj=base,compresslevel=1,mtime=0) as f:
            def wr(b):
                nonlocal rawlen
                f.write(b); rawlen+=len(b)
            wr(b'VWROOM4\0'); wr(struct.pack('<i',4)); wr(struct.pack('<iii',W,H,DEPTH)); wr(struct.pack('<ii',ox,oy)); wr(struct.pack('<hh',0,0)); wr(struct.pack('<ii',CHUNK,xc*yc))
            for ci in range(xc*yc):
                cx=ci%xc; cy=ci//xc; cw=min(CHUNK,W-cx*CHUNK); ch=min(CHUNK,H-cy*CHUNK)
                wr(struct.pack('<iHH',ci,cw,ch))
                vb=chunk_volume(volume,W,H,cx,cy,cw,ch); wr(struct.pack('<i',len(vb))); wr(vb)
                sb=chunk_rgba(surface,W,H,cx,cy,cw,ch); wr(struct.pack('<i',len(sb))); wr(sb)
                for z in range(DEPTH):
                    pb=chunk_rgba(depth[z],W,H,cx,cy,cw,ch); wr(struct.pack('<i',len(pb))); wr(pb)
    return hashlib.sha256(out_path.read_bytes()).hexdigest(),rawlen,xc*yc


def _detect_room_palette_index(txt):
    p=Path(txt)
    candidates=[p.with_name(p.stem+'_settings.txt'), p.with_name(p.stem+'-settings.txt')]
    for q in candidates:
        if not q.exists(): continue
        try: text=q.read_text(encoding='utf-8',errors='replace')
        except Exception: continue
        m=re.search(r'(?im)^\s*Palette\s*:\s*(-?\d+)',text)
        if m:
            try: return int(m.group(1))
            except Exception: pass
    return 0

def write_runtime_preview_bundle(cdir, W, H, ox, oy, depth, volume, surface, palette_index=0):
    """Studio-only runtime-preview inputs. Fast lossless writer; never feeds VWROOM output."""
    root=Path(cdir)/'runtime_preview'; root.mkdir(parents=True,exist_ok=True)
    (root/'meta.txt').write_text(f'RVPREVIEW2\n{W} {H} {ox} {oy} {DEPTH}\n{int(palette_index)}\n',encoding='ascii')
    (root/'occupancy.raw').write_bytes(bytes(volume))
    row=W*4
    def flip_rgba(src):
        # row copies are much cheaper than per-pixel conversion and preserve exact bytes
        out=bytearray(len(src))
        for y in range(H): out[y*row:(y+1)*row]=src[(H-1-y)*row:(H-y)*row]
        return out
    jobs=[(root/'surface.png',surface)] + [(root/f'depth_{z:02d}.png',depth[z]) for z in range(DEPTH)]
    def one(job):
        path,src=job; write_rgba_png(path,W,H,flip_rgba(src)); return path
    # zlib releases the GIL; parallel PNG compression cuts preview-bundle time on multicore CPUs.
    workers=min(6,max(2,(os.cpu_count() or 4)//2))
    with ThreadPoolExecutor(max_workers=workers) as ex:
        list(ex.map(one,jobs))
    return root

def write_full_room_debug_png(out_path, W, H, depth):
    """Write one complete room PNG beside the .vwroom for visual validation.

    This is a debug composite of the exact camera-independent 30Z atlas. It does
    not feed runtime and cannot change packing. Front-most available Z wins.
    Encoded Rain World LevelTexture bytes are remapped to readable RGB solely
    for inspection while preserving silhouettes/details and alpha.
    """
    dst=bytearray(W*H*4)
    # far -> near so near planes overwrite far planes
    for z in range(DEPTH-1,-1,-1):
        src=depth[z]
        for i in range(0,len(src),4):
            if src[i+3]==0: continue
            r,g,b=src[i],src[i+1],src[i+2]
            rr=r-90 if r>90 else r
            pal=(max(1,rr)-1)//30
            shade=205 if r<=90 else 120
            # Readable debug palette only; no runtime semantics.
            if pal==0: rgb=(shade, max(35,shade//3), max(35,shade//3))
            elif pal==1: rgb=(max(35,shade//3), shade, max(35,shade//3))
            else: rgb=(max(35,shade//3), max(35,shade//3), shade)
            # effect/decal markers remain visible as brightness marker
            boost=min(40,(g&31)*4)
            dst[i]=min(255,rgb[0]+boost); dst[i+1]=min(255,rgb[1]+boost); dst[i+2]=min(255,rgb[2]+boost); dst[i+3]=255
    # transparent/empty -> dark neutral background so holes are obvious
    for i in range(0,len(dst),4):
        if dst[i+3]==0: dst[i:i+4]=bytes((24,24,24,255))
    # Internal atlas uses world-Y-up; PNG rows are top-down. Flip ONLY the debug
    # visualization. Packed VWROOM data and runtime coordinates remain untouched.
    row=W*4
    png=bytearray(len(dst))
    for y in range(H):
        png[y*row:(y+1)*row]=dst[(H-1-y)*row:(H-y)*row]
    dbg=Path(out_path).with_name(Path(out_path).stem.replace('.vwroom','')+'_FULL_ROOM_DEBUG.png')
    write_rgba_png(dbg,W,H,png)
    return dbg



def _repair_multicamera_structural_join_seams(depth,W,H,ox,oy,geometry,crop,meta):
    """RESET seam fix: repair only narrow transparent cracks at authored camera joins.

    The source pixels still come exclusively from Drizzle's exact projected Z planes.
    This pass never touches props/background-only pixels: a candidate must be inside
    authoring structural geometry for the editor layer owning that Z.  A missing pixel
    is filled only when two valid pixels of the SAME encoded material/effect class
    bracket it across the camera-join normal.  Exact authored pixels are never
    overwritten and occupancy is not changed.
    """
    caps=meta.get('camera_captures') or []
    if len(caps)<2 or np is None:
        return {'fills':0,'joins':0,'policy':'off: requires multicamera+numpy'}

    cl,ct,cr,cb=map(int,crop); sw=len(geometry); sh=len(geometry[0]); rw=sw-cl-cr; rh=sh-ct-cb
    masks=[np.zeros(W*H,dtype=bool) for _ in range(3)]
    for rx in range(rw):
        for ry_top in range(rh):
            world_x=rx*TILE; world_y=(rh-1-ry_top)*TILE; ax0=world_x-ox; ay0=world_y-oy
            for layer in range(3):
                terrain,_features=geometry[cl+rx][ct+ry_top][layer]
                if terrain not in (1,2,3,4,5,6): continue
                for py in range(TILE):
                    ay=ay0+py
                    if ay<0 or ay>=H: continue
                    for px in range(TILE):
                        inside=terrain==1 or (terrain in (2,3,4,5) and _slope_pixel(terrain,px,py))
                        if terrain==6: inside=(py==TILE-1)
                        if inside:
                            ax=ax0+px
                            if 0<=ax<W: masks[layer][ay*W+ax]=True

    cams=[]
    for ci,c in enumerate(caps):
        try: cams.append((ci,float(c['runtime_x']),float(c['runtime_y'])))
        except Exception: pass
    joins=[]
    for i in range(len(cams)):
        for j in range(i+1,len(cams)):
            ai,ax,ay=cams[i]; bi,bx,by=cams[j]; dx=bx-ax; dy=by-ay
            if abs(dx)>=abs(dy):
                # midpoint between the two official 1400px viewport centers in world X
                pos=((ax+CAP_W*0.5)+(bx+CAP_W*0.5))*0.5-float(ox)
                joins.append(('x',pos,ai,bi))
            else:
                # midpoint between official 800px viewport centers in world Y
                pos=((ay+CAP_H*0.5)+(by+CAP_H*0.5))*0.5-float(oy)
                joins.append(('y',pos,ai,bi))

    radius=24; fills=0; perjoin=[]
    for axis,pos,ai,bi in joins:
        jf=0; center=int(round(pos))
        lo=max(0,center-radius); hi=min((W if axis=='x' else H)-1,center+radius)
        for z in range(DEPTH):
            arr=np.frombuffer(depth[z],dtype=np.uint8).reshape(H,W,4)
            alpha=arr[:,:,3]!=0
            sm=masks[z//10].reshape(H,W)
            if axis=='x':
                xs=np.arange(lo,hi+1,dtype=np.int32)
                for y in range(H):
                    cand=xs[sm[y,xs]&(~alpha[y,xs])]
                    for x in cand.tolist():
                        lp=rp=None
                        for d in range(1,radius+1):
                            q=x-d
                            if q>=0 and sm[y,q] and alpha[y,q]: lp=q; break
                        for d in range(1,radius+1):
                            q=x+d
                            if q<W and sm[y,q] and alpha[y,q]: rp=q; break
                        if lp is None or rp is None: continue
                        if not sm[y,lp:rp+1].all(): continue
                        a=arr[y,lp]; b=arr[y,rp]
                        if int(_visual_semantic_class_np(a)) != int(_visual_semantic_class_np(b)): continue
                        src=lp if (x-lp)<=(rp-x) else rp
                        arr[y,x]=arr[y,src]; alpha[y,x]=True; fills+=1; jf+=1
            else:
                ys=np.arange(lo,hi+1,dtype=np.int32)
                for x in range(W):
                    cand=ys[sm[ys,x]&(~alpha[ys,x])]
                    for y in cand.tolist():
                        bp=tp=None
                        for d in range(1,radius+1):
                            q=y-d
                            if q>=0 and sm[q,x] and alpha[q,x]: bp=q; break
                        for d in range(1,radius+1):
                            q=y+d
                            if q<H and sm[q,x] and alpha[q,x]: tp=q; break
                        if bp is None or tp is None: continue
                        if not sm[bp:tp+1,x].all(): continue
                        a=arr[bp,x]; b=arr[tp,x]
                        if int(_visual_semantic_class_np(a)) != int(_visual_semantic_class_np(b)): continue
                        src=bp if (y-bp)<=(tp-y) else tp
                        arr[y,x]=arr[src,x]; alpha[y,x]=True; fills+=1; jf+=1
        perjoin.append({'axis':axis,'atlas_coord':center,'camera_pair':[ai,bi],'fills':jf})
    return {'fills':fills,'joins':len(joins),'radius':radius,'per_join':perjoin,
            'policy':'STRUCTURAL JOIN ONLY; transparent exact-Z pixel; bilateral same encoded material/effect class; exact RGBA copy; no blend; no props/background; occupancy unchanged'}


def _repair_horizontal_overlap_one_pixel_gaps(depth,W,H,ox,oy,meta):
    """1.0.76: symmetric counterpart of the vertical one-pixel seam repair.

    Horizontal adjacent cameras use the shared minor-axis Y lock. Inside the real
    X overlap, repair only a transparent one-pixel hand-off crack bracketed left
    and right by authored pixels of the same Drizzle semantic class. Exact authored
    pixels are never overwritten and occupancy is untouched.
    """
    caps=meta.get('camera_captures') or []
    if len(caps)<2 or np is None:
        return {'fills':0,'horizontal_pairs':0,'policy':'off: requires multicamera+numpy'}
    effective,_axis_policy=_effective_multicamera_origins(caps)
    cams=[(ci,float(ex),float(ey)) for ci,(ex,ey) in enumerate(effective)]
    cams.sort(key=lambda q:(q[1],q[2]))
    pairs=[]
    for k in range(len(cams)-1):
        ai,ax,ay=cams[k]; bi,bx,by=cams[k+1]
        # Real horizontal neighbors only.
        if abs(bx-ax)<=40.0 or abs(bx-ax)<abs(by-ay):
            continue
        world_lo=max(ax,bx); world_hi=min(ax+CAP_W-1,bx+CAP_W-1)
        if world_hi<world_lo: continue
        lo=max(1,int(math.floor(world_lo-float(ox)))-1)
        hi=min(W-2,int(math.ceil(world_hi-float(ox)))+1)
        if hi>=lo: pairs.append((ai,bi,lo,hi,world_lo,world_hi))
    if not pairs:
        return {'fills':0,'horizontal_pairs':0,'policy':'no horizontal authored overlap'}
    arrs=[np.frombuffer(d,dtype=np.uint8).reshape(H,W,4) for d in depth]
    total=0; per=[]
    for ai,bi,lo,hi,wlo,whi in pairs:
        pf=0
        x0=max(1,lo); x1=min(W-2,hi)
        for z,arr in enumerate(arrs):
            cur=arr[:,x0:x1+1]
            left=arr[:,x0-1:x1]
            right=arr[:,x0+1:x1+2]
            empty=cur[...,3]==0
            vl=(left[...,3]!=0)&(left[...,0]>=1)&(left[...,0]<=180)
            vr=(right[...,3]!=0)&(right[...,0]>=1)&(right[...,0]<=180)
            cand=empty&vl&vr&(_visual_semantic_class_np(left)==_visual_semantic_class_np(right))
            if not np.any(cand): continue
            cur[cand]=left[cand]
            n=int(np.count_nonzero(cand)); total+=n; pf+=n
        per.append({'camera_pair':[ai,bi],'atlas_x':[lo,hi],'world_overlap_x':[wlo,whi],'fills':pf})
    return {'fills':total,'horizontal_pairs':len(pairs),'per_pair':per,'gap_width':1,
            'policy':'HORIZONTAL OVERLAP ONLY; transparent exact-Z pixel bracketed immediately in X by same Drizzle material/effect class; exact pixels untouched; occupancy untouched'}

def _repair_vertical_overlap_one_pixel_gaps(depth,W,H,ox,oy,meta):
    """1.0.66: close only 1-pixel transparent cracks inside real vertical camera overlaps.

    This is intentionally narrower than the old generic seam pass:
      * vertical adjacent authored cameras only;
      * only Y rows that are inside BOTH official 1400x800 camera rectangles;
      * exact-Z pixel must currently be transparent;
      * immediate pixels below/above must both be authored and share the same
        encoded Drizzle material/effect class;
      * exact authored pixels are never overwritten; occupancy is untouched.

    The pass therefore repairs a raster hand-off hole without painting a camera
    boundary or inventing geometry.
    """
    caps=meta.get('camera_captures') or []
    if len(caps)<2 or np is None:
        return {'fills':0,'vertical_pairs':0,'policy':'off: requires multicamera+numpy'}
    effective,_axis_policy=_effective_multicamera_origins(caps)
    cams=[]
    for ci,(ex,ey) in enumerate(effective):
        cams.append((ci,float(ex),float(ey)))
    cams.sort(key=lambda q:(q[2],q[1]))
    pairs=[]
    for k in range(len(cams)-1):
        ai,ax,ay=cams[k]; bi,bx,by=cams[k+1]
        # Real vertical neighbors only. Horizontal rooms/path stay untouched.
        if abs(by-ay)<=40.0 or abs(by-ay)<abs(bx-ax):
            continue
        world_lo=max(ay,by)
        world_hi=min(ay+CAP_H-1,by+CAP_H-1)
        if world_hi<world_lo:
            continue
        lo=max(1,int(math.floor(world_lo-float(oy)))-1)
        hi=min(H-2,int(math.ceil(world_hi-float(oy)))+1)
        if hi<lo:
            continue
        pairs.append((ai,bi,lo,hi,world_lo,world_hi))
    if not pairs:
        return {'fills':0,'vertical_pairs':0,'policy':'no vertical authored overlap'}

    arrs=[np.frombuffer(d,dtype=np.uint8).reshape(H,W,4) for d in depth]
    total=0; per=[]
    for ai,bi,lo,hi,wlo,whi in pairs:
        pf=0
        for z,arr in enumerate(arrs):
            # Include one guard row on each side because inverse-depth projection
            # can quantize the hand-off by one pixel.
            y0=max(1,lo); y1=min(H-2,hi)
            if y1<y0: continue
            cur=arr[y0:y1+1]
            below=arr[y0-1:y1]
            above=arr[y0+1:y1+2]
            empty=cur[...,3]==0
            vb=(below[...,3]!=0)&(below[...,0]>=1)&(below[...,0]<=180)
            va=(above[...,3]!=0)&(above[...,0]>=1)&(above[...,0]<=180)
            cand=empty&vb&va&(_visual_semantic_class_np(below)==_visual_semantic_class_np(above))
            if not np.any(cand): continue
            # Copy exact encoded RGBA from the nearest bracketing authored row.
            # Both rows have identical material/effect semantics by proof above.
            cur[cand]=below[cand]
            n=int(np.count_nonzero(cand)); total+=n; pf+=n
        per.append({'camera_pair':[ai,bi],'atlas_y':[lo,hi],
                    'world_overlap_y':[wlo,whi],'fills':pf})
    return {'fills':total,'vertical_pairs':len(pairs),'per_pair':per,
            'gap_height':1,'policy':'VERTICAL OVERLAP ONLY; transparent exact-Z pixel bracketed immediately in Y by same Drizzle material/effect class; exact pixels untouched; occupancy untouched; horizontal untouched'}


def _repair_horizontal_post_cutout_volume_seams(volume,depth,W,H,ox,oy,meta):
    """1.0.76: restore proven horizontal 1px seam voxels after final cutout."""
    caps=meta.get('camera_captures') or []
    if len(caps)<2 or np is None:
        return {'fills':0,'horizontal_pairs':0,'policy':'off: requires multicamera+numpy'}
    effective,_axis_policy=_effective_multicamera_origins(caps)
    cams=[(ci,float(ex),float(ey)) for ci,(ex,ey) in enumerate(effective)]
    cams.sort(key=lambda q:(q[1],q[2]))
    pairs=[]
    for k in range(len(cams)-1):
        ai,ax,ay=cams[k]; bi,bx,by=cams[k+1]
        if abs(bx-ax)<=40.0 or abs(bx-ax)<abs(by-ay): continue
        world_lo=max(ax,bx); world_hi=min(ax+CAP_W-1,bx+CAP_W-1)
        if world_hi<world_lo: continue
        lo=max(1,int(math.floor(world_lo-float(ox)))-1)
        hi=min(W-2,int(math.ceil(world_hi-float(ox)))+1)
        if hi>=lo: pairs.append((ai,bi,lo,hi,world_lo,world_hi))
    if not pairs:
        return {'fills':0,'horizontal_pairs':0,'policy':'no horizontal authored overlap'}
    vol=np.frombuffer(volume,dtype=np.uint8).reshape(DEPTH,H,W)
    arrs=[np.frombuffer(d,dtype=np.uint8).reshape(H,W,4) for d in depth]
    total=0; per=[]
    for ai,bi,lo,hi,wlo,whi in pairs:
        pf=0; x0=max(1,lo); x1=min(W-2,hi)
        for z,arr in enumerate(arrs):
            curv=vol[z,:,x0:x1+1]; leftv=vol[z,:,x0-1:x1]; rightv=vol[z,:,x0+1:x1+2]
            curp=arr[:,x0:x1+1]; leftp=arr[:,x0-1:x1]; rightp=arr[:,x0+1:x1+2]
            rr=curp[...,0]; aa=curp[...,3]
            authored=(aa!=0)&(rr>=1)&(rr<=180)
            neighbours=(leftv!=0)&(rightv!=0)
            sameclass=(_visual_semantic_class_np(leftp)==_visual_semantic_class_np(rightp))
            cand=(curv==0)&authored&neighbours&sameclass
            if not np.any(cand): continue
            curv[cand]=leftv[cand]
            n=int(np.count_nonzero(cand)); total+=n; pf+=n
        per.append({'camera_pair':[ai,bi],'atlas_x':[lo,hi],'world_overlap_x':[wlo,whi],'fills':pf})
    return {'fills':total,'horizontal_pairs':len(pairs),'per_pair':per,'stage':'POST_FINAL_OCCLUSION_CUTOUT',
            'policy':'HORIZONTAL OVERLAP ONLY; restore zero structural voxel only when exact-Z current pixel is authored and immediate X structural neighbours exist with matching Drizzle semantic class'}

def _repair_vertical_post_cutout_volume_seams(volume,depth,W,H,ox,oy,meta):
    """1.0.67: restore proven 1px vertical seam voxels AFTER final occlusion cutout.

    The 1.0.66 exact-Z repair runs before build_volume.  build_volume may later
    carve those repaired pixels again from the structural volume using the final
    Drizzle occlusion map.  This pass runs after that carve and restores only a
    voxel that satisfies all of the following:
      * it lies inside a real authored vertical camera overlap;
      * current structural voxel is zero, but immediate Y neighbours are nonzero;
      * current exact-Z Drizzle pixel is valid/authored (1.0.66 already repaired it);
      * immediate exact-Z neighbours share the same semantic class.
    Horizontal and single-camera rooms are untouched.
    """
    caps=meta.get('camera_captures') or []
    if len(caps)<2 or np is None:
        return {'fills':0,'vertical_pairs':0,'policy':'off: requires multicamera+numpy'}
    effective,_axis_policy=_effective_multicamera_origins(caps)
    cams=[]
    for ci,(ex,ey) in enumerate(effective):
        cams.append((ci,float(ex),float(ey)))
    cams.sort(key=lambda q:(q[2],q[1]))
    pairs=[]
    for k in range(len(cams)-1):
        ai,ax,ay=cams[k]; bi,bx,by=cams[k+1]
        if abs(by-ay)<=40.0 or abs(by-ay)<abs(bx-ax):
            continue
        world_lo=max(ay,by); world_hi=min(ay+CAP_H-1,by+CAP_H-1)
        if world_hi<world_lo: continue
        lo=max(1,int(math.floor(world_lo-float(oy)))-1)
        hi=min(H-2,int(math.ceil(world_hi-float(oy)))+1)
        if hi>=lo: pairs.append((ai,bi,lo,hi,world_lo,world_hi))
    if not pairs:
        return {'fills':0,'vertical_pairs':0,'policy':'no vertical authored overlap'}

    plane=W*H
    vol=np.frombuffer(volume,dtype=np.uint8).reshape(DEPTH,H,W)
    arrs=[np.frombuffer(d,dtype=np.uint8).reshape(H,W,4) for d in depth]
    total=0; per=[]
    for ai,bi,lo,hi,wlo,whi in pairs:
        pf=0
        y0=max(1,lo); y1=min(H-2,hi)
        for z,arr in enumerate(arrs):
            curv=vol[z,y0:y1+1]
            belowv=vol[z,y0-1:y1]
            abovev=vol[z,y0+1:y1+2]
            curp=arr[y0:y1+1]
            belowp=arr[y0-1:y1]
            abovep=arr[y0+1:y1+2]
            rr=curp[...,0]; aa=curp[...,3]
            authored=(aa!=0)&(rr>=1)&(rr<=180)
            neighbours=(belowv!=0)&(abovev!=0)
            sameclass=(_visual_semantic_class_np(belowp)==_visual_semantic_class_np(abovep))
            cand=(curv==0)&authored&neighbours&sameclass
            if not np.any(cand): continue
            # Exact current pixel is authoritative for appearance; structural byte
            # can safely mirror the immediately adjacent same-class voxel.
            curv[cand]=belowv[cand]
            n=int(np.count_nonzero(cand)); total+=n; pf+=n
        per.append({'camera_pair':[ai,bi],'atlas_y':[lo,hi],
                    'world_overlap_y':[wlo,whi],'fills':pf})
    return {'fills':total,'vertical_pairs':len(pairs),'per_pair':per,
            'stage':'POST_FINAL_OCCLUSION_CUTOUT',
            'policy':'VERTICAL OVERLAP ONLY; restore zero structural voxel only when exact-Z current pixel is authored and immediate Y structural neighbours exist with matching Drizzle semantic class; horizontal untouched'}


def _rve_step(name, current, total, detail=''):
    print(f'[REX_STEP] {name}|{int(current)}|{max(1,int(total))}|{detail}', flush=True)

def main():
    if len(sys.argv)<4: print('uso: vwroom4_pack.py ROOM_AUTHORING_CORE.txt CAPTURE_DIR OUTPUT.vwroom.gz'); return 2
    txt,cdir,out=sys.argv[1:4]; source=parse_source(txt); cdir,meta,files=load_capture(cdir)
    try:
        geometry=parse_geometry_line(txt)
        if len(geometry)!=source['source_width_tiles'] or len(geometry[0])!=source['source_height_tiles']:
            die('geometry matrix size nao bate com #size')
        geometry_analysis=crop_and_analyze(geometry,source['crop'])
    except GeometryError as e:
        die(str(e))
    _rve_step('Packing voxel room',1,3,'Stitching full-room depth atlas')
    print('MULTICORE PACKER WORKERS:',CPU_WORKERS,flush=True); t_all=time.time(); ox,oy,W,H,depth=stitch_depths(cdir,files,source,meta); seam_stats=({'vertical':_repair_vertical_overlap_one_pixel_gaps(depth,W,H,ox,oy,meta),'horizontal':_repair_horizontal_overlap_one_pixel_gaps(depth,W,H,ox,oy,meta)} if len(meta.get('camera_captures') or [])>1 else {'fills':0,'policy':'single-camera untouched'}); print('MULTI-CAMERA STRUCTURAL JOIN SEAM PASS:',seam_stats,flush=True); visual_bridge_stats=({'fills':0,'policy':'OFF for multi-camera; exact camera-rectangle composition'} if len(meta.get('camera_captures') or [])>1 else bridge_projected_visual_gaps(depth,W,H)); print('PROP/VISUAL Z-CONTINUITY:',visual_bridge_stats,flush=True); debug_png=None
    if os.environ.get('RVE_WRITE_FULL_ROOM_DEBUG','0')=='1':
        debug_png=write_full_room_debug_png(out,W,H,depth); print('FULL ROOM DEBUG PNG:',debug_png,flush=True)
    else:
        print('FULL ROOM DEBUG PNG: skipped (fast mode; set RVE_WRITE_FULL_ROOM_DEBUG=1 to enable)',flush=True); surface,surface_stats=_build_full_room_camera_independent_surface(depth,W,H); print(('FULL ROOM CAMERA-INDEPENDENT SURFACE FALLBACK:' if len(meta.get('camera_captures') or [])>1 else 'SINGLE CAMERA SURFACE FALLBACK:'),surface_stats,flush=True); t_vol=time.time(); volume,volume_stats=build_volume(W,H,ox,oy,geometry,source['crop'],depth,preserve_drizzle_cutouts=(len(meta.get('camera_captures') or [])>1),official_visible_depth=meta.get('_official_visible_depth_map')); print('DRIZZLE TRANSPARENCY CUTOUT PASS:',{'band_empty_pixels':volume_stats.get('drizzle_transparent_cutout_pixels'),'band_empty_voxels':volume_stats.get('drizzle_transparent_cutout_voxels'),'final_occlusion_known_pixels':volume_stats.get('drizzle_final_occlusion_known_pixels'),'final_occlusion_cutout_voxels':volume_stats.get('drizzle_final_occlusion_cutout_voxels',0),'far_background_exact_alpha_cutout_voxels':volume_stats.get('far_background_exact_alpha_cutout_voxels',0),'nearest_z_fills':volume_stats.get('nearest_z_exact_texture_fills')},flush=True); post_cutout_seam_stats=({'vertical':_repair_vertical_post_cutout_volume_seams(volume,depth,W,H,ox,oy,meta),'horizontal':_repair_horizontal_post_cutout_volume_seams(volume,depth,W,H,ox,oy,meta)} if len(meta.get('camera_captures') or [])>1 else {'fills':0,'policy':'single-camera untouched'}); print('POST-CUTOUT CAMERA SEAM PASS:',post_cutout_seam_stats,flush=True); print(f'occupancy pronta em {time.time()-t_vol:.1f}s',flush=True); preview_bundle=write_runtime_preview_bundle(cdir,W,H,ox,oy,depth,volume,surface,_detect_room_palette_index(txt)); print('RUNTIME PREVIEW BUNDLE:',preview_bundle,flush=True)
    # 1.0.76: no presentation-space pixel compensation. The full-room atlas
    # is positioned solely by the symmetric camera-composition policy above.
    _rve_step('Packing voxel room',2,3,'Building structural occupancy and cutouts')
    serialized_oy=oy
    horizontal_origin_shift=0
    print('HORIZONTAL VISUAL ORIGIN 1.0.76: payloadOriginY=',oy,'serializedOriginY=',serialized_oy,'shift=0 (OFF)',flush=True)
    _rve_step('Packing voxel room',3,3,'Writing compressed VWROOM4 payload')
    t_wr=time.time(); sha,rawlen,chunks=write_vwroom(out,ox,serialized_oy,W,H,depth,volume,surface); print(f'VWROOM escrito/comprimido em {time.time()-t_wr:.1f}s; total {time.time()-t_all:.1f}s',flush=True)
    rep={'format':'VWROOM4','version':4,'source_txt':str(Path(txt).resolve()),'capture_dir':str(cdir.resolve()),
      'capture_authority':meta.get('authority'),'semantic_stage':meta.get('semantic_stage'),'authoring_core_head':meta.get('authoring_core_head'),'drizzle_head':meta.get('drizzle_head'),
      'proof_sha256':meta.get('proof_sha256'),'atlas':[ox,serialized_oy,W,H,DEPTH],'payload_atlas_origin':[ox,oy],'horizontal_visual_origin_shift':horizontal_origin_shift,'cameras':source['cameras'],'chunks':chunks,'raw_bytes':rawlen,
      'geometry_analysis':geometry_analysis,'structural_volume':volume_stats,
      'legacy_volume_occupancy_voxels':volume_stats['body_voxels'],
      'legacy_volume_policy':'AUTHORING_CORE_GEOMETRY_STRUCTURAL_OCCUPANCY_ONLY; props/decals/effects excluded; exact Drizzle layers remain appearance authority',
      'output_sha256':sha,'full_room_debug_png':(str(debug_png) if debug_png else None),'official_surface_fallback':surface_stats,
      'official_final_demux':meta.get('_official_final_demux_stats'),'camera_join_seam_repair':seam_stats,'post_cutout_vertical_seam_repair':post_cutout_seam_stats,'visual_z_continuity':visual_bridge_stats,'policy':'1.0.46 DRIZZLE-PROJECTED FULL-ROOM OVERHAUL: single-camera keeps legacy projected path; multi-camera appearance comes ONLY from official finalize.depthPnt projected per-Z layer+projected shadow+gradientA+gradientB+decal, then exact inverseDepthPnt removes the camera transform into one world-space atlas; raw pre-finalize buffers are evidence only, finalImage camera stitching is OFF, invented Z bridging is OFF; NO CameraScroll offset baked; occupancy=authoring geometry only; props visual-only' }
    _rve_step('Finalizing output',0,1,'Writing report and checksums')
    rp=Path(str(out)+'.report.json'); rp.write_text(json.dumps(rep,indent=2,ensure_ascii=False),encoding='utf-8')
    print('VWROOM4 PASS:',W,'x',H,'x30 chunks',chunks,'visual structural voxels',volume_stats['body_voxels'],'; Drizzle projected 30Z + final fog-depth occlusion authority'); print('sha256',sha); print('report',rp)
    return 0
if __name__=='__main__': raise SystemExit(main())
