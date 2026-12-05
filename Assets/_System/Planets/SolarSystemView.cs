using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Root of the solar system in SC_Main: one copy per body (children of BodiesRoot, each with a SystemBodyCopy), the
/// backdrop (BackdropRoot) and the planet-selection camera, laid out in plan units at the root's reference pose
/// (origin, identity, scale 1). At runtime it only moves the root: AnchorOn(planet) puts that planet's plan position
/// on its run center, rotated by its SkyRotation, and hides its copy. Hidden on the main menu and for any planet
/// outside the system (Sandbox).
/// </summary>
public class SolarSystemView : MonoBehaviour
{
    [Tooltip("The solar system plan this root shows.")]
    public SolarSystemSO SolarSystem;

    [Tooltip("Parent of the body copies, managed by the Rebuild tool. Hidden with the backdrop.")]
    public Transform BodiesRoot;

    [Tooltip("Parent of the backdrop (galaxy circles). Hidden with the bodies.")]
    public Transform BackdropRoot;

    [Header("Selection outline (copied onto the playable copies by Rebuild)")]
    public Outline.Mode OutlineMode = Outline.Mode.OutlineAll;
    public Color OutlineColor = Color.white;
    [Range(0f, 10f)] public float OutlineWidth = 2f;
    public bool PrecomputeOutline = true;

    [Header("Sun light (child of the Sun copy, written by Rebuild)")]
    public Color SunLightColor = Color.white;
    [Min(0f)] public float SunLightIntensity = 10000f;
    [Tooltip("Point light range = this x the distance from the Sun to the farthest body.")]
    [Min(0f)] public float SunLightRangeFactor = 1.25f;

    [Header("Orbits (child 'Orbits' of the root, written by Rebuild; shown on planet selection only)")]
    public bool ShowOrbits = true;
    public Material OrbitMaterial;
    public Color OrbitColor = new Color(0.55f, 0.8f, 1f, 0.22f);
    [Min(0f)] public float OrbitWidth = 6f;
    [Min(3)] public int OrbitSegments = 256;
    [Tooltip("Parent of the orbit lines, managed by the Rebuild tool.")]
    public Transform OrbitsRoot;

    [Header("Sun corona (quad under the Sun copy, written by Rebuild)")]
    public Material CoronaMaterial;
    public Color CoronaColor = new Color(1f, 0.55f, 0.12f, 1f);
    [Tooltip("Quad width = 2 x this x the Sun radius.")]
    [Min(0f)] public float CoronaRadiusFactor = 1.6f;

    [Header("Atmospheres (sphere shell under each copy whose body has an atmosphere color, written by Rebuild)")]
    public Material AtmosphereMaterial;

    private static readonly int SunPositionId = Shader.PropertyToID("_SolarSunPositionWS");

    private readonly Dictionary<CelestialBodySO, SystemBodyCopy> _copies = new();
    private PlanetSO _anchored;
    private bool _subscribed;
    private bool _visible;
    private bool _inSelection;

    /// <summary>Planet the root is anchored on; null while hidden.</summary>
    public PlanetSO AnchoredPlanet => _anchored;

    /// <summary>
    /// Root pose that puts the planet's plan position on its run center: rotation q = Euler(SkyRotation),
    /// position = RunCenter - q * SystemPosition.
    /// </summary>
    public static void ComputeRootPose(PlanetSO planet, out Vector3 position, out Quaternion rotation)
    {
        rotation = Quaternion.Euler(planet.SkyRotation);
        position = planet.RunCenter - rotation * planet.SystemPosition;
    }

    private void Awake()
    {
        CollectCopies();
        SetVisible(false);
    }

    // GameManager.Instance is assigned in its Awake: subscribe in Start.
    private void Start()
    {
        if (GameManager.Instance == null)
            return;
        GameManager.Instance.OnPlanetSelected += HandlePlanetSelected;
        GameManager.Instance.OnGameStateChanged += HandleGameStateChanged;
        _subscribed = true;
        _inSelection = GameManager.Instance.GetGameState() == EGameState.PlanetSelection;
        RefreshOrbits();
    }

    private void OnDestroy()
    {
        if (!_subscribed || GameManager.Instance == null)
            return;
        GameManager.Instance.OnPlanetSelected -= HandlePlanetSelected;
        GameManager.Instance.OnGameStateChanged -= HandleGameStateChanged;
    }

    private void CollectCopies()
    {
        _copies.Clear();
        if (BodiesRoot == null)
            return;
        foreach (SystemBodyCopy copy in BodiesRoot.GetComponentsInChildren<SystemBodyCopy>(true))
            if (copy.Body != null && !_copies.ContainsKey(copy.Body))
                _copies.Add(copy.Body, copy);
    }

    private void HandlePlanetSelected(PlanetSO planet)
    {
        if (planet != null && SolarSystem != null && SolarSystem.Contains(planet))
            AnchorOn(planet);
        else
            SetVisible(false);
    }

    private void HandleGameStateChanged(EGameState state)
    {
        _inSelection = state == EGameState.PlanetSelection;
        if (state == EGameState.MainMenu)
            SetVisible(false);
        RefreshOrbits();
    }

    private void RefreshOrbits()
    {
        if (OrbitsRoot != null)
            OrbitsRoot.gameObject.SetActive(ShowOrbits && _visible && _inSelection);
    }

    /// <summary>Moves the root so the planet's plan position sits on its run center, shows the system, hides the planet's copy.</summary>
    public void AnchorOn(PlanetSO planet)
    {
        if (planet == null)
            return;
        ComputeRootPose(planet, out Vector3 position, out Quaternion rotation);
        transform.SetPositionAndRotation(position, rotation);
        // The Sun sits at the root origin: the atmosphere shells light their day side from there.
        Shader.SetGlobalVector(SunPositionId, position);
        SetVisible(true);
        _anchored = planet;
        foreach (KeyValuePair<CelestialBodySO, SystemBodyCopy> pair in _copies)
            pair.Value.gameObject.SetActive(pair.Key != planet);
    }

    /// <summary>Shows or hides the bodies and the backdrop (the selection camera stays, driven by its priority).</summary>
    public void SetVisible(bool visible)
    {
        if (BodiesRoot != null)
            BodiesRoot.gameObject.SetActive(visible);
        if (BackdropRoot != null)
            BackdropRoot.gameObject.SetActive(visible);
        _visible = visible;
        if (!visible)
            _anchored = null;
        RefreshOrbits();
    }

    private void Update()
    {
        if (_anchored == null)
            return;
        float dt = Time.deltaTime;
        foreach (KeyValuePair<CelestialBodySO, SystemBodyCopy> pair in _copies)
        {
            float speed = pair.Key.SelfRotationSpeed;
            if (speed != 0f && pair.Value.gameObject.activeSelf)
                pair.Value.transform.Rotate(Vector3.up, speed * dt, Space.Self);
        }
    }
}
