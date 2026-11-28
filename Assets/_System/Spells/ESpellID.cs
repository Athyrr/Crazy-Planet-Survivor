using System;

public enum ESpellID : byte
{
    None = 0,

    // Player Spells
    Fireball = 1,
    ShockShard = 2,
    FrozenZone = 3,
    ShockChain = 4,
    TechHoles = 5,
    ShockStrike = 6,
    DraconicVomit = 7,
    LightningTornado = 8,
    PoisonFloor = 9,
    FireOrbs = 10,
    PoisonNeedle = 11,
    DiscoWaveSlash = 18,

    // Enemy Spells
    Enemy_Projectile = 12,
    Boss_ImpaleFire = 15,
    Boss_VortexFire = 16,
    Boss_Fireball = 17,

    VoidSlash = 13,
    VoidPulse = 14,
    FreezingBlow = 19,
    ProjecttileGeometric = 20,
    VolcanusVortux = 21,

    // Emitter children — never unlocked directly, one unique ID each.
    Explosion_Fire = 22,
    Explosion_Tech = 23,
    Explosion_Shock = 24,
    Explosion_Frost = 25,
    FireOrb = 26,
    IcePillar = 27,

    // Channeled beam: Beam = root (unlocked), Beam_Ray = its attached child (never unlocked directly)
    Beam = 28,
    Beam_Ray = 29,

    // Summons (allegeance-summon): test content, provisional visuals
    Summon_TurretFireball = 30,
    Summon_Pet = 31,
    Summon_TurretBeam = 32,
    Fireball_Turret = 33, // attack spell of Summon_TurretFireball (no base bounce), never in the player's pools
    Scratch = 34, // melee attack spell of Summon_Pet (yellow-white Void Slash copy), never in the player's pools

    // Characters
    TechShot = 35 // Engineer starting attack (ProjectileGeometric copy, tech VFX)
}

/// <summary>
/// Wrapper struct to use ESpellID as key in NativeHashMap or NativeHashSet.
/// </summary>
public struct SpellKey : IEquatable<SpellKey>
{
    public ESpellID Value;

    public bool Equals(SpellKey other)
    {
        return Value == other.Value;
    }

    public override int GetHashCode()
    {
        return (int)Value;
    }
}
