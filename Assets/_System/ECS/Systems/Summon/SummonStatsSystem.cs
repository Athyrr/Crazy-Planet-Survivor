using Unity.Burst;
using Unity.Collections;
using Unity.Entities;

/// <summary>
/// Agent stats (spec allegeance-summon §2-3), on frames where the agent or its owner carries SpellStatsCalculationRequest:
///   • CoreStats = SummonMath.ComposeAgentCoreStats(SummonSO base, ratios, owner CoreStats) — inheritance per stat kind,
///     Damage × (1 + owner SummonPower). Only the owner's CoreStats are read: its temporary CharacterStatBuff entries
///     (SummonPower included) are not inherited;
///   • each attack ActiveSpell of the agent receives the RAW upgrades of the owner's Summon spell (Local*, AddedEffects,
///     AddedTags without form bits, GrantedCapabilities), never its Final* (they already hold the owner's CoreStats);
///     Amount and Duration are excluded (consumed by the Summon); plus the owner's CoreStats Bounce / Pierce in full, only
///     on an attack spell that bounces (resp. pierces) at base (SummonMath.InheritedOwnerCount, spec §2 amended 2026-11-08);
///   • the agent's SpellStatUpgrade buffer = the owner's entries whose tags reach the agent's Summon spell nature
///     (Summon, Structure, Pet) (RequiredTags → All, without Amount / Duration); every other tagged upgrade of the
///     player stays out (no leak: the player influences the agent only through its character stats and SummonPower).
/// SpellStatsCalculationSystem (generic) then recomputes the agent's Final*: in the same frame when the agent already
/// carried the request (spawn), one frame later otherwise (request added through the EndSimulation ECB).
/// </summary>
[UpdateInGroup(typeof(SimulationSystemGroup))]
[UpdateBefore(typeof(SpellStatsCalculationSystem))]
[BurstCompile]
public partial struct SummonStatsSystem : ISystem
{
    private const ESpellTag FormBits = ESpellTag.Ranged | ESpellTag.Melee | ESpellTag.Projectile | ESpellTag.Area
                                       | ESpellTag.Summon | ESpellTag.Buff | ESpellTag.Debuff
                                       | ESpellTag.Structure | ESpellTag.Pet;

    /// <summary>Nature axis of a Summon spell: a player entry reaches an agent only through one of these bits.</summary>
    private const ESpellTag NatureBits = ESpellTag.Summon | ESpellTag.Structure | ESpellTag.Pet;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<Summon>();
        state.RequireForUpdate<SpellsDatabase>();
        state.RequireForUpdate<EndSimulationEntityCommandBufferSystem.Singleton>();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        var dirty = new NativeList<Entity>(Allocator.Temp);
        foreach (var (summon, agent) in SystemAPI.Query<RefRO<Summon>>().WithEntityAccess())
        {
            if (SystemAPI.HasComponent<SpellStatsCalculationRequest>(agent)
                || SystemAPI.HasComponent<SpellStatsCalculationRequest>(summon.ValueRO.Owner))
                dirty.Add(agent);
        }
        if (dirty.Length == 0)
        {
            dirty.Dispose();
            return;
        }

        // Main-thread reads / writes of CoreStats, ActiveSpell and SpellStatUpgrade below. Stat-change frames only.
        state.CompleteDependency();

        var db = SystemAPI.GetSingleton<SpellsDatabase>().Blobs;
        ref var spells = ref db.Value.Spells;
        var ecb = SystemAPI.GetSingleton<EndSimulationEntityCommandBufferSystem.Singleton>().CreateCommandBuffer(state.WorldUnmanaged);
        var summonMods = new NativeList<SpellStatUpgrade>(Allocator.Temp);
        var affinityLookup = SystemAPI.GetBufferLookup<CharacterAffinity>(true);

        for (int d = 0; d < dirty.Length; d++)
        {
            Entity agent = dirty[d];
            var summon = SystemAPI.GetComponent<Summon>(agent);
            Entity owner = summon.Owner;
            if (!SystemAPI.Exists(owner) || !SystemAPI.HasComponent<CoreStats>(owner) || !SystemAPI.HasBuffer<ActiveSpell>(owner))
                continue;
            if (summon.SourceDatabaseIndex < 0 || summon.SourceDatabaseIndex >= spells.Length)
                continue;
            ref var summonSpellBlob = ref spells[summon.SourceDatabaseIndex];
            if (!summonSpellBlob.IsSummon)
                continue;

            // Owner's Summon spell (raw upgrades). Gone → SummonReconcileSystem removes the agent.
            var ownerSpells = SystemAPI.GetBuffer<ActiveSpell>(owner);
            ActiveSpell summonSpell = default;
            bool found = false;
            for (int i = 0; i < ownerSpells.Length; i++)
            {
                if (ownerSpells[i].DatabaseIndex != summon.SourceDatabaseIndex)
                    continue;
                summonSpell = ownerSpells[i];
                found = true;
                break;
            }
            if (!found)
                continue;

            var ownerCore = SystemAPI.GetComponent<CoreStats>(owner);
            SystemAPI.SetComponent(agent, SummonMath.ComposeAgentCoreStats(in summonSpellBlob.Summon.BaseStats,
                in summonSpellBlob.Summon.Ratios, in ownerCore));

            var agentSpells = SystemAPI.GetBuffer<ActiveSpell>(agent);
            for (int k = 0; k < agentSpells.Length; k++)
            {
                var attack = agentSpells[k];
                ref var attackBlob = ref spells[attack.DatabaseIndex];
                ProjectSummonUpgrades(ref attack, in summonSpell, attackBlob.BaseGrantedCapabilities,
                    SummonMath.InheritedOwnerCount(attackBlob.Bounces, ownerCore.Bounce),
                    SummonMath.InheritedOwnerCount(attackBlob.Pierces, ownerCore.Pierce));
                agentSpells[k] = attack;
            }

            // The owner's character affinity decides, against the Summon spell's tags, how much a run card gives this
            // agent (a +10 % card gives +15 % to a Structure turret of a Structure +50 % owner). Read before the agent
            // buffer changes.
            float ownerEfficiency = affinityLookup.TryGetBuffer(owner, out var ownerAffinity)
                ? AffinityMath.BestSpellEfficiency(ownerAffinity.AsNativeArray(), summonSpellBlob.Tag | summonSpell.AddedTags)
                : 0f;

            // Owner entries copied out first: Clear / Add on the agent's buffer bump the array-invalidation handle shared
            // by every SpellStatUpgrade buffer of the lookup, which would invalidate the owner's buffer mid-read.
            summonMods.Clear();
            if (SystemAPI.HasBuffer<SpellStatUpgrade>(owner))
            {
                var ownerMods = SystemAPI.GetBuffer<SpellStatUpgrade>(owner);
                // Nature of the agent's Summon spell (Summon is always set, re-derived at bake): a Summon-tagged entry
                // reaches every agent, a Structure one turrets only, a Pet one pets only. A Knockback-tagged entry never
                // passes, even when the Summon spell gained Knockback in AddedTags. All = player-wide, never for agents.
                ESpellTag summonNature = (summonSpellBlob.Tag | summonSpell.AddedTags) & NatureBits;
                for (int m = 0; m < ownerMods.Length; m++)
                {
                    var mod = ownerMods[m];
                    if ((mod.RequiredTags & summonNature) == 0 || mod.RequiredTags == ESpellTag.All
                        || mod.SpellStat == ESpellStat.Amount || mod.SpellStat == ESpellStat.Duration)
                        continue;
                    if (mod.Source == SpellStatUpgrade.SourceCard)
                        mod.Value = AffinityMath.ScaleSpellValue(mod.SpellStat, mod.Value, ownerEfficiency);
                    mod.Source = SpellStatUpgrade.SourceNone; // already scaled: the agent never scales it again
                    mod.RequiredTags = ESpellTag.All;
                    summonMods.Add(mod);
                }
            }
            var agentMods = SystemAPI.GetBuffer<SpellStatUpgrade>(agent);
            agentMods.Clear();
            agentMods.AddRange(summonMods.AsArray());

            if (!SystemAPI.HasComponent<SpellStatsCalculationRequest>(agent))
                ecb.AddComponent<SpellStatsCalculationRequest>(agent);
        }

        summonMods.Dispose();
        dirty.Dispose();
    }

    /// <summary>Raw upgrades of the owner's Summon spell → one attack ActiveSpell of the agent. Overwrites (the attack copy
    /// is never upgraded on its own). Excluded: LocalAmountBonus (number of agents) and LocalSpellDurationBonusMultiplier
    /// (time before relocation) — no double effect (spec §2, validated 2026-11-08). inheritedBounce / inheritedPierce = the
    /// owner's share (SummonMath.InheritedOwnerCount), added to the Summon spell's local bonus.</summary>
    internal static void ProjectSummonUpgrades(ref ActiveSpell attack, in ActiveSpell summonSpell, ESpellCapability attackBaseGranted,
        int inheritedBounce, int inheritedPierce)
    {
        attack.Level = summonSpell.Level;
        attack.LocalDamageBonusMultiplier = summonSpell.LocalDamageBonusMultiplier;
        attack.LocalSizeBonusMultiplier = summonSpell.LocalSizeBonusMultiplier;
        attack.LocalSpeedBonusMultiplier = summonSpell.LocalSpeedBonusMultiplier;
        attack.LocalCooldownReducBonusMultiplier = summonSpell.LocalCooldownReducBonusMultiplier;
        attack.LocalRangeBonusMultiplier = summonSpell.LocalRangeBonusMultiplier;
        attack.LocalTickRateBonusMultiplier = summonSpell.LocalTickRateBonusMultiplier;
        attack.LocalBounceRangeBonusMultiplier = summonSpell.LocalBounceRangeBonusMultiplier;
        attack.LocalBounceBonus = summonSpell.LocalBounceBonus + inheritedBounce;
        attack.LocalPierceBonus = summonSpell.LocalPierceBonus + inheritedPierce;
        attack.LocalExplosionSizeBonus = summonSpell.LocalExplosionSizeBonus;
        attack.LocalCritChanceBonusPercent = summonSpell.LocalCritChanceBonusPercent;
        attack.LocalCritDamageBonus = summonSpell.LocalCritDamageBonus;
        attack.LocalLifeStealChanceBonus = summonSpell.LocalLifeStealChanceBonus;
        attack.LocalBurnMagnitudeBonus = summonSpell.LocalBurnMagnitudeBonus;
        attack.LocalSlowMagnitudeBonus = summonSpell.LocalSlowMagnitudeBonus;
        attack.LocalSplitCount = summonSpell.LocalSplitCount;
        attack.LocalSplitDepth = summonSpell.LocalSplitDepth;
        attack.AddedTags = summonSpell.AddedTags & ~FormBits;
        attack.AddedEffects = summonSpell.AddedEffects;
        // Allow* of the attack spell still decide (SpellStatsCalculationSystem derives Bounce / Pierce / Explode from
        // its AllowedCapabilities; Split needs its emitter entry): an unallowed capability is simply ignored.
        attack.GrantedCapabilities = attackBaseGranted | summonSpell.GrantedCapabilities;
    }
}
