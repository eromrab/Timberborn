using Timberborn.SingletonSystem;
using Timberborn.WaterSystemRendering;
using UnityEngine;

namespace WaterOpacityControl
{
  // Global player preference, not per-save. Level visibility is stored with the map;
  // opaque-water opacity follows the player across saves and sessions.
  public class OpaqueWaterOpacityService : IOpaqueWaterOpacitySettings, ILoadableSingleton
  {
    public const float DefaultOpaqueOpacity = 0.85f;

    public const float MinOpaqueOpacity = 0f;

    public const float MaxOpaqueOpacity = 1f;

    private const string PrefsKey = "WaterOpacityControl.OpaqueOpacity";

    private static readonly int WaterOpacityProperty = Shader.PropertyToID("_WaterOpacity");

    private readonly EventBus _eventBus;

    private readonly WaterOpacityService _waterOpacityService;

    private float _opaqueOpacity;

    internal static OpaqueWaterOpacityService Instance { get; private set; }

    public OpaqueWaterOpacityService(EventBus eventBus, WaterOpacityService waterOpacityService)
    {
      _eventBus = eventBus;
      _waterOpacityService = waterOpacityService;
      _opaqueOpacity = Mathf.Clamp(PlayerPrefs.GetFloat(PrefsKey, DefaultOpaqueOpacity), MinOpaqueOpacity, MaxOpaqueOpacity);
      Instance = this;
    }

    public float OpaqueOpacity
    {
      get
      {
        return _opaqueOpacity;
      }
      set
      {
        float clamped = Mathf.Clamp(value, MinOpaqueOpacity, MaxOpaqueOpacity);
        if (Mathf.Approximately(_opaqueOpacity, clamped))
        {
          return;
        }
        _opaqueOpacity = clamped;
        PlayerPrefs.SetFloat(PrefsKey, _opaqueOpacity);
        PlayerPrefs.Save();
        ApplyToRenderer();
        _eventBus.Post(new WaterOpacityChangedEvent(_waterOpacityService.IsWaterTransparent));
      }
    }

    public void Load()
    {
      ApplyToRenderer();
    }

    public void ApplyToRenderer()
    {
      if (_waterOpacityService.IsWaterTransparent)
      {
        return;
      }
      ApplyShader();
      WaterMeshMaterialPatch.Refresh();
    }

    internal void ApplyShader()
    {
      if (_waterOpacityService.IsWaterTransparent)
      {
        return;
      }
      Shader.SetGlobalFloat(WaterOpacityProperty, _opaqueOpacity);
    }
  }
}
