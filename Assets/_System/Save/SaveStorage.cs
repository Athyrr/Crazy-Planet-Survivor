using System;
using System.IO;
using UnityEngine;

public enum SaveLoadStatus { Empty, Loaded, LoadedFromBackup, Damaged }

/// <summary>
/// Files of the three slots under one root: slot_n/save.json, its backup save.bak.json (the previous write), and
/// save.corrupt.json (an unreadable save.json set aside before anything could turn it into the backup). Nothing is
/// overwritten without a write or a delete asked by the game.
/// </summary>
public sealed class SaveStorage
{
    public const int SlotCount = 3;
    public const string FileName = "save.json";
    public const string BackupFileName = "save.bak.json";
    public const string CorruptFileName = "save.corrupt.json";

    public string Root { get; }

    /// <summary>Successful writes since creation.</summary>
    public int WriteCount { get; private set; }

    public SaveStorage(string root)
    {
        Root = root;
    }

    public static string DefaultRoot => Path.Combine(Application.persistentDataPath, "Saves");

    public string SlotDirectory(int slot) => Path.Combine(Root, "slot_" + slot);
    public string SavePath(int slot) => Path.Combine(SlotDirectory(slot), FileName);
    public string BackupPath(int slot) => Path.Combine(SlotDirectory(slot), BackupFileName);
    public string CorruptPath(int slot) => Path.Combine(SlotDirectory(slot), CorruptFileName);

    /// <summary>
    /// Reads a slot: save.json, else the backup. A file of a newer format, or one that could not be read at all (I/O
    /// error, logged), makes the slot Damaged without trying the backup and without touching anything.
    /// With <paramref name="setAsideCorrupt"/>, an unreadable save.json is moved to save.corrupt.json when the backup is
    /// used, so the next write cannot make the corrupt file the backup.
    /// </summary>
    public SaveLoadStatus Load(int slot, SaveDefaults defaults, bool setAsideCorrupt, out SaveData data)
        => Load(slot, defaults, setAsideCorrupt, out data, out _);

    // readFailed: the slot is Damaged only because a file could not be read at all; its content was never seen.
    private SaveLoadStatus Load(int slot, SaveDefaults defaults, bool setAsideCorrupt, out SaveData data, out bool readFailed)
    {
        data = null;
        readFailed = false;
        string main = SavePath(slot);
        string backup = BackupPath(slot);
        bool hasMain = File.Exists(main);
        bool hasBackup = File.Exists(backup);
        if (!hasMain && !hasBackup)
            return SaveLoadStatus.Empty;

        if (hasMain)
        {
            var status = TryRead(main, defaults, out data, out bool mainIoFailed);
            if (status == SaveParseStatus.Ok)
                return SaveLoadStatus.Loaded;
            data = null;
            // An unread file says nothing about its content: never fall back on the backup or move anything.
            if (mainIoFailed || status == SaveParseStatus.TooNew)
            {
                readFailed = mainIoFailed;
                return SaveLoadStatus.Damaged;
            }
        }

        bool backupIoFailed = false;
        if (!hasBackup || TryRead(backup, defaults, out data, out backupIoFailed) != SaveParseStatus.Ok)
        {
            data = null;
            readFailed = backupIoFailed;
            return SaveLoadStatus.Damaged;
        }

        if (hasMain && setAsideCorrupt)
        {
            try
            {
                File.Copy(main, CorruptPath(slot), true);
                File.Delete(main);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SaveStorage] Could not set aside the unreadable {main}: {e.Message}");
                data = null;
                return SaveLoadStatus.Damaged;
            }
        }
        return SaveLoadStatus.LoadedFromBackup;
    }

    /// <summary>Writes a slot atomically, the previous save.json becoming save.bak.json. False on failure (error
    /// logged), previous files intact.</summary>
    public bool Write(int slot, SaveData data)
    {
        try
        {
            AtomicFile.Write(SavePath(slot), data.ToJson(), BackupPath(slot));
            WriteCount++;
            return true;
        }
        catch (Exception e)
        {
            Debug.LogError($"[SaveStorage] Writing slot {slot} failed: {e.Message}");
            return false;
        }
    }

    /// <summary>Deletes the slot folder and everything in it.</summary>
    public bool Delete(int slot)
    {
        try
        {
            string directory = SlotDirectory(slot);
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
            return true;
        }
        catch (Exception e)
        {
            Debug.LogError($"[SaveStorage] Deleting slot {slot} failed: {e.Message}");
            return false;
        }
    }

    /// <summary>The card of a slot, read without modifying any file. A slot whose files could not be read at all is
    /// SaveSlot.Unread, told apart from damaged content.</summary>
    public SaveSlot ReadSlot(int slot, SaveCatalog catalog)
    {
        var status = Load(slot, catalog != null ? catalog.Defaults : null, false, out var data, out bool readFailed);
        switch (status)
        {
            case SaveLoadStatus.Empty:
                return SaveSlot.Empty(slot);
            case SaveLoadStatus.Damaged:
                return readFailed ? SaveSlot.Unread(slot) : SaveSlot.Damaged(slot);
            default:
                return SaveSlot.Valid(slot, data, status == SaveLoadStatus.LoadedFromBackup, catalog);
        }
    }

    /// <summary>Parses a file. <paramref name="ioFailed"/> is true when the file could not be read at all (locked,
    /// permissions): its content was never seen, so it says nothing about the file being corrupt.</summary>
    private static SaveParseStatus TryRead(string path, SaveDefaults defaults, out SaveData data, out bool ioFailed)
    {
        data = null;
        ioFailed = false;
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception e)
        {
            Debug.LogError($"[SaveStorage] Could not read {path}: {e.Message}");
            ioFailed = true;
            return SaveParseStatus.Unreadable;
        }
        return SaveData.TryParse(json, defaults, out data);
    }
}
