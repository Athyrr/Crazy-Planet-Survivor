using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine.Scripting;

/// <summary>Purchased meta-upgrade levels, by upgrade Id. Only the level is saved; the total bonus is computed at
/// projection time. An entry whose upgrade no longer exists is kept and ignored.</summary>
[Preserve]
[SaveSection("metaUpgrades", version: 1)]
[JsonObject(MemberSerialization.OptIn)]
public sealed class MetaUpgradesSaveSection : SaveSection, IGameStateSync
{
    [Preserve]
    [JsonObject(MemberSerialization.OptIn)]
    public sealed class LevelEntry
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("name")] public string Name;
        [JsonProperty("level")] public int Level;

        [Preserve]
        public LevelEntry() { }
    }

    [JsonProperty("levels")] private List<LevelEntry> _levels = new List<LevelEntry>();

    [Preserve]
    public MetaUpgradesSaveSection() { }

    public int SyncOrder => 0;

    public int GetLevel(MetaUpgradeSO upgrade)
    {
        var entry = Find(upgrade);
        return entry != null ? entry.Level : 0;
    }

    /// <summary>Sets a level between 0 and the upgrade's level count. False when out of range or unchanged.</summary>
    public bool SetLevel(MetaUpgradeSO upgrade, int level)
    {
        if (upgrade == null || string.IsNullOrEmpty(upgrade.Id))
            return false;
        int max = upgrade.BonusPerLevel != null ? upgrade.BonusPerLevel.Length : 5;
        if (level < 0 || level > max)
            return false;
        var entry = Find(upgrade);
        if (entry == null)
        {
            if (level == 0)
                return false;
            entry = new LevelEntry { Id = upgrade.Id };
            _levels.Add(entry);
        }
        if (entry.Level == level)
            return false;
        entry.Level = level;
        entry.Name = upgrade.name;
        MarkDirty();
        return true;
    }

    /// <summary>Every listed upgrade back to level 0 (one change). Entries of other upgrades are kept.</summary>
    public void ResetLevels(IEnumerable<MetaUpgradeSO> upgrades)
    {
        if (upgrades == null)
            return;
        bool changed = false;
        foreach (var upgrade in upgrades)
        {
            var entry = Find(upgrade);
            if (entry == null)
                continue;
            _levels.Remove(entry);
            changed = true;
        }
        if (changed)
            MarkDirty();
    }

    public void WriteTo(GameStateProjection projection, SaveCatalog catalog)
    {
        var upgrades = catalog.MetaUpgrades != null ? catalog.MetaUpgrades.Upgrades : null;
        if (upgrades == null)
            return;
        var stats = new HashSet<ECharacterStat>();
        foreach (var upgrade in upgrades)
        {
            // Two upgrades on one stat: the first in database order wins (SaveCatalog.Validate logs the second).
            if (upgrade == null || !stats.Add(upgrade.TargetStat))
                continue;
            int level = GetLevel(upgrade);
            if (level <= 0)
                continue;
            projection.MetaLevels.Add(new MetaProgressionLevelElement
            {
                Stat = upgrade.TargetStat,
                Level = level,
                TotalBonus = upgrade.GetTotalBonus(level),
            });
        }
    }

    private LevelEntry Find(MetaUpgradeSO upgrade)
    {
        if (upgrade == null || string.IsNullOrEmpty(upgrade.Id))
            return null;
        foreach (var entry in _levels)
        {
            if (entry != null && entry.Id == upgrade.Id)
                return entry;
        }
        return null;
    }
}
