using System.IO;
using System.Windows;
using FileSynchronizer.Core.Diagnostics;

namespace FileSynchronizer.UI;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "FileSynchronizer",
        "app.log");

    /// <summary>app.log - shared by the UI (<see cref="Log"/>) and Core (<see cref="SyncLog"/>), one writer with a lock.</summary>
    public static FileSyncLog LogFile { get; } = new(LogPath);

    public static void Log(string message) => LogFile.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}");

    protected override void OnStartup(StartupEventArgs e)
    {
        Log("App OnStartup beginning...");

        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            Log($"Unhandled AppDomain Exception: {args.ExceptionObject}");
        };

        DispatcherUnhandledException += (sender, args) =>
        {
            Log($"Unhandled Dispatcher Exception: {args.Exception}");
            MessageBox.Show($"Wystąpił błąd:\n{args.Exception}", "Błąd FileSynchronizer", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        base.OnStartup(e);
        Log("App OnStartup base completed.");
    }
}
