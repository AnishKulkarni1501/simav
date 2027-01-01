"""Model Indian street props for Test Town in Blender and export them as GLB.

    "C:/Program Files/Blender Foundation/Blender 5.0/blender.exe" --background --factory-startup \
        --python tools/blender/town_models.py

Writes Assets/Models/blender/<name>.glb plus TestTownPreviews/blender_<name>.png renders:
  shop_row_a, shop_row_b  two-storey row of three shops: shutters, signboards, tin awning,
                          balcony, window grills, AC units, roof tank and rebar
  vendor_cart             fruit push-cart (thela) with spoked wheels and an umbrella
  tea_stall               chai stall: painted kiosk, tin roof, stove, kettle, bench
  bus_shelter             steel bus stop with roof, back panel, advert and bench
Conventions: metres, ground at z = 0, front facing -Y (glTF +Z, Unity +Z with glTFast).
Each model is joined into one mesh with a few materials so it costs few draw calls.
"""
import math
import os
import random

import bpy

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "Assets", "Models", "blender")
PREVIEW = os.path.join(ROOT, "TestTownPreviews")
TEX = os.path.join(ROOT, "Assets", "Textures", "TestTown")
os.makedirs(OUT, exist_ok=True)
os.makedirs(PREVIEW, exist_ok=True)


def srgb(c):
    """sRGB 0-255 tuple -> linear float tuple for Blender colours."""
    def f(v):
        v /= 255.0
        return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4
    return tuple(f(v) for v in c)


MATS = {}


def mat(name, rgb, rough=0.8, metal=0.0, texture=None, emit=0.0):
    if name in MATS:
        return MATS[name]
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    bsdf = m.node_tree.nodes["Principled BSDF"]
    bsdf.inputs["Base Color"].default_value = (*srgb(rgb), 1)
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Metallic"].default_value = metal
    if texture:
        tex = m.node_tree.nodes.new("ShaderNodeTexImage")
        tex.image = bpy.data.images.load(os.path.join(TEX, texture), check_existing=True)
        mul = m.node_tree.nodes.new("ShaderNodeMix")
        mul.data_type, mul.blend_type = "RGBA", "MULTIPLY"
        mul.inputs[0].default_value = 1.0
        mul.inputs[6].default_value = (*srgb(rgb), 1)
        m.node_tree.links.new(tex.outputs["Color"], mul.inputs[7])
        m.node_tree.links.new(mul.outputs[2], bsdf.inputs["Base Color"])
    if emit:
        bsdf.inputs["Emission Color"].default_value = (*srgb(rgb), 1)
        bsdf.inputs["Emission Strength"].default_value = emit
    MATS[name] = m
    return m


def reset():
    for ob in list(bpy.data.objects):
        bpy.data.objects.remove(ob, do_unlink=True)
    for block in (bpy.data.meshes, bpy.data.lights, bpy.data.cameras):
        for item in list(block):
            block.remove(item)


def finish(ob, material):
    ob.data.materials.append(material)
    bpy.context.view_layer.objects.active = ob
    ob.select_set(True)
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.cube_project(cube_size=2.0)   # texture scale ~2 m per repeat on walls
    bpy.ops.object.mode_set(mode="OBJECT")
    ob.select_set(False)
    return ob


def box(size, loc, material, rot=(0, 0, 0)):
    bpy.ops.mesh.primitive_cube_add(size=1, location=loc, rotation=rot)
    ob = bpy.context.active_object
    ob.scale = size
    return finish(ob, material)


def cyl(r, h, loc, material, verts=16, rot=(0, 0, 0)):
    bpy.ops.mesh.primitive_cylinder_add(radius=r, depth=h, vertices=verts, location=loc, rotation=rot)
    return finish(bpy.context.active_object, material)


def cone(r1, r2, h, loc, material, verts=16):
    bpy.ops.mesh.primitive_cone_add(radius1=r1, radius2=r2, depth=h, vertices=verts, location=loc)
    return finish(bpy.context.active_object, material)


def sphere(r, loc, material):
    bpy.ops.mesh.primitive_uv_sphere_add(radius=r, segments=10, ring_count=6, location=loc)
    return finish(bpy.context.active_object, material)


def torus(R, r, loc, material, rot=(0, 0, 0)):
    bpy.ops.mesh.primitive_torus_add(major_radius=R, minor_radius=r, major_segments=20, minor_segments=6, location=loc, rotation=rot)
    return finish(bpy.context.active_object, material)


def export(name):
    obs = [o for o in bpy.data.objects if o.type == "MESH"]
    for o in obs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = obs[0]
    bpy.ops.object.join()
    joined = bpy.context.active_object
    joined.name = name
    bpy.ops.object.shade_flat()
    bpy.ops.export_scene.gltf(filepath=os.path.join(OUT, name + ".glb"), export_format="GLB", use_selection=True,
                              export_apply=True, export_yup=True)
    dims = joined.dimensions
    print(f"exported {name}: {dims.x:.2f} x {dims.y:.2f} x {dims.z:.2f} m, {len(joined.data.polygons)} faces, "
          f"{len(joined.data.materials)} materials")
    preview(name, joined)


def preview(name, ob):
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x, scene.render.resolution_y = 800, 600
    scene.world = scene.world or bpy.data.worlds.new("w")
    scene.world.use_nodes = True
    scene.world.node_tree.nodes["Background"].inputs[0].default_value = (0.55, 0.65, 0.8, 1)
    scene.world.node_tree.nodes["Background"].inputs[1].default_value = 0.8
    bpy.ops.mesh.primitive_plane_add(size=60, location=(0, 0, 0))
    ground = bpy.context.active_object
    ground.data.materials.append(mat("ground_preview", (120, 110, 80)))
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
    sun.data.energy = 4
    sun.rotation_euler = (math.radians(50), 0, math.radians(30))
    scene.collection.objects.link(sun)
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
    scene.collection.objects.link(cam)
    scene.camera = cam
    size = max(ob.dimensions)
    centre = ob.location.copy()
    centre.z = ob.dimensions.z * 0.45
    cam.location = (centre.x + size * 0.9, centre.y - size * 1.5, ob.dimensions.z * 0.6 + size * 0.35)
    direction = centre - cam.location
    cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    scene.render.filepath = os.path.join(PREVIEW, f"blender_{name}.png")
    bpy.ops.render.render(write_still=True)
    bpy.data.objects.remove(ground, do_unlink=True)


# ================================================================ shop row
def shop_row(name, seed, wall_rgb, upper_rgb, awning_rgb):
    reset()
    rnd = random.Random(seed)
    W, D = 12.0, 8.0
    front = -D / 2
    plaster = mat(f"{name}_wall", wall_rgb, texture="plaster_albedo.png")
    upper = mat(f"{name}_upper", upper_rgb, texture="plaster_albedo.png")
    dark = mat("shop_interior", (28, 24, 22), rough=0.95)
    shutter = mat("shutter_metal", (138, 146, 150), rough=0.45, metal=0.6)
    shutter_blue = mat("shutter_blue", (62, 96, 132), rough=0.5, metal=0.4)
    trim = mat("trim_concrete", (150, 145, 138))
    glass = mat("window_glass", (40, 55, 65), rough=0.1, metal=0.3)
    frame = mat("window_frame", (225, 220, 205), rough=0.6)
    grill = mat("grill_iron", (35, 35, 38), rough=0.5, metal=0.7)
    tin = mat(f"{name}_awning", awning_rgb, rough=0.55, metal=0.5)
    rust = mat("rebar_rust", (115, 60, 35), rough=0.9, metal=0.3)
    tank = mat("tank_black", (22, 22, 24), rough=0.6)
    ac = mat("ac_unit", (215, 215, 210), rough=0.5)
    signs = [mat(f"sign_{i}", c, rough=0.4) for i, c in enumerate([(200, 35, 35), (240, 190, 30), (30, 90, 170), (40, 140, 70), (230, 110, 20)])]
    letters = mat("sign_letters", (250, 248, 240), rough=0.4)
    goods = [mat(f"goods_{i}", c) for i, c in enumerate([(220, 60, 40), (240, 200, 60), (60, 150, 80), (230, 230, 225), (90, 60, 160)])]

    # Ground floor shell and first floor (slightly set back above the balcony).
    box((W, D, 3.6), (0, 0, 1.8), plaster)
    box((W, D - 0.4, 3.2), (0, 0.2, 5.25), upper)
    box((W + 0.1, D + 0.1, 0.18), (0, 0, 3.65), trim)                    # floor band
    # Three shop bays.
    bays = [-4.0, 0.0, 4.0]
    closed = rnd.randrange(3)
    for i, x in enumerate(bays):
        box((3.3, 0.06, 2.8), (x, front - 0.02, 1.45), dark)               # opening
        if i == closed:
            for k in range(14):                                            # fully closed ribbed shutter
                box((3.25, 0.05, 0.17), (x, front - 0.07, 0.16 + k * 0.195), shutter_blue if k % 2 else shutter)
        else:
            for k in range(4):                                             # rolled-up shutter at the top
                box((3.25, 0.06, 0.12), (x, front - 0.08, 2.45 + k * 0.1), shutter)
            box((2.9, 0.6, 0.9), (x, front - 0.35, 0.45), trim)            # counter
            for g in range(6):                                             # goods on the counter
                box((0.32, 0.3, rnd.uniform(0.2, 0.45)), (x - 1.1 + g * 0.44, front - 0.35, 1.0 + 0.1), goods[rnd.randrange(len(goods))])
            for g in range(3):                                             # sacks / crates on the floor outside
                box((0.5, 0.45, 0.4), (x - 1.0 + g * 0.8 + rnd.uniform(-0.1, 0.1), front - 0.9, 0.2), goods[rnd.randrange(len(goods))])
        sign = signs[rnd.randrange(len(signs))]
        box((3.5, 0.1, 0.65), (x, front - 0.12, 3.1), sign)                # signboard
        for k in range(rnd.randint(3, 5)):                                 # "lettering"
            box((rnd.uniform(0.25, 0.45), 0.02, 0.32), (x - 1.2 + k * 0.6, front - 0.18, 3.1), letters)
        box((0.25, 0.25, 3.6), (x + 2.0, front + 0.05, 1.8), trim) if i < 2 else None   # piers between bays
    # Tin awning over the shop fronts on two brackets per bay.
    box((W + 0.4, 1.5, 0.04), (0, front - 0.72, 2.72), tin, rot=(math.radians(-14), 0, 0))
    for x in (-5.8, -2.0, 2.0, 5.8):
        box((0.05, 1.4, 0.05), (x, front - 0.7, 2.62), grill, rot=(math.radians(-14), 0, 0))
    # Balcony with railing.
    box((W, 1.1, 0.16), (0, front - 0.35, 3.7), trim)
    box((W, 0.05, 0.06), (0, front - 0.88, 4.75), grill)
    for k in range(25):
        box((0.04, 0.04, 1.0), (-W / 2 + 0.1 + k * (W - 0.2) / 24, front - 0.88, 4.25), grill)
    # First-floor windows with frames and grills, AC units beside some.
    for x in (-4.5, -1.5, 1.5, 4.5):
        box((1.5, 0.08, 1.4), (x, front + 0.15, 5.3), frame)
        box((1.3, 0.1, 1.2), (x, front + 0.13, 5.3), glass)
        for k in range(5):
            box((0.03, 0.03, 1.2), (x - 0.5 + k * 0.25, front + 0.08, 5.3), grill)
        box((1.6, 0.35, 0.08), (x, front, 6.1), trim)                     # chajja (sunshade)
        if rnd.random() < 0.5:
            box((0.8, 0.3, 0.5), (x + 1.05, front + 0.03, 4.6), ac)
    # Roof: parapet, water tank, rebar left for the next floor.
    top = 6.85
    for (sx, sy, px, py) in ((W, 0.2, 0, -D / 2 + 0.3), (W, 0.2, 0, D / 2 - 0.1), (0.2, D - 0.4, -W / 2 + 0.1, 0.2), (0.2, D - 0.4, W / 2 - 0.1, 0.2)):
        box((sx, sy, 0.8), (px, py, top + 0.4), upper)
    cyl(0.6, 1.2, (rnd.uniform(-3, 3), 2.0, top + 0.6), tank, verts=20)
    cyl(0.62, 0.08, (0, 0, -10), tank)                                     # placeholder removed below
    bpy.data.objects.remove(bpy.context.active_object, do_unlink=True)
    for (cx, cy) in ((-W / 2 + 0.3, -D / 2 + 0.5), (W / 2 - 0.3, -D / 2 + 0.5), (-W / 2 + 0.3, D / 2 - 0.3), (W / 2 - 0.3, D / 2 - 0.3)):
        for k in range(4):
            cyl(0.02, 1.3, (cx + (k % 2) * 0.15, cy + (k // 2) * 0.15, top + 0.65), rust, verts=6)
    export(name)


# ================================================================ vendor cart
def vendor_cart():
    reset()
    wood = mat("cart_wood", (125, 80, 45), rough=0.85)
    wood_dark = mat("cart_wood_dark", (85, 55, 32), rough=0.9)
    iron = mat("cart_iron", (40, 40, 42), rough=0.5, metal=0.7)
    tyre = mat("tyre_rubber", (25, 25, 25), rough=0.9)
    fruit = [mat("fruit_orange", (235, 130, 25), rough=0.5), mat("fruit_green", (110, 170, 50), rough=0.5),
             mat("fruit_red", (190, 30, 35), rough=0.45), mat("fruit_yellow", (240, 210, 60), rough=0.5)]
    umbrella = [mat("umbrella_red", (200, 40, 40), rough=0.7), mat("umbrella_yellow", (240, 190, 40), rough=0.7)]
    rnd = random.Random(7)
    box((1.9, 1.0, 0.07), (0, 0, 0.88), wood)                              # platform
    for y in (-0.5, 0.5):
        box((1.9, 0.05, 0.14), (0, y, 0.98), wood_dark)                    # side rails
    for x in (-0.95, 0.95):
        box((0.05, 1.0, 0.14), (x, 0, 0.98), wood_dark)
    for x in (1.1, 1.6):                                                    # handles
        pass
    for y in (-0.42, 0.42):
        box((0.9, 0.05, 0.05), (1.35, y, 0.9), wood_dark)
    for y in (-0.6, 0.6):                                                   # spoked wheels
        torus(0.42, 0.04, (0, y, 0.44), tyre, rot=(math.radians(90), 0, 0))
        cyl(0.06, 0.08, (0, y, 0.44), iron, rot=(math.radians(90), 0, 0))
        for k in range(8):
            a = k * math.pi / 8
            box((0.015, 0.015, 0.8), (0, y, 0.44), iron, rot=(0, a, 0))
    cyl(0.025, 1.3, (0, 0, 0.44), iron, rot=(math.radians(90), 0, 0))      # axle
    box((0.05, 0.05, 0.86), (-0.85, 0, 0.43), wood_dark)                   # front stand
    # Fruit piled in four bays.
    for b in range(4):
        m = fruit[b]
        cx = -0.7 + b * 0.47
        for layer in range(3):
            for i in range(4 - layer):
                for j in range(3 - layer):
                    sphere(0.07, (cx - 0.12 + i * 0.09 + layer * 0.04 + rnd.uniform(-0.01, 0.01),
                                  -0.25 + j * 0.2 + layer * 0.1, 1.0 + layer * 0.11), m)
    # Umbrella.
    cyl(0.02, 1.4, (0.6, 0.3, 1.6), iron, verts=8)
    cone(1.1, 0.05, 0.38, (0.6, 0.3, 2.35), umbrella[0], verts=12)
    cone(0.55, 0.05, 0.2, (0.6, 0.3, 2.47), umbrella[1], verts=12)
    export("vendor_cart")


# ================================================================ tea stall
def tea_stall():
    reset()
    paint = mat("stall_paint", (40, 120, 140), rough=0.7, texture="plaster_albedo.png")
    wood = mat("stall_wood", (110, 72, 40), rough=0.85)
    tin = mat("stall_tin", (150, 155, 150), rough=0.5, metal=0.6)
    steel = mat("steel", (190, 190, 195), rough=0.25, metal=0.9)
    flame = mat("stove_flame", (255, 120, 20), rough=0.5, emit=3.0)
    sign = mat("stall_sign", (230, 60, 30), rough=0.4)
    letters = mat("sign_letters", (250, 248, 240), rough=0.4)
    glass_cup = mat("cup_glass", (210, 170, 110), rough=0.2)
    W, D, H = 2.2, 1.5, 2.2
    box((W, 0.08, H), (0, D / 2, H / 2), paint)                            # back wall
    for x in (-W / 2, W / 2):
        box((0.08, D, H), (x, 0, H / 2), paint)                            # side walls
    box((W, D, 0.08), (0, 0, 0.35), wood)                                  # floor
    box((W, 0.5, 0.95), (0, -D / 2 + 0.25, 0.48), wood)                    # front counter
    box((W + 0.6, D + 1.0, 0.04), (0, -0.3, H + 0.12), tin, rot=(math.radians(8), 0, 0))   # tin roof overhang
    for x in (-W / 2 - 0.25, W / 2 + 0.25):
        cyl(0.03, H + 0.1, (x, -D / 2 - 0.75, (H + 0.1) / 2), wood, verts=8)   # roof posts
    box((W, 0.08, 0.45), (0, -D / 2 - 0.05, H + 0.45), sign)              # signboard
    for k in range(4):
        box((0.3, 0.02, 0.25), (-0.6 + k * 0.4, -D / 2 - 0.1, H + 0.45), letters)
    box((0.45, 0.35, 0.18), (-0.55, -D / 2 + 0.25, 1.04), steel)          # stove
    cone(0.12, 0.02, 0.1, (-0.55, -D / 2 + 0.25, 1.17), flame, verts=8)
    cyl(0.14, 0.24, (-0.55, -D / 2 + 0.25, 1.32), steel)                   # kettle
    cyl(0.02, 0.18, (-0.38, -D / 2 + 0.25, 1.36), steel, rot=(0, math.radians(50), 0))
    for k in range(6):
        cyl(0.03, 0.08, (0.1 + k * 0.1, -D / 2 + 0.2, 1.0), glass_cup, verts=8)
    for k in range(3):                                                     # jars of biscuits
        cyl(0.1, 0.25, (0.35 + k * 0.25, -D / 2 + 0.4, 1.08), glass_cup, verts=12)
    # Bench in front.
    box((1.6, 0.35, 0.05), (0, -D / 2 - 1.4, 0.45), wood)
    for x in (-0.7, 0.7):
        for y in (-0.12, 0.12):
            box((0.05, 0.05, 0.45), (x, -D / 2 - 1.4 + y, 0.22), wood)
    export("tea_stall")


# ================================================================ bus shelter
def bus_shelter():
    reset()
    steel = mat("shelter_steel", (120, 130, 135), rough=0.4, metal=0.8)
    roof = mat("shelter_roof", (60, 120, 80), rough=0.5, metal=0.4)
    panel = mat("shelter_panel", (90, 110, 125), rough=0.15, metal=0.2)
    ad = mat("shelter_ad", (240, 170, 30), rough=0.4)
    ad2 = mat("shelter_ad2", (200, 40, 70), rough=0.4)
    bench = mat("shelter_bench", (160, 160, 165), rough=0.35, metal=0.7)
    sign = mat("bus_sign", (20, 80, 160), rough=0.4)
    letters = mat("sign_letters", (250, 248, 240), rough=0.4)
    W, D, H = 4.2, 1.8, 2.6
    for x in (-W / 2 + 0.1, W / 2 - 0.1):
        for y in (-D / 2 + 0.15, D / 2 - 0.1):
            box((0.08, 0.08, H), (x, y, H / 2), steel)
    box((W + 0.4, D + 0.5, 0.06), (0, -0.15, H + 0.08), roof, rot=(math.radians(-5), 0, 0))
    box((W - 0.2, 0.03, 1.7), (0, D / 2 - 0.1, 1.25), panel)              # back panel
    box((1.2, 0.05, 1.5), (W / 2 - 0.8, D / 2 - 0.13, 1.25), ad)          # advert
    box((1.0, 0.06, 0.5), (W / 2 - 0.8, D / 2 - 0.14, 1.45), ad2)
    box((W - 0.6, 0.4, 0.05), (-0.2, D / 2 - 0.4, 0.48), bench)           # bench
    for x in (-1.6, 0, 1.2):
        box((0.05, 0.05, 0.46), (x, D / 2 - 0.4, 0.23), steel)
    cyl(0.04, 3.0, (-W / 2 - 0.4, -D / 2, 1.5), steel, verts=8)            # bus stop sign post
    box((0.55, 0.05, 0.4), (-W / 2 - 0.4, -D / 2, 2.8), sign)
    box((0.35, 0.02, 0.12), (-W / 2 - 0.4, -D / 2 - 0.03, 2.82), letters)
    export("bus_shelter")


shop_row("shop_row_a", 11, wall_rgb=(225, 205, 160), upper_rgb=(235, 180, 140), awning_rgb=(70, 130, 160))
shop_row("shop_row_b", 23, wall_rgb=(200, 215, 200), upper_rgb=(240, 230, 200), awning_rgb=(160, 70, 50))
vendor_cart()
tea_stall()
bus_shelter()
print("all models done")
