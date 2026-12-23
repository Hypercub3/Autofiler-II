using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("Autofiler II")]
[assembly: AssemblyDescription("Native Windows launcher for Autofiler II.")]
[assembly: AssemblyProduct("Autofiler II")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]

namespace Autofiler.Launcher
{
    internal static class Program
    {
        private const string LauncherTitle = "Autofiler II";

        [STAThread]
        private static int Main(string[] args)
        {
            string rootDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);

            string releaseExe = Path.Combine(
                rootDir,
                "src",
                "Autofiler.App",
                "bin",
                "Release",
                "net8.0-windows",
                "AutofilerII.exe");

            string appProject = Path.Combine(
                rootDir,
                "src",
                "Autofiler.App",
                "Autofiler.App.csproj");

            string targetExe = releaseExe;

            if (!File.Exists(targetExe))
            {
                if (File.Exists(appProject))
                {
                    string buildError;
                    if (!TryBuildRelease(appProject, rootDir, out buildError))
                    {
                        string fallbackExe = FindReleasePackageExe(rootDir);
                        if (!string.IsNullOrEmpty(fallbackExe))
                        {
                            targetExe = fallbackExe;
                        }
                        else
                        {
                            ShowError(
                                "Autofiler II could not be built in Release mode.\r\n\r\n" +
                                buildError);
                            return 1;
                        }
                    }
                }
                else
                {
                    string fallbackExe = FindReleasePackageExe(rootDir);
                    if (!string.IsNullOrEmpty(fallbackExe))
                    {
                        targetExe = fallbackExe;
                    }
                    else
                    {
                        ShowError(
                            "Could not locate AutofilerII.exe or src\\Autofiler.App\\Autofiler.App.csproj.\r\n\r\n" +
                            "Expected executable:\r\n" + releaseExe);
                        return 1;
                    }
                }
            }

            if (!File.Exists(targetExe))
            {
                ShowError(
                    "Build completed, but AutofilerII.exe was not found at:\r\n" + targetExe);
                return 1;
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = targetExe,
                    Arguments = FormatArguments(args),
                    WorkingDirectory = Environment.CurrentDirectory,
                    UseShellExecute = true
                };

                Process.Start(startInfo);
                return 0;
            }
            catch (Exception ex)
            {
                ShowError("Failed to launch Autofiler II:\r\n\r\n" + ex.Message);
                return 1;
            }
        }

        private static bool TryBuildRelease(string projectPath, string workingDir, out string errorMessage)
        {
            errorMessage = string.Empty;
            try
            {
                var buildInfo = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = "build " + QuoteArgument(projectPath) + " -c Release",
                    WorkingDirectory = workingDir,
                    UseShellExecute = false,
                    CreateNoWindow = false
                };

                using (Process process = Process.Start(buildInfo))
                {
                    if (process == null)
                    {
                        errorMessage = "Unable to start the 'dotnet' CLI.";
                        return false;
                    }

                    process.WaitForExit();
                    if (process.ExitCode != 0)
                    {
                        errorMessage = string.Format(
                            "dotnet build exited with code {0}. Run 'dotnet build AutofilerII.sln -c Release' for details.",
                            process.ExitCode);
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                errorMessage =
                    "Unable to run 'dotnet build'. Make sure the .NET 8 SDK is installed and on your PATH.\r\n\r\n" +
                    ex.Message;
                return false;
            }
        }

        private static string FindReleasePackageExe(string rootDir)
        {
            string releaseRoot = Path.Combine(rootDir, "release");
            if (!Directory.Exists(releaseRoot))
            {
                return null;
            }

            try
            {
                string[] dirs = Directory.GetDirectories(releaseRoot);
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                for (int i = dirs.Length - 1; i >= 0; i--)
                {
                    string candidate = Path.Combine(dirs[i], "AutofilerII.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
                // Ignore directory access issues when probing fallback release folders.
            }

            return null;
        }

        private static string FormatArguments(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(' ');
                }
                sb.Append(QuoteArgument(args[i]));
            }
            return sb.ToString();
        }

        private static string QuoteArgument(string arg)
        {
            if (string.IsNullOrEmpty(arg))
            {
                return "\"\"";
            }

            bool needsQuotes = false;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (char.IsWhiteSpace(c) || c == '"')
                {
                    needsQuotes = true;
                    break;
                }
            }

            if (!needsQuotes)
            {
                return arg;
            }

            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }

            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }

            sb.Append('"');
            return sb.ToString();
        }

        private static void ShowError(string message)
        {
            MessageBox.Show(message, LauncherTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
