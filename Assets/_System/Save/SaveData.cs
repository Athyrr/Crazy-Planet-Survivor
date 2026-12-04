using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

public enum SaveParseStatus { Ok, Unreadable, TooNew }

/// <summary>
/// The content of one save slot: one instance of every registered section, plus the blocks this version of the game
/// does not read — unknown keys, the reserved "run" key, sections written by a newer version — kept verbatim and
/// written back unchanged.
/// </summary>
public sealed class SaveData
{
    /// <summary>Version of the envelope; a file with a greater "format" is refused.</summary>
    public const int FormatVersion = 1;

    private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
    {
        TypeNameHandling = TypeNameHandling.None,
        ObjectCreationHandling = ObjectCreationHandling.Replace,
        DateTimeZoneHandling = DateTimeZoneHandling.Utc,
        DateParseHandling = DateParseHandling.None,
        Culture = CultureInfo.InvariantCulture,
    };

    private readonly Dictionary<Type, SaveSection> _sections = new Dictionary<Type, SaveSection>();
    private readonly Dictionary<string, JObject> _kept = new Dictionary<string, JObject>();

    /// <summary>Incremented on every change.</summary>
    public int Revision { get; private set; }

    /// <summary>Changed since the last write.</summary>
    public bool IsDirty { get; private set; }

    /// <summary>Raised on every change (MarkDirty of any section).</summary>
    public event Action Changed;

    public IEnumerable<SaveSection> Sections => _sections.Values;

    private SaveData() { }

    public T Get<T>() where T : SaveSection => (T)_sections[typeof(T)];

    /// <summary>A new save: every section in its new-save state.</summary>
    public static SaveData CreateNew(SaveDefaults defaults)
    {
        var data = new SaveData();
        foreach (var entry in SaveSectionRegistry.Entries)
            data.Add(entry, NewSection(entry, defaults));
        return data;
    }

    internal void NotifyChanged()
    {
        Revision++;
        IsDirty = true;
        Changed?.Invoke();
    }

    internal void ClearDirty() => IsDirty = false;

    public string ToJson()
    {
        var serializer = JsonSerializer.Create(JsonSettings);
        var sections = new JObject();
        foreach (var entry in SaveSectionRegistry.Entries)
        {
            if (_kept.TryGetValue(entry.Key, out var kept))
            {
                sections[entry.Key] = kept;
                continue;
            }
            sections[entry.Key] = new JObject
            {
                ["version"] = entry.Version,
                ["data"] = JObject.FromObject(_sections[entry.Type], serializer),
            };
        }
        foreach (var pair in _kept)
        {
            if (sections[pair.Key] == null)
                sections[pair.Key] = pair.Value;
        }
        var root = new JObject
        {
            ["format"] = FormatVersion,
            ["sections"] = sections,
        };
        return root.ToString(Formatting.Indented);
    }

    /// <summary>Reads a save file's text. Unreadable: not JSON, no integer "format", no "sections" object, an integer
    /// "version" out of range, or a section object whose data does not fit its section. TooNew: "format" greater than
    /// FormatVersion. A missing section, or a known block that is not an object (or has no data object), takes its
    /// new-save state; a section block of a newer version is kept verbatim and the section takes its new-save state.</summary>
    public static SaveParseStatus TryParse(string json, SaveDefaults defaults, out SaveData data)
    {
        data = null;
        JObject root;
        try
        {
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                root = JObject.Load(reader);
        }
        catch (Exception)
        {
            return SaveParseStatus.Unreadable;
        }

        if (!(root["format"] is JValue format) || format.Type != JTokenType.Integer)
            return SaveParseStatus.Unreadable;
        if (!TryReadInt(format, out int formatValue))
            return SaveParseStatus.Unreadable;
        if (formatValue > FormatVersion)
            return SaveParseStatus.TooNew;
        if (!(root["sections"] is JObject sections))
            return SaveParseStatus.Unreadable;

        // A null in the file never replaces a field: fields keep their new-save value (a collection may not be empty there).
        var populateSerializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            TypeNameHandling = TypeNameHandling.None,
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            NullValueHandling = NullValueHandling.Ignore,
            DateTimeZoneHandling = DateTimeZoneHandling.Utc,
            DateParseHandling = DateParseHandling.None,
            Culture = CultureInfo.InvariantCulture,
        });
        var result = new SaveData();
        var known = new HashSet<string>();
        foreach (var entry in SaveSectionRegistry.Entries)
        {
            known.Add(entry.Key);
            var section = NewSection(entry, defaults);
            if (sections[entry.Key] is JObject block)
            {
                int version = 0;
                if (block["version"] != null && block["version"].Type == JTokenType.Integer
                    && !TryReadInt(block["version"], out version))
                    return SaveParseStatus.Unreadable;
                if (version > entry.Version)
                {
                    result._kept[entry.Key] = block;
                }
                else if (block["data"] is JObject blockData)
                {
                    try
                    {
                        if (version < entry.Version)
                            section.Migrate(version, blockData);
                        populateSerializer.Populate(blockData.CreateReader(), section);
                    }
                    catch (Exception)
                    {
                        return SaveParseStatus.Unreadable;
                    }
                }
            }
            result.Add(entry, section);
        }

        foreach (var pair in sections)
        {
            if (!known.Contains(pair.Key) && pair.Value is JObject unknown)
                result._kept[pair.Key] = unknown;
        }

        data = result;
        return SaveParseStatus.Ok;
    }

    private static bool TryReadInt(JToken token, out int value)
    {
        value = 0;
        try
        {
            value = (int)token;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static SaveSection NewSection(SaveSectionRegistry.Entry entry, SaveDefaults defaults)
    {
        var section = (SaveSection)Activator.CreateInstance(entry.Type);
        section.OnNewSave(defaults);
        return section;
    }

    private void Add(SaveSectionRegistry.Entry entry, SaveSection section)
    {
        section.Attach(this);
        _sections[entry.Type] = section;
    }
}
