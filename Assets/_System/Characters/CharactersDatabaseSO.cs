using UnityEngine;

[CreateAssetMenu(fileName = "CharactersDatabase", menuName = "Survivor/Databases/Characters")]
public class CharactersDatabaseSO : ScriptableObject
{
    public CharacterSO[] Characters;

    /// <summary>Index of the character whose save Id is <paramref name="id"/>, or -1.</summary>
    public int IndexOfId(string id) => StableIdUtils.IndexOf(Characters, id);

    /// <summary>The character whose save Id is <paramref name="id"/>, or null.</summary>
    public CharacterSO GetById(string id)
    {
        int index = IndexOfId(id);
        return index >= 0 ? Characters[index] : null;
    }

#if UNITY_EDITOR
    [EasyButtons.Button("Populate (find all Characters)")]
    public void Populate()
    {
        Characters = DatabaseAutoPopulateUtils.FindAllAssets<CharacterSO>();
        DatabaseAutoPopulateUtils.Save(this);
        StableIdUtils.Validate(Characters, this);
        Debug.Log($"[{name}] Populated {Characters.Length} characters.", this);
    }
#endif
}
