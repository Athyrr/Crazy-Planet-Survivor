using Unity.Entities;
using Unity.Mathematics;

/// <summary>Locomotion state of a Follow Summon (pet): persistent Reynolds velocity (same model as
/// FlowFieldFollowerMovement), the leash hysteresis, the smoothed pack heading and the persistent movement target.
/// Present on every agent, read only for Mobility Follow.</summary>
public struct SummonFollow : IComponentData
{
    public float3 Velocity;
    public bool Returning;

    /// <summary>Smoothed pack heading (unit tangent at the owner); zero = not initialised yet, set from the owner's
    /// forward on first use.</summary>
    public float3 Heading;

    /// <summary>Movement target chosen last frame (kept by the Spread rule while still valid); Entity.Null when none.</summary>
    public Entity Target;
}
