using HarmonyLib;
using Timberborn.ModManagerScene;

namespace WaterOpacityControl
{
  public class WaterOpacityControlModStarter : IModStarter
  {
    public void StartMod(IModEnvironment modEnvironment)
    {
      new Harmony("WaterOpacityControl").PatchAll();
    }
  }
}
