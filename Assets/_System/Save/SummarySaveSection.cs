using System;
using Newtonsoft.Json;
using UnityEngine.Scripting;

/// <summary>Slot card summary. Play time and last-played date change continuously: they never mark the save dirty;
/// SaveManager folds them in on every write.</summary>
[Preserve]
[SaveSection("summary", version: 1)]
[JsonObject(MemberSerialization.OptIn)]
public sealed class SummarySaveSection : SaveSection
{
    [JsonProperty("createdAt")] private DateTime _createdAt;
    [JsonProperty("lastPlayedAt")] private DateTime _lastPlayedAt;
    [JsonProperty("playTimeSeconds")] private long _playTimeSeconds;

    [Preserve]
    public SummarySaveSection() { }

    public DateTime CreatedAt => _createdAt;
    public DateTime LastPlayedAt => _lastPlayedAt;
    public long PlayTimeSeconds => _playTimeSeconds;

    public override void OnNewSave(SaveDefaults defaults)
    {
        _createdAt = DateTime.UtcNow;
        _lastPlayedAt = _createdAt;
        _playTimeSeconds = 0;
    }

    /// <summary>Adds elapsed play time and stamps the last-played date, without marking the save dirty.</summary>
    public void RecordPlaySession(long elapsedSeconds, DateTime utcNow)
    {
        if (elapsedSeconds > 0)
            _playTimeSeconds += elapsedSeconds;
        _lastPlayedAt = utcNow;
    }
}
