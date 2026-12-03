using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Timberborn.TerrainSystem;
using UnityEngine;

namespace Wetlands
{
  internal static class TerrainMeshInvalidator
  {
    private static Action<Vector3Int> _updateTile;

    private static int _errorsLogged;

    public static void Capture(object manager)
    {
      MethodInfo method = AccessTools.Method(manager.GetType(), "UpdateTile");
      if (method == null)
      {
        _updateTile = null;
        return;
      }
      _updateTile = AccessTools.MethodDelegate<Action<Vector3Int>>(method, manager);
    }

    public static void Invalidate(IEnumerable<Vector3Int> cells)
    {
      if (_updateTile == null || cells == null)
      {
        return;
      }
      HashSet<Vector3Int> chunks = new HashSet<Vector3Int>();
      foreach (Vector3Int cell in cells)
      {
        AddCoveringPieces(chunks, cell);
      }
      InvalidateChunks(chunks);
    }

    private static void AddCoveringPieces(HashSet<Vector3Int> chunks, Vector3Int cell)
    {
      AddChunk(chunks, cell);
      AddChunk(chunks, cell + new Vector3Int(-1, 0, 0));
      AddChunk(chunks, cell + new Vector3Int(0, -1, 0));
      AddChunk(chunks, cell + new Vector3Int(-1, -1, 0));
    }

    private static void AddChunk(HashSet<Vector3Int> chunks, Vector3Int cell)
    {
      chunks.Add(WorldTiling.CoordinatesToTileIndex3D(cell));
      chunks.Add(WorldTiling.CoordinatesToTileIndex3D(cell + Vector3Int.forward));
    }

    public static void InvalidateChunks(IEnumerable<Vector3Int> chunks)
    {
      if (_updateTile == null || chunks == null)
      {
        return;
      }
      foreach (Vector3Int tile in chunks)
      {
        try
        {
          _updateTile(tile);
        }
        catch (Exception exception)
        {
          if (_errorsLogged < 3)
          {
            _errorsLogged++;
            Debug.LogWarning("[Wetlands] terrain rebuild failed: " + exception);
          }
        }
      }
    }
  }
}
