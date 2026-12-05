using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// A selectable planet copy of the solar system (playable planets only, added by the Rebuild tool): hover, click and
/// outline in the planet-selection view. Its focus offset is PlanetSO.FocusOffset; its spin is SolarSystemView's.
/// </summary>
[RequireComponent(typeof(Collider))]
public class PlanetComponent : MonoBehaviour,
    IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
{
    [Tooltip("Planet this copy selects.")]
    public PlanetSO Planet;

    private PlanetSelectionUIController _controller;
    private bool _isHovered;

    // Outline shown only on the hovered playable planet while the planet-selection view is open.
    private Outline _outline;

    private bool IsPlayable => Planet != null;

    private void Awake()
    {
        _controller = FindFirstObjectByType<PlanetSelectionUIController>();
        _outline = GetComponent<Outline>();
        if (_outline != null)
            _outline.enabled = false;
    }

    private void OnEnable()
    {
        if (_controller == null)
            _controller = FindFirstObjectByType<PlanetSelectionUIController>();
        if (_controller != null)
            _controller.OnPlanetHovered += HandleHoverChanged;

        _isHovered = false;
        if (GameManager.Instance != null)
        {
            GameManager.Instance.OnGameStateChanged += HandleGameStateChanged;
            ApplyOutline(GameManager.Instance.GetGameState());
        }
    }

    private void OnDisable()
    {
        if (_controller != null)
            _controller.OnPlanetHovered -= HandleHoverChanged;
        if (GameManager.Instance != null)
            GameManager.Instance.OnGameStateChanged -= HandleGameStateChanged;
    }

    private void HandleGameStateChanged(EGameState newState) => ApplyOutline(newState);

    /// <summary>Outline is on only for the hovered playable planet while the planet-selection view is open.</summary>
    private void ApplyOutline(EGameState state)
    {
        if (_outline == null)
            return;
        bool shouldOutline = IsPlayable && state == EGameState.PlanetSelection && _isHovered;
        if (_outline.enabled != shouldOutline)
            _outline.enabled = shouldOutline;
    }

    private void HandleHoverChanged(PlanetSO planet)
    {
        _isHovered = IsPlayable && planet == Planet;
        if (GameManager.Instance != null)
            ApplyOutline(GameManager.Instance.GetGameState());
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (!IsPlayable || !IsSelecting())
            return;
        _controller?.HoverPlanet(Planet);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (!IsPlayable || !IsSelecting())
            return;
        _controller?.ClearHover(Planet);
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (!IsPlayable || !IsSelecting())
            return;
        _controller?.ClickPlanet(this);
    }

    private static bool IsSelecting() =>
        GameManager.Instance != null && GameManager.Instance.GetGameState() == EGameState.PlanetSelection;
}
