using UnityEngine;

/// <summary>Marks one body copy of the solar system root (created by the Rebuild tool, one per body).</summary>
[DisallowMultipleComponent]
public class SystemBodyCopy : MonoBehaviour
{
    [Tooltip("Body this copy shows. Written by the Rebuild tool.")]
    public CelestialBodySO Body;
}
