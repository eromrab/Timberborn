using System.Reflection;
using HarmonyLib;
using Timberborn.WaterSystemRendering;
using UnityEngine;

namespace WaterOpacityControl
{
  [HarmonyPatch(typeof(WaterOpacityService), "ToggleOpacity")]
  internal static class WaterOpacityTogglePatch
  {
    private static void Postfix(bool setTransparent)
    {
      if (setTransparent)
      {
        return;
      }
      OpaqueWaterOpacityService.Instance?.ApplyToRenderer();
    }
  }

  // PhysicalWater_Opaque ignores _WaterOpacity. Keep the blended transparent
  // material outside see-through mode so the slider can fade water.
  [HarmonyPatch]
  internal static class WaterMeshMaterialPatch
  {
    private static object _waterMesh;

    private static Material _transparentMaterial;

    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.WaterSystemRendering.WaterMesh:GetWaterMaterial");
    }

    private static void Postfix(object __instance, ref Material __result)
    {
      _waterMesh = __instance;
      Material transparent = TransparentMaterial(__instance);
      if (transparent == null)
      {
        return;
      }
      bool seeThrough = __result == transparent;
      __result = transparent;
      if (!seeThrough)
      {
        OpaqueWaterOpacityService.Instance?.ApplyShader();
      }
    }

    internal static void Refresh()
    {
      if (_waterMesh == null)
      {
        return;
      }
      MethodInfo update = AccessTools.Method(_waterMesh.GetType(), "UpdateMaterialTransparency");
      update.Invoke(_waterMesh, null);
    }

    private static Material TransparentMaterial(object waterMesh)
    {
      if (_transparentMaterial != null)
      {
        return _transparentMaterial;
      }
      object spec = AccessTools.Field(waterMesh.GetType(), "_waterMeshSpec").GetValue(waterMesh);
      if (spec == null)
      {
        return null;
      }
      object assetRef = spec.GetType().GetProperty("TransparentMaterial").GetValue(spec);
      if (assetRef == null)
      {
        return null;
      }
      _transparentMaterial = assetRef.GetType().GetProperty("Asset").GetValue(assetRef) as Material;
      return _transparentMaterial;
    }
  }
}
