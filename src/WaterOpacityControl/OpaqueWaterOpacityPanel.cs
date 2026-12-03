using Timberborn.CoreUI;
using Timberborn.Localization;
using Timberborn.SingletonSystem;
using Timberborn.TooltipSystem;
using Timberborn.UILayoutSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace WaterOpacityControl
{
  // Layers stays open in the top-right column. This control is a square button
  // in that same button row; the slider sits in a popover that closes on an outside click.
  internal class OpaqueWaterOpacityPanel : ILoadableSingleton
  {
    private const float PanelWidth = 268f;

    private const float SliderStep = 0.05f;

    private static readonly string TitleKey = "WaterOpacityControl.Title";

    private static readonly string TooltipKey = "WaterOpacityControl.Tooltip";

    private readonly UILayout _uiLayout;

    private readonly VisualElementLoader _visualElementLoader;

    private readonly ITooltipRegistrar _tooltipRegistrar;

    private readonly ILoc _loc;

    private readonly OpaqueWaterOpacityService _opacity;

    private readonly EventBus _eventBus;

    private VisualElement _buttonRoot;

    private Toggle _toggle;

    private Label _buttonReadout;

    private VisualElement _catcher;

    private VisualElement _panel;

    private PreciseSlider _slider;

    private Label _valueLabel;

    private bool _open;

    private bool _outsideCloseRegistered;

    public OpaqueWaterOpacityPanel(
      UILayout uiLayout,
      VisualElementLoader visualElementLoader,
      ITooltipRegistrar tooltipRegistrar,
      ILoc loc,
      OpaqueWaterOpacityService opacity,
      EventBus eventBus)
    {
      _uiLayout = uiLayout;
      _visualElementLoader = visualElementLoader;
      _tooltipRegistrar = tooltipRegistrar;
      _loc = loc;
      _opacity = opacity;
      _eventBus = eventBus;
    }

    public void Load()
    {
      _buttonRoot = _visualElementLoader.LoadVisualElement("Common/SquareToggle");
      _buttonRoot.style.position = Position.Relative;
      _toggle = _buttonRoot.Q<Toggle>("Toggle");
      VisualElement checkmark = _toggle.Q(className: "unity-toggle__checkmark");
      if (checkmark != null)
      {
        checkmark.style.display = DisplayStyle.None;
      }
      _buttonReadout = new Label();
      _buttonReadout.pickingMode = PickingMode.Ignore;
      _buttonReadout.style.position = Position.Absolute;
      _buttonReadout.style.left = 0f;
      _buttonReadout.style.right = 0f;
      _buttonReadout.style.top = 0f;
      _buttonReadout.style.bottom = 0f;
      _buttonReadout.style.unityTextAlign = TextAnchor.MiddleCenter;
      _buttonReadout.style.fontSize = 12;
      _buttonReadout.style.color = Color.white;
      _buttonReadout.style.unityFontStyleAndWeight = FontStyle.Bold;
      _buttonRoot.Add(_buttonReadout);
      _tooltipRegistrar.RegisterLocalizable(_buttonRoot, TooltipKey);
      _toggle.RegisterValueChangedCallback(OnButtonToggled);

      _catcher = new VisualElement();
      _catcher.pickingMode = PickingMode.Position;
      _catcher.style.position = Position.Absolute;
      _catcher.style.left = 0f;
      _catcher.style.top = 0f;
      _catcher.style.right = 0f;
      _catcher.style.bottom = 0f;
      _catcher.style.display = DisplayStyle.None;
      _catcher.RegisterCallback<PointerDownEvent>(OnCatcherPointerDown);

      _panel = new VisualElement();
      _panel.pickingMode = PickingMode.Position;
      _panel.style.backgroundColor = new Color(0.18f, 0.12f, 0.08f, 1f);
      _panel.style.position = Position.Absolute;
      _panel.style.width = PanelWidth;
      _panel.style.paddingLeft = 8f;
      _panel.style.paddingRight = 8f;
      _panel.style.paddingTop = 6f;
      _panel.style.paddingBottom = 6f;
      _panel.style.display = DisplayStyle.None;
      Label title = new Label(_loc.T(TitleKey));
      title.AddToClassList("game-text-normal");
      title.style.marginBottom = 4f;
      _panel.Add(title);
      _slider = new PreciseSlider();
      _slider.style.width = PanelWidth - 16f;
      _slider.SetStepWithoutNotify(SliderStep);
      _slider.SetValueChangedCallback(OnSliderChanged);
      _slider.UpdateValuesWithoutNotify(_opacity.OpaqueOpacity, OpaqueWaterOpacityService.MinOpaqueOpacity, OpaqueWaterOpacityService.MaxOpaqueOpacity);
      _panel.Add(_slider);
      _valueLabel = new Label();
      _valueLabel.AddToClassList("game-text-normal");
      _valueLabel.style.marginTop = 2f;
      _panel.Add(_valueLabel);
      RefreshReadout();

      _eventBus.Register(this);
    }

    [OnEvent]
    public void OnShowPrimaryUI(ShowPrimaryUIEvent showPrimaryUIEvent)
    {
      // Hide water is order 1. Matching it inserts this button immediately beside that toggle.
      _uiLayout.AddTopRightButton(_buttonRoot, 1);
      _uiLayout.AddAbsoluteItem(_catcher);
      _uiLayout.AddAbsoluteItem(_panel);
      if (_outsideCloseRegistered)
      {
        return;
      }
      _buttonRoot.RegisterCallback<AttachToPanelEvent>(OnButtonAttached);
    }

    private void OnButtonAttached(AttachToPanelEvent attachToPanelEvent)
    {
      if (_outsideCloseRegistered)
      {
        return;
      }
      _outsideCloseRegistered = true;
      _buttonRoot.panel.visualTree.RegisterCallback<PointerDownEvent>(OnPointerDownAnywhere, TrickleDown.TrickleDown);
    }

    private void OnButtonToggled(ChangeEvent<bool> changeEvent)
    {
      _toggle.SetValueWithoutNotify(false);
      if (_open)
      {
        Close();
      }
      else
      {
        Open();
      }
    }

    private void OnCatcherPointerDown(PointerDownEvent pointerDownEvent)
    {
      Close();
      pointerDownEvent.StopPropagation();
    }

    private void OnPointerDownAnywhere(PointerDownEvent pointerDownEvent)
    {
      if (!_open)
      {
        return;
      }
      Vector2 position = pointerDownEvent.position;
      if (_panel.worldBound.Contains(position) || _buttonRoot.worldBound.Contains(position))
      {
        return;
      }
      Close();
    }

    private void OnSliderChanged(float value)
    {
      _opacity.OpaqueOpacity = value;
      RefreshReadout();
    }

    private void Open()
    {
      _slider.SetValueWithoutNotify(_opacity.OpaqueOpacity);
      RefreshReadout();
      Rect parentBounds = _panel.parent.worldBound;
      Rect buttonBounds = _buttonRoot.worldBound;
      float left = buttonBounds.xMax - PanelWidth - parentBounds.x;
      if (left < 8f)
      {
        left = 8f;
      }
      _panel.style.left = left;
      _panel.style.top = buttonBounds.yMax + 4f - parentBounds.y;
      _catcher.style.display = DisplayStyle.Flex;
      _panel.style.display = DisplayStyle.Flex;
      _open = true;
    }

    private void Close()
    {
      if (!_open)
      {
        return;
      }
      _open = false;
      _catcher.style.display = DisplayStyle.None;
      _panel.style.display = DisplayStyle.None;
    }

    private void RefreshReadout()
    {
      float opacity = _opacity.OpaqueOpacity;
      _buttonReadout.text = Mathf.RoundToInt(opacity * 100f).ToString();
      _valueLabel.text = opacity.ToString("0.00");
    }
  }
}
