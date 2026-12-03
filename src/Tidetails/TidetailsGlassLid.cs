using System.Collections.Generic;
using Timberborn.BaseComponentSystem;
using Timberborn.BlockSystem;
using Timberborn.TickSystem;
using UnityEngine;

namespace Tidetails
{
  internal class TidetailsGlassLid : BaseComponent, IFinishedStateListener, IUpdatableComponent
  {
    private static readonly string FinishedModelName = "#Finished";

    private static readonly string[] ShaderNames = { "Sprites/Default", "UI/Default" };

    private static readonly Color GlassColor = new Color(0.75f, 0.92f, 1f, 0.25f);

    private static readonly float DomeHeightRatio = 0.3f;

    private static readonly int DomeRings = 6;

    private static readonly int DomeSegments = 24;

    private static readonly float RimInset = 0.97f;

    private static readonly float RimBand = 0.03f;

    private static readonly float RadiusSlack = 0.08f;

    private static Material _sharedMaterial;

    private static Mesh _domeMesh;

    private static readonly Queue<TidetailsGlassLid> Pending = new Queue<TidetailsGlassLid>();

    private static readonly Dictionary<int, Vector4> RimLocal = new Dictionary<int, Vector4>();

    private static int _buildFrame = -1;

    private GameObject _lid;

    private bool _queued;

    public void OnEnterFinishedState()
    {
      if (_lid != null || _queued)
      {
        return;
      }
      _queued = true;
      Pending.Enqueue(this);
    }

    public void OnExitFinishedState()
    {
    }

    public void Update()
    {
      if (_lid != null || !_queued)
      {
        return;
      }
      if (_buildFrame == Time.frameCount)
      {
        return;
      }
      while (Pending.Count > 0 && !Pending.Peek())
      {
        Pending.Dequeue();
      }
      if (Pending.Count == 0 || Pending.Peek() != this)
      {
        return;
      }
      Pending.Dequeue();
      _buildFrame = Time.frameCount;
      _queued = false;
      CreateLid();
    }

    private void CreateLid()
    {
      Transform finishedModel = FindChild(Transform, FinishedModelName);
      Material material = GetMaterial();
      if (finishedModel == null || material == null)
      {
        return;
      }
      Renderer[] renderers = finishedModel.GetComponentsInChildren<Renderer>(true);
      if (renderers.Length == 0)
      {
        return;
      }
      Bounds bounds = renderers[0].bounds;
      for (int i = 1; i < renderers.Length; i++)
      {
        bounds.Encapsulate(renderers[i].bounds);
      }
      _lid = new GameObject("TidetailsGlassLid");
      _lid.AddComponent<MeshFilter>().sharedMesh = GetDomeMesh();
      _lid.AddComponent<MeshRenderer>().sharedMaterial = material;
      int key = RimKey(renderers);
      Vector3 parentScale = finishedModel.lossyScale;
      float diameter;
      Vector3 center;
      if (RimLocal.TryGetValue(key, out Vector4 local))
      {
        center = finishedModel.TransformPoint(new Vector3(local.x, local.y, local.z));
        diameter = local.w * parentScale.x;
      }
      else
      {
        Rim rim = MeasureRim(renderers, bounds);
        center = new Vector3(rim.Center.x, rim.Height, rim.Center.z);
        diameter = rim.Diameter;
        Vector3 localCenter = finishedModel.InverseTransformPoint(center);
        float scale = Mathf.Abs(parentScale.x) < 0.0001f ? 1f : parentScale.x;
        RimLocal[key] = new Vector4(localCenter.x, localCenter.y, localCenter.z, diameter / scale);
      }
      _lid.transform.SetParent(finishedModel, false);
      _lid.transform.position = center;
      _lid.transform.rotation = Quaternion.identity;
      _lid.transform.localScale = new Vector3(diameter / parentScale.x, diameter * DomeHeightRatio / parentScale.y, diameter / parentScale.z);
    }

    private static int RimKey(Renderer[] renderers)
    {
      int key = 17;
      for (int i = 0; i < renderers.Length; i++)
      {
        MeshFilter filter = renderers[i].GetComponent<MeshFilter>();
        Mesh mesh = filter != null ? filter.sharedMesh : null;
        if (mesh != null)
        {
          key = key * 31 + mesh.vertexCount;
          if (mesh.name != null)
          {
            key = key * 31 + mesh.name.GetHashCode();
          }
        }
      }
      return key;
    }

    private readonly struct Rim
    {
      public Rim(float height, Vector3 center, float diameter)
      {
        Height = height;
        Center = center;
        Diameter = diameter;
      }

      public float Height { get; }

      public Vector3 Center { get; }

      public float Diameter { get; }
    }

    // bounds.max is the whole building: the medium tank's spout, and the large tank's
    // square base. The rim is the highest ring of vertices that wraps the opening.
    private static Rim MeasureRim(Renderer[] renderers, Bounds bounds)
    {
      float footprint = Mathf.Min(bounds.size.x, bounds.size.z) * RimInset;
      Rim fallback = new Rim(bounds.max.y, bounds.center, footprint);
      List<Vector3> points = new List<Vector3>();
      for (int i = 0; i < renderers.Length; i++)
      {
        MeshFilter filter = renderers[i].GetComponent<MeshFilter>();
        Mesh mesh = filter != null ? filter.sharedMesh : null;
        if (mesh == null)
        {
          continue;
        }
        Vector3[] vertices;
        try
        {
          if (!mesh.isReadable)
          {
            continue;
          }
          vertices = mesh.vertices;
        }
        catch
        {
          continue;
        }
        Transform meshTransform = renderers[i].transform;
        for (int v = 0; v < vertices.Length; v++)
        {
          points.Add(meshTransform.TransformPoint(vertices[v]));
        }
      }
      if (points.Count < 12)
      {
        return fallback;
      }
      float floor = bounds.min.y + (bounds.max.y - bounds.min.y) * 0.6f;
      List<float> heights = new List<float>();
      for (int i = 0; i < points.Count; i++)
      {
        if (points[i].y > floor)
        {
          heights.Add(points[i].y);
        }
      }
      if (heights.Count < 12)
      {
        return fallback;
      }
      heights.Sort();
      for (int i = heights.Count - 1; i >= 0; i--)
      {
        if (i + 1 < heights.Count && heights[i + 1] - heights[i] < 0.001f)
        {
          continue;
        }
        if (!WrapsRim(points, bounds.center, heights[i]))
        {
          continue;
        }
        List<float> band = new List<float>();
        float cutoff = heights[i] - 0.02f;
        for (int p = 0; p < points.Count; p++)
        {
          if (points[p].y >= cutoff)
          {
            band.Add(points[p].y);
          }
        }
        band.Sort();
        float height = band[band.Count / 2];
        return FitOpening(points, bounds.center, height, footprint);
      }
      return fallback;
    }

    private static Rim FitOpening(List<Vector3> points, Vector3 boundsCenter, float height, float footprint)
    {
      List<Vector3> ring = new List<Vector3>();
      for (int i = 0; i < points.Count; i++)
      {
        if (Mathf.Abs(points[i].y - height) <= RimBand)
        {
          ring.Add(points[i]);
        }
      }
      if (ring.Count < 12)
      {
        return new Rim(height, boundsCenter, footprint);
      }
      Vector3 center = boundsCenter;
      List<Vector3> kept = ring;
      List<float> radii = new List<float>();
      for (int pass = 0; pass < 4; pass++)
      {
        radii.Clear();
        for (int i = 0; i < kept.Count; i++)
        {
          radii.Add(HorizontalDistance(kept[i], center));
        }
        radii.Sort();
        float median = radii[radii.Count / 2];
        float slack = median * RadiusSlack;
        List<Vector3> next = new List<Vector3>();
        for (int i = 0; i < kept.Count; i++)
        {
          if (Mathf.Abs(HorizontalDistance(kept[i], center) - median) <= slack)
          {
            next.Add(kept[i]);
          }
        }
        if (next.Count < 12)
        {
          break;
        }
        kept = next;
        Vector3 sum = Vector3.zero;
        for (int i = 0; i < kept.Count; i++)
        {
          sum += kept[i];
        }
        center = sum / kept.Count;
      }
      radii.Clear();
      for (int i = 0; i < kept.Count; i++)
      {
        radii.Add(HorizontalDistance(kept[i], center));
      }
      radii.Sort();
      float outer = radii[Mathf.Min(radii.Count - 1, Mathf.RoundToInt((radii.Count - 1) * 0.95f))];
      float diameter = Mathf.Min(outer * 2f, footprint);
      return new Rim(height, new Vector3(center.x, height, center.z), diameter);
    }

    private static float HorizontalDistance(Vector3 point, Vector3 center)
    {
      float x = point.x - center.x;
      float z = point.z - center.z;
      return Mathf.Sqrt(x * x + z * z);
    }

    private static bool WrapsRim(List<Vector3> points, Vector3 center, float threshold)
    {
      List<float> angles = new List<float>();
      float cutoff = threshold - 0.02f;
      for (int i = 0; i < points.Count; i++)
      {
        Vector3 point = points[i];
        if (point.y < cutoff)
        {
          continue;
        }
        angles.Add(Mathf.Atan2(point.z - center.z, point.x - center.x));
      }
      if (angles.Count < 12)
      {
        return false;
      }
      angles.Sort();
      float maxGap = angles[0] + Mathf.PI * 2f - angles[angles.Count - 1];
      for (int i = 1; i < angles.Count; i++)
      {
        float gap = angles[i] - angles[i - 1];
        if (gap > maxGap)
        {
          maxGap = gap;
        }
      }
      return maxGap < Mathf.PI / 3f;
    }

    private static Mesh GetDomeMesh()
    {
      if (_domeMesh != null)
      {
        return _domeMesh;
      }
      Vector3[] vertices = new Vector3[(DomeRings + 1) * (DomeSegments + 1)];
      for (int ring = 0; ring <= DomeRings; ring++)
      {
        float polar = ring * Mathf.PI * 0.5f / DomeRings;
        float radius = 0.5f * Mathf.Cos(polar);
        float height = Mathf.Sin(polar);
        for (int segment = 0; segment <= DomeSegments; segment++)
        {
          float azimuth = segment * Mathf.PI * 2f / DomeSegments;
          vertices[ring * (DomeSegments + 1) + segment] = new Vector3(radius * Mathf.Cos(azimuth), height, radius * Mathf.Sin(azimuth));
        }
      }
      int[] triangles = new int[DomeRings * DomeSegments * 6];
      int t = 0;
      for (int ring = 0; ring < DomeRings; ring++)
      {
        for (int segment = 0; segment < DomeSegments; segment++)
        {
          int a = ring * (DomeSegments + 1) + segment;
          int b = a + DomeSegments + 1;
          triangles[t++] = a;
          triangles[t++] = b;
          triangles[t++] = a + 1;
          triangles[t++] = a + 1;
          triangles[t++] = b;
          triangles[t++] = b + 1;
        }
      }
      _domeMesh = new Mesh { name = "TidetailsGlassDome", vertices = vertices, triangles = triangles };
      _domeMesh.RecalculateNormals();
      _domeMesh.RecalculateBounds();
      return _domeMesh;
    }

    private static Material GetMaterial()
    {
      if (_sharedMaterial != null)
      {
        return _sharedMaterial;
      }
      foreach (string shaderName in ShaderNames)
      {
        Shader shader = Shader.Find(shaderName);
        if (shader != null)
        {
          _sharedMaterial = new Material(shader) { color = GlassColor };
          return _sharedMaterial;
        }
      }
      Debug.LogWarning("[Tidetails] No transparent shader found for glass lids.");
      return null;
    }

    private static Transform FindChild(Transform parent, string name)
    {
      foreach (Transform child in parent)
      {
        if (child.name == name)
        {
          return child;
        }
        Transform found = FindChild(child, name);
        if (found != null)
        {
          return found;
        }
      }
      return null;
    }
  }
}
