using System.Collections.Generic;
using UnityEngine;

/// <summary>Resolves saved asset Ids against the game databases (the same assets the bakers and the shops use), and
/// holds the new-save defaults.</summary>
public sealed class SaveCatalog
{
    public CharactersDatabaseSO Characters { get; }
    public AmuletsDatabaseSO Amulets { get; }
    public MetaUpgradesDatabaseSO MetaUpgrades { get; }
    public SaveDefaults Defaults { get; }

    public SaveCatalog(CharactersDatabaseSO characters, AmuletsDatabaseSO amulets, MetaUpgradesDatabaseSO metaUpgrades, SaveDefaults defaults)
    {
        Characters = characters;
        Amulets = amulets;
        MetaUpgrades = metaUpgrades;
        Defaults = defaults;
    }

    /// <summary>Logs every missing or duplicate Id, and every meta upgrade targeting a stat already targeted by an
    /// earlier one (that one is ignored by the projection). True when clean.</summary>
    public bool Validate()
    {
        bool valid = true;
        if (Characters != null)
            valid &= StableIdUtils.Validate(Characters.Characters, Characters);
        if (Amulets != null)
            valid &= StableIdUtils.Validate(Amulets.Amulets, Amulets);
        if (MetaUpgrades != null && MetaUpgrades.Upgrades != null)
        {
            valid &= StableIdUtils.Validate(MetaUpgrades.Upgrades, MetaUpgrades);
            var stats = new HashSet<ECharacterStat>();
            foreach (var upgrade in MetaUpgrades.Upgrades)
            {
                if (upgrade == null || stats.Add(upgrade.TargetStat))
                    continue;
                Debug.LogError($"[SaveCatalog] Meta upgrade '{upgrade.name}' targets {upgrade.TargetStat}, already targeted by an earlier upgrade: it is ignored.", upgrade);
                valid = false;
            }
        }
        return valid;
    }

    public int CharacterIndex(string id) => Characters != null ? Characters.IndexOfId(id) : -1;

    public int AmuletIndex(string id) => Amulets != null ? Amulets.IndexOfId(id) : -1;

    public MetaUpgradeSO MetaUpgrade(string id) => MetaUpgrades != null ? MetaUpgrades.GetById(id) : null;
}
