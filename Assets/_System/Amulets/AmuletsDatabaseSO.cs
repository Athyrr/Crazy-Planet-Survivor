using UnityEngine;

[CreateAssetMenu(fileName = "AmuletDatabase", menuName = "Survivor/Databases/Amulets")]
public class AmuletsDatabaseSO : ScriptableObject
{
    public AmuletSO[] Amulets;

    /// <summary>Index of the amulet whose save Id is <paramref name="id"/>, or -1.</summary>
    public int IndexOfId(string id) => StableIdUtils.IndexOf(Amulets, id);

    /// <summary>The amulet whose save Id is <paramref name="id"/>, or null.</summary>
    public AmuletSO GetById(string id)
    {
        int index = IndexOfId(id);
        return index >= 0 ? Amulets[index] : null;
    }

#if UNITY_EDITOR
    [EasyButtons.Button("Populate (find all Amulets)")]
    public void Populate()
    {
        Amulets = DatabaseAutoPopulateUtils.FindAllAssets<AmuletSO>();
        DatabaseAutoPopulateUtils.Save(this);
        StableIdUtils.Validate(Amulets, this);
        Debug.Log($"[{name}] Populated {Amulets.Length} amulets.", this);
    }
#endif
}
