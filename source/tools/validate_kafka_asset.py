"""Validate the supplied FBX's authored hierarchy, skin and material evidence."""
import json
from pathlib import Path
import sys
import numpy as np
from inspect_fbx import read_fbx

asset=Path(sys.argv[1]); project=Path(__file__).resolve().parent.parent
profile=json.loads((project/'kafka-model-profile.json').read_text())
_,tree=read_fbx(asset/profile['ModelFile'])
objects=tree.child('Objects').children
by_id={x.props[0]:x for x in objects}
models={x.props[0]:x for x in objects if x.name=='Model'}
connections=tree.child('Connections').children
parents={c.props[1]:c.props[2] for c in connections if c.props[1] in models and c.props[2] in models}
children={}
for c in connections:children.setdefault(c.props[2],[]).append(c.props[1])
object_parents={c.props[1]:c.props[2] for c in connections}
pose=next(x for x in objects if x.name=='Pose')
worlds={x.child('Node').props[0]:np.array(x.child('Matrix').props[0]).reshape(4,4).T for x in pose.children if x.name=='PoseNode'}
checks=0
def check(ok,message):
    global checks
    checks+=1
    if not ok:raise ValueError(message)

check(not any(x.name.startswith('Animation') for x in objects),'Static hierarchy has animation')
check(len(worlds)==len(models)==363,'RestPose must cover every authored node')
computed={}
def world(node_id):
    if node_id in computed:return computed[node_id]
    n=models[node_id];p={x.props[0]:x.props[4:] for x in n.child('Properties70').children}
    x,y,z=np.radians(p.get('Lcl Rotation',[0,0,0]));cx,cy,cz=np.cos([x,y,z]);sx,sy,sz=np.sin([x,y,z])
    rx=np.array([[1,0,0],[0,cx,-sx],[0,sx,cx]])
    ry=np.array([[cy,0,sy],[0,1,0],[-sy,0,cy]])
    rz=np.array([[cz,-sz,0],[sz,cz,0],[0,0,1]])
    local=np.eye(4);local[:3,:3]=rz@ry@rx@np.diag(p.get('Lcl Scaling',[1,1,1]));local[:3,3]=p.get('Lcl Translation',[0,0,0])
    result=(world(parents[node_id]) if node_id in parents else np.eye(4))@local
    check(np.max(np.abs(result-worlds[node_id]))<2e-4,'Hierarchy/RestPose mismatch '+str(n.props[1]))
    computed[node_id]=result
    return result
for node_id in models:world(node_id)
hidden_prop_bind_differences=[]
for cluster in (x for x in objects if x.name=='Deformer' and x.props[2]=='Cluster'):
    node_id=next(x for x in children[cluster.props[0]] if x in models)
    link=np.array(cluster.child('TransformLink').props[0]).reshape(4,4).T
    difference=np.max(np.abs(link-worlds[node_id]))
    geometry=by_id[object_parents[object_parents[cluster.props[0]]]]
    mesh_name=geometry.props[1].split('\x00')[0]
    if difference>=2e-4 and mesh_name in profile['HiddenMeshes']:
        hidden_prop_bind_differences.append(str(cluster.props[1]))
    else:
        check(difference<2e-4,'Visible skin link/RestPose mismatch '+str(cluster.props[1]))
for model in (x for x in models.values() if x.props[2]=='Mesh'):
    name=model.props[1].split('\x00')[0]
    geometry=next(by_id[x] for x in children[model.props[0]] if by_id[x].name=='Geometry')
    vertex_count=len(geometry.child('Vertices').props[0])//3
    weights=np.zeros(vertex_count)
    skin=next(by_id[x] for x in children[geometry.props[0]] if by_id[x].name=='Deformer' and by_id[x].props[2]=='Skin')
    for cluster_id in children[skin.props[0]]:
        cluster=by_id[cluster_id]
        if cluster.child('Indexes') is None:
            check(cluster.child('Weights') is None,'Partially missing empty-cluster data '+name)
            continue
        indices=np.array(cluster.child('Indexes').props[0]);values=np.array(cluster.child('Weights').props[0])
        check(np.all((indices>=0)&(indices<vertex_count)) and np.all(np.isfinite(values)) and np.all(values>=0),'Invalid skin weights '+name)
        np.add.at(weights,indices,values)
    check(np.max(np.abs(weights-1))<1e-4,'Incomplete skin weight coverage '+name)
    if name in profile['HiddenMeshes']:continue
    for material in profile['MeshMaterials'][name]:
        j=json.loads((asset/'Materials'/(material+'.json')).read_text())
        texture=j['m_SavedProperties']['m_TexEnvs']['_MainTex']['m_Texture']['Name']
        check((asset/'Textures'/(texture+'.png')).is_file(),'Missing diffuse '+texture)
print(f'PASS: {checks} supplied-FBX structural assertions: 363 rest nodes, visible cluster bind links, normalized vertex weights and visible material textures. No Unity runtime claims.')
print('Excluded from character binding: hidden weapon prop bind/rest differences:',len(hidden_prop_bind_differences))
