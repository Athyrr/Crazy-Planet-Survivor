using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// Player-facing settings shared by the three save slots, stored in persistentDataPath/settings.json (the former
/// PlayerPrefs values are not carried over). Holds the three audio volumes of the Settings panel. A change is kept in
/// memory and written when the Settings panel closes and when the application quits, never on every slider step.
///
/// <para><b>Master</b> is applied immediately to <see cref="AudioListener.volume"/> (and re-applied at startup).
/// <b>Music</b> and <b>SFX</b> are exposed via <see cref="Changed"/>.</para>
/// </summary>
public static class GameSettings
{
    public const int FormatVersion = 1;

    public static event Action Changed;

    private static float _master = 1f;
    private static float _music = 1f;
    private static float _sfx = 1f;
    private static bool _loaded;
    private static bool _dirty;
    private static string _filePath;

    /// <summary>persistentDataPath/settings.json. Assigning it forgets the values in memory (they are read again from
    /// the new file); null restores the default path.</summary>
    public static string FilePath
    {
        get => _filePath ??= Path.Combine(Application.persistentDataPath, "settings.json");
        set
        {
            _filePath = value;
            _loaded = false;
            _dirty = false;
        }
    }

    public static float MasterVolume
    {
        get { EnsureLoaded(); return _master; }
        set => Set(ref _master, value);
    }

    public static float MusicVolume
    {
        get { EnsureLoaded(); return _music; }
        set => Set(ref _music, value);
    }

    public static float SfxVolume
    {
        get { EnsureLoaded(); return _sfx; }
        set => Set(ref _sfx, value);
    }

    /// <summary>Pushes the current values to the actual audio output. Called on every change and once at startup.</summary>
    public static void Apply()
    {
        AudioListener.volume = MasterVolume;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void ApplyOnStartup()
    {
        Application.quitting -= OnQuitting;
        Application.quitting += OnQuitting;
        Apply();
    }

    private static void OnQuitting() => Flush();

    /// <summary>Writes settings.json when a value changed since the last write. False when there is nothing to write or
    /// on failure (error logged, previous file intact).</summary>
    public static bool Flush()
    {
        if (!_dirty)
            return false;
        try
        {
            var json = new JObject
            {
                ["format"] = FormatVersion,
                ["masterVolume"] = _master,
                ["musicVolume"] = _music,
                ["sfxVolume"] = _sfx,
            };
            AtomicFile.Write(FilePath, json.ToString(Formatting.Indented), null);
            _dirty = false;
            return true;
        }
        catch (Exception e)
        {
            Debug.LogError($"[GameSettings] Writing {FilePath} failed: {e.Message}");
            return false;
        }
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
            return;
        _loaded = true;
        _master = 1f;
        _music = 1f;
        _sfx = 1f;
        string path = FilePath;
        if (!File.Exists(path))
            return;
        try
        {
            var json = JObject.Parse(File.ReadAllText(path));
            _master = ReadVolume(json, "masterVolume");
            _music = ReadVolume(json, "musicVolume");
            _sfx = ReadVolume(json, "sfxVolume");
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[GameSettings] {path} is unreadable ({e.Message}): default volumes are used.");
        }
    }

    private static float ReadVolume(JObject json, string key)
    {
        JToken token = json[key];
        if (token == null || (token.Type != JTokenType.Float && token.Type != JTokenType.Integer))
            return 1f;
        return Mathf.Clamp01((float)token);
    }

    private static void Set(ref float field, float value)
    {
        EnsureLoaded();
        value = Mathf.Clamp01(value);
        if (Mathf.Approximately(field, value))
            return;

        field = value;
        _dirty = true;

        Apply();
        Changed?.Invoke();
    }
}
