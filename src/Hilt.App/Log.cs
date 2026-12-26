namespace Hilt.App;

/// <summary>A small text log on this computer only. It starts over at half a megabyte and keeps one older file.</summary>
public sealed class Log(string path)
{
    private const long MaxSize = 512 * 1024;
    private readonly Lock _gate = new();

    public string Folder => Path.GetDirectoryName(path)!;

    public void Write(string message)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                if (new FileInfo(path) is { Exists: true, Length: > MaxSize }) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
