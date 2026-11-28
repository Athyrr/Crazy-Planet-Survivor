using UnityEditor;

/// <summary>
/// Keeps every CharacterSO that has a Parent written with its resolved values (spec personnage-ingenieur §4): the lobby
/// shop reads the raw asset at runtime. On any CharacterSO property change, after the current editor event, every
/// child character is rewritten where a value differs (fixed point: no dirty loop) and saved on its own. Roots
/// (characters without a Parent) are never opened for writing.
/// </summary>
[InitializeOnLoad]
public static class CharacterInheritanceSync
{
    private static bool _scheduled;
    private static bool _syncing;

    static CharacterInheritanceSync()
    {
        ObjectChangeEvents.changesPublished += OnChangesPublished;
    }

    private static void OnChangesPublished(ref ObjectChangeEventStream stream)
    {
        if (_syncing || _scheduled)
            return;
        for (int i = 0; i < stream.length; i++)
        {
            if (stream.GetEventType(i) != ObjectChangeKind.ChangeAssetObjectProperties)
                continue;
            stream.GetChangeAssetObjectPropertiesEvent(i, out var change);
            string path = AssetDatabase.GUIDToAssetPath(change.guid);
            if (AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(CharacterSO))
                continue;
            _scheduled = true;
            EditorApplication.delayCall += RunScheduled;
            return;
        }
    }

    private static void RunScheduled()
    {
        _scheduled = false;
        SyncAll();
    }

    /// <summary>Rewrites every child CharacterSO whose inherited values are stale. Returns the number rewritten.</summary>
    public static int SyncAll()
    {
        if (_syncing)
            return 0;
        _syncing = true;
        int written = 0;
        try
        {
            foreach (string guid in AssetDatabase.FindAssets("t:CharacterSO"))
            {
                var character = AssetDatabase.LoadAssetAtPath<CharacterSO>(AssetDatabase.GUIDToAssetPath(guid));
                if (character == null || character.Parent == null)
                    continue;
                if (!DefinitionResolver.WriteResolvedInto(character))
                    continue;
                EditorUtility.SetDirty(character);
                AssetDatabase.SaveAssetIfDirty(character);
                written++;
            }
        }
        finally
        {
            _syncing = false;
        }
        return written;
    }
}
