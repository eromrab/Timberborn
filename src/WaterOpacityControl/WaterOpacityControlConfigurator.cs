using Bindito.Core;

namespace WaterOpacityControl
{
  [Context("Game")]
  [Context("MapEditor")]
  internal class WaterOpacityControlConfigurator : Configurator
  {
    private class OpaqueWaterOpacitySettingsProvider : IProvider<IOpaqueWaterOpacitySettings>
    {
      private readonly OpaqueWaterOpacityService _service;

      public OpaqueWaterOpacitySettingsProvider(OpaqueWaterOpacityService service)
      {
        _service = service;
      }

      public IOpaqueWaterOpacitySettings Get()
      {
        return _service;
      }
    }

    protected override void Configure()
    {
      Bind<OpaqueWaterOpacityService>().AsSingleton();
      Bind<IOpaqueWaterOpacitySettings>().ToProvider<OpaqueWaterOpacitySettingsProvider>().AsSingleton();
      Bind<OpaqueWaterOpacityPanel>().AsSingleton();
    }
  }
}
