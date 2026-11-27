using System.IO;
using System.Threading;
using System.Windows;
using Autofiler.Core.Services;
using Autofiler.Core.Storage;
using WpfApplication = System.Windows.Application;

namespace Autofiler.App;

public partial class App : WpfApplication
{
    private const string MutexName = "Local\\AutofilerII_SingleInstance_v1";
    private Mutex? _singleInstanceMutex;
    private AutofilerDatabase? _database;
    private QueueOrchestrator? _orchestrator;
    private SingleInstanceIpcService? _ipc;
    private TrayIconManager? _tray;
    private MainWindow? _mainWindow;
    private bool _isExplicitExit;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var organizePaths = ParseOrganizeArgs(e.Args);
        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            // Forward command to running instance and exit
            SingleInstanceIpcService.SendToPrimaryInstance(organizePaths);
            Shutdown(0);
            return;
        }

        _database = new AutofilerDatabase();
        _orchestrator = new QueueOrchestrator(_database);
        _orchestrator.StartMonitoring();

        _ipc = new SingleInstanceIpcService();
        _ipc.OrganizeFilesRequested += OnIpcOrganizeFilesRequested;
        _ipc.ActivateWindowRequested += (_, _) => Dispatcher.Invoke(ShowAndActivateMainWindow);
        _ipc.StartServer();

        _mainWindow = new MainWindow(_orchestrator, RequestExplicitExit);
        MainWindow = _mainWindow;

        _tray = new TrayIconManager(
            _orchestrator,
            onOpenQueue: () => Dispatcher.Invoke(() =>
            {
                ShowAndActivateMainWindow();
                _mainWindow?.SelectQueueTab();
            }),
            onOpenHistory: () => Dispatcher.Invoke(() =>
            {
                ShowAndActivateMainWindow();
                _mainWindow?.SelectHistoryTab();
            }),
            onExit: () => Dispatcher.Invoke(RequestExplicitExit),
            dispatchUi: action => Dispatcher.BeginInvoke(action));

        if (!startMinimized)
        {
            _mainWindow.Show();
        }

        // Resume any items that remained in Analyzing state from a previous session
        _ = _orchestrator.ResumeIncompleteQueueItemsAsync();

        if (organizePaths.Count > 0)
        {
            _ = QueueExplicitAndShowAsync(organizePaths);
        }
    }

    private void OnIpcOrganizeFilesRequested(object? sender, IReadOnlyList<string> paths)
    {
        _ = QueueExplicitAndShowAsync(paths);
    }

    private async Task QueueExplicitAndShowAsync(IReadOnlyList<string> paths)
    {
        if (_orchestrator is null) return;
        Dispatcher.Invoke(() =>
        {
            ShowAndActivateMainWindow();
            _mainWindow?.SelectQueueTab();
        });
        await _orchestrator.QueueExplicitFilesAsync(paths);
    }

    private void ShowAndActivateMainWindow()
    {
        if (_mainWindow is null) return;
        if (!_mainWindow.IsVisible)
            _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    public bool IsExplicitExit => _isExplicitExit;

    private void RequestExplicitExit()
    {
        _isExplicitExit = true;
        _mainWindow?.SaveWindowLayout();
        _tray?.Dispose();
        _ipc?.Dispose();
        _orchestrator?.Dispose();
        _database?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown(0);
    }

    private static List<string> ParseOrganizeArgs(string[] args)
    {
        var list = new List<string>();
        bool expectingPath = false;
        foreach (var arg in args)
        {
            if (arg.Equals("--organize", StringComparison.OrdinalIgnoreCase))
            {
                expectingPath = true;
                continue;
            }
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                expectingPath = false;
                continue;
            }
            if (expectingPath || File.Exists(arg))
            {
                list.Add(arg);
            }
        }
        return list;
    }
}
