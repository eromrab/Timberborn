using System.Collections.Generic;
using Timberborn.Attractions;
using Timberborn.BaseComponentSystem;
using Timberborn.BehaviorSystem;
using Timberborn.BlockingSystem;
using Timberborn.BlockSystem;
using Timberborn.Buildings;
using Timberborn.Carrying;
using Timberborn.EnterableSystem;
using Timberborn.GameDistricts;
using Timberborn.Goods;
using Timberborn.Hauling;
using Timberborn.InventorySystem;
using Timberborn.Beavers;
using Timberborn.Navigation;
using Timberborn.NeedSystem;
using Timberborn.Reproduction;
using Timberborn.WalkingSystem;
using Timberborn.TemplateAttachmentSystem;
using Timberborn.TickSystem;
using Timberborn.TimeSystem;
using Timberborn.WorkSystem;
using UnityEngine;

namespace Tidetails
{
  internal class RomanceRetreat : TickableComponent, IAwakableComponent, IFinishedStateListener, IBuildingEfficiencyProvider, IFinishedPausable, IUpdatableComponent
  {
    public const string RomanceNeedId = "Romance";

    private const string WaterId = "Water";

    private const string BerriesId = "Berries";

    // Points above this distance from 1.0 still need a visit. At 1.0 they do not start one.
    private const float FullTolerance = 0.001f;

    // A beaver waiting alone gives up after this long so hunger, thirst, and sleep can run.
    private const float AloneWaitHours = 2f;

    private static readonly List<RomanceRetreat> FinishedRetreats = new List<RomanceRetreat>();

    internal static int FinishedCount => FinishedRetreats.Count;

    private readonly NewbornSpawner _newbornSpawner;

    private readonly IDayNightCycle _dayNightCycle;

    private readonly INavigationService _navigationService;

    private readonly WalkerService _walkerService;

    internal static bool ExpectingKit;

    internal static Child SpawnedKit;

    private Enterable _enterable;

    private bool _pairVisited;

    private bool _visitInProgress;

    private float _aloneSince = -1f;

    private bool _completing;

    private Transform _finishedModel;

    private static readonly string[] FireIds = { "Fire", "Fire2", "Fire3", "Fire4" };

    private TemplateAttachmentVisibilityToggle[] _fireToggles;

    private bool _fireShown;

    private Vector3 _modelBasePosition;

    private bool _shaking;

    public Inventory Inventory { get; private set; }

    // Stock is spent when the pair forms. CanUse stays true until that visit ends so they are not kicked out.
    public bool CanUse => IsStocked || _visitInProgress;

    public bool VisitInProgress => _visitInProgress;

    public float Efficiency => _enterable != null && _enterable.NumberOfEnterersInside >= 2 ? 1f : 0f;

    public bool IsStocked =>
      Inventory != null && Inventory.AmountInStock(WaterId) > 0 && Inventory.AmountInStock(BerriesId) > 0;

    public bool IsPaused
    {
      get
      {
        PausableBuilding pausable = GetComponent<PausableBuilding>();
        return pausable != null && pausable.Paused;
      }
    }

    public bool AloneWaitExpired =>
      _aloneSince >= 0f && _dayNightCycle.PartialDayNumber - _aloneSince >= AloneWaitHours / 24f;

    public RomanceRetreat(NewbornSpawner newbornSpawner, IDayNightCycle dayNightCycle, INavigationService navigationService, WalkerService walkerService)
    {
      _newbornSpawner = newbornSpawner;
      _dayNightCycle = dayNightCycle;
      _navigationService = navigationService;
      _walkerService = walkerService;
    }

    public void Awake()
    {
      _enterable = GetComponent<Enterable>();
      _enterable.EntererAdded += OnEntererAdded;
      _enterable.EntererRemoved += OnEntererRemoved;
    }

    public void InitializeInventory(Inventory inventory)
    {
      Inventory = inventory;
    }

    public void OnEnterFinishedState()
    {
      Inventory.Enable();
      FinishedRetreats.Add(this);
      BoardWindows();
      BindGlassMaterial();
      BindWoodFrames();
    }

    public void OnExitFinishedState()
    {
      FinishedRetreats.Remove(this);
      StopShaking();
      _paneMaterials.Clear();
      _woodFramesBound = false;
      EjectAll();
      Inventory.Disable();
    }

    public void Update()
    {
      BindGlassMaterial();
      BindWoodFrames();
      UpdateInteriorLight();
      bool shouldShake = _visitInProgress && IsFinishedAndOpen() && !IsPaused;
      if (!shouldShake)
      {
        StopShaking();
        return;
      }
      if (!EnsureFinishedModel())
      {
        return;
      }
      float time = Time.time;
      Vector3 offset = new Vector3(Mathf.Sin(time * 28f) * 0.05f, 0f, Mathf.Sin(time * 19f) * 0.035f);
      _finishedModel.localPosition = _modelBasePosition + offset;
      _shaking = true;
    }

    public override void Tick()
    {
      if (_enterable == null)
      {
        return;
      }
      EjectChildren();
      int inside = _enterable.NumberOfEnterersInside;
      if (!IsFinishedAndOpen() || IsPaused)
      {
        if (inside > 0)
        {
          EjectAll();
        }
        return;
      }
      if (inside >= 2)
      {
        BeginVisit();
        _aloneSince = -1f;
        if (PairIsFull())
        {
          CompleteVisit();
        }
        return;
      }
      if (inside == 1)
      {
        if (_aloneSince < 0f)
        {
          _aloneSince = _dayNightCycle.PartialDayNumber;
        }
        else if (AloneWaitExpired)
        {
          EjectAll();
        }
        return;
      }
      _aloneSince = -1f;
      _pairVisited = false;
      _visitInProgress = false;
    }

    public bool TryRequestDelivery(CarrierInventoryFinder finder)
    {
      if (!IsFinishedAndOpen() || _pairVisited || IsPaused)
      {
        return false;
      }
      if (Inventory.UnreservedCapacity(WaterId) > 0 && finder.TryCarryFromAnyInventory(WaterId, Inventory))
      {
        return true;
      }
      return Inventory.UnreservedCapacity(BerriesId) > 0 && finder.TryCarryFromAnyInventory(BerriesId, Inventory);
    }

    // Negative Romance can pull someone off work. Zero and above stay put.
    public static bool NeedsRomance(NeedManager needs)
    {
      return needs != null
        && needs.HasNeed(RomanceNeedId)
        && needs.NeedIsEnabled(RomanceNeedId)
        && needs.GetNeedPoints(RomanceNeedId) < 0f;
    }

    public static bool IsRomanceFull(NeedManager needs)
    {
      return needs != null && needs.HasNeed(RomanceNeedId) && needs.NeedPointsToMax(RomanceNeedId) <= FullTolerance;
    }

    public static bool RomanceIsCritical(NeedManager needs)
    {
      return needs != null && needs.HasNeed(RomanceNeedId) && needs.NeedIsAtMinimumPoints(RomanceNeedId);
    }

    internal bool IsNighttime => _dayNightCycle != null && _dayNightCycle.IsNighttime;

    public bool PairIsFull()
    {
      if (_enterable == null || _enterable.NumberOfEnterersInside < 2)
      {
        return false;
      }
      foreach (Enterer enterer in _enterable.EnterersInside)
      {
        if (!IsRomanceFull(enterer.GetComponent<NeedManager>()))
        {
          return false;
        }
      }
      return true;
    }

    public void CompleteVisit()
    {
      if (_completing || !PairIsFull())
      {
        return;
      }
      _completing = true;
      BeginVisit();
      List<Enterer> parents = new List<Enterer>(_enterable.EnterersInside);
      Vector3 doorway = parents.Count > 0 ? parents[0].Transform.position : Transform.position;
      ExpectingKit = true;
      SpawnedKit = null;
      _newbornSpawner.SpawnChild(this);
      Child kit = SpawnedKit;
      ExpectingKit = false;
      SpawnedKit = null;
      _visitInProgress = false;
      EjectAll();
      WalkKitOut(kit, doorway);
      _completing = false;
    }

    internal static bool TryFindVisit(DistrictCenter district, out AttractionNeedBehavior behavior)
    {
      behavior = null;
      if (!district)
      {
        return false;
      }
      RomanceRetreat withPartner = null;
      RomanceRetreat empty = null;
      for (int i = 0; i < FinishedRetreats.Count; i++)
      {
        RomanceRetreat retreat = FinishedRetreats[i];
        if (retreat.GetComponent<DistrictBuilding>().District != district || !retreat.IsOpenForVisit())
        {
          continue;
        }
        if (retreat._enterable.NumberOfEnterersInside > 0)
        {
          withPartner = retreat;
        }
        else if (empty == null)
        {
          empty = retreat;
        }
      }
      RomanceRetreat chosen = withPartner != null ? withPartner : empty;
      if (chosen == null)
      {
        return false;
      }
      behavior = chosen.GetComponent<AttractionNeedBehavior>();
      return behavior != null;
    }

    internal static bool TryStartDelivery(CarrierInventoryFinder finder, DistrictCenter district)
    {
      if (TryStartDelivery(finder, district, prioritizedOnly: true))
      {
        return true;
      }
      return TryStartDelivery(finder, district, prioritizedOnly: false);
    }

    private static bool TryStartDelivery(CarrierInventoryFinder finder, DistrictCenter district, bool prioritizedOnly)
    {
      for (int i = 0; i < FinishedRetreats.Count; i++)
      {
        RomanceRetreat retreat = FinishedRetreats[i];
        if (retreat.GetComponent<DistrictBuilding>().District != district)
        {
          continue;
        }
        if (prioritizedOnly && !retreat.IsPrioritizedByHaulers)
        {
          continue;
        }
        if (retreat.TryRequestDelivery(finder))
        {
          return true;
        }
      }
      return false;
    }

    private void OnEntererAdded(object sender, EntererAddedEventArgs args)
    {
      if (args.Enterer != null && args.Enterer.GetComponent<Child>() != null)
      {
        args.Enterer.Exit();
        return;
      }
      if (_enterable.NumberOfEnterersInside >= 2)
      {
        BeginVisit();
        _aloneSince = -1f;
      }
    }

    private void OnEntererRemoved(object sender, EntererRemovedEventArgs args)
    {
      if (_enterable.NumberOfEnterersInside == 0)
      {
        _pairVisited = false;
        _visitInProgress = false;
        _aloneSince = -1f;
      }
    }

    internal static bool HasOpenRetreat(DistrictCenter district)
    {
      return TryFindVisit(district, out _);
    }

    internal bool IsOpenForVisit()
    {
      return IsFinishedAndOpen()
        && !IsPaused
        && IsStocked
        && _enterable != null
        && _enterable.CanReserveSlot
        && _enterable.NumberOfEnterersInside < 2;
    }

    internal static void SetRomanceEnabled(BaseComponent beaver, bool enabled)
    {
      if (beaver == null || beaver.GetComponent<Child>() != null)
      {
        return;
      }
      NeedManager needs = beaver.GetComponent<NeedManager>();
      if (needs == null || !needs.HasNeed(RomanceNeedId) || needs.NeedIsEnabled(RomanceNeedId) == enabled)
      {
        return;
      }
      if (enabled)
      {
        needs.EnableNeed(RomanceNeedId);
      }
      else
      {
        needs.DisableNeed(RomanceNeedId);
      }
    }

    private void EjectAll()
    {
      if (_enterable == null)
      {
        return;
      }
      List<Enterer> inside = new List<Enterer>(_enterable.EnterersInside);
      for (int i = 0; i < inside.Count; i++)
      {
        inside[i].Exit();
      }
      _pairVisited = false;
      _visitInProgress = false;
      _aloneSince = -1f;
    }

    // Berries and water are the price of the visit, paid when the second adult arrives and Romance starts rising.
    private void BeginVisit()
    {
      if (_visitInProgress || _enterable == null || _enterable.NumberOfEnterersInside < 2 || !IsStocked)
      {
        return;
      }
      ConsumeAll(WaterId);
      ConsumeAll(BerriesId);
      _visitInProgress = true;
      _pairVisited = true;
    }

    private void EjectChildren()
    {
      List<Enterer> children = new List<Enterer>();
      foreach (Enterer enterer in _enterable.EnterersInside)
      {
        if (enterer.GetComponent<Child>() != null)
        {
          children.Add(enterer);
        }
      }
      for (int i = 0; i < children.Count; i++)
      {
        children[i].Exit();
      }
    }

    private void WalkKitOut(Child kit, Vector3 doorway)
    {
      if (kit == null)
      {
        return;
      }
      kit.Transform.position = doorway;
      Vector3 away = doorway - Transform.position;
      away.y = 0f;
      if (away.sqrMagnitude < 0.01f)
      {
        away = Vector3.forward;
      }
      Walker walker = kit.GetComponent<Walker>();
      if (walker == null)
      {
        return;
      }
      Vector3 target = doorway + away.normalized * 1.5f;
      walker.GoTo(new PositionDestination(_navigationService, _walkerService, target, 0.2f));
    }

    private bool IsPrioritizedByHaulers
    {
      get
      {
        HaulPrioritizable prioritizable = GetComponent<HaulPrioritizable>();
        return prioritizable != null && prioritizable.Prioritized;
      }
    }

    // Boards are off for now. BoardWindows only clears any planks already on a loaded retreat.
    // Round-window centers from the Folktails lodge mesh. Y is up. The door is the low-Z face.
    // private static readonly (Vector3 Center, Vector3 Outward)[] LodgeWindows =
    // {
    //   (new Vector3(0.50f, 0.50f, 0.08f), new Vector3(0f, 0f, -1f)),
    //   (new Vector3(0.50f, 0.50f, 1.92f), new Vector3(0f, 0f, 1f)),
    //   (new Vector3(1.50f, 0.50f, 1.92f), new Vector3(0f, 0f, 1f)),
    //   (new Vector3(0.08f, 0.50f, 0.50f), new Vector3(-1f, 0f, 0f)),
    //   (new Vector3(0.08f, 0.50f, 1.50f), new Vector3(-1f, 0f, 0f)),
    //   (new Vector3(1.92f, 0.50f, 0.50f), new Vector3(1f, 0f, 0f)),
    //   (new Vector3(1.92f, 0.50f, 1.50f), new Vector3(1f, 0f, 0f)),
    // };

    // Glass discs in the round windows, and the brown slab plus lining inside the doorway.
    private static readonly Vector3[] WindowCenters =
    {
      new Vector3(0.50f, 0.50f, 0.11f),
      new Vector3(0.50f, 0.50f, 1.89f),
      new Vector3(1.50f, 0.50f, 1.89f),
      new Vector3(0.11f, 0.50f, 0.50f),
      new Vector3(0.11f, 0.50f, 1.50f),
      new Vector3(1.89f, 0.50f, 0.50f),
      new Vector3(1.89f, 0.50f, 1.50f),
    };

    // The finished model is still hidden when the building finishes, so inactive renderers have to be included.
    private bool ClearOpeningPanels()
    {
      if (!EnsureFinishedModel())
      {
        return false;
      }
      MeshRenderer[] renderers = _finishedModel.GetComponentsInChildren<MeshRenderer>(true);
      if (renderers.Length == 0)
      {
        return false;
      }
      for (int i = 0; i < renderers.Length; i++)
      {
        MeshFilter filter = renderers[i].GetComponent<MeshFilter>();
        if (filter == null || filter.sharedMesh == null)
        {
          continue;
        }
        Mesh source = filter.sharedMesh;
        if (source == null || source.name == "RetreatOpenings")
        {
          continue;
        }
        Mesh mesh = Object.Instantiate(source);
        mesh.name = "RetreatOpenings";
        filter.sharedMesh = mesh;
        Vector3[] vertices;
        try
        {
          vertices = mesh.vertices;
        }
        catch (System.Exception)
        {
          continue;
        }
        Material[] materials = renderers[i].sharedMaterials;
        bool changed = false;
        for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
        {
          int[] triangles = mesh.GetTriangles(submesh);
          if (triangles.Length < 3)
          {
            continue;
          }
          string name = submesh < materials.Length && materials[submesh] != null ? materials[submesh].name : string.Empty;
          bool dropAll = name.Contains("WindowsAtlas") || name.Contains("LightBrown");
          List<int> kept = dropAll ? null : new List<int>(triangles.Length);
          if (!dropAll)
          {
            for (int t = 0; t < triangles.Length; t += 3)
            {
              Vector3 center = (vertices[triangles[t]] + vertices[triangles[t + 1]] + vertices[triangles[t + 2]]) / 3f;
              center = _finishedModel.InverseTransformPoint(renderers[i].transform.TransformPoint(center));
              if (!IsOpeningFill(center))
              {
                kept.Add(triangles[t]);
                kept.Add(triangles[t + 1]);
                kept.Add(triangles[t + 2]);
              }
            }
            dropAll = kept.Count == 0;
          }
          if (dropAll || kept.Count != triangles.Length)
          {
            mesh.SetTriangles(dropAll || kept.Count < 3 ? new[] { 0, 0, 0 } : kept.ToArray(), submesh);
            changed = true;
          }
        }
        if (changed)
        {
          mesh.RecalculateBounds();
        }
      }
      AddWindowPanes(renderers);
      return true;
    }

    private static readonly Vector3[] WindowOutward =
    {
      new Vector3(0f, 0f, -1f),
      new Vector3(0f, 0f, 1f),
      new Vector3(0f, 0f, 1f),
      new Vector3(-1f, 0f, 0f),
      new Vector3(-1f, 0f, 0f),
      new Vector3(1f, 0f, 0f),
      new Vector3(1f, 0f, 0f),
    };

    private static Mesh _windowDisc;

    private static Mesh _windowRing;

    private static Mesh _doorArch;

    private static Mesh _doorFrame;

    private void AddWindowPanes(MeshRenderer[] renderers)
    {
      MeshRenderer lodge = null;
      int mostVertices = 0;
      for (int i = 0; i < renderers.Length; i++)
      {
        MeshFilter filter = renderers[i].GetComponent<MeshFilter>();
        if (filter == null || filter.sharedMesh == null)
        {
          continue;
        }
        if (filter.sharedMesh.vertexCount > mostVertices)
        {
          mostVertices = filter.sharedMesh.vertexCount;
          lodge = renderers[i];
        }
      }
      if (lodge == null || lodge.transform.Find("RetreatWindows") != null)
      {
        return;
      }
      Material glass = CreatePaneMaterial();
      if (glass == null)
      {
        return;
      }
      _paneMaterials.Add(glass);
      Transform root = new GameObject("RetreatWindows").transform;
      root.SetParent(lodge.transform, false);
      Mesh disc = WindowDisc();
      const float windowDiameter = 0.62f;
      for (int i = 0; i < WindowCenters.Length; i++)
      {
        GameObject pane = new GameObject("RetreatWindow");
        pane.transform.SetParent(root, false);
        pane.transform.localPosition = WindowCenters[i] + WindowOutward[i] * 0.01f;
        pane.transform.localRotation = Quaternion.LookRotation(WindowOutward[i], Vector3.up);
        pane.transform.localScale = new Vector3(windowDiameter, windowDiameter, 1f);
        pane.AddComponent<MeshFilter>().sharedMesh = disc;
        MeshRenderer renderer = pane.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = glass;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
      }
      GameObject door = new GameObject("RetreatDoor");
      door.transform.SetParent(root, false);
      door.transform.localPosition = new Vector3(1.50f, 0f, 0.05f);
      door.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, 0f, -1f), Vector3.up);
      door.AddComponent<MeshFilter>().sharedMesh = DoorArch();
      MeshRenderer doorRenderer = door.AddComponent<MeshRenderer>();
      doorRenderer.sharedMaterial = glass;
      doorRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
      Material wood = FindWoodMaterial(lodge);
      if (wood == null)
      {
        return;
      }
      uint light = lodge.GetShaderUserValue();
      if (light == 0)
      {
        light = 64;
      }
      Mesh ring = WindowRing();
      for (int i = 0; i < WindowCenters.Length; i++)
      {
        GameObject trim = new GameObject("RetreatWindowFrame");
        trim.transform.SetParent(root, false);
        trim.transform.localPosition = WindowCenters[i] + WindowOutward[i] * 0.09f;
        trim.transform.localRotation = Quaternion.LookRotation(WindowOutward[i], Vector3.up);
        trim.AddComponent<MeshFilter>().sharedMesh = ring;
        MeshRenderer trimRenderer = trim.AddComponent<MeshRenderer>();
        trimRenderer.sharedMaterial = wood;
        trimRenderer.shadowCastingMode = lodge.shadowCastingMode;
        trimRenderer.receiveShadows = lodge.receiveShadows;
        trimRenderer.SetShaderUserValue(light);
      }
      GameObject doorFrame = new GameObject("RetreatDoorFrame");
      doorFrame.transform.SetParent(root, false);
      doorFrame.transform.localPosition = new Vector3(1.50f, 0f, 0.04f);
      doorFrame.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, 0f, -1f), Vector3.up);
      doorFrame.AddComponent<MeshFilter>().sharedMesh = DoorFrame();
      MeshRenderer frameRenderer = doorFrame.AddComponent<MeshRenderer>();
      frameRenderer.sharedMaterial = wood;
      frameRenderer.shadowCastingMode = lodge.shadowCastingMode;
      frameRenderer.receiveShadows = lodge.receiveShadows;
      frameRenderer.SetShaderUserValue(light);
    }

    private readonly List<Material> _paneMaterials = new List<Material>();

    private static readonly Color PaneIdleTint = new Color(0.07f, 0.07f, 0.08f, 0.62f);

    private static readonly Color PaneWarmTint = new Color(0.92f, 0.12f, 0.05f, 0.72f);

    private Material CreatePaneMaterial()
    {
      string[] shaderNames = { "Sprites/Default", "UI/Default" };
      for (int i = 0; i < shaderNames.Length; i++)
      {
        Shader shader = Shader.Find(shaderNames[i]);
        if (shader == null)
        {
          continue;
        }
        // Drawn after the flame and fully covering it. The warm tint is the glass color, not the fire sprite.
        Material material = new Material(shader) { color = PaneIdleTint };
        material.renderQueue = 3100;
        return material;
      }
      return null;
    }

    private static Mesh WindowDisc()
    {
      if (_windowDisc != null)
      {
        return _windowDisc;
      }
      const int segments = 24;
      Vector3[] vertices = new Vector3[segments + 1];
      Color[] colors = new Color[segments + 1];
      vertices[0] = Vector3.zero;
      colors[0] = PaneGradient(0f, -0.5f, 0.5f, 0f);
      for (int i = 0; i < segments; i++)
      {
        float angle = i * Mathf.PI * 2f / segments;
        vertices[i + 1] = new Vector3(Mathf.Cos(angle) * 0.5f, Mathf.Sin(angle) * 0.5f, 0f);
        colors[i + 1] = PaneGradient(vertices[i + 1].y, -0.5f, 0.5f, vertices[i + 1].magnitude / 0.5f);
      }
      int[] triangles = new int[segments * 6];
      for (int i = 0; i < segments; i++)
      {
        int next = (i + 1) % segments;
        int offset = i * 6;
        triangles[offset] = 0;
        triangles[offset + 1] = 1 + i;
        triangles[offset + 2] = 1 + next;
        triangles[offset + 3] = 0;
        triangles[offset + 4] = 1 + next;
        triangles[offset + 5] = 1 + i;
      }
      _windowDisc = new Mesh { name = "RetreatWindowDisc" };
      _windowDisc.vertices = vertices;
      _windowDisc.colors = colors;
      _windowDisc.triangles = triangles;
      _windowDisc.RecalculateNormals();
      return _windowDisc;
    }

    private static Material FindWoodMaterial(MeshRenderer lodge)
    {
      Material[] materials = lodge.sharedMaterials;
      Material fallback = null;
      for (int i = 0; i < materials.Length; i++)
      {
        Material material = materials[i];
        if (material == null)
        {
          continue;
        }
        if (fallback == null)
        {
          fallback = material;
        }
        string name = material.name;
        if (name.Contains("BaseWood_Brown") && !name.Contains("Light"))
        {
          return material;
        }
      }
      return fallback;
    }

    // Outer ring. UVs sit on the same plank patch the corner posts use.
    private static Mesh WindowRing()
    {
      if (_windowRing != null)
      {
        return _windowRing;
      }
      const int segments = 24;
      const float inner = 0.24f;
      const float outer = 0.34f;
      Vector3[] vertices = new Vector3[segments * 2];
      Vector3[] normals = new Vector3[segments * 2];
      Vector2[] uv = new Vector2[segments * 2];
      Color[] colors = new Color[segments * 2];
      for (int i = 0; i < segments; i++)
      {
        float angle = i * Mathf.PI * 2f / segments;
        float cos = Mathf.Cos(angle);
        float sin = Mathf.Sin(angle);
        float along = 0.80f + Mathf.Repeat(angle / Mathf.PI, 1f) * 0.16f;
        vertices[i] = new Vector3(cos * inner, sin * inner, 0f);
        vertices[segments + i] = new Vector3(cos * outer, sin * outer, 0f);
        normals[i] = Vector3.forward;
        normals[segments + i] = Vector3.forward;
        uv[i] = new Vector2(0.177f, along);
        uv[segments + i] = new Vector2(0.192f, along);
        colors[i] = Color.white;
        colors[segments + i] = Color.white;
      }
      int[] triangles = new int[segments * 6];
      for (int i = 0; i < segments; i++)
      {
        int next = (i + 1) % segments;
        int offset = i * 6;
        triangles[offset] = i;
        triangles[offset + 1] = segments + i;
        triangles[offset + 2] = segments + next;
        triangles[offset + 3] = i;
        triangles[offset + 4] = segments + next;
        triangles[offset + 5] = next;
      }
      _windowRing = new Mesh { name = "RetreatWindowRing" };
      _windowRing.vertices = vertices;
      _windowRing.normals = normals;
      _windowRing.uv = uv;
      _windowRing.colors = colors;
      _windowRing.triangles = triangles;
      return _windowRing;
    }

    private static Mesh DoorFrame()
    {
      if (_doorFrame != null)
      {
        return _doorFrame;
      }
      const int segments = 8;
      const float depth = 0.08f;
      Vector3[] inner = ArchOutline(0.32f, 0.22f, 0.52f, segments);
      Vector3[] outer = ArchOutline(0.42f, 0.14f, 0.68f, segments);
      int count = inner.Length;
      Vector3[] vertices = new Vector3[count * 6];
      Vector3[] normals = new Vector3[count * 6];
      Vector2[] uv = new Vector2[count * 6];
      Color[] colors = new Color[count * 6];
      float length = 0f;
      for (int i = 1; i < count; i++)
      {
        length += Vector3.Distance(inner[i - 1], inner[i]);
      }
      float walked = 0f;
      for (int i = 0; i < count; i++)
      {
        if (i > 0)
        {
          walked += Vector3.Distance(inner[i - 1], inner[i]);
        }
        float along = 0.80f + Mathf.Repeat(walked / Mathf.Max(length, 0.001f) * 2f, 1f) * 0.16f;
        Vector3 frontInner = inner[i] + new Vector3(0f, 0f, depth);
        Vector3 frontOuter = outer[i] + new Vector3(0f, 0f, depth);
        int front = i;
        int sideOut = count * 2 + i;
        int sideIn = count * 4 + i;
        vertices[front] = frontInner;
        vertices[front + count] = frontOuter;
        normals[front] = Vector3.forward;
        normals[front + count] = Vector3.forward;
        vertices[sideOut] = outer[i];
        vertices[sideOut + count] = frontOuter;
        vertices[sideIn] = inner[i];
        vertices[sideIn + count] = frontInner;
        Vector3 outward = outer[i] - inner[i];
        outward.z = 0f;
        if (outward.sqrMagnitude > 0.0001f)
        {
          outward.Normalize();
        }
        normals[sideOut] = outward;
        normals[sideOut + count] = outward;
        normals[sideIn] = -outward;
        normals[sideIn + count] = -outward;
        uv[front] = new Vector2(0.177f, along);
        uv[front + count] = new Vector2(0.192f, along);
        uv[sideOut] = new Vector2(0.177f, along);
        uv[sideOut + count] = new Vector2(0.192f, along);
        uv[sideIn] = new Vector2(0.177f, along);
        uv[sideIn + count] = new Vector2(0.192f, along);
        colors[front] = Color.white;
        colors[front + count] = Color.white;
        colors[sideOut] = Color.white;
        colors[sideOut + count] = Color.white;
        colors[sideIn] = Color.white;
        colors[sideIn + count] = Color.white;
      }
      int[] triangles = new int[(count - 1) * 18];
      for (int i = 0; i < count - 1; i++)
      {
        int offset = i * 18;
        int frontInnerA = i;
        int frontOuterA = count + i;
        int frontInnerB = i + 1;
        int frontOuterB = count + i + 1;
        triangles[offset] = frontInnerA;
        triangles[offset + 1] = frontOuterA;
        triangles[offset + 2] = frontOuterB;
        triangles[offset + 3] = frontInnerA;
        triangles[offset + 4] = frontOuterB;
        triangles[offset + 5] = frontInnerB;
        int outerBackA = count * 2 + i;
        int outerFrontA = outerBackA + count;
        int outerBackB = outerBackA + 1;
        int outerFrontB = outerFrontA + 1;
        triangles[offset + 6] = outerBackA;
        triangles[offset + 7] = outerBackB;
        triangles[offset + 8] = outerFrontB;
        triangles[offset + 9] = outerBackA;
        triangles[offset + 10] = outerFrontB;
        triangles[offset + 11] = outerFrontA;
        int innerBackA = count * 4 + i;
        int innerFrontA = innerBackA + count;
        int innerBackB = innerBackA + 1;
        int innerFrontB = innerFrontA + 1;
        triangles[offset + 12] = innerBackA;
        triangles[offset + 13] = innerFrontB;
        triangles[offset + 14] = innerBackB;
        triangles[offset + 15] = innerBackA;
        triangles[offset + 16] = innerFrontA;
        triangles[offset + 17] = innerFrontB;
      }
      _doorFrame = new Mesh { name = "RetreatDoorFrame" };
      _doorFrame.vertices = vertices;
      _doorFrame.normals = normals;
      _doorFrame.uv = uv;
      _doorFrame.colors = colors;
      _doorFrame.triangles = triangles;
      return _doorFrame;
    }

    // Arch in the doorway, centered on x. Wide enough to fill the opening, short of the exterior wall.
    private static Mesh DoorArch()
    {
      if (_doorArch != null)
      {
        return _doorArch;
      }
      const float halfWidth = 0.37f;
      const float spring = 0.20f;
      const float rise = 0.62f;
      const int arcSegments = 8;
      int outline = arcSegments + 3;
      Vector3[] vertices = new Vector3[outline + 1];
      Color[] colors = new Color[outline + 1];
      vertices[0] = new Vector3(0f, spring * 0.5f, 0f);
      vertices[1] = new Vector3(halfWidth, 0f, 0f);
      for (int i = 0; i <= arcSegments; i++)
      {
        float angle = Mathf.PI * i / arcSegments;
        vertices[2 + i] = new Vector3(Mathf.Cos(angle) * halfWidth, spring + Mathf.Sin(angle) * rise, 0f);
      }
      vertices[outline] = new Vector3(-halfWidth, 0f, 0f);
      float crown = spring + rise;
      Vector2 glow = new Vector2(0f, crown * 0.28f);
      for (int i = 0; i < vertices.Length; i++)
      {
        float radial = Vector2.Distance(new Vector2(vertices[i].x, vertices[i].y), glow) / halfWidth;
        colors[i] = PaneGradient(vertices[i].y, 0f, crown, radial);
      }
      int[] triangles = new int[outline * 6];
      for (int i = 0; i < outline; i++)
      {
        int current = i + 1;
        int next = i == outline - 1 ? 1 : current + 1;
        int offset = i * 6;
        triangles[offset] = 0;
        triangles[offset + 1] = current;
        triangles[offset + 2] = next;
        triangles[offset + 3] = 0;
        triangles[offset + 4] = next;
        triangles[offset + 5] = current;
      }
      _doorArch = new Mesh { name = "RetreatDoorArch" };
      _doorArch.vertices = vertices;
      _doorArch.colors = colors;
      _doorArch.triangles = triangles;
      _doorArch.RecalculateNormals();
      return _doorArch;
    }

    // Set false to restore the plain white panes.
    private static readonly bool UseDoorwayGradient = true;

    // Brightness mask. The material color supplies the brown, or the firelight while a visit is in progress.
    private static Color PaneGradient(float y, float bottom, float top, float radial)
    {
      if (!UseDoorwayGradient)
      {
        return Color.white;
      }
      float height = Mathf.InverseLerp(bottom, top, y);
      float shade = Mathf.Clamp01(height * 0.55f + Mathf.Clamp01(radial) * 0.7f);
      float brightness = Mathf.Lerp(1f, 0.28f, shade);
      return new Color(brightness, brightness, brightness, 1f);
    }

    private static Vector3[] ArchOutline(float halfWidth, float spring, float rise, int segments)
    {
      Vector3[] points = new Vector3[segments + 3];
      points[0] = new Vector3(halfWidth, 0f, 0f);
      for (int i = 0; i <= segments; i++)
      {
        float angle = Mathf.PI * i / segments;
        points[1 + i] = new Vector3(Mathf.Cos(angle) * halfWidth, spring + Mathf.Sin(angle) * rise, 0f);
      }
      points[segments + 2] = new Vector3(-halfWidth, 0f, 0f);
      return points;
    }

    private static bool IsOpeningFill(Vector3 center)
    {
      if (center.x >= 1.18f && center.x <= 1.82f && center.y >= 0f && center.y <= 0.76f && center.z >= 0.05f && center.z <= 0.22f)
      {
        return true;
      }
      for (int i = 0; i < WindowCenters.Length; i++)
      {
        if ((center - WindowCenters[i]).sqrMagnitude < 0.22f * 0.22f)
        {
          return true;
        }
      }
      return false;
    }

    private void BoardWindows()
    {
      if (!EnsureFinishedModel())
      {
        return;
      }
      Transform existing = _finishedModel.Find("WindowBoards");
      if (existing != null)
      {
        existing.name = "WindowBoardsOld";
        Object.Destroy(existing.gameObject);
      }
      // Renderer[] renderers = _finishedModel.GetComponentsInChildren<Renderer>();
      // if (renderers.Length == 0)
      // {
      //   return;
      // }
      // Material material = BoardMaterial(renderers);
      // Transform boards = new GameObject("WindowBoards").transform;
      // boards.SetParent(_finishedModel, false);
      // const float diameter = 0.42f;
      // for (int i = 0; i < LodgeWindows.Length; i++)
      // {
      //   (Vector3 center, Vector3 outward) = LodgeWindows[i];
      //   AddBoardedWindow(boards, material, center + outward * 0.02f, outward, diameter);
      // }
    }

    private bool _woodFramesBound;

    private void BindWoodFrames()
    {
      if (_woodFramesBound || !EnsureFinishedModel())
      {
        return;
      }
      MeshRenderer[] renderers = _finishedModel.GetComponentsInChildren<MeshRenderer>(true);
      MeshRenderer lodge = null;
      int mostVertices = 0;
      for (int i = 0; i < renderers.Length; i++)
      {
        if (renderers[i].name.IndexOf("TidetailsWindows") >= 0)
        {
          continue;
        }
        MeshFilter filter = renderers[i].GetComponent<MeshFilter>();
        if (filter == null || filter.sharedMesh == null)
        {
          continue;
        }
        if (filter.sharedMesh.vertexCount > mostVertices)
        {
          mostVertices = filter.sharedMesh.vertexCount;
          lodge = renderers[i];
        }
      }
      if (lodge == null || lodge.transform.Find("RetreatWoodFrames") != null)
      {
        _woodFramesBound = lodge != null;
        return;
      }
      Material wood = FindWoodMaterial(lodge);
      if (wood == null)
      {
        return;
      }
      uint light = lodge.GetShaderUserValue();
      if (light == 0)
      {
        light = 64;
      }
      Transform root = new GameObject("RetreatWoodFrames").transform;
      root.SetParent(lodge.transform, false);
      Mesh ring = WindowRing();
      for (int i = 0; i < WindowCenters.Length; i++)
      {
        GameObject trim = new GameObject("RetreatWindowFrame");
        trim.transform.SetParent(root, false);
        trim.transform.localPosition = WindowCenters[i] + WindowOutward[i] * 0.09f;
        trim.transform.localRotation = Quaternion.LookRotation(WindowOutward[i], Vector3.up);
        trim.AddComponent<MeshFilter>().sharedMesh = ring;
        MeshRenderer trimRenderer = trim.AddComponent<MeshRenderer>();
        trimRenderer.sharedMaterial = wood;
        trimRenderer.shadowCastingMode = lodge.shadowCastingMode;
        trimRenderer.receiveShadows = lodge.receiveShadows;
        trimRenderer.SetShaderUserValue(light);
      }
      GameObject doorFrame = new GameObject("RetreatDoorFrame");
      doorFrame.transform.SetParent(root, false);
      doorFrame.transform.localPosition = new Vector3(1.50f, 0f, 0.04f);
      doorFrame.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, 0f, -1f), Vector3.up);
      doorFrame.AddComponent<MeshFilter>().sharedMesh = DoorFrame();
      MeshRenderer frameRenderer = doorFrame.AddComponent<MeshRenderer>();
      frameRenderer.sharedMaterial = wood;
      frameRenderer.shadowCastingMode = lodge.shadowCastingMode;
      frameRenderer.receiveShadows = lodge.receiveShadows;
      frameRenderer.SetShaderUserValue(light);
      _woodFramesBound = true;
    }

    private void BindGlassMaterial()
    {
      if (!EnsureFinishedModel())
      {
        return;
      }
      MeshRenderer[] renderers = _finishedModel.GetComponentsInChildren<MeshRenderer>(true);
      MeshRenderer lodge = null;
      int mostVertices = 0;
      for (int i = 0; i < renderers.Length; i++)
      {
        if (renderers[i].name.IndexOf("TidetailsWindows") >= 0)
        {
          continue;
        }
        MeshFilter filter = renderers[i].GetComponent<MeshFilter>();
        if (filter == null || filter.sharedMesh == null)
        {
          continue;
        }
        if (filter.sharedMesh.vertexCount > mostVertices)
        {
          mostVertices = filter.sharedMesh.vertexCount;
          lodge = renderers[i];
        }
      }
      uint light = lodge != null ? lodge.GetShaderUserValue() : 64u;
      if (light == 0)
      {
        light = 64;
      }
      Material wood = lodge != null ? FindWoodMaterial(lodge) : null;
      bool bindPanes = _paneMaterials.Count == 0;
      for (int i = 0; i < renderers.Length; i++)
      {
        MeshRenderer renderer = renderers[i];
        Material[] shared = renderer.sharedMaterials;
        bool isFrame = false;
        bool hasGlass = false;
        for (int m = 0; m < shared.Length; m++)
        {
          Material material = shared[m];
          if (material == null)
          {
            continue;
          }
          if (material.name.IndexOf("Tidetails.WindowFrame") >= 0)
          {
            isFrame = true;
          }
          if (material.name.IndexOf("Tidetails.WindowGlass") >= 0)
          {
            hasGlass = true;
          }
        }
        if (isFrame && wood != null)
        {
          Material[] mats = renderer.sharedMaterials;
          bool changed = false;
          for (int m = 0; m < mats.Length; m++)
          {
            if (mats[m] != null && mats[m].name.IndexOf("Tidetails.WindowFrame") >= 0)
            {
              mats[m] = wood;
              changed = true;
            }
          }
          if (changed)
          {
            renderer.sharedMaterials = mats;
          }
        }
        if (bindPanes && hasGlass)
        {
          Material[] instanced = renderer.materials;
          for (int m = 0; m < instanced.Length; m++)
          {
            if (instanced[m] != null && instanced[m].name.IndexOf("Tidetails.WindowGlass") >= 0)
            {
              instanced[m].color = PaneIdleTint;
              _paneMaterials.Add(instanced[m]);
            }
          }
        }
        if (isFrame)
        {
          renderer.SetShaderUserValue(light);
          if (lodge != null)
          {
            renderer.shadowCastingMode = lodge.shadowCastingMode;
            renderer.receiveShadows = lodge.receiveShadows;
          }
        }
      }
    }

    private void SetGlassColor(Color color)
    {
      for (int i = 0; i < _paneMaterials.Count; i++)
      {
        if (_paneMaterials[i] != null)
        {
          _paneMaterials[i].color = color;
        }
      }
    }

    private void UpdateInteriorLight()
    {
      bool occupied = _enterable != null && _enterable.NumberOfEnterersInside > 0;
      if (_fireToggles == null)
      {
        TemplateAttachments attachments = GetComponent<TemplateAttachments>();
        if (attachments == null)
        {
          return;
        }
        _fireToggles = new TemplateAttachmentVisibilityToggle[FireIds.Length];
        for (int i = 0; i < FireIds.Length; i++)
        {
          _fireToggles[i] = attachments.GetOrCreateAttachment(FireIds[i]).GetVisibilityToggle();
        }
        _fireShown = false;
      }
      if (_fireShown == occupied)
      {
        return;
      }
      _fireShown = occupied;
      SetGlassColor(occupied ? PaneWarmTint : PaneIdleTint);
      for (int i = 0; i < _fireToggles.Length; i++)
      {
        if (occupied)
        {
          _fireToggles[i].Show();
        }
        else
        {
          _fireToggles[i].Hide();
        }
      }
    }

    // private static Material BoardMaterial(Renderer[] renderers)
    // {
    //   Material source = null;
    //   for (int i = 0; i < renderers.Length; i++)
    //   {
    //     Material candidate = renderers[i].sharedMaterial;
    //     if (candidate == null)
    //     {
    //       continue;
    //     }
    //     string name = candidate.name.ToLowerInvariant();
    //     if (name.Contains("grass") || name.Contains("roof") || name.Contains("moss"))
    //     {
    //       continue;
    //     }
    //     source = candidate;
    //     if (name.Contains("wood") || name.Contains("plank") || name.Contains("log"))
    //     {
    //       break;
    //     }
    //   }
    //   if (source == null)
    //   {
    //     source = renderers[0].sharedMaterial;
    //   }
    //   Material material = new Material(source);
    //   Color color = new Color(0.32f, 0.2f, 0.11f, 1f);
    //   if (material.HasProperty("_BaseColor"))
    //   {
    //     material.SetColor("_BaseColor", color);
    //   }
    //   if (material.HasProperty("_Color"))
    //   {
    //     material.SetColor("_Color", color);
    //   }
    //   return material;
    // }
    //
    // private static void AddBoardedWindow(Transform parent, Material material, Vector3 center, Vector3 outward, float diameter)
    // {
    //   Quaternion face = Quaternion.LookRotation(outward, Vector3.up);
    //   float span = diameter * 1.15f;
    //   float slat = diameter * 0.22f;
    //   const float thick = 0.05f;
    //   Vector3 scale = new Vector3(span, slat, thick);
    //   for (int i = -1; i <= 1; i++)
    //   {
    //     AddPlank(parent, material, center + Vector3.up * (i * diameter * 0.28f), scale, face);
    //   }
    //   AddPlank(parent, material, center, scale, face * Quaternion.Euler(0f, 0f, 38f));
    // }
    //
    // private static void AddPlank(Transform parent, Material material, Vector3 localPosition, Vector3 localScale, Quaternion localRotation)
    // {
    //   GameObject plank = GameObject.CreatePrimitive(PrimitiveType.Cube);
    //   Object.Destroy(plank.GetComponent<Collider>());
    //   plank.name = "WindowBoard";
    //   Transform transform = plank.transform;
    //   transform.SetParent(parent, false);
    //   transform.localPosition = localPosition;
    //   transform.localRotation = localRotation;
    //   transform.localScale = localScale;
    //   plank.GetComponent<Renderer>().sharedMaterial = material;
    // }

    private bool EnsureFinishedModel()
    {
      if (_finishedModel != null)
      {
        return true;
      }
      BuildingModel buildingModel = GetComponent<BuildingModel>();
      if (buildingModel == null || buildingModel.FinishedModel == null)
      {
        return false;
      }
      _finishedModel = buildingModel.FinishedModel.transform;
      _modelBasePosition = _finishedModel.localPosition;
      return true;
    }

    private void StopShaking()
    {
      if (!_shaking || _finishedModel == null)
      {
        _shaking = false;
        return;
      }
      _finishedModel.localPosition = _modelBasePosition;
      _shaking = false;
    }

    private void ConsumeAll(string goodId)
    {
      int amount = Inventory.AmountInStock(goodId);
      if (amount > 0)
      {
        Inventory.TakeConsumed(new GoodAmount(goodId, amount));
      }
    }

    private bool IsFinishedAndOpen()
    {
      BlockObject blockObject = GetComponent<BlockObject>();
      return blockObject != null && blockObject.IsFinished;
    }
  }

  // Haulers take this during working hours, the same way they stock breeding pods.
  internal class RomanceRetreatStockBehavior : WorkplaceBehavior
  {
    public override Decision Decide(BehaviorAgent agent)
    {
      RomanceRetreat retreat = GetComponent<RomanceRetreat>();
      CarrierInventoryFinder finder = agent.GetComponent<CarrierInventoryFinder>();
      if (retreat != null && finder != null && retreat.TryRequestDelivery(finder))
      {
        return Decision.ReleaseNextTick();
      }
      return Decision.ReleaseNow();
    }
  }

  internal class RomanceRetreatHaulBehaviorProvider : BaseComponent, IAwakableComponent, IHaulBehaviorProvider
  {
    private readonly InventoryFillCalculator _inventoryFillCalculator;

    private RomanceRetreat _retreat;

    private BlockableObject _blockableObject;

    private RomanceRetreatStockBehavior _stockBehavior;

    public RomanceRetreatHaulBehaviorProvider(InventoryFillCalculator inventoryFillCalculator)
    {
      _inventoryFillCalculator = inventoryFillCalculator;
    }

    public void Awake()
    {
      _retreat = GetComponent<RomanceRetreat>();
      _blockableObject = GetComponent<BlockableObject>();
      _stockBehavior = GetComponent<RomanceRetreatStockBehavior>();
    }

    public void GetWeightedBehaviors(System.Collections.Generic.IList<WeightedBehavior> weightedBehaviors)
    {
      if (_retreat == null || _stockBehavior == null || _retreat.Inventory == null || _retreat.IsPaused)
      {
        return;
      }
      if (_blockableObject != null && !_blockableObject.IsUnblocked)
      {
        return;
      }
      float weight = 1f - _inventoryFillCalculator.GetInputFillPercentage(_retreat.Inventory);
      if (weight <= 0f)
      {
        return;
      }
      weightedBehaviors.Add(new WeightedBehavior(weight, _stockBehavior));
    }
  }
}
