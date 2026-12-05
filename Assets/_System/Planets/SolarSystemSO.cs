using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The solar system plan: the Sun (fixed at the plan origin) and the ordered list of the other bodies. Belonging to
/// the system = being listed here (Sandbox is not). Read by SolarSystemView and its editor tools; nothing is baked.
/// </summary>
[CreateAssetMenu(fileName = "SolarSystem", menuName = "Survivor/Planets/Solar System")]
public class SolarSystemSO : ScriptableObject
{
    [Tooltip("The Sun: always at the plan origin (its SystemPosition stays zero).")]
    public CelestialBodySO Sun;

    [Tooltip("Every other body of the system: lobby, playable planets, scenery planets.")]
    public List<CelestialBodySO> Bodies = new();

    /// <summary>The Sun first (when set), then Bodies in order; null entries skipped.</summary>
    public IEnumerable<CelestialBodySO> AllBodies
    {
        get
        {
            if (Sun != null)
                yield return Sun;
            if (Bodies == null)
                yield break;
            foreach (CelestialBodySO body in Bodies)
                if (body != null)
                    yield return body;
        }
    }

    /// <summary>True when the body is the Sun or listed in Bodies.</summary>
    public bool Contains(CelestialBodySO body) =>
        body != null && (body == Sun || (Bodies != null && Bodies.Contains(body)));
}
