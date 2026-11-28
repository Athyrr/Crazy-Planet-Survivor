using Unity.Entities;

/// <summary>
/// One baked affinity of a character: the GAIN of a run card on a spell carrying one of <see cref="Tags"/>, or on a
/// character stat whose bit is set in <see cref="StatMask"/>, is multiplied by (1 + <see cref="Efficiency"/>).
/// Present only on a player whose CharacterSO lists affinities (PlayerAuthoring). Read through <see cref="AffinityMath"/>.
/// </summary>
[InternalBufferCapacity(2)]
public struct CharacterAffinity : IBufferElementData
{
    public ESpellTag Tags;
    /// <summary>Bit (int)ECharacterStat set per targeted stat; <see cref="AffinityMath.AllStatsMask"/> = every stat.</summary>
    public ulong StatMask;
    /// <summary>Extra share of a gain: 0.5 = +50 %.</summary>
    public float Efficiency;
}
