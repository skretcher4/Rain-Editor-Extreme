#!/usr/bin/env python3
import importlib, subprocess, sys

def have(name):
    try:
        importlib.import_module(name); return True
    except Exception: return False

missing=[]
if not have('PIL'): missing.append('pillow>=10')
if not have('numpy'): missing.append('numpy>=2')
if not missing:
    import PIL, numpy
    print('FAST DEPS OK: Pillow',PIL.__version__,'NumPy',numpy.__version__)
    raise SystemExit(0)
print('Instalando dependencias FAST PACKER uma unica vez:',', '.join(missing))
cmd=[sys.executable,'-m','pip','install','--user','--disable-pip-version-check']+missing
try:
    subprocess.check_call(cmd)
except Exception as e:
    print('ERRO: nao consegui instalar Pillow/NumPy:',e,file=sys.stderr)
    print('O packer ainda possui fallback puro-Python, mas ele e MUITO lento.',file=sys.stderr)
    raise SystemExit(2)
print('FAST DEPS instaladas. Rode o comando novamente se o Windows Python nao recarregar os modulos automaticamente.')
