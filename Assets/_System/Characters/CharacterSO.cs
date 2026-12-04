using UnityEngine;

/// <summary>Can inherit from a parent CharacterSO; the editor writes inherited values into this asset
/// (CharacterInheritanceSync), so runtime readers of the raw asset (lobby shop) see resolved values.</summary>
[CreateAssetMenu(fileName = "NewCharacterData", menuName = "Survivor/Characters/Character Data")]
public class CharacterSO : InheritableDefinitionSO<CharacterSO>, IStableId
{
    /// <summary>Identity, save Id, price, prefabs and dash always belong to this character, never to its parent; every
    /// other field (core stats one by one, spells, pools, affinities) can come from the parent.</summary>
    public override bool IsAlwaysOwn(string path) =>
        path == StableIdUtils.FieldName ||
        path == nameof(DisplayName) || path == nameof(Icon) || path == nameof(Description) ||
        path == nameof(PurchaseCost) || path == nameof(GamePrefab) || path == nameof(UIPrefab) || path == nameof(Dash);

    [Header("Save")]
    [SerializeField]
    [Tooltip("Stable save Id, assigned once from this asset's GUID (Tools/Save/Assign Missing Stable Ids). Never edit it: saves designate this character by it.")]
    private string _id;

    /// <summary>Stable save Id (see IStableId).</summary>
    public string Id => _id;

    [Header("UI")]
    [SerializeField] [Tooltip("The GameObject prefab that will be used for UI. Only renderer")]
    public GameObject UIPrefab;
    
    [Header("Model")]
    [SerializeField]
    [Tooltip("The GameObject prefab that will be baked into an Entity. Must have Authoring components.")]
    public GameObject GamePrefab;
    
    [Header("Upgrades")] [Tooltip("Character stats upgrades pool.")]
    public UpgradesDatabaseSO StatsUpgradesPool;

    [Tooltip("Character spell upgrades pool. Includes unlocks and upgrades.")]
    public UpgradesDatabaseSO SpellUpgradesPool;


    [Header("Spells")] [Tooltip("Character initial spells")]
    public SpellSO[] InitialSpells;

    [Header("Cost")] [Tooltip("Resources required to purchase this character.")]
    public ResourceCost[] PurchaseCost;

    [Header("Statistics")] [Tooltip("Character base stats")]
    public CoreStats coreStats;

    [Header("Affinities")]
    [Tooltip("Run cards reaching these spell tags or character stats give this character more: continuous stats " +
             "only, gains only, the best entry wins. One or two per character, matching its theme.")]
    public CharacterAffinityEntry[] Affinities;

    [Header("Settings Domains")]
    [Tooltip("This character's Dash tuning. Discovered automatically by the Settings Browser window.")]
    public DashSO Dash;
}