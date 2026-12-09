#!/usr/bin/env python3
from pathlib import Path
import ast, collections

# Official Drizzle GLOBAL.md geometry contract (matrix origin top-left).
TERRAIN_NAMES={0:'air',1:'solid',2:'slope_bottom_left',3:'slope_bottom_right',4:'slope_top_left',5:'slope_top_right',6:'floor',7:'shortcut',8:'nn',9:'glass_invisible_wall'}
FEATURE_NAMES={1:'horizontal_beam',2:'vertical_beam',3:'hive',4:'shortcut_entrance',5:'shortcut',6:'entrance',7:'dragon_den',9:'rock',10:'spear',11:'crack',12:'forbid_fly_chains',13:'garbage_worm_hole',18:'waterfall',19:'whack_a_mole_hole',20:'worm_grass',21:'scavenger_hole'}
class GeometryError(ValueError): pass

def parse_geometry_line(path):
    first=Path(path).read_text(encoding='utf-8-sig',errors='strict').splitlines()[0].strip()
    if not first: raise GeometryError('linha 1 geometry matrix vazia')
    try: g=ast.literal_eval(first)
    except Exception as e: raise GeometryError('linha 1 nao e geometry matrix literal valida: %s'%e)
    if not isinstance(g,list) or not g or not isinstance(g[0],list) or not g[0]: raise GeometryError('geometry matrix sem dimensoes X/Y')
    sw=len(g); sh=len(g[0])
    for x,col in enumerate(g):
        if not isinstance(col,list) or len(col)!=sh: raise GeometryError('geometry matrix Y irregular em x=%d'%x)
        for y,layers in enumerate(col):
            if not isinstance(layers,list) or len(layers)!=3: raise GeometryError('geometry precisa 3 editor layers em (%d,%d)'%(x,y))
            for layer,entry in enumerate(layers):
                if not isinstance(entry,(list,tuple)) or len(entry)!=2: raise GeometryError('geometry cell invalida em (%d,%d,L%d)'%(x,y,layer+1))
                terrain,features=entry
                if not isinstance(terrain,int) or terrain not in TERRAIN_NAMES: raise GeometryError('terrain code desconhecido %r em (%d,%d,L%d)'%(terrain,x,y,layer+1))
                if not isinstance(features,list) or any(not isinstance(v,int) for v in features): raise GeometryError('feature list invalida em (%d,%d,L%d)'%(x,y,layer+1))
    return g

def crop_and_analyze(g,crop):
    cl,ct,cr,cb=map(int,crop); sw=len(g); sh=len(g[0]); rw=sw-cl-cr; rh=sh-ct-cb
    if rw<=0 or rh<=0: raise GeometryError('crop geometry invalido')
    terrain=collections.Counter(); features=collections.Counter(); per=[]
    for layer in range(3):
        tc=collections.Counter(); fc=collections.Counter()
        for rx in range(rw):
            for ry in range(rh):
                code,fs=g[cl+rx][ct+ry][layer]; tc[code]+=1; terrain[code]+=1
                for feat in fs: fc[feat]+=1; features[feat]+=1
        per.append({'layer':layer+1,'terrain_counts':{str(k):v for k,v in sorted(tc.items())},'feature_counts':{str(k):v for k,v in sorted(fc.items())}})
    unknown_features=sorted(k for k in features if k not in FEATURE_NAMES)
    return {'source_size_tiles':[sw,sh],'cropped_size_tiles':[rw,rh],
      'terrain_counts':{str(k):v for k,v in sorted(terrain.items())},'terrain_names':{str(k):TERRAIN_NAMES[k] for k in sorted(terrain)},
      'feature_counts':{str(k):v for k,v in sorted(features.items())},'known_feature_names':{str(k):FEATURE_NAMES[k] for k in sorted(features) if k in FEATURE_NAMES},
      'unknown_feature_ids_seen':unknown_features,'per_editor_layer':per,
      'policy':'VALIDATED_AUTHORING_CORE_GEOMETRY; used only for structural occupancy (solid/slope/floor); exact Drizzle layer0..29 remain sole visual appearance authority'}
