using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

/// <summary>
/// Runtime snapshot handed to the upgrade cards so they can display live data the static
/// <see cref="UpgradeBlob"/> does not carry:
/// <list type="bullet">
/// <item>the player's current <see cref="CoreStats"/> (for stat "before → after" previews),</item>
/// <item>a copy of the player's active spells (for the spell level + spell-stat "before → after"),</item>
/// <item>the <see cref="SpellDatabaseSO"/> (to map a spell id to its tags / database index),</item>
/// <item>the player's character affinities, to show a card's amplified value.</item>
/// </list>
/// Built once per selection in <see cref="UpgradeSelectionUIController"/> and passed down to each card.
/// Everything is a value copy, so it stays valid after the originating EntityManager calls.
/// </summary>
public struct UpgradeDisplayContext
{
    public bool HasPlayerStats;
    public CoreStats PlayerStats;

    /// <summary>Copy of the player's ActiveSpell buffer (null if the player has no spells yet).</summary>
    public List<ActiveSpell> ActiveSpells;

    /// <summary>Managed spells database, indexed the same way as <see cref="ActiveSpell.DatabaseIndex"/>.</summary>
    public SpellDatabaseSO SpellsDatabase;

    /// <summary>Copy of the player's CharacterAffinity buffer (null or empty: no affinity, cards shown as authored).</summary>
    public List<CharacterAffinity> Affinities;

    /// <summary>Best affinity efficiency for a spell carrying <paramref name="spellTags"/> (0 = none).</summary>
    public float SpellEfficiency(ESpellTag spellTags)
    {
        if (Affinities == null || Affinities.Count == 0)
            return 0f;
        var native = new NativeArray<CharacterAffinity>(Affinities.Count, Allocator.Temp);
        for (int i = 0; i < Affinities.Count; i++)
            native[i] = Affinities[i];
        float best = AffinityMath.BestSpellEfficiency(native, spellTags);
        native.Dispose();
        return best;
    }

    /// <summary>Best affinity efficiency for a character stat card (0 = none).</summary>
    public float StatEfficiency(ECharacterStat stat)
    {
        if (Affinities == null || Affinities.Count == 0)
            return 0f;
        var native = new NativeArray<CharacterAffinity>(Affinities.Count, Allocator.Temp);
        for (int i = 0; i < Affinities.Count; i++)
            native[i] = Affinities[i];
        float best = AffinityMath.BestStatEfficiency(native, stat);
        native.Dispose();
        return best;
    }

    /// <summary>A tagged card reaches every owned spell carrying one of its tags: the best efficiency among them
    /// (the best one wins, the same rule as when several affinities stack). 0 when no owned spell is reached.</summary>
    public float TaggedCardEfficiency(ESpellTag requiredTags)
    {
        float best = 0f;
        if (ActiveSpells == null || Affinities == null || Affinities.Count == 0)
            return best;
        foreach (var spell in ActiveSpells)
        {
            if (!TryGetSpellSO(spell.DatabaseIndex, out SpellSO spellSO))
                continue; // index outside the database: this spell counts as efficiency 0
            ESpellTag tags = spell.FinalTags;
            if (tags == ESpellTag.None && spellSO != null)
                tags = spellSO.Tags; // FinalTags not computed yet (just unlocked)
            if ((tags & requiredTags) == 0)
                continue;
            // A Summon spell passes a tagged card on to its agents only through its nature (Summon, Structure, Pet),
            // the same gate as SummonStatsSystem: no marker for an amplification no agent receives.
            bool isSummon = spellSO != null ? spellSO.Summon != null : (tags & ESpellTag.Summon) != 0;
            if (isSummon && (requiredTags & tags & SummonNatureBits) == 0)
                continue;
            best = Mathf.Max(best, SpellEfficiency(tags));
        }
        return best;
    }

    private const ESpellTag SummonNatureBits = ESpellTag.Summon | ESpellTag.Structure | ESpellTag.Pet;

    /// <summary>The spell at <paramref name="databaseIndex"/> (null without a database, or for an empty slot). False
    /// only when a database is present and the index is out of its range.</summary>
    private bool TryGetSpellSO(int databaseIndex, out SpellSO spellSO)
    {
        spellSO = null;
        if (SpellsDatabase == null || SpellsDatabase.Spells == null)
            return true;
        if (databaseIndex < 0 || databaseIndex >= SpellsDatabase.Spells.Length)
            return false;
        spellSO = SpellsDatabase.Spells[databaseIndex];
        return true;
    }

    /// <summary>Resolves the database index of the spell carrying <paramref name="id"/>.</summary>
    public bool TryGetSpellIndex(ESpellID id, out int index)
    {
        index = -1;
        if (id == ESpellID.None || SpellsDatabase == null || SpellsDatabase.Spells == null)
            return false;

        var spells = SpellsDatabase.Spells;
        for (int i = 0; i < spells.Length; i++)
        {
            if (spells[i] != null && spells[i].ID == id)
            {
                index = i;
                return true;
            }
        }

        return false;
    }

    /// <summary>Resolves the authored tags of the spell carrying <paramref name="id"/>.</summary>
    public bool TryGetSpellTags(ESpellID id, out ESpellTag tags)
    {
        tags = ESpellTag.None;
        if (!TryGetSpellIndex(id, out int index))
            return false;

        tags = SpellsDatabase.Spells[index].Tags;
        return true;
    }

    /// <summary>
    /// Resolves the authored description of the spell carrying <paramref name="id"/>.
    /// Used as the card text for spell unlocks (whose upgrade asset has no description of its own).
    /// </summary>
    public bool TryGetSpellDescription(ESpellID id, out string description)
    {
        description = string.Empty;
        if (!TryGetSpellIndex(id, out int index))
            return false;

        var spell = SpellsDatabase.Spells[index];
        if (spell == null || string.IsNullOrEmpty(spell.Description))
            return false;

        description = spell.Description;
        return true;
    }

    /// <summary>Finds the player's currently-owned active spell for <paramref name="id"/>, if any.</summary>
    public bool TryGetActiveSpell(ESpellID id, out ActiveSpell spell)
    {
        spell = default;
        if (ActiveSpells == null || !TryGetSpellIndex(id, out int index))
            return false;

        for (int i = 0; i < ActiveSpells.Count; i++)
        {
            if (ActiveSpells[i].DatabaseIndex == index)
            {
                spell = ActiveSpells[i];
                return true;
            }
        }

        return false;
    }
}
