using System;
using System.Collections.Generic;
using System.Globalization;
using _System.ECS.Authorings.Resources;
using _System.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>Opens the save slot screen and gets control back through OnSaveSlotsClosed.</summary>
public interface ISaveSlotsOwner
{
    void OnSaveSlotsClosed();
}

/// <summary>What the save slot screen is opened for.</summary>
public enum SaveSlotsMode
{
    /// <summary>Start a save: an empty card creates it at once, a filled card is overwritten after a confirmation.</summary>
    NewGame,

    /// <summary>Load a save: a filled card loads or deletes it, a damaged card can only be deleted.</summary>
    Load,
}

/// <summary>What choosing a card does.</summary>
public enum SlotPrimary
{
    None,
    NewGame,
    Overwrite,
    Load,
}

/// <summary>What can be done on one card in one mode.</summary>
public readonly struct SlotOptions
{
    public readonly SlotPrimary Primary;
    public readonly bool CanDelete;

    public SlotOptions(SlotPrimary primary, bool canDelete)
    {
        Primary = primary;
        CanDelete = canDelete;
    }

    /// <summary>False for a greyed card: the navigation skips it and the pointer cannot pick it.</summary>
    public bool IsUsable => Primary != SlotPrimary.None || CanDelete;
}

/// <summary>
/// Save slot screen opened by the main menu's New Game and Load: a title, three tall cards and, bottom right, the
/// actions possible on the active card, each with its key. No button lives in a card: left/right or hovering picks the
/// active card, which carries a halo; Submit runs its primary action (create, overwrite or load, by mode and slot
/// state), Delete asks to delete it (Load mode only), Cancel goes back to the main menu. Clicking a card picks it and
/// runs its primary action; every action of the bar is clickable. The key names follow the last device used (keyboard
/// and mouse, or gamepad). Overwrite and Delete go through a confirmation whose Cancel is focused first. A card with
/// nothing possible is greyed and skipped. Built in code with CpUISettings colors on first open; the cards are re-read
/// on every open.
/// </summary>
public sealed class SaveSlotsController : UIControllerBase
{
    [Header("Screen copy")]
    [SerializeField] private string _newGameTitle = "New Game";
    [SerializeField] private string _loadTitle = "Load Game";
    [SerializeField] private string _slotTitle = "Slot {0}";
    [SerializeField] private string _newGameLabel = "New Game";
    [SerializeField] private string _loadLabel = "Load";
    [SerializeField] private string _deleteLabel = "Delete";
    [SerializeField] private string _overwriteLabel = "Overwrite";
    [SerializeField] private string _backLabel = "Back";
    [SerializeField] private string _cancelLabel = "Cancel";
    [SerializeField] private string _emptyText = "Empty";
    [SerializeField] private string _damagedText = "Damaged save: it can only be deleted.";
    [SerializeField] private string _damagedNewGameText = "Damaged save: delete it from Load.";
    [SerializeField] private string _readFailedText = "Could not read this save. Try again.";
    [SerializeField] private string _backupText = "Restored from the backup copy.";
    [SerializeField] private string _lastPlayedLabel = "Last played";
    [SerializeField] private string _playtimeLabel = "Playtime";
    [SerializeField] private string _noResourcesText = "No resources";
    [SerializeField] private string _unlockedText = "Characters unlocked: {0}";
    [SerializeField] private string _confirmText = "Delete slot {0}? This cannot be undone.";
    [SerializeField] private string _overwriteConfirmText = "Overwrite slot {0}? This cannot be undone.";
    [SerializeField] private string _overwriteFailedText = "Slot {0} could not be overwritten.";
    [SerializeField] private string _clearedNotCreatedText = "Slot {0} was cleared but the new game could not be created.";
    [SerializeField] private string _deleteFailedText = "Slot {0} could not be deleted.";

    [Header("Data")]
    [Tooltip("Icons of the currencies shown on a filled card. Without it, each currency is shown by its name.")]
    [SerializeField] private ResourceDatabaseSO _resourceDatabase;

    // GameInputs has no delete action: the screen owns one. Submit (*/{Submit}: Enter, gamepad South) and Cancel
    // (*/{Cancel}: Escape, gamepad East) come from GameInputs.UI; the key names below follow these bindings.
    private const string DeleteKeyPath = "<Keyboard>/delete";
    private const string DeleteButtonPath = "<Gamepad>/buttonWest";

    // A confirmation cannot be confirmed by a click this soon after it opened: the second press of a double-click
    // on the card that opened it must not land on the confirm button.
    private const float PointerConfirmDelay = 0.4f;

    private enum ConfirmKind { Delete, Overwrite }

    private enum Command { Delete, Select, Back }

    private sealed class Card
    {
        public int Slot;
        public GameObject Halo;
        public UnityEngine.UI.Outline Frame;
        public TextMeshProUGUI Title;
        public GameObject Filled;
        public TextMeshProUGUI LastPlayed;
        public TextMeshProUGUI Playtime;
        public TextMeshProUGUI CharacterName;
        public Image CharacterIcon;
        public GameObject CurrencyRow;
        public readonly List<Currency> Currencies = new List<Currency>();
        public TextMeshProUGUI NoResources;
        public TextMeshProUGUI Unlocked;
        public TextMeshProUGUI Backup;
        public TextMeshProUGUI Message;
        public SaveSlot Data;
        public SlotOptions Options;
    }

    private sealed class Currency
    {
        public EResourceType Type;
        public GameObject Root;
        public bool HasIcon;
        public TextMeshProUGUI Amount;
    }

    private sealed class Prompt
    {
        public Command Command;
        public Button Button;
        public TextMeshProUGUI Key;
        public TextMeshProUGUI Label;
    }

    private readonly List<Card> _cards = new List<Card>();
    private readonly List<Prompt> _prompts = new List<Prompt>();
    private TextMeshProUGUI _title;
    private TextMeshProUGUI _status;
    private GameObject _actionBar;
    private GameObject _confirmRoot;
    private TextMeshProUGUI _confirmLabel;
    private Button _confirmAction;
    private TextMeshProUGUI _confirmActionLabel;
    private Button _confirmCancel;

    private ISaveSlotsOwner _owner;
    private SaveSlotsMode _mode;
    private GameInputs _inputs;
    private InputAction _deleteAction;
    private NavRepeatFilter _nav;
    private bool _prevSendNavEvents = true;
    private int _focusCard = -1;    // -1 = no card has anything possible
    private int _confirmSlot = -1;  // slot awaiting a confirmation, -1 = none
    private ConfirmKind _confirmKind;
    private bool _confirmOnAction;  // focus on the confirmation's Delete / Overwrite button; false = Cancel
    private float _confirmOpenedAt; // Time.unscaledTime when the confirmation opened
    private bool _starting;
    private Vector2 _lastPointer;
    private bool _pointerMoved;     // hovering takes the focus only once the pointer moved since the last key or button

    // Last device used on this screen, kept between openings: true = gamepad key names, false = keyboard and mouse.
    private static bool _gamepadPrompts;

    public void Open(ISaveSlotsOwner owner, SaveSlotsMode mode)
    {
        _owner = owner;
        _mode = mode;
        gameObject.SetActive(true);
    }

    /// <summary>The valid slot played most recently, or 0 when no slot is valid. On a tie the first in the list wins.</summary>
    public static int MostRecentValidSlot(IReadOnlyList<SaveSlot> slots)
    {
        int best = 0;
        var bestPlayedAt = DateTime.MinValue;
        if (slots == null)
            return best;
        foreach (var slot in slots)
        {
            if (slot == null || slot.State != ESaveSlotState.Valid)
                continue;
            if (best == 0 || slot.LastPlayedAt > bestPlayedAt)
            {
                best = slot.Number;
                bestPlayedAt = slot.LastPlayedAt;
            }
        }
        return best;
    }

    /// <summary>The cards of slots 1 to SaveStorage.SlotCount, read without modifying any file.</summary>
    public static SaveSlot[] ReadAllSlots()
    {
        var slots = new SaveSlot[SaveStorage.SlotCount];
        for (int i = 0; i < slots.Length; i++)
            slots[i] = SaveManager.ReadSlot(i + 1);
        return slots;
    }

    /// <summary>What a card offers. New Game: an empty slot is created, a valid one overwritten, nothing else. Load: a
    /// valid slot is loaded or deleted, a damaged one only deleted. A slot that could not be read right now offers
    /// nothing in either mode.</summary>
    public static SlotOptions OptionsFor(SaveSlotsMode mode, SaveSlot slot)
    {
        if (slot == null)
            return default;
        bool newGame = mode == SaveSlotsMode.NewGame;
        switch (slot.State)
        {
            case ESaveSlotState.Empty:
                return new SlotOptions(newGame ? SlotPrimary.NewGame : SlotPrimary.None, false);
            case ESaveSlotState.Valid:
                return new SlotOptions(newGame ? SlotPrimary.Overwrite : SlotPrimary.Load, !newGame);
            default:
                return new SlotOptions(SlotPrimary.None, !newGame && !slot.ReadFailed);
        }
    }

    /// <summary>True once a confirmation has been open long enough for a pointer click to confirm it.</summary>
    public static bool CanPointerConfirm(float openedAt, float now) => now - openedAt >= PointerConfirmDelay;

    /// <summary>Play time as h:mm:ss from one hour on, mm:ss below.</summary>
    public static string FormatPlayTime(long seconds)
    {
        if (seconds < 0)
            seconds = 0;
        long hours = seconds / 3600;
        long minutes = seconds / 60 % 60;
        long rest = seconds % 60;
        return hours > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, rest)
            : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes, rest);
    }

    /// <summary>Local date and time as yyyy-MM-dd HH:mm, whatever the culture.</summary>
    public static string FormatLastPlayed(DateTime lastPlayed)
        => lastPlayed.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private void Awake() => Build();

    private void OnEnable()
    {
        _starting = false;
        _confirmSlot = -1;
        _confirmRoot.SetActive(false);
        _actionBar.SetActive(true);
        _status.text = string.Empty;
        _title.text = _mode == SaveSlotsMode.NewGame ? _newGameTitle : _loadTitle;
        _gamepadPrompts = OpenedWithGamepad(_gamepadPrompts);
        _lastPointer = Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
        _pointerMoved = false;
        Refresh();

        _inputs ??= new GameInputs();
        _deleteAction ??= NewDeleteAction();
        Listen(false);
        Listen(true);
        _inputs.UI.Enable();
        _deleteAction.Enable();

        // Our own focus model: the EventSystem must not also route navigation / submit (double fire).
        if (EventSystem.current != null)
        {
            _prevSendNavEvents = EventSystem.current.sendNavigationEvents;
            EventSystem.current.sendNavigationEvents = false;
        }

        _nav.Reset();
        _focusCard = InitialCard();
        ApplyFocus();
    }

    private void OnDisable()
    {
        if (_inputs != null && _deleteAction != null)
        {
            Listen(false);
            _inputs.UI.Disable();
            _deleteAction.Disable();
        }

        if (EventSystem.current != null)
        {
            EventSystem.current.sendNavigationEvents = _prevSendNavEvents;
            EventSystem.current.SetSelectedGameObject(null);
        }
    }

    private void OnDestroy()
    {
        _deleteAction?.Dispose();
        _inputs?.Dispose();
    }

    // ---------- Actions ----------

    private void Choose(int cardIndex)
    {
        if (_starting || _confirmSlot > 0 || cardIndex < 0 || cardIndex >= _cards.Count)
            return;
        var card = _cards[cardIndex];
        switch (card.Options.Primary)
        {
            case SlotPrimary.NewGame:
                if (SaveManager.CreateSlot(card.Slot))
                {
                    EnterLobby();
                    return;
                }
                break;
            case SlotPrimary.Overwrite:
                AskConfirm(ConfirmKind.Overwrite, card.Slot);
                return;
            case SlotPrimary.Load:
                if (SaveManager.LoadSlot(card.Slot))
                {
                    EnterLobby();
                    return;
                }
                break;
            default:
                return;
        }

        // The slot changed on disk since the screen was shown: show it as it is now.
        RefreshAndRefocus();
    }

    private void AskDelete(int cardIndex)
    {
        if (_starting || _confirmSlot > 0 || cardIndex < 0 || cardIndex >= _cards.Count || !_cards[cardIndex].Options.CanDelete)
            return;
        AskConfirm(ConfirmKind.Delete, _cards[cardIndex].Slot);
    }

    private void AskConfirm(ConfirmKind kind, int slot)
    {
        bool overwrite = kind == ConfirmKind.Overwrite;
        _confirmKind = kind;
        _confirmSlot = slot;
        _confirmOpenedAt = Time.unscaledTime;
        _confirmLabel.text = string.Format(overwrite ? _overwriteConfirmText : _confirmText, slot);
        _confirmActionLabel.text = overwrite ? _overwriteLabel : _deleteLabel;
        _status.text = string.Empty;
        _actionBar.SetActive(false);
        _confirmRoot.SetActive(true);
        _confirmOnAction = false;
        _nav.Reset();
        ApplyFocus();
    }

    private void CloseConfirm(bool confirmed)
    {
        // A click and a key in the same frame must not run the confirmation twice.
        if (_confirmSlot <= 0 || _starting)
            return;
        int slot = _confirmSlot;
        var kind = _confirmKind;
        _confirmSlot = -1;
        _confirmRoot.SetActive(false);
        _actionBar.SetActive(true);

        if (confirmed && kind == ConfirmKind.Overwrite)
        {
            // CreateSlot only accepts an empty slot: the old save goes first, then a new one is written in its place.
            if (!SaveManager.DeleteSlot(slot))
            {
                _status.text = string.Format(_overwriteFailedText, slot);
            }
            else if (SaveManager.CreateSlot(slot))
            {
                EnterLobby();
                return;
            }
            else
            {
                _status.text = string.Format(_clearedNotCreatedText, slot);
            }
        }
        else if (confirmed && !SaveManager.DeleteSlot(slot))
        {
            _status.text = string.Format(_deleteFailedText, slot);
        }

        RefreshAndRefocus();
    }

    // Pointer activation of the confirm button: ignored while the confirmation just opened.
    private void OnConfirmClicked()
    {
        if (CanPointerConfirm(_confirmOpenedAt, Time.unscaledTime))
            CloseConfirm(true);
    }

    private void Back()
    {
        if (_starting)
            return;
        if (_confirmSlot > 0)
            CloseConfirm(false);
        else
            Close();
    }

    private void EnterLobby()
    {
        _starting = true;
        if (GameManager.Instance != null)
            GameManager.Instance.StartNewGame();
    }

    private void Close()
    {
        gameObject.SetActive(false);
        _owner?.OnSaveSlotsClosed();
    }

    // ---------- Input ----------

    private static InputAction NewDeleteAction()
    {
        var action = new InputAction("Delete", InputActionType.Button);
        action.AddBinding(DeleteKeyPath);
        action.AddBinding(DeleteButtonPath);
        return action;
    }

    private void Listen(bool on)
    {
        var ui = _inputs.UI;
        ui.Navigate.performed -= OnNavigate;
        ui.Submit.performed -= OnSubmit;
        ui.Cancel.performed -= OnCancel;
        ui.Point.performed -= OnPoint;
        _deleteAction.performed -= OnDelete;
        if (!on)
            return;
        ui.Navigate.performed += OnNavigate;
        ui.Submit.performed += OnSubmit;
        ui.Cancel.performed += OnCancel;
        ui.Point.performed += OnPoint;
        _deleteAction.performed += OnDelete;
    }

    private void OnNavigate(InputAction.CallbackContext ctx)
    {
        var value = ctx.ReadValue<Vector2>();
        if (value.sqrMagnitude > 0.25f)
            NoteDevice(ctx.control);
        var direction = _nav.Evaluate(value);
        if (direction == NavDirection.None || _starting)
            return;
        _pointerMoved = false;

        if (_confirmSlot > 0)
        {
            if (direction == NavDirection.Left || direction == NavDirection.Right)
            {
                _confirmOnAction = !_confirmOnAction;
                ApplyFocus();
            }
            return;
        }

        if (direction == NavDirection.Left)
            StepCard(-1);
        else if (direction == NavDirection.Right)
            StepCard(1);
        else
            return;
        ApplyFocus();
    }

    private void OnSubmit(InputAction.CallbackContext ctx)
    {
        NoteDevice(ctx.control);
        if (_starting)
            return;
        if (_confirmSlot > 0)
            CloseConfirm(_confirmOnAction);
        else
            Choose(_focusCard);
    }

    private void OnDelete(InputAction.CallbackContext ctx)
    {
        NoteDevice(ctx.control);
        AskDelete(_focusCard);
    }

    private void OnCancel(InputAction.CallbackContext ctx)
    {
        NoteDevice(ctx.control);
        Back();
    }

    // Point reports the pointer position: only a real move counts as using the mouse (the first report after
    // enabling the map repeats the position the pointer already had).
    private void OnPoint(InputAction.CallbackContext ctx)
    {
        var position = ctx.ReadValue<Vector2>();
        if ((position - _lastPointer).sqrMagnitude < 16f)
            return;
        _lastPointer = position;
        _pointerMoved = true;
        NoteDevice(ctx.control);
    }

    private void NoteDevice(InputControl control)
    {
        var device = control != null ? control.device : null;
        bool gamepad;
        if (device is Gamepad || device is Joystick)
            gamepad = true;
        else if (device is Keyboard || device is Pointer)
            gamepad = false;
        else
            return;
        if (gamepad == _gamepadPrompts)
            return;
        _gamepadPrompts = gamepad;
        RefreshActionBar();
    }

    // The screen opens from the press that chose New Game or Load: a gamepad South press means gamepad key names, a
    // key or a click means keyboard and mouse; otherwise the device of the previous opening.
    private static bool OpenedWithGamepad(bool previous)
    {
        if (Gamepad.current != null && Gamepad.current.buttonSouth.isPressed)
            return true;
        if (Keyboard.current != null && Keyboard.current.anyKey.isPressed)
            return false;
        if (Mouse.current != null && Mouse.current.leftButton.wasReleasedThisFrame)
            return false;
        return previous;
    }

    private void OnCardHover(int cardIndex)
    {
        if (_starting || _confirmSlot > 0 || !_pointerMoved || cardIndex == _focusCard || !_cards[cardIndex].Options.IsUsable)
            return;
        _focusCard = cardIndex;
        ApplyFocus();
    }

    private void OnCardClick(int cardIndex, BaseEventData data)
    {
        if (data is PointerEventData pointer && pointer.button != PointerEventData.InputButton.Left)
            return;
        if (_starting || _confirmSlot > 0 || !_cards[cardIndex].Options.IsUsable)
            return;
        _focusCard = cardIndex;
        ApplyFocus();
        Choose(cardIndex);
    }

    // Next card in the direction that has something possible; greyed cards are skipped.
    private void StepCard(int direction)
    {
        int count = _cards.Count;
        int index = _focusCard < 0 ? 0 : _focusCard;
        for (int i = 0; i < count; i++)
        {
            index = ((index + direction) % count + count) % count;
            if (_cards[index].Options.IsUsable)
            {
                _focusCard = index;
                return;
            }
        }
    }

    // New Game: the first empty slot, so the default never overwrites. Load: the slot played most recently.
    // Otherwise the first card with something possible, or -1 when there is none.
    private int InitialCard()
    {
        int preferred = 0;
        if (_mode == SaveSlotsMode.NewGame)
        {
            foreach (var card in _cards)
            {
                if (card.Data.State == ESaveSlotState.Empty)
                {
                    preferred = card.Slot;
                    break;
                }
            }
        }
        else
        {
            var slots = new List<SaveSlot>(_cards.Count);
            foreach (var card in _cards)
                slots.Add(card.Data);
            preferred = MostRecentValidSlot(slots);
        }

        for (int i = 0; i < _cards.Count; i++)
            if (_cards[i].Slot == preferred && _cards[i].Options.IsUsable)
                return i;
        for (int i = 0; i < _cards.Count; i++)
            if (_cards[i].Options.IsUsable)
                return i;
        return -1;
    }

    private void RefreshAndRefocus()
    {
        Refresh();
        if (_focusCard < 0 || _focusCard >= _cards.Count || !_cards[_focusCard].Options.IsUsable)
            _focusCard = InitialCard();
        _nav.Reset();
        ApplyFocus();
    }

    // ---------- Focus and action bar ----------

    private void ApplyFocus()
    {
        for (int i = 0; i < _cards.Count; i++)
        {
            bool active = i == _focusCard;
            _cards[i].Halo.SetActive(active);
            _cards[i].Frame.effectColor = active ? CpUISettings.ItemOutlineHighlight : CpUISettings.LabelColorDisabled;
            _cards[i].Frame.effectDistance = active ? new Vector2(3f, -3f) : new Vector2(2f, -2f);
        }

        // Only the confirmation has selectable buttons; the cards show their focus with the halo.
        if (EventSystem.current != null)
        {
            var selected = _confirmSlot > 0 ? (_confirmOnAction ? _confirmAction : _confirmCancel).gameObject : null;
            EventSystem.current.SetSelectedGameObject(selected);
        }
        RefreshActionBar();
    }

    private void RefreshActionBar()
    {
        var options = _focusCard >= 0 && _focusCard < _cards.Count ? _cards[_focusCard].Options : default;
        foreach (var prompt in _prompts)
        {
            bool shown;
            string label;
            switch (prompt.Command)
            {
                case Command.Select:
                    shown = options.Primary != SlotPrimary.None;
                    label = PrimaryLabel(options.Primary);
                    break;
                case Command.Delete:
                    shown = options.CanDelete;
                    label = _deleteLabel;
                    break;
                default:
                    shown = true;
                    label = _backLabel;
                    break;
            }
            prompt.Button.gameObject.SetActive(shown);
            prompt.Label.text = label;
            prompt.Key.text = KeyName(prompt.Command, _gamepadPrompts);
        }
    }

    private string PrimaryLabel(SlotPrimary primary)
    {
        switch (primary)
        {
            case SlotPrimary.NewGame: return _newGameLabel;
            case SlotPrimary.Overwrite: return _overwriteLabel;
            case SlotPrimary.Load: return _loadLabel;
            default: return string.Empty;
        }
    }

    // Gamepad letters follow the Xbox layout.
    private static string KeyName(Command command, bool gamepad)
    {
        switch (command)
        {
            case Command.Select: return gamepad ? "A" : "Enter";
            case Command.Delete: return gamepad ? "X" : "Del";
            default: return gamepad ? "B" : "Esc";
        }
    }

    // ---------- Content ----------

    private void Refresh()
    {
        foreach (var card in _cards)
        {
            card.Data = SaveManager.ReadSlot(card.Slot);
            card.Options = OptionsFor(_mode, card.Data);
            bool usable = card.Options.IsUsable;
            bool filled = card.Data.State == ESaveSlotState.Valid;
            card.Title.color = usable ? CpUISettings.MainColor : CpUISettings.LabelColorDisabled;
            card.Filled.SetActive(filled);
            card.Message.gameObject.SetActive(!filled);
            if (filled)
            {
                FillSummary(card);
            }
            else
            {
                card.Message.text = MessageFor(card.Data);
                card.Message.color = usable ? CpUISettings.LabelColor : CpUISettings.LabelColorDisabled;
            }
        }
    }

    private string MessageFor(SaveSlot slot)
    {
        bool newGame = _mode == SaveSlotsMode.NewGame;
        if (slot.State == ESaveSlotState.Empty)
            return newGame ? _newGameLabel : _emptyText;
        if (slot.ReadFailed)
            return _readFailedText;
        return newGame ? _damagedNewGameText : _damagedText;
    }

    private void FillSummary(Card card)
    {
        var slot = card.Data;
        card.LastPlayed.text = FormatLastPlayed(slot.LastPlayedAt);
        card.Playtime.text = _playtimeLabel + "  " + FormatPlayTime(slot.PlayTimeSeconds);

        var character = slot.SelectedCharacter;
        card.CharacterName.gameObject.SetActive(character != null);
        if (character != null)
            card.CharacterName.text = string.IsNullOrEmpty(character.DisplayName) ? character.name : character.DisplayName;
        card.CharacterIcon.sprite = character != null ? character.Icon : null;
        card.CharacterIcon.gameObject.SetActive(card.CharacterIcon.sprite != null);

        bool anyCurrency = false;
        foreach (var currency in card.Currencies)
        {
            bool owned = slot.Resources.TryGetValue(currency.Type, out int amount);
            currency.Root.SetActive(owned);
            if (!owned)
                continue;
            anyCurrency = true;
            string value = amount.ToString(CultureInfo.InvariantCulture);
            currency.Amount.text = currency.HasIcon ? value : CurrencyName(currency.Type) + " " + value;
        }
        card.CurrencyRow.SetActive(anyCurrency);
        card.NoResources.gameObject.SetActive(!anyCurrency);

        card.Unlocked.text = string.Format(_unlockedText, slot.UnlockedCharacters);
        card.Backup.gameObject.SetActive(slot.FromBackup);
    }

    private string CurrencyName(EResourceType type)
        => _resourceDatabase != null ? _resourceDatabase.GetDisplayName(type) : type.ToString();

    // ---------- Layout (reference 1920x1080; to be redone by the UI pass) ----------

    private void Build()
    {
        var root = (RectTransform)transform;
        Stretch(root);
        var background = GetComponent<Image>();
        if (background == null)
            background = gameObject.AddComponent<Image>();
        background.color = CpUISettings.ScreenBackdrop;

        _title = NewText("Title", root, string.Empty, 60f, CpUISettings.MainColor);
        _title.alignment = TextAlignmentOptions.Center;
        var title = _title.rectTransform;
        title.anchorMin = new Vector2(0.5f, 1f);
        title.anchorMax = new Vector2(0.5f, 1f);
        title.pivot = new Vector2(0.5f, 1f);
        title.anchoredPosition = new Vector2(0f, -40f);
        title.sizeDelta = new Vector2(1200f, 80f);

        var row = NewRect("Cards", root);
        row.anchorMin = new Vector2(0.5f, 0.5f);
        row.anchorMax = new Vector2(0.5f, 0.5f);
        row.anchoredPosition = new Vector2(0f, 10f);
        row.sizeDelta = new Vector2(1660f, 700f);
        var layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 50f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = true;

        for (int slot = 1; slot <= SaveStorage.SlotCount; slot++)
            _cards.Add(BuildCard(row, slot, _cards.Count));

        // Above the action bar and the save-failure toast; built before the confirmation so the overlay covers it.
        _status = NewText("Status", root, string.Empty, 28f, CpUISettings.ResultDefeatColor);
        _status.alignment = TextAlignmentOptions.Center;
        var status = _status.rectTransform;
        status.anchorMin = new Vector2(0.5f, 0f);
        status.anchorMax = new Vector2(0.5f, 0f);
        status.pivot = new Vector2(0.5f, 0f);
        status.anchoredPosition = new Vector2(0f, 130f);
        status.sizeDelta = new Vector2(1660f, 50f);

        BuildActionBar(root);
        BuildConfirm(root);
    }

    private Card BuildCard(RectTransform parent, int slot, int cardIndex)
    {
        var card = new Card { Slot = slot };
        var cell = NewRect("Slot " + slot, parent);

        // Halo: a translucent rim drawn behind the active card.
        var halo = NewRect("Halo", cell);
        Stretch(halo);
        halo.offsetMin = new Vector2(-14f, -14f);
        halo.offsetMax = new Vector2(14f, 14f);
        var haloImage = halo.gameObject.AddComponent<Image>();
        haloImage.color = WithAlpha(CpUISettings.ItemOutlineHighlight, 0.35f);
        haloImage.raycastTarget = false;
        card.Halo = halo.gameObject;

        var body = NewRect("Card", cell);
        Stretch(body);
        body.gameObject.AddComponent<Image>().color = CpUISettings.PanelSurface;
        card.Frame = body.gameObject.AddComponent<UnityEngine.UI.Outline>();
        AddPointerHandlers(body.gameObject, cardIndex);

        card.Title = NewText("Title", body, string.Format(_slotTitle, slot), 30f, CpUISettings.MainColor);
        card.Title.alignment = TextAlignmentOptions.Center;
        var cardTitle = card.Title.rectTransform;
        cardTitle.anchorMin = new Vector2(0f, 1f);
        cardTitle.anchorMax = new Vector2(1f, 1f);
        cardTitle.pivot = new Vector2(0.5f, 1f);
        cardTitle.anchoredPosition = new Vector2(0f, -24f);
        cardTitle.sizeDelta = new Vector2(0f, 44f);

        var filled = NewRect("Filled", body);
        Stretch(filled);
        filled.offsetMin = new Vector2(32f, 28f);
        filled.offsetMax = new Vector2(-32f, -80f);
        var column = filled.gameObject.AddComponent<VerticalLayoutGroup>();
        column.spacing = 10f;
        column.childAlignment = TextAnchor.UpperCenter;
        column.childControlWidth = true;
        column.childControlHeight = true;
        column.childForceExpandWidth = true;
        column.childForceExpandHeight = false;
        card.Filled = filled.gameObject;

        Line(filled, _lastPlayedLabel, 24f, CpUISettings.LabelColor);
        card.LastPlayed = Line(filled, string.Empty, 36f, CpUISettings.MainColor);
        card.Playtime = Line(filled, string.Empty, 26f, CpUISettings.LabelColor);
        Rule(filled);
        card.CharacterName = Line(filled, string.Empty, 28f, CpUISettings.LabelColor);
        card.CharacterIcon = NewRect("Character", filled).gameObject.AddComponent<Image>();
        card.CharacterIcon.preserveAspect = true;
        card.CharacterIcon.raycastTarget = false;
        Flex(card.CharacterIcon.gameObject, 180f, 0f);

        var currencies = NewRect("Currencies", filled);
        var currencyRow = currencies.gameObject.AddComponent<HorizontalLayoutGroup>();
        currencyRow.spacing = 16f;
        currencyRow.childAlignment = TextAnchor.MiddleCenter;
        currencyRow.childControlWidth = true;
        currencyRow.childControlHeight = true;
        currencyRow.childForceExpandWidth = false;
        currencyRow.childForceExpandHeight = false;
        Flex(currencies.gameObject, 44f, 0f);
        card.CurrencyRow = currencies.gameObject;
        foreach (EResourceType type in Enum.GetValues(typeof(EResourceType)))
            card.Currencies.Add(BuildCurrency(currencies, type));

        card.NoResources = Line(filled, _noResourcesText, 24f, CpUISettings.LabelColorDisabled);
        card.Unlocked = Line(filled, string.Empty, 24f, CpUISettings.LabelColor);
        card.Backup = Line(filled, _backupText, 22f, CpUISettings.LabelColorDisabled);

        card.Message = NewText("Message", body, string.Empty, 36f, CpUISettings.LabelColor);
        card.Message.alignment = TextAlignmentOptions.Center;
        var message = card.Message.rectTransform;
        Stretch(message);
        message.offsetMin = new Vector2(32f, 28f);
        message.offsetMax = new Vector2(-32f, -80f);
        return card;
    }

    private Currency BuildCurrency(RectTransform parent, EResourceType type)
    {
        var currency = new Currency { Type = type };
        var rect = NewRect(type.ToString(), parent);
        var row = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.spacing = 6f;
        row.childAlignment = TextAnchor.MiddleCenter;
        row.childControlWidth = true;
        row.childControlHeight = true;
        row.childForceExpandWidth = false;
        row.childForceExpandHeight = false;
        currency.Root = rect.gameObject;

        var sprite = _resourceDatabase != null ? _resourceDatabase.GetIcon(type) : null;
        currency.HasIcon = sprite != null;
        if (currency.HasIcon)
        {
            var icon = NewRect("Icon", rect).gameObject.AddComponent<Image>();
            icon.sprite = sprite;
            icon.preserveAspect = true;
            icon.raycastTarget = false;
            var size = icon.gameObject.AddComponent<LayoutElement>();
            size.preferredWidth = 32f;
            size.preferredHeight = 32f;
        }
        currency.Amount = NewText("Amount", rect, string.Empty, 26f, CpUISettings.LabelColor);
        return currency;
    }

    private void AddPointerHandlers(GameObject target, int cardIndex)
    {
        var trigger = target.AddComponent<EventTrigger>();
        var enter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
        enter.callback.AddListener(_ => OnCardHover(cardIndex));
        trigger.triggers.Add(enter);
        var click = new EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
        click.callback.AddListener(data => OnCardClick(cardIndex, data));
        trigger.triggers.Add(click);
    }

    private void BuildActionBar(RectTransform root)
    {
        var bar = NewRect("Actions", root);
        bar.anchorMin = new Vector2(1f, 0f);
        bar.anchorMax = new Vector2(1f, 0f);
        bar.pivot = new Vector2(1f, 0f);
        bar.anchoredPosition = new Vector2(-80f, 40f);
        bar.sizeDelta = new Vector2(0f, 60f);
        var row = bar.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.spacing = 56f;
        row.childAlignment = TextAnchor.MiddleRight;
        row.childControlWidth = true;
        row.childControlHeight = true;
        row.childForceExpandWidth = false;
        row.childForceExpandHeight = false;
        bar.gameObject.AddComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        _actionBar = bar.gameObject;

        _prompts.Add(BuildPrompt(bar, Command.Delete, () => AskDelete(_focusCard)));
        _prompts.Add(BuildPrompt(bar, Command.Select, () => Choose(_focusCard)));
        _prompts.Add(BuildPrompt(bar, Command.Back, Back));
    }

    private static Prompt BuildPrompt(RectTransform parent, Command command, UnityAction onClick)
    {
        var prompt = new Prompt { Command = command };
        var rect = NewRect(command.ToString(), parent);
        var row = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.spacing = 14f;
        row.childAlignment = TextAnchor.MiddleLeft;
        row.childControlWidth = true;
        row.childControlHeight = true;
        row.childForceExpandWidth = false;
        row.childForceExpandHeight = false;
        // Transparent hit area so the whole prompt, label included, takes the click.
        var hitArea = rect.gameObject.AddComponent<Image>();
        hitArea.color = Color.clear;
        prompt.Button = rect.gameObject.AddComponent<Button>();
        prompt.Button.navigation = new Navigation { mode = Navigation.Mode.None };
        prompt.Button.onClick.AddListener(onClick);

        // Key badge drawn in code: a flat light plate with the key name in dark bold.
        var badge = NewRect("Key", rect);
        badge.gameObject.AddComponent<Image>().color = CpUISettings.LabelColor;
        var badgeRow = badge.gameObject.AddComponent<HorizontalLayoutGroup>();
        badgeRow.padding = new RectOffset(12, 12, 4, 4);
        badgeRow.childAlignment = TextAnchor.MiddleCenter;
        badgeRow.childControlWidth = true;
        badgeRow.childControlHeight = true;
        badgeRow.childForceExpandWidth = false;
        badgeRow.childForceExpandHeight = false;
        var badgeSize = badge.gameObject.AddComponent<LayoutElement>();
        badgeSize.minWidth = 48f;
        badgeSize.minHeight = 48f;
        prompt.Key = NewText("Glyph", badge, string.Empty, 24f, CpUISettings.PanelSurface);
        prompt.Key.alignment = TextAlignmentOptions.Center;
        prompt.Key.fontStyle = FontStyles.Bold;

        prompt.Label = NewText("Label", rect, string.Empty, 30f, CpUISettings.LabelColor);
        prompt.Label.alignment = TextAlignmentOptions.Left;
        UILabelPalette.ApplyToButton(prompt.Button, prompt.Label);
        return prompt;
    }

    private void BuildConfirm(RectTransform root)
    {
        var overlay = NewRect("Confirm", root);
        Stretch(overlay);
        overlay.gameObject.AddComponent<Image>().color = CpUISettings.ScreenBackdrop;

        var box = NewRect("Box", overlay);
        box.anchorMin = new Vector2(0.5f, 0.5f);
        box.anchorMax = new Vector2(0.5f, 0.5f);
        box.sizeDelta = new Vector2(760f, 300f);
        box.gameObject.AddComponent<Image>().color = CpUISettings.PanelSurface;
        var column = box.gameObject.AddComponent<VerticalLayoutGroup>();
        column.padding = new RectOffset(32, 32, 32, 32);
        column.spacing = 24f;
        column.childControlWidth = true;
        column.childControlHeight = true;
        column.childForceExpandWidth = true;
        column.childForceExpandHeight = false;

        _confirmLabel = NewText("Question", box, string.Empty, 30f, CpUISettings.LabelColor);
        _confirmLabel.alignment = TextAlignmentOptions.Center;
        Flex(_confirmLabel.gameObject, 0f, 1f);

        var buttons = NewRect("Buttons", box);
        var row = buttons.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.spacing = 30f;
        row.childControlWidth = true;
        row.childControlHeight = true;
        row.childForceExpandWidth = true;
        row.childForceExpandHeight = true;
        Flex(buttons.gameObject, 64f, 0f);

        _confirmCancel = NewButton("Cancel", buttons, _cancelLabel, () => CloseConfirm(false), out _);
        _confirmAction = NewButton("Confirm", buttons, _deleteLabel, OnConfirmClicked, out _confirmActionLabel);

        _confirmRoot = overlay.gameObject;
        _confirmRoot.SetActive(false);
    }

    private static Button NewButton(string name, RectTransform parent, string label, UnityAction onClick, out TextMeshProUGUI text)
    {
        var rect = NewRect(name, parent);
        rect.gameObject.AddComponent<Image>().color = CpUISettings.PanelSurface;
        var button = rect.gameObject.AddComponent<Button>();
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(onClick);
        Flex(rect.gameObject, 64f, 0f);

        text = NewText("Label", rect, label, 28f, CpUISettings.LabelColor);
        text.alignment = TextAlignmentOptions.Center;
        Stretch(text.rectTransform);
        UILabelPalette.ApplyToButton(button, text);
        return button;
    }

    private static TextMeshProUGUI Line(RectTransform parent, string value, float size, Color color)
    {
        var text = NewText("Line", parent, value, size, color);
        text.alignment = TextAlignmentOptions.Center;
        Flex(text.gameObject, size * 1.4f, 0f);
        return text;
    }

    private static void Rule(RectTransform parent)
    {
        var rule = NewRect("Rule", parent).gameObject.AddComponent<Image>();
        rule.color = CpUISettings.LabelColorDisabled;
        rule.raycastTarget = false;
        Flex(rule.gameObject, 2f, 0f);
    }

    private static TextMeshProUGUI NewText(string name, RectTransform parent, string value, float size, Color color)
    {
        var text = NewRect(name, parent).gameObject.AddComponent<TextMeshProUGUI>();
        text.text = value;
        text.fontSize = size;
        text.color = color;
        text.raycastTarget = false;
        return text;
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = parent.gameObject.layer;
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    private static void Flex(GameObject go, float preferredHeight, float flexibleHeight)
    {
        var element = go.AddComponent<LayoutElement>();
        if (preferredHeight > 0f)
            element.preferredHeight = preferredHeight;
        element.flexibleHeight = flexibleHeight;
    }

    private static Color WithAlpha(Color color, float alpha)
    {
        color.a = alpha;
        return color;
    }
}
