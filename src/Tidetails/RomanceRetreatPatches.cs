using System.Linq;
using System.Reflection;
using HarmonyLib;
using Timberborn.Attractions;
using Timberborn.BaseComponentSystem;
using Timberborn.Beavers;
using Timberborn.BehaviorSystem;
using Timberborn.Carrying;
using Timberborn.Characters;
using Timberborn.EnterableSystem;
using Timberborn.GameDistricts;
using Timberborn.NeedBehaviorSystem;
using Timberborn.NeedSystem;
using Timberborn.SingletonSystem;
using Timberborn.TickSystem;
using Timberborn.WorkSystem;
using UnityEngine;

namespace Tidetails
{
  // Positive Romance does not start a visit. Night, off-shift, and survival needs turn the retreat away.
  [HarmonyPatch(typeof(AttractionNeedBehavior), "ActionPosition")]
  internal static class RomanceRetreatPositiveRomancePatch
  {
    private static bool Prefix(AttractionNeedBehavior __instance, NeedManager needManager, ref Vector3? __result)
    {
      if (ShouldTurnAway(__instance, needManager))
      {
        __result = null;
        return false;
      }
      return true;
    }

    internal static bool ShouldTurnAway(AttractionNeedBehavior behavior, NeedManager needManager)
    {
      if (behavior.GetComponent<RomanceRetreat>() == null || needManager == null)
      {
        return false;
      }
      if (needManager.GetComponent<Child>() != null)
      {
        return true;
      }
      Enterer enterer = needManager.GetComponent<Enterer>();
      Enterable enterable = behavior.GetComponent<Enterable>();
      bool inside = enterer != null && enterer.CurrentBuilding == enterable;
      if (inside)
      {
        return false;
      }
      if (!RomanceRetreat.NeedsRomance(needManager))
      {
        return true;
      }
      RomanceRetreat retreat = behavior.GetComponent<RomanceRetreat>();
      return RomanceRetreatSeekPatch.SurvivalNeedComesFirst(needManager)
        || retreat.IsNighttime
        || RomanceRetreatSeekPatch.IsEmployedOffShift(needManager);
    }
  }

  // Keep a lone beaver inside briefly, fill Romance only once a pair is together, then send both out.
  [HarmonyPatch(typeof(AttractionNeedBehavior), "Decide")]
  internal static class RomanceRetreatVisitPatch
  {
    private static bool Prefix(AttractionNeedBehavior __instance, BehaviorAgent agent, ref Decision __result)
    {
      RomanceRetreat retreat = __instance.GetComponent<RomanceRetreat>();
      if (retreat == null)
      {
        return true;
      }
      if (retreat.IsPaused || !__instance.GetComponent<Attraction>().IsUsable)
      {
        Enterer stuck = agent.GetComponent<Enterer>();
        Enterable retreatEnterable = __instance.GetComponent<Enterable>();
        if (stuck != null && stuck.CurrentBuilding == retreatEnterable)
        {
          stuck.Exit();
        }
        __result = Decision.ReleaseNow();
        return false;
      }
      if (agent.GetComponent<Child>() != null)
      {
        __result = Decision.ReleaseNextTick();
        return false;
      }
      if (!retreat.IsStocked && !retreat.VisitInProgress)
      {
        return true;
      }
      Enterable enterable = __instance.GetComponent<Enterable>();
      Enterer enterer = agent.GetComponent<Enterer>();
      NeedManager needs = agent.GetComponent<NeedManager>();
      bool inside = enterer != null && enterer.CurrentBuilding == enterable;
      if (ShouldLeaveForHome(retreat, agent, needs))
      {
        if (inside)
        {
          enterer.Exit();
        }
        __result = Decision.ReleaseNextTick();
        return false;
      }
      if (!inside && !RomanceRetreat.NeedsRomance(needs))
      {
        __result = Decision.ReleaseNextTick();
        return false;
      }
      if (!inside)
      {
        return true;
      }
      if (enterable.NumberOfEnterersInside >= 2)
      {
        if (retreat.PairIsFull())
        {
          retreat.CompleteVisit();
          __result = Decision.ReleaseNextTick();
          return false;
        }
        if (RomanceRetreat.IsRomanceFull(needs))
        {
          __result = Decision.ReturnNextTick();
          return false;
        }
        return true;
      }
      if (retreat.AloneWaitExpired)
      {
        __result = Decision.ReleaseNextTick();
        return false;
      }
      __result = Decision.ReturnNextTick();
      return false;
    }

    // Sleep, hunger, and thirst outrank a visit. Employed beavers also go home off shift and at night.
    private static bool ShouldLeaveForHome(RomanceRetreat retreat, BehaviorAgent agent, NeedManager needs)
    {
      return RomanceRetreatSeekPatch.SurvivalNeedComesFirst(needs)
        || retreat.IsNighttime
        || RomanceRetreatSeekPatch.IsEmployedOffShift(agent);
    }
  }

  // On shift, rock-bottom Romance can pull a beaver off work. Off shift they go home.
  [HarmonyPatch(typeof(WorkerRootBehavior), "Decide")]
  internal static class RomanceRetreatSeekPatch
  {
    private static bool Prefix(BehaviorAgent agent, ref Decision __result)
    {
      if (!TryClaimRetreat(agent, out Decision decision))
      {
        return true;
      }
      __result = decision;
      return false;
    }

    private static bool TryClaimRetreat(BehaviorAgent agent, out Decision decision)
    {
      decision = default;
      Character character = agent.GetComponent<Character>();
      if (character == null || !character.Alive || agent.GetComponent<Child>() != null)
      {
        return false;
      }
      NeedManager needs = agent.GetComponent<NeedManager>();
      if (!RomanceRetreat.NeedsRomance(needs) || SurvivalNeedComesFirst(needs))
      {
        return false;
      }
      if (IsEmployedOffShift(agent) || !RomanceRetreat.RomanceIsCritical(needs))
      {
        return false;
      }
      Citizen citizen = agent.GetComponent<Citizen>();
      DistrictCenter district = citizen != null ? citizen.AssignedDistrict : null;
      if (!RomanceRetreat.TryFindVisit(district, out AttractionNeedBehavior retreat))
      {
        return false;
      }
      RomanceRetreat retreatBuilding = retreat.GetComponent<RomanceRetreat>();
      if (retreatBuilding.IsNighttime || retreatBuilding.IsPaused || !retreat.GetComponent<Attraction>().IsUsable)
      {
        return false;
      }
      Decision inner = retreat.Decide(agent);
      // A release with no walk would occupy the worker slot and leave them standing in the barracks.
      if (inner.ShouldReleaseNow || inner.Executor == null)
      {
        return false;
      }
      decision = Decision.TransferNow(retreat, inner);
      return true;
    }

    private static bool IsOnShift(BaseComponent body)
    {
      Worker worker = body.GetComponent<Worker>();
      WorkerWorkingHours hours = body.GetComponent<WorkerWorkingHours>();
      WorkRefuser refuser = body.GetComponent<WorkRefuser>();
      return worker != null
        && worker.Employed
        && hours != null
        && hours.AreWorkingHours
        && (refuser == null || !refuser.RefusesWork);
    }

    // Employed beavers who are off the clock go home instead of starting a visit.
    internal static bool IsEmployedOffShift(BaseComponent body)
    {
      Worker worker = body.GetComponent<Worker>();
      return worker != null && worker.Employed && !IsOnShift(body);
    }

    // Hunger, thirst, and sleep are dealt with before a romance visit, as soon as they are unfavorable.
    internal static bool SurvivalNeedComesFirst(NeedManager needs)
    {
      return NeedShouldWin(needs, "Hunger") || NeedShouldWin(needs, "Thirst") || NeedShouldWin(needs, "Sleep");
    }

    private static bool NeedShouldWin(NeedManager needs, string needId)
    {
      return needs != null
        && needs.HasNeed(needId)
        && needs.NeedIsEnabled(needId)
        && !needs.NeedIsFavorable(needId);
    }
  }

  internal class RomanceNeedGate : ITickableSingleton
  {
    private readonly DistrictCenterRegistry _districtCenters;

    public RomanceNeedGate(DistrictCenterRegistry districtCenters)
    {
      _districtCenters = districtCenters;
    }

    public void Tick()
    {
      if (!TidetailsFactionState.IsActive)
      {
        return;
      }
      foreach (DistrictCenter district in _districtCenters.FinishedDistrictCenters)
      {
        bool open = RomanceRetreat.HasOpenRetreat(district);
        foreach (Beaver beaver in district.DistrictPopulation.Adults)
        {
          bool keepOn = open || IsInsideRetreat(beaver);
          RomanceRetreat.SetRomanceEnabled(beaver, keepOn);
        }
      }
    }

    private static bool IsInsideRetreat(Beaver beaver)
    {
      Enterer enterer = beaver.GetComponent<Enterer>();
      return enterer != null
        && enterer.CurrentBuilding != null
        && enterer.CurrentBuilding.GetComponent<RomanceRetreat>() != null;
    }
  }

  // Kits do not feel Romance until they grow up. Checked from both sides because awake order varies.
  [HarmonyPatch(typeof(NeedManager), "Awake")]
  internal static class RomanceRetreatChildNeedPatch
  {
    private static void Postfix(NeedManager __instance)
    {
      DisableRomance(__instance);
    }

    internal static void DisableRomance(BaseComponent beaver)
    {
      if (beaver == null || beaver.GetComponent<Child>() == null)
      {
        return;
      }
      NeedManager needs = beaver.GetComponent<NeedManager>();
      if (needs != null && needs.HasNeed(RomanceRetreat.RomanceNeedId))
      {
        needs.DisableNeed(RomanceRetreat.RomanceNeedId);
      }
    }
  }

  [HarmonyPatch(typeof(Child), "PreInitializeEntity")]
  internal static class RomanceRetreatChildInitPatch
  {
    private static void Postfix(Child __instance)
    {
      RomanceRetreatChildNeedPatch.DisableRomance(__instance);
    }
  }

  // Grab the kit SpawnChild just created so it can leave the doorway with the parents.
  [HarmonyPatch]
  internal static class RomanceRetreatKitSpawnPatch
  {
    private static MethodBase TargetMethod()
    {
      System.Type entityService = AccessTools.TypeByName("Timberborn.EntitySystem.EntityService");
      return AccessTools.GetDeclaredMethods(entityService).First(method =>
        method.Name == "Instantiate" && method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType.Name == "Builder");
    }

    private static void Postfix(BaseComponent __result)
    {
      if (!RomanceRetreat.ExpectingKit || __result == null)
      {
        return;
      }
      RomanceRetreat.SpawnedKit = __result.GetComponent<Child>();
    }
  }

  // Same haulers who stock breeding pods also stock the retreat.
  [HarmonyPatch]
  internal static class RomanceRetreatDeliveryPatch
  {
    private static MethodBase TargetMethod()
    {
      return AccessTools.Method("Timberborn.Reproduction.BringNutrientBehavior:Decide");
    }

    private static bool Prefix(BehaviorAgent agent, ref Decision __result)
    {
      if (RomanceRetreat.FinishedCount == 0)
      {
        return true;
      }
      Citizen citizen = agent.GetComponent<Citizen>();
      DistrictCenter district = citizen != null ? citizen.AssignedDistrict : null;
      if (!district)
      {
        return true;
      }
      CarrierInventoryFinder finder = agent.GetComponent<CarrierInventoryFinder>();
      if (finder != null && RomanceRetreat.TryStartDelivery(finder, district))
      {
        __result = Decision.ReleaseNextTick();
        return false;
      }
      return true;
    }
  }
}
