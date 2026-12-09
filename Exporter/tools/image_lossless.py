#!/usr/bin/env python3
"""Lossless capture canonicalizer.
PNG is passthrough. Only 32-bit uncompressed BMP is accepted because the 1.0
format needs transparency to distinguish empty pixels in each exact Z sheet.
24-bit BMP is deliberately rejected rather than fabricating opaque alpha.
"""
from pathlib import Path
import struct,zlib,binascii,shutil
from png_info import png_info

def _png_chunk(t,d): return struct.pack('>I',len(d))+t+d+struct.pack('>I',binascii.crc32(t+d)&0xffffffff)

def write_rgba_png(path,w,h,rgba):
    rows=[]; stride=w*4
    for y in range(h): rows.append(b'\x00'+rgba[y*stride:(y+1)*stride])
    ihdr=struct.pack('>IIBBBBB',w,h,8,6,0,0,0)
    data=b'\x89PNG\r\n\x1a\n'+_png_chunk(b'IHDR',ihdr)+_png_chunk(b'IDAT',zlib.compress(b''.join(rows),1))+_png_chunk(b'IEND',b'')
    Path(path).write_bytes(data)

def bmp_rgba(path):
    b=Path(path).read_bytes()
    if len(b)<54 or b[:2]!=b'BM': raise ValueError('BMP invalido')
    off=struct.unpack_from('<I',b,10)[0]; dib=struct.unpack_from('<I',b,14)[0]
    if dib<40: raise ValueError('BMP DIB antigo nao suportado')
    w=struct.unpack_from('<i',b,18)[0]; hs=struct.unpack_from('<i',b,22)[0]
    planes,bpp=struct.unpack_from('<HH',b,26); comp=struct.unpack_from('<I',b,30)[0]
    if w<=0 or hs==0 or planes!=1 or bpp!=32 or comp!=0:
        raise ValueError(f'VWROOM4 exige BMP BI_RGB 32-bit com alpha; veio {w}x{hs} planes={planes} bpp={bpp} comp={comp}')
    h=abs(hs); bottom_up=hs>0; row=w*4
    if off+row*h>len(b): raise ValueError('BMP truncado')
    out=bytearray(w*h*4)
    for y in range(h):
        sy=h-1-y if bottom_up else y; so=off+sy*row; do=y*w*4
        for x in range(w):
            i=so+x*4; j=do+x*4; bb,gg,rr,aa=b[i],b[i+1],b[i+2],b[i+3]
            out[j:j+4]=bytes((rr,gg,bb,aa))
    return w,h,bytes(out)

def canonical_png(src,dst):
    src=Path(src); dst=Path(dst); ext=src.suffix.lower()
    if ext=='.png':
        shutil.copy2(src,dst); png_info(dst); return 'png-passthrough'
    if ext=='.bmp':
        w,h,p=bmp_rgba(src); write_rgba_png(dst,w,h,p); return 'bmp32-lossless-to-rgba-png'
    raise ValueError('formato de captura nao-lossless/suportado: '+ext)
