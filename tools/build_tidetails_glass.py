"""Bake Tidetails tank lids and retreat windows as timbermesh artwork."""
import math
import os
import struct
import sys
import zlib

TB = os.path.join(os.environ.get("TEMP", ""), "tb_research")
sys.path.insert(0, TB)

from buildpump import enc_vec, enc_varint, key, ld  # noqa: E402
from buildtrees import enc_mesh, enc_prop, write_node  # noqa: E402

REPO = os.path.normpath(os.path.join(os.path.dirname(__file__), ".."))
GLASS = "Tidetails.Glass"
WINDOW_GLASS = "Tidetails.WindowGlass"
FRAME = "Tidetails.WindowFrame"


def cross(a, b):
    return [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    ]


def norm(v):
    length = math.sqrt(sum(x * x for x in v)) or 1.0
    return [x / length for x in v]


def add(a, b):
    return [a[0] + b[0], a[1] + b[1], a[2] + b[2]]


def sub(a, b):
    return [a[0] - b[0], a[1] - b[1], a[2] - b[2]]


def scale(v, s):
    return [v[0] * s, v[1] * s, v[2] * s]


def look_rotation(forward, up=(0.0, 1.0, 0.0)):
    f = norm(forward)
    r = norm(cross(up, f))
    u = cross(f, r)
    return r, u, f


def transform(local, origin, axes, size=(1.0, 1.0, 1.0)):
    right, up, forward = axes
    p = [
        local[0] * size[0],
        local[1] * size[1],
        local[2] * size[2],
    ]
    return add(origin, add(scale(right, p[0]), add(scale(up, p[1]), scale(forward, p[2]))))


class MeshAccum:
    def __init__(self):
        self.parts = {}

    def add(self, material, positions, normals, uvs, triangles, colors=None):
        part = self.parts.setdefault(material, {"pos": [], "nrm": [], "uv": [], "col": [], "idx": []})
        base = len(part["pos"])
        part["pos"].extend(positions)
        part["nrm"].extend(normals)
        part["uv"].extend(uvs)
        if colors is None:
            colors = [[1.0, 1.0, 1.0, 1.0]] * len(positions)
        part["col"].extend(colors)
        part["idx"].extend(base + i for i in triangles)

    def write(self, path, name):
        positions = []
        normals = []
        uvs = []
        colors = []
        meshes = []
        for material, part in self.parts.items():
            meshes.append((material, [i + len(positions) for i in part["idx"]]))
            positions.extend(part["pos"])
            normals.extend(part["nrm"])
            uvs.extend(part["uv"])
            colors.extend(part["col"])
        vcount = len(positions)
        node = {
            "parent": -1,
            "name": name,
            "pos": [0.0, 0.0, 0.0],
            "rot": [0.0, 0.0, 0.0, 1.0],
            "scale": [1.0, 1.0, 1.0],
            "vcount": vcount,
            "props": [
                ("position", 4, 3, positions),
                ("normal", 4, 3, normals),
                ("tangent", 4, 4, [[1.0, 0.0, 0.0, 1.0]] * vcount),
                ("color", 4, 4, colors),
                ("uv0", 4, 2, uvs),
            ],
            "meshes": meshes,
            "keep": [],
        }
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as handle:
            handle.write(zlib.compress(ld(3, write_node(node)), 6))
        print("wrote", path, "verts", vcount, "meshes", len(meshes))


def quad(a, b, c, d, normal):
    return [a, b, c, a, c, d], [normal] * 4


def add_quad(mesh, material, corners, normal, uv_rect=(0.45, 0.45, 0.55, 0.55), both=False):
    u0, v0, u1, v1 = uv_rect
    uvs = [(u0, v0), (u1, v0), (u1, v1), (u0, v1)]
    idx, nrm = quad(0, 1, 2, 3, normal)
    mesh.add(material, corners, nrm, uvs, idx)
    if both:
        flipped = [[-n[0], -n[1], -n[2]] for n in nrm]
        mesh.add(material, list(reversed(corners)), flipped, list(reversed(uvs)), idx)


def pane_gradient(y, bottom, top, radial):
    span = top - bottom
    height = 0.0 if span == 0 else max(0.0, min(1.0, (y - bottom) / span))
    shade = max(0.0, min(1.0, height * 0.55 + max(0.0, min(1.0, radial)) * 0.7))
    brightness = 1.0 + (0.22 - 1.0) * shade
    return [brightness, brightness, brightness, 1.0]


def add_fan(mesh, material, center, ring, normal, colors=None):
    last = len(ring)
    uvs = [(0.5, 0.5)] * (last + 1)
    tris = []
    for i in range(1, last):
        tris.extend([0, i, i + 1])
    tris.extend([0, last, 1])
    if colors is None:
        colors = [[1.0, 1.0, 1.0, 1.0]] * (last + 1)
    mesh.add(material, [center] + ring, [normal] * (last + 1), uvs, tris, colors)
    flipped = [-normal[0], -normal[1], -normal[2]]
    mesh.add(
        material,
        [center] + list(reversed(ring)),
        [flipped] * (last + 1),
        uvs,
        tris,
        [colors[0]] + list(reversed(colors[1:])),
    )


def lid_point(cx, cy, cz, radius, height, polar, azimuth):
    r = radius * math.cos(polar)
    return [
        cx + r * math.cos(azimuth),
        cy + height * math.sin(polar),
        cz + r * math.sin(azimuth),
    ]


def build_lid(path, name, cx, cy, cz, radius):
    mesh = MeshAccum()
    glass_r = radius * 0.98
    height = radius * 0.72
    segments = 24
    rings = 8
    for ring in range(rings):
        p0 = ring * (math.pi * 0.5) / rings
        p1 = (ring + 1) * (math.pi * 0.5) / rings
        for seg in range(segments):
            a0 = seg * math.pi * 2 / segments
            a1 = (seg + 1) * math.pi * 2 / segments
            corners = [
                lid_point(cx, cy, cz, glass_r, height, p0, a0),
                lid_point(cx, cy, cz, glass_r, height, p0, a1),
                lid_point(cx, cy, cz, glass_r, height, p1, a1),
                lid_point(cx, cy, cz, glass_r, height, p1, a0),
            ]
            normal = norm(cross(sub(corners[1], corners[0]), sub(corners[3], corners[0])))
            add_quad(mesh, GLASS, corners, normal, both=True)
    hoop_inner = glass_r * 0.98
    hoop_outer = radius * 1.02
    hoop_y0 = cy - 0.015
    hoop_y1 = cy + 0.02
    for seg in range(segments):
        a0 = seg * math.pi * 2 / segments
        a1 = (seg + 1) * math.pi * 2 / segments
        inner0 = [cx + hoop_inner * math.cos(a0), hoop_y1, cz + hoop_inner * math.sin(a0)]
        inner1 = [cx + hoop_inner * math.cos(a1), hoop_y1, cz + hoop_inner * math.sin(a1)]
        outer0 = [cx + hoop_outer * math.cos(a0), hoop_y1, cz + hoop_outer * math.sin(a0)]
        outer1 = [cx + hoop_outer * math.cos(a1), hoop_y1, cz + hoop_outer * math.sin(a1)]
        add_quad(mesh, FRAME, [inner0, inner1, outer1, outer0], [0.0, 1.0, 0.0])
        outer0b = [outer0[0], hoop_y0, outer0[2]]
        outer1b = [outer1[0], hoop_y0, outer1[2]]
        add_quad(mesh, FRAME, [outer0, outer1, outer1b, outer0b], norm([outer0[0] - cx, 0.0, outer0[2] - cz]))
    mesh.write(path, name)


def disc(origin, outward, diameter, material, mesh, offset):
    axes = look_rotation(outward)
    radius = diameter * 0.5
    center = add(origin, scale(outward, offset))
    ring = []
    colors = [pane_gradient(0.0, -radius, radius, 0.0)]
    segments = 24
    for i in range(segments):
        angle = i * math.pi * 2 / segments
        local = [math.cos(angle) * radius, math.sin(angle) * radius, 0.0]
        ring.append(transform(local, center, axes))
        colors.append(pane_gradient(local[1], -radius, radius, 1.0))
    add_fan(mesh, material, center, ring, outward, colors)


def plank_uv(along0, along1):
    v0 = 0.80 + (along0 % 1.0) * 0.16
    v1 = 0.80 + (along1 % 1.0) * 0.16
    return (0.177, v0, 0.192, v1)


def ring_frame(origin, outward, inner, outer, mesh, offset, both=True):
    axes = look_rotation(outward)
    center = add(origin, scale(outward, offset))
    segments = 24
    inner_pts = []
    outer_pts = []
    for i in range(segments):
        angle = i * math.pi * 2 / segments
        inner_pts.append(transform([math.cos(angle) * inner, math.sin(angle) * inner, 0.0], center, axes))
        outer_pts.append(transform([math.cos(angle) * outer, math.sin(angle) * outer, 0.0], center, axes))
    for i in range(segments):
        nxt = (i + 1) % segments
        uv = plank_uv(i / segments, nxt / segments)
        add_quad(mesh, FRAME, [inner_pts[i], inner_pts[nxt], outer_pts[nxt], outer_pts[i]], outward, uv, both=both)


def add_door_frame(mesh):
    origin = [1.50, 0.0, 0.04]
    outward = [0.0, 0.0, -1.0]
    axes = look_rotation(outward)
    depth = 0.08
    inner_local = arch_outline(0.32, 0.22, 0.52, 8)
    outer_local = arch_outline(0.42, 0.14, 0.68, 8)
    count = len(inner_local)
    inner_front = [transform([p[0], p[1], depth], origin, axes) for p in inner_local]
    inner_back = [transform([p[0], p[1], 0.0], origin, axes) for p in inner_local]
    outer_front = [transform([p[0], p[1], depth], origin, axes) for p in outer_local]
    outer_back = [transform([p[0], p[1], 0.0], origin, axes) for p in outer_local]
    length = 0.0
    for i in range(1, count):
        length += math.hypot(inner_local[i][0] - inner_local[i - 1][0], inner_local[i][1] - inner_local[i - 1][1])
    walked = 0.0
    for i in range(count - 1):
        if i > 0:
            walked += math.hypot(inner_local[i][0] - inner_local[i - 1][0], inner_local[i][1] - inner_local[i - 1][1])
        step = math.hypot(inner_local[i + 1][0] - inner_local[i][0], inner_local[i + 1][1] - inner_local[i][1])
        uv = plank_uv(walked / max(length, 0.001), (walked + step) / max(length, 0.001))
        add_quad(mesh, FRAME, [inner_front[i], inner_front[i + 1], outer_front[i + 1], outer_front[i]], outward, uv, both=True)
        out_n = norm(sub(outer_front[i], inner_front[i]))
        add_quad(mesh, FRAME, [outer_back[i], outer_back[i + 1], outer_front[i + 1], outer_front[i]], out_n, uv)
        add_quad(mesh, FRAME, [inner_front[i], inner_front[i + 1], inner_back[i + 1], inner_back[i]], scale(out_n, -1.0), uv)


def arch_outline(half_width, spring, rise, segments):
    points = [[half_width, 0.0, 0.0]]
    for i in range(segments + 1):
        angle = math.pi * i / segments
        points.append([math.cos(angle) * half_width, spring + math.sin(angle) * rise, 0.0])
    points.append([-half_width, 0.0, 0.0])
    return points


def build_windows(path):
    mesh = MeshAccum()
    windows = [
        ([0.50, 0.50, 0.112], [0.0, 0.0, -1.0]),
        ([0.50, 0.50, 1.888], [0.0, 0.0, 1.0]),
        ([1.50, 0.50, 1.888], [0.0, 0.0, 1.0]),
        ([0.112, 0.50, 0.50], [-1.0, 0.0, 0.0]),
        ([0.112, 0.50, 1.50], [-1.0, 0.0, 0.0]),
        ([1.888, 0.50, 0.50], [1.0, 0.0, 0.0]),
        ([1.888, 0.50, 1.50], [1.0, 0.0, 0.0]),
    ]
    for center, outward in windows:
        disc(center, outward, 0.42, WINDOW_GLASS, mesh, 0.012)
    door_origin = [1.50, 0.0, 0.12]
    door_out = [0.0, 0.0, -1.0]
    axes = look_rotation(door_out)
    outline = []
    locals_2d = []
    half_width = 0.36
    spring = 0.18
    rise = 0.58
    crown = spring + rise
    glow = (0.0, crown * 0.28)
    locals_2d.append([half_width, 0.0])
    outline.append(transform([half_width, 0.0, 0.0], door_origin, axes))
    for i in range(9):
        angle = math.pi * i / 8
        local = [math.cos(angle) * half_width, spring + math.sin(angle) * rise]
        locals_2d.append(local)
        outline.append(transform([local[0], local[1], 0.0], door_origin, axes))
    locals_2d.append([-half_width, 0.0])
    outline.append(transform([-half_width, 0.0, 0.0], door_origin, axes))
    colors = [pane_gradient(0.28, 0.0, crown, math.hypot(0.0 - glow[0], 0.28 - glow[1]) / half_width)]
    for local in locals_2d:
        radial = math.hypot(local[0] - glow[0], local[1] - glow[1]) / half_width
        colors.append(pane_gradient(local[1], 0.0, crown, radial))
    add_fan(
        mesh,
        WINDOW_GLASS,
        transform([0.0, 0.28, 0.0], door_origin, axes),
        outline,
        door_out,
        colors,
    )
    mesh.write(path, "RomanceRetreatWindows.Tidetails")


def main():
    lids = [
        (
            os.path.join(REPO, "Tidetails", "Buildings", "Storage", "SmallTank", "SmallTankLid.Tidetails.Model.timbermesh"),
            "SmallTankLid.Tidetails",
            0.50,
            1.57,
            0.50,
            0.46,
        ),
        (
            os.path.join(REPO, "Tidetails", "Buildings", "Storage", "MediumTank", "MediumTankLid.Tidetails.Model.timbermesh"),
            "MediumTankLid.Tidetails",
            1.00,
            2.48,
            1.00,
            0.97,
        ),
        (
            os.path.join(REPO, "Tidetails", "Buildings", "Storage", "LargeTank", "LargeTankLid.Tidetails.Model.timbermesh"),
            "LargeTankLid.Tidetails",
            1.50,
            2.61,
            1.50,
            1.20,
        ),
    ]
    for path, name, cx, cy, cz, radius in lids:
        build_lid(path, name, cx, cy, cz, radius)
    build_windows(
        os.path.join(
            REPO,
            "Tidetails",
            "Buildings",
            "Housing",
            "RomanceRetreat",
            "RomanceRetreatWindows.Tidetails.Model.timbermesh",
        )
    )


if __name__ == "__main__":
    main()
