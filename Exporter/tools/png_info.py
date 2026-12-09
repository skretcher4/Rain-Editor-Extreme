#!/usr/bin/env python3
import struct
from pathlib import Path

def png_info(path):
    d=Path(path).read_bytes()
    if d[:8]!=b'\x89PNG\r\n\x1a\n': raise ValueError('not PNG')
    n=struct.unpack('>I',d[8:12])[0]
    if d[12:16]!=b'IHDR' or n!=13: raise ValueError('bad IHDR')
    w,h,bd,ct,comp,filt,inter=struct.unpack('>IIBBBBB',d[16:29])
    return w,h,bd,ct,inter
