public enum ESpellStat
{
    None,

    // Core Combat
    Damage,             
    CooldownReduction,         

    // Spatial
    Speed,           
    Range,
    Size,

    // Lifetime
    Duration,          

    // Mechanics
    Amount,           
    TickRate,           

    // Specifics
    BounceCount,
    PierceCount,
    CritChance,
    CritDamage,

    // Sustain
    LifeStealChance,

    // Status effects (per-spell bonus, opt-in via a concrete upgrade)
    BurnMagnitude,
    SlowMagnitude,

    // Emitters (generalized-emitter) — appended at the END: assets serialize the index.
    SplitCount,
    SplitDepth,
    ExplosionSize,

    // Cadence — appended at the END: assets serialize the index. Shortens the cooldown of cooldown spells AND the tick
    // interval of ticking spells (a Beam has no cooldown): adds to CooldownReduction and to TickRate.
    AttackRate
}