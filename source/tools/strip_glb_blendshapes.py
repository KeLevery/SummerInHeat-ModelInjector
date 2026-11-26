#!/usr/bin/env python3
"""Write a GLB copy with standard glTF morph targets removed.

This game's bundled TriLib merges morph targets from separate primitives into
Unity meshes. The supplied VRMs reuse target names between primitives, which
Unity rejects with "Blend shape name already exists". The game currently has
no VRM facial-expression controller, so strip morphs from the *game copy* while
preserving the original model archive and all base geometry, skin, and material
data. Unreferenced binary accessors remain intact to keep the operation simple
and lossless for every other GLB buffer reference.
"""

import argparse
import json
import struct
from pathlib import Path


MAGIC = 0x46546C67
JSON_CHUNK = 0x4E4F534A


def read_glb(path: Path):
    data = path.read_bytes()
    if len(data) < 20:
        raise ValueError(f"Truncated GLB header: {path}")
    magic, version, total_length = struct.unpack_from("<III", data, 0)
    if magic != MAGIC or version != 2 or total_length != len(data):
        raise ValueError(f"Invalid GLB v2 header/length: {path}")

    chunks = []
    cursor = 12
    while cursor < len(data):
        if cursor + 8 > len(data):
            raise ValueError(f"Truncated GLB chunk header: {path}")
        length, kind = struct.unpack_from("<II", data, cursor)
        cursor += 8
        end = cursor + length
        if end > len(data):
            raise ValueError(f"Truncated GLB chunk: {path}")
        chunks.append((kind, data[cursor:end]))
        cursor = end

    json_chunks = [i for i, (kind, _) in enumerate(chunks) if kind == JSON_CHUNK]
    if not json_chunks or json_chunks[0] != 0:
        raise ValueError(f"GLB JSON chunk is missing or not first: {path}")
    document = json.loads(chunks[0][1].decode("utf-8").rstrip(" \t\r\n\0"))
    return document, chunks


def strip_blendshapes(document):
    targets_removed = 0
    meshes_changed = 0
    for mesh in document.get("meshes", []):
        changed = bool(mesh.pop("weights", None))
        extras = mesh.get("extras")
        if isinstance(extras, dict) and extras.pop("targetNames", None) is not None:
            changed = True
            if not extras:
                mesh.pop("extras", None)
        for primitive in mesh.get("primitives", []):
            targets = primitive.pop("targets", None)
            if targets:
                targets_removed += len(targets)
                changed = True
        if changed:
            meshes_changed += 1

    for node in document.get("nodes", []):
        node.pop("weights", None)

    # Remove animation channels that would otherwise animate weights that no
    # longer exist; retain all transform channels and their referenced samplers.
    animations = document.get("animations", [])
    for animation in animations:
        samplers = animation.get("samplers", [])
        channels = animation.get("channels", [])
        kept = [channel for channel in channels
                if channel.get("target", {}).get("path") != "weights"]
        used = sorted({channel["sampler"] for channel in kept})
        remap = {old: new for new, old in enumerate(used)}
        for channel in kept:
            channel["sampler"] = remap[channel["sampler"]]
        animation["channels"] = kept
        animation["samplers"] = [samplers[index] for index in used]
    document["animations"] = [animation for animation in animations
                              if animation.get("channels")]
    if not document["animations"]:
        document.pop("animations", None)

    vrm = document.get("extensions", {}).get("VRM")
    if isinstance(vrm, dict):
        vrm.pop("blendShapeMaster", None)
    return targets_removed, meshes_changed


def write_glb(path: Path, document, chunks):
    compact = json.dumps(document, ensure_ascii=False,
                         separators=(",", ":")).encode("utf-8")
    compact += b" " * ((-len(compact)) % 4)
    chunks[0] = (JSON_CHUNK, compact)
    body = bytearray()
    for kind, chunk in chunks:
        body.extend(struct.pack("<II", len(chunk), kind))
        body.extend(chunk)
    output = struct.pack("<III", MAGIC, 2, 12 + len(body)) + body
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    document, chunks = read_glb(args.source)
    targets, meshes = strip_blendshapes(document)
    write_glb(args.destination, document, chunks)
    # Re-read to verify every primitive was cleaned and the new container closes.
    verified, _ = read_glb(args.destination)
    remaining = sum(len(primitive.get("targets", []))
                    for mesh in verified.get("meshes", [])
                    for primitive in mesh.get("primitives", []))
    if remaining:
        raise ValueError(f"Morph targets remain in output: {remaining}")
    print(f"Wrote {args.destination}: removed {targets} morph-target sets from "
          f"{meshes} meshes; preserved base geometry and binary buffer chunks.")


if __name__ == "__main__":
    main()
