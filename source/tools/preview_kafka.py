"""Offline orthographic FBX texture preview; not a Unity/game render."""
import argparse
import json
import math
from pathlib import Path
import sys
sys.path.insert(0, str(Path(__file__).parent / 'python'))
import numpy as np
from PIL import Image, ImageDraw
from inspect_fbx import read_fbx


def load_meshes(path):
    _, root = read_fbx(path)
    objects = root.child('Objects').children
    by_id = {n.props[0]: n for n in objects}
    children = {}
    for c in root.child('Connections').children:
        children.setdefault(c.props[2], []).append(c.props[1])
    pose = next(x for x in objects if x.name == 'Pose')
    worlds = {x.child('Node').props[0]: np.array(x.child('Matrix').props[0]).reshape(4,4).T
              for x in pose.children if x.name == 'PoseNode'}
    result = []
    textures = {}
    for model in objects:
        if model.name != 'Model' or model.props[2] != 'Mesh':
            continue
        name = model.props[1].split('\x00')[0]
        if name.startswith(('Kafka_Weapon_', 'Kafka_Rope_')) or name == 'Kafka_HairShadow':
            continue
        attached = [by_id[x] for x in children[model.props[0]]]
        geo = next(x for x in attached if x.name == 'Geometry')
        materials = [x.props[1].split('\x00')[0] for x in attached if x.name == 'Material']
        points = np.array(geo.child('Vertices').props[0]).reshape(-1,3)
        points = (worlds[model.props[0]] @ np.column_stack((points,np.ones(len(points)))).T).T[:,:3]
        corners = np.array(geo.child('PolygonVertexIndex').props[0])
        assert len(corners)%3 == 0 and np.all(corners[2::3] < 0), 'Only triangulated FBX supported'
        corners = np.where(corners < 0, -corners-1, corners)
        uv_node = geo.child('LayerElementUV')
        uv = np.array(uv_node.child('UV').props[0]).reshape(-1,2)
        mapping = uv_node.child('MappingInformationType').props[0]
        ref = uv_node.child('ReferenceInformationType').props[0]
        if ref == 'IndexToDirect':
            uv = uv[np.array(uv_node.child('UVIndex').props[0])]
        else:
            assert ref == 'Direct'
        if mapping in ('ByVertice', 'ByControlPoint'):
            uv = uv[corners]
        else:
            assert mapping == 'ByPolygonVertex', mapping
        mat_node = geo.child('LayerElementMaterial')
        mat_indices = np.array(mat_node.child('Materials').props[0])
        if mat_node.child('MappingInformationType').props[0] == 'AllSame':
            mat_indices = np.full(len(corners)//3, mat_indices[0])
        for material in materials:
            if material in textures:
                continue
            data = json.loads((path.parent/'Materials'/(material+'.json')).read_text())
            texname = data['m_SavedProperties']['m_TexEnvs']['_MainTex']['m_Texture']['Name']
            textures[material] = np.array(Image.open(path.parent/'Textures'/(texname+'.png')).convert('RGB'))
        result.append(dict(name=name, points=points, triangles=corners.reshape(-1,3),
                           uv=uv.reshape(-1,3,2), materials=materials, material_indices=mat_indices))
    return result, textures


def render(meshes, textures, angle, only=None, size=480):
    image = np.full((size,size,3), (230,233,238), dtype=np.uint8)
    depth = np.full((size,size), -np.inf)
    a=math.radians(angle)
    rotate=np.array([[math.cos(a),0,math.sin(a)],[0,1,0],[-math.sin(a),0,math.cos(a)]])
    full=np.concatenate([m['points']@rotate.T for m in meshes])
    lo,hi=full.min(axis=0),full.max(axis=0)
    scale=(size-30)/max(hi[0]-lo[0],hi[1]-lo[1])
    for mesh in meshes:
        if only and mesh['name'] not in only:
            continue
        points=mesh['points']@rotate.T
        points[:,0]=(points[:,0]-(lo[0]+hi[0])/2)*scale+size/2
        points[:,1]=size-15-(points[:,1]-lo[1])*scale
        for ti, indices in enumerate(mesh['triangles']):
            p=points[indices]
            x0=max(0,int(np.floor(p[:,0].min()))); x1=min(size-1,int(np.ceil(p[:,0].max())))
            y0=max(0,int(np.floor(p[:,1].min()))); y1=min(size-1,int(np.ceil(p[:,1].max())))
            if x1<x0 or y1<y0:
                continue
            det=(p[1,1]-p[2,1])*(p[0,0]-p[2,0])+(p[2,0]-p[1,0])*(p[0,1]-p[2,1])
            if abs(det)<1e-8:
                continue
            yy,xx=np.mgrid[y0:y1+1,x0:x1+1];xx=xx+.5;yy=yy+.5
            w0=((p[1,1]-p[2,1])*(xx-p[2,0])+(p[2,0]-p[1,0])*(yy-p[2,1]))/det
            w1=((p[2,1]-p[0,1])*(xx-p[2,0])+(p[0,0]-p[2,0])*(yy-p[2,1]))/det
            w2=1-w0-w1
            z=w0*p[0,2]+w1*p[1,2]+w2*p[2,2]
            mask=(w0>=0)&(w1>=0)&(w2>=0)&(z>depth[y0:y1+1,x0:x1+1])
            if not np.any(mask):
                continue
            uv=w0[...,None]*mesh['uv'][ti,0]+w1[...,None]*mesh['uv'][ti,1]+w2[...,None]*mesh['uv'][ti,2]
            tex=textures[mesh['materials'][mesh['material_indices'][ti]]]
            tx=np.clip((uv[:,:,0]*(tex.shape[1]-1)).astype(int),0,tex.shape[1]-1)
            ty=np.clip(((1-uv[:,:,1])*(tex.shape[0]-1)).astype(int),0,tex.shape[0]-1)
            image[y0:y1+1,x0:x1+1][mask]=tex[ty,tx][mask]
            depth[y0:y1+1,x0:x1+1][mask]=z[mask]
    return Image.fromarray(image)


if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('fbx');p.add_argument('output');args=p.parse_args()
    meshes,textures=load_meshes(Path(args.fbx))
    views=[('Full front',0,None),('Full back',180,None),('Body 1 only',0,{'Kafka_Body_1'}),
           ('Body 2 only',0,{'Kafka_Body_2'}),('Body 3 only',0,{'Kafka_Body_3'})]
    sheet=Image.new('RGB',(480*len(views),515),'white');draw=ImageDraw.Draw(sheet)
    for i,(label,angle,only) in enumerate(views):
        sheet.paste(render(meshes,textures,angle,only),(480*i,25));draw.text((480*i+10,5),label,fill='black')
    sheet.save(args.output)
    print(args.output)
