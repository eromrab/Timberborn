using Timberborn.BlockSystem;
using Timberborn.Localization;
using UnityEngine;

namespace Wetlands
{
  internal class WetlandPlacementValidator : IBlockObjectValidator
  {
    private static readonly string AlreadyAWetlandLocKey = "Wetlands.Preview.AlreadyAWetland";

    private readonly ILoc _loc;

    public WetlandPlacementValidator(ILoc loc)
    {
      _loc = loc;
    }

    public bool IsValid(BlockObject blockObject, out string errorMessage)
    {
      errorMessage = null;
      if (!blockObject.IsPreview || !blockObject.HasComponent<WetlandConstructionSpec>())
      {
        return true;
      }
      foreach (Vector3Int coordinates in blockObject.PositionedBlocks.GetFoundationCoordinates())
      {
        if (WetlandService.HasTileAtIndex(coordinates))
        {
          errorMessage = _loc.T(AlreadyAWetlandLocKey);
          return false;
        }
      }
      return true;
    }
  }
}
