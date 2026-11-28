using System;
using UnityEngine;

/// <summary>
/// One affinity of a character: the gain of a run card on a spell carrying one of <see cref="Tags"/>, or on one of
/// <see cref="Stats"/> (every stat with <see cref="AllStats"/>), is multiplied by (1 + <see cref="Efficiency"/>).
/// Continuous stats and gains only. Baked into <see cref="CharacterAffinity"/>.
/// </summary>
[Serializable]
public struct CharacterAffinityEntry
{
    [Tooltip("Spell tags this affinity reaches: a run card on a spell carrying one of them. None = no spell.")]
    public ESpellTag Tags;

    [Tooltip("Character stats this affinity reaches (stat cards). Ignored when All Stats is on.")]
    public ECharacterStat[] Stats;

    [Tooltip("Reaches every character stat.")]
    public bool AllStats;

    [Tooltip("Extra share of a card's gain: 0.5 = +50%. 0 or less = no effect.")]
    public float Efficiency;

    public ulong ToStatMask()
    {
        if (AllStats)
            return AffinityMath.AllStatsMask;
        ulong mask = 0UL;
        if (Stats != null)
            foreach (var stat in Stats)
                mask |= AffinityMath.StatBit(stat);
        return mask;
    }
}
