using Unity.Entities;

/// <summary>
/// Buffer element that represents a <b>permanent</b> upgrade applied to spells sharing the required
/// tags. Added by <see cref="ApplyUpgradeSystem"/> (level-up upgrades, amulet modifiers) and consumed
/// by <see cref="SpellStatsCalculationSystem"/> when it recomputes each spell's Final stats.
/// <br/><br/>
/// For <i>temporary</i> stat changes on the caster (buffs / debuffs), use <c>CharacterStatBuff</c>
/// instead (§9.2 of SPELL_TAXONOMY). Naming matrix: <c>*Upgrade</c> = permanent, <c>*Buff</c> = temporary.
/// </summary>
public struct SpellStatUpgrade : IBufferElementData
{
    public ESpellTag RequiredTags;
    public ESpellStat SpellStat;
    /// <summary>Additive delta (all modifiers are additive).</summary>
    public float Value;

    public const byte SourceNone = 0;
    public const byte SourceCard = 1;

    /// <summary>Where the entry comes from. <see cref="SourceCard"/> = a run card picked by the player: its gain is
    /// scaled by the owner's character affinity per spell (SpellStatsCalculationSystem, SummonStatsSystem). Amulets,
    /// agent copies (already scaled) and direct writes stay <see cref="SourceNone"/> and are never scaled.</summary>
    public byte Source;
}
