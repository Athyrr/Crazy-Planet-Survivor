using Unity.Collections;

/// <summary>
/// Character affinities: the gain of a run card on a targeted spell or character stat is multiplied by
/// (1 + efficiency). Only continuous stats and only gains: integer counts, flags and maluses keep their value.
/// Several matching entries: the best efficiency, never a sum. Pure and Burst-compatible.
/// </summary>
public static class AffinityMath
{
    public const ulong AllStatsMask = ulong.MaxValue;

    public static ulong StatBit(ECharacterStat stat)
    {
        int i = (int)stat;
        return i > 0 && i < 64 ? 1UL << i : 0UL;
    }

    public static float SpellMatch(in CharacterAffinity affinity, ESpellTag spellTags)
        => (affinity.Tags & spellTags) != 0 ? affinity.Efficiency : 0f;

    public static float StatMatch(in CharacterAffinity affinity, ECharacterStat stat)
        => (affinity.StatMask & StatBit(stat)) != 0 ? affinity.Efficiency : 0f;

    public static float BestSpellEfficiency(NativeArray<CharacterAffinity> affinities, ESpellTag spellTags)
    {
        float best = 0f;
        for (int i = 0; i < affinities.Length; i++)
        {
            float e = SpellMatch(affinities[i], spellTags);
            if (e > best) best = e;
        }
        return best;
    }

    public static float BestStatEfficiency(NativeArray<CharacterAffinity> affinities, ECharacterStat stat)
    {
        float best = 0f;
        for (int i = 0; i < affinities.Length; i++)
        {
            float e = StatMatch(affinities[i], stat);
            if (e > best) best = e;
        }
        return best;
    }

    /// <summary>Integer counts are never amplified (one more turret stays one more turret).</summary>
    public static bool IsAmplifiable(ESpellStat stat)
    {
        switch (stat)
        {
            case ESpellStat.None:
            case ESpellStat.Amount:
            case ESpellStat.BounceCount:
            case ESpellStat.PierceCount:
            case ESpellStat.SplitCount:
            case ESpellStat.SplitDepth:
                return false;
            default:
                return true;
        }
    }

    /// <summary>Integer counts, one-shot flags and Health (no stat case) are never amplified.</summary>
    public static bool IsAmplifiable(ECharacterStat stat)
    {
        switch (stat)
        {
            case ECharacterStat.None:
            case ECharacterStat.Health:
            case ECharacterStat.Amount:
            case ECharacterStat.BounceCount:
            case ECharacterStat.PierceCount:
            case ECharacterStat.DashCount:
            case ECharacterStat.DashKnockback:
            case ECharacterStat.DashReflect:
            case ECharacterStat.BurnCanCrit:
            case ECharacterStat.BurnCanLifeSteal:
            case ECharacterStat.ExplosionCanLifeSteal:
                return false;
            default:
                return true;
        }
    }

    /// <summary>Every spell stat gains when it rises (a CooldownReduction or TickRate bonus is a positive delta).</summary>
    public static bool IsGain(ESpellStat stat, float value) => value > 0f;

    /// <summary>A lower DashCooldown is the gain; every other character stat gains when it rises.</summary>
    public static bool IsGain(ECharacterStat stat, float value)
        => stat == ECharacterStat.DashCooldown ? value < 0f : value > 0f;

    public static float ScaleSpellValue(ESpellStat stat, float value, float efficiency)
        => efficiency > 0f && IsAmplifiable(stat) && IsGain(stat, value) ? value * (1f + efficiency) : value;

    public static float ScaleCharacterValue(ECharacterStat stat, float value, float efficiency)
        => efficiency > 0f && IsAmplifiable(stat) && IsGain(stat, value) ? value * (1f + efficiency) : value;
}
