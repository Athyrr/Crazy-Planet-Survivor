using UnityEngine;

[CreateAssetMenu(menuName = "Survivor/Amulets/Amulet", fileName = "AmuletSO")]
public class AmuletSO : ScriptableObject, IStableId
{
    [Header("Save")]
    [SerializeField]
    [Tooltip("Stable save Id, assigned once from this asset's GUID (Tools/Save/Assign Missing Stable Ids). Never edit it: saves designate this amulet by it.")]
    private string _id;

    /// <summary>Stable save Id (see IStableId).</summary>
    public string Id => _id;

    [Header("UI Info")]
    public string DisplayName;  
    [TextArea(2,4)] 
    public string Description;  
    public GameObject UIPrefab;
    public Sprite Icon; 
    
    [Header("Cost")]
    public ResourceCost[] PurchaseCost;  

    [Header("Effects")]
    public AmuletModifier[] Modifiers;

}

[System.Serializable]
public struct AmuletModifier
{
    public EUpgradeType UpgradeType;
    public ECharacterStat CharacterStat;
    public ESpellStat SpellStat;
    public ESpellTag SpellTags;
    public ESpellID SpellID;
    public float Value;
}