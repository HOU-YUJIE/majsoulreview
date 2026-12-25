using System.Windows;
using MajsoulReview.Services;

namespace MajsoulReview;

public partial class App : Application
{
    private FileStream? _writeLock;

    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _writeLock = AppPaths.AcquireWriteLock();
            new MainWindow().Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "雀魂错题集无法启动", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _writeLock?.Dispose();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(
        object sender,
        System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"程序遇到未处理错误：\n\n{e.Exception.Message}",
            "雀魂错题集",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
