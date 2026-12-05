using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Asteroid ring around the Sun, on the PF_SolarSystem root. Local matrices are computed once from the settings
/// (seeded) and drawn with GPU instancing while the solar system is visible; nothing is serialized but the settings.
/// </summary>
[DisallowMultipleComponent]
public class AsteroidBelt : MonoBehaviour
{
    private const int MaxBatch = 1023;

    public Mesh[] Meshes;
    [Tooltip("Instancing must be enabled on the material.")]
    public Material Material;
    [Min(0)] public int Count = 800;
    public int Seed = 42;
    public float InnerRadius = 1915f;
    public float OuterRadius = 2065f;
    public float HalfThickness = 20f;
    public Vector2 SizeRange = new Vector2(5f, 22f);
    [Tooltip("Power applied to the size draw: above 1, most rocks are small.")]
    [Min(0.01f)] public float SizeBias = 3f;
    [Tooltip("Degrees per second around the root's Y axis.")]
    public float RotationSpeed;

    private SolarSystemView _view;
    private List<Matrix4x4>[] _local;
    private Matrix4x4[][] _world;
    private float _angle;
    private Matrix4x4 _lastPose;
    private bool _worldDirty;

    private void OnEnable() => Rebuild();

    private void OnValidate()
    {
        if (isActiveAndEnabled)
            Rebuild();
    }

    /// <summary>Recomputes the local (plan) matrices, grouped by mesh.</summary>
    public void Rebuild()
    {
        _local = null;
        _world = null;
        _worldDirty = true;
        if (Meshes == null || Meshes.Length == 0)
            return;
        _local = new List<Matrix4x4>[Meshes.Length];
        for (int i = 0; i < Meshes.Length; i++)
            _local[i] = new List<Matrix4x4>();
        var rng = new System.Random(Seed);
        float inner = Mathf.Min(InnerRadius, OuterRadius);
        float outer = Mathf.Max(InnerRadius, OuterRadius);
        for (int n = 0; n < Count; n++)
        {
            int m = rng.Next(Meshes.Length);
            Mesh mesh = Meshes[m];
            if (mesh == null)
                continue;
            float angle = (float)rng.NextDouble() * Mathf.PI * 2f;
            // Mean of two draws: denser toward the middle of the ring.
            float t = ((float)rng.NextDouble() + (float)rng.NextDouble()) * 0.5f;
            float radius = Mathf.Lerp(inner, outer, t);
            float y = ((float)rng.NextDouble() * 2f - 1f) * HalfThickness;
            float size = Mathf.Lerp(SizeRange.x, SizeRange.y, Mathf.Pow((float)rng.NextDouble(), SizeBias));
            float extent = Mathf.Max(mesh.bounds.extents.magnitude, 1e-4f);
            float scale = size / extent;
            var stretch = new Vector3(Mathf.Lerp(0.7f, 1.3f, (float)rng.NextDouble()),
                                      Mathf.Lerp(0.6f, 1.1f, (float)rng.NextDouble()),
                                      Mathf.Lerp(0.7f, 1.3f, (float)rng.NextDouble()));
            var rotation = Quaternion.Euler((float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f);
            var position = new Vector3(Mathf.Cos(angle) * radius, y, Mathf.Sin(angle) * radius);
            _local[m].Add(Matrix4x4.TRS(position, rotation, stretch * scale));
        }
    }

    private void Update()
    {
        if (_local == null || Material == null || Count <= 0)
            return;
        if (_view == null)
            _view = GetComponent<SolarSystemView>();
        if (_view == null || _view.BodiesRoot == null || !_view.BodiesRoot.gameObject.activeInHierarchy)
            return;
        if (RotationSpeed != 0f)
        {
            _angle = (_angle + RotationSpeed * Time.deltaTime) % 360f;
            _worldDirty = true;
        }
        Draw();
    }

    /// <summary>Draws the belt now (the same path Update uses; public so an editor capture can call it).</summary>
    public void Draw()
    {
        if (_local == null || Material == null)
            return;
        Matrix4x4 pose = transform.localToWorldMatrix * Matrix4x4.Rotate(Quaternion.Euler(0f, _angle, 0f));
        if (_world == null || _worldDirty || pose != _lastPose)
        {
            _lastPose = pose;
            _worldDirty = false;
            if (_world == null)
                _world = new Matrix4x4[_local.Length][];
            for (int m = 0; m < _local.Length; m++)
            {
                List<Matrix4x4> list = _local[m];
                if (_world[m] == null || _world[m].Length != list.Count)
                    _world[m] = new Matrix4x4[list.Count];
                for (int i = 0; i < list.Count; i++)
                    _world[m][i] = pose * list[i];
            }
        }
        float reach = Mathf.Max(InnerRadius, OuterRadius) + SizeRange.y * 2f;
        var bounds = new Bounds(pose.MultiplyPoint3x4(Vector3.zero),
                                Vector3.one * (2f * (reach + HalfThickness) * Mathf.Max(1f, transform.lossyScale.x)));
        for (int m = 0; m < _world.Length; m++)
        {
            Matrix4x4[] matrices = _world[m];
            if (matrices.Length == 0 || Meshes[m] == null)
                continue;
            var parameters = new RenderParams(Material)
            {
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                layer = 0,
                worldBounds = bounds,
            };
            for (int start = 0; start < matrices.Length; start += MaxBatch)
                Graphics.RenderMeshInstanced(parameters, Meshes[m], 0, matrices, Mathf.Min(MaxBatch, matrices.Length - start), start);
        }
    }
}
