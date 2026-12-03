namespace WaterOpacityControl
{
  public interface IOpaqueWaterOpacitySettings
  {
    float OpaqueOpacity { get; set; }

    void ApplyToRenderer();
  }
}
