using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

[RequireComponent(typeof(DestructibleAuthoring))]
public class PlayerAuthoring : MonoBehaviour
{
    private GameUpgradesConfigSO _gameUpgradesConfig;

    [Header("Datas")] [Tooltip("The character's base stats and initial spells.")]
    public CharacterSO characterData;

    [Header("Movement Settings")]
    [Tooltip("If true, the player will be snapped perfectly on the ground following the terrain height.")]
    public bool UseSnappedMovement = true;

    [Header("Debug")] [Tooltip("If true, the player will be invincible.")]
    public bool IsInvincible = false;

    private void OnValidate()
    {
        if (_gameUpgradesConfig == null)
        {
#if UNITY_EDITOR
            string[] guids = UnityEditor.AssetDatabase.FindAssets("t:GameUpgradesConfigSO");

            if (guids.Length > 0)
            {
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]);
                _gameUpgradesConfig = UnityEditor.AssetDatabase.LoadAssetAtPath<GameUpgradesConfigSO>(path);

                if (!Application.isPlaying)
                {
                    UnityEditor.EditorUtility.SetDirty(this);
                }
            }
            else
            {
                Debug.LogWarning("[PlayerAuthoring] 'GlobalUpgradesConfigSO' not found in project!");
            }
#endif
        }
    }

    private class Baker : Baker<PlayerAuthoring>
    {
        public override void Bake(PlayerAuthoring authoring)
        {
            var entity = GetEntity(TransformUsageFlags.Dynamic);

            if (authoring.characterData == null)
            {
                Debug.LogError($"PlayerAuthoring on {authoring.name} is missing CharacterDataSO!", authoring);
                return;
            }

            if (authoring._gameUpgradesConfig == null)
            {
                Debug.LogError($"[PlayerAuthoring] '{authoring.name}' needs a reference to GameUpgradesConfigSO.",
                    authoring);
                return;
            }

            List<UpgradeSO> gameUpgradesList = authoring._gameUpgradesConfig.GetFlattenedUpgrades();
            DependsOn(authoring._gameUpgradesConfig);
            if (authoring._gameUpgradesConfig.GameStatUpgradesDatabase != null)
                DependsOn(authoring._gameUpgradesConfig.GameStatUpgradesDatabase);
            if (authoring._gameUpgradesConfig.CharacterSpellUpgradesDatabases != null)
                foreach (var database in authoring._gameUpgradesConfig.CharacterSpellUpgradesDatabases)
                    if (database != null)
                        DependsOn(database);

            // Resolved copy (parent chain applied, DependsOn on every link), destroyed at the end of Bake.
            using var resolved = DefinitionResolver.Resolve(authoring.characterData, this);
            var data = resolved.Value;
            var baseStats = data.coreStats;
            var initialSpells = data.InitialSpells;
            if (data.StatsUpgradesPool != null)
                DependsOn(data.StatsUpgradesPool);
            if (data.SpellUpgradesPool != null)
                DependsOn(data.SpellUpgradesPool);

            AddComponent(entity, new Player());
            AddComponent(entity, new Team { Value = ETeam.Player });
            AddComponent(entity, new InputData { Value = new float2(0, 0) });
            AddComponent(entity, new Health { Value = (int)baseStats.MaxHealth });
            AddComponent(entity, new HealthRegen { TickInterval = 1f });

            AddComponent(entity, new LinearMovement { Direction = float3.zero, Speed = baseStats.BaseMoveSpeed });
            if (authoring.UseSnappedMovement)
                AddComponent<HardSnappedMovement>(entity);

            AddBuffer<DamageBufferElement>(entity);
            // Heal channel: producers (life steal, regen, pickups, heal zones) append whole HP here;
            // HealthSystem's heal pass sums/clamps/writes once (see HealBufferElement).
            AddBuffer<HealBufferElement>(entity);

            // Life steal: rate-limiter state + per-frame proc queue (filled by the damage systems).
            AddComponent(entity, new LifeStealState());
            AddBuffer<LifeStealProcBufferElement>(entity);

            AddComponent(entity, new CoreStats
            {
                // Bases
                BaseArmor = baseStats.BaseArmor,
                BaseMoveSpeed = baseStats.BaseMoveSpeed,
                BasePickupRange = baseStats.BasePickupRange,

                MaxHealth = baseStats.MaxHealth,
                HealthRegen = baseStats.HealthRegen,
                Armor = baseStats.Armor,
                KnockbackResistance = baseStats.KnockbackResistance,
                MoveSpeed = baseStats.MoveSpeed,
                PickupRange = baseStats.PickupRange,

                Damage = baseStats.Damage,
                AttackSpeed = baseStats.AttackSpeed,
                SpellSize = baseStats.SpellSize,
                SpellSpeed = baseStats.SpellSpeed,
                SpellDuration = baseStats.SpellDuration,
                CastRange = baseStats.CastRange,

                Amount = baseStats.Amount,
                Pierce = baseStats.Pierce,
                Bounce = baseStats.Bounce,

                CritChance = baseStats.CritChance,
                CritDamage = baseStats.CritDamage,

                Luck = baseStats.Luck,

                LifeStealChance = baseStats.LifeStealChance,

                SummonPower = baseStats.SummonPower,

                DashCount = baseStats.DashCount,
                DashCooldown = baseStats.DashCooldown,
            });

            AddComponent<LiveStats>(entity);
            // Temporary stat buffs (§9.2). Producers append entries; CharacterStatBuffSystem ticks
            // Remaining and drops expired; the sum flows into LiveStats (tick) and SpellStatsCalc (on-demand).
            AddBuffer<CharacterStatBuff>(entity);

            // Character affinities: only on a character that lists at least one effective entry, so the archetype
            // of every other character is unchanged.
            if (data.Affinities != null && data.Affinities.Length > 0)
            {
                DynamicBuffer<CharacterAffinity> affinities = default;
                bool hasAffinities = false;
                foreach (var entry in data.Affinities)
                {
                    if (entry.Efficiency <= 0f)
                        continue;
                    if (!hasAffinities)
                    {
                        affinities = AddBuffer<CharacterAffinity>(entity);
                        hasAffinities = true;
                    }
                    affinities.Add(new CharacterAffinity
                    {
                        Tags = entry.Tags,
                        StatMask = entry.ToStatMask(),
                        Efficiency = entry.Efficiency,
                    });
                }
            }

            // Spells buffer
            AddBuffer<SpellStatUpgrade>(entity);

            // Spells
            AddBuffer<ActiveSpell>(entity);
            DynamicBuffer<SpellActivationRequest> spellActivationBuffer = AddBuffer<SpellActivationRequest>(entity);

            var baseSpellsBuffer = AddBuffer<BaseSpell>(entity);

            if (initialSpells != null)
            {
                foreach (var spellSO in initialSpells)
                {
                    if (spellSO != null)
                        DependsOn(spellSO);

                    // A Summon spell has no SpellPrefab (its agents come from SummonSO.AgentPrefab): accept it too.
                    // SpellActivationSystem turns the request into an ActiveSpell + SpellStatsCalculationRequest,
                    // which SummonReconcileSystem latches until the first Running frame.
                    if (spellSO == null || (spellSO.SpellPrefab == null && spellSO.Summon == null))
                        continue;

                    spellActivationBuffer.Add(new SpellActivationRequest { ID = spellSO.ID });

                    // todo remove if not used and destroy script
                    baseSpellsBuffer.Add(new BaseSpell { ID = spellSO.ID });
                }
            }

            // Upgrades Pool
            DynamicBuffer<StatsUpgradePoolBufferElement> statsUpgradebuffer =
                AddBuffer<StatsUpgradePoolBufferElement>(entity);
            if (data.StatsUpgradesPool != null)
            {
                foreach (var localUpgrade in data.StatsUpgradesPool.Upgrades)
                {
                    if (localUpgrade == null)
                        continue;
                    int globalIndex = gameUpgradesList.IndexOf(localUpgrade);
                    if (globalIndex != -1)
                        statsUpgradebuffer.Add(new StatsUpgradePoolBufferElement { DatabaseIndex = globalIndex });
                    else
                        Debug.LogWarning(
                            $"Upgrade '{localUpgrade.name}' is in CharacterData but NOT in the Global Database Authoring.",
                            authoring);
                }
            }

            var upgradeBuffer =
                AddBuffer<SpellsUpgradePoolBufferElement>(entity);
            if (data.SpellUpgradesPool != null)
            {
                foreach (var localUpgrade in data.SpellUpgradesPool.Upgrades)
                {
                    if (localUpgrade == null)
                        continue;
                    var globalIndex = gameUpgradesList.IndexOf(localUpgrade);
                    if (globalIndex != -1)
                        upgradeBuffer.Add(new SpellsUpgradePoolBufferElement { DatabaseIndex = globalIndex });
                    else
                        Debug.LogWarning(
                            $"Upgrade '{localUpgrade.name}' is in CharacterData but NOT in the Global Database.",
                            authoring);
                }
            }

            // Experience
            AddComponent(entity, new PlayerExperience
            {
                Experience = 0,
                Level = 1,
                NextLevelExperienceRequired = 500,
            });
            
            AddComponent(entity, new PlayerLevelUpRequest
            {
                PendingLevels = 0
            });
            
            // Player resources earned during a run.
            AddBuffer<ResourceBufferElement>(entity);

            // Invincibility
            if (authoring.IsInvincible)
            {
                AddComponent(entity, new Invincible());
                // SetComponentEnabled<Destructible>(entity, false);
            }

            // Global post-hit i-frames (always baked, disabled by default — enabled by CollisionSystem after any
            // resolved hit; separate from the debug-only Invincible tag above).
            AddComponent<GlobalIFrames>(entity);
            SetComponentEnabled<GlobalIFrames>(entity, false);
        }
    }
}