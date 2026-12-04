using Unity.Entities;
using UnityEngine;

/// <summary>
/// The only code that writes the durable data of GameState. It rewrites the whole projection of a save — selected
/// character, equipped amulet, unlocks, meta levels, meta currencies — on the GameState entity: at once on every change
/// of the save (Push), and from Tick when the entity appears or changes (subscene streamed in, live rebake in the
/// editor) or when the save itself is replaced. Never adds or removes a component: GameStateAuthoring bakes them all.
/// </summary>
public sealed class GameStateSync
{
    private readonly SaveCatalog _catalog;
    private World _world;
    private EntityQuery _query;
    private Entity _pushedEntity = Entity.Null;
    private SaveData _pushedData;
    private int _pushedRevision = -1;
    private bool _missingReported;

    public GameStateSync(SaveCatalog catalog)
    {
        _catalog = catalog;
    }

    /// <summary>Pushes when the GameState entity, the save or its revision differs from the last push.</summary>
    public void Tick(SaveData data)
    {
        if (data == null || !TryGetGameState(out var entityManager, out var entity))
            return;
        if (entity == _pushedEntity && data == _pushedData && data.Revision == _pushedRevision)
            return;
        Write(entityManager, entity, data);
    }

    /// <summary>Pushes now when the GameState entity exists (it does not during the first frames: the subscene streams in).</summary>
    public void Push(SaveData data)
    {
        if (data == null || !TryGetGameState(out var entityManager, out var entity))
            return;
        Write(entityManager, entity, data);
    }

    private bool TryGetGameState(out EntityManager entityManager, out Entity entity)
    {
        entityManager = default;
        entity = Entity.Null;
        if (!Application.isPlaying)
            return false;
        var world = World.DefaultGameObjectInjectionWorld;
        if (world == null || !world.IsCreated)
            return false;
        if (world != _world)
        {
            _world = world;
            _query = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<GameState>());
            _pushedEntity = Entity.Null;
        }
        if (_query.CalculateEntityCount() != 1)
            return false;
        entityManager = world.EntityManager;
        entity = _query.GetSingletonEntity();
        return true;
    }

    private void Write(EntityManager entityManager, Entity entity, SaveData data)
    {
        if (!HasDurableComponents(entityManager, entity))
        {
            if (!_missingReported)
                Debug.LogError("[GameStateSync] GameState lacks a durable component (see GameStateAuthoring): nothing projected.");
            _missingReported = true;
            return;
        }

        var projection = GameStateProjection.Build(data, _catalog);

        entityManager.SetComponentData(entity, new SelectedCharacter { DbIndex = projection.SelectedCharacter });
        entityManager.SetComponentData(entity, new EquippedAmulet { DbIndex = projection.EquippedAmulet });

        var characters = entityManager.GetBuffer<UnlockedCharacter>(entity);
        characters.Clear();
        foreach (int index in projection.UnlockedCharacters)
            characters.Add(new UnlockedCharacter { DbIndex = index });

        var amulets = entityManager.GetBuffer<UnlockedAmulet>(entity);
        amulets.Clear();
        foreach (int index in projection.UnlockedAmulets)
            amulets.Add(new UnlockedAmulet { DbIndex = index });

        var metaLevels = entityManager.GetBuffer<MetaProgressionLevelElement>(entity);
        metaLevels.Clear();
        foreach (var level in projection.MetaLevels)
            metaLevels.Add(level);

        var resources = entityManager.GetBuffer<ResourceBufferElement>(entity);
        resources.Clear();
        foreach (var resource in projection.Resources)
            resources.Add(resource);

        if (entity != _pushedEntity)
            Debug.Log($"[GameStateSync] Save projected into a new GameState entity at frame {Time.frameCount}.");
        _pushedEntity = entity;
        _pushedData = data;
        _pushedRevision = data.Revision;
    }

    private static bool HasDurableComponents(EntityManager entityManager, Entity entity) =>
        entityManager.HasComponent<SelectedCharacter>(entity) && entityManager.HasComponent<EquippedAmulet>(entity)
        && entityManager.HasBuffer<UnlockedCharacter>(entity) && entityManager.HasBuffer<UnlockedAmulet>(entity)
        && entityManager.HasBuffer<MetaProgressionLevelElement>(entity) && entityManager.HasBuffer<ResourceBufferElement>(entity);
}
