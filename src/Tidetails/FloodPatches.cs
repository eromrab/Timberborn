using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Timberborn.BaseComponentSystem;
using Timberborn.BlockSystem;
using Timberborn.GameDistricts;
using Timberborn.Localization;
using Timberborn.SingletonSystem;
using Timberborn.StatusSystem;
using Timberborn.WaterObjects;
using UnityEngine;
using Wetlands;

namespace Tidetails
{
  [HarmonyPatch(typeof(FloodableObject), "UpdateFloodedState")]
  internal static class FloodableObjectUpdateFloodedStatePatch
  {
    private static readonly Action<FloodableObject> Flood =
      AccessTools.MethodDelegate<Action<FloodableObject>>(AccessTools.Method(typeof(FloodableObject), "Flood"));

    private static readonly Action<FloodableObject> Unflood =
      AccessTools.MethodDelegate<Action<FloodableObject>>(AccessTools.Method(typeof(FloodableObject), "Unflood"));

    private static bool Prefix(FloodableObject __instance)
    {
      if (!TidetailsFactionState.IsActive || FloodsLikeVanilla(__instance))
      {
        return true;
      }
      ApplyTidetailsFloodState(__instance);
      return false;
    }

    internal static void ApplyTidetailsFloodState(FloodableObject floodableObject)
    {
      if (!floodableObject.Enabled)
      {
        return;
      }
      bool driedOut = CanDryOut(floodableObject) && !floodableObject.IsPreviewFlooded() && !IsOnWetWetland(floodableObject);
      if (!floodableObject.IsFlooded && driedOut)
      {
        Flood(floodableObject);
      }
      else if (floodableObject.IsFlooded && !driedOut)
      {
        Unflood(floodableObject);
      }
    }

    private static bool CanDryOut(FloodableObject floodableObject)
    {
      BlockObject blockObject = floodableObject.GetComponent<BlockObject>();
      return blockObject != null && blockObject.HasEntrance && !floodableObject.HasComponent<DistrictCenter>();
    }

    private static bool IsOnWetWetland(FloodableObject floodableObject)
    {
      BlockObject blockObject = floodableObject.GetComponent<BlockObject>();
      if (blockObject == null)
      {
        return false;
      }
      if (blockObject.HasEntrance && WetlandService.IsWetAtIndex(blockObject.PositionedEntrance.Coordinates))
      {
        return true;
      }
      foreach (Vector3Int coordinates in blockObject.PositionedBlocks.GetFoundationCoordinates())
      {
        if (WetlandService.IsWetAtIndex(coordinates))
        {
          return true;
        }
      }
      return false;
    }

    internal static bool FloodsLikeVanilla(BaseComponent component)
    {
      return component.HasComponent<TidetailsLandOrShallowWaterPlacementSpec>();
    }
  }

  [HarmonyPatch]
  internal static class FloodedBuildingStatusAwakePatch
  {
    private static readonly string DriedOutLocKey = "Tidetails.Status.DriedOut";

    private static readonly string DriedOutShortLocKey = "Tidetails.Status.DriedOut.Short";

    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.WaterBuildingsUI.FloodedBuildingStatus:Awake");
    }

    private static bool Prefix(BaseComponent __instance, ILoc ____loc, ref StatusToggle ____statusToggle)
    {
      if (!TidetailsFactionState.IsActive || FloodableObjectUpdateFloodedStatePatch.FloodsLikeVanilla(__instance))
      {
        return true;
      }
      StatusToggle statusToggle = StatusToggle.CreateNormalStatusWithAlertAndFloatingIcon("FloodedBuilding", ____loc.T(DriedOutLocKey), ____loc.T(DriedOutShortLocKey));
      ____statusToggle = statusToggle;
      FloodableObject floodableObject = __instance.GetComponent<FloodableObject>();
      floodableObject.Flooded += delegate { statusToggle.Activate(); };
      floodableObject.Unflooded += delegate { statusToggle.Deactivate(); };
      return false;
    }
  }

  [HarmonyPatch]
  internal static class FloodedBuildingPreviewValidatorPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.WaterBuildings.FloodedBuildingPreviewValidator:IsValid");
    }

    private static bool Prefix(ref bool __result, ref string warningMessage)
    {
      if (!TidetailsFactionState.IsActive)
      {
        return true;
      }
      warningMessage = string.Empty;
      __result = true;
      return false;
    }
  }

  internal class WetlandFloodRefresh : ILoadableSingleton, IUnloadableSingleton
  {
    private readonly WetlandService _wetlandService;

    private readonly IBlockService _blockService;

    public WetlandFloodRefresh(WetlandService wetlandService, IBlockService blockService)
    {
      _wetlandService = wetlandService;
      _blockService = blockService;
    }

    public void Load()
    {
      _wetlandService.WetnessChanged += OnWetnessChanged;
    }

    public void Unload()
    {
      _wetlandService.WetnessChanged -= OnWetnessChanged;
    }

    private void OnWetnessChanged(IReadOnlyCollection<Vector3Int> tiles)
    {
      if (!TidetailsFactionState.IsActive)
      {
        return;
      }
      foreach (Vector3Int coordinates in tiles)
      {
        RefreshAt(coordinates);
        RefreshAt(coordinates + Vector3Int.forward);
      }
    }

    private void RefreshAt(Vector3Int coordinates)
    {
      foreach (BlockObject blockObject in _blockService.GetObjectsAt(coordinates))
      {
        FloodableObject floodableObject = blockObject.GetComponent<FloodableObject>();
        if (floodableObject == null || FloodableObjectUpdateFloodedStatePatch.FloodsLikeVanilla(floodableObject))
        {
          continue;
        }
        FloodableObjectUpdateFloodedStatePatch.ApplyTidetailsFloodState(floodableObject);
      }
    }
  }
}
