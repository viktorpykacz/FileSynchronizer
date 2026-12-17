using Microsoft.Win32;

namespace FileSynchronizer.UI.Services;

/// <summary>
/// "Start with Windows": a value in HKCU\Software\Microsoft\Windows\CurrentVersion\Run that launches this exe
/// with <see cref="TrayArgument"/>, so the app starts hidden in the tray and only watches for USB drives.
/// </summary>
public static class AutostartService
{
    public const string TrayArgument = "--tray";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FileSynchronizer";

    private static string? ExecutablePath => Environment.ProcessPath;

    public static string? BuildCommand() => ExecutablePath == null ? null : $"\"{ExecutablePath}\" {TrayArgument}";

    /// <summary>True when autostart points at this exe (an entry left by a moved/old copy counts as off).</summary>
    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string value &&
               string.Equals(value, BuildCommand(), StringComparison.OrdinalIgnoreCase);
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (enabled)
        {
            var command = BuildCommand() ?? throw new InvalidOperationException("Nie można ustalić ścieżki programu.");
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        else if (key.GetValue(ValueName) != null)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    public static bool StartedInTray(IEnumerable<string> args) =>
        args.Any(a => string.Equals(a, TrayArgument, StringComparison.OrdinalIgnoreCase));
}
