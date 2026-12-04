using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Serialization;
using UnityEngine.UI;

/// <summary>
/// Controller for the main menu: Continue (loads the valid slot played most recently), New Game and Load (the save slot
/// screen in its two modes), Options, Quit. Continue and Load stay in place but are greyed and skipped by the navigation
/// when there is nothing to load; both are re-evaluated each time the menu is shown and when the slot screen closes.
/// </summary>
public class MainMenuController : UIControllerBase, ISettingsControllerOwner, ISaveSlotsOwner
{
    [Header("Buttons (top to bottom)")]
    [Tooltip("Loads the valid slot played most recently. Greyed when no slot is valid.")]
    public Button ContinueButton;

    [FormerlySerializedAs("PlayButton")]
    public Button NewGameButton;

    [Tooltip("Opens the slot screen to load or delete a save. Greyed when no slot holds a save that could be read.")]
    public Button LoadButton;

    public Button OptionsButton;

    [Tooltip("Optional. Leave unassigned if the menu has no Quit entry.")]
    public Button QuitButton;

    [Header("Save slots")]
    [Tooltip("Slot screen opened by New Game and Load. While it is open the menu buttons are hidden; it returns " +
             "control via OnSaveSlotsClosed().")]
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
    private int _slotsOpenerIndex = NewGameIndex;
    private bool _starting;

    // Indices in _buttons (Continue, New Game, Load, Options, Quit).
    private const int ContinueIndex = 0;
    private const int NewGameIndex = 1;
    private const int LoadIndex = 2;
    private const int OptionsIndex = 3;

    private void Awake() => EnsureButtons();

    private void OnEnable()
    {
        _starting = false;
        EnsureButtons();
        RefreshSaveButtons();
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
        FocusButton(DefaultFocusIndex());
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

    public void Continue()
    {
        if (_starting)
            return;

        int slot = SaveSlotsController.MostRecentValidSlot(SaveSlotsController.ReadAllSlots());
        if (slot == 0 || !SaveManager.LoadSlot(slot))
        {
            // The slots changed on disk since the menu was shown: show the menu as it is now.
            RefreshSaveButtons();
            _focusedIndex = -1;
            FocusButton(DefaultFocusIndex());
            return;
        }

        _starting = true;
        if (GameManager.Instance != null)
            GameManager.Instance.StartNewGame();
    }

    public void OpenNewGame() => OpenSaveSlots(SaveSlotsMode.NewGame, NewGameIndex);

    public void OpenLoad() => OpenSaveSlots(SaveSlotsMode.Load, LoadIndex);

    private void OpenSaveSlots(SaveSlotsMode mode, int openerIndex)
    {
        if (_starting)
            return;
        if (SaveSlots == null)
        {
            Debug.LogWarning("[MainMenuController] No SaveSlots wired — New Game and Load do nothing.");
            return;
        }

        // Hand off to the slot screen.
        _slotsOpenerIndex = openerIndex;
        DisableInput();
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(false);

        SaveSlots.Open(this, mode);
    }

    /// <summary>Called back by the slot screen when the player goes back to the main menu.</summary>
    public void OnSaveSlotsClosed()
    {
        // A delete on the slot screen can change what Continue and Load offer.
        RefreshSaveButtons();
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(true);

        EnableInput();

        _nav.Reset();
        _focusedIndex = -1;
        FocusButton(IsUsable(_slotsOpenerIndex) ? _slotsOpenerIndex : DefaultFocusIndex());
    }

    public void OpenOptions()
    {
        if (_starting)
            return;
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

    // Save-dependent buttons

    // Continue needs a valid slot. Load also opens for a damaged one (it can be deleted there), but not for a slot that
    // could not be read right now: nothing can be done with it.
    private void RefreshSaveButtons()
    {
        var slots = SaveSlotsController.ReadAllSlots();
        bool anyLoadable = false;
        foreach (var slot in slots)
            anyLoadable |= slot.State == ESaveSlotState.Valid || (slot.State == ESaveSlotState.Damaged && !slot.ReadFailed);

        SetUsable(ContinueButton, SaveSlotsController.MostRecentValidSlot(slots) > 0);
        SetUsable(LoadButton, anyLoadable);
    }

    // A greyed button keeps its place: the label tint turns to the disabled color, StepFocus / FocusButton skip it and
    // its hover pop is off.
    private static void SetUsable(Button button, bool usable)
    {
        if (button == null)
            return;

        button.interactable = usable;
        if (button.TryGetComponent<UIButtonHover>(out var hover))
            hover.enabled = usable;
    }

    // Continue when there is something to continue, otherwise New Game.
    private int DefaultFocusIndex()
    {
        if (IsUsable(ContinueIndex))
            return ContinueIndex;
        if (IsUsable(NewGameIndex))
            return NewGameIndex;
        return FirstUsableIndex();
    }

    private bool IsUsable(int index)
        => index >= 0 && index < _buttons.Length && _buttons[index] != null && _buttons[index].interactable;

    // Button wiring

    private void EnsureButtons()
    {
        if (_buttons == null)
            _buttons = new[] { ContinueButton, NewGameButton, LoadButton, OptionsButton, QuitButton };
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
        SetListener(ContinueButton, Continue, wire);
        SetListener(NewGameButton, OpenNewGame, wire);
        SetListener(LoadButton, OpenLoad, wire);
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
        if (_starting || _focusedIndex < 0 || _focusedIndex >= _buttons.Length)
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
