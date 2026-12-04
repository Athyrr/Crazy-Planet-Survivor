using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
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

/// <summary>
/// Save slot screen opened by the main menu's New Game and Load: three cards. New Game mode: an empty card creates a
/// save at once, a filled card is overwritten behind a confirmation, a damaged card is greyed. Load mode: a filled card
/// loads its save, a filled or damaged card offers "Delete" behind a confirmation, an empty card is greyed. A slot whose
/// files could not be read right now is greyed in both modes. Choosing a slot enters the lobby. Explicit input like the
/// other menus: Navigate moves the focus (left/right between the cards that have something to press, up/down inside a
/// card, left/right in the confirmation), Submit activates it, Cancel closes the confirmation or goes back to the main
/// menu. The cards are built in code with CpUISettings colors on first open and re-read on every open.
/// </summary>
public sealed class SaveSlotsController : UIControllerBase
{
    [Header("Screen copy")]
    [SerializeField] private string _slotTitle = "Slot {0}";
    [SerializeField] private string _newGameLabel = "New Game";
    [SerializeField] private string _loadLabel = "Load";
    [SerializeField] private string _deleteLabel = "Delete";
    [SerializeField] private string _overwriteLabel = "Overwrite";
    [SerializeField] private string _cancelLabel = "Cancel";
    [SerializeField] private string _emptyText = "Empty";
    [SerializeField] private string _damagedText = "Damaged save: it can only be deleted.";
    [SerializeField] private string _damagedNewGameText = "Damaged save: delete it from Load.";
    [SerializeField] private string _readFailedText = "Could not read this save. Try again.";
    [SerializeField] private string _backupText = "Restored from the backup copy.";
    [SerializeField] private string _confirmText = "Delete slot {0}? This cannot be undone.";
    [SerializeField] private string _overwriteConfirmText = "Overwrite slot {0}? This cannot be undone.";
    [SerializeField] private string _overwriteFailedText = "Slot {0} could not be overwritten.";

    private enum ConfirmKind { Delete, Overwrite }

    private sealed class Card
    {
        public int Slot;
        public TextMeshProUGUI Title;
        public TextMeshProUGUI Body;
        public Button Primary;
        public TextMeshProUGUI PrimaryLabel;
        public Button Delete;
        public SaveSlot Data;
    }

    private readonly List<Card> _cards = new List<Card>();
    private GameObject _confirmRoot;
    private TextMeshProUGUI _confirmLabel;
    private Button _confirmAction;
    private TextMeshProUGUI _confirmActionLabel;
    private Button _confirmCancel;
    private TextMeshProUGUI _status;

    private ISaveSlotsOwner _owner;
    private SaveSlotsMode _mode;
    private GameInputs _inputs;
    private NavRepeatFilter _nav;
    private bool _prevSendNavEvents = true;
    private int _focusCard;         // -1 = no card has anything to press
    private int _focusRow;          // 0 = primary button, 1 = delete button
    private int _confirmSlot = -1;  // slot awaiting a confirmation, -1 = none
    private ConfirmKind _confirmKind;
    private bool _confirmOnAction;  // focus on the confirmation's Delete / Overwrite button; false = Cancel
    private bool _starting;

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

    private void Awake() => Build();

    private void OnEnable()
    {
        _starting = false;
        _confirmSlot = -1;
        if (_confirmRoot != null)
            _confirmRoot.SetActive(false);
        if (_status != null)
            _status.text = string.Empty;
        Refresh();

        _inputs ??= new GameInputs();
        _inputs.UI.Navigate.performed -= OnNavigate;
        _inputs.UI.Submit.performed -= OnSubmit;
        _inputs.UI.Cancel.performed -= OnCancel;
        _inputs.UI.Navigate.performed += OnNavigate;
        _inputs.UI.Submit.performed += OnSubmit;
        _inputs.UI.Cancel.performed += OnCancel;
        _inputs.UI.Enable();

        // Our own focus model: the EventSystem must not also route navigation / submit (double fire).
        if (EventSystem.current != null)
        {
            _prevSendNavEvents = EventSystem.current.sendNavigationEvents;
            EventSystem.current.sendNavigationEvents = false;
        }

        _nav.Reset();
        _focusCard = InitialCard();
        _focusRow = 0;
        ApplyFocus();
    }

    private void OnDisable()
    {
        if (_inputs != null)
        {
            _inputs.UI.Navigate.performed -= OnNavigate;
            _inputs.UI.Submit.performed -= OnSubmit;
            _inputs.UI.Cancel.performed -= OnCancel;
            _inputs.UI.Disable();
        }

        if (EventSystem.current != null)
        {
            EventSystem.current.sendNavigationEvents = _prevSendNavEvents;
            EventSystem.current.SetSelectedGameObject(null);
        }
    }

    // ---------- Actions ----------

    private void ActivatePrimary(int cardIndex)
    {
        if (_starting)
            return;
        var card = _cards[cardIndex];
        if (_mode == SaveSlotsMode.NewGame && card.Data.State == ESaveSlotState.Valid)
        {
            AskConfirm(ConfirmKind.Overwrite, card.Slot);
            return;
        }

        bool ready = _mode == SaveSlotsMode.NewGame
            ? card.Data.State == ESaveSlotState.Empty && SaveManager.CreateSlot(card.Slot)
            : card.Data.State == ESaveSlotState.Valid && SaveManager.LoadSlot(card.Slot);
        if (!ready)
        {
            RefreshAndRefocus();
            return;
        }

        EnterLobby();
    }

    private void AskDelete(int cardIndex) => AskConfirm(ConfirmKind.Delete, _cards[cardIndex].Slot);

    private void AskConfirm(ConfirmKind kind, int slot)
    {
        if (_starting)
            return;
        bool overwrite = kind == ConfirmKind.Overwrite;
        _confirmKind = kind;
        _confirmSlot = slot;
        _confirmLabel.text = string.Format(overwrite ? _overwriteConfirmText : _confirmText, slot);
        _confirmActionLabel.text = overwrite ? _overwriteLabel : _deleteLabel;
        _status.text = string.Empty;
        _confirmRoot.SetActive(true);
        _confirmOnAction = false;
        _nav.Reset();
        ApplyFocus();
    }

    private void CloseConfirm(bool confirmed)
    {
        int slot = _confirmSlot;
        var kind = _confirmKind;
        _confirmSlot = -1;
        _confirmRoot.SetActive(false);

        if (confirmed && kind == ConfirmKind.Overwrite)
        {
            // CreateSlot only accepts an empty slot: the old save goes first, then a new one is written in its place.
            if (SaveManager.DeleteSlot(slot) && SaveManager.CreateSlot(slot))
            {
                EnterLobby();
                return;
            }
            _status.text = string.Format(_overwriteFailedText, slot);
        }
        else if (confirmed)
        {
            SaveManager.DeleteSlot(slot);
        }

        _focusRow = 0;
        RefreshAndRefocus();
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

    private void OnNavigate(InputAction.CallbackContext ctx)
    {
        var direction = _nav.Evaluate(ctx.ReadValue<Vector2>());
        if (direction == NavDirection.None || _starting)
            return;

        if (_confirmSlot > 0)
        {
            if (direction == NavDirection.Left || direction == NavDirection.Right)
            {
                _confirmOnAction = !_confirmOnAction;
                ApplyFocus();
            }
            return;
        }

        switch (direction)
        {
            case NavDirection.Left: StepCard(-1); break;
            case NavDirection.Right: StepCard(1); break;
            case NavDirection.Up: _focusRow = 0; break;
            case NavDirection.Down: _focusRow = 1; break;
        }
        ApplyFocus();
    }

    private void OnSubmit(InputAction.CallbackContext ctx)
    {
        var button = FocusedButton();
        if (button != null && button.interactable && button.gameObject.activeInHierarchy)
            button.onClick.Invoke();
    }

    private void OnCancel(InputAction.CallbackContext ctx)
    {
        if (_starting)
            return;
        if (_confirmSlot > 0)
            CloseConfirm(false);
        else
            Close();
    }

    // Next card in the direction that has something to press; greyed cards are skipped.
    private void StepCard(int direction)
    {
        int count = _cards.Count;
        int index = _focusCard;
        for (int i = 0; i < count; i++)
        {
            index = ((index + direction) % count + count) % count;
            if (IsUsable(_cards[index]))
            {
                _focusCard = index;
                return;
            }
        }
    }

    private Button FocusedButton()
    {
        if (_confirmSlot > 0)
            return _confirmOnAction ? _confirmAction : _confirmCancel;
        if (_focusCard < 0 || _focusCard >= _cards.Count)
            return null;
        var card = _cards[_focusCard];
        var preferred = _focusRow == 0 ? card.Primary : card.Delete;
        var other = _focusRow == 0 ? card.Delete : card.Primary;
        if (IsShown(preferred))
            return preferred;
        return IsShown(other) ? other : null;
    }

    private void ApplyFocus()
    {
        var button = FocusedButton();
        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(button != null ? button.gameObject : null);
    }

    private static bool IsShown(Button button)
        => button != null && button.gameObject.activeSelf && button.interactable;

    private static bool IsUsable(Card card) => IsShown(card.Primary) || IsShown(card.Delete);

    // New Game: the first empty slot, so the default never overwrites. Load: the slot played most recently.
    // Otherwise the first card with something to press, or -1 when there is none.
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
            if (_cards[i].Slot == preferred && IsUsable(_cards[i]))
                return i;
        for (int i = 0; i < _cards.Count; i++)
            if (IsUsable(_cards[i]))
                return i;
        return -1;
    }

    private void RefreshAndRefocus()
    {
        Refresh();
        if (_focusCard < 0 || _focusCard >= _cards.Count || !IsUsable(_cards[_focusCard]))
            _focusCard = InitialCard();
        _nav.Reset();
        ApplyFocus();
    }

    // ---------- Content ----------

    private void Refresh()
    {
        bool newGame = _mode == SaveSlotsMode.NewGame;
        foreach (var card in _cards)
        {
            card.Data = SaveManager.ReadSlot(card.Slot);
            switch (card.Data.State)
            {
                case ESaveSlotState.Empty:
                    card.Body.text = _emptyText;
                    card.PrimaryLabel.text = _newGameLabel;
                    card.Primary.gameObject.SetActive(newGame);
                    card.Delete.gameObject.SetActive(false);
                    break;
                case ESaveSlotState.Valid:
                    card.Body.text = Summary(card.Data);
                    card.PrimaryLabel.text = newGame ? _overwriteLabel : _loadLabel;
                    card.Primary.gameObject.SetActive(true);
                    card.Delete.gameObject.SetActive(!newGame);
                    break;
                default:
                    // A slot that could not be read right now may hold a good save: nothing is offered on it.
                    card.Body.text = card.Data.ReadFailed ? _readFailedText : newGame ? _damagedNewGameText : _damagedText;
                    card.Primary.gameObject.SetActive(false);
                    card.Delete.gameObject.SetActive(!newGame && !card.Data.ReadFailed);
                    break;
            }

            // A card with nothing to press is greyed.
            bool usable = IsUsable(card);
            card.Title.color = usable ? CpUISettings.MainColor : CpUISettings.LabelColorDisabled;
            card.Body.color = usable ? CpUISettings.LabelColor : CpUISettings.LabelColorDisabled;
        }
    }

    private string Summary(SaveSlot slot)
    {
        var text = new StringBuilder();
        long minutes = slot.PlayTimeSeconds / 60;
        text.AppendLine($"Play time: {minutes / 60} h {minutes % 60:00} min");
        text.AppendLine("Last played: " + slot.LastPlayedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
        var resources = new List<string>();
        foreach (var pair in slot.Resources)
            resources.Add($"{pair.Key} : {pair.Value}");
        text.AppendLine(resources.Count > 0 ? string.Join("   ", resources) : "No resources");
        text.AppendLine($"Characters unlocked: {slot.UnlockedCharacters}");
        if (slot.FromBackup)
            text.AppendLine(_backupText);
        return text.ToString();
    }

    // ---------- Layout (sober; to be redone by the UI pass) ----------

    private void Build()
    {
        var root = (RectTransform)transform;
        Stretch(root);
        var background = GetComponent<Image>();
        if (background == null)
            background = gameObject.AddComponent<Image>();
        background.color = WithAlpha(CpUISettings.ItemBackground, 0.92f);

        var row = NewRect("Cards", root);
        row.anchorMin = new Vector2(0.5f, 0.5f);
        row.anchorMax = new Vector2(0.5f, 0.5f);
        row.sizeDelta = new Vector2(1380f, 560f);
        var layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 40f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = true;

        for (int slot = 1; slot <= SaveStorage.SlotCount; slot++)
            _cards.Add(BuildCard(row, slot, _cards.Count));

        // Under the cards, above the save-failure toast; built before the confirmation so the overlay covers it.
        _status = NewText("Status", root, string.Empty, 28f, CpUISettings.ResultDefeatColor);
        _status.alignment = TextAlignmentOptions.Center;
        var status = _status.rectTransform;
        status.anchorMin = new Vector2(0.5f, 0f);
        status.anchorMax = new Vector2(0.5f, 0f);
        status.pivot = new Vector2(0.5f, 0f);
        status.anchoredPosition = new Vector2(0f, 140f);
        status.sizeDelta = new Vector2(1380f, 50f);

        BuildConfirm(root);
    }

    private Card BuildCard(RectTransform parent, int slot, int cardIndex)
    {
        var rect = NewRect("Slot " + slot, parent);
        rect.gameObject.AddComponent<Image>().color = CpUISettings.ItemBackground;
        var outline = rect.gameObject.AddComponent<UnityEngine.UI.Outline>();
        outline.effectColor = CpUISettings.ItemOutlineIdle;
        outline.effectDistance = new Vector2(2f, -2f);
        var column = rect.gameObject.AddComponent<VerticalLayoutGroup>();
        column.padding = new RectOffset(28, 28, 28, 28);
        column.spacing = 18f;
        column.childControlWidth = true;
        column.childControlHeight = true;
        column.childForceExpandWidth = true;
        column.childForceExpandHeight = false;

        var card = new Card { Slot = slot };
        card.Title = NewText("Title", rect, string.Format(_slotTitle, slot), 40f, CpUISettings.MainColor);
        card.Title.alignment = TextAlignmentOptions.Center;
        Flex(card.Title.gameObject, 60f, 0f);

        card.Body = NewText("Summary", rect, string.Empty, 26f, CpUISettings.LabelColor);
        card.Body.alignment = TextAlignmentOptions.TopLeft;
        Flex(card.Body.gameObject, 0f, 1f);

        card.Primary = NewButton("Primary", rect, string.Empty, () => ActivatePrimary(cardIndex), out card.PrimaryLabel);
        card.Delete = NewButton("Delete", rect, _deleteLabel, () => AskDelete(cardIndex), out _);
        return card;
    }

    private void BuildConfirm(RectTransform root)
    {
        var overlay = NewRect("Confirm", root);
        Stretch(overlay);
        overlay.gameObject.AddComponent<Image>().color = WithAlpha(CpUISettings.ItemBackground, 0.85f);

        var box = NewRect("Box", overlay);
        box.anchorMin = new Vector2(0.5f, 0.5f);
        box.anchorMax = new Vector2(0.5f, 0.5f);
        box.sizeDelta = new Vector2(760f, 300f);
        box.gameObject.AddComponent<Image>().color = CpUISettings.ItemBackgroundOwned;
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
        _confirmAction = NewButton("Confirm", buttons, _deleteLabel, () => CloseConfirm(true), out _confirmActionLabel);

        _confirmRoot = overlay.gameObject;
        _confirmRoot.SetActive(false);
    }

    private static Button NewButton(string name, RectTransform parent, string label, UnityAction onClick, out TextMeshProUGUI text)
    {
        var rect = NewRect(name, parent);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = Color.white;
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        button.colors = new ColorBlock
        {
            normalColor = CpUISettings.ItemBackgroundOwned,
            highlightedColor = CpUISettings.MainColor,
            pressedColor = CpUISettings.MainColorOver,
            selectedColor = CpUISettings.MainColor,
            disabledColor = CpUISettings.LabelColorDisabled,
            colorMultiplier = 1f,
            fadeDuration = 0.1f,
        };
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(onClick);
        Flex(rect.gameObject, 64f, 0f);

        text = NewText("Label", rect, label, 28f, CpUISettings.LabelColor);
        text.alignment = TextAlignmentOptions.Center;
        Stretch(text.rectTransform);
        return button;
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
