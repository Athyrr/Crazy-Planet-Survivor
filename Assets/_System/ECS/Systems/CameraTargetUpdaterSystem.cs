using _System.Settings;
using Unity.Cinemachine;
using Unity.Transforms;
using Unity.Entities;
using UnityEngine;
using Unity.Mathematics;

/// <summary>
/// Synchronizes a managed Cinemachine camera target with the ECS Player's position.
/// This system handles spherical orientation (Parallel Transport) to ensure the camera 
/// behaves correctly as the player moves around the planet.
/// </summary>
[UpdateInGroup(typeof(LateSimulationSystemGroup))]
public partial class CameraTargetUpdaterSystem : SystemBase
{
    private Transform _cameraTargetTransform;
    private CinemachineOrbitalFollow _cameraTargetFollow;
    private CinemachineHardLookAt _cameraHardLookAt;
    private bool _initialized;

    // Player entity the rig is currently following. The camera rig persists across scene
    // reloads, so a new run / respawn must re-seed the orientation rather than carry over
    // the previous run's drifted 'up' vector.
    private Entity _lastPlayerEntity;

    // Last known planet center: the pivot keeps it while a load has no PlanetData yet (never snaps back to zero).
    private float3 _planetCenter;

    protected override void OnCreate()
    {
        RequireForUpdate<Player>();
        _initialized = false;
        _lastPlayerEntity = Entity.Null;
        _planetCenter = float3.zero;
    }

    protected override void OnUpdate()
    {
        // Ensure we have valid references to the managed camera components
        if (!_initialized || _cameraTargetTransform == null)
        {
            InitializeCameraTarget();
            if (!_initialized) return;
        }

        // Retrieve Player position from ECS
        Entity playerEntity = SystemAPI.GetSingletonEntity<Player>();

        // A new run / respawn produces a fresh player entity. Since the camera rig persists,
        // re-seed the orientation this frame instead of inheriting the previous run's drifted up.
        bool playerChanged = playerEntity != _lastPlayerEntity;
        _lastPlayerEntity = playerEntity;

        // A character swap preserves the player's position/rotation, so the camera should keep its
        // current orientation rather than re-seed to world up (which would snap the angle). The tag
        // is only relevant on the frame the swapped player first appears; consume it right after.
        bool preserveOrientation = false;
        if (playerChanged && EntityManager.HasComponent<PreserveCameraOrientation>(playerEntity))
        {
            preserveOrientation = true;
            EntityManager.RemoveComponent<PreserveCameraOrientation>(playerEntity);
        }

        LocalTransform playerTransform = SystemAPI.GetComponentRO<LocalTransform>(playerEntity).ValueRO;

        if (SystemAPI.TryGetSingleton<PlanetData>(out var planetData))
            _planetCenter = planetData.Center;

        float3 playerPos = playerTransform.Position;
        float3 fromCenter = playerPos - _planetCenter;
        float dist = math.length(fromCenter);

        // Calculate direction towards the planet center (Gravity/Down direction)
        float3 toCenter = dist > math.EPSILON ? -fromCenter / dist : new float3(0, -1, 0);

        // The target transform stays at the planet center to act as a pivot
        _cameraTargetTransform.position = (Vector3)_planetCenter;

        Vector3 currentUp = (playerChanged && !preserveOrientation) ? Vector3.up : _cameraTargetTransform.up;
        if (math.abs(math.dot(toCenter, (float3)currentUp)) > 0.99f) currentUp = math.rotate(playerTransform.Rotation, new float3(0, 0, 1));

        _cameraTargetTransform.rotation = Quaternion.LookRotation(toCenter, currentUp);
        
        float radiusOffset = 35f; // fallback used when no planet data / settings asset is available
        if (CpBaseCameraSettings.I != null && SystemAPI.HasSingleton<PlanetData>())
        {
            // The loaded planet's baked override, else the live global camera (CpBaseCameraSettings.Resolve).
            bool overrideCamera = false;
            var planetCamera = default(CpBaseCameraSettings.CameraSettingsData);
            if (SystemAPI.TryGetSingleton<CurrentPlanet>(out var current)
                && SystemAPI.TryGetSingletonBuffer<PlanetEntry>(out var entries, true)
                && current.TryGetEntry(entries, out var entry))
            {
                overrideCamera = entry.OverrideCamera;
                planetCamera = entry.Camera;
            }
            var cam = CpBaseCameraSettings.Resolve(overrideCamera, planetCamera);

            radiusOffset = cam.RadiusOffset;
            _cameraTargetFollow.VerticalAxis.Value = cam.VerticalAxis;
            _cameraTargetFollow.RadialAxis.Value = cam.RadialAxis;

            if (_cameraHardLookAt != null)
                _cameraHardLookAt.LookAtOffset = new Vector3(0f, dist + cam.LookAtOffsetY, 0f);
        }

        // Smoothly interpolate the camera radius to prevent jittering caused by rapid height changes (e.g., terrain height maps)
        _cameraTargetFollow.Radius = math.lerp(_cameraTargetFollow.Radius, dist + radiusOffset, SystemAPI.Time.DeltaTime * 5f);
    }

    /// <summary>
    /// Locates the CameraTargetComponent in the scene to establish a link between ECS and GameObjects.
    /// </summary>
    private void InitializeCameraTarget()
    {
        var cameraTarget = CameraTargetComponent.Instance != null
            ? CameraTargetComponent.Instance
            : GameObject.FindFirstObjectByType<CameraTargetComponent>();

        if (cameraTarget == null)
            return;

        _cameraTargetTransform = cameraTarget.transform;
        _cameraTargetFollow = cameraTarget.CameraTargetFollow;
        // The aim (HardLookAt) lives on the same CinemachineCamera GameObject as the orbital body.
        _cameraHardLookAt = _cameraTargetFollow != null
            ? _cameraTargetFollow.GetComponent<CinemachineHardLookAt>()
            : null;
        _initialized = true;
    }

    protected override void OnDestroy()
    {
        _cameraTargetTransform = null;
        _initialized = false;
    }
}