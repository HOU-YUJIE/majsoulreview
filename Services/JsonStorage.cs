using System.Text.Json;

namespace MajsoulReview.Services;

public static class JsonStorage
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static T Load<T>(string path, T fallback)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new JsonException();
        }
        catch (FileNotFoundException)
        {
            return fallback;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"无法解析 {path}，原文件已保留。请检查文件或从备份恢复。", ex);
        }
    }

    public static void Save<T>(string path, T value) =>
        AtomicFile.Write(path, stream => Write(stream, value));

    internal static void Write<T>(Stream stream, T value) => JsonSerializer.Serialize(stream, value, Options);
}

internal static class AtomicFile
{
    public static void Write(string path, Action<Stream> write)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temp = Path.Combine(parent, $".{Guid.NewGuid():N}.tmp");
        var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
