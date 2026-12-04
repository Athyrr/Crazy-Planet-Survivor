using System;
using System.Collections.Generic;
using _System.ECS.Authorings.Resources;
using Newtonsoft.Json;
using UnityEngine.Scripting;

/// <summary>Meta currencies, keyed by EResourceType name: a name this game does not know is kept and ignored.</summary>
[Preserve]
[SaveSection("economy", version: 1)]
[JsonObject(MemberSerialization.OptIn)]
public sealed class EconomySaveSection : SaveSection, IGameStateSync
{
    [JsonProperty("resources")] private Dictionary<string, int> _resources = new Dictionary<string, int>();

    [Preserve]
    public EconomySaveSection() { }

    public int SyncOrder => 0;

    public int Get(EResourceType type) => _resources.TryGetValue(type.ToString(), out int value) ? value : 0;

    public bool CanAfford(ResourceCost[] costs)
    {
        if (costs == null)
            return true;
        foreach (var cost in costs)
        {
            if (cost.Amount > 0 && Get(cost.Type) < cost.Amount)
                return false;
        }
        return true;
    }

    /// <summary>Deducts every cost when all are affordable (one change). False, nothing deducted, otherwise.</summary>
    public bool TrySpend(ResourceCost[] costs)
    {
        if (!CanAfford(costs))
            return false;
        bool changed = false;
        if (costs != null)
        {
            foreach (var cost in costs)
            {
                if (cost.Amount <= 0)
                    continue;
                Change(cost.Type, -cost.Amount);
                changed = true;
            }
        }
        if (changed)
            MarkDirty();
        return true;
    }

    /// <summary>Gives back the positive amounts (meta reset refund). One change for the whole list.</summary>
    public void Refund(IReadOnlyList<ResourceCost> costs)
    {
        if (costs == null)
            return;
        bool changed = false;
        foreach (var cost in costs)
        {
            if (cost.Amount <= 0)
                continue;
            Change(cost.Type, cost.Amount);
            changed = true;
        }
        if (changed)
            MarkDirty();
    }

    /// <summary>Adds the positive amounts gathered during a run, handed over by the end-of-run screen. One change.</summary>
    public void AddRunGains(ResourceBufferElement[] gains)
    {
        if (gains == null)
            return;
        bool changed = false;
        foreach (var gain in gains)
        {
            if (gain.Value <= 0)
                continue;
            Change(gain.Type, gain.Value);
            changed = true;
        }
        if (changed)
            MarkDirty();
    }

    public void WriteTo(GameStateProjection projection, SaveCatalog catalog)
    {
        foreach (EResourceType type in Enum.GetValues(typeof(EResourceType)))
            projection.Resources.Add(new ResourceBufferElement { Type = type, Value = Get(type) });
    }

    private void Change(EResourceType type, int delta)
    {
        string key = type.ToString();
        _resources[key] = (_resources.TryGetValue(key, out int value) ? value : 0) + delta;
    }
}
