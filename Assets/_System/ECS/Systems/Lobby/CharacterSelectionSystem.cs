using Unity.Transforms;
using Unity.Entities;
using Unity.Burst;
using Unity.Mathematics;

[UpdateInGroup(typeof(SimulationSystemGroup))]
[BurstCompile]
public partial struct CharacterSelectionSystem : ISystem
{
    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<EndSimulationEntityCommandBufferSystem.Singleton>();
        state.RequireForUpdate<CharactersDatabase>();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        if (!SystemAPI.TryGetSingleton<GameState>(out var gameState))
            return;

        if (gameState.State != EGameState.Lobby)
            return;

        if (!SystemAPI.TryGetSingletonEntity<SelectCharacterRequest>(out var selectCharacterRequestEntity))
            return;

        var request = SystemAPI.GetComponent<SelectCharacterRequest>(selectCharacterRequestEntity);

        var ecbSingleton = SystemAPI.GetSingleton<EndSimulationEntityCommandBufferSystem.Singleton>();
        var ecb = ecbSingleton.CreateCommandBuffer(state.WorldUnmanaged);

        var databaseEntity = SystemAPI.GetSingletonEntity<CharactersDatabase>();
        var charactersBuffer = SystemAPI.GetBuffer<CharacterPrefabBufferElement>(databaseEntity);

        // SelectedCharacter is written by GameStateSync (managed) before the request is sent: this system only
        // replaces the current player, which PlayerSpawnerSystem respawns from SelectedCharacter at the same place.
        if (request.CharacterIndex >= 0 && request.CharacterIndex < charactersBuffer.Length
            && SystemAPI.TryGetSingletonEntity<Player>(out var currentPlayer))
        {
            var transform = SystemAPI.GetComponent<LocalTransform>(currentPlayer);
            state.EntityManager.DestroyEntity(currentPlayer);

            var forcePositionEntity = state.EntityManager.CreateEntity();
            state.EntityManager.AddComponentData(forcePositionEntity, new ForceSpawnPosition
            {
                Position = transform.Position,
                Rotation = transform.Rotation
            });
        }

        ecb.DestroyEntity(selectCharacterRequestEntity);
    }
}

/// <summary>
/// Force the respawn of a given entity at a given postion of kamasutra
/// </summary>
public struct ForceSpawnPosition : IComponentData
{
    public float3 Position;
    public quaternion Rotation;
}

/// <summary>
/// Marks a freshly spawned player as coming from a character swap (position/rotation preserved),
/// so the camera keeps its current orientation instead of re-seeding the 'up' vector to world up.
/// Consumed (removed) by the camera system on the first frame it sees the new player.
/// </summary>
public struct PreserveCameraOrientation : IComponentData { }
