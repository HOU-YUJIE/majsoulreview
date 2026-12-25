namespace MajsoulReview.Services;

public static class AppPaths
{
#if MAJSOULREVIEW_TEST
    public static string Root { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("MAJSOULREVIEW_TEST_ROOT")
            ?? throw new InvalidOperationException("请指定隔离测试目录。"));
#else
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MajsoulReview");
#endif

    public static string Images { get; } = Path.Combine(Root, "images");
    public static string Reviews { get; } = Path.Combine(Root, "reviews");
    public static string CardsFile { get; } = Path.Combine(Root, "cards.json");
    public static string SettingsFile { get; } = Path.Combine(Root, "settings.json");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Images);
        Directory.CreateDirectory(Reviews);
    }

    public static FileStream AcquireWriteLock()
    {
        Directory.CreateDirectory(Root);
        try
        {
            // The OS releases the handle on process exit, including after a crash.
            return File.Open(Path.Combine(Root, "app.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        {
            throw new IOException("雀魂错题集已在运行，请切换到已打开的窗口。", ex);
        }
    }
}
