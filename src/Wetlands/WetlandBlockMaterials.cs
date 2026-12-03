using System;
using System.Collections.Generic;
using Timberborn.Common;
using Timberborn.PrefabOptimization;
using UnityEngine;

namespace Wetlands
{
  internal static class WetlandBlockMaterials
  {
    private static readonly Color WetDark = new Color(0.05f, 0.16f, 0.04f, 1f);

    private static readonly Color WetGrass = new Color(0.16f, 0.38f, 0.08f, 1f);

    private static readonly Color DryCrack = new Color(0.32f, 0.20f, 0.10f, 1f);

    private static readonly Color DryDirt = new Color(0.62f, 0.48f, 0.28f, 1f);

    private static readonly Color ContamDark = new Color(0.28f, 0.06f, 0.03f, 1f);

    private static readonly Color ContamLight = new Color(0.78f, 0.22f, 0.08f, 1f);

    private static readonly string[] AlbedoProperties =
    {
      "_BaseAlbedoTex", "_SplatAlbedoTex", "_DetailAlbedoTex"
    };

    private const int RecolorSize = 512;

    private readonly struct TintKey
    {
      public TintKey(Material material, bool wet, int step)
      {
        Material = material;
        Wet = wet;
        Step = step;
      }

      public Material Material { get; }

      public bool Wet { get; }

      public int Step { get; }
    }

    private static readonly Dictionary<TintKey, Material> _tinted = new Dictionary<TintKey, Material>();

    private static readonly Dictionary<int, Texture2D> _recolored = new Dictionary<int, Texture2D>();

    private static IntermediateMesh _mutated;

    private static int _savedVertexCount;

    private static Vector3[] _savedVertices;

    private static Vector3[] _savedNormals;

    private static Vector4[] _savedTangents;

    private static Color32[] _savedColors;

    private static Vector4[] _savedUV0;

    private static Vector4[] _savedUV1;

    private static Vector4[] _savedUV2;

    private static (NullableKey<Material>, int[])[] _savedSubmeshes;

    public static void ApplyInPlace(IntermediateMesh mesh, Vector3Int coordinates)
    {
      Restore();
      if (mesh == null)
      {
        return;
      }
      IntermediateMesh tinted = Apply(mesh, coordinates);
      if (tinted == mesh)
      {
        return;
      }
      _mutated = mesh;
      _savedVertexCount = mesh.VertexCount;
      _savedVertices = mesh.Vertices;
      _savedNormals = mesh.Normals;
      _savedTangents = mesh.Tangents;
      _savedColors = mesh.Colors;
      _savedUV0 = mesh.UV0;
      _savedUV1 = mesh.UV1;
      _savedUV2 = mesh.UV2;
      _savedSubmeshes = mesh.Submeshes;
      WriteOnto(mesh, tinted);
    }

    public static void Restore()
    {
      if (_mutated == null)
      {
        return;
      }
      _mutated.VertexCount = _savedVertexCount;
      _mutated.Vertices = _savedVertices;
      _mutated.Normals = _savedNormals;
      _mutated.Tangents = _savedTangents;
      _mutated.Colors = _savedColors;
      _mutated.UV0 = _savedUV0;
      _mutated.UV1 = _savedUV1;
      _mutated.UV2 = _savedUV2;
      _mutated.Submeshes = _savedSubmeshes;
      _mutated = null;
    }

    private static void WriteOnto(IntermediateMesh target, IntermediateMesh source)
    {
      target.VertexCount = source.VertexCount;
      target.Vertices = source.Vertices;
      target.Normals = source.Normals;
      target.Tangents = source.Tangents;
      target.Colors = source.Colors;
      target.UV0 = source.UV0;
      target.UV1 = source.UV1;
      target.UV2 = source.UV2;
      target.Submeshes = source.Submeshes;
    }

    public static IntermediateMesh Apply(IntermediateMesh source, Vector3Int coordinates)
    {
      if (source?.Submeshes == null || source.Vertices == null)
      {
        return source;
      }
      Vector3Int[] tiles =
      {
        coordinates,
        coordinates + new Vector3Int(1, 0, 0),
        coordinates + new Vector3Int(0, 1, 0),
        coordinates + new Vector3Int(1, 1, 0)
      };
      bool[] wetland = new bool[4];
      bool[] wet = new bool[4];
      bool[] contaminated = new bool[4];
      int wetlandCount = 0;
      bool anyWet = false;
      bool anyDry = false;
      bool anyContaminated = false;
      bool anyClean = false;
      for (int i = 0; i < 4; i++)
      {
        wetland[i] = WetlandService.HasTileAtIndex(tiles[i]);
        if (!wetland[i])
        {
          continue;
        }
        wetlandCount++;
        wet[i] = WetlandService.IsWetAtIndex(tiles[i]);
        contaminated[i] = WetlandService.IsContaminatedAtIndex(tiles[i]);
        if (wet[i])
        {
          anyWet = true;
        }
        else
        {
          anyDry = true;
        }
        if (contaminated[i])
        {
          anyContaminated = true;
        }
        else
        {
          anyClean = true;
        }
      }
      if (wetlandCount == 0)
      {
        return source;
      }
      if (wetlandCount == 4 && !(anyWet && anyDry) && !(anyContaminated && anyClean))
      {
        return TintWhole(source, anyWet, anyContaminated);
      }
      return ClipQuarters(source, wetland, wet, contaminated);
    }

    private static IntermediateMesh TintWhole(IntermediateMesh source, bool wet, bool contaminated)
    {
      (NullableKey<Material>, int[])[] submeshes = source.Submeshes;
      List<(NullableKey<Material>, int[])> tinted = new List<(NullableKey<Material>, int[])>(submeshes.Length + 1);
      for (int i = 0; i < submeshes.Length; i++)
      {
        Material original = submeshes[i].Item1.Key;
        int[] indices = submeshes[i].Item2;
        Material tintedMaterial = original == null ? null : Tinted(original, wet, contaminated);
        tinted.Add((new NullableKey<Material>(tintedMaterial), indices));
        AddPad(tinted, tintedMaterial, indices);
      }
      return Copy(source.Vertices, source.Normals, source.Tangents, source.Colors, source.UV0, source.UV1, source.UV2, tinted.ToArray(), source.VertexCount);
    }

    private static IntermediateMesh ClipQuarters(IntermediateMesh source, bool[] wetland, bool[] wet, bool[] contaminated)
    {
      MeshBuild build = new MeshBuild(source);
      List<(NullableKey<Material>, int[])> next = new List<(NullableKey<Material>, int[])>();
      (NullableKey<Material>, int[])[] submeshes = source.Submeshes;
      for (int s = 0; s < submeshes.Length; s++)
      {
        Material original = submeshes[s].Item1.Key;
        int[] triangles = submeshes[s].Item2;
        if (triangles == null || triangles.Length < 3)
        {
          next.Add(submeshes[s]);
          continue;
        }
        List<int> grass = new List<int>();
        List<int> wetTris = new List<int>();
        List<int> dryTris = new List<int>();
        List<int> contaminatedTris = new List<int>();
        for (int t = 0; t < triangles.Length; t += 3)
        {
          SplitAxis(build, triangles[t], triangles[t + 1], triangles[t + 2], true, (a, b, c) =>
          {
            SplitAxis(build, a, b, c, false, (ia, ib, ic) =>
            {
              Vector3 center = (build.Vertices[ia] + build.Vertices[ib] + build.Vertices[ic]) / 3f;
              int quarter = (center.x >= 0f ? 1 : 0) | (center.z >= 0f ? 2 : 0);
              if (!wetland[quarter])
              {
                grass.Add(ia);
                grass.Add(ib);
                grass.Add(ic);
                return;
              }
              List<int> dest = contaminated[quarter] ? contaminatedTris : wet[quarter] ? wetTris : dryTris;
              dest.Add(ia);
              dest.Add(ib);
              dest.Add(ic);
            });
          });
        }
        if (grass.Count >= 3)
        {
          next.Add((submeshes[s].Item1, grass.ToArray()));
        }
        if (wetTris.Count >= 3 && original != null)
        {
          Material wetMaterial = Tinted(original, true, false);
          next.Add((new NullableKey<Material>(wetMaterial), wetTris.ToArray()));
          AddPad(next, wetMaterial, wetTris);
        }
        if (contaminatedTris.Count >= 3 && original != null)
        {
          Material contaminatedMaterial = Tinted(original, false, true);
          next.Add((new NullableKey<Material>(contaminatedMaterial), contaminatedTris.ToArray()));
          AddPad(next, contaminatedMaterial, contaminatedTris);
        }
        if (dryTris.Count >= 3 && original != null)
        {
          Material dry = Tinted(original, false, false);
          next.Add((new NullableKey<Material>(dry), dryTris.ToArray()));
          AddPad(next, dry, dryTris);
        }
      }
      build.Finish();
      return Copy(
        build.Vertices.ToArray(),
        OrNull(build.Normals),
        OrNull(build.Tangents),
        OrNull(build.Colors),
        OrNull(build.UV0),
        build.UV1,
        build.UV2,
        next.ToArray(),
        build.Vertices.Count);
    }

    private static readonly Dictionary<Material, Material> _pads = new Dictionary<Material, Material>();

    private static void AddPad(List<(NullableKey<Material>, int[])> submeshes, Material tinted, IReadOnlyList<int> indices)
    {
      if (tinted == null || indices == null || indices.Count < 3)
      {
        return;
      }
      if (!_pads.TryGetValue(tinted, out Material pad))
      {
        pad = new Material(tinted)
        {
          name = tinted.name + ".pad"
        };
        _pads[tinted] = pad;
      }
      submeshes.Add((new NullableKey<Material>(pad), new[] { indices[0], indices[1], indices[2] }));
    }

    private static T[] OrNull<T>(List<T> values)
    {
      return values == null || values.Count == 0 ? null : values.ToArray();
    }

    private static void SplitAxis(MeshBuild build, int a, int b, int c, bool splitX, Action<int, int, int> emit)
    {
      float fa = Axis(build, a, splitX);
      float fb = Axis(build, b, splitX);
      float fc = Axis(build, c, splitX);
      bool pa = fa >= 0f;
      bool pb = fb >= 0f;
      bool pc = fc >= 0f;
      if (pa == pb && pb == pc)
      {
        emit(a, b, c);
        return;
      }
      if (pb == pc)
      {
        SplitOne(build, a, b, c, splitX, emit);
        return;
      }
      if (pa == pc)
      {
        SplitOne(build, b, c, a, splitX, emit);
        return;
      }
      SplitOne(build, c, a, b, splitX, emit);
    }

    private static void SplitOne(MeshBuild build, int unique, int p, int q, bool splitX, Action<int, int, int> emit)
    {
      int up = build.Intersect(unique, p, splitX);
      int uq = build.Intersect(unique, q, splitX);
      emit(unique, up, uq);
      emit(up, p, q);
      emit(uq, up, q);
    }

    private static float Axis(MeshBuild build, int index, bool splitX)
    {
      Vector3 vertex = build.Vertices[index];
      return splitX ? vertex.x : vertex.z;
    }

    private static IntermediateMesh Copy(
      Vector3[] vertices,
      Vector3[] normals,
      Vector4[] tangents,
      Color32[] colors,
      Vector4[] uv0,
      Vector4[] uv1,
      Vector4[] uv2,
      (NullableKey<Material>, int[])[] submeshes,
      int vertexCount)
    {
      return new IntermediateMesh
      {
        VertexCount = vertexCount,
        Vertices = vertices,
        Normals = normals,
        Tangents = tangents,
        Colors = colors,
        UV0 = uv0,
        UV1 = uv1,
        UV2 = uv2,
        Submeshes = submeshes
      };
    }

    private static Material Tinted(Material original, bool wet, bool contaminated)
    {
      TintKey key = new TintKey(original, wet, contaminated ? 1 : 0);
      if (_tinted.TryGetValue(key, out Material existing))
      {
        return existing;
      }
      Material clone = new Material(original)
      {
        name = contaminated ? "Wetlands.Contaminated" : wet ? "Wetlands.WetDirt" : "Wetlands.DryDirt"
      };
      Color dark = contaminated ? ContamDark : wet ? WetDark : DryCrack;
      Color light = contaminated ? ContamLight : wet ? WetGrass : DryDirt;
      if (clone.HasProperty("_SplatAlbedoColor"))
      {
        clone.SetColor("_SplatAlbedoColor", Color.white);
      }
      foreach (string property in AlbedoProperties)
      {
        if (!original.HasProperty(property))
        {
          continue;
        }
        Texture source = original.GetTexture(property);
        if (source == null || source.width < 8 || source.height < 8)
        {
          continue;
        }
        clone.SetTexture(property, Recolor(source, contaminated ? "c" : wet ? "w" : "d", dark, light));
      }
      _tinted[key] = clone;
      return clone;
    }

    private static Texture2D Recolor(Texture source, string variant, Color dark, Color light)
    {
      int cacheKey = (source.name + source.width + "x" + source.height + variant).GetHashCode();
      if (_recolored.TryGetValue(cacheKey, out Texture2D cached))
      {
        return cached;
      }
      int size = Mathf.Min(RecolorSize, Mathf.Max(source.width, source.height));
      RenderTexture rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
      Graphics.Blit(source, rt);
      RenderTexture previous = RenderTexture.active;
      RenderTexture.active = rt;
      Texture2D readable = new Texture2D(size, size, TextureFormat.RGBA32, false);
      readable.ReadPixels(new Rect(0f, 0f, size, size), 0, 0);
      readable.Apply(false, false);
      RenderTexture.active = previous;
      RenderTexture.ReleaseTemporary(rt);
      Color[] pixels = readable.GetPixels();
      float min = 1f;
      float max = 0f;
      for (int i = 0; i < pixels.Length; i++)
      {
        float lum = pixels[i].grayscale;
        if (lum < min)
        {
          min = lum;
        }
        if (lum > max)
        {
          max = lum;
        }
      }
      float span = Mathf.Max(0.02f, max - min);
      for (int i = 0; i < pixels.Length; i++)
      {
        Color src = pixels[i];
        float t = Mathf.Clamp01((src.grayscale - min) / span);
        float blade = Mathf.Lerp(0.42f, 1.35f, t);
        Color mapped = Color.Lerp(dark, light, t);
        pixels[i] = new Color(
          Mathf.Clamp01(mapped.r * blade),
          Mathf.Clamp01(mapped.g * blade),
          Mathf.Clamp01(mapped.b * blade),
          src.a);
      }
      Texture2D result = new Texture2D(size, size, TextureFormat.RGBA32, true)
      {
        wrapMode = source.wrapMode,
        filterMode = FilterMode.Bilinear,
        anisoLevel = source.anisoLevel,
        name = "Wetlands.Albedo." + variant
      };
      result.SetPixels(pixels);
      result.Apply(true, true);
      UnityEngine.Object.Destroy(readable);
      _recolored[cacheKey] = result;
      return result;
    }

    private sealed class MeshBuild
    {
      public readonly List<Vector3> Vertices = new List<Vector3>();

      public readonly List<Vector3> Normals = new List<Vector3>();

      public readonly List<Vector4> Tangents = new List<Vector4>();

      public readonly List<Color32> Colors = new List<Color32>();

      public readonly List<Vector4> UV0 = new List<Vector4>();

      public Vector4[] UV1;

      public Vector4[] UV2;

      private List<Vector4> _uv1;

      private List<Vector4> _uv2;

      public MeshBuild(IntermediateMesh source)
      {
        Vertices.AddRange(source.Vertices);
        int count = source.Vertices.Length;
        if (source.Normals != null && source.Normals.Length == count)
        {
          Normals.AddRange(source.Normals);
        }
        if (source.Tangents != null && source.Tangents.Length == count)
        {
          Tangents.AddRange(source.Tangents);
        }
        if (source.Colors != null && source.Colors.Length == count)
        {
          Colors.AddRange(source.Colors);
        }
        if (source.UV0 != null && source.UV0.Length == count)
        {
          UV0.AddRange(source.UV0);
        }
        if (source.UV1 != null && source.UV1.Length == count)
        {
          _uv1 = new List<Vector4>(source.UV1);
        }
        if (source.UV2 != null && source.UV2.Length == count)
        {
          _uv2 = new List<Vector4>(source.UV2);
        }
      }

      public int Intersect(int from, int to, bool splitX)
      {
        Vector3 a = Vertices[from];
        Vector3 b = Vertices[to];
        float fa = splitX ? a.x : a.z;
        float fb = splitX ? b.x : b.z;
        float t = Mathf.Abs(fb - fa) < 0.0001f ? 0.5f : (0f - fa) / (fb - fa);
        t = Mathf.Clamp01(t);
        int index = Vertices.Count;
        Vertices.Add(Vector3.Lerp(a, b, t));
        if (Normals.Count == index)
        {
          Normals.Add(Vector3.Slerp(Normals[from], Normals[to], t));
        }
        if (Tangents.Count == index)
        {
          Tangents.Add(Vector4.Lerp(Tangents[from], Tangents[to], t));
        }
        if (Colors.Count == index)
        {
          Colors.Add(Color32.Lerp(Colors[from], Colors[to], t));
        }
        if (UV0.Count == index)
        {
          UV0.Add(Vector4.Lerp(UV0[from], UV0[to], t));
        }
        if (_uv1 != null && _uv1.Count == index)
        {
          _uv1.Add(Vector4.Lerp(_uv1[from], _uv1[to], t));
        }
        if (_uv2 != null && _uv2.Count == index)
        {
          _uv2.Add(Vector4.Lerp(_uv2[from], _uv2[to], t));
        }
        return index;
      }

      public void Finish()
      {
        UV1 = _uv1 == null ? null : _uv1.ToArray();
        UV2 = _uv2 == null ? null : _uv2.ToArray();
      }
    }
  }
}
