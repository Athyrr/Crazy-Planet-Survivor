using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Scripting;

/// <summary>Last chosen character and equipped amulet. Projected after the unlocks: a selection that no longer
/// resolves, or is locked, falls back to SaveDefaults (character) or to none (amulet).</summary>
[Preserve]
[SaveSection("selection", version: 1)]
[JsonObject(MemberSerialization.OptIn)]
public sealed class SelectionSaveSection : SaveSection, IGameStateSync
{
    [JsonProperty("character")] private SaveAssetRef _character;
    [JsonProperty("amulet")] private SaveAssetRef _amulet;

    [Preserve]
    public SelectionSaveSection() { }

    public int SyncOrder => 10;

    public override void OnNewSave(SaveDefaults defaults)
    {
        _character = defaults != null ? SaveAssetRef.From(defaults.DefaultCharacter) : null;
        _amulet = null;
    }

    public bool IsSelected(CharacterSO character) => _character != null && _character.Is(character);

    public bool IsEquipped(AmuletSO amulet) => _amulet != null && _amulet.Is(amulet);

    /// <summary>The character the projection selects: the saved one when it exists in the catalog and is unlocked,
    /// otherwise the SaveDefaults one. Null without a catalog.</summary>
    public CharacterSO ResolveCharacter(SaveCatalog catalog)
    {
        if (catalog == null)
            return null;
        var character = _character != null && catalog.Characters != null ? catalog.Characters.GetById(_character.Id) : null;
        if (character != null && Owner.Get<UnlocksSaveSection>().IsUnlocked(character))
            return character;
        return catalog.Defaults != null ? catalog.Defaults.DefaultCharacter : null;
    }

    /// <summary>Selects an unlocked character. False when locked, without an Id, or already selected.</summary>
    public bool SelectCharacter(CharacterSO character)
    {
        if (character == null || string.IsNullOrEmpty(character.Id) || IsSelected(character))
            return false;
        if (!Owner.Get<UnlocksSaveSection>().IsUnlocked(character))
            return false;
        _character = SaveAssetRef.From(character);
        MarkDirty();
        return true;
    }

    /// <summary>Equips an unlocked amulet, or none with null. False when locked or unchanged.</summary>
    public bool EquipAmulet(AmuletSO amulet)
    {
        if (amulet == null)
        {
            if (_amulet == null)
                return false;
            _amulet = null;
            MarkDirty();
            return true;
        }
        if (string.IsNullOrEmpty(amulet.Id) || IsEquipped(amulet))
            return false;
        if (!Owner.Get<UnlocksSaveSection>().IsUnlocked(amulet))
            return false;
        _amulet = SaveAssetRef.From(amulet);
        MarkDirty();
        return true;
    }

    public void WriteTo(GameStateProjection projection, SaveCatalog catalog)
    {
        int character = _character != null ? catalog.CharacterIndex(_character.Id) : -1;
        if (character < 0 || !projection.UnlockedCharacters.Contains(character))
            character = DefaultCharacterIndex(catalog);
        projection.SelectedCharacter = character;

        int amulet = _amulet != null ? catalog.AmuletIndex(_amulet.Id) : -1;
        projection.EquippedAmulet = amulet >= 0 && projection.UnlockedAmulets.Contains(amulet) ? amulet : -1;
    }

    // Never an invalid index: PlayerSpawnerSystem silently spawns no player for one.
    private static int DefaultCharacterIndex(SaveCatalog catalog)
    {
        var fallback = catalog.Defaults != null ? catalog.Defaults.DefaultCharacter : null;
        int index = fallback != null ? catalog.CharacterIndex(fallback.Id) : -1;
        if (index >= 0)
            return index;
        Debug.LogError("[SelectionSaveSection] The default character of SaveDefaults is not in the characters database: index 0 is used.");
        return 0;
    }
}
