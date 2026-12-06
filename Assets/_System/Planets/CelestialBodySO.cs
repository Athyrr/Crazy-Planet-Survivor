using UnityEngine;

/// <summary>
/// One body of the solar system plan (Sun, planet, scenery planet): where it sits in the plan and how big it is, in
/// game units (1 plan unit = 1 game unit). Read by SolarSystemView and its editor tools only; nothing here is baked.
/// PlanetSO derives from it: a playable planet is a body that also has a run scene.
/// </summary>
[CreateAssetMenu(fileName = "Body_New", menuName = "Survivor/Planets/Celestial Body")]
public class CelestialBodySO : EntityDefinitionSO
{
    [Header("Solar System")]
    [Tooltip("Position of the body's center in the solar system plan, in game units. The Sun stays at the origin.")]
    public Vector3 SystemPosition;

    [Tooltip("Radius in game units. A planet with a run scene: measured on that scene by Sync Radii, never typed.")]
    [Min(0f)]
    public float Radius;

    [Tooltip("Spin of the body's copy around its local up axis, in degrees per second. 0 = still. Visual only.")]
    public float SelfRotationSpeed;

    [Header("Visual")]
    [Tooltip("Non-playable visual copy shown in the solar system (lobby sky, planet selection, run sky). Written by " +
             "the WFC tool for WFC planets. Must never carry a PlanetDataAuthoring nor a collider.")]
    public GameObject VisualPrefab;

    [Tooltip("Radius of VisualPrefab at scale 1, in its own units: the copy is scaled by Radius / VisualNativeRadius. " +
             "WFC visual: the radius it was baked at (written by the WFC tool). Otherwise: the largest extent of the " +
             "root mesh, without the Atmosphere / Clouds shells.")]
    [Min(0f)]
    public float VisualNativeRadius;

    [Header("Atmosphere (shell on the solar system copy, written by Rebuild)")]
    [Tooltip("Shell color; alpha scales its opacity. Alpha 0 = no atmosphere.")]
    public Color AtmosphereColor = new Color(0.35f, 0.6f, 1f, 0f);

    [Tooltip("Shell hue on the night side (alpha unused); the same as AtmosphereColor for a single color.")]
    public Color AtmosphereNightColor = new Color(0.35f, 0.6f, 1f, 1f);

    [Tooltip("Shell radius = this x Radius.")]
    [Min(1.01f)]
    public float AtmosphereRadiusFactor = 1.2f;
}
