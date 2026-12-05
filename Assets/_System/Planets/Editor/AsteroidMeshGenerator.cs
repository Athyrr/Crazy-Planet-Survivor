using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Generates low-poly asteroid meshes: a once-subdivided icosahedron (42 vertices, 80 triangles) displaced radially by
/// seeded 3D value noise, stretched per axis, flat shaded. Existing assets are rewritten in place (GUID kept).
/// </summary>
public static class AsteroidMeshGenerator
{
    public const string DefaultFolder = "Assets/_Prefabs/Planets/SolarSystem";
    private const float Amplitude = 0.3f;

    [MenuItem("Tools/Solar System/Generate Asteroid Meshes")]
    private static void GenerateMenu()
    {
        foreach (string line in Generate(DefaultFolder))
            Debug.Log("[AsteroidMeshGenerator] " + line);
    }

    public static List<string> Generate(string folder, int variants = 4, int baseSeed = 1)
    {
        var report = new List<string>();
        EnsureFolder(folder);
        for (int i = 0; i < variants; i++)
        {
            string path = $"{folder}/Asteroid_{i:00}.asset";
            Mesh built = Build(baseSeed + i);
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            Mesh target;
            if (existing != null)
            {
                existing.Clear();
                existing.vertices = built.vertices;
                existing.normals = built.normals;
                existing.triangles = built.triangles;
                Object.DestroyImmediate(built);
                target = existing;
            }
            else
            {
                AssetDatabase.CreateAsset(built, path);
                target = built;
            }
            target.RecalculateBounds();
            target.UploadMeshData(false);
            EditorUtility.SetDirty(target);
            AssetDatabase.SaveAssetIfDirty(target);
            report.Add($"{path}: {target.triangles.Length / 3} triangles, {target.vertexCount} vertices");
        }
        return report;
    }

    private static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder))
            return;
        string parent = System.IO.Path.GetDirectoryName(folder).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(folder));
    }

    private static Mesh Build(int seed)
    {
        var rng = new System.Random(seed);
        var positions = new List<Vector3>();
        var faces = new List<int[]>();
        float t = (1f + Mathf.Sqrt(5f)) * 0.5f;
        Vector3[] baseVerts =
        {
            new Vector3(-1, t, 0), new Vector3(1, t, 0), new Vector3(-1, -t, 0), new Vector3(1, -t, 0),
            new Vector3(0, -1, t), new Vector3(0, 1, t), new Vector3(0, -1, -t), new Vector3(0, 1, -t),
            new Vector3(t, 0, -1), new Vector3(t, 0, 1), new Vector3(-t, 0, -1), new Vector3(-t, 0, 1),
        };
        foreach (Vector3 v in baseVerts)
            positions.Add(v.normalized);
        int[][] baseFaces =
        {
            new[] {0, 11, 5}, new[] {0, 5, 1}, new[] {0, 1, 7}, new[] {0, 7, 10}, new[] {0, 10, 11},
            new[] {1, 5, 9}, new[] {5, 11, 4}, new[] {11, 10, 2}, new[] {10, 7, 6}, new[] {7, 1, 8},
            new[] {3, 9, 4}, new[] {3, 4, 2}, new[] {3, 2, 6}, new[] {3, 6, 8}, new[] {3, 8, 9},
            new[] {4, 9, 5}, new[] {2, 4, 11}, new[] {6, 2, 10}, new[] {8, 6, 7}, new[] {9, 8, 1},
        };
        var midpoints = new Dictionary<long, int>();
        int Mid(int a, int b)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (midpoints.TryGetValue(key, out int index))
                return index;
            positions.Add(((positions[a] + positions[b]) * 0.5f).normalized);
            index = positions.Count - 1;
            midpoints[key] = index;
            return index;
        }
        foreach (int[] f in baseFaces)
        {
            int ab = Mid(f[0], f[1]), bc = Mid(f[1], f[2]), ca = Mid(f[2], f[0]);
            faces.Add(new[] {f[0], ab, ca});
            faces.Add(new[] {f[1], bc, ab});
            faces.Add(new[] {f[2], ca, bc});
            faces.Add(new[] {ab, bc, ca});
        }

        var offset = new Vector3((float)rng.NextDouble() * 100f, (float)rng.NextDouble() * 100f, (float)rng.NextDouble() * 100f);
        int noiseSeed = rng.Next();
        var stretch = new Vector3(Mathf.Lerp(0.75f, 1.25f, (float)rng.NextDouble()),
                                  Mathf.Lerp(0.75f, 1.25f, (float)rng.NextDouble()),
                                  Mathf.Lerp(0.75f, 1.25f, (float)rng.NextDouble()));
        for (int i = 0; i < positions.Count; i++)
        {
            Vector3 p = positions[i];
            Vector3 q = p * 1.4f + offset;
            float n = Fractal(q, noiseSeed);
            Vector3 d = p * (1f + Amplitude * n);
            positions[i] = new Vector3(d.x * stretch.x, d.y * stretch.y, d.z * stretch.z);
        }

        var vertices = new List<Vector3>(faces.Count * 3);
        var normals = new List<Vector3>(faces.Count * 3);
        var indices = new List<int>(faces.Count * 3);
        foreach (int[] f in faces)
        {
            Vector3 a = positions[f[0]], b = positions[f[1]], c = positions[f[2]];
            Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
            if (Vector3.Dot(normal, (a + b + c)) < 0f)
            {
                (b, c) = (c, b);
                normal = -normal;
            }
            foreach (Vector3 v in new[] {a, b, c})
            {
                indices.Add(vertices.Count);
                vertices.Add(v);
                normals.Add(normal);
            }
        }
        var mesh = new Mesh { name = "Asteroid" };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetTriangles(indices, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    // Two octaves, result in [-1, 1].
    private static float Fractal(Vector3 p, int seed)
    {
        float sum = Value(p, seed) + 0.5f * Value(p * 2.1f, seed + 17) + 0.25f * Value(p * 4.3f, seed + 31);
        return Mathf.Clamp(sum / 1.75f, -1f, 1f);
    }

    private static float Value(Vector3 p, int seed)
    {
        int x0 = Mathf.FloorToInt(p.x), y0 = Mathf.FloorToInt(p.y), z0 = Mathf.FloorToInt(p.z);
        float fx = Smooth(p.x - x0), fy = Smooth(p.y - y0), fz = Smooth(p.z - z0);
        float Corner(int dx, int dy, int dz) => Hash(x0 + dx, y0 + dy, z0 + dz, seed);
        float x00 = Mathf.Lerp(Corner(0, 0, 0), Corner(1, 0, 0), fx);
        float x10 = Mathf.Lerp(Corner(0, 1, 0), Corner(1, 1, 0), fx);
        float x01 = Mathf.Lerp(Corner(0, 0, 1), Corner(1, 0, 1), fx);
        float x11 = Mathf.Lerp(Corner(0, 1, 1), Corner(1, 1, 1), fx);
        return Mathf.Lerp(Mathf.Lerp(x00, x10, fy), Mathf.Lerp(x01, x11, fy), fz);
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private static float Hash(int x, int y, int z, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + z * 2147483647 + seed * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x7FFFFF - 1f;
        }
    }
}
