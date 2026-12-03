using System;
using System.Collections.Generic;
using Timberborn.MapIndexSystem;
using Timberborn.Persistence;
using Timberborn.SingletonSystem;
using Timberborn.SoilContaminationSystem;
using Timberborn.TerrainSystem;
using Timberborn.TickSystem;
using Timberborn.WaterSystem;
using Timberborn.WorldPersistence;
using UnityEngine;

namespace Wetlands
{
  // Wetland dirt meshes keep the grass shader and cliff blend. Only their
  // color texture is swapped: marshy green and mud when wet, cracked dirt
  // when dry. Cattails hide under paths and buildings.
  public class WetlandService : ILoadableSingleton, IPostLoadableSingleton, IUnloadableSingleton, ITickableSingleton, IUpdatableSingleton, ISaveableSingleton
  {
    private static readonly Vector3Int[] Around =
    {
      new Vector3Int(0, 0, 0),
      new Vector3Int(1, 0, 0),
      new Vector3Int(-1, 0, 0),
      new Vector3Int(0, 1, 0),
      new Vector3Int(0, -1, 0),
      new Vector3Int(1, 1, 0),
      new Vector3Int(1, -1, 0),
      new Vector3Int(-1, 1, 0),
      new Vector3Int(-1, -1, 0)
    };

    private static readonly SingletonKey SingletonKey = new SingletonKey("Wetlands.Tiles");

    private static readonly ListKey<Vector3Int> TilesKey = new ListKey<Vector3Int>("Tiles");

    private static WetlandService _instance;

    // Skip wetland tint while the game builds the initial terrain mesh,
    // then spread UnsetField + mesh updates across frames after load.
    internal static bool DeferTint { get; private set; } = true;

    internal static void BeginTerrainMeshLoad()
    {
      DeferTint = true;
    }

    private readonly IThreadSafeWaterMap _threadSafeWaterMap;

    private readonly ITerrainService _terrainService;

    private readonly MapIndexService _mapIndexService;

    private readonly ISingletonLoader _singletonLoader;

    private readonly Vector3IntSerializer _vector3IntSerializer;

    private readonly WetlandCattailRenderer _cattailRenderer;

    private readonly ISoilContaminationService _soilContaminationService;

    private readonly HashSet<Vector3Int> _contaminatedTiles = new HashSet<Vector3Int>();

    // Water checks stay on the tick; mesh/cattail work is capped per rendered frame
    // so catch-up ticks cannot rebuild the whole marsh before Unity draws.
    private const int TilesUpdatedPerTick = 96;

    private const int MeshesUpdatedPerFrame = 8;

    private const int CattailsUpdatedPerFrame = 256;

    private const int FieldsUnsetPerFrame = 96;

    private readonly HashSet<Vector3Int> _tiles = new HashSet<Vector3Int>();

    private HashSet<Vector3Int> _wetCoordinates = new HashSet<Vector3Int>();

    public event Action<IReadOnlyCollection<Vector3Int>> WetnessChanged;

    private HashSet<int> _moisturizingIndex3D = new HashSet<int>();

    private HashSet<int> _moisturizingIndex2D = new HashSet<int>();

    private readonly List<List<Vector3Int>> _groups = new List<List<Vector3Int>>();

    private bool _groupsDirty = true;

    private bool _evaluationNeeded = true;

    private int _nextGroupIndex;

    private int _groupsToEvaluate;

    private bool _groupContactKnown;

    private bool _groupHasWater;

    private int _scanTileIndex;

    private int _applyTileIndex;

    private readonly Queue<Vector3Int> _pendingChunks = new Queue<Vector3Int>();

    private readonly HashSet<Vector3Int> _pendingChunkSet = new HashSet<Vector3Int>();

    private readonly Queue<Vector3Int> _pendingCattails = new Queue<Vector3Int>();

    private readonly HashSet<Vector3Int> _pendingCattailSet = new HashSet<Vector3Int>();

    private readonly List<Vector3Int> _cattailBatch = new List<Vector3Int>();

    private readonly Queue<Vector3Int> _pendingFields = new Queue<Vector3Int>();

    private int _lastEvalFrame = -1;

    private int _diagLogsRemaining = 20;

    public WetlandService(
      IThreadSafeWaterMap threadSafeWaterMap,
      ITerrainService terrainService,
      MapIndexService mapIndexService,
      ISingletonLoader singletonLoader,
      Vector3IntSerializer vector3IntSerializer,
      WetlandCattailRenderer cattailRenderer,
      ISoilContaminationService soilContaminationService)
    {
      _threadSafeWaterMap = threadSafeWaterMap;
      _terrainService = terrainService;
      _mapIndexService = mapIndexService;
      _singletonLoader = singletonLoader;
      _vector3IntSerializer = vector3IntSerializer;
      _cattailRenderer = cattailRenderer;
      _soilContaminationService = soilContaminationService;
      _instance = this;
    }

    public void Load()
    {
      _instance = this;
      _terrainService.TerrainHeightChanged += OnTerrainHeightChanged;
      if (!_singletonLoader.TryGetSingleton(SingletonKey, out IObjectLoader loader))
      {
        return;
      }
      foreach (Vector3Int coordinates in loader.Get(TilesKey, _vector3IntSerializer))
      {
        _tiles.Add(coordinates);
      }
    }

    public void PostLoad()
    {
      DeferTint = false;
      _groupsDirty = true;
      _evaluationNeeded = true;
      RebuildGroupsIfNeeded();
      List<Vector3Int> changed = new List<Vector3Int>();
      int guard = _tiles.Count + _groups.Count + 1;
      while (_evaluationNeeded && _groups.Count > 0 && guard-- > 0)
      {
        if (_nextGroupIndex >= _groups.Count)
        {
          _nextGroupIndex = 0;
        }
        AdvanceCurrentGroup(changed, int.MaxValue);
      }
      RefreshContamination();
      foreach (Vector3Int coordinates in _tiles)
      {
        _pendingFields.Enqueue(coordinates);
        QueueChunk(coordinates);
        QueueCattail(coordinates);
      }
    }

    public void Unload()
    {
      _terrainService.TerrainHeightChanged -= OnTerrainHeightChanged;
      if (_instance == this)
      {
        _instance = null;
      }
      _tiles.Clear();
      _wetCoordinates = new HashSet<Vector3Int>();
      _moisturizingIndex3D = new HashSet<int>();
      _moisturizingIndex2D = new HashSet<int>();
      _groups.Clear();
      _groupsDirty = true;
      _evaluationNeeded = false;
      _nextGroupIndex = 0;
      _groupsToEvaluate = 0;
      ResetGroupProgress();
      _pendingChunks.Clear();
      _pendingChunkSet.Clear();
      _pendingCattails.Clear();
      _pendingCattailSet.Clear();
      _cattailBatch.Clear();
      _pendingFields.Clear();
      _contaminatedTiles.Clear();
      _lastEvalFrame = -1;
      _diagLogsRemaining = 20;
      DeferTint = true;
      _cattailRenderer.Unload();
    }

    public void Save(ISingletonSaver singletonSaver)
    {
      singletonSaver.GetSingleton(SingletonKey).Set(TilesKey, _tiles, _vector3IntSerializer);
    }

    public void AddTile(Vector3Int coordinates)
    {
      _tiles.Add(coordinates);
      if (TileIsContaminated(coordinates))
      {
        _contaminatedTiles.Add(coordinates);
      }
      UnsetField(coordinates);
      TerrainMeshInvalidator.Invalidate(new[] { coordinates });
      _cattailRenderer.RefreshTiles(new[] { coordinates });
      _groupsDirty = true;
      _evaluationNeeded = true;
    }

    public bool HasTileAt(Vector3Int coordinates)
    {
      return _tiles.Contains(coordinates)
        || _tiles.Contains(coordinates + Vector3Int.back);
    }

    public bool IsWetAt(Vector3Int coordinates)
    {
      return _wetCoordinates.Contains(coordinates)
        || _wetCoordinates.Contains(coordinates + Vector3Int.forward)
        || _wetCoordinates.Contains(coordinates + Vector3Int.back);
    }

    internal static bool HasTileAtIndex(Vector3Int coordinates)
    {
      return _instance != null && _instance.HasTileAt(coordinates);
    }

    public static bool IsWetAtIndex(Vector3Int coordinates)
    {
      return _instance != null && _instance.IsWetAt(coordinates);
    }

    internal static bool IsContaminatedAtIndex(Vector3Int coordinates)
    {
      return _instance != null && _instance.TileIsContaminated(coordinates);
    }

    internal static bool CoversWetland(Vector3Int coordinates)
    {
      return HasTileAtIndex(coordinates)
        || HasTileAtIndex(coordinates + new Vector3Int(1, 0, 0))
        || HasTileAtIndex(coordinates + new Vector3Int(0, 1, 0))
        || HasTileAtIndex(coordinates + new Vector3Int(1, 1, 0));
    }

    internal static bool IsMoisturizingIndex3D(int index3D)
    {
      HashSet<int> set = _instance?._moisturizingIndex3D;
      return set != null && set.Contains(index3D);
    }

    internal static bool IsMoisturizingIndex2D(int index2D)
    {
      HashSet<int> set = _instance?._moisturizingIndex2D;
      return set != null && set.Contains(index2D);
    }

    public void Tick()
    {
      float started = Time.realtimeSinceStartup;
      if (_tiles.Count == 0)
      {
        if (_wetCoordinates.Count > 0)
        {
          _wetCoordinates.Clear();
          _moisturizingIndex3D.Clear();
          _moisturizingIndex2D.Clear();
        }
        _groups.Clear();
        _groupsDirty = false;
        _evaluationNeeded = false;
        ResetGroupProgress();
        return;
      }
      if (Time.frameCount == _lastEvalFrame)
      {
        return;
      }
      _lastEvalFrame = Time.frameCount;
      RefreshContamination();
      bool rebuilt = _groupsDirty;
      RebuildGroupsIfNeeded();
      if (_threadSafeWaterMap.AnyColumnChanged)
      {
        _evaluationNeeded = true;
        if (_groupsToEvaluate <= 0)
        {
          _groupsToEvaluate = _groups.Count;
        }
      }
      int changedCount = 0;
      if (_evaluationNeeded && _groups.Count > 0)
      {
        List<Vector3Int> changed = new List<Vector3Int>();
        int budget = TilesUpdatedPerTick;
        while (budget > 0 && _evaluationNeeded && _groups.Count > 0)
        {
          if (_nextGroupIndex >= _groups.Count)
          {
            _nextGroupIndex = 0;
          }
          budget -= AdvanceCurrentGroup(changed, budget);
          if (!_evaluationNeeded)
          {
            break;
          }
        }
        changedCount = changed.Count;
        if (changed.Count > 0)
        {
          WetnessChanged?.Invoke(changed);
          for (int i = 0; i < changed.Count; i++)
          {
            QueueChunk(changed[i]);
            QueueCattail(changed[i]);
          }
        }
      }
      LogDiag("Tick", started, "tiles=" + _tiles.Count
        + " groups=" + _groups.Count
        + " rebuilt=" + rebuilt
        + " eval=" + _evaluationNeeded
        + " changed=" + changedCount
        + " pendingChunks=" + _pendingChunks.Count
        + " pendingFields=" + _pendingFields.Count
        + " waterDirty=" + _threadSafeWaterMap.AnyColumnChanged);
    }

    public void UpdateSingleton()
    {
      if (_pendingFields.Count == 0 && _pendingChunks.Count == 0 && _pendingCattails.Count == 0 && _diagLogsRemaining <= 0)
      {
        return;
      }
      float started = Time.realtimeSinceStartup;
      int fieldsBefore = _pendingFields.Count;
      int chunksBefore = _pendingChunks.Count;
      int fields = FieldsUnsetPerFrame;
      while (fields > 0 && _pendingFields.Count > 0)
      {
        UnsetField(_pendingFields.Dequeue());
        fields--;
      }
      float afterFields = Time.realtimeSinceStartup;
      if (_pendingChunks.Count > 0)
      {
        int meshBudget = MeshesUpdatedPerFrame;
        while (meshBudget > 0 && _pendingChunks.Count > 0)
        {
          Vector3Int chunk = _pendingChunks.Dequeue();
          _pendingChunkSet.Remove(chunk);
          TerrainMeshInvalidator.InvalidateChunks(new[] { chunk });
          meshBudget--;
        }
      }
      float afterMesh = Time.realtimeSinceStartup;
      int cattails = 0;
      if (_pendingCattails.Count > 0)
      {
        _cattailBatch.Clear();
        while (_cattailBatch.Count < CattailsUpdatedPerFrame && _pendingCattails.Count > 0)
        {
          Vector3Int coordinates = _pendingCattails.Dequeue();
          _pendingCattailSet.Remove(coordinates);
          _cattailBatch.Add(coordinates);
        }
        cattails = _cattailBatch.Count;
        _cattailRenderer.RefreshTiles(_cattailBatch);
      }
      LogDiag("Update", started, "unset=" + (fieldsBefore - _pendingFields.Count)
        + " unsetMs=" + ((afterFields - started) * 1000f).ToString("0.0")
        + " mesh=" + (chunksBefore - _pendingChunks.Count)
        + " meshMs=" + ((afterMesh - afterFields) * 1000f).ToString("0.0")
        + " cattails=" + cattails
        + " pendingFields=" + _pendingFields.Count
        + " pendingChunks=" + _pendingChunks.Count);
    }

    private void LogDiag(string label, float started, string extra)
    {
      float ms = (Time.realtimeSinceStartup - started) * 1000f;
      if (_diagLogsRemaining <= 0 && ms < 16f)
      {
        return;
      }
      if (_diagLogsRemaining > 0)
      {
        _diagLogsRemaining--;
      }
      Debug.Log("[Wetlands] " + label + " " + ms.ToString("0.0") + "ms " + extra);
    }

    private void QueueChunk(Vector3Int coordinates)
    {
      Vector3Int chunk = WorldTiling.CoordinatesToTileIndex3D(coordinates);
      if (_pendingChunkSet.Add(chunk))
      {
        _pendingChunks.Enqueue(chunk);
      }
      Vector3Int above = WorldTiling.CoordinatesToTileIndex3D(coordinates + Vector3Int.forward);
      if (_pendingChunkSet.Add(above))
      {
        _pendingChunks.Enqueue(above);
      }
    }

    private void QueueCattail(Vector3Int coordinates)
    {
      if (_pendingCattailSet.Add(coordinates))
      {
        _pendingCattails.Enqueue(coordinates);
      }
    }

    private void RebuildGroupsIfNeeded()
    {
      if (!_groupsDirty)
      {
        return;
      }
      _groups.Clear();
      HashSet<Vector3Int> visited = new HashSet<Vector3Int>();
      foreach (Vector3Int start in _tiles)
      {
        if (!visited.Add(start))
        {
          continue;
        }
        _groups.Add(CollectGroup(start, visited));
      }
      _groupsDirty = false;
      _evaluationNeeded = true;
      _nextGroupIndex = 0;
      _groupsToEvaluate = _groups.Count;
      ResetGroupProgress();
    }

    private void ResetGroupProgress()
    {
      _groupContactKnown = false;
      _groupHasWater = false;
      _scanTileIndex = 0;
      _applyTileIndex = 0;
    }

    private int AdvanceCurrentGroup(List<Vector3Int> changed, int budget)
    {
      List<Vector3Int> group = _groups[_nextGroupIndex];
      int used = 0;
      if (!_groupContactKnown)
      {
        while (_scanTileIndex < group.Count && used < budget)
        {
          if (TileHasWaterContact(group[_scanTileIndex]))
          {
            _groupHasWater = true;
            _groupContactKnown = true;
            _applyTileIndex = 0;
            used++;
            break;
          }
          _scanTileIndex++;
          used++;
        }
        if (!_groupContactKnown && _scanTileIndex >= group.Count)
        {
          _groupHasWater = false;
          _groupContactKnown = true;
          _applyTileIndex = 0;
        }
        if (!_groupContactKnown)
        {
          return Math.Max(used, 1);
        }
      }
      while (_applyTileIndex < group.Count && used < budget)
      {
        if (SetTileWet(group[_applyTileIndex], _groupHasWater))
        {
          changed.Add(group[_applyTileIndex]);
        }
        _applyTileIndex++;
        used++;
      }
      if (_applyTileIndex >= group.Count)
      {
        _nextGroupIndex++;
        _groupsToEvaluate--;
        ResetGroupProgress();
        if (_groupsToEvaluate <= 0)
        {
          _evaluationNeeded = false;
          _groupsToEvaluate = 0;
        }
      }
      return Math.Max(used, 1);
    }

    private bool TileHasWaterContact(Vector3Int coordinates)
    {
      if (CellHasWaterNearby(coordinates))
      {
        return true;
      }
      for (int n = 0; n < Around.Length; n++)
      {
        Vector3Int neighbor = coordinates + Around[n];
        if (_tiles.Contains(neighbor))
        {
          continue;
        }
        if (ColumnHasWater(neighbor))
        {
          return true;
        }
      }
      return false;
    }

    private bool SetTileWet(Vector3Int coordinates, bool wet)
    {
      if (wet)
      {
        if (!_wetCoordinates.Add(coordinates))
        {
          return false;
        }
        _moisturizingIndex3D.Add(_mapIndexService.CoordinatesToIndex3D(coordinates));
        _moisturizingIndex3D.Add(_mapIndexService.CoordinatesToIndex3D(coordinates + Vector3Int.forward));
        _moisturizingIndex2D.Add(_mapIndexService.CellToIndex(new Vector2Int(coordinates.x, coordinates.y)));
        return true;
      }
      if (!_wetCoordinates.Remove(coordinates))
      {
        return false;
      }
      _moisturizingIndex3D.Remove(_mapIndexService.CoordinatesToIndex3D(coordinates));
      _moisturizingIndex3D.Remove(_mapIndexService.CoordinatesToIndex3D(coordinates + Vector3Int.forward));
      _moisturizingIndex2D.Remove(_mapIndexService.CellToIndex(new Vector2Int(coordinates.x, coordinates.y)));
      return true;
    }

    private List<Vector3Int> CollectGroup(Vector3Int start, HashSet<Vector3Int> visited)
    {
      List<Vector3Int> group = new List<Vector3Int> { start };
      Queue<Vector3Int> queue = new Queue<Vector3Int>();
      queue.Enqueue(start);
      while (queue.Count > 0)
      {
        Vector3Int current = queue.Dequeue();
        for (int n = 1; n <= 4; n++)
        {
          Vector3Int neighbor = current + Around[n];
          if (_tiles.Contains(neighbor) && visited.Add(neighbor))
          {
            group.Add(neighbor);
            queue.Enqueue(neighbor);
          }
        }
      }
      return group;
    }

    private bool TileIsContaminated(Vector3Int coordinates)
    {
      return _soilContaminationService.SoilIsContaminated(coordinates)
        || _soilContaminationService.SoilIsContaminated(coordinates + Vector3Int.forward)
        || _soilContaminationService.SoilIsContaminated(coordinates + Vector3Int.back);
    }

    private void RefreshContamination()
    {
      foreach (Vector3Int coordinates in _tiles)
      {
        bool contaminated = TileIsContaminated(coordinates);
        if (contaminated == _contaminatedTiles.Contains(coordinates))
        {
          continue;
        }
        if (contaminated)
        {
          _contaminatedTiles.Add(coordinates);
        }
        else
        {
          _contaminatedTiles.Remove(coordinates);
        }
        QueueChunk(coordinates);
        QueueCattail(coordinates);
      }
    }

    private void UnsetField(Vector3Int coordinates)
    {
      UnsetFieldIfValid(coordinates);
      UnsetFieldIfValid(coordinates + Vector3Int.forward);
    }

    private void UnsetFieldIfValid(Vector3Int coordinates)
    {
      if (_terrainService.Contains(coordinates))
      {
        _terrainService.UnsetField(coordinates);
      }
    }

    private bool CellHasWaterNearby(Vector3Int coordinates)
    {
      return ColumnHasWater(coordinates);
    }

    private bool ColumnHasWater(Vector3Int coordinates)
    {
      Vector2Int cell = new Vector2Int(coordinates.x, coordinates.y);
      if (!_terrainService.Contains(cell) || !_threadSafeWaterMap.IsWaterOnAnyHeight(cell))
      {
        return false;
      }
      Vector3Int sample = new Vector3Int(cell.x, cell.y, coordinates.z);
      if (HasUncontaminatedWater(sample)
          || HasUncontaminatedWater(sample + Vector3Int.forward)
          || HasUncontaminatedWater(sample + Vector3Int.back))
      {
        return true;
      }
      int height = _threadSafeWaterMap.CeiledWaterHeight(new Vector3Int(cell.x, cell.y, 0));
      if (height <= 0)
      {
        return false;
      }
      return _threadSafeWaterMap.ColumnContamination(new Vector3Int(cell.x, cell.y, Math.Max(0, height - 1))) < 1f;
    }

    private bool HasUncontaminatedWater(Vector3Int coordinates)
    {
      return _threadSafeWaterMap.WaterDepth(coordinates) > 0f
        && _threadSafeWaterMap.ColumnContamination(coordinates) < 1f;
    }

    private void OnTerrainHeightChanged(object sender, TerrainHeightChangeEventArgs args)
    {
      TerrainHeightChange change = args.Change;
      if (change.SetTerrain)
      {
        return;
      }
      List<Vector3Int> removed = null;
      for (int z = change.From; z <= change.To; z++)
      {
        Vector3Int coordinates = new Vector3Int(change.Coordinates.x, change.Coordinates.y, z);
        if (_tiles.Remove(coordinates))
        {
          SetTileWet(coordinates, false);
          _contaminatedTiles.Remove(coordinates);
          UnsetField(coordinates);
          TerrainMeshInvalidator.Invalidate(new[] { coordinates });
          if (removed == null)
          {
            removed = new List<Vector3Int>();
          }
          removed.Add(coordinates);
        }
      }
      if (removed == null)
      {
        return;
      }
      _cattailRenderer.RemoveTiles(removed);
      _groupsDirty = true;
      _evaluationNeeded = true;
    }
  }
}
