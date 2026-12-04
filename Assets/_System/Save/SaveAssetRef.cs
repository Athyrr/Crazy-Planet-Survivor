using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Scripting;

/// <summary>Designates a data asset in a save: Id is authoritative; Name is written for humans and never read back.</summary>
[Preserve]
[JsonObject(MemberSerialization.OptIn)]
public sealed class SaveAssetRef
{
    [JsonProperty("id")] public string Id;
    [JsonProperty("name")] public string Name;

    [Preserve]
    public SaveAssetRef() { }

    public SaveAssetRef(string id, string name)
    {
        Id = id;
        Name = name;
    }

    /// <summary>A reference to <paramref name="asset"/>, or null for no asset.</summary>
    public static SaveAssetRef From<T>(T asset) where T : ScriptableObject, IStableId
        => asset == null ? null : new SaveAssetRef(asset.Id, asset.name);

    /// <summary>True when this reference designates <paramref name="asset"/> (same non-empty Id).</summary>
    public bool Is<T>(T asset) where T : ScriptableObject, IStableId
        => asset != null && !string.IsNullOrEmpty(Id) && Id == asset.Id;
}
