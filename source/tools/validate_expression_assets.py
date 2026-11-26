"""Verify actual morph buffers, skin/geometry preservation and target bindings."""
import hashlib
import json
from pathlib import Path
from prepare_expressions import load_glb

root=Path(__file__).resolve().parents[2]
profile=json.loads((root/'source/expression-profiles.json').read_text(encoding='utf-8'))
checks=0
def check(ok, message):
    global checks
    checks+=1
    assert ok,message

for kind in ['Hikari','Mutsuki']:
    before,bc=load_glb(root/'models/Imported'/(kind+'.glb'))
    after,ac=load_glb(root/'models/Imported'/(kind+'-expressions.glb'))
    check(bc[1:]==ac[1:], 'Binary buffers preserved byte-for-byte')
    for key in ['skins','accessors','bufferViews','buffers','materials','textures','images']:
        check(before.get(key)==after.get(key), 'Preserve '+key)
    rendered=[]
    for i,node in enumerate(before['nodes']):
        changed=after['nodes'][i]
        for key in ['translation','rotation','scale','matrix']:
            check(node.get(key)==changed.get(key),'Original transform preserved')
        if 'mesh' not in node:continue
        old_mesh=before['meshes'][node['mesh']]
        if not any(p.get('targets') for p in old_mesh['primitives']): continue
        children=changed['children'][-len(old_mesh['primitives']):]
        check('mesh' not in changed,'Original morph mesh not also rendered')
        for primitive,child_index in zip(old_mesh['primitives'],children):
            child=after['nodes'][child_index];mesh=after['meshes'][child['mesh']];rendered.append(mesh)
            check(child['skin']==node['skin'],'Same skin binding')
            check(len(mesh['primitives'])==1,'One morph primitive per TriLib geometry group')
            check(mesh['primitives'][0]==primitive,'All base attributes, material, indices and morph buffers unchanged')
            count=len(primitive['targets']);names=mesh['extras']['targetNames']
            check(len(set(names))==len(names)==count,'Unique names and exact morph counts')
            for target in primitive['targets']:
                check('POSITION' in target,'Morph positions available')
                check(after['accessors'][target['POSITION']]['count']==after['accessors'][primitive['attributes']['POSITION']]['count'],'Morph vertex count matches base mesh')
    byname={m['name']:m for m in rendered}
    for control,targets in profile['Models'][kind].items():
        for target in targets:
            mesh=byname[target['Mesh']]
            check(mesh['extras']['targetNames'][target['Index']]==target['Shape'],'Bound target index/name agrees with actual prepared asset')
    p=json.loads((root/'source'/(kind.lower()+'-model-profile.json')).read_text())
    check(p['Files'][p['ModelFile']]==hashlib.sha256((root/'models/Imported'/p['ModelFile']).read_bytes()).hexdigest(),'Prepared asset hash')
print('PASS:',checks,'asset assertions; preserved all original morph data, geometry, materials, transforms and skin buffers. No Unity rendering claim.')
