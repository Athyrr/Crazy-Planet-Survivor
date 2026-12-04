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

/// <summary>
/// Save slot screen opened by the main menu's Play: three cards. An empty card creates a save ("New Game"); a
/// filled card shows its summary and loads it; a filled or damaged card offers "Delete" behind a confirmation. Choosing
/// a slot enters the lobby. Explicit input like the other menus: Navigate moves the focus (left/right between cards,
/// up/down inside a card, left/right in the confirmation), Submit activates it, Cancel closes the confirmation or goes
/// back to the main menu. The cards are built in code with CpUISettings colors on first open.
/// </summary>
public sealed class SaveSlotsController : UIControllerBase
{
    [Header("Screen copy")]
    [SerializeField] private string _slotTitle = "Slot {0}";
    [SerializeField] private string _newGameLabel = "New Game";
    [SerializeField] private string _loadLabel = "Load";
    [SerializeField] private string _deleteLabel = "Delete";
    [SerializeField] private string _cancelLabel = "Cancel";
    [SerializeField] private string _emptyText = "Empty";
    [SerializeField] private string _damagedText = "Damaged save: it can only be deleted.";
    [SerializeField] private string _backupText = "Restored from the backup copy.";
    [SerializeField] private string _confirmText = "Delete slot {0}? This cannot be undone.";

    private sealed class Card
    {
        public int Slot;
        public TextMeshProUGUI Body;
        public Button Primary;
        public TextMeshProUGUI PrimaryLabel;
        public Button Delete;
        public SaveSlot Data;
    }

    private readonly List<Card> _cards = new List<Card>();
    private GameObject _confirmRoot;
    private TextMeshProUGUI _confirmLabel;
    private Button _confirmDelete;
    private Button _confirmCancel;

    private ISaveSlotsOwner _owner;
    private GameInputs _inputs;
    private NavRepeatFilter _nav;
    private bool _prevSendNavEvents = true;
    private int _focusCard;
    private int _focusRow;          // 0 = primary button, 1 = delete button
    private int _confirmSlot = -1;  // slot awaiting the delete confirmation, -1 = none
    private bool _confirmOnDelete;  // focus inside the confirmation
    private bool _starting;

    public void Open(ISaveSlotsOwner owner)
    {
        _owner = owner;
        gameObject.SetActive(true);
    }

    private void Awake() => Build();

    private void OnEnable()
    {
        _starting = false;
        _confirmSlot = -1;
        if (_confirmRoot != null)
            _confirmRoot.SetActive(false);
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
        _focusCard = 0;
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
        bool ready = card.Data.State == ESaveSlotState.Empty
            ? SaveManager.CreateSlot(card.Slot)
            : card.Data.State == ESaveSlotState.Valid && SaveManager.LoadSlot(card.Slot);
        if (!ready)
        {
            Refresh();
            ApplyFocus();
            return;
        }

        _starting = true;
        if (GameManager.Instance != null)
            GameManager.Instance.StartNewGame();
    }

    private void AskDelete(int cardIndex)
    {
        if (_starting)
            return;
        _confirmSlot = _cards[cardIndex].Slot;
        _confirmLabel.text = string.Format(_confirmText, _confirmSlot);
        _confirmRoot.SetActive(true);
        _confirmOnDelete = false;
        _nav.Reset();
        ApplyFocus();
    }

    private void CloseConfirm(bool delete)
    {
        if (delete && _confirmSlot > 0)
            SaveManager.DeleteSlot(_confirmSlot);
        _confirmSlot = -1;
        _confirmRoot.SetActive(false);
        Refresh();
        _focusRow = 0;
        _nav.Reset();
        ApplyFocus();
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
                _confirmOnDelete = !_confirmOnDelete;
                ApplyFocus();
            }
            return;
        }

        switch (direction)
        {
            case NavDirection.Left: _focusCard = (_focusCard + _cards.Count - 1) % _cards.Count; break;
            case NavDirection.Right: _focusCard = (_focusCard + 1) % _cards.Count; break;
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

    private Button FocusedButton()
    {
        if (_confirmSlot > 0)
            return _confirmOnDelete ? _confirmDelete : _confirmCancel;
        var card = _cards[_focusCard];
        var preferred = _focusRow == 0 ? card.Primary : card.Delete;
        var other = _focusRow == 0 ? card.Delete : card.Primary;
        if (preferred.gameObject.activeSelf)
            return preferred;
        return other.gameObject.activeSelf ? other : null;
    }

    private void ApplyFocus()
    {
        var button = FocusedButton();
        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(button != null ? button.gameObject : null);
    }

    // ---------- Content ----------

    private void Refresh()
    {
        foreach (var card in _cards)
        {
            card.Data = SaveManager.ReadSlot(card.Slot);
            switch (card.Data.State)
            {
                case ESaveSlotState.Empty:
                    card.Body.text = _emptyText;
                    card.PrimaryLabel.text = _newGameLabel;
                    card.Primary.gameObject.SetActive(true);
                    card.Delete.gameObject.SetActive(false);
                    break;
                case ESaveSlotState.Valid:
                    card.Body.text = Summary(card.Data);
                    card.PrimaryLabel.text = _loadLabel;
                    card.Primary.gameObject.SetActive(true);
                    card.Delete.gameObject.SetActive(true);
                    break;
                default:
                    card.Body.text = _damagedText;
                    card.Primary.gameObject.SetActive(false);
                    card.Delete.gameObject.SetActive(true);
                    break;
            }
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

        var title = NewText("Title", rect, string.Format(_slotTitle, slot), 40f, CpUISettings.MainColor);
        title.alignment = TextAlignmentOptions.Center;
        Flex(title.gameObject, 60f, 0f);

        var card = new Card { Slot = slot };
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
        _confirmDelete = NewButton("Delete", buttons, _deleteLabel, () => CloseConfirm(true), out _);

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
