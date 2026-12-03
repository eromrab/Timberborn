using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Timberborn.BlockSystem;
using Timberborn.NaturalResourcesMoisture;
using Timberborn.PrefabOptimization;
using Timberborn.WaterObjects;
using UnityEngine;
using UnityEngine.Rendering;

namespace Wetlands
{
  [HarmonyPatch]
  internal static class MoistureCalculationTaskGetInitialMoisturizerRangePatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.SoilMoistureSystem.MoistureCalculationTask:GetInitialMoisturizerRange");
    }

    private static void Postfix(int index3D, ref float __result)
    {
      if (WetlandService.IsMoisturizingIndex3D(index3D))
      {
        __result = Math.Max(__result, 5f);
      }
    }
  }

  [HarmonyPatch]
  internal static class MoistureCalculationTaskGetMoisturePatch
  {
    private static MethodBase TargetMethod()
    {
      Type type = AccessTools.TypeByName("Timberborn.SoilMoistureSystem.MoistureCalculationTask");
      return AccessTools.Method(type, "GetMoisture", new[] { typeof(int) });
    }

    private static void Postfix(int index3D, ref int __result)
    {
      if (WetlandService.IsMoisturizingIndex3D(index3D))
      {
        __result = Math.Max(__result, 1);
      }
    }
  }

  [HarmonyPatch]
  internal static class MoistureCalculationTaskGetMoistureFromWaterPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.SoilMoistureSystem.MoistureCalculationTask:GetMoistureFromWater");
    }

    private static void Postfix(int neighborIndex, ref int __result)
    {
      if (__result > 0)
      {
        return;
      }
      if (WetlandService.IsMoisturizingIndex3D(neighborIndex)
          || WetlandService.IsMoisturizingIndex2D(neighborIndex))
      {
        __result = 1;
      }
    }
  }

  [HarmonyPatch]
  internal static class MoistureCalculationTaskCalculateMoistureForCellPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.SoilMoistureSystem.MoistureCalculationTask:CalculateMoistureForCell");
    }

    private static void Postfix(int index2D, int index3D, ref float __result)
    {
      if (WetlandService.IsMoisturizingIndex3D(index3D)
          || WetlandService.IsMoisturizingIndex2D(index2D))
      {
        __result = Math.Max(__result, 1f);
      }
    }
  }

  [HarmonyPatch]
  internal static class FloodableNaturalResourceServiceWaterDepthPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.NaturalResourcesMoisture.FloodableNaturalResourceService:WaterDepth");
    }

    private static void Postfix(Vector3Int coordinates, ref int __result)
    {
      if (WetlandService.HasTileAtIndex(coordinates))
      {
        __result = Math.Max(__result, 1);
      }
    }
  }

  [HarmonyPatch(typeof(WaterObject), "get_WaterAboveBase")]
  internal static class WaterObjectWaterAboveBasePatch
  {
    private static void Postfix(WaterObject __instance, ref int __result)
    {
      if (__result >= 1 || !__instance.HasComponent<LivingWaterObject>())
      {
        return;
      }
      BlockObject blockObject = __instance.GetComponent<BlockObject>();
      if (blockObject != null && WetlandService.HasTileAtIndex(blockObject.Coordinates))
      {
        __result = 1;
      }
    }
  }

  [HarmonyPatch]
  internal static class MatterBelowValidatorGroundPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method(typeof(MatterBelowValidator), "Validate", new[] { typeof(Block).MakeByRefType(), typeof(bool) });
    }

    private static void Postfix(in Block block, ref bool __result)
    {
      if (__result)
      {
        return;
      }
      if (block.MatterBelow != MatterBelow.Ground && block.MatterBelow != MatterBelow.GroundOrStackable)
      {
        return;
      }
      if (WetlandService.HasTileAtIndex(block.Coordinates))
      {
        __result = true;
      }
    }
  }

  [HarmonyPatch]
  internal static class TerrainMeshManagerGetTerrainBlockPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.TerrainSystemRendering.TerrainMeshManager:GetTerrainBlock");
    }

    private static void Postfix(Vector3Int coordinates, IntermediateMesh __result)
    {
      if (WetlandService.DeferTint || __result == null)
      {
        return;
      }
      if (!WetlandService.CoversWetland(coordinates))
      {
        return;
      }
      WetlandBlockMaterials.ApplyInPlace(__result, coordinates);
    }
  }

  [HarmonyPatch]
  internal static class TerrainMeshManagerCollectMeshesFromModelPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.TerrainSystemRendering.TerrainMeshManager:CollectMeshesFromModel");
    }

    private static void Postfix()
    {
      WetlandBlockMaterials.Restore();
    }
  }

  [HarmonyPatch]
  internal static class MeshBuilderBuildPatch
  {
    internal static Material[] LastMaterials;

    private static MethodBase TargetMethod()
    {
      return AccessTools.Method(typeof(MeshBuilder), "Build", new[] { typeof(IndexFormat) });
    }

    private static void Postfix(BuiltMesh __result)
    {
      LastMaterials = __result.Materials;
    }
  }

  [HarmonyPatch]
  internal static class TerrainMeshManagerUpdateTileMeshPatch
  {
    private static FieldInfo _meshRendererField;

    private static MethodBase TargetMethod()
    {
      Type outer = AccessTools.TypeByName("Timberborn.TerrainSystemRendering.TerrainMeshManager");
      Type inner = AccessTools.Inner(outer, "TileComponents");
      _meshRendererField = AccessTools.Field(inner, "_meshRenderer");
      return AccessTools.Method(outer, "UpdateTileMesh");
    }

    private static bool _logged;

    private static void Postfix(object __instance, Vector3Int tileIndex)
    {
      Material[] materials = MeshBuilderBuildPatch.LastMaterials;
      if (materials == null || __instance == null)
      {
        return;
      }
      if (_meshRendererField == null)
      {
        Type inner = AccessTools.Inner(__instance.GetType(), "TileComponents");
        _meshRendererField = AccessTools.Field(inner, "_meshRenderer");
      }
      object tiles = AccessTools.Field(__instance.GetType(), "_tiles").GetValue(__instance);
      object tile = tiles == null ? null : ((IDictionary)tiles)[tileIndex];
      MeshRenderer renderer = tile == null || _meshRendererField == null ? null : _meshRendererField.GetValue(tile) as MeshRenderer;
      if (renderer == null)
      {
        return;
      }
      renderer.sharedMaterials = materials;
      if (!_logged)
      {
        _logged = true;
        Debug.Log("[Wetlands] terrain materials " + materials.Length + " " + materials[0].name + " " + materials[0].shader.name);
      }
    }
  }

  [HarmonyPatch]
  internal static class TerrainTileUpdateMeshPatch
  {
    private static MethodBase TargetMethod()
    {
      Type outer = AccessTools.TypeByName("Timberborn.TerrainSystemRendering.TerrainMeshManager");
      Type inner = AccessTools.Inner(outer, "TileComponents");
      return AccessTools.Method(inner, "UpdateMesh");
    }

    private static void Postfix(object __instance, BuiltMesh buildMesh)
    {
      if (buildMesh.Materials == null || __instance == null)
      {
        return;
      }
      FieldInfo field = AccessTools.Field(__instance.GetType(), "_meshRenderer");
      MeshRenderer renderer = field == null ? null : field.GetValue(__instance) as MeshRenderer;
      if (renderer != null)
      {
        renderer.sharedMaterials = buildMesh.Materials;
      }
    }
  }

  [HarmonyPatch]
  internal static class TerrainMeshManagerLoadPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.TerrainSystemRendering.TerrainMeshManager:Load");
    }

    private static void Prefix()
    {
      WetlandService.BeginTerrainMeshLoad();
    }

    private static void Postfix(object __instance)
    {
      TerrainMeshInvalidator.Capture(__instance);
    }
  }

}
