using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Tidetails
{
  internal static class TidetailsMaterials
  {
    private static readonly string[] ColorProperties = { "_BaseColor", "_Color" };

    private static readonly (string[] Sources, string Name, Color Color)[] Materials =
    {
      (new[] { "Blockage" }, "Tidetails.MudBlock", new Color(0.55f, 0.38f, 0.24f, 1f)),
      (new[] { "Oak" }, "Tidetails.LiveOak", new Color(0.42f, 0.55f, 0.28f, 1f)),
      (new[] { "Moss.Folktails" }, "Tidetails.SpanishMoss", new Color(0.78f, 0.80f, 0.62f, 1f)),
      (new[] { "Mangrove" }, "Tidetails.BaldCypress", new Color(0.35f, 0.48f, 0.32f, 1f)),
      (new[] { "Maple" }, "Tidetails.WaterTupelo", new Color(0.48f, 0.40f, 0.22f, 1f)),
      (new[] { "Sprites/Default" },
        "Tidetails.Glass", new Color(0.55f, 0.90f, 0.95f, 0.32f)),
      (new[] { "Sprites/Default" },
        "Tidetails.WindowGlass", new Color(0.07f, 0.07f, 0.08f, 0.62f)),
      (new[] { "BaseWood_Brown.Folktails", "BaseWood_DarkBrown.IronTeeth", "BaseWood_DarkBrown", "Blockage" },
        "Tidetails.WindowFrame", Color.white),
    };

    public static void Add(Dictionary<string, Material> materials, Material fallback = null)
    {
      if (materials == null)
      {
        return;
      }
      foreach ((string[] sources, string name, Color color) in Materials)
      {
        if (materials.ContainsKey(name))
        {
          continue;
        }
        if (name == "Tidetails.Glass" || name == "Tidetails.WindowGlass")
        {
          Material glass = CreateGlass(name, color);
          if (glass != null)
          {
            materials.Add(name, glass);
            continue;
          }
        }
        Material source = fallback;
        for (int i = 0; i < sources.Length; i++)
        {
          if (materials.TryGetValue(sources[i], out Material candidate))
          {
            source = candidate;
            break;
          }
        }
        if (source == null)
        {
          continue;
        }
        Material material = new Material(source) { name = name };
        if (color != Color.white)
        {
          foreach (string property in ColorProperties)
          {
            if (material.HasProperty(property))
            {
              material.SetColor(property, color);
            }
          }
        }
        materials.Add(name, material);
      }
    }

    private static Material CreateGlass(string name, Color color)
    {
      string[] shaderNames = { "Sprites/Default", "UI/Default", "Unlit/Transparent", "Unlit/Color" };
      for (int i = 0; i < shaderNames.Length; i++)
      {
        Shader shader = Shader.Find(shaderNames[i]);
        if (shader == null)
        {
          continue;
        }
        Material material = new Material(shader)
        {
          name = name,
          color = color,
          renderQueue = 3100
        };
        if (material.HasProperty("_Mode"))
        {
          material.SetFloat("_Mode", 3f);
        }
        return material;
      }
      return null;
    }
  }

  [HarmonyPatch]
  internal static class MaterialRepositoryLoadPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.TimbermeshMaterials.MaterialRepository:Load");
    }

    private static void Postfix(Dictionary<string, Material> ____materials)
    {
      TidetailsMaterials.Add(____materials);
    }
  }

  [HarmonyPatch]
  internal static class MaterialRepositoryGetMaterialPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.TimbermeshMaterials.MaterialRepository:GetMaterial");
    }

    private static void Prefix(string materialName, Dictionary<string, Material> ____materials, Material ____defaultMaterial)
    {
      TidetailsMaterials.Add(____materials, ____defaultMaterial);
      if (____materials != null
          && materialName != null
          && materialName.StartsWith("Tidetails.")
          && !____materials.ContainsKey(materialName)
          && ____defaultMaterial != null)
      {
        ____materials.Add(materialName, new Material(____defaultMaterial) { name = materialName });
      }
    }
  }
}
