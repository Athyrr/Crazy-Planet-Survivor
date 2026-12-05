using _System.Settings;
using Unity.Entities.Serialization;
using UnityEngine;

/// <summary>
/// Definition of one planet: a celestial body (position, radius and visual in the solar system plan, CelestialBodySO)
/// that also has a run scene. Adding a planet = one PlanetSO, its scene, an entry in the planets database
/// (PlanetsDatabaseSO) and, to show it in the sky, an entry in the solar system (SolarSystemSO). Carries no id: a
/// planet's runtime key is its index in the baked database. Nothing here is baked except Scene and the camera
/// override (PlanetsDatabaseAuthoring); FX and foliage are read on the managed side through GameManager.OnPlanetSelected.
/// </summary>
[CreateAssetMenu(fileName = "Planet_New", menuName = "Survivor/Planets/Planet")]
public class PlanetSO : CelestialBodySO
{
    [Header("Scene")]
    [Tooltip("Entity scene where the planet is played. Streamed by SceneLoadingSystem through the planets database.")]
    public EntitySceneReference Scene;

    [Header("Ambience")]
    [Tooltip("Ambient FX enabled by FxSelectorRenderer while this planet is loaded.")]
    public EPlanetFx Fx = EPlanetFx.None;

    [Tooltip("Foliage drawn by FoliageRenderer while this planet is loaded. Empty = no foliage.")]
    public FoliageData Foliage;

    [Header("Camera")]
    [Tooltip("Unchecked: the planet uses the global camera (CpBaseCameraSettings, read live, tunable in Play). " +
             "Checked: Camera below, baked with the planets database (rebake SC_Entity_Core after editing).")]
    public bool OverrideCamera;

    [Tooltip("Used only when Override Camera is checked.")]
    public CpBaseCameraSettings.CameraSettingsData Camera;

    [Header("Solar System View")]
    [Tooltip("Sky orientation while this planet is loaded (euler angles): the solar system root takes this rotation.")]
    public Vector3 SkyRotation;

    [Tooltip("Planet-selection focus camera offset from this planet's copy (CinemachineFollow, world space).")]
    public Vector3 FocusOffset;

    [Tooltip("Center of the planet in its run scene (PlanetDataAuthoring.WorldCenter), written by Sync Radii.")]
    public Vector3 RunCenter;

    /// <summary>Camera this planet uses: its override, else the global default.</summary>
    public CpBaseCameraSettings.CameraSettingsData EffectiveCamera => CpBaseCameraSettings.Resolve(OverrideCamera, Camera);
}
