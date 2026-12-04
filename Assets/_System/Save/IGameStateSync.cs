using System.Collections.Generic;

/// <summary>A section whose content the gameplay or the UI reads from GameState. GameStateSync builds a
/// GameStateProjection from every such section (in SyncOrder) and writes it into the GameState entity: a section
/// never writes the ECS itself.</summary>
public interface IGameStateSync
{
    /// <summary>Lower first. A section reading another's projected values (selection reads unlocks) comes after it.</summary>
    int SyncOrder { get; }

    void WriteTo(GameStateProjection projection, SaveCatalog catalog);
}

/// <summary>The durable part of GameState as plain values: database indices, never Ids.</summary>
public sealed class GameStateProjection
{
    public int SelectedCharacter;
    public int EquippedAmulet = -1;
    public readonly List<int> UnlockedCharacters = new List<int>();
    public readonly List<int> UnlockedAmulets = new List<int>();
    public readonly List<MetaProgressionLevelElement> MetaLevels = new List<MetaProgressionLevelElement>();
    public readonly List<ResourceBufferElement> Resources = new List<ResourceBufferElement>();

    /// <summary>The projection of <paramref name="data"/>, sections applied in SyncOrder.</summary>
    public static GameStateProjection Build(SaveData data, SaveCatalog catalog)
    {
        var projection = new GameStateProjection();
        var syncs = new List<IGameStateSync>();
        foreach (var section in data.Sections)
        {
            if (section is IGameStateSync sync)
                syncs.Add(sync);
        }
        syncs.Sort((a, b) => a.SyncOrder.CompareTo(b.SyncOrder));
        foreach (var sync in syncs)
            sync.WriteTo(projection, catalog);
        return projection;
    }
}
