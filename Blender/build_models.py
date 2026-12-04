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
TEX_DIR = os.path.join(ROOT, "Assets", "Textures", "Environment")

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


def box_uv(bm):
    """Box-projected UVs in meters (Unity space): each face uses the plane its normal faces most."""
    layer = bm.loops.layers.uv.verify()
    bm.normal_update()
    for face in bm.faces:
        n = face.normal
        axis = max(range(3), key=lambda i: abs(n[i]))
        for loop in face.loops:
            p = loop.vert.co
            loop[layer].uv = (p.z, p.y) if axis == 0 else (p.x, p.z) if axis == 1 else (p.x, p.y)


def obj(name, bm, material, parent):
    """Mesh object from a bmesh built in its parent's local Unity space. Textured materials get box-projected UVs."""
    if material.node_tree and any(n.type == "TEX_IMAGE" for n in material.node_tree.nodes):
        box_uv(bm)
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


def material(name, color, roughness=0.4, coat=0.0, metallic=0.0, emission=None, strength=0.0,
             albedo=None, normal=None, tiling=1.0, bump=1.0):
    """
    color / emission: hex string or linear RGB tuple.
    albedo / normal: texture names in TEX_DIR (see make_textures); albedo is a grayscale detail map
    multiplied with the color, as in Unity's URP Lit (_BaseMap tinted by _BaseColor). tiling: repeats per meter.
    """
    if isinstance(color, str):
        color = hex_color(color)
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    m.diffuse_color = (*color, 1.0)
    m.roughness = roughness
    nodes, links = m.node_tree.nodes, m.node_tree.links
    bsdf = next(n for n in nodes if n.type == "BSDF_PRINCIPLED")
    inputs = bsdf.inputs

    if albedo or normal:
        coords = nodes.new("ShaderNodeTexCoord")
        mapping = nodes.new("ShaderNodeMapping")
        mapping.inputs["Scale"].default_value = (tiling, tiling, 1)
        links.new(coords.outputs["UV"], mapping.inputs["Vector"])

        def image_node(tex_name, non_color):
            node = nodes.new("ShaderNodeTexImage")
            node.image = bpy.data.images.load(os.path.join(TEX_DIR, tex_name + ".png"), check_existing=True)
            if non_color:
                node.image.colorspace_settings.name = "Non-Color"
            links.new(mapping.outputs["Vector"], node.inputs["Vector"])
            return node

        if albedo:
            tint = nodes.new("ShaderNodeVectorMath")
            tint.operation = "MULTIPLY"
            tint.inputs[1].default_value = color
            links.new(image_node(albedo, False).outputs["Color"], tint.inputs[0])
            links.new(tint.outputs[0], inputs["Base Color"])
        if normal:
            normal_map = nodes.new("ShaderNodeNormalMap")
            normal_map.inputs["Strength"].default_value = bump
            links.new(image_node(normal, True).outputs["Color"], normal_map.inputs["Color"])
            links.new(normal_map.outputs["Normal"], inputs["Normal"])

    def put(key, value):
        if key in inputs:
            inputs[key].default_value = value

    if not inputs["Base Color"].is_linked:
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


# ---------------------------------------------------------------- environment textures

TEX_SIZE = 512


def _periodic_noise(rng, size, cells):
    """Tileable value noise: a random cells x cells grid, smoothly interpolated (wraps at the edges)."""
    import numpy as np
    grid = rng.random((cells, cells))
    t = np.arange(size) * cells / size
    i0 = np.floor(t).astype(int)
    f = t - i0
    f = f * f * (3 - 2 * f)
    i1 = (i0 + 1) % cells
    rows = grid[i0][:, i0] * (1 - f)[None, :] + grid[i0][:, i1] * f[None, :]
    rows1 = grid[i1][:, i0] * (1 - f)[None, :] + grid[i1][:, i1] * f[None, :]
    return rows * (1 - f)[:, None] + rows1 * f[:, None]


def _fbm(rng, size, base_cells, octaves, falloff=0.5):
    import numpy as np
    total, amp, norm = np.zeros((size, size)), 1.0, 0.0
    for o in range(octaves):
        total += _periodic_noise(rng, size, base_cells * 2 ** o) * amp
        norm += amp
        amp *= falloff
    return total / norm


def _save_png(name, rgb):
    import numpy as np
    h, w = rgb.shape[:2]
    rgba = np.ones((h, w, 4), dtype=np.float32)
    rgba[..., :3] = np.clip(rgb, 0, 1)
    img = bpy.data.images.new(name, w, h, alpha=False)
    img.pixels.foreach_set(rgba.ravel())
    img.filepath_raw = os.path.join(TEX_DIR, name + ".png")
    img.file_format = "PNG"
    img.save()
    bpy.data.images.remove(img)


def _gray(v):
    import numpy as np
    return np.repeat(v[..., None], 3, axis=2)


def _normal_from_height(height, strength):
    """OpenGL-style normal map (green = up in texture space), as both Blender and Unity expect."""
    import numpy as np
    dx = (np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)) * 0.5 * strength
    dy = (np.roll(height, -1, axis=0) - np.roll(height, 1, axis=0)) * 0.5 * strength
    n = np.stack((-dx, -dy, np.ones_like(height)), axis=2)
    n /= np.linalg.norm(n, axis=2, keepdims=True)
    return n * 0.5 + 0.5


def make_textures():
    """
    Tileable 512 px detail textures for the arena (Assets/Textures/Environment). The albedo maps are
    near-white grayscale; the material color tints them (Blender: multiply, Unity: _BaseColor).
    Pixel rows run bottom to top (Blender's order), so +y in the arrays is +v in UV space.
    """
    import numpy as np
    os.makedirs(TEX_DIR, exist_ok=True)
    rng = np.random.default_rng(7)
    n = TEX_SIZE
    v, u = np.mgrid[0:n, 0:n] / n

    # Fabric (ring canvas): plain weave, threads alternating over and under.
    threads = 48
    fu, fv = (u * threads) % 1.0, (v * threads) % 1.0
    over = ((np.floor(u * threads) + np.floor(v * threads)) % 2).astype(bool)
    across = np.sin(np.pi * np.where(over, fv, fu))
    along = 0.75 + 0.25 * np.cos(np.pi * (np.where(over, fu, fv) * 2 - 1)) ** 2
    weave = across * along
    fuzz = _fbm(rng, n, 64, 3)
    blotch = _fbm(rng, n, 4, 4)
    height = weave * 0.8 + fuzz * 0.2
    _save_png("Fabric_Albedo", _gray(0.80 + 0.12 * weave + 0.06 * fuzz + 0.06 * (blotch - 0.5)))
    _save_png("Fabric_Normal", _normal_from_height(height, 10.0))

    # Concrete (stands, steps): soft mottling, fine grain and small pits.
    mottle = _fbm(rng, n, 4, 5)
    grain = _fbm(rng, n, 128, 2)
    pits = (rng.random((n, n)) > 0.996).astype(float)
    pits = np.maximum(pits, 0.6 * (np.roll(pits, 1, 0) + np.roll(pits, 1, 1)))
    _save_png("Concrete_Albedo", _gray(0.70 + 0.22 * (mottle - 0.5) * 2 * 0.5 + 0.10 * grain - 0.25 * pits))
    _save_png("Concrete_Normal", _normal_from_height(mottle * 0.6 + grain * 0.6 - pits * 0.8, 6.0))

    # Tiles (arena floor): 2 x 2 polished tiles per texture with grout lines and per-tile shading.
    tiles = 2
    tu, tv = (u * tiles) % 1.0, (v * tiles) % 1.0
    edge = np.minimum(np.minimum(tu, 1 - tu), np.minimum(tv, 1 - tv))
    grout = 1.0 - np.clip((edge - 0.006) / 0.006, 0, 1)
    bevel = np.clip(edge / 0.02, 0, 1)
    tile_id = (np.floor(u * tiles) + tiles * np.floor(v * tiles)).astype(int)
    tile_shade = rng.random(tiles * tiles)[tile_id]
    streaks = _fbm(rng, n, 8, 4)
    _save_png("Tiles_Albedo", _gray((0.86 + 0.08 * (tile_shade - 0.5) + 0.08 * (streaks - 0.5)) * (1 - 0.55 * grout)))
    _save_png("Tiles_Normal", _normal_from_height(np.sqrt(bevel) * 0.6 + streaks * 0.08, 8.0))

    # Grain (painted metal, vinyl pads): fine, subtle surface texture.
    _save_png("Grain_Normal", _normal_from_height(_fbm(rng, n, 64, 3) * 0.7 + _fbm(rng, n, 16, 2) * 0.3, 4.0))


# ---------------------------------------------------------------- environment geometry

def rbox(center, size, radius=0.02, segments=3, matrix=None, bm=None):
    """Box with rounded (beveled) edges. matrix: optional transform applied after centering."""
    bm = bm or bmesh.new()
    before = set(bm.verts)
    verts = bmesh.ops.create_cube(bm, size=1.0)["verts"]
    bmesh.ops.scale(bm, vec=Vector(size), verts=verts)
    r = min(radius, min(size) * 0.45)
    if r > 0:
        edges = list({e for v in verts for e in v.link_edges})
        bmesh.ops.bevel(bm, geom=verts + edges, offset=r, segments=segments, profile=0.5,
                        affect="EDGES", clamp_overlap=True)
        verts = [v for v in bm.verts if v not in before]
    m = Matrix.Translation(Vector(center))
    if matrix is not None:
        m = matrix @ m
    bmesh.ops.transform(bm, matrix=m, verts=verts)
    return bm


def band(y, r_in, r_out, h, seg=64, bm=None):
    """Flat ring (annulus) lying on y, h thick: painted circles on the canvas."""
    bm = bm or bmesh.new()
    rings = []
    for r, yy in ((r_in, y), (r_out, y), (r_out, y + h), (r_in, y + h)):
        rings.append([bm.verts.new((r * math.cos(a), yy, r * math.sin(a)))
                      for a in (2 * math.pi * i / seg for i in range(seg))])
    for a, b in zip(rings, rings[1:] + rings[:1]):
        for i in range(seg):
            k = (i + 1) % seg
            bm.faces.new((a[i], a[k], b[k], b[i]))
    return bm


def transformed(bm, matrix, build):
    """Runs build(bm) and applies matrix to only the geometry it added."""
    before = set(bm.verts)
    build(bm)
    bmesh.ops.transform(bm, matrix=matrix, verts=[v for v in bm.verts if v not in before])
    return bm


def look_matrix(pos, forward, up=(0, 1, 0)):
    """Unity-space TRS (no scale) at pos with +Z along forward."""
    f = Vector(forward).normalized()
    r = Vector(up).cross(f).normalized()
    u = f.cross(r)
    m = Matrix((r, u, f)).transposed().to_4x4()
    m.translation = Vector(pos)
    return m


# Light truss and lamps (BoxingRing). Lamp heads aim at TARGET; PrefabLibrary adds a Unity spot light
# LENS_Z in front of each "Lamp N Head" pivot, pointing along its +Z.
TRUSS_Y = 6.5
TRUSS_HALF = 3.5
TRUSS_W = 0.3
LAMP_DROP = 0.32
LENS_Z = 0.15
LAMP_TARGET = Vector((0, 1.0, 0))


def truss_beam(p0, p1, w, bm):
    """Square box truss from p0 to p1: four chords with zigzag lacing on every face."""
    p0, p1 = Vector(p0), Vector(p1)
    axis = (p1 - p0).normalized()
    side = Vector((0, 1, 0)).cross(axis).normalized()
    up = axis.cross(side)
    offsets = [(side * sx + up * sy) * (w / 2) for sx, sy in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    for o in offsets:
        cylinder(p0 + o, p1 + o, 0.025, seg=12, bm=bm)
    length = (p1 - p0).length
    steps = max(2, round(length / 0.5))
    for f in range(4):
        a, b = offsets[f], offsets[(f + 1) % 4]
        for s in range(steps):
            t0, t1 = s / steps, (s + 1) / steps
            q0 = p0 + (p1 - p0) * t0 + (a if s % 2 == 0 else b)
            q1 = p0 + (p1 - p0) * t1 + (b if s % 2 == 0 else a)
            cylinder(q0, q1, 0.009, seg=6, bm=bm)
    return bm


def lamp(index, parent, pos, mats):
    """
    Stage PAR lamp hanging from the truss: clamp, yoke, and a tilting head (can with cooling fins,
    lens and barn doors). The "Lamp N" object yaws toward the ring, "Lamp N Head" pitches down to it.
    """
    world = Vector((0, TRUSS_Y, 0)) + Vector(pos)
    to_target = LAMP_TARGET - world
    flat = Vector((to_target.x, 0, to_target.z))
    root = empty(f"Lamp {index}", parent, unity_matrix=look_matrix(pos, flat))

    # Clamp around the bottom chord, stem and yoke.
    bm = rbox((0, 0, 0), (0.08, 0.075, 0.08), 0.012)
    cylinder((-0.055, 0, 0), (0.055, 0, 0), 0.012, seg=12, bm=bm)  # clamp bolt
    cylinder((0, -0.03, 0), (0, -0.075, 0), 0.018, seg=16, bm=bm)
    rbox((0, -0.085, 0), (0.37, 0.026, 0.05), 0.01, bm=bm)
    for side in (-1, 1):
        rbox((side * 0.172, -0.21, 0), (0.026, 0.28, 0.05), 0.01, bm=bm)
    obj(f"Lamp {index} Yoke", bm, mats["lamp"], root)
    bm = bmesh.new()
    for side in (-1, 1):
        cylinder((side * 0.185, -LAMP_DROP, 0), (side * 0.215, -LAMP_DROP, 0), 0.032, seg=20, bm=bm)
    obj(f"Lamp {index} Knobs", bm, mats["dark"], root)

    head_world = world + Vector((0, -LAMP_DROP, 0))
    aim = LAMP_TARGET - head_world
    pitch = math.atan2(-aim.y, Vector((aim.x, 0, aim.z)).length)
    head = empty(f"Lamp {index} Head", root,
                 unity_matrix=Matrix.Translation((0, -LAMP_DROP, 0)) @ Matrix.Rotation(pitch, 4, "X"))

    # Can: tapered body, rounded back, cooling fins, front bezel, trunnion hubs.
    bm = cylinder((0, 0, -0.16), (0, 0, 0.13), 0.112, 0.128, seg=40)
    ellipsoid((0, 0, -0.16), (0.112, 0.112, 0.07), 40, 16, bm=bm)
    for k in range(4):
        z = -0.13 + k * 0.04
        torus((0, 0, z), (0, 0, 1), 0.114 + (z + 0.16) * 0.055 + 0.002, 0.007, 40, 8, bm=bm)
    for side in (-1, 1):
        cylinder((side * 0.11, 0, 0), (side * 0.185, 0, 0), 0.022, seg=16, bm=bm)
    obj(f"Lamp {index} Body", bm, mats["lamp"], head)
    obj(f"Lamp {index} Bezel", torus((0, 0, 0.133), (0, 0, 1), 0.124, 0.013, 40, 10), mats["dark"], head)
    obj(f"Lamp {index} Lens", cylinder((0, 0, 0.12), (0, 0, 0.138), 0.113, seg=40), mats["lens"], head)

    # Barn doors: four flaps opened wider than the light cone so they don't cut the beam.
    bm = bmesh.new()
    for k in range(4):
        spin = Matrix.Rotation(k * math.pi / 2, 4, "Z")
        hinge = Matrix.Translation((0, 0.136, 0.145)) @ Matrix.Rotation(-math.radians(42), 4, "X")
        transformed(bm, spin @ hinge, lambda b: rbox((0, 0, 0.065), (0.2, 0.006, 0.13), 0.003, 2, bm=b))
        transformed(bm, spin, lambda b: cylinder((-0.1, 0.136, 0.145), (0.1, 0.136, 0.145), 0.007, seg=8, bm=b))
    obj(f"Lamp {index} Barn Doors", bm, mats["dark"], head)
    return root


def arena_materials():
    return {
        "canvas": material("Arena_Canvas", "D01F2E", roughness=0.85, albedo="Fabric_Albedo", normal="Fabric_Normal",
                           tiling=2.0, bump=0.6),
        "red": material("Arena_Red", "D01F2E", roughness=0.4, normal="Grain_Normal", tiling=2.0, bump=0.15),
        "blue": material("Arena_Blue", "1F4FCF", roughness=0.4, normal="Grain_Normal", tiling=2.0, bump=0.15),
        "white": material("Arena_White", "EEF0F4", roughness=0.35),
        "ground": material("Arena_Ground", "121A33", roughness=0.45, albedo="Tiles_Albedo", normal="Tiles_Normal",
                           tiling=0.5),
        "concrete": material("Arena_Concrete", "4A505E", roughness=0.85, albedo="Concrete_Albedo",
                             normal="Concrete_Normal", tiling=0.5),
        "truss": material("Arena_Truss", "B8BCC4", roughness=0.3, metallic=0.85),
        "lamp": material("Arena_LampBody", "1A1B1F", roughness=0.45),
        "lens": material("Arena_LampLens", "FFF1D6", roughness=0.2, emission="FFF1D6", strength=8.0),
        "dark": material("Arena_Dark", "2A2C31", roughness=0.5),
    }


def boxing_ring():
    size, floor_h = 5.0, 0.4  # rope square (post to post) and canvas height, as the game expects
    half = size / 2
    mats = arena_materials()

    root = empty("BoxingRing")
    obj("Arena Floor", plane((0, 0, 0), 40, 40), mats["ground"], root)

    # ---- Ring: canvas overhanging a blue skirt, white trim, posts, corner pads, ropes, steps.
    ring = empty("Ring", root)
    obj("Canvas", rbox((0, floor_h - 0.05, 0), (size + 0.6, 0.1, size + 0.6), 0.03), mats["canvas"], ring)
    skirt = size + 0.5
    obj("Skirt", rbox((0, 0.15, 0), (skirt, 0.3, skirt), 0.04), mats["blue"], ring)
    obj("Skirt Trim", rbox((0, 0.285, 0), (skirt + 0.04, 0.03, skirt + 0.04), 0.012), mats["white"], ring)
    obj("Kick Plate", rbox((0, 0.03, 0), (skirt + 0.02, 0.06, skirt + 0.02), 0.015), mats["dark"], ring)

    bm = bmesh.new()  # painted lines: square border inside the ropes and a center circle
    inset, line = half - 0.25, 0.07
    for sx, sz, dims in ((0, 1, (2 * inset + line, 0.004, line)), (0, -1, (2 * inset + line, 0.004, line)),
                         (1, 0, (line, 0.004, 2 * inset)), (-1, 0, (line, 0.004, 2 * inset))):
        box((sx * inset, floor_h + 0.002, sz * inset), dims, bm=bm)
    band(floor_h, 0.82, 0.86, 0.004, 96, bm=bm)
    obj("Canvas Lines", bm, mats["white"], ring)
    obj("Center Logo", band(floor_h, 0.5, 0.74, 0.003, 96), mats["blue"], ring)

    corners = [Vector(c) for c in ((-half, 0, -half), (half, 0, -half), (half, 0, half), (-half, 0, half))]
    top = floor_h + 1.2
    for i, corner in enumerate(corners):
        bm = cylinder(corner + Vector((0, floor_h, 0)), corner + Vector((0, top, 0)), 0.055, seg=32)
        sphere(corner + Vector((0, top, 0)), 0.06, 32, 16, bm=bm)
        cylinder(corner + Vector((0, floor_h - 0.01, 0)), corner + Vector((0, floor_h + 0.03, 0)), 0.09, seg=32, bm=bm)
        obj(f"Post {i + 1}", bm, mats["white"], ring)
        # Corner pad facing the ring center: red corner (opponent side), blue corner, two neutral.
        inward = Vector((-corner.x, 0, -corner.z)).normalized()
        pad_mat = {2: mats["red"], 0: mats["blue"]}.get(i, mats["white"])
        pad = look_matrix(corner + Vector((0, floor_h + 0.75, 0)) + inward * 0.02, inward)
        obj(f"Corner Pad {i + 1}", rbox((0, 0, 0), (0.2, 0.95, 0.2), 0.06, 4, matrix=pad), pad_mat, ring)

    # Three ropes per side (from the bottom: red, blue, red), except behind the player (it would block
    # the camera). White ties hold them together at thirds.
    rope_mats = (mats["red"], mats["blue"], mats["red"])
    rope_heights = [floor_h + 0.4 + r * 0.35 for r in range(3)]
    ropes = empty("Ropes", ring)
    ties = bmesh.new()
    for s in range(4):
        p, q = corners[s], corners[(s + 1) % 4]
        if p.z < 0 and q.z < 0:
            continue
        for r, h in enumerate(rope_heights):
            off = Vector((0, h, 0))
            obj(f"Rope {s + 1}-{r + 1}", cylinder(p + off, q + off, 0.022, seg=16), rope_mats[r], ropes)
        for t in (1 / 3, 2 / 3):
            c = p + (q - p) * t
            m = look_matrix(c + Vector((0, (rope_heights[0] + rope_heights[-1]) / 2, 0)), q - p)
            rbox((0, 0, 0), (0.058, rope_heights[-1] - rope_heights[0] + 0.06, 0.035), 0.012, 2, matrix=m, bm=ties)
    obj("Rope Ties", ties, mats["white"], ropes)

    bm = bmesh.new()  # steps up to the apron on the -x side
    for i in range(3):
        depth = 0.3 * (3 - i)
        rbox((-(size + 0.6) / 2 - depth / 2, (i + 1) * 0.065, 0), (depth, (i + 1) * 0.13, 1.1), 0.02, bm=bm)
    obj("Steps", bm, mats["concrete"], ring)

    # ---- Barriers around the floor, with aisles at the corners.
    barriers = empty("Barriers", root)
    panels, rails = bmesh.new(), bmesh.new()
    d = 6.4
    for dx, dz in ((0, 1), (1, 0), (0, -1), (-1, 0)):
        along = Vector((dz, 0, dx))
        out = Vector((dx, 0, dz))
        for k in range(6):
            c = out * d + along * (-5.0 + k * 2.0) + Vector((0, 0.5, 0))
            rbox((0, 0, 0), (1.9, 1.0, 0.08), 0.03, matrix=look_matrix(c, out), bm=panels)
        cylinder(out * d + along * -6 + Vector((0, 1.03, 0)), out * d + along * 6 + Vector((0, 1.03, 0)), 0.04,
                 seg=16, bm=rails)
    obj("Barrier Panels", panels, mats["blue"], barriers)
    obj("Barrier Rails", rails, mats["white"], barriers)

    # ---- Stands: concrete risers with rows of seats, alternating red and blue rows.
    stands = empty("Stands", root)
    for s, (dx, dz) in enumerate(((0, 1), (1, 0), (0, -1), (-1, 0))):
        out = Vector((dx, 0, dz))
        along = Vector((dz, 0, dx))
        risers = bmesh.new()
        seats = {0: bmesh.new(), 1: bmesh.new()}
        for row in range(5):
            dist = 7.5 + row * 0.9
            height = 0.45 * (row + 1)
            frame = look_matrix(out * dist, -out)  # +Z toward the ring
            rbox((0, height / 2, 0), (14, height, 0.9), 0.03, 2, matrix=frame, bm=risers)
            seat_bm = seats[row % 2]
            for k in range(24):
                x = -6.9 + (k + 0.5) * 13.8 / 24
                rbox((x, height + 0.2, 0.05), (0.46, 0.06, 0.42), 0.02, 1, matrix=frame, bm=seat_bm)
                rbox((x, height + 0.42, -0.17), (0.46, 0.42, 0.05), 0.02, 1, matrix=frame, bm=seat_bm)
                rbox((x, height + 0.09, 0.0), (0.08, 0.18, 0.2), 0.01, 1, matrix=frame, bm=seat_bm)
        obj(f"Stand {s + 1}", risers, mats["concrete"], stands)
        obj(f"Stand {s + 1} Seats Blue", seats[0], mats["blue"], stands)
        obj(f"Stand {s + 1} Seats Red", seats[1], mats["red"], stands)

    # ---- Lighting truss over the ring, hung from the ceiling, with a lamp under each corner.
    truss = empty("Light Truss", root, (0, TRUSS_Y, 0))
    t = TRUSS_HALF
    bm = bmesh.new()
    for p0, p1 in (((-t, 0, t), (t, 0, t)), ((-t, 0, -t), (t, 0, -t)), ((t, 0, -t), (t, 0, t)), ((-t, 0, -t), (-t, 0, t))):
        truss_beam(p0, p1, TRUSS_W, bm)
    for x, z in ((-t, -t), (t, -t), (t, t), (-t, t)):
        rbox((x, 0, z), (TRUSS_W + 0.06, TRUSS_W + 0.06, TRUSS_W + 0.06), 0.03, bm=bm)
        cylinder((x, TRUSS_W / 2, z), (x, 14 - TRUSS_Y, z), 0.008, seg=6, bm=bm)  # hanging cables
    obj("Truss", bm, mats["truss"], truss)
    hang = -(TRUSS_W + 0.06) / 2 - 0.0375  # clamp under the corner block
    for i, (x, z) in enumerate(((-1, -1), (1, -1), (1, 1), (-1, 1))):
        lamp(i + 1, truss, (x * t, hang, z * t), mats)
    preview_spots()
    return root


def preview_spots():
    """Blender spot lights matching the Unity ones PrefabLibrary adds to each lamp head (preview only)."""
    bpy.context.view_layer.update()
    for ob in list(bpy.data.objects):
        if not (ob.name.startswith("Lamp ") and ob.name.endswith(" Head")):
            continue
        mw = ob.matrix_world
        pos = mw @ ub((0, 0, LENS_Z))
        forward = (mw.to_3x3() @ ub((0, 0, 1))).normalized()
        data = bpy.data.lights.new(ob.name + " Spot", "SPOT")
        data.energy = 1500
        data.color = (1.0, 0.92, 0.8)
        data.spot_size = math.radians(60)
        data.spot_blend = 0.35
        data.shadow_soft_size = 0.1
        light = link(bpy.data.objects.new(ob.name + " Spot", data))
        light.location = pos
        light.rotation_euler = forward.to_track_quat("-Z", "Y").to_euler()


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
        path_mode="STRIP")  # textures are assigned in Unity (PrefabLibrary), not embedded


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
    # FBX import drops the texture tint and paths: put the arena's own materials back.
    fresh = {m.name.split(".")[0]: m for m in arena_materials().values()}
    for ob in imported["BoxingRing"].children_recursive:
        for slot in getattr(ob, "material_slots", []):
            base = slot.material.name.split(".")[0] if slot.material else None
            if base in fresh:
                slot.material = fresh[base]
    setup_preview((3.2, 2.6, -4.2), (0, 0.9, 0), lens=35, res=(1400, 900))
    preview_spots()
    render(os.path.join(PREVIEW_DIR, "Lineup.png"))


def main():
    os.makedirs(PREVIEW_DIR, exist_ok=True)
    os.makedirs(CHAR_DIR, exist_ok=True)
    os.makedirs(ENV_DIR, exist_ok=True)
    reset()
    make_textures()
    robot_cam, robot_target = (1.0, 0.15, 2.2), (0, -0.2, 0.1)
    for name, cfg in (("PlayerRobot", player_robot), ("OpponentRobot", opponent_robot)):
        right = Vector(GUARD[name])  # the robot's right glove (+x)
        views = [("Glove", right + Vector((0.5, 0.35, 0.6)), right + Vector((0, 0, -0.05)), 50, "Right Glove"),
                 ("GloveBack", right + Vector((0.7, 0.2, -0.5)), right + Vector((0, 0, -0.07)), 50, "Right Glove"),
                 ("Arm", right + Vector((1.0, 0.3, 0.2)), right + Vector((0, -0.1, -0.15)), 45, None)]
        make(name, lambda cfg=cfg: build_robot(cfg()), CHAR_DIR, robot_cam, robot_target, extra_views=views)
    make("BoxingRing", boxing_ring, ENV_DIR, (9.0, 7.0, -13.0), (0, 0.5, 1.0), lens=28, res=(1400, 900),
         extra_views=[("Lamp", (2.3, 5.2, 1.6), (3.5, 5.85, 3.5), 50, None),
                      ("Corner", (0.6, 1.9, 0.4), (2.5, 0.9, 2.5), 35, None)])
    make("Floor", floor, ENV_DIR, (8.0, 6.0, -12.0), (0, 0, 0), lens=28, res=(1200, 800))
    lineup()


if __name__ == "__main__":
    main()
