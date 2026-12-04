using System.IO;
using System.Text;

/// <summary>Writes a file through a temporary file in the same folder, then a replace: an interruption leaves either
/// the previous content or the new one, never half of it.</summary>
public static class AtomicFile
{
    public const string TempSuffix = ".tmp";

    /// <param name="backupPath">Receives the previous content when the file existed; null for no backup.</param>
    /// <exception cref="IOException">On failure; the previous file is left intact.</exception>
    public static void Write(string path, string content, string backupPath)
    {
        string directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string temp = path + TempSuffix;
        byte[] bytes = new UTF8Encoding(false).GetBytes(content);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }

        // File.Replace needs an existing target: the very first write is a move.
        if (File.Exists(path))
            File.Replace(temp, path, backupPath, true);
        else
            File.Move(temp, path);
    }
}
