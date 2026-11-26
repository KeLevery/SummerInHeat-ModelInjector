"""Prepare append-only GLBs for TriLib: one morph primitive per Unity mesh.

Original GLBs must still contain morphs. Binary buffer chunks are preserved.
Splitting avoids the shipped importer's duplicate AddBlendShapeFrame calls.
"""
import copy
import hashlib
import json
import struct
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def load_glb(path):
    raw = path.read_bytes()
    magic, version, size = struct.unpack_from('<III', raw)
    assert magic == 0x46546c67 and version == 2 and size == len(raw)
    chunks = []
    offset = 12
    while offset < len(raw):
        length, kind = struct.unpack_from('<II', raw, offset)
        chunks.append((kind, raw[offset+8:offset+8+length]))
        offset += 8+length
    return json.loads(chunks[0][1]), chunks


def prepare(kind):
    path = ROOT/'models/Imported'/(kind+'.glb')
    doc, chunks = load_glb(path)
    bindings = {}
    original_nodes = list(doc['nodes'])
    for node_index, node in enumerate(original_nodes):
        if 'mesh' not in node:
            continue
        mesh_index = node['mesh']
        mesh = doc['meshes'][mesh_index]
        if not any(p.get('targets') for p in mesh['primitives']):
            continue
        children = list(node.get('children', []))
        for primitive_index, primitive in enumerate(mesh['primitives']):
            name = '%s.Face.P%d' % (kind, primitive_index)
            count = len(primitive.get('targets', []))
            names = primitive.get('extras', {}).get('targetNames') or mesh.get('extras', {}).get('targetNames')
            assert names and len(names) == count
            unique = ['MI_%02d_%s' % (i, s.strip()) for i, s in enumerate(names)]
            new_mesh = dict(name=name, primitives=[copy.deepcopy(primitive)], extras=dict(targetNames=unique))
            # This importer interprets mesh.weights as morph frame endpoints.
            new_mesh['weights'] = [1.0]*count
            child = dict(name=name, mesh=len(doc['meshes']), skin=node['skin'])
            doc['meshes'].append(new_mesh)
            children.append(len(doc['nodes']))
            doc['nodes'].append(child)
            for i, shape in enumerate(names):
                bindings.setdefault(shape.strip(), []).append(dict(Mesh=name, Shape=unique[i], Index=i, Count=count, Scale=1.0))
        del node['mesh']
        node.pop('skin', None)
        node.pop('weights', None)
        node['children'] = children
    assert bindings, 'Source GLB has no morph targets'
    # Original unreferenced meshes can stay; only the new children are imported.
    encoded = json.dumps(doc, ensure_ascii=False, separators=(',', ':')).encode()
    encoded += b' ' * (-len(encoded) % 4)
    chunks[0] = (0x4e4f534a, encoded)
    body = b''.join(struct.pack('<II', len(data), typ)+data for typ, data in chunks)
    out = path.with_name(kind+'-expressions.glb')
    out.write_bytes(struct.pack('<III', 0x46546c67, 2, len(body)+12)+body)
    old = json.loads((ROOT/'source'/(kind.lower()+'-model-profile.json')).read_text())
    old['ModelFile'] = out.name
    old['Files'] = {out.name: hashlib.sha256(out.read_bytes()).hexdigest()}
    old['ExpectedMeshCount'] = 18 if kind == 'Hikari' else 8
    (ROOT/'source'/(kind.lower()+'-model-profile.json')).write_text(json.dumps(old, indent=2), encoding='utf-8')
    return bindings


def main():
    outputs = {}
    hk, mt = prepare('Hikari'), prepare('Mutsuki')
    controls = {
        'Hikari': {'BlinkL': [('EYE_Close_L',1)], 'BlinkR':[('EYE_Close_R',1)],
                   'Squint':[('じと目',.7)], 'AngryEye':[('ALL_Angry',.35)], 'SadEye':[('ALL_Sorrow',.3)],
                   'WideEye':[('びっくり',.65)], 'BrowAngryL':[('ALL_Angry',.5)], 'BrowAngryR':[('ALL_Angry',.5)],
                   'BrowSadL':[('ALL_Sorrow',.5)], 'BrowSadR':[('ALL_Sorrow',.5)],
                   'BrowUpL':[('ALL_Surprised',.25)], 'BrowUpR':[('ALL_Surprised',.25)],
                   'Smile':[('口角上げ',.75)], 'Frown':[('口角下げ',.65)],
                   'A':[('A',1)], 'I':[('I',1)], 'U':[('U',1)], 'E':[('E',1)], 'O':[('O',1)]},
        'Mutsuki': {'BlinkL':[('eyeBlinkLeft',1)], 'BlinkR':[('eyeBlinkRight',1)],
                    'Squint':[('eyeSquintLeft',.7),('eyeSquintRight',.7)],
                    'AngryEye':[('eyeSquintLeft',.5),('eyeSquintRight',.5)],
                    'SadEye':[('eyeSquintLeft',.2),('eyeSquintRight',.2)],
                    'WideEye':[('eyeWideLeft',1),('eyeWideRight',1)],
                    'BrowAngryL':[('browDownLeft',1)], 'BrowAngryR':[('browDownRight',1)],
                    'BrowSadL':[('browInnerUp',.5)], 'BrowSadR':[('browInnerUp',.5)],
                    'BrowUpL':[('browOuterUpLeft',1)], 'BrowUpR':[('browOuterUpRight',1)],
                    'Smile':[('mouthSmileLeft',.8),('mouthSmileRight',.8)],
                    'Frown':[('mouthFrownLeft',.8),('mouthFrownRight',.8)],
                    # Use named vertex targets, not the conflicting VRM A/I presets.
                    'A':[('a',1)], 'I':[('i',1)], 'U':[('u',1)], 'E':[('e',1)], 'O':[('o',1)]}}
    for kind, bindings in [('Hikari',hk),('Mutsuki',mt)]:
        outputs[kind] = {}
        for control, entries in controls[kind].items():
            targets = []
            for name, scale in entries:
                assert name in bindings, (kind,name)
                targets += [dict(t, Scale=scale) for t in bindings[name]]
            outputs[kind][control] = targets
    kafka = {'BlinkL':[('Fac_Eye_L_Wink',1)],'BlinkR':[('Fac_Eye_R_Wink',1)],
             'Squint':[('Fac_Eye_HalfClose',.75)],'AngryEye':[('Fac_Eye_Angry',1)],
             'SadEye':[('Fac_Eye_Sad',1)],'WideEye':[('Fac_Eye_L_Open',1),('Fac_Eye_R_Open',1)],
             'Smile':[('Fac_Mth_L_Up',.8),('Fac_Mth_R_Up',.8)],'Frown':[('Fac_Mth_Down',.7)],
             'A':[('Fac_Mth_AaTalk',1)],'I':[('Fac_Mth_Ii',1)],'U':[('Fac_Mth_Uu',1)],
             'E':[('Fac_Mth_Ee',1)],'O':[('Fac_Mth_UuOo',1)]}
    for side in ['L','R']:
        for ctrl, shape in [('BrowAngry','Angry'),('BrowSad','Sad'),('BrowUp','Up')]:
            kafka[ctrl+side] = [('Fac_Ebr_'+side+'_'+shape,1)]
    outputs['Kafka'] = {control:[dict(Mesh='Kafka_Eyebrow' if shape.startswith('Fac_Ebr') else 'Kafka_Face', Shape=shape, Index=-1, Count=12 if shape.startswith('Fac_Ebr') else 32, Scale=scale) for shape,scale in entries] for control,entries in kafka.items()}
    # Names read directly from shipped FC face/mayu Mesh channels and facial clips.
    sources = []
    def source(part, names, control, scale=1):
        for name in names.split('|'): sources.append(dict(Part=part,Shape=name,Control=control,Scale=scale))
    for side in ['L','R']:
        source('Face','閉じ01|閉じ02','Blink'+side)
        source('Face','ウィンクA'+side+'|ウィンクB'+side,'Blink'+side)
        source('Brow','Cusウィンク'+side,'BrowUp'+side,.4)
        source('Brow','Cus怒り|Cus睨み|睨み','BrowAngry'+side)
        source('Brow','Cus困り|困り','BrowSad'+side)
        source('Brow','ビク01|ビク02|Cusオホ|オホ','BrowUp'+side)
        source('Brow','Cus不審'+side,'BrowUp'+side,.6)
    source('Face','感じ01|感じ02|感じ03|ジト目','Squint',.65)
    source('Face','トロアヘ|アヘ01|アヘ02|アヘ03','Squint',.65)
    source('Face','睨み','AngryEye')
    source('Face','困り','SadEye')
    source('Face','オホ','WideEye')
    source('Brow','Cus微笑','Smile',.35)
    poses=json.loads((ROOT/'validation/native-mouth-poses.json').read_text())
    neutral=poses['Custom_MO01_01'][0]
    p1,p2,pl,pr=[neutral['HS_mouth'+s] for s in ['01','20','11','29']]
    width=abs(pr[0]-pl[0]);gap=abs(p1[2]-p2[2])/width
    curve=((pl[2]+pr[2]-p1[2]-p2[2])/2)/width
    profile=dict(Models=outputs,Sources=sources,NeutralMouth=[width,gap,curve],
                 Evidence='FC Mesh channel names; Custom_MO01_01 local lip positions; Paku float 0..1; cross-model mappings are approximations.')
    (ROOT/'source/expression-profiles.json').write_text(json.dumps(profile,ensure_ascii=False,indent=2),encoding='utf-8')
    print('Prepared append-only expression GLBs; mesh counts Hikari=18 Mutsuki=8; source binary buffers preserved.')


if __name__ == '__main__': main()
