"""Read shipped facial clips and skeleton. Never modify game assets.

Usage: python inspect_native_expressions.py --deps <UnityPy directory>
"""
import argparse
import json
import struct
import sys
import zlib
from pathlib import Path


def curve_values(clip, time=0):
    data = clip['m_MuscleClip']['m_Clip']['data']
    streamed = data['m_StreamedClip']
    raw = struct.pack('<%dI' % len(streamed['data']), *streamed['data'])
    values = {}
    offset = 0
    while offset < len(raw):
        when, count = struct.unpack_from('<fi', raw, offset)
        offset += 8
        for _ in range(count):
            index, a, b, c, d = struct.unpack_from('<i4f', raw, offset)
            offset += 20
            if when <= time:
                values[index] = d
    dense = data['m_DenseClip']
    begin = streamed['curveCount']
    frame = min(max(0, round(time * dense['m_SampleRate'])), dense['m_FrameCount'] - 1)
    for i in range(dense['m_CurveCount']):
        values[begin+i] = dense['m_SampleArray'][frame*dense['m_CurveCount']+i]
    begin += dense['m_CurveCount']
    for i, v in enumerate(data.get('m_ConstantClip', {}).get('data', [])):
        values[begin+i] = v
    result = []
    index = 0
    for binding in clip['m_ClipBindingConstant']['genericBindings']:
        size = {1: 3, 2: 4, 3: 3, 4: 3}.get(binding['attribute'], 1) if binding['typeID'] == 4 else 1
        result.append((binding, [values.get(index+i, 0) for i in range(size)]))
        index += size
    return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--deps', required=True)
    args = parser.parse_args()
    sys.path.insert(0, args.deps)
    import UnityPy
    project = Path(__file__).resolve().parents[2]
    game = project.parent
    env = UnityPy.load(str(game/'SummerInHeat_Data/Data/modeldata'))
    root = next(v.read() for k, v in env.container.items() if k.endswith('/dummybone.prefab'))
    transform = next(c.component.read() for c in root.m_Component if c.component.type.name == 'Transform')
    paths = {}
    rest = {}
    def walk(t, path):
        name = t.m_GameObject.read().m_Name
        parts = path + [name]
        for i in range(len(parts)):
            paths[zlib.crc32('/'.join(parts[i:]).encode())] = name
        if name.startswith('HS_mouth'):
            rest[name] = [t.m_LocalPosition.x, t.m_LocalPosition.y, t.m_LocalPosition.z]
        for child in t.m_Children:
            walk(child.read(), parts)
    walk(transform, [])
    clips = json.loads((project/'validation/native-expression-clips.json').read_text())
    result = {}
    for clip in clips:
        name = clip['m_Name']
        if not name.startswith('Custom_MO'):
            continue
        poses = []
        for time in [0, clip['m_MuscleClip']['m_StopTime']]:
            pose = dict(rest)
            for binding, value in curve_values(clip, time):
                bone = paths.get(binding['path'])
                if binding['typeID'] == 4 and binding['attribute'] == 1 and bone in rest:
                    pose[bone] = value
            poses.append(pose)
        result[name] = poses
        p = poses[0]
        print(name, 'upper', p['HS_mouth01'], 'lower', p['HS_mouth20'], 'corner', p['HS_mouth11'])
    (project/'validation/native-mouth-poses.json').write_text(json.dumps(result, indent=2), encoding='utf-8')


if __name__ == '__main__':
    main()
