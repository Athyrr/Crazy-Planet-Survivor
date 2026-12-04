using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A data asset designated in save files by a stable text Id instead of its position in a database. The Id is
/// assigned once from the asset's own GUID by StableIdTool (editor) and never changed afterwards.
/// </summary>
public interface IStableId
{
    string Id { get; }
}

public static class StableIdUtils
{
    /// <summary>Serialized field holding the Id on every IStableId asset.</summary>
    public const string FieldName = "_id";

    /// <summary>Index of the first entry whose Id is <paramref name="id"/>, or -1 (also for a null or empty id).</summary>
    public static int IndexOf<T>(IReadOnlyList<T> items, string id) where T : Object, IStableId
    {
        if (items == null || string.IsNullOrEmpty(id))
            return -1;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] != null && items[i].Id == id)
                return i;
        }
        return -1;
    }

    /// <summary>Ids carried by more than one entry, each listed once. Empty Ids are ignored.</summary>
    public static List<string> FindDuplicateIds<T>(IReadOnlyList<T> items) where T : Object, IStableId
    {
        var duplicates = new List<string>();
        if (items == null)
            return duplicates;
        var seen = new HashSet<string>();
        foreach (var item in items)
        {
            if (item == null || string.IsNullOrEmpty(item.Id))
                continue;
            if (!seen.Add(item.Id) && !duplicates.Contains(item.Id))
                duplicates.Add(item.Id);
        }
        return duplicates;
    }

    /// <summary>Logs an error per missing Id and per duplicate Id. True when every entry has a unique Id.</summary>
    public static bool Validate<T>(IReadOnlyList<T> items, Object context) where T : Object, IStableId
    {
        if (items == null)
            return true;
        bool valid = true;
        foreach (var item in items)
        {
            if (item != null && string.IsNullOrEmpty(item.Id))
            {
                Debug.LogError($"[StableId] '{item.name}' has no save Id (menu Tools/Save/Assign Missing Stable Ids).", item);
                valid = false;
            }
        }
        foreach (string id in FindDuplicateIds(items))
        {
            Debug.LogError($"[StableId] Save Id '{id}' is carried by several assets of '{(context != null ? context.name : "?")}'.", context);
            valid = false;
        }
        return valid;
    }
}
