using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Wetlands
{
  // The construction mesh is the levee stage shape. Its wood material is created
  // here from shared wood so it exists for every faction.
  [HarmonyPatch]
  internal static class WetlandConstructionMaterialPatch
  {
    internal const string MaterialName = "Wetlands.ConstructionWood";

    private static readonly Color DarkWood = new Color(0.311f, 0.267f, 0.207f, 1f);

    private static readonly string[] Sources = { "BaseWoodCommon", "DirtCommon", "Blockage" };

    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.TimbermeshMaterials.MaterialRepository:Load");
    }

    private static void Postfix(Dictionary<string, Material> ____materials)
    {
      Ensure(____materials, null);
    }

    internal static void Ensure(Dictionary<string, Material> materials, Material fallback)
    {
      if (materials == null || materials.ContainsKey(MaterialName))
      {
        return;
      }
      Material source = fallback;
      for (int i = 0; i < Sources.Length; i++)
      {
        if (materials.TryGetValue(Sources[i], out Material candidate))
        {
          source = candidate;
          break;
        }
      }
      if (source == null)
      {
        return;
      }
      Material material = new Material(source) { name = MaterialName };
      if (material.HasProperty("_Color"))
      {
        material.SetColor("_Color", DarkWood);
      }
      if (material.HasProperty("_BaseColor"))
      {
        material.SetColor("_BaseColor", DarkWood);
      }
      materials.Add(MaterialName, material);
    }
  }

  [HarmonyPatch]
  internal static class WetlandConstructionMaterialGetPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.TimbermeshMaterials.MaterialRepository:GetMaterial");
    }

    private static void Prefix(string materialName, Dictionary<string, Material> ____materials, Material ____defaultMaterial)
    {
      if (materialName == WetlandConstructionMaterialPatch.MaterialName)
      {
        WetlandConstructionMaterialPatch.Ensure(____materials, ____defaultMaterial);
      }
    }
  }
}
