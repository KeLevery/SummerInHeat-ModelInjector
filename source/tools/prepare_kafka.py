"""Export exact profile/rig fixture from the supplied, static FBX."""
import hashlib
import json
from pathlib import Path
import sys
import numpy as np
from inspect_fbx import read_fbx

root = Path(__file__).resolve().parent.parent
asset = Path(sys.argv[1]).resolve()
fbx = asset / 'Avatar_Female_Size03_Kafka_UI.fbx'
_, tree = read_fbx(fbx)
objects = tree.child('Objects').children
assert not any(x.name.startswith('Animation') for x in objects), 'Static rest-pose fallback requires no animation'
models = {n.props[0]: n for n in objects if n.name == 'Model'}
by_name = {n.props[1].split('\x00')[0]: n for n in models.values()}
assert len(by_name) == len(models)
by_id = {n.props[0]: n for n in objects}
children = {}
for c in tree.child('Connections').children:
    children.setdefault(c.props[2], []).append(c.props[1])
semantic = json.loads((root/'tests'/'rig-fixture.json').read_text())
names = ['Bip001 Pelvis','Bip001 Spine','Bip001 Spine1','Bip001 Spine2','Bip001 Neck','Bip001 Head',
         'Bip001 L Clavicle','Bip001 L UpperArm','Bip001 L Forearm','Bip001 L Hand',
         'Bip001 R Clavicle','Bip001 R UpperArm','Bip001 R Forearm','Bip001 R Hand',
         'Bip001 L Thigh','Bip001 L Calf','Bip001 L Foot','Bip001 L Toe0',
         'Bip001 R Thigh','Bip001 R Calf','Bip001 R Foot','Bip001 R Toe0']
aliases = dict(zip([x['Model'] for x in semantic['Target']], names))
assert len(aliases)==22 and all(x in by_name for x in names)
mesh_mats = {}
weighted_ids = {c.props[1] for c in tree.child('Connections').children
                if c.props[1] in models and c.props[2] in by_id and by_id[c.props[2]].name=='Deformer'}
for name,n in by_name.items():
    if n.props[2]=='Mesh':
        mesh_mats[name] = [by_id[x].props[1].split('\x00')[0] for x in children[n.props[0]] if by_id[x].name=='Material']
profile = dict(Name='Kafka',AssetDirectory='models/Kafka-source/Avatar_Female_Size03_Kafka_UI',ModelFile=fbx.name,
               BoneAliases=aliases,MeshMaterials=mesh_mats,
               RestOnlyBones=[k for k,v in aliases.items() if by_name[v].props[0] not in weighted_ids],
               HiddenMeshes=[x for x in mesh_mats if x.startswith(('Kafka_Weapon_','Kafka_Rope_')) or x=='Kafka_HairShadow'],
               CoverageMeshes=['Kafka_Body_1','Kafka_Body_3'],CoatMesh='Kafka_Body_2',GlassMesh='Kafka_Glass',
               Files={str(p.relative_to(asset)).replace('\\','/'):hashlib.sha256(p.read_bytes()).hexdigest()
                      for p in sorted(asset.rglob('*')) if p.is_file()})
(root/'kafka-model-profile.json').write_text(json.dumps(profile,indent=2)+'\n',encoding='utf-8')
pose = next(x for x in objects if x.name=='Pose')
worlds = {n.child('Node').props[0]:np.array(n.child('Matrix').props[0]).reshape(4,4).T for n in pose.children if n.name=='PoseNode'}
def quaternion(r):
    k=np.array([[r[0,0]-r[1,1]-r[2,2],r[0,1]+r[1,0],r[0,2]+r[2,0],r[2,1]-r[1,2]],
                [r[0,1]+r[1,0],r[1,1]-r[0,0]-r[2,2],r[1,2]+r[2,1],r[0,2]-r[2,0]],
                [r[0,2]+r[2,0],r[1,2]+r[2,1],r[2,2]-r[0,0]-r[1,1],r[1,0]-r[0,1]],
                [r[2,1]-r[1,2],r[0,2]-r[2,0],r[1,0]-r[0,1],np.trace(r)]])/3
    _,v=np.linalg.eigh(k);q=v[:,-1]
    if q[3]<0:q=-q
    return q.tolist()
target=[]
for key,value in aliases.items():
    m=worlds[by_name[value].props[0]]
    scale=np.linalg.norm(m[:3,:3],axis=0);rot=m[:3,:3]/scale
    assert np.linalg.det(rot)>.999 and np.max(np.abs(rot.T@rot-np.eye(3)))<1e-4
    target.append(dict(Model=key,Position=m[:3,3].tolist(),Rotation=quaternion(rot),Scale=scale.tolist()))
(root/'tests'/'kafka-rig-fixture.json').write_text(json.dumps(dict(Source=semantic['Source'],Target=target),indent=2)+'\n')
print('Profile: 22 bones,',len(mesh_mats),'meshes,',len(profile['Files']),'hashed files; rest-only:',profile['RestOnlyBones'])
