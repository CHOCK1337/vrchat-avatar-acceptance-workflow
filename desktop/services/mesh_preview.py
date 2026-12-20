"""Pure-stdlib offline 3D mesh parser (.obj, ASCII .fbx, binary .fbx) for WebGL2 preview."""
from __future__ import annotations

import math
from pathlib import Path
import re
import struct
import zlib

MAX_FILE_BYTES = 80 * 1024 * 1024


def _triangulate_face(face_indices: list[int]) -> list[tuple[int, int, int]]:
    if len(face_indices) < 3:
        return []
    out: list[tuple[int, int, int]] = []
    a = face_indices[0]
    for i in range(1, len(face_indices) - 1):
        out.append((a, face_indices[i], face_indices[i + 1]))
    return out


def _compute_normals(positions: list[float], indices: list[int]) -> list[float]:
    n_verts = len(positions) // 3
    normals = [0.0] * (n_verts * 3)
    for t in range(0, len(indices), 3):
        i0, i1, i2 = indices[t], indices[t + 1], indices[t + 2]
        x0, y0, z0 = positions[i0 * 3], positions[i0 * 3 + 1], positions[i0 * 3 + 2]
        x1, y1, z1 = positions[i1 * 3], positions[i1 * 3 + 1], positions[i1 * 3 + 2]
        x2, y2, z2 = positions[i2 * 3], positions[i2 * 3 + 1], positions[i2 * 3 + 2]
        ux, uy, uz = x1 - x0, y1 - y0, z1 - z0
        vx, vy, vz = x2 - x0, y2 - y0, z2 - z0
        nx = uy * vz - uz * vy
        ny = uz * vx - ux * vz
        nz = ux * vy - uy * vx
        for idx in (i0, i1, i2):
            base = idx * 3
            normals[base] += nx
            normals[base + 1] += ny
            normals[base + 2] += nz

    for i in range(n_verts):
        base = i * 3
        nx, ny, nz = normals[base], normals[base + 1], normals[base + 2]
        length = math.sqrt(nx * nx + ny * ny + nz * nz)
        if length > 1e-12:
            normals[base] = nx / length
            normals[base + 1] = ny / length
            normals[base + 2] = nz / length
        else:
            normals[base] = 0.0
            normals[base + 1] = 1.0
            normals[base + 2] = 0.0
    return normals


def _finalize_mesh(
    name: str,
    fmt: str,
    positions: list[float],
    normals: list[float] | None,
    triangles: list[tuple[int, int, int]],
    *,
    max_tris: int,
    submeshes: int,
    blendshapes: int,
    bones: int,
    materials: list[str],
) -> dict:
    if not positions or not triangles:
        raise ValueError("未在模型文件中找到可预览的三角面几何数据")

    source_triangles = len(triangles)
    truncated = False
    if source_triangles > max_tris:
        step = source_triangles / float(max_tris)
        triangles = [triangles[int(i * step)] for i in range(max_tris)]
        truncated = True

    n_src_verts = len(positions) // 3
    valid_tris: list[tuple[int, int, int]] = []
    for a, b, c in triangles:
        if 0 <= a < n_src_verts and 0 <= b < n_src_verts and 0 <= c < n_src_verts:
            valid_tris.append((a, b, c))
    if not valid_tris:
        raise ValueError("模型三角面索引超出顶点范围")

    # Compact to only referenced vertices if truncated or large
    remap: dict[int, int] = {}
    compact_pos: list[float] = []
    compact_norm: list[float] = []
    has_src_norm = normals is not None and len(normals) == len(positions)
    indices: list[int] = []

    for tri in valid_tris:
        for vi in tri:
            mapped = remap.get(vi)
            if mapped is None:
                mapped = len(remap)
                remap[vi] = mapped
                base = vi * 3
                compact_pos.extend((positions[base], positions[base + 1], positions[base + 2]))
                if has_src_norm and normals is not None:
                    compact_norm.extend((normals[base], normals[base + 1], normals[base + 2]))
            indices.append(mapped)

    if not has_src_norm:
        compact_norm = _compute_normals(compact_pos, indices)

    xs = compact_pos[0::3]
    ys = compact_pos[1::3]
    zs = compact_pos[2::3]
    min_x, max_x = min(xs), max(xs)
    min_y, max_y = min(ys), max(ys)
    min_z, max_z = min(zs), max(zs)
    cx = (min_x + max_x) * 0.5
    cy = (min_y + max_y) * 0.5
    cz = (min_z + max_z) * 0.5
    span = max(max_x - min_x, max_y - min_y, max_z - min_z, 1e-6)
    scale = 2.0 / span

    norm_pos: list[float] = []
    for i in range(0, len(compact_pos), 3):
        norm_pos.append(round((compact_pos[i] - cx) * scale, 5))
        norm_pos.append(round((compact_pos[i + 1] - cy) * scale, 5))
        norm_pos.append(round((compact_pos[i + 2] - cz) * scale, 5))

    rounded_norm = [round(v, 5) for v in compact_norm]
    half_x = (max_x - min_x) * 0.5 * scale
    half_y = (max_y - min_y) * 0.5 * scale
    half_z = (max_z - min_z) * 0.5 * scale
    radius = round(math.sqrt(half_x * half_x + half_y * half_y + half_z * half_z), 5)

    return {
        "name": name,
        "format": fmt,
        "positions": norm_pos,
        "normals": rounded_norm,
        "indices": indices,
        "bounds": {
            "min": [round(-half_x, 5), round(-half_y, 5), round(-half_z, 5)],
            "max": [round(half_x, 5), round(half_y, 5), round(half_z, 5)],
            "center": [0.0, 0.0, 0.0],
            "radius": radius,
        },
        "stats": {
            "vertices": len(norm_pos) // 3,
            "triangles": len(indices) // 3,
            "source_triangles": source_triangles,
            "truncated": truncated,
            "submeshes": max(1, submeshes),
            "blendshapes": blendshapes,
            "bones": bones,
            "materials": materials[:32],
        },
    }


def _parse_obj(path: Path, max_tris: int) -> dict:
    raw_pos: list[float] = []
    raw_norm: list[float] = []
    out_pos: list[float] = []
    out_norm: list[float] = []
    has_any_normal = False
    vert_cache: dict[tuple[int, int], int] = {}
    triangles: list[tuple[int, int, int]] = []
    submeshes = 0
    materials: list[str] = []

    with path.open("r", encoding="utf-8-sig", errors="replace") as fh:
        for line in fh:
            s = line.strip()
            if not s or s.startswith("#"):
                continue
            parts = s.split()
            tag = parts[0]
            if tag == "v" and len(parts) >= 4:
                raw_pos.extend((float(parts[1]), float(parts[2]), float(parts[3])))
            elif tag == "vn" and len(parts) >= 4:
                raw_norm.extend((float(parts[1]), float(parts[2]), float(parts[3])))
            elif tag == "usemtl" and len(parts) >= 2:
                mtl = " ".join(parts[1:])
                if mtl not in materials:
                    materials.append(mtl)
                submeshes += 1
            elif tag in ("g", "o") and submeshes == 0:
                submeshes = 1
            elif tag == "f" and len(parts) >= 4:
                n_v = len(raw_pos) // 3
                n_n = len(raw_norm) // 3
                face_ids: list[int] = []
                for token in parts[1:]:
                    segs = token.split("/")
                    vi = int(segs[0])
                    vi = vi - 1 if vi > 0 else n_v + vi
                    ni = -1
                    if len(segs) >= 3 and segs[2]:
                        ni = int(segs[2])
                        ni = ni - 1 if ni > 0 else n_n + ni
                        has_any_normal = True
                    key = (vi, ni)
                    mapped = vert_cache.get(key)
                    if mapped is None:
                        if not (0 <= vi < n_v):
                            face_ids = []
                            break
                        mapped = len(vert_cache)
                        vert_cache[key] = mapped
                        vb = vi * 3
                        out_pos.extend((raw_pos[vb], raw_pos[vb + 1], raw_pos[vb + 2]))
                        if 0 <= ni < n_n:
                            nb = ni * 3
                            out_norm.extend((raw_norm[nb], raw_norm[nb + 1], raw_norm[nb + 2]))
                        else:
                            out_norm.extend((0.0, 0.0, 0.0))
                    face_ids.append(mapped)
                triangles.extend(_triangulate_face(face_ids))

    return _finalize_mesh(
        path.name,
        "obj",
        out_pos,
        out_norm if has_any_normal else None,
        triangles,
        max_tris=max_tris,
        submeshes=submeshes,
        blendshapes=0,
        bones=0,
        materials=materials,
    )


def _decode_fbx_array(data: bytes, offset: int) -> tuple[list, int]:
    type_code = chr(data[offset])
    offset += 1
    if type_code in ("f", "d", "l", "i", "b", "c"):
        arr_len, encoding, comp_len = struct.unpack_from("<III", data, offset)
        offset += 12
        raw = data[offset:offset + comp_len]
        offset += comp_len
        if encoding == 1:
            raw = zlib.decompress(raw)
        elif encoding != 0:
            raise ValueError(f"不支持的 FBX 数组压缩格式: {encoding}")
        fmt_map = {"f": "f", "d": "d", "l": "q", "i": "i", "b": "B", "c": "B"}
        item_fmt = fmt_map[type_code]
        values = list(struct.unpack_from(f"<{arr_len}{item_fmt}", raw, 0))
        return values, offset
    raise ValueError(f"不支持的 FBX 数组类型: {type_code}")


def _skip_fbx_prop(data: bytes, offset: int) -> tuple[object, int]:
    t = chr(data[offset])
    offset += 1
    if t == "Y":
        return struct.unpack_from("<h", data, offset)[0], offset + 2
    if t == "C":
        return data[offset] != 0, offset + 1
    if t == "I":
        return struct.unpack_from("<i", data, offset)[0], offset + 4
    if t == "F":
        return struct.unpack_from("<f", data, offset)[0], offset + 4
    if t == "D":
        return struct.unpack_from("<d", data, offset)[0], offset + 8
    if t == "L":
        return struct.unpack_from("<q", data, offset)[0], offset + 8
    if t in ("S", "R"):
        length = struct.unpack_from("<I", data, offset)[0]
        offset += 4
        payload = data[offset:offset + length]
        offset += length
        return (payload.decode("utf-8", errors="replace") if t == "S" else payload), offset
    if t in ("f", "d", "l", "i", "b", "c"):
        return _decode_fbx_array(data, offset - 1)
    raise ValueError(f"未知的 FBX 属性类型: {t}")


def _parse_fbx_node(data: bytes, offset: int, is_64bit: bool) -> tuple[tuple[str, list, list] | None, int]:
    hdr_size = 25 if is_64bit else 13
    if offset + hdr_size > len(data):
        return None, len(data)
    if is_64bit:
        end_offset, num_props, prop_list_len, name_len = struct.unpack_from("<QQQB", data, offset)
    else:
        end_offset, num_props, prop_list_len, name_len = struct.unpack_from("<IIIB", data, offset)
    if end_offset == 0:
        return None, offset + hdr_size

    pos = offset + hdr_size
    name = data[pos:pos + name_len].decode("ascii", errors="replace")
    pos += name_len

    # Only fully decode arrays for nodes we care about to stay fast & light on RAM
    capture_arrays = name in ("Vertices", "PolygonVertexIndex")
    props: list = []
    if capture_arrays:
        for _ in range(num_props):
            val, pos = _skip_fbx_prop(data, pos)
            props.append(val)
    else:
        # Read small scalar string props for Material/Model/Deformer metadata
        prop_end = pos + prop_list_len
        if name in ("Geometry", "Model", "Material", "Deformer"):
            for _ in range(num_props):
                if pos >= prop_end:
                    break
                val, pos = _skip_fbx_prop(data, pos)
                props.append(val)
        pos = prop_end

    children: list = []
    if name in ("Objects", "Geometry"):
        while pos < end_offset:
            child, pos = _parse_fbx_node(data, pos, is_64bit)
            if child is None:
                break
            children.append(child)
    return (name, props, children), end_offset


def _parse_fbx_polygons(poly_idx: list[int]) -> list[tuple[int, int, int]]:
    tris: list[tuple[int, int, int]] = []
    face: list[int] = []
    for raw in poly_idx:
        if raw < 0:
            face.append(-raw - 1)
            tris.extend(_triangulate_face(face))
            face = []
        else:
            face.append(raw)
    return tris


def _parse_fbx_binary(path: Path, data: bytes, max_tris: int) -> dict:
    version = struct.unpack_from("<I", data, 23)[0]
    is_64bit = version >= 7500
    offset = 27
    positions: list[float] = []
    triangles: list[tuple[int, int, int]] = []
    submeshes = 0
    blendshapes = 0
    bones = 0
    materials: list[str] = []

    while offset < len(data):
        node, offset = _parse_fbx_node(data, offset, is_64bit)
        if node is None:
            break
        n_name, _, children = node
        if n_name != "Objects":
            continue
        for c_name, c_props, c_children in children:
            if c_name == "Geometry":
                verts: list[float] = []
                poly_idx: list[int] = []
                for g_name, g_props, _ in c_children:
                    if g_name == "Vertices" and g_props and isinstance(g_props[0], list):
                        verts = [float(x) for x in g_props[0]]
                    elif g_name == "PolygonVertexIndex" and g_props and isinstance(g_props[0], list):
                        poly_idx = [int(x) for x in g_props[0]]
                if verts and poly_idx:
                    base_vert = len(positions) // 3
                    positions.extend(verts)
                    for a, b, c in _parse_fbx_polygons(poly_idx):
                        triangles.append((base_vert + a, base_vert + b, base_vert + c))
                    submeshes += 1
            elif c_name == "Model":
                if len(c_props) >= 3 and str(c_props[2]).lower() == "limbnode":
                    bones += 1
            elif c_name == "Deformer":
                if len(c_props) >= 3 and str(c_props[2]) == "BlendShapeChannel":
                    blendshapes += 1
            elif c_name == "Material":
                if len(c_props) >= 2 and isinstance(c_props[1], str):
                    mname = c_props[1].split("\x00", 1)[0].strip()
                    if mname and mname not in materials:
                        materials.append(mname)

    return _finalize_mesh(
        path.name,
        "fbx-binary",
        positions,
        None,
        triangles,
        max_tris=max_tris,
        submeshes=submeshes,
        blendshapes=blendshapes,
        bones=bones,
        materials=materials,
    )


def _extract_ascii_block(text: str, start_idx: int) -> str:
    depth = 0
    for i in range(start_idx, len(text)):
        ch = text[i]
        if ch == "{":
            depth += 1
        elif ch == "}":
            depth -= 1
            if depth == 0:
                return text[start_idx:i + 1]
    return text[start_idx:]


def _parse_fbx_ascii(path: Path, text: str, max_tris: int) -> dict:
    positions: list[float] = []
    triangles: list[tuple[int, int, int]] = []
    submeshes = 0
    geom_re = re.compile(r'Geometry:\s*\d+,\s*"[^"]*",\s*"Mesh"\s*\{')
    for m in geom_re.finditer(text):
        block = _extract_ascii_block(text, m.end() - 1)
        vm = re.search(r"Vertices:\s*\*(\d+)\s*\{\s*a:\s*([^}]+)\}", block, re.S)
        pm = re.search(r"PolygonVertexIndex:\s*\*(\d+)\s*\{\s*a:\s*([^}]+)\}", block, re.S)
        if not vm or not pm:
            continue
        verts = [float(x) for x in re.findall(r"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?", vm.group(2))]
        poly_idx = [int(x) for x in re.findall(r"-?\d+", pm.group(2))]
        if verts and poly_idx:
            base_vert = len(positions) // 3
            positions.extend(verts)
            for a, b, c in _parse_fbx_polygons(poly_idx):
                triangles.append((base_vert + a, base_vert + b, base_vert + c))
            submeshes += 1

    blendshapes = len(re.findall(r'Deformer:\s*\d+,\s*"[^"]*",\s*"BlendShapeChannel"', text))
    bones = len(re.findall(r'Model:\s*\d+,\s*"[^"]*",\s*"LimbNode"', text))
    materials: list[str] = []
    for mm in re.finditer(r'Material:\s*\d+,\s*"Material::([^"]+)"', text):
        val = mm.group(1).strip()
        if val and val not in materials:
            materials.append(val)

    return _finalize_mesh(
        path.name,
        "fbx-ascii",
        positions,
        None,
        triangles,
        max_tris=max_tris,
        submeshes=submeshes,
        blendshapes=blendshapes,
        bones=bones,
        materials=materials,
    )


def parse_mesh_file(path: Path, max_tris: int = 60000) -> dict:
    if not path.is_file():
        raise FileNotFoundError(f"模型文件不存在: {path}")
    size = path.stat().st_size
    if size > MAX_FILE_BYTES:
        raise ValueError(f"模型文件超过 80 MiB 预览上限（当前 {size / (1024 * 1024):.1f} MiB）")
    max_tris = max(500, min(120000, int(max_tris)))
    ext = path.suffix.lower()
    if ext == ".obj":
        return _parse_obj(path, max_tris)
    if ext == ".fbx":
        data = path.read_bytes()
        if data.startswith(b"Kaydara FBX Binary  \x00"):
            return _parse_fbx_binary(path, data, max_tris)
        return _parse_fbx_ascii(path, data.decode("utf-8", errors="replace"), max_tris)
    raise ValueError(f"暂不支持在线 3D 预览此格式: {ext}（支持 .obj / .fbx）")
