"""Bake seamless Indian-street textures for Test Town in Blender (procedural shaders -> PNG).

    "C:/Program Files/Blender Foundation/Blender 5.0/blender.exe" --background --factory-startup \
        --python tools/blender/town_textures.py

Writes into Assets/Textures/TestTown/:
  ground_dry_albedo / _normal   dry grass, bare dirt and pebbles (tile ~4 m)
  road_worn_albedo / _normal    the MB Road System road texture (same lane markings) with repair
                                patches, cracks, oil stains, tyre polish and dust at the edges
  pavers_worn_albedo / _normal  the paving-stone texture with grime in the joints and stains
  plaster_albedo / _normal      weathered painted plaster for building walls

Every pattern is sampled on a 4D torus (x = cos u, y = sin u, z = cos v, w = sin v), so the
textures tile with no seams. Normal maps are derived from a baked height map (numpy, wrap-around).
"""
import math
import os

import bpy
import numpy as np

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "Assets", "Textures", "TestTown")
ROAD_SRC = os.path.join(ROOT, "Assets", "Samples", "MB Road System", "2.2.1", "Roads and Intersections", "Textures")
SIZE = 1024
os.makedirs(OUT, exist_ok=True)

scene = bpy.context.scene
scene.render.engine = "CYCLES"
scene.cycles.samples = 1
scene.cycles.device = "CPU"
for ob in list(bpy.data.objects):
    bpy.data.objects.remove(ob, do_unlink=True)
bpy.ops.mesh.primitive_plane_add(size=2)
plane = bpy.context.active_object


# ---------------------------------------------------------------- node helpers
class G:
    """Tiny builder around one material's node tree."""

    def __init__(self, name):
        self.mat = bpy.data.materials.new(name)
        self.mat.use_nodes = True
        self.nt = self.mat.node_tree
        self.nt.nodes.clear()
        self.x = 0
        uv = self.node("ShaderNodeTexCoord")
        sep = self.node("ShaderNodeSeparateXYZ")
        self.link(uv.outputs["UV"], sep.inputs[0])
        self.u, self.v = sep.outputs[0], sep.outputs[1]

    def node(self, kind, **props):
        n = self.nt.nodes.new(kind)
        n.location = (self.x, 0)
        self.x += 200
        for k, val in props.items():
            setattr(n, k, val)
        return n

    def link(self, a, b):
        self.nt.links.new(a, b)

    def math(self, op, a, b=None, clamp=False):
        n = self.node("ShaderNodeMath", operation=op, use_clamp=clamp)
        for i, val in enumerate((a, b)):
            if val is None:
                continue
            if isinstance(val, (int, float)):
                n.inputs[i].default_value = val
            else:
                self.link(val, n.inputs[i])
        return n.outputs[0]

    def torus(self, freq):
        """4D torus coordinates for integer `freq` repeats: (vector, w) for 4D textures."""
        r = freq / (2 * math.pi)
        tu = self.math("MULTIPLY", self.u, 2 * math.pi)
        tv = self.math("MULTIPLY", self.v, 2 * math.pi)
        comb = self.node("ShaderNodeCombineXYZ")
        self.link(self.math("MULTIPLY", self.math("COSINE", tu), r), comb.inputs[0])
        self.link(self.math("MULTIPLY", self.math("SINE", tu), r), comb.inputs[1])
        self.link(self.math("MULTIPLY", self.math("COSINE", tv), r), comb.inputs[2])
        w = self.math("MULTIPLY", self.math("SINE", tv), r)
        return comb.outputs[0], w

    def noise(self, freq, detail=4.0, rough=0.55, seed=0.0, lac=2.0):
        vec, w = self.torus(freq)
        n = self.node("ShaderNodeTexNoise", noise_dimensions="4D")
        n.inputs["Detail"].default_value = detail
        n.inputs["Roughness"].default_value = rough
        n.inputs["Lacunarity"].default_value = lac
        n.inputs["Scale"].default_value = 1.0
        self.link(vec, n.inputs["Vector"])
        self.link(self.math("ADD", w, seed * 17.31), n.inputs["W"])
        return n.outputs["Fac"]

    def voronoi(self, freq, feature="F1", out="Distance", seed=0.0, rand=1.0):
        vec, w = self.torus(freq)
        n = self.node("ShaderNodeTexVoronoi", voronoi_dimensions="4D", feature=feature)
        n.inputs["Scale"].default_value = 1.0
        n.inputs["Randomness"].default_value = rand
        self.link(vec, n.inputs["Vector"])
        self.link(self.math("ADD", w, seed * 11.7), n.inputs["W"])
        return n.outputs[out]

    def ramp(self, fac, stops):
        n = self.node("ShaderNodeValToRGB")
        cr = n.color_ramp
        cr.elements[0].position, cr.elements[0].color = stops[0][0], (*stops[0][1], 1)
        cr.elements[1].position, cr.elements[1].color = stops[-1][0], (*stops[-1][1], 1)
        for pos, col in stops[1:-1]:
            e = cr.elements.new(pos)
            e.color = (*col, 1)
        self.link(fac, n.inputs["Fac"])
        return n.outputs["Color"]

    def mix(self, fac, a, b, blend="MIX"):
        n = self.node("ShaderNodeMix", data_type="RGBA", blend_type=blend)
        for sock, val in ((n.inputs[0], fac), (n.inputs[6], a), (n.inputs[7], b)):
            if isinstance(val, (int, float)):
                sock.default_value = val
            elif isinstance(val, tuple):
                sock.default_value = (*val, 1)
            else:
                self.link(val, sock)
        return n.outputs[2]

    def image(self, path):
        n = self.node("ShaderNodeTexImage")
        n.image = bpy.data.images.load(path)
        n.extension = "REPEAT"
        uv = self.node("ShaderNodeTexCoord")
        self.link(uv.outputs["UV"], n.inputs["Vector"])
        return n.outputs["Color"]

    def smooth(self, x, lo, hi):
        n = self.node("ShaderNodeMapRange", interpolation_type="SMOOTHSTEP")
        n.inputs["From Min"].default_value = lo
        n.inputs["From Max"].default_value = hi
        self.link(x, n.inputs["Value"])
        return n.outputs["Result"]


def bake(g, color_socket, filename, srgb=True):
    """Bake `color_socket` (emission) on the plane into OUT/filename.png."""
    out = g.node("ShaderNodeOutputMaterial")
    em = g.node("ShaderNodeEmission")
    g.link(color_socket, em.inputs["Color"])
    g.link(em.outputs[0], out.inputs["Surface"])
    img = bpy.data.images.new(filename, SIZE, SIZE, alpha=False, float_buffer=not srgb)
    img.colorspace_settings.name = "sRGB" if srgb else "Non-Color"
    tex = g.node("ShaderNodeTexImage")
    tex.image = img
    g.nt.nodes.active = tex
    plane.data.materials.clear()
    plane.data.materials.append(g.mat)
    bpy.context.view_layer.objects.active = plane
    plane.select_set(True)
    bpy.ops.object.bake(type="EMIT", margin=0)
    img.filepath_raw = os.path.join(OUT, filename + ".png")
    img.file_format = "PNG"
    img.save()
    print("baked", filename)
    return img


def height_to_normal(img, filename, strength):
    """Tangent-space normal map (OpenGL / Unity convention) from a baked height image."""
    px = np.array(img.pixels[:], dtype=np.float32).reshape(SIZE, SIZE, 4)[:, :, 0]
    dx = (np.roll(px, -1, axis=1) - np.roll(px, 1, axis=1)) * strength
    dy = (np.roll(px, -1, axis=0) - np.roll(px, 1, axis=0)) * strength
    n = np.dstack([-dx, -dy, np.ones_like(px)])
    n /= np.linalg.norm(n, axis=2, keepdims=True)
    rgba = np.dstack([n * 0.5 + 0.5, np.ones_like(px)])
    out = bpy.data.images.new(filename, SIZE, SIZE, alpha=False)
    out.colorspace_settings.name = "Non-Color"
    out.pixels[:] = rgba.ravel()
    out.filepath_raw = os.path.join(OUT, filename + ".png")
    out.file_format = "PNG"
    out.save()
    print("normal", filename)


# ---------------------------------------------------------------- ground: dry grass, dirt, pebbles
def ground():
    g = G("ground")
    patches = g.noise(3, detail=6, rough=0.6, seed=1)                      # where dirt shows through
    dirt_mask = g.smooth(patches, 0.47, 0.62)
    blades = g.noise(160, detail=2, rough=0.7, seed=2)                      # fine grass streaks
    tone = g.noise(12, detail=5, rough=0.5, seed=3)
    grass = g.ramp(g.math("ADD", g.math("MULTIPLY", blades, 0.6), g.math("MULTIPLY", tone, 0.4)),
                   [(0.30, (0.040, 0.050, 0.012)), (0.50, (0.10, 0.10, 0.025)), (0.68, (0.20, 0.16, 0.055)), (0.85, (0.30, 0.24, 0.10))])
    dirt = g.ramp(g.noise(20, detail=6, rough=0.65, seed=4),
                  [(0.30, (0.085, 0.052, 0.028)), (0.55, (0.17, 0.11, 0.06)), (0.80, (0.28, 0.20, 0.12))])
    base = g.mix(dirt_mask, grass, dirt)
    pebble = g.voronoi(220, seed=5)
    pebble_mask = g.math("MULTIPLY", g.smooth(pebble, 0.18, 0.06), dirt_mask)
    col = g.mix(pebble_mask, base, (0.32, 0.29, 0.25))
    bake(g, col, "ground_dry_albedo")

    h = G("ground_h")
    patches = h.noise(3, detail=6, rough=0.6, seed=1)
    dirt_mask = h.smooth(patches, 0.47, 0.62)
    blades = h.noise(160, detail=2, rough=0.7, seed=2)
    height = h.math("ADD", h.math("MULTIPLY", blades, h.math("SUBTRACT", 1.0, dirt_mask)),
                    h.math("MULTIPLY", h.smooth(h.voronoi(220, seed=5), 0.18, 0.04), 0.6))
    img = bake(h, height, "ground_dry_height", srgb=False)
    height_to_normal(img, "ground_dry_normal", 6.0)


# ---------------------------------------------------------------- road: worn asphalt over the original markings
def road():
    g = G("road")
    src = g.image(os.path.join(ROAD_SRC, "Road007_1K_Color.png"))
    # Repair patches: rectangular-ish darker / lighter blotches.
    cells = g.voronoi(5, out="Color", seed=6)
    sep = g.node("ShaderNodeSeparateColor")
    g.link(cells, sep.inputs[0])
    patch_sel = g.math("GREATER_THAN", sep.outputs[0], 0.78)
    patch_edge = g.smooth(g.noise(8, detail=3, seed=7), 0.42, 0.5)
    patch = g.math("MULTIPLY", patch_sel, patch_edge)
    col = g.mix(g.math("MULTIPLY", patch, 0.7), src, (0.030, 0.030, 0.032))
    # Oil stains in the middle of each lane (two lanes across the texture).
    lane_centre = g.math("ABSOLUTE", g.math("SINE", g.math("MULTIPLY", g.u, 4 * math.pi)))
    oil = g.math("MULTIPLY", g.smooth(g.noise(10, detail=4, seed=8), 0.58, 0.72), g.smooth(lane_centre, 0.4, 0.9))
    col = g.mix(g.math("MULTIPLY", oil, 0.5), col, (0.012, 0.012, 0.012))
    # Tyre polish: slightly lighter, smoother bands either side of each lane centre.
    polish = g.math("MULTIPLY", g.smooth(g.math("ABSOLUTE", g.math("SINE", g.math("MULTIPLY", g.u, 8 * math.pi))), 0.7, 1.0), 0.05)
    col = g.mix(polish, col, (0.11, 0.11, 0.11))
    # Dust and sand along both edges.
    edge = g.math("MINIMUM", g.u, g.math("SUBTRACT", 1.0, g.u))
    dust = g.math("MULTIPLY", g.smooth(edge, 0.09, 0.0), g.smooth(g.noise(16, detail=5, seed=9), 0.35, 0.65))
    col = g.mix(g.math("MULTIPLY", dust, 0.7), col, (0.24, 0.18, 0.11))
    # Cracks: thin voronoi edges, only in some places.
    crack_line = g.smooth(g.voronoi(14, feature="DISTANCE_TO_EDGE", seed=10), 0.025, 0.0)
    crack = g.math("MULTIPLY", crack_line, g.smooth(g.noise(4, seed=11), 0.63, 0.70))
    col = g.mix(g.math("MULTIPLY", crack, 0.8), col, (0.006, 0.006, 0.006))
    # Overall grime variation.
    col = g.mix(0.35, col, g.ramp(g.noise(6, detail=6, seed=12), [(0.3, (0.8, 0.8, 0.8)), (0.7, (1.0, 1.0, 1.0))]), blend="MULTIPLY")
    bake(g, col, "road_worn_albedo")

    h = G("road_h")
    grain = h.noise(120, detail=3, rough=0.7, seed=13)
    cells = h.voronoi(5, out="Color", seed=6)
    sep = h.node("ShaderNodeSeparateColor")
    h.link(cells, sep.inputs[0])
    patch = h.math("MULTIPLY", h.math("GREATER_THAN", sep.outputs[0], 0.78), h.smooth(h.noise(8, detail=3, seed=7), 0.42, 0.5))
    crack_line = h.smooth(h.voronoi(14, feature="DISTANCE_TO_EDGE", seed=10), 0.025, 0.0)
    crack = h.math("MULTIPLY", crack_line, h.smooth(h.noise(4, seed=11), 0.63, 0.70))
    height = h.math("SUBTRACT", h.math("ADD", h.math("MULTIPLY", grain, 0.5), h.math("MULTIPLY", patch, 0.25)), h.math("MULTIPLY", crack, 0.6))
    img = bake(h, height, "road_worn_height", srgb=False)
    height_to_normal(img, "road_worn_normal", 4.0)


# ---------------------------------------------------------------- pavers: grime in the joints, stains, betel-red splashes
def pavers():
    g = G("pavers")
    src = g.image(os.path.join(ROAD_SRC, "PavingStones081_1K_Color.png"))
    luminance = g.node("ShaderNodeRGBToBW")
    g.link(src, luminance.inputs[0])
    joints = g.smooth(luminance.outputs[0], 0.32, 0.18)                    # dark joints in the source
    grime = g.math("MULTIPLY", joints, g.smooth(g.noise(6, seed=14), 0.3, 0.6))
    col = g.mix(g.math("MULTIPLY", grime, 0.7), src, (0.035, 0.028, 0.018))
    stains = g.smooth(g.noise(5, detail=5, seed=15), 0.6, 0.75)
    col = g.mix(g.math("MULTIPLY", stains, 0.45), col, (0.05, 0.042, 0.032))
    betel = g.math("MULTIPLY", g.smooth(g.noise(28, detail=3, seed=16), 0.74, 0.8), 0.7)
    col = g.mix(betel, col, (0.17, 0.012, 0.008))
    col = g.mix(0.5, col, (0.85, 0.78, 0.65), blend="MULTIPLY")             # warm, dusty
    bake(g, col, "pavers_worn_albedo")

    h = G("pavers_h")
    src = h.image(os.path.join(ROAD_SRC, "PavingStones081_1K_Color.png"))
    luminance = h.node("ShaderNodeRGBToBW")
    h.link(src, luminance.inputs[0])
    height = h.math("ADD", h.smooth(luminance.outputs[0], 0.18, 0.4), h.math("MULTIPLY", h.noise(80, detail=3, seed=17), 0.25))
    img = bake(h, height, "pavers_worn_height", srgb=False)
    height_to_normal(img, "pavers_worn_normal", 5.0)


# ---------------------------------------------------------------- plaster: weathered paint for walls (white base, tinted in Unity)
def plaster():
    g = G("plaster")
    mottling = g.ramp(g.noise(6, detail=7, rough=0.6, seed=18), [(0.3, (0.62, 0.60, 0.55)), (0.6, (0.86, 0.84, 0.80)), (0.85, (1.0, 1.0, 0.97))])
    # Rain streaks: stretched noise (high frequency across, low down the wall).
    streak = g.smooth(g.noise(40, detail=2, seed=19), 0.62, 0.75)
    fade = g.smooth(g.v, 0.2, 1.0)
    col = g.mix(g.math("MULTIPLY", g.math("MULTIPLY", streak, fade), 0.4), mottling, (0.17, 0.16, 0.14))
    # Damp patches near the bottom.
    damp = g.math("MULTIPLY", g.smooth(g.v, 0.25, 0.0), g.smooth(g.noise(5, seed=20), 0.4, 0.6))
    col = g.mix(g.math("MULTIPLY", damp, 0.5), col, (0.14, 0.13, 0.10))
    bake(g, col, "plaster_albedo")
    h = G("plaster_h")
    height = h.noise(150, detail=4, rough=0.7, seed=21)
    img = bake(h, height, "plaster_height", srgb=False)
    height_to_normal(img, "plaster_normal", 3.0)


for step in (ground, road, pavers, plaster):
    step()
# Height maps were only needed to make the normals.
for name in ("ground_dry_height", "road_worn_height", "pavers_worn_height", "plaster_height"):
    path = os.path.join(OUT, name + ".png")
    if os.path.exists(path):
        os.remove(path)
print("done", OUT)
