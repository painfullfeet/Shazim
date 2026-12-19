#!/usr/bin/env python3
"""Builds src/Shazim/Core/Radio/world-map.bin, the country outlines of the radio globe.

Source: countries-50m.json of the world-atlas npm package (Natural Earth 1:50m, public domain;
package under ISC). Get it with `npm pack world-atlas@2` and extract it, then:

    python3 make_world_map.py package/countries-50m.json ../../src/Shazim/Core/Radio/world-map.bin

Rings are simplified (Douglas-Peucker, 0.04 degree) and tiny islands dropped. Format (gzip):
"SHZG", int32 version 1, int32 ring count, then per ring int32 point count and int16
longitude/latitude pairs in hundredths of a degree (little endian).
"""
import gzip, json, math, struct, sys

TOLERANCE, MIN_AREA = 0.04, 0.03


def rings(path, obj="countries"):
    t = json.load(open(path))
    sx, sy = t["transform"]["scale"]
    tx, ty = t["transform"]["translate"]
    arcs = []
    for a in t["arcs"]:
        x = y = 0
        pts = []
        for dx, dy in a:
            x += dx
            y += dy
            pts.append((x * sx + tx, y * sy + ty))
        arcs.append(pts)

    def arc(i):
        return arcs[i] if i >= 0 else arcs[~i][::-1]

    def ring(idx):
        out = []
        for i in idx:
            p = arc(i)
            out.extend(p if not out else p[1:])
        return out

    res = []
    for g in t["objects"][obj]["geometries"]:
        polys = [g["arcs"]] if g["type"] == "Polygon" else g["arcs"] if g["type"] == "MultiPolygon" else []
        for poly in polys:
            for r in poly:
                res.append(ring(r))
    return res


def simplify(pts, tol):
    if len(pts) < 3:
        return pts
    keep = [False] * len(pts)
    keep[0] = keep[-1] = True
    stack = [(0, len(pts) - 1)]
    while stack:
        a, b = stack.pop()
        ax, ay = pts[a]
        bx, by = pts[b]
        dx, dy = bx - ax, by - ay
        length = math.hypot(dx, dy)
        best, bi = -1, -1
        for i in range(a + 1, b):
            px, py = pts[i]
            d = abs(dy * (px - ax) - dx * (py - ay)) / length if length > 0 else math.hypot(px - ax, py - ay)
            if d > best:
                best, bi = d, i
        if best > tol:
            keep[bi] = True
            stack += [(a, bi), (bi, b)]
    return [p for p, k in zip(pts, keep) if k]


def area(r):
    return abs(sum(r[i][0] * r[i + 1][1] - r[i + 1][0] * r[i][1] for i in range(len(r) - 1))) / 2


def main(src, out):
    rs = [simplify(r, TOLERANCE) for r in rings(src)]
    rs = [r for r in rs if len(r) >= 4 and area(r) >= MIN_AREA]
    buf = bytearray(b"SHZG") + struct.pack("<ii", 1, len(rs))
    for r in rs:
        buf += struct.pack("<i", len(r))
        for x, y in r:
            buf += struct.pack("<hh", round(x * 100), round(y * 100))
    open(out, "wb").write(gzip.compress(bytes(buf), 9))
    print(f"{len(rs)} rings, {sum(len(r) for r in rs)} points")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
