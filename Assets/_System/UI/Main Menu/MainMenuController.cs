using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Serialization;
using UnityEngine.UI;

/// <summary>
/// Controller for the main menu: Play (save slot screen), Options, Quit.
/// </summary>
public class MainMenuController : UIControllerBase, ISettingsControllerOwner, ISaveSlotsOwner
{
    [Header("Buttons (top to bottom)")]
    [FormerlySerializedAs("NewGameButton")]
    public Button PlayButton;
    public Button OptionsButton;

    [Tooltip("Optional. Leave unassigned if the menu has no Quit entry.")]
    public Button QuitButton;

    [Header("Save slots")]
    [Tooltip("Slot screen opened by Play. While it is open the menu buttons are hidden; it returns control via " +
             "OnSaveSlotsClosed().")]
    public SaveSlotsController SaveSlots;

    [Header("Options / Settings")]
    [Tooltip("Settings sub-panel opened by the Options button. While it is open the menu buttons are " +
             "hidden; the panel returns control via OnSettingsClosed().")]
    public SettingsPanelController SettingsPanel;

    [Tooltip("The buttons list (hidden while the settings panel is open). Defaults to this object.")]
    public GameObject MenuButtonsRoot;

    private GameInputs _inputs;
    private Button[] _buttons;
    private int _focusedIndex = -1;
    private NavRepeatFilter _nav;
    private bool _prevSendNavEvents = true;

    // Indices in _buttons (Play, Options, Quit).
    private const int PlayIndex = 0;
    private const int OptionsIndex = 1;

    private void Awake() => EnsureButtons();

    private void OnEnable()
    {
        EnsureButtons();
        ApplyLabelStyles();
        WireButtons(true);
        EnableInput();

        // Always open on the buttons page, never a leftover settings or slot page.
        if (SettingsPanel != null)
            SettingsPanel.gameObject.SetActive(false);
        if (SaveSlots != null)
            SaveSlots.gameObject.SetActive(false);
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(true);

        // Animate the menu buttons in (slide or fade — whichever IUIPanelAnimator is attached).
        if (MenuButtonsRoot != null && MenuButtonsRoot.TryGetComponent<IUIPanelAnimator>(out var menuAnim))
            menuAnim.Show();

        // Disable event system nav routing; we drive selection / submit ourselves.
        if (EventSystem.current != null)
        {
            _prevSendNavEvents = EventSystem.current.sendNavigationEvents;
            EventSystem.current.sendNavigationEvents = false;
        }

        _focusedIndex = -1;
        _nav.Reset();
        FocusButton(FirstUsableIndex());
    }

    private void OnDisable()
    {
        WireButtons(false);
        DisableInput();

        // If the panel hides while a sub-page is open, close it too.
        if (SettingsPanel != null && SettingsPanel.gameObject.activeSelf)
            SettingsPanel.gameObject.SetActive(false);
        if (SaveSlots != null && SaveSlots.gameObject.activeSelf)
            SaveSlots.gameObject.SetActive(false);

        if (EventSystem.current != null)
        {
            EventSystem.current.sendNavigationEvents = _prevSendNavEvents;

            if (IsOwnButton(EventSystem.current.currentSelectedGameObject))
                EventSystem.current.SetSelectedGameObject(null);
        }
    }

    // Actions (also public so they can be invoked from the inspector if needed)

    public void Play()
    {
        if (SaveSlots == null)
        {
            Debug.LogWarning("[MainMenuController] No SaveSlots wired — Play does nothing.");
            return;
        }

        // Hand off to the slot screen.
        DisableInput();
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(false);

        SaveSlots.Open(this);
    }

    /// <summary>Called back by the slot screen when the player goes back to the main menu.</summary>
    public void OnSaveSlotsClosed()
    {
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(true);

        EnableInput();

        _nav.Reset();
        _focusedIndex = -1;
        FocusButton(PlayIndex);
    }

    public void OpenOptions()
    {
        if (SettingsPanel == null)
        {
            Debug.LogWarning("[MainMenuController] No SettingsPanel wired — Options does nothing.");
            return;
        }

        // Hand off to the settings page.
        DisableInput();
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(false);

        SettingsPanel.Open(this);
    }

    /// <summary>Called back by the settings panel when it closes and restores the main menu.</summary>
    public void OnSettingsClosed()
    {
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(true);

        EnableInput();

        _nav.Reset();
        _focusedIndex = -1;
        FocusButton(OptionsIndex);
    }

    public void Quit()
    {
        if (GameManager.Instance != null)
            GameManager.Instance.Quit();
    }

    // Button wiring

    private void EnsureButtons()
    {
        if (_buttons == null)
            _buttons = new[] { PlayButton, OptionsButton, QuitButton };
    }

    // The buttons have no visible background: each button tints its own TMP label from the shared
    // CpUISettings palette (idle grey -> blue on hover/focus, greyed when disabled) via UILabelPalette.
    private void ApplyLabelStyles()
    {
        for (int i = 0; i < _buttons.Length; i++)
            UILabelPalette.ApplyToButton(_buttons[i]);
    }

    private void WireButtons(bool wire)
    {
        SetListener(PlayButton, Play, wire);
        SetListener(OptionsButton, OpenOptions, wire);
        SetListener(QuitButton, Quit, wire);
    }

    private static void SetListener(Button button, UnityAction action, bool wire)
    {
        if (button == null)
            return;

        if (wire)
            button.onClick.AddListener(action);
        else
            button.onClick.RemoveListener(action);
    }

    // Navigation / input (same explicit-input model as the pause menu)

    private void EnableInput()
    {
        _inputs ??= new GameInputs();

        // Remove before add so a second EnableInput (boot ordering, canvas toggle, sub-page round-trip)
        // can't double-subscribe OnNavigate — a doubled handler steps focus twice per push.
        _inputs.UI.Navigate.performed -= OnNavigate;
        _inputs.UI.Submit.performed -= OnSubmit;

        _inputs.UI.Navigate.performed += OnNavigate;
        _inputs.UI.Submit.performed += OnSubmit;
        _inputs.UI.Enable();
    }

    private void DisableInput()
    {
        if (_inputs == null)
            return;

        _inputs.UI.Navigate.performed -= OnNavigate;
        _inputs.UI.Submit.performed -= OnSubmit;
        _inputs.UI.Disable();
    }

    private void OnNavigate(InputAction.CallbackContext ctx)
    {
        // One discrete step per push (hysteresis filters analog jitter); vertical menu, so up = previous
        // / down = next and horizontal is ignored.
        switch (_nav.Evaluate(ctx.ReadValue<Vector2>()))
        {
            case NavDirection.Up: StepFocus(-1); break;
            case NavDirection.Down: StepFocus(1); break;
        }
    }

    private void OnSubmit(InputAction.CallbackContext ctx)
    {
        if (_focusedIndex < 0 || _focusedIndex >= _buttons.Length)
            return;

        var button = _buttons[_focusedIndex];
        if (button != null && button.interactable)
            button.onClick.Invoke();
    }

    private void StepFocus(int direction)
    {
        int count = _buttons.Length;
        int index = _focusedIndex < 0 ? 0 : _focusedIndex;

        // Walk in the requested direction, skipping null / non-interactable entries.
        for (int i = 0; i < count; i++)
        {
            index = ((index + direction) % count + count) % count;
            if (_buttons[index] != null && _buttons[index].interactable)
            {
                FocusButton(index);
                return;
            }
        }
    }

    private void FocusButton(int index)
    {
        if (index < 0 || index >= _buttons.Length)
            return;

        var button = _buttons[index];
        if (button == null || !button.interactable)
            return;

        _focusedIndex = index;

        // Selection drives the button's highlight; submit is still handled by us (nav events off).
        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(button.gameObject);
    }

    private int FirstUsableIndex()
    {
        for (int i = 0; i < _buttons.Length; i++)
            if (_buttons[i] != null && _buttons[i].interactable)
                return i;
        return -1;
    }

    private bool IsOwnButton(GameObject go)
    {
        if (go == null)
            return false;

        for (int i = 0; i < _buttons.Length; i++)
            if (_buttons[i] != null && _buttons[i].gameObject == go)
                return true;
        return false;
    }
}
