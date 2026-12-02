"""
Builds the game's default models in Blender and exports them as FBX for Unity.

    blender -b --factory-startup -P Blender/build_models.py

Output (one per prefab, see docs/Characters.md):
    Blender/<Name>.blend                        editable source
    Assets/Models/Characters/PlayerRobot.fbx
    Assets/Models/Characters/OpponentRobot.fbx
    Assets/Models/Environment/BoxingRing.fbx
    Assets/Models/Environment/Floor.fbx
    Blender/previews/*.png                      quick renders

All geometry is authored in Unity space (x right, y up, z forward, meters) and converted to
Blender space (model facing -Y). The FBX export converts every transform to Y-up itself (see
export_fbx), so in Unity the models face +Z with identity rotations, which the CharacterRig expects.

Character hierarchy mirrors the CharacterRig:
    Robot (root = midpoint between the shoulders)
      Torso                 pivot at root
        Head                pivot at the base of the neck
      Left/Right Glove      pivot at the fist center, knuckles +Z
      Left/Right Upper Arm  mesh 1 unit along +Y (stretched by the rig to the real length)
      Left/Right Forearm
"""

import math
import os

import bmesh
import bpy
from bpy_extras.io_utils import axis_conversion
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BLEND_DIR = os.path.join(ROOT, "Blender")
PREVIEW_DIR = os.path.join(BLEND_DIR, "previews")
CHAR_DIR = os.path.join(ROOT, "Assets", "Models", "Characters")
ENV_DIR = os.path.join(ROOT, "Assets", "Models", "Environment")

# Unity (x right, y up, z forward) -> Blender (model faces -Y, z up). Reflection (det -1).
C3 = Matrix(((-1, 0, 0), (0, 0, -1), (0, 1, 0)))
C4 = C3.to_4x4()
C4_INV = C4.inverted()


def ub(v):
    return C3 @ Vector(v)


# ---------------------------------------------------------------- scene helpers

def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.context.preferences.filepaths.save_version = 0  # no .blend1 backups
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0


def link(ob):
    bpy.context.scene.collection.objects.link(ob)
    return ob


def empty(name, parent=None, pos=(0, 0, 0), unity_matrix=None):
    """Empty whose local transform is given in Unity space."""
    e = link(bpy.data.objects.new(name, None))
    e.empty_display_type = "PLAIN_AXES"
    e.empty_display_size = 0.05
    if parent is not None:
        e.parent = parent
    m = unity_matrix if unity_matrix is not None else Matrix.Translation(Vector(pos))
    e.matrix_basis = C4 @ m @ C4_INV
    return e


def obj(name, bm, material, parent):
    """Mesh object from a bmesh built in its parent's local Unity space."""
    bm.transform(C4)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.polygons.foreach_set("use_smooth", [True] * len(me.polygons))
    try:
        me.set_sharp_from_angle(angle=math.radians(40))
    except AttributeError:
        pass
    me.materials.append(material)
    ob = link(bpy.data.objects.new(name, me))
    ob.parent = parent
    return ob


def srgb_to_linear(c):
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def hex_color(h):
    h = h.lstrip("#")
    return tuple(srgb_to_linear(int(h[i:i + 2], 16) / 255.0) for i in (0, 2, 4))


def material(name, color, roughness=0.4, coat=0.0, metallic=0.0, emission=None, strength=0.0):
    """color / emission: hex string or linear RGB tuple."""
    if isinstance(color, str):
        color = hex_color(color)
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    m.diffuse_color = (*color, 1.0)
    m.roughness = roughness
    bsdf = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    inputs = bsdf.inputs

    def put(key, value):
        if key in inputs:
            inputs[key].default_value = value

    put("Base Color", (*color, 1.0))
    put("Roughness", roughness)
    put("Metallic", metallic)
    put("Coat Weight", coat)
    put("Coat Roughness", 0.05)
    if emission is not None:
        if isinstance(emission, str):
            emission = hex_color(emission)
        put("Emission Color", (*emission, 1.0))
        put("Emission Strength", strength)
    return m


# ---------------------------------------------------------------- geometry (Unity space)

class Ellipsoid:
    """Parametric ellipsoid. lat in [-pi/2, pi/2] (up = +y), lon = 0 at the front (+z), +lon toward +x."""

    def __init__(self, center, semi, taper=None):
        self.center = Vector(center)
        self.a, self.b, self.c = semi
        self.taper = taper  # f(sin(lat)) -> horizontal scale

    def point(self, lat, lon):
        y = math.sin(lat)
        f = self.taper(y) if self.taper else 1.0
        return self.center + Vector((math.cos(lat) * math.sin(lon) * self.a * f, y * self.b,
                                     math.cos(lat) * math.cos(lon) * self.c * f))

    def normal(self, lat, lon):
        e = 1e-4
        du = self.point(lat, lon + e) - self.point(lat, lon - e)
        dv = self.point(lat + e, lon) - self.point(lat - e, lon)
        n = du.cross(dv)
        if n.length < 1e-9:
            n = self.point(lat, lon) - self.center
        n.normalize()
        if n.dot(self.point(lat, lon) - self.center) < 0:
            n = -n
        return n

    def build(self, bm, nlon=48, nlat=24):
        rings = []
        for j in range(1, nlat):
            lat = -math.pi / 2 + math.pi * j / nlat
            rings.append([bm.verts.new(self.point(lat, 2 * math.pi * i / nlon)) for i in range(nlon)])
        bottom = bm.verts.new(self.point(-math.pi / 2, 0))
        top = bm.verts.new(self.point(math.pi / 2, 0))
        for r0, r1 in zip(rings, rings[1:]):
            for i in range(nlon):
                k = (i + 1) % nlon
                bm.faces.new((r0[i], r0[k], r1[k], r1[i]))
        for i in range(nlon):
            k = (i + 1) % nlon
            bm.faces.new((bottom, rings[0][k], rings[0][i]))
            bm.faces.new((top, rings[-1][i], rings[-1][k]))
        return bm


def ellipsoid(center, semi, nlon=48, nlat=24, taper=None, bm=None):
    bm = bm or bmesh.new()
    Ellipsoid(center, semi, taper).build(bm, nlon, nlat)
    return bm


def sphere(center, r, nlon=32, nlat=16, bm=None):
    return ellipsoid(center, (r, r, r), nlon, nlat, bm=bm)


def patch(shape, lat_c, lon_c, half_lat, half_lon, roundness=0.6, angle=0.0,
          off_in=0.001, off_out=0.005, n=18, bm=None):
    """A thin rounded panel that hugs a shape's surface (face screens, eyes, chest plates)."""
    bm = bm or bmesh.new()
    ca, sa = math.cos(angle), math.sin(angle)
    inner, outer = {}, {}
    for i in range(n + 1):
        for j in range(n + 1):
            s = -1 + 2 * i / n
            t = -1 + 2 * j / n
            # square -> disc, blended by roundness (0 = rectangle, 1 = ellipse)
            ds = s * math.sqrt(max(0.0, 1 - t * t / 2))
            dt = t * math.sqrt(max(0.0, 1 - s * s / 2))
            s2 = s + (ds - s) * roundness
            t2 = t + (dt - t) * roundness
            s3, t3 = s2 * ca - t2 * sa, s2 * sa + t2 * ca
            lat, lon = lat_c + t3 * half_lat, lon_c + s3 * half_lon
            p, nrm = shape.point(lat, lon), shape.normal(lat, lon)
            inner[i, j] = bm.verts.new(p + nrm * off_in)
            outer[i, j] = bm.verts.new(p + nrm * off_out)
    for i in range(n):
        for j in range(n):
            bm.faces.new((outer[i, j], outer[i + 1, j], outer[i + 1, j + 1], outer[i, j + 1]))
            bm.faces.new((inner[i, j], inner[i, j + 1], inner[i + 1, j + 1], inner[i + 1, j]))
    border = ([(i, 0) for i in range(n)] + [(n, j) for j in range(n)] +
              [(i, n) for i in range(n, 0, -1)] + [(0, j) for j in range(n, 0, -1)])
    for a, b in zip(border, border[1:] + border[:1]):
        bm.faces.new((outer[a], outer[b], inner[b], inner[a]))
    return bm


class GloveShell(Ellipsoid):
    """
    Padded body of a boxing glove (glove space: knuckles +z, back of the hand +y, center at origin).
    A slightly boxy ellipsoid, fuller at the knuckles, narrowing toward the cuff, with a shallow
    crease on the palm side where the curled fingers meet the palm.
    """

    def __init__(self, center, semi, squareness=0.8):
        super().__init__(center, semi)
        self.m = squareness

    def point(self, lat, lon):
        x = math.cos(lat) * math.sin(lon)
        y = math.sin(lat)
        z = math.cos(lat) * math.cos(lon)
        sq = lambda v: math.copysign(abs(v) ** self.m, v)
        px = sq(x) * self.a * (1 + 0.14 * z)
        py = sq(y) * self.b * (1 + 0.08 * z) * (1.0 if y > 0 else 0.92)
        pz = sq(z) * self.c
        if y < -0.15:  # finger crease across the palm side
            py += 0.009 * math.exp(-((pz - 0.03) / 0.014) ** 2) * min(1.0, (-y - 0.15) * 3)
        return self.center + Vector((px, py, pz))


def tube(points, radii, seg=24, cap_rings=5, bm=None):
    """Smooth tube through points with per-point radii and rounded ends (thumbs, cables)."""
    bm = bm or bmesh.new()
    pts = [Vector(p) for p in points]
    tangents = []
    for i in range(len(pts)):
        a, b = pts[max(i - 1, 0)], pts[min(i + 1, len(pts) - 1)]
        tangents.append((b - a).normalized())
    u, _ = _basis(tangents[0])
    rings = []

    def ring(center, t, r):
        nonlocal u
        u = (u - t * u.dot(t)).normalized()  # parallel transport, no twisting
        v = t.cross(u)
        return [bm.verts.new(center + (u * math.cos(a) + v * math.sin(a)) * r)
                for a in (2 * math.pi * k / seg for k in range(seg))]

    # start cap (hemisphere), body rings, end cap
    t0, r0 = tangents[0], radii[0]
    for k in range(cap_rings, 0, -1):
        ang = math.pi / 2 * k / (cap_rings + 1)
        rings.append(ring(pts[0] - t0 * r0 * math.sin(ang), t0, r0 * math.cos(ang)))
    for p, t, r in zip(pts, tangents, radii):
        rings.append(ring(p, t, r))
    t1, r1 = tangents[-1], radii[-1]
    for k in range(1, cap_rings + 1):
        ang = math.pi / 2 * k / (cap_rings + 1)
        rings.append(ring(pts[-1] + t1 * r1 * math.sin(ang), t1, r1 * math.cos(ang)))
    for r_a, r_b in zip(rings, rings[1:]):
        for k in range(seg):
            k2 = (k + 1) % seg
            bm.faces.new((r_a[k], r_a[k2], r_b[k2], r_b[k]))
    start = bm.verts.new(pts[0] - t0 * r0)
    end = bm.verts.new(pts[-1] + t1 * r1)
    for k in range(seg):
        k2 = (k + 1) % seg
        bm.faces.new((start, rings[0][k2], rings[0][k]))
        bm.faces.new((end, rings[-1][k], rings[-1][k2]))
    return bm


def smooth_points(control, steps=6):
    """Catmull-Rom through control points."""
    c = [Vector(p) for p in control]
    c = [c[0] * 2 - c[1]] + c + [c[-1] * 2 - c[-2]]
    out = []
    for i in range(1, len(c) - 2):
        p0, p1, p2, p3 = c[i - 1], c[i], c[i + 1], c[i + 2]
        for s in range(steps):
            t = s / steps
            out.append(0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t * t +
                              (-p0 + 3 * p1 - 3 * p2 + p3) * t * t * t))
    out.append(c[-2])
    return out


def _basis(axis):
    axis = axis.normalized()
    ref = Vector((1, 0, 0)) if abs(axis.x) < 0.9 else Vector((0, 0, 1))
    u = axis.cross(ref).normalized()
    v = axis.cross(u).normalized()
    return u, v


def cylinder(p0, p1, r0, r1=None, seg=32, bm=None):
    """Capped (possibly tapered) cylinder from p0 to p1."""
    bm = bm or bmesh.new()
    r1 = r0 if r1 is None else r1
    p0, p1 = Vector(p0), Vector(p1)
    u, v = _basis(p1 - p0)
    rings = []
    for p, r in ((p0, r0), (p1, r1)):
        rings.append([bm.verts.new(p + (u * math.cos(a) + v * math.sin(a)) * r)
                      for a in (2 * math.pi * i / seg for i in range(seg))])
    for i in range(seg):
        k = (i + 1) % seg
        bm.faces.new((rings[0][i], rings[0][k], rings[1][k], rings[1][i]))
    bm.faces.new(rings[0])
    bm.faces.new(list(reversed(rings[1])))
    return bm


def torus(center, axis, major, minor, nu=48, nv=12, bm=None):
    bm = bm or bmesh.new()
    center, axis = Vector(center), Vector(axis).normalized()
    u, v = _basis(axis)
    grid = []
    for i in range(nu):
        a = 2 * math.pi * i / nu
        radial = u * math.cos(a) + v * math.sin(a)
        grid.append([bm.verts.new(center + radial * (major + minor * math.cos(b)) + axis * (minor * math.sin(b)))
                     for b in (2 * math.pi * j / nv for j in range(nv))])
    for i in range(nu):
        for j in range(nv):
            i2, j2 = (i + 1) % nu, (j + 1) % nv
            bm.faces.new((grid[i][j], grid[i2][j], grid[i2][j2], grid[i][j2]))
    return bm


def box(center, size, bm=None):
    bm = bm or bmesh.new()
    res = bmesh.ops.create_cube(bm, size=1.0)
    bmesh.ops.scale(bm, vec=Vector(size), verts=res["verts"])
    bmesh.ops.translate(bm, vec=Vector(center), verts=res["verts"])
    return bm


def plane(center, sx, sz, bm=None):
    bm = bm or bmesh.new()
    c = Vector(center)
    vs = [bm.verts.new(c + Vector(o)) for o in
          ((-sx / 2, 0, -sz / 2), (sx / 2, 0, -sz / 2), (sx / 2, 0, sz / 2), (-sx / 2, 0, sz / 2))]
    bm.faces.new(vs)
    return bm


# ---------------------------------------------------------------- robots

def two_bone_ik(root, target, upper, lower, pole):
    """Port of TwoBoneIK.Solve (Unity space). Returns (elbow, end)."""
    to_target = target - root
    direction = to_target.normalized() if to_target.length_squared > 1e-8 else Vector((0, 0, 1))
    distance = min(max(to_target.length, abs(upper - lower) + 1e-3), (upper + lower) * 0.999)
    end = root + direction * distance
    along = (upper * upper - lower * lower + distance * distance) / (2 * distance)
    offset = math.sqrt(max(0.0, upper * upper - along * along))
    bend = (pole - root)
    bend = bend - direction * bend.dot(direction)
    return root + direction * along + bend.normalized() * offset, end


def limb_matrix(frm, to):
    """Same as CharacterRig.PlaceLimb: at frm, +Y toward `to`, y-scale = length."""
    d = to - frm
    rot = Vector((0, 1, 0)).rotation_difference(d.normalized()).to_matrix().to_4x4()
    return Matrix.Translation(frm) @ rot @ Matrix.Diagonal((1, d.length, 1, 1))


def build_robot(cfg):
    m = cfg["materials"]
    sw = cfg["shoulder_width"]
    root = empty(cfg["name"])

    # ---- Torso: egg-shaped body hanging below the shoulders, hover thruster instead of legs.
    torso = empty("Torso", root)
    a, b, c = cfg["body_semi"]
    cy = cfg["body_center_y"]
    body_shape = Ellipsoid((0, cy, 0), (a, b, c), taper=lambda y: 0.82 + 0.18 * y)
    obj("Body", ellipsoid((0, cy, 0), (a, b, c), 64, 32, taper=body_shape.taper), m["body"], torso)
    obj("Belly Panel", patch(body_shape, math.radians(-30), 0, math.radians(22), math.radians(40),
                             roundness=0.8, off_in=0.0, off_out=0.004, n=20), m["accent"], torso)
    obj("Chest Light", patch(body_shape, math.radians(14), 0, math.radians(7), math.radians(11),
                             roundness=1.0, off_in=0.0, off_out=0.006, n=12), m["eye"], torso)
    for side, label in ((-1, "Left"), (1, "Right")):
        obj(f"{label} Shoulder", sphere((side * sw / 2, 0, 0), cfg["shoulder_radius"]), m["joint"], torso)
    obj("Neck", cylinder((0, 0.05, 0), (0, 0.17, 0), 0.04, 0.035), m["dark"], torso)
    bottom = cy - b
    obj("Thruster", cylinder((0, bottom + 0.03, 0), (0, bottom - 0.02, 0), 0.058, 0.05), m["dark"], torso)
    obj("Thruster Glow", cylinder((0, bottom - 0.019, 0), (0, bottom - 0.026, 0), 0.04), m["glow"], torso)
    obj("Hover Ring", torus((0, bottom - 0.09, 0), (0, 1, 0), 0.115, 0.012), m["glow"], torso)

    # ---- Head: floats just above the body; glossy face screen with glowing eyes.
    head = empty("Head", torso, (0, 0.12, 0))
    ha, hb, hc = cfg["head_semi"]
    head_center = (0, 0.15, 0)
    head_shape = Ellipsoid(head_center, (ha, hb, hc))
    obj("Skull", ellipsoid(head_center, (ha, hb, hc), 64, 32), m["body"], head)
    obj("Face Screen", patch(head_shape, math.radians(-2), 0, math.radians(32), math.radians(60),
                             roundness=0.55, off_in=0.0, off_out=0.005, n=24), m["screen"], head)
    for side, label in ((-1, "Left"), (1, "Right")):
        obj(f"{label} Eye", patch(head_shape, math.radians(cfg["eye_lat"]), side * math.radians(22),
                                  math.radians(cfg["eye_half_lat"]), math.radians(12), roundness=1.0,
                                  angle=side * math.radians(cfg["eye_tilt"]),
                                  off_in=0.004, off_out=0.008, n=12), m["eye"], head)
    cfg["head_extras"](head, head_shape, m)

    # ---- Arms and gloves (direct children of the root; the rig moves them every frame).
    up_len, fore_len = cfg["upper_arm"], cfg["forearm"]
    for side, label in ((-1, "Left"), (1, "Right")):
        shoulder = Vector((side * sw / 2, 0, 0))
        target = Vector(cfg["guard"]) * Vector((side, 1, 1))
        pole = shoulder + Vector((side * 0.25, -0.3, -0.1))
        elbow, hand = two_bone_ik(shoulder, target, up_len, fore_len, pole)

        # Chubby, inflated arm segments. Each is modeled at its real length and squashed to 1 unit
        # along +Y; the rig stretches it back by that same length, so the rounded shape survives.
        ua = cfg["upper_arm_radii"]
        upper = empty(f"{label} Upper Arm", root, unity_matrix=limb_matrix(shoulder, elbow))
        bm = puffy_limb(up_len, *ua)
        bm.transform(Matrix.Diagonal((1, 1 / up_len, 1, 1)))
        obj(f"{label} Upper Arm Mesh", bm, m["limb"], upper)

        # The forearm runs from the elbow to the wrist joint; the rest of the way to the glove
        # center is hidden inside the cuff.
        fa = cfg["forearm_radii"]
        fore = empty(f"{label} Forearm", root, unity_matrix=limb_matrix(elbow, hand))
        bm = puffy_limb(fore_len + WRIST_Z, *fa)
        bm.transform(Matrix.Diagonal((1, 1 / fore_len, 1, 1)))
        obj(f"{label} Forearm Mesh", bm, m["limb"], fore)
        bm = sphere((0, 0, 0), cfg["elbow_radius"])
        bm.transform(Matrix.Diagonal((1, 1 / fore_len, 1, 1)))
        obj(f"{label} Elbow", bm, m["joint_alt"], fore)

        # Preview pose: the glove points along the forearm, like PlayerAvatarDriver does at runtime.
        glove = empty(f"{label} Glove", root,
                      unity_matrix=Matrix.Translation(hand) @ look_rotation(hand - elbow, Vector((0, 1, 0))))
        build_glove(label, -side, glove, m)

    return root


def puffy_limb(length, r_start, r_peak, r_end, peak_at=0.4, rings=18):
    """Rounded, inflated tube along +Y from 0 to length: tapers from r_start to r_end, bulging to r_peak."""
    k = math.log(0.5) / math.log(peak_at)  # moves the bulge's peak to peak_at
    base_at_peak = r_start + (r_end - r_start) * peak_at
    bulge = r_peak - base_at_peak
    points, radii = [], []
    for i in range(rings + 1):
        t = i / rings
        points.append((0, length * t, 0))
        radii.append(r_start + (r_end - r_start) * t + bulge * math.sin(math.pi * t ** k))
    return tube(points, radii, seg=36, cap_rings=8)


def look_rotation(forward, up):
    """Unity's Quaternion.LookRotation as a 4x4 matrix (Unity space)."""
    z = forward.normalized()
    x = up.cross(z).normalized()
    y = z.cross(x)
    return Matrix((x, y, z)).transposed().to_4x4()


# Glove dimensions (glove space: pivot at the fist center, knuckles +z, back of the hand +y).
CUFF_FRONT, CUFF_BACK = -0.07, -0.165
WRIST_Z, WRIST_RADIUS = -0.19, 0.054


def build_glove(label, inner, glove, m):
    """inner: +1/-1, the x direction toward the body's center line (the thumb side)."""
    shell = GloveShell((0, 0, 0.012), (0.086, 0.078, 0.106))
    obj(f"{label} Fist", shell.build(bmesh.new(), 56, 28), m["glove"], glove)

    # Thumb: lies along the top-inner side, pointing forward, attached to the fist at both ends.
    path = smooth_points([(inner * 0.050, 0.030, -0.060), (inner * 0.074, 0.040, -0.015),
                          (inner * 0.076, 0.044, 0.030), (inner * 0.060, 0.046, 0.064)], steps=5)
    radii = [0.026 - 0.006 * (i / (len(path) - 1)) ** 1.5 for i in range(len(path))]
    obj(f"{label} Thumb", tube(path, radii, seg=24), m["glove"], glove)

    # Cuff: slightly oval, flares toward the wrist, rolled rim and a strap around it.
    def oval(bm):
        bm.transform(Matrix.Diagonal((1, 0.92, 1, 1)))
        return bm

    obj(f"{label} Cuff", oval(cylinder((0, 0, CUFF_BACK), (0, 0, CUFF_FRONT), 0.066, 0.060, 40)), m["cuff"], glove)
    obj(f"{label} Cuff Rim", oval(torus((0, 0, CUFF_BACK), (0, 0, 1), 0.066, 0.009, 40, 10)), m["cuff"], glove)
    obj(f"{label} Strap", oval(cylinder((0, 0, -0.14), (0, 0, -0.098), 0.0685, 0.0665, 40)), m["strap"], glove)

    # Wrist joint: where the forearm enters the cuff.
    obj(f"{label} Wrist", sphere((0, 0, WRIST_Z), WRIST_RADIUS), m["joint_alt"], glove)


def player_extras(head, head_shape, m):
    obj("Antenna", cylinder((0, 0.26, -0.01), (0, 0.34, -0.02), 0.008, 0.006, 16), m["dark"], head)
    obj("Antenna Tip", sphere((0, 0.352, -0.022), 0.018, 24, 12), m["glow"], head)


def opponent_extras(head, head_shape, m):
    for side, label in ((-1, "Left"), (1, "Right")):
        lat, lon = math.radians(52), side * math.radians(42)
        base = head_shape.point(lat, lon)
        direction = (head_shape.normal(lat, lon) + Vector((0, 1.2, 0))).normalized()
        tip = base + direction * 0.075
        obj(f"{label} Horn", cylinder(base - direction * 0.01, tip, 0.024, 0.005, 24), m["dark"], head)
        obj(f"{label} Horn Tip", sphere(tip, 0.0055, 12, 6), m["dark"], head)


# Right-glove guard position (mirrored for the left), as in the old PrefabLibrary.PoseArms calls.
GUARD = {"PlayerRobot": (0.16, 0.12, 0.3), "OpponentRobot": (0.12, 0.22, 0.22)}


def player_robot():
    cyan = "15F4EE"
    mats = {
        "body": material("PlayerRobot_Body", cyan, roughness=0.22, coat=0.5),
        "accent": material("PlayerRobot_Pearl", "F2F4F7", roughness=0.25, coat=0.4),
        "joint": material("PlayerRobot_Joint", "F2F4F7", roughness=0.25, coat=0.4),
        "joint_alt": material("PlayerRobot_Elbow", cyan, roughness=0.22, coat=0.5),
        "limb": material("PlayerRobot_Limb", "F2F4F7", roughness=0.25, coat=0.4),
        "dark": material("PlayerRobot_Dark", "1C1F26", roughness=0.35),
        "screen": material("PlayerRobot_Screen", "050608", roughness=0.06, coat=1.0),
        "eye": material("PlayerRobot_Eye", "B8FFFC", roughness=0.3, emission="9BFFFA", strength=6.0),
        "glow": material("PlayerRobot_Glow", cyan, roughness=0.3, emission=cyan, strength=4.0),
        "glove": material("PlayerRobot_Glove", cyan, roughness=0.22, coat=0.5),
        "cuff": material("PlayerRobot_Cuff", "F2F4F7", roughness=0.25, coat=0.4),
        "strap": material("PlayerRobot_Strap", cyan, roughness=0.22, coat=0.5),
    }
    return dict(name="PlayerRobot", materials=mats, shoulder_width=0.5, upper_arm=0.34, forearm=0.34,
                body_semi=(0.26, 0.39, 0.2), body_center_y=-0.27, shoulder_radius=0.088,
                upper_arm_radii=(0.078, 0.084, 0.064), forearm_radii=(0.066, 0.072, 0.05), elbow_radius=0.07,
                head_semi=(0.17, 0.13, 0.15), eye_lat=4, eye_half_lat=11, eye_tilt=0,
                guard=GUARD["PlayerRobot"], head_extras=player_extras)


def opponent_robot():
    ruby = "9B111E"
    mats = {
        "body": material("OpponentRobot_Body", ruby, roughness=0.22, coat=0.5),
        "accent": material("OpponentRobot_Plate", "2A2D35", roughness=0.3, coat=0.3),
        "joint": material("OpponentRobot_Joint", "2A2D35", roughness=0.3, coat=0.3),
        "joint_alt": material("OpponentRobot_Elbow", ruby, roughness=0.22, coat=0.5),
        "limb": material("OpponentRobot_Limb", "2A2D35", roughness=0.3, coat=0.3),
        "dark": material("OpponentRobot_Dark", "15171C", roughness=0.35),
        "screen": material("OpponentRobot_Screen", "050505", roughness=0.06, coat=1.0),
        "eye": material("OpponentRobot_Eye", "FFC24A", roughness=0.3, emission="FFB020", strength=6.0),
        "glow": material("OpponentRobot_Glow", "E0101E", roughness=0.3, emission="E0101E", strength=2.5),
        # Light gloves so the red wind-up glow (BoxingOpponent.windUpColor) stays readable.
        "glove": material("OpponentRobot_Glove", "EDEEF2", roughness=0.22, coat=0.5),
        "cuff": material("OpponentRobot_Cuff", ruby, roughness=0.22, coat=0.5),
        "strap": material("OpponentRobot_Strap", "2A2D35", roughness=0.3, coat=0.3),
    }
    return dict(name="OpponentRobot", materials=mats, shoulder_width=0.54, upper_arm=0.3, forearm=0.3,
                body_semi=(0.28, 0.4, 0.21), body_center_y=-0.28, shoulder_radius=0.094,
                upper_arm_radii=(0.082, 0.088, 0.068), forearm_radii=(0.07, 0.075, 0.052), elbow_radius=0.074,
                head_semi=(0.18, 0.13, 0.155), eye_lat=3, eye_half_lat=8, eye_tilt=22,
                guard=GUARD["OpponentRobot"], head_extras=opponent_extras)


# ---------------------------------------------------------------- environment (skeleton / greybox)

def boxing_ring():
    size, floor_h = 5.0, 0.4
    half = size / 2
    light = material("Skeleton_Light", "C8CACF", roughness=0.6)
    mid = material("Skeleton_Mid", "8A8D94", roughness=0.7)
    dark = material("Skeleton_Dark", "45474D", roughness=0.8)
    floor = material("Skeleton_Floor", "2C2D31", roughness=0.9)

    root = empty("BoxingRing")
    obj("Arena Floor", plane((0, 0, 0), 40, 40), floor, root)

    ring = empty("Ring", root)
    obj("Canvas", box((0, floor_h - 0.05, 0), (size, 0.1, size)), mid, ring)
    obj("Apron", box((0, (floor_h - 0.1) / 2, 0), (size + 0.4, floor_h - 0.1, size + 0.4)), dark, ring)
    corners = [Vector(c) for c in ((-half, 0, -half), (half, 0, -half), (half, 0, half), (-half, 0, half))]
    for i, corner in enumerate(corners):
        obj(f"Post {i + 1}", cylinder(corner + Vector((0, floor_h - 0.05, 0)), corner + Vector((0, floor_h + 1.2, 0)),
                                      0.06, seg=24), light, ring)
    # Three ropes per side, except the side behind the player (it would block the camera).
    ropes = empty("Ropes", ring)
    for s in range(4):
        p, q = corners[s], corners[(s + 1) % 4]
        if p.z < 0 and q.z < 0:
            continue
        for r in range(3):
            h = Vector((0, floor_h + 0.4 + r * 0.35, 0))
            obj(f"Rope {s + 1}-{r + 1}", cylinder(p + h, q + h, 0.02, seg=12), light, ropes)

    # Stands: stepped blocks on all four sides with aisles at the corners.
    stands = empty("Stands", root)
    for s, (dx, dz) in enumerate(((0, 1), (1, 0), (0, -1), (-1, 0))):
        for row in range(5):
            d = 7.5 + row * 0.9
            height = 0.45 * (row + 1)
            center = Vector((dx * d, height / 2, dz * d))
            dims = (0.9, height, 14) if dx else (14, height, 0.9)
            obj(f"Stand {s + 1} Row {row + 1}", box(center, dims), mid if row % 2 else dark, stands)

    # Lighting truss hanging over the ring.
    truss = empty("Light Truss", root, (0, 6.5, 0))
    t = 3.5
    for name, c, dims in (("North", (0, 0, t), (2 * t + 0.25, 0.25, 0.25)), ("South", (0, 0, -t), (2 * t + 0.25, 0.25, 0.25)),
                          ("East", (t, 0, 0), (0.25, 0.25, 2 * t)), ("West", (-t, 0, 0), (0.25, 0.25, 2 * t))):
        obj(f"Truss {name}", box(c, dims), dark, truss)
    for i, (x, z) in enumerate(((-t, -t), (t, -t), (t, t), (-t, t))):
        obj(f"Lamp {i + 1}", box((x * 0.9, -0.3, z * 0.9), (0.4, 0.35, 0.4)), light, truss)
    return root


def floor():
    root = empty("Floor")
    obj("Plane", plane((0, 0, 0), 20, 20), material("Floor", "5A5C66", roughness=0.85), root)
    return root


# ---------------------------------------------------------------- export, save, preview

def select_hierarchy(root):
    bpy.ops.object.select_all(action="DESELECT")
    for ob in [root, *root.children_recursive]:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = root


def export_fbx(root, path):
    """
    Exports with every transform already in FBX Y-up space, so Unity gets identity rotations.

    Blender's own "Apply Transform" option garbles nested children (e.g. Head under Torso), so instead
    each child's local matrix and mesh data are converted here, and the root is counter-rotated so the
    exporter's axis conversion cancels out on it. Leaves the scene converted (call it last).
    """
    g = axis_conversion(to_forward="-Z", to_up="Y").to_4x4()
    g_inv = g.inverted()
    for ob in root.children_recursive:
        ob.matrix_basis = g @ ob.matrix_basis @ g_inv
        if ob.type == "MESH":
            ob.data.transform(g)
    root.matrix_basis = g_inv @ root.matrix_basis
    select_hierarchy(root)
    bpy.ops.export_scene.fbx(
        filepath=path, use_selection=True, object_types={"EMPTY", "MESH"},
        apply_scale_options="FBX_SCALE_ALL", axis_forward="-Z", axis_up="Y", bake_space_transform=False,
        use_mesh_modifiers=True, mesh_smooth_type="OFF", add_leaf_bones=False, bake_anim=False,
        path_mode="AUTO")


def setup_preview(cam_unity, target_unity, lens=50, res=(900, 900)):
    scene = bpy.context.scene
    try:
        scene.render.engine = "BLENDER_EEVEE"
    except TypeError:
        scene.render.engine = "BLENDER_EEVEE_NEXT"
    scene.render.resolution_x, scene.render.resolution_y = res
    scene.view_settings.view_transform = "Standard"
    try:
        scene.eevee.taa_render_samples = 64
    except AttributeError:
        pass

    world = bpy.data.worlds.new("Preview World")
    world.use_nodes = True
    bg = world.node_tree.nodes.get("Background")
    bg.inputs["Color"].default_value = (0.18, 0.19, 0.22, 1)
    bg.inputs["Strength"].default_value = 1.0
    scene.world = world

    cam_data = bpy.data.cameras.new("Preview Camera")
    cam_data.lens = lens
    cam = link(bpy.data.objects.new("Preview Camera", cam_data))
    cam.location = ub(cam_unity)
    cam.rotation_euler = (ub(target_unity) - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam

    def add_light(name, kind, energy, pos, size=1.0):
        data = bpy.data.lights.new(name, kind)
        data.energy = energy
        if kind == "AREA":
            data.size = size
        ob = link(bpy.data.objects.new(name, data))
        ob.location = ub(pos)
        ob.rotation_euler = (ub(target_unity) - ob.location).to_track_quat("-Z", "Y").to_euler()

    add_light("Key", "AREA", 300, (2.0, 2.5, 3.0), 2.0)
    add_light("Fill", "AREA", 120, (-3.0, 1.0, 2.0), 3.0)
    add_light("Rim", "AREA", 250, (0.5, 2.0, -3.0), 2.0)


def render(path):
    bpy.context.scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


def aim_camera(cam_unity, target_unity, lens):
    cam = bpy.context.scene.camera
    cam.data.lens = lens
    cam.location = ub(cam_unity)
    cam.rotation_euler = (ub(target_unity) - cam.location).to_track_quat("-Z", "Y").to_euler()


def make(name, build, fbx_dir, cam, target, lens=50, res=(900, 900), extra_views=()):
    """extra_views: (suffix, camera, target, lens) close-ups rendered after the main preview."""
    reset()
    root = build()
    setup_preview(cam, target, lens, res)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(BLEND_DIR, f"{name}.blend"))
    render(os.path.join(PREVIEW_DIR, f"{name}.png"))
    for suffix, view_cam, view_target, view_lens, isolate in extra_views:
        keep = None
        if isolate:
            part = bpy.data.objects[isolate]
            keep = {part, *part.children_recursive}
        for ob in bpy.data.objects:
            if ob.type == "MESH":
                ob.hide_render = keep is not None and ob not in keep
        aim_camera(view_cam, view_target, view_lens)
        render(os.path.join(PREVIEW_DIR, f"{name}_{suffix}.png"))
    for ob in bpy.data.objects:
        ob.hide_render = False
    aim_camera(cam, target, lens)
    export_fbx(root, os.path.join(fbx_dir, f"{name}.fbx"))
    print(f"[build_models] {name}: {sum(1 for o in bpy.data.objects if o.type == 'MESH')} meshes, "
          f"{sum(len(o.data.polygons) for o in bpy.data.objects if o.type == 'MESH')} faces")


def lineup():
    """Imports the exported FBX files into one scene: checks they load and face each other."""
    reset()
    imported = {}
    for name, folder in (("BoxingRing", ENV_DIR), ("PlayerRobot", CHAR_DIR), ("OpponentRobot", CHAR_DIR)):
        before = set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=os.path.join(folder, f"{name}.fbx"))
        imported[name] = next(o for o in set(bpy.data.objects) - before if o.parent is None)
    # Shoulders ~0.85 m above the 0.4 m canvas; the opponent faces the player (rotated 180).
    imported["PlayerRobot"].location = ub((0, 1.25, -0.9))
    opponent = imported["OpponentRobot"]
    opponent.matrix_world = (Matrix.Translation(ub((0, 1.25, 0.9))) @ Matrix.Rotation(math.pi, 4, "Z")
                             @ opponent.matrix_world.to_3x3().to_4x4())
    setup_preview((3.2, 2.6, -4.2), (0, 0.9, 0), lens=35, res=(1400, 900))
    render(os.path.join(PREVIEW_DIR, "Lineup.png"))


def main():
    os.makedirs(PREVIEW_DIR, exist_ok=True)
    os.makedirs(CHAR_DIR, exist_ok=True)
    os.makedirs(ENV_DIR, exist_ok=True)
    robot_cam, robot_target = (1.0, 0.15, 2.2), (0, -0.2, 0.1)
    for name, cfg in (("PlayerRobot", player_robot), ("OpponentRobot", opponent_robot)):
        right = Vector(GUARD[name])  # the robot's right glove (+x)
        views = [("Glove", right + Vector((0.5, 0.35, 0.6)), right + Vector((0, 0, -0.05)), 50, "Right Glove"),
                 ("GloveBack", right + Vector((0.7, 0.2, -0.5)), right + Vector((0, 0, -0.07)), 50, "Right Glove"),
                 ("Arm", right + Vector((1.0, 0.3, 0.2)), right + Vector((0, -0.1, -0.15)), 45, None)]
        make(name, lambda cfg=cfg: build_robot(cfg()), CHAR_DIR, robot_cam, robot_target, extra_views=views)
    make("BoxingRing", boxing_ring, ENV_DIR, (9.0, 7.0, -13.0), (0, 0.5, 1.0), lens=28, res=(1400, 900))
    make("Floor", floor, ENV_DIR, (8.0, 6.0, -12.0), (0, 0, 0), lens=28, res=(1200, 800))
    lineup()


if __name__ == "__main__":
    main()
