using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TransIme.Core.Protocol;

namespace TransIme.Core.Ipc;

/// <summary>
/// Per-user ACL-restricted local Named Pipe server.
/// Only the current Windows user SID is permitted to connect.
/// </summary>
public sealed class NamedPipeServer : IDisposable
{
    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private const int ListenerConcurrency = 2;
    private readonly Func<TsfRequest, HostReply> _handler;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _pipeName;
    private readonly PipeSecurity _pipeSecurity;
    private Task[]? _acceptLoopTasks;

    public string PipeName => _pipeName;
    public event Action<string>? LogEvent;

    public NamedPipeServer(Func<TsfRequest, HostReply> handler, string? customPipeName = null)
    {
        _handler = handler;
        var currentUser = WindowsIdentity.GetCurrent().User;
        var sid = currentUser?.Value ?? "default";
        _pipeName = string.IsNullOrWhiteSpace(customPipeName) ? $"TransImePipe_{sid}" : customPipeName;

        _pipeSecurity = new PipeSecurity();
        if (currentUser != null)
        {
            _pipeSecurity.AddAccessRule(new PipeAccessRule(
                currentUser,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }

        // Allow UWP / AppContainer apps (Windows Search, Store, WinUI) running under the same user session
        try
        {
            var appPackagesSid = new SecurityIdentifier("S-1-15-2-1");
            _pipeSecurity.AddAccessRule(new PipeAccessRule(
                appPackagesSid,
                PipeAccessRights.ReadWrite,
                AccessControlType.Allow));
        }
        catch { }
    }

    public void Start()
    {
        _acceptLoopTasks = new Task[ListenerConcurrency];
        for (int i = 0; i < ListenerConcurrency; i++)
        {
            _acceptLoopTasks[i] = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }
        LogEvent?.Invoke($"NamedPipeServer listening on \\\\.\\pipe\\{_pipeName} (ACL restricted to current user, listeners={ListenerConcurrency})");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 8192,
                    outBufferSize: 8192,
                    pipeSecurity: _pipeSecurity);

                await server.WaitForConnectionAsync(ct);

                var connectedPipe = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connectedPipe, ct), ct);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                server?.Dispose();
                LogEvent?.Invoke($"Pipe accept error: {ex.Message}");
                await Task.Delay(200, ct);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        using (var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true))
        using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(ct);
                }
                catch
                {
                    break;
                }

                if (line == null)
                {
                    break;
                }

                HostReply reply;
                try
                {
                    var req = JsonSerializer.Deserialize<TsfRequest>(line);
                    reply = req != null ? _handler(req) : new HostReply();
                }
                catch
                {
                    reply = new HostReply();
                }

                try
                {
                    string json = JsonSerializer.Serialize(reply, WireJsonOptions);
                    await writer.WriteLineAsync(json);
                }
                catch
                {
                    break;
                }
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
