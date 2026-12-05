using System;
using UnityEngine;

/// <summary>
/// Single entry point of the save: the active save (Current), the slot it belongs to, and when it is written — at the
/// end of a frame where it changed, and forced on lobby arrival, run end, application quit and the pause menu's Save
/// button. Before a slot is chosen (main menu, Sandbox started from the menu, a debug StartingState) Current is a new
/// save in memory built from SaveDefaults, never written. Changes are projected into GameState at once by
/// GameStateSync; no screen writes the disk itself.
/// </summary>
[DefaultExecutionOrder(-90)]
public sealed class SaveManager : MonoBehaviour
{
    [Header("Databases (the assets the bakers and the shops use)")]
    [SerializeField] private CharactersDatabaseSO _characters;
    [SerializeField] private AmuletsDatabaseSO _amulets;
    [SerializeField] private MetaUpgradesDatabaseSO _metaUpgrades;

    [Header("New save")]
    [SerializeField] private SaveDefaults _defaults;

    public static SaveData Current { get; private set; }

    /// <summary>1 to SaveStorage.SlotCount, or 0 when Current is the unsaved in-memory new save.</summary>
    public static int ActiveSlot { get; private set; }

    public static SaveCatalog Catalog { get; private set; }
    public static SaveStorage Storage { get; private set; }

    /// <summary>The last write attempt failed; the next forced write retries.</summary>
    public static bool LastWriteFailed { get; private set; }

    /// <summary>Raised after every disk write attempt: true on success.</summary>
    public static event Action<bool> Written;

    private static GameStateSync _sync;
    private static double _pendingPlayTime;
    private static SaveManager _instance;

    // ---------- Host lifecycle ----------

    private void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Debug.LogError("[SaveManager] A second SaveManager was found: it is disabled.", this);
            enabled = false;
            return;
        }
        _instance = this;
        if (_defaults == null)
            Debug.LogError("[SaveManager] No SaveDefaults assigned.", this);

        var catalog = new SaveCatalog(_characters, _amulets, _metaUpgrades, _defaults);
        catalog.Validate();
        _sync = new GameStateSync(catalog);
        Initialize(new SaveStorage(SaveStorage.DefaultRoot), catalog);
        Application.quitting += OnQuitting;
    }

    private void OnEnable()
    {
        if (GameManager.Instance != null)
            GameManager.Instance.OnGameStateChanged += OnGameStateChanged;
    }

    private void OnDisable()
    {
        if (GameManager.Instance != null)
            GameManager.Instance.OnGameStateChanged -= OnGameStateChanged;
    }

    private void OnDestroy()
    {
        if (_instance != this)
            return;
        Application.quitting -= OnQuitting;
        _sync = null;
        Shutdown();
        _instance = null;
    }

    private void Update()
    {
        AddPlayTime(Time.unscaledDeltaTime);
        // Covers the GameState entity appearing (subscene streamed in) or being replaced (live rebake).
        _sync?.Tick(Current);
    }

    private void LateUpdate() => Flush();

    private void OnApplicationQuit() => WriteOnQuit("OnApplicationQuit");

    private static void OnQuitting() => WriteOnQuit("Application.quitting");

    private static void WriteOnQuit(string hook)
    {
        bool wrote = ForceWrite();
        var world = Unity.Entities.World.DefaultGameObjectInjectionWorld;
        Debug.Log($"[SaveManager] {hook}: slot={ActiveSlot} wrote={wrote} world={(world != null && world.IsCreated)}");
    }

    // Lobby covers ReturnToLobby and every shop exit (and drops a Sandbox override of GameState); GameOver comes
    // before the run gains are added, which the end-of-frame write then picks up.
    private static void OnGameStateChanged(EGameState state)
    {
        if (state == EGameState.Lobby)
            Reproject();
        if (state == EGameState.Lobby || state == EGameState.GameOver)
            ForceWrite();
    }

    // ---------- API ----------

    /// <summary>Sets up the static state with an unsaved new save. Called by Awake, and by EditMode tests.</summary>
    public static void Initialize(SaveStorage storage, SaveCatalog catalog)
    {
        Storage = storage;
        Catalog = catalog;
        SetCurrent(SaveData.CreateNew(catalog != null ? catalog.Defaults : null), 0);
    }

    public static void Shutdown()
    {
        SetCurrent(null, 0);
        Storage = null;
        Catalog = null;
    }

    public static SaveSlot ReadSlot(int slot)
        => Storage != null && IsValidSlot(slot) ? Storage.ReadSlot(slot, Catalog) : SaveSlot.Empty(slot);

    /// <summary>Starts a new save in an empty slot, writes it at once and makes it active. False when the slot is not
    /// empty or the write failed.</summary>
    public static bool CreateSlot(int slot)
    {
        if (Storage == null || !IsValidSlot(slot) || ReadSlot(slot).State != ESaveSlotState.Empty)
            return false;
        ForceWrite();
        var data = SaveData.CreateNew(Catalog != null ? Catalog.Defaults : null);
        if (!WriteNow(slot, data, 0))
            return false;
        SetCurrent(data, slot);
        return true;
    }

    /// <summary>Makes a slot's save active (from its backup when save.json is unreadable). False when empty or damaged.</summary>
    public static bool LoadSlot(int slot)
    {
        if (Storage == null || !IsValidSlot(slot))
            return false;
        ForceWrite();
        var status = Storage.Load(slot, Catalog != null ? Catalog.Defaults : null, true, out var data);
        if (status != SaveLoadStatus.Loaded && status != SaveLoadStatus.LoadedFromBackup)
            return false;
        SetCurrent(data, slot);
        return true;
    }

    /// <summary>Writes the active save, then leaves it: back to the unsaved in-memory new save, ActiveSlot 0, as at
    /// launch (main menu). Idle time afterwards is not added to the slot, and its last-played date does not move.</summary>
    public static void CloseSlot()
    {
        if (Storage == null || ActiveSlot == 0)
            return;
        ForceWrite();
        SetCurrent(SaveData.CreateNew(Catalog != null ? Catalog.Defaults : null), 0);
    }

    /// <summary>Deletes a slot's files. Deleting the active slot falls back to an unsaved new save.</summary>
    public static bool DeleteSlot(int slot)
    {
        if (Storage == null || !IsValidSlot(slot) || !Storage.Delete(slot))
            return false;
        if (slot == ActiveSlot)
            SetCurrent(SaveData.CreateNew(Catalog != null ? Catalog.Defaults : null), 0);
        return true;
    }

    /// <summary>End-of-frame write: once, and only when something changed since the last write.</summary>
    public static bool Flush()
    {
        if (Current == null || ActiveSlot == 0 || !Current.IsDirty)
            return false;
        return WriteActive();
    }

    /// <summary>Forced write (lobby, run end, quit, Save button): when something changed, after a failed write, or
    /// with at least one second of play time pending. Otherwise nothing.</summary>
    public static bool ForceWrite()
    {
        if (Current == null || ActiveSlot == 0)
            return false;
        if (!Current.IsDirty && !LastWriteFailed && _pendingPlayTime < 1.0)
            return false;
        return WriteActive();
    }

    /// <summary>Rewrites the projection of Current into GameState now, even without a change (drops a Sandbox override).</summary>
    public static void Reproject() => _sync?.Push(Current);

    /// <summary>Adds play time to the active save without marking it changed; folded in at the next write.</summary>
    public static void AddPlayTime(double seconds)
    {
        if (ActiveSlot != 0 && seconds > 0)
            _pendingPlayTime += seconds;
    }

    // ---------- Internals ----------

    private static bool IsValidSlot(int slot) => slot >= 1 && slot <= SaveStorage.SlotCount;

    private static bool WriteActive()
    {
        long whole = (long)Math.Floor(_pendingPlayTime);
        _pendingPlayTime -= whole;
        return WriteNow(ActiveSlot, Current, whole);
    }

    private static bool WriteNow(int slot, SaveData data, long playSeconds)
    {
        data.Get<SummarySaveSection>().RecordPlaySession(playSeconds, DateTime.UtcNow);
        bool written = Storage.Write(slot, data);
        LastWriteFailed = !written;
        // Cleared even on failure, so a failing disk is not retried every frame; the next forced write retries.
        data.ClearDirty();
        Written?.Invoke(written);
        return written;
    }

    private static void SetCurrent(SaveData data, int slot)
    {
        if (Current != null)
            Current.Changed -= OnCurrentChanged;
        Current = data;
        ActiveSlot = data != null ? slot : 0;
        _pendingPlayTime = 0;
        LastWriteFailed = false;
        if (Current != null)
            Current.Changed += OnCurrentChanged;
        _sync?.Push(Current);
    }

    // The shops re-read GameState in the same frame as a purchase: the projection cannot wait for the end of the frame.
    private static void OnCurrentChanged() => _sync?.Push(Current);

#if UNITY_EDITOR
    [UnityEditor.MenuItem("Tools/Save/Open save directory")]
    private static void OpenSaveDirectory()
    {
        System.IO.Directory.CreateDirectory(SaveStorage.DefaultRoot);
        UnityEditor.EditorUtility.RevealInFinder(SaveStorage.DefaultRoot);
    }
#endif
}
