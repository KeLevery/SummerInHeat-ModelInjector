"""Read-only binary FBX inventory. Never executes archive content."""
import argparse
import collections
import json
from pathlib import Path
import struct
import zlib


class Node:
    def __init__(self, name, props, children):
        self.name, self.props, self.children = name, props, children

    def child(self, name):
        return next((x for x in self.children if x.name == name), None)


def read_fbx(path):
    data = Path(path).read_bytes()
    if data[:23] != b'Kaydara FBX Binary  \x00\x1a\x00':
        raise ValueError('Not binary FBX')
    version, = struct.unpack_from('<I', data, 23)
    wide = version >= 7500
    offset = 27

    def unpack(fmt):
        nonlocal offset
        value = struct.unpack_from('<' + fmt, data, offset)
        offset += struct.calcsize('<' + fmt)
        return value

    def prop():
        nonlocal offset
        kind = chr(data[offset]); offset += 1
        scalar = dict(Y='h', C='?', I='i', F='f', D='d', L='q')
        if kind in scalar:
            return unpack(scalar[kind])[0]
        if kind in ('S', 'R'):
            size, = unpack('I')
            raw = data[offset:offset+size]; offset += size
            return raw.decode('utf-8', errors='replace') if kind == 'S' else raw
        if kind in 'fdlibc':
            count, encoding, size = unpack('III')
            raw = data[offset:offset+size]; offset += size
            if encoding == 1:
                raw = zlib.decompress(raw)
            elif encoding != 0:
                raise ValueError('Unknown array encoding')
            fmt = dict(f='f', d='d', l='q', i='i', b='?', c='b')[kind]
            if len(raw) != count * struct.calcsize(fmt):
                raise ValueError('FBX array length mismatch')
            return list(struct.unpack('<' + str(count) + fmt, raw))
        raise ValueError('Unknown property ' + kind)

    def node():
        nonlocal offset
        end, count, size = unpack('QQQ' if wide else 'III')
        name_len, = unpack('B')
        if end == 0:
            return None
        name = data[offset:offset+name_len].decode('utf-8'); offset += name_len
        start = offset
        props = [prop() for _ in range(count)]
        if offset != start + size:
            raise ValueError('Property boundary mismatch')
        children = []
        while offset < end:
            item = node()
            if item is None:
                break
            children.append(item)
        if offset != end:
            raise ValueError('Node boundary mismatch')
        return Node(name, props, children)

    nodes = []
    while offset < len(data):
        item = node()
        if item is None:
            break
        nodes.append(item)
    return version, Node('Root', [], nodes)


def inventory(path):
    version, root = read_fbx(path)
    objects = root.child('Objects').children
    connections = root.child('Connections').children
    by_id = {n.props[0]: n for n in objects}
    parents = collections.defaultdict(list)
    children = collections.defaultdict(list)
    for c in connections:
        parents[c.props[1]].append(c.props[2])
        children[c.props[2]].append(c.props[1])
    def label(n):
        return str(n.props[1]).split('\x00')[0] if n and len(n.props) > 1 else None
    def info(n):
        r = dict(id=n.props[0], name=label(n), kind=n.props[2] if len(n.props)>2 else '',
                 parents=[label(by_id.get(i)) for i in parents[n.props[0]]],
                 children=[label(by_id.get(i)) for i in children[n.props[0]]])
        for child in n.children:
            if child.name == 'Properties70':
                r['properties'] = {x.props[0]: x.props[4:] for x in child.children}
            elif child.name in ('Vertices', 'PolygonVertexIndex', 'Indexes', 'Weights', 'Normals', 'UV'):
                r[child.name + 'Count'] = len(child.props[0])
            elif child.name in ('Transform', 'TransformLink', 'FileName', 'RelativeFilename'):
                r[child.name] = child.props
        return r
    return dict(version=version, counts=dict(collections.Counter(x.name for x in objects)),
                settings={x.props[0]: x.props[4:] for x in root.child('GlobalSettings').child('Properties70').children},
                models=[info(x) for x in objects if x.name == 'Model'],
                geometry=[info(x) for x in objects if x.name == 'Geometry'],
                materials=[info(x) for x in objects if x.name == 'Material'],
                textures=[info(x) for x in objects if x.name in ('Texture', 'Video')],
                skins=[info(x) for x in objects if x.name == 'Deformer'])


if __name__ == '__main__':
    p = argparse.ArgumentParser()
    p.add_argument('path'); p.add_argument('--output', required=True)
    args = p.parse_args()
    result = inventory(args.path)
    Path(args.output).write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({k: result[k] for k in ('version', 'counts', 'settings')}))
    for model in result['models']:
        print(model['kind'], model['name'], 'parent=', model['parents'])
