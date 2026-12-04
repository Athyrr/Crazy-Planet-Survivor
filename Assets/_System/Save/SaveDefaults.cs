using UnityEngine;

/// <summary>What a new save starts with — unlocked characters and amulets, selected character — and the fallback
/// when a saved selection no longer resolves. Assets, never database indices.</summary>
[CreateAssetMenu(fileName = "SaveDefaults", menuName = "Survivor/Save/Save Defaults")]
public sealed class SaveDefaults : ScriptableObject
{
    [Tooltip("Selected in a new save, and selected instead of a saved character that no longer exists or is locked. Always unlocked.")]
    public CharacterSO DefaultCharacter;

    [Tooltip("Unlocked in a new save (the default character is unlocked even when missing here).")]
    public CharacterSO[] StartingCharacters = new CharacterSO[0];

    [Tooltip("Unlocked in a new save.")]
    public AmuletSO[] StartingAmulets = new AmuletSO[0];
}
