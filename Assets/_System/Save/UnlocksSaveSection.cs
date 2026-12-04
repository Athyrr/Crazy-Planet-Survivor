using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Scripting;

/// <summary>Unlocked characters and amulets (purchase or NFC). An entry whose asset no longer exists is kept and ignored.</summary>
[Preserve]
[SaveSection("unlocks", version: 1)]
[JsonObject(MemberSerialization.OptIn)]
public sealed class UnlocksSaveSection : SaveSection, IGameStateSync
{
    [JsonProperty("characters")] private List<SaveAssetRef> _characters = new List<SaveAssetRef>();
    [JsonProperty("amulets")] private List<SaveAssetRef> _amulets = new List<SaveAssetRef>();

    [Preserve]
    public UnlocksSaveSection() { }

    public int SyncOrder => 0;

    public override void OnNewSave(SaveDefaults defaults)
    {
        _characters.Clear();
        _amulets.Clear();
        if (defaults == null)
            return;
        AddRef(_characters, defaults.DefaultCharacter);
        if (defaults.StartingCharacters != null)
        {
            foreach (var character in defaults.StartingCharacters)
                AddRef(_characters, character);
        }
        if (defaults.StartingAmulets != null)
        {
            foreach (var amulet in defaults.StartingAmulets)
                AddRef(_amulets, amulet);
        }
    }

    public bool IsUnlocked(CharacterSO character) => Contains(_characters, character);

    public bool IsUnlocked(AmuletSO amulet) => Contains(_amulets, amulet);

    /// <summary>Unlocks a character. False when already unlocked or without an Id.</summary>
    public bool Unlock(CharacterSO character) => AddAndMark(_characters, character);

    /// <summary>Unlocks an amulet. False when already unlocked or without an Id.</summary>
    public bool Unlock(AmuletSO amulet) => AddAndMark(_amulets, amulet);

    /// <summary>Unlocked characters that exist in the catalog; every entry when no catalog is given.</summary>
    public int CountCharacters(SaveCatalog catalog)
    {
        int count = 0;
        foreach (var entry in _characters)
        {
            if (entry != null && (catalog == null || catalog.CharacterIndex(entry.Id) >= 0))
                count++;
        }
        return count;
    }

    public void WriteTo(GameStateProjection projection, SaveCatalog catalog)
    {
        foreach (var entry in _characters)
        {
            int index = entry != null ? catalog.CharacterIndex(entry.Id) : -1;
            if (index >= 0 && !projection.UnlockedCharacters.Contains(index))
                projection.UnlockedCharacters.Add(index);
        }
        foreach (var entry in _amulets)
        {
            int index = entry != null ? catalog.AmuletIndex(entry.Id) : -1;
            if (index >= 0 && !projection.UnlockedAmulets.Contains(index))
                projection.UnlockedAmulets.Add(index);
        }
    }

    private bool AddAndMark<T>(List<SaveAssetRef> list, T asset) where T : ScriptableObject, IStableId
    {
        if (!AddRef(list, asset))
            return false;
        MarkDirty();
        return true;
    }

    private static bool AddRef<T>(List<SaveAssetRef> list, T asset) where T : ScriptableObject, IStableId
    {
        if (asset == null || string.IsNullOrEmpty(asset.Id) || Contains(list, asset))
            return false;
        list.Add(SaveAssetRef.From(asset));
        return true;
    }

    private static bool Contains<T>(List<SaveAssetRef> list, T asset) where T : ScriptableObject, IStableId
    {
        if (asset == null)
            return false;
        foreach (var entry in list)
        {
            if (entry != null && entry.Is(asset))
                return true;
        }
        return false;
    }
}
