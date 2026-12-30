namespace DmmCover;

public static class AppLog
{
    private static readonly object _lock = new();
    private static readonly string _path = Path.Combine(AppContext.BaseDirectory, "dmmcover.log");

    public static void Write(string msg)
    {
        try
        {
            lock (_lock)
                File.AppendAllText(_path, $"[{DateTime.Now:HH:mm:ss}] {msg}\n");
        }
        catch { }
    }

    public static void Error(string where, Exception ex) => Write($"ERROR {where}: {ex}");
}
