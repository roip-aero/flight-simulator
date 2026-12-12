"""Makes /Game/Ig/M_Clouds and /Game/Ig/M_Rain, the materials behind the IG's weather.

Materials are binary assets, so this script is the readable source. Run it once in Unreal (see ig/README.md), and again
after changing it, then commit the two .uasset files in Content/Ig.

M_Clouds is a volumetric cloud: noise, cut off higher or lower by the Coverage parameter. M_Rain is a post-process
material that draws falling streaks over the picture, as strong as the Amount parameter.
"""
import unreal

FOLDER = "/Game/Ig"
CLOUD_HLSL = """
// Fractal noise bunches around 0.5, so the threshold only has to travel the middle of 0..1.
float Threshold = lerp(0.75, 0.25, Coverage);
return saturate((Noise - Threshold) * 8) * 0.05; // extinction per metre
"""
RAIN_HLSL = """
float Streaks = 0;
for (int Layer = 0; Layer < 3; Layer++)
{
    // Slanted cells that move down the screen; a few of them hold a drop.
    float2 P = float2(UV.x * (120 + 60 * Layer) + UV.y * 8, UV.y * (6 + 2 * Layer) - Time * (9 + 3 * Layer));
    float2 Cell = floor(P);
    float2 F = frac(P);
    float Random = frac(sin(dot(Cell, float2(12.9898, 78.233)) + Layer) * 43758.5453);
    if (Random > 0.92) Streaks += smoothstep(0.35, 0.5, F.x) * smoothstep(0.65, 0.5, F.x) * F.y;
}
return lerp(Scene.rgb, float3(0.75, 0.77, 0.8), saturate(Streaks) * 0.5 * Amount);
"""

lib = unreal.MaterialEditingLibrary


def new_material(name):
    path = f"{FOLDER}/{name}"
    if unreal.EditorAssetLibrary.does_asset_exist(path):
        unreal.EditorAssetLibrary.delete_asset(path)
    return unreal.AssetToolsHelpers.get_asset_tools().create_asset(
        name, FOLDER, unreal.Material, unreal.MaterialFactoryNew())


def custom(material, code, output_type, names):
    node = lib.create_material_expression(material, unreal.MaterialExpressionCustom, -300, 0)
    node.set_editor_property("code", code)
    node.set_editor_property("output_type", output_type)
    inputs = []
    for name in names:
        i = unreal.CustomInput()
        i.set_editor_property("input_name", name)
        inputs.append(i)
    node.set_editor_property("inputs", inputs)
    return node


def parameter(material, name, y):
    node = lib.create_material_expression(material, unreal.MaterialExpressionScalarParameter, -700, y)
    node.set_editor_property("parameter_name", name)
    node.set_editor_property("default_value", 0.0)
    return node


def connect(source, output, target, name):
    if not lib.connect_material_expressions(source, output, target, name):
        raise RuntimeError(f"could not connect {name}")


def output(source, prop):
    if not lib.connect_material_property(source, "", prop):
        raise RuntimeError(f"could not connect {prop}")


def save(material, name):
    lib.recompile_material(material)
    unreal.EditorAssetLibrary.save_asset(f"{FOLDER}/{name}")
    unreal.log(f"Made {FOLDER}/{name}")


def make_clouds():
    material = new_material("M_Clouds")
    material.set_editor_property("material_domain", unreal.MaterialDomain.MD_VOLUME)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_ADDITIVE)
    material.set_editor_property("used_with_volumetric_cloud", True)

    noise = lib.create_material_expression(material, unreal.MaterialExpressionNoise, -700, 0)
    noise.set_editor_property("scale", 1 / 200000)  # its position is in cm: puffs about 2 km across
    noise.set_editor_property("levels", 4)
    noise.set_editor_property("output_min", 0.0)
    noise.set_editor_property("output_max", 1.0)
    noise.set_editor_property("turbulence", False)

    density = custom(material, CLOUD_HLSL, unreal.CustomMaterialOutputType.CMOT_FLOAT1, ["Noise", "Coverage"])
    connect(noise, "", density, "Noise")
    connect(parameter(material, "Coverage", 300), "", density, "Coverage")

    albedo = lib.create_material_expression(material, unreal.MaterialExpressionConstant3Vector, -300, 300)
    albedo.set_editor_property("constant", unreal.LinearColor(0.9, 0.9, 0.9, 1))

    output(density, unreal.MaterialProperty.MP_SUBSURFACE_COLOR)  # "Extinction" in the volume domain
    output(albedo, unreal.MaterialProperty.MP_BASE_COLOR)  # "Albedo"
    save(material, "M_Clouds")


def make_rain():
    material = new_material("M_Rain")
    material.set_editor_property("material_domain", unreal.MaterialDomain.MD_POST_PROCESS)
    material.set_editor_property("blendable_location", unreal.BlendableLocation.BL_SCENE_COLOR_AFTER_TONEMAPPING)
    material.set_editor_property("blendable_priority", 1)  # over the IR picture, not under it

    scene = lib.create_material_expression(material, unreal.MaterialExpressionSceneTexture, -700, 0)
    scene.set_editor_property("scene_texture_id", unreal.SceneTextureId.PPI_POST_PROCESS_INPUT0)
    uv = lib.create_material_expression(material, unreal.MaterialExpressionScreenPosition, -700, 200)
    time = lib.create_material_expression(material, unreal.MaterialExpressionTime, -700, 400)

    drops = custom(material, RAIN_HLSL, unreal.CustomMaterialOutputType.CMOT_FLOAT3, ["Scene", "UV", "Time", "Amount"])
    connect(scene, "Color", drops, "Scene")
    connect(uv, "ViewportUV", drops, "UV")
    connect(time, "", drops, "Time")
    connect(parameter(material, "Amount", 600), "", drops, "Amount")

    output(drops, unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    save(material, "M_Rain")


make_clouds()
make_rain()
