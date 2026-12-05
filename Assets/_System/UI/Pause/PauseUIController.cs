using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Controller for the pause menu, opened in a run and in the lobby. In the lobby the Abandon entry is hidden.
/// Save forces a write of the active save and briefly shows the result on its label.
/// </summary>
public class PauseUIController : UIControllerBase, ISettingsControllerOwner
{
    [Header("Buttons (top to bottom)")] public Button ResumeButton;

    [Tooltip("In-run only: hidden when the pause menu is opened from the lobby.")]
    public Button AbandonButton;

    [Tooltip("Writes the active save now. Not interactable while no save slot is loaded.")]
    public Button SaveButton;

    public Button OptionsButton;

    [Tooltip("Returns to the main menu. In a run it asks for a confirmation first (the run is lost); in the lobby it acts at once.")]
    public Button MainMenuButton;

    public Button QuitButton;

    [Header("Main menu confirmation (run only)")]
    [Tooltip("Overlay shown over the buttons while the confirmation is open. Starts hidden.")]
    public GameObject ConfirmRoot;

    [Tooltip("Focused first: backing out is the default.")]
    public Button ConfirmCancelButton;

    public Button ConfirmReturnButton;

    [Header("Options / Settings")]
    [Tooltip("Settings sub-panel opened by the Options button. While it is open the menu buttons are " +
             "hidden and pause input is suspended; the panel returns control via OnSettingsClosed().")]
    public SettingsPanelController SettingsPanel;

    [Tooltip("The buttons list (hidden while the settings panel is open). Defaults to this object.")]
    public GameObject MenuButtonsRoot;

    [Header("Run")]
    [Tooltip("Owns the pause state and what Resume returns to. Auto-found if left unassigned.")]
    public RunManager RunManager;

    [Header("Save feedback")]
    [SerializeField] private string _savedLabel = "Saved";
    [SerializeField] private string _saveFailedLabel = "Save failed";
    [SerializeField] private float _saveFeedbackDuration = 1.5f;

    private GameInputs _inputs;
    private Button[] _buttons;
    private int _focusedIndex = -1;
    private NavRepeatFilter _nav;
    private bool _prevSendNavEvents = true;
    private TMP_Text _saveLabel;
    private string _saveLabelDefault;
    private Coroutine _saveFeedback;

    private bool _confirming;          // main menu confirmation open
    private bool _confirmOnReturn;     // focus on the confirmation's Return button; false = Cancel
    private float _confirmOpenedAt;    // Time.unscaledTime when the confirmation opened
    private bool _leaving;             // the return to the main menu was requested: ignore further input
    private bool _navRestored;         // sendNavigationEvents already handed back (before the main menu snapshots it)
    private int _subPanelClosedFrame = -1; // frame a confirmation / settings page closed (see BlocksPauseToggle)

    /// <summary>
    /// True while Esc / Start must not toggle the pause: the confirmation or the settings page is open (that press
    /// only closes it), it closed this very frame (Esc also reaches the toggle), or the return to the main menu was
    /// requested and the state has not flipped yet.
    /// </summary>
    public bool BlocksPauseToggle => _leaving || _confirming
        || (SettingsPanel != null && SettingsPanel.gameObject.activeSelf)
        || Time.frameCount == _subPanelClosedFrame;

    // Indices in _buttons (Resume, Abandon, Save, Options, Main Menu, Quit).
    private const int OptionsIndex = 3;
    private const int MainMenuIndex = 4;

    private void Awake()
    {
        EnsureButtons();
        if (RunManager == null)
            RunManager = FindAnyObjectByType<RunManager>(FindObjectsInactive.Include);
        if (SaveButton != null)
        {
            _saveLabel = SaveButton.GetComponentInChildren<TMP_Text>(true);
            if (_saveLabel != null)
                _saveLabelDefault = _saveLabel.text;
        }
    }

    private void OnEnable()
    {
        // Play the panel's entrance animation (slide or fade — whichever IUIPanelAnimator is attached).
        // Uses unscaled time so it plays while paused.
        if (TryGetComponent<IUIPanelAnimator>(out var animator))
            animator.Show();

        EnsureButtons();
        WireButtons(true);
        EnableInput();

        // Always open the pause menu on the buttons page, never a leftover settings page or confirmation.
        _confirming = false;
        _leaving = false;
        _navRestored = false;
        if (ConfirmRoot != null)
            ConfirmRoot.SetActive(false);
        if (SettingsPanel != null)
            SettingsPanel.gameObject.SetActive(false);
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(true);

        // Lobby pause: nothing to abandon. Save needs a loaded slot.
        if (AbandonButton != null)
            AbandonButton.gameObject.SetActive(RunManager == null || !RunManager.IsLobbyPause);
        if (SaveButton != null)
            SaveButton.interactable = SaveManager.ActiveSlot != 0;
        ResetSaveLabel();

        // Disable event system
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

        if (_saveFeedback != null)
        {
            StopCoroutine(_saveFeedback);
            _saveFeedback = null;
        }
        ResetSaveLabel();

        _confirming = false;
        if (ConfirmRoot != null)
            ConfirmRoot.SetActive(false);

        // If the panel hides while settings is open (e.g. the run resumes), close settings too.
        if (SettingsPanel != null && SettingsPanel.gameObject.activeSelf)
            SettingsPanel.gameObject.SetActive(false);

        if (EventSystem.current != null)
        {
            // Already handed back by ConfirmReturn: the main menu has since snapshotted its own value.
            if (!_navRestored)
                EventSystem.current.sendNavigationEvents = _prevSendNavEvents;

            if (IsOwnButton(EventSystem.current.currentSelectedGameObject))
                EventSystem.current.SetSelectedGameObject(null);
        }

        // The return is over once the panel is hidden: don't swallow a pause toggle in the next run.
        _leaving = false;
    }

    // Actions (also public so they can be invoked from the inspector if needed)

    public void Resume()
    {
        if (_leaving)
            return;

        if (RunManager != null)
            RunManager.Resume();
        else if (GameManager.Instance != null)
            GameManager.Instance.ChangeState(EGameState.Running);
    }

    public void Abandon()
    {
        if (_leaving)
            return;

        if (GameManager.Instance != null)
            GameManager.Instance.ReturnToLobby();
    }

    /// <summary>Forces a write of the active save (nothing to write counts as saved) and flashes the result.</summary>
    public void Save()
    {
        if (_leaving)
            return;

        bool written = SaveManager.ForceWrite();
        ShowSaveFeedback(!written && SaveManager.LastWriteFailed ? _saveFailedLabel : _savedLabel);
    }

    public void OpenOptions()
    {
        if (_leaving)
            return;

        if (SettingsPanel == null)
        {
            Debug.LogWarning("[PauseUIController] No SettingsPanel wired — Options does nothing.");
            return;
        }

        // Hand off to the settings page
        DisableInput();
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(false);

        SettingsPanel.Open(this);
    }

    /// <summary>Called back by the settings panel when it closes and restores the pause menu.</summary>
    public void OnSettingsClosed()
    {
        if (MenuButtonsRoot != null)
            MenuButtonsRoot.SetActive(true);

        EnableInput();

        _subPanelClosedFrame = Time.frameCount;
        _nav.Reset();
        _focusedIndex = -1;
        FocusButton(OptionsIndex);
    }

    public void Quit()
    {
        if (_leaving)
            return;

        if (GameManager.Instance != null)
            GameManager.Instance.Quit();
    }

    /// <summary>Lobby: back to the main menu at once. Run: asks first, since the run is lost.</summary>
    public void MainMenu()
    {
        // Also ignored while the panel fades out after a Resume: the state is no longer Paused, so the lobby / run
        // decision below would be wrong.
        if (_leaving || _confirming
            || (GameManager.Instance != null && GameManager.Instance.GetGameState() != EGameState.Paused))
            return;

        bool lobby = RunManager != null && RunManager.IsLobbyPause;
        if (lobby)
            ConfirmReturn();
        else
            OpenConfirm();
    }

    private void OpenConfirm()
    {
        if (ConfirmRoot == null)
        {
            Debug.LogWarning("[PauseUIController] No ConfirmRoot wired: returning to the main menu without asking.");
            ConfirmReturn();
            return;
        }

        _confirming = true;
        _confirmOpenedAt = Time.unscaledTime;
        _confirmOnReturn = false;
        ConfirmRoot.SetActive(true);
        _nav.Reset();
        FocusConfirm();
    }

    private void CloseConfirm()
    {
        if (!_confirming)
            return;

        _confirming = false;
        _subPanelClosedFrame = Time.frameCount;
        if (ConfirmRoot != null)
            ConfirmRoot.SetActive(false);
        _nav.Reset();
        _focusedIndex = -1;
        FocusButton(MainMenuIndex);
    }

    // Pointer activation of Return: ignored while the confirmation just opened, so the click that opened it
    // (or the second press of a double-click) cannot confirm it.
    private void OnConfirmReturnClicked()
    {
        if (!_confirming || !SaveSlotsController.CanPointerConfirm(_confirmOpenedAt, Time.unscaledTime))
            return;
        ConfirmReturn();
    }

    private void ConfirmReturn()
    {
        if (_leaving)
            return;

        _leaving = true;
        _confirming = false;
        if (ConfirmRoot != null)
            ConfirmRoot.SetActive(false);

        // Hand sendNavigationEvents back NOW: the main menu snapshots it when it opens (before this panel's fade-out
        // ends), and would otherwise keep our "off" for the rest of the session.
        if (EventSystem.current != null && !_navRestored)
        {
            EventSystem.current.sendNavigationEvents = _prevSendNavEvents;
            _navRestored = true;
        }

        if (GameManager.Instance != null)
            GameManager.Instance.ReturnToMainMenu();
    }

    private void FocusConfirm()
    {
        var button = _confirmOnReturn ? ConfirmReturnButton : ConfirmCancelButton;
        if (EventSystem.current != null && button != null)
            EventSystem.current.SetSelectedGameObject(button.gameObject);
    }

    // Save feedback

    private void ShowSaveFeedback(string text)
    {
        if (_saveLabel == null)
            return;
        if (_saveFeedback != null)
            StopCoroutine(_saveFeedback);
        _saveLabel.text = text;
        _saveFeedback = StartCoroutine(RestoreSaveLabelLater());
    }

    private IEnumerator RestoreSaveLabelLater()
    {
        yield return new WaitForSecondsRealtime(_saveFeedbackDuration);
        ResetSaveLabel();
        _saveFeedback = null;
    }

    private void ResetSaveLabel()
    {
        if (_saveLabel != null && _saveLabelDefault != null)
            _saveLabel.text = _saveLabelDefault;
    }

    // Button wiring

    private void EnsureButtons()
    {
        if (_buttons == null)
            _buttons = new[] { ResumeButton, AbandonButton, SaveButton, OptionsButton, MainMenuButton, QuitButton };
    }

    private void WireButtons(bool wire)
    {
        SetListener(ResumeButton, Resume, wire);
        SetListener(AbandonButton, Abandon, wire);
        SetListener(SaveButton, Save, wire);
        SetListener(OptionsButton, OpenOptions, wire);
        SetListener(MainMenuButton, MainMenu, wire);
        SetListener(QuitButton, Quit, wire);
        SetListener(ConfirmCancelButton, CloseConfirm, wire);
        SetListener(ConfirmReturnButton, OnConfirmReturnClicked, wire);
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

    // Navigation / input

    private void EnableInput()
    {
        _inputs ??= new GameInputs();

        // Remove before add so a second EnableInput can't double-subscribe the handlers — a doubled
        // OnNavigate steps focus twice per push.
        _inputs.UI.Navigate.performed -= OnNavigate;
        _inputs.UI.Submit.performed -= OnSubmit;
        _inputs.UI.Cancel.performed -= OnCancel;

        _inputs.UI.Navigate.performed += OnNavigate;
        _inputs.UI.Submit.performed += OnSubmit;
        _inputs.UI.Cancel.performed += OnCancel;
        _inputs.UI.Enable();
    }

    private void DisableInput()
    {
        if (_inputs == null)
            return;

        _inputs.UI.Navigate.performed -= OnNavigate;
        _inputs.UI.Submit.performed -= OnSubmit;
        _inputs.UI.Cancel.performed -= OnCancel;
        _inputs.UI.Disable();
    }

    private void OnNavigate(InputAction.CallbackContext ctx)
    {
        var direction = _nav.Evaluate(ctx.ReadValue<Vector2>());
        if (_leaving)
            return;

        // The confirmation has two side-by-side buttons: any horizontal (or vertical) step swaps between them.
        if (_confirming)
        {
            if (direction != NavDirection.None)
            {
                _confirmOnReturn = !_confirmOnReturn;
                FocusConfirm();
            }
            return;
        }

        // One discrete step per push (hysteresis filters analog jitter); vertical menu, so up = previous
        // / down = next and horizontal is ignored.
        switch (direction)
        {
            case NavDirection.Up: StepFocus(-1); break;
            case NavDirection.Down: StepFocus(1); break;
        }
    }

    private void OnSubmit(InputAction.CallbackContext ctx)
    {
        if (_leaving)
            return;

        // Confirmation: Submit runs the focused button. The press that opened it was consumed by MainMenu(), so
        // one press never opens and confirms (focus starts on Cancel anyway).
        if (_confirming)
        {
            if (_confirmOnReturn)
                ConfirmReturn();
            else
                CloseConfirm();
            return;
        }

        if (_focusedIndex < 0 || _focusedIndex >= _buttons.Length)
            return;

        var button = _buttons[_focusedIndex];
        if (IsUsable(button))
            button.onClick.Invoke();
    }

    // Cancel (gamepad B) mirrors the Pause key: back to where the pause was opened. With the confirmation open it
    // only closes the confirmation.
    private void OnCancel(InputAction.CallbackContext ctx)
    {
        if (_leaving)
            return;
        if (_confirming)
            CloseConfirm();
        else
            Resume();
    }

    private void StepFocus(int direction)
    {
        int count = _buttons.Length;
        int index = _focusedIndex < 0 ? 0 : _focusedIndex;

        // Walk in the requested direction, skipping null, hidden and non-interactable entries.
        for (int i = 0; i < count; i++)
        {
            index = ((index + direction) % count + count) % count;
            if (IsUsable(_buttons[index]))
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
        if (!IsUsable(button))
            return;

        _focusedIndex = index;

        // Selection drives the button's highlight; submit is still handled by us (nav events off).
        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(button.gameObject);
    }

    private int FirstUsableIndex()
    {
        for (int i = 0; i < _buttons.Length; i++)
            if (IsUsable(_buttons[i]))
                return i;
        return -1;
    }

    private static bool IsUsable(Button button) => button != null && button.interactable && button.gameObject.activeSelf;

    private bool IsOwnButton(GameObject go)
    {
        if (go == null)
            return false;

        for (int i = 0; i < _buttons.Length; i++)
            if (_buttons[i] != null && _buttons[i].gameObject == go)
                return true;
        return (ConfirmCancelButton != null && ConfirmCancelButton.gameObject == go)
            || (ConfirmReturnButton != null && ConfirmReturnButton.gameObject == go);
    }
}
