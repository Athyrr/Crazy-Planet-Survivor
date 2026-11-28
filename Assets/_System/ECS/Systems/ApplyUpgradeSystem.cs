using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

[UpdateInGroup(typeof(SimulationSystemGroup))]
[BurstCompile]
public partial struct ApplyUpgradeSystem : ISystem
{
    private EntityQuery _subSpellsSpawnerQuery;
    private EntityQuery _activeAurasQuery;

    private BufferLookup<ActiveSpell> _activeSpellsBufferLookup;
    private BufferLookup<SpellStatUpgrade> _spellStatUpgradesLookup;
    private ComponentLookup<DashEffect> _dashEffectLookup;
    private BufferLookup<CharacterAffinity> _affinityLookup;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<EndSimulationEntityCommandBufferSystem.Singleton>();
        state.RequireForUpdate<SpellsDatabase>();
        state.RequireForUpdate<AmuletsDatabase>();
        state.RequireForUpdate<Player>();
        state.RequireForUpdate<GameState>();
        state.RequireForUpdate<UpgradesDatabase>();
        // state.RequireForUpdate<ApplyUpgradeRequest>();

        _activeSpellsBufferLookup = SystemAPI.GetBufferLookup<ActiveSpell>(false);
        _spellStatUpgradesLookup = SystemAPI.GetBufferLookup<SpellStatUpgrade>(false);
        _dashEffectLookup = SystemAPI.GetComponentLookup<DashEffect>(false);
        _affinityLookup = SystemAPI.GetBufferLookup<CharacterAffinity>(true);
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        if (!SystemAPI.TryGetSingleton<GameState>(out var gameState))
            return;

        // if (gameState.State != EGameState.Running && gameState.State != EGameState.UpgradeSelection)
        //     return;

        var gameStateEntity = SystemAPI.GetSingletonEntity<GameState>();

        var ecbSingleton = SystemAPI.GetSingleton<EndSimulationEntityCommandBufferSystem.Singleton>();
        var ecbUpgrade = ecbSingleton.CreateCommandBuffer(state.WorldUnmanaged);
        var ecbAmulet = ecbSingleton.CreateCommandBuffer(state.WorldUnmanaged);
        var ecbMeta = ecbSingleton.CreateCommandBuffer(state.WorldUnmanaged);

        var upgradesDatabaseEntity = SystemAPI.GetSingletonEntity<UpgradesDatabase>();
        var upgradesDatabase = SystemAPI.GetComponent<UpgradesDatabase>(upgradesDatabaseEntity);
        var spellsDatabase = SystemAPI.GetSingleton<SpellsDatabase>();

        var amuletsDatabaseEntity = SystemAPI.GetSingletonEntity<AmuletsDatabase>();
        var amuletsDatabase = SystemAPI.GetComponent<AmuletsDatabase>(amuletsDatabaseEntity);

        _activeSpellsBufferLookup.Update(ref state);
        _spellStatUpgradesLookup.Update(ref state);
        _dashEffectLookup.Update(ref state);
        _affinityLookup.Update(ref state);

        var applyUpgradeJob = new ApplyUpgradeJob()
        {
            ECB = ecbUpgrade.AsParallelWriter(),

            GameStateEntity = gameStateEntity,

            UpgradesDatabaseRef = upgradesDatabase.Blobs,
            SpellsDatabaseRef = spellsDatabase.Blobs,

            ActiveSpellLookup = _activeSpellsBufferLookup,
            SpellStatUpgradeLookup = _spellStatUpgradesLookup,
            DashEffectLookup = _dashEffectLookup,
            AffinityLookup = _affinityLookup
        };
        var applyUpgradeJobHandle = applyUpgradeJob.ScheduleParallel(state.Dependency);

        var applyAmuletJob = new ApplyAmuletJob()
        {
            ECB = ecbAmulet.AsParallelWriter(),

            AmuletsDatabaseRef = amuletsDatabase.Blobs,
            SpellsDatabaseRef = spellsDatabase.Blobs,

            ActiveSpellLookup = _activeSpellsBufferLookup,
            SpellStatUpgradeLookup = _spellStatUpgradesLookup,
            DashEffectLookup = _dashEffectLookup
        };
        // Chained after the upgrade job: all three write CoreStats (RW) on the player, so they
        // must run sequentially, not from the same input dependency.
        var applyAmuletJobHandle = applyAmuletJob.ScheduleParallel(applyUpgradeJobHandle);

        var applyMetaJob = new ApplyMetaProgressionJob
        {
            ECB = ecbMeta.AsParallelWriter(),
        };
        var applyMetaJobHandle = applyMetaJob.ScheduleParallel(applyAmuletJobHandle);

        state.Dependency = applyMetaJobHandle;
    }

    [BurstCompile]
    private partial struct ApplyUpgradeJob : IJobEntity
    {
        public EntityCommandBuffer.ParallelWriter ECB;
        public Entity GameStateEntity;

        [ReadOnly] public BlobAssetReference<UpgradeBlobs> UpgradesDatabaseRef;
        [ReadOnly] public BlobAssetReference<SpellBlobs> SpellsDatabaseRef;

        [NativeDisableParallelForRestriction] public BufferLookup<ActiveSpell> ActiveSpellLookup;
        [NativeDisableParallelForRestriction] public BufferLookup<SpellStatUpgrade> SpellStatUpgradeLookup;
        [NativeDisableParallelForRestriction] public ComponentLookup<DashEffect> DashEffectLookup;
        [ReadOnly] public BufferLookup<CharacterAffinity> AffinityLookup;

        public void Execute(
            [ChunkIndexInQuery] int chunkIndex,
            Entity playerEntity,
            in ApplyUpgradeRequest request,
            ref CoreStats playerCoreStats,
            ref Health health)
        {
            ref var upgrade = ref UpgradesDatabaseRef.Value.Upgrades[request.DatabaseIndex];
            bool needSpellUpdate = false;

            // Character affinity (spec personnage-ingenieur §2): the gain of THIS run card is scaled once, here, for
            // stat cards and specific-spell cards; tagged cards are scaled per spell later (Source = SourceCard).
            bool hasAffinity = AffinityLookup.TryGetBuffer(playerEntity, out var affinityBuffer);

            // todo check for keeping StatModifer Buffer
            // PLAYER GLOBAL STAT UPGRADE: applies every bundled bonus/malus modifier.
            if (upgrade.UpgradeType == EUpgradeType.PlayerStat)
            {
                ref var statModifiers = ref upgrade.StatModifiers;
                for (int m = 0; m < statModifiers.Length; m++)
                {
                    ref var mod = ref statModifiers[m];
                    if (mod.CharacterStat == ECharacterStat.None)
                        continue;

                    float value = mod.Value;
                    if (hasAffinity)
                        value = AffinityMath.ScaleCharacterValue(mod.CharacterStat, value,
                            AffinityMath.BestStatEfficiency(affinityBuffer.AsNativeArray(), mod.CharacterStat));

                    ApplyPlayerStatUpgrade(ref playerCoreStats, ref health, mod.CharacterStat, value,
                        ref needSpellUpdate, playerEntity, DashEffectLookup);
                }
            }

            // SPECIFIC SPELL UPGRADE (SpellID set): stat / tags / effects / capabilities on that spell.
            else if (upgrade.UpgradeType == EUpgradeType.UpgradeSpell && upgrade.SpellID != ESpellID.None)
            {
                if (ActiveSpellLookup.TryGetBuffer(playerEntity, out var spells))
                {
                    var newTags = upgrade.SpellTags != ESpellTag.None ? upgrade.SpellTags : ESpellTag.None;

                    // Find spell from database
                    ref var allSpells = ref SpellsDatabaseRef.Value.Spells;
                    for (int i = 0; i < spells.Length; i++)
                    {
                        var spell = spells[i];
                        if (allSpells[spell.DatabaseIndex].ID == upgrade.SpellID)
                        {
                            float value = upgrade.Value;
                            if (hasAffinity)
                                value = AffinityMath.ScaleSpellValue(upgrade.SpellStat, value,
                                    AffinityMath.BestSpellEfficiency(affinityBuffer.AsNativeArray(),
                                        allSpells[spell.DatabaseIndex].Tag | spell.AddedTags));

                            // Modify spell (only the value is scaled: granted effects / capabilities are not)
                            ApplySpellUpgrade(ref spell, upgrade.SpellStat, value, newTags, ref upgrade.GrantedEffects);
                            spell.GrantedCapabilities |= upgrade.GrantCapabilities;

                            // Level up
                            spell.Level++;

                            // Save to buffer
                            spells[i] = spell;

                            // Set spell as dirty
                            needSpellUpdate = true;
                            break;
                        }
                    }
                }
            }

            // UNLOCK NEW SPELL (Send SpellActivationRequest)
            else if (upgrade.UpgradeType == EUpgradeType.UnlockSpell)
            {
                ECB.AppendToBuffer<SpellActivationRequest>(chunkIndex, playerEntity, new SpellActivationRequest()
                {
                    ID = upgrade.SpellID
                });
            }

            // TAGGED SPELLS UPGRADE (SpellID None): every spell carrying the tags, through the SpellStatUpgrade buffer.
            else if (upgrade.UpgradeType == EUpgradeType.UpgradeSpell && upgrade.SpellTags != ESpellTag.None)
            {
                if (SpellStatUpgradeLookup.TryGetBuffer(playerEntity, out var spellStatUpgrades))
                {
                    spellStatUpgrades.Add(new SpellStatUpgrade
                    {
                        RequiredTags = upgrade.SpellTags,
                        SpellStat = upgrade.SpellStat,
                        Value = upgrade.Value,
                        Source = SpellStatUpgrade.SourceCard,
                    });
                    needSpellUpdate = true;
                }
            }

            // if modifing spells -> send request for SpellStatsUpdateSystem
            if (needSpellUpdate)
            {
                ECB.AddComponent<SpellStatsCalculationRequest>(chunkIndex, playerEntity);
            }

            // Remove request from player
            ECB.RemoveComponent<ApplyUpgradeRequest>(chunkIndex, playerEntity);

            // Clear upgrades selection buffer (UI pick). A console give_upgrade (KeepSelection) leaves the open choices on screen.
            if (!request.KeepSelection)
                ECB.SetBuffer<UpgradeSelectionBufferElement>(chunkIndex, GameStateEntity);
        }
    }

    [BurstCompile]
    private partial struct ApplyAmuletJob : IJobEntity
    {
        public EntityCommandBuffer.ParallelWriter ECB;

        [ReadOnly] public BlobAssetReference<AmuletBlobs> AmuletsDatabaseRef;
        [ReadOnly] public BlobAssetReference<SpellBlobs> SpellsDatabaseRef;

        [NativeDisableParallelForRestriction] public BufferLookup<ActiveSpell> ActiveSpellLookup;
        [NativeDisableParallelForRestriction] public BufferLookup<SpellStatUpgrade> SpellStatUpgradeLookup;
        [NativeDisableParallelForRestriction] public ComponentLookup<DashEffect> DashEffectLookup;

        private void Execute([ChunkIndexInQuery] int chunkIndex, Entity playerEntity, in ApplyAmuletRequest request,
            ref CoreStats playerCoreStats, ref Health health)
        {
            // Remove request from player
            ECB.RemoveComponent<ApplyAmuletRequest>(chunkIndex, playerEntity);

            ref var amulet = ref AmuletsDatabaseRef.Value.Amulets[request.DatabaseIndex];
            bool needSpellUpdate = false;

            for (int i = 0; i < amulet.Modifiers.Length; i++)
            {
                var mod = amulet.Modifiers[i];

                // Player Stat Upgrade
                if (mod.UpgradeType == EUpgradeType.PlayerStat)
                {
                    ApplyPlayerStatUpgrade(ref playerCoreStats, ref health, mod.CharacterStat, mod.Value,
                        ref needSpellUpdate, playerEntity, DashEffectLookup);
                }

                // Specific Spell Upgrade
                else if (mod.UpgradeType == EUpgradeType.UpgradeSpell && mod.SpellID != ESpellID.None)
                {
                    if (ActiveSpellLookup.TryGetBuffer(playerEntity, out var spells))
                    {
                        var newTags = mod.SpellTags != ESpellTag.None ? mod.SpellTags : ESpellTag.None;
                        ref var allSpells = ref SpellsDatabaseRef.Value.Spells;

                        for (int j = 0; j < spells.Length; j++)
                        {
                            var spell = spells[j];
                            if (allSpells[spell.DatabaseIndex].ID == mod.SpellID)
                            {
                                ApplySpellUpgrade(ref spell, mod.SpellStat, mod.Value, newTags);
                                spells[j] = spell;
                                needSpellUpdate = true;
                                break;
                            }
                        }
                    }
                }

                // Tagged spells
                else if (mod.UpgradeType == EUpgradeType.UpgradeSpell && mod.SpellTags != ESpellTag.None &&
                         mod.SpellID == ESpellID.None)
                {
                    if (SpellStatUpgradeLookup.TryGetBuffer(playerEntity, out var spellStatUpgrades))
                    {
                        spellStatUpgrades.Add(new SpellStatUpgrade
                        {
                            RequiredTags = mod.SpellTags,
                            SpellStat = mod.SpellStat,
                            Value = mod.Value
                        });
                        needSpellUpdate = true;
                    }
                }
            }

            if (needSpellUpdate)
            {
                ECB.AddComponent<SpellStatsCalculationRequest>(chunkIndex, playerEntity);
            }
        }
    }

    [BurstCompile]
    private partial struct ApplyMetaProgressionJob : IJobEntity
    {
        public EntityCommandBuffer.ParallelWriter ECB;

        private void Execute([ChunkIndexInQuery] int chunkIndex, Entity playerEntity,
            in ApplyMetaProgressionRequest request,
            ref CoreStats playerCoreStats)
        {
            // Remove request from player
            ECB.RemoveComponent<ApplyMetaProgressionRequest>(chunkIndex, playerEntity);

            // Survival
            if (request.MaxHealthBonus != 0f)
                playerCoreStats.MaxHealth += request.MaxHealthBonus;

            // Movement
            if (request.MoveSpeedBonus != 0f)
                playerCoreStats.MoveSpeed += request.MoveSpeedBonus;
            if (request.PickupRangeBonus != 0f)
                playerCoreStats.PickupRange += request.PickupRangeBonus;

            // Offensive
            if (request.DamageBonus != 0f) playerCoreStats.Damage += request.DamageBonus;
            if (request.AttackSpeedBonus != 0f) playerCoreStats.AttackSpeed += request.AttackSpeedBonus;
            if (request.SpellSizeBonus != 0f) playerCoreStats.SpellSize += request.SpellSizeBonus;
            if (request.SpellSpeedBonus != 0f) playerCoreStats.SpellSpeed += request.SpellSpeedBonus;
            if (request.SpellDurationBonus != 0f) playerCoreStats.SpellDuration += request.SpellDurationBonus;
            if (request.CastRangeBonus != 0f) playerCoreStats.CastRange += request.CastRangeBonus;

            // Flat
            if (request.AmountBonus != 0) playerCoreStats.Amount += request.AmountBonus;
            if (request.PierceBonus != 0) playerCoreStats.Pierce += request.PierceBonus;
            if (request.BounceBonus != 0) playerCoreStats.Bounce += request.BounceBonus;

            // Critical
            if (request.CritChanceBonus != 0f) playerCoreStats.CritChance += request.CritChanceBonus;
            if (request.CritDamageBonus != 0f) playerCoreStats.CritDamage += request.CritDamageBonus;

            // Misc
            if (request.LuckBonus != 0f) playerCoreStats.Luck += request.LuckBonus;
            if (request.HealthRegenBonus != 0f) playerCoreStats.HealthRegen += request.HealthRegenBonus;
        }
    }

    private static void ApplyPlayerStatUpgrade(ref CoreStats playerCoreStats, ref Health health, ECharacterStat stat,
        float value, ref bool needSpellUpdate, Entity playerEntity, ComponentLookup<DashEffect> dashEffectLookup)
    {
        switch (stat)
        {
            case ECharacterStat.MaxHealth:
                playerCoreStats.MaxHealth += value;
                break;
            case ECharacterStat.Armor:
                playerCoreStats.Armor += value;
                break;
            // Path wired so a knockback-resistance upgrade would apply out of the box; no such
            // CharacterStatUpgradeSO exists yet by design. Clamped to 1 (full immunity) so stacking can't overshoot.
            case ECharacterStat.KnockbackResistance:
                playerCoreStats.KnockbackResistance = math.min(1f, playerCoreStats.KnockbackResistance + value);
                break;
            case ECharacterStat.Speed:
                playerCoreStats.MoveSpeed += value;
                needSpellUpdate = true; // Follow Summons inherit MoveSpeed (SummonStatsSystem runs on this request)
                break;
            case ECharacterStat.CollectRange:
                playerCoreStats.PickupRange += value;
                break;
            case ECharacterStat.Damage:
                playerCoreStats.Damage += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.AttackSpeed:
                playerCoreStats.AttackSpeed += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.SizeMultiplier:
                playerCoreStats.SpellSize += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.BounceCount:
                playerCoreStats.Bounce += (int)value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.PierceCount:
                playerCoreStats.Pierce += (int)value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.CritChance:
                playerCoreStats.CritChance += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.CritDamage:
                playerCoreStats.CritDamage += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.SpellSpeed:
                playerCoreStats.SpellSpeed += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.SpellDuration:
                playerCoreStats.SpellDuration += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.CastRange:
                playerCoreStats.CastRange += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.Amount:
                playerCoreStats.Amount += (int)value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.HealthRegen:
                playerCoreStats.HealthRegen += value;
                break;
            case ECharacterStat.Luck:
                playerCoreStats.Luck += value;
                break;
            case ECharacterStat.LifeStealChance:
                playerCoreStats.LifeStealChance += value;
                needSpellUpdate = true;
                break;

            case ECharacterStat.DashCount:
                playerCoreStats.DashCount += (int)value;
                break;
            case ECharacterStat.DashCooldown:
                playerCoreStats.DashCooldown = math.max(0.1f, playerCoreStats.DashCooldown + value);
                break;

            // One-shot flags/stackable amounts applied onto the dasher's DashEffect. DashEffect is
            // only present on entities that can dash (see DashAuthoring), so guard with TryGetComponent
            // the same way UpgradeSelectionSystem.IsDashUpgradeEligible does when gating these.
            case ECharacterStat.DashKnockback:
                if (dashEffectLookup.TryGetComponent(playerEntity, out var dashEffectKnockback))
                {
                    dashEffectKnockback.Knockback = true;
                    dashEffectLookup[playerEntity] = dashEffectKnockback;
                }
                break;
            case ECharacterStat.DashReflect:
                if (dashEffectLookup.TryGetComponent(playerEntity, out var dashEffectReflect))
                {
                    dashEffectReflect.Reflect = true;
                    dashEffectLookup[playerEntity] = dashEffectReflect;
                }
                break;
            case ECharacterStat.DashKnockbackForce:
                if (dashEffectLookup.TryGetComponent(playerEntity, out var dashEffectKnockbackForce))
                {
                    dashEffectKnockbackForce.KnockbackForce += value;
                    dashEffectLookup[playerEntity] = dashEffectKnockbackForce;
                }
                break;
            // DashKnockbackChain maps to DashEffect.KnockbackChainDamage (there is no field literally
            // named "KnockbackChain" on DashEffect).
            case ECharacterStat.DashKnockbackChain:
                if (dashEffectLookup.TryGetComponent(playerEntity, out var dashEffectKnockbackChain))
                {
                    dashEffectKnockbackChain.KnockbackChainDamage += value;
                    dashEffectLookup[playerEntity] = dashEffectKnockbackChain;
                }
                break;
            // DashReflectDamage maps to DashEffect.ReflectDamageMultiplier (there is no field literally
            // named "ReflectDamage" on DashEffect).
            case ECharacterStat.DashReflectDamage:
                if (dashEffectLookup.TryGetComponent(playerEntity, out var dashEffectReflectDamage))
                {
                    dashEffectReflectDamage.ReflectDamageMultiplier += value;
                    dashEffectLookup[playerEntity] = dashEffectReflectDamage;
                }
                break;

            case ECharacterStat.BurnDamage:
                playerCoreStats.GlobalBurnDamageMultiplier += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.BurnDuration:
                playerCoreStats.GlobalBurnDurationMultiplier += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.SlowStrength:
                playerCoreStats.GlobalSlowStrengthMultiplier += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.SlowDuration:
                playerCoreStats.GlobalSlowDurationMultiplier += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.StunDuration:
                playerCoreStats.GlobalStunDurationMultiplier += value;
                needSpellUpdate = true;
                break;
            case ECharacterStat.BurnCanCrit:
                playerCoreStats.BurnCanCrit += value;
                break;
            case ECharacterStat.BurnCanLifeSteal:
                playerCoreStats.BurnCanLifeSteal += value;
                break;
            case ECharacterStat.ExplosionCanLifeSteal:
                playerCoreStats.ExplosionCanLifeSteal += value;
                break;
            case ECharacterStat.SummonPower:
                playerCoreStats.SummonPower += value;
                needSpellUpdate = true; // recomputes the Summons' damage (SummonStatsSystem)
                break;

            // todo other character stats (ex SpellSize, SpellSpeed, Duration...)
        }
    }

    /// <summary>Overload for call sites with no GrantedEffects source (amulet modifiers today) — stat/tag
    /// application only, no effect-dedup pass.</summary>
    private static void ApplySpellUpgrade(ref ActiveSpell spell, ESpellStat stat, float value, ESpellTag newTags)
    {
        ApplySpellStatAndTags(ref spell, stat, value, newTags);
    }

    private static void ApplySpellUpgrade(ref ActiveSpell spell, ESpellStat stat, float value, ESpellTag newTags,
        ref BlobArray<EffectSpec> grantedEffects)
    {
        ApplySpellStatAndTags(ref spell, stat, value, newTags);

        // Dedup by EffectType.
        for (int g = 0; g < grantedEffects.Length; g++)
        {
            var type = grantedEffects[g].Type;
            bool alreadyPresent = false;
            for (int j = 0; j < spell.AddedEffects.Length; j++)
            {
                if (spell.AddedEffects[j].Type == type) { alreadyPresent = true; break; }
            }
            if (!alreadyPresent)
                spell.AddedEffects.Add(grantedEffects[g]);
        }
    }

    private static void ApplySpellStatAndTags(ref ActiveSpell spell, ESpellStat stat, float value, ESpellTag newTags)
    {
        // upgrade.Value is a DELTA (e.g., 0.1 for +10%).
        // All modifiers are additive: same rule as tagged upgrades and amulets in SpellStatsCalculationSystem.
        switch (stat)
        {
            case ESpellStat.Damage:
                spell.LocalDamageBonusMultiplier += value;
                break;

            case ESpellStat.CooldownReduction:
                spell.LocalCooldownReducBonusMultiplier += value;
                break;

            case ESpellStat.Speed:
                spell.LocalSpeedBonusMultiplier += value;
                break;

            case ESpellStat.Range:
                spell.LocalRangeBonusMultiplier += value;
                break;

            case ESpellStat.Duration:
                spell.LocalSpellDurationBonusMultiplier += value;
                break;

            case ESpellStat.Amount:
                spell.LocalAmountBonus += (int)value;
                break;

            case ESpellStat.TickRate:
                spell.LocalTickRateBonusMultiplier += value;
                break;

            case ESpellStat.BounceCount:
                spell.LocalBounceBonus += (int)value;
                break;

            case ESpellStat.PierceCount:
                spell.LocalPierceBonus += (int)value;
                break;

            case ESpellStat.CritChance:
                spell.LocalCritChanceBonusPercent += value;
                break;

            case ESpellStat.CritDamage:
                spell.LocalCritDamageBonus += value;
                break;

            case ESpellStat.Size:
                spell.LocalSizeBonusMultiplier += value;
                break;

            case ESpellStat.SplitCount:
                spell.LocalSplitCount += (int)value;
                break;

            case ESpellStat.SplitDepth:
                spell.LocalSplitDepth += (int)value;
                break;

            case ESpellStat.ExplosionSize:
                spell.LocalExplosionSizeBonus += value;
                break;

            case ESpellStat.LifeStealChance:
                spell.LocalLifeStealChanceBonus += value;
                break;

            case ESpellStat.BurnMagnitude:
                spell.LocalBurnMagnitudeBonus += value;
                break;

            case ESpellStat.SlowMagnitude:
                spell.LocalSlowMagnitudeBonus += value;
                break;

            case ESpellStat.AttackRate:
                spell.LocalCooldownReducBonusMultiplier += value;
                spell.LocalTickRateBonusMultiplier += value;
                break;
        }

        // Add new tags
        if (newTags != ESpellTag.None)
        {
            spell.AddedTags |= newTags;
        }
    }
}