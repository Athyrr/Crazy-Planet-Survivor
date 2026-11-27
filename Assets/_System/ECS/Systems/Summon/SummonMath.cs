using Unity.Collections;
using Unity.Mathematics;

/// <summary>Per-stat inheritance ratio of a Summon (spec allegeance-summon §2): InheritRatio everywhere, then the SummonSO
/// overrides (defaults: LifeStealChance and CritChance at 0).</summary>
public struct SummonInheritRatios
{
    // Delta stats (neutral 0)
    public float Damage, AttackSpeed, SpellSize, SpellSpeed, SpellDuration, CastRange, MoveSpeed;
    // Absolute additive stats
    public float CritChance, CritDamage, LifeStealChance;

    public static SummonInheritRatios Uniform(float ratio) => new SummonInheritRatios
    {
        Damage = ratio, AttackSpeed = ratio, SpellSize = ratio, SpellSpeed = ratio, SpellDuration = ratio,
        CastRange = ratio, MoveSpeed = ratio, CritChance = ratio, CritDamage = ratio, LifeStealChance = ratio,
    };

    /// <summary>False for a stat a Summon does not inherit (the caller warns).</summary>
    public bool TrySet(ECharacterStat stat, float ratio)
    {
        switch (stat)
        {
            case ECharacterStat.Damage: Damage = ratio; return true;
            case ECharacterStat.AttackSpeed: AttackSpeed = ratio; return true;
            case ECharacterStat.SizeMultiplier: SpellSize = ratio; return true;
            case ECharacterStat.SpellSpeed: SpellSpeed = ratio; return true;
            case ECharacterStat.SpellDuration: SpellDuration = ratio; return true;
            case ECharacterStat.CastRange: CastRange = ratio; return true;
            case ECharacterStat.Speed: MoveSpeed = ratio; return true;
            case ECharacterStat.CritChance: CritChance = ratio; return true;
            case ECharacterStat.CritDamage: CritDamage = ratio; return true;
            case ECharacterStat.LifeStealChance: LifeStealChance = ratio; return true;
            default: return false;
        }
    }
}

/// <summary>Pure Summon arithmetic (no ECS state), Burst-compatible: inheritance, ring placement, leash, pack formation
/// (places, heading lag, drift, repulsion, teleport place, Spread targeting).</summary>
public static class SummonMath
{
    private const float TwoPi = 2f * math.PI;

    /// <summary>Delta stat (neutral 0): (1 + base)(1 + ratio × owner) − 1.</summary>
    public static float InheritDelta(float baseValue, float ratio, float ownerValue)
        => (1f + baseValue) * (1f + ratio * ownerValue) - 1f;

    /// <summary>Absolute additive stat (crit chance, crit damage, life steal): base + ratio × owner.</summary>
    public static float InheritAdditive(float baseValue, float ratio, float ownerValue)
        => baseValue + ratio * ownerValue;

    /// <summary>Agent CoreStats = its base (absolute stats kept: MaxHealth, BaseMoveSpeed…) + the owner's inherited
    /// bonuses; Damage is further multiplied by (1 + owner SummonPower). Every other stat keeps the base value (0 =
    /// neutral): Amount, status-effect multipliers, armor… are never inherited. The owner's Bounce / Pierce are not
    /// added here either: they count per attack spell, see InheritedOwnerCount.</summary>
    public static CoreStats ComposeAgentCoreStats(in CoreStats baseStats, in SummonInheritRatios ratios, in CoreStats owner)
    {
        CoreStats s = baseStats;
        s.Damage = (1f + InheritDelta(baseStats.Damage, ratios.Damage, owner.Damage)) * (1f + owner.SummonPower) - 1f;
        s.AttackSpeed = InheritDelta(baseStats.AttackSpeed, ratios.AttackSpeed, owner.AttackSpeed);
        s.SpellSize = InheritDelta(baseStats.SpellSize, ratios.SpellSize, owner.SpellSize);
        s.SpellSpeed = InheritDelta(baseStats.SpellSpeed, ratios.SpellSpeed, owner.SpellSpeed);
        s.SpellDuration = InheritDelta(baseStats.SpellDuration, ratios.SpellDuration, owner.SpellDuration);
        s.CastRange = InheritDelta(baseStats.CastRange, ratios.CastRange, owner.CastRange);
        s.MoveSpeed = InheritDelta(baseStats.MoveSpeed, ratios.MoveSpeed, owner.MoveSpeed);
        s.CritChance = InheritAdditive(baseStats.CritChance, ratios.CritChance, owner.CritChance);
        s.CritDamage = InheritAdditive(baseStats.CritDamage, ratios.CritDamage, owner.CritDamage);
        s.LifeStealChance = InheritAdditive(baseStats.LifeStealChance, ratios.LifeStealChance, owner.LifeStealChance);
        return s;
    }

    /// <summary>Owner Bounce (resp. Pierce) inherited by one attack spell of an agent (spec allegeance-summon §2, amended
    /// 2026-11-08): in full, only when the attack spell already bounces (resp. pierces) at base; 0 otherwise.</summary>
    public static int InheritedOwnerCount(int attackBaseCount, int ownerCount)
        => attackBaseCount > 0 ? ownerCount : 0;

    /// <summary>Angle of an offset around the owner, in the frame of EmitterMath.OrbitOffset (c·reference + s·side).</summary>
    public static float RingAngle(float3 offset, float3 normal, float3 reference)
    {
        float3 side = math.cross(normal, reference);
        return math.atan2(math.dot(offset, side), math.dot(offset, reference));
    }

    /// <summary>Middle of the largest free arc between the occupied angles (radians); 0 when the ring is empty.
    /// Ties keep the first gap in ascending angle order.</summary>
    public static float FreeRingAngle(NativeArray<float> occupiedRadians)
    {
        int n = occupiedRadians.Length;
        if (n == 0)
            return 0f;

        var sorted = new NativeArray<float>(n, Allocator.Temp);
        for (int i = 0; i < n; i++)
            sorted[i] = Wrap(occupiedRadians[i]);
        sorted.Sort();

        float bestGap = -1f, bestMiddle = 0f;
        for (int i = 0; i < n; i++)
        {
            float from = sorted[i];
            float to = i + 1 < n ? sorted[i + 1] : sorted[0] + TwoPi;
            float gap = to - from;
            if (gap > bestGap + 1e-5f)
            {
                bestGap = gap;
                bestMiddle = from + gap * 0.5f;
            }
        }
        sorted.Dispose();
        return Wrap(bestMiddle);
    }

    /// <summary>Distance along the planet surface (great circle at a's radius); straight distance without a planet.</summary>
    public static float ArcDistance(float3 a, float3 b, float3 center)
    {
        float3 da = a - center;
        float r = math.length(da);
        if (r < 1e-4f)
            return math.distance(a, b);
        float3 na = da / r;
        float cos = math.clamp(math.dot(na, math.normalizesafe(b - center, na)), -1f, 1f);
        return r * math.acos(cos);
    }

    /// <summary>Leash with hysteresis (spec §3): starts returning beyond leashRadius, stops once back within
    /// leashRadius × returnFraction.</summary>
    public static bool UpdateLeash(bool returning, float distanceToOwner, float leashRadius, float returnFraction)
        => returning ? distanceToOwner > leashRadius * returnFraction : distanceToOwner > leashRadius;

    /// <summary>Follow catch-up: teleport when the agent is beyond teleportFactor × leashRadius; never when
    /// teleportFactor ≤ 0.</summary>
    public static bool ShouldTeleport(float distanceToOwner, float leashRadius, float teleportFactor)
        => teleportFactor > 0f && distanceToOwner > leashRadius * teleportFactor;

    /// <summary>Speed factor toward a goal: 0 within stopDistance, easing in over half of it beyond; 1 when stopDistance ≤ 0.</summary>
    public static float ApproachFactor(float distance, float stopDistance)
    {
        if (stopDistance <= 0f)
            return 1f;
        if (distance <= stopDistance)
            return 0f;
        return math.saturate((distance - stopDistance) / (stopDistance * 0.5f));
    }

    // ---- Pack formation of Follow summons ----

    /// <summary>AssignSpreadTargets: a pet → candidate pair out of reach (candidate beyond that pet's search radius).</summary>
    public const float Unreachable = float.MaxValue;

    /// <summary>Radius of pack row <paramref name="row"/> (0 = first row).</summary>
    public static float PackRowRadius(int row, float arcRadius, float rowDistance) => arcRadius + row * rowDistance;

    /// <summary>Places of pack row <paramref name="row"/>: arc length slotSpacing between neighbours, every place within
    /// 90° of the back (180° in total, never in front). Even rows have a centred place (1 + 2k); odd rows are shifted by
    /// half a step for the V shape (2k), or keep one centred place when too short for a pair.</summary>
    public static int PackRowCapacity(int row, float arcRadius, float slotSpacing, float rowDistance)
    {
        float step = math.max(0.1f, slotSpacing) / math.max(1e-3f, PackRowRadius(row, arcRadius, rowDistance));
        float halfSpan = 0.5f * math.PI / step; // steps that fit in 90°
        if ((row & 1) == 0)
            return 1 + 2 * (int)math.floor(halfSpan);
        int pairs = (int)math.floor(halfSpan + 0.5f);
        return pairs > 0 ? 2 * pairs : 1;
    }

    /// <summary>Row, radius and signed angle from the back (|angle| ≤ π/2) of pack place <paramref name="slot"/>. Order
    /// inside a row alternates around the back: 0, +1, −1, +2, −2… steps (odd rows: +½, −½, +1½…). Depends on the slot
    /// only, never on the pack size: adding a pet never moves the others.</summary>
    public static void PackPlacePolar(int slot, float arcRadius, float slotSpacing, float rowDistance,
        out int row, out float radius, out float angle)
    {
        row = 0;
        int k = math.max(0, slot);
        int cap = PackRowCapacity(0, arcRadius, slotSpacing, rowDistance);
        while (k >= cap && row < 64)
        {
            k -= cap;
            row++;
            cap = PackRowCapacity(row, arcRadius, slotSpacing, rowDistance);
        }
        radius = PackRowRadius(row, arcRadius, rowDistance);
        float step = math.max(0.1f, slotSpacing) / math.max(1e-3f, radius);
        float steps;
        if ((row & 1) == 0 || cap == 1)
            steps = k == 0 ? 0f : ((k & 1) == 1 ? (k + 1) / 2 : -(k / 2));
        else
            steps = (k & 1) == 0 ? k / 2 + 0.5f : -((k - 1) / 2 + 0.5f);
        angle = steps * step;
    }

    /// <summary>Offset of pack place <paramref name="slot"/> from the owner, in the owner's tangent plane: back = −heading,
    /// side = cross(normal, heading). along = dot(offset, heading) = −radius·cos(angle) ≤ 0: never in front.</summary>
    public static float3 PackPlaceOffset(int slot, float3 normal, float3 heading, float arcRadius, float slotSpacing, float rowDistance)
    {
        PackPlacePolar(slot, arcRadius, slotSpacing, rowDistance, out _, out float radius, out float angle);
        float3 side = math.cross(normal, heading);
        math.sincos(angle, out float s, out float c);
        return radius * (-c * heading + s * side);
    }

    /// <summary>Tangent-plane point brought back on the owner's sphere (|p − center| = |owner − center|); unchanged when the
    /// owner sits at the center (no planet).</summary>
    public static float3 OnOwnerSphere(float3 ownerPos, float3 planetCenter, float3 offset)
    {
        float3 p = ownerPos + offset;
        float3 fromCenter = ownerPos - planetCenter;
        float r = math.length(fromCenter);
        if (r < 1e-4f)
            return p;
        return planetCenter + math.normalizesafe(p - planetCenter, fromCenter / r) * r;
    }

    /// <summary>Pack heading lag: heading re-projected on the owner's tangent plane, then rotated around the normal toward
    /// the target by the signed angle × (1 − exp(−dt/τ)). A rotation, not a lerp: a half-turn never passes through zero.
    /// A heading not initialised yet (≈ 0) takes the projected target; a target along the normal keeps the heading.</summary>
    public static float3 SmoothHeading(float3 heading, float3 target, float3 normal, float smoothingTime, float deltaTime)
    {
        float3 h = heading - normal * math.dot(heading, normal);
        bool hasHeading = math.lengthsq(h) >= 1e-4f;
        float3 t = target - normal * math.dot(target, normal);
        if (math.lengthsq(t) < 1e-8f)
            return hasHeading ? math.normalize(h) : heading;
        t = math.normalize(t);
        if (!hasHeading)
            return t;
        h = math.normalize(h);
        float angle = math.atan2(math.dot(math.cross(h, t), normal), math.dot(h, t));
        float k = smoothingTime > 1e-4f ? 1f - math.exp(-deltaTime / smoothingTime) : 1f;
        return math.normalize(math.mul(quaternion.AxisAngle(normal, angle * k), h));
    }

    /// <summary>Eased turn budget of one frame (radians): the remaining angle × (1 − exp(−dt/τ)), floored at
    /// minTurnRate × dt, capped at maxTurnRate × dt (the cap wins). A large turn runs at the cap, the end of a turn eases
    /// out; the floor keeps a budget for what the angle does not measure (the caller's rotate-towards stops at its target,
    /// so it never overshoots).</summary>
    public static float EasedTurnRadians(float angle, float maxTurnRate, float minTurnRate, float smoothingTime, float deltaTime)
    {
        float k = smoothingTime > 1e-4f ? 1f - math.exp(-deltaTime / smoothingTime) : 1f;
        return math.min(maxTurnRate * deltaTime, math.max(minTurnRate * deltaTime, math.abs(angle) * k));
    }

    /// <summary>Own drift of a pet around its place: radial amplitude A, tangential A/2, two sines at f and 1.37 f;
    /// frequency ±25 % and phases drawn from hash(slot, dbIndex), so two pets never drift in sync and the same pack drifts
    /// the same way from one Play to the next.</summary>
    public static float3 DriftOffset(int slot, int dbIndex, float time, float3 radialDir, float3 tangentDir, float amplitude, float frequency)
    {
        if (amplitude <= 0f || frequency <= 0f)
            return float3.zero;
        var rng = Random.CreateFromIndex(math.hash(new uint2((uint)slot, (uint)dbIndex)));
        float f = frequency * rng.NextFloat(0.75f, 1.25f);
        float phaseA = rng.NextFloat(0f, TwoPi);
        float phaseB = rng.NextFloat(0f, TwoPi);
        float radial = amplitude * math.sin(TwoPi * f * time + phaseA);
        float tangent = 0.5f * amplitude * math.sin(TwoPi * 1.37f * f * time + phaseB);
        return radialDir * radial + tangentDir * tangent;
    }

    /// <summary>Proportional arrival on a moving place: no dead zone, so a drifting goal never toggles stop / go
    /// (ApproachFactor does, and stays for combat).</summary>
    public static float ArrivalFactor(float distance, float slowRadius)
        => slowRadius > 1e-4f ? math.saturate(distance / slowRadius) : 1f;

    /// <summary>Formation catch-up: out of combat, up to catchUpMultiplier × the owner's speed, never below the pet's own
    /// speed.</summary>
    public static float FormationMaxSpeed(float ownSpeed, float ownerSpeed, float catchUpMultiplier)
        => math.max(ownSpeed, ownerSpeed * catchUpMultiplier);

    private const uint TieBreakFlip = 0x80000000u;

    /// <summary>Antisymmetric RepulsionVelocity tie-break of the pair (selfId, otherId): both members draw the same
    /// direction from the unordered pair, and the higher id gets the flip bit, so two confounded pets are pushed apart in
    /// opposite directions. The two ids must differ.</summary>
    public static uint PairTieBreak(int selfId, int otherId)
    {
        uint h = math.hash(new int2(math.min(selfId, otherId), math.max(selfId, otherId))) & ~TieBreakFlip;
        return selfId > otherId ? h | TieBreakFlip : h;
    }

    /// <summary>Repulsion velocity of <paramref name="self"/> from one neighbour: strength × (1 − d/radius), away from it
    /// in the tangent plane; zero at or beyond the radius. Two confounded points split along a direction drawn from the
    /// low 31 bits of tieBreak, reversed when its high bit is set (see PairTieBreak).</summary>
    public static float3 RepulsionVelocity(float3 self, float3 other, float3 normal, float radius, float strength, uint tieBreak)
    {
        if (radius <= 0f || strength <= 0f)
            return float3.zero;
        float3 away = self - other;
        away -= normal * math.dot(away, normal);
        float d = math.length(away);
        if (d >= radius)
            return float3.zero;
        float3 dir = d > 1e-4f ? away / d : TieBreakDirection(normal, tieBreak);
        return dir * (strength * (1f - d / radius));
    }

    /// <summary>Hard non-overlap of <paramref name="self"/> with one neighbour pet, in self's tangent plane: closer than
    /// <paramref name="radius"/>, self's half of the overlap away from the other (the other pet applies the other half,
    /// so the pair ends at the radius); zero at or beyond it. <paramref name="away"/> = unit push direction, zero when
    /// there is none. Confounded points split like RepulsionVelocity (see PairTieBreak).</summary>
    public static float3 SeparationPush(float3 self, float3 other, float3 normal, float radius, uint tieBreak, out float3 away)
    {
        away = float3.zero;
        if (radius <= 0f)
            return float3.zero;
        float3 delta = self - other;
        delta -= normal * math.dot(delta, normal);
        float d = math.length(delta);
        if (d >= radius)
            return float3.zero;
        away = d > 1e-4f ? delta / d : TieBreakDirection(normal, tieBreak);
        return away * (0.5f * (radius - d));
    }

    /// <summary>Velocity without its component toward an overlapping neighbour (<paramref name="away"/> = unit direction
    /// from it); unchanged when moving away from it or when away is zero.</summary>
    public static float3 WithoutApproach(float3 velocity, float3 away)
        => velocity - away * math.min(0f, math.dot(velocity, away));

    /// <summary>Tangent direction drawn from the low 31 bits of tieBreak, reversed when its high bit is set.</summary>
    private static float3 TieBreakDirection(float3 normal, uint tieBreak)
    {
        float a = Random.CreateFromIndex(tieBreak & ~TieBreakFlip).NextFloat(0f, TwoPi);
        float3 dir = EmitterMath.OrbitOffset(normal, EmitterMath.TangentReference(normal, new float3(1f, 0f, 0f)), 1f, a);
        return (tieBreak & TieBreakFlip) != 0u ? -dir : dir;
    }

    /// <summary>Teleport destination: <paramref name="preferred"/> (the pet's own place) when no occupant stands within
    /// clearance of it, else the free place nearest to it (lowest index on ties), else the preferred one.</summary>
    public static int FreePlaceIndex(NativeArray<float3> places, int preferred, NativeArray<float3> occupants, float clearance)
    {
        if (places.Length == 0)
            return -1;
        preferred = math.clamp(preferred, 0, places.Length - 1);
        if (IsPlaceFree(places[preferred], occupants, clearance))
            return preferred;
        int best = preferred;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < places.Length; i++)
        {
            if (i == preferred || !IsPlaceFree(places[i], occupants, clearance))
                continue;
            float d = math.distancesq(places[i], places[preferred]);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = i;
            }
        }
        return best;
    }

    private static bool IsPlaceFree(float3 place, NativeArray<float3> occupants, float clearance)
    {
        float c2 = clearance * clearance;
        for (int j = 0; j < occupants.Length; j++)
            if (math.distancesq(place, occupants[j]) < c2)
                return false;
        return true;
    }

    /// <summary>Spread targeting (wolf rule) for one owner's pets, in (DbIndex, Slot) order.
    /// distances[p * candidateCount + c] = arc distance pet p → candidate c, or Unreachable. previous[p] = index of
    /// last frame's target among the candidates, −1 if none. Pass 1: each pet keeps its previous target when it is
    /// reachable and no earlier pet took it. Pass 2: each pet still without one takes the nearest free candidate when it is
    /// within (distance to the nearest taken one + detours[p]), else the nearest taken one (shared target).
    /// result[p] = candidate index, −1 when nothing is reachable.</summary>
    public static void AssignSpreadTargets(NativeArray<float> distances, int petCount, int candidateCount,
        NativeArray<int> previous, NativeArray<float> detours, NativeArray<int> result)
    {
        var taken = new NativeArray<bool>(math.max(1, candidateCount), Allocator.Temp);
        for (int p = 0; p < petCount; p++)
        {
            result[p] = -1;
            int prev = previous[p];
            if (prev >= 0 && prev < candidateCount && !taken[prev] && distances[p * candidateCount + prev] < Unreachable)
            {
                result[p] = prev;
                taken[prev] = true;
            }
        }
        for (int p = 0; p < petCount; p++)
        {
            if (result[p] >= 0)
                continue;
            int bestFree = -1, bestTaken = -1;
            float dFree = Unreachable, dTaken = Unreachable;
            for (int c = 0; c < candidateCount; c++)
            {
                float d = distances[p * candidateCount + c];
                if (d >= Unreachable)
                    continue;
                if (taken[c])
                {
                    if (d < dTaken) { dTaken = d; bestTaken = c; }
                }
                else if (d < dFree) { dFree = d; bestFree = c; }
            }
            int pick = bestFree >= 0 && (bestTaken < 0 || dFree <= dTaken + detours[p]) ? bestFree : bestTaken;
            result[p] = pick;
            if (pick >= 0)
                taken[pick] = true;
        }
        taken.Dispose();
    }

    private static float Wrap(float radians) => radians - TwoPi * math.floor(radians / TwoPi);
}
