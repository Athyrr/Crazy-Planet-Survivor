using System.Collections.Generic;
using System.Linq;
using Unity.Cinemachine;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Checks the solar system: data (radius, visual, run radius and center), PF_SolarSystem copies against the SOs,
/// selection components, Sun light, root pose in SC_Main, camera far clips against the system extent.
/// </summary>
public static class SolarSystemValidator
{
    private const float Tolerance = 0.01f;
    private const string MainScenePath = "Assets/_Scenes/SC_Main.unity";

    [MenuItem("Tools/Solar System/Validate")]
    public static void ValidateMenu()
    {
        List<string> issues = Collect(true);
        foreach (string issue in issues)
            Debug.LogWarning("[SolarSystemValidator] " + issue);
        Debug.Log($"[SolarSystemValidator] {issues.Count} issue(s).");
    }

    public static List<string> Collect(bool measureRunScenes)
    {
        var issues = new List<string>();
        SolarSystemSO system = SolarSystemTools.FindSolarSystem();
        if (system == null)
        {
            issues.Add($"No single SolarSystemSO asset (found {AssetDatabase.FindAssets("t:SolarSystemSO").Length}).");
            return issues;
        }
        PlanetsDatabaseSO database = SolarSystemTools.FindPlanetsDatabase();
        if (system.Sun == null)
            issues.Add("SolarSystem has no Sun.");
        else if (system.Sun.SystemPosition != Vector3.zero)
            issues.Add($"Sun {system.Sun.name}: SystemPosition {system.Sun.SystemPosition} must be zero.");
        if (database != null && system.Contains(database.Sandbox))
            issues.Add("Sandbox must not be in the solar system.");
        if (system.Bodies != null && system.Bodies.Count(b => b == null) > 0)
            issues.Add("SolarSystem.Bodies has empty entries.");
        if (system.Bodies != null)
        {
            foreach (CelestialBodySO dup in system.Bodies.Where(b => b != null).GroupBy(b => b).Where(g => g.Count() > 1).Select(g => g.Key))
                issues.Add($"{dup.name}: listed more than once in SolarSystem.Bodies.");
            if (system.Sun != null && system.Bodies.Contains(system.Sun))
                issues.Add($"Sun {system.Sun.name}: also listed in SolarSystem.Bodies.");
        }

        foreach (CelestialBodySO body in system.AllBodies.Distinct())
            CollectBodyIssues(body, measureRunScenes, issues);
        CollectPrefabIssues(system, database, issues);
        CollectSceneIssues(issues);
        return issues;
    }

    private static void CollectBodyIssues(CelestialBodySO body, bool measureRunScenes, List<string> issues)
    {
        if (body.Radius <= 0f)
            issues.Add($"{body.name}: no Radius.");
        if (body.VisualPrefab == null)
            issues.Add($"{body.name}: no VisualPrefab.");
        else
        {
            if (body.VisualNativeRadius <= 0f)
                issues.Add($"{body.name}: no VisualNativeRadius.");
            if (body.VisualPrefab.GetComponentInChildren<PlanetDataAuthoring>(true) != null)
                issues.Add($"{body.name}: VisualPrefab carries a PlanetDataAuthoring.");
            if (body.VisualPrefab.GetComponentInChildren<Collider>(true) != null)
                issues.Add($"{body.name}: VisualPrefab carries a Collider.");
            if (body.VisualPrefab.GetComponentInChildren<Unity.Physics.Authoring.PhysicsShapeAuthoring>(true) != null)
                issues.Add($"{body.name}: VisualPrefab carries a PhysicsShapeAuthoring.");
        }
        if (!measureRunScenes || body is not PlanetSO planet)
            return;
        if (!SolarSystemTools.TryMeasureRunPlanet(planet, out float radius, out Vector3 center, out string error))
        {
            issues.Add(error);
            return;
        }
        if (Mathf.Abs(planet.Radius - radius) > Tolerance)
            issues.Add($"{planet.name}: Radius {planet.Radius:0.###} != run radius {radius:0.###} (run Sync Radii).");
        if ((planet.RunCenter - center).magnitude > Tolerance)
            issues.Add($"{planet.name}: RunCenter {planet.RunCenter:F3} != run center {center:F3} (run Sync Radii).");
    }

    private static void CollectPrefabIssues(SolarSystemSO system, PlanetsDatabaseSO database, List<string> issues)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SolarSystemTools.PrefabPath);
        if (prefab == null)
        {
            issues.Add($"{SolarSystemTools.PrefabPath} not found.");
            return;
        }
        var view = prefab.GetComponent<SolarSystemView>();
        if (view == null || view.BodiesRoot == null || view.BackdropRoot == null || view.SolarSystem != system)
        {
            issues.Add("PF_SolarSystem: SolarSystemView, BodiesRoot, BackdropRoot or SolarSystem not set.");
            return;
        }
        if (prefab.transform.localPosition != Vector3.zero || prefab.transform.localRotation != Quaternion.identity
            || prefab.transform.localScale != Vector3.one)
            issues.Add("PF_SolarSystem root is not at its reference pose.");

        List<SystemBodyCopy> copies = view.BodiesRoot.GetComponentsInChildren<SystemBodyCopy>(true).ToList();
        foreach (SystemBodyCopy copy in copies.Where(c => c.Body == null || !system.Contains(c.Body)))
            issues.Add($"Copy '{copy.name}' shows no body of the system (extra).");
        foreach (CelestialBodySO dup in copies.Where(c => c.Body != null).GroupBy(c => c.Body).Where(g => g.Count() > 1).Select(g => g.Key))
            issues.Add($"{dup.name}: several copies point to the same Body (the later ones are ignored).");
        foreach (CelestialBodySO body in system.AllBodies.Distinct())
        {
            List<SystemBodyCopy> mine = copies.Where(c => c.Body == body).ToList();
            if (mine.Count != 1)
            {
                issues.Add($"{body.name}: {mine.Count} copies, expected 1.");
                continue;
            }
            GameObject go = mine[0].gameObject;
            Transform t = go.transform;
            if (go.GetComponents<SystemBodyCopy>().Length != 1)
                issues.Add($"{body.name}: SystemBodyCopy duplicated.");
            if (PrefabUtility.GetCorrespondingObjectFromSource(go) != body.VisualPrefab)
                issues.Add($"{body.name}: copy is not an instance of its VisualPrefab.");
            if ((t.localPosition - SolarSystemTools.PlanPosition(body, system)).magnitude > Tolerance)
                issues.Add($"{body.name}: copy position {t.localPosition:F2} late on SystemPosition (run Rebuild).");
            if (body.VisualNativeRadius > 0f
                && Mathf.Abs(t.localScale.x - body.Radius / body.VisualNativeRadius) > 1e-3f * Mathf.Max(1f, t.localScale.x))
                issues.Add($"{body.name}: copy scale {t.localScale.x:0.####} late on Radius / VisualNativeRadius (run Rebuild).");
            if (go.GetComponentsInChildren<Transform>(true).Any(c => c.gameObject.layer != 0))
                issues.Add($"{body.name}: copy not entirely on layer 0.");

            bool playable = SolarSystemTools.IsPlayable(body, database);
            int components = go.GetComponents<PlanetComponent>().Length;
            if (!playable && (components > 0 || go.GetComponent<Outline>() != null))
                issues.Add($"{body.name}: not playable but carries PlanetComponent or Outline.");
            if (playable)
            {
                PlanetComponent component = go.GetComponent<PlanetComponent>();
                if (components != 1 || component.Planet != body)
                    issues.Add($"{body.name}: needs exactly one PlanetComponent selecting it.");
                if (go.GetComponents<SphereCollider>().Length != 1 || go.GetComponents<Collider>().Length != 1)
                    issues.Add($"{body.name}: needs exactly one SphereCollider.");
                Outline[] outlines = go.GetComponents<Outline>();
                if (outlines.Length != 1)
                    issues.Add($"{body.name}: needs exactly one Outline.");
                else
                {
                    var so = new SerializedObject(outlines[0]);
                    bool precompute = so.FindProperty("precomputeOutline").boolValue;
                    if (precompute != view.PrecomputeOutline)
                        issues.Add($"{body.name}: Outline precompute differs from the SolarSystemView setting.");
                    if (precompute && so.FindProperty("bakeKeys").arraySize == 0)
                        issues.Add($"{body.name}: Outline precompute on but nothing baked (run Rebuild).");
                }
            }

            List<Light> sunLights = go.GetComponentsInChildren<Light>(true).Where(l => l.name == SolarSystemTools.SunLightName).ToList();
            if (body == system.Sun)
            {
                if (sunLights.Count != 1)
                    issues.Add($"Sun copy: {sunLights.Count} '{SolarSystemTools.SunLightName}', expected 1.");
                else if (sunLights[0].range + Tolerance < SolarSystemTools.FarthestBodyDistance(system))
                    issues.Add("Sun light range does not reach the farthest body (run Rebuild).");
            }
            else if (sunLights.Count > 0)
                issues.Add($"{body.name}: carries a '{SolarSystemTools.SunLightName}'.");
        }

        Transform selection = prefab.transform.Find(SolarSystemTools.SelectionCameraName);
        Vector3? selectionPlan = selection != null ? selection.localPosition : (Vector3?)null;
        if (selection == null)
            issues.Add($"PF_SolarSystem has no child '{SolarSystemTools.SelectionCameraName}'.");
        float extent = SolarSystemTools.SystemExtent(system, selectionPlan);
        if (selection != null)
            CheckFarClip(selection.GetComponent<CinemachineCamera>(), selection.name, extent, issues);
        var cameras = AssetDatabase.LoadAssetAtPath<GameObject>(SolarSystemTools.CamerasPrefabPath);
        if (cameras == null)
            issues.Add($"{SolarSystemTools.CamerasPrefabPath} not found.");
        else
        {
            foreach (CinemachineCamera vcam in cameras.GetComponentsInChildren<CinemachineCamera>(true))
                if (vcam.name == "CinemachineCamera - Main" || vcam.name == "CinemachineCamera - Planet Focus")
                    CheckFarClip(vcam, vcam.name, extent, issues);
            Camera main = cameras.GetComponentsInChildren<Camera>(true).FirstOrDefault(c => c.name == "Main Camera");
            if (main == null)
                issues.Add("Main Camera not found in --- Cameras ---.");
            else if (main.farClipPlane < extent)
                issues.Add($"Main Camera far clip {main.farClipPlane} < system extent {extent:0}.");
        }
    }

    private static void CheckFarClip(CinemachineCamera vcam, string label, float extent, List<string> issues)
    {
        if (vcam == null)
            issues.Add($"{label}: no CinemachineCamera.");
        else if (vcam.Lens.FarClipPlane < extent)
            issues.Add($"{label}: far clip {vcam.Lens.FarClipPlane} < system extent {extent:0}.");
    }

    private static void CollectSceneIssues(List<string> issues)
    {
        Scene scene = SceneManager.GetSceneByPath(MainScenePath);
        if (!scene.IsValid() || !scene.isLoaded)
            return; // scene checks need SC_Main open; data and prefab checks above stand alone
        List<SolarSystemView> views = scene.GetRootGameObjects()
            .SelectMany(r => r.GetComponentsInChildren<SolarSystemView>(true)).ToList();
        if (views.Count != 1)
        {
            issues.Add($"SC_Main: {views.Count} SolarSystemView, expected 1.");
            return;
        }
        Transform t = views[0].transform;
        if (t.parent != null)
            issues.Add("SC_Main: the solar system root must be a scene root (outside any canvas).");
        if (t.position != Vector3.zero || t.rotation != Quaternion.identity || t.lossyScale != Vector3.one)
            issues.Add("SC_Main: solar system root not at its reference pose (origin, identity, scale 1).");
        if (PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t.gameObject) != SolarSystemTools.PrefabPath)
            issues.Add("SC_Main: the solar system root is not an instance of PF_SolarSystem.");
    }
}
