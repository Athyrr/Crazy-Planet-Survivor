using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Inspector of the solar system root: Sync Radii / Rebuild / Validate, a move handle per body (writes SystemPosition
/// on mouse-up, then rebuilds the prefab), and View From: the Scene view camera takes the place of the chosen planet
/// as AnchorOn would place it (the root never moves), with a rotation handle that writes the planet's SkyRotation.
/// </summary>
[CustomEditor(typeof(SolarSystemView))]
public class SolarSystemViewEditor : UnityEditor.Editor
{
    private static PlanetSO _viewFrom;
    private static GameObject _hiddenCopy;

    private CelestialBodySO _dragBody;
    private Vector3 _dragPlanPosition;
    private bool _draggingSky;
    private Vector3 _dragSkyEuler;

    private void OnEnable()
    {
        // After a domain reload the static View From target is gone: show every copy again.
        var view = (SolarSystemView)target;
        if (_viewFrom == null && view != null && view.BodiesRoot != null)
            SceneVisibilityManager.instance.Show(view.BodiesRoot.gameObject, true);
    }

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var view = (SolarSystemView)target;
        EditorGUILayout.Space();
        using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
        {
            if (GUILayout.Button("Sync Radii (run scenes -> PlanetSO)"))
                SolarSystemTools.Log(SolarSystemTools.SyncRadii(view.SolarSystem));
            if (GUILayout.Button("Rebuild System (SO -> copies)"))
                SolarSystemTools.Log(SolarSystemTools.Rebuild(SolarSystemTools.PrefabPath, refreshOutlines: true));
            if (GUILayout.Button("Validate"))
                SolarSystemValidator.ValidateMenu();
        }

        List<PlanetSO> planets = view.SolarSystem != null
            ? view.SolarSystem.AllBodies.OfType<PlanetSO>().ToList()
            : new List<PlanetSO>();
        string[] labels = new[] { "None" }.Concat(planets.Select(p => p.name)).ToArray();
        int current = _viewFrom == null ? 0 : planets.IndexOf(_viewFrom) + 1;
        int chosen = EditorGUILayout.Popup("View From", current, labels);
        if (chosen != current)
            SetViewFrom(view, chosen == 0 ? null : planets[chosen - 1]);
        if (_viewFrom != null && GUILayout.Button("Re-align Scene view"))
            AlignSceneView(view, _viewFrom);
    }

    private static SystemBodyCopy FindCopy(SolarSystemView view, CelestialBodySO body) =>
        view.BodiesRoot == null ? null
            : view.BodiesRoot.GetComponentsInChildren<SystemBodyCopy>(true).FirstOrDefault(c => c.Body == body);

    private static void SetViewFrom(SolarSystemView view, PlanetSO planet)
    {
        if (_hiddenCopy != null)
            SceneVisibilityManager.instance.Show(_hiddenCopy, true);
        _hiddenCopy = null;
        _viewFrom = planet;
        if (planet == null)
            return;
        SystemBodyCopy copy = FindCopy(view, planet);
        if (copy != null)
        {
            _hiddenCopy = copy.gameObject;
            SceneVisibilityManager.instance.Hide(_hiddenCopy, true);
        }
        AlignSceneView(view, planet);
    }

    // Scene view equivalent of AnchorOn(planet) with the root left in place: the camera sits at the planet's plan
    // position, oriented by the inverse sky rotation (run world axes seen in the plan).
    private static void AlignSceneView(SolarSystemView view, PlanetSO planet)
    {
        SceneView sceneView = SceneView.lastActiveSceneView;
        if (sceneView == null)
            return;
        Quaternion runAxes = view.transform.rotation * Quaternion.Inverse(Quaternion.Euler(planet.SkyRotation));
        sceneView.LookAtDirect(view.transform.TransformPoint(planet.SystemPosition), runAxes, Mathf.Max(1f, planet.Radius) * 3f);
        sceneView.Repaint();
    }

    private void OnSceneGUI()
    {
        var view = (SolarSystemView)target;
        if (view.SolarSystem == null || EditorApplication.isPlayingOrWillChangePlaymode)
            return;
        Transform root = view.transform;

        foreach (CelestialBodySO body in view.SolarSystem.Bodies)
        {
            if (body == null || body == _viewFrom)
                continue;
            Vector3 plan = _dragBody == body ? _dragPlanPosition : body.SystemPosition;
            Vector3 world = root.TransformPoint(plan);
            Handles.Label(world, body.name);
            if (_dragBody == body)
                Handles.DrawWireDisc(world, SceneView.lastActiveSceneView != null
                    ? SceneView.lastActiveSceneView.camera.transform.forward : Vector3.up, body.Radius);
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.PositionHandle(world, root.rotation);
            if (EditorGUI.EndChangeCheck())
            {
                _dragBody = body;
                _dragPlanPosition = root.InverseTransformPoint(moved);
            }
        }

        if (_viewFrom != null)
        {
            Vector3 pivot = root.TransformPoint(_viewFrom.SystemPosition);
            Vector3 euler = _draggingSky ? _dragSkyEuler : _viewFrom.SkyRotation;
            Quaternion shown = root.rotation * Quaternion.Inverse(Quaternion.Euler(euler));
            EditorGUI.BeginChangeCheck();
            Quaternion rotated = Handles.RotationHandle(shown, pivot);
            if (EditorGUI.EndChangeCheck())
            {
                _draggingSky = true;
                _dragSkyEuler = Quaternion.Inverse(Quaternion.Inverse(root.rotation) * rotated).eulerAngles;
            }
        }

        if (Event.current.rawType != EventType.MouseUp)
            return;
        // Commit on mouse-up only: each PlanetSO write rebakes SC_Entity_Core (PlanetsDatabaseAuthoring.DependsOn).
        if (_dragBody != null)
        {
            CelestialBodySO body = _dragBody;
            Undo.RecordObject(body, "Move body");
            body.SystemPosition = _dragPlanPosition;
            EditorUtility.SetDirty(body);
            AssetDatabase.SaveAssetIfDirty(body);
            _dragBody = null;
            EditorApplication.delayCall += () =>
                SolarSystemTools.Log(SolarSystemTools.Rebuild(SolarSystemTools.PrefabPath, refreshOutlines: false));
        }
        if (_draggingSky && _viewFrom != null)
        {
            Undo.RecordObject(_viewFrom, "Sky rotation");
            _viewFrom.SkyRotation = _dragSkyEuler;
            EditorUtility.SetDirty(_viewFrom);
            AssetDatabase.SaveAssetIfDirty(_viewFrom);
            _draggingSky = false;
            AlignSceneView(view, _viewFrom);
        }
    }
}
