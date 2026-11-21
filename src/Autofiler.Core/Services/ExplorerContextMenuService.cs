using Microsoft.Win32;

namespace Autofiler.Core.Services;

public sealed class ExplorerContextMenuService
{
    private const string ShellKeyPath = @"Software\Classes\*\shell\AutofilerII";
    private const string CommandKeyPath = @"Software\Classes\*\shell\AutofilerII\command";
    private const string MenuLabel = "Organize with Autofiler II";

    public bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(CommandKeyPath);
            return key?.GetValue(null) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public (bool Success, string Message) Register(string executablePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(executablePath))
                return (false, "Executable path is empty.");

            using (var shellKey = Registry.CurrentUser.CreateSubKey(ShellKeyPath))
            {
                shellKey.SetValue(null, MenuLabel);
                shellKey.SetValue("Icon", $"\"{executablePath}\",0");
                shellKey.SetValue("MultiSelectModel", "Player");
            }

            using (var cmdKey = Registry.CurrentUser.CreateSubKey(CommandKeyPath))
            {
                cmdKey.SetValue(null, $"\"{executablePath}\" --organize \"%1\"");
            }

            return (true, $"Registered File Explorer right-click command: \"{MenuLabel}\".");
        }
        catch (Exception ex)
        {
            return (false, $"Could not register File Explorer command: {ex.Message}");
        }
    }

    public (bool Success, string Message) Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(ShellKeyPath, throwOnMissingSubKey: false);
            return (true, "Removed File Explorer right-click command.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not remove File Explorer command: {ex.Message}");
        }
    }
}
