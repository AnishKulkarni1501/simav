using UnityEditor;
using UnityEngine;

/// <summary>
/// Textures baked in Blender for Test Town (tools/blender/town_textures.py ->
/// Assets/Textures/TestTown): dry ground, worn road, grimy pavers and weathered plaster, each with
/// an albedo and a normal map. Applies them to the builder's materials; when a texture is
/// missing the material is left as it was, so the town still builds without the Blender step.
/// Road and sidewalk variants keep "road" / "concrete" in their names, which RoadNetwork.Classify
/// uses to tell road from footpath.
/// </summary>
public static class TestTownTextures
{
    private const string Dir = "Assets/Textures/TestTown/";
    private const string MaterialDir = "Assets/TestTown/";

    private static Texture2D Load(string name, bool normal)
    {
        string path = Dir + name + ".png";
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null)
            return null;
        bool changed = false;
        TextureImporterType type = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
        if (importer.textureType != type) { importer.textureType = type; changed = true; }
        if (importer.wrapMode != TextureWrapMode.Repeat) { importer.wrapMode = TextureWrapMode.Repeat; changed = true; }
        if (importer.anisoLevel != 8) { importer.anisoLevel = 8; changed = true; }
        if (!importer.mipmapEnabled) { importer.mipmapEnabled = true; changed = true; }
        if (changed)
            importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    /// <summary>Put `baseName`_albedo / _normal on a URP Lit material with the given tiling and tint.</summary>
    public static bool Apply(Material material, string baseName, Vector2 tiling, Color tint, float normalStrength = 1f, float smoothness = 0.12f)
    {
        Texture2D albedo = Load(baseName + "_albedo", false);
        if (material == null || albedo == null)
            return false;
        Texture2D normal = Load(baseName + "_normal", true);
        foreach (string slot in new[] { "_BaseMap", "_MainTex" })
        {
            if (!material.HasProperty(slot))
                continue;
            material.SetTexture(slot, albedo);
            material.SetTextureScale(slot, tiling);
            material.SetTextureOffset(slot, Vector2.zero);
        }
        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", tint);
        material.color = tint;
        if (normal != null && material.HasProperty("_BumpMap"))
        {
            material.SetTexture("_BumpMap", normal);
            material.SetFloat("_BumpScale", normalStrength);
            material.EnableKeyword("_NORMALMAP");
        }
        if (material.HasProperty("_Smoothness"))
            material.SetFloat("_Smoothness", smoothness);
        EditorUtility.SetDirty(material);
        return true;
    }

    /// <summary>
    /// A copy of `source` saved as `name` with the Blender textures on it (keeps the source's UV
    /// tiling). Returns `source` itself when the textures are missing.
    /// </summary>
    public static Material Variant(Material source, string name, string baseName, float normalStrength, float smoothness)
    {
        if (source == null || AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + baseName + "_albedo.png") == null)
            return source;
        string path = MaterialDir + name + ".mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(source);
            AssetDatabase.CreateAsset(material, path);
        }
        else
        {
            material.CopyPropertiesFromMaterial(source);
        }
        Vector2 tiling = source.HasProperty("_BaseMap") ? source.GetTextureScale("_BaseMap") : Vector2.one;
        Apply(material, baseName, tiling, Color.white, normalStrength, smoothness);
        return material;
    }

    /// <summary>Worn asphalt (same lane markings as the sample road texture).</summary>
    public static Material Road(Material source) => Variant(source, "Road_Worn", "road_worn", 0.8f, 0.18f);

    /// <summary>Grimy paving stones for footpaths and kerbs.</summary>
    public static Material Sidewalk(Material source) => Variant(source, "Concrete_Worn", "pavers_worn", 1.0f, 0.08f);

    /// <summary>The big ground plane (700 m): dry grass and dirt, one repeat every ~16 m.</summary>
    public static void Ground(Material material, float groundSize)
    {
        float repeats = groundSize / 16f;
        Apply(material, "ground_dry", new Vector2(repeats, repeats), Color.white, 1.2f, 0.05f);
    }

    /// <summary>Weathered plaster for the plain block buildings (tinted by their palette colour).</summary>
    public static void Plaster(Material material, Color tint) => Apply(material, "plaster", new Vector2(2f, 3f), tint, 0.6f, 0.08f);
}
