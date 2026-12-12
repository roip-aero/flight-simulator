"""Makes /Game/Ig/M_Infrared, the post-process material behind the payload's IR mode.

Materials are binary assets, so this script is the readable source. Run it once in Unreal (see ig/README.md), and again
after changing it, then commit Content/Ig/M_Infrared.uasset.

It turns the picture grey, makes everything marked in custom stencil (UAVs, vehicles, people) hot, and inverts the
result when the BlackHot parameter is 1.
"""
import unreal

FOLDER, NAME = "/Game/Ig", "M_Infrared"
HLSL = """
float Ground = dot(Scene.rgb, float3(0.3, 0.59, 0.11)) * 0.6;
// Custom depth ignores what is in front, so compare it with the scene or trucks would glow through hills.
bool Visible = HotDepth.r <= SceneDepth.r * 1.001 + 5;
float Heat = (Stencil.r > 0 && Visible) ? 0.75 + 0.25 * Ground : Ground;
return lerp(Heat, 1 - Heat, BlackHot).xxx;
"""

lib = unreal.MaterialEditingLibrary
path = f"{FOLDER}/{NAME}"
if unreal.EditorAssetLibrary.does_asset_exist(path):
    unreal.EditorAssetLibrary.delete_asset(path)
material = unreal.AssetToolsHelpers.get_asset_tools().create_asset(
    NAME, FOLDER, unreal.Material, unreal.MaterialFactoryNew())
material.set_editor_property("material_domain", unreal.MaterialDomain.MD_POST_PROCESS)
# After tone mapping, so that auto exposure cannot change how hot something looks.
material.set_editor_property("blendable_location", unreal.BlendableLocation.BL_SCENE_COLOR_AFTER_TONEMAPPING)

textures = {
    "Scene": unreal.SceneTextureId.PPI_POST_PROCESS_INPUT0,
    "Stencil": unreal.SceneTextureId.PPI_CUSTOM_STENCIL,
    "HotDepth": unreal.SceneTextureId.PPI_CUSTOM_DEPTH,
    "SceneDepth": unreal.SceneTextureId.PPI_SCENE_DEPTH,
}


def custom_input(name):
    i = unreal.CustomInput()
    i.set_editor_property("input_name", name)
    return i


custom = lib.create_material_expression(material, unreal.MaterialExpressionCustom, -300, 0)
custom.set_editor_property("code", HLSL)
custom.set_editor_property("output_type", unreal.CustomMaterialOutputType.CMOT_FLOAT3)
custom.set_editor_property("inputs", [custom_input(n) for n in [*textures, "BlackHot"]])

for row, (name, texture) in enumerate(textures.items()):
    node = lib.create_material_expression(material, unreal.MaterialExpressionSceneTexture, -700, row * 200)
    node.set_editor_property("scene_texture_id", texture)
    if not lib.connect_material_expressions(node, "Color", custom, name):
        raise RuntimeError(f"could not connect {name}")

black_hot = lib.create_material_expression(material, unreal.MaterialExpressionScalarParameter, -700, 800)
black_hot.set_editor_property("parameter_name", "BlackHot")
black_hot.set_editor_property("default_value", 0.0)
if not lib.connect_material_expressions(black_hot, "", custom, "BlackHot"):
    raise RuntimeError("could not connect BlackHot")
if not lib.connect_material_property(custom, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR):
    raise RuntimeError("could not connect the output")

lib.recompile_material(material)
unreal.EditorAssetLibrary.save_asset(path)
unreal.log(f"Made {path}")
