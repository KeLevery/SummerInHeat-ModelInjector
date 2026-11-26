"""Read the shipped bundle without modifying it; export its authored skeleton.

Dependencies are installed locally under tools/python, not into the game.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import struct
import sys

sys.path.insert(0, str(Path(__file__).parent / "python"))
import numpy as np
import UnityPy

ASSET = "assets/data_assetbundle/model/chbase/dummybone.prefab"


def trs(position, rotation, scale):
    x, y, z, w = rotation
    q = np.array(rotation, dtype=float)
    q /= np.linalg.norm(q)
    x, y, z, w = q
    m = np.eye(4)
    m[:3, :3] = np.array([
        [1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)],
        [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)],
        [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)],
    ]) @ np.diag(scale)
    m[:3, 3] = position
    return m


def quat(m):
    # Eigenvector extraction is stable around 180-degree rotations.
    r = m[:3, :3] / np.linalg.norm(m[:3, :3], axis=0)
    k = np.array([
        [r[0,0]-r[1,1]-r[2,2], r[0,1]+r[1,0], r[0,2]+r[2,0], r[2,1]-r[1,2]],
        [r[0,1]+r[1,0], r[1,1]-r[0,0]-r[2,2], r[1,2]+r[2,1], r[0,2]-r[2,0]],
        [r[0,2]+r[2,0], r[1,2]+r[2,1], r[2,2]-r[0,0]-r[1,1], r[1,0]-r[0,1]],
        [r[2,1]-r[1,2], r[0,2]-r[2,0], r[1,0]-r[0,1], np.trace(r)],
    ]) / 3
    _, vectors = np.linalg.eigh(k)
    q = vectors[:, -1]
    if q[3] < 0:
        q = -q
    return q.tolist()


def xyz(v):
    return [v.x, v.y, v.z]


def record(model, game, path, matrix):
    return dict(Model=model, Game=game, Path=path,
                Position=matrix[:3, 3].tolist(), Rotation=quat(matrix),
                Scale=np.linalg.norm(matrix[:3, :3], axis=0).tolist())


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--game-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    project = Path(__file__).parent.parent
    definition = (project / "RigDefinition.cs").read_text(encoding="utf-8-sig")
    pairs = re.findall(r'new Joint\("([^"]+)", "([^"]+)"', definition)
    assert len(pairs) == 22
    bundle = args.game_root / "SummerInHeat_Data/Data/modeldata"
    env = UnityPy.load(str(bundle))
    roots = [v for k, v in env.container.items() if k == ASSET and v.type.name == "GameObject"]
    if len(roots) != 1:
        raise ValueError(f"Expected exactly one {ASSET}; got {len(roots)}")
    root = roots[0].read()
    transforms = [getattr(c, "component", c).read() for c in root.m_Component
                  if getattr(c, "component", c).type.name == "Transform"]
    assert len(transforms) == 1
    hs = [p.read() for p in transforms[0].m_Children if p.read().m_GameObject.read().m_Name == "HS_kiten"]
    if len(hs) != 1:
        raise ValueError("DummyBone must contain exactly one HS_kiten")
    matrices, paths = {}, {}

    def walk(t, parent_matrix, parent_path):
        name = t.m_GameObject.read().m_Name
        p, q, s = xyz(t.m_LocalPosition), t.m_LocalRotation, xyz(t.m_LocalScale)
        matrix = parent_matrix @ trs(p, [q.x,q.y,q.z,q.w], s)
        path = parent_path + "/" + name if parent_path else name
        if name in matrices:
            raise ValueError("Duplicate source bone " + name)
        matrices[name] = matrix
        paths[name] = path
        for child in t.m_Children:
            walk(child.read(), matrix, path)

    # Both export and runtime use HS_kiten as the pose coordinate root.
    for ptr in hs[0].m_Children:
        walk(ptr.read(), np.eye(4), "")
    source = [record(model, game, paths[game], matrices[game]) for model, game in pairs]
    fingers = []
    for side, tag in (("Left", "L"), ("Right", "R")):
        for digit, name in enumerate(("Thumb", "Index", "Middle", "Ring", "Pinky")):
            for segment in range(3):
                model = f"mixamorig:{side}Hand{name}{segment + 1}"
                game = f"bip01 {tag} Finger{digit}" + (str(segment) if segment else "")
                fingers.append(record(model, game, paths[game], matrices[game]))
    document = dict(SchemaVersion=1, BundleRelativePath="SummerInHeat_Data/Data/modeldata",
                    BundleSha256=hashlib.sha256(bundle.read_bytes()).hexdigest(),
                    AssetPath=ASSET, PoseRoot="HS_kiten", Bones=source, Fingers=fingers)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(document, ensure_ascii=False, indent=2), encoding="utf-8")

    # Independent fixtures from the real GLB, including its inverse bind matrices.
    raw = (args.game_root / "models/Soldier.glb").read_bytes()
    length = struct.unpack_from("<I", raw, 12)[0]
    gltf = json.loads(raw[20:20+length])
    binary_offset = 28 + length
    binary = raw[binary_offset:]
    nodes = gltf["nodes"]
    global_matrices = {}

    def gltf_walk(i, parent_matrix):
        node = nodes[i]
        matrix = parent_matrix @ trs(node.get("translation", [0,0,0]), node.get("rotation", [0,0,0,1]), node.get("scale", [1,1,1]))
        global_matrices[i] = matrix
        for child in node.get("children", []):
            gltf_walk(child, matrix)

    for i in gltf["scenes"][gltf.get("scene", 0)]["nodes"]:
        gltf_walk(i, np.eye(4))
    target_bind = {}
    for node_i, node in enumerate(nodes):
        if "skin" not in node:
            continue
        skin = gltf["skins"][node["skin"]]
        accessor = gltf["accessors"][skin["inverseBindMatrices"]]
        view = gltf["bufferViews"][accessor["bufferView"]]
        assert accessor["componentType"] == 5126 and accessor["type"] == "MAT4"
        offset = view.get("byteOffset", 0) + accessor.get("byteOffset", 0)
        for j, joint in enumerate(skin["joints"]):
            matrix = np.frombuffer(binary, dtype="<f4", count=16,
                                   offset=offset+j*view.get("byteStride", 64)).reshape(4,4,order="F")
            bind = global_matrices[node_i] @ np.linalg.inv(matrix)
            # GLTF -> Unity coordinate reflection. Unit conversion already resides in Character.
            reflection = np.diag([-1,1,1,1])
            bind = reflection @ bind @ reflection
            name = nodes[joint]["name"]
            if name in target_bind and not np.allclose(bind, target_bind[name], atol=2e-5):
                raise ValueError("Conflicting Soldier bind matrices " + name)
            target_bind[name] = bind
    fixture = dict(Source=source, Target=[record(model, game, model, target_bind[model]) for model, game in pairs])
    fixture_path = project / "tests/rig-fixture.json"
    fixture_path.parent.mkdir(parents=True, exist_ok=True)
    fixture_path.write_text(json.dumps(fixture, indent=2), encoding="utf-8")
    print(f"Exported {len(source)}/22 authored source bones from {ASSET}")
    print(f"Bundle SHA256 {document['BundleSha256']}")
    print(f"Validated {len(target_bind)} Soldier inverse bind matrices; wrote {fixture_path}")


if __name__ == "__main__":
    main()
