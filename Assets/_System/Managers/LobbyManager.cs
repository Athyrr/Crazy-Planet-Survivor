using _System.Audio;
using Unity.Cinemachine;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Serialization;

public class LobbyManager : MonoBehaviour
{
    [Tooltip("Camera used for the planet selection view (Galaxy).")]
    public CinemachineCamera PlanetSelectionCamera;

    [Tooltip("Camera used to zoom in on a specific planet.")]
    public CinemachineCamera PlanetFocusCamera;

    [Header("UI Controllers")]
    public CharacterShopUIController CharacterShopUIController;
    public PlanetSelectionUIController PlanetSelectionUIController;
    public AmuletShopUIController AmuletShopUIController;
    public MetaProgressionController MetaProgressionController;

    private EntityManager _entityManager;
    private EntityQuery _openCharacterSelectionViewQuery;
    private EntityQuery _openPlanetSelectionViewQuery;
    private EntityQuery _openAmuletShopViewQuery;
    private EntityQuery _openMetaProgressionViewQuery;

    private void OnEnable()
    {
        if (GameManager.Instance != null)
            GameManager.Instance.OnGameStateChanged += HandleStateChange;

        if (PlanetSelectionUIController != null)
            PlanetSelectionUIController.OnPlanetSelected += HandlePlanetFocus;
    }

    private void OnDisable()
    {
        if (GameManager.Instance != null)
            GameManager.Instance.OnGameStateChanged -= HandleStateChange;

        if (PlanetSelectionUIController != null)
            PlanetSelectionUIController.OnPlanetSelected -= HandlePlanetFocus;
    }

    private void Start()
    {
        _entityManager = World.DefaultGameObjectInjectionWorld.EntityManager;

        _openCharacterSelectionViewQuery = _entityManager.CreateEntityQuery(
            typeof(OpenCharactersShopRequest)
        );
        _openPlanetSelectionViewQuery = _entityManager.CreateEntityQuery(
            typeof(OpenPlanetSelectionViewRequest)
        );
        _openAmuletShopViewQuery = _entityManager.CreateEntityQuery(typeof(OpenAmuletShopRequest));
        _openMetaProgressionViewQuery = _entityManager.CreateEntityQuery(
            typeof(OpenMetaProgressionShopRequest)
        );
    }

    private void Update()
    {
        CheckOpenViewRequests();

        // Debug.Log("Current Game State: " + GameManager.Instance.GetGameState());
    }

    private void CheckOpenViewRequests()
    {
        // Check character selection view request
        if (!_openCharacterSelectionViewQuery.IsEmpty)
        {
            GameManager.Instance.ChangeState(EGameState.CharacterSelection);
            _entityManager.DestroyEntity(_openCharacterSelectionViewQuery);
        }

        // Check planet selection view request
        if (!_openPlanetSelectionViewQuery.IsEmpty)
        {
            GameManager.Instance.ChangeState(EGameState.PlanetSelection);
            _entityManager.DestroyEntity(_openPlanetSelectionViewQuery);
        }

        // Check amulet shop view request
        if (!_openAmuletShopViewQuery.IsEmpty)
        {
            GameManager.Instance.ChangeState(EGameState.AmuletShop);
            _entityManager.DestroyEntity(_openAmuletShopViewQuery);
        }

        // Check meta progression shop view request
        if (!_openMetaProgressionViewQuery.IsEmpty)
        {
            GameManager.Instance.ChangeState(EGameState.MetaProgression);
            _entityManager.DestroyEntity(_openMetaProgressionViewQuery);
        }
    }

    private void HandleStateChange(EGameState newState)
    {
        // On the main menu no lobby content is streamed in yet: keep every lobby view hidden so
        // nothing shows (or steals input) behind the main menu canvas.
        if (newState == EGameState.MainMenu)
        {
            PlanetSelectionUIController.gameObject.SetActive(false);
            // Slide the lobby views out (then they deactivate themselves). No-op if already inactive.
            CharacterShopUIController.CloseAnimated();
            AmuletShopUIController.CloseAnimated();
            MetaProgressionController.CloseAnimated();
            return;
        }

        // The planet-selection controller stays active outside the main menu (it owns the selection input).
        PlanetSelectionUIController.gameObject.SetActive(true);

        // Slide out whichever lobby view is currently open (then it deactivates itself). The incoming
        // view (opened just below) slides in at the same time, reading as a cross-slide.
        CharacterShopUIController.CloseAnimated();
        AmuletShopUIController.CloseAnimated();
        MetaProgressionController.CloseAnimated();

        bool isGalaxyMode = (newState == EGameState.PlanetSelection);
        if (isGalaxyMode)
        {
            PlanetSelectionCamera.Priority = 10;
        }
        else
        {
            PlanetSelectionCamera.Priority = -1;
            PlanetFocusCamera.Priority = -10;
        }

        switch (newState)
        {
            case EGameState.CharacterSelection:
                OpenCharacterSelectionView();
                break;
            case EGameState.PlanetSelection:
                OpenPlanetSelectionView();
                break;
            case EGameState.AmuletShop:
                OpenAmuletShopView();
                break;
            case EGameState.MetaProgression:
                OpenMetaProgressionView();
                break;
        }
    }

    private void OpenCharacterSelectionView()
    {
        CharacterShopUIController.gameObject.SetActive(true);
        CharacterShopUIController.OpenView();
    }

    private void OpenPlanetSelectionView()
    {
        PlanetSelectionUIController.gameObject.SetActive(true);
        PlanetSelectionUIController.OpenView();

        // Active planet selection camera
        PlanetSelectionCamera.Priority = 20;
    }

    private void OpenAmuletShopView()
    {
        AmuletShopUIController.gameObject.SetActive(true);
        AmuletShopUIController.OpenView();
    }

    private void OpenMetaProgressionView()
    {
        if (MetaProgressionController != null)
        {
            MetaProgressionController.gameObject.SetActive(true);
            MetaProgressionController.OpenView();
        }
    }

    private void HandlePlanetFocus(
        PlanetSO planet,
        Transform planetTransform,
        Vector3 focusOffset
    )
    {
        if (planet != null && planetTransform != null)
        {
            PlanetFocusCamera.Follow = planetTransform;
            PlanetFocusCamera.LookAt = planetTransform;

            var followComponent = PlanetFocusCamera.GetComponent<CinemachineFollow>();
            if (followComponent != null)
            {
                followComponent.FollowOffset = focusOffset;
            }

            PlanetFocusCamera.Priority = 30;
        }
        else
        {
            PlanetFocusCamera.Priority = 0;
            PlanetFocusCamera.Follow = null;
            PlanetFocusCamera.LookAt = null;
        }
    }
}
