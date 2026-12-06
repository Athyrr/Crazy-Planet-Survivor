using UnityEngine;

/// <summary>
/// Per-body values of the analytic atmosphere shell (CrazyPlanet/SolarSystem/AtmosphereShell), written by the
/// solar system Rebuild tool and pushed to the renderer through a property block, so all shells share one material.
/// </summary>
[ExecuteAlways]
[RequireComponent(typeof(MeshRenderer))]
public class AtmosphereShell : MonoBehaviour
{
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int NightColorId = Shader.PropertyToID("_NightColor");
    private static readonly int PlanetRatioId = Shader.PropertyToID("_PlanetRatio");

    public Color Color = new Color(0.35f, 0.6f, 1f, 1f);
    [Tooltip("Hue on the night side; the same as Color for a single color.")]
    public Color NightColor = new Color(0.35f, 0.6f, 1f, 1f);
    [Tooltip("Planet radius / shell radius.")]
    [Range(0.5f, 0.99f)] public float PlanetRatio = 0.833f;

    private MaterialPropertyBlock _block;

    private void OnEnable() => Apply();

    private void OnValidate() => Apply();

    public void Apply()
    {
        var meshRenderer = GetComponent<MeshRenderer>();
        if (meshRenderer == null)
            return;
        _block ??= new MaterialPropertyBlock();
        meshRenderer.GetPropertyBlock(_block);
        _block.SetColor(ColorId, Color);
        _block.SetColor(NightColorId, NightColor);
        _block.SetFloat(PlanetRatioId, PlanetRatio);
        meshRenderer.SetPropertyBlock(_block);
    }
}
