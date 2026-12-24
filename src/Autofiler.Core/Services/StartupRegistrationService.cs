using Microsoft.Win32;

namespace Autofiler.Core.Services;

public sealed class StartupRegistrationService
{
    private const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string DefaultValueName = "AutofilerII";

    private readonly string _runKeyPath;
    private readonly string _valueName;

    public StartupRegistrationService(string runKeyPath = DefaultRunKeyPath, string valueName = DefaultValueName)
    {
        _runKeyPath = runKeyPath;
        _valueName = valueName;
    }

    public static string BuildStartupCommand(string executablePath, string? extraArguments = null) =>
        string.IsNullOrWhiteSpace(extraArguments)
            ? $"\"{executablePath}\" --minimized"
            : $"\"{executablePath}\" {extraArguments.Trim()} --minimized";

    public bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath);
            return key?.GetValue(_valueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public (bool Success, string Message) Register(string executablePath, string? extraArguments = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(executablePath))
                return (false, "Executable path is empty.");

            using var key = Registry.CurrentUser.CreateSubKey(_runKeyPath);
            key.SetValue(_valueName, BuildStartupCommand(executablePath, extraArguments));
            return (true, "Autofiler II will start automatically minimized to the system tray.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not enable Start with Windows: {ex.Message}");
        }
    }

    public (bool Success, string Message) Unregister()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: true);
            key?.DeleteValue(_valueName, throwOnMissingValue: false);
            return (true, "Disabled starting Autofiler II with Windows.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not disable Start with Windows: {ex.Message}");
        }
    }
}
