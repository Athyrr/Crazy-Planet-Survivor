using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Transforms;

/// <summary>
/// Follow mobility (pets), in two chained jobs:
///   • PackPlanJob (IJob, single-threaded, ordered): snapshot of every agent sorted by (Owner, DbIndex, Slot); per owner,
///     each Follow pet gets its smoothed pack heading, its own place in the arc behind the owner (by Slot only) plus its
///     own drift, its leash state, its teleport destination and its movement target (rule of its SummonSO.Targeting);
///   • FollowJob (IJobEntity, parallel): applies its order — teleport, or steering toward the target (combat, own speed)
///     or the place (formation, catch-up up to FormationCatchUpMultiplier × the owner's speed), plus the soft repulsion
///     from the owner's other pets, its turrets and the owner itself, through RampVelocity on its own budget, and a hard
///     positional separation from the owner's other pets (half the overlap each), then an eased turn toward its facing.
/// Every input of FollowJob is a snapshot: the result does not depend on thread order. Reads the owner's LocalToWorld
/// (last frame's, no alias with the LocalTransform it writes). Runs before EmitterAnchorSystem so BeamAimSystem /
/// attached emitters see the pet's new position.
/// </summary>
[UpdateInGroup(typeof(SimulationSystemGroup))]
[UpdateAfter(typeof(ActiveEffectsSystem))]
[UpdateBefore(typeof(EmitterAnchorSystem))]
[UpdateBefore(typeof(TransformSystemGroup))]
[BurstCompile]
public partial struct SummonMovementSystem : ISystem
{
    // Approach the target to ~80 % of the spell's range; return until ~50 % of the leash radius.
    private const float ApproachRangeFraction = 0.8f;
    private const float LeashReturnFraction = 0.5f;
    // Same default as the enemies (FlowFieldMovementSystem): below this speed, face the rest direction.
    private const float FacingSpeedThreshold = 0.5f;
    // Proportional arrival on the drifting place: full speed beyond this distance (u). Creature-sized, not planet-sized.
    private const float ArrivalSlowRadius = 2f;
    // Spread rule: candidate targets within LeashRadius × this fraction of the OWNER, not of the pet, so the spread
    // never feeds a combat ↔ leash back-and-forth.
    private const float SpreadCandidateFraction = 0.8f;
    // Spread hysteresis: last frame's target stays reachable up to LeashRadius × this fraction of the owner, so a target
    // hovering at the candidate radius never toggles the pet between it and its place.
    private const float SpreadKeepFraction = 0.9f;
    // Turn easing (s): each frame turns by the remaining angle × (1 − exp(−dt/τ)), capped at MaxTurnRateDeg × dt.
    private const float TurnSmoothingTime = 0.12f;
    // Turn floor (°/s): the eased angle is measured on the sphere's normal, the turn aims at the terrain's; this keeps a
    // budget for the slope tilt once the yaw has converged.
    private const float TurnMinRateDeg = 90f;
    // Teleport: candidate places of a pet's group = slots 0 .. max Slot of the group + this many.
    private const int TeleportSparePlaces = 4;
    // Hard separation between pets aims this far beyond RepulsionRadiusPet (u), so the ground snap and the residual
    // closing-in of one frame never leave a pair just inside the radius.
    private const float PetSeparationSkin = 0.05f;
    // The desired velocity loses its approach toward a pet within separation + this band (u): parked at the separation,
    // where the soft repulsion is already zero, the ramp would otherwise re-accelerate the pair into contact each frame.
    private const float PetApproachBand = 0.3f;

    private ComponentLookup<LocalToWorld> _ltwLookup;
    private ComponentLookup<LocalTransform> _transformLookup;
    private ComponentLookup<Summon> _summonLookup;
    private ComponentLookup<SummonFollow> _followLookup;
    private ComponentLookup<LiveStats> _liveLookup;
    private ComponentLookup<Team> _teamLookup;
    private ComponentLookup<DestroyEntityFlag> _destroyLookup;
    private BufferLookup<ActiveSpell> _spellsLookup;
    private EntityQuery _agentQuery;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<Summon>();
        state.RequireForUpdate<PlanetData>();
        state.RequireForUpdate<SpellsDatabase>();
        state.RequireForUpdate<PhysicsWorldSingleton>();
        _ltwLookup = state.GetComponentLookup<LocalToWorld>(true);
        _transformLookup = state.GetComponentLookup<LocalTransform>(true);
        _summonLookup = state.GetComponentLookup<Summon>(true);
        _followLookup = state.GetComponentLookup<SummonFollow>(true);
        _liveLookup = state.GetComponentLookup<LiveStats>(true);
        _teamLookup = state.GetComponentLookup<Team>(true);
        _destroyLookup = state.GetComponentLookup<DestroyEntityFlag>(true);
        _spellsLookup = state.GetBufferLookup<ActiveSpell>(true);
        _agentQuery = SystemAPI.QueryBuilder().WithAll<Summon, LocalToWorld>().Build();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        if (!SystemAPI.TryGetSingleton<GameState>(out var gameState) || gameState.State != EGameState.Running)
            return;

        _ltwLookup.Update(ref state);
        _transformLookup.Update(ref state);
        _summonLookup.Update(ref state);
        _followLookup.Update(ref state);
        _liveLookup.Update(ref state);
        _teamLookup.Update(ref state);
        _destroyLookup.Update(ref state);
        _spellsLookup.Update(ref state);
        var planet = SystemAPI.GetSingleton<PlanetData>();
        var collisionWorld = SystemAPI.GetSingleton<PhysicsWorldSingleton>().CollisionWorld;
        var spellDb = SystemAPI.GetSingleton<SpellsDatabase>().Blobs;

        // Every agent (any owner, any mobility): turrets are repulsion neighbours and teleport occupants.
        var agents = _agentQuery.ToEntityListAsync(state.WorldUpdateAllocator, state.Dependency, out JobHandle agentsHandle);
        var members = new NativeList<PackMember>(16, state.WorldUpdateAllocator);
        var orders = new NativeHashMap<Entity, PackOrder>(16, state.WorldUpdateAllocator);

        JobHandle plan = new PackPlanJob
        {
            DeltaTime = SystemAPI.Time.DeltaTime,
            Time = (float)SystemAPI.Time.ElapsedTime,
            PlanetCenter = planet.Center,
            CollisionWorld = collisionWorld,
            SpellDb = spellDb,
            Agents = agents,
            SummonLookup = _summonLookup,
            TransformLookup = _transformLookup,
            LtwLookup = _ltwLookup,
            FollowLookup = _followLookup,
            LiveLookup = _liveLookup,
            TeamLookup = _teamLookup,
            DestroyLookup = _destroyLookup,
            SpellsLookup = _spellsLookup,
            Members = members,
            Orders = orders,
        }.Schedule(agentsHandle);

        state.Dependency = new FollowJob
        {
            DeltaTime = SystemAPI.Time.DeltaTime,
            PlanetCenter = planet.Center,
            CollisionWorld = collisionWorld,
            SpellDb = spellDb,
            Members = members.AsDeferredJobArray(),
            Orders = orders,
        }.ScheduleParallel(plan);
    }

    /// <summary>One agent of the frame snapshot (positions from LocalTransform: a pet born this frame has a prefab
    /// LocalToWorld until TransformSystemGroup runs).</summary>
    private struct PackMember
    {
        public Entity Entity;
        public Entity Owner;
        public int DbIndex;
        public int Slot;
        public ESummonMobility Mobility;
        public float3 Position;
    }

    private struct PackMemberOrder : System.Collections.Generic.IComparer<PackMember>
    {
        public int Compare(PackMember a, PackMember b)
        {
            int c = a.Owner.CompareTo(b.Owner);
            if (c != 0) return c;
            c = a.DbIndex.CompareTo(b.DbIndex);
            if (c != 0) return c;
            c = a.Slot.CompareTo(b.Slot);
            return c != 0 ? c : a.Entity.CompareTo(b.Entity);
        }
    }

    /// <summary>What PackPlanJob decided for one Follow pet this frame.</summary>
    private struct PackOrder
    {
        public float3 OwnerPos;
        public float3 OwnerNormal;
        public float OwnerSpeed;
        public float3 Heading;
        public float3 PlacePos;     // own pack place + own drift, on the owner's sphere
        public bool Returning;
        public bool Teleport;
        public float3 TeleportPos;
        public bool HasTarget;
        public Entity Target;
        public float3 TargetPos;
        public float StopDistance;
        public int GroupStart;      // the owner's range in the sorted snapshot
        public int GroupEnd;
    }

    [BurstCompile]
    private struct PackPlanJob : IJob
    {
        public float DeltaTime;
        public float Time;
        public float3 PlanetCenter;
        [ReadOnly] public CollisionWorld CollisionWorld;
        [ReadOnly] public BlobAssetReference<SpellBlobs> SpellDb;
        [ReadOnly] public NativeList<Entity> Agents;
        [ReadOnly] public ComponentLookup<Summon> SummonLookup;
        [ReadOnly] public ComponentLookup<LocalTransform> TransformLookup;
        [ReadOnly] public ComponentLookup<LocalToWorld> LtwLookup;
        [ReadOnly] public ComponentLookup<SummonFollow> FollowLookup;
        [ReadOnly] public ComponentLookup<LiveStats> LiveLookup;
        [ReadOnly] public ComponentLookup<Team> TeamLookup;
        [ReadOnly] public ComponentLookup<DestroyEntityFlag> DestroyLookup;
        [ReadOnly] public BufferLookup<ActiveSpell> SpellsLookup;
        public NativeList<PackMember> Members;
        public NativeHashMap<Entity, PackOrder> Orders;

        public void Execute()
        {
            ref var db = ref SpellDb.Value.Spells;
            for (int i = 0; i < Agents.Length; i++)
            {
                Entity e = Agents[i];
                if (!SummonLookup.TryGetComponent(e, out var s) || !TransformLookup.TryGetComponent(e, out var t))
                    continue;
                if (s.SourceDatabaseIndex < 0 || s.SourceDatabaseIndex >= db.Length || !db[s.SourceDatabaseIndex].IsSummon)
                    continue;
                Members.Add(new PackMember
                {
                    Entity = e, Owner = s.Owner, DbIndex = s.SourceDatabaseIndex, Slot = s.Slot,
                    Mobility = db[s.SourceDatabaseIndex].Summon.Mobility, Position = t.Position,
                });
            }
            Members.Sort(new PackMemberOrder());

            for (int start = 0; start < Members.Length;)
            {
                int end = start + 1;
                while (end < Members.Length && Members[end].Owner == Members[start].Owner)
                    end++;
                if (LtwLookup.TryGetComponent(Members[start].Owner, out var ownerLtw))
                {
                    PlanFormation(start, end, in ownerLtw);
                    PlanTeleports(start, end);
                    PlanTargets(start, end);
                }
                start = end;
            }
        }

        /// <summary>Heading, own place + drift and leash of each Follow pet of one owner.</summary>
        private void PlanFormation(int start, int end, in LocalToWorld ownerLtw)
        {
            ref var db = ref SpellDb.Value.Spells;
            float3 ownerPos = ownerLtw.Position;
            float3 nOwner = math.normalizesafe(ownerPos - PlanetCenter, new float3(0f, 1f, 0f));
            float ownerSpeed = LiveLookup.TryGetComponent(Members[start].Owner, out var ownerLive) ? ownerLive.MoveSpeed : 0f;
            for (int i = start; i < end; i++)
            {
                var m = Members[i];
                if (m.Mobility != ESummonMobility.Follow || !FollowLookup.TryGetComponent(m.Entity, out var follow))
                    continue;
                ref var sb = ref db[m.DbIndex].Summon;
                float3 heading = SummonMath.SmoothHeading(follow.Heading, ownerLtw.Forward, nOwner, sb.HeadingSmoothingTime, DeltaTime);
                float3 placeOffset = SummonMath.PackPlaceOffset(m.Slot, nOwner, heading, sb.ArcRadius, sb.SlotSpacing, sb.RowDistance);
                float3 radial = math.normalizesafe(placeOffset, -heading);
                float3 drift = SummonMath.DriftOffset(m.Slot, m.DbIndex, Time, radial, math.cross(nOwner, radial),
                    sb.DriftAmplitude, sb.DriftFrequency);
                float distanceToOwner = SummonMath.ArcDistance(m.Position, ownerPos, PlanetCenter);
                Orders[m.Entity] = new PackOrder
                {
                    OwnerPos = ownerPos,
                    OwnerNormal = nOwner,
                    OwnerSpeed = ownerSpeed,
                    Heading = heading,
                    PlacePos = SummonMath.OnOwnerSphere(ownerPos, PlanetCenter, placeOffset + drift),
                    Returning = SummonMath.UpdateLeash(follow.Returning, distanceToOwner, sb.LeashRadius, LeashReturnFraction),
                    Target = Entity.Null,
                    GroupStart = start,
                    GroupEnd = end,
                };
            }
        }

        /// <summary>Leash teleports of one owner, sequential in (DbIndex, Slot) order: own pack place, or the free place
        /// nearest to it (no other live agent of the owner within RepulsionRadiusPet). Each destination is written back
        /// into the snapshot before the next pet is handled, so two teleports of the same frame never land on the same
        /// place (hence never on the same angle).</summary>
        private void PlanTeleports(int start, int end)
        {
            ref var db = ref SpellDb.Value.Spells;
            var places = new NativeList<float3>(16, Allocator.Temp);
            var occupants = new NativeList<float3>(16, Allocator.Temp);
            for (int i = start; i < end; i++)
            {
                var m = Members[i];
                if (m.Mobility != ESummonMobility.Follow || !Orders.TryGetValue(m.Entity, out var order))
                    continue;
                ref var sb = ref db[m.DbIndex].Summon;
                float distanceToOwner = SummonMath.ArcDistance(m.Position, order.OwnerPos, PlanetCenter);
                if (!SummonMath.ShouldTeleport(distanceToOwner, sb.LeashRadius, sb.TeleportDistanceFactor))
                    continue;

                int maxSlot = m.Slot;
                for (int j = start; j < end; j++)
                    if (Members[j].DbIndex == m.DbIndex)
                        maxSlot = math.max(maxSlot, Members[j].Slot);
                places.Clear();
                for (int s = 0; s <= maxSlot + TeleportSparePlaces; s++)
                    places.Add(SummonMath.OnOwnerSphere(order.OwnerPos, PlanetCenter, SummonMath.PackPlaceOffset(s,
                        order.OwnerNormal, order.Heading, sb.ArcRadius, sb.SlotSpacing, sb.RowDistance)));
                occupants.Clear();
                for (int j = start; j < end; j++)
                {
                    if (j == i)
                        continue;
                    Entity other = Members[j].Entity;
                    if (DestroyLookup.HasComponent(other) && DestroyLookup.IsComponentEnabled(other))
                        continue; // dying this frame: its place is free
                    occupants.Add(Members[j].Position);
                }
                int place = SummonMath.FreePlaceIndex(places.AsArray(), m.Slot, occupants.AsArray(), sb.RepulsionRadiusPet);

                order.Teleport = true;
                order.TeleportPos = places[place];
                order.Returning = false;
                Orders[m.Entity] = order;
                m.Position = places[place];
                Members[i] = m;
            }
            places.Dispose();
            occupants.Dispose();
        }

        /// <summary>Movement target of each Follow pet, by the rule of its SummonSO: the extension point. A rule only
        /// yields a target and an approach distance; formation, repulsion and teleport stay common. Returning or
        /// teleporting pets get none: they head for their place.</summary>
        private void PlanTargets(int start, int end)
        {
            ref var db = ref SpellDb.Value.Spells;
            var spreadPets = new NativeList<int>(end - start, Allocator.Temp);
            for (int i = start; i < end; i++)
            {
                var m = Members[i];
                if (m.Mobility != ESummonMobility.Follow || !Orders.TryGetValue(m.Entity, out var order)
                    || order.Returning || order.Teleport)
                    continue;
                float range = FirstRange(m.Entity);
                if (range <= 0f)
                    continue;
                ref var sb = ref db[m.DbIndex].Summon;
                switch (sb.Targeting)
                {
                    case ESummonTargeting.Spread:
                        spreadPets.Add(i);
                        break;
                    default: // Nearest; OwnerTarget / None fall back to it (SummonSO.CollectWarnings warns)
                        if (NearestHostile(m.Position, sb.LeashRadius, HostileLayersOf(m.Entity), out Entity target, out float3 targetPos))
                        {
                            order.HasTarget = true;
                            order.Target = target;
                            order.TargetPos = targetPos;
                            order.StopDistance = range * ApproachRangeFraction;
                            Orders[m.Entity] = order;
                        }
                        break;
                }
            }
            if (spreadPets.Length > 0)
                PlanSpread(spreadPets.AsArray());
            spreadPets.Dispose();
        }

        /// <summary>Spread rule (wolf) for one owner's Spread pets, in (DbIndex, Slot) order: candidates around the
        /// OWNER (one overlap, deduplicated, alive, sorted by Entity for deterministic ties), each pet seeing only those
        /// within its own LeashRadius × SpreadCandidateFraction of the owner, or × SpreadKeepFraction for its last frame's
        /// target (hysteresis); SummonMath.AssignSpreadTargets keeps last frame's target while valid, then prefers a free
        /// enemy within the detour, else shares.</summary>
        private void PlanSpread(NativeArray<int> pets)
        {
            ref var db = ref SpellDb.Value.Spells;
            var first = Members[pets[0]];
            float3 ownerPos = Orders[first.Entity].OwnerPos;
            float maxRadius = 0f;
            float reachFraction = math.max(SpreadCandidateFraction, SpreadKeepFraction);
            for (int k = 0; k < pets.Length; k++)
                maxRadius = math.max(maxRadius, db[Members[pets[k]].DbIndex].Summon.LeashRadius * reachFraction);

            var hits = new NativeList<DistanceHit>(32, Allocator.Temp);
            // A chord is never longer than its arc: the sphere holds every enemy within that arc distance of the owner.
            CollisionWorld.OverlapSphere(ownerPos, maxRadius, ref hits,
                new CollisionFilter { BelongsTo = CollisionLayers.Raycast, CollidesWith = HostileLayersOf(first.Entity) });
            var seen = new NativeHashSet<Entity>(math.max(1, hits.Length), Allocator.Temp);
            var candidates = new NativeList<Entity>(math.max(1, hits.Length), Allocator.Temp);
            for (int h = 0; h < hits.Length; h++)
            {
                Entity e = hits[h].Entity;
                if (!seen.Add(e))
                    continue; // a target may span several colliders
                if (DestroyLookup.HasComponent(e) && DestroyLookup.IsComponentEnabled(e))
                    continue;
                if (!LtwLookup.HasComponent(e))
                    continue;
                candidates.Add(e);
            }
            candidates.Sort();

            int c = candidates.Length;
            var positions = new NativeArray<float3>(math.max(1, c), Allocator.Temp);
            for (int j = 0; j < c; j++)
                positions[j] = LtwLookup[candidates[j]].Position;
            var distances = new NativeArray<float>(math.max(1, pets.Length * c), Allocator.Temp);
            var previous = new NativeArray<int>(pets.Length, Allocator.Temp);
            var detours = new NativeArray<float>(pets.Length, Allocator.Temp);
            var result = new NativeArray<int>(pets.Length, Allocator.Temp);
            for (int k = 0; k < pets.Length; k++)
            {
                var m = Members[pets[k]];
                ref var sb = ref db[m.DbIndex].Summon;
                float reach = sb.LeashRadius * SpreadCandidateFraction;
                float keepReach = sb.LeashRadius * SpreadKeepFraction;
                Entity prev = FollowLookup.TryGetComponent(m.Entity, out var follow) ? follow.Target : Entity.Null;
                detours[k] = sb.SpreadDetour;
                previous[k] = -1;
                for (int j = 0; j < c; j++)
                {
                    bool isPrev = candidates[j] == prev;
                    bool inReach = SummonMath.ArcDistance(ownerPos, positions[j], PlanetCenter) <= (isPrev ? keepReach : reach);
                    distances[k * c + j] = inReach ? SummonMath.ArcDistance(m.Position, positions[j], PlanetCenter) : SummonMath.Unreachable;
                    if (isPrev)
                        previous[k] = j;
                }
            }
            SummonMath.AssignSpreadTargets(distances, pets.Length, c, previous, detours, result);

            for (int k = 0; k < pets.Length; k++)
            {
                if (result[k] < 0)
                    continue;
                var m = Members[pets[k]];
                var order = Orders[m.Entity];
                order.HasTarget = true;
                order.Target = candidates[result[k]];
                order.TargetPos = positions[result[k]];
                order.StopDistance = FirstRange(m.Entity) * ApproachRangeFraction;
                Orders[m.Entity] = order;
            }

            result.Dispose();
            detours.Dispose();
            previous.Dispose();
            distances.Dispose();
            positions.Dispose();
            candidates.Dispose();
            seen.Dispose();
            hits.Dispose();
        }

        private float FirstRange(Entity pet)
            => SpellsLookup.TryGetBuffer(pet, out var spells) && spells.Length > 0 ? spells[0].FinalRange : 0f;

        private uint HostileLayersOf(Entity pet)
            => TeamUtils.HostileLayers(TeamLookup.TryGetComponent(pet, out var team) ? team.Value : ETeam.Player);

        /// <summary>Nearest rule: nearest hostile within maxDistance of the pet.</summary>
        private bool NearestHostile(float3 p, float maxDistance, uint hostileLayers, out Entity target, out float3 targetPos)
        {
            var input = new PointDistanceInput
            {
                Position = p,
                MaxDistance = maxDistance,
                Filter = new CollisionFilter { BelongsTo = CollisionLayers.Raycast, CollidesWith = hostileLayers },
            };
            if (CollisionWorld.CalculateDistance(input, out DistanceHit hit))
            {
                target = hit.Entity;
                targetPos = LtwLookup.TryGetComponent(hit.Entity, out var targetLtw) ? targetLtw.Position : hit.Position;
                return true;
            }
            target = Entity.Null;
            targetPos = default;
            return false;
        }
    }

    [BurstCompile]
    private partial struct FollowJob : IJobEntity
    {
        public float DeltaTime;
        public float3 PlanetCenter;
        [ReadOnly] public CollisionWorld CollisionWorld;
        [ReadOnly] public BlobAssetReference<SpellBlobs> SpellDb;
        [ReadOnly] public NativeArray<PackMember> Members;
        [ReadOnly] public NativeHashMap<Entity, PackOrder> Orders;

        private void Execute(Entity self, ref LocalTransform transform, ref SummonFollow follow, in Summon summon, in LiveStats live)
        {
            if (!Orders.TryGetValue(self, out var order))
                return; // not a Follow pet, or its owner is gone
            ref var sb = ref SpellDb.Value.Spells[summon.SourceDatabaseIndex].Summon;
            follow.Heading = order.Heading;
            follow.Target = order.HasTarget ? order.Target : Entity.Null;

            if (order.Teleport)
            {
                float3 nT = math.normalizesafe(order.TeleportPos - PlanetCenter, order.OwnerNormal);
                follow.Velocity = float3.zero;
                follow.Returning = false;
                transform.Position = order.TeleportPos;
                SurfaceSteering.SnapToGroundAndTurn(ref transform, in CollisionWorld, order.TeleportPos, nT,
                    EmitterMath.TangentReference(nT, order.Heading), math.PI, DeltaTime);
                return;
            }

            follow.Returning = order.Returning;
            float3 p = transform.Position;
            float3 n = math.normalizesafe(p - PlanetCenter, new float3(0f, 1f, 0f));
            float returnBoost = order.Returning ? sb.ReturnSpeedMultiplier : 1f;

            float3 goal;
            float speedFactor, maxSpeed;
            if (order.HasTarget)
            {
                goal = order.TargetPos;
                speedFactor = SummonMath.ApproachFactor(SummonMath.ArcDistance(p, goal, PlanetCenter), order.StopDistance);
                maxSpeed = live.MoveSpeed; // own speed in combat
            }
            else
            {
                goal = order.PlacePos;
                speedFactor = SummonMath.ArrivalFactor(SummonMath.ArcDistance(p, goal, PlanetCenter), ArrivalSlowRadius);
                maxSpeed = SummonMath.FormationMaxSpeed(live.MoveSpeed, order.OwnerSpeed, sb.FormationCatchUpMultiplier);
            }
            maxSpeed *= returnBoost;

            float3 toGoalRaw = goal - p;
            PlanetUtils.ProjectDirectionOnSurface(in toGoalRaw, in n, out float3 toGoal);
            float3 desired = toGoal * (maxSpeed * speedFactor); // ≤ maxSpeed: toGoal is unit or zero, speedFactor ≤ 1

            // Soft repulsion: the owner's other pets and turrets, and the owner; never the enemies. Its own budget
            // (≤ RepulsionStrength), added after the goal's bound so a saturated approach never eats it. Tie-break ids are
            // entity indices (unique per entity; a pet and a turret of one owner can share a Slot).
            float3 repulsion = float3.zero;
            for (int i = order.GroupStart; i < order.GroupEnd; i++)
            {
                var m = Members[i];
                if (m.Entity == self)
                    continue;
                float radius = m.Mobility == ESummonMobility.Follow ? sb.RepulsionRadiusPet : sb.RepulsionRadiusTurret;
                repulsion += SummonMath.RepulsionVelocity(p, m.Position, n, radius, sb.RepulsionStrength,
                    SummonMath.PairTieBreak(self.Index, m.Entity.Index));
            }
            repulsion += SummonMath.RepulsionVelocity(p, order.OwnerPos, n, sb.RepulsionRadiusOwner, sb.RepulsionStrength,
                SummonMath.PairTieBreak(self.Index, summon.Owner.Index));
            float repulsionSpeed = math.length(repulsion);
            if (repulsionSpeed > sb.RepulsionStrength && repulsionSpeed > 1e-6f)
                repulsion *= sb.RepulsionStrength / repulsionSpeed;
            desired += repulsion;

            // Hard separation from the owner's other pets (snapshot positions): each member of an overlapping pair moves
            // itself by half the overlap and stops closing in, so no goal can hold two pets inside the radius. Turrets
            // and the owner keep the soft repulsion only. The approach is stripped from the desired velocity within a
            // wider band (separation + PetApproachBand), so the ramp never re-accelerates toward a pet in or near contact
            // (a residual of random direction near the facing threshold would flip the pet's facing every frame).
            float3 push = float3.zero;
            float separation = sb.RepulsionRadiusPet + PetSeparationSkin;
            for (int i = order.GroupStart; i < order.GroupEnd; i++)
            {
                var m = Members[i];
                if (m.Entity == self || m.Mobility != ESummonMobility.Follow)
                    continue;
                uint tieBreak = SummonMath.PairTieBreak(self.Index, m.Entity.Index);
                push += SummonMath.SeparationPush(p, m.Position, n, separation, tieBreak, out _);
                SummonMath.SeparationPush(p, m.Position, n, separation + PetApproachBand, tieBreak, out float3 bandAway);
                desired = SummonMath.WithoutApproach(desired, bandAway);
            }

            follow.Velocity = SurfaceSteering.RampVelocity(follow.Velocity, n, desired, sb.Acceleration * returnBoost, DeltaTime);

            // The carried velocity may still close in on an overlapping pet: strip it after the ramp as well.
            for (int i = order.GroupStart; i < order.GroupEnd; i++)
            {
                var m = Members[i];
                if (m.Entity == self || m.Mobility != ESummonMobility.Follow)
                    continue;
                SummonMath.SeparationPush(p, m.Position, n, separation,
                    SummonMath.PairTieBreak(self.Index, m.Entity.Index), out float3 away);
                follow.Velocity = SummonMath.WithoutApproach(follow.Velocity, away);
            }

            float3 restFace = order.HasTarget && math.lengthsq(toGoal) > 1e-4f ? toGoal : EmitterMath.TangentReference(n, order.Heading);
            float3 face = SurfaceSteering.FaceDirection(follow.Velocity, FacingSpeedThreshold, restFace);

            // Eased turn: the angle to the full target rotation (yaw toward face plus the sphere's tilt), so the pet keeps
            // standing on the sphere while the yaw has converged; the floor covers the terrain slope the angle misses.
            quaternion faceRotation = quaternion.LookRotationSafe(face, n);
            float turnAngle = 2f * math.acos(math.saturate(math.abs(math.dot(transform.Rotation.value, faceRotation.value))));
            float maxTurn = SummonMath.EasedTurnRadians(turnAngle, math.radians(sb.MaxTurnRateDeg), math.radians(TurnMinRateDeg),
                TurnSmoothingTime, DeltaTime);

            SurfaceSteering.SnapToGroundAndTurn(ref transform, in CollisionWorld, p + follow.Velocity * DeltaTime + push, n, face,
                maxTurn, DeltaTime);
        }
    }
}
