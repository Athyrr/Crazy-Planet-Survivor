using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;

/// <summary>
/// One saveable part of a save slot, stored under its own key and version in the file. A concrete section is sealed,
/// declares [SaveSection("key", version: n)] and [Preserve] (class and parameterless constructor), keeps its state in
/// private [JsonProperty] fields, and exposes methods that validate, modify, then call MarkDirty(). No other code
/// modifies a section's fields.
/// </summary>
public abstract class SaveSection
{
    private SaveData _owner;

    /// <summary>The save this section belongs to.</summary>
    protected SaveData Owner => _owner;

    internal void Attach(SaveData owner) => _owner = owner;

    /// <summary>Puts the section in its new-save state. Called when a save is created, and before reading the
    /// section's block (so a missing block or field keeps its new-save value).</summary>
    public virtual void OnNewSave(SaveDefaults defaults) { }

    /// <summary>Upgrades, in place, the raw data block of an older version of this section before it is read.</summary>
    public virtual void Migrate(int fromVersion, JObject data) { }

    /// <summary>Marks the save as changed: projected into GameState at once, written to disk at the end of the frame.</summary>
    protected void MarkDirty() => _owner?.NotifyChanged();
}

/// <summary>Declares the key and the current version of a save section in the file.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SaveSectionAttribute : Attribute
{
    public string Key { get; }
    public int Version { get; }

    public SaveSectionAttribute(string key, int version)
    {
        Key = key;
        Version = version;
    }
}

/// <summary>Every concrete section of the game assembly, found once by reflection (TypeCache is editor-only).</summary>
public static class SaveSectionRegistry
{
    /// <summary>Reserved for the run in progress: no section may use it; a block under it is kept as-is.</summary>
    public const string ReservedRunKey = "run";

    public readonly struct Entry
    {
        public readonly Type Type;
        public readonly string Key;
        public readonly int Version;

        public Entry(Type type, string key, int version)
        {
            Type = type;
            Key = key;
            Version = version;
        }
    }

    private static List<Entry> _entries;

    /// <summary>Concrete sections, sorted by key.</summary>
    public static IReadOnlyList<Entry> Entries => _entries ??= Discover();

    private static List<Entry> Discover()
    {
        var entries = new List<Entry>();
        var keys = new HashSet<string>();
        foreach (Type type in typeof(SaveSection).Assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(SaveSection).IsAssignableFrom(type))
                continue;
            var attribute = type.GetCustomAttribute<SaveSectionAttribute>();
            if (attribute == null)
                throw new InvalidOperationException($"[SaveSection] {type.Name} has no [SaveSection] attribute.");
            if (attribute.Key == ReservedRunKey)
                throw new InvalidOperationException($"[SaveSection] {type.Name} uses the reserved key '{ReservedRunKey}'.");
            if (!keys.Add(attribute.Key))
                throw new InvalidOperationException($"[SaveSection] Key '{attribute.Key}' is declared twice ({type.Name}).");
            entries.Add(new Entry(type, attribute.Key, attribute.Version));
        }
        entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return entries;
    }
}
