using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Gives every IStableId asset (CharacterSO, AmuletSO, MetaUpgradeSO) its save Id from its own asset GUID, once: after
/// the import of such an asset, and from the menu Tools/Save/Assign Missing Stable Ids. An existing Id is never
/// rewritten, except a duplicate whose Id is not its own GUID (a Ctrl+D copy), reassigned with a warning. Assets sharing
/// an Id that is none's own GUID (lost .meta) are reported as an error, left to a human.
/// </summary>
public sealed class StableIdTool : AssetPostprocessor
{
    private static readonly string[] Filters = { "t:CharacterSO", "t:AmuletSO", "t:MetaUpgradeSO" };
    private static bool _scheduled;

    private readonly struct Entry
    {
        public readonly ScriptableObject Asset;
        public readonly string Guid;

        public Entry(ScriptableObject asset, string guid)
        {
            Asset = asset;
            Guid = guid;
        }
    }

    private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
    {
        if (_scheduled)
            return;
        foreach (string path in imported)
        {
            if (!path.EndsWith(".asset"))
                continue;
            System.Type type = AssetDatabase.GetMainAssetTypeAtPath(path);
            if (type == null || !typeof(IStableId).IsAssignableFrom(type))
                continue;
            // Not during the import itself: the AssetDatabase is not reliable there.
            _scheduled = true;
            EditorApplication.delayCall += RunScheduled;
            return;
        }
    }

    private static void RunScheduled()
    {
        _scheduled = false;
        string report = AssignAndVerify();
        if (!report.StartsWith("assigned=0 reassigned=0 conflicts=0"))
            Debug.Log("[StableIdTool] " + report);
    }

    [MenuItem("Tools/Save/Assign Missing Stable Ids")]
    private static void AssignFromMenu() => Debug.Log("[StableIdTool] " + AssignAndVerify());

    /// <summary>Assigns missing Ids, reassigns copies, reports conflicts. Returns "assigned=a reassigned=r conflicts=c total=t".</summary>
    public static string AssignAndVerify()
    {
        List<Entry> assets = LoadAll();
        int assigned = 0, reassigned = 0, conflicts = 0;

        foreach (var entry in assets)
        {
            if (!string.IsNullOrEmpty(((IStableId)entry.Asset).Id))
                continue;
            Write(entry);
            assigned++;
        }

        var byId = new Dictionary<string, List<Entry>>();
        foreach (var entry in assets)
        {
            string id = ((IStableId)entry.Asset).Id;
            if (!byId.TryGetValue(id, out var group))
                byId[id] = group = new List<Entry>();
            group.Add(entry);
        }

        foreach (var pair in byId)
        {
            if (pair.Value.Count < 2)
                continue;
            if (!pair.Value.Exists(e => e.Guid == pair.Key))
            {
                conflicts++;
                Debug.LogError($"[StableIdTool] Save Id '{pair.Key}' is shared by {pair.Value.Count} assets and is none's own GUID: decide by hand.", pair.Value[0].Asset);
                continue;
            }
            foreach (var entry in pair.Value)
            {
                if (entry.Guid == pair.Key)
                    continue;
                Debug.LogWarning($"[StableIdTool] '{entry.Asset.name}' carried the save Id of another asset (a copy): reassigned to its own GUID.", entry.Asset);
                Write(entry);
                reassigned++;
            }
        }

        return $"assigned={assigned} reassigned={reassigned} conflicts={conflicts} total={assets.Count}";
    }

    private static List<Entry> LoadAll()
    {
        var entries = new List<Entry>();
        var seen = new HashSet<string>();
        foreach (string filter in Filters)
        {
            foreach (string guid in AssetDatabase.FindAssets(filter))
            {
                if (!seen.Add(guid))
                    continue;
                var asset = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(guid)) as ScriptableObject;
                if (asset is IStableId)
                    entries.Add(new Entry(asset, guid));
            }
        }
        return entries;
    }

    private static void Write(Entry entry)
    {
        using (var serialized = new SerializedObject(entry.Asset))
        {
            serialized.FindProperty(StableIdUtils.FieldName).stringValue = entry.Guid;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
        EditorUtility.SetDirty(entry.Asset);
        AssetDatabase.SaveAssetIfDirty(entry.Asset);
    }
}
