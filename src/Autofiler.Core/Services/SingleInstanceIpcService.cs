using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Autofiler.Core.Services;

public sealed class SingleInstanceIpcService : IDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _batchLock = new();
    private readonly List<string> _pendingBatch = new();
    private Timer? _batchTimer;
    private bool _disposed;

    public event EventHandler<IReadOnlyList<string>>? OrganizeFilesRequested;
    public event EventHandler? ActivateWindowRequested;

    public SingleInstanceIpcService(string pipeName = "AutofilerII_IPC_v1")
    {
        _pipeName = pipeName;
    }

    public void StartServer()
    {
        _ = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    public static bool SendToPrimaryInstance(
        IEnumerable<string> filePaths,
        string pipeName = "AutofilerII_IPC_v1",
        int timeoutMs = 2000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(timeoutMs);

            var payload = JsonSerializer.Serialize(new IpcMessage
            {
                Action = "organize",
                Paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList()
            });

            var bytes = Encoding.UTF8.GetBytes(payload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);

                using var ms = new MemoryStream();
                await server.CopyToAsync(ms, ct);
                var json = Encoding.UTF8.GetString(ms.ToArray());

                var msg = JsonSerializer.Deserialize<IpcMessage>(json);
                if (msg is null) continue;

                if (msg.Paths.Count > 0)
                {
                    AddToBatch(msg.Paths);
                }
                else
                {
                    ActivateWindowRequested?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct);
            }
        }
    }

    private void AddToBatch(IEnumerable<string> paths)
    {
        lock (_batchLock)
        {
            foreach (var p in paths)
            {
                if (!_pendingBatch.Contains(p, StringComparer.OrdinalIgnoreCase))
                    _pendingBatch.Add(p);
            }

            _batchTimer?.Dispose();
            _batchTimer = new Timer(_ => FlushBatch(), null, 250, Timeout.Infinite);
        }
    }

    private void FlushBatch()
    {
        List<string> snapshot;
        lock (_batchLock)
        {
            if (_pendingBatch.Count == 0) return;
            snapshot = new List<string>(_pendingBatch);
            _pendingBatch.Clear();
            _batchTimer?.Dispose();
            _batchTimer = null;
        }

        OrganizeFilesRequested?.Invoke(this, snapshot);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
        lock (_batchLock)
        {
            _batchTimer?.Dispose();
            _batchTimer = null;
        }
    }

    private sealed class IpcMessage
    {
        public string Action { get; set; } = string.Empty;
        public List<string> Paths { get; set; } = new();
    }
}
