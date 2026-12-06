using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Editor operations of the solar system. Sync Radii: run scene -> PlanetSO (Radius, RunCenter). Rebuild: SolarSystemSO
/// -> body copies inside PF_SolarSystem (linked instances of each VisualPrefab at SystemPosition, scaled by
/// Radius / VisualNativeRadius, selection components on playable planets only, Sun light on the Sun copy).
/// </summary>
public static class SolarSystemTools
{
    public const string PrefabPath = "Assets/_Prefabs/Planets/PF_SolarSystem.prefab";
    public const string CamerasPrefabPath = "Assets/_Prefabs/UI/Core/--- Cameras ---.prefab";
    public const string SunLightName = "Sun Light";
    public const string OrbitsRootName = "Orbits";
    public const string CoronaName = "Sun Corona";
    public const string AtmosphereName = "Atmosphere Shell";
    public const string SelectionCameraName = "CinemachineCamera - Planet Selection";

    [MenuItem("Tools/Solar System/Sync Radii")]
    private static void SyncRadiiMenu() => Log(SyncRadii(FindSolarSystem()));

    [MenuItem("Tools/Solar System/Rebuild")]
    private static void RebuildMenu() => Log(Rebuild(PrefabPath, refreshOutlines: true));

    public static void Log(List<string> lines)
    {
        foreach (string line in lines)
        {
            if (line.StartsWith("ERROR"))
                Debug.LogError("[SolarSystemTools] " + line);
            else
                Debug.Log("[SolarSystemTools] " + line);
        }
    }

    public static SolarSystemSO FindSolarSystem() => FindSingle<SolarSystemSO>();

    public static PlanetsDatabaseSO FindPlanetsDatabase() => FindSingle<PlanetsDatabaseSO>();

    private static T FindSingle<T>() where T : Object
    {
        string[] guids = AssetDatabase.FindAssets("t:" + typeof(T).Name);
        return guids.Length == 1 ? AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guids[0])) : null;
    }

    /// <summary>True for a planet of the database's Planets list: its copy is selectable (PlanetComponent, outline).</summary>
    public static bool IsPlayable(CelestialBodySO body, PlanetsDatabaseSO database) =>
        body is PlanetSO planet && database != null && database.Planets != null
        && System.Array.IndexOf(database.Planets, planet) >= 0;

    /// <summary>Plan position of a body: zero for the Sun, SystemPosition otherwise.</summary>
    public static Vector3 PlanPosition(CelestialBodySO body, SolarSystemSO system) =>
        body == system.Sun ? Vector3.zero : body.SystemPosition;

    /// <summary>
    /// Reads the single PlanetDataAuthoring of a planet's run scene. The scene is opened additively when it is not
    /// loaded, then closed without saving; a scene the developer already has open is only read.
    /// </summary>
    public static bool TryMeasureRunPlanet(PlanetSO planet, out float radius, out Vector3 center, out string error)
    {
        radius = 0f;
        center = Vector3.zero;
        error = null;
        string path = global::Editor.WFCPlanetSettingsSO.ScenePathOf(planet);
        if (string.IsNullOrEmpty(path))
        {
            error = $"{planet.name}: no valid Scene.";
            return false;
        }
        Scene scene = SceneManager.GetSceneByPath(path);
        bool wasLoaded = scene.IsValid() && scene.isLoaded;
        if (!wasLoaded)
            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
        try
        {
            List<PlanetDataAuthoring> found = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<PlanetDataAuthoring>(true)).ToList();
            if (found.Count != 1)
            {
                error = $"{planet.name}: {found.Count} PlanetDataAuthoring in {path}, expected 1.";
                return false;
            }
            radius = found[0].WorldRadius;
            center = (Vector3)found[0].WorldCenter;
            return true;
        }
        finally
        {
            if (!wasLoaded)
                EditorSceneManager.CloseScene(scene, true);
        }
    }

    /// <summary>Writes Radius and RunCenter of every PlanetSO of the system from its run scene.</summary>
    public static List<string> SyncRadii(SolarSystemSO system)
    {
        var report = new List<string>();
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            report.Add("ERROR Sync Radii refused in Play mode.");
            return report;
        }
        if (system == null)
        {
            report.Add("ERROR No single SolarSystemSO asset.");
            return report;
        }
        foreach (PlanetSO planet in system.AllBodies.OfType<PlanetSO>())
        {
            if (!TryMeasureRunPlanet(planet, out float radius, out Vector3 center, out string error))
            {
                report.Add("ERROR " + error);
                continue;
            }
            report.Add($"{planet.name}: radius {planet.Radius:0.###} -> {radius:0.###}, center {planet.RunCenter:F3} -> {center:F3}");
            if (planet.Radius == radius && planet.RunCenter == center)
                continue;
            Undo.RecordObject(planet, "Sync Radii");
            planet.Radius = radius;
            planet.RunCenter = center;
            EditorUtility.SetDirty(planet);
            AssetDatabase.SaveAssetIfDirty(planet);
        }
        return report;
    }

    /// <summary>Radius of a visual prefab at scale 1: largest extent of its root mesh (child shells excluded). -1 when the root has no mesh.</summary>
    public static float MeasureNativeRadius(GameObject visual)
    {
        MeshFilter filter = visual != null ? visual.GetComponent<MeshFilter>() : null;
        if (filter == null || filter.sharedMesh == null)
            return -1f;
        Vector3 e = filter.sharedMesh.bounds.extents;
        return Mathf.Max(e.x, Mathf.Max(e.y, e.z));
    }

    /// <summary>
    /// Largest distance a camera of the system must see: between any two bodies (far surface to far surface), and from
    /// the selection camera (plan position) to any body's far surface.
    /// </summary>
    public static float SystemExtent(SolarSystemSO system, Vector3? selectionCameraPlanPosition)
    {
        List<CelestialBodySO> bodies = system.AllBodies.ToList();
        float extent = 0f;
        for (int i = 0; i < bodies.Count; i++)
        {
            Vector3 pi = PlanPosition(bodies[i], system);
            for (int j = i + 1; j < bodies.Count; j++)
                extent = Mathf.Max(extent, Vector3.Distance(pi, PlanPosition(bodies[j], system)) + bodies[i].Radius + bodies[j].Radius);
            if (selectionCameraPlanPosition.HasValue)
                extent = Mathf.Max(extent, Vector3.Distance(selectionCameraPlanPosition.Value, pi) + bodies[i].Radius);
        }
        return extent;
    }

    /// <summary>Far clip covering an extent with a 20 % margin, rounded up to 1000, never below 25000.</summary>
    public static float RequiredFarClip(float extent) => Mathf.Max(25000f, Mathf.Ceil(extent * 1.2f / 1000f) * 1000f);

    /// <summary>Distance from the Sun to the farthest body, plan units.</summary>
    public static float FarthestBodyDistance(SolarSystemSO system) =>
        system.AllBodies.Select(b => PlanPosition(b, system).magnitude).DefaultIfEmpty(0f).Max();

    /// <summary>
    /// Brings PF_SolarSystem's copies in line with the SolarSystemSO: removes copies out of the list, duplicated or of
    /// a changed VisualPrefab; creates the missing ones; sets position, rotation, scale, layer and the selection
    /// components; re-bakes the outlines when refreshOutlines (new copies are always baked). Touches no other child.
    /// </summary>
    public static List<string> Rebuild(string prefabPath, bool refreshOutlines)
    {
        var report = new List<string>();
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            report.Add("ERROR Rebuild refused in Play mode.");
            return report;
        }
        if (AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) == null)
        {
            report.Add($"ERROR {prefabPath} not found.");
            return report;
        }
        PlanetsDatabaseSO database = FindPlanetsDatabase();
        GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
        try
        {
            var view = root.GetComponent<SolarSystemView>();
            if (view == null || view.SolarSystem == null || view.BodiesRoot == null)
            {
                report.Add("ERROR PF_SolarSystem needs a SolarSystemView with SolarSystem and BodiesRoot.");
                return report;
            }
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;

            SolarSystemSO system = view.SolarSystem;
            List<CelestialBodySO> wanted = system.AllBodies.ToList();
            var kept = new Dictionary<CelestialBodySO, SystemBodyCopy>();
            foreach (SystemBodyCopy copy in view.BodiesRoot.GetComponentsInChildren<SystemBodyCopy>(true))
            {
                bool keep = copy.Body != null && wanted.Contains(copy.Body) && !kept.ContainsKey(copy.Body)
                            && copy.Body.VisualPrefab != null
                            && PrefabUtility.GetCorrespondingObjectFromSource(copy.gameObject) == copy.Body.VisualPrefab;
                if (keep)
                {
                    kept.Add(copy.Body, copy);
                    continue;
                }
                report.Add($"removed copy '{copy.name}'");
                Object.DestroyImmediate(copy.gameObject);
            }

            float sunRange = view.SunLightRangeFactor * FarthestBodyDistance(system);
            int sibling = 0;
            foreach (CelestialBodySO body in wanted)
            {
                if (body.VisualPrefab == null || body.Radius <= 0f || body.VisualNativeRadius <= 0f)
                {
                    report.Add($"ERROR skipped {body.name}: VisualPrefab, Radius or VisualNativeRadius missing.");
                    continue;
                }
                bool created = !kept.TryGetValue(body, out SystemBodyCopy copy);
                if (created)
                {
                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(body.VisualPrefab, view.BodiesRoot);
                    copy = instance.AddComponent<SystemBodyCopy>();
                    copy.Body = body;
                    report.Add($"created copy of {body.name}");
                }
                Transform t = copy.transform;
                t.name = body.name;
                t.localPosition = PlanPosition(body, system);
                t.localRotation = Quaternion.identity;
                t.localScale = Vector3.one * (body.Radius / body.VisualNativeRadius);
                t.SetSiblingIndex(sibling++);
                SetLayerRecursively(t, 0);
                // Atmosphere before selection: the shell carries OutlineIgnore before the outline bakes its meshes.
                ApplyAtmosphere(copy.gameObject, body, view, report);
                ApplySelection(copy.gameObject, IsPlayable(body, database) ? (PlanetSO)body : null, body, view,
                               refreshOutlines || created);
                ApplySunLight(copy.gameObject, body == system.Sun, view, sunRange);
                ApplyCorona(copy.gameObject, body == system.Sun, body, view, report);
            }
            ApplyOrbits(root, view, system, report);
            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            report.Add($"saved {prefabPath} ({wanted.Count} bodies)");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
        return report;
    }

    private static void SetLayerRecursively(Transform t, int layer)
    {
        t.gameObject.layer = layer;
        foreach (Transform child in t)
            SetLayerRecursively(child, layer);
    }

    private static void ApplySelection(GameObject go, PlanetSO playable, CelestialBodySO body, SolarSystemView view, bool bakeOutline)
    {
        var component = go.GetComponent<PlanetComponent>();
        var outline = go.GetComponent<Outline>();
        var sphere = go.GetComponent<SphereCollider>();
        if (playable == null)
        {
            if (component != null) Object.DestroyImmediate(component);
            if (outline != null) Object.DestroyImmediate(outline);
            if (sphere != null) Object.DestroyImmediate(sphere);
            return;
        }
        // The collider first: PlanetComponent requires a Collider and would add a BoxCollider otherwise.
        if (sphere == null)
            sphere = go.AddComponent<SphereCollider>();
        sphere.center = Vector3.zero;
        sphere.radius = body.VisualNativeRadius;
        if (component == null)
            component = go.AddComponent<PlanetComponent>();
        component.Planet = playable;
        if (outline == null)
        {
            outline = go.AddComponent<Outline>();
            bakeOutline = true;
        }
        // Only the root mesh is outlined: child shells (clouds, atmosphere) are larger than the planet and would ring
        // them instead of hugging the planet (same rule as MeasureNativeRadius).
        foreach (Renderer child in go.GetComponentsInChildren<Renderer>(true))
            if (child.gameObject != go && child.GetComponent<OutlineIgnore>() == null)
            {
                child.gameObject.AddComponent<OutlineIgnore>();
                bakeOutline = true;
            }
        var so = new SerializedObject(outline);
        so.FindProperty("outlineMode").enumValueIndex = (int)view.OutlineMode;
        so.FindProperty("outlineColor").colorValue = view.OutlineColor;
        so.FindProperty("outlineWidth").floatValue = view.OutlineWidth;
        so.ApplyModifiedPropertiesWithoutUndo();
        if (!bakeOutline)
            return;
        // Precomputed smooth normals: clear then bake again (Outline.OnValidate does both, by precomputeOutline).
        var onValidate = typeof(Outline).GetMethod("OnValidate",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        so.Update();
        so.FindProperty("precomputeOutline").boolValue = false;
        so.ApplyModifiedPropertiesWithoutUndo();
        onValidate.Invoke(outline, null);
        so.Update();
        so.FindProperty("precomputeOutline").boolValue = view.PrecomputeOutline;
        so.ApplyModifiedPropertiesWithoutUndo();
        onValidate.Invoke(outline, null);
    }

    private static void ApplySunLight(GameObject go, bool isSun, SolarSystemView view, float range)
    {
        List<Light> lights = go.GetComponentsInChildren<Light>(true).Where(l => l.name == SunLightName).ToList();
        for (int i = isSun ? 1 : 0; i < lights.Count; i++)
            Object.DestroyImmediate(lights[i].gameObject);
        if (!isSun)
            return;
        Light light = lights.Count > 0 ? lights[0] : null;
        if (light == null)
        {
            var lightGo = new GameObject(SunLightName);
            lightGo.transform.SetParent(go.transform, false);
            light = lightGo.AddComponent<Light>();
        }
        light.gameObject.layer = 0;
        light.type = LightType.Point;
        light.color = view.SunLightColor;
        light.intensity = view.SunLightIntensity;
        light.range = range;
        light.shadows = LightShadows.None;
    }

    private static void ApplyCorona(GameObject go, bool isSun, CelestialBodySO body, SolarSystemView view, List<string> report)
    {
        List<Transform> quads = go.GetComponentsInChildren<Transform>(true).Where(t => t.name == CoronaName).ToList();
        for (int i = isSun ? 1 : 0; i < quads.Count; i++)
        {
            report.Add($"removed '{CoronaName}' under {go.name}");
            Object.DestroyImmediate(quads[i].gameObject);
        }
        if (!isSun)
            return;
        GameObject quad;
        if (quads.Count > 0)
            quad = quads[0].gameObject;
        else
        {
            quad = new GameObject(CoronaName);
            quad.transform.SetParent(go.transform, false);
            report.Add($"created '{CoronaName}' under {go.name}");
        }
        quad.layer = 0;
        foreach (Collider collider in quad.GetComponents<Collider>())
            Object.DestroyImmediate(collider);
        var filter = quad.GetComponent<MeshFilter>();
        if (filter == null)
            filter = quad.AddComponent<MeshFilter>();
        filter.sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        var renderer = quad.GetComponent<MeshRenderer>();
        if (renderer == null)
            renderer = quad.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = view.CoronaMaterial;
        if (view.CoronaMaterial != null && view.CoronaMaterial.HasProperty("_BaseColor")
            && view.CoronaMaterial.GetColor("_BaseColor") != view.CoronaColor)
        {
            view.CoronaMaterial.SetColor("_BaseColor", view.CoronaColor);
            EditorUtility.SetDirty(view.CoronaMaterial);
            AssetDatabase.SaveAssetIfDirty(view.CoronaMaterial);
        }
        // The Sun's edge in the quad's UV radius: the glow starts there.
        float sunEdge = view.CoronaRadiusFactor > 0f ? 1f / view.CoronaRadiusFactor : 1f;
        if (view.CoronaMaterial != null && view.CoronaMaterial.HasProperty("_SunEdge")
            && !Mathf.Approximately(view.CoronaMaterial.GetFloat("_SunEdge"), sunEdge))
        {
            view.CoronaMaterial.SetFloat("_SunEdge", sunEdge);
            EditorUtility.SetDirty(view.CoronaMaterial);
            AssetDatabase.SaveAssetIfDirty(view.CoronaMaterial);
        }
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        if (quad.GetComponent<FaceCamera>() == null)
            quad.AddComponent<FaceCamera>();
        // The Sun copy already carries Radius / VisualNativeRadius: a local width of 2 x factor x native radius is 2 x factor x Radius in the plan.
        quad.transform.localPosition = Vector3.zero;
        quad.transform.localRotation = Quaternion.identity;
        quad.transform.localScale = Vector3.one * (2f * view.CoronaRadiusFactor * body.VisualNativeRadius);
    }

    private static void ApplyAtmosphere(GameObject go, CelestialBodySO body, SolarSystemView view, List<string> report)
    {
        List<Transform> shells = go.GetComponentsInChildren<Transform>(true).Where(t => t.name == AtmosphereName).ToList();
        bool wanted = body.AtmosphereColor.a > 0f && view.AtmosphereMaterial != null;
        for (int i = wanted ? 1 : 0; i < shells.Count; i++)
        {
            report.Add($"removed '{AtmosphereName}' under {go.name}");
            Object.DestroyImmediate(shells[i].gameObject);
        }
        if (!wanted)
            return;
        GameObject shell;
        if (shells.Count > 0)
            shell = shells[0].gameObject;
        else
        {
            shell = new GameObject(AtmosphereName);
            shell.transform.SetParent(go.transform, false);
            report.Add($"created '{AtmosphereName}' under {go.name}");
        }
        shell.layer = 0;
        var filter = shell.GetComponent<MeshFilter>();
        if (filter == null)
            filter = shell.AddComponent<MeshFilter>();
        filter.sharedMesh = Resources.GetBuiltinResource<Mesh>("New-Sphere.fbx");
        var renderer = shell.GetComponent<MeshRenderer>();
        if (renderer == null)
            renderer = shell.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = view.AtmosphereMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        // The copy's selection Outline must not outline the shell (it would ring the atmosphere, not the planet).
        if (shell.GetComponent<OutlineIgnore>() == null)
            shell.AddComponent<OutlineIgnore>();
        var atmosphere = shell.GetComponent<AtmosphereShell>();
        if (atmosphere == null)
            atmosphere = shell.AddComponent<AtmosphereShell>();
        atmosphere.Color = body.AtmosphereColor;
        atmosphere.NightColor = body.AtmosphereNightColor;
        atmosphere.PlanetRatio = 1f / body.AtmosphereRadiusFactor;
        // The copy carries Radius / VisualNativeRadius and the sphere mesh has radius 0.5: a local scale of
        // 2 x factor x native radius gives a shell of factor x Radius in the plan.
        shell.transform.localPosition = Vector3.zero;
        shell.transform.localRotation = Quaternion.identity;
        shell.transform.localScale = Vector3.one * (2f * body.AtmosphereRadiusFactor * body.VisualNativeRadius);
    }

    private static void ApplyOrbits(GameObject root, SolarSystemView view, SolarSystemSO system, List<string> report)
    {
        Transform orbits = root.transform.Find(OrbitsRootName);
        if (orbits == null)
        {
            var go = new GameObject(OrbitsRootName);
            go.transform.SetParent(root.transform, false);
            orbits = go.transform;
            report.Add($"created '{OrbitsRootName}'");
        }
        orbits.localPosition = Vector3.zero;
        orbits.localRotation = Quaternion.identity;
        orbits.localScale = Vector3.one;
        orbits.gameObject.layer = 0;
        view.OrbitsRoot = orbits;

        var wanted = system.AllBodies.Where(b => b != system.Sun).ToList();
        var wantedNames = new HashSet<string>(wanted.Select(b => b.name));
        foreach (LineRenderer line in orbits.GetComponentsInChildren<LineRenderer>(true).ToList())
        {
            if (line == null || wantedNames.Contains(line.name))
                continue;
            report.Add($"removed orbit '{line.name}'");
            Object.DestroyImmediate(line.gameObject);
        }
        int segments = Mathf.Max(3, view.OrbitSegments);
        foreach (CelestialBodySO body in wanted)
        {
            Transform child = orbits.Find(body.name);
            if (child == null)
            {
                child = new GameObject(body.name).transform;
                child.SetParent(orbits, false);
                report.Add($"created orbit '{body.name}'");
            }
            child.gameObject.layer = 0;
            child.localPosition = Vector3.zero;
            child.localRotation = Quaternion.identity;
            child.localScale = Vector3.one;
            var line = child.GetComponent<LineRenderer>();
            if (line == null)
                line = child.gameObject.AddComponent<LineRenderer>();
            Vector3 p = PlanPosition(body, system);
            float radius = new Vector2(p.x, p.z).magnitude;
            var points = new Vector3[segments];
            for (int i = 0; i < segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                points[i] = new Vector3(Mathf.Cos(a) * radius, p.y, Mathf.Sin(a) * radius);
            }
            line.loop = true;
            line.useWorldSpace = false;
            line.positionCount = segments;
            line.SetPositions(points);
            line.startColor = view.OrbitColor;
            line.endColor = view.OrbitColor;
            line.widthMultiplier = view.OrbitWidth;
            line.sharedMaterial = view.OrbitMaterial;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
        }
    }
}
