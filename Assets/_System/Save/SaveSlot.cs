using System;
using System.Collections.Generic;
using _System.ECS.Authorings.Resources;

public enum ESaveSlotState { Empty, Valid, Damaged }

/// <summary>What the slot screen shows for one of the three slots.</summary>
public sealed class SaveSlot
{
    private static readonly IReadOnlyDictionary<EResourceType, int> NoResources = new Dictionary<EResourceType, int>();

    public int Number { get; }
    public ESaveSlotState State { get; }

    /// <summary>save.json was unreadable: the backup copy was read instead.</summary>
    public bool FromBackup { get; }

    /// <summary>Damaged only because a file of the slot could not be read at all (locked, permissions): its content
    /// was never seen and may be fine on a later read. Nothing can be done with such a slot until then.</summary>
    public bool ReadFailed { get; private set; }

    public DateTime CreatedAt { get; }
    public DateTime LastPlayedAt { get; }
    public long PlayTimeSeconds { get; }

    /// <summary>Meta currencies with a positive amount.</summary>
    public IReadOnlyDictionary<EResourceType, int> Resources { get; }

    public int UnlockedCharacters { get; }

    private SaveSlot(int number, ESaveSlotState state, bool fromBackup, DateTime createdAt, DateTime lastPlayedAt,
        long playTimeSeconds, IReadOnlyDictionary<EResourceType, int> resources, int unlockedCharacters)
    {
        Number = number;
        State = state;
        FromBackup = fromBackup;
        CreatedAt = createdAt;
        LastPlayedAt = lastPlayedAt;
        PlayTimeSeconds = playTimeSeconds;
        Resources = resources;
        UnlockedCharacters = unlockedCharacters;
    }

    public static SaveSlot Empty(int number)
        => new SaveSlot(number, ESaveSlotState.Empty, false, default, default, 0, NoResources, 0);

    public static SaveSlot Damaged(int number)
        => new SaveSlot(number, ESaveSlotState.Damaged, false, default, default, 0, NoResources, 0);

    /// <summary>A slot whose files could not be read right now: State is Damaged and ReadFailed is true.</summary>
    public static SaveSlot Unread(int number)
    {
        var slot = new SaveSlot(number, ESaveSlotState.Damaged, false, default, default, 0, NoResources, 0);
        slot.ReadFailed = true;
        return slot;
    }

    public static SaveSlot Valid(int number, SaveData data, bool fromBackup, SaveCatalog catalog)
    {
        var summary = data.Get<SummarySaveSection>();
        var economy = data.Get<EconomySaveSection>();
        var resources = new Dictionary<EResourceType, int>();
        foreach (EResourceType type in Enum.GetValues(typeof(EResourceType)))
        {
            int amount = economy.Get(type);
            if (amount > 0)
                resources[type] = amount;
        }
        return new SaveSlot(number, ESaveSlotState.Valid, fromBackup, summary.CreatedAt, summary.LastPlayedAt,
            summary.PlayTimeSeconds, resources, data.Get<UnlocksSaveSection>().CountCharacters(catalog));
    }
}
